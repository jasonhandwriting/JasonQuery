using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Source contracts for SQL History opening and query rendering.
    //Actual cursor visibility and paint timing must be verified in the Windows UI.
    [TestClass]
    [TestCategory("SQLHISTORY")]
    public sealed class SqlHistoryVisualGoldenTests
    {
        private const string Menu = "private void mnuSqlHistory_Click(";
        private const string NewOnly = "if (!TrySelectSpecialTab<SqlHistoryForm>())";
        private const string Create = "CreateNewTab(MyGlobal.SqlHistoryTabName, MyGlobal.SqlHistoryTabName);";

        private static string Form(string fileName)
        {
            var relative = Path.Combine("JasonQuery", "UI", "Forms", fileName);

            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                for (var directory = new DirectoryInfo(origin); directory != null; directory = directory.Parent)
                {
                    var path = Path.Combine(directory.FullName, relative);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }
                }
            }

            Assert.Fail("Source file not found: " + relative);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty).Replace("this.", string.Empty);
        }

        private static string Body(string source, string anchor)
        {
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

        private static void Has(string source, string expected)
        {
            Assert.IsTrue(source.Contains(Compact(expected)), "Missing contract: " + expected);
        }

        private static void Lacks(string source, string unwanted)
        {
            Assert.IsFalse(source.Contains(Compact(unwanted)), "Unexpected route: " + unwanted);
        }

        private static void Before(string source, string first, string second)
        {
            var a = source.IndexOf(Compact(first), StringComparison.Ordinal);
            var b = source.IndexOf(Compact(second), StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, first + " must precede " + second);
        }

        private static string HistoryCore()
        {
            var history = Form("SqlHistoryForm.cs");

            const string core = "private void LoadAndBindSqlHistoryInfoTable()";

            return Body(history, Compact(history).Contains(Compact(core)) ? core : "private void CreateAndGetSqlHistoryInfoTable()");
        }

        private static void CursorScope(string body, string work)
        {
            Before(body, "var previousUseWaitCursor = Application.UseWaitCursor;", "Application.UseWaitCursor = true;");
            Before(body, "var previousCursor = Cursor.Current;", "Cursor.Current = Cursors.WaitCursor;");
            Before(body, "Application.UseWaitCursor = true;", "Cursor.Current = Cursors.WaitCursor;");
            Before(body, "Cursor.Current = Cursors.WaitCursor;", work);

            var action = Body(body, "try");

            Has(action, work);

            var restore = Body(body, "finally");

            Has(Body(restore, "try"), "Application.UseWaitCursor = previousUseWaitCursor;");
            Has(Body(restore, "finally"), "Cursor.Current = previousCursor;");
        }

        [TestMethod]
        public void SQLHISTORY01_ExistingTabReuseAndSingleCreateRouteRemain()
        {
            var menu = Body(Form("MainForm.cs"), Menu);

            Has(Body(menu, NewOnly), Create);
            Before(menu, NewOnly, "mnuSqlHistory.Checked =");

            Assert.AreEqual(1, Regex.Matches(menu, Regex.Escape(Compact(Create))).Count);
        }

        [TestMethod]
        public void SQLHISTORY02_NewTabOwnsExceptionSafeOpeningBusyCursor()
        {
            var menu = Body(Form("MainForm.cs"), Menu);
            var opening = Body(menu, NewOnly);

            CursorScope(opening, Create);

            var outside = menu.Replace(opening, string.Empty);

            Lacks(outside, "Application.UseWaitCursor");
            Lacks(outside, "Cursor.Current");
        }

        [TestMethod]
        public void SQLHISTORY03_InitialLoadQueriesOnceBeforeEnablingSelectionEvents()
        {
            var history = Form("SqlHistoryForm.cs");

            const string initializer = "private void InitializeHistory()";

            var load = Body(history, Compact(history).Contains(Compact(initializer)) ? initializer : "private void Form_Load(");

            Before(load, "ApplyLocalizationSetting();", "CreateAndGetSqlHistoryInfoTable();");
            Before(load, "CreateAndGetSqlHistoryInfoTable();", "_isFormLoadFinished = true;");

            Assert.AreEqual(1, Regex.Matches(load, Regex.Escape(Compact("CreateAndGetSqlHistoryInfoTable();"))).Count);

            Lacks(load, "btnSearch.PerformClick();");

            Has(load, "c1GridSqlHistory.MouseWheel += c1GridSqlHistory_MouseWheel;");
        }

        [TestMethod]
        public void SQLHISTORY04_SearchAndAllThreeSelectorChangesShareQueryRoute()
        {
            var form = Form("SqlHistoryForm.cs");
            var change = Body(form, "private void Query_SelectedIndexChanged(");

            Has(Body(change, "if (!_isFormLoadFinished)"), "return;");

            Before(change, "chkShowFilterRow.Focus();", "CreateAndGetSqlHistoryInfoTable();");
            Before(change, "CreateAndGetSqlHistoryInfoTable();", "c1GridSqlHistory.Focus();");

            Has(Body(form, "private void btnSearch_Click("), "CreateAndGetSqlHistoryInfoTable();");

            var designer = Compact(Form("SqlHistoryForm.designer.cs"));

            foreach (var control in new[] { "cboHistoryPeriod", "cboConnectionName", "cboDataSource" })
            {
                Has(designer, control + ".SelectedIndexChanged += new System.EventHandler(Query_SelectedIndexChanged);");
            }

            Has(designer, "btnSearch.Click += new System.EventHandler(btnSearch_Click);");
        }

        [TestMethod]
        public void SQLHISTORY05_QueryOwnsExceptionSafeBusyCursorWithoutOverridingHost()
        {
            var history = Form("SqlHistoryForm.cs");
            var wrapper = Body(history, "private void CreateAndGetSqlHistoryInfoTable()");

            CursorScope(wrapper, "LoadAndBindSqlHistoryInfoTable();");

            var core = Body(history, "private void LoadAndBindSqlHistoryInfoTable()");

            Lacks(core, "Cursor = Cursors.WaitCursor;");
            Lacks(core, "Cursor = Cursors.Default;");
            Lacks(core, "Application.UseWaitCursor");
            Lacks(core, "Cursor.Current");
        }

        [TestMethod]
        public void SQLHISTORY06_FixedWidthLongTextColumnsBypassAutoSize()
        {
            var core = HistoryCore();
            var columns = Body(core, "foreach (C1DisplayColumn col in c1GridSqlHistory.Splits[0].DisplayColumns)");

            const string message = "else if (name == _lstGridHeader[MapColumn.Message])";
            const string sql = "else if (name == _lstGridHeader[MapColumn.SqlStatement])";

            Before(columns, message, "col.AutoSize();");
            Before(columns, sql, "col.AutoSize();");

            Has(Body(columns, message), "col.Width = 200;");
            Has(Body(columns, sql), "col.Width = 600;");

            Assert.AreEqual(1, Regex.Matches(columns, Regex.Escape(Compact("col.AutoSize();"))).Count);

            Has(columns, "col.Width = 2000;");
        }

        [TestMethod]
        public void SQLHISTORY07_QueryScopeAndGridPublicationRemain()
        {
            var core = HistoryCore();

            Has(core, "oo.DomainUser = '{MyGlobal.DomainUser}'");
            Has(core, "ORDER BY yy.ExecutionDate DESC");
            Has(core, "dbTypeCondition");
            Has(core, "connectionNameCondition");
            Has(core, "dateCondition");

            Assert.AreEqual(1, Regex.Matches(core, Regex.Escape(Compact("JasonQueryRepository.ExecQuery(sql)"))).Count);

            Before(core, "_dtSqlHistoryInfo.Rows.Add(_rowDbInfo);", "c1GridSqlHistory.DataSource = _dtSqlHistoryInfo;");

            Has(core, "new HashSet<string> { \"PID\", \"MPID\" }.Contains(name)");
            Has(core, "col.Visible = false;");
            Has(core, "col.Frozen = true;");

            Before(core, "c1GridSqlHistory.DataSource = _dtSqlHistoryInfo;", "SetCheckBox(\" \");");

            Has(core, "btnDelete.Enabled = false;");

            Lacks(core, "Application.DoEvents(");
        }

        [TestMethod]
        public void SQLHISTORY08_DeleteAndLocalizationKeepExistingRefreshRoutes()
        {
            var history = Form("SqlHistoryForm.cs");
            var delete = Body(history, "private void btnDelete_Click(");

            Before(delete, "JasonQueryRepository.BatchDeleteRecord(sql);", "btnSearch.PerformClick();");

            Has(delete, "DialogResult.OK");
            Has(delete, "JasonQueryRepository.ExecNonQuery(\"VACUUM\");");

            var reload = Body(history, "private void tmrMother2Child_Tick(");

            Before(reload, "ApplyLocalizationSetting();", "CreateAndGetSqlHistoryInfoTable();");
            Before(reload, "CreateAndGetSqlHistoryInfoTable();", "_isFormLoadFinished = true;");
        }

        [TestMethod]
        public void SQLHISTORY09_HostPreparesHiddenHistoryBeforeTabPublication()
        {
            var core = Body(Form("MainForm.cs"), "private TabPage CreateNewTabCore(");
            var history = Body(core, "else if (functionName == MyGlobal.SqlHistoryTabName)");

            Before(history, "history.Parent = tabControl1;", "history.PrepareForHostOpening();");
            Before(history, "history.FormBorderStyle = FormBorderStyle.None;", "history.PrepareForHostOpening();");
            Before(history, "history.PrepareForHostOpening();", "MyGlobal.FormSqlHistoryKey = accessibleDescription;");
            Before(core, "history.PrepareForHostOpening();", "tabControl1.TabPages.Add(tabPage);");

            Has(Body(history, "catch"), "history.Dispose();");
            Has(Body(history, "catch"), "throw;");

            Lacks(history, "history.Show(");
        }

        [TestMethod]
        public void SQLHISTORY10_InitialPreparationIsIdempotentAndHiddenSafe()
        {
            var history = Form("SqlHistoryForm.cs");
            var prepare = Body(history, "internal void PrepareForHostOpening()");
            var load = Body(history, "private void Form_Load(");
            var initialize = Body(history, "private void InitializeHistory()");

            Has(Body(prepare, "if (Visible)"), "throw new InvalidOperationException(");

            Before(prepare, "_ = c1GridSqlHistory.Handle;", "InitializeHistory();");

            Has(prepare, "BindingContext = new BindingContext();");
            Has(load, "InitializeHistory();");
            Has(Body(initialize, "if (_initialHistoryPrepared)"), "return;");

            Before(initialize, "CreateAndGetSqlHistoryInfoTable();", "_initialHistoryPrepared = true;");

            Has(initialize, "btnWordWrap2.Visible = MyLibrary.WordWrap;");

            Lacks(load, "CreateAndGetSqlHistoryInfoTable();");
        }

        [TestMethod]
        public void SQLHISTORY11_GridPublicationOwnsOnlyLocalExceptionSafeRedraw()
        {
            var history = Form("SqlHistoryForm.cs");
            var core = HistoryCore();

            const string scope = "using var publicationRedraw = new GridPublicationRedrawScope(c1GridSqlHistory);";

            Before(core, "_dtSqlHistoryInfo.Rows.Add(_rowDbInfo);", scope);
            Before(core, "JasonQueryRepository.ExecQuery(sql)", scope);
            Before(core, scope, "c1GridSqlHistory.DataSource = _dtSqlHistoryInfo;");
            Before(core, scope, "SetCheckBox(\" \");");

            var type = Body(history, "private sealed class GridPublicationRedrawScope");
            var enter = Body(type, "internal GridPublicationRedrawScope(");
            var exit = Body(type, "public void Dispose()");

            Has(enter, "!grid.IsHandleCreated || !grid.Visible");
            Has(enter, "SendRedrawMessage(_handle, SetRedrawMessage, IntPtr.Zero, IntPtr.Zero);");
            Has(exit, "_grid.Handle != handle");

            Lacks(exit, "_grid.Visible");

            Before(exit, "SendRedrawMessage(handle, SetRedrawMessage, new IntPtr(1), IntPtr.Zero);", "RedrawWindow(handle,");

            Has(exit, "RedrawInvalidate | RedrawErase | RedrawAllChildren | RedrawFrame");

            Lacks(type, "Application.DoEvents(");
        }
    }
}
