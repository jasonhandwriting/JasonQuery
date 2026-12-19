using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Metadata;
using System;

namespace JasonQuery.Core.SchemaExplorer.Selection
{
    //LR-S2c: compare semantic object identity, never UI row positions or selection origin.
    internal static class SchemaBrowserObjectIdentityPolicy
    {
        internal static bool IsSameObject(SchemaExplorerSelectionInfo left, SchemaExplorerSelectionInfo right)
        {
            if (!IsComparable(left) || !IsComparable(right) || left.SourceType != right.SourceType
                || !Same(left.SchemaType, right.SchemaType) || !Same(left.SchemaName, right.SchemaName)
                || !Same(left.SchemaNode, right.SchemaNode))
            {
                return false;
            }

            switch (left.SourceType)
            {
                case DataSourceType.Oracle:
                    {
                        if (IsTableOrView(left))
                        {
                            return Same(left.OracleSelectedOwner, right.OracleSelectedOwner);
                        }

                        return !Same(left.SchemaType, SchemaObjectNames.Packages) || Same(left.PackageSpecBody, right.PackageSpecBody);
                    }
                case DataSourceType.SqlServer:
                    {
                        return Same(left.SchemaDbo, right.SchemaDbo) && Same(left.ObjectId, right.ObjectId);
                    }
                case DataSourceType.MySql:
                    {
                        return !Same(left.SchemaType, SchemaObjectNames.Indexes)
                               || (Same(left.MySqlRawIndexTableName, right.MySqlRawIndexTableName) && Same(left.MySqlRawIndexName, right.MySqlRawIndexName));
                    }
                case DataSourceType.PostgreSql:
                    {
                        return true;
                    }
                default:
                    {
                        return false;
                    }
            }
        }

        private static bool IsComparable(SchemaExplorerSelectionInfo selection)
        {
            if (selection == null || !selection.CanDisplayObject || selection.IsColumnInfoRow
                || string.IsNullOrWhiteSpace(selection.SchemaType) || string.IsNullOrWhiteSpace(selection.SchemaName))
            {
                return false;
            }

            if (selection.SourceType == DataSourceType.Oracle)
            {
                if (IsTableOrView(selection))
                {
                    return selection.HasQualifiedOracleSelectedOwner && !string.IsNullOrWhiteSpace(selection.OracleSelectedOwner)
                           && Same(selection.SchemaNode, selection.OracleSelectedOwner);
                }

                return !Same(selection.SchemaType, SchemaObjectNames.Packages)
                       || Same(selection.PackageSpecBody, "Spec") || Same(selection.PackageSpecBody, "Body");
            }

            if (string.IsNullOrWhiteSpace(selection.SchemaNode))
            {
                return false;
            }

            if (selection.SourceType == DataSourceType.SqlServer && IsTableOrView(selection))
            {
                return !string.IsNullOrWhiteSpace(selection.SchemaDbo) && !string.IsNullOrWhiteSpace(selection.ObjectId);
            }

            if (selection.SourceType == DataSourceType.MySql && Same(selection.SchemaType, SchemaObjectNames.Indexes))
            {
                return !string.IsNullOrWhiteSpace(selection.MySqlRawIndexTableName) && !string.IsNullOrWhiteSpace(selection.MySqlRawIndexName);
            }

            return selection.SourceType == DataSourceType.PostgreSql || selection.SourceType == DataSourceType.MySql || selection.SourceType == DataSourceType.SqlServer;
        }

        private static bool IsTableOrView(SchemaExplorerSelectionInfo selection)
        {
            return Same(selection.SchemaType, SchemaObjectNames.Tables) || Same(selection.SchemaType, SchemaObjectNames.Views);
        }

        private static bool Same(string left, string right)
        {
            return string.Equals(left ?? string.Empty, right ?? string.Empty, StringComparison.Ordinal);
        }
    }
}
