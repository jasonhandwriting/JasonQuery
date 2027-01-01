using C1.Win.C1TrueDBGrid;
using JasonLibrary.Core;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Core.SchemaExplorer.LazyLoading;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.Helpers;
using System;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private void RefreshTableData()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var selection = _currentSchemaBrowserSelection;

            if (selection == null || !selection.CanDisplayObject || selection.SourceType != _currentSourceType
                || GetSelectedLazyTab() != SchemaBrowserLazyTab.TableData
                || _isRestoringSchemaBrowserTab || _schemaBrowserLazyRequestedTab != SchemaBrowserLazyTab.None)
            {
                return;
            }

            //The toolbar is normally disabled during inline editing. Do not discard an unposted cell.
            if (_isInEditMode || c1GridData.EditActive)
            {
                return;
            }

            if (HasTableLocalEditsToPreserve())
            {
                var confirmation = _tableApplyRequiresReload
                    ? "The current Grid requires reloading. Refresh will replace it with database data and discard any remaining unapplied changes. It will not commit or roll back the transaction. Continue?"
                    : _confirmExitTableEditMessage;

                if (MessageBox.Show(confirmation, tabData.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
                {
                    return;
                }
            }

            //Retain the current edit baseline if reading or publishing the replacement data fails.
            var oldData = _dtTableData;
            var oldOriginal = _dtOriginalTableData;
            var oldRawSchema = _dtRawSchemaTable;
            var oldStructure = _dtStructuredSchemaTable;
            var oldPrimaryKey = _dtSqlServerPrimaryKeyTable;
            var oldMySqlPrimaryKey = _dtMySqlPrimaryKeyTable;
            var oldCollector = _columnInfoCollector;
            var oldGridSource = c1GridData.DataSource;
            var oldStructureSource = c1GridStructure.DataSource;
            var oldColumnsSource = c1GridColumns.DataSource;
            var oldViewSource = c1Grid100RowsTop.DataSource;
            var oldBinaryChanges = _directBinaryChanges.ToArray();
            var oldModified = _modifiedCells.ToArray();
            var oldDeleted = _deletedRows.ToArray();
            var oldNew = _newRows.ToArray();
            var oldSearch = _searchResultCells.ToArray();
            var oldApplied = _tableAppliedEditsAwaitingCompletion;
            var oldLocalEdits = _tableLocalEditsObserved;
            var version = _browserTransactionRefreshVersion;
            var wasTransactionStale = _browserDataRefreshRequiredAfterTransaction;
            var loaded = false;

            MessageForm form = null;

            _isRestoringSchemaBrowserTab = true;
            _isRefreshingTableData = true;
            _schemaBrowserLazyRequestedTab = SchemaBrowserLazyTab.TableData;

            try
            {
                Cursor = Cursors.WaitCursor;

                if (_browserDataOutdatedWarningActive)
                {
                    //Hide the warning and repaint the underlying Grid before the synchronous read.
                    pnlOutdated.Visible = false;
                    c1GridData.Invalidate();
                    c1GridData.Update();
                }

                form = CreateAndShowSchemaInfoLoadingForm();

                //Reuse the existing Provider loaders. A pending transaction must not be silently replaced.
                if (!CanReadBrowserTableOnCurrentConnection())
                {
                    MessageBox.Show("The pending database transaction connection is not available. Verify the transaction before refreshing data.", AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                    return;
                }

                if (!LoadSchemaBrowserLazyTab(selection))
                {
                    return;
                }

                if (!ReferenceEquals(selection, _currentSchemaBrowserSelection)
                    || version != _browserTransactionRefreshVersion || TransactionRecoveryState.Current.IsRequired
                    || _dtTableData == null || _dtRawSchemaTable == null || _dtOriginalTableData == null
                    || ReferenceEquals(_dtOriginalTableData, oldOriginal) || !ReferenceEquals(c1GridData.DataSource, _dtTableData)
                    || _dtStructuredSchemaTable == null || _dtStructuredSchemaTable.Rows.Count == 0
                    || (IsSqlServer && !IsSqlServerBrowserConnectionCurrent(_sqlServerLoadedTargetConnectionId)))
                {
                    MessageBox.Show("The table data or its metadata could not be fully refreshed. The previous Grid has been retained.", AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                    return;
                }

                ApplyGridNullDisplayStyle();
                loaded = true;

                //ArrangeDataTable has already installed the new original DataTable.
                //Only now discard edit markers and direct binary display notes, not the transaction.
                ClearTableEditTrackingState();

                _browserDataNeedsReload = false;
                _browserDataRefreshRequiredAfterTransaction = false;

                ResetBrowserDataOutdatedUi();

                _tableLocalEditsObserved = false;
                _tableApplyRequiresReload = false;
                _tableAppliedEditsAwaitingCompletion = false;

                //Refresh is a new local baseline, not a new Apply authorization.
                //Do not reset _tableApplyLocked here.
                _schemaBrowserLazyLoadState.Complete(SchemaBrowserLazyTab.TableData);
                _schemaBrowserLazyLoadState.Complete(SchemaBrowserLazyTab.TableStructure);
                tabData.Text = $"{tabData.Tag} - {selection.SchemaName}";
                tabSchemaBrowser.SelectedTab = tabData;
                cboFind.Text = string.Empty;

                ClearSqlPreviewAfterCancelEdit();

                if (wasTransactionStale && !IsSqlServer)
                {
                    btnInsertNewRowData.Enabled = true;
                }

                CheckButtonsStatus();
                SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);

                c1GridData.Invalidate();
            }
            catch (Exception ex)
            {
                ShowExceptionMessage(ex);
            }
            finally
            {
                try
                {
                    if (!loaded)
                    {
                        //A failure must never authorize writes from a partly refreshed Grid.
                        if (IsSqlServer)
                        {
                            InvalidateSqlServerBrowserLoadedTarget();
                        }

                        _tableApplyRequiresReload = true;
                        _dtTableData = oldData;
                        _dtOriginalTableData = oldOriginal;
                        _dtRawSchemaTable = oldRawSchema;
                        _dtStructuredSchemaTable = oldStructure;
                        _dtSqlServerPrimaryKeyTable = oldPrimaryKey;
                        _dtMySqlPrimaryKeyTable = oldMySqlPrimaryKey;
                        _columnInfoCollector = oldCollector;

                        try
                        {
                            if (!ReferenceEquals(c1GridData.DataSource, oldGridSource))
                            {
                                c1GridData.DataSource = oldGridSource;
                                SetGridFormat();
                            }

                            if (!ReferenceEquals(c1GridStructure.DataSource, oldStructureSource))
                            {
                                c1GridStructure.DataSource = oldStructureSource;
                            }

                            if (!ReferenceEquals(c1GridColumns.DataSource, oldColumnsSource))
                            {
                                c1GridColumns.DataSource = oldColumnsSource;
                            }

                            if (!ReferenceEquals(c1Grid100RowsTop.DataSource, oldViewSource))
                            {
                                c1Grid100RowsTop.DataSource = oldViewSource;
                            }
                        }
                        finally
                        {
                            _modifiedCells.Clear();
                            _modifiedCells.AddRange(oldModified);
                            _deletedRows.Clear();
                            _deletedRows.AddRange(oldDeleted);
                            _newRows.Clear();
                            _newRows.AddRange(oldNew);
                            _searchResultCells.Clear();
                            _searchResultCells.AddRange(oldSearch);
                            _directBinaryChanges.Clear();

                            foreach (var change in oldBinaryChanges)
                            {
                                _directBinaryChanges.Add(change.Key, change.Value);
                            }

                            _tableAppliedEditsAwaitingCompletion = oldApplied;
                            _tableLocalEditsObserved = oldLocalEdits;
                        }

                        MarkBrowserDataPossiblyStale(true);
                        ClearSqlPreviewAfterCancelEdit();
                        SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);

                        c1GridData.Invalidate();
                    }
                }
                catch (Exception ex)
                {
                    ShowExceptionMessage(ex);
                }
                finally
                {
                    //Leave Refresh available after a failed read; the receipt/write gate stays revoked.
                    if (!loaded)
                    {
                        SetApplyCancelButtonsEnabled(false);
                        ApplyBrowserWriteCommandAvailability();

                        tsData.Enabled = true;
                    }

                    _schemaBrowserLazyRequestedTab = SchemaBrowserLazyTab.None;
                    _isRefreshingTableData = false;
                    _isRestoringSchemaBrowserTab = false;

                    DisposeSchemaInfoLoadingForm(form);

                    Cursor = Cursors.Default;
                }
            }
        }

        private bool CanReadBrowserTableOnCurrentConnection()
        {
            if (!AppConfigHelper.IsNotCommitYet)
            {
                return true;
            }

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        return MyGlobal.OracleReader?.GetState() == ConnectionState.Open;
                    }
                case DataSourceType.PostgreSql:
                    {
                        return MyGlobal.PostgreSqlReader?.GetState() == ConnectionState.Open;
                    }
                case DataSourceType.SqlServer:
                    {
                        return MyGlobal.SqlServerReader?.GetState() == ConnectionState.Open;
                    }
                case DataSourceType.MySql:
                    {
                        return MyGlobal.MySqlReader?.GetState() == ConnectionState.Open;
                    }
                default:
                    {
                        return false;
                    }
            }
        }

        private void DisplaySchemaInfo2()
        {
            //Refresh belongs to the displayed object, not the private Explorer's last row.
            var selection = _currentSchemaBrowserSelection;

            if (selection == null || !selection.CanDisplayObject)
            {
                return;
            }

            DisplaySchemaInfoWithEditProtection(-1, selection);
        }

        private void DisplaySchemaInfoWithEditProtection(int displayRowIndex, SchemaExplorerSelectionInfo selection)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            if (HasPendingTableEditChanges() || (IsSqlServer && HasTableLocalEditsToPreserve()))
            {
                var result = MessageBox.Show(_confirmExitTableEditMessage, tabData.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question);

                if (result != DialogResult.Yes)
                {
                    return;
                }
            }

            DisplaySchemaInfo(displayRowIndex, selection);
        }

        private void DisplaySchemaInfo(int displayRowIndex, SchemaExplorerSelectionInfo externalSelection)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var message = string.Empty;
            var wasRestoring = _isRestoringSchemaBrowserTab;

            try
            {
                //Remember the logical tab before hiding Settings/Preview changes the selected page.
                var selectedTabName = GetCurrentSchemaBrowserTabName();

                _isRestoringSchemaBrowserTab = true;

                PrepareDisplaySchemaInfoStart();

                cboFind.Text = string.Empty;

                ClearTableEditTrackingState();

                var selection = externalSelection;
                var canDisplayObject = DisplaySchemaExplorerSelection(selection);

                if (!canDisplayObject)
                {
                    ClearSchemaObjectDisplayPane();
                }

                RestoreSchemaBrowserSelectedTab(selectedTabName);

                _isRestoringSchemaBrowserTab = wasRestoring;

                EnsureSelectedSchemaBrowserTabLoaded();
            }
            catch (Exception ex)
            {
                message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
            finally
            {
                _isRestoringSchemaBrowserTab = wasRestoring;
                Cursor = Cursors.Default;
            }
        }

        private void PrepareDisplaySchemaInfoStart()
        {
            //20240602 此處先隱藏，畫面顯示效果較佳
            tabSettings.TabVisible = false;
            tabSqlPreview.TabVisible = false;
        }

        private MessageForm CreateAndShowSchemaInfoLoadingForm()
        {
            var message = LocalizationHelper.GetLanguageString("Retrieving information about the specified object, please wait…", "form", GetType().Name, "msg", "PleaseWait4GetInfo", "Text");

            var form = new MessageForm
            {
                Info = message,
                BackColor = Color.LightYellow,
                ClientSize = new Size(550, 70),
                FormBorderStyle = FormBorderStyle.None,
                StartPosition = FormStartPosition.CenterScreen,
                IsNeedToMovePosition = true, //20231111 加入此變數，MessageForm 顯示於螢幕中央時，視窗的位置再往上調整一些，如果有錯誤發生時，MessageBox 才不會剛好擋住 MessageForm！
                TopLevel = true //20250118 改用 TopLevel，只在 JasonQuery 最上層顯示
            };

            form.Show();
            form.Refresh();

            return form;
        }

        private string GetCurrentSchemaBrowserTabName()
        {
            return tabSchemaBrowser.SelectedTab == null ? string.Empty : tabSchemaBrowser.SelectedTab.Name;
        }

        private void ClearTableEditTrackingState()
        {
            _modifiedCells.Clear();
            _deletedRows.Clear();
            _newRows.Clear();

            ClearDirectBinaryChanges();

            _searchResultCells.Clear();
        }

        //A confirmed database change invalidates the old object immediately, even if metadata loading fails.
        internal void ResetForDatabaseSwitch()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return;
            }

            var wasRestoring = _isRestoringSchemaBrowserTab;

            _isRestoringSchemaBrowserTab = true;

            try
            {
                _currentSchemaBrowserSelection = null;
                _browserDataRefreshRequiredAfterTransaction = false;
                InitialSchemaBrowserSelection = null;
                SchemaNode = string.Empty;
                SchemaType = string.Empty;
                SchemaName = string.Empty;
                SchemaDbo = string.Empty;
                ObjectId = string.Empty;
                _selectedTableName = string.Empty;
                _currentOperationObjectName = string.Empty;
                _editingRowIndex = -1;
                _editingColumnIndex = -1;

                InvalidateSqlServerBrowserLoadedTarget();
                ClearTableEditTrackingState();

                _tableLocalEditsObserved = false;
                _tableAppliedEditsAwaitingCompletion = false;
                _tableApplyLocked = false;
                _tableApplyRequiresReload = false;
                _browserDataNeedsReload = false;
                _schemaBrowserLazyRequestedTab = SchemaBrowserLazyTab.None;
                _schemaBrowserLazyLoadState.Reset(string.Empty);

                _dtTableData = null;
                _dtOriginalTableData = null;
                _dtRawSchemaTable = null;
                _dtStructuredSchemaTable = null;
                _columnInfoCollector = null;
                _dtSqlServerPrimaryKeyTable = null;
                _dtMySqlPrimaryKeyTable = null;

                DisposeGridDataColumnEditors();
                ClearModifiedCellTip(c1GridData);

                c1GridData.DataSource = null;
                c1GridStructure.DataSource = null;
                c1Grid100RowsTop.DataSource = null;
                c1GridColumns.DataSource = null;

                ClearSqlPreviewAfterCancelEdit();
                ClearSchemaObjectDisplayPane();

                tabSchemaBrowser.SelectedTab = tabSqlPane;
                lblTableName01.Text = string.Empty;
                lblTableName02.Text = string.Empty;
                tabData.Text = Convert.ToString(tabData.Tag);
                tabView100RowsTop.Text = _viewDataTabCaption;
                btnFilterData.Tag = string.Empty;
                btnFilterData.Visible = true;
                btnFilterRedData.Visible = false;
                cboFind.Text = string.Empty;
                cboFind.Tag = string.Empty;

                ClearCurrentDataCellCommandStatus();

                btnInsertNewRowData.Enabled = false;

                CheckButtonsStatus();
                SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);

                tsData.Enabled = false;
            }
            finally
            {
                _isRestoringSchemaBrowserTab = wasRestoring;
            }
        }

        private void ClearSchemaObjectDisplayPane()
        {
            ResetBrowserDataOutdatedUi();

            tabTableStructure.TabVisible = false;
            tabView100RowsTop.TabVisible = false;
            tabData.TabVisible = false;
            tabSettings.TabVisible = false;
            tabSqlPreview.TabVisible = false;

            editorSqlPane.ReadOnly = false;
            editorSqlPane.Text = string.Empty;
            editorSqlPane.ReadOnly = true;

            if (ContainsFocus)
            {
                editorSqlPane.Focus();
            }
        }

        private void ScrollDataGridToLeft()
        {
            var dtTemp = c1GridData.GetDataTableSourceOrNull();

            //20240916 模擬按下 HOME/END，控制水平 ScrollBar 移到最左側
            if (dtTemp?.Rows.Count > 0)
            {
                SendKeys.SendWait("{END}");
                c1GridData.ScrollGrid(0, 0); //只用這個指令，ScrollBar 並不會完全移到最左側
                SendKeys.SendWait("{HOME}");
            }
        }

        private void RestoreSchemaBrowserSelectedTab(string selectedTabName)
        {
            var wasRestoring = _isRestoringSchemaBrowserTab;

            _isRestoringSchemaBrowserTab = true;

            try
            {
                switch (selectedTabName)
                {
                    case "tabSqlPane":
                        {
                            tabSchemaBrowser.SelectedTab = tabSqlPane;
                            break;
                        }
                    case "tabTableStructure":
                        {
                            if (tabTableStructure.TabVisible)
                            {
                                tabSchemaBrowser.SelectedTab = tabTableStructure;
                            }
                            else
                            {
                                tabSchemaBrowser.SelectedTab = tabSqlPane;
                            }

                            break;
                        }
                    case "tabView100RowsTop":
                        {
                            if (tabView100RowsTop.TabVisible)
                            {
                                tabSchemaBrowser.SelectedTab = tabView100RowsTop;
                            }
                            else
                            {
                                tabSchemaBrowser.SelectedTab = tabSqlPane;
                            }

                            break;
                        }
                    case "tabData":
                        {
                            if (tabData.TabVisible)
                            {
                                tabSchemaBrowser.SelectedTab = tabData;
                            }
                            else
                            {
                                tabSchemaBrowser.SelectedTab = tabSqlPane;
                            }

                            break;
                        }
                    case "tabSettings":
                        {
                            if (tabSettings.TabVisible)
                            {
                                tabSchemaBrowser.SelectedTab = tabData;
                            }
                            else
                            {
                                tabSchemaBrowser.SelectedTab = tabSqlPane;
                            }

                            break;
                        }
                    case "tabSqlPreview":
                        {
                            if (tabSqlPreview.TabVisible)
                            {
                                tabSchemaBrowser.SelectedTab = tabSqlPreview;
                            }
                            else
                            {
                                tabSchemaBrowser.SelectedTab = tabSqlPane;
                            }

                            break;
                        }
                    default:
                        {
                            tabSchemaBrowser.SelectedTab = tabSqlPane;
                            break;
                        }
                }
            }
            finally
            {
                _isRestoringSchemaBrowserTab = wasRestoring;
            }
        }

        private void ApplyGridNullDisplayStyle()
        {
            if (string.Equals(MyLibrary.GridNullShowAs, "NONE", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            var colorNull = new C1.Win.C1TrueDBGrid.Style
            {
                ForeColor = ColorTranslator.FromHtml(MyLibrary.GridNullShowColor)
            };

            for (var i = 0; i < c1GridStructure.Columns.Count; i++)
            {
                //套用「使用者指定的 NULL」顯示格式
                c1GridStructure.Splits[0].DisplayColumns[i].AddRegexCellStyle(CellStyleFlag.AllCells, colorNull, MyLibrary.GridNullShowAs);
            }

            for (var i = 0; i < c1GridData.Columns.Count; i++)
            {
                //套用「使用者指定的 NULL」顯示格式
                c1GridData.Splits[0].DisplayColumns[i].AddRegexCellStyle(CellStyleFlag.AllCells, colorNull, MyLibrary.GridNullShowAs);
            }
        }

        private void DisposeSchemaInfoLoadingForm(MessageForm form)
        {
            if (form == null)
            {
                return;
            }

            try
            {
                form.Dispose();
            }
            catch
            {
                //忽略等待視窗關閉期間的 UI 釋放例外
            }
        }

        private void ResetDisplaySchemaInfoUiState()
        {
            Cursor = Cursors.Default;

            lblTableName01.ForeColor = Color.Blue; //20260523 強制變更顏色
            lblTableName02.ForeColor = Color.Blue;

            UpdateEditCellWithEditFormButtonStatus();
        }

        private void UpdateEditCellWithEditFormButtonStatus()
        {
            //20241009 判斷並調整按鈕的狀態
            if (c1GridData.HasDataTableRows())
            {
                btnEditCellWithEditFormData.Enabled = CheckEditCellWithEditForm(0, 1, false);
            }
            else
            {
                btnEditCellWithEditFormData.Enabled = false;
            }

            ApplyBrowserWriteCommandAvailability();
        }
    }
}
