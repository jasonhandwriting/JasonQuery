using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using System;
using System.Collections.Generic;
using System.Data;
using System.Globalization;
using System.Text;

namespace JasonQuery.Core.Database.CreateScript.MySql
{
    internal static class MySqlIndexCreateScriptAssembler
    {
        private sealed class IndexColumnInfo
        {
            public string ColumnName { get; set; }
            public string Collation { get; set; }
            public string SubPart { get; set; }
        }

        public static string Build(MySqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            if (request == null)
            {
                return string.Empty;
            }

            if (request.HasExactIndexIdentity)
            {
                return BuildExactIndex(request, executeQuery);
            }

            if (string.IsNullOrWhiteSpace(request.IndexName))
            {
                return "-- Index name is empty.";
            }

            if (string.Equals(request.IndexName, "PRIMARY", StringComparison.OrdinalIgnoreCase))
            {
                return "-- MySQL PRIMARY KEY is part of CREATE TABLE / ALTER TABLE, not a standalone CREATE INDEX script.";
            }

            if (string.IsNullOrWhiteSpace(request.BaseTableName))
            {
                var locateSql = MySqlCreateScriptSqlBuilder.BuildLocateIndexTableSql(request);
                var dtLocate = MySqlCreateScriptExecutionHelper.ExecuteSql(locateSql, executeQuery);

                if (dtLocate == null || dtLocate.Rows.Count <= 0)
                {
                    return $"-- Index `{request.IndexName}` not found in database `{request.SchemaNode}`.";
                }

                if (dtLocate.Rows.Count > 1)
                {
                    return $"-- Index `{request.IndexName}` exists on multiple tables in database `{request.SchemaNode}`. Please provide `IndexName on TableName`.";
                }

                request = MySqlCreateScriptRequest.Create(request.SchemaType, request.SchemaNode, $"{request.IndexName} on {dtLocate.Rows[0].GetSafeString("TABLE_NAME")}");
            }

            var metadataSql = MySqlCreateScriptSqlBuilder.BuildIndexMetadataSql(request);
            var dtIndex = MySqlCreateScriptExecutionHelper.ExecuteSql(metadataSql, executeQuery);

            if (dtIndex == null || dtIndex.Rows.Count <= 0)
            {
                return $"-- Index `{request.IndexName}` not found on table `{request.BaseTableName}`.";
            }

            var firstRow = dtIndex.Rows[0];
            var nonUnique = firstRow.GetSafeString("NON_UNIQUE");
            var indexType = firstRow.GetSafeString("INDEX_TYPE");
            var createKeyword = BuildCreateIndexKeyword(nonUnique, indexType);
            var usingClause = BuildUsingClause(indexType);
            var listColumns = new List<IndexColumnInfo>();

            foreach (DataRow dr in dtIndex.Rows)
            {
                var columnName = dr.GetSafeString("COLUMN_NAME");

                if (string.IsNullOrWhiteSpace(columnName))
                {
                    return "-- This MySQL index appears to contain unsupported expression-based parts for the current stage-1 generator.";
                }

                listColumns.Add(new IndexColumnInfo
                {
                    ColumnName = columnName,
                    Collation = dr.GetSafeString("COLLATION"),
                    SubPart = dr.GetSafeString("SUB_PART")
                });
            }

            var sb = new StringBuilder();

            sb.AppendLine($"-- Index: `{request.SchemaNode}`.`{request.BaseTableName}`.`{request.IndexName}`");
            sb.AppendLine($"-- Generated from INFORMATION_SCHEMA.STATISTICS because MySQL does not provide SHOW CREATE INDEX.");
            sb.Append($"CREATE {createKeyword} `{request.IndexName}`");

            if (!string.IsNullOrWhiteSpace(usingClause))
            {
                sb.Append($" {usingClause}");
            }

            sb.AppendLine($" ON `{request.SchemaNode}`.`{request.BaseTableName}`");
            sb.AppendLine("(");

            for (var i = 0; i < listColumns.Count; i++)
            {
                var col = listColumns[i];
                var suffix = i == listColumns.Count - 1 ? string.Empty : ",";
                var columnSql = $"    `{col.ColumnName}`";

                if (!string.IsNullOrWhiteSpace(col.SubPart))
                {
                    columnSql += $"({col.SubPart})";
                }

                if (string.Equals(col.Collation, "D", StringComparison.OrdinalIgnoreCase))
                {
                    columnSql += " DESC";
                }

                sb.AppendLine($"{columnSql}{suffix}");
            }

            sb.Append(");");

            return sb.ToString().TrimEnd('\r', '\n');
        }

