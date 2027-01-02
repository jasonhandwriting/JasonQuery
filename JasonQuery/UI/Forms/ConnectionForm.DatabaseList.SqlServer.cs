using C1.Win.C1Input;
using Devart.Data.SqlServer;
using JasonQuery.Core.Config;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Logging;
using JasonQuery.Core.Text;
using System;
using System.Data;
using System.Diagnostics;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class ConnectionForm
    {
        private bool _isUpdatingSqlServerDatabaseList;
        private Action _pendingSqlServerDatabaseListFocus;

        private void cboDatabase_SQLServer_BeforeDropDownOpen(object sender, System.ComponentModel.CancelEventArgs e)
        {
            //An explicit drop-down owns this gesture; discard any queued focus refresh.
            _pendingSqlServerDatabaseListFocus = null;

            if (_isUpdatingSqlServerDatabaseList || IsViewMode)
            {
                e.Cancel = true;
                return;
            }

            try
            {
                c1GridSQLServer.Visible = false;

                if (_isComboBoxKeypressForDatabase)
                {
                    _isComboBoxKeypressForDatabase = false;
                    return;
                }

                UpdateSQLServerDatabaseList();

                //Never open an empty drop-down after a rejected or failed load.
                e.Cancel = _dtDatabaseListInfo_SqlServer == null;
            }
            catch (Exception ex)
            {
                e.Cancel = true;

                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void cboDatabase_SQLServer_DropDownClosed(object sender, DropDownClosedEventArgs e)
        {
            if (_isKeyPressTab)
            {
                _isKeyPressTab = false;
                c1GridSQLServer.Visible = false;
                return;
            }
        }

        private void cboDatabase_SQLServer_DropDownOpened(object sender, EventArgs e)
        {
            c1GridSQLServer.Visible = false;
        }

        private void UpdateSQLServerDatabaseList()
        {
            if (_isUpdatingSqlServerDatabaseList || IsViewMode)
            {
                return;
            }

            var databaseText = cboDatabase_SQLServer.Text;
            var previousCursor = Cursor;
            Action showFailure = null;

            _isUpdatingSqlServerDatabaseList = true;

            try
            {
                Cursor = Cursors.WaitCursor;

                try
                {
                    TraceLogger.RunSqlServerPreConnectOperation(chkLog.Checked && !IsViewMode, traceEnabled =>
                    {
                        var watch = Stopwatch.StartNew();
                        var outcome = "UnexpectedFailure";
                        int? returnedRows = null;

                        try
                        {
                            ClearSqlServerDatabaseList();

                            if (GetSelectedDataSourceType() != DataSourceType.SqlServer || !CheckData(false, false))
                            {
                                outcome = "ValidationRejected";
                                return;
                            }

                            var connectionString = BuildSqlServerDatabaseListConnectionString();

                            if (!TryReadSqlServerDatabaseList(connectionString, traceEnabled, out var table, out var errorMessage, out outcome))
                            {
                                showFailure = () => ShowSqlServerDatabaseListFailure(errorMessage);
                                return;
                            }

                            //Do not mark the list successful until both views have been published.
                            outcome = "UnexpectedFailure";
                            _dtDatabaseListInfo_SqlServer = table;

                            UpdateComboBox(table, cboDatabase_SQLServer);

                            returnedRows = table.Rows.Count;
                            outcome = "Succeeded";
                        }
                        catch (Exception ex)
                        {
                            ClearSqlServerDatabaseList();

                            showFailure = () => ShowSqlServerDatabaseListFailure(ex.Message);
                        }
                        finally
                        {
                            ObserveSqlServerPreConnect(traceEnabled, "DatabaseList", watch, outcome, returnedRows);
                        }
                    });
                }
                finally
                {
                    try
                    {
                        cboDatabase_SQLServer.Text = databaseText;
                    }
                    finally
                    {
                        Cursor = previousCursor;
                    }
                }

                //Report after the diagnostic scope has closed and the cursor has been restored.
                showFailure?.Invoke();
            }
            finally
            {
                _isUpdatingSqlServerDatabaseList = false;
            }
        }

        private string BuildSqlServerDatabaseListConnectionString()
        {
            var builder = new SqlConnectionStringBuilder
            {
                IntegratedSecurity = false,
                UserID = txtUserID_SQLServer.Text,
                Password = txtPassword_SQLServer.Text,
                PersistSecurityInfo = false,
                DataSource = $"{txtServer_SQLServer.Text},{txtPort_SQLServer.Text}",
                ConnectTimeout = 30,
                InitialCatalog = "master",
                Pooling = chkPooling_SQLServer.Checked
            };

            return builder.ConnectionString;
        }

        private bool TryReadSqlServerDatabaseList(string connectionString, bool traceEnabled, out DataTable table, out string errorMessage, out string outcome)
        {
            table = null;
            errorMessage = string.Empty;
            outcome = "UnexpectedFailure";

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                outcome = "RecoveryBlocked";

                return false;
            }

            var candidate = new DataTable();

            try
            {
                using (var connection = new SqlConnection(connectionString))
                {
                    var openWatch = Stopwatch.StartNew();
                    var openOutcome = "UnexpectedFailure";

                    try
                    {
                        connection.Open();
                        openOutcome = "Succeeded";
                    }
                    catch (SqlException)
                    {
                        openOutcome = "ProviderFailed";
                        throw;
                    }
                    finally
                    {
                        ObserveSqlServerPreConnect(traceEnabled, "MetadataOpen", openWatch, openOutcome);
                    }

                    var queryWatch = Stopwatch.StartNew();
                    var queryOutcome = "UnexpectedFailure";

                    try
                    {
                        using (var command = new SqlCommand("SELECT Name FROM master.sys.databases ORDER BY Name", connection))
                        {
                            command.CommandType = CommandType.Text;
                            command.CommandTimeout = 30;

                            using (var reader = command.ExecuteReader(CommandBehavior.Default))
                            {
                                candidate.Load(reader);
                            }
                        }

                        queryOutcome = "Succeeded";
                    }
                    catch (SqlException)
                    {
                        queryOutcome = "ProviderFailed";
                        throw;
                    }
                    finally
                    {
                        ObserveSqlServerPreConnect(traceEnabled, "MetadataQuery", queryWatch, queryOutcome,
                                                   queryOutcome == "Succeeded" ? (int?)candidate.Rows.Count : null);
                    }
                }

                //All local provider resources have been disposed before exposing a result.
                table = candidate;
                outcome = "Succeeded";

                return true;
            }
            catch (SqlException ex)
            {
                errorMessage = ex.Message;
                outcome = "ProviderFailed";
            }
            catch (Exception ex)
            {
                errorMessage = ex.Message;
                outcome = "UnexpectedFailure";
            }
            finally
            {
                if (table == null)
                {
                    candidate.Dispose();
                }
            }

            return false;
        }

        private void InitializeSqlServerDatabaseListInvalidation()
        {
            txtServer_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;
            txtPort_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;
            txtUserID_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;
            txtPassword_SQLServer.TextChanged += InvalidateSqlServerDatabaseList;
        }

        private void InvalidateSqlServerDatabaseList(object sender, EventArgs e)
        {
            _pendingSqlServerDatabaseListFocus = null;

            if (_dtDatabaseListInfo_SqlServer == null && cboDatabase_SQLServer.Items.Count == 0 &&
                c1GridSQLServer.DataSource == null && !c1GridSQLServer.Visible)
            {
                return;
            }

            ClearSqlServerDatabaseList();
        }

        private void ClearSqlServerDatabaseList()
        {
            _pendingSqlServerDatabaseListFocus = null;

            var databaseText = cboDatabase_SQLServer.Text;
            var wasUpdating = _isUpdatingSqlServerDatabaseList;

            _isUpdatingSqlServerDatabaseList = true;

            try
            {
                _dtDatabaseListInfo_SqlServer = null;
                c1GridSQLServer.Visible = false;
                c1GridSQLServer.DataSource = null;
                cboDatabase_SQLServer.Items.Clear();
            }
            finally
            {
                try
                {
                    cboDatabase_SQLServer.Text = databaseText;
                }
                finally
                {
                    _isUpdatingSqlServerDatabaseList = wasUpdating;
                }
            }
        }

        private void ShowSqlServerDatabaseListFailure(string errorMessage)
        {
            var message = BuildTestConnectionFailedMessage
            (
                errorMessage ?? string.Empty,
                $"{txtServer_SQLServer.Text},{txtPort_SQLServer.Text}",
                false,
                true,
                txtConnectionName_SQLServer.Text
            );

            MessageBox.Show(this, message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Error);
        }

        private static void ObserveSqlServerPreConnect(bool traceEnabled, string action, Stopwatch watch, string outcome, int? returnedRows = null)
        {
            watch.Stop();

            if (!traceEnabled)
            {
                return;
            }

            TraceLogger.LogSqlServerPreConnectObservation(action, watch.ElapsedMilliseconds, outcome, returnedRows);
        }

        private int c1GridSQLServer_Filter(string condition0)
        {
            if (_dtDatabaseListInfo_SqlServer == null)
            {
                return 0;
            }

            var dataView = _dtDatabaseListInfo_SqlServer.DefaultView;

            try
            {
                var condition = $"[Name] LIKE '*{condition0}*'";

                dataView.RowFilter = condition;

                if (dataView.Count == 0)
                {
                    dataView.RowFilter = "[Name] LIKE '*'";
                }

                //20220915 將前面幾個字母相符的優先顯示在最前面
                #region
                dataView.Sort = "Name";

                var dtSorted = dataView.ToTable();

                dtSorted.Columns.Add("Sort", typeof(int));

                var j = -1000;
                var filterKeyword = TextHelper.GetStringBetween(condition, "'", "'").Replace("*", string.Empty);
                var count = dtSorted.Rows.Count;

                for (var i = 0; i < count; i++)
                {
                    var name = dtSorted.Rows[i].GetSafeString("Name");

                    if (name.Length >= filterKeyword.Length && name.StartsWith(filterKeyword, StringComparison.OrdinalIgnoreCase))
                    {
                        dtSorted.Rows[i]["Sort"] = j;
                        j++;
                    }
                    else
                    {
                        dtSorted.Rows[i]["Sort"] = i;
                    }
                }

                dataView = dtSorted.DefaultView;
                dataView.Sort = "Sort, Name";
                dtSorted = dataView.ToTable();
                dtSorted.Columns.Remove("Sort");
                #endregion

                c1GridSQLServer.DataSource = dtSorted;

                return dtSorted.Rows.Count;
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                return 0; //按下 Ctrl+J 可能會進到這個例外錯誤
            }
        }

        private void c1GridSQLServer_KeyPress(object sender, KeyPressEventArgs e)
        {
            if (e.KeyChar != 13 && e.KeyChar != 9)
            {
                return;
            }

            _isKeyPressTab = true;
            c1GridSQLServer_PasteColumnName();
            _isKeyPressTab = true;
        }

        private void c1GridSQLServer_PasteColumnName()
        {
            var cellText = c1GridSQLServer[c1GridSQLServer.Row, 0].ToString();

            cboDatabase_SQLServer.Text = cellText;
            c1GridSQLServer.Visible = false;
            cboDatabase_SQLServer.Focus();
            _isKeyPressTab = true;
        }

        private void c1GridSQLServer_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            _isKeyPressTab = true;
            c1GridSQLServer_PasteColumnName();
            _isKeyPressTab = true;
        }

        private void cboDatabase_SQLServer_Enter(object sender, EventArgs e)
        {
            if (_isUpdatingSqlServerDatabaseList || IsViewMode || _pendingSqlServerDatabaseListFocus != null)
            {
                return;
            }

            if (cboDatabase_SQLServer.Items.Count > 0)
            {
                cboDatabase_SQLServer_EnterOrFocus();

                return;
            }

            if (IsDisposed || Disposing || !IsHandleCreated)
            {
                return;
            }

            //Do not open a modal error inside Enter while C1 is still processing a drop-down click.
            //BeforeDropDownOpen can take ownership before the queued focus work runs.
            Action request = null;
            request = () =>
            {
                if (!ReferenceEquals(_pendingSqlServerDatabaseListFocus, request))
                {
                    return;
                }

                _pendingSqlServerDatabaseListFocus = null;

                if (IsDisposed || Disposing || IsViewMode || !cboDatabase_SQLServer.ContainsFocus)
                {
                    return;
                }

                cboDatabase_SQLServer_EnterOrFocus();
            };

            _pendingSqlServerDatabaseListFocus = request;

            try
            {
                BeginInvoke(request);
            }
            catch (InvalidOperationException) when (IsDisposed || Disposing || !IsHandleCreated)
            {
                _pendingSqlServerDatabaseListFocus = null;
            }
        }

        private void cboDatabase_SQLServer_EnterOrFocus()
        {
            if (_isUpdatingSqlServerDatabaseList || IsViewMode)
            {
                return;
            }

            try
            {
                if (cboDatabase_SQLServer.Items.Count == 0 && CheckData(false, false))
                {
                    UpdateSQLServerDatabaseList();
                }

                if (_isKeyPressTab)
                {
                    _isKeyPressTab = false;
                    return;
                }

                var rowCount = c1GridSQLServer_Filter(cboDatabase_SQLServer.Text);

                if (rowCount > 0)
                {
                    ResizeAutoCompleteGrid(c1GridSQLServer, rowCount, 0);
                    c1GridSQLServer.Visible = true;
                }
                else
                {
                    c1GridSQLServer.Visible = false;
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void cboDatabase_SQLServer_KeyDown(object sender, KeyEventArgs e)
        {
            switch (e.KeyCode)
            {
                case Keys.Down:
                    {
                        c1GridSQLServer.Focus();
                        e.SuppressKeyPress = false;
                        break;
                    }
                case Keys.Delete:
                    {
                        _isKeyPressDelete = true; //不能在此處理 Delete 按鍵，因為此時的 cboDatabase_SQLServer.Text 的值是按下 Delete 鍵之前的！
                        break;
                    }
            }
        }

        private void cboDatabase_SQLServer_KeyPress(object sender, KeyPressEventArgs e)
        {
            _isComboBoxKeypressForDatabase = true;
        }

        private void cboDatabase_SQLServer_KeyUp(object sender, KeyEventArgs e)
        {
            try
            {
                if (_isKeyPressTab)
                {
                    _isKeyPressTab = false; //Tab 會回到這裡，不重複處理！
                }
                else if (_isKeyPressEsc)
                {
                    _isKeyPressEsc = false; //ESC 會回到這裡，不重複處理！
                }
                else
                {
                    var rowCount = c1GridSQLServer_Filter(cboDatabase_SQLServer.Text);

                    if (rowCount > 0)
                    {
                        ResizeAutoCompleteGrid(c1GridSQLServer, rowCount, 0);
                        c1GridSQLServer.Visible = true;
                    }
                    else
                    {
                        c1GridSQLServer.Visible = false;
                    }
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void cboDatabase_SQLServer_Leave(object sender, EventArgs e)
        {
            _pendingSqlServerDatabaseListFocus = null;

            if (!c1GridSQLServer.Focused)
            {
                c1GridSQLServer.Visible = false;
            }
        }

        private void cboDatabase_SQLServer_SelectedIndexChanged(object sender, EventArgs e)
        {
            if (_isUpdatingSqlServerDatabaseList || _isComboBoxKeypressForDatabase)
            {
                return; //鍵盤輸入，忽略！
            }

            _isKeyPressTab = true;
        }

        private void cboDatabase_SQLServer_TextChanged(object sender, EventArgs e)
        {
            if (_isUpdatingSqlServerDatabaseList || cboDatabase_SQLServer.Items.Count == 0)
            {
                return;
            }

            if (_isKeyPressDelete)
            {
                _isKeyPressDelete = false;
            }
            else
            {
                return;
            }

            var rowCount = c1GridSQLServer_Filter(cboDatabase_SQLServer.Text);

            if (rowCount > 0)
            {
                ResizeAutoCompleteGrid(c1GridSQLServer, rowCount, 0);
                c1GridSQLServer.Visible = true;
            }
            else
            {
                c1GridSQLServer.Visible = false;
            }
        }
    }
}
