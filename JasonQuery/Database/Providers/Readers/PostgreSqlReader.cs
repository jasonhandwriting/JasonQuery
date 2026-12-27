using Devart.Data.PostgreSql;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Diagnostics.PostgreSql;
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
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

//Devart PostgreSQL free version does not provide PgSqlScript.
//Use OracleScript only as a statement splitter.

namespace JasonQuery.Database.Providers.Readers
{
    public class PostgreSqlReader
    {
        public delegate void QueryCompletedEventHandler();
        public event QueryCompletedEventHandler QueryCompleted;
        public PgSqlDataReader DataReader { get; private set; }
        public DataTable dtQuerySchema { get; set; }
        public int QueryTimeout { get; set; }

        private PgSqlConnection _conn;
        private PgSqlTransaction _transaction;
        private PgSqlCommand _command;
        private string _sqlType = string.Empty;
        private string _sqlStatementType = string.Empty;

        //F7-U2-C3B: per-open-connection token only. This is NOT database/target authorization.
        //Live scope and exact target checks are the C3-C caller's responsibility.
        private Guid _f7DdlConnectionId = Guid.Empty;

        public Guid CurrentOpenConnectionId
        {
            get
            {
                return _conn != null && _conn.State == ConnectionState.Open && _transaction != null ? _f7DdlConnectionId : Guid.Empty;
            }
        }

        //F7-U2-C98: inspect the already-open PostgreSQL connection. Never reconnect here.
        public string CurrentOpenDatabaseName
        {
            get
            {
                return CurrentOpenConnectionId != Guid.Empty ? _conn.Database : string.Empty;
            }
        }


        public string ConnectTo(string connectionString)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            var errorMessage = string.Empty;

            _f7DdlConnectionId = Guid.Empty;

            _command = new PgSqlCommand();
            _conn = new PgSqlConnection(connectionString);

            try
            {
                _conn.Open();
                _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
                _f7DdlConnectionId = Guid.NewGuid();
            }
            catch (PgSqlException ex)
            {
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
            }

            return GetState() == ConnectionState.Open ? string.Empty : errorMessage;
        }

