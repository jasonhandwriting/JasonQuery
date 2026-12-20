using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards and real temporary-file comparisons. Full editor recovery still requires GUI evidence.
    [TestClass]
    [TestCategory("UIPERFD3D")]
    public sealed class QueryEditorBackupPersistenceGoldenTests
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

        private static bool BackupFileMatchesEditorText(string fileName, string text)
        {
            //The method is intentionally absent on the RED baseline.
            //Reflection keeps Golden-first compilable without a production stub or a public testing API.
            var method = typeof(QueryForm).GetMethod
            (
                "BackupFileMatchesEditorText",
                BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(string), typeof(string) },
                null
            );

            Assert.IsNotNull(method, "Missing physical backup content comparison.");
            Assert.AreEqual(typeof(bool), method.ReturnType);

            return (bool)method.Invoke(null, new object[] { fileName, text });
        }

        private static void WithTemporaryBackupFile(Action<string> test)
        {
            var directory = Path.Combine(Path.GetTempPath(), "JasonQuery-UIPERFD3D-" + Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(directory);

            try
            {
                test(Path.Combine(directory, "backup-test.sql"));
            }
            finally
            {
                Directory.Delete(directory, true);
            }
        }

        [TestMethod]
        public void UIPERFD3D01_ProvenCurrentBackupSkipsAllPersistenceIo()
        {
            var persist = Compact(BlockBody(FormSource("QueryForm.FileBackup.cs"), "internal bool TryPersistEditorBackup()"));
            var skip = BlockBody(persist, "if(CanSkipEditorBackupPersistence(");

            AssertBefore(persist, "tmrBackup.Enabled=false;", "CanSkipEditorBackupPersistence(");
            AssertBefore(persist, "CanSkipEditorBackupPersistence(", "File.WriteAllText(");
            AssertBefore(persist, "CanSkipEditorBackupPersistence(", "UpdateEditorBackupInfoIfNeeded(");

            Assert.IsTrue(skip.Contains("returntrue;"), "Known-current backup must finish successfully without touching metadata.");
            Assert.IsTrue(skip.Contains("QueryForm.Backup.SkipKnownCurrent"), "Record the actual skip in Performance.UI Runtime Logs.");
            Assert.IsFalse(Regex.IsMatch(skip, @"File\.Write|UpdateEditorBackupInfoIfNeeded\(|JasonQueryRepository\.|EmptyUndoBuffer\("));
            Assert.IsFalse(persist.Contains("CanSkipEditorBackupCleanup("), "Cleanup absence is not proof of persisted content.");
        }

        [TestMethod]
        public void UIPERFD3D02_ProofRequiresExactIdentityScopeTitlePathAndContentButNotCaret()
        {
            var skip = BlockBody(FormSource("QueryForm.FileBackup.cs"), "bool CanSkipEditorBackupPersistence(");
            var compact = Compact(skip);
            var mark = BlockBody(FormSource("QueryForm.FileBackup.cs"), "void MarkBackupPersistenceSucceeded(");

            Assert.IsTrue(Regex.IsMatch(compact, @"_backupPersistenceProof(?:==null|!=null)"), "An editor without a positive proof must use normal persistence.");

            foreach (var required in new[]
            {
                "_backupFileName", "MyGlobal.DomainUser", "JasonQueryRepository.DbMotherPid",
                "AppConfigHelper.BackupPath", "JasonQueryRepository.DbConnectionString",
                "BuildEditorTabTitle(", "SavedFilePath", "StringComparison.Ordinal",
                "GetBackupFileFullName(", "BackupFileMatchesEditorText("
            })
            {
                Assert.IsTrue(skip.Contains(required), "Missing proof input: " + required);
            }

            foreach (var required in new[]
            {
                "_backupFileName", "MyGlobal.DomainUser", "JasonQueryRepository.DbMotherPid",
                "AppConfigHelper.BackupPath", "JasonQueryRepository.DbConnectionString",
                "BuildEditorTabTitle(", "SavedFilePath"
            })
            {
                Assert.IsTrue(mark.Contains(required), "Missing scope or metadata at proof publication: " + required);
            }

            Assert.IsFalse(Regex.IsMatch(skip, @"\b(?:CurrentPosition|SelectionStart|SelectionEnd|BackupCurrentPosition)\b"), "Caret-only movement does not require a new backup or a metadata write.");
            Assert.IsFalse(Regex.IsMatch(skip, @"ReadBackupMetadataOrThrow\(|WriteBackupMetadataOrThrow\(|ExecQuery\(|ExecNonQuery\("), "Do not add a metadata read to every successful skip.");
        }

        [TestMethod]
        public void UIPERFD3D03_PersistenceProofRequiresBothSuccessfulWritesAndIsRevokedOnFailure()
        {
            var backup = FormSource("QueryForm.FileBackup.cs");
            var persist = Compact(BlockBody(backup, "internal bool TryPersistEditorBackup()"));
            var failure = Compact(BlockBody(persist, "catch(Exceptionex)"));
            var mark = Compact(BlockBody(backup, "void MarkBackupPersistenceSucceeded("));
            var invalidate = Compact(BlockBody(backup, "void InvalidateBackupPersistenceProof("));

            AssertBefore(persist, "InvalidateBackupPersistenceProof();", "File.WriteAllText(");
            AssertBefore(persist, "InvalidateBackupCleanupProof();", "File.WriteAllText(");
            AssertBefore(persist, "File.WriteAllText(", "UpdateEditorBackupInfoIfNeeded(");
            AssertBefore(persist, "UpdateEditorBackupInfoIfNeeded(", "MarkBackupPersistenceSucceeded(");

            var proofPublished = persist.IndexOf("MarkBackupPersistenceSucceeded(", StringComparison.Ordinal);

            Assert.IsTrue(persist.IndexOf("returntrue;", proofPublished, StringComparison.Ordinal) > proofPublished);
            Assert.IsTrue(mark.Contains("_backupPersistenceProof="), "Store a positive proof only at the success boundary.");
            Assert.IsTrue(invalidate.Contains("_backupPersistenceProof=null;"), "Revocation must clear the proof.");
            Assert.IsTrue(failure.Contains("InvalidateBackupPersistenceProof();"));

            AssertBefore(failure, "InvalidateBackupPersistenceProof();", "returnfalse;");

            Assert.IsTrue(failure.Contains("ShowExceptionMessage(ex)"), "Retain visible failures and existing close denial.");
        }

        [TestMethod]
        public void UIPERFD3D04_InitializationCleanupAndRenameRevokeOldPersistenceProof()
        {
            var state = FormSource("QueryForm.EditorContentState.cs");
            var initialize = Compact(BlockBody(state, "internal void InitializeEditorTabState("));
            var rename = Compact(BlockBody(state, "internal bool TryRenameEditorTab("));
            var cleanup = Compact(BlockBody(FormSource("QueryForm.FileBackup.cs"), "void CleanupEditorBackup("));

            AssertBefore(initialize, "InvalidateBackupPersistenceProof();", "QueryEditorTabState.Restore(");
            AssertBefore(rename, "InvalidateBackupPersistenceProof();", "UpdateExistingBackupTabTitle(");
            AssertBefore(cleanup, "InvalidateBackupPersistenceProof();", "CanSkipEditorBackupCleanup(");

            Assert.IsFalse(cleanup.Contains("MarkBackupPersistenceSucceeded(") || rename.Contains("MarkBackupPersistenceSucceeded("), "Cleanup and title-only writes are not new proof of persisted content.");
        }

        [TestMethod]
        public void UIPERFD3D05_RestoreMayRememberProofOnlyAfterSuccessfulContentAndDirtyStateRecovery()
        {
            var backup = FormSource("QueryForm.FileBackup.cs");
            var restore = Compact(BlockBody(backup, "private void RestoreBackupFileIfNeeded()"));
            var remember = Compact(BlockBody(backup, "void TryRememberRestoredBackupPersistence("));

            AssertBefore(restore, "LoadFile(", "TryRememberRestoredBackupPersistence(");
            AssertBefore(restore, "ApplyRestoredBackupFileState(", "TryRememberRestoredBackupPersistence(");
            AssertBefore(restore, "RestoreBackupEditorPosition();", "TryRememberRestoredBackupPersistence(");
            AssertBefore(restore, "MarkRestoredBackupAsModifiedIfNeeded();", "TryRememberRestoredBackupPersistence(");

            Assert.IsTrue(remember.Contains("IsEditorDirty") && remember.Contains("BackupFileMatchesEditorText("));
            Assert.IsTrue(remember.Contains("BuildEditorTabTitle(") && remember.Contains("SavedFilePath") && remember.Contains("StringComparison.Ordinal"), "Do not certify a changed restore title or saved path.");
            Assert.IsFalse(Regex.IsMatch(remember, @"\b(?:CurrentPosition|SelectionStart|SelectionEnd|BackupCurrentPosition)\b"), "Do not rewrite solely because the restored caret was clamped or moved.");

            AssertBefore(remember, "BackupFileMatchesEditorText(", "MarkBackupPersistenceSucceeded(");

            Assert.IsFalse(Regex.IsMatch(remember, @"File\.Write|UpdateEditorBackupInfoIfNeeded\(|TryPersistEditorBackup\(|JasonQueryRepository\.(?:ExecQuery|ExecNonQuery|ReadBackupMetadataOrThrow|WriteBackupMetadataOrThrow)\("), "Use the current restore record and exact physical content; no extra database I/O just to establish restore proof.");
        }

        [TestMethod]
        public void UIPERFD3D06_ExactPhysicalContentWithOrWithoutUtf8BomCanBeReused()
        {
            WithTemporaryBackupFile(fileName =>
            {
                const string text = "SELECT '資料';\r\n    SELECT 2;\r\n";

                File.WriteAllText(fileName, text, new UTF8Encoding(true));

                Assert.IsTrue(BackupFileMatchesEditorText(fileName, text));

                File.WriteAllText(fileName, text, new UTF8Encoding(false));

                Assert.IsTrue(BackupFileMatchesEditorText(fileName, text));

                File.WriteAllText(fileName, string.Empty, new UTF8Encoding(true));

                Assert.IsTrue(BackupFileMatchesEditorText(fileName, string.Empty), "Deleting all text is a valid dirty editor state.");
            });
        }

        [TestMethod]
        public void UIPERFD3D07_ExactComparisonDoesNotTreatNormalizedOrChangedContentAsAlreadyPersisted()
        {
            WithTemporaryBackupFile(fileName =>
            {
                File.WriteAllText(fileName, "SELECT 1;\n\tSELECT 2;", new UTF8Encoding(true));

                Assert.IsFalse(BackupFileMatchesEditorText(fileName, "SELECT 1;\r\n\tSELECT 2;"));
                Assert.IsFalse(BackupFileMatchesEditorText(fileName, "SELECT 1;\n    SELECT 2;"));

                File.WriteAllText(fileName, "SELECT 1;\r\n", new UTF8Encoding(true));

                Assert.IsFalse(BackupFileMatchesEditorText(fileName, "SELECT 2;\r\n"), "Same length is not proof of equal content.");
                Assert.IsFalse(BackupFileMatchesEditorText(fileName, "SELECT 1;"), "Trailing newlines are part of the content.");
                Assert.IsTrue(BackupFileMatchesEditorText(fileName, "SELECT 1;\r\n"));
            });
        }

        [TestMethod]
        public void UIPERFD3D08_UnavailableOrDamagedBackupCannotAuthorizeSkip()
        {
            WithTemporaryBackupFile(fileName =>
            {
                Assert.IsFalse(BackupFileMatchesEditorText(fileName, "SELECT 1;"), "Missing backup is not a positive proof.");

                File.WriteAllBytes(fileName, new byte[] { 0xEF, 0xBB, 0xBF, 0xFF });

                Assert.IsFalse(BackupFileMatchesEditorText(fileName, "\uFFFD"), "Replacement decoding cannot hide damaged UTF-8.");

                File.WriteAllText(fileName, "SELECT 1;", new UTF8Encoding(true));

                using (new FileStream(fileName, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
                {
                    Assert.IsFalse(BackupFileMatchesEditorText(fileName, "SELECT 1;"), "An inaccessible file is not proven current.");
                }

                Assert.IsTrue(BackupFileMatchesEditorText(fileName, "SELECT 1;"));
            });
        }

        [TestMethod]
        public void UIPERFD3D09_CaretIsStoredWithActualPersistenceNotByCaretMovement()
        {
            var source = FormSource("QueryForm.cs");
            var state = FormSource("QueryForm.EditorContentState.cs");
            var updateUi = BlockBody(source, "private void editor_UpdateUI(");
            var metadata = Compact(BlockBody(state, "private void UpdateEditorBackupInfoIfNeeded("));

            Assert.IsTrue(metadata.Contains("UpdateBackupFileInfo(_backupFileName,editor.CurrentPosition,BuildEditorTabTitle(isDirty),SavedFilePath);"), "Retain the current position when a real backup is required.");
            Assert.IsFalse(Regex.IsMatch(updateUi, @"TryPersistEditorBackup\(|UpdateEditorBackupInfoIfNeeded\(|UpdateBackupFileInfo\(|WriteBackupMetadataOrThrow\(|tmrBackup\.(?:Start|Enabled)"), "Selection, scroll and caret events must not add their own backup requests.");
        }

        [TestMethod]
        public void UIPERFD3D10_TextChangesContinueToUseTheExistingTwoSecondDebounce()
        {
            var changed = Compact(BlockBody(FormSource("QueryForm.cs"), "private void editor_TextChanged("));
            var state = FormSource("QueryForm.EditorContentState.cs");
            var check = Compact(BlockBody(state, "private void CheckEditorContent()"));
            var refresh = Compact(BlockBody(state, "private void RefreshEditorDirtyState()"));
            var backup = FormSource("QueryForm.FileBackup.cs");
            var tick = Compact(BlockBody(backup, "private void tmrBackup_Tick("));

            Assert.IsTrue(changed.Contains("CheckEditorContent();") && check.Contains("RefreshEditorDirtyState();"));

            AssertBefore(refresh, "tmrBackup.Stop();", "tmrBackup.Start();");

            Assert.IsTrue(refresh.Contains("tmrBackup.Interval=2000;") && refresh.Contains("AppConfigHelper.IsBackupFile&&isDirty"));
            Assert.IsTrue(tick.Contains("TryPersistEditorBackup();"));
            Assert.IsFalse(Regex.IsMatch(changed + check + refresh, @"File\.Write|File\.Read|TryPersistEditorBackup\(|UpdateEditorBackupInfoIfNeeded\(|BackupFileMatchesEditorText\("), "Typing, Undo and Redo must not cause backup I/O on the editor event path.");
            Assert.IsFalse(backup.Contains("FileSystemWatcher"), "Do not add a backup directory watcher.");
        }

        [TestMethod]
        public void UIPERFD3D11_ApplicationCloseRetainsExistingDirtyEditorAndWindowsSessionSafety()
        {
            var host = FormSource("MainForm.cs");
            var close = Compact(BlockBody(host, "private bool BeforeCloseApplication()"));
            var persist = Compact(BlockBody(host, "private bool TryPersistDirtyEditorBackupsBeforeClose()"));
            var windows = Compact(BlockBody(host, "private bool CanAcceptWindowsSessionEnding()"));

            Assert.IsTrue(close.Contains("TryPersistDirtyEditorBackupsBeforeClose()&&!TransactionRecoveryState.Current.IsRequired"));
            Assert.IsTrue(close.Contains("CloseTabBeforeCloseApplication()&&!TransactionRecoveryState.Current.IsRequired"));
            Assert.IsTrue(persist.Contains("foreach(TabPagetabPageintabControl1.TabPages)"));
            Assert.IsTrue(persist.Contains("query.IsEditorDirty&&!query.TryPersistEditorBackup()){returnfalse;}"));
            Assert.IsFalse(Regex.IsMatch(persist, @"JasonQueryRepository\.|SelectedTab|SelectedIndex"), "No extra shutdown-only metadata lookup or selected-tab shortcut.");
            Assert.IsTrue(windows.Contains("query.IsEditorDirty") && windows.Contains("TransactionRecoveryState.Current.IsRequired"));
            Assert.IsFalse(Regex.IsMatch(windows, @"TryPersistEditorBackup\(|JasonQueryRepository\.|Application\.DoEvents\("));
        }

        [TestMethod]
        public void UIPERFD3D12_BackupAndRestoreDoNotClearDirtyStateOrMutateTextToCreateAStar()
        {
            var backup = FormSource("QueryForm.FileBackup.cs");
            var dirty = Compact(BlockBody(backup, "private void MarkRestoredBackupAsModifiedIfNeeded()"));
            var persist = Compact(BlockBody(backup, "internal bool TryPersistEditorBackup()"));
            var state = Compact(FormSource("QueryForm.EditorContentState.cs"));

            Assert.IsTrue(dirty.Contains("_requiresSaveWithoutUndo=true;"));
            Assert.IsTrue(state.Contains("internalboolIsEditorDirty=>editor.CanUndo||_requiresSaveWithoutUndo;"));
            Assert.IsFalse(dirty.Contains("editor.AppendText(") || dirty.Contains("editor.Text="));
            Assert.IsFalse(Regex.IsMatch(persist, @"EmptyUndoBuffer\(|_requiresSaveWithoutUndo=false|editor\.Text=|editor\.AppendText\("), "A successful backup is not a Save operation.");
        }
    }
}
