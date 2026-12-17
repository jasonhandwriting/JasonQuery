using System;
using System.Data;

namespace JasonQuery.Core.Database.Transactions
{
    internal static class DatabaseTransactionActionCoordinator
    {
        private const string DisconnectFailureMessage = "ErrorMsg: The transaction was completed, but the database connection could not be closed.";

        public static DatabaseTransactionActionResult Execute<TReader>(DatabaseTransactionActionKind actionKind, TReader reader,
                                                                       Func<TReader, ConnectionState> getState, Func<TReader, string> executeTransaction,
                                                                       Func<TReader, bool> disconnect, Func<string> timestampProvider) where TReader : class
        {
            if (getState == null)
            {
                throw new ArgumentNullException(nameof(getState));
            }

            if (executeTransaction == null)
            {
                throw new ArgumentNullException(nameof(executeTransaction));
            }

            if (disconnect == null)
            {
                throw new ArgumentNullException(nameof(disconnect));
            }

            if (timestampProvider == null)
            {
                throw new ArgumentNullException(nameof(timestampProvider));
            }

            var timestamp = GetTimestamp(timestampProvider);
            var result = CreateBaseResult(actionKind);

            if (reader == null)
            {
                result.Message = BuildNotExecutedMessage(actionKind, "the database reader is not available", timestamp);
                return result;
            }

            ConnectionState state;

            try
            {
                state = getState(reader);
            }
            catch (Exception ex)
            {
                result.Message = BuildExceptionMessage(ex, timestamp);
                return result;
            }

            if (state != ConnectionState.Open)
            {
                result.Message = BuildNotExecutedMessage(actionKind, "the database connection is not open", timestamp);
                return result;
            }

            result.WasAttempted = true;

            string transactionMessage;

            try
            {
                transactionMessage = executeTransaction(reader) ?? string.Empty;
            }
            catch (Exception ex)
            {
                result.Message = BuildExceptionMessage(ex, timestamp);
                return result;
            }

            result.TransactionMessage = transactionMessage;

            if (!string.IsNullOrWhiteSpace(transactionMessage))
            {
                result.Message = BuildFailureMessage(transactionMessage, timestamp);
                return result;
            }

            result.TransactionSucceeded = true;
            result.DisconnectAttempted = true;

            try
            {
                result.DisconnectSucceeded = disconnect(reader);
            }
            catch (Exception ex)
            {
                result.DisconnectSucceeded = false;
                result.Message = BuildSuccessMessage(actionKind, timestamp) + "\r\n" + BuildExceptionMessage(ex, string.Empty);

                return result;
            }

            result.Message = BuildSuccessMessage(actionKind, timestamp);

            if (!result.DisconnectSucceeded)
            {
                result.Message += "\r\n" + DisconnectFailureMessage;
            }

            return result;
        }

        // The legacy string-based Execute path is intentionally unchanged.
        // This path requires explicit execution evidence and never infers success from a message.
        public static DatabaseTransactionActionResult ExecuteVerified<TReader>(DatabaseTransactionActionKind actionKind, TReader reader,
                                                                               Func<TReader, ConnectionState> getState, Func<TReader, DatabaseTransactionExecutionResult> executeTransaction,
                                                                               Func<TReader, bool> disconnect, Func<string> timestampProvider) where TReader : class
        {
            if (getState == null)
            {
                throw new ArgumentNullException(nameof(getState));
            }

            if (executeTransaction == null)
            {
                throw new ArgumentNullException(nameof(executeTransaction));
            }

            if (disconnect == null)
            {
                throw new ArgumentNullException(nameof(disconnect));
            }

            if (timestampProvider == null)
            {
                throw new ArgumentNullException(nameof(timestampProvider));
            }

            var timestamp = GetTimestamp(timestampProvider);
            var result = CreateBaseResult(actionKind);

            if (reader == null)
            {
                result.Message = BuildNotExecutedMessage(actionKind, "the database reader is not available", timestamp);
                return result;
            }

            ConnectionState state;

            try
            {
                state = getState(reader);
            }
            catch (Exception ex)
            {
                result.Message = BuildExceptionMessage(ex, timestamp);
                return result;
            }

            if (state != ConnectionState.Open)
            {
                result.Message = BuildNotExecutedMessage(actionKind, "the database connection is not open", timestamp);
                return result;
            }

            result.WasAttempted = true;

            DatabaseTransactionExecutionResult evidence;

            try
            {
                evidence = executeTransaction(reader);
            }
            catch (Exception ex)
            {
                result.Outcome = DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown;
                result.TransactionMessage = BuildExceptionMessage(ex, string.Empty);
                result.Message = BuildFailureMessage(result.TransactionMessage, timestamp);

                return result;
            }

            if (evidence == null)
            {
                result.Outcome = DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown;
                result.Message = BuildFailureMessage("ErrorMsg: No transaction execution evidence was returned.", timestamp);

                return result;
            }

            result.TransactionMessage = evidence.Message;

            result.Outcome = Enum.IsDefined(typeof(DatabaseTransactionExecutionOutcome), evidence.Outcome)
                             ? evidence.Outcome
                             : DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown;

            if (result.Outcome != DatabaseTransactionExecutionOutcome.ConfirmedSuccess)
            {
                var failureMessage = string.IsNullOrWhiteSpace(result.TransactionMessage)
                                     ? $"ErrorMsg: Transaction completion was not confirmed ({result.Outcome})."
                                     : result.TransactionMessage;

                result.Message = BuildFailureMessage(failureMessage, timestamp);
                return result;
            }

            result.TransactionSucceeded = true;
            result.DisconnectAttempted = true;

            try
            {
                result.DisconnectSucceeded = disconnect(reader);
            }
            catch (Exception ex)
            {
                result.DisconnectSucceeded = false;
                result.Message = BuildSuccessMessage(actionKind, timestamp) + "\r\n" + BuildExceptionMessage(ex, string.Empty);

                return result;
            }

            result.Message = BuildSuccessMessage(actionKind, timestamp);

            if (!result.DisconnectSucceeded)
            {
                result.Message += "\r\n" + DisconnectFailureMessage;
            }

            return result;
        }

