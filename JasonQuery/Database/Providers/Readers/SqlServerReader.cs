using Devart.Data.SqlServer;
using JasonQuery.Core.Config;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Diagnostics.SqlServer;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Database.Transactions.LockingQueries;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Core.Sql.Lexing;
using JasonQuery.Core.Text;
using JasonQuery.Database.Internal.Repositories;
using JasonQuery.UI.Forms;
using JasonQuery.UI.Helpers;
using System;
using System.Collections.Generic;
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
    public class SqlServerReader
    {
        public delegate void QueryCompletedEventHandler();
        public event QueryCompletedEventHandler QueryCompleted;
        public SqlDataReader DataReader { get; private set; }
        public DataTable dtQuerySchema { get; set; }
        public int QueryTimeout { get; set; }

        private SqlConnection _conn;
        private SqlTransaction _transaction;
        private SqlCommand _command;
        private string _sqlType = string.Empty;
        private string _sqlStatementType = string.Empty;

        //F7-U2-C3B / LR-S-V02: connection/managed-transaction receipt only. This is NOT database/target authorization.
        //Live scope and exact target checks are the C3-C caller's responsibility.
        private Guid _f7DdlConnectionId = Guid.Empty;

        public Guid CurrentOpenConnectionId
        {
            get
            {
                return _conn != null && _conn.State == ConnectionState.Open && _transaction != null ? _f7DdlConnectionId : Guid.Empty;
            }
        }

        //Explicit Commit/Rollback is still available when a write receipt was revoked.
        internal bool HasOpenManagedBrowserTransaction => _transaction != null && GetState() == ConnectionState.Open;

        public string ConnectTo(string connectionString)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            var errorMessage = string.Empty;

            _f7DdlConnectionId = Guid.Empty;

            _command = new SqlCommand();
            _conn = new SqlConnection(connectionString);

            try
            {
                _conn.Open();
                _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
                _f7DdlConnectionId = Guid.NewGuid();
            }
            catch (SqlException ex)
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
            catch (SqlException ex)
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

                if (_command != null)
                {
                    _command.Transaction = null;
                }

                _transaction?.Dispose();
                _transaction = null;
            }
            catch (SqlException ex)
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
            catch (SqlException ex)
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
            catch (SqlException ex)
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
            var positionAdjust = 1;
            var positionOffset = 0;
            var position = -1;
            var sql = string.Empty;
            var crlf = 0;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;
            var errorMessage2 = string.Empty;

            try
            {
                var temp = executionRequest?.Payload ?? Convert.ToString(sqlQuery);

                if (temp.Length > 10 && temp.Length - temp.Replace(MyGlobal.Separator5, string.Empty).Length == 25)
                {
                    var parts = temp.Replace(MyGlobal.Separator5, MyGlobal.Separator).Split(new[] { MyGlobal.Separator }, StringSplitOptions.None);

                    accessibleDescription = parts[0];
                    int.TryParse(parts[1], out selectionStart);
                    int.TryParse(parts[2], out crlf);
                    sql = parts[3].TrimEnd(' ', ';', '\r', '\n');
                    int.TryParse(parts[4], out startRow);
                    int.TryParse(parts[5], out pageLength);
                }

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.SqlServer, sql, AppConfigHelper.IsNotCommitYet, false);

                EnsureConnectionOpen();

                using (var script = new SqlScript(sql))
                {
                    sql = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n");
                    positionOffset = script.Statements[0].Offset; //去掉註解後，真正要執行的 SQL 指令
                }

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.SqlServer, sql, AppConfigHelper.IsNotCommitYet, false);

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.CommandTimeout = QueryTimeout;
                _command.Connection = _conn;

                var useSinglePassReader = DatabaseLockingQueryExecutionPolicy.ShouldUseSinglePassReader
                (
                    DataSourceType.SqlServer,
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
            catch (SqlException ex)
            {
                errorCode = string.Empty; //20220820 拿掉 ErrorCode，因為它看起來像是一串無意義的負數。
                errorHint = string.Empty;
                errorMessage = ex.Message.Replace("\r\n資料指標並未宣告。", string.Empty).Replace("The cursor was not declared.", string.Empty);
                errorMessage = $"\r\n{errorMessage}";

                var index = errorMessage.IndexOf("\r\n ) AS PAGE_READ_T\r\n LIMIT", StringComparison.OrdinalIgnoreCase);

                if (index > 0)
                {
                    errorMessage = errorMessage.Substring(0, index);
                }

                if (errorMessage.StartsWith("\r\n\r\n", StringComparison.Ordinal))
                {
                    errorMessage = errorMessage.Substring(2);
                }

                var numberMessage = LocalizationHelper.GetLanguageString("Number", "Global", "Global", "msg", "Number", "Text");
                var classMessage = LocalizationHelper.GetLanguageString("Class", "Global", "Global", "msg", "Class", "Text");
                var stateMessage = LocalizationHelper.GetLanguageString("State", "Global", "Global", "msg", "State", "Text");

                var errorMessageFull = AnalysisErrorMessageWithLineNumber(sql, ex.Errors, out errorMessage2, numberMessage, classMessage, stateMessage, MyGlobal.LineName);

                if (string.IsNullOrEmpty(errorMessage2))
                {
                    errorMessageFull = AnalysisErrorMessageWithoutLineNumber(sql, ex.Errors, out errorMessage2, numberMessage, classMessage, stateMessage, MyGlobal.LineName);
                }

                if (string.IsNullOrEmpty(errorMessage2))
                {
                    var from = errorMessage.IndexOf('\'') + 1;
                    var to = errorMessage.LastIndexOf('\'');

                    //20230909 判斷是否有兩個以上的單引號
                    if (from > 0 && to > 0 && to > from)
                    {
                        to = errorMessage.Substring(from).IndexOf('\'') + from;

                        var tempWord = errorMessage.Substring(from, to - from);
                        var parts = sql.Split(new[] { "\r\n" }, StringSplitOptions.None);

                        if (ex.LineNumber > 0 && ex.LineNumber <= parts.Length && parts[ex.LineNumber - 1].IndexOf(tempWord, StringComparison.Ordinal) >= 0)
                        {
                            var temp1 = 0;
                            var temp2 = 0;
                            var positionPerErrLine = parts[ex.LineNumber - 1].IndexOf(tempWord, StringComparison.Ordinal);

                            foreach (var t in parts)
                            {
                                if (ex.LineNumber == temp1 + 1)
                                {
                                    temp2 += positionPerErrLine;
                                    break;
                                }
                                else
                                {
                                    temp2 += t.Length + 2;
                                }

                                temp1++;
                            }

                            position = temp2;
                        }
                        else
                        {
                            var sqlUpper = sql.ToUpper();
                            var tempWordUpper = tempWord.ToUpper();

                            position = sqlUpper.IndexOf(tempWordUpper, StringComparison.Ordinal);
                        }
                    }
                }
                else
                {
                    errorMessage = errorMessageFull;
                }

                position = 0;
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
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
                    sql,
                    errorMessage2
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
            catch (SqlException ex)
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
                {
                    //20231018 Devart.Data.SqlServer 沒有 Blob 相關方法，故借用 PostgreSql.PgSqlBlob
                    var lob = new Devart.Data.PostgreSql.PgSqlBlob(reader.ReadBytes((int)stream.Length));
                    var blob = lob.Value;
                    var hex = new StringBuilder(blob.Length * 2);

                    foreach (byte b in blob)
                    {
                        hex.AppendFormat("{0:x2}", b);
                    }

                    var hexValue = hex.ToString();
                    var sqlText = sql.Replace("{HEX}", hexValue);

                    using (var command = new SqlCommand(sqlText, _conn))
                    {
                        command.CommandType = CommandType.Text;
                        command.CommandTimeout = QueryTimeout;

                        affectedRows = command.ExecuteNonQuery();
                    }
                }
            }
            catch (ThreadAbortException ex)
            {
                errorMessage = ex.Message;
            }
            catch (SqlException ex)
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
            var positionAdjust = 1;
            var positionOffset = 0;
            var position = -1;
            var sql = string.Empty;
            var crlf = 0;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;
            var errorMessage2 = string.Empty;

            try
            {
                var temp = executionRequest?.Payload ?? Convert.ToString(sqlQuery);

                if (temp.Length > 10 && temp.Length - temp.Replace(MyGlobal.Separator5, string.Empty).Length == 15)
                {
                    var parts = temp.Replace(MyGlobal.Separator5, MyGlobal.Separator).Split(new[] { MyGlobal.Separator }, StringSplitOptions.None);

                    accessibleDescription = parts[0];
                    int.TryParse(parts[1], out selectionStart);
                    int.TryParse(parts[2], out crlf);
                    sql = parts[3].TrimEnd(' ', ';', '\r', '\n');
                }

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.SqlServer, sql, AppConfigHelper.IsNotCommitYet, false);

                EnsureConnectionOpen();

                using (var script = new SqlScript(sql))
                {
                    sql = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n");
                    positionOffset = script.Statements[0].Offset; //去掉註解後，真正要執行的 SQL 指令
                }

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.SqlServer, sql, AppConfigHelper.IsNotCommitYet, false);

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.CommandTimeout = QueryTimeout;
                _command.Connection = _conn;

                var useSinglePassReader = DatabaseLockingQueryExecutionPolicy.ShouldUseSinglePassReader
                (
                    DataSourceType.SqlServer,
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
            catch (SqlException ex)
            {
                position = 0;

                if (TextHelper.CheckTextStartWithAndContains(ex.Message, "Parameter", "' is missing"))
                {
                    var temp = TextHelper.GetStringBetween(ex.Message, "'", "'");
                    var word = $":{temp}";

                    position = sql.IndexOf(word, StringComparison.Ordinal) + 1;
                }

                errorCode = string.Empty; //20220820 拿掉 ErrorCode，因為它看起來像是一串無意義的負數。
                errorHint = string.Empty;
                errorMessage = ex.Message.Replace("\r\n資料指標並未宣告。", string.Empty).Replace("The cursor was not declared.", string.Empty);
                errorMessage = $"\r\n{errorMessage}";

                var numberMessage = LocalizationHelper.GetLanguageString("Number", "Global", "Global", "msg", "Number", "Text");
                var classMessage = LocalizationHelper.GetLanguageString("Class", "Global", "Global", "msg", "Class", "Text");
                var stateMessage = LocalizationHelper.GetLanguageString("State", "Global", "Global", "msg", "State", "Text");

                AnalysisErrorMessageWithLineNumber(sql, ex.Errors, out errorMessage2, numberMessage, classMessage, stateMessage, MyGlobal.LineName);

                if (string.IsNullOrEmpty(errorMessage2))
                {
                    AnalysisErrorMessageWithoutLineNumber(sql, ex.Errors, out errorMessage2, numberMessage, classMessage, stateMessage, MyGlobal.LineName);
                }

                if (string.IsNullOrEmpty(errorMessage2))
                {
                    var from = errorMessage.IndexOf('\'') + 1;
                    var to = errorMessage.LastIndexOf('\'');

                    //20230909 判斷是否有兩個以上的單引號
                    if (from >= 0 && to >= 0 && to > from)
                    {
                        to = errorMessage.Substring(from).IndexOf('\'') + from;

                        var tempWord = errorMessage.Substring(from, to - from);
                        var parts = sql.Split(new[] { "\r\n" }, StringSplitOptions.None);

                        if (ex.LineNumber > 0 && ex.LineNumber <= parts.Length && parts[ex.LineNumber - 1].IndexOf(tempWord, StringComparison.Ordinal) >= 0)
                        {
                            var temp1 = 0;
                            var temp2 = 0;
                            var positionPerErrLine = parts[ex.LineNumber - 1].IndexOf(tempWord, StringComparison.Ordinal);

                            foreach (var t in parts)
                            {
                                if (ex.LineNumber == temp1 + 1)
                                {
                                    temp2 += positionPerErrLine;
                                    break;
                                }
                                else
                                {
                                    temp2 += t.Length + 2;
                                }

                                temp1++;
                            }

                            position = temp2;
                        }
                        else
                        {
                            var sqlUpper = sql.ToUpper();
                            var tempWordUpper = tempWord.ToUpper();

                            position = sqlUpper.IndexOf(tempWordUpper, StringComparison.Ordinal);
                        }
                    }
                }
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);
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
                    sql,
                    errorMessage2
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
            var positionAdjust = 1;
            var affectedRows = 0;
            var positionOffset = 0;
            var batchRunQty = 0;
            var dtStartTime = DateTime.Now;
            var queryTime = string.Empty;
            var sql = string.Empty;
            var sqlExecuted = string.Empty;
            var executedResult = string.Empty;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL
            var crlf = 0;
            var queryEditor = LocalizationHelper.GetLanguageString("Query Editor", "Global", "Global", "msg", "QueryEditor", "Text");

            var position = -1;
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;
            var errorMessage2 = string.Empty;
            var seqNo = $"{DateTime.Now:_mmssfff}";

            var hasPendingTransactionAfterExecute = false;
            var isTransactionClosedBySqlCommand = false;

            try
            {
                var temp = executionRequest?.Payload ?? Convert.ToString(sqlQuery);

                if (temp.Length > 10 && temp.Length - temp.Replace(MyGlobal.Separator5, string.Empty).Length == 15)
                {
                    var parts = temp.Replace(MyGlobal.Separator5, MyGlobal.Separator).Split(new[] { MyGlobal.Separator }, StringSplitOptions.None);

                    accessibleDescription = parts[0];
                    int.TryParse(parts[1], out selectionStart);
                    int.TryParse(parts[2], out crlf);
                    sql = parts[3].TrimEnd(' ', ';', '\r', '\n');
                }

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.SqlServer, sql, AppConfigHelper.IsNotCommitYet, true);

                var standaloneUseSql = EditorDatabaseSwitchPolicy.GetStandaloneUseSql(DataSourceType.SqlServer, sql);

                EnsureConnectionOpen();

                using (var script = new SqlScript(standaloneUseSql == null ? sql : string.Empty))
                {
                    //F2-C2-F2: Devart may keep "ALTER ...; COMMIT;" in one Statement.
                    //Split only a trailing standalone managed transaction command.
                    var executionStatements = new List<(string Text, string StatementType, int Offset)>();

                    for (var statementIndex = 0; standaloneUseSql == null && statementIndex < script.Statements.Count; statementIndex++)
                    {
                        var scriptStatement = script.Statements[statementIndex];
                        var parts = SqlServerEditorTransactionSplitter.Split(scriptStatement.Text);

                        executionStatements.Add
                        (
                            (parts[0], scriptStatement.StatementType.ToString(), scriptStatement.Offset)
                        );

                        if (parts.Length == 2)
                        {
                            var action = EditorTransactionCommandPolicy.Classify(parts[1]);
                            var transactionStatementType = action == EditorTransactionAction.Commit ? "COMMIT" : "ROLLBACK";

                            executionStatements.Add
                            (
                                (parts[1], transactionStatementType, scriptStatement.Offset + parts[0].Length)
                            );
                        }
                    }

                    if (standaloneUseSql != null)
                    {
                        executionStatements.Add((standaloneUseSql, "UNKNOWN", 0));
                    }

                    //A splitter must not introduce a USE into an otherwise ordinary script.
                    if (standaloneUseSql == null)
                    {
                        foreach (var statement in executionStatements)
                        {
                            if (EditorDatabaseSwitchPolicy.Evaluate(DataSourceType.SqlServer, statement.Text, false) != EditorDatabaseSwitchDecision.OrdinarySql)
                            {
                                throw new InvalidOperationException(EditorDatabaseSwitchPolicy.MixedBatchMessage);
                            }
                        }
                    }

                    var result = string.Empty;

                    _command.CommandTimeout = QueryTimeout;

                    if (executionStatements.Count > 1)
                    {
                        _command.CommandType = CommandType.Text;
                        _command.Connection = _conn;

                        MyGlobal.ProgressInsertInto = 0;
                        MyGlobal.IsProgressCancel = false;

                        var executeNonQueryScripts = LocalizationHelper.GetLanguageString("Execute non-query SQL scripts", "Global", "Global", "msg", "ExecuteNonQueryScripts", "Text");

                        batchRunQty = executionStatements.Count;

                        using (var form = CreateExecuteNonQueryProgressDialog(executeNonQueryScripts, batchRunQty))
                        {
                            try
                            {
                                form.Show();

                                for (i = 0; i < batchRunQty; i++)
                                {
                                    diagnosticBatchStatement = i + 1;
                                    dtStartTime = DateTime.Now;
                                    positionOffset = executionStatements[i].Offset;
                                    sqlExecuted = executionStatements[i].Text;
                                    affectedRows = 0;

                                    var statementType = executionStatements[i].StatementType;
                                    var sqlExecutedFirstWord = TextHelper.GetFirstWord(sqlExecuted.ToUpper());
                                    var transactionAction = string.Empty;

                                    if (!string.Equals(statementType, "SELECT", StringComparison.OrdinalIgnoreCase))
                                    {
                                        _command.CommandText = sqlExecuted;
                                        affectedRows = ExecuteEditorManagedNonQueryStatement(sqlExecuted, statementType, out transactionAction);

                                        queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);
                                    }

                                    result = GetResultString(statementType, sqlExecutedFirstWord, affectedRows, out _sqlStatementType, sqlExecuted);

                                    executedResult += $"{result}\r\n";

                                    if (!string.IsNullOrEmpty(transactionAction))
                                    {
                                        _sqlStatementType = transactionAction;
                                    }

                                    DatabaseTransactionStatePolicy.Apply
                                    (
                                        DataSourceType.SqlServer,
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
                        var scriptText = executionStatements[0].Text;
                        var statementType = executionStatements[0].StatementType;

                        dtStartTime = DateTime.Now;
                        sqlExecuted = sql;

                        _command.CommandType = CommandType.Text;
                        _command.CommandText = scriptText; //20240706 只有一筆，改用 executionStatements[0].Text，因為 sql 裡面可能會包含註釋
                        _command.CommandTimeout = QueryTimeout;
                        _command.Connection = _conn;

                        string transactionAction;

                        if (standaloneUseSql != null)
                        {
                            EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.SqlServer, standaloneUseSql, AppConfigHelper.IsNotCommitYet, true);
                        }

                        affectedRows = ExecuteEditorManagedNonQueryStatement(scriptText, statementType, out transactionAction);
                        queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);
                        result = GetResultString(statementType, TextHelper.GetFirstWord(scriptText.ToUpper()), affectedRows, out _sqlStatementType, scriptText);

                        executedResult = result;

                        if (executedResult == "Use script - Database changed!")
                        {
                            var databaseName = _conn.Database;

                            if (string.IsNullOrWhiteSpace(databaseName))
                            {
                                throw new InvalidOperationException("The database identity could not be confirmed after USE.");
                            }

                            executedResult = $"Database ({databaseName}) changed!";
                            DatabaseSqlExecutor.DatabaseName = databaseName;
                            MyGlobal.GlobalTemp2 = $"SQLServerSwitchDatabase{MyGlobal.Separator}{accessibleDescription};{databaseName}";
                            MyGlobal.GlobalTemp3 = $"SQLServerSwitchDatabaseByUsing`{databaseName}";
                        }

                        if (!string.IsNullOrEmpty(transactionAction))
                        {
                            _sqlStatementType = transactionAction;
                        }

                        DatabaseTransactionStatePolicy.Apply
                        (
                            DataSourceType.SqlServer,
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
            catch (SqlException ex)
            {
                if (batchRunQty > 0)
                {
                    MyGlobal.ProgressInsertInto = batchRunQty; //for Batch Run
                }

                queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);

                position = 0;
                errorCode = string.Empty; //20220820 拿掉 ErrorCode，因為它看起來像是一串無意義的負數。
                errorHint = string.Empty;
                errorMessage = ex.Message;

                var numberName = LocalizationHelper.GetLanguageString("Number", "Global", "Global", "msg", "Number", "Text");
                var className = LocalizationHelper.GetLanguageString("Class", "Global", "Global", "msg", "Class", "Text");
                var stateName = LocalizationHelper.GetLanguageString("State", "Global", "Global", "msg", "State", "Text");

                var errorMessageFull = AnalysisErrorMessageWithLineNumber(sqlExecuted, ex.Errors, out errorMessage2, numberName, className, stateName, MyGlobal.LineName);

                if (string.IsNullOrEmpty(errorMessage2))
                {
                    errorMessageFull = AnalysisErrorMessageWithoutLineNumber(sqlExecuted, ex.Errors, out errorMessage2, numberName, className, stateName, MyGlobal.LineName);
                }

                if (!string.IsNullOrEmpty(errorMessageFull))
                {
                    errorMessage = errorMessageFull;
                }

                MyGlobal.ExecuteNonQuerySqlHistoryScript = "OK";

                var errorMessageTemp = $"ErrorMsg: {errorMessage}";
                var temp = batchRunQty == 0 ? string.Empty : $"/*Batch {i + 1} of {batchRunQty}*/";
                var batch = $"{temp}{sqlExecuted}";
                var seqNoTemp = $"{_sqlType}{seqNo}";
                var errorHistoryMessage = executionRequest?.PrepareNonQueryHistoryMessage(errorMessageTemp) ?? errorMessageTemp;

                JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), queryTime, queryTime, affectedRows, "Error", errorHistoryMessage, batch, queryEditor, seqNoTemp);

                executionRequest?.MarkNonQueryHistoryMessagePublished(errorHistoryMessage);
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.SqlServer, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);
                position = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (position != -1) //20231104 如果不是 -1，表示有進入其中一個 Exception
                {
                    //錯誤的定位點
                    selectionStart += positionOffset + position + positionAdjust;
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
                    sqlExecuted,
                    errorMessage2
                );

                NotifyQueryCompleted();
            }
        }

        //LR-S-V02/V05: Browser-only operations on an already qualified connection.
        //The caller owns target/SQL qualification and transaction state notification.
        //No operation below may open a connection, begin a transaction, or retry SQL.
        private const string BrowserConnectionChanged = "LRSV02_CONNECTION_CHANGED";
        private const string BrowserTransactionUnverified = "LRSV02_TRANSACTION_UNVERIFIED";
        private const string BrowserPreparationFailed = "LRSV02_PREPARATION_FAILED: ";
        private const string BrowserOutcomeUnknown = "LRSV02_EXECUTION_OUTCOME_UNKNOWN: ";

        private bool TryCaptureVerifiedBrowserConnection(Guid expectedConnectionId, out SqlConnection connection, out SqlTransaction transaction, out string errorMessage)
        {
            connection = _conn;
            transaction = _transaction;

            return IsVerifiedBrowserConnectionCurrent(expectedConnectionId, connection, transaction, out errorMessage);
        }

        private bool IsVerifiedBrowserConnectionCurrent(Guid expectedConnectionId, SqlConnection connection, SqlTransaction transaction, out string errorMessage)
        {
            errorMessage = string.Empty;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return false;
            }

            try
            {
                if (expectedConnectionId == Guid.Empty || CurrentOpenConnectionId != expectedConnectionId
                    || !ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction))
                {
                    errorMessage = BrowserConnectionChanged;
                    return false;
                }

                if (connection == null || transaction == null || connection.State != ConnectionState.Open
                    || !ReferenceEquals(transaction.Connection, connection))
                {
                    errorMessage = BrowserTransactionUnverified;
                    return false;
                }

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = BrowserPreparationFailed + ex.Message;
                return false;
            }
        }

        //A failed dispatch may have reached the server. Revoke only the captured receipt;
        //do not invalidate a replacement connection, retry, or decide the user's transaction.
        private void InvalidateVerifiedBrowserReceipt(Guid expectedConnectionId, SqlConnection connection, SqlTransaction transaction)
        {
            if (_f7DdlConnectionId == expectedConnectionId && ReferenceEquals(_conn, connection) && ReferenceEquals(_transaction, transaction))
            {
                _f7DdlConnectionId = Guid.Empty;
            }
        }

        private SqlCommand CreateVerifiedBrowserCommand(string sql, SqlConnection connection, SqlTransaction transaction)
        {
            return new SqlCommand
            {
                CommandType = CommandType.Text,
                CommandText = sql,
                CommandTimeout = QueryTimeout,
                Connection = connection,
                Transaction = transaction
            };
        }

        //These are internal, caller-generated statements, not a general-purpose SQL parser or authorization boundary.
        private static bool TryGetSingleBrowserStatement(string sql, bool query, bool binary, out string statementText, out string errorMessage)
        {
            statementText = string.Empty;
            errorMessage = string.Empty;

            if (string.IsNullOrWhiteSpace(sql))
            {
                errorMessage = "LRSV02_SQL_EMPTY";
                return false;
            }

            using (var script = new SqlScript(sql))
            {
                if (script.Statements.Count != 1)
                {
                    errorMessage = "LRSV02_SQL_NOT_SINGLE_STATEMENT";
                    return false;
                }

                var statement = script.Statements[0];
                var type = statement.StatementType.ToString();
                var isUpdate = string.Equals(type, "UPDATE", StringComparison.OrdinalIgnoreCase);

                var allowed = query ? string.Equals(type, "SELECT", StringComparison.OrdinalIgnoreCase)
                    : binary ? isUpdate : isUpdate || string.Equals(type, "INSERT", StringComparison.OrdinalIgnoreCase) || string.Equals(type, "DELETE", StringComparison.OrdinalIgnoreCase);

                if (!allowed || string.IsNullOrWhiteSpace(statement.Text))
                {
                    errorMessage = "LRSV02_SQL_OPERATION_MISMATCH";
                    return false;
                }

                statementText = statement.Text;
                return true;
            }
        }

        internal DataTable QueryBrowserTargetOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage)
        {
            if (!TryCaptureVerifiedBrowserConnection(expectedConnectionId, out var connection, out var transaction, out errorMessage))
            {
                return null;
            }

            try
            {
                if (!TryGetSingleBrowserStatement(sql, true, false, out var statementText, out errorMessage))
                {
                    return null;
                }

                using (var command = CreateVerifiedBrowserCommand(statementText, connection, transaction))
                {
                    if (!IsVerifiedBrowserConnectionCurrent(expectedConnectionId, connection, transaction, out errorMessage))
                    {
                        return null;
                    }

                    var data = new DataTable();

                    using (var dataReader = command.ExecuteReader(CommandBehavior.Default))
                    {
                        data.Load(dataReader);
                    }

                    if (!IsVerifiedBrowserConnectionCurrent(expectedConnectionId, connection, transaction, out errorMessage))
                    {
                        data.Dispose();
                        return null;
                    }

                    return data;
                }
            }
            catch (Exception ex)
            {
                errorMessage = "LRSV02_TARGET_QUERY_FAILED: " + ex.Message;
                return null;
            }
        }

        internal bool TryVerifyBrowserDatabaseWritable(Guid expectedConnectionId, out string errorMessage)
        {
            //Use the same verified connection and transaction; do not acquire a new receipt.
            const string sql = "SELECT CONVERT(nvarchar(60), DATABASEPROPERTYEX(DB_NAME(), 'Updateability')) AS Updateability";

            using (var data = QueryBrowserTargetOnVerifiedConnection(sql, expectedConnectionId, out errorMessage))
            {
                if (string.IsNullOrEmpty(errorMessage) && data != null && data.Rows.Count == 1 && data.Columns.Count == 1)
                {
                    var updateability = Convert.ToString(data.Rows[0][0]);

                    if (string.Equals(updateability, "READ_WRITE", StringComparison.OrdinalIgnoreCase))
                    {
                        return true;
                    }

                    if (string.Equals(updateability, "READ_ONLY", StringComparison.OrdinalIgnoreCase))
                    {
                        errorMessage = LocalizationHelper.GetLanguageString("The current database is read-only. No data changes were sent.", "form", nameof(SchemaBrowserForm), "msg", "DatabaseReadOnlyWriteDenied", "Text");
                        return false;
                    }
                }

                Debug.WriteLine("SQL Server Browser Updateability verification failed: " + errorMessage);
                errorMessage = LocalizationHelper.GetLanguageString("Could not verify whether the current database is writable. No data changes were sent.", "form", nameof(SchemaBrowserForm), "msg", "DatabaseWriteabilityUnverified", "Text");

                return false;
            }
        }

        internal int ExecuteBrowserDmlOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage)
        {
            if (!TryCaptureVerifiedBrowserConnection(expectedConnectionId, out var connection, out var transaction, out errorMessage))
            {
                return 0;
            }

            return ExecuteCapturedBrowserDml(sql, false, expectedConnectionId, connection, transaction, out errorMessage);
        }

        internal int UploadBrowserFileOnVerifiedConnection(string sql, string fieldName, string fileName, Guid expectedConnectionId, out string errorMessage)
        {
            //Reject a stale receipt before even accessing the local file.
            if (!TryCaptureVerifiedBrowserConnection(expectedConnectionId, out var connection, out var transaction, out errorMessage))
            {
                return 0;
            }

            try
            {
                const string marker = "{HEX}";
                var position = (sql ?? string.Empty).IndexOf(marker, StringComparison.Ordinal);

                if (string.IsNullOrWhiteSpace(fieldName) || string.IsNullOrWhiteSpace(fileName) || position < 0
                    || sql.IndexOf(marker, position + marker.Length, StringComparison.Ordinal) >= 0)
                {
                    errorMessage = "LRSV02_BINARY_REQUEST_INVALID";
                    return 0;
                }

                //Keep the existing SQL Server hex-literal format. Do not execute a second time.
                var bytes = File.ReadAllBytes(fileName);
                var hex = new StringBuilder(checked(bytes.Length * 2));

                foreach (var value in bytes)
                {
                    hex.AppendFormat("{0:x2}", value);
                }

                var statement = sql.Replace(marker, hex.ToString());

                return ExecuteCapturedBrowserDml(statement, true, expectedConnectionId, connection, transaction, out errorMessage);
            }
            catch (Exception ex)
            {
                errorMessage = BrowserPreparationFailed + ex.Message;
                return 0;
            }
        }

        private int ExecuteCapturedBrowserDml(string sql, bool binary, Guid expectedConnectionId, SqlConnection connection, SqlTransaction transaction, out string errorMessage)
        {
            errorMessage = string.Empty;
            var dispatched = false;

            try
            {
                if (!TryGetSingleBrowserStatement(sql, false, binary, out var statementText, out errorMessage))
                {
                    return 0;
                }

                using (var command = CreateVerifiedBrowserCommand(statementText, connection, transaction))
                {
                    if (!IsVerifiedBrowserConnectionCurrent(expectedConnectionId, connection, transaction, out errorMessage))
                    {
                        return 0;
                    }

                    dispatched = true;

                    var affectedRows = command.ExecuteNonQuery();

                    if (!IsVerifiedBrowserConnectionCurrent(expectedConnectionId, connection, transaction, out var verificationError))
                    {
                        InvalidateVerifiedBrowserReceipt(expectedConnectionId, connection, transaction);
                        errorMessage = BrowserOutcomeUnknown + verificationError;
                    }

                    return affectedRows;
                }
            }
            catch (Exception ex)
            {
                if (dispatched)
                {
                    InvalidateVerifiedBrowserReceipt(expectedConnectionId, connection, transaction);
                }

                errorMessage = (dispatched ? BrowserOutcomeUnknown : BrowserPreparationFailed) + ex.Message;
                return 0;
            }
        }

        internal string SaveBrowserPointOnVerifiedConnection(string savePoint, Guid expectedConnectionId)
        {
            return ExecuteVerifiedBrowserSavepoint(savePoint, expectedConnectionId, false);
        }

        internal string RollbackBrowserPointOnVerifiedConnection(string savePoint, Guid expectedConnectionId)
        {
            return ExecuteVerifiedBrowserSavepoint(savePoint, expectedConnectionId, true);
        }

        private string ExecuteVerifiedBrowserSavepoint(string savePoint, Guid expectedConnectionId, bool restore)
        {
            if (!TryCaptureVerifiedBrowserConnection(expectedConnectionId, out var connection, out var transaction, out var errorMessage))
            {
                return errorMessage;
            }

            //The only supported savepoints are named; never fall back to full transaction rollback.
            if (string.IsNullOrWhiteSpace(savePoint))
            {
                return "LRSV02_SAVEPOINT_NAME_EMPTY";
            }

            var dispatched = false;

            try
            {
                if (!IsVerifiedBrowserConnectionCurrent(expectedConnectionId, connection, transaction, out errorMessage))
                {
                    return errorMessage;
                }

                dispatched = true;

                if (restore)
                {
                    transaction.Rollback(savePoint);
                }
                if (!restore)
                {
                    transaction.Save(savePoint);
                }

                if (!IsVerifiedBrowserConnectionCurrent(expectedConnectionId, connection, transaction, out errorMessage))
                {
                    InvalidateVerifiedBrowserReceipt(expectedConnectionId, connection, transaction);
                    return BrowserOutcomeUnknown + errorMessage;
                }

                return string.Empty;
            }
            catch (Exception ex)
            {
                if (dispatched)
                {
                    InvalidateVerifiedBrowserReceipt(expectedConnectionId, connection, transaction);
                }

                return (dispatched ? BrowserOutcomeUnknown : BrowserPreparationFailed) + ex.Message;
            }
        }

        //F7-U2-C3B: DDL-only. Deliberately does NOT call EnsureConnectionOpen or retry.
        //C3-C must verify live database, table identity, transaction and exact builder SQL on this same physical connection immediately before dispatch.
        public int ExecuteSingleNonQueryOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            return ExecuteVerifiedF7DdlOnConnection(sql, expectedConnectionId, null, null, out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand);
        }

        //Existing Add Column remains distinct. Table DDL entry is explicitly bound to the operation.
        public int ExecuteTableCommentOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            return ExecuteVerifiedF7DdlOnConnection(sql, expectedConnectionId, Core.Database.DdlPreview.TableDdlOperation.Comment, null, out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand);
        }

        internal int ExecuteTableDdlOnVerifiedConnection(string sql, Guid expectedConnectionId, Core.Database.DdlPreview.TableDdlOperation operation, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            return ExecuteVerifiedF7DdlOnConnection(sql, expectedConnectionId, operation, null, out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand);
        }

        //F7-U3-C2B2: Existing Column has its own operation-specific Reader entry.
        //Final caller-side Column identity, preview SQL, transaction, and MySQL definition verification remain mandatory.
        internal int ExecuteColumnDdlOnVerifiedConnection(string sql, Guid expectedConnectionId, Core.Database.DdlPreview.ColumnDdlOperation operation, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            return ExecuteVerifiedF7DdlOnConnection
            (
                sql, expectedConnectionId, null, operation,
                out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand
            );
        }

        private int ExecuteVerifiedF7DdlOnConnection(string sql, Guid expectedConnectionId, Core.Database.DdlPreview.TableDdlOperation? tableOperation, Core.Database.DdlPreview.ColumnDdlOperation? columnOperation, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            //Fail closed without opening a connection or altering the caller's transaction.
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
            var dispatched = false;

            try
            {
                if (connection == null || transaction == null || connection.State != ConnectionState.Open || !ReferenceEquals(transaction.Connection, connection))
                {
                    errorMessage = "F7U2C3B_TRANSACTION_UNVERIFIED";
                    return 0;
                }

                //Retain the existing provider's SQL splitter, but reject batches.
                //Never silently take only Statements[0] for this privileged entry.
                using (var script = new SqlScript(sql))
                {
                    if (script.Statements.Count != 1)
                    {
                        errorMessage = columnOperation.HasValue ? "F7U3C2B2_SQL_NOT_SINGLE_COLUMN_DDL" : tableOperation.HasValue ? "F7U3B2_SQL_NOT_SINGLE_TABLE_DDL" : "F7U2C3B_SQL_NOT_SINGLE_ADD_COLUMN";
                        return 0;
                    }

                    var statement = script.Statements[0];
                    var scriptText = statement.Text;
                    var statementType = statement.StatementType.ToString();

                    //The operation type is selected before statement parsing; never let a Column DDL request fall back to Add Column or Table DDL qualification.
                    var qualifiedSql = columnOperation.HasValue
                        ? Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.SqlServer, columnOperation.Value, scriptText)
                        : tableOperation.HasValue
                            ? Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.SqlServer, tableOperation.Value, scriptText)
                            : string.Equals(statementType, "ALTER", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(scriptText ?? string.Empty, @"^\s*ALTER\s+TABLE\s+.+?\s+ADD\s+(?:COLUMN\s+)?", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

                    if (!qualifiedSql)
                    {
                        errorMessage = columnOperation.HasValue ? "F7U3C2B2_SQL_OPERATION_MISMATCH" : tableOperation.HasValue ? "F7U3B2_SQL_OPERATION_MISMATCH" : "F7U2C3B_SQL_NOT_SINGLE_ADD_COLUMN";
                        return 0;
                    }

                    //Catch a connection replacement during parsing before actual dispatch.
                    if (!ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction)
                        || CurrentOpenConnectionId != expectedConnectionId || connection.State != ConnectionState.Open
                        || !ReferenceEquals(transaction.Connection, connection))
                    {
                        errorMessage = "F7U2C3B_CONNECTION_CHANGED";
                        return 0;
                    }

                    using (var command = new SqlCommand())
                    {
                        command.CommandType = CommandType.Text;
                        command.CommandText = scriptText;
                        command.CommandTimeout = QueryTimeout;
                        command.Connection = connection;
                        command.Transaction = transaction;

                        //After this point, errors may mean the server executed the DDL.
                        //Never auto-reconnect, auto-commit, roll back, or retry.
                        dispatched = true;

                        var affectedRows = command.ExecuteNonQuery();

                        var firstWord = columnOperation.HasValue
                            ? (columnOperation.Value == Core.Database.DdlPreview.ColumnDdlOperation.Drop ? "ALTER" : "EXEC")
                            : tableOperation.HasValue
                                ? (tableOperation.Value == Core.Database.DdlPreview.TableDdlOperation.Rename || tableOperation.Value == Core.Database.DdlPreview.TableDdlOperation.Comment ? "EXEC" : tableOperation.Value.ToString().ToUpperInvariant())
                                : "ALTER";

                        GetResultString(statementType, firstWord, affectedRows, out _sqlStatementType, scriptText);
                        hasPendingTransactionAfterExecute = true;

                        return affectedRows;
                    }
                }
            }
            catch (Exception ex)
            {
                if (dispatched)
                {
                    //A transport failure may hide a successful DDL. Require independent recovery.
                    _f7DdlConnectionId = Guid.Empty;
                }

                errorMessage = dispatched ? "F7U2C3B_EXECUTION_OUTCOME_UNKNOWN: " + ex.Message : "F7U2C3B_PREPARATION_FAILED: " + ex.Message; return 0;
            }
            finally
            {
                if (dispatched)
                {
                    try
                    {
                        NotifyQueryCompleted();
                    }
                    catch (Exception)
                    {
                        //Even UI completion failures cannot leave a reusable DDL token.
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
                using (var script = new SqlScript(sql)) //20241110 避免傳入的 SQL 有分號，將 sql 拆解之後，取第一個 SQL
                {
                    var scriptText = script.Statements[0].Text;
                    var statementType = script.Statements[0].StatementType.ToString();

                    _command.CommandType = CommandType.Text;
                    _command.CommandText = scriptText;
                    _command.CommandTimeout = QueryTimeout;
                    _command.Connection = _conn;
                    affectedRows = _command.ExecuteNonQuery();

                    GetResultString(statementType, TextHelper.GetFirstWord(scriptText.ToUpper()), affectedRows, out _sqlStatementType, scriptText);
                    DatabaseTransactionStatePolicy.Apply
                    (
                        DataSourceType.SqlServer,
                        _sqlStatementType,
                        ref hasPendingTransactionAfterExecute,
                        ref isTransactionClosedBySqlCommand
                    );
                }
            }
            catch (SqlException ex)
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

        //F2-C2-F1: Editor transaction commands share the SAME managed transaction
        //used by the GUI Commit/Rollback buttons. Never dispatch raw COMMIT to the server.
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
                _f7DdlConnectionId = Guid.NewGuid(); //A new transaction must not inherit an old Browser/DDL receipt.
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
                case "EXEC":
                    {
                        _sqlType = "Exec";
                        result = "Exec script - process OK!";
                        sqlStatementType = "Exec";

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
                            case "USE":
                                {
                                    _sqlType = "Use";
                                    result = "Use script - Database changed!";
                                    sqlStatementType = "Use";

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
            catch (SqlException ex) //如果沒有權限也會跑來這裡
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

        private static bool TryExtractQuotedToken(string message, string symbolFrom, string symbolTo, out string token)
        {
            token = string.Empty;

            if (string.IsNullOrEmpty(message) || string.IsNullOrEmpty(symbolFrom) || string.IsNullOrEmpty(symbolTo))
            {
                return false;
            }

            var fromIndex = message.IndexOf(symbolFrom, StringComparison.Ordinal);

            if (fromIndex < 0)
            {
                return false;
            }

            var from = fromIndex + symbolFrom.Length;
            var to = message.IndexOf(symbolTo, from, StringComparison.Ordinal);

            if (to <= from)
            {
                return false;
            }

            token = message.Substring(from, to - from);

            return !string.IsNullOrEmpty(token);
        }

        private static bool IsSqlServerColumnPrefixError(string message)
        {
            return !string.IsNullOrEmpty(message)
                   && message.StartsWith("The column prefix ", StringComparison.OrdinalIgnoreCase)
                   && message.EndsWith(" does not match with a table name or alias name used in the query.", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsInsideSingleQuotedStringForGoldenTest(string text, int index)
        {
            return SqlServerErrorTargetLexicalPolicy.IsInsideSingleQuotedString(text, index);
        }

        internal static bool TryFindSqlServerErrorTokenPositionForTest(string lineText, string message, string token, int startPosition, out int position, out int matchedLength)
        {
            return TryFindSqlServerErrorTokenPosition
            (
                lineText,
                message,
                token,
                startPosition,
                out position,
                out matchedLength
            );
        }

        private static bool TryFindSqlServerErrorTokenPosition(string lineText, string message, string token, int startPosition, out int position, out int matchedLength)
        {
            position = -1;
            matchedLength = 0;

            if (string.IsNullOrEmpty(lineText) || string.IsNullOrEmpty(token))
            {
                return false;
            }

            startPosition = Math.Max(0, Math.Min(startPosition, lineText.Length));

            var tokenizationResult = SqlServerErrorTargetLexicalPolicy.Tokenize
            (
                lineText
            );

            if (IsSqlServerColumnPrefixError(message))
            {
                var prefixToken = $"{token}.";

                if (TryFindSqlServerErrorTokenPositionCore(lineText, prefixToken, startPosition, tokenizationResult, out position, out matchedLength))
                {
                    return true;
                }
            }

            return TryFindSqlServerErrorTokenPositionCore(lineText, token, startPosition, tokenizationResult, out position, out matchedLength);
        }

        private static bool TryFindSqlServerErrorTokenPositionCore(string lineText, string token, int startPosition, SqlTokenizationResult tokenizationResult, out int position, out int matchedLength)
        {
            position = -1;
            matchedLength = 0;

            if (string.IsNullOrEmpty(lineText) || string.IsNullOrEmpty(token))
            {
                return false;
            }

            var searchStart = Math.Max(0, Math.Min(startPosition, lineText.Length));

            while (searchStart <= lineText.Length)
            {
                var index = lineText.IndexOf(token, searchStart, StringComparison.Ordinal);

                if (index < 0)
                {
                    return false;
                }

                //只避開 SQL Server 的單引號字串 literal
                //不避開雙引號，因為 SQL Server 的 "xxx" 常代表 identifier，正是 Invalid column name 的來源
                if (!SqlServerErrorTargetLexicalPolicy.IsInsideSingleQuotedString(tokenizationResult, index))
                {
                    position = index;
                    matchedLength = token.Length;
                    return true;
                }

                searchStart = index + token.Length;
            }

            return false;
        }

        private static string SortSqlServerSecondaryErrorMessage(string errorMessage2)
        {
            if (string.IsNullOrEmpty(errorMessage2))
            {
                return string.Empty;
            }

            var dtLines = new DataTable();

            dtLines.Columns.Add("Line", typeof(int));
            dtLines.Columns.Add("Data");

            var parts = errorMessage2.Split(new[] { MyGlobal.SeparatorPlus3 }, StringSplitOptions.RemoveEmptyEntries);

            foreach (var part in parts)
            {
                var fields = part.Split(new[] { MyGlobal.SeparatorPlus4 }, StringSplitOptions.None);

                if (fields.Length < 3)
                {
                    continue;
                }

                if (!int.TryParse(fields[0], out var line))
                {
                    continue;
                }

                var row = dtLines.NewRow();

                row["Line"] = line;
                row["Data"] = part;
                dtLines.Rows.Add(row);
            }

            if (dtLines.Rows.Count == 0)
            {
                return string.Empty;
            }

            var dv = dtLines.DefaultView;

            dv.Sort = "Line, Data";

            var dtSorted = dv.ToTable();
            var sb = new StringBuilder();

            foreach (DataRow row in dtSorted.Rows)
            {
                sb.Append(row.GetSafeString("Data"));
                sb.Append(MyGlobal.SeparatorPlus3);
            }

            return sb.ToString();
        }

        //使用 Error Line Number 定位字串位置，抓出錯誤字串出現的位置
        private static string AnalysisErrorMessageWithLineNumber(string sql, SqlErrorCollection sqlError, out string errorMessage2, string numberMessage, string classMessage, string stateMessage, string lineNumber)
        {
            errorMessage2 = string.Empty;

            var errorMessageFull = string.Empty;
            var parts = (sql ?? string.Empty).Split(new[] { "\r\n" }, StringSplitOptions.None);
            var dtLines = new DataTable();

            dtLines.Columns.Add("Line", typeof(int));
            dtLines.Columns.Add("Count", typeof(int));
            dtLines.Columns.Add("Position", typeof(int));

            try
            {
                if (sqlError == null || sqlError.Count <= 0)
                {
                    return string.Empty;
                }

                for (var j = 0; j < sqlError.Count; j++)
                {
                    var number = sqlError[j].Number;
                    var lineNumber2 = sqlError[j].LineNumber;
                    var state = sqlError[j].State;
                    var byteClass = sqlError[j].Class;
                    var message = sqlError[j].Message ?? string.Empty;

                    if (number != 16945 && state != 2)
                    {
                        errorMessageFull += $"{numberMessage} {number}, {classMessage} {byteClass}, {stateMessage} {state}, {lineNumber} {lineNumber2}\r\n{message}\r\n";
                    }

                    if (lineNumber2 <= 0 || lineNumber2 > parts.Length)
                    {
                        continue;
                    }

                    var drFilter = dtLines.Select($"Line = {lineNumber2}");
                    var startPosition = 0;

                    if (drFilter.Length > 0)
                    {
                        startPosition = (int)drFilter[0]["Position"];
                    }
                    else
                    {
                        var row = dtLines.NewRow();

                        row["Line"] = lineNumber2;
                        row["Count"] = 0;
                        row["Position"] = 0;
                        dtLines.Rows.Add(row);

                        drFilter = dtLines.Select($"Line = {lineNumber2}");
                    }

                    var lineText = parts[lineNumber2 - 1];

                    for (var i = 0; i < 3; i++) //處理關鍵字的已知三種情境：單引號、雙引號、特殊中文符號
                    {
                        string symbolFrom;
                        string symbolTo;

                        if (i == 0)
                        {
                            symbolFrom = "'";
                            symbolTo = "'";
                        }
                        else if (i == 1)
                        {
                            symbolFrom = "\"";
                            symbolTo = "\"";
                        }
                        else
                        {
                            symbolFrom = "“"; //20250515 SQL Server 11 在簡體中文環境下，會出現這兩個符號
                            symbolTo = "”";
                        }

                        if (!TryExtractQuotedToken(message, symbolFrom, symbolTo, out var tempWord))
                        {
                            continue;
                        }

                        if (!TryFindSqlServerErrorTokenPosition(lineText, message, tempWord, startPosition, out var tempValue, out var matchedLength))
                        {
                            continue;
                        }

                        if (drFilter.Length > 0)
                        {
                            drFilter[0]["Position"] = tempValue + matchedLength;
                        }

                        errorMessage2 += $"{lineNumber2}{MyGlobal.SeparatorPlus4}{tempWord}{MyGlobal.SeparatorPlus4}{tempValue}{MyGlobal.SeparatorPlus3}";
                    }
                }

                errorMessage2 = SortSqlServerSecondaryErrorMessage(errorMessage2);
                errorMessageFull = errorMessageFull.TrimEnd('\r', '\n');
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }

            return errorMessageFull;
        }

        //無法透過 Error Line Number 定位字串位置，改抓錯誤字串第一次出現的位置
        private static string AnalysisErrorMessageWithoutLineNumber(string sql, SqlErrorCollection sqlError, out string errorMessage2, string numberMessage, string classMessage, string stateMessage, string lineNumber)
        {
            errorMessage2 = string.Empty;

            var errorMessageFull = string.Empty;
            var parts = (sql ?? string.Empty).Split(new[] { "\r\n" }, StringSplitOptions.None);

            try
            {
                if (sqlError == null || sqlError.Count <= 0)
                {
                    return string.Empty;
                }

                for (var j = 0; j < sqlError.Count; j++)
                {
                    var number = sqlError[j].Number;
                    var lineNumber2 = sqlError[j].LineNumber;
                    var state = sqlError[j].State;
                    var byteClass = sqlError[j].Class;
                    var message = sqlError[j].Message ?? string.Empty;

                    if (number != 16945 && state != 2)
                    {
                        errorMessageFull += $"{numberMessage} {number}, {classMessage} {byteClass}, {stateMessage} {state}, {lineNumber} {lineNumber2}\r\n{message}\r\n";
                    }

                    for (var i = 0; i < 3; i++) //處理關鍵字的已知三種情境：單引號、雙引號、特殊中文符號
                    {
                        string symbolFrom;
                        string symbolTo;

                        if (i == 0)
                        {
                            symbolFrom = "'";
                            symbolTo = "'";
                        }
                        else if (i == 1)
                        {
                            symbolFrom = "\"";
                            symbolTo = "\"";
                        }
                        else
                        {
                            symbolFrom = "“"; //20250515 SQL Server 11 在簡體中文環境下，會出現這兩個符號
                            symbolTo = "”";
                        }

                        if (!TryExtractQuotedToken(message, symbolFrom, symbolTo, out var tempWord))
                        {
                            continue;
                        }

                        for (var k = 0; k < parts.Length; k++)
                        {
                            if (!TryFindSqlServerErrorTokenPosition(parts[k], message, tempWord, 0, out var tempValue, out _))
                            {
                                continue;
                            }

                            errorMessage2 += $"{k + 1}{MyGlobal.SeparatorPlus4}{tempWord}{MyGlobal.SeparatorPlus4}{tempValue}{MyGlobal.SeparatorPlus3}";
                            break;
                        }
                    }
                }

                errorMessage2 = SortSqlServerSecondaryErrorMessage(errorMessage2);
                errorMessageFull = errorMessageFull.TrimEnd('\r', '\n');
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }

            return errorMessageFull;
        }

        private void PublishSqlExecuteErrorIfNeeded(int errorPosition, string accessibleDescription, string executedResult, string errorCode,
                                                    string errorMessage, string errorHint, int finalPosition, string executedSql, string errorMessage2)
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
                    ExecutedSql = executedSql,
                    SecondaryErrorMessage = errorMessage2,
                    IncludeSecondaryErrorMessage = true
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

        private bool TryEnsureTransactionOpen(out string errorMessage)
        {
            errorMessage = string.Empty;

            try
            {
                EnsureConnectionOpen();

                if (_conn == null || _conn.State != ConnectionState.Open)
                {
                    errorMessage = "SQL Server connection is not open.";
                    return false;
                }

                if (_transaction == null)
                {
                    _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
                    _f7DdlConnectionId = Guid.NewGuid(); //A new transaction must not inherit an old Browser/DDL receipt.
                }

                return true;
            }
            catch (SqlException ex)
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

    //F2-C2-F2: narrow compatibility fix for SQL Server Editor, not a general SQL batch splitter.
    internal static class SqlServerEditorTransactionSplitter
    {
        internal static string[] Split(string statementSql)
        {
            if (string.IsNullOrWhiteSpace(statementSql))
            {
                return new[] { statementSql ?? string.Empty };
            }

            var action = EditorTransactionCommandPolicy.Classify(statementSql);

            if (action != EditorTransactionAction.None)
            {
                return new[] { statementSql };
            }

            var tokens = SqlTokenizer.Tokenize(statementSql, DataSourceType.SqlServer).Tokens;

            foreach (var separator in tokens)
            {
                if (!separator.IsSymbol(";") || separator.Depth != 0)
                {
                    continue;
                }

                var tail = statementSql.Substring(separator.EndExclusive);
                var tailAction = EditorTransactionCommandPolicy.Classify(tail);

                if (tailAction == EditorTransactionAction.None)
                {
                    continue;
                }

                var head = statementSql.Substring(0, separator.EndExclusive);

                if (string.IsNullOrWhiteSpace(head.TrimEnd(';')))
                {
                    continue;
                }

                //Do not allow an earlier transaction control / BEGIN block to escape the managed transaction by being included in the leading SQL batch.
                foreach (var token in tokens)
                {
                    if (token.Start >= separator.Start)
                    {
                        break;
                    }

                    if (token.IsWord("COMMIT") || token.IsWord("ROLLBACK") || token.IsWord("BEGIN"))
                    {
                        throw new InvalidOperationException("Unsupported SQL Server transaction batch. Execute transaction control separately.");
                    }
                }

                return new[] { head, tail };
            }

            //An embedded control must never pass through as a normal SqlCommand batch.
            foreach (var token in tokens)
            {
                if (token.IsWord("COMMIT") || token.IsWord("ROLLBACK"))
                {
                    throw new InvalidOperationException("Unsupported SQL Server transaction batch. Execute transaction control separately.");
                }
            }

            return new[] { statementSql };
        }
    }
}
