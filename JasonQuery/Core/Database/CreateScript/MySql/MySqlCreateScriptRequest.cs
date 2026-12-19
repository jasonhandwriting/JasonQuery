using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.Database.Metadata;
using System;
using System.Text.RegularExpressions;

namespace JasonQuery.Core.Database.CreateScript.MySql
{
    internal sealed class MySqlCreateScriptRequest
    {
        public string SchemaType { get; private set; }

        public string SchemaNode { get; private set; } //DatabaseName

        public string SchemaName { get; private set; } //ObjectName, "IndexName on TableName"

        public string IndexName { get; private set; }

        public string BaseTableName { get; private set; }

        public bool HasExactIndexIdentity { get; private set; }

        public bool HasIndexVisibility { get; private set; }

        public bool HasIndexExpression { get; private set; }

        public bool SupportsExactIndexPreview { get; private set; }

        //For the Shared F7 path, never derive identity from the display caption.
        public static MySqlCreateScriptRequest CreateIndex(string database, string table, string index, string verifiedServerVersion)
        {
            var request = new MySqlCreateScriptRequest
            {
                SchemaType = SchemaObjectNames.Indexes,
                SchemaNode = database ?? string.Empty,
                SchemaName = (index ?? string.Empty) + " on " + (table ?? string.Empty),
                IndexName = index ?? string.Empty,
                BaseTableName = table ?? string.Empty,
                HasExactIndexIdentity = true
            };

            var match = Regex.Match(verifiedServerVersion ?? string.Empty, @"^\d+\.\d+\.\d+", RegexOptions.CultureInvariant);

            if (!match.Success || (verifiedServerVersion ?? string.Empty).IndexOf("MariaDB", StringComparison.OrdinalIgnoreCase) >= 0
                || !Version.TryParse(match.Value, out var version))
            {
                return request;
            }

            request.HasIndexVisibility = version.Major == 8;
            request.HasIndexExpression = version.Major == 8 && (version.Minor > 0 || version.Build >= 13);

            request.SupportsExactIndexPreview = (version.Major == 5 && (version.Minor == 6 || version.Minor == 7) || version.Major == 8)
                                                && !string.IsNullOrWhiteSpace(index)
                                                && !string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.MySql, index))
                                                && !string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(DataSourceType.MySql, database, string.Empty, table))
                                                && !string.Equals(index, "PRIMARY", StringComparison.OrdinalIgnoreCase);

            return request;
        }

        public bool IsIndexRequest
        {
            get
            {
                return SchemaObjectTypeHelper.Is(SchemaType, SchemaObjectNames.Indexes);
            }
        }

        public static MySqlCreateScriptRequest Create(string schemaType, string schemaNode, string schemaName)
        {
            var request = new MySqlCreateScriptRequest
            {
                SchemaType = schemaType ?? string.Empty,
                SchemaNode = schemaNode ?? string.Empty,
                SchemaName = schemaName ?? string.Empty,
                IndexName = string.Empty,
                BaseTableName = string.Empty
            };

            if (request.IsIndexRequest && !string.IsNullOrWhiteSpace(request.SchemaName))
            {
                var pos = request.SchemaName.IndexOf(" on ", StringComparison.OrdinalIgnoreCase);

                if (pos > 0)
                {
                    request.IndexName = request.SchemaName.Substring(0, pos).Trim();
                    request.BaseTableName = request.SchemaName.Substring(pos + 4).Trim();
                }
                else
                {
                    request.IndexName = request.SchemaName.Trim();
                }
            }

            return request;
        }
    }
}
