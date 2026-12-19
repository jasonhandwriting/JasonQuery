using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Database.SqlBuilder.PostgreSql.CreateScript;
using JasonQuery.Core.Database.SqlBuilder.PostgreSql.CreateScript.Index;
using System;
using System.Data;
using System.Linq;
using System.Text;

namespace JasonQuery.Core.Database.CreateScript.PostgreSql
{
    internal static class PostgreSqlCreateScriptDispatcher
    {
        public static string Build(string schemaNode, string schemaType, string schemaName, string databaseName, string dbVersion,
                                   Func<string, DataTable> executeQuery)
        {
            if (executeQuery == null)
            {
                throw new ArgumentNullException(nameof(executeQuery));
            }

            var request = PostgreSqlCreateScriptRequest.Create(schemaNode, schemaType, schemaName, databaseName, dbVersion);
            var scripts = string.Empty;

            if (!SchemaObjectTypeHelper.Is(request.SchemaType, SchemaObjectNames.Packages) &&
                (string.IsNullOrEmpty(QuoteName(request.SchemaNode)) || string.IsNullOrEmpty(QuoteName(request.ObjectName))))
            {
                return string.Empty;
            }

            switch (request.SchemaType)
            {
                case SchemaObjectNames.Tables:
                    {
                        scripts = BuildTableScripts(request, executeQuery);
                        break;
                    }
                case SchemaObjectNames.Views:
                    {
                        scripts = BuildViewScripts(request, executeQuery);
                        break;
                    }
                case SchemaObjectNames.Functions:
                    {
                        scripts = BuildFunctionScripts(request, executeQuery);
                        break;
                    }
                case SchemaObjectNames.Procedures:
                    {
                        scripts = BuildProcedureScripts(request, executeQuery);
                        break;
                    }
                case SchemaObjectNames.Triggers:
                    {
                        scripts = BuildTriggerScripts(request, executeQuery);
                        break;
                    }
                case SchemaObjectNames.Indexes:
                    {
                        scripts = BuildIndexScripts(request, executeQuery);
                        break;
                    }
                case SchemaObjectNames.Packages:
                    {
                        scripts = BuildUnsupportedPackageScripts();
                        break;
                    }
            }

            //Catalog-generated SQL can contain significant whitespace and quoted tokens.
            //Do not run the legacy text formatter over executable definitions.
            return scripts;
        }

        #region Tables
        private static string BuildTableScripts(PostgreSqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            var target = QuoteName(request.SchemaNode) + "." + QuoteName(request.ObjectName);

            if (string.IsNullOrEmpty(PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(request.DatabaseName)))
            {
                return string.Empty;
            }

            var sql = PostgreSqlTableCreateScriptSqlBuilder.BuildTableDefinitionSql(request.SchemaNode, request.ObjectName);
            var dtTableDefinitionInfo = ExecuteQueryAndAppendLog(sql, executeQuery);

            if (dtTableDefinitionInfo == null || dtTableDefinitionInfo.Rows.Count != 1)
            {
                return string.Empty;
            }

            var sqlScript = GetRawText(dtTableDefinitionInfo.Rows[0], "Sql")?.TrimEnd('\r', '\n');
            var oid = GetRawText(dtTableDefinitionInfo.Rows[0], "oid");
            var constraintSql = PostgreSqlTableCreateScriptSqlBuilder.BuildTableConstraintSql(oid);

            if (string.IsNullOrEmpty(sqlScript) || !sqlScript.EndsWith("#$@", StringComparison.Ordinal) || string.IsNullOrEmpty(constraintSql))
            {
                return string.Empty;
            }

            var sbTableScripts = new StringBuilder();

            sbTableScripts.AppendLine($"-- TABLE: {target}");
            sbTableScripts.AppendLine($"-- DROP TABLE IF EXISTS {target};");
            sbTableScripts.AppendLine();
            sbTableScripts.Append(sqlScript.Substring(0, sqlScript.Length - 3));

            #region Constraint
            var dtTableConstraintInfo = ExecuteQueryAndAppendLog
            (
                constraintSql,
                executeQuery
            );

            var tableScripts = sbTableScripts.ToString();

            foreach (DataRow dr in dtTableConstraintInfo?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
            {
                var constraintName = QuoteName(GetRawText(dr, "conname"));
                var info = GetRawText(dr, "info");

                if (string.IsNullOrEmpty(constraintName) || string.IsNullOrWhiteSpace(info))
                {
                    return string.Empty;
                }

                tableScripts += $",\r\n    CONSTRAINT {constraintName} {info}";
            }

            tableScripts += "\r\n);\r\n";
            #endregion

            #region Owner
            var dtTableOwnerInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlTableCreateScriptSqlBuilder.BuildTableOwnerSql(request.SchemaNode, request.ObjectName),
                executeQuery
            );

            if (dtTableOwnerInfo?.Rows.Count > 0)
            {
                tableScripts += "\r\nALTER TABLE IF EXISTS ";
                tableScripts += $"{target}\r\n";

                var owner = QuoteName(GetRawText(dtTableOwnerInfo.Rows[0], "TableOwner"));

                if (dtTableOwnerInfo.Rows.Count != 1 || string.IsNullOrEmpty(owner))
                {
                    return string.Empty;
                }

                tableScripts += $"    OWNER to {owner};";
            }
            #endregion

            #region Grant
            var dtTableGrantInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlTableCreateScriptSqlBuilder.BuildTableGrantSql(request.SchemaNode, request.ObjectName),
                executeQuery
            );

