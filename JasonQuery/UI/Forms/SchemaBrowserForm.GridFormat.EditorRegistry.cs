using C1.Win.C1Input;
using C1.Win.C1TrueDBGrid;
using JasonLibrary.Core;
using System;
using System.Data;
using System.Globalization;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private readonly GridColumnEditorRegistry _gridColumnEditorRegistry = new GridColumnEditorRegistry();
        private C1DataColumn _attachedDataGridColumn;
        private GridColumnEditorDefinition _attachedDataGridEditor;
        private GridEditorEscapeRequest _gridEditorEscapeRequest;
        private DataGridEscapeMessageFilter _dataGridEscapeMessageFilter;

        private sealed class DataGridEscapeMessageFilter : IMessageFilter
        {
            private readonly SchemaBrowserForm _owner;

            public DataGridEscapeMessageFilter(SchemaBrowserForm owner)
            {
                _owner = owner;
            }

            public bool PreFilterMessage(ref Message m)
            {
                const int WM_KEYDOWN = 0x0100;

                if (m.Msg == WM_KEYDOWN && m.WParam.ToInt32() == (int)Keys.Escape)
                {
                    _owner.ObserveDataGridEditorEscape(m.HWnd);
                }

                //不攔截按鍵，由 C1 原生機制完成取消編輯。
                return false;
            }
        }

        private void RegisterDataGridEscapeMessageFilter()
        {
            if (_dataGridEscapeMessageFilter != null)
            {
                return;
            }

            _dataGridEscapeMessageFilter = new DataGridEscapeMessageFilter(this);
            Application.AddMessageFilter(_dataGridEscapeMessageFilter);

            Disposed += delegate
            {
                Application.RemoveMessageFilter(_dataGridEscapeMessageFilter);
                _dataGridEscapeMessageFilter = null;
                _gridEditorEscapeRequest = null;
            };
        }

        private void RegisterGridDataColumnMetadata(int columnIndex, string columnName, GridColumnContentKind contentKind,
                                                    bool isNullable, string defaultValue)
        {
            if (TryGetGridDataColumnInfo(columnName, out var columnInfo) && IsReadOnlyLargeTextColumn(columnInfo))
            {
                contentKind = GridColumnContentKind.LargeText;
            }

            _gridColumnEditorRegistry.Register(new GridColumnEditorDefinition
            {
                Metadata = new GridColumnEditorMetadata
                {
                    ColumnIndex = columnIndex,
                    ColumnName = columnName,
                    ContentKind = contentKind,
                    IsNullable = isNullable,
                    DefaultValue = defaultValue ?? string.Empty
                },
                Validator = PassThroughGridEditorValueValidator.Instance,
                Normalizer = new DefaultGridEditorValueNormalizer
                             (
                                 GridEditorDefaultValueBehavior.Ignore,
                                 GridEditorRequiredEmptyBehavior.KeepEmpty,
                                 GridEditorNullableEmptyBehavior.KeepEmpty
                             )
            });
        }

        private void RegisterGridDataColumnEditor(int columnIndex, Control editor, GridColumnEditorMetadata metadata,
                                                  IGridEditorValueValidator validator, IGridEditorValueNormalizer normalizer)
        {
            if (editor == null || metadata == null)
            {
                editor?.Dispose();
                return;
            }

            if (columnIndex < 0 || columnIndex >= c1GridData.Columns.Count)
            {
                editor.Dispose();
                return;
            }

            metadata.ColumnIndex = columnIndex;
            metadata.ColumnName = c1GridData.Columns[columnIndex].DataField;

            if (TryGetGridDataColumnInfo(metadata.ColumnName, out var columnInfo) && IsReadOnlyLargeTextColumn(columnInfo))
            {
                RegisterGridDataColumnMetadata(columnIndex, metadata.ColumnName, GridColumnContentKind.LargeText,
                                               columnInfo.IsNullable, metadata.DefaultValue);

                editor.Dispose();
                return;
            }

            var definition = new GridColumnEditorDefinition
            {
                Editor = editor,
                Metadata = metadata,
                Validator = validator ?? PassThroughGridEditorValueValidator.Instance,
                Normalizer = normalizer ?? new DefaultGridEditorValueNormalizer
                                           (
                                               GridEditorDefaultValueBehavior.Ignore,
                                               GridEditorRequiredEmptyBehavior.KeepEmpty,
                                               GridEditorNullableEmptyBehavior.KeepEmpty
                                           )
            };

            //C1 的欄位 Editor 也會被 FilterBar 共用。只註冊，不在此處永久掛上。
            c1GridData.Columns[columnIndex].EnableDateTimeEditor = false;

            _gridDataColumnEditors.Add(editor);
            _gridColumnEditorRegistry.Register(definition);

            editor.Leave += GridDataColumnEditor_Leave;
            editor.KeyPress += GridDataColumnEditor_KeyPress;
            editor.MouseDown += GridDataColumnEditor_MouseDown;
        }

        private void UnregisterGridDataColumnEditorEvents(Control editor)
        {
            if (editor == null)
            {
                return;
            }

            editor.Leave -= GridDataColumnEditor_Leave;
            editor.KeyPress -= GridDataColumnEditor_KeyPress;
            editor.MouseDown -= GridDataColumnEditor_MouseDown;
        }

        private bool TryGetGridColumnEditorDefinition(int columnIndex, out GridColumnEditorDefinition definition)
        {
            definition = null;

            if (columnIndex < 0 || columnIndex >= c1GridData.Columns.Count)
            {
                return false;
            }

            var columnName = c1GridData.Columns[columnIndex].DataField;

            return _gridColumnEditorRegistry.TryGet(columnName, out definition);
        }

        private bool PrepareDataGridColumnEditorForEdit(int columnIndex, DataRow dataRow, string columnName)
        {
            if (c1GridData.EditActive || c1GridData.FocusedSplit?.FilterActive == true)
            {
                return false;
            }

            //若上一次 ESC 的 BeginInvoke 尚未執行，先完成其確切資料格的還原，再開始新編輯。
            CompleteGridEditorEscape();

            ReleaseDataGridColumnEditorAfterNativeExit();

            if (!TryGetGridColumnEditorDefinition(columnIndex, out var definition) || definition.Editor == null)
            {
                return true; //無專用 Editor 的欄位維持原生編輯路徑。
            }

            var column = c1GridData.Columns[columnIndex];

            if (!IsUsableTableDataRow(dataRow) || dataRow.RowState == DataRowState.Deleted
                || !ReferenceEquals(dataRow.Table, _dtTableData)
                || !string.Equals(column.DataField, columnName, StringComparison.Ordinal)
                || !string.Equals(definition.Metadata.ColumnName, columnName, StringComparison.Ordinal)
                || !dataRow.Table.Columns.Contains(columnName))
            {
                return false;
            }

            //快照屬於已授權的 DataRow + DataColumn，不從 Enter 或後續 focus 重新推測。
            ClearGridEditorEditingState(definition);

            definition.EditingRow = dataRow;
            definition.OriginalDataValue = dataRow[columnName];
            definition.OriginalDisplayText = definition.OriginalDataValue == DBNull.Value ? MyLibrary.GridNullShowAs : Convert.ToString(definition.OriginalDataValue, CultureInfo.CurrentCulture) ?? string.Empty;

            _attachedDataGridColumn = column;
            _attachedDataGridEditor = definition;
            column.Editor = definition.Editor;

            return true;
        }

        private void ReleaseDataGridColumnEditorAfterNativeExit()
        {
            if (_attachedDataGridColumn == null || c1GridData.IsDisposed
                || (c1GridData.EditActive && c1GridData.FocusedSplit?.FilterActive != true))
            {
                return;
            }

            CompleteGridEditorEscape();

            //FilterBar 或下一次資料編輯不得沿用上一個專用 Editor。
            var column = _attachedDataGridColumn;
            var definition = _attachedDataGridEditor;

            _attachedDataGridColumn = null;
            _attachedDataGridEditor = null;

            if (ReferenceEquals(column.Editor, definition?.Editor))
            {
                column.Editor = null;
            }

            ClearGridEditorEditingState(definition);
        }

        private void CompleteDataGridColumnEditorExit()
        {
            if (IsDisposed || Disposing || c1GridData.IsDisposed || c1GridData.EditActive)
            {
                return;
            }

            CompleteGridEditorEscape();
            ReleaseDataGridColumnEditorAfterNativeExit();
            RestoreDataGridUiAfterNativeEditExit();
        }

        private void ObserveDataGridEditorEscape(IntPtr hwnd)
        {
            //只處理已證實受影響的原生 TextBox；數值／日曆 Editor 的 ESC 行為不變。
            var definition = _attachedDataGridEditor;

            if (IsDisposed || Disposing || !IsHandleCreated || c1GridData.IsDisposed
                || tabSchemaBrowser.SelectedTab != tabData || !c1GridData.EditActive
                || c1GridData.FocusedSplit?.FilterActive == true
                || !(definition?.Editor is TextBoxBase editor) || editor.IsDisposed
                || c1GridData.Col < 0 || c1GridData.Col >= c1GridData.Columns.Count
                || !(editor.ContainsFocus || c1GridData.ContainsFocus)
                || !ReferenceEquals(definition.EditingRow, GetGridEditorBoundRow())
                || !ReferenceEquals(_attachedDataGridColumn, c1GridData.Columns[c1GridData.Col]))
            {
                return;
            }

            var target = Control.FromChildHandle(hwnd);

            if (target == null || !(ReferenceEquals(target, editor) || editor.Contains(target)
                || ReferenceEquals(target, c1GridData) || c1GridData.Contains(target)))
            {
                return;
            }

            var row = definition.EditingRow;

            if (row == null || definition.OriginalDataValue == null || !row.Table.Columns.Contains(definition.Metadata.ColumnName))
            {
                return;
            }

            var request = new GridEditorEscapeRequest(definition, row, row.Table.Columns[definition.Metadata.ColumnName]);

            _gridEditorEscapeRequest = request;

            BeginInvoke(new Action(() =>
            {
                if (!ReferenceEquals(_gridEditorEscapeRequest, request))
                {
                    return;
                }

                //例如 ESC 只是關閉 IME 候選視窗、實際 Cell 仍在編輯，不要取消其資料。
                if (c1GridData.IsDisposed || c1GridData.EditActive)
                {
                    _gridEditorEscapeRequest = null;

                    return;
                }

                CompleteDataGridColumnEditorExit();
            }));
        }

        private bool IsPendingDataGridEscapeForCurrentCell()
        {
            var request = _gridEditorEscapeRequest;

            return request != null && c1GridData.Col >= 0 && c1GridData.Col < c1GridData.Columns.Count
                   && ReferenceEquals(request.Row, GetGridEditorBoundRow())
                   && string.Equals(request.Column.ColumnName, c1GridData.Columns[c1GridData.Col].DataField, StringComparison.Ordinal);
        }

        private void CompleteGridEditorEscape()
        {
            var request = _gridEditorEscapeRequest;

            if (request == null || c1GridData.EditActive)
            {
                return;
            }

            //在還原以前先消耗這次取消意圖，避免 re-entrant Grid 事件再次執行。
            _gridEditorEscapeRequest = null;

            if (!ReferenceEquals(_attachedDataGridEditor, request.Definition))
            {
                return;
            }

            ClearGridEditorEditingState(request.Definition);

            //正常 ESC 不應有資料寫入；若 C1 已改動該格，只復原這一格的編輯前實際值。
            if (request.RestoreOriginalValue(_dtTableData))
            {
                ClearModifiedCellTip(c1GridData);
                RefreshTableEditStateMarkers();
            }
        }

        private void GridDataColumnEditor_KeyPress(object sender, KeyPressEventArgs e)
        {
            var editor = sender as Control;

            if (!_gridColumnEditorRegistry.TryGet(editor, out var definition))
            {
                return;
            }

            if (c1GridData.FocusedSplit?.FilterActive == true || definition.EditingRow == null)
            {
                return;
            }

            e.Handled = !definition.Validator.IsKeyPressAllowed(editor, e.KeyChar, definition.Metadata);
        }

        private void GridDataColumnEditor_MouseDown(object sender, MouseEventArgs e)
        {
            if (e.Button != MouseButtons.Right)
            {
                return;
            }

            var editor = sender as Control;

            if (editor != null)
            {
                editor.ContextMenuStrip = _nullContextMenu;
            }
        }

        private void GridDataColumnEditor_Leave(object sender, EventArgs e)
        {
            var editor = sender as Control;

            if (!_gridColumnEditorRegistry.TryGet(editor, out var definition))
            {
                return;
            }

            //Only a previously captured data row can authorize a write. Never resolve a new row on Leave.
            var editingRow = definition.EditingRow;
            var escape = _gridEditorEscapeRequest;

            if (escape != null && ReferenceEquals(escape.Definition, definition)
                && ReferenceEquals(escape.Row, editingRow))
            {
                //先阻止本次 Leave 進入驗證／寫回；C1 結束後再依快照確認資料沒有被改動。
                ClearGridEditorEditingState(definition);

                ApplyGridEditorDisplayText(editor, escape.OriginalDisplayText);

                return;
            }

            if (c1GridData.FocusedSplit?.FilterActive == true || !IsUsableTableDataRow(editingRow)
                || editingRow.RowState == DataRowState.Deleted || !ReferenceEquals(editingRow.Table, _dtTableData))
            {
                ClearGridEditorEditingState(definition);
                return;
            }

            var metadata = definition.Metadata;
            var inputValue = editor.Text ?? string.Empty;

            var validationResult = string.Equals(inputValue, MyLibrary.GridNullShowAs, StringComparison.Ordinal)
                                   ? GridEditorValidationResult.Valid(inputValue)
                                   : definition.Validator.Validate(inputValue, metadata);

            if (!validationResult.IsValid)
            {
                RestoreInvalidGridEditorValue(editor, definition);
                return;
            }

            var normalizedResult = definition.Normalizer.Normalize(inputValue, validationResult, metadata, MyLibrary.GridNullShowAs);

            ApplyGridEditorDisplayText(editor, normalizedResult.DisplayText);

            if (editingRow != null && editingRow.Table.Columns.Contains(metadata.ColumnName))
            {
                editingRow[metadata.ColumnName] = normalizedResult.DataValue ?? DBNull.Value;
            }

            ClearGridEditorEditingState(definition);

            RefreshTableEditStateMarkers();
            c1GridData_AfterColUpdate(null, null);
        }

        private DataRow GetGridEditorBoundRow()
        {
            if (c1GridData.Row < 0)
            {
                return null;
            }

            try
            {
                var view = c1GridData.GetDataBoundItem(c1GridData.Row) as DataRowView;
                var row = view?.Row;

                return IsUsableTableDataRow(row) && row.RowState != DataRowState.Deleted && ReferenceEquals(row.Table, _dtTableData) ? row : null;
            }
            catch
            {
                //A missing or stale binding does not authorize a data write.
                return null;
            }
        }

        private void ClearGridDataColumnEditorSessions()
        {
            _gridEditorEscapeRequest = null;

            foreach (var editor in _gridDataColumnEditors)
            {
                if (_gridColumnEditorRegistry.TryGet(editor, out var definition))
                {
                    ClearGridEditorEditingState(definition);
                }
            }
        }

        private void RestoreInvalidGridEditorValue(Control editor, GridColumnEditorDefinition definition)
        {
            var displayText = definition.OriginalDisplayText ?? string.Empty;

            ApplyGridEditorDisplayText(editor, displayText);

            var editingRow = definition.EditingRow;

            if (IsUsableTableDataRow(editingRow) && editingRow.RowState != DataRowState.Deleted
                && ReferenceEquals(editingRow.Table, _dtTableData) && editingRow.Table.Columns.Contains(definition.Metadata.ColumnName)
                && definition.OriginalDataValue != null)
            {
                editingRow[definition.Metadata.ColumnName] = definition.OriginalDataValue;
            }

            ClearGridEditorEditingState(definition);

            RefreshTableEditStateMarkers();
            c1GridData_AfterColUpdate(null, null);
        }

        private static void ClearGridEditorEditingState(GridColumnEditorDefinition definition)
        {
            if (definition == null)
            {
                return;
            }

            definition.EditingRow = null;
            definition.OriginalDataValue = null;
            definition.OriginalDisplayText = string.Empty;
        }

        private static void ApplyGridEditorDisplayText(Control editor, string displayText)
        {
            var normalizedText = displayText ?? string.Empty;

            if (editor is C1DateEdit dateEditor)
            {
                if (string.IsNullOrEmpty(normalizedText) || string.Equals(normalizedText, MyLibrary.GridNullShowAs, StringComparison.Ordinal))
                {
                    dateEditor.Value = null;
                    dateEditor.Text = normalizedText;
                    return;
                }

                dateEditor.Value = normalizedText;
                dateEditor.Text = normalizedText;
                return;
            }

            editor.Text = normalizedText;
        }
    }
}
