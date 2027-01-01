using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Golden-first source-wiring contracts. Four-provider GUI tests verify native events and actual queries.
    [TestClass]
    [TestCategory("BTR")]
    public sealed class BrowserTransactionRefreshGoldenTests
    {
        private const string Forms = "JasonQuery/UI/Forms/";
        private const string Main = Forms + "MainForm.cs";
        private const string Query = Forms + "QueryForm.cs";
        private const string Browser = Forms + "SchemaBrowserForm.cs";
        private const string Lazy = Forms + "SchemaBrowserForm.LazyLoading.cs";
        private const string Navigation = Forms + "SchemaBrowserForm.Navigation.cs";
        private const string Display = Forms + "SchemaBrowserForm.DisplaySchemaInfo.cs";
        private const string TableQuery = Forms + "SchemaBrowserForm.TableDataQuery.cs";
        private const string TableEdit = Forms + "SchemaBrowserForm.TableEdit.cs";
        private const string Binary = Forms + "SchemaBrowserForm.TableEdit.Binary.cs";
        private const string Buttons = Forms + "SchemaBrowserForm.TableEdit.ButtonStatus.cs";
        private const string Dirty = Forms + "MainForm.SchemaDirtyLifecycle.cs";
        private const string Stale = "_browserDataRefreshRequiredAfterTransaction";

        private static string ReadSource(string path)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, path.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate repository source: " + path);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            //Standalone comments are not implementation evidence. Ignore formatting and line-ending differences.
            return Regex.Replace(Regex.Replace(source, @"(?m)^\s*//[^\r\n]*", string.Empty), @"\s+", string.Empty);
        }

        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var signature = string.Join(@"\s+", declaration.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var start = Regex.Match(source, @"(?m)^(?<indent>[ \t]*)" + signature + @"\s*\(");

            Assert.IsTrue(start.Success, "Missing method: " + declaration);

            var tail = source.Substring(start.Index + start.Length);
            var end = Regex.Match(tail, @"(?m)^" + Regex.Escape(start.Groups["indent"].Value) + @"\}[ \t]*$");

            Assert.IsTrue(end.Success, "Missing end: " + declaration);
            return Compact(source.Substring(start.Index, start.Length + end.Index + end.Length));
        }

        private static void Require(string source, string token)
        {
            Assert.IsTrue(Compact(source).Contains(Compact(token)), "Missing: " + token);
        }

        private static void Reject(string source, string token)
        {
            Assert.IsFalse(Compact(source).Contains(Compact(token)), "Unexpected: " + token);
        }

        private static void RequireInOrder(string source, params string[] tokens)
        {
            var compact = Compact(source);
            var offset = 0;

            foreach (var token in tokens)
            {
                var part = Compact(token);
                var index = compact.IndexOf(part, offset, StringComparison.Ordinal);

                Assert.IsTrue(index >= 0, "Missing or out of order: " + token);

                offset = index + part.Length;
            }
        }

        private static string Completion()
        {
            return Member(Lazy, "private void HandleBrowserTransactionCompleted");
        }

        private static string Reload()
        {
            return Member(Lazy, "private void ReloadBrowserDataWithDeferredWarning");
        }

        private static string AutoReloadGate()
        {
            return Member(Lazy, "private bool CanAutomaticallyReloadBrowserData");
        }

        private static string Between(string source, string begin, string end)
        {
            var start = source.IndexOf(begin, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start: " + begin);

            var finish = source.IndexOf(end, start + begin.Length, StringComparison.Ordinal);

            Assert.IsTrue(finish > start, "Missing end: " + end);
            return source.Substring(start, finish - start);
        }

        private static void RequireConditionalRejection(string source, string condition, string rejection)
        {
            //The actual guard must return before proceeding; a field mention alone is not sufficient.
            var pattern = @"if\([^{};]*" + Regex.Escape(condition) + @"[^{};]*\)\{[^{}]*" + Regex.Escape(Compact(rejection)) + @"[^{}]*\}";

            Assert.IsTrue(Regex.IsMatch(Compact(source), pattern), "Missing rejection for " + condition);
        }

        [TestMethod]
        public void BTR01_ExistingConfirmedCompletionAndSingleBroadcastRemain()
        {
            var query = Member(Query, "private void ApplyTransactionActionResult");

            RequireInOrder(query, "if(result.ShouldClearPendingState)", "if(TransactionRecoveryState.Current.IsRequired)", "return;", "TransferValueToMainForm(\"ExecuteCommitRollback`\"+completedAction);");

            var sqlReceipt = Member(Query, "private void tmrMother2Child_Tick");

            RequireInOrder(sqlReceipt, "if(completion.CanNotifyTransactionClosed)", "GetF7ConfirmedEditorTransactionAction()", "DisconnectDatabase();", "TransferValueToMainForm(\"ExecuteCommitRollback`\"+completedAction);");

            var browserResult = Member(TableEdit, "private void PublishBrowserTransactionResult");

            RequireInOrder(browserResult, "if(!result.ShouldClearPendingState)", "return;", "MarkTransactionAsCompleted();", "TransferValueToMainForm(\"ExecuteCommitRollback`\"+action);");

            Reject(browserResult, "HandleBrowserTransactionCompleted(");

            var host = Between(ReadSource(Main), "else if (newValue.StartsWith(\"ExecuteCommitRollback`", "else if (newValue.StartsWith(\"UpdateCommitRollbackButton`");

            RequireInOrder(host, "TransactionRecoveryState.Current.IsRequired", "return;", "SetPendingTransactionStatus(false);", "BroadcastCommitRollbackButtonState(false);", "RefreshF7MetadataAfterTransactionClosed(");

            Assert.AreEqual(1, Regex.Matches(Compact(host), @"BroadcastCommitRollbackButtonState\(false\);").Count);

            Require(Member(Main, "private bool ShouldBroadcastCommitRollbackButtonState"), "tab?.Control is QueryForm || tab?.Control is SchemaBrowserForm");
            Require(Member(Browser, "private void tmrMother2Child_Tick"), "HandleBrowserTransactionCompleted();");
        }

        [TestMethod]
        public void BTR02_ExistingPendingRecoveryDirtyGridAndDatabaseSwitchContractsRemain()
        {
            var complete = Completion();

            RequireInOrder(complete, "TransactionRecoveryState.Current.IsRequired", "return;", "SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);", "if(!AppConfigHelper.IsNotCommitYet)", "_tableApplyLocked=false;");
            RequireInOrder(complete, "if(AppConfigHelper.IsNotCommitYet)", "MarkBrowserDataPossiblyStale();", "return;", "if(HasTableLocalEditsToPreserve())", "MarkBrowserDataPossiblyStale();", "return;", "ClearTableEditTrackingState();");

            Reject(complete, "AppConfigHelper.IsNotCommitYet=false");

            var local = Member(Lazy, "private bool HasTableLocalEditsToPreserve");

            Require(local, "_isInEditMode || c1GridData.EditActive");
            Require(local, "!_tableAppliedEditsAwaitingCompletion");
            Require(local, "HasPendingTableEditChanges()");

            var switching = Member(Main, "internal bool CanProcessDatabaseSwitchRequest");

            Require(switching, "HasPendingBrowserTransactionCompletionNotification()");
            Require(switching, "browser.CanProcessDatabaseSwitch");
        }

        [TestMethod]
        public void BTR03_ExistingF7DirtyPolicyAndWriteabilityRoutesRemain()
        {
            var dirty = Member(Dirty, "private void RefreshF7MetadataAfterTransactionClosed");

            Require(dirty, "SchemaDirtyPolicy.ShouldSkipMetadataReloadForConfirmedRollback(");
            Require(dirty, "RefreshSharedSchemaExplorerPreviewMetadata();");

            var authorize = Member(TableQuery, "private bool TryAuthorizeBrowserDataEdit");

            RequireInOrder(authorize, "TransactionRecoveryState.Current.IsRequired", "return false;", "if(!IsSqlServer)", "return true;", "IsSqlServerBrowserLoadedEditTarget(", "TryVerifyBrowserDatabaseWritable(");

            Require(Member(TableEdit, "private void EditCell"), "TryAuthorizeBrowserDataEdit()");
            Require(Member(Browser, "private void c1GridData_BeforeColEdit"), "TryAuthorizeBrowserDataEdit()");
            Require(Member(TableEdit, "private bool CheckEditCellWithEditForm"), "TryAuthorizeBrowserDataEdit()");

            var apply = Member(TableEdit, "private void ApplyEdit");

            Require(apply, "if(isSqlServer && (_tableApplyRequiresReload || !IsCapturedSqlServerReceiptCurrent()))");

            var binary = Member(Binary, "private CellEditorBinaryUpdateResult ExecuteCellEditorBinaryUpdate");

            RequireInOrder(binary, "TransactionRecoveryState.Current.IsRequired", "IsSqlServerBrowserLoadedEditTarget(", "TryVerifyBrowserDatabaseWritable(", "ExecuteBinaryFileUpdate(");
        }

        [TestMethod]
        public void BTR04_ConfirmedBroadcastInvalidatesLoadedBaselinesBeforeMailboxPublication()
        {
            var publish = Member(Main, "private void BroadcastCommitRollbackButtonState");

            //Immediate invalidation only, through the existing confirmed-completion broadcast.
            RequireInOrder(publish, "if(!enabled)", "page.Control is SchemaBrowserForm browser", "browser.MarkBrowserDataRefreshRequiredAfterTransaction();", "MyGlobal.InfoFromMDIForm=");

            Reject(publish, "ReloadBrowserDataWithDeferredWarning(");
            Reject(publish, "DisplaySchemaInfo(");

            var mark = Member(Lazy, "internal void MarkBrowserDataRefreshRequiredAfterTransaction");

            Require(mark, "_currentSchemaBrowserSelection");
            Require(mark, "c1GridData.DataSource");
            Require(mark, "c1Grid100RowsTop.DataSource");
            Require(mark, Stale + "=true;");
            Require(mark, "_browserDataNeedsReload=true;");
            Require(mark, "InvalidateSqlServerBrowserLoadedTarget();");

            Reject(mark, "ClearTableEditTrackingState(");
            Reject(mark, "_tableApplyRequiresReload=true");
            Reject(mark, "ReloadBrowserDataWithDeferredWarning(");
            Reject(mark, "LoadSchemaBrowserLazyTab(");
            Reject(mark, "RefreshTableData(");
        }

        [TestMethod]
        public void BTR05_ImmediateReloadUsesExactActiveMdiBrowserOwnership()
        {
            var active = Member(Main, "internal bool IsActiveSchemaBrowser");

            Require(active, "ReferenceEquals(tabControl1.SelectedTab?.Control, browser)");
            Require(active, "!_isClosingApplication");
            Require(active, "!_isClosingTabPages");
            Require(active, "!browser.IsDisposed");
            Require(active, "!browser.Disposing");

            Reject(active, "ActiveMdiChild");
            Reject(active, "browser.Visible");
            Reject(active, "MyGlobal.FormSchemaBrowserKey");

            var complete = Completion();

            //If activation/manual refresh already qualified the baseline, the delayed notification must not reload again.
            RequireInOrder(complete, "SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);", "if(!" + Stale + ")", "return;", "if(HasTableLocalEditsToPreserve())");
            RequireInOrder(complete, "var reloadImmediately=CanAutomaticallyReloadBrowserData(_currentSchemaBrowserSelection);", "if(reloadImmediately)", "return;", "MarkBrowserDataPossiblyStale();", "ClearTableEditTrackingState();");

            Reject(complete, "ReloadBrowserDataWithDeferredWarning(");
        }

        [TestMethod]
        public void BTR06_ActivationQueuesOnlySelectedBrowserAndRechecksDeferredOwnership()
        {
            var selected = Member(Main, "private void tabControl1_SelectionChanged");

            RequireInOrder(selected, "tabControl1.SelectedTab?.Control is SchemaBrowserForm browser", "browser.QueueTransactionDataReload();");

            Reject(selected, "foreach");
            Reject(selected, "ReloadBrowserDataWithDeferredWarning(");

            var queue = Member(Lazy, "internal void QueueTransactionDataReload");

            Require(queue, "IsHandleCreated");

            RequireInOrder(queue, Stale, "_browserTransactionReloadQueued", "var expectedSelection=_currentSchemaBrowserSelection;", "_browserTransactionReloadQueued=true;", "BeginInvoke(", "_browserTransactionReloadQueued=false;", "CanAutomaticallyReloadBrowserData(expectedSelection)", "ReloadBrowserDataWithDeferredWarning();");

            Reject(queue, "Application.DoEvents");
            Reject(queue, "Thread.Sleep");
            Reject(queue, "Task.Run");
        }

        [TestMethod]
        public void BTR07_AutomaticReloadRequiresSameTargetActiveHostCleanGridAndSafeTransaction()
        {
            var gate = AutoReloadGate();

            Require(gate, "expectedSelection!=null");
            Require(gate, "_browserDataNeedsReload");
            Require(gate, "ReferenceEquals(expectedSelection,_currentSchemaBrowserSelection)");
            Require(gate, "var host=TransactionRefreshHost;");
            Require(gate, "var activeHost=host!=null&&host.IsActiveSchemaBrowser(this);");
            Require(gate, "&&activeHost&&");

            Reject(gate, "MdiParent is MainForm");

            Require(gate, "!HasTableLocalEditsToPreserve()");
            Require(gate, "!AppConfigHelper.IsNotCommitYet");
            Require(gate, "!TransactionRecoveryState.Current.IsRequired");
            Require(gate, "MyGlobal.CommitRollbackCheck==-1");
            Require(gate, "!_isRestoringSchemaBrowserTab");
            Require(gate, "!_isRefreshingTableData");
            Require(gate, "_schemaBrowserLazyRequestedTab==SchemaBrowserLazyTab.None");
            Require(gate, "SchemaBrowserLazyTab.TableData");
            Require(gate, "SchemaBrowserLazyTab.ViewData");
            Require(gate, "!IsDisposed");
            Require(gate, "!Disposing");
            Require(gate, "!InvokeRequired");

            Reject(gate, "DisplaySchemaInfo(");
            Reject(gate, "RefreshTableData(");
        }

        [TestMethod]
        public void BTR08_ImmediateAndInnerTabDemandUseOneGuardedReloadBoundary()
        {
            var ensure = Member(Lazy, "private void EnsureSelectedSchemaBrowserTabLoaded");

            RequireInOrder(ensure, "if(_browserDataNeedsReload", "CanAutomaticallyReloadBrowserData(_currentSchemaBrowserSelection)", "ReloadBrowserDataWithDeferredWarning();", "_schemaBrowserLazyLoadState.TryBegin(tab)");

            //Initial lazy loads are still allowed when opening a new Browser, not only through activation.
            Require(Member(Navigation, "private void QueueSelectedSchemaBrowserTabLoad"), "EnsureSelectedSchemaBrowserTabLoaded();");

            var reload = Reload();

            RequireInOrder(reload, "if(!CanAutomaticallyReloadBrowserData(_currentSchemaBrowserSelection))", "return;", "RefreshTableData();", "DisplaySchemaInfo(");

            Reject(reload, ".Commit(");
            Reject(reload, ".Rollback(");
            Reject(reload, "Thread.Sleep");
        }

        [TestMethod]
        public void BTR09_DeferredBaselineCannotAuthorizeInlineApplyOrDirectBinaryWrite()
        {
            var authorize = Member(TableQuery, "private bool TryAuthorizeBrowserDataEdit");

            RequireConditionalRejection(authorize, Stale, "return false;");

            RequireInOrder(authorize, Stale, "return false;", "if(!IsSqlServer)");

            var apply = Member(TableEdit, "private void ApplyEdit");

            RequireConditionalRejection(apply, Stale, "return;");

            RequireInOrder(apply, Stale, "return;", "RejectHiddenPendingTableEditBatch()");

            var binary = Member(Binary, "private CellEditorBinaryUpdateResult ExecuteCellEditorBinaryUpdate");

            RequireConditionalRejection(binary, Stale, "return CellEditorBinaryUpdateResult.Failed(");

            RequireInOrder(binary, Stale, "return CellEditorBinaryUpdateResult.Failed(", "BuildCellEditorBinaryUpdateSql(", "ExecuteBinaryFileUpdate(");
        }

        [TestMethod]
        public void BTR10_DeferredBaselineDisablesWriteCommandsWithoutDisablingReadOnlyViewers()
        {
            var commands = Member(Buttons, "private void ApplyBrowserWriteCommandAvailability");

            RequireInOrder(commands, "!" + Stale, "return;", "btnInsertNewRowData.Enabled=false;", "btnDuplicateCurrentRowData.Enabled=false;", "btnDeleteCurrentRowData.Enabled=false;", "btnSetNullData.Enabled=false;", "btnEditCellData.Enabled=viewerOnly;", "btnEditCellWithEditFormData.Enabled=externalViewer;");

            var pending = Member(Buttons, "private void UpdatePendingTableEditCommandStatus");
            var assignment = Between(pending, "btnApplyEditData.Enabled=", ";");

            Require(assignment, "!" + Stale);
            Require(pending, "btnApplyEditSqlPreview.Enabled=btnApplyEditData.Enabled;");

            Reject(Member(Browser, "private void btnOK_Click"), Stale + "=false");
        }

        [TestMethod]
        public void BTR11_OnlyVerifiedReloadClearsBarrierAndFailureRemainsRetryable()
        {
            var refresh = Member(Display, "private void RefreshTableData");

            RequireInOrder(refresh, "MessageBox.Show(confirmation", "!=DialogResult.Yes)", "return;", "_isRefreshingTableData=true;", "Cursor=Cursors.WaitCursor;", "if(_browserDataOutdatedWarningActive)", "pnlOutdated.Visible=false;", "c1GridData.Invalidate();", "c1GridData.Update();", "form=CreateAndShowSchemaInfoLoadingForm();", "LoadSchemaBrowserLazyTab(selection)", "loaded=true;", Stale + "=false;", "ResetBrowserDataOutdatedUi();");
            RequireInOrder(refresh, "if(!LoadSchemaBrowserLazyTab(selection))", "return;", "ReferenceEquals(selection,_currentSchemaBrowserSelection)", "ReferenceEquals(c1GridData.DataSource,_dtTableData)", "loaded=true;", Stale+"=false;");

            Assert.AreEqual(1, Regex.Matches(refresh, Regex.Escape(Stale+"=false;")).Count, "A failed read must not clear the transaction reload barrier.");

            RequireInOrder(refresh, "if(!loaded)", "_tableApplyRequiresReload=true;", "MarkBrowserDataPossiblyStale(true);");

            var ensure = Member(Lazy, "private void EnsureSelectedSchemaBrowserTabLoaded");

            Require(ensure, "c1GridData.DataSource");
            Require(ensure, "c1Grid100RowsTop.DataSource");

            RequireInOrder(ensure, "if(!canDisplayObject)", "_schemaBrowserLazyLoadState.Fail(tab);", "return;", "_schemaBrowserLazyLoadState.Complete(tab);", "if(tab==SchemaBrowserLazyTab.TableData||tab==SchemaBrowserLazyTab.ViewData)", Stale+"=false;");

            Assert.AreEqual(1, Regex.Matches(ensure, Regex.Escape(Stale+"=false;")).Count);

            var reload = Reload();

            RequireInOrder(reload, "DisplaySchemaInfo(", "if(" + Stale + ")", "_browserDataNeedsReload=true;");
        }

        [TestMethod]
        public void BTR12_BarrierIsScopedToExistingObjectAndNeverBlocksCleanDatabaseSwitch()
        {
            var configure = Member(Lazy, "private void ConfigureSchemaBrowserLazySelection");

            RequireInOrder(configure, "if(!IsSameBrowserDataOutdatedTarget(_currentSchemaBrowserSelection,selection))", Stale+"=false;", "}", "_currentSchemaBrowserSelection=selection;");

            Assert.AreEqual(1, Regex.Matches(configure, Regex.Escape(Stale+"=false;")).Count, "Same target rebuild does not qualify a refreshed data baseline.");

            var reset = Member(Display, "internal void ResetForDatabaseSwitch");

            RequireInOrder(reset, "_currentSchemaBrowserSelection=null;", Stale+"=false;");

            var canSwitch = Between(ReadSource(Browser), "internal bool CanProcessDatabaseSwitch", "private Dictionary<string, C1TrueDBGrid> _gridMap");

            Reject(canSwitch, Stale);

            Require(canSwitch, "!HasTableLocalEditsToPreserve()");
            Require(canSwitch, "!_tableApplyRequiresReload");
        }

        [TestMethod]
        public void BTR13_OracleAndMySqlViewDataErrorsCannotBePublishedAsSuccessfulReload()
        {
            foreach (var provider in new[] { "Oracle", "MySql" })
            {
                var source = Member(Forms + "SchemaBrowserForm.DisplayInfo." + provider + ".cs", "private bool DisplayInfo_" + provider);
                var view = Between(source, "IsLazyTab(SchemaBrowserLazyTab.ViewData)", "break;");

                Require(view, "ExecuteQuery100Rows(sql,0,100");

                //DisplayInfo uses true as its failure result; the lazy loader inverts it.
                var inlineGuard = Regex.IsMatch(view, @"if\(!string\.IsNullOrEmpty\(ExecuteQuery100Rows\(sql,0,100[^;{}]*\)\)\)\{returntrue;\}");
                var namedGuard = Regex.IsMatch(view, @"var(?<error>[A-Za-z_]\w*)=ExecuteQuery100Rows\(sql,0,100[^;{}]*\);if\(!string\.IsNullOrEmpty\(\k<error>\)\)\{[^{}]*returntrue;\}");

                Assert.IsTrue(inlineGuard || namedGuard, provider + ": do not ignore a failed View Data read.");
            }
        }

        [TestMethod]
        public void BTR14_ExplicitFilterChangeOnDeferredBaselineRoutesThroughVerifiedTableRefresh()
        {
            var filter = Member(Browser, "private void RefreshData");

            RequireInOrder(filter, "if(" + Stale + ")", "RefreshTableData();", "return;", "ExecuteQuery100Rows(sql,0,500,false)");

            Reject(filter, Stale+"=false;");

            Require(Member(Browser, "private void btnRefreshData_Click"), "RefreshTableData();");
        }

        [TestMethod]
        public void BTR15_ConfirmedHostQueuesSelectedBrowserWithoutWaitingForMailbox()
        {
            var host = Between(ReadSource(Main), "else if (newValue.StartsWith(\"ExecuteCommitRollback`", "else if (newValue.StartsWith(\"UpdateCommitRollbackButton`");

            RequireInOrder(host, "if(TransactionRecoveryState.Current.IsRequired)", "return;", "SetPendingTransactionStatus(false);", "BroadcastCommitRollbackButtonState(false);", "RefreshF7MetadataAfterTransactionClosed(", "if(tabControl1.SelectedTab?.Control is SchemaBrowserForm browser)", "browser.QueueTransactionDataReload();");

            Reject(host, "foreach");
            Reject(host, "ReloadBrowserDataWithDeferredWarning(");
        }

        [TestMethod]
        public void BTR16_QueuedReloadRetainsAppliedBaselineAndWarnsIfLiveGateRejects()
        {
            var complete = Completion();

            RequireInOrder(complete, "if(HasTableLocalEditsToPreserve())", "return;", "if(reloadImmediately)", "return;", "ClearTableEditTrackingState();", "_tableAppliedEditsAwaitingCompletion=false;");

            var queue = Member(Lazy, "internal void QueueTransactionDataReload");

            RequireInOrder(queue, "_browserTransactionReloadQueued=false;", "if(!"+Stale+"||!ReferenceEquals(expectedSelection,_currentSchemaBrowserSelection)", "return;", "CanAutomaticallyReloadBrowserData(expectedSelection)", "ReloadBrowserDataWithDeferredWarning();", "else", "MarkBrowserDataPossiblyStale(true);");

            var refresh = Member(Display, "private void RefreshTableData");

            RequireInOrder(refresh, "var oldApplied=_tableAppliedEditsAwaitingCompletion;", "loaded=true;", "ClearTableEditTrackingState();", "_tableAppliedEditsAwaitingCompletion=false;");
            RequireInOrder(refresh, "if(!loaded)", "_tableAppliedEditsAwaitingCompletion=oldApplied;", "MarkBrowserDataPossiblyStale(true);");
        }

        [TestMethod]
        public void BTR17_TransactionReloadUsesActualWorkspaceHostAndReportsGateDecision()
        {
            var creation = Between(ReadSource(Main), "var browser = new SchemaBrowserForm();", "_schemaBrowserForm = browser;");

            RequireInOrder(creation, "browser.ValueUpdated+=ValueUpdated;", "browser.TransactionRefreshHost=this;", "browser.MdiParent=this;");

            var gate = AutoReloadGate();

            RequireInOrder(gate, "var host=TransactionRefreshHost;", "var activeHost=host!=null&&host.IsActiveSchemaBrowser(this);", "&&activeHost&&", "return canReload;");

            Reject(gate, "MdiParent is MainForm");
            Reject(gate, "Application.OpenForms");

            Require(gate, "TraceLogger.IsEnabled");
            Require(gate, "TraceTransactionReload(\"Gate\"");

            var queue = Member(Lazy, "internal void QueueTransactionDataReload");

            RequireInOrder(queue, "TraceTransactionReload(\"QueuePosted\"", "BeginInvoke(", "TraceTransactionReload(\"ReloadStarted\"", "ReloadBrowserDataWithDeferredWarning();", "TraceTransactionReload(\"ReloadReturned\"");
        }

        [TestMethod]
        public void BTR18_BrowserOpeningPreparesHiddenChildBeforePublishingAndRestoresCursor()
        {
            var create = Member(Main, "private TabPage CreateNewTabCore");

            RequireInOrder(create, "var isBrowserOpening", "var previousUseWaitCursor=Application.UseWaitCursor;", "var previousCursor=Cursor.Current;", "if(isBrowserOpening)", "Application.UseWaitCursor=true;", "Cursor.Current=Cursors.WaitCursor;", "var browser=new SchemaBrowserForm();", "browser.TopLevel=false;", "browser.Parent=tabControl1;", "browser.FormBorderStyle=FormBorderStyle.None;", "browser.PrepareForHostOpening();", "GetSharedSchemaDatabaseScope()", "!browser.IsInitialSchemaBrowserSelectionReady", "_schemaBrowserForm=browser;", "tabControl1.TabPages.Add(tabPage);", "targetedBrowser.InitialSchemaBrowserSelection=null;");
            RequireInOrder(create, "catch(Exception ex)", "if(controlToAdd is SchemaBrowserForm failedBrowser)", "RemoveClosedTabPage(tabPage);", "failedBrowser.Dispose();", "previousPage.Selected=true;", "_schemaBrowserForm=previousSchemaBrowser;", "MyGlobal.FormSchemaBrowserKey=previousSchemaBrowserKey;");
            RequireInOrder(create, "return null;", "finally", "if(isBrowserOpening)", "Application.UseWaitCursor=previousUseWaitCursor;", "Cursor.Current=previousCursor;");
        }

        [TestMethod]
        public void BTR19_BrowserOpeningInitializesOnceAndOrdinaryLazyLoadKeepsItsFeedback()
        {
            var prepare = Member(Browser, "internal void PrepareForHostOpening");
            var load = Member(Browser, "private void Form_Load");
            var init = Member(Browser, "private void InitializeBrowser");

            RequireInOrder(prepare, "if(Visible)", "throw new InvalidOperationException", "BindingContext=new BindingContext();", "_=editorSqlPane.Handle;", "PerformLayout();", "_isPreparingForHostOpening=true;", "InitializeBrowser();", "finally", "_isPreparingForHostOpening=false;");

            Reject(prepare, "Show();");

            Require(load, "InitializeBrowser();");
            RequireInOrder(init, "if(_isFormLoadFinished)", "return;", "RegisterDataGridEscapeMessageFilter();", "ApplyLocalizationSetting();", "SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);", "DisplaySchemaInfo(-1,InitialSchemaBrowserSelection);", "ClearSchemaObjectDisplayPane();", "_isFormLoadFinished=true;", "tabSchemaBrowser.SelectedTabChanged+=tabSchemaBrowser_SelectedTabChanged;");

            Reject(init, "RefreshSchema(");

            var lazy = Member(Lazy, "private void EnsureSelectedSchemaBrowserTabLoaded");

            RequireInOrder(lazy, "if(!_isPreparingForHostOpening)", "form=CreateAndShowSchemaInfoLoadingForm();", "LoadSchemaBrowserLazyTab(selection);", "_schemaBrowserLazyLoadState.Complete(tab);", "DisposeSchemaInfoLoadingForm(form);");
        }

        [TestMethod]
        public void BTR20_BrowserMenuDoesNotSelectAnotherBrowserBeforeOpening()
        {
            var menu = Member(Main, "private void mnuSchemaBrowser_Click");

            RequireInOrder(menu, "var hasExistingBrowser=tabControl1.TabPages.Cast<TabPage>().Any(", "page.Control is SchemaBrowserForm browser", "var pageCreated=CreateNewTabCore(MyGlobal.SchemaBrowserTabName", "if(pageCreated?.Control is SchemaBrowserForm)", "AppConfigHelper.HasMultiOpenSchemaBrowser=hasExistingBrowser;", "mnuSchemaBrowser.Checked=true;");

            Reject(menu, "TrySelectSpecialTab<SchemaBrowserForm>");
            Reject(menu, ".Selected=true;");
        }
    }
}
