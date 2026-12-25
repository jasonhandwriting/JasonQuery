using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards for one-shot tab-header hover. Native popup and cursor stability require VM verification.
    [TestClass]
    [TestCategory("UIPERFED2F3")]
    public sealed class QueryEditorTabTooltipStabilityGoldenTests
    {
        private static string MainSource()
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", "MainForm.cs");

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("MainForm.cs not found.");
            return string.Empty;
        }

        private static string Body(string source, string anchor)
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

        private static string CompactBody(string source, string anchor)
        {
            return Compact(Body(source, anchor));
        }

        private static void AssertBefore(string source, string first, string second)
        {
            var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
            var secondIndex = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(firstIndex >= 0 && secondIndex > firstIndex, first + " must precede " + second);
        }

        [TestMethod]
        public void UIPERFED2F301_TabTooltipUsesOneExplicitPopupOwnerWithoutAutomaticHostRegistration()
        {
            var main = MainSource();
            var compact = Compact(main);

            Assert.IsFalse(compact.Contains("_toolTip1.SetToolTip("), "Do not register and unregister an automatic tooltip for the entire Magic tab host.");

            var tick = CompactBody(main, "private void ShowPendingTabTooltip(");

            Assert.AreEqual(1, Regex.Matches(compact, @"_toolTip1\.Show\(").Count);
            Assert.IsTrue(tick.Contains("_toolTip1.Show("), "Only the delayed, revalidated hover may display the tooltip.");
            Assert.IsFalse(compact.Contains("_toolTip1.AutoPopDelay=0;"), "Do not disable the finite display duration during special-tab creation.");
        }

        [TestMethod]
        public void UIPERFED2F302_HoverIdentityAndTextDoNotRestartTheDwellForTheSameTab()
        {
            var main = MainSource();
            var move = CompactBody(main, "private void tabControl1_MouseMove(");
            var update = CompactBody(main, "private void UpdateTabTooltip(");

            Assert.IsTrue(Regex.IsMatch(move, @"var(\w+)=tabControl1\.TabPageFromPoint\([^)]*\);[\s\S]*UpdateTabTooltip\(\1\);"), "The candidate is the actual hit TabPage, not merely its text or the selected tab.");
            Assert.IsTrue(update.Contains("ResolveTabTooltip(hoveredPage)"));
            Assert.IsTrue(Regex.IsMatch(update, @"if\(ReferenceEquals\(_hoveredTooltipPage,hoveredPage\)&&string\.Equals\(_tabToolTip,tooltip,StringComparison\.Ordinal\)\)\{return;\}"), "Repeated movement over the same page/text must neither postpone a pending popup nor re-show an expired popup.");
            Assert.IsTrue(update.Contains("ClearTabTooltip();_hoveredTooltipPage=hoveredPage;"), "Cancel the prior pending/visible popup before recording a different hit.");

            AssertBefore(update, "_tabToolTip=tooltip;", "_tabTooltipTimer.Start();");
        }

        [TestMethod]
        public void UIPERFED2F303_HoverDelayIsOneShotAndComponentsOwnBothResources()
        {
            var main = MainSource();
            var constructor = CompactBody(main, "public MainForm()");
            var update = CompactBody(main, "private void UpdateTabTooltip(");

            Assert.IsTrue(constructor.Contains("_toolTip1=newToolTip(components);"), "Use MainForm's existing component container for native tooltip disposal.");
            Assert.IsTrue(constructor.Contains("_tabTooltipTimer=newSystem.Windows.Forms.Timer(components);"));
            Assert.IsTrue(constructor.Contains("_tabTooltipTimer.Tick+=ShowPendingTabTooltip;"));
            Assert.IsTrue(update.Contains("_tabTooltipTimer.Interval=_toolTip1.InitialDelay;"));
            Assert.AreEqual(1, Regex.Matches(Compact(main), @"_tabTooltipTimer\.Start\(\)").Count, "The timer is only armed on a fresh hover candidate, not on a repeating tick.");

            var tick = CompactBody(main, "private void ShowPendingTabTooltip(");

            Assert.IsTrue(tick.StartsWith("{_tabTooltipTimer.Stop();", StringComparison.Ordinal), "Stop the timer before any UI or hit-test work.");
            Assert.IsFalse(tick.Contains("_tabTooltipTimer.Start(") || tick.Contains("UpdateTabTooltip("));
        }

        [TestMethod]
        public void UIPERFED2F304_DelayedPopupRevalidatesLiveHostCurrentHitAndCurrentText()
        {
            var main = MainSource();
            var guard = CompactBody(main, "private bool IsTabTooltipSuppressed()");
            var tick = CompactBody(main, "private void ShowPendingTabTooltip(");
            var update = CompactBody(main, "private void UpdateTabTooltip(");

            foreach (var required in new[]
            {
                "_deferFileOpeningPaint", "_queryEditorCloseVisualScope?.IsActive==true",
                "Application.UseWaitCursor", "_isClosingApplication", "IsDisposed", "Disposing",
                "tabControl1.IsDisposed", "tabControl1.Disposing", "!tabControl1.IsHandleCreated",
                "!tabControl1.Visible", "!ContainsFocus", "Control.MouseButtons!=MouseButtons.None"
            })
            {
                Assert.IsTrue(guard.Contains(required), "Missing hover suppression: " + required);
            }

            Assert.IsTrue(update.Contains("IsTabTooltipSuppressed()"));

            AssertBefore(tick, "IsTabTooltipSuppressed()", "tabControl1.PointToClient(Cursor.Position)");

            Assert.IsTrue(tick.Contains("varhoveredPage=_hoveredTooltipPage;") && tick.Contains("!ContainsTabPage(hoveredPage)"), "The captured page must still be owned by the host.");
            Assert.IsTrue(tick.Contains("tabControl1.TabsAreaRect.Contains(mousePosition)"));
            Assert.IsTrue(tick.Contains("!ReferenceEquals(hoveredPage,tabControl1.TabPageFromPoint(mousePosition))") || tick.Contains("!ReferenceEquals(tabControl1.TabPageFromPoint(mousePosition),hoveredPage)"));
            Assert.IsTrue(tick.Contains("!string.Equals(_tabToolTip,ResolveTabTooltip(hoveredPage),StringComparison.Ordinal)") || tick.Contains("!string.Equals(ResolveTabTooltip(hoveredPage),_tabToolTip,StringComparison.Ordinal)"), "Never publish a stale text snapshot after Save As, Rename or removal.");

            AssertBefore(tick, "tabControl1.TabPageFromPoint(mousePosition)", "_toolTip1.Show(");
            AssertBefore(tick, "ResolveTabTooltip(", "_toolTip1.Show(");

            Assert.IsTrue(tick.Contains("ClearTabTooltip();return;"));
        }

        [TestMethod]
        public void UIPERFED2F305_PopupIsAnchoredBelowTheHeaderWithoutCursorOrPaintMutation()
        {
            var main = MainSource();
            var tick = CompactBody(main, "private void ShowPendingTabTooltip(");

            Assert.IsTrue(tick.Contains("newPoint(mousePosition.X,tabControl1.TabsAreaRect.Bottom+2)"), "Keep the shown tooltip away from the live tab-header pointer.");
            Assert.IsTrue(Regex.IsMatch(tick, @"_toolTip1\.Show\(_tabToolTip,tabControl1,\w+,_toolTip1\.AutoPopDelay\)"), "Show explicitly for the existing finite display duration.");

            foreach (var anchor in new[]
            {
                "private void tabControl1_MouseMove(", "private void UpdateTabTooltip(",
                "private void ShowPendingTabTooltip(", "private void ClearTabTooltip("
            })
            {
                var body = CompactBody(main, anchor);

                Assert.IsFalse(Regex.IsMatch(body, @"(?:\bCursor(?:\.Current)?|\bUseWaitCursor)=(?!=)|Application\.DoEvents\(|Thread\.Sleep\(|\.Refresh\(|\.Update\("), "Hover must not force cursor state, pump messages or repaint the editor: " + anchor);
            }
        }

        [TestMethod]
        public void UIPERFED2F306_ClearCancelsPendingAndActiveHoverBeforeUiTransitions()
        {
            var main = MainSource();
            var constructor = CompactBody(main, "public MainForm()");
            var clear = CompactBody(main, "private void ClearTabTooltip(");
            var down = CompactBody(main, "private void tabControl1_MouseDown(");
            var leave = CompactBody(main, "private void tabControl1_MouseLeave(");
            var remove = CompactBody(main, "private void RemoveClosedTabPage(");

            Assert.IsTrue(Regex.IsMatch(constructor, @"Deactivate\+=\([^)]*\)=>ClearTabTooltip\(\);") && Regex.IsMatch(constructor, @"tabControl1\.HandleDestroyed\+=\([^)]*\)=>ClearTabTooltip\(\);") && Regex.IsMatch(constructor, @"tabControl1\.VisibleChanged\+=\([^)]*\)=>\{if\(!tabControl1.Visible\)\{ClearTabTooltip\(\);\}\};"), "Cancel hover when the host loses activation, visibility or its native handle.");
            Assert.IsTrue(down.StartsWith("{ClearTabTooltip();", StringComparison.Ordinal));
            Assert.IsTrue(leave.Contains("ClearTabTooltip();"));

            AssertBefore(remove, "ClearTabTooltip();", "tabPage.Dispose();");
            AssertBefore(clear, "_hoveredTooltipPage=null;", "_toolTip1.Hide(tabControl1)");
            AssertBefore(clear, "_tabToolTip=string.Empty;", "_toolTip1.Hide(tabControl1)");
            AssertBefore(clear, "_tabTooltipTimer.Stop();", "_toolTip1.Hide(tabControl1)");

            Assert.IsFalse(clear.Contains("_toolTip1.SetToolTip("));
        }

        [TestMethod]
        public void UIPERFED2F307_UnchangedEditorProjectionDoesNotCancelTheUnrelatedOrSameHover()
        {
            var state = CompactBody(MainSource(), "private void ApplyEditorTabState(");

            Assert.IsTrue(Regex.IsMatch(state, @"if\(titleChanged\|\|\(ReferenceEquals\(_hoveredTooltipPage,tabPage\)&&!string\.Equals\(_tabToolTip,tooltip,StringComparison\.Ordinal\)\)\)\{ClearTabTooltip\(\);\}"), "Invalidate only for changed title geometry, or changed tooltip of the exact hovered page (including same-title Save As).");
            Assert.AreEqual(1, Regex.Matches(state, @"ClearTabTooltip\(\);").Count);
            Assert.IsFalse(state.Contains("UpdateTabTooltip(") || state.Contains("_toolTip1.Show("), "Editor-state publication must not become a second hover owner.");
            Assert.IsTrue(state.Contains("ReferenceEquals(tabPage.Control,source)"));
            Assert.IsTrue(CompactBody(state, "if(titleChanged)").Contains("UpdateTabList();"));
        }

        [TestMethod]
        public void UIPERFED2F308_SelectionFileWatchAndVisualTransitionInvalidationRemainIntact()
        {
            var main = MainSource();
            var selection = CompactBody(main, "private void tabControl1_SelectionChanged(");
            var opening = Body(main, "private sealed class FileOpeningVisualScope");
            var start = CompactBody(opening, "internal FileOpeningVisualScope(");
            var finish = CompactBody(opening, "public void Dispose()");

            AssertBefore(selection, "ClearTabTooltip();", "RequestSelectedFileWatchCheck();");

            Assert.AreEqual(1, Regex.Matches(selection, @"RequestSelectedFileWatchCheck\(\);").Count);
            Assert.IsFalse(selection.Contains("UpdateTabTooltip(") || selection.Contains("_toolTip1.Show("));

            AssertBefore(start, "owner._deferFileOpeningPaint=true;", "owner.ClearTabTooltip();");

            Assert.IsFalse(finish.Contains("UpdateTabTooltip(") || finish.Contains("_toolTip1.Show("));
        }

        [TestMethod]
        public void UIPERFED2F309_ExistingSavedPathDirtyPrefixAndSpecialTabTooltipRemain()
        {
            var resolve = CompactBody(MainSource(), "private static string ResolveTabTooltip(");

            Assert.IsTrue(resolve.Contains("if(tabPage==null){returnstring.Empty;}"));
            Assert.IsTrue(resolve.Contains("tabPage.ControlisQueryFormquery&&query.HasSavedFile"));
            Assert.IsTrue(resolve.Contains("tabPage.Title.StartsWith(\"*\",StringComparison.Ordinal)?\"*\":string.Empty"));
            Assert.IsTrue(resolve.Contains("return$\"{dirtyPrefix}{query.SavedFilePath}\";"));
            Assert.IsTrue(resolve.Contains("returntabPage.Title;"));
            Assert.IsFalse(resolve.Contains("SelectedTab") || resolve.Contains(".Tag"));
        }
    }
}
