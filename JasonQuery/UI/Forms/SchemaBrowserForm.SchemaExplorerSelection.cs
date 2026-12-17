using JasonQuery.Core.SchemaExplorer.Selection;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private bool DisplaySchemaExplorerSelection(SchemaExplorerSelectionInfo selection)
        {
            if (selection == null || !selection.CanDisplayObject)
            {
                _currentSchemaBrowserSelection = null;
                _schemaBrowserLazyLoadState.Reset(string.Empty);

                return false;
            }

            ApplySchemaExplorerSelectionToFormState(selection);
            ConfigureSchemaBrowserLazySelection(selection);

            return true;
        }

        private void ApplySchemaExplorerSelectionToFormState(SchemaExplorerSelectionInfo selection)
        {
            if (selection == null)
            {
                return;
            }

            SchemaNode = selection.SchemaNode;
            SchemaType = selection.SchemaType;
            SchemaName = selection.SchemaName;
            SchemaDbo = selection.SchemaDbo;
            ObjectId = selection.ObjectId;
        }
    }
}
