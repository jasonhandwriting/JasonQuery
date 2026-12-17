using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //LR-S-V02: raw identifier formatting and the four Browser SQL target routes.
    //No WinForms instance, SQL execution, or database connection is required.
    [TestClass]
    [TestCategory("LRSV02")]
    public sealed class SqlServerBrowserTargetGoldenTests
    {
        [TestMethod]
        [DataRow("mydb", "dbo", "orders", "[mydb].[dbo].[orders]")]
        [DataRow("mydb", "sales", "orders", "[mydb].[sales].[orders]")]
        [DataRow("My DB", "Sales Team", "Order Details", "[My DB].[Sales Team].[Order Details]")]
        [DataRow("db]1", "s]1", "t]1", "[db]]1].[s]]1].[t]]1]")]
        [DataRow("db", "dbo", "orders.archive", "[db].[dbo].[orders.archive]")]
        [DataRow("", "dbo", "orders", "")]
        [DataRow("db", " ", "orders", "")]
        [DataRow("db", "dbo", "", "")]
        public void V01_QualifiedNameUsesThreeSeparateRawIdentifiers(string databaseName, string schemaName, string objectName, string expected)
        {
            //Reflection keeps the RED baseline compilable before the helper exists.
            var method = typeof(SchemaBrowserForm).GetMethod
            (
                "BuildSqlServerBrowserQualifiedName",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(string), typeof(string), typeof(string) },
                null
            );

            Assert.IsNotNull(method, "EXPECTED RED: the shared SQL Server Browser name formatter is missing.");
            Assert.AreEqual(typeof(string), method.ReturnType);
            Assert.AreEqual(expected, (string)method.Invoke(null, new object[] { databaseName, schemaName, objectName }));
        }

        [TestMethod]
        public void V02_TableDataUsesQualifiedTargetResolver()
        {
            var source = FormSource("SchemaBrowserForm.TableDataQuery.cs");
            var sqlServer = Between(source, "case DataSourceType.SqlServer:", "case DataSourceType.MySql:");

            AssertUsesResolver(sqlServer);

            Assert.IsFalse(Regex.IsMatch(sqlServer, @"\bBuildSqlServerTableName\s*\(\s*schemaDbo\s*,\s*schemaName\s*\)"));
        }

        [TestMethod]
        public void V03_ViewDataUsesQualifiedTargetResolver()
        {
            var source = FormSource("SchemaBrowserForm.DisplayInfo.SqlServer.cs");
            var view = Between(source, "case SchemaObjectNames.Views:", "case SchemaObjectNames.Functions:");

            //The resolver may qualify the target once before the switch and share it with the ViewData path; the obsolete unqualified FROM must disappear.
            AssertUsesResolver(source);

            Assert.IsFalse(view.Contains("FROM {schemaNameWithoutSchemaDbo}"));
        }

        [TestMethod]
        public void V04_DmlPreviewUsesQualifiedTargetResolver()
        {
            var source = FormSource("SchemaBrowserForm.SqlPreview.SqlServer.cs");

            AssertUsesResolver(source);

            Assert.IsFalse(Regex.IsMatch(source, @"\bDmlPreviewSqlBuilder\s*\.\s*BuildTableName\s*\(\s*DataSourceType\.SqlServer"));
        }

        [TestMethod]
        public void V05_BinaryUpdateUsesQualifiedTargetResolver()
        {
            var source = FormSource("SchemaBrowserForm.TableEdit.Binary.cs");
            var method = Between(source, "private string BuildBinaryUpdateTableName()", "private string QuoteBinaryUpdateIdentifier(");
            var sqlServer = Between(method, "case DataSourceType.SqlServer:", "case DataSourceType.MySql:");

            AssertUsesResolver(sqlServer);

            Assert.IsFalse(sqlServer.Contains("QuoteSqlServerBinaryIdentifier(_selectedTableName)"));
        }

        [TestMethod]
        public void V06_FilterRefreshRetainsSharedTableDataQueryPath()
        {
            var source = FormSource("SchemaBrowserForm.cs");
            var refresh = Between(source, "private void RefreshData(string sqlCondition)", "private void CellEditor(");

            Assert.IsTrue(Regex.IsMatch(refresh, @"\bBuildTableDataPreviewSql\s*\("));
        }

        private static void AssertUsesResolver(string source)
        {
            Assert.IsTrue
            (
                Regex.IsMatch(source, @"\bTryResolveSqlServerBrowserQualifiedName\s*\("),
                "EXPECTED RED: route must use the shared SQL Server Browser target resolver."
            );
        }

        private static string Between(string source, string startAnchor, string endAnchor)
        {
            var start = source.IndexOf(startAnchor, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start anchor: " + startAnchor);

            var end = source.IndexOf(endAnchor, start + startAnchor.Length, StringComparison.Ordinal);

            Assert.IsTrue(end > start, "Missing end anchor: " + endAnchor);
            return source.Substring(start, end - start);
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
    }
}
