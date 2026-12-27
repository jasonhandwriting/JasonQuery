using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    /// <summary>
    /// QEXEC-C1: protect the local UI state when execution is not handed off.
    /// These are source-wiring contracts, not a simulation of a live Reader.
    /// QEXEC-C2 will implement the missing boundaries. The active-reader
    /// cancellation and terminal-completion paths are qualified separately.
    /// </summary>
    [TestClass]
    [TestCategory("QEXECC")]
    public sealed class SqlExecutionUiRecoveryGoldenTests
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

            Assert.IsTrue(begin >= 0, "QEXECC_EXPECT_RED: missing " + declaration);

            var end = Regex.Match(source.Substring(begin), @"(?m)^(?: {8}|\t{2})\}[ \t]*$");

            Assert.IsTrue(end.Success, "Cannot locate end of " + declaration);
            return Compact(source.Substring(begin, end.Index + end.Length));
        }

        private static void Require(string body, string token)
        {
            Assert.IsTrue(body.Contains(Compact(token)), "QEXECC_EXPECT_RED: missing " + token);
        }

        private static void Before(string body, string first, string second)
        {
            var a = body.IndexOf(Compact(first), StringComparison.Ordinal);
            var b = body.IndexOf(Compact(second), StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, "QEXECC_EXPECT_RED: " + first + " must precede " + second);
        }

        private static string Execute()
        {
            return Member("QueryForm.cs", "private void ExecuteQuery(");
        }

        private static string Recovery()
        {
            return Member("QueryForm.QueryExecutionUiState.cs", "private void RecoverUnstartedQueryExecution(");
        }

        [TestMethod]
        public void QEXECC01_ExistingAuthorizationAndDiagnosticRoutesRemain()
        {
            var body = Execute();

            Before(body, "TransactionRecoveryState.Current.IsRequired", "ResolveQueryExecutionText(");
            Before(body, "TryAuthorizeEditorDatabaseSwitch(runContext.QueryText)", "AnalyzeQueryExecutionPipelineRunKind(");
            Before(body, "ConfirmLockingQueryExecutionIfNeeded(", "ApplyQueryExecutionTimerBusyState()");
            Before(body, "TryPrepareQueryExecutionReader()", "StartQueryExecutionThread(");

            Require(body, "SqlExecutionFailureStage.QueryPreparationOrThreadStart");
            Require(body, "ShowExceptionMessage(ex)");
        }

        [TestMethod]
        public void QEXECC02_ReaderConnectionGuardAndProviderRoutingRemain()
        {
            var prepare = Member("QueryForm.QueryExecutionConnection.cs", "private bool TryPrepareQueryExecutionReader(");
            var helper = Member("QueryForm.QueryExecutionConnection.cs", "private bool TryPrepareQueryReader<TReader>(");
            var routing = Member("QueryForm.QueryExecutionThread.cs", "private Thread CreateQueryExecutionThread(");

            Before(prepare, "TransactionRecoveryState.Current.IsRequired", "switch (_currentSourceType)");
            Before(helper, "ensureConnection(reader)", "ShowQueryConnectionErrorIfNeeded(errorMessage)");
            Before(helper, "ShowQueryConnectionErrorIfNeeded(errorMessage)", "subscribeCompleted(reader)");

            foreach (var provider in new[] { "Oracle", "PostgreSql", "SqlServer", "MySql" })
            {
                Require(prepare, "MyGlobal." + provider + "Reader");
                Require(routing, "DataSourceType." + provider);
            }
        }

        [TestMethod]
        public void QEXECC03_NextPageValidatesSqlBeforeChangingPagingStateOrTakingBusyOwnership()
        {
            var page = Member("QueryForm.cs", "private void NextPage(");

            Before(page, "string.IsNullOrEmpty(sql)", "_isNextPageQuery = true");
            Before(page, "if (_isBusy || btnCancelQuery.Enabled)", "_isNextPageQuery = true");

            Assert.IsFalse(page.Contains("Application.UseWaitCursor=true"), "NextPage must not take global cursor ownership before the authorized execution boundary.");
            Assert.IsFalse(page.Contains("c1DockingTab1.Enabled=false"), "NextPage must not disable the result tabs before execution is authorized.");
            Assert.IsFalse(page.Contains("_nextPageScale+=0.5"), "An undispatched page must not advance the paging scale.");

            var execute = Execute();

            Before(execute, "ConfirmLockingQueryExecutionIfNeeded(", "ApplyQueryExecutionPagingBusyState(isNextPage)");
        }

        [TestMethod]
        public void QEXECC04_EveryUnstartedExitSharesOneExceptionSafeRecoveryBoundary()
        {
            var body = Execute();

            Require(body, "var executionHandedOff = false;");
            Before(body, "if (_isBusy || _threadQuery != null)", "var executionHandedOff = false;");

            var click = Member("QueryForm.cs", "private void btnQuery_Click(");

            Before(click, "if (_isBusy || _threadQuery != null)", "_isNextPageQuery = false;");
            Before(body, "try {", "TransactionRecoveryState.Current.IsRequired");
            Before(body, "uiPreparationStarted = true;", "ApplyQueryExecutionTimerBusyState()");

            Require(body, "executionHandedOff = StartQueryExecutionThread(");

            Assert.IsTrue(Regex.IsMatch(body, @"finally\{if\(!executionHandedOff\)\{RecoverUnstartedQueryExecution\(uiPreparationStarted,isNextPage\);\}\}"), "A return, failed Reader preparation, null thread, or exception must pass the same guarded recovery boundary.");
        }

        [TestMethod]
        public void QEXECC05_ThreadStartReportsActualHandoffRatherThanPreparation()
        {
            var body = Member("QueryForm.QueryExecutionThread.cs", "private bool StartQueryExecutionThread(");

            Assert.IsTrue(Regex.IsMatch(body, @"if\(_threadQuery==null\)\{[^{}]*returnfalse;\}"), "An unsupported provider or missing execution thread must not report a successful handoff.");

            Before(body, "MarkLockingQueryExecutionStarted(queryKind)", "_threadQuery.Start(_activeQueryExecutionRequest)");
            Before(body, "_threadQuery.Start(_activeQueryExecutionRequest)", "return true;");

            Assert.AreEqual(1, Regex.Matches(body, @"_threadQuery\.Start\(").Count, "Never retry a failed handoff.");
        }

        [TestMethod]
        public void QEXECC06_UnstartedCleanupDetachesTheExactSubscribedReaderOnce()
        {
            var source = ReadFormSource("QueryForm.QueryExecutionConnection.cs");
            var helper = Member("QueryForm.QueryExecutionConnection.cs", "private bool TryPrepareQueryReader<TReader>(");
            var detach = Member("QueryForm.QueryExecutionConnection.cs", "private void DetachQueryExecutionCompleted(");

            Before(helper, "_detachQueryExecutionCompleted = () => unsubscribeCompleted(reader);", "subscribeCompleted(reader)");

            Require(detach, "var unsubscribe = _detachQueryExecutionCompleted;");

            Before(detach, "_detachQueryExecutionCompleted = null;", "unsubscribe?.Invoke()");

            Assert.AreEqual(4, Regex.Matches(Compact(source), @"reader=>reader\.QueryCompleted-=QueryCompleted").Count, "All four reader routes need an exact-instance unsubscription action.");

            Require(Recovery(), "DetachQueryExecutionCompleted()");
            Require(Member("QueryForm.cs", "private void QueryCompleted("), "DetachQueryExecutionCompleted()");
        }

        [TestMethod]
        public void QEXECC07_UnstartedRecoveryRestoresOnlyOwnedUiAndKeepsTransactionGate()
        {
            var body = Recovery();

            Require(body, "if (uiPreparationStarted)");
            Require(body, "tmrExecTime.Enabled = false;");
            Require(body, "tmrQueryTime.Enabled = false;");
            Require(body, "_isBusy = false;");
            Require(body, "_threadQuery = null;");
            Require(body, "_queryStatus = QueryExecutionHandoffState.None;");
            Require(body, "btnCancelQuery.Enabled = false;");
            Require(body, "btnQuery.Enabled = !TransactionRecoveryState.Current.IsRequired;");
            Require(body, "btnExecuteCurrentBlock.Enabled = !TransactionRecoveryState.Current.IsRequired;");
            Require(body, "btnQuery.AccessibleDescription = string.Empty;");
            Require(body, "c1TrueDBGrid1.Enabled = true;");
            Require(body, "Cursor = Cursors.Default;");
            Require(body, "_f7PendingEditorStructuralDdl = false;");
            Require(body, "ResetLockingQueryExecutionState()");

            Assert.IsFalse(Regex.IsMatch(body, @"AppConfigHelper\.IsNotCommitYet=|ApplyCommitRollbackButtonState\(|TransferValueToMainForm\(|ExecuteTransactionAction\(|TransactionRecoveryState\.Current\.(?:Clear|Reset|Release|Observe)\(|DisconnectDatabase\(|UpdateSqlHistory\(|ExecuteQuery\("), "Local recovery cannot retry SQL, manufacture completion/history, or change transaction state.");
        }

        [TestMethod]
        public void QEXECC08_PagingBusyOwnershipIsReleasedOnBothUnstartedAndNormalCompletion()
        {
            var apply = Member("QueryForm.QueryExecutionUiState.cs", "private void ApplyQueryExecutionPagingBusyState(");
            var restore = Member("QueryForm.QueryExecutionUiState.cs", "private void RestoreQueryExecutionPagingBusyState(");

            Require(apply, "if (!isNextPage");

            Before(apply, "_previousPagingWaitCursor = Application.UseWaitCursor;", "Application.UseWaitCursor = true;");
            Before(apply, "_previousPagingTabsEnabled = c1DockingTab1.Enabled;", "c1DockingTab1.Enabled = false;");

            Require(restore, "Application.UseWaitCursor = _previousPagingWaitCursor;");
            Require(restore, "c1DockingTab1.Enabled = _previousPagingTabsEnabled;");
            Require(Recovery(), "RestoreQueryExecutionPagingBusyState()");
            Require(Member("QueryForm.cs", "private void tmrMother2Child_Tick("), "RestoreQueryExecutionPagingBusyState()");
        }
    }
}
