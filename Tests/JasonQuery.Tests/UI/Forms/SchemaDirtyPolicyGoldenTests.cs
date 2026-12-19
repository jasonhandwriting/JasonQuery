using JasonQuery.Core.Database.Connection;
using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System.Reflection;

namespace JasonQuery.Tests.UI.Forms
{
    /// <summary>
    /// F2-C2: minimal schema-dirty lifecycle for acknowledged structural DDL.
    /// No database or WinForms UI is accessed by these contract tests.
    /// RED is expected until the C2 implementation is installed.
    /// </summary>
    [TestClass]
    [TestCategory("F2C2")]
    public sealed class SchemaDirtyPolicyGoldenTests
    {
        private const string PolicyTypeName = "JasonQuery.Core.Database.Execution.SchemaDirtyPolicy";
        private const string ClassifierTypeName = "JasonQuery.Core.Database.Execution.SchemaChangeDdlClassifier";

        private sealed class Decision
        {
            public bool IsDirty { get; set; }
            public bool ShouldRefresh { get; set; }
        }

        private static Decision Evaluate(bool alreadyDirty, bool verifiedStructuralDdl, bool transactionClosed, bool refreshSucceeded)
        {
            var type = typeof(QueryForm).Assembly.GetType(PolicyTypeName, false);

            Assert.IsNotNull(type, "F2C2_EXPECT_RED: missing " + PolicyTypeName);

            var method = type.GetMethod
            (
                "Evaluate",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(bool), typeof(bool), typeof(bool), typeof(bool) },
                null
            );

            Assert.IsNotNull(method, "F2C2_EXPECT_RED: missing Evaluate(bool alreadyDirty, bool verifiedStructuralDdl, bool transactionClosed, bool refreshSucceeded).");

            var result = method.Invoke(null, new object[] { alreadyDirty, verifiedStructuralDdl, transactionClosed, refreshSucceeded });

            Assert.IsNotNull(result);

            var dirty = result.GetType().GetProperty("IsDirty", BindingFlags.Public | BindingFlags.Instance);
            var refresh = result.GetType().GetProperty("ShouldRefresh", BindingFlags.Public | BindingFlags.Instance);

            Assert.IsNotNull(dirty, "The decision must have an IsDirty property.");
            Assert.IsNotNull(refresh, "The decision must have a ShouldRefresh property.");
            Assert.AreEqual(typeof(bool), dirty.PropertyType);
            Assert.AreEqual(typeof(bool), refresh.PropertyType);

            return new Decision
            {
                IsDirty = (bool)dirty.GetValue(result),
                ShouldRefresh = (bool)refresh.GetValue(result)
            };
        }

        private static void Expect(bool alreadyDirty, bool verifiedStructuralDdl, bool transactionClosed, bool refreshSucceeded, bool expectedDirty, bool expectedRefresh)
        {
            var actual = Evaluate(alreadyDirty, verifiedStructuralDdl, transactionClosed, refreshSucceeded);

            Assert.AreEqual(expectedDirty, actual.IsDirty, "Schema dirty state mismatch.");
            Assert.AreEqual(expectedRefresh, actual.ShouldRefresh, "Metadata refresh request mismatch.");
        }

        private static bool IsStructuralDdl(string sql)
        {
            var type = typeof(QueryForm).Assembly.GetType(ClassifierTypeName, false);

            Assert.IsNotNull(type, "F2C2_EXPECT_RED: missing " + ClassifierTypeName);

            var method = type.GetMethod
            (
                "IsStructuralDdl",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(string) },
                null
            );

