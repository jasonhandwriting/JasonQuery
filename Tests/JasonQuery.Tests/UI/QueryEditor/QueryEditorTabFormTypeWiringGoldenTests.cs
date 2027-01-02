using JasonQuery.Core.Database.Connection;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //TAB-R-C2b3b: source guards for typed tab classification.
    //Runtime dispatch and provider behavior require VM GUI qualification.
    [TestClass]
    [TestCategory("TABRC2B3B")]
    public sealed class QueryEditorTabFormTypeWiringGoldenTests
    {
        private static string ReadMainForm()
        {
            return ReadFormSource("MainForm.cs");
        }

        private static string ReadFormSource(string fileName)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", fileName);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail(fileName + " not found.");
            return string.Empty;
        }

        private static string BetweenMethods(string source, string startAnchor, string endAnchor)
        {
            var start = source.IndexOf(startAnchor, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start anchor: " + startAnchor);

            var end = source.IndexOf(endAnchor, start + startAnchor.Length, StringComparison.Ordinal);

            Assert.IsTrue(end > start, "Missing end anchor: " + endAnchor);
            return source.Substring(start, end - start);
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void TABRC2B3B01_TransactionRecipientsUseFormTypeRatherThanTitle()
        {
            var source = ReadMainForm();
            var broadcast = BetweenMethods(source, "private void BroadcastCommitRollbackButtonState(", "private List<string> GetNormalQueryFormAccessibleDescriptions()");
            var normal = BetweenMethods(source, "private List<string> GetNormalQueryFormAccessibleDescriptions()", "private void ApplyEditorTabState(");
            var mdi = BetweenMethods(source, "else if (newValue.StartsWith(\"ExecuteCommitRollback`", "else if (newValue.StartsWith(\"DisconnectAfterQueryOnly");

            Assert.IsTrue(broadcast.Contains("tab?.Control is QueryForm || tab?.Control is SchemaBrowserForm"));
            Assert.IsTrue(broadcast.Contains(".Where(ShouldBroadcastCommitRollbackButtonState)"));
            Assert.IsTrue(normal.Contains(".Where(tab => tab.Control is QueryForm)"));
            Assert.IsFalse(Regex.IsMatch(broadcast + normal + mdi, @"SpecialTabName\s*\.\s*Contains"));
            Assert.IsTrue(mdi.Contains("BroadcastCommitRollbackButtonState(false);"));
            Assert.IsTrue(mdi.Contains("BroadcastCommitRollbackButtonState(true);"));
            Assert.IsTrue(broadcast.Contains("UpdateCommitRollbackButton`"));
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void V19C201_MdiBrowserCompletionUsesOneProviderIndependentRefreshPath()
        {
            var source = ReadMainForm();
            var mdiCompletion = BetweenMethods(source, "else if (newValue.StartsWith(\"ExecuteCommitRollback`", "else if (newValue.StartsWith(\"UpdateCommitRollbackButton`");

            Assert.IsFalse(mdiCompletion.Contains("_currentSourceType"), "Confirmed completion must not be limited to one provider.");
            Assert.IsTrue(Regex.IsMatch(mdiCompletion, @"if\s*\(TransactionRecoveryState\.Current\.IsRequired\)\s*\{\s*return;\s*\}\s*SetPendingTransactionStatus\(false\);"));
            Assert.IsTrue(mdiCompletion.Contains("BroadcastCommitRollbackButtonState(false);"));
            Assert.IsTrue(mdiCompletion.Contains("RefreshF7MetadataAfterTransactionClosed(newValue.Substring(\"ExecuteCommitRollback`\".Length));"));
            Assert.AreEqual(1, Regex.Matches(mdiCompletion, @"RefreshF7MetadataAfterTransactionClosed\(").Count);
            Assert.IsFalse(source.Contains("MyGlobal.GlobalExecuteCommitRollback"), "LRS4B_EXPECT_RED: retire the second Modal completion route.");
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void V19C202_BrowserCompletionPublishesOnlyAfterTransactionSuccessAndUsesOneRoute()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var completion = BetweenMethods(source, "private void PublishBrowserTransactionResult(", "private void btnEditCell_Click(");
            var failureGuard = @"if\s*\(!result\.ShouldClearPendingState\)\s*\{\s*MessageBox\.Show\([^;]+;\s*return;\s*\}\s*MarkTransactionAsCompleted\(\);";
            var guard = Regex.Match(completion, failureGuard);
            var mdi = completion.IndexOf("TransferValueToMainForm(\"ExecuteCommitRollback`\" + action);", StringComparison.Ordinal);

            Assert.IsTrue(guard.Success && mdi > guard.Index, "Only confirmed success may publish completion.");
            Assert.IsTrue(completion.Contains("result.ActionKind == DatabaseTransactionActionKind.Commit ? \"COMMIT\" : \"ROLLBACK\""));
            Assert.AreEqual(1, Regex.Matches(completion, @"TransferValueToMainForm\(").Count);
            Assert.IsFalse(completion.Contains("GlobalExecuteCommitRollback") || completion.Contains("HandleBrowserTransactionCompleted("), "LRS4B_EXPECT_RED: MDI broadcast is the sole completion route, including its initiator.");
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void TABRC2B3B02_SchemaAndDisconnectNotificationsKeepTypedRecipientScopes()
        {
            var source = ReadMainForm();

            var schema = BetweenMethods
            (
                source,
                "else if (newValue.StartsWith(\"UpdateSchemaInformation`\"",
                "private void BroadcastCommitRollbackButtonState("
            );

            var disconnect = BetweenMethods(source, "else if (newValue.StartsWith(\"DisconnectAfterExecuteError`\"", "else if (newValue.StartsWith(\"ReloadLocalization`\"");
            var closeConnection = BetweenMethods(source, "private void mnuCloseConnection_Click(", "private void DisconnectDatabase(");

            Assert.AreEqual(2, Regex.Matches(schema, @"tabPage\.Control is QueryForm && temp != tabAccessibleDescription").Count);
            Assert.IsFalse(schema.Contains("UpdateSchemaBrowserInformation"), "LRS4B_EXPECT_RED: do not broadcast retired Tree binding notifications.");
            Assert.IsTrue(disconnect.Contains("if (tabPage.Control is QueryForm)"));
            Assert.IsTrue(closeConnection.Contains(".Where(tab => tab.Control is QueryForm)"));
            Assert.IsFalse(Regex.IsMatch(schema + disconnect + closeConnection, @"SpecialTabName|\.Title\b"));
        }

        [TestMethod]
        public void TABRC2B3B03_DatabaseSwitchUsesActualEditorIdentityAndPreservesProviderDispatch()
        {
            var source = ReadMainForm();
            var postgreSql = BetweenMethods(source, "private void SwitchDatabase_PostgreSql(", "private void LoadSqlServerDatabase(");
            var sqlServer = BetweenMethods(source, "private void SwitchDatabase_SqlServer(", "private void LoadMySqlDatabase(");
            var mySql = BetweenMethods(source, "private void SwitchDatabase_MySql(", "private void mnuBlobViewer_Click(");
            var useNotifications = BetweenMethods(source, "private void ValueUpdated(", "else if (newValue.StartsWith(\"P`\"");

            Assert.IsTrue(postgreSql.Contains("if (!(theTab.Control is QueryForm))"));
            Assert.IsTrue(postgreSql.Contains("TryConfirmPendingTransactionBeforeDatabaseSwitch()"));
            Assert.IsFalse(postgreSql.Contains("CloseQueryFormAndCheckCommit`"));

            foreach (var body in new[] { sqlServer, mySql })
            {
                var validate = body.IndexOf("!ContainsTabPage(targetPage)", StringComparison.Ordinal);
                var dispatch = body.IndexOf("MyGlobal.GlobalTemp =", StringComparison.Ordinal);

                Assert.IsTrue(body.Contains("targetPage?.Control is QueryForm query"));
                Assert.IsTrue(body.Contains("!ReferenceEquals(targetPage.Control, query)"));
                Assert.IsTrue(validate >= 0 && dispatch > validate);
                Assert.IsTrue(Regex.IsMatch(body, @"finally\s*\{\s*Application\.UseWaitCursor = false;"));
            }

            Assert.IsTrue(mySql.Contains("tab.Control is QueryForm && tab.AccessibleDescription != accessibleDescription"));

            Assert.AreEqual(2, Regex.Matches(useNotifications, @"tab\.Control is QueryForm && tab\.AccessibleDescription != info").Count);

            Assert.IsTrue(sqlServer.Contains("MyGlobal.GlobalTemp = $\"SQLServerSwitchDatabaseFromMainForm{MyGlobal.Separator}{accessibleDescription};{tag}\";"));
            Assert.IsTrue(mySql.Contains("MySQLSwitchDatabaseFromMainForm"));
            Assert.IsFalse(Regex.IsMatch(postgreSql + sqlServer + mySql + useNotifications, @"SpecialTabName|\.Title\b"));
        }

        [TestMethod]
        public void TABRC2B3B04_LocalizationOnlyRelabelsActualSpecialForms()
        {
            var source = ReadMainForm();
            var localization = BetweenMethods(source, "else if (newValue.StartsWith(\"ReloadLocalization`\"", "else if (newValue.StartsWith(\"TransferSelectSQL`\"");

            foreach (var pair in new[] { "OptionsForm|Options", "SchemaBrowserForm|SchemaBrowser", "SqlHistoryForm|SqlHistory", "OracleCreateTableWizardForm|CreateTable" })
            {
                var parts = pair.Split('|');
                var pattern = @"localizationTarget is " + parts[0] + @"\)\s*\{\s*tabPage\.Title = MyGlobal\." + parts[1] + "TabName;";

                Assert.IsTrue(Regex.IsMatch(localization, pattern), pair);
            }

            Assert.IsFalse(Regex.IsMatch(localization, @"TabName_Before|\.Tag\b"));
            Assert.IsTrue(localization.Contains("UpdateTabList();"));
            Assert.IsTrue(localization.Contains("ClearTabTooltip();"));
            Assert.IsFalse(localization.Contains("UpdateTabTooltip("), "Localization invalidates hover text; it does not publish the selected tab.");
        }

        [TestMethod]
        public void TABRC2B3B05_SpecialTabLookupUsesFormTypeAndRetiresTabPageTag()
        {
            var source = ReadMainForm();
            var lookup = BetweenMethods(source, "private bool TrySelectSpecialTab<TForm>()", "private bool CheckOpenedFilePath(");
            var create = BetweenMethods(source, "private void CreateNewTab(", "private string CheckTabNameExist()");
            var newEditorLookup = BetweenMethods(source, "private bool CheckTabNameExist(string tabName)", "private bool TrySelectSpecialTab<TForm>()");

            Assert.IsTrue(lookup.Contains("tabPage.Control is TForm form"));
            Assert.IsFalse(Regex.IsMatch(lookup + newEditorLookup, @"\.Title\b|\.Tag\b"));
            Assert.IsTrue(newEditorLookup.Contains("query.EditorTabDisplayName"));
            Assert.IsFalse(create.Contains("tabPage.Tag"));

            foreach (var formType in new[] { "OptionsForm", "SqlHistoryForm", "OracleCreateTableWizardForm" })
            {
                Assert.IsTrue(source.Contains("TrySelectSpecialTab<" + formType + ">()"), formType);
            }

            var browserMenu = BetweenMethods(source, "private void mnuSchemaBrowser_Click(", "private void mnuGenerateSqlStatement_Click(");

            Assert.IsTrue(browserMenu.Contains("page.Control is SchemaBrowserForm browser"));
            Assert.IsFalse(browserMenu.Contains("TrySelectSpecialTab<SchemaBrowserForm>()"));
        }

        [TestMethod]
        public void TABRC2B3B06_TabListKeepsAllRowsWithoutLegacyNotificationAndReservesNamesSeparately()
        {
            var source = ReadMainForm();
            var list = BetweenMethods(source, "private void UpdateTabList()", "private static class MapColumn");
            var autoComplete = BetweenMethods(source, "private void HideAutoCompleteList()", "private void LoadPostgreSqlDatabase()");
            var settings = BetweenMethods(source, "else if (newValue.StartsWith(\"ReloadQueryEditorSetting`\"", "else if (newValue.StartsWith(\"F7EditorStructuralDdl`\"");

            Assert.IsTrue(Regex.IsMatch(list, @"foreach\s*\(TabPage theTab in tabControl1\.TabPages\)\s*\{\s*var row = MyGlobal\.dtTabList\.NewRow\(\);"));
            Assert.IsFalse(list.Contains("theTab.Control is QueryForm"));
            Assert.IsFalse(list.Contains("GlobalTemp6"));
            Assert.IsFalse(list.Contains("TabList`"));
            Assert.IsTrue(list.Contains("row[\"Tab\"] = theTab.Title;"));
            Assert.IsTrue(list.Contains("row[\"AccessibleDescription\"] = theTab.AccessibleDescription;"));
            Assert.IsTrue(list.Contains("RefreshSharedTabList();"));
            Assert.IsTrue(autoComplete.Contains("if (theTab.Control is QueryForm)"));
            Assert.IsTrue(settings.Contains("ReloadQueryEditorSettingsForOpenEditors();"));
            Assert.IsFalse(settings.Contains("GlobalTemp5"));

            Assert.AreEqual(1, Regex.Matches(source, @"SpecialTabName\s*\.\s*Contains\s*\(").Count);

            Assert.IsTrue(source.Contains("form.IsNameAllowed = name => SpecialTabName == null || !SpecialTabName.Contains(name);"));
        }

        [TestMethod]
        public void V19GM1B101_AllMenuSwitchesRequireTransactionConfirmationBeforeDispatch()
        {
            var source = ReadMainForm();
            var postgreSql = BetweenMethods(source, "private void SwitchDatabase_PostgreSql(", "private void LoadSqlServerDatabase(");
            var sqlServer = BetweenMethods(source, "private void SwitchDatabase_SqlServer(", "private void LoadMySqlDatabase(");
            var mySql = BetweenMethods(source, "private void SwitchDatabase_MySql(", "private void mnuBlobViewer_Click(");
            var guardPattern = @"if\s*\(\s*!TryConfirmPendingTransactionBeforeDatabaseSwitch\(\)\s*\)\s*\{\s*return;\s*\}";

            foreach (var body in new[] { postgreSql, sqlServer, mySql })
            {
                var guard = Regex.Match(body, guardPattern);

                Assert.IsTrue(guard.Success, "V19-M1: database switch requires an explicit fail-closed confirmation gate.");

                foreach (var anchor in new[] { "MyGlobal.GlobalTemp =", "DatabaseSqlExecutor.DatabaseName =", "DatabaseSqlExecutor.DbConnectionString =", "btnDatabase.Text =", "BeginSharedSchemaDatabaseSwitch(", "ConnectToDatabase()" })
                {
                    var mutation = body.IndexOf(anchor, StringComparison.Ordinal);

                    Assert.IsTrue(mutation < 0 || guard.Index + guard.Length <= mutation, "V19-M1: confirmation must precede " + anchor);
                }
            }
        }

        [TestMethod]
        public void V19GM1B102_MenuSwitchRejectsPendingWithoutCompletingTransaction()
        {
            var main = ReadMainForm();
            var gate = BetweenMethods(main, "private bool TryConfirmPendingTransactionBeforeDatabaseSwitch()", "private void SwitchDatabase_PostgreSql(");
            var pending = Regex.Match(gate, @"if\s*\(\s*AppConfigHelper\.IsNotCommitYet\s*\)\s*\{[^{}]*return\s+false\s*;\s*\}", RegexOptions.Singleline);
            var readiness = gate.IndexOf("CanProcessDatabaseSwitchRequest()", StringComparison.Ordinal);

            Assert.IsTrue(pending.Success && readiness > pending.Index + pending.Length, "F3: pending transactions must be rejected before readiness or dispatch.");
            Assert.IsTrue(Regex.IsMatch(gate, @"if\s*\(\s*!CanProcessDatabaseSwitchRequest\(\)\s*\)\s*\{[^{}]*return\s+false\s*;\s*\}", RegexOptions.Singleline));
            Assert.IsTrue(gate.IndexOf("return true;", StringComparison.Ordinal) > readiness);
            Assert.IsTrue(gate.Contains("MessageBox.Show("));
            Assert.IsFalse(gate.Contains("CommitRollbackDialog") || gate.Contains("TryCompletePendingTransactionForDatabaseSwitch("));
            Assert.IsFalse(gate.Contains("ExecuteAndApplyTransactionAction(") || gate.Contains("Application.DoEvents("));
            Assert.IsFalse(Regex.IsMatch(gate, @"AppConfigHelper\.IsNotCommitYet\s*=(?!=)"));

            var query = ReadFormSource("QueryForm.cs");

            Assert.IsFalse(query.Contains("TryCompletePendingTransactionForDatabaseSwitch("), "F3: retire the switch-specific transaction completion route.");
            Assert.IsTrue(query.Contains("private DatabaseTransactionActionResult ExecuteAndApplyTransactionAction("), "Explicit transaction actions must remain available.");
        }

        [TestMethod]
        public void V19GM1B103_MenuUseDoesNotPublishDatabaseIdentityBeforeReaderAcknowledgement()
        {
            var source = ReadMainForm();
            var sqlServer = BetweenMethods(source, "private void SwitchDatabase_SqlServer(", "private void LoadMySqlDatabase(");
            var mySql = BetweenMethods(source, "private void SwitchDatabase_MySql(", "private void mnuBlobViewer_Click(");

            foreach (var body in new[] { sqlServer, mySql })
            {
                Assert.IsFalse(Regex.IsMatch(body, @"(?:DatabaseSqlExecutor\.(?:DatabaseName|DbConnectionString)|btnDatabase\.Text)\s*=(?!=)"), "V19-M1: menu dispatch must not publish the target identity.");

                var dispatch = body.IndexOf("MyGlobal.GlobalTemp =", StringComparison.Ordinal);
                var begin = body.IndexOf("BeginSharedSchemaDatabaseSwitch(", StringComparison.Ordinal);

                Assert.IsTrue(dispatch >= 0 && begin > dispatch, "V19-M1: preserve the existing snapshot switch lifecycle after menu dispatch.");
            }
        }

        [TestMethod]
        public void V19GM1B104_ExistingTransactionReceiptAndDatabasePublicationRemainAvailable()
        {
            var query = ReadFormSource("QueryForm.cs");
            var receipt = BetweenMethods(query, "private void ApplyTransactionActionResult(", "private static void CancelCloseAfterTransactionFailure(");
            var guard = receipt.IndexOf("if (result.ShouldClearPendingState)", StringComparison.Ordinal);
            var notification = receipt.IndexOf("TransferValueToMainForm(\"ExecuteCommitRollback`\" + completedAction);", StringComparison.Ordinal);

            Assert.IsTrue(guard >= 0 && notification > guard);
            Assert.IsTrue(receipt.Contains("result.TransactionSucceeded ? \"Complete\" : \"Error\""));

            var source = ReadMainForm();
            var publication = BetweenMethods(source, "else if (newValue.StartsWith(\"UpdateDatabaseInfo`\"", "else if (newValue.StartsWith(\"UpdateRecentFiles`\"");

            Assert.IsTrue(publication.Contains("DatabaseSqlExecutor.DatabaseName = info;"));
            Assert.IsTrue(publication.Contains("btnDatabase.Text = info;"));
            Assert.IsTrue(publication.Contains("BeginSharedSchemaDatabaseSwitch(_currentSourceType);"));
        }

        [TestMethod]
        public void V19GM1C105_QueuedMenuUseRechecksPendingAndSharedReaderReadiness()
        {
            var query = ReadFormSource("QueryForm.cs");
            var gate = BetweenMethods(query, "private bool CanDispatchConfirmedMenuDatabaseSwitch()", "private void tmrMother2Child_Tick(");
            var sql = BetweenMethods(query, "private void DispatchSqlServerMenuUseOnce(", "private static string BuildSqlServerSwitchConnectionString(");
            var mysql = BetweenMethods(query, "if (IsMySql && MyGlobal.GlobalTemp.StartsWith($\"MySQLSwitchDatabaseFromMainForm", "if (IsMySql && MyGlobal.GlobalTemp4.StartsWith(");
            var main = ReadMainForm();
            var readiness = BetweenMethods(main, "internal bool CanProcessDatabaseSwitchRequest()", "private bool TryConfirmPendingTransactionBeforeDatabaseSwitch()");

            Assert.IsTrue(gate.Contains("!AppConfigHelper.IsNotCommitYet") && gate.Contains("main.CanProcessDatabaseSwitchRequest()"));
            Assert.IsTrue(sql.IndexOf("CanDispatchConfirmedMenuDatabaseSwitch()", StringComparison.Ordinal) < sql.IndexOf("ExecuteQuery(command", StringComparison.Ordinal));
            Assert.IsTrue(mysql.IndexOf("CanDispatchConfirmedMenuDatabaseSwitch()", StringComparison.Ordinal) < mysql.IndexOf("ExecuteQuery(", StringComparison.Ordinal));
            Assert.IsTrue(sql.Contains("CanDispatchConfirmedMenuDatabaseSwitch()") && mysql.Contains("CanDispatchConfirmedMenuDatabaseSwitch()"));
            Assert.IsTrue(readiness.Contains("editors.All(") && readiness.Contains("browser.CanProcessDatabaseSwitch"));
        }

        [TestMethod]
        public void V19GM1C106_PostgreSqlPublishesOnlyVerifiedTargetAndRechecksBeforeDisconnect()
        {
            var main = ReadMainForm();
            var pg = BetweenMethods(main, "private void SwitchDatabase_PostgreSql(", "private void LoadSqlServerDatabase(");
            var progress = pg.IndexOf("form.Refresh();", StringComparison.Ordinal);
            var guard = pg.IndexOf("if (AppConfigHelper.IsNotCommitYet || !CanProcessDatabaseSwitchRequest()", StringComparison.Ordinal);
            var disconnect = pg.IndexOf("!reader.Disconnect()", StringComparison.Ordinal);
            var receipt = pg.IndexOf("reader.CurrentOpenDatabaseName", StringComparison.Ordinal);
            var publication = pg.IndexOf("DatabaseSqlExecutor.DatabaseName = tag;", StringComparison.Ordinal);

            Assert.IsTrue(progress >= 0 && guard > progress && disconnect > guard && receipt > disconnect && publication > receipt);
            Assert.IsTrue(pg.Contains("reader.CurrentOpenConnectionId == Guid.Empty") && pg.Contains("!originalScope.Equals("));
            Assert.IsFalse(pg.Contains("Application.DoEvents("));
        }

        [TestMethod]
        public void V19GM1F101_DatabaseSwitchUsesExplicitHostAndLiveTabOwnership()
        {
            var main = ReadMainForm();
            var create = main.IndexOf("_queryForm = new QueryForm", StringComparison.Ordinal);

            Assert.IsTrue(create >= 0, "Missing QueryForm creation.");

            var bind = main.IndexOf("DatabaseSwitchHost = this,", StringComparison.Ordinal);
            var add = main.IndexOf("tabControl1.TabPages.Add(tabPage);", create, StringComparison.Ordinal);
            var owner = BetweenMethods(main, "internal bool OwnsDatabaseSwitchEditor(QueryForm query)", "internal bool CanProcessDatabaseSwitchRequest()");
            var gate = BetweenMethods(main, "internal bool CanProcessDatabaseSwitchRequest()", "private bool TryConfirmPendingTransactionBeforeDatabaseSwitch()");
            var query = ReadFormSource("QueryForm.cs");

            Assert.IsTrue(create >= 0 && bind > create && add > bind);
            Assert.IsTrue(query.Contains("internal MainForm DatabaseSwitchHost { get; set; }"));
            Assert.IsTrue(owner.Contains("ReferenceEquals(query.DatabaseSwitchHost, this)") && owner.Contains("tabControl1.TabPages.Cast<TabPage>().Any("));
            Assert.IsTrue(owner.Contains("ReferenceEquals(page.Control, query)") && owner.Contains("string.Equals(page.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal)"));
            Assert.IsTrue(gate.Contains("ReferenceEquals(query.DatabaseSwitchHost, this)") && gate.Contains("query.CanProcessDatabaseSwitch"));
            Assert.IsFalse(gate.Contains("query.MdiParent"));
        }

        [TestMethod]
        public void V19GM1F102_QueuedUseRevalidatesLiveHostWithoutMdiParent()
        {
            var query = ReadFormSource("QueryForm.cs");
            var dispatch = BetweenMethods(query, "private bool CanDispatchConfirmedMenuDatabaseSwitch()", "private void tmrMother2Child_Tick(");

            Assert.IsTrue(dispatch.Contains("var main = DatabaseSwitchHost;"));
            Assert.IsTrue(dispatch.Contains("CanProcessDatabaseSwitch && !AppConfigHelper.IsNotCommitYet"));
            Assert.IsTrue(dispatch.Contains("main != null && main.OwnsDatabaseSwitchEditor(this) && main.CanProcessDatabaseSwitchRequest()"));
            Assert.IsFalse(dispatch.Contains("MdiParent"));
        }

        //M1-B2: direct editor USE only. No WinForms instance, live connection or SQL execution.
        private static System.Reflection.MethodInfo GetEditorDatabaseSwitchPolicyMethod(string name, params Type[] signature)
        {
            var type = typeof(JasonQuery.UI.Forms.QueryForm).Assembly.GetType("JasonQuery.Core.Database.Execution.EditorDatabaseSwitchPolicy", false);

            Assert.IsNotNull(type, "V19-M1-B2 EXPECT RED: missing EditorDatabaseSwitchPolicy.");

            var method = type.GetMethod(name, System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static, null, signature, null);

            Assert.IsNotNull(method, "V19-M1-B2 EXPECT RED: missing " + name);
            return method;
        }

        [TestMethod]
        [DataRow(DataSourceType.SqlServer, "USE OtherDatabase;", false, "StandaloneUse")]
        [DataRow(DataSourceType.MySql, "USE OtherDatabase;", false, "StandaloneUse")]
        [DataRow(DataSourceType.SqlServer, "--switch\r\n uSe [Other;Db]; /*end*/", false, "StandaloneUse")]
        [DataRow(DataSourceType.MySql, "#switch\n uSe `Other;Db`; /*end*/", false, "StandaloneUse")]
        [DataRow(DataSourceType.SqlServer, "USE [OtherDatabase];", true, "RejectPending")]
        [DataRow(DataSourceType.MySql, "USE `OtherDatabase`;", true, "RejectPending")]
        [DataRow(DataSourceType.SqlServer, "UPDATE dbo.t SET note=100; USE OtherDatabase;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "UPDATE t SET note=100; USE OtherDatabase;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "USE OtherDatabase; UPDATE dbo.t SET note=100;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "USE OtherDatabase; UPDATE t SET note=100;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "SELECT 1; USE OtherDatabase; SELECT 2;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "SELECT 1; USE OtherDatabase; SELECT 2;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "COMMIT; USE OtherDatabase;", true, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "COMMIT; USE OtherDatabase;", true, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "USE DatabaseA; USE DatabaseB;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "USE DatabaseA; USE DatabaseB;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "USE OtherDatabase\r\nGO\r\nSELECT 1;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "USE OtherDatabase\r\nSELECT 1", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "IF 1 = 1 USE OtherDatabase;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "/*! USE OtherDatabase */;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "SELECT 'USE OtherDatabase;' AS note;", true, "OrdinarySql")]
        [DataRow(DataSourceType.MySql, "SELECT 'USE OtherDatabase;' AS note;", true, "OrdinarySql")]
        [DataRow(DataSourceType.SqlServer, "SELECT [USE] FROM dbo.t; -- USE OtherDatabase;", false, "OrdinarySql")]
        [DataRow(DataSourceType.MySql, "SELECT `USE` FROM t; # USE OtherDatabase;", false, "OrdinarySql")]
        [DataRow(DataSourceType.SqlServer, "/* USE OtherDatabase; */ SELECT 1;", true, "OrdinarySql")]
        [DataRow(DataSourceType.MySql, "/* USE OtherDatabase; */ SELECT 1;", true, "OrdinarySql")]
        [DataRow(DataSourceType.MySql, "SELECT * FROM t USE INDEX (ix_t);", true, "OrdinarySql")]
        [DataRow(DataSourceType.SqlServer, "SELECT * FROM dbo.t OPTION (USE HINT('DISABLE_PARAMETER_SNIFFING'));", true, "OrdinarySql")]
        [DataRow(DataSourceType.PostgreSql, "SELECT 'USE OtherDatabase';", true, "OrdinarySql")]
        [DataRow(DataSourceType.Oracle, "SELECT 'USE OtherDatabase' FROM dual", true, "OrdinarySql")]
        [DataRow(DataSourceType.SqlServer, "SELECT @use;", true, "OrdinarySql")]
        [DataRow(DataSourceType.MySql, "SELECT @use;", true, "OrdinarySql")]
        [DataRow(DataSourceType.SqlServer, "/* outer /* USE db; */ outer */ SELECT 1;", false, "OrdinarySql")]
        [DataRow(DataSourceType.MySql, "/*!50000 USE OtherDatabase */;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "USE OtherDatabase /*!50000 SELECT 1 */;", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "-- Switch database\r\nUSE `db-name`", false, "StandaloneUse")]
        [DataRow(DataSourceType.SqlServer, "USE OtherDatabase /* unclosed", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.SqlServer, "USE [Other]]", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "SELECT 'a\\'; USE OtherDatabase; # '", false, "RejectMixedBatch")]
        [DataRow(DataSourceType.MySql, "SELECT * FROM t USE KEY FOR ORDER BY (ix_t);", true, "OrdinarySql")]
        public void V19GM1B201_EditorUseClassifiesWholeResolvedScript(DataSourceType provider, string sql, bool pending, string expected)
        {
            var evaluate = GetEditorDatabaseSwitchPolicyMethod("Evaluate", typeof(DataSourceType), typeof(string), typeof(bool));
            var actual = evaluate.Invoke(null, new object[] { provider, sql, pending });

            Assert.IsNotNull(actual);
            Assert.AreEqual(expected, actual.ToString(), provider + ": " + sql);
        }

        [TestMethod]
        [DataRow(DataSourceType.SqlServer, "USE [OtherDatabase];", false, true, false)]
        [DataRow(DataSourceType.MySql, "USE `OtherDatabase`;", false, true, false)]
        [DataRow(DataSourceType.SqlServer, "USE [OtherDatabase];", true, true, true)]
        [DataRow(DataSourceType.MySql, "USE `OtherDatabase`;", true, true, true)]
        [DataRow(DataSourceType.SqlServer, "UPDATE dbo.t SET note=1; USE OtherDatabase;", false, true, true)]
        [DataRow(DataSourceType.MySql, "SELECT 1; USE OtherDatabase;", false, false, true)]
        [DataRow(DataSourceType.SqlServer, "USE OtherDatabase;", false, false, true)]
        [DataRow(DataSourceType.MySql, "USE OtherDatabase;", false, false, true)]
        [DataRow(DataSourceType.SqlServer, "SELECT 'USE OtherDatabase';", true, false, false)]
        [DataRow(DataSourceType.MySql, "SELECT * FROM t USE INDEX (ix_t);", true, false, false)]
        public void V19GM1B202_ReaderGuardRejectsBeforeCommandAndDoesNotTreatIdleTransactionAsPending(DataSourceType provider, string sql, bool pending, bool isNonQuery, bool shouldReject)
        {
            var guard = GetEditorDatabaseSwitchPolicyMethod("EnsureAllowed", typeof(DataSourceType), typeof(string), typeof(bool), typeof(bool));
            Exception rejection = null;

            try
            {
                guard.Invoke(null, new object[] { provider, sql, pending, isNonQuery });
            }
            catch (System.Reflection.TargetInvocationException ex)
            {
                rejection = ex.InnerException;
            }

            if (shouldReject)
            {
                Assert.IsInstanceOfType(rejection, typeof(InvalidOperationException), "The Reader guard must reject this SQL before a command executes.");
                return;
            }

            Assert.IsNull(rejection, "Ordinary SQL and idle standalone USE must not be rejected.");
        }

        [TestMethod]
        public void V19GM1B203_QueryFormChecksResolvedSqlBeforeRoutingAndReaderDispatch()
        {
            var query = ReadFormSource("QueryForm.cs");
            var execution = BetweenMethods(query, "private void ExecuteQuery(string sql =", "private void btnCancelQuery_Click(");
            var guard = Regex.Match(execution, @"if\s*\(\s*!TryAuthorizeEditorDatabaseSwitch\(runContext\.QueryText\)\s*\)\s*\{\s*return;\s*\}");
            var resolved = execution.IndexOf("CreateQueryExecutionPipelineRunContext(executionContext)", StringComparison.Ordinal);
            var route = execution.IndexOf("AnalyzeQueryExecutionPipelineRunKind(runContext)", StringComparison.Ordinal);
            var busy = execution.IndexOf("ApplyQueryExecutionTimerBusyState()", StringComparison.Ordinal);
            var reader = execution.IndexOf("TryPrepareQueryExecutionReader()", StringComparison.Ordinal);
            var thread = execution.IndexOf("StartQueryExecutionThread(", StringComparison.Ordinal);

            Assert.IsTrue(guard.Success && resolved >= 0 && guard.Index > resolved && route > guard.Index && busy > route && reader > busy && thread > reader, "V19-M1-B2: reject the entire resolved script before classification, busy state, Reader setup or thread start.");

            var kind = ReadFormSource("QueryForm.QueryExecutionKind.cs");

            Assert.IsTrue(kind.Contains("EditorDatabaseSwitchPolicy.Evaluate(") && kind.Contains("AppConfigHelper.IsNotCommitYet"), "The UI guard must use the shared policy and current pending state.");
        }

        [TestMethod]
        [DataRow(DataSourceType.SqlServer, "-- switch\r\nUSE [Other;Db];", "USE [Other;Db]")]
        [DataRow(DataSourceType.SqlServer, "USE [Other]]Db];", "USE [Other]]Db]")]
        [DataRow(DataSourceType.MySql, "# switch\nUSE `Other;Db`;", "USE `Other;Db`")]
        [DataRow(DataSourceType.MySql, "USE `Other``Db`;", "USE `Other``Db`")]
        public void V19GM1C205_StandaloneUsePreservesRawDatabaseToken(DataSourceType provider, string sql, string expected)
        {
            var method = GetEditorDatabaseSwitchPolicyMethod("GetStandaloneUseSql", typeof(DataSourceType), typeof(string));

            Assert.AreEqual(expected, method.Invoke(null, new object[] { provider, sql }));
        }

        private static string ReadEditorUseReaderSource(string fileName)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "Database", "Providers", "Readers", fileName);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail(fileName + " not found.");
            return string.Empty;
        }

        [TestMethod]
        [DataRow("SqlServerReader.cs", "SqlServer")]
        [DataRow("MySqlReader.cs", "MySql")]
        public void V19GM1B204_AllEditorReaderRoutesCheckWholeSqlBeforeFirstStatement(string fileName, string provider)
        {
            var source = ReadEditorUseReaderSource(fileName);

            foreach (var method in new[] { "ExecuteQueryPaged", "ExecuteQuery", "ExecuteNonQuery" })
            {
                var start = source.IndexOf("public void " + method + "(object sqlQuery)", StringComparison.Ordinal);

                Assert.IsTrue(start >= 0, "Missing Reader entry: " + method);

                var split = source.IndexOf("using (var script = new ", start, StringComparison.Ordinal);

                Assert.IsTrue(split > start, "Missing existing script splitter: " + method);

                var prefix = source.Substring(start, split - start);
                var decoded = prefix.IndexOf("sql = parts[3]", StringComparison.Ordinal);
                var guardPattern = @"EditorDatabaseSwitchPolicy\.EnsureAllowed\s*\(\s*DataSourceType\." + provider + @"\s*,\s*sql\s*,\s*AppConfigHelper\.IsNotCommitYet\s*,\s*" + (method == "ExecuteNonQuery" ? "true" : "false") + @"\s*\)\s*;";
                var guard = Regex.Match(prefix, guardPattern);

                Assert.IsTrue(decoded >= 0 && guard.Success && guard.Index > decoded, fileName + ": " + method + " must validate the full decoded SQL before splitting or executing it.");
            }
        }

        //V19-M1-G-F2: pre-dispatch READ_ONLY rejection must not weaken V02's post-dispatch unknown-outcome protection. These are source wiring guards;
        //the actual provider, transaction state and button behavior require VM tests.
        [TestMethod]
        public void V19GM1F201_ReadOnlyPreflightUsesVerifiedBrowserConnection()
        {
            var reader = ReadEditorUseReaderSource("SqlServerReader.cs");
            var guard = BetweenMethods(reader, "internal bool TryVerifyBrowserDatabaseWritable(", "internal int ExecuteBrowserDmlOnVerifiedConnection(");

            Assert.IsTrue(guard.Contains("DATABASEPROPERTYEX(DB_NAME(), 'Updateability')"), "F2: inspect the current database, not a cached name.");
            Assert.IsTrue(guard.Contains("QueryBrowserTargetOnVerifiedConnection(") && guard.Contains("expectedConnectionId"), "F2: reuse the captured connection/transaction verification path.");
            Assert.IsTrue(guard.Contains("\"READ_WRITE\"") && guard.Contains("\"READ_ONLY\""), "F2: distinguish verified writability from read-only or unverifiable status.");
            Assert.IsFalse(guard.Contains("EnsureConnectionOpen(") || guard.Contains("BeginTransaction(") || guard.Contains(".Commit(") || guard.Contains(".Rollback("), "F2: the probe must not acquire another session or decide the user's transaction.");
        }

        [TestMethod]
        public void V19GM1F202_ApplyRejectsReadOnlyBeforeSavepointOrDml()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var apply = BetweenMethods(source, "private void ApplyEdit()", "private bool ShouldCreateApplyEditSavePoint(");
            var guard = Regex.Match(apply, @"if\s*\(\s*isSqlServer\s*&&\s*!sqlServerReader\.TryVerifyBrowserDatabaseWritable\(\s*sqlServerConnectionId\s*,\s*out var \w+\s*\)\s*\)\s*\{[^{}]*\breturn;\s*\}", RegexOptions.Singleline);
            var target = apply.IndexOf("if (parts.Length == 0 || (isSqlServer && !IsCapturedSqlServerTargetCurrent()))", StringComparison.Ordinal);
            var savepoint = apply.IndexOf("var shouldCreateSavePoint =", StringComparison.Ordinal);
            var dml = apply.IndexOf("sqlServerReader.ExecuteBrowserDmlOnVerifiedConnection(", StringComparison.Ordinal);

            Assert.IsTrue(guard.Success && target >= 0 && guard.Index > target && savepoint > guard.Index + guard.Length && dml > savepoint, "F2: refuse the whole Apply before Savepoint or the first DML; preserve staged changes.");
        }

        [TestMethod]
        public void V19GM1F203_DirectBinaryWriteUsesTheSameReadOnlyPreflight()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.Binary.cs");
            var binary = BetweenMethods(source, "private CellEditorBinaryUpdateResult ExecuteCellEditorBinaryUpdate(", "private int ExecuteBinaryFileUpdate(");
            var guard = Regex.Match(binary, @"if\s*\(\s*isSqlServer\s*&&\s*!sqlServerReader\.TryVerifyBrowserDatabaseWritable\(\s*sqlServerConnectionId\s*,\s*out var \w+\s*\)\s*\)\s*\{[^{}]*return CellEditorBinaryUpdateResult\.Failed\([^;]+\);\s*\}", RegexOptions.Singleline);
            var receipt = binary.IndexOf("!IsSqlServerBrowserLoadedEditTarget(sqlServerTargetName, sqlServerConnectionId)", StringComparison.Ordinal);
            var write = binary.IndexOf("var affectedRows = ExecuteBinaryFileUpdate(", StringComparison.Ordinal);

            Assert.IsTrue(guard.Success && receipt >= 0 && guard.Index > receipt && write > guard.Index + guard.Length, "F2: direct Binary UPDATE must reject before dispatch, on the verified receipt.");
        }

        [TestMethod]
        public void V19GM1F204_ApplyAndCancelLockBeforeNotificationAndErrorDialog()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var apply = BetweenMethods(source, "private void ApplyEdit()", "private bool ShouldCreateApplyEditSavePoint(");
            var decision = apply.IndexOf("if (!isSqlServer || sqlServerMayHaveExecuted)", StringComparison.Ordinal);

            Assert.IsTrue(decision >= 0);

            var locked = apply.IndexOf("LockTableApplyUntilTransactionCompletion();", decision, StringComparison.Ordinal);
            var notify = apply.IndexOf("NotifyMainFormTransactionStateChanged();", decision, StringComparison.Ordinal);
            var dialog = apply.IndexOf("MessageBox.Show(", decision, StringComparison.Ordinal);

            Assert.IsTrue(locked > decision && notify > locked && dialog > notify, "F2: lock both Apply and Cancel before publishing state or showing the DML error dialog.");

            var restore = apply.IndexOf("if (IsSqlServerBrowserExecutionOutcomeUnknown(rollbackPointResult))", StringComparison.Ordinal);

            Assert.IsTrue(restore >= 0);

            var restoreLock = apply.IndexOf("LockTableApplyUntilTransactionCompletion();", restore, StringComparison.Ordinal);
            var restoreNotify = apply.IndexOf("NotifyMainFormTransactionStateChanged();", restore, StringComparison.Ordinal);

            Assert.IsTrue(restoreLock > restore && restoreNotify > restoreLock, "F2: a late unknown savepoint restoration must also set the lock before notification.");

            var helper = BetweenMethods(source, "private void LockTableApplyUntilTransactionCompletion()", "private bool ShouldCreateApplyEditSavePoint(");

            Assert.IsTrue(helper.Contains("_tableApplyLocked = true;") && helper.Contains("_tableApplyRequiresReload = true;") && helper.Contains("SetApplyCancelButtonsEnabled(false);"), "F2: use one coherent Apply/Cancel lock transition.");
        }

        [TestMethod]
        public void V19GM1F205_PostDispatchUncertaintyAndEarlierSuccessfulDmlStayProtected()
        {
            var reader = ReadEditorUseReaderSource("SqlServerReader.cs");
            var dml = BetweenMethods(reader, "private int ExecuteCapturedBrowserDml(", "internal string SaveBrowserPointOnVerifiedConnection(");
            var dispatched = dml.IndexOf("dispatched = true;", StringComparison.Ordinal);
            var execute = dml.IndexOf("command.ExecuteNonQuery()", StringComparison.Ordinal);
            var failure = dml.IndexOf("catch (Exception ex)", StringComparison.Ordinal);

            Assert.IsTrue(dispatched >= 0 && execute > dispatched && failure > execute);
            Assert.IsTrue(dml.Substring(failure).Contains("InvalidateVerifiedBrowserReceipt(expectedConnectionId, connection, transaction);") && dml.Substring(failure).Contains("BrowserOutcomeUnknown"), "F2: a post-dispatch exception must not be treated as proof of a harmless failure.");

            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var apply = BetweenMethods(source, "private void ApplyEdit()", "private bool ShouldCreateApplyEditSavePoint(");

            Assert.IsTrue(apply.Contains("string.IsNullOrEmpty(errorMessage) || affectedRows > 0 || IsSqlServerBrowserExecutionOutcomeUnknown(errorMessage)"));
            Assert.AreEqual(1, Regex.Matches(apply, @"sqlServerMayHaveExecuted\s*=\s*false\s*;").Count, "F2: do not forget an earlier successful or possibly executed DML when a later statement fails.");
            Assert.IsFalse(Regex.IsMatch(apply, @"AppConfigHelper\.IsNotCommitYet\s*=\s*false"), "F2: failed Apply must not clear the user's pending transaction.");
        }

        //V19-M1-G-F2-D: UI preflight must not replace F2-C last-mile protection.
        //Source guards only; C1 edit events and provider outcomes require VM GUI tests.
        [TestMethod]
        public void V19GM1F206_InlineEditRejectsBeforeChangingEditState()
        {
            var source = ReadFormSource("SchemaBrowserForm.cs");
            var edit = BetweenMethods(source, "private void c1GridData_BeforeColEdit(", "private bool ShouldUseExternalCellDialog(");
            var filter = edit.IndexOf("if (_isDataGridFilterBarEditing)", StringComparison.Ordinal);
            var external = edit.IndexOf("if (ShouldUseExternalCellDialog(", StringComparison.Ordinal);
            var guard = Regex.Match(edit, @"if\s*\(\s*!TryAuthorizeBrowserDataEdit\(\)\s*\)\s*\{[^{}]*e\.Cancel\s*=\s*true;[^{}]*return;\s*\}", RegexOptions.Singleline);
            var begin = edit.IndexOf("_editingRowIndex = row;", StringComparison.Ordinal);

            Assert.IsTrue(filter >= 0 && external > filter && guard.Success && guard.Index > external && begin > guard.Index + guard.Length, "F2-D: preserve filter and external-dialog routing; reject before any inline edit state or marker changes.");
        }

        [TestMethod]
        public void V19GM1F207_ProgrammaticEditDoesNotRestoreCancelledEditState()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var edit = BetweenMethods(source, "private void EditCell()", "private void btnEditCellWithEditForm_Click(");
            var request = edit.IndexOf("c1GridData.EditActive = true;", StringComparison.Ordinal);
            var state = edit.IndexOf("_isInEditMode = true;", StringComparison.Ordinal);
            var guard = Regex.Match(edit, @"if\s*\(\s*!c1GridData\.EditActive\s*\)\s*\{[^{}]*return;\s*\}", RegexOptions.Singleline);

            Assert.IsTrue(request >= 0 && guard.Success && guard.Index > request && state > guard.Index + guard.Length, "F2-D: a cancelled BeforeColEdit must not leave the toolbar disabled or create a false editing state.");
        }

        [TestMethod]
        public void V19GM1F208_RowAndNullMutationsCheckWriteabilityBeforeChanges()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var insert = ReadFormSource("SchemaBrowserForm.TableEdit.NewRow.cs");

            var bodies = new[]
            {
                BetweenMethods(source, "private void SetToNull()", "private void btnDuplicateCurrentRow_Click("),
                BetweenMethods(source, "private void DuplicateCurrentRow()", "private DataRow DuplicateDataRow("),
                BetweenMethods(source, "private void DeleteCurrentRow()", "private void RefreshDataGridBindingAfterRowRemoved("),
                BetweenMethods(insert, "private void InsertNewRow()", "private DataRow NewRow_Oracle()")
            };

            var mutations = new[] { "currentRow[columnName] =", "DuplicateDataRow(rowId)", "_dtTableData.Rows.Remove(currentRow)", "_dtTableData.Rows.InsertAt(" };

            for (var i = 0; i < bodies.Length; i++)
            {
                var guard = Regex.Match(bodies[i], @"if\s*\(\s*!TryAuthorizeBrowserDataEdit\(\)\s*\)\s*\{[^{}]*return;\s*\}", RegexOptions.Singleline);
                var mutation = bodies[i].IndexOf(mutations[i], StringComparison.Ordinal);

                Assert.IsTrue(guard.Success && mutation > guard.Index + guard.Length, "F2-D: reject before local mutation: " + mutations[i]);
            }
        }

        [TestMethod]
        public void V19GM1F209_ExternalEditorChecksOnlyActualWriteIntent()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var route = BetweenMethods(source, "private bool CheckEditCellWithEditForm(", "private bool IsShortDirectEditDataType(");
            var open = route.IndexOf("if (shouldOpenForm)", route.IndexOf("if (canOpenEditor)", StringComparison.Ordinal), StringComparison.Ordinal);
            var editor = route.IndexOf("CellEditor(c1GridData);", StringComparison.Ordinal);
            var viewer = route.IndexOf("CellViewer(c1GridData);", StringComparison.Ordinal);
            var guard = route.IndexOf("TryAuthorizeBrowserDataEdit()", StringComparison.Ordinal);

            Assert.IsTrue(open >= 0 && guard > open && editor > guard && viewer > editor, "F2-D: check actual editor opening, not a toolbar availability query or the existing read-only Viewer route.");
        }

        [TestMethod]
        public void V19GM1F210_WriteabilitySnapshotFollowsLoadedReceiptAndLiveEditVerification()
        {
            var data = ReadFormSource("SchemaBrowserForm.TableDataQuery.cs");
            var invalidate = BetweenMethods(data, "private void InvalidateSqlServerBrowserLoadedTarget()", "private bool IsSqlServerBrowserConnectionCurrent(");
            var display = ReadFormSource("SchemaBrowserForm.DisplayInfo.SqlServer.cs");
            var publish = display.IndexOf("_sqlServerLoadedTargetObjectId = selection.ObjectId;", StringComparison.Ordinal);
            var refresh = display.IndexOf("RefreshBrowserWriteabilitySnapshot();", StringComparison.Ordinal);

            Assert.IsTrue(publish >= 0 && refresh > publish && invalidate.Contains("ClearBrowserWriteabilitySnapshot();"), "F2-D: publish advisory status only after the loaded target is verified; revoke it with the receipt.");

            var guard = BetweenMethods(data, "private bool TryAuthorizeBrowserDataEdit()", "private void ClearBrowserWriteabilitySnapshot()");

            Assert.IsTrue(guard.Contains("TryVerifyBrowserDatabaseWritable(") && guard.Contains("_sqlServerLoadedTargetConnectionId") && guard.Contains("IsSqlServerBrowserLoadedEditTarget("), "F2-D: check the live loaded edit target and use the existing verified-connection probe before edit.");
            Assert.IsFalse(guard.Contains("CancelPendingTableEditChanges(") || guard.Contains("MarkTransactionAsCompleted(") || guard.Contains(".Commit(") || guard.Contains(".Rollback("), "F2-D: rejection must preserve earlier local edits and transaction state.");
        }

        [TestMethod]
        public void V19GM1F211_ToolbarWriteAvailabilityDoesNotDisableRecoveryOrReadAccess()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.ButtonStatus.cs");
            var cell = BetweenMethods(source, "private void UpdateDataCellEditCommandStatus(int row, int col)", "private bool CanUpdateDataCellEditCommandStatus(");
            var table = BetweenMethods(source, "private void CheckButtonsStatus()", "private void UpdatePendingTableEditCommandStatus()");

            Assert.IsTrue(cell.Contains("ApplyBrowserWriteCommandAvailability();") && table.Contains("ApplyBrowserWriteCommandAvailability();"), "F2-D: cover cell navigation, table refresh and the empty-grid path.");

            var helper = BetweenMethods(source, "private void ApplyBrowserWriteCommandAvailability()", "private void UpdatePendingTableEditCommandStatus()");

            foreach (var button in new[] { "btnInsertNewRowData", "btnDuplicateCurrentRowData", "btnDeleteCurrentRowData", "btnSetNullData", "btnEditCellData", "btnEditCellWithEditFormData" })
            {
                Assert.IsTrue(helper.Contains(button + ".Enabled"), "F2-D: evaluate write command " + button);
            }

            Assert.IsFalse(helper.Contains("AllowUpdate = false") || helper.Contains(".Locked = true") || helper.Contains("btnCancelEdit") || helper.Contains("btnCommit") || helper.Contains("btnRollback") || helper.Contains("btnCopy") || helper.Contains("btnExport") || helper.Contains("TryVerifyBrowserDatabaseWritable("), "F2-D: advisory toolbar state must not block inline warning, recovery, read operations, or query on every navigation.");
        }

        [TestMethod]
        public void V19GM1F212_ExistingFilterViewerAndLastMileProtectionRemainAvailable()
        {
            var form = ReadFormSource("SchemaBrowserForm.cs");
            var inline = BetweenMethods(form, "private void c1GridData_BeforeColEdit(", "private bool ShouldUseExternalCellDialog(");

            Assert.IsTrue(inline.Contains("if (_isDataGridFilterBarEditing)"));

            var edit = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var route = BetweenMethods(edit, "private bool CheckEditCellWithEditForm(", "private bool IsShortDirectEditDataType(");

            Assert.IsTrue(route.Contains("CellViewer(c1GridData);"));
            Assert.IsTrue(edit.Contains("TryVerifyBrowserDatabaseWritable(sqlServerConnectionId, out var writableError)"));
            Assert.IsTrue(ReadFormSource("SchemaBrowserForm.TableEdit.Binary.cs").Contains("TryVerifyBrowserDatabaseWritable(sqlServerConnectionId, out var writableError)"));
        }

        [TestMethod]
        public void V19GM1F213_ProgrammaticEditAuthorizesBeforeActivatingGridEditor()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var edit = BetweenMethods(source, "private void EditCell()", "private void btnEditCellWithEditForm_Click(");
            var viewer = edit.IndexOf("CellViewer(c1GridData);", StringComparison.Ordinal);
            var guard = Regex.Match(edit, @"if\s*\(\s*!TryAuthorizeBrowserDataEdit\(\)\s*\)\s*\{\s*return;\s*\}", RegexOptions.Singleline);
            var request = edit.IndexOf("c1GridData.EditActive = true;", StringComparison.Ordinal);

            Assert.IsTrue
            (
                viewer >= 0
                && guard.Success
                && guard.Index > viewer
                && request > guard.Index + guard.Length,
                "F2-D3: authorize programmatic editing before activating the grid editor while preserving the Viewer route."
            );
        }

        [TestMethod]
        public void V19GM1F302_AllBrowserEditsAndUnresolvedApplyStatesBlockDatabaseSwitch()
        {
            var browser = ReadFormSource("SchemaBrowserForm.cs");
            var readiness = BetweenMethods(browser, "internal bool CanProcessDatabaseSwitch", "private Dictionary<string, C1TrueDBGrid> _gridMap");

            Assert.IsTrue(readiness.Contains("_isFormLoadFinished") && readiness.Contains("!_isRefreshingTableData"));
            Assert.IsTrue(readiness.Contains("!_isInEditMode") && readiness.Contains("!IsDisposed") && readiness.Contains("!Disposing") && readiness.Contains("!InvokeRequired"));
            Assert.IsTrue(readiness.Contains("!HasTableLocalEditsToPreserve()"), "F3: do not discard unapplied edits.");
            Assert.IsTrue(readiness.Contains("!_tableAppliedEditsAwaitingCompletion"));
            Assert.IsTrue(readiness.Contains("!_tableApplyLocked") && readiness.Contains("!_tableApplyRequiresReload"));

            var lazy = ReadFormSource("SchemaBrowserForm.LazyLoading.cs");
            var local = BetweenMethods(lazy, "private bool HasTableLocalEditsToPreserve()", "private void MarkBrowserDataPossiblyStale(");

            Assert.IsTrue(local.Contains("c1GridData.EditActive") && local.Contains("_tableLocalEditsObserved") && local.Contains("HasPendingTableEditChanges()"));

            var main = ReadMainForm();
            var gate = BetweenMethods(main, "internal bool CanProcessDatabaseSwitchRequest()", "private bool TryConfirmPendingTransactionBeforeDatabaseSwitch()");

            Assert.IsTrue(Regex.IsMatch(gate, @"if\s*\([^{}]*AppConfigHelper\.IsNotCommitYet[^{}]*\)\s*\{\s*return false;\s*\}", RegexOptions.Singleline), "F3: recheck pending in the shared readiness gate.");
            Assert.IsTrue(gate.Contains("pages.All(") && gate.Contains("browser.CanProcessDatabaseSwitch"), "F3: every Browser must be ready, including inactive tabs.");
        }

        [TestMethod]
        public void V19GM1F303_StandaloneEditorUseRequiresLiveHostAndAllBrowserReadiness()
        {
            var kind = ReadFormSource("QueryForm.QueryExecutionKind.cs");
            var start = kind.IndexOf("private bool TryAuthorizeEditorDatabaseSwitch(string sql)", StringComparison.Ordinal);

            Assert.IsTrue(start >= 0);

            var ordinary = Regex.Match(kind.Substring(start), @"if\s*\(\s*decision\s*==\s*EditorDatabaseSwitchDecision\.OrdinarySql\s*\)\s*\{\s*return true;\s*\}");
            var standalone = Regex.Match(kind.Substring(start), @"if\s*\(\s*decision\s*==\s*EditorDatabaseSwitchDecision\.StandaloneUse\s*\)\s*\{");

            Assert.IsTrue(ordinary.Success && standalone.Success && standalone.Index > ordinary.Index, "F3: ordinary SQL must not inherit database switch restrictions.");

            var branch = kind.Substring(start + standalone.Index);
            var pending = branch.IndexOf("var pending = decision == EditorDatabaseSwitchDecision.RejectPending;", StringComparison.Ordinal);

            Assert.IsTrue(pending > 0);

            branch = branch.Substring(0, pending);

            Assert.IsTrue(branch.Contains("DatabaseSwitchHost") && branch.Contains("main.OwnsDatabaseSwitchEditor(this)") && branch.Contains("main.CanProcessDatabaseSwitchRequest()"));
            Assert.IsTrue(Regex.IsMatch(branch, @"if\s*\(\s*main\s*!=\s*null\s*&&\s*main\.OwnsDatabaseSwitchEditor\(this\)\s*&&\s*main\.CanProcessDatabaseSwitchRequest\(\)\s*\)\s*\{\s*return true;\s*\}"), "F3: authorize only a live host with all tabs ready.");
            Assert.IsTrue(branch.Contains("MessageBox.Show(") && branch.Contains("return false;"));
        }

        [TestMethod]
        public void V19GM1F304_BrowserResetStartsOnlyAtConfirmedDatabasePublication()
        {
            var main = ReadMainForm();
            var ack = BetweenMethods(main, "else if (newValue.StartsWith(\"UpdateDatabaseInfo`\"", "else if (newValue.StartsWith(\"UpdateRecentFiles`\"");
            var pg = BetweenMethods(main, "private void SwitchDatabase_PostgreSql(", "private void LoadSqlServerDatabase(");
            var sql = BetweenMethods(main, "private void SwitchDatabase_SqlServer(", "private void LoadMySqlDatabase(");
            var mysql = BetweenMethods(main, "private void SwitchDatabase_MySql(", "private void mnuBlobViewer_Click(");
            var begin = BetweenMethods(main, "private void BeginSharedSchemaDatabaseSwitch(", "private void CompleteSharedSchemaDatabaseSwitch(");

            var ackPublish = ack.IndexOf("DatabaseSqlExecutor.DatabaseName = info;", StringComparison.Ordinal);
            var ackReset = ack.IndexOf("ResetSchemaBrowsersAfterDatabaseSwitch(", StringComparison.Ordinal);
            var ackBegin = ack.IndexOf("BeginSharedSchemaDatabaseSwitch(", StringComparison.Ordinal);

            Assert.IsTrue(ackPublish >= 0 && ackReset > ackPublish && ackBegin > ackReset, "F3-B2: reset after acknowledged USE identity, before metadata loading.");

            var verify = pg.IndexOf("reader.CurrentOpenDatabaseName", StringComparison.Ordinal);
            var publish = pg.IndexOf("DatabaseSqlExecutor.DatabaseName = tag;", StringComparison.Ordinal);
            var reset = pg.IndexOf("ResetSchemaBrowsersAfterDatabaseSwitch(", StringComparison.Ordinal);
            var load = pg.IndexOf("DatabaseSqlExecutor.UpdateSchemaData_PostgreSql(", StringComparison.Ordinal);

            Assert.IsTrue(verify >= 0 && publish > verify && reset > publish && load > reset, "F3-B2: PostgreSQL reset requires successful verified connection publication, before loading metadata.");
            Assert.IsFalse(sql.Contains("ResetSchemaBrowsersAfterDatabaseSwitch(") || mysql.Contains("ResetSchemaBrowsersAfterDatabaseSwitch(") || begin.Contains("ResetSchemaBrowsersAfterDatabaseSwitch("), "F3-B2: menu dispatch and Begin are not success receipts.");
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void V19GM1F305_ResetClearsOldBrowserAuthorityDataAndRestoresBlankSqlPane()
        {
            var display = ReadFormSource("SchemaBrowserForm.DisplaySchemaInfo.cs");
            var reset = BetweenMethods(display, "internal void ResetForDatabaseSwitch(", "private void ClearSchemaObjectDisplayPane()");
            var clear = BetweenMethods(display, "private void ClearSchemaObjectDisplayPane()", "private void ScrollDataGridToLeft()");

            Assert.IsTrue(reset.Contains("_currentSchemaBrowserSelection = null;") && reset.Contains("InitialSchemaBrowserSelection = null;"));

            foreach (var name in new[] { "SchemaNode", "SchemaType", "SchemaName", "SchemaDbo", "ObjectId" })
            {
                Assert.IsTrue(Regex.IsMatch(reset, @"\b" + name + @"\s*=\s*(?:null|string\.Empty);"), "F3-B2: clear old object identity " + name);
            }

            foreach (var name in new[] { "_dtTableData", "_dtOriginalTableData", "_dtRawSchemaTable", "_dtStructuredSchemaTable", "_columnInfoCollector", "_dtSqlServerPrimaryKeyTable", "_dtMySqlPrimaryKeyTable" })
            {
                Assert.IsTrue(Regex.IsMatch(reset, @"\b" + name + @"\s*=\s*null;"), "F3-B2: detach old data baseline " + name);
            }

            foreach (var grid in new[] { "c1GridData", "c1GridStructure", "c1Grid100RowsTop", "c1GridColumns" })
            {
                Assert.IsTrue(reset.Contains(grid + ".DataSource = null;"), "F3-B2: clear old binding " + grid);
            }

            Assert.IsTrue(reset.Contains("InvalidateSqlServerBrowserLoadedTarget();") && reset.Contains("ClearTableEditTrackingState();") && reset.Contains("_schemaBrowserLazyLoadState.Reset(string.Empty);") && reset.Contains("ClearSqlPreviewAfterCancelEdit();"));
            Assert.IsTrue(reset.Contains("ClearSchemaObjectDisplayPane();") && reset.Contains("tabSchemaBrowser.SelectedTab = tabSqlPane;"));
            Assert.IsTrue(clear.Contains("ResetBrowserDataOutdatedUi();") && clear.Contains("editorSqlPane.Text = string.Empty;"));

            foreach (var tab in new[] { "tabTableStructure", "tabView100RowsTop", "tabData", "tabSqlPreview" })
            {
                Assert.IsTrue(clear.Contains(tab + ".TabVisible = false;"));
            }

            Assert.IsFalse(reset.Contains("DisplaySchemaInfo(") || reset.Contains("MessageBox.Show(") || reset.Contains("CancelPendingTableEditChanges(") || reset.Contains("RefreshSchema("), "F3-B2: reset is not a new object selection, cancellation, prompt or provider reload.");
            Assert.IsFalse(reset.Contains("GetSetTableFilter("), "A database switch must not modify the persistent table filter.");
            Assert.IsFalse(reset.Contains("c1GridSchemaBrowser") || reset.Contains("txtSchemaFilter") || reset.Contains("_databaseSwitchTreeBindingPending"), "LRS4B_EXPECT_RED: old Tree is not part of object reset.");
        }

        [TestMethod]
        [TestCategory("LRS4B")]
        public void V19GM1F306_PublishesSharedMetadataOnlyAfterVerifiedMetadataCompletion()
        {
            var main = ReadMainForm();
            var complete = BetweenMethods(main, "private void CompleteSharedSchemaDatabaseSwitch(", "private void ApplyPublishedSharedSchemaMetadataToOtherQueryForms(");
            var gate = complete.IndexOf("if (!ready)", StringComparison.Ordinal);
            var reject = complete.IndexOf("return;", gate >= 0 ? gate : 0, StringComparison.Ordinal);
            var bind = complete.IndexOf("TryBindSharedSchemaExplorerAfterLegacyReload(", StringComparison.Ordinal);

            Assert.IsTrue(complete.Contains("CanPublishCompletedDatabaseSwitch") && gate >= 0 && reject > gate && bind > reject, "Publish only verified metadata in the new logical scope.");
            Assert.IsFalse(Regex.IsMatch(complete, @"DatabaseSqlExecutor\.UpdateSchemaData_|DisplaySchemaInfo\(|RefreshSchema\("), "Do not introduce another provider query or automatic object selection.");
            Assert.IsFalse(complete.Contains("BindPublishedMetadataToSchemaBrowsers(") || complete.Contains("BindPublishedDatabaseSwitchMetadata("), "LRS4B_EXPECT_RED: do not rebind the retired Tree in each Browser.");
        }

        [TestMethod]
        public void V19GM1F307_DelayedTransactionCompletionCannotCrossDatabaseReset()
        {
            var main = ReadMainForm();
            var gate = BetweenMethods(main, "internal bool CanProcessDatabaseSwitchRequest()", "private bool TryConfirmPendingTransactionBeforeDatabaseSwitch()");

            Assert.IsTrue(gate.Contains("HasPendingBrowserTransactionCompletionNotification()"), "F3-B2: do not switch while a live Browser still awaits an earlier transaction completion notification.");

            var lazy = ReadFormSource("SchemaBrowserForm.LazyLoading.cs");
            var complete = BetweenMethods(lazy, "private void HandleBrowserTransactionCompleted()", "private void ReloadBrowserDataWithDeferredWarning()");
            var empty = Regex.Match(complete, @"if\s*\(\s*_currentSchemaBrowserSelection\s*==\s*null\s*\)\s*\{\s*return;\s*\}");
            var stale = complete.IndexOf("if (!_browserDataRefreshRequiredAfterTransaction)", StringComparison.Ordinal);

            Assert.IsTrue(empty.Success && stale > empty.Index && !complete.Contains("ReloadBrowserDataWithDeferredWarning();"), "F3-B2: delayed completion must reject a reset Browser and must not dispatch a read itself.");
            Assert.IsTrue(complete.Contains("SetCommitRollbackButtonsEnabled(AppConfigHelper.IsNotCommitYet);"), "F3-B2: delayed notification must not overwrite newer transaction state.");

            //The actual read now belongs to the guarded queued route, not the delayed mailbox.
            var queue = BetweenMethods(lazy, "internal void QueueTransactionDataReload()", "private void TraceTransactionReload(");
            var capture = queue.IndexOf("var expectedSelection = _currentSchemaBrowserSelection;", StringComparison.Ordinal);
            var post = queue.IndexOf("BeginInvoke(", StringComparison.Ordinal);
            var reject = Regex.Match(queue, @"if\s*\(\s*!_browserDataRefreshRequiredAfterTransaction\s*\|\|\s*!ReferenceEquals\(expectedSelection,\s*_currentSchemaBrowserSelection\)[^{}]*\)");
            var rejectReturn = queue.IndexOf("return;", reject.Success ? reject.Index : 0, StringComparison.Ordinal);
            var liveGate = queue.IndexOf("CanAutomaticallyReloadBrowserData(expectedSelection)", StringComparison.Ordinal);
            var reload = queue.IndexOf("ReloadBrowserDataWithDeferredWarning();", StringComparison.Ordinal);

            Assert.IsTrue(capture >= 0 && post > capture && reject.Success && reject.Index > post && rejectReturn > reject.Index && liveGate > rejectReturn && reload > liveGate, "F3-B2: a queued read must revalidate the captured selection and stale barrier before reloading.");

            var display = ReadFormSource("SchemaBrowserForm.DisplaySchemaInfo.cs");
            var reset = BetweenMethods(display, "internal void ResetForDatabaseSwitch()", "private void ClearSchemaObjectDisplayPane()");

            Assert.IsTrue(reset.Contains("_currentSchemaBrowserSelection = null;") && reset.Contains("_browserDataRefreshRequiredAfterTransaction = false;"), "F3-B2: reset must discard the old selection and invalidate its queued refresh.");
        }

        [TestMethod]
        public void V19GM1F308_ResetOnlyOnChangedDatabaseAndPreservesEveryBrowserTab()
        {
            var main = ReadMainForm();
            var reset = BetweenMethods(main, "private void ResetSchemaBrowsersAfterDatabaseSwitch(string previousDatabase, string currentDatabase)", "private void BeginSharedSchemaDatabaseSwitch(");
            var same = Regex.Match(reset, @"if\s*\(\s*string\.Equals\(previousDatabase,\s*currentDatabase,\s*StringComparison\.Ordinal\)\s*\)\s*\{\s*return;\s*\}");
            var invoke = reset.IndexOf(".ResetForDatabaseSwitch(", StringComparison.Ordinal);

            Assert.IsTrue(same.Success && invoke > same.Index, "F3-B2: a repeated same-database USE must not reset otherwise valid Browser tabs.");
            Assert.IsTrue(reset.Contains("tabControl1.TabPages") && reset.Contains("OfType<SchemaBrowserForm>()") && reset.Contains("foreach"));
            Assert.IsFalse(reset.Contains("SelectedTab") || reset.Contains(".Close(") || reset.Contains("TabPages.Remove") || reset.Contains("MessageBox.Show("), "F3-B2: preserve all Browser tabs, without a reset prompt.");

            var ack = BetweenMethods(main, "else if (newValue.StartsWith(\"UpdateDatabaseInfo`\"", "else if (newValue.StartsWith(\"UpdateRecentFiles`\"");
            var pg = BetweenMethods(main, "private void SwitchDatabase_PostgreSql(", "private void LoadSqlServerDatabase(");

            foreach (var body in new[] { ack, pg })
            {
                var capture = body.IndexOf("var previousDatabase = btnDatabase.Text;", StringComparison.Ordinal);
                var publish = body.IndexOf("btnDatabase.Text =", StringComparison.Ordinal);
                var call = body.IndexOf("ResetSchemaBrowsersAfterDatabaseSwitch(previousDatabase,", StringComparison.Ordinal);

                Assert.IsTrue(capture >= 0 && publish > capture && call > publish, "F3-B2: use previously published identity, not a Reader field already changed to the target.");
            }
        }

        //F4: display-only localization. Runtime logging and provider outcomes require VM qualification.
        [TestMethod]
        public void V19GM1F401_TargetDiagnosticUsesOptInTraceInsteadOfUserMessage()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableDataQuery.cs");
            var target = BetweenMethods(source, "private string SqlServerBrowserTargetUnavailable", "private bool FailSqlServerBrowserTargetVerification(");
            var enabled = target.IndexOf("if (TraceLogger.IsEnabled)", StringComparison.Ordinal);
            var trace = target.IndexOf("TraceLogger.LogStage(", StringComparison.Ordinal);
            var diagnostic = target.IndexOf("V05 diagnostic:", StringComparison.Ordinal);
            var state = target.IndexOf("reader.GetState()", StringComparison.Ordinal);

            Assert.IsTrue(enabled >= 0 && state > enabled && diagnostic > enabled && trace > enabled, "F4: build diagnostic-only state and write it only when Runtime Logs are enabled.");
            Assert.IsTrue(target.Contains("new TraceLogContext") && target.Contains("Message ="));

            var userReturn = target.LastIndexOf("return ", StringComparison.Ordinal);

            Assert.IsTrue(userReturn > trace && !target.Substring(userReturn).Contains("V05 diagnostic:"), "F4: never append engineering flags to the user-facing warning.");
            Assert.IsTrue(target.Contains("LocalizationHelper.GetLanguageString(") && target.Contains("\"BrowserTargetUnavailable\"") && target.Contains("\"BrowserLoadedDataOutdated\""));
        }

        [TestMethod]
        public void V19GM1F402_RawReaderCodesAndOutcomeClassificationRemainIntact()
        {
            var reader = ReadEditorUseReaderSource("SqlServerReader.cs");

            foreach (var code in new[] { "CONNECTION_CHANGED", "TRANSACTION_UNVERIFIED", "PREPARATION_FAILED: ", "EXECUTION_OUTCOME_UNKNOWN: ", "SQL_EMPTY", "SQL_NOT_SINGLE_STATEMENT", "SQL_OPERATION_MISMATCH", "TARGET_QUERY_FAILED: ", "BINARY_REQUEST_INVALID", "SAVEPOINT_NAME_EMPTY" })
            {
                Assert.IsTrue(reader.Contains("\"LRSV02_" + code + "\""), "F4: retain internal Reader code " + code);
            }

            var data = ReadFormSource("SchemaBrowserForm.TableDataQuery.cs");
            var outcome = BetweenMethods(data, "private static bool IsSqlServerBrowserExecutionOutcomeUnknown(", "private bool TryResolveSqlServerBrowserEditTarget(");

            Assert.IsTrue(outcome.Contains("errorMessage.StartsWith(\"LRSV02_EXECUTION_OUTCOME_UNKNOWN:\", StringComparison.Ordinal)"));

            var apply = ReadFormSource("SchemaBrowserForm.TableEdit.cs");

            Assert.IsTrue(apply.Contains("IsSqlServerBrowserExecutionOutcomeUnknown(savePointResult)") && apply.Contains("IsSqlServerBrowserExecutionOutcomeUnknown(errorMessage)") && apply.Contains("IsSqlServerBrowserExecutionOutcomeUnknown(rollbackPointResult)"));

            var binary = ReadFormSource("SchemaBrowserForm.TableEdit.Binary.cs");

            Assert.IsTrue(binary.Contains("IsSqlServerBrowserExecutionOutcomeUnknown(errorMessage)"));
        }

        [TestMethod]
        public void V19GM1F403_ApplyAndSavepointLocalizeOnlyAtDisplayBoundary()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var apply = BetweenMethods(source, "private void ApplyEdit()", "private void LockTableApplyUntilTransactionCompletion()");

            foreach (var value in new[] { "savePointResult", "errorMessageFinal", "rollbackPointResult" })
            {
                Assert.IsTrue(apply.Contains("FormatSqlServerBrowserErrorForDisplay(" + value + ")"), "F4: localize the displayed " + value);
                Assert.IsFalse(Regex.IsMatch(apply, @"\b" + value + @"\s*=\s*FormatSqlServerBrowserErrorForDisplay\("), "F4: do not overwrite raw execution results.");
            }

            Assert.IsTrue(apply.Contains("\"BrowserSavepointRollbackUnverified\""));
            Assert.IsTrue(apply.Contains("UpdateSqlHistory(0, \"Error\", $\"{createSavePoint}\\r\\n{savePointResult}") && apply.Contains("$\"{errorMessage}\\r\\n\\r\\n\"") && apply.Contains("$\"{restoreSavePoint}\\r\\n{rollbackPointResult}\""), "F4: retain raw SQL History inputs.");
        }

        [TestMethod]
        public void V19GM1F404_BinaryDisplayConversionFollowsRawOutcomeAndHistory()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.Binary.cs");
            var binary = BetweenMethods(source, "private CellEditorBinaryUpdateResult ExecuteCellEditorBinaryUpdate(", "private int ExecuteBinaryFileUpdate(");
            var pending = binary.IndexOf("IsSqlServerBrowserExecutionOutcomeUnknown(errorMessage)", StringComparison.Ordinal);
            var success = binary.IndexOf("var success = affectedRows == 1 && string.IsNullOrEmpty(errorMessage);", StringComparison.Ordinal);
            var history = binary.IndexOf("UpdateSqlHistory(affectedRows, success ?", StringComparison.Ordinal);
            var display = binary.IndexOf("var displayError = isSqlServer ? FormatSqlServerBrowserErrorForDisplay(errorMessage) : errorMessage;", StringComparison.Ordinal);
            var rows = binary.IndexOf("if (affectedRows > 1)", StringComparison.Ordinal);
            var result = binary.IndexOf("ErrorMessage = displayError,", StringComparison.Ordinal);

            Assert.IsTrue(pending >= 0 && success > pending && history > success && display > history && rows > display && result > rows, "F4: format only the final presentation result after raw transaction, success and history decisions.");
            Assert.IsTrue(binary.Substring(rows, result - rows).Contains("{displayError}") && binary.Substring(rows, result - rows).Contains("Safety check failed:"), "F4: preserve the existing multi-row safety warning after display conversion.");
            Assert.IsFalse(Regex.IsMatch(binary, @"\berrorMessage\s*=\s*FormatSqlServerBrowserErrorForDisplay\("));
        }

        [TestMethod]
        public void V19GM1F405_OnlyKnownInternalCodesAreMappedAndReadDialogsUseFormatter()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableDataQuery.cs");
            var formatter = BetweenMethods(source, "private string FormatSqlServerBrowserErrorForDisplay(string errorMessage)", "private bool FailSqlServerBrowserTargetVerification(");

            foreach (var code in new[] { "CONNECTION_CHANGED", "TRANSACTION_UNVERIFIED", "SQL_EMPTY", "SQL_NOT_SINGLE_STATEMENT", "SQL_OPERATION_MISMATCH", "BINARY_REQUEST_INVALID", "SAVEPOINT_NAME_EMPTY" })
            {
                Assert.IsTrue(formatter.Contains("string.Equals(errorMessage, \"LRSV02_" + code + "\", StringComparison.Ordinal)"), "F4: exact known-code match " + code);
            }

            foreach (var code in new[] { "PREPARATION_FAILED:", "EXECUTION_OUTCOME_UNKNOWN:", "TARGET_QUERY_FAILED:" })
            {
                Assert.IsTrue(formatter.Contains("errorMessage.StartsWith(\"LRSV02_" + code + "\", StringComparison.Ordinal)"), "F4: exact detail-bearing prefix " + code);
            }

            Assert.IsTrue(formatter.Contains("!IsSqlServer") && formatter.Contains("string.IsNullOrEmpty(errorMessage)") && Regex.IsMatch(formatter, @"return errorMessage;\s*\}\s*$"), "F4: retain native/unrecognized messages.");
            Assert.IsFalse(formatter.Contains("StartsWith(\"LRSV02_\"") || formatter.Contains("errorMessage.Replace("), "F4: no blanket prefix or replacement.");
            Assert.IsTrue(formatter.Contains("\"BrowserExecutionOutcomeUnknown\"") && formatter.Contains("\"BrowserOperationPreparationFailed\""));

            var display = ReadFormSource("SchemaBrowserForm.DisplayInfo.SqlServer.cs");

            Assert.IsTrue(display.Contains("FormatSqlServerBrowserErrorForDisplay(errorMessage)") && display.Contains("FormatSqlServerBrowserErrorForDisplay(viewError)"));
            Assert.IsTrue(ReadFormSource("SchemaBrowserForm.cs").Contains("FormatSqlServerBrowserErrorForDisplay(queryError)"));
        }

        [TestMethod]
        public void V19GM1F406_OutdatedDataConfirmationRetainsDefaultNoAndReceiptGate()
        {
            var source = ReadFormSource("SchemaBrowserForm.TableEdit.cs");
            var confirm = BetweenMethods(source, "if (isSqlServer && _browserDataNeedsReload)", "var isPostgreSql =");

            Assert.IsTrue(confirm.Contains("LocalizationHelper.GetLanguageString(") && confirm.Contains("\"BrowserConfirmApplyOutdatedData\""));
            Assert.IsTrue(confirm.Contains("MessageBoxButtons.YesNo") && confirm.Contains("MessageBoxDefaultButton.Button2"));
            Assert.IsTrue(Regex.IsMatch(confirm, @"if\s*\(\s*answer\s*!=\s*DialogResult\.Yes\s*\|\|\s*!IsCapturedSqlServerReceiptCurrent\(\)\s*\)\s*\{\s*return;\s*\}"));
        }

        //F5: the execution receiver is not the visible MDI tab.
        [TestMethod]
        [DataRow("private void SwitchDatabase_SqlServer(", "private void LoadMySqlDatabase(", "SQLServerSwitchDatabaseFromMainForm")]
        [DataRow("private void SwitchDatabase_MySql(", "private void mnuBlobViewer_Click(", "MySQLSwitchDatabaseFromMainForm")]
        public void V19GM1F501_MenuUseResolvesReceiverWithoutSelectingItsTab(string startAnchor, string endAnchor, string command)
        {
            var body = BetweenMethods(ReadMainForm(), startAnchor, endAnchor);

            Assert.IsTrue(body.Contains("var targetPage = tabControl1.SelectedTab;"));
            Assert.IsTrue(body.Contains("FirstOrDefault(tabPage => tabPage.Control is QueryForm)"));
            Assert.IsTrue(body.Contains("ContainsTabPage(targetPage)") && body.Contains("ReferenceEquals(targetPage.Control, query)"));
            Assert.IsTrue(body.Contains("TryConfirmPendingTransactionBeforeDatabaseSwitch()") && body.Contains("CanProcessDatabaseSwitchRequest()"));
            Assert.IsTrue(body.Contains("originalScope.Equals(DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope())"));
            Assert.IsTrue(body.Contains("var accessibleDescription = query.AccessibleDescription;") && body.Contains(command));
            Assert.IsTrue(body.Contains("BeginSharedSchemaDatabaseSwitch("));

            Assert.IsFalse(Regex.IsMatch(body, @"\btargetPage\s*\.\s*Selected\s*=(?!=)|\btabControl1\s*\.\s*(?:SelectedTab|SelectedIndex)\s*=(?!=)"), "F5: selecting a USE receiver must not select a different MDI tab.");
        }
    }
}
