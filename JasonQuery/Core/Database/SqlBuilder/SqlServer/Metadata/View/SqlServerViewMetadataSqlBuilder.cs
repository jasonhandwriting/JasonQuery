using JasonQuery.Core.Data;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.View
{
    internal sealed class SqlServerViewMetadataSqlBuilder
    {
        public string Build(string databaseName, string excludeIsMsShippedClause)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get View Information");

            sbSql.AppendLine($"SELECT {UnicodeLiteral(databaseName)} AS DbName, s.Name AS Schema_Dbo, o.*");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(databaseName)}.sys.All_Objects o");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(databaseName)}.sys.Schemas s ON o.Schema_ID = s.Schema_ID");
            sbSql.AppendLine($" WHERE o.Type = 'V'{excludeIsMsShippedClause}");
            sbSql.Append(" ORDER BY o.Name;");

            return sbSql.ToString();
        }

        public static string BuildViewObjectId(string schemaNode, string schemaDbo, string schemaName)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Object ID");

            sbSql.AppendLine("SELECT o.*");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(schemaNode)}.sys.All_Objects o");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(schemaNode)}.sys.Schemas s ON o.Schema_ID = s.Schema_ID");
            sbSql.AppendLine(" WHERE o.Type = 'V'");
            sbSql.AppendLine($"   AND o.Name = {UnicodeLiteral(schemaName)}");
            sbSql.Append($"   AND s.Name = {UnicodeLiteral(schemaDbo)};");

            return sbSql.ToString();
        }

        public static string BuildViewColumnInfo(string schemaNode, string schemaDbo, string objectId)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get View Column Information");

            sbSql.AppendLine("SELECT '1' AS \" \", c.Name AS Column_Name,");
            sbSql.AppendLine("       c.Column_ID,");
            sbSql.AppendLine("       t.Name AS TypeName,");
            sbSql.AppendLine("       t.Name AS DataTypeName,");
            sbSql.AppendLine("       t.Name AS DataType,");
            sbSql.AppendLine("       c.Max_Length AS ColumnSize,");
            sbSql.AppendLine("       c.Scale AS NumericScale,");
            sbSql.AppendLine("       c.Precision AS NumericPrecision");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(schemaNode)}.sys.Columns c");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(schemaNode)}.sys.Views v ON v.Object_ID = c.Object_ID");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(schemaNode)}.sys.Schemas s ON v.Schema_ID = s.Schema_ID");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(schemaNode)}.sys.Types t ON c.User_Type_ID = t.User_Type_ID");
            sbSql.AppendLine($" WHERE c.Object_ID = {ObjectIdPredicate(objectId)}");
            sbSql.AppendLine($"   AND s.Name = {UnicodeLiteral(schemaDbo)}");
            sbSql.Append(" ORDER BY c.Column_ID");

            return sbSql.ToString();
        }
    }
}
