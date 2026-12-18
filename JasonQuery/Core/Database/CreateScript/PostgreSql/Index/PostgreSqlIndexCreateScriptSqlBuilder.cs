using JasonQuery.Core.Data;
using JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table;
using System.Text;

namespace JasonQuery.Core.Database.SqlBuilder.PostgreSql.CreateScript.Index
{
    internal static class PostgreSqlIndexCreateScriptSqlBuilder
    {
        public static string BuildIndexDefinitionSql(string schemaNode, string schemaName)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Index Create Script");

            sbSql.AppendLine("SELECT clsIndex.relname AS IndexName,");
            sbSql.AppendLine("       pg_get_indexdef(clsIndex.oid) AS IndexDefinition,");
            sbSql.AppendLine("       pg_get_userbyid(clsIndex.relowner) AS IndexOwner");
            sbSql.AppendLine("  FROM pg_class clsIndex");
            sbSql.AppendLine("       JOIN pg_namespace ns ON (ns.oid = clsIndex.relnamespace)");
            sbSql.AppendLine(" WHERE clsIndex.relkind = 'i'");
            sbSql.AppendLine($"   AND ns.nspname = {schemaLiteral}");
            sbSql.Append($"   AND clsIndex.relname = {nameLiteral}");

            return sbSql.ToString();
        }
    }
}
