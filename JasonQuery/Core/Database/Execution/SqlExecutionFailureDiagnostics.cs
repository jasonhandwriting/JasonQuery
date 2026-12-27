using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Logging;
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text;
using System.Threading;

namespace JasonQuery.Core.Database.Execution
{
    internal enum SqlExecutionFailureStage
    {
        Unknown,
        QueryPreparationOrThreadStart,
        ReaderQuery,
        ReaderPagedQuery,
        ReaderNonQuery,
        CancellationRequest,
        ResultLoading,
        CompletionNotification
    }

    internal sealed class SqlExecutionFailureContext
    {
        public DataSourceType Provider { get; set; }
        public SqlExecutionFailureStage Stage { get; set; }
        public string TabIdentity { get; set; }
        public int? BatchStatementNumber { get; set; }
        public long? ElapsedMilliseconds { get; set; }
        public bool? PendingTransaction { get; set; }
        public bool? RecoveryRequired { get; set; }
    }

    //An observation of a failed boundary, not a receipt for SQL execution or a transaction.
    internal static class SqlExecutionFailureDiagnostics
    {
        private const int MaxExceptionDepth = 4;
        private const int MaxFramesPerException = 12;
        private const int MaxMessageLength = 8192;
        private const string Unknown = "Unknown";

        internal static long? CaptureStartTimestamp()
        {
            try
            {
                return Stopwatch.GetTimestamp();
            }
            catch (Exception)
            {
                return null;
            }
        }

        internal static void Report(Exception exception, DataSourceType provider, SqlExecutionFailureStage stage,
                                    string tabIdentity = null, int? batchStatementNumber = null, long? startedTimestamp = null,
                                    Func<string> getTabIdentity = null)
        {
            try
            {
                if (exception == null || exception is ThreadAbortException || !TraceLogger.IsEnabled)
                {
                    return;
                }

                //Each optional observation is independent and may be unavailable.
                var context = new SqlExecutionFailureContext
                {
                    Provider = provider,
                    Stage = stage,
                    TabIdentity = getTabIdentity == null ? tabIdentity : ObserveTabIdentity(getTabIdentity),
                    BatchStatementNumber = batchStatementNumber,
                    ElapsedMilliseconds = ObserveElapsedMilliseconds(startedTimestamp),
                    PendingTransaction = ObserveFlag(() => AppConfigHelper.IsNotCommitYet),
                    RecoveryRequired = ObserveFlag(() => TransactionRecoveryState.Current.IsRequired)
                };

                TryReport(exception, context, TraceLogger.LogSqlExecutionFailure);
            }
            catch (Exception)
            {
                //Logging must never replace the original failure or change execution/transaction state.
            }
        }

        internal static bool TryReport(Exception exception, SqlExecutionFailureContext context, Action<string> sink)
        {
            if (exception == null || sink == null)
            {
                return false;
            }

            try
            {
                sink(BuildSafeMessage(exception, context));
                //The sink accepted the call; this is not confirmation of a durable file write.
                return true;
            }
            catch (Exception)
            {
                //Best-effort only. Never retry or report a logging failure recursively.
                return false;
            }
        }

        internal static string BuildSafeMessage(Exception exception, SqlExecutionFailureContext context)
        {
            var sb = new StringBuilder();

            sb.Append("Provider=").Append(context == null || context.Provider == DataSourceType.None || !Enum.IsDefined(typeof(DataSourceType), context.Provider) ? Unknown : context.Provider.ToString());
            sb.Append("; Stage=").Append(context == null || !Enum.IsDefined(typeof(SqlExecutionFailureStage), context.Stage) ? Unknown : context.Stage.ToString());
            sb.Append("; Tab=").Append(ValidateTabIdentity(context?.TabIdentity) ?? Unknown);
            sb.Append("; BatchStatement=").Append(context?.BatchStatementNumber > 0 ? context.BatchStatementNumber.Value.ToString(CultureInfo.InvariantCulture) : Unknown);
            sb.Append("; ElapsedMs=").Append(context?.ElapsedMilliseconds >= 0 ? context.ElapsedMilliseconds.Value.ToString(CultureInfo.InvariantCulture) : Unknown);
            sb.Append("; PendingTransaction=").Append(context?.PendingTransaction?.ToString() ?? Unknown);
            sb.Append("; RecoveryRequired=").Append(context?.RecoveryRequired?.ToString() ?? Unknown);

            var current = exception;

            for (var depth = 0; current != null && depth < MaxExceptionDepth && sb.Length < MaxMessageLength; depth++)
            {
                sb.AppendLine();
                sb.Append("Exception[").Append(depth.ToString(CultureInfo.InvariantCulture)).Append("]=");
                sb.Append(SafeSymbol(current.GetType().FullName, 256));
                sb.Append("; HResult=0x").Append(unchecked((uint)current.HResult).ToString("X8", CultureInfo.InvariantCulture));

                AppendStackFrames(sb, current);

                current = current.InnerException;
            }

            if (current != null && sb.Length < MaxMessageLength)
            {
                sb.AppendLine().Append("InnerException chain truncated");
            }

            return sb.Length <= MaxMessageLength ? sb.ToString() : sb.ToString(0, MaxMessageLength);
        }

