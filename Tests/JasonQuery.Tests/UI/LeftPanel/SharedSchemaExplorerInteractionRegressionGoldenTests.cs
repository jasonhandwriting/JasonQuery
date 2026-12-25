using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;

namespace JasonQuery.Tests.UI.LeftPanel
{
    [TestClass]
    public sealed class SharedSchemaExplorerInteractionRegressionGoldenTests
    {
        //Exercise the real internal gesture gate. Explicit signature lookup lets the Golden-first build compile before the coordinate-aware contract is added.
        private static object CreateGate()
        {
            var type = typeof(SharedSchemaExplorerInteractionPolicy).Assembly.GetType("JasonQuery.UI.LeftPanel.SharedSchemaExplorerMouseGestureGate", false);

            Assert.IsNotNull(type);
            return Activator.CreateInstance(type, true);
        }

        private static object Invoke(object gate, string name, Type[] parameterTypes, params object[] arguments)
        {
            var method = gate.GetType().GetMethod(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, parameterTypes, null);

            Assert.IsNotNull(method, "Missing coordinate-aware gesture contract: " + name);
            return method.Invoke(gate, arguments);
        }

        private static void Begin(object gate, object grid, int row = 4, int x = 100, int y = 100, bool left = true)
        {
            Invoke(gate, "Begin", new[] { typeof(object), typeof(bool), typeof(int), typeof(int), typeof(int), typeof(int), typeof(int) }, grid, left, row, x, y, 8, 8);
        }

        private static void Move(object gate, object grid, int x, int y, bool left = true)
        {
            Invoke(gate, "ObserveMove", new[] { typeof(object), typeof(bool), typeof(int), typeof(int) }, grid, left, x, y);
        }

        private static bool Consume(object gate, object grid, int row = 4, int x = 100, int y = 100, bool left = true)
        {
            return (bool)Invoke(gate, "TryConsume", new[] { typeof(object), typeof(bool), typeof(int), typeof(int), typeof(int) }, grid, left, row, x, y);
        }

        private static void Cancel(object gate)
        {
            Invoke(gate, "Cancel", Type.EmptyTypes);
        }

        [TestMethod]
        public void UIPERFEF701_SmallSameRowClickIsAuthorizedExactlyOnce()
        {
            var gate = CreateGate();
            var grid = new object();

            Begin(gate, grid);
            Move(gate, grid, 101, 101);

            Assert.IsTrue(Consume(gate, grid, x: 101, y: 101));
            Assert.IsFalse(Consume(gate, grid, x: 101, y: 101));
        }

        [TestMethod]
        public void UIPERFEF702_DifferentReleaseRowCannotNavigateEvenForSmallDisplacement()
        {
            var gate = CreateGate();
            var grid = new object();

            Begin(gate, grid, row: 4);

            Assert.IsFalse(Consume(gate, grid, row: 5, y: 101));
            Assert.IsFalse(Consume(gate, grid, row: 4));
        }

        [TestMethod]
        public void UIPERFEF703_ReleaseOutsideClickToleranceIsRejectedWithoutMouseMove()
        {
            var gate = CreateGate();
            var grid = new object();

            Begin(gate, grid);

            Assert.IsFalse(Consume(gate, grid, x: 150));

            Begin(gate, grid);

            Assert.IsFalse(Consume(gate, grid, y: 150));
        }

        [TestMethod]
        public void UIPERFEF704_DragReturningToOriginalRowCannotRecoverClickAuthorization()
        {
            var gate = CreateGate();
            var grid = new object();

            Begin(gate, grid);
            Move(gate, grid, 100, 140);
            Move(gate, grid, 100, 100);

            Assert.IsFalse(Consume(gate, grid));

            Begin(gate, grid);

            Assert.IsTrue(Consume(gate, grid), "The next real click must remain usable.");
        }

        [TestMethod]
        public void UIPERFEF705_CancelInvalidRowAndUnrelatedInputFailClosed()
        {
            var gate = CreateGate();
            var grid = new object();
            var otherGrid = new object();

            Begin(gate, grid);
            Cancel(gate);

            Assert.IsFalse(Consume(gate, grid));

            Begin(gate, grid, row: -1);

            Assert.IsFalse(Consume(gate, grid, row: -1));

            Begin(gate, grid);

            Assert.IsFalse(Consume(gate, otherGrid));
            Assert.IsFalse(Consume(gate, grid));

            Begin(gate, grid);
            Move(gate, grid, 100, 100, left: false);

            Assert.IsFalse(Consume(gate, grid));

            Begin(gate, grid, left: false);

            Assert.IsFalse(Consume(gate, grid));

            Begin(gate, grid);

            Assert.IsFalse(Consume(gate, grid, left: false));
            Assert.IsFalse(Consume(gate, grid));
        }

