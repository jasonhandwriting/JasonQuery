using C1.Win.C1TrueDBGrid;
using IconLibrary;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Localization;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using JasonQuery.UI.SchemaExplorer;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    //B1-C3C2A: limited central F7 interactions; legacy engine-specific menus remain untouched.
    public partial class MainForm
    {
        private readonly SharedSchemaExplorerMouseGestureGate _sharedSchemaMouseGestureGate = new SharedSchemaExplorerMouseGestureGate();
        private ContextMenuStrip _sharedSchemaCopyContextMenu;
        private ToolStripMenuItem _sharedSchemaCopyNameItem;
        private SchemaExplorerSelectionInfo _sharedSchemaCopySelection;
        private Control _sharedSchemaMenuActiveForm;
        private LeftPanelTargetKind _sharedSchemaMenuTarget;
        private int _sharedSchemaMenuConnectionRevision;
        private ToolStripMenuItem _sharedSchemaRecoveryEntryItem;
        private SharedOracleRecoveryEntryKind _sharedSchemaRecoveryEntryKind;

        private void AttachSharedSchemaExplorerInputHandlers(C1TrueDBGrid grid)
        {
            if (grid == null || grid.IsDisposed)
            {
                return;
            }

            //Each freshly bound grid is independent. Never subscribe twice to the same instance.
            grid.MouseDown -= SharedSchemaExplorerGridMouseDown;
            grid.MouseDown += SharedSchemaExplorerGridMouseDown;
            grid.MouseMove -= SharedSchemaExplorerGridMouseMove;
            grid.MouseMove += SharedSchemaExplorerGridMouseMove;
            grid.RowResize -= SharedSchemaExplorerGridMouseGestureCancelled;
            grid.RowResize += SharedSchemaExplorerGridMouseGestureCancelled;
            grid.MouseLeave -= SharedSchemaExplorerGridMouseGestureCancelled;
            grid.MouseLeave += SharedSchemaExplorerGridMouseGestureCancelled;
            grid.LostFocus -= SharedSchemaExplorerGridMouseGestureCancelled;
            grid.LostFocus += SharedSchemaExplorerGridMouseGestureCancelled;
            grid.VisibleChanged -= SharedSchemaExplorerGridMouseGestureCancelled;
            grid.VisibleChanged += SharedSchemaExplorerGridMouseGestureCancelled;
            grid.MouseDoubleClick -= SharedSchemaExplorerGridMouseDoubleClick;
            grid.MouseDoubleClick += SharedSchemaExplorerGridMouseDoubleClick;
            grid.KeyDown -= SharedSchemaExplorerGridKeyDown;
            grid.KeyDown += SharedSchemaExplorerGridKeyDown;
            grid.MouseUp -= SharedSchemaExplorerGridMouseUp;
            grid.MouseUp += SharedSchemaExplorerGridMouseUp;
        }

        private void DetachSharedSchemaExplorerInputHandlers(C1TrueDBGrid grid)
        {
            _sharedSchemaMouseGestureGate.Cancel();

            if (grid == null)
            {
                return;
            }

            grid.MouseDoubleClick -= SharedSchemaExplorerGridMouseDoubleClick;
            grid.KeyDown -= SharedSchemaExplorerGridKeyDown;
            grid.MouseUp -= SharedSchemaExplorerGridMouseUp;
            grid.MouseDown -= SharedSchemaExplorerGridMouseDown;
            grid.MouseMove -= SharedSchemaExplorerGridMouseMove;
            grid.RowResize -= SharedSchemaExplorerGridMouseGestureCancelled;
            grid.MouseLeave -= SharedSchemaExplorerGridMouseGestureCancelled;
            grid.LostFocus -= SharedSchemaExplorerGridMouseGestureCancelled;
            grid.VisibleChanged -= SharedSchemaExplorerGridMouseGestureCancelled;
            _sharedSchemaCopyContextMenu?.Hide();
            _sharedSchemaCopySelection = null;
        }

        private bool CanHandleSharedSchemaExplorerInput(C1TrueDBGrid grid)
        {
            return !_sharedSchemaPreviewBinding
                   && _sharedSchemaPreviewRequested
                   && _sharedLeftPanelHostPanel != null
                   && _sharedLeftPanelHostPanel.Visible
                   && grid != null
                   && !grid.IsDisposed
                   && grid.Visible
                   && ReferenceEquals(grid, _sharedSchemaExplorerGrid)
                   && SharedSchemaLifecyclePolicy.CanReadCachedMetadata(SharedSchemaMetadataSnapshotPolicy.CanBindForScope(CaptureSharedLeftPanelHostState(), _sharedSchemaMetadataSnapshot, _currentSourceType, GetSharedSchemaDatabaseScope()));
        }

        //Never reuse a snapshot after reconnect, including reconnecting as the SAME Oracle user.
        private bool IsSharedOracleSessionIdentityCurrent()
        {
            if (_currentSourceType != DataSourceType.Oracle)
            {
                return true;
            }

            var reader = MyGlobal.OracleReader;
            var snapshot = _sharedSchemaMetadataSnapshot;

            return reader != null
                   && snapshot != null
                   && snapshot.OracleConnectionId != Guid.Empty
                   && string.Equals(snapshot.OracleVerifiedSessionUser, reader.VerifiedSessionUser, StringComparison.Ordinal)
                   && snapshot.OracleConnectionId == reader.VerifiedConnectionId;
        }

        //Cached F7 input is read-only until a live, verified Oracle session authorizes DB actions.
        private bool CanHandleSharedSchemaExplorerSessionAction()
        {
            var liveIdentityCurrent = _currentSourceType != DataSourceType.Oracle || IsSharedOracleSessionIdentityCurrent();

            return SharedSchemaLifecyclePolicy.CanRunSessionBoundAction(CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid), liveIdentityCurrent);
        }

        private SchemaExplorerSelectionInfo ResolveSharedSchemaExplorerInput(C1TrueDBGrid grid, int displayRowIndex)
        {
            if (!CanHandleSharedSchemaExplorerInput(grid) || displayRowIndex < 0 || grid.Splits.Count == 0 || displayRowIndex >= grid.Splits[0].Rows.Count)
            {
                return null;
            }

            var request = new SchemaExplorerSelectionResolveRequest
            {
                SourceType = _currentSourceType,
                DisplayRowIndex = displayRowIndex,
                IsExternalSelection = false,
                IsShowColumnInfo = Array.IndexOf(_sharedSchemaMetadataSnapshot.GroupColumns, "SchemaName") >= 0,
                //Only Table/View metadata currently has authoritative per-row OracleMetadataOwner.
                RequireOracleOwnerIdentity = _currentSourceType == DataSourceType.Oracle,
                RequireExactNonOracleViewScope = true,
                OracleVerifiedSessionUser = _currentSourceType == DataSourceType.Oracle ? _sharedSchemaMetadataSnapshot.OracleVerifiedSessionUser : string.Empty
            };

            //Resolve from the MainForm grid. Never reuse a QueryForm or SchemaBrowserForm row index.
            var rowReader = new C1SchemaExplorerRowReader(grid);
            var selection = SchemaExplorerSelectionResolver.Resolve(request, rowReader);

            //C2: only the selected Oracle ColumnInfo DataRow can provide the raw dictionary identifiers.
            //Do not change the separately protected legacy SchemaExplorerSelectionResolver.
            if (_currentSourceType == DataSourceType.Oracle && selection != null && selection.IsColumnInfoRow)
            {
                OracleSharedColumnDdlBridgePolicy.TryQualifySelection(selection, rowReader.GetDataRow(displayRowIndex), _sharedSchemaMetadataSnapshot.OracleVerifiedSessionUser);
            }

            //F7-U2-B: the shared Grid's selected Column DataRow supplies its parent Table.
            if (_currentSourceType != DataSourceType.Oracle && selection != null && selection.IsColumnInfoRow)
            {
                var selectedDataRow = rowReader.GetDataRow(displayRowIndex);

                NonOracleSharedAddColumnPreviewPolicy.TryQualifyColumn(selection, selectedDataRow);
                NonOracleSharedColumnDdlBridgePolicy.TryQualifySelection(selection, selectedDataRow);
                SharedSchemaExplorerContextMenuPolicy.TryQualifyPostgreSqlViewColumnName(selection, selectedDataRow);
                SharedSchemaExplorerContextMenuPolicy.TryQualifySqlServerViewColumnName(selection, selectedDataRow);
            }

            if (selection != null && (_currentSourceType == DataSourceType.Oracle || _currentSourceType == DataSourceType.MySql))
            {
                SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName
                (
                    selection, rowReader.GetSchemaDataTable(),
                    selection.IsGroupRow ? null : rowReader.GetDataRow(displayRowIndex), _sharedSchemaMetadataSnapshot.OracleVerifiedSessionUser
                );
            }

            return selection;
        }

        private bool TryActivateSharedSchemaExplorerInput(C1TrueDBGrid grid, int displayRowIndex, SharedSchemaExplorerInputKind input)
        {
            var selection = ResolveSharedSchemaExplorerInput(grid, displayRowIndex);
            var state = CaptureSharedLeftPanelHostState();
            SchemaExplorerActionKind action;

            if (!SharedSchemaExplorerInteractionPolicy.TryGetAction(state.ActiveTarget, selection, input, out action))
            {
                return false;
            }

            //F7 typed input only performs QueryForm paste or SchemaBrowser navigation.
            //The current Metadata Snapshot, connection revision and database scope must remain valid. A physical Oracle session may be reconnected for SchemaBrowser's read-only queries.
            if (!CanHandleSharedSchemaExplorerInput(grid))
            {
                return false;
            }

            //Do not let a legacy first-row metadata match navigate to a different group scope.
            if (action == SchemaExplorerActionKind.SelectionChanged && selection.SourceType != DataSourceType.Oracle && selection.IsGroupRow)
            {
                var scopeLevel = SchemaExplorerGroupLevelPolicy.GetSchemaTypeGroupLevel(selection.SourceType) - 1;
                var parentScope = new C1SchemaExplorerRowReader(grid).FindPreviousGroupText(displayRowIndex, scopeLevel);

                if (string.IsNullOrWhiteSpace(parentScope) || !string.Equals(selection.SchemaNode, parentScope, StringComparison.Ordinal))
                {
                    TryFocusActiveBrowserObjectInSharedSchemaExplorer();

                    return false;
                }
            }

            //The existing bridge copies portable semantics, zeros local indices, then checks the active tab.
            var handled = TryDispatchActiveSchemaExplorerAction(selection, action);

            if (action == SchemaExplorerActionKind.SelectionChanged && state.ActiveTarget == LeftPanelTargetKind.SchemaBrowserForm)
            {
                //Synchronize visual focus with the Browser's current object after navigation or refusal.
                TryFocusActiveBrowserObjectInSharedSchemaExplorer();
            }

            return handled;
        }

        private void SharedSchemaExplorerGridMouseDown(object sender, MouseEventArgs e)
        {
            //Every new press invalidates the preceding gesture, even if this press is ineligible.
            _sharedSchemaMouseGestureGate.Cancel();

            if (e.Button != MouseButtons.Left || !(sender is C1TrueDBGrid grid))
            {
                return;
            }

            try
            {
                if (CanHandleSharedSchemaExplorerInput(grid))
                {
                    //The native resize cursor prevents a very small resize from becoming a click even when RowResize is raised after MouseUp. Never cancel the C1 resize itself.
                    var cursor = Cursor.Current;

                    if (Cursors.SizeNS.Equals(cursor) || Cursors.HSplit.Equals(cursor))
                    {
                        return;
                    }

                    var row = GetSharedSchemaExplorerGestureRow(grid, e.Location);
                    var dragSize = SystemInformation.DragSize;

                    _sharedSchemaMouseGestureGate.Begin(grid, true, row, e.X, e.Y, dragSize.Width, dragSize.Height);
                }
            }
            catch (Exception)
            {
                //C1 may be regrouping; leave the gesture unauthorized.
            }
        }

        private void SharedSchemaExplorerGridMouseMove(object sender, MouseEventArgs e)
        {
            _sharedSchemaMouseGestureGate.ObserveMove(sender, e.Button == MouseButtons.Left, e.X, e.Y);
        }

        private static int GetSharedSchemaExplorerGestureRow(C1TrueDBGrid grid, Point location)
        {
            try
            {
                if (grid == null || grid.IsDisposed || !grid.ClientRectangle.Contains(location) || grid.Splits.Count == 0)
                {
                    return -1;
                }

                var row = grid.RowContaining(location.Y);

                return row >= 0 && row < grid.Splits[0].Rows.Count ? row : -1;
            }
            catch (Exception)
            {
                //A failed C1 hit test must never authorize navigation.
                return -1;
            }
        }

        private void SharedSchemaExplorerGridMouseGestureCancelled(object sender, EventArgs e)
        {
            _sharedSchemaMouseGestureGate.Cancel();
        }

        private void SharedSchemaExplorerGridMouseDoubleClick(object sender, MouseEventArgs e)
        {
            _sharedSchemaMouseGestureGate.Cancel();

            if (e.Button != MouseButtons.Left || !(sender is C1TrueDBGrid grid))
            {
                return;
            }

            try
            {
                TryActivateSharedSchemaExplorerInput(grid, grid.RowContaining(e.Y), SharedSchemaExplorerInputKind.DoubleClick);
            }
            catch (Exception)
            {
                //The preview must not crash a working legacy F7 when C1 is regrouping.
            }
        }

        private void SharedSchemaExplorerGridKeyDown(object sender, KeyEventArgs e)
        {
            if (e.KeyCode != Keys.Enter || !(sender is C1TrueDBGrid grid))
            {
                return;
            }

            try
            {
                if (TryActivateSharedSchemaExplorerInput(grid, grid.Row, SharedSchemaExplorerInputKind.Enter))
                {
                    e.Handled = true;
                    e.SuppressKeyPress = true;
                }
            }
            catch (Exception)
            {
                //Leave the original F7 route available; do not consume an unsuccessful action.
            }
        }

        private void SharedSchemaExplorerGridMouseUp(object sender, MouseEventArgs e)
        {
            var grid = sender as C1TrueDBGrid;

            //Consume before any early return. A modal close can deliver MouseUp without a Grid MouseDown.
            //Use exactly the release row validated by the gesture; never perform a second hit test for activation.
            var releaseRow = e.Button == MouseButtons.Left ? GetSharedSchemaExplorerGestureRow(grid, e.Location) : -1;
            var hasLeftGesture = _sharedSchemaMouseGestureGate.TryConsume(grid, e.Button == MouseButtons.Left, releaseRow, e.X, e.Y);

            if (grid == null || !CanHandleSharedSchemaExplorerInput(grid))
            {
                return;
            }

            if (e.Button == MouseButtons.Left)
            {
                if (e.Clicks == 1 && hasLeftGesture)
                {
                    try
                    {
                        TryActivateSharedSchemaExplorerInput(grid, releaseRow, SharedSchemaExplorerInputKind.LeftClick);
                    }
                    catch (Exception)
                    {
                        //C1 may be regrouping; never turn a failed LeftClick into a database action.
                    }
                }

                return;
            }

            if (e.Button != MouseButtons.Right)
            {
                return;
            }

            SchemaExplorerSelectionInfo selection;

            var displayRowIndex = grid.RowContaining(e.Y);

            try
            {
                selection = ResolveSharedSchemaExplorerInput(grid, displayRowIndex);
            }
            catch (Exception)
            {
                return;
            }

            var context = CaptureLeftPanelContext();
            var state = CaptureSharedLeftPanelHostState();
            var activeForm = tabControl1.SelectedTab?.Control;

            if (context == null || !context.IsConnected || state == null || activeForm == null || selection == null || selection.SourceType != _currentSourceType)
            {
                return;
            }

            var commands = SharedSchemaExplorerContextMenuPolicy.Plan(context.ActiveTarget, selection);

            if (commands.Count == 0 || !SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(selection, out var headingText))
            {
                return;
            }

            //Select the right-click target without changing the visible scroll position.
            try
            {
                grid.Select(displayRowIndex, 0, 1, 1, false);
                grid.Focus();

                if (grid.Row != displayRowIndex)
                {
                    return;
                }
            }
            catch (Exception)
            {
                //Do not offer actions against an object that could not be focused.
                return;
            }

            //L2-C3-B1: render the complete command plan, but execute Copy only.
            //Other commands stay disabled until their target-specific handlers are qualified.
            DisposeSharedSchemaCopyContextMenu();

            var menu = new ContextMenuStrip();
            var heading = menu.Items.Add(headingText.Replace("&", "&&"));
            var canCopy = SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _);

            heading.Enabled = false;
            menu.Items.Add("-");

            foreach (var command in commands)
            {
                //L2-C3-C2 / F7-U1: separate Table and Column commands for all providers.
                if (command == SharedSchemaExplorerMenuCommand.OpenSchemaBrowser || command == SharedSchemaExplorerMenuCommand.CommentTable || (command == SharedSchemaExplorerMenuCommand.AddColumn && selection.Kind != SchemaExplorerSelectionKind.ColumnInfo && !selection.IsColumnInfoRow))
                {
                    menu.Items.Add("-");
                }

                if (command == SharedSchemaExplorerMenuCommand.CopyToClipboard && menu.Items.Count > 2)
                {
                    menu.Items.Add("-");
                }

                var item = new ToolStripMenuItem(GetSharedSchemaMenuCaption(context.ActiveTarget, selection, command));

                item.Tag = command;

                //F7-U4B-B: icons are presentation-only.
                //Never change Enabled or the existing command execution gates.
                var iconName = GetSharedSchemaMenuIconName(command);

                if (!string.IsNullOrEmpty(iconName))
                {
                    item.Image = IconManager.GetImage(MyGlobal.IconLibrary, iconName);
                }

                var isCopy = command == SharedSchemaExplorerMenuCommand.CopyToClipboard;
                var isPaste = SharedSchemaExplorerPastePolicy.IsPasteCommand(command) && SharedSchemaExplorerPastePolicy.TryBuildText(context.ActiveTarget, selection, command, out _);

                var pasteReceiverReady = (context.ActiveTarget == LeftPanelTargetKind.OtherForm && activeForm != null && !(activeForm is QueryForm) && !(activeForm is SchemaBrowserForm))
                                         || (context.ActiveTarget == LeftPanelTargetKind.SchemaBrowserForm && activeForm is SchemaBrowserForm)
                                         || (context.ActiveTarget == LeftPanelTargetKind.QueryForm && activeForm is QueryForm query && query.CanAcceptSharedSchemaExplorerPaste);

                //F7-U4B-C1: read-only form entry is separate from structural DDL.
                var cachedSnapshotReadable = CanHandleSharedSchemaExplorerInput(grid);

                var isReadOnlyAction = SharedSchemaExplorerObjectCommandPolicy.CanOfferReadOnlyAction
                (
                    context.ActiveTarget,
                    selection,
                    command,
                    cachedSnapshotReadable
                );

                var isDdlGenerator = SharedSchemaDdlInteractionPolicy.CanOpenGenerator
                (
                    context.ActiveTarget,
                    selection,
                    command,
                    cachedSnapshotReadable
                );

                var isObjectAction = (isReadOnlyAction || isDdlGenerator || CanHandleSharedSchemaExplorerSessionAction())
                                      && SharedSchemaExplorerObjectCommandPolicy.CanExecute(context.ActiveTarget, selection, command);

                //The shared SQL Server DDL menu and click dispatch use the same catalog identity guard.
                isObjectAction = isObjectAction && NonOracleSharedAddColumnPreviewPolicy.CanOfferSqlServerDdlCommand(selection, command);

                item.Enabled = (isCopy && canCopy) || (isPaste && pasteReceiverReady) || isObjectAction;

                if (isCopy)
                {
                    item.Click += SharedSchemaCopyNameClick;
                    _sharedSchemaCopyNameItem = item;
                    item.ShortcutKeys = Keys.Control | Keys.C;
                }

                if (isPaste)
                {
                    item.ShortcutKeys = GetSharedSchemaPasteShortcut(command);

                    if (item.Enabled)
                    {
                        item.Click += SharedSchemaPasteClick;
                    }
                }

                if (isObjectAction && item.Enabled)
                {
                    item.Click += SharedSchemaObjectMenuClick;
                }

                if (!item.Enabled)
                {
                    item.ToolTipText = "This command is unavailable in the current context.";
                }

                menu.Items.Add(item);
            }

            //L2B-1: information-only recovery entry. NEVER reconnect or refresh during menu construction.
            var recoveryKind = ResolveSharedOracleRecoveryEntryKind(context.ActiveTarget, selection);
            var recoveryContext = CreateSharedOracleRecoveryEntryContext(context, state, activeForm, false, true);

            if (SharedOracleRecoveryEntryPolicy.CanOfferEntry(recoveryContext, recoveryKind))
            {
                menu.Items.Add("-");

                var recoveryItem = new ToolStripMenuItem("Oracle connection and fresh schema required...");

                recoveryItem.ToolTipText = "Provides guidance only. Does not reconnect, query metadata, or execute DDL.";
                recoveryItem.Click += SharedOracleRecoveryEntryClick;

                menu.Items.Add(recoveryItem);

                _sharedSchemaRecoveryEntryItem = recoveryItem;
                _sharedSchemaRecoveryEntryKind = recoveryKind;
            }

            _sharedSchemaCopyContextMenu = menu;
            _sharedSchemaCopySelection = selection;
            _sharedSchemaMenuActiveForm = activeForm;
            _sharedSchemaMenuTarget = context.ActiveTarget;
            _sharedSchemaMenuConnectionRevision = state.ConnectionRevision;

            menu.Show(grid, new Point(e.X, e.Y));
        }

        //F7-U4B-B: use the established legacy QueryForm F7 menu icons.
        //Presentation only. Command availability remains unchanged.
        private static string GetSharedSchemaMenuIconName(SharedSchemaExplorerMenuCommand command)
        {
            switch (command)
            {
                case SharedSchemaExplorerMenuCommand.ShowDdl:
                    {
                        return "Show SQL Statement 16x16.ico";
                    }
                case SharedSchemaExplorerMenuCommand.OpenSchemaBrowser:
                    {
                        return "Schema Browser 16x16.ico";
                    }
                case SharedSchemaExplorerMenuCommand.GenerateSqlStatement:
                    {
                        return "Generate SQL Statement 16x16.ico";
                    }
                case SharedSchemaExplorerMenuCommand.CommentTable:
                    {
                        return "Table Comment.ico";
                    }
                case SharedSchemaExplorerMenuCommand.DropTable:
                    {
                        return "Table Drop.ico";
                    }
                case SharedSchemaExplorerMenuCommand.RenameTable:
                    {
                        return "Table Rename.ico";
                    }
                case SharedSchemaExplorerMenuCommand.TruncateTable:
                    {
                        return "Table Truncate.ico";
                    }
                case SharedSchemaExplorerMenuCommand.AddColumn:
                    {
                        return "Column Add.ico";
                    }
                case SharedSchemaExplorerMenuCommand.CommentColumn:
                    {
                        return "Column Comment.ico";
                    }
                case SharedSchemaExplorerMenuCommand.DropColumn:
                    {
                        return "Column Drop.ico";
                    }
                case SharedSchemaExplorerMenuCommand.RenameColumn:
                    {
                        return "Column Rename.ico";
                    }
                case SharedSchemaExplorerMenuCommand.CopyToClipboard:
                    {
                        return "Copy 16x16.ico";
                    }
                case SharedSchemaExplorerMenuCommand.PasteSelectAll:
                    {
                        return "Paste2Editor 16x16.ico";
                    }
                case SharedSchemaExplorerMenuCommand.PasteName:
                    {
                        return "Paste2Editor 16x16.ico";
                    }
                default:
                    {
                        return string.Empty;
                    }
            }
        }

        //L2B-1: resolve from the already-qualified row and existing target/menu policy.
        //This is an entry classification, NOT permission to access Oracle.
        private static SharedOracleRecoveryEntryKind ResolveSharedOracleRecoveryEntryKind(LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection)
        {
            if (SharedSchemaExplorerObjectCommandPolicy.CanExecute(target, selection, SharedSchemaExplorerMenuCommand.CommentTable))
            {
                return SharedOracleRecoveryEntryKind.Table;
            }

            if (SharedSchemaExplorerObjectCommandPolicy.CanExecute(target, selection, SharedSchemaExplorerMenuCommand.CommentColumn))
            {
                return SharedOracleRecoveryEntryKind.Column;
            }

            return SharedOracleRecoveryEntryKind.None;
        }

        private SharedOracleSessionRecoveryContext CreateSharedOracleRecoveryEntryContext(LeftPanelContext context, SharedLeftPanelHostState state, Control activeForm, bool explicitInvocation, bool menuCurrent)
        {
            var sourceCurrent = _currentSourceType == DataSourceType.Oracle && DatabaseSqlExecutor.CurrentDataSource == _currentSourceType;
            var activeTarget = context != null && (context.ActiveTarget == LeftPanelTargetKind.QueryForm || context.ActiveTarget == LeftPanelTargetKind.SchemaBrowserForm);

            return new SharedOracleSessionRecoveryContext
            {
                IsOracleWorkspace = sourceCurrent,
                HasCurrentLogicalSnapshot = CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid),
                IsDatabaseBackedAction = true,
                IsActiveTabAndMenuCurrent = menuCurrent && state != null && context != null && context.IsConnected && context.SchemaReady && activeTarget && activeForm != null && ReferenceEquals(tabControl1.SelectedTab?.Control, activeForm),
                IsExplicitUserInvocation = explicitInvocation,
                HasUnsafeTransactionState = AppConfigHelper.IsNotCommitYet,
                IsLiveSessionVerified = CanHandleSharedSchemaExplorerSessionAction(),
                //Fresh evidence is deliberately unavailable until L2B-2; never infer it from old dtSchema.
                IsFreshMetadataFromLiveSession = false,
                HasSameDatabaseAndOwnerScope = false,
                IsExactTargetReResolved = false,
                IsFreshSnapshotSessionIdentityCurrent = false
            };
        }

        private void SharedOracleRecoveryEntryClick(object sender, EventArgs e)
        {
            var item = sender as ToolStripMenuItem;
            var selection = _sharedSchemaCopySelection;
            var state = CaptureSharedLeftPanelHostState();
            var context = CaptureLeftPanelContext();
            var activeForm = tabControl1.SelectedTab?.Control;

            if (item == null || !item.Enabled || !ReferenceEquals(item, _sharedSchemaRecoveryEntryItem)
                || !ReferenceEquals(item.Owner, _sharedSchemaCopyContextMenu) || selection == null || state == null || context == null
                || state.ConnectionRevision != _sharedSchemaMenuConnectionRevision || !ReferenceEquals(activeForm, _sharedSchemaMenuActiveForm)
                || context.ActiveTarget != _sharedSchemaMenuTarget || selection.SourceType != _currentSourceType
                || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid))
            {
                return;
            }

            var kind = ResolveSharedOracleRecoveryEntryKind(context.ActiveTarget, selection);

            if (kind == SharedOracleRecoveryEntryKind.None || kind != _sharedSchemaRecoveryEntryKind)
            {
                return;
            }

            //A menu captured before a grid rebind or tab change cannot even request recovery guidance.
            SchemaExplorerSelectionInfo current;

            try
            {
                current = ResolveSharedSchemaExplorerInput(_sharedSchemaExplorerGrid, selection.DisplayRowIndex);
            }
            catch (Exception)
            {
                return;
            }

            var sameRow = kind == SharedOracleRecoveryEntryKind.Table ? OracleSharedTableDdlBridgePolicy.IsSameTableDataRow(selection, current) : OracleSharedColumnDdlBridgePolicy.IsSameColumnDataRow(selection, current);

            if (!sameRow)
            {
                return;
            }

            var recoveryContext = CreateSharedOracleRecoveryEntryContext(context, state, activeForm, true, true);

            if (!SharedOracleRecoveryEntryPolicy.CanAcceptExplicitClick(recoveryContext, kind))
            {
                return;
            }

            //L2B-1 does not open Oracle, republish metadata, or invoke any DDL form.
            MessageBox.Show("This Oracle object action requires a newly verified connection and fresh schema metadata. "
                            + "Automatic recovery is not enabled yet. Use the SQL Editor's Refresh Schema, then reselect the object. "
                            + "No database action has been executed.",
                            AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);
        }

        private static string GetSharedSchemaMenuCaption(LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection, SharedSchemaExplorerMenuCommand command)
        {
            var pasteTitle = LocalizationHelper.GetLanguageString("Paste to Query Editor", "form", "GenerateSqlForm", "object", "btnPasteToQueryEditor", "Text");

            switch (command)
            {
                case SharedSchemaExplorerMenuCommand.ShowDdl:
                    {
                        var text = LocalizationHelper.GetLanguageString("Show DDL Statement", "Global", "Global", "msg", "ShowDDL", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.OpenSchemaBrowser:
                    {
                        var text = LocalizationHelper.GetLanguageString("Schema Browser", "form", "SchemaBrowserForm", "object", "this", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.GenerateSqlStatement:
                    {
                        var text = LocalizationHelper.GetLanguageString("Generate SQL Statement", "form", "GenerateSqlForm", "object", "this", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.CommentTable:
                    {
                        var text = LocalizationHelper.GetLanguageString("Comment Table", "form", "EditTableForm", "object", "CommentTable", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.DropTable:
                    {
                        var text = LocalizationHelper.GetLanguageString("Drop Table", "form", "EditTableForm", "object", "DropTable", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.RenameTable:
                    {
                        var text = LocalizationHelper.GetLanguageString("Rename Table", "form", "EditTableForm", "object", "RenameTable", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.TruncateTable:
                    {
                        var text = LocalizationHelper.GetLanguageString("Truncate Table", "form", "EditTableForm", "object", "TruncateTable", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.AddColumn:
                    {
                        var text = LocalizationHelper.GetLanguageString("Add Column...", "form", "EditColumnForm", "object", "AddColumn", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.CommentColumn:
                    {
                        var text = LocalizationHelper.GetLanguageString("Comment Column...", "form", "EditColumnForm", "object", "CommentColumn", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.DropColumn:
                    {
                        var text = LocalizationHelper.GetLanguageString("Drop Column...", "form", "EditColumnForm", "object", "DropColumn", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.RenameColumn:
                    {
                        var text = LocalizationHelper.GetLanguageString("Rename Column...", "form", "EditColumnForm", "object", "RenameColumn", "Text");

                        return $"{text}...";
                    }
                case SharedSchemaExplorerMenuCommand.CopyToClipboard:
                    {
                        var copyTitle = LocalizationHelper.GetLanguageString("Copy to Clipboard", "form", "GenerateSqlForm", "object", "btnCopyToClipboard", "Text");

                        return SharedSchemaExplorerContextMenuPolicy.BuildCopyPasteCaption(copyTitle, target, selection, command);
                    }
                case SharedSchemaExplorerMenuCommand.PasteName:
                case SharedSchemaExplorerMenuCommand.PasteSelectAll:
                    {
                        return SharedSchemaExplorerContextMenuPolicy.BuildCopyPasteCaption(pasteTitle, target, selection, command);
                    }
                case SharedSchemaExplorerMenuCommand.PasteComma:
                    {
                        return $"{pasteTitle} + \", \"";
                    }
                case SharedSchemaExplorerMenuCommand.PasteCommaNewLine:
                    {
                        return $"{pasteTitle} + \", \\r\\n\"";
                    }
                case SharedSchemaExplorerMenuCommand.PasteNewLine:
                    {
                        return $"{pasteTitle} + \"\\r\\n\"";
                    }
                default:
                    {
                        return command.ToString();
                    }
            }
        }

        private static Keys GetSharedSchemaPasteShortcut(SharedSchemaExplorerMenuCommand command)
        {
            switch (command)
            {
                case SharedSchemaExplorerMenuCommand.PasteSelectAll:
                    {
                        return Keys.Control | Keys.V;
                    }
                case SharedSchemaExplorerMenuCommand.PasteName:
                    {
                        return Keys.Control | Keys.Alt | Keys.V;
                    }
                case SharedSchemaExplorerMenuCommand.PasteComma:
                    {
                        return Keys.Control | Keys.Shift | Keys.V;
                    }
                case SharedSchemaExplorerMenuCommand.PasteCommaNewLine:
                    {
                        return Keys.Alt | Keys.Shift | Keys.V;
                    }
                case SharedSchemaExplorerMenuCommand.PasteNewLine:
                    {
                        return Keys.Control | Keys.Alt | Keys.Shift | Keys.V;
                    }
                default:
                    {
                        return Keys.None;
                    }
            }
        }

        private void SharedSchemaPasteClick(object sender, EventArgs e)
        {
            if (!(sender is ToolStripMenuItem item) || !(item.Tag is SharedSchemaExplorerMenuCommand command) || !item.Enabled || !ReferenceEquals(item.Owner, _sharedSchemaCopyContextMenu))
            {
                return;
            }

            var selection = _sharedSchemaCopySelection;
            var state = CaptureSharedLeftPanelHostState();
            var context = CaptureLeftPanelContext();
            var activeForm = tabControl1.SelectedTab?.Control;

            if (selection == null || state == null || context == null || !context.IsConnected || !context.SchemaReady
                || state.ConnectionRevision != _sharedSchemaMenuConnectionRevision
                || !ReferenceEquals(activeForm, _sharedSchemaMenuActiveForm)
                || context.ActiveTarget != _sharedSchemaMenuTarget
                || selection.SourceType != _currentSourceType
                || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid)
                || !SharedSchemaExplorerPastePolicy.TryBuildText(context.ActiveTarget, selection, command, out var pasteText))
            {
                return;
            }

            if (context.ActiveTarget == LeftPanelTargetKind.QueryForm && activeForm is QueryForm query)
            {
                query.TryPasteSharedSchemaExplorerText(pasteText);
                return;
            }

            if ((context.ActiveTarget == LeftPanelTargetKind.SchemaBrowserForm && activeForm is SchemaBrowserForm)
                || (context.ActiveTarget == LeftPanelTargetKind.OtherForm && activeForm != null && !(activeForm is QueryForm) && !(activeForm is SchemaBrowserForm)))
            {
                //Explicit cross-form paste uses the dedicated SQL Editor, creating one when necessary.
                PasteFromSchemaBrowser(pasteText);
            }
        }

        private void SharedSchemaCopyNameClick(object sender, EventArgs e)
        {
            var selection = _sharedSchemaCopySelection;
            var state = CaptureSharedLeftPanelHostState();
            var context = CaptureLeftPanelContext();

            if (selection == null || state == null || context == null
                || state.ConnectionRevision != _sharedSchemaMenuConnectionRevision
                || !ReferenceEquals(tabControl1.SelectedTab?.Control, _sharedSchemaMenuActiveForm)
                || context.ActiveTarget != _sharedSchemaMenuTarget
                || selection.SourceType != _currentSourceType
                || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid)
                || !SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copyText))
            {
                return;
            }

            try
            {
                Clipboard.SetText(copyText);
            }
            catch (Exception)
            {
                //Clipboard availability is outside the preview's ownership.
            }
        }

        private void DisposeSharedSchemaCopyContextMenu()
        {
            _sharedSchemaCopySelection = null;
            _sharedSchemaMenuActiveForm = null;
            _sharedSchemaMenuTarget = LeftPanelTargetKind.None;
            _sharedSchemaMenuConnectionRevision = 0;

            if (_sharedSchemaCopyNameItem != null)
            {
                _sharedSchemaCopyNameItem.Click -= SharedSchemaCopyNameClick;
                _sharedSchemaCopyNameItem = null;
            }

            if (_sharedSchemaRecoveryEntryItem != null)
            {
                _sharedSchemaRecoveryEntryItem.Click -= SharedOracleRecoveryEntryClick;
                _sharedSchemaRecoveryEntryItem = null;
            }

            _sharedSchemaRecoveryEntryKind = SharedOracleRecoveryEntryKind.None;

            if (_sharedSchemaCopyContextMenu != null)
            {
                _sharedSchemaCopyContextMenu.Dispose();
                _sharedSchemaCopyContextMenu = null;
            }
        }

        private void DisposeSharedSchemaExplorerInputHandlers()
        {
            DisposeSharedSchemaCopyContextMenu();
        }
    }
}
