using JasonQuery.Core.Config;
using JasonQuery.Core.Data;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Core.SchemaExplorer.LazyLoading;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.Core.Text;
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
        private bool DisplayInfo_SqlServer(SchemaExplorerSelectionInfo selection)
        {
            var schemaNode = selection.SchemaNode;
            var schemaType = selection.SchemaType;
            var schemaName = selection.SchemaName;
            var schemaDbo = selection.SchemaDbo;
            var objectId = selection.ObjectId;
            var createDate = selection.CreateDate;
            var modifyDate = selection.ModifyDate;

            tabSettings.TabVisible = false;
            tabSqlPreview.TabVisible = false;

            lblTableName01.Text = schemaName;
            lblTableName02.Text = schemaName;
            tabData.Text = $"{tabData.Tag} - {schemaName}";

            var sql = string.Empty;
            var sbSql = new StringBuilder();
            var script = string.Empty;

            switch (schemaType)
            {
                case SchemaObjectNames.Tables:
                    {
                        tabTableStructure.TabVisible = true;
                        tabView100RowsTop.TabVisible = false;
                        tabSettings.TabVisible = true;
                        tabData.TabVisible = true;
                        _selectedTableName = schemaName;

                        var filter = GetSetTableFilter(_selectedTableName);

                        if (!string.IsNullOrEmpty(filter))
                        {
                            btnFilterData.Visible = false;
                            btnFilterRedData.Visible = true;
                            btnFilterData.Tag = filter;
                        }
                        else
                        {
                            btnFilterData.Visible = true;
                            btnFilterRedData.Visible = false;
                            btnFilterData.Tag = string.Empty;
                        }

                        if (IsLazyTab(SchemaBrowserLazyTab.SqlPane))
                        {
                            script = DatabaseSqlExecutor.GetCreateScript_SqlServer(schemaType, schemaNode, schemaDbo, schemaName, objectId);
                            break;
                        }

                        if (!TryPrepareSqlServerBrowserReadConnection(selection))
                        {
                            MessageBox.Show(SqlServerBrowserTargetUnavailable, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                            return true;
                        }

                        InvalidateSqlServerBrowserLoadedTarget();

                        tsData.Enabled = false;

                        //查詢前 500筆資料
                        var dataFilter = IsLazyTab(SchemaBrowserLazyTab.TableData) ? TextHelper.GetSafeString(btnFilterData.Tag) : string.Empty;

                        sql = BuildTableDataPreviewSql(schemaNode, schemaDbo, schemaName, dataFilter, out var rawObjectName, out var qualifiedName, out var connectionId);

                        if (string.IsNullOrEmpty(sql) || !IsSqlServerBrowserConnectionCurrent(connectionId))
                        {
                            MessageBox.Show(SqlServerBrowserTargetUnavailable, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                            return true;
                        }

                        var pageLength = IsLazyTab(SchemaBrowserLazyTab.TableData) ? 500 : 0;
                        var queryContext = CreateSchemaBrowserTraceContext(_schemaBrowserLazyRequestedTab);
                        DataTable tableData;
                        DataTable rawSchemaTable;
                        string errorMessage;

                        //Keep the old Grid/baseline intact until both data and target metadata have been retrieved.
                        using (TraceLogger.Time("SchemaBrowser", "Query.Total", queryContext))
                        {
                            tableData = MyGlobal.SqlServerReader.ExecuteQueryPaged100Rows(sql, 0, pageLength, out errorMessage, out rawSchemaTable);
                            queryContext.ReturnedRows = tableData?.Rows.Count;
                            queryContext.ColumnCount = tableData?.Columns.Count;
                        }

                        if (!IsSqlServerBrowserConnectionCurrent(connectionId))
                        {
                            MessageBox.Show(SqlServerBrowserTargetUnavailable, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);

                            return true;
                        }

                        if (!string.IsNullOrEmpty(errorMessage) || tableData == null || rawSchemaTable == null)
                        {
                            if (!string.IsNullOrEmpty(errorMessage) && errorMessage.StartsWith("Invalid object name:", StringComparison.OrdinalIgnoreCase))
                            {
                                var message = LocalizationHelper.GetLanguageString("Table does not exist!", "Global", "Global", "msg", "TableNotExist", "Text");

                                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                            }
                            else
                            {
                                MessageBox.Show(string.IsNullOrEmpty(errorMessage) ? SqlServerBrowserTargetUnavailable : FormatSqlServerBrowserErrorForDisplay(errorMessage), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                            }

                            return true;
                        }
                        else
                        {
                            //Use the same verified database/schema/raw object for row locator metadata.
                            var catalog = QuoteSqlServerBrowserRawIdentifier(schemaNode);
                            var schemaLiteral = QuoteSqlServerBrowserMetadataLiteral(schemaDbo);
                            var objectLiteral = QuoteSqlServerBrowserMetadataLiteral(rawObjectName);

                            sbSql.Clear();

                            SqlTraceHelper.AppendHeader(sbSql, "---Get Constraint Information");

                            sbSql.AppendLine("SELECT col.Column_Name AS ColumnName, col.Ordinal_Position, con.Constraint_Name AS ConstraintName, con.Constraint_Type AS ConstraintType");
                            sbSql.AppendLine($"  FROM {catalog}.INFORMATION_SCHEMA.KEY_COLUMN_USAGE col");
                            sbSql.AppendLine($"  JOIN {catalog}.INFORMATION_SCHEMA.TABLE_CONSTRAINTS con ON col.CONSTRAINT_CATALOG = con.CONSTRAINT_CATALOG AND col.CONSTRAINT_SCHEMA = con.CONSTRAINT_SCHEMA AND col.CONSTRAINT_NAME = con.CONSTRAINT_NAME");
                            sbSql.AppendLine("   AND col.TABLE_CATALOG = con.TABLE_CATALOG AND col.TABLE_SCHEMA = con.TABLE_SCHEMA AND col.TABLE_NAME = con.TABLE_NAME");
                            sbSql.AppendLine($" WHERE col.TABLE_SCHEMA = {schemaLiteral} AND col.TABLE_NAME = {objectLiteral}");
                            sbSql.Append(" ORDER BY col.Ordinal_Position;");

                            var dtConstraint = MyGlobal.SqlServerReader.ExecuteQueryToDataTable(sbSql.ToString(), false);

                            if (dtConstraint == null || !IsSqlServerBrowserConnectionCurrent(connectionId))
                            {
                                MessageBox.Show(SqlServerBrowserTargetUnavailable, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);

                                return true;
                            }

                            var constraintMap = (dtConstraint?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                                .GroupBy
                                 (
                                     row => row.GetSafeString("ColumnName")
                                 )
                                .ToDictionary
                                 (
                                     g => g.Key,
                                     g => (
                                              ConstraintName: g.First()["ConstraintName"]?.ToString(),
                                              ConstraintType: g.First()["ConstraintType"]?.ToString()
                                          )
                                 ) ?? new Dictionary<string, (string ConstraintName, string ConstraintType)>();

                            #region 20240818 取得 SQL Server 此 Table 的所有主鍵
                            var primaryKeyTable = dtConstraint.Clone();

                            var primaryKeyRows = (dtConstraint.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                                                  .Where
                                                   (
                                                       r => string.Equals(r.Field<string>("ConstraintType"), "PRIMARY KEY", StringComparison.OrdinalIgnoreCase)
                                                   );

                            foreach (var row in primaryKeyRows)
                            {
                                primaryKeyTable.ImportRow(row);
                            }
                            #endregion

                            //取得所有欄位資訊 (包含 DefaultValue)
                            sbSql.Clear();

                            SqlTraceHelper.AppendHeader(sbSql, "---Get Column Information");

                            sbSql.AppendLine($"SELECT u.*, u.Column_Name AS ColumnName, u.Is_Nullable AS Nullable, u.Column_Default AS DefaultValue FROM {catalog}.INFORMATION_SCHEMA.COLUMNS u");
                            sbSql.AppendLine($" WHERE TABLE_SCHEMA = {schemaLiteral} AND TABLE_NAME = {objectLiteral}");
                            sbSql.Append(" ORDER BY Ordinal_Position;");

                            var dtColumnInfo = MyGlobal.SqlServerReader.ExecuteQueryToDataTable(sbSql.ToString(), false);

                            if (dtColumnInfo == null || dtColumnInfo.Rows.Count == 0 || !IsSqlServerBrowserConnectionCurrent(connectionId))
                            {
                                MessageBox.Show(SqlServerBrowserTargetUnavailable, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);

                                return true;
                            }
                            else
                            {
                                //Publish only after the complete SQL Server read has succeeded on the verified receipt.
                                _dtRawSchemaTable = rawSchemaTable;
                                _dtSqlServerPrimaryKeyTable = primaryKeyTable;

                                CreateTableSchemaTable();

                                if (pageLength == 0)
                                {
                                    _dtTableData = tableData;

                                    PrepareSchemaColumnInfoCollector(rawSchemaTable);
                                }
                                else
                                {
                                    ArrangeDataTable(c1GridData, tableData, rawSchemaTable, false);
                                }

                                foreach (DataRow dr in dtColumnInfo?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                                {
                                    var columnName = dr.GetSafeString("Column_Name");

                                    //20260502 透過 columnInfoCollector，取得完整的 DataType
                                    if (_columnInfoCollector != null && _columnInfoCollector.TryGet(columnName, out var columnInfo))
                                    {
                                        var row = _dtStructuredSchemaTable.NewRow();

                                        row["ColumnName"] = columnName;
                                        row["ID"] = dr.GetSafeString("Ordinal_Position");
                                        row["DataType"] = columnInfo.FullDataType;

                                        var constraintInfo = string.Empty;

                                        if (constraintMap.TryGetValue(columnName, out var constraint))
                                        {
                                            var constraintName = constraint.ConstraintName;
                                            var constraintType = constraint.ConstraintType;
                                            var temp2 = string.IsNullOrEmpty(constraintType) ? string.Empty : ", " + constraintType;

                                            constraintInfo = $"{constraintName}{temp2}";
                                        }

                                        row["ConstraintInfo"] = constraintInfo;

                                        //20260510 移除包住整個字串的外層成對小括號
                                        var defaultValue = dr.GetSafeString("DefaultValue"); //20260524 此處不能直接使用 columnInfo.ColumnDefaultValue

                                        defaultValue = TextHelper.RemoveEnclosingParentheses(defaultValue, trimOuterWhiteSpace: true);

                                        row["Default"] = defaultValue;
                                        row["Nullable"] = dr.GetSafeString("Is_Nullable");
                                        row["Comments"] = dr.GetSafeString("Comments");

                                        _dtStructuredSchemaTable.Rows.Add(row);
                                    }
                                }

                                c1GridStructure.DataSource = _dtStructuredSchemaTable;

                                if (IsLazyTab(SchemaBrowserLazyTab.TableData))
                                {
                                    PrepareLoadedTableDataForEditing();
                                }

                                GridHelper.ResizeGridColumnWidth(c1GridStructure, "c1GridStructure");
                                GridHelper.SetGridHeaderLine(c1GridStructure);
                                GridHelper.ReplaceColumnCaptionByLanguageInfo(c1GridStructure, GetType().Name);
                                c1GridStructure.Splits[0].DisplayColumns[0].FetchStyle = true;
                                GridHelper.ResizeGridColumnWidth(c1GridColumns);
                                GridHelper.SetGridHeaderLine(c1GridColumns);
                                ApplyLocalizedGridColumnCaptions(c1GridColumns, "gridheader");
                                GridHelper.ResizeGridColumnWidth(c1GridData);
                                GridHelper.SetGridHeaderLine(c1GridData);

                                if (IsLazyTab(SchemaBrowserLazyTab.TableData))
                                {
                                    SetGridFormat();

                                    //Publish the edit target only after data, metadata and formatting succeeded.
                                    if (!IsSqlServerBrowserConnectionCurrent(connectionId))
                                    {
                                        tsData.Enabled = false;
                                        return true;
                                    }

                                    _sqlServerLoadedTargetConnectionId = connectionId;
                                    _sqlServerLoadedTargetName = qualifiedName;
                                    _sqlServerLoadedTargetObjectId = selection.ObjectId;

                                    RefreshBrowserWriteabilitySnapshot();
                                    CheckButtonsStatus();
                                }
                            }
                        }

                        break;
                    }
                case SchemaObjectNames.Views:
                    {
                        tabView100RowsTop.Tag = schemaName;
                        tabView100RowsTop.TabVisible = true;

                        if (IsLazyTab(SchemaBrowserLazyTab.SqlPane))
                        {
                            script = DatabaseSqlExecutor.GetCreateScript_SqlServer(schemaType, schemaNode, schemaDbo, schemaName, objectId);
                        }
                        else if (IsLazyTab(SchemaBrowserLazyTab.ViewData))
                        {
                            if (!TryPrepareSqlServerBrowserReadConnection(selection)
                                || !TryResolveSqlServerBrowserQualifiedName(selection, out var viewName, out _, out var viewConnectionId)
                                || !IsSqlServerBrowserConnectionCurrent(viewConnectionId))
                            {
                                MessageBox.Show(SqlServerBrowserTargetUnavailable, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                                return true;
                            }

                            sbSql.Clear();

                            SqlTraceHelper.AppendHeader(sbSql, "---Get the First 100 Records (Using Devart ExecutePageReader)");

                            sbSql.Append($"SELECT * FROM {viewName}");
                            sql = sbSql.ToString();

                            var viewError = ExecuteQuery100Rows(sql, 0, 100);

                            if (!string.IsNullOrEmpty(viewError) || !IsSqlServerBrowserConnectionCurrent(viewConnectionId))
                            {
                                c1Grid100RowsTop.DataSource = null;
                                MessageBox.Show(string.IsNullOrEmpty(viewError) ? SqlServerBrowserTargetUnavailable : FormatSqlServerBrowserErrorForDisplay(viewError), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);

                                return true;
                            }
                        }

                        break;
                    }
                case SchemaObjectNames.Functions:
                case SchemaObjectNames.Triggers:
                case SchemaObjectNames.Procedures:
                case SchemaObjectNames.Indexes:
                    {
                        script = DatabaseSqlExecutor.GetCreateScript_SqlServer(schemaType, schemaNode, schemaDbo, schemaName, objectId);
                        break;
                    }
            }

            if (IsLazyTab(SchemaBrowserLazyTab.SqlPane))
            {
                editorSqlPane.ReadOnly = false;
                editorSqlPane.Text = script;
                editorSqlPane.ReadOnly = true;
                editorSqlPane.Focus();
            }

            return false;
        }
    }
}