            if (dtTableGrantInfo?.Rows.Count > 0)
            {
                tableScripts += "\r\n\r\n-- GRANT INFORMATION\r\n\r\n";

                foreach (DataRow dr in dtTableGrantInfo?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    tableScripts += $"{GetRawText(dr, "Grant_Info")}\r\n";
                }
            }
            #endregion

            #region Non-Unique Index
            var dtTableNonUniqueIndexInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlTableCreateScriptSqlBuilder.BuildTableNonUniqueIndexSql(request.SchemaNode, request.ObjectName),
                executeQuery
            );

            foreach (DataRow dr in dtTableNonUniqueIndexInfo?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
            {
                var indexName = QuoteName(GetRawText(dr, "IndexName"));
                var indexDefinition = GetRawText(dr, "IndexDefinition");

                if (string.IsNullOrEmpty(indexName) || string.IsNullOrWhiteSpace(indexDefinition))
                {
                    return string.Empty;
                }

                tableScripts += $"\r\n-- Index: {indexName}\r\n";
                tableScripts += $"-- DROP INDEX IF EXISTS {QuoteName(request.SchemaNode)}.{indexName};\r\n\r\n";
                tableScripts += $"{EnsureIndexStatementTerminator(indexDefinition)}\r\n";
            }
            #endregion

            #region Table Comment
            var dtTableCommentInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlTableCreateScriptSqlBuilder.BuildTableCommentSql(request.SchemaNode, request.ObjectName),
                executeQuery
            );

            if (dtTableCommentInfo?.Rows.Count > 0)
            {
                var description = GetRawText(dtTableCommentInfo.Rows[0], "obj_description");

                if (description != null)
                {
                    var literal = PostgreSqlTableColumnInfoSqlBuilder.QuoteStringLiteral(description);

                    if (string.IsNullOrEmpty(literal))
                    {
                        return string.Empty;
                    }

                    tableScripts += "\r\n-- TABLE COMMENT INFORMATION\r\n\r\n";
                    tableScripts += $"COMMENT ON TABLE {target}\r\n";
                    tableScripts += $"    IS {literal};\r\n";
                }
            }
            #endregion