        internal DatabaseTransactionExecutionResult ExecuteVerifiedTransaction(DatabaseTransactionActionKind actionKind)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return new DatabaseTransactionExecutionResult(DatabaseTransactionExecutionOutcome.Unverified, TransactionRecoveryState.BlockedMessage);
            }

            var connection = _conn;
            var transaction = _transaction;
            var command = _command;

            return DatabaseTransactionActionCoordinator.ExecuteManagedTransaction(actionKind, connection, transaction, () =>
            {
                if (ReferenceEquals(_transaction, transaction))
                {
                    //Detach the reader first, even if the provider rejects command cleanup.
                    _transaction = null;

                    if (ReferenceEquals(_conn, connection) && command != null && ReferenceEquals(_command, command)
                        && ReferenceEquals(command.Transaction, transaction))
                    {
                        command.Transaction = null;
                    }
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

                if (_command != null)
                {
                    _command.Transaction = null;
                }

                _transaction?.Dispose();
                _transaction = null;
            }
            catch (PgSqlException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                if (ex.Message != "This PgSqlTransaction has completed; it is no longer usable.") //出現此訊息，實際還是有 Commit 成功！
                {
                    result = $"ErrorMsg: {ex.Message}";
                }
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

            EnsureConnectionOpen();

            try
            {
                _transaction?.Rollback();

                if (_command != null)
                {
                    _command.Transaction = null;
                }

                _transaction?.Dispose();
                _transaction = null;
            }
            catch (PgSqlException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                if (ex.Message != "This PgSqlTransaction has completed; it is no longer usable.")
                {
                    result = $"ErrorMsg: {ex.Message}";
                }
            }

            return result;
        }

        public string SavePoint(string savePoint, string saveSqlHistory = "")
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
            catch (PgSqlException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                if (ex.Message != "This PgSqlTransaction has completed; it is no longer usable.") //出現此訊息，實際還是有 Commit 成功！
                {
                    result = $"ErrorMsg: {ex.Message}";
                }
            }

            return result;
        }

        public string RollbackPoint(string savePoint, string saveSqlHistory = "")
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
            catch (PgSqlException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                if (ex.Message != "This PgSqlTransaction has completed; it is no longer usable.") //出現此訊息，實際還是有 Commit 成功！
                {
                    result = $"ErrorMsg: {ex.Message}";
                }
                else
                {
                    result = "ERROR: no such savepoint\r\nSQL State: 3B001";
                }
            }

            return result;
        }

        public string ReleasePoint(string savePoint, string saveSqlHistory = "")
        {
            var result = string.Empty;

            try
            {
                _transaction.Release(savePoint);
            }
            catch (PgSqlException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                if (ex.Message != "This PgSqlTransaction has completed; it is no longer usable.") //出現此訊息，實際還是有 Commit 成功！
                {
                    result = $"ErrorMsg: {ex.Message}";
                }
            }

            return result;
        }

        public bool Disconnect()
        {
            var success = true;

            _f7DdlConnectionId = Guid.Empty;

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
            var positionAdjust = 0;
            var positionOffset = 0;
            var sql = string.Empty;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var position = -1;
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

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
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
                    DataSourceType.PostgreSql,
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
            catch (PgSqlException ex)
            {
                executionRequest?.ObserveProviderCancellation(string.Equals(ex.ErrorCode, "57014", StringComparison.Ordinal) && string.Equals(ex.Message, "canceling statement due to user request", StringComparison.OrdinalIgnoreCase));

                if (executionRequest?.ProviderCancellationConfirmed == true)
                {
                    TryDisposeAndClearDataReader();

                    dtQuerySchema = null;
                }

                position = ex.Position;
                errorMessage = ex.Message;

                if (errorMessage == "Unexpected server response.")
                {
                    errorMessage += " If you keep getting this error message, please reopen JasonQuery and try again.";
                }

                //202410123 改為判斷 "permission denied for" 開頭，先前判斷的是 "permission denied for relation"
                if ((errorMessage.StartsWith("permission denied for", StringComparison.OrdinalIgnoreCase) || errorMessage.StartsWith("current transaction is aborted, commands ignored", StringComparison.OrdinalIgnoreCase)))
                {
                    position = 0;
                }

                //判斷是否有變數沒有指定？此處 PostgreSQL 並不會回傳 ErrorCode/Hint/Position，所以只能透過字串判斷正確的位置
                if (TextHelper.CheckTextStartWithAndContains(errorMessage, "Parameter", "' is missing"))
                {
                    var temp = TextHelper.GetStringBetween(errorMessage, "'", "'");
                    var word = $":{temp}";

                    position = sql.IndexOf(word, StringComparison.Ordinal) + 1;
                }

                var index = errorMessage.IndexOf("\r\n ) AS PAGE_READ_T\r\n LIMIT", StringComparison.OrdinalIgnoreCase);

                if (index >= 0)
                {
                    errorMessage = errorMessage.Substring(0, index);
                }

                errorCode = string.IsNullOrEmpty(ex.ErrorCode) ? string.Empty : $"ErrorCode: {ex.ErrorCode}\r\nErrorPosition: {position}\r\n";
                errorHint = string.IsNullOrEmpty(ex.Hint) ? string.Empty : $"\r\n\r\n{ex.Hint}";
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (position != -1)
                {
                    //傳回 SQL 錯誤的字串位置、錯誤訊息，由「該 QueryEditor」將錯誤的字串標示波浪底線
                    selectionStart = selectionStart + positionOffset + position + positionAdjust;
                }

                PublishSqlExecuteErrorIfNeeded
                (
                    position,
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

        public DataTable ExecuteQueryPaged100Rows(string sql, int startRow, int pageLength, out bool isRollback, out bool isPermissionDenied, out string errorMessage, out string errorCode, out DataTable dtSchema)
        {
            errorMessage = string.Empty;
            errorCode = string.Empty;
            isRollback = false;
            isPermissionDenied = false;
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
            catch (PgSqlException ex)
            {
                if (ex.Message == "current transaction is aborted, commands ignored until end of transaction block")
                {
                    isRollback = true;
                    Rollback();
                }
                else if (ex.Message.StartsWith("permission denied for", StringComparison.OrdinalIgnoreCase)) //202410123 改為判斷 "permission denied for" 開頭，先前判斷的是 "permission denied for relation"
                {
                    isPermissionDenied = true;
                }

                var temp = isPermissionDenied ? $"\r\n\r\n{sql}" : string.Empty;

                errorMessage = $"{ex.Message}{temp}";
                errorCode = ex.ErrorCode;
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

        //Browser-owned reads must not roll back the enclosing user transaction.
        internal DataTable ExecuteBrowserQueryPaged100Rows(string sql, int startRow, int pageLength, out string errorMessage, out DataTable dtSchema)
        {
            errorMessage = string.Empty;
            dtSchema = null;

            DataTable result = null;
            DataTable schema = null;

            try
            {
                result = ExecuteBrowserReadWithSavepoint("jq_browser_", (connection, transaction) =>
                {
                    var data = new DataTable();

                    using (var command = new PgSqlCommand())
                    {
                        command.CommandType = CommandType.Text;
                        command.CommandText = sql;
                        command.CommandTimeout = QueryTimeout;
                        command.FetchSize = 1000;
                        command.Connection = connection;
                        command.Transaction = transaction;

                        //Keep the existing two-phase KeyInfo / data page design in one savepoint scope.
                        var schemaContext = new TraceLogContext { Category = "Database", RequestedRows = 0, Message = "Two-phase paged query" };

                        using (TraceLogger.Time("Database", "ExecutePageReader.KeyInfo", schemaContext))
                        using (var schemaReader = command.ExecutePageReader(CommandBehavior.KeyInfo, 0, 0))
                        {
                            schema = schemaReader.GetSchemaTable();
                            schemaContext.ColumnCount = schema?.Rows.Count;
                        }

                        if (schema == null)
                        {
                            throw new InvalidOperationException("PostgreSQL Browser column metadata is unavailable.");
                        }

                        if (pageLength > 0)
                        {
                            var dataContext = new TraceLogContext { Category = "Database", RequestedRows = pageLength, Message = "Two-phase paged query" };

                            using (TraceLogger.Time("Database", "ExecutePageReader.DataPage", dataContext))
                            using (var dataReader = command.ExecutePageReader(CommandBehavior.Default, startRow, pageLength))
                            {
                                data.Load(dataReader);
                                dataContext.ReturnedRows = data.Rows.Count;
                                dataContext.ColumnCount = data.Columns.Count;
                            }
                        }
                    }

                    return data;
                });

                dtSchema = schema;
            }
            catch (Exception ex)
            {
                errorMessage = DescribeBrowserReadFailure(ex);
            }
            finally
            {
                if (!string.IsNullOrEmpty(JasonQueryRepository.DbMotherPid))
                {
                    var status = string.IsNullOrEmpty(errorMessage) ? "Complete" : "Error";

                    JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), string.Empty, string.Empty, result?.Rows.Count ?? 0, status, errorMessage, sql, "JQ_SYSTEM");
                }
            }

            return result;
        }

        private static string DescribeBrowserReadFailure(Exception ex)
        {
            var message = ex.Message;
            var aggregate = ex as AggregateException;

            if (aggregate != null)
            {
                foreach (var error in aggregate.Flatten().InnerExceptions)
                {
                    message += "\r\n" + error.Message;
                }
            }
            else if (ex.InnerException != null)
            {
                message += "\r\n" + ex.InnerException.GetBaseException().Message;
            }

            return message;
        }

        private T ExecuteBrowserReadWithSavepoint<T>(string prefix, Func<PgSqlConnection, PgSqlTransaction, T> read)
        {
            //Do not manufacture a replacement transaction while a user transaction is pending.
            if (AppConfigHelper.IsNotCommitYet && (_conn == null || _conn.State != ConnectionState.Open || _transaction == null))
            {
                throw new InvalidOperationException("The pending PostgreSQL transaction is unavailable. No Browser query was executed.");
            }

            if (!TryEnsureTransactionOpen(out var transactionError))
            {
                throw new InvalidOperationException("PostgreSQL Browser query was not executed because its transaction is unavailable: " + transactionError);
            }

            var connection = _conn;
            var transaction = _transaction;
            var savepointName = prefix + Guid.NewGuid().ToString("N");

            Action verify = () =>
            {
                if (connection == null || transaction == null || connection.State != ConnectionState.Open
                    || !ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction)
                    || !ReferenceEquals(transaction.Connection, connection))
                {
                    throw new InvalidOperationException("The PostgreSQL Browser transaction changed. No recovery on a replacement transaction is allowed.");
                }
            };

            return PostgreSqlMetadataSavepointExecutor.Execute
            (
                () => { verify(); transaction.Save(savepointName); },
                () => { verify(); return read(connection, transaction); },
                () => { verify(); transaction.Rollback(savepointName); },
                () => { verify(); transaction.Release(savepointName); }
            );
        }

        internal DataTable ExecuteBrowserMetadataQueryToDataTable(string sql)
        {
            //Reuse the existing metadata implementation and its SQL History recording.
            //In particular, never reopen a missing pending transaction.
            if (AppConfigHelper.IsNotCommitYet && (_conn == null || _conn.State != ConnectionState.Open || _transaction == null))
            {
                throw new InvalidOperationException("The pending PostgreSQL transaction is unavailable. No Browser metadata query was executed.");
            }

            return ExecuteMetadataQueryToDataTable(sql);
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
                using (var command = new PgSqlCommand(sql, _conn))
                {
                    var lob = new PgSqlBlob(reader.ReadBytes((int)stream.Length));
                    var param = command.Parameters.Add(fieldName, lob);

                    affectedRows = command.ExecuteNonQuery();
                }
            }
            catch (ThreadAbortException ex)
            {
                errorMessage = ex.Message;
            }
            catch (PgSqlException ex)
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
            var positionAdjust = 0;
            var positionOffset = 0;
            var sql = string.Empty;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var position = -1;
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

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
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
                    DataSourceType.PostgreSql,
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
            catch (PgSqlException ex)
            {
                executionRequest?.ObserveProviderCancellation(string.Equals(ex.ErrorCode, "57014", StringComparison.Ordinal) && string.Equals(ex.Message, "canceling statement due to user request", StringComparison.OrdinalIgnoreCase));

                if (executionRequest?.ProviderCancellationConfirmed == true)
                {
                    TryDisposeAndClearDataReader();

                    dtQuerySchema = null;
                }

                position = ex.Position;
                errorMessage = ex.Message;

                if (errorMessage == "Unexpected server response.")
                {
                    errorMessage += " If you keep getting this error message, please reopen JasonQuery and try again.";
                }

                //錯誤的定位點若往前抓，就要調整這個地方
                //202410123 改為判斷 "permission denied for" 開頭
                if (position == -15 && (errorMessage.StartsWith("permission denied for", StringComparison.OrdinalIgnoreCase) || errorMessage.StartsWith("current transaction is aborted, commands ignored", StringComparison.OrdinalIgnoreCase)))
                {
                    position = 0;
                }

                //判斷是否有變數沒有指定？此處 PostgreSQL 並不會回傳 ErrorCode/Hint/Position，所以只能透過字串判斷正確的位置
                if (TextHelper.CheckTextStartWithAndContains(errorMessage, "Parameter", "' is missing"))
                {
                    var temp = TextHelper.GetStringBetween(errorMessage, "'", "'");
                    var word = $":{temp}";

                    position = sql.IndexOf(word, StringComparison.Ordinal) + 1;
                }

                errorCode = string.IsNullOrEmpty(ex.ErrorCode) ? string.Empty : $"ErrorCode: {ex.ErrorCode}\r\nErrorPosition: {position}\r\n";
                errorHint = string.IsNullOrEmpty(ex.Hint) ? string.Empty : $"\r\n\r\n{ex.Hint}";
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (position != -1) //20231104 如果不是 -1，表示有進入其中一個 Exception
                {
                    //傳回 SQL 錯誤的字串位置、錯誤訊息，由「該 QueryEditor」將錯誤的字串標示波浪底線
                    selectionStart = selectionStart + positionOffset + position + positionAdjust;
                }

                PublishSqlExecuteErrorIfNeeded
                (
                    position,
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

            var position = -1;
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

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
                {
                    var result = string.Empty;

                    _command.CommandTimeout = QueryTimeout;

                    if (script.Statements.Count > 1)
                    {
                        _command.CommandType = CommandType.Text;
                        _command.Connection = _conn;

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
                                    var transactionAction = string.Empty;

                                    if (!string.Equals(statementType, "SELECT", StringComparison.OrdinalIgnoreCase))
                                    {
                                        _command.CommandText = sqlExecuted;
                                        affectedRows = ExecuteEditorManagedNonQueryStatement(sqlExecuted, statementType, out transactionAction);

                                        queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);
                                    }

                                    result = GetResultString(statementType, GetFirstWord(sqlExecuted), affectedRows, out _sqlStatementType, sqlExecuted);

                                    executedResult += $"{result}\r\n";

                                    if (!string.IsNullOrEmpty(transactionAction))
                                    {
                                        _sqlStatementType = transactionAction;
                                    }

                                    DatabaseTransactionStatePolicy.Apply
                                    (
                                        DataSourceType.PostgreSql,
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

                                    executedResult += $"{temp}\r\n";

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

                        string transactionAction;

                        affectedRows = ExecuteEditorManagedNonQueryStatement(scriptText, statementType, out transactionAction);

                        queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);

                        result = GetResultString(statementType, GetFirstWord(scriptText), affectedRows, out _sqlStatementType, scriptText); //單一 SQL
                        executedResult = result;

                        if (!string.IsNullOrEmpty(transactionAction))
                        {
                            _sqlStatementType = transactionAction;
                        }

                        DatabaseTransactionStatePolicy.Apply
                        (
                            DataSourceType.PostgreSql,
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
            catch (PgSqlException ex)
            {
                executionRequest?.ObserveProviderCancellation(string.Equals(ex.ErrorCode, "57014", StringComparison.Ordinal) && string.Equals(ex.Message, "canceling statement due to user request", StringComparison.OrdinalIgnoreCase));

                if (batchRunQty > 0)
                {
                    MyGlobal.ProgressInsertInto = batchRunQty; //for Batch Run
                }

                queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);

                position = ex.Position;
                errorCode = string.IsNullOrEmpty(ex.ErrorCode) ? string.Empty : $"ErrorCode: {ex.ErrorCode}\r\nErrorPosition: {position}\r\n";
                errorHint = string.IsNullOrEmpty(ex.Hint) ? string.Empty : $"{(string.IsNullOrEmpty(errorCode) ? string.Empty : "\r\n")}{ex.Hint}";

                var temp01 = !string.IsNullOrEmpty(ex.DetailMessage) ? $"{"\r\nDetailMsg: "}{ex.DetailMessage}" : string.Empty;

                errorMessage = $"{ex.Message}{temp01}";

                MyGlobal.ExecuteNonQuerySqlHistoryScript = "OK";

                var errorMessageTemp = $"ErrorMsg: {errorMessage}";
                var temp02 = batchRunQty == 0 ? string.Empty : $"/*Batch {i + 1} of {batchRunQty}*/";
                var batch = $"{temp02}{sqlExecuted}";
                var seqNoTemp = $"{_sqlType}{seqNo}";

                if (ex.ErrorCode == "22001")
                {
                    var diagnosticSql = string.IsNullOrWhiteSpace(_command?.CommandText) ? sqlExecuted : _command.CommandText;
                    var metadataProvider = new PostgreSqlColumnLengthMetadataProvider(DatabaseSqlExecutor.dtSchema);

                    var diagnostic = PostgreSqlStringLengthErrorAnalyzer.TryAnalyze
                    (
                        diagnosticSql,
                        ex.Message,
                        metadataProvider
                    );

                    if (diagnostic.HasDiagnosticMessage)
                    {
                        errorMessage = $"{errorMessage}\r\n\r\n{diagnostic.Message}";
                        errorMessageTemp = $"ErrorMsg: {errorMessage}";
                    }
                }

                var errorHistoryMessage = executionRequest?.PrepareNonQueryHistoryMessage(errorMessageTemp) ?? errorMessageTemp;

                JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), queryTime, queryTime, affectedRows, executionRequest?.ProviderCancellationConfirmed == true ? "Cancel" : "Error", errorHistoryMessage, batch, queryEditor, seqNoTemp);

                executionRequest?.MarkNonQueryHistoryMessagePublished(errorHistoryMessage);
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.PostgreSql, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (position != -1) //20231104 如果不是 -1，表示有進入其中一個 Exception
                {
                    //傳回 SQL 錯誤的字串位置、錯誤訊息，由「該 QueryEditor」將錯誤的字串標示波浪底線
                    selectionStart = selectionStart + positionOffset + position; //錯誤的定位點
                }

                PublishSqlExecuteErrorIfNeeded
                (
                    position,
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

        //PostgreSQL guided DDL: this entry reuses the same verified physical connection.
        //The final boolean reports SAVEPOINT recovery, never a full transaction rollback.
        public int ExecuteSingleNonQueryOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            bool ignoredSavepointRestored;

            return ExecuteSingleNonQueryOnVerifiedConnection
            (
                sql, expectedConnectionId, out errorMessage,
                out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand,
                out ignoredSavepointRestored
            );
        }

        public int ExecuteSingleNonQueryOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, out bool savepointRestored)
        {
            bool ignoredDispatched;

            return ExecuteSingleNonQueryOnVerifiedConnection
            (
                sql, expectedConnectionId, out errorMessage,
                out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand,
                out savepointRestored, out ignoredDispatched
            );
        }

        //Explicit dispatch receipt prevents the UI from mistaking a known SQL error for a pre-dispatch rejection. Preserve the earlier overloads for existing callers.
        public int ExecuteSingleNonQueryOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, out bool savepointRestored, out bool ddlDispatched)
        {
            return ExecuteGuidedDdlOnVerifiedConnection
            (
                sql, expectedConnectionId, true,
                out errorMessage, out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand, out savepointRestored,
                out ddlDispatched
            );
        }

        //U3-B1: same connection, same savepoint handling, strictly restricted to one Table Comment.
        public int ExecuteTableCommentOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, out bool savepointRestored, out bool ddlDispatched)
        {
            if (!Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableCommentSql(DataSourceType.PostgreSql, sql))
            {
                errorMessage = "F7U3B1_SQL_NOT_TABLE_COMMENT";
                hasPendingTransactionAfterExecute = false;
                isTransactionClosedBySqlCommand = false;
                savepointRestored = false;
                ddlDispatched = false;

                return 0;
            }

            return ExecuteGuidedDdlOnVerifiedConnection
            (
                sql, expectedConnectionId, false,
                out errorMessage, out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand, out savepointRestored,
                out ddlDispatched
            );
        }

        //U3-B2: explicitly qualified Table DDL only. Existing verified connection and Savepoint stay unchanged.
        internal int ExecuteTableDdlOnVerifiedConnection(string sql, Guid expectedConnectionId, Core.Database.DdlPreview.TableDdlOperation operation, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, out bool savepointRestored, out bool ddlDispatched)
        {
            if (!Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.PostgreSql, operation, sql))
            {
                errorMessage = "F7U3B2_SQL_OPERATION_MISMATCH";
                hasPendingTransactionAfterExecute = false;
                isTransactionClosedBySqlCommand = false;
                savepointRestored = false;
                ddlDispatched = false;

                return 0;
            }

            return ExecuteGuidedDdlOnVerifiedConnection
            (
                sql, expectedConnectionId, false,
                out errorMessage, out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand, out savepointRestored,
                out ddlDispatched
            );
        }

        //F7-U3-C2B2: Existing Column only. Same connection, transaction, and savepoint engine as the verified Table DDL path.
        //A caller must separately verify the selected existing Column, exact rebuilt SQL, and (for MySQL) full definition.
        internal int ExecuteColumnDdlOnVerifiedConnection(string sql, Guid expectedConnectionId, Core.Database.DdlPreview.ColumnDdlOperation operation, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, out bool savepointRestored, out bool ddlDispatched)
        {
            if (!Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.PostgreSql, operation, sql))
            {
                errorMessage = "F7U3C2B2_SQL_OPERATION_MISMATCH";
                hasPendingTransactionAfterExecute = false;
                isTransactionClosedBySqlCommand = false;
                savepointRestored = false;
                ddlDispatched = false;

                return 0;
            }

            return ExecuteGuidedDdlOnVerifiedConnection
            (
                sql, expectedConnectionId, false,
                out errorMessage, out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand, out savepointRestored,
                out ddlDispatched
            );
        }

        //Legacy PostgreSQL Table/Column GUI forms opt in without changing SQL Editor behavior.
        //Establish/reuse a transaction BEFORE capturing the physical identity; never reconnect inside the verified Savepoint + DDL + recovery sequence.
        public int ExecuteGuidedDdlWithSavepoint(string sql, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, out bool savepointRestored)
        {
            bool ignoredDispatched;

            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;
            savepointRestored = false;

            //A lost connection with an unfinished transaction is never permission to silently replace the transaction before a GUI DDL operation.
            if (AppConfigHelper.IsNotCommitYet && (_conn == null || _conn.State != ConnectionState.Open || _transaction == null))
            {
                errorMessage = "F7U2C3B_TRANSACTION_UNVERIFIED";
                return 0;
            }

            if (!TryEnsureTransactionOpen(out errorMessage))
            {
                return 0;
            }

            return ExecuteGuidedDdlOnVerifiedConnection
            (
                sql, CurrentOpenConnectionId, false,
                out errorMessage, out hasPendingTransactionAfterExecute,
                out isTransactionClosedBySqlCommand, out savepointRestored,
                out ignoredDispatched
            );
        }

        private int ExecuteGuidedDdlOnVerifiedConnection(string sql, Guid expectedConnectionId, bool requireAddColumn, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, out bool savepointRestored, out bool ddlDispatched)
        {
            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;
            savepointRestored = false;
            ddlDispatched = false;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            if (expectedConnectionId == Guid.Empty || CurrentOpenConnectionId != expectedConnectionId)
            {
                errorMessage = "F7U2C3B_CONNECTION_CHANGED";
                return 0;
            }

            if (string.IsNullOrWhiteSpace(sql))
            {
                errorMessage = "F7U2C3B_SQL_EMPTY";
                return 0;
            }

            var connection = _conn;
            var transaction = _transaction;
            var wasPendingBeforeDdl = AppConfigHelper.IsNotCommitYet;
            var savepointName = "jq_gui_ddl_" + Guid.NewGuid().ToString("N");
            var didDispatch = false;

            try
            {
                Func<bool> samePhysicalTransaction = () =>
                    ReferenceEquals(_conn, connection)
                    && ReferenceEquals(_transaction, transaction)
                    && _f7DdlConnectionId == expectedConnectionId
                    && connection != null
                    && connection.State == ConnectionState.Open
                    && transaction != null
                    && ReferenceEquals(transaction.Connection, connection);

                if (!samePhysicalTransaction())
                {
                    errorMessage = "F7U2C3B_TRANSACTION_UNVERIFIED";
                    return 0;
                }

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
                {
                    if (script.Statements.Count != 1)
                    {
                        errorMessage = "F7U2C3B_SQL_NOT_SINGLE_DDL";
                        return 0;
                    }

                    var statement = script.Statements[0];
                    var scriptText = statement.Text;
                    var statementType = statement.StatementType.ToString();

                    //The qualified NEW F7 entry stays Add-Column-only. Legacy GUI forms may use other single DDL verbs, but cannot inject COMMIT/ROLLBACK.
                    if (requireAddColumn)
                    {
                        if (!string.Equals(statementType, "ALTER", StringComparison.OrdinalIgnoreCase) || !Regex.IsMatch(scriptText ?? string.Empty, @"^\s*ALTER\s+TABLE\s+.+?\s+ADD\s+(?:COLUMN\s+)?", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant))
                        {
                            errorMessage = "F7U2C3B_SQL_NOT_SINGLE_ADD_COLUMN";
                            return 0;
                        }
                    }
                    else if (!Regex.IsMatch(scriptText ?? string.Empty, @"^\s*(?:ALTER|DROP|TRUNCATE|COMMENT)\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant))
                    {
                        errorMessage = "F7U2C3B_SQL_NOT_SINGLE_DDL";
                        return 0;
                    }

                    using (var command = new PgSqlCommand())
                    {
                        command.CommandType = CommandType.Text;
                        command.CommandText = scriptText;
                        command.CommandTimeout = QueryTimeout;
                        command.Connection = connection;
                        command.Transaction = transaction;

                        var savepointResult = PostgreSqlGuidedDdlSavepointExecutor.Execute
                        (
                            samePhysicalTransaction,
                            () => transaction.Save(savepointName),
                            () => command.ExecuteNonQuery(),
                            () => transaction.Rollback(savepointName),
                            () => transaction.Release(savepointName),
                            ex =>
                            {
                                var providerError = ex as PgSqlException;
                                var sqlState = providerError?.ErrorCode ?? string.Empty;

                                return sqlState.Length == 5 && !sqlState.StartsWith("08", StringComparison.Ordinal) && !sqlState.StartsWith("57", StringComparison.Ordinal) && !sqlState.StartsWith("58", StringComparison.Ordinal);
                            }
                        );

                        didDispatch = savepointResult.Dispatched;
                        ddlDispatched = didDispatch;
                        savepointRestored = savepointResult.RestoredToSavepoint;
                        isTransactionClosedBySqlCommand = false;

                        if (savepointResult.Status == "SUCCESS")
                        {
                            GetResultString(statementType, GetFirstWord(scriptText), savepointResult.RowsAffected, out _sqlStatementType, scriptText);

                            hasPendingTransactionAfterExecute = true;
                            return savepointResult.RowsAffected;
                        }

                        //The enclosing transaction remains open after a successful savepoint recovery; it has NOT been committed or fully rolled back.
                        hasPendingTransactionAfterExecute = wasPendingBeforeDdl || (didDispatch && !savepointResult.RestoredToSavepoint);
                        errorMessage = "F7U2C3B_" + savepointResult.Status;

                        if (savepointResult.Error != null)
                        {
                            errorMessage += ": " + savepointResult.Error.Message;
                        }

                        //Authorization is one-shot after any dispatched or uncertain DDL.
                        if (didDispatch || savepointResult.Status == "IDENTITY_UNVERIFIED")
                        {
                            _f7DdlConnectionId = Guid.Empty;
                        }

                        return 0;
                    }
                }
            }
            catch (Exception ex)
            {
                //No full transaction rollback is permitted on this guided path.
                _f7DdlConnectionId = Guid.Empty;
                errorMessage = (didDispatch ? "F7U2C3B_EXECUTION_OUTCOME_UNKNOWN: " : "F7U2C3B_PREPARATION_FAILED: ") + ex.Message;
                hasPendingTransactionAfterExecute = wasPendingBeforeDdl || didDispatch;

                return 0;
            }
            finally
            {
                if (didDispatch)
                {
                    try
                    {
                        NotifyQueryCompleted();
                    }
                    catch (Exception)
                    {
                        _f7DdlConnectionId = Guid.Empty;
                        throw;
                    }
                }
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
            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;

            var affectedRows = 0;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            EnsureConnectionOpen();

            try
            {
                using (var script = new Devart.Data.Oracle.OracleScript(sql)) //20241110 避免傳入的 SQL 有分號，將 sql 拆解之後，取第一個 SQL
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
                        DataSourceType.PostgreSql,
                        _sqlStatementType,
                        ref hasPendingTransactionAfterExecute,
                        ref isTransactionClosedBySqlCommand
                    );
                }
            }
            catch (PgSqlException ex)
            {
                var temp = !string.IsNullOrEmpty(ex.DetailMessage) ? $"\r\nDetailMsg: {ex.DetailMessage}" : string.Empty;

                errorMessage = $"{ex.Message}{temp}";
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

        //F2-C2-F1: Editor transaction commands share the SAME managed transaction used by the GUI Commit/Rollback buttons. Never dispatch raw COMMIT to the server.
        private int ExecuteEditorManagedNonQueryStatement(string statementSql, string statementType, out string transactionAction)
        {
            transactionAction = string.Empty;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                throw new InvalidOperationException(TransactionRecoveryState.BlockedMessage);
            }

            var action = EditorTransactionCommandPolicy.Classify(statementSql);

            if (_conn == null || _conn.State != ConnectionState.Open)
            {
                if (action != EditorTransactionAction.None)
                {
                    TransactionRecoveryState.Current.Observe(DatabaseTransactionExecutionOutcome.TransactionUnavailable);
                }

                throw new InvalidOperationException("The current database connection is not open.");
            }

            if (action == EditorTransactionAction.None && (string.Equals(statementType, "COMMIT", StringComparison.OrdinalIgnoreCase) || string.Equals(statementType, "ROLLBACK", StringComparison.OrdinalIgnoreCase)))
            {
                //Do not let an unrecognized transaction variant bypass the managed transaction.
                throw new InvalidOperationException("Unsupported SQL transaction command. Use COMMIT or ROLLBACK.");
            }

            if (action == EditorTransactionAction.Commit || action == EditorTransactionAction.Rollback)
            {
                var transaction = _transaction;

                if (transaction == null || !ReferenceEquals(transaction.Connection, _conn))
                {
                    TransactionRecoveryState.Current.Observe(DatabaseTransactionExecutionOutcome.TransactionUnavailable);
                    throw new InvalidOperationException("No active managed transaction to commit or roll back.");
                }

                EditorTransactionCommandPolicy.ExecuteWithRecovery(statementSql, TransactionRecoveryState.Current, () =>
                {
                    if (action == EditorTransactionAction.Commit)
                    {
                        transaction.Commit();
                    }
                    else
                    {
                        transaction.Rollback();
                    }

                    return 0;
                });

                transactionAction = action == EditorTransactionAction.Commit ? "COMMIT" : "ROLLBACK";
                _transaction = null;

                //The provider returned normally; cleanup cannot change the confirmed action.
                try
                {
                    _command.Transaction = null;
                }
                catch (Exception ex)
                {
                    DatabaseTransactionActionHelper.LogRecoveryDiagnostic("EditorTransactionDetachFailed", ex.ToString());
                }

                try
                {
                    transaction.Dispose();
                }
                catch (Exception ex)
                {
                    DatabaseTransactionActionHelper.LogRecoveryDiagnostic("EditorTransactionDisposeFailed", ex.ToString());
                }

                return 0;
            }

            if (_transaction == null)
            {
                _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
            }

            _command.Connection = _conn;
            _command.Transaction = _transaction;
            _command.CommandText = statementSql;

            return _command.ExecuteNonQuery();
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
                            case "REFRESH":
                                {
                                    _sqlType = "DDL";
                                    result = "Refresh script - process OK!";
                                    sqlStatementType = "Refresh";

                                    break;
                                }
                            case "CLUSTER":
                                {
                                    _sqlType = "DDL";
                                    result = "Cluster script - process OK!";
                                    sqlStatementType = "Cluster";

                                    break;
                                }
                            case "REINDEX":
                                {
                                    _sqlType = "DDL";
                                    result = "Reindex script - process OK!";
                                    sqlStatementType = "Reindex";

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

        /// <summary>
        /// Runs an internal PostgreSQL metadata SELECT inside a dedicated savepoint.
        /// An error is surfaced to the caller; it never performs a full transaction rollback.
        /// Do not use this method for arbitrary user SQL.
        /// </summary>
        //F7-U3-C3: read the live PostgreSQL identifier limit on the already-verified physical connection/transaction. Never reconnect, commit, roll back, or dispatch DDL.
        internal string ValidateNewIdentifierLengthOnVerifiedConnection(Guid expectedConnectionId, string rawNewName)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            const string unverified = "F7U3C_PG_IDENTIFIER_LIMIT_UNVERIFIED";

            var connection = _conn;
            var transaction = _transaction;

            Func<bool> samePhysicalConnection = () =>
                expectedConnectionId != Guid.Empty
                && CurrentOpenConnectionId == expectedConnectionId
                && ReferenceEquals(_conn, connection)
                && ReferenceEquals(_transaction, transaction)
                && connection != null
                && connection.State == ConnectionState.Open
                && transaction != null
                && ReferenceEquals(transaction.Connection, connection);

            if (!samePhysicalConnection())
            {
                return unverified;
            }

            try
            {
                object serverLimit;

                using (var command = new PgSqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandText = "SHOW max_identifier_length";
                    command.CommandType = CommandType.Text;
                    command.CommandTimeout = QueryTimeout;

                    serverLimit = command.ExecuteScalar();
                }

                if (!samePhysicalConnection() || !int.TryParse(Convert.ToString(serverLimit), out var maxIdentifierBytes) || maxIdentifierBytes <= 0)
                {
                    return unverified;
                }

                return Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.ValidatePostgreSqlNewIdentifierLengthWithDetails(rawNewName, maxIdentifierBytes);
            }
            catch (Exception)
            {
                //Unknown connection or transaction outcome is never permission to execute DDL.
                return unverified;
            }
        }

        public DataTable ExecuteMetadataQueryToDataTable(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
            {
                throw new ArgumentException("Metadata SQL must not be empty.", nameof(sql));
            }

            if (!TryEnsureTransactionOpen(out var transactionError))
            {
                throw new InvalidOperationException("PostgreSQL metadata query was not executed because its transaction is unavailable: " + transactionError);
            }

            var metadataConnection = _conn;
            var metadataTransaction = _transaction;

            Action verify = () =>
            {
                if (metadataConnection == null || metadataTransaction == null || metadataConnection.State != ConnectionState.Open
                    || !ReferenceEquals(_conn, metadataConnection) || !ReferenceEquals(_transaction, metadataTransaction)
                    || !ReferenceEquals(metadataTransaction.Connection, metadataConnection))
                {
                    throw new InvalidOperationException("The PostgreSQL metadata transaction changed.");
                }
            };

            var savepointName = "jq_metadata_" + Guid.NewGuid().ToString("N");
            var queryWatch = Stopwatch.StartNew();

            DataTable result = null;
            Exception failure = null;

            try
            {
                result = PostgreSqlMetadataSavepointExecutor.Execute
                (
                    () => { verify(); metadataTransaction.Save(savepointName); },
                    () =>
                    {
                        verify();

                        var data = new DataTable();

                        using (var metadataCommand = new PgSqlCommand())
                        {
                            metadataCommand.Connection = metadataConnection;
                            metadataCommand.Transaction = metadataTransaction;
                            metadataCommand.CommandText = sql;
                            metadataCommand.CommandType = CommandType.Text;
                            metadataCommand.CommandTimeout = QueryTimeout;
                            metadataCommand.FetchSize = 1000;

                            using (var reader = metadataCommand.ExecuteReader(CommandBehavior.Default))
                            {
                                data.Load(reader);
                            }
                        }

                        return data;
                    },
                    () => { verify(); metadataTransaction.Rollback(savepointName); },
                    () => { verify(); metadataTransaction.Release(savepointName); }
                );

                return result;
            }
            catch (Exception ex)
            {
                failure = ex;
                throw;
            }
            finally
            {
                queryWatch.Stop();

                if (!string.IsNullOrEmpty(JasonQueryRepository.DbMotherPid))
                {
                    var elapsed = queryWatch.Elapsed;
                    var time = elapsed.TotalMilliseconds < 1 && elapsed.TotalMilliseconds > 0 ? "< 0.001" : $"{elapsed.Minutes:D2}:{elapsed.Seconds:D2}.{elapsed.Milliseconds:D3}";

                    try
                    {
                        JasonQueryRepository.UpdateSqlHistory
                        (
                            JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), time, time,
                            result?.Rows.Count ?? 0, failure == null ? "Complete" : "Error",
                            failure?.ToString() ?? string.Empty, sql, "JQ_SYSTEM"
                        );
                    }
                    catch (Exception historyError)
                    {
                        if (failure == null)
                        {
                            throw new InvalidOperationException("PostgreSQL metadata SQL History recording failed.", historyError);
                        }

                        Trace.TraceError("PostgreSQL metadata SQL History recording failed: " + historyError);
                    }
                }
            }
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
            catch (PgSqlException ex)
            {
                hasError = true;
                errorMessage = $"{ex.Message}\r\n\r\n{sql}";

                //20241024 有錯誤提示，緊接著 Rollback，以免造成之後的 SQL 全部無法正常執行
                Rollback();
            }
            catch (Exception ex)
            {
                hasError = true;
                errorMessage = $"{ex.Message}\r\n\r\n{sql}";

                //20241024 有錯誤提示，緊接著 Rollback，以免造成之後的 SQL 全部無法正常執行
                Rollback();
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
            EnsureConnectionOpen(DatabaseSqlExecutor.DbConnectionString);
        }

        public void EnsureConnectionOpen(string connectionString)
        {
            DatabaseConnectionGuard.EnsureOpen
            (
                GetState,
                () => ConnectTo(connectionString)
            );
        }

        public bool TryEnsureConnectionOpen(out string errorMessage)
        {
            return TryEnsureConnectionOpen(DatabaseSqlExecutor.DbConnectionString, out errorMessage);
        }

        public bool TryEnsureConnectionOpen(string connectionString, out string errorMessage)
        {
            return DatabaseConnectionGuard.TryEnsureOpen
            (
                GetState,
                () => ConnectTo(connectionString),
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
                    errorMessage = "PostgreSQL connection is not open.";
                    return false;
                }

                if (_transaction == null)
                {
                    _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
                }

                return true;
            }
            catch (PgSqlException ex)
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

    //Pure orchestration policy for PostgreSQL GUI-guided DDL.
    //Never reconnect, COMMIT, or roll back the enclosing transaction.
    internal sealed class PostgreSqlGuidedDdlSavepointResult
    {
        internal string Status { get; set; }
        internal int RowsAffected { get; set; }
        internal bool Dispatched { get; set; }
        internal bool RestoredToSavepoint { get; set; }
        internal Exception Error { get; set; }
    }

    internal static class PostgreSqlGuidedDdlSavepointExecutor
    {
        internal static PostgreSqlGuidedDdlSavepointResult Execute(Func<bool> samePhysicalTransaction, Action createSavepoint, Func<int> executeDdl, Action rollbackToSavepoint, Action releaseSavepoint, Func<Exception, bool> isConfirmedSqlError)
        {
            if (samePhysicalTransaction == null || createSavepoint == null || executeDdl == null || rollbackToSavepoint == null || releaseSavepoint == null || isConfirmedSqlError == null)
            {
                throw new ArgumentNullException("PostgreSQL guided DDL Savepoint callback");
            }

            var result = new PostgreSqlGuidedDdlSavepointResult();

            Func<bool> trusted = () =>
            {
                try
                {
                    return samePhysicalTransaction();
                }
                catch (Exception)
                {
                    return false;
                }
            };

            if (!trusted())
            {
                result.Status = "IDENTITY_UNVERIFIED";
                return result;
            }

            try
            {
                createSavepoint();
            }
            catch (Exception ex)
            {
                result.Status = "SAVEPOINT_CREATION_FAILED";
                result.Error = ex;

                return result;
            }

            if (!trusted())
            {
                result.Status = "IDENTITY_UNVERIFIED";
                return result;
            }

            try
            {
                result.Dispatched = true;
                result.RowsAffected = executeDdl();
            }
            catch (Exception ex)
            {
                result.Error = ex;

                var confirmedSqlError = false;

                try
                {
                    confirmedSqlError = isConfirmedSqlError(ex);
                }
                catch (Exception)
                {
                    confirmedSqlError = false;
                }

                if (!confirmedSqlError || !trusted())
                {
                    result.Status = "EXECUTION_OUTCOME_UNKNOWN";
                    return result;
                }

                try
                {
                    rollbackToSavepoint();
                }
                catch (Exception rollbackException)
                {
                    result.Status = "SAVEPOINT_RECOVERY_FAILED";
                    result.Error = new AggregateException(ex, rollbackException);

                    return result;
                }

                try
                {
                    releaseSavepoint();
                }
                catch (Exception releaseException)
                {
                    result.Status = "SAVEPOINT_RELEASE_FAILED_AFTER_RECOVERY";
                    result.Error = new AggregateException(ex, releaseException);

                    return result;
                }

                result.RestoredToSavepoint = true;
                result.Status = "SQL_ERROR_SAVEPOINT_RESTORED";

                return result;
            }

            if (!trusted())
            {
                result.Status = "EXECUTION_OUTCOME_UNKNOWN";
                return result;
            }

            try
            {
                releaseSavepoint();
            }
            catch (Exception ex)
            {
                result.Status = "SAVEPOINT_RELEASE_FAILED_AFTER_DDL";
                result.Error = ex;

                return result;
            }

            result.Status = "SUCCESS";
            return result;
        }
    }
}
