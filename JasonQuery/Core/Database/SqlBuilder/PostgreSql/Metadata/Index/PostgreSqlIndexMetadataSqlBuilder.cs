using JasonQuery.Core.Data;
using System.Text;

namespace JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Index
{
    internal static class PostgreSqlIndexMetadataSqlBuilder
    {
        public static string Build()
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Index Information");

            sbSql.AppendLine("SELECT n.nspname AS DbName, c.relname AS IndexName");
            sbSql.AppendLine("  FROM pg_catalog.pg_class c");
            sbSql.AppendLine("       JOIN pg_catalog.pg_namespace n ON n.oid = c.relnamespace");
            sbSql.AppendLine(" WHERE c.relkind = 'i'");
            sbSql.AppendLine("   AND n.nspname NOT IN ('pg_catalog', 'information_schema', 'pg_toast')");
            sbSql.AppendLine("   AND LEFT(n.nspname, 14) <> 'pg_toast_temp_'");
            sbSql.AppendLine("   AND LEFT(n.nspname, 8) <> 'pg_temp_'");
            sbSql.Append(" ORDER BY n.nspname, c.relname");

            return sbSql.ToString();
        }
    }
}
