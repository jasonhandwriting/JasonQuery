using IconLibrary;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Localization;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.Helpers;
using JasonQuery.UI.LeftPanel;
using System;
using System.Data;
using System.Linq;
using System.Windows.Forms;
using TabPage = Crownwood.Magic.Controls.TabPage;

namespace JasonQuery.UI.Forms
{
    //L2-C3-C2: guarded read-only object actions. Structural changes remain disabled until L2-C3-D.
    public partial class MainForm
    {
        private void SharedSchemaObjectMenuClick(object sender, EventArgs e)
        {
            //A menu command, including a modal Viewer, cannot inherit a Grid left gesture.
            _sharedSchemaMouseGestureGate.Cancel();

            if (!(sender is ToolStripMenuItem item) || !(item.Tag is SharedSchemaExplorerMenuCommand command) || !item.Enabled || !ReferenceEquals(item.Owner, _sharedSchemaCopyContextMenu))
            {
                return;
            }

            var selection = _sharedSchemaCopySelection;
            var state = CaptureSharedLeftPanelHostState();
            var context = CaptureLeftPanelContext();
            var activeTab = tabControl1.SelectedTab;
            var activeForm = activeTab?.Control;

            //F7-U4B-C1: read-only form entry uses the existing qualified menu policy.
            var isReadOnlyAction = context != null
                                   && selection != null
                                   && SharedSchemaExplorerObjectCommandPolicy.CanOfferReadOnlyAction
                                      (
                                          context.ActiveTarget,
                                          selection,
                                          command,
                                          CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid)
                                      );

            if (selection == null || state == null || context == null || !context.IsConnected || !context.SchemaReady
                || state.ConnectionRevision != _sharedSchemaMenuConnectionRevision
                || !ReferenceEquals(activeForm, _sharedSchemaMenuActiveForm)
                || context.ActiveTarget != _sharedSchemaMenuTarget
                || selection.SourceType != _currentSourceType
                || DatabaseSqlExecutor.CurrentDataSource != _currentSourceType
                || (
                       !isReadOnlyAction
                       && !SharedSchemaDdlInteractionPolicy.CanOpenGenerator(context.ActiveTarget, selection, command, CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid))
                       && !CanHandleSharedSchemaExplorerSessionAction()
                   )
                || !SharedSchemaExplorerObjectCommandPolicy.CanExecute(context.ActiveTarget, selection, command))
            {
                return;
            }

            //Tab remains the active, correctly-typed receiving form at execution time.
            if (context.ActiveTarget == LeftPanelTargetKind.QueryForm && !(activeForm is QueryForm))
            {
                return;
            }

            if (context.ActiveTarget == LeftPanelTargetKind.SchemaBrowserForm && !(activeForm is SchemaBrowserForm))
            {
                return;
            }

