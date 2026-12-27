using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    /// <summary>
    /// QEXEC-C3C-A: preserve the C3B handoff and introduce an execution-scoped
    /// cancellation request, typed message/receipt state and truthful History.
    /// Source wiring plus reflection-based policy tests. No DB/WinForms execution.
    /// Reflection permits an intentional RED before the new internal types exist.
    /// </summary>
    [TestClass]
    [TestCategory("QEXECC")]
    public sealed class SqlExecutionCancelIntentGoldenTests
    {
        private const string CoreNamespace = "JasonQuery.Core.Database.Execution.";
        private const string FormDirectory = "JasonQuery/UI/Forms/";
        private const string ReaderDirectory = "JasonQuery/Database/Providers/Readers/";
        private const string CancellationNote = "Cancellation requested by user (Cancel button).";
        private static readonly string[] Providers = { "Oracle", "PostgreSql", "SqlServer", "MySql" };
        private static readonly string[] QueryMethods = { "ExecuteQuery(", "ExecuteQueryPaged(" };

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

            Assert.Fail("Cannot locate source: " + path);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty);
        }

        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var begin = source.IndexOf(declaration, StringComparison.Ordinal);

            Assert.IsTrue(begin >= 0, "Missing member: " + declaration);

            var end = Regex.Match(source.Substring(begin), @"(?m)^(?: {8}|\t{2})\}[ \t]*$");

            Assert.IsTrue(end.Success, "Cannot locate end of " + declaration);
            return Compact(source.Substring(begin, end.Index + end.Length));
        }

        private static string Form(string file, string declaration)
        {
            return Member(FormDirectory + file, declaration);
        }

        private static string Reader(string provider, string declaration)
        {
            return Member(ReaderDirectory + provider + "Reader.cs", declaration);
        }

        private static string Timer()
        {
            return Form("QueryForm.cs", "private void tmrMother2Child_Tick(");
        }

        private static void Require(string text, string token)
        {
            Assert.IsTrue(text.Contains(Compact(token)), "QEXECC3C: missing " + token);
        }

        private static void Before(string body, string first, string second)
        {
            var a = body.IndexOf(Compact(first), StringComparison.Ordinal);
            var b = body.IndexOf(Compact(second), StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, first + " must precede " + second);
        }

        private static Type RequireCoreType(string name)
        {
            var type = typeof(QueryForm).Assembly.GetType(CoreNamespace + name);

            Assert.IsNotNull(type, "QEXECC3C_EXPECT_RED: missing " + name);
            return type;
        }

        private static MethodInfo RequireMethod(Type type, string name, BindingFlags flags, params Type[] parameterTypes)
        {
            var method = type.GetMethod(name, flags, null, parameterTypes, null);

            Assert.IsNotNull(method, "Missing " + type.Name + "." + name);
            return method;
        }

        private static object ReadProperty(Type type, object instance, string name)
        {
            var property = type.GetProperty(name, BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic);

            Assert.IsNotNull(property, "Missing " + type.Name + "." + name);
            return property.GetValue(instance);
        }

        [TestMethod]
        public void QEXECC3C01_ExistingMetadataDataAndSinglePassLockingRoutesRemain()
        {
            foreach (var provider in Providers)
            {
                foreach (var queryMethod in QueryMethods)
                {
                    var body = Reader(provider, "public void " + queryMethod);

                    Require(body, "DatabaseLockingQueryExecutionPolicy.ShouldUseSinglePassReader(");

                    Before(body, "if (useSinglePassReader)", "DataReader = _command.ExecuteReader(");
                    Before(body, "DataReader = _command.ExecuteReader(", "ExecutePageReader(CommandBehavior.KeyInfo, 0, 0)");

                    Assert.AreEqual(2, Regex.Matches(body, @"DataReader=_command\.Execute(?:Page)?Reader\(").Count, provider + " " + queryMethod + ": keep single-pass and ordinary data routes, no retry.");
                    Assert.AreEqual(1, Regex.Matches(body, @"ExecutePageReader\(CommandBehavior\.KeyInfo,0,0\)").Count, provider + " " + queryMethod + ": keep exactly one metadata probe for ordinary queries.");

                    Require(body, "NotifyQueryCompleted()");
                }
            }
        }

        [TestMethod]
        public void QEXECC3C02_ExistingWorkerAndTransactionOwnershipRemain()
        {
            var complete = Form("QueryForm.cs", "private void QueryCompleted(");

            Before(complete, "Invoke(new Action(QueryCompleted))", "BindDataGridHandler()");
            Before(complete, "BindDataGridHandler()", "DetachQueryExecutionCompleted()");

            Assert.IsFalse(complete.Contains("_threadQuery=null"));

            var timer = Timer();

            Before(timer, "_threadQuery.IsAlive", "_threadQuery = null");
            Before(timer, "_threadQuery = null", "TryHandleCancelledNonQueryCompletion(");

            Require(timer, "btnQuery.Enabled = !TransactionRecoveryState.Current.IsRequired");
            Require(timer, "RestoreQueryExecutionPagingBusyState()");

            Assert.IsFalse(timer.Contains("_threadQuery.Join("));

            var cancel = Form("QueryForm.cs", "private void btnCancelQuery_Click(");

            foreach (var provider in Providers)
            {
                Require(cancel, "MyGlobal." + provider + "Reader.InterruptQuery()");
            }

            Require(cancel, "SqlExecutionFailureStage.CancellationRequest");

            Assert.IsFalse(cancel.Contains("_threadQuery.Abort("));
        }

        [TestMethod]
        public void QEXECC3C03_ExistingStatementHistoryAndOrdinaryPagingRemain()
        {
            var timer = Timer();

            Before(timer, "if (!string.IsNullOrEmpty(MyGlobal.ExecuteNonQuerySqlHistoryScript))", "MyGlobal.ExecuteNonQuerySqlHistoryScript = string.Empty");

            Require(timer, "UpdateSqlHistory(");

            foreach (var provider in Providers)
            {
                var body = Reader(provider, "public void ExecuteNonQuery(");

                Require(body, "MyGlobal.ExecuteNonQuerySqlHistoryScript");
                Require(body, "JasonQueryRepository.UpdateSqlHistory(");
                Require(body, "MyGlobal.IsProgressCancel");
            }

            var arrange = Form("QueryForm.cs", "private void ArrangeDataTable(");

            Require(arrange, "_dtNextPage.Merge(dtData, true)");
            Require(arrange, "_dtNextPage.Merge(context.SortedData, true)");
            Require(arrange, "dtData.Rows.Count >= paginationOn");
        }

        [TestMethod]
        public void QEXECC3C04_ReceiptAndMessageUseTypedStateNotControlTags()
        {
            var main = Compact(ReadSource(FormDirectory + "QueryForm.cs"));

            Require(main, "QueryExecutionHandoffState _queryStatus");
            Require(main, "QueryExecutionMessageKind _queryMessageKind");

            foreach (var file in new[] { "QueryForm.cs", "QueryForm.QueryExecutionState.cs", "QueryForm.QueryExecutionUiState.cs",
                                         "QueryForm.QueryExecutionLockingQuery.cs", "QueryForm.SqlExecuteErrorDisplay.cs" })
            {
                var source = Compact(ReadSource(FormDirectory + file));

                Assert.IsFalse(source.Contains("btnCancelQuery.Tag"), file + ": cancellation intent must not use a control Tag.");
                Assert.IsFalse(source.Contains("editorMessage.Tag"), file + ": outcome must not use a control Tag.");
            }

            Require(Form("QueryForm.cs", "private void QueryCompleted("), "_queryStatus = QueryExecutionHandoffState.CompletionReceived");
            Require(Timer(), "_queryStatus != QueryExecutionHandoffState.CompletionReceived");
        }

        [TestMethod]
        public void QEXECC3C05_CancellationRequestIsIsolatedAndIdempotent()
        {
            var type = RequireCoreType("QueryExecutionRequest");
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var constructor = type.GetConstructor(flags, null, new[] { typeof(string), typeof(string), typeof(bool), typeof(string) }, null);

            Assert.IsNotNull(constructor, "The request keeps payload, actual SQL and execution kind.");

            var first = constructor.Invoke(new object[] { "payload-1", "SELECT 1", true, CancellationNote });
            var second = constructor.Invoke(new object[] { "payload-2", "SELECT 2", true, CancellationNote });
            var request = RequireMethod(type, "RequestCancellation", flags);

            Assert.AreEqual(false, ReadProperty(type, first, "IsCancellationRequested"));

            request.Invoke(first, null);
            request.Invoke(first, null);

            Assert.AreEqual(true, ReadProperty(type, first, "IsCancellationRequested"));
            Assert.AreEqual(false, ReadProperty(type, second, "IsCancellationRequested"));
            Assert.AreEqual("payload-1", ReadProperty(type, first, "Payload"));
            Assert.AreEqual("SELECT 1", ReadProperty(type, first, "ExecutedSql"));
            Assert.AreEqual(true, ReadProperty(type, first, "IsQuery"));
        }

        [TestMethod]
        public void QEXECC3C06_RequestFollowsActualHandoffAndLocalGridUntilTerminalCleanup()
        {
            var start = Form("QueryForm.QueryExecutionThread.cs", "private bool StartQueryExecutionThread(");

            Before(start, "new QueryExecutionRequest(", "_threadQuery.Start(_activeQueryExecutionRequest)");
            Before(start, "_threadQuery.Start(_activeQueryExecutionRequest)", "return true;");

            var cancel = Form("QueryForm.cs", "private void btnCancelQuery_Click(");

            Before(cancel, "if (_threadQuery == null || !_threadQuery.IsAlive", "RequestCancellation()");
            Before(cancel, "RequestCancellation()", "if (!tmrQueryTime.Enabled)");

            Assert.IsFalse(Regex.IsMatch(cancel, @"_queryStatus=(?!=)"), "A request is not a completion receipt.");
            Assert.IsFalse(cancel.Contains("UpdateSqlHistory("), "Do not insert History for each click.");

            Require(Form("QueryForm.cs", "private void ArrangeDataTable("), "IsCancellationRequested = () => IsQueryCancellationRequested");
            Require(Form("QueryForm.QueryExecutionUiState.cs", "private void RecoverUnstartedQueryExecution("), "_activeQueryExecutionRequest = null");

            Before(Timer(), "TryHandleCancelledNonQueryCompletion(", "_activeQueryExecutionRequest = null");
        }

        [TestMethod]
        public void QEXECC3C07_ReaderChecksCancelBeforeEveryQueryDispatchIncludingAfterMetadata()
        {
            const string stop = "if (TryStopCancelledEditorQuery(executionRequest)) { return; }";

            foreach (var provider in Providers)
            {
                foreach (var queryMethod in QueryMethods)
                {
                    var body = Reader(provider, "public void " + queryMethod);

                    Require(body, "var executionRequest = sqlQuery as QueryExecutionRequest");

                    var guard = Compact(stop);
                    var commands = Regex.Matches(body, @"DataReader=_command\.Execute(?:Page)?Reader\(|using\(varschemaReader=_command\.ExecutePageReader\(CommandBehavior\.KeyInfo,0,0\)\)");

                    Assert.AreEqual(3, commands.Count, provider + " " + queryMethod);

                    var previous = 0;

                    foreach (Match command in commands)
                    {
                        var between = body.Substring(previous, command.Index - previous);

                        Assert.IsTrue(between.Contains(guard), provider + " " + queryMethod + ": missing cancel guard before " + command.Value);

                        previous = command.Index + command.Length;
                    }

                    //The helper must discard any old Reader/schema before returning.
                    var helper = Reader(provider, "private bool TryStopCancelledEditorQuery(");

                    Require(helper, "IsCancellationRequested");
                    Require(helper, "TryDisposeAndClearDataReader()");
                    Require(helper, "dtQuerySchema = null");
                }
            }
        }

        [TestMethod]
        public void QEXECC3C08_HistoryUsesOutcomeAndIntentWithoutInventingDatabaseSuccessOrFailure()
        {
            var kind = RequireCoreType("QueryExecutionMessageKind");

            Assert.IsTrue(kind.IsEnum);

            var policy = RequireCoreType("QueryExecutionHistoryPolicy");
            var resolve = RequireMethod(policy, "ResolveResult", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, kind, typeof(bool), typeof(bool));

            foreach (var item in new[]
            {
                new { Kind = "None", Requested = false, IsQuery = true, Expected = "Complete" },
                new { Kind = "None", Requested = true, IsQuery = true, Expected = "Cancel" },
                new { Kind = "None", Requested = true, IsQuery = false, Expected = "Cancel" },
                new { Kind = "Error", Requested = true, IsQuery = true, Expected = "Error" },
                new { Kind = "Error", Requested = false, IsQuery = true, Expected = "Error" },
                new { Kind = "Cancel", Requested = false, IsQuery = true, Expected = "Cancel" },
                new { Kind = "Cancel", Requested = true, IsQuery = false, Expected = "Cancel" },
                new { Kind = "NonQuery", Requested = true, IsQuery = false, Expected = "Complete" },
                new { Kind = "NonQuery0Row", Requested = true, IsQuery = false, Expected = "Complete" }
            })
            {
                Assert.AreEqual(item.Expected, Convert.ToString(resolve.Invoke(null, new object[] { Enum.Parse(kind, item.Kind), item.Requested, item.IsQuery })), item.Kind + ", requested=" + item.Requested + ", query=" + item.IsQuery);
            }
        }

        [TestMethod]
        public void QEXECC3C09_HistoryNotePreservesOriginalMessageAndDoesNotDuplicate()
        {
            var policy = RequireCoreType("QueryExecutionHistoryPolicy");
            var append = RequireMethod(policy, "AddUserCancellationNote", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, typeof(string), typeof(bool), typeof(string));

            Assert.AreEqual("Provider error", append.Invoke(null, new object[] { "Provider error", false, CancellationNote }));
            Assert.AreEqual(CancellationNote, append.Invoke(null, new object[] { string.Empty, true, CancellationNote }));

            var first = (string)append.Invoke(null, new object[] { "Provider error", true, CancellationNote });

            Assert.Contains("Provider error", first);
            Assert.Contains(CancellationNote, first);

            Assert.AreEqual(first, append.Invoke(null, new object[] { first, true, CancellationNote }));
        }

        [TestMethod]
        public void QEXECC3C10_ActualSqlAndCancellationNoteReachHistoryBeforeOwnedStateIsReleased()
        {
            var execute = Form("QueryForm.cs", "private void ExecuteQuery(");

            Require(execute, "StartQueryExecutionThread(runContext.PayloadText, runContext.QueryKind, runContext.QueryText)");

            var timer = Timer();

            Before(timer, "QueryExecutionHistoryPolicy.ResolveResult(", "UpdateSqlHistory(");
            Before(timer, "QueryExecutionHistoryPolicy.AddUserCancellationNote(", "UpdateSqlHistory(");
            Before(timer, "_activeQueryExecutionRequest.ExecutedSql", "UpdateSqlHistory(");
            Before(timer, "UpdateSqlHistory(", "_activeQueryExecutionRequest = null");

            Require(timer, "btnNextPage.Enabled = false");
        }

        [TestMethod]
        public void QEXECC3C11_ProgressDialogCancellationAndNonQueryHistoryOwnershipRemainIndependent()
        {
            foreach (var provider in Providers)
            {
                var body = Reader(provider, "public void ExecuteNonQuery(");

                Require(body, "MyGlobal.IsProgressCancel = false;");

                Assert.AreEqual(2, Regex.Matches(body, @"if\(MyGlobal\.IsProgressCancel\)").Count, provider + ": retain the existing progress cancellation branch and loop break.");
                Assert.AreEqual(4, Regex.Matches(body, @"PrepareNonQueryHistoryMessage\(").Count);
                Assert.AreEqual(4, Regex.Matches(body, @"MarkNonQueryHistoryMessagePublished\(").Count);
                Assert.AreEqual(4, Regex.Matches(body, @"JasonQueryRepository\.UpdateSqlHistory\(").Count);
                Assert.IsFalse(body.Contains("MyGlobal.IsProgressCancel=true"), provider + ": toolbar intent must not be copied into the progress-dialog global.");
            }

            var timer = Timer();

            Before(timer, "MyGlobal.ExecuteNonQuerySqlHistoryScript = string.Empty", "NonQueryHistoryNotePublished");

            Require(timer, "QueryExecutionHistoryPolicy.NonQueryRequestOnlyNote");
            Require(timer, "cancellationRequestedByUser && !isQuery");
        }

        [TestMethod]
        public void QEXECC3C12_NonQueryHistoryNoteIsOwnedOnceAndLateClickIsNotLost()
        {
            var type = RequireCoreType("QueryExecutionRequest");
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var constructor = type.GetConstructor(flags, null, new[] { typeof(string), typeof(string), typeof(bool), typeof(string) }, null);

            Assert.IsNotNull(constructor);

            var instance = constructor.Invoke(new object[] { "payload", "UPDATE T SET A=1", false, CancellationNote });
            var prepare = RequireMethod(type, "PrepareNonQueryHistoryMessage", flags, typeof(string));
            var publish = RequireMethod(type, "MarkNonQueryHistoryMessagePublished", flags, typeof(string));
            var request = RequireMethod(type, "RequestCancellation", flags);

            Assert.AreEqual("row updated", prepare.Invoke(instance, new object[] { "row updated" }));

            request.Invoke(instance, null);
            publish.Invoke(instance, new object[] { "row updated" });

            Assert.AreEqual(false, ReadProperty(type, instance, "NonQueryHistoryNotePublished"), "A click between composing and writing a row cannot falsely claim that it was annotated.");

            var annotated = (string)prepare.Invoke(instance, new object[] { "Provider error" });

            Assert.Contains("Provider error", annotated);
            Assert.Contains(CancellationNote, annotated);

            publish.Invoke(instance, new object[] { annotated });

            Assert.AreEqual(true, ReadProperty(type, instance, "NonQueryHistoryNotePublished"));
            Assert.AreEqual("next row", prepare.Invoke(instance, new object[] { "next row" }));
        }

        [TestMethod]
        public void QEXECC3C13_ProviderCancellationRequiresAnActualReceiptNotJustIntent()
        {
            var type = RequireCoreType("QueryExecutionRequest");
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var constructor = type.GetConstructor(flags, null, new[] { typeof(string), typeof(string), typeof(bool), typeof(string) }, null);

            Assert.IsNotNull(constructor);

            var instance = constructor.Invoke(new object[] { "payload", "SELECT 1", true, CancellationNote });
            var observe = RequireMethod(type, "ObserveProviderCancellation", flags, typeof(bool));

            observe.Invoke(instance, new object[] { true });

            Assert.AreEqual(false, ReadProperty(type, instance, "ProviderCancellationConfirmed"));

            RequireMethod(type, "RequestCancellation", flags).Invoke(instance, null);

            observe.Invoke(instance, new object[] { false });

            Assert.AreEqual(false, ReadProperty(type, instance, "ProviderCancellationConfirmed"));

            observe.Invoke(instance, new object[] { true });

            Assert.AreEqual(true, ReadProperty(type, instance, "ProviderCancellationConfirmed"));

            var kind = RequireCoreType("QueryExecutionMessageKind");
            var policy = RequireCoreType("QueryExecutionHistoryPolicy");
            var resolve = RequireMethod(policy, "ResolveHistoryKind", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, kind, typeof(bool));

            Assert.AreEqual("Error", Convert.ToString(resolve.Invoke(null, new object[] { Enum.Parse(kind, "Error"), false })));
            Assert.AreEqual("Cancel", Convert.ToString(resolve.Invoke(null, new object[] { Enum.Parse(kind, "Error"), true })));
            Assert.AreEqual("NonQuery", Convert.ToString(resolve.Invoke(null, new object[] { Enum.Parse(kind, "NonQuery"), true })));
        }

        [TestMethod]
        public void QEXECC3C14_CancellationHistoryUsesAllThreeLocalizationsWithoutChangingOutcome()
        {
            var ids = new[] { "SqlExecutionCancelRequestedByUser", "SqlExecutionNonQueryCancelRequestOnly", "SqlExecutionNonQueryOutcomeUnconfirmed" };

            var locales = new[]
            {
                new { File = "english.xml", Notes = new[] { "Cancellation requested by user (Cancel button).", "Cancellation request only; actual statement results are recorded separately.", "Database statement outcome was not confirmed." } },
                new { File = "chinese-cht.xml", Notes = new[] { "使用者已按下「取消」按鈕，要求取消執行。", "此筆僅記錄取消請求；各 SQL 語句的實際執行結果另有記錄。", "SQL 語句的執行結果尚未確認。" } },
                new { File = "chinese-chs.xml", Notes = new[] { "用户已点击“取消”按钮，请求取消执行。", "此条仅记录取消请求；各 SQL 语句的实际执行结果另有记录。", "SQL 语句的执行结果尚未确认。" } }
            };

            var start = Form("QueryForm.QueryExecutionThread.cs", "private bool StartQueryExecutionThread(");

            Before(start, "SqlExecutionCancelRequestedByUser", "new QueryExecutionRequest(");

            Require(start, "new QueryExecutionRequest(queryText, executedSql, queryKind.IsQuery, cancellationNote)");

            var timer = Timer();

            Require(timer, "_activeQueryExecutionRequest?.UserCancellationNote");
            Require(timer, "SqlExecutionNonQueryCancelRequestOnly");
            Require(timer, "SqlExecutionNonQueryOutcomeUnconfirmed");

            var policy = RequireCoreType("QueryExecutionHistoryPolicy");
            var append = RequireMethod(policy, "AddUserCancellationNote", BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static, typeof(string), typeof(bool), typeof(string));
            var requestType = RequireCoreType("QueryExecutionRequest");
            var flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;
            var constructor = requestType.GetConstructor(flags, null, new[] { typeof(string), typeof(string), typeof(bool), typeof(string) }, null);

            Assert.IsNotNull(constructor);

            var request = RequireMethod(requestType, "RequestCancellation", flags);
            var prepare = RequireMethod(requestType, "PrepareNonQueryHistoryMessage", flags, typeof(string));
            var publish = RequireMethod(requestType, "MarkNonQueryHistoryMessagePublished", flags, typeof(string));

            foreach (var locale in locales)
            {
                var xml = ReadSource("JasonQuery/localization/" + locale.File);

                for (var i = 0; i < ids.Length; i++)
                {
                    var entryPrefix = $"category=\"Global\" class=\"Global\" type=\"msg\" id=\"{ids[i]}\" attribute=\"Text\"";

                    Assert.AreEqual(1, Regex.Matches(xml, Regex.Escape(entryPrefix)).Count, locale.File + ": missing or duplicate localization " + ids[i]);
                    Assert.Contains(entryPrefix + $" name=\"{locale.Notes[i]}\"", xml);
                }

                var note = locale.Notes[0];
                var instance = constructor.Invoke(new object[] { "payload", "UPDATE T SET A=1", false, note });

                request.Invoke(instance, null);

                var annotated = (string)prepare.Invoke(instance, new object[] { "Original provider message" });

                Assert.AreEqual("Original provider message\r\n" + note, annotated);
                Assert.AreEqual(annotated, append.Invoke(null, new object[] { annotated, true, note }));

                publish.Invoke(instance, new object[] { annotated });

                Assert.AreEqual(true, ReadProperty(requestType, instance, "NonQueryHistoryNotePublished"));
                Assert.AreEqual("Next statement", prepare.Invoke(instance, new object[] { "Next statement" }));
            }
        }
    }
}
