using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.SchemaExplorer.Selection;
using System;

namespace JasonQuery.UI.LeftPanel
{
    //B1-C2: only actions with an established form-local behavior are accepted.
    //A central C1 grid's row indices and mouse coordinates never cross this boundary.
    public static class SchemaExplorerReceiverActionPolicy
    {
        //Structural eligibility is shared with the source grid. Only the receiver builds SQL-ready text.
        internal static bool CanRouteQueryPaste(SchemaExplorerSelectionInfo selection, SchemaExplorerActionKind action)
        {
            if (selection == null || action != SchemaExplorerActionKind.DoubleClick || selection.IsGroupRow || selection.DisplayRowIndex != -1 || selection.GroupLevel != -1)
            {
                return false;
            }

            if (selection.Kind != SchemaExplorerSelectionKind.SchemaObject && selection.Kind != SchemaExplorerSelectionKind.ColumnInfo)
            {
                return false;
            }

            return (selection.Kind == SchemaExplorerSelectionKind.ColumnInfo) == selection.IsColumnInfoRow
                   && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Tables)
                   && !string.IsNullOrWhiteSpace(selection.SchemaName);
        }

        public static bool TryGetQueryPasteText(SchemaExplorerSelectionInfo selection, SchemaExplorerActionKind action, out string pasteText)
        {
            pasteText = string.Empty;

            if (!CanRouteQueryPaste(selection, action))
            {
                return false;
            }

            if (selection.Kind == SchemaExplorerSelectionKind.ColumnInfo)
            {
                //The existing Copy Name policy owns metadata qualification and provider-specific quoting.
                //Do not fall back to the decorated column caption, including unsupported providers.
                if ((selection.SourceType != DataSourceType.Oracle && selection.SourceType != DataSourceType.PostgreSql
                     && selection.SourceType != DataSourceType.SqlServer && selection.SourceType != DataSourceType.MySql)
                    || !SharedSchemaExplorerContextMenuPolicy.TryGetCopyText(selection, out var quotedName))
                {
                    return false;
                }

                pasteText = quotedName + ", ";
                return true;
            }

            //Keep legacy non-column paste behavior unchanged.
            var text = selection.SchemaName;
            var separator = text.IndexOf(", ", StringComparison.Ordinal);

            pasteText = separator >= 0 ? text.Substring(0, separator + 2) : text;
            return !string.IsNullOrWhiteSpace(pasteText);
        }

        public static bool CanDisplayInSchemaBrowser(SchemaExplorerSelectionInfo selection, SchemaExplorerActionKind action)
        {
            return selection != null
                && action == SchemaExplorerActionKind.SelectionChanged
                && selection.CanDisplayObject
                && !selection.IsColumnInfoRow
                && selection.DisplayRowIndex == -1
                && selection.GroupLevel == -1
                && !string.IsNullOrWhiteSpace(selection.SchemaType)
                && !string.IsNullOrWhiteSpace(selection.SchemaName);
        }
    }
}
