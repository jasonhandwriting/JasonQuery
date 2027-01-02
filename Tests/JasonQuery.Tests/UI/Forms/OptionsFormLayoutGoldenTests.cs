using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Designer source contracts. Actual C1 layout, DPI and clipping require Windows GUI qualification.
    [TestClass]
    [TestCategory("OPTIONSLAYOUT")]
    public sealed class OptionsFormLayoutGoldenTests
    {
        private const string Splitter = "splitContainerAutoReplace";

        private static string Form(string name)
        {
            var relative = Path.Combine("JasonQuery", "UI", "Forms", name);

            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                for (var directory = new DirectoryInfo(origin); directory != null; directory = directory.Parent)
                {
                    var path = Path.Combine(directory.FullName, relative);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }
                }
            }

            Assert.Fail("Source file not found: " + relative);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty).Replace("this.", string.Empty);
        }

        private static void Has(string source, string expected)
        {
            Assert.IsTrue(Compact(source).Contains(Compact(expected)), "Missing contract: " + expected);
        }

        private static void Lacks(string source, string unexpected)
        {
            Assert.IsFalse(Compact(source).Contains(Compact(unexpected)), "Unexpected contract: " + unexpected);
        }

        private static string Property(string designer, string control, string property)
        {
            var pattern = @"(?<![\w.])" + Regex.Escape(control + "." + property) + @"=([^;]+);";
            var match = Regex.Match(Compact(designer), pattern);

            return match.Success ? match.Groups[1].Value : string.Empty;
        }

        private static void Anchor(string designer, string control, params string[] edges)
        {
            var actual = Property(designer, control, "Anchor");

            //WinForms default anchor is Top | Left and may be omitted by the Designer.
            if (actual.Length == 0)
            {
                actual = "AnchorStyles.Top|AnchorStyles.Left";
            }

            foreach (var edge in new[] { "Top", "Bottom", "Left", "Right" })
            {
                Assert.AreEqual(Array.IndexOf(edges, edge) >= 0, actual.Contains("AnchorStyles." + edge), control + " anchor: " + edge);
            }
        }

        private static int Number(string designer, string control, string property)
        {
            var value = Property(designer, control, property);

            Assert.IsTrue(int.TryParse(value, out var result), "Missing numeric property: " + control + "." + property);
            return result;
        }

        private static int[] Pair(string designer, string control, string property, string type)
        {
            var value = Property(designer, control, property);
            var match = Regex.Match(value, @"^newSystem\.Drawing\." + type + @"\((-?\d+),(-?\d+)\)$");

            Assert.IsTrue(match.Success, "Missing geometry: " + control + "." + property);
            return new[] { int.Parse(match.Groups[1].Value), int.Parse(match.Groups[2].Value) };
        }

        private static void AssertChild(string designer, string parent, string child)
        {
            Has(designer, parent + ".Controls.Add(" + child + ");");
        }

        private static void AssertDirectOwner(string designer, string parent, string child)
        {
            var pattern = @"([A-Za-z_]\w*(?:\.[A-Za-z_]\w*)*)\.Controls\.Add\(" + Regex.Escape(child) + @"\);";
            var matches = Regex.Matches(Compact(designer), pattern);

            Assert.AreEqual(1, matches.Count, "Expected exactly one owner for " + child);
            Assert.AreEqual(parent, matches[0].Groups[1].Value, "Unexpected owner for " + child);
        }

        [TestMethod]
        public void OPTIONSLAYOUT01_ExistingUpdateAndAutoReplaceChildrenAndEventsRemain()
        {
            var d = Form("OptionsForm.Designer.cs");

            foreach (var child in new[] { "rdoCheckOnly", "grpCheckOnly", "rdoDonotCheck" })
            {
                AssertChild(d, "grpCheckForUpdate", child);
            }

            foreach
            (
                var child in new[]
                {
                    "rdoUpdateSourceOfficialWebsite", "rdoUpdateSourceGitHub", "rdoUpdateSourceLocal",
                    "lblOfficialWebsiteUpdateUrl", "lblGitHubUpdateUrl", "btnHelp_LocalUpdateFolder",
                    "txtLocalFolder", "btnBrowseLocalFolder", "btnLocalFolderOpenFolder"
                }
            )
            {
                AssertChild(d, "grpUpdateInformationSource", child);
            }

            foreach (var child in new[] { "c1GridAutoReplaceInfo", "btnAddAutoReplace", "btnEditAutoReplace", "btnDeleteAutoReplace" })
            {
                AssertChild(d, "grpDefinitionAutoReplace", child);
            }

            foreach (var child in new[] { "txtKeyword", "editorAutoReplace", "btnSaveAutoReplace", "btnCancelAutoReplace", "btnClearAutoReplace", "lblKeyword", "lblReplacement", "lblSymbolTips", "btnHelp_Symbol" })
            {
                AssertChild(d, "grpModifyDefinitionAutoReplace", child);
            }

            Has(d, "btnAddAutoReplace.Click += new System.EventHandler(btnAdd_Click);");
            Has(d, "btnEditAutoReplace.Click += new System.EventHandler(btnEdit_Click);");
            Has(d, "btnDeleteAutoReplace.Click += new System.EventHandler(btnDeleteAutoReplace_Click);");
            Has(d, "btnSaveAutoReplace.Click += new System.EventHandler(btnSaveAutoReplace_Click);");
            Has(d, "btnCancelAutoReplace.Click += new System.EventHandler(btnCancel_Click);");
            Has(d, "btnClearAutoReplace.Click += new System.EventHandler(btnClear_Click);");
            Has(d, "chkShowFilterRowAutoReplace.CheckedChanged += new System.EventHandler(chkShowFilterRow_CheckedChanged);");
            Has(d, "btnBrowseLocalFolder.Click += new System.EventHandler(btnBrowseLocalFolder_Click);");
            Has(d, "btnLocalFolderOpenFolder.Click += new System.EventHandler(btnLocalFolderOpenFolder_Click);");
        }

        [TestMethod]
        public void OPTIONSLAYOUT02_UpdateGroupsShareAvailablePageWidthAndBalancedMargins()
        {
            var d = Form("OptionsForm.Designer.cs");
            var page = Pair(d, "pnlUpdateSettingsContent", "Size", "Size");
            var left = Pair(d, "grpCheckForUpdate", "Location", "Point")[0];
            var first = Pair(d, "grpCheckForUpdate", "Size", "Size")[0];
            var second = Pair(d, "grpUpdateInformationSource", "Size", "Size")[0];

            AssertDirectOwner(d, "pnlUpdateSettingsContent", "grpCheckForUpdate");
            AssertDirectOwner(d, "pnlUpdateSettingsContent", "grpUpdateInformationSource");

            Anchor(d, "grpCheckForUpdate", "Top", "Left", "Right");
            Anchor(d, "grpUpdateInformationSource", "Top", "Left", "Right");

            Assert.AreEqual(left, Pair(d, "grpUpdateInformationSource", "Location", "Point")[0]);
            Assert.AreEqual(first, second, "Both Update Settings groups must have the same width.");

            var right = page[0] - left - first;

            Assert.IsTrue(left >= 0 && right >= 0 && Math.Abs(left - right) <= 4 && right <= 24, "Do not preserve the original large right-anchor gap.");

            Anchor(d, "grpCheckOnly", "Top", "Left", "Right");

            var nestedLeft = Pair(d, "grpCheckOnly", "Location", "Point")[0];
            var nestedWidth = Pair(d, "grpCheckOnly", "Size", "Size")[0];

            Assert.IsTrue(first - nestedLeft - nestedWidth >= 0 && first - nestedLeft - nestedWidth <= 24, "The notification frequency group must expand with its parent.");
        }

        [TestMethod]
        public void OPTIONSLAYOUT03_LocalFolderInputAndButtonsTrackWidthAfterLocalization()
        {
            var d = Form("OptionsForm.Designer.cs");
            var f = Form("OptionsForm.cs");

            Anchor(d, "txtLocalFolder", "Top", "Left", "Right");
            Anchor(d, "btnBrowseLocalFolder", "Top", "Right");
            Anchor(d, "btnLocalFolderOpenFolder", "Top", "Right");

            Has(f, "ControlLayoutHelper.PlaceRightOf(btnHelp_LocalUpdateFolder, rdoUpdateSourceLocal, 3);");
            Has(f, "ControlLayoutHelper.PlaceRightOf(txtLocalFolder, btnHelp_LocalUpdateFolder, 5);");
            Has(f, "ControlLayoutHelper.PlaceRightOf(btnBrowseLocalFolder, txtLocalFolder, 5);");
            Has(f, "ControlLayoutHelper.PlaceRightOf(btnLocalFolderOpenFolder, btnBrowseLocalFolder, 5);");
        }

        [TestMethod]
        public void OPTIONSLAYOUT04_NativeSplitContainerOwnsExistingGroupsExactlyOnce()
        {
            var d = Form("OptionsForm.Designer.cs");

            Has(d, "private System.Windows.Forms.SplitContainer " + Splitter + ";");
            Has(d, Splitter + " = new System.Windows.Forms.SplitContainer();");

            AssertDirectOwner(d, "grpAutoReplace", Splitter);
            AssertDirectOwner(d, Splitter + ".Panel1", "grpDefinitionAutoReplace");
            AssertDirectOwner(d, Splitter + ".Panel2", "grpModifyDefinitionAutoReplace");

            Has(d, "grpDefinitionAutoReplace.Dock = System.Windows.Forms.DockStyle.Fill;");
            Has(d, "grpModifyDefinitionAutoReplace.Dock = System.Windows.Forms.DockStyle.Fill;");
        }

        [TestMethod]
        public void OPTIONSLAYOUT05_SplitterIsAdjustableThinAndProportionalWithMinimumWidths()
        {
            var d = Form("OptionsForm.Designer.cs");

            Anchor(d, Splitter, "Top", "Bottom", "Left", "Right");

            Lacks(d, Splitter + ".Orientation = System.Windows.Forms.Orientation.Horizontal;");
            Lacks(d, Splitter + ".FixedPanel = System.Windows.Forms.FixedPanel.Panel1;");
            Lacks(d, Splitter + ".FixedPanel = System.Windows.Forms.FixedPanel.Panel2;");
            Lacks(d, Splitter + ".IsSplitterFixed = true;");
            Lacks(d, Splitter + ".Panel1Collapsed = true;");
            Lacks(d, Splitter + ".Panel2Collapsed = true;");

            Assert.AreEqual(2, Number(d, Splitter, "SplitterWidth"));

            var minLeft = Number(d, Splitter, "Panel1MinSize");
            var minRight = Number(d, Splitter, "Panel2MinSize");

            Assert.IsTrue(minLeft >= 260 && minRight >= 350, "Protect the Grid and editing area from ordinary narrow drag.");

            var size = Pair(d, Splitter, "Size", "Size");
            var distance = Number(d, Splitter, "SplitterDistance");

            Assert.IsTrue(distance >= minLeft && size[0] - distance - 2 >= minRight, "Initial geometry must satisfy both minima.");
            Assert.IsTrue(distance >= size[0] * 0.40 && distance <= size[0] * 0.60, "Start near a balanced split, not the previous oversized left pane.");
        }

        [TestMethod]
        public void OPTIONSLAYOUT06_FilterRowHeaderAndSymbolHelpDoNotFollowWrongPaneEdge()
        {
            var d = Form("OptionsForm.Designer.cs");
            var f = Form("OptionsForm.cs");

            AssertDirectOwner(d, "grpAutoReplace", "chkShowFilterRowAutoReplace");
            AssertDirectOwner(d, "grpAutoReplace", "lblAutoReplaceInfo1");
            AssertDirectOwner(d, "grpAutoReplace", "lblAutoReplaceInfo2");

            var pos = Pair(d, "chkShowFilterRowAutoReplace", "Location", "Point");
            var size = Pair(d, "chkShowFilterRowAutoReplace", "Size", "Size");
            var hint2 = Pair(d, "lblAutoReplaceInfo2", "Location", "Point");
            var hint2Size = Pair(d, "lblAutoReplaceInfo2", "Size", "Size");

            Assert.IsTrue(pos[0] <= 32 && pos[1] >= hint2[1] + hint2Size[1], "Place the filter checkbox on its own left-aligned row.");
            Assert.IsTrue(Pair(d, Splitter, "Location", "Point")[1] >= pos[1] + size[1], "Keep the splitter below the header controls.");

            Anchor(d, "chkShowFilterRowAutoReplace", "Top", "Left");
            Anchor(d, "lblSymbolTips", "Bottom", "Left");
            Anchor(d, "btnHelp_Symbol", "Bottom", "Left");

            var symbol = Pair(d, "lblSymbolTips", "Location", "Point");
            var symbolSize = Pair(d, "lblSymbolTips", "Size", "Size");

            Assert.AreEqual(symbol[0] + symbolSize[0] + 3, Pair(d, "btnHelp_Symbol", "Location", "Point")[0]);

            Has(f, "ControlLayoutHelper.PlaceRightOf(btnHelp_Symbol, lblSymbolTips, 3);");
        }

        [TestMethod]
        public void OPTIONSLAYOUT07_ExistingLocalizationsSettingsAndOpeningCursorRemainIndependent()
        {
            var f = Form("OptionsForm.cs");
            var m = Form("MainForm.cs");
            var d = Form("OptionsForm.Designer.cs");

            foreach (var child in new[] { "chkEnableAutoReplace", "grpAutoReplace", "lblStarAutoReplace", "btnHelp_EnableAutoReplace" })
            {
                AssertDirectOwner(d, "pnlAutoReplaceContent", child);
            }

            Has(f, "ManageCheckGroupBox(chkEnableAutoReplace, grpAutoReplace);");
            Has(f, "ControlLayoutHelper.AdjustGroupBoxBorderForCheckbox(grpAutoReplace, chkEnableAutoReplace, 7);");
            Has(f, "c1GridAutoReplaceInfo.FilterBar = chkShowFilterRowAutoReplace.Checked;");
            Has(f, "grpModifyDefinitionAutoReplace.Tag = \"ADD\";");
            Has(f, "grpModifyDefinitionAutoReplace.Tag = \"EDIT\";");
            Has(f, "settingBatch.UpdateSetting(\"GlobalConfig\", \"CheckForUpdateDays\", selectedCase.ToString());");
            Has(f, "settingBatch.UpdateSetting(\"AutoReplaceConfig\", \"EnableAutoReplace\", chkEnableAutoReplace.Checked ? \"1\" : \"0\");");
            Has(m, "Application.UseWaitCursor = previousUseWaitCursor;");
            Has(m, "Cursor.Current = previousCursor;");
        }

        private static int[] AssertScrollHost(string d, string page, string scroll, string content, bool explicitCanvas = false)
        {
            foreach (var panel in new[] { scroll, content })
            {
                Has(d, "private System.Windows.Forms.Panel " + panel + ";");
                Has(d, panel + " = new System.Windows.Forms.Panel();");
            }

            Has(d, scroll + ".Dock = System.Windows.Forms.DockStyle.Fill;");

            if (explicitCanvas)
            {
                var dock = Property(d, content, "Dock");

                Assert.IsTrue(dock.Length == 0 || dock == "System.Windows.Forms.DockStyle.None");
                Anchor(d, content, "Top", "Left");
            }
            else
            {
                Has(d, content + ".Dock = System.Windows.Forms.DockStyle.Fill;");
            }

            AssertDirectOwner(d, page, scroll);
            AssertDirectOwner(d, scroll, content);

            Has(d, scroll + ".AutoScroll = true;");

            Lacks(d, content + ".AutoScroll = true;");

            var scrollMin = Pair(d, scroll, "AutoScrollMinSize", "Size");
            var contentMin = Pair(d, content, "MinimumSize", "Size");

            CollectionAssert.AreEqual(scrollMin, contentMin, "The viewport and content must agree on the virtual canvas.");
            CollectionAssert.AreEqual(Pair(d, page, "Size", "Size"), Pair(d, content, "Size", "Size"));

            return contentMin;
        }

        [TestMethod]
        public void OPTIONSLAYOUT08_UpdateSettingsHasScrollableCanvasWithUsableMinimum()
        {
            var d = Form("OptionsForm.Designer.cs");
            var minimum = AssertScrollHost(d, "tabUpdateSettings", "pnlUpdateSettingsScroll", "pnlUpdateSettingsContent");

            Assert.IsTrue(minimum[0] >= 640 && minimum[1] >= 330);

            foreach (var group in new[] { "grpCheckForUpdate", "grpUpdateInformationSource" })
            {
                AssertDirectOwner(d, "pnlUpdateSettingsContent", group);

                var location = Pair(d, group, "Location", "Point");
                var size = Pair(d, group, "Size", "Size");

                Assert.IsTrue(location[1] + size[1] <= minimum[1], group + " must fit the minimum canvas height.");
            }
        }

        [TestMethod]
        public void OPTIONSLAYOUT09_AutoReplaceScrollableCanvasProtectsBothSplitterMinimaAndHeader()
        {
            var d = Form("OptionsForm.Designer.cs");
            var min = AssertScrollHost(d, "tabAutoReplace", "pnlAutoReplaceScroll", "pnlAutoReplaceContent");

            AssertDirectOwner(d, "pnlAutoReplaceContent", "grpAutoReplace");

            var canvas = Pair(d, "pnlAutoReplaceContent", "Size", "Size");
            var group = Pair(d, "grpAutoReplace", "Size", "Size");
            var splitterSize = Pair(d, Splitter, "Size", "Size");
            var availableWidth = min[0] - (canvas[0] - group[0]) - (group[0] - splitterSize[0]);
            var availableHeight = min[1] - (canvas[1] - group[1]) - (group[1] - splitterSize[1]);
            var splitterMin = Number(d, Splitter, "Panel1MinSize") + Number(d, Splitter, "Panel2MinSize") + Number(d, Splitter, "SplitterWidth");

            Assert.IsTrue(availableWidth >= splitterMin, "The virtual canvas must never force the splitter below both minimum pane widths.");
            Assert.IsTrue(availableHeight >= 320, "Retain a useful vertical editing area.");
            Assert.IsTrue(min[0] - (canvas[0] - group[0]) >= Pair(d, "lblAutoReplaceInfo1", "Location", "Point")[0] + Pair(d, "lblAutoReplaceInfo1", "Size", "Size")[0], "The existing English help text must fit the minimum canvas.");
        }

        [TestMethod]
        public void OPTIONSLAYOUT10_RestoreDefaultsSharesCopySettingsForegroundPriority()
        {
            var d = Form("OptionsForm.Designer.cs");
            var compact = Compact(d);
            var copy = Regex.Match(compact, @"(?<![\w.])Controls\.Add\(btnCopySettings\);");
            var restore = Regex.Match(compact, @"(?<![\w.])Controls\.Add\(btnRestoreDefaults\);");
            var restart = Regex.Match(compact, @"(?<![\w.])Controls\.Add\(lblRequireRestart\);");
            var star = Regex.Match(compact, @"(?<![\w.])Controls\.Add\(lblStarRequireToRestart\);");

            Assert.IsTrue(copy.Success && restore.Success && restart.Success && star.Success);
            Assert.IsTrue(copy.Index < restart.Index && restore.Index < restart.Index);
            Assert.IsTrue(copy.Index < star.Index && restore.Index < star.Index);

            Anchor(d, "btnCopySettings", "Bottom", "Right");
            Anchor(d, "btnRestoreDefaults", "Bottom", "Right");

            Has(d, "btnRestoreDefaults.Click += new System.EventHandler(btnRestoreDefaults_Click);");
        }

        [TestMethod]
        public void OPTIONSLAYOUT11_PageBackgroundsMatchInBothModesAfterThemeApplication()
        {
            var d = Form("OptionsForm.Designer.cs");
            var f = Form("OptionsForm.cs");
            var compact = Compact(f);
            var loadStart = compact.IndexOf("privatevoidForm_Load(", StringComparison.Ordinal);
            var loadEnd = compact.IndexOf("protectedoverridevoidOnFormClosed(", StringComparison.Ordinal);

            Assert.IsTrue(loadStart >= 0 && loadEnd > loadStart);

            var load = compact.Substring(loadStart, loadEnd - loadStart);
            var theme = load.IndexOf(Compact("c1ThemeController1.SetTheme(c1DockingTab, \"VS2013Dark\");"), StringComparison.Ordinal);
            var lightStyle = load.IndexOf(Compact("ChangeVisualStyle(false);"), StringComparison.Ordinal);
            var apply = load.IndexOf("ApplyOptionsPageBackgrounds();", StringComparison.Ordinal);

            Assert.IsTrue(theme >= 0 && lightStyle >= 0 && apply > theme && apply > lightStyle);

            var background = Regex.Match(compact, @"privatevoidApplyOptionsPageBackgrounds\(\)\{(?<body>[^{}]*)\}");

            Assert.IsTrue(background.Success);

            var body = background.Groups["body"].Value;

            Has(body, "var pageBackColor = ColorTranslator.FromHtml(MyLibrary.IsDarkMode ? \"#2D2D30\" : \"#EFF6FD\");");

            foreach
            (
                var control in new[]
                {
                    "pnlGlobalSettingsScroll",
                    "pnlGlobalSettingsContent",
                    "pnlSafetySettingsScroll",
                    "pnlSafetySettingsContent",
                    "pnlUpdateSettingsScroll",
                    "pnlUpdateSettingsContent",
                    "pnlAutoReplaceScroll",
                    "pnlAutoReplaceContent",
                    "pnlQueryEditorScroll",
                    "pnlQueryEditorContent",
                    "splitContainerAutoReplace.Panel1",
                    "splitContainerAutoReplace.Panel2",
                    "splitContainer5",
                    "splitContainer5.Panel1",
                    "splitContainer5.Panel2",
                    "splitContainer6.Panel1",
                    "splitContainer6.Panel2"
                }
            )
            {
                Has(body, control + ".BackColor = pageBackColor;");
            }

            foreach
            (
                var control in new[]
                {
                    "pnlGlobalSettingsScroll", "pnlGlobalSettingsContent",
                    "pnlSafetySettingsScroll", "pnlSafetySettingsContent",
                    "pnlQueryEditorScroll", "pnlQueryEditorContent",
                    "pnlUpdateSettingsScroll", "pnlUpdateSettingsContent",
                    "pnlAutoReplaceScroll", "pnlAutoReplaceContent",
                    "splitContainerAutoReplace.Panel1", "splitContainerAutoReplace.Panel2",
                    "splitContainer5", "splitContainer6.Panel1", "splitContainer6.Panel2"
                }
            )
            {
                var light = Property(d, control, "BackColor");

                Assert.IsTrue(light.Contains("Color.FromArgb("), control + " must retain its explicit light color.");

                var components = Regex.Matches(light, @"\d+");

                Assert.AreEqual(3, components.Count, control + " RGB component count.");
                Assert.AreEqual("239", components[0].Value);
                Assert.AreEqual("246", components[1].Value);
                Assert.AreEqual("253", components[2].Value);
            }

            foreach
            (
                var control in new[]
                {
                    "pnlGlobalSettingsScroll", "pnlGlobalSettingsContent",
                    "pnlSafetySettingsScroll", "pnlSafetySettingsContent",
                    "pnlUpdateSettingsScroll", "pnlUpdateSettingsContent",
                    "pnlAutoReplaceScroll", "pnlAutoReplaceContent",
                    "pnlQueryEditorScroll", "pnlQueryEditorContent",
                    "splitContainerAutoReplace.Panel1", "splitContainerAutoReplace.Panel2"
                }
            )
            {
                Has(d, "c1ThemeController1.SetTheme(" + control + ", \"(none)\");");
            }

            Has(f, "viewport.VisibleChanged += OptionScrollPage_VisibleChanged;");
            Has(f, "if (sender is Panel viewport && viewport.Visible) { ApplyOptionsPageBackgrounds(); }");
        }

        private static void AssertCanvasChildrenFit(string d, string content, int[] min, params string[] children)
        {
            var canvas = Pair(d, content, "Size", "Size");

            foreach (var child in children)
            {
                AssertDirectOwner(d, content, child);

                var location = Pair(d, child, "Location", "Point");
                var size = Pair(d, child, "Size", "Size");

                Assert.IsTrue(location[0] + size[0] <= min[0], child + " must fit its original width on the virtual canvas.");
                Assert.IsTrue(location[1] + size[1] <= min[1], child + " must fit the virtual canvas height.");
            }

            Assert.IsTrue(min[0] >= canvas[0], "Keep the original two-column design width instead of shrinking anchored groups.");
        }

        [TestMethod]
        public void OPTIONSLAYOUT12_GlobalSettingsKeepsAllControlsReachableOnScrollableCanvas()
        {
            var d = Form("OptionsForm.Designer.cs");
            var min = AssertScrollHost(d, "tabGlobalSettings", "pnlGlobalSettingsScroll", "pnlGlobalSettingsContent", explicitCanvas: true);

            AssertCanvasChildrenFit
            (
                d, "pnlGlobalSettingsContent", min,
                "lblStarBackup", "grpGeneral", "grpMainFormTabVisualStyle",
                "chkEnableBackup", "grpBackup", "grpMaxEntries", "grpOptionsTab"
            );

            Has(Form("OptionsForm.cs"), "ControlLayoutHelper.AdjustGroupBoxBorderForCheckbox(grpBackup, chkEnableBackup, 7);");
        }

        [TestMethod]
        public void OPTIONSLAYOUT13_SafetySettingsKeepsAllControlsReachableOnScrollableCanvas()
        {
            var d = Form("OptionsForm.Designer.cs");
            var min = AssertScrollHost(d, "tabSafetySettings", "pnlSafetySettingsScroll", "pnlSafetySettingsContent", explicitCanvas: true);

            AssertCanvasChildrenFit
            (
                d, "pnlSafetySettingsContent", min,
                "grpLargeBinaryDisplayStrategy", "grpLargeTextDisplayStrategy",
                "grpConnectionSafety", "grpCommitRollbackIcon"
            );
        }

        [TestMethod]
        public void OPTIONSLAYOUT14_AutoReplaceFontIsFinalBeforeGridMeasurementsWithoutReloadingData()
        {
            var f = Compact(Form("OptionsForm.cs"));
            var theme = f.IndexOf(Compact("c1ThemeController1.SetTheme(c1DockingTab, \"VS2013Dark\");"), StringComparison.Ordinal);
            var lightStyle = f.IndexOf(Compact("ChangeVisualStyle(false);"), StringComparison.Ordinal);
            var configure = f.IndexOf("ConfigureAutoReplaceGrid();", StringComparison.Ordinal);

            Assert.IsTrue(theme >= 0 && lightStyle >= 0 && configure > theme && configure > lightStyle);

            Has(f, "CreateAndGetAutoReplaceInfoTable(); if (_isFormLoadFinished) { ApplyOptionsPageBackgrounds(); ConfigureAutoReplaceGrid(); }");

            Assert.AreEqual(1, Regex.Matches(f, @"GridHelper\.SetGridVisualStyle\(c1GridAutoReplaceInfo,10\);").Count);
            Assert.AreEqual(1, Regex.Matches(f, @"CreateAndGetAutoReplaceInfoTable\(\);").Count);

            var method = f.IndexOf("privatevoidConfigureAutoReplaceGrid()", StringComparison.Ordinal);
            var end = f.IndexOf("privateboolCheckAutoReplaceInfoExist()", StringComparison.Ordinal);

            Assert.IsTrue(method >= 0 && end > method);

            var body = f.Substring(method, end - method);
            var font = body.IndexOf(Compact("GridHelper.SetGridVisualStyle(c1GridAutoReplaceInfo, 10);"), StringComparison.Ordinal);
            var column = body.IndexOf("col.AutoSize();", StringComparison.Ordinal);
            var row = body.IndexOf("c1GridAutoReplaceInfo.Splits[0].Rows[r].AutoSize();", StringComparison.Ordinal);

            Assert.IsTrue(font >= 0 && column > font && row > column);

            foreach (var style in new[] { "Styles[\"Normal\"]", "OddRowStyle", "EvenRowStyle", "SelectedStyle" })
            {
                var assignment = body.IndexOf(Compact("c1GridAutoReplaceInfo." + style + ".Font = c1GridAutoReplaceInfo.Font;"), StringComparison.Ordinal);

                Assert.IsTrue(assignment > font && assignment < column, "Apply " + style + " font before measuring.");
            }

            Lacks(body, "JasonQueryRepository.");
            Lacks(body, "c1GridVisualStyle.");
        }

        [TestMethod]
        public void OPTIONSLAYOUT15_QueryEditorScrollableCanvasPreservesAllFourGroupsAndColorPanel()
        {
            var d = Form("OptionsForm.Designer.cs");
            var min = AssertScrollHost(d, "tabQueryEditor", "pnlQueryEditorScroll", "pnlQueryEditorContent", explicitCanvas: true);
            var canvas = Pair(d, "pnlQueryEditorContent", "Size", "Size");

            Assert.IsTrue(min[0] >= canvas[0], "Retain the original width for preferences and preview.");
            Assert.IsTrue(min[1] >= 540);

            foreach (var group in new[] { "grpStatementCompletion", "grpEditorColors", "grpPreferences", "grpQueryEditorPreview" })
            {
                AssertDirectOwner(d, "pnlQueryEditorContent", group);

                var origin = Pair(d, group, "Location", "Point");
                var size = Pair(d, group, "Size", "Size");

                Assert.IsTrue(origin[0] + size[0] <= min[0], group + " must fit the canvas width.");

                if (group == "grpEditorColors" || group == "grpQueryEditorPreview")
                {
                    Anchor(d, group, group == "grpEditorColors" ? new[] { "Top", "Bottom", "Left" } : new[] { "Top", "Bottom", "Left", "Right" });
                    Assert.IsTrue(size[1] - (canvas[1] - min[1]) >= 200, group + " must retain usable height.");
                }
                else
                {
                    Assert.IsTrue(origin[1] + size[1] <= min[1], group + " must fit the canvas height.");
                }
            }

            AssertDirectOwner(d, "grpEditorColors", "panel1");

            Has(d, "panel1.AutoScroll = true;");

            AssertDirectOwner(d, "grpWordWrap", "chkWordWrap");
            AssertDirectOwner(d, "grpWordWrap", "lblStarWordWrap");

            Has(Form("OptionsForm.cs"), "ControlLayoutHelper.PlaceRightOf(lblStarWordWrap, chkWordWrap, -4);");
        }

        [TestMethod]
        public void OPTIONSLAYOUT16_ExplicitCanvasTracksViewportAndSelectionWithoutResettingScroll()
        {
            var f = Form("OptionsForm.cs");

            Has(f, "InitializeDefaultSelectedTabs(); InitializeOptionScrollablePages();");

            foreach (var page in new[] { "GlobalSettings", "SafetySettings", "QueryEditor" })
            {
                Has(f, "BindOptionScrollCanvas(pnl" + page + "Scroll, pnl" + page + "Content);");
                Has(f, "if (pnl" + page + "Scroll.Visible) { ResizeOptionScrollCanvas(pnl" + page + "Scroll, pnl" + page + "Content); }");
            }

            Has(f, "viewport.SizeChanged += resize;");
            Has(f, "viewport.VisibleChanged += resize;");
            Has(f, "c1DockingTab4.SelectedTabChanged += OptionScrollTabs_SelectedTabChanged;");
            Has(f, "c1DockingTab.SelectedTabChanged += OptionScrollTabs_SelectedTabChanged;");

            var source = Compact(f);
            var begin = source.IndexOf("privatestaticvoidResizeOptionScrollCanvas(", StringComparison.Ordinal);
            var end = source.IndexOf("privatevoidApplyOptionsPageBackgrounds()", StringComparison.Ordinal);

            Assert.IsTrue(begin >= 0 && end > begin);

            var body = source.Substring(begin, end - begin);

            Has(body, "var minimum = canvas.MinimumSize;");
            Has(body, "needsHorizontal |= needsVertical && width - verticalBarWidth < minimum.Width;");
            Has(body, "needsVertical |= needsHorizontal && height - horizontalBarHeight < minimum.Height;");
            Has(body, "Math.Max(minimum.Width, width - (needsVertical ? verticalBarWidth : 0))");
            Has(body, "Math.Max(minimum.Height, height - (needsHorizontal ? horizontalBarHeight : 0))");
            Has(body, "viewport.AutoScrollMinSize = minimum;");
            Has(body, "viewport.AutoScroll = true;");
            Has(body, "if (canvas.Size != target) { canvas.Size = target; }");

            Lacks(body, "AutoScrollPosition =");
            Lacks(body, "canvas.Location =");
            Lacks(body, "Application.DoEvents(");
            Lacks(body, "BeginInvoke(");
        }
    }
}
