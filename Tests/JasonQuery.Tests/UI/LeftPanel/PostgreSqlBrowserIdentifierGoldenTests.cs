using JasonLibrary.Core.Schema;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DmlPreview;
using JasonQuery.Core.Schema;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //LR-S-V13a-A2: metadata identity and Browser wiring. No UI or database connection.
    [TestClass]
    [TestCategory("LRSV13a")]
    public sealed class PostgreSqlBrowserIdentifierGoldenTests
    {
        [TestMethod]
        public void A09_PostgreSqlCollectorPreservesCaseDistinctColumns()
        {
            var collector = CreatePostgreSqlCollector();
            var upper = Column("Amount", "Sales", "Orders", true);
            var lower = Column("amount", "Sales", "Orders", false);

            collector.AddOrUpdate(upper);
            collector.AddOrUpdate(lower);

            Assert.AreEqual(2, collector.GetAll().Count);
            Assert.IsTrue(collector.TryGet("Amount", out var actualUpper));
            Assert.AreSame(upper, actualUpper);
            Assert.IsTrue(collector.TryGet("amount", out var actualLower));
            Assert.AreSame(lower, actualLower);
            Assert.IsFalse(collector.TryGet("AMOUNT", out _));
        }

        [TestMethod]
        public void A10_PostgreSqlScopedLookupNeverFallsBackToAnotherScope()
        {
            var collector = CreatePostgreSqlCollector();
            var upper = Column("id", "Sales", "Orders", true);
            var lower = Column("id", "sales", "orders", false);

            collector.AddOrUpdate(upper);
            collector.AddOrUpdate(lower);

            Assert.IsTrue(collector.TryGet("id", "Sales", "Orders", out var actualUpper));
            Assert.AreSame(upper, actualUpper);
            Assert.IsTrue(collector.TryGet("id", "sales", "orders", out var actualLower));
            Assert.AreSame(lower, actualLower);
            Assert.IsFalse(collector.TryGet("id", "Sales", "orders", out _));
            Assert.IsFalse(collector.TryGet("ID", "Sales", "Orders", out _));
        }

        [TestMethod]
        public void A11_DefaultCollectorKeepsLegacyCaseInsensitiveLookup()
        {
            var collector = new ColumnInfoCollector();
            var info = Column("ID", "dbo", "orders", true);

            collector.AddOrUpdate(info);

            Assert.IsTrue(collector.TryGet("id", out var actual));
            Assert.AreSame(info, actual);
        }

        [TestMethod]
        public void A12_CatalogIdentityKeyPreservesThreeRawParts()
        {
            //Reflection keeps the RED baseline compilable before the pure key helper exists.
            var type = ProductionType("JasonQuery.Core.Data.Schema.PostgreSqlSchemaColumnInfoBuilder");

            var method = type.GetMethod("BuildCatalogIdentityKey", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                                        null, new[] { typeof(string), typeof(string), typeof(string) }, null);

            Assert.IsNotNull(method, "Provide a pure, exact three-part catalog key used by both catalog insertion and lookup.");

            object Key(string schema, string table, string column)
            {
                return method.Invoke(null, new object[] { schema, table, column });
            }

            Assert.AreEqual(Key("Sales", "Orders", "Amount"), Key("Sales", "Orders", "Amount"));
            Assert.AreNotEqual(Key("Sales", "Orders", "Amount"), Key("sales", "Orders", "Amount"));
            Assert.AreNotEqual(Key("Sales", "Orders", "Amount"), Key("Sales", "orders", "Amount"));
            Assert.AreNotEqual(Key("Sales", "Orders", "Amount"), Key("Sales", "Orders", "amount"));
            Assert.AreNotEqual(Key("a.b", "c", "d"), Key("a", "b.c", "d"));
            Assert.AreNotEqual(Key("s", "t", " Key "), Key("s", "t", "Key"));

            var source = ProductionSource("PostgreSqlSchemaColumnInfoBuilder.cs");

            Assert.IsTrue(Regex.Matches(source, @"\bBuildCatalogIdentityKey\s*\(").Count >= 3, "Both catalog map insertion and lookup must use the same key helper.");
            Assert.IsFalse(source.Contains(".ToLowerInvariant()"));
        }

        [TestMethod]
        public void A13_TableDataUsesPostgreSqlQualifiedBuilder()
        {
            var source = Between(FormSource("SchemaBrowserForm.TableDataQuery.cs"), "case DataSourceType.PostgreSql:", "case DataSourceType.SqlServer:");

            Assert.IsTrue(HasPgTableNameCall(source, "schemaNode", "schemaName"));
            Assert.IsFalse(source.Contains("BuildSchemaQualifiedTableName("));
            Assert.IsTrue(source.Contains("string.IsNullOrEmpty(tableName)") || source.Contains("string.IsNullOrWhiteSpace(tableName)"));
            Assert.IsTrue(source.Contains("FROM {tableName} jq"));
        }

        [TestMethod]
        public void A14_ViewDataUsesSelectedSchemaAndObject()
        {
            var source = Between(FormSource("SchemaBrowserForm.DisplayInfo.PostgreSql.cs"), "case SchemaObjectNames.Views:", "case SchemaObjectNames.Functions:");

            Assert.IsTrue(HasPgTableNameCall(source, "schemaNode", "schemaName"));
            Assert.IsFalse(source.Contains("SELECT * FROM {schemaName}"));
            Assert.IsTrue(Regex.IsMatch(source, @"string\.IsNullOr(?:WhiteSpace|Empty)\s*\("), "Invalid qualified names must not execute SQL.");
        }

        [TestMethod]
        public void A15_ViewColumnProbeQuotesRawNamesAndRejectsMissingScope()
        {
            Assert.IsTrue(MetadataSql("BuildViewColumnInfoProbeSql", "Sales Dept", "a\"b").Contains("FROM \"Sales Dept\".\"a\"\"b\" WHERE 1 = 2"));
            Assert.AreEqual(string.Empty, MetadataSql("BuildViewColumnInfoProbeSql", "", "orders"));
        }

        [TestMethod]
        public void A16_TableMetadataEscapesStringLiteralsNotIdentifiers()
        {
            foreach (var name in new[] { "BuildPrimaryKeyInfo", "BuildTableColumnInfo", "BuildColumnInfoIncludeDefaultValue" })
            {
                AssertCatalogLiterals(MetadataSql(name, "O'Brien", "a'b"), name);
            }

            var type = ProductionType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table.PostgreSqlTableSqlBuilder");

            AssertCatalogLiterals(InvokeSql(type, "BuildGetTableConstraintsSql", "O'Brien", "a'b"), "BuildGetTableConstraintsSql");
        }

        [TestMethod]
        public void A17_PostgreSqlDmlDefaultMapKeepsRawColumnNames()
        {
            var source = Between(FormSource("SchemaBrowserForm.SqlPreview.PostgreSql.cs"), "Dictionary<string, string> BuildDefaultValueMap()", "string GetDefaultValue(");

            Assert.IsFalse(Regex.IsMatch(source, @"GetSafeString\s*\(\s*""ColumnName""\s*\)\s*\.\s*Trim\s*\("));
            Assert.IsTrue(source.Contains("StringComparer.Ordinal"));
        }

        [TestMethod]
        public void A18_PostgreSqlInsertAndUpdateEmitQuotedColumnNames()
        {
            var source = FormSource("SchemaBrowserForm.SqlPreview.PostgreSql.cs");
            var insert = Between(source, "var insertFields =", "var fields =");
            var update = Between(source, "var updateColumnNameAndValue =", "if (updateColumnNameAndValue.Length == 0)");

            AssertQuotedColumnRoute(insert, "insertFields");
            AssertQuotedColumnRoute(update, "updateColumnNameAndValue");
        }

        [TestMethod]
        public void A19_PostgreSqlUpdateDoesNotUseCaseInsensitiveOrOrdinalFallbackValue()
        {
            var source = Between(FormSource("SchemaBrowserForm.SqlPreview.PostgreSql.cs"), "var updateColumnNameAndValue =", "if (updateColumnNameAndValue.Length == 0)");

            Assert.IsFalse(source.Contains("Columns.Contains(columnName)"));
            Assert.IsFalse(source.Contains("dataRow[columnIndex]"));
            Assert.IsTrue(HasCall(source, "TryGetExactColumn"), "Read the exact DataColumn or refuse the write.");
        }

        [TestMethod]
        public void A20_PostgreSqlBinaryUsesSameTableAndColumnQuoting()
        {
            var source = FormSource("SchemaBrowserForm.TableEdit.Binary.cs");
            var table = Between(source, "private string BuildBinaryUpdateTableName()", "private string QuoteBinaryUpdateIdentifier(");
            var pgTable = Between(table, "case DataSourceType.PostgreSql:", "case DataSourceType.SqlServer:");
            var column = Between(source, "private string QuoteBinaryUpdateIdentifier(", "private static string QuoteSqlServerBinaryIdentifier(");

            Assert.IsTrue(HasPgTableNameCall(pgTable, "SchemaNode", "_selectedTableName"));
            Assert.IsTrue(Regex.IsMatch(column, @"\bDmlPreviewSqlBuilder\s*\.\s*QuoteIdentifier\s*\(\s*DataSourceType\.PostgreSql\s*,\s*identifier\s*\)"));
        }

        [TestMethod]
        public void A21_PostgreSqlBinaryUsesSharedOriginalRowAndWhereContract()
        {
            var source = Between(FormSource("SchemaBrowserForm.TableEdit.Binary.cs"), "private BinaryWhereInfo BuildBinaryUpdateWhereCondition(", "private DataRow FindOriginalRowForBinaryUpdate(");
            var legacy = source.IndexOf("FindOriginalRowForBinaryUpdate(", StringComparison.Ordinal);
            var common = source.IndexOf("DmlPreviewWhereConditionBuilder.Build", StringComparison.Ordinal);

            Assert.IsTrue(common >= 0 && (legacy < 0 || common < legacy), "PostgreSQL must use the same fail-closed original-row / PK / CTID contract as normal DML before the legacy path.");
            Assert.IsTrue(source.Contains("DataSourceType.PostgreSql"));
            Assert.IsTrue(source.Contains("HasDeclaredPrimaryKey"));
        }

        [TestMethod]
        public void A22_PostgreSqlBinaryParameterIsIndependentOfRawColumnName()
        {
            var source = Between(FormSource("SchemaBrowserForm.TableEdit.Binary.cs"), "private BinaryUpdateSqlInfo BuildCellEditorBinaryUpdateSql(", "private sealed class BinaryWhereInfo");

            Assert.IsTrue(Regex.IsMatch(source, @"DataSourceType\.PostgreSql\s*\?\s*""JqBinaryValue"""), "Use a fixed PostgreSQL bind name, not a raw column name.");
            Assert.IsTrue(Regex.IsMatch(source, @"string\.IsNullOr(?:WhiteSpace|Empty)\s*\(\s*columnName\s*\)"), "An invalid column must not reach UPDATE construction.");
        }

        [TestMethod]
        public void A23_TableRefreshRetainsSharedPreviewAndEmptySqlGuard()
        {
            var source = Between(FormSource("SchemaBrowserForm.cs"), "private void RefreshData(string sqlCondition)", "private void CellEditor(");

            Assert.IsTrue(HasCall(source, "BuildTableDataPreviewSql"));
            Assert.IsTrue(source.Contains("if (!string.IsNullOrEmpty(sql))"));
        }

        [TestMethod]
        public void A24_PostgreSqlInitialTableReadRejectsEmptySqlBeforeExecution()
        {
            var source = Between(FormSource("SchemaBrowserForm.DisplayInfo.PostgreSql.cs"), "sql = BuildTableDataPreviewSql(selection, dataFilter);", "var errorMessage = ExecuteQuery100Rows(");

            Assert.IsTrue(Regex.IsMatch(source, @"string\.IsNullOr(?:WhiteSpace|Empty)\s*\(\s*sql\s*\)"));
            Assert.IsTrue(source.Contains("return true;"));
        }

        [TestMethod]
        public void A25_PostgreSqlBrowserRejectsLineBreaksInRawIdentifiers()
        {
            //The existing Apply parser uses CRLF separators. Do not allow raw names to cross those boundaries.
            foreach (var name in new[] { "a\rb", "a\nb", "a\r\n\r\nb" })
            {
                Assert.AreEqual(string.Empty, DmlPreviewSqlBuilder.QuoteIdentifier(DataSourceType.PostgreSql, name));
                Assert.AreEqual(string.Empty, DmlPreviewSqlBuilder.BuildTableName(DataSourceType.PostgreSql, "public", name));
                Assert.AreEqual(string.Empty, DmlPreviewSqlBuilder.BuildTableName(DataSourceType.PostgreSql, name, "orders"));
            }
        }

        [TestMethod]
        public void A26_PostgreSqlCollectorRefusesAmbiguousUnscopedColumn()
        {
            var collector = CreatePostgreSqlCollector();
            var first = Column("id", "Sales", "Orders", true);
            var second = Column("id", "sales", "orders", false);

            collector.AddOrUpdate(first);
            collector.AddOrUpdate(second);

            Assert.IsFalse(collector.TryGet("id", out _));
            Assert.AreEqual(2, collector.GetAll().Count);
            Assert.IsTrue(collector.TryGet("id", "Sales", "Orders", out var actual));
            Assert.AreSame(first, actual);
        }

        [TestMethod]
        public void A27_PostgreSqlCollectorScopedKeyCannotCollideAcrossParts()
        {
            var collector = CreatePostgreSqlCollector();
            var first = Column("id", "a\u001fb", "c", true);
            var second = Column("id", "a", "b\u001fc", false);

            collector.AddOrUpdate(first);
            collector.AddOrUpdate(second);

            Assert.IsTrue(collector.TryGet("id", "a\u001fb", "c", out var actualFirst));
            Assert.AreSame(first, actualFirst);
            Assert.IsTrue(collector.TryGet("id", "a", "b\u001fc", out var actualSecond));
            Assert.AreSame(second, actualSecond);
            Assert.IsFalse(collector.TryGet("id", out _));
        }

        [TestMethod]
        public void A28_PostgreSqlMetadataBackslashAndQuoteRemainLiteralValues()
        {
            var sql = MetadataSql("BuildTableColumnInfo", "O\\Brien", "a\\'b");

            Assert.IsTrue(sql.Contains("E'O\\\\Brien'"));
            Assert.IsTrue(sql.Contains("E'a\\\\''b'"));
            Assert.AreEqual(string.Empty, MetadataSql("BuildTableColumnInfo", "public", "a\0b"));
        }

        [TestMethod]
        public void A29_PostgreSqlApplyUsesRegeneratedStatementsNotPreviewSplitting()
        {
            var source = Between(FormSource("SchemaBrowserForm.TableEdit.cs"), "private void ApplyEdit()", "private bool ShouldCreateApplyEditSavePoint(");
            var beforeExecution = Between(source, "GenerateSqlPreview();", "var hasSavePoint = false;");

            Assert.IsTrue(beforeExecution.Contains("isPostgreSql && _postgreSqlPreviewStatements == null"));
            Assert.IsTrue(beforeExecution.Contains("return;"));
            Assert.IsTrue(source.Contains("isPostgreSql ? _postgreSqlPreviewStatements.ToArray()"));
            Assert.IsTrue(source.Contains("isPostgreSql ? new[] { parts[i] }"));
        }

        [TestMethod]
        public void A30_PostgreSqlPreviewAndBinaryRefuseUnverifiedRowAndScope()
        {
            var source = FormSource("SchemaBrowserForm.SqlPreview.PostgreSql.cs");
            var row = Between(source, "private DataRow ResolvePostgreSqlGridRow(", "private bool TryGetPostgreSqlBrowserColumn(");
            var reject = Between(source, "private string RejectPostgreSqlPreview()", "private DataRow ResolvePostgreSqlGridRow(");
            var clear = Between(source, "private void ClearPostgreSqlPreview()", "private string RejectPostgreSqlPreview()");
            var binary = FormSource("SchemaBrowserForm.TableEdit.Binary.cs");

            Assert.IsTrue(row.Contains("GetDataBoundItem("));
            Assert.IsFalse(row.Contains("Rows[displayRowIndex]"));
            Assert.IsTrue(source.Contains("_columnInfoCollector.TryGet(name, SchemaNode, _selectedTableName, out info)"));
            Assert.IsTrue(reject.Contains("ClearPostgreSqlPreview();"));
            Assert.IsTrue(clear.Contains("_postgreSqlPreviewStatements = null;"));
            Assert.IsTrue(binary.Contains("GetPostgreSqlBrowserPrimaryKeys(currentRow?.Table)"));
            Assert.IsTrue(FormSource("SchemaBrowserForm.TableDataQuery.cs").Contains("QuoteIdentifier(DataSourceType.PostgreSql, MyGlobal.Row_Id_PK_JQ)"));
            Assert.IsTrue(source.Contains("catalogNames.Count != table.Columns.Count - 2"));
        }

        [TestMethod]
        public void A31_PostgreSqlBrowserRejectsCaseOnlyColumnCollisionsAfterDataTableLoad()
        {
            var source = new DataTable { CaseSensitive = true };

            foreach (var name in new[] { "Key", "key", "Amount", "amount" })
            {
                source.Columns.Add(name, typeof(int));
            }

            source.Rows.Add(1, 10, 100, 200);

            using (var reader = source.CreateDataReader())
            {
                var rawSchema = reader.GetSchemaTable();
                var loaded = new DataTable { CaseSensitive = true };

                loaded.Load(reader);

                Assert.IsFalse(HasExactBrowserColumns(rawSchema, loaded));
            }
        }

        [TestMethod]
        public void A32_PostgreSqlBrowserAcceptsUnambiguousRawNamesAndRejectsMetadataMismatch()
        {
            var data = new DataTable();
            var raw = new DataTable();

            raw.Columns.Add("ColumnName", typeof(string));
            raw.Columns.Add("ColumnOrdinal", typeof(int));

            foreach (var name in new[] { "R_O_W_1_D_P_K_J_Q", "KeyID", "line_no", "Amount", "amount_aux", " a\"b " })
            {
                raw.Rows.Add(name, data.Columns.Count);
                data.Columns.Add(name, typeof(string));
            }

            Assert.IsTrue(HasExactBrowserColumns(raw, data), "Empty data pages with a valid schema are supported.");
            Assert.IsFalse(HasExactBrowserColumns(null, data));
            Assert.IsFalse(HasExactBrowserColumns(raw, null));

            raw.Rows[2]["ColumnOrdinal"] = 1;

            Assert.IsFalse(HasExactBrowserColumns(raw, data), "Duplicate ordinals must not authorize a mapping.");

            raw.Rows[2]["ColumnOrdinal"] = 2;
            data.Columns[3].ColumnName = "amount";

            Assert.IsFalse(HasExactBrowserColumns(raw, data), "Do not accept a case-insensitive materialized name.");
        }

        [TestMethod]
        public void A33_PostgreSqlBrowserChecksDataIdentityBeforeBindingAndRevokesWrites()
        {
            var source = FormSource("SchemaBrowserForm.cs");
            var execution = Between(source, "private string ExecuteQuery100Rows(", "private static bool HasExactPostgreSqlBrowserDataColumns(");
            var pg = Between(execution, "case DataSourceType.PostgreSql:", "case DataSourceType.SqlServer:");
            var guard = Between(pg, "if (pageLength > 0", "ArrangeDataTable(");
            var reject = Between(source, "private void RejectPostgreSqlBrowserDataColumns(", "private void CopyDataFromDataGrid()");

            Assert.IsTrue(guard.Contains("HasExactPostgreSqlBrowserDataColumns(_dtRawSchemaTable, _dtTableData)"));
            Assert.IsTrue(guard.Contains("RejectPostgreSqlBrowserDataColumns(isTop100Rows)"));
            Assert.IsTrue(guard.Contains("string.IsNullOrEmpty(errorMessage)"));
            Assert.IsTrue(reject.Contains("_dtTableData = null;"));
            Assert.IsTrue(reject.Contains("c1Grid100RowsTop.DataSource = null;"));
            Assert.IsTrue(reject.Contains("c1GridData.DataSource = null;"));
            Assert.IsTrue(reject.Contains("_tableApplyRequiresReload = true;"));
            Assert.IsTrue(reject.Contains("ClearPostgreSqlPreview();"));
            Assert.IsTrue(reject.Contains("SetApplyCancelButtonsEnabled(false);"));
            Assert.IsTrue(reject.Contains("if (_isRefreshingTableData)"));
        }

        [TestMethod]
        public void A34_PostgreSqlColumnCommentsQuoteEachRawRegclassComponent()
        {
            var type = ProductionType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table.PostgreSqlTableColumnCommentsSqlBuilder");
            var single = InvokeSql(type, "BuildColumnCommentsInfo", "Sales.Dept", "ReadView");
            var multi = BuildColumnCommentsSql(("Sales.Dept", "ReadView"), ("public", "A_test2"), ("public", "a_test2"));

            foreach (var sql in new[] { single, multi })
            {
                Assert.IsTrue(sql.Contains("FORMAT('%I.%I', cols.Table_Schema, cols.Table_Name)::regclass::oid"));
                Assert.IsFalse(sql.Contains("|| '.' ||"));
            }

            Assert.IsTrue(multi.Contains("('Sales.Dept', 'ReadView')"));
            Assert.IsTrue(multi.Contains("('public', 'A_test2')"));
            Assert.IsTrue(multi.Contains("('public', 'a_test2')"));
        }

        [TestMethod]
        public void A35_PostgreSqlColumnCommentsPreserveLiteralValuesAndRejectInvalidScope()
        {
            var type = ProductionType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table.PostgreSqlTableColumnCommentsSqlBuilder");
            var single = InvokeSql(type, "BuildColumnCommentsInfo", " Sales ", "O'\\Brien");
            var multi = BuildColumnCommentsSql((" Sales ", "O'\\Brien"));

            foreach (var sql in new[] { single, multi })
            {
                Assert.IsTrue(sql.Contains("' Sales '"));
                Assert.IsTrue(sql.Contains("E'O''\\\\Brien'"));
            }

            Assert.AreEqual(string.Empty, InvokeSql(type, "BuildColumnCommentsInfo", "", "ReadView"));
            Assert.AreEqual(string.Empty, BuildColumnCommentsSql(("public", "ok"), ("public", "a\0b")));
        }

        [TestMethod]
        public void A36_PostgreSqlCommentsDispatcherPreservesRawScopeWithoutChangingOtherProviders()
        {
            var source = Between(ProductionSource("DatabaseSqlExecutor.cs"), "public static DataTable GetColumnComments(", "public static DataTable GetColumnDefaultValue(");

            Assert.IsTrue(source.Contains("Schema: sourceType == DataSourceType.PostgreSql ? t.Schema : (t.Schema ?? string.Empty).Trim()"));
            Assert.IsTrue(source.Contains("Table: sourceType == DataSourceType.PostgreSql ? t.Table : t.Table.Trim()"));
            Assert.IsTrue(source.Contains("PostgreSqlTableColumnCommentsSqlBuilder.Build(tableList)"));
        }

        [TestMethod]
        public void A37_PostgreSqlDecoratedViewTypeResolvesExactParentInBothDirections()
        {
            const string decoratedType = "Views\u00A0(2)";
            const string firstScope = "JqV13aG.20261206";
            const string secondScope = "jq_v13a_g_20261206";

            var metadata = GroupIdentityMetadata();

            metadata.Rows.Add(firstScope, decoratedType, "ReadViewR1");
            metadata.Rows.Add(secondScope, decoratedType, "ReadViewR1");

            AssertExactGroupIdentity(ResolveGroupIdentity(metadata, decoratedType, "ReadViewR1", secondScope), secondScope);
            AssertExactGroupIdentity(ResolveGroupIdentity(metadata, decoratedType, "ReadViewR1", firstScope), firstScope);
        }

        [TestMethod]
        public void A38_PostgreSqlDecoratedTableTypeResolvesExactParent()
        {
            const string decoratedType = "Tables\u00A0(2)";

            var metadata = GroupIdentityMetadata();

            metadata.Rows.Add("public", decoratedType, "MixedCaseTarget");
            metadata.Rows.Add("Sales", decoratedType, "MixedCaseTarget");

            AssertExactGroupIdentity(ResolveGroupIdentity(metadata, decoratedType, "MixedCaseTarget", "Sales"), "Sales");
        }

        [TestMethod]
        public void A39_PostgreSqlDecoratedViewRejectsMissingOrNonmatchingParent()
        {
            const string decoratedType = "Views\u00A0(2)";

            var metadata = GroupIdentityMetadata();

            metadata.Rows.Add("public", decoratedType, "ReadViewR1");

            foreach (var scope in new[] { "", "PUBLIC", "Sales" })
            {
                var selection = ResolveGroupIdentity(metadata, decoratedType, "ReadViewR1", scope);

                Assert.AreEqual(SchemaExplorerSelectionKind.Invalid, selection.Kind, scope);
                Assert.IsTrue(string.IsNullOrEmpty(selection.SchemaNode), scope);
            }
        }

        [TestMethod]
        public void A40_PostgreSqlExactViewRejectsMissingMetadata()
        {
            const string decoratedType = "Views\u00A0(2)";

            foreach (var metadata in new[] { GroupIdentityMetadata(), null })
            {
                var selection = ResolveGroupIdentity(metadata, decoratedType, "ReadViewR1", "public");

                Assert.AreEqual(SchemaExplorerSelectionKind.Invalid, selection.Kind);
                Assert.IsTrue(string.IsNullOrEmpty(selection.SchemaNode));
            }
        }

        [TestMethod]
        public void A41_PostgreSqlCanonicalViewTypeRetainsExactParentProtection()
        {
            var metadata = GroupIdentityMetadata();

            metadata.Rows.Add("public", "Views", "ReadViewR1");
            metadata.Rows.Add("Sales", "Views", "ReadViewR1");

            AssertExactGroupIdentity(ResolveGroupIdentity(metadata, "Views", "ReadViewR1", "Sales"), "Sales");

            var selection = ResolveGroupIdentity(metadata, "Views", "ReadViewR1", "sales");

            Assert.AreEqual(SchemaExplorerSelectionKind.Invalid, selection.Kind);
            Assert.IsTrue(string.IsNullOrEmpty(selection.SchemaNode));
        }

        //LR-S-V13b-A: generated DDL must preserve raw catalog identity and server-generated SQL.
        private const string V13bScope = "Sales.Dept";
        private const string V13bTable = "MixedCaseTarget";
        private const string V13bQualifiedTable = "\"Sales.Dept\".\"MixedCaseTarget\"";
        private const string V13bDefinition = "CREATE TABLE IF NOT EXISTS \"Sales.Dept\".\"MixedCaseTarget\"\r\n(\r\n    \"KeyID\" integer NOT NULL#$@";
        private const string V13bConstraint = "PRIMARY KEY (\"KeyID\")";
        private const string V13bGrant = "GRANT SELECT ON TABLE \"Sales.Dept\".\"MixedCaseTarget\" TO \"Role A\";";
        private const string V13bIndex = "CREATE INDEX \"Index A\" ON \"Sales.Dept\".\"MixedCaseTarget\" USING btree (\"KeyID\");";
        private const string V13bTriggerAction = "EXECUTE FUNCTION \"Sales.Dept\".\"TriggerFn\"()";

        [TestMethod]
        public void V13b_B01_TableDropTemplateQuotesExactTarget()
        {
            var script = V13bBuildTable();

            V13bAssertSql(script, "-- DROP TABLE IF EXISTS", V13bQualifiedTable + ";");
        }

        [TestMethod]
        public void V13b_B02_TableOwnerQuotesTargetAndRawRole()
        {
            var script = V13bBuildTable();

            V13bAssertSql(script, "ALTER TABLE IF EXISTS", V13bQualifiedTable);
            V13bAssertSql(script, "OWNER TO", "\"Role A\";");
        }

        [TestMethod]
        public void V13b_B03_ConstraintQuotesRawNameWithoutQuotingDefinition()
        {
            V13bAssertSql(V13bBuildTable(), "CONSTRAINT", "\"MixedCaseTarget_pkey\" " + V13bConstraint);
        }

        [TestMethod]
        public void V13b_B04_TableAndColumnCommentsQuoteEachRawPart()
        {
            var script = V13bBuildTable();

            V13bAssertSql(script, "COMMENT ON TABLE", V13bQualifiedTable);
            V13bAssertSql(script, "COMMENT ON COLUMN", V13bQualifiedTable + ".\"a\"\"b\"");
        }

        [TestMethod]
        public void V13b_B05_TableIndexAndTriggerTemplatesPreserveRawIdentity()
        {
            var script = V13bBuildTable();

            V13bAssertSql(script, "-- DROP INDEX IF EXISTS", "\"Sales.Dept\".\"Index A\";");
            V13bAssertSql(script, "-- DROP TRIGGER", "\"Trigger A\" ON " + V13bQualifiedTable);
            V13bAssertSql(script, "CREATE TRIGGER", "\"Trigger A\"");
            V13bAssertSql(script, "ON", V13bQualifiedTable);
        }

        [TestMethod]
        public void V13b_B06_ServerGeneratedFragmentsAreNotQuotedAgain()
        {
            var script = V13bBuildTable();

            Assert.IsTrue(script.Contains(V13bDefinition.Replace("#$@", string.Empty)));
            Assert.IsTrue(script.Contains(V13bConstraint));
            Assert.IsTrue(script.Contains(V13bGrant));
            Assert.IsTrue(script.Contains(V13bIndex));
            Assert.IsTrue(script.Contains(V13bTriggerAction));
        }

        [TestMethod]
        public void V13b_B07_ViewDropTemplateQuotesExactTarget()
        {
            const string definition = "CREATE OR REPLACE VIEW \"Sales.Dept\".\"ReadView\" AS SELECT 1;";

            var script = V13bBuildScript(V13bScope, "Views", "ReadView", V13bRows(new[] { "Definition" }, definition), V13bRows(new[] { "Owner" }));

            V13bAssertSql(script, "-- DROP VIEW", "\"Sales.Dept\".\"ReadView\";");

            Assert.IsTrue(script.Contains(definition));
        }

        [TestMethod]
        public void V13b_B08_StandaloneIndexQuotesTargetAndRole()
        {
            var script = V13bBuildScript(V13bScope, "Indexes", "Index A", V13bRows(new[] { "IndexName", "IndexDefinition", "IndexOwner" }, "Index A", V13bIndex, "Role A"));

            V13bAssertSql(script, "-- DROP INDEX IF EXISTS", "\"Sales.Dept\".\"Index A\";");
            V13bAssertSql(script, "-- OWNER (inherited from table):", "\"Role A\"");

            Assert.IsFalse(Regex.IsMatch(script, @"(?im)^\s*ALTER INDEX\b"), "Index ownership is inherited from the table.");
            Assert.IsTrue(script.Contains(V13bIndex));
        }

        [TestMethod]
        public void V13b_B09_RoutineDropTemplatesQuoteNameNotArgumentSyntax()
        {
            const string function = "CREATE OR REPLACE FUNCTION \"Sales.Dept\".\"DoWork\"(integer) RETURNS integer LANGUAGE sql AS $$ SELECT $1; $$;";
            const string procedure = "CREATE OR REPLACE PROCEDURE \"Sales.Dept\".\"DoWork\"(integer) LANGUAGE sql AS $$ SELECT $1; $$;";
            const string trigger = "CREATE OR REPLACE FUNCTION \"Sales.Dept\".\"TriggerFn\"() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RETURN NEW; END; $$;";

            V13bAssertSql(V13bBuildScript(V13bScope, "Functions", "DoWork(integer)", V13bRows(new[] { "Definition", "IdentityArguments" }, function, "integer")), "-- DROP FUNCTION", "\"Sales.Dept\".\"DoWork\"(integer);");
            V13bAssertSql(V13bBuildScript(V13bScope, "Procedures", "DoWork(integer)", V13bRows(new[] { "RoutineDefinition", "IdentityArguments", "DbName", "ProcedureName" }, procedure, "integer", V13bScope, "DoWork")), "-- DROP PROCEDURE", "\"Sales.Dept\".\"DoWork\"(integer);");
            V13bAssertSql(V13bBuildScript(V13bScope, "Triggers", "TriggerFn", V13bRows(new[] { "Definition", "IdentityArguments" }, trigger, "")), "-- DROP FUNCTION", "\"Sales.Dept\".\"TriggerFn\"();");
        }

        [TestMethod]
        public void V13b_B10_RequestKeepsRawMetadataNames()
        {
            var type = ProductionType("JasonQuery.Core.Database.CreateScript.PostgreSql.PostgreSqlCreateScriptRequest");
            var create = type.GetMethod("Create", BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(create);

            var request = create.Invoke(null, new object[] { " Sales ", "Tables", " \"A_test2\" ", " Db ", ">=11" });

            Assert.AreEqual(" Sales ", type.GetProperty("SchemaNode").GetValue(request));
            Assert.AreEqual(" \"A_test2\" ", type.GetProperty("SchemaName").GetValue(request));
            Assert.AreEqual(" \"A_test2\" ", type.GetProperty("ObjectName").GetValue(request));
            Assert.AreEqual(" Db ", type.GetProperty("DatabaseName").GetValue(request));
        }

        [TestMethod]
        public void V13b_B11_TableCatalogQueriesEscapeRawNamesAsLiterals()
        {
            var type = V13bCreateBuilder("PostgreSqlTableCreateScriptSqlBuilder");

            foreach (var name in new[] { "BuildTableDefinitionSql", "BuildTableOwnerSql", "BuildTableGrantSql", "BuildTableNonUniqueIndexSql", "BuildTableCommentSql" })
            {
                V13bAssertCatalogEscapes(V13bInvokeBuilder(type, name, "O'\\Brien", "A'\\B"), name);
            }

            foreach (var name in new[] { "BuildColumnCommentSql", "BuildTableTriggerSql" })
            {
                var sql = V13bInvokeBuilder(type, name, "Db'\\Name", "O'\\Brien", "A'\\B");

                V13bAssertCatalogEscapes(sql, name);

                Assert.IsTrue(sql.Contains("E'Db''\\\\Name'"), name);
            }
        }

        [TestMethod]
        public void V13b_B12_ViewAndIndexCatalogQueriesEscapeRawNamesAndViewOwner()
        {
            var view = V13bCreateBuilder("PostgreSqlViewCreateScriptSqlBuilder");
            var index = ProductionType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.CreateScript.Index.PostgreSqlIndexCreateScriptSqlBuilder");
            var owner = V13bInvokeBuilder(view, "BuildViewOwnerSql", "O'\\Brien", "A'\\B");

            V13bAssertCatalogEscapes(V13bInvokeBuilder(view, "BuildViewDefinitionSql", "O'\\Brien", "A'\\B"), "View definition");
            V13bAssertCatalogEscapes(owner, "View owner");
            V13bAssertCatalogEscapes(V13bInvokeBuilder(index, "BuildIndexDefinitionSql", "O'\\Brien", "A'\\B"), "Index definition");

            Assert.IsFalse(owner.Contains("|| r.rolname ||"), "A raw role must be quoted when the server assembles OWNER TO.");

            Assert.IsTrue(Regex.IsMatch(owner, @"quote_ident\s*\(\s*r\.rolname\s*\)", RegexOptions.IgnoreCase)
                          || Regex.IsMatch(owner, @"FORMAT\s*\([^\r\n]*%I[^\r\n]*r\.rolname", RegexOptions.IgnoreCase),
                          "Preserve the raw role through PostgreSQL identifier quoting.");
        }

        [TestMethod]
        public void V13b_B13_TableDefinitionQuotesSchemaSeparatelyFromObject()
        {
            var sql = V13bInvokeBuilder(V13bCreateBuilder("PostgreSqlTableCreateScriptSqlBuilder"), "BuildTableDefinitionSql", "Sales.Dept", "MixedCaseTarget");

            Assert.IsFalse(Regex.IsMatch(sql, @"n\.nspname\s*\|\|\s*'\.'"), "Do not concatenate an unquoted catalog schema into a qualified identifier.");
        }

        [TestMethod]
        public void V13b_B14_TableDefinitionIncludesCatalogDefaultExpression()
        {
            var sql = V13bInvokeBuilder(V13bCreateBuilder("PostgreSqlTableCreateScriptSqlBuilder"), "BuildTableDefinitionSql", "public", "MixedCaseTarget");

            Assert.IsTrue(Regex.IsMatch(sql, @"\bpg_attrdef\b", RegexOptions.IgnoreCase), "Read actual per-column default metadata.");
            Assert.IsTrue(Regex.IsMatch(sql, @"\bpg_get_expr\s*\(", RegexOptions.IgnoreCase), "Preserve the server-generated default expression.");
            Assert.IsTrue(Regex.IsMatch(sql, @"\bDEFAULT\b", RegexOptions.IgnoreCase));
        }

        [TestMethod]
        public void V13b_B15_CommentTextEscapesQuotesAndBackslashesIndependentlyOfSession()
        {
            var script = V13bBuildTable();

            V13bAssertSql(script, "IS", "E'O''\\\\Brien';");
        }

        [TestMethod]
        public void V13b_B16_RoutineDefinitionDoesNotFallBackToUnmatchedOverload()
        {
            var rows = V13bRows(new[] { "Definition", "IdentityArguments" }, "CREATE OR REPLACE FUNCTION \"Sales.Dept\".\"DoWork\"(text) RETURNS integer LANGUAGE sql AS $$ SELECT 1; $$;", "text");

            rows.Rows.Add("CREATE OR REPLACE FUNCTION \"Sales.Dept\".\"DoWork\"(numeric) RETURNS integer LANGUAGE sql AS $$ SELECT 2; $$;", "numeric");

            var script = V13bBuildScript(V13bScope, "Functions", "DoWork(integer)", rows);

            Assert.IsTrue(string.IsNullOrWhiteSpace(script), "An unresolved overload must not publish the first unrelated routine definition.");
        }

        [TestMethod]
        public void V13b_B17_RoutineCatalogEscapesScopeNameAndSignature()
        {
            var routine = V13bCreateBuilder("PostgreSqlRoutineCreateScriptSqlBuilder");
            var trigger = V13bCreateBuilder("PostgreSqlTriggerCreateScriptSqlBuilder");

            foreach (var name in new[] { "BuildFunctionDefinitionSql_Pre11", "BuildFunctionDefinitionSql_Post11", "BuildProcedureDefinitionSql_Post11" })
            {
                V13bAssertCatalogEscapes(V13bInvokeBuilder(routine, name, "O'\\Brien", "A'\\B"), name);
            }

            foreach (var name in new[] { "BuildSpecificFunctionDefinitionSql_Post11", "BuildSpecificProcedureDefinitionSql_Post11" })
            {
                var sql = V13bInvokeBuilder(routine, name, "O'\\Brien", "A'\\B", "x O'\\Brien");

                V13bAssertCatalogEscapes(sql, name);

                Assert.IsTrue(sql.Contains("E'x O''\\\\Brien'"), name);
                Assert.IsTrue(V13bInvokeBuilder(routine, name, "public", "f", "").Contains("= ''"));
            }

            foreach (var name in new[] { "BuildTriggerDefinitionSql10", "BuildTriggerDefinitionSql11" })
            {
                V13bAssertCatalogEscapes(V13bInvokeBuilder(trigger, name, "O'\\Brien", "A'\\B"), name);
            }
        }

        [TestMethod]
        public void V13b_B18_RoutineRequiresUniqueCatalogIdentityEvenForSingleCandidate()
        {
            const string definition = "CREATE OR REPLACE FUNCTION \"Sales.Dept\".\"DoWork\"(text) RETURNS integer LANGUAGE sql AS $$ SELECT 1; $$;";

            var rows = V13bRows(new[] { "Definition", "IdentityArguments" }, definition, "text");

            Assert.AreEqual(string.Empty, V13bBuildScript(V13bScope, "Functions", "DoWork(integer)", rows));
            Assert.AreEqual(string.Empty, V13bBuildScript(V13bScope, "Functions", "DoWork()", rows));

            rows.Rows.Add(definition, "text");

            Assert.AreEqual(string.Empty, V13bBuildScript(V13bScope, "Functions", "DoWork(text)", rows));
            Assert.AreEqual(string.Empty, V13bBuildScript(V13bScope, "Functions", "DoWork(text)", V13bRows(new[] { "Definition" }, definition)));
        }

        [TestMethod]
        public void V13b_B19_RoutineDropUsesIdentityArgumentsNotCreateDeclaration()
        {
            const string definition = "CREATE OR REPLACE FUNCTION \"Sales.Dept\".\"DoWork\"(x integer DEFAULT 1) RETURNS integer LANGUAGE sql AS $$ SELECT x; $$;";

            var rows = V13bRows(new[] { "Definition", "IdentityArguments" }, definition, "x integer");
            var script = V13bBuildScript(V13bScope, "Functions", "DoWork(x integer)", rows);

            V13bAssertSql(script, "-- DROP FUNCTION", "\"Sales.Dept\".\"DoWork\"(x integer);");

            Assert.IsTrue(script.Contains("DEFAULT 1"));
        }

        [TestMethod]
        public void V13b_B20_StandaloneIndexRejectsDifferentCatalogTarget()
        {
            var rows = V13bRows(new[] { "IndexName", "IndexDefinition", "IndexOwner" }, "index a", V13bIndex, "Role A");

            Assert.AreEqual(string.Empty, V13bBuildScript(V13bScope, "Indexes", "Index A", rows));
        }

        [TestMethod]
        public void V13b_B21_TableDefinitionPreservesSchemaAndLiveColumnOrder()
        {
            var sql = V13bInvokeBuilder(V13bCreateBuilder("PostgreSqlTableCreateScriptSqlBuilder"), "BuildTableDefinitionSql", "Sales.Dept", "MixedCaseTarget");

            Assert.IsTrue(sql.Contains("quote_ident(n.nspname) || '.'"));
            Assert.IsTrue(sql.Contains("%s%I"));
            Assert.IsTrue(sql.Contains("NOT a.attisdropped"));
            Assert.IsTrue(sql.Contains("ORDER BY a.attnum"));
            Assert.IsTrue(sql.Contains("WHEN 't' THEN 'temporary '"));
            Assert.IsTrue(sql.Contains("WHEN 'u' THEN 'unlogged '"));
        }

        [TestMethod]
        public void V13b_B22_DefaultAndGeneratedColumnKindsRemainDistinct()
        {
            var sql = V13bInvokeBuilder(V13bCreateBuilder("PostgreSqlTableCreateScriptSqlBuilder"), "BuildTableDefinitionSql", "public", "MixedCaseTarget");

            Assert.IsTrue(sql.Contains("LEFT JOIN pg_catalog.pg_attrdef ad ON ad.adrelid = a.attrelid AND ad.adnum = a.attnum"));
            Assert.IsTrue(sql.Contains("row_to_json(a)->>'attidentity'"));
            Assert.IsTrue(sql.Contains("row_to_json(a)->>'attgenerated'"));
            Assert.IsFalse(Regex.IsMatch(sql, @"\ba\.att(?:identity|generated)\b"), "Do not reference catalog fields absent on older servers.");
            Assert.IsTrue(sql.Contains("WHEN flags.identity_kind = 'a' THEN ' GENERATED ALWAYS AS IDENTITY'"));
            Assert.IsTrue(sql.Contains("WHEN flags.identity_kind = 'd' THEN ' GENERATED BY DEFAULT AS IDENTITY'"));
            Assert.IsTrue(sql.Contains("WHEN flags.generated_kind = 's' THEN ' GENERATED ALWAYS AS ('"));
            Assert.IsTrue(sql.Contains("WHEN flags.generated_kind = 'v' THEN ' GENERATED ALWAYS AS ('"));
            Assert.IsTrue(sql.Contains("WHEN ad.oid IS NOT NULL THEN ' DEFAULT ' || pg_catalog.pg_get_expr(ad.adbin, ad.adrelid)"));
            Assert.IsTrue(sql.IndexOf("WHEN flags.generated_kind = 'v'", StringComparison.Ordinal) < sql.IndexOf("WHEN ad.oid IS NOT NULL THEN ' DEFAULT '", StringComparison.Ordinal));
            Assert.IsTrue(sql.Contains("HAVING BOOL_AND"));
            Assert.IsTrue(sql.Contains("Identity sequence options are not included."));
        }

        [TestMethod]
        public void V13b_B23_RoutineDeclarationAndBodyRemainVerbatim()
        {
            const string definition = "CREATE OR REPLACE FUNCTION \"Sales.Dept\".\"DoWork\"(x text DEFAULT 'a  LANGUAGE b')\nRETURNS text\nLANGUAGE sql\nAS $body$\nSELECT 'a  b\n\n  c';  \n$body$;\n";

            var script = V13bBuildScript(V13bScope, "Functions", "DoWork(x text)", V13bRows(new[] { "Definition", "IdentityArguments" }, definition, "x text"));

            Assert.AreEqual("-- Function: \"Sales.Dept\".\"DoWork\"(x text)\r\n-- DROP FUNCTION \"Sales.Dept\".\"DoWork\"(x text);\r\n\r\n" + definition, script);
        }

        [TestMethod]
        public void V13b_B24_ViewAndIndexPreserveCatalogLiteralWhitespace()
        {
            const string view = "CREATE OR REPLACE VIEW \"Sales.Dept\".\"ReadView\" AS SELECT 'a  \n\n  b' AS v;\n";
            const string index = "CREATE INDEX \"Index A\" ON \"Sales.Dept\".\"MixedCaseTarget\" ((\"KeyID\"::text || 'a  \n\n  b'));";

            var viewScript = V13bBuildScript(V13bScope, "Views", "ReadView", V13bRows(new[] { "Definition" }, view), V13bRows(new[] { "Owner" }));
            var indexScript = V13bBuildScript(V13bScope, "Indexes", "Index A", V13bRows(new[] { "IndexName", "IndexDefinition", "IndexOwner" }, "Index A", index, "Role A"));

            Assert.IsTrue(viewScript.EndsWith(view, StringComparison.Ordinal));
            Assert.IsTrue(indexScript.Contains(index));
        }

        [TestMethod]
        public void V13b_B25_TableDefinitionPreservesDefaultLiteralAndInternalMarker()
        {
            const string definition = "CREATE TABLE IF NOT EXISTS \"Sales.Dept\".\"MixedCaseTarget\"\n(\n    \"Note\" text DEFAULT 'a#$@  \n\n  b'#$@";

            var script = V13bBuildScript
            (
                V13bScope, "Tables", V13bTable,
                V13bRows(new[] { "Sql", "oid" }, definition, "12345"),
                V13bRows(new[] { "conname", "info" }),
                V13bRows(new[] { "TableOwner" }),
                V13bRows(new[] { "Grant_Info" }),
                V13bRows(new[] { "IndexName", "IndexDefinition" }),
                V13bRows(new[] { "obj_description" }),
                V13bRows(new[] { "Column_Name", "Description" }),
                V13bRows(new[] { "Trigger_Name", "Action_Timing", "Event_Manipulation", "Action_Orientation", "Action_Statement" })
            );

            Assert.IsTrue(script.Contains(definition.Substring(0, definition.Length - 3) + "\r\n);"));
            Assert.AreEqual(1, Regex.Matches(script, Regex.Escape("#$@")).Count);
        }

        [TestMethod]
        public void V13b_B26_IndexDefinitionWithoutTerminatorGetsOne()
        {
            var definition = V13bIndex.TrimEnd(';');
            var tableScript = V13bBuildTable(definition);
            var indexScript = V13bBuildScript(V13bScope, "Indexes", "Index A", V13bRows(new[] { "IndexName", "IndexDefinition", "IndexOwner" }, "Index A", definition, "Role A"));

            Assert.IsTrue(tableScript.Contains(definition + ";\r\n"), "Table index needs a statement terminator.");
            Assert.IsTrue(indexScript.Contains(definition + ";\r\n"), "Standalone index needs a statement terminator.");
        }

        [TestMethod]
        public void V13b_B27_IndexDefinitionWithTerminatorDoesNotDuplicateIt()
        {
            var tableScript = V13bBuildTable(V13bIndex);
            var indexScript = V13bBuildScript(V13bScope, "Indexes", "Index A", V13bRows(new[] { "IndexName", "IndexDefinition", "IndexOwner" }, "Index A", V13bIndex, "Role A"));

            Assert.IsTrue(tableScript.Contains(V13bIndex + "\r\n"));
            Assert.IsTrue(indexScript.Contains(V13bIndex + "\r\n"));
            Assert.IsFalse(tableScript.Contains(V13bIndex + ";"));
            Assert.IsFalse(indexScript.Contains(V13bIndex + ";"));
        }

        [TestMethod]
        public void V13b_B28_DataGridContextMenuUsesMatchingCommitRollbackIcons()
        {
            var source = Between(FormSource("SchemaBrowserForm.cs"), "private void c1Grid_MouseDown(", "private bool IsGridDataColumnUpdateSupported(");

            Assert.IsTrue(source.Contains("var commitIconName = $\"Commit{iconSuffix} 16x16.ico\";"));
            Assert.IsTrue(source.Contains("var rollbackIconName = $\"Rollback{iconSuffix} 16x16.ico\";"));
            Assert.IsTrue(source.Contains("? $\" {MyLibrary.CommitRollbackIcon}\" : string.Empty;"));
            Assert.IsTrue(source.Contains("_gridContextMenu.Items[GridColumn.Commit].Image = IconManager.GetImage(MyGlobal.IconLibrary, commitIconName);"));
            Assert.IsTrue(source.Contains("_gridContextMenu.Items[GridColumn.Rollback].Image = IconManager.GetImage(MyGlobal.IconLibrary, rollbackIconName);"));
            Assert.IsFalse(source.Contains("_gridContextMenu.Items[GridColumn.Commit].Image = IconManager.GetImage(MyGlobal.IconLibrary, rollbackIconName);"));
        }

        //G09: source wiring regression for the observed custom Editor.Leave write-back.
        [TestMethod]
        public void V13ab_B29_FilterEditorCannotCaptureDataRow()
        {
            var source = Between(FormSource("SchemaBrowserForm.GridFormat.EditorRegistry.cs"), "private bool PrepareDataGridColumnEditorForEdit(", "private void ReleaseDataGridColumnEditorAfterNativeExit(");
            var capture = source.IndexOf("definition.EditingRow = dataRow;", StringComparison.Ordinal);
            var attach = source.IndexOf("column.Editor = definition.Editor;", StringComparison.Ordinal);
            var guard = Regex.Match(source, @"if\s*\(\s*c1GridData\.EditActive\s*\|\|\s*c1GridData\.FocusedSplit\?\.FilterActive\s*==\s*true\s*\)\s*\{\s*return\s+false\s*;\s*\}");

            Assert.IsTrue(guard.Success && capture > guard.Index + guard.Length, "FilterBar must be rejected before capturing the data row.");
            Assert.IsTrue(attach > capture, "Only a captured data row may own the registered editor.");
        }

        [TestMethod]
        public void V13ab_B30_EditorLeaveRequiresCapturedCurrentTableRow()
        {
            var source = Between(FormSource("SchemaBrowserForm.GridFormat.EditorRegistry.cs"), "private void GridDataColumnEditor_Leave(", "private void RestoreInvalidGridEditorValue(");
            var leave = Between(source, "private void GridDataColumnEditor_Leave(", "private DataRow GetGridEditorBoundRow(");
            var guard = Between(leave, "var editingRow = definition.EditingRow;", "var inputValue = editor.Text");

            Assert.IsTrue(guard.Contains("!IsUsableTableDataRow(editingRow)"));
            Assert.IsTrue(guard.Contains("ReferenceEquals(editingRow.Table, _dtTableData)"));
            Assert.IsTrue(guard.Contains("ClearGridEditorEditingState(definition);"));
            Assert.IsTrue(guard.Contains("return;"));
            Assert.IsFalse(leave.Contains("GetDataRowFromGridDisplayRow("));
            Assert.IsFalse(leave.Contains("GetGridEditorBoundRow("));
        }

        [TestMethod]
        public void V13ab_B31_FilterRevokesCapturedEditorRowsBeforeRebinding()
        {
            var source = Between(FormSource("SchemaBrowserForm.cs"), "private void c1GridData_Filter(", "private string BuildDataGridFilterCondition(");
            var invalidate = source.IndexOf("ClearGridDataColumnEditorSessions();", StringComparison.Ordinal);
            var equal = source.IndexOf("if (dataView.RowFilter == condition)", StringComparison.Ordinal);
            var filter = source.IndexOf("dataView.RowFilter = condition;", StringComparison.Ordinal);

            Assert.IsTrue(invalidate >= 0 && equal > invalidate && filter > equal);

            var registry = FormSource("SchemaBrowserForm.GridFormat.EditorRegistry.cs");
            var clear = Between(registry, "private void ClearGridDataColumnEditorSessions(", "private void RestoreInvalidGridEditorValue(");

            Assert.IsTrue(clear.Contains("foreach (var editor in _gridDataColumnEditors)"));
            Assert.IsTrue(clear.Contains("ClearGridEditorEditingState(definition);"));
        }

        [TestMethod]
        public void V13ab_B32_FilteredDisplayIndexNeverFallsBackToRawDataTableIndex()
        {
            var registry = FormSource("SchemaBrowserForm.GridFormat.EditorRegistry.cs");
            var capture = Between(registry, "private DataRow GetGridEditorBoundRow(", "private void ClearGridDataColumnEditorSessions(");

            Assert.IsTrue(capture.Contains("GetDataBoundItem("));
            Assert.IsTrue(capture.Contains("ReferenceEquals(row.Table, _dtTableData)"));
            Assert.IsFalse(capture.Contains("Rows["));

            var source = Between(FormSource("SchemaBrowserForm.TableEdit.CellEditor.cs"), "private DataRow GetDataRowFromGridDisplayRow(", "private void RefreshDataGridDisplayAfterCellEditorUpdate(");
            var guard = Between(source, "//A filtered display index is not a DataTable.Rows index.", "var fallbackRow =");

            Assert.IsTrue(guard.Contains("_dtTableData.DefaultView.RowFilter"));
            Assert.IsTrue(guard.Contains("return null;"));
        }

        [TestMethod]
        public void V13ab_B33_HiddenUpdateRemainsPendingUntilRestoredOrUnfiltered()
        {
            var table = CreateHiddenPendingFixture();
            var original = table.Copy();

            table.DefaultView.RowFilter = "Amount = 110";

            Assert.IsFalse(HasHiddenPendingRows(table, original));

            table.Rows[1]["Amount"] = 666;

            Assert.AreEqual(0, table.DefaultView.Count);
            Assert.IsTrue(HasHiddenPendingRows(table, original));

            table.DefaultView.RowFilter = string.Empty;

            Assert.IsFalse(HasHiddenPendingRows(table, original));

            table.DefaultView.RowFilter = "Amount = 110";
            table.Rows[1]["Amount"] = 110;

            Assert.IsFalse(HasHiddenPendingRows(table, original));

            original.Rows.RemoveAt(0);

            Assert.IsTrue(HasHiddenPendingRows(table, original), "An unresolved hidden original row must fail closed.");
        }

        [TestMethod]
        public void V13ab_B34_HiddenNewCloneAndDeleteMarkersArePendingEvenAfterAcceptChanges()
        {
            foreach (var mode in new[] { "NEW", "CLONE", "DEL" })
            {
                var table = CreateHiddenPendingFixture();
                var original = table.Copy();

                if (mode == "DEL")
                {
                    table.Rows[0]["Mode"] = mode;
                }
                else
                {
                    table.Rows.Add("3", 300, 30, mode);
                }

                table.AcceptChanges();
                table.DefaultView.RowFilter = "Amount = 110";

                Assert.IsTrue(HasHiddenPendingRows(table, original), mode);
            }
        }

        [TestMethod]
        public void V13ab_B35_MixedVisibleAndHiddenEditsRejectPartialBatchAtPreviewAndApply()
        {
            var table = CreateHiddenPendingFixture();
            var original = table.Copy();

            table.DefaultView.RowFilter = "Amount = 110";
            table.Rows[1]["Aux"] = 666;

            Assert.IsFalse(HasHiddenPendingRows(table, original));

            table.Rows[0]["Aux"] = 555;

            Assert.AreEqual(1, table.DefaultView.Count);
            Assert.IsTrue(HasHiddenPendingRows(table, original));

            var preview = FormSource("SchemaBrowserForm.SqlPreview.cs");
            var apply = FormSource("SchemaBrowserForm.TableEdit.cs");
            var previewGate = Between(preview, "private void GenerateSqlPreview()", "switch (_currentSourceType)");
            var applyGate = Between(apply, "private void ApplyEdit()", "var isSqlServer =");
            var lastMile = Between(apply, "var parts = isPostgreSql", "var shouldCreateSavePoint =");
            var rejection = Between(preview, "private bool RejectHiddenPendingTableEditBatch()", "private void GenerateSqlPreview()");

            Assert.IsTrue(previewGate.Contains("if (RejectHiddenPendingTableEditBatch())"));
            Assert.IsTrue(applyGate.Contains("if (RejectHiddenPendingTableEditBatch())"));
            Assert.IsTrue(lastMile.Contains("if (RejectHiddenPendingTableEditBatch())"));
            Assert.IsTrue(rejection.Contains("InvalidateHiddenPendingSqlPreview();"));
            Assert.IsTrue(rejection.Contains("return true;"));
            Assert.IsTrue(Between(apply, "private void ClearStagedSqlPreview()", "private void ClearSqlPreviewAfterCancelEdit()").Contains("_postgreSqlPreviewStatements = null;"));
        }

        [TestMethod]
        public void V13ab_B36_HiddenChangesDisableApplyButKeepCancelAndInvalidatePreview()
        {
            var status = FormSource("SchemaBrowserForm.TableEdit.ButtonStatus.cs");
            var method = Between(status, "private void UpdatePendingTableEditCommandStatus()", "private void MarkTransactionAsPending()");
            var zeroRows = Between(status, "if (_dtTableData == null || _dtTableData.Rows.Count == 0 || !hasVisibleRows)", "var isFound =");
            var edits = FormSource("SchemaBrowserForm.TableEdit.cs");
            var cancel = Between(edits, "private void CancelPendingTableEditChanges()", "private void btnCommit_Click(");

            Assert.IsTrue(zeroRows.Contains("UpdatePendingTableEditCommandStatus();"));
            Assert.IsTrue(method.Contains("var hasStagedTableChanges = HasVisibleTableEditMarkers() || hasHiddenChanges;"));
            Assert.IsTrue(method.Contains("InvalidateHiddenPendingSqlPreview();"));
            Assert.IsTrue(method.Contains("hasStagedTableChanges && !hasHiddenChanges && !_tableApplyRequiresReload && !_tableApplyLocked"));
            Assert.IsTrue(method.Contains("btnCancelEditData.Enabled = hasStagedTableChanges && !_tableApplyRequiresReload;"));
            Assert.IsTrue(cancel.Contains("if (!HasPendingTableEditChanges())"));
            Assert.IsTrue(cancel.Contains("_dtTableData = _dtOriginalTableData.Copy();"));
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void V13ab_B37_CloseRefreshAndObjectSwitchUseHiddenAwarePendingState()
        {
            var browser = FormSource("SchemaBrowserForm.cs");
            var close = Between(browser, "internal bool TryConfirmTabClose()", "private void ApplyLocalizationSetting()");
            var edits = FormSource("SchemaBrowserForm.TableEdit.cs");
            var pending = Between(edits, "private bool HasPendingTableEditChanges()", "private void SetApplyCancelButtonsEnabled(");

            Assert.IsTrue(close.Contains("if (!HasPendingTableEditChanges())"));
            Assert.IsFalse(close.Contains("_modifiedCells.Clear();"));

            var appClose = Between(FormSource("MainForm.cs"), "private bool TryConfirmApplicationBrowserClose()", "private bool IsCurrentApplicationBrowserCloseTarget(");

            Assert.IsTrue(appClose.Contains("target.Browser.TryConfirmTabClose()"));
            Assert.IsFalse(appClose.Contains("_modifiedCells.Clear();"));
            Assert.IsFalse(browser.Contains("CloseSchemaBrowserForm`"), "Retire the duplicate Timer close route; both entry points must use the hidden-aware direct confirmation.");
            Assert.IsTrue(browser.Contains("if (HasPendingTableEditChanges() || (IsSqlServer && HasTableLocalEditsToPreserve()))"));
            Assert.IsTrue(pending.Contains("HasVisibleTableEditMarkers() || HasHiddenPendingTableEditChanges()"));

            var refresh = Between(FormSource("SchemaBrowserForm.DisplaySchemaInfo.cs"), "private void RefreshTableData()", "private void DisplaySchemaInfo");

            Assert.IsTrue(refresh.Contains("HasTableLocalEditsToPreserve()") && refresh.Contains("MessageBoxDefaultButton.Button2"));

            var receiver = FormSource("SchemaBrowserForm.SchemaExplorerReceiver.cs");
            var protect = receiver.IndexOf("if (HasTableLocalEditsToPreserve())", StringComparison.Ordinal);
            var display = receiver.IndexOf("DisplaySchemaInfo(", StringComparison.Ordinal);

            Assert.IsTrue(protect >= 0 && display > protect, "Protect local edits before changing the current object.");
            Assert.IsTrue(FormSource("SchemaBrowserForm.LazyLoading.cs").Contains("_tableLocalEditsObserved || HasPendingTableEditChanges()"));
        }

        [TestMethod]
        public void V13ab_B38_DirectBinaryIsNotStagedButOtherHiddenChangesAreDetected()
        {
            var table = CreateHiddenPendingFixture();
            var original = table.Copy();

            table.DefaultView.RowFilter = "Amount = 110";
            table.Rows[0]["Aux"] = 99;

            Func<DataRow, string, bool> directBinary = (row, column) => ReferenceEquals(row, table.Rows[0]) && column == "Aux";

            Assert.IsTrue(HasHiddenPendingRows(table, original));
            Assert.IsFalse(HasHiddenPendingRows(table, original, directBinary));

            table.Rows[0]["Amount"] = 777;

            Assert.IsTrue(HasHiddenPendingRows(table, original, directBinary));
            Assert.IsTrue(FormSource("SchemaBrowserForm.TableEdit.Markers.cs").Contains("IsCellValueChanged, (row, columnName) => GetDirectBinaryChange(row, columnName) != null"));
        }

        private static DataTable CreateHiddenPendingFixture()
        {
            var table = new DataTable();

            table.Columns.Add("RowId", typeof(string));
            table.Columns.Add("Amount", typeof(int));
            table.Columns.Add("Aux", typeof(int));
            table.Columns.Add("Mode", typeof(string));
            table.Rows.Add("1", 100, 10, string.Empty);
            table.Rows.Add("2", 110, 20, string.Empty);
            table.AcceptChanges();

            return table;
        }

        private static bool HasHiddenPendingRows(DataTable table, DataTable original, Func<DataRow, string, bool> directBinary = null)
        {
            var map = original.Rows.Cast<DataRow>().ToDictionary(row => (string)row[0], StringComparer.Ordinal);
            Func<string, object, object, bool> changed = (column, before, after) => !Equals(before, after);
            Func<DataRow, string, bool> binary = directBinary ?? ((row, column) => false);
            var method = typeof(SchemaBrowserForm).GetMethod("HasHiddenPendingRows", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.IsNotNull(method);

            return (bool)method.Invoke(null, new object[] { table, map, "Mode", changed, binary });
        }

        private static Type V13bCreateBuilder(string name)
        {
            return ProductionType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.CreateScript." + name);
        }

        private static string V13bInvokeBuilder(Type type, string name, params string[] arguments)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method, name);

            return (string)method.Invoke(null, arguments.Cast<object>().ToArray());
        }

        private static void V13bAssertCatalogEscapes(string sql, string message)
        {
            Assert.IsTrue(sql.Contains("E'O''\\\\Brien'"), message);
            Assert.IsTrue(sql.Contains("E'A''\\\\B'"), message);
        }

        private static void V13bAssertSql(string script, string keywords, string exactSuffix)
        {
            //Only the keywords are case-insensitive. Raw identifiers and literals must be exact.
            Assert.IsTrue(Regex.IsMatch(script, @"(?m)^[ \t]*(?i:" + Regex.Escape(keywords) + @")\s+" + Regex.Escape(exactSuffix) + @"[ \t]*\r?$"), keywords + " " + exactSuffix + "\r\n" + script);
        }

        private static DataTable V13bRows(string[] columns, params object[] values)
        {
            var table = new DataTable();

            foreach (var column in columns)
            {
                table.Columns.Add(column, typeof(string));
            }

            if (values.Length > 0)
            {
                table.Rows.Add(values);
            }

            return table;
        }

        private static string V13bBuildTable(string indexDefinition = V13bIndex)
        {
            return V13bBuildScript(V13bScope, "Tables", V13bTable,
                   V13bRows(new[] { "Sql", "oid" }, V13bDefinition, "12345"),
                   V13bRows(new[] { "conname", "info" }, "MixedCaseTarget_pkey", V13bConstraint),
                   V13bRows(new[] { "TableOwner" }, "Role A"),
                   V13bRows(new[] { "Grant_Info" }, V13bGrant),
                   V13bRows(new[] { "IndexName", "IndexDefinition" }, "Index A", indexDefinition),
                   V13bRows(new[] { "obj_description" }, "O'\\Brien"),
                   V13bRows(new[] { "Column_Name", "Description" }, "a\"b", "Column comment"),
                   V13bRows(new[] { "Trigger_Name", "Action_Timing", "Event_Manipulation", "Action_Orientation", "Action_Statement" }, "Trigger A", "BEFORE", "INSERT", "ROW", V13bTriggerAction));
        }

        private static string V13bBuildScript(string schema, string schemaType, string name, params DataTable[] results)
        {
            var type = ProductionType("JasonQuery.Core.Database.CreateScript.PostgreSql.PostgreSqlCreateScriptDispatcher");
            var method = type.GetMethod("Build", BindingFlags.Public | BindingFlags.Static);
            var index = 0;

            Assert.IsNotNull(method);

            Func<string, DataTable> execute = sql =>
            {
                Assert.IsFalse(string.IsNullOrWhiteSpace(sql));
                Assert.IsTrue(index < results.Length, "Unexpected metadata request: " + sql);

                return results[index++];
            };

            var script = (string)method.Invoke(null, new object[] { schema, schemaType, name, "Db", ">=11", execute });

            Assert.AreEqual(results.Length, index, "Expected metadata requests were not consumed.");

            return script;
        }

        private static DataTable GroupIdentityMetadata()
        {
            var table = new DataTable();

            table.Columns.Add("SchemaNode", typeof(string));
            table.Columns.Add("SchemaType", typeof(string));
            table.Columns.Add("SchemaName", typeof(string));

            return table;
        }

        private static SchemaExplorerSelectionInfo ResolveGroupIdentity(DataTable metadata, string schemaType, string schemaName, string parentScope)
        {
            //Exercise the actual identity resolution boundary observed in the GF3 debugger.
            var selection = new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.SchemaObject,
                SourceType = DataSourceType.PostgreSql,
                IsGroupRow = true,
                GroupLevel = 3,
                SchemaNode = string.Empty,
                SchemaType = schemaType,
                SchemaName = schemaName
            };

            var method = typeof(SchemaExplorerSelectionResolver).GetMethod
            (
                "FillDatabaseSpecificInfoForGroupRow",
                BindingFlags.Static | BindingFlags.NonPublic,
                null,
                new[] { typeof(SchemaExplorerSelectionInfo), typeof(DataTable), typeof(string), typeof(bool) },
                null
            );

            Assert.IsNotNull(method);
            method.Invoke(null, new object[] { selection, metadata, parentScope, true });

            return selection;
        }

        private static void AssertExactGroupIdentity(SchemaExplorerSelectionInfo selection, string expectedScope)
        {
            Assert.AreEqual(SchemaExplorerSelectionKind.SchemaObject, selection.Kind);
            Assert.AreEqual(expectedScope, selection.SchemaNode);
        }

        private static bool HasExactBrowserColumns(DataTable rawSchema, DataTable data)
        {
            var method = typeof(SchemaBrowserForm).GetMethod("HasExactPostgreSqlBrowserDataColumns", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.IsNotNull(method);

            return (bool)method.Invoke(null, new object[] { rawSchema, data });
        }

        private static string BuildColumnCommentsSql(params (string Schema, string Table)[] tables)
        {
            var type = ProductionType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table.PostgreSqlTableColumnCommentsSqlBuilder");
            var method = type.GetMethod("Build", BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method);

            return (string)method.Invoke(null, new object[] { tables });
        }

        private static ColumnInfoCollector CreatePostgreSqlCollector()
        {
            var type = ProductionType("JasonQuery.Core.Data.Schema.PostgreSqlSchemaColumnInfoBuilder");
            var method = type.GetMethod("Build", BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method);

            //No rows => no provider type resolution and no database fallback.
            return (ColumnInfoCollector)method.Invoke(null, new object[] { new DataTable() });
        }

        private static ColumnInfo Column(string name, string schema, string table, bool primaryKey)
        {
            return new ColumnInfo { ColumnName = name, BaseSchemaName = schema, BaseTableName = table, IsPrimaryKey = primaryKey };
        }

        private static Type ProductionType(string name)
        {
            return typeof(SchemaBrowserForm).Assembly.GetType(name, true);
        }

        private static string MetadataSql(string name, string schema, string table)
        {
            return InvokeSql(ProductionType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.Table.PostgreSqlTableColumnInfoSqlBuilder"), name, schema, table);
        }

        private static string InvokeSql(Type type, string name, string schema, string table)
        {
            var method = type.GetMethod(name, BindingFlags.Public | BindingFlags.Static);

            Assert.IsNotNull(method);

            return (string)method.Invoke(null, new object[] { schema, table });
        }

        private static void AssertCatalogLiterals(string sql, string name)
        {
            Assert.IsTrue(sql.Contains("'O''Brien'"), name);
            Assert.IsTrue(sql.Contains("'a''b'"), name);
            Assert.IsFalse(sql.Contains("'O'Brien'"), name);
            Assert.IsFalse(sql.Contains("'a'b'"), name);
        }

        private static void AssertQuotedColumnRoute(string source, string output)
        {
            var match = Regex.Match(source, @"\bvar\s+(\w+)\s*=\s*DmlPreviewSqlBuilder\s*\.\s*QuoteIdentifier\s*\(\s*DataSourceType\.PostgreSql\s*,\s*columnName\s*\)");

            Assert.IsTrue(match.Success, output);

            var quoted = match.Groups[1].Value;

            Assert.IsTrue(Regex.IsMatch(source, @"string\.IsNullOr(?:WhiteSpace|Empty)\s*\(\s*" + Regex.Escape(quoted) + @"\s*\)"), output);
            Assert.IsTrue(Regex.IsMatch(source, Regex.Escape(output) + @"\.Append(?:Line)?\s*\([^\r\n]*\{" + Regex.Escape(quoted) + @"\}"), output);
        }

        private static bool HasPgTableNameCall(string source, string schema, string table)
        {
            return Regex.IsMatch(source, @"\bDmlPreviewSqlBuilder\s*\.\s*BuildTableName\s*\(\s*DataSourceType\.PostgreSql\s*,\s*" + Regex.Escape(schema) + @"\s*,\s*" + Regex.Escape(table) + @"\s*\)");
        }

        private static bool HasCall(string source, string name)
        {
            return Regex.IsMatch(source, @"\b" + Regex.Escape(name) + @"\s*\(");
        }

        private static string Between(string source, string startAnchor, string endAnchor)
        {
            var start = source.IndexOf(startAnchor, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start anchor: " + startAnchor);

            var end = source.IndexOf(endAnchor, start + startAnchor.Length, StringComparison.Ordinal);

            Assert.IsTrue(end > start, "Missing end anchor: " + endAnchor);

            return source.Substring(start, end - start);
        }

        private static string FormSource(string filename)
        {
            return File.ReadAllText(Path.Combine(ProductionRoot(), "UI", "Forms", filename));
        }

        private static string ProductionSource(string filename)
        {
            var paths = Directory.GetFiles(ProductionRoot(), filename, SearchOption.AllDirectories);

            Assert.AreEqual(1, paths.Length, "Expected exactly one production source: " + filename);

            return File.ReadAllText(paths[0]);
        }

        private static string ProductionRoot()
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var root = Path.Combine(directory.FullName, "JasonQuery");

                    if (File.Exists(Path.Combine(root, "UI", "Forms", "SchemaBrowserForm.cs")))
                    {
                        return root;
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Production source root not found.");

            return string.Empty;
        }
    }
}
