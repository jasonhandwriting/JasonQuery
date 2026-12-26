using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Source contracts for the synchronous host-owned opening cursor.
    //Actual cursor visibility and paint timing must be verified in the Windows UI.
    [TestClass]
    [TestCategory("OPTIONSOPEN")]
    public sealed class OptionsFormOpeningGoldenTests
    {
        private const string Menu = "private void mnuOptions_Click(";
        private const string NewOnly = "if (!TrySelectSpecialTab<OptionsForm>())";
        private const string Create = "CreateNewTab(MyGlobal.OptionsTabName, MyGlobal.OptionsTabName);";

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

        [TestMethod]
        public void OPTIONSOPEN01_RestartGuardAndExistingTabReuseRemainBeforeCreation()
        {
            var main = Form("MainForm.cs");
            var menu = Body(main, Menu);
            var restart = Body(menu, "if (!string.IsNullOrEmpty(MyGlobal.RequireToRestart))");

            Has(restart, "MessageBox.Show(MyGlobal.RequireToRestart,");
            Has(restart, "return;");

            Before(menu, "if (!string.IsNullOrEmpty(MyGlobal.RequireToRestart))", NewOnly);
            Before(menu, "MyGlobal.GlobalTemp = title;", NewOnly);

            Has(Body(menu, NewOnly), Create);

            Before(menu, NewOnly, "mnuOptions.Checked = true;");

            Assert.AreEqual(1, Regex.Matches(menu, Regex.Escape(Compact(Create))).Count);

            var reuse = Body(main, "private bool TrySelectSpecialTab<TForm>()");

            Has(reuse, "form.IsDisposed || form.Disposing");

            Before(reuse, "tabPage.Selected = true;", "return true;");

            Lacks(reuse, "Application.UseWaitCursor");
            Lacks(reuse, "Cursor.Current");
        }

        [TestMethod]
        public void OPTIONSOPEN02_OnlyNewOptionsTabCapturesAndSetsBusyBeforeCreation()
        {
            var menu = Body(Form("MainForm.cs"), Menu);
            var opening = Body(menu, NewOnly);

            Before(opening, "var previousUseWaitCursor = Application.UseWaitCursor;", "Application.UseWaitCursor = true;");
            Before(opening, "var previousCursor = Cursor.Current;", "Cursor.Current = Cursors.WaitCursor;");
            Before(opening, "Application.UseWaitCursor = true;", "Cursor.Current = Cursors.WaitCursor;");
            Before(opening, "Cursor.Current = Cursors.WaitCursor;", Create);

            //No Busy assignment outside the new-tab branch, including a reuse or restart rejection.
            var outside = menu.Replace(opening, string.Empty);

            Lacks(outside, "Application.UseWaitCursor");
            Lacks(outside, "Cursor.Current");
        }

        [TestMethod]
        public void OPTIONSOPEN03_CreationAndBothCursorRestorationsAreExceptionSafe()
        {
            var opening = Body(Body(Form("MainForm.cs"), Menu), NewOnly);
            var active = Body(opening, "try");

            Has(active, "Application.UseWaitCursor = true;");
            Has(active, "Cursor.Current = Cursors.WaitCursor;");
            Has(active, Create);

            var cleanup = Body(opening, "finally");

            Has(cleanup, "try { Application.UseWaitCursor = previousUseWaitCursor; }");
            Has(cleanup, "finally { Cursor.Current = previousCursor; }");

            Before(opening, Create, "finally");

            Lacks(opening, "Application.UseWaitCursor = false;");
            Lacks(opening, "Cursor.Current = Cursors.Default;");
        }

        [TestMethod]
        public void OPTIONSOPEN04_LoadDoesNotOverrideHostCursorAndKeepsExistingVisualAndErrorCleanup()
        {
            var options = Form("OptionsForm.cs");
            var ctor = Body(options, "public OptionsForm()");
            var load = Body(options, "private void Form_Load(");

            Before(ctor, "InitializeComponent();", "HideMainOptionTabsDuringLoading();");

            Has(load, "SuspendLayout();");
            Has(load, "catch (Exception ex)");
            Has(load, "MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);");

            var cleanup = Body(load, "finally");

            Has(cleanup, "ResumeLayout(true);");
            Has(cleanup, "if (!c1DockingTab.Visible) { ShowMainOptionTabsAfterLoading(); }");

            Lacks(load, "Cursor = Cursors.WaitCursor;");
            Lacks(load, "Cursor = Cursors.Default;");
            Lacks(load, "Application.UseWaitCursor");
            Lacks(load, "Cursor.Current");
        }

        [TestMethod]
        public void OPTIONSOPEN05_SynchronousTabCreationAndIndependentApplyRouteRemain()
        {
            var main = Form("MainForm.cs");
            var menu = Body(main, Menu);
            var create = Body(main, "private void CreateNewTab(");
            var core = Body(main, "private TabPage CreateNewTabCore(");
            var apply = Body(Form("OptionsForm.cs"), "private void btnApply_Click(");

            Has(create, "CreateNewTabCore(functionName, tabTitle,");

            Before(core, "new OptionsForm", "tabControl1.TabPages.Add(tabPage);");
            Before(core, "tabControl1.TabPages.Add(tabPage);", "UpdateTabList();");

            Has(core, "_optionsForm.ValueUpdated += ValueUpdated;");

            Before(apply, "Cursor = Cursors.WaitCursor;", "settingBatch.Commit()");

            Has(apply, "Cursor = Cursors.Default;");
            Has(apply, "TransferValueToMainForm(\"CloseOptionsTab`\");");

            Lacks(menu, "Application.DoEvents(");
            Lacks(menu, "BeginInvoke(");
            Lacks(menu, "Task.Run(");
            Lacks(menu, "Thread.Sleep(");
            Lacks(menu, "new Timer");
        }
    }
}
