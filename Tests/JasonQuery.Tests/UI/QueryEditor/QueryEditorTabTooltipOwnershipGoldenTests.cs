using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Actual WinForms ToolTip display and hit-testing require VM verification.
    [TestClass]
    [TestCategory("UIPERFED2D1")]
    public sealed class QueryEditorTabTooltipOwnershipGoldenTests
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
        public void UIPERFED2D101_MouseMovePublishesOnlyTheActualHitTab()
        {
            var move = CompactBody(MainSource(), "private void tabControl1_MouseMove(");

            Assert.IsTrue(Regex.IsMatch(move, @"if\(!tabControl1\.TabsAreaRect\.Contains\(\w+\)\)\{ClearTabTooltip\(\);return;\}"), "Exclude the editor and non-tab areas.");
            Assert.IsTrue(move.Contains("tabControl1.TabPageFromPoint("), "Reuse MagicLibrary's existing hit test; it excludes close and scroll buttons.");
            Assert.IsTrue(move.Contains("newPoint(e.X,e.Y)") || move.Contains("e.Location"), "Use the mouse event's coordinates in the tab host.");
            Assert.IsTrue(Regex.IsMatch(move, @"if\(\w+==null\)\{ClearTabTooltip\(\);return;\}"), "An empty hit must not leave an earlier tooltip.");
            Assert.IsTrue(Regex.IsMatch(move, @"var(\w+)=tabControl1\.TabPageFromPoint\([^)]*\);[\s\S]*UpdateTabTooltip\(\1\);"), "Use the exact returned TabPage, not selected tab or title matching.");
            Assert.IsFalse(move.Contains("SelectedTab") || move.Contains("GetTabRect("));
        }

        [TestMethod]
        public void UIPERFED2D102_SelectionChangeInvalidatesTooltipAndRetainsFileWatch()
        {
            var selection = CompactBody(MainSource(), "private void tabControl1_SelectionChanged(");

            Assert.IsTrue(selection.Contains("ClearTabTooltip();"), "Selection may change tab geometry without a mouse move.");
            Assert.IsFalse(selection.Contains("UpdateTabTooltip(") || selection.Contains("ResolveTabTooltip("), "A selected tab is not evidence of the hovered tab.");
            Assert.AreEqual(1, Regex.Matches(selection, @"RequestSelectedFileWatchCheck\(\);").Count);

            AssertBefore(selection, "ClearTabTooltip();", "RequestSelectedFileWatchCheck();");
        }

        [TestMethod]
        public void UIPERFED2D103_EditorStatePublicationCannotSetTooltipFromSelection()
        {
            var state = CompactBody(MainSource(), "private void ApplyEditorTabState(");

            Assert.IsTrue(state.Contains("ReferenceEquals(tabPage.Control,source)") && state.Contains("StringComparison.Ordinal"));
            Assert.IsTrue(state.Contains("tabPage.Title=displayTitle;") && state.Contains("tabPage.Icon="));
            Assert.IsTrue(state.Contains("ClearTabTooltip();"),                "Invalidate potentially stale hover text or geometry after the editor state changes, including Save As with an unchanged title.");
            Assert.IsFalse(state.Contains("UpdateTabTooltip(") || state.Contains("ResolveTabTooltip("));

            AssertBefore(state, "tabPage.Title=displayTitle;", "ClearTabTooltip();");

            Assert.IsTrue(CompactBody(state, "if(titleChanged)").Contains("UpdateTabList();"), "Keep F8 title publication and exact editor identity.");
        }

        [TestMethod]
        public void UIPERFED2D104_LocalizationAndSpecialTabRenameInvalidateWithoutPublishingSelection()
        {
            var main = MainSource();
            var localization = CompactBody(main, "else if (newValue.StartsWith(\"ReloadLocalization`\"");
            var specialRename = CompactBody(main, "else if (MyGlobal.GlobalTemp == \"Rename4SchemaBrowser\")");

            Assert.IsTrue(localization.Contains("UpdateTabList();"));
            Assert.IsTrue(localization.Contains("ClearTabTooltip();"));
            Assert.IsFalse(localization.Contains("UpdateTabTooltip(") || localization.Contains("ResolveTabTooltip("));
            Assert.IsTrue(specialRename.Contains("theTab.Title=MyGlobal.SchemaBrowserTabName;"));
            Assert.IsTrue(specialRename.Contains("ClearTabTooltip();"), "The special form rename can also change the actual hovered header.");
        }

        [TestMethod]
        public void UIPERFED2D105_MouseLeaveAndRemovalClearTooltipAndNativeCachedText()
        {
            var main = MainSource();
            var constructor = CompactBody(main, "public MainForm()");
            var leave = CompactBody(main, "private void tabControl1_MouseLeave(");
            var remove = CompactBody(main, "private void RemoveClosedTabPage(");
            var clear = CompactBody(main, "private void ClearTabTooltip(");

            Assert.IsTrue(constructor.Contains("tabControl1.MouseLeave+=tabControl1_MouseLeave;"), "Wire in MainForm without editing the VS Designer.");
            Assert.IsTrue(leave.Contains("ClearTabTooltip();"));

            AssertBefore(remove, "ClearTabTooltip();", "tabPage.Dispose();");

            AssertBefore(clear, "_hoveredTooltipPage=null;", "_toolTip1.Hide(tabControl1)");
            AssertBefore(clear, "_tabToolTip=string.Empty;", "_toolTip1.Hide(tabControl1)");
            AssertBefore(clear, "_tabTooltipTimer.Stop();", "_toolTip1.Hide(tabControl1)");

            Assert.IsFalse(clear.Contains("_toolTip1.SetToolTip("), "No automatic host registration; cancel pending and shown tooltips.");
            Assert.IsFalse(clear.Contains("UpdateTabTooltip("), "Clearing must work during a busy scope.");
        }

        [TestMethod]
        public void UIPERFED2D106_OpeningAndClosingVisualScopesSuppressStaleTooltip()
        {
            var main = MainSource();
            var opening = Body(main, "private sealed class FileOpeningVisualScope");
            var begin = CompactBody(opening, "internal FileOpeningVisualScope(");
            var update = CompactBody(main, "private void UpdateTabTooltip(");
            var tick = CompactBody(main, "private void ShowPendingTabTooltip(");
            var suppressed = CompactBody(main, "private bool IsTabTooltipSuppressed()");

            Assert.IsTrue(begin.Contains("owner.ClearTabTooltip();"), "Hide and clear any preexisting tooltip when entering an opening scope.");

            AssertBefore(begin, "owner._deferFileOpeningPaint=true;", "owner.ClearTabTooltip();");

            Assert.IsTrue(suppressed.Contains("_deferFileOpeningPaint") && suppressed.Contains("_queryEditorCloseVisualScope?.IsActive==true"), "Suppress nonempty tooltip publication during both opening and closing visual transitions.");

            AssertBefore(update, "IsTabTooltipSuppressed()", "_tabTooltipTimer.Start();");
            AssertBefore(tick, "IsTabTooltipSuppressed()", "_toolTip1.Show(");

            Assert.IsTrue(update.Contains("ClearTabTooltip();return;") && tick.Contains("ClearTabTooltip();return;"));
            Assert.IsFalse(CompactBody(opening, "public void Dispose()").Contains("UpdateTabTooltip("), "Never re-publish stale text on scope exit. A new mouse hit is required.");
        }

        [TestMethod]
        public void UIPERFED2D107_NonemptyTooltipPublicationHasOneMouseMoveOwner()
        {
            var main = MainSource();
            var move = CompactBody(main, "private void tabControl1_MouseMove(");

            Assert.AreEqual(1, Regex.Matches(move, @"UpdateTabTooltip\(").Count);
            Assert.AreEqual(2, Regex.Matches(main, @"\bUpdateTabTooltip\s*\(").Count, "Only the method declaration and the single mouse-hit publishing call may remain in MainForm.cs.");
        }

        [TestMethod]
        public void UIPERFED2D108_ExistingSavedPathDirtyPrefixAndSpecialTitleProjectionRemain()
        {
            var resolve = CompactBody(MainSource(), "private static string ResolveTabTooltip(");

            Assert.IsTrue(resolve.Contains("if(tabPage==null){returnstring.Empty;}"));
            Assert.IsTrue(resolve.Contains("tabPage.ControlisQueryFormquery&&query.HasSavedFile"));
            Assert.IsTrue(resolve.Contains("tabPage.Title.StartsWith(\"*\",StringComparison.Ordinal)?\"*\":string.Empty"));
            Assert.IsTrue(resolve.Contains("return$\"{dirtyPrefix}{query.SavedFilePath}\";"));
            Assert.IsTrue(resolve.Contains("returntabPage.Title;"));
            Assert.IsFalse(resolve.Contains("SelectedTab") || resolve.Contains("AccessibleName"));
        }
    }
}
