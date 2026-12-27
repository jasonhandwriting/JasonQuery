using Devart.Data.Oracle;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Database.Transactions.LockingQueries;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Core.Text;
using JasonQuery.Database.Internal.Repositories;
using JasonQuery.UI.Forms;
using JasonQuery.UI.Helpers;
using System;
using System.Data;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace JasonQuery.Database.Providers.Readers
{
    public class OracleReader
    {
        public delegate void QueryCompletedEventHandler();
        public event QueryCompletedEventHandler QueryCompleted;
        public OracleDataReader DataReader { get; private set; }
        public DataTable dtQuerySchema { get; set; }
        public int QueryTimeout { get; set; }

        //Bound to this OracleReader instance and its current physical connection.
        //Never infer this value from the login field or CURRENT_SCHEMA.
        //Read all scope attributes from the same opened OracleConnection before BeginTransaction().
        private const string SessionScopeSql = "SELECT SYS_CONTEXT('USERENV','SESSION_USER'), SYS_CONTEXT('USERENV','DB_NAME'), SYS_CONTEXT('USERENV','CON_NAME') FROM DUAL";
        private string _verifiedSessionUser = string.Empty;
        private string _verifiedDatabaseName = string.Empty;
        private string _verifiedContainerName = string.Empty;
        private Guid _verifiedConnectionId = Guid.Empty;

        public string VerifiedSessionUser
        {
            get
            {
                return GetState() == ConnectionState.Open ? _verifiedSessionUser : string.Empty;
            }
        }

        //Only expose a fully verified scope while the physical session remains open.
        public string VerifiedDatabaseName
        {
            get
            {
                return GetState() == ConnectionState.Open && _verifiedConnectionId != Guid.Empty ? _verifiedDatabaseName : string.Empty;
            }
        }

        public string VerifiedContainerName
        {
            get
            {
                return GetState() == ConnectionState.Open && _verifiedConnectionId != Guid.Empty ? _verifiedContainerName : string.Empty;
            }
        }

        //A unique identity for each successfully verified physical connection, including reconnects as the same user.
        public Guid VerifiedConnectionId
        {
            get
            {
                return GetState() == ConnectionState.Open && !string.IsNullOrWhiteSpace(_verifiedSessionUser) && !string.IsNullOrWhiteSpace(_verifiedDatabaseName) && !string.IsNullOrWhiteSpace(_verifiedContainerName) ? _verifiedConnectionId : Guid.Empty;
            }
        }

        private OracleConnection _conn;
        private OracleTransaction _transaction;
        private OracleCommand _command;
        private string _sqlType = string.Empty;
        private string _sqlStatementType = string.Empty;


        public string ConnectTo()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            var errorMessage = string.Empty;

            _verifiedSessionUser = string.Empty;
            _verifiedDatabaseName = string.Empty;
            _verifiedContainerName = string.Empty;
            _verifiedConnectionId = Guid.Empty;

            _conn = new OracleConnection
            {
                UserId = DatabaseSqlExecutor.DbUser,
                Password = DatabaseSqlExecutor.DbPassword,
                Server = DatabaseSqlExecutor.DbConnectionServer,
                Port = DatabaseSqlExecutor.DbConnectionPort,
                Unicode = DatabaseSqlExecutor.UseUnicode
            };

            if (DatabaseSqlExecutor.UseDirectMode)
            {
                _conn.Direct = true;
                _conn.Sid = DatabaseSqlExecutor.OracleSid;
            }

            if (!DatabaseSqlExecutor.UseConnectionPooling)
            {
                _conn.ConnectionString += "Pooling = false;"; //預設值=true
            }

            switch (DatabaseSqlExecutor.OracleConnectAs)
            {
                case "SysDba":
                    {
                        _conn.ConnectMode = OracleConnectMode.SysDba;
                        break;
                    }
                case "SysOper":
                    {
                        _conn.ConnectMode = OracleConnectMode.SysOper;
                        break;
                    }
            }

            _command = new OracleCommand();

            try
            {
                _conn.Open();

                //All three values must come from THIS physical session; no login-field/SID/PDB inference.
                //Execute before the user's transaction begins and never ALTER SESSION / COMMIT here.
                string verifiedUser;
                string verifiedDatabase;
                string verifiedContainer;

                using (var identityCommand = new OracleCommand())
                {
                    identityCommand.Connection = _conn;
                    identityCommand.CommandText = SessionScopeSql;

                    using (var scopeReader = identityCommand.ExecuteReader())
                    {
                        if (!scopeReader.Read())
                        {
                            throw new InvalidOperationException
                            (
                                BuildSessionScopeDiagnosticErrorMessage
                                (
                                    "JQ-ORA-SCOPE-001",
                                    "The identity query returned no rows."
                                )
                            );
                        }

                        verifiedUser = Convert.ToString(scopeReader.GetValue(0));
                        verifiedDatabase = Convert.ToString(scopeReader.GetValue(1));
                        verifiedContainer = Convert.ToString(scopeReader.GetValue(2));
                    }
                }

                var missingFields = string.Empty;

                if (string.IsNullOrWhiteSpace(verifiedUser))
                {
                    missingFields = "SESSION_USER";
                }

                if (string.IsNullOrWhiteSpace(verifiedDatabase))
                {
                    missingFields += (missingFields.Length == 0 ? "" : ", ") + "DB_NAME";
                }

                if (string.IsNullOrWhiteSpace(verifiedContainer))
                {
                    missingFields += (missingFields.Length == 0 ? "" : ", ") + "CON_NAME";
                }

                if (missingFields.Length > 0)
                {
                    throw new InvalidOperationException
                    (
                        BuildSessionScopeDiagnosticErrorMessage
                        (
                            "JQ-ORA-SCOPE-002",
                            string.Format("Missing value(s): {0}.", missingFields)
                        )
                    );
                }

                _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);

                //Publish only after all identity checks AND transaction initialization succeeded.
                _verifiedSessionUser = verifiedUser;
                _verifiedDatabaseName = verifiedDatabase;
                _verifiedContainerName = verifiedContainer;
                _verifiedConnectionId = Guid.NewGuid();
            }
            catch (OracleException ex)
            {
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;

                if (errorMessage.StartsWith("Cannot obtain Oracle Client information from registry.", StringComparison.Ordinal) && !DatabaseSqlExecutor.UseDirectMode)
                {
                    var message = LocalizationHelper.GetLanguageString("Please confirm that the Oracle client is installed on the computer, or use the \"Direct mode\" of connecting to a server.", "form", "ConnectionForm", "msg", "TryDirectMode", "Text");

                    errorMessage += $"\r\n\r\n{message}";
                }
            }

            if (!string.IsNullOrEmpty(errorMessage) || GetState() != ConnectionState.Open || string.IsNullOrWhiteSpace(_verifiedSessionUser)
                || string.IsNullOrWhiteSpace(_verifiedDatabaseName) || string.IsNullOrWhiteSpace(_verifiedContainerName) || _verifiedConnectionId == Guid.Empty || _transaction == null)
            {
                var failure = string.IsNullOrWhiteSpace(errorMessage) ? "Oracle connection or verified session scope initialization failed. The connection was rejected for safety." : errorMessage;

                //Fail closed even when Open() succeeded but identity query/transaction failed.
                Disconnect();

                return failure;
            }

            return string.Empty;
        }

        //Provide the same read-only SQL used by ConnectTo(); never execute a second diagnostic query after session validation has failed. An external tool creates a DIFFERENT Oracle session.
        private static string BuildSessionScopeDiagnosticErrorMessage(string errorCode, string detail)
        {
            var message = new StringBuilder();

            message.AppendLine(string.Format("{0}: Oracle session identity verification failed.", errorCode));
            message.AppendLine(detail);
            message.AppendLine();
            message.AppendLine("JasonQuery rejected this connection for safety.");
            message.AppendLine("To investigate, use SQL Developer or SQL*Plus with the same Oracle account and connection settings.");
            message.AppendLine("Run the following read-only SQL in that separate session:");
            message.AppendLine(SessionScopeSql + ";");
            message.AppendLine();
            message.AppendLine("If the problem persists, share this error code, the SQL result and any Oracle error with your DBA.");
            message.AppendLine("Note: An external session cannot verify the identity of the rejected JasonQuery session.");

            return message.ToString().TrimEnd('\r', '\n');
        }

        internal DatabaseTransactionExecutionResult ExecuteVerifiedTransaction(DatabaseTransactionActionKind actionKind)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.Unverified, TransactionRecoveryState.BlockedMessage);
            }

            var connection = _conn;
            var transaction = _transaction;

            return DatabaseTransactionActionCoordinator.ExecuteManagedTransaction(actionKind, connection, transaction, () =>
            {
                if (ReferenceEquals(_transaction, transaction))
                {
                    _transaction = null;
                }
            });
        }

        public string Commit()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            var result = string.Empty;

            try
            {
                _transaction?.Commit();
                _transaction?.Dispose();
                _transaction = null;
            }
            catch (OracleException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                result = $"ErrorMsg: {ex.Message}";
            }

            return result;
        }

        public string Rollback()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            var result = string.Empty;

            try
            {
                _transaction?.Rollback();
                _transaction?.Dispose();
                _transaction = null;
            }
            catch (OracleException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                result = $"ErrorMsg: {ex.Message}";
            }

            return result;
        }

        public string SavePoint(string savePoint)
        {
            var result = string.Empty;

            if (string.IsNullOrWhiteSpace(savePoint))
            {
                return "ErrorMsg: SavePoint name is empty.";
            }

            if (!TryEnsureTransactionOpen(out result))
            {
                return result;
            }

            try
            {
                _transaction.Save(savePoint);
            }
            catch (OracleException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                result = $"ErrorMsg: {ex.Message}";
            }

            return result;
        }

        public string RollbackPoint(string savePoint)
        {
            var result = string.Empty;

            if (string.IsNullOrWhiteSpace(savePoint))
            {
                return "ErrorMsg: SavePoint name is empty.";
            }

            if (!TryEnsureTransactionOpen(out result))
            {
                return result;
            }

            try
            {
                _transaction.Rollback(savePoint);
            }
            catch (OracleException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                result = $"ErrorMsg: {ex.Message}";
            }

            return result;
        }

        public bool Disconnect()
        {
            //Clear identity before cleanup; even a dispose error cannot leave it trusted.
            _verifiedSessionUser = string.Empty;
            _verifiedDatabaseName = string.Empty;
            _verifiedContainerName = string.Empty;
            _verifiedConnectionId = Guid.Empty;

            var success = true;

            success &= TryDisposeAndClearDataReader();
            success &= TryDisposeAndClear(ref _command);
            success &= TryDisposeAndClear(ref _transaction);
            success &= TryCloseDisposeAndClearConnection();

            return success;
        }

        private static bool TryDisposeAndClear<T>(ref T disposable) where T : class, IDisposable
        {
            if (disposable == null)
            {
                return true;
            }

            try
            {
                disposable.Dispose();
                return true;
            }
            catch (Exception)
            {
                return false;
            }
            finally
            {
                disposable = null;
            }
        }

        private bool TryCloseDisposeAndClearConnection()
        {
            var conn = _conn;

            if (conn == null)
            {
                return true;
            }

            var success = true;

            try
            {
                if (conn.State != ConnectionState.Closed)
                {
                    conn.Close();
                }
            }
            catch (Exception)
            {
                success = false;
            }

            try
            {
                conn.Dispose();
            }
            catch (Exception)
            {
                success = false;
            }
            finally
            {
                _conn = null;
            }

            return success;
        }

        public ConnectionState GetState()
        {
            return _conn?.State ?? ConnectionState.Closed;
        }

        public string InterruptQuery()
        {
            var result = string.Empty;

            try
            {
                _command.Cancel();
            }
            catch (Exception ex)
            {
                result = ex.Message;
            }

            return result;
        }

        public void ExecuteQueryPaged(object sqlQuery)
        {
            var executionRequest = sqlQuery as QueryExecutionRequest;
            var diagnosticStartedTimestamp = SqlExecutionFailureDiagnostics.CaptureStartTimestamp();
            var startRow = 0;
            var pageLength = 0;
            var selectionStart = 0;
            var positionOffset = 0;
            var sql = string.Empty;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var offset = -1;
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;

            try
            {
                var temp = executionRequest?.Payload ?? Convert.ToString(sqlQuery);

                if (temp.Length > 10 && temp.Length - temp.Replace(MyGlobal.Separator5, string.Empty).Length == 20)
                {
                    var parts = temp.Replace(MyGlobal.Separator5, MyGlobal.Separator).Split(new[] { MyGlobal.Separator }, StringSplitOptions.None);

                    accessibleDescription = parts[0];
                    int.TryParse(parts[1], out selectionStart);
                    sql = parts[2].TrimEnd(' ', ';', '\r', '\n');
                    int.TryParse(parts[3], out startRow);
                    int.TryParse(parts[4], out pageLength);
                }

                EnsureConnectionOpen();

                using (var script = new OracleScript(sql))
                {
                    sql = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n"); //經過 OracleScript(sql) 解析的 SQL 指令，部份換行符號會被替換成 \n，故此處要統一替換為 \r\n
                    positionOffset = script.Statements[0].Offset; //去掉註解後，真正要執行的 SQL 指令
                }

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.FetchSize = 1000;
                _command.CommandTimeout = QueryTimeout;
                _command.Connection = _conn;

                var useSinglePassReader = DatabaseLockingQueryExecutionPolicy.ShouldUseSinglePassReader
                (
                    DataSourceType.Oracle,
                    sql
                );

                if (useSinglePassReader)
                {
                    //Locking queries must be sent to the database only once.
                    //A separate KeyInfo probe would execute the locking SQL a second time. Automatic paging is also bypassed.
                    TryDisposeAndClearDataReader();

                    if (TryStopCancelledEditorQuery(executionRequest))
                    {
                        return;
                    }

                    DataReader = _command.ExecuteReader
                    (
                        CommandBehavior.Default
                    );

                    dtQuerySchema = DataReader.GetSchemaTable()?.Copy();
                }
                else
                {
                    //20241105 原廠建議，將 CommandBehavior.Default 改為 CommandBehavior.KeyInfo，可以獲取到更多資訊
                    //20250929 改為從第 0 筆開始取資料，只取 0筆 (目的是要取得 SchemaInfo)，取得後立即釋放資源
                    if (TryStopCancelledEditorQuery(executionRequest))
                    {
                        return;
                    }

                    using (var schemaReader = _command.ExecutePageReader(CommandBehavior.KeyInfo, 0, 0))
                    {
                        //20250929 取得 SchemaInfo
                        dtQuerySchema = schemaReader.GetSchemaTable();
                    }

                    TryDisposeAndClearDataReader();

                    //20250929 此處改用 CommandBehavior.Default，因為 CommandBehavior.KeyInfo 會強制生成 DataTable Constraint
                    //         可能會干擾 SQL 的查詢結果，尤其是複雜的 SQL (例如 JOIN 很多資料表)
                    if (TryStopCancelledEditorQuery(executionRequest))
                    {
                        return;
                    }

                    DataReader = _command.ExecutePageReader
                    (
                        CommandBehavior.Default,
                        startRow,
                        pageLength
                    );
                }
            }
            catch (ThreadAbortException)
            {
                var message = LocalizationHelper.GetLanguageString("Current operation was aborted.", "Global", "Global", "msg", "OperationAborted", "Text");

                MessageBoxHelper.ShowNearCursor(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OracleException ex)
            {
                executionRequest?.ObserveProviderCancellation(ex.Code == 1013);

                if (executionRequest?.ProviderCancellationConfirmed == true)
                {
                    TryDisposeAndClearDataReader();

                    dtQuerySchema = null;
                }

                offset = executionRequest?.ProviderCancellationConfirmed == true ? Math.Max(0, ex.Offset) : ex.Offset;
                errorMessage = ex.Message;
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (offset != -1)
                {
                    //20231025 針對連線狀態為 Open，但執行查詢 SQL 出現以下錯誤，強制中斷連線！
                    if (GetState() == ConnectionState.Open)
                    {
                        if (errorMessage == "ORA-03114: not connected to ORACLE")
                        {
                            Disconnect();

                            errorMessage += "\r\nPlease try again!";
                        }
                    }

                    var index = errorMessage.IndexOf("\r\n ) AS PAGE_READ_T\r\n LIMIT", StringComparison.OrdinalIgnoreCase);

                    if (index >= 0)
                    {
                        errorMessage = errorMessage.Substring(0, index);
                    }

                    if (errorMessage.StartsWith("ORA-01008", StringComparison.Ordinal))
                    {
                        //有變數未指定值，例如 :name，Oracle 的定位點有錯，要再往後找到 : 才算定位OK
                        for (var i = offset; i < sql.Length; i++)
                        {
                            char currentChar = sql[i];

                            if (currentChar != ':')
                            {
                                continue;
                            }

                            offset = i;
                            break;
                        }
                    }

                    int temp01 = errorMessage.IndexOf("missing expression", StringComparison.OrdinalIgnoreCase);
                    int positionAdjust = temp01 > 0 ? -1 : 0;

                    //傳回 SQL 錯誤的字串位置、錯誤訊息，由「該 QueryEditor」將錯誤的字串標示波浪底線
                    selectionStart = selectionStart + positionOffset + offset + positionAdjust;
                }

                PublishSqlExecuteErrorIfNeeded
                (
                    offset,
                    accessibleDescription,
                    executedResult: string.Empty,
                    errorCode,
                    errorMessage,
                    errorHint,
                    selectionStart,
                    sql
                );

                NotifyQueryCompleted();
            }
        }

        public DataTable ExecuteQueryPaged100Rows(string sql, int startRow, int pageLength, out string errorMessage, out DataTable dtSchema)
        {
            errorMessage = string.Empty;
            dtSchema = null;

            var rowsCount = 0;
            var dtData = new DataTable();

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return dtData;
            }

            EnsureConnectionOpen();

            try
            {
                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.CommandTimeout = QueryTimeout;
                _command.FetchSize = 1000;
                _command.Connection = _conn;

                //20260717 只取得完整 Schema, KeyInfo (比照 ExecuteQueryPaged 的兩階段設計，因為 ExecutePageReader(KeyInfo, 0, x) 所建立的分頁結果集，沒有正確保留底層主鍵的 IsKey Metadata)
                var schemaContext = new TraceLogContext { Category = "Database", RequestedRows = 0, Message = "Two-phase paged query" };

                using (TraceLogger.Time("Database", "ExecutePageReader.KeyInfo", schemaContext))
                using (var schemaReader = _command.ExecutePageReader(CommandBehavior.KeyInfo, 0, 0))
                {
                    dtSchema = schemaReader.GetSchemaTable();
                    schemaContext.ColumnCount = dtSchema?.Rows.Count;
                }

                //20260717 只負責讀取實際分頁資料
                if (pageLength > 0)
                {
                    var dataContext = new TraceLogContext { Category = "Database", RequestedRows = pageLength, Message = "Two-phase paged query" };

                    using (TraceLogger.Time("Database", "ExecutePageReader.DataPage", dataContext))
                    using (var dataReader = _command.ExecutePageReader(CommandBehavior.Default, startRow, pageLength))
                    {
                        dtData.Load(dataReader);
                        dataContext.ReturnedRows = dtData.Rows.Count;
                        dataContext.ColumnCount = dtData.Columns.Count;
                    }
                }

                rowsCount = dtData.Rows.Count;
            }
            catch (ThreadAbortException ex)
            {
                errorMessage = ex.Message;
            }
            catch (OracleException ex)
            {
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
            }
            finally
            {
                if (!string.IsNullOrEmpty(JasonQueryRepository.DbMotherPid))
                {
                    var result = string.IsNullOrEmpty(errorMessage) ? "Complete" : "Error";

                    //20250217 添加 SQL 歷史記錄
                    JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), string.Empty, string.Empty, rowsCount, result, errorMessage, sql, "JQ_SYSTEM");
                }
            }

            return dtData;
        }

        //sql example: "INSERT INTO Pictures (ID, PicName, Picture) VALUES (1, 'pict1', :Pictures)"
        public int UploadFileToBlobField(string sql, string fieldName, string fileName, out string errorMessage)
        {
            errorMessage = string.Empty;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            EnsureConnectionOpen();

            var affectedRows = 0;

            try
            {
                using (var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read))
                using (var reader = new BinaryReader(stream))
                using (var lob = new OracleLob(_conn, OracleDbType.Blob))
                using (var command = new OracleCommand(sql, _conn))
                {
                    var streamLength = (int)stream.Length;

                    lob.Write(reader.ReadBytes(streamLength), 0, streamLength);

                    var param = command.Parameters.Add(fieldName, OracleDbType.Blob);

                    param.OracleValue = lob;
                    affectedRows = command.ExecuteNonQuery();
                }
            }
            catch (ThreadAbortException ex)
            {
                errorMessage = ex.Message;
            }
            catch (OracleException ex)
            {
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
            }

            return affectedRows;
        }

        public void ExecuteQuery(object sqlQuery)
        {
            var executionRequest = sqlQuery as QueryExecutionRequest;
            var diagnosticStartedTimestamp = SqlExecutionFailureDiagnostics.CaptureStartTimestamp();
            var selectionStart = 0;
            var positionOffset = 0;
            var sql = string.Empty;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var offset = -1;
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;

            try
            {
                var temp = executionRequest?.Payload ?? Convert.ToString(sqlQuery);

                if (temp.Length > 10 && temp.Length - temp.Replace(MyGlobal.Separator5, string.Empty).Length == 10)
                {
                    var parts = temp.Replace(MyGlobal.Separator5, MyGlobal.Separator).Split(new[] { MyGlobal.Separator }, StringSplitOptions.None);

                    accessibleDescription = parts[0];
                    int.TryParse(parts[1], out selectionStart);
                    sql = parts[2].TrimEnd(' ', ';', '\r', '\n');
                }

                EnsureConnectionOpen();

                using (var script = new OracleScript(sql))
                {
                    sql = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n"); //經過 OracleScript(sql) 解析的 SQL 指令，部份換行符號會被替換成 \n，故此處要統一替換為 \r\n
                    positionOffset = script.Statements[0].Offset; //去掉註解後，真正要執行的 SQL 指令
                }

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.FetchSize = 1000;
                _command.CommandTimeout = QueryTimeout;
                _command.Connection = _conn;

                var useSinglePassReader = DatabaseLockingQueryExecutionPolicy.ShouldUseSinglePassReader
                (
                    DataSourceType.Oracle,
                    sql
                );

                if (useSinglePassReader)
                {
                    //Obtain data and schema from the same execution. This avoids executing SELECT ... FOR UPDATE / locking table hints twice.
                    TryDisposeAndClearDataReader();

                    if (TryStopCancelledEditorQuery(executionRequest))
                    {
                        return;
                    }

                    DataReader = _command.ExecuteReader
                    (
                        CommandBehavior.Default
                    );

                    dtQuerySchema = DataReader.GetSchemaTable()?.Copy();
                }
                else
                {
                    //20250929 改為從第 0 筆開始取資料，只取 0筆 (目的是要取得 SchemaInfo)，取得後立即釋放資源
                    if (TryStopCancelledEditorQuery(executionRequest))
                    {
                        return;
                    }

                    using (var schemaReader = _command.ExecutePageReader(CommandBehavior.KeyInfo, 0, 0))
                    {
                        //20250929 取得 SchemaInfo
                        dtQuerySchema = schemaReader.GetSchemaTable();
                    }

                    TryDisposeAndClearDataReader();

                    //20250929 此處改用 CommandBehavior.Default，因為 CommandBehavior.KeyInfo 會強制生成 DataTable Constraint
                    //         可能會干擾 SQL 的查詢結果，尤其是複雜的 SQL (例如 JOIN 很多資料表)
                    if (TryStopCancelledEditorQuery(executionRequest))
                    {
                        return;
                    }

                    DataReader = _command.ExecuteReader
                    (
                        CommandBehavior.Default
                    );
                }
            }
            catch (ThreadAbortException)
            {
                var message = LocalizationHelper.GetLanguageString("Current operation was aborted.", "Global", "Global", "msg", "OperationAborted", "Text");

                MessageBoxHelper.ShowNearCursor(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OracleException ex)
            {
                executionRequest?.ObserveProviderCancellation(ex.Code == 1013);

                if (executionRequest?.ProviderCancellationConfirmed == true)
                {
                    TryDisposeAndClearDataReader();

                    dtQuerySchema = null;
                }

                offset = executionRequest?.ProviderCancellationConfirmed == true ? Math.Max(0, ex.Offset) : ex.Offset;
                errorCode = string.Empty;
                errorHint = string.Empty;
                errorMessage = ex.Message;

                if (errorMessage.StartsWith("ORA-01008", StringComparison.Ordinal))
                {
                    //有變數未指定值，例如 :name，Oracle 的定位點有錯，要再往後找到 : 才算定位OK
                    for (var i = ex.Offset; i < sql.Length; i++)
                    {
                        char currentChar = sql[i];

                        if (currentChar != ':')
                        {
                            continue;
                        }

                        offset = i;
                        break;
                    }
                }
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (offset != -1) //20231104 如果不是 -1，表示有進入其中一個 Exception
                {
                    int temp01 = errorMessage.IndexOf("missing expression", StringComparison.OrdinalIgnoreCase);
                    int positionAdjust = temp01 > 0 ? -1 : 0;

                    //傳回 SQL 錯誤的字串位置、錯誤訊息，由「該 QueryEditor」將錯誤的字串標示波浪底線
                    selectionStart = selectionStart + positionOffset + offset + positionAdjust;
                }

                PublishSqlExecuteErrorIfNeeded
                (
                    offset,
                    accessibleDescription,
                    executedResult: string.Empty,
                    errorCode,
                    errorMessage,
                    errorHint,
                    selectionStart,
                    sql
                );

                NotifyQueryCompleted();
            }
        }

        private static ProgressDialog CreateExecuteNonQueryProgressDialog(string titleName, int totalQty)
        {
            return new ProgressDialog
            {
                TitleName = titleName,
                TotalQty = totalQty,
                Interval = 500,
                FormBorderStyle = FormBorderStyle.None,
                ShowInTaskbar = false,
                TopLevel = true,
                StartPosition = FormStartPosition.CenterScreen
            };
        }

        private static void CloseProgressDialog(ProgressDialog form)
        {
            if (form == null || form.IsDisposed)
            {
                return;
            }

            try
            {
                form.Close();
            }
            catch
            {
                //ProgressDialog 只是進度提示視窗，關閉失敗不應該覆蓋原本 SQL 執行結果或錯誤
            }
        }

        public void ExecuteNonQuery(object sqlQuery)
        {
            var executionRequest = sqlQuery as QueryExecutionRequest;
            var diagnosticStartedTimestamp = SqlExecutionFailureDiagnostics.CaptureStartTimestamp();
            int? diagnosticBatchStatement = null;
            var i = 0;
            var selectionStart = 0;
            var affectedRows = 0;
            var positionOffset = 0;
            var batchRunQty = 0;
            var dtStartTime = DateTime.Now;
            var queryTime = string.Empty;
            var sql = string.Empty;
            var sqlExecuted = string.Empty;
            var executedResult = string.Empty;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL
            var queryEditor = LocalizationHelper.GetLanguageString("Query Editor", "Global", "Global", "msg", "QueryEditor", "Text");

            var offset = -1;
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;
            var seqNo = $"{DateTime.Now:_mmssfff}";

            var hasPendingTransactionAfterExecute = false;
            var isTransactionClosedBySqlCommand = false;

            try
            {
                var temp = executionRequest?.Payload ?? Convert.ToString(sqlQuery);

                if (temp.Length > 10 && temp.Length - temp.Replace(MyGlobal.Separator5, string.Empty).Length == 10)
                {
                    var parts = temp.Replace(MyGlobal.Separator5, MyGlobal.Separator).Split(new[] { MyGlobal.Separator }, StringSplitOptions.None);

                    accessibleDescription = parts[0];
                    int.TryParse(parts[1], out selectionStart);
                    sql = parts[2].TrimEnd(' ', ';', '\r', '\n');
                }

                EnsureConnectionOpen();

                using (var script = new OracleScript(sql, _conn))
                {
                    var result = string.Empty;

                    script.CommandTimeout = QueryTimeout;

                    if (script.Statements.Count > 1)
                    {
                        MyGlobal.ProgressInsertInto = 0;
                        MyGlobal.IsProgressCancel = false;

                        var executeNonQueryScripts = LocalizationHelper.GetLanguageString("Execute non-query SQL scripts", "Global", "Global", "msg", "ExecuteNonQueryScripts", "Text");

                        batchRunQty = script.Statements.Count;

                        using (var form = CreateExecuteNonQueryProgressDialog(executeNonQueryScripts, batchRunQty))
                        {
                            try
                            {
                                form.Show();

                                for (i = 0; i < batchRunQty; i++)
                                {
                                    diagnosticBatchStatement = i + 1;
                                    dtStartTime = DateTime.Now;
                                    positionOffset = script.Statements[i].Offset;
                                    sqlExecuted = script.Statements[i].Text;
                                    affectedRows = 0;

                                    var statementType = script.Statements[i].StatementType.ToString();

                                    if (!string.Equals(statementType, "SELECT", StringComparison.OrdinalIgnoreCase))
                                    {
                                        var dr = EditorTransactionCommandPolicy.ExecuteWithRecovery(sqlExecuted, TransactionRecoveryState.Current, () =>
                                        {
                                            script.ExecuteNext(out var dataReader);
                                            return dataReader;
                                        });

                                        affectedRows = dr.RecordsAffected;
                                        queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);
                                    }

                                    result = GetResultString(statementType, GetFirstWord(sqlExecuted), affectedRows, out _sqlStatementType);
                                    executedResult += $"{result}\r\n";

                                    DatabaseTransactionStatePolicy.Apply
                                    (
                                        DataSourceType.Oracle,
                                        _sqlStatementType,
                                        ref hasPendingTransactionAfterExecute,
                                        ref isTransactionClosedBySqlCommand
                                    );

                                    MyGlobal.ExecuteNonQuerySqlHistoryScript = "OK";

                                    var batch = $"/*Batch {i + 1} of {batchRunQty}*/{sqlExecuted}";
                                    var seqNoTemp = $"{_sqlType}{seqNo}";
                                    var historyMessage = executionRequest?.PrepareNonQueryHistoryMessage(result) ?? result;

                                    JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), queryTime, queryTime, affectedRows, "Complete", historyMessage, batch, queryEditor, seqNoTemp);

                                    executionRequest?.MarkNonQueryHistoryMessagePublished(historyMessage);

                                    MyGlobal.ProgressInsertInto = i + 1;
                                    Thread.Sleep(1);

                                    diagnosticBatchStatement = null;

                                    if (MyGlobal.IsProgressCancel)
                                    {
                                        break;
                                    }
                                }

                                if (MyGlobal.IsProgressCancel)
                                {
                                    temp = LocalizationHelper.GetLanguageString("This operation has been cancelled.", "Global", "Global", "msg", "CancelByUser", "Text");
                                    executedResult += $"{temp}\r\n"; //多個 SQL

                                    MyGlobal.ExecuteNonQuerySqlHistoryScript = "OK";

                                    var batch = $"/*Batch {i + 1} of {batchRunQty}*/";
                                    var seqNoTemp = $"{_sqlType}_Cancel{seqNo}";
                                    var cancelHistoryMessage = executionRequest?.PrepareNonQueryHistoryMessage(temp) ?? temp;

                                    JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), "00:00.001", "00:00.001", affectedRows, "Cancel", cancelHistoryMessage, batch, queryEditor, seqNoTemp);

                                    executionRequest?.MarkNonQueryHistoryMessagePublished(cancelHistoryMessage);
                                }
                            }
                            finally
                            {
                                CloseProgressDialog(form);
                            }
                        }

                        executedResult = executedResult.TrimEnd('\r', '\n');
                    }
                    else //ExecuteNonQuery, 單一 SQL
                    {
                        var scriptText = script.Statements[0].Text;
                        var statementType = script.Statements[0].StatementType.ToString();

                        dtStartTime = DateTime.Now;
                        sqlExecuted = sql;
                        _command.CommandType = CommandType.Text;
                        _command.CommandText = scriptText; //20240706 只有一筆，改用 script.Statements[0].Text，因為 sql 裡面可能會包含註釋
                        _command.CommandTimeout = QueryTimeout;
                        _command.Connection = _conn;
                        affectedRows = EditorTransactionCommandPolicy.ExecuteWithRecovery(scriptText, TransactionRecoveryState.Current, () => _command.ExecuteNonQuery());

                        queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);

                        result = GetResultString(statementType, GetFirstWord(scriptText), affectedRows, out _sqlStatementType, scriptText); //單一 SQL
                        executedResult = result;

                        DatabaseTransactionStatePolicy.Apply
                        (
                            DataSourceType.Oracle,
                            _sqlStatementType,
                            ref hasPendingTransactionAfterExecute,
                            ref isTransactionClosedBySqlCommand
                        );

                        MyGlobal.ExecuteNonQuerySqlHistoryScript = "OK";

                        var seqNoTemp = $"{_sqlType}{seqNo}";
                        var historyMessage = executionRequest?.PrepareNonQueryHistoryMessage(result) ?? result;

                        JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), queryTime, queryTime, affectedRows, "Complete", historyMessage, sqlExecuted, queryEditor, seqNoTemp);

                        executionRequest?.MarkNonQueryHistoryMessagePublished(historyMessage);
                    }
                }

                var transactionState = DatabaseTransactionStatePolicy.ResolveStateToken
                (
                    hasPendingTransactionAfterExecute,
                    isTransactionClosedBySqlCommand
                );

                //正常結束 or 取消結束：回傳異動筆數
                MyGlobal.GlobalTemp = $"SQLExecuteAffected{MyGlobal.Separator}{accessibleDescription};{executedResult};{transactionState}";
            }
            catch (ThreadAbortException)
            {
                var message = LocalizationHelper.GetLanguageString("Current operation was aborted.", "Global", "Global", "msg", "OperationAborted", "Text");

                MessageBoxHelper.ShowNearCursor(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OracleException ex)
            {
                executionRequest?.ObserveProviderCancellation(ex.Code == 1013);

                if (batchRunQty > 0)
                {
                    MyGlobal.ProgressInsertInto = batchRunQty; //for Batch Run
                }

                queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);
                errorCode = string.Empty;
                errorHint = string.Empty;
                offset = ex.Offset;
                errorMessage = ex.Message;

                MyGlobal.ExecuteNonQuerySqlHistoryScript = "OK";

                var errorMessageTemp = $"ErrorMsg: {errorMessage}";
                var batch = (batchRunQty == 0 ? string.Empty : $"/*Batch {i + 1} of {batchRunQty}*/") + sqlExecuted;
                var seqNoTemp = $"{_sqlType}{seqNo}";
                var errorHistoryMessage = executionRequest?.PrepareNonQueryHistoryMessage(errorMessageTemp) ?? errorMessageTemp;

                JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), queryTime, queryTime, affectedRows, executionRequest?.ProviderCancellationConfirmed == true ? "Cancel" : "Error", errorHistoryMessage, batch, queryEditor, seqNoTemp);

                executionRequest?.MarkNonQueryHistoryMessagePublished(errorHistoryMessage);
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.Oracle, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);

                offset = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (offset != -1) //20231104 如果不是 -1，表示有進入其中一個 Exception
                {
                    //傳回 SQL 錯誤的字串位置、錯誤訊息，由「該 QueryEditor」將錯誤的字串標示波浪底線
                    selectionStart = selectionStart + positionOffset + offset; //錯誤的定位點
                }

                PublishSqlExecuteErrorIfNeeded
                (
                    offset,
                    accessibleDescription,
                    executedResult,
                    errorCode,
                    errorMessage,
                    errorHint,
                    selectionStart,
                    sqlExecuted
                );

                NotifyQueryCompleted();
            }
        }

        public int ExecuteSingleNonQuery(string sql, out string errorMessage)
        {
            bool hasPendingTransactionAfterExecute;
            bool isTransactionClosedBySqlCommand;

            return ExecuteSingleNonQuery
            (
                sql,
                out errorMessage,
                out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand
            );
        }

        public int ExecuteSingleNonQuery(string sql, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            //Existing query/legacy DDL behavior: normal automatic reconnection is unchanged.
            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            EnsureConnectionOpen();

            return ExecuteSingleNonQueryCore(sql, out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand);
        }

        //Q2-98B1: used ONLY after the F7 execute-time authorization has checked this physical session.
        //No EnsureConnectionOpen here: an unexpected disconnection must never silently switch sessions.
        //Q2-98B2: live, read-only last-mile verification on the very connection used for DDL.
        //Never call EnsureConnectionOpen or retry here. Reconnection happens BEFORE this gate.
        public string VerifyF7DdlTargetOnCurrentConnection(Guid expectedConnectionId,
                                                           string expectedUser, string expectedDatabase, string expectedContainer,
                                                           string selectedOwner, string selectedTable, string selectedColumn,
                                                           bool requireExistingColumn)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            if (expectedConnectionId == Guid.Empty || GetState() != ConnectionState.Open
                || VerifiedConnectionId != expectedConnectionId || _conn == null || _transaction == null)
            {
                return "Q298_SESSION_CHANGED";
            }

            if (string.IsNullOrWhiteSpace(expectedUser) || string.IsNullOrWhiteSpace(expectedDatabase)
                || string.IsNullOrWhiteSpace(expectedContainer) || string.IsNullOrWhiteSpace(selectedOwner)
                || string.IsNullOrWhiteSpace(selectedTable)
                || (requireExistingColumn && string.IsNullOrWhiteSpace(selectedColumn)))
            {
                return "Q298_TARGET_NOT_FOUND";
            }

            if (!string.Equals(selectedOwner, expectedUser, StringComparison.Ordinal))
            {
                return "Q298_OWNER_MISMATCH";
            }

            try
            {
                // Query physical scope again on this SAME OracleConnection, not from cached properties.
                using (var identityCommand = new OracleCommand())
                {
                    identityCommand.Connection = _conn;
                    identityCommand.CommandType = CommandType.Text;
                    identityCommand.CommandText = SessionScopeSql;
                    identityCommand.CommandTimeout = QueryTimeout;

                    using (var observed = identityCommand.ExecuteReader())
                    {
                        if (!observed.Read())
                        {
                            return "Q298_SCOPE_MISMATCH";
                        }

                        if (!string.Equals(Convert.ToString(observed.GetValue(0)), expectedUser, StringComparison.Ordinal)
                            || !string.Equals(Convert.ToString(observed.GetValue(1)), expectedDatabase, StringComparison.Ordinal)
                            || !string.Equals(Convert.ToString(observed.GetValue(2)), expectedContainer, StringComparison.Ordinal))
                        {
                            return "Q298_SCOPE_MISMATCH";
                        }
                    }
                }

                using (var targetCommand = new OracleCommand())
                {
                    targetCommand.Connection = _conn;
                    targetCommand.CommandType = CommandType.Text;
                    targetCommand.CommandTimeout = QueryTimeout;
                    targetCommand.CommandText = requireExistingColumn ? "SELECT 1 FROM ALL_TAB_COLUMNS WHERE OWNER = :f7Owner AND TABLE_NAME = :f7Table AND COLUMN_NAME = :f7Column AND ROWNUM = 1" : "SELECT 1 FROM ALL_TABLES WHERE OWNER = :f7Owner AND TABLE_NAME = :f7Table AND ROWNUM = 1";

                    targetCommand.Parameters.Add("f7Owner", OracleDbType.VarChar).Value = selectedOwner;
                    targetCommand.Parameters.Add("f7Table", OracleDbType.VarChar).Value = selectedTable;

                    if (requireExistingColumn)
                    {
                        targetCommand.Parameters.Add("f7Column", OracleDbType.VarChar).Value = selectedColumn;
                    }

                    var found = targetCommand.ExecuteScalar();

                    if (found == null || found == DBNull.Value)
                    {
                        return "Q298_TARGET_NOT_FOUND";
                    }
                }

                if (GetState() != ConnectionState.Open || VerifiedConnectionId != expectedConnectionId)
                {
                    return "Q298_SESSION_CHANGED";
                }

                return string.Empty;
            }
            catch (Exception ex)
            {
                return "Q298_VERIFICATION_FAILED: " + ex.Message;
            }
        }

        public int ExecuteSingleNonQueryOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            if (expectedConnectionId == Guid.Empty || GetState() != ConnectionState.Open || VerifiedConnectionId != expectedConnectionId || _command == null || _transaction == null)
            {
                errorMessage = "Q298_SESSION_CHANGED";
                return 0;
            }

            return ExecuteSingleNonQueryCore(sql, out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand);
        }

        //Shared execution logic. Does not open connections or retry; QueryCompleted is raised once.
        private int ExecuteSingleNonQueryCore(string sql, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;

            var affectedRows = 0;

            try
            {
                using (var script = new OracleScript(sql)) //20241110 避免傳入的 SQL 有分號，將 sql 拆解之後，取第一個 SQL
                {
                    var scriptText = script.Statements[0].Text;
                    var statementType = script.Statements[0].StatementType.ToString();

                    _command.CommandType = CommandType.Text;
                    _command.CommandText = scriptText;
                    _command.CommandTimeout = QueryTimeout;
                    _command.Connection = _conn;
                    affectedRows = _command.ExecuteNonQuery();

                    GetResultString(statementType, GetFirstWord(scriptText), affectedRows, out _sqlStatementType, scriptText);

                    DatabaseTransactionStatePolicy.Apply
                    (
                        DataSourceType.Oracle,
                        _sqlStatementType,
                        ref hasPendingTransactionAfterExecute,
                        ref isTransactionClosedBySqlCommand
                    );
                }
            }
            catch (OracleException ex)
            {
                errorMessage = ex.Message;
            }
            catch (InvalidOperationException ex)
            {
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
            }
            finally
            {
                NotifyQueryCompleted();
            }

            return affectedRows;
        }

        public string GetResultString(string mode, string firstWord, int rowsCount, out string sqlStatementType, string sql = "")
        {
            var result = string.Empty;
            var affectedRows = $"{rowsCount} row{(rowsCount > 1 ? "s" : string.Empty)}";

            switch (mode.ToUpper())
            {
                case "SELECT":
                    {
                        _sqlType = "DML";
                        result = "Select script - process ignored! (ExecuteNonQuery)";
                        sqlStatementType = "Select";

                        break;
                    }
                case "WITH":
                    {
                        //20240818 判斷 With 後面跟著的是什麼指令
                        if (!string.IsNullOrEmpty(sql))
                        {
                            var temp = TextHelper.GetTransferString(true, sql, true, true);

                            if (temp.Contains(") DELETE FROM "))
                            {
                                _sqlType = "DML";
                                result = $"With+Delete script - process OK! {affectedRows} deleted.";
                                sqlStatementType = "With\nDelete";
                            }
                            else if (temp.Contains(") SELECT "))
                            {
                                _sqlType = "DML";
                                result = "With+Select script - process OK!";
                                sqlStatementType = "With\nSelect";
                            }
                            else if (temp.Contains(") UPDATE "))
                            {
                                _sqlType = "DML";
                                result = $"With+Update script - process OK! {affectedRows} updated.";
                                sqlStatementType = "With\nUpdate";
                            }
                            else if (temp.Contains(") INSERT INTO "))
                            {
                                _sqlType = "DML";
                                result = $"With+Insert script - process OK! {affectedRows} inserted.";
                                sqlStatementType = "With\nInsert";
                            }
                            else
                            {
                                _sqlType = "With";
                                result = "With script - process OK!";
                                sqlStatementType = "With";
                            }
                        }
                        else
                        {
                            _sqlType = "With";
                            result = "With script - process OK!";
                            sqlStatementType = "With";
                        }

                        break;
                    }
                case "CREATE":
                    {
                        _sqlType = "DDL";
                        result = "Create script - process OK!";
                        sqlStatementType = "Create";

                        break;
                    }
                case "ALTER":
                    {
                        _sqlType = "DDL";
                        result = "Alter script - process OK!";
                        sqlStatementType = "Alter";

                        break;
                    }
                case "BATCH":
                    {
                        _sqlType = "Batch";
                        result = "Batch script - process OK!";
                        sqlStatementType = "Batch";

                        break;
                    }
                case "DROP":
                    {
                        _sqlType = "DDL";
                        result = "Drop script - process OK!";
                        sqlStatementType = "Drop";

                        break;
                    }
                case "EXECUTE":
                    {
                        _sqlType = "Execute";
                        result = "Execute script - process OK!";
                        sqlStatementType = "Execute";
                        break;
                    }
                case "EXTENDED":
                    {
                        _sqlType = "Extended";
                        result = "Extended script - process OK!";
                        sqlStatementType = "Extended";

                        break;
                    }
                case "TRUNCATE":
                    {
                        _sqlType = "DDL";
                        result = "Truncate script - process OK!";
                        sqlStatementType = "Truncate";

                        break;
                    }
                case "ROLLBACK":
                    {
                        _sqlType = "TCL";
                        result = "Rollback script - process OK!";
                        sqlStatementType = "Rollback";

                        break;
                    }
                case "COMMIT":
                    {
                        _sqlType = "TCL";
                        result = "Commit script - process OK!";
                        sqlStatementType = "Commit";

                        break;
                    }
                case "UNKNOWN":
                    {
                        switch (firstWord.ToUpper())
                        {
                            case "GRANT":
                                {
                                    _sqlType = "DCL";
                                    result = "Grant script - process OK!";
                                    sqlStatementType = "Grant";

                                    break;
                                }
                            case "REVOKE":
                                {
                                    _sqlType = "DCL";
                                    result = "Revoke script - process OK!";
                                    sqlStatementType = "Revoke";

                                    break;
                                }
                            case "SAVEPOINT":
                                {
                                    _sqlType = "TCL";
                                    result = "Savepoint script - process OK!";
                                    sqlStatementType = "Savepoint";

                                    break;
                                }
                            case "MERGE":
                                {
                                    _sqlType = "DML";
                                    result = "Merge script - process OK!";
                                    sqlStatementType = "Merge";

                                    break;
                                }
                            case "CALL":
                                {
                                    _sqlType = "DML";
                                    result = "Call script - process OK!";
                                    sqlStatementType = "Call";

                                    break;
                                }
                            case "EXPLAIN":
                                {
                                    _sqlType = "DML";
                                    result = "Explain script - process OK!";
                                    sqlStatementType = "Explain";

                                    break;
                                }
                            case "LOCK":
                                {
                                    _sqlType = "DML";
                                    result = "Lock script - process OK!";
                                    sqlStatementType = "Lock";

                                    break;
                                }
                            case "COMMENT":
                                {
                                    _sqlType = "DDL";
                                    result = "Comment script - process OK!";
                                    sqlStatementType = "Comment";

                                    break;
                                }
                            case "RENAME":
                                {
                                    _sqlType = "DDL";
                                    result = "Rename script - process OK!";
                                    sqlStatementType = "Rename";

                                    break;
                                }
                            default:
                                {
                                    _sqlType = firstWord;
                                    result = $"{firstWord} script - process OK!";
                                    sqlStatementType = "Unknown";

                                    break;
                                }
                        }

                        break;
                    }
                case "INSERT":
                    {
                        _sqlType = "DML";
                        result = $"{affectedRows} inserted.";
                        sqlStatementType = "Insert";

                        break;
                    }
                case "UPDATE":
                    {
                        _sqlType = "DML";
                        result = $"{affectedRows} updated.";
                        sqlStatementType = "Update";

                        break;
                    }
                case "DELETE":
                    {
                        _sqlType = "DML";
                        result = $"{affectedRows} deleted.";
                        sqlStatementType = "Delete";

                        break;
                    }
                default:
                    {
                        _sqlType = firstWord;
                        result = $"{affectedRows} {mode} (undefineMode@JasonQuery)";
                        sqlStatementType = "Unknown";

                        break;
                    }
            }

            return result;
        }

        public DataTable ExecuteQueryToDataTable(string sql, bool showAlertOnError = true)
        {
            var queryWatch = new Stopwatch();
            var rowsCount = 0;
            var hasError = false;
            var dtData = new DataTable();
            var errorMessage = string.Empty;

            try
            {
                EnsureConnectionOpen();

                queryWatch.Start();

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.FetchSize = 1000;
                _command.CommandTimeout = QueryTimeout;
                _command.Connection = _conn;

                using (var dataReader = _command.ExecuteReader(CommandBehavior.Default))
                {
                    dtData.Load(dataReader);
                }

                rowsCount = dtData.Rows.Count;
            }
            catch (ThreadAbortException)
            {
                hasError = true;

                var message = LocalizationHelper.GetLanguageString("Current operation was aborted.", "Global", "Global", "msg", "OperationAborted", "Text");

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (OracleException ex)
            {
                hasError = true;
                errorMessage = $"{ex.Message}\r\n\r\n{sql}";
            }
            catch (Exception ex)
            {
                hasError = true;
                errorMessage = $"{ex.Message}\r\n\r\n{sql}";
            }
            finally
            {
                if (queryWatch.IsRunning)
                {
                    queryWatch.Stop();
                }

                if (!string.IsNullOrEmpty(JasonQueryRepository.DbMotherPid)) //20250510 JasonQueryRepository.DbMotherPid 為空值，表示這是新建立的連線，但尚未保存，不需要「添加 SQL 歷史記錄」
                {
                    var elapsed = queryWatch.Elapsed;
                    var time = string.Empty;

                    if (elapsed.TotalMilliseconds < 1 && elapsed.TotalMilliseconds > 0)
                    {
                        //小於 1 毫秒，直接顯示為微秒級別的值
                        time = "< 0.001";
                    }
                    else
                    {
                        time = $"{elapsed.Minutes:D2}:{elapsed.Seconds:D2}.{elapsed.Milliseconds:D3}";
                    }

                    var result = hasError ? "Error" : "Complete";

                    //20250217 添加 SQL 歷史記錄
                    JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), time, time, rowsCount, result, errorMessage, sql, "JQ_SYSTEM");
                }

                if (showAlertOnError && !string.IsNullOrEmpty(errorMessage))
                {
                    MessageBox.Show(errorMessage, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Error);
                }
            }

            return hasError ? null : dtData;
        }

        private void PublishSqlExecuteErrorIfNeeded(int errorPosition, string accessibleDescription, string executedResult, string errorCode,
                                                    string errorMessage, string errorHint, int finalPosition, string executedSql)
        {
            if (errorPosition == -1)
            {
                return;
            }

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage += "\r\n\r\n" + DatabaseTransactionActionHelper.GetRecoveryRequiredMessage();
            }

            SqlExecuteErrorPayloadBuilder.Publish
            (
                new SqlExecuteErrorPayload
                {
                    AccessibleDescription = accessibleDescription,
                    ExecutedResult = executedResult,
                    ErrorCode = errorCode,
                    ErrorMessage = errorMessage,
                    ErrorHint = errorHint,
                    Position = finalPosition,
                    ExecutedSql = executedSql
                }
            );
        }

        public void EnsureConnectionOpen()
        {
            DatabaseConnectionGuard.EnsureOpen
            (
                GetState,
                ConnectTo
            );
        }

        public bool TryEnsureConnectionOpen(out string errorMessage)
        {
            return DatabaseConnectionGuard.TryEnsureOpen
            (
                GetState,
                ConnectTo,
                out errorMessage
            );
        }

        private bool TryStopCancelledEditorQuery(QueryExecutionRequest executionRequest)
        {
            if (executionRequest?.IsCancellationRequested != true)
            {
                return false;
            }

            //A skipped data dispatch must not publish a previous Reader or the metadata probe's schema.
            TryDisposeAndClearDataReader();

            dtQuerySchema = null;
            return true;
        }

        private bool TryDisposeAndClearDataReader()
        {
            var reader = DataReader;

            if (reader == null)
            {
                return true;
            }

            try
            {
                reader.Dispose();
                return true;
            }
            catch
            {
                return false;
            }
            finally
            {
                DataReader = null;
            }
        }

        private static string GetFirstWord(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
            {
                return string.Empty;
            }

            var match = Regex.Match(sql.TrimStart(), @"^[A-Za-z_]+");

            return match.Success ? match.Value.ToUpperInvariant() : string.Empty;
        }

        private bool TryEnsureTransactionOpen(out string errorMessage)
        {
            errorMessage = string.Empty;

            try
            {
                EnsureConnectionOpen();

                if (_conn == null || _conn.State != ConnectionState.Open)
                {
                    errorMessage = "Oracle connection is not open.";
                    return false;
                }

                if (_transaction == null)
                {
                    _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
                }

                return true;
            }
            catch (OracleException ex)
            {
                errorMessage = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
                return false;
            }
            catch (Exception ex)
            {
                errorMessage = $"ErrorMsg: {ex.Message}";
                return false;
            }
        }

        private void NotifyQueryCompleted()
        {
            QueryCompleted?.Invoke();
        }
    }
}
