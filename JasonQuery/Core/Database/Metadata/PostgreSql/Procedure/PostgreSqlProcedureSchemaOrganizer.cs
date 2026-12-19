using System;
using System.Collections.Generic;
using System.Data;

namespace JasonQuery.Core.Database.Metadata.PostgreSql.Procedure
{
    internal static class PostgreSqlProcedureSchemaOrganizer
    {
        public static void Organize(DataTable source, DataTable target, string dbConnectionName)
        {
            var counts = new Dictionary<string, int>(StringComparer.Ordinal);

            //Every overload is a separate object. Empty arguments are valid, but NULL is not.
            foreach (DataRow row in source.Rows)
            {
                var schemaName = Convert.ToString(row["DbName"]);
                var procedureName = Convert.ToString(row["ProcedureName"]);

                if (string.IsNullOrEmpty(schemaName) || string.IsNullOrEmpty(procedureName) || row.IsNull("IdentityArguments"))
                {
                    throw new InvalidOperationException("PostgreSQL Procedure metadata has an incomplete identity.");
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
                    var procedureName = Convert.ToString(sourceRow["ProcedureName"]);
                    var arguments = Convert.ToString(sourceRow["IdentityArguments"]);
                    var row = target.NewRow();

                    row["SchemaObject"] = dbConnectionName;
                    row["SchemaNode"] = schemaName;
                    row["SchemaType"] = SchemaTypeTextBuilder.Build(SchemaObjectNames.Procedures, counts[schemaName]);
                    row["SchemaName"] = procedureName + "(" + arguments + ")";
                    row["PostgreSqlMetadataProcedureName"] = procedureName;
                    row["PostgreSqlMetadataProcedureIdentityArguments"] = arguments;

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
