using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Actual native redraw, modal dialogs and rendering require VM verification.
    [TestClass]
    [TestCategory("UIPERFED2")]
    public sealed class QueryEditorCloseRenderingGoldenTests
    {
        private static string Source(params string[] relativePath)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, Path.Combine(relativePath));

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + Path.Combine(relativePath));
            return string.Empty;
        }

        private static string FormSource(string fileName)
        {
            return Source("JasonQuery", "UI", "Forms", fileName);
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

        private static void AssertBefore(string source, string first, string second)
        {
            var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
            var secondIndex = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(firstIndex >= 0 && secondIndex > firstIndex, first + " must precede " + second);
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty);
        }

        private static string MainSource()
        {
            return FormSource("MainForm.cs");
        }

        private static string CloseBatch()
        {
            return Compact(BlockBody(MainSource(), "private bool CloseTabPages("));
        }

        private static string DirectClose()
        {
            return Compact(BlockBody(FormSource("QueryForm.cs"), "internal bool TryCloseFromTabHost(string expectedTabIdentity)"));
        }

        [TestMethod]
        public void UIPERFED201_OrdinaryCloseOwnsOneDeferredVisualScopeThroughReplacement()
        {
            var batch = CloseBatch();

            Assert.IsTrue(batch.Contains("usingvarcloseVisualScope=restoreEmptyEditor?newQueryEditorCloseVisualScope(this,targets.FirstOrDefault(ContainsTabPage)):null;"), "Only the ordinary close path owns a deferred scope for its last captured live target. Shutdown does not.");

            AssertBefore(batch, "usingvarcloseVisualScope=", "foreach(vartargetPageintargets.Reverse())");
            AssertBefore(batch, "foreach(vartargetPageintargets.Reverse())", "CreateNewTab(");
            AssertBefore(batch, "CreateNewTab(", "UpdateTabList();");

            Assert.IsFalse(batch.Contains("closeVisualScope.Begin(") || batch.Contains("closeVisualScope.TryBegin("), "Do not start visual suppression before user decisions.");

            var scope = BlockBody(MainSource(), "private sealed class QueryEditorCloseVisualScope");
            var constructor = Compact(BlockBody(scope, "internal QueryEditorCloseVisualScope("));

            Assert.IsFalse(Regex.IsMatch(constructor, @"SendRedrawMessage\(|newFileOpeningVisualScope\(|TryBegin\(|Application\.UseWaitCursor"), "Constructing the deferred scope is not permission to freeze painting or change the cursor.");
        }

        [TestMethod]
        public void UIPERFED202_VisualTransitionBeginsOnlyAfterExactEditorConsentAndRevalidation()
        {
            var close = DirectClose();

            const string hook = "DatabaseSwitchHost?.BeginConfirmedQueryCloseVisualTransition(this,expectedTabIdentity);";
            const string recheck = "if(!CanCloseFromTabHost(expectedTabIdentity))";

            var lastCheck = close.LastIndexOf(recheck, StringComparison.Ordinal);
            var begin = close.IndexOf(hook, StringComparison.Ordinal);
            var actualClose = close.IndexOf("Close();", StringComparison.Ordinal);

            Assert.IsTrue(lastCheck > close.IndexOf("switch(saveConfirmationResult)", StringComparison.Ordinal) && begin > lastCheck && actualClose > begin, "Complete dirty confirmation and Save/Save As, then confirm the exact editor before initiating any visual work.");
            Assert.AreEqual(1, Regex.Matches(close, Regex.Escape(hook)).Count);
            Assert.IsFalse(BlockBody(close, "if(IsEditorDirty)").Contains(hook));
            Assert.IsTrue(close.Contains("returndidClose||IsDisposed;"), "A visual hook cannot authorize close.");
        }

        [TestMethod]
        public void UIPERFED203_HostVisualEntryRequiresLiveBatchAndExactCapturedTarget()
        {
            var main = MainSource();
            var entry = Compact(BlockBody(main, "internal void BeginConfirmedQueryCloseVisualTransition("));

            Assert.IsTrue(entry.Contains("_isClosingTabPages") && entry.Contains("_isClosingApplication") && entry.Contains("IsDisposed") && entry.Contains("Disposing"), "Do not begin a visual transition outside an eligible ordinary tab-close operation.");
            Assert.IsTrue(entry.Contains("ReferenceEquals(") && entry.Contains("expectedTabIdentity") && entry.Contains("StringComparison.Ordinal"), "Use the exact live QueryForm and identity.");
            Assert.IsTrue(entry.Contains("_queryEditorCloseVisualScope") && entry.Contains(".TryBegin("));

            var scope = BlockBody(main, "private sealed class QueryEditorCloseVisualScope");
            var begin = Compact(BlockBody(scope, "internal void TryBegin("));

            Assert.IsTrue(begin.Contains("ReferenceEquals(") && begin.Contains("_targetPage") && begin.Contains("ContainsTabPage("), "Only the captured final live target can activate a scoped transition; do not freeze across later dirty-dialog targets.");
        }

        [TestMethod]
        public void UIPERFED204_VisualScopeReusesBusyAndDeferredPaintAndLimitsNativeRedrawToTabHost()
        {
            var scope = BlockBody(MainSource(), "private sealed class QueryEditorCloseVisualScope");
            var begin = Compact(BlockBody(scope, "internal void TryBegin("));

            Assert.IsTrue(begin.Contains("newFileOpeningVisualScope(_owner,false)"), "Reuse existing cursor and opening-paint deferral.");
            Assert.IsTrue(begin.Contains("_owner.tabControl1") && begin.Contains("IsHandleCreated") && begin.Contains("Visible"));
            Assert.IsTrue(begin.Contains(".Handle") && begin.Contains("SendRedrawMessage(") && begin.Contains("SetRedrawMessage,IntPtr.Zero,IntPtr.Zero"), "Candidate: suspend the existing tab host HWND only, using the existing application-side native helper.");
            Assert.IsFalse(Regex.IsMatch(begin, @"Application\.DoEvents\(|Thread\.Sleep\(|Task\.Run\(|LockWindowUpdate\(|\.Visible=false;|\.Enabled=false;"));
        }

        [TestMethod]
        public void UIPERFED205_VisualScopeAlwaysRestoresOriginalLiveHandleAndNestedBusyState()
        {
            var scope = BlockBody(MainSource(), "private sealed class QueryEditorCloseVisualScope");
            var dispose = Compact(BlockBody(scope, "public void Dispose()"));

            Assert.IsTrue(dispose.Contains("IsHandleCreated") && dispose.Contains("IsDisposed") && dispose.Contains(".Handle==_redrawHandle"), "Do not resume a destroyed or replaced HWND and do not create a new handle during disposal.");
            Assert.IsTrue(dispose.Contains("SendRedrawMessage(_redrawHandle,SetRedrawMessage,newIntPtr(1),IntPtr.Zero)"));
            Assert.IsTrue(Regex.IsMatch(dispose, @"finally\{[\s\S]*_openingVisualScope\?\.Dispose\(\);"), "Restore the reused scope even if native redraw restoration fails.");
            Assert.IsTrue(dispose.Contains("_queryEditorCloseVisualScope=null;"), "Release the host reference on every outcome.");
            Assert.IsFalse(Regex.IsMatch(dispose, @"Application\.DoEvents\(|Thread\.Sleep\(|RedrawUpdateNow|\.Refresh\(\)|\.Update\(\)"));
        }

        [TestMethod]
        public void UIPERFED206_ActiveCloseTransitionCannotLeaveAStaleTabTooltip()
        {
            var main = MainSource();
            var scope = BlockBody(main, "private sealed class QueryEditorCloseVisualScope");
            var begin = Compact(BlockBody(scope, "internal void TryBegin("));
            var tooltip = Compact(BlockBody(main, "private void UpdateTabTooltip("));
            var tick = Compact(BlockBody(main, "private void ShowPendingTabTooltip("));
            var suppressed = Compact(BlockBody(main, "private bool IsTabTooltipSuppressed()"));

            var openingScope = BlockBody(main, "private sealed class FileOpeningVisualScope");
            var opening = Compact(BlockBody(openingScope, "internal FileOpeningVisualScope("));
            var clear = Compact(BlockBody(main, "private void ClearTabTooltip("));

            AssertBefore(begin, "newFileOpeningVisualScope(_owner,false)", "SendRedrawMessage(_redrawHandle,");
            AssertBefore(opening, "owner._deferFileOpeningPaint=true;", "owner.ClearTabTooltip();");

            AssertBefore(clear, "_hoveredTooltipPage=null;", "_toolTip1.Hide(tabControl1)");
            AssertBefore(clear, "_tabToolTip=string.Empty;", "_toolTip1.Hide(tabControl1)");
            AssertBefore(clear, "_tabTooltipTimer.Stop();", "_toolTip1.Hide(tabControl1)");

            Assert.IsFalse(clear.Contains("_toolTip1.SetToolTip("), "No automatic native host registration is needed.");
            Assert.IsTrue(suppressed.Contains("_queryEditorCloseVisualScope?.IsActive==true"), "Do not republish a disappearing tab's tooltip during the visual transition.");

            AssertBefore(tooltip, "IsTabTooltipSuppressed()", "_tabTooltipTimer.Start();");
            AssertBefore(tick, "IsTabTooltipSuppressed()", "_toolTip1.Show(");

            Assert.IsTrue(tooltip.Contains("ClearTabTooltip();return;") && tick.Contains("ClearTabTooltip();return;"));
        }

        [TestMethod]
        public void UIPERFED207_ActualCloseReceiptStillControlsExactPageAndBackupCleanup()
        {
            var host = Compact(BlockBody(MainSource(), "private bool TryCloseTabPage("));
            var direct = DirectClose();

            AssertBefore(host, "varbackupIdentity=tabPage.AccessibleName;", "TryDispatchQueryTabClose(query,tabIdentity)");
            AssertBefore(host, "TryDispatchQueryTabClose(query,tabIdentity)", "!ReferenceEquals(tabPage.Control,query)");
            AssertBefore(host, "RemoveClosedTabPage(tabPage);", "query.CleanupEditorBackup(backupIdentity);");

            Assert.IsTrue(direct.Contains("returndidClose||IsDisposed;"));
            Assert.IsTrue(direct.Contains("finally{FormClosed-=onClosed;}"));
        }

        [TestMethod]
        public void UIPERFED208_ReplacementAndShutdownBoundariesRemainUnchanged()
        {
            var batch = CloseBatch();
            var shutdown = Compact(BlockBody(MainSource(), "private bool CloseTabBeforeCloseApplication()"));

            Assert.IsTrue(batch.Contains("foreach(vartargetPageintargets.Reverse())"));
            Assert.IsTrue(BlockBody(batch, "if(!TryCloseTabPage(targetPage))").Contains("returnfalse;"));
            Assert.IsTrue(batch.Contains("if(completed&&restoreEmptyEditor&&!tabControl1.TabPages.Cast<TabPage>().Any(tabPage=>tabPage.ControlisQueryForm))"));
            Assert.AreEqual(1, Regex.Matches(batch, @"CreateNewTab\(").Count);
            Assert.IsTrue(shutdown.Contains("returnCloseTabPages(targets,false);"));

            AssertBefore(batch, "CreateNewTab(", "UpdateTabList();");
            AssertBefore(batch, "UpdateTabList();", "RequestSelectedFileWatchCheck();");
        }

        [TestMethod]
        public void UIPERFED209_DirtySaveDiscardCancelAndEligibilityStillPrecedeActualClose()
        {
            var close = DirectClose();
            var dirty = BlockBody(close, "if(IsEditorDirty)");

            Assert.IsTrue(dirty.Contains("MessageBoxButtons.YesNoCancel"));
            Assert.IsTrue(BlockBody(dirty, "if(!Save())").Contains("returnfalse;"));
            Assert.IsTrue(Regex.IsMatch(dirty, @"default:\{?returnfalse;\}?"));
            Assert.IsTrue(close.Contains("if(_isClosingFromTabHost||!CanCloseFromTabHost(expectedTabIdentity))"));

            var recheck = close.LastIndexOf("if(!CanCloseFromTabHost(expectedTabIdentity))", StringComparison.Ordinal);

            Assert.IsTrue(recheck >= 0 && recheck < close.IndexOf("Close();", StringComparison.Ordinal));
            Assert.IsFalse(Regex.IsMatch(close, @"Application\.DoEvents\(|Thread\.Sleep\(|Task\.Run\("));
        }
    }
}
