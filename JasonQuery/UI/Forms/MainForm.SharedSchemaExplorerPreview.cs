using C1.Win.C1TrueDBGrid;
using JasonLibrary.Core;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Localization;
using JasonQuery.UI.LeftPanel;
using JasonQuery.UI.Services;
using System;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    //B1-C3C2A: shared F7 preview supports limited typed actions; legacy F7 retains full context commands.
    public partial class MainForm
    {
        private ToolStripMenuItem _sharedSchemaPreviewMenu;
        private Panel _sharedSchemaPreviewHeader;
        private Label _sharedSchemaPreviewStatus;
        private bool _sharedSchemaPreviewRequested;
        private bool _sharedSchemaPreviewChangingLayout;
        private bool _sharedSchemaPreviewBinding;
        private FormWindowState _sharedSchemaPreviewPreviousWindowState;
        private bool _sharedSchemaPreviewRepaintQueued;

        private const uint RedrawInvalidate = 0x0001;
        private const uint RedrawErase = 0x0004;
        private const uint RedrawAllChildren = 0x0080;
        private const uint RedrawUpdateNow = 0x0100;
        private const uint RedrawFrame = 0x0400;
        private const uint SetRedrawMessage = 0x000B;

        [DllImport("user32.dll", ExactSpelling = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool RedrawWindow(IntPtr handle, IntPtr updateRectangle, IntPtr updateRegion, uint flags);

        [DllImport("user32.dll", EntryPoint = "SendMessageW", ExactSpelling = true)]
        private static extern IntPtr SendRedrawMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);

        private void InitializeSharedSchemaExplorerPreviewUI()
        {
            if (_sharedSchemaPreviewMenu != null || _sharedLeftPanelHostPanel == null)
            {
                return;
            }

            var menu = new ToolStripMenuItem("F7 Preview")
            {
                ToolTipText = "Shared F7: double-click or Enter for typed actions; original F7 retains full context commands."
            };

            menu.Click += SharedSchemaPreviewMenuClick;

            mnuMainForm.Items.Add(menu);

            //Permanent left workspace: no user-visible hide/show switch.
            menu.Visible = false;
            menu.Enabled = false;

            _sharedSchemaPreviewMenu = menu;

            //Keep the internal status host: refreshing and filtering still need an error surface, but no obsolete Preview caption or extra Refresh button.
            var header = new Panel
            {
                Name = "sharedSchemaPreviewHeader",
                Dock = DockStyle.Top,
                Height = 0
            };

            var status = new Label
            {
                Name = "sharedSchemaPreviewStatus",
                Dock = DockStyle.Fill,
                AutoEllipsis = true,
                Text = string.Empty
            };

            header.Controls.Add(status);

            _sharedLeftPanelHostPanel.BorderStyle = BorderStyle.None;
            _sharedLeftPanelHostPanel.BackColor = SystemColors.Control;
            _sharedLeftPanelHostPanel.Anchor = AnchorStyles.Top | AnchorStyles.Bottom | AnchorStyles.Left | AnchorStyles.Right;
            _sharedLeftPanelHostPanel.Controls.Add(header);
            _sharedLeftPanelHostPanel.SizeChanged += SharedSchemaPreviewHostSizeChanged;

            header.BringToFront();

            _sharedSchemaPreviewHeader = header;
            _sharedSchemaPreviewStatus = status;

            tabLeftSchemaExplorer.SizeChanged += SharedSchemaPreviewPageSizeChanged;
            _sharedSchemaPreviewPreviousWindowState = WindowState;
            SizeChanged += SharedSchemaPreviewMainFormSizeChanged;

            InitializeSharedSchemaExplorerFilterUI();
            LayoutSharedSchemaPreviewHost();
            SyncSharedSchemaExplorerPreviewUI();
        }

        private void SharedSchemaPreviewMenuClick(object sender, EventArgs e)
        {
            if (_sharedSchemaPreviewChangingLayout || IsDisposed || Disposing)
            {
                return;
            }

            var state = CaptureSharedLeftPanelHostState();
            var availableWidth = GetSharedSchemaPreviewAvailableWidth();

            if (!SharedSchemaExplorerPreviewPolicy.CanOffer(state, _currentSourceType, tabControl1.Visible, availableWidth))
            {
                _sharedSchemaPreviewRequested = false;

                SyncSharedSchemaExplorerPreviewUI();

                return;
            }

            _sharedSchemaPreviewRequested = true;

            if (_sharedSchemaPreviewRequested)
            {
                //Opening the F7 preview always selects the shared F7 page.
                c1DockingTabLeftPanel.SelectedIndex = 1;
            }

            SyncSharedSchemaExplorerPreviewUI();

            if (_sharedSchemaPreviewRequested)
            {
                //Hide/show does not change the connection. Reuse the live Grid so GroupBy expansion, selection and scroll position survive reopening the preview.
                var hasBoundGrid = _sharedSchemaExplorerGrid != null && !_sharedSchemaExplorerGrid.IsDisposed && _sharedSchemaExplorerGrid.DataSource != null && IsSharedSchemaSnapshotInCurrentScope();

                if (SharedSchemaExplorerPreviewPolicy.ShouldRefreshOnShow(_sharedLeftPanelHostState, _sharedSchemaMetadataSnapshot, _currentSourceType, hasBoundGrid))
                {
                    RefreshSharedSchemaExplorerPreviewMetadata();
                }
            }
        }

        private void SharedSchemaPreviewRefreshClick(object sender, EventArgs e)
        {
            if (AppConfigHelper.IsNotCommitYet)
            {
                var message = LocalizationHelper.GetLanguageString
                (
                    "There is a pending transaction. Please Commit or Rollback first.",
                    "form",
                    GetType().Name,
                    "msg",
                    "PendingTransactionIdleWarning",
                    "Text"
                );

                MessageBox.Show
                (
                    this,
                    message,
                    AppConfigHelper.MessageBoxCaption,
                    MessageBoxButtons.OK,
                    MessageBoxIcon.Warning
                );

                return;
            }

            RefreshSharedSchemaExplorerPreviewMetadata();
        }

        private void SharedSchemaPreviewMainFormSizeChanged(object sender, EventArgs e)
        {
            var currentWindowState = WindowState;
            var restoredFromMinimized = _sharedSchemaPreviewPreviousWindowState == FormWindowState.Minimized && currentWindowState != FormWindowState.Minimized;

            _sharedSchemaPreviewPreviousWindowState = currentWindowState;

            SyncSharedSchemaExplorerPreviewUI();
            LayoutSharedSchemaExplorerPreviewGrid();

            if (restoredFromMinimized)
            {
                QueueSharedSchemaPreviewWorkspaceRepaint();
            }
        }

        private void SharedSchemaPreviewHostSizeChanged(object sender, EventArgs e)
        {
            LayoutSharedSchemaExplorerPreviewGrid();
        }

        private void SharedSchemaPreviewPageSizeChanged(object sender, EventArgs e)
        {
            LayoutSharedSchemaFilterUI();
            LayoutSharedSchemaPreviewHost();
        }

        //A compact, error-only status row replaces the old permanent Preview header.
        //An empty status leaves the Grid directly below the existing F7 toolbar.
        private void SetSharedSchemaExplorerStatus(string message)
        {
            if (_sharedSchemaPreviewStatus == null || _sharedSchemaPreviewHeader == null || _sharedSchemaPreviewHeader.IsDisposed)
            {
                return;
            }

            var text = message ?? string.Empty;

            _sharedSchemaPreviewStatus.Text = text;

            var height = string.IsNullOrWhiteSpace(text) ? 0 : 22;

            if (_sharedSchemaPreviewHeader.Height != height)
            {
                _sharedSchemaPreviewHeader.Height = height;

                LayoutSharedSchemaPreviewHost();
            }
        }

        private void LayoutSharedSchemaPreviewHost()
        {
            if (_sharedLeftPanelHostPanel == null || _sharedLeftPanelHostPanel.IsDisposed || tabLeftSchemaExplorer.IsDisposed)
            {
                return;
            }

            //This host must remain logically visible: CanHandleSharedSchemaExplorerInput requires it. A one-pixel host reserves no usable Grid space.
            var top = tsSchemaBrowser.Bottom;
            var headerHeight = _sharedSchemaPreviewHeader == null ? 0 : _sharedSchemaPreviewHeader.Height;

            _sharedLeftPanelHostPanel.Bounds = new Rectangle(0, top, tabLeftSchemaExplorer.ClientSize.Width, Math.Max(1, headerHeight));

            LayoutSharedSchemaExplorerPreviewGrid();
        }

        private int GetSharedSchemaPreviewAvailableWidth()
        {
            return c1SplitContainerMainWorkspace.ClientSize.Width;
        }

        //The Designer Grid is a page sibling of the transient Preview header, not its child.
        private void LayoutSharedSchemaExplorerPreviewGrid()
        {
            var host = _sharedLeftPanelHostPanel;
            var header = _sharedSchemaPreviewHeader;
            var grid = _sharedSchemaExplorerGrid;

            if (host == null || host.IsDisposed || header == null || header.IsDisposed || grid == null || grid.IsDisposed || !ReferenceEquals(grid.Parent, tabLeftSchemaExplorer))
            {
                return;
            }

            var top = tsSchemaBrowser.Bottom;
            var areaHeight = Math.Max(0, tabLeftSchemaExplorer.ClientSize.Height - top);
            var bounds = SharedSchemaExplorerPreviewPolicy.GetGridBounds(tabLeftSchemaExplorer.ClientSize.Width, areaHeight, header.Height);

            //Leave a one-pixel gap to avoid adjacent Grid and docking-tab borders.
            grid.Bounds = new Rectangle(bounds.X, top + bounds.Y, Math.Max(0, bounds.Width - 1), bounds.Height);

            //In GroupBy mode, resizing the Grid control alone does not stretch its visible tree column.
            //The snapshot has an independent display copy; never modify global metadata here.
            if (grid.DataSource != null && grid.Splits.Count > 0
                && _sharedSchemaMetadataSnapshot != null
                && _sharedSchemaMetadataSnapshot.Table.Columns.Contains("Schema_Browser"))
            {
                var column = grid.Splits[0].DisplayColumns["Schema_Browser"];
                var availableWidth = Math.Max(24, grid.ClientSize.Width - SystemInformation.VerticalScrollBarWidth - 8);

                if (column.Width != availableWidth)
                {
                    column.Width = availableWidth;
                }
            }
        }

        //GroupBy initially exposes only its collapsed root; expand it after the Grid becomes visible.
        private void ExpandSharedSchemaExplorerPreviewDefaultGroups()
        {
            var grid = _sharedSchemaExplorerGrid;

            if (grid == null || grid.IsDisposed || grid.Splits.Count == 0)
            {
                return;
            }

            var defaultLevels = _currentSourceType == DataSourceType.MySql || _currentSourceType == DataSourceType.SqlServer ? 2 : 1;

            for (var index = 0; index < defaultLevels; index++)
            {
                var rows = grid.Splits[0].Rows;

                if (index >= rows.Count || rows[index].RowType != RowTypeEnum.CollapsedGroupRow)
                {
                    break;
                }

                grid.ExpandGroupRow(index);
            }
        }

        private void SyncSharedSchemaExplorerPreviewUI()
        {
            if (_sharedSchemaPreviewChangingLayout || _sharedSchemaPreviewMenu == null || _sharedLeftPanelHostPanel == null || _sharedLeftPanelHostPanel.IsDisposed || tabControl1.IsDisposed || IsDisposed || Disposing)
            {
                return;
            }

            var state = _sharedLeftPanelHostState;

            //F6/F7/F8/F9 is a permanent connected-workspace feature, not a Preview toggle.
            //This only changes visibility. It never authorizes Oracle DDL or relabels cached metadata.
            var keepPinned = SharedSchemaExplorerPreviewPolicy.ShouldKeepPermanentWorkspaceVisible
            (
                state, c1SplitContainerMainWorkspace.Visible, false
            );

            _sharedSchemaPreviewRequested = keepPinned;
            _sharedSchemaPreviewMenu.Enabled = false;
            _sharedSchemaPreviewMenu.Visible = false;

            var showPreview = keepPinned;
            var grid = _sharedSchemaExplorerGrid;
            var showGrid = showPreview && grid != null && !grid.IsDisposed && grid.DataSource != null && IsSharedSchemaSnapshotInCurrentScope();

            if (grid != null && !grid.IsDisposed)
            {
                grid.Visible = showGrid;
            }

            var host = _sharedLeftPanelHostPanel;
            var workspace = c1SplitContainerMainWorkspace;
            var showWorkspace = SharedSchemaExplorerPreviewPolicy.ShouldShowWorkspace(state, workspace.Visible);

            //The filter is useful only after the current metadata snapshot is bound.
            txtSchemaFilter.Visible = showGrid && _sharedWorkspaceLeftPanelVisible;

            //L2-B: right-hand Tab selection and F7 Preview availability never own the left workspace panel.
            //The L1 paint transaction below is reserved for actual connected-workspace transitions only.
            if (_sharedWorkspaceLeftPanelVisible == showWorkspace)
            {
                //Showing an existing F7 preview never relocates the right pane, but its bounds must still follow the current page size.
                if (showPreview)
                {
                    LayoutSharedSchemaPreviewHost();
                    LayoutSharedSchemaExplorerPreviewGrid();
                }

                host.Visible = showPreview;
                _sharedSchemaPreviewMenu.Checked = showPreview;

                return;
            }

            _sharedSchemaPreviewChangingLayout = true;

            var rightPanel = c1SplitterPanelRight;
            var redrawWasSuspended = false;

            try
            {
                //WM_SETREDRAW prevents native Crownwood/C1/Scintilla descendants from painting intermediate coordinates while left-pane visibility relocates the right pane.
                //Always restore it in finally, even if a layout callback throws.
                if (!rightPanel.IsDisposed && rightPanel.IsHandleCreated)
                {
                    SendRedrawMessage(rightPanel.Handle, SetRedrawMessage, IntPtr.Zero, IntPtr.Zero);

                    redrawWasSuspended = true;
                }

                workspace.SuspendLayout();
                rightPanel.SuspendLayout();
                tabControl1.SuspendLayout();

                SetSharedWorkspaceLeftPanelVisible(showWorkspace);

                host.Visible = showPreview;

                if (showPreview)
                {
                    LayoutSharedSchemaPreviewHost();
                    LayoutSharedSchemaExplorerPreviewGrid();
                }

                _sharedSchemaPreviewMenu.Checked = showPreview;
            }
            finally
            {
                try
                {
                    tabControl1.ResumeLayout(true);
                    rightPanel.ResumeLayout(true);
                    workspace.ResumeLayout(true);
                }
                finally
                {
                    if (redrawWasSuspended && !rightPanel.IsDisposed && rightPanel.IsHandleCreated)
                    {
                        SendRedrawMessage(rightPanel.Handle, SetRedrawMessage, new IntPtr(1), IntPtr.Zero);
                    }

                    _sharedSchemaPreviewChangingLayout = false;
                }
            }

            if (showWorkspace)
            {
                ApplySharedWorkspacePreferredDistance();
            }

            //Restore the filter only after the grid and left panel are ready.
            txtSchemaFilter.Visible = showGrid && _sharedWorkspaceLeftPanelVisible;

            //WinForms/C1 child windows may paint asynchronously after the splitter moves.
            //Schedule one descendant redraw after the entire layout transaction completes.
            QueueSharedSchemaPreviewWorkspaceRepaint();
        }

        private void QueueSharedSchemaPreviewWorkspaceRepaint()
        {
            if (_sharedSchemaPreviewRepaintQueued || IsDisposed || Disposing || !IsHandleCreated || WindowState == FormWindowState.Minimized)
            {
                return;
            }

            _sharedSchemaPreviewRepaintQueued = true;

            try
            {
                BeginInvoke(new MethodInvoker(RedrawSharedSchemaPreviewWorkspace));
            }
            catch (InvalidOperationException)
            {
                _sharedSchemaPreviewRepaintQueued = false;
            }
        }

        private void RedrawSharedSchemaPreviewWorkspace()
        {
            _sharedSchemaPreviewRepaintQueued = false;

            if (IsDisposed || Disposing || WindowState == FormWindowState.Minimized)
            {
                return;
            }

            var workspace = c1SplitContainerMainWorkspace;

            if (workspace.IsDisposed || !workspace.Visible || !workspace.IsHandleCreated || !tabControl1.Visible)
            {
                return;
            }

            var rightPanel = c1SplitterPanelRight;

            if (rightPanel.IsDisposed || !rightPanel.Visible || !rightPanel.IsHandleCreated)
            {
                return;
            }

            //Revalidate the actual right-hand layout without recreating editors, Grids or tabs.
            rightPanel.PerformLayout();
            tabControl1.PerformLayout();
            rightPanel.Invalidate(true);
            rightPanel.Update();

            //Include native child windows owned by Crownwood, Scintilla and ComponentOne.
            RedrawWindow(rightPanel.Handle, IntPtr.Zero, IntPtr.Zero, RedrawInvalidate | RedrawErase | RedrawAllChildren | RedrawFrame | RedrawUpdateNow);
        }

        private bool HasSelectedSharedSchemaDatabase()
        {
            return (_currentSourceType != DataSourceType.SqlServer && _currentSourceType != DataSourceType.MySql)
                   || !string.IsNullOrWhiteSpace(DatabaseSqlExecutor.DatabaseName);
        }

        private void ShowSharedSchemaDatabaseRequiredStatus()
        {
            SetSharedSchemaExplorerStatus(LocalizationHelper.GetLanguageString
            (
                "Please use the USE statement to select a particular database first.",
                "form", "QueryForm", "msg", "SelectDatabaseFirst", "Text"
            ));
        }

        //Only for a new logical workspace, never for a normal Refresh or physical Disconnect.
        private static void ClearInitialSharedSchemaMetadataInputs()
        {
            DatabaseSqlExecutor.dtSchema = null;
            DatabaseSqlExecutor.dtTableAndViews = null;
            DatabaseSqlExecutor.dtDatabaseName = null;
            MyGlobal.dtAutoCompleteForAll = null;
            MyLibrary.KeywordsUserDefinedFunctions = string.Empty;
            MyLibrary.KeywordsUserDefinedTables = string.Empty;
            MyLibrary.KeywordsUserDefinedTriggers = string.Empty;
            MyLibrary.KeywordsUserDefinedViews = string.Empty;
        }

        private void InitializeSharedSchemaExplorerMetadata()
        {
            if (!_hasLogicalWorkspaceConnection || _currentSourceType == DataSourceType.None
                || IsDisposed || Disposing || _sharedSchemaPreviewBinding || AppConfigHelper.IsNotCommitYet)
            {
                return;
            }

            ClearInitialSharedSchemaMetadataInputs();

            if (!HasSelectedSharedSchemaDatabase())
            {
                try
                {
                    //No database-scoped metadata exists yet. Retain USE-name lookup support.
                    if (_currentSourceType == DataSourceType.SqlServer)
                    {
                        DatabaseSqlExecutor.UpdateDatabaseInfoForAutoComplete_SqlServer();
                    }
                    else
                    {
                        DatabaseSqlExecutor.UpdateDatabaseInfoForAutoComplete_MySql();
                    }

                    DatabaseSqlExecutor.dtTableAndViews = DatabaseSqlExecutor.dtDatabaseName?.Copy();
                }
                catch (Exception ex)
                {
                    ClearInitialSharedSchemaMetadataInputs();

                    ExceptionDialogService.Show(this, ex);
                }

                ShowSharedSchemaDatabaseRequiredStatus();

                return;
            }

            RefreshSharedSchemaExplorerMetadataCore(true);
        }

        //Manual Refresh keeps its existing UI gate. Ordinary tab selection does not query the DB.
        private void RefreshSharedSchemaExplorerPreviewMetadata()
        {
            if (_sharedSchemaPreviewBinding || !_sharedSchemaPreviewRequested || _sharedLeftPanelHostPanel == null
                || !_sharedLeftPanelHostPanel.Visible || _sharedSchemaPreviewStatus == null || IsDisposed || Disposing)
            {
                return;
            }

            if (!HasSelectedSharedSchemaDatabase())
            {
                ShowSharedSchemaDatabaseRequiredStatus();

                return;
            }

            RefreshSharedSchemaExplorerMetadataCore(false);
        }

        //Startup and manual Refresh share exactly one provider-dispatch and publication path.
        private void RefreshSharedSchemaExplorerMetadataCore(bool isInitialLoad)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                SetSharedSchemaExplorerStatus(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage());

                return;
            }

            if (_sharedSchemaPreviewBinding || !_hasLogicalWorkspaceConnection || IsDisposed || Disposing
                || _sharedLeftPanelHostPanel == null || _sharedLeftPanelHostPanel.IsDisposed
                || _sharedSchemaPreviewStatus == null)
            {
                return;
            }

            if (AppConfigHelper.IsNotCommitYet)
            {
                SetSharedSchemaExplorerStatus("F7: finish the pending transaction before refreshing metadata.");

                return;
            }

            var scopeBefore = GetSharedSchemaDatabaseScope();
            var stateBefore = CaptureSharedLeftPanelHostState();
            var retained = _sharedSchemaMetadataSnapshot;

            var retainSameScope = SharedSchemaMetadataSnapshotPolicy.CanBindForScope
            (
                stateBefore, retained, _currentSourceType, scopeBefore
            );

            //Capture current GroupBy focus BEFORE the progress window and metadata loader.
            _schemaExplorerFocusPendingRestore = isInitialLoad ? null : CaptureSchemaExplorerFocusBeforeRebind();

            _sharedSchemaPreviewBinding = true;

            //The non-Oracle legacy loaders currently publish some globals during load.
            //A failed manual reload restores the previously committed display inputs.
            //This does not claim that the three legacy providers have full Atomic Publication.
            var oldSchema = retainSameScope ? DatabaseSqlExecutor.dtSchema?.Copy() : null;
            var oldTableAndViews = retainSameScope ? DatabaseSqlExecutor.dtTableAndViews?.Copy() : null;
            var oldDatabaseNames = retainSameScope ? DatabaseSqlExecutor.dtDatabaseName?.Copy() : null;
            var oldAutoComplete = retainSameScope ? MyGlobal.dtAutoCompleteForAll?.Copy() : null;
            var oldFunctionKeywords = MyLibrary.KeywordsUserDefinedFunctions;
            var oldTableKeywords = MyLibrary.KeywordsUserDefinedTables;
            var oldTriggerKeywords = MyLibrary.KeywordsUserDefinedTriggers;
            var oldViewKeywords = MyLibrary.KeywordsUserDefinedViews;

            try
            {
                using (var progressForm = new MessageForm())
                {
                    progressForm.Caption = LocalizationHelper.GetLanguageString("Please wait...", "Global", "Global", "msg", "PleaseWait", "Text");
                    progressForm.Info = LocalizationHelper.GetLanguageString("Getting schema information (include all column information of Tables) ...", "Global", "Global", "msg", "GetSchemaInfoIncludeColumn", "Text");

                    progressForm.IsNeedToMovePosition = true;
                    progressForm.StartPosition = FormStartPosition.CenterScreen;
                    progressForm.TopLevel = true;
                    progressForm.Show(this);
                    progressForm.Refresh();

                    //Use the exact four providers' established metadata loaders, but do not pass the MainForm Designer Grid to legacy QueryForm layout routines.
                    switch (_currentSourceType)
                    {
                        case DataSourceType.Oracle:
                            {
                                DatabaseSqlExecutor.UpdateSchemaData_Oracle(null);
                                break;
                            }
                        case DataSourceType.PostgreSql:
                            {
                                DatabaseSqlExecutor.UpdateSchemaData_PostgreSql(null, false);
                                break;
                            }
                        case DataSourceType.SqlServer:
                            {
                                DatabaseSqlExecutor.UpdateSchemaData_SqlServer(null, false);
                                break;
                            }
                        case DataSourceType.MySql:
                            {
                                DatabaseSqlExecutor.UpdateSchemaData_MySql(null);
                                break;
                            }
                        default:
                            {
                                throw new InvalidOperationException("No metadata loader for the current provider.");
                            }
                    }

                    //A DB switch or unexpected connection change during load must not publish new metadata under an unrelated logical scope.
                    var stateAfter = CaptureSharedLeftPanelHostState();

                    if (!stateAfter.IsConnected || stateAfter.ConnectionRevision != stateBefore.ConnectionRevision
                        || !string.Equals(scopeBefore, GetSharedSchemaDatabaseScope(), StringComparison.Ordinal))
                    {
                        throw new InvalidOperationException("Database scope changed during metadata refresh.");
                    }

                    if (!TryBindSharedSchemaExplorerMetadata(DatabaseSqlExecutor.dtSchema, _currentSourceType, true, true))
                    {
                        throw new InvalidOperationException("Metadata was loaded but could not be verified and bound.");
                    }

                    if (isInitialLoad)
                    {
                        //The snapshot is already bound. Finish the visual startup after a right-hand tab exists.
                        SetSharedSchemaExplorerStatus(string.Empty);

                        ClearF7SchemaDirtyAfterSuccessfulReload();

                        return;
                    }

                    var grid = _sharedSchemaExplorerGrid;

                    grid.Visible = true;
                    grid.BringToFront();

                    _sharedLeftPanelHostPanel.BringToFront();

                    LayoutSharedSchemaExplorerPreviewGrid();
                    ExpandSharedSchemaExplorerPreviewDefaultGroups();
                    RestoreSchemaExplorerFocusAfterSuccessfulRebind();

                    //Each QueryForm rebinds from the one published batch. No extra DB query.
                    for (var i = 0; i < tabControl1.TabPages.Count; i++)
                    {
                        if (tabControl1.TabPages[i].Control is QueryForm query)
                        {
                            query.ApplyPublishedSharedSchemaMetadata();
                        }
                    }

                    SetSharedSchemaExplorerStatus(string.Empty);
                    ClearF7SchemaDirtyAfterSuccessfulReload();
                }
            }
            catch (Exception ex)
            {
                if (retainSameScope && string.Equals(scopeBefore, GetSharedSchemaDatabaseScope(), StringComparison.Ordinal))
                {
                    DatabaseSqlExecutor.dtSchema = oldSchema;
                    DatabaseSqlExecutor.dtTableAndViews = oldTableAndViews;
                    DatabaseSqlExecutor.dtDatabaseName = oldDatabaseNames;
                    MyGlobal.dtAutoCompleteForAll = oldAutoComplete;
                    MyLibrary.KeywordsUserDefinedFunctions = oldFunctionKeywords;
                    MyLibrary.KeywordsUserDefinedTables = oldTableKeywords;
                    MyLibrary.KeywordsUserDefinedTriggers = oldTriggerKeywords;
                    MyLibrary.KeywordsUserDefinedViews = oldViewKeywords;

                    //Restore the independent Grid snapshot if an attempted C1 rebind failed.
                    if (!ReferenceEquals(_sharedSchemaMetadataSnapshot, retained))
                    {
                        try
                        {
                            BindSharedSchemaExplorerSnapshot(_sharedSchemaExplorerGrid, retained);

                            _sharedSchemaMetadataSnapshot = retained;
                        }
                        catch (Exception)
                        {
                            _sharedSchemaMetadataSnapshot = null;

                            ClearSharedSchemaExplorerGridBinding(_sharedSchemaExplorerGrid);
                        }
                    }
                }
                else
                {
                    InvalidateSharedSchemaExplorerMetadataIfStale();
                }

                SetSharedSchemaExplorerStatus("F7: metadata refresh failed; previously valid data retained when possible.");

                if (isInitialLoad)
                {
                    if (_sharedLeftPanelHostState.ConnectionRevision == stateBefore.ConnectionRevision
                        && string.Equals(scopeBefore, GetSharedSchemaDatabaseScope(), StringComparison.Ordinal)
                        && !IsSharedSchemaSnapshotInCurrentScope())
                    {
                        ClearInitialSharedSchemaMetadataInputs();
                    }

                    ExceptionDialogService.Show(this, ex);
                }
            }
            finally
            {
                //Restore consumes this on success; failures must never reuse stale UI state.
                _schemaExplorerFocusPendingRestore = null;

                _sharedSchemaPreviewBinding = false;

                SyncSharedSchemaExplorerPreviewUI();
            }
        }

        private void DisposeSharedSchemaExplorerPreviewUI()
        {
            DisposeSharedSchemaExplorerFilterUI();

            SizeChanged -= SharedSchemaPreviewMainFormSizeChanged;
            tabLeftSchemaExplorer.SizeChanged -= SharedSchemaPreviewPageSizeChanged;

            if (_sharedLeftPanelHostPanel != null && !_sharedLeftPanelHostPanel.IsDisposed)
            {
                _sharedLeftPanelHostPanel.SizeChanged -= SharedSchemaPreviewHostSizeChanged;
            }

            if (_sharedSchemaPreviewMenu != null)
            {
                _sharedSchemaPreviewMenu.Click -= SharedSchemaPreviewMenuClick;
                mnuMainForm.Items.Remove(_sharedSchemaPreviewMenu);
                _sharedSchemaPreviewMenu.Dispose();
                _sharedSchemaPreviewMenu = null;
            }

            _sharedSchemaPreviewStatus = null;
            _sharedSchemaPreviewHeader = null;
            _sharedSchemaPreviewRequested = false;
        }
    }
}
