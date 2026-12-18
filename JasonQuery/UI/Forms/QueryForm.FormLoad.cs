using IconLibrary;
using JasonLibrary.Core;
using JasonLibrary.UI.Controls.Stylers;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Editor.FindAndReplace;
using JasonQuery.UI.Helpers;
using System.Drawing;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private void InitializeFormLoadBaseUi()
        {
            //20241101 預設不顯示左側「欄位訊息」
            splitContainer4.Panel1Collapsed = true;
            splitContainer4.SplitterWidth = 2;

            using (TraceLogger.Time("Load/Set Splitter"))
            {
                LoadSplitterData("LL/RR");
            }

            _backupFileName = AccessibleName;
            nudQueryTimeout.Value = DatabaseSqlExecutor.QueryTimeoutSeconds;
            lblIndentWord.Font = new Font("Microsoft JhengHei", 9F, FontStyle.Regular, GraphicsUnit.Point, 136);

            lblAverage.Visible = false;
            lblAverageValue.Visible = false;
            lblCount.Visible = false;
            lblCountValue.Visible = false;
            lblSummary.Visible = false;
            lblSummaryValue.Visible = false;
            lblSeparator1.Visible = false;
            lblSeparator2.Visible = false;
            lblSeparator3.Visible = false;

            btnHighlightAllGrid.Tag = "0";

            lblFindGrid.Tag = string.Empty;
            btnCancelQuery.Tag = string.Empty;
            btnNextPage.Tag = string.Empty;
            btnPaginationOff.Tag = string.Empty;
            btnPaginationOn.Tag = MyLibrary.GridRowsPerPage;

            ClearHighlightSelectionCopyState();

            lblInfo.Text = string.Empty;
            lblInfo.Tag = string.Empty;
            c1StatusBar1.Tag = string.Empty;

            lblInfoEditor.Text = string.Empty;
            lblInfoEditor.Tag = string.Empty;
            c1StatusBar2.Tag = string.Empty;

            tmrlblInfo.Enabled = true;
            tmrlblInfoEditor.Enabled = true;
        }

        private void InitializeFormLoadEditorAndIcons()
        {
            tabDataGrid.Image = IconManager.GetImage(MyGlobal.IconLibrary, "Data Grid 16x16.ico");

            //20250909 圖示的外觀品質會莫名變差，故此處重新載入
            btnSaveRed.Image = IconManager.GetImage(MyGlobal.IconLibrary, "Save 24x24 Red.ico");
            btnClearHighlightsGrid.Image = IconManager.GetImage(MyGlobal.IconLibrary, "ClearHighlight 24x24.ico");
            btnShowAllCharacters.Image = IconManager.GetImage(MyGlobal.IconLibrary, "Paragraph New 24x24.ico");
            btnNew.Image = IconManager.GetImage(MyGlobal.IconLibrary, "New File 24x24.ico");
            //btnShowColumns.Image = IconManager.GetImage(MyGlobal.IconLibrary, "Column 16x16.ico"); //20260620 添加此圖示

            if (MyLibrary.CommitRollbackIcon != 1)
            {
                btnCommit.Image = IconManager.GetImage(MyGlobal.IconLibrary, $"Commit {MyLibrary.CommitRollbackIcon} 24x24.ico");
                btnRollback.Image = IconManager.GetImage(MyGlobal.IconLibrary, $"Rollback {MyLibrary.CommitRollbackIcon} 24x24.ico");
            }

            _queryEditorFontSize = MyLibrary.QueryEditorFontSizeText;
            editor.MouseWheel += editor_MouseWheel;

            _findAndReplace = new FindAndReplace();
            _findAndReplace.Scintilla = editor;

            if (MyLibrary.IsDarkMode)
            {
                SqlStyler.ColorEditorBackground = MyLibrary.ColorEditorBackground;
                editor.CaretLineBackColor = ColorTranslator.FromHtml(MyLibrary.ColorEditorBackground);
                editor.Styler = new SqlStyler();

                editorMessage.CaretLineBackColor = ColorTranslator.FromHtml(MyLibrary.ColorEditorBackground);
                editorMessage.Styler = new SqlStyler();
            }

            c1GridAutoCompleteForPeriod.BackColor = ColorTranslator.FromHtml(MyLibrary.ColorEditorBackground);
            c1GridAutoCompleteForSpace.BackColor = ColorTranslator.FromHtml(MyLibrary.ColorEditorBackground);
            c1GridAutoCompleteForAll.BackColor = ColorTranslator.FromHtml(MyLibrary.ColorEditorBackground);
        }

        private void InitializeFormLoadToolbarAndOptions()
        {
            btnPaginationOn.Visible = MyLibrary.GridPagingQuery;
            btnPaginationOff.Visible = !MyLibrary.GridPagingQuery;
            btnAppendingQueriesOn.Visible = MyLibrary.GridAppendingQueries;
            btnAppendingQueriesOff.Visible = !MyLibrary.GridAppendingQueries;
            btnNextPage.Enabled = false;

            using (TraceLogger.Time("Apply Localization Setting"))
            {
                ApplyLocalizationSetting(true);
            }

            using (TraceLogger.Time("Set Grid Style for Auto Complete"))
            {
                GridHelper.SetGridVisualStyle(c1GridAutoCompleteForPeriod, 10);
                GridHelper.SetGridVisualStyle(c1GridAutoCompleteForSpace, 10);
                GridHelper.SetGridVisualStyle(c1GridAutoCompleteForAll, 10);
                SetGridToolStripBackColor(false);
            }

            switch (MyLibrary.GridQuotationMarks)
            {
                case "\"":
                    {
                        mnuResultCopyQuotingWithDoubleQuoting.Checked = true;
                        break;
                    }
                case "'":
                    {
                        mnuResultCopyQuotingWithSingleQuoting.Checked = true;
                        break;
                    }
                default:
                    {
                        mnuResultCopyQuotingWithNone.Checked = true;
                        break;
                    }
            }

            mnuResultCopyQuotingWith.Tag = MyLibrary.GridQuotationMarks;

            switch (MyLibrary.GridFieldSeparator)
            {
                case ";":
                    {
                        mnuResultCopyFieldSeparatorSemicolon.Checked = true;
                        break;
                    }
                case "|":
                    {
                        mnuResultCopyFieldSeparatorI.Checked = true;
                        break;
                    }
                default:
                    {
                        mnuResultCopyFieldSeparatorComma.Checked = true;
                        break;
                    }
            }

            mnuResultCopyFieldSeparator.Tag = MyLibrary.GridFieldSeparator;
        }

        private void InitializeFormLoadFindAutoReplaceAndGrid()
        {
            using (TraceLogger.Time("Initial DragDrop File"))
            {
                InitDragDropFile();
            }

            c1TrueDBGrid1.MouseWheel += c1TrueDBGrid1_MouseWheel;
            c1TrueDBGrid1.KeyDown += Detect_KeyDown;

            _rowHeight = c1TrueDBGrid1.RowHeight;
            _recSelWidth = c1TrueDBGrid1.RecordSelectorWidth;
            _fontSize = MyLibrary.GridFontSize;

            chkShowFilterRow.Checked = MyLibrary.GridShowFilterRow;
            chkShowColumnType.Checked = MyLibrary.GridShowColumnDataType;
            chkShowColumnComments.Checked = MyLibrary.GridShowColumnComment;
            chkRawDataMode.Checked = MyLibrary.GridRawDataMode;
            chkShowGroupingRow.Checked = MyLibrary.GridShowGroupingRow;
            c1TrueDBGrid1.FilterBar = chkShowFilterRow.Checked;
            chkSize.Checked = MyLibrary.GridResize;

            c1DockingTab1.Focus();
            editor.Focus();

            txtIndentWord.ContextMenuStrip = new ContextMenuStrip();

            using (TraceLogger.Time("Load Find List / Replace List"))
            {
                LoadFindList("Grid", cboFindGrid);
                LoadReplaceList();
            }

            if (MyLibrary.EnableAutoReplace)
            {
                splitContainer3.SplitterWidth = 2;
            }

            c1TrueDBGrid1.AllowFilter = false;
            c1TrueDBGrid1.FilterChange += C1TrueDBGrid_FilterChange;

            using (TraceLogger.Time("Set Grid Style for Query Grid"))
            {
                ApplyQueryResultGridVisualStyle(c1TrueDBGrid1);
                GridHelper.SetGridVisualStyle(c1TrueDBGrid1, MyLibrary.GridFontSize);
            }

            CreateNullTable();
            c1TrueDBGrid1.DataSource = _dtNullTable;

            using (TraceLogger.Time("Set Grid Style for Columns"))
            {
                GridHelper.SetGridVisualStyle(c1GridColumns);
                GridHelper.SetGridVisualStyle(c1GridColumns, 10);
                c1GridColumns.DataSource = _dtNullTable;
            }

            using (TraceLogger.Time("Set Docking TabControl"))
            {
                SetDockingTabControl();
            }

            txtIndentWord.Text = MyGlobal.TabWidth.ToString();

            editorMessage.TabWidth = MyGlobal.TabWidth;
            editor.TabWidth = MyGlobal.TabWidth;
            editor.IndentationGuides = MyLibrary.ShowIndentGuide ? ScintillaNET.IndentView.LookBoth : ScintillaNET.IndentView.None;
            editor.Enabled = false;
        }

        private void InitializeFormLoadSchemaAndConnectionState()
        {
            if (MyLibrary.EnableAutoComplete)
            {
                using (TraceLogger.Time("Get/Set Auto Complete Menu"))
                {
                    BuildAutoCompleteMenu();
                }
            }

            if ((_currentSourceType == DataSourceType.SqlServer || _currentSourceType == DataSourceType.MySql)
                && string.IsNullOrEmpty(DatabaseSqlExecutor.DatabaseName))
            {
                _languageText = LocalizationHelper.GetLanguageString("Please use the USE statement to select a particular database first.", "form", GetType().Name, "msg", "SelectDatabaseFirst", "Text");
                SetEditorStatusBarInfo(_languageText, Color.DarkRed);
            }

            //Creating an editor only reflects the transaction state; it never closes the shared session.
            ApplyCommitRollbackButtonState(AppConfigHelper.IsNotCommitYet);
        }

        private void FinalizeFormLoadLayoutAndEditorSettings()
        {
            using (TraceLogger.Time("ReloadQueryEditorSetting - Apply Ediotr Setting"))
            {
                ReloadQueryEditorSetting();
            }
        }
    }
}
