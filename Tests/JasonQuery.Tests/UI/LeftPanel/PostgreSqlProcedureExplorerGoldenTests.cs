using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.CreateScript.PostgreSql;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //PG-PROC-B: exercise real F7 selection and preview policies without C1 UI or a database.
    [TestClass]
    [TestCategory("PGPROC")]
    public sealed class PostgreSqlProcedureExplorerGoldenTests
    {
        private const string RawNameColumn = "PostgreSqlMetadataProcedureName";
        private const string ArgumentsColumn = "PostgreSqlMetadataProcedureIdentityArguments";
        private const string Definition = "CREATE OR REPLACE PROCEDURE \"O'Brien\".\"Run(Work)\"\"A\"(IN x text)\nLANGUAGE sql\nAS $body$\nSELECT 'a  b\n\n  c';  \n$body$;\n";

        private static string ProcedureType(int count) => "Procedures" + MyGlobal.Separator + "(" + count + ")";

        [TestMethod]
        [DataRow("finance", "work(IN x integer)", true)]
        [DataRow("Sales", "Work(IN x text)", true)]
        [DataRow("sales", "work()", false)]
        public void PGPROC03_ProcedureSelectionResolvesExactSchemaAndOverload(string scope, string caption, bool grouped)
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, scope, caption, grouped);

                Assert.AreEqual(SchemaExplorerSelectionKind.SchemaObject, selected.Kind);
                Assert.AreEqual("Procedures", selected.SchemaType);
                Assert.AreEqual(scope, selected.SchemaNode);
                Assert.AreEqual(caption, selected.SchemaName);
                Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
            }
        }

        [TestMethod]
        [DataRow("missing", "work(IN x integer)")]
        [DataRow("finance", "work(IN x text)")]
        [DataRow("Sales", "work(IN x text)")]
        [DataRow("sales", "work")]
        public void PGPROC03_MissingSchemaCaseOrSignatureCannotAuthorizePreview(string scope, string caption)
        {
            using (var metadata = BuildMetadata())
            {
                AssertNoAuthority(Select(metadata, scope, caption, true));
            }
        }

        [TestMethod]
        [DataRow(false)]
        [DataRow(true)]
        public void PGPROC04_MissingOrAmbiguousRawCatalogIdentityFailsClosed(bool duplicate)
        {
            using (var metadata = BuildMetadata())
            {
                if (duplicate)
                {
                    metadata.ImportRow(metadata.Rows[0]);
                }
                else
                {
                    //Empty signature is valid; DBNull means no identity is known.
                    metadata.Rows[0][ArgumentsColumn] = DBNull.Value;
                }

                AssertNoAuthority(Select(metadata, "sales", "work(IN x integer)", true));
            }
        }

        [TestMethod]
        public void PGPROC04_SeparatorInRoutineIdentityNeverSelectsADifferentProcedure()
        {
            using (var metadata = BuildMetadata())
            {
                var name = "work()" + MyGlobal.Separator + "suffix";
                var caption = name + "()";

                AddProcedure(metadata, "sales", name, "", 3);

                var selected = Select(metadata, "sales", caption, true);

                //As for Index identifiers: preserve the complete identity or reject it.
                Assert.IsTrue(!selected.CanDisplayObject || (string.Equals(selected.SchemaNode, "sales", StringComparison.Ordinal) && string.Equals(selected.SchemaName, caption, StringComparison.Ordinal)));
            }
        }

        [TestMethod]
        [DataRow("sales", "work()", "\"sales\".\"work\"")]
        [DataRow("O'Brien", "Run(Work)\"A(IN x text)", "\"O'Brien\".\"Run(Work)\"\"A\"")]
        public void PGPROC05_CopyAndPasteUseQualifiedRawNameWithoutSignatureOrCall(string scope, string caption, string expected)
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, scope, caption, true);

                Assert.IsTrue(selected.CanDisplayObject);
                Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selected, out var copy));
                Assert.AreEqual(expected, copy);
                Assert.IsTrue(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.PasteName, out var paste));
                Assert.AreEqual(expected, paste);
            }
        }

        [TestMethod]
        public void PGPROC05_ProcedureMenuRemainsReadOnlyWithoutInvocationOrTableCommands()
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, "sales", "work(IN x integer)", true);
                var commands = SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.QueryForm, selected);

                CollectionAssert.AreEquivalent
                (
                    new[] { SharedSchemaExplorerMenuCommand.ShowDdl, SharedSchemaExplorerMenuCommand.CopyToClipboard, SharedSchemaExplorerMenuCommand.PasteName },
                    commands.ToArray()
                );

                Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
            }
        }

        [TestMethod]
        public void PGPROC06_DefinitionLookupPreservesRawNameSignatureAndCatalogSql()
        {
            var calls = 0;
            var script = PostgreSqlCreateScriptDispatcher.Build
            (
                "O'Brien", "Procedures", "Run(Work)\"A(IN x text)", "demo", ">=11",
                sql =>
                {
                    calls++;

                    Assert.IsTrue(Regex.IsMatch(sql, @"(?i:\bprokind\s*)=\s*'p'"));
                    Assert.IsTrue(sql.Contains("'O''Brien'"), "Escape the schema as a catalog literal.");
                    Assert.IsTrue(sql.Contains("'Run(Work)\"A(IN x text)'") || (sql.Contains("'Run(Work)\"A'") && sql.Contains("'IN x text'")), "Match the full catalog caption or separate exact raw name and signature, never a parsed prefix."); Assert.IsTrue(sql.IndexOf("pg_get_functiondef", StringComparison.OrdinalIgnoreCase) >= 0);

                    return DefinitionRows("O'Brien", "Run(Work)\"A", "IN x text");
                }
            );

            Assert.AreEqual(1, calls, "No fallback query to a different Procedure.");
            Assert.IsTrue(script.Contains("-- DROP PROCEDURE \"O'Brien\".\"Run(Work)\"\"A\"(IN x text);"));
            Assert.IsTrue(script.EndsWith(Definition, StringComparison.Ordinal), "Do not reformat or execute the catalog definition.");
        }

        [TestMethod]
        [DataRow("wrong schema")]
        [DataRow("wrong name")]
        [DataRow("wrong signature")]
        [DataRow("duplicate")]
        [DataRow("empty")]
        [DataRow("unknown signature")]
        public void PGPROC06_DefinitionLookupRejectsMissingOrNonExactCatalogResult(string problem)
        {
            using (var rows = DefinitionRows("finance", "work", "IN x text"))
            {
                rows.Rows[0]["RoutineDefinition"] = "CREATE OR REPLACE PROCEDURE finance.work(IN x text) LANGUAGE sql AS $$ SELECT x $$;";

                switch (problem)
                {
                    case "wrong schema":
                        {
                            rows.Rows[0]["DbName"] = "other";
                            break;
                        }
                    case "wrong name":
                        {
                            rows.Rows[0]["ProcedureName"] = "Work";
                            break;
                        }
                    case "wrong signature":
                        {
                            rows.Rows[0]["IdentityArguments"] = "IN x integer";
                            break;
                        }
                    case "duplicate":
                        {
                            rows.ImportRow(rows.Rows[0]);
                            break;
                        }
                    case "empty":
                        {
                            rows.Clear();
                            break;
                        }
                    case "unknown signature":
                        {
                            rows.Rows[0]["IdentityArguments"] = DBNull.Value;
                            break;
                        }
                }

                var calls = 0;
                var script = PostgreSqlCreateScriptDispatcher.Build
                (
                    "finance", "Procedures", "work(IN x text)", "demo", ">=11",
                    sql =>
                    {
                        calls++;
                        return rows;
                    }
                );

                Assert.AreEqual(1, calls);
                Assert.AreEqual(string.Empty, script);
            }
        }

        [TestMethod]
        public void PGPROC06_ZeroArgumentProcedureIsDistinctFromAnUnqualifiedName()
        {
            using (var rows = DefinitionRows("sales", "work", ""))
            {
                const string definition = "CREATE OR REPLACE PROCEDURE sales.work() LANGUAGE sql AS $$ SELECT 1 $$;";

                rows.Rows[0]["RoutineDefinition"] = definition;

                var script = PostgreSqlCreateScriptDispatcher.Build("sales", "Procedures", "work()", "demo", ">=11", sql => rows);

                Assert.IsTrue(script.Contains("-- DROP PROCEDURE \"sales\".\"work\"();"));
                Assert.IsTrue(script.EndsWith(definition, StringComparison.Ordinal));
                Assert.AreEqual(string.Empty, PostgreSqlCreateScriptDispatcher.Build("sales", "Procedures", "work", "demo", ">=11", sql => rows));
            }
        }

        [TestMethod]
        public void PGPROC06_ProcedureDefinitionIsNotQueriedOnOlderServers()
        {
            PostgreSqlCreateScriptDispatcher.Build("sales", "Procedures", "work()", "demo", "<11", sql =>
            {
                Assert.Fail("PostgreSQL 10 and older do not have native Procedures.");
                return new DataTable();
            });
        }

        [TestMethod]
        public void PGPROC07_ProcedureScriptUsesExistingProtectedMetadataRead()
        {
            var executor = ProductionSource("Core", "Database", "Execution", "DatabaseSqlExecutor.cs");
            var script = Between(executor, "public static string GetCreateScript_PostgreSql(", "public static string GetCreateScript_SqlServer(");
            var recoveryGuard = script.IndexOf("TransactionRecoveryState.Current.IsRequired", StringComparison.Ordinal);
            var procedureBranch = script.IndexOf("SchemaObjectNames.Procedures", StringComparison.Ordinal);
            var protectedRead = script.IndexOf("ExecuteBrowserMetadataQueryToDataTable", StringComparison.Ordinal);
            var legacyOpen = script.IndexOf("EnsureConnectionOpen", StringComparison.Ordinal);

            Assert.IsTrue(procedureBranch >= 0 && procedureBranch < protectedRead);
            Assert.IsTrue(recoveryGuard >= 0 && recoveryGuard < protectedRead);
            Assert.IsTrue(legacyOpen < 0 || protectedRead < legacyOpen, "Never reopen a missing pending transaction before the guarded read.");

            var reader = ProductionSource("Database", "Providers", "Readers", "PostgreSqlReader.cs");
            var guardedRead = Between(reader, "internal DataTable ExecuteBrowserMetadataQueryToDataTable(", "public int UploadFileToBlobField(");

            Assert.IsTrue(guardedRead.Contains("AppConfigHelper.IsNotCommitYet"));
            Assert.IsTrue(guardedRead.Contains("_transaction == null"));
            Assert.IsTrue(guardedRead.Contains("ExecuteMetadataQueryToDataTable(sql)"));
            Assert.IsTrue(reader.Contains("PostgreSqlMetadataSavepointExecutor.Execute"));
        }

        [TestMethod]
        public void PGPROC08_EditorIntentUsesProviderAwareClassifierAndExistingReceiptRoute()
        {
            var tracking = ProductionSource("UI", "Forms", "QueryForm.SchemaChangeTracking.cs");
            var capture = Between(tracking, "private void CaptureF7EditorStructuralDdlIntent(", "private void NotifyF7CompletedEditorStructuralDdl(");
            var notify = Between(tracking, "private void NotifyF7CompletedEditorStructuralDdl(", "private string GetF7ConfirmedEditorTransactionAction(");

            Assert.AreEqual(2, Regex.Matches(capture, @"SchemaChangeDdlClassifier\.IsStructuralDdl\s*\(\s*script\.Statements\[i\]\.Text\s*,\s*_currentSourceType\s*\)").Count);
            Assert.IsFalse(capture.Contains("TransferValueToMainForm"), "An intent is not a completed DDL receipt.");
            Assert.IsTrue(notify.Contains("_f7PendingEditorStructuralDdl"));
            Assert.IsTrue(notify.Contains("F7EditorStructuralDdl`"));
        }

        private static DataTable BuildMetadata()
        {
            var table = new DataTable();

            foreach (var name in new[] { "SchemaObject", "SchemaNode", "SchemaType", "SchemaName", "Schema_Browser", RawNameColumn, ArgumentsColumn })
            {
                table.Columns.Add(name);
            }

            AddProcedure(table, "sales", "work", "IN x integer", 2);
            AddProcedure(table, "sales", "work", "", 2);
            AddProcedure(table, "finance", "work", "IN x integer", 2);
            AddProcedure(table, "finance", "other", "", 2);
            AddProcedure(table, "Sales", "Work", "IN x text", 1);
            AddProcedure(table, "O'Brien", "Run(Work)\"A", "IN x text", 1);

            return table;
        }

        private static void AddProcedure(DataTable table, string scope, string name, string arguments, int count)
        {
            table.Rows.Add("PG", scope, ProcedureType(count), name + "(" + arguments + ")", DBNull.Value, name, arguments);
        }

        private static DataTable DefinitionRows(string scope, string name, string arguments)
        {
            var table = new DataTable();

            foreach (var column in new[] { "RoutineDefinition", "IdentityArguments", "DbName", "ProcedureName" })
            {
                table.Columns.Add(column);
            }

            table.Rows.Add(Definition, arguments, scope, name);
            return table;
        }

        private static SchemaExplorerSelectionInfo Select(DataTable metadata, string scope, string caption, bool grouped)
        {
            return SchemaExplorerSelectionResolver.Resolve
            (
                new SchemaExplorerSelectionResolveRequest
                {
                    SourceType = DataSourceType.PostgreSql,
                    DisplayRowIndex = 0,
                    IsShowColumnInfo = grouped,
                    RequireExactNonOracleViewScope = true
                },
                new ProcedureRowReader(metadata, scope, caption, grouped)
            );
        }

        private static void AssertNoAuthority(SchemaExplorerSelectionInfo selected)
        {
            Assert.IsFalse(selected.CanDisplayObject);
            Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selected, out _));
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.PasteName, out _));
        }

        private sealed class ProcedureRowReader : ISchemaExplorerRowReader
        {
            private readonly DataTable _metadata;
            private readonly string _scope;
            private readonly string _caption;
            private readonly bool _grouped;

            public ProcedureRowReader(DataTable metadata, string scope, string caption, bool grouped)
            {
                _metadata = metadata;
                _scope = scope;
                _caption = caption;
                _grouped = grouped;
            }

            public bool IsGroupRow(int displayRowIndex) => _grouped;

            public int GetGroupLevel(int displayRowIndex) => 3;

            public string GetGroupedText(int displayRowIndex) => _caption;

            public string GetSchemaTypeFromGroupStartIndex(int displayRowIndex)
            {
                var parent = _metadata.Rows.Cast<DataRow>().FirstOrDefault(row => string.Equals(Convert.ToString(row["SchemaNode"]), _scope, StringComparison.Ordinal));

                return parent == null ? ProcedureType(1) : Convert.ToString(parent["SchemaType"]);
            }

            public string FindPreviousGroupText(int displayRowIndex, int groupLevel)
            {
                return groupLevel == 1 ? _scope : groupLevel == 2 ? GetSchemaTypeFromGroupStartIndex(displayRowIndex) : string.Empty;
            }

            public DataRow GetDataRow(int displayRowIndex)
            {
                return _metadata.Rows.Cast<DataRow>().FirstOrDefault(row => string.Equals(Convert.ToString(row["SchemaNode"]), _scope, StringComparison.Ordinal) && string.Equals(Convert.ToString(row["SchemaName"]), _caption, StringComparison.Ordinal));
            }

            public DataTable GetSchemaDataTable() => _metadata;

            public void SetCurrentRow(int displayRowIndex)
            {
            }
        }

        private static string Between(string text, string startAnchor, string endAnchor)
        {
            var start = text.IndexOf(startAnchor, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing source anchor: " + startAnchor);

            var end = text.IndexOf(endAnchor, start + startAnchor.Length, StringComparison.Ordinal);

            Assert.IsTrue(end > start, "Missing source anchor: " + endAnchor);
            return text.Substring(start, end - start);
        }

        private static string ProductionSource(params string[] parts)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var root = Path.Combine(directory.FullName, "JasonQuery");
                    var path = Path.Combine(root, Path.Combine(parts));

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Production source not found: " + string.Join("/", parts));
            return string.Empty;
        }
    }
}
