using JasonLibrary.UI.Controls;
using ScintillaNET;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private void CopySqlPaneSelection()
        {
            CopySqlEditorSelection(editorSqlPane, copyAsHtml: true);
        }

        private void CopySqlPreviewSelection()
        {
            CopySqlEditorSelection(editorSqlPreview, copyAsHtml: chkCopyAsHTML.Checked);
        }

        private void CopySqlEditorSelection(ScintillaEditor editor, bool copyAsHtml)
        {
            if (editor == null || editor.TextLength == 0)
            {
                return;
            }

            Clipboard.Clear();

            var originalStart = -1;
            var originalEnd = -1;

            if (string.IsNullOrEmpty(editor.SelectedText))
            {
                originalStart = editor.SelectionStart;
                originalEnd = editor.SelectionEnd;

                editor.SelectionStart = 0;
                editor.SelectionEnd = editor.TextLength;
            }

            if (copyAsHtml)
            {
                editor.Copy(CopyFormat.Text | CopyFormat.Rtf | CopyFormat.Html);
            }
            else
            {
                editor.Copy();
            }

            if (originalStart >= 0)
            {
                editor.SelectionStart = originalStart;
                editor.SelectionEnd = originalEnd;
            }
        }

        private static bool IsSqlEditorCopyShortcut(KeyEventArgs e)
        {
            if (e == null)
            {
                return false;
            }

            return e.Control && (e.KeyCode == Keys.C || e.KeyCode == Keys.Insert);
        }

        private bool TryHandleSqlPaneCopyShortcutKeyDown(KeyEventArgs e)
        {
            if (!IsSqlEditorCopyShortcut(e))
            {
                return false;
            }

            e.SuppressKeyPress = true;
            e.Handled = true;

            CopySqlPaneSelection();

            return true;
        }

        private bool TryHandleSqlPreviewCopyShortcutKeyDown(KeyEventArgs e)
        {
            if (!IsSqlEditorCopyShortcut(e))
            {
                return false;
            }

            e.SuppressKeyPress = true;
            e.Handled = true;

            CopySqlPreviewSelection();

            return true;
        }
    }
}
