using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace JasonQuery.Tests.UI.Forms
{
    //Golden-first source contracts. Visual color fidelity, native repaint and DB behavior require VM GUI qualification.
    [TestClass]
    [TestCategory("TESM")]
    public sealed class TableEditSettingsMigrationGoldenTests
    {
        private const string Forms = "JasonQuery/UI/Forms/";
        private const string Options = Forms + "OptionsForm.cs";
        private const string OptionsDesigner = Forms + "OptionsForm.Designer.cs";
        private const string OptionsResources = Forms + "OptionsForm.resx";
        private const string Browser = Forms + "SchemaBrowserForm.cs";
        private const string Main = Forms + "MainForm.cs";
        private const string Notification = "ReloadTableEditColors" + "`";
        private static readonly string[] ColorSuffixes = { "NewRowForeColor", "NewRowBackColor", "DeletedRowForeColor", "DeletedRowBackColor", "ChangedCellForeColor", "ChangedCellBackColor" };
        private static readonly string[] RequiredLanguages = { "english.xml", "chinese-cht.xml", "chinese-chs.xml" };

        private static string Locate(string path)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, path.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidate))
                    {
                        return candidate;
                    }
                }
            }

            Assert.Fail("Cannot locate repository source: " + path);
            return string.Empty;
        }

        private static string[] GetPackagedLanguagePaths()
        {
            //The project owns the list of language files shipped with JasonQuery.
            var project = XDocument.Load(Locate("JasonQuery/JasonQuery.csproj"));

            var paths = project.Descendants()
                .Where(item => item.Name.LocalName == "Content")
                .Select(item => ((string)item.Attribute("Include") ?? string.Empty).Replace('\\', '/'))
                .Where(path => path.StartsWith("localization/", StringComparison.OrdinalIgnoreCase) && path.EndsWith(".xml", StringComparison.OrdinalIgnoreCase))
                .Select(path => "JasonQuery/" + path)
                .ToArray();

            foreach (var required in RequiredLanguages)
            {
                Assert.IsTrue(paths.Contains("JasonQuery/localization/" + required, StringComparer.OrdinalIgnoreCase), "Missing required packaged language: " + required);
            }

            Assert.AreEqual(paths.Length, paths.Distinct(StringComparer.OrdinalIgnoreCase).Count(), "Duplicate packaged language path.");
            return paths;
        }

        private static string ReadSource(string path)
        {
            return File.ReadAllText(Locate(path));
        }

        private static string Compact(string source)
        {
            return Regex.Replace(Regex.Replace(source, @"(?m)^\s*//[^\r\n]*", string.Empty), @"\s+", string.Empty);
        }

        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var signature = string.Join(@"\s+", declaration.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var start = Regex.Match(source, @"(?m)^(?<indent>[ \t]*)" + signature + @"\s*\(");

            Assert.IsTrue(start.Success, "Missing method: " + declaration);

            var tail = source.Substring(start.Index + start.Length);
            var end = Regex.Match(tail, @"(?m)^" + Regex.Escape(start.Groups["indent"].Value) + @"\}[ \t]*$");

            Assert.IsTrue(end.Success, "Missing end: " + declaration);
            return Compact(source.Substring(start.Index, start.Length + end.Index + end.Length));
        }

        private static string Between(string source, string begin, string end)
        {
            var start = source.IndexOf(Compact(begin), StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start: " + begin);

            var finish = source.IndexOf(Compact(end), start + Compact(begin).Length, StringComparison.Ordinal);

            Assert.IsTrue(finish >= 0, "Missing end: " + end);
            return source.Substring(start, finish - start);
        }

        private static void Require(string source, string token)
        {
            Assert.IsTrue(Compact(source).Contains(Compact(token)), "Missing: " + token);
        }

        private static void Reject(string source, string token)
        {
            Assert.IsFalse(Compact(source).Contains(Compact(token)), "Unexpected: " + token);
        }

        private static void RequireInOrder(string source, params string[] tokens)
        {
            var compact = Compact(source);
            var offset = 0;

            foreach (var token in tokens)
            {
                var part = Compact(token);
                var index = compact.IndexOf(part, offset, StringComparison.Ordinal);

                Assert.IsTrue(index >= 0, "Missing or out of order: " + token);

                offset = index + part.Length;
            }
        }

        private static string Apply()
        {
            return Member(Options, "private void btnApply_Click");
        }

        private static string PublishAssignment(string suffix)
        {
            return "MyLibrary.Color" + suffix + " = TextHelper.GetSafeString(pnl" + suffix + ".Tag);";
        }

        private static string WriteSetting(string suffix)
        {
            return "settingBatch.UpdateSetting(\"GlobalConfig\", \"EditTableData_" + suffix + "\", TextHelper.GetSafeString(pnl" + suffix + ".Tag));";
        }

        private static void RejectColorPublication(string source)
        {
            foreach (var suffix in ColorSuffixes)
            {
                Assert.IsFalse(Regex.IsMatch(Compact(source), @"MyLibrary\.Color" + suffix + @"=(?!=)"), "Unexpected publication of " + suffix);
            }

            Reject(source, "EditTableData_");
            Reject(source, "JasonQueryRepository.");
            Reject(source, Notification);
        }

        [TestMethod]
        public void TESM01_ExistingDesignerTabAndSixColorPairsArePresent()
        {
            var designer = ReadSource(OptionsDesigner);

            Require(designer, "this.c1DockingTab4.Controls.Add(this.tabTableEditSettings);");
            Require(designer, "this.tabTableEditSettings.Controls.Add(this.grpEditedColors);");
            Require(designer, "this.tabTableEditSettings.Text = \"Table Edit Settings\";");
            Require(designer, "this.grpEditedColors = new System.Windows.Forms.GroupBox();");

            foreach (var suffix in ColorSuffixes)
            {
                Require(designer, "this.grpEditedColors.Controls.Add(this.pnl" + suffix + ");");
                Require(designer, "this.grpEditedColors.Controls.Add(this.lbl" + suffix + ");");
                Require(designer, "private System.Windows.Forms.Panel pnl" + suffix + ";");
                Require(designer, "private System.Windows.Forms.Label lbl" + suffix + ";");
            }

            Reject(designer, "txtTemp");
        }

        [TestMethod]
        public void TESM02_ExistingGlobalKeysOwnerDrawAndProfileScopeRemain()
        {
            var main = ReadSource(Main);
            var draw = Member(Browser, "private void c1GridData_OwnerDrawCell");

            foreach (var suffix in ColorSuffixes)
            {
                Require(main, "MyLibrary.Color" + suffix + " = GetString(\"EditTableData_" + suffix + "\");");
                Require(draw, "ColorTranslator.FromHtml(MyLibrary.Color" + suffix + ")");
            }

            RequireInOrder(draw, "_modifiedCells.Contains(pp)", "_deletedRows.Contains(pp)", "_newRows.Contains(pp)", "_searchResultCells.Contains(pp)");

            Require(Member(Options, "private void btnRestoreDefaults_Click"), "AttributeKey <> 'GlobalConfig'");
            Require(Member(Options, "private void btnCopySettings_DropDownItemClicked"), "AttributeKey <> 'GlobalConfig'");
        }

        [TestMethod]
        public void TESM03_LoadInitializesDraftColorsFromCurrentGlobalSettings()
        {
            var load = Member(Options, "private void Form_Load");

            RequireInOrder(load, "LoadTableEditColors();", "_isFormLoadFinished = true;");

            var colors = Member(Options, "private void LoadTableEditColors");

            foreach (var suffix in ColorSuffixes)
            {
                Require(colors, "SetTableEditColorPanel(pnl" + suffix + ", MyLibrary.Color" + suffix + ");");
            }

            RejectColorPublication(colors);
        }

        [TestMethod]
        public void TESM04_SixPanelsUseSharedPickerAndOnlyUpdateLocalDraft()
        {
            var designer = ReadSource(OptionsDesigner);

            foreach (var suffix in ColorSuffixes)
            {
                Require(designer, "this.pnl" + suffix + ".Click += new System.EventHandler(this.TableEditColor_Click);");
            }

            var picker = Member(Options, "private void TableEditColor_Click");

            Require(picker, "ColorPickerDialogHelper.Show(this, panel.BackColor,");
            Require(picker, "SetTableEditColorPanel(panel, ColorPickerDialogHelper.ToHexRgb(selectedColor))");

            RejectColorPublication(picker);

            var draft = Member(Options, "private void SetTableEditColorPanel");

            Require(draft, "panel.BackColor = ColorTranslator.FromHtml(hexColor);");
            Require(draft, "panel.Tag = hexColor;");
            Require(draft, "_toolTip1.SetToolTip(panel,");

            RejectColorPublication(draft);

            Reject(draft, "RefreshTableEditStateMarkers(");
        }

        [TestMethod]
        public void TESM05_CancelAndCloseNeverPersistOrPublishTableEditColors()
        {
            //A real local-only draft must exist before the cancellation contract can pass.
            var picker = Member(Options, "private void TableEditColor_Click");
            var draft = Member(Options, "private void SetTableEditColorPanel");

            RejectColorPublication(picker);
            RejectColorPublication(draft);

            var close = Member(Options, "internal bool TryCloseFromTabHost");

            RequireInOrder(close, "CancelApplyAndCloseOptionsForm();", "TransferValueToMainForm(\"CloseOptionsTab`\");");

            var cancel = Member(Options, "private void CancelApplyAndCloseOptionsForm");

            foreach (var suffix in ColorSuffixes)
            {
                Assert.IsFalse(Regex.IsMatch(cancel, @"MyLibrary\.Color" + suffix + @"=(?!=)"), "Draft-only table colors must not be restored, because they were never published.");
            }

            Reject(cancel, "EditTableData_");
            Reject(cancel, Notification);
        }

        [TestMethod]
        public void TESM06_AllSixColorsUseTheExistingSettingsBatchAndPublishAfterCommit()
        {
            var apply = Apply();
            var beforeCommit = Between(apply, "var settingBatch = JasonQueryRepository.CreateSettingUpdateBatch();", "if(!settingBatch.Commit())");

            foreach (var suffix in ColorSuffixes)
            {
                Require(beforeCommit, WriteSetting(suffix));

                Assert.AreEqual(1, Regex.Matches(apply, Regex.Escape(Compact(WriteSetting(suffix)))).Count, suffix);

                Reject(beforeCommit, PublishAssignment(suffix));

                RequireInOrder(apply, "if(!settingBatch.Commit())", PublishAssignment(suffix), "TransferValueToMainForm(\"" + Notification + "\");");
            }

            Assert.AreEqual(1, Regex.Matches(apply, @"settingBatch\.Commit\(\)").Count);

            Reject(apply, "JasonQueryRepository.UpdateSetting(\"GlobalConfig\", \"EditTableData_");

            RequireInOrder(apply, "TransferValueToMainForm(\"" + Notification + "\");", "TransferValueToMainForm(\"CloseOptionsTab`\");");
        }

        [TestMethod]
        public void TESM07_FailedSettingsCommitReturnsWithoutColorPublicationOrNotification()
        {
            var apply = Apply();
            var failed = Between(apply, "if(!settingBatch.Commit())", "MyLibrary.EnableAutoReplace =");

            RequireInOrder(failed, "_isApplyAndClose = false;", "btnApply.Enabled = true;", "btnClose.Enabled = true;", "return;");

            var preSuccess = Between(apply, "private void btnApply_Click(", "MyLibrary.EnableAutoReplace =");

            foreach (var suffix in ColorSuffixes)
            {
                Assert.IsFalse(Regex.IsMatch(preSuccess, @"MyLibrary\.Color" + suffix + @"=(?!=)"), "Table edit color published before the successful commit branch: " + suffix);

                RequireInOrder(apply, "MyLibrary.EnableAutoReplace =", PublishAssignment(suffix));
            }

            Reject(preSuccess, Notification);
            Reject(failed, "CloseOptionsTab");

            Require(apply, "TransferValueToMainForm(\"" + Notification + "\");");
        }

        [TestMethod]
        public void TESM08_OptionsNotificationTargetsAllLiveHostedBrowsers()
        {
            var receiver = Member(Main, "private void ValueUpdated");

            RequireInOrder(receiver, "newValue.StartsWith(\"" + Notification + "\", StringComparison.Ordinal)", "sender is OptionsForm", "RefreshTableEditColorsForOpenBrowsers();");

            var refresh = Member(Main, "private void RefreshTableEditColorsForOpenBrowsers");

            Require(refresh, "tabControl1.TabPages");
            Require(refresh, "page.Control is SchemaBrowserForm browser");
            Require(refresh, "!browser.IsDisposed");
            Require(refresh, "!browser.Disposing");
            Require(refresh, "browser.RefreshTableEditColors();");

            Reject(refresh, "SelectedTab");
            Reject(refresh, "Application.OpenForms");
            Reject(refresh, "RefreshTableEditStateMarkers(");
            Reject(refresh, "RefreshTableData(");
        }

        [TestMethod]
        public void TESM09_BrowserColorRefreshIsRepaintOnlyAndNeverResetsTransactionState()
        {
            //The entire new method is intentionally small: no indirect reload or marker recalculation.
            var refresh = Member(Browser, "internal void RefreshTableEditColors");

            Assert.AreEqual(Compact(@"internal void RefreshTableEditColors()
            {
                if (IsDisposed || Disposing || c1GridData.IsDisposed)
                {
                    return;
                }

                c1GridData.Invalidate();
            }"), refresh, "A color change may invalidate the grid only; never rebuild edit markers or reload data.");

            Reject(refresh, "_tableAppliedEditsAwaitingCompletion");
            Reject(refresh, "RefreshTableEditStateMarkers");
        }

        [TestMethod]
        public void TESM10_OldBrowserSettingsUiFocusAndFourProviderRoutesRetire()
        {
            var directory = Path.GetDirectoryName(Locate(Browser));
            var sources = Directory.GetFiles(directory, "SchemaBrowserForm*.cs");

            Assert.IsTrue(sources.Length >= 7, "Expected Browser partial sources.");

            foreach (var path in sources)
            {
                var source = Compact(File.ReadAllText(path));
                var tokens = new[] { "tabSettings", "txtTemp", "grpEditedColors", "_colorPanelControls", "_panelColorSelectedName", "SelectColor_Click", "ApplySelectedTabColor" }.Concat(ColorSuffixes.Select(suffix => "pnl" + suffix)).Concat(ColorSuffixes.Select(suffix => "lbl" + suffix));

                foreach (var token in tokens)
                {
                    Assert.IsFalse(Regex.IsMatch(source, @"\b" + Regex.Escape(token) + @"\b"), Path.GetFileName(path) + ": legacy control or handler " + token);
                }
            }

            Reject(ReadSource(Forms + "SchemaBrowserForm.resx"), "tabSettings.Image");
        }

        [TestMethod]
        public void TESM11_PackagedLanguagesFollowOptionsOwnershipAndLocalizedLayout()
        {
            var ids = new[] { "tabTableEditSettings", "grpEditedColors" }.Concat(ColorSuffixes.Select(suffix => "lbl" + suffix)).ToArray();
            var legacyIds = new[] { "tabSettings", "grpEditedColors" }.Concat(ColorSuffixes.Select(suffix => "lbl" + suffix)).ToArray();

            foreach (var language in GetPackagedLanguagePaths())
            {
                var entries = XDocument.Load(Locate(language)).Descendants("language")
                    .Where(entry => (string)entry.Attribute("category") == "form"
                                     && (string)entry.Attribute("type") == "object"
                                     && (string)entry.Attribute("attribute") == "Text").ToArray();

                foreach (var id in ids)
                {
                    var matches = entries.Where(entry => (string)entry.Attribute("class") == "OptionsForm" && (string)entry.Attribute("id") == id).ToArray();

                    Assert.AreEqual(1, matches.Length, language + " " + id);
                    Assert.IsFalse(string.IsNullOrWhiteSpace((string)matches[0].Attribute("name")), language + " empty " + id);
                }

                Assert.IsFalse(entries.Any(entry => (string)entry.Attribute("class") == "SchemaBrowserForm" && legacyIds.Contains((string)entry.Attribute("id"))), language + " still owns old controls");
            }

            var layout = Member(Options, "private void ApplyLocalizedLayout");

            foreach (var suffix in ColorSuffixes)
            {
                Require(layout, "ControlLayoutHelper.PlaceRightOf(pnl" + suffix + ", lbl" + suffix + ", 3);");
            }
        }

        [TestMethod]
        public void TESM12_ExistingOptionsThemeAnchorAndResourceContractsRemain()
        {
            var designer = ReadSource(OptionsDesigner);
            var existingPages = new[] { "GlobalSettings", "SafetySettings", "UpdateSettings", "AutoReplace", "QueryEditor" };

            foreach (var page in existingPages)
            {
                Require(designer, "this.c1ThemeController1.SetTheme(this.pnl" + page + "Scroll, \"(none)\");");
                Require(designer, "this.c1ThemeController1.SetTheme(this.pnl" + page + "Content, \"(none)\");");
            }

            foreach (var page in new[] { "GlobalSettings", "SafetySettings", "QueryEditor" })
            {
                Require(designer, "this.pnl" + page + "Content.Anchor = ((System.Windows.Forms.AnchorStyles)(System.Windows.Forms.AnchorStyles.Top | System.Windows.Forms.AnchorStyles.Left));");
            }

            Require(designer, "this.c1ThemeController1.SetTheme(this.splitContainerAutoReplace.Panel1, \"(none)\");");
            Require(designer, "this.c1ThemeController1.SetTheme(this.splitContainerAutoReplace.Panel2, \"(none)\");");
            Require(designer, "this.btnHelp_EnableSqlNavigator.Image = ((System.Drawing.Image)(resources.GetObject(\"btnHelp_SelectCurrentSqlBlock.Image\")));");

            Require(Member(Options, "private void ApplyOptionsPageBackgrounds"), "tabTableEditSettings.BackColor = pageBackColor;");

            var document = XDocument.Load(Locate(OptionsResources));
            var duplicates = document.Root.Elements().Where(e => e.Name.LocalName == "data" || e.Name.LocalName == "metadata").GroupBy(e => e.Name.LocalName + ":" + (string)e.Attribute("name")).Where(group => group.Count() > 1).ToArray();

            Assert.AreEqual(0, duplicates.Length, "Unexpected duplicate resource metadata: " + string.Join(", ", duplicates.Select(group => group.Key)));
        }

        [TestMethod]
        public void TESM13_EditorSettingsReachOnlyLiveExactQueryFormsWithoutSharedMailbox()
        {
            var receiver = Member(Main, "private void ValueUpdated");
            var settings = Between(receiver, "else if (newValue.StartsWith(\"ReloadQueryEditorSetting`\"", "else if (newValue.StartsWith(\"F7EditorStructuralDdl`\"");
            var dispatch = Member(Main, "private void ReloadQueryEditorSettingsForOpenEditors");
            var reload = Member(Forms + "QueryForm.cs", "internal void ReloadQueryEditorSettingsFromHost");

            RequireInOrder(settings, "ApplySharedSqlNavigatorPreference();", "ReloadQueryEditorSettingsForOpenEditors();");

            Reject(settings, "GlobalTemp5");

            RequireInOrder(dispatch, ".Where(page => page.Control is QueryForm).ToArray()", "foreach (var page in pages)", "ContainsTabPage(page)", "page.Control is QueryForm query", "!query.IsDisposed", "!query.Disposing", "string.Equals(page.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal)", "query.ReloadQueryEditorSettingsFromHost()");

            Reject(dispatch, "SchemaBrowserForm");
            Reject(dispatch, "SqlHistoryForm");
            Reject(dispatch, "GlobalTemp5");

            RequireInOrder(reload, "if (!_isFormLoadFinished || IsDisposed || Disposing || InvokeRequired)", "return;", "ReloadQueryEditorSetting();");

            Reject(ReadSource(Forms + "QueryForm.cs"), "GlobalTemp5.StartsWith(\"ReloadQueryEditorSetting`\"");
        }

        [TestMethod]
        public void TESM14_ApplicationBrowserCloseDoesNotWaitForOrMutateTransactionMailbox()
        {
            var close = Member(Main, "private bool BeforeCloseApplication");
            var confirm = Member(Main, "private bool TryConfirmApplicationBrowserClose");

            RequireInOrder(close, "MainForm.Close.TransactionCheck", "var recoveryCloseApproved", "MainForm.Close.SchemaBrowserCheck", "if (!TryConfirmApplicationBrowserClose())", "return false;", "if (recoveryCloseApproved)");

            Reject(close, "CloseSchemaBrowserForm`");
            Reject(ReadSource(Browser), "CloseSchemaBrowserForm`");

            foreach (var token in new[] { "Application.DoEvents(", "MyGlobal.GlobalTemp", "InfoFromMDIForm", "CommitRollbackCheck", "ClearTableEditTrackingState(", "RemoveClosedTabPage(", "Dispose(", "Commit(", "Rollback(" })
            {
                Reject(confirm, token);
            }

            Require(Member(Browser, "private void tmrMother2Child_Tick"), "HandleBrowserTransactionCompleted();");
        }

        [TestMethod]
        public void TESM15_ApplicationBrowserCloseConfirmsExactLiveTargetsWithoutRemovingOrSkippingThem()
        {
            var confirm = Member(Main, "private bool TryConfirmApplicationBrowserClose");
            var identity = Member(Main, "private bool IsCurrentApplicationBrowserCloseTarget");

            RequireInOrder(confirm, ".Where(page => page.Control is SchemaBrowserForm)", "Page = page", "Browser = (SchemaBrowserForm)page.Control", "Identity = page.AccessibleDescription", ".ToArray();", "foreach (var target in targets)", "if (!IsCurrentApplicationBrowserCloseTarget(target.Page, target.Browser, target.Identity)", "|| !target.Browser.TryConfirmTabClose()", "|| !IsCurrentApplicationBrowserCloseTarget(target.Page, target.Browser, target.Identity)", "return false;", "Count(page => page.Control is SchemaBrowserForm) == targets.Length", "targets.All(target => IsCurrentApplicationBrowserCloseTarget(target.Page, target.Browser, target.Identity))");

            Reject(confirm, "SelectedTab");
            Reject(confirm, "continue;");

            RequireInOrder(identity, "!IsDisposed", "!Disposing", "!browser.IsDisposed", "!browser.Disposing", "!browser.InvokeRequired", "ContainsTabPage(page)", "ReferenceEquals(page.Control, browser)", "!string.IsNullOrEmpty(identity)", "string.Equals(page.AccessibleDescription, identity, StringComparison.Ordinal)", "string.Equals(browser.AccessibleDescription, identity, StringComparison.Ordinal)");
        }

        [TestMethod]
        public void TESM16_BothBrowserCloseEntriesPreserveLocalEditsAndExistingTransactionRecoveryAndSaveGates()
        {
            var individual = Member(Main, "private bool TryCloseTabPage");
            var confirm = Member(Browser, "internal bool TryConfirmTabClose");
            var close = Member(Main, "private bool BeforeCloseApplication");

            RequireInOrder(individual, "if (targetControl is SchemaBrowserForm schemaBrowser)", "if (!schemaBrowser.TryConfirmTabClose())", "return false;", "RemoveClosedTabPage(tabPage);");
            RequireInOrder(confirm, "if (!HasPendingTableEditChanges())", "return true;", "MessageBox.Show(this", "if (result != DialogResult.Yes)", "return false;", "if (IsDisposed || Disposing)", "return false;", "return true;");

            foreach (var token in new[] { "_modifiedCells.Clear(", "ClearTableEditTrackingState(", "RefreshTableData(", "Commit(", "Rollback(" })
            {
                Reject(confirm, token);
            }

            RequireInOrder(close, "MyGlobal.CommitRollbackCheck = -1;", "CloseQueryFormAndCheckCommit`", "if (MyGlobal.CommitRollbackCheck == 2)", "return false;", "if (!TryConfirmApplicationBrowserClose())", "if (recoveryCloseApproved)", "ReleaseRecoveryConnectionBeforeExit();", "if (TransactionRecoveryState.Current.IsRequired)", "TryPersistDirtyEditorBackupsBeforeClose() && !TransactionRecoveryState.Current.IsRequired", "return CloseTabBeforeCloseApplication() && !TransactionRecoveryState.Current.IsRequired;", "finally", "MyGlobal.CommitRollbackCheck = -1;", "_isClosingApplication = false;");
        }

        [TestMethod]
        public void TESM17_OptionsApplyCancelAndHostCloseShareOneBusyLifetime()
        {
            var apply = Member(Options, "private void btnApply_Click");
            var close = Member(Options, "internal bool TryCloseFromTabHost");
            var timer = Member(Options, "private void tmrMother2Child_Tick");
            var hostClose = Member(Main, "private bool TryCloseTabPage");

            RequireInOrder(apply, "IsOptionsCloseInProgress(this)", "!ValidateUpdateMetadataSettings()", "using var closeVisualScope = CloseVisualHost?.BeginOptionsCloseVisualScope(this);", "Cursor = Cursors.WaitCursor;", "if (!settingBatch.Commit())", "CloseVisualHost?.BeginOptionsCloseRedraw(this);", "TransferValueToMainForm(\"ReloadTableEditColors`\");", "TransferValueToMainForm(\"ReloadLocalization`\");", "TransferValueToMainForm(\"CloseOptionsTab`\");");
            RequireInOrder(close, "IsOptionsCloseInProgress(this)", "using var closeVisualScope = CloseVisualHost?.BeginOptionsCloseVisualScope(this);", "CloseVisualHost?.BeginOptionsCloseRedraw(this);", "CancelApplyAndCloseOptionsForm();", "TransferValueToMainForm(\"CloseOptionsTab`\");");

            Require(Member(Options, "private void btnClose_Click"), "TryCloseFromTabHost();");

            RequireInOrder(timer, "StartsWith(\"CloseOptionsTab\", StringComparison.Ordinal)", "MyGlobal.GlobalTemp = string.Empty;", "TryCloseFromTabHost();", "return;");

            Require(hostClose, "return optionsForm.TryCloseFromTabHost() && !ContainsTabPage(tabPage);");

            var failed = Between(apply, "if (!settingBatch.Commit())", "CloseVisualHost?.BeginOptionsCloseRedraw(this);");

            RequireInOrder(failed, "_isApplyAndClose = false;", "btnApply.Enabled = true;", "btnClose.Enabled = true;", "return;");

            Reject(failed, "TransferValueToMainForm(");
        }

        [TestMethod]
        public void TESM18_OptionsVisualScopeOnlyOwnsAnExactLiveHostedPage()
        {
            var begin = Member(Main, "internal IDisposable BeginOptionsCloseVisualScope");
            var scope = Between(Compact(ReadSource(Main)), "private sealed class OptionsCloseVisualScope : IDisposable", "private FileOpeningRedrawScope BeginFileOpeningRedraw()");

            RequireInOrder(Member(Main, "private TabPage CreateNewTabCore"), "new OptionsForm", "CloseVisualHost = this", "_optionsForm.ValueUpdated += ValueUpdated;", "tabControl1.TabPages.Add(tabPage);");
            RequireInOrder(begin, "InvokeRequired", "_isClosingApplication", "_optionsCloseVisualScope != null", "ReferenceEquals(target.Control, optionsForm)", "!string.IsNullOrEmpty(target.AccessibleDescription)", "string.Equals(target.AccessibleDescription, optionsForm.AccessibleDescription, StringComparison.Ordinal)", "new OptionsCloseVisualScope(this, page, optionsForm)", "_optionsCloseVisualScope = scope;", "scope.BeginBusy();", "return scope;", "catch (Exception ex)", "scope.Dispose();");
            RequireInOrder(scope, "_previousUseWaitCursor = Application.UseWaitCursor;", "_previousCursor = Cursor.Current;", "Application.UseWaitCursor = true;", "Cursor.Current = Cursors.WaitCursor;");
            RequireInOrder(scope, "_owner._fileOpeningRedrawScope != null", "_owner._queryEditorCloseVisualScope?.IsActive == true", "_owner.ContainsTabPage(_page)", "ReferenceEquals(_owner.tabControl1.SelectedTab, _page)", "ReferenceEquals(_page.Control, _options)", "var host = _owner.tabControl1;", "host.IsHandleCreated", "var handle = host.Handle;", "host.Handle != handle", "_redrawHandle = handle;", "SendRedrawMessage(_redrawHandle, SetRedrawMessage, IntPtr.Zero, IntPtr.Zero);");

            Require(Member(Main, "private FileOpeningRedrawScope BeginFileOpeningRedraw"), "_optionsCloseVisualScope != null");
        }

        [TestMethod]
        public void TESM19_RedrawAndBusyAreRestoredEvenOnErrorWithoutChangingOtherWindows()
        {
            var scope = Between(Compact(ReadSource(Main)), "private sealed class OptionsCloseVisualScope : IDisposable", "private FileOpeningRedrawScope BeginFileOpeningRedraw()");
            var resume = Between(scope, "internal void ResumeRedraw()", "public void Dispose()");
            var dispose = scope.Substring(scope.IndexOf("publicvoidDispose()", StringComparison.Ordinal));

            RequireInOrder(resume, "var handle = _redrawHandle;", "_redrawHandle = IntPtr.Zero;", "if (handle == IntPtr.Zero)", "return;", "host.IsHandleCreated && host.Handle == handle", "SendRedrawMessage(handle, SetRedrawMessage, new IntPtr(1), IntPtr.Zero);", "host.Invalidate(true);", "host.Update();");

            Reject(resume, "host.Visible");

            RequireInOrder(dispose, "if (_disposed)", "return;", "_disposed = true;", "try", "ResumeRedraw();", "finally", "Application.UseWaitCursor = _previousUseWaitCursor;", "finally", "Cursor.Current = _previousCursor;", "finally", "ReferenceEquals(_owner._optionsCloseVisualScope, this)", "_owner._optionsCloseVisualScope = null;");

            foreach (var token in new[] { "Application.DoEvents(", "Task.Run(", "Thread.Sleep(", "BeginInvoke(", "LockWindowUpdate(", "Controls.Clear(", ".Enabled = false", ".Visible = false" })
            {
                Reject(scope, token);
            }
        }

        [TestMethod]
        public void TESM20_PendingBrowserSettingsFinishBeforeRemovingOptionsWithoutWaitingForTimerOrder()
        {
            var receiver = Member(Main, "private void ValueUpdated");
            var route = Between(receiver, "else if (newValue.StartsWith(\"CloseOptionsTab`\", StringComparison.Ordinal))", "else if (newValue.StartsWith(\"CloseEmptyTab`\", StringComparison.Ordinal))");
            var dispatch = Member(Main, "private void ApplyPendingBrowserLocalizationBeforeOptionsClose");
            var direct = Member(Browser, "internal void ApplyPendingLocalizationBeforeOptionsClose");
            var runtime = Member(Browser, "private void ApplyPendingRuntimeLocalization");

            RequireInOrder(route, "ReferenceEquals(page.Control, optionsForm)", "if (IsOptionsCloseInProgress(optionsForm))", "ApplyPendingBrowserLocalizationBeforeOptionsClose();", "ContainsTabPage(tabPage)", "ReferenceEquals(tabPage.Control, optionsForm)", "RemoveClosedTabPage(tabPage);", "RemoveClosedOptionsLocalizationRecipient(closingIdentity);");
            RequireInOrder(dispatch, ".Where(page => page.Control is SchemaBrowserForm).ToArray();", "ContainsTabPage(page)", "!browser.IsDisposed", "!browser.Disposing", "string.Equals(page.AccessibleDescription, browser.AccessibleDescription, StringComparison.Ordinal)", "browser.ApplyPendingLocalizationBeforeOptionsClose();");
            RequireInOrder(direct, "!_isFormLoadFinished", "IsDisposed", "Disposing", "InvokeRequired", "ApplyPendingRuntimeLocalization(true);");
            RequireInOrder(runtime, "message.StartsWith(command, StringComparison.Ordinal)", "message.Substring(command.Length).Split(';')", "forOptionsClose ? !recipients.Contains(AccessibleDescription, StringComparer.Ordinal)", "!string.Equals(recipients[0], AccessibleDescription, StringComparison.Ordinal)", "MyGlobal.InfoFromReloadLocalization = message.Replace", "ApplyLocalizationSetting();", "ApplyGridInteractionDirection();");

            Require(Member(Browser, "private void tmrMother2Child_Tick"), "ApplyPendingRuntimeLocalization(false);");
        }

        [TestMethod]
        public void TESM21_RuntimeLocalizationDoesNotForceIntermediatePaintOrAlterDatabaseSafety()
        {
            var runtime = Member(Browser, "private void ApplyPendingRuntimeLocalization");
            var settings = Member(Browser, "private void ApplyLocalizationSetting");
            var dispatch = Member(Main, "private void ApplyPendingBrowserLocalizationBeforeOptionsClose");

            Require(settings, "if (!_isFormLoadFinished) { Refresh(); }");

            RequireInOrder(runtime, "SchemaBrowser.RuntimeLocalization", "ApplyLocalizationSetting();", "ApplyGridInteractionDirection();", "if (Visible)", "Invalidate(true);", "finally", "Cursor = Cursors.Default;");

            Reject(runtime, "Refresh();");

            RequireInOrder(dispatch, "catch (Exception ex)", "_optionsCloseVisualScope?.ResumeRedraw();", "TraceLogger.LogError(", "ExceptionDialogService.Show(this, ex);");

            foreach (var token in new[] { "Application.DoEvents(", "InfoFromMDIForm", "MyGlobal.GlobalTemp", "CommitRollbackCheck", "RefreshTableData(", "QueueTransactionDataReload(", "ClearTableEditTrackingState(", "TransactionRecoveryState.", ".Commit(", ".Rollback(", "ExecuteNonQuery(", "pnlOutdated.Visible =" })
            {
                Reject(runtime + dispatch, token);
            }
        }

        [TestMethod]
        public void TESM22_ClosedOptionsRecipientIsRemovedWithoutDroppingOtherLocalizationRecipients()
        {
            var receiver = Member(Main, "private void ValueUpdated");
            var cleanup = Member(Main, "private static void RemoveClosedOptionsLocalizationRecipient");
            var route = Between(receiver, "else if (newValue.StartsWith(\"ReloadLocalization`\", StringComparison.Ordinal))", "else if (newValue.StartsWith(\"TransferSelectSQL`\", StringComparison.Ordinal))");

            RequireInOrder(route, "supportsLocalizationReload", "ReferenceEquals(localizationTarget, sender)", "sender is OptionsForm closingOptions", "IsOptionsCloseInProgress(closingOptions)", "sbInfo.Append");
            RequireInOrder(cleanup, "message.StartsWith(command, StringComparison.Ordinal)", "message.Substring(command.Length).Split(';')", "!recipients.Contains(identity, StringComparer.Ordinal)", "recipients.Where(recipient => !string.IsNullOrEmpty(recipient) && !string.Equals(recipient, identity, StringComparison.Ordinal)).ToArray()", "MyGlobal.InfoFromReloadLocalization = remaining.Length == 0 ? string.Empty");

            Reject(cleanup, "InfoFromMDIForm");
            Reject(cleanup, "MyGlobal.GlobalTemp");
        }

        [TestMethod]
        public void TESM23_InteractiveLocalizationPreviewBeginsBeforeDispatchAndWaitsForExactReceipt()
        {
            var change = Member(Options, "private bool TryDispatchPendingLocalizationPreview");
            var pending = Member(Options, "private bool HasPendingLocalizationPreviewReceipt");

            RequireInOrder(change, "!CheckLocalizationFileExist(true)", "LocalizationHelper.Localization == localization", "var previewVersion = ++_localizationPreviewVersion;", "_isDispatchingLocalizationPreview = true;", "BeginLocalizationPreviewBusy();", "LocalizationHelper.Localization = localization;", "TransferValueToMainForm(\"ReloadLocalization`\");", "catch", "EndLocalizationPreviewBusy();", "throw;", "finally", "_isDispatchingLocalizationPreview = false;", "previewVersion == _localizationPreviewVersion && !HasPendingLocalizationPreviewReceipt()", "EndLocalizationPreviewBusy();");
            RequireInOrder(pending, "MyGlobal.InfoFromReloadLocalization", "!string.IsNullOrEmpty(AccessibleDescription)", "message.StartsWith(command, StringComparison.Ordinal)", "message.Substring(command.Length).Split(';').Contains(AccessibleDescription, StringComparer.Ordinal)");
        }

        [TestMethod]
        public void TESM24_OnlyTheExactPreviewSenderReceivesLocalizationLast()
        {
            var receiver = Member(Main, "private void ValueUpdated");
            var route = Between(receiver, "else if (newValue.StartsWith(\"ReloadLocalization`\", StringComparison.Ordinal))", "else if (newValue.StartsWith(\"TransferSelectSQL`\", StringComparison.Ordinal))");

            RequireInOrder(route, "supportsLocalizationReload", "sender is OptionsForm closingOptions", "IsOptionsCloseInProgress(closingOptions)", "ReferenceEquals(localizationTarget, sender) && sender is OptionsForm previewOptions", "previewOptions.IsLocalizationPreviewInProgress", "string.Equals(tabAccessibleDescription, previewOptions.AccessibleDescription, StringComparison.Ordinal)", "localizationPreviewRecipient = tabAccessibleDescription;", "else", "sbInfo.Append", "if (!string.IsNullOrEmpty(localizationPreviewRecipient))", "sbInfo.Append", "var info = sbInfo.ToString();", "MyGlobal.InfoFromReloadLocalization =");
        }

        [TestMethod]
        public void TESM25_PreviewBusyLastsThroughOptionsApplyAndEndsBeforeCloseScopeOrDisposal()
        {
            var timer = Member(Options, "private void tmrMother2Child_Tick");
            var apply = Member(Options, "private void btnApply_Click");
            var close = Member(Options, "internal bool TryCloseFromTabHost");

            RequireInOrder(timer, "_isDispatchingLocalizationPreview || _isApplyingLocalizationPreview", "return;", "var preview = _localizationPreviewBusyScope;", "RemoveMissingOptionsPreviewLocalizationRecipients(this);", "if (HasPendingLocalizationPreviewReceipt())", "preview.EnsureBusy();", "if (sTemp != AccessibleDescription)", "return;", "MyGlobal.InfoFromReloadLocalization = MyGlobal.InfoFromReloadLocalization.Replace", "_isApplyingLocalizationPreview = preview != null", "try", "ApplyLocalizationSetting();", "finally", "_isApplyingLocalizationPreview = false;", "ReferenceEquals(preview, _localizationPreviewBusyScope)", "previewVersion == _localizationPreviewVersion", "EndLocalizationPreviewBusy();");
            RequireInOrder(apply, "EndLocalizationPreviewBusy();", "BeginOptionsCloseVisualScope(this);");
            RequireInOrder(close, "EndLocalizationPreviewBusy();", "BeginOptionsCloseVisualScope(this);");

            Require(Compact(ReadSource(Options)), "Disposed += (sender, e) => EndLocalizationPreviewBusy();");

            RequireInOrder(Member(Options, "private void EndLocalizationPreviewBusy"), "var scope = _localizationPreviewBusyScope;", "_localizationPreviewBusyScope = null;", "scope?.Dispose();");
        }

        [TestMethod]
        public void TESM26_PreviewOwnsOnlyWorkspaceCursorAndPreservesLiveLocalizationRecipients()
        {
            var scope = Between(Compact(ReadSource(Options)), "private sealed class LocalizationPreviewBusyScope : IDisposable", "private bool CheckLocalizationFileExist");
            var cleanup = Member(Main, "internal void RemoveMissingOptionsPreviewLocalizationRecipients");

            RequireInOrder(scope, "_owner.Disposing || Application.UseWaitCursor", "if (!_ownsLocalWaitState)", "_previousOptionsWaitCursor = _owner.UseWaitCursor;", "_previousHostWaitCursor = _host?.UseWaitCursor == true;", "_previousCursor = Cursor.Current;", "_ownsLocalWaitState = true;", "_host.UseWaitCursor = true;", "_owner.UseWaitCursor = true;", "IsPointerInActiveWorkspace()", "Cursor.Current = Cursors.WaitCursor;", "public void Dispose()", "if (_disposed)", "_disposed = true;", "_ownsLocalWaitState && !Application.UseWaitCursor", "_host.UseWaitCursor = _previousHostWaitCursor;", "_owner.UseWaitCursor = _previousOptionsWaitCursor;", "Cursor.Current = _previousCursor;");
            RequireInOrder(cleanup, "!optionsForm.IsLocalizationPreviewInProgress", "!page.Control.IsDisposed", "!page.Control.Disposing", "string.Equals(page.AccessibleDescription, page.Control.AccessibleDescription, StringComparison.Ordinal)", "ReferenceEquals(page.Control, optionsForm)", "message.StartsWith(command, StringComparison.Ordinal)", "new HashSet<string>(livePages.Select(page => page.AccessibleDescription), StringComparer.Ordinal)", "recipients.Where(liveIdentities.Contains).ToArray()", "remaining.Length != recipients.Length", "MyGlobal.InfoFromReloadLocalization = remaining.Length == 0");

            foreach (var token in new[] { "Application.UseWaitCursor =", "Application.DoEvents(", "Thread.Sleep(", "SendRedrawMessage(", "MyGlobal.InfoFromMDIForm", "MyGlobal.GlobalTemp", "CommitRollbackCheck", "RefreshTableData(", "ExecuteNonQuery(", ".Commit(", ".Rollback(" })
            {
                Reject(scope + cleanup, token);
            }
        }

        [TestMethod]
        public void TESM27_LocalizationSelectionReturnsBeforeDispatchUntilNativeDropdownIsClosed()
        {
            var selection = Member(Options, "private void cboLocalization_SelectedIndexChanged");
            var dispatch = Member(Options, "private bool TryDispatchPendingLocalizationPreview");
            var timer = Member(Options, "private void tmrMother2Child_Tick");

            RequireInOrder(selection, "!_isFormLoadFinished", "IsDisposed", "Disposing", "_isDispatchingLocalizationPreview", "_isApplyAndClose", "IsOptionsCloseInProgress(this)", "_pendingLocalizationPreview = cboLocalization.Text;");
            RequireInOrder(timer, "StartsWith(\"CloseOptionsTab\", StringComparison.Ordinal)", "TryCloseFromTabHost();", "return;", "if (TryDispatchPendingLocalizationPreview())", "return;", "var preview = _localizationPreviewBusyScope;");
            RequireInOrder(dispatch, "!_isFormLoadFinished", "IsDisposed", "Disposing", "_isApplyAndClose", "_isDispatchingLocalizationPreview", "_isApplyingLocalizationPreview", "IsOptionsCloseInProgress(this)", "string.IsNullOrEmpty(_pendingLocalizationPreview)", "cboLocalization.DroppedDown", "return false;", "var localization = _pendingLocalizationPreview;", "_pendingLocalizationPreview = null;", "string.Equals(localization, cboLocalization.Text, StringComparison.Ordinal)", "!CheckLocalizationFileExist(true)", "LocalizationHelper.Localization == localization", "return false;", "BeginLocalizationPreviewBusy();", "LocalizationHelper.Localization = localization;", "TransferValueToMainForm");

            foreach (var token in new[] { "BeginLocalizationPreviewBusy(", "TransferValueToMainForm(", "CheckLocalizationFileExist(", "LocalizationHelper.Localization =" })
            {
                Reject(selection, token);
            }

            foreach (var token in new[] { "Application.DoEvents(", "Thread.Sleep(", "Task.Delay(", "Task.Run(", "CloseDropDown(", "BeginInvoke(" })
            {
                Reject(selection + dispatch, token);
            }
        }

        [TestMethod]
        public void TESM28_PendingPreviewCannotOverrideApplyCancelOrFailedSettingsCommit()
        {
            var close = Member(Options, "internal bool TryCloseFromTabHost");
            var cancel = Member(Options, "private void CancelApplyAndCloseOptionsForm");
            var apply = Member(Options, "private void btnApply_Click");
            var failed = Between(apply, "if (!settingBatch.Commit())", "CloseVisualHost?.BeginOptionsCloseRedraw(this);");
            var failureBody = Between(failed, "if (!settingBatch.Commit())", "return;");

            RequireInOrder(close, "_pendingLocalizationPreview = null;", "EndLocalizationPreviewBusy();", "BeginOptionsCloseVisualScope(this)", "CancelApplyAndCloseOptionsForm();");
            RequireInOrder(cancel, "TextHelper.GetSafeString(cboLocalization.Tag) == LocalizationHelper.Localization", "return;", "LocalizationHelper.Localization = TextHelper.GetSafeString(cboLocalization.Tag);", "TransferValueToMainForm(\"ReloadLocalization`\");");

            Reject(cancel, "TextHelper.GetSafeString(cboLocalization.Tag) == cboLocalization.Text");

            RequireInOrder(apply, "if (!settingBatch.Commit())", "_isApplyAndClose = false;", "return;", "_pendingLocalizationPreview = null;", "CloseVisualHost?.BeginOptionsCloseRedraw(this);", "if (CheckLocalizationFileExist())", "if (cboLocalization.Text != TextHelper.GetSafeString(cboLocalization.Tag))", "JasonQueryRepository.UpdateSetting(\"GlobalConfig\", \"Localization\", cboLocalization.Text);", "}", "LocalizationHelper.Localization = cboLocalization.Text;", "TransferValueToMainForm(\"ReloadLocalization`\");");
            RequireInOrder(failed, "_isApplyAndClose = false;", "return;", "}", "_pendingLocalizationPreview = null;");

            Reject(failureBody, "_pendingLocalizationPreview = null;");
        }
    }
}
