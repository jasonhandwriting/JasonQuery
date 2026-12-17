using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.Reflection;

namespace JasonQuery.Tests.UI.LeftPanel
{
    [TestClass]
    public sealed class SharedSchemaExplorerPastePolicyTests
    {
        private static SchemaExplorerSelectionInfo Selection(DataSourceType sourceType = DataSourceType.Oracle, string schemaType = "Tables", bool column = false)
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = column ? SchemaExplorerSelectionKind.ColumnInfo : SchemaExplorerSelectionKind.SchemaObject,
                SourceType = sourceType,
                SchemaType = schemaType,
                SchemaName = column ? "ID, VARCHAR2" : "ORDERS",
                SchemaNode = "public",
                SchemaDbo = "dbo",
                OracleSelectedOwner = sourceType == DataSourceType.Oracle ? "HR" : string.Empty,
                HasQualifiedOracleSelectedOwner = sourceType == DataSourceType.Oracle && !column,
                CopyPasteScope = sourceType == DataSourceType.Oracle ? "HR" : sourceType == DataSourceType.MySql ? "public" : string.Empty,
                CopyPasteRawName = column ? "ID" : "ORDERS",
                IsColumnInfoRow = column,
                DisplayRowIndex = 7,
                GroupLevel = 3
            };
        }

        private static string Build(LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection, SharedSchemaExplorerMenuCommand command)
        {
            Assert.IsTrue(SharedSchemaExplorerPastePolicy.TryBuildText(target, selection, command, out var result));
            return result;
        }

        [TestMethod]
        public void PasteCommandAllowlist_HasOnlyTwoPasteCommands()
        {
            foreach (SharedSchemaExplorerMenuCommand command in System.Enum.GetValues(typeof(SharedSchemaExplorerMenuCommand)))
            {
                var allowed = command == SharedSchemaExplorerMenuCommand.PasteSelectAll || command == SharedSchemaExplorerMenuCommand.PasteName;

                Assert.AreEqual(allowed, SharedSchemaExplorerPastePolicy.IsPasteCommand(command), command.ToString());
            }
        }

        [TestMethod, TestCategory("F7U4BD")]
        public void LegacySuffixPasteCommands_AreDenied()
        {
            foreach (var command in new[]
            {
                SharedSchemaExplorerMenuCommand.PasteComma,
                SharedSchemaExplorerMenuCommand.PasteCommaNewLine,
                SharedSchemaExplorerMenuCommand.PasteNewLine
            })
            {
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.IsPasteCommand(command));
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, Selection(), command, out var pasteText));
                Assert.AreEqual(string.Empty, pasteText);
            }
        }

        [TestMethod]
        public void ColumnNamePaste_UsesQualifiedRawName()
        {
            Assert.AreEqual("\"ID\"", Build(LeftPanelTargetKind.QueryForm, Selection(column: true), SharedSchemaExplorerMenuCommand.PasteName));
        }

        [TestMethod]
        public void TableNamePaste_UsesQualifiedName()
        {
            Assert.AreEqual("\"HR\".\"ORDERS\"", Build(LeftPanelTargetKind.QueryForm, Selection(), SharedSchemaExplorerMenuCommand.PasteName));
        }

        [TestMethod]
        public void OracleSelectAll_UsesQualifiedNameAndUppercaseSql()
        {
            Assert.AreEqual("SELECT * FROM \"HR\".\"ORDERS\"", Build(LeftPanelTargetKind.QueryForm, Selection(), SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void PostgreSqlSelectAll_QualifiesSchema()
        {
            Assert.AreEqual("select * from \"public\".\"ORDERS\"", Build(LeftPanelTargetKind.QueryForm, Selection(DataSourceType.PostgreSql), SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void SqlServerSelectAll_QualifiesSchema()
        {
            Assert.AreEqual("select * from [MyDB].[dbo].[ORDERS]", Build(LeftPanelTargetKind.QueryForm, SqlServerObjectSelection("Tables", "MyDB", "dbo", "ORDERS", "ORDERS"), SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void SqlServerSelectAll_DoesNotDuplicateSchema()
        {
            var selection = SqlServerObjectSelection("Tables", "MyDB", "dbo", "ORDERS", "dbo.ORDERS");

            Assert.AreEqual("select * from [MyDB].[dbo].[ORDERS]", Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void MySqlSelectAll_UsesQualifiedName()
        {
            Assert.AreEqual("select * from `public`.`ORDERS`", Build(LeftPanelTargetKind.QueryForm, Selection(DataSourceType.MySql), SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void ViewSelectAll_IsAvailable()
        {
            Assert.AreEqual("SELECT * FROM \"HR\".\"ORDERS\"", Build(LeftPanelTargetKind.QueryForm, Selection(schemaType: "Views"), SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void ViewColumn_SelectAllIsDenied()
        {
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, Selection(schemaType: "Views", column: true), SharedSchemaExplorerMenuCommand.PasteSelectAll, out _));
        }

        [TestMethod]
        public void TableColumn_SelectAllIsDenied()
        {
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, Selection(column: true), SharedSchemaExplorerMenuCommand.PasteSelectAll, out _));
        }

        [TestMethod]
        public void SchemaBrowserTable_SelectAllIsAvailable()
        {
            var target = LeftPanelTargetKind.SchemaBrowserForm;
            var command = SharedSchemaExplorerMenuCommand.PasteSelectAll;

            Assert.AreEqual("SELECT * FROM \"HR\".\"ORDERS\";", Build(target, Selection(), command));
            Assert.AreEqual("select * from \"public\".\"ORDERS\";", Build(target, Selection(DataSourceType.PostgreSql), command));
            Assert.AreEqual("select * from [MyDB].[dbo].[ORDERS];", Build(target, SqlServerObjectSelection("Tables", "MyDB", "dbo", "ORDERS", "dbo.ORDERS"), command));
            Assert.AreEqual("select * from `public`.`ORDERS`;", Build(target, Selection(DataSourceType.MySql), command));
            Assert.AreEqual("\"HR\".\"ORDERS\"", Build(target, Selection(), SharedSchemaExplorerMenuCommand.PasteName));
        }

        [TestMethod]
        public void V13ab_PostgreSqlSelectAllPreservesRawTableAndViewIdentity()
        {
            var table = Selection(DataSourceType.PostgreSql);

            table.SchemaNode = "jq_v13a_g_20261206";
            table.SchemaName = "MixedCaseTarget";

            Assert.AreEqual("select * from \"jq_v13a_g_20261206\".\"MixedCaseTarget\"", Build(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.PasteSelectAll));

            table.SchemaName = "mixedcasetarget";

            Assert.AreEqual("select * from \"jq_v13a_g_20261206\".\"mixedcasetarget\"", Build(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.PasteSelectAll));

            var view = Selection(DataSourceType.PostgreSql, "Views");

            view.SchemaNode = "Sales.Dept";
            view.SchemaName = "ReadViewR1";

            Assert.AreEqual("select * from \"Sales.Dept\".\"ReadViewR1\";", Build(LeftPanelTargetKind.SchemaBrowserForm, view, SharedSchemaExplorerMenuCommand.PasteSelectAll));

            view.SchemaNode = "sales";

            Assert.AreEqual("select * from \"sales\".\"ReadViewR1\";", Build(LeftPanelTargetKind.SchemaBrowserForm, view, SharedSchemaExplorerMenuCommand.PasteSelectAll));

            table.SchemaNode = "Sales.Dept";
            table.SchemaName = "\"A_test2\"";

            Assert.AreEqual("select * from \"Sales.Dept\".\"\"\"A_test2\"\"\"", Build(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.PasteSelectAll));

            table.SchemaName = "Order.Detail";

            Assert.AreEqual("select * from \"Sales.Dept\".\"Order.Detail\"", Build(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void V13ab_PostgreSqlSelectAllRejectsUnsupportedControlCharacters()
        {
            var selection = Selection(DataSourceType.PostgreSql);

            selection.SchemaName = "Bad\nName";

            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll, out var sql));
            Assert.AreEqual(string.Empty, sql);

            selection.SchemaName = "ORDERS";
            selection.SchemaNode = "Bad\rSchema";

            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll, out sql));
            Assert.AreEqual(string.Empty, sql);
        }

        [TestMethod]
        public void V13ab_PostgreSqlPasteNameAndCopyQuoteRawTableAndViewNames()
        {
            foreach (var type in new[] { "Tables", "Views" })
            {
                var selection = Selection(DataSourceType.PostgreSql, type);

                foreach (var pair in new[]
                {
                    (Raw: "MixedCaseTarget", Expected: "\"MixedCaseTarget\""),
                    (Raw: "mixedcasetarget", Expected: "\"mixedcasetarget\""),
                    (Raw: "Order.Detail", Expected: "\"Order.Detail\""),
                    (Raw: "\"A_test2\"", Expected: "\"\"\"A_test2\"\"\""),
                    (Raw: "select", Expected: "\"select\""),
                    (Raw: " a ", Expected: "\" a \"")
                })
                {
                    selection.SchemaName = pair.Raw;

                    var expected = "\"public\"." + pair.Expected;

                    Assert.AreEqual(expected, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.AreEqual(expected, Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var text));
                    Assert.AreEqual(expected, text);
                }
            }
        }

        [TestMethod]
        public void V13ab_PostgreSqlCopyAndPasteNameRejectUnsupportedControlCharacters()
        {
            var selection = Selection(DataSourceType.PostgreSql);

            foreach (var name in new[] { "Bad\rName", "Bad\nName", "Bad\0Name" })
            {
                selection.SchemaName = name;

                Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copyText));
                Assert.AreEqual(string.Empty, copyText);
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName, out var pasteText));
                Assert.AreEqual(string.Empty, pasteText);
            }
        }

        [TestMethod]
        public void V13ab_PostgreSqlUnverifiedColumnDisplayTextMustNotAuthorizeName()
        {
            var selection = Selection(DataSourceType.PostgreSql, column: true);

            //A decorated display string alone does not prove the raw column name.
            //The real column name might itself contain a comma followed by a space.
            selection.SchemaName = "Key, part, integer";

            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copyText));
            Assert.AreEqual(string.Empty, copyText);
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName, out var pasteText));
            Assert.AreEqual(string.Empty, pasteText);
        }

        [TestMethod]
        public void V13ab_PostgreSqlQualifiedColumnCopyAndPastePreserveRawName()
        {
            foreach (var type in new[] { "Tables", "Views" })
            {
                var selection = Selection(DataSourceType.PostgreSql, type, true);

                foreach (var pair in new[]
                {
                    (Raw: "KeyID", Expected: "\"KeyID\""),
                    (Raw: "line_no", Expected: "\"line_no\""),
                    (Raw: "Key, part", Expected: "\"Key, part\""),
                    (Raw: "a\"b", Expected: "\"a\"\"b\""),
                    (Raw: " select ", Expected: "\" select \"")
                })
                {
                    selection.SchemaName = pair.Raw + ", integer";

                    var row = CreateColumnMetadataRow(selection, pair.Raw);

                    var qualified = type == "Tables"
                        ? NonOracleSharedColumnDdlBridgePolicy.TryQualifySelection(selection, row)
                        : SharedSchemaExplorerContextMenuPolicy.TryQualifyPostgreSqlViewColumnName(selection, row);

                    Assert.IsTrue(qualified);
                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var text));
                    Assert.AreEqual(pair.Expected, text);
                    Assert.AreEqual(pair.Expected, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.AreEqual(pair.Expected, Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(selection, out var heading));
                    Assert.AreEqual(pair.Raw, heading);
                }
            }
        }

        [TestMethod]
        public void V13ab_PostgreSqlViewColumnQualificationDoesNotGrantTableDdlAndClearsStaleIdentity()
        {
            var selection = Selection(DataSourceType.PostgreSql, "Views", true);
            var row = CreateColumnMetadataRow(selection, "ID");

            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryQualifyPostgreSqlViewColumnName(selection, row));
            Assert.IsFalse(NonOracleSharedColumnDdlBridgePolicy.IsQualifiedColumnDataRow(selection));
            Assert.IsFalse(NonOracleSharedAddColumnPreviewPolicy.TryCreate(selection, out _));

            row["SchemaNode"] = "PUBLIC";

            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryQualifyPostgreSqlViewColumnName(selection, row));
            Assert.IsFalse(selection.HasQualifiedNonOracleColumnIdentity);
            Assert.AreEqual(string.Empty, selection.NonOracleRawColumnName);
            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));
            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(selection, out _));

            row["SchemaNode"] = selection.SchemaNode;
            row["Schema_Browser"] = "Other, integer";

            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryQualifyPostgreSqlViewColumnName(selection, row));

            row["Schema_Browser"] = selection.SchemaName;
            row["NonOracleMetadataColumnName"] = DBNull.Value;

            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryQualifyPostgreSqlViewColumnName(selection, row));
        }

        [TestMethod]
        public void V13ab_PostgreSqlVerifiedColumnControlCharactersAreRejectedAndHeadingIsSeparate()
        {
            var selection = Selection(DataSourceType.PostgreSql, "Views", true);

            selection.HasQualifiedNonOracleColumnIdentity = true;

            foreach (var name in new[] { "Bad\rName", "Bad\nName", "Bad\0Name" })
            {
                selection.NonOracleRawColumnName = name;

                Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var text));
                Assert.AreEqual(string.Empty, text);
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName, out _));
            }

            var table = Selection(DataSourceType.PostgreSql);

            table.SchemaName = "MixedCaseTarget";

            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(table, out var heading));
            Assert.AreEqual("MixedCaseTarget", heading);
            Assert.AreEqual("select * from \"public\".\"MixedCaseTarget\"", Build(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.PasteSelectAll));
        }

        [TestMethod]
        public void V13ab_PostgreSqlViewRowBuilderPublishesRawColumnMetadata()
        {
            var table = new DataTable();

            foreach (var field in new[] { "SchemaObject", "SchemaNode", "SchemaType", "SchemaName", "ColumnInfo", "NonOracleMetadataColumnName" })
            {
                table.Columns.Add(field, typeof(string));
            }

            var builder = typeof(SchemaExplorerSelectionInfo).Assembly.GetType("JasonQuery.Core.Database.Metadata.PostgreSql.View.PostgreSqlViewSchemaRowBuilder", true);
            var method = builder.GetMethod("Build", BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method);

            var row = (DataRow)method.Invoke(null, new object[] { table, table.Columns, "PostgreSQL", "Sales.Dept", "Views", "ReadViewR1", "Key, part", "integer" });

            Assert.AreEqual("Key, part", row["NonOracleMetadataColumnName"]);
            Assert.AreEqual("ReadViewR1", row["SchemaName"]);
        }

        private static DataRow CreateColumnMetadataRow(SchemaExplorerSelectionInfo selection, string rawName)
        {
            var table = new DataTable();

            foreach (var field in new[] { "SchemaNode", "SchemaType", "SchemaName", "Schema_Browser", "NonOracleMetadataColumnName" })
            {
                table.Columns.Add(field, typeof(string));
            }

            return table.Rows.Add(selection.SchemaNode, selection.SchemaType, "Parent", selection.SchemaName, rawName);
        }

        [TestMethod]
        public void V14a_A15_SqlServerCopyAndPastePreserveSeparateRawIdentifiers()
        {
            foreach (var type in new[] { "Tables", "Views" })
            {
                foreach (var pair in new[]
                {
                    (Raw: "Order.Detail", Expected: "[Order.Detail]"),
                    (Raw: "Sales.Dept.Order]Detail", Expected: "[Sales.Dept.Order]]Detail]"),
                    (Raw: "[Orders]", Expected: "[[Orders]]]"),
                    (Raw: "O'Brien", Expected: "[O'Brien]")
                })
                {
                    var display = "Sales.Dept." + pair.Raw;
                    var selection = SqlServerObjectSelection(type, "QA.DB]", "Sales.Dept", pair.Raw, display);
                    var name = "[QA.DB]]].[Sales.Dept]." + pair.Expected;
                    var sql = "select * from " + name;

                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(selection, out var heading));
                    Assert.AreEqual(display, heading);
                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copy));
                    Assert.AreEqual(name, copy);
                    Assert.AreEqual(name, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.AreEqual(name, Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.AreEqual(sql, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));
                    Assert.AreEqual(sql + ";", Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));
                }
            }
        }

        [TestMethod]
        public void V14a_A16_SqlServerDisplayCaptionAloneCannotAuthorizeObjectName()
        {
            foreach (var kind in new[] { SchemaExplorerSelectionKind.SchemaObject, SchemaExplorerSelectionKind.ExternalObject })
            {
                var selection = Selection(DataSourceType.SqlServer);

                selection.Kind = kind;
                selection.SchemaName = "dbo.Order.Detail";
                selection.SchemaNode = "MyDB";
                selection.ObjectId = "100";

                Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(selection, out var heading));
                Assert.AreEqual("dbo.Order.Detail", heading);

                AssertSqlServerNameDenied(selection);
            }
        }

        [TestMethod]
        public void V14a_A17_SqlServerObjectOutputRejectsMissingScopeAndUnsupportedCharacters()
        {
            foreach (var name in new[] { "Bad\rName", "Bad\nName", "Bad\0Name", "" })
            {
                AssertSqlServerNameDenied(SqlServerObjectSelection("Tables", "MyDB", "dbo", name, "dbo.Display"));
                AssertSqlServerNameDenied(SqlServerObjectSelection("Views", name, "dbo", "View1", "dbo.View1"));
                AssertSqlServerNameDenied(SqlServerObjectSelection("Tables", "MyDB", name, "Order1", "dbo.Order1"));
            }

            var selection = SqlServerObjectSelection("Tables", "MyDB", "dbo", "Order1", "dbo.Order1");

            selection.ObjectId = string.Empty;

            AssertSqlServerNameDenied(selection);
        }

        [TestMethod]
        public void V14a_A18_SqlServerQualifiedColumnUsesRawNameNotDatatypeCaption()
        {
            foreach (var type in new[] { "Tables", "Views" })
            {
                var selection = Selection(DataSourceType.SqlServer, type, true);

                selection.SchemaNode = "MyDB";
                selection.ObjectId = "100";
                selection.HasQualifiedNonOracleColumnIdentity = true;

                foreach (var pair in new[]
                {
                    (Raw: "Key, part", Expected: "[Key, part]"),
                    (Raw: "Key]ID", Expected: "[Key]]ID]"),
                    (Raw: "[Key]", Expected: "[[Key]]]"),
                    (Raw: " select ", Expected: "[ select ]")
                })
                {
                    selection.NonOracleRawColumnName = pair.Raw;
                    selection.SchemaName = pair.Raw + ", int";

                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copy));
                    Assert.AreEqual(pair.Expected, copy);
                    Assert.AreEqual(pair.Expected, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.AreEqual(pair.Expected, Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(selection, out var heading));
                    Assert.AreEqual(pair.Raw, heading);
                    Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll, out _));
                }
            }
        }

        [TestMethod]
        public void V14a_A19_SqlServerColumnRejectsUnverifiedOrInvalidRawName()
        {
            foreach (var type in new[] { "Tables", "Views" })
            {
                var selection = Selection(DataSourceType.SqlServer, type, true);

                selection.SchemaName = "Key, part, int";
                selection.SchemaNode = "MyDB";
                selection.ObjectId = "100";

                AssertSqlServerNameDenied(selection);

                selection.HasQualifiedNonOracleColumnIdentity = true;

                foreach (var name in new[] { "Bad\rName", "Bad\nName", "Bad\0Name", "" })
                {
                    selection.NonOracleRawColumnName = name;
                    AssertSqlServerNameDenied(selection);
                }
            }
        }

        [TestMethod]
        public void V14a_A20_SqlServerTableAndViewBuildersPublishRawObjectAndColumnMetadata()
        {
            foreach (var type in new[] { "Table", "View" })
            {
                var table = CreateSqlServerIdentityTable();

                table.Columns.Add("ColumnInfo", typeof(string));
                table.Columns.Add("SchemaObject", typeof(string));

                var assembly = typeof(SchemaExplorerSelectionInfo).Assembly;
                var metadata = Activator.CreateInstance(assembly.GetType("JasonQuery.Core.Database.Metadata.SqlServer.SqlServerMetadataContext", true), true);

                metadata.GetType().GetProperty("databaseName").SetValue(metadata, "QA.DB]");
                metadata.GetType().GetProperty("connectionName").SetValue(metadata, "Connection");
                metadata.GetType().GetProperty("dtSchema").SetValue(metadata, table);

                var prefix = "JasonQuery.Core.Database.Metadata.SqlServer." + type + ".SqlServer" + type;
                var context = Activator.CreateInstance(assembly.GetType(prefix + "SchemaBuildContext", true), true);

                context.GetType().GetProperty("metadataContext").SetValue(context, metadata);

                var builder = Activator.CreateInstance(assembly.GetType(prefix + "SchemaRowBuilder", true), true);
                var method = builder.GetType().GetMethod("Build", BindingFlags.Public | BindingFlags.Instance);

                Assert.IsNotNull(method);

                var objects = new DataTable();

                objects.Columns.Add("Schema_Dbo", typeof(string));
                objects.Columns.Add("Name", typeof(string));
                objects.Columns.Add("Object_ID", typeof(int));
                objects.Columns.Add("Create_Date", typeof(DateTime));
                objects.Columns.Add("Modify_Date", typeof(DateTime));

                var obj = objects.Rows.Add("Sales.Dept", "Sales.Dept.Order]Detail", 100, new DateTime(2026, 12, 9), new DateTime(2026, 12, 9));
                var columns = new DataTable();

                columns.Columns.Add(type == "Table" ? "Column_Name" : "ColumnName", typeof(string));
                columns.Columns.Add(type == "Table" ? "Data_Type" : "ColumnType", typeof(string));
                columns.Columns.Add("Character_Maximum_Length", typeof(int));

                var column = columns.Rows.Add("Key, part]", "int", 0);

                foreach (var columnRow in new[] { column, (DataRow)null })
                {
                    var row = (DataRow)method.Invoke(builder, new object[] { context, obj, columnRow, type + "s" });

                    Assert.AreEqual("Sales.Dept.Order]Detail", row["SqlServerMetadataObjectName"]);
                    Assert.AreEqual("Sales.Dept", row["SchemaDbo"]);
                    Assert.AreEqual("100", row["ObjectID"]);

                    if (columnRow != null)
                    {
                        Assert.AreEqual("Key, part]", row["NonOracleMetadataColumnName"]);
                    }
                }
            }
        }

        [TestMethod]
        public void V14a_A21_SqlServerGroupedSelectionUsesExactScopeAndRejectsConflictingRawNames()
        {
            foreach (var type in new[] { "Tables", "Views" })
            {
                var table = CreateSqlServerIdentityTable();

                AddSqlServerIdentityRow(table, "OtherDB", type, "dbo.Order.Detail", "Other", "200");
                AddSqlServerIdentityRow(table, "MyDB", type, "dbo.Order.Detail", "Order.Detail", "100");
                AddSqlServerIdentityRow(table, "MyDB", type, "dbo.Order.Detail", "Order.Detail", "100");

                var method = typeof(SchemaExplorerSelectionResolver).GetMethod("FillDatabaseSpecificInfoForGroupRow", BindingFlags.NonPublic | BindingFlags.Static);

                Assert.IsNotNull(method);

                var selection = Selection(DataSourceType.SqlServer, type);

                selection.IsGroupRow = true;
                selection.SchemaName = "dbo.Order.Detail";
                method.Invoke(null, new object[] { selection, table, "MyDB", true });

                Assert.AreEqual("MyDB", selection.SchemaNode);
                Assert.AreEqual("100", selection.ObjectId);
                Assert.AreEqual("Order.Detail", GetSqlServerRawObjectName(selection));
                Assert.AreEqual("select * from [MyDB].[dbo].[Order.Detail]", Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));

                AddSqlServerIdentityRow(table, "MyDB", type, "dbo.Order.Detail", "Different", "100");

                method.Invoke(null, new object[] { selection, table, "MyDB", true });

                AssertSqlServerNameDenied(selection);
            }
        }

        [TestMethod]
        public void V14a_A22_SqlServerViewColumnQualificationNeverGrantsTableDdl()
        {
            var selection = Selection(DataSourceType.SqlServer, "Views", true);

            selection.SchemaNode = "MyDB";
            selection.SchemaDbo = "dbo";
            selection.ObjectId = "100";
            selection.SchemaName = "Key, part], int";

            var table = CreateSqlServerIdentityTable();
            var row = AddSqlServerIdentityRow(table, "MyDB", "Views", "dbo.View1", "View1", "100");

            row["Schema_Browser"] = selection.SchemaName;
            row["NonOracleMetadataColumnName"] = "Key, part]";

            var method = typeof(SharedSchemaExplorerContextMenuPolicy).GetMethod("TryQualifySqlServerViewColumnName", BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method);
            Assert.IsTrue((bool)method.Invoke(null, new object[] { selection, row }));
            Assert.IsFalse(NonOracleSharedColumnDdlBridgePolicy.IsQualifiedColumnDataRow(selection));
            Assert.IsFalse(NonOracleSharedAddColumnPreviewPolicy.TryCreate(selection, out _));
            Assert.AreEqual("[Key, part]]]", Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));

            row["ObjectID"] = "200";

            Assert.IsFalse((bool)method.Invoke(null, new object[] { selection, row }));
            Assert.IsFalse(selection.HasQualifiedNonOracleColumnIdentity);
            Assert.AreEqual(string.Empty, selection.NonOracleRawColumnName);

            AssertSqlServerNameDenied(selection);
        }

        [TestMethod]
        public void V14a_A23_SqlServerDataRowSelectionUsesRawMetadataNotDisplayCaption()
        {
            var table = CreateSqlServerIdentityTable();
            var row = AddSqlServerIdentityRow(table, "MyDB", "Tables", "dbo.dbo.Order.Detail", "dbo.Order.Detail", "100");

            row["Schema_Browser"] = "dbo.dbo.Order.Detail";

            var selection = Selection(DataSourceType.SqlServer);
            var method = typeof(SchemaExplorerSelectionResolver).GetMethod("FillSelectionFromDataRow", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.IsNotNull(method);

            method.Invoke(null, new object[] { selection, row });

            Assert.AreEqual("dbo.Order.Detail", GetSqlServerRawObjectName(selection));
            Assert.AreEqual("select * from [MyDB].[dbo].[dbo.Order.Detail]", Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));

            row["SqlServerMetadataObjectName"] = DBNull.Value;
            method.Invoke(null, new object[] { selection, row });

            AssertSqlServerNameDenied(selection);
        }

        private static SchemaExplorerSelectionInfo SqlServerObjectSelection(string type, string database, string schema, string raw, string display)
        {
            var selection = Selection(DataSourceType.SqlServer, type);

            selection.SchemaNode = database;
            selection.SchemaDbo = schema;
            selection.SchemaName = display;
            selection.ObjectId = "100";

            //Forward-compatible fixture: A2 must compile before B2 adds these properties.
            typeof(SchemaExplorerSelectionInfo).GetProperty("SqlServerRawObjectName")?.SetValue(selection, raw);
            typeof(SchemaExplorerSelectionInfo).GetProperty("HasQualifiedSqlServerObjectIdentity")?.SetValue(selection, true);

            return selection;
        }

        private static string GetSqlServerRawObjectName(SchemaExplorerSelectionInfo selection)
        {
            var property = typeof(SchemaExplorerSelectionInfo).GetProperty("SqlServerRawObjectName");

            Assert.IsNotNull(property, "Raw SQL Server object identity is not yet published.");

            var qualified = typeof(SchemaExplorerSelectionInfo).GetProperty("HasQualifiedSqlServerObjectIdentity");

            Assert.IsNotNull(qualified);
            Assert.IsTrue((bool)qualified.GetValue(selection));

            return (string)property.GetValue(selection);
        }

        private static void AssertSqlServerNameDenied(SchemaExplorerSelectionInfo selection)
        {
            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copy));
            Assert.AreEqual(string.Empty, copy);

            foreach (var command in new[] { SharedSchemaExplorerMenuCommand.PasteName, SharedSchemaExplorerMenuCommand.PasteSelectAll })
            {
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, command, out var text));
                Assert.AreEqual(string.Empty, text);
            }
        }

        private static DataTable CreateSqlServerIdentityTable()
        {
            var table = new DataTable();

            foreach (var name in new[] { "SchemaNode", "SchemaDbo", "SchemaType", "SchemaName", "Schema_Browser", "ObjectID", "CreateDate", "ModifyDate", "SqlServerMetadataObjectName", "NonOracleMetadataColumnName" })
            {
                table.Columns.Add(name, typeof(string));
            }
            return table;
        }

        private static DataRow AddSqlServerIdentityRow(DataTable table, string database, string type, string display, string raw, string id)
        {
            var row = table.NewRow();

            row["SchemaNode"] = database;
            row["SchemaDbo"] = "dbo";
            row["SchemaType"] = type;
            row["SchemaName"] = display;
            row["Schema_Browser"] = display;
            row["ObjectID"] = id;
            row["SqlServerMetadataObjectName"] = raw;
            table.Rows.Add(row);

            return row;
        }

        [TestMethod]
        public void MissingPostgreSqlSchema_SelectAllIsDenied()
        {
            var selection = Selection(DataSourceType.PostgreSql);

            selection.SchemaNode = " ";

            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll, out _));
        }

        [TestMethod]
        public void MissingSqlServerSchema_SelectAllIsDenied()
        {
            var selection = Selection(DataSourceType.SqlServer);

            selection.SchemaDbo = "";

            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll, out _));
        }

        [TestMethod]
        public void NoneTarget_IsDenied()
        {
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.None, Selection(), SharedSchemaExplorerMenuCommand.PasteName, out _));
        }

        [TestMethod]
        public void NullSelection_IsDenied()
        {
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, null, SharedSchemaExplorerMenuCommand.PasteName, out _));
        }

        [TestMethod]
        public void InvalidDatabase_IsDenied()
        {
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, Selection(DataSourceType.None), SharedSchemaExplorerMenuCommand.PasteName, out _));
        }

        [TestMethod]
        public void NonPasteCommands_AreDenied()
        {
            foreach (var command in new[]
            {
                SharedSchemaExplorerMenuCommand.CopyToClipboard,
                SharedSchemaExplorerMenuCommand.ShowDdl,
                SharedSchemaExplorerMenuCommand.GenerateSqlStatement,
                SharedSchemaExplorerMenuCommand.DropColumn,
                SharedSchemaExplorerMenuCommand.TruncateTable
            })
            {
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, Selection(), command, out _), command.ToString());
            }
        }

        [TestMethod]
        public void V14a_CP01_FourProviderMenuOrdersNameBeforeSelect()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                foreach (var type in new[] { "Tables", "Views" })
                {
                    foreach (var target in new[] { LeftPanelTargetKind.QueryForm, LeftPanelTargetKind.SchemaBrowserForm, LeftPanelTargetKind.OtherForm })
                    {
                        var menu = SharedSchemaExplorerContextMenuPolicy.Plan(target, Selection(provider, type));

                        Assert.AreEqual(SharedSchemaExplorerMenuCommand.CopyToClipboard, menu[menu.Count - 3]);
                        Assert.AreEqual(SharedSchemaExplorerMenuCommand.PasteName, menu[menu.Count - 2]);
                        Assert.AreEqual(SharedSchemaExplorerMenuCommand.PasteSelectAll, menu[menu.Count - 1]);

                        var columnMenu = SharedSchemaExplorerContextMenuPolicy.Plan(target, Selection(provider, type, true));

                        Assert.AreEqual(SharedSchemaExplorerMenuCommand.CopyToClipboard, columnMenu[columnMenu.Count - 2]);
                        Assert.AreEqual(SharedSchemaExplorerMenuCommand.PasteName, columnMenu[columnMenu.Count - 1]);
                    }
                }
            }
        }

        [TestMethod]
        public void V14a_CP02_PostgreSqlCopyAndPasteShareExactQualifiedName()
        {
            var selection = Selection(DataSourceType.PostgreSql);
            selection.SchemaNode = "Sales.Dept";
            selection.SchemaName = "R&\"D";
            var expected = "\"Sales.Dept\".\"R&\"\"D\"";

            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copy));
            Assert.AreEqual(expected, copy);
            Assert.AreEqual(expected, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
            Assert.AreEqual("select * from " + expected + ";", Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));
            Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetDisplayText(selection, out var heading));
            Assert.AreEqual(selection.SchemaName, heading);

            foreach (var scope in new[] { "", " ", "Bad\rScope", "Bad\nScope", "Bad\0Scope" })
            {
                selection.SchemaNode = scope;
                Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out copy));
                Assert.AreEqual(string.Empty, copy);
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName, out _));
                Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll, out _));
            }
        }

        [TestMethod]
        public void V14a_CP03_FourProviderCaptionUsesPayloadAndEscapesMnemonicOnly()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                var selection = provider == DataSourceType.SqlServer
                    ? SqlServerObjectSelection("Tables", "MyDB", "dbo", "R&D", "dbo.R&D")
                    : Selection(provider);

                if (provider != DataSourceType.SqlServer)
                {
                    selection.SchemaName = "R&D";
                    selection.CopyPasteRawName = "R&D";
                }

                Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copy));
                Assert.IsTrue(copy.Contains("R&D"));
                Assert.IsFalse(copy.Contains("R&&D"));

                foreach (var target in new[] { LeftPanelTargetKind.QueryForm, LeftPanelTargetKind.SchemaBrowserForm })
                {
                    Assert.AreEqual("Copy " + copy.Replace("&", "&&"), SharedSchemaExplorerContextMenuPolicy.BuildCopyPasteCaption("Copy", target, selection, SharedSchemaExplorerMenuCommand.CopyToClipboard));
                    foreach (var command in new[] { SharedSchemaExplorerMenuCommand.PasteName, SharedSchemaExplorerMenuCommand.PasteSelectAll })
                    {
                        var payload = Build(target, selection, command);
                        Assert.IsTrue(payload.Contains("R&D"));
                        Assert.IsFalse(payload.Contains("R&&D"));
                        Assert.AreEqual("Paste " + payload.Replace("&", "&&"), SharedSchemaExplorerContextMenuPolicy.BuildCopyPasteCaption("Paste", target, selection, command));
                    }
                }
            }
        }

        [TestMethod]
        public void V14a_CP04_RejectedPayloadDoesNotPublishMisleadingCaption()
        {
            var selection = Selection(DataSourceType.PostgreSql);
            selection.SchemaNode = string.Empty;

            foreach (var command in new[] { SharedSchemaExplorerMenuCommand.CopyToClipboard, SharedSchemaExplorerMenuCommand.PasteName, SharedSchemaExplorerMenuCommand.PasteSelectAll })
            {
                Assert.AreEqual("Command", SharedSchemaExplorerContextMenuPolicy.BuildCopyPasteCaption("Command", LeftPanelTargetKind.QueryForm, selection, command));
            }
        }

        private static DataTable CopyPasteMetadata()
        {
            var table = new DataTable();

            foreach (var field in new[] { "SchemaObject", "SchemaNode", "SchemaType", "SchemaName", "Schema_Browser", "OracleMetadataOwner", "OracleMetadataTableName", "OracleMetadataColumnName", "MySqlMetadataObjectName", "NonOracleMetadataColumnName" })
            {
                table.Columns.Add(field, typeof(string));
            }

            return table;
        }

        private static DataRow AddCopyPasteMetadata(DataTable table, string scope, string type, string name, string column)
        {
            return table.Rows.Add("Connection", scope, type, name, column + ", INTEGER", scope, name, column, name, column);
        }

        [TestMethod]
        public void V14a_CP05_OracleMySqlGroupUsesRawScopeAndName()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.MySql })
            {
                foreach (var type in new[] { "Tables", "Views" })
                {
                    var oracle = provider == DataSourceType.Oracle;
                    var selection = Selection(provider, type);
                    var scope = oracle ? "MiXeD" : "db`scope";
                    var name = oracle ? "Order.Detail" : "Order`Detail";

                    selection.SchemaNode = scope;
                    selection.OracleSelectedOwner = oracle ? scope : string.Empty;
                    selection.HasQualifiedOracleSelectedOwner = oracle;
                    selection.SchemaName = name;
                    selection.IsGroupRow = true;

                    using (var metadata = CopyPasteMetadata())
                    {
                        if (!oracle)
                        {
                            AddCopyPasteMetadata(metadata, "OtherDB", type, name, "ID");
                        }

                        AddCopyPasteMetadata(metadata, scope, type, name, "ID");
                        AddCopyPasteMetadata(metadata, scope, type, name, "Other");

                        Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName(selection, metadata, null, oracle ? scope : string.Empty));

                        var expected = oracle ? "\"MiXeD\".\"Order.Detail\"" : "`db``scope`.`Order``Detail`";

                        Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copy));
                        Assert.AreEqual(expected, copy);
                        Assert.AreEqual(expected, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                        Assert.AreEqual((oracle ? "SELECT * FROM " : "select * from ") + expected + ";", Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));
                    }
                }
            }
        }

        [TestMethod]
        public void V14a_CP06_MissingOrConflictingRawGroupIdentityRevokesName()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.MySql })
            {
                var oracle = provider == DataSourceType.Oracle;
                var selection = Selection(provider);

                selection.IsGroupRow = true;

                var scope = oracle ? "HR" : "public";

                using (var metadata = CopyPasteMetadata())
                {
                    AddCopyPasteMetadata(metadata, scope, "Tables", "ORDERS", "ID");

                    Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName(selection, metadata, null, "HR"));

                    var conflict = AddCopyPasteMetadata(metadata, scope, "Tables", "ORDERS", "ID");

                    conflict[oracle ? "OracleMetadataTableName" : "MySqlMetadataObjectName"] = "Wrong";

                    Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName(selection, metadata, null, "HR"));
                    Assert.AreEqual(string.Empty, selection.CopyPasteRawName);
                    Assert.AreEqual(string.Empty, selection.CopyPasteScope);
                    Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));

                    conflict[oracle ? "OracleMetadataTableName" : "MySqlMetadataObjectName"] = DBNull.Value;

                    Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName(selection, metadata, null, "HR"));
                }
            }
        }

        [TestMethod]
        public void V14a_CP07_TableAndViewColumnUseRawNameWithoutGrantingDdlAuthority()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.MySql })
            {
                foreach (var type in new[] { "Tables", "Views" })
                {
                    var oracle = provider == DataSourceType.Oracle;
                    var scope = oracle ? "HR" : "public";
                    var selection = Selection(provider, type, true);
                    var raw = oracle ? "Key, part\"" : "Key, part`";
                    selection.SchemaName = raw + ", INTEGER";
                    using (var metadata = CopyPasteMetadata())
                    {
                        var row = AddCopyPasteMetadata(metadata, scope, type, "ORDERS", raw);
                        Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName(selection, metadata, row, "HR"));
                        Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var copy));
                        Assert.AreEqual(oracle ? "\"Key, part\"\"\"" : "`Key, part```", copy);
                        Assert.AreEqual(copy, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
                        Assert.IsFalse(selection.HasQualifiedOracleColumnIdentity);
                        Assert.IsFalse(selection.HasQualifiedOracleSelectedOwner);
                        Assert.IsFalse(selection.HasQualifiedNonOracleColumnIdentity);
                        Assert.IsFalse(selection.HasQualifiedNonOracleColumnParent);
                        if (oracle)
                        {
                            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName(selection, metadata, row, "WRONG"));
                            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));
                        }

                        row[oracle ? "OracleMetadataColumnName" : "NonOracleMetadataColumnName"] = DBNull.Value;
                        Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryQualifyOracleMySqlCopyPasteName(selection, metadata, row, "HR"));
                        Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));
                    }
                }
            }
        }

        [TestMethod]
        public void V14a_CP08_UnverifiedCaptionAndInvalidRawNamesCannotAuthorizeCopyPaste()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.MySql })
            {
                foreach (var column in new[] { false, true })
                {
                    var selection = Selection(provider, column: column);
                    foreach (var raw in new[] { "", " ", "a\rb", "a\nb", "a\0b", "a\tb" })
                    {
                        selection.CopyPasteRawName = raw;
                        Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));
                        Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName, out _));
                    }

                    selection.CopyPasteRawName = "ORDERS";
                    selection.CopyPasteScope = string.Empty;
                    Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out _));
                }
            }
        }

        [TestMethod]
        public void V14a_CP09_NewRawObjectMetadataIsHiddenInSharedSnapshot()
        {
            foreach (var provider in new[] { DataSourceType.MySql, DataSourceType.SqlServer })
            {
                using (var metadata = CopyPasteMetadata())
                {
                    var field = provider == DataSourceType.MySql ? "MySqlMetadataObjectName" : "SqlServerMetadataObjectName";
                    if (!metadata.Columns.Contains(field))
                    {
                        metadata.Columns.Add(field, typeof(string));
                    }

                    var row = AddCopyPasteMetadata(metadata, "DB", "Views", "ORDERS", "ID");
                    row[field] = "ORDERS";
                    Assert.IsTrue(SharedSchemaMetadataSnapshotPolicy.TryCapture(metadata, provider, true, 1, out var snapshot));
                    using (snapshot.Table)
                    {
                        CollectionAssert.Contains(snapshot.HiddenColumns, field);
                        Assert.AreEqual("ORDERS", snapshot.Table.Rows[0][field]);
                    }
                }
            }
        }

        [TestMethod]
        public void V14a_CP10_OracleAndMySqlBuildersPublishRawIdentifiers()
        {
            var assembly = typeof(SchemaExplorerSelectionInfo).Assembly;
            using (var target = CopyPasteMetadata())
            using (var columns = new DataTable())
            {
                target.Columns["Schema_Browser"].ColumnName = "ColumnInfo";
                columns.Columns.Add("ViewName");
                columns.Columns.Add("OracleMetadataOwner");
                columns.Columns.Add("ColumnName");
                columns.Columns.Add("ColumnType");
                columns.Rows.Add("View.Detail", "MiXeD", "Key, part", "INTEGER");
                var context = Activator.CreateInstance(assembly.GetType("JasonQuery.Core.Database.Metadata.Oracle.OracleMetadataContext", true), true);
                context.GetType().GetProperty("TargetSchemaTable").SetValue(context, target);
                context.GetType().GetProperty("DbConnectionName").SetValue(context, "Connection");
                var organizer = assembly.GetType("JasonQuery.Core.Database.Metadata.Oracle.View.OracleViewMetadataOrganizer", true);
                var map = organizer.GetMethod("BuildViewColumnInfoMap", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null, new object[] { columns });
                organizer.GetMethod("AddSchemaRows", BindingFlags.NonPublic | BindingFlags.Static).Invoke(null,
                    new object[] { context, target.Columns, "Views", "View.Detail", "MiXeD", map });
                Assert.AreEqual(1, target.Rows.Count);
                Assert.AreEqual("View.Detail", target.Rows[0]["OracleMetadataTableName"]);
                Assert.AreEqual("Key, part", target.Rows[0]["OracleMetadataColumnName"]);
                Assert.AreEqual("MiXeD", target.Rows[0]["OracleMetadataOwner"]);
            }

            foreach (var type in new[] { "Table", "View" })
            {
                using (var target = CopyPasteMetadata())
                using (var columns = new DataTable())
                using (var objects = new DataTable())
                {
                    target.Columns["Schema_Browser"].ColumnName = "ColumnInfo";
                    columns.Columns.Add("ColumnName");
                    columns.Columns.Add("ColumnType");
                    var column = columns.Rows.Add("Key, part`", "int");
                    objects.Columns.Add(type + "Name");
                    var obj = objects.Rows.Add("Object`Name");
                    var prefix = "JasonQuery.Core.Database.Metadata.MySql." + type + ".MySql" + type;
                    var context = Activator.CreateInstance(assembly.GetType(prefix + "SchemaBuildContext", true), true);
                    context.GetType().GetProperty("SchemaTable").SetValue(context, target);
                    context.GetType().GetProperty("DatabaseName").SetValue(context, "Db.Scope");
                    context.GetType().GetProperty("ConnectionName").SetValue(context, "Connection");
                    var map = new System.Collections.Generic.Dictionary<(string SchemaName, string TableName), System.Collections.Generic.List<DataRow>>
                    {
                        { ("Db.Scope", "Object`Name"), new System.Collections.Generic.List<DataRow> { column } }
                    };
                    context.GetType().GetProperty(type + "ColumnInfoMap").SetValue(context, map);
                    context.GetType().GetProperty(type + "Rows").SetValue(context, new System.Collections.Generic.List<DataRow> { obj });
                    var builder = assembly.GetType(prefix + "SchemaRowBuilder", true);
                    var args = type == "Table" ? new object[] { context, obj, 1L } : new object[] { context, "Object`Name" };
                    var rows = (System.Collections.Generic.List<DataRow>)builder.GetMethod("BuildRows", BindingFlags.Public | BindingFlags.Static).Invoke(null, args);
                    Assert.AreEqual(1, rows.Count);
                    Assert.AreEqual("Db.Scope", rows[0]["SchemaNode"]);
                    Assert.AreEqual("Object`Name", rows[0]["MySqlMetadataObjectName"]);
                    Assert.AreEqual("Key, part`", rows[0]["NonOracleMetadataColumnName"]);
                }
            }
        }

        [TestMethod]
        public void GroupColumn_IsDenied()
        {
            var selection = Selection(column: true);

            selection.IsGroupRow = true;

            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName, out _));
        }
        [TestMethod]
        public void V17B103_OtherFormPayloadMatchesBrowserForFourProviders()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                foreach (var type in new[] { "Tables", "Views" })
                {
                    var selection = provider == DataSourceType.SqlServer ? SqlServerObjectSelection(type, "MyDB", "dbo", "ORDERS", "dbo.ORDERS") : Selection(provider, type);

                    foreach (var command in new[] { SharedSchemaExplorerMenuCommand.PasteName, SharedSchemaExplorerMenuCommand.PasteSelectAll })
                    {
                        var expected = Build(LeftPanelTargetKind.SchemaBrowserForm, selection, command);

                        Assert.AreEqual(expected, Build(LeftPanelTargetKind.OtherForm, selection, command), provider + "/" + type + "/" + command);
                    }
                }
            }
        }

        [TestMethod]
        public void V17B104_OtherFormDoesNotAllowColumnSelectOrInvalidPayload_GREEN()
        {
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.OtherForm, Selection(column: true), SharedSchemaExplorerMenuCommand.PasteSelectAll, out _));
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.OtherForm, null, SharedSchemaExplorerMenuCommand.PasteName, out _));
            var selection = Selection(DataSourceType.PostgreSql);
            selection.SchemaNode = string.Empty;
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.OtherForm, selection, SharedSchemaExplorerMenuCommand.PasteName, out _));
        }


        [TestMethod]
        [TestCategory("V17F1B1a")]
        [DataRow(DataSourceType.Oracle, "SYS", "", "_AABBCC_VIEW", "\"SYS\".\"_AABBCC_VIEW\"")]
        [DataRow(DataSourceType.PostgreSql, "Sales.Region", "", "MixedCaseTable", "\"Sales.Region\".\"MixedCaseTable\"")]
        [DataRow(DataSourceType.SqlServer, "MyDB", "dbo", "dbo.A]B", "[MyDB].[dbo].[dbo.A]]B]")]
        [DataRow(DataSourceType.MySql, "Db.Scope", "", "Order`Details", "`Db.Scope`.`Order``Details`")]
        public void V17F1B1a03_SharedBuilderMatchesActualF7PasteSelect(DataSourceType provider, string scope, string schema, string rawName, string expected)
        {
            var selection = provider == DataSourceType.SqlServer ? SqlServerObjectSelection("Views", scope, schema, rawName, schema + "." + rawName) : Selection(provider, "Views");

            if (provider != DataSourceType.SqlServer)
            {
                selection.SchemaName = rawName;
                selection.SchemaNode = scope;
                selection.CopyPasteRawName = rawName;
                selection.CopyPasteScope = scope;
            }

            if (provider == DataSourceType.Oracle)
            {
                selection.OracleSelectedOwner = scope;
            }

            var keyword = provider == DataSourceType.Oracle ? "SELECT * FROM " : "select * from ";

            Assert.AreEqual(expected, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteName));
            Assert.AreEqual(keyword + expected, Build(LeftPanelTargetKind.QueryForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));
            Assert.AreEqual(keyword + expected + ";", Build(LeftPanelTargetKind.SchemaBrowserForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));
            Assert.AreEqual(keyword + expected + ";", Build(LeftPanelTargetKind.OtherForm, selection, SharedSchemaExplorerMenuCommand.PasteSelectAll));

            var policy = typeof(SharedSchemaExplorerPastePolicy).Assembly.GetType("JasonQuery.Core.Database.DdlPreview.DdlIdentifierQuotingPolicy", true);
            var method = policy.GetMethod("BuildQualifiedObjectName", new[] { typeof(DataSourceType), typeof(string), typeof(string), typeof(string) });

            Assert.IsNotNull(method, "V17-F1-B1a: the shared raw qualified object name builder is missing.");
            Assert.AreEqual(expected, (string)method.Invoke(null, new object[] { provider, scope, schema, rawName }));
        }

    }
}
