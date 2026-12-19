using System;
using System.Collections.Generic;
using System.Data;

namespace JasonQuery.Core.Database.Metadata.PostgreSql.Index
{
    internal static class PostgreSqlIndexSchemaOrganizer
    {
        public static void Organize(DataTable source, DataTable target, string dbConnectionName)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);

            //Count by exact catalog schema, not by a case-insensitive display name.
            foreach (DataRow row in source.Rows)
            {
                var schemaName = Convert.ToString(row["DbName"]);
                var indexName = Convert.ToString(row["IndexName"]);

                if (string.IsNullOrEmpty(schemaName) || string.IsNullOrEmpty(indexName))
                {
                    throw new InvalidOperationException("PostgreSQL Index metadata has an empty identity.");
                }

                counts.TryGetValue(schemaName, out var count);
                counts[schemaName] = count + 1;
            }

            target.BeginLoadData();

            try
            {
                foreach (DataRow sourceRow in source.Rows)
                {
                    var schemaName = Convert.ToString(sourceRow["DbName"]);
                    var row = target.NewRow();

                    row["SchemaObject"] = dbConnectionName;
                    row["SchemaNode"] = schemaName;
                    row["SchemaType"] = SchemaTypeTextBuilder.Build(SchemaObjectNames.Indexes, counts[schemaName]);
                    row["SchemaName"] = Convert.ToString(sourceRow["IndexName"]);

                    target.Rows.Add(row);
                }
            }
            finally
            {
                target.EndLoadData();
            }
        }
    }
}
