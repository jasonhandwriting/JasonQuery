using JasonQuery.Core.Config;
using JasonQuery.Core.Logging;
using JasonQuery.UI.LeftPanel;
using System;
using System.Data;
using System.Diagnostics;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private string _sqlNavigatorSourceEditorText;
        private bool _sqlNavigatorNavigating;
        private const int LargeEditorStylingThreshold = 512 * 1024;
        private bool _ownsLargeEditorStylingCursor;
        private Timer _largeEditorStylingCursorTimer;
        private Stopwatch _sqlNavigatorPaintWatch;
        private int _sqlNavigatorStyledBefore;
        private int _sqlNavigatorPaintTarget;

        //Native Scintilla incremental styling avoids styling the entire distance before rendering a distant caret. Small editors keep the existing mode.
        private void UpdateLargeEditorStylingMode()
        {
            var mode = editor.TextLength >= LargeEditorStylingThreshold ? ScintillaNET.IdleStyling.ToVisible : ScintillaNET.IdleStyling.None;

            if (editor.IdleStyling != mode)
            {
                editor.IdleStyling = mode;
            }

            RefreshLargeEditorStylingCursor();
        }

        //Observe native styling, including ordinary keyboard/scroll navigation, independently of F9 and tracing.
        private void InitializeLargeEditorStylingFeedback()
        {
            editor.Painted += OnLargeEditorStylingFeedbackChanged;
            editor.VisibleChanged += OnLargeEditorStylingFeedbackChanged;
            editor.Disposed += OnLargeEditorStylingDisposed;
        }

        private void OnLargeEditorStylingFeedbackChanged(object sender, EventArgs e)
        {
            RefreshLargeEditorStylingCursor();
        }

        private void OnLargeEditorStylingDisposed(object sender, EventArgs e)
        {
            ReleaseLargeEditorStylingCursor();
        }

        private int GetVisibleEditorStylingEnd()
        {
            var lastDisplayLine = editor.FirstVisibleLine + Math.Max(1, editor.LinesOnScreen) - 1;

            //The bundled DocLineFromVisible wrapper clamps to document line count, which is not a valid upper bound for wrapped display lines. Use the same native message without that clamp.
            const int SciDocLineFromVisible = 2221;

            var documentLine = editor.DirectMessage(SciDocLineFromVisible, new IntPtr(lastDisplayLine), IntPtr.Zero).ToInt32();
            var lastDocumentLine = Math.Max(0, Math.Min(documentLine, editor.Lines.Count - 1));

            return editor.Lines[lastDocumentLine].EndPosition;
        }

        private void RefreshLargeEditorStylingCursor()
        {
            if (!_isFormLoadFinished || IsDisposed || Disposing || editor == null || editor.IsDisposed
                || editor.Disposing || !editor.IsHandleCreated || !editor.Visible
                || editor.IdleStyling != ScintillaNET.IdleStyling.ToVisible)
            {
                ReleaseLargeEditorStylingCursor();

                return;
            }

            //Do not take over an existing query/file-opening wait cursor or restore it on our own.
            if (Application.UseWaitCursor || UseWaitCursor || _isBusy)
            {
                return;
            }

            //ToVisible need not finish styling the rest of the document; observe only the current viewport.
            if (editor.GetEndStyled() >= GetVisibleEditorStylingEnd())
            {
                ReleaseLargeEditorStylingCursor();

                return;
            }

            if (_ownsLargeEditorStylingCursor)
            {
                //An application-level wait cursor reset may also reset the WinForms control flag.
                if (!editor.UseWaitCursor)
                {
                    editor.UseWaitCursor = true;
                }

                return;
            }

            if (editor.UseWaitCursor)
            {
                return;
            }

            //The ScintillaNET setter also sends SCI_SETCURSOR to the native editor.
            //No application-wide wait cursor, forced painting, or forced full-document styling.
            _ownsLargeEditorStylingCursor = true;
            editor.UseWaitCursor = true;

            //Fallback observation only while this editor owns the cursor, in case native idle styling does not raise a final Painted notification. The timer runs on the UI thread.
            _largeEditorStylingCursorTimer = new Timer { Interval = 200 };
            _largeEditorStylingCursorTimer.Tick += OnLargeEditorStylingFeedbackChanged;
            _largeEditorStylingCursorTimer.Start();
        }

        private void ReleaseLargeEditorStylingCursor()
        {
            _largeEditorStylingCursorTimer?.Dispose();
            _largeEditorStylingCursorTimer = null;

            if (!_ownsLargeEditorStylingCursor)
            {
                return;
            }

            _ownsLargeEditorStylingCursor = false;

            if (editor != null && !editor.IsDisposed && !editor.Disposing && editor.IsHandleCreated)
            {
                editor.UseWaitCursor = false;
            }
        }

        private void CancelSqlNavigatorPaintObservation()
        {
            editor.Painted -= OnSqlNavigatorFirstPainted;
            _sqlNavigatorPaintWatch = null;
        }

        private void BeginSqlNavigatorPaintObservation(int start)
        {
            CancelSqlNavigatorPaintObservation();

            if (!TraceLogger.IsEnabled)
            {
                return;
            }

            _sqlNavigatorStyledBefore = editor.GetEndStyled();
            _sqlNavigatorPaintTarget = start;
            _sqlNavigatorPaintWatch = Stopwatch.StartNew();

            TraceLogger.LogStage("Performance.UI", "QueryForm.SqlNavigator.PaintPending", new TraceLogContext
            {
                Message = $"length={editor.TextLength}; lines={editor.Lines.Count}; target={start}; endStyled={_sqlNavigatorStyledBefore}; idle={editor.IdleStyling}; wrap={editor.WrapMode}; fold={editor.AutomaticFold}"
            });
        }

        private void OnSqlNavigatorFirstPainted(object sender, EventArgs e)
        {
            var watch = _sqlNavigatorPaintWatch;

            CancelSqlNavigatorPaintObservation();

            if (watch == null || IsDisposed || Disposing)
            {
                return;
            }

            TraceLogger.LogStage("Performance.UI", "QueryForm.SqlNavigator.FirstPainted", new TraceLogContext
            {
                Message = $"elapsedMs={watch.ElapsedMilliseconds}; target={_sqlNavigatorPaintTarget}; endStyledBefore={_sqlNavigatorStyledBefore}; endStyledAfter={editor.GetEndStyled()}; idle={editor.IdleStyling}; wrap={editor.WrapMode}; fold={editor.AutomaticFold}"
            });
        }

        internal event Action<QueryForm> SqlNavigatorInvalidated;

        //TextChanged revokes both the working table and its source-text authority.
        //No parsing, table creation or full editor access is permitted here.
        internal void InvalidateSqlNavigator()
        {
            _dtSqlNavigatorTable = null;
            _sqlNavigatorSourceEditorText = null;

            if (editor != null && !editor.IsDisposed)
            {
                CancelSqlNavigatorPaintObservation();
            }

            if (AppConfigHelper.EnableSqlNavigator && !IsDisposed && !Disposing)
            {
                var editorWasFocused = editor != null && !editor.IsDisposed && editor.Focused;

                SqlNavigatorInvalidated?.Invoke(this);

                //A programmatic left-page change must not interrupt typing in the editor.
                if (editorWasFocused && !IsDisposed && !Disposing && !editor.IsDisposed && !editor.Focused && editor.CanFocus)
                {
                    editor.Focus();
                }
            }
        }

        //Only MainForm's explicit F9 demand may enter this boundary.
        internal bool EnsureSqlNavigatorCurrent()
        {
            if (!AppConfigHelper.EnableSqlNavigator || IsDisposed || Disposing || InvokeRequired
                || !_isFormLoadFinished || _isBusy || HasPendingFileOpen || !HasSqlNavigatorContentForMainPanel)
            {
                return false;
            }

            //Reject oversized documents before materializing the full editor text.
            if (editor.TextLength > SqlNavigatorOutlinePolicy.MaximumDocumentLength)
            {
                _dtSqlNavigatorTable = SqlNavigatorOutlinePolicy.CreateEmptyTable();
                _sqlNavigatorSourceEditorText = null;

                return true;
            }

            var editorText = editor.Text;

            if (_dtSqlNavigatorTable != null && string.Equals(_sqlNavigatorSourceEditorText, editorText, StringComparison.Ordinal))
            {
                return true;
            }

            //Do not retain a previous working table if the build fails.
            _dtSqlNavigatorTable = null;
            _sqlNavigatorSourceEditorText = null;

            using var performanceScope = TraceLogger.Time("Performance.UI", "QueryForm.SqlNavigator.Build", context: null);

            var table = BuildSqlNavigatorTable(editorText);

            _dtSqlNavigatorTable = table;
            _sqlNavigatorSourceEditorText = editorText;

            TraceLogger.LogStage("Performance.UI", "QueryForm.SqlNavigator.Outline", new TraceLogContext
            {
                ReturnedRows = table.Rows.Count,
                Message = SqlNavigatorOutlinePolicy.GetStatus(table).ToString()
            });

            return true;
        }

        //A non-navigable status is not a Snapshot and does not confer row authority.
        internal bool TryGetCurrentSqlNavigatorStatus(string activeIdentity, out SqlNavigatorOutlineStatus status, out int rowCount)
        {
            status = SqlNavigatorOutlineStatus.Unavailable;
            rowCount = 0;

            if (!AppConfigHelper.EnableSqlNavigator || _dtSqlNavigatorTable == null || IsDisposed || Disposing
                || editor == null || editor.IsDisposed || !string.Equals(AccessibleDescription, activeIdentity, StringComparison.Ordinal))
            {
                return false;
            }

            //The oversized-document result intentionally never reads the full text.
            if (_sqlNavigatorSourceEditorText == null)
            {
                if (editor.TextLength <= SqlNavigatorOutlinePolicy.MaximumDocumentLength)
                {
                    return false;
                }
            }
            else if (!string.Equals(_sqlNavigatorSourceEditorText, editor.Text, StringComparison.Ordinal))
            {
                return false;
            }

            status = SqlNavigatorOutlinePolicy.GetStatus(_dtSqlNavigatorTable);
            rowCount = _dtSqlNavigatorTable.Rows.Count;

            return true;
        }

        internal SharedSqlNavigatorSnapshot CaptureSharedSqlNavigatorSnapshot()
        {
            if (!AppConfigHelper.EnableSqlNavigator || _dtSqlNavigatorTable == null || _dtSqlNavigatorTable.Rows.Count == 0)
            {
                return null;
            }

            return SharedSqlNavigatorSnapshotPolicy.Create
            (
                AccessibleDescription,
                _dtSqlNavigatorTable,
                _sqlNavigatorSourceEditorText
            );
        }

        internal bool IsSharedSqlNavigatorSnapshotCurrent(SharedSqlNavigatorSnapshot snapshot, LeftPanelContext context, string activeIdentity)
        {
            return AppConfigHelper.EnableSqlNavigator && snapshot != null
                   && _dtSqlNavigatorTable != null
                   && !IsDisposed
                   && !Disposing
                   && string.Equals(AccessibleDescription, activeIdentity, StringComparison.Ordinal)
                   && snapshot.IsCurrent(context, activeIdentity, _dtSqlNavigatorTable, editor.Text);
        }

        internal bool TryNavigateSharedSqlNavigatorPosition(SharedSqlNavigatorSnapshot snapshot, LeftPanelContext context, string activeIdentity, int oneBasedPosition)
        {
            if (!AppConfigHelper.EnableSqlNavigator || snapshot == null || _dtSqlNavigatorTable == null
                || IsDisposed || Disposing || InvokeRequired || !_isFormLoadFinished || _isBusy || HasPendingFileOpen
                || editor == null || editor.IsDisposed || !editor.CanFocus || _sqlNavigatorNavigating
                || !string.Equals(AccessibleDescription, activeIdentity, StringComparison.Ordinal))
            {
                return false;
            }

            using var performanceScope = TraceLogger.Time("Performance.UI", "QueryForm.SqlNavigator.Navigate", context: null);

            _sqlNavigatorNavigating = true;

            try
            {
                int zeroBasedStart;
                int endExclusive;

                //Revalidate the live publication before moving the caret. Do not log SQL text.
                using (TraceLogger.Time("Performance.UI", "QueryForm.SqlNavigator.Navigate.Validate", context: null))
                {
                    if (!snapshot.TryResolveRange(context, activeIdentity, _dtSqlNavigatorTable, editor.Text, oneBasedPosition, out zeroBasedStart, out endExclusive)
                        || zeroBasedStart >= editor.TextLength || endExclusive > editor.TextLength)
                    {
                        return false;
                    }
                }

                BeginSqlNavigatorPaintObservation(zeroBasedStart);

                //ScintillaNET.SetSelection(caret, anchor): keep the caret at the statement start.
                using (TraceLogger.Time("Performance.UI", "QueryForm.SqlNavigator.Navigate.SetSelection", context: null))
                {
                    editor.SetSelection(zeroBasedStart, endExclusive);
                }

                using (TraceLogger.Time("Performance.UI", "QueryForm.SqlNavigator.Navigate.Focus", context: null))
                {
                    editor.Focus();
                }

                using (TraceLogger.Time("Performance.UI", "QueryForm.SqlNavigator.Navigate.ScrollCaret", context: null))
                {
                    editor.ScrollCaret();
                }

                RefreshLargeEditorStylingCursor();

                //SCN_PAINTED is delivered after native rendering, which may happen after this mouse callback has returned. Observe just one paint.
                if (_sqlNavigatorPaintWatch != null)
                {
                    editor.Painted += OnSqlNavigatorFirstPainted;
                }

                return true;
            }
            finally
            {
                _sqlNavigatorNavigating = false;
            }
        }

        private DataTable BuildSqlNavigatorTable(string editorText)
        {
            return SqlNavigatorOutlinePolicy.Build(editorText, _currentSourceType);
        }
    }
}
