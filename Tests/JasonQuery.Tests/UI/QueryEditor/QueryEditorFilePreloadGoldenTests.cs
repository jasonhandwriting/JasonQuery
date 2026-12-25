using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. The modal sequence, editor rendering and native focus require GUI evidence.
    [TestClass]
    [TestCategory("UIPERFED2F2")]
    public sealed class QueryEditorFilePreloadGoldenTests
    {
        private static string FormSource(string fileName)
        {
            return SourceFile("UI", "Forms", fileName);
        }

        private static string CoreSource(string fileName)
        {
            return SourceFile("Core", "Text", fileName);
        }

        private static string SourceFile(string directory1, string directory2, string fileName)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", directory1, directory2, fileName);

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

        [TestMethod]
        public void UIPERFED2F201_ExistingOrdinaryFilesMustSucceedBeforeCreatingAnEditor()
        {
            var main = FormSource("MainForm.cs");
            var create = CompactBody(main, "private void CreateNewTab(");
            var ordinary = CompactBody(main, "private static bool IsOrdinaryFileOpeningFunction(");

            foreach (var kind in new[] { "Query", "Query1", "Query2" })
            {
                Assert.IsTrue(ordinary.Contains("\"" + kind + "\""));
            }

            Assert.IsFalse(ordinary.Contains("\"Query3\"") || ordinary.Contains("\"SQLEditor\""));

            AssertBefore(create, "IsOrdinaryFileOpeningFunction(functionName)", "QueryForm.PreloadFileForHost(");
            AssertBefore(create, "File.Exists(optional)", "QueryForm.PreloadFileForHost(");
            AssertBefore(create, "QueryForm.PreloadFileForHost(", "CreateNewTabCore(");

            var rejected = CompactBody(create, "if(preloadedFile==null||!preloadedFile.LoadResult.IsSuccess)");

            Assert.IsTrue(rejected.Contains("fileCompleted?.Invoke(null);") && rejected.Contains("return;"));
            Assert.IsFalse(rejected.Contains("CreateNewTabCore(") || rejected.Contains("CloseEmptyTab"));

            AssertBefore(create, "if(preloadedFile==null||!preloadedFile.LoadResult.IsSuccess)", "CreateNewTabCore(");
        }

        [TestMethod]
        public void UIPERFED2F202_PreloadKeepsLargeFileConsentAndReadsExactlyOnceWithoutEditorMutation()
        {
            var files = FormSource("QueryForm.FileLoad.cs");
            var preload = CompactBody(files, "internal static PreparedHostFileOpen PreloadFileForHost(");

            AssertBefore(preload, "TryConfirmOpenLargeFile", "TextFileLoadHelper.Load(");

            Assert.AreEqual(1, Regex.Matches(preload, @"TextFileLoadHelper\.Load\(").Count);
            Assert.IsTrue(preload.Contains("IsBackupFile(fileName)"), "Keep the established encoding assumption for the same path.");
            Assert.IsTrue(preload.Contains("IsLargeFile") || preload.Contains("isLargeFile"));
            Assert.IsFalse(Regex.IsMatch(preload, @"newQueryForm\(|editor\.|ApplyLoadedFileText\(|CleanupEditorBackup\(|WriteFile\(|ShowBinaryFileOpenFailedMessage"));
            Assert.IsTrue(preload.Contains("TextFileLoadHelper.Load(fileName,IsBackupFile(fileName),host.ReleaseFileOpeningRedrawForDialog)"));

            var loadHelper = CoreSource("TextFileLoadHelper.cs");
            var detector = CoreSource("TextEncode.cs");
            var read = CompactBody(loadHelper, "public static TextFileLoadResult Load(");
            var detect = CompactBody(detector, "public static string GetTextEncode(");
            var lineEndings = CompactBody(detector, "private static string DetectLineEndingStyle(");

            Assert.IsTrue(read.Contains("TextEncodingDetector.GetTextEncode(fileName,refendOfLineStyle,beforeShowError)"));
            Assert.IsTrue(detect.Contains("DetectLineEndingStyle(fileName,beforeShowError)"));

            AssertBefore(detect, "beforeShowError?.Invoke();", "MessageBox.Show(");
            AssertBefore(lineEndings, "beforeShowError?.Invoke();", "MessageBox.Show(");
        }

        [TestMethod]
        public void UIPERFED2F203_PreloadedContentIsTransferredToTheExactEditorAndConsumedOnce()
        {
            var main = FormSource("MainForm.cs");
            var query = FormSource("QueryForm.cs");
            var files = FormSource("QueryForm.FileLoad.cs");
            var create = CompactBody(main, "private void CreateNewTab(");
            var core = CompactBody(main, "private TabPage CreateNewTabCore(");
            var prepare = CompactBody(query, "internal void PrepareHostFileOpen(");
            var pending = CompactBody(query, "private bool CompletePendingFileOpen()");
            var consume = CompactBody(query, "private PreparedHostFileOpen TakePreparedHostFileOpen(");
            var apply = CompactBody(files, "private bool ApplyPreparedHostFile(");

            Assert.IsTrue(Regex.IsMatch(create, @"CreateNewTabCore\([^;]*preloadedFile[^;]*\);"));
            Assert.IsTrue(core.Contains("_queryForm.PrepareHostFileOpen(") && core.Contains("preloadedFile"));
            Assert.IsTrue(prepare.Contains("_preparedHostFile=preloadedFile;"));

            AssertBefore(consume, "varpreparedFile=_preparedHostFile;", "_preparedHostFile=null;");
            AssertBefore(consume, "_preparedHostFile=null;", "returnpreparedFile;");
            AssertBefore(pending, "TakePreparedHostFileOpen(", "ApplyPreparedHostFile(");

            var vanished = CompactBody(pending, "if(preloadedFile!=null&&!File.Exists(fileName))");

            Assert.IsTrue(vanished.Contains("ShowOpenFileNotFoundMessage(fileName);") && vanished.Contains("returnfalse;"));
            Assert.IsFalse(vanished.Contains("WriteFile("), "A vanished preloaded file is not a new-file creation request.");
            Assert.IsTrue(apply.Contains("fileName") && apply.Contains("StringComparison.OrdinalIgnoreCase") && apply.Contains("IsSuccess"), "The prepared load must match the exact requested path and must have succeeded.");

            AssertBefore(apply, "IsSuccess", "ApplyLoadedFileText(");
            AssertBefore(apply, "ApplyLoadedFileText(", "ApplyFileLoadEncodingStatus(");
            AssertBefore(apply, "ApplyLoadedFileText(", "ResetFileLoadExecutionStatus();");

            Assert.IsFalse(Regex.IsMatch(apply, @"TextFileLoadHelper\.Load\(|TryConfirmOpenLargeFile|editor\.Text="));

            AssertBefore(pending, "ApplyPreparedHostFile(", "CleanupEditorBackup(AccessibleName);");
            AssertBefore(pending, "CleanupEditorBackup(AccessibleName);", "QueryEditorTabState.CreateOpenedFile(fileName);");

            Assert.IsTrue(CompactBody(query, "private void FinishPendingFileOpen(").Contains("_preparedHostFile=null;"), "Do not retain a large text payload after completion, cancellation, failure or disposal.");
        }

        [TestMethod]
        public void UIPERFED2F204_BinaryWarningsAreDeferredUntilTheBatchAndBothVisualScopesComplete()
        {
            var main = FormSource("MainForm.cs");
            var batch = CompactBody(main, "private void OpenFileSelection(");
            var create = CompactBody(main, "private void CreateNewTab(");
            var owned = CompactBody(batch, "try");
            var warnings = CompactBody(main, "private void ShowDeferredBinaryWarnings(");

            Assert.IsTrue(owned.Contains("usingvaropeningVisualScope=newFileOpeningVisualScope(this);"));
            Assert.IsTrue(owned.Contains("usingvaropeningRedrawScope=BeginFileOpeningRedraw();"));
            Assert.IsTrue(owned.Contains("batch.FinishRegistration();"));
            Assert.IsTrue(owned.Contains("deferBinaryWarning:") && owned.Contains("binaryWarnings.Add("));
            Assert.IsFalse(owned.Contains("ShowDeferredBinaryWarnings("));

            AssertBefore(batch, "batch.FinishRegistration();", "ShowDeferredBinaryWarnings(binaryWarnings);");

            Assert.IsFalse(batch.Contains("List<TextFileLoadResult>") || batch.Contains("List<PreparedHostFileOpen>"));

            var deferred = CompactBody(create, "if(deferBinaryWarning!=null)");

            Assert.IsTrue(deferred.Contains("deferBinaryWarning(") && deferred.Contains("BinaryFileType"));
            Assert.IsFalse(deferred.Contains("ShowBinaryFileOpenFailedMessageForHost(") || deferred.Contains("ReleaseFileOpeningRedrawForDialog("));
            Assert.IsTrue(create.Contains("IsBinaryFile") && create.Contains("ShowBinaryFileOpenFailedMessageForHost("), "A standalone refusal still reports its warning without a newly constructed editor.");
            Assert.IsTrue(warnings.Contains("foreach(") && warnings.Contains("ShowBinaryFileOpenFailedMessageForHost("));
            Assert.IsFalse(Regex.IsMatch(warnings, @"BeginFileOpeningRedraw\(|newFileOpeningVisualScope\(|Application\.DoEvents\("));
        }

        [TestMethod]
        public void UIPERFED2F205_ModalReturnRevalidatesWorkspaceAndDuplicatePathBeforeCreation()
        {
            var main = FormSource("MainForm.cs");
            var create = CompactBody(main, "private void CreateNewTab(");
            var context = CompactBody(main, "private bool IsFileOpeningContextCurrent(");
            var preloaded = create.IndexOf("QueryForm.PreloadFileForHost(", StringComparison.Ordinal);

            Assert.IsTrue(preloaded >= 0);

            var afterRead = create.Substring(preloaded);

            AssertBefore(afterRead, "IsFileOpeningContextCurrent(", "CreateNewTabCore(");
            AssertBefore(afterRead, "CheckOpenedFilePath(optional)", "CreateNewTabCore(");
            AssertBefore(afterRead, "TrySelectPendingFile(optional)", "CreateNewTabCore(");

            Assert.IsTrue(context.Contains("_hasLogicalWorkspaceConnection") && context.Contains("_isClosingApplication") && context.Contains("IsDisposed") && context.Contains("Disposing"));
            Assert.IsTrue(context.Contains("MyGlobal.DomainUser") && context.Contains("JasonQueryRepository.DbMotherPid") && context.Contains("StringComparison.Ordinal"));
        }

        [TestMethod]
        public void UIPERFED2F206_PreloadPublishesItsReadTimestampNotANewerUnprocessedTimestamp()
        {
            var files = FormSource("QueryForm.FileLoad.cs");
            var preload = CompactBody(files, "internal static PreparedHostFileOpen PreloadFileForHost(");
            var pending = CompactBody(FormSource("QueryForm.cs"), "private bool CompletePendingFileOpen()");

            AssertBefore(preload, "File.GetLastWriteTimeUtc(fileName)", "TextFileLoadHelper.Load(");
            AssertBefore(pending, "varobservedLastWriteTime=preloadedFile?.LastWriteTime??File.GetLastWriteTimeUtc(fileName);", "ApplyPreparedHostFile(");
            AssertBefore(pending, "ApplyPreparedHostFile(", "_observedFileLastWriteTime=observedLastWriteTime;");

            var watch = FormSource("QueryForm.FileWatch.cs");
            var modified = CompactBody(watch, "private void HandleWatchedFileModified(");
            var save = CompactBody(FormSource("QueryForm.FileSave.cs"), "private void ApplySavedFileState(");
            var restore = CompactBody(FormSource("QueryForm.FileBackup.cs"), "private void ApplyRestoredBackupFileState(");
            var query = Compact(FormSource("QueryForm.cs"));

            Assert.IsTrue(Compact(watch).Contains("privateDateTime?_observedFileLastWriteTime;"));

            AssertBefore(modified, "File.GetLastWriteTimeUtc(fileName)", "ConfirmReloadExternallyModifiedFile(fileName)");

            Assert.IsTrue(modified.Contains("if(!_observedFileLastWriteTime.HasValue)") && modified.Contains("_observedFileLastWriteTime.Value==currentLastWriteTime"));
            Assert.IsTrue(save.Contains("_observedFileLastWriteTime=File.GetLastWriteTimeUtc(fileName);"));
            Assert.IsTrue(restore.Contains("_observedFileLastWriteTime=HasSavedFile?File.GetLastWriteTimeUtc(SavedFilePath):(DateTime?)null;"));
            Assert.IsTrue(query.Contains("_observedFileLastWriteTime=null;"));
            Assert.IsFalse((query + Compact(watch) + save + restore).Contains("btnSaveRed.Tag"), "The observed timestamp belongs to the editor, not to a UI control.");
        }

        [TestMethod]
        public void UIPERFED2F207_StartupKeepsAnEditorWhenAllSpecifiedFilesAreRejected()
        {
            var main = FormSource("MainForm.cs");
            var startup = CompactBody(main, "private bool LoadConnectionForm()");
            var ensure = CompactBody(main, "private void EnsureStartupQueryEditor(");

            AssertBefore(startup, "CreateNewTab(\"Query3\",", "EnsureStartupQueryEditor();");

            Assert.IsTrue(ensure.Contains("tabControl1.TabPages") && ensure.Contains("ControlisQueryForm") && ensure.Contains("IsDisposed"));
            Assert.IsTrue(ensure.Contains("CreateNewTab(\"Query\","));
            Assert.IsFalse(ensure.Contains("isSpecifiedSqlFile"), "Use actual surviving editors rather than an attempted-open flag.");
        }

        [TestMethod]
        public void UIPERFED2F208_MissingFileChoicesAndExplicitLargeFileDeclineRemainOnExistingRoutes()
        {
            var files = FormSource("QueryForm.FileLoad.cs");
            var pending = CompactBody(FormSource("QueryForm.cs"), "private bool CompletePendingFileOpen()");
            var missing = CompactBody(pending, "if(!File.Exists(fileName))");
            var limit = CompactBody(files, "private static bool IsLargeFile(");
            var load = CompactBody(files, "private bool LoadFile(string fileName, out bool isLargeFile, out bool wasCancelled)");

            AssertBefore(missing, "DatabaseSwitchHost?.ReleaseFileOpeningRedrawForDialog();", "MessageBox.Show(");

            Assert.IsTrue(missing.Contains("MessageBoxButtons.OKCancel") && missing.Contains("MessageBoxButtons.YesNoCancel"));
            Assert.IsTrue(missing.Contains("WriteFile(fileName,true,publishRecentFile:false)") && missing.Contains("RemoveFromRecentFiles") && missing.Contains("RemoveFromMyFavoriteLists"));
            Assert.IsTrue(limit.Contains("303000000") && limit.Contains("53000000"));
            Assert.IsTrue(load.Contains("wasCancelled=true;returnfalse;"));
        }

        [TestMethod]
        public void UIPERFED2F209_ReloadAndBackupRestoreRetainTheirExistingFailureAndDirtyStateContracts()
        {
            var backup = CompactBody(FormSource("QueryForm.FileBackup.cs"), "private void RestoreBackupFileIfNeeded()");
            var reload = CompactBody(FormSource("QueryForm.FileWatch.cs"), "private bool ReloadWatchedFile(");
            var load = CompactBody(FormSource("QueryForm.FileLoad.cs"), "private bool LoadFile(string fileName, out bool isLargeFile, out bool wasCancelled)");

            AssertBefore(backup, "if(!LoadFile(backupFileName,out_))", "ApplyRestoredBackupFileState();");
            AssertBefore(backup, "MarkRestoredBackupAsModifiedIfNeeded();", "TryRememberRestoredBackupPersistence();");
            AssertBefore(reload, "if(!LoadFile(fileName,out_,outwasCancelled))", "ClearFileWatchBackupState();");
            AssertBefore(load, "if(!loadResult.IsSuccess)", "ApplyLoadedFileText(loadResult.Text);");

            Assert.IsTrue(load.Contains("Application.UseWaitCursor=previousUseWaitCursor;"));
        }

        [TestMethod]
        public void UIPERFED2F210_PathDeduplicationAndSuccessfulRecentReceiptsRemainOrderedAndIdempotent()
        {
            var main = FormSource("MainForm.cs");
            var batch = CompactBody(main, "private void OpenFileSelection(");
            var receipts = Body(main, "private sealed class RecentFileOpeningBatch");
            var register = CompactBody(receipts, "internal Action<string> Register()");
            var publish = CompactBody(receipts, "private void PublishIfComplete()");
            var finish = CompactBody(FormSource("QueryForm.cs"), "private void FinishPendingFileOpen(");

            AssertBefore(batch, "Distinct(StringComparer.OrdinalIgnoreCase)", "CheckOpenedFilePath(fileName)");
            AssertBefore(batch, "TrySelectPendingFile(fileName)", "CreateNewTab(");
            AssertBefore(register, "if(completed)", "_paths[index]=path;");
            AssertBefore(publish, "_pending!=0", "_publish(successful);");

            Assert.IsTrue(publish.Contains("_paths.Where(path=>!string.IsNullOrEmpty(path)).ToArray()"));

            AssertBefore(finish, "_pendingFileCompleted=null;", "completed(openedFile);");
        }
    }
}