            try
            {
                if (isReadOnlyAction)
                {
                    //The selected row must still identify the same object.
                    var current = ResolveSharedSchemaExplorerInput
                    (
                        _sharedSchemaExplorerGrid,
                        selection.DisplayRowIndex
                    );

                    if (current == null
                        || current.DisplayRowIndex != selection.DisplayRowIndex
                        || current.Kind != selection.Kind
                        || current.SourceType != selection.SourceType
                        || !string.Equals(current.SchemaType, selection.SchemaType, StringComparison.Ordinal)
                        || !string.Equals(current.SchemaName, selection.SchemaName, StringComparison.Ordinal)
                        || !string.Equals(current.SchemaNode, selection.SchemaNode, StringComparison.Ordinal)
                        || !string.Equals(current.SchemaDbo, selection.SchemaDbo, StringComparison.Ordinal)
                        || !string.Equals(current.ObjectId, selection.ObjectId, StringComparison.Ordinal)
                        || !string.Equals(current.MySqlRawIndexTableName, selection.MySqlRawIndexTableName, StringComparison.Ordinal)
                        || !string.Equals(current.MySqlRawIndexName, selection.MySqlRawIndexName, StringComparison.Ordinal)
                        || !string.Equals(current.OracleSelectedOwner, selection.OracleSelectedOwner, StringComparison.Ordinal)
                        || current.HasQualifiedOracleSelectedOwner != selection.HasQualifiedOracleSelectedOwner
                        || !string.Equals(current.PackageSpecBody, selection.PackageSpecBody, StringComparison.Ordinal)
                        || !SharedSchemaExplorerObjectCommandPolicy.CanOfferReadOnlyAction(context.ActiveTarget, current, command, true))
                    {
                        return;
                    }
                }

                switch (command)
                {
                    case SharedSchemaExplorerMenuCommand.ShowDdl:
                        {
                            ShowSharedSchemaDdl(selection);

                            break;
                        }
                    case SharedSchemaExplorerMenuCommand.OpenSchemaBrowser:
                        {
                            TryOpenSchemaBrowserTab(selection);

                            break;
                        }
                    case SharedSchemaExplorerMenuCommand.GenerateSqlStatement:
                        {
                            OpenSharedGenerateSql(selection, activeTab.AccessibleDescription);

                            break;
                        }
                    case SharedSchemaExplorerMenuCommand.CommentTable:
                    case SharedSchemaExplorerMenuCommand.DropTable:
                    case SharedSchemaExplorerMenuCommand.RenameTable:
                    case SharedSchemaExplorerMenuCommand.TruncateTable:
                        {
                            if (_currentSourceType == DataSourceType.Oracle)
                            {
                                TryOpenSharedOracleTableDdl(selection, command);
                            }
                            else
                            {
                                TryOpenSharedNonOracleTableDdl(selection, command);
                            }

                            break;
                        }
                    case SharedSchemaExplorerMenuCommand.AddColumn:
                        {
                            if (_currentSourceType == DataSourceType.Oracle)
                            {
                                TryOpenSharedOracleColumnDdl(selection, command);
                            }
                            else
                            {
                                TryOpenSharedNonOracleAddColumnPreview(selection);
                            }

                            break;
                        }
                    case SharedSchemaExplorerMenuCommand.CommentColumn:
                    case SharedSchemaExplorerMenuCommand.DropColumn:
                    case SharedSchemaExplorerMenuCommand.RenameColumn:
                        {
                            if (_currentSourceType == DataSourceType.Oracle)
                            {
                                TryOpenSharedOracleColumnDdl(selection, command);
                            }
                            else
                            {
                                TryOpenSharedNonOracleColumnDdl(selection, command);
                            }

                            break;
                        }
                    default:
                        {
                            break;
                        }
                }
            }
            catch (Exception ex)
            {
                MessageBox.Show(ex.Message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        //Click-time identity and row re-resolution: a menu captured before a rebind or a reconnect cannot authorize a DDL form, including reconnect as the same user.
        private bool TryOpenSharedOracleTableDdl(SchemaExplorerSelectionInfo captured, SharedSchemaExplorerMenuCommand command)
        {
            if (_currentSourceType != DataSourceType.Oracle || _sharedSchemaMetadataSnapshot == null || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid) || !SharedSchemaDdlInteractionPolicy.CanOpenGenerator(CaptureLeftPanelContext().ActiveTarget, captured, command, true))
            {
                return false;
            }

            var current = ResolveSharedSchemaExplorerInput(_sharedSchemaExplorerGrid, captured.DisplayRowIndex);

            if (!OracleSharedTableDdlBridgePolicy.IsSameTableDataRow(captured, current))
            {
                return false;
            }

            //This is an offline, copy-only SQL generator. Never synthesize a current Oracle DDL identity from cached F7 data.
            if (string.IsNullOrWhiteSpace(current.OracleSelectedOwner))
            {
                return false;
            }

            EditTableMode mode;
            string icon;

            switch (command)
            {
                case SharedSchemaExplorerMenuCommand.CommentTable:
                    {
                        mode = EditTableMode.Comment;
                        icon = "Table Comment.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.DropTable:
                    {
                        mode = EditTableMode.Drop;
                        icon = "Table Drop.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.RenameTable:
                    {
                        mode = EditTableMode.Rename;
                        icon = "Table Rename.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.TruncateTable:
                    {
                        mode = EditTableMode.Truncate;
                        icon = "Table Truncate.ico";

                        break;
                    }
                default:
                    {
                        return false;
                    }
            }

            using (var form = new EditTableForm())
            {
                form.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, icon);
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.CenterParent;

                //Keep the raw metadata owner case, including quoted mixed-case Oracle identifiers.
                form.SchemaName = "\"" + current.OracleSelectedOwner.Replace("\"", "\"\"") + "\"";

                form.TableName = current.SchemaName;
                form.EditMode = mode;
                form.OfflineSqlPreviewOnly = false;
                form.RequireOracleF7ExecuteGate = true;
                form.OracleF7Receipt = DatabaseSqlExecutor.LastOracleCompletedLoadReceipt;
                form.OracleF7SelectedOwner = current.OracleSelectedOwner;
                form.OracleTargetIdentity = null;

                UIHelper.ApplyEditTableFormSize(form);
                form.ShowDialog(this);

                if (string.Equals(form.Result, "REFRESH", StringComparison.Ordinal) && !IsDisposed && !Disposing && CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid))
                {
                    RefreshSharedSchemaExplorerPreviewMetadata();
                }
            }

            return true;
        }

        //B3-B2-C2: the click-time raw column row must match the menu-time row exactly.
        //The form rechecks the live OracleReader and byte-exact rebuilt SQL before Execute.
        private bool TryOpenSharedOracleColumnDdl(SchemaExplorerSelectionInfo captured, SharedSchemaExplorerMenuCommand command)
        {
            if (_currentSourceType != DataSourceType.Oracle || _sharedSchemaMetadataSnapshot == null || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid) || !SharedSchemaDdlInteractionPolicy.CanOpenGenerator(CaptureLeftPanelContext().ActiveTarget, captured, command, true))
            {
                return false;
            }

            //F7-U1: Table Add Column has no pre-existing column identity. Re-resolve the
            //same qualified Table object; all other column actions retain raw Column checks.
            var fromTable = command == SharedSchemaExplorerMenuCommand.AddColumn && OracleSharedTableDdlBridgePolicy.IsTableObjectRow(captured);

            var current = ResolveSharedSchemaExplorerInput(_sharedSchemaExplorerGrid, captured.DisplayRowIndex);

            if (fromTable && !OracleSharedTableDdlBridgePolicy.IsSameTableDataRow(captured, current))
            {
                return false;
            }

            if (!fromTable && (!OracleSharedColumnDdlBridgePolicy.IsSameColumnDataRow(captured, current) || !OracleSharedColumnDdlBridgePolicy.IsQualifiedColumnDataRow(current)))
            {
                return false;
            }

            EditColumnMode mode;
            string icon;

            switch (command)
            {
                case SharedSchemaExplorerMenuCommand.AddColumn:
                    {
                        mode = EditColumnMode.Add;
                        icon = "Column Add.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.CommentColumn:
                    {
                        mode = EditColumnMode.Comment;
                        icon = "Column Comment.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.DropColumn:
                    {
                        mode = EditColumnMode.Drop;
                        icon = "Column Drop.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.RenameColumn:
                    {
                        mode = EditColumnMode.Rename;
                        icon = "Column Rename.ico";

                        break;
                    }
                default:
                    {
                        return false;
                    }
            }

            using (var form = new EditColumnForm())
            {
                form.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, icon);
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.CenterParent;
                form.SourceType = DataSourceType.Oracle;
                form.SchemaName = "\"" + current.OracleSelectedOwner.Replace("\"", "\"\"") + "\"";

                //Table entry supplies owner/table only. Never invent an existing Column.
                form.TableName = fromTable ? current.SchemaName : current.OracleMetadataTableName;

                form.ColumnName = fromTable ? string.Empty : current.OracleMetadataColumnName;
                form.EditMode = mode;
                form.OfflineSqlPreviewOnly = false;
                form.RequireOracleF7ExecuteGate = true;
                form.OracleF7Receipt = DatabaseSqlExecutor.LastOracleCompletedLoadReceipt;
                form.OracleF7SelectedOwner = current.OracleSelectedOwner;
                form.OracleTargetIdentity = null;

                UIHelper.ApplyEditColumnFormSize(form);
                form.ShowDialog(this);

                if (string.Equals(form.Result, "REFRESH", StringComparison.Ordinal) && !IsDisposed && !Disposing && CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid))
                {
                    RefreshSharedSchemaExplorerPreviewMetadata();
                }
            }

            return true;
        }

        //U3-B2: one click-time qualified Table form for Comment/Rename/Drop/Truncate, never a database authorization by itself.
        private bool TryOpenSharedNonOracleTableDdl(SchemaExplorerSelectionInfo captured, SharedSchemaExplorerMenuCommand command)
        {
            if (captured == null || captured.SourceType != _currentSourceType || _currentSourceType == DataSourceType.Oracle
                || _sharedSchemaMetadataSnapshot == null || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid)
                || !SharedSchemaExplorerObjectCommandPolicy.CanExecute(CaptureLeftPanelContext().ActiveTarget, captured, command))
            {
                return false;
            }

            EditTableMode mode;
            string icon;

            switch (command)
            {
                case SharedSchemaExplorerMenuCommand.CommentTable:
                    {
                        mode = EditTableMode.Comment;
                        icon = "Table Comment.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.RenameTable:
                    {
                        mode = EditTableMode.Rename;
                        icon = "Table Rename.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.DropTable:
                    {
                        mode = EditTableMode.Drop;
                        icon = "Table Drop.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.TruncateTable:
                    {
                        mode = EditTableMode.Truncate;
                        icon = "Table Truncate.ico";

                        break;
                    }
                default:
                    {
                        return false;
                    }
            }

            var current = ResolveSharedSchemaExplorerInput(_sharedSchemaExplorerGrid, captured.DisplayRowIndex);

            if (!NonOracleSharedAddColumnPreviewPolicy.IsSameSelection(captured, current)
                || !NonOracleSharedAddColumnPreviewPolicy.TryCreate(current, out var target)
                || !NonOracleSharedAddColumnPreviewPolicy.CanDispatchSqlServerDdl(current, false)
                || current.Kind != SchemaExplorerSelectionKind.SchemaObject || current.IsColumnInfoRow)
            {
                return false;
            }

            using (var form = new EditTableForm())
            {
                form.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, icon);
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.CenterParent;
                form.SchemaDatabase = target.SchemaDatabase;
                form.SchemaName = target.SchemaName;
                form.TableName = target.TableName;
                form.EditMode = mode;
                form.OfflineSqlPreviewOnly = false;
                form.RequireOracleF7ExecuteGate = false;
                form.RequireNonOracleF7TableDdlGate = true;
                form.NonOracleF7ExpectedDatabase = target.SourceType == DataSourceType.PostgreSql ? DatabaseSqlExecutor.DatabaseName : target.SchemaDatabase;
                form.NonOracleF7ExpectedSchema = target.SchemaName;
                form.NonOracleF7ExpectedTable = target.TableName;
                form.NonOracleF7ExpectedConnectionString = DatabaseSqlExecutor.DbConnectionString;

                UIHelper.ApplyEditTableFormSize(form);
                form.ShowDialog(this);

                //Comment does not change structural metadata; Rename and Drop do. PG/SQL Server wait for explicit Commit.
                if (mode != EditTableMode.Comment && mode != EditTableMode.Truncate && string.Equals(form.Result, "REFRESH", StringComparison.Ordinal)
                    && !IsDisposed && !Disposing && CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid))
                {
                    if (target.SourceType == DataSourceType.MySql)
                    {
                        RefreshSharedSchemaExplorerPreviewMetadata();
                    }
                    else if (target.SourceType == DataSourceType.PostgreSql || target.SourceType == DataSourceType.SqlServer)
                    {
                        MarkF7TransactionBoundAddColumn();
                    }
                }
            }

            return true;
        }

        //A version check for SQL Preview is not Execute authorization.
        //Pending: inspect only the already-open Reader; never reconnect or create a new session.
        //Clean: retain the existing safe-reconnect path. Actual SQL/target gates stay unchanged.
        internal static bool CanInspectMySqlRenameVersionForPreview(bool hasPendingTransaction, Guid currentOpenConnectionId, Func<bool> ensureConnectionOpenIfClean)
        {
            if (hasPendingTransaction)
            {
                return currentOpenConnectionId != Guid.Empty;
            }

            return ensureConnectionOpenIfClean != null && ensureConnectionOpenIfClean();
        }

        //F7-U3-C2B3A: re-resolve the selected raw Column before opening the non-Oracle form.
        //This first UI bridge is SQL Preview Only; no Existing Column DDL may execute yet.
        private bool TryOpenSharedNonOracleColumnDdl(SchemaExplorerSelectionInfo captured, SharedSchemaExplorerMenuCommand command)
        {
            if (captured == null || captured.SourceType != _currentSourceType || _currentSourceType == DataSourceType.Oracle
                || _sharedSchemaMetadataSnapshot == null || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid)
                || !SharedSchemaExplorerObjectCommandPolicy.CanExecute(CaptureLeftPanelContext().ActiveTarget, captured, command))
            {
                return false;
            }

            EditColumnMode mode;
            string icon;

            switch (command)
            {
                case SharedSchemaExplorerMenuCommand.CommentColumn:
                    {
                        mode = EditColumnMode.Comment;
                        icon = "Column Comment.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.RenameColumn:
                    {
                        mode = EditColumnMode.Rename;
                        icon = "Column Rename.ico";

                        break;
                    }
                case SharedSchemaExplorerMenuCommand.DropColumn:
                    {
                        mode = EditColumnMode.Drop;
                        icon = "Column Drop.ico";

                        break;
                    }
                default:
                    {
                        return false;
                    }
            }

            var current = ResolveSharedSchemaExplorerInput(_sharedSchemaExplorerGrid, captured.DisplayRowIndex);

            if (!NonOracleSharedColumnDdlBridgePolicy.IsSameColumnDataRow(captured, current)
                || !NonOracleSharedColumnDdlBridgePolicy.IsQualifiedColumnDataRow(current)
                || !NonOracleSharedAddColumnPreviewPolicy.TryCreate(current, out var target)
                || !NonOracleSharedAddColumnPreviewPolicy.CanDispatchSqlServerDdl(current, true))
            {
                return false;
            }

            var sqlServerObjectId = 0;

            if (target.SourceType == DataSourceType.SqlServer && (!int.TryParse(current.ObjectId, out sqlServerObjectId) || sqlServerObjectId <= 0))
            {
                return false;
            }

            //A query-only Editor execution may disconnect the shared Reader.
            //An explicit F7 Rename request may restore the connection when no transaction is pending.
            //Preview-time capability is never Execute authorization.
            //Legacy MySQL CHANGE COLUMN and COMMENT remain SQL Preview Only.
            var modernMySqlRenamePreview = false;

            if (target.SourceType == DataSourceType.MySql && mode == EditColumnMode.Rename
                && MyGlobal.MySqlReader != null
                && DatabaseSqlExecutor.CurrentDataSource == DataSourceType.MySql)
            {
                var expectedConnectionString = DatabaseSqlExecutor.DbConnectionString;
                var reader = MyGlobal.MySqlReader;
                var hasPendingTransaction = AppConfigHelper.IsNotCommitYet;

                if (!string.IsNullOrWhiteSpace(expectedConnectionString)
                    && CanInspectMySqlRenameVersionForPreview
                       (
                           hasPendingTransaction,
                           reader.CurrentOpenConnectionId,
                           () => reader.TryEnsureConnectionOpen(expectedConnectionString, out _)
                       )
                    && string.Equals(expectedConnectionString, DatabaseSqlExecutor.DbConnectionString, StringComparison.Ordinal)
                    && DatabaseSqlExecutor.CurrentDataSource == DataSourceType.MySql)
                {
                    var previewConnectionId = reader.CurrentOpenConnectionId;
                    string serverVersion;
                    string versionError;

                    if (previewConnectionId != Guid.Empty && reader.TryReadServerVersionOnVerifiedConnection(previewConnectionId, out serverVersion, out versionError))
                    {
                        modernMySqlRenamePreview = EditColumnForm.CanEnableVerifiedMySqlModernRename
                        (
                            target.SourceType, mode, serverVersion
                        );
                    }
                }
            }

            //B3-B2B: a verified definition receipt is an opt-in preview prerequisite, NOT Execute authorization.
            //Never reconnect to obtain one while a transaction is pending. Modern Rename keeps its original path.
            MySqlVerifiedColumnDefinitionSnapshot completeDefinitionPreview = null;
            var completeDefinitionBlockReason = string.Empty;

            var requiresMySqlDefinition = target.SourceType == DataSourceType.MySql && (mode == EditColumnMode.Comment || (mode == EditColumnMode.Rename && !modernMySqlRenamePreview));

            if (requiresMySqlDefinition)
            {
                completeDefinitionBlockReason = "F7U3C4B3_DEFINITION_UNVERIFIED";

                if (AppConfigHelper.IsNotCommitYet)
                {
                    completeDefinitionBlockReason = "F7U2C2_TRANSACTION_UNSAFE";
                }
                else if (MyGlobal.MySqlReader == null || DatabaseSqlExecutor.CurrentDataSource != DataSourceType.MySql)
                {
                    completeDefinitionBlockReason = "F7U3C4B3_CONNECTION_UNVERIFIED";
                }
                else
                {
                    var expectedConnectionString = DatabaseSqlExecutor.DbConnectionString;
                    var reader = MyGlobal.MySqlReader;
                    string openError;

                    if (string.IsNullOrWhiteSpace(expectedConnectionString) || !reader.TryEnsureConnectionOpen(expectedConnectionString, out openError))
                    {
                        completeDefinitionBlockReason = "F7U3C4B3_CONNECTION_UNVERIFIED";
                    }
                    else if (!string.Equals(expectedConnectionString, DatabaseSqlExecutor.DbConnectionString, StringComparison.Ordinal)
                             || DatabaseSqlExecutor.CurrentDataSource != DataSourceType.MySql)
                    {
                        completeDefinitionBlockReason = "F7U3C4B3_CONNECTION_CHANGED";
                    }
                    else
                    {
                        var connectionId = reader.CurrentOpenConnectionId;
                        MySqlVerifiedColumnDefinitionSnapshot candidate;
                        string readFailure;

                        if (connectionId == Guid.Empty)
                        {
                            completeDefinitionBlockReason = "F7U3C4B3_CONNECTION_UNVERIFIED";
                        }
                        else if (!reader.TryReadVerifiedColumnDefinitionOnConnection(connectionId, target.SchemaDatabase, target.TableName, current.NonOracleRawColumnName, out candidate, out readFailure))
                        {
                            //Do not put raw READ_FAILED exception content in UI or SQL History.
                            completeDefinitionBlockReason = readFailure;
                        }
                        else if (EditColumnForm.CanEnableVerifiedMySqlCompleteDefinition(target.SourceType, mode, candidate, modernMySqlRenamePreview))
                        {
                            completeDefinitionPreview = candidate;
                            completeDefinitionBlockReason = string.Empty;
                        }
                        else
                        {
                            completeDefinitionBlockReason = "F7U3C4B3_DEFINITION_NOT_QUALIFIED";
                        }
                    }
                }
            }

            using (var form = new EditColumnForm())
            {
                form.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, icon);
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.CenterParent;
                form.SourceType = target.SourceType;
                form.SchemaDatabase = target.SchemaDatabase;
                form.SchemaName = target.SchemaName;
                form.TableName = target.TableName;
                form.ColumnName = current.NonOracleRawColumnName;
                form.EditMode = mode;

                //Existing Column Execute is enabled only for qualified operations with last-mile validation.
                //MySQL legacy CHANGE COLUMN and COMMENT remain Preview Only until full definitions are verified.
                form.NonOracleF7MySqlModernRenamePreview = modernMySqlRenamePreview;
                form.NonOracleF7MySqlCompleteDefinitionPreview = completeDefinitionPreview;
                form.NonOracleF7MySqlPreviewBlockReasonCode = completeDefinitionBlockReason;

                form.OfflineSqlPreviewOnly = !EditColumnForm.CanEnableNonOracleExistingColumnDdl(target.SourceType, mode) && !modernMySqlRenamePreview && completeDefinitionPreview == null;
                form.RequireOracleF7ExecuteGate = false;
                form.RequireNonOracleF7ExecuteGate = false;
                form.RequireNonOracleF7ExistingColumnGate = true;
                form.NonOracleF7ExpectedColumn = current.NonOracleRawColumnName;
                form.NonOracleF7ExpectedSqlServerObjectId = sqlServerObjectId;
                form.NonOracleF7ExpectedDatabase = target.SourceType == DataSourceType.PostgreSql ? DatabaseSqlExecutor.DatabaseName : target.SchemaDatabase;
                form.NonOracleF7ExpectedSchema = target.SchemaName;
                form.NonOracleF7ExpectedTable = target.TableName;
                form.NonOracleF7ExpectedConnectionString = DatabaseSqlExecutor.DbConnectionString;

                UIHelper.ApplyEditColumnFormSize(form);
                form.ShowDialog(this);

                //Rename/Drop affect the Schema tree. Column Comment does not require a full metadata reload.
                if ((mode == EditColumnMode.Rename || mode == EditColumnMode.Drop)
                    && string.Equals(form.Result, "REFRESH", StringComparison.Ordinal)
                    && !IsDisposed && !Disposing && CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid))
                {
                    if (target.SourceType == DataSourceType.MySql)
                    {
                        RefreshSharedSchemaExplorerPreviewMetadata();
                    }
                    else if (target.SourceType == DataSourceType.PostgreSql || target.SourceType == DataSourceType.SqlServer)
                    {
                        MarkF7TransactionBoundAddColumn();
                    }
                }
            }

            return true;
        }

