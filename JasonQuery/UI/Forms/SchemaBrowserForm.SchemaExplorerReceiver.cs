using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.SchemaExplorer.LazyLoading;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    //F7 (Schema Information / Schema Explorer): typed object selection receiver.
    //Never resolve the external selection against this form's private grid row index.
    public partial class SchemaBrowserForm : ISchemaExplorerActionReceiver
    {
        public string TabIdentity => AccessibleDescription;

        public LeftPanelTargetKind TargetKind => LeftPanelTargetKind.SchemaBrowserForm;

        //MainForm reads the current target only for exact UI focus; never mutate this selection.
        internal SchemaExplorerSelectionInfo GetCurrentBrowserObjectForFocus()
        {
            return IsDisposed || Disposing || !_isFormLoadFinished ? null : _currentSchemaBrowserSelection;
        }

        public bool TryHandleSchemaExplorerAction(SchemaExplorerSelectionInfo selection, SchemaExplorerActionKind action)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return false;
            }

            if (IsDisposed || Disposing || InvokeRequired || !_isFormLoadFinished)
            {
                return false;
            }

            if (!SchemaExplorerReceiverActionPolicy.CanDisplayInSchemaBrowser(selection, action) || selection.SourceType != _currentSourceType)
            {
                return false;
            }

            if (SchemaBrowserObjectIdentityPolicy.IsSameObject(_currentSchemaBrowserSelection, selection))
            {
                return true;
            }

            //Do not interrupt an active load or discard an unposted cell edit.
            if (_isRestoringSchemaBrowserTab || _schemaBrowserLazyRequestedTab != SchemaBrowserLazyTab.None
                || _isRefreshingTableData || _isInEditMode || c1GridData.EditActive)
            {
                return false;
            }

            //A refusal must occur before the active selection and data are changed.
            if (HasTableLocalEditsToPreserve())
            {
                var answer = MessageBox.Show(_confirmExitTableEditMessage, tabData.Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2);

                if (answer != DialogResult.Yes)
                {
                    return false;
                }
            }

            //The new overload consumes the portable selection directly, retaining ObjectId, PackageSpecBody and other engine-specific semantic fields.
            //Existing error handling, tab restoration and lazy loading stay in one place.
            DisplaySchemaInfo(-1, selection);
            return true;
        }
    }
}
