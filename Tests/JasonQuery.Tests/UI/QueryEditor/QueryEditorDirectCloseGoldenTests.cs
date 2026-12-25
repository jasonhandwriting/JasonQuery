using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Dialog, cancellation, actual FormClosed and rendering behavior also require GUI verification.
    [TestClass]
    [TestCategory("UIPERFEB")]
    public sealed class QueryEditorDirectCloseGoldenTests
    {
        private const string DirectCloseAnchor = "internal bool TryCloseFromTabHost(string expectedTabIdentity)";
        private const string EligibilityAnchor = "private bool CanCloseFromTabHost(string expectedTabIdentity)";

        private static string FormSource(string fileName)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", fileName);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + fileName);
            return string.Empty;
        }

        private static string BlockBody(string source, string anchor)
        {
            var start = source.IndexOf(anchor, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing source anchor: " + anchor);

            var open = source.IndexOf('{', start + anchor.Length);

            Assert.IsTrue(open >= 0, "Missing opening brace: " + anchor);

            var depth = 0;

            for (var index = open; index < source.Length; index++)
            {
                if (source[index] == '{')
                {
                    depth++;
                }
                else if (source[index] == '}')
                {
                    depth--;
                    if (depth == 0)
                    {
                        return source.Substring(open, index - open + 1);
                    }
                }
            }

            Assert.Fail("Missing closing brace: " + anchor);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty);
        }

        private static void AssertBefore(string source, string first, string second)
        {
            var start = source.IndexOf(first, StringComparison.Ordinal);
            var end = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0 && end > start, first + " must precede " + second);
        }

        private static string DirectClose()
        {
            return Compact(BlockBody(FormSource("QueryForm.cs"), DirectCloseAnchor));
        }

        [TestMethod]
        public void UIPERFE01_HostDispatchCallsExactEditorDirectlyWithoutLegacyPolling()
        {
            var dispatch = Compact(BlockBody(FormSource("MainForm.cs"), "private bool TryDispatchQueryTabClose("));

            Assert.IsTrue(dispatch.Contains("returnquery.TryCloseFromTabHost(tabIdentity);"), "Return the exact editor's synchronous close result.");
            Assert.IsFalse(Regex.IsMatch(dispatch, @"MyGlobal\.GlobalTemp|Application\.DoEvents\(|Thread\.Sleep\(|Stopwatch\.StartNew\(|Task\.Run\(|\bwhile\("));
            Assert.IsTrue(dispatch.Contains("MainForm.CloseQuery.Dispatch"), "Keep the comparable Performance.UI measure.");
        }

        [TestMethod]
        public void UIPERFE02_DirectCloseRequiresLiveEligibleIdentityAndRejectsReentry()
        {
            var query = FormSource("QueryForm.cs");
            var close = DirectClose();
            var eligible = Compact(BlockBody(query, EligibilityAnchor));
            var guard = BlockBody(close, "if(_isClosingFromTabHost||!CanCloseFromTabHost(expectedTabIdentity))");

            Assert.IsTrue(guard.Contains("returnfalse;"));

            AssertBefore(close, "if(_isClosingFromTabHost||!CanCloseFromTabHost(expectedTabIdentity))", "_isClosingFromTabHost=true;");
            AssertBefore(close, "_isClosingFromTabHost=true;", "try{");

            Assert.IsTrue(Regex.IsMatch(close, @"finally\{_isClosingFromTabHost=false;\}\}$"), "Release only this editor's reentry guard on every outcome.");
            Assert.IsTrue(eligible.Contains("CanProcessEditorTabClose") && eligible.Contains("!string.IsNullOrEmpty(expectedTabIdentity)"));
            Assert.IsTrue(eligible.Contains("string.Equals(expectedTabIdentity,AccessibleDescription,StringComparison.Ordinal)") || eligible.Contains("string.Equals(AccessibleDescription,expectedTabIdentity,StringComparison.Ordinal)"));

            var eligibility = Compact(query).Split(new[] { "internalboolCanProcessEditorTabClose=>" }, StringSplitOptions.None);

            Assert.IsTrue(eligibility.Length == 2);

            var condition = eligibility[1].Split(';')[0];

            foreach (var required in new[] { "_isFormLoadFinished", "!_isBusy", "!HasPendingFileOpen", "!IsDisposed", "!Disposing", "!InvokeRequired", "tmrMother2Child.Enabled" })
            {
                Assert.IsTrue(condition.Contains(required), "Retain the existing eligibility boundary: " + required);
            }
        }

        [TestMethod]
        public void UIPERFE03_DirtyCloseUsesExistingSaveAndExplicitDiscardOrCancel()
        {
            var close = DirectClose();
            var dirty = BlockBody(close, "if(IsEditorDirty)");
            var failedSave = BlockBody(dirty, "if(!Save())");
            var decision = BlockBody(dirty, "switch(saveConfirmationResult)");

            Assert.IsTrue(dirty.Contains("MessageBoxButtons.YesNoCancel") && dirty.Contains("MessageBox.Show(this,"));
            Assert.IsTrue(dirty.Contains("HasSavedFile?SavedFilePath:EditorTabDisplayName"));
            Assert.IsTrue(failedSave.Contains("returnfalse;"), "A failed write or cancelled Save As must stop closing.");

            AssertBefore(decision, "caseDialogResult.Yes:", "if(!Save())");

            Assert.IsTrue(Regex.IsMatch(decision, @"caseDialogResult\.No:\{?break;\}?"), "Explicit No authorizes discard, not Save.");
            Assert.IsTrue(Regex.IsMatch(decision, @"default:\{?returnfalse;\}?"), "Cancel and every other unrecognized decision fail closed.");
            Assert.IsFalse(Regex.IsMatch(close, @"editor\.CanUndo|btnSaveRed\.Visible|EmptyUndoBuffer\("));
        }

        [TestMethod]
        public void UIPERFE04_ModalReturnRevalidatesBeforeSaveAndActualFormClose()
        {
            var close = DirectClose();
            var dirty = BlockBody(close, "if(IsEditorDirty)");

            const string recheck = "if(!CanCloseFromTabHost(expectedTabIdentity))";

            AssertBefore(dirty, "MessageBox.Show(this,", recheck);
            AssertBefore(dirty, recheck, "switch(saveConfirmationResult)");

            Assert.IsTrue(BlockBody(dirty, recheck).Contains("returnfalse;"));

            var lastCheck = close.LastIndexOf(recheck, StringComparison.Ordinal);
            var closeCall = close.IndexOf("Close();", StringComparison.Ordinal);

            Assert.IsTrue(lastCheck > close.IndexOf("switch(saveConfirmationResult)", StringComparison.Ordinal) && closeCall > lastCheck, "Revalidate the same editor after the Save/Save As dialog and before Close.");
            Assert.IsTrue(BlockBody(close.Substring(lastCheck), recheck).Contains("returnfalse;"));

            AssertBefore(close, "FormClosed+=onClosed;", "Close();");
            AssertBefore(close, "Close();", "FormClosed-=onClosed;");

            Assert.IsTrue(Regex.IsMatch(close, @"finally\{FormClosed-=onClosed;\}"));
            Assert.IsTrue(close.Contains("=>didClose=true") && close.Contains("returndidClose||IsDisposed;"), "Only actual FormClosed or disposal is a successful close receipt.");
            Assert.IsFalse(close.Contains("returntrue;"), "Do not report success solely because a dialog was accepted.");
        }

        [TestMethod]
        public void UIPERFE05_OrdinaryTabCloseRetiresOnlyItsLegacyTimerRequest()
        {
            var query = FormSource("QueryForm.cs");
            var timer = BlockBody(query, "private void tmrMother2Child_Tick(");
            var main = FormSource("MainForm.cs");

            Assert.IsFalse(timer.Contains("CloseQueryForm`"), "Remove the ordinary tab-close request/processing/result protocol from the timer.");
            Assert.IsTrue(timer.Contains("CloseQueryFormAndCheckCommit`"), "Keep application transaction-close checks unchanged.");
            Assert.IsTrue(main.Contains("else if (newValue.StartsWith(\"CloseQueryForm`\", StringComparison.Ordinal))"), "The external file-deletion sender notification is not the obsolete timer protocol.");
        }

        [TestMethod]
        public void UIPERFE06_DirectCloseDoesNotMutateSharedCommandsTransactionsOrBackupOwnership()
        {
            var close = DirectClose();

            Assert.IsFalse(Regex.IsMatch(close, @"MyGlobal\.(?:GlobalTemp\w*|CommitRollbackCheck)|Application\.DoEvents\(|Thread\.Sleep\(|Task\.Run\(|ExecuteAndApplyTransactionAction\(|ExecuteCommitRollback|SetPendingTransactionStatus\(|TransactionRecoveryState|\.Commit\(|\.Rollback\(|\.Disconnect\(|CleanupEditorBackup\(|DeleteBackupFileInfo\(|RemoveClosedTabPage\(|CreateNewTab\("), "The direct tab close must not own transaction, page or backup cleanup. Existing Save may perform its own normal save cleanup.");

            var failure = BlockBody(close, "catch(Exceptionex)");

            Assert.IsTrue(failure.Contains("ShowExceptionMessage(ex);") && failure.Contains("returnfalse;"));
        }

        [TestMethod]
        public void UIPERFE07_HostPreservesReferenceIdentityAndAcknowledgedBackupCleanup()
        {
            var host = Compact(BlockBody(FormSource("MainForm.cs"), "private bool TryCloseTabPage("));

            const string dispatch = "if(!query.CanProcessEditorTabClose||!TryDispatchQueryTabClose(query,tabIdentity))";
            const string identify = "!ReferenceEquals(tabPage.Control,query)||!string.Equals(tabPage.AccessibleDescription,tabIdentity,StringComparison.Ordinal)";

            AssertBefore(host, "vartargetControl=tabPage.Control;", dispatch);
            AssertBefore(host, "varbackupIdentity=tabPage.AccessibleName;", dispatch);
            AssertBefore(host, "string.Equals(tabIdentity,targetControl.AccessibleDescription,StringComparison.Ordinal)", dispatch);

            Assert.IsTrue(BlockBody(host, dispatch).Contains("returnfalse;"));

            AssertBefore(host, dispatch, identify);
            AssertBefore(host, identify, "RemoveClosedTabPage(tabPage);");
            AssertBefore(host, "RemoveClosedTabPage(tabPage);", "query.CleanupEditorBackup(backupIdentity);");

            Assert.IsFalse(Regex.IsMatch(host, @"tabControl1\.SelectedTab|tabControl1\.TabPages\[|\.Title\b|MyGlobal\.DeleteBackupFileInfo\("));
        }

        [TestMethod]
        public void UIPERFE08_BatchStopsOnFailureAndRestoresOnlyOneReplacementAfterCompletion()
        {
            var close = Compact(BlockBody(FormSource("MainForm.cs"), "private bool CloseTabPages("));
            var loop = BlockBody(close, "foreach(vartargetPageintargets.Reverse())");
            var failure = BlockBody(loop, "if(!TryCloseTabPage(targetPage))");
            var replacement = BlockBody(close, "if(completed&&restoreEmptyEditor&&!tabControl1.TabPages.Cast<TabPage>().Any(tabPage=>tabPage.ControlisQueryForm))");

            Assert.IsTrue(close.Contains("_isClosingTabPages||_isFileWatchCheckInProgress||IsDisposed||Disposing") && close.Contains("_isClosingApplication&&restoreEmptyEditor"));

            AssertBefore(close, "_isClosingTabPages=true;", "foreach(vartargetPageintargets.Reverse())");

            Assert.IsTrue(failure.Contains("returnfalse;"));

            AssertBefore(close, "TryCloseTabPage(targetPage)", "completed=true;");

            Assert.IsTrue(close.Contains("finally{_isClosingTabPages=false;"));
            Assert.IsTrue(replacement.Contains("CreateNewTab(\"Query\",CheckTabNameExist());"));
            Assert.AreEqual(1, Regex.Matches(close, @"CreateNewTab\(").Count);

            AssertBefore(close, "CreateNewTab(", "UpdateTabList();");
            AssertBefore(close, "UpdateTabList();", "RequestSelectedFileWatchCheck();");
        }

        [TestMethod]
        public void UIPERFE09_ShutdownAndOtherFormAndDiscardRoutesRemainSeparate()
        {
            var main = FormSource("MainForm.cs");
            var shutdown = Compact(BlockBody(main, "private bool CloseTabBeforeCloseApplication()"));
            var prepare = Compact(BlockBody(main, "private bool BeforeCloseApplication()"));
            var close = Compact(BlockBody(main, "private bool TryCloseTabPage("));
            var discard = Compact(BlockBody(main, "private void RemoveDiscardedQueryTab("));

            Assert.IsTrue(shutdown.Contains("tabPage.ControlisQueryFormquery&&query.IsEditorDirty") && shutdown.Contains("returnCloseTabPages(targets,false);"));
            Assert.IsTrue(prepare.Contains("_isClosingApplication||_isClosingTabPages||_isFileWatchCheckInProgress") && prepare.Contains("CloseQueryFormAndCheckCommit`"));
            Assert.IsTrue(prepare.Contains("TryPersistDirtyEditorBackupsBeforeClose():CloseTabBeforeCloseApplication()"));
            Assert.IsTrue(close.Contains("returnoptionsForm.TryCloseFromTabHost()&&!ContainsTabPage(tabPage);") && close.Contains("if(!schemaBrowser.TryConfirmTabClose())"));
            Assert.IsTrue(close.Contains("targetControlisSqlHistoryForm") && close.Contains("targetControlisOracleCreateTableWizardForm"));
            Assert.IsTrue(discard.Contains("ReferenceEquals(page.Control,query)") && discard.Contains("!_isClosingApplication&&!_isClosingTabPages"));
        }
    }
}