        //Execute only the captured transaction. A normal return is evidence of completion; an exception during the action is not, even if its message says the transaction has completed.
        internal static DatabaseTransactionExecutionResult ExecuteManagedTransaction(DatabaseTransactionActionKind actionKind, IDbConnection connection,
                                                                                      IDbTransaction transaction, Action detach)
        {
            if (actionKind != DatabaseTransactionActionKind.Commit && actionKind != DatabaseTransactionActionKind.Rollback)
            {
                return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.Unverified, "ErrorMsg: Invalid transaction action.");
            }

            if (detach == null)
            {
                return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.Unverified, "ErrorMsg: The transaction cleanup callback is not available.");
            }

            if (connection == null || transaction == null)
            {
                return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.TransactionUnavailable, "ErrorMsg: The original connection or transaction is not available.");
            }

            try
            {
                if (connection.State != ConnectionState.Open || !ReferenceEquals(transaction.Connection, connection))
                {
                    return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.TransactionUnavailable, "ErrorMsg: The original transaction is no longer associated with the open connection.");
                }
            }
            catch (Exception ex)
            {
                return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.Unverified, BuildManagedTransactionDiagnostic("Transaction verification", ex));
            }

            try
            {
                if (actionKind == DatabaseTransactionActionKind.Commit)
                {
                    transaction.Commit();
                }
                else
                {
                    transaction.Rollback();
                }
            }
            catch (Exception ex)
            {
                //No independent completion evidence. Do not retry, detach, dispose, or disconnect.
                return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.ExecutionOutcomeUnknown, BuildManagedTransactionDiagnostic(GetActionText(actionKind), ex));
            }

            //The action returned normally. Cleanup must never change the confirmed outcome.
            //Attempt each cleanup independently so a failed detach cannot skip Dispose.
            var cleanupMessage = string.Empty;

            try
            {
                detach();
            }
            catch (Exception ex)
            {
                cleanupMessage = BuildManagedTransactionDiagnostic("Transaction detach", ex);
            }

            try
            {
                transaction.Dispose();
            }
            catch (Exception ex)
            {
                var disposeMessage = BuildManagedTransactionDiagnostic("Transaction disposal", ex);

                cleanupMessage = string.IsNullOrEmpty(cleanupMessage) ? disposeMessage : cleanupMessage + "\r\n" + disposeMessage;
            }

            return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.ConfirmedSuccess, cleanupMessage);
        }

        private static string BuildManagedTransactionDiagnostic(string stage, Exception exception)
        {
            var message = string.IsNullOrWhiteSpace(exception.Message) ? exception.GetType().Name : exception.Message;
            var diagnostic = $"ErrorMsg: {stage}: {message}";

            return exception is System.Data.Common.DbException dbException
                   ? $"ErrorCode: {dbException.ErrorCode}\r\n{diagnostic}"
                   : diagnostic;
        }

        private static DatabaseTransactionActionResult CreateBaseResult(DatabaseTransactionActionKind actionKind)
        {
            return new DatabaseTransactionActionResult
            {
                ActionKind = actionKind,
                DisconnectSucceeded = false
            };
        }

        private static string GetTimestamp(Func<string> timestampProvider)
        {
            try
            {
                return timestampProvider() ?? string.Empty;
            }
            catch (Exception)
            {
                return string.Empty;
            }
        }

        private static string BuildNotExecutedMessage(DatabaseTransactionActionKind actionKind, string reason, string timestamp)
        {
            var actionText = GetActionText(actionKind);
            var message = $"ErrorMsg: {actionText} was not executed because {reason}.";

            return AppendTimestamp(message, timestamp);
        }

        private static string BuildFailureMessage(string transactionMessage, string timestamp)
        {
            return AppendTimestamp(transactionMessage.Trim(), timestamp);
        }

        private static string BuildSuccessMessage(DatabaseTransactionActionKind actionKind, string timestamp)
        {
            var actionText = GetActionText(actionKind);

            return string.IsNullOrWhiteSpace(timestamp) ? $"{actionText} executed." : $"{actionText} executed at {timestamp}";
        }

        private static string BuildExceptionMessage(Exception exception, string timestamp)
        {
            var message = $"ErrorMsg: {exception?.Message ?? "Unknown transaction error."}";

            return AppendTimestamp(message, timestamp);
        }

        private static string AppendTimestamp(string message, string timestamp)
        {
            if (string.IsNullOrWhiteSpace(timestamp))
            {
                return message ?? string.Empty;
            }

            return $"{message} {timestamp}".Trim();
        }

        private static string GetActionText(DatabaseTransactionActionKind actionKind)
        {
            return actionKind == DatabaseTransactionActionKind.Rollback ? "Rollback" : "Commit";
        }
    }
}
