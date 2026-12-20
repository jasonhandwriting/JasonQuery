using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Runtime call counts, file ordering and rendering require separate evidence.
    [TestClass]
    [TestCategory("UIPERFC1")]
    public sealed class QueryEditorInternalAccessGoldenTests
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

        [TestMethod]
        public void UIPERFC101_SplitterApplicationDoesNotReadInternalDatabasePerForm()
        {
            var source = FormSource("QueryForm.cs");
            var load = BlockBody(source, "private void LoadSplitterData(");

            Assert.IsFalse(Regex.IsMatch(load, @"\bJasonQueryRepository\s*\.\s*ExecQuery\s*\("), "Apply loaded splitter settings locally instead of querying SystemConfig for each splitter on each QueryForm.");
        }

        [TestMethod]
        public void UIPERFC102_InitialGridFindHistoryDoesNotRepeatDatabaseLoad()
        {
            var initialize = BlockBody(FormSource("QueryForm.FormLoad.cs"), "private void InitializeFormLoadFindAutoReplaceAndGrid()");
            var refresh = BlockBody(FormSource("QueryForm.cs"), "private void cboFindGrid_BeforeDropDownOpen(");

            Assert.IsFalse(Regex.IsMatch(initialize, @"\bLoadFindList\s*\("), "Initialize the grid history from the opening operation's settings, rather than querying it per editor.");
            Assert.IsTrue(Regex.IsMatch(refresh, @"\bLoadFindList\s*\("), "Keep refreshing the find history when the user opens its dropdown.");
        }

        [TestMethod]
        public void UIPERFC103_StartupDoesNotBuildRecentFilesMenu()
        {
            var defaults = BlockBody(FormSource("MainForm.cs"), "private void LoadDefaultSetting()");

            Assert.IsFalse(Regex.IsMatch(defaults, @"\bLoadRecentList\s*\("), "Recent Files is populated on demand, not during startup settings load.");
        }

        [TestMethod]
        public void UIPERFC104_RecentFilesMenuCanLoadOnDropdownOpeningEvenWhenEmpty()
        {
            var main = FormSource("MainForm.cs");
            var designer = FormSource("MainForm.designer.cs");
            var load = BlockBody(main, "private void LoadRecentList()");

            Assert.IsTrue(Regex.IsMatch(main + Environment.NewLine + designer, @"\bmnuRecentFiles\s*\.\s*DropDownOpening\s*\+="), "Use dropdown opening so mouse and keyboard navigation can request the lazy list.");
            Assert.IsFalse(Regex.IsMatch(load, @"\bmnuRecentFiles\s*\.\s*Enabled\s*=\s*false\s*;"), "An empty connected list must not make future lazy opening unreachable.");
        }

        [TestMethod]
        public void UIPERFC105_RecentFilesPersistenceDoesNotRebuildMenuEagerly()
        {
            var main = FormSource("MainForm.cs");

            foreach (var anchor in new[] { "private void SaveRecentList(string path", "private void RemoveRecentFiles(", "private void RecentFileClick(" })
            {
                var body = BlockBody(main, anchor);

                Assert.IsFalse(Regex.IsMatch(body, @"\bLoadRecentList\s*\("), "Persistence and removal must not eagerly rebuild Recent Files: " + anchor);
            }
        }

        [TestMethod]
        public void UIPERFC106_OpenRequestsDoNotPersistRecentFilesBeforeOpening()
        {
            var main = FormSource("MainForm.cs");
            var request = BlockBody(main, "else if (newValue.StartsWith(\"CreateNewTab`\", StringComparison.Ordinal))");
            var recentClick = BlockBody(main, "private void RecentFileClick(");

            Assert.IsFalse(Regex.IsMatch(request, @"\bSaveRecentList\s*\("), "The file-open request must not publish a recent file before loading succeeds.");
            Assert.IsFalse(Regex.IsMatch(recentClick, @"\bSaveRecentList\s*\(\s*fileName\s*,\s*true\s*\)"), "Opening a file from Recent Files must be separate from persisting the recent list.");
        }

        [TestMethod]
        public void UIPERFC107_DragDropDoesNotDispatchOneRequestPerFileWithFixedWait()
        {
            var dragDrop = BlockBody(FormSource("QueryForm.cs"), "private void InitDragDropFile()");

            Assert.IsFalse(Regex.IsMatch(dragDrop, @"\bRequestOpenFileInNewTab\s*\("), "Deliver the file selection as one opening operation.");
            Assert.IsFalse(Regex.IsMatch(dragDrop, @"\bApplication\s*\.\s*DoEvents\s*\("), "Do not wait for each dragged file with a nested message-pumping loop.");
        }

        [TestMethod]
        public void UIPERFC108_BackupRestoreDoesNotPublishTemporaryFilesAsRecent()
        {
            var restore = BlockBody(FormSource("QueryForm.FileBackup.cs"), "private void RestoreBackupFileIfNeeded()");

            Assert.IsTrue(restore.Contains("ApplyRestoredBackupFileState("));
            Assert.IsTrue(restore.Contains("RestoreBackupEditorPosition("));
            Assert.IsTrue(restore.Contains("MarkRestoredBackupAsModifiedIfNeeded("));
            Assert.IsFalse(FormSource("QueryForm.FileBackup.cs").Contains("UpdateRecentFiles`"), "Restoring recoverable content must not publish backup paths as recent SQL files.");
        }

        [TestMethod]
        public void UIPERFC109_SuccessfulFileSaveStillPublishesRecentFiles()
        {
            var save = BlockBody(FormSource("QueryForm.FileSave.cs"), "private void ApplySavedFileState(");

            Assert.IsTrue(save.Contains("UpdateRecentFiles`"), "Save and Save As must retain their successful-file MRU update.");
        }

        [TestMethod]
        public void UIPERFC110_RecentFilesRemovalRemainsScopedToCurrentProfile()
        {
            var main = FormSource("MainForm.cs");
            var remove = BlockBody(main, "private void RemoveRecentFiles(");

            Assert.IsTrue(remove.Contains("MyGlobal.DomainUser"));
            Assert.IsTrue(remove.Contains("JasonQueryRepository.DbMotherPid"));
            Assert.IsTrue(remove.Contains("AttributeKey = 'RecentFile'"));
        }
    }
}
