using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.Database.DdlPreview.ColumnDefinitions;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace JasonQuery.Tests.Core.Database.DdlPreview
{
    [TestClass]
    public sealed class DdlIdentifierQuotingIntegrationTests
    {
        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, (int)TableDdlOperation.Comment,
                 "COMMENT ON TABLE \"HR\".\"A_TEST\" IS 'comment';")]
        [DataRow(DataSourceType.Oracle, (int)TableDdlOperation.Drop,
                 "DROP TABLE \"HR\".\"A_TEST\";")]
        [DataRow(DataSourceType.Oracle, (int)TableDdlOperation.Rename,
                 "ALTER TABLE \"HR\".\"A_TEST\" RENAME TO \"A_TEST_NEW\";")]
        [DataRow(DataSourceType.Oracle, (int)TableDdlOperation.Truncate,
                 "TRUNCATE TABLE \"HR\".\"A_TEST\";")]
        [DataRow(DataSourceType.PostgreSql, (int)TableDdlOperation.Comment,
                 "COMMENT ON TABLE \"public\".\"A_TEST\" IS 'comment';")]
        [DataRow(DataSourceType.PostgreSql, (int)TableDdlOperation.Drop,
                 "DROP TABLE \"public\".\"A_TEST\";")]
        [DataRow(DataSourceType.PostgreSql, (int)TableDdlOperation.Rename,
                 "ALTER TABLE \"public\".\"A_TEST\" RENAME TO \"A_TEST_NEW\";")]
        [DataRow(DataSourceType.PostgreSql, (int)TableDdlOperation.Truncate,
                 "TRUNCATE TABLE \"public\".\"A_TEST\";")]
        [DataRow(DataSourceType.SqlServer, (int)TableDdlOperation.Comment,
                 "EXEC [MyDB].[sys].[sp_addextendedproperty] @name=N'MS_Description', @value=N'comment', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'A_TEST';")]
        [DataRow(DataSourceType.SqlServer, (int)TableDdlOperation.Drop,
                 "DROP TABLE [MyDB].[dbo].[A_TEST];")]
        [DataRow(DataSourceType.SqlServer, (int)TableDdlOperation.Rename,
                 "EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[A_TEST]', @newname=N'A_TEST_NEW';")]
        [DataRow(DataSourceType.SqlServer, (int)TableDdlOperation.Truncate,
                 "TRUNCATE TABLE [MyDB].[dbo].[A_TEST];")]
        [DataRow(DataSourceType.MySql, (int)TableDdlOperation.Comment,
                 "ALTER TABLE `MyDB`.`A_TEST` COMMENT = 'comment';")]
        [DataRow(DataSourceType.MySql, (int)TableDdlOperation.Drop,
                 "DROP TABLE `MyDB`.`A_TEST`;")]
        [DataRow(DataSourceType.MySql, (int)TableDdlOperation.Rename,
                 "RENAME TABLE `MyDB`.`A_TEST` TO `MyDB`.`A_TEST_NEW`;")]
        [DataRow(DataSourceType.MySql, (int)TableDdlOperation.Truncate,
                 "TRUNCATE TABLE `MyDB`.`A_TEST`;")]
        public void TableBuilder_AllOperations_ApplyIdentifierPolicy(DataSourceType dataSourceType, int operationValue, string expected)
        {
            var request = CreateTableRequest(dataSourceType, (TableDdlOperation)operationValue);

            Assert.AreEqual(expected, TableDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, (int)ColumnDdlOperation.Comment,
                 "COMMENT ON COLUMN \"HR\".\"A_TEST\".\"C1\" IS 'comment';")]
        [DataRow(DataSourceType.Oracle, (int)ColumnDdlOperation.Drop,
                 "ALTER TABLE \"HR\".\"A_TEST\" DROP COLUMN \"C1\";")]
        [DataRow(DataSourceType.Oracle, (int)ColumnDdlOperation.Rename,
                 "ALTER TABLE \"HR\".\"A_TEST\" RENAME COLUMN \"C1\" TO \"C1_NEW\";")]
        [DataRow(DataSourceType.PostgreSql, (int)ColumnDdlOperation.Comment,
                 "COMMENT ON COLUMN \"public\".\"A_TEST\".\"C1\" IS 'comment';")]
        [DataRow(DataSourceType.PostgreSql, (int)ColumnDdlOperation.Drop,
                 "ALTER TABLE \"public\".\"A_TEST\" DROP COLUMN \"C1\";")]
        [DataRow(DataSourceType.PostgreSql, (int)ColumnDdlOperation.Rename,
                 "ALTER TABLE \"public\".\"A_TEST\" RENAME COLUMN \"C1\" TO \"C1_NEW\";")]
        [DataRow(DataSourceType.SqlServer, (int)ColumnDdlOperation.Comment,
                 "EXEC [MyDB].[sys].[sp_addextendedproperty] @name=N'MS_Description', @value=N'comment', @level0type=N'SCHEMA', @level0name=N'dbo', @level1type=N'TABLE', @level1name=N'A_TEST', @level2type=N'COLUMN', @level2name=N'C1';")]
        [DataRow(DataSourceType.SqlServer, (int)ColumnDdlOperation.Drop,
                 "ALTER TABLE [MyDB].[dbo].[A_TEST] DROP COLUMN [C1];")]
        [DataRow(DataSourceType.SqlServer, (int)ColumnDdlOperation.Rename,
                 "EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[A_TEST].[C1]', @newname=N'C1_NEW', @objtype=N'COLUMN';")]
        [DataRow(DataSourceType.MySql, (int)ColumnDdlOperation.Comment,
                 "ALTER TABLE `MyDB`.`A_TEST` CHANGE COLUMN `C1` `C1` varchar(20) COMMENT 'comment';")]
        [DataRow(DataSourceType.MySql, (int)ColumnDdlOperation.Drop,
                 "ALTER TABLE `MyDB`.`A_TEST` DROP COLUMN `C1`;")]
        [DataRow(DataSourceType.MySql, (int)ColumnDdlOperation.Rename,
                 "ALTER TABLE `MyDB`.`A_TEST` CHANGE COLUMN `C1` `C1_NEW` varchar(20);")]
        public void ColumnBuilder_ExistingOperations_ApplyIdentifierPolicy(DataSourceType dataSourceType, int operationValue, string expected)
        {
            var request = CreateColumnRequest(dataSourceType, (ColumnDdlOperation)operationValue);

            Assert.AreEqual(expected, ColumnDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle,
                 "ALTER TABLE \"SYS\".\"AABBCC\" ADD \"new_column\" VARCHAR2(50) NULL;")]
        [DataRow(DataSourceType.PostgreSql,
                 "ALTER TABLE \"public\".\"AABBCC\" ADD COLUMN \"NEW_COLUMN\" varchar(50) NULL;")]
        [DataRow(DataSourceType.SqlServer,
                 "ALTER TABLE [MyDB].[dbo].[AABBCC] ADD [New_Column] nvarchar(50) NULL;")]
        [DataRow(DataSourceType.MySql,
                 "ALTER TABLE `MyDB`.`AABBCC` ADD COLUMN `New_Column` varchar(50) NULL;")]
        public void AddColumnBuilder_AppliesIdentifierPolicy(DataSourceType dataSourceType, string expected)
        {
            var request = CreateAddRequest(dataSourceType);
            var result = ColumnAddSqlBuilder.Build(request);

            Assert.IsTrue(result.Succeeded, result.ErrorMessage);
            Assert.AreEqual(expected, result.Sql);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, "\"Mixed Schema\"", "\"Mixed Table\"", "\"Mixed Column\"",
                 "COMMENT ON COLUMN \"Mixed Schema\".\"Mixed Table\".\"Mixed Column\" IS 'comment';")]
        [DataRow(DataSourceType.PostgreSql, "\"Mixed Schema\"", "\"Mixed Table\"", "\"Mixed Column\"",
                 "COMMENT ON COLUMN \"Mixed Schema\".\"Mixed Table\".\"Mixed Column\" IS 'comment';")]
        [DataRow(DataSourceType.SqlServer, "[Mixed Schema]", "[Mixed Table]", "[Mixed Column]",
                 "EXEC [MyDB].[sys].[sp_addextendedproperty] @name=N'MS_Description', @value=N'comment', @level0type=N'SCHEMA', @level0name=N'Mixed Schema', @level1type=N'TABLE', @level1name=N'Mixed Table', @level2type=N'COLUMN', @level2name=N'Mixed Column';")]
        [DataRow(DataSourceType.MySql, "`Mixed Schema`", "`Mixed Table`", "`Mixed Column`",
                 "ALTER TABLE `Mixed Schema`.`Mixed Table` CHANGE COLUMN `Mixed Column` `Mixed Column` varchar(20) COMMENT 'comment';")]
        public void ColumnComment_WithExplicitDelimitedNames_PreservesCaseAndSpaces(DataSourceType dataSourceType, string schemaName, string tableName, string columnName, string expected)
        {
            var request = CreateColumnRequest(dataSourceType, ColumnDdlOperation.Comment);

            request.SchemaName = schemaName;
            request.SchemaDatabase = dataSourceType == DataSourceType.MySql ? schemaName : "MyDB";
            request.TableName = tableName;
            request.ColumnName = columnName;

            Assert.AreEqual(expected, ColumnDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, "MixedSchema", "MixedTable",
                 "DROP TABLE \"MixedSchema\".\"MixedTable\";")]
        [DataRow(DataSourceType.PostgreSql, "MixedSchema", "MixedTable",
                 "DROP TABLE \"MixedSchema\".\"MixedTable\";")]
        [DataRow(DataSourceType.SqlServer, "MixedSchema", "MixedTable",
                 "DROP TABLE [MyDB].[MixedSchema].[MixedTable];")]
        [DataRow(DataSourceType.MySql, "MixedDatabase", "MixedTable",
                 "DROP TABLE `MixedDatabase`.`MixedTable`;")]
        public void TableBuilder_WithRawMixedCaseMetadata_PreservesExactCase(DataSourceType dataSourceType, string schemaName, string tableName, string expected)
        {
            var request = CreateTableRequest(dataSourceType, TableDdlOperation.Drop);

            if (dataSourceType == DataSourceType.MySql)
            {
                request.SchemaDatabase = schemaName;
            }
            else
            {
                request.SchemaName = schemaName;
            }

            request.TableName = tableName;

            Assert.AreEqual(expected, TableDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, "MixedColumn",
                 "ALTER TABLE \"HR\".\"A_TEST\" DROP COLUMN \"MixedColumn\";")]
        [DataRow(DataSourceType.PostgreSql, "MixedColumn",
                 "ALTER TABLE \"public\".\"A_TEST\" DROP COLUMN \"MixedColumn\";")]
        [DataRow(DataSourceType.SqlServer, "MixedColumn",
                 "ALTER TABLE [MyDB].[dbo].[A_TEST] DROP COLUMN [MixedColumn];")]
        [DataRow(DataSourceType.MySql, "MixedColumn",
                 "ALTER TABLE `MyDB`.`A_TEST` DROP COLUMN `MixedColumn`;")]
        public void ColumnBuilder_WithRawMixedCaseMetadata_PreservesExactCase(DataSourceType dataSourceType, string columnName, string expected)
        {
            var request = CreateColumnRequest(dataSourceType, ColumnDdlOperation.Drop);

            request.ColumnName = columnName;

            Assert.AreEqual(expected, ColumnDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Safety")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, "C1", "C1")]
        [DataRow(DataSourceType.PostgreSql, "c1", "c1")]
        [DataRow(DataSourceType.SqlServer, "C1", "[C1]")]
        [DataRow(DataSourceType.MySql, "C1", "`C1`")]
        public void ColumnRename_ToEquivalentName_ReturnsEmpty(DataSourceType dataSourceType, string currentName, string newName)
        {
            var request = CreateColumnRequest(dataSourceType, ColumnDdlOperation.Rename);

            request.ColumnName = currentName;
            request.NewColumnName = newName;

            Assert.AreEqual(string.Empty, ColumnDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Safety")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, "A_TEST", "A_TEST")]
        [DataRow(DataSourceType.PostgreSql, "a_test", "a_test")]
        [DataRow(DataSourceType.SqlServer, "A_TEST", "[A_TEST]")]
        [DataRow(DataSourceType.MySql, "A_TEST", "`A_TEST`")]
        public void TableRename_ToEquivalentName_ReturnsEmpty(DataSourceType dataSourceType, string currentName, string newName)
        {
            var request = CreateTableRequest(dataSourceType, TableDdlOperation.Rename);

            request.TableName = currentName;
            request.NewTableName = newName;

            Assert.AreEqual(string.Empty, TableDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        public void TableRename_PostgreSql_CaseOnlyChange_PreservesInputCase()
        {
            var request = CreateTableRequest
            (
                DataSourceType.PostgreSql,
                TableDdlOperation.Rename
            );

            request.TableName = "a_test";
            request.NewTableName = "A_test";

            Assert.AreEqual
            (
                "ALTER TABLE \"public\".\"a_test\" RENAME TO \"A_test\";",
                TableDdlSqlBuilder.Build(request)
            );
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        public void TableRename_Oracle_CaseOnlyChange_PreservesInputCase()
        {
            var request = CreateTableRequest
            (
                DataSourceType.Oracle,
                TableDdlOperation.Rename
            );

            request.TableName = "A_TEST";
            request.NewTableName = "a_test";

            Assert.AreEqual
            (
                "ALTER TABLE \"HR\".\"A_TEST\" RENAME TO \"a_test\";",
                TableDdlSqlBuilder.Build(request)
            );
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, "MixedTable", "new_table",
                 "ALTER TABLE \"HR\".\"MixedTable\" RENAME TO \"new_table\";")]
        [DataRow(DataSourceType.PostgreSql, "MixedTable", "NEW_TABLE",
                 "ALTER TABLE \"public\".\"MixedTable\" RENAME TO \"NEW_TABLE\";")]
        [DataRow(DataSourceType.SqlServer, "MixedTable", "New_Table",
                 "EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[MixedTable]', @newname=N'New_Table';")]
        [DataRow(DataSourceType.MySql, "MixedTable", "New_Table",
                 "RENAME TABLE `MyDB`.`MixedTable` TO `MyDB`.`New_Table`;")]
        public void TableRename_ExistingAndNewNamesUseDifferentPolicies(DataSourceType dataSourceType, string existingName, string newName, string expected)
        {
            var request = CreateTableRequest(dataSourceType, TableDdlOperation.Rename);

            request.TableName = existingName;
            request.NewTableName = newName;

            Assert.AreEqual(expected, TableDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("DdlPreview")]
        [DataRow(DataSourceType.Oracle, "MixedColumn", "new_column",
                 "ALTER TABLE \"HR\".\"A_TEST\" RENAME COLUMN \"MixedColumn\" TO \"new_column\";")]
        [DataRow(DataSourceType.PostgreSql, "MixedColumn", "NEW_COLUMN",
                 "ALTER TABLE \"public\".\"A_TEST\" RENAME COLUMN \"MixedColumn\" TO \"NEW_COLUMN\";")]
        [DataRow(DataSourceType.SqlServer, "MixedColumn", "New_Column",
                 "EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[A_TEST].[MixedColumn]', @newname=N'New_Column', @objtype=N'COLUMN';")]
        [DataRow(DataSourceType.MySql, "MixedColumn", "New_Column",
                 "ALTER TABLE `MyDB`.`A_TEST` CHANGE COLUMN `MixedColumn` `New_Column` varchar(20);")]
        public void ColumnRename_ExistingAndNewNamesUseDifferentPolicies(DataSourceType dataSourceType, string existingName, string newName, string expected)
        {
            var request = CreateColumnRequest(dataSourceType, ColumnDdlOperation.Rename);

            request.ColumnName = existingName;
            request.NewColumnName = newName;

            Assert.AreEqual(expected, ColumnDdlSqlBuilder.Build(request));
        }

        //SQL Server catalog names used by the integrated replay fixture.
        [TestMethod]
        [TestCategory("GF1C1")]
        [DataRow((int)TableDdlOperation.Comment, "EXEC [JQ_V14ab.Source]]20261210].[sys].[sp_addextendedproperty] @name=N'MS_Description', @value=N'comment', @level0type=N'SCHEMA', @level0name=N'Sales.Dept]', @level1type=N'TABLE', @level1name=N'Order]Detail';")]
        [DataRow((int)TableDdlOperation.Drop, "DROP TABLE [JQ_V14ab.Source]]20261210].[Sales.Dept]]].[Order]]Detail];")]
        [DataRow((int)TableDdlOperation.Rename, "EXEC [JQ_V14ab.Source]]20261210].[sys].[sp_rename] @objname=N'[Sales.Dept]]].[Order]]Detail]', @newname=N'A_TEST_NEW';")]
        [DataRow((int)TableDdlOperation.Truncate, "TRUNCATE TABLE [JQ_V14ab.Source]]20261210].[Sales.Dept]]].[Order]]Detail];")]
        public void GF1C_TableBuilderPreservesReplayFixtureIdentity(int operation, string expected)
        {
            var request = CreateTableRequest(DataSourceType.SqlServer, (TableDdlOperation)operation);

            request.SchemaDatabase = "JQ_V14ab.Source]20261210";
            request.SchemaName = "Sales.Dept]";
            request.TableName = "Order]Detail";

            Assert.AreEqual(expected, TableDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("GF1C1")]
        [DataRow((int)ColumnDdlOperation.Comment, "EXEC [JQ_V14ab.Source]]20261210].[sys].[sp_addextendedproperty] @name=N'MS_Description', @value=N'comment', @level0type=N'SCHEMA', @level0name=N'Sales.Dept]', @level1type=N'TABLE', @level1name=N'Order]Detail', @level2type=N'COLUMN', @level2name=N'Key]ID';")]
        [DataRow((int)ColumnDdlOperation.Rename, "EXEC [JQ_V14ab.Source]]20261210].[sys].[sp_rename] @objname=N'[Sales.Dept]]].[Order]]Detail].[Key]]ID]', @newname=N'C1_NEW', @objtype=N'COLUMN';")]
        [DataRow((int)ColumnDdlOperation.Drop, "ALTER TABLE [JQ_V14ab.Source]]20261210].[Sales.Dept]]].[Order]]Detail] DROP COLUMN [Key]]ID];")]
        public void GF1C_ColumnBuilderPreservesReplayFixtureIdentity(int operation, string expected)
        {
            var request = CreateColumnRequest(DataSourceType.SqlServer, (ColumnDdlOperation)operation);

            request.SchemaDatabase = "JQ_V14ab.Source]20261210";
            request.SchemaName = "Sales.Dept]";
            request.TableName = "Order]Detail";
            request.ColumnName = "Key]ID";

            Assert.AreEqual(expected, ColumnDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("GF1C1")]
        public void GF1C_AddColumnBuilderPreservesReplayFixtureIdentity()
        {
            var request = CreateAddRequest(DataSourceType.SqlServer);

            request.SchemaDatabase = "JQ_V14ab.Source]20261210";
            request.SchemaName = "Sales.Dept]";
            request.TableName = "Order]Detail";

            var result = ColumnAddSqlBuilder.Build(request);

            Assert.IsTrue(result.Succeeded, result.ErrorMessage);
            Assert.AreEqual("ALTER TABLE [JQ_V14ab.Source]]20261210].[Sales.Dept]]].[Order]]Detail] ADD [New_Column] nvarchar(50) NULL;", result.Sql);
        }

        //The writable fixture has a semicolon inside a bracket-delimited database identifier.
        //These tests never open a connection or execute DDL.
        [TestMethod]
        [TestCategory("GF2A")]
        [DataRow((int)TableDdlOperation.Comment)]
        [DataRow((int)TableDdlOperation.Rename)]
        [DataRow((int)TableDdlOperation.Drop)]
        [DataRow((int)TableDdlOperation.Truncate)]
        public void GF2A_TableShapeAcceptsSemicolonInsideDatabaseIdentifier(int operationValue)
        {
            var operation = (TableDdlOperation)operationValue;
            var request = CreateTableRequest(DataSourceType.SqlServer, operation);

            request.SchemaDatabase = "JQ_GF1.Write];20261210";
            request.SchemaName = "Sales.Dept]";
            request.TableName = "Order]Detail";

            var sql = TableDdlSqlBuilder.Build(request);

            Assert.IsTrue(sql.Contains("[JQ_GF1.Write]];20261210]"), sql);
            Assert.IsTrue(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.SqlServer, operation, sql), sql);
        }

        [TestMethod]
        [TestCategory("GF2A")]
        [DataRow((int)ColumnDdlOperation.Comment)]
        [DataRow((int)ColumnDdlOperation.Rename)]
        [DataRow((int)ColumnDdlOperation.Drop)]
        public void GF2A_ColumnShapeAcceptsSemicolonInsideDatabaseIdentifier(int operationValue)
        {
            var operation = (ColumnDdlOperation)operationValue;
            var request = CreateColumnRequest(DataSourceType.SqlServer, operation);

            request.SchemaDatabase = "JQ_GF1.Write];20261210";
            request.SchemaName = "Sales.Dept]";
            request.TableName = "Order]Detail";
            request.ColumnName = "Key]ID";

            var sql = ColumnDdlSqlBuilder.Build(request);

            Assert.IsTrue(sql.Contains("[JQ_GF1.Write]];20261210]"), sql);
            Assert.IsTrue(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.SqlServer, operation, sql), sql);
        }

        [TestMethod]
        [TestCategory("GF2A")]
        public void GF2A_DelimitedNewTableNamePreservesClosingBracket()
        {
            var request = CreateTableRequest(DataSourceType.SqlServer, TableDdlOperation.Rename);

            request.TableName = "Rename]Me";
            request.NewTableName = "[Rename]]Me2]";

            Assert.AreEqual("EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[Rename]]Me]', @newname=N'Rename]Me2';", TableDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("GF2A")]
        public void GF2A_DelimitedNewColumnNamePreservesClosingBracketAndAmpersand()
        {
            var request = CreateColumnRequest(DataSourceType.SqlServer, ColumnDdlOperation.Rename);

            request.ColumnName = "Key]ID";
            request.NewColumnName = "[Key]]ID2]";

            Assert.AreEqual("EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[A_TEST].[Key]]ID]', @newname=N'Key]ID2', @objtype=N'COLUMN';", ColumnDdlSqlBuilder.Build(request));

            request.ColumnName = "R&D";
            request.NewColumnName = "[R&D2]";

            Assert.AreEqual("EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[A_TEST].[R&D]', @newname=N'R&D2', @objtype=N'COLUMN';", ColumnDdlSqlBuilder.Build(request));
        }

        [TestMethod]
        [TestCategory("GF2A")]
        public void GF2A_StatementOutsideIdentifierRemainsRejected()
        {
            const string table = "[JQ_GF1.Write]];20261210].[Sales.Dept]]].[Order]]Detail]";

            var tableSql = "DROP TABLE " + table + ";";
            var columnSql = "ALTER TABLE " + table + " DROP COLUMN [Key]]ID];";

            Assert.IsFalse(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.SqlServer, TableDdlOperation.Drop, tableSql + " SELECT 1;"));
            Assert.IsFalse(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.SqlServer, ColumnDdlOperation.Drop, columnSql + " SELECT 1;"));
            Assert.IsFalse(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.SqlServer, ColumnDdlOperation.Drop, tableSql));
        }

        [TestMethod]
        [TestCategory("GF2A")]
        public void GF2A_DevartParserPreservesAllEightFixtureStatements()
        {
            //Use the same provider parser as SqlServerReader without adding a project reference.
            var scriptType = System.Type.GetType("Devart.Data.SqlServer.SqlScript, Devart.Data.SqlServer", true);
            var statementsProperty = scriptType.GetProperty("Statements");

            Assert.IsNotNull(statementsProperty);

            const string database = "JQ_GF1.Write];20261210";
            const string schema = "Sales.Dept]";
            const string table = "Order]Detail";

            var sqls = new System.Collections.Generic.List<string>();

            foreach (var operation in new[] { TableDdlOperation.Comment, TableDdlOperation.Rename, TableDdlOperation.Drop, TableDdlOperation.Truncate })
            {
                var request = CreateTableRequest(DataSourceType.SqlServer, operation);

                request.SchemaDatabase = database;
                request.SchemaName = schema;
                request.TableName = table;

                sqls.Add(TableDdlSqlBuilder.Build(request));
            }

            foreach (var operation in new[] { ColumnDdlOperation.Comment, ColumnDdlOperation.Rename, ColumnDdlOperation.Drop })
            {
                var request = CreateColumnRequest(DataSourceType.SqlServer, operation);

                request.SchemaDatabase = database;
                request.SchemaName = schema;
                request.TableName = table;
                request.ColumnName = "Key]ID";

                sqls.Add(ColumnDdlSqlBuilder.Build(request));
            }

            var addRequest = CreateAddRequest(DataSourceType.SqlServer);

            addRequest.SchemaDatabase = database;
            addRequest.SchemaName = schema;
            addRequest.TableName = table;

            var result = ColumnAddSqlBuilder.Build(addRequest);

            Assert.IsTrue(result.Succeeded, result.ErrorMessage);

            sqls.Add(result.Sql);

            foreach (var sql in sqls)
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(sql));

                using (var script = (System.IDisposable)System.Activator.CreateInstance(scriptType, new object[] { sql }))
                {
                    var statements = statementsProperty.GetValue(script, null);
                    var count = (int)statements.GetType().GetProperty("Count").GetValue(statements, null);

                    Assert.AreEqual(1, count, sql);

                    var item = statements.GetType().GetProperty("Item", new[] { typeof(int) });

                    Assert.IsNotNull(item, "Provider statement indexer was not available.");

                    var statement = item.GetValue(statements, new object[] { 0 });
                    var text = (string)statement.GetType().GetProperty("Text").GetValue(statement, null);

                    System.Console.WriteLine("Original: " + sql + "\r\nParsed: " + text);

                    Assert.IsTrue(string.Equals(sql.TrimEnd(), text.TrimEnd(), System.StringComparison.Ordinal) || string.Equals(sql.TrimEnd().TrimEnd(';'), text.TrimEnd(), System.StringComparison.Ordinal), sql + " / Parsed: " + text);
                }
            }
        }

        [TestMethod]
        [TestCategory("GF2B")]
        public void GF2B_RawRenameNamesReachExistingBuildersWithoutChangingIdentity()
        {
            var table = CreateTableRequest(DataSourceType.SqlServer, TableDdlOperation.Rename);

            table.TableName = "Rename]Me";
            table.NewTableName = DdlIdentifierQuotingPolicy.EncodeSqlServerRawRenameName("Rename]Me2");

            Assert.AreEqual("[Rename]]Me2]", table.NewTableName);
            Assert.AreEqual("EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[Rename]]Me]', @newname=N'Rename]Me2';", TableDdlSqlBuilder.Build(table));

            var column = CreateColumnRequest(DataSourceType.SqlServer, ColumnDdlOperation.Rename);

            column.ColumnName = "Key]ID";
            column.NewColumnName = DdlIdentifierQuotingPolicy.EncodeSqlServerRawRenameName("Key]ID2");

            Assert.AreEqual("EXEC [MyDB].[sys].[sp_rename] @objname=N'[dbo].[A_TEST].[Key]]ID]', @newname=N'Key]ID2', @objtype=N'COLUMN';", ColumnDdlSqlBuilder.Build(column));

            foreach (var name in new[] { "R&D2", "Order Detail", "O'Brien", "業務資料" })
            {
                var encoded = DdlIdentifierQuotingPolicy.EncodeSqlServerRawRenameName(name);

                Assert.IsFalse(string.IsNullOrEmpty(encoded), name);
                Assert.AreEqual(name, DdlIdentifierQuotingPolicy.GetNewIdentifierValue(DataSourceType.SqlServer, encoded));

                column.NewColumnName = encoded;

                Assert.Contains("@newname=N'" + name.Replace("'", "''") + "'", ColumnDdlSqlBuilder.Build(column));
            }

            column.NewColumnName = DdlIdentifierQuotingPolicy.EncodeSqlServerRawRenameName(column.ColumnName);
            Assert.AreEqual(string.Empty, ColumnDdlSqlBuilder.Build(column));
        }

        [TestMethod]
        [TestCategory("GF2B")]
        public void GF2B_RawRenameRejectsUnqualifiedInputsWithoutChangingLegacyApi()
        {
            foreach (var name in new[] { null, "", " ", "a;name", "a--b", "a/*b", "a*/b", "a\r\nb", "a\0b", "a\tb", " name", "name ", "[Orders]", new string('x', 129) })
            {
                Assert.AreEqual(string.Empty, DdlIdentifierQuotingPolicy.EncodeSqlServerRawRenameName(name), name);
            }

            Assert.AreEqual("[Key]]ID2]", DdlIdentifierQuotingPolicy.QuoteNewIdentifier(DataSourceType.SqlServer, "[Key]]ID2]"));
            Assert.AreEqual(string.Empty, DdlIdentifierQuotingPolicy.QuoteNewIdentifier(DataSourceType.SqlServer, "Key]ID2"));
        }

        [TestMethod]
        [TestCategory("GF2B")]
        public void GF2B_QualifiedSqlServerShapeDoesNotAuthorizeAdditionalStatements()
        {
            const string table = "[JQ_GF1.Write]];20261210].[Sales.Dept]]].[Order]]Detail]";

            var drop = "DROP TABLE " + table + ";";
            var column = "ALTER TABLE " + table + " DROP COLUMN [Key]]ID];";

            Assert.IsTrue(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.SqlServer, TableDdlOperation.Drop, drop));
            Assert.IsTrue(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.SqlServer, ColumnDdlOperation.Drop, column));
            Assert.IsFalse(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.SqlServer, TableDdlOperation.Drop, drop + " SELECT 1;"));
            Assert.IsFalse(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.SqlServer, ColumnDdlOperation.Drop, column + " SELECT 1;"));
            Assert.IsFalse(NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.SqlServer, TableDdlOperation.Drop, "DROP TABLE [broken; SELECT 1;"));
        }

        private static TableDdlRequest CreateTableRequest(DataSourceType dataSourceType, TableDdlOperation operation)
        {
            return new TableDdlRequest
            {
                DataSourceType = dataSourceType,
                Operation = operation,
                SchemaDatabase = "MyDB",
                SchemaName = dataSourceType == DataSourceType.Oracle ? "HR" : dataSourceType == DataSourceType.SqlServer ? "dbo" : "public",
                TableName = "A_TEST",
                NewTableName = "A_TEST_NEW",
                Comment = "comment"
            };
        }

        private static ColumnDdlRequest CreateColumnRequest(DataSourceType dataSourceType, ColumnDdlOperation operation)
        {
            return new ColumnDdlRequest
            {
                DataSourceType = dataSourceType,
                Operation = operation,
                SchemaDatabase = "MyDB",
                SchemaName = dataSourceType == DataSourceType.Oracle ? "HR" : dataSourceType == DataSourceType.SqlServer ? "dbo" : "public",
                TableName = "A_TEST",
                ColumnName = "C1",
                NewColumnName = "C1_NEW",
                ColumnType = "varchar(20)",
                Comment = "comment"
            };
        }

        private static ColumnAddRequest CreateAddRequest(DataSourceType dataSourceType)
        {
            var typeDefinition = ColumnTypeCatalog.GetDefault(dataSourceType);

            return new ColumnAddRequest
            {
                DataSourceType = dataSourceType,
                SchemaDatabase = "MyDB",
                SchemaName = dataSourceType == DataSourceType.Oracle ? "SYS" : dataSourceType == DataSourceType.SqlServer ? "dbo" : "public",
                TableName = dataSourceType == DataSourceType.PostgreSql ? "AABBCC" : "AABBCC",
                Column = new ColumnDefinition
                {
                    ColumnName = dataSourceType == DataSourceType.Oracle ? "new_column" : dataSourceType == DataSourceType.PostgreSql ? "NEW_COLUMN" : "New_Column",
                    TypeKey = typeDefinition.Key,
                    Parameter1 = typeDefinition.DefaultParameter1,
                    Parameter2 = typeDefinition.DefaultParameter2,
                    NullAllowed = true,
                    DefaultValueKind = ColumnDefaultValueKind.None
                }
            };
        }
    }
}