        private static string BuildExactIndex(MySqlCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            const string unavailable = "-- Index definition is unavailable or is outside the supported ordinary B-tree subset. See the table DDL for the complete definition.";

            if (!request.SupportsExactIndexPreview || executeQuery == null)
            {
                return unavailable;
            }

            var rows = executeQuery(MySqlCreateScriptSqlBuilder.BuildIndexMetadataSql(request));

            if (rows == null || rows.Rows.Count == 0)
            {
                return unavailable;
            }

            foreach (var field in new[] { "TABLE_SCHEMA", "TABLE_NAME", "INDEX_NAME", "NON_UNIQUE", "INDEX_TYPE", "SEQ_IN_INDEX", "COLUMN_NAME", "COLLATION", "SUB_PART", "INDEX_COMMENT" })
            {
                if (!rows.Columns.Contains(field))
                {
                    return unavailable;
                }
            }

            if ((request.HasIndexVisibility && !rows.Columns.Contains("IS_VISIBLE"))
                || (request.HasIndexExpression && !rows.Columns.Contains("EXPRESSION")))
            {
                return unavailable;
            }

            var nonUnique = Convert.ToString(rows.Rows[0]["NON_UNIQUE"], CultureInfo.InvariantCulture);

            if (nonUnique != "0" && nonUnique != "1")
            {
                return unavailable;
            }

            var definitions = new List<string>();
            var sequence = 0;

            foreach (DataRow row in rows.Rows)
            {
                sequence++;

                if (!string.Equals(Convert.ToString(row["TABLE_SCHEMA"]), request.SchemaNode, StringComparison.Ordinal)
                    || !string.Equals(Convert.ToString(row["TABLE_NAME"]), request.BaseTableName, StringComparison.Ordinal)
                    || !string.Equals(Convert.ToString(row["INDEX_NAME"]), request.IndexName, StringComparison.Ordinal)
                    || !string.Equals(Convert.ToString(row["INDEX_TYPE"]), "BTREE", StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(Convert.ToString(row["NON_UNIQUE"], CultureInfo.InvariantCulture), nonUnique, StringComparison.Ordinal)
                    || !int.TryParse(Convert.ToString(row["SEQ_IN_INDEX"], CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out var ordinal)
                    || ordinal != sequence
                    || (request.HasIndexVisibility && !string.Equals(Convert.ToString(row["IS_VISIBLE"]), "YES", StringComparison.OrdinalIgnoreCase))
                    || (rows.Columns.Contains("EXPRESSION") && !row.IsNull("EXPRESSION") && !string.IsNullOrEmpty(Convert.ToString(row["EXPRESSION"])))
                    || !string.IsNullOrEmpty(Convert.ToString(row["INDEX_COMMENT"])))
                {
                    return unavailable;
                }

                var column = Convert.ToString(row["COLUMN_NAME"]);
                var quoted = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.MySql, column);
                var direction = Convert.ToString(row["COLLATION"]);

                if (string.IsNullOrWhiteSpace(column) || string.IsNullOrEmpty(quoted)
                    || (direction != "A" && (direction != "D" || !request.HasIndexVisibility)))
                {
                    return unavailable;
                }

                if (!row.IsNull("SUB_PART"))
                {
                    if (!int.TryParse(Convert.ToString(row["SUB_PART"], CultureInfo.InvariantCulture), NumberStyles.None, CultureInfo.InvariantCulture, out var prefix) || prefix <= 0)
                    {
                        return unavailable;
                    }

                    quoted += $"({prefix.ToString(CultureInfo.InvariantCulture)})";
                }

                definitions.Add(direction == "D" ? quoted + " DESC" : quoted);
            }

            var sb = new StringBuilder();
            var keyword = nonUnique == "0" ? "UNIQUE INDEX" : "INDEX";
            var index = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.MySql, request.IndexName);
            var table = DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.MySql, request.SchemaNode, string.Empty, request.BaseTableName);

            sb.AppendLine("-- Ordinary Index definition from INFORMATION_SCHEMA.STATISTICS; see the table DDL for server-specific options.");
            sb.AppendLine($"CREATE {keyword} {index}");
            sb.AppendLine("USING BTREE");
            sb.AppendLine($"ON {table}");
            sb.AppendLine("(");

            for (var i = 0; i < definitions.Count; i++)
            {
                sb.AppendLine($"    {definitions[i]}{(i == definitions.Count - 1 ? string.Empty : ",")}");
            }

            sb.Append(");");

            return sb.ToString();
        }

        private static string BuildCreateIndexKeyword(string nonUnique, string indexType)
        {
            if (string.Equals(indexType, "FULLTEXT", StringComparison.OrdinalIgnoreCase))
            {
                return "FULLTEXT INDEX";
            }

            if (string.Equals(indexType, "SPATIAL", StringComparison.OrdinalIgnoreCase))
            {
                return "SPATIAL INDEX";
            }

            if (string.Equals(nonUnique, "0", StringComparison.OrdinalIgnoreCase))
            {
                return "UNIQUE INDEX";
            }

            return "INDEX";
        }

        private static string BuildUsingClause(string indexType)
        {
            if (string.IsNullOrWhiteSpace(indexType))
            {
                return string.Empty;
            }

            if (string.Equals(indexType, "BTREE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(indexType, "HASH", StringComparison.OrdinalIgnoreCase))
            {
                return $"USING {indexType.ToUpper()}";
            }

            return string.Empty;
        }
    }
}
