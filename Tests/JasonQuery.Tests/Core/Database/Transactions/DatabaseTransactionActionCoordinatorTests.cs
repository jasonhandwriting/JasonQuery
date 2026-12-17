using JasonQuery.Core.Database.Transactions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;

namespace JasonQuery.Tests.Core.Database.Transactions
{
    [TestClass]
    public sealed class DatabaseTransactionActionCoordinatorTests
    {
        private const string Timestamp = "2026/07/19 09:30:00";

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_CommitSuccess_DisconnectsAndClearsPending()
        {
            var reader = CreateReader();
            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsTrue(result.WasAttempted);
            Assert.IsTrue(result.TransactionSucceeded);
            Assert.IsTrue(result.DisconnectAttempted);
            Assert.IsTrue(result.DisconnectSucceeded);
            Assert.IsTrue(result.ShouldClearPendingState);
            Assert.IsFalse(result.ShouldKeepPendingState);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(1, reader.DisconnectCount);
            Assert.AreEqual("Commit executed at " + Timestamp, result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_RollbackSuccess_ReturnsRollbackMessage()
        {
            var result = Execute(DatabaseTransactionActionKind.Rollback, CreateReader());

            Assert.IsTrue(result.TransactionSucceeded);
            Assert.AreEqual("Rollback executed at " + Timestamp, result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_NullTransactionMessage_IsSuccessful()
        {
            var reader = CreateReader();

            reader.TransactionMessage = null;

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsTrue(result.TransactionSucceeded);
            Assert.AreEqual(string.Empty, result.TransactionMessage);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_WhiteSpaceTransactionMessage_IsSuccessful()
        {
            var reader = CreateReader();

            reader.TransactionMessage = "   ";

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsTrue(result.TransactionSucceeded);
            Assert.AreEqual(1, reader.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_CommitReturnsError_DoesNotDisconnectAndKeepsPending()
        {
            var reader = CreateReader();

            reader.TransactionMessage = "ErrorCode: 999\r\nErrorMsg: Commit failed";

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsTrue(result.WasAttempted);
            Assert.IsFalse(result.TransactionSucceeded);
            Assert.IsFalse(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.IsFalse(result.ShouldClearPendingState);
            Assert.IsTrue(result.ShouldKeepPendingState);
            Assert.AreEqual(0, reader.DisconnectCount);
            Assert.AreEqual("ErrorCode: 999\r\nErrorMsg: Commit failed " + Timestamp, result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_RollbackReturnsError_DoesNotDisconnectAndKeepsPending()
        {
            var reader = CreateReader();

            reader.TransactionMessage = "ErrorMsg: Rollback failed";

            var result = Execute(DatabaseTransactionActionKind.Rollback, reader);

            Assert.IsFalse(result.TransactionSucceeded);
            Assert.AreEqual(0, reader.DisconnectCount);
            Assert.StartsWith("ErrorMsg: Rollback failed", result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_TransactionDelegateThrows_DoesNotDisconnect()
        {
            var reader = CreateReader();

            reader.ThrowOnExecute = true;

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsTrue(result.WasAttempted);
            Assert.IsFalse(result.TransactionSucceeded);
            Assert.IsFalse(result.DisconnectAttempted);
            Assert.AreEqual(0, reader.DisconnectCount);
            Assert.AreEqual("ErrorMsg: execute failed " + Timestamp, result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_GetStateThrows_DoesNotAttemptTransaction()
        {
            var reader = CreateReader();

            reader.ThrowOnGetState = true;

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsFalse(result.WasAttempted);
            Assert.IsFalse(result.TransactionSucceeded);
            Assert.AreEqual(0, reader.ExecuteCount);
            Assert.AreEqual(0, reader.DisconnectCount);
            Assert.AreEqual("ErrorMsg: state failed " + Timestamp, result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_NullReader_ReturnsNotAttempted()
        {
            var result = DatabaseTransactionActionCoordinator.Execute<FakeReader>
            (
                DatabaseTransactionActionKind.Commit,
                null,
                GetState,
                ExecuteTransaction,
                Disconnect,
                GetTimestamp
            );

            Assert.IsFalse(result.WasAttempted);
            Assert.IsTrue(result.ShouldKeepPendingState);
            Assert.Contains("database reader is not available", result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        [DataRow(ConnectionState.Closed)]
        [DataRow(ConnectionState.Broken)]
        [DataRow(ConnectionState.Connecting)]
        [DataRow(ConnectionState.Executing)]
        [DataRow(ConnectionState.Fetching)]
        public void Execute_ConnectionIsNotOpen_ReturnsNotAttempted(ConnectionState state)
        {
            var reader = CreateReader();

            reader.State = state;

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsFalse(result.WasAttempted);
            Assert.IsFalse(result.TransactionSucceeded);
            Assert.AreEqual(0, reader.ExecuteCount);
            Assert.AreEqual(0, reader.DisconnectCount);
            Assert.Contains("database connection is not open", result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_DisconnectReturnsFalse_TransactionStillSucceeded()
        {
            var reader = CreateReader();

            reader.DisconnectResult = false;

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.IsTrue(result.TransactionSucceeded);
            Assert.IsTrue(result.ShouldClearPendingState);
            Assert.IsTrue(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.Contains("transaction was completed", result.Message);
            Assert.Contains("connection could not be closed", result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_DisconnectThrows_TransactionStillSucceeded()
        {
            var reader = CreateReader();

            reader.ThrowOnDisconnect = true;

            var result = Execute(DatabaseTransactionActionKind.Rollback, reader);

            Assert.IsTrue(result.TransactionSucceeded);
            Assert.IsTrue(result.ShouldClearPendingState);
            Assert.IsTrue(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.StartsWith("Rollback executed at " + Timestamp, result.Message);
            Assert.Contains("disconnect failed", result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_ErrorMessage_IsTrimmedBeforeTimestamp()
        {
            var reader = CreateReader();

            reader.TransactionMessage = "  ErrorMsg: failed  ";

            var result = Execute(DatabaseTransactionActionKind.Commit, reader);

            Assert.AreEqual("ErrorMsg: failed " + Timestamp, result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_TimestampProviderReturnsNull_StillReturnsSuccessMessage()
        {
            var result = DatabaseTransactionActionCoordinator.Execute
            (
                DatabaseTransactionActionKind.Commit,
                CreateReader(),
                GetState,
                ExecuteTransaction,
                Disconnect,
                () => null
            );

            Assert.IsTrue(result.TransactionSucceeded);
            Assert.AreEqual("Commit executed.", result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_TimestampProviderThrows_DoesNotFailTransaction()
        {
            var result = DatabaseTransactionActionCoordinator.Execute
            (
                DatabaseTransactionActionKind.Commit,
                CreateReader(),
                GetState,
                ExecuteTransaction,
                Disconnect,
                () => throw new InvalidOperationException("clock failed")
            );

            Assert.IsTrue(result.TransactionSucceeded);
            Assert.AreEqual("Commit executed.", result.Message);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_NullGetState_ThrowsArgumentNullException()
        {
            Assert.ThrowsExactly<ArgumentNullException>
            (
                () => DatabaseTransactionActionCoordinator.Execute
                (
                    DatabaseTransactionActionKind.Commit,
                    CreateReader(),
                    null,
                    ExecuteTransaction,
                    Disconnect,
                    GetTimestamp
                )
            );
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_NullExecuteTransaction_ThrowsArgumentNullException()
        {
            Assert.ThrowsExactly<ArgumentNullException>
            (
                () => DatabaseTransactionActionCoordinator.Execute
                (
                    DatabaseTransactionActionKind.Commit,
                    CreateReader(),
                    GetState,
                    null,
                    Disconnect,
                    GetTimestamp
                )
            );
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_NullDisconnect_ThrowsArgumentNullException()
        {
            Assert.ThrowsExactly<ArgumentNullException>
            (
                () => DatabaseTransactionActionCoordinator.Execute
                (
                    DatabaseTransactionActionKind.Commit,
                    CreateReader(),
                    GetState,
                    ExecuteTransaction,
                    null,
                    GetTimestamp
                )
            );
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_NullTimestampProvider_ThrowsArgumentNullException()
        {
            Assert.ThrowsExactly<ArgumentNullException>
            (
                () => DatabaseTransactionActionCoordinator.Execute
                (
                    DatabaseTransactionActionKind.Commit,
                    CreateReader(),
                    GetState,
                    ExecuteTransaction,
                    Disconnect,
                    null
                )
            );
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_CommitResult_RecordsActionKind()
        {
            var result = Execute(DatabaseTransactionActionKind.Commit, CreateReader());

            Assert.AreEqual(DatabaseTransactionActionKind.Commit, result.ActionKind);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_RollbackResult_RecordsActionKind()
        {
            var result = Execute(DatabaseTransactionActionKind.Rollback, CreateReader());

            Assert.AreEqual(DatabaseTransactionActionKind.Rollback, result.ActionKind);
        }

        [TestMethod]
        [TestCategory("Unit")]
        [TestCategory("Transaction")]
        public void Execute_FailedTransaction_PreservesProviderMessage()
        {
            var reader = CreateReader();

            reader.TransactionMessage = "ERROR: current transaction is aborted";

            var result = Execute(DatabaseTransactionActionKind.Rollback, reader);

            Assert.AreEqual(reader.TransactionMessage, result.TransactionMessage);
        }

        //M2-B1: the verified path is independent of the legacy string contract.
        //Reflection allows these Golden RED tests to compile before production types exist.
        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        [DataRow((int)DatabaseTransactionActionKind.Commit, "")]
        [DataRow((int)DatabaseTransactionActionKind.Rollback, "")]
        [DataRow((int)DatabaseTransactionActionKind.Commit, "This PgSqlTransaction has completed; it is no longer usable.")]
        public void M2B101_VerifiedSuccessUsesEvidenceNotMessage(int actionKindValue, string message)
        {
            var actionKind = (DatabaseTransactionActionKind)actionKindValue;
            var reader = CreateReader();
            var result = ExecuteM2Verified(actionKind, reader, "ConfirmedSuccess", message);

            Assert.AreEqual(actionKind, result.ActionKind);
            Assert.IsTrue(result.WasAttempted);

            AssertM2Outcome(result, "ConfirmedSuccess", true, false);

            Assert.AreEqual(message, result.TransactionMessage);
            Assert.IsTrue(result.DisconnectAttempted);
            Assert.IsTrue(result.DisconnectSucceeded);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(1, reader.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        [DataRow(false)]
        [DataRow(true)]
        public void M2B102_VerifiedSuccessSurvivesDisconnectFailure(bool throwOnDisconnect)
        {
            var reader = CreateReader();

            reader.DisconnectResult = false;
            reader.ThrowOnDisconnect = throwOnDisconnect;

            var result = ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, reader, "ConfirmedSuccess", string.Empty);

            AssertM2Outcome(result, "ConfirmedSuccess", true, false);

            Assert.IsTrue(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(1, reader.DisconnectCount);
            Assert.Contains("Rollback executed", result.Message);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        [DataRow((int)DatabaseTransactionActionKind.Commit, "Unverified", "ErrorMsg: Commit failed", false)]
        [DataRow((int)DatabaseTransactionActionKind.Rollback, "FailedTransactionStillActive", "ErrorMsg: Rollback failed", false)]
        [DataRow((int)DatabaseTransactionActionKind.Commit, "TransactionUnavailable", "", true)]
        [DataRow((int)DatabaseTransactionActionKind.Rollback, "TransactionUnavailable", "ErrorMsg: This SqlTransaction has completed; it is no longer usable.", true)]
        [DataRow((int)DatabaseTransactionActionKind.Commit, "ExecutionOutcomeUnknown", "This PgSqlTransaction has completed; it is no longer usable.", true)]
        [DataRow((int)DatabaseTransactionActionKind.Rollback, "ExecutionOutcomeUnknown", "This PgSqlTransaction has completed; it is no longer usable.", true)]
        [DataRow((int)DatabaseTransactionActionKind.Commit, "Unverified", "This PgSqlTransaction has completed; it is no longer usable.", false)]
        [DataRow((int)DatabaseTransactionActionKind.Rollback, "ExecutionOutcomeUnknown", "", true)]
        public void M2B103_NonSuccessNeverClearsPendingOrDisconnects(int actionKindValue, string outcome, string message, bool recovery)
        {
            var actionKind = (DatabaseTransactionActionKind)actionKindValue;
            var reader = CreateReader();
            var result = ExecuteM2Verified(actionKind, reader, outcome, message);

            Assert.AreEqual(actionKind, result.ActionKind);
            Assert.IsTrue(result.WasAttempted);

            AssertM2Outcome(result, outcome, false, recovery);

            Assert.AreEqual(message, result.TransactionMessage);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Message));
            Assert.IsFalse(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(0, reader.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        [DataRow(ConnectionState.Closed)]
        [DataRow(ConnectionState.Broken)]
        [DataRow(ConnectionState.Connecting)]
        [DataRow(ConnectionState.Executing)]
        [DataRow(ConnectionState.Fetching)]
        public void M2B104_NonOpenStateDoesNotAuthorizeExecutionOrRecovery(ConnectionState state)
        {
            var reader = CreateReader();

            reader.State = state;

            var result = ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, reader, "ConfirmedSuccess", string.Empty);

            AssertM2PreflightRejected(result, reader);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        public void M2B105_MissingReaderDoesNotAuthorizeRecovery()
        {
            var result = ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, null, "ConfirmedSuccess", string.Empty);

            AssertM2PreflightRejected(result, null);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        public void M2B106_StateProbeExceptionDoesNotAuthorizeRecovery()
        {
            var reader = CreateReader();

            reader.ThrowOnGetState = true;

            var result = ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, reader, "ConfirmedSuccess", string.Empty);

            AssertM2PreflightRejected(result, reader);

            Assert.Contains("state failed", result.Message);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        public void M2B107_ExecutionExceptionIsOutcomeUnknown()
        {
            var reader = CreateReader();

            reader.ThrowOnExecute = true;

            var result = ExecuteM2Verified(DatabaseTransactionActionKind.Commit, reader, "ConfirmedSuccess", string.Empty);

            Assert.IsTrue(result.WasAttempted);

            AssertM2Outcome(result, "ExecutionOutcomeUnknown", false, true);

            Assert.Contains("execute failed", result.Message);
            Assert.IsFalse(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(0, reader.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        public void M2B108_NullExecutionEvidenceIsNotSuccess()
        {
            var reader = CreateReader();
            var result = ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, reader, null, string.Empty);

            Assert.IsTrue(result.WasAttempted);

            AssertM2Outcome(result, "ExecutionOutcomeUnknown", false, true);

            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Message));
            Assert.IsFalse(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(0, reader.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("Transaction")]
        public void M2B109_DefaultResultDoesNotAuthorizeCompletionOrRecovery()
        {
            var result = new DatabaseTransactionActionResult();

            AssertM2Outcome(result, "Unverified", false, false);

            Assert.IsFalse(result.WasAttempted);
            Assert.IsFalse(result.DisconnectAttempted);
        }

        private static void AssertM2PreflightRejected(DatabaseTransactionActionResult result, FakeReader reader)
        {
            AssertM2Outcome(result, "Unverified", false, false);

            Assert.IsFalse(result.WasAttempted);
            Assert.IsFalse(result.DisconnectAttempted);
            Assert.IsFalse(result.DisconnectSucceeded);
            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Message));

            if (reader != null)
            {
                Assert.AreEqual(0, reader.ExecuteCount);
                Assert.AreEqual(0, reader.DisconnectCount);
            }
        }

        private static void AssertM2Outcome(DatabaseTransactionActionResult result, string expected, bool succeeded, bool requiresRecovery)
        {
            Assert.IsNotNull(result);

            var outcome = typeof(DatabaseTransactionActionResult).GetProperty("Outcome");
            var recovery = typeof(DatabaseTransactionActionResult).GetProperty("RequiresRecovery");

            Assert.IsNotNull(outcome, "M2-B1: expose the strongly typed execution outcome.");
            Assert.IsNotNull(recovery, "M2-B1: expose recovery routing separately from successful completion.");
            Assert.IsTrue(outcome.PropertyType.IsEnum);
            Assert.AreEqual(expected, outcome.GetValue(result).ToString());
            Assert.AreEqual(typeof(bool), recovery.PropertyType);
            Assert.AreEqual(requiresRecovery, (bool)recovery.GetValue(result));
            Assert.AreEqual(succeeded, result.TransactionSucceeded);
            Assert.AreEqual(succeeded, result.ShouldClearPendingState);
            Assert.AreEqual(!succeeded, result.ShouldKeepPendingState);
        }

        private static DatabaseTransactionActionResult ExecuteM2Verified(DatabaseTransactionActionKind actionKind, FakeReader reader, string outcome, string message)
        {
            var coordinator = typeof(DatabaseTransactionActionCoordinator);
            var assembly = coordinator.Assembly;
            var outcomeType = assembly.GetType("JasonQuery.Core.Database.Transactions.DatabaseTransactionExecutionOutcome");
            var executionType = assembly.GetType("JasonQuery.Core.Database.Transactions.DatabaseTransactionExecutionResult");
            var method = coordinator.GetMethod("ExecuteVerified", System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

            Assert.IsNotNull(outcomeType, "M2-B1: introduce the verified execution outcome enum.");
            Assert.IsTrue(outcomeType.IsEnum);
            Assert.IsNotNull(executionType, "M2-B1: introduce explicit Reader execution evidence.");
            Assert.IsTrue(executionType.IsClass);
            Assert.IsNotNull(method, "M2-B1: introduce the verified coordinator path without changing legacy Execute.");
            Assert.IsTrue(method.IsGenericMethodDefinition);

            object evidence = null;

            if (outcome != null)
            {
                var constructor = executionType.GetConstructor(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance,
                                                               null, new[] { outcomeType, typeof(string) }, null);
                Assert.IsNotNull(constructor, "M2-B1: execution evidence requires explicit outcome and raw message.");
                evidence = constructor.Invoke(new[] { Enum.Parse(outcomeType, outcome), message });
            }

            var callbackFactory = typeof(DatabaseTransactionActionCoordinatorTests).GetMethod(nameof(CreateM2VerifiedCallback), System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);

            Assert.IsNotNull(callbackFactory);

            var callback = callbackFactory.MakeGenericMethod(executionType).Invoke(null, new[] { evidence });

            return (DatabaseTransactionActionResult)method.MakeGenericMethod(typeof(FakeReader)).Invoke(null, new object[]
            {
                actionKind,
                reader,
                (Func<FakeReader, ConnectionState>)GetState,
                callback,
                (Func<FakeReader, bool>)Disconnect,
                (Func<string>)GetTimestamp
            });
        }

        private static Func<FakeReader, TExecution> CreateM2VerifiedCallback<TExecution>(object evidence) where TExecution : class
        {
            return reader =>
            {
                reader.ExecuteCount++;

                if (reader.ThrowOnExecute)
                {
                    throw new InvalidOperationException("execute failed");
                }

                return (TExecution)evidence;
            };
        }

        private static DatabaseTransactionActionResult Execute(DatabaseTransactionActionKind actionKind, FakeReader reader)
        {
            return DatabaseTransactionActionCoordinator.Execute
            (
                actionKind,
                reader,
                GetState,
                ExecuteTransaction,
                Disconnect,
                GetTimestamp
            );
        }

        private static ConnectionState GetState(FakeReader reader)
        {
            reader.GetStateCount++;

            if (reader.ThrowOnGetState)
            {
                throw new InvalidOperationException("state failed");
            }

            return reader.State;
        }

        private static string ExecuteTransaction(FakeReader reader)
        {
            reader.ExecuteCount++;

            if (reader.ThrowOnExecute)
            {
                throw new InvalidOperationException("execute failed");
            }

            return reader.TransactionMessage;
        }

        private static bool Disconnect(FakeReader reader)
        {
            reader.DisconnectCount++;

            if (reader.ThrowOnDisconnect)
            {
                throw new InvalidOperationException("disconnect failed");
            }

            return reader.DisconnectResult;
        }

        private static string GetTimestamp()
        {
            return Timestamp;
        }

        private static FakeReader CreateReader()
        {
            return new FakeReader
            {
                State = ConnectionState.Open,
                TransactionMessage = string.Empty,
                DisconnectResult = true
            };
        }

        private sealed class FakeReader
        {
            public ConnectionState State { get; set; }

            public string TransactionMessage { get; set; }

            public bool DisconnectResult { get; set; }

            public bool ThrowOnGetState { get; set; }

            public bool ThrowOnExecute { get; set; }

            public bool ThrowOnDisconnect { get; set; }

            public int GetStateCount { get; set; }

            public int ExecuteCount { get; set; }

            public int DisconnectCount { get; set; }
        }

        //M2-B2. Resolve new entry points before ExecuteVerified can translate exceptions into Unknown.
        private const string PgCompleted = "This PgSqlTransaction has completed; it is no longer usable.";
        private const string SqlCompleted = "This SqlTransaction has completed; it is no longer usable.";

        private delegate DatabaseTransactionExecutionResult ManagedAction(DatabaseTransactionActionKind kind, IDbConnection connection, IDbTransaction transaction, Action detach);

        private static ManagedAction GetManagedAction()
        {
            var method = typeof(DatabaseTransactionActionCoordinator).GetMethod
            (
                "ExecuteManagedTransaction",
                System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                null, new[] { typeof(DatabaseTransactionActionKind), typeof(IDbConnection), typeof(IDbTransaction), typeof(Action) }, null
            );

            Assert.IsNotNull(method, "M2-C2: missing the shared managed transaction executor.");
            Assert.AreEqual(typeof(DatabaseTransactionExecutionResult), method.ReturnType);

            return (ManagedAction)Delegate.CreateDelegate(typeof(ManagedAction), method);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow("missing", true)]
        [DataRow("missing", false)]
        [DataRow("no-connection", true)]
        [DataRow("detached", false)]
        [DataRow("different-owner", true)]
        [DataRow("closed", false)]
        [DataRow("broken", true)]
        [DataRow("probe-error", false)]
        [DataRow("invalid-action", true)]
        public void M2B201_InvalidTargetNeverDispatchesOrCleansUp(string scenario, bool commit)
        {
            var execute = GetManagedAction();
            var kind = commit ? DatabaseTransactionActionKind.Commit : DatabaseTransactionActionKind.Rollback;
            var connection = new ProbeConnection();
            var transaction = new ProbeTransaction(connection);
            var other = new ProbeConnection();

            switch (scenario)
            {
                case "detached": transaction.Owner = null; break;
                case "different-owner": transaction.Owner = other; break;
                case "closed": connection.State = ConnectionState.Closed; break;
                case "broken": connection.State = ConnectionState.Broken; break;
                case "probe-error": transaction.ThrowOnProbe = true; break;
                case "invalid-action": kind = (DatabaseTransactionActionKind)999; break;
            }

            var evidence = execute(kind, scenario == "no-connection" ? null : connection, scenario == "missing" ? null : transaction, transaction.Detach);

            Assert.IsNotNull(evidence);

            var expected = scenario == "invalid-action" || scenario == "probe-error"
                           ? DatabaseTransactionExecutionOutcome.Unverified
                           : DatabaseTransactionExecutionOutcome.TransactionUnavailable;

            Assert.AreEqual(expected, evidence.Outcome);
            Assert.AreEqual(string.Empty, transaction.Events);
            Assert.AreEqual(0, connection.SideEffects + other.SideEffects);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow(true, PgCompleted)]
        [DataRow(false, PgCompleted)]
        [DataRow(false, SqlCompleted)]
        [DataRow(true, "")]
        public void M2B202_ActionExceptionWithoutIndependentProofRemainsUnknown(bool commit, string message)
        {
            var execute = GetManagedAction();
            var kind = commit ? DatabaseTransactionActionKind.Commit : DatabaseTransactionActionKind.Rollback;
            var connection = new ProbeConnection();
            var transaction = new ProbeTransaction(connection) { ActionError = message };
            var reader = CreateReader();

            var evidence = execute(kind, connection, transaction, transaction.Detach);

            Assert.IsNotNull(evidence);
            Assert.AreEqual(DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown, evidence.Outcome);

            if (message.Length != 0)
            {
                Assert.IsTrue(evidence.Message.Contains(message));
            }

            var result = DatabaseTransactionActionCoordinator.ExecuteVerified(kind, reader, GetState, r => evidence, Disconnect, GetTimestamp);

            AssertM2Outcome(result, "ExecutionOutcomeUnknown", false, true);

            Assert.IsFalse(string.IsNullOrWhiteSpace(result.Message));
            Assert.IsFalse(result.DisconnectAttempted);
            Assert.AreEqual(0, reader.DisconnectCount);
            Assert.AreEqual(commit ? "C" : "R", transaction.Events);
            Assert.AreEqual(0, connection.SideEffects);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow(true, "none")]
        [DataRow(false, "none")]
        [DataRow(true, "detach")]
        [DataRow(false, "detach")]
        [DataRow(true, "dispose")]
        [DataRow(false, "dispose")]
        public void M2B203_NormalReturnConfirmsActionEvenWhenCleanupThrows(bool commit, string failure)
        {
            var execute = GetManagedAction();
            var kind = commit ? DatabaseTransactionActionKind.Commit : DatabaseTransactionActionKind.Rollback;
            var connection = new ProbeConnection();
            var transaction = new ProbeTransaction(connection) { CleanupFailure = failure };
            var reader = CreateReader();
            var evidence = execute(kind, connection, transaction, transaction.Detach);

            Assert.IsNotNull(evidence);
            Assert.AreEqual(DatabaseTransactionExecutionOutcome.ConfirmedSuccess, evidence.Outcome);
            Assert.AreEqual(commit ? "CDX" : "RDX", transaction.Events, "Action, detach and dispose must each run once, in order.");
            Assert.AreEqual(0, connection.SideEffects);

            if (failure != "none")
            {
                Assert.IsTrue(evidence.Message.Contains(PgCompleted), "Retain cleanup diagnostics separately from success.");
            }

            var result = DatabaseTransactionActionCoordinator.ExecuteVerified(kind, reader, GetState, r => evidence, Disconnect, GetTimestamp);

            AssertM2Outcome(result, "ConfirmedSuccess", true, false);

            Assert.AreEqual(evidence.Message, result.TransactionMessage);
            Assert.AreEqual(1, reader.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow(true, "ConfirmedSuccess", PgCompleted)]
        [DataRow(false, "ExecutionOutcomeUnknown", PgCompleted)]
        [DataRow(true, "TransactionUnavailable", "")]
        [DataRow(false, "FailedTransactionStillActive", "failed")]
        public void M2B204_FormHelperForwardsTypedEvidenceOnce(bool commit, string outcome, string message)
        {
            var type = typeof(DatabaseTransactionActionCoordinator).Assembly.GetType("JasonQuery.Core.Database.Connection.DatabaseTransactionActionHelper");

            Assert.IsNotNull(type);

            var method = type.GetMethod("ExecuteVerified", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);

            Assert.IsNotNull(method, "M2-C3: missing the verified form helper.");
            Assert.IsTrue(method.IsGenericMethodDefinition);

            var reader = CreateReader();
            var kind = commit ? DatabaseTransactionActionKind.Commit : DatabaseTransactionActionKind.Rollback;
            var evidence = new DatabaseTransactionExecutionResult((DatabaseTransactionExecutionOutcome)Enum.Parse(typeof(DatabaseTransactionExecutionOutcome), outcome), message);
            var callback = CreateM2VerifiedCallback<DatabaseTransactionExecutionResult>(evidence);

            var result = (DatabaseTransactionActionResult)method.MakeGenericMethod(typeof(FakeReader)).Invoke(null, new object[]
            {
                kind, reader, (Func<FakeReader, ConnectionState>)GetState, callback, (Func<FakeReader, bool>)Disconnect
            });

            var success = outcome == "ConfirmedSuccess";

            AssertM2Outcome(result, outcome, success, outcome == "TransactionUnavailable" || outcome == "ExecutionOutcomeUnknown");

            Assert.AreEqual(kind, result.ActionKind);
            Assert.AreEqual(message, result.TransactionMessage);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(success ? 1 : 0, reader.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("M2B2")]
        [TestCategory("Transaction")]
        [DataRow("TransactionUnavailable", false, true)]
        [DataRow("TransactionUnavailable", true, true)]
        [DataRow("ExecutionOutcomeUnknown", false, true)]
        [DataRow("ExecutionOutcomeUnknown", true, true)]
        [DataRow("FailedTransactionStillActive", true, false)]
        [DataRow("Unverified", true, false)]
        [DataRow("ConfirmedSuccess", true, false)]
        public void M2B205_RecoveryCloseNeedsConsentAndNeverChangesTheResult(string outcome, bool consent, bool eligible)
        {
            var reader = CreateReader();
            var result = ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, reader, outcome, PgCompleted);

            var method = typeof(DatabaseTransactionActionResult).GetMethod
            (
                "TryConfirmRecoveryClose",
                System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public,
                null, new[] { typeof(Func<bool>) }, null
            );

            Assert.IsNotNull(method, "M2-C4: missing the separate close-consent decision.");
            Assert.AreEqual(typeof(bool), method.ReturnType);

            var prompts = 0;
            Func<bool> confirm = () => { prompts++; return consent; };
            var allowed = (bool)method.Invoke(result, new object[] { confirm });

            Assert.AreEqual(eligible ? 1 : 0, prompts);
            Assert.AreEqual(eligible && consent, allowed);

            AssertM2Outcome(result, outcome, outcome == "ConfirmedSuccess", eligible);

            Assert.AreEqual(PgCompleted, result.TransactionMessage);
            Assert.AreEqual(1, reader.ExecuteCount);
            Assert.AreEqual(outcome == "ConfirmedSuccess" ? 1 : 0, reader.DisconnectCount);
            Assert.AreEqual(outcome == "ConfirmedSuccess", result.DisconnectAttempted);
        }

        private sealed class ProbeConnection : IDbConnection
        {
            public ConnectionState State { get; set; } = ConnectionState.Open;
            public int SideEffects { get; private set; }
            public string ConnectionString { get; set; }
            public int ConnectionTimeout => 0;
            public string Database => "probe";

            private Exception UnexpectedCall()
            {
                SideEffects++;
                return new InvalidOperationException("No connection changes or SQL are permitted.");
            }

            public IDbTransaction BeginTransaction() => throw UnexpectedCall();
            public IDbTransaction BeginTransaction(IsolationLevel il) => throw UnexpectedCall();
            public void ChangeDatabase(string databaseName) => throw UnexpectedCall();
            public IDbCommand CreateCommand() => throw UnexpectedCall();
            public void Open() => throw UnexpectedCall();
            public void Close() => throw UnexpectedCall();
            public void Dispose() => throw UnexpectedCall();
        }

        //Events record Commit (C), Rollback (R), detach (D) and Dispose (X).
        private sealed class ProbeTransaction : IDbTransaction
        {
            public IDbConnection Owner { get; set; }
            public bool ThrowOnProbe { get; set; }
            public string ActionError { get; set; }
            public string CleanupFailure { get; set; }
            public string Events { get; private set; } = string.Empty;
            public IsolationLevel IsolationLevel => System.Data.IsolationLevel.ReadCommitted;
            public IDbConnection Connection => ThrowOnProbe ? throw new InvalidOperationException("probe") : Owner;

            public ProbeTransaction(IDbConnection owner)
            {
                Owner = owner;
            }

            public void Commit() => Run("C");
            public void Rollback() => Run("R");
            public void Detach() => Cleanup("D", "detach");
            public void Dispose() => Cleanup("X", "dispose");

            private void Run(string action)
            {
                Events += action;

                if (ActionError != null)
                {
                    throw new InvalidOperationException(ActionError);
                }

                Owner = null;
            }

            private void Cleanup(string code, string stage)
            {
                Events += code;

                if (CleanupFailure == stage)
                {
                    throw new InvalidOperationException(PgCompleted);
                }
            }
        }

        //M2-G-A1: independent Recovery state, never the process instance in a unit test.
        private static object CreateGARecoveryState()
        {
            var type = typeof(DatabaseTransactionActionCoordinator).Assembly.GetType("JasonQuery.Core.Database.Transactions.TransactionRecoveryState");

            Assert.IsNotNull(type, "M2GA_EXPECT_RED: shared Recovery eligibility state is missing.");
            return Activator.CreateInstance(type, true);
        }

        private static System.Reflection.MethodInfo GAMethod(object state, string name, params Type[] parameters)
        {
            var method = state.GetType().GetMethod(name, System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, null, parameters, null);

            Assert.IsNotNull(method, "M2GA: missing Recovery state member " + name);
            return method;
        }

        private static bool GAIsRequired(object state)
        {
            var property = state.GetType().GetProperty("IsRequired", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);

            Assert.IsNotNull(property, "M2GA: missing read-only Recovery eligibility.");
            Assert.IsFalse(property.CanWrite, "Ordinary callers must not be able to clear Recovery.");

            return (bool)property.GetValue(state);
        }

        private static void GAObserve(object state, DatabaseTransactionExecutionOutcome outcome)
        {
            GAMethod(state, "Observe", typeof(DatabaseTransactionExecutionOutcome)).Invoke(state, new object[] { outcome });
        }

        private static DatabaseTransactionActionResult GAExecute(object state, DatabaseTransactionActionKind kind, Func<DatabaseTransactionActionResult> action)
        {
            return (DatabaseTransactionActionResult)GAMethod(state, "Execute", typeof(DatabaseTransactionActionKind), typeof(Func<DatabaseTransactionActionResult>)).Invoke(state, new object[] { kind, action });
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("Unverified", false)]
        [DataRow("ConfirmedSuccess", false)]
        [DataRow("FailedTransactionStillActive", false)]
        [DataRow("TransactionUnavailable", true)]
        [DataRow("ExecutionOutcomeUnknown", true)]
        public void M2GA101_OnlyTypedRecoveryEvidenceLatchesAndCannotBeClearedByLaterEvidence(string outcome, bool required)
        {
            var state = CreateGARecoveryState();

            Assert.IsFalse(GAIsRequired(state));

            GAObserve(state, (DatabaseTransactionExecutionOutcome)Enum.Parse(typeof(DatabaseTransactionExecutionOutcome), outcome));

            Assert.AreEqual(required, GAIsRequired(state));

            foreach (var later in new[] { DatabaseTransactionExecutionOutcome.Unverified, DatabaseTransactionExecutionOutcome.ConfirmedSuccess, DatabaseTransactionExecutionOutcome.FailedTransactionStillActive })
            {
                GAObserve(state, later);

                Assert.AreEqual(required, GAIsRequired(state), "Later evidence must not authorize a replacement transaction.");
            }

            Assert.IsFalse(GAIsRequired(CreateGARecoveryState()), "Unit tests use isolated state; the next process starts clean.");
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("TransactionUnavailable", true)]
        [DataRow("TransactionUnavailable", false)]
        [DataRow("ExecutionOutcomeUnknown", true)]
        [DataRow("ExecutionOutcomeUnknown", false)]
        public void M2GA102_RecoveryRejectsBothActionsBeforeReaderProbeOrCleanup(string outcome, bool retryCommit)
        {
            var state = CreateGARecoveryState();
            var originalReader = CreateReader();
            var original = GAExecute(state, DatabaseTransactionActionKind.Commit, () => ExecuteM2Verified(DatabaseTransactionActionKind.Commit, originalReader, outcome, PgCompleted));

            Assert.IsTrue(original.RequiresRecovery);
            Assert.IsTrue(GAIsRequired(state));
            Assert.AreEqual(1, originalReader.GetStateCount);
            Assert.AreEqual(1, originalReader.ExecuteCount);
            Assert.AreEqual(0, originalReader.DisconnectCount);

            var replacementReader = CreateReader();
            var kind = retryCommit ? DatabaseTransactionActionKind.Commit : DatabaseTransactionActionKind.Rollback;
            var blocked = GAExecute(state, kind, () => ExecuteM2Verified(kind, replacementReader, "ConfirmedSuccess", string.Empty));

            Assert.AreEqual(kind, blocked.ActionKind);
            Assert.IsFalse(blocked.WasAttempted);
            Assert.IsFalse(blocked.TransactionSucceeded);
            Assert.IsFalse(blocked.DisconnectAttempted);
            Assert.IsFalse(blocked.ShouldClearPendingState);
            Assert.AreEqual(DatabaseTransactionExecutionOutcome.Unverified, blocked.Outcome, "A blocked request has no new transaction evidence.");
            Assert.AreEqual(0, replacementReader.GetStateCount);
            Assert.AreEqual(0, replacementReader.ExecuteCount);
            Assert.AreEqual(0, replacementReader.DisconnectCount);
            Assert.IsTrue(GAIsRequired(state));
            Assert.AreEqual(outcome, original.Outcome.ToString());
            Assert.AreEqual(PgCompleted, original.TransactionMessage);
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("Unverified")]
        [DataRow("FailedTransactionStillActive")]
        [DataRow("ConfirmedSuccess")]
        public void M2GA103_NormalEvidenceDoesNotBlockNextExplicitAction(string outcome)
        {
            var state = CreateGARecoveryState();
            var reader = CreateReader();

            reader.DisconnectResult = false;

            var result = GAExecute(state, DatabaseTransactionActionKind.Commit, () => ExecuteM2Verified(DatabaseTransactionActionKind.Commit, reader, outcome, "diagnostic"));

            Assert.AreEqual(outcome, result.Outcome.ToString());
            Assert.AreEqual(outcome == "ConfirmedSuccess", result.TransactionSucceeded);
            Assert.IsFalse(GAIsRequired(state), "Confirmed success with failed cleanup is still success.");

            var next = CreateReader();
            var retry = GAExecute(state, DatabaseTransactionActionKind.Rollback, () => ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, next, "ConfirmedSuccess", string.Empty));

            Assert.IsTrue(retry.TransactionSucceeded);
            Assert.AreEqual(1, next.ExecuteCount);
            Assert.AreEqual(1, next.DisconnectCount);
        }

        [TestMethod]
        [TestCategory("M2GA1")]
        [TestCategory("Transaction")]
        [DataRow("TransactionUnavailable")]
        [DataRow("ExecutionOutcomeUnknown")]
        public void M2GA104_ConsentIsPerCloseRequestAndNeverReauthorizesTransaction(string outcome)
        {
            var state = CreateGARecoveryState();
            var confirm = GAMethod(state, "TryConfirmClose", typeof(Func<bool>));
            var prompts = 0;

            Func<bool> yes = () => { prompts++; return true; };
            Func<bool> no = () => { prompts++; return false; };

            Assert.IsFalse((bool)confirm.Invoke(state, new object[] { yes }));
            Assert.AreEqual(0, prompts);

            GAObserve(state, (DatabaseTransactionExecutionOutcome)Enum.Parse(typeof(DatabaseTransactionExecutionOutcome), outcome));

            Assert.IsFalse((bool)confirm.Invoke(state, new object[] { no }));
            Assert.IsTrue(GAIsRequired(state));
            Assert.IsTrue((bool)confirm.Invoke(state, new object[] { yes }));

            //A subsequent Save As or Browser close cancellation is local to that attempt.
            Assert.IsTrue(GAIsRequired(state));
            Assert.IsFalse((bool)confirm.Invoke(state, new object[] { no }));
            Assert.AreEqual(3, prompts);

            var reader = CreateReader();
            var blocked = GAExecute(state, DatabaseTransactionActionKind.Rollback, () => ExecuteM2Verified(DatabaseTransactionActionKind.Rollback, reader, "ConfirmedSuccess", string.Empty));

            Assert.IsFalse(blocked.WasAttempted);
            Assert.AreEqual(0, reader.GetStateCount);
            Assert.AreEqual(0, reader.ExecuteCount);
            Assert.AreEqual(0, reader.DisconnectCount);
        }

    }
}
