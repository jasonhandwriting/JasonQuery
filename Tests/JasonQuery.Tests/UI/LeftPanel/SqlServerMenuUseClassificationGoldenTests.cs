using JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.Function;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.Index;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.Procedure;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.QueryEditor;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.Table;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.Trigger;
using JasonQuery.Core.Database.SqlBuilder.SqlServer.Metadata.View;
using JasonQuery.Database.Providers.Readers;
using JasonQuery.UI.Forms;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data.SqlClient;
using System.IO;
using System.Reflection;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //C1b: the SQL Server menu must send USE as the first SQL token.
    //The existing Reader then raises the database-switch completion signal.
    [TestClass]
    [TestCategory("F7L2B2C1C1B")]
    public sealed class SqlServerMenuUseClassificationGoldenTests
    {
        private static MethodInfo RequireBuilder()
        {
            var method = typeof(QueryForm).GetMethod
            (
                "BuildSqlServerMenuUseSql",
                BindingFlags.NonPublic | BindingFlags.Static
            );

            Assert.IsNotNull(method, "SQL Server menu USE builder is missing.");
            return method;
        }

        private static string Build(string database)
        {
            return (string)RequireBuilder().Invoke(null, new object[] { database });
        }

        [TestMethod]
        public void C1B01_SqlServerMenuCommandStartsWithUseNotComment()
        {
            Assert.AreEqual("USE [master]", Build("master"));
        }

        [TestMethod]
        public void C1B02_SqlServerMenuCommandPreservesSelectedDatabase()
        {
            Assert.AreEqual("USE [MyDB]", Build("MyDB"));
        }

        private static bool CallsMethod(MethodInfo caller, MethodInfo target)
        {
            var body = caller.GetMethodBody();

            Assert.IsNotNull(body);

            var il = body.GetILAsByteArray();

            Assert.IsNotNull(il);

            for (var i = 0; i + 4 < il.Length; i++)
            {
                if ((il[i] == 0x28 || il[i] == 0x6F) && BitConverter.ToInt32(il, i + 1) == target.MetadataToken)
                {
                    return true;
                }
            }

            return false;
        }

        [TestMethod]
        public void C1B03_QueryFormMenuDispatchUsesDedicatedCommandBuilder()
        {
            var flags = BindingFlags.NonPublic | BindingFlags.Instance;
            var timer = typeof(QueryForm).GetMethod("tmrMother2Child_Tick", flags);
            var dispatcher = typeof(QueryForm).GetMethod("DispatchSqlServerMenuUseOnce", flags);
            var builder = RequireBuilder();

            Assert.IsNotNull(timer, "SQL Server menu timer is missing.");
            Assert.IsNotNull(dispatcher, "SQL Server one-shot dispatcher is missing.");
            Assert.IsTrue(CallsMethod(timer, dispatcher), "Menu timer must call the one-shot dispatcher.");
            Assert.IsTrue(CallsMethod(dispatcher, builder), "One-shot dispatcher must call the SQL Server USE builder.");
        }

        [TestMethod]
        public void C1B04_ExistingReaderClassifiesUseAsDatabaseSwitch()
        {
            var reader = new SqlServerReader();
            var statementType = string.Empty;
            var result = reader.GetResultString("UNKNOWN", "USE", 0, out statementType, "USE master");

            Assert.AreEqual("Use script - Database changed!", result);
            Assert.AreEqual("Use", statementType);
        }

        [TestMethod]
        public void C1B05_ExistingReaderDoesNotClassifyCommentAsUse()
        {
            var reader = new SqlServerReader();
            var statementType = string.Empty;
            var result = reader.GetResultString("UNKNOWN", "--SWITCH", 0, out statementType);

            Assert.AreNotEqual("Use script - Database changed!", result);
            Assert.AreNotEqual("Use", statementType);
        }

        private const string RawDatabase = "QA.DB]'業務";
        private const string DatabaseIdentifier = "[QA.DB]]'業務]";
        private const string DatabaseLiteral = "N'QA.DB]''業務'";
        private const string RawSchema = "Sales]'Area";
        private const string RawObject = "Order]'Detail";
        private const string SchemaLiteral = "N'Sales]''Area'";
        private const string ObjectLiteral = "N'Order]''Detail'";

        private static string Source(params string[] parts)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, Path.Combine(parts));

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + Path.Combine(parts));
            return string.Empty;
        }

        private static string Section(string source, string startMarker, string endMarker)
        {
            var start = source.IndexOf(startMarker, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start marker: " + startMarker);

            var end = source.IndexOf(endMarker, start + startMarker.Length, StringComparison.Ordinal);

            Assert.IsTrue(end > start, "Missing end marker: " + endMarker);
            return source.Substring(start, end - start);
        }

        private static bool Has(string source, string value)
        {
            return source.IndexOf(value, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        private static void Require(string source, string value)
        {
            Assert.IsTrue(Has(source, value), "Missing SQL/source fragment: " + value + "\r\n" + source);
        }

        private static void RequireDatabaseCatalog(string sql, string catalog)
        {
            Require(sql, DatabaseIdentifier + "." + catalog);
        }

        private static void RequireTargetSchemaCatalog(string sql)
        {
            RequireDatabaseCatalog(sql, "sys.Schemas");

            Assert.IsFalse(Has(sql, "SCHEMA_NAME("), "Schema IDs must be resolved in the target database, not the current session database.\r\n" + sql);
        }

        [TestMethod]
        public void GF1_A01_MenuUsesRawIdentifiersAndRejectsMissingOrControlNames()
        {
            Assert.AreEqual("USE [JQ_V14ab.Source]]20261210]", Build("JQ_V14ab.Source]20261210"));
            Assert.AreEqual("USE " + DatabaseIdentifier, Build(RawDatabase));
            Assert.AreEqual("USE [Sales DB]", Build("Sales DB"));
            Assert.AreEqual("USE [[Orders]]]", Build("[Orders]"));
            Assert.AreEqual("USE [select]", Build("select"));
            Assert.AreEqual(string.Empty, Build(null));
            Assert.AreEqual(string.Empty, Build(string.Empty));
            Assert.AreEqual(string.Empty, Build("A\r\nB"));
        }

        [TestMethod]
        public void GF1_A02_SingleUseCompletionReadsConnectionIdentityNotSqlText()
        {
            var source = Source("JasonQuery", "Database", "Providers", "Readers", "SqlServerReader.cs");
            var section = Section(source, "if (executedResult == \"Use script - Database changed!\")", "if (!string.IsNullOrEmpty(transactionAction))");

            Assert.IsFalse(Has(section, "GetFirstWord("), "A completed USE must not recover a database name from SQL tokens.");
            Assert.IsTrue(Has(section, "_conn.Database") || Has(section, "_command.Connection.Database"), "Read the actual connection database after successful USE.");

            Require(section, "DatabaseSqlExecutor.DatabaseName");
        }

        [TestMethod]
        public void GF1_A03_ConnectionStringSwitchPreservesRawCatalogAndOtherOptions()
        {
            //The new narrow helper is intentionally absent in the pre-fix baseline.
            var builder = typeof(QueryForm).GetMethod("BuildSqlServerSwitchConnectionString", BindingFlags.NonPublic | BindingFlags.Static, null, new[] { typeof(string), typeof(string) }, null);

            Assert.IsNotNull(builder, "EXPECTED RED: missing connection-string switch helper.");

            var original = new SqlConnectionStringBuilder
            {
                DataSource = "localhost",
                InitialCatalog = "master",
                UserID = "jq_test",
                Password = "not-a-real-password;='test'",
                ApplicationName = "JasonQuery GF1 fixture",
                ConnectTimeout = 17
            };

            var database = "DB;O'Brien] space";
            var result = (string)builder.Invoke(null, new object[] { original.ConnectionString, database });
            var actual = new SqlConnectionStringBuilder(result);
            var expected = new SqlConnectionStringBuilder(original.ConnectionString) { InitialCatalog = database };

            Assert.AreEqual(database, actual.InitialCatalog);
            Assert.AreEqual(expected.ConnectionString, actual.ConnectionString);

            original.Remove("Initial Catalog");
            actual = new SqlConnectionStringBuilder((string)builder.Invoke(null, new object[] { original.ConnectionString, database }));

            Assert.AreEqual(database, actual.InitialCatalog);
            Assert.AreEqual(original.Password, actual.Password);

            var source = Source("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var section = Section(source, "if (IsSqlServer && MyGlobal.GlobalTemp2.StartsWith", "if (IsMySql && MyGlobal.GlobalTemp.StartsWith");

            Require(section, "BuildSqlServerSwitchConnectionString(");

            Assert.IsFalse(Has(section, "DbConnectionString.Replace("));
        }

        [TestMethod]
        public void GF1_A04_MenuRequestDoesNotPublishUnconfirmedDatabase()
        {
            var source = Source("JasonQuery", "UI", "Forms", "MainForm.cs");
            var section = Section(source, "private void SwitchDatabase_SqlServer(", "private void LoadMySqlDatabase(");

            Require(section, "BeginSharedSchemaDatabaseSwitch(DataSourceType.SqlServer)");

            Assert.IsFalse(Has(section, "DatabaseSqlExecutor.DatabaseName = tag"), "A request is not successful connection identity.");
            Assert.IsFalse(Has(section, "btnDatabase.Text = tag"), "Do not display an unconfirmed database as active.");
            Assert.IsFalse(Has(section, "LoadSqlServerDatabase();"), "Do not rebuild the menu as if USE already succeeded.");
        }

        [TestMethod]
        public void GF1_A05_ObjectCatalogsUseSeparateRawLiteralAndDatabaseIdentifier()
        {
            var sqls = new[]
            {
                new SqlServerTableMetadataSqlBuilder().Build(RawDatabase, ""),
                new SqlServerViewMetadataSqlBuilder().Build(RawDatabase, ""),
                new SqlServerFunctionMetadataSqlBuilder().Build(RawDatabase, ""),
                new SqlServerProcedureMetadataSqlBuilder().Build(RawDatabase, ""),
                new SqlServerTriggerMetadataSqlBuilder().Build(RawDatabase, "")
            };

            foreach (var sql in sqls)
            {
                Require(sql, DatabaseLiteral + " AS DbName");
                RequireDatabaseCatalog(sql, "sys.All_Objects");
                RequireTargetSchemaCatalog(sql);
            }
        }

        [TestMethod]
        public void GF1_A06_TableAndViewColumnCatalogsPreserveRawDatabaseScope()
        {
            var table = new SqlServerTableColumnMetadataSqlBuilder().Build(RawDatabase, "Ordinal_Position");

            Require(table, DatabaseLiteral + " AS DbName");
            RequireDatabaseCatalog(table, "Information_Schema.Columns");
            Require(table, "o.Table_Catalog = " + DatabaseLiteral);
            Require(table, "ORDER BY o.Table_Name, Ordinal_Position");

            var view = new SqlServerViewColumnMetadataSqlBuilder().Build(RawDatabase, "");

            Require(view, DatabaseLiteral + " AS DbName");
            RequireDatabaseCatalog(view, "sys.All_Objects");
            RequireDatabaseCatalog(view, "sys.All_Columns");
            RequireDatabaseCatalog(view, "sys.Types");
            RequireTargetSchemaCatalog(view);
        }

        [TestMethod]
        public void GF1_A07_RowCountAndIndexCatalogsResolveTargetSchema()
        {
            var rowCount = new SqlServerTableRowCountSqlBuilder().Build(RawDatabase);

            Require(rowCount, DatabaseLiteral + " AS DbName");
            RequireDatabaseCatalog(rowCount, "sys.Tables");
            RequireDatabaseCatalog(rowCount, "sys.Partitions");
            RequireTargetSchemaCatalog(rowCount);

            var index = new SqlServerIndexMetadataSqlBuilder().Build(RawDatabase, "");

            Require(index, DatabaseLiteral + " AS DbName");
            RequireDatabaseCatalog(index, "sys.Indexes");
            RequireDatabaseCatalog(index, "sys.Objects");
            RequireTargetSchemaCatalog(index);
        }

        [TestMethod]
        public void GF1_A08_SwitchAutocompleteCatalogsUseTargetDatabaseAndRawSchema()
        {
            var table = SqlServerQueryEditorSqlBuilder.BuildTableInfo(RawDatabase, RawSchema);
            var view = SqlServerQueryEditorSqlBuilder.BuildViewInfo(RawDatabase, RawSchema);

            RequireDatabaseCatalog(table, "sys.Objects");
            RequireDatabaseCatalog(view, "sys.All_Objects");
            Require(table, "s.Name = " + SchemaLiteral);
            Require(view, "s.Name = " + SchemaLiteral);

            var combined = SqlServerQueryEditorSqlBuilder.BuildTableAndViewInfoForAutoComplete(RawDatabase, true);

            Require(combined, DatabaseLiteral + " AS DB");
            RequireDatabaseCatalog(combined, "sys.Objects");
            RequireDatabaseCatalog(combined, "sys.All_Objects");
            RequireTargetSchemaCatalog(combined);
        }

        [TestMethod]
        public void GF1_A09_DetailCatalogsKeepRawSchemaAndObjectLiterals()
        {
            var tableSqls = new[]
            {
                SqlServerTableColumnInfoSqlBuilder.BuildPrimaryKeyInfo(RawDatabase, RawSchema, RawObject),
                SqlServerTableColumnInfoSqlBuilder.BuildTableColumnInfo(RawDatabase, RawSchema, RawObject),
                SqlServerTableColumnInfoSqlBuilder.BuildColumnInfo(RawDatabase, RawSchema, RawObject),
                SqlServerTableSqlBuilder.BuildGetTableConstraintsSql(RawDatabase, RawObject, RawSchema)
            };

            foreach (var sql in tableSqls)
            {
                RequireDatabaseCatalog(sql, "Information_Schema.");
                Require(sql, SchemaLiteral);
                Require(sql, ObjectLiteral);
            }

            var viewId = SqlServerViewMetadataSqlBuilder.BuildViewObjectId(RawDatabase, RawSchema, RawObject);

            RequireDatabaseCatalog(viewId, "sys.All_Objects");
            Require(viewId, SchemaLiteral);
            Require(viewId, ObjectLiteral);

            var viewColumns = SqlServerViewMetadataSqlBuilder.BuildViewColumnInfo(RawDatabase, RawSchema, "100");

            RequireDatabaseCatalog(viewColumns, "sys.Columns");
            RequireDatabaseCatalog(viewColumns, "sys.Types");
            Require(viewColumns, SchemaLiteral);

            Assert.IsFalse(Has(viewColumns, "TYPE_NAME("), "Type IDs must be resolved in the target database.");

            var comments = SqlServerTableColumnCommentsSqlBuilder.Build(new[] { (Schema: RawSchema, Table: RawObject) }, RawDatabase);

            RequireDatabaseCatalog(comments, "sys.Extended_Properties");
            Require(comments, SchemaLiteral);
            Require(comments, ObjectLiteral);
        }

        [TestMethod]
        [TestCategory("GF2B")]
        public void GF2B_AffectedMessagePreservesRawDatabaseAndTransactionReceipt()
        {
            var method = typeof(QueryForm).GetMethod("ReadSqlServerAffectedParts", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.IsNotNull(method);

            const string message = "Database (JQ_GF1.Write];20261210) changed!";

            foreach (var token in new[] { "TX_UNCHANGED", "TX_PENDING", "TX_CLOSED" })
            {
                var parts = (string[])method.Invoke(null, new object[] { "tab;" + message + ";" + token });

                CollectionAssert.AreEqual(new[] { "tab", message, token }, parts);
            }

            var ordinary = (string[])method.Invoke(null, new object[] { "tab;1 row updated.;TX_PENDING" });

            CollectionAssert.AreEqual(new[] { "tab", "1 row updated.", "TX_PENDING" }, ordinary);

            foreach (var invalid in new[] { null, "", "tab", ";message;TX_PENDING", "tab;message", "tab;message;" })
            {
                Assert.AreEqual(0, ((string[])method.Invoke(null, new object[] { invalid })).Length);
            }
        }

        [TestMethod]
        [TestCategory("GF2B")]
        public void GF2B_AffectedHandlerUsesSqlServerEnvelopeAndPreservesTransactionHandling()
        {
            var query = Source("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var body = Section(query, "else if (MyGlobal.GlobalTemp.StartsWith($\"SQLExecuteAffected", "else if (MyGlobal.GlobalTemp.StartsWith(\"HideAutoCompleteList");

            Require(body, "IsSqlServer ? ReadSqlServerAffectedParts(temp) : temp.Split(';')");
            Require(body, "UpdateMessage(temp3)");
            Require(body, "parts[2]");
            Require(body, "EditorStatementCompletionPolicy.Evaluate");
            Require(body, "completion.CanNotifyTransactionClosed");
        }

        [TestMethod]
        [TestCategory("GF2B")]
        public void GF2B_SharedRenameAndMenuUseRawInputAndDisplayOnlyEscape()
        {
            var table = Source("JasonQuery", "UI", "Forms", "EditTableForm.cs");
            var column = Source("JasonQuery", "UI", "Forms", "EditColumnForm.cs");
            var menu = Source("JasonQuery", "UI", "Forms", "MainForm.SharedSchemaExplorerEvents.cs");

            Require(table, "IsSqlServer && RequireNonOracleF7TableDdlGate && operation == TableDdlOperation.Rename");
            Require(table, "EncodeSqlServerRawRenameName(txtNewTableName.Text)");
            Require(column, "IsSqlServer && RequireNonOracleF7ExistingColumnGate && operation == ColumnDdlOperation.Rename");
            Require(column, "EncodeSqlServerRawRenameName(txtNewColumnName.Text)");

            var rename = Section(column, "private void txtNewColumnName_TextChanged", "private string BuildColumnDdlSql");

            Require(rename, "!string.IsNullOrWhiteSpace(sql)");
            Require(rename, "UpdateSqlPreviewText(sql)");
            Require(menu, "menu.Items.Add(headingText.Replace(\"&\", \"&&\"))");
        }

        [TestMethod]
        public void GF1_A10_SwitchEventPreservesRawDatabaseIncludingSeparators()
        {
            var method = typeof(QueryForm).GetMethod("TryReadSqlServerSwitchEvent", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.IsNotNull(method);

            const string database = "DB;O'Brien] space`SQLServerSwitchDatabaseByUsing`";

            var arguments = new object[] { "tab;" + database, null, null };

            Assert.AreEqual(true, method.Invoke(null, arguments));
            Assert.AreEqual("tab", arguments[1]);
            Assert.AreEqual(database, arguments[2]);

            foreach (var invalid in new[] { null, "", "tab", ";DB", "tab;" })
            {
                Assert.AreEqual(false, method.Invoke(null, new object[] { invalid, null, null }));
            }

            var query = Source("JasonQuery", "UI", "Forms", "QueryForm.cs");
            var request = Section(query, "if (IsSqlServer && MyGlobal.GlobalTemp.StartsWith($\"SQLServerSwitchDatabaseFromMainForm", "if (IsSqlServer && MyGlobal.GlobalTemp4.StartsWith");
            var completion = Section(query, "if (IsSqlServer && MyGlobal.GlobalTemp2.StartsWith", "if (IsMySql && MyGlobal.GlobalTemp.StartsWith");

            Require(request, "TryReadSqlServerSwitchEvent(");
            Require(completion, "TryReadSqlServerSwitchEvent(");
        }
    }
}
