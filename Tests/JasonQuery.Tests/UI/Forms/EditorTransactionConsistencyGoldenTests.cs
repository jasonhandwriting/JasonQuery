using JasonQuery.Core.Database.Transactions;
using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    [TestClass]
    [TestCategory("F2C2F1")]
    public sealed class EditorTransactionConsistencyGoldenTests
    {
        private static string Classify(string sql)
        {
            var assembly = typeof(QueryForm).Assembly;
            var type = assembly.GetType("JasonQuery.Core.Database.Execution.EditorTransactionCommandPolicy", false);

            Assert.IsNotNull(type, "F2C2F1_EXPECT_RED: missing transaction-control classifier.");

            var method = type.GetMethod("Classify", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method, "Missing Classify(string).");

            var value = method.Invoke(null, new object[] { sql });

            Assert.IsNotNull(value);
            return value.ToString();
        }

        private static string ReadSource(params string[] parts)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var dir = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && dir != null; depth++)
                {
                    var file = Path.Combine(dir.FullName, Path.Combine(parts));

                    if (File.Exists(file))
                    {
                        return File.ReadAllText(file);
                    }

                    dir = dir.Parent;
                }
            }

            Assert.Fail("Source not found in solution working tree: " + Path.Combine(parts));
            return string.Empty;
        }

        private static string Reader(string name)
        {
            return ReadSource("JasonQuery", "Database", "Providers", "Readers", name);
        }

        private static string ExtractEditorBody(string source)
        {
            var begin = source.IndexOf("public void ExecuteNonQuery(object sqlQuery)", StringComparison.Ordinal);
            var end = source.IndexOf("public int ExecuteSingleNonQueryOnVerifiedConnection(", begin >= 0 ? begin : 0, StringComparison.Ordinal);

            Assert.IsTrue(begin >= 0 && end > begin, "Cannot locate protected Editor ExecuteNonQuery range.");
            return source.Substring(begin, end - begin);
        }

        private static void VerifyReaderRouting(string file)
        {
            var source = Reader(file);
            var editor = ExtractEditorBody(source);
            var call = "ExecuteEditorManagedNonQueryStatement(";

            Assert.AreEqual(2, System.Text.RegularExpressions.Regex.Matches(editor, System.Text.RegularExpressions.Regex.Escape(call)).Count, "Both single-statement and batch Editor paths must use the same transaction-aware dispatch.");
            Assert.DoesNotContain("affectedRows = _command.ExecuteNonQuery();", editor, "Direct SQL execution must not bypass transaction-aware Editor dispatch.");
        }

        private static void VerifyManagedTransaction(string file)
        {
            var source = Reader(file);
            var start = source.IndexOf("private int ExecuteEditorManagedNonQueryStatement(", StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing Reader transaction-aware dispatch.");

            var end = source.IndexOf("public string GetResultString(", start, StringComparison.Ordinal);

            Assert.IsTrue(end > start, "Cannot isolate Reader transaction-aware dispatch.");

            var method = source.Substring(start, end - start);

            Assert.Contains("transaction.Commit();", method);
            Assert.Contains("transaction.Rollback();", method);
            Assert.Contains("_command.Transaction = _transaction;", method);
            Assert.Contains("throw new InvalidOperationException", method);
            Assert.Contains("_transaction = null;", method);
        }

        [TestMethod]
        public void F101_CommitCommandsAreRecognized()
        {
            Assert.AreEqual("Commit", Classify("commit;"));
            Assert.AreEqual("Commit", Classify("COMMIT TRANSACTION"));
            Assert.AreEqual("Commit", Classify("COMMIT WORK;"));
        }

        [TestMethod]
        public void F102_RollbackCommandsAreRecognized()
        {
            Assert.AreEqual("Rollback", Classify("rollback;"));
            Assert.AreEqual("Rollback", Classify("ROLLBACK TRANSACTION;"));
            Assert.AreEqual("Rollback", Classify("ROLLBACK WORK"));
        }

        [TestMethod]
        public void F103_SavepointRollbackMustNotEndManagedTransaction()
        {
            Assert.AreEqual("None", Classify("ROLLBACK TO SAVEPOINT s1"));
            Assert.AreEqual("None", Classify("ROLLBACK TRANSACTION SavePoint1"));
        }

        [TestMethod]
        public void F104_QuotedAndCommentedKeywordsAreNotTransactionCommands()
        {
            Assert.AreEqual("None", Classify("SELECT 'COMMIT'"));
            Assert.AreEqual("None", Classify("-- COMMIT"));
            Assert.AreEqual("None", Classify("/* ROLLBACK */ SELECT 1"));
        }

        [TestMethod]
        public void F105_MultiStatementTextCannotMasqueradeAsOneCommit()
        {
            Assert.AreEqual("None", Classify("COMMIT; DROP TABLE t"));
            Assert.AreEqual("None", Classify("ROLLBACK; DELETE FROM t"));
        }

        [TestMethod]
        public void F106_EmptyOrOtherStatementIsNotTransactionCompletion()
        {
            Assert.AreEqual("None", Classify(null));
            Assert.AreEqual("None", Classify(""));
            Assert.AreEqual("None", Classify("ALTER TABLE t ADD c INT"));
        }

        [TestMethod]
        public void F107_PostgreSqlBothEditorPathsUseManagedDispatch()
        {
            VerifyReaderRouting("PostgreSqlReader.cs");
        }

        [TestMethod]
        public void F108_SqlServerBothEditorPathsUseManagedDispatch()
        {
            VerifyReaderRouting("SqlServerReader.cs");
        }

        [TestMethod]
        public void F109_PostgreSqlDispatchOwnsCommitRollbackAndEnlistsCommands()
        {
            VerifyManagedTransaction("PostgreSqlReader.cs");
        }

        [TestMethod]
        public void F110_SqlServerDispatchOwnsCommitRollbackAndEnlistsCommands()
        {
            VerifyManagedTransaction("SqlServerReader.cs");
        }

        private static string[] SplitSqlServerEditorTransaction(string sql)
        {
            var assembly = typeof(QueryForm).Assembly;
            var type = assembly.GetType("JasonQuery.Database.Providers.Readers.SqlServerEditorTransactionSplitter", false);

            Assert.IsNotNull(type, "F2C2F2_EXPECT_RED: SQL Server Editor trailing transaction splitter is missing.");

            var method = type.GetMethod("Split", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method);

            return (string[])method.Invoke(null, new object[] { sql });
        }

        [TestMethod]
        public void F111_SqlServerEditorSeparatesDdlAndManagedCommit()
        {
            const string sql = "ALTER TABLE [dbo].[f2c2_probe] ADD [col1] int NULL;\r\nCOMMIT;";

            var parts = SplitSqlServerEditorTransaction(sql);

            Assert.AreEqual(2, parts.Length);
            Assert.AreEqual("ALTER TABLE [dbo].[f2c2_probe] ADD [col1] int NULL;", parts[0].Trim());
            Assert.AreEqual("COMMIT;", parts[1].Trim());
        }

        [TestMethod]
        public void F112_QueryFormMustNotReenablePendingAfterCompletion()
        {
            var source = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");

            var start = source.IndexOf
            (
                "var cancelledNonQueryHandled =",
                StringComparison.Ordinal
            );

            var end = source.IndexOf
            (
                "ResetLockingQueryExecutionState();",
                start >= 0 ? start : 0,
                StringComparison.Ordinal
            );

            Assert.IsTrue(start >= 0 && end > start);

            var completionSection = source.Substring(start, end - start);

            Assert.DoesNotContain
            (
                "TransferValueToMainForm(\"UpdateCommitRollbackButton`\");",
                completionSection,
                "The legacy completion handler must not reenable Pending."
            );
        }

        [TestMethod]
        public void F113_SqlServerEditorSplitterIgnoresQuotedSemicolons()
        {
            const string sql = "UPDATE [dbo].[t] SET [note] = 'COMMIT; not a command';\r\nROLLBACK;";

            var parts = SplitSqlServerEditorTransaction(sql);

            Assert.AreEqual(2, parts.Length);
            Assert.Contains("'COMMIT; not a command'", parts[0]);
            Assert.AreEqual("ROLLBACK;", parts[1].Trim());
        }

        [TestMethod]
        public void F114_SqlServerEditorSplitterRejectsNestedTransactionBatch()
        {
            const string sql = "BEGIN TRANSACTION; ALTER TABLE [dbo].[t] ADD [id2] int; COMMIT;";

            try
            {
                SplitSqlServerEditorTransaction(sql);

                Assert.Fail("An embedded BEGIN TRANSACTION must not be sent as a managed batch.");
            }
            catch (TargetInvocationException ex)
            {
                Assert.IsInstanceOfType(ex.InnerException, typeof(InvalidOperationException));
            }
        }

        //M2-B2. Inspect only the explicit completion paths. Editor SQL and savepoints have separate contracts.
        private static string M2Section(string source, string begin, string end)
        {
            var start = source.IndexOf(begin, StringComparison.Ordinal);
            var stop = start < 0 ? -1 : source.IndexOf(end, start + begin.Length, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0 && stop > start, "Cannot isolate " + begin + " through " + end);

            var body = source.Substring(start, stop - start);

            return Regex.Replace(Regex.Replace(body, @"//[^\r\n]*", string.Empty), @"\s+", string.Empty);
        }

        private static string M2Member(string source, string signature)
        {
            var start = source.IndexOf(signature, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "M2-B2: missing " + signature);

            var boundary = new Regex(@"(?m)^[ \t]*(?:public|protected|private|internal)\s+").Match(source, start + signature.Length);
            var member = source.Substring(start, (boundary.Success ? boundary.Index : source.Length) - start);

            return Regex.Replace(Regex.Replace(member, @"//[^\r\n]*", string.Empty), @"\s+", string.Empty);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow("OracleReader")]
        [DataRow("PostgreSqlReader")]
        [DataRow("SqlServerReader")]
        [DataRow("MySqlReader")]
        public void M2B206_ReaderUsesExistingManagedTransactionOnly(string name)
        {
            var source = Reader(name + ".cs");
            var type = typeof(QueryForm).Assembly.GetType("JasonQuery.Database.Providers.Readers." + name);

            Assert.IsNotNull(type, name);

            var method = type.GetMethod("ExecuteVerifiedTransaction", BindingFlags.NonPublic | BindingFlags.Instance,
                                        null, new[] { typeof(DatabaseTransactionActionKind) }, null);

            Assert.IsNotNull(method, "M2-C2: missing verified transaction entry in " + name);
            Assert.AreEqual(typeof(DatabaseTransactionExecutionResult), method.ReturnType);

            var body = M2Member(source, "internal DatabaseTransactionExecutionResult ExecuteVerifiedTransaction(");

            Assert.IsTrue(body.Contains("connection=_conn;") && body.Contains("transaction=_transaction;"), name);
            Assert.AreEqual(1, Regex.Matches(body, @"DatabaseTransactionActionCoordinator\.ExecuteManagedTransaction\(actionKind,connection,transaction,").Count, name);
            Assert.IsFalse(Regex.IsMatch(body, @"EnsureConnectionOpen|TryEnsureTransactionOpen|ConnectTo\(|\.Open\(|BeginTransaction\(|Disconnect\(|\b(?:Commit|Rollback)\(|ExecuteNonQuery\(|CurrentOpenConnectionId|\.Message[!=]=|TX_CLOSED"), name);
            Assert.IsTrue(body.Contains("ReferenceEquals(_transaction,transaction)") && body.Contains("_transaction=null;"), name + " must detach only the captured transaction.");
        }

        private static void AssertVerifiedRoute(string body, string reader, string label)
        {
            var pattern = @"DatabaseTransactionActionHelper\.ExecuteVerified\(actionKind," + Regex.Escape(reader)
                          + @",(?<s>\w+)=>\k<s>\.GetState\(\),(?<t>\w+)=>\k<t>\.ExecuteVerifiedTransaction\(actionKind\),(?<d>\w+)=>\k<d>\.Disconnect\(\)\)";

            Assert.AreEqual(1, Regex.Matches(body, pattern).Count, "M2-C3: expected one verified route for " + label);
            Assert.IsFalse(Regex.IsMatch(body, @"Try(?:Commit|Rollback)AndDisconnect|\.(?:Commit|Rollback)\(|EnsureConnectionOpen|BeginTransaction\("), label);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow("Oracle")]
        [DataRow("PostgreSql")]
        [DataRow("SqlServer")]
        [DataRow("MySql")]
        public void M2B207_QueryFormForwardsTheChosenActionToItsReader(string provider)
        {
            var source = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var routes = M2Member(source, "private DatabaseTransactionActionResult ExecuteTransactionAction(");

            AssertVerifiedRoute(M2ProviderCase(routes, provider), "MyGlobal." + provider + "Reader", "QueryForm " + provider);
        }

        private static string M2ProviderCase(string routes, string provider)
        {
            var start = routes.IndexOf("caseDataSourceType." + provider + ":", StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing provider branch for " + provider);

            var next = routes.IndexOf("caseDataSourceType.", start + 1, StringComparison.Ordinal);
            var end = next >= 0 ? next : routes.IndexOf("default:", start, StringComparison.Ordinal);

            Assert.IsTrue(end > start, "Cannot isolate " + provider);

            return routes.Substring(start, end - start);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow("Oracle")]
        [DataRow("PostgreSql")]
        [DataRow("SqlServer")]
        [DataRow("MySql")]
        public void M2B208_BrowserUsesVerifiedRouteIncludingSqlServer(string provider)
        {
            var source = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.TableEdit.cs");
            var dispatch = M2Member(source, "private void CompleteBrowserTransaction(");

            if (provider == "SqlServer")
            {
                var sql = M2Member(source, "private void CompleteSqlServerBrowserTransaction(");

                Assert.IsTrue(sql.Contains("varreader=MyGlobal.SqlServerReader;"));
                Assert.IsTrue(dispatch.Contains("CompleteSqlServerBrowserTransaction(actionKind);"));
                Assert.IsFalse(sql.Contains("CurrentOpenConnectionId"), "A revoked DML receipt alone cannot block explicit transaction completion.");

                AssertVerifiedRoute(sql, "reader", "SQL Server Browser");

                Assert.IsTrue(sql.Contains("PublishBrowserTransactionResult(result);"));
                return;
            }

            var routes = M2Member(source, "private DatabaseTransactionActionResult ExecuteNonSqlServerBrowserTransactionAction(");

            Assert.IsTrue(dispatch.Contains("TransactionRecoveryState.Current.Execute(actionKind,()=>ExecuteNonSqlServerBrowserTransactionAction(actionKind));"));
            Assert.IsTrue(dispatch.Contains("PublishBrowserTransactionResult(result);"));

            AssertVerifiedRoute(M2ProviderCase(routes, provider), "MyGlobal." + provider + "Reader", "Browser " + provider);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow("Commit")]
        [DataRow("Rollback")]
        public void M2B209_OnlyExplicitRecoveryConsentCanBypassFailedClose(string action)
        {
            var source = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var close = M2Section(source, "if (MyGlobal.GlobalTemp.StartsWith(\"CloseQueryFormAndCheckCommit`", "else if (MyGlobal.InfoFromMDIForm.StartsWith(\"TransferSelectSQL`");
            var branch = M2Section(close, "case\"" + action.ToUpperInvariant() + "\":", "break;");

            Assert.IsTrue(branch.Contains("varresult2=ExecuteAndApplyTransactionAction(DatabaseTransactionActionKind." + action + ");"));
            Assert.IsTrue(Regex.IsMatch(branch, @"if\(!result2\.ShouldClearPendingState&&!result2\.TryConfirmRecoveryClose\(ConfirmTransactionRecoveryClose\)\)\{CancelCloseAfterTransactionFailure\(\);return;\}"), "M2-C4: decline or ineligible failure must cancel the close request.");
            Assert.IsFalse(Regex.IsMatch(branch, @"ExecuteCommitRollback|SetPendingTransactionStatus\(false\)|\.Disconnect\(|\.(?:Commit|Rollback)\("));
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        public void M2B210_RecoveryPromptDefaultsToNoAndHasNoTransactionSideEffects()
        {
            var source = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var prompt = M2Member(source, "bool ConfirmTransactionRecoveryClose(");

            Assert.IsTrue(prompt.Contains("MessageBoxButtons.YesNo,") && prompt.Contains("MessageBoxDefaultButton.Button2"));
            Assert.IsTrue(prompt.Contains("==DialogResult.Yes"));
            Assert.IsFalse(Regex.IsMatch(prompt, @"ExecuteCommitRollback|SetPendingTransactionStatus|ExecuteAndApplyTransactionAction|\.Disconnect\(|\.(?:Commit|Rollback)\(|\.Close\("));
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow("QueryForm.cs", "private void ApplyTransactionActionResult(")]
        [DataRow("SchemaBrowserForm.TableEdit.cs", "private void PublishBrowserTransactionResult(")]
        public void M2B211_RecoveryIsReportedWithoutPublishingCompletion(string file, string signature)
        {
            var source = ReadSource("JasonQuery", "UI", "Forms", file);
            var body = M2Member(source, signature);
            var recovery = body.IndexOf("if(result.RequiresRecovery){", StringComparison.Ordinal);
            var guard = body.IndexOf("result.ShouldClearPendingState", StringComparison.Ordinal);
            var receipt = body.IndexOf("ExecuteCommitRollback`", StringComparison.Ordinal);

            Assert.IsTrue(recovery >= 0 && guard > recovery && receipt > guard, "M2-C4: separate recovery from normal completion in " + file);

            var branch = body.Substring(recovery, guard - recovery);

            Assert.IsTrue(branch.Contains("return;"), "Recovery must stop normal completion.");
            Assert.IsTrue(Regex.IsMatch(branch, @"MessageBox\.Show\(|UpdateMessage\(|ReportTransactionRecovery\("), "Report uncertainty without publishing success.");
            Assert.IsFalse(Regex.IsMatch(branch, @"TryConfirmRecoveryClose|MarkTransactionAsCompleted|ExecuteCommitRollback|SetPendingTransactionStatus|\.Disconnect\(|\.(?:Commit|Rollback)\("));
        }

        //M2-G-A1. Keep eligibility distinct from Pending and the existing completion receipts.
        private const string GAState = "TransactionRecoveryState.Current";

        private static string GAForm(string file, string signature)
        {
            return M2Member(ReadSource("JasonQuery", "UI", "Forms", file), signature);
        }

        private static void GARequireEarlyStop(string body, string boundary, string label)
        {
            var next = body.IndexOf(boundary, StringComparison.Ordinal);

            Assert.IsTrue(next >= 0, "M2GA: missing boundary " + label + ": " + boundary);

            var gate = Regex.Match(body.Substring(0, next), @"if\(TransactionRecoveryState\.Current\.IsRequired\)\{[^{}]*?(?:return(?:[^;{}]*)?;|throw[^;{}]*;)\}");

            Assert.IsTrue(gate.Success, "M2GA_EXPECT_RED: " + label + " must stop for Recovery before " + boundary);
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("QueryForm.cs", "private DatabaseTransactionActionResult ExecuteAndApplyTransactionAction(", "ExecuteTransactionAction(actionKind)")]
        [DataRow("SchemaBrowserForm.TableEdit.cs", "private void CompleteBrowserTransaction(", "ExecuteNonSqlServerBrowserTransactionAction(actionKind)")]
        [DataRow("SchemaBrowserForm.TableEdit.cs", "private void CompleteSqlServerBrowserTransaction(", "DatabaseTransactionActionHelper.ExecuteVerified(")]
        public void M2GA105_AllExplicitUiRoutesUseTheSameRecoveryGateBeforeDispatch(string file, string signature, string dispatch)
        {
            var body = GAForm(file, signature);

            Assert.IsTrue(body.Contains(GAState + ".Execute(actionKind,()=>" + dispatch), "M2GA_EXPECT_RED: the actual dispatch must be inside the shared eligibility gate: " + signature);
            //No new completion event or alternate provider route is introduced; existing M2B207/208/211 still apply.
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("QueryForm.cs", "private void ApplyCommitRollbackButtonState(", "btnCommit.Enabled=")]
        [DataRow("SchemaBrowserForm.TableEdit.ButtonStatus.cs", "private void SetCommitRollbackButtonsEnabled(", "btnCommitData.Enabled=")]
        public void M2GA106_CommonButtonStateCannotReenableCommandsWhileRecoveryIsRequired(string file, string signature, string firstAssignment)
        {
            var body = GAForm(file, signature);
            var gate = body.IndexOf(GAState + ".IsRequired", StringComparison.Ordinal);
            var assignment = body.IndexOf(firstAssignment, StringComparison.Ordinal);

            Assert.IsTrue(gate >= 0 && assignment > gate, "M2GA_EXPECT_RED: derive availability from Recovery before setting buttons.");
            Assert.IsTrue(body.Contains("enabled&&!" + GAState + ".IsRequired") || body.Contains("enabled=!" + GAState + ".IsRequired&&enabled") || body.Contains("if(" + GAState + ".IsRequired){enabled=false;}"), "A Recovery state must force disabled, not merely be read.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        public void M2GA107_NewBrowserAndPostgreSqlErrorCannotBypassCommonButtonEligibility()
        {
            var load = GAForm("SchemaBrowserForm.cs", "private void InitializeBrowser(");

            Assert.IsTrue
            (
                load.Contains("SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet)")
                || (
                       load.Contains("btnCommitData.Enabled=AppConfigHelper.IsNotCommitYet&&!" + GAState + ".IsRequired;")
                       && load.Contains("btnRollbackData.Enabled=AppConfigHelper.IsNotCommitYet&&!" + GAState + ".IsRequired;")
                   ), "M2GA_EXPECT_RED: a newly opened Browser cannot restore Commit/Rollback eligibility."
            );

            var query = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");

            Assert.IsFalse(Regex.IsMatch(query, @"\bbtnRollback\.Enabled\s*=\s*true\s*;"), "A PostgreSQL error must not directly enable Rollback during Recovery.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        public void M2GA108_AlreadyRequiredRecoveryGoesDirectlyToCloseConsentWithoutTransactionRetry()
        {
            var query = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var close = M2Section(query, "if (MyGlobal.GlobalTemp.StartsWith(\"CloseQueryFormAndCheckCommit`", "else if (MyGlobal.InfoFromMDIForm.StartsWith(\"TransferSelectSQL`");
            var gate = close.IndexOf("if(" + GAState + ".IsRequired", StringComparison.Ordinal);
            var dialog = close.IndexOf("newCommitRollbackDialog()", StringComparison.Ordinal);

            Assert.IsTrue(gate >= 0 && dialog > gate, "M2GA_EXPECT_RED: Recovery consent must be considered before the ordinary Pending dialog, even when Pending is false.");

            var branch = close.Substring(gate, dialog - gate);

            Assert.IsTrue(branch.Contains(GAState + ".TryConfirmClose(ConfirmTransactionRecoveryClose)"));
            Assert.Contains("CancelCloseAfterTransactionFailure();return;", branch);
            Assert.Contains("MyGlobal.CommitRollbackCheck=RecoveryCloseApproved;", branch);
            Assert.IsFalse(Regex.IsMatch(branch, @"ExecuteAndApplyTransactionAction\(|\.Disconnect\(|\.Commit\(|\.Rollback\(|SetPendingTransactionStatus\("));
            Assert.IsTrue(branch.Contains("elseif(") || branch.Contains("return;"), "An accepted Recovery consent must not fall through to Commit/Rollback.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        public void M2GA109_RecoveryCleanupIsAfterAllLocalCloseChecks()
        {
            var main = GAForm("MainForm.cs", "private bool BeforeCloseApplication(");
            var browserCancel = main.IndexOf("if(!TryConfirmApplicationBrowserClose()){returnfalse;}", StringComparison.Ordinal);
            var backup = main.IndexOf("varcanClose=AppConfigHelper.IsBackupFile?TryPersistDirtyEditorBackupsBeforeClose():CloseTabBeforeCloseApplication();", StringComparison.Ordinal);
            var cleanup = main.IndexOf("if(canClose){ReleaseRecoveryConnectionBeforeExit();}", StringComparison.Ordinal);

            Assert.IsTrue(browserCancel >= 0 && backup > browserCancel && cleanup > backup);
            Assert.Contains("finally{MyGlobal.CommitRollbackCheck=-1;_isClosingApplication=false;}", main);
            Assert.IsFalse(Regex.IsMatch(main, @"TransactionRecoveryState\.Current\.(?:Clear|Reset|Release)\("), "Local cancellation must never reset the Recovery state.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("QueryForm.QueryExecutionConnection.cs", "private bool TryPrepareQueryExecutionReader(", "switch(_currentSourceType)")]
        [DataRow("SchemaBrowserForm.TableEdit.cs", "private void ApplyEdit(", "varisSqlServer=")]
        [DataRow("SchemaBrowserForm.TableEdit.Binary.cs", "private CellEditorBinaryUpdateResult ExecuteCellEditorBinaryUpdate(", "ExecuteBinaryFileUpdate(")]
        [DataRow("SchemaBrowserForm.TableDataQuery.cs", "private bool TryAuthorizeBrowserDataEdit(", "if(!IsSqlServer)")]
        [DataRow("SchemaBrowserForm.cs", "private void RefreshData(", "form.Show();")]
        [DataRow("MainForm.SharedSchemaExplorerPreview.cs", "private void RefreshSharedSchemaExplorerMetadataCore(", "varscopeBefore=")]
        [DataRow("MainForm.cs", "private bool LoadConnectionForm(", "newConnectionForm()")]
        [DataRow("MainForm.cs", "private void mnuOpenConnection_Click(", "switch(_currentSourceType)")]
        [DataRow("MainForm.cs", "private void mnuCloseConnection_Click(", "MyGlobal.GlobalTemp=temp;")]
        [DataRow("MainForm.cs", "internal bool CanProcessDatabaseSwitchRequest(", "varpages=")]
        [DataRow("MainForm.cs", "private void tmrPendingTransactionIdleCheck_Tick(", "PendingTransactionReminderPolicy.Evaluate(")]
        public void M2GA110_RemoteOrRecoveryConflictingUiActionStopsBeforeItsExistingBoundary(string file, string signature, string boundary)
        {
            GARequireEarlyStop(GAForm(file, signature), boundary, signature);
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        public void M2GA111_ConnectionAndMetadataGuardsDoNotDependOnPendingOrPhysicalConnectionState()
        {
            var guard = M2Member(ReadSource("JasonQuery", "Core", "Database", "Connection", "DatabaseConnectionGuard.cs"), "public static bool TryEnsureOpen(");

            GARequireEarlyStop(guard, "varstate=getState();", "connection probe/reconnect");

            var executor = M2Member(ReadSource("JasonQuery", "Core", "Database", "Execution", "DatabaseSqlExecutor.cs"), "public static void ExecuteQueryToDataTable(");

            GARequireEarlyStop(executor, "switch(GetEffectiveDataSourceType())", "shared metadata dispatch");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("OracleReader.cs")]
        [DataRow("PostgreSqlReader.cs")]
        [DataRow("SqlServerReader.cs")]
        [DataRow("MySqlReader.cs")]
        public void M2GA112_DirectConnectCannotReplaceTheOriginalRecoverySession(string file)
        {
            var connect = M2Member(Reader(file), "public string ConnectTo(");

            GARequireEarlyStop(connect, "_conn=new", file + " ConnectTo");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [TestCategory("LRS4B")]
        public void M2GA113_OnlyMdiCompletionCanClearPendingOrRefreshF7()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var receipt = M2Section(main, "else if (newValue.StartsWith(\"ExecuteCommitRollback`", "else if (newValue.StartsWith(\"UpdateCommitRollbackButton`");

            GARequireEarlyStop(receipt, "SetPendingTransactionStatus(false);", "MDI completion");

            Assert.IsTrue(receipt.Contains("BroadcastCommitRollbackButtonState(false);RefreshF7MetadataAfterTransactionClosed("));
            Assert.AreEqual(1, Regex.Matches(receipt, @"RefreshF7MetadataAfterTransactionClosed\(").Count);
            Assert.IsFalse(main.Contains("MyGlobal.GlobalExecuteCommitRollback"), "LRS4B_EXPECT_RED: an obsolete Modal receipt must not remain another completion route.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        public void M2GA114_QueuedEditorCompletionAndErrorCannotClearPendingOrImplicitlyRollback()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var success = M2Section(main, "else if (newValue.StartsWith(\"ExecuteCommitRollback", "else if (newValue.StartsWith(\"UpdateCommitRollbackButton");

            GARequireEarlyStop(success, "SetPendingTransactionStatus(false);", "MDI completion");

            var pending = M2Section(main, "else if (newValue.StartsWith(\"UpdateCommitRollbackButton", "else if (newValue.StartsWith(\"DisconnectAfterQueryOnly");

            GARequireEarlyStop(pending, "SetPendingTransactionStatus(true);", "late Pending broadcast");

            var query = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var error = M2Section(query, "else if (MyGlobal.InfoFromMDIForm.StartsWith(\"DisconnectAfterExecuteError", "else if (MyGlobal.InfoFromMDIForm.StartsWith(\"UpdateSchemaInformation");

            GARequireEarlyStop(error, "AppConfigHelper.IsNotCommitYet=false;", "late PostgreSQL Auto Rollback");

            var disconnect = M2Section(query, "else if (MyGlobal.InfoFromMDIForm.StartsWith(\"DisconnectAfterQueryOnly", "else if (MyGlobal.InfoFromMDIForm.StartsWith(\"DisconnectAfterExecuteError");

            GARequireEarlyStop(disconnect, "AppConfigHelper.IsNotCommitYet=false;", "late query-only disconnect");
        }

        private static object GANewEditorRecoveryState()
        {
            var type = typeof(QueryForm).Assembly.GetType("JasonQuery.Core.Database.Transactions.TransactionRecoveryState");

            Assert.IsNotNull(type, "M2GA_EXPECT_RED: missing Recovery state.");
            return Activator.CreateInstance(type, true);
        }

        private static bool GAEditorRecoveryRequired(object state)
        {
            var property = state.GetType().GetProperty("IsRequired", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.IsNotNull(property);
            return (bool)property.GetValue(state);
        }

        private static MethodInfo GAEditorDispatch()
        {
            var type = typeof(QueryForm).Assembly.GetType("JasonQuery.Core.Database.Execution.EditorTransactionCommandPolicy");

            Assert.IsNotNull(type);

            var method = type.GetMethod("ExecuteWithRecovery", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);

            Assert.IsNotNull(method, "M2GA_EXPECT_RED: typed outcome must be captured at the actual Editor dispatch, not inferred from history or generic error text.");
            return method.MakeGenericMethod(typeof(int));
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("COMMIT", true)]
        [DataRow("ROLLBACK WORK;", true)]
        [DataRow("ROLLBACK TO SAVEPOINT s1", false)]
        [DataRow("SAVEPOINT s1", false)]
        [DataRow("UPDATE t SET n = 1", false)]
        [DataRow("SELECT 'COMMIT'", false)]
        public void M2GA115_EditorDispatchFailureLatchesOnlyExplicitFullTransactionCommands(string statement, bool required)
        {
            var state = GANewEditorRecoveryState();
            var execute = GAEditorDispatch();
            var calls = 0;
            var failure = new InvalidOperationException("provider failure");
            Func<int> dispatch = () => { calls++; throw failure; };

            try
            {
                execute.Invoke(null, new object[] { statement, state, dispatch });

                Assert.Fail("The provider error must not be reported as success.");
            }
            catch (TargetInvocationException ex)
            {
                Assert.AreSame(failure, ex.InnerException, "Preserve the original provider exception.");
            }

            Assert.AreEqual(1, calls);
            Assert.AreEqual(required, GAEditorRecoveryRequired(state));
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        public void M2GA116_EditorNormalReturnAndLatchedRejectionAreDistinct()
        {
            var state = GANewEditorRecoveryState();
            var execute = GAEditorDispatch();
            var calls = 0;
            Func<int> dispatch = () => { calls++; return 7; };

            Assert.AreEqual(7, (int)execute.Invoke(null, new object[] { "COMMIT", state, dispatch }));
            Assert.IsFalse(GAEditorRecoveryRequired(state));

            var observe = state.GetType().GetMethod("Observe", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.IsNotNull(observe);

            observe.Invoke(state, new object[] { DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown });

            foreach (var statement in new[] { "COMMIT", "ROLLBACK", "SELECT 1", "UPDATE t SET n=1" })
            {
                try
                {
                    execute.Invoke(null, new object[] { statement, state, dispatch });

                    Assert.Fail("A latched Editor must not dispatch: " + statement);
                }
                catch (TargetInvocationException ex)
                {
                    Assert.IsInstanceOfType(ex.InnerException, typeof(InvalidOperationException));
                }
            }

            Assert.AreEqual(1, calls);
            Assert.IsTrue(GAEditorRecoveryRequired(state));
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("OracleReader.cs")]
        [DataRow("MySqlReader.cs")]
        public void M2GA117_RawEditorSingleAndBatchDispatchCaptureRecoveryAtActualStatement(string file)
        {
            var editor = ExtractEditorBody(Reader(file));
            var calls = Regex.Matches(editor, @"EditorTransactionCommandPolicy\.ExecuteWithRecovery\s*\(");

            Assert.IsTrue(calls.Count >= 2, "M2GA_EXPECT_RED: both raw single and batch statement calls need the same typed failure boundary.");

            foreach (var statement in new[] { "scriptText", "sqlExecuted" })
            {
                Assert.IsTrue(Regex.IsMatch(editor, @"ExecuteWithRecovery\s*\(\s*" + statement + @"\s*,\s*TransactionRecoveryState\.Current"), "Use the actual parsed statement and shared state, not the entire batch or an error message: " + statement);
            }
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("PostgreSqlReader.cs")]
        [DataRow("SqlServerReader.cs")]
        public void M2GA118_ManagedEditorCapturesUnavailableAndUnknownBeforeErrorCleanup(string file)
        {
            var body = M2Member(Reader(file), "private int ExecuteEditorManagedNonQueryStatement(");

            Assert.Contains(GAState + ".Observe(DatabaseTransactionExecutionOutcome.TransactionUnavailable)", body);
            Assert.Contains("EditorTransactionCommandPolicy.ExecuteWithRecovery(statementSql," + GAState, body, "Capture the actual managed Commit/Rollback failure; do not label later detach or disposal failures Unknown.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("OracleReader.cs", "public int ExecuteSingleNonQueryOnVerifiedConnection(", "if(expectedConnectionId==Guid.Empty")]
        [DataRow("PostgreSqlReader.cs", "private int ExecuteGuidedDdlOnVerifiedConnection(", "if(expectedConnectionId==Guid.Empty")]
        [DataRow("SqlServerReader.cs", "private int ExecuteVerifiedF7DdlOnConnection(", "if(expectedConnectionId==Guid.Empty")]
        [DataRow("MySqlReader.cs", "private int ExecuteVerifiedF7DdlOnConnection(", "if(expectedConnectionId==Guid.Empty")]
        [DataRow("SqlServerReader.cs", "private bool IsVerifiedBrowserConnectionCurrent(", "if(expectedConnectionId==Guid.Empty")]
        public void M2GA119_AnExistingVerifiedReceiptCannotAuthorizeMoreRemoteWorkInRecovery(string file, string signature, string boundary)
        {
            GARequireEarlyStop(M2Member(Reader(file), signature), boundary, file + " " + signature);
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("QueryForm.cs", "ApplyCommitRollbackButtonState(false);")]
        [DataRow("SchemaBrowserForm.cs", "SetCommitRollbackButtonsEnabled(false);")]
        public void M2GA120_ExistingTabTimerRefreshesEligibilityEvenForModalRecovery(string file, string disable)
        {
            var timer = GAForm(file, "private void tmrMother2Child_Tick(");
            var gate = timer.IndexOf("if(" + GAState + ".IsRequired)", StringComparison.Ordinal);

            Assert.IsTrue(gate >= 0 && timer.IndexOf(disable, gate, StringComparison.Ordinal) > gate, "M2GA_EXPECT_RED: these existing tabs also need to see the shared state, without manufacturing a completion broadcast.");

            var branch = Regex.Match(timer, @"if\(TransactionRecoveryState\.Current\.IsRequired\)\{[^{}]*\}");

            Assert.IsTrue(branch.Success && branch.Value.Contains(disable));
            Assert.IsFalse(Regex.IsMatch(branch.Value, @"return;|ExecuteCommitRollback|SetPendingTransactionStatus|\.Disconnect\("), "Do not stop the existing local Save/Close message pump or publish completion.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        public void M2GA121_MainAutomaticDisconnectRoutesCannotEndRecoverySession()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var query = M2Section(main, "else if (newValue.StartsWith(\"DisconnectAfterQueryOnly", "else if (newValue.StartsWith(\"DisconnectAfterExecuteError");

            GARequireEarlyStop(query, "DisconnectDatabase();", "late automatic query disconnect");

            var error = M2Section(main, "else if (newValue.StartsWith(\"DisconnectAfterExecuteError", "else if (newValue.StartsWith(\"ReloadLocalization");

            GARequireEarlyStop(error, "varsbInfo=", "late PostgreSQL automatic rollback broadcast");
        }

        //M3-B: defer only the remote F7 reload; retain the existing transaction lifecycle.
        //These source contracts intentionally fail on the M2 baseline. No DB or WinForms instance is created.
        private static string M3NewMember(string file, string signature)
        {
            var source = ReadSource("JasonQuery", "UI", "Forms", file);

            Assert.IsTrue(source.Contains(signature), "M3B_EXPECT_RED: missing the deferred application-close boundary: " + signature);
            return M2Member(source, signature);
        }

        private static string M3DeferredCompletion()
        {
            return M3NewMember("MainForm.SchemaDirtyLifecycle.cs", "private void CompleteDeferredF7RefreshAfterApplicationClose(");
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B01_OnlyRequiredMetadataReloadIsDeferredDuringApplicationClose()
        {
            var body = GAForm("MainForm.SchemaDirtyLifecycle.cs", "private void RefreshF7MetadataAfterTransactionClosed(");
            var required = @"if\(decision\.ShouldRefresh\|\|_pendingF7AddColumnMetadataRefresh\)\{if\(_isClosingApplication\)\{DeferF7MetadataRefreshForApplicationClose\(currentScope\);return;\}RefreshSharedSchemaExplorerPreviewMetadata\(\);\}";

            Assert.IsTrue(Regex.IsMatch(body, required), "M3B_EXPECT_RED: defer only the actual required reload; normal transaction completion must still reload through the existing path.");
            Assert.AreEqual(1, Regex.Matches(body, @"RefreshSharedSchemaExplorerPreviewMetadata\(\)").Count);
            Assert.AreEqual(1, Regex.Matches(body, @"DeferF7MetadataRefreshForApplicationClose\(").Count);
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B02_RollbackOptimizationAndBaselineConsumptionPrecedeDeferral()
        {
            var body = GAForm("MainForm.SchemaDirtyLifecycle.cs", "private void RefreshF7MetadataAfterTransactionClosed(");
            var decision = body.IndexOf("varcanSkip=SchemaDirtyPolicy.ShouldSkipMetadataReloadForConfirmedRollback(", StringComparison.Ordinal);
            var consume = decision < 0 ? -1 : body.IndexOf("ResetF7RollbackBaseline();", decision, StringComparison.Ordinal);
            var skip = body.IndexOf("if(canSkip){", StringComparison.Ordinal);
            var refresh = body.IndexOf("vardecision=SchemaDirtyPolicy.Evaluate(", StringComparison.Ordinal);
            var defer = body.IndexOf("if(_isClosingApplication){", StringComparison.Ordinal);

            Assert.IsTrue(decision >= 0 && consume > decision && skip > consume && refresh > skip, "The existing trusted Rollback optimization and baseline consumption must remain intact.");

            var skipBranch = body.Substring(skip, refresh - skip);

            Assert.IsTrue(skipBranch.Contains("_pendingF7EditorSchemaDirty=false;") &&
                          skipBranch.Contains("_pendingF7EditorSchemaScope=string.Empty;") &&
                          skipBranch.Contains("_pendingF7AddColumnMetadataRefresh=false;") &&
                          skipBranch.Contains("return;"));

            Assert.IsTrue(defer > refresh, "M3B_EXPECT_RED: shutdown suppression must not bypass scope checks, baseline consumption or confirmed Rollback optimization.");
            Assert.IsFalse(body.Substring(0, refresh).Contains("_isClosingApplication"), "Do not suppress the transaction lifecycle before deciding whether a reload is required.");
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B03_ApplicationCloseEntriesShareResultHandlingAndKeepStartupExitSimple()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var connection = M2Member(main, "private bool LoadConnectionForm()");
            var window = M2Member(main, "protected override void WndProc(");
            var menu = M2Member(main, "private void mnuExit_Click(");

            Assert.IsTrue(connection.Contains("if(!_isFormLoadFinished||TryPrepareApplicationClose()){Close();}"), "M3B_EXPECT_RED: ConnectionForm startup must still exit directly; only the already-loaded case uses the common close result boundary.");

            //M3-F2 moves Windows Session Ending out of the interactive application-close contract.
            //M3F201-M3F207 protect that entry separately; the three normal entries still share one boundary.
            Assert.IsTrue(window.Contains("if(!TryPrepareApplicationClose()){return;}"));
            Assert.IsTrue(menu.Contains("if(TryPrepareApplicationClose()){Close();}"));

            foreach (var entry in new[] { connection, window, menu })
            {
                Assert.IsFalse(entry.Contains("BeforeCloseApplication()"), "No close entry may bypass deferred result handling.");
                Assert.IsFalse(entry.Contains("RefreshSharedSchemaExplorerPreviewMetadata()"), "Entry points do not own Metadata Reload.");
            }
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B04_ActualCloseDecisionAndExceptionDoNotAuthorizeReload()
        {
            var wrapper = M3NewMember("MainForm.cs", "private bool TryPrepareApplicationClose()");
            var original = GAForm("MainForm.cs", "private bool BeforeCloseApplication()");
            var expected = @"if\(_isClosingApplication\)\{returnfalse;\}varcanClose=true;try\{canClose=BeforeCloseApplication\(\);returncanClose;\}finally\{CompleteDeferredF7RefreshAfterApplicationClose\(canClose\);\}";

            Assert.IsTrue(Regex.IsMatch(wrapper, expected), "M3B_EXPECT_RED: only the outer close attempt handles the actual result after the existing close checks; an exception discards the deferred request, not authorizes DB work.");
            Assert.AreEqual(1, Regex.Matches(wrapper, @"BeforeCloseApplication\(\)").Count);
            Assert.IsTrue(original.Contains("finally{MyGlobal.CommitRollbackCheck=-1;_isClosingApplication=false;}"), "M2 close cancellation and flag cleanup must complete before replay is considered.");
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B05_DeferredRequestIsConsumedOnceBeforeAnyReplay()
        {
            var body = M3DeferredCompletion();
            var capture = body.IndexOf("varrequest=_deferredF7CloseRefresh;", StringComparison.Ordinal);
            var consume = body.IndexOf("_deferredF7CloseRefresh=null;", StringComparison.Ordinal);
            var stop = body.IndexOf("if(canClose||!request.HasValue", StringComparison.Ordinal);
            var reload = body.IndexOf("RefreshSharedSchemaExplorerPreviewMetadata();", StringComparison.Ordinal);

            Assert.IsTrue(capture >= 0 && consume > capture && stop > consume && reload > stop, "M3B_EXPECT_RED: consume the request once even when close succeeds or replay is ineligible.");
            Assert.IsTrue(Regex.IsMatch(body.Substring(stop, reload - stop), @"^if\(canClose\|\|!request\.HasValue[^{}]*\)\{return;\}"));
            Assert.AreEqual(1, Regex.Matches(body, @"RefreshSharedSchemaExplorerPreviewMetadata\(\)").Count);
            Assert.AreEqual(1, Regex.Matches(body, @"_deferredF7CloseRefresh=").Count);
            Assert.IsFalse(body.Contains("BeforeCloseApplication("), "No second close attempt to replay metadata.");
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B06_DeferredRefreshUsesExistingRecoveryPendingAndLogicalScopeGuards()
        {
            var defer = M3NewMember("MainForm.SchemaDirtyLifecycle.cs", "private void DeferF7MetadataRefreshForApplicationClose(");
            var complete = M3DeferredCompletion();

            Assert.IsTrue(Regex.IsMatch(defer, @"if\(string\.IsNullOrWhiteSpace\(currentScope\)\)\{return;\}"));
            Assert.IsTrue(defer.Contains("_deferredF7CloseRefresh=(currentScope,_sharedLeftPanelHostState.ConnectionRevision);"), "Capture only the existing logical database scope and connection revision, not a mutable tab or provider session.");

            var reload = complete.IndexOf("RefreshSharedSchemaExplorerPreviewMetadata();", StringComparison.Ordinal);

            Assert.IsTrue(reload > 0);

            var before = complete.Substring(0, reload);
            var lifecycleGate = Regex.Match(before, @"if\(canClose\|\|!request\.HasValue(?<guards>[^{}]*)\)\{return;\}");

            Assert.IsTrue(lifecycleGate.Success, "M3B_EXPECT_RED: guard before attempting replay.");

            foreach (var required in new[] { "_isClosingApplication", "IsDisposed", "Disposing", GAState + ".IsRequired", "AppConfigHelper.IsNotCommitYet", "!_hasLogicalWorkspaceConnection" })
            {
                Assert.IsTrue(lifecycleGate.Groups["guards"].Value.Contains("||" + required), "Replay eligibility must reject: " + required);
            }

            Assert.IsTrue(Regex.IsMatch(before, @"if\(!string\.Equals\(request\.Value\.Scope,GetSharedSchemaDatabaseScope\(\),StringComparison\.Ordinal\)\|\|request\.Value\.ConnectionRevision!=_sharedLeftPanelHostState\.ConnectionRevision\)\{return;\}"), "A deferred request cannot reload a different logical database/connection.");
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B07_SkippedOrFailedReloadPreservesDirtyState()
        {
            var defer = M3NewMember("MainForm.SchemaDirtyLifecycle.cs", "private void DeferF7MetadataRefreshForApplicationClose(");
            var complete = M3DeferredCompletion();
            var loader = GAForm("MainForm.SharedSchemaExplorerPreview.cs", "private void RefreshSharedSchemaExplorerMetadataCore(");
            var actualReload = complete.IndexOf("RefreshSharedSchemaExplorerPreviewMetadata();", StringComparison.Ordinal);

            Assert.IsTrue(actualReload > 0);
            Assert.IsTrue(Regex.IsMatch(complete.Substring(0, actualReload), @"if\(!_pendingF7EditorSchemaDirty&&!_pendingF7AddColumnMetadataRefresh\)\{return;\}"), "A refresh already satisfied by another legitimate load must not replay.");
            Assert.IsFalse(Regex.IsMatch(defer + complete, @"_pendingF7(?:EditorSchemaDirty|EditorSchemaScope|AddColumnMetadataRefresh)=(?!=)|ClearF7SchemaDirtyAfterSuccessfulReload\(|ResetF7RollbackBaseline\("), "Deferring, discarding or attempting replay is not metadata success.");
            Assert.IsTrue(loader.Contains("TryBindSharedSchemaExplorerMetadata(DatabaseSqlExecutor.dtSchema,_currentSourceType,true,true)"));
            Assert.IsTrue(loader.Contains("ClearF7SchemaDirtyAfterSuccessfulReload();"), "Use the existing success-only dirty-state clearing.");
        }

        [TestMethod]
        [TestCategory("M3B")]
        public void M3B08_ReplayDoesNotPublishTransactionCompletionOrCreateAnotherProviderRoute()
        {
            var complete = M3DeferredCompletion();
            var defer = M3NewMember("MainForm.SchemaDirtyLifecycle.cs", "private void DeferF7MetadataRefreshForApplicationClose(");
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var mdi = M2Section(main, "else if (newValue.StartsWith(\"ExecuteCommitRollback`\",", "else if (newValue.StartsWith(\"UpdateCommitRollbackButton`\",");

            Assert.IsFalse(Regex.IsMatch(complete + defer, @"RefreshF7MetadataAfterTransactionClosed\(|ExecuteCommitRollback|SetPendingTransactionStatus\(|BroadcastCommitRollbackButtonState\(|ExecuteAndApplyTransactionAction\(|\.(?:Commit|Rollback|Disconnect)\(|DatabaseSqlExecutor\.|BeginTransaction\(|TransactionRecoveryState\.Current\.(?:Clear|Reset)\("), "Replay is only F7 Metadata Reload, never a new transaction, receipt, recovery reset or provider route.");
            Assert.IsTrue(mdi.Contains("SetPendingTransactionStatus(false);BroadcastCommitRollbackButtonState(false);RefreshF7MetadataAfterTransactionClosed("), "Confirmed MDI transactions must still publish once through the existing lifecycle.");
            Assert.AreEqual(1, Regex.Matches(mdi, @"RefreshF7MetadataAfterTransactionClosed\(").Count);
        }

        //M3-F2: Windows asks whether it may end the session before it actually commits the close.
        //Keep the query read-only; ordinary application exit still owns interactive close work.
        private static string M3F2SessionEligibility()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");

            const string signature = "private bool CanAcceptWindowsSessionEnding(";

            Assert.IsTrue(main.Contains(signature), "M3F2_EXPECT_RED: missing read-only Windows Session Ending eligibility check.");
            return M2Member(main, signature);
        }

        [TestMethod]
        [TestCategory("M3F2")]
        public void M3F201_WindowsSessionQueryUsesFormClosingWithoutInteractiveClose()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var closing = M2Member(main, "private void MainForm_FormClosing(");

            Assert.IsTrue(Regex.IsMatch(closing, @"if\(e\.CloseReason==CloseReason\.WindowsShutDown&&!CanAcceptWindowsSessionEnding\(\)\)\{e\.Cancel=true;\}"), "M3F2_EXPECT_RED: WinForms must reject an ineligible Windows close query without closing the application.");
            Assert.IsFalse(closing.Contains("e.Cancel=false;"), "Never override cancellation already requested by another close participant.");
            Assert.IsFalse(main.Contains("SystemEvents.SessionEnding") || main.Contains("SystemEvents_SessionEnding"), "Retire the competing SystemEvents close route.");
            Assert.IsFalse(Regex.IsMatch(closing, @"TryPrepareApplicationClose\(|BeforeCloseApplication\(|\bClose\(|MessageBox\.|Application\.DoEvents\("), "The session query is not the normal interactive close flow.");
        }

        [TestMethod]
        [TestCategory("M3F2")]
        public void M3F202_PendingRecoveryOrInFlightWorkRejectsSessionQuery()
        {
            var gate = M3F2SessionEligibility();
            var guards = Regex.Matches(gate, @"if\((?<condition>[^{}]*)\)\{returnfalse;\}");
            var rejectingConditions = string.Empty;

            foreach (Match guard in guards)
            {
                rejectingConditions += "|" + guard.Groups["condition"].Value;
            }

            foreach (var required in new[]
            {
                "!_isFormLoadFinished", "_isClosingApplication", "_isClosingTabPages", "_isFileWatchCheckInProgress",
                "IsDisposed", "Disposing", "InvokeRequired", "_sharedSchemaPreviewBinding",
                "AppConfigHelper.IsNotCommitYet", GAState + ".IsRequired",
                "!string.IsNullOrEmpty(MyGlobal.GlobalTemp)", "!string.IsNullOrEmpty(MyGlobal.GlobalTemp2)",
                "!string.IsNullOrEmpty(MyGlobal.GlobalTemp3)", "!string.IsNullOrEmpty(MyGlobal.InfoFromMDIForm)"
            })
            {
                Assert.IsTrue(Regex.IsMatch(rejectingConditions, @"(?:\||\|\|)" + Regex.Escape(required) + @"(?=\||$)"), "M3F2: reject before allowing Windows shutdown: " + required);
            }
        }

        [TestMethod]
        [TestCategory("M3F2")]
        public void M3F203_EveryDirtyOrBusyQueryEditorBlocksRegardlessOfBackupSetting()
        {
            var gate = M3F2SessionEligibility();

            Assert.IsTrue(gate.Contains("foreach(TabPagepageintabControl1.TabPages)"), "Check every page, not only the active editor.");
            Assert.IsTrue(Regex.IsMatch(gate, @"if\(page\.ControlisQueryFormquery&&\(query\.IsEditorDirty\|\|!query\.CanProcessDatabaseSwitch\)\)\{returnfalse;\}"), "Dirty SQL, loading or active execution must reject the session query.");
            Assert.IsFalse(Regex.IsMatch(gate, @"IsBackupFile|TryPersistEditorBackup\(|CloseTabBeforeCloseApplication\("), "A backup setting is not permission to close or write during the Windows query.");

            var query = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");

            Assert.IsTrue(M2Member(query, "internal bool CanProcessDatabaseSwitch").Contains("CanProcessEditorTabClose&&!btnCancelQuery.Enabled"));
            Assert.IsTrue(M2Member(query, "internal bool CanProcessEditorTabClose").Contains("!_isBusy"));
        }

        [TestMethod]
        [TestCategory("M3F2")]
        public void M3F204_EverySchemaBrowserMustBeLocallySafeBeforeSessionQueryAllows()
        {
            var gate = M3F2SessionEligibility();
            var browser = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.cs");
            var existing = M2Member(browser, "internal bool CanProcessDatabaseSwitch");

            Assert.IsTrue(gate.Contains("foreach(TabPagepageintabControl1.TabPages)"));
            Assert.IsTrue(Regex.IsMatch(gate, @"if\(page\.ControlisSchemaBrowserFormbrowser&&!browser\.CanProcessDatabaseSwitch\)\{returnfalse;\}"), "Reuse the browser's existing local edit and in-flight work eligibility instead of opening a dialog.");

            foreach (var required in new[] { "!_isInEditMode", "!HasTableLocalEditsToPreserve()", "!_tableAppliedEditsAwaitingCompletion", "!_tableApplyLocked", "!_tableApplyRequiresReload", "!_isRefreshingTableData" })
            {
                Assert.IsTrue(existing.Contains(required), required);
            }
        }

        [TestMethod]
        [TestCategory("M3F2")]
        public void M3F205_SessionEligibilityAllowsCleanWorkspaceAndDoesNotMutateOrDispatchWork()
        {
            var gate = M3F2SessionEligibility();

            Assert.IsTrue(gate.Contains("returntrue;}"), "An idle clean workspace must be able to allow the Windows session query.");
            Assert.IsFalse(Regex.IsMatch(gate, @"TryPrepareApplicationClose\(|BeforeCloseApplication\(|TryConfirm(?:TabClose|RecoveryClose|Close)\(|TryPersist|Save\(|MessageBox\.|ShowDialog\(|Application\.DoEvents\(|JasonQueryRepository\.|ModernDatabaseRuntime|DatabaseSqlExecutor\.|ExecuteAndApplyTransactionAction\(|\.(?:Commit|Rollback|Disconnect|Dispose|Close)\(|RefreshSharedSchemaExplorer|HasPendingBrowserTransactionCompletionNotification\(|CanProcessDatabaseSwitchRequest\("), "Eligibility must not prompt, persist, start a runtime, mutate transaction state, refresh metadata, or invoke the message-pruning database-switch helper.");
            Assert.IsFalse(Regex.IsMatch(gate, @"(?:MyGlobal|AppConfigHelper)\.\w+=(?!=)|(?:MyGlobal|AppConfigHelper)\.\w+\+=|TransactionRecoveryState\.Current\.(?:Clear|Reset)\("), "Eligibility must not consume a queued notification, clear pending state, or reset Recovery.");
        }

        [TestMethod]
        [TestCategory("M3F2")]
        public void M3F206_UiCleanupOccursOnlyAfterFormClosed()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var closing = M2Member(main, "private void MainForm_FormClosing(");
            var closed = M2Member(main, "private void MainForm_FormClosed(");

            foreach (var cleanup in new[] { "DisposeSharedAutoReplace();", "DisposeSharedSqlNavigator();", "DisposeSharedTabList();", "DisposeSharedLeftPanelHost();", "MessageBoxManager.Unregister();" })
            {
                Assert.IsFalse(closing.Contains(cleanup), "M3F2_EXPECT_RED: a canceled Windows close query must not tear down " + cleanup);
                Assert.AreEqual(1, Regex.Matches(closed, Regex.Escape(cleanup)).Count, "Committed close retains cleanup: " + cleanup);
            }

            Assert.IsFalse(Regex.IsMatch(closing, @"JasonQueryRepository\.|DisposeShared|MessageBoxManager\.Unregister|TryPersist|\bClose\("));
        }

        [TestMethod]
        [TestCategory("M3F2")]
        public void M3F207_WindowsConfirmedCloseSkipsLocalSettingsWritesButNormalCloseKeepsThem()
        {
            var closed = GAForm("MainForm.cs", "private void MainForm_FormClosed(");
            var skip = closed.IndexOf("if(e.CloseReason==CloseReason.WindowsShutDown){return;}", StringComparison.Ordinal);
            var firstDb = closed.IndexOf("JasonQueryRepository.", StringComparison.Ordinal);

            Assert.IsTrue(skip >= 0 && firstDb > skip, "M3F2_EXPECT_RED: do not start Modern DB Runtime solely to persist window coordinates during actual Windows shutdown.");

            foreach (var cleanup in new[] { "DisposeSharedAutoReplace();", "DisposeSharedSqlNavigator();", "DisposeSharedTabList();", "DisposeSharedLeftPanelHost();", "MessageBoxManager.Unregister();" })
            {
                var position = closed.IndexOf(cleanup, StringComparison.Ordinal);

                Assert.IsTrue(position >= 0 && position < skip, "The committed Windows close must still clean up: " + cleanup);
            }

            Assert.IsTrue(closed.Contains("if(!_mainFormLocationSettingsInitialized){return;}"));
            Assert.IsTrue(closed.Contains("JasonQueryRepository.WriteMainFormLocationOrThrow(_mainFormLocationDomainUser,_savedMainFormLocationX,_savedMainFormLocationY,closingLocation.X,closingLocation.Y);"));
            Assert.AreEqual(1, Regex.Matches(closed, @"JasonQueryRepository\.WriteMainFormLocationOrThrow\(").Count);
            Assert.IsFalse(closed.Contains("JasonQueryRepository.UpdateSetting("));
        }

        //LR-S4-B. UI retirement changes ownership, not transaction or persistent filter policy.
        [TestMethod]
        [TestCategory("LRS4B")]
        public void LRS4B01_ModalOpeningRetiresWithoutReplacingMdiHost()
        {
            var global = ReadSource("JasonQuery", "Core", "Config", "MyGlobal.cs");
            var helper = ReadSource("JasonQuery", "UI", "Helpers", "UIHelper.cs");
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var editor = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.QueryEditorContextMenu.cs");
            var commands = ReadSource("JasonQuery", "UI", "Forms", "MainForm.SharedSchemaExplorerObjectCommands.cs");

            Assert.IsTrue(main.Contains("new SchemaBrowserForm()") && main.Contains("browser.MdiParent = this;") && main.Contains("browser.ValueUpdated += ValueUpdated;"));
            Assert.IsTrue(editor.Contains("TryOpenSchemaBrowserTab(") && commands.Contains("CreateNewTabCore("));
            Assert.IsFalse(Regex.IsMatch(global, @"\bvoid\s+DisplaySchemaBrowser\s*\("), "LRS4B_EXPECT_RED: retire the dedicated Modal opening helper.");
            Assert.IsFalse(Regex.IsMatch(helper, @"\bMyGlobal\s*\.\s*DisplaySchemaBrowser\s*\("));
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void LRS4B02_BrowserDoesNotUseModalModeSentinel()
        {
            var form = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.cs");
            var edit = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.TableEdit.cs");
            var binary = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.TableEdit.Binary.cs");
            var transfer = GAForm("SchemaBrowserForm.cs", "private void TransferValueToMainForm(");

            Assert.IsTrue(transfer.Contains("ValueUpdated(") || transfer.Contains("ValueUpdated?.Invoke("));
            Assert.IsFalse(Regex.IsMatch(form, @"\bpublic\s+int\s+DisplayRowIndex\b"), "LRS4B_EXPECT_RED: the Form-level Modal sentinel is obsolete.");
            Assert.IsFalse(Regex.IsMatch(form + edit + binary, @"\bDisplayRowIndex\s*[!=]=\s*-1"));
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void LRS4B03_OnlyLegacySchemaPanelControlsRetire()
        {
            var designer = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.Designer.cs");

            foreach (var control in new[] { "tabSchemaBrowser", "editorSqlPane", "editorSqlPreview", "splitContainer3", "c1GridColumns", "txtColumnFilter", "c1GridData", "c1GridStructure", "c1Grid100RowsTop", "pnlOutdated", "btnFilterData", "btnFilterRedData", "chkShowFilterRowData", "btnCommitData", "btnRollbackData" })
            {
                Assert.IsTrue(Regex.IsMatch(designer, @"\b" + control + @"\b"), "Keep " + control);
            }

            foreach (var control in new[] { "c1GridSchemaBrowser", "txtSchemaFilter", "tsSchemaBrowser", "splitContainer2", "tmrMouseDoubleClick" })
            {
                Assert.IsFalse(Regex.IsMatch(designer, @"\b" + control + @"\b"), "LRS4B_EXPECT_RED: retire " + control);
            }
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void LRS4B04_OpeningBrowserDoesNotReloadOrBindOldSchemaTree()
        {
            var load = GAForm("SchemaBrowserForm.cs", "private void InitializeBrowser(");

            Assert.IsTrue(load.Contains("InitialSchemaBrowserSelection") && load.Contains("DisplaySchemaInfo(-1,InitialSchemaBrowserSelection)"));
            Assert.IsFalse(Regex.IsMatch(load, @"\b(?:RefreshSchema|UpdateSchemaInformation|UpdateSchemaData(?:_\w+)?)\("), "LRS4B_EXPECT_RED: opening a Browser is not another full Metadata load.");
            Assert.IsFalse(load.Contains("c1GridSchemaBrowser"));
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void LRS4B05_MetadataNotificationDoesNotDependOnRetiredBrowserRefresh()
        {
            var main = ReadSource("JasonQuery", "UI", "Forms", "MainForm.cs");
            var editor = ReadSource("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var browser = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.cs");

            Assert.IsTrue(main.Contains("TryBindSharedSchemaExplorerAfterLegacyReload("));
            Assert.IsTrue(editor.Contains("RefreshSchemaMetadataFromNotification(") && editor.Contains("ApplyPublishedSharedSchemaMetadata("));
            Assert.IsFalse((main + editor + browser).Contains("MyGlobal.GlobalTemp6"), "LRS4B_EXPECT_RED: Metadata notification must not wait for a retired Tree.");
            Assert.IsFalse(browser.Contains("btnRefresh.PerformClick()"));
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void LRS4B06_TableFiltersKeepDistinctLocalAndPersistentContracts()
        {
            var form = ReadSource("JasonQuery", "UI", "Forms", "SchemaBrowserForm.cs");
            var filter = GAForm("SchemaBrowserForm.cs", "private void btnFilter_Click(");
            var repository = GAForm("SchemaBrowserForm.cs", "private string GetSetTableFilter(");
            var reset = GAForm("SchemaBrowserForm.DisplaySchemaInfo.cs", "internal void ResetForDatabaseSwitch(");

            Assert.IsTrue(form.Contains("c1GridData.FilterBar = chkShowFilterRowData.Checked;"));
            Assert.IsTrue(filter.Contains("newSchemaFilterDialog()") && filter.Contains("GetSetTableFilter(_selectedTableName,\"UPDATE\","));
            Assert.IsTrue(repository.Contains("JasonQueryRepository.ExecQuery(") && repository.Contains("JasonQueryRepository.ExecNonQuery("));
            Assert.IsFalse(reset.Contains("GetSetTableFilter(") || reset.Contains("JasonQueryRepository.ExecNonQuery("));
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void LRS4B07_GridStyleAndZoomDoNotDependOnRetiredTree()
        {
            var style = GAForm("SchemaBrowserForm.LayoutAndStyle.cs", "private void GridFontAndBackColor(");
            var zoom = GAForm("SchemaBrowserForm.LayoutAndStyle.cs", "private void GridZoom(");

            foreach (var grid in new[] { "c1GridStructure", "c1Grid100RowsTop", "c1GridData" })
            {
                Assert.IsTrue(style.Contains(grid + ".") && zoom.Contains(grid + "."));
            }

            Assert.IsFalse((style + zoom).Contains("c1GridSchemaBrowser"), "LRS4B_EXPECT_RED: retained Grid appearance must not depend on the retired Tree.");
        }
    }
}
