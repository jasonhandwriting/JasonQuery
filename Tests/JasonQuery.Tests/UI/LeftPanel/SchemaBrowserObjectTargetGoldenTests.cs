using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //LR-S2c-B: Golden-first. No forms, C1 controls or database sessions are constructed.
    [TestClass]
    [TestCategory("LRS2cB")]
    public sealed class SchemaBrowserObjectTargetGoldenTests
    {
        private static SchemaExplorerSelectionInfo Selection(DataSourceType provider, string type = "Tables")
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.SchemaObject,
                SourceType = provider,
                SchemaType = type,
                SchemaName = "ORDERS",
                SchemaNode = provider == DataSourceType.Oracle ? "JQ98XX" : "sample",
                SchemaDbo = provider == DataSourceType.SqlServer ? "dbo" : string.Empty,
                ObjectId = provider == DataSourceType.SqlServer ? "1234" : string.Empty,
                OracleSelectedOwner = provider == DataSourceType.Oracle ? "JQ98XX" : string.Empty,
                HasQualifiedOracleSelectedOwner = provider == DataSourceType.Oracle,
                DisplayRowIndex = -1,
                GroupLevel = -1
            };
        }

        //Reflection deliberately permits the Golden RED stage to compile before the production policy exists.
        //The only new production seam required by the behavioral tests is a pure static bool method.
        private static bool IsSameObject(SchemaExplorerSelectionInfo left, SchemaExplorerSelectionInfo right)
        {
            var type = typeof(SchemaExplorerActionDispatchBridge).Assembly.GetType("JasonQuery.Core.SchemaExplorer.Selection.SchemaBrowserObjectIdentityPolicy", false);

            Assert.IsNotNull(type, "LR-S2c-C must implement the pure object identity policy.");

            var method = type.GetMethod("IsSameObject", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(SchemaExplorerSelectionInfo), typeof(SchemaExplorerSelectionInfo) }, null);

            Assert.IsNotNull(method, "Expected IsSameObject(SchemaExplorerSelectionInfo, SchemaExplorerSelectionInfo).");
            Assert.AreEqual(typeof(bool), method.ReturnType);

            return (bool)method.Invoke(null, new object[] { left, right });
        }

        [TestMethod]
        [DataRow(DataSourceType.Oracle, "Tables")]
        [DataRow(DataSourceType.Oracle, "Views")]
        [DataRow(DataSourceType.PostgreSql, "Tables")]
        [DataRow(DataSourceType.PostgreSql, "Views")]
        [DataRow(DataSourceType.SqlServer, "Tables")]
        [DataRow(DataSourceType.SqlServer, "Views")]
        [DataRow(DataSourceType.MySql, "Tables")]
        [DataRow(DataSourceType.MySql, "Views")]
        public void B01_SameQualifiedObjectIsSame(DataSourceType provider, string type)
        {
            var left = Selection(provider, type);
            var right = Selection(provider, type);

            Assert.IsTrue(IsSameObject(left, right));
            Assert.IsTrue(IsSameObject(right, left));
            Assert.IsFalse(IsSameObject(left, null));
            Assert.IsFalse(IsSameObject(null, right));

            right.SchemaName = "OTHER";

            Assert.IsFalse(IsSameObject(left, right));

            right.SchemaName = left.SchemaName;
            right.SchemaType = type == "Tables" ? "Views" : "Tables";

            Assert.IsFalse(IsSameObject(left, right));

            right.SchemaType = type;
            right.Kind = SchemaExplorerSelectionKind.Invalid;

            Assert.IsFalse(IsSameObject(left, right));
        }

        [TestMethod]
        public void B02_PostgreSqlSameNameDifferentSchemaIsDifferent()
        {
            var left = Selection(DataSourceType.PostgreSql);
            var right = Selection(DataSourceType.PostgreSql);

            left.SchemaNode = "public";
            right.SchemaNode = "private";

            Assert.IsFalse(IsSameObject(left, right));
        }

        [TestMethod]
        [DataRow("sample", "jqtest")]
        [DataRow("otherdb", "dbo")]
        public void B03_SqlServerSameNameDifferentScopeIsDifferent(string database, string schema)
        {
            var left = Selection(DataSourceType.SqlServer);
            var right = Selection(DataSourceType.SqlServer);

            right.SchemaNode = database;
            right.SchemaDbo = schema;

            Assert.IsFalse(IsSameObject(left, right));
        }

        [TestMethod]
        public void B04_SqlServerChangedObjectIdIsDifferent()
        {
            var left = Selection(DataSourceType.SqlServer);
            var right = Selection(DataSourceType.SqlServer);

            right.ObjectId = "9876";

            Assert.IsFalse(IsSameObject(left, right));

            right.ObjectId = string.Empty;

            Assert.IsFalse(IsSameObject(left, right));
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void B05_OracleOwnerMustBeQualifiedAndExact(bool differentOwner)
        {
            var left = Selection(DataSourceType.Oracle);
            var right = Selection(DataSourceType.Oracle);

            if (differentOwner)
            {
                //Keep the display scope unchanged: the authoritative owner must participate in comparison.
                right.OracleSelectedOwner = "OTHER_OWNER";
            }
            else
            {
                right.HasQualifiedOracleSelectedOwner = false;
            }

            Assert.IsFalse(IsSameObject(left, right));
        }

        [TestMethod]
        public void B06_OraclePackageSpecAndBodyAreDifferent()
        {
            var left = Selection(DataSourceType.Oracle, "Packages");
            var right = Selection(DataSourceType.Oracle, "Packages");

            //Legacy non-Table/View selections do not require the Table/View OWNER qualification.
            left.HasQualifiedOracleSelectedOwner = false;
            right.HasQualifiedOracleSelectedOwner = false;
            left.OracleSelectedOwner = string.Empty;
            right.OracleSelectedOwner = string.Empty;
            left.PackageSpecBody = "Spec";
            right.PackageSpecBody = "Spec";

            Assert.IsTrue(IsSameObject(left, right));

            right.PackageSpecBody = "Body";

            Assert.IsFalse(IsSameObject(left, right));
        }

        [TestMethod]
        public void B07_MySqlSameNameDifferentDatabaseIsDifferent()
        {
            var left = Selection(DataSourceType.MySql);
            var right = Selection(DataSourceType.MySql);

            right.SchemaNode = "otherdb";

            Assert.IsFalse(IsSameObject(left, right));
        }

        [TestMethod]
        public void B08_ExternalAndGridSelectionCanIdentifySameObject()
        {
            var left = Selection(DataSourceType.PostgreSql);
            var right = Selection(DataSourceType.PostgreSql);

            left.Kind = SchemaExplorerSelectionKind.ExternalObject;
            right.DisplayRowIndex = 42;
            right.GroupLevel = 3;
            right.IsGroupRow = true;

            Assert.IsTrue(IsSameObject(left, right));
            Assert.IsTrue(IsSameObject(right, left));

            right.SchemaName = "orders";

            Assert.IsFalse(IsSameObject(left, right), "Do not merge distinct case-sensitive metadata names.");

            right.SchemaName = left.SchemaName;
            right.Kind = SchemaExplorerSelectionKind.ColumnInfo;
            right.IsColumnInfoRow = true;

            Assert.IsFalse(IsSameObject(left, right));
        }

        private sealed class CaptureReceiver : ISchemaExplorerActionReceiver
        {
            public string TabIdentity => "browser-a";
            public LeftPanelTargetKind TargetKind => LeftPanelTargetKind.SchemaBrowserForm;
            public SchemaExplorerSelectionInfo Received { get; private set; }

            public bool TryHandleSchemaExplorerAction(SchemaExplorerSelectionInfo selection, SchemaExplorerActionKind action)
            {
                Received = selection;
                return true;
            }
        }

        [TestMethod]
        [DataRow(true)]
        [DataRow(false)]
        public void B09_PortableSelectionPreservesOracleOwnerWithoutInventingQualification(bool qualified)
        {
            var selection = Selection(DataSourceType.Oracle);

            selection.HasQualifiedOracleSelectedOwner = qualified;
            selection.OracleSelectedOwner = qualified ? "JQ98XX" : string.Empty;
            selection.DisplayRowIndex = 42;
            selection.GroupLevel = 2;
            selection.IsGroupRow = true;

            var receiver = new CaptureReceiver();
            var context = new LeftPanelContext(true, LeftPanelTargetKind.SchemaBrowserForm, false, true, true, false);

            Assert.IsTrue(SchemaExplorerActionDispatchBridge.TryDispatch(context, receiver.TabIdentity, DataSourceType.Oracle, receiver, selection, SchemaExplorerActionKind.SelectionChanged));
            Assert.IsNotNull(receiver.Received);
            Assert.AreNotSame(selection, receiver.Received);
            Assert.AreEqual(-1, receiver.Received.DisplayRowIndex);
            Assert.AreEqual(-1, receiver.Received.GroupLevel);
            Assert.AreEqual(selection.OracleSelectedOwner, receiver.Received.OracleSelectedOwner);
            Assert.AreEqual(qualified, receiver.Received.HasQualifiedOracleSelectedOwner);
        }

        [TestMethod]
        public void B10_SameObjectNoOpMustPrecedeEditProtectionAndDisplay()
        {
            var body = MethodBody(FormSource("SchemaBrowserForm.SchemaExplorerReceiver.cs"), "TryHandleSchemaExplorerAction");
            var guard = Regex.Match(body, @"if\s*\(\s*SchemaBrowserObjectIdentityPolicy\s*\.\s*IsSameObject\s*\(\s*_currentSchemaBrowserSelection\s*,\s*selection\s*\)\s*\)\s*\{\s*return\s+true\s*;");
            var protection = body.IndexOf("HasTableLocalEditsToPreserve(", StringComparison.Ordinal);
            var display = body.IndexOf("DisplaySchemaInfo(", StringComparison.Ordinal);
            var qualification = body.IndexOf("CanDisplayInSchemaBrowser(", StringComparison.Ordinal);

            Assert.IsTrue(guard.Success, "Same object must return true without reloading.");
            Assert.IsTrue(qualification >= 0 && qualification < guard.Index, "Keep receiver qualification before the no-op.");
            Assert.IsTrue(protection > guard.Index && display > protection, "No-op must precede dirty confirmation and display.");
        }

        [TestMethod]
        public void B11_ReceiverReusesLocalEditProtectionAndDefaultsToNo()
        {
            var body = MethodBody(FormSource("SchemaBrowserForm.SchemaExplorerReceiver.cs"), "TryHandleSchemaExplorerAction");

            Assert.IsTrue(Regex.IsMatch(body, @"if\s*\(\s*HasTableLocalEditsToPreserve\s*\(\s*\)\s*\)"));
            Assert.IsFalse(Regex.IsMatch(body, @"_(modifiedCells|deletedRows|newRows)\s*\.\s*Count"));
            Assert.IsTrue(body.Contains("MessageBoxDefaultButton.Button2"));

            var refusal = Regex.Match(body, @"if\s*\(\s*answer\s*!=\s*DialogResult\.Yes\s*\)\s*\{\s*return\s+false\s*;");

            Assert.IsTrue(refusal.Success && refusal.Index < body.IndexOf("DisplaySchemaInfo(", StringComparison.Ordinal));
        }

        [TestMethod]
        public void B12_MdiSelectionWiresUiOnlyExactBrowserFocus()
        {
            var host = FormSource("MainForm.SharedLeftPanelHost.cs");
            var handler = MethodBody(host, "SharedLeftPanelTabSelectionChanged");

            Assert.IsTrue(handler.Contains("RefreshSharedLeftPanelHostState("));
            Assert.IsTrue(handler.Contains("TryFocusActiveBrowserObjectInSharedSchemaExplorer("));

            var focus = MethodBody(FormSource("MainForm.SchemaExplorerTargetFocus.cs"), "TryFocusActiveBrowserObjectInSharedSchemaExplorer");

            Assert.IsFalse(Regex.IsMatch(focus, @"\b(DisplaySchemaInfo|TryDispatchActiveSchemaExplorerAction|TryDispatch|TryHandleSchemaExplorerAction|TryGetQueryPasteText|FindNearestFocusIndex)\s*\("), "Reverse focus must not dispatch, paste, reload or select a nearby object.");
        }

        //V15-F1: synchronize only the completed Browser navigation path, never all F7 selections.
        [TestMethod]
        public void V15F1B101_BrowserNavigationSynchronizesAfterDispatchRegardlessOfHandled()
        {
            var body = MethodBody(FormSource("MainForm.SharedSchemaExplorerEvents.cs"), "TryActivateSharedSchemaExplorerInput");
            var code = Regex.Replace(body, @"//[^\r\n]*", string.Empty);
            var dispatch = Regex.Match(code, @"var\s+handled\s*=\s*TryDispatchActiveSchemaExplorerAction\s*\(\s*selection\s*,\s*action\s*\)\s*;");

            Assert.IsTrue(dispatch.Success, "V15-F1: keep the existing qualified Dispatch.");
            Assert.AreEqual(1, Regex.Matches(code, @"\bTryDispatchActiveSchemaExplorerAction\s*\(").Count);

            var afterDispatch = code.Substring(dispatch.Index + dispatch.Length);

            Assert.IsTrue
            (
                Regex.IsMatch
                (
                    afterDispatch,
                    @"^\s*if\s*\(\s*action\s*==\s*SchemaExplorerActionKind\.SelectionChanged\s*&&\s*state\.ActiveTarget\s*==\s*LeftPanelTargetKind\.SchemaBrowserForm\s*\)\s*\{\s*TryFocusActiveBrowserObjectInSharedSchemaExplorer\s*\(\s*\)\s*;\s*\}\s*return\s+handled\s*;\s*\}\s*$"
                ),
                "V15-F1: synchronize the Browser's current object after Dispatch, including handled=true; preserve the Dispatch result."
            );
        }

        [TestMethod]
        public void V15F1B102_FocusUsesCurrentBrowserIdentityAndFilteredExactPath()
        {
            var source = FormSource("MainForm.SchemaExplorerTargetFocus.cs");
            var focus = MethodBody(source, "TryFocusActiveBrowserObjectInSharedSchemaExplorer");
            var path = MethodBody(source, "TryBuildExactBrowserFocusPath");
            var target = focus.IndexOf("browser.GetCurrentBrowserObjectForFocus()", StringComparison.Ordinal);
            var exactPath = focus.IndexOf("TryBuildExactBrowserFocusPath(snapshot, target,", StringComparison.Ordinal);
            var verify = focus.IndexOf("SchemaBrowserObjectIdentityPolicy.IsSameObject(target, resolved)", StringComparison.Ordinal);
            var select = focus.IndexOf("grid.Row = focusRow;", StringComparison.Ordinal);

            Assert.IsTrue(target >= 0 && exactPath > target && verify > exactPath && select > verify);
            Assert.IsTrue(focus.Contains("ReferenceEquals(browser.GetCurrentBrowserObjectForFocus(), target)"));
            Assert.IsTrue(focus.Contains("ReferenceEquals(_sharedSchemaMetadataSnapshot, snapshot)"));
            Assert.IsTrue(focus.Contains("ReferenceEquals(tabControl1.SelectedTab?.Control, browser)"));
            Assert.IsTrue(path.Contains("foreach (DataRowView view in snapshot.Table.DefaultView)"));
            Assert.IsTrue(path.Contains("SchemaBrowserObjectIdentityPolicy.IsSameObject(target, candidate)"));
            Assert.IsFalse(Regex.IsMatch(path, @"\bFindNearestFocusIndex\s*\("));
        }

        [TestMethod]
        public void V15F1B103_RightClickSelectsBeforeShowingMenuWithoutNavigation()
        {
            var body = MethodBody(FormSource("MainForm.SharedSchemaExplorerEvents.cs"), "SharedSchemaExplorerGridMouseUp");
            var right = body.IndexOf("if (e.Button != MouseButtons.Right)", StringComparison.Ordinal);

            Assert.IsTrue(right >= 0);

            var menu = body.Substring(right);
            var hit = menu.IndexOf("grid.RowContaining(e.Y)", StringComparison.Ordinal);
            var resolve = menu.IndexOf("ResolveSharedSchemaExplorerInput(grid, displayRowIndex)", StringComparison.Ordinal);
            var select = menu.IndexOf("grid.Select(displayRowIndex, 0, 1, 1, false)", StringComparison.Ordinal);
            var verify = Regex.Match(menu, @"if\s*\(\s*grid\.Row\s*!=\s*displayRowIndex\s*\)\s*\{\s*return\s*;");
            var show = menu.IndexOf("menu.Show(grid, new Point(e.X, e.Y))", StringComparison.Ordinal);

            Assert.IsTrue(hit >= 0 && resolve > hit && select > resolve && verify.Success && verify.Index > select && show > verify.Index);
            Assert.IsFalse(Regex.IsMatch(menu, @"\b(TryActivateSharedSchemaExplorerInput|TryDispatchActiveSchemaExplorerAction|TryFocusActiveBrowserObjectInSharedSchemaExplorer)\s*\("));
        }

        [TestMethod]
        public void V15F1B104_ShowDdlDoesNotDispatchOrRestoreBrowserFocus()
        {
            var source = FormSource("MainForm.SharedSchemaExplorerObjectCommands.cs");
            var command = MethodBody(source, "SharedSchemaObjectMenuClick");
            var viewer = MethodBody(source, "ShowSharedSchemaDdl");
            var showDdl = Regex.Match(command, @"case\s+SharedSchemaExplorerMenuCommand\.ShowDdl\s*:\s*\{\s*ShowSharedSchemaDdl\s*\(\s*selection\s*\)\s*;\s*break\s*;\s*\}");

            Assert.IsTrue(showDdl.Success, "ShowDdl must remain an independent menu command.");
            Assert.IsTrue(viewer.Contains("form.ShowDialog()"));
            Assert.IsTrue(viewer.Contains("UIHelper.ShowDDL("));
            Assert.IsFalse(Regex.IsMatch(command, @"\b(TryDispatchActiveSchemaExplorerAction|TryActivateSharedSchemaExplorerInput|TryFocusActiveBrowserObjectInSharedSchemaExplorer)\s*\("));
            Assert.IsFalse(Regex.IsMatch(viewer, @"\b(TryDispatchActiveSchemaExplorerAction|TryActivateSharedSchemaExplorerInput|TryFocusActiveBrowserObjectInSharedSchemaExplorer)\s*\("));
        }

        [TestMethod]
        public void V15F1B105_OrphanLeftMouseUpRemainsBlockedBeforeActivation()
        {
            var body = MethodBody(FormSource("MainForm.SharedSchemaExplorerEvents.cs"), "SharedSchemaExplorerGridMouseUp");
            var release = body.IndexOf("var releaseRow = e.Button == MouseButtons.Left ? GetSharedSchemaExplorerGestureRow(grid, e.Location) : -1;", StringComparison.Ordinal);
            var consume = body.IndexOf("_sharedSchemaMouseGestureGate.TryConsume(grid, e.Button == MouseButtons.Left, releaseRow, e.X, e.Y)", StringComparison.Ordinal);
            var gate = body.IndexOf("if (e.Clicks == 1 && hasLeftGesture)", StringComparison.Ordinal);
            var activate = body.IndexOf("TryActivateSharedSchemaExplorerInput(grid, releaseRow, SharedSchemaExplorerInputKind.LeftClick)", StringComparison.Ordinal);
            var right = body.IndexOf("if (e.Button != MouseButtons.Right)", StringComparison.Ordinal);

            Assert.IsTrue(release >= 0 && consume > release && gate > consume && activate > gate && right > activate);
        }

        private static string FormSource(string filename)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", filename);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + filename);
            return string.Empty;
        }

        //The inspected methods have balanced braces (including any interpolation braces).
        //This is a focused wiring check, not a C# parser or a runtime GUI test.
        private static string MethodBody(string source, string name)
        {
            var match = Regex.Match(source, @"\b(?:private|internal|public)\s+(?:static\s+)?(?:void|bool)\s+" + Regex.Escape(name) + @"\s*\([^)]*\)\s*\{");

            Assert.IsTrue(match.Success, "Method not found: " + name);

            var start = match.Index + match.Length - 1;
            var depth = 0;

            for (var i = start; i < source.Length; i++)
            {
                if (source[i] == '{')
                {
                    depth++;
                }

                if (source[i] == '}')
                {
                    depth--;

                    if (depth == 0)
                    {
                        return source.Substring(start, i - start + 1);
                    }
                }
            }

            Assert.Fail("Unbalanced method: " + name);
            return string.Empty;
        }
    }
}
