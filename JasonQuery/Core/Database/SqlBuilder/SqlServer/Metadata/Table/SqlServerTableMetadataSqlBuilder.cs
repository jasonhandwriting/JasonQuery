using JasonQuery.Core.Data;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.Table
{
    internal sealed class SqlServerTableMetadataSqlBuilder
    {
        public string Build(string databaseName, string excludeIsMsShippedClause)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Information");

            sbSql.AppendLine($"SELECT {UnicodeLiteral(databaseName)} AS DbName, s.Name AS Schema_Dbo, o.*");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(databaseName)}.sys.All_Objects o");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(databaseName)}.sys.Schemas s ON o.Schema_ID = s.Schema_ID");
            sbSql.AppendLine($" WHERE o.Type = 'U'{excludeIsMsShippedClause}");
            sbSql.Append(" ORDER BY o.Name;");

            return sbSql.ToString();
        }
    }
}
