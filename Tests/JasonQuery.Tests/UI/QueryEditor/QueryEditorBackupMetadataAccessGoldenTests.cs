using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Actual internal database I/O and recovery behavior require GUI and TraceLog evidence.
    [TestClass]
    [TestCategory("UIPERFD3C")]
    public sealed class QueryEditorBackupMetadataAccessGoldenTests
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

        private static string GlobalSource()
        {
            return Source("JasonQuery", "Core", "Config", "MyGlobal.cs");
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
        public void UIPERFD3C01_CleanupUsesOneExactScopedMetadataDeleteWithoutReadBeforeDelete()
        {
            var source = GlobalSource();
            var cleanup = BlockBody(source, "bool TryDeleteBackupFileInfo(");
            var compatibility = Compact(BlockBody(source, "public static void DeleteBackupFileInfo("));

            Assert.IsTrue(compatibility.Contains("TryDeleteBackupFileInfo(backupFileName);"), "Keep the existing public cleanup entry point for callers without an editor instance.");
            Assert.IsTrue(cleanup.Contains("DELETE FROM SystemConfig"));
            Assert.IsTrue(cleanup.Contains("WHERE DomainUser =") && cleanup.Contains("AND MPID =") && cleanup.Contains("AND AttributeKey = 'BackupFilename'") && cleanup.Contains("AND AttributeValue ="), "Retain the exact user, connection profile, attribute key and backup filename predicates.");
            Assert.IsTrue(cleanup.Contains("Path.GetFileName(") && cleanup.Contains("JasonQueryRepository.DbMotherPid"));
            Assert.IsTrue(cleanup.Contains("StartsWith(") && cleanup.Contains("StringComparison.Ordinal"), "Reject a filename outside the current backup identity namespace before removing recovery data.");
            Assert.AreEqual(1, Regex.Matches(cleanup, @"JasonQueryRepository\.WriteBackupMetadataOrThrow\s*\(").Count);
            Assert.IsFalse(Regex.IsMatch(cleanup, @"\bSELECT\b|JasonQueryRepository\.(?:ExecQuery|ExecNonQuery|ReadBackupMetadataOrThrow)\s*\("), "An exact DELETE can succeed with zero affected rows. Do not issue a preliminary SELECT.");
        }

        [TestMethod]
        public void UIPERFD3C02_CleanupFailureCannotBecomeSuccessfulAbsenceProof()
        {
            var cleanup = Compact(BlockBody(GlobalSource(), "bool TryDeleteBackupFileInfo("));

            AssertBefore(cleanup, "JasonQueryRepository.WriteBackupMetadataOrThrow(", "File.Delete(");
            AssertBefore(cleanup, "File.Delete(", "returntrue;");

            Assert.IsTrue(Regex.IsMatch(cleanup, @"catch\([^)]*\)\{[^{}]*returnfalse;\}"), "A metadata or file cleanup exception must not be reported as success.");
            Assert.IsTrue(cleanup.Contains("TraceLogger.LogError("), "Keep failed cleanup visible in Runtime Logs.");
        }

        [TestMethod]
        public void UIPERFD3C03_NewAndRestoredEditorsStartWithoutAnAbsenceProof()
        {
            var initialize = Compact(BlockBody(FormSource("QueryForm.EditorContentState.cs"), "internal void InitializeEditorTabState("));

            Assert.IsTrue(initialize.Contains("InvalidateBackupCleanupProof();"), "New and restored identities both start unknown. A newly generated timestamp alone is not evidence.");

            AssertBefore(initialize, "InvalidateBackupCleanupProof();", "QueryEditorTabState.Restore(");
        }

        [TestMethod]
        public void UIPERFD3C04_SkippingCleanupRequiresExactProvenIdentityAndScope()
        {
            var skip = BlockBody(FormSource("QueryForm.FileBackup.cs"), "bool CanSkipEditorBackupCleanup(");

            Assert.IsTrue(skip.Contains("_cleanedBackupIdentity") && skip.Contains("_backupFileName") && skip.Contains("backupIdentity"), "Do not reuse cleanup evidence for a different page or backup filename.");
            Assert.IsTrue(skip.Contains("_cleanedBackupDomainUser") && skip.Contains("MyGlobal.DomainUser"));
            Assert.IsTrue(skip.Contains("_cleanedBackupMotherPid") && skip.Contains("JasonQueryRepository.DbMotherPid"));
            Assert.IsTrue(skip.Contains("_cleanedBackupPath") && skip.Contains("AppConfigHelper.BackupPath"));
            Assert.IsTrue(skip.Contains("StringComparison.Ordinal"), "Backup identity comparison must be exact.");
            Assert.IsTrue(Regex.IsMatch(skip, @"!\s*File\.Exists\s*\("), "An unexpected physical backup file makes the fast path ineligible.");
            Assert.IsFalse(Regex.IsMatch(skip, @"\bIsEditorDirty\b|\bCanUndo\b|\bIsBackupFile\b"), "Clean status, undo state and the backup option do not prove the absence of recovery data.");
        }

        [TestMethod]
        public void UIPERFD3C05_OnlyACompletedCleanupMayPublishAnAbsenceProof()
        {
            var backup = FormSource("QueryForm.FileBackup.cs");
            var cleanup = Compact(BlockBody(backup, "void CleanupEditorBackup("));
            var mark = Compact(BlockBody(backup, "void MarkBackupCleanupSucceeded("));
            var invalidate = Compact(BlockBody(backup, "void InvalidateBackupCleanupProof("));

            Assert.IsTrue(cleanup.Contains("if(CanSkipEditorBackupCleanup(backupIdentity)){return;}"));

            AssertBefore(cleanup, "CanSkipEditorBackupCleanup(", "InvalidateBackupCleanupProof();");
            AssertBefore(cleanup, "InvalidateBackupCleanupProof();", "MyGlobal.TryDeleteBackupFileInfo(");

            Assert.IsTrue(Regex.IsMatch(cleanup, @"if\s*\(\s*!MyGlobal\.TryDeleteBackupFileInfo\(backupIdentity\)\s*\)\s*\{\s*return;\s*\}"), "Cleanup failure leaves evidence unknown and allows a later retry.");

            AssertBefore(cleanup, "MyGlobal.TryDeleteBackupFileInfo(", "MarkBackupCleanupSucceeded(");

            Assert.IsTrue(mark.Contains("_cleanedBackupIdentity=") && mark.Contains("_cleanedBackupDomainUser=") && mark.Contains("_cleanedBackupMotherPid=") && mark.Contains("_cleanedBackupPath="), "A successful cleanup must record the identity and all scope components together.");
            Assert.IsTrue(invalidate.Contains("_cleanedBackupIdentity=null;") || invalidate.Contains("_cleanedBackupIdentity=string.Empty;"), "Revocation must remove the positive absence proof.");
        }

        [TestMethod]
        public void UIPERFD3C06_AnyBackupWriteAttemptRevokesTheCleanupProofBeforeIo()
        {
            var persist = Compact(BlockBody(FormSource("QueryForm.FileBackup.cs"), "internal bool TryPersistEditorBackup()"));

            AssertBefore(persist, "InvalidateBackupCleanupProof();", "File.WriteAllText(");
            AssertBefore(persist, "File.WriteAllText(", "UpdateEditorBackupInfoIfNeeded(");

            Assert.IsFalse(persist.Contains("MarkBackupCleanupSucceeded("), "Successful or partially failed backup writes may create recovery data; they never establish absence.");
        }

        [TestMethod]
        public void UIPERFD3C07_SuccessfulOpenSaveAndReloadUseOneEditorCleanupRoute()
        {
            var opened = Compact(BlockBody(FormSource("QueryForm.cs"), "private bool CompletePendingFileOpen()"));
            var save = Compact(BlockBody(FormSource("QueryForm.FileSave.cs"), "private bool Save()"));
            var saveAs = Compact(BlockBody(FormSource("QueryForm.FileSave.cs"), "private bool SaveAs(string fileName)"));
            var reload = Compact(BlockBody(FormSource("QueryForm.FileWatch.cs"), "private void ClearFileWatchBackupState()"));

            AssertBefore(opened, "ApplyPreparedHostFile(fileName,preloadedFile):LoadFile(fileName,outisLargeFile)", "if(!isLoaded)");
            AssertBefore(opened, "if(!isLoaded)", "CleanupEditorBackup(AccessibleName);");
            AssertBefore(opened, "tmrBackup.Enabled=false;", "CleanupEditorBackup(AccessibleName);");
            AssertBefore(save, "WriteFile(SavedFilePath)", "CleanupEditorBackup(AccessibleName);");
            AssertBefore(saveAs, "WriteFile(fileName,true)", "CleanupEditorBackup(AccessibleName);");
            AssertBefore(reload, "tmrBackup.Enabled=false;", "CleanupEditorBackup(AccessibleName);");

            Assert.IsFalse((opened + save + saveAs + reload).Contains("MyGlobal.DeleteBackupFileInfo("), "Do not bypass the editor-owned cleanup evidence on these routes.");
        }

        [TestMethod]
        public void UIPERFD3C08_TabCloseCleansOnlyTheAcknowledgedEditorBackupIdentity()
        {
            var close = Compact(BlockBody(FormSource("MainForm.cs"), "private bool TryCloseTabPage("));

            AssertBefore(close, "varbackupIdentity=tabPage.AccessibleName;", "TryDispatchQueryTabClose(query,tabIdentity)");
            AssertBefore(close, "TryDispatchQueryTabClose(query,tabIdentity)", "query.CleanupEditorBackup(backupIdentity);");
            AssertBefore(close, "RemoveClosedTabPage(tabPage);", "query.CleanupEditorBackup(backupIdentity);");

            Assert.IsFalse(close.Contains("MyGlobal.DeleteBackupFileInfo(backupIdentity);"), "After matching close consent, use the captured editor's cleanup proof, never the selected tab.");
        }

        [TestMethod]
        public void UIPERFD3C09_RestoredDirtyStateDoesNotRequireAppendingText()
        {
            var backup = FormSource("QueryForm.FileBackup.cs");
            var restore = Compact(BlockBody(backup, "private void RestoreBackupFileIfNeeded()"));
            var dirty = Compact(BlockBody(backup, "private void MarkRestoredBackupAsModifiedIfNeeded()"));
            var state = Compact(FormSource("QueryForm.EditorContentState.cs"));

            AssertBefore(restore, "ApplyRestoredBackupFileState(", "MarkRestoredBackupAsModifiedIfNeeded();");

            Assert.IsTrue(dirty.Contains("_requiresSaveWithoutUndo=true;"));
            Assert.IsTrue(state.Contains("internalboolIsEditorDirty=>editor.CanUndo||_requiresSaveWithoutUndo;"));
            Assert.IsFalse(dirty.Contains("editor.AppendText(") || dirty.Contains("editor.Text="));
        }

        [TestMethod]
        public void UIPERFD3C10_ApplicationCloseStillRequiresSuccessfulDirtyBackupPersistence()
        {
            var main = Compact(BlockBody(FormSource("MainForm.cs"), "private bool TryPersistDirtyEditorBackupsBeforeClose()"));
            var persist = Compact(BlockBody(FormSource("QueryForm.FileBackup.cs"), "internal bool TryPersistEditorBackup()"));

            Assert.IsTrue(main.Contains("query.IsEditorDirty&&!query.TryPersistEditorBackup()"));
            Assert.IsTrue(main.Contains("returnfalse;"));

            AssertBefore(persist, "File.WriteAllText(", "UpdateEditorBackupInfoIfNeeded(");

            Assert.IsFalse(persist.Contains("CanSkipEditorBackupCleanup(") || persist.Contains("EmptyUndoBuffer("), "Cleanup evidence is NOT evidence of current, durable dirty backup content.");
        }
    }
}
