using JasonLibrary.UI.Controls;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using ScintillaNET;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace JasonQuery.Tests.UI.Forms
{
    //Highlight Selection is a visual outline, not additional edit selections.
    //The native editor tests do not access the Windows clipboard or a database.
    [TestClass]
    [TestCategory("HSC")]
    [DoNotParallelize]
    public sealed class HighlightSelectionCopyGoldenTests
    {
        private const string Forms = "JasonQuery/UI/Forms/";
        private const string SharedEditor = "JasonLibrary/UI/Controls/ScintillaEditor.cs";
        private const string QueryHighlight = Forms + "QueryForm.QueryEditorHighlightSelection.cs";
        private const string BrowserHighlight = Forms + "SchemaBrowserForm.SqlEditorHighlightSelection.cs";
        private const int OccurrenceIndicator = 17;
        private const uint OccurrenceMask = 1u << OccurrenceIndicator;
        private const string HighlightColor = "#ADD8E6";
        private const string First = "SELECT * FROM Sakila.actor;";
        private const string Second = "SELECT * FROM sakila.film;";
        private const string Third = "SELECT * FROM SAKILA.customer;";
        private const string Document = First + "\r\n" + Second + "\r\n" + Third;
        private const string WithoutTarget = First + "\r\n" + Second + "\r\nSELECT * FROM .customer;";
        private const string ReplacedTarget = First + "\r\n" + Second + "\r\nSELECT * FROM inventory.customer;";

        private static string ReadSource(string path, bool required = true)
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

            if (required)
            {
                Assert.Fail("Cannot locate repository source: " + path);
            }

            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty);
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

        //Golden-first: the public/shared HSC-B2 entry does not yet exist.
        //Using reflection here intentionally keeps the original project buildable.
        private static MethodInfo RequiredMethod(string name, params Type[] parameters)
        {
            var method = typeof(ScintillaEditor).GetMethod
            (
                name,
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                parameters,
                null
            );

            Assert.IsNotNull(method, "HSC-B2 shared ScintillaEditor method is not implemented: " + name);

            return method;
        }

        private static void Highlight(ScintillaEditor editor, int clickPosition)
        {
            RequiredMethod("HighlightWordOccurrences", typeof(int), typeof(string)).Invoke(editor, new object[] { clickPosition, HighlightColor });
        }

        private static void ClearHighlights(ScintillaEditor editor)
        {
            RequiredMethod("ClearWordOccurrenceHighlights").Invoke(editor, null);
        }

        private static void ValidateHighlights(ScintillaEditor editor)
        {
            //Exercise the same selection-validation method used by the native UpdateUI event; the hidden test window does not depend on a WM_PAINT/UpdateUI timing assumption.
            RequiredMethod("ValidateWordOccurrenceHighlights").Invoke(editor, null);
        }

        private static void RunSta(Action action)
        {
            Exception failure = null;

            var worker = new Thread(() =>
            {
                try
                {
                    action();
                }
                catch (TargetInvocationException ex)
                {
                    failure = ex.InnerException ?? ex;
                }
                catch (Exception ex)
                {
                    failure = ex;
                }
            });

            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Start();

            Assert.IsTrue(worker.Join(TimeSpan.FromSeconds(30)), "HSC: native STA editor test did not complete.");

            if (failure != null)
            {
                ExceptionDispatchInfo.Capture(failure).Throw();
            }
        }

        private static void WithEditor(Action<ScintillaEditor> action)
        {
            RunSta(() =>
            {
                using (var host = new Form())
                using (var editor = new ScintillaEditor())
                {
                    host.Controls.Add(editor);

                    //Give the native control a parent HWND for synchronous notifications.
                    //The Form is never displayed and neither focus nor clipboard is required.
                    Assert.AreNotEqual(IntPtr.Zero, host.Handle);
                    Assert.AreNotEqual(IntPtr.Zero, editor.Handle);

                    editor.Text = Document;
                    editor.EmptyUndoBuffer();

                    action(editor);
                }
            });
        }

        private static int Position(string source, string word)
        {
            var position = source.IndexOf(word, StringComparison.Ordinal);

            Assert.IsTrue(position >= 0, "Invalid fixture: " + word);

            return position;
        }

        private static void AssertSingleSelection(ScintillaEditor editor, int start, string word)
        {
            Assert.AreEqual(1, editor.Selections.Count, "Exactly one real/editable selection is required.");
            Assert.AreEqual(start, editor.SelectionStart);
            Assert.AreEqual(start + word.Length, editor.SelectionEnd);
            Assert.AreEqual(start + word.Length, editor.CurrentPosition, "Caret remains at the end of the clicked word.");
            Assert.AreEqual(word, editor.SelectedText);
        }

        private static void AssertMarked(ScintillaEditor editor, int start, int length)
        {
            for (var offset = 0; offset < length; offset++)
            {
                Assert.AreNotEqual(0u, editor.IndicatorAllOnFor(start + offset) & OccurrenceMask, "Missing occurrence mark at character " + (start + offset));
            }
        }

        private static void AssertUnmarked(ScintillaEditor editor, int start, int length)
        {
            for (var offset = 0; offset < length; offset++)
            {
                Assert.AreEqual(0u, editor.IndicatorAllOnFor(start + offset) & OccurrenceMask, "Unexpected occurrence mark at character " + (start + offset));
            }
        }

        private static void AssertNoOccurrenceMarks(ScintillaEditor editor)
        {
            AssertUnmarked(editor, 0, editor.TextLength);
        }

        private static void AssertDesigner(string path, string editor, string handler)
        {
            var designer = ReadSource(path);

            Require(designer, "this." + editor + " = new JasonLibrary.UI.Controls.ScintillaEditor();");
            Require(designer, "this." + editor + ".DoubleClick +=");
            Require(designer, "(this." + handler + ");");
        }

        [TestMethod]
        public void HSC01_ExistingFiveEditorsUseSharedControlAndDoubleClickEvents()
        {
            AssertDesigner(Forms + "QueryForm.Designer.cs", "editor", "editor_DoubleClick");
            AssertDesigner(Forms + "SchemaBrowserForm.Designer.cs", "editorSqlPane", "editorSqlPane_DoubleClick");
            AssertDesigner(Forms + "SchemaBrowserForm.Designer.cs", "editorSqlPreview", "editorSqlPreview_DoubleClick");
            AssertDesigner(Forms + "CellViewerForm.designer.cs", "editor", "editor_DoubleClick");
            AssertDesigner(Forms + "OptionsForm.Designer.cs", "editor", "editor_DoubleClick");
        }

        [TestMethod]
        public void HSC02_ExistingNativeSingleSelectionDeleteReplaceUndoRemainAvailable()
        {
            WithEditor(editor =>
            {
                var start = Position(Document, "SAKILA");

                editor.SetSelection(start + 6, start);

                AssertSingleSelection(editor, start, "SAKILA");

                editor.Clear();

                Assert.AreEqual(WithoutTarget, editor.Text);
                Assert.IsTrue(editor.CanUndo);

                editor.Undo();

                Assert.AreEqual(Document, editor.Text);

                editor.SetSelection(start + 6, start);
                editor.ReplaceSelection("inventory");

                Assert.AreEqual(ReplacedTarget, editor.Text);

                editor.Undo();

                Assert.AreEqual(Document, editor.Text);
            });
        }

        [TestMethod]
        public void HSC03_MixedCaseOccurrencesAreVisualMarksOnly()
        {
            WithEditor(editor =>
            {
                var start = Position(Document, "SAKILA");

                Highlight(editor, start + 2);

                AssertSingleSelection(editor, start, "SAKILA");

                AssertMarked(editor, Position(Document, "Sakila"), 6);
                AssertMarked(editor, Position(Document, "sakila"), 6);
                AssertMarked(editor, start, 6);

                AssertUnmarked(editor, start + 6, 1);

                Assert.AreNotEqual(IndicatorStyle.Hidden, editor.Indicators[OccurrenceIndicator].Style);
                Assert.AreEqual(Document, editor.Text);
                Assert.IsFalse(editor.CanUndo, "Visual marking must not create an undo entry.");
            });
        }

        [TestMethod]
        public void HSC04_WholeWordsOnlyAndExactPositionsAfterUnicodeAndCrLf()
        {
            WithEditor(editor =>
            {
                const string input = "-- 中文 😀\r\nSakila sakila SAKILA\r\nSakila2 _sakila sakila_suffix preSAKILA";

                editor.Text = input;

                var target = Position(input, "SAKILA");

                Highlight(editor, target + 1);

                AssertSingleSelection(editor, target, "SAKILA");

                AssertMarked(editor, Position(input, "Sakila "), 6);
                AssertMarked(editor, Position(input, "sakila "), 6);
                AssertMarked(editor, target, 6);

                AssertUnmarked(editor, Position(input, "Sakila2"), "Sakila2".Length);
                AssertUnmarked(editor, Position(input, "_sakila"), "_sakila".Length);
                AssertUnmarked(editor, Position(input, "sakila_suffix"), "sakila_suffix".Length);
                AssertUnmarked(editor, Position(input, "preSAKILA"), "preSAKILA".Length);
            });
        }

        [TestMethod]
        public void HSC05_ClickedWordPreservesCaseAndStableSelectionForRepeatedCopies()
        {
            WithEditor(editor =>
            {
                foreach (var word in new[] { "Sakila", "sakila", "SAKILA" })
                {
                    var start = Position(Document, word);

                    Highlight(editor, start + 1);

                    for (var repeat = 0; repeat < 3; repeat++)
                    {
                        //Copy uses this actual selected text/range; no global clipboard in Tests.
                        ValidateHighlights(editor);
                        AssertSingleSelection(editor, start, word);
                        AssertMarked(editor, Position(Document, "Sakila"), 6);
                        AssertMarked(editor, Position(Document, "sakila"), 6);
                        AssertMarked(editor, Position(Document, "SAKILA"), 6);
                    }
                }
            });
        }

        [TestMethod]
        public void HSC06_DeleteAndCutDeletionTargetOnlyClickedWordAndUndoRestores()
        {
            WithEditor(editor =>
            {
                var start = Position(Document, "SAKILA");

                Highlight(editor, start + 2);
                AssertSingleSelection(editor, start, "SAKILA");

                //The QueryForm Cut routes copy this actual selected range and then call Clear.
                //No clipboard is read/written here: the real Ctrl+X/Copy is a VM GUI gate.
                editor.Clear();

                Assert.AreEqual(WithoutTarget, editor.Text);
                AssertNoOccurrenceMarks(editor);
                Assert.IsTrue(editor.CanUndo);
                editor.Undo();
                Assert.AreEqual(Document, editor.Text);
                AssertNoOccurrenceMarks(editor);
            });
        }

        [TestMethod]
        public void HSC07_PasteReplacementTargetOnlyClickedWordAndUndoRestores()
        {
            WithEditor(editor =>
            {
                var start = Position(Document, "SAKILA");

                Highlight(editor, start + 2);
                AssertSingleSelection(editor, start, "SAKILA");

                //ReplaceSelection exercises the native replacement target without setting the clipboard.
                editor.ReplaceSelection("inventory");

                Assert.AreEqual(ReplacedTarget, editor.Text);
                AssertNoOccurrenceMarks(editor);
                Assert.IsTrue(editor.CanUndo);
                editor.Undo();
                Assert.AreEqual(Document, editor.Text);
                AssertNoOccurrenceMarks(editor);
            });
        }

        [TestMethod]
        public void HSC08_ReadOnlyEditorCanHighlightAndSelectButCannotMutate()
        {
            WithEditor(editor =>
            {
                editor.ReadOnly = true;
                var start = Position(Document, "SAKILA");

                Highlight(editor, start + 1);

                AssertSingleSelection(editor, start, "SAKILA");
                AssertMarked(editor, Position(Document, "sakila"), 6);

                editor.Clear();
                editor.ReplaceSelection("inventory");

                Assert.AreEqual(Document, editor.Text);
                Assert.IsTrue(editor.ReadOnly);
                Assert.IsFalse(editor.CanUndo);
            });
        }

        [TestMethod]
        public void HSC09_ManualSelectionsAndIntentionalMultipleSelectionsAreNotHijacked()
        {
            WithEditor(editor =>
            {
                editor.MultipleSelection = true;
                var start = Position(Document, "SAKILA");
                Highlight(editor, start + 1);

                Assert.IsTrue(editor.MultipleSelection, "HSC must not disable native multiple selection support.");

                var other = Position(Document, "actor");
                editor.SetSelection(other + 5, other);
                ValidateHighlights(editor);

                AssertSingleSelection(editor, other, "actor");
                AssertNoOccurrenceMarks(editor);

                Highlight(editor, start + 1);
                editor.SetSelection(editor.TextLength, 0);
                ValidateHighlights(editor);

                Assert.AreEqual(Document, editor.SelectedText);
                AssertNoOccurrenceMarks(editor);

                Highlight(editor, start + 1);
                var first = Position(Document, "Sakila");
                var second = Position(Document, "sakila");

                editor.SetSelection(first + 6, first);
                editor.AddSelection(second + 6, second);
                ValidateHighlights(editor);

                Assert.AreEqual(2, editor.Selections.Count, "Intentional multi-selection must remain intact.");
                AssertNoOccurrenceMarks(editor);
            });
        }

        [TestMethod]
        public void HSC10_OccurrenceIndicatorOwnsOnlyItsSlotAndPreservesNativeSearchState()
        {
            WithEditor(editor =>
            {
                //8 = Options preview, 11 = SQL errors, 16 = Find and Replace.
                foreach (var index in new[] { 8, 11, 16 })
                {
                    editor.IndicatorCurrent = index;
                    editor.IndicatorFillRange(0, 6);
                }

                var existingMask = (1u << 8) | (1u << 11) | (1u << 16);
                editor.IndicatorCurrent = 16;
                editor.IndicatorValue = 7;
                editor.SearchFlags = SearchFlags.MatchCase;
                editor.TargetStart = 2;
                editor.TargetEnd = 5;

                Highlight(editor, Position(Document, "SAKILA") + 1);

                Assert.AreEqual(existingMask, editor.IndicatorAllOnFor(1) & existingMask);
                Assert.AreEqual(16, editor.IndicatorCurrent);
                Assert.AreEqual(7, editor.IndicatorValue);
                Assert.AreEqual(SearchFlags.MatchCase, editor.SearchFlags);
                Assert.AreEqual(2, editor.TargetStart);
                Assert.AreEqual(5, editor.TargetEnd);
                AssertMarked(editor, Position(Document, "Sakila"), 6);

                ClearHighlights(editor);

                AssertNoOccurrenceMarks(editor);
                Assert.AreEqual(existingMask, editor.IndicatorAllOnFor(1) & existingMask);
                Assert.AreEqual(16, editor.IndicatorCurrent);
                Assert.AreEqual(7, editor.IndicatorValue);
                Assert.AreEqual(SearchFlags.MatchCase, editor.SearchFlags);
                Assert.AreEqual(2, editor.TargetStart);
                Assert.AreEqual(5, editor.TargetEnd);
                AssertSingleSelection(editor, Position(Document, "SAKILA"), "SAKILA");
            });
        }

        [TestMethod]
        public void HSC11_ContentChangeAndNewDocumentInvalidateOnlyLocalEditor()
        {
            WithEditor(editor =>
            {
                using (var other = new ScintillaEditor())
                {
                    editor.Parent.Controls.Add(other);
                    Assert.AreNotEqual(IntPtr.Zero, other.Handle);
                    other.Text = Document;

                    var start = Position(Document, "SAKILA");
                    Highlight(editor, start + 1);
                    Highlight(other, start + 1);

                    editor.InsertText(0, "-- edited\r\n");

                    AssertNoOccurrenceMarks(editor);
                    AssertMarked(other, Position(Document, "Sakila"), 6);
                    AssertSingleSelection(other, start, "SAKILA");

                    editor.Text = Document;
                    Highlight(editor, start + 1);
                    editor.Text = "SELECT 1;";

                    AssertNoOccurrenceMarks(editor);
                    AssertMarked(other, start, 6);
                }
            });
        }

        [TestMethod]
        public void HSC12_InvalidClickOrWhitespaceDoesNotInventAnEditTarget()
        {
            WithEditor(editor =>
            {
                var start = Position(Document, "SAKILA");
                Highlight(editor, start + 1);

                editor.SetSelection(0, 0);
                Highlight(editor, -1);
                AssertNoOccurrenceMarks(editor);
                Assert.AreEqual(string.Empty, editor.SelectedText);

                Highlight(editor, start + 1);
                var blank = Position(Document, " * ") + 2;
                editor.SetSelection(blank, blank);
                Highlight(editor, blank);

                AssertNoOccurrenceMarks(editor);
                Assert.AreEqual(string.Empty, editor.SelectedText);
            });
        }

        [TestMethod]
        public void HSC13_FiveDoubleClickHandlersDelegateToOneSharedEditorImplementation()
        {
            var handlers = new[]
            {
                Member(Forms + "QueryForm.cs", "private void editor_DoubleClick"),
                Member(Forms + "SchemaBrowserForm.cs", "private void editorSqlPane_DoubleClick"),
                Member(Forms + "SchemaBrowserForm.cs", "private void editorSqlPreview_DoubleClick"),
                Member(Forms + "CellViewerForm.cs", "private void editor_DoubleClick"),
                Member(Forms + "OptionsForm.cs", "private void editor_DoubleClick")
            };

            foreach (var handler in handlers)
            {
                Require(handler, ".HighlightWordOccurrences(e.Position,");
            }

            var shared = Member(SharedEditor, "public void HighlightWordOccurrences");
            Require(shared, "SetSelection(");
            Require(shared, "IndicatorFillRange(");
            Reject(shared, "AddSelection(");
            Reject(shared, "MultipleSelection =");
        }

        [TestMethod]
        public void HSC14_LegacyFakeMultiSelectionAndClipboardTextGuessingRetire()
        {
            var oldSources = string.Join("\n", new[]
            {
                ReadSource(QueryHighlight, false),
                ReadSource(BrowserHighlight, false),
                ReadSource(Forms + "QueryForm.cs"),
                ReadSource(Forms + "QueryForm.KeyCommands.ProcessCmdKey.cs"),
                ReadSource(Forms + "QueryForm.QueryEditorContextMenu.cs"),
                ReadSource(Forms + "SchemaBrowserForm.cs"),
                ReadSource(Forms + "CellViewerForm.cs"),
                ReadSource(Forms + "OptionsForm.cs")
            });

            Reject(oldSources, "IsRepeatedHighlightSelectionText");
            Reject(oldSources, "TryCopyHighlightSelectionText");
            Reject(oldSources, "TryCopySqlEditorHighlightSelectionText");
            Reject(oldSources, "_selectedTextOnDoubleClick");
            Reject(oldSources, "_selectedTextDoubleClick");
            Reject(oldSources, "_isHighlightSelectionCopyMode");
            Reject(oldSources, "_isSqlPaneHighlightSelectionCopyMode");
            Reject(oldSources, "_isSqlPreviewHighlightSelectionCopyMode");
            Reject(ReadSource(QueryHighlight, false), "AddSelection(");
            Reject(ReadSource(BrowserHighlight, false), "AddSelection(");
            Reject(ReadSource(Forms + "CellViewerForm.cs"), "editor.Tag");
            Reject(ReadSource(Forms + "OptionsForm.cs"), "editor.Tag");
        }

        [TestMethod]
        public void HSC15_SharedInvalidationAndExistingNativeClipboardEditRoutesRemain()
        {
            var shared = ReadSource(SharedEditor);
            Require(shared, "ValidateWordOccurrenceHighlights");
            Require(shared, "ClearWordOccurrenceHighlights");

            //Names pin the actual shared lifecycle, not unrelated line-number/brace subscriptions.
            Require(shared, "TextChanged += WordOccurrenceHighlights_TextChanged;");
            Require(shared, "UpdateUI += WordOccurrenceHighlights_UpdateUI;");
            Require(Member(SharedEditor, "private void WordOccurrenceHighlights_TextChanged"), "ClearWordOccurrenceHighlights()");
            Require(Member(SharedEditor, "private void WordOccurrenceHighlights_UpdateUI"), "ValidateWordOccurrenceHighlights()");

            var keyCommands = Forms + "QueryForm.KeyCommands.ProcessCmdKey.cs";
            var contextMenu = Forms + "QueryForm.QueryEditorContextMenu.cs";

            Require(Member(keyCommands, "private bool TryHandleEditorClipboardShortcuts"), "editor.Clear()");
            Require(Member(keyCommands, "private bool TryHandleEditorDeleteKey"), "editor.Clear()");
            Require(Member(keyCommands, "private bool TryHandleEditorSelectionAndPasteShortcuts"), "editor.Paste()");
            Require(Member(contextMenu, "private void ExecuteEditorCut"), "editor.Clear()");
            Require(Member(contextMenu, "private void ExecuteEditorPaste"), "editor.Paste()");
            Require(Member(contextMenu, "private void BindEditorEditMenuEvents"), "editor.ReplaceSelection(string.Empty)");
            Require(ReadSource(QueryHighlight, false) + ReadSource(contextMenu) + ReadSource(keyCommands), "MyLibrary.CopyAsHTML");
            Require(ReadSource(QueryHighlight, false) + ReadSource(contextMenu) + ReadSource(keyCommands), "CopyFormat.Html");

            foreach (var path in new[] { "SchemaBrowserForm.SqlPane.cs", "SchemaBrowserForm.SqlPreviewEditor.cs" })
            {
                var body = ReadSource(Forms + path);
                Require(body, "case Keys.Control | Keys.V:");
                Require(body, "case Keys.Control | Keys.X:");
                Require(body, "case Keys.Delete:");
                Require(body, "case Keys.Back: { e.Handled = true; return; }");
            }
        }

        [TestMethod]
        public void HSC16_CellEditorUsesTheSamePlainDoubleClickAndNativeCopyRoutes()
        {
            var form = Forms + "CellEditorForm.cs";
            var designer = ReadSource(Forms + "CellEditorForm.designer.cs");

            Require(designer, "this.editorCellEditor = new JasonLibrary.UI.Controls.ScintillaEditor();");

            Reject(designer, "this.editorCellEditor.DoubleClick +=");

            Require(Member(form, "public CellEditorForm"), "InitializeComponent(); editorCellEditor.DoubleClick += editorCellEditor_DoubleClick;");

            var handler = Member(form, "private void editorCellEditor_DoubleClick");

            Require(handler, "if (e.Modifiers == Keys.None) { editorCellEditor.HighlightWordOccurrences(e.Position, MyLibrary.ColorSelectedTextBackground); }");

            Reject(handler, "AddSelection(");
            Reject(handler, "ReadOnly =");

            Require(Member(form, "private void btnCopy_Click"), "editorCellEditor.Copy();");
            Require(Member(form, "private void Form_Load"), "_cMenu.Items[1].Click += delegate { editorCellEditor.Copy(); };");
            Require(Member(form, "private void InitializeBinaryMode"), "editorCellEditor.ReadOnly = true;");
        }

        [TestMethod]
        public void HSC17_KeyboardAndContextCutCopyThenClearWhileCopyNeverDeletes()
        {
            var keyCommands = Forms + "QueryForm.KeyCommands.ProcessCmdKey.cs";
            var contextMenu = Forms + "QueryForm.QueryEditorContextMenu.cs";
            var cut = Member(keyCommands, "private bool TryHandleEditorClipboardShortcuts");

            Require(cut, "case Keys.Control | Keys.X: case Keys.Shift | Keys.Delete:");
            Require(cut, "CopySelectedEditorText(); editor.Clear();");
            Require(Member(contextMenu, "private void ExecuteEditorCut"), "CopySelectedEditorText(); editor.Clear();");

            Reject(Member(contextMenu, "private void ExecuteEditorCopy"), "editor.Clear()");
            Reject(Member(QueryHighlight, "private void CopyEditorSelectionForShortcut"), "editor.Clear()");
            Reject(Member(contextMenu, "private void CopySelectedEditorText"), "editor.Clear()");
        }

        [TestMethod]
        public void HSC18_AllAdditionalInteractiveEditorsUseOneSharedRegistrationAndKeepSpecialSurfaces()
        {
            Require(Member(Forms + "QueryForm.cs", "public QueryForm"), "editorMessage.EnableWordOccurrenceHighlights();");

            var history = Member(Forms + "SqlHistoryForm.cs", "public SqlHistoryForm");

            Require(history, "editorSql.EnableWordOccurrenceHighlights();");
            Require(history, "editorMessage.EnableWordOccurrenceHighlights();");

            Require(Member(Forms + "SqlStatementViewerForm.cs", "public SqlStatementViewerForm"), "editorCellViewer.EnableWordOccurrenceHighlights();");
            Require(Member(Forms + "SqlVariablesForm.cs", "public SqlVariablesForm"), "editorSql.EnableWordOccurrenceHighlights();");
            Require(Member(Forms + "SchemaFilterDialog.cs", "public SchemaFilterDialog"), "editorSqlCondition.EnableWordOccurrenceHighlights();");
            Require(Member(Forms + "EditTableForm.cs", "public EditTableForm"), "editorSqlPreview.EnableWordOccurrenceHighlights();");
            Require(Member(Forms + "EditColumnForm.cs", "public EditColumnForm"), "editorSqlPreview.EnableWordOccurrenceHighlights();");
            Require(Member(Forms + "GenerateSqlForm.cs", "public GenerateSqlForm"), "editor.EnableWordOccurrenceHighlights();");
            Require(Member(Forms + "OracleCreateTableWizardForm.cs", "public OracleCreateTableWizardForm"), "editorSql.EnableWordOccurrenceHighlights();");
            Require(Member(Forms + "ExportToFileForm.cs", "public ExportToFileForm"), "editorPreview.EnableWordOccurrenceHighlights(() => MyLibrary.IsDarkMode ? \"#ADD8E6\" : MyLibrary.ColorSelectedTextBackground);");

            var options = Forms + "OptionsForm.cs";
            var optionConstructor = Member(options, "public OptionsForm");

            Require(optionConstructor, "_editableOptionEditors = new[] { editorAutoReplace, editorOperatorKeywords, editorBuiltInFunctions, editorBuiltInKeywords, editorUserDefinedKeywords, editorSqlToCode, editorSqlFormatter };");
            Require(optionConstructor, "_readOnlyOptionEditors = new[] { editorSqlToCodePreview, editorSqlFormatterPreview };");
            Require(optionConstructor, "InitializeOptionEditorContextMenus();");

            var initializeOptions = Member(options, "private void InitializeOptionEditorContextMenus");

            Require(initializeOptions, "foreach (var optionEditor in _editableOptionEditors) { optionEditor.ContextMenuStrip = _editableEditorContextMenu; optionEditor.EnableWordOccurrenceHighlights(); }");
            Require(initializeOptions, "foreach (var previewEditor in _readOnlyOptionEditors) { previewEditor.ReadOnly = true; previewEditor.ContextMenuStrip = _readOnlyEditorContextMenu; previewEditor.EnableWordOccurrenceHighlights(); }");
            Require(ReadSource(Forms + "OptionsForm.Designer.cs"), "this.editorIndicator.Enabled = false;");

            Reject(ReadSource(options), "editorIndicator.EnableWordOccurrenceHighlights(");
            Reject(optionConstructor, "editor.EnableWordOccurrenceHighlights(");
            Reject(Member(Forms + "QueryForm.cs", "public QueryForm"), "editor.EnableWordOccurrenceHighlights(");
            Reject(Member(SharedEditor, "public ScintillaEditor"), "EnableWordOccurrenceHighlights(");

            //Explicit Generate SQL actions intentionally transfer the whole document.
            Require(Member(Forms + "GenerateSqlForm.cs", "private void btnCopyToClipboard_Click"), "Clipboard.SetDataObject(editor.Text, false);");
            Require(Member(Forms + "GenerateSqlForm.cs", "private void btnPasteToQueryEditor_Click"), "MyGlobal.GlobalTemp =");
        }

        [TestMethod]
        public void HSC19_SharedRegistrationRunsOnceOnlyOnPlainDoubleClickAndPreservesReadOnly()
        {
            WithEditor(editor =>
            {
                var start = Position(Document, "SAKILA");
                var onDoubleClick = typeof(Scintilla).GetMethod("OnDoubleClick", BindingFlags.Instance | BindingFlags.NonPublic, null, new[] { typeof(ScintillaNET.DoubleClickEventArgs) }, null);

                Assert.IsNotNull(onDoubleClick);
                editor.ReadOnly = true;

                //An unregistered instance does not receive the new automatic behavior.
                onDoubleClick.Invoke(editor, new object[] { new ScintillaNET.DoubleClickEventArgs(editor, Keys.None, start + 1, 2) });

                AssertNoOccurrenceMarks(editor);

                var colorReads = 0;

                Func<string> colorProvider = () =>
                {
                    colorReads++;
                    return HighlightColor;
                };

                var enable = RequiredMethod("EnableWordOccurrenceHighlights", typeof(Func<string>));

                enable.Invoke(editor, new object[] { colorProvider });
                enable.Invoke(editor, new object[] { colorProvider });

                //Registering twice must not add a second handler; modifier gestures remain native.
                foreach (var modifier in new[] { Keys.Control, Keys.Shift, Keys.Alt })
                {
                    onDoubleClick.Invoke(editor, new object[] { new ScintillaNET.DoubleClickEventArgs(editor, modifier, start + 1, 2) });
                }

                Assert.AreEqual(0, colorReads);

                AssertNoOccurrenceMarks(editor);

                onDoubleClick.Invoke(editor, new object[] { new ScintillaNET.DoubleClickEventArgs(editor, Keys.None, start + 1, 2) });

                Assert.AreEqual(1, colorReads);

                AssertSingleSelection(editor, start, "SAKILA");

                AssertMarked(editor, Position(Document, "Sakila"), 6);
                AssertMarked(editor, Position(Document, "sakila"), 6);
                AssertMarked(editor, start, 6);

                Assert.IsTrue(editor.ReadOnly);
                Assert.AreEqual(Document, editor.Text);
                Assert.IsFalse(editor.CanUndo);

                ClearHighlights(editor);
                AssertNoOccurrenceMarks(editor);
            });
        }
    }
}