        //Refresh F7 only after the Add Column transaction is resolved.
        private bool _pendingF7AddColumnMetadataRefresh;

        //F7-U2-C98: open a qualified Add Column form with an opt-in last-mile Execute Gate.
        //Legacy F7 and Oracle paths are not changed.
        private bool TryOpenSharedNonOracleAddColumnPreview(SchemaExplorerSelectionInfo captured)
        {
            if (captured == null || _currentSourceType == DataSourceType.Oracle
                || captured.SourceType != _currentSourceType
                || _sharedSchemaMetadataSnapshot == null
                || !CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid)
                || !SharedSchemaExplorerObjectCommandPolicy.CanExecute(CaptureLeftPanelContext().ActiveTarget, captured, SharedSchemaExplorerMenuCommand.AddColumn))
            {
                return false;
            }

            var current = ResolveSharedSchemaExplorerInput(_sharedSchemaExplorerGrid, captured.DisplayRowIndex);

            if (!NonOracleSharedAddColumnPreviewPolicy.IsSameSelection(captured, current)
                || !NonOracleSharedAddColumnPreviewPolicy.TryCreate(current, out var target)
                || !NonOracleSharedAddColumnPreviewPolicy.CanDispatchSqlServerDdl(current, false)
                || !target.OfflineSqlPreviewOnly)
            {
                return false;
            }

