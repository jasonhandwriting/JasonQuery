using JasonQuery.Core.Data;
using JasonQuery.Core.Database.CreateScript.SqlServer;
using System;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Table
{
    internal static class SqlServerTableCreateScriptSqlBuilder
    {
        public static string BuildTableObjectInfoSql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Object Info");

            sbSql.AppendLine("SELECT o.*, ds.Name AS TableDataSpace, ds.Type AS TableDataSpaceType, lob.Name AS LobDataSpace, lob.Type AS LobDataSpaceType,");

            var memoryOptimized = request.SqlServerMajorVersion >= 12 ? "t.Is_Memory_Optimized" : "CAST(0 AS bit) AS Is_Memory_Optimized";
            var temporalType = request.SqlServerMajorVersion >= 13 ? "t.Temporal_Type" : "CAST(0 AS tinyint) AS Temporal_Type";

            sbSql.AppendLine($"       t.Filestream_Data_Space_ID, t.Lob_Data_Space_ID, {memoryOptimized}, {temporalType}");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Objects o");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Tables t ON t.Object_ID = o.Object_ID");
            sbSql.AppendLine($"       LEFT JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Indexes baseIndex ON baseIndex.Object_ID = o.Object_ID AND baseIndex.Index_ID IN (0, 1)");
            sbSql.AppendLine($"       LEFT JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Data_Spaces ds ON ds.Data_Space_ID = baseIndex.Data_Space_ID");
            sbSql.AppendLine($"       LEFT JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Data_Spaces lob ON lob.Data_Space_ID = t.Lob_Data_Space_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas s ON o.Schema_ID = s.Schema_ID");
            sbSql.AppendLine(" WHERE o.Type = 'U'");
            sbSql.AppendLine("   AND o.Is_Ms_Shipped = 0");
            sbSql.AppendLine($"   AND s.Name = {UnicodeLiteral(request.SchemaDbo)}");

            if (!string.IsNullOrEmpty(request.ObjectID) && !string.Equals(request.SchemaName, request.SchemaNameWithoutSchemaDbo, StringComparison.Ordinal))
            {
                sbSql.AppendLine($"   AND (o.Name = {UnicodeLiteral(request.SchemaName)} OR o.Name = {UnicodeLiteral(request.SchemaNameWithoutSchemaDbo)})");
            }
            else
            {
                sbSql.AppendLine($"   AND o.Name = {UnicodeLiteral(request.SchemaName)}");
            }

            if (!string.IsNullOrEmpty(request.ObjectID))
            {
                sbSql.Append($"   AND o.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            }

            return sbSql.ToString();
        }

        public static string BuildTableConstraintSql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Constraint Info");

            sbSql.AppendLine("SELECT col.Column_Name, col.Ordinal_Position, con.Constraint_Name, con.Constraint_Type, NULL AS Check_Clause");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.Information_Schema.Key_Column_Usage AS col");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.INFORMATION_SCHEMA.TABLE_CONSTRAINTS AS con");
            sbSql.AppendLine("         ON col.Constraint_Name = con.Constraint_Name");
            sbSql.AppendLine("        AND col.Constraint_Schema = con.Constraint_Schema");
            sbSql.AppendLine("        AND col.Table_Schema = con.Table_Schema");
            sbSql.AppendLine("        AND col.Table_Name = con.Table_Name");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas s ON s.Name = col.Table_Schema");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Objects o ON o.Schema_ID = s.Schema_ID AND o.Name = col.Table_Name");
            sbSql.AppendLine($" WHERE o.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"   AND col.Table_Schema = {UnicodeLiteral(request.SchemaDbo)}");
            sbSql.AppendLine($"   AND col.Table_Name = {UnicodeLiteral(request.SchemaName)}");
            sbSql.AppendLine(" UNION ALL");
            sbSql.AppendLine("SELECT NULL AS Column_Name, NULL AS Ordinal_Position, con.Constraint_Name, con.Constraint_Type, chk.Check_Clause");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.Information_Schema.Table_Constraints AS con");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.Information_Schema.Check_Constraints AS chk");
            sbSql.AppendLine("         ON con.Constraint_Name = chk.Constraint_Name");
            sbSql.AppendLine("        AND con.Constraint_Schema = chk.Constraint_Schema");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas s ON s.Name = con.Table_Schema");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Objects o ON o.Schema_ID = s.Schema_ID AND o.Name = con.Table_Name");
            sbSql.AppendLine($" WHERE o.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"   AND con.Table_Schema = {UnicodeLiteral(request.SchemaDbo)}");
            sbSql.AppendLine($"   AND con.Table_Name = {UnicodeLiteral(request.SchemaName)}");
            sbSql.Append(" ORDER BY Constraint_Name, Ordinal_Position");

            return sbSql.ToString();
        }

        public static string BuildColumnCommentSql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Column Comments");

            sbSql.AppendLine("SELECT c.Name AS \"Column_Name\", prop.Value AS \"Comment\"");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Extended_Properties AS prop");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.All_Objects o ON prop.Major_ID = o.Object_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas s ON o.Schema_ID = s.Schema_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Columns AS c ON prop.Major_ID = c.Object_ID AND prop.Minor_ID = c.Column_ID");
            sbSql.AppendLine(" WHERE prop.Name = N'MS_Description'");
            sbSql.AppendLine("   AND prop.Class = 1");
            sbSql.AppendLine($"   AND o.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"   AND s.Name = {UnicodeLiteral(request.SchemaDbo)}");
            sbSql.Append($"   AND o.Name = {UnicodeLiteral(request.SchemaName)};");

            return sbSql.ToString();
        }

        public static string BuildColumnInfoSql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Column Info");

            sbSql.AppendLine("SELECT c.*, sc.Column_ID, sc.Is_Identity, sc.Is_Computed, sc.Is_RowGuidCol, sc.Is_Sparse, sc.Is_Column_Set, sc.Is_Filestream,");
            sbSql.AppendLine("       CONVERT(nvarchar(100), ident.Seed_Value) AS IdentitySeed, CONVERT(nvarchar(100), ident.Increment_Value) AS IdentityIncrement,");
            sbSql.AppendLine("       ident.Is_Not_For_Replication AS IdentityNotForReplication, comp.Definition AS ComputedDefinition, comp.Is_Persisted AS ComputedPersisted,");
            sbSql.AppendLine("       sc.Collation_Name AS CatalogCollation, ty.Is_User_Defined, ty.Is_Assembly_Type, ts.Name AS TypeSchema, ty.Name AS TypeName, sc.Xml_Collection_ID");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.Information_Schema.Columns c");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas s ON s.Name = c.Table_Schema");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Objects o ON o.Schema_ID = s.Schema_ID AND o.Name = c.Table_Name");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Columns sc ON sc.Object_ID = o.Object_ID AND sc.Name = c.Column_Name");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Types ty ON ty.User_Type_ID = sc.User_Type_ID");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas ts ON ts.Schema_ID = ty.Schema_ID");
            sbSql.AppendLine($"       LEFT JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Identity_Columns ident ON ident.Object_ID = sc.Object_ID AND ident.Column_ID = sc.Column_ID");
            sbSql.AppendLine($"       LEFT JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Computed_Columns comp ON comp.Object_ID = sc.Object_ID AND comp.Column_ID = sc.Column_ID");
            sbSql.AppendLine($" WHERE o.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"   AND c.Table_Schema = {UnicodeLiteral(request.SchemaDbo)}");
            sbSql.AppendLine($"   AND c.Table_Name = {UnicodeLiteral(request.SchemaName)}");
            sbSql.Append(" ORDER BY Ordinal_Position");

            return sbSql.ToString();
        }

        public static string BuildPrimaryKeyWithSql(SqlServerCreateScriptRequest request, string constraintName)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Primary Key Info");

            var optimizeForSequentialKeyColumn = request.SupportsOptimizeForSequentialKey
                                                 ? "i.optimize_for_sequential_key " + "AS Optimize_For_Sequential_Key"
                                                 : "CAST(0 AS bit) " + "AS Optimize_For_Sequential_Key";

            sbSql.AppendLine("SELECT i.Name, t.Name AS tblname, " + "u.Name AS uname, i.Object_ID, " + "g.Name AS GroupName, g.Type AS DataSpaceType, i.Type_Desc, i.Is_Disabled, i.Fill_Factor, i.Is_Padded,");
            sbSql.AppendLine("       s.No_Recompute, i.Ignore_Dup_Key, " + "i.Allow_Row_Locks, i.Allow_Page_Locks,");
            sbSql.AppendLine($"       {optimizeForSequentialKeyColumn}");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Indexes i");
            sbSql.AppendLine($"       LEFT OUTER JOIN " + $"{QuoteIdentifier(request.SchemaNode)}.sys.Data_Spaces g " + "ON i.Data_Space_ID = g.Data_Space_ID");
            sbSql.AppendLine($"       INNER JOIN " + $"{QuoteIdentifier(request.SchemaNode)}.sys.Objects t " + "ON t.Object_ID = i.Object_ID");
            sbSql.AppendLine($"       INNER JOIN " + $"{QuoteIdentifier(request.SchemaNode)}.sys.Schemas u " + "ON t.Schema_ID = u.Schema_ID");
            sbSql.AppendLine($"       LEFT OUTER JOIN " + $"{QuoteIdentifier(request.SchemaNode)}.sys.Stats s " + "ON s.Object_ID = i.Object_ID " + "AND s.Stats_ID = i.Index_ID");
            sbSql.AppendLine(" WHERE i.Index_ID > 0");
            sbSql.AppendLine("   AND t.Type = 'U'");
            sbSql.AppendLine("   AND i.Is_Primary_Key = 1");
            sbSql.AppendLine($"   AND i.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.Append($"   AND i.Name = {UnicodeLiteral(constraintName)}");

            return sbSql.ToString();
        }

        public static string BuildPrimaryKeyColumnOrderSql(SqlServerCreateScriptRequest request, string constraintName)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Primary Key Column Order");

            sbSql.AppendLine("SELECT i.Name, ic.Column_ID, c.Name AS Column_Name, ic.Key_Ordinal, ic.Is_Descending_Key");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Indexes i");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Index_Columns ic ON i.Index_ID = ic.Index_ID AND i.Object_ID = ic.Object_ID");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Columns c ON c.Object_ID = ic.Object_ID AND c.Column_ID = ic.Column_ID");
            sbSql.AppendLine($" WHERE i.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine("   AND i.Is_Primary_Key = 1");
            sbSql.AppendLine($"   AND i.Name = {UnicodeLiteral(constraintName)}");
            sbSql.AppendLine("   AND ic.Key_Ordinal > 0");
            sbSql.Append(" ORDER BY ic.Key_Ordinal");

            return sbSql.ToString();
        }

        public static string BuildDefaultConstraintSql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Default Constraint Info");

            sbSql.AppendLine("SELECT dc.Name AS DefaultConstraintName,");
            sbSql.AppendLine("       t.Name AS TableName,");
            sbSql.AppendLine("       c.Name AS ColumnName,");
            sbSql.AppendLine("       dc.Definition AS DefaultValue");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Default_Constraints dc");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Columns c ON dc.Parent_Object_ID = c.Object_ID");
            sbSql.AppendLine("                               AND dc.Parent_Column_ID = c.Column_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Tables t ON dc.Parent_Object_ID = t.Object_ID");
            sbSql.AppendLine($" WHERE t.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"   AND t.Name = {UnicodeLiteral(request.SchemaName)}");
            sbSql.Append(" ORDER BY dc.Name;");

            return sbSql.ToString();
        }

        public static string BuildForeignKeySql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Foreign Key Info");

            sbSql.AppendLine("SELECT fk.Name AS ForeignKeyName,");
            sbSql.AppendLine("       tp.Name AS ThisTable,");
            sbSql.AppendLine("       cp.Name AS ThisColumn,");
            sbSql.AppendLine("       tr.Name AS ReferencedTable,");
            sbSql.AppendLine("       cr.Name AS ReferencedColumn,");
            sbSql.AppendLine("       fk.Update_Referential_Action_Desc AS OnUpdateRule,");
            sbSql.AppendLine("       fk.Delete_Referential_Action_Desc AS OnDeleteRule,");
            sbSql.AppendLine("       sp.Name AS ThisSchema, sr.Name AS ReferencedSchema");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Foreign_Keys fk");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Foreign_Key_Columns fkc ON fk.Object_ID = fkc.Constraint_Object_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Tables tp ON fkc.Parent_Object_ID = tp.Object_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Columns cp ON fkc.Parent_Object_ID = cp.Object_ID AND fkc.Parent_Column_ID = cp.Column_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Tables tr ON fkc.Referenced_Object_ID = tr.Object_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Columns cr ON fkc.Referenced_Object_ID = cr.Object_ID AND fkc.Referenced_Column_ID = cr.Column_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas sp ON tp.Schema_ID = sp.Schema_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas sr ON tr.Schema_ID = sr.Schema_ID");
            sbSql.AppendLine($" WHERE tp.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"   AND tp.Name = {UnicodeLiteral(request.SchemaName)}");
            sbSql.Append(" ORDER BY fk.Name, fkc.Constraint_Column_ID");

            return sbSql.ToString();
        }

        public static string BuildTableCommentSql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Comment Info");

            sbSql.AppendLine("SELECT ep.Value AS Comment");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Tables t");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Extended_Properties ep ON t.Object_ID = ep.Major_ID");
            sbSql.AppendLine($" WHERE t.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine("   AND ep.Name = N'MS_Description'");
            sbSql.AppendLine("   AND ep.Class = 1");
            sbSql.Append("   AND ep.Minor_ID = 0;");

            return sbSql.ToString();
        }

        public static string BuildNonClusteredIndexSummarySql(SqlServerCreateScriptRequest request)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Non-Clustered Index Summary");

            sbSql.AppendLine("SELECT i.Name, t.Name AS tblname, i.Index_ID, u.Name AS uName, i.Object_ID,");
            sbSql.AppendLine("       g.Name AS GroupName, i.Is_Padded, s.No_Recompute, i.Ignore_Dup_Key,");
            sbSql.AppendLine("       i.Allow_Row_Locks, i.Allow_Page_Locks, i.Type_Desc, g.Type AS DataSpaceType,");
            sbSql.AppendLine("       i.Is_Unique, i.Is_Primary_Key, i.Is_Unique_Constraint, i.Has_Filter, i.Filter_Definition, i.Is_Disabled, i.Fill_Factor,");
            sbSql.AppendLine(request.SupportsOptimizeForSequentialKey ? "       i.Optimize_For_Sequential_Key" : "       CAST(NULL AS bit) AS Optimize_For_Sequential_Key");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Indexes i");
            sbSql.AppendLine($"       LEFT OUTER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Data_Spaces g ON i.Data_Space_ID = g.Data_Space_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Objects t ON t.Object_ID = i.Object_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Schemas u ON t.Schema_ID = u.Schema_ID");
            sbSql.AppendLine($"       LEFT OUTER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Stats s ON s.Object_ID = i.Object_ID AND s.Stats_ID = i.Index_ID");
            sbSql.AppendLine(" WHERE i.Index_ID > 0");
            sbSql.AppendLine("   AND t.Type = 'U'");
            sbSql.AppendLine("   AND i.Is_Primary_Key = 0 AND i.Is_Hypothetical = 0");
            sbSql.AppendLine($"   AND i.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"   AND u.Name = {UnicodeLiteral(request.SchemaDbo)}");
            sbSql.AppendLine($"   AND t.Name = {UnicodeLiteral(request.SchemaName)}");
            sbSql.Append(" ORDER BY CASE WHEN i.Type = 1 THEN 0 ELSE 1 END, i.Index_ID");

            return sbSql.ToString();
        }

        public static string BuildNonClusteredIndexColumnSql(SqlServerCreateScriptRequest request, string objectId, string indexName)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Non-Clustered Index Column Info");

            sbSql.AppendLine("SELECT tab.Name Table_Name, ix.Name Index_Name,");
            sbSql.AppendLine("       col.Name Index_Column_Name, ixc.Index_Column_ID, ixc.Key_Ordinal, ixc.Is_Included_Column, ixc.Is_Descending_Key");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Indexes ix");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Index_Columns ixc ON ix.Object_ID = ixc.Object_ID AND ix.Index_ID = ixc.Index_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Columns col ON ix.Object_ID = col.Object_ID AND ixc.Column_ID = col.Column_ID");
            sbSql.AppendLine($"       INNER JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Tables tab ON ix.Object_ID = tab.Object_ID");
            sbSql.AppendLine($" WHERE ix.Object_ID = {ObjectIdPredicate(objectId)}");
            sbSql.AppendLine($"   AND ix.Name = {UnicodeLiteral(indexName)}");
            sbSql.Append(" ORDER BY ixc.Key_Ordinal, ixc.Index_Column_ID");

            return sbSql.ToString();
        }

        public static string BuildIndexSortDirectionSql(SqlServerCreateScriptRequest request, string indexName, string indexColumnId)
        {
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table Index Sort Direction Info");

            sbSql.AppendLine("SELECT i.Name, ic.Index_Column_ID, ic.Is_Descending_Key");
            sbSql.AppendLine($"  FROM {QuoteIdentifier(request.SchemaNode)}.sys.Indexes i");
            sbSql.AppendLine($"       JOIN {QuoteIdentifier(request.SchemaNode)}.sys.Index_Columns ic ON i.Index_ID = ic.Index_ID");
            sbSql.AppendLine("        AND i.Object_ID = ic.Object_ID");
            sbSql.AppendLine($"        AND i.Object_ID = {ObjectIdPredicate(request.ObjectID)}");
            sbSql.AppendLine($"        AND i.Name = {UnicodeLiteral(indexName)}");
            sbSql.Append($"        AND ic.Index_Column_ID = {ObjectIdPredicate(indexColumnId)}");

            return sbSql.ToString();
        }
    }
}
