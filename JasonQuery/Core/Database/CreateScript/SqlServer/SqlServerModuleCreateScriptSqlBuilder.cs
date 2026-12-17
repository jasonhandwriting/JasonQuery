using JasonQuery.Core.Data;
using JasonQuery.Core.Database.CreateScript.SqlServer;
using System;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Module
{
    internal static class SqlServerModuleCreateScriptSqlBuilder
    {
        public static string BuildModuleDefinitionSql(SqlServerCreateScriptRequest request, string objectType)
        {
            var sb = new StringBuilder();

            SqlTraceHelper.AppendHeader(sb, $"---Get Module({objectType}) Definition");

            sb.AppendLine("SELECT m.Definition, m.Uses_Ansi_Nulls, m.Uses_Quoted_Identifier, o.*");
            sb.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.All_Objects o");
            sb.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.All_Sql_Modules m ON o.Object_ID = m.Object_ID");
            sb.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas s ON o.Schema_ID = s.Schema_ID");

            if (string.Equals(objectType, "P", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine(" WHERE o.Type IN ('P', 'RF', 'PC', 'X')");
            }
            else if (string.Equals(objectType, "FN", StringComparison.OrdinalIgnoreCase))
            {
                sb.AppendLine(" WHERE o.Type IN ('FN', 'IF', 'TF')");
            }
            else
            {
                sb.AppendLine($" WHERE o.Type = {UnicodeLiteral(objectType)}");
            }

            sb.AppendLine($"   AND s.Name = {UnicodeLiteral(request.SchemaDbo)}");

            if (request.ExcludeNativeDatabase)
            {
                sb.AppendLine("   AND o.Is_Ms_Shipped <> 1");
            }

            if (!string.IsNullOrEmpty(request.ObjectID))
            {
                sb.AppendLine($"   AND o.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            }

            if (!string.Equals(request.SchemaName, request.SchemaNameWithoutSchemaDbo, StringComparison.Ordinal))
            {
                sb.AppendLine($"   AND (o.Name = {UnicodeLiteral(request.SchemaName)} OR o.Name = {UnicodeLiteral(request.SchemaNameWithoutSchemaDbo)});");
            }
            else
            {
                sb.AppendLine($"   AND o.Name = {UnicodeLiteral(request.SchemaNameWithoutSchemaDbo)};");
            }

            return sb.ToString();
        }
    }
}
