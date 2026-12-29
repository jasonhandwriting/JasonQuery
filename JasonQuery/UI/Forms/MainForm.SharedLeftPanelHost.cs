using JasonLibrary.Core;
using JasonQuery.Core.Config;
using JasonQuery.Core.Logging;
using JasonQuery.Database.Internal.Repositories;
using JasonQuery.UI.Helpers;
using JasonQuery.UI.LeftPanel;
using JasonQuery.UI.Services;
using System;
using System.Drawing;
using System.Globalization;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    //B1-C3A: MainForm owns a dormant left-panel host; no old F6-F9 control moves.
    public partial class MainForm
    {
        private Panel _sharedLeftPanelHostPanel;
        private SharedLeftPanelHostState _sharedLeftPanelHostState = SharedLeftPanelHostStatePolicy.Empty;

        private void InitializeSharedLeftPanelHost()
        {
            if (_sharedLeftPanelHostPanel != null)
            {
                return;
            }

            var host = new Panel
            {
                Name = "sharedLeftPanelHost",
                Visible = false,
                Size = Size.Empty,
                TabStop = false
            };

            //The Designer-owned C1SplitContainer controls workspace geometry.
            //The temporary preview host is a child of the shared F7 page, never a sibling of the workspace.
            SetSharedWorkspaceLeftPanelVisible(false);

            tabLeftSchemaExplorer.Controls.Add(host);
            _sharedLeftPanelHostPanel = host;

            InitializeSharedSchemaExplorerGrid();
            InitializeSharedSchemaExplorerPreviewUI();
            InitializeSharedWorkspaceSplitterPersistence();

            //One subscription per MainForm lifetime; no QueryForm or Grid event hooks.
            tabControl1.SelectionChanged += SharedLeftPanelTabSelectionChanged;
            tabControl1.VisibleChanged += SharedLeftPanelWorkspaceVisibilityChanged;
        }

        //F7-U4B-B: apply the global Options Tab Appearance settings to the Designer-owned MainForm left workspace.
        private void ApplySharedLeftPanelTabAppearance()
        {
            if (c1DockingTabLeftPanel == null || c1DockingTabLeftPanel.IsDisposed)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(MyLibrary.ColorOptionsTabActiveBackColor) || string.IsNullOrWhiteSpace(MyLibrary.ColorOptionsTabActiveForeColor) || string.IsNullOrWhiteSpace(MyLibrary.ColorOptionsTabInactiveForeColor))
            {
                return;
            }

            UIHelper.SetDockingTabColor
            (
                c1DockingTabLeftPanel,
                ColorTranslator.FromHtml(MyLibrary.ColorOptionsTabActiveBackColor),
                ColorTranslator.FromHtml(MyLibrary.ColorOptionsTabActiveForeColor),
                ColorTranslator.FromHtml(MyLibrary.ColorOptionsTabInactiveForeColor)
            );
        }

        private void SharedLeftPanelTabSelectionChanged(object sender, EventArgs e)
        {
            RefreshSharedLeftPanelHostState();
            TryFocusActiveBrowserObjectInSharedSchemaExplorer();

            //An active F9 is a request to see the newly selected editor, not stale rows from the previous document. File opening still switches to F7 before loading.
            if (AppConfigHelper.EnableSqlNavigator && !_deferFileOpeningPaint
                && _sharedSqlNavigatorSnapshot == null && !_sharedSqlNavigatorStatus.HasValue
                && c1DockingTabLeftPanel.SelectedTab == tabLeftSqlNavigator)
            {
                EnsureSharedSqlNavigatorCurrent();
            }
        }

        private void SharedLeftPanelWorkspaceVisibilityChanged(object sender, EventArgs e)
        {
            RefreshSharedLeftPanelHostState();
        }

        //Always re-read the selected Tab; never retain an MDI child Form reference.
        private void RefreshSharedLeftPanelHostState()
        {
            if (IsDisposed || Disposing || _sharedLeftPanelHostPanel == null || _sharedLeftPanelHostPanel.IsDisposed)
            {
                return;
            }

            var context = CaptureLeftPanelContext();
            var tabIdentity = tabControl1.SelectedTab?.AccessibleDescription;

            _sharedLeftPanelHostState = SharedLeftPanelHostStatePolicy.Refresh
            (
                _sharedLeftPanelHostState,
                context.IsConnected,
                context.HasOpenTabs,
                tabIdentity,
                context.ActiveTarget
            );

            InvalidateSharedSchemaExplorerMetadataIfStale();
            SyncSharedSchemaExplorerPreviewUI();
            RefreshSharedSqlNavigator();
        }

        //Later F7/F6/F8/F9 hosts can read a fresh state without a cached child reference.
        internal SharedLeftPanelHostState CaptureSharedLeftPanelHostState()
        {
            RefreshSharedLeftPanelHostState();
            return _sharedLeftPanelHostState;
        }

        private void DisposeSharedLeftPanelHost()
        {
            if (_sharedLeftPanelHostPanel == null)
            {
                return;
            }

            tabControl1.SelectionChanged -= SharedLeftPanelTabSelectionChanged;
            tabControl1.VisibleChanged -= SharedLeftPanelWorkspaceVisibilityChanged;
            DisposeSharedWorkspaceSplitterPersistence();

            DisposeSharedSchemaExplorerPreviewUI();
            DisposeSharedSchemaExplorerGrid();

            var host = _sharedLeftPanelHostPanel;

            _sharedLeftPanelHostPanel = null;

            if (!host.IsDisposed)
            {
                tabLeftSchemaExplorer.Controls.Remove(host);
                host.Dispose();
            }

            _sharedLeftPanelHostState = SharedLeftPanelHostStatePolicy.MarkDisposed(_sharedLeftPanelHostState);
        }

        //L2-A: the shared MainForm width is independent from QueryForm/SchemaBrowserForm splitters.
        private const string SharedWorkspaceSplitterSettingKey = "SplitterConfig";
        private const string SharedWorkspaceSplitterSettingName = "MainForm_L/R";
        private bool _sharedWorkspaceLeftPanelVisible = true;
        private bool _sharedWorkspaceSplitterUserDragging;
        private bool _sharedWorkspaceSplitterRestoring;
        private bool _sharedWorkspaceSplitterMousePressed;
        private bool _sharedWorkspaceSplitterMouseReleased;
        private long _sharedWorkspaceSplitterGeneration;
        private int _sharedWorkspaceSplitterStartDistance;
        private int? _sharedWorkspacePreferredDistance;
        private (string DomainUser, string MotherPid, int Distance)? _pendingSharedWorkspaceSplitterPersistence;

        private void InitializeSharedWorkspaceSplitterPersistence()
        {
            c1SplitContainerMainWorkspace.SplitterMoving += SharedWorkspaceSplitterMoving;
            c1SplitContainerMainWorkspace.SplitterMoved += SharedWorkspaceSplitterMoved;
            c1SplitterPanelLeft.VisibleChanged += SharedWorkspaceLeftPanelVisibleChanged;
            c1SplitContainerMainWorkspace.VisibleChanged += SharedWorkspaceLeftPanelVisibleChanged;
            c1SplitContainerMainWorkspace.SizeChanged += SharedWorkspaceHostSizeChanged;
        }

        private void DisposeSharedWorkspaceSplitterPersistence()
        {
            CancelPendingSharedWorkspaceSplitterPersistence();
            InvalidateSharedWorkspaceSplitterGesture();

            c1SplitContainerMainWorkspace.SplitterMoving -= SharedWorkspaceSplitterMoving;
            c1SplitContainerMainWorkspace.SplitterMoved -= SharedWorkspaceSplitterMoved;
            c1SplitterPanelLeft.VisibleChanged -= SharedWorkspaceLeftPanelVisibleChanged;
            c1SplitContainerMainWorkspace.VisibleChanged -= SharedWorkspaceLeftPanelVisibleChanged;
            c1SplitContainerMainWorkspace.SizeChanged -= SharedWorkspaceHostSizeChanged;
        }

        private void SetSharedWorkspaceLeftPanelVisible(bool visible)
        {
            if (_sharedWorkspaceLeftPanelVisible == visible)
            {
                return;
            }

            InvalidateSharedWorkspaceSplitterGesture();

            //Control.Visible inherits the parent visibility; keep the logical state independently.
            _sharedWorkspaceLeftPanelVisible = visible;
            c1SplitterPanelLeft.Visible = visible;
        }

        private void RestoreSharedWorkspaceSplitterDistance()
        {
            CancelPendingSharedWorkspaceSplitterPersistence();
            InvalidateSharedWorkspaceSplitterGesture();

            var workspace = c1SplitContainerMainWorkspace;

            if (IsDisposed || Disposing || workspace.IsDisposed)
            {
                return;
            }

            //Like QueryForm, the setting uses the current DomainUser and database MPID.
            //A missing or malformed setting leaves the existing width intact.
            var saved = JasonQueryRepository.GetSettingValue
            (
                SharedWorkspaceSplitterSettingKey,
                SharedWorkspaceSplitterSettingName
            );

            if (!int.TryParse(saved, NumberStyles.Integer, CultureInfo.InvariantCulture, out var distance) || distance <= 0)
            {
                _sharedWorkspacePreferredDistance = null;
                return;
            }

            _sharedWorkspacePreferredDistance = distance;
            ApplySharedWorkspacePreferredDistance();
        }

        private void SharedWorkspaceLeftPanelVisibleChanged(object sender, EventArgs e)
        {
            if (!c1SplitContainerMainWorkspace.Visible || !_sharedWorkspaceLeftPanelVisible || !c1SplitterPanelLeft.Visible)
            {
                InvalidateSharedWorkspaceSplitterGesture();
                return;
            }

            ApplySharedWorkspacePreferredDistance();
        }

        private void SharedWorkspaceHostSizeChanged(object sender, EventArgs e)
        {
            //A queued measurement is no longer attributable to the original drag after host resizing.
            InvalidateSharedWorkspaceSplitterGesture();
        }

        private void ApplySharedWorkspacePreferredDistance()
        {
            var workspace = c1SplitContainerMainWorkspace;
            var preferredDistance = ResolveSharedWorkspacePreferredDistanceForLayout();

            if (!preferredDistance.HasValue || _sharedWorkspaceSplitterRestoring
                || IsDisposed || Disposing || workspace.IsDisposed || !workspace.Visible
                || !_sharedWorkspaceLeftPanelVisible || !c1SplitterPanelLeft.Visible)
            {
                return;
            }

            var distance = MainFormSplitterDistancePolicy.Clamp
            (
                preferredDistance.Value,
                workspace.ClientSize.Width,
                workspace.SplitterWidth,
                c1SplitterPanelLeft.MinWidth,
                c1SplitterPanelRight.MinWidth
            );

            if (distance < 0 || distance == c1SplitterPanelLeft.Width)
            {
                return;
            }

            InvalidateSharedWorkspaceSplitterGesture();

            _sharedWorkspaceSplitterRestoring = true;

            try
            {
                c1SplitterPanelLeft.Width = distance;
            }
            finally
            {
                _sharedWorkspaceSplitterRestoring = false;
            }
        }

        private int? ResolveSharedWorkspacePreferredDistanceForLayout()
        {
            var pending = _pendingSharedWorkspaceSplitterPersistence;

            if (pending.HasValue && MatchesSharedWorkspaceSplitterScope(pending.Value.DomainUser, pending.Value.MotherPid))
            {
                return pending.Value.Distance;
            }

            return _sharedWorkspacePreferredDistance;
        }

        private void InvalidateSharedWorkspaceSplitterGesture()
        {
            //Only invalidate the provisional gesture; an accepted width owns its own receipt.
            _sharedWorkspaceSplitterGeneration++;
            _sharedWorkspaceSplitterUserDragging = false;
            _sharedWorkspaceSplitterMousePressed = false;
            _sharedWorkspaceSplitterMouseReleased = false;
        }

        private bool CanTrackSharedWorkspaceSplitter()
        {
            return !IsDisposed && !Disposing && !_isClosingApplication && _hasLogicalWorkspaceConnection
                   && WindowState != FormWindowState.Minimized && !_sharedWorkspaceSplitterRestoring
                   && !c1SplitContainerMainWorkspace.IsDisposed && c1SplitContainerMainWorkspace.Visible
                   && _sharedWorkspaceLeftPanelVisible && c1SplitterPanelLeft.Visible && c1SplitterPanelRight.Visible;
        }

        //Use the same real mouse-message boundary and splitter gap qualified by the P3 probe.
        //The existing workspace shortcut filter observes these messages but does not consume them.
        private void ObserveSharedWorkspaceSplitterInput(Message message)
        {
            const int wmLeftButtonDown = 0x0201;
            const int wmLeftButtonUp = 0x0202;
            const int wmKeyDown = 0x0100;

            if (message.Msg == wmLeftButtonDown)
            {
                if (_sharedWorkspaceSplitterMousePressed || _sharedWorkspaceSplitterMouseReleased || _sharedWorkspaceSplitterUserDragging)
                {
                    InvalidateSharedWorkspaceSplitterGesture();
                }

                if (!CanTrackSharedWorkspaceSplitter())
                {
                    return;
                }

                var workspace = c1SplitContainerMainWorkspace;
                var point = workspace.PointToClient(Cursor.Position);

                if (point.X < c1SplitterPanelLeft.Right || point.X >= c1SplitterPanelRight.Left
                    || point.Y < Math.Max(c1SplitterPanelLeft.Top, c1SplitterPanelRight.Top)
                    || point.Y >= Math.Min(c1SplitterPanelLeft.Bottom, c1SplitterPanelRight.Bottom))
                {
                    return;
                }

                var target = Control.FromChildHandle(message.HWnd);

                if (target == null || (target != workspace && !workspace.Contains(target)))
                {
                    return;
                }

                InvalidateSharedWorkspaceSplitterGesture();

                _sharedWorkspaceSplitterMousePressed = true;
            }
            else if (message.Msg == wmLeftButtonUp && _sharedWorkspaceSplitterMousePressed)
            {
                _sharedWorkspaceSplitterMousePressed = false;
                _sharedWorkspaceSplitterMouseReleased = true;

                var generation = _sharedWorkspaceSplitterGeneration;

                //If C1 cancels the drag or no Moved arrives, do not leave a gesture authorized.
                try
                {
                    BeginInvoke(new MethodInvoker(() =>
                    {
                        if (generation == _sharedWorkspaceSplitterGeneration && _sharedWorkspaceSplitterMouseReleased)
                        {
                            InvalidateSharedWorkspaceSplitterGesture();
                        }
                    }));
                }
                catch (InvalidOperationException)
                {
                    InvalidateSharedWorkspaceSplitterGesture();
                }
            }
            else if (message.Msg == wmKeyDown && (Keys)message.WParam.ToInt32() == Keys.Escape
                     && (_sharedWorkspaceSplitterMousePressed || _sharedWorkspaceSplitterMouseReleased || _sharedWorkspaceSplitterUserDragging))
            {
                InvalidateSharedWorkspaceSplitterGesture();
            }
        }

        private void SharedWorkspaceSplitterMoving(object sender, EventArgs e)
        {
            if (_sharedWorkspaceSplitterRestoring || !CanTrackSharedWorkspaceSplitter())
            {
                InvalidateSharedWorkspaceSplitterGesture();

                return;
            }

            if (!_sharedWorkspaceSplitterMousePressed || _sharedWorkspaceSplitterUserDragging)
            {
                return;
            }

            _sharedWorkspaceSplitterStartDistance = c1SplitterPanelLeft.Width;
            _sharedWorkspaceSplitterUserDragging = true;
        }

        private void SharedWorkspaceSplitterMoved(object sender, EventArgs e)
        {
            var userDragging = _sharedWorkspaceSplitterUserDragging;
            var mouseReleased = _sharedWorkspaceSplitterMouseReleased;

            _sharedWorkspaceSplitterUserDragging = false;
            _sharedWorkspaceSplitterMousePressed = false;
            _sharedWorkspaceSplitterMouseReleased = false;

            using var splitterMoveScope = userDragging ? TraceLogger.Time("Performance.UI", "MainForm.Splitter.LR.Moved", context: null) : null;

            if (!userDragging || !mouseReleased || !CanTrackSharedWorkspaceSplitter())
            {
                return;
            }

            var domainUser = MyGlobal.DomainUser;
            var motherPid = JasonQueryRepository.DbMotherPid;
            var generation = _sharedWorkspaceSplitterGeneration;
            var startDistance = _sharedWorkspaceSplitterStartDistance;

            //C1 Deferred raises Moved before the new panel width is published.
            //Measure once after the event returns, not inside the C1 mouse/layout callback.
            try
            {
                BeginInvoke(new MethodInvoker(() => CaptureSharedWorkspaceSplitterDistance(generation, startDistance, domainUser, motherPid)));
            }
            catch (InvalidOperationException)
            {
                InvalidateSharedWorkspaceSplitterGesture();
            }
        }

        private bool MatchesSharedWorkspaceSplitterScope(string domainUser, string motherPid)
        {
            return _hasLogicalWorkspaceConnection
                   && !string.IsNullOrWhiteSpace(domainUser)
                   && !string.IsNullOrWhiteSpace(motherPid)
                   && string.Equals(domainUser, MyGlobal.DomainUser, StringComparison.Ordinal)
                   && string.Equals(motherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal);
        }

        private bool CanCaptureSharedWorkspaceSplitterDistance(long generation, string domainUser, string motherPid)
        {
            return generation == _sharedWorkspaceSplitterGeneration
                   && CanTrackSharedWorkspaceSplitter()
                   && MatchesSharedWorkspaceSplitterScope(domainUser, motherPid);
        }

        private void CaptureSharedWorkspaceSplitterDistance(long generation, int startDistance, string domainUser, string motherPid)
        {
            if (!CanCaptureSharedWorkspaceSplitterDistance(generation, domainUser, motherPid))
            {
                return;
            }

            var workspace = c1SplitContainerMainWorkspace;
            var currentDistance = c1SplitterPanelLeft.Width;

            if (currentDistance == startDistance)
            {
                return;
            }

            var allowedDistance = MainFormSplitterDistancePolicy.Clamp
            (
                currentDistance,
                workspace.ClientSize.Width,
                workspace.SplitterWidth,
                c1SplitterPanelLeft.MinWidth,
                c1SplitterPanelRight.MinWidth
            );

            if (allowedDistance != currentDistance)
            {
                return;
            }

            //A rare overlapping gesture must not overwrite an already accepted receipt.
            //Drain it before checking the new width against the persisted baseline.
            if (_pendingSharedWorkspaceSplitterPersistence.HasValue)
            {
                FlushPendingSharedWorkspaceSplitterPersistence();

                //A failure dialog can pump messages; prove the original gesture still owns this width.
                if (!CanCaptureSharedWorkspaceSplitterDistance(generation, domainUser, motherPid)
                    || c1SplitterPanelLeft.Width != currentDistance
                    || _pendingSharedWorkspaceSplitterPersistence.HasValue)
                {
                    return;
                }
            }

            if (!MainFormSplitterDistancePolicy.ShouldPersist(true, _sharedWorkspaceSplitterRestoring, workspace.Visible, !_sharedWorkspaceLeftPanelVisible, currentDistance, _sharedWorkspacePreferredDistance ?? -1))
            {
                return;
            }

            QueueSharedWorkspaceSplitterPersistence(domainUser, motherPid, currentDistance);
        }

        private void QueueSharedWorkspaceSplitterPersistence(string domainUser, string motherPid, int currentDistance)
        {
            using var deferredScope = TraceLogger.Time("Performance.UI", "MainForm.Splitter.LR.Persistence.DeferredUntilIdle", context: null);

            _pendingSharedWorkspaceSplitterPersistence = (domainUser, motherPid, currentDistance);

            Application.Idle -= SharedWorkspaceSplitterPersistenceOnIdle;
            Application.Idle += SharedWorkspaceSplitterPersistenceOnIdle;
        }

        private void SharedWorkspaceSplitterPersistenceOnIdle(object sender, EventArgs e)
        {
            if (_isClosingApplication || _sharedWorkspaceSplitterMousePressed || _sharedWorkspaceSplitterUserDragging)
            {
                return;
            }

            FlushPendingSharedWorkspaceSplitterPersistence();
        }

        private void CancelPendingSharedWorkspaceSplitterPersistence()
        {
            Application.Idle -= SharedWorkspaceSplitterPersistenceOnIdle;
            _pendingSharedWorkspaceSplitterPersistence = null;
        }

        private void FlushPendingSharedWorkspaceSplitterPersistence()
        {
            //Never start a settings write inside the transaction/dirty-editor close decision.
            if (_isClosingApplication)
            {
                return;
            }

            var pending = _pendingSharedWorkspaceSplitterPersistence;

            CancelPendingSharedWorkspaceSplitterPersistence();

            if (!pending.HasValue)
            {
                return;
            }

            PersistSharedWorkspaceSplitterDistance(pending.Value.DomainUser, pending.Value.MotherPid, pending.Value.Distance);
        }

        private void PersistSharedWorkspaceSplitterDistance(string domainUser, string motherPid, int currentDistance)
        {
            //The captured width was already validated. A hide/resize or canceled newer drag must not substitute the new live panel width, or invalidate this accepted receipt.
            if (IsDisposed || Disposing || !MatchesSharedWorkspaceSplitterScope(domainUser, motherPid)
                || currentDistance < 0 || currentDistance == _sharedWorkspacePreferredDistance)
            {
                return;
            }

            try
            {
                var previousUseWaitCursor = Application.UseWaitCursor;
                var previousCursor = Cursor.Current;

                try
                {
                    Application.UseWaitCursor = true;
                    Cursor.Current = Cursors.WaitCursor;

                    using var splitterPersistenceScope = TraceLogger.Time("Performance.UI", "MainForm.Splitter.LR.Persistence", context: null);

                    JasonQueryRepository.WriteSplitterSettingOrThrow
                    (
                        domainUser,
                        motherPid,
                        SharedWorkspaceSplitterSettingName,
                        currentDistance
                    );

                    _sharedWorkspacePreferredDistance = currentDistance;
                }
                finally
                {
                    try
                    {
                        Application.UseWaitCursor = previousUseWaitCursor;
                    }
                    finally
                    {
                        Cursor.Current = previousCursor;
                    }
                }
            }
            catch (Exception ex)
            {
                ExceptionDialogService.Show(this, ex);
            }
        }
    }

    //Pure layout policy: leaves VS2022 Designer output and C1 layout ownership untouched.
    internal static class MainFormSplitterDistancePolicy
    {
        internal static int Clamp(int preferred, int clientWidth, int splitterWidth, int minLeft, int minRight)
        {
            var minimum = Math.Max(0, minLeft);
            var maximum = clientWidth - Math.Max(0, splitterWidth) - Math.Max(0, minRight);

            if (maximum < minimum)
            {
                return -1;
            }

            return Math.Max(minimum, Math.Min(maximum, preferred));
        }

        internal static bool ShouldPersist(bool userDragging, bool restoring, bool visible, bool collapsed, int distance, int previousDistance)
        {
            return userDragging && !restoring && visible && !collapsed && distance >= 0 && distance != previousDistance;
        }
    }
}
