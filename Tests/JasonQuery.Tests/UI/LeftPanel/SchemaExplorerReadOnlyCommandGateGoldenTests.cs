using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    //F7-U4B-C1: Golden-first contract for non-mutating F7 object entry points.
    //B02-B08 preserve the existing read-only gates; B01/B09/B10 cover Browser ShowDdl.
    //No WinForms instantiation, database access, connection, DDL or Git mutations.
    [TestClass]
    [TestCategory("F7U4BC1")]
    public sealed class SchemaExplorerReadOnlyCommandGateGoldenTests
    {
        private static SchemaExplorerSelectionInfo Object(DataSourceType source, string kind = "Tables")
        {
            return new SchemaExplorerSelectionInfo
            {
                Kind = SchemaExplorerSelectionKind.SchemaObject,
                SourceType = source,
                DisplayRowIndex = 3,
                SchemaType = kind,
                SchemaName = "JQ_TEST",
                SchemaNode = source == DataSourceType.Oracle ? "JQ_OWNER" : "sampledb",
                SchemaDbo = "dbo",
                ObjectId = "123",
                OracleSelectedOwner = source == DataSourceType.Oracle ? "JQ_OWNER" : string.Empty,
                HasQualifiedOracleSelectedOwner = source == DataSourceType.Oracle
            };
        }

        private static bool Offer(LeftPanelTargetKind target, SchemaExplorerSelectionInfo selection, SharedSchemaExplorerMenuCommand command, bool cachedSnapshotReadable)
        {
            var method = typeof(SharedSchemaExplorerObjectCommandPolicy).GetMethod
            (
                "CanOfferReadOnlyAction",
                BindingFlags.Public | BindingFlags.Static,
                null,
                new[] { typeof(LeftPanelTargetKind), typeof(SchemaExplorerSelectionInfo), typeof(SharedSchemaExplorerMenuCommand), typeof(bool) },
                null
            );

            Assert.IsNotNull(method, "EXPECTED RED: add a pure read-only action candidate gate; do not widen DDL CanOpenGenerator.");
            return (bool)method.Invoke(null, new object[] { target, selection, command, cachedSnapshotReadable });
        }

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

        private static string MethodBody(string source, string signature)
        {
            var start = source.IndexOf(signature, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing method: " + signature);

            var open = source.IndexOf('{', start + signature.Length);

            Assert.IsTrue(open >= 0, "Missing method opening brace: " + signature);

            var depth = 0;

            for (var i = open; i < source.Length; i++)
            {
                if (source[i] == '{')
                {
                    depth++;
                }
                else if (source[i] == '}')
                {
                    depth--;

                    if (depth == 0)
                    {
                        return source.Substring(open, i - open + 1);
                    }
                }
            }

            Assert.Fail("Missing method closing brace: " + signature);
            return string.Empty;
        }

        [TestMethod]
        public void B01_MenuTargetContractsIncludeBrowserShowDdl()
        {
            var row = Object(DataSourceType.Oracle);
            var query = SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.QueryForm, row).ToArray();
            var browser = SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.SchemaBrowserForm, row).ToArray();
            var other = SharedSchemaExplorerContextMenuPolicy.Plan(LeftPanelTargetKind.OtherForm, row).ToArray();

            CollectionAssert.Contains(query, SharedSchemaExplorerMenuCommand.ShowDdl);
            CollectionAssert.Contains(query, SharedSchemaExplorerMenuCommand.OpenSchemaBrowser);
            CollectionAssert.Contains(query, SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
            CollectionAssert.Contains(browser, SharedSchemaExplorerMenuCommand.ShowDdl);
            CollectionAssert.Contains(browser, SharedSchemaExplorerMenuCommand.OpenSchemaBrowser);
            CollectionAssert.Contains(browser, SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
            CollectionAssert.Contains(other, SharedSchemaExplorerMenuCommand.ShowDdl);
            CollectionAssert.Contains(other, SharedSchemaExplorerMenuCommand.GenerateSqlStatement);
        }

        [TestMethod]
        public void B02_CachedQualifiedReadOnlyObjectsAreCandidates_RED()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                var row = Object(provider);

                Assert.IsTrue(Offer(LeftPanelTargetKind.QueryForm, row, SharedSchemaExplorerMenuCommand.ShowDdl, true), provider.ToString());
                Assert.IsTrue(Offer(LeftPanelTargetKind.QueryForm, row, SharedSchemaExplorerMenuCommand.OpenSchemaBrowser, true), provider.ToString());
                Assert.IsTrue(Offer(LeftPanelTargetKind.QueryForm, row, SharedSchemaExplorerMenuCommand.GenerateSqlStatement, true), provider.ToString());
                Assert.IsTrue(Offer(LeftPanelTargetKind.OtherForm, row, SharedSchemaExplorerMenuCommand.GenerateSqlStatement, true), provider.ToString());
            }
        }

        [TestMethod]
        public void B03_CachedReadOnlyGateRejectsStaleInvalidAndStructuralCommands_RED()
        {
            var table = Object(DataSourceType.PostgreSql);

            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.ShowDdl, false));
            Assert.IsFalse(Offer(LeftPanelTargetKind.OtherForm, table, SharedSchemaExplorerMenuCommand.GenerateSqlStatement, false));
            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.DropTable, true));

            table.Kind = SchemaExplorerSelectionKind.Invalid;

            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, table, SharedSchemaExplorerMenuCommand.ShowDdl, true));
        }

        [TestMethod]
        public void B04_MenuAvailabilityUsesSeparateReadOnlyGate_RED()
        {
            var source = Source("JasonQuery", "UI", "Forms", "MainForm.SharedSchemaExplorerEvents.cs");
            var method = MethodBody(source, "private void SharedSchemaExplorerGridMouseUp(object sender, MouseEventArgs e)");

            Assert.Contains("CanOfferReadOnlyAction", method, "EXPECTED RED: distinguish read-only object entries from structural DDL form gates.");
            Assert.Contains("SharedSchemaDdlInteractionPolicy.CanOpenGenerator", method);
            Assert.Contains("SharedSchemaExplorerObjectCommandPolicy.CanExecute", method);
        }

        [TestMethod]
        public void B05_ReadOnlyClicksMustReresolveTheCurrentGridRow_RED()
        {
            var source = Source("JasonQuery", "UI", "Forms", "MainForm.SharedSchemaExplorerObjectCommands.cs");
            var method = MethodBody(source, "private void SharedSchemaObjectMenuClick(object sender, EventArgs e)");

            Assert.Contains("ResolveSharedSchemaExplorerInput", method, "EXPECTED RED: do not dispatch Show DDL / Browser / Generate SQL from a stale captured row.");
            Assert.Contains("CanOfferReadOnlyAction", method, "EXPECTED RED: click-time read-only gate must be checked independently.");
            Assert.Contains("SharedSchemaExplorerObjectCommandPolicy.CanExecute", method);
        }

        [TestMethod]
        public void B06_ExistingDdlAndProviderDispatchRemainIntact_GREEN()
        {
            var source = Source("JasonQuery", "UI", "Forms", "MainForm.SharedSchemaExplorerObjectCommands.cs");
            var method = MethodBody(source, "private void SharedSchemaObjectMenuClick(object sender, EventArgs e)");

            Assert.Contains("SharedSchemaDdlInteractionPolicy.CanOpenGenerator", method);
            Assert.Contains("CanHandleSharedSchemaExplorerSessionAction()", method);
            Assert.Contains("TryOpenSharedOracleTableDdl", method);
            Assert.Contains("TryOpenSharedNonOracleTableDdl", method);
            Assert.Contains("TryOpenSharedOracleColumnDdl", method);
            Assert.Contains("TryOpenSharedNonOracleColumnDdl", method);
            Assert.Contains("ShowSharedSchemaDdl(selection)", method);
            Assert.Contains("TryOpenSchemaBrowserTab(selection)", method);
            Assert.Contains("OpenSharedGenerateSql(selection, activeTab.AccessibleDescription)", method);
        }

        //GUI regression: C1 Table/View object headers are real group rows, not the non-group SchemaObject rows covered by B02.
        [TestMethod]
        public void B07_QualifiedC1ObjectGroupsOfferReadOnlyCommands_GREEN()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                foreach (var objectType in new[] { "Tables", "Views" })
                {
                    var row = Object(provider, objectType);

                    row.IsGroupRow = true;
                    row.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(provider);

                    Assert.IsTrue(Offer(LeftPanelTargetKind.QueryForm, row, SharedSchemaExplorerMenuCommand.ShowDdl, true), provider + "/" + objectType + "/ShowDdl");
                    Assert.IsTrue(Offer(LeftPanelTargetKind.QueryForm, row, SharedSchemaExplorerMenuCommand.OpenSchemaBrowser, true), provider + "/" + objectType + "/OpenSchemaBrowser");
                    Assert.IsTrue(Offer(LeftPanelTargetKind.QueryForm, row, SharedSchemaExplorerMenuCommand.GenerateSqlStatement, true), provider + "/" + objectType + "/GenerateSqlStatement");
                }
            }
        }

        [TestMethod]
        public void B08_CategoryGroupsAndUnverifiedOracleOwnersRemainDenied_GREEN()
        {
            var oracle = Object(DataSourceType.Oracle);

            oracle.IsGroupRow = true;
            oracle.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(DataSourceType.Oracle);
            oracle.HasQualifiedOracleSelectedOwner = false;

            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, oracle, SharedSchemaExplorerMenuCommand.ShowDdl, true));

            oracle.HasQualifiedOracleSelectedOwner = true;
            oracle.OracleSelectedOwner = string.Empty;

            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, oracle, SharedSchemaExplorerMenuCommand.ShowDdl, true));

            var group = Object(DataSourceType.PostgreSql);

            group.IsGroupRow = true;
            group.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(DataSourceType.PostgreSql) - 1;

            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, group, SharedSchemaExplorerMenuCommand.ShowDdl, true));

            group.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(DataSourceType.PostgreSql);
            group.Kind = SchemaExplorerSelectionKind.GroupNode;

            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, group, SharedSchemaExplorerMenuCommand.ShowDdl, true));

            group.Kind = SchemaExplorerSelectionKind.SchemaObject;

            Assert.IsFalse(Offer(LeftPanelTargetKind.QueryForm, group, SharedSchemaExplorerMenuCommand.DropTable, true));
        }

        //LR-S-V12: the real C1 object headers must offer ShowDdl in a Browser host too.
        [TestMethod]
        public void B09_BrowserQualifiedC1ObjectGroupsOfferShowDdl()
        {
            foreach (var provider in new[] { DataSourceType.Oracle, DataSourceType.PostgreSql, DataSourceType.SqlServer, DataSourceType.MySql })
            {
                foreach (var objectType in new[] { "Tables", "Views" })
                {
                    var row = Object(provider, objectType);

                    row.IsGroupRow = true;
                    row.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(provider);

                    Assert.IsTrue(Offer(LeftPanelTargetKind.SchemaBrowserForm, row, SharedSchemaExplorerMenuCommand.ShowDdl, true), provider + "/" + objectType);
                }
            }
        }

        [TestMethod]
        public void B10_BrowserShowDdlRetainsReadOnlySafetyBoundaries()
        {
            const LeftPanelTargetKind target = LeftPanelTargetKind.SchemaBrowserForm;
            const SharedSchemaExplorerMenuCommand command = SharedSchemaExplorerMenuCommand.ShowDdl;

            var row = Object(DataSourceType.SqlServer);

            Assert.IsFalse(Offer(target, row, command, false));
            Assert.IsFalse(Offer(LeftPanelTargetKind.None, row, command, true));
            Assert.IsFalse(Offer(target, null, command, true));

            foreach (var structuralCommand in new[] { SharedSchemaExplorerMenuCommand.CommentTable, SharedSchemaExplorerMenuCommand.DropTable, SharedSchemaExplorerMenuCommand.RenameTable, SharedSchemaExplorerMenuCommand.TruncateTable, SharedSchemaExplorerMenuCommand.AddColumn, SharedSchemaExplorerMenuCommand.CommentColumn, SharedSchemaExplorerMenuCommand.DropColumn, SharedSchemaExplorerMenuCommand.RenameColumn })
            {
                Assert.IsFalse(Offer(target, row, structuralCommand, true), structuralCommand.ToString());
            }

            row.SchemaDbo = string.Empty;

            Assert.IsFalse(Offer(target, row, command, true));

            row = Object(DataSourceType.SqlServer);
            row.SchemaNode = string.Empty;

            Assert.IsFalse(Offer(target, row, command, true));

            foreach (var provider in new[] { DataSourceType.PostgreSql, DataSourceType.MySql })
            {
                row = Object(provider);
                row.SchemaNode = string.Empty;
                Assert.IsFalse(Offer(target, row, command, true), provider.ToString());
            }

            row = Object(DataSourceType.None);

            Assert.IsFalse(Offer(target, row, command, true));

            row = Object(DataSourceType.PostgreSql);
            row.Kind = SchemaExplorerSelectionKind.Invalid;

            Assert.IsFalse(Offer(target, row, command, true));

            row = Object(DataSourceType.PostgreSql);
            row.Kind = SchemaExplorerSelectionKind.ColumnInfo;

            Assert.IsFalse(Offer(target, row, command, true));

            row = Object(DataSourceType.PostgreSql);
            row.IsColumnInfoRow = true;

            Assert.IsFalse(Offer(target, row, command, true));

            row = Object(DataSourceType.PostgreSql);
            row.SchemaName = " ";

            Assert.IsFalse(Offer(target, row, command, true));

            row = Object(DataSourceType.PostgreSql);
            row.IsGroupRow = true;
            row.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(DataSourceType.PostgreSql) - 1;

            Assert.IsFalse(Offer(target, row, command, true));

            row.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(DataSourceType.PostgreSql);
            row.Kind = SchemaExplorerSelectionKind.GroupNode;

            Assert.IsFalse(Offer(target, row, command, true));

            row = Object(DataSourceType.Oracle);
            row.IsGroupRow = true;
            row.GroupLevel = SchemaExplorerGroupLevelPolicy.GetMinimumObjectGroupLevel(DataSourceType.Oracle);
            row.HasQualifiedOracleSelectedOwner = false;

            Assert.IsFalse(Offer(target, row, command, true));

            row.HasQualifiedOracleSelectedOwner = true;
            row.OracleSelectedOwner = string.Empty;

            Assert.IsFalse(Offer(target, row, command, true));
        }

        [TestMethod]
        public void V17B101_ExplicitOtherFormPasteUsesExistingCrossFormReceiver()
        {
            var source = Source("JasonQuery", "UI", "Forms", "MainForm.SharedSchemaExplorerEvents.cs");
            var menu = MethodBody(source, "private void SharedSchemaExplorerGridMouseUp(object sender, MouseEventArgs e)");
            var click = MethodBody(source, "private void SharedSchemaPasteClick(object sender, EventArgs e)");
            var readiness = menu.Split('\n').FirstOrDefault(line => line.Contains("var pasteReceiverReady ="));

            Assert.IsNotNull(readiness);
            Assert.IsTrue(readiness.Contains("LeftPanelTargetKind.OtherForm"), "V17: enable qualified explicit OtherForm paste.");
            Assert.IsTrue(click.Contains("LeftPanelTargetKind.OtherForm") && click.Contains("PasteFromSchemaBrowser(pasteText);"), "V17: route OtherForm paste to the dedicated cross-form receiver.");
            Assert.IsTrue(click.Contains("query.TryPasteSharedSchemaExplorerText(pasteText);") && click.Contains("state.ConnectionRevision != _sharedSchemaMenuConnectionRevision"));
            Assert.IsTrue(click.Contains("!ReferenceEquals(activeForm, _sharedSchemaMenuActiveForm)") && click.Contains("!CanHandleSharedSchemaExplorerInput(_sharedSchemaExplorerGrid)"));
        }

        [TestMethod]
        public void V17B102_GeneratorAndHistoryAlreadyUseDedicatedTransfer_GREEN()
        {
            var generator = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var paste = MethodBody(generator, "private void btnPasteToQueryEditor_Click(object sender, EventArgs e)");
            var history = Source("JasonQuery", "UI", "Forms", "SqlHistoryForm.cs");
            var main = Source("JasonQuery", "UI", "Forms", "MainForm.cs");
            var transfer = MethodBody(main, "private void PasteFromSchemaBrowser(string sql)");

            Assert.IsTrue(paste.Contains("CanPreviewCurrentSqlServerObject()") && paste.Contains("PasteFromSchemaBrowser`"));
            Assert.IsTrue(history.Contains("PasteFromSchemaBrowser`"));
            Assert.IsTrue(transfer.Contains("FindSchemaBrowserSqlEditorTab()") && transfer.Contains("TransferSelectSQL`"));
            Assert.IsTrue(transfer.Contains("CreateNewTab(\"SQLEditor\", \"*SQL Editor\", sql);") );
        }


        //V17-F1-B1b: the shared F7 handoff transfers raw identity, not SQL-ready text.
        private static bool TryGetGeneratorIdentity(SchemaExplorerSelectionInfo selection, out string scope, out string schema, out string rawName)
        {
            var textType = typeof(string).MakeByRefType();

            var method = typeof(SharedSchemaExplorerObjectCommandPolicy).GetMethod
            (
                "TryGetGenerateSqlIdentity",
                BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic,
                null,
                new[] { typeof(SchemaExplorerSelectionInfo), textType, textType, textType },
                null
            );

            Assert.IsNotNull(method, "V17-F1-B1b: provide a raw, provider-aware Generator identity resolver.");

            var args = new object[] { selection, null, null, null };
            var result = (bool)method.Invoke(null, args);

            scope = (string)args[1];
            schema = (string)args[2];
            rawName = (string)args[3];

            return result;
        }

        private static SchemaExplorerSelectionInfo GeneratorObject(DataSourceType provider, string scope, string schema, string rawName, string displayName)
        {
            var row = Object(provider, "Views");

            row.SchemaNode = provider == DataSourceType.Oracle ? string.Empty : scope;
            row.SchemaDbo = schema;
            row.SchemaName = displayName;
            row.OracleSelectedOwner = provider == DataSourceType.Oracle ? scope : string.Empty;
            row.HasQualifiedOracleSelectedOwner = provider == DataSourceType.Oracle;
            row.CopyPasteScope = provider == DataSourceType.Oracle || provider == DataSourceType.MySql ? scope : string.Empty;
            row.CopyPasteRawName = provider == DataSourceType.Oracle || provider == DataSourceType.MySql ? rawName : string.Empty;
            row.SqlServerRawObjectName = provider == DataSourceType.SqlServer ? rawName : string.Empty;
            row.HasQualifiedSqlServerObjectIdentity = provider == DataSourceType.SqlServer;

            return row;
        }

        [TestMethod]
        [DataRow(DataSourceType.Oracle, "SYS", "", "_AABBCC_VIEW", "_AABBCC_VIEW", "\"SYS\".\"_AABBCC_VIEW\"")]
        [DataRow(DataSourceType.PostgreSql, "Sales.Region", "", "MiXeD.Table", "MiXeD.Table", "\"Sales.Region\".\"MiXeD.Table\"")]
        [DataRow(DataSourceType.SqlServer, "MyDB", "dbo", "dbo.A]B", "dbo.dbo.A]B", "[MyDB].[dbo].[dbo.A]]B]")]
        [DataRow(DataSourceType.MySql, "Db.Scope", "", "Order`Details", "Order`Details", "`Db.Scope`.`Order``Details`")]
        public void V17F1B1b01_GeneratorRawIdentityMatchesF7(DataSourceType provider, string scope, string schema, string rawName, string displayName, string expected)
        {
            var row = GeneratorObject(provider, scope, schema, rawName, displayName);
            var originalScope = row.SchemaNode;
            var originalId = row.ObjectId;
            var keyword = provider == DataSourceType.Oracle ? "SELECT * FROM " : "select * from ";

            //A failure here is not the expected RED: the existing F7 payload must still work.
            Assert.IsTrue(SharedSchemaExplorerPastePolicy.TryBuildText(LeftPanelTargetKind.OtherForm, row, SharedSchemaExplorerMenuCommand.PasteSelectAll, out var paste));
            Assert.AreEqual(keyword + expected + ";", paste);

            Assert.IsTrue(TryGetGeneratorIdentity(row, out var actualScope, out var actualSchema, out var actualName));
            Assert.AreEqual(scope, actualScope);
            Assert.AreEqual(schema, actualSchema);
            Assert.AreEqual(rawName, actualName);
            Assert.AreEqual(expected, DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(provider, actualScope, actualSchema, actualName));
            Assert.AreEqual(displayName, row.SchemaName, "Do not mutate raw/display metadata at the handoff.");
            Assert.AreEqual(originalScope, row.SchemaNode);
            Assert.AreEqual(originalId, row.ObjectId);
        }

        [TestMethod]
        public void V17F1B1b02_GeneratorRejectsUnverifiedIdentity()
        {
            void Reject(SchemaExplorerSelectionInfo row)
            {
                Assert.IsFalse(TryGetGeneratorIdentity(row, out _, out _, out _));
            }

            Reject(null);

            var oracle = GeneratorObject(DataSourceType.Oracle, "SYS", "", "_AABBCC_VIEW", "_AABBCC_VIEW");

            oracle.HasQualifiedOracleSelectedOwner = false;

            Reject(oracle);

            oracle.HasQualifiedOracleSelectedOwner = true;
            oracle.CopyPasteScope = "HR";

            Reject(oracle);

            oracle.CopyPasteScope = "SYS";
            oracle.CopyPasteRawName = string.Empty;

            Reject(oracle);

            var pg = GeneratorObject(DataSourceType.PostgreSql, "public", "", "Orders", "Orders");

            pg.SchemaNode = string.Empty;

            Reject(pg);

            pg.SchemaNode = "public";
            pg.SchemaName = "Orders\n";

            Reject(pg);

            pg.SchemaName = "Orders";
            pg.IsColumnInfoRow = true;
            pg.Kind = SchemaExplorerSelectionKind.ColumnInfo;

            Reject(pg);

            var sqlServer = GeneratorObject(DataSourceType.SqlServer, "MyDB", "dbo", "Orders", "dbo.Orders");

            sqlServer.HasQualifiedSqlServerObjectIdentity = false;

            Reject(sqlServer);

            sqlServer.HasQualifiedSqlServerObjectIdentity = true;
            sqlServer.ObjectId = "0";

            Reject(sqlServer);

            sqlServer.ObjectId = "123";
            sqlServer.SchemaDbo = string.Empty;

            Reject(sqlServer);

            var mySql = GeneratorObject(DataSourceType.MySql, "testdb", "", "Orders", "Orders");

            mySql.CopyPasteScope = "otherdb";

            Reject(mySql);

            mySql.CopyPasteScope = "testdb";
            mySql.CopyPasteRawName = string.Empty;

            Reject(mySql);
        }

        [TestMethod]
        public void V17F1B1b03_F7GeneratorHandoffUsesVerifiedRawParts()
        {
            var source = Source("JasonQuery", "UI", "Forms", "MainForm.SharedSchemaExplorerObjectCommands.cs");
            var body = MethodBody(source, "private static void OpenSharedGenerateSql(SchemaExplorerSelectionInfo selection, string activeTabIdentity)");
            var resolve = body.IndexOf("TryGetGenerateSqlIdentity(selection, out var scope, out var schema, out var rawName)", StringComparison.Ordinal);
            var create = body.IndexOf("new GenerateSqlForm()", StringComparison.Ordinal);

            Assert.IsTrue(resolve >= 0 && create > resolve, "V17-F1-B1b: resolve verified identity before constructing Generator.");
            Assert.IsTrue(Regex.IsMatch(body.Substring(0, create), @"if\s*\(\s*!SharedSchemaExplorerObjectCommandPolicy\.TryGetGenerateSqlIdentity\([^;]+?\)\s*\)\s*\{[^{}]*\breturn\s*;"), "Reject unresolved identity before opening the form.");
            Assert.IsTrue(body.Contains("form.SchemaNode = scope;") && body.Contains("form.SchemaDbo = schema;") && body.Contains("form.SchemaName = rawName;"));
            Assert.IsFalse(body.Contains("GetGenerateSqlObjectName(selection)"), "The new F7 handoff must not strip a display prefix.");
            Assert.IsTrue(body.Contains("form.SchemaType = selection.SchemaType;") && body.Contains("form.ObjectId = selection.ObjectId;") && body.Contains("form.AccessibleDescriptionString = activeTabIdentity ?? string.Empty;"));
        }

        [TestMethod]
        public void V17F1B1b04_F7ObjectPayloadUsesSharedRawQualifiedBuilder()
        {
            var source = Source("JasonQuery", "UI", "LeftPanel", "SharedSchemaExplorerContextMenuPolicy.cs");
            var pg = MethodBody(source, "public static bool TryGetCopyText(SchemaExplorerSelectionInfo selection, out string text)");
            var oracleMySql = MethodBody(source, "private static bool TryGetQualifiedCopyPasteText(SchemaExplorerSelectionInfo selection, bool isColumn, bool isTableOrView, out string text)");
            var sqlServer = MethodBody(source, "private static bool TryGetSqlServerCopyText(SchemaExplorerSelectionInfo selection, bool isColumn, bool isTableOrView, out string text)");

            Assert.IsTrue(pg.Contains("DdlIdentifierQuotingPolicy.BuildQualifiedObjectName("), "V17-F1-B1b: PostgreSQL object text must use the common raw qualified builder.");
            Assert.IsTrue(oracleMySql.Contains("DdlIdentifierQuotingPolicy.BuildQualifiedObjectName("), "Oracle/MySQL object text must use the same builder.");
            Assert.IsTrue(sqlServer.Contains("DdlIdentifierQuotingPolicy.BuildQualifiedObjectName("), "SQL Server object text must use the same builder.");
            Assert.IsFalse(pg.Contains("DmlPreviewSqlBuilder.BuildTableName("));
            Assert.IsTrue(pg.Contains("QuoteRawIdentifier(") && oracleMySql.Contains("QuoteRawIdentifier(") && sqlServer.Contains("QuoteRawIdentifier("), "Preserve separate column-name handling.");
        }

        [TestMethod]
        public void V17F1B1b05_FourProviderProbesUseCurrentRawObjectIdentity()
        {
            var source = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var refresh = MethodBody(source, "private void RefreshSchemaInfo()");
            var helper = MethodBody(source, "private string BuildCurrentQualifiedObjectName()");

            Assert.IsTrue
            (
                helper.Contains("DdlIdentifierQuotingPolicy.BuildQualifiedObjectName(") && helper.Contains("_currentSourceType")
                && helper.Contains("SchemaNode") && helper.Contains("SchemaDbo") && helper.Contains("SchemaName"), "V17-F1-B1b: build from current raw scope and object, not a name cached at dialog opening."
            );

            var readSelection = refresh.IndexOf("SchemaName = rdoTable.Checked ? cboTable.Text", StringComparison.Ordinal);

            Assert.IsTrue(readSelection >= 0);

            foreach (var provider in new[] { "Oracle", "PostgreSql", "SqlServer", "MySql" })
            {
                var start = refresh.IndexOf("case DataSourceType." + provider + ":", StringComparison.Ordinal);

                Assert.IsTrue(start > readSelection, provider);

                var end = refresh.IndexOf("break;", start, StringComparison.Ordinal);

                Assert.IsTrue(end > start, provider);

                var branch = refresh.Substring(start, end - start);
                var build = branch.IndexOf("var qualifiedObjectName = BuildCurrentQualifiedObjectName();", StringComparison.Ordinal);
                var probe = branch.IndexOf("var sql = $\"SELECT * FROM {qualifiedObjectName} WHERE 1 = 2\";", StringComparison.Ordinal);

                Assert.IsTrue(build >= 0 && probe > build, provider + ": use current qualified identity for the probe.");
                Assert.IsTrue(Regex.IsMatch(branch.Substring(build, probe - build), @"string\.IsNullOr(?:WhiteSpace|Empty)\(qualifiedObjectName\)"), provider + ": reject an invalid qualified name before issuing SQL.");

                if (provider != "Oracle")
                {
                    var scopeAssignment = provider == "PostgreSql" ? "SchemaNode = cboSchema.Text;" : "SchemaNode = txtDatabase.Text;";
                    var scopeIndex = branch.IndexOf(scopeAssignment, StringComparison.Ordinal);

                    Assert.IsTrue(scopeIndex >= 0 && scopeIndex < build, provider + ": refresh scope before building SQL.");
                }

                if (provider == "SqlServer")
                {
                    var schemaIndex = branch.IndexOf("SchemaDbo = cboSchema.Text;", StringComparison.Ordinal);

                    Assert.IsTrue(schemaIndex >= 0 && schemaIndex < build);
                }
            }
        }

        [TestMethod]
        public void V17F1B301_EditingObjectNameInvalidatesStalePreviewBeforeAutocompleteGuards()
        {
            var source = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");

            foreach (var name in new[] { "cboTable", "cboView" })
            {
                var body = MethodBody(source, "private void " + name + "_TextChanged(object sender, EventArgs e)");
                var invalidate = body.IndexOf("InvalidateGeneratorMetadataIfSelectionChanged();", StringComparison.Ordinal);
                var firstReturn = body.IndexOf("return;", StringComparison.Ordinal);

                Assert.IsTrue(invalidate >= 0 && firstReturn > invalidate, name + ": V17-F1-B3: invalidate stale preview even when autocomplete is skipped.");
            }
        }

        [TestMethod]
        public void V17F1B302_ObjectTypeChangesInvalidateStalePreview()
        {
            var source = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var constructor = MethodBody(source, "public GenerateSqlForm()");

            Assert.IsTrue(constructor.Contains("rdoTable.CheckedChanged += GeneratorObjectType_CheckedChanged;") && constructor.Contains("rdoView.CheckedChanged += GeneratorObjectType_CheckedChanged;"), "V17-F1-B3: both object-type selectors must invalidate stale preview.");

            var handler = MethodBody(source, "private void GeneratorObjectType_CheckedChanged(object sender, EventArgs e)");
            var invalidate = MethodBody(source, "private void InvalidateGeneratorMetadataIfSelectionChanged()");

            Assert.IsTrue(handler.Contains("InvalidateGeneratorMetadataIfSelectionChanged();"));
            Assert.IsTrue(invalidate.Contains("_generatorFormReady") && invalidate.Contains("_loadingGeneratorForm") && invalidate.Contains("_refreshingGeneratorMetadata"), "Do not invalidate during initialization or metadata binding.");
            Assert.IsTrue(invalidate.Contains("CanPreviewCurrentGeneratorObject()") && invalidate.Contains("InvalidateGeneratorMetadata();"), "Use current identity and the existing invalidation path.");
        }

        [TestMethod]
        public void V17F1B303_MetadataFailureAndTransferGatesRemainIntact()
        {
            var source = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var refresh = MethodBody(source, "private void RefreshSchemaInfo()");
            var invalidation = MethodBody(source, "private void InvalidateGeneratorMetadata()");
            var update = MethodBody(source, "private void UpdateEditorText(string text)");

            Assert.IsTrue(refresh.IndexOf("InvalidateGeneratorMetadata();", StringComparison.Ordinal) < refresh.IndexOf("switch (_currentSourceType)", StringComparison.Ordinal));
            Assert.IsTrue(refresh.Contains("dtSchema == null") && refresh.Contains("columnInfoCollector == null"));
            Assert.IsTrue(Regex.Matches(refresh, @"if\s*\(!string\.IsNullOrWhiteSpace\(errorMessage\)\)").Count == 4, "Preserve four provider probe error gates.");
            Assert.IsTrue(Regex.IsMatch(refresh, @"catch\s*\(Exception ex\)\s*\{\s*InvalidateGeneratorMetadata\(\);"));
            Assert.IsTrue(invalidation.Contains("InvalidateSqlServerGeneratedSql();") && invalidation.Contains("btnPreview.Enabled = false;") && invalidation.Contains("UpdateEditorText(string.Empty);"));
            Assert.IsTrue(update.Contains("btnCopyToClipboard.Enabled = editor.Text.Length > 0;") && update.Contains("btnPasteToQueryEditor.Enabled = editor.Text.Length > 0;"));

            foreach (var name in new[] { "btnPreview_Click", "btnCopyToClipboard_Click", "btnPasteToQueryEditor_Click" })
            {
                var handler = MethodBody(source, "private void " + name + "(object sender, EventArgs e)");

                Assert.IsTrue(handler.Contains("!CanPreviewCurrentSqlServerObject() || !CanPreviewCurrentGeneratorObject()"), name + ": preserve both readiness gates.");
            }
        }

        [TestMethod]
        public void V17F1B304_LogicalScopeTracksIdentityWithoutPhysicalSession()
        {
            var context = new DatabaseConnectionContext
            {
                DbUser = "UserA",
                DatabaseName = "DbA",
                DbConnectionServer = "ServerA",
                DbConnectionPort = 1234,
                OracleSid = "ServiceA",
                OracleConnectAs = "Normal",
                DbConnectionName = "ConnectionA"
            };

            var original = context.CaptureLogicalScope();

            context.DatabaseName = "DbA";
            context.DbConnectionTitle = "New display title";
            context.DbServerVersion = "New version text";

            Assert.AreEqual(original, context.CaptureLogicalScope());

            context.DbUser = "userA";

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            context.DbUser = "UserA";
            context.DbConnectionServer = "ServerB";

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            context.DbConnectionServer = "ServerA";
            context.DbConnectionPort = 4321;

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            context.DbConnectionPort = 1234;
            context.OracleSid = "ServiceB";

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            context.OracleSid = "ServiceA";
            context.OracleConnectAs = "SYSDBA";

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            context.OracleConnectAs = "Normal";
            context.DbConnectionName = "ConnectionB";

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            context.DbConnectionName = "ConnectionA";

            Assert.AreEqual(original, context.CaptureLogicalScope());

            context.DatabaseName = "DbB";

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            context.DatabaseName = "DbA";

            Assert.AreNotEqual(original, context.CaptureLogicalScope(), "Switching back must not revive the old dialog scope.");
        }

        [TestMethod]
        public void V17F1B305_ContextResetRevokesPreviouslyCapturedScope()
        {
            var context = new DatabaseConnectionContext { DbUser = "UserA", DatabaseName = "DbA" };
            var original = context.CaptureLogicalScope();

            context.Reset();
            context.DbUser = "UserA";
            context.DatabaseName = "DbA";

            Assert.AreNotEqual(original, context.CaptureLogicalScope());

            var empty = new DatabaseConnectionContext();
            var beforeReset = empty.CaptureLogicalScope();

            empty.Reset();

            Assert.AreNotEqual(beforeReset, empty.CaptureLogicalScope(), "Even a reset of an empty context must advance the logical revision.");
        }

        [TestMethod]
        public void V17F1B306_GeneratorGuardsScopeBeforeReadAndBeforePublication()
        {
            var source = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var constructor = MethodBody(source, "public GenerateSqlForm()");
            var scope = MethodBody(source, "private bool IsGeneratorConnectionScopeCurrent()");
            var ready = MethodBody(source, "private bool CanPreviewCurrentGeneratorObject()");
            var refresh = MethodBody(source, "private void RefreshSchemaInfo()");
            var load = MethodBody(source, "private void Form_Load(object sender, EventArgs e)");
            var schema = MethodBody(source, "private void cboSchema_SelectedIndexChanged(object sender, EventArgs e)");

            Assert.IsTrue(constructor.Contains("_openedConnectionScope = DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope();"));
            Assert.IsTrue(scope.Contains("DatabaseSqlExecutor.CurrentDataSource != _currentSourceType") && scope.Contains("_openedConnectionScope.Equals(DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope())") && scope.Contains("_generatorConnectionScopeInvalidated = true;"));
            Assert.IsTrue(ready.Contains("IsGeneratorConnectionScopeCurrent()"));

            var preRead = refresh.IndexOf("EnsureGeneratorConnectionScopeCurrent();", StringComparison.Ordinal);
            var providerRead = refresh.IndexOf("switch (_currentSourceType)", StringComparison.Ordinal);
            var lastCheck = refresh.LastIndexOf("EnsureGeneratorConnectionScopeCurrent();", StringComparison.Ordinal);

            Assert.IsTrue(preRead >= 0 && providerRead > preRead && lastCheck > providerRead && lastCheck < refresh.IndexOf("btnPreview.Enabled = true;", StringComparison.Ordinal));
            Assert.IsTrue(load.IndexOf("EnsureGeneratorConnectionScopeCurrent();", StringComparison.Ordinal) >= 0 && load.LastIndexOf("EnsureGeneratorConnectionScopeCurrent();", StringComparison.Ordinal) < load.IndexOf("UIHelper.SetC1ComboBoxItemsFromDataTable(cboTable", StringComparison.Ordinal));
            Assert.IsTrue(schema.IndexOf("!IsGeneratorConnectionScopeCurrent()", StringComparison.Ordinal) >= 0 && schema.IndexOf("!IsGeneratorConnectionScopeCurrent()", StringComparison.Ordinal) < schema.IndexOf("DatabaseSqlExecutor.GetTableInfo_PostgreSql", StringComparison.Ordinal));

            foreach (var name in new[] { "btnPreview_Click", "btnCopyToClipboard_Click", "btnPasteToQueryEditor_Click" })
            {
                var handler = MethodBody(source, "private void " + name + "(object sender, EventArgs e)");

                Assert.IsTrue(handler.Contains("InvalidateGeneratorMetadataIfSelectionChanged();"));
                Assert.IsTrue(handler.Contains("!CanPreviewCurrentSqlServerObject() || !CanPreviewCurrentGeneratorObject()"));
            }
        }

        [TestMethod]
        public void V17F1GM101_FourProviderProbeErrorsPrecedeCatalogAndUseLocalizedWarning()
        {
            var source = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var refresh = MethodBody(source, "private void RefreshSchemaInfo()");
            var warning = MethodBody(source, "private void ShowGeneratorMetadataProbeError(string qualifiedObjectName, string errorMessage)");

            foreach (var provider in new[] { "Oracle", "PostgreSql", "SqlServer", "MySql" })
            {
                var start = refresh.IndexOf("case DataSourceType." + provider + ":", StringComparison.Ordinal);

                Assert.IsTrue(start >= 0, provider);

                var end = refresh.IndexOf("break;", start, StringComparison.Ordinal);

                Assert.IsTrue(end > start, provider);

                var branch = refresh.Substring(start, end - start);
                var probeMethod = provider == "PostgreSql" ? "ExecuteBrowserQueryPaged100Rows(" : "ExecuteQueryPaged100Rows(";
                var probe = branch.IndexOf(probeMethod, StringComparison.Ordinal);
                var error = branch.IndexOf("if (!string.IsNullOrWhiteSpace(errorMessage))", StringComparison.Ordinal);
                var catalog = branch.IndexOf("DatabaseSqlExecutor.Get", StringComparison.Ordinal);

                Assert.IsTrue(probe >= 0 && error > probe && catalog > error, provider + ": probe and check returned error before catalog lookup.");
                Assert.IsTrue(Regex.IsMatch(branch.Substring(error, catalog - error), @"ShowGeneratorMetadataProbeError\(qualifiedObjectName, errorMessage\);\s*return;"), provider + ": stop loading on probe error.");
                Assert.IsTrue(branch.IndexOf("EnsureGeneratorConnectionScopeCurrent();", error, StringComparison.Ordinal) < catalog && branch.IndexOf("EnsureGeneratorConnectionScopeCurrent();", error, StringComparison.Ordinal) > error, provider + ": revalidate scope before catalog lookup.");
            }

            Assert.IsTrue(warning.IndexOf("InvalidateGeneratorMetadata();", StringComparison.Ordinal) >= 0 && warning.IndexOf("InvalidateGeneratorMetadata();", StringComparison.Ordinal) < warning.IndexOf("MessageBox.Show(", StringComparison.Ordinal));
            Assert.IsTrue(warning.Contains("LocalizationHelper.GetLanguageString(") && warning.Contains("\"MetadataProbeFailed\"") && warning.Contains("string.Format(template, qualifiedObjectName, errorMessage)"));
            Assert.IsTrue(refresh.Contains("TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message)"), "Unexpected exceptions must retain their existing diagnostic path.");
        }

        [TestMethod]
        public void V17F1GM201_PostgreSqlGeneratorUsesSavepointProtectedMetadataReads()
        {
            var generator = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var refresh = MethodBody(generator, "private void RefreshSchemaInfo()");
            var start = refresh.IndexOf("case DataSourceType.PostgreSql:", StringComparison.Ordinal);

            Assert.IsTrue(start >= 0);

            var end = refresh.IndexOf("break;", start, StringComparison.Ordinal);

            Assert.IsTrue(end > start);

            var branch = refresh.Substring(start, end - start);

            Assert.IsTrue(branch.Contains("MyGlobal.PostgreSqlReader.ExecuteBrowserQueryPaged100Rows(sql, 0, 0, out var errorMessage, out dtSchema);"));
            Assert.IsFalse(branch.Contains("ExecuteQueryPaged100Rows("), "The legacy paged reader can leave an aborted transaction or roll back the enclosing transaction.");
            Assert.IsTrue(branch.Contains("DatabaseSqlExecutor.GetGeneratorColumnInfoAndPKInfo_PostgreSql(SchemaNode, SchemaType, SchemaName, dtSchema,"));
            Assert.IsFalse(branch.Contains("DatabaseSqlExecutor.GetColumnInfoAndPKInfo_PostgreSql("));

            var executor = Source("JasonQuery", "Core", "Database", "Execution", "DatabaseSqlExecutor.cs");
            var catalog = MethodBody(executor, "internal static void GetGeneratorColumnInfoAndPKInfo_PostgreSql(");

            Assert.IsTrue(catalog.Contains("probeSchema == null || probeSchema.Rows.Count == 0"));
            Assert.IsTrue(catalog.Contains("ExecuteBrowserMetadataQueryToDataTable(pkSql)"));
            Assert.IsTrue(catalog.Contains("ExecuteBrowserMetadataQueryToDataTable(columnInfoSql)"));
            Assert.IsTrue(catalog.Contains("PostgreSqlViewColumnInfoTableBuilder.Build(probeSchema, collector)"));
            Assert.IsFalse(catalog.Contains("ExecuteQueryToDataTable("));
            Assert.IsFalse(catalog.Contains("ExecuteQueryPaged100Rows("));
            Assert.IsFalse(catalog.Contains("Rollback("));
            Assert.IsFalse(catalog.Contains("Commit("));
        }

        [TestMethod]
        public void V17F1GM301_GeneratorAutocompleteTreatsSpecialNamesAsLiteralText()
        {
            var formType = typeof(SharedSchemaExplorerObjectCommandPolicy).Assembly.GetType("JasonQuery.UI.Forms.GenerateSqlForm", true);
            var method = formType.GetMethod("BuildGeneratorAutoCompleteFilter", BindingFlags.NonPublic | BindingFlags.Static);

            Assert.IsNotNull(method);

            var names = new[] { "O'Brien", "OBrien", "A*B", "A%B", "A[B", "A]B", "AxB", "MiXeD" };

            using (var table = new DataTable())
            {
                table.Columns.Add("SchemaName", typeof(string));
                table.CaseSensitive = false;

                foreach (var name in names)
                {
                    table.Rows.Add(name);
                }

                foreach (var name in new[] { "O'Brien", "A*B", "A%B", "A[B", "A]B", "mixed" })
                {
                    table.DefaultView.RowFilter = (string)method.Invoke(null, new object[] { name });

                    Assert.AreEqual(1, table.DefaultView.Count, name);
                    Assert.IsTrue(string.Equals(name, (string)table.DefaultView[0]["SchemaName"], StringComparison.OrdinalIgnoreCase), name);
                }

                table.DefaultView.RowFilter = (string)method.Invoke(null, new object[] { string.Empty });

                Assert.AreEqual(names.Length, table.DefaultView.Count);
            }
        }

        [TestMethod]
        public void V17F1GM302_GeneratorLoadsOnlyAfterExplicitObjectSelection()
        {
            var source = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.cs");
            var designer = Source("JasonQuery", "UI", "Forms", "GenerateSqlForm.designer.cs");

            foreach (var kind in new[] { "Table", "View" })
            {
                var combo = "cbo" + kind;
                var filter = MethodBody(source, "private int c1Grid" + kind + "_Filter(string condition0)");
                var closed = MethodBody(source, "private void " + combo + "_DropDownClosed(");
                var changed = MethodBody(source, "private void " + combo + "_TextChanged(");
                var gridSelection = MethodBody(source, "private void c1Grid" + kind + "_PasteColumnName()");

                Assert.IsTrue(filter.Contains("BuildGeneratorAutoCompleteFilter(condition0)") && filter.Contains("var filterKeyword = condition0 ?? string.Empty;"));
                Assert.IsFalse(designer.Contains(combo + ".SelectedIndexChanged +="));
                Assert.IsTrue(designer.Contains(combo + ".DropDownClosed +="));
                Assert.IsTrue(Regex.IsMatch(closed, @"if \(!e\.Selected[^}]+return;"));
                Assert.IsTrue(closed.Contains(combo + ".SelectedItem as string") && closed.Contains("StringComparison.Ordinal"));
                Assert.IsTrue(closed.IndexOf("!e.Selected", StringComparison.Ordinal) < closed.IndexOf("RefreshSchemaInfo();", StringComparison.Ordinal));
                Assert.IsTrue(changed.Contains("InvalidateGeneratorMetadataIfSelectionChanged();"));
                Assert.IsFalse(changed.Contains("RefreshSchemaInfo();"));
                Assert.IsTrue(gridSelection.Contains("RefreshSchemaInfo();"));
            }

            Assert.IsTrue(MethodBody(source, "private void btnSelectObject_Click(").Contains("RefreshSchemaInfo();"));
        }

        [TestMethod]
        public void V17F1GM401_PostgreSqlTableAndViewListsUseExactRawSchema()
        {
            var type = typeof(SharedSchemaExplorerObjectCommandPolicy).Assembly.GetType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.QueryEditor.PostgreSqlQueryEditorSqlBuilder", true);

            var cases = new[]
            {
                (Schema: "public", Literal: "'public'"),
                (Schema: "private", Literal: "'private'"),
                (Schema: "jq_v13a_g_20261206", Literal: "'jq_v13a_g_20261206'"),
                (Schema: "JqV13aG.20261206", Literal: "'JqV13aG.20261206'"),
                (Schema: "O'Brien", Literal: "'O''Brien'"),
                (Schema: "O'\\Brien", Literal: "E'O''\\\\Brien'"),
                (Schema: " Sales ", Literal: "' Sales '"),
                (Schema: "A\"B", Literal: "'A\"B'")
            };

            foreach (var kind in new[] { "Table", "View" })
            {
                var method = type.GetMethod("Build" + kind + "Info", BindingFlags.Public | BindingFlags.Static);
                var column = kind == "Table" ? "Table_Schema" : "SchemaName";
                var orderBy = kind == "Table" ? "Table_Name" : "ViewName";

                Assert.IsNotNull(method);

                foreach (var item in cases)
                {
                    var sql = (string)method.Invoke(null, new object[] { item.Schema });
                    var predicate = "   AND " + column + " = " + item.Literal;

                    Assert.IsTrue(sql.Contains(predicate + "\r\n ORDER BY " + orderBy), kind + ": " + item.Schema + "\r\n" + sql);
                    Assert.IsTrue(sql.Contains(column + " NOT IN ('pg_catalog', 'information_schema')"), kind);
                }
            }
        }

        [TestMethod]
        public void V17F1GM402_PostgreSqlUnscopedListContractRemainsUnchanged()
        {
            var type = typeof(SharedSchemaExplorerObjectCommandPolicy).Assembly.GetType("JasonQuery.Core.Database.SqlBuilder.PostgreSql.Metadata.QueryEditor.PostgreSqlQueryEditorSqlBuilder", true);

            foreach (var kind in new[] { "Table", "View" })
            {
                var method = type.GetMethod("Build" + kind + "Info", BindingFlags.Public | BindingFlags.Static);
                var column = kind == "Table" ? "Table_Schema" : "SchemaName";
                var orderBy = kind == "Table" ? "Table_Name" : "ViewName";

                Assert.IsNotNull(method);

                foreach (var scope in new[] { null, string.Empty, "   " })
                {
                    var sql = (string)method.Invoke(null, new object[] { scope });

                    Assert.IsFalse(sql.Contains("AND " + column + " = "), kind);
                    Assert.IsTrue(sql.Contains(column + " NOT IN ('pg_catalog', 'information_schema')"), kind);
                    Assert.IsTrue(sql.EndsWith(" ORDER BY " + orderBy, StringComparison.Ordinal), kind);
                }
            }
        }
    }
}
