using JasonQuery.Core.Database.SqlBuilder.Oracle.Metadata.QueryEditor;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JasonQuery.Tests.Core.Database.SqlBuilder.Oracle
{
    [TestClass]
    public sealed class OracleQueryEditorSqlBuilderOwnerTests
    {
        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G01_TableAndView_UsesExactOwnerWithoutCaseFold()
        {
            var sql = OracleQueryEditorSqlBuilder.BuildTableAndViewNameSql("MiXeD");

            Assert.Contains("WHERE NLSSORT(Owner, 'NLS_SORT=BINARY') = NLSSORT('MiXeD', 'NLS_SORT=BINARY')", sql);
            Assert.DoesNotContain("UPPER(Owner)", sql);
        }

        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G02_TableAndView_PreservesOwnerProjectionCase()
        {
            var sql = OracleQueryEditorSqlBuilder.BuildTableAndViewNameSql("MiXeD");

            Assert.Contains("Owner AS Schema", sql);
            Assert.DoesNotContain("UPPER(Owner) AS Schema", sql);
        }

        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G03_TableInfo_UsesExactOwner()
        {
            var sql = OracleQueryEditorSqlBuilder.BuildTableInfo("MIXED");

            Assert.Contains("AND NLSSORT(Owner, 'NLS_SORT=BINARY') = NLSSORT('MIXED', 'NLS_SORT=BINARY')", sql);
            Assert.DoesNotContain("UPPER(Owner)", sql);
        }

        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G04_ViewInfo_UsesExactOwner()
        {
            var sql = OracleQueryEditorSqlBuilder.BuildViewInfo("MiXeD");

            Assert.Contains("AND NLSSORT(Owner, 'NLS_SORT=BINARY') = NLSSORT('MiXeD', 'NLS_SORT=BINARY')", sql);
            Assert.DoesNotContain("UPPER(Owner)", sql);
        }

        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G05_QuotedOwnerContent_EscapesApostropheAsSqlLiteral()
        {
            var sql = OracleQueryEditorSqlBuilder.BuildTableAndViewNameSql("Mi'XeD");

            Assert.Contains("WHERE NLSSORT(Owner, 'NLS_SORT=BINARY') = NLSSORT('Mi''XeD', 'NLS_SORT=BINARY')", sql);
            Assert.DoesNotContain("NLSSORT('Mi'XeD', 'NLS_SORT=BINARY')", sql);
        }

        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G06_EmptyOwner_FailsClosed()
        {
            Assert.AreEqual(string.Empty, OracleQueryEditorSqlBuilder.BuildTableAndViewNameSql(string.Empty));
            Assert.AreEqual(string.Empty, OracleQueryEditorSqlBuilder.BuildTableInfo(null));
            Assert.AreEqual(string.Empty, OracleQueryEditorSqlBuilder.BuildViewInfo(" "));
        }

        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G07_ExistingTableViewUnionShape_RemainsIntact()
        {
            var sql = OracleQueryEditorSqlBuilder.BuildTableAndViewNameSql("SYS");

            Assert.Contains("FROM All_Tables", sql);
            Assert.Contains("FROM All_Views", sql);
            Assert.Contains("UNION ALL", sql);
        }

        [TestMethod]
        [TestCategory("D1B3F02A")]
        public void F02A_G08_ExistingOrderBy_RemainsIntact()
        {
            var sql = OracleQueryEditorSqlBuilder.BuildTableAndViewNameSql("SYS");

            Assert.Contains("ORDER BY SchemaType, SchemaName", sql);
        }

        [TestMethod]
        [TestCategory("V17F1B1a")]
        public void V17F1B1a04_ColumnCatalogUsesExactOwnerAndObject()
        {
            var sql = BuildQualifiedCatalogSql("BuildQualifiedColumnInfo", "Mi'XeD", "Or'ders");

            Assert.IsTrue(sql.Contains("FROM All_Tab_Columns"));
            Assert.IsTrue(sql.Contains("NLSSORT(Owner, 'NLS_SORT=BINARY') = NLSSORT('Mi''XeD', 'NLS_SORT=BINARY')"));
            Assert.IsTrue(sql.Contains("NLSSORT(Table_Name, 'NLS_SORT=BINARY') = NLSSORT('Or''ders', 'NLS_SORT=BINARY')"));
            Assert.IsTrue(sql.Contains("ORDER BY Column_ID"));
            Assert.IsTrue(sql.Contains("AS DataTypeName"));
            Assert.IsFalse(sql.Contains("User_Tab_Columns"));
            Assert.IsFalse(sql.Contains("UPPER("));
        }

        [TestMethod]
        [TestCategory("V17F1B1a")]
        public void V17F1B1a05_PrimaryKeyCatalogUsesExactOwnerAndObject()
        {
            var sql = BuildQualifiedCatalogSql("BuildQualifiedPrimaryKeyInfo", "Mi'XeD", "Or'ders");

            Assert.IsTrue(sql.Contains("All_Constraints"));
            Assert.IsTrue(sql.Contains("All_Cons_Columns"));
            Assert.IsTrue(sql.Contains("NLSSORT(cols.Owner, 'NLS_SORT=BINARY') = NLSSORT('Mi''XeD', 'NLS_SORT=BINARY')"));
            Assert.IsTrue(sql.Contains("NLSSORT(cols.Table_Name, 'NLS_SORT=BINARY') = NLSSORT('Or''ders', 'NLS_SORT=BINARY')"));
            Assert.IsTrue(sql.Contains("NLSSORT(cons.Owner, 'NLS_SORT=BINARY') = NLSSORT(cols.Owner, 'NLS_SORT=BINARY')"));
            Assert.IsTrue(sql.Contains("NLSSORT(cons.Constraint_Name, 'NLS_SORT=BINARY') = NLSSORT(cols.Constraint_Name, 'NLS_SORT=BINARY')"));
            Assert.IsTrue(sql.Contains("NLSSORT(cons.Table_Name, 'NLS_SORT=BINARY') = NLSSORT(cols.Table_Name, 'NLS_SORT=BINARY')"));
            Assert.IsTrue(sql.Contains("cons.Constraint_Type = 'P'"));
            Assert.IsTrue(sql.Contains("ORDER BY cols.Position"));
            Assert.IsFalse(sql.Contains("UPPER("));
        }

        [TestMethod]
        [TestCategory("V17F1B1a")]
        public void V17F1B1a06_QualifiedCatalogRejectsInvalidIdentity()
        {
            foreach (var method in new[] { "BuildQualifiedColumnInfo", "BuildQualifiedPrimaryKeyInfo" })
            {
                Assert.AreEqual(string.Empty, BuildQualifiedCatalogSql(method, null, "T"));
                Assert.AreEqual(string.Empty, BuildQualifiedCatalogSql(method, "HR", ""));
                Assert.AreEqual(string.Empty, BuildQualifiedCatalogSql(method, " ", "T"));
                Assert.AreEqual(string.Empty, BuildQualifiedCatalogSql(method, "HR", "A\r\nB"));
                Assert.AreEqual(string.Empty, BuildQualifiedCatalogSql(method, "H\0R", "T"));
            }
        }

        private static string BuildQualifiedCatalogSql(string methodName, string owner, string rawName)
        {
            var type = typeof(OracleQueryEditorSqlBuilder).Assembly.GetType("JasonQuery.Core.Database.SqlBuilder.Oracle.Metadata.Table.OracleTableColumnInfoSqlBuilder", true);
            var method = type.GetMethod(methodName, new[] { typeof(string), typeof(string) });

            Assert.IsNotNull(method, "V17-F1-B1a: the owner-qualified Oracle catalog builder is missing: " + methodName);

            return (string)method.Invoke(null, new object[] { owner, rawName });
        }

    }
}
