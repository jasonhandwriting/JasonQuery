using IconLibrary;
using JasonQuery.Core.Config;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Core.SchemaExplorer.LazyLoading;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.Helpers;
using System;
using System.Data;
using System.Linq;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private readonly SchemaBrowserLazyLoadState _schemaBrowserLazyLoadState = new SchemaBrowserLazyLoadState();
        private SchemaExplorerSelectionInfo _currentSchemaBrowserSelection;
        private SchemaBrowserLazyTab _schemaBrowserLazyRequestedTab;
        private bool _isRestoringSchemaBrowserTab;
        private string _viewDataTabCaption = string.Empty;

        //MagicTab reparents its child Form. Use the actual workspace host, not WinForms MdiParent.
        internal MainForm TransactionRefreshHost { private get; set; }

        private bool _browserDataNeedsReload;
        private bool _browserDataRefreshRequiredAfterTransaction; //記錄交易完成後的資料待更新狀態
        private bool _browserTransactionReloadQueued; //避免重複排入更新作業
        private long _browserTransactionRefreshVersion; //防止較早的資料讀取結果解除較新的待更新狀態

        //Presentation lifetime only; not an authorization or transaction state.
        private bool _browserDataOutdatedWarningActive;

        private bool _tableLocalEditsObserved;
        private bool _tableApplyRequiresReload;
        private bool _tableAppliedEditsAwaitingCompletion;
        private bool _tableApplyLocked;
        private bool _isRefreshingTableData;

        internal bool HasCurrentSqlServerBrowserDataReceipt => IsSqlServer && !IsDisposed && !Disposing && IsSqlServerBrowserConnectionCurrent(_sqlServerLoadedTargetConnectionId);

        private bool HasTableLocalEditsToPreserve()
        {
            return _isInEditMode || c1GridData.EditActive
                   || (!_tableAppliedEditsAwaitingCompletion && (_tableLocalEditsObserved || HasPendingTableEditChanges()));
        }

        private void MarkBrowserDataPossiblyStale(bool showAgain = false, bool deferPanel = false)
        {
            if (_currentSchemaBrowserSelection == null)
            {
                return;
            }

            _browserDataNeedsReload = true;

            if (tabData.TabVisible && (c1GridData.DataSource != null || HasTableLocalEditsToPreserve() || _browserDataOutdatedWarningActive))
            {
                ShowBrowserDataOutdatedUi(showAgain, deferPanel);
            }
        }

        private void ShowBrowserDataOutdatedUi(bool showAgain, bool deferPanel = false)
        {
            lblOutdated2.Visible = HasTableLocalEditsToPreserve();

            if (!_browserDataOutdatedWarningActive)
            {
                tabData.Image = IconManager.GetImage(MyGlobal.IconLibrary, "Warning 16x16.ico");
                _browserDataOutdatedWarningActive = true;
                showAgain = true;
            }

            if (deferPanel)
            {
                //An automatic reload is about to replace the clean Grid.
                //Keep the warning state until the replacement succeeds.
                pnlOutdated.Visible = false;

                return;
            }

            if (showAgain)
            {
                ArrangeOutdatedPanelControls();

                pnlOutdated.BringToFront();
                pnlOutdated.Visible = true;

                ApplyOutdatedWarningColor();
            }
        }

        private void ResetBrowserDataOutdatedUi()
        {
            pnlOutdated.Visible = false;

            if (_browserDataOutdatedWarningActive)
            {
                tabData.Image = IconManager.GetImage(MyGlobal.IconLibrary, "Edit Table Data 2 16x16.ico");
                _browserDataOutdatedWarningActive = false;
            }
        }

        private static bool IsSameBrowserDataOutdatedTarget(SchemaExplorerSelectionInfo previous, SchemaExplorerSelectionInfo next)
        {
            return previous != null && next != null
                   && previous.SourceType == next.SourceType
                   && string.Equals(previous.SchemaNode, next.SchemaNode, StringComparison.Ordinal)
                   && string.Equals(previous.SchemaType, next.SchemaType, StringComparison.Ordinal)
                   && string.Equals(previous.SchemaDbo, next.SchemaDbo, StringComparison.Ordinal)
                   && string.Equals(previous.SchemaName, next.SchemaName, StringComparison.Ordinal)
                   && string.Equals(previous.ObjectId, next.ObjectId, StringComparison.Ordinal);
        }

        internal void MarkBrowserDataRefreshRequiredAfterTransaction()
        {
            if (IsDisposed || Disposing || _currentSchemaBrowserSelection == null)
            {
                return;
            }

            //A confirmed close ends the old Apply lock, even if its delayed notification is superseded.
            _tableApplyLocked = false;

            if (!_browserDataRefreshRequiredAfterTransaction && c1GridData.DataSource == null && c1Grid100RowsTop.DataSource == null
                && _schemaBrowserLazyRequestedTab != SchemaBrowserLazyTab.TableData && _schemaBrowserLazyRequestedTab != SchemaBrowserLazyTab.ViewData)
            {
                return;
            }

            _browserTransactionRefreshVersion++;
            _browserDataRefreshRequiredAfterTransaction = true;
            _browserDataNeedsReload = true;

            InvalidateSqlServerBrowserLoadedTarget();

            btnApplyEditData.Enabled = false;
            btnApplyEditSqlPreview.Enabled = false;
            ApplyBrowserWriteCommandAvailability();

            //Preserve the warning even when a subsequent pending message replaces the completion.
            MarkBrowserDataPossiblyStale(deferPanel: CanAutomaticallyReloadBrowserData(_currentSchemaBrowserSelection));
        }

        private bool CanAutomaticallyReloadBrowserData(SchemaExplorerSelectionInfo expectedSelection)
        {
            if (IsDisposed || Disposing || InvokeRequired || !_isFormLoadFinished)
            {
                TraceTransactionReload("GateUnavailable", $"Disposed={IsDisposed}; Disposing={Disposing}; InvokeRequired={InvokeRequired}; Loaded={_isFormLoadFinished}");

                return false;
            }

            var tab = GetSelectedLazyTab();
            var host = TransactionRefreshHost;
            var activeHost = host != null && host.IsActiveSchemaBrowser(this);

            var canReload = expectedSelection != null && expectedSelection.CanDisplayObject && expectedSelection.SourceType == _currentSourceType
                            && _browserDataNeedsReload && ReferenceEquals(expectedSelection, _currentSchemaBrowserSelection)
                            && !IsDisposed && !Disposing && !InvokeRequired
                            && activeHost
                            && !HasTableLocalEditsToPreserve() && !AppConfigHelper.IsNotCommitYet && !TransactionRecoveryState.Current.IsRequired
                            && MyGlobal.CommitRollbackCheck == -1 && !_isRestoringSchemaBrowserTab && !_isRefreshingTableData
                            && _schemaBrowserLazyRequestedTab == SchemaBrowserLazyTab.None
                            && (tab == SchemaBrowserLazyTab.TableData || tab == SchemaBrowserLazyTab.ViewData);

            if (TraceLogger.IsEnabled && _browserDataRefreshRequiredAfterTransaction)
            {
                TraceTransactionReload("Gate", $"Allowed={canReload}; HostAssigned={host != null}; ActiveHost={activeHost}; LegacyMdiParentMatches={host != null && ReferenceEquals(MdiParent, host)}; "
                                               + $"SelectionPresent={expectedSelection != null}; CanDisplay={expectedSelection?.CanDisplayObject}; ProviderMatches={expectedSelection != null && expectedSelection.SourceType == _currentSourceType}; "
                                               + $"SameSelection={ReferenceEquals(expectedSelection, _currentSchemaBrowserSelection)}; Tab={tab}; NeedsReload={_browserDataNeedsReload}; "
                                               + $"LocalEdits={HasTableLocalEditsToPreserve()}; AppliedReceipt={_tableAppliedEditsAwaitingCompletion}; LocalEditsObserved={_tableLocalEditsObserved}; InlineEdit={_isInEditMode}; EditActive={c1GridData.EditActive}; "
                                               + $"Pending={AppConfigHelper.IsNotCommitYet}; Recovery={TransactionRecoveryState.Current.IsRequired}; CloseCheck={MyGlobal.CommitRollbackCheck}; "
                                               + $"Restoring={_isRestoringSchemaBrowserTab}; Refreshing={_isRefreshingTableData}; RequestedTab={_schemaBrowserLazyRequestedTab}");
            }

            return canReload;
        }

        internal void QueueTransactionDataReload()
        {
            if (!_browserDataRefreshRequiredAfterTransaction || _browserTransactionReloadQueued
                || !_isFormLoadFinished || IsDisposed || Disposing || !IsHandleCreated || InvokeRequired)
            {
                if (TraceLogger.IsEnabled && _browserDataRefreshRequiredAfterTransaction)
                {
                    TraceTransactionReload("QueueSkipped", $"Queued={_browserTransactionReloadQueued}; Loaded={_isFormLoadFinished}; Disposed={IsDisposed}; Disposing={Disposing}; Handle={IsHandleCreated}; InvokeRequired={InvokeRequired}");
                }

                return;
            }

            var expectedSelection = _currentSchemaBrowserSelection;

            _browserTransactionReloadQueued = true;

            TraceTransactionReload("QueuePosted", $"Version={_browserTransactionRefreshVersion}");

            try
            {
                BeginInvoke(new Action(() =>
                {
                    _browserTransactionReloadQueued = false;

                    if (!_browserDataRefreshRequiredAfterTransaction || !ReferenceEquals(expectedSelection, _currentSchemaBrowserSelection) || IsDisposed || Disposing)
                    {
                        TraceTransactionReload("QueueDiscarded", $"Stale={_browserDataRefreshRequiredAfterTransaction}; SameSelection={ReferenceEquals(expectedSelection, _currentSchemaBrowserSelection)}; Disposed={IsDisposed}; Disposing={Disposing}");

                        return;
                    }

                    if (CanAutomaticallyReloadBrowserData(expectedSelection) && _browserDataRefreshRequiredAfterTransaction)
                    {
                        TraceTransactionReload("ReloadStarted", $"Version={_browserTransactionRefreshVersion}");

                        ReloadBrowserDataWithDeferredWarning();

                        TraceTransactionReload("ReloadReturned", $"Stale={_browserDataRefreshRequiredAfterTransaction}; Version={_browserTransactionRefreshVersion}");
                    }
                    else
                    {
                        //An automatic reload could not start. Keep the existing warning and write barrier.
                        MarkBrowserDataPossiblyStale(true);
                    }
                }));
            }
            catch (InvalidOperationException)
            {
                //The window handle may be destroyed before the queued activation can be posted.
                _browserTransactionReloadQueued = false;

                TraceTransactionReload("QueuePostFailed", "Window handle no longer available.");
            }
        }

        private void TraceTransactionReload(string stage, string message)
        {
            if (TraceLogger.IsEnabled)
            {
                TraceLogger.LogStage("SchemaBrowser", "BTR." + stage, new TraceLogContext { Message = message });
            }
        }

        private string GetTransactionStaleDataMessage()
        {
            return LocalizationHelper.GetLanguageString("The displayed data may be outdated and cannot be edited safely.", "form", GetType().Name, "msg", "BrowserLoadedDataOutdated", "Text")
                   + "\r\n\r\n" + LocalizationHelper.GetLanguageString("Preserve any unapplied changes you need and verify the transaction state before reloading data or reopening the Browser.", "form", GetType().Name, "msg", "BrowserPreserveLocalChanges", "Text");
        }

        private void HandleBrowserTransactionCompleted()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return;
            }

            //The initiator owns transaction completion/disconnect; delayed notifications must not clear a newer pending state.
            SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);

            if (!AppConfigHelper.IsNotCommitYet)
            {
                _tableApplyLocked = false;
            }

            if (_currentSchemaBrowserSelection == null)
            {
                return;
            }

            if (!_browserDataRefreshRequiredAfterTransaction)
            {
                return;
            }

            if (AppConfigHelper.IsNotCommitYet)
            {
                MarkBrowserDataPossiblyStale();

                return;
            }

            if (HasTableLocalEditsToPreserve())
            {
                MarkBrowserDataPossiblyStale();

                //A dirty Grid from the completed transaction must not authorize a new write.
                //SQL Server still uses its existing receipt rejection and diagnostic.
                if (!IsSqlServer)
                {
                    _tableApplyRequiresReload = true;

                    SetApplyCancelButtonsEnabled(false);
                }

                return;
            }

            var reloadImmediately = CanAutomaticallyReloadBrowserData(_currentSchemaBrowserSelection);

            //MainForm has queued the selected Browser after confirmed completion.
            //Do not consume its Apply receipt or launch another read from the delayed notification.
            if (reloadImmediately)
            {
                return;
            }

            MarkBrowserDataPossiblyStale();

            InvalidateSqlServerBrowserLoadedTarget();
            ClearTableEditTrackingState();

            _tableLocalEditsObserved = false;
            _tableApplyRequiresReload = false;
            _tableAppliedEditsAwaitingCompletion = false;

            SetApplyCancelButtonsEnabled(false);

            btnSqlPreviewData.Enabled = false;

            //SQL Preview is no longer executable. Hide it without selecting/loading Data.
            _isRestoringSchemaBrowserTab = true;

            try
            {
                if (tabSchemaBrowser.SelectedTab == tabSqlPreview)
                {
                    tabSchemaBrowser.SelectedTab = tabSqlPane;
                }

                ClearSqlPreviewAfterCancelEdit();
            }
            finally
            {
                _isRestoringSchemaBrowserTab = false;
            }
        }

        private void ReloadBrowserDataWithDeferredWarning()
        {
            if (!CanAutomaticallyReloadBrowserData(_currentSchemaBrowserSelection))
            {
                return;
            }

            pnlOutdated.Visible = false;

            if (GetSelectedLazyTab() == SchemaBrowserLazyTab.TableData)
            {
                //The existing Refresh route retains the old baseline if a provider read fails.
                RefreshTableData();

                return;
            }

            var selection = _currentSchemaBrowserSelection;
            var oldViewSource = c1Grid100RowsTop.DataSource;
            var oldData = _dtTableData;
            var oldOriginal = _dtOriginalTableData;
            var oldRawSchema = _dtRawSchemaTable;
            var oldCollector = _columnInfoCollector;

            DisplaySchemaInfo(-1, selection);

            if (_browserDataRefreshRequiredAfterTransaction)
            {
                if (!ReferenceEquals(selection, _currentSchemaBrowserSelection))
                {
                    return;
                }

                _browserDataNeedsReload = true;

                //Retain the previously published read-only View if the replacement failed.
                _dtTableData = oldData;
                _dtOriginalTableData = oldOriginal;
                _dtRawSchemaTable = oldRawSchema;
                _columnInfoCollector = oldCollector;

                if (!ReferenceEquals(c1Grid100RowsTop.DataSource, oldViewSource))
                {
                    c1Grid100RowsTop.DataSource = oldViewSource;

                    if (oldViewSource != null)
                    {
                        GridHelper.ResizeGridColumnWidth(c1Grid100RowsTop);
                        ApplyGridNullDisplayStyle();
                    }
                }
            }
        }

        private void ConfigureSchemaBrowserLazySelection(SchemaExplorerSelectionInfo selection)
        {
            //Rebuilding the same target does not prove that its Data reload succeeded.
            if (!IsSameBrowserDataOutdatedTarget(_currentSchemaBrowserSelection, selection))
            {
                ResetBrowserDataOutdatedUi();

                _browserDataRefreshRequiredAfterTransaction = false;
            }

            _currentSchemaBrowserSelection = selection;

            _tableLocalEditsObserved = false;
            _tableApplyRequiresReload = false;
            _tableAppliedEditsAwaitingCompletion = false;
            _browserDataNeedsReload = false;

            if (_currentSourceType == DataSourceType.SqlServer)
            {
                InvalidateSqlServerBrowserLoadedTarget();

                editorSqlPreview.ReadOnly = false;
                editorSqlPreview.Text = string.Empty;
                editorSqlPreview.ReadOnly = true;
            }

            var isTable = string.Equals(selection.SchemaType, SchemaObjectNames.Tables, StringComparison.Ordinal);
            var isView = string.Equals(selection.SchemaType, SchemaObjectNames.Views, StringComparison.Ordinal);

            tabTableStructure.TabVisible = isTable;
            tabData.TabVisible = isTable;
            tabSettings.TabVisible = isTable;
            tabView100RowsTop.TabVisible = isView;
            tabSqlPreview.TabVisible = false;

            lblTableName01.Text = selection.SchemaName;
            lblTableName02.Text = selection.SchemaName;
            tabData.Text = $"{tabData.Tag} - {selection.SchemaName}";
            tabView100RowsTop.Text = isView ? $"{_viewDataTabCaption} - {selection.SchemaName}" : _viewDataTabCaption;

            if (isTable)
            {
                _selectedTableName = selection.SchemaName;

                var filter = GetSetTableFilter(_selectedTableName);

                btnFilterData.Visible = string.IsNullOrEmpty(filter);
                btnFilterRedData.Visible = !string.IsNullOrEmpty(filter);
                btnFilterData.Tag = filter ?? string.Empty;
            }

            editorSqlPane.ReadOnly = false;
            editorSqlPane.Text = string.Empty;
            editorSqlPane.ReadOnly = true;
            c1GridStructure.DataSource = null;
            c1Grid100RowsTop.DataSource = null;
            c1GridData.DataSource = null;
            c1GridColumns.DataSource = null;
            tsData.Enabled = false;

            var key = $"{selection.SourceType}|{selection.SchemaType}|{selection.SchemaDbo}|{selection.SchemaName}|{selection.ObjectId}";

            _schemaBrowserLazyLoadState.Reset(key);
        }

        private SchemaBrowserLazyTab GetSelectedLazyTab()
        {
            var tabName = GetCurrentSchemaBrowserTabName();

            switch (tabName)
            {
                case "tabTableStructure":
                    {
                        return SchemaBrowserLazyTab.TableStructure;
                    }
                case "tabView100RowsTop":
                    {
                        return SchemaBrowserLazyTab.ViewData;
                    }
                case "tabData":
                    {
                        return SchemaBrowserLazyTab.TableData;
                    }
                case "tabSqlPane":
                    {
                        return SchemaBrowserLazyTab.SqlPane;
                    }
                default:
                    {
                        return SchemaBrowserLazyTab.None;
                    }
            }
        }

        private void EnsureSelectedSchemaBrowserTabLoaded()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return;
            }

            if (_isRestoringSchemaBrowserTab || _currentSchemaBrowserSelection == null || _schemaBrowserLazyRequestedTab != SchemaBrowserLazyTab.None)
            {
                return;
            }

            var tab = GetSelectedLazyTab();

            if (_browserDataNeedsReload && (tab == SchemaBrowserLazyTab.TableData || tab == SchemaBrowserLazyTab.ViewData))
            {
                if (CanAutomaticallyReloadBrowserData(_currentSchemaBrowserSelection))
                {
                    ReloadBrowserDataWithDeferredWarning();
                }

                return;
            }

            if (!_schemaBrowserLazyLoadState.TryBegin(tab))
            {
                return;
            }

            MessageForm form = null;

            var context = CreateSchemaBrowserTraceContext(tab);
            var selection = _currentSchemaBrowserSelection;
            var version = _browserTransactionRefreshVersion;
            var wasTransactionStale = _browserDataRefreshRequiredAfterTransaction;

            try
            {
                Cursor = Cursors.WaitCursor;
                _schemaBrowserLazyRequestedTab = tab;

                //The host already owns the Busy cursor while the first page is prepared off-screen.
                if (!_isPreparingForHostOpening)
                {
                    form = CreateAndShowSchemaInfoLoadingForm();
                }

                using (TraceLogger.Time("SchemaBrowser", "LazyLoad." + tab, context))
                {
                    var canDisplayObject = LoadSchemaBrowserLazyTab(selection);

                    //A data reload is only complete when the replacement was actually published.
                    if (canDisplayObject && (tab == SchemaBrowserLazyTab.TableData || tab == SchemaBrowserLazyTab.ViewData))
                    {
                        canDisplayObject = ReferenceEquals(selection, _currentSchemaBrowserSelection)
                                           && version == _browserTransactionRefreshVersion && !TransactionRecoveryState.Current.IsRequired
                                           && _dtTableData != null && _dtRawSchemaTable != null
                                           && ReferenceEquals(tab == SchemaBrowserLazyTab.TableData ? c1GridData.DataSource : c1Grid100RowsTop.DataSource, _dtTableData);

                        if (canDisplayObject && _browserDataRefreshRequiredAfterTransaction && tab == SchemaBrowserLazyTab.TableData)
                        {
                            canDisplayObject = _dtOriginalTableData != null && _dtStructuredSchemaTable != null && _dtStructuredSchemaTable.Rows.Count > 0
                                               && (!IsSqlServer || IsSqlServerBrowserConnectionCurrent(_sqlServerLoadedTargetConnectionId));
                        }

                        if (!canDisplayObject && _browserDataRefreshRequiredAfterTransaction)
                        {
                            MessageBox.Show(GetTransactionStaleDataMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                        }
                    }

                    if (!canDisplayObject)
                    {
                        _schemaBrowserLazyLoadState.Fail(tab);

                        if (_browserDataRefreshRequiredAfterTransaction)
                        {
                            _browserDataNeedsReload = true;
                        }

                        if (tab == SchemaBrowserLazyTab.TableData && _browserDataOutdatedWarningActive)
                        {
                            ShowBrowserDataOutdatedUi(true);
                        }

                        return;
                    }
                }

                _schemaBrowserLazyLoadState.Complete(tab);

                if (tab == SchemaBrowserLazyTab.TableData || tab == SchemaBrowserLazyTab.ViewData)
                {
                    _browserDataNeedsReload = false;
                    _browserDataRefreshRequiredAfterTransaction = false;
                }

                if (_browserDataNeedsReload)
                {
                    MarkBrowserDataPossiblyStale();
                }

                //Table Data 的編輯與格式化需要欄位 metadata，因此成功載入 Data 時，Structure 也已完成。
                if (tab == SchemaBrowserLazyTab.TableData)
                {
                    _schemaBrowserLazyLoadState.Complete(SchemaBrowserLazyTab.TableStructure);
                }

                if (tab == SchemaBrowserLazyTab.TableData)
                {
                    ScrollDataGridToLeft();
                }

                ApplyGridNullDisplayStyle();

                if (tab == SchemaBrowserLazyTab.TableData && !_browserDataRefreshRequiredAfterTransaction)
                {
                    ResetBrowserDataOutdatedUi();

                    if (wasTransactionStale)
                    {
                        if (!IsSqlServer)
                        {
                            btnInsertNewRowData.Enabled = true;
                        }

                        CheckButtonsStatus();
                    }
                }
            }
            catch (Exception ex)
            {
                _schemaBrowserLazyLoadState.Fail(tab);

                if (_browserDataRefreshRequiredAfterTransaction)
                {
                    _browserDataNeedsReload = true;
                }

                if (tab == SchemaBrowserLazyTab.TableData && _browserDataOutdatedWarningActive)
                {
                    ShowBrowserDataOutdatedUi(true);
                }

                TraceLogger.LogError("LazyLoad." + tab, ex, context);

                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
            finally
            {
                _schemaBrowserLazyRequestedTab = SchemaBrowserLazyTab.None;
                DisposeSchemaInfoLoadingForm(form);
                ResetDisplaySchemaInfoUiState();
            }
        }

        private bool LoadSchemaBrowserLazyTab(SchemaExplorerSelectionInfo selection)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return false;
            }

            switch (selection.SourceType)
            {
                case DataSourceType.Oracle:
                    {
                        return !DisplayInfo_Oracle(selection);
                    }
                case DataSourceType.PostgreSql:
                    {
                        return !DisplayInfo_PostgreSql(selection);
                    }
                case DataSourceType.SqlServer:
                    {
                        return !DisplayInfo_SqlServer(selection);
                    }
                case DataSourceType.MySql:
                    {
                        return !DisplayInfo_MySql(selection);
                    }
                default:
                    {
                        return false;
                    }
            }
        }

        private TraceLogContext CreateSchemaBrowserTraceContext(SchemaBrowserLazyTab tab)
        {
            return new TraceLogContext
            {
                Category = "SchemaBrowser",
                ObjectType = _currentSchemaBrowserSelection?.SchemaType,
                ObjectName = _currentSchemaBrowserSelection?.SchemaName,
                RequestedRows = tab == SchemaBrowserLazyTab.TableData ? 500 : tab == SchemaBrowserLazyTab.ViewData ? 100 : (int?)null,
                Message = "Tab=" + tab
            };
        }

        private bool IsLazyTab(SchemaBrowserLazyTab tab)
        {
            return _schemaBrowserLazyRequestedTab == tab;
        }

        private void PrepareLoadedTableDataForEditing()
        {
            using (TraceLogger.Time("SchemaBrowser", "Grid.PrepareEditing", CreateSchemaBrowserTraceContext(SchemaBrowserLazyTab.TableData)))
            {
                tsData.Enabled = true;

                CheckButtonsStatus();

                c1SuperTooltip1.Hide();
                cboFind.Enabled = c1GridData.HasDataTableRows();

                var dtColumns = new DataTable();

                dtColumns.Columns.Add("ColumnName");

                foreach (DataRow dr in _dtRawSchemaTable?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    var row = dtColumns.NewRow();

                    row["ColumnName"] = dr.GetSafeString("ColumnName");
                    dtColumns.Rows.Add(row);
                }

                c1GridColumns.DataSource = dtColumns;

                ApplyLocalizedGridColumnCaptions(c1GridColumns, "gridheader");

                GridHelper.ResizeGridColumnWidth(c1GridColumns);

                ArrangeColumnNameHelpButton();
                AutoResizeGridColumnWidthForColumns();
            }
        }
    }
}
