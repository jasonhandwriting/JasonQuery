using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.CreateScript.MySql;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //MY-IDX-B: exercise production selection, command policy and script generation without C1 UI or a live connection.
    [TestClass]
    [TestCategory("MYIDX")]
    public sealed class MySqlIndexExplorerGoldenTests
    {
        private const string RawTableColumn = "MySqlMetadataIndexTableName";
        private const string RawIndexColumn = "MySqlMetadataIndexName";
        private const string RawTableProperty = "MySqlRawIndexTableName";
        private const string RawIndexProperty = "MySqlRawIndexName";

        private static string IndexType(int count) => "Indexes" + MyGlobal.Separator + "(" + count + ")";

        [TestMethod]
        [DataRow("sales", "customers", "ix_customer", true)]
        [DataRow("sales", "orders", "ix_customer", false)]
        [DataRow("Sales", "orders", "IX_CUSTOMER", true)]
        [DataRow("O'Brien", "Order Items", "ix on date", true)]
        public void MYIDX03_SelectionPreservesExactDatabaseTableAndIndex(string database, string tableName, string index, bool grouped)
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, database, index + " on " + tableName, grouped);

                Assert.AreEqual(SchemaExplorerSelectionKind.SchemaObject, selected.Kind);
                Assert.AreEqual("Indexes", selected.SchemaType);
                Assert.AreEqual(database, selected.SchemaNode);
                Assert.AreEqual(tableName, ReadSelectionProperty(selected, RawTableProperty));
                Assert.AreEqual(index, ReadSelectionProperty(selected, RawIndexProperty));
                Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
            }
        }

        [TestMethod]
        [DataRow("missing", "ix_customer on customers")]
        [DataRow("sales", "ix_customer on missing")]
        [DataRow("SALES", "ix_customer on customers")]
        [DataRow("sales", "IX_CUSTOMER on orders")]
        public void MYIDX03_MissingOrNonExactCatalogRowsCannotAuthorizePreview(string database, string caption)
        {
            using (var metadata = BuildMetadata())
            {
                AssertNoAuthority(Select(metadata, database, caption, true));
            }
        }

        [TestMethod]
        [DataRow("missing table")]
        [DataRow("missing index")]
        [DataRow("duplicate")]
        [DataRow("caption collision")]
        public void MYIDX04_MissingOrAmbiguousRawIdentityFailsClosed(string problem)
        {
            using (var metadata = BuildMetadata())
            {
                var caption = "ix_customer on customers";

                switch (problem)
                {
                    case "missing table":
                        {
                            metadata.Rows[0][RawTableColumn] = DBNull.Value;
                            break;
                        }
                    case "missing index":
                        {
                            metadata.Rows[0][RawIndexColumn] = DBNull.Value;
                            break;
                        }
                    case "duplicate":
                        {
                            metadata.ImportRow(metadata.Rows[0]);
                            break;
                        }
                    case "caption collision":
                        {
                            AddIndex(metadata, "sales", "b on c", "a", 4);
                            AddIndex(metadata, "sales", "c", "a on b", 4);

                            caption = "a on b on c";

                            break;
                        }
                }

                AssertNoAuthority(Select(metadata, "sales", caption, true));
            }
        }

        [TestMethod]
        public void MYIDX04_GroupSeparatorNeverResolvesToAnotherIndex()
        {
            using (var metadata = BuildMetadata())
            {
                var index = "ix_customer on customers" + MyGlobal.Separator + "suffix";
                var caption = index + " on orders";

                AddIndex(metadata, "sales", "orders", index, 3);

                var selected = Select(metadata, "sales", caption, true);

                if (selected.CanDisplayObject)
                {
                    Assert.AreEqual("sales", selected.SchemaNode);
                    Assert.AreEqual("orders", ReadSelectionProperty(selected, RawTableProperty));
                    Assert.AreEqual(index, ReadSelectionProperty(selected, RawIndexProperty));
                }
                else
                {
                    AssertNoAuthority(selected);
                }
            }
        }

        [TestMethod]
        public void MYIDX05_ExplicitRequestPreservesIdentifiersAndOrdinaryIndexParts()
        {
            const string database = "O'Brien";
            const string table = "Order `Items";
            const string index = "ix on `date";

            var request = CreateIndexRequest(database, table, index, "8.0.36");

            Assert.AreEqual(database, request.SchemaNode);
            Assert.AreEqual(table, request.BaseTableName);
            Assert.AreEqual(index, request.IndexName);

            using (var rows = IndexRows(database, table, index))
            {
                rows.Rows[0]["COLUMN_NAME"] = "Last`Name";
                rows.Rows[0]["SUB_PART"] = "12";
                rows.Rows.Add(database, table, index, "0", "BTREE", "2", "created", "D", DBNull.Value, "", "YES", DBNull.Value);

                var calls = 0;

                var script = MySqlCreateScriptDispatcher.Build(request, sql =>
                {
                    calls++;

                    Assert.IsTrue(Regex.IsMatch(sql, @"\bFROM\s+Information_Schema\.Statistics\b", RegexOptions.IgnoreCase));
                    Assert.IsTrue(sql.IndexOf("Table_Schema", StringComparison.OrdinalIgnoreCase) >= 0);
                    Assert.IsTrue(sql.IndexOf("Table_Name", StringComparison.OrdinalIgnoreCase) >= 0);
                    Assert.IsTrue(sql.IndexOf("Index_Name", StringComparison.OrdinalIgnoreCase) >= 0);
                    Assert.IsTrue(sql.IndexOf("O''Brien", StringComparison.Ordinal) >= 0 || sql.IndexOf("4F27427269656E", StringComparison.OrdinalIgnoreCase) >= 0, "Catalog literal must preserve the apostrophe safely.");

                    return rows;
                });

                Assert.AreEqual(1, calls, "Do not locate the table by Index name or parse a display caption.");

                var executable = ExecutableText(script);

                Assert.IsTrue(executable.Contains("CREATE UNIQUE INDEX `ix on ``date`"));
                Assert.IsTrue(executable.Contains("ON `O'Brien`.`Order ``Items`"));
                Assert.IsTrue(executable.Contains("`Last``Name`(12)"));
                Assert.IsTrue(executable.Contains("`created` DESC"));
                Assert.IsTrue(executable.IndexOf("`Last``Name`(12)", StringComparison.Ordinal) < executable.IndexOf("`created` DESC", StringComparison.Ordinal));
            }
        }

        [TestMethod]
        public void MYIDX05_OrdinaryNonUniqueIndexOnOlderServerUsesExistingCatalogColumns()
        {
            using (var rows = IndexRows("sales", "orders", "ix_customer"))
            {
                rows.Rows[0]["NON_UNIQUE"] = "1";
                rows.Columns.Remove("IS_VISIBLE");
                rows.Columns.Remove("EXPRESSION");

                var request = CreateIndexRequest("sales", "orders", "ix_customer", "5.7.44");
                var sql = ExecutableText(MySqlCreateScriptDispatcher.Build(request, query => rows));

                Assert.IsTrue(sql.Contains("CREATE INDEX `ix_customer`"));
                Assert.IsTrue(sql.Contains("ON `sales`.`orders`"));
                Assert.IsTrue(sql.Contains("`name`"));
                Assert.IsFalse(sql.Contains("UNIQUE INDEX"));
            }
        }

        [TestMethod]
        [DataRow("wrong database")]
        [DataRow("wrong table")]
        [DataRow("wrong index")]
        [DataRow("duplicate sequence")]
        [DataRow("missing sequence")]
        [DataRow("inconsistent uniqueness")]
        [DataRow("invisible")]
        [DataRow("expression")]
        [DataRow("fulltext")]
        [DataRow("spatial")]
        [DataRow("unknown visibility")]
        [DataRow("empty")]
        [DataRow("null result")]
        public void MYIDX05_NonExactOrUnsupportedDefinitionCannotGenerateMisleadingDdl(string problem)
        {
            using (var rows = IndexRows("sales", "orders", "ix_customer"))
            {
                switch (problem)
                {
                    case "wrong database":
                        {
                            rows.Rows[0]["TABLE_SCHEMA"] = "Sales";
                            break;
                        }
                    case "wrong table":
                        {
                            rows.Rows[0]["TABLE_NAME"] = "customers";
                            break;
                        }
                    case "wrong index":
                        {
                            rows.Rows[0]["INDEX_NAME"] = "ix_other";
                            break;
                        }
                    case "duplicate sequence":
                        {
                            rows.ImportRow(rows.Rows[0]);
                            break;
                        }
                    case "missing sequence":
                        {
                            rows.Rows[0]["SEQ_IN_INDEX"] = "2";
                            break;
                        }
                    case "inconsistent uniqueness":
                        {
                            rows.Rows.Add("sales", "orders", "ix_customer", "1", "BTREE", "2", "created", "A", DBNull.Value, "", "YES", DBNull.Value);
                            break;
                        }
                    case "invisible":
                        {
                            rows.Rows[0]["IS_VISIBLE"] = "NO";
                            break;
                        }
                    case "expression":
                        {
                            rows.Rows[0]["COLUMN_NAME"] = DBNull.Value;
                            rows.Rows[0]["EXPRESSION"] = "lower(name)";

                            break;
                        }
                    case "fulltext":
                        {
                            rows.Rows[0]["INDEX_TYPE"] = "FULLTEXT";
                            break;
                        }
                    case "spatial":
                        {
                            rows.Rows[0]["INDEX_TYPE"] = "SPATIAL";
                            break;
                        }
                    case "unknown visibility":
                        {
                            rows.Rows[0]["IS_VISIBLE"] = DBNull.Value;
                            break;
                        }
                    case "empty":
                        {
                            rows.Clear();
                            break;
                        }
                }

                var request = CreateIndexRequest("sales", "orders", "ix_customer", "8.0.36");
                var calls = 0;

                var script = MySqlCreateScriptDispatcher.Build(request, sql =>
                {
                    calls++;
                    return problem == "null result" ? null : rows;
                });

                Assert.AreEqual(1, calls);
                Assert.AreEqual(string.Empty, ExecutableText(script), "An explanation or empty result is safe; an executable approximation is not.");
            }
        }

        [TestMethod]
        [DataRow("sales", "ix_customer on customers", "`ix_customer`")]
        [DataRow("O'Brien", "ix on date on Order Items", "`ix on date`")]
        [DataRow("O'Brien", "a`b on products", "`a``b`")]
        public void MYIDX06_CopyAndPasteUseOnlyQuotedRawIndexName(string database, string caption, string expected)
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, database, caption, true);

                Assert.IsTrue(selected.CanDisplayObject);
                Assert.IsTrue(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selected, out var copy));
                Assert.AreEqual(expected, copy);
                Assert.IsTrue(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.PasteName, out var paste));
                Assert.AreEqual(expected, paste);
            }
        }

        [TestMethod]
        public void MYIDX06_IndexMenuRemainsReadOnly()
        {
            using (var metadata = BuildMetadata())
            {
                var selected = Select(metadata, "sales", "ix_customer on customers", true);
                var commands = SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.QueryForm, selected);

                CollectionAssert.AreEquivalent(new[] { SharedSchemaExplorerMenuCommand.ShowDdl, SharedSchemaExplorerMenuCommand.CopyToClipboard, SharedSchemaExplorerMenuCommand.PasteName }, commands.ToArray());

                Assert.IsTrue(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
            }
        }

        [TestMethod]
        public void MYIDX07_PreviewDispatchRetainsRawIdentityAndUsesVerifiedReaderWithQualifiedCleanOpening()
        {
            var commands = ProductionSource("UI", "Forms", "MainForm.SharedSchemaExplorerObjectCommands.cs");
            var click = MethodBody(commands, "SharedSchemaObjectMenuClick");
            var preview = MethodBody(commands, "ShowSharedSchemaDdl");

            Assert.IsTrue(click.Contains("ResolveSharedSchemaExplorerInput"));
            Assert.IsTrue(click.Contains(RawTableProperty) && click.Contains(RawIndexProperty), "Click-time revalidation must include both raw parts, not just the caption.");
            Assert.IsTrue(preview.Contains("GetCreateScript_MySqlIndex") && preview.Contains(RawTableProperty) && preview.Contains(RawIndexProperty), "Route the exact identity through the real Viewer.");

            var executor = ProductionSource("Core", "Database", "Execution", "DatabaseSqlExecutor.cs");
            var entry = MethodBody(executor, "GetCreateScript_MySqlIndex");
            var recovery = entry.IndexOf("TransactionRecoveryState.Current.IsRequired", StringComparison.Ordinal);
            var read = entry.IndexOf("TryReadVerifiedIndexMetadataOnConnection", StringComparison.Ordinal);

            Assert.IsTrue(recovery >= 0 && read > recovery, "Reject recovery before the metadata read.");
            Assert.IsFalse(entry.Contains("EnsureConnectionOpen"), "No legacy connection opening in the explicit Index path.");

            var reader = ProductionSource("Database", "Providers", "Readers", "MySqlReader.cs");
            var guarded = MethodBody(reader, "TryReadVerifiedIndexMetadataOnConnection");

            Assert.IsTrue(guarded.Contains("TransactionRecoveryState.Current.IsRequired"));
            Assert.IsTrue(guarded.Contains("CurrentOpenConnectionId"));
            Assert.IsTrue(guarded.Contains("CONNECTION_ID()"), "Detect a transparently replaced physical session as well as the managed connection.");

            var recoveryGate = guarded.IndexOf("TransactionRecoveryState.Current.IsRequired", StringComparison.Ordinal);
            var qualifiedOpening = guarded.IndexOf("if (CanOpenIndexMetadataConnection(", StringComparison.Ordinal);
            var open = guarded.IndexOf("TryEnsureConnectionOpen(", StringComparison.Ordinal);
            var capture = guarded.IndexOf("var connection = _conn;", StringComparison.Ordinal);

            Assert.IsTrue(recoveryGate >= 0 && qualifiedOpening > recoveryGate && open > qualifiedOpening && capture > open, "Only an eligible clean session may be opened before capturing the verified connection.");
            Assert.IsTrue(Regex.IsMatch(guarded, @"if\s*\(CanOpenIndexMetadataConnection\(TransactionRecoveryState.Current.IsRequired,\s*AppConfigHelper.IsNotCommitYet,\s*_conn != null,\s*_transaction != null,\s*_f7DdlConnectionId\)\)\s*\{\s*if\s*\(!TryEnsureConnectionOpen\("), "Do not dispatch opening when the clean-session eligibility predicate rejects it.");
            Assert.AreEqual(1, Regex.Matches(guarded, @"\bTryEnsureConnectionOpen\s*\(").Count);
            Assert.IsFalse(Regex.IsMatch(guarded, @"\b(?:EnsureConnectionOpen|ConnectTo|Disconnect)\s*\("), "No unconditional opening, replacement, or disconnect.");

            var afterOpen = guarded.Substring(open, capture - open);

            Assert.IsTrue(afterOpen.Contains("TransactionRecoveryState.Current.IsRequired") && afterOpen.Contains("AppConfigHelper.IsNotCommitYet"), "Recheck recovery and pending state before capture.");
            Assert.IsFalse(Regex.IsMatch(guarded, @"\.\s*(Commit|Rollback)\s*\(", RegexOptions.IgnoreCase), "Preview cannot complete the user's transaction.");
        }

        [TestMethod]
        [DataRow(false, false, false, false, false, true)]
        [DataRow(false, true, false, false, false, false)]
        [DataRow(true, false, false, false, false, false)]
        [DataRow(false, false, true, false, false, false)]
        [DataRow(false, false, false, true, false, false)]
        [DataRow(false, false, false, false, true, false)]
        [DataRow(true, true, false, false, false, false)]
        public void MYIDX10_OnlyNormallyDisconnectedCleanReaderMayOpenIndexMetadataConnection(bool recoveryRequired, bool pending, bool hasConnection, bool hasTransaction, bool hasToken, bool expected)
        {
            var method = typeof(JasonQuery.Database.Providers.Readers.MySqlReader).GetMethod("CanOpenIndexMetadataConnection", BindingFlags.Static | BindingFlags.NonPublic,
                                                                                           null, new[] { typeof(bool), typeof(bool), typeof(bool), typeof(bool), typeof(Guid) }, null);

            Assert.IsNotNull(method, "The clean-session eligibility gate must exist.");

            var token = hasToken ? Guid.NewGuid() : Guid.Empty;
            var actual = (bool)method.Invoke(null, new object[] { recoveryRequired, pending, hasConnection, hasTransaction, token });

            Assert.AreEqual(expected, actual);
        }

        [TestMethod]
        [DataRow("5.6.51", false)]
        [DataRow("5.7.44", false)]
        [DataRow("8.0.36", true)]
        public void MYIDX09_IndexMetadataVisibilityIsServerVersionAware(string version, bool modern)
        {
            var request = CreateIndexRequest("sales", "orders", "ix_customer", version);
            var sql = MySqlCreateScriptSqlBuilder.BuildIndexMetadataSql(request);

            Assert.IsTrue(sql.IndexOf("COLUMN_NAME", StringComparison.OrdinalIgnoreCase) >= 0);
            Assert.AreEqual(modern, Regex.IsMatch(sql, @"\bIS_VISIBLE\b", RegexOptions.IgnoreCase), "Do not query MySQL 8-only catalog columns on older servers.");

            if (!modern)
            {
                Assert.IsFalse(Regex.IsMatch(sql, @"\bEXPRESSION\b", RegexOptions.IgnoreCase));
            }
        }

        private static MySqlCreateScriptRequest CreateIndexRequest(string database, string table, string index, string version)
        {
            //The new explicit identity API is deliberately resolved at runtime so the Golden-first assembly compiles at the RED baseline.
            var factory = typeof(MySqlCreateScriptRequest).GetMethod("CreateIndex", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string), typeof(string), typeof(string), typeof(string) }, null);

            Assert.IsNotNull(factory, "MYIDX: require CreateIndex(database, table, index, verifiedServerVersion), not a caption parser.");

            var request = factory.Invoke(null, new object[] { database, table, index, version }) as MySqlCreateScriptRequest;

            Assert.IsNotNull(request);
            return request;
        }

        private static string ReadSelectionProperty(SchemaExplorerSelectionInfo selection, string name)
        {
            var property = typeof(SchemaExplorerSelectionInfo).GetProperty(name);

            Assert.IsNotNull(property, "Missing raw Index identity: " + name);
            return Convert.ToString(property.GetValue(selection));
        }

        private static DataTable BuildMetadata()
        {
            var metadata = new DataTable();

            foreach (var column in new[] { "SchemaObject", "SchemaNode", "SchemaType", "SchemaName", "Schema_Browser", RawTableColumn, RawIndexColumn })
            {
                metadata.Columns.Add(column);
            }

            AddIndex(metadata, "sales", "customers", "ix_customer", 2);
            AddIndex(metadata, "sales", "orders", "ix_customer", 2);
            AddIndex(metadata, "Sales", "orders", "IX_CUSTOMER", 1);
            AddIndex(metadata, "O'Brien", "Order Items", "ix on date", 2);
            AddIndex(metadata, "O'Brien", "products", "a`b", 2);

            return metadata;
        }

        private static void AddIndex(DataTable metadata, string database, string table, string index, int count)
        {
            var caption = index + " on " + table;

            metadata.Rows.Add("MySQL", database, IndexType(count), caption, caption, table, index);
        }

        private static DataTable IndexRows(string database, string table, string index)
        {
            var rows = new DataTable();

            foreach (var column in new[] { "TABLE_SCHEMA", "TABLE_NAME", "INDEX_NAME", "NON_UNIQUE", "INDEX_TYPE", "SEQ_IN_INDEX", "COLUMN_NAME", "COLLATION", "SUB_PART", "INDEX_COMMENT", "IS_VISIBLE", "EXPRESSION" })
            {
                rows.Columns.Add(column);
            }

            rows.Rows.Add(database, table, index, "0", "BTREE", "1", "name", "A", DBNull.Value, "", "YES", DBNull.Value);
            return rows;
        }

        private static string ExecutableText(string sql)
        {
            return string.Join(" ", (sql ?? string.Empty).Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries).Select(line => line.Trim()).Where(line => line.Length != 0 && !line.StartsWith("--", StringComparison.Ordinal)));
        }

        private static SchemaExplorerSelectionInfo Select(DataTable metadata, string database, string caption, bool grouped)
        {
            return SchemaExplorerSelectionResolver.Resolve
            (
                new SchemaExplorerSelectionResolveRequest
                {
                    SourceType = DataSourceType.MySql,
                    DisplayRowIndex = 0,
                    IsShowColumnInfo = grouped,
                    RequireExactNonOracleViewScope = true
                },
                new IndexRowReader(metadata, database, caption, grouped)
            );
        }

        private static void AssertNoAuthority(SchemaExplorerSelectionInfo selected)
        {
            Assert.IsFalse(selected.CanDisplayObject);
            Assert.IsFalse(SharedSchemaExplorerObjectCommandPolicy.CanExecute(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.ShowDdl));
            Assert.IsFalse(SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selected, out _));
            Assert.IsFalse(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.QueryForm, selected, SharedSchemaExplorerMenuCommand.PasteName, out _));
        }

        private sealed class IndexRowReader : ISchemaExplorerRowReader
        {
            private readonly DataTable _metadata;
            private readonly string _database;
            private readonly string _caption;
            private readonly bool _grouped;

            public IndexRowReader(DataTable metadata, string database, string caption, bool grouped)
            {
                _metadata = metadata;
                _database = database;
                _caption = caption;
                _grouped = grouped;
            }

            public bool IsGroupRow(int displayRowIndex) => _grouped;
            public int GetGroupLevel(int displayRowIndex) => 3;
            public string GetGroupedText(int displayRowIndex) => _caption;

            public string GetSchemaTypeFromGroupStartIndex(int displayRowIndex)
            {
                var parent = _metadata.Rows.Cast<DataRow>().FirstOrDefault(row => string.Equals(Convert.ToString(row["SchemaNode"]), _database, StringComparison.Ordinal));

                return parent == null ? IndexType(1) : Convert.ToString(parent["SchemaType"]);
            }

            public string FindPreviousGroupText(int displayRowIndex, int groupLevel)
            {
                return groupLevel == 1 ? _database : groupLevel == 2 ? GetSchemaTypeFromGroupStartIndex(displayRowIndex) : string.Empty;
            }

            public DataRow GetDataRow(int displayRowIndex)
            {
                return _metadata.Rows.Cast<DataRow>().FirstOrDefault(row => string.Equals(Convert.ToString(row["SchemaNode"]), _database, StringComparison.Ordinal) && string.Equals(Convert.ToString(row["SchemaName"]), _caption, StringComparison.Ordinal));
            }

            public DataTable GetSchemaDataTable() => _metadata;
            public void SetCurrentRow(int displayRowIndex) { }
        }

        private static string MethodBody(string source, string name)
        {
            //Production methods follow the class-level eight-space indentation convention.
            var match = Regex.Match(source, @"(?ms)^        (?:private|internal|public|protected)\s+[^\r\n]*\b" + Regex.Escape(name) + @"\s*\(.*?^        \}");

            Assert.IsTrue(match.Success, "Missing production method: " + name);
            return match.Value;
        }

        private static string ProductionSource(params string[] parts)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", Path.Combine(parts));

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
