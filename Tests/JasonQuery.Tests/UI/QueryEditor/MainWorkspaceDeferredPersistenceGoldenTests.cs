using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //R3-A source-wiring contracts. The RED build needs no new production types.
    //Real C1 paint order, cursor visibility, persistence and restart require VM qualification.
    [TestClass]
    [TestCategory("C1SPLITP4DR3")]
    public sealed class MainWorkspaceDeferredPersistenceGoldenTests
    {
        private const string Capture = "private void CaptureSharedWorkspaceSplitterDistance(";
        private const string CanCapture = "private bool CanCaptureSharedWorkspaceSplitterDistance(";
        private const string Scope = "private bool MatchesSharedWorkspaceSplitterScope(";
        private const string Queue = "private void QueueSharedWorkspaceSplitterPersistence(";
        private const string Idle = "private void SharedWorkspaceSplitterPersistenceOnIdle(";
        private const string Flush = "private void FlushPendingSharedWorkspaceSplitterPersistence()";
        private const string Cancel = "private void CancelPendingSharedWorkspaceSplitterPersistence()";
        private const string Persist = "private void PersistSharedWorkspaceSplitterDistance(";
        private const string Pending = "_pendingSharedWorkspaceSplitterPersistence";

        private static string Form(string fileName)
        {
            var relative = Path.Combine("JasonQuery", "UI", "Forms", fileName);

            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, relative);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + relative);
            return string.Empty;
        }

        private static string Host()
        {
            return Form("MainForm.SharedLeftPanelHost.cs");
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty).Replace("this.", string.Empty);
        }

        private static string Body(string source, string anchor)
        {
            //Search on whitespace-normalized source so VS2022 formatting is not a gate.
            var compact = Compact(source);
            var key = Compact(anchor);
            var start = compact.IndexOf(key, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing source anchor: " + anchor);

            var open = compact.IndexOf('{', start + key.Length);

            Assert.IsTrue(open >= 0, "Missing opening brace: " + anchor);

            var depth = 0;

            for (var index = open; index < compact.Length; index++)
            {
                if (compact[index] == '{')
                {
                    depth++;
                }
                else if (compact[index] == '}')
                {
                    depth--;

                    if (depth == 0)
                    {
                        return compact.Substring(open, index - open + 1);
                    }
                }
            }

            Assert.Fail("Missing closing brace: " + anchor);
            return string.Empty;
        }

        private static void Has(string body, string expected)
        {
            Assert.IsTrue(body.Contains(Compact(expected)), "Missing contract: " + expected);
        }

        private static void Lacks(string body, string unexpected)
        {
            Assert.IsFalse(body.Contains(Compact(unexpected)), "Unexpected route: " + unexpected);
        }

        private static void Before(string body, string first, string second)
        {
            var a = body.IndexOf(Compact(first), StringComparison.Ordinal);
            var b = body.IndexOf(Compact(second), StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, first + " must precede " + second);
        }

        [TestMethod]
        public void C1SPLITR301_ExistingManualGestureAndScopedSettingRemain()
        {
            var host = Host();
            var moving = Body(host, "private void SharedWorkspaceSplitterMoving(");
            var moved = Body(host, "private void SharedWorkspaceSplitterMoved(");

            Has(Compact(host), "SharedWorkspaceSplitterSettingName = \"MainForm_L/R\"");
            Has(moving, "_sharedWorkspaceSplitterRestoring");
            Has(moving, "_sharedWorkspaceSplitterStartDistance = c1SplitterPanelLeft.Width;");
            Has(moving, "_sharedWorkspaceSplitterUserDragging = true;");

            Before(moved, "var userDragging = _sharedWorkspaceSplitterUserDragging;", "_sharedWorkspaceSplitterUserDragging = false;");

            Has(moved, "if (!userDragging || !mouseReleased || !CanTrackSharedWorkspaceSplitter())");

            Before(moved, "MyGlobal.DomainUser", "BeginInvoke(");
            Before(moved, "JasonQueryRepository.DbMotherPid", "BeginInvoke(");

            Lacks(moved, "WriteSplitterSettingOrThrow(");
            Lacks(moved, "Thread.Sleep(");
            Lacks(moved, "DoEvents(");
        }

        [TestMethod]
        public void C1SPLITR302_MovedOnlyPostsSettledMeasurementNotAnActualWrite()
        {
            var moved = Body(Host(), "private void SharedWorkspaceSplitterMoved(");

            Assert.AreEqual(1, Regex.Matches(moved, @"\bBeginInvoke\(").Count);

            Before(moved, "BeginInvoke(", "CaptureSharedWorkspaceSplitterDistance(");

            Has(moved, "CaptureSharedWorkspaceSplitterDistance(generation, startDistance, domainUser, motherPid)");

            Lacks(moved, "PersistSharedWorkspaceSplitterDistance(");
            Lacks(moved, "Application.Idle");
        }

        [TestMethod]
        public void C1SPLITR303_CaptureValidatesSettledWidthAndExactGestureBeforeQueue()
        {
            var host = Host();
            var capture = Body(host, Capture);
            var gate = Body(host, CanCapture);
            var track = Body(host, "private bool CanTrackSharedWorkspaceSplitter()");

            Has(track, "IsDisposed");
            Has(track, "Disposing");
            Has(track, "_sharedWorkspaceSplitterRestoring");
            Has(track, "_sharedWorkspaceLeftPanelVisible");

            Has(gate, "generation == _sharedWorkspaceSplitterGeneration");
            Has(gate, "CanTrackSharedWorkspaceSplitter()");
            Has(gate, "MatchesSharedWorkspaceSplitterScope(domainUser, motherPid)");

            Before(capture, "CanCaptureSharedWorkspaceSplitterDistance(generation, domainUser, motherPid)", "c1SplitterPanelLeft.Width");

            Has(capture, "var currentDistance = c1SplitterPanelLeft.Width;");
            Has(capture, "currentDistance == startDistance");

            Before(capture, "CanCaptureSharedWorkspaceSplitterDistance(", "QueueSharedWorkspaceSplitterPersistence(");
            Before(capture, "MainFormSplitterDistancePolicy.Clamp(", "QueueSharedWorkspaceSplitterPersistence(");

            Has(capture, "allowedDistance != currentDistance");

            Before(capture, "MainFormSplitterDistancePolicy.ShouldPersist(", "QueueSharedWorkspaceSplitterPersistence(");

            Has(capture, "QueueSharedWorkspaceSplitterPersistence(domainUser, motherPid, currentDistance);");

            Lacks(capture, "WriteSplitterSettingOrThrow(");
            Lacks(capture, "_sharedWorkspacePreferredDistance =");
        }

        [TestMethod]
        public void C1SPLITR304_PendingReceiptOwnsCapturedScopeAndWidthUntilConsumed()
        {
            var host = Host();
            var queue = Body(host, Queue);
            var flush = Body(host, Flush);
            var cancel = Body(host, Cancel);

            //One in-memory receipt, not a timer, worker or a live control reference.
            Has(Compact(host), "private (string DomainUser, string MotherPid, int Distance)? " + Pending);

            Before(queue, Pending + " = (domainUser, motherPid, currentDistance);", "Application.Idle += SharedWorkspaceSplitterPersistenceOnIdle;");
            Before(queue, "Application.Idle -= SharedWorkspaceSplitterPersistenceOnIdle;", "Application.Idle += SharedWorkspaceSplitterPersistenceOnIdle;");

            Has(cancel, "Application.Idle -= SharedWorkspaceSplitterPersistenceOnIdle;");
            Has(cancel, Pending + " = null;");

            Before(flush, "var pending = " + Pending + ";", "CancelPendingSharedWorkspaceSplitterPersistence();");
            Before(flush, "CancelPendingSharedWorkspaceSplitterPersistence();", "PersistSharedWorkspaceSplitterDistance(");

            Has(flush, "if (!pending.HasValue)");
            Has(flush, "PersistSharedWorkspaceSplitterDistance(pending.Value.DomainUser, pending.Value.MotherPid, pending.Value.Distance);");

            Lacks(flush, "c1SplitterPanelLeft.Width");
            Lacks(flush, "WriteSplitterSettingOrThrow(");
        }

        [TestMethod]
        public void C1SPLITR305_IdleDrainsOnceAndDoesNotWriteDuringDragOrCloseDecision()
        {
            var idle = Body(Host(), Idle);

            Has(idle, "_isClosingApplication");
            Has(idle, "_sharedWorkspaceSplitterMousePressed");
            Has(idle, "_sharedWorkspaceSplitterUserDragging");

            Before(idle, "return;", "FlushPendingSharedWorkspaceSplitterPersistence();");

            Assert.AreEqual(1, Regex.Matches(idle, @"\bFlushPendingSharedWorkspaceSplitterPersistence\(\)").Count);

            Lacks(idle, "WriteSplitterSettingOrThrow(");
            Lacks(idle, "Application.Idle +=");
        }

        [TestMethod]
        public void C1SPLITR306_ASecondCompletedGestureDrainsOldReceiptAndRevalidates()
        {
            var capture = Body(Host(), Capture);
            var recheck = Compact("CanCaptureSharedWorkspaceSplitterDistance(generation, domainUser, motherPid)");
            var flush = "FlushPendingSharedWorkspaceSplitterPersistence();";
            var afterDrain = capture.IndexOf(flush, StringComparison.Ordinal);

            //Rare overlap is handled synchronously; never discard a previously accepted width.
            Before(capture, "currentDistance==startDistance", flush);
            Before(capture, flush, "MainFormSplitterDistancePolicy.ShouldPersist(");

            Assert.IsTrue(capture.LastIndexOf(recheck, StringComparison.Ordinal) > afterDrain, "Recheck generation and scope after the old receipt has drained (including error-dialog reentrancy).");
            Assert.IsTrue(capture.LastIndexOf("c1SplitterPanelLeft.Width", StringComparison.Ordinal) > afterDrain, "Recheck the captured geometry after draining.");

            Before(capture, flush, "QueueSharedWorkspaceSplitterPersistence(");
        }

        [TestMethod]
        public void C1SPLITR307_GestureInvalidationDoesNotDiscardAnAcceptedReceipt()
        {
            var host = Host();
            var invalidate = Body(host, "private void InvalidateSharedWorkspaceSplitterGesture()");
            var apply = Body(host, "private void ApplySharedWorkspacePreferredDistance()");
            var layout = Body(host, "private int? ResolveSharedWorkspacePreferredDistanceForLayout()");

            Has(invalidate, "_sharedWorkspaceSplitterGeneration");
            Has(invalidate, "_sharedWorkspaceSplitterUserDragging = false;");
            Has(Body(host, "private void SetSharedWorkspaceLeftPanelVisible(bool visible)"), "InvalidateSharedWorkspaceSplitterGesture(");
            Has(Body(host, "private void SharedWorkspaceSplitterMoving("), "InvalidateSharedWorkspaceSplitterGesture(");

            Lacks(invalidate, Pending);
            Lacks(invalidate, "CancelPendingSharedWorkspaceSplitterPersistence(");
            Lacks(invalidate, "FlushPendingSharedWorkspaceSplitterPersistence(");

            Has(apply, "ResolveSharedWorkspacePreferredDistanceForLayout()");
            Has(layout, Pending);
            Has(layout, "MatchesSharedWorkspaceSplitterScope(");
            Has(layout, ".Distance");
            Has(layout, "_sharedWorkspacePreferredDistance");

            Lacks(layout, "WriteSplitterSettingOrThrow(");
            Lacks(apply, "WriteSplitterSettingOrThrow(");
        }

        [TestMethod]
        public void C1SPLITR308_RestoreAndDisposalRemoveOldReceiptAndIdleSubscription()
        {
            var host = Host();
            var restore = Body(host, "private void RestoreSharedWorkspaceSplitterDistance()");
            var dispose = Body(host, "private void DisposeSharedWorkspaceSplitterPersistence()");

            Before(restore, "CancelPendingSharedWorkspaceSplitterPersistence();", "JasonQueryRepository.GetSettingValue");

            Has(restore, "InvalidateSharedWorkspaceSplitterGesture();");

            Before(dispose, "CancelPendingSharedWorkspaceSplitterPersistence();", "SplitterMoving -=");

            Has(dispose, "InvalidateSharedWorkspaceSplitterGesture();");

            Lacks(dispose, "FlushPendingSharedWorkspaceSplitterPersistence(");
            Lacks(dispose, "WriteSplitterSettingOrThrow(");
        }

        [TestMethod]
        public void C1SPLITR309_NormalExitAndConnectionBoundariesDrainWithoutChangingShutdownGuard()
        {
            var main = Form("MainForm.cs");
            var closing = Body(main, "private void MainForm_FormClosing(");
            var connection = Body(main, "private bool LoadConnectionForm()");
            var requestDisconnect = Body(main, "private void mnuCloseConnection_Click(");
            var disconnect = Body(main, "private void DisconnectDatabase(");

            Has(closing, "e.CloseReason == CloseReason.WindowsShutDown && !CanAcceptWindowsSessionEnding()");
            Has(closing, "e.Cancel = true;");
            Has(closing, "if (!e.Cancel && e.CloseReason != CloseReason.WindowsShutDown)");

            Before(closing, "e.CloseReason != CloseReason.WindowsShutDown", "FlushPendingSharedWorkspaceSplitterPersistence();");
            Before(connection, "TransactionRecoveryState.Current.IsRequired", "FlushPendingSharedWorkspaceSplitterPersistence();");
            Before(connection, "FlushPendingSharedWorkspaceSplitterPersistence();", "new ConnectionForm()");
            Before(requestDisconnect, "TransactionRecoveryState.Current.IsRequired", "FlushPendingSharedWorkspaceSplitterPersistence();");
            Before(requestDisconnect, "FlushPendingSharedWorkspaceSplitterPersistence();", "MyGlobal.GlobalTemp = temp;");
            Before(disconnect, "TransactionRecoveryState.Current.IsRequired", "FlushPendingSharedWorkspaceSplitterPersistence();");
            Before(disconnect, "FlushPendingSharedWorkspaceSplitterPersistence();", "switch (_currentSourceType)");
        }

        [TestMethod]
        public void C1SPLITR310_ActualWriteRevalidatesCapturedIdentityAndPublishesOnlyAfterSuccess()
        {
            var host = Host();
            var matches = Body(host, Scope);
            var persist = Body(host, Persist);

            Has(matches, "_hasLogicalWorkspaceConnection");
            Has(matches, "string.Equals(domainUser, MyGlobal.DomainUser, StringComparison.Ordinal)");
            Has(matches, "string.Equals(motherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal)");
            Has(matches, "!string.IsNullOrWhiteSpace(domainUser)");
            Has(matches, "!string.IsNullOrWhiteSpace(motherPid)");

            Before(persist, "MatchesSharedWorkspaceSplitterScope(domainUser, motherPid)", "WriteSplitterSettingOrThrow(");

            Has(persist, "IsDisposed");
            Has(persist, "Disposing");
            Has(persist, "currentDistance == _sharedWorkspacePreferredDistance");

            Before(persist, "currentDistance == _sharedWorkspacePreferredDistance", "Application.UseWaitCursor = true;");

            Has(persist, "WriteSplitterSettingOrThrow(domainUser, motherPid, SharedWorkspaceSplitterSettingName, currentDistance)");

            Assert.AreEqual(1, Regex.Matches(persist, @"\bWriteSplitterSettingOrThrow\(").Count);

            Before(persist, "WriteSplitterSettingOrThrow(", "_sharedWorkspacePreferredDistance = currentDistance;");

            Assert.AreEqual(1, Regex.Matches(persist, @"_sharedWorkspacePreferredDistance=currentDistance;").Count);

            Has(persist, "catch (Exception");

            Lacks(persist, "c1SplitterPanelLeft.Width");
            Lacks(persist, "_sharedWorkspaceSplitterGeneration");
            Lacks(persist, "CanTrackSharedWorkspaceSplitter()");
            Lacks(persist, "UpdateSetting(");
        }

        [TestMethod]
        public void C1SPLITR311_BusyCursorIsScopedToWriteAndAlwaysRestoresPreviousState()
        {
            var persist = Body(Host(), Persist);

            Before(persist, "var previousUseWaitCursor = Application.UseWaitCursor;", "Application.UseWaitCursor = true;");
            Before(persist, "var previousCursor = Cursor.Current;", "Cursor.Current = Cursors.WaitCursor;");
            Before(persist, "MatchesSharedWorkspaceSplitterScope(domainUser, motherPid)", "Application.UseWaitCursor = true;");
            Before(persist, "Application.UseWaitCursor = true;", "WriteSplitterSettingOrThrow(");
            Before(persist, "Cursor.Current = Cursors.WaitCursor;", "WriteSplitterSettingOrThrow(");
            Before(persist, "WriteSplitterSettingOrThrow(", "finally");

            //Nested finally ensures restoration of the actual cursor even if restoring the flag fails.
            Has(persist, "finally { try { Application.UseWaitCursor = previousUseWaitCursor; } finally { Cursor.Current = previousCursor; } }");

            Before(persist, "Cursor.Current = previousCursor;", "ExceptionDialogService.Show(");

            Lacks(persist, "Cursor.Current = Cursors.Default;");
            Lacks(persist, "Cursor.Current = Cursors.Arrow;");

            Has(persist, "\"MainForm.Splitter.LR.Persistence\"");
        }

        [TestMethod]
        public void C1SPLITR312_ProductionRouteHasNoDiagnosticSwitchesOrNewAsyncMechanisms()
        {
            var host = Host();
            var compact = Compact(host);

            Has(Body(host, Queue), "\"MainForm.Splitter.LR.Persistence.DeferredUntilIdle\"");

            foreach (var forbidden in new[]
            {
                "JQ_P4D_SKIP_SPLITTER_PERSISTENCE", "JQ_P4D_DEFER_SPLITTER_PERSISTENCE",
                "SkippedForDiagnostic", "DiagnosticSplitterIdle", "afterIdle",
                "Task.Run(", "Task.Delay(", "Thread.Sleep(", "Application.DoEvents(",
                "System.Threading.Timer", "System.Windows.Forms.Timer"
            })
            {
                Lacks(compact, forbidden);
            }
        }

        [TestMethod]
        public void C1SPLITR313_QueryFormSplittersAndExistingWindowLocationCloseRouteRemainIndependent()
        {
            var query = Form("QueryForm.cs");
            var column = Form("QueryForm.ColumnNavigator.cs");
            var save = Body(query, "private void SaveSplitterData(");
            var ud = Body(query, "private void splitContainer3_SplitterMoved(");
            var llrr = Body(column, "private void splitContainer4_SplitterMoved(");
            var closed = Body(Form("MainForm.cs"), "private void MainForm_FormClosed(");

            Has(ud, "SaveSplitterData(\"U/D\",");
            Has(llrr, "SaveSplitterData(\"LL/RR\",");
            Has(save, "WriteSplitterSettingOrThrow(");
            Has(save, "\"QueryForm.Splitter.Persistence\"");

            foreach (var body in new[] { ud, llrr, save })
            {
                Lacks(body, "Application.Idle");
                Lacks(body, "QueueSharedWorkspaceSplitterPersistence(");
            }

            Before(closed, "DisposeSharedLeftPanelHost();", "CloseReason.WindowsShutDown");
            Before(closed, "CloseReason.WindowsShutDown", "WriteMainFormLocationOrThrow(");

            Lacks(closed, "FlushPendingSharedWorkspaceSplitterPersistence(");
        }
    }
}
