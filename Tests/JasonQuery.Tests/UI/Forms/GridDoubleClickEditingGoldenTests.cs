using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Source-wiring contracts: the native C1 mouse/keyboard event sequence is a separate VM GUI gate.
    [TestClass]
    [TestCategory("GDC")]
    public sealed class GridDoubleClickEditingGoldenTests
    {
        private const string Forms = "JasonQuery/UI/Forms/";
        private const string Browser = Forms + "SchemaBrowserForm.cs";
        private const string Designer = Forms + "SchemaBrowserForm.Designer.cs";
        private const string TableEdit = Forms + "SchemaBrowserForm.TableEdit.cs";
        private const string CellEdit = Forms + "SchemaBrowserForm.TableEdit.CellEditor.cs";
        private const string TableQuery = Forms + "SchemaBrowserForm.TableDataQuery.cs";
        private const string Filter = Forms + "SchemaBrowserForm.TableEdit.Filter.cs";
        private const string ButtonStatus = Forms + "SchemaBrowserForm.TableEdit.ButtonStatus.cs";
        private const string EditorLifecycle = Forms + "SchemaBrowserForm.GridFormat.EditorLifecycle.cs";
        private const string EditorRegistry = Forms + "SchemaBrowserForm.GridFormat.EditorRegistry.cs";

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

            Assert.Fail("Cannot locate repository source: " + path);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            //Standalone comments are not implementation evidence. Ignore formatting and line-ending differences.
            return Regex.Replace(Regex.Replace(source, @"(?m)^\s*//[^\r\n]*", string.Empty), @"\s+", string.Empty);
        }

        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var signature = string.Join(@"\s+", declaration.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var start = Regex.Match(source, @"(?m)^(?<indent>[ \t]*)" + signature + @"\s*\(");

            Assert.IsTrue(start.Success, "Missing method: " + declaration);

            var tail = source.Substring(start.Index + start.Length);
            var end = Regex.Match(tail, @"(?m)^" + Regex.Escape(start.Groups["indent"].Value) + @"\}[ \t]*$");

            Assert.IsTrue(end.Success, "Missing end: " + declaration);
            return Compact(source.Substring(start.Index, start.Length + end.Index + end.Length));
        }

        private static void Require(string source, string token)
        {
            Assert.IsTrue(Compact(source).Contains(Compact(token)), "Missing: " + token);
        }

        private static void Reject(string source, string token)
        {
            Assert.IsFalse(Compact(source).Contains(Compact(token)), "Unexpected: " + token);
        }

        private static void RequireInOrder(string source, params string[] tokens)
        {
            var compact = Compact(source);
            var offset = 0;

            foreach (var token in tokens)
            {
                var part = Compact(token);
                var index = compact.IndexOf(part, offset, StringComparison.Ordinal);

                Assert.IsTrue(index >= 0, "Missing or out of order: " + token);

                offset = index + part.Length;
            }
        }

        private static string BeforeEdit()
        {
            return Member(Browser, "private void c1GridData_BeforeColEdit");
        }

        private static string DoubleClick()
        {
            return Member(Browser, "private void c1GridData_MouseDoubleClick");
        }

        private static string Dispatch()
        {
            return Member(Browser, "private void DispatchDataGridDoubleClick");
        }

        private static string Target()
        {
            return Member(Browser, "private bool TryResolveDataGridCellEditTarget");
        }

        [TestMethod]
        public void GDC01_ExistingDeclaredTypeClassificationAndDialogEligibilityRemain()
        {
            var shortType = Member(TableEdit, "private bool IsShortDirectEditDataType");

            Require(shortType, "columnInfo.CategoryDataTypeKind == CategoryDataTypeKind.DateTime");
            Require(shortType, "columnInfo.CategoryDataTypeKind == CategoryDataTypeKind.Number");
            Require(shortType, "return columnInfo.CategoryDataTypeKind == CategoryDataTypeKind.String && columnInfo.ColumnSize < 10;");

            var eligibility = Member(TableEdit, "private bool CheckEditCellWithEditForm");

            Require(eligibility, "if (IsShortDirectEditDataType(columnInfo)) { return false; }");
            Require(eligibility, "_operationModeNewClone.Contains(operationMode)");
            Require(eligibility, "string.Equals(operationMode, \"NEW\", StringComparison.OrdinalIgnoreCase)");
            Require(eligibility, "CanOpenCellEditorForm(columnInfo)");
            Require(eligibility, "CellEditor(c1GridData)");
            Require(eligibility, "CellViewer(c1GridData)");

            var canEdit = Member(TableEdit, "private bool CanOpenCellEditorForm");

            RequireInOrder(canEdit, "IsReadOnlyLargeTextColumn(columnInfo)", "return false;", "CategoryDataTypeKind.LargeBinary", "return true;", "return IsTableDataColumnEditable(columnInfo);");
        }

        [TestMethod]
        public void GDC02_ExistingExplicitKeyboardMenuAndToolbarEntriesRemain()
        {
            var keys = Member(Browser, "protected override bool ProcessCmdKey");

            RequireInOrder(keys, "case Keys.F2:", "EditCell();", "btnEditCellData.PerformClick();", "case Keys.Shift | Keys.Enter:", "EditCellWithEditForm();");

            var mouse = Member(Browser, "private void c1Grid_MouseDown");

            RequireInOrder(mouse, "Items[GridColumn.EditCell].Click += delegate", "EditCell();", "ShortcutKeyDisplayString = \"F2\";");
            RequireInOrder(mouse, "Items[GridColumn.EditCellWithEditForm].Click += delegate", "EditCellWithEditForm();", "ShortcutKeyDisplayString = \"Shift+Enter\";");

            Require(Member(TableEdit, "private void btnEditCell_Click"), "EditCell();");
            Require(Member(TableEdit, "private void btnEditCellWithEditForm_Click"), "EditCellWithEditForm();");
            Require(Member(TableEdit, "private void EditCellWithEditForm"), "OpenCellEditorFormFromDataGrid(row, col, true);");

            var designer = ReadSource(Designer);

            Require(designer, "this.c1GridData.BeforeColEdit += new C1.Win.C1TrueDBGrid.BeforeColEditEventHandler(this.c1GridData_BeforeColEdit);");
            Require(designer, "this.c1GridData.MouseDoubleClick += new System.Windows.Forms.MouseEventHandler(this.c1GridData_MouseDoubleClick);");
        }

        [TestMethod]
        public void GDC03_ImplicitMouseEditIsCancelledBeforeWriteAuthorization()
        {
            var before = BeforeEdit();

            //C1 reports no typed character for native mouse initiation. Explicit EditActive and the intercepted F2 route remain independent. IME/event order needs VM verification.
            Require(before, @"if (e.KeyChar == '\0')");

            RequireInOrder(before, "_isDataGridFilterBarEditing", @"e.KeyChar == '\0'", "e.Cancel = true;", "return;", "TryAuthorizeBrowserDataEdit()", "_isInEditMode = true;");

            Reject(before, "Application.DoEvents");
            Reject(before, "SendKeys");
            Reject(before, "Thread.Sleep");

            //Do not disable AllowUpdate globally to solve the mouse interaction.
            Reject(Member(Browser, "private void c1Grid_MouseDown"), "AllowUpdate = false");
            Reject(DoubleClick(), "AllowUpdate = false");
        }

        [TestMethod]
        public void GDC04_ShortDeclaredTypesDoubleClickUsesAuthorizedInlineEntry()
        {
            var dispatch = Dispatch();

            RequireInOrder(dispatch, "if (IsShortDirectEditDataType(columnInfo))", "IsTableDataColumnEditable(columnInfo)", "EditCell();", "return;", "CheckEditCellWithEditForm(row, col);");

            Reject(dispatch, "EditActive = true");
            Reject(dispatch, "CellEditor(c1GridData)");
            Reject(dispatch, "CellViewer(c1GridData)");
        }

        [TestMethod]
        public void GDC05_ExternalDoubleClickNeverFallsBackToInlineOnRejection()
        {
            var dispatch = Dispatch();

            RequireInOrder(dispatch, "if (IsShortDirectEditDataType(columnInfo))", "EditCell();", "return;", "CheckEditCellWithEditForm(row, col);");

            Reject(dispatch, "if (!CheckEditCellWithEditForm");
            Reject(dispatch, "OpenCellEditorFormFromDataGrid(row, col, true)");
            Reject(dispatch, "CancelDataGridInlineEditWithoutCommit");
            Reject(dispatch, "CloseDataGridInlineEditorBeforeCellEditorForm");
        }

        [TestMethod]
        public void GDC06_ExplicitInlineAndTypedInputKeepSeparateAuthorizedRoutes()
        {
            var edit = Member(TableEdit, "private void EditCell");

            RequireInOrder(edit, "TryResolveDataGridCellEditTarget(", "IsTableDataColumnEditable(columnInfo)", "TryAuthorizeBrowserDataEdit()", "c1GridData.EditActive = true;", "if (!c1GridData.EditActive)", "_isInEditMode = true;");

            Reject(edit, "IsShortDirectEditDataType(");

            var before = BeforeEdit();

            RequireInOrder(before, @"e.KeyChar == '\0'", "TryResolveDataGridCellEditTarget(", "ShouldUseExternalCellDialog(", "TryAuthorizeBrowserDataEdit()", "_editingRowIndex = row;", "_editingColumnIndex = col;", "_isInEditMode = true;");

            Reject(before, "IsShortDirectEditDataType(");

            var lifecycle = Member(EditorLifecycle, "private void ApplyGridDataColumnEditPolicy");

            Require(lifecycle, "displayColumn.Locked = !isEditable;");

            var keypress = Member(EditorRegistry, "private void GridDataColumnEditor_KeyPress");

            Require(keypress, "definition.Validator.IsKeyPressAllowed(editor, e.KeyChar, definition.Metadata)");
        }

        [TestMethod]
        public void GDC07_LargeValueAliasesRemainOutsideOrdinaryInlineEditing()
        {
            var externalOnly = Member(Browser, "private bool ShouldUseExternalCellDialog");

            RequireInOrder(externalOnly, "case CategoryDataTypeKind.LargeBinary:", "case CategoryDataTypeKind.LargeText:", "return true;", "default:", "return false;");

            Reject(externalOnly, "IsShortDirectEditDataType(");

            var edit = Member(TableEdit, "private void EditCell");

            Require(edit, "GridColumnContentKind.Binary");
            Require(edit, "GridColumnContentKind.LargeText");

            RequireInOrder(edit, "if (isViewerOnlyColumn)", "CellViewer(c1GridData);", "else", "TryAuthorizeBrowserDataEdit()", "c1GridData.EditActive = true;");

            var canUpdate = Member(CellEdit, "private bool IsTableDataColumnEditable");

            RequireInOrder(canUpdate, "CategoryDataTypeKind.LargeText", "return false;", "return columnInfo.IsUpdateValueSupported;");

            Require(Dispatch(), "CheckEditCellWithEditForm(row, col);");
        }

        [TestMethod]
        public void GDC08_FilterBarAndNonDataHitTestsCannotStartCellEditing()
        {
            var before = BeforeEdit();

            //FilterBar remains a normal C1 editor, not a data-cell edit.
            RequireInOrder(before, "if (_isDataGridFilterBarEditing)", "_isInEditMode = false;", "tsData.Enabled = true;", "return;", @"e.KeyChar == '\0'");

            var mouse = DoubleClick();

            RequireInOrder(mouse, "e.Button != MouseButtons.Left", "RowContaining(e.Y)", "ColContaining(e.X)", "IsMouseOnDataGridFilterBar(row, col, e.Y)", "TryResolveDataGridCellEditTarget(", "BeginInvoke");

            Require(Target(), "IsVisibleDataGridDataRow(row)");
            Require(Member(Filter, "private bool IsVisibleDataGridDataRow"), "RowTypeEnum.DataRow");
        }

        [TestMethod]
        public void GDC09_DeferredDispatchRevalidatesExactBoundRowTableAndColumn()
        {
            var mouse = DoubleClick();

            RequireInOrder(mouse, "TryResolveDataGridCellEditTarget(", "BeginInvoke", "DispatchDataGridDoubleClick(");

            Require(mouse, "var expectedTable = _dtTableData;");
            Require(mouse, "DispatchDataGridDoubleClick(row, col, expectedTable, expectedRow, expectedColumnName);");

            var dispatch = Dispatch();

            RequireInOrder(dispatch, "tabSchemaBrowser.SelectedTab != tabData", "TryResolveDataGridCellEditTarget(", "ReferenceEquals(", "IsShortDirectEditDataType(columnInfo)");

            Require(dispatch, "c1GridData.Row != row");
            Require(dispatch, "c1GridData.Col != col");
            Require(dispatch, "ReferenceEquals(expectedTable, _dtTableData)");
            Require(dispatch, "ReferenceEquals(expectedRow, dataRow)");
            Require(dispatch, "string.Equals(expectedColumnName, columnName, StringComparison.Ordinal)");

            Reject(dispatch, "c1GridData.Row = row;");
            Reject(dispatch, "c1GridData.Col = col;");

            var target = Target();

            Require(target, "GetDataBoundItem(row) as DataRowView");
            Require(target, "ReferenceEquals(dataRow.Table, _dtTableData)");

            Reject(target, "GetDataRowFromGridDisplayRow(");
            Reject(target, "_dtTableData.Rows[");
        }

        [TestMethod]
        public void GDC10_DoubleClickNeverCancelsAnAlreadyActiveInlineEditor()
        {
            var dispatch = Dispatch();

            RequireInOrder(dispatch, "c1GridData.EditActive", "_isInEditMode", "return;", "IsShortDirectEditDataType(columnInfo)");

            Reject(dispatch, "CancelDataGridInlineEditWithoutCommit");
            Reject(dispatch, "CloseDataGridInlineEditorBeforeCellEditorForm");
            Reject(dispatch, "OpenCellEditorFormFromDataGrid(row, col, true)");
            Reject(dispatch, "SendKeys");

            var mouse = DoubleClick();

            RequireInOrder(mouse, "c1GridData.EditActive", "_isInEditMode", "return;", "BeginInvoke");

            Require(Member(Browser, "private void c1Grid_MouseDown"), "CommitDataGridInlineEditBeforeCellNavigation();");
            Require(Member(CellEdit, "private void CommitDataGridInlineEditBeforeCellNavigation"), "currencyManager.EndCurrentEdit();");
            Require(Member(TableEdit, "private void EditCellWithEditForm"), "OpenCellEditorFormFromDataGrid(row, col, true);");
        }

        [TestMethod]
        public void GDC11_OnlyUsableNonDeletedMetadataBackedDataCellsCanDispatch()
        {
            var target = Target();

            Require(target, "IsVisibleDataGridDataRow(row)");
            Require(target, "col >= c1GridData.Columns.Count");
            Require(target, "DataField");
            Require(target, "_columnInfoCollector.TryGet(");
            Require(target, "columnInfo.BaseDataType");
            Require(target, "IsUsableTableDataRow(dataRow)");
            Require(target, "DataRowState.Deleted");
            Require(target, "Columns.Contains(_identifyColumnName)");
            Require(target, "GetSafeString(_identifyColumnName)");
            Require(target, "\"DEL\"");

            Require(BeforeEdit(), "TryResolveDataGridCellEditTarget(");
            Require(Member(TableEdit, "private void EditCell"), "TryResolveDataGridCellEditTarget(");
            Require(Dispatch(), "TryResolveDataGridCellEditTarget(");
        }

        [TestMethod]
        public void GDC12_ExistingTransactionAndSqlServerWriteabilityGatesRemain()
        {
            var authorize = Member(TableQuery, "private bool TryAuthorizeBrowserDataEdit");

            RequireInOrder(authorize, "TransactionRecoveryState.Current.IsRequired", "return false;", "if (!IsSqlServer)", "return true;", "ClearBrowserWriteabilitySnapshot();", "reader.TryVerifyBrowserDatabaseWritable(connectionId, out errorMessage)", "ReferenceEquals(reader, MyGlobal.SqlServerReader)", "ReferenceEquals(selection, _currentSchemaBrowserSelection)", "_browserWriteabilitySnapshotWritable = true;");

            Require(authorize, "ApplyBrowserWriteCommandAvailability();");

            var edit = Member(TableEdit, "private void EditCell");

            RequireInOrder(edit, "TryAuthorizeBrowserDataEdit()", "c1GridData.EditActive = true;");

            var dialog = Member(TableEdit, "private bool CheckEditCellWithEditForm");

            RequireInOrder(dialog, "if (!TryAuthorizeBrowserDataEdit())", "return false;", "CellEditor(c1GridData);");

            Require(dialog, "HasBrowserWritableSnapshot()");
            Require(dialog, "CellViewer(c1GridData);");

            var buttons = Member(ButtonStatus, "private void ApplyBrowserWriteCommandAvailability");

            Require(buttons, "HasBrowserWritableSnapshot()");
            Require(buttons, "TransactionRecoveryState.Current.IsRequired");

            var before = BeforeEdit();

            RequireInOrder(before, "TryResolveDataGridCellEditTarget(", "TryAuthorizeBrowserDataEdit()", "_isInEditMode = true;");

            var dispatch = Dispatch();

            RequireInOrder(dispatch, "TryResolveDataGridCellEditTarget(", "EditCell();", "CheckEditCellWithEditForm(row, col);");

            Reject(dispatch, "TryVerifyBrowserDatabaseWritable(");
            Reject(dispatch, ".Commit(");
            Reject(dispatch, ".Rollback(");
        }

        [TestMethod]
        public void GDC13_NativeEditCompletionAndEscapeShareUiRecovery()
        {
            Require(Member(Browser, "private void InitializeBrowser"), "c1GridData.AfterColEdit += c1GridData_AfterColEdit;");

            var afterEdit = Member(Browser, "private void c1GridData_AfterColEdit");

            Require(afterEdit, "!_isInEditMode");
            Require(afterEdit, "!IsHandleCreated");
            Require(afterEdit, "BeginInvoke(new Action(CompleteDataGridColumnEditorExit));");

            var keyUp = Member(Browser, "private void c1GridData_KeyUp");

            RequireInOrder(keyUp, "if (e.KeyCode == Keys.Escape)", "CompleteDataGridColumnEditorExit();", "return;", "var row = c1GridData.Row;");

            Require(keyUp, "UpdateEditMode();");
            Require(Member(Browser, "private void c1GridData_AfterColUpdate"), "RefreshTableEditStatusAfterCellValueChanged();");
        }

        [TestMethod]
        public void GDC14_NativeExitOnlyRestoresOwnedUiWithoutWritingOrCancellingRows()
        {
            var restore = Member(Browser, "private void RestoreDataGridUiAfterNativeEditExit");

            RequireInOrder(restore, "!_isInEditMode", "c1GridData.EditActive", "_isDataGridFilterBarEditing",
                           "c1GridData.FocusedSplit?.FilterActive == true", "return;", "_isInEditMode = false;",
                           "tsData.Enabled = true;", "CheckButtonsStatus();", "c1GridData.Invalidate();");

            Require(restore, "IsDisposed || Disposing || c1GridData.IsDisposed");

            Reject(restore, "EditActive =");
            Reject(restore, "UpdateEditMode();");
            Reject(restore, "RefreshTableEditStatusAfterCellValueChanged");
            Reject(restore, "CancelDataGridInlineEditWithoutCommit");
            Reject(restore, "CancelCurrentEdit");
            Reject(restore, "EndCurrentEdit");
            Reject(restore, "RejectChanges");
            Reject(restore, "AcceptChanges");
            Reject(restore, "DataRow");
            Reject(restore, ".Commit(");
            Reject(restore, ".Rollback(");
        }

        [TestMethod]
        public void GDC15_MySqlEditorDispatchNormalizesMetadataAndRetainsTypedEditors()
        {
            var configure = Member(Forms + "SchemaBrowserForm.GridFormat.MySql.cs", "private void ConfigureMySqlGridDataEditors");

            RequireInOrder(configure, "TryGetGridDataColumnInfo(columnName, out var columnInfo)", "IsReadOnlyLargeTextColumn(columnInfo)", "dataType = (columnInfo.BaseDataType ?? string.Empty).Trim().ToUpperInvariant();", "switch (dataType)");
            RequireInOrder(configure, "case \"VARCHAR\":", "RegisterTextGridDataColumnEditor(", "case \"INT\":", "RegisterNumericGridDataColumnEditor(");

            RequireInOrder(configure, "case \"DATE\":", "case \"DATETIME\":", "var dateEditor = new C1DateEdit",
                           "RegisterDateTimeGridDataColumnEditor(", "case \"TIME\":", "GridDateTimeValueKind.MySqlTimeSpan",
                           "case \"TIMESTAMP\":", "var dateEditor = new C1DateEdit", "RegisterDateTimeGridDataColumnEditor(");

            Reject(configure, "columnInfo.BaseDataType =");
        }

        [TestMethod]
        public void GDC16_EscapeObservedBeforeNativeProcessingWithoutSwallowingKey()
        {
            var load = Member(Browser, "private void InitializeBrowser");
            var register = Member(EditorRegistry, "private void RegisterDataGridEscapeMessageFilter");
            var prefilter = Member(EditorRegistry, "public bool PreFilterMessage");
            var observe = Member(EditorRegistry, "private void ObserveDataGridEditorEscape");

            Require(load, "RegisterDataGridEscapeMessageFilter();");
            Require(register, "Application.AddMessageFilter(_dataGridEscapeMessageFilter);");
            Require(register, "Application.RemoveMessageFilter(_dataGridEscapeMessageFilter);");

            RequireInOrder(prefilter, "WM_KEYDOWN", "Keys.Escape", "_owner.ObserveDataGridEditorEscape(m.HWnd);", "return false;");
            RequireInOrder(observe, "c1GridData.EditActive", "FilterActive == true", "TextBoxBase editor", "GetGridEditorBoundRow()", "Control.FromChildHandle(hwnd)", "new GridEditorEscapeRequest(", "_gridEditorEscapeRequest = request;", "BeginInvoke");

            Require(observe, "ReferenceEquals(_gridEditorEscapeRequest, request)");
            Require(observe, "CompleteDataGridColumnEditorExit();");

            Reject(observe, "SendKeys");
        }

        [TestMethod]
        public void GDC17_CancelledLeaveDoesNotValidateOrPublishTextAndDialogApplyHasNoGlobalPayload()
        {
            var leave = Member(EditorRegistry, "private void GridDataColumnEditor_Leave");
            var apply = Member(Browser, "private void ApplyCellEditorValueToGrid");
            var open = Member(Browser, "private void CellEditor");

            RequireInOrder(leave, "ReferenceEquals(escape.Definition, definition)", "ReferenceEquals(escape.Row, editingRow)", "ClearGridEditorEditingState(definition);", "ApplyGridEditorDisplayText(editor, escape.OriginalDisplayText);", "return;", "var inputValue = editor.Text", "definition.Validator.Validate(", "editingRow[metadata.ColumnName] =");

            Reject(ReadSource(Browser), "_cellEditorResult");
            Reject(leave, "UseCellEditorResult");

            RequireInOrder(apply, "dataRow[columnName] = newValue;", "dataRow.EndEdit();", "RefreshTableEditStatusAfterCellValueChanged();");
            RequireInOrder(open, "CompleteDataGridColumnEditorExit();", "if (c1GridData.EditActive)", "return;", "form.ShowDialog();");
        }

        [TestMethod]
        public void GDC18_FilterBarHasNoPermanentRegisteredDataEditorAndBothDataEntriesAttachAfterAuthorization()
        {
            var register = Member(EditorRegistry, "private void RegisterGridDataColumnEditor");
            var prepare = Member(EditorRegistry, "private bool PrepareDataGridColumnEditorForEdit");
            var release = Member(EditorRegistry, "private void ReleaseDataGridColumnEditorAfterNativeExit");
            var complete = Member(EditorRegistry, "private void CompleteDataGridColumnEditorExit");
            var dispose = Member(EditorLifecycle, "private void DisposeGridDataColumnEditors");

            Reject(register, ".Editor = editor;");

            Require(register, "EnableDateTimeEditor = false;");

            RequireInOrder(prepare, "FilterActive == true", "CompleteGridEditorEscape();", "ReleaseDataGridColumnEditorAfterNativeExit();", "definition.EditingRow = dataRow;", "definition.OriginalDataValue = dataRow[columnName];", "column.Editor = definition.Editor;");
            RequireInOrder(BeforeEdit(), "TryAuthorizeBrowserDataEdit()", "PrepareDataGridColumnEditorForEdit(", "_isInEditMode = true;");
            RequireInOrder(Member(TableEdit, "private void EditCell"), "TryAuthorizeBrowserDataEdit()", "TryResolveDataGridCellEditTarget(row, col, out var currentRow", "PrepareDataGridColumnEditorForEdit(", "c1GridData.EditActive = true;");
            RequireInOrder(release, "_attachedDataGridColumn = null;", "column.Editor = null;", "ClearGridEditorEditingState(definition);");
            RequireInOrder(complete, "c1GridData.EditActive", "return;", "CompleteGridEditorEscape();", "ReleaseDataGridColumnEditorAfterNativeExit();", "RestoreDataGridUiAfterNativeEditExit();");

            Require(BeforeEdit(), "ReleaseDataGridColumnEditorAfterNativeExit();");
            Require(Member(Browser, "private void c1GridData_Filter"), "ReleaseDataGridColumnEditorAfterNativeExit();");

            RequireInOrder(dispose, "ClearGridDataColumnEditorSessions();", "_attachedDataGridColumn = null;", "column.Editor = null;");
        }

        [TestMethod]
        public void GDC19_EscapeSnapshotRestoresPriorPendingValueAndPreservesOtherStagedChanges()
        {
            var table = new DataTable();
            var name = table.Columns.Add("name", typeof(string));
            var note = table.Columns.Add("note", typeof(string));
            var row = table.Rows.Add("database-original", "old-note");
            var otherRow = table.Rows.Add("other-row", "old-other-note");

            table.AcceptChanges();

            row[name] = "already-staged";
            row[note] = "staged-note";

            otherRow[note] = "staged-other-note";

            var definition = new GridColumnEditorDefinition
            {
                OriginalDataValue = row[name],
                OriginalDisplayText = "already-staged"
            };

            var request = new GridEditorEscapeRequest(definition, row, name);

            row[name] = "incorrectly-written-by-editor";

            Assert.IsTrue(request.RestoreOriginalValue(table));

            Assert.AreEqual("already-staged", row[name]);
            Assert.AreEqual("staged-note", row[note]);
            Assert.AreEqual("staged-other-note", otherRow[note]);
            Assert.AreEqual(DataRowState.Modified, row.RowState);

            Assert.IsFalse(request.RestoreOriginalValue(table));
        }

        [TestMethod]
        public void GDC20_EscapeSnapshotRestoresDbNullAndDoesNotRejectNewRow()
        {
            var table = new DataTable();
            var value = table.Columns.Add("value", typeof(string));
            var note = table.Columns.Add("note", typeof(string));
            var row = table.Rows.Add(DBNull.Value, "new-pending-note");

            var definition = new GridColumnEditorDefinition
            {
                OriginalDataValue = row[value],
                OriginalDisplayText = "<NULL>"
            };

            var request = new GridEditorEscapeRequest(definition, row, value);

            row[value] = "unexpected";

            Assert.IsTrue(request.RestoreOriginalValue(table));

            Assert.AreEqual(DBNull.Value, row[value]);
            Assert.AreEqual("new-pending-note", row[note]);
            Assert.AreEqual(DataRowState.Added, row.RowState);
        }

        [TestMethod]
        public void GDC21_EscapeSnapshotDoesNotModifyReboundTableOrRemovedColumnOrDeletedRow()
        {
            var table = new DataTable();
            var value = table.Columns.Add("value", typeof(string));
            var row = table.Rows.Add("before");

            table.AcceptChanges();

            var definition = new GridColumnEditorDefinition
            {
                OriginalDataValue = row[value],
                OriginalDisplayText = "before"
            };

            var request = new GridEditorEscapeRequest(definition, row, value);

            row[value] = "new";

            Assert.IsFalse(request.RestoreOriginalValue(table.Clone()));
            Assert.AreEqual("new", row[value]);

            table.Columns.Remove(value);

            var replacement = table.Columns.Add("value", typeof(string));

            row[replacement] = "replacement";

            Assert.IsFalse(request.RestoreOriginalValue(table));
            Assert.AreEqual("replacement", row[replacement]);

            var deleteRequest = new GridEditorEscapeRequest(definition, row, replacement);

            row.Delete();

            Assert.IsFalse(deleteRequest.RestoreOriginalValue(table));
            Assert.AreEqual(DataRowState.Deleted, row.RowState);
        }
    }
}
