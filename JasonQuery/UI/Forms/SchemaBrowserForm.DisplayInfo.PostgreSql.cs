using JasonQuery.Core.Config;
using JasonQuery.Core.Data;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Data.Dictionaries;
using JasonQuery.Core.Database.CreateScript.PostgreSql;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DmlPreview;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table;
using JasonQuery.Core.Localization;
using JasonQuery.Core.SchemaExplorer.LazyLoading;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.Core.Text;
using JasonQuery.UI.Helpers;
using System;
using System.Data;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private bool DisplayInfo_PostgreSql(SchemaExplorerSelectionInfo selection)
        {
            var schemaNode = selection.SchemaNode;
            var schemaType = selection.SchemaType;
            var schemaName = selection.SchemaName;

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
                            script = DatabaseSqlExecutor.GetCreateScript_PostgreSql(schemaNode, schemaType, schemaName);
                            script = PostgreSqlCreateTableScriptBeautifier.Beautify(script);
                            break;
                        }

                        CreateTableSchemaTable();

                        //查詢前 500筆資料
                        var dataFilter = IsLazyTab(SchemaBrowserLazyTab.TableData) ? TextHelper.GetSafeString(btnFilterData.Tag) : string.Empty;

                        sql = BuildTableDataPreviewSql(selection, dataFilter);

                        if (string.IsNullOrEmpty(sql))
                        {
                            return true;
                        }

                        var pageLength = IsLazyTab(SchemaBrowserLazyTab.TableData) ? 500 : 0;
                        var errorMessage = ExecuteQuery100Rows(sql, 0, pageLength, false, false);

                        if (!string.IsNullOrEmpty(errorMessage))
                        {
                            if (errorMessage.StartsWith("42P01:", StringComparison.Ordinal))
                            {
                                var message = LocalizationHelper.GetLanguageString("Table does not exist!", "Global", "Global", "msg", "TableNotExist", "Text");

                                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                            }
                            else
                            {
                                MessageBox.Show(errorMessage, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                            }

                            return true;
                        }
                        else
                        {
                            if (IsLazyTab(SchemaBrowserLazyTab.TableData))
                            {
                                PrepareLoadedTableDataForEditing();
                            }

                            //取得 Constraint 資訊
                            sql = PostgreSqlTableSqlBuilder.BuildGetTableConstraintsSql(schemaNode, schemaName);

                            var dtConstraint = new DataTable();

                            if (!CanReadBrowserTableOnCurrentConnection())
                            {
                                return true;
                            }

                            dtConstraint = MyGlobal.PostgreSqlReader.ExecuteBrowserMetadataQueryToDataTable(sql);

                            if (dtConstraint == null)
                            {
                                return true;
                            }

                            var constraintMap = (dtConstraint.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                                                .GroupBy
                                                 (
                                                     row =>
                                                     (
                                                         TableName: row.Field<string>("TableName"),
                                                         ColumnName: row.Field<string>("ColumnName")
                                                     )
                                                 )
                                                .ToDictionary
                                                 (
                                                     g => g.Key,
                                                     g => $"{g.First()["ConstraintInfo"]}"
                                                 );

                            //取得欄位資訊 (包含 Default Value)
                            sql = PostgreSqlTableColumnInfoSqlBuilder.BuildColumnInfoIncludeDefaultValue(schemaNode, schemaName);

                            var dtColumnInfo = new DataTable();

                            if ((_isRefreshingTableData || IsLazyTab(SchemaBrowserLazyTab.TableData)) && !CanReadBrowserTableOnCurrentConnection())
                            {
                                return true;
                            }

                            dtColumnInfo = MyGlobal.PostgreSqlReader.ExecuteBrowserMetadataQueryToDataTable(sql);

                            if (dtColumnInfo == null || dtColumnInfo.Rows.Count == 0)
                            {
                                return true;
                            }

                            if (dtColumnInfo.AsEnumerable().Any(row => string.Equals(row.GetSafeString("ColumnName"), MyGlobal.Row_Id_PK_JQ, StringComparison.OrdinalIgnoreCase)
                                                                       || string.Equals(row.GetSafeString("ColumnName"), _identifyColumnName, StringComparison.OrdinalIgnoreCase)))
                            {
                                _tableApplyRequiresReload = true;
                                SetApplyCancelButtonsEnabled(false);
                                MessageBox.Show("A PostgreSQL column conflicts with a reserved Browser column name. Editing is unavailable for this table.", AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);

                                return true;
                            }
                            else
                            {
                                foreach (DataRow dr in dtColumnInfo?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                                {
                                    var tableName = dr.GetSafeString("TableName");
                                    var columnName = dr.GetSafeString("ColumnName");

                                    //20260502 透過 columnInfoCollector，取得完整的 DataType
                                    if (_columnInfoCollector != null && _columnInfoCollector.TryGet(columnName, out var columnInfo))
                                    {
                                        var row = _dtStructuredSchemaTable.NewRow();

                                        row["ColumnName"] = columnName;
                                        row["ID"] = dr.GetSafeString("ColumnID");
                                        row["DataType"] = columnInfo.FullDataType;
                                        row["ConstraintInfo"] = constraintMap.GetValueOrDefault((tableName, columnName), string.Empty);
                                        row["Default"] = dr.GetSafeString("DefaultValue"); //20260524 此處不能直接使用 columnInfo.ColumnDefaultValue
                                        row["Nullable"] = dr.GetSafeString("Nullable");
                                        row["Comments"] = dr.GetSafeString("Comments");

                                        _dtStructuredSchemaTable.Rows.Add(row);
                                    }
                                }

                                c1GridStructure.DataSource = _dtStructuredSchemaTable;

                                GridHelper.ResizeGridColumnWidth(c1GridStructure, "c1GridStructure");
                                GridHelper.SetGridHeaderLine(c1GridStructure);
                                GridHelper.ReplaceColumnCaptionByLanguageInfo(c1GridStructure, GetType().Name);
                                c1GridStructure.Splits[0].DisplayColumns[0].FetchStyle = true;
                                GridHelper.ResizeGridColumnWidth(c1GridColumns);
                                GridHelper.SetGridHeaderLine(c1GridColumns);
                                ApplyLocalizedGridColumnCaptions(c1GridColumns, "gridheader");
                                GridHelper.ResizeGridColumnWidth(c1GridData);
                                GridHelper.SetGridHeaderLine(c1GridData);
                            }

                            if (IsLazyTab(SchemaBrowserLazyTab.TableData))
                            {
                                SetGridFormat();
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
                            script = DatabaseSqlExecutor.GetCreateScript_PostgreSql(schemaNode, SchemaObjectNames.Views, schemaName);
                        }
                        else if (IsLazyTab(SchemaBrowserLazyTab.ViewData))
                        {
                            sbSql.Clear();
                            SqlTraceHelper.AppendHeader(sbSql, "---Get the First 100 Records (Using Devart ExecutePageReader)");

                            var viewName = DmlPreviewSqlBuilder.BuildTableName(DataSourceType.PostgreSql, schemaNode, schemaName);

                            if (string.IsNullOrEmpty(viewName))
                            {
                                return true;
                            }

                            sbSql.Append($"SELECT * FROM {viewName}");
                            sql = sbSql.ToString();

                            if (!string.IsNullOrEmpty(ExecuteQuery100Rows(sql, 0, 100, true, true)))
                            {
                                return true;
                            }
                        }

                        break;
                    }
                case SchemaObjectNames.Functions:
                    {
                        script = DatabaseSqlExecutor.GetCreateScript_PostgreSql(schemaNode, SchemaObjectNames.Functions, schemaName);
                        break;
                    }
                case SchemaObjectNames.Triggers:
                    {
                        script = DatabaseSqlExecutor.GetCreateScript_PostgreSql(schemaNode, SchemaObjectNames.Triggers, schemaName);
                        break;
                    }
                case SchemaObjectNames.Indexes:
                    {
                        script = DatabaseSqlExecutor.GetCreateScript_PostgreSql(schemaNode, SchemaObjectNames.Indexes, schemaName);
                        break;
                    }
                case SchemaObjectNames.Procedures:
                    {
                        script = DatabaseSqlExecutor.GetCreateScript_PostgreSql(schemaNode, SchemaObjectNames.Procedures, schemaName);
                        break;
                    }
                case SchemaObjectNames.Packages:
                    {
                        script = string.Empty; //20260510 目前已知，PostgreSQL 沒有 Package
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
