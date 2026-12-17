using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.CreateScript.SqlServer;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Index;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Module;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.CreateScript.Table;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.Core.Database.CreateScript.SqlServer
{
    [TestClass]
    public sealed class SqlServerTableCreateScriptVersionCompatibilityTests
    {
        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("CreateScript")]
        [TestCategory("SqlServer")]
        public void SqlServer2016_PrimaryKeyMetadataSql_DoesNotReferenceOptimizeColumn()
        {
            var request = CreateRequest(13);

            var sql = SqlServerTableCreateScriptSqlBuilder.BuildPrimaryKeyWithSql(request, "PK_CustomerInfo");

            AssertDoesNotContain(sql.ToLowerInvariant(), "i.optimize_for_sequential_key");

            Assert.Contains("CAST(0 AS bit) AS Optimize_For_Sequential_Key", sql);
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("CreateScript")]
        [TestCategory("SqlServer")]
        public void SqlServer2019_PrimaryKeyMetadataSql_ReferencesOptimizeColumn()
        {
            var request = CreateRequest(15);

            var sql = SqlServerTableCreateScriptSqlBuilder.BuildPrimaryKeyWithSql(request, "PK_CustomerInfo");

            Assert.Contains("i.optimize_for_sequential_key", sql.ToLowerInvariant());

            AssertDoesNotContain(sql, "CAST(0 AS bit) AS Optimize_For_Sequential_Key");
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("CreateScript")]
        [TestCategory("SqlServer")]
        public void SqlServer2016_CreateScript_DoesNotEmitOptimizeOption()
        {
            var request = CreateRequest(13);

            var script = SqlServerTableCreateScriptAssembler.Build
            (
                request,
                CreateMetadataExecutor(optimizeForSequentialKey: true)
            );

            Assert.Contains("ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON", script);

            AssertDoesNotContain(script, "OPTIMIZE_FOR_SEQUENTIAL_KEY");
        }

        [TestMethod]
        [TestCategory("Regression")]
        [TestCategory("CreateScript")]
        [TestCategory("SqlServer")]
        public void SqlServer2019_CreateScript_EmitsOptimizeOption()
        {
            var request = CreateRequest(15);

            var script = SqlServerTableCreateScriptAssembler.Build
            (
                request,
                CreateMetadataExecutor(optimizeForSequentialKey: true)
            );

            Assert.Contains("ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = ON", script);
        }

        [TestMethod]
        public void V14a_A01_RawIdentifierPreservesLiteralBrackets()
        {
            Assert.AreEqual("[A]]B]", DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, "A]B"));
            Assert.AreEqual("[[Orders]]]", DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, "[Orders]"));
            Assert.AreEqual("[Sales.Dept]", DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, "Sales.Dept"));
        }

        [TestMethod]
        public void V14a_A02_TableCatalogSeparatesDatabaseIdentifierFromUnicodeLiterals()
        {
            var request = CreateIdentityRequest("Tables", "QA.DB]", "業務'部", "O'Brien");
            var sql = SqlServerTableCreateScriptSqlBuilder.BuildTableObjectInfoSql(request);

            Assert.Contains("[QA.DB]]].sys.", sql);
            Assert.Contains("N'業務''部'", sql);
            Assert.Contains("N'O''Brien'", sql);
        }

        [TestMethod]
        public void V14a_A03_ModuleCatalogSeparatesDatabaseIdentifierFromUnicodeLiterals()
        {
            var request = CreateIdentityRequest("Views", "QA.DB]", "業務'部", "O'Brien");
            var sql = SqlServerModuleCreateScriptSqlBuilder.BuildModuleDefinitionSql(request, "V");

            Assert.Contains("[QA.DB]]].sys.", sql);
            Assert.Contains("N'業務''部'", sql);
            Assert.Contains("N'O''Brien'", sql);
        }

        [TestMethod]
        public void V14a_A04_TableAssemblerEscapesEveryRawIdentifier()
        {
            var request = CreateIdentityRequest("Tables", "MyDB", "Sales]Dept", "Order]Detail");
            var executor = CreateMetadataExecutor(optimizeForSequentialKey: false);

            var script = SqlServerTableCreateScriptAssembler.Build(request, sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows[0]["Column_Name"] = "Key]ID";
                }

                if (Contains(sql, "---Get Table Constraint Info"))
                {
                    table.Rows[0]["Column_Name"] = "Key]ID";
                    table.Rows[0]["Constraint_Name"] = "PK]Detail";
                }

                if (Contains(sql, "---Get Table Primary Key Info"))
                {
                    table.Rows[0]["GroupName"] = "FG]Data";
                }

                if (Contains(sql, "---Get Table Primary Key Column Order"))
                {
                    table.Rows[0]["Column_Name"] = "Key]ID";
                }

                return table;
            });

            Assert.Contains("-- DROP TABLE [Sales]]Dept].[Order]]Detail];", script);
            Assert.Contains("CREATE TABLE [Sales]]Dept].[Order]]Detail]", script);
            Assert.Contains("[Key]]ID]", script);
            Assert.Contains("CONSTRAINT [PK]]Detail]", script);
            Assert.Contains("ON [FG]]Data]", script);
        }

        [TestMethod]
        public void V14a_A05_ForeignKeyUsesReferencedSchemaNotSourceSchema()
        {
            var request = CreateIdentityRequest("Tables", "MyDB", "sales", "CustomerInfo");
            var executor = CreateMetadataExecutor(optimizeForSequentialKey: false);

            var script = SqlServerTableCreateScriptAssembler.Build(request, sql =>
            {
                if (Contains(sql, "---Get Table Foreign Key Info"))
                {
                    var foreignKeys = new DataTable();

                    foreach (var name in new[] { "ForeignKeyName", "ThisTable", "ThisColumn", "ReferencedTable", "ReferencedColumn", "OnUpdateRule", "OnDeleteRule", "ThisSchema", "ReferencedSchema" })
                    {
                        foreignKeys.Columns.Add(name, typeof(string));
                    }

                    foreignKeys.Rows.Add("FK_Customer", "CustomerInfo", "CustomerID", "Customer", "ID", "NO_ACTION", "NO_ACTION", "sales", "archive");
                    return foreignKeys;
                }

                var table = executor(sql);

                if (Contains(sql, "---Get Table Constraint Info"))
                {
                    table.Rows.Add("CustomerID", 1, "FK_Customer", "FOREIGN KEY", DBNull.Value);
                }

                return table;
            });

            Assert.Contains("REFERENCES [archive].[Customer]", script);

            AssertDoesNotContain(script, "REFERENCES [sales].[Customer]");
        }

        [TestMethod]
        public void V14a_A06_PrimaryKeyMetadataIsScopedToVerifiedObjectId()
        {
            var request = CreateRequest(15);

            AssertObjectIdPredicate(SqlServerTableCreateScriptSqlBuilder.BuildPrimaryKeyWithSql(request, "PK_CustomerInfo"));
            AssertObjectIdPredicate(SqlServerTableCreateScriptSqlBuilder.BuildPrimaryKeyColumnOrderSql(request, "PK_CustomerInfo"));
        }

        [TestMethod]
        public void V14a_A07_IndexSortMetadataIsScopedToVerifiedObjectId()
        {
            var request = CreateRequest(15);

            AssertObjectIdPredicate(SqlServerTableCreateScriptSqlBuilder.BuildIndexSortDirectionSql(request, "IX_Shared", "1"));
            AssertObjectIdPredicate(SqlServerIndexCreateScriptSqlBuilder.BuildIndexSortDirectionSql(request, "IX_Shared", "1"));
        }

        [TestMethod]
        public void V14a_A08_TableCommentUsesDatabaseObjectAndDescriptionIdentity()
        {
            var request = CreateIdentityRequest("Tables", "QA.DB]", "sales", "CustomerInfo");
            var sql = SqlServerTableCreateScriptSqlBuilder.BuildTableCommentSql(request);

            Assert.Contains("[QA.DB]]].sys.", sql);

            AssertObjectIdPredicate(sql);

            Assert.Contains("MS_Description", sql);
        }

        [TestMethod]
        public void V14a_A09_MissingTableIdentityDoesNotPublishDdl()
        {
            var request = CreateRequest(15);
            var executor = CreateMetadataExecutor(optimizeForSequentialKey: false);
            var calls = 0;

            var script = SqlServerTableCreateScriptAssembler.Build(request, sql =>
            {
                calls++;
                return Contains(sql, "---Get Table Object Info") ? CreateObjectInfoTable().Clone() : executor(sql);
            });

            Assert.AreEqual(string.Empty, script);
            Assert.AreEqual(1, calls);
        }

        [TestMethod]
        public void V14a_A10_AmbiguousModuleIdentityDoesNotPublishFirstDefinition()
        {
            var request = CreateIdentityRequest("Views", "MyDB", "sales", "CustomerView");
            var modules = CreateObjectInfoTable();

            modules.Columns.Add("Definition", typeof(string));

            modules.Rows[0]["Definition"] = "CREATE VIEW sales.CustomerView AS SELECT 1 AS id";
            modules.Rows.Add(101, DateTime.Now, DateTime.Now, "CREATE VIEW archive.CustomerView AS SELECT 2 AS id");

            var script = SqlServerModuleCreateScriptAssembler.Build(request, sql => modules, "V", "View");

            Assert.AreEqual(string.Empty, script);
        }

        [TestMethod]
        public void V14a_A11_TableRejectsMismatchedObjectIdBeforeAdditionalQueries()
        {
            var calls = 0;
            var request = CreateRequest(15);

            var script = SqlServerTableCreateScriptAssembler.Build(request, sql =>
            {
                calls++;

                var table = CreateObjectInfoTable();

                table.Rows[0]["Object_ID"] = 999;

                return table;
            });

            Assert.AreEqual(string.Empty, script);
            Assert.AreEqual(1, calls);
        }

        [TestMethod]
        public void V14a_A12_TableUsesVerifiedCatalogNameWithoutRemovingEmbeddedSchemaText()
        {
            var request = CreateIdentityRequest("Tables", "MyDB", "dbo", "dbo.report.dbo.Customer");
            var executor = CreateMetadataExecutor(false);

            var script = SqlServerTableCreateScriptAssembler.Build(request, sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Object Info"))
                {
                    Assert.Contains("o.Object_ID = 100", sql);
                    Assert.Contains("N'report.dbo.Customer'", sql);

                    table.Columns.Add("Name", typeof(string));
                    table.Rows[0]["Name"] = "report.dbo.Customer";
                }

                return table;
            });

            Assert.Contains("CREATE TABLE [dbo].[report.dbo.Customer]", script);
        }

        [TestMethod]
        public void V14a_A13_ForeignKeyWithMissingReferencedSchemaDoesNotPublishDdl()
        {
            var request = CreateIdentityRequest("Tables", "MyDB", "sales", "CustomerInfo");
            var executor = CreateMetadataExecutor(false);

            var script = SqlServerTableCreateScriptAssembler.Build(request, sql =>
            {
                if (Contains(sql, "---Get Table Foreign Key Info"))
                {
                    var foreignKeys = new DataTable();

                    foreach (var name in new[] { "ForeignKeyName", "ThisTable", "ThisColumn", "ReferencedTable", "ReferencedColumn", "OnUpdateRule", "OnDeleteRule", "ThisSchema", "ReferencedSchema" })
                    {
                        foreignKeys.Columns.Add(name, typeof(string));
                    }

                    foreignKeys.Rows.Add("FK_Customer", "CustomerInfo", "CustomerID", "Customer", "ID", "NO_ACTION", "NO_ACTION", "sales", DBNull.Value);
                    return foreignKeys;
                }

                var table = executor(sql);

                if (Contains(sql, "---Get Table Constraint Info"))
                {
                    table.Rows.Add("CustomerID", 1, "FK_Customer", "FOREIGN KEY", DBNull.Value);
                }

                return table;
            });

            Assert.AreEqual(string.Empty, script);
        }

        [TestMethod]
        public void V14a_A14_DispatcherPreservesEscapedClosingBracketIdentifiers()
        {
            var request = CreateIdentityRequest("Tables", "MyDB", "Sales]Dept", "Order]Detail");
            var executor = CreateMetadataExecutor(false);
            var script = SqlServerCreateScriptDispatcher.Build(request, sql => executor(sql));

            Assert.Contains("CREATE TABLE [Sales]]Dept].[Order]]Detail]", script);
            Assert.Contains("-- DROP TABLE [Sales]]Dept].[Order]]Detail];", script);
        }

        [TestMethod]
        public void V14b_B01_NamedDefaultIsEmittedExactlyOnce()
        {
            var executor = CreateMetadataExecutor(false);

            var script = SqlServerTableCreateScriptAssembler.Build(CreateRequest(15), sql =>
            {
                if (Contains(sql, "---Get Table Default Constraint Info"))
                {
                    var defaults = new DataTable();

                    foreach (var field in new[] { "DefaultConstraintName", "TableName", "ColumnName", "DefaultValue" })
                    {
                        defaults.Columns.Add(field, typeof(string));
                    }

                    defaults.Rows.Add("DF_Customer", "CustomerInfo", "CustomerID", "((7))");
                    return defaults;
                }

                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows[0]["Column_Default"] = "((7))";
                }

                return table;
            });

            Assert.Contains("[DF_Customer]", script);
            Assert.Contains("((7))", script);

            Assert.AreEqual(1, Regex.Matches(script, @"\bDEFAULT\s+", RegexOptions.IgnoreCase).Count, script);
        }

        [TestMethod]
        public void V14b_B02_InternalDefaultMarkerCannotRewriteRawColumnName()
        {
            const string name = "A```DEFAULT```B";

            var executor = CreateMetadataExecutor(false);

            var script = SqlServerTableCreateScriptAssembler.Build(CreateRequest(15), sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info") || Contains(sql, "---Get Table Constraint Info"))
                {
                    table.Rows[0]["Column_Name"] = name;
                }

                if (Contains(sql, "---Get Table Primary Key Column Order"))
                {
                    table.Rows[0]["Column_Name"] = name;
                }

                return table;
            });

            Assert.Contains("[A```DEFAULT```B] [int]", script);
        }

        [TestMethod]
        public void V14b_B03_NonclusteredPrimaryKeyRemainsNonclustered()
        {
            var executor = CreateMetadataExecutor(false);

            var script = SqlServerTableCreateScriptAssembler.Build(CreateRequest(15), sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Primary Key Info"))
                {
                    table.Rows[0]["Type_Desc"] = "NONCLUSTERED";
                }

                return table;
            });

            Assert.Contains("PRIMARY KEY NONCLUSTERED", script);

            AssertDoesNotContain(script, "PRIMARY KEY CLUSTERED");
        }

        [TestMethod]
        public void V14b_B04_IntOnlyTableDoesNotEmitTextImageOn()
        {
            var script = SqlServerTableCreateScriptAssembler.Build(CreateRequest(15), CreateMetadataExecutor(false));

            Assert.Contains("CREATE TABLE [dbo].[CustomerInfo]", script);

            AssertDoesNotContain(script, "TEXTIMAGE_ON");
        }

        [TestMethod]
        public void V14b_B05_PrimaryKeyUsesCatalogColumnIdentityNotDisplayOrdinal()
        {
            var executor = CreateMetadataExecutor(false);

            var script = SqlServerTableCreateScriptAssembler.Build(CreateRequest(15), sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows.Add("OtherID", 2, "int", "NO", DBNull.Value, 10, 0, DBNull.Value, DBNull.Value);
                }

                if (Contains(sql, "---Get Table Primary Key Column Order"))
                {
                    table.Rows[0]["Column_ID"] = 2;
                    table.Rows[0]["Column_Name"] = "CustomerID";
                }

                return table;
            });

            Assert.IsTrue(Regex.IsMatch(script, @"PRIMARY KEY\s+(?:NONCLUSTERED|CLUSTERED)\s*\(\s*\[CustomerID\]\s+ASC\s*\)", RegexOptions.IgnoreCase), script);

            AssertDoesNotContain(script, "[OtherID] ASC");
        }

        [TestMethod]
        public void V14b_B06_OrdinaryClusteredIndexIsNotConvertedIntoPrimaryKey()
        {
            var request = CreateIdentityRequest("Indexes", "MyDB", "dbo", "IX_Customer on CustomerInfo");

            var script = SqlServerIndexCreateScriptAssembler.Build(request, sql =>
            {
                var table = new DataTable();

                if (Contains(sql, "---Get Index Object ID"))
                {
                    table.Columns.Add("ObjectID", typeof(int));
                    table.Rows.Add(100);

                    return table;
                }

                if (Contains(sql, "---Get Index Summary Info"))
                {
                    foreach (var field in new[] { "Name", "tblname", "uname", "Object_ID", "Type_Desc", "GroupName", "Is_Primary_Key", "Is_Unique", "Is_Unique_Constraint", "Has_Filter", "Filter_Definition", "Index_ID" })
                    {
                        table.Columns.Add(field, typeof(string));
                    }

                    table.Rows.Add("IX_Customer", "CustomerInfo", "dbo", "100", "CLUSTERED", "PRIMARY", "False", "False", "False", "False", DBNull.Value, "1");
                    return table;
                }

                if (Contains(sql, "---Get Index Column Info"))
                {
                    table.Columns.Add("Index_Column_Name", typeof(string));
                    table.Columns.Add("Index_Column_ID", typeof(int));
                    table.Columns.Add("Key_Ordinal", typeof(int));
                    table.Columns.Add("Is_Included_Column", typeof(bool));
                    table.Columns.Add("Is_Descending_Key", typeof(bool));
                    table.Rows.Add("CustomerID", 1, 1, false, false);

                    return table;
                }

                if (Contains(sql, "---Get Index Sort Direction Info"))
                {
                    table.Columns.Add("Is_Descending_Key", typeof(bool));
                    table.Rows.Add(false);

                    return table;
                }

                Assert.Fail("Unexpected SQL: " + sql);
                return null;
            });

            Assert.Contains("CREATE CLUSTERED INDEX [IX_Customer] ON [dbo].[CustomerInfo]", script);

            AssertDoesNotContain(script, "PRIMARY KEY");
        }

        [TestMethod]
        public void V14b_B07_ModuleNameEndingInGoIsNotABatchTerminator()
        {
            const string definition = "CREATE VIEW dbo.CustomerView AS SELECT 1 AS MANGO";

            var request = CreateIdentityRequest("Views", "MyDB", "dbo", "CustomerView");
            var script = SqlServerModuleCreateScriptAssembler.Build(request, sql => CreateV14bModuleMetadata(definition), "V", "View");

            Assert.Contains(definition, script);

            Assert.IsTrue(script.EndsWith("\r\nGO", StringComparison.Ordinal), script);
        }

        [TestMethod]
        public void V14b_B08_DispatcherPreservesMultilineModuleLiteralExactly()
        {
            const string definition = "CREATE VIEW dbo.CustomerView AS SELECT N'first  \r\nGO\r\n  last' AS Value";

            var request = CreateIdentityRequest("Views", "MyDB", "dbo", "CustomerView");
            var script = SqlServerCreateScriptDispatcher.Build(request, sql => CreateV14bModuleMetadata(definition));

            Assert.Contains(definition, script);

            Assert.IsTrue(script.EndsWith("\r\nGO", StringComparison.Ordinal), script);
        }

        [TestMethod]
        public void V14b_B09_IndexCatalogExposesKeyIncludeUniqueAndFilterMetadata()
        {
            var request = CreateRequest(15);

            foreach (var sql in new[]
            {
                SqlServerTableCreateScriptSqlBuilder.BuildNonClusteredIndexSummarySql(request),
                SqlServerIndexCreateScriptSqlBuilder.BuildSingleIndexSummarySql(request, "CustomerInfo", "IX_Customer")
            })
            {
                Assert.Contains("is_unique", sql.ToLowerInvariant());
                Assert.Contains("is_primary_key", sql.ToLowerInvariant());
                Assert.Contains("is_unique_constraint", sql.ToLowerInvariant());
                Assert.Contains("has_filter", sql.ToLowerInvariant());
                Assert.Contains("filter_definition", sql.ToLowerInvariant());
            }

            foreach (var sql in new[]
            {
                SqlServerTableCreateScriptSqlBuilder.BuildNonClusteredIndexColumnSql(request, "100", "IX_Customer"),
                SqlServerIndexCreateScriptSqlBuilder.BuildIndexColumnSql(request, "100", "IX_Customer")
            })
            {
                Assert.Contains("key_ordinal", sql.ToLowerInvariant());
                Assert.Contains("is_included_column", sql.ToLowerInvariant());
            }
        }

        [TestMethod]
        public void V14b_B10_ModuleRetainsCapturedSessionSettings()
        {
            const string definition = "CREATE VIEW dbo.CustomerView AS SELECT 1 AS id";

            var request = CreateIdentityRequest("Views", "MyDB", "dbo", "CustomerView");
            var sql = SqlServerModuleCreateScriptSqlBuilder.BuildModuleDefinitionSql(request, "V");
            var script = SqlServerModuleCreateScriptAssembler.Build(request, query => CreateV14bModuleMetadata(definition), "V", "View");

            Assert.Contains("uses_ansi_nulls", sql.ToLowerInvariant());
            Assert.Contains("uses_quoted_identifier", sql.ToLowerInvariant());

            Assert.IsTrue(Regex.IsMatch(script, @"SET\s+ANSI_NULLS\s+ON\s*;?\s*\r?\nGO\b", RegexOptions.IgnoreCase), script);
            Assert.IsTrue(Regex.IsMatch(script, @"SET\s+QUOTED_IDENTIFIER\s+OFF\s*;?\s*\r?\nGO\b", RegexOptions.IgnoreCase), script);

            Assert.Contains(definition, script);
        }

        [TestMethod]
        public void V14b_B11_TableAndStandaloneIndexPreserveUniqueIncludeFilterAndKeyOrder()
        {
            const string filter = "([CustomerID] > (0) AND [Label] <> N'a  b')";

            var index = new DataTable();

            foreach (var field in new[] { "Name", "tblname", "uname", "Object_ID", "Type_Desc", "GroupName", "Is_Primary_Key", "Is_Unique", "Is_Unique_Constraint", "Has_Filter", "Filter_Definition", "Index_ID" })
            {
                index.Columns.Add(field, typeof(string));
            }

            index.Rows.Add("IX_Filtered", "CustomerInfo", "dbo", "100", "NONCLUSTERED", "PRIMARY", "False", "True", "False", "True", filter, "2");

            var columns = new DataTable();

            columns.Columns.Add("Index_Column_Name", typeof(string));
            columns.Columns.Add("Index_Column_ID", typeof(int));
            columns.Columns.Add("Key_Ordinal", typeof(int));
            columns.Columns.Add("Is_Included_Column", typeof(bool));
            columns.Columns.Add("Is_Descending_Key", typeof(bool));
            columns.Rows.Add("Label", 3, 0, true, false);
            columns.Rows.Add("OtherID", 2, 2, false, true);
            columns.Rows.Add("CustomerID", 1, 1, false, false);

            var executor = CreateMetadataExecutor(false);

            Func<string, DataTable> read = sql =>
            {
                if (Contains(sql, "---Get Index Object ID"))
                {
                    var identity = new DataTable();

                    identity.Columns.Add("ObjectID", typeof(int));
                    identity.Rows.Add(100);

                    return identity;
                }

                if (Contains(sql, "---Get Table Non-Clustered Index Summary") || Contains(sql, "---Get Index Summary Info"))
                {
                    return index;
                }

                if (Contains(sql, "---Get Table Non-Clustered Index Column Info") || Contains(sql, "---Get Index Column Info"))
                {
                    return columns;
                }

                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows.Add("OtherID", 2, "int", "NO", DBNull.Value, 10, 0, DBNull.Value, DBNull.Value);
                    table.Rows.Add("Label", 3, "nvarchar", "YES", 50, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
                }

                return table;
            };

            foreach (var script in new[]
            {
                SqlServerCreateScriptDispatcher.Build(CreateRequest(15), read),
                SqlServerCreateScriptDispatcher.Build(CreateIdentityRequest("Indexes", "MyDB", "dbo", "IX_Filtered on CustomerInfo"), read)
            })
            {
                Assert.Contains("CREATE UNIQUE NONCLUSTERED INDEX [IX_Filtered] ON [dbo].[CustomerInfo]", script);
                Assert.Contains("[CustomerID] ASC,\r\n    [OtherID] DESC", script);
                Assert.Contains("INCLUDE ([Label])", script);
                Assert.Contains("WHERE " + filter, script);
                AssertDoesNotContain(script, "[Label] ASC");
            }
        }

        [TestMethod]
        public void V14b_B12_UnsupportedOrIncompleteIndexDefinitionIsRejected()
        {
            var index = new DataTable();

            foreach (var name in new[] { "Type_Desc", "GroupName", "Is_Primary_Key", "Is_Unique", "Is_Unique_Constraint", "Has_Filter", "Filter_Definition", "DataSpaceType" })
            {
                index.Columns.Add(name, typeof(string));
            }

            index.Rows.Add("CLUSTERED COLUMNSTORE", "PRIMARY", "False", "False", "False", "False", DBNull.Value, "FG");

            var columns = new DataTable();

            columns.Columns.Add("Index_Column_Name", typeof(string));
            columns.Columns.Add("Key_Ordinal", typeof(int));
            columns.Columns.Add("Is_Included_Column", typeof(bool));
            columns.Columns.Add("Is_Descending_Key", typeof(bool));
            columns.Rows.Add("CustomerID", 1, false, false);

            var script = new System.Text.StringBuilder();

            Assert.IsFalse(SqlServerIndexCreateScriptAssembler.TryAppendIndexDefinition(script, "[dbo].[CustomerInfo]", "IX_Unsupported", index.Rows[0], columns));

            index.Rows[0]["Type_Desc"] = "NONCLUSTERED";
            index.Rows[0]["Has_Filter"] = "True";

            Assert.IsFalse(SqlServerIndexCreateScriptAssembler.TryAppendIndexDefinition(script, "[dbo].[CustomerInfo]", "IX_Unsupported", index.Rows[0], columns));

            index.Rows[0]["Has_Filter"] = "False";
            index.Rows[0]["DataSpaceType"] = "PS";

            Assert.IsFalse(SqlServerIndexCreateScriptAssembler.TryAppendIndexDefinition(script, "[dbo].[CustomerInfo]", "IX_Unsupported", index.Rows[0], columns));
            Assert.AreEqual(0, script.Length);
        }

        [TestMethod]
        public void V14b_B13_IdentityComputedAndLobStorageRemainIndependent()
        {
            var executor = CreateMetadataExecutor(false);

            var script = SqlServerCreateScriptDispatcher.Build(CreateRequest(15), sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Object Info"))
                {
                    table.Columns.Add("TableDataSpace", typeof(string));
                    table.Columns.Add("LobDataSpace", typeof(string));
                    table.Rows[0]["TableDataSpace"] = "FG_Data";
                    table.Rows[0]["LobDataSpace"] = "FG_Lob";
                }

                if (Contains(sql, "---Get Table Primary Key Info"))
                {
                    table.Rows[0]["Type_Desc"] = "NONCLUSTERED";
                    table.Rows[0]["GroupName"] = "FG_Key";
                }

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows.Add("Label", 2, "nvarchar", "YES", -1, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
                    table.Rows.Add("Calc", 3, "int", "YES", DBNull.Value, 10, 0, DBNull.Value, DBNull.Value);

                    foreach (var name in new[] { "Is_Identity", "IdentitySeed", "IdentityIncrement", "Is_Computed", "ComputedDefinition", "ComputedPersisted" })
                    {
                        table.Columns.Add(name, typeof(string));
                    }

                    table.Rows[0]["Is_Identity"] = "True";
                    table.Rows[0]["IdentitySeed"] = "7";
                    table.Rows[0]["IdentityIncrement"] = "3";
                    table.Rows[2]["Is_Computed"] = "True";
                    table.Rows[2]["ComputedDefinition"] = "([CustomerID]+(1))";
                    table.Rows[2]["ComputedPersisted"] = "True";
                }

                return table;
            });

            Assert.Contains("[CustomerID] [int] IDENTITY(7, 3) NOT NULL", script);
            Assert.Contains("[Calc] AS ([CustomerID]+(1)) PERSISTED", script);
            Assert.Contains("PRIMARY KEY NONCLUSTERED", script);
            Assert.Contains("ON [FG_Key]", script);
            Assert.Contains(") ON [FG_Data] TEXTIMAGE_ON [FG_Lob]", script);
        }

        [TestMethod]
        public void V14b_B14_DefaultWithoutMatchingNamedConstraintIsNotPublished()
        {
            var executor = CreateMetadataExecutor(false);

            var script = SqlServerTableCreateScriptAssembler.Build(CreateRequest(15), sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows[0]["Column_Default"] = "((7))";
                }

                return table;
            });

            Assert.AreEqual(string.Empty, script);
        }

        [TestMethod]
        public void V14b_B15_UniqueConstraintAndUniqueIndexRemainDistinct()
        {
            var index = new DataTable();

            foreach (var name in new[] { "Type_Desc", "GroupName", "Is_Primary_Key", "Is_Unique", "Is_Unique_Constraint", "Has_Filter", "Filter_Definition" })
            {
                index.Columns.Add(name, typeof(string));
            }

            index.Rows.Add("NONCLUSTERED", "PRIMARY", "False", "True", "True", "False", DBNull.Value);

            var columns = new DataTable();

            columns.Columns.Add("Index_Column_Name", typeof(string));
            columns.Columns.Add("Key_Ordinal", typeof(int));
            columns.Columns.Add("Is_Included_Column", typeof(bool));
            columns.Columns.Add("Is_Descending_Key", typeof(bool));
            columns.Rows.Add("CustomerID", 1, false, false);

            var script = new System.Text.StringBuilder();

            Assert.IsTrue(SqlServerIndexCreateScriptAssembler.TryAppendIndexDefinition(script, "[dbo].[CustomerInfo]", "UQ_Customer", index.Rows[0], columns));
            Assert.Contains("ADD CONSTRAINT [UQ_Customer] UNIQUE NONCLUSTERED", script.ToString());

            AssertDoesNotContain(script.ToString(), "CREATE UNIQUE");

            script.Clear();

            index.Rows[0]["Is_Unique_Constraint"] = "False";

            Assert.IsTrue(SqlServerIndexCreateScriptAssembler.TryAppendIndexDefinition(script, "[dbo].[CustomerInfo]", "IX_Customer", index.Rows[0], columns));
            Assert.Contains("CREATE UNIQUE NONCLUSTERED INDEX [IX_Customer]", script.ToString());

            AssertDoesNotContain(script.ToString(), "ADD CONSTRAINT");
        }

        [TestMethod]
        public void V14b_B16_DispatcherPreservesDefaultLiteralAndAliasType()
        {
            const string expression = "(N'first  \r\nGO\r\n  last')";

            var executor = CreateMetadataExecutor(false);

            var script = SqlServerCreateScriptDispatcher.Build(CreateRequest(15), sql =>
            {
                if (Contains(sql, "---Get Table Default Constraint Info"))
                {
                    var defaults = new DataTable();

                    foreach (var name in new[] { "DefaultConstraintName", "TableName", "ColumnName", "DefaultValue" })
                    {
                        defaults.Columns.Add(name, typeof(string));
                    }

                    defaults.Rows.Add("DF_Label", "CustomerInfo", "Label", expression);
                    return defaults;
                }

                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows.Add("Label", 2, "nvarchar", "YES", 50, DBNull.Value, DBNull.Value, DBNull.Value, expression);
                    table.Columns.Add("Is_User_Defined", typeof(bool));
                    table.Columns.Add("TypeSchema", typeof(string));
                    table.Columns.Add("TypeName", typeof(string));
                    table.Rows[1]["Is_User_Defined"] = true;
                    table.Rows[1]["TypeSchema"] = "Sales.Dept";
                    table.Rows[1]["TypeName"] = "Label.Type";
                }

                return table;
            });

            Assert.Contains("[Label] [Sales.Dept].[Label.Type] NULL", script);
            Assert.Contains("DEFAULT " + expression + " FOR [Label]", script);
        }

        [TestMethod]
        public void G11A_AliasTypeDoesNotEmitColumnCollate()
        {
            var script = BuildCollationProbeScript(true);

            Assert.Contains("[Code] [Sales.Dept]]].[CustomerCode] NOT NULL", script);
            AssertDoesNotContain(script, "[Code] [Sales.Dept]]].[CustomerCode] COLLATE");
        }

        [TestMethod]
        public void G11A_BuiltInCharacterTypeRetainsColumnCollate()
        {
            var script = BuildCollationProbeScript(false);

            Assert.Contains("[Code] [nvarchar](30) COLLATE Chinese_Taiwan_Stroke_CI_AS NOT NULL", script);
        }

        private static string BuildCollationProbeScript(bool isUserDefined)
        {
            var executor = CreateMetadataExecutor(false);

            return SqlServerCreateScriptDispatcher.Build(CreateRequest(15), sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows.Add("Code", 2, "nvarchar", "NO", 30, DBNull.Value, DBNull.Value, DBNull.Value, DBNull.Value);
                    table.Columns.Add("Is_User_Defined", typeof(bool));
                    table.Columns.Add("TypeSchema", typeof(string));
                    table.Columns.Add("TypeName", typeof(string));
                    table.Columns.Add("CatalogCollation", typeof(string));
                    table.Rows[0]["Is_User_Defined"] = false;
                    table.Rows[1]["Is_User_Defined"] = isUserDefined;
                    table.Rows[1]["TypeSchema"] = isUserDefined ? "Sales.Dept]" : "sys";
                    table.Rows[1]["TypeName"] = isUserDefined ? "CustomerCode" : "nvarchar";
                    table.Rows[1]["CatalogCollation"] = "Chinese_Taiwan_Stroke_CI_AS";
                }

                return table;
            });
        }

        [TestMethod]
        public void V14b_B17_AllModuleKindsPreserveCatalogTextAndCapturedSettings()
        {
            foreach (var item in new[]
            {
                new { Type = "Views", Code = "V", Definition = "CREATE VIEW dbo.CustomerView AS SELECT N'a  \nGO\n  b' AS Value" },
                new { Type = "Functions", Code = "FN", Definition = "CREATE FUNCTION dbo.CustomerView() RETURNS nvarchar(40) AS BEGIN RETURN N'a  \nGO\n  b'; END" },
                new { Type = "Procedures", Code = "P", Definition = "CREATE PROCEDURE dbo.CustomerView AS SELECT N'a  \nGO\n  b'" },
                new { Type = "Triggers", Code = "TR", Definition = "CREATE TRIGGER dbo.CustomerView ON dbo.CustomerInfo AFTER INSERT AS SELECT N'a  \nGO\n  b'" }
            })
            {
                var request = CreateIdentityRequest(item.Type, "MyDB", "dbo", "CustomerView");
                var calls = 0;

                var script = SqlServerCreateScriptDispatcher.Build(request, sql =>
                {
                    calls++;
                    Assert.Contains("---Get Module(" + item.Code + ") Definition", sql);

                    return CreateV14bModuleMetadata(item.Definition);
                });

                Assert.AreEqual(1, calls);
                Assert.IsTrue(script.EndsWith("SET ANSI_NULLS ON\r\nGO\r\n\r\nSET QUOTED_IDENTIFIER OFF\r\nGO\r\n\r\n" + item.Definition + "\r\nGO", StringComparison.Ordinal), script);
            }
        }

        [TestMethod]
        public void V14b_B18_ModuleSettingsUseCatalogValuesAndRejectMissingOrInvalidValues()
        {
            const string definition = "CREATE VIEW dbo.CustomerView AS SELECT 1 AS id";

            var request = CreateIdentityRequest("Views", "MyDB", "dbo", "CustomerView");

            foreach (var ansi in new[] { false, true })
            {
                foreach (var quoted in new[] { false, true })
                {
                    var metadata = CreateV14bModuleMetadata(definition);

                    metadata.Rows[0]["Uses_Ansi_Nulls"] = ansi;
                    metadata.Rows[0]["Uses_Quoted_Identifier"] = quoted;

                    var script = SqlServerCreateScriptDispatcher.Build(request, sql => metadata);

                    Assert.Contains("SET ANSI_NULLS " + (ansi ? "ON" : "OFF") + "\r\nGO", script);
                    Assert.Contains("SET QUOTED_IDENTIFIER " + (quoted ? "ON" : "OFF") + "\r\nGO", script);
                }
            }

            foreach (var field in new[] { "Uses_Ansi_Nulls", "Uses_Quoted_Identifier" })
            {
                var metadata = CreateV14bModuleMetadata(definition);

                metadata.Rows[0][field] = DBNull.Value;

                Assert.AreEqual(string.Empty, SqlServerCreateScriptDispatcher.Build(request, sql => metadata));

                metadata.Columns.Remove(field);

                Assert.AreEqual(string.Empty, SqlServerCreateScriptDispatcher.Build(request, sql => metadata));

                metadata.Columns.Add(field, typeof(string));
                metadata.Rows[0][field] = "unknown";

                Assert.AreEqual(string.Empty, SqlServerCreateScriptDispatcher.Build(request, sql => metadata));
            }
        }

        [TestMethod]
        public void V14b_B19_ModuleEndingInCommentOrWhitespaceRetainsExactDefinition()
        {
            var request = CreateIdentityRequest("Views", "MyDB", "dbo", "CustomerView");

            foreach (var definition in new[]
            {
                "CREATE VIEW dbo.CustomerView AS SELECT 1 AS id -- GO",
                "CREATE VIEW dbo.CustomerView AS SELECT 1 AS id\n/* comment\nGO\n*/  \r\n",
                "CREATE VIEW dbo.CustomerView AS SELECT N'one  \r\ntwo\nthree\rfour' AS Value  "
            })
            {
                var script = SqlServerCreateScriptDispatcher.Build(request, sql => CreateV14bModuleMetadata(definition));

                Assert.IsTrue(script.EndsWith(definition + "\r\nGO", StringComparison.Ordinal), script);
            }
        }

        [TestMethod]
        public void V14b_B20_ModuleWithUnavailableDefinitionDoesNotPublishPartialScript()
        {
            var request = CreateIdentityRequest("Views", "MyDB", "dbo", "CustomerView");
            var metadata = CreateV14bModuleMetadata("CREATE VIEW dbo.CustomerView AS SELECT 1 AS id");

            metadata.Rows[0]["Definition"] = DBNull.Value;

            Assert.AreEqual(string.Empty, SqlServerCreateScriptDispatcher.Build(request, sql => metadata));

            metadata.Rows[0]["Definition"] = "  \r\n";

            Assert.AreEqual(string.Empty, SqlServerCreateScriptDispatcher.Build(request, sql => metadata));
        }

        [TestMethod]
        [TestCategory("G10A")]
        public void G10A_TableExportCommentUsesCreateTableDatabaseScope()
        {
            var script = BuildG10CommentScript(true, false);

            Assert.Contains("CREATE TABLE [Sales.Dept]]].[Order]]Detail]", script);
            Assert.Contains("EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'V14 source: O''Brien  雙空格', @level0type=N'SCHEMA', @level0name=N'Sales.Dept]', @level1type=N'TABLE', @level1name=N'Order]Detail'\r\nGO", script);

            AssertDoesNotContain(script, "EXEC [JQ_V14ab.Source]]20261210].sys.sp_addextendedproperty");

            Assert.AreEqual(1, Regex.Matches(script, @"(?im)^EXEC\s+[^\r\n]*sp_addextendedproperty\b").Count);
        }

        [TestMethod]
        [TestCategory("G10A")]
        public void G10A_ColumnExportCommentUsesCreateTableDatabaseScope()
        {
            var script = BuildG10CommentScript(false, true);

            Assert.Contains("CREATE TABLE [Sales.Dept]]].[Order]]Detail]", script);
            Assert.Contains("[R&D] [int]", script);
            Assert.Contains("EXEC sys.sp_addextendedproperty @name=N'MS_Description', @value=N'Column R&D  test', @level0type=N'SCHEMA', @level0name=N'Sales.Dept]', @level1type=N'TABLE', @level1name=N'Order]Detail', @level2type=N'COLUMN', @level2name=N'R&D'\r\nGO", script);

            AssertDoesNotContain(script, "EXEC [JQ_V14ab.Source]]20261210].sys.sp_addextendedproperty");

            Assert.AreEqual(1, Regex.Matches(script, @"(?im)^EXEC\s+[^\r\n]*sp_addextendedproperty\b").Count);
        }

        [TestMethod]
        [TestCategory("G10A")]
        public void G10A_CommentMetadataQueriesRemainScopedToSourceIdentity()
        {
            var request = CreateIdentityRequest("Tables", "JQ_V14ab.Source]20261210", "Sales.Dept]", "Order]Detail");
            var tableSql = SqlServerTableCreateScriptSqlBuilder.BuildTableCommentSql(request);
            var columnSql = SqlServerTableCreateScriptSqlBuilder.BuildColumnCommentSql(request);

            foreach (var sql in new[] { tableSql, columnSql })
            {
                Assert.Contains("[JQ_V14ab.Source]]20261210].sys.Extended_Properties", sql);
                Assert.Contains("N'MS_Description'", sql);

                AssertObjectIdPredicate(sql);
            }

            Assert.Contains("ep.Minor_ID = 0", tableSql);
            Assert.Contains("prop.Minor_ID = c.Column_ID", columnSql);
            Assert.Contains("s.Name = N'Sales.Dept]'", columnSql);
            Assert.Contains("o.Name = N'Order]Detail'", columnSql);
        }

        [TestMethod]
        [TestCategory("G10A")]
        public void G10A_TableWithoutCommentsDoesNotEmitExtendedPropertyCommands()
        {
            var script = BuildG10CommentScript(false, false);

            Assert.Contains("CREATE TABLE [Sales.Dept]]].[Order]]Detail]", script);

            AssertDoesNotContain(script, "sp_addextendedproperty");
        }

        private static string BuildG10CommentScript(bool includeTableComment, bool includeColumnComment)
        {
            var request = CreateIdentityRequest("Tables", "JQ_V14ab.Source]20261210", "Sales.Dept]", "Order]Detail");
            var executor = CreateMetadataExecutor(false);

            return SqlServerCreateScriptDispatcher.Build(request, sql =>
            {
                var table = executor(sql);

                if (Contains(sql, "---Get Table Column Info"))
                {
                    table.Rows.Add("R&D", 2, "int", "YES", DBNull.Value, 10, 0, DBNull.Value, DBNull.Value);
                }

                if (Contains(sql, "---Get Table Comment Info") && includeTableComment)
                {
                    table.Columns.Add("Comment", typeof(string));
                    table.Rows.Add("V14 source: O'Brien  雙空格");
                }

                if (Contains(sql, "---Get Table Column Comments") && includeColumnComment)
                {
                    table.Columns.Add("Column_Name", typeof(string));
                    table.Columns.Add("Comment", typeof(string));
                    table.Rows.Add("R&D", "Column R&D  test");
                }

                return table;
            });
        }

        private static DataTable CreateV14bModuleMetadata(string definition)
        {
            var table = CreateObjectInfoTable();

            table.Columns.Add("Name", typeof(string));
            table.Columns.Add("Definition", typeof(string));
            table.Columns.Add("Uses_Ansi_Nulls", typeof(bool));
            table.Columns.Add("Uses_Quoted_Identifier", typeof(bool));
            table.Rows[0]["Name"] = "CustomerView";
            table.Rows[0]["Definition"] = definition;
            table.Rows[0]["Uses_Ansi_Nulls"] = true;
            table.Rows[0]["Uses_Quoted_Identifier"] = false;

            return table;
        }

        private static SqlServerCreateScriptRequest CreateIdentityRequest(string type, string database, string schema, string name)
        {
            return SqlServerCreateScriptRequest.Create(type, database, schema, name, "100", false, "yyyy/MM/dd HH:mm:ss", 15);
        }

        private static void AssertObjectIdPredicate(string sql)
        {
            //A join on two Object_ID columns is insufficient. Scope the query to the verified table ID.
            Assert.IsTrue(Regex.IsMatch(sql, @"\b\w+\.Object_ID\s*=\s*100\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant), sql);
        }

        private static SqlServerCreateScriptRequest CreateRequest(int sqlServerMajorVersion)
        {
            return SqlServerCreateScriptRequest.Create
            (
                schemaType: "Tables",
                schemaNode: "MyDB",
                schemaDbo: "dbo",
                schemaName: "CustomerInfo",
                objectID: "100",
                excludeNativeDatabase: false,
                dateTimeFormat: "yyyy/MM/dd HH:mm:ss",
                sqlServerMajorVersion: sqlServerMajorVersion
            );
        }

        private static Func<string, DataTable> CreateMetadataExecutor(bool optimizeForSequentialKey)
        {
            return sql =>
            {
                if (Contains(sql, "---Get Table Object Info"))
                {
                    return CreateObjectInfoTable();
                }

                if (Contains(sql, "---Get Table Constraint Info"))
                {
                    return CreateConstraintTable();
                }

                if (Contains(sql, "---Get Table Column Comments"))
                {
                    return new DataTable();
                }

                if (Contains(sql, "---Get Table Column Info"))
                {
                    return CreateColumnInfoTable();
                }

                if (Contains(sql, "---Get Table Primary Key Info"))
                {
                    return CreatePrimaryKeyOptionTable(optimizeForSequentialKey);
                }

                if (Contains(sql, "---Get Table Primary Key Column Order"))
                {
                    return CreatePrimaryKeyColumnOrderTable();
                }

                if (Contains(sql, "---Get Table Default Constraint Info") || Contains(sql, "---Get Table Comment Info") || Contains(sql, "---Get Table Non-Clustered Index Summary"))
                {
                    return new DataTable();
                }

                Assert.Fail($"Unexpected SQL generated by the assembler:\r\n{sql}");
                return null;
            };
        }

        private static bool Contains(string text, string value)
        {
            return (text ?? string.Empty).IndexOf(value, StringComparison.Ordinal) >= 0;
        }

        private static void AssertDoesNotContain(string text, string unexpectedValue)
        {
            Assert.IsFalse
            (
                Contains(text, unexpectedValue),
                $"Expected text not to contain '{unexpectedValue}', but it was found.\r\nActual text:\r\n{text}"
            );
        }

        private static DataTable CreateObjectInfoTable()
        {
            var table = new DataTable();

            table.Columns.Add("Object_ID", typeof(int));
            table.Columns.Add("Create_Date", typeof(DateTime));
            table.Columns.Add("Modify_Date", typeof(DateTime));

            table.Rows.Add
            (
                100,
                new DateTime(2026, 8, 5, 10, 0, 0),
                new DateTime(2026, 8, 5, 11, 0, 0)
            );

            return table;
        }

        private static DataTable CreateConstraintTable()
        {
            var table = new DataTable();

            table.Columns.Add("Column_Name", typeof(string));
            table.Columns.Add("Ordinal_Position", typeof(int));
            table.Columns.Add("Constraint_Name", typeof(string));
            table.Columns.Add("Constraint_Type", typeof(string));
            table.Columns.Add("Check_Clause", typeof(string));

            table.Rows.Add
            (
                "CustomerID",
                1,
                "PK_CustomerInfo",
                "PRIMARY KEY",
                DBNull.Value
            );

            return table;
        }

        private static DataTable CreateColumnInfoTable()
        {
            var table = new DataTable();

            table.Columns.Add("Column_Name", typeof(string));
            table.Columns.Add("Ordinal_Position", typeof(int));
            table.Columns.Add("Data_Type", typeof(string));
            table.Columns.Add("Is_Nullable", typeof(string));
            table.Columns.Add("Character_Maximum_Length", typeof(int));
            table.Columns.Add("Numeric_Precision", typeof(int));
            table.Columns.Add("Numeric_Scale", typeof(int));
            table.Columns.Add("DateTime_Precision", typeof(int));
            table.Columns.Add("Column_Default", typeof(string));

            table.Rows.Add
            (
                "CustomerID",
                1,
                "int",
                "NO",
                DBNull.Value,
                10,
                0,
                DBNull.Value,
                DBNull.Value
            );

            return table;
        }

        private static DataTable CreatePrimaryKeyOptionTable(bool optimizeForSequentialKey)
        {
            var table = new DataTable();

            table.Columns.Add("Is_Padded", typeof(bool));
            table.Columns.Add("No_Recompute", typeof(bool));
            table.Columns.Add("Ignore_Dup_Key", typeof(bool));
            table.Columns.Add("Allow_Row_Locks", typeof(bool));
            table.Columns.Add("Allow_Page_Locks", typeof(bool));
            table.Columns.Add("Optimize_For_Sequential_Key", typeof(bool));
            table.Columns.Add("GroupName", typeof(string));
            table.Columns.Add("Type_Desc", typeof(string));

            table.Rows.Add
            (
                false,
                false,
                false,
                true,
                true,
                optimizeForSequentialKey,
                "PRIMARY",
                "CLUSTERED"
            );

            return table;
        }

        private static DataTable CreatePrimaryKeyColumnOrderTable()
        {
            var table = new DataTable();

            table.Columns.Add("Column_ID", typeof(int));
            table.Columns.Add("Is_Descending_Key", typeof(bool));
            table.Columns.Add("Column_Name", typeof(string));
            table.Columns.Add("Key_Ordinal", typeof(int));

            table.Rows.Add(1, false, "CustomerID", 1);

            return table;
        }
    }
}
