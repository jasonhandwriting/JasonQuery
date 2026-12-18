using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Data.DataTables;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Table;
using System;
using System.Collections.Generic;
using System.Data;
using System.Linq;
using System.Text;
using static JasonQuery.Core.Database.CreateScript.SqlServer.SqlServerCreateScriptExecutionHelper;

namespace JasonQuery.Core.Database.CreateScript.SqlServer
{
    internal static class SqlServerTableCreateScriptAssembler
    {
        public static string Build(SqlServerCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            if (request == null || executeQuery == null || !IsValidIdentifier(request.SchemaNode) || !IsValidIdentifier(request.SchemaDbo) || !IsValidIdentifier(request.SchemaName))
            {
                return string.Empty;
            }

            try
            {
                return BuildCore(request, executeQuery);
            }
            catch (InvalidCatalogIdentityException)
            {
                return string.Empty;
            }
        }

        private static string BuildCore(SqlServerCreateScriptRequest request, Func<string, DataTable> executeQuery)
        {
            var sql = string.Empty;
            var sbScript = new StringBuilder();

            sql = SqlServerTableCreateScriptSqlBuilder.BuildTableObjectInfoSql(request);

            var dtObjectInfo = ExecuteAndLog(sql, executeQuery);
            var createDate = string.Empty;
            var modifyDate = string.Empty;

            if (dtObjectInfo == null || dtObjectInfo.Rows.Count != 1
                || !TryVerifyObjectId(request.ObjectID, dtObjectInfo.Rows[0].GetSafeString("Object_ID"), out var verifiedObjectId))
            {
                return string.Empty;
            }

            var drObject = dtObjectInfo.Rows[0];

            //Partition schemes and FILESTREAM need more than a filegroup name.
            if (HasNonzeroCatalogValue(drObject, "Filestream_Data_Space_ID")
                || HasNonzeroCatalogValue(drObject, "Temporal_Type") || ReadCatalogFlag(drObject, "Is_Memory_Optimized")
                || !IsSupportedFilegroup(drObject, "TableDataSpaceType")
                || !IsSupportedFilegroup(drObject, "LobDataSpaceType"))
            {
                return string.Empty;
            }

            var tableDataSpace = ReadCatalogName(drObject, "TableDataSpace");
            var lobDataSpace = ReadCatalogName(drObject, "LobDataSpace");

            if (HasNonzeroCatalogValue(drObject, "Lob_Data_Space_ID") && string.IsNullOrEmpty(lobDataSpace))
            {
                return string.Empty;
            }
            var actualName = ReadCatalogName(drObject, "Name");
            var hasDisplayCandidate = !string.Equals(request.SchemaName, request.SchemaNameWithoutSchemaDbo, StringComparison.Ordinal);

            if (!string.IsNullOrEmpty(actualName))
            {
                if (!string.Equals(actualName, request.SchemaName, StringComparison.Ordinal)
                    && (!hasDisplayCandidate || string.IsNullOrEmpty(request.ObjectID) || !string.Equals(actualName, request.SchemaNameWithoutSchemaDbo, StringComparison.Ordinal)))
                {
                    return string.Empty;
                }

                request.SchemaName = actualName;
            }
            else if (hasDisplayCandidate && !string.IsNullOrEmpty(request.ObjectID))
            {
                return string.Empty;
            }

            request.ObjectID = verifiedObjectId;
            createDate = drObject.GetSafeDateTimeText("Create_Date", request.DateTimeFormat);
            modifyDate = drObject.GetSafeDateTimeText("Modify_Date", request.DateTimeFormat);

            var qualifiedTable = $"{QuoteIdentifier(request.SchemaDbo)}.{QuoteIdentifier(request.SchemaName)}";

            sbScript.AppendLine($"-- Table: {qualifiedTable}");
            sbScript.AppendLine($"-- Created: {createDate}");
            sbScript.AppendLine($"-- Modified: {modifyDate}");
            sbScript.AppendLine();
            sbScript.AppendLine($"-- DROP TABLE {qualifiedTable};");
            sbScript.AppendLine();
            sbScript.AppendLine($"CREATE TABLE {qualifiedTable}");
            sbScript.AppendLine("(");

            sql = SqlServerTableCreateScriptSqlBuilder.BuildTableConstraintSql(request);

            var dtConstraint = ExecuteAndLog(sql, executeQuery);

            if (dtConstraint == null)
            {
                return string.Empty;
            }
            if (dtConstraint.Rows.Count > 0)
            {
                DataTableSortHelper.SortDataTable(dtConstraint, "Constraint_Name, Ordinal_Position");
            }

            sql = SqlServerTableCreateScriptSqlBuilder.BuildColumnCommentSql(request);

            var dtColumnComment = ExecuteAndLog(sql, executeQuery);

            sql = SqlServerTableCreateScriptSqlBuilder.BuildColumnInfoSql(request);

            var dtColumnInfo = ExecuteAndLog(sql, executeQuery);

            var primaryKeys = dtConstraint.AsEnumerable().Where(row => string.Equals(row.GetSafeString("Constraint_Type"), "PRIMARY KEY", StringComparison.OrdinalIgnoreCase))
                                                         .Select(row => ReadCatalogName(row, "Constraint_Name")).Distinct(StringComparer.Ordinal).ToArray();

            if (primaryKeys.Length > 1 || (primaryKeys.Length == 1 && !IsValidIdentifier(primaryKeys[0])))
            {
                return string.Empty;
            }

            var primaryKeyConstraintName = primaryKeys.FirstOrDefault() ?? string.Empty;
            var hasForeignKey = (dtConstraint?.AsEnumerable() ?? Enumerable.Empty<DataRow>()).Any(dr => string.Equals(dr.GetSafeString("Constraint_Type"), "FOREIGN KEY", StringComparison.OrdinalIgnoreCase));

            if (dtColumnInfo == null || dtColumnInfo.Rows.Count == 0)
            {
                return string.Empty;
            }

            //Read named defaults once, before assembling any column definition.
            var dtConstraintDefault = ExecuteAndLog(SqlServerTableCreateScriptSqlBuilder.BuildDefaultConstraintSql(request), executeQuery);

            if (dtConstraintDefault == null)
            {
                return string.Empty;
            }

            var columnNames = new HashSet<string>(dtColumnInfo.AsEnumerable().Select(row => ReadCatalogName(row, "Column_Name")), StringComparer.Ordinal);

            if (columnNames.Count != dtColumnInfo.Rows.Count || columnNames.Any(name => !IsValidIdentifier(name)))
            {
                return string.Empty;
            }

            //A table may retain LOB allocation metadata after the last LOB column is dropped.
            if (!dtColumnInfo.AsEnumerable().Any(IsLargeValueColumn))
            {
                lobDataSpace = string.Empty;
            }

            var defaultColumns = new HashSet<string>(StringComparer.Ordinal);

            foreach (DataRow drDefault in dtConstraintDefault.Rows)
            {
                var columnName = ReadCatalogName(drDefault, "ColumnName");

                if (!string.Equals(ReadCatalogName(drDefault, "TableName"), request.SchemaName, StringComparison.Ordinal)
                    || !columnNames.Contains(columnName) || !defaultColumns.Add(columnName)
                    || !IsValidIdentifier(ReadCatalogName(drDefault, "DefaultConstraintName"))
                    || string.IsNullOrWhiteSpace(ReadCatalogName(drDefault, "DefaultValue")))
                {
                    return string.Empty;
                }
            }

            //Legacy bound defaults are not reconstructed as named constraints.
            if (dtColumnInfo.AsEnumerable().Any(row => !string.IsNullOrWhiteSpace(ReadCatalogName(row, "Column_Default"))
                                                        && !defaultColumns.Contains(ReadCatalogName(row, "Column_Name"))))
            {
                return string.Empty;
            }

            if (dtColumnInfo.Rows.Count > 0)
            {
                for (var i = 0; i < dtColumnInfo.Rows.Count; i++)
                {
                    var drColumn = dtColumnInfo.Rows[i];
                    var columnName = ReadCatalogName(drColumn, "Column_Name");
                    var lineBreak = i == dtColumnInfo.Rows.Count - 1 ? string.Empty : ",\r\n";

                    sbScript.Append(BuildSqlServerColumnDefinition(drColumn, columnName, lineBreak));
                }

                if (!string.IsNullOrEmpty(primaryKeyConstraintName))
                {
                    sql = SqlServerTableCreateScriptSqlBuilder.BuildPrimaryKeyWithSql(request, primaryKeyConstraintName);

                    var dtPkWith = ExecuteAndLog(sql, executeQuery);

                    if (dtPkWith == null || dtPkWith.Rows.Count != 1)
                    {
                        return string.Empty;
                    }

                    var drPkWith = dtPkWith.Rows[0];
                    var pkType = ReadCatalogName(drPkWith, "Type_Desc");

                    if ((pkType != "CLUSTERED" && pkType != "NONCLUSTERED") || !IsSupportedFilegroup(drPkWith, "DataSpaceType") || ReadCatalogFlag(drPkWith, "Is_Disabled"))
                    {
                        return string.Empty;
                    }

                    sbScript.AppendLine(",");
                    sbScript.AppendLine($"    CONSTRAINT {QuoteIdentifier(primaryKeyConstraintName)} PRIMARY KEY {pkType}");
                    sbScript.AppendLine("    (");

                    sql = SqlServerTableCreateScriptSqlBuilder.BuildPrimaryKeyColumnOrderSql(request, primaryKeyConstraintName);

                    var dtPkColumns = ExecuteAndLog(sql, executeQuery);

                    if (dtPkColumns == null || dtPkColumns.Rows.Count == 0)
                    {
                        return string.Empty;
                    }

                    var expectedPkColumns = new HashSet<string>
                    (
                        dtConstraint.AsEnumerable()
                                    .Where
                                     (
                                         row => string.Equals(row.GetSafeString("Constraint_Type"), "PRIMARY KEY", StringComparison.OrdinalIgnoreCase)
                                                && string.Equals(ReadCatalogName(row, "Constraint_Name"), primaryKeyConstraintName, StringComparison.Ordinal)
                                     )
                                    .Select
                                     (
                                         row => ReadCatalogName(row, "Column_Name")
                                     ), StringComparer.Ordinal
                    );

                    var seenPkColumns = new HashSet<string>(StringComparer.Ordinal);

                    for (var i = 0; i < dtPkColumns.Rows.Count; i++)
                    {
                        var drPkColumn = dtPkColumns.Rows[i];
                        var columnName = ReadCatalogName(drPkColumn, "Column_Name");

                        if (!columnNames.Contains(columnName) || !seenPkColumns.Add(columnName) || drPkColumn.GetSafeInt("Key_Ordinal") != i + 1)
                        {
                            return string.Empty;
                        }

                        if (!bool.TryParse(ReadCatalogName(drPkColumn, "Is_Descending_Key"), out var descending))
                        {
                            return string.Empty;
                        }

                        var sortDirection = descending ? "DESC" : "ASC";
                        var lineBreak = i == dtPkColumns.Rows.Count - 1 ? "\r\n" : ",\r\n";

                        sbScript.Append($"        {QuoteIdentifier(columnName)} {sortDirection}{lineBreak}");
                    }

                    if (!expectedPkColumns.SetEquals(seenPkColumns))
                    {
                        return string.Empty;
                    }

                    var padded = string.Equals(drPkWith.GetSafeString("Is_Padded"), "TRUE", StringComparison.OrdinalIgnoreCase) ? "ON" : "OFF";
                    var noRecompute = string.Equals(drPkWith.GetSafeString("No_Recompute"), "TRUE", StringComparison.OrdinalIgnoreCase) ? "ON" : "OFF";
                    var ignoreDupKey = string.Equals(drPkWith.GetSafeString("Ignore_Dup_Key"), "TRUE", StringComparison.OrdinalIgnoreCase) ? "ON" : "OFF";
                    var allowRowLocks = string.Equals(drPkWith.GetSafeString("Allow_Row_Locks"), "TRUE", StringComparison.OrdinalIgnoreCase) ? "ON" : "OFF";
                    var allowPageLocks = string.Equals(drPkWith.GetSafeString("Allow_Page_Locks"), "TRUE", StringComparison.OrdinalIgnoreCase) ? "ON" : "OFF";
                    var groupName = ReadCatalogName(drPkWith, "GroupName");

                    sbScript.AppendLine("    )");
                    sbScript.AppendLine("    WITH");
                    sbScript.AppendLine("    (");
                    sbScript.AppendLine($"        PAD_INDEX = {padded}, STATISTICS_NORECOMPUTE = {noRecompute}, IGNORE_DUP_KEY = {ignoreDupKey},");

                    var finalIndexOptionLine = $"        ALLOW_ROW_LOCKS = {allowRowLocks}, " + $"ALLOW_PAGE_LOCKS = {allowPageLocks}";

                    if (request.SupportsOptimizeForSequentialKey)
                    {
                        var optimizeForSequentialKey = string.Equals
                        (
                            drPkWith.GetSafeString
                            (
                                "Optimize_For_Sequential_Key"
                            ),
                            "TRUE",
                            StringComparison.OrdinalIgnoreCase
                        ) ? "ON" : "OFF";

                        finalIndexOptionLine += $", OPTIMIZE_FOR_SEQUENTIAL_KEY = " + $"{optimizeForSequentialKey}";
                    }

                    if (int.TryParse(ReadCatalogName(drPkWith, "Fill_Factor"), out var fillFactor) && fillFactor > 0 && fillFactor <= 100)
                    {
                        finalIndexOptionLine += $", FILLFACTOR = {fillFactor}";
                    }

                    sbScript.AppendLine(finalIndexOptionLine);
                    sbScript.AppendLine($"    ) ON {QuoteIdentifier(groupName)}");

                    AppendTableStorage(sbScript, tableDataSpace, lobDataSpace);

                    sbScript.AppendLine("GO");
                    sbScript.AppendLine();
                }
                else
                {
                    sbScript.AppendLine();

                    AppendTableStorage(sbScript, tableDataSpace, lobDataSpace);

                    sbScript.AppendLine("GO");
                    sbScript.AppendLine();
                }

                foreach (DataRow drDefault in dtConstraintDefault?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    var constraintName = ReadCatalogName(drDefault, "DefaultConstraintName");
                    var columnName = ReadCatalogName(drDefault, "ColumnName");
                    var defaultValue = ReadCatalogName(drDefault, "DefaultValue");

                    sbScript.AppendLine($"ALTER TABLE {qualifiedTable} ADD CONSTRAINT {QuoteIdentifier(constraintName)} DEFAULT {defaultValue} FOR {QuoteIdentifier(columnName)}");
                    sbScript.AppendLine("GO");
                    sbScript.AppendLine();
                }

                sql = SqlServerTableCreateScriptSqlBuilder.BuildNonClusteredIndexSummarySql(request);

                var dtIndexes = ExecuteAndLog(sql, executeQuery);

                if (dtIndexes == null)
                {
                    return string.Empty;
                }

                var expectedUniqueConstraints = new HashSet<string>
                (
                    dtConstraint.AsEnumerable().Where(row => string.Equals(row.GetSafeString("Constraint_Type"), "UNIQUE", StringComparison.OrdinalIgnoreCase))
                                               .Select(row => ReadCatalogName(row, "Constraint_Name")), StringComparer.Ordinal
                );

                var actualUniqueConstraints = new HashSet<string>
                (
                    dtIndexes.AsEnumerable().Where(row => ReadCatalogFlag(row, "Is_Unique_Constraint"))
                                            .Select(row => ReadCatalogName(row, "Name")), StringComparer.Ordinal
                );

                if (!expectedUniqueConstraints.SetEquals(actualUniqueConstraints))
                {
                    return string.Empty;
                }

                foreach (DataRow drIndexSummary in dtIndexes.Rows)
                {
                    var indexName = ReadCatalogName(drIndexSummary, "Name");

                    if (ReadCatalogFlag(drIndexSummary, "Is_Primary_Key"))
                    {
                        return string.Empty;
                    }

                    sql = SqlServerTableCreateScriptSqlBuilder.BuildNonClusteredIndexColumnSql(request, request.ObjectID, indexName);

                    var dtIndexColumns = ExecuteAndLog(sql, executeQuery);

                    if (dtIndexColumns == null || dtIndexColumns.Rows.Count == 0
                        || dtIndexColumns.AsEnumerable().Any(row => !columnNames.Contains(ReadCatalogName(row, "Index_Column_Name"))))
                    {
                        return string.Empty;
                    }

                    if (!SqlServerIndexCreateScriptAssembler.TryAppendIndexDefinition(sbScript, qualifiedTable, indexName, drIndexSummary, dtIndexColumns))
                    {
                        return string.Empty;
                    }

                    sbScript.AppendLine();
                }

                if (hasForeignKey)
                {
                    sql = SqlServerTableCreateScriptSqlBuilder.BuildForeignKeySql(request);

                    var dtConstraintFk = ExecuteAndLog(sql, executeQuery);

                    if (dtConstraintFk == null || dtConstraintFk.Rows.Count == 0)
                    {
                        return string.Empty;
                    }

                    var expectedForeignKeys = new HashSet<string>(dtConstraint.AsEnumerable().Where(row => string.Equals(row.GetSafeString("Constraint_Type"), "FOREIGN KEY", StringComparison.OrdinalIgnoreCase)).Select(row => ReadCatalogName(row, "Constraint_Name")), StringComparer.Ordinal);
                    var returnedForeignKeys = new HashSet<string>(dtConstraintFk.AsEnumerable().Select(row => ReadCatalogName(row, "ForeignKeyName")), StringComparer.Ordinal);

                    if (!expectedForeignKeys.SetEquals(returnedForeignKeys))
                    {
                        return string.Empty;
                    }

                    foreach (var group in (dtConstraintFk?.AsEnumerable() ?? Enumerable.Empty<DataRow>()).GroupBy(dr => ReadCatalogName(dr, "ForeignKeyName"), StringComparer.Ordinal))
                    {
                        var drFirst = group.First();
                        var constraintName = ReadCatalogName(drFirst, "ForeignKeyName");
                        var thisTable = ReadCatalogName(drFirst, "ThisTable");
                        var referencedTable = ReadCatalogName(drFirst, "ReferencedTable");
                        var thisSchema = ReadCatalogName(drFirst, "ThisSchema");
                        var referencedSchema = ReadCatalogName(drFirst, "ReferencedSchema");

                        if (!string.Equals(thisSchema, request.SchemaDbo, StringComparison.Ordinal)
                            || !string.Equals(thisTable, request.SchemaName, StringComparison.Ordinal)
                            || !IsValidIdentifier(referencedSchema)
                            || !IsValidIdentifier(referencedTable)
                            || group.Any(row => !string.Equals(ReadCatalogName(row, "ThisSchema"), thisSchema, StringComparison.Ordinal)
                                                || !string.Equals(ReadCatalogName(row, "ThisTable"), thisTable, StringComparison.Ordinal)
                                                || !string.Equals(ReadCatalogName(row, "ReferencedSchema"), referencedSchema, StringComparison.Ordinal)
                                                || !string.Equals(ReadCatalogName(row, "ReferencedTable"), referencedTable, StringComparison.Ordinal)))
                        {
                            return string.Empty;
                        }

                        var onUpdateRule = drFirst.GetSafeString("OnUpdateRule").Replace("_", " ");
                        var onDeleteRule = drFirst.GetSafeString("OnDeleteRule").Replace("_", " ");
                        string thisColumns;
                        string referencedColumns;

                        if (group.Count() == 1)
                        {
                            thisColumns = QuoteIdentifier(ReadCatalogName(drFirst, "ThisColumn"));
                            referencedColumns = QuoteIdentifier(ReadCatalogName(drFirst, "ReferencedColumn"));
                        }
                        else
                        {
                            var sbThisColumns = new StringBuilder();
                            var sbReferencedColumns = new StringBuilder();

                            foreach (var drFk in group)
                            {
                                sbThisColumns.Append($"{QuoteIdentifier(ReadCatalogName(drFk, "ThisColumn"))}, ");
                                sbReferencedColumns.Append($"{QuoteIdentifier(ReadCatalogName(drFk, "ReferencedColumn"))}, ");
                            }

                            if (sbThisColumns.Length >= 2)
                            {
                                sbThisColumns.Length -= 2;
                            }

                            if (sbReferencedColumns.Length >= 2)
                            {
                                sbReferencedColumns.Length -= 2;
                            }

                            thisColumns = sbThisColumns.ToString();
                            referencedColumns = sbReferencedColumns.ToString();
                        }

                        sbScript.AppendLine($"ALTER TABLE {QuoteIdentifier(thisSchema)}.{QuoteIdentifier(thisTable)}  WITH CHECK ADD  CONSTRAINT {QuoteIdentifier(constraintName)} FOREIGN KEY({thisColumns})");
                        sbScript.AppendLine($"REFERENCES {QuoteIdentifier(referencedSchema)}.{QuoteIdentifier(referencedTable)} ({referencedColumns})");
                        sbScript.AppendLine($"ON UPDATE {onUpdateRule}");
                        sbScript.AppendLine($"ON DELETE {onDeleteRule}");
                        sbScript.AppendLine("GO");
                        sbScript.AppendLine();
                        sbScript.AppendLine($"ALTER TABLE {qualifiedTable} CHECK CONSTRAINT {QuoteIdentifier(constraintName)}");
                        sbScript.AppendLine("GO");
                        sbScript.AppendLine();
                    }
                }

                foreach (DataRow drCheck in dtConstraint?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    if (!string.Equals(drCheck.GetSafeString("Constraint_Type"), "CHECK", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    var constraintName = ReadCatalogName(drCheck, "Constraint_Name");
                    var checkClause = ReadCatalogName(drCheck, "Check_Clause");

                    sbScript.AppendLine($"ALTER TABLE {qualifiedTable} WITH CHECK ADD CONSTRAINT {QuoteIdentifier(constraintName)} CHECK ({checkClause})");
                    sbScript.AppendLine("GO");
                    sbScript.AppendLine();
                    sbScript.AppendLine($"ALTER TABLE {qualifiedTable} CHECK CONSTRAINT {QuoteIdentifier(constraintName)}");
                    sbScript.AppendLine("GO");
                    sbScript.AppendLine();
                }

                sql = SqlServerTableCreateScriptSqlBuilder.BuildTableCommentSql(request);

                var dtTableComment = ExecuteAndLog(sql, executeQuery);

                if (dtTableComment?.Rows.Count > 1)
                {
                    return string.Empty;
                }

                if (dtTableComment?.Rows.Count > 0)
                {
                    var comment = ReadCatalogName(dtTableComment.Rows[0], "Comment").Replace("'", "''");

                    sbScript.AppendLine("--Table's Comment");
                    sbScript.AppendLine($"EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'{comment}', @level0type=N'SCHEMA', @level0name={UnicodeLiteral(request.SchemaDbo)}, @level1type=N'TABLE', @level1name={UnicodeLiteral(request.SchemaName)}");
                    sbScript.AppendLine("GO");
                    sbScript.AppendLine();
                }

                var columnCommentHeader = "--Column Comment";

                foreach (DataRow drColumnComment in dtColumnComment?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    var columnName = ReadCatalogName(drColumnComment, "Column_Name");
                    var comment = ReadCatalogName(drColumnComment, "Comment").Replace("'", "''");

                    sbScript.AppendLine(columnCommentHeader);
                    sbScript.AppendLine($"EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'{comment}', @level0type=N'SCHEMA', @level0name={UnicodeLiteral(request.SchemaDbo)}, @level1type=N'TABLE', @level1name={UnicodeLiteral(request.SchemaName)}, @level2type=N'COLUMN', @level2name={UnicodeLiteral(columnName)}");
                    sbScript.AppendLine("GO");
                    sbScript.AppendLine();

                    columnCommentHeader = string.Empty;
                }
            }

            return sbScript.ToString().TrimEnd('\r', '\n');
        }

        private static bool IsLargeValueColumn(DataRow row)
        {
            var type = ReadCatalogName(row, "Data_Type").ToUpperInvariant();

            return type == "TEXT" || type == "NTEXT" || type == "IMAGE" || type == "XML"
                   || type == "GEOGRAPHY" || type == "GEOMETRY" || ReadCatalogFlag(row, "Is_Assembly_Type")
                   || ((type == "VARCHAR" || type == "NVARCHAR" || type == "VARBINARY") && ReadCatalogName(row, "Character_Maximum_Length") == "-1");
        }

        private static void AppendTableStorage(StringBuilder script, string tableDataSpace, string lobDataSpace)
        {
            script.Append(")");

            if (!string.IsNullOrEmpty(tableDataSpace))
            {
                script.Append($" ON {QuoteIdentifier(tableDataSpace)}");
            }

            if (!string.IsNullOrEmpty(lobDataSpace))
            {
                script.Append($" TEXTIMAGE_ON {QuoteIdentifier(lobDataSpace)}");
            }

            script.AppendLine();
        }

        private static string BuildSqlServerColumnDefinition(DataRow drColumn, string columnName, string lineBreak)
        {
            var dataType = ReadCatalogName(drColumn, "Data_Type");
            var nullable = string.Equals(drColumn.GetSafeString("Is_Nullable"), "NO", StringComparison.OrdinalIgnoreCase) ? " NOT NULL" : " NULL";

            if (ReadCatalogFlag(drColumn, "Is_Computed"))
            {
                var expression = ReadCatalogName(drColumn, "ComputedDefinition");

                if (string.IsNullOrWhiteSpace(expression))
                {
                    throw new InvalidCatalogIdentityException();
                }

                var persisted = ReadCatalogFlag(drColumn, "ComputedPersisted");

                return $"    {QuoteIdentifier(columnName)} AS {expression}{(persisted ? " PERSISTED" + (nullable == " NOT NULL" ? nullable : string.Empty) : string.Empty)}{lineBreak}";
            }

            if (ReadCatalogFlag(drColumn, "Is_Filestream") || ReadCatalogFlag(drColumn, "Is_Column_Set") || HasNonzeroCatalogValue(drColumn, "Xml_Collection_ID"))
            {
                throw new InvalidCatalogIdentityException();
            }

            var identity = string.Empty;

            if (ReadCatalogFlag(drColumn, "Is_Identity"))
            {
                var seed = ReadCatalogName(drColumn, "IdentitySeed");
                var increment = ReadCatalogName(drColumn, "IdentityIncrement");

                if (!System.Text.RegularExpressions.Regex.IsMatch(seed, @"^[+-]?[0-9]+$") || !System.Text.RegularExpressions.Regex.IsMatch(increment, @"^[+-]?[0-9]+$"))
                {
                    throw new InvalidCatalogIdentityException();
                }

                identity = $" IDENTITY({seed}, {increment})" + (ReadCatalogFlag(drColumn, "IdentityNotForReplication") ? " NOT FOR REPLICATION" : string.Empty);
            }

            var collation = ReadCatalogName(drColumn, "CatalogCollation");

            if (!string.IsNullOrEmpty(collation))
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(collation, @"^[A-Za-z0-9_]+$"))
                {
                    throw new InvalidCatalogIdentityException();
                }
            }

            var suffix = (ReadCatalogFlag(drColumn, "Is_User_Defined") || string.IsNullOrEmpty(collation) ? string.Empty : " COLLATE " + collation)
                         + (ReadCatalogFlag(drColumn, "Is_Sparse") ? " SPARSE" : string.Empty)
                         + identity + (ReadCatalogFlag(drColumn, "Is_RowGuidCol") ? " ROWGUIDCOL" : string.Empty) + nullable;

            if (ReadCatalogFlag(drColumn, "Is_User_Defined"))
            {
                return $"    {QuoteIdentifier(columnName)} {QuoteIdentifier(ReadCatalogName(drColumn, "TypeSchema"))}.{QuoteIdentifier(ReadCatalogName(drColumn, "TypeName"))}{suffix}{lineBreak}";
            }

            var characterMaximumLength = drColumn.GetSafeString("Character_Maximum_Length");

            switch (dataType.ToUpperInvariant())
            {
                case "NCHAR":
                case "BINARY":
                case "CHAR":
                    {
                        return $"    {QuoteIdentifier(columnName)} {QuoteIdentifier(dataType)}({characterMaximumLength}){suffix}{lineBreak}";
                    }
                case "NVARCHAR":
                case "VBINARY":
                case "VARCHAR":
                case "VARBINARY":
                    {
                        return characterMaximumLength == "-1" ? $"    {QuoteIdentifier(columnName)} {QuoteIdentifier(dataType)}(max){suffix}{lineBreak}"
                                                              : $"    {QuoteIdentifier(columnName)} {QuoteIdentifier(dataType)}({characterMaximumLength}){suffix}{lineBreak}";
                    }
                case "DECIMAL":
                case "NUMERIC":
                    {
                        return $"    {QuoteIdentifier(columnName)} {QuoteIdentifier(dataType)}({drColumn.GetSafeInt("Numeric_Precision")}, {drColumn.GetSafeInt("Numeric_Scale")}){suffix}{lineBreak}";
                    }
                case "TIME":
                case "DATETIME2":
                case "DATETIMEOFFSET":
                    {
                        return $"    {QuoteIdentifier(columnName)} {QuoteIdentifier(dataType)}({drColumn.GetSafeString("DateTime_Precision")}){suffix}{lineBreak}";
                    }
                default:
                    {
                        return $"    {QuoteIdentifier(columnName)} {QuoteIdentifier(dataType)}{suffix}{lineBreak}";
                    }
            }
        }
    }
}
