using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    /// <summary>
    /// QEXEC-C3A: protect cancellation intent and the normal terminal handoff.
    /// Source-wiring contracts only; a live Provider is not simulated.
    /// Exceptional result loading/terminal cleanup are a separate follow-up.
    /// </summary>
    [TestClass]
    [TestCategory("QEXECC")]
    public sealed class SqlExecutionTerminalRecoveryGoldenTests
    {
        private static string ReadFormSource(string fileName)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", fileName);

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate QueryForm source: " + fileName);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty);
        }

        //Member declarations and their closing braces are indented by two four-space levels in these QueryForm partials. The method body may be reformatted freely, including wrapped arguments and blank lines.
        private static string Member(string file, string declaration)
        {
            var source = ReadFormSource(file).Replace("\r\n", "\n").Replace("\r", "\n");
            var begin = source.IndexOf(declaration, StringComparison.Ordinal);

            Assert.IsTrue(begin >= 0, "QEXECC3_EXPECT_RED: missing " + declaration);

            var end = Regex.Match(source.Substring(begin), @"(?m)^(?: {8}|\t{2})\}[ \t]*$");

            Assert.IsTrue(end.Success, "Cannot locate end of " + declaration);
            return Compact(source.Substring(begin, end.Index + end.Length));
        }

        private static void Require(string body, string token)
        {
            Assert.IsTrue(body.Contains(Compact(token)), "QEXECC3_EXPECT_RED: missing " + token);
        }

        private static void Before(string body, string first, string second)
        {
            var a = body.IndexOf(Compact(first), StringComparison.Ordinal);
            var b = body.IndexOf(Compact(second), StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, "QEXECC3_EXPECT_RED: " + first + " must precede " + second);
        }

        private static string Cancel()
        {
            return Member("QueryForm.cs", "private void btnCancelQuery_Click(");
        }

        private static string Complete()
        {
            return Member("QueryForm.cs", "private void QueryCompleted(");
        }

        private static string Timer()
        {
            return Member("QueryForm.cs", "private void tmrMother2Child_Tick(");
        }

        [TestMethod]
        public void QEXECC301_ExistingManualScrollPagingAndAppendRemain()
        {
            Require(Member("QueryForm.cs", "private void btnNextPage_Click("), "NextPage()");
            Require(Member("QueryForm.cs", "private void c1TrueDBGrid1_Scroll("), "NextPage(");

            var next = Member("QueryForm.cs", "private void NextPage(");

            Before(next, "_isBusy || btnCancelQuery.Enabled", "ExecuteQuery(sql, _isNextPageQuery)");
            Before(next, "_threadQuery != null || _queryExecutionPreparing || _pagingBusyStateOwned || !btnNextPage.Enabled", "_dtNextPage = nextPageData");
            Before(next, "_dtNextPage = nextPageData", "ExecuteQuery(sql, _isNextPageQuery)");

            var arrange = Member("QueryForm.cs", "private void ArrangeDataTable(");

            Require(arrange, "dtData.Rows.Count >= paginationOn");
            Require(arrange, "btnAppendingQueriesOff.Visible");
            Require(arrange, "_dtNextPage.Merge(dtData, true)");
            Require(arrange, "_dtNextPage.Merge(context.SortedData, true)");
        }

        [TestMethod]
        public void QEXECC302_ExistingProviderCancelAndLocalGridCancellationRemain()
        {
            var body = Cancel();

            Before(body, "_activeQueryExecutionRequest?.RequestCancellation()", "if (!tmrQueryTime.Enabled)");

            foreach (var reader in new[] { "OracleReader", "PostgreSqlReader", "SqlServerReader", "MySqlReader" })
            {
                Require(body, "MyGlobal." + reader + ".InterruptQuery()");
            }

            Require(body, "SqlExecutionFailureStage.CancellationRequest");
            Require(body, "ShowExceptionMessage(ex)");

            Assert.IsFalse(body.Contains("_threadQuery.Abort("), "Do not forcibly abort the worker.");

            var arrange = Member("QueryForm.cs", "private void ArrangeDataTable(");

            Require(arrange, "IsCancellationRequested = () => IsQueryCancellationRequested");
        }

        [TestMethod]
        public void QEXECC303_ExistingTerminalTransactionAndPagingPoliciesRemain()
        {
            var body = Timer();

            Require(body, "TryHandleCancelledNonQueryCompletion(cancellationRequestedByUser)");
            Require(body, "!TransactionRecoveryState.Current.IsRequired");

            Before(body, "TryHandleCancelledNonQueryCompletion(cancellationRequestedByUser)", "ResetLockingQueryExecutionState()");
            Before(body, "ResetLockingQueryExecutionState()", "_isBusy = false");

            Require(body, "btnQuery.Enabled = !TransactionRecoveryState.Current.IsRequired");
            Require(body, "RestoreQueryExecutionPagingBusyState()");
        }

        [TestMethod]
        public void QEXECC304_CancelRequestNeverPublishesTerminalStatus()
        {
            var body = Cancel();

            Assert.IsFalse(Regex.IsMatch(body, @"_queryStatus=(?!=)"), "A cancel request is not a terminal receipt.");
            Assert.IsFalse(body.Contains("ExecutionAborted"), "Do not announce execution aborted before completion.");
        }

        [TestMethod]
        public void QEXECC305_CancelOnlyTargetsAnActiveWorkerBeforeChangingIntent()
        {
            var body = Cancel();

            Before(body, "if (_threadQuery == null || !_threadQuery.IsAlive", "_activeQueryExecutionRequest?.RequestCancellation()");
            Before(body, "return;", "_activeQueryExecutionRequest?.RequestCancellation()");

            //The tmrQueryTime test remains after the intent: the existing result rendering path also consumes the cancellation request (see C302).
        }

        [TestMethod]
        public void QEXECC306_CompletionReceiptIsPublishedOnUiThreadWithoutReleasingWorker()
        {
            var body = Complete();

            Before(body, "if (InvokeRequired)", "Invoke(new Action(QueryCompleted))");
            Before(body, "Invoke(new Action(QueryCompleted))", "return;");
            Before(body, "return;", "BindDataGridHandler()");
            Before(body, "BindDataGridHandler()", "DetachQueryExecutionCompleted()");
            Before(body, "DetachQueryExecutionCompleted()", "_queryStatus = QueryExecutionHandoffState.CompletionReceived");

            Assert.IsFalse(body.Contains("_threadQuery=null"), "Do not release the worker reference while its callback is still running.");
        }

        [TestMethod]
        public void QEXECC307_TimerConsumesOnlyTerminalReceiptAfterWorkerExits()
        {
            var body = Timer();

            Before(body, "if (_queryStatus != QueryExecutionHandoffState.CompletionReceived || _threadQuery == null || _threadQuery.IsAlive)", "_endTime = DateTime.Now");
            Before(body, "if (_queryStatus != QueryExecutionHandoffState.CompletionReceived || _threadQuery == null || _threadQuery.IsAlive)", "_threadQuery = null");
            Before(body, "_threadQuery = null", "_endTime = DateTime.Now");
            Before(body, "_threadQuery = null", "TryHandleCancelledNonQueryCompletion(cancellationRequestedByUser)");

            Assert.IsFalse(body.Contains("_threadQuery.Join("), "Never block the UI waiting for a worker that can invoke the UI.");
        }
    }
}
