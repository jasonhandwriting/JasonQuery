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
    [TestClass]
    public sealed class SharedSchemaExplorerInteractionPolicyTests
    {
        private static SchemaExplorerSelectionInfo Column()
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.ColumnInfo,
                SourceType = DataSourceType.PostgreSql,
                SchemaType = "Tables",
                SchemaName = "ID, integer",
                IsColumnInfoRow = true,
                DisplayRowIndex = 7,
                GroupLevel = 2
            };
        }

        private static SchemaExplorerSelectionInfo Object()
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.SchemaObject,
                SourceType = DataSourceType.PostgreSql,
                SchemaType = "Tables",
                SchemaName = "SampleTable",
                DisplayRowIndex = 11,
                GroupLevel = 3
            };
        }

        private static bool Route(LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection, SharedSchemaExplorerInputKind input, out SchemaExplorerActionKind action)
        {
            return SharedSchemaExplorerInteractionPolicy.TryGetAction(target, selection, input, out action);
        }

        [TestMethod]
        public void QueryDoubleClickColumnProducesDoubleClickAction()
        {
            SchemaExplorerActionKind action;

            Assert.IsTrue(Route(LeftPanelTargetKind.QueryForm, Column(), SharedSchemaExplorerInputKind.DoubleClick, out action));
            Assert.AreEqual(SchemaExplorerActionKind.DoubleClick, action);
        }

        [TestMethod]
        public void QueryEnterColumnProducesDoubleClickAction()
        {
            SchemaExplorerActionKind action;

            Assert.IsTrue(Route(LeftPanelTargetKind.QueryForm, Column(), SharedSchemaExplorerInputKind.Enter, out action));
            Assert.AreEqual(SchemaExplorerActionKind.DoubleClick, action);
        }

        [TestMethod]
        public void QueryRightClickDoesNotInvokePaste()
        {
            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.QueryForm, Column(), SharedSchemaExplorerInputKind.RightClick, out action));
        }

        [TestMethod]
        public void QueryGroupDoubleClickIsNotDispatched()
        {
            var selection = Object();

            selection.IsGroupRow = true;

            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void QueryNonTableDoubleClickIsNotDispatched()
        {
            var selection = Column();

            selection.SchemaType = "Views";

            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void QueryObjectDoubleClickFollowsExistingReceiverPolicy()
        {
            SchemaExplorerActionKind action;

            Assert.IsTrue(Route(LeftPanelTargetKind.QueryForm, Object(), SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void SchemaBrowserDoubleClickObjectProducesSelectionChanged()
        {
            SchemaExplorerActionKind action;

            Assert.IsTrue(Route(LeftPanelTargetKind.SchemaBrowserForm, Object(), SharedSchemaExplorerInputKind.DoubleClick, out action));
            Assert.AreEqual(SchemaExplorerActionKind.SelectionChanged, action);
        }

        [TestMethod]
        public void SchemaBrowserEnterObjectProducesSelectionChanged()
        {
            SchemaExplorerActionKind action;

            Assert.IsTrue(Route(LeftPanelTargetKind.SchemaBrowserForm, Object(), SharedSchemaExplorerInputKind.Enter, out action));
            Assert.AreEqual(SchemaExplorerActionKind.SelectionChanged, action);
        }

        [TestMethod]
        public void SchemaBrowserColumnRowIsRejected()
        {
            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.SchemaBrowserForm, Column(), SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void SchemaBrowserObjectGroupAllowedAtReceiverBoundary()
        {
            var selection = Object();

            selection.IsGroupRow = true;

            SchemaExplorerActionKind action;

            Assert.IsTrue(Route(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void SchemaBrowserRightClickDoesNotAutoNavigate()
        {
            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.SchemaBrowserForm, Object(), SharedSchemaExplorerInputKind.RightClick, out action));
        }

        [TestMethod]
        public void OtherTabRejectsDoubleClick()
        {
            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.OtherForm, Object(), SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void MissingTargetRejectsEnter()
        {
            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.None, Object(), SharedSchemaExplorerInputKind.Enter, out action));
        }

        [TestMethod]
        public void NullSelectionIsRejected()
        {
            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.QueryForm, null, SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void InvalidSelectionIsRejected()
        {
            var selection = Object();

            selection.Kind = SchemaExplorerSelectionKind.Invalid;

            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerInputKind.DoubleClick, out action));
        }

        [TestMethod]
        public void NoneSelectionIsRejected()
        {
            var selection = Object();

            selection.Kind = SchemaExplorerSelectionKind.None;

            SchemaExplorerActionKind action;

            Assert.IsFalse(Route(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerInputKind.Enter, out action));
        }

        [TestMethod]
        public void CopyNameForObjectIsAllowed()
        {
            Assert.IsTrue(SharedSchemaExplorerInteractionPolicy.CanCopyDisplayName(Object()));
        }

        [TestMethod]
        public void CopyNameForColumnIsAllowed()
        {
            Assert.IsTrue(SharedSchemaExplorerInteractionPolicy.CanCopyDisplayName(Column()));
        }

        [TestMethod]
        public void CopyNameForNullSelectionIsDenied()
        {
            Assert.IsFalse(SharedSchemaExplorerInteractionPolicy.CanCopyDisplayName(null));
        }

        [TestMethod]
        public void CopyNameForInvalidSelectionIsDenied()
        {
            var selection = Object();

            selection.Kind = SchemaExplorerSelectionKind.Invalid;
            Assert.IsFalse(SharedSchemaExplorerInteractionPolicy.CanCopyDisplayName(selection));
        }

        [TestMethod]
        public void CopyNameForBlankObjectIsDenied()
        {
            var selection = Object();

            selection.SchemaName = "  ";
            Assert.IsFalse(SharedSchemaExplorerInteractionPolicy.CanCopyDisplayName(selection));
        }

        //V15-A2: exercise the real production gate through reflection so the Golden RED build can compile before the new internal type is implemented.
        private static object CreateV15MouseGestureGate()
        {
            var type = typeof(SharedSchemaExplorerInteractionPolicy).Assembly.GetType("JasonQuery.UI.LeftPanel.SharedSchemaExplorerMouseGestureGate", false);

            Assert.IsNotNull(type, "V15: production Mouse Gesture Gate is missing.");
            return Activator.CreateInstance(type, true);
        }

        private static object InvokeV15Gate(object gate, string methodName, params object[] args)
        {
            var method = gate.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            Assert.IsNotNull(method, "V15: production gate method is missing: " + methodName);
            return method.Invoke(gate, args);
        }

        private static void V15Begin(object gate, object grid, bool isLeftButton = true)
        {
            InvokeV15Gate(gate, "Begin", grid, isLeftButton, 4, 100, 100, 8, 8);
        }

        private static bool V15Consume(object gate, object grid, bool isLeftButton = true)
        {
            return (bool)InvokeV15Gate(gate, "TryConsume", grid, isLeftButton, 4, 100, 100);
        }

        private static void V15Cancel(object gate)
        {
            InvokeV15Gate(gate, "Cancel");
        }

        //Use the working tree, not a copy of Production Code embedded in the test.
        private static string V15ReadFormSource(string fileName)
        {
            foreach (var start in new[] { AppDomain.CurrentDomain.BaseDirectory, Environment.CurrentDirectory })
            {
                for (var directory = new DirectoryInfo(start); directory != null; directory = directory.Parent)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", fileName);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }
                }
            }

            Assert.Fail("V15: repository source not found: " + fileName);
            return string.Empty;
        }

        private static string V15ReadMethod(string fileName, string methodName)
        {
            var source = V15ReadFormSource(fileName);
            var declarations = Regex.Matches(source, @"(?m)^ {8}(?:private|internal|public|protected)\s+(?:static\s+)?[\w.<>]+\s+(\w+)\s*\(");

            for (var i = 0; i < declarations.Count; i++)
            {
                if (declarations[i].Groups[1].Value != methodName)
                {
                    continue;
                }

                var start = declarations[i].Index;
                var end = i + 1 < declarations.Count ? declarations[i + 1].Index : source.Length;

                return source.Substring(start, end - start);
            }

            Assert.Fail("V15: production method not found: " + methodName);
            return string.Empty;
        }

        private static void V15AssertBefore(string source, string first, string second)
        {
            var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
            var secondIndex = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(firstIndex >= 0 && secondIndex > firstIndex, "V15: expected " + first + " before " + second);
        }

        [TestMethod]
        public void V15A201_OrphanMouseUpCannotAuthorizeNavigation()
        {
            var gate = CreateV15MouseGestureGate();
            var grid = new object();

            Assert.IsFalse(V15Consume(gate, grid));

            V15Begin(gate, null);

            Assert.IsFalse(V15Consume(gate, grid));
            Assert.IsFalse(V15Consume(gate, null));
        }

        [TestMethod]
        public void V15A202_MatchingLeftGestureAuthorizesNavigation()
        {
            var gate = CreateV15MouseGestureGate();
            var grid = new object();

            V15Begin(gate, grid);

            Assert.IsTrue(V15Consume(gate, grid));
        }

        [TestMethod]
        public void V15A203_DifferentGridRejectsAndConsumesStaleGesture()
        {
            var gate = CreateV15MouseGestureGate();
            var gridA = new object();
            var gridB = new object();

            V15Begin(gate, gridA);

            Assert.IsFalse(V15Consume(gate, gridB));
            Assert.IsFalse(V15Consume(gate, gridA));
        }

        [TestMethod]
        public void V15A204_NonLeftInputCannotCreateOrPreserveLeftGesture()
        {
            var gate = CreateV15MouseGestureGate();
            var grid = new object();

            V15Begin(gate, grid, false);

            Assert.IsFalse(V15Consume(gate, grid));

            V15Begin(gate, grid);
            V15Begin(gate, grid, false);

            Assert.IsFalse(V15Consume(gate, grid));

            V15Begin(gate, grid);

            Assert.IsFalse(V15Consume(gate, grid, false));
            Assert.IsFalse(V15Consume(gate, grid));
        }

        [TestMethod]
        public void V15A205_GestureIsSingleUseAndInstanceOwned()
        {
            var gate = CreateV15MouseGestureGate();
            var otherGate = CreateV15MouseGestureGate();
            var grid = new object();

            V15Begin(gate, grid);

            Assert.IsFalse(V15Consume(otherGate, grid));
            Assert.IsTrue(V15Consume(gate, grid));
            Assert.IsFalse(V15Consume(gate, grid));
        }

        [TestMethod]
        public void V15A206_CancelledGestureCannotAuthorizeNavigation()
        {
            var gate = CreateV15MouseGestureGate();
            var grid = new object();

            V15Begin(gate, grid);
            V15Cancel(gate);
            V15Cancel(gate);

            Assert.IsFalse(V15Consume(gate, grid));

            var source = V15ReadMethod("MainForm.SharedSchemaExplorerEvents.cs", "SharedSchemaExplorerGridMouseGestureCancelled");

            Assert.Contains("_sharedSchemaMouseGestureGate.Cancel();", source);
        }

        [TestMethod]
        public void V15A207_GridRebindingCancelsBeforeClearingDataSource()
        {
            var source = V15ReadMethod("MainForm.SharedSchemaExplorerGrid.cs", "ClearSharedSchemaExplorerGridBinding");

            V15AssertBefore(source, "_sharedSchemaMouseGestureGate.Cancel();", "grid.GroupedColumns.Clear();");
            V15AssertBefore(source, "_sharedSchemaMouseGestureGate.Cancel();", "grid.DataSource = null;");

            var bind = V15ReadMethod("MainForm.SharedSchemaExplorerGrid.cs", "BindSharedSchemaExplorerSnapshot");

            V15AssertBefore(bind, "ClearSharedSchemaExplorerGridBinding(grid);", "grid.DataSource = snapshot.Table;");
        }

        [TestMethod]
        public void V15A208_ObjectMenuCancelsBeforeModalCommandDispatch()
        {
            var source = V15ReadMethod("MainForm.SharedSchemaExplorerObjectCommands.cs", "SharedSchemaObjectMenuClick");

            V15AssertBefore(source, "_sharedSchemaMouseGestureGate.Cancel();", "switch (command)");
            V15AssertBefore(source, "_sharedSchemaMouseGestureGate.Cancel();", "ShowSharedSchemaDdl(selection);");
        }

        [TestMethod]
        public void V15A209_OrphanRejectionDoesNotSwallowNextRealClick()
        {
            var gate = CreateV15MouseGestureGate();
            var grid = new object();
            var otherGrid = new object();

            Assert.IsFalse(V15Consume(gate, grid));

            V15Begin(gate, grid);

            Assert.IsTrue(V15Consume(gate, grid));

            V15Begin(gate, grid);
            V15Begin(gate, otherGrid);

            Assert.IsTrue(V15Consume(gate, otherGrid));
            Assert.IsFalse(V15Consume(gate, grid));
        }

        [TestMethod]
        public void V15A210_RightClickKeepsMenuPathWithoutLeftGesture()
        {
            var source = V15ReadMethod("MainForm.SharedSchemaExplorerEvents.cs", "SharedSchemaExplorerGridMouseUp");

            V15AssertBefore(source, "_sharedSchemaMouseGestureGate.TryConsume(", "if (e.Button != MouseButtons.Right)");
            V15AssertBefore(source, "if (e.Button != MouseButtons.Right)", "SharedSchemaExplorerContextMenuPolicy.Plan(");

            Assert.IsFalse(Route(LeftPanelTargetKind.SchemaBrowserForm, Object(), SharedSchemaExplorerInputKind.RightClick, out _));
            Assert.IsFalse(Route(LeftPanelTargetKind.QueryForm, Object(), SharedSchemaExplorerInputKind.RightClick, out _));
        }

        [TestMethod]
        public void V15A211_DoubleClickAndEnterKeepExistingReceiverContract()
        {
            foreach (var input in new[] { SharedSchemaExplorerInputKind.DoubleClick, SharedSchemaExplorerInputKind.Enter })
            {
                Assert.IsTrue(Route(LeftPanelTargetKind.QueryForm, Object(), input, out var queryAction));
                Assert.AreEqual(SchemaExplorerActionKind.DoubleClick, queryAction);
                Assert.IsTrue(Route(LeftPanelTargetKind.SchemaBrowserForm, Object(), input, out var browserAction));
                Assert.AreEqual(SchemaExplorerActionKind.SelectionChanged, browserAction);
            }
        }

        [TestMethod]
        public void V15A212_ProductionMouseUpGateIsWiredBeforeActivation()
        {
            const string fileName = "MainForm.SharedSchemaExplorerEvents.cs";

            var attach = V15ReadMethod(fileName, "AttachSharedSchemaExplorerInputHandlers");
            var detach = V15ReadMethod(fileName, "DetachSharedSchemaExplorerInputHandlers");
            var down = V15ReadMethod(fileName, "SharedSchemaExplorerGridMouseDown");
            var up = V15ReadMethod(fileName, "SharedSchemaExplorerGridMouseUp");
            var doubleClick = V15ReadMethod(fileName, "SharedSchemaExplorerGridMouseDoubleClick");
            var keyDown = V15ReadMethod(fileName, "SharedSchemaExplorerGridKeyDown");

            foreach (var binding in new[]
            {
                "MouseDown|SharedSchemaExplorerGridMouseDown",
                "MouseMove|SharedSchemaExplorerGridMouseMove",
                "RowResize|SharedSchemaExplorerGridMouseGestureCancelled",
                "MouseLeave|SharedSchemaExplorerGridMouseGestureCancelled",
                "LostFocus|SharedSchemaExplorerGridMouseGestureCancelled",
                "VisibleChanged|SharedSchemaExplorerGridMouseGestureCancelled"
            })
            {
                var parts = binding.Split('|');

                V15AssertBefore(attach, "grid." + parts[0] + " -= " + parts[1], "grid." + parts[0] + " += " + parts[1]);

                Assert.Contains("grid." + parts[0] + " -= " + parts[1], detach);
            }

            Assert.Contains("_sharedSchemaMouseGestureGate.Cancel();", detach);
            Assert.Contains("_sharedSchemaMouseGestureGate.Begin(", down);
            Assert.Contains("MouseButtons.Left", down);
            Assert.Contains("CanHandleSharedSchemaExplorerInput(", down);
            Assert.Contains("SystemInformation.DragSize", down);
            Assert.Contains("GetSharedSchemaExplorerGestureRow(grid, e.Location)", down);

            V15AssertBefore(up, "var releaseRow =", "var hasLeftGesture = _sharedSchemaMouseGestureGate.TryConsume(");
            V15AssertBefore(up, "var hasLeftGesture = _sharedSchemaMouseGestureGate.TryConsume(", "CanHandleSharedSchemaExplorerInput(grid)");
            V15AssertBefore(up, "if (e.Clicks == 1 && hasLeftGesture)", "TryActivateSharedSchemaExplorerInput(");

            Assert.Contains("SharedSchemaExplorerInputKind.LeftClick", up);

            V15AssertBefore(doubleClick, "_sharedSchemaMouseGestureGate.Cancel();", "TryActivateSharedSchemaExplorerInput(");

            Assert.Contains("SharedSchemaExplorerInputKind.DoubleClick", doubleClick);
            Assert.Contains("SharedSchemaExplorerInputKind.Enter", keyDown);

            Assert.IsFalse(doubleClick.Contains("_sharedSchemaMouseGestureGate.TryConsume("));
            Assert.IsFalse(keyDown.Contains("_sharedSchemaMouseGestureGate.TryConsume("));
        }
    }
}