        private static string ReadFormSource(string fileName)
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

            Assert.Fail("Missing production source: " + fileName);
            return string.Empty;
        }

        [TestMethod]
        public void UIPERFEF706_MouseMoveAndNativeRowResizeInvalidateTheExistingGate()
        {
            var source = ReadFormSource("MainForm.SharedSchemaExplorerEvents.cs");

            Assert.IsTrue(source.Contains("grid.MouseMove += SharedSchemaExplorerGridMouseMove;"));
            Assert.IsTrue(source.Contains("grid.MouseMove -= SharedSchemaExplorerGridMouseMove;"));
            Assert.IsTrue(source.Contains("_sharedSchemaMouseGestureGate.ObserveMove("));

            //Cancel only the click proof, never the native row resize itself.
            Assert.IsTrue(source.Contains("grid.RowResize += SharedSchemaExplorerGridMouseGestureCancelled;"));
            Assert.IsTrue(source.Contains("grid.RowResize -= SharedSchemaExplorerGridMouseGestureCancelled;"));
        }

        private static SchemaExplorerSelectionInfo Column(DataSourceType source, string rawName, string scope)
        {
            var selection = new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.ColumnInfo,
                SourceType = source,
                SchemaType = "Tables",
                SchemaName = rawName + ", timestamp(1)",
                SchemaNode = scope,
                SchemaDbo = "dbo",
                ObjectId = "42",
                IsColumnInfoRow = true,
                DisplayRowIndex = -1,
                GroupLevel = -1
            };

            switch (source)
            {
                case DataSourceType.Oracle:
                case DataSourceType.MySql:
                    {
                        selection.CopyPasteRawName = rawName;
                        selection.CopyPasteScope = scope;

                        break;
                    }
                case DataSourceType.PostgreSql:
                case DataSourceType.SqlServer:
                    {
                        selection.NonOracleRawColumnName = rawName;
                        selection.HasQualifiedNonOracleColumnIdentity = true;

                        break;
                    }
            }

