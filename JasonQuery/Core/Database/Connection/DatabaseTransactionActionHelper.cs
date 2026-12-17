using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using System;
using System.Data;

namespace JasonQuery.Core.Database.Connection
{
    internal static class DatabaseTransactionActionHelper
    {
        public static DatabaseTransactionActionResult ExecuteVerified<TReader>(DatabaseTransactionActionKind actionKind, TReader reader,
                                                                               Func<TReader, ConnectionState> getState, Func<TReader, DatabaseTransactionExecutionResult> executeTransaction,
                                                                               Func<TReader, bool> disconnect) where TReader : class
        {
            return DatabaseTransactionActionCoordinator.ExecuteVerified(actionKind, reader, getState, executeTransaction, disconnect,
                                                                         MyGlobal.DateTimeNowWithDateFormat);
        }

        internal static string GetDisplayMessage(DatabaseTransactionActionResult result)
        {
            //The verified outcome remains successful even when cleanup supplies diagnostic text.
            return result.TransactionSucceeded && !string.IsNullOrWhiteSpace(result.TransactionMessage)
                   ? result.Message + "\r\n" + result.TransactionMessage
                   : result.Message;
        }

        internal static string ReportTransactionRecovery(DatabaseTransactionActionResult result)
        {
            if (TraceLogger.IsEnabled)
            {
                LogRecoveryDiagnostic("RecoveryRequired", $"Action={result.ActionKind}; Outcome={result.Outcome}; Attempted={result.WasAttempted}; DisconnectAttempted={result.DisconnectAttempted}; Diagnostic={result.TransactionMessage}; Message={result.Message}");
            }

            var warning = GetRecoveryRequiredMessage();

            return GetDisplayMessage(result) + "\r\n\r\n" + warning + "\r\n\r\n" + GetRuntimeLogReportGuidance();
        }

        internal static string GetRecoveryRequiredMessage()
        {
            return LocalizationHelper.GetLanguageString("The final outcome of the original database transaction could not be verified. Do not retry the transaction or make further data changes until its state has been verified. Preserve any unsaved changes you need.", "Global", "Global", "msg", "TransactionRecoveryRequired", "Text");
        }

        internal static string GetRecoveryCloseConsentMessage()
        {
            return LocalizationHelper.GetLanguageString("The final outcome of the original database transaction could not be verified. Continuing to close JasonQuery will end the current connection. After reconnecting, verify the affected data. Do you want to continue closing JasonQuery?", "Global", "Global", "msg", "TransactionRecoveryCloseConsent", "Text");
        }

        internal static string GetRecoveryCleanupFailedMessage()
        {
            return LocalizationHelper.GetLanguageString("The current connection could not be completely released. The transaction outcome is still unverified. After JasonQuery closes, reconnect and verify the affected data.", "Global", "Global", "msg", "TransactionRecoveryCleanupFailed", "Text");
        }

        private static string GetRuntimeLogReportGuidance()
        {
            var option = LocalizationHelper.GetLanguageString("Enable Execution Logs (Advanced)", "form", "ConnectionForm", "object", "chkLog", "Text");
            var guidance = LocalizationHelper.GetLanguageString("If the problem persists, verify the transaction state and safely end the current connection. Select \"{RuntimeLogsOption}\" in the database connection window, reconnect, and reproduce the issue in a safe test environment. Review and remove sensitive information from the logs before submitting a GitHub issue. For security vulnerabilities, use private vulnerability reporting.", "Global", "Global", "msg", "RuntimeLogReportGuidance", "Text");

            return guidance.Replace("{RuntimeLogsOption}", option);
        }

        internal static void LogRecoveryDiagnostic(string action, string diagnostic)
        {
            try
            {
                if (TraceLogger.IsEnabled)
                {
                    TraceLogger.LogStage("Transaction", action, new TraceLogContext { Message = diagnostic });
                }
            }
            catch (Exception)
            {
                //Opt-in diagnostics must never prevent recovery reporting or safe exit.
            }
        }

        public static DatabaseTransactionActionResult TryCommitAndDisconnectResult<TReader>(TReader reader, Func<TReader, ConnectionState> getState,
                                                                                            Func<TReader, string> commit, Func<TReader, bool> disconnect) where TReader : class
        {
            return DatabaseTransactionActionCoordinator.Execute(DatabaseTransactionActionKind.Commit, reader, getState, commit, disconnect,
                                                                MyGlobal.DateTimeNowWithDateFormat);
        }

        public static DatabaseTransactionActionResult TryRollbackAndDisconnectResult<TReader>(TReader reader, Func<TReader, ConnectionState> getState,
                                                                                              Func<TReader, string> rollback, Func<TReader, bool> disconnect) where TReader : class
        {
            return DatabaseTransactionActionCoordinator.Execute(DatabaseTransactionActionKind.Rollback, reader, getState, rollback, disconnect,
                                                                MyGlobal.DateTimeNowWithDateFormat);
        }

        public static string TryCommitAndDisconnect<TReader>(TReader reader, Func<TReader, ConnectionState> getState, Func<TReader, string> commit, Func<TReader, bool> disconnect) where TReader : class
        {
            return TryCommitAndDisconnectResult(reader, getState, commit, disconnect).Message;
        }

        public static string TryRollbackAndDisconnect<TReader>(TReader reader, Func<TReader, ConnectionState> getState, Func<TReader, string> rollback, Func<TReader, bool> disconnect) where TReader : class
        {
            return TryRollbackAndDisconnectResult(reader, getState, rollback, disconnect).Message;
        }
    }
}
