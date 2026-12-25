using JasonQuery.Core.SchemaExplorer.Selection;
using System;

namespace JasonQuery.UI.LeftPanel
{
    //B1-C3C2A: explicit allowlist. Source-grid display indices never cross the dispatch boundary.
    public enum SharedSchemaExplorerInputKind
    {
        DoubleClick = 1,
        Enter = 2,
        RightClick = 3,
        LeftClick = 4
    }

    public static class SharedSchemaExplorerInteractionPolicy
    {
        public static bool TryGetAction(LeftPanelTargetKind activeTarget, SchemaExplorerSelectionInfo selection, SharedSchemaExplorerInputKind input, out SchemaExplorerActionKind action)
        {
            action = SchemaExplorerActionKind.SelectionChanged;

            if (selection == null || selection.Kind == SchemaExplorerSelectionKind.Invalid || selection.Kind == SchemaExplorerSelectionKind.None)
            {
                return false;
            }

            //Only a qualified object group can route LeftClick to SchemaBrowser; ordinary C1 group navigation never becomes a Query paste.
            if (input != SharedSchemaExplorerInputKind.DoubleClick && input != SharedSchemaExplorerInputKind.Enter && input != SharedSchemaExplorerInputKind.LeftClick)
            {
                return false;
            }

            //The receiver contract requires portable -1 indices, but a C1 event carries a live display index. Normalize for policy validation; the existing bridge later creates its own full semantic copy before invoking the receiver.
            var portable = new SchemaExplorerSelectionInfo
            {
                Kind = selection.Kind,
                SourceType = selection.SourceType,
                DisplayRowIndex = -1,
                GroupLevel = -1,
                IsGroupRow = selection.IsGroupRow,
                IsColumnInfoRow = selection.IsColumnInfoRow,
                SchemaType = selection.SchemaType,
                SchemaName = selection.SchemaName
            };

            if (input == SharedSchemaExplorerInputKind.LeftClick)
            {
                if (activeTarget != LeftPanelTargetKind.SchemaBrowserForm || !SchemaExplorerReceiverActionPolicy.CanDisplayInSchemaBrowser(portable, SchemaExplorerActionKind.SelectionChanged))
                {
                    return false;
                }

                action = SchemaExplorerActionKind.SelectionChanged;
                return true;
            }

            if (activeTarget == LeftPanelTargetKind.QueryForm)
            {
                //Only route the action here. The complete read-only name identity is validated by the receiving form after dispatch.
                if (!SchemaExplorerReceiverActionPolicy.CanRouteQueryPaste(portable, SchemaExplorerActionKind.DoubleClick))
                {
                    return false;
                }

                action = SchemaExplorerActionKind.DoubleClick;
                return true;
            }

            if (activeTarget == LeftPanelTargetKind.SchemaBrowserForm && SchemaExplorerReceiverActionPolicy.CanDisplayInSchemaBrowser(portable, SchemaExplorerActionKind.SelectionChanged))
            {
                action = SchemaExplorerActionKind.SelectionChanged;
                return true;
            }

            return false;
        }

        public static bool CanCopyDisplayName(SchemaExplorerSelectionInfo selection)
        {
            return selection != null && (selection.Kind == SchemaExplorerSelectionKind.SchemaObject || selection.Kind == SchemaExplorerSelectionKind.ColumnInfo || selection.Kind == SchemaExplorerSelectionKind.ExternalObject) && !string.IsNullOrWhiteSpace(selection.SchemaName);
        }
    }

    //V15: only a matching, single-use left gesture can authorize MouseUp navigation.
    internal sealed class SharedSchemaExplorerMouseGestureGate
    {
        private object _pressedGrid;
        private int _pressedRow;
        private int _pressedX;
        private int _pressedY;
        private int _dragWidth;
        private int _dragHeight;

        internal void Begin(object grid, bool isLeftButton, int row, int x, int y, int dragWidth, int dragHeight)
        {
            Cancel();

            if (!isLeftButton || grid == null || row < 0 || dragWidth <= 0 || dragHeight <= 0)
            {
                return;
            }

            _pressedGrid = grid;
            _pressedRow = row;
            _pressedX = x;
            _pressedY = y;
            _dragWidth = dragWidth;
            _dragHeight = dragHeight;
        }

        internal void ObserveMove(object grid, bool isLeftButtonDown, int x, int y)
        {
            //Once a drag is observed, returning to the original point cannot recreate the proof.
            if (_pressedGrid != null && (!isLeftButtonDown || !ReferenceEquals(_pressedGrid, grid) || !IsWithinClickTolerance(x, y)))
            {
                Cancel();
            }
        }

        internal bool TryConsume(object grid, bool isLeftButton, int row, int x, int y)
        {
            //Check release coordinates as well: C1 may not deliver every intermediate MouseMove.
            var authorized = isLeftButton && grid != null && ReferenceEquals(_pressedGrid, grid)
                             && row >= 0 && row == _pressedRow && IsWithinClickTolerance(x, y);

            Cancel();

            return authorized;
        }

        private bool IsWithinClickTolerance(int x, int y)
        {
            //SystemInformation.DragSize is the full rectangle centered on the press point.
            var left = (long)_pressedX - _dragWidth / 2;
            var top = (long)_pressedY - _dragHeight / 2;

            return x >= left && x < left + _dragWidth && y >= top && y < top + _dragHeight;
        }

        internal void Cancel()
        {
            _pressedGrid = null;
        }
    }
}
