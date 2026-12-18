using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.UI.LeftPanel;
using System;
using System.Data;
using System.Text;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private string _sqlNavigatorSourceEditorText;

        internal event Action<QueryForm> SqlNavigatorRefreshed;

        private void RefreshSqlNavigatorPanel()
        {
            var editorText = editor.Text;

            _dtSqlNavigatorTable = BuildSqlNavigatorTable(editorText);
            _sqlNavigatorSourceEditorText = editorText;

            SqlNavigatorRefreshed?.Invoke(this);
        }

        internal SharedSqlNavigatorSnapshot CaptureSharedSqlNavigatorSnapshot()
        {
            return SharedSqlNavigatorSnapshotPolicy.Create
            (
                AccessibleDescription,
                _dtSqlNavigatorTable,
                _sqlNavigatorSourceEditorText
            );
        }

        internal bool IsSharedSqlNavigatorSnapshotCurrent(SharedSqlNavigatorSnapshot snapshot, LeftPanelContext context, string activeIdentity)
        {
            return snapshot != null
                   && !IsDisposed
                   && !Disposing
                   && string.Equals(AccessibleDescription, activeIdentity, StringComparison.Ordinal)
                   && snapshot.IsCurrent(context, activeIdentity, _dtSqlNavigatorTable, editor.Text);
        }

        internal bool TryNavigateSharedSqlNavigatorPosition(SharedSqlNavigatorSnapshot snapshot, LeftPanelContext context, string activeIdentity, int oneBasedPosition)
        {
            if (snapshot == null || IsDisposed || Disposing || InvokeRequired || !_isFormLoadFinished || _isBusy
                || editor == null || editor.IsDisposed || !editor.CanFocus
                || !string.Equals(AccessibleDescription, activeIdentity, StringComparison.Ordinal))
            {
                return false;
            }

            //Revalidate against this QueryForm's live publication and text immediately before moving the caret.
            if (!snapshot.TryResolvePosition(context, activeIdentity, _dtSqlNavigatorTable, editor.Text, oneBasedPosition, out var zeroBasedPosition)
                || zeroBasedPosition >= editor.TextLength)
            {
                return false;
            }

            //Collapse any previous selection, then reuse the existing statement-aware selection path.
            editor.SetSelection(zeroBasedPosition, zeroBasedPosition);
            SelectCurrentBlock();
            editor.Focus();
            editor.ScrollCaret();

            return true;
        }

        private DataTable BuildSqlNavigatorTable(string editorText)
        {
            var table = CreateSqlNavigatorTable();
            var lines = editorText.Split(new[] { "\r\n" }, StringSplitOptions.None);

            var sqlBuilder = new StringBuilder();
            var isSqlBlockStarted = false;
            var sqlBlockStartPosition = -1;
            var position = 1;

            for (var i = 0; i < lines.Length; i++)
            {
                var line = lines[i];

                if (string.IsNullOrWhiteSpace(line))
                {
                    AddSqlNavigatorRowIfNeeded(table, sqlBuilder, sqlBlockStartPosition);

                    sqlBuilder.Clear();
                    isSqlBlockStarted = false;
                    sqlBlockStartPosition = -1;
                    position += line.Length + 2;

                    continue;
                }

                if (!isSqlBlockStarted)
                {
                    isSqlBlockStarted = true;
                    sqlBlockStartPosition = position;
                }

                sqlBuilder.Append(line).Append("\r\n");
                position += line.Length + 2;

                if (i == lines.Length - 1)
                {
                    AddSqlNavigatorRowIfNeeded(table, sqlBuilder, sqlBlockStartPosition);
                }
            }

            return table;
        }

        private static DataTable CreateSqlNavigatorTable()
        {
            var table = new DataTable();

            table.Columns.Add("Type");
            table.Columns.Add("Sql");
            table.Columns.Add("Position", typeof(int));

            return table;
        }

        private void AddSqlNavigatorRowIfNeeded(DataTable table, StringBuilder sqlBuilder, int position)
        {
            var sql = sqlBuilder.ToString().TrimEnd('\r', '\n');

            if (string.IsNullOrWhiteSpace(sql))
            {
                return;
            }

            var row = table.NewRow();

            row["Position"] = position;
            row["Type"] = ResolveSqlNavigatorStatementType(sql);
            row["Sql"] = sql;

            table.Rows.Add(row);
        }

        private string ResolveSqlNavigatorStatementType(string sql)
        {
            var sqlStatementType = "Unknown";

            try
            {
                var script = new Devart.Data.Oracle.OracleScript(sql.Trim());

                if (script == null || script.Statements.Count == 0)
                {
                    return sqlStatementType;
                }

                var statement = script.Statements[0];
                var statementType = statement.StatementType.ToString();
                var firstToken = GetFirstToken(statement.Text).ToUpperInvariant();

                switch (_currentSourceType)
                {
                    case DataSourceType.Oracle:
                        {
                            MyGlobal.OracleReader.GetResultString(statementType, firstToken, 0, out sqlStatementType, sql);
                            break;
                        }
                    case DataSourceType.PostgreSql:
                        {
                            MyGlobal.PostgreSqlReader.GetResultString(statementType, firstToken, 0, out sqlStatementType, sql);
                            break;
                        }
                    case DataSourceType.SqlServer:
                        {
                            MyGlobal.SqlServerReader.GetResultString(statementType, firstToken, 0, out sqlStatementType, sql);
                            break;
                        }
                    case DataSourceType.MySql:
                        {
                            MyGlobal.MySqlReader.GetResultString(statementType, firstToken, 0, out sqlStatementType, sql);
                            break;
                        }
                }

                return sqlStatementType;
            }
            catch
            {
                return "Unknown";
            }
        }

        private static string GetFirstToken(string text)
        {
            if (string.IsNullOrWhiteSpace(text))
            {
                return string.Empty;
            }

            var parts = text.Trim().Split(new[] { ' ', '\t', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries);

            return parts.Length == 0 ? string.Empty : parts[0];
        }
    }
}
