using JasonQuery.Database.Providers.Readers;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //LR-S-V02/V05: separate read recovery from verified write dispatch.
    //Source and reflection contracts only: no WinForms instance, connection or SQL execution.
    [TestClass]
    [TestCategory("LRSV02LastMile")]
    public sealed class SqlServerBrowserLastMileGoldenTests
    {
        [TestMethod]
        public void L01_DataLoadPreparesConnectionBeforeTargetResolution()
        {
            var source = FormSource("SchemaBrowserForm.DisplayInfo.SqlServer.cs");
            var table = Between(source, "case SchemaObjectNames.Tables:", "case SchemaObjectNames.Views:");
            var view = Between(source, "case SchemaObjectNames.Views:", "case SchemaObjectNames.Functions:");

            //A common preparation before the switch or separate preparation inside each read route is acceptable.
            var beforeSwitch = source.Substring(0, source.IndexOf("switch (schemaType)", StringComparison.Ordinal));
            const string prepare = "TryPrepareSqlServerBrowserReadConnection";

            if (HasCall(beforeSwitch, prepare))
            {
                return;
            }

            AssertCallBefore(table, prepare, "BuildTableDataPreviewSql");
            AssertCallBefore(view, prepare, "TryResolveSqlServerBrowserQualifiedName");
        }

        [TestMethod]
        public void L02_SharedResolverHasNoExplicitConnectionRecovery()
        {
            var source = FormSource("SchemaBrowserForm.TableDataQuery.cs");
            var body = Between(source, "private bool TryResolveSqlServerBrowserQualifiedName(", "private bool TryResolveSqlServerBrowserEditTarget(");

            AssertNoCalls(body, "EnsureConnectionOpen", "TryEnsureConnectionOpen", "TryEnsureTransactionOpen", "ConnectTo", "TryPrepareSqlServerBrowserReadConnection");

            Assert.IsTrue(body.Contains("CurrentOpenConnectionId"));
        }

        [TestMethod]
        public void L03_ApplyUsesVerifiedBrowserDmlEntry()
        {
            var source = FormSource("SchemaBrowserForm.TableEdit.cs");
            var body = Between(source, "private void ApplyEdit()", "private bool ShouldCreateApplyEditSavePoint(");

            Assert.IsTrue(HasCall(body, "ExecuteBrowserDmlOnVerifiedConnection"));
            Assert.IsFalse(Regex.IsMatch(body, @"\bSqlServerReader\s*\.\s*ExecuteSingleNonQuery\s*\("));
        }

        [TestMethod]
        public void L04_BinaryUsesVerifiedBrowserFileEntry()
        {
            var source = FormSource("SchemaBrowserForm.TableEdit.Binary.cs");

            Assert.IsTrue(HasCall(source, "UploadBrowserFileOnVerifiedConnection"));
            Assert.IsFalse(Regex.IsMatch(source, @"\bSqlServerReader\s*\.\s*UploadFileToBlobField\s*\("));
        }

        [TestMethod]
        public void L05_ApplySavepointAndRecoveryUseVerifiedBrowserEntries()
        {
            var source = FormSource("SchemaBrowserForm.TableEdit.cs");
            var body = Between(source, "private void ApplyEdit()", "private bool ShouldCreateApplyEditSavePoint(");

            Assert.IsTrue(HasCall(body, "SaveBrowserPointOnVerifiedConnection"));
            Assert.IsTrue(HasCall(body, "RollbackBrowserPointOnVerifiedConnection"));
            Assert.IsFalse(Regex.IsMatch(body, @"\bSqlServerReader\s*\.\s*(SavePoint|RollbackPoint)\s*\("));
        }

        [TestMethod]
        [DataRow("ExecuteBrowserDmlOnVerifiedConnection")]
        [DataRow("UploadBrowserFileOnVerifiedConnection")]
        [DataRow("SaveBrowserPointOnVerifiedConnection")]
        [DataRow("RollbackBrowserPointOnVerifiedConnection")]
        [DataRow("QueryBrowserTargetOnVerifiedConnection")]
        public void L06_ReaderExposesOperationSpecificVerifiedEntry(string name)
        {
            var errorType = typeof(string).MakeByRefType();
            var parameterTypes = name == "ExecuteBrowserDmlOnVerifiedConnection" || name == "QueryBrowserTargetOnVerifiedConnection"
                ? new[] { typeof(string), typeof(Guid), errorType }
                : name == "UploadBrowserFileOnVerifiedConnection" ? new[] { typeof(string), typeof(string), typeof(string), typeof(Guid), errorType } : new[] { typeof(string), typeof(Guid) };

            var method = typeof(SqlServerReader).GetMethod
            (
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                parameterTypes,
                null
            );

            Assert.IsNotNull(method, "EXPECTED RED: missing verified Browser Reader entry: " + name);
            Assert.IsTrue(method.IsAssembly || method.IsPublic || method.IsFamilyOrAssembly);

            var returnType = name == "QueryBrowserTargetOnVerifiedConnection" ? typeof(DataTable) : name == "SaveBrowserPointOnVerifiedConnection" || name == "RollbackBrowserPointOnVerifiedConnection" ? typeof(string) : typeof(int);

            Assert.AreEqual(returnType, method.ReturnType);
        }

        [TestMethod]
        [DataRow("QueryForm.cs")]
        [DataRow("SchemaBrowserForm.cs")]
        public void L07_TransactionCompletionRecipientMustNotDisconnectSqlServerAgain(string filename)
        {
            var source = FormSource(filename);
            var body = Between(source, "StartsWith(\"ExecuteCommitRollback`\"", "StartsWith(\"UpdateCommitRollbackButton`\"");

            //The transaction initiator owns disconnect. Other providers may keep their existing route for now.
            //This source guard does not prove event ordering or dirty-state protection at runtime.
            var unconditional = HasCall(body, "DisconnectDatabase");
            var nonSqlServerOnly = Regex.IsMatch(body, @"if\s*\(\s*_currentSourceType\s*!=\s*DataSourceType\.SqlServer\s*\)\s*\{\s*DisconnectDatabase\s*\(\s*\)\s*;");

            Assert.IsTrue(!unconditional || nonSqlServerOnly, "A SQL Server completion recipient must not close a newly loaded connection.");
        }

        [TestMethod]
        public void L08_VerifiedReaderEntriesMustNotCallLegacyReconnectRoutes()
        {
            var source = Source("JasonQuery", "Database", "Providers", "Readers", "SqlServerReader.cs");

            foreach (var name in new[] { "ExecuteBrowserDmlOnVerifiedConnection", "UploadBrowserFileOnVerifiedConnection", "SaveBrowserPointOnVerifiedConnection", "RollbackBrowserPointOnVerifiedConnection", "QueryBrowserTargetOnVerifiedConnection" })
            {
                var body = MethodBody(source, name);

                AssertNoCalls(body, "EnsureConnectionOpen", "TryEnsureConnectionOpen", "TryEnsureTransactionOpen", "ConnectTo", "ExecuteSingleNonQuery", "UploadFileToBlobField", "SavePoint", "RollbackPoint", "Commit", "Disconnect", "ExecuteQueryToDataTable");

                Assert.IsFalse(Regex.IsMatch(body, @"\bRollback\s*\(\s*\)"), "Full rollback is not a savepoint operation.");
            }
        }

        [TestMethod]
        public void L09_TargetCatalogQueryUsesVerifiedReaderEntry()
        {
            var source = FormSource("SchemaBrowserForm.TableDataQuery.cs");
            var body = Between(source, "private bool TryResolveSqlServerBrowserQualifiedName(", "private bool TryResolveSqlServerBrowserEditTarget(");

            Assert.IsTrue(HasCall(body, "QueryBrowserTargetOnVerifiedConnection"));

            AssertNoCalls(body, "ExecuteQueryToDataTable");
        }

        //Exercise real Reader entry points without opening a database connection.
        [TestMethod]
        [DataRow("Dml")]
        [DataRow("Binary")]
        [DataRow("SavePoint")]
        [DataRow("RollbackPoint")]
        [DataRow("TargetQuery")]
        public void L10_VerifiedReaderRejectsMissingAndStaleReceiptsWithoutOpeningConnection(string operation)
        {
            foreach (var expectedConnectionId in new[] { Guid.Empty, Guid.NewGuid() })
            {
                var reader = new SqlServerReader();
                var completions = 0;

                reader.QueryCompleted += () => completions++;

                string errorMessage;

                switch (operation)
                {
                    case "Dml":
                        {
                            Assert.AreEqual(0, reader.ExecuteBrowserDmlOnVerifiedConnection("UPDATE [db].[dbo].[t] SET [v] = 1 WHERE [id] = 1", expectedConnectionId, out errorMessage));
                            break;
                        }
                    case "Binary":
                        {
                            var missingFile = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bin");

                            Assert.AreEqual(0, reader.UploadBrowserFileOnVerifiedConnection("UPDATE [db].[dbo].[t] SET [v] = CONVERT(VARBINARY(MAX), '0x{HEX}', 1) WHERE [id] = 1", "vJQ", missingFile, expectedConnectionId, out errorMessage));
                            break;
                        }
                    case "SavePoint":
                        {
                            errorMessage = reader.SaveBrowserPointOnVerifiedConnection("jq_lr_test", expectedConnectionId);
                            break;
                        }
                    case "RollbackPoint":
                        {
                            errorMessage = reader.RollbackBrowserPointOnVerifiedConnection("jq_lr_test", expectedConnectionId);
                            break;
                        }
                    case "TargetQuery":
                        {
                            Assert.IsNull(reader.QueryBrowserTargetOnVerifiedConnection("SELECT 1", expectedConnectionId, out errorMessage));
                            break;
                        }
                    default:
                        {
                            Assert.Fail("Unknown test operation: " + operation);
                            return;
                        }
                }

                Assert.AreEqual("LRSV02_CONNECTION_CHANGED", errorMessage);
                Assert.AreEqual(ConnectionState.Closed, reader.GetState());
                Assert.AreEqual(Guid.Empty, reader.CurrentOpenConnectionId);
                Assert.AreEqual(0, completions);

                //A failed reconnect could also leave the provider reporting Closed.
                //Check the actual backing fields were never initialized.
                foreach (var fieldName in new[] { "_conn", "_transaction", "_command" })
                {
                    var field = typeof(SqlServerReader).GetField(fieldName, BindingFlags.Instance | BindingFlags.NonPublic);

                    Assert.IsNotNull(field);
                    Assert.IsNull(field.GetValue(reader), fieldName + " must remain uninitialized.");
                }
            }
        }

        private static bool HasCall(string source, string name)
        {
            return Regex.IsMatch(source, @"\b" + Regex.Escape(name) + @"\s*\(");
        }

        private static void AssertNoCalls(string source, params string[] names)
        {
            foreach (var name in names)
            {
                Assert.IsFalse(HasCall(source, name), "Forbidden call in this route: " + name);
            }
        }

        private static void AssertCallBefore(string source, string first, string second)
        {
            var a = Regex.Match(source, @"\b" + Regex.Escape(first) + @"\s*\(");
            var b = Regex.Match(source, @"\b" + Regex.Escape(second) + @"\s*\(");

            Assert.IsTrue(a.Success && b.Success && a.Index < b.Index, first + " must precede " + second);
        }

        private static string MethodBody(string source, string name)
        {
            var match = Regex.Match(source, @"\b(?:public|internal|private)\s+(?:int|string|DataTable)\s+" + Regex.Escape(name) + @"\s*\(");

            Assert.IsTrue(match.Success, "EXPECTED RED: missing Reader entry: " + name);

            var open = source.IndexOf('{', match.Index + match.Length);

            Assert.IsTrue(open >= 0);

            var depth = 0;

            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{')
                {
                    depth++;
                }
                else if (source[i] == '}')
                {
                    depth--;

                    if (depth == 0)
                    {
                        return source.Substring(open, i - open + 1);
                    }
                }
            }

            Assert.Fail("Missing closing brace: " + name);
            return string.Empty;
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
            return Source("JasonQuery", "UI", "Forms", filename);
        }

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
    }
}
