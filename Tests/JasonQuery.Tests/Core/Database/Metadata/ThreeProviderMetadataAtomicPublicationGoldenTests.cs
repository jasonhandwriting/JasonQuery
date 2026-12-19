using JasonLibrary.Core;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Metadata.MySql;
using JasonQuery.Core.Database.Metadata.MySql.QueryEditor;
using JasonQuery.Core.Database.Metadata.PostgreSql.QueryEditor;
using JasonQuery.Core.Database.Metadata.SqlServer;
using JasonQuery.Core.Database.Metadata.SqlServer.QueryEditor;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.Core.Database.Metadata
{
    //S1B2: require an actual production-wired metadata atomic core, not a test-only shim.
    //PostgreSQL = 1 names + 5 schema queries (<11) or + 6 schema queries (>=11, including Procedures).
    //SQL Server = 9 schema + 2 lookup; MySQL = 8 schema + 2 lookup (including Indexes).
    [TestClass]
    [DoNotParallelize]
    [TestCategory("L2S1B2")]
    public sealed class ThreeProviderMetadataAtomicPublicationGoldenTests
    {
        private const BindingFlags CoreFlags = BindingFlags.Static | BindingFlags.NonPublic;

        private sealed class Batch
        {
            public DataTable Schema;
            public DataTable Names;
            public DataTable DatabaseNames;
            public DataTable AutoComplete;
            public string Functions;
            public string Tables;
            public string Triggers;
            public string Views;
            public DataSourceType SourceType;
            public string DatabaseName;
            public string ConnectionName;
            public string ServerVersion;
        }

        private static Batch Capture()
        {
            return new Batch
            {
                Schema = DatabaseSqlExecutor.dtSchema,
                Names = DatabaseSqlExecutor.dtTableAndViews,
                DatabaseNames = DatabaseSqlExecutor.dtDatabaseName,
                AutoComplete = MyGlobal.dtAutoCompleteForAll,
                Functions = MyLibrary.KeywordsUserDefinedFunctions,
                Tables = MyLibrary.KeywordsUserDefinedTables,
                Triggers = MyLibrary.KeywordsUserDefinedTriggers,
                Views = MyLibrary.KeywordsUserDefinedViews,
                SourceType = DatabaseSqlExecutor.CurrentDataSource,
                DatabaseName = DatabaseSqlExecutor.DatabaseName,
                ConnectionName = DatabaseSqlExecutor.DbConnectionName,
                ServerVersion = DatabaseSqlExecutor.DbServerVersion
            };
        }

        private static void Restore(Batch state)
        {
            DatabaseSqlExecutor.dtSchema = state.Schema;
            DatabaseSqlExecutor.dtTableAndViews = state.Names;
            DatabaseSqlExecutor.dtDatabaseName = state.DatabaseNames;
            MyGlobal.dtAutoCompleteForAll = state.AutoComplete;
            MyLibrary.KeywordsUserDefinedFunctions = state.Functions;
            MyLibrary.KeywordsUserDefinedTables = state.Tables;
            MyLibrary.KeywordsUserDefinedTriggers = state.Triggers;
            MyLibrary.KeywordsUserDefinedViews = state.Views;
            DatabaseSqlExecutor.CurrentDataSource = state.SourceType;
            DatabaseSqlExecutor.DatabaseName = state.DatabaseName;
            DatabaseSqlExecutor.DbConnectionName = state.ConnectionName;
            DatabaseSqlExecutor.DbServerVersion = state.ServerVersion;
        }

        private static DataTable Marker(string label)
        {
            var table = new DataTable();

            table.Columns.Add("Marker");
            table.Rows.Add(label);

            return table;
        }

        private static void WithOldBatch(DataSourceType source, Action<Batch> action, string postgreSqlVersion = "<11")
        {
            var original = Capture();

            try
            {
                DatabaseSqlExecutor.CurrentDataSource = source;

                if (source == DataSourceType.PostgreSql)
                {
                    //Keep existing six-query regressions deterministic; PG-PROC opts into >=11.
                    DatabaseSqlExecutor.DbServerVersion = postgreSqlVersion;
                }

                DatabaseSqlExecutor.DatabaseName = "S1B2_TestDatabase";
                DatabaseSqlExecutor.DbConnectionName = "S1B2_TestConnection";
                DatabaseSqlExecutor.dtSchema = Marker("SCHEMA_OLD");
                DatabaseSqlExecutor.dtTableAndViews = Marker("NAMES_OLD");
                DatabaseSqlExecutor.dtDatabaseName = Marker("DBNAMES_OLD");
                MyGlobal.dtAutoCompleteForAll = Marker("AUTOCOMPLETE_OLD");
                MyLibrary.KeywordsUserDefinedFunctions = "FUNCTIONS_OLD";
                MyLibrary.KeywordsUserDefinedTables = "TABLES_OLD";
                MyLibrary.KeywordsUserDefinedTriggers = "TRIGGERS_OLD";
                MyLibrary.KeywordsUserDefinedViews = "VIEWS_OLD";

                action(Capture());
            }
            finally
            {
                Restore(original);
            }
        }

        private static void AssertOldBatch(Batch previous)
        {
            Assert.AreSame(previous.Schema, DatabaseSqlExecutor.dtSchema, "Schema changed before complete success.");
            Assert.AreSame(previous.Names, DatabaseSqlExecutor.dtTableAndViews, "Table/View names changed before complete success.");
            Assert.AreSame(previous.DatabaseNames, DatabaseSqlExecutor.dtDatabaseName, "Database names changed before complete success.");
            Assert.AreSame(previous.AutoComplete, MyGlobal.dtAutoCompleteForAll, "AutoComplete changed before complete success.");
            Assert.AreEqual(previous.Functions, MyLibrary.KeywordsUserDefinedFunctions);
            Assert.AreEqual(previous.Tables, MyLibrary.KeywordsUserDefinedTables);
            Assert.AreEqual(previous.Triggers, MyLibrary.KeywordsUserDefinedTriggers);
            Assert.AreEqual(previous.Views, MyLibrary.KeywordsUserDefinedViews);
        }

        private static MethodInfo RequireAtomicCore()
        {
            var method = typeof(DatabaseSqlExecutor).GetMethod
            (
                "RunThreeProviderMetadataAtomicLoad",
                CoreFlags,
                null,
                new[] { typeof(DataSourceType), typeof(Func<string, DataTable>), typeof(bool) },
                null
            );

            Assert.IsNotNull(method, "Missing real S1B2 three-provider atomic core with injected query delegate.");
            Assert.AreEqual(typeof(void), method.ReturnType);

            return method;
        }

        private static void RunAtomic(DataSourceType source, Func<string, DataTable> query)
        {
            try
            {
                RequireAtomicCore().Invoke(null, new object[] { source, query, false });
            }
            catch (TargetInvocationException ex)
            {
                throw ex.InnerException ?? ex;
            }
        }

        private static bool CallsMethod(MethodInfo caller, MethodInfo callee)
        {
            Assert.IsNotNull(caller);

            var body = caller.GetMethodBody();

            Assert.IsNotNull(body);

            var il = body.GetILAsByteArray();

            Assert.IsNotNull(il);

            for (var i = 0; i + 4 < il.Length; i++)
            {
                if ((il[i] == 0x28 || il[i] == 0x6F) && BitConverter.ToInt32(il, i + 1) == callee.MetadataToken)
                {
                    return true;
                }
            }

            return false;
        }

        private static void AssertProductionRoute(string methodName)
        {
            var entry = typeof(DatabaseSqlExecutor).GetMethod(methodName, BindingFlags.Static | BindingFlags.Public);

            Assert.IsNotNull(entry);
            Assert.IsTrue(CallsMethod(entry, RequireAtomicCore()), methodName + " must call the same atomic core as the Golden tests.");
        }

        private static void AssertLateFailure(DataSourceType source, int failAt, bool timeout, string postgreSqlVersion = "<11")
        {
            WithOldBatch(source, old =>
            {
                var calls = 0;
                Exception error = null;

                try
                {
                    RunAtomic(source, sql =>
                    {
                        calls++;

                        if (calls == failAt)
                        {
                            if (timeout)
                            {
                                throw new TimeoutException("Injected S1B2 late metadata timeout");
                            }

                            return null;
                        }

                        return new DataTable();
                    });
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                Assert.AreEqual(failAt, calls, "Test must reach the selected late metadata SQL query.");
                Assert.IsNotNull(error, "Failure must abort publication.");

                if (timeout)
                {
                    Assert.IsInstanceOfType(error, typeof(TimeoutException));
                }
                else
                {
                    Assert.IsInstanceOfType(error, typeof(InvalidOperationException));
                    Assert.Contains("Metadata query returned null", error.Message);
                }

                AssertOldBatch(old);
            }, postgreSqlVersion);
        }

        private static void AssertEmptySuccess(DataSourceType source, int expectedCalls, bool hasDatabaseLookup)
        {
            WithOldBatch(source, old =>
            {
                var calls = 0;

                RunAtomic(source, sql =>
                {
                    calls++;
                    return new DataTable();
                });

                Assert.IsTrue(calls >= expectedCalls, "The complete metadata and lookup batch must run.");
                Assert.IsNotNull(DatabaseSqlExecutor.dtSchema);
                Assert.IsNotNull(DatabaseSqlExecutor.dtTableAndViews);
                Assert.IsNotNull(MyGlobal.dtAutoCompleteForAll);
                Assert.AreNotSame(old.Schema, DatabaseSqlExecutor.dtSchema);
                Assert.AreNotSame(old.Names, DatabaseSqlExecutor.dtTableAndViews);
                Assert.AreNotSame(old.AutoComplete, MyGlobal.dtAutoCompleteForAll);

                if (hasDatabaseLookup)
                {
                    Assert.IsNotNull(DatabaseSqlExecutor.dtDatabaseName);
                    Assert.AreNotSame(old.DatabaseNames, DatabaseSqlExecutor.dtDatabaseName);
                }
            });
        }

        [TestMethod]
        public void S1B201_PostgreSql_NullGuardBaseline()
        {
            DataTable names = new DataTable();
            var previous = names;

            Assert.ThrowsExactly<InvalidOperationException>(() => PostgreSqlQueryEditorMetadataLoader.LoadTableAndViewNames(ref names, sql => null));
            Assert.AreSame(previous, names);
        }

        [TestMethod]
        public void S1B202_SqlServer_NullGuardBaseline()
        {
            var context = new SqlServerMetadataContext { databaseName = "S1B2_DB", dtSchema = new DataTable() };
            var options = new SqlServerQueryEditorMetadataLoadOptions { sortByColumnName = "Ordinal_Position;" };

            Assert.ThrowsExactly<InvalidOperationException>(() => new SqlServerQueryEditorMetadataLoader().Load(context, options, sql => null));
        }

        [TestMethod]
        public void S1B203_MySql_NullGuardBaseline()
        {
            var context = new MySqlMetadataContext
            {
                DatabaseName = "S1B2_DB",
                SchemaTable = new DataTable(),
                ExecuteQuery = sql => null
            };

            Assert.ThrowsExactly<InvalidOperationException>(() => MySqlQueryEditorMetadataLoader.LoadSchemaMetadata(context, new MySqlQueryEditorMetadataLoadOptions()));
            Assert.IsNull(context.ResultSchemaTable);
        }

        [TestMethod]
        public void S1B204_PostgreSql_ProductionEntryMustUseAtomicCore()
        {
            AssertProductionRoute("UpdateSchemaData_PostgreSql");
        }

        [TestMethod]
        public void S1B205_SqlServer_ProductionEntryMustUseAtomicCore()
        {
            AssertProductionRoute("UpdateSchemaData_SqlServer");
        }

        [TestMethod]
        public void S1B206_MySql_ProductionEntryMustUseAtomicCore()
        {
            AssertProductionRoute("UpdateSchemaData_MySql");
        }

        [TestMethod]
        public void S1B207_PostgreSql_LateNullPreservesOldBatch()
        {
            AssertLateFailure(DataSourceType.PostgreSql, 5, false);
        }

        [TestMethod]
        public void S1B208_SqlServer_LookupNullPreservesOldBatch()
        {
            AssertLateFailure(DataSourceType.SqlServer, 11, false);
        }

        [TestMethod]
        public void S1B209_MySql_LookupNullPreservesOldBatch()
        {
            AssertLateFailure(DataSourceType.MySql, 10, false);
        }

        [TestMethod]
        public void S1B210_PostgreSql_LateTimeoutPreservesOldBatch()
        {
            AssertLateFailure(DataSourceType.PostgreSql, 5, true);
        }

        [TestMethod]
        public void S1B211_SqlServer_LookupTimeoutPreservesOldBatch()
        {
            AssertLateFailure(DataSourceType.SqlServer, 11, true);
        }

        [TestMethod]
        public void S1B212_MySql_LookupTimeoutPreservesOldBatch()
        {
            AssertLateFailure(DataSourceType.MySql, 10, true);
        }

        [TestMethod]
        public void S1B213_PostgreSql_ValidEmptyBatchPublishes()
        {
            AssertEmptySuccess(DataSourceType.PostgreSql, 6, false);
        }

        //PG-IDX-B: the sixth query is a single, batched read of ordinary Index names.
        [TestMethod]
        [TestCategory("PGIDX")]
        public void PGIDX01_PostgreSqlIndexesLoadAsOneAtomicMetadataBatch()
        {
            WithOldBatch(DataSourceType.PostgreSql, old =>
            {
                var calls = 0;
                var indexes = new DataTable();

                indexes.Columns.Add("DbName");
                indexes.Columns.Add("IndexName");
                indexes.Rows.Add("sales", "ix_pgidx_demo");
                indexes.Rows.Add("sales", "IX_pgidx_demo");
                indexes.Rows.Add("Sales", "Index \"A\"");
                indexes.Rows.Add("finance", "ix_pgidx_demo");

                RunAtomic(DataSourceType.PostgreSql, sql =>
                {
                    AssertOldBatch(old);

                    calls++;

                    if (calls != 6)
                    {
                        return new DataTable();
                    }

                    Assert.IsTrue(Regex.IsMatch(sql, @"(?i:\brelkind\s*)=\s*'i'"), "Collect ordinary physical Indexes, not partitioned parent Indexes.");
                    Assert.IsFalse(sql.Contains("'I'"), "Partitioned parent Indexes are intentionally out of scope.");
                    Assert.IsTrue(sql.IndexOf("pg_class", StringComparison.OrdinalIgnoreCase) >= 0);
                    Assert.IsTrue(sql.IndexOf("pg_namespace", StringComparison.OrdinalIgnoreCase) >= 0);

                    var excludedSchemas = Regex.Match(sql, @"(?is:\bnspname\s+NOT\s+IN\s*\(([^)]*)\))");

                    Assert.IsTrue(excludedSchemas.Success && excludedSchemas.Groups[1].Value.Contains("'pg_catalog'") && excludedSchemas.Groups[1].Value.Contains("'information_schema'"), "Do not collect system schema indexes.");
                    return indexes.Copy();
                });

                Assert.AreEqual(6, calls, "Exactly one Index query must extend the existing five-query PostgreSQL batch.");
                Assert.AreNotSame(old.Schema, DatabaseSqlExecutor.dtSchema);
                Assert.AreEqual(indexes.Rows.Count, DatabaseSqlExecutor.dtSchema.Rows.Count, "One selectable schema row per Index.");
                Assert.AreEqual(0, DatabaseSqlExecutor.dtTableAndViews.Rows.Count, "Index names must not enter Table/View lookup.");

                foreach (DataRow expected in indexes.Rows)
                {
                    var scope = Convert.ToString(expected["DbName"]);
                    var name = Convert.ToString(expected["IndexName"]);
                    var count = string.Equals(scope, "sales", StringComparison.Ordinal) ? 2 : 1;
                    var matches = 0;

                    foreach (DataRow actual in DatabaseSqlExecutor.dtSchema.Rows)
                    {
                        if (string.Equals(Convert.ToString(actual["SchemaNode"]), scope, StringComparison.Ordinal) &&
                            string.Equals(Convert.ToString(actual["SchemaName"]), name, StringComparison.Ordinal))
                        {
                            matches++;
                            Assert.AreEqual("S1B2_TestConnection", Convert.ToString(actual["SchemaObject"]));
                            Assert.AreEqual("Indexes" + MyGlobal.Separator + "(" + count + ")", Convert.ToString(actual["SchemaType"]));
                        }
                    }

                    Assert.AreEqual(1, matches, "Exact schema/index identity: " + scope + "." + name);

                    foreach (DataRow keyword in MyGlobal.dtAutoCompleteForAll.Rows)
                    {
                        Assert.IsFalse(string.Equals(Convert.ToString(keyword["ObjectName"]), name, StringComparison.OrdinalIgnoreCase), "Index names are not new Query Editor AutoComplete candidates.");
                    }
                }
            });
        }

        [TestMethod]
        [TestCategory("PGIDX")]
        [DataRow(false)]
        [DataRow(true)]
        public void PGIDX02_IndexQueryFailurePreservesTheEntirePreviouslyPublishedBatch(bool timeout)
        {
            //Keep the existing fifth-query S1B207/S1B210 cases as independent regression guards.
            AssertLateFailure(DataSourceType.PostgreSql, 6, timeout);
        }

        //PG-PROC-B: one additional catalog query only on versions supporting native Procedures.
        [TestMethod]
        [TestCategory("PGPROC")]
        [DataRow("<11", 6)]
        [DataRow(">=11", 7)]
        public void PGPROC01_ProceduresAreVersionGatedAndPublishedInTheSameBatch(string version, int expectedCalls)
        {
            WithOldBatch(DataSourceType.PostgreSql, old =>
            {
                var calls = 0;
                var procedureQueries = 0;
                var procedures = new DataTable();

                procedures.Columns.Add("DbName");
                procedures.Columns.Add("ProcedureName");
                procedures.Columns.Add("IdentityArguments");
                procedures.Rows.Add("sales", "jq_pgproc_demo", "");
                procedures.Rows.Add("sales", "jq_pgproc_demo", "IN value integer");
                procedures.Rows.Add("Sales", "jq_pgproc_demo", "IN value integer");
                procedures.Rows.Add("finance", "Run(Work)", "IN x text");

                RunAtomic(DataSourceType.PostgreSql, sql =>
                {
                    AssertOldBatch(old);

                    calls++;

                    if (!Regex.IsMatch(sql, @"(?i:\bprokind\s*)=\s*'p'"))
                    {
                        return new DataTable();
                    }

                    procedureQueries++;

                    Assert.IsTrue(sql.IndexOf("pg_proc", StringComparison.OrdinalIgnoreCase) >= 0);
                    Assert.IsTrue(sql.IndexOf("pg_namespace", StringComparison.OrdinalIgnoreCase) >= 0);
                    Assert.IsTrue(sql.IndexOf("pg_get_function_identity_arguments", StringComparison.OrdinalIgnoreCase) >= 0);

                    var excluded = Regex.Match(sql, @"(?is:\bnspname\s+NOT\s+IN\s*\(([^)]*)\))");

                    Assert.IsTrue(excluded.Success && excluded.Groups[1].Value.Contains("'pg_catalog'") && excluded.Groups[1].Value.Contains("'information_schema'"));
                    return procedures.Copy();
                });

                Assert.AreEqual(expectedCalls, calls);
                Assert.AreEqual(version == ">=11" ? 1 : 0, procedureQueries);
                Assert.AreNotSame(old.Schema, DatabaseSqlExecutor.dtSchema);
                Assert.AreNotSame(old.Names, DatabaseSqlExecutor.dtTableAndViews);
                Assert.AreNotSame(old.AutoComplete, MyGlobal.dtAutoCompleteForAll);

                if (version != ">=11")
                {
                    Assert.AreEqual(0, DatabaseSqlExecutor.dtSchema.Rows.Count);
                    return;
                }

                Assert.AreEqual(procedures.Rows.Count, DatabaseSqlExecutor.dtSchema.Rows.Count);
                Assert.AreEqual(0, DatabaseSqlExecutor.dtTableAndViews.Rows.Count);
                Assert.IsTrue(SharedSchemaMetadataSnapshotPolicy.TryCapture(DatabaseSqlExecutor.dtSchema, DataSourceType.PostgreSql, true, 1, out var snapshot));

                using (snapshot.Table)
                {
                    CollectionAssert.Contains(snapshot.HiddenColumns, "PostgreSqlMetadataProcedureName");
                    CollectionAssert.Contains(snapshot.HiddenColumns, "PostgreSqlMetadataProcedureIdentityArguments");

                    foreach (DataRow expected in procedures.Rows)
                    {
                        var scope = Convert.ToString(expected["DbName"]);
                        var name = Convert.ToString(expected["ProcedureName"]);
                        var arguments = Convert.ToString(expected["IdentityArguments"]);
                        var matches = 0;

                        foreach (DataRow actual in snapshot.Table.Rows)
                        {
                            if (!string.Equals(Convert.ToString(actual["SchemaNode"]), scope, StringComparison.Ordinal)
                                || !string.Equals(Convert.ToString(actual["SchemaName"]), name + "(" + arguments + ")", StringComparison.Ordinal))
                            {
                                continue;
                            }

                            matches++;

                            var count = string.Equals(scope, "sales", StringComparison.Ordinal) ? 2 : 1;

                            Assert.AreEqual("Procedures" + MyGlobal.Separator + "(" + count + ")", Convert.ToString(actual["SchemaType"]));
                            Assert.AreEqual("S1B2_TestConnection", Convert.ToString(actual["SchemaObject"]));
                            Assert.AreEqual(name, Convert.ToString(actual["PostgreSqlMetadataProcedureName"]));
                            Assert.AreEqual(arguments, Convert.ToString(actual["PostgreSqlMetadataProcedureIdentityArguments"]));
                            Assert.IsFalse(actual.IsNull("PostgreSqlMetadataProcedureIdentityArguments"), "An empty signature is not an unknown signature.");
                        }

                        Assert.AreEqual(1, matches, "Every overload must retain its complete catalog identity.");

                        foreach (DataRow keyword in MyGlobal.dtAutoCompleteForAll.Rows)
                        {
                            Assert.IsFalse(string.Equals(Convert.ToString(keyword["ObjectName"]), name, StringComparison.OrdinalIgnoreCase), "Procedure names are not new Query Editor AutoComplete candidates.");
                        }
                    }
                }
            }, version);
        }

        [TestMethod]
        [TestCategory("PGPROC")]
        public void PGPROC01_NoProceduresIsAValidCompleteModernBatch()
        {
            WithOldBatch(DataSourceType.PostgreSql, old =>
            {
                var calls = 0;

                RunAtomic(DataSourceType.PostgreSql, sql =>
                {
                    AssertOldBatch(old);

                    calls++;
                    return new DataTable();
                });

                Assert.AreEqual(7, calls);
                Assert.AreNotSame(old.Schema, DatabaseSqlExecutor.dtSchema);
                Assert.AreEqual(0, DatabaseSqlExecutor.dtSchema.Rows.Count);
            }, ">=11");
        }

        [TestMethod]
        [TestCategory("PGPROC")]
        [DataRow(false)]
        [DataRow(true)]
        public void PGPROC02_ProcedureQueryFailurePreservesTheEntirePreviouslyPublishedBatch(bool timeout)
        {
            AssertLateFailure(DataSourceType.PostgreSql, 7, timeout, ">=11");
        }


        //MY-IDX-B: a single scoped Index catalog batch, published with every existing candidate.
        [TestMethod]
        [TestCategory("MYIDX")]
        public void MYIDX01_MySqlIndexesPublishOnceWithExactRawTableIdentity()
        {
            WithOldBatch(DataSourceType.MySql, old =>
            {
                const string database = "S1B2_TestDatabase";
                const string rawTable = "MySqlMetadataIndexTableName";
                const string rawIndex = "MySqlMetadataIndexName";

                var calls = 0;
                var indexQueries = 0;

                using (var indexes = new DataTable())
                {
                    foreach (var column in new[] { "DbName", "TableName", "IndexName", "IndexType" })
                    {
                        indexes.Columns.Add(column);
                    }

                    indexes.Rows.Add(database, "customers", "ix_customer", "BTREE");
                    indexes.Rows.Add(database, "customers", "ix_customer", "BTREE"); //Composite catalog rows: one object.
                    indexes.Rows.Add(database, "orders", "ix_customer", "BTREE");
                    indexes.Rows.Add(database, "Order Items", "ix on date", "BTREE");
                    indexes.Rows.Add(database, "customers", "PRIMARY", "BTREE");
                    indexes.Rows.Add(database, "customers", "ix_fulltext", "FULLTEXT");
                    indexes.Rows.Add("other_db", "customers", "ix_other", "BTREE");

                    RunAtomic(DataSourceType.MySql, sql =>
                    {
                        AssertOldBatch(old);

                        calls++;

                        if (!IsMySqlIndexCatalogQuery(sql))
                        {
                            return new DataTable();
                        }

                        indexQueries++;

                        Assert.IsTrue(sql.IndexOf("Table_Schema", StringComparison.OrdinalIgnoreCase) >= 0);
                        Assert.IsTrue(sql.IndexOf("Table_Name", StringComparison.OrdinalIgnoreCase) >= 0);
                        Assert.IsTrue(sql.IndexOf("Index_Name", StringComparison.OrdinalIgnoreCase) >= 0);
                        Assert.IsTrue(sql.IndexOf("WHERE", StringComparison.OrdinalIgnoreCase) >= 0, "Limit the catalog query to the selected database.");

                        return indexes.Copy();
                    });

                    Assert.AreEqual(10, calls, "No per-table Index query.");
                    Assert.AreEqual(1, indexQueries);
                    Assert.AreNotSame(old.Schema, DatabaseSqlExecutor.dtSchema);
                    Assert.AreNotSame(old.Names, DatabaseSqlExecutor.dtTableAndViews);
                    Assert.AreNotSame(old.DatabaseNames, DatabaseSqlExecutor.dtDatabaseName);
                    Assert.AreNotSame(old.AutoComplete, MyGlobal.dtAutoCompleteForAll);
                    Assert.AreEqual(3, DatabaseSqlExecutor.dtSchema.Rows.Count, "Only named secondary B-tree Indexes in the selected database.");
                    Assert.AreEqual(0, DatabaseSqlExecutor.dtTableAndViews.Rows.Count);

                    foreach (DataRow keyword in MyGlobal.dtAutoCompleteForAll.Rows)
                    {
                        var name = Convert.ToString(keyword["ObjectName"]);

                        Assert.IsFalse(string.Equals(name, "ix_customer", StringComparison.OrdinalIgnoreCase)
                                       || string.Equals(name, "ix on date", StringComparison.OrdinalIgnoreCase),
                                       "Index names must not enter AutoComplete; unrelated built-in keywords are permitted.");
                    }

                    Assert.IsTrue(SharedSchemaMetadataSnapshotPolicy.TryCapture(DatabaseSqlExecutor.dtSchema, DataSourceType.MySql, true, 1, out var snapshot));

                    using (snapshot.Table)
                    {
                        CollectionAssert.Contains(snapshot.HiddenColumns, rawTable);
                        CollectionAssert.Contains(snapshot.HiddenColumns, rawIndex);

                        foreach (var expected in new[] { (Table: "customers", Index: "ix_customer"), (Table: "orders", Index: "ix_customer"), (Table: "Order Items", Index: "ix on date") })
                        {
                            var matches = 0;

                            foreach (DataRow row in snapshot.Table.Rows)
                            {
                                if (!string.Equals(Convert.ToString(row[rawTable]), expected.Table, StringComparison.Ordinal)
                                    || !string.Equals(Convert.ToString(row[rawIndex]), expected.Index, StringComparison.Ordinal))
                                {
                                    continue;
                                }

                                matches++;

                                Assert.AreEqual(database, Convert.ToString(row["SchemaNode"]));
                                Assert.AreEqual("S1B2_TestConnection", Convert.ToString(row["SchemaObject"]));
                                Assert.AreEqual("Indexes" + MyGlobal.Separator + "(3)", Convert.ToString(row["SchemaType"]));
                                Assert.AreEqual(expected.Index + " on " + expected.Table, Convert.ToString(row["SchemaName"]));
                            }

                            Assert.AreEqual(1, matches, "Exact table and index, never just the Index name.");
                        }
                    }
                }
            });
        }

        [TestMethod]
        [TestCategory("MYIDX")]
        [DataRow(false)]
        [DataRow(true)]
        public void MYIDX02_IndexCatalogFailurePreservesTheEntirePreviouslyPublishedBatch(bool timeout)
        {
            WithOldBatch(DataSourceType.MySql, old =>
            {
                var indexQueries = 0;
                Exception error = null;

                try
                {
                    RunAtomic(DataSourceType.MySql, sql =>
                    {
                        AssertOldBatch(old);

                        if (!IsMySqlIndexCatalogQuery(sql))
                        {
                            return new DataTable();
                        }

                        indexQueries++;

                        if (timeout)
                        {
                            throw new TimeoutException("Injected MY-IDX catalog timeout");
                        }

                        return null;
                    });
                }
                catch (Exception ex)
                {
                    error = ex;
                }

                Assert.AreEqual(1, indexQueries, "The injected failure must be reached through the production atomic loader.");
                Assert.IsNotNull(error);
                Assert.IsInstanceOfType(error, timeout ? typeof(TimeoutException) : typeof(InvalidOperationException));

                AssertOldBatch(old);
            });
        }

        private static bool IsMySqlIndexCatalogQuery(string sql)
        {
            return Regex.IsMatch(sql ?? string.Empty, @"\bFROM\s+Information_Schema\.Statistics\b", RegexOptions.IgnoreCase);
        }

        [TestMethod]
        public void S1B214_SqlServer_ValidEmptyBatchPublishes()
        {
            AssertEmptySuccess(DataSourceType.SqlServer, 11, true);
        }

        [TestMethod]
        public void S1B215_MySql_ValidEmptyBatchPublishes()
        {
            AssertEmptySuccess(DataSourceType.MySql, 10, true);
        }
    }
}