            using (var form = new EditColumnForm())
            {
                form.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "Column Add.ico");
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.CenterParent;
                form.SourceType = target.SourceType;
                form.SchemaDatabase = target.SchemaDatabase;
                form.SchemaName = target.SchemaName;
                form.TableName = target.TableName;
                form.ColumnName = string.Empty;
                form.EditMode = EditColumnMode.Add;
                form.OfflineSqlPreviewOnly = false;
                form.RequireOracleF7ExecuteGate = false;
                form.OracleTargetIdentity = null;
                form.RequireNonOracleF7ExecuteGate = true;
                form.NonOracleF7ExpectedDatabase = target.SourceType == DataSourceType.PostgreSql ? DatabaseSqlExecutor.DatabaseName : target.SchemaDatabase;
                form.NonOracleF7ExpectedSchema = target.SchemaName;
                form.NonOracleF7ExpectedTable = target.TableName;
                form.NonOracleF7ExpectedConnectionString = DatabaseSqlExecutor.DbConnectionString;

                UIHelper.ApplyEditColumnFormSize(form);
                form.ShowDialog(this);

                if (string.Equals(form.Result, "REFRESH", StringComparison.Ordinal) && !IsDisposed && !Disposing && CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid))
                {
                    if (target.SourceType == DataSourceType.MySql)
                    {
                        //MySQL ALTER TABLE implicitly commits.
                        RefreshSharedSchemaExplorerPreviewMetadata();
                    }
                    else if (target.SourceType == DataSourceType.PostgreSql || target.SourceType == DataSourceType.SqlServer)
                    {
                        //Wait for an explicit successful Commit or Rollback.
                        MarkF7TransactionBoundAddColumn();
                    }
                }
            }

            return true;
        }

        private static void ShowSharedSchemaDdl(SchemaExplorerSelectionInfo selection)
        {
            var isMySqlIndex = selection.SourceType == DataSourceType.MySql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Indexes);

            if (selection.SourceType != DataSourceType.SqlServer && !isMySqlIndex)
            {
                UIHelper.ShowDDL(selection.SchemaType, selection.SchemaName, selection.SchemaNode, selection.SchemaDbo, selection.PackageSpecBody);
                return;
            }

            //Unlike the generic ShowDDL overload, the original SQL Server F7 passes ObjectId.
            using (var form = new SqlStatementViewerForm())
            {
                form.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "Show SQL Statement 16x16.ico");
                form.Title = LocalizationHelper.GetLanguageString("DDL Statement Viewer", "Global", "Global", "msg", "DDLViewer", "Text");
                form.SchemaType = selection.SchemaType;
                form.SchemaName = selection.SchemaName;

                form.CellText = isMySqlIndex
                                ? DatabaseSqlExecutor.GetCreateScript_MySqlIndex(selection.SchemaNode, selection.MySqlRawIndexTableName, selection.MySqlRawIndexName)
                                : DatabaseSqlExecutor.GetCreateScript_SqlServer(selection.SchemaType, selection.SchemaNode, selection.SchemaDbo, selection.SchemaName, selection.ObjectId);

                var size = UIHelper.GetFormWidthHeightSettings(MyGlobal.DomainUser, "SQLStatementViewerFormWidth", "SQLStatementViewerFormHeight", form.ClientSize.Width, form.ClientSize.Height);

                form.ClientSize = new System.Drawing.Size(size.Width - 16, size.Height - 38);
                form.ShowDialog();
            }
        }

        //LR-S2b2c: both F7 and the Editor open a new targeted MDI child through this entry.
        internal bool TryOpenSchemaBrowserTab(SchemaExplorerSelectionInfo selection)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (selection == null || IsDisposed || Disposing || InvokeRequired
                || _isClosingApplication || _isClosingTabPages || _isFileWatchCheckInProgress)
            {
                return false;
            }

            var state = CaptureSharedLeftPanelHostState();
            var context = CaptureLeftPanelContext();
            var scope = GetSharedSchemaDatabaseScope();

            if (context == null || !context.IsConnected || !context.SchemaReady || state == null || !state.HasActiveTab
                || selection.SourceType != _currentSourceType || DatabaseSqlExecutor.CurrentDataSource != _currentSourceType
                || !SharedSchemaMetadataSnapshotPolicy.CanBindForScope(state, _sharedSchemaMetadataSnapshot, _currentSourceType, scope)
                || !SharedSchemaExplorerObjectCommandPolicy.CanExecute(context.ActiveTarget, selection, SharedSchemaExplorerMenuCommand.OpenSchemaBrowser))
            {
                ShowSchemaBrowserOpeningUnavailable();

                return false;
            }

            //The existing Oracle Browser queries use the connected owner; a selected object from another owner must not silently become a same-named local object.
            if (selection.SourceType == DataSourceType.Oracle
                && (!selection.HasQualifiedOracleSelectedOwner
                    || string.IsNullOrWhiteSpace(selection.OracleSelectedOwner)
                    || !string.Equals(selection.OracleSelectedOwner, _sharedSchemaMetadataSnapshot.OracleVerifiedSessionUser, StringComparison.Ordinal)
                    || !string.Equals(selection.SchemaNode, selection.OracleSelectedOwner, StringComparison.Ordinal)
                    || !string.Equals(selection.OracleSelectedOwner, DatabaseSqlExecutor.DbUserUppercase, StringComparison.Ordinal)))
            {
                ShowSchemaBrowserOpeningUnavailable();

                return false;
            }

            //Do not open a target in another Database using legacy Browser statements that may execute against the active Database. PostgreSQL SchemaNode is a schema, not a database.
            if ((selection.SourceType == DataSourceType.SqlServer || selection.SourceType == DataSourceType.MySql)
                && (string.IsNullOrWhiteSpace(DatabaseSqlExecutor.DatabaseName)
                    || !string.Equals(selection.SchemaNode, DatabaseSqlExecutor.DatabaseName, StringComparison.Ordinal)))
            {
                ShowSchemaBrowserOpeningUnavailable();

                return false;
            }

            if (selection.SourceType == DataSourceType.SqlServer
                && (string.IsNullOrWhiteSpace(selection.ObjectId) || DatabaseSqlExecutor.DbServerVersion == "2000"))
            {
                ShowSchemaBrowserOpeningUnavailable();

                return false;
            }

            //A new Browser owns a new portable selection. Never use a MainForm grid index in its private grid.
            var initialSelection = new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.ExternalObject,
                SourceType = selection.SourceType,
                DisplayRowIndex = -1,
                GroupLevel = -1,
                IsGroupRow = false,
                IsColumnInfoRow = false,
                SchemaNode = selection.SchemaNode,
                SchemaType = selection.SchemaType,
                SchemaName = selection.SchemaName,
                SchemaDbo = selection.SchemaDbo,
                ObjectId = selection.ObjectId,
                CreateDate = selection.CreateDate,
                ModifyDate = selection.ModifyDate,
                PackageSpecBody = selection.PackageSpecBody,
                OracleSelectedOwner = selection.OracleSelectedOwner,
                HasQualifiedOracleSelectedOwner = selection.HasQualifiedOracleSelectedOwner
            };

            var hasExistingBrowser = tabControl1.TabPages.Cast<TabPage>().Any(page => page.Control is SchemaBrowserForm browser && !browser.IsDisposed && !browser.Disposing);
            var pageCreated = CreateNewTabCore(MyGlobal.SchemaBrowserTabName, MyGlobal.SchemaBrowserTabName, string.Empty, string.Empty, string.Empty, initialSelection);

            if (pageCreated == null || !(pageCreated.Control is SchemaBrowserForm))
            {
                return false;
            }

            AppConfigHelper.HasMultiOpenSchemaBrowser = hasExistingBrowser;
            mnuSchemaBrowser.Checked = true;

            //SelectionChanged may fire before a newly created Browser finishes initialization.
            TryFocusActiveBrowserObjectInSharedSchemaExplorer();

            return true;
        }

        internal void ShowSchemaBrowserOpeningUnavailable()
        {
            var message = LocalizationHelper.GetLanguageString("The selected database object could not be verified. Refresh Schema Explorer and try again.", "form", "MainForm", "msg", "BrowserOpeningTargetUnavailable", "Text");

            MessageBox.Show(this, message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
        }

        //An Editor menu must remain tied to the published metadata and the originating QueryForm.
        //No grid selection, new metadata query or reconnect is performed here.
        internal SharedSchemaMetadataSnapshot CaptureEditorSchemaBrowserOpeningSnapshot(QueryForm source)
        {
            if (source == null || source.IsDisposed || source.Disposing || IsDisposed || Disposing || InvokeRequired
                || _isClosingApplication || _isClosingTabPages || _isFileWatchCheckInProgress
                || !ReferenceEquals(tabControl1.SelectedTab?.Control, source))
            {
                return null;
            }

            var state = CaptureSharedLeftPanelHostState();
            var context = CaptureLeftPanelContext();
            var snapshot = _sharedSchemaMetadataSnapshot;

            if (context == null || !context.IsConnected || !context.SchemaReady || context.ActiveTarget != LeftPanelTargetKind.QueryForm
                || DatabaseSqlExecutor.CurrentDataSource != _currentSourceType
                || !SharedSchemaMetadataSnapshotPolicy.CanBindForScope(state, snapshot, _currentSourceType, GetSharedSchemaDatabaseScope()))
            {
                return null;
            }

            return snapshot;
        }

        internal bool TryResolveEditorSchemaBrowserOpeningSelection(QueryForm source, SharedSchemaMetadataSnapshot capturedSnapshot,
                                                                    DataSourceType sourceType, string schemaNode, string schemaType, string schemaName, string schemaDbo, string objectId,
                                                                    out SchemaExplorerSelectionInfo selection)
        {
            selection = null;

            if (capturedSnapshot == null || !ReferenceEquals(capturedSnapshot, CaptureEditorSchemaBrowserOpeningSnapshot(source))
                || sourceType != capturedSnapshot.SourceType || !SchemaObjectTypeHelper.IsAny(schemaType, SchemaObjectNames.Tables, SchemaObjectNames.Views)
                || string.IsNullOrWhiteSpace(schemaName) || string.IsNullOrWhiteSpace(schemaNode))
            {
                return false;
            }

            if (sourceType == DataSourceType.Oracle
                && (!string.Equals(schemaNode, capturedSnapshot.OracleVerifiedSessionUser, StringComparison.Ordinal)
                    || !string.Equals(schemaNode, DatabaseSqlExecutor.DbUserUppercase, StringComparison.Ordinal)))
            {
                return false;
            }

            if ((sourceType == DataSourceType.SqlServer || sourceType == DataSourceType.MySql)
                && !string.Equals(schemaNode, DatabaseSqlExecutor.DatabaseName, StringComparison.Ordinal))
            {
                return false;
            }

            if (sourceType == DataSourceType.SqlServer && (string.IsNullOrWhiteSpace(schemaDbo) || string.IsNullOrWhiteSpace(objectId)))
            {
                return false;
            }

            var table = capturedSnapshot.Table;
            var objectColumn = Array.IndexOf(capturedSnapshot.GroupColumns, "SchemaName") >= 0 ? "SchemaName" : "Schema_Browser";

            if (table == null || !table.Columns.Contains(objectColumn) || !table.Columns.Contains("SchemaType"))
            {
                return false;
            }

            //The legacy Oracle editor resolves unquoted names in uppercase. Do not infer an OWNER from that token, and reject a case-variant metadata name rather than guessing.
            var requestedName = sourceType == DataSourceType.Oracle ? schemaName.ToUpperInvariant() : schemaName;

            if (sourceType == DataSourceType.SqlServer)
            {
                requestedName = schemaDbo + "." + schemaName;
            }

            SchemaExplorerSelectionInfo match = null;

            foreach (DataRow row in table.Rows)
            {
                if (row.RowState == DataRowState.Deleted || !string.Equals(NormalizeEditorOpeningMetadataText(ReadEditorOpeningMetadata(row, "SchemaType")), schemaType, StringComparison.Ordinal))
                {
                    continue;
                }

                var metadataName = NormalizeEditorOpeningMetadataText(ReadEditorOpeningMetadata(row, objectColumn));
                var metadataNode = ReadEditorOpeningMetadata(row, sourceType == DataSourceType.Oracle ? "OracleMetadataOwner" : "SchemaNode");

                if (sourceType == DataSourceType.Oracle)
                {
                    if (!string.Equals(metadataName, requestedName, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (!string.Equals(metadataName, requestedName, StringComparison.Ordinal) || !string.Equals(metadataNode, schemaNode, StringComparison.Ordinal))
                    {
                        return false;
                    }
                }
                else if (!string.Equals(metadataName, requestedName, StringComparison.Ordinal) || !string.Equals(metadataNode, schemaNode, StringComparison.Ordinal))
                {
                    continue;
                }

                var metadataDbo = ReadEditorOpeningMetadata(row, "SchemaDbo");
                var metadataId = ReadEditorOpeningMetadata(row, "ObjectID");

                //A SQL Server match requires the same full object identity from both sources.
                //Never substitute a same-named object or the first row from another schema.
                if (sourceType == DataSourceType.SqlServer
                    && (!string.Equals(metadataDbo, schemaDbo, StringComparison.Ordinal)
                        || !string.Equals(metadataId, objectId, StringComparison.Ordinal)))
                {
                    return false;
                }

                //Several rows may describe the columns of one object. All matching rows must agree on its identity; the portable selection does not contain a grid row index.
                var createDate = ReadEditorOpeningMetadata(row, "CreateDate");
                var modifyDate = ReadEditorOpeningMetadata(row, "ModifyDate");

                if (match != null)
                {
                    if (!string.Equals(match.SchemaDbo, metadataDbo, StringComparison.Ordinal)
                        || !string.Equals(match.ObjectId, metadataId, StringComparison.Ordinal)
                        || !string.Equals(match.CreateDate, createDate, StringComparison.Ordinal)
                        || !string.Equals(match.ModifyDate, modifyDate, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    continue;
                }

                match = new SchemaExplorerSelectionInfo
                {
                    Kind = SchemaExplorerSelectionKind.ExternalObject,
                    SourceType = sourceType,
                    SchemaType = schemaType,
                    SchemaNode = metadataNode,
                    SchemaName = metadataName,
                    SchemaDbo = metadataDbo,
                    ObjectId = metadataId,
                    CreateDate = createDate,
                    ModifyDate = modifyDate,
                    OracleSelectedOwner = sourceType == DataSourceType.Oracle ? metadataNode : string.Empty,
                    HasQualifiedOracleSelectedOwner = sourceType == DataSourceType.Oracle
                };
            }

            if (match == null || !ReferenceEquals(capturedSnapshot, CaptureEditorSchemaBrowserOpeningSnapshot(source)))
            {
                return false;
            }

            selection = match;
            return true;
        }

        private static string ReadEditorOpeningMetadata(DataRow row, string column)
        {
            return row.Table.Columns.Contains(column) ? Convert.ToString(row[column]) : string.Empty;
        }

        private static string NormalizeEditorOpeningMetadataText(string text)
        {
            var separatorIndex = text.IndexOf(MyGlobal.Separator, StringComparison.Ordinal);

            return separatorIndex >= 0 ? text.Substring(0, separatorIndex) : text;
        }

        private static void OpenSharedGenerateSql(SchemaExplorerSelectionInfo selection, string activeTabIdentity)
        {
            if (!SharedSchemaExplorerObjectCommandPolicy.TryGetGenerateSqlIdentity(selection, out var scope, out var schema, out var rawName))
            {
                return;
            }

            using (var form = new GenerateSqlForm())
            {
                form.SchemaType = selection.SchemaType;
                form.SchemaNode = scope;
                form.SchemaDbo = schema;
                form.SchemaName = rawName;
                form.ObjectId = selection.ObjectId;
                form.AccessibleDescriptionString = activeTabIdentity ?? string.Empty;

                var size = UIHelper.GetFormWidthHeightSettings(MyGlobal.DomainUser, "GenerateSqlFormWidth", "GenerateSqlFormHeight", form.ClientSize.Width, form.ClientSize.Height);

                form.ClientSize = new System.Drawing.Size(size.Width - 16, size.Height - 38);
                form.ShowDialog();
            }
        }
    }
}
