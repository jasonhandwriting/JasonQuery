namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        //Eligibility only; do not read the full text or depend on an already parsed Navigator.
        internal bool HasSqlNavigatorContentForMainPanel
        {
            get { return !IsDisposed && !Disposing && editor != null && !editor.IsDisposed && editor.TextLength > 0; }
        }
    }
}
