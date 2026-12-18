using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Index;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.CreateScript.SqlServer
{
    internal static class SqlServerIndexCreateScriptAssembler
    {
        public static string Build(SqlServerCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            if (request == null || executeQuery == null || !IsValidIdentifier(request.SchemaNode) || !IsValidIdentifier(request.SchemaDbo) || !IsValidIdentifier(request.SchemaName))
            {
                return string.Empty;
            }

            try
            {
                return BuildCore(request, executeQuery);
            }
            catch (InvalidCatalogIdentityException)
            {
                return string.Empty;
            }
        }

        private static string BuildCore(SqlServerCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            var script = new StringBuilder();

            if (request.SchemaNameWithoutSchemaDbo.IndexOf(" on ", StringComparison.Ordinal) < 0)
            {
                return string.Empty;
            }

            var parts = request.SchemaNameWithoutSchemaDbo.Split(new[] { " on " }, StringSplitOptions.None);

            if (parts.Length != 2 || !IsValidIdentifier(parts[0]) || !IsValidIdentifier(parts[1]))
            {
                return string.Empty;
            }

            var indexName = parts[0];
            var tableName = parts[1];

            var sqlObjectId = SqlServerIndexCreateScriptSqlBuilder.BuildIndexObjectIdSql(request, tableName, indexName);
            var dtObjectInfo = ExecuteAndLog(sqlObjectId, executeQuery);

            if (dtObjectInfo == null || dtObjectInfo.Rows.Count != 1
                || !TryVerifyObjectId(request.ObjectID, dtObjectInfo.Rows[0].GetSafeString("ObjectID"), out var verifiedObjectId))
            {
                return string.Empty;
            }

            request.ObjectID = verifiedObjectId;

            var sqlIndexInfo = SqlServerIndexCreateScriptSqlBuilder.BuildSingleIndexSummarySql(request, tableName, indexName);
            var dtIndexInfo = ExecuteAndLog(sqlIndexInfo, executeQuery);

            if (dtIndexInfo == null || dtIndexInfo.Rows.Count != 1 || !TryVerifyObjectId(request.ObjectID, dtIndexInfo.Rows[0].GetSafeString("Object_ID"), out _))
            {
                return string.Empty;
            }

            var sqlIndexColumns = SqlServerIndexCreateScriptSqlBuilder.BuildIndexColumnSql(request, request.ObjectID, indexName);
            var dtIndexColumns = ExecuteAndLog(sqlIndexColumns, executeQuery);

            if (dtIndexColumns == null || dtIndexColumns.Rows.Count == 0)
            {
                return string.Empty;
            }

            var drSummary = dtIndexInfo.Rows[0];

            if (!string.Equals(ReadCatalogName(drSummary, "Name"), indexName, StringComparison.Ordinal)
                || !string.Equals(ReadCatalogName(drSummary, "tblname"), tableName, StringComparison.Ordinal)
                || !string.Equals(ReadCatalogName(drSummary, "uname"), request.SchemaDbo, StringComparison.Ordinal))
            {
                return string.Empty;
            }

            var createDate = drSummary.GetSafeDateTimeText("Create_Date", request.DateTimeFormat);
            var modifyDate = drSummary.GetSafeDateTimeText("Modify_Date", request.DateTimeFormat);

            script.AppendLine($"-- Index: {QuoteIdentifier(indexName)}");
            script.AppendLine($"-- Created: {createDate}");
            script.AppendLine($"-- Modified: {modifyDate}");
            script.AppendLine();

            if (!TryAppendIndexDefinition(script, $"{QuoteIdentifier(request.SchemaDbo)}.{QuoteIdentifier(tableName)}", indexName, drSummary, dtIndexColumns))
            {
                return string.Empty;
            }

            return script.ToString().TrimEnd('\r', '\n');
        }

        //Both table export and standalone index export must preserve the same index semantics.
        internal static bool TryAppendIndexDefinition(StringBuilder script, string qualifiedTable, string indexName, DataRow summary, DataTable columns)
        {
            var type = ReadCatalogName(summary, "Type_Desc");

            if ((type != "CLUSTERED" && type != "NONCLUSTERED") || !IsSupportedFilegroup(summary, "DataSpaceType") || ReadCatalogFlag(summary, "Is_Disabled"))
            {
                return false;
            }

            foreach (var field in new[] { "Is_Primary_Key", "Is_Unique", "Is_Unique_Constraint", "Has_Filter" })
            {
                var flag = ReadCatalogName(summary, field);

                if (!bool.TryParse(flag, out _) && flag != "0" && flag != "1")
                {
                    return false;
                }
            }

            var isPrimary = ReadCatalogFlag(summary, "Is_Primary_Key");
            var isUniqueConstraint = ReadCatalogFlag(summary, "Is_Unique_Constraint");
            var isUnique = ReadCatalogFlag(summary, "Is_Unique");
            var hasFilter = ReadCatalogFlag(summary, "Has_Filter");
            var filter = ReadCatalogName(summary, "Filter_Definition");
            var isConstraint = isPrimary || isUniqueConstraint;

            if ((isPrimary && isUniqueConstraint) || (isConstraint && !isUnique)
                || (hasFilter && (isConstraint || type == "CLUSTERED" || string.IsNullOrWhiteSpace(filter)))
                || (!hasFilter && !string.IsNullOrEmpty(filter)))
            {
                return false;
            }

            if (!columns.Columns.Contains("Key_Ordinal") || !columns.Columns.Contains("Is_Included_Column"))
            {
                return false;
            }

            var keys = new SortedDictionary<int, string>();
            var includes = new List<string>();
            var names = new HashSet<string>(StringComparer.Ordinal);

            foreach (DataRow column in columns.Rows)
            {
                var rawName = ReadCatalogName(column, "Index_Column_Name");

                if (!names.Add(rawName))
                {
                    return false;
                }

                var quoted = QuoteIdentifier(rawName);

                if (!int.TryParse(ReadCatalogName(column, "Key_Ordinal"), out var ordinal) || !bool.TryParse(ReadCatalogName(column, "Is_Included_Column"), out var included))
                {
                    return false;
                }

                if (included)
                {
                    if (ordinal != 0 || isConstraint || type == "CLUSTERED")
                    {
                        return false;
                    }

                    includes.Add(quoted);
                    continue;
                }

                if (ordinal <= 0 || keys.ContainsKey(ordinal))
                {
                    return false;
                }

                var sort = ReadCatalogName(column, "Is_Descending_Key");

                if (!bool.TryParse(sort, out var descending))
                {
                    return false;
                }

                keys.Add(ordinal, quoted + (descending ? " DESC" : " ASC"));
            }

            if (keys.Count == 0 || !keys.Keys.SequenceEqual(Enumerable.Range(1, keys.Count)))
            {
                return false;
            }

            if (isConstraint)
            {
                script.AppendLine($"ALTER TABLE {qualifiedTable} ADD CONSTRAINT {QuoteIdentifier(indexName)} {(isPrimary ? "PRIMARY KEY" : "UNIQUE")} {type}");
            }
            else
            {
                script.AppendLine($"CREATE {(isUnique ? "UNIQUE " : string.Empty)}{type} INDEX {QuoteIdentifier(indexName)} ON {qualifiedTable}");
            }

            script.AppendLine("(");
            script.AppendLine("    " + string.Join(",\r\n    ", keys.Values));
            script.AppendLine(")");

            if (includes.Count > 0)
            {
                script.AppendLine("INCLUDE (" + string.Join(", ", includes) + ")");
            }

            if (hasFilter)
            {
                script.AppendLine("WHERE " + filter);
            }

            var options = new List<string>();

            foreach (var pair in new[] { new[] { "Is_Padded", "PAD_INDEX" }, new[] { "No_Recompute", "STATISTICS_NORECOMPUTE" },
                                         new[] { "Ignore_Dup_Key", "IGNORE_DUP_KEY" }, new[] { "Allow_Row_Locks", "ALLOW_ROW_LOCKS" }, new[] { "Allow_Page_Locks", "ALLOW_PAGE_LOCKS" } })
            {
                if (bool.TryParse(ReadCatalogName(summary, pair[0]), out var enabled))
                {
                    options.Add(pair[1] + " = " + (enabled ? "ON" : "OFF"));
                }
            }

            if (int.TryParse(ReadCatalogName(summary, "Fill_Factor"), out var fillFactor) && fillFactor > 0 && fillFactor <= 100)
            {
                options.Add("FILLFACTOR = " + fillFactor);
            }

            if (bool.TryParse(ReadCatalogName(summary, "Optimize_For_Sequential_Key"), out var optimize))
            {
                options.Add("OPTIMIZE_FOR_SEQUENTIAL_KEY = " + (optimize ? "ON" : "OFF"));
            }

            if (options.Count > 0)
            {
                script.AppendLine("WITH (" + string.Join(", ", options) + ")");
            }

            script.AppendLine($"ON {QuoteIdentifier(ReadCatalogName(summary, "GroupName"))}");
            script.AppendLine("GO");

            return true;
        }
    }
}
