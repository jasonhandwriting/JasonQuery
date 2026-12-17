using JasonQuery.Core.Database.Connection;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;

namespace JasonQuery.Core.Database.DmlPreview
{
    internal static class DmlPreviewWhereConditionBuilder
    {
        public static DmlPreviewWhereConditionResult Build(DmlPreviewWhereConditionRequest request)
        {
            if (request == null || request.CurrentRow == null || request.OriginalTable == null || string.IsNullOrWhiteSpace(request.RowIdentityColumnName))
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.InvalidRequest);
            }

            //Do not resolve PostgreSQL row identity through DataColumnCollection's case-insensitive fallback.
            if (request.DataSourceType == DataSourceType.PostgreSql
                && (!TryGetExactColumn(request.CurrentRow.Table, request.RowIdentityColumnName, out _)
                    || !TryGetExactColumn(request.OriginalTable, request.RowIdentityColumnName, out _)))
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.OriginalRowNotFound);
            }

            if (!DmlPreviewOriginalRowResolver.TryResolve(request.CurrentRow, request.OriginalTable, request.RowIdentityColumnName, out DataRow originalRow))
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.OriginalRowNotFound);
            }

            if (request.HasDeclaredPrimaryKey)
            {
                return BuildPrimaryKeyCondition(request, originalRow);
            }

            return BuildPhysicalRowIdentifierCondition(request, originalRow);
        }

        private static DmlPreviewWhereConditionResult BuildPrimaryKeyCondition(DmlPreviewWhereConditionRequest request, DataRow originalRow)
        {
            var primaryKeyColumns = (request.PrimaryKeyColumns ?? Enumerable.Empty<DmlPreviewPrimaryKeyColumn>()).ToList();

            if (primaryKeyColumns.Count == 0)
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyMetadataMissing);
            }

            var isPostgreSql = request.DataSourceType == DataSourceType.PostgreSql;
            var nameComparer = isPostgreSql ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
            var normalizedNames = new HashSet<string>(nameComparer);

            foreach (var primaryKeyColumn in primaryKeyColumns)
            {
                if (primaryKeyColumn == null || string.IsNullOrWhiteSpace(primaryKeyColumn.ColumnName))
                {
                    return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyColumnNameMissing);
                }

                var keyName = isPostgreSql ? primaryKeyColumn.ColumnName : primaryKeyColumn.ColumnName.Trim();

                if (!normalizedNames.Add(keyName))
                {
                    return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.DuplicatePrimaryKeyColumn);
                }

                if (primaryKeyColumn.ColumnInfo == null)
                {
                    return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyColumnInfoMissing);
                }
            }

            var orderedColumns = primaryKeyColumns.OrderBy(column => column.OrdinalPosition)
                                                  .ThenBy
                                                   (
                                                       column => column.ColumnName,
                                                       nameComparer
                                                   )
                                                  .ToList();

            var conditions = new List<string>();
            var nullKeyword = request.UseUpperCaseKeywords ? "NULL" : "null";
            var isKeyword = request.UseUpperCaseKeywords ? " IS " : " is ";
            var andKeyword = request.UseUpperCaseKeywords ? "AND" : "and";

            foreach (var primaryKeyColumn in orderedColumns)
            {
                var columnName = isPostgreSql ? primaryKeyColumn.ColumnName : primaryKeyColumn.ColumnName.Trim();
                DataColumn valueColumn;

                if (isPostgreSql)
                {
                    if (!TryGetExactColumn(originalRow.Table, columnName, out valueColumn))
                    {
                        return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyValueColumnMissing);
                    }
                }
                else
                {
                    if (originalRow.Table == null || !originalRow.Table.Columns.Contains(columnName))
                    {
                        return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyValueColumnMissing);
                    }

                    valueColumn = originalRow.Table.Columns[columnName];
                }

                var rawValue = originalRow[valueColumn];
                var originalValue = rawValue == DBNull.Value ? "NULL" : rawValue?.ToString();

                var sqlValue = DmlPreviewSqlLiteralFormatter.Format
                               (
                                   new DmlPreviewLiteralFormatRequest
                                   {
                                       DataSourceType = request.DataSourceType,
                                       CellValue = originalValue,
                                       ColumnInfo = primaryKeyColumn.ColumnInfo,
                                       DefaultValue = string.Empty,
                                       AllowDefaultKeyword = false,
                                       UseUpperCaseKeywords = request.UseUpperCaseKeywords,
                                       NullValueIndicators = request.NullValueIndicators
                                   }
                               );

                if (string.IsNullOrWhiteSpace(sqlValue))
                {
                    return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyLiteralFormattingFailed);
                }

                var quotedColumnName = DmlPreviewSqlBuilder.QuoteIdentifier(request.DataSourceType, columnName);

                if (string.IsNullOrWhiteSpace(quotedColumnName))
                {
                    return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyColumnNameMissing);
                }

                if (string.Equals(sqlValue, nullKeyword, StringComparison.OrdinalIgnoreCase))
                {
                    conditions.Add($"{quotedColumnName}{isKeyword}{nullKeyword}");
                }
                else
                {
                    conditions.Add($"{quotedColumnName} = {sqlValue}");
                }
            }

            if (conditions.Count != orderedColumns.Count)
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PrimaryKeyMetadataMissing);
            }

            var condition = string.Join($"\r\n   {andKeyword} ", conditions);

            return DmlPreviewWhereConditionResult.Succeeded(condition, DmlPreviewWhereConditionSource.PrimaryKey);
        }

        //DataColumnCollection.Contains and its string indexer can accept a case-insensitive match.
        internal static bool TryGetExactColumn(DataTable table, string columnName, out DataColumn column)
        {
            column = null;

            if (table == null || string.IsNullOrEmpty(columnName))
            {
                return false;
            }

            foreach (DataColumn candidate in table.Columns)
            {
                if (!string.Equals(candidate.ColumnName, columnName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (column != null)
                {
                    column = null;
                    return false;
                }

                column = candidate;
            }

            return column != null;
        }

        private static DmlPreviewWhereConditionResult BuildPhysicalRowIdentifierCondition(DmlPreviewWhereConditionRequest request, DataRow originalRow)
        {
            string physicalIdentifierName;

            switch (request.DataSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        physicalIdentifierName = request.UseUpperCaseKeywords ? "ROWID" : "rowid";
                        break;
                    }
                case DataSourceType.PostgreSql:
                    {
                        physicalIdentifierName = request.UseUpperCaseKeywords ? "CTID" : "ctid";
                        break;
                    }
                default:
                    {
                        return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PhysicalRowIdentifierNotSupported);
                    }
            }

            if (originalRow.Table == null || !originalRow.Table.Columns.Contains(request.RowIdentityColumnName))
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PhysicalRowIdentifierMissing);
            }

            var value = originalRow[request.RowIdentityColumnName];

            if (value == null || value == DBNull.Value)
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PhysicalRowIdentifierMissing);
            }

            var physicalIdentifierValue = value.ToString();

            if (string.IsNullOrEmpty(physicalIdentifierValue))
            {
                return DmlPreviewWhereConditionResult.Failed(DmlPreviewWhereConditionFailureKind.PhysicalRowIdentifierMissing);
            }

            var escapedValue = DmlPreviewSqlLiteralFormatter.EscapeSqlString(physicalIdentifierValue);

            return DmlPreviewWhereConditionResult.Succeeded($"{physicalIdentifierName} = '{escapedValue}'", DmlPreviewWhereConditionSource.PhysicalRowIdentifier);
        }
    }
}
