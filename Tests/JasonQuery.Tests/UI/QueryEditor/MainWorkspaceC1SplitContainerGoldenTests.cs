using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards only. C1 event order, geometry, theme and paint require the VM GUI gate.
    [TestClass]
    [TestCategory("C1SPLITP4")]
    public sealed class MainWorkspaceC1SplitContainerGoldenTests
    {
        private const string Host = "c1SplitContainerMainWorkspace";
        private const string Left = "c1SplitterPanelLeft";
        private const string Right = "c1SplitterPanelRight";

        private static string Source(params string[] parts)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, Path.Combine(parts));

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + Path.Combine(parts));
            return string.Empty;
        }

        private static string Form(string fileName)
        {
            return Source("JasonQuery", "UI", "Forms", fileName);
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty).Replace("this.", string.Empty);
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
                        return Compact(source.Substring(open, index - open + 1));
                    }
                }
            }

            Assert.Fail("Missing closing brace: " + anchor);
            return string.Empty;
        }

        private static void Before(string source, string first, string second)
        {
            var a = source.IndexOf(first, StringComparison.Ordinal);
            var b = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, first + " must precede " + second);
        }

        private static void Has(string source, string expected)
        {
            Assert.IsTrue(source.Contains(expected), "Missing contract: " + expected);
        }

        private static void Lacks(string source, string unexpected)
        {
            Assert.IsFalse(source.Contains(unexpected), "Unexpected route: " + unexpected);
        }

        private static void Assignment(string source, string name, string value, bool mayUseDefault = false)
        {
            var matches = Regex.Matches(source, Regex.Escape(name) + @"=(?<value>[^;]+);");

            if (mayUseDefault && matches.Count == 0)
            {
                return; //Designer can omit a verified C1 default; GUI still checks actual property.
            }

            Assert.AreEqual(1, matches.Count, "Expected one assignment: " + name);
            Assert.AreEqual(value, matches[0].Groups["value"].Value, name);
        }

        [TestMethod]
        public void C1SPLITP401_ExistingWorkspaceChildrenAndFourPagesRemain()
        {
            var designer = Compact(Form("MainForm.designer.cs"));

            foreach (var page in new[] { "tabLeftAutoReplace", "tabLeftSchemaExplorer", "tabLeftTabList", "tabLeftSqlNavigator" })
            {
                Has(designer, "c1DockingTabLeftPanel.Controls.Add(" + page + ");");
            }

            Has(designer, "c1DockingTabLeftPanel.Dock=System.Windows.Forms.DockStyle.Fill;");
            Has(designer, "tabControl1.Dock=System.Windows.Forms.DockStyle.Fill;");
            Has(designer, "Controls.Add(pnlWorkspaceOverlay);");
            Has(designer, "pnlWorkspaceOverlay.Dock=System.Windows.Forms.DockStyle.Fill;");
        }

        [TestMethod]
        public void C1SPLITP402_ExistingTabSelectionAndDisposalRoutesRemain()
        {
            var form = Form("MainForm.SharedLeftPanelHost.cs");
            var init = Body(form, "private void InitializeSharedLeftPanelHost()");
            var dispose = Body(form, "private void DisposeSharedLeftPanelHost()");

            Has(init, "tabControl1.SelectionChanged+=SharedLeftPanelTabSelectionChanged;");
            Has(init, "tabControl1.VisibleChanged+=SharedLeftPanelWorkspaceVisibilityChanged;");
            Has(init, "InitializeSharedWorkspaceSplitterPersistence();");
            Has(dispose, "tabControl1.SelectionChanged-=SharedLeftPanelTabSelectionChanged;");
            Has(dispose, "tabControl1.VisibleChanged-=SharedLeftPanelWorkspaceVisibilityChanged;");
            Has(dispose, "DisposeSharedWorkspaceSplitterPersistence();");
        }

        [TestMethod]
        public void C1SPLITP403_ExistingScopedSettingAndProgrammaticRestoreRemain()
        {
            var source = Form("MainForm.SharedLeftPanelHost.cs");
            var restore = Body(source, "private void RestoreSharedWorkspaceSplitterDistance()");
            var apply = Body(source, "private void ApplySharedWorkspacePreferredDistance()");

            Has(source, "SharedWorkspaceSplitterSettingKey = \"SplitterConfig\"");
            Has(source, "SharedWorkspaceSplitterSettingName = \"MainForm_L/R\"");
            Has(restore, "JasonQueryRepository.GetSettingValue(SharedWorkspaceSplitterSettingKey,SharedWorkspaceSplitterSettingName)");
            Has(restore, "NumberStyles.Integer,CultureInfo.InvariantCulture");
            Has(restore, "_sharedWorkspacePreferredDistance=null;");
            Has(restore, "ApplySharedWorkspacePreferredDistance();");
            Has(apply, "MainFormSplitterDistancePolicy.Clamp(");
            Has(apply, "_sharedWorkspaceSplitterRestoring=true;");
            Has(apply, "_sharedWorkspaceSplitterRestoring=false;");
            Lacks(apply, "JasonQueryRepository.");
        }

        [TestMethod]
        public void C1SPLITP404_DependencyIsCentralizedValidatedAndLicensed()
        {
            var reference = Source("Build", "ComponentOne.References.props");
            var props = Source("Directory.Build.props");
            var project = Source("JasonQuery", "JasonQuery.csproj");
            var license = Source("JasonQuery", "Properties", "licenses.licx");

            const string name = "C1.Win.C1SplitContainer.4.5.2";

            Assert.IsTrue(Regex.IsMatch(reference, @"<Reference\s+Include=""" + Regex.Escape(name) + @"(?:,[^""]*)?"">\s*(?:<SpecificVersion>[^<]+</SpecificVersion>\s*)?<HintPath>\$\(ComponentOneAssembliesPath\)\\" + Regex.Escape(name) + @"\.dll</HintPath>\s*<Private>true</Private>"), "Use the existing central ComponentOne reference and Copy Local.");

            Has(props, "$(ComponentOneAssembliesPath)\\" + name + ".dll");
            Lacks(project, "Reference Include=\"" + name);
            Has(license, "C1.Win.C1SplitContainer.C1SplitContainer, " + name + ", Version=4.5.20201.416, Culture=neutral, PublicKeyToken=79882d576c6336da");
        }

        [TestMethod]
        public void C1SPLITP405_DesignerOwnsExactlyTwoOrderedC1Panels()
        {
            var designer = Compact(Form("MainForm.designer.cs"));

            Has(designer, Host + "=newC1.Win.C1SplitContainer.C1SplitContainer();");
            Has(designer, Left + "=newC1.Win.C1SplitContainer.C1SplitterPanel();");
            Has(designer, Right + "=newC1.Win.C1SplitContainer.C1SplitterPanel();");

            var panels = new List<string>();

            foreach (Match add in Regex.Matches(designer, Host + @"\.Panels\.Add(?:Range)?\((?<args>[^;]+)\);"))
            {
                panels.AddRange(Regex.Matches(add.Groups["args"].Value, @"\bc1SplitterPanel(?:Left|Right)\b").Cast<Match>().Select(match => match.Value));
            }

            CollectionAssert.AreEqual(new[] { Left, Right }, panels.ToArray());

            Lacks(designer, "splitContainerMainWorkspace=newSystem.Windows.Forms.SplitContainer();");
            Has(designer, "Controls.Add(" + Host + ");");
            Before(designer, "Controls.Add(pnlWorkspaceOverlay);", "Controls.Add(" + Host + ");");
        }

        [TestMethod]
        public void C1SPLITP406_DesignerPreservesDeferredGeometryAndNoHeaderPolicy()
        {
            var designer = Compact(Form("MainForm.designer.cs"));

            Assignment(designer, Host + ".Location", "newSystem.Drawing.Point(0,26)");
            Assignment(designer, Host + ".Size", "newSystem.Drawing.Size(1008,677)");
            Assignment(designer, Host + ".TabIndex", "120");
            Assignment(designer, Host + ".Visible", "false");

            Lacks(designer, Host + ".Dock=System.Windows.Forms.DockStyle.Fill;");
            Has(designer, Host + ".Anchor=");

            Assignment(designer, Host + ".SplitterWidth", "2");
            Assignment(designer, Host + ".BorderWidth", "0", true);
            Assignment(designer, Host + ".LineBelowHeader", "false", true);

            Assert.IsTrue(Regex.IsMatch(designer, Left + @"\.Dock=(?:C1\.Win\.C1SplitContainer\.)?PanelDockStyle\.Left;"));

            Has(designer, Left + ".MinWidth=150;");
            Has(designer, Right + ".MinWidth=400;");

            Assert.IsTrue(designer.Contains(Left + ".Width=250;") || Regex.IsMatch(designer, Left + @"\.Size=newSystem\.Drawing\.Size\(250,\d+\);"), "Designer left pane must start at 250 px.");

            foreach (var panel in new[] { Left, Right })
            {
                Assignment(designer, panel + ".Text", "\"\"", true);
                Assignment(designer, panel + ".BorderWidth", "0", true);
                Assignment(designer, panel + ".Collapsible", "false", true);
                Assignment(designer, panel + ".ShowCloseButton", "false", true);
            }

            Assignment(designer, Left + ".KeepRelativeSize", "false", true);
            Assignment(designer, Left + ".ResizeWhileDragging", "false", true);
            Assignment(designer, Left + ".Resizable", "true", true);

            var general = Body(Form("MainForm.cs"), "void LoadGeneralConfig()");

            Has(general, "if(MyLibrary.IsDarkMode){C1.Win.C1Themes.C1ThemeController.ApplicationTheme=\"VS2013Dark\";");
            Has(general, "c1ThemeController1.SetTheme(c1StatusBar1,\"ExpressionLight\");}else{" + Host + ".SplitterColor=SystemColors.Control;}");

            Assignment(general, Host + ".SplitterWidth", "2");

            Has(general, Host + ".SplitterColor=SystemColors.Control;}" + Host + ".SplitterWidth=2;");
        }

        [TestMethod]
        public void C1SPLITP407_ExactlyOneExistingControlMovedToEachPanel()
        {
            var designer = Compact(Form("MainForm.designer.cs"));

            foreach (var pair in new[] { new[] { Left, "c1DockingTabLeftPanel" }, new[] { Right, "tabControl1" } })
            {
                var statement = pair[0] + ".Controls.Add(" + pair[1] + ");";

                Has(designer, statement);

                Assert.AreEqual(1, Regex.Matches(designer, @"\.Controls\.Add\(" + pair[1] + @"\);").Count, "Existing child must have exactly one parent: " + pair[1]);
                Assert.AreEqual(1, Regex.Matches(designer, @"\b" + pair[1] + @"=new").Count, "Existing child must have exactly one creation: " + pair[1]);
            }
        }

        [TestMethod]
        public void C1SPLITP408_LeftVisibilityIsLogicalNotInheritedFromHiddenParent()
        {
            var host = Form("MainForm.SharedLeftPanelHost.cs");
            var setter = Body(host, "private void SetSharedWorkspaceLeftPanelVisible(bool visible)");
            var init = Body(host, "private void InitializeSharedLeftPanelHost()");
            var preview = Body(Form("MainForm.SharedSchemaExplorerPreview.cs"), "private void SyncSharedSchemaExplorerPreviewUI()");

            Has(Compact(host), "privatebool_sharedWorkspaceLeftPanelVisible");

            Before(setter, "_sharedWorkspaceLeftPanelVisible=visible;", Left + ".Visible=visible;");

            Has(init, "SetSharedWorkspaceLeftPanelVisible(false);");
            Has(preview, "_sharedWorkspaceLeftPanelVisible");
            Has(preview, "SetSharedWorkspaceLeftPanelVisible(showWorkspace);");
            Has(preview, "SendRedrawMessage(");
            Has(preview, "QueueSharedSchemaPreviewWorkspaceRepaint();");

            foreach (var file in new[] { "MainForm.cs", "MainForm.SharedLeftPanelHost.cs", "MainForm.SharedSchemaExplorerPreview.cs", "MainForm.SharedWorkspaceShortcuts.cs", "MainForm.SharedSchemaExplorerGrid.cs", "MainForm.SharedTabList.cs" })
            {
                var source = Form(file);

                Lacks(source, "splitContainerMainWorkspace");
                Lacks(source, ".Panel1Collapsed");
            }
        }

        [TestMethod]
        public void C1SPLITP409_MovingMovedAndVisibilitySubscriptionsAreSymmetric()
        {
            var host = Form("MainForm.SharedLeftPanelHost.cs");
            var init = Body(host, "private void InitializeSharedWorkspaceSplitterPersistence()");
            var dispose = Body(host, "private void DisposeSharedWorkspaceSplitterPersistence()");

            foreach (var route in new[] { Host + ".SplitterMoving|SharedWorkspaceSplitterMoving", Host + ".SplitterMoved|SharedWorkspaceSplitterMoved", Left + ".VisibleChanged|SharedWorkspaceLeftPanelVisibleChanged" })
            {
                var parts = route.Split('|');

                Has(init, parts[0] + "+=" + parts[1] + ";");
                Has(dispose, parts[0] + "-=" + parts[1] + ";");
            }
        }

        [TestMethod]
        public void C1SPLITP413_F7GridKeepsOnePixelRightGapInDesignerAndRuntime()
        {
            var designer = Compact(Form("MainForm.designer.cs"));
            var pageWidth = Regex.Match(designer, @"tabLeftSchemaExplorer\.Size=newSystem\.Drawing\.Size\((?<width>\d+),\d+\);");
            var gridWidth = Regex.Match(designer, @"c1GridSharedSchemaExplorer\.Size=newSystem\.Drawing\.Size\((?<width>\d+),\d+\);");

            Assert.IsTrue(pageWidth.Success && gridWidth.Success, "Missing F7 Designer sizes.");
            Assert.AreEqual(1, int.Parse(pageWidth.Groups["width"].Value) - int.Parse(gridWidth.Groups["width"].Value));
            Assert.IsTrue(Regex.IsMatch(designer, @"c1GridSharedSchemaExplorer\.Location=newSystem\.Drawing\.Point\(0,\d+\);"));

            var layout = Body(Form("MainForm.SharedSchemaExplorerPreview.cs"), "private void LayoutSharedSchemaExplorerPreviewGrid()");

            Has(layout, "SharedSchemaExplorerPreviewPolicy.GetGridBounds(tabLeftSchemaExplorer.ClientSize.Width,areaHeight,header.Height)");
            Has(layout, "grid.Bounds=newRectangle(bounds.X,top+bounds.Y,Math.Max(0,bounds.Width-1),bounds.Height);");

            Assert.AreEqual(1, Regex.Matches(layout, @"\bgrid\.Bounds=").Count);
        }
    }
}
