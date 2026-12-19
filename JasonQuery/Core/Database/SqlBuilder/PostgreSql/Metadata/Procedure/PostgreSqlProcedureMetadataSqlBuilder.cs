using JasonQuery.Core.Data;
using System.Text;

namespace JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Procedure
{
    internal static class PostgreSqlProcedureMetadataSqlBuilder
    {
        public static string Build()
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Procedure Information");

            sbSql.AppendLine("SELECT n.nspname AS DbName,");
            sbSql.AppendLine("       p.proname AS ProcedureName,");
            sbSql.AppendLine("       pg_catalog.pg_get_function_identity_arguments(p.oid) AS IdentityArguments");
            sbSql.AppendLine("  FROM pg_catalog.pg_proc p");
            sbSql.AppendLine("       JOIN pg_catalog.pg_namespace n ON n.oid = p.pronamespace");
            sbSql.AppendLine(" WHERE p.prokind = 'p'");
            sbSql.AppendLine("   AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')");
            sbSql.AppendLine("   AND LEFT(n.nspname, 14) <> 'pg_toast_temp_'");
            sbSql.AppendLine("   AND LEFT(n.nspname, 8) <> 'pg_temp_'");
            sbSql.Append(" ORDER BY n.nspname, p.proname, pg_catalog.pg_get_function_identity_arguments(p.oid)");

            return sbSql.ToString();
        }
    }
}
