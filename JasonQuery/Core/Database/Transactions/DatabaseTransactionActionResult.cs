using System;
using System.Threading;

namespace JasonQuery.Core.Database.Transactions
{
    internal sealed class DatabaseTransactionActionResult
    {
        public DatabaseTransactionActionKind ActionKind { get; set; }

        public bool WasAttempted { get; set; }

        public bool TransactionSucceeded { get; set; }

        public bool DisconnectAttempted { get; set; }

        public bool DisconnectSucceeded { get; set; }

        public string TransactionMessage { get; set; } = string.Empty;

        public string Message { get; set; } = string.Empty;

        // Only ExecuteVerified supplies this evidence. Legacy Execute retains its original success contract.
        public DatabaseTransactionExecutionOutcome Outcome { get; internal set; }

        public bool RequiresRecovery
        {
            get
            {
                return Outcome == DatabaseTransactionExecutionOutcome.TransactionUnavailable
                       || Outcome == DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown;
            }
        }

        internal bool TryConfirmRecoveryClose(Func<bool> confirm)
        {
            //Consent authorizes application close only. It does not change transaction evidence.
            return RequiresRecovery && confirm != null && confirm();
        }

        public bool ShouldClearPendingState
        {
            get
            {
                return TransactionSucceeded;
            }
        }

        public bool ShouldKeepPendingState
        {
            get
            {
                return !TransactionSucceeded;
            }
        }
    }

    //Process lifetime only. Recovery cannot be cleared by later evidence, reconnect or close cancellation.
    internal sealed class TransactionRecoveryState
    {
        internal const string BlockedMessage = "ErrorMsg: Database work was not executed because transaction recovery is required.";

        internal static TransactionRecoveryState Current { get; } = new TransactionRecoveryState();

        private int _required;

        internal bool IsRequired => Volatile.Read(ref _required) != 0;

        internal void Observe(DatabaseTransactionExecutionOutcome outcome)
        {
            if (outcome == DatabaseTransactionExecutionOutcome.TransactionUnavailable || outcome == DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown)
            {
                Interlocked.Exchange(ref _required, 1);
            }
        }

        internal DatabaseTransactionActionResult Execute(DatabaseTransactionActionKind actionKind, Func<DatabaseTransactionActionResult> execute)
        {
            if (IsRequired)
            {
                //No new attempt or evidence. The original Recovery remains in effect.
                return new DatabaseTransactionActionResult
                {
                    ActionKind = actionKind,
                    Message = BlockedMessage
                };
            }

            var result = execute();

            Observe(result.Outcome);

            return result;
        }

        internal bool TryConfirmClose(Func<bool> confirm)
        {
            //Consent is for this close request only, never a state reset.
            return IsRequired && confirm != null && confirm();
        }
    }

    internal enum DatabaseTransactionExecutionOutcome
    {
        Unverified = 0,
        ConfirmedSuccess,
        FailedTransactionStillActive,
        TransactionUnavailable,
        ExecutionOutcomeUnknown
    }

    internal sealed class DatabaseTransactionExecutionResult
    {
        public DatabaseTransactionExecutionOutcome Outcome { get; }

        public string Message { get; }

        public DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome outcome, string message)
        {
            Outcome = outcome;
            Message = message ?? string.Empty;
        }
    }
}
