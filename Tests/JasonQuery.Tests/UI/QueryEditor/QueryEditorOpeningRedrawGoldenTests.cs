using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Native window rendering and modal prompts require VM verification.
    [TestClass]
    [TestCategory("UIPERFED2D2")]
    public sealed class QueryEditorOpeningRedrawGoldenTests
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

        private static string MainSource()
        {
            return FormSource("MainForm.cs");
        }

        [TestMethod]
        public void UIPERFED2D201_FileSelectionOwnsOneNativeScopeThroughBatchCompletion()
        {
            var body = CompactBody(MainSource(), "private void OpenFileSelection(");

            AssertBefore(body, "usingvaropeningVisualScope=newFileOpeningVisualScope(this);", "usingvaropeningRedrawScope=BeginFileOpeningRedraw();");
            AssertBefore(body, "usingvaropeningRedrawScope=BeginFileOpeningRedraw();", "foreach(");

            Assert.AreEqual(1, Regex.Matches(body, @"BeginFileOpeningRedraw\(").Count, "The outer batch, not every file, owns native redraw.");

            AssertBefore(body, "CreateNewTab(functionName,CheckTabNameExist(),fileName,fileCompleted:batch.Register(),deferBinaryWarning:", "batch.FinishRegistration();");

            Assert.IsTrue(body.Contains("finally{batch.FinishRegistration();}"));
        }

        [TestMethod]
        public void UIPERFED2D202_StandaloneQueryOpeningUsesBoundedScopeAndRecoveryStartsAfterConsent()
        {
            var main = MainSource();
            var create = CompactBody(main, "private void CreateNewTab(");
            var classify = CompactBody(main, "private static bool IsQueryEditorOpeningFunction(");

            Assert.IsTrue(create.Contains("IsQueryEditorOpeningFunction(functionName)"));
            Assert.IsTrue(create.Contains("newFileOpeningVisualScope(this,opensFile)") && create.Contains("!_deferFileOpeningPaint") && create.Contains("!_isClosingTabPages") && create.Contains("!_isClosingApplication"), "Single editor opening may enter the existing busy/defer scope, but not over an existing close or opening.");

            AssertBefore(create, "usingvaropeningRedrawScope=", "CreateNewTabCore(");

            Assert.IsTrue(create.Contains("usingvaropeningRedrawScope=isQueryEditor?BeginFileOpeningRedraw():null;"));

            AssertBefore(create, "CreateNewTabCore(", "query.ReleaseHostFileOpen();");

            foreach (var kind in new[] { "Query", "Query1", "Query2", "Query3", "SQLEditor" })
            {
                Assert.IsTrue(classify.Contains("\"" + kind + "\""), kind);
            }

            Assert.IsFalse(Regex.IsMatch(classify, @"SchemaBrowser|Options|SqlHistory|CreateTable"));

            var connection = CompactBody(main, "private bool LoadConnectionForm()");
            var askStart = connection.IndexOf("AppConfigHelper.AskBeforeOpenUnsavedFiles", StringComparison.Ordinal);

            Assert.IsTrue(askStart >= 0);

            var recovery = connection.Substring(askStart);
            var restored = Body(recovery, "if(result)");

            AssertBefore(recovery, "MessageBox.Show(", "usingvarrestoreRedrawScope=BeginFileOpeningRedraw();");
            AssertBefore(restored, "usingvarrestoreRedrawScope=BeginFileOpeningRedraw();", "foreach(");

            Assert.IsTrue(restored.Contains("CreateNewTab(\"Query3\","));
        }

        [TestMethod]
        public void UIPERFED2D203_OpeningNativeEntryRequiresExclusiveLiveVisibleTabHost()
        {
            var main = MainSource();
            var entry = CompactBody(main, "private FileOpeningRedrawScope BeginFileOpeningRedraw(");
            var scope = Body(main, "private sealed class FileOpeningRedrawScope");
            var begin = CompactBody(scope, "internal void TryBegin(");

            Assert.IsTrue(entry.Contains("_fileOpeningRedrawScope!=null") && entry.Contains("_queryEditorCloseVisualScope!=null") && entry.Contains("_isClosingTabPages") && entry.Contains("_isClosingApplication") && entry.Contains("IsDisposed") && entry.Contains("Disposing"), "A nested request or ordinary close cannot acquire a second native scope.");

            AssertBefore(entry, "_fileOpeningRedrawScope=scope;", "scope.TryBegin();");

            Assert.IsTrue(begin.Contains("_owner.tabControl1") && begin.Contains("IsHandleCreated") && begin.Contains("Visible") && begin.Contains("IsDisposed") && begin.Contains("Disposing"), "Do not create a handle or suspend an invisible/disposed host.");

            AssertBefore(begin, "IsHandleCreated", "host.Handle");
            AssertBefore(begin, "_redrawHandle=handle;", "SendRedrawMessage(_redrawHandle,SetRedrawMessage,IntPtr.Zero,IntPtr.Zero)");

            Assert.IsFalse(Regex.IsMatch(begin, @"Application\.DoEvents\(|Thread\.Sleep\(|Task\.Run\(|LockWindowUpdate\(|\.Visible=false;|\.Enabled=false;"));
        }

        [TestMethod]
        public void UIPERFED2D204_NativeRestoreIsIdempotentOriginalHandleOnlyAndAlwaysReleasesOwner()
        {
            var scope = Body(MainSource(), "private sealed class FileOpeningRedrawScope");
            var begin = CompactBody(scope, "internal void TryBegin(");
            var resume = CompactBody(scope, "internal void ResumeRedraw(");
            var dispose = CompactBody(scope, "public void Dispose()");

            Assert.IsTrue(resume.Contains("varhandle=_redrawHandle;") && resume.Contains("_redrawHandle=IntPtr.Zero;"));
            Assert.IsTrue(resume.Contains("handle==IntPtr.Zero") && resume.Contains("IsHandleCreated") && resume.Contains("host.Handle==handle") && resume.Contains("IsDisposed") && resume.Contains("Disposing"));

            AssertBefore(resume, "_redrawHandle=IntPtr.Zero;", "SendRedrawMessage(handle,SetRedrawMessage,newIntPtr(1),IntPtr.Zero)");

            Assert.IsFalse(resume.Contains("host.Visible"), "WM_SETREDRAW can hide a native window; do not gate restoration on visibility.");
            Assert.IsTrue(resume.Contains("if(invalidate)") && resume.Contains("host.Invalidate(true);"), "Queue repaint on the prompt fallback; the existing managed scope handles normal completion.");
            Assert.IsTrue(begin.Contains("ResumeRedraw(true);"), "Restore any partial setup on error.");
            Assert.IsTrue(dispose.Contains("ResumeRedraw(false);") && dispose.Contains("finally{") && dispose.Contains("ReferenceEquals(_owner._fileOpeningRedrawScope,this)") && dispose.Contains("_owner._fileOpeningRedrawScope=null;"));
            Assert.IsFalse(Regex.IsMatch(resume + dispose, @"\.Update\(\)|\.Refresh\(\)|Application\.DoEvents\(|RedrawUpdateNow"));
        }

        [TestMethod]
        public void UIPERFED2D205_FilePromptsAndEditorErrorReleaseRedrawBeforeModalWait()
        {
            var files = FormSource("QueryForm.FileLoad.cs");
            var query = FormSource("QueryForm.cs");

            const string release = "DatabaseSwitchHost?.ReleaseFileOpeningRedrawForDialog();";

            AssertBefore(CompactBody(files, "private static bool ConfirmOpenLargeFile("), "host?.ReleaseFileOpeningRedrawForDialog();", "MessageBox.Show(");
            AssertBefore(CompactBody(files, "private void ShowOpenFileNotFoundMessage("), release, "MessageBox.Show(");
            AssertBefore(CompactBody(files, "internal static void ShowBinaryFileOpenFailedMessageForHost("), "host?.ReleaseFileOpeningRedrawForDialog();", "MessageBox.Show(");

            Assert.IsTrue(CompactBody(files, "private void ShowBinaryFileOpenFailedMessage(").Contains("ShowBinaryFileOpenFailedMessageForHost(DatabaseSwitchHost,fileName,binaryFileType);"));

            var pending = CompactBody(query, "private bool CompletePendingFileOpen()");
            var missing = Body(pending, "if(!File.Exists(fileName))");

            AssertBefore(missing, release, "MessageBox.Show(");
            AssertBefore(CompactBody(query, "private void ShowExceptionMessage("), release, "ExceptionDialogService.Show(");
        }

        [TestMethod]
        public void UIPERFED2D206_HostCreationAndBatchErrorsAlsoReleaseRedrawBeforeDialogs()
        {
            var main = MainSource();
            var create = CompactBody(main, "private TabPage CreateNewTabCore(");
            var batch = CompactBody(main, "private void OpenFileSelection(");
            var creationError = Body(create, "catch(Exceptionex)");
            var batchError = Body(batch, "catch(Exceptionex)");

            AssertBefore(creationError, "ReleaseFileOpeningRedrawForDialog();", "MessageBox.Show(");
            AssertBefore(batchError, "ReleaseFileOpeningRedrawForDialog();", "ExceptionDialogService.Show(");
        }

        [TestMethod]
        public void UIPERFED2D207_PromptFallbackNeverReacquiresAndCloseCannotDoubleOwnRedraw()
        {
            var main = MainSource();
            var release = CompactBody(main, "internal void ReleaseFileOpeningRedrawForDialog(");
            var scope = Body(main, "private sealed class FileOpeningRedrawScope");
            var resume = CompactBody(scope, "internal void ResumeRedraw(");
            var closeScope = Body(main, "private sealed class QueryEditorCloseVisualScope");
            var closeBegin = CompactBody(closeScope, "internal void TryBegin(");

            Assert.IsTrue(release.Contains("_fileOpeningRedrawScope?.ResumeRedraw(true);"));
            Assert.IsFalse(Regex.IsMatch(release + resume, @"BeginFileOpeningRedraw\(|TryBegin\(|_fileOpeningRedrawScope=null;"), "Keep the outer owner until disposal even when a prompt permanently releases native redraw for that batch.");
            Assert.IsTrue(closeBegin.Contains("_owner._fileOpeningRedrawScope?.IsRedrawSuspended==true"), "A nested close must not acquire the native tab host a second time.");
        }

        [TestMethod]
        public void UIPERFED2D208_ExistingFileOpeningReceiptAndBackupSafetyArePreserved()
        {
            var main = MainSource();
            var query = FormSource("QueryForm.cs");
            var files = FormSource("QueryForm.FileLoad.cs");
            var create = CompactBody(main, "private void CreateNewTab(");
            var pending = CompactBody(query, "private bool CompletePendingFileOpen()");
            var load = CompactBody(files, "private bool LoadFile(string fileName, out bool isLargeFile, out bool wasCancelled)");

            AssertBefore(create, "CreateNewTabCore(", "query.ReleaseHostFileOpen();");
            AssertBefore(pending, "preloadedFile!=null?ApplyPreparedHostFile(fileName,preloadedFile):LoadFile(fileName,outisLargeFile)", "if(!isLoaded)");
            AssertBefore(pending, "if(!isLoaded)", "CleanupEditorBackup(AccessibleName);");

            var rejected = CompactBody(pending, "if(!isLoaded)");

            Assert.IsTrue(rejected.Contains("returnfalse;") && !rejected.Contains("CleanupEditorBackup("));

            AssertBefore(pending, "CleanupEditorBackup(AccessibleName);", "QueryEditorTabState.CreateOpenedFile(fileName);");
            AssertBefore(pending, "QueryEditorTabState.CreateOpenedFile(fileName);", "editor.EmptyUndoBuffer();");

            Assert.IsTrue(pending.Contains("finally{AccessibleDefaultActionDescription=string.Empty;_isProcessingPendingFile=false;FinishPendingFileOpen(openedFile);}"));

            AssertBefore(load, "if(!TryConfirmOpenLargeFile(fileName,outisLargeFile))", "TextFileLoadHelper.Load(");
            AssertBefore(load, "if(!loadResult.IsSuccess)", "ApplyLoadedFileText(loadResult.Text);");

            Assert.IsTrue(load.Contains("wasCancelled=true;returnfalse;") && load.Contains("Application.UseWaitCursor=previousUseWaitCursor;"));

            var backup = CompactBody(FormSource("QueryForm.FileBackup.cs"), "private void RestoreBackupFileIfNeeded()");

            AssertBefore(backup, "if(!LoadFile(backupFileName,out_))", "ApplyRestoredBackupFileState();");
            AssertBefore(backup, "MarkRestoredBackupAsModifiedIfNeeded();", "TryRememberRestoredBackupPersistence();");
        }

        [TestMethod]
        public void UIPERFED2D209_ExistingManagedAndCloseRestoreAndEditorLayoutRemainIntact()
        {
            var main = MainSource();
            var opening = Body(main, "private sealed class FileOpeningVisualScope");
            var close = Body(main, "private sealed class QueryEditorCloseVisualScope");
            var restore = CompactBody(opening, "public void Dispose()");
            var closeRestore = CompactBody(close, "public void Dispose()");
            var layout = CompactBody(FormSource("QueryForm.cs"), "private void ShowMainContentAfterOpening()");

            Assert.IsTrue(restore.Contains("_owner._deferFileOpeningPaint=_previousDeferOpeningPaint;") && restore.Contains("Application.UseWaitCursor=_previousUseWaitCursor;") && restore.Contains("Cursor.Current=_previousCursor;") && restore.Contains("_owner.tabControl1.Invalidate(true);"));

            AssertBefore(closeRestore, "SendRedrawMessage(_redrawHandle,SetRedrawMessage,newIntPtr(1),IntPtr.Zero)", "_openingVisualScope?.Dispose();");

            Assert.IsTrue(layout.Contains("splitContainer3.Visible=true;") && layout.Contains("LoadSplitterData(\"U/D\");") && layout.Contains("if(!DeferOpeningPaint){splitContainer3.Update();}"));

            AssertBefore(layout, "ApplyEditorPanelLayout();", "_isMainContentShown=true;");
        }
    }
}
