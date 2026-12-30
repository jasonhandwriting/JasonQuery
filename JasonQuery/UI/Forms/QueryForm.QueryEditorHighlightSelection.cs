using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private void CopyEditorSelectionForShortcut()
        {
            Clipboard.Clear();
            CopySelectedEditorText();
        }
    }
}