        private static void AppendStackFrames(StringBuilder sb, Exception exception)
        {
            try
            {
                //Read CLR frame metadata, not exception.Message, exception.Data or exception.ToString().
                var trace = new StackTrace(exception, true);
                var frameCount = Math.Min(trace.FrameCount, MaxFramesPerException);

                for (var i = 0; i < frameCount && sb.Length < MaxMessageLength; i++)
                {
                    var frame = trace.GetFrame(i);
                    var method = frame?.GetMethod();

                    if (method == null)
                    {
                        continue;
                    }

                    sb.AppendLine().Append("  at ");
                    sb.Append(SafeSymbol(method.DeclaringType?.FullName, 256));
                    sb.Append('.').Append(SafeSymbol(method.Name, 128));

                    var source = frame.GetFileName();
                    var sourceName = string.IsNullOrEmpty(source) ? null : Path.GetFileName(source);
                    var line = frame.GetFileLineNumber();

                    if (!string.IsNullOrEmpty(sourceName) && line > 0)
                    {
                        sb.Append(" (").Append(SafeSymbol(sourceName, 128));
                        sb.Append(':').Append(line.ToString(CultureInfo.InvariantCulture)).Append(')');
                    }
                }

                if (trace.FrameCount > frameCount && sb.Length < MaxMessageLength)
                {
                    sb.AppendLine().Append("  Stack frames truncated");
                }
            }
            catch (Exception)
            {
                //Method/symbol information is optional, especially on deployment without PDBs.
                if (sb.Length < MaxMessageLength)
                {
                    sb.AppendLine().Append("  Stack metadata unavailable");
                }
            }
        }

        private static string SafeSymbol(string value, int maxLength)
        {
            if (string.IsNullOrEmpty(value))
            {
                return Unknown;
            }

            var length = Math.Min(value.Length, maxLength);
            var sb = new StringBuilder(length);

            for (var i = 0; i < length; i++)
            {
                var ch = value[i];

                //Avoid control characters and path separators, even in metadata names.
                sb.Append(char.IsLetterOrDigit(ch) || "._+`<>-$".IndexOf(ch) >= 0 ? ch : '?');
            }

            return sb.ToString();
        }

        private static string ValidateTabIdentity(string value)
        {
            if (value == null || value.Length != 17)
            {
                return null;
            }

            foreach (var ch in value)
            {
                if (ch < '0' || ch > '9')
                {
                    return null;
                }
            }

            return value;
        }

        private static string ObserveTabIdentity(Func<string> getValue)
        {
            try
            {
                return ValidateTabIdentity(getValue());
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static bool? ObserveFlag(Func<bool> getValue)
        {
            try
            {
                return getValue();
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static long? ObserveElapsedMilliseconds(long? startedTimestamp)
        {
            if (!startedTimestamp.HasValue)
            {
                return null;
            }

            try
            {
                var now = Stopwatch.GetTimestamp();

                if (now < startedTimestamp.Value)
                {
                    return null;
                }

                var elapsed = (now - startedTimestamp.Value) * 1000.0 / Stopwatch.Frequency;

                return elapsed >= 0 && elapsed < long.MaxValue ? (long?)elapsed : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
