using JasonQuery.Core.Logging;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Source contracts protect routing and resource ownership. SQL Server behavior and latency are qualified on the VM.
    [TestClass]
    [TestCategory("SDL")]
    [DoNotParallelize]
    public sealed class SqlServerDatabaseListGoldenTests
    {
        private const string Form = "JasonQuery/UI/Forms/ConnectionForm.cs";
        private const string List = "JasonQuery/UI/Forms/ConnectionForm.DatabaseList.SqlServer.cs";
        private const string Connect = "JasonQuery/UI/Forms/ConnectionForm.Connect.cs";
        private const string Grid = "JasonQuery/UI/Forms/ConnectionForm.DbInfoGrid.cs";
        private const string Validation = "JasonQuery/UI/Forms/ConnectionForm.Validation.cs";
        private const string Reader = "JasonQuery/Database/Providers/Readers/SqlServerReader.cs";
        private const string Logger = "JasonQuery/Core/Logging/TraceLogger.cs";

        private static string ReadSource(string path)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, path.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate repository source: " + path);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            return Regex.Replace(Regex.Replace(source, @"(?m)^\s*//[^\r\n]*", string.Empty), @"\s+", string.Empty);
        }

        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var signature = string.Join(@"\s+", declaration.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var start = Regex.Match(source, @"(?m)^(?<indent>[ \t]*)" + signature + @"\s*\(");

            Assert.IsTrue(start.Success, "Missing method: " + declaration);

            var tail = source.Substring(start.Index + start.Length);
            var end = Regex.Match(tail, @"(?m)^" + Regex.Escape(start.Groups["indent"].Value) + @"\}[ \t]*$");

            Assert.IsTrue(end.Success, "Missing end: " + declaration);
            return Compact(source.Substring(start.Index, start.Length + end.Index + end.Length));
        }

        private static void Require(string source, params string[] tokens)
        {
            foreach (var token in tokens)
            {
                Assert.IsTrue(Compact(source).Contains(Compact(token)), "Missing: " + token);
            }
        }

        private static void Reject(string source, params string[] tokens)
        {
            foreach (var token in tokens)
            {
                Assert.IsFalse(Compact(source).Contains(Compact(token)), "Unexpected: " + token);
            }
        }

        private static void RequireInOrder(string source, params string[] tokens)
        {
            var compact = Compact(source);
            var offset = 0;

            foreach (var token in tokens)
            {
                var part = Compact(token);
                var index = compact.IndexOf(part, offset, StringComparison.Ordinal);

                Assert.IsTrue(index >= 0, "Missing or out of order: " + token);

                offset = index + part.Length;
            }
        }

        private static string SqlServerBranch(string source)
        {
            var begin = source.IndexOf("caseDataSourceType.SqlServer:", StringComparison.Ordinal);

            Assert.IsTrue(begin >= 0, "Missing SQL Server branch.");

            var end = source.IndexOf("caseDataSourceType.MySql:", begin, StringComparison.Ordinal);

            Assert.IsTrue(end > begin, "Missing following MySQL branch.");
            return source.Substring(begin, end - begin);
        }

        [TestMethod]
        public void SDL01_ExistingDropDownFocusAndKeyboardSelectionRemain()
        {
            var open = Member(List, "private void cboDatabase_SQLServer_BeforeDropDownOpen");

            RequireInOrder(open, "if(_isComboBoxKeypressForDatabase)", "_isComboBoxKeypressForDatabase = false;", "return;", "UpdateSQLServerDatabaseList();");

            Require(Member(List, "private void cboDatabase_SQLServer_EnterOrFocus"), "UpdateSQLServerDatabaseList();", "c1GridSQLServer_Filter(cboDatabase_SQLServer.Text)");

            RequireInOrder(Member(List, "private void c1GridSQLServer_PasteColumnName"), "cboDatabase_SQLServer.Text = cellText;", "c1GridSQLServer.Visible = false;", "cboDatabase_SQLServer.Focus();");

            Require(Member(List, "private int c1GridSQLServer_Filter"), "dataView.RowFilter = condition;", "StringComparison.OrdinalIgnoreCase", "c1GridSQLServer.DataSource = dtSorted;");
        }

        [TestMethod]
        public void SDL02_ExistingExplicitConnectAndTestRequireChosenDatabaseAndAuthentication()
        {
            var connect = Member(Connect, "private void btnConnect_Click");
            var test = Member(Connect, "private void btnTest_Click");

            RequireInOrder(connect, "CheckData(false, true, true)", "SaveConnectData()", "TraceLogger.SetEnabled(chkLog.Checked)", "ConnectToDatabase();");
            RequireInOrder(test, "CheckData(false, true, true)", "ConnectToDatabase(true);", "finally", "ResetTransientConnectionState();");

            Require(Member(Validation, "private bool CheckData_SqlServer"), "isDatabaseRequired && string.IsNullOrWhiteSpace(cboDatabase_SQLServer.Text)", "!skipPasswordCheck && string.IsNullOrWhiteSpace(txtPassword_SQLServer.Text)");

            var provider = Member(Connect, "private void ConnectToDatabase_SqlServer");

            Require(provider, "UpdateConnectionContextFromForm_SqlServer();", "builder.UserID = txtUserID_SQLServer.Text;", "builder.Password = txtPassword_SQLServer.Text;", "builder.ConnectTimeout = 30;", "DatabaseSqlExecutor.DbConnectionString = builder.ConnectionString;");

            Assert.IsTrue(provider.Contains(Compact("builder.InitialCatalog = cboDatabase_SQLServer.Text;")) || provider.Contains(Compact("builder.InitialCatalog = GetDatabaseNameForConnection(cboDatabase_SQLServer.Text,")), "Connect/Test must still target the selected database.");
        }

        [TestMethod]
        public void SDL03_ExistingManagedTransactionRecoveryAndSqlHistoryRemain()
        {
            var reader = Member(Reader, "public string ConnectTo");

            RequireInOrder(reader, "TransactionRecoveryState.Current.IsRequired", "_conn.Open();", "_transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);", "_f7DdlConnectionId = Guid.NewGuid();");

            var query = Member(Reader, "public DataTable ExecuteQueryToDataTable");

            RequireInOrder(query, "EnsureConnectionOpen();", "_command.CommandTimeout = QueryTimeout;", "_command.ExecuteReader(", "finally", "!string.IsNullOrEmpty(JasonQueryRepository.DbMotherPid)", "JasonQueryRepository.UpdateSqlHistory(");

            Require(query, "\"JQ_SYSTEM\"");
        }

        [TestMethod]
        public void SDL04_ExistingOtherProviderListsAndLoggerControlsRemain()
        {
            var dispatch = Member(Connect, "private string ConnectToDatabase2");

            Require(dispatch, "MyGlobal.PostgreSqlReader.ConnectTo(", "SELECT datname AS Name FROM pg_database", "MyGlobal.MySqlReader.ConnectTo(", "FROM Information_Schema.schemata");
            Require(Member(Connect, "private void ConnectToDatabase_PostgreSql"), "UpdateConnectionContextFromForm_PostgreSql();", "ConnectToDatabase2(isUpdateDatabaseList)");
            Require(Member(Connect, "private void ConnectToDatabase_MySql"), "UpdateConnectionContextFromForm_MySql();", "ConnectToDatabase2(isUpdateDatabaseList)");
            Require(Member(Form, "private void Form_Load"), "chkLog.Checked = TraceLogger.IsEnabled;");
            Require(Member(Logger, "private static void WriteEntryUnsafe"), "catch (Exception ex)", "AppConfigHelper.HasGenerateLogFile = false;");
        }

        [TestMethod]
        public void SDL05_ListUsesOneIndependentValidatedRouteWithoutGlobalReset()
        {
            var update = Member(List, "private void UpdateSQLServerDatabaseList");

            RequireInOrder(update, "ClearSqlServerDatabaseList();", "CheckData(false, false)", "BuildSqlServerDatabaseListConnectionString()", "if (!TryReadSqlServerDatabaseList(", "ShowSqlServerDatabaseListFailure(", "return;", "UpdateComboBox(");

            Reject(update, "ConnectToDatabase_SqlServer(", "ConnectToDatabase2(", "ResetTransientConnectionState(", "UpdateConnectionContextFromForm", "DatabaseSqlExecutor.", "MyGlobal.SqlServerReader", "JasonQueryRepository.");

            Assert.AreEqual(1, Regex.Matches(update, @"TryReadSqlServerDatabaseList\(").Count);
        }

        [TestMethod]
        public void SDL06_DedicatedConnectionStringUsesCurrentCredentialsAndExplicitMaster()
        {
            var builder = Member(List, "private string BuildSqlServerDatabaseListConnectionString");

            Require(builder, "new SqlConnectionStringBuilder", "IntegratedSecurity = false", "UserID = txtUserID_SQLServer.Text", "Password = txtPassword_SQLServer.Text", "DataSource = $\"{txtServer_SQLServer.Text},{txtPort_SQLServer.Text}\"", "InitialCatalog = \"master\"", "ConnectTimeout = 30", "Pooling = chkPooling_SQLServer.Checked", "PersistSecurityInfo = false");
            Require(builder, "return builder.ConnectionString;");

            Reject(builder, "cboDatabase_SQLServer.Text", "DatabaseSqlExecutor.", "MyGlobal.", "JasonQueryRepository.", "GetDatabaseNameForConnection(");
        }

        [TestMethod]
        public void SDL07_MetadataReaderOwnsResourcesAndRespectsRecoveryWithoutTransactions()
        {
            var read = Member(List, "private bool TryReadSqlServerDatabaseList");

            Require(ReadSource(List), "using Devart.Data.SqlServer;");

            RequireInOrder(read, "TransactionRecoveryState.Current.IsRequired", "TransactionRecoveryState.BlockedMessage", "return false;", "using (var connection = new SqlConnection(connectionString))", "connection.Open();", "using (var command = new SqlCommand", "using (var reader = command.ExecuteReader(", ".Load(reader);");
            RequireInOrder(read, "table = null;", "TransactionRecoveryState.Current.IsRequired", ".Load(reader);", "table = candidate;", "return true;");

            Require(read, "catch", "return false;");

            Reject(read, "BeginTransaction(", ".Commit(", ".Rollback(", "command.Transaction", "MyGlobal.SqlServerReader", "ExecuteQueryToDataTable(", "UpdateSqlHistory(", "DatabaseSqlExecutor.", "JasonQueryRepository.", "ConnectToDatabase(", "ChangeDatabase(", "ClearPool(");

            Assert.AreEqual(1, Regex.Matches(read, @"connection\.Open\(\)").Count);
            Assert.AreEqual(1, Regex.Matches(read, @"command\.ExecuteReader\(").Count);
        }

        [TestMethod]
        public void SDL08_CatalogQueryIsSingleFixedReadOnlyStatementWithBoundedTimeout()
        {
            var read = Member(List, "private bool TryReadSqlServerDatabaseList");

            Require(read, "\"SELECT Name FROM master.sys.databases ORDER BY Name\"", "command.CommandTimeout = 30;");

            foreach (var prohibited in new[] { "HAS_DBACCESS(", "state_desc", "database_id", "ExecuteNonQuery(", "ExecuteScalar(", "foreach(", "Task.Run(", "Application.DoEvents(" })
            {
                Reject(read, prohibited);
            }
        }

        [TestMethod]
        public void SDL09_FailureClearsBothViewsAndCredentialChangesInvalidateWithoutQuery()
        {
            var clear = Member(List, "private void ClearSqlServerDatabaseList");

            Require(clear, "_dtDatabaseListInfo_SqlServer = null;", "cboDatabase_SQLServer.Items.Clear();", "c1GridSQLServer.DataSource = null;", "c1GridSQLServer.Visible = false;");

            var update = Member(List, "private void UpdateSQLServerDatabaseList");

            RequireInOrder(update, "var databaseText = cboDatabase_SQLServer.Text;", "var previousCursor = Cursor;", "try", "finally", "cboDatabase_SQLServer.Text = databaseText;", "Cursor = previousCursor;");

            Require(update, "ShowSqlServerDatabaseListFailure(", "catch");

            Assert.IsTrue(Regex.Matches(update, @"ClearSqlServerDatabaseList\(\)").Count >= 2, "Clear any partial publication after failure as well.");

            var init = Member(List, "private void InitializeSqlServerDatabaseListInvalidation");

            Require(init, "txtServer_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;", "txtPort_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;", "txtUserID_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;", "txtPassword_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;");
            Require(Member(Form, "public ConnectionForm"), "InitializeSqlServerDatabaseListInvalidation();");
            Require(Member(Grid, "private void Grid_RowColChange"), "ClearSqlServerDatabaseList();");

            var invalidate = Member(List, "private void InvalidateSqlServerDatabaseList");

            Require(invalidate, "ClearSqlServerDatabaseList();");

            Reject(invalidate, "UpdateSQLServerDatabaseList(", "TryReadSqlServerDatabaseList(");
        }

        [TestMethod]
        public void SDL10_LegacySqlServerListBranchRetiresButExplicitTestStillUsesReader()
        {
            var sqlServer = SqlServerBranch(Member(Connect, "private string ConnectToDatabase2"));

            RequireInOrder(sqlServer, "MyGlobal.SqlServerReader.ConnectTo(DatabaseSqlExecutor.DbConnectionString)", "string.IsNullOrEmpty(result)", "MyGlobal.SqlServerReader.Disconnect()");

            Reject(sqlServer, "isUpdateDatabaseList", "master.sys.databases", "ExecuteQueryToDataTable(", "_dtDatabaseListInfo_SqlServer", "UpdateComboBox(");

            var normal = Member(Connect, "private void ConnectToDatabase_SqlServer");

            Require(normal, "builder.InitialCatalog = cboDatabase_SQLServer.Text;", "TryHandleConnectOrTestMode(", "TraceSqlServerTestProviderWork(");

            Reject(normal, "isUpdateDatabaseList", "BuildSqlServerDatabaseListConnectionString(");
        }

        [TestMethod]
        public void SDL11_PermanentDiagnosticsMeasureListOpenQueryAndTestSeparately()
        {
            var update = Member(List, "private void UpdateSQLServerDatabaseList");
            var read = Member(List, "private bool TryReadSqlServerDatabaseList");
            var provider = Member(Connect, "private void ConnectToDatabase_SqlServer");

            Require(update, "TraceLogger.RunSqlServerPreConnectOperation(chkLog.Checked && !IsViewMode,", "Stopwatch.StartNew()", "\"DatabaseList\"", "\"ValidationRejected\"", "\"Succeeded\"");
            Require(read, "Stopwatch.StartNew()", "\"MetadataOpen\"", "\"MetadataQuery\"", "\"RecoveryBlocked\"", "\"ProviderFailed\"");
            Require(provider, "TraceLogger.RunSqlServerPreConnectOperation(chkLog.Checked && !IsViewMode,");

            var test = Member(Connect, "private string TraceSqlServerTestProviderWork");

            RequireInOrder(test, "Stopwatch.StartNew()", "ConnectToDatabase2()", "\"TestProviderWork\"");

            Reject(test, "MessageBox.", "ShowTestConnection", "BuildTestConnectionFailedMessage");

            Require(update, "ObserveSqlServerPreConnect(traceEnabled,");
            Require(read, "ObserveSqlServerPreConnect(traceEnabled,");
            Require(test, "ObserveSqlServerPreConnect(traceEnabled,");

            var observe = Member(List, "private static void ObserveSqlServerPreConnect");

            RequireInOrder(observe, "if (!traceEnabled)", "return;", "TraceLogger.LogSqlServerPreConnectObservation(");

            Reject(update + read + test + provider, "JQ_SDL_A2_TRACE", "SDL.A2", "TraceLogger.LogError(", "TraceLogger.SetEnabled(true)");
        }

        [TestMethod]
        public void SDL12_PermanentObservationUsesFixedContractWithoutAmbientContextOrExceptionText()
        {
            var body = Member(Logger, "internal static void LogSqlServerPreConnectObservation");

            Require(body, "\"SqlServer.PreConnect\"", "\"DatabaseList\"", "\"MetadataOpen\"", "\"MetadataQuery\"", "\"TestProviderWork\"", "\"Succeeded\"", "\"ValidationRejected\"", "\"RecoveryBlocked\"", "\"ProviderFailed\"", "\"UnexpectedFailure\"", "resolveDefaultContext: false", "durationMs", "returnedRows", "catch");

            Reject(body, "ResolveContext(", "BuildExceptionLogMessage(", "exception.Message", "connectionString", "LogError(");
        }

        //Reflection lets these runtime contracts compile against the pre-implementation baseline.
        private static MethodInfo FutureMethod(string name, params Type[] parameters)
        {
            var method = typeof(TraceLogger).GetMethod(name, BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, parameters, null);

            Assert.IsNotNull(method, "Missing permanent diagnostics API: " + name);
            return method;
        }

        private static void RunPreConnect(bool requested, Action<bool> operation)
        {
            FutureMethod("RunSqlServerPreConnectOperation", typeof(bool), typeof(Action<bool>)).Invoke(null, new object[] { requested, operation });
        }

        private static void Observe(string action, long durationMs, string outcome, int? returnedRows = null)
        {
            FutureMethod("LogSqlServerPreConnectObservation", typeof(string), typeof(long), typeof(string), typeof(int?)).Invoke(null, new object[] { action, durationMs, outcome, returnedRows });
        }

        private static void WithTemporaryLogger(Action<string> test)
        {
            var root = Path.Combine(Path.GetTempPath(), "JasonQuery-SDL-Golden", Guid.NewGuid().ToString("N"));

            TraceLogger.Shutdown();
            TraceLogger.SetContextProvider(null);

            try
            {
                Directory.CreateDirectory(root);
                TraceLogger.Initialize(root);

                var directory = Path.Combine(root, "log");

                Assert.AreEqual(directory, TraceLogger.LogDirectoryPath, "Only the private test log directory may be used.");

                test(directory);
            }
            finally
            {
                TraceLogger.Shutdown();
                TraceLogger.SetContextProvider(null);

                if (Directory.Exists(root))
                {
                    Directory.Delete(root, true);
                }
            }
        }

        [TestMethod]
        public void SDL13_RuntimeUncheckedAndUnavailableLogStillExecuteWorkExactlyOnce()
        {
            WithTemporaryLogger(directory =>
            {
                var count = 0;

                RunPreConnect(false, enabled =>
                {
                    Assert.IsFalse(enabled);
                    count++;
                });

                Assert.AreEqual(1, count);
                Assert.IsFalse(TraceLogger.IsEnabled);
                Assert.AreEqual(0, Directory.GetFiles(directory, "*.csv").Length);

                //SetEnabled cannot open a file in a directory that no longer exists.
                Directory.Delete(directory);

                RunPreConnect(true, enabled =>
                {
                    Assert.IsFalse(enabled);

                    count++;
                });

                Assert.AreEqual(2, count);
                Assert.IsFalse(TraceLogger.IsEnabled);

                Directory.CreateDirectory(directory);

                RunPreConnect(true, enabled =>
                {
                    Assert.IsTrue(enabled);

                    //Fault-inject a closed private test writer, rather than tampering with the real filesystem or any database.
                    var writerField = typeof(TraceLogger).GetField("_writer", BindingFlags.Static | BindingFlags.NonPublic);

                    Assert.IsNotNull(writerField);

                    var writer = writerField.GetValue(null) as StreamWriter;

                    Assert.IsNotNull(writer);

                    writer.Dispose();

                    Observe("DatabaseList", 1, "Succeeded", 0);

                    count++;
                });

                Assert.AreEqual(3, count, "A mid-operation write failure must not interrupt or repeat work.");
                Assert.IsFalse(TraceLogger.IsEnabled);
            });
        }

        [TestMethod]
        public void SDL14_RuntimeBorrowedLoggerRemainsOpenAndUncheckedDoesNotAcquireIt()
        {
            WithTemporaryLogger(directory =>
            {
                Assert.IsTrue(TraceLogger.SetEnabled(true));

                var path = TraceLogger.CurrentLogFilePath;
                var count = 0;

                RunPreConnect(false, enabled =>
                {
                    Assert.IsFalse(enabled);

                    count++;
                });

                RunPreConnect(true, enabled =>
                {
                    Assert.IsTrue(enabled);
                    Assert.AreEqual(path, TraceLogger.CurrentLogFilePath);

                    count++;
                });

                Assert.AreEqual(2, count);

                Assert.IsTrue(TraceLogger.IsEnabled);

                Assert.AreEqual(path, TraceLogger.CurrentLogFilePath);
                Assert.AreEqual(1, Directory.GetFiles(directory, "*.csv").Length);
            });
        }

        [TestMethod]
        public void SDL15_RuntimeOwnedSessionClosesEvenWhenProviderWorkThrows()
        {
            WithTemporaryLogger(directory =>
            {
                var expected = new InvalidOperationException("Synthetic operation failure");
                var calls = 0;
                string path = null;

                try
                {
                    RunPreConnect(true, enabled =>
                    {
                        Assert.IsTrue(enabled);

                        path = TraceLogger.CurrentLogFilePath;
                        calls++;

                        throw expected;
                    });

                    Assert.Fail("Provider failure must not be swallowed.");
                }
                catch (TargetInvocationException ex)
                {
                    Assert.AreSame(expected, ex.InnerException);
                }

                Assert.AreEqual(1, calls);

                Assert.IsFalse(TraceLogger.IsEnabled);
                Assert.IsTrue(File.Exists(path));
                Assert.IsTrue(File.ReadAllText(path).Contains("\"SessionEnd\""));
            });
        }

        [TestMethod]
        public void SDL16_RuntimeObservationHasDurationOutcomeCountAndNoAmbientOrUnapprovedText()
        {
            WithTemporaryLogger(directory =>
            {
                const string privateMarker = "SDL_AMBIENT_PRIVATE_TEST_MARKER";
                const string rejectedMarker = "SDL_REJECTED_INPUT_TEST_MARKER";

                TraceLogger.SetContextProvider(() => new TraceLogContext
                {
                    DatabaseType = privateMarker,
                    DatabaseVersion = privateMarker,
                    ConnectionName = privateMarker,
                    ObjectName = privateMarker,
                    Message = privateMarker
                });

                string path = null;

                RunPreConnect(true, enabled =>
                {
                    Assert.IsTrue(enabled);

                    path = TraceLogger.CurrentLogFilePath;

                    Observe("DatabaseList", 42, "Succeeded", 15);
                    Observe("MetadataOpen", 10, "ProviderFailed");
                    Observe(rejectedMarker, 1, "Succeeded");
                    Observe("MetadataQuery", 1, rejectedMarker);
                    Observe("MetadataQuery", -1, "Succeeded");
                    Observe("MetadataQuery", 1, "Succeeded", -1);
                });

                Assert.IsFalse(TraceLogger.IsEnabled);

                var lines = File.ReadAllLines(path);
                var observations = lines.Where(line => line.Contains("\"SqlServer.PreConnect\"")).ToArray();

                Assert.AreEqual(2, observations.Length, "Reject unapproved action/outcome and invalid measurements.");

                Assert.IsTrue(observations[0].Contains("\"DatabaseList\",\"Succeeded\",42,"));
                Assert.IsTrue(observations[1].Contains("\"MetadataOpen\",\"ProviderFailed\",10,"));

                var columns = observations[0].Split(',');

                Assert.AreEqual("15", columns[21], "ReturnedRows must be the measured count, not ambient context.");

                Assert.IsFalse(lines.Any(line => line.Contains(privateMarker) || line.Contains(rejectedMarker)), "A pre-connect-owned session, including its start/end records, must not inherit ambient identity or accept arbitrary diagnostic text.");
            });
        }

        [TestMethod]
        public void SDL17_DropDownOwnsQueuedFocusLoadAndCancelsOnFailure()
        {
            var enter = Member(List, "private void cboDatabase_SQLServer_Enter");
            var open = Member(List, "private void cboDatabase_SQLServer_BeforeDropDownOpen");

            RequireInOrder(enter, "if (cboDatabase_SQLServer.Items.Count > 0)", "cboDatabase_SQLServer_EnterOrFocus();", "return;",
                           "Action request = null;", "request = () =>", "if (!ReferenceEquals(_pendingSqlServerDatabaseListFocus, request))",
                           "return;", "_pendingSqlServerDatabaseListFocus = null;", "!cboDatabase_SQLServer.ContainsFocus",
                           "cboDatabase_SQLServer_EnterOrFocus();", "_pendingSqlServerDatabaseListFocus = request;", "BeginInvoke(request);");

            RequireInOrder(open, "_pendingSqlServerDatabaseListFocus = null;", "if (_isUpdatingSqlServerDatabaseList || IsViewMode)",
                           "e.Cancel = true;", "return;", "UpdateSQLServerDatabaseList();", "e.Cancel = _dtDatabaseListInfo_SqlServer == null;");

            Reject(enter, "UpdateSQLServerDatabaseList();", "Application.DoEvents(");
        }

        [TestMethod]
        public void SDL18_QueuedFocusCannotOutliveCredentialProfileOrFocusChanges()
        {
            RequireInOrder(Member(List, "private void InvalidateSqlServerDatabaseList"), "_pendingSqlServerDatabaseListFocus = null;",
                           "if (_dtDatabaseListInfo_SqlServer == null", "ClearSqlServerDatabaseList();");

            RequireInOrder(Member(List, "private void ClearSqlServerDatabaseList"), "_pendingSqlServerDatabaseListFocus = null;",
                           "_dtDatabaseListInfo_SqlServer = null;");

            RequireInOrder(Member(List, "private void cboDatabase_SQLServer_Leave"), "_pendingSqlServerDatabaseListFocus = null;",
                           "c1GridSQLServer.Visible = false;");

            RequireInOrder(Member(List, "private void UpdateSQLServerDatabaseList"), "_isUpdatingSqlServerDatabaseList = true;",
                           "showFailure?.Invoke();", "finally", "_isUpdatingSqlServerDatabaseList = false;");
        }
    }
}
