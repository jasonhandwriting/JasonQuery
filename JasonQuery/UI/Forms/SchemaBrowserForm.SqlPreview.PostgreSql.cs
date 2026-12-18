using C1.Win.C1TrueDBGrid;
using JasonLibrary.Core;
using JasonLibrary.Core.Schema;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DmlPreview;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.UI.Helpers;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private List<string> _postgreSqlPreviewStatements;

        private void ClearPostgreSqlPreview()
        {
            _postgreSqlPreviewStatements = null;
            editorSqlPreview.ReadOnly = false;
            editorSqlPreview.Text = string.Empty;
            editorSqlPreview.ReadOnly = true;
            btnApplyEditSqlPreview.Enabled = false;
        }

        private string RejectPostgreSqlPreview()
        {
            ClearPostgreSqlPreview();
            Cursor = Cursors.Default;
            MessageBox.Show("The PostgreSQL table, column or original row could not be verified. No SQL batch was generated. Review your changes or refresh the table.", AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);

            return string.Empty;
        }

        private DataRow ResolvePostgreSqlGridRow(int displayRowIndex)
        {
            if (displayRowIndex < 0)
            {
                return null;
            }

            var view = c1GridData.GetDataBoundItem(displayRowIndex) as DataRowView;

            return view != null && IsUsableTableDataRow(view.Row) && ReferenceEquals(view.Row.Table, _dtTableData) ? view.Row : null;
        }

        private bool TryGetPostgreSqlBrowserColumn(string name, out ColumnInfo info)
        {
            info = null;

            return IsPostgreSqlBrowserWriteTargetCurrent() && _columnInfoCollector != null
                   && _columnInfoCollector.TryGet(name, SchemaNode, _selectedTableName, out info);
        }

        private bool IsPostgreSqlBrowserWriteTargetCurrent()
        {
            var selection = _currentSchemaBrowserSelection;

            return _currentSourceType == DataSourceType.PostgreSql && DatabaseSqlExecutor.CurrentDataSource == DataSourceType.PostgreSql
                   && selection != null && selection.SourceType == DataSourceType.PostgreSql && selection.CanDisplayObject
                   && string.Equals(selection.SchemaType, SchemaObjectNames.Tables, StringComparison.Ordinal)
                   && string.Equals(selection.SchemaNode, SchemaNode, StringComparison.Ordinal)
                   && string.Equals(selection.SchemaName, _selectedTableName, StringComparison.Ordinal);
        }

        private IReadOnlyList<DmlPreviewPrimaryKeyColumn> GetPostgreSqlBrowserPrimaryKeys(DataTable table)
        {
            if (table == null || _columnInfoCollector == null || !IsPostgreSqlBrowserWriteTargetCurrent())
            {
                return null;
            }

            if (_dtStructuredSchemaTable == null || !_dtStructuredSchemaTable.Columns.Contains("ColumnName")
                || !DmlPreviewWhereConditionBuilder.TryGetExactColumn(table, MyGlobal.Row_Id_PK_JQ, out _)
                || !DmlPreviewWhereConditionBuilder.TryGetExactColumn(table, _identifyColumnName, out _))
            {
                return null;
            }

            var catalogNames = new HashSet<string>(StringComparer.Ordinal);

            foreach (DataRow row in _dtStructuredSchemaTable.Rows)
            {
                var name = row.GetSafeString("ColumnName");

                if (string.IsNullOrWhiteSpace(name) || !catalogNames.Add(name)
                    || string.Equals(name, MyGlobal.Row_Id_PK_JQ, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(name, _identifyColumnName, StringComparison.OrdinalIgnoreCase)
                    || !DmlPreviewWhereConditionBuilder.TryGetExactColumn(table, name, out _))
                {
                    return null;
                }
            }

            if (catalogNames.Count == 0 || catalogNames.Count != table.Columns.Count - 2)
            {
                return null;
            }

            foreach (DataColumn column in table.Columns)
            {
                if (string.Equals(column.ColumnName, MyGlobal.Row_Id_PK_JQ, StringComparison.Ordinal) || string.Equals(column.ColumnName, _identifyColumnName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!catalogNames.Contains(column.ColumnName) || !TryGetPostgreSqlBrowserColumn(column.ColumnName, out _))
                {
                    return null;
                }
            }

            var keys = new List<DmlPreviewPrimaryKeyColumn>();

            foreach (var info in _columnInfoCollector.GetAll())
            {
                if (info == null || !string.Equals(info.BaseSchemaName, SchemaNode, StringComparison.Ordinal)
                    || !string.Equals(info.BaseTableName, _selectedTableName, StringComparison.Ordinal))
                {
                    continue;
                }

                //The CTID projection may itself carry base-table metadata. Real catalog columns were checked above.
                if (string.Equals(info.ColumnName, MyGlobal.Row_Id_PK_JQ, StringComparison.Ordinal)
                    || string.Equals(info.ColumnName, _identifyColumnName, StringComparison.Ordinal))
                {
                    continue;
                }

                if (!info.IsPrimaryKey)
                {
                    continue;
                }

                if (!DmlPreviewWhereConditionBuilder.TryGetExactColumn(table, info.ColumnName, out _))
                {
                    return null;
                }

                keys.Add(new DmlPreviewPrimaryKeyColumn
                {
                    ColumnName = info.ColumnName,
                    ColumnInfo = info,
                    OrdinalPosition = GetBinaryColumnOrdinal(info.ColumnName)
                });
            }

            return keys;
        }

        private string GenerateSqlPreview_PostgreSql()
        {
            ClearPostgreSqlPreview();
            Cursor = Cursors.WaitCursor;

            var insertStatements = new List<string>();
            var deleteStatements = new List<string>();
            var updateStatements = new List<string>();
            var isUpperCase = MyLibrary.SqlFormatterConvertCaseForKeywordsCase == 1;
            var tableName = DmlPreviewSqlBuilder.BuildTableName(DataSourceType.PostgreSql, SchemaNode, _selectedTableName);

            var dt = c1GridData.GetDataTableSourceOrNull();

            if (dt == null || dt.Rows.Count == 0)
            {
                editorSqlPreview.ReadOnly = false;
                editorSqlPreview.Text = string.Empty;
                editorSqlPreview.ReadOnly = true;

                Cursor = Cursors.Default;
                return editorSqlPreview.Text;
            }

            if (string.IsNullOrEmpty(tableName) || !ReferenceEquals(dt, _dtTableData) || GetPostgreSqlBrowserPrimaryKeys(dt) == null)
            {
                return RejectPostgreSqlPreview();
            }

            var defaultValueMap = BuildDefaultValueMap();

            Dictionary<string, string> BuildDefaultValueMap()
            {
                if (_dtStructuredSchemaTable == null || _dtStructuredSchemaTable.Rows.Count == 0)
                {
                    return new Dictionary<string, string>();
                }

                if (!_dtStructuredSchemaTable.Columns.Contains("ColumnName") || !_dtStructuredSchemaTable.Columns.Contains("Default"))
                {
                    return new Dictionary<string, string>();
                }

                return _dtStructuredSchemaTable.AsEnumerable()
                                               .Where
                                                (
                                                    row => !string.IsNullOrWhiteSpace(row.GetSafeString("ColumnName"))
                                                )
                                               .GroupBy
                                                (
                                                    row => row.GetSafeString("ColumnName")
                                                )
                                               .ToDictionary
                                                (
                                                    group => group.Key,
                                                    group => group.First().GetSafeString("Default"),
                                                    StringComparer.Ordinal
                                                );
            }

            string GetDefaultValue(string columnName)
            {
                return defaultValueMap.TryGetValue(columnName, out var defaultValue) ? defaultValue : string.Empty;
            }

            bool IsNewOrCloneOperation(string operationMode)
            {
                return _operationModeNewClone.Contains(operationMode);
            }

            string ConvertPostgreSqlCellValueToSqlLiteral(string cellValue, ColumnInfo columnInfo, string defaultValue, bool allowDefaultKeyword = true)
            {
                return DmlPreviewSqlLiteralFormatter.Format
                       (
                           new DmlPreviewLiteralFormatRequest
                           {
                               DataSourceType = DataSourceType.PostgreSql,
                               CellValue = cellValue,
                               ColumnInfo = columnInfo,
                               DefaultValue = defaultValue,
                               AllowDefaultKeyword = allowDefaultKeyword,
                               UseUpperCaseKeywords = isUpperCase,
                               NullValueIndicators = MyGlobal.AllowedNullValueIndicators
                           }
                       );
            }

            bool HasAnyInsertValue(DataRow dataRow)
            {
                var columnCount = dt.Columns.Count - 1;

                for (var i = 1; i < columnCount; i++)
                {
                    var value = dataRow[i]?.ToString();

                    if (!string.IsNullOrEmpty(value))
                    {
                        return true;
                    }
                }

                return false;
            }

            string BuildPostgreSqlWhereCondition(DataRow currentRow)
            {
                var primaryKeyColumns = GetPostgreSqlBrowserPrimaryKeys(currentRow?.Table);

                if (primaryKeyColumns == null)
                {
                    return string.Empty;
                }

                var result = DmlPreviewWhereConditionBuilder.Build
                             (
                                 new DmlPreviewWhereConditionRequest
                                 {
                                     DataSourceType = DataSourceType.PostgreSql,
                                     CurrentRow = currentRow,
                                     OriginalTable = _dtOriginalTableData,
                                     RowIdentityColumnName = MyGlobal.Row_Id_PK_JQ,
                                     HasDeclaredPrimaryKey = primaryKeyColumns.Count > 0,
                                     PrimaryKeyColumns = primaryKeyColumns,
                                     UseUpperCaseKeywords = isUpperCase,
                                     NullValueIndicators = MyGlobal.AllowedNullValueIndicators
                                 }
                             );

                return result.Success ? result.Condition : string.Empty;
            }

            for (var row = 0; row < dt.Rows.Count; row++) //處理 Delete / Insert
            {
                var dataRow = dt.Rows[row];
                var operationMode = dataRow.GetSafeString(_identifyColumnName);

                if (string.IsNullOrEmpty(operationMode))
                {
                    continue;
                }

                if (string.Equals(operationMode, "DEL", StringComparison.OrdinalIgnoreCase))
                {
                    var whereConditionString = BuildPostgreSqlWhereCondition(dataRow);

                    if (string.IsNullOrWhiteSpace(whereConditionString))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    var deleteSql = DmlPreviewSqlBuilder.BuildDelete(tableName, whereConditionString, isUpperCase);

                    if (string.IsNullOrEmpty(deleteSql))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    deleteStatements.Add(deleteSql);
                    continue;
                }

                if (!IsNewOrCloneOperation(operationMode))
                {
                    return RejectPostgreSqlPreview();
                }

                if (!HasAnyInsertValue(dataRow))
                {
                    continue; //整列都是空的，忽略不處理！
                }

                var insertFields = new StringBuilder();
                var insertValues = new StringBuilder();

                foreach (C1DataColumn column in c1GridData.Columns)
                {
                    var columnName = column.DataField;

                    if (string.Equals(columnName, MyGlobal.Row_Id_PK_JQ, StringComparison.Ordinal) || string.Equals(columnName, _identifyColumnName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (!TryGetPostgreSqlBrowserColumn(columnName, out var columnInfo))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    if (!IsTableDataColumnEditable(columnInfo))
                    {
                        continue; //如果欄位不支援更新，就略過不處理
                    }

                    var quotedColumnName = DmlPreviewSqlBuilder.QuoteIdentifier(DataSourceType.PostgreSql, columnName);

                    if (string.IsNullOrEmpty(quotedColumnName) || !DmlPreviewWhereConditionBuilder.TryGetExactColumn(dataRow.Table, columnName, out var valueColumn))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    var defaultValue = GetDefaultValue(columnName);
                    var cellValue = Convert.ToString(dataRow[valueColumn]);
                    var sqlValue = ConvertPostgreSqlCellValueToSqlLiteral(cellValue, columnInfo, defaultValue);

                    if (string.IsNullOrWhiteSpace(sqlValue))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    insertFields.Append($"{quotedColumnName}, ");
                    insertValues.Append($"{sqlValue}, ");
                }

                var fields = insertFields.ToString().TrimEnd(',', ' ');
                var values = insertValues.ToString().TrimEnd(',', ' ');

                if (string.IsNullOrWhiteSpace(fields))
                {
                    return RejectPostgreSqlPreview();
                }

                var insertSql = DmlPreviewSqlBuilder.BuildInsert(tableName, fields, values, isUpperCase);

                if (string.IsNullOrEmpty(insertSql))
                {
                    return RejectPostgreSqlPreview();
                }

                insertStatements.Add(insertSql);
            }

            if (_modifiedCells.Count > 0) //處理 Update Cells
            {
                var modifiedRowGroups = GetModifiedCellDisplayRowGroups().ToList();

                if (modifiedRowGroups.Sum(group => group.Count()) != _modifiedCells.Count)
                {
                    return RejectPostgreSqlPreview();
                }

                foreach (var rowGroup in modifiedRowGroups)
                {
                    var rowIndex = rowGroup.Key;
                    var dataRow = ResolvePostgreSqlGridRow(rowIndex);

                    if (!IsUsableTableDataRow(dataRow))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    var operationMode = dataRow.GetSafeString(_identifyColumnName);

                    if (!string.IsNullOrEmpty(operationMode))
                    {
                        continue; //新增、複製、刪除列已由 Insert/Delete 區塊處理
                    }

                    var updateColumnNameAndValue = new StringBuilder();

                    foreach (var cell in rowGroup)
                    {
                        var columnIndex = cell.X;

                        if (columnIndex < 0 || columnIndex >= c1GridData.Columns.Count)
                        {
                            return RejectPostgreSqlPreview();
                        }

                        var columnName = c1GridData.Columns[columnIndex].DataField;

                        if (string.Equals(columnName, MyGlobal.Row_Id_PK_JQ, StringComparison.Ordinal) || string.Equals(columnName, _identifyColumnName, StringComparison.Ordinal))
                        {
                            continue;
                        }

                        if (!TryGetPostgreSqlBrowserColumn(columnName, out var columnInfo))
                        {
                            return RejectPostgreSqlPreview();
                        }

                        if (!IsTableDataColumnEditable(columnInfo))
                        {
                            return RejectPostgreSqlPreview();
                        }

                        var quotedColumnName = DmlPreviewSqlBuilder.QuoteIdentifier(DataSourceType.PostgreSql, columnName);

                        if (string.IsNullOrEmpty(quotedColumnName) || !DmlPreviewWhereConditionBuilder.TryGetExactColumn(dataRow.Table, columnName, out var valueColumn))
                        {
                            return RejectPostgreSqlPreview();
                        }

                        var defaultValue = GetDefaultValue(columnName);
                        var cellValue = Convert.ToString(dataRow[valueColumn]);
                        var sqlValue = ConvertPostgreSqlCellValueToSqlLiteral(cellValue, columnInfo, defaultValue);

                        if (string.IsNullOrWhiteSpace(sqlValue))
                        {
                            return RejectPostgreSqlPreview();
                        }

                        updateColumnNameAndValue.AppendLine($"{new string(' ', 7)}{quotedColumnName} = {sqlValue},");
                    }

                    if (updateColumnNameAndValue.Length == 0)
                    {
                        continue;
                    }

                    var setClause = updateColumnNameAndValue.ToString().TrimEnd('\r', '\n').TrimEnd(',');
                    var whereConditionString = BuildPostgreSqlWhereCondition(dataRow);

                    if (string.IsNullOrWhiteSpace(whereConditionString))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    var updateSql = DmlPreviewSqlBuilder.BuildUpdate(tableName, setClause.Trim(), whereConditionString, isUpperCase);

                    if (string.IsNullOrEmpty(updateSql))
                    {
                        return RejectPostgreSqlPreview();
                    }

                    updateStatements.Add(updateSql);
                }
            }

            editorSqlPreview.ReadOnly = false;

            var statements = deleteStatements.Concat(insertStatements).Concat(updateStatements).ToList();

            editorSqlPreview.Text = string.Join("\r\n\r\n", statements);
            editorSqlPreview.ReadOnly = true;

            _postgreSqlPreviewStatements = statements;
            btnApplyEditSqlPreview.Enabled = btnApplyEditData.Enabled;
            Cursor = Cursors.Default;

            return editorSqlPreview.Text;
        }
    }
}
