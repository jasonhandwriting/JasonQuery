using JasonQuery.Core.Data;
using JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table;
using System.Text;

namespace JasonQuery.Core.Database.SqlBuilder.PostgreSql.CreateScript
{
    internal static class PostgreSqlTriggerCreateScriptSqlBuilder
    {
        public static string BuildTriggerDefinitionSql11(string schemaNode, string schemaName)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Trigger Function Creation Script (PostgreSQL version >= 11)");

            sbSql.AppendLine("SELECT s.Definition, s.IdentityArguments");
            sbSql.AppendLine("  FROM (SELECT PG_GET_FUNCTIONDEF(p.oid) AS Definition, pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("          FROM pg_proc p");
            sbSql.AppendLine("               JOIN pg_type t ON p.prorettype = t.oid");
            sbSql.AppendLine("               LEFT OUTER JOIN pg_namespace n ON n.oid = p.pronamespace");
            sbSql.AppendLine("         WHERE p.prokind = 'f'"); //Trigger functions use prokind f and return type trigger.
            sbSql.AppendLine("           AND n.nspname NOT IN ('pg_catalog', 'information_schema')");
            sbSql.AppendLine("           AND t.typname = 'trigger'"); //只抓傳回型別是 Trigger 的 Function
            sbSql.AppendLine("           AND p.pronargs = 0");
            sbSql.AppendLine($"           AND n.nspname = {schemaLiteral}");
            sbSql.Append($"           AND p.proname = {nameLiteral}) s");

            return sbSql.ToString();
        }

        public static string BuildTriggerDefinitionSql10(string schemaNode, string schemaName)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Trigger Function Creation Script (PostgreSQL version < 11)");

            sbSql.AppendLine("SELECT s.Definition, s.IdentityArguments");
            sbSql.AppendLine("  FROM (SELECT PG_GET_FUNCTIONDEF(p.oid) AS Definition, pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("          FROM pg_proc p");
            sbSql.AppendLine("               JOIN pg_type t ON p.prorettype = t.oid");
            sbSql.AppendLine("               LEFT OUTER JOIN pg_namespace n ON n.oid = p.pronamespace");
            sbSql.AppendLine("         WHERE NOT p.proisagg");  //不是 Aggregate Function
            sbSql.AppendLine("           AND n.nspname NOT IN ('pg_catalog', 'information_schema')");
            sbSql.AppendLine("           AND t.typname = 'trigger'");  //只抓傳回 Trigger 的 Function
            sbSql.AppendLine("           AND p.pronargs = 0");
            sbSql.AppendLine($"           AND n.nspname = {schemaLiteral}");
            sbSql.Append($"           AND p.proname = {nameLiteral}) s");

            return sbSql.ToString();
        }
    }
}
