using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Golden-first source contracts. Real Devart session behavior is qualified separately on the VM.
    [TestClass]
    [TestCategory("MDC")]
    public sealed class MySqlDdlConnectionLifecycleGoldenTests
    {
        private const string Reader = "JasonQuery/Database/Providers/Readers/MySqlReader.cs";
        private const string Gate = "JasonQuery/Core/Database/DdlPreview/NonOracleSchemaExplorerDdlExecuteGate.cs";
        private const string Guard = "JasonQuery/Core/Database/Connection/DatabaseConnectionGuard.cs";
        private const string Retire = "private void RetireVerifiedF7DdlConnection";
        private const string RetirementFailed = "_f7DdlConnectionRetirementFailed";

        private static string ReadSource(string path)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, path.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate repository source: " + path);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            //Standalone comments are not implementation evidence. Ignore formatting and line-ending differences.
            return Regex.Replace(Regex.Replace(source, @"(?m)^\s*//[^\r\n]*", string.Empty), @"\s+", string.Empty);
        }

        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var signature = string.Join(@"\s+", declaration.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var suffix = declaration.Contains("(") ? @"[ \t]*$" : @"\s*\(";
            var start = Regex.Match(source, @"(?m)^(?<indent>[ \t]*)" + signature + suffix);

            Assert.IsTrue(start.Success, "Missing method: " + declaration);

            var tail = source.Substring(start.Index + start.Length);
            var end = Regex.Match(tail, @"(?m)^" + Regex.Escape(start.Groups["indent"].Value) + @"\}[ \t]*$");

            Assert.IsTrue(end.Success, "Missing end: " + declaration);
            return Compact(source.Substring(start.Index, start.Length + end.Index + end.Length));
        }

        private static void Require(string source, string token)
        {
            Assert.IsTrue(Compact(source).Contains(Compact(token)), "Missing: " + token);
        }

        private static void Reject(string source, string token)
        {
            Assert.IsFalse(Compact(source).Contains(Compact(token)), "Unexpected: " + token);
        }

        private static void RequireInOrder(string source, params string[] tokens)
        {
            var compact = Compact(source);
            var offset = 0;

            foreach (var token in tokens)
            {
                var part = Compact(token);
                var index = compact.IndexOf(part, offset, StringComparison.Ordinal);

                Assert.IsTrue(index >= 0, "Missing or out of order: " + token);

                offset = index + part.Length;
            }
        }

        private static string Between(string source, string begin, string end)
        {
            var start = source.IndexOf(begin, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start: " + begin);

            var finish = source.IndexOf(end, start + begin.Length, StringComparison.Ordinal);

            Assert.IsTrue(finish >= 0, "Missing end: " + end);
            return source.Substring(start, finish - start);
        }

        private static string Dispatch()
        {
            return Member(Reader, "private int ExecuteVerifiedF7DdlOnConnection");
        }

        private static string Retirement()
        {
            return Member(Reader, Retire);
        }

        [TestMethod]
        public void MDC01_ExistingPendingConsentAndExactIdentityGateRemain()
        {
            var gate = Member(Gate, "public static string TryExecuteF7");

            RequireInOrder(gate, "if(pendingOrUnknownTransaction)", "F7U2C2_TRANSACTION_UNSAFE", "if(provider == DataSourceType.MySql && !mysqlImplicitCommitAcknowledged)", "F7U2C2_MYSQL_IMPLICIT_COMMIT_CONFIRMATION_REQUIRED", "reason = ensureConnection();", "verifiedConnectionId = getCurrentConnectionId();", "if(verifiedConnectionId == Guid.Empty)", "reason = verifyLiveScopeTargetAndSql();", "currentConnectionId = getCurrentConnectionId();", "currentConnectionId != verifiedConnectionId", "guardedDispatch(verifiedConnectionId)");

            Assert.AreEqual(1, Regex.Matches(gate, @"guardedDispatch\(verifiedConnectionId\)").Count);
        }

        [TestMethod]
        public void MDC02_ExistingSharedDdlDispatchAndSingleStatementSafetyRemain()
        {
            Require(Member(Reader, "public int ExecuteSingleNonQueryOnVerifiedConnection"), "ExecuteVerifiedF7DdlOnConnection(sql, expectedConnectionId, null, null,");
            Require(Member(Reader, "public int ExecuteTableCommentOnVerifiedConnection"), "ExecuteVerifiedF7DdlOnConnection(");
            Require(Member(Reader, "internal int ExecuteTableDdlOnVerifiedConnection"), "ExecuteVerifiedF7DdlOnConnection(");
            Require(Member(Reader, "internal int ExecuteColumnDdlOnVerifiedConnection"), "ExecuteVerifiedF7DdlOnConnection(");

            var complete = Member(Reader, "internal int ExecuteCompleteColumnDdlOnVerifiedConnection");

            RequireInOrder(complete, "TryReadVerifiedColumnDefinitionOnConnection(", "MySqlVerifiedColumnDefinitionExecutionPolicy.Validate", "ExecuteVerifiedF7DdlOnConnection(");

            var body = Dispatch();

            RequireInOrder(body, "TransactionRecoveryState.Current.IsRequired", "expectedConnectionId == Guid.Empty", "script.Statements.Count != 1", "if(!qualifiedSql)", "!ReferenceEquals(_conn, connection)", "!ReferenceEquals(_transaction, transaction)", "CurrentOpenConnectionId != expectedConnectionId", "command.Connection = connection;", "command.Transaction = transaction;", "dispatched = true;", "command.ExecuteNonQuery();");

            Assert.AreEqual(1, Regex.Matches(body, @"command\.ExecuteNonQuery\(\)").Count);

            Require(body, "F7U2C3B_EXECUTION_OUTCOME_UNKNOWN");

            Reject(body, "ConnectTo(");
            Reject(body, ".Commit(");
            Reject(body, ".Rollback(");
        }

        [TestMethod]
        public void MDC03_ExistingNormalOpenAndDisconnectedMetadataPathsRemain()
        {
            var open = Member(Reader, "public string ConnectTo");

            RequireInOrder(open, "TransactionRecoveryState.Current.IsRequired", "_f7DdlConnectionId = Guid.Empty;", "_conn.Open();", "_transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);", "_f7DdlConnectionId = Guid.NewGuid();");

            var state = Member(Reader, "public ConnectionState GetState");

            Require(state, "return _conn?.State ?? ConnectionState.Closed;");

            var guard = Member(Guard, "public static bool TryEnsureOpen");

            RequireInOrder(guard, "TransactionRecoveryState.Current.IsRequired", "if(state == ConnectionState.Open)", "if(state == ConnectionState.Closed || state == ConnectionState.Broken)", "connect();");

            var metadata = Member(Reader, "internal bool TryReadVerifiedIndexMetadataOnConnection");

            RequireInOrder(metadata, "CanOpenIndexMetadataConnection(", "TryEnsureConnectionOpen(", "var connection = _conn;", "var transaction = _transaction;", "token != Guid.Empty");

            var eligibility = Member(Reader, "internal static bool CanOpenIndexMetadataConnection");

            Require(eligibility, "!recoveryRequired && !pending && !hasConnection && !hasTransaction && connectionId == Guid.Empty");
        }

        [TestMethod]
        public void MDC04_ProviderReturnEstablishesCompletionBeforeLocalWork()
        {
            var body = Dispatch();

            RequireInOrder(body, "var ddlConfirmed = false;", "dispatched = true;", "affectedRows = command.ExecuteNonQuery();", "ddlConfirmed = true;", "isTransactionClosedBySqlCommand = true;", "GetResultString(");

            Require(body, "return affectedRows;");

            //Zero affected rows is a valid successful DDL result.
            Reject(body, "if(affectedRows > 0)");
            Reject(body, "if(affectedRows == 0)");
        }

        [TestMethod]
        public void MDC05_ReaderIndependentlyRejectsPendingTransactionBeforeDispatch()
        {
            var body = Dispatch();

            RequireInOrder(body, "TransactionRecoveryState.Current.IsRequired", "if(AppConfigHelper.IsNotCommitYet)", "return 0;", "expectedConnectionId == Guid.Empty", "command.ExecuteNonQuery();");

            var pendingGuard = Between(body, "if(AppConfigHelper.IsNotCommitYet)", "if(expectedConnectionId");

            Require(pendingGuard, "errorMessage=");

            Reject(pendingGuard, "Disconnect(");
            Reject(pendingGuard, "ConnectTo(");
        }

        [TestMethod]
        public void MDC06_RetirementRunsAfterCommandScopeOnlyForConfirmedDdl()
        {
            var body = Dispatch();
            var beforeFinally = Between(body, "privateintExecuteVerifiedF7DdlOnConnection(", "finally{");

            Reject(beforeFinally, "RetireVerifiedF7DdlConnection(");

            var completion = Between(body, "finally{", "NotifyQueryCompleted();");

            RequireInOrder(completion, "if(ddlConfirmed)", "RetireVerifiedF7DdlConnection(connection, transaction, expectedConnectionId);");

            Assert.AreEqual(1, Regex.Matches(body, @"RetireVerifiedF7DdlConnection\(").Count);
        }

        [TestMethod]
        public void MDC07_RetirementRequiresExactOwnedSessionAndNoPendingOrRecovery()
        {
            var retire = Retirement();

            RequireInOrder(retire, "expectedConnectionId == Guid.Empty", "_f7DdlConnectionId != expectedConnectionId", "!ReferenceEquals(_conn, connection)", "!ReferenceEquals(_transaction, transaction)", "return;", "_f7DdlConnectionId = Guid.Empty;");
            RequireInOrder(retire, "_f7DdlConnectionId = Guid.Empty;", "AppConfigHelper.IsNotCommitYet", "TransactionRecoveryState.Current.IsRequired", RetirementFailed + " = true;", "return;", "Disconnect()");

            //No requirement for transaction.Connection after implicit commit: the old handle may be detached.
            Reject(retire, "transaction.Connection");
        }

        [TestMethod]
        public void MDC08_ConfirmedRetirementUsesExistingCleanupWithoutMintingOrExecuting()
        {
            var retire = Retirement();

            Require(retire, "Disconnect()");

            var disconnect = Member(Reader, "public bool Disconnect");

            RequireInOrder(disconnect, "_f7DdlConnectionId = Guid.Empty;", "TryDisposeAndClearDataReader()", "TryDisposeAndClear(ref _command)", "TryDisposeAndClear(ref _transaction)", "TryCloseDisposeAndClearConnection()", "return success;");

            Reject(retire, "Guid.NewGuid()");
            Reject(retire, "BeginTransaction(");
            Reject(retire, "ConnectTo(");
            Reject(retire, "EnsureConnectionOpen(");
            Reject(retire, "ExecuteNonQuery(");
            Reject(retire, ".Commit(");
            Reject(retire, ".Rollback(");
            Reject(retire, "AppConfigHelper.IsNotCommitYet =");
        }

        [TestMethod]
        public void MDC09_FailedRetirementCannotSilentlyReopenAnUnqualifiedSession()
        {
            var retire = Retirement();

            RequireInOrder(retire, "if(!Disconnect())", RetirementFailed + " = true;");

            var open = Member(Reader, "public string ConnectTo");

            RequireInOrder(open, "if(" + RetirementFailed + ")", "return", "_conn.Open();");

            var ensure = Member(Reader, "public bool TryEnsureConnectionOpen(string connectionString, out string errorMessage)");

            RequireInOrder(ensure, "if(" + RetirementFailed + ")", "return false;", "DatabaseConnectionGuard.TryEnsureOpen");

            var ensureVoid = Member(Reader, "public void EnsureConnectionOpen(string connectionString)");

            Require(ensureVoid, "TryEnsureConnectionOpen(connectionString, out var");

            Reject(ensureVoid, "DatabaseConnectionGuard.EnsureOpen(");
        }

        [TestMethod]
        public void MDC10_ConfirmedDdlRemainsSuccessfulWhenLaterLocalWorkFails()
        {
            var body = Dispatch();
            var failure = Between(body, "catch(Exceptionex)", "finally{");

            RequireInOrder(failure, "if(ddlConfirmed)", "return affectedRows;", "F7U2C3B_EXECUTION_OUTCOME_UNKNOWN");

            var confirmed = Between(failure, "if(ddlConfirmed)", "returnaffectedRows;");

            Reject(confirmed, "errorMessage=");
            Reject(confirmed, "isTransactionClosedBySqlCommand=false");
            Reject(confirmed, "hasPendingTransactionAfterExecute=true");

            var retire = Retirement();

            Reject(retire, "EXECUTION_OUTCOME_UNKNOWN");
            Reject(retire, "throw;");
        }

        [TestMethod]
        public void MDC11_UnknownDispatchNeverRetiresOrRepairsItsConnection()
        {
            var body = Dispatch();
            var failure = Between(body, "catch(Exceptionex)", "finally{");

            RequireInOrder(failure, "if(ddlConfirmed)", "return affectedRows;", "if(dispatched)", "_f7DdlConnectionId = Guid.Empty;", "F7U2C3B_EXECUTION_OUTCOME_UNKNOWN");

            Reject(failure, "Disconnect(");
            Reject(failure, "ConnectTo(");
            Reject(failure, "RetireVerifiedF7DdlConnection(");
            Reject(failure, "Guid.NewGuid()");
            Reject(body, "ConnectTo(");
            Reject(body, "EnsureConnectionOpen(");
            Reject(body, ".Commit(");
            Reject(body, ".Rollback(");
        }

        [TestMethod]
        public void MDC12_RetirementDiagnosticsAndOneCompletionNotificationRemainSeparate()
        {

            var retire = Retirement();

            Require(retire, RetirementFailed);
            Require(retire, "if(TraceLogger.IsEnabled)");
            Require(retire, "TraceLogger.LogStage(");

            Reject(retire, "DatabaseSqlExecutor.DbConnectionString");
            Reject(retire, "command.CommandText");

            var body = Dispatch();

            Assert.AreEqual(1, Regex.Matches(body, @"NotifyQueryCompleted\(\)").Count);

            RequireInOrder(body, "finally{", "if(ddlConfirmed)", "RetireVerifiedF7DdlConnection(", "if(dispatched)", "NotifyQueryCompleted();", "catch(Exception", "if(!ddlConfirmed)", "throw;");
        }
    }
}
