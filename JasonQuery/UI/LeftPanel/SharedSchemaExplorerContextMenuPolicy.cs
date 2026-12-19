using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.SchemaExplorer.Selection;
using System;
using System.Collections.Generic;
using System.Data;

namespace JasonQuery.UI.LeftPanel
{
    //L2-C3-A: describe visible F7 commands only. No WinForms/UI state or database operations.
    //The old QueryForm/SchemaBrowserForm context menus remain operational until L2-C4.
    public enum SharedSchemaExplorerMenuCommand
    {
        ShowDdl,
        OpenSchemaBrowser,
        GenerateSqlStatement,
        CommentTable,
        DropTable,
        RenameTable,
        TruncateTable,
        AddColumn,
        CommentColumn,
        DropColumn,
        RenameColumn,
        CopyToClipboard,
        PasteSelectAll,
        PasteName,
        PasteComma,
        PasteCommaNewLine,
        PasteNewLine
    }

    public static class SharedSchemaExplorerContextMenuPolicy
    {
        public static IReadOnlyList<SharedSchemaExplorerMenuCommand> Plan(LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection)
        {
            var commands = new List<SharedSchemaExplorerMenuCommand>();

            if (target == LeftPanelTargetKind.None)
            {
                return commands;
            }

            if (selection == null || selection.Kind == SchemaExplorerSelectionKind.None || selection.Kind == SchemaExplorerSelectionKind.Invalid
                ||  string.IsNullOrWhiteSpace(selection.SchemaName) || string.IsNullOrWhiteSpace(selection.SchemaType) || !IsSupportedDatabase(selection.SourceType))
            {
                return commands;
            }

            if (selection.Kind != SchemaExplorerSelectionKind.SchemaObject && selection.Kind != SchemaExplorerSelectionKind.ColumnInfo && selection.Kind != SchemaExplorerSelectionKind.ExternalObject)
            {
                return commands;
            }

            if (selection.SourceType == DataSourceType.MySql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Indexes) && !TryGetCopyText(selection, out _))
            {
                return commands;
            }

            //Only an exactly resolved PostgreSQL Procedure has a qualified raw name.
            if (selection.SourceType == DataSourceType.PostgreSql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Procedures) && !TryGetCopyText(selection, out _))
            {
                return commands;
            }

