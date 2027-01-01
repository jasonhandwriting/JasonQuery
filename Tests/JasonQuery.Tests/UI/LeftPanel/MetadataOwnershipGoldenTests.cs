using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Metadata.SqlServer;
using JasonQuery.Core.Database.Metadata.SqlServer.QueryEditor;
using JasonQuery.Core.Database.Metadata.SqlServer.Table;
using JasonQuery.Core.Database.Metadata.SqlServer.View;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //LR-S3-B: data-only Golden contracts and limited source wiring checks.
    //No database connection, WinForms or C1 control is created by these tests.
    [TestClass]
    [TestCategory("LRS3B")]
    public sealed class MetadataOwnershipGoldenTests
    {
        private const string DbName = "MyDB";
        private const string ExcludeClause = "\r\n   AND Is_Ms_Shipped <> 1";

        private static DataTable Strings(params string[] names)
        {
            var table = new DataTable();

            foreach (var name in names)
            {
                table.Columns.Add(name, typeof(string));
            }

            return table;
        }

        private static SqlServerMetadataContext Context()
        {
            return new SqlServerMetadataContext
            {
                connectionName = "SQL Server",
                databaseName = DbName,
                dtSchema = Strings("SchemaObject", "SchemaNode", "SchemaDbo", "SchemaType", "SchemaName", "ColumnInfo", "ObjectID", "CreateDate", "ModifyDate", "NonOracleMetadataColumnName")
            };
        }

        private static DataTable Objects()
        {
            return Strings("DbName", "Schema_Dbo", "Name", "Object_ID", "Create_Date", "Modify_Date");
        }

        private static void AddObject(DataTable table, string schema, string name, string objectId)
        {
            table.Rows.Add(DbName, schema, name, objectId, "2026/12/01 01:00:00", "2026/12/01 01:00:00");
        }

        private static DataTable ViewColumns()
        {
            return Strings("DbName", "SchemaDbo", "ViewName", "OrdinalPosition", "ColumnName", "ColumnType");
        }

        private static DataTable TableColumns()
        {
            return Strings("DbName", "SchemaDbo", "Table_Name", "Column_Name", "Data_Type", "Character_Maximum_Length", "Ordinal_Position");
        }

        private static string[] CollectLoaderSql(bool excludeNative)
        {
            var sql = new List<string>();
            var collected = false;
            var context = Context();

            var options = new SqlServerQueryEditorMetadataLoadOptions
            {
                excludeIsMsShippedClause = excludeNative ? ExcludeClause : string.Empty,
                sortByColumnName = "Ordinal_Position;"
            };

            new SqlServerQueryEditorMetadataLoader().Load
            (
                context, options, statement =>
                {
                    sql.Add(statement);
                    return new DataTable();
                },
                (functions, tables, triggers, views) =>
                {
                    collected = true;
                }
            );

            Assert.IsTrue(collected, "Use the collection-only path, not shared AutoComplete publication.");
            Assert.AreEqual(0, context.dtSchema.Rows.Count);

            return sql.ToArray();
        }

        private static string Statement(string[] statements, string description)
        {
            var matches = statements.Where(sql => sql.IndexOf(description, StringComparison.Ordinal) >= 0).ToArray();

            Assert.AreEqual(1, matches.Length, "Expected one metadata query: " + description);
            return matches[0];
        }

        private static bool ExcludesNative(string sql)
        {
            return Regex.IsMatch(sql, @"\bIs_Ms_Shipped\s*(?:(?:<>|!=)\s*1|=\s*0)\b", RegexOptions.IgnoreCase);
        }

        [TestMethod]
        public void B01_ViewColumnQueryCoversTheAllObjectsCatalog()
        {
            var statements = CollectLoaderSql(false);
            var views = Statement(statements, "---Get View Information");
            var columns = Statement(statements, "---Get View Column Information");

            Assert.IsTrue(Regex.IsMatch(views, @"\bsys\.All_Objects\b", RegexOptions.IgnoreCase));
            Assert.IsTrue(Regex.IsMatch(columns, @"\bsys\.All_Objects\b", RegexOptions.IgnoreCase), "Column query must cover system and user views from the object catalog.");
            Assert.IsTrue(Regex.IsMatch(columns, @"\bsys\.All_Columns\b", RegexOptions.IgnoreCase), "Column catalog must include system object columns.");
            Assert.IsTrue(Regex.IsMatch(columns, @"\bType\s*=\s*'V'", RegexOptions.IgnoreCase), "All-object query must remain restricted to views.");
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void B02_ExcludeNativeOptionReachesObjectAndViewColumnQueries(bool excludeNative)
        {
            var statements = CollectLoaderSql(excludeNative);

            foreach (var description in new[] { "---Get Function Information", "---Get Table Information", "---Get Trigger Information", "---Get View Information", "---Get Procedure Information", "---Get Index Information", "---Get View Column Information" })
            {
                Assert.AreEqual(excludeNative, ExcludesNative(Statement(statements, description)), description);
            }
        }

        [TestMethod]
        public void B03_SameNameAcrossSchemasCountsObjectsNotColumnRows()
        {
            var context = Context();
            var objects = Objects();
            var columns = ViewColumns();

            AddObject(objects, "dbo", "orders_v", "101");
            AddObject(objects, "jqtest", "orders_v", "202");

            columns.Rows.Add(DbName, "dbo", "orders_v", "1", "id", "int");
            columns.Rows.Add(DbName, "dbo", "orders_v", "2", "amount", "int");
            columns.Rows.Add(DbName, "jqtest", "orders_v", "1", "other_id", "int");

            new SqlServerViewSchemaOrganizer().Organize
            (
                new SqlServerViewSchemaBuildContext
                {
                    metadataContext = context,
                    columnInfoMap = new SqlServerViewColumnInfoMapBuilder().Build(columns)
                },
                objects
            );

            var rows = context.dtSchema.Rows.Cast<DataRow>().ToArray();

            Assert.AreEqual(3, rows.Length);
            Assert.IsTrue(rows.All(row => Convert.ToString(row["SchemaType"]) == "Views (2)"));

            CollectionAssert.AreEquivalent(new[] { "101", "202" }, rows.Select(row => Convert.ToString(row["ObjectID"])).Distinct().ToArray());
            CollectionAssert.AreEquivalent(new[] { "id, int", "amount, int" }, rows.Where(row => Convert.ToString(row["ObjectID"]) == "101").Select(row => Convert.ToString(row["ColumnInfo"])).ToArray());
            CollectionAssert.AreEqual(new[] { "other_id, int" }, rows.Where(row => Convert.ToString(row["ObjectID"]) == "202").Select(row => Convert.ToString(row["ColumnInfo"])).ToArray());
        }

        private static void AssertObjectWithoutColumn(DataTable result, string category, string name, string objectId)
        {
            Assert.AreEqual(2, result.Rows.Count, "A catalog object must not disappear just because its column map is empty.");
            Assert.IsTrue(result.Rows.Cast<DataRow>().All(row => Convert.ToString(row["SchemaType"]) == category + " (2)"));

            var missing = result.Rows.Cast<DataRow>().Where(row => Convert.ToString(row["ObjectID"]) == objectId).ToArray();

            Assert.AreEqual(1, missing.Length, "Keep exactly one object-only metadata row.");
            Assert.AreEqual(DbName, Convert.ToString(missing[0]["SchemaNode"]));
            Assert.AreEqual("jqtest", Convert.ToString(missing[0]["SchemaDbo"]));
            Assert.AreEqual(name, Convert.ToString(missing[0]["SchemaName"]));

            Assert.IsTrue(string.IsNullOrWhiteSpace(Convert.ToString(missing[0]["ColumnInfo"])), "Never invent a column name or type.");
            Assert.IsTrue(string.IsNullOrWhiteSpace(Convert.ToString(missing[0]["NonOracleMetadataColumnName"])), "Never invent a qualified column identity.");
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void B04_ViewWithoutColumnsRemainsRepresented(bool emptyMapEntry)
        {
            var context = Context();
            var objects = Objects();
            var columns = ViewColumns();

            AddObject(objects, "dbo", "orders_v", "101");
            AddObject(objects, "jqtest", "orders_v", "202");

            columns.Rows.Add(DbName, "dbo", "orders_v", "1", "id", "int");

            var map = new SqlServerViewColumnInfoMapBuilder().Build(columns);

            if (emptyMapEntry)
            {
                map.Add((DbName, "jqtest", "orders_v"), new List<DataRow>());
            }

            new SqlServerViewSchemaOrganizer().Organize(new SqlServerViewSchemaBuildContext
            {
                metadataContext = context,
                columnInfoMap = map
            }, objects);

            AssertObjectWithoutColumn(context.dtSchema, "Views", "jqtest.orders_v", "202");

            Assert.AreEqual("id, int", Convert.ToString(context.dtSchema.Rows.Cast<DataRow>().Single(row => Convert.ToString(row["ObjectID"]) == "101")["ColumnInfo"]));
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void B05_TableWithoutColumnsRemainsRepresented(bool emptyMapEntry)
        {
            var context = Context();
            var objects = Objects();
            var columns = TableColumns();

            AddObject(objects, "dbo", "orders", "101");
            AddObject(objects, "jqtest", "orders", "202");

            columns.Rows.Add(DbName, "dbo", "orders", "id", "int", "0", "1");

            var map = new SqlServerTableColumnInfoMapBuilder().Build(columns);

            if (emptyMapEntry)
            {
                map.Add((DbName, "jqtest", "orders"), new List<DataRow>());
            }

            new SqlServerTableSchemaOrganizer().Organize(new SqlServerTableSchemaBuildContext
            {
                metadataContext = context,
                columnInfoMap = map
            }, objects);

            AssertObjectWithoutColumn(context.dtSchema, "Tables", "jqtest.orders (0)", "202");

            Assert.AreEqual("id, int", Convert.ToString(context.dtSchema.Rows.Cast<DataRow>().Single(row => Convert.ToString(row["ObjectID"]) == "101")["ColumnInfo"]));
        }

        private static object[] Values(DataTable table)
        {
            return table.Rows.Cast<DataRow>().SelectMany(row => row.ItemArray).ToArray();
        }

        [TestMethod]
        public void B07_FilterDoesNotRecalculateCategoryTotalsOrMutateMetadata()
        {
            var context = Context();
            var objects = Objects();
            var columns = ViewColumns();

            AddObject(objects, "dbo", "orders_v", "101");
            AddObject(objects, "jqtest", "orders_v", "202");

            columns.Rows.Add(DbName, "dbo", "orders_v", "1", "id", "int");
            columns.Rows.Add(DbName, "dbo", "orders_v", "2", "amount", "int");
            columns.Rows.Add(DbName, "jqtest", "orders_v", "1", "id", "int");

            new SqlServerViewSchemaOrganizer().Organize
            (
                new SqlServerViewSchemaBuildContext
                {
                    metadataContext = context,
                    columnInfoMap = new SqlServerViewColumnInfoMapBuilder().Build(columns)
                },
                objects
            );

            var source = context.dtSchema;
            var originalValues = Values(source);
            SharedSchemaMetadataSnapshot snapshot;

            Assert.IsTrue(SharedSchemaMetadataSnapshotPolicy.TryCapture(source, DataSourceType.SqlServer, true, 1, out snapshot));
            Assert.AreEqual(3, snapshot.Table.DefaultView.Count);

            var snapshotValues = Values(snapshot.Table);

            Assert.IsTrue(SharedSchemaExplorerFilterPolicy.TryApplyFilter(snapshot, "jqtest.orders_v"));
            Assert.AreEqual(1, snapshot.Table.DefaultView.Count);
            Assert.AreEqual("Views (2)", Convert.ToString(snapshot.Table.DefaultView[0]["SchemaType"]));

            Assert.IsTrue(SharedSchemaExplorerFilterPolicy.TryApplyFilter(snapshot, "no_matching_view*"));
            Assert.AreEqual(0, snapshot.Table.DefaultView.Count);
            Assert.IsTrue(SharedSchemaExplorerFilterPolicy.TryApplyFilter(snapshot, "*"));
            Assert.AreEqual(3, snapshot.Table.DefaultView.Count);

            CollectionAssert.AreEqual(snapshotValues, Values(snapshot.Table));
            CollectionAssert.AreEqual(originalValues, Values(source));

            Assert.IsTrue(source.Columns.Contains("ColumnInfo"));
            Assert.IsFalse(source.Columns.Contains("Schema_Browser"));
            Assert.AreEqual(3, source.DefaultView.Count);
        }

        [TestMethod]
        public void B09_F7RefreshPublishesWithoutDirectBrowserReloadOrEditReset()
        {
            var body = MethodBody(Source("UI", "Forms", "MainForm.SharedSchemaExplorerPreview.cs"), "RefreshSharedSchemaExplorerMetadataCore");

            Assert.IsTrue(body.Contains("TryBindSharedSchemaExplorerMetadata("));
            Assert.IsTrue(body.Contains("ApplyPublishedSharedSchemaMetadata("));
            Assert.IsFalse(Regex.IsMatch(body, @"\b(DisplaySchemaInfo|ConfigureSchemaBrowserLazySelection|ClearTableEditTrackingState|TryHandleSchemaExplorerAction|TryDispatchActiveSchemaExplorerAction|RefreshTableData)\s*\("), "F7 metadata refresh must not directly reload Browser data or discard local edits.");
        }

        [TestMethod]
        public void B12_EditorPublicationDoesNotDirectlyReloadSchema()
        {
            var body = MethodBody(Source("UI", "Forms", "QueryForm.SchemaBrowser.cs"), "ApplyPublishedSharedSchemaMetadata");

            Assert.IsTrue(body.Contains("ReloadQueryEditorSetting("));
            Assert.IsFalse(Regex.IsMatch(body, @"\b(UpdateSchemaInformation|UpdateSchemaData_\w+|RefreshSharedSchemaExplorerMetadataCore)\s*\("));
        }

        [TestMethod]
        public void B13_LegacyGridBindingMustNotRenamePublishedMetadataColumns()
        {
            var body = MethodBody(Source("UI", "Helpers", "GridHelper.cs"), "UpdateSchemaData");

            Assert.IsFalse(Regex.IsMatch(body, @"DatabaseSqlExecutor\s*\.\s*dtSchema\s*\.\s*Columns\s*\[[^\]]+\]\s*\.\s*ColumnName\s*="), "Display aliases belong to an owned grid copy, not the published provider table.");
        }

        [TestMethod]
        public void B14_TargetedBrowserOpeningDoesNotDirectlyReloadFullMetadata()
        {
            var body = MethodBody(Source("UI", "Forms", "SchemaBrowserForm.cs"), "InitializeBrowser");
            var targeted = Regex.Match(body, @"if\s*\(\s*InitialSchemaBrowserSelection\s*!=\s*null\s*\)\s*\{([^{}]*)\}");

            Assert.IsTrue(targeted.Success, "Locate the targeted MDI initialization branch.");
            Assert.IsTrue(targeted.Groups[1].Value.Contains("DisplaySchemaInfo(-1, InitialSchemaBrowserSelection)"));
            Assert.IsFalse(Regex.IsMatch(targeted.Groups[1].Value, @"\b(RefreshSchema|UpdateSchemaInformation|UpdateSchemaData_\w+)\s*\("), "Opening a qualified target must not reload the entire schema.");
        }

        private static string Source(params string[] relative)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", Path.Combine(relative));

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + string.Join("/", relative));
            return string.Empty;
        }

        //Limited source checks of the current balanced method bodies; not a C# parser.
        private static string MethodBody(string source, string name)
        {
            var match = Regex.Match(source, @"\b(?:private|internal|public)\s+(?:static\s+)?void\s+" + Regex.Escape(name) + @"\s*\([^)]*\)\s*(?://[^\r\n]*\s*)?\{");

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
