using JasonQuery.Core.Config;
using JasonQuery.Core.Data.DataTables;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.Database.Metadata;
using System;
using System.Data;

namespace JasonQuery.Core.SchemaExplorer.Selection
{
    public static class SchemaExplorerSelectionResolver
    {
        public static SchemaExplorerSelectionInfo Resolve(SchemaExplorerSelectionResolveRequest request, ISchemaExplorerRowReader rowReader)
        {
            if (request == null)
            {
                return CreateInvalidSelection(DataSourceType.Oracle, -1);
            }

            if (request.IsExternalSelection)
            {
                return QualifyOracleOwnerIfRequested(request, ResolveExternalSelection(request), null);
            }

            if (rowReader == null)
            {
                return CreateInvalidSelection(request.SourceType, request.DisplayRowIndex);
            }

            if (request.DisplayRowIndex < 0)
            {
                return CreateInvalidSelection(request.SourceType, request.DisplayRowIndex);
            }

            if (rowReader.IsGroupRow(request.DisplayRowIndex))
            {
                return QualifyOracleOwnerIfRequested(request, ResolveGroupRow(request, rowReader), rowReader);
            }

            return QualifyOracleOwnerIfRequested(request, ResolveDataRow(request, rowReader), rowReader);
        }

        private static SchemaExplorerSelectionInfo QualifyOracleOwnerIfRequested(SchemaExplorerSelectionResolveRequest request, SchemaExplorerSelectionInfo selection, ISchemaExplorerRowReader rowReader)
        {
            if (request.SourceType != DataSourceType.Oracle || !request.RequireOracleOwnerIdentity || selection == null || !selection.CanDisplayObject)
            {
                return selection;
            }

            //G1 currently supplies authoritative row OWNER only for Tables and Views.
            //Keep legacy behavior for other object types; B3 will not accept unqualified DDL targets.
            if (!SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Tables) && !SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Views))
            {
                return selection;
            }

            var verifiedUser = request.OracleVerifiedSessionUser;
            var metadataOwner = request.IsExternalSelection ? request.OracleMetadataOwner : ResolveOracleMetadataOwnerFromRow(request, selection, rowReader);

            //Never infer OWNER from the connection form, CURRENT_SCHEMA, row caption or an uppercase transformation. Reject unknown or different identities.
            if (string.IsNullOrWhiteSpace(verifiedUser) || string.IsNullOrWhiteSpace(metadataOwner) || !string.Equals(verifiedUser, metadataOwner, StringComparison.Ordinal))
            {
                selection.Kind = SchemaExplorerSelectionKind.Invalid;
                selection.SchemaNode = string.Empty;
                selection.OracleSelectedOwner = string.Empty;
                selection.HasQualifiedOracleSelectedOwner = false;

                return selection;
            }

            selection.OracleSelectedOwner = metadataOwner;
            selection.HasQualifiedOracleSelectedOwner = true;
            selection.SchemaNode = metadataOwner;