            var canUseSqlEditor = target == LeftPanelTargetKind.QueryForm || target == LeftPanelTargetKind.SchemaBrowserForm || target == LeftPanelTargetKind.OtherForm;
            var isColumn = selection.Kind == SchemaExplorerSelectionKind.ColumnInfo || selection.IsColumnInfoRow;
            var isTable = SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Tables);
            var isView = SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Views);

            //Group rows are owned by the grid; a ColumnInfo classification cannot be a group row.
            if (isColumn && selection.IsGroupRow)
            {
                return commands;
            }

            if (!isColumn && (target == LeftPanelTargetKind.QueryForm || target == LeftPanelTargetKind.SchemaBrowserForm || target == LeftPanelTargetKind.OtherForm))
            {
                commands.Add(SharedSchemaExplorerMenuCommand.ShowDdl);
            }

            if (!isColumn && (isTable || isView))
            {
                if (target == LeftPanelTargetKind.QueryForm || target == LeftPanelTargetKind.SchemaBrowserForm || target == LeftPanelTargetKind.OtherForm)
                {
                    commands.Add(SharedSchemaExplorerMenuCommand.OpenSchemaBrowser);
                }

                //Explicit Generate SQL uses the dedicated cross-form receiver when necessary.
                if (canUseSqlEditor)
                {
                    commands.Add(SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
                }

                if (isTable)
                {
                    commands.Add(SharedSchemaExplorerMenuCommand.CommentTable);
                    commands.Add(SharedSchemaExplorerMenuCommand.DropTable);
                    commands.Add(SharedSchemaExplorerMenuCommand.RenameTable);
                    commands.Add(SharedSchemaExplorerMenuCommand.TruncateTable);

                    //F7-U2-A: all four providers offer Table Add Column as a UI candidate.
                    //Non-Oracle click/execute wiring is qualified separately in U2-B/C.
                    commands.Add(SharedSchemaExplorerMenuCommand.AddColumn);
                }
            }

            if (isColumn && isTable)
            {
                commands.Add(SharedSchemaExplorerMenuCommand.AddColumn);
                commands.Add(SharedSchemaExplorerMenuCommand.CommentColumn);
                commands.Add(SharedSchemaExplorerMenuCommand.DropColumn);
                commands.Add(SharedSchemaExplorerMenuCommand.RenameColumn);
            }

            commands.Add(SharedSchemaExplorerMenuCommand.CopyToClipboard);

            if (canUseSqlEditor)
            {
                commands.Add(SharedSchemaExplorerMenuCommand.PasteName);
            }

            if (canUseSqlEditor && !isColumn && (isTable || isView))
            {
                commands.Add(SharedSchemaExplorerMenuCommand.PasteSelectAll);
            }

            return commands;
        }

        public static bool TryGetCopyText(SchemaExplorerSelectionInfo selection, out string text)
        {
            text = string.Empty;

            if (selection == null)
            {
                return false;
            }

            var isColumn = selection.Kind == SchemaExplorerSelectionKind.ColumnInfo || selection.IsColumnInfoRow;

            var isTableOrView = SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Tables)
                                || SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Views);

            if (selection.SourceType == DataSourceType.SqlServer && (isColumn || isTableOrView))
            {
                return TryGetSqlServerCopyText(selection, isColumn, isTableOrView, out text);
            }

            if ((selection.SourceType == DataSourceType.Oracle || selection.SourceType == DataSourceType.MySql) && (isColumn || isTableOrView))
            {
                return TryGetQualifiedCopyPasteText(selection, isColumn, isTableOrView, out text);
            }

            if (selection.SourceType == DataSourceType.MySql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Indexes))
            {
                if (isColumn || selection.Kind != SchemaExplorerSelectionKind.SchemaObject
                    || string.IsNullOrWhiteSpace(selection.MySqlRawIndexName)
                    || string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.MySql, selection.SchemaNode, string.Empty, selection.MySqlRawIndexTableName))
                    || !string.Equals(selection.SchemaName, selection.MySqlRawIndexName + " on " + selection.MySqlRawIndexTableName, StringComparison.Ordinal)
                    || string.Equals(selection.MySqlRawIndexName, "PRIMARY", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                text = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.MySql, selection.MySqlRawIndexName);
                return !string.IsNullOrEmpty(text);
            }

            if (selection.SourceType == DataSourceType.PostgreSql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Procedures))
            {
                if (isColumn || selection.Kind != SchemaExplorerSelectionKind.SchemaObject || !string.Equals(selection.SchemaNode, selection.CopyPasteScope, StringComparison.Ordinal))
                {
                    return false;
                }

                text = DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.PostgreSql, selection.CopyPasteScope, string.Empty, selection.CopyPasteRawName);
                return !string.IsNullOrEmpty(text);
            }

            //Quote SQL-ready names, not the menu heading or a decorated column caption.
            var isPostgreSqlIndex = selection.SourceType == DataSourceType.PostgreSql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Indexes);

            if (selection.SourceType == DataSourceType.PostgreSql && (isColumn || isTableOrView || isPostgreSqlIndex))
            {
                if (isColumn && (selection.Kind != SchemaExplorerSelectionKind.ColumnInfo || !selection.IsColumnInfoRow
                    || selection.IsGroupRow || !isTableOrView || !selection.HasQualifiedNonOracleColumnIdentity))
                {
                    return false;
                }

                if (!isColumn && selection.Kind != SchemaExplorerSelectionKind.SchemaObject
                    && selection.Kind != SchemaExplorerSelectionKind.ExternalObject)
                {
                    return false;
                }

                var rawName = isColumn ? selection.NonOracleRawColumnName : selection.SchemaName;

                if (string.IsNullOrWhiteSpace(rawName))
                {
                    return false;
                }

                text = isColumn
                       ? DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.PostgreSql, rawName)
                       : DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.PostgreSql, selection.SchemaNode, string.Empty, rawName);

                return !string.IsNullOrEmpty(text);
            }

            return TryGetDisplayText(selection, out text);
        }

        //Oracle/MySQL names are qualified from the current owned metadata, not from a display caption.
        //This method does not modify any DDL qualification flags.
        public static bool TryQualifyOracleMySqlCopyPasteName(SchemaExplorerSelectionInfo selection, DataTable metadata, DataRow selectedRow, string verifiedOracleUser)
        {
            if (selection == null || (selection.SourceType != DataSourceType.Oracle && selection.SourceType != DataSourceType.MySql))
            {
                return false;
            }

            selection.CopyPasteRawName = string.Empty;
            selection.CopyPasteScope = string.Empty;

            var oracle = selection.SourceType == DataSourceType.Oracle;
            var isColumn = selection.Kind == SchemaExplorerSelectionKind.ColumnInfo;

            var isTableOrView = SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Tables)
                                || SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Views);

            if (!isTableOrView || string.IsNullOrWhiteSpace(selection.SchemaName)
                || (isColumn && (!selection.IsColumnInfoRow || selection.IsGroupRow))
                || (!isColumn && (selection.IsColumnInfoRow || selection.Kind != SchemaExplorerSelectionKind.SchemaObject)))
            {
                return false;
            }

            var scope = oracle ? verifiedOracleUser : selection.SchemaNode;

            if (!CanQuoteCopyPasteName(selection.SourceType, scope)
                || (oracle && !isColumn && (!selection.HasQualifiedOracleSelectedOwner || !string.Equals(selection.OracleSelectedOwner, scope, StringComparison.Ordinal))))
            {
                return false;
            }

            var scopeField = oracle ? "OracleMetadataOwner" : "SchemaNode";
            var objectField = oracle ? "OracleMetadataTableName" : "MySqlMetadataObjectName";
            var columnField = oracle ? "OracleMetadataColumnName" : "NonOracleMetadataColumnName";
            string rawName = null;

            if (selection.IsGroupRow)
            {
                if (metadata == null)
                {
                    return false;
                }

                foreach (DataRow row in metadata.Rows)
                {
                    if (!string.Equals(NormalizeGroupText(ReadCopyPasteMetadata(row, "SchemaType")), selection.SchemaType, StringComparison.Ordinal)
                        || !string.Equals(NormalizeGroupText(ReadCopyPasteMetadata(row, "SchemaName")), selection.SchemaName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var rowScope = ReadCopyPasteMetadata(row, scopeField);

                    if (!string.Equals(rowScope, scope, StringComparison.Ordinal))
                    {
                        //Oracle has no owner group; a conflicting owner cannot be ignored.
                        if (oracle || string.IsNullOrWhiteSpace(rowScope))
                        {
                            return false;
                        }

                        continue;
                    }

                    var candidate = ReadCopyPasteMetadata(row, objectField);

                    if (!CanQuoteCopyPasteName(selection.SourceType, candidate)
                        || !string.Equals(NormalizeGroupText(candidate), selection.SchemaName, StringComparison.Ordinal)
                        || (rawName != null && !string.Equals(rawName, candidate, StringComparison.Ordinal)))
                    {
                        return false;
                    }

                    rawName = candidate;
                }
            }

            if (!selection.IsGroupRow)
            {
                if (metadata == null || selectedRow == null || !ReferenceEquals(selectedRow.Table, metadata)
                    || !string.Equals(ReadCopyPasteMetadata(selectedRow, scopeField), scope, StringComparison.Ordinal)
                    || !string.Equals(NormalizeGroupText(ReadCopyPasteMetadata(selectedRow, "SchemaType")), selection.SchemaType, StringComparison.Ordinal)
                    || !string.Equals(NormalizeGroupText(ReadCopyPasteMetadata(selectedRow, "Schema_Browser")), selection.SchemaName, StringComparison.Ordinal))
                {
                    return false;
                }

                var parent = ReadCopyPasteMetadata(selectedRow, objectField);

                if (!CanQuoteCopyPasteName(selection.SourceType, parent)
                    || !string.Equals(NormalizeGroupText(ReadCopyPasteMetadata(selectedRow, "SchemaName")), NormalizeGroupText(parent), StringComparison.Ordinal))
                {
                    return false;
                }

                if (!isColumn && !string.Equals(NormalizeGroupText(parent), selection.SchemaName, StringComparison.Ordinal))
                {
                    return false;
                }

                rawName = isColumn ? ReadCopyPasteMetadata(selectedRow, columnField) : parent;
            }

            if (!CanQuoteCopyPasteName(selection.SourceType, rawName))
            {
                return false;
            }

            selection.CopyPasteScope = scope;
            selection.CopyPasteRawName = rawName;

            return true;
        }

        private static string ReadCopyPasteMetadata(DataRow row, string field)
        {
            return row?.Table != null && row.RowState != DataRowState.Deleted && row.RowState != DataRowState.Detached
                   && row.Table.Columns.Contains(field) ? Convert.ToString(row[field]) : string.Empty;
        }

        private static bool CanQuoteCopyPasteName(DataSourceType source, string value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return false;
            }

            foreach (var ch in value)
            {
                if (char.IsControl(ch))
                {
                    return false;
                }
            }

            return !string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.QuoteRawIdentifier(source, value));
        }

        private static bool TryGetQualifiedCopyPasteText(SchemaExplorerSelectionInfo selection, bool isColumn, bool isTableOrView, out string text)
        {
            text = string.Empty;

            if (!isTableOrView || string.IsNullOrWhiteSpace(selection.SchemaName)
                || !CanQuoteCopyPasteName(selection.SourceType, selection.CopyPasteRawName)
                || !CanQuoteCopyPasteName(selection.SourceType, selection.CopyPasteScope)
                || (selection.SourceType == DataSourceType.MySql && !string.Equals(selection.SchemaNode, selection.CopyPasteScope, StringComparison.Ordinal)))
            {
                return false;
            }

            var name = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(selection.SourceType, selection.CopyPasteRawName);

            if (isColumn)
            {
                if (selection.Kind != SchemaExplorerSelectionKind.ColumnInfo || !selection.IsColumnInfoRow || selection.IsGroupRow)
                {
                    return false;
                }

                text = name;
                return true;
            }

            if (selection.Kind != SchemaExplorerSelectionKind.SchemaObject
                || (selection.SourceType == DataSourceType.Oracle && (!selection.HasQualifiedOracleSelectedOwner
                    || !string.Equals(selection.OracleSelectedOwner, selection.CopyPasteScope, StringComparison.Ordinal))))
            {
                return false;
            }

            text = DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(selection.SourceType, selection.CopyPasteScope, string.Empty, selection.CopyPasteRawName);
            return !string.IsNullOrEmpty(text);
        }

        //Caption text is presentation only. Keep the original payload for the click-time policy.
        public static string BuildCopyPasteCaption(string title, LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection, SharedSchemaExplorerMenuCommand command)
        {
            string payload;

            var available = command == SharedSchemaExplorerMenuCommand.CopyToClipboard
                            ? TryGetCopyText(selection, out payload)
                            : SharedSchemaExplorerPastePolicy.TryBuildText(target, selection, command, out payload);

            return available ? $"{title} {payload.Replace("&", "&&")}" : title;
        }

        private static bool TryGetSqlServerCopyText(SchemaExplorerSelectionInfo selection, bool isColumn, bool isTableOrView, out string text)
        {
            text = string.Empty;

            if (!isTableOrView || !int.TryParse(selection.ObjectId, out var objectId) || objectId <= 0
                || string.IsNullOrWhiteSpace(selection.SchemaNode) || string.IsNullOrWhiteSpace(selection.SchemaDbo))
            {
                return false;
            }

            var database = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, selection.SchemaNode);
            var schema = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, selection.SchemaDbo);

            if (string.IsNullOrEmpty(database) || string.IsNullOrEmpty(schema))
            {
                return false;
            }

            if (isColumn)
            {
                if (selection.Kind != SchemaExplorerSelectionKind.ColumnInfo || !selection.IsColumnInfoRow || selection.IsGroupRow
                    || !selection.HasQualifiedNonOracleColumnIdentity || string.IsNullOrWhiteSpace(selection.NonOracleRawColumnName))
                {
                    return false;
                }

                text = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, selection.NonOracleRawColumnName);
                return !string.IsNullOrEmpty(text);
            }

            if ((selection.Kind != SchemaExplorerSelectionKind.SchemaObject && selection.Kind != SchemaExplorerSelectionKind.ExternalObject)
                || !selection.HasQualifiedSqlServerObjectIdentity || string.IsNullOrWhiteSpace(selection.SqlServerRawObjectName))
            {
                return false;
            }

            text = DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.SqlServer, selection.SchemaNode, selection.SchemaDbo, selection.SqlServerRawObjectName);
            return !string.IsNullOrEmpty(text);
        }

        //The heading is presentation only; it is never used to build SQL-ready names.
        public static bool TryGetDisplayText(SchemaExplorerSelectionInfo selection, out string text)
        {
            text = string.Empty;

            if (selection == null || string.IsNullOrWhiteSpace(selection.SchemaName))
            {
                return false;
            }

            text = selection.SchemaName;

            if (selection.Kind == SchemaExplorerSelectionKind.ColumnInfo || selection.IsColumnInfoRow)
            {
                if ((selection.SourceType == DataSourceType.PostgreSql || selection.SourceType == DataSourceType.SqlServer) && selection.HasQualifiedNonOracleColumnIdentity
                    && !string.IsNullOrWhiteSpace(selection.NonOracleRawColumnName))
                {
                    text = selection.NonOracleRawColumnName;
                    return true;
                }

                var suffixIndex = text.IndexOf(", ", StringComparison.Ordinal);

                if (suffixIndex >= 0)
                {
                    text = text.Substring(0, suffixIndex);
                }
            }

            return !string.IsNullOrWhiteSpace(text);
        }

        //Read-only View column qualification for SQL-ready names. Never grants Table DDL parent authority.
        public static bool TryQualifyPostgreSqlViewColumnName(SchemaExplorerSelectionInfo selection, DataRow selectedDataRow)
        {
            if (selection == null || selection.SourceType != DataSourceType.PostgreSql
                || !SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Views))
            {
                return false;
            }

            selection.NonOracleRawColumnName = string.Empty;
            selection.HasQualifiedNonOracleColumnIdentity = false;

            if (selection.Kind != SchemaExplorerSelectionKind.ColumnInfo || !selection.IsColumnInfoRow || selection.IsGroupRow
                || selectedDataRow?.Table == null || selectedDataRow.RowState == DataRowState.Deleted
                || selectedDataRow.RowState == DataRowState.Detached)
            {
                return false;
            }

            var columns = selectedDataRow.Table.Columns;

            if (!columns.Contains("SchemaNode") || !columns.Contains("SchemaType") || !columns.Contains("SchemaName")
                || !columns.Contains("Schema_Browser") || !columns.Contains("NonOracleMetadataColumnName"))
            {
                return false;
            }

            var rawScope = Convert.ToString(selectedDataRow["SchemaNode"]);
            var rawType = NormalizeGroupText(Convert.ToString(selectedDataRow["SchemaType"]));
            var parentView = NormalizeGroupText(Convert.ToString(selectedDataRow["SchemaName"]));
            var caption = NormalizeGroupText(Convert.ToString(selectedDataRow["Schema_Browser"]));
            var rawName = Convert.ToString(selectedDataRow["NonOracleMetadataColumnName"]);

            if (string.IsNullOrWhiteSpace(rawScope) || string.IsNullOrWhiteSpace(parentView)
                || string.IsNullOrWhiteSpace(caption) || string.IsNullOrWhiteSpace(rawName)
                || !string.Equals(rawScope, selection.SchemaNode, StringComparison.Ordinal)
                || !string.Equals(rawType, selection.SchemaType, StringComparison.Ordinal)
                || !string.Equals(caption, selection.SchemaName, StringComparison.Ordinal))
            {
                return false;
            }

            selection.NonOracleRawColumnName = rawName;
            selection.HasQualifiedNonOracleColumnIdentity = true;

            return true;
        }

        //Read-only SQL Server View column identity. Never grants Table DDL authority.
        public static bool TryQualifySqlServerViewColumnName(SchemaExplorerSelectionInfo selection, DataRow selectedDataRow)
        {
            if (selection == null || selection.SourceType != DataSourceType.SqlServer
                || !SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Views))
            {
                return false;
            }

            selection.NonOracleRawColumnName = string.Empty;
            selection.HasQualifiedNonOracleColumnIdentity = false;
            selection.HasQualifiedNonOracleColumnParent = false;
            selection.NonOracleRawParentTableName = string.Empty;
            selection.NonOracleRawColumnCaption = string.Empty;

            if (selection.Kind != SchemaExplorerSelectionKind.ColumnInfo || !selection.IsColumnInfoRow || selection.IsGroupRow
                || selectedDataRow?.Table == null || selectedDataRow.RowState == DataRowState.Deleted || selectedDataRow.RowState == DataRowState.Detached)
            {
                return false;
            }

            var columns = selectedDataRow.Table.Columns;

            foreach (var column in new[] { "SchemaNode", "SchemaDbo", "ObjectID", "SchemaType", "SchemaName", "Schema_Browser", "SqlServerMetadataObjectName", "NonOracleMetadataColumnName" })
            {
                if (!columns.Contains(column))
                {
                    return false;
                }
            }

            var database = Convert.ToString(selectedDataRow["SchemaNode"]);
            var schema = Convert.ToString(selectedDataRow["SchemaDbo"]);
            var objectId = Convert.ToString(selectedDataRow["ObjectID"]);
            var type = NormalizeGroupText(Convert.ToString(selectedDataRow["SchemaType"]));
            var parentView = Convert.ToString(selectedDataRow["SqlServerMetadataObjectName"]);
            var parentCaption = NormalizeGroupText(Convert.ToString(selectedDataRow["SchemaName"]));
            var caption = NormalizeGroupText(Convert.ToString(selectedDataRow["Schema_Browser"]));
            var rawName = Convert.ToString(selectedDataRow["NonOracleMetadataColumnName"]);

            if (string.IsNullOrWhiteSpace(database) || string.IsNullOrWhiteSpace(schema) || string.IsNullOrWhiteSpace(parentView)
                || string.IsNullOrWhiteSpace(rawName) || string.IsNullOrWhiteSpace(caption)
                || !int.TryParse(objectId, out var parsedObjectId) || parsedObjectId <= 0
                || !string.Equals(database, selection.SchemaNode, StringComparison.Ordinal)
                || !string.Equals(schema, selection.SchemaDbo, StringComparison.Ordinal)
                || !string.Equals(objectId, selection.ObjectId, StringComparison.Ordinal)
                || !string.Equals(type, selection.SchemaType, StringComparison.Ordinal)
                || !string.Equals(parentCaption, NormalizeGroupText(schema + "." + parentView), StringComparison.Ordinal)
                || !string.Equals(caption, selection.SchemaName, StringComparison.Ordinal))
            {
                return false;
            }

            selection.NonOracleRawColumnName = rawName;
            selection.HasQualifiedNonOracleColumnIdentity = true;

            return true;
        }

        private static string NormalizeGroupText(string value)
        {
            var text = value ?? string.Empty;
            var index = text.IndexOf(MyGlobal.Separator, StringComparison.Ordinal);

            return index >= 0 ? text.Substring(0, index) : text;
        }

        private static bool IsSupportedDatabase(DataSourceType sourceType)
        {
            return sourceType == DataSourceType.Oracle || sourceType == DataSourceType.PostgreSql || sourceType == DataSourceType.SqlServer || sourceType == DataSourceType.MySql;
        }
    }
}
