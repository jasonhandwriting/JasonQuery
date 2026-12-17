using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Module;
using System;
using System.Data;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.CreateScript.SqlServer
{
    internal static class SqlServerModuleCreateScriptAssembler
    {
        public static string Build(SqlServerCreateScriptRequest request, Func<string, DataTable> executeQuery, string objectType, string headerText)
        {
            if (request == null || executeQuery == null || !IsValidIdentifier(request.SchemaNode) || !IsValidIdentifier(request.SchemaDbo) || !IsValidIdentifier(request.SchemaName))
            {
                return string.Empty;
            }

            try
            {
                return BuildCore(request, executeQuery, objectType, headerText);
            }
            catch (InvalidCatalogIdentityException)
            {
                return string.Empty;
            }
        }

        private static string BuildCore(SqlServerCreateScriptRequest request, Func<string, DataTable> executeQuery, string objectType, string headerText)
        {
            var sql = SqlServerModuleCreateScriptSqlBuilder.BuildModuleDefinitionSql(request, objectType);
            var dtInfo = SqlServerCreateScriptExecutionHelper.ExecuteAndLog(sql, executeQuery);

            if (dtInfo == null || dtInfo.Rows.Count != 1 || !TryVerifyObjectId(request.ObjectID, dtInfo.Rows[0].GetSafeString("Object_ID"), out _))
            {
                return string.Empty;
            }

            var dr = dtInfo.Rows[0];
            var createDate = dr.GetSafeDateTimeText("Create_Date", request.DateTimeFormat);
            var modifyDate = dr.GetSafeDateTimeText("Modify_Date", request.DateTimeFormat);
            var definition = ReadCatalogName(dr, "Definition");

            if (string.IsNullOrWhiteSpace(definition)
                || !TryReadModuleSetting(dr, "Uses_Ansi_Nulls", out var ansiNulls)
                || !TryReadModuleSetting(dr, "Uses_Quoted_Identifier", out var quotedIdentifier))
            {
                return string.Empty;
            }

            var moduleName = ReadCatalogName(dr, "Name");

            if (string.IsNullOrEmpty(moduleName))
            {
                if (!string.Equals(request.SchemaName, request.SchemaNameWithoutSchemaDbo, StringComparison.Ordinal))
                {
                    return string.Empty;
                }

                moduleName = request.SchemaName;
            }
            else if (!string.Equals(moduleName, request.SchemaName, StringComparison.Ordinal)
                     && !string.Equals(moduleName, request.SchemaNameWithoutSchemaDbo, StringComparison.Ordinal))
            {
                return string.Empty;
            }

            var sb = new StringBuilder();

            sb.AppendLine($"-- {headerText}: {QuoteIdentifier(request.SchemaDbo)}.{QuoteIdentifier(moduleName)}");
            sb.AppendLine($"-- Created: {createDate}");
            sb.AppendLine($"-- Modified: {modifyDate}");
            sb.AppendLine();
            sb.AppendLine($"SET ANSI_NULLS {(ansiNulls ? "ON" : "OFF")}");
            sb.AppendLine("GO");
            sb.AppendLine();
            sb.AppendLine($"SET QUOTED_IDENTIFIER {(quotedIdentifier ? "ON" : "OFF")}");
            sb.AppendLine("GO");
            sb.AppendLine();

            //Catalog definition is a server-side module, not a client-side batch script.
            //Preserve its text exactly and append a separate client batch terminator.
            sb.Append(definition);
            sb.AppendLine();
            sb.Append("GO");

            return sb.ToString();
        }

        private static bool TryReadModuleSetting(DataRow row, string column, out bool enabled)
        {
            var value = ReadCatalogName(row, column);

            if (bool.TryParse(value, out enabled))
            {
                return true;
            }

            if (value == "1" || value == "0")
            {
                enabled = value == "1";
                return true;
            }

            return false;
        }
    }
}
