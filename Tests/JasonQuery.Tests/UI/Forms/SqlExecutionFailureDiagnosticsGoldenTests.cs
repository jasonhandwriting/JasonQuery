using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    /// <summary>
    /// QEXEC-B: diagnostics must be opt-in, bounded, non-throwing, and independent of SQL outcome.
    /// Reflection allows the contract tests to compile before the production helper exists.
    /// Source checks protect wiring; they do not simulate the database providers.
    /// </summary>
    [TestClass]
    [TestCategory("QEXECB")]
    public sealed class SqlExecutionFailureDiagnosticsGoldenTests
    {
        private const string HelperName = "JasonQuery.Core.Database.Execution.SqlExecutionFailureDiagnostics";
        private const string ContextName = "JasonQuery.Core.Database.Execution.SqlExecutionFailureContext";
        private const string TabId = "20261227123045123";
        private const string Secret = "QEXEC_TEST_ONLY_SENSITIVE_MARKER";
        private static readonly string[] Providers = { "Oracle", "PostgreSql", "SqlServer", "MySql" };
        private static readonly string[] ProviderExceptions = { "OracleException", "PgSqlException", "SqlException", "MySqlException" };

        private static Type RequireType(string name)
        {
            var type = typeof(QueryForm).Assembly.GetType(name, false);

            Assert.IsNotNull(type, "QEXECB_EXPECT_RED: missing " + name);
            return type;
        }

        private static object CreateContext(string provider = "MySql", string stage = "ReaderNonQuery", string tabId = TabId,
                                            int? batchStatementNumber = 2, long? elapsedMilliseconds = 120,
                                            bool? pendingTransaction = true, bool? recoveryRequired = false)
        {
            var type = RequireType(ContextName);
            var context = Activator.CreateInstance(type, true);

            SetEnum(context, "Provider", provider);
            SetEnum(context, "Stage", stage);

            Set(context, "TabIdentity", tabId);
            Set(context, "BatchStatementNumber", batchStatementNumber);
            Set(context, "ElapsedMilliseconds", elapsedMilliseconds);
            Set(context, "PendingTransaction", pendingTransaction);
            Set(context, "RecoveryRequired", recoveryRequired);

            return context;
        }

        private static PropertyInfo RequireProperty(object context, string name)
        {
            var property = context.GetType().GetProperty(name, BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance);

            Assert.IsNotNull(property, "Missing diagnostic context property " + name);
            return property;
        }

        private static void Set(object context, string name, object value)
        {
            RequireProperty(context, name).SetValue(context, value);
        }

        private static void SetEnum(object context, string name, string value)
        {
            var property = RequireProperty(context, name);

            Assert.IsTrue(property.PropertyType.IsEnum, name + " must use a bounded enum.");

            property.SetValue(context, Enum.Parse(property.PropertyType, value));
        }

        private static MethodInfo RequireMethod(string name, Type returnType, params Type[] parameters)
        {
            var method = RequireType(HelperName).GetMethod
            (
                name,
                BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static,
                null,
                parameters,
                null
            );

            Assert.IsNotNull(method, "QEXECB_EXPECT_RED: missing " + name);
            Assert.AreEqual(returnType, method.ReturnType);

            return method;
        }

        private static string BuildMessage(Exception exception, object context)
        {
            var method = RequireMethod("BuildSafeMessage", typeof(string), typeof(Exception), context.GetType());

            return (string)method.Invoke(null, new[] { (object)exception, context });
        }

        private static bool TryReport(Exception exception, object context, Action<string> sink)
        {
            var method = RequireMethod("TryReport", typeof(bool), typeof(Exception), context.GetType(), typeof(Action<string>));

            return (bool)method.Invoke(null, new[] { (object)exception, context, sink });
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void ThrowSensitiveInnerException()
        {
            var ex = new InvalidOperationException("Password=" + Secret + "; SQL=SELECT sensitive_value");

            ex.Data["RawConnectionString"] = Secret;
            throw ex;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static Exception MakeCaughtException()
        {
            try
            {
                try
                {
                    ThrowSensitiveInnerException();
                }
                catch (InvalidOperationException ex)
                {
                    throw new ApplicationException("ConnectionString=" + Secret, ex);
                }
            }
            catch (ApplicationException ex)
            {
                return ex;
            }

            Assert.Fail("Test fixture must capture a thrown exception.");
            return null;
        }

        private static string ReadSource(string relative)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, "JasonQuery", relative);

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate JasonQuery source " + relative + ". Run tests from solution working tree.");
            return string.Empty;
        }

        //All checked members have a unique declaration in their source file. Stop at the next declaration, rather than counting braces in interpolated strings. Whitespace and line-ending independent.
        private static string Member(string source, string name)
        {
            var match = Regex.Match(source, @"(?m)^\s*(?:public|private|internal|protected)\s+(?:static\s+)?[\w<>.]+\s+" + Regex.Escape(name) + @"\s*\(");

            Assert.IsTrue(match.Success, "Cannot locate member " + name);

            var tail = source.Substring(match.Index + match.Length);
            var next = Regex.Match(tail, @"(?m)^\s*(?:public|private|internal|protected)\s+(?:static\s+)?[\w<>.]+\s+\w+\s*\(");

            return next.Success ? tail.Substring(0, next.Index) : tail;
        }

        private static string Reader(int index, string method)
        {
            return Member(ReadSource(Path.Combine("Database", "Providers", "Readers", Providers[index] + "Reader.cs")), method);
        }

        private static bool HasCatch(string member, string type)
        {
            return Regex.IsMatch(member, @"catch\s*\(\s*" + Regex.Escape(type) + @"(?:\s+\w+)?\s*\)");
        }

        private static string SimpleCatch(string member, string type)
        {
            var matches = Regex.Matches(member, @"catch\s*\(\s*" + Regex.Escape(type) + @"\s+ex\s*\)\s*\{(?<body>[^{}]*)\}");

            Assert.IsTrue(matches.Count > 0, "Cannot locate simple catch for " + type);

            //ExecuteNonQuery may contain other, nested catches. The final matching catch is the outer execution handler.
            return matches[matches.Count - 1].Groups["body"].Value;
        }

        private static void RequireReport(string body, string stage)
        {
            Assert.IsTrue(Regex.IsMatch(body, @"SqlExecutionFailureDiagnostics\s*\.\s*Report\s*\("), "QEXECB_EXPECT_RED: exception must report through the narrow diagnostic helper: " + stage);
            Assert.IsTrue(Regex.IsMatch(body, @"SqlExecutionFailureStage\s*\.\s*" + Regex.Escape(stage) + @"\b"), "Missing exact diagnostic stage " + stage);
        }

        private static void VerifyReaderWiring(string method, string stage)
        {
            for (var index = 0; index < Providers.Length; index++)
            {
                var member = Reader(index, method);

                foreach (var type in new[] { "InvalidOperationException", "ExternalException", "Exception" })
                {
                    var body = SimpleCatch(member, type);

                    RequireReport(body, stage);

                    Assert.IsTrue(body.Contains("errorMessage"), "Existing error publication must remain.");
                }

                Assert.AreEqual(3, Regex.Matches(member, @"SqlExecutionFailureDiagnostics\s*\.\s*Report\s*\(").Count, Providers[index] + " " + method + ": do not add reports to ordinary provider or abort catches.");
            }
        }

        [TestMethod]
        public void QEXECB01_ExistingReaderProviderErrorsAbortAndCompletionRoutesRemain()
        {
            for (var index = 0; index < Providers.Length; index++)
            {
                foreach (var method in new[] { "ExecuteQuery", "ExecuteQueryPaged", "ExecuteNonQuery" })
                {
                    var member = Reader(index, method);

                    Assert.IsTrue(HasCatch(member, ProviderExceptions[index]));
                    Assert.IsTrue(HasCatch(member, "ThreadAbortException"));
                    Assert.IsTrue(HasCatch(member, "InvalidOperationException"));
                    Assert.IsTrue(HasCatch(member, "ExternalException"));
                    Assert.IsTrue(HasCatch(member, "Exception"));

                    var publish = member.LastIndexOf("PublishSqlExecuteErrorIfNeeded", StringComparison.Ordinal);
                    var complete = member.LastIndexOf("NotifyQueryCompleted", StringComparison.Ordinal);

                    Assert.IsTrue(publish >= 0 && complete > publish, Providers[index] + " " + method);
                }
            }
        }

        [TestMethod]
        public void QEXECB02_ExistingHostErrorAndCancellationRoutesRemain()
        {
            var source = ReadSource(Path.Combine("UI", "Forms", "QueryForm.cs"));
            var execute = Member(source, "ExecuteQuery");
            var cancel = Member(source, "btnCancelQuery_Click");
            var complete = Member(source, "QueryCompleted");

            Assert.IsTrue(execute.Contains("TryPrepareQueryExecutionReader"));
            Assert.IsTrue(execute.Contains("StartQueryExecutionThread"));
            Assert.IsTrue(execute.Contains("ShowExceptionMessage"));
            Assert.IsTrue(cancel.Contains("InterruptQuery"));
            Assert.IsTrue(cancel.Contains("ShowExceptionMessage"));
            Assert.IsTrue(complete.Contains("BindDataGridHandler"));
            Assert.IsTrue(complete.Contains("_queryStatus"));
        }

        [TestMethod]
        public void QEXECB03_ExistingTraceLoggerRetainsOptInAndNormalExceptionRoute()
        {
            var logger = ReadSource(Path.Combine("Core", "Logging", "TraceLogger.cs"));
            var member = Member(logger, "LogError");

            Assert.IsTrue(member.Contains("AppConfigHelper.HasGenerateLogFile"));
            Assert.IsTrue(member.Contains("BuildExceptionLogMessage"));
            Assert.IsTrue(member.Contains("WriteEntryUnsafe"));
        }

        [TestMethod]
        public void QEXECB04_SafeSnapshotCapturesExactStageProviderTabAndObservedMetadata()
        {
            var context = CreateContext();
            var message = BuildMessage(MakeCaughtException(), context);

            foreach (var expected in new[]
            {
                "Provider=MySql", "Stage=ReaderNonQuery", "Tab=" + TabId,
                "BatchStatement=2", "ElapsedMs=120", "PendingTransaction=True", "RecoveryRequired=False",
                typeof(ApplicationException).FullName, typeof(InvalidOperationException).FullName
            })
            {
                Assert.Contains(expected, message);
            }

            Assert.Contains("HResult=", message);

            Assert.IsFalse(message.Contains("TX_CLOSED"), "Diagnostic metadata must not synthesize a transaction receipt.");
            Assert.IsFalse(message.Contains("TX_PENDING"), "Diagnostic metadata must not synthesize a transaction receipt.");
        }

        [TestMethod]
        public void QEXECB05_UnsafeExceptionTextAndDataNeverEnterDiagnosticSnapshot()
        {
            var message = BuildMessage(MakeCaughtException(), CreateContext());

            Assert.IsFalse(message.Contains(Secret));
            Assert.IsFalse(message.Contains("Password="));
            Assert.IsFalse(message.Contains("ConnectionString="));
            Assert.IsFalse(message.Contains("SELECT sensitive_value"));
            Assert.IsFalse(message.Contains("RawConnectionString"));

            Assert.Contains(nameof(ThrowSensitiveInnerException), message);

            Exception deep = new InvalidOperationException(Secret);

            for (var index = 0; index < 100; index++)
            {
                deep = new ApplicationException(Secret, deep);
            }

            var bounded = BuildMessage(deep, CreateContext());

            Assert.IsFalse(bounded.Contains(Secret));
            Assert.IsTrue(bounded.Length <= 8192, "Diagnostic output must have a practical upper bound.");
        }

        [TestMethod]
        public void QEXECB06_InvalidTabAndMissingObservationsDoNotInventValues()
        {
            var context = CreateContext(tabId: Secret + "\r\nInjected=1", batchStatementNumber: null, elapsedMilliseconds: null, pendingTransaction: null, recoveryRequired: null);

            var message = BuildMessage(new InvalidOperationException(Secret), context);

            Assert.IsFalse(message.Contains(Secret));
            Assert.IsFalse(message.Contains("Injected=1"));

            foreach (var expected in new[] { "Tab=Unknown", "BatchStatement=Unknown", "ElapsedMs=Unknown", "PendingTransaction=Unknown", "RecoveryRequired=Unknown" })
            {
                Assert.Contains(expected, message);
            }
        }

        [TestMethod]
        public void QEXECB07_DiagnosticSinkFailureIsContainedAndNeverRetries()
        {
            var context = CreateContext();
            var exception = MakeCaughtException();
            var calls = 0;
            string captured = null;

            Assert.IsTrue(TryReport(exception, context, message =>
            {
                calls++;
                captured = message;
            }));

            Assert.AreEqual(1, calls);
            Assert.IsFalse(string.IsNullOrEmpty(captured));
            Assert.IsFalse(captured.Contains(Secret));

            Assert.IsFalse(TryReport(exception, context, message =>
            {
                calls++;
                throw new IOException("Simulated diagnostic sink failure");
            }));

            Assert.AreEqual(2, calls, "Logging failure must not trigger a retry.");
            Assert.IsFalse(TryReport(null, context, message => calls++));
            Assert.IsFalse(TryReport(exception, context, null));
            Assert.AreEqual(2, calls);
        }

        [TestMethod]
        public void QEXECB08_AllFourQueryReadersReportUnexpectedExecutionExceptions()
        {
            VerifyReaderWiring("ExecuteQuery", "ReaderQuery");
        }

        [TestMethod]
        public void QEXECB09_AllFourPagedReadersReportUnexpectedExecutionExceptions()
        {
            VerifyReaderWiring("ExecuteQueryPaged", "ReaderPagedQuery");
        }

        [TestMethod]
        public void QEXECB10_AllFourNonQueryReadersReportUnexpectedExecutionExceptions()
        {
            VerifyReaderWiring("ExecuteNonQuery", "ReaderNonQuery");
        }

        [TestMethod]
        public void QEXECB11_HostAndResultLoadingReportWithoutReplacingExistingErrorRoutes()
        {
            var source = ReadSource(Path.Combine("UI", "Forms", "QueryForm.cs"));

            RequireReport(Member(source, "ExecuteQuery"), "QueryPreparationOrThreadStart");
            RequireReport(Member(source, "btnCancelQuery_Click"), "CancellationRequest");
            RequireReport(Member(source, "QueryCompleted"), "CompletionNotification");

            var loader = ReadSource(Path.Combine("UI", "Forms", "QueryForm.QueryResultLoader.cs"));

            foreach (var provider in Providers)
            {
                var member = Member(loader, "Load" + provider + "QueryResultData");

                RequireReport(SimpleCatch(member, "InvalidOperationException"), "ResultLoading");

                Assert.IsTrue(member.Contains("SetQueryLoadError"), "Result error UI route must remain.");
            }

            RequireReport(SimpleCatch(Member(loader, "LoadOracleQueryResultData"), "ArgumentOutOfRangeException"), "ResultLoading");
            RequireReport(SimpleCatch(Member(loader, "LoadPostgreSqlQueryResultData"), "ArgumentException"), "ResultLoading");
            RequireReport(SimpleCatch(Member(loader, "LoadPostgreSqlQueryResultData"), "ConstraintException"), "ResultLoading");
            RequireReport(SimpleCatch(Member(loader, "LoadSqlServerQueryResultData"), "ArgumentOutOfRangeException"), "ResultLoading");
            RequireReport(SimpleCatch(Member(loader, "LoadMySqlQueryResultData"), "ArgumentOutOfRangeException"), "ResultLoading");
            RequireReport(SimpleCatch(Member(loader, "LoadMySqlQueryResultData"), "ConstraintException"), "ResultLoading");
        }

        [TestMethod]
        public void QEXECB12_DedicatedTraceRouteDoesNotInheritSensitiveDefaultContext()
        {
            var logger = ReadSource(Path.Combine("Core", "Logging", "TraceLogger.cs"));
            var member = Member(logger, "LogSqlExecutionFailure");

            Assert.IsTrue(member.Contains("AppConfigHelper.HasGenerateLogFile"));
            Assert.IsTrue(member.Contains("WriteEntryUnsafe"));
            Assert.IsTrue(Regex.IsMatch(member, @"resolveDefaultContext\s*:\s*false"), "Dedicated SQL diagnostic entry must bypass the ambient connection/object context.");
            Assert.IsFalse(member.Contains("BuildExceptionLogMessage"), "Raw messages and raw Exception.ToString are prohibited.");

            var helper = ReadSource(Path.Combine("Core", "Database", "Execution", "SqlExecutionFailureDiagnostics.cs"));
            var report = Member(helper, "Report");

            Assert.IsTrue(report.Contains("TraceLogger.IsEnabled"));
            Assert.IsTrue(report.Contains("TryReport"));
            Assert.IsTrue(report.Contains("TraceLogger.LogSqlExecutionFailure"));
        }
    }
}
