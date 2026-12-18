using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Linq;

namespace JasonQuery.Tests.UI.LeftPanel
{
    [TestClass]
    public sealed class SharedSchemaExplorerContextMenuPolicyTests
    {
        private static SchemaExplorerSelectionInfo Selection(string schemaType = "Tables", bool column = false, DataSourceType sourceType = DataSourceType.Oracle)
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = column ? SchemaExplorerSelectionKind.ColumnInfo : SchemaExplorerSelectionKind.SchemaObject,
                IsColumnInfoRow = column,
                IsGroupRow = false,
                SourceType = sourceType,
                SchemaType = schemaType,
                SchemaName = column ? "ID, VARCHAR2" : "ORDERS",
                OracleSelectedOwner = "HR",
                HasQualifiedOracleSelectedOwner = !column,
                CopyPasteScope = "HR",
                CopyPasteRawName = column ? "ID" : "ORDERS",
                DisplayRowIndex = 12,
                GroupLevel = 3
            };
        }

        private static SharedSchemaExplorerMenuCommand[] Menu(LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection)
        {
            return SharedSchemaExplorerContextMenuPolicy.Plan(target, selection).ToArray();
        }

        [TestMethod]
        public void QueryTableObject_RetainsLegacyCommandsInOrder()
        {
            CollectionAssert.AreEqual(new[]
            {
                SharedSchemaExplorerMenuCommand.ShowDdl,
                SharedSchemaExplorerMenuCommand.OpenSchemaBrowser,
                SharedSchemaExplorerMenuCommand.GenerateSqlStatement,
                SharedSchemaExplorerMenuCommand.CommentTable,
                SharedSchemaExplorerMenuCommand.DropTable,
                SharedSchemaExplorerMenuCommand.RenameTable,
                SharedSchemaExplorerMenuCommand.TruncateTable,
                SharedSchemaExplorerMenuCommand.AddColumn,
                SharedSchemaExplorerMenuCommand.CopyToClipboard,
                SharedSchemaExplorerMenuCommand.PasteName,
                SharedSchemaExplorerMenuCommand.PasteSelectAll
            }, Menu(LeftPanelTargetKind.QueryForm, Selection()));
        }

        [TestMethod]
        public void QueryViewObject_KeepsSelectAndGenerator_ButNoTableEdits()
        {
            var menu = Menu(LeftPanelTargetKind.QueryForm, Selection("Views"));

            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.ShowDdl);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.PasteSelectAll);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.DropTable);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.RenameColumn);
        }

        [TestMethod]
        public void TableColumn_HasExactlyFourStructuralEditCommands()
        {
            var menu = Menu(LeftPanelTargetKind.QueryForm, Selection("Tables", true));

            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.AddColumn);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.CommentColumn);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.DropColumn);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.RenameColumn);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.ShowDdl);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.PasteSelectAll);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.DropTable);
        }

        [TestMethod]
        public void ViewColumn_HasCopyAndPasteButNoStructuralEdits()
        {
            var menu = Menu(LeftPanelTargetKind.QueryForm, Selection("Views", true));

            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.CopyToClipboard);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.PasteName);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.AddColumn);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.DropColumn);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.PasteSelectAll);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
        }

        [TestMethod]
        public void BrowserObjectMenu_MatchesQueryHostIncludingShowDdlInOrder()
        {
            foreach (var sourceType in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                foreach (var schemaType in new[] { "Tables", "Views", "Functions" })
                {
                    var selection = Selection(schemaType, false, sourceType);
                    var query = Menu(LeftPanelTargetKind.QueryForm, selection);
                    var browser = Menu(LeftPanelTargetKind.SchemaBrowserForm, selection);

                    CollectionAssert.Contains(browser, SharedSchemaExplorerMenuCommand.ShowDdl, $"{sourceType}/{schemaType}");
                    CollectionAssert.AreEqual(query, browser, $"{sourceType}/{schemaType}");
                }
            }
        }

        [TestMethod]
        public void BrowserViewColumn_HasNoEditColumnActions()
        {
            var menu = Menu(LeftPanelTargetKind.SchemaBrowserForm, Selection("Views", true));

            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.CopyToClipboard);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.RenameColumn);
        }

        [TestMethod]
        public void ColumnInfoFlag_IsHonoredEvenWhenKindIsSchemaObject()
        {
            var selection = Selection("Views");

            selection.IsColumnInfoRow = true;

            var menu = Menu(LeftPanelTargetKind.QueryForm, selection);

            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.ShowDdl);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
        }

        [TestMethod]
        public void OtherSchemaObject_IsCopyableWithoutTableEdits()
        {
            var menu = Menu(LeftPanelTargetKind.QueryForm, Selection("Functions"));

            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.ShowDdl);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.CopyToClipboard);
            CollectionAssert.Contains(menu, SharedSchemaExplorerMenuCommand.PasteName);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.DropTable);
            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.PasteComma);
        }

        [TestMethod]
        public void FourSupportedDatabaseEngines_ShareTableViewSafety()
        {
            foreach (var sourceType in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                var table = Menu(LeftPanelTargetKind.QueryForm, Selection("Tables", true, sourceType));
                var view = Menu(LeftPanelTargetKind.QueryForm, Selection("Views", true, sourceType));

                CollectionAssert.Contains(table, SharedSchemaExplorerMenuCommand.DropColumn);
                CollectionAssert.DoesNotContain(view, SharedSchemaExplorerMenuCommand.DropColumn);
            }
        }

        [TestMethod]
        public void UnknownDatabaseOrTarget_DoesNotOfferMenu()
        {
            Assert.AreEqual(0, Menu(LeftPanelTargetKind.QueryForm, Selection("Tables", false, DataSourceType.None)).Length);

            CollectionAssert.Contains(Menu(LeftPanelTargetKind.OtherForm, Selection()), SharedSchemaExplorerMenuCommand.ShowDdl);

            Assert.AreEqual(0, Menu(LeftPanelTargetKind.None, Selection()).Length);
        }

        [TestMethod]
        public void InvalidBlankNullSelections_AreDenied()
        {
            Assert.AreEqual(0, Menu(LeftPanelTargetKind.QueryForm, null).Length);

            var blank = Selection();

            blank.SchemaName = "  ";

            Assert.AreEqual(0, Menu(LeftPanelTargetKind.QueryForm, blank).Length);

            var invalid = Selection();

            invalid.Kind = SchemaExplorerSelectionKind.Invalid;

            Assert.AreEqual(0, Menu(LeftPanelTargetKind.QueryForm, invalid).Length);
        }

        [TestMethod]
        public void GroupRowMisclassifiedAsColumn_IsDenied()
        {
            var selection = Selection("Tables", true);

            selection.IsGroupRow = true;

            Assert.AreEqual(0, Menu(LeftPanelTargetKind.QueryForm, selection).Length);
        }

        [TestMethod]
        public void CopyColumnName_UsesQualifiedRawName()
        {
            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(Selection("Tables", true), out var text));
            Assert.AreEqual("\"ID\"", text);
        }

        [TestMethod]
        public void CopyObjectName_UsesQualifiedName()
        {
            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(Selection(), out var text));
            Assert.AreEqual("\"HR\".\"ORDERS\"", text);
        }

        [TestMethod, TestCategory("F7U1")]
        public void U01_OracleTableMenuOffersAddColumnInBothHosts()
        {
            foreach (var target in new[] { LeftPanelTargetKind.QueryForm, LeftPanelTargetKind.SchemaBrowserForm })
            {
                CollectionAssert.Contains(Menu(target, Selection()), SharedSchemaExplorerMenuCommand.AddColumn);
            }
        }

        [TestMethod, TestCategory("F7U1")]
        public void U02_OracleColumnMenuRetainsAddColumn()
        {
            CollectionAssert.Contains(Menu(LeftPanelTargetKind.QueryForm, Selection(column: true)), SharedSchemaExplorerMenuCommand.AddColumn);
        }

        [TestMethod, TestCategory("F7U1")]
        public void U03_NonOracleTableMenusGainAddColumnUnderF7U2()
        {
            //F7-U2-A supersedes the U1-only menu restriction; no execution is granted here.
            foreach (var source in new[] { DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                CollectionAssert.Contains(Menu(LeftPanelTargetKind.QueryForm, Selection(sourceType: source)), SharedSchemaExplorerMenuCommand.AddColumn);
            }
        }

        [TestMethod, TestCategory("F7U1")]
        public void U04_OracleViewAndCategoryGroupDoNotGainAddColumn()
        {
            CollectionAssert.DoesNotContain(Menu(LeftPanelTargetKind.QueryForm, Selection("Views")), SharedSchemaExplorerMenuCommand.AddColumn);

            var group = Selection();

            group.Kind = SchemaExplorerSelectionKind.GroupNode;
            group.IsGroupRow = true;

            CollectionAssert.DoesNotContain(Menu(LeftPanelTargetKind.QueryForm, group), SharedSchemaExplorerMenuCommand.AddColumn);
        }

        [TestMethod, TestCategory("F7U4BD")]
        public void LegacySuffixCommands_AreNotOfferedByAnyProviderOrHost()
        {
            foreach (var sourceType in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                foreach (var target in new[] { LeftPanelTargetKind.QueryForm, LeftPanelTargetKind.SchemaBrowserForm })
                {
                    foreach (var schemaType in new[] { "Tables", "Views" })
                    {
                        foreach (var column in new[] { false, true })
                        {
                            var menu = Menu(target, Selection(schemaType, column, sourceType));
                            var context = $"{sourceType}/{target}/{schemaType}/Column={column}";

                            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.PasteComma, context);
                            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.PasteCommaNewLine, context);
                            CollectionAssert.DoesNotContain(menu, SharedSchemaExplorerMenuCommand.PasteNewLine, context);
                        }
                    }
                }
            }
        }

        [TestMethod]
        public void CopyWithoutValidName_IsDenied()
        {
            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(null, out _));

            var selection = Selection();

            selection.SchemaName = " ";

            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));
        }
    }
}
