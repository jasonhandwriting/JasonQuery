using System;
using System.Threading;

namespace JasonQuery.Core.Database.Execution
{
    internal enum QueryExecutionHandoffState
    {
        None,
        CompletionReceived
    }

    internal enum QueryExecutionMessageKind
    {
        None,
        Error,
        Cancel,
        NonQuery,
        NonQuery0Row
    }

    //One request belongs to one successfully started Reader worker, never to a control or global batch flag.
    internal sealed class QueryExecutionRequest
    {
        private int _cancellationRequested;
        private int _providerCancellationConfirmed;
        private bool _nonQueryHistoryNotePublished;

        internal QueryExecutionRequest(string payload, string executedSql, bool isQuery, string userCancellationNote)
        {
            Payload = payload ?? string.Empty;
            ExecutedSql = executedSql ?? string.Empty;
            IsQuery = isQuery;
            UserCancellationNote = string.IsNullOrWhiteSpace(userCancellationNote) ? QueryExecutionHistoryPolicy.UserCancellationNote : userCancellationNote;
        }

        internal string Payload { get; }
        internal string ExecutedSql { get; }
        internal bool IsQuery { get; }
        internal string UserCancellationNote { get; }
        internal bool IsCancellationRequested => Volatile.Read(ref _cancellationRequested) != 0;
        internal bool ProviderCancellationConfirmed => Volatile.Read(ref _providerCancellationConfirmed) != 0;

        //Only the worker writes this history receipt. The UI reads it after the worker has exited.
        internal bool NonQueryHistoryNotePublished => _nonQueryHistoryNotePublished;

        internal void RequestCancellation()
        {
            Interlocked.Exchange(ref _cancellationRequested, 1);
        }

        internal void ObserveProviderCancellation(bool providerConfirmed)
        {
            if (providerConfirmed && IsCancellationRequested)
            {
                Interlocked.Exchange(ref _providerCancellationConfirmed, 1);
            }
        }

        internal string PrepareNonQueryHistoryMessage(string message)
        {
            return QueryExecutionHistoryPolicy.AddUserCancellationNote(message, IsCancellationRequested && !_nonQueryHistoryNotePublished, UserCancellationNote);
        }

        internal void MarkNonQueryHistoryMessagePublished(string message)
        {
            if (IsCancellationRequested && QueryExecutionHistoryPolicy.HasUserCancellationNote(message, UserCancellationNote))
            {
                _nonQueryHistoryNotePublished = true;
            }
        }
    }

    internal static class QueryExecutionHistoryPolicy
    {
        internal const string UserCancellationNote = "Cancellation requested by user (Cancel button).";
        internal const string NonQueryRequestOnlyNote = "Cancellation request only; actual statement results are recorded separately.";
        internal const string NonQueryOutcomeUnconfirmedNote = "Database statement outcome was not confirmed.";

        internal static string ResolveResult(QueryExecutionMessageKind kind, bool cancellationRequested, bool isQuery)
        {
            if (kind == QueryExecutionMessageKind.Error)
            {
                return "Error";
            }

            if (kind == QueryExecutionMessageKind.Cancel || (kind == QueryExecutionMessageKind.None && cancellationRequested))
            {
                return "Cancel";
            }

            return "Complete";
        }

        internal static QueryExecutionMessageKind ResolveHistoryKind(QueryExecutionMessageKind kind, bool providerCancellationConfirmed)
        {
            //Keep the original provider error path for transaction/error recovery.
            //Only History may classify a specifically confirmed interrupted command as Cancel.
            return kind == QueryExecutionMessageKind.Error && providerCancellationConfirmed ? QueryExecutionMessageKind.Cancel : kind;
        }

        internal static bool HasUserCancellationNote(string message, string cancellationNote)
        {
            if (string.IsNullOrEmpty(message) || string.IsNullOrWhiteSpace(cancellationNote))
            {
                return false;
            }

            foreach (var line in message.Split(new[] { "\r\n", "\n", "\r" }, StringSplitOptions.None))
            {
                if (string.Equals(line, cancellationNote, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        internal static string AddUserCancellationNote(string message, bool cancellationRequested, string cancellationNote)
        {
            message = message ?? string.Empty;
            cancellationNote = string.IsNullOrWhiteSpace(cancellationNote) ? UserCancellationNote : cancellationNote;

            if (!cancellationRequested || HasUserCancellationNote(message, cancellationNote))
            {
                return message;
            }

            return string.IsNullOrEmpty(message) ? cancellationNote : message + "\r\n" + cancellationNote;
        }
    }
}