            #region Column Comment
            var dtColumnCommentInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlTableCreateScriptSqlBuilder.BuildColumnCommentSql(request.DatabaseName, request.SchemaNode, request.ObjectName),
                executeQuery
            );

            if (dtColumnCommentInfo?.Rows.Count > 0)
            {
                tableScripts += "\r\n-- COLUMN COMMENT INFORMATION\r\n\r\n";

                foreach (DataRow dr in dtColumnCommentInfo?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    var columnName = QuoteName(GetRawText(dr, "Column_Name"));
                    var literal = PostgreSqlTableColumnInfoSqlBuilder.QuoteStringLiteral(GetRawText(dr, "Description"));

                    if (string.IsNullOrEmpty(columnName) || string.IsNullOrEmpty(literal))
                    {
                        return string.Empty;
                    }

                    tableScripts += $"COMMENT ON COLUMN {target}.{columnName}\r\n";
                    tableScripts += $"    IS {literal};\r\n\r\n";
                }
            }

            tableScripts = tableScripts.TrimEnd('\r', '\n');
            #endregion

            #region Table Trigger
            var dtTableTriggerInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlTableCreateScriptSqlBuilder.BuildTableTriggerSql(request.DatabaseName, request.SchemaNode, request.ObjectName),
                executeQuery
            );

            var sbTriggerScripts = new StringBuilder();

            foreach (DataRow dr in dtTableTriggerInfo?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
            {
                var triggerName = QuoteName(GetRawText(dr, "Trigger_Name"));

                if (string.IsNullOrEmpty(triggerName))
                {
                    return string.Empty;
                }

                var actionTiming = dr.GetSafeString("Action_Timing");
                var eventManipulation = dr.GetSafeString("Event_Manipulation");
                var actionOrientation = dr.GetSafeString("Action_Orientation");
                var actionStatement = GetRawText(dr, "Action_Statement");

                if (string.IsNullOrWhiteSpace(actionStatement))
                {
                    return string.Empty;
                }

                sbTriggerScripts.AppendLine();
                sbTriggerScripts.AppendLine($"-- TRIGGER:{triggerName} ON {target}");
                sbTriggerScripts.AppendLine($"-- DROP TRIGGER {triggerName} ON {target}");
                sbTriggerScripts.AppendLine();
                sbTriggerScripts.AppendLine($"CREATE TRIGGER {triggerName}");
                sbTriggerScripts.AppendLine($"  {actionTiming} {eventManipulation}");
                sbTriggerScripts.AppendLine($"  ON {target}");
                sbTriggerScripts.AppendLine($"  FOR EACH {actionOrientation}");
                sbTriggerScripts.AppendLine($"  {actionStatement};");
            }

            if (sbTriggerScripts.Length > 0)
            {
                tableScripts += "\r\n";
                tableScripts += sbTriggerScripts.ToString().TrimEnd('\r', '\n');
            }
            #endregion

            return tableScripts.TrimEnd('\r', '\n');
        }
        #endregion

        #region Views
        private static string BuildViewScripts(PostgreSqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            var dtViewDefinitionInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlViewCreateScriptSqlBuilder.BuildViewDefinitionSql(request.SchemaNode, request.ObjectName),
                executeQuery
            );

            if (dtViewDefinitionInfo == null || dtViewDefinitionInfo.Rows.Count != 1)
            {
                return string.Empty;
            }

            var scripts = GetFirstColumnText(dtViewDefinitionInfo.Rows[0]);

            if (string.IsNullOrWhiteSpace(scripts))
            {
                return string.Empty;
            }

            var dtViewOwnerInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlViewCreateScriptSqlBuilder.BuildViewOwnerSql(request.SchemaNode, request.ObjectName),
                executeQuery
            );

            if (dtViewOwnerInfo?.Rows.Count > 1)
            {
                return string.Empty;
            }

            if (dtViewOwnerInfo?.Rows.Count > 0)
            {
                scripts += $"\r\n\r\n{GetFirstColumnText(dtViewOwnerInfo.Rows[0])}";
            }

            return $"-- View: {QuoteName(request.SchemaNode)}.{QuoteName(request.ObjectName)}\r\n-- DROP VIEW {QuoteName(request.SchemaNode)}.{QuoteName(request.ObjectName)};\r\n\r\n{scripts}";
        }
        #endregion

        #region Functions
        private static string BuildFunctionScripts(PostgreSqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            string sql;

            if (!request.HasRoutineSignature)
            {
                sql = request.IsVersion11OrAbove
                      ? PostgreSqlRoutineCreateScriptSqlBuilder.BuildFunctionDefinitionSql_Post11(request.SchemaNode, request.ObjectName)
                      : PostgreSqlRoutineCreateScriptSqlBuilder.BuildFunctionDefinitionSql_Pre11(request.SchemaNode, request.ObjectName);
            }
            else
            {
                sql = request.IsVersion11OrAbove
                      ? PostgreSqlRoutineCreateScriptSqlBuilder.BuildSpecificFunctionDefinitionSql_Post11(request.SchemaNode, request.ObjectName, request.RoutineArguments)
                      : PostgreSqlRoutineCreateScriptSqlBuilder.BuildFunctionDefinitionSql_Pre11(request.SchemaNode, request.ObjectName);
            }

            var dtFunctionDefinitionInfo = ExecuteQueryAndAppendLog(sql, executeQuery);
            var scripts = SelectRoutineDefinition(dtFunctionDefinitionInfo, request, out var functionSignature);

            if (string.IsNullOrWhiteSpace(scripts))
            {
                return string.Empty;
            }

            return $"-- Function: {QuoteName(request.SchemaNode)}.{QuoteName(request.ObjectName)}{functionSignature}\r\n" +
                   $"-- DROP FUNCTION {QuoteName(request.SchemaNode)}.{QuoteName(request.ObjectName)}{functionSignature};\r\n\r\n{scripts}";
        }
        #endregion

        #region Procedures
        private static string BuildProcedureScripts(PostgreSqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            if (!request.IsVersion11OrAbove)
            {
                return "-- PostgreSQL 10 及更早版本沒有原生 PROCEDURE 物件。";
            }

            //No name-only or first-overload fallback, including for a zero-argument Procedure.
            if (!request.SchemaName.EndsWith(")", StringComparison.Ordinal) || request.SchemaName.IndexOf('(') < 0)
            {
                return string.Empty;
            }

            var sql = PostgreSqlRoutineCreateScriptSqlBuilder.BuildProcedureDefinitionByCaptionSql_Post11(request.SchemaNode, request.SchemaName);
            var dtProcedureDefinitionInfo = ExecuteQueryAndAppendLog(sql, executeQuery);

            if (dtProcedureDefinitionInfo == null || dtProcedureDefinitionInfo.Rows.Count != 1)
            {
                return string.Empty;
            }

            var row = dtProcedureDefinitionInfo.Rows[0];
            var schema = GetRawText(row, "DbName");
            var name = GetRawText(row, "ProcedureName");
            var arguments = GetRawText(row, "IdentityArguments");
            var scripts = GetRawText(row, "RoutineDefinition");
            var qualifiedName = DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.PostgreSql, schema, string.Empty, name);

            //Trust only an exact catalog result and keep the single-line DROP template inert.
            if (!string.Equals(schema, request.SchemaNode, StringComparison.Ordinal) || string.IsNullOrEmpty(qualifiedName) || arguments == null || arguments.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0 || !string.Equals(name + "(" + arguments + ")", request.SchemaName, StringComparison.Ordinal) || string.IsNullOrWhiteSpace(scripts))
            {
                return string.Empty;
            }

            var signature = "(" + arguments + ")";

            return $"-- Procedure: {qualifiedName}{signature}\r\n" +
                   $"-- DROP PROCEDURE {qualifiedName}{signature};\r\n\r\n{scripts}";
        }
        #endregion

        #region Trigger Functions
        private static string BuildTriggerScripts(PostgreSqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            string sql;

            if (request.IsVersion11OrAbove)
            {
                sql = PostgreSqlTriggerCreateScriptSqlBuilder.BuildTriggerDefinitionSql11(request.SchemaNode, request.ObjectName);
            }
            else
            {
                sql = PostgreSqlTriggerCreateScriptSqlBuilder.BuildTriggerDefinitionSql10(request.SchemaNode, request.ObjectName);
            }

            var dtTriggerInfo = ExecuteQueryAndAppendLog(sql, executeQuery);

            if (dtTriggerInfo == null || dtTriggerInfo.Rows.Count != 1 || GetRawText(dtTriggerInfo.Rows[0], "IdentityArguments") != string.Empty)
            {
                return string.Empty;
            }

            var scripts = GetFirstColumnText(dtTriggerInfo.Rows[0]);

            if (string.IsNullOrWhiteSpace(scripts))
            {
                return string.Empty;
            }

            return $"-- Function: {QuoteName(request.SchemaNode)}.{QuoteName(request.ObjectName)}()\r\n" +
                   $"-- DROP FUNCTION {QuoteName(request.SchemaNode)}.{QuoteName(request.ObjectName)}();\r\n\r\n{scripts}";
        }
        #endregion

        #region Indexes
        private static string BuildIndexScripts(PostgreSqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            var dtIndexInfo = ExecuteQueryAndAppendLog
            (
                PostgreSqlIndexCreateScriptSqlBuilder.BuildIndexDefinitionSql(request.SchemaNode, request.ObjectName),
                executeQuery
            );

            if (dtIndexInfo == null || dtIndexInfo.Rows.Count != 1)
            {
                return string.Empty;
            }

            var dr = dtIndexInfo.Rows[0];
            var rawIndexName = GetRawText(dr, "IndexName");
            var indexName = QuoteName(rawIndexName);
            var indexDefinition = GetRawText(dr, "IndexDefinition");
            var indexOwner = QuoteName(GetRawText(dr, "IndexOwner"));

            if (!string.Equals(rawIndexName, request.ObjectName, StringComparison.Ordinal) ||
                string.IsNullOrEmpty(indexName) || string.IsNullOrWhiteSpace(indexDefinition))
            {
                return string.Empty;
            }

            var sbScripts = new StringBuilder();

            sbScripts.AppendLine($"-- Index: {QuoteName(request.SchemaNode)}.{indexName}");
            sbScripts.AppendLine($"-- DROP INDEX IF EXISTS {QuoteName(request.SchemaNode)}.{indexName};");
            sbScripts.AppendLine();
            sbScripts.AppendLine(EnsureIndexStatementTerminator(indexDefinition));

            if (!string.IsNullOrWhiteSpace(indexOwner))
            {
                sbScripts.AppendLine();

                //An index inherits its table's owner. Do not emit the obsolete ALTER INDEX OWNER command.
                sbScripts.Append($"-- OWNER (inherited from table): {indexOwner}");
            }

            return sbScripts.ToString().TrimEnd('\r', '\n');
        }
        #endregion

        #region Packages
        private static string BuildUnsupportedPackageScripts()
        {
            var sb = new StringBuilder();

            sb.AppendLine("-- PostgreSQL community edition does not have a native PACKAGE object.");
            sb.AppendLine("-- Suggested alternatives:");
            sb.AppendLine("-- 1. Group related functions/procedures under the same schema.");
            sb.AppendLine("-- 2. Package related objects as an EXTENSION when appropriate.");

            return sb.ToString().TrimEnd('\r', '\n');
        }
        #endregion

        #region Helpers
        //The caller has verified a non-empty catalog-generated Index definition.
        //Inspect trailing whitespace without removing it from the original fragment.
        private static string EnsureIndexStatementTerminator(string definition)
        {
            var end = definition.TrimEnd().Length;

            return definition[end - 1] == ';' ? definition : definition.Insert(end, ";");
        }

        private static DataTable ExecuteQueryAndAppendLog(string sql, Func<string, DataTable> executeQuery)
        {
            return string.IsNullOrWhiteSpace(sql) ? null : executeQuery(sql);
        }

        private static string GetFirstColumnText(DataRow dr)
        {
            if (dr == null || dr.Table == null || dr.Table.Columns.Count <= 0)
            {
                return string.Empty;
            }

            var columnName = dr.Table.Columns[0].ColumnName;

            return GetRawText(dr, columnName) ?? string.Empty;
        }

        private static string QuoteName(string name)
        {
            return string.IsNullOrWhiteSpace(name) ? string.Empty : DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.PostgreSql, name);
        }

        private static string GetRawText(DataRow row, string name)
        {
            return row == null || !row.Table.Columns.Contains(name) || row.IsNull(name) ? null : Convert.ToString(row[name]);
        }

        private static string SelectRoutineDefinition(DataTable metadata, PostgreSqlCreateScriptRequest request, out string signature)
        {
            signature = string.Empty;

            if (metadata == null || !metadata.Columns.Contains("IdentityArguments"))
            {
                return string.Empty;
            }

            var matches = metadata.AsEnumerable().Where(row => !request.HasRoutineSignature || string.Equals(GetRawText(row, "IdentityArguments"), request.RoutineArguments, StringComparison.Ordinal)).ToArray();

            if (matches.Length != 1)
            {
                return string.Empty;
            }

            var arguments = GetRawText(matches[0], "IdentityArguments");

            //The DROP template is a single-line comment. Do not let a catalog name or signature break out of it.
            if (arguments == null || arguments.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0)
            {
                return string.Empty;
            }

            signature = "(" + arguments + ")";

            return GetFirstColumnText(matches[0]);
        }
        #endregion
    }
}