            return selection;
        }

        private static string ResolveOracleMetadataOwnerFromRow(SchemaExplorerSelectionResolveRequest request, SchemaExplorerSelectionInfo selection, ISchemaExplorerRowReader rowReader)
        {
            if (rowReader == null || selection == null)
            {
                return string.Empty;
            }

            if (!selection.IsGroupRow)
            {
                //Read from the selected DataRow, not a caller-supplied or displayed name.
                return GetSafeString(rowReader.GetDataRow(request.DisplayRowIndex), "OracleMetadataOwner");
            }

            //A C1 group is not a DataRow. Scan all matching metadata rows and reject zero, missing, or conflicting OWNER values (never pick the first match).
            var table = rowReader.GetSchemaDataTable();

            if (table == null || !table.Columns.Contains("OracleMetadataOwner") || !table.Columns.Contains("SchemaName") || !table.Columns.Contains("SchemaType"))
            {
                return string.Empty;
            }

            string exactOwner = null;
            var matches = 0;

            foreach (DataRow row in table.Rows)
            {
                if (!string.Equals(NormalizeBeforeSeparator(GetSafeString(row, "SchemaType")), selection.SchemaType, StringComparison.Ordinal)
                    || !string.Equals(NormalizeBeforeSeparator(GetSafeString(row, "SchemaName")), selection.SchemaName, StringComparison.Ordinal))
                {
                    continue;
                }

                var candidate = GetSafeString(row, "OracleMetadataOwner");

                if (string.IsNullOrWhiteSpace(candidate) || (exactOwner != null && !string.Equals(exactOwner, candidate, StringComparison.Ordinal)))
                {
                    return string.Empty;
                }

                exactOwner = candidate;
                matches++;
            }

            return matches > 0 ? exactOwner : string.Empty;
        }

        private static SchemaExplorerSelectionInfo ResolveExternalSelection(SchemaExplorerSelectionResolveRequest request)
        {
            var selection = new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.ExternalObject,
                SourceType = request.SourceType,
                DisplayRowIndex = request.DisplayRowIndex,
                IsGroupRow = false,
                GroupLevel = -1,
                SchemaNode = request.CurrentSchemaNode ?? string.Empty,
                SchemaType = request.CurrentSchemaType ?? string.Empty,
                SchemaName = request.CurrentSchemaName ?? string.Empty,
                SchemaDbo = request.CurrentSchemaDbo ?? string.Empty,
                ObjectId = request.CurrentObjectId ?? string.Empty
            };

            NormalizeSelection(selection);

            if (string.IsNullOrWhiteSpace(selection.SchemaType) || string.IsNullOrWhiteSpace(selection.SchemaName))
            {
                selection.Kind = SchemaExplorerSelectionKind.Invalid;
            }

            return selection;
        }

        private static SchemaExplorerSelectionInfo ResolveGroupRow(SchemaExplorerSelectionResolveRequest request, ISchemaExplorerRowReader rowReader)
        {
            var groupLevel = rowReader.GetGroupLevel(request.DisplayRowIndex);

            var selection = new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.GroupNode,
                SourceType = request.SourceType,
                DisplayRowIndex = request.DisplayRowIndex,
                IsGroupRow = true,
                GroupLevel = groupLevel
            };

            if (!SchemaExplorerGroupLevelPolicy.IsObjectGroupLevel(request.SourceType, groupLevel))
            {
                return selection;
            }

            var schemaName = rowReader.GetGroupedText(request.DisplayRowIndex);
            var schemaType = rowReader.GetSchemaTypeFromGroupStartIndex(request.DisplayRowIndex);
            var schemaTypeGroupLevel = SchemaExplorerGroupLevelPolicy.GetSchemaTypeGroupLevel(request.SourceType);
            var schemaType2 = rowReader.FindPreviousGroupText(request.DisplayRowIndex, schemaTypeGroupLevel);
            var schemaDataTable = rowReader.GetSchemaDataTable();

            //MY-IDX: the display caption can contain " on " in either raw identifier.
            //Only the current parent scope and a unique raw catalog row can identify an Index.
            if (request.SourceType == DataSourceType.MySql
                && (SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType), SchemaObjectNames.Indexes)
                    || SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType2), SchemaObjectNames.Indexes)))
            {
                selection.SchemaType = SchemaObjectNames.Indexes;
                selection.SchemaName = schemaName;
                selection.Kind = SchemaExplorerSelectionKind.Invalid;

                var indexScope = rowReader.FindPreviousGroupText(request.DisplayRowIndex, schemaTypeGroupLevel - 1);

                if (groupLevel == SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(request.SourceType)
                    && SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType2), SchemaObjectNames.Indexes))
                {
                    TryQualifyMySqlIndex(schemaDataTable, indexScope, schemaName, selection);
                }

                return selection;
            }

            //A Procedure caption contains its overload signature. Resolve only the exact parent and catalog row.
            if (request.SourceType == DataSourceType.PostgreSql && (SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType), SchemaObjectNames.Procedures) || SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType2), SchemaObjectNames.Procedures)))
            {
                selection.SchemaType = SchemaObjectNames.Procedures;
                selection.SchemaName = schemaName;
                selection.Kind = SchemaExplorerSelectionKind.Invalid;

                var procedureScope = rowReader.FindPreviousGroupText(request.DisplayRowIndex, schemaTypeGroupLevel - 1);

                if (groupLevel == SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(request.SourceType) && SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType2), SchemaObjectNames.Procedures))
                {
                    TryQualifyPostgreSqlProcedure(schemaDataTable, procedureScope, schemaName, selection);
                }

                return selection;
            }

            //PostgreSQL Index groups use the exact parent type, scope and raw catalog name.
            //Never let the generic first-row lookup or caption normalization pick another Index.
            if (request.SourceType == DataSourceType.PostgreSql
                && (SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType), SchemaObjectNames.Indexes)
                    || SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType2), SchemaObjectNames.Indexes)))
            {
                selection.SchemaType = SchemaObjectNames.Indexes;
                selection.SchemaName = schemaName;
                selection.Kind = SchemaExplorerSelectionKind.Invalid;

                var indexScope = rowReader.FindPreviousGroupText(request.DisplayRowIndex, schemaTypeGroupLevel - 1);

                if (groupLevel == SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(request.SourceType)
                    && SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(schemaType2), SchemaObjectNames.Indexes)
                    && HasExactPostgreSqlIndex(schemaDataTable, indexScope, schemaName))
                {
                    selection.SchemaNode = indexScope;
                    selection.Kind = SchemaExplorerSelectionKind.SchemaObject;
                }

                return selection;
            }

            schemaType = ResolveSchemaType(schemaDataTable, schemaType, schemaType2, schemaName);

            selection.Kind = SchemaExplorerSelectionKind.SchemaObject;
            selection.SchemaType = schemaType;
            selection.SchemaName = schemaName;

            //Provider scope is the parent group (level 1), not the first matching DataRow.
            var parentScope = rowReader.FindPreviousGroupText(request.DisplayRowIndex, schemaTypeGroupLevel - 1);

            FillDatabaseSpecificInfoForGroupRow(selection, schemaDataTable, parentScope, request.RequireExactNonOracleViewScope);

            NormalizeSelection(selection);

            if (string.IsNullOrWhiteSpace(selection.SchemaName))
            {
                selection.Kind = SchemaExplorerSelectionKind.Invalid;
                return selection;
            }

            return selection;
        }

        private static SchemaExplorerSelectionInfo ResolveDataRow(SchemaExplorerSelectionResolveRequest request, ISchemaExplorerRowReader rowReader)
        {
            var row = rowReader.GetDataRow(request.DisplayRowIndex);

            var selection = new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.SchemaObject,
                SourceType = request.SourceType,
                DisplayRowIndex = request.DisplayRowIndex,
                IsGroupRow = false,
                GroupLevel = -1
            };

            if (row == null)
            {
                selection.Kind = SchemaExplorerSelectionKind.Invalid;
                return selection;
            }

            FillSelectionFromDataRow(selection, row);

            if (request.SourceType == DataSourceType.MySql && SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(selection.SchemaType), SchemaObjectNames.Indexes))
            {
                selection.SchemaType = SchemaObjectNames.Indexes;
                selection.SchemaName = GetSafeString(row, "SchemaName");

                var indexScope = selection.SchemaNode;

                selection.Kind = SchemaExplorerSelectionKind.Invalid;
                selection.SchemaNode = string.Empty;

                if (!request.IsShowColumnInfo)
                {
                    TryQualifyMySqlIndex(rowReader.GetSchemaDataTable(), indexScope, selection.SchemaName, selection);
                }

                return selection;
            }

            if (request.SourceType == DataSourceType.PostgreSql && SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(selection.SchemaType), SchemaObjectNames.Procedures))
            {
                selection.SchemaType = SchemaObjectNames.Procedures;
                selection.SchemaName = GetSafeString(row, "SchemaName");
                selection.Kind = SchemaExplorerSelectionKind.Invalid;

                var procedureScope = selection.SchemaNode;

                selection.SchemaNode = string.Empty;

                if (!request.IsShowColumnInfo)
                {
                    TryQualifyPostgreSqlProcedure(rowReader.GetSchemaDataTable(), procedureScope, selection.SchemaName, selection);
                }

                return selection;
            }

            if (request.SourceType == DataSourceType.PostgreSql && SchemaObjectTypeHelper.Is(NormalizeBeforeSeparator(selection.SchemaType), SchemaObjectNames.Indexes))
            {
                selection.SchemaType = SchemaObjectNames.Indexes;
                selection.SchemaName = GetSafeString(row, "SchemaName");

                //Indexes have no column rows. Only an ungrouped object row can be selected directly.
                if (request.IsShowColumnInfo || !HasExactPostgreSqlIndex(rowReader.GetSchemaDataTable(), selection.SchemaNode, selection.SchemaName))
                {
                    selection.Kind = SchemaExplorerSelectionKind.Invalid;
                    selection.SchemaNode = string.Empty;
                }

                return selection;
            }

            NormalizeSelection(selection);

            if (string.IsNullOrWhiteSpace(selection.SchemaName))
            {
                selection.Kind = SchemaExplorerSelectionKind.Invalid;
                return selection;
            }

            if (request.IsShowColumnInfo)
            {
                selection.Kind = SchemaExplorerSelectionKind.ColumnInfo;
                selection.IsColumnInfoRow = true;
                return selection;
            }

            return selection;
        }

        private static void TryQualifyMySqlIndex(DataTable metadata, string scope, string caption, SchemaExplorerSelectionInfo selection)
        {
            if (metadata == null || string.IsNullOrWhiteSpace(scope) || string.IsNullOrWhiteSpace(caption)
                || scope.IndexOf(MyGlobal.Separator, StringComparison.Ordinal) >= 0 || caption.IndexOf(MyGlobal.Separator, StringComparison.Ordinal) >= 0)
            {
                return;
            }

            foreach (var column in new[] { "SchemaNode", "SchemaType", "SchemaName", "MySqlMetadataIndexTableName", "MySqlMetadataIndexName" })
            {
                if (!metadata.Columns.Contains(column))
                {
                    return;
                }
            }

            DataRow match = null;

            foreach (DataRow row in metadata.Rows)
            {
                if (row.RowState == DataRowState.Deleted
                    || !string.Equals(Convert.ToString(row["SchemaNode"]), scope, StringComparison.Ordinal)
                    || !string.Equals(NormalizeBeforeSeparator(Convert.ToString(row["SchemaType"])), SchemaObjectNames.Indexes, StringComparison.Ordinal)
                    || !string.Equals(Convert.ToString(row["SchemaName"]), caption, StringComparison.Ordinal))
                {
                    continue;
                }

                if (match != null)
                {
                    return;
                }

                match = row;
            }

            if (match == null)
            {
                return;
            }

            var table = Convert.ToString(match["MySqlMetadataIndexTableName"]);
            var index = Convert.ToString(match["MySqlMetadataIndexName"]);

            if (string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.MySql, scope, string.Empty, table))
                || string.IsNullOrWhiteSpace(index) || string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.MySql, index))
                || !string.Equals(caption, index + " on " + table, StringComparison.Ordinal)
                || string.Equals(index, "PRIMARY", StringComparison.OrdinalIgnoreCase))
            {
                return;
            }

            selection.SchemaNode = scope;
            selection.MySqlRawIndexTableName = table;
            selection.MySqlRawIndexName = index;
            selection.Kind = SchemaExplorerSelectionKind.SchemaObject;
        }

        private static void TryQualifyPostgreSqlProcedure(DataTable metadata, string scope, string caption, SchemaExplorerSelectionInfo selection)
        {
            if (metadata == null || string.IsNullOrEmpty(scope) || string.IsNullOrEmpty(caption) || caption.IndexOf(MyGlobal.Separator, StringComparison.Ordinal) >= 0 || scope.IndexOf(MyGlobal.Separator, StringComparison.Ordinal) >= 0)
            {
                return;
            }

            foreach (var column in new[] { "SchemaNode", "SchemaType", "SchemaName", "PostgreSqlMetadataProcedureName", "PostgreSqlMetadataProcedureIdentityArguments" })
            {
                if (!metadata.Columns.Contains(column))
                {
                    return;
                }
            }

            DataRow match = null;

            foreach (DataRow row in metadata.Rows)
            {
                if (row.RowState == DataRowState.Deleted || !string.Equals(GetSafeString(row, "SchemaNode"), scope, StringComparison.Ordinal) || !string.Equals(NormalizeBeforeSeparator(GetSafeString(row, "SchemaType")), SchemaObjectNames.Procedures, StringComparison.Ordinal) || !string.Equals(GetSafeString(row, "SchemaName"), caption, StringComparison.Ordinal))
                {
                    continue;
                }

                if (match != null)
                {
                    return; //Ambiguous catalog identity; never choose the first match.
                }

                match = row;
            }

            if (match == null || match.IsNull("PostgreSqlMetadataProcedureIdentityArguments"))
            {
                return;
            }

            var rawName = GetSafeString(match, "PostgreSqlMetadataProcedureName");
            var arguments = GetSafeString(match, "PostgreSqlMetadataProcedureIdentityArguments");

            if (string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.PostgreSql, scope, string.Empty, rawName)) || arguments.IndexOfAny(new[] { '\r', '\n', '\0' }) >= 0 || !string.Equals(caption, rawName + "(" + arguments + ")", StringComparison.Ordinal))
            {
                return;
            }

            selection.SchemaNode = scope;
            selection.CopyPasteScope = scope;
            selection.CopyPasteRawName = rawName;
            selection.Kind = SchemaExplorerSelectionKind.SchemaObject;
        }

        private static bool HasExactPostgreSqlIndex(DataTable metadata, string scope, string name)
        {
            if (metadata == null || !metadata.Columns.Contains("SchemaNode") || !metadata.Columns.Contains("SchemaType") || !metadata.Columns.Contains("SchemaName")
                || !IsSupportedPostgreSqlIndexIdentity(scope, name))
            {
                return false;
            }

            var found = false;

            foreach (DataRow row in metadata.Rows)
            {
                if (!string.Equals(GetSafeString(row, "SchemaNode"), scope, StringComparison.Ordinal)
                    || !string.Equals(NormalizeBeforeSeparator(GetSafeString(row, "SchemaType")), SchemaObjectNames.Indexes, StringComparison.Ordinal)
                    || !string.Equals(GetSafeString(row, "SchemaName"), name, StringComparison.Ordinal))
                {
                    continue;
                }

                if (found)
                {
                    return false;
                }

                found = true;
            }

            return found;
        }

        private static bool IsSupportedPostgreSqlIndexIdentity(string scope, string name)
        {
            //The legacy caption separator is ambiguous for object navigation. Refuse instead of truncating.
            return !string.IsNullOrEmpty(name) && name.IndexOf(MyGlobal.Separator, StringComparison.Ordinal) < 0
                   && !string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.PostgreSql, scope, string.Empty, name));
        }

        private static string ResolveSchemaType(DataTable schemaDataTable, string schemaType, string schemaType2, string schemaName)
        {
            schemaType = schemaType ?? string.Empty;
            schemaType2 = schemaType2 ?? string.Empty;
            schemaName = schemaName ?? string.Empty;

            if (string.Equals(schemaType, schemaType2, StringComparison.Ordinal) || string.IsNullOrEmpty(schemaType2))
            {
                return schemaType;
            }

            if (schemaDataTable == null || schemaDataTable.Rows.Count == 0)
            {
                return schemaType;
            }

            var tempSchemaObject1 = DataTableSearchHelper.FindValueFromDataTable
            (
                schemaDataTable,
                "SchemaObject",
                ("SchemaType", schemaType),
                ("SchemaName", schemaName)
            );

            var tempSchemaObject2 = DataTableSearchHelper.FindValueFromDataTable
            (
                schemaDataTable,
                "SchemaObject",
                ("SchemaType", schemaType2),
                ("SchemaName", schemaName)
            );

            if (string.IsNullOrEmpty(tempSchemaObject1) && !string.IsNullOrEmpty(tempSchemaObject2))
            {
                return schemaType2;
            }

            return schemaType;
        }

        private static void FillDatabaseSpecificInfoForGroupRow(SchemaExplorerSelectionInfo selection, DataTable schemaDataTable, string parentScope, bool requireExactNonOracleViewScope)
        {
            selection.SqlServerRawObjectName = string.Empty;
            selection.HasQualifiedSqlServerObjectIdentity = false;

            //Group captions can include a count after MyGlobal.Separator. Resolve the type before choosing the identity policy.
            var normalizedSchemaType = NormalizeBeforeSeparator(selection.SchemaType);
            var requiresExactScope = (selection.SourceType == DataSourceType.PostgreSql || selection.SourceType == DataSourceType.SqlServer || selection.SourceType == DataSourceType.MySql) && (SchemaObjectTypeHelper.Is(normalizedSchemaType, SchemaObjectNames.Tables) || (requireExactNonOracleViewScope && SchemaObjectTypeHelper.Is(normalizedSchemaType, SchemaObjectNames.Views)));

            if (schemaDataTable == null || schemaDataTable.Rows.Count == 0)
            {
                if (requiresExactScope)
                {
                    selection.Kind = SchemaExplorerSelectionKind.Invalid;
                    selection.SchemaNode = string.Empty;
                }

                return;
            }

            //F7-U2-A / LR-S2c: Table and View groups need an exact database/schema parent.
            //Do not use the generic case-insensitive first-row lookup for a DDL target.
            if (requiresExactScope)
            {
                selection.SchemaNode = string.Empty;

                if (string.IsNullOrWhiteSpace(parentScope))
                {
                    selection.Kind = SchemaExplorerSelectionKind.Invalid;
                    return;
                }

                var normalizedSchemaName = NormalizeBeforeSeparator(selection.SchemaName);

                if (string.IsNullOrWhiteSpace(normalizedSchemaName))
                {
                    selection.Kind = SchemaExplorerSelectionKind.Invalid;
                    return;
                }

                var found = false;
                var exactSchema = string.Empty;
                var exactObjectId = string.Empty;
                string exactRawName = null;
                var rawIdentityComplete = true;
                DataRow first = null;

                foreach (DataRow row in schemaDataTable.Rows)
                {
                    if (!string.Equals(NormalizeBeforeSeparator(GetSafeString(row, "SchemaType")), normalizedSchemaType, StringComparison.Ordinal) || !string.Equals(NormalizeBeforeSeparator(GetSafeString(row, "SchemaName")), normalizedSchemaName, StringComparison.Ordinal) || !string.Equals(GetSafeString(row, "SchemaNode"), parentScope, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (selection.SourceType == DataSourceType.SqlServer)
                    {
                        var candidateSchema = GetSafeString(row, "SchemaDbo");
                        var candidateObjectId = GetSafeString(row, "ObjectID");

                        if (string.IsNullOrWhiteSpace(candidateSchema) || string.IsNullOrWhiteSpace(candidateObjectId) || (found && (!string.Equals(exactSchema, candidateSchema, StringComparison.Ordinal) || !string.Equals(exactObjectId, candidateObjectId, StringComparison.Ordinal))))
                        {
                            selection.Kind = SchemaExplorerSelectionKind.Invalid;
                            return;
                        }

                        var candidateRawName = GetSafeString(row, "SqlServerMetadataObjectName");

                        if (string.IsNullOrWhiteSpace(candidateRawName))
                        {
                            rawIdentityComplete = false;
                        }
                        else if (exactRawName != null && !string.Equals(exactRawName, candidateRawName, StringComparison.Ordinal))
                        {
                            selection.Kind = SchemaExplorerSelectionKind.Invalid;
                            return;
                        }
                        else
                        {
                            exactRawName = candidateRawName;
                        }

                        exactSchema = candidateSchema;
                        exactObjectId = candidateObjectId;
                    }

                    if (!found)
                    {
                        first = row;
                    }

                    found = true;
                }

                if (!found)
                {
                    selection.Kind = SchemaExplorerSelectionKind.Invalid;
                    return;
                }

                selection.SchemaNode = parentScope;

                if (selection.SourceType == DataSourceType.SqlServer)
                {
                    selection.SchemaDbo = exactSchema;
                    selection.ObjectId = exactObjectId;
                    selection.CreateDate = GetSafeString(first, "CreateDate");
                    selection.ModifyDate = GetSafeString(first, "ModifyDate");

                    if (rawIdentityComplete && !string.IsNullOrWhiteSpace(exactRawName)
                        && string.Equals(NormalizeBeforeSeparator(exactSchema + "." + exactRawName), normalizedSchemaName, StringComparison.Ordinal)
                        && int.TryParse(exactObjectId, out var objectId) && objectId > 0)
                    {
                        selection.SqlServerRawObjectName = exactRawName;
                        selection.HasQualifiedSqlServerObjectIdentity = true;
                    }
                }

                return;
            }

            //Retain existing other-object display behavior; Oracle owner qualification is separate.
            switch (selection.SourceType)
            {
                case DataSourceType.PostgreSql:
                case DataSourceType.MySql:
                    {
                        selection.SchemaNode = DataTableSearchHelper.FindValueFromDataTable
                        (
                            schemaDataTable,
                            "SchemaNode",
                            ("SchemaType", selection.SchemaType),
                            ("SchemaName", selection.SchemaName)
                        );

                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        var row = DataTableSearchHelper.FindDataTableFirstRow
                        (
                            schemaDataTable,
                            ("SchemaType", selection.SchemaType),
                            ("SchemaName", selection.SchemaName)
                        );

                        if (row == null)
                        {
                            return;
                        }

                        selection.SchemaNode = GetSafeString(row, "SchemaNode");
                        selection.SchemaDbo = GetSafeString(row, "SchemaDbo");
                        selection.ObjectId = GetSafeString(row, "ObjectID");
                        selection.CreateDate = GetSafeString(row, "CreateDate");
                        selection.ModifyDate = GetSafeString(row, "ModifyDate");

                        break;
                    }
            }
        }

        private static void FillSelectionFromDataRow(SchemaExplorerSelectionInfo selection, DataRow row)
        {
            selection.SqlServerRawObjectName = string.Empty;
            selection.HasQualifiedSqlServerObjectIdentity = false;

            switch (selection.SourceType)
            {
                case DataSourceType.Oracle:
                    {
                        selection.SchemaType = GetSafeString(row, "SchemaType");
                        selection.SchemaName = GetSafeString(row, "Schema_Browser");
                        break;
                    }
                case DataSourceType.PostgreSql:
                case DataSourceType.MySql:
                    {
                        selection.SchemaNode = GetSafeString(row, "SchemaNode");
                        selection.SchemaType = GetSafeString(row, "SchemaType");
                        selection.SchemaName = GetSafeString(row, "Schema_Browser");
                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        selection.SchemaNode = GetSafeString(row, "SchemaNode");
                        selection.SchemaType = GetSafeString(row, "SchemaType");
                        selection.SchemaName = GetSafeString(row, "Schema_Browser");
                        selection.SchemaDbo = GetSafeString(row, "SchemaDbo");
                        selection.ObjectId = GetSafeString(row, "ObjectID");
                        selection.CreateDate = GetSafeString(row, "CreateDate");
                        selection.ModifyDate = GetSafeString(row, "ModifyDate");

                        var rawName = GetSafeString(row, "SqlServerMetadataObjectName");
                        var rawType = NormalizeBeforeSeparator(selection.SchemaType);

                        if ((SchemaObjectTypeHelper.Is(rawType, SchemaObjectNames.Tables) || SchemaObjectTypeHelper.Is(rawType, SchemaObjectNames.Views))
                            && !string.IsNullOrWhiteSpace(selection.SchemaNode) && !string.IsNullOrWhiteSpace(selection.SchemaDbo)
                            && !string.IsNullOrWhiteSpace(rawName) && int.TryParse(selection.ObjectId, out var objectId) && objectId > 0
                            && string.Equals(NormalizeBeforeSeparator(selection.SchemaDbo + "." + rawName), NormalizeBeforeSeparator(selection.SchemaName), StringComparison.Ordinal))
                        {
                            selection.SqlServerRawObjectName = rawName;
                            selection.HasQualifiedSqlServerObjectIdentity = true;
                        }

                        break;
                    }
            }
        }

        private static void NormalizeSelection(SchemaExplorerSelectionInfo selection)
        {
            if (selection == null)
            {
                return;
            }

            selection.SchemaType = NormalizeBeforeSeparator(selection.SchemaType);

            var schemaName = selection.SchemaName ?? string.Empty;

            if (selection.SourceType == DataSourceType.PostgreSql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Indexes))
            {
                if (!IsSupportedPostgreSqlIndexIdentity(selection.SchemaNode, schemaName))
                {
                    selection.Kind = SchemaExplorerSelectionKind.Invalid;
                    selection.SchemaNode = string.Empty;
                }

                return;
            }

            if (selection.SourceType == DataSourceType.PostgreSql && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Procedures))
            {
                if (string.IsNullOrWhiteSpace(selection.SchemaNode) || schemaName.IndexOf(MyGlobal.Separator, StringComparison.Ordinal) >= 0 || !schemaName.EndsWith(")", StringComparison.Ordinal))
                {
                    selection.Kind = SchemaExplorerSelectionKind.Invalid;
                    selection.SchemaNode = string.Empty;
                }

                return;
            }

            var separatorIndex = schemaName.IndexOf(MyGlobal.Separator, StringComparison.Ordinal);

            if (separatorIndex >= 0)
            {
                if (selection.SourceType == DataSourceType.Oracle && SchemaObjectTypeHelper.Is(selection.SchemaType, SchemaObjectNames.Packages))
                {
                    selection.PackageSpecBody = schemaName.EndsWith("(Spec)", StringComparison.Ordinal) ? "Spec" : "Body";
                }

                schemaName = schemaName.Substring(0, separatorIndex);
            }

            selection.SchemaName = schemaName;
        }

        private static string NormalizeBeforeSeparator(string value)
        {
            value = value ?? string.Empty;

            var separatorIndex = value.IndexOf(MyGlobal.Separator, StringComparison.Ordinal);

            return separatorIndex >= 0 ? value.Substring(0, separatorIndex) : value;
        }

        private static string GetSafeString(DataRow row, string columnName)
        {
            if (row == null || row.Table == null || string.IsNullOrWhiteSpace(columnName))
            {
                return string.Empty;
            }

            if (!row.Table.Columns.Contains(columnName))
            {
                return string.Empty;
            }

            return row[columnName] == DBNull.Value ? string.Empty : Convert.ToString(row[columnName]);
        }

        private static SchemaExplorerSelectionInfo CreateInvalidSelection(DataSourceType sourceType, int displayRowIndex)
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.Invalid,
                SourceType = sourceType,
                DisplayRowIndex = displayRowIndex
            };
        }
    }
}
