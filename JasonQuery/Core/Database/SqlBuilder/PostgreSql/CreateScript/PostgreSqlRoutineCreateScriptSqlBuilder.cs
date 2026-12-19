using JasonQuery.Core.Data;
using JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table;
using System.Text;

namespace JasonQuery.Core.Database.SqlBuilder.PostgreSql.CreateScript
{
    internal static class PostgreSqlRoutineCreateScriptSqlBuilder
    {
        /// <summary>
        /// PostgreSQL 11 以下：取得 Function 定義
        /// </summary>
        public static string BuildFunctionDefinitionSql_Pre11(string schemaNode, string schemaName)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Function Definition Script (PostgreSQL version < 11)");

            sbSql.AppendLine("SELECT s.Definition, s.IdentityArguments");
            sbSql.AppendLine("  FROM (SELECT PG_GET_FUNCTIONDEF(p.oid) AS Definition, pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("          FROM pg_proc p");
            sbSql.AppendLine("               JOIN pg_type t ON p.prorettype = t.oid");
            sbSql.AppendLine("               LEFT OUTER JOIN pg_namespace n ON n.oid = p.pronamespace");
            sbSql.AppendLine("         WHERE NOT p.proisagg");
            sbSql.AppendLine($"           AND p.proname = {nameLiteral}");
            sbSql.AppendLine("           AND n.nspname NOT IN ('pg_catalog', 'information_schema')");
            sbSql.AppendLine($"           AND n.nspname = {schemaLiteral}");
            sbSql.Append("           AND t.typname <> 'trigger') s");

            return sbSql.ToString();
        }

        /// <summary>
        /// PostgreSQL 11 以上：取得 Function 定義 (不指定參數)
        /// </summary>
        public static string BuildFunctionDefinitionSql_Post11(string schemaNode, string schemaName)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Function Definition Script (PostgreSQL version >= 11)");

            sbSql.AppendLine("SELECT s.Definition, s.IdentityArguments");
            sbSql.AppendLine("  FROM (SELECT PG_GET_FUNCTIONDEF(p.oid) AS Definition, pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("          FROM pg_proc p");
            sbSql.AppendLine("               JOIN pg_type t ON p.prorettype = t.oid");
            sbSql.AppendLine("               LEFT OUTER JOIN pg_namespace n ON n.oid = p.pronamespace");
            sbSql.AppendLine("         WHERE p.prokind IN ('f', 'w')");
            sbSql.AppendLine($"           AND p.proname = {nameLiteral}");
            sbSql.AppendLine("           AND n.nspname NOT IN ('pg_catalog', 'information_schema')");
            sbSql.AppendLine($"           AND n.nspname = {schemaLiteral}");
            sbSql.Append("           AND t.typname <> 'trigger') s");

            return sbSql.ToString();
        }

        /// <summary>
        /// PostgreSQL 11 以上：取得指定參數簽章的 Function 定義
        /// </summary>
        public static string BuildSpecificFunctionDefinitionSql_Post11(string schemaNode, string schemaName, string functionArgs)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);
            var argumentsLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteStringLiteral(functionArgs);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral) || string.IsNullOrEmpty(argumentsLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Function Definition Script (PostgreSQL version >= 11)");

            sbSql.AppendLine("SELECT s.Definition, s.IdentityArguments");
            sbSql.AppendLine("  FROM (SELECT PG_GET_FUNCTIONDEF(p.oid) AS Definition, pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("          FROM pg_proc p");
            sbSql.AppendLine("               JOIN pg_type t ON p.prorettype = t.oid");
            sbSql.AppendLine("               LEFT OUTER JOIN pg_namespace n ON n.oid = p.pronamespace");
            sbSql.AppendLine("         WHERE p.prokind IN ('f', 'w')");
            sbSql.AppendLine($"           AND p.proname = {nameLiteral}");
            sbSql.AppendLine($"           AND pg_get_function_identity_arguments(p.oid) = {argumentsLiteral}");
            sbSql.AppendLine("           AND n.nspname NOT IN ('pg_catalog', 'information_schema')");
            sbSql.AppendLine($"           AND n.nspname = {schemaLiteral}");
            sbSql.Append("           AND t.typname <> 'trigger') s");

            return sbSql.ToString();
        }

        //Match the entire catalog caption. A raw Procedure identifier can itself contain '(' or ')'.
        //The dispatcher checks that exactly one returned catalog identity reconstructs this caption.
        public static string BuildProcedureDefinitionByCaptionSql_Post11(string schemaNode, string caption)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var captionLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(caption);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(captionLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Specific Procedure Create Script");

            sbSql.AppendLine("SELECT pg_catalog.pg_get_functiondef(p.oid) AS RoutineDefinition,");
            sbSql.AppendLine("       pg_catalog.pg_get_function_identity_arguments(p.oid) AS IdentityArguments,");
            sbSql.AppendLine("       n.nspname AS DbName, p.proname AS ProcedureName");
            sbSql.AppendLine("  FROM pg_catalog.pg_proc p");
            sbSql.AppendLine("       JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace");
            sbSql.AppendLine(" WHERE p.prokind = 'p'");
            sbSql.AppendLine($"   AND n.nspname = {schemaLiteral}");
            sbSql.Append($"   AND (p.proname || '(' || pg_catalog.pg_get_function_identity_arguments(p.oid) || ')') = {captionLiteral}");

            return sbSql.ToString();
        }

        public static string BuildProcedureDefinitionSql_Post11(string schemaNode, string schemaName)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Procedure Create Script");

            sbSql.AppendLine("SELECT pg_get_functiondef(p.oid) AS RoutineDefinition, pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("  FROM pg_proc p");
            sbSql.AppendLine("       JOIN pg_namespace n ON (n.oid = p.pronamespace)");
            sbSql.AppendLine(" WHERE p.prokind = 'p'");
            sbSql.AppendLine($"   AND n.nspname = {schemaLiteral}");
            sbSql.Append($"   AND p.proname = {nameLiteral}");

            return sbSql.ToString();
        }

        public static string BuildSpecificProcedureDefinitionSql_Post11(string schemaNode, string schemaName, string functionArgs)
        {
            var schemaLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaNode);
            var nameLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteCatalogLiteral(schemaName);
            var argumentsLiteral = PostgreSqlTableColumnInfoSqlBuilder.QuoteStringLiteral(functionArgs);

            if (string.IsNullOrEmpty(schemaLiteral) || string.IsNullOrEmpty(nameLiteral) || string.IsNullOrEmpty(argumentsLiteral))
            {
                return string.Empty;
            }

            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Specific Procedure Create Script");

            sbSql.AppendLine("SELECT pg_get_functiondef(p.oid) AS RoutineDefinition, pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("  FROM pg_proc p");
            sbSql.AppendLine("       JOIN pg_namespace n ON (n.oid = p.pronamespace)");
            sbSql.AppendLine(" WHERE p.prokind = 'p'");
            sbSql.AppendLine($"   AND n.nspname = {schemaLiteral}");
            sbSql.AppendLine($"   AND p.proname = {nameLiteral}");
            sbSql.Append($"   AND pg_get_function_identity_arguments(p.oid) = {argumentsLiteral}");

            return sbSql.ToString();
        }
    }
}
