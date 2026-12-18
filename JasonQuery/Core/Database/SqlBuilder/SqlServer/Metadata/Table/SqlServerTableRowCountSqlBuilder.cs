using JasonQuery.Core.Data;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.Table
{
    internal sealed class SqlServerTableRowCountSqlBuilder
    {
        public string Build(string databaseName)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Row Count Information");

            sbSql.AppendLine($"SELECT {UnicodeLiteral(databaseName)} AS DbName, s.Name AS SchemaName, t.Name AS TableName, SUM(p.Rows) AS Rows");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(databaseName)}.sys.Tables t");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(databaseName)}.sys.Schemas s ON t.Schema_ID = s.Schema_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(databaseName)}.sys.Partitions p ON t.Object_ID = p.Object_ID");
            sbSql.AppendLine(" WHERE p.Index_ID <= 1");
            sbSql.AppendLine("   AND t.Is_Ms_Shipped = 0");
            sbSql.AppendLine(" GROUP BY s.Name, t.Name;");

            return sbSql.ToString();
        }
    }
}
