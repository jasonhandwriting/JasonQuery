using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Linq;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //PG-IDX-B: portable F7 Index selection. No real C1 UI or remote database connection.
    [TestClass]
    [TestCategory("PGIDX")]
    public sealed class PostgreSqlIndexExplorerGoldenTests
    {
        private static string IndexType => "Indexes" + MyGlobal.Separator + "(1)";

        [TestMethod]
        [DataRow("finance", "ix_customer")]
        [DataRow("Sales", "IX_CUSTOMER")]
        public void PGIDX03_IndexGroupResolvesTheExactParentSchema(string scope, string name)
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, scope, name);

                Assert.AreEqual(SchemaExplorerSelectionKind.SchemaObject, selected.Kind);
                Assert.AreEqual("Indexes", selected.SchemaType);
                Assert.AreEqual(scope, selected.SchemaNode, "Never select the first same-named index from another schema.");
                Assert.AreEqual(name, selected.SchemaName, "PostgreSQL raw index name must remain case-sensitive.");
            }
        }

        [TestMethod]
        [DataRow("missing", "ix_customer")]
        [DataRow("finance", "IX_CUSTOMER")]
        public void PGIDX04_IndexWithoutExactCatalogMatchCannotAuthorizePreview(string scope, string name)
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, scope, name);

                Assert.IsFalse(selected.CanDisplayObject, "Missing or case-mismatched Index identity must fail closed.");
                Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
            }
        }

        [TestMethod]
        [DataRow("Sales Dept", "Index A", "\"Sales Dept\".\"Index A\"")]
        [DataRow("O'Brien", "a\"b", "\"O'Brien\".\"a\"\"b\"")]
        public void PGIDX05_IndexCopyAndPastePreserveQualifiedQuotedIdentity(string scope, string name, string expected)
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, scope, name);

                Assert.IsTrue(selected.CanDisplayObject);
                Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selected, out var copy));
                Assert.AreEqual(expected, copy);
                Assert.IsTrue(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.PasteName, out var paste));
                Assert.AreEqual(expected, paste);
            }
        }

        [TestMethod]
        public void PGIDX06_IndexMenuRemainsReadOnlyWithoutTableOrColumnCommands()
        {
            using (var metadata = BuildMetadata())
            {
                //The first row also matches the current legacy lookup, so this protects an existing green boundary.
                var selected = Select(metadata, "sales", "ix_customer");
                var commands = SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.QueryForm, selected);

                Assert.IsTrue(commands.Contains(SharedSchemaExplorerMenuCommand.ShowDdl));
                Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
                Assert.IsTrue(commands.Contains(SharedSchemaExplorerMenuCommand.CopyToClipboard));
                Assert.IsTrue(commands.Contains(SharedSchemaExplorerMenuCommand.PasteName));
                Assert.IsFalse(commands.Contains(SharedSchemaExplorerMenuCommand.GenerateSqlStatement));
                Assert.IsFalse(commands.Contains(SharedSchemaExplorerMenuCommand.OpenSchemaBrowser));
                Assert.IsFalse(commands.Contains(SharedSchemaExplorerMenuCommand.PasteSelectAll));
                Assert.IsFalse(commands.Contains(SharedSchemaExplorerMenuCommand.AddColumn));
                Assert.IsFalse(commands.Contains(SharedSchemaExplorerMenuCommand.DropTable));
                Assert.IsFalse(commands.Contains(SharedSchemaExplorerMenuCommand.RenameTable));
                Assert.IsFalse(commands.Contains(SharedSchemaExplorerMenuCommand.TruncateTable));
            }
        }

        [TestMethod]
        public void PGIDX07_IndexScriptUsesProtectedMetadataReadBeforeLegacyConnectionOpening()
        {
            var executor = ProductionSource("Core", "Database", "Execution", "DatabaseSqlExecutor.cs");
            var script = Between(executor, "public static string GetCreateScript_PostgreSql(", "public static string GetCreateScript_SqlServer(");
            var recoveryGuard = script.IndexOf("TransactionRecoveryState.Current.IsRequired", StringComparison.Ordinal);
            var indexBranch = script.IndexOf("SchemaObjectNames.Indexes", StringComparison.Ordinal);
            var protectedRead = script.IndexOf("ExecuteBrowserMetadataQueryToDataTable", StringComparison.Ordinal);
            var legacyOpen = script.IndexOf("EnsureConnectionOpen", StringComparison.Ordinal);

            Assert.IsTrue(indexBranch >= 0, "Index scripts need a scoped read route without widening other object behavior.");
            Assert.IsTrue(protectedRead > indexBranch, "Use the existing transaction-preserving Browser Metadata read for Index scripts.");
            Assert.IsTrue(recoveryGuard >= 0 && recoveryGuard < protectedRead, "Recovery must reject the read before any provider work.");
            Assert.IsTrue(legacyOpen < 0 || (protectedRead < legacyOpen && recoveryGuard < legacyOpen), "A pending, missing transaction must not be reopened by the legacy entry before the protected Index path.");

            var reader = ProductionSource("Database", "Providers", "Readers", "PostgreSqlReader.cs");
            var guardedRead = Between(reader, "internal DataTable ExecuteBrowserMetadataQueryToDataTable(", "public int UploadFileToBlobField(");

            Assert.IsTrue(guardedRead.Contains("AppConfigHelper.IsNotCommitYet"));
            Assert.IsTrue(guardedRead.Contains("_transaction == null"));
            Assert.IsTrue(guardedRead.Contains("ExecuteMetadataQueryToDataTable(sql)"));
            Assert.IsTrue(reader.Contains("PostgreSqlMetadataSavepointExecutor.Execute"));
        }

        [TestMethod]
        public void PGIDX08_IdentifierContainingGroupSeparatorNeverResolvesToAnotherIndex()
        {
            using (var metadata = BuildMetadata())
            {
                var rawName = "ix_customer" + MyGlobal.Separator + "suffix";
                var schemaType = "Indexes" + MyGlobal.Separator + "(2)";

                metadata.Rows[0]["SchemaType"] = schemaType;
                metadata.Rows.Add("PG", "sales", schemaType, rawName, DBNull.Value);

                var selected = SchemaExplorerSelectionResolver.Resolve
                (
                    new SchemaExplorerSelectionResolveRequest
                    {
                        SourceType = DataSourceType.PostgreSql,
                        DisplayRowIndex = 0,
                        IsShowColumnInfo = true,
                        RequireExactNonOracleViewScope = true
                    },
                    new IndexGroupReader(metadata, "sales", rawName, schemaType)
                );

                Assert.IsTrue(!selected.CanDisplayObject ||
                              (string.Equals(selected.SchemaNode, "sales", StringComparison.Ordinal) &&
                               string.Equals(selected.SchemaName, rawName, StringComparison.Ordinal)),
                              "Preserve the complete identifier or refuse navigation; never truncate it to ix_customer.");
            }
        }

        private static DataTable BuildMetadata()
        {
            var table = new DataTable();

            foreach (var name in new[] { "SchemaObject", "SchemaNode", "SchemaType", "SchemaName", "Schema_Browser" })
            {
                table.Columns.Add(name);
            }

            //All schema groups contain a single index; sales is deliberately first.
            table.Rows.Add("PG", "sales", IndexType, "ix_customer", DBNull.Value);
            table.Rows.Add("PG", "finance", IndexType, "ix_customer", DBNull.Value);
            table.Rows.Add("PG", "Sales", IndexType, "IX_CUSTOMER", DBNull.Value);
            table.Rows.Add("PG", "Sales Dept", IndexType, "Index A", DBNull.Value);
            table.Rows.Add("PG", "O'Brien", IndexType, "a\"b", DBNull.Value);

            return table;
        }

        private static SchemaExplorerSelectionInfo Select(DataTable metadata, string scope, string name)
        {
            return SchemaExplorerSelectionResolver.Resolve
            (
                new SchemaExplorerSelectionResolveRequest
                {
                    SourceType = DataSourceType.PostgreSql,
                    DisplayRowIndex = 0,
                    IsShowColumnInfo = true,
                    RequireExactNonOracleViewScope = true
                },
                new IndexGroupReader(metadata, scope, name)
            );
        }

        private sealed class IndexGroupReader : ISchemaExplorerRowReader
        {
            private readonly DataTable _metadata;
            private readonly string _scope;
            private readonly string _name;
            private readonly string _schemaType;

            public IndexGroupReader(DataTable metadata, string scope, string name, string schemaType = null)
            {
                _metadata = metadata;
                _scope = scope;
                _name = name;
                _schemaType = schemaType ?? IndexType;
            }

            public bool IsGroupRow(int displayRowIndex) => true;

            public int GetGroupLevel(int displayRowIndex) => 3;

            public string GetGroupedText(int displayRowIndex) => _name;

            public string GetSchemaTypeFromGroupStartIndex(int displayRowIndex) => _schemaType;

            public string FindPreviousGroupText(int displayRowIndex, int groupLevel)
            {
                return groupLevel == 1 ? _scope : groupLevel == 2 ? _schemaType : string.Empty;
            }

            public DataRow GetDataRow(int displayRowIndex) => null;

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
