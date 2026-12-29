using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //LSF-B1: source-wiring contracts for optional, demand-driven F9.
    //These tests deliberately fail against the eager baseline.
    //No connection, SQL execution, timing assertion or live WinForms instance.
    [TestClass]
    [TestCategory("LSFB")]
    public sealed class OptionalSqlNavigatorGoldenTests
    {
        private const string Forms = "JasonQuery/UI/Forms/";
        private const string Navigator = Forms + "QueryForm.SqlNavigator.cs";
        private const string Host = Forms + "MainForm.SharedSqlNavigator.cs";
        private const string Main = Forms + "MainForm.cs";
        private const string Query = Forms + "QueryForm.cs";
        private const string Options = Forms + "OptionsForm.cs";
        private const string Shortcuts = Forms + "MainForm.SharedWorkspaceShortcuts.cs";

        private static string ReadSource(string relativePath)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate repository source: " + relativePath);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty);
        }

        //Match declarations and their same-indent closing brace, not arbitrary call sites. Wrapped arguments, blank lines and either indentation style are accepted; C# strings below use verbatim literal escaping.
        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var signature = string.Join(@"\s+", declaration.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var start = Regex.Match(source, @"(?m)^(?<indent>[ \t]*)" + signature + @"\s*\(");

            Assert.IsTrue(start.Success, "LSFB: missing declaration " + declaration + " in " + path);

            var tail = source.Substring(start.Index + start.Length);
            var end = Regex.Match(tail, @"(?m)^" + Regex.Escape(start.Groups["indent"].Value) + @"\}[ \t]*$");

            Assert.IsTrue(end.Success, "Cannot locate end of " + declaration);
            return Compact(source.Substring(start.Index, start.Length + end.Index + end.Length));
        }

        private static void Require(string body, string token)
        {
            Assert.IsTrue(body.Contains(Compact(token)), "LSFB: missing " + token);
        }

        private static void Reject(string body, string token)
        {
            Assert.IsFalse(body.Contains(Compact(token)), "LSFB: unexpected " + token);
        }

        private static void Before(string body, string first, string second)
        {
            var a = body.IndexOf(Compact(first), StringComparison.Ordinal);
            var b = body.IndexOf(Compact(second), StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, "LSFB: " + first + " must precede " + second);
        }

        [TestMethod]
        public void LSFB01_ExistingFileOpenVisualAndPublicationContractsRemain()
        {
            var batch = Member(Main, "private void OpenFileSelection");
            var scope = Member(Main, "internal FileOpeningVisualScope");
            var complete = Member(Query, "private bool CompletePendingFileOpen");
            var applyText = Member(Forms + "QueryForm.FileLoad.cs", "private void ApplyLoadedFileText");

            Before(batch, "new FileOpeningVisualScope(this)", "foreach (var fileName in paths");

            Require(batch, "BeginFileOpeningRedraw()");
            Require(batch, "batch.FinishRegistration()");

            Before(scope, "_previousUseWaitCursor = Application.UseWaitCursor", "Application.UseWaitCursor = true");

            Require(scope, "Cursor.Current = Cursors.WaitCursor");

            Before(complete, "ApplyPreparedHostFile(fileName, preloadedFile)", "_editorTabState = QueryEditorTabState.CreateOpenedFile(fileName)");

            Require(complete, "editor.EmptyUndoBuffer()");
            Require(complete, "RefreshEditorDirtyState()");

            Before(applyText, "editor.Text = text", "editor.ScrollCaret()");
        }

        [TestMethod]
        public void LSFB02_ExistingShortcutAndSnapshotNavigationSafetyRemain()
        {
            var shortcuts = Compact(ReadSource(Shortcuts));

            foreach (var route in new[] { "AutoReplace", "SchemaExplorer", "TabList" })
            {
                Require(shortcuts, "TrySelectShared" + route + "FromShortcut()");
            }

            var navigate = Member(Navigator, "internal bool TryNavigateSharedSqlNavigatorPosition");
            var doubleClick = Member(Host, "private void SharedSqlNavigatorMouseDoubleClick");

            Before(navigate, "snapshot.TryResolveRange(", "editor.SetSelection(zeroBasedStart, endExclusive)");

            Reject(navigate, "SelectCurrentBlock()");

            Require(navigate, "!string.Equals(AccessibleDescription, activeIdentity, StringComparison.Ordinal)");
            Require(doubleClick, "ReferenceEquals(grid.DataSource, snapshot.Table)");
            Require(doubleClick, "query.TryNavigateSharedSqlNavigatorPosition(");
        }

        [TestMethod]
        public void LSFB03_OptionDefaultsOffAndPublishesOnlyAfterSuccessfulCommit()
        {
            var config = Compact(ReadSource("JasonQuery/Core/Config/AppConfigHelper.cs"));
            var main = Compact(ReadSource(Main));
            var options = Compact(ReadSource(Options));
            var apply = Member(Options, "private void btnApply_Click");

            Require(config, "EnableSqlNavigator");
            Require(main, @"AppConfigHelper.EnableSqlNavigator = GetBool(""EditorConfig"", ""EnableSqlNavigator"", false)");
            Require(options, "chkEnableSqlNavigator.Checked = AppConfigHelper.EnableSqlNavigator");

            Before(apply, @"settingBatch.UpdateSetting(""EditorConfig"", ""EnableSqlNavigator""", "settingBatch.Commit()");
            Before(apply, "settingBatch.Commit()", "AppConfigHelper.EnableSqlNavigator = chkEnableSqlNavigator.Checked");
            Before(apply, "AppConfigHelper.EnableSqlNavigator = chkEnableSqlNavigator.Checked", @"TransferValueToMainForm(""ReloadQueryEditorSetting`"")");
        }

        [TestMethod]
        public void LSFB04_OptionsControlHelpAndAllThreeGeneratedLanguagesExist()
        {
            var designer = Compact(ReadSource(Forms + "OptionsForm.Designer.cs"));

            Require(designer, "grpPreferences.Controls.Add(this.chkEnableSqlNavigator)");
            Require(designer, "grpPreferences.Controls.Add(this.btnHelp_EnableSqlNavigator)");
            Require(designer, "this.btnHelp_EnableSqlNavigator.Click");

            var help = Member(Options, "private void btnHelp_EnableSqlNavigator_Click");

            Require(help, "LocalizationHelper.GetLanguageString(");
            Require(help, @"""Help_EnableSqlNavigator"", ""Text""");
            Require(help, "MessageBoxHelper.ShowNearCursor(");

            foreach (var name in new[] { "english.xml", "chinese-cht.xml", "chinese-chs.xml" })
            {
                var xml = XDocument.Parse(ReadSource("JasonQuery/localization/" + name));

                foreach (var entry in new[] { new { Type = "object", Id = "chkEnableSqlNavigator" }, new { Type = "msg", Id = "Help_EnableSqlNavigator" } })
                {
                    var matches = xml.Descendants("language").Where(element =>
                        (string)element.Attribute("category") == "form"
                        && (string)element.Attribute("class") == "OptionsForm"
                        && (string)element.Attribute("type") == entry.Type
                        && (string)element.Attribute("id") == entry.Id
                        && (string)element.Attribute("attribute") == "Text").ToArray();

                    Assert.AreEqual(1, matches.Length, name + ": " + entry.Id);
                    Assert.IsFalse(string.IsNullOrWhiteSpace((string)matches[0].Attribute("name")), name + ": " + entry.Id);
                }
            }
        }

        [TestMethod]
        public void LSFB05_F9AvailabilityDoesNotDependOnAnAlreadyBuiltTable()
        {
            var context = Member(Forms + "MainForm.LeftPanelBridge.cs", "internal LeftPanelContext CaptureLeftPanelContext");
            var queryBridge = Compact(ReadSource(Forms + "QueryForm.LeftPanelBridge.cs"));

            Require(context, "AppConfigHelper.EnableSqlNavigator");

            Reject(context, "HasSqlNavigatorItemsForMainPanel");

            Require(context, "HasSqlNavigatorContentForMainPanel");
            Require(queryBridge, "HasSqlNavigatorContentForMainPanel");

            //The eligibility signal must be cheap even for a multi-megabyte editor.
            Require(queryBridge, "editor.TextLength");

            Assert.IsFalse(Regex.IsMatch(queryBridge, @"editor\.Text(?!\w)"), "Availability must not read the whole editor text.");

            Reject(queryBridge, "_dtSqlNavigatorTable");
        }

        [TestMethod]
        public void LSFB06_EditorChangesAndFileCompletionDoNotBuildNavigator()
        {
            var changes = Member(Query, "private void editor_TextChanged");
            var check = Member(Forms + "QueryForm.EditorContentState.cs", "private void CheckEditorContent");
            var complete = Member(Query, "private bool CompletePendingFileOpen");

            Reject(check, "RefreshSqlNavigatorPanel()");
            Reject(check, "EnsureSqlNavigatorCurrent()");
            Reject(complete, "RefreshSqlNavigatorPanel()");
            Reject(complete, "EnsureSqlNavigatorCurrent()");

            //Invalidate even during a not-yet-loaded/busy editor lifecycle.
            Before(changes, "InvalidateSqlNavigator()", "if (!_isFormLoadFinished)");
        }

        [TestMethod]
        public void LSFB07_NavigatorBuildHasOneGuardedDemandBoundaryAndInvalidationClearsAuthority()
        {
            var demand = Member(Navigator, "internal bool EnsureSqlNavigatorCurrent");
            var invalidate = Member(Navigator, "internal void InvalidateSqlNavigator");
            var source = ReadSource(Navigator);

            Before(demand, "!AppConfigHelper.EnableSqlNavigator", "editor.Text;");
            Before(demand, "editor.Text;", "BuildSqlNavigatorTable(");

            //Exactly one invocation plus its declaration; not one per GUI event.
            Assert.AreEqual(2, Regex.Matches(source, @"\bBuildSqlNavigatorTable\s*\(").Count);

            Require(invalidate, "_dtSqlNavigatorTable = null");
            Require(invalidate, "_sqlNavigatorSourceEditorText = null");

            Reject(invalidate, "BuildSqlNavigatorTable(");
            Reject(invalidate, "EnsureSqlNavigatorCurrent(");
        }

        [TestMethod]
        public void LSFB08_MouseAndKeyboardDemandShareOneRouteButPassiveRefreshDoesNotParse()
        {
            var init = Member(Host, "private void InitializeSharedSqlNavigator");
            var dispose = Member(Host, "private void DisposeSharedSqlNavigator");
            var click = Member(Host, "private void SharedSqlNavigatorSelectedTabChanged");
            var demand = Member(Host, "private void EnsureSharedSqlNavigatorCurrent");
            var passive = Member(Host, "private void RefreshSharedSqlNavigator");
            var shortcut = Member(Shortcuts, "private bool TrySelectSharedSqlNavigatorFromShortcut");

            Require(init, "c1DockingTabLeftPanel.SelectedTabChanged += SharedSqlNavigatorSelectedTabChanged");
            Require(dispose, "c1DockingTabLeftPanel.SelectedTabChanged -= SharedSqlNavigatorSelectedTabChanged");
            Require(click, "tabLeftSqlNavigator");
            Require(click, "EnsureSharedSqlNavigatorCurrent()");
            Require(shortcut, "tabLeftSqlNavigator");
            Require(shortcut, "EnsureSharedSqlNavigatorCurrent()");

            Reject(shortcut, "snapshot == null");

            Require(demand, "EnsureSqlNavigatorCurrent()");

            Reject(passive, "EnsureSqlNavigatorCurrent()");
            Reject(passive, "EnsureSharedSqlNavigatorCurrent()");
        }

        [TestMethod]
        public void LSFB09_FileOpenSwitchesToF7BeforeAnyDocumentLoadWithoutPerFileParsing()
        {
            var scope = Member(Main, "internal FileOpeningVisualScope");
            var main = Compact(ReadSource(Main));

            Require(scope, "if (!_previousDeferOpeningPaint)");
            Require(scope, "SelectSharedSchemaExplorerForFileOpen()");

            //No snapshot/table/size-dependent F7 gate; this route is for all opens.
            var chooseF7 = Member(Main, "private void SelectSharedSchemaExplorerForFileOpen");

            Require(chooseF7, "c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer");

            Reject(chooseF7, "EnsureSharedSqlNavigatorCurrent");

            Require(main, "new FileOpeningVisualScope(this)");
            Require(main, "new FileOpeningVisualScope(this, opensFile)");
            Require(main, "new FileOpeningVisualScope(_owner, false)");
            Require(main, "IsOrdinaryFileOpeningFunction(functionName) && !string.IsNullOrEmpty(optional)");
            Require(scope, "if (selectSchemaExplorerForFileOpen)");
        }

        [TestMethod]
        public void LSFB10_DisablingInvalidatesAllTabsAndPreventsNavigation()
        {
            var preference = Member(Host, "private void ApplySharedSqlNavigatorPreference");
            var navigate = Member(Navigator, "internal bool TryNavigateSharedSqlNavigatorPosition");
            var main = Compact(ReadSource(Main));

            Require(preference, "!AppConfigHelper.EnableSqlNavigator");
            Require(preference, "tabControl1.TabPages");
            Require(preference, "InvalidateSqlNavigator()");
            Require(preference, "RefreshSharedSqlNavigator()");

            Reject(preference, "EnsureSharedSqlNavigatorCurrent()");

            Require(main, "ApplySharedSqlNavigatorPreference()");

            Before(navigate, "!AppConfigHelper.EnableSqlNavigator", "snapshot.TryResolveRange(");
        }

        [TestMethod]
        public void LSFB11_ActiveEditorInvalidationReturnsToF7WithoutParsingOrLosingEditorFocus()
        {
            var invalidate = Member(Navigator, "internal void InvalidateSqlNavigator");
            var notify = Member(Host, "internal void NotifySharedSqlNavigatorInvalidated");
            var demand = Member(Host, "private void SharedSqlNavigatorSelectedTabChanged");

            Before(invalidate, "_dtSqlNavigatorTable = null", "SqlNavigatorInvalidated?.Invoke(this)");
            Before(invalidate, "_sqlNavigatorSourceEditorText = null", "SqlNavigatorInvalidated?.Invoke(this)");
            Before(invalidate, "editorWasFocused = editor != null && !editor.IsDisposed && editor.Focused", "SqlNavigatorInvalidated?.Invoke(this)");
            Before(invalidate, "SqlNavigatorInvalidated?.Invoke(this)", "if (editorWasFocused && !IsDisposed && !Disposing && !editor.IsDisposed && !editor.Focused && editor.CanFocus)");
            Before(invalidate, "if (editorWasFocused &&", "editor.Focus()");

            Before(notify, "!ReferenceEquals(tabControl1.SelectedTab?.Control, source)", "c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer");
            Before(notify, "AppConfigHelper.EnableSqlNavigator", "c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer");
            Before(notify, "!_deferFileOpeningPaint", "c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer");
            Before(notify, "c1DockingTabLeftPanel.SelectedTab == tabLeftSqlNavigator", "c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer");
            Before(notify, "c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer", "RefreshSharedSqlNavigator()");

            Reject(notify, "EnsureSharedSqlNavigatorCurrent()");
            Reject(notify, "BuildSqlNavigatorTable(");

            Before(demand, "c1DockingTabLeftPanel.SelectedTab == tabLeftSqlNavigator", "EnsureSharedSqlNavigatorCurrent()");
        }
    }
}
