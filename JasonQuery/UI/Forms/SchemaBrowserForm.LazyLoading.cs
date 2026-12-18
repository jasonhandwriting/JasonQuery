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
using System.Drawing;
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
        private bool _browserDataNeedsReload;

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

            var selectedTab = GetSelectedLazyTab();
            var reloadImmediately = MyGlobal.CommitRollbackCheck == -1 && (selectedTab == SchemaBrowserLazyTab.TableData || selectedTab == SchemaBrowserLazyTab.ViewData);

            MarkBrowserDataPossiblyStale(deferPanel: reloadImmediately);

            InvalidateSqlServerBrowserLoadedTarget();
            ClearTableEditTrackingState();

            _tableLocalEditsObserved = false;
            _tableApplyRequiresReload = false;
            _tableAppliedEditsAwaitingCompletion = false;

            SetApplyCancelButtonsEnabled(false);

            btnSqlPreviewData.Enabled = false;

            //Do not force a background SQL/Structure tab to load data, or refresh during application close.
            if (reloadImmediately)
            {
                ReloadBrowserDataWithDeferredWarning();

                return;
            }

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
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return;
            }

            pnlOutdated.Visible = false;

            DisplaySchemaInfo(-1, _currentSchemaBrowserSelection);

            //Successful Table Data loading clears the warning. If it did not
            //complete, preserve the existing warning and make it visible again.
            if (_browserDataOutdatedWarningActive && tabData.TabVisible)
            {
                ShowBrowserDataOutdatedUi(true);
            }
        }

        private void ConfigureSchemaBrowserLazySelection(SchemaExplorerSelectionInfo selection)
        {
            //Rebuilding the same target does not prove that its Data reload succeeded.
            if (!IsSameBrowserDataOutdatedTarget(_currentSchemaBrowserSelection, selection))
            {
                ResetBrowserDataOutdatedUi();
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

            if (_browserDataNeedsReload && !HasTableLocalEditsToPreserve()
                && !AppConfigHelper.IsNotCommitYet && (tab == SchemaBrowserLazyTab.TableData || tab == SchemaBrowserLazyTab.ViewData))
            {
                ReloadBrowserDataWithDeferredWarning();

                return;
            }

            if (!_schemaBrowserLazyLoadState.TryBegin(tab))
            {
                return;
            }

            MessageForm form = null;

            var context = CreateSchemaBrowserTraceContext(tab);

            try
            {
                Cursor = Cursors.WaitCursor;
                _schemaBrowserLazyRequestedTab = tab;
                form = CreateAndShowSchemaInfoLoadingForm();

                using (TraceLogger.Time("SchemaBrowser", "LazyLoad." + tab, context))
                {
                    var canDisplayObject = LoadSchemaBrowserLazyTab(_currentSchemaBrowserSelection);

                    if (!canDisplayObject)
                    {
                        _schemaBrowserLazyLoadState.Fail(tab);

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

                if (tab == SchemaBrowserLazyTab.TableData)
                {
                    ResetBrowserDataOutdatedUi();
                }
            }
            catch (Exception ex)
            {
                _schemaBrowserLazyLoadState.Fail(tab);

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
