using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //Pure catalog SQL contracts and limited source wiring checks.
    //No form, database connection, or transaction is created by these tests.
    [TestClass]
    [TestCategory("SqlServerBrowserReadTarget")]
    public sealed class SqlServerBrowserReadTargetGoldenTests
    {
        [TestMethod]
        [DataRow("Views", "-157756449", "sys.all_objects", "V")]
        [DataRow("Views", "-385", "sys.all_objects", "V")]
        [DataRow("Views", "-387", "sys.all_objects", "V")]
        [DataRow("Views", "1234", "sys.all_objects", "V")]
        [DataRow("Tables", "1234", "sys.objects", "U")]
        public void CatalogSqlUsesObjectTypeSpecificScope(string schemaType, string objectId, string catalog, string objectType)
        {
            var sql = BuildCatalogSql(schemaType, objectId);

            Assert.IsFalse(string.IsNullOrWhiteSpace(sql));
            Assert.IsTrue(Regex.IsMatch(sql, @"\bFROM\s+" + Regex.Escape(catalog) + @"\s+o\b", RegexOptions.IgnoreCase), sql);
            Assert.IsTrue(Regex.IsMatch(sql, @"\bo\.object_id\s*=\s*" + Regex.Escape(objectId) + @"\s+AND\s+o\.type\s*=\s*'" + objectType + "'", RegexOptions.IgnoreCase), sql);
            Assert.IsTrue(Regex.IsMatch(sql, @"\bDB_NAME\(\)\s+AS\s+DatabaseName\b", RegexOptions.IgnoreCase), sql);
            Assert.IsTrue(Regex.IsMatch(sql, @"\bs\.name\s+AS\s+SchemaName\b", RegexOptions.IgnoreCase), sql);
            Assert.IsTrue(Regex.IsMatch(sql, @"\bo\.name\s+AS\s+ObjectName\b", RegexOptions.IgnoreCase), sql);
            Assert.IsTrue(Regex.IsMatch(sql, @"\bJOIN\s+sys\.schemas\s+s\b", RegexOptions.IgnoreCase), sql);
        }

        [TestMethod]
        public void InvalidObjectIdsAndUnsupportedTypesCannotBuildCatalogSql()
        {
            foreach (var objectId in new[] { null, string.Empty, " ", "0", "2147483648", "-2147483649", "abc", "1; SELECT 1", "1.5", " 1234", "1234 " })
            {
                Assert.AreEqual(string.Empty, BuildCatalogSql("Tables", objectId), "Table ObjectID: " + objectId);
                Assert.AreEqual(string.Empty, BuildCatalogSql("Views", objectId), "View ObjectID: " + objectId);
            }

            Assert.AreEqual(string.Empty, BuildCatalogSql("Tables", "-385"));
            Assert.AreEqual(string.Empty, BuildCatalogSql("Tables", "+1234"));
            Assert.AreEqual(string.Empty, BuildCatalogSql("Functions", "1234"));
            Assert.AreEqual(string.Empty, BuildCatalogSql(null, "1234"));
        }

        [TestMethod]
        public void QualifiedResolverUsesCatalogSqlBeforeVerifiedReader()
        {
            var source = FormSource("SchemaBrowserForm.TableDataQuery.cs");
            var resolver = Between(source, "private bool TryResolveSqlServerBrowserQualifiedName(", "private static bool IsSqlServerBrowserExecutionOutcomeUnknown(");
            var build = Regex.Match(resolver, @"\bvar\s+sql\s*=\s*BuildSqlServerBrowserTargetCatalogSql\s*\(\s*selection\.SchemaType\s*,\s*selection\.ObjectId\s*\)");
            var reject = Regex.Match(resolver, @"\bif\s*\(\s*string\.IsNullOrEmpty\s*\(\s*sql\s*\)\s*\)\s*\{\s*return\s+FailSqlServerBrowserTargetVerification\s*\(");
            var execute = Regex.Match(resolver, @"\bQueryBrowserTargetOnVerifiedConnection\s*\(\s*sql\s*,\s*expectedConnectionId\s*,");

            Assert.IsTrue
            (
                build.Success && reject.Success && execute.Success && build.Index < reject.Index && reject.Index < execute.Index,
                "Use the type-specific catalog SQL and reject invalid targets before the verified reader call."
            );

            Assert.IsFalse(Regex.IsMatch(resolver, @"\bint\.TryParse\s*\(\s*selection\.ObjectId"), "Do not retain a second ObjectID parser in the resolver.");
            Assert.IsFalse(Regex.IsMatch(resolver, @"\bobjectId\s*<=\s*0"), "Do not retain the unconditional positive ObjectID gate.");
            Assert.IsTrue(resolver.Contains("IsSqlServerBrowserConnectionCurrent(expectedConnectionId)"));
            Assert.IsTrue(resolver.Contains("data.Rows.Count != 1"));
            Assert.IsTrue(resolver.Contains("Target.IdentityMismatch"));
            Assert.IsTrue(resolver.Contains("BuildSqlServerBrowserQualifiedName(databaseName, schemaName, objectName)"));
        }

        [TestMethod]
        public void ViewReadDoesNotGrantTableEditReceipt()
        {
            var source = FormSource("SchemaBrowserForm.TableDataQuery.cs");
            var start = source.IndexOf("private bool IsSqlServerBrowserLoadedEditTarget(", StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing Table edit receipt gate.");

            var edit = source.Substring(start);

            Assert.IsTrue(Regex.IsMatch(edit, @"string\.Equals\s*\(\s*selection\.SchemaType\s*,\s*SchemaObjectNames\.Tables\s*,\s*StringComparison\.Ordinal\s*\)"));
            Assert.IsTrue(edit.Contains("connectionId == _sqlServerLoadedTargetConnectionId"));
            Assert.IsTrue(edit.Contains("selection.ObjectId, _sqlServerLoadedTargetObjectId"));
            Assert.IsTrue(edit.Contains("qualifiedName, _sqlServerLoadedTargetName"));

            var view = Between(FormSource("SchemaBrowserForm.DisplayInfo.SqlServer.cs"), "case SchemaObjectNames.Views:", "case SchemaObjectNames.Functions:");

            Assert.IsTrue(view.Contains("TryResolveSqlServerBrowserQualifiedName("));
            Assert.IsFalse(Regex.IsMatch(view, @"\b_sqlServerLoadedTarget(?:ConnectionId|Name|ObjectId)\s*=(?!=)"));
            Assert.IsFalse(Regex.IsMatch(view, @"\b(?:ExecuteBrowserDmlOnVerifiedConnection|UploadBrowserFileOnVerifiedConnection)\s*\("));
        }

        private static string BuildCatalogSql(string schemaType, string objectId)
        {
            var method = typeof(SchemaBrowserForm).GetMethod("BuildSqlServerBrowserTargetCatalogSql", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(string) }, null);

            Assert.IsNotNull(method, "Expected pure BuildSqlServerBrowserTargetCatalogSql(string, string).");
            Assert.AreEqual(typeof(string), method.ReturnType);

            return (string)method.Invoke(null, new object[] { schemaType, objectId });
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
