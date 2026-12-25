using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Cursor visibility and actual repaint behavior require GUI evidence.
    [TestClass]
    [TestCategory("UIPERFD2")]
    public sealed class QueryEditorBatchOpeningVisualGoldenTests
    {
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

        [TestMethod]
        public void UIPERFD201_FileSelectionOwnsOneVisualScopeThroughBatchCompletion()
        {
            var body = Compact(BlockBody(FormSource("MainForm.cs"), "private void OpenFileSelection("));

            const string scope = "usingvaropeningVisualScope=newFileOpeningVisualScope(this);";

            AssertBefore(body, "paths.Count==0", scope);
            AssertBefore(body, scope, "CreateRecentFileOpeningBatch()");
            AssertBefore(body, scope, "CreateNewTab(");

            Assert.IsTrue(body.Contains("batch.FinishRegistration();"));
        }

        [TestMethod]
        public void UIPERFD202_StartupOwnsVisualScopeAfterConnectionDialog()
        {
            var body = Compact(BlockBody(FormSource("MainForm.cs"), "private bool LoadConnectionForm()"));

            const string scope = "usingvaropeningVisualScope=newFileOpeningVisualScope(this);";

            AssertBefore(body, "form.ShowDialog()", scope);
            AssertBefore(body, scope, "_queryEditorOpeningSettings=null;");
            AssertBefore(body, scope, "CreateNewTab(\"Query\",");
            AssertBefore(body, scope, "CreateNewTab(\"Query3\",");

            Assert.IsFalse(body.Contains("Application.UseWaitCursor=false;"), "Do not clear an enclosing busy state unconditionally at the end of startup.");
        }

        [TestMethod]
        public void UIPERFD203_IndividualFileLoadRestoresItsIncomingBusyState()
        {
            var body = Compact(BlockBody(FormSource("QueryForm.FileLoad.cs"), "private bool LoadFile(string fileName, out bool isLargeFile, out bool wasCancelled)"));

            AssertBefore(body, "varpreviousUseWaitCursor=Application.UseWaitCursor;", "try{");
            AssertBefore(body, "Application.UseWaitCursor=true;", "TextFileLoadHelper.Load(");

            Assert.IsTrue(body.Contains("finally{Application.UseWaitCursor=previousUseWaitCursor;}"), "Success, cancellation, missing files and other failures must not clear a host-owned busy cursor.");
        }

        [TestMethod]
        public void UIPERFD204_HostDefersOnlyImmediateOpeningPaintForBatchEditors()
        {
            var create = Compact(BlockBody(FormSource("MainForm.cs"), "private TabPage CreateNewTabCore("));
            var show = BlockBody(FormSource("QueryForm.cs"), "private void ShowMainContentAfterOpening()");

            Assert.IsTrue(create.Contains("DeferOpeningPaint=_deferFileOpeningPaint"), "Assign the host's opening paint policy before adding the new QueryForm to MagicLibrary.");
            Assert.IsTrue(Regex.IsMatch(show, @"if\s*\(\s*!DeferOpeningPaint\s*\)\s*\{\s*splitContainer3\.Update\(\)\s*;\s*\}"), "Keep the existing immediate Update for ordinary editor creation; defer it for a batch.");
            Assert.IsTrue(Regex.Matches(show, @"\bsplitContainer3\s*\.\s*Update\s*\(").Count == 1);
        }

        [TestMethod]
        public void UIPERFD205_VisualScopeRestoresNestedStateAndInvalidatesOnlyOuterLiveHost()
        {
            var scope = BlockBody(FormSource("MainForm.cs"), "private sealed class FileOpeningVisualScope");
            var begin = Compact(BlockBody(scope, "internal FileOpeningVisualScope("));
            var dispose = Compact(BlockBody(scope, "public void Dispose()"));

            Assert.IsTrue(begin.Contains("_previousDeferOpeningPaint=owner._deferFileOpeningPaint;"));
            Assert.IsTrue(begin.Contains("_previousUseWaitCursor=Application.UseWaitCursor;"));
            Assert.IsTrue(begin.Contains("_previousCursor=Cursor.Current;"));
            Assert.IsTrue(begin.Contains("owner._deferFileOpeningPaint=true;"));
            Assert.IsTrue(begin.Contains("Application.UseWaitCursor=true;"));
            Assert.IsTrue(begin.Contains("Cursor.Current=Cursors.WaitCursor;"));
            Assert.IsTrue(dispose.Contains("_owner._deferFileOpeningPaint=_previousDeferOpeningPaint;"));

            AssertBefore(dispose, "finally{", "Application.UseWaitCursor=_previousUseWaitCursor;");

            Assert.IsTrue(dispose.Contains("Cursor.Current=_previousCursor;"));
            Assert.IsTrue(dispose.Contains("!_previousDeferOpeningPaint") && dispose.Contains("!_owner.IsDisposed") && dispose.Contains("!_owner.Disposing") && dispose.Contains("_owner.tabControl1.IsHandleCreated") && dispose.Contains("_owner.tabControl1.Visible"));
            Assert.IsTrue(dispose.Contains("_owner.tabControl1.Invalidate(true);"));
            Assert.IsFalse(dispose.Contains(".Update();") || dispose.Contains(".Refresh();") || dispose.Contains("Application.DoEvents("), "Request the final repaint without forcing nested paint or pumping application messages.");
        }

        [TestMethod]
        public void UIPERFD206_NormalAndDroppedFileRequestsKeepTheCommonOpeningRoute()
        {
            var main = FormSource("MainForm.cs");
            var query = FormSource("QueryForm.cs");
            var open = Compact(BlockBody(main, "private void OpenFile()"));
            var dispatch = Compact(BlockBody(main, "else if (newValue.StartsWith(\"CreateNewTab`\", StringComparison.Ordinal))"));
            var drag = Compact(BlockBody(query, "private void InitDragDropFile()"));
            var create = Compact(BlockBody(main, "private TabPage CreateNewTabCore("));

            AssertBefore(open, "of.ShowDialog()", "OpenFileSelection(of.FileNames);");

            Assert.IsTrue(dispatch.Contains("OpenFile();"));
            Assert.IsTrue(drag.Contains("OpenDroppedFiles?.Invoke(paths);"));
            Assert.IsTrue(create.Contains("OpenDroppedFiles=paths=>OpenFileSelection(paths)"));
        }

        [TestMethod]
        public void UIPERFD207_DeferringPaintMustNotSkipFormLayoutOrNormalTabSelection()
        {
            var query = FormSource("QueryForm.cs");
            var main = FormSource("MainForm.cs");
            var show = Compact(BlockBody(query, "private void ShowMainContentAfterOpening()"));
            var create = Compact(BlockBody(main, "private TabPage CreateNewTabCore("));

            AssertBefore(show, "splitContainer3.Visible=true;", "_isMainContentShown=true;");

            Assert.IsTrue(show.Contains("InitializeDefaultSelectedTabs();"));
            Assert.IsTrue(show.Contains("LoadSplitterData(\"U/D\");"));
            Assert.IsTrue(show.Contains("ApplyEditorPanelLayout();"));
            Assert.IsTrue(show.Contains("ApplyQueryResultOptionsToolbarLayout();"));
            Assert.IsFalse(show.Contains("_openingSettings=null;"), "Keep the captured splitter scope for manual persistence.");
            Assert.IsTrue(create.Contains("InitialOpeningSettings=GetQueryEditorOpeningSettings()"));
            Assert.IsTrue(show.Contains("splitContainer3.Invalidate(true);"));

            AssertBefore(create, "Selected=true,", "tabControl1.TabPages.Add(tabPage);");
        }

        [TestMethod]
        public void UIPERFD208_BatchCompletionAndBackupIdentityRemainOnExistingRoutes()
        {
            var main = FormSource("MainForm.cs");
            var query = FormSource("QueryForm.cs");
            var normal = Compact(BlockBody(main, "private void OpenFileSelection("));
            var startup = Compact(BlockBody(main, "private bool LoadConnectionForm()"));
            var create = Compact(BlockBody(main, "private void CreateNewTab("));
            var complete = Compact(BlockBody(query, "private bool CompletePendingFileOpen()"));
            var core = Compact(BlockBody(main, "private TabPage CreateNewTabCore("));

            Assert.IsTrue(normal.Contains("CreateNewTab(functionName,CheckTabNameExist(),fileName,fileCompleted:batch.Register(),deferBinaryWarning:"));
            Assert.IsTrue(core.Contains("InitialOpeningSettings=GetQueryEditorOpeningSettings()"));
            Assert.IsTrue(normal.Contains("fileCompleted:batch.Register()"));
            Assert.IsTrue(normal.Contains("batch.FinishRegistration();"));
            Assert.IsFalse(normal.Contains("Application.DoEvents(") || normal.Contains("Thread.Sleep("));
            Assert.IsTrue(startup.Contains("CreateNewTab(\"Query3\",tabTitle,fileNameBackup,fileNameSaved,backupCurrentPosition2.ToString());"));
            Assert.IsTrue(startup.Contains("startupBatch.FinishRegistration();"));
            Assert.IsTrue(create.Contains("query.ReleaseHostFileOpen();"));
            Assert.IsTrue(complete.Contains("FinishPendingFileOpen(openedFile);"));
        }
    }
}