            return selection;
        }

        private static void AssertColumnPaste(SchemaExplorerSelectionInfo column, string expectedName)
        {
            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(column, out var copyName), "Read-only Copy Name fixture must first be qualified.");
            Assert.AreEqual(expectedName, copyName);
            Assert.IsTrue(SchemaExplorerReceiverActionPolicy.TryGetQueryPasteText(column, SchemaExplorerActionKind.DoubleClick, out var text));
            Assert.AreEqual(copyName + ", ", text, "Preserve column-list separator; never derive the SQL identifier from its caption.");
        }

        [TestMethod]
        public void UIPERFEF707_MySqlColumnPasteUsesCompleteQuotedName()
        {
            AssertColumnPaste(Column(DataSourceType.MySql, "timestamp1", "sakila"), "`timestamp1`");
            AssertColumnPaste(Column(DataSourceType.MySql, "a`b", "sakila"), "`a``b`");
        }

        [TestMethod]
        public void UIPERFEF708_OracleColumnPasteUsesEscapedRawIdentifier()
        {
            AssertColumnPaste(Column(DataSourceType.Oracle, "A\"b", "OWNER"), "\"A\"\"b\"");
        }

        [TestMethod]
        public void UIPERFEF709_PostgreSqlColumnWithCommaIsNeverTruncated()
        {
            AssertColumnPaste(Column(DataSourceType.PostgreSql, "Mixed, Name", "public"), "\"Mixed, Name\"");
        }

        [TestMethod]
        public void UIPERFEF710_SqlServerColumnPasteEscapesClosingBracket()
        {
            AssertColumnPaste(Column(DataSourceType.SqlServer, "a]b", "sampledb"), "[a]]b]");
        }

        [TestMethod]
        public void UIPERFEF711_UnqualifiedColumnCannotFallBackToDecoratedCaption()
        {
            foreach (var source in new[] { DataSourceType.MySql, DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer })
            {
                var selection = Column(source, "timestamp1", "sample");

                selection.CopyPasteRawName = string.Empty;
                selection.CopyPasteScope = string.Empty;
                selection.NonOracleRawColumnName = string.Empty;
                selection.HasQualifiedNonOracleColumnIdentity = false;

                Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));
                Assert.IsFalse(SchemaExplorerReceiverActionPolicy.TryGetQueryPasteText(selection, SchemaExplorerActionKind.DoubleClick, out var text), source.ToString());
                Assert.AreEqual(string.Empty, text);
            }
        }

        private sealed class QueryReceiver : ISchemaExplorerActionReceiver
        {
            public string TabIdentity => "q1";
            public LeftPanelTargetKind TargetKind => LeftPanelTargetKind.QueryForm;
            public SchemaExplorerSelectionInfo Received { get; private set; }
            public string Text { get; private set; }
            public int Calls { get; private set; }

            public bool TryHandleSchemaExplorerAction(SchemaExplorerSelectionInfo selection, SchemaExplorerActionKind action)
            {
                Received = selection;
                Calls++;

                var accepted = SchemaExplorerReceiverActionPolicy.TryGetQueryPasteText(selection, action, out var text);

                Text = text;
                return accepted;
            }
        }

        [TestMethod]
        public void UIPERFEF712_DoubleClickAndEnterPreserveReadOnlyColumnIdentityAcrossDispatch()
        {
            var context = new LeftPanelContext(true, LeftPanelTargetKind.QueryForm, true, true, true, true);

            foreach (var source in new[] { DataSourceType.MySql, DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer })
            {
                var column = Column(source, "Mixed, Name", "sample");

                Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(column, out var name));

                column.DisplayRowIndex = 15;
                column.GroupLevel = 4;

                //Do not turn this read-only text path into DDL parent/column authorization.
                column.HasQualifiedOracleColumnIdentity = source == DataSourceType.Oracle;
                column.HasQualifiedNonOracleColumnParent = source != DataSourceType.Oracle;

                foreach (var input in new[] { SharedSchemaExplorerInputKind.DoubleClick, SharedSchemaExplorerInputKind.Enter })
                {
                    Assert.IsTrue(SharedSchemaExplorerInteractionPolicy.TryGetAction(LeftPanelTargetKind.QueryForm, column, input, out var action));
                    Assert.AreEqual(SchemaExplorerActionKind.DoubleClick, action);

                    var receiver = new QueryReceiver();

                    Assert.IsTrue(SchemaExplorerActionDispatchBridge.TryDispatch(context, "q1", source, receiver, column, action));
                    Assert.AreEqual(1, receiver.Calls);
                    Assert.AreEqual(name + ", ", receiver.Text);
                    Assert.AreNotSame(column, receiver.Received);
                    Assert.AreEqual(-1, receiver.Received.DisplayRowIndex);
                    Assert.AreEqual(-1, receiver.Received.GroupLevel);
                    Assert.IsFalse(receiver.Received.HasQualifiedOracleColumnIdentity);
                    Assert.IsFalse(receiver.Received.HasQualifiedNonOracleColumnParent);
                    Assert.AreEqual(15, column.DisplayRowIndex);

                    Assert.IsFalse(SchemaExplorerActionDispatchBridge.TryDispatch(context, "stale", source, receiver, column, action));
                    Assert.AreEqual(1, receiver.Calls);
                }
            }
        }

        [TestMethod]
        public void UIPERFEF713_ExistingNonColumnAndReceiverEligibilityStayIntact()
        {
            var table = new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.SchemaObject,
                SourceType = DataSourceType.MySql,
                SchemaType = "Tables",
                SchemaName = "actor",
                DisplayRowIndex = -1,
                GroupLevel = -1
            };

            Assert.IsTrue(SchemaExplorerReceiverActionPolicy.TryGetQueryPasteText(table, SchemaExplorerActionKind.DoubleClick, out var text));
            Assert.AreEqual("actor", text);
            Assert.IsFalse(SchemaExplorerReceiverActionPolicy.TryGetQueryPasteText(table, SchemaExplorerActionKind.SelectionChanged, out _));
            Assert.IsFalse(SharedSchemaExplorerInteractionPolicy.TryGetAction(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerInputKind.RightClick, out _));
            Assert.IsFalse(SharedSchemaExplorerInteractionPolicy.TryGetAction(LeftPanelTargetKind.OtherForm, table, SharedSchemaExplorerInputKind.Enter, out _));

            table.IsGroupRow = true;

            Assert.IsFalse(SchemaExplorerReceiverActionPolicy.TryGetQueryPasteText(table, SchemaExplorerActionKind.DoubleClick, out _));
            Assert.IsTrue(SharedSchemaExplorerInteractionPolicy.TryGetAction(LeftPanelTargetKind.SchemaBrowserForm, table, SharedSchemaExplorerInputKind.LeftClick, out var action));
            Assert.AreEqual(SchemaExplorerActionKind.SelectionChanged, action);
        }
    }
}