            Assert.IsNotNull(method, "F2C2_EXPECT_RED: missing IsStructuralDdl(string statementSql).");
            return (bool)method.Invoke(null, new object[] { sql });
        }

        [TestMethod]
        public void D201_NoSchemaChangeDoesNotRequestRefresh()
        {
            Expect(false, false, false, false, false, false);
        }

        [TestMethod]
        public void D202_VerifiedDdlBeforeTransactionCloseKeepsDirty()
        {
            Expect(false, true, false, false, true, false);
        }

        [TestMethod]
        public void D203_VerifiedDdlWithImplicitCommitRequestsRefresh()
        {
            Expect(false, true, true, false, true, true);
        }

        [TestMethod]
        public void D204_CommitAfterEarlierDdlRequestsRefresh()
        {
            Expect(true, false, true, false, true, true);
        }

        [TestMethod]
        public void D205_ConfirmedRollbackMaySuppressReloadOnlyWhenSafe()
        {
            //F2-C2-F3A supersedes the old unconditional Rollback -> Refresh expectation.
            //Original Evaluate() remains conservative when suppression cannot be justified.
            var afterDdl = Evaluate(false, true, false, false);

            Assert.IsTrue(afterDdl.IsDirty);
            Assert.IsFalse(afterDdl.ShouldRefresh);

            var policy = typeof(QueryForm).Assembly.GetType(PolicyTypeName, false);

            Assert.IsNotNull(policy);

            var method = policy.GetMethod
            (
                "ShouldSkipMetadataReloadForConfirmedRollback",
                BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static,
                null,
                new[]
                {
                    typeof(JasonQuery.Core.Database.Connection.DataSourceType),
                    typeof(string), typeof(bool), typeof(bool),
                    typeof(bool), typeof(bool), typeof(bool)
                },
                null
            );

            Assert.IsNotNull(method, "F2C2F3A_EXPECT_RED: rollback-specific policy is missing.");

            var canSkip = (bool)method.Invoke
            (
                null,
                new object[]
                {
                    JasonQuery.Core.Database.Connection.DataSourceType.PostgreSql,
                    "ROLLBACK", true, afterDdl.IsDirty, true, true, false
                }
            );

            Assert.IsTrue(canSkip, "Confirmed same-scope Rollback with trusted baseline must avoid unnecessary Reload.");

            //If the F3 guard fails, the original policy still requires a safe refresh.
            var conservativeFallback = Evaluate(afterDdl.IsDirty, false, true, false);

            Assert.IsTrue(conservativeFallback.IsDirty);
            Assert.IsTrue(conservativeFallback.ShouldRefresh);
        }

        [TestMethod]
        public void D206_UnresolvedTransactionMustNotRefresh()
        {
            Expect(true, false, false, false, true, false);
        }

        [TestMethod]
        public void D207_SuccessfulMetadataReloadClearsDirty()
        {
            Expect(true, false, true, true, false, false);
        }

        [TestMethod]
        public void D208_FailedOrSkippedReloadPreservesDirty()
        {
            Expect(true, false, true, false, true, true);
        }

        [TestMethod]
        public void D209_CommitWithoutEarlierStructuralChangeDoesNotRefresh()
        {
            Expect(false, false, true, false, false, false);
        }

        [TestMethod]
        public void D210_CompletedUnrelatedStatementDoesNotClearExistingDirty()
        {
            var afterDdl = Evaluate(false, true, false, false);

            Assert.IsTrue(afterDdl.IsDirty);
            Assert.IsFalse(afterDdl.ShouldRefresh);

            var afterDml = Evaluate(afterDdl.IsDirty, false, false, false);

            Assert.IsTrue(afterDml.IsDirty);
            Assert.IsFalse(afterDml.ShouldRefresh);

            var afterCommit = Evaluate(afterDml.IsDirty, false, true, false);

            Assert.IsTrue(afterCommit.ShouldRefresh);
        }

        [TestMethod]
        public void D211_TableAndViewStructureDdlAreRecognized()
        {
            foreach (var sql in new[] { "CREATE TABLE jq98_demo (id int)", "ALTER TABLE \"public\".\"Demo\" ADD COLUMN \"new_c\" int", "DROP TABLE jq98_demo", "CREATE VIEW jq98_view AS SELECT 1 AS x", "ALTER VIEW dbo.jq98_view AS SELECT 2 AS x", "DROP VIEW jq98_view" })
            {
                Assert.IsTrue(IsStructuralDdl(sql), "Expected schema-changing DDL: " + sql);
            }
        }

        [TestMethod]
        public void D212_CommentDmlAndQuotedKeywordsAreNotStructuralDdl()
        {
            foreach (var sql in new[] { "COMMENT ON COLUMN t.c IS 'new comment'", "SELECT 'ALTER TABLE demo ADD COLUMN x int' AS sample", "UPDATE demo SET note = 'DROP TABLE demo'", "COMMIT", "ROLLBACK", "-- DROP TABLE fake\r\nSELECT 1" })
            {
                Assert.IsFalse(IsStructuralDdl(sql), "Not schema-changing DDL: " + sql);
            }
        }

        [TestMethod]
        [DataRow("CREATE INDEX ix_demo ON demo (id)")]
        [DataRow("CREATE UNIQUE INDEX ix_demo ON demo (id)")]
        [DataRow("CREATE CLUSTERED INDEX IX_Standalone ON dbo.demo (id)")]
        [DataRow("CREATE NONCLUSTERED INDEX ix_demo ON dbo.demo (id)")]
        [DataRow("CREATE UNIQUE CLUSTERED INDEX ix_demo ON dbo.demo (id)")]
        [DataRow("CREATE UNIQUE NONCLUSTERED INDEX ix_demo ON dbo.demo (id)")]
        [DataRow("CREATE BITMAP INDEX ix_demo ON demo (id)")]
        [DataRow("CREATE INDEX CONCURRENTLY ix_demo ON public.demo (id)")]
        [DataRow("DROP INDEX public.ix_demo")]
        [DataRow("DROP INDEX ix_demo ON dbo.demo")]
        [DataRow("DROP INDEX ix_demo ON demo")]
        [DataRow("  -- index change\r\nCrEaTe /* index kind */ NoNcLuStErEd\r\nInDeX ix_demo ON dbo.demo (id);")]
        public void V19B01_IndexDdlRequestsRefreshAfterConfirmedTransactionClose(string sql)
        {
            Assert.IsTrue(IsStructuralDdl(sql), "V19: expected structural Index DDL: " + sql);

            var afterDdl = Evaluate(false, true, false, false);

            Assert.IsTrue(afterDdl.IsDirty);
            Assert.IsFalse(afterDdl.ShouldRefresh, "V19: pending transaction must not trigger a reload.");

            Expect(afterDdl.IsDirty, false, true, false, true, true);
            Expect(afterDdl.IsDirty, false, true, true, false, false);
        }

        //PG-PROC-B: extend only PostgreSQL structural DDL, preserving the existing receipt/dirty lifecycle.
        private static bool IsProviderStructuralDdl(string sql, DataSourceType source)
        {
            var type = typeof(QueryForm).Assembly.GetType(ClassifierTypeName, false);

            Assert.IsNotNull(type);

            var method = type.GetMethod
            (
                "IsStructuralDdl",
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                new[] { typeof(string), typeof(DataSourceType) },
                null
            );

            Assert.IsNotNull(method, "PGPROC_EXPECT_RED: provider-aware structural DDL recognition is required.");
            return (bool)method.Invoke(null, new object[] { sql, source });
        }

        [TestMethod]
        [TestCategory("PGPROC")]
        [DataRow("CREATE PROCEDURE public.jq_demo() LANGUAGE sql AS $$ SELECT 1 $$")]
        [DataRow("CREATE OR REPLACE PROCEDURE public.jq_demo(IN x integer) LANGUAGE sql AS $$ SELECT x $$")]
        [DataRow("ALTER PROCEDURE public.jq_demo(integer) RENAME TO jq_demo_new")]
        [DataRow("  -- procedure change\r\nDROP /* overload */ PROCEDURE IF EXISTS public.jq_demo(integer)")]
        public void PGPROC08_ProcedureDdlUsesExistingVerifiedDirtyAndTransactionLifecycle(string sql)
        {
            Assert.IsTrue(IsProviderStructuralDdl(sql, DataSourceType.PostgreSql));

            var afterDdl = Evaluate(false, true, false, false);

            Assert.IsTrue(afterDdl.IsDirty);
            Assert.IsFalse(afterDdl.ShouldRefresh, "A pending transaction must not publish Procedure changes.");

            Expect(afterDdl.IsDirty, false, true, false, true, true);
            Expect(afterDdl.IsDirty, false, true, true, false, false);
        }

        [TestMethod]
        [TestCategory("PGPROC")]
        public void PGPROC08_CallQuotedKeywordsAndOtherProvidersDoNotWidenProcedureTracking()
        {
            foreach (var sql in new[] { "CALL public.jq_demo()", "SELECT 'DROP PROCEDURE public.jq_demo()'", "-- CREATE PROCEDURE fake()\r\nSELECT 1", "CREATE FUNCTION public.jq_demo() RETURNS integer LANGUAGE sql AS $$ SELECT 1 $$" })
            {
                Assert.IsFalse(IsProviderStructuralDdl(sql, DataSourceType.PostgreSql), sql);
            }

            foreach (var source in new[] { DataSourceType.Oracle, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                Assert.IsFalse(IsProviderStructuralDdl("CREATE PROCEDURE jq_demo", source));
                Assert.IsTrue(IsProviderStructuralDdl("CREATE TABLE jq_demo (id int)", source));
            }
        }


        //MY-IDX-B: retain the existing verified completion and dirty lifecycle, not an Index-specific coordinator.
        [TestMethod]
        [TestCategory("MYIDX")]
        [DataRow("CREATE INDEX ix_demo ON demo (id)")]
        [DataRow("CREATE UNIQUE INDEX ux_demo ON demo (id)")]
        [DataRow("DROP INDEX ix_demo ON demo")]
        [DataRow("ALTER TABLE demo ADD INDEX ix_demo (id)")]
        [DataRow("ALTER TABLE demo DROP INDEX ix_demo")]
        [DataRow("ALTER TABLE demo RENAME INDEX ix_demo TO ix_new")]
        public void MYIDX08_IndexDdlUsesExistingDirtyAndVerifiedCompletionLifecycle(string sql)
        {
            Assert.IsTrue(IsProviderStructuralDdl(sql, DataSourceType.MySql), sql);

            var afterDdl = Evaluate(false, true, false, false);

            Assert.IsTrue(afterDdl.IsDirty);
            Assert.IsFalse(afterDdl.ShouldRefresh, "Do not infer a completion receipt from DDL intent.");

            Expect(afterDdl.IsDirty, false, true, false, true, true);
            Expect(afterDdl.IsDirty, false, true, true, false, false);
        }

        [TestMethod]
        [DataRow("SELECT 'CREATE INDEX ix_demo ON demo (id)' AS sample")]
        [DataRow("UPDATE demo SET note = 'DROP INDEX ix_demo'")]
        [DataRow("-- CREATE CLUSTERED INDEX ix_demo ON dbo.demo (id)\r\nSELECT 1")]
        [DataRow("/* DROP INDEX ix_demo */ SELECT 1")]
        [DataRow("SELECT [CREATE INDEX] FROM dbo.demo")]
        [DataRow("-- DROP INDEX ix_demo")]
        public void V19B02_IndexKeywordsOutsideExecutableDdlDoNotMarkSchemaDirty(string sql)
        {
            Assert.IsFalse(IsStructuralDdl(sql), "V19: non-DDL text must not mark schema dirty: " + sql);

            Expect(false, false, true, false, false, false);
        }
    }
}
