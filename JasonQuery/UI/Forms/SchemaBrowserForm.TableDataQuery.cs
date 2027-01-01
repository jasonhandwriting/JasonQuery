using JasonQuery.Core.Config;
using JasonQuery.Core.Data;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DmlPreview;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.Database.Internal.Repositories;
using System;
using System.Text;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class SchemaBrowserForm
    {
        private string BuildTableDataPreviewSql(SchemaExplorerSelectionInfo selection, string sqlCondition)
        {
            if (selection == null)
            {
                return string.Empty;
            }

            return BuildTableDataPreviewSql
            (
                selection.SchemaNode,
                selection.SchemaDbo,
                selection.SchemaName,
                sqlCondition
            );
        }

        private string BuildTableDataPreviewSql(string schemaNode, string schemaDbo, string schemaName, string sqlCondition)
        {
            return BuildTableDataPreviewSql(schemaNode, schemaDbo, schemaName, sqlCondition, out _, out _, out _);
        }

        private string BuildTableDataPreviewSql(string schemaNode, string schemaDbo, string schemaName, string sqlCondition, out string rawObjectName, out string qualifiedName, out Guid connectionId)
        {
            rawObjectName = string.Empty;
            qualifiedName = string.Empty;
            connectionId = Guid.Empty;

            if (string.IsNullOrWhiteSpace(schemaName))
            {
                return string.Empty;
            }

            var filterCondition = NormalizeTableDataFilterCondition(sqlCondition);
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get the First 500 Records");

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        sbSql.AppendLine($"SELECT ROWID AS {MyGlobal.Row_Id_PK_JQ}, jq.*");
                        sbSql.AppendLine($"  FROM {schemaName} jq");
                        sbSql.Append($" WHERE {filterCondition}");

                        break;
                    }
                case DataSourceType.PostgreSql:
                    {
                        var tableName = DmlPreviewSqlBuilder.BuildTableName(DataSourceType.PostgreSql, schemaNode, schemaName);

                        if (string.IsNullOrEmpty(tableName))
                        {
                            return string.Empty;
                        }

                        var rowIdentityAlias = DmlPreviewSqlBuilder.QuoteIdentifier(DataSourceType.PostgreSql, MyGlobal.Row_Id_PK_JQ);

                        sbSql.AppendLine($"SELECT CTID AS {rowIdentityAlias}, jq.*");
                        sbSql.AppendLine($"  FROM {tableName} jq");
                        sbSql.Append($" WHERE {filterCondition}");

                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        var selection = _currentSchemaBrowserSelection;

                        if (selection == null || !string.Equals(selection.SchemaType, SchemaObjectNames.Tables, StringComparison.Ordinal)
                            || !string.Equals(selection.SchemaNode, schemaNode, StringComparison.Ordinal)
                            || !string.Equals(selection.SchemaDbo, schemaDbo, StringComparison.Ordinal)
                            || !string.Equals(selection.SchemaName, schemaName, StringComparison.Ordinal)
                            || !TryResolveSqlServerBrowserQualifiedName(selection, out qualifiedName, out rawObjectName, out connectionId))
                        {
                            return string.Empty;
                        }

                        sbSql.AppendLine($"SELECT RIGHT('000' + CAST(ROW_NUMBER() OVER (ORDER BY (SELECT NULL)) AS VARCHAR), 3) AS {MyGlobal.Row_Id_PK_JQ}, jq.*");
                        sbSql.AppendLine($"  FROM {qualifiedName} jq");
                        sbSql.Append($" WHERE {filterCondition}");

                        break;
                    }
                case DataSourceType.MySql:
                    {
                        var tableName = BuildSchemaQualifiedTableName(schemaNode, schemaName);

                        sbSql.AppendLine($"SELECT LPAD(@rownum := @rownum + 1, 3, '0') AS {MyGlobal.Row_Id_PK_JQ}, jq.*");
                        sbSql.AppendLine($"  FROM {tableName} jq, (SELECT @rownum := 0) r");
                        sbSql.Append($" WHERE {filterCondition}");

                        break;
                    }
            }

            return sbSql.ToString();
        }

        private static string NormalizeTableDataFilterCondition(string sqlCondition)
        {
            return string.IsNullOrWhiteSpace(sqlCondition) ? "1 = 1" : sqlCondition;
        }

        private static string BuildSchemaQualifiedTableName(string schemaNode, string schemaName)
        {
            if (string.IsNullOrWhiteSpace(schemaNode))
            {
                return schemaName;
            }

            return $"{schemaNode}.{schemaName}";
        }

        //LR-S-V02: a Browser name is three separate raw identifiers, never a dotted display caption.
        private static string BuildSqlServerBrowserQualifiedName(string databaseName, string schemaName, string objectName)
        {
            if (string.IsNullOrWhiteSpace(databaseName) || string.IsNullOrWhiteSpace(schemaName) || string.IsNullOrWhiteSpace(objectName))
            {
                return string.Empty;
            }

            return $"{QuoteSqlServerBrowserRawIdentifier(databaseName)}.{QuoteSqlServerBrowserRawIdentifier(schemaName)}.{QuoteSqlServerBrowserRawIdentifier(objectName)}";
        }

        private static string QuoteSqlServerBrowserRawIdentifier(string identifier)
        {
            return "[" + identifier.Replace("]", "]]") + "]";
        }

        private static string QuoteSqlServerBrowserMetadataLiteral(string value)
        {
            return "N'" + value.Replace("'", "''") + "'";
        }

        //V05 diagnostics are opt-in; user messages contain no engineering state flags.
        private string _sqlServerBrowserTargetFailure = string.Empty;

        private string SqlServerBrowserTargetUnavailable
        {
            get
            {
                var reader = MyGlobal.SqlServerReader;
                var currentId = reader?.CurrentOpenConnectionId ?? Guid.Empty;
                var failure = _sqlServerBrowserTargetFailure;

                if (TraceLogger.IsEnabled)
                {
                    try
                    {
                        var state = reader == null ? "Missing" : reader.GetState().ToString();
                        var reason = string.IsNullOrEmpty(failure) ? "No specific reason recorded" : failure;

                        var diagnostic = $"V05 diagnostic: {reason}"
                                         + $"\r\nState={state}; Pending={AppConfigHelper.IsNotCommitYet}; ManagedTransaction={reader?.HasOpenManagedBrowserTransaction ?? false}"
                                         + $"\r\nCurrentReceipt={currentId != Guid.Empty}; LoadedReceipt={_sqlServerLoadedTargetConnectionId != Guid.Empty}; Match={currentId != Guid.Empty && currentId == _sqlServerLoadedTargetConnectionId}"
                                         + $"\r\nTab={GetCurrentSchemaBrowserTabName()}; Reload={_browserDataNeedsReload}; ApplyRequiresReload={_tableApplyRequiresReload}";

                        TraceLogger.LogStage("SchemaBrowser", "V05.TargetVerificationRejected", new TraceLogContext { Message = diagnostic });
                    }
                    catch (Exception)
                    {
                        //Diagnostics must never prevent a safety rejection or its warning.
                    }
                }

                var explanation = failure == "EditTarget.LoadedReceiptOrObjectMismatch" && currentId != Guid.Empty && _sqlServerLoadedTargetConnectionId != Guid.Empty && currentId != _sqlServerLoadedTargetConnectionId
                    ? LocalizationHelper.GetLanguageString("The displayed data may be outdated and cannot be edited safely.", "form", nameof(SchemaBrowserForm), "msg", "BrowserLoadedDataOutdated", "Text")
                    : LocalizationHelper.GetLanguageString("The current database object, connection, or transaction could not be verified. The operation was stopped for safety.", "form", nameof(SchemaBrowserForm), "msg", "BrowserTargetUnavailable", "Text");

                return explanation + "\r\n\r\n" + LocalizationHelper.GetLanguageString("Preserve any unapplied changes you need and verify the transaction state before reloading data or reopening the Browser.", "form", nameof(SchemaBrowserForm), "msg", "BrowserPreserveLocalChanges", "Text") + "\r\n\r\n" + GetRuntimeLogReportGuidance();
            }
        }

        private static string GetRuntimeLogReportGuidance()
        {
            var option = LocalizationHelper.GetLanguageString("Enable Execution Logs (Advanced)", "form", "ConnectionForm", "object", "chkLog", "Text");
            var guidance = LocalizationHelper.GetLanguageString("If the problem persists, verify the transaction state and safely end the current connection. Select \"{RuntimeLogsOption}\" in the database connection window, reconnect, and reproduce the issue in a safe test environment. Review and remove sensitive information from the logs before submitting a GitHub issue. For security vulnerabilities, use private vulnerability reporting.", "Global", "Global", "msg", "RuntimeLogReportGuidance", "Text");

            return guidance.Replace("{RuntimeLogsOption}", option);
        }

        private string FormatSqlServerBrowserErrorForDisplay(string errorMessage)
        {
            if (!IsSqlServer || string.IsNullOrEmpty(errorMessage))
            {
                return errorMessage;
            }

            if (errorMessage.StartsWith("LRSV02_EXECUTION_OUTCOME_UNKNOWN:", StringComparison.Ordinal))
            {
                return LocalizationHelper.GetLanguageString("The result of the database operation could not be confirmed. Do not repeat the operation. Verify the data and transaction state before continuing.", "form", nameof(SchemaBrowserForm), "msg", "BrowserExecutionOutcomeUnknown", "Text") + "\r\n\r\n" + GetRuntimeLogReportGuidance();
            }

            if (string.Equals(errorMessage, "LRSV02_CONNECTION_CHANGED", StringComparison.Ordinal)
                || string.Equals(errorMessage, "LRSV02_TRANSACTION_UNVERIFIED", StringComparison.Ordinal)
                || errorMessage.StartsWith("LRSV02_TARGET_QUERY_FAILED:", StringComparison.Ordinal))
            {
                return LocalizationHelper.GetLanguageString("The current database object, connection, or transaction could not be verified. The operation was stopped for safety.", "form", nameof(SchemaBrowserForm), "msg", "BrowserTargetUnavailable", "Text") + "\r\n\r\n" + LocalizationHelper.GetLanguageString("Preserve any unapplied changes you need and verify the transaction state before reloading data or reopening the Browser.", "form", nameof(SchemaBrowserForm), "msg", "BrowserPreserveLocalChanges", "Text") + "\r\n\r\n" + GetRuntimeLogReportGuidance();
            }

            if (errorMessage.StartsWith("LRSV02_PREPARATION_FAILED:", StringComparison.Ordinal)
                || string.Equals(errorMessage, "LRSV02_SQL_EMPTY", StringComparison.Ordinal)
                || string.Equals(errorMessage, "LRSV02_SQL_NOT_SINGLE_STATEMENT", StringComparison.Ordinal)
                || string.Equals(errorMessage, "LRSV02_SQL_OPERATION_MISMATCH", StringComparison.Ordinal)
                || string.Equals(errorMessage, "LRSV02_BINARY_REQUEST_INVALID", StringComparison.Ordinal)
                || string.Equals(errorMessage, "LRSV02_SAVEPOINT_NAME_EMPTY", StringComparison.Ordinal))
            {
                return LocalizationHelper.GetLanguageString("The current statement could not be prepared. It was not sent to the database.", "form", nameof(SchemaBrowserForm), "msg", "BrowserOperationPreparationFailed", "Text") + "\r\n\r\n" + GetRuntimeLogReportGuidance();
            }

            return errorMessage;
        }

        private bool FailSqlServerBrowserTargetVerification(string reason)
        {
            _sqlServerBrowserTargetFailure = reason;
            return false;
        }

        private Guid _sqlServerLoadedTargetConnectionId;
        private string _sqlServerLoadedTargetName = string.Empty;
        private string _sqlServerLoadedTargetObjectId = string.Empty;

        //Advisory only. The actual edit, Apply and Binary Write each verify the live receipt.
        private bool _browserWriteabilitySnapshotWritable;

        private bool HasBrowserWritableSnapshot()
        {
            return !IsSqlServer || (_browserWriteabilitySnapshotWritable
                   && IsSqlServerBrowserConnectionCurrent(_sqlServerLoadedTargetConnectionId)
                   && string.Equals(_currentSchemaBrowserSelection?.SchemaType, SchemaObjectNames.Tables, StringComparison.Ordinal)
                   && string.Equals(_currentSchemaBrowserSelection?.ObjectId, _sqlServerLoadedTargetObjectId, StringComparison.Ordinal));
        }

        private void InvalidateSqlServerBrowserLoadedTarget()
        {
            ClearBrowserWriteabilitySnapshot();

            _sqlServerLoadedTargetConnectionId = Guid.Empty;
            _sqlServerLoadedTargetName = string.Empty;
            _sqlServerLoadedTargetObjectId = string.Empty;
        }

        private bool TryAuthorizeBrowserDataEdit()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (_browserDataRefreshRequiredAfterTransaction)
            {
                MessageBox.Show(GetTransactionStaleDataMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (!IsSqlServer)
            {
                return true;
            }

            var reader = MyGlobal.SqlServerReader;
            var selection = _currentSchemaBrowserSelection;
            var connectionId = _sqlServerLoadedTargetConnectionId;
            var target = _sqlServerLoadedTargetName;
            var errorMessage = LocalizationHelper.GetLanguageString("Could not verify whether the current database is writable. No data changes were sent.", "form", nameof(SchemaBrowserForm), "msg", "DatabaseWriteabilityUnverified", "Text");

            ClearBrowserWriteabilitySnapshot();

            if (reader != null && !_isRefreshingTableData && IsSqlServerBrowserLoadedEditTarget(target, connectionId)
                && reader.TryVerifyBrowserDatabaseWritable(connectionId, out errorMessage)
                && ReferenceEquals(reader, MyGlobal.SqlServerReader)
                && ReferenceEquals(selection, _currentSchemaBrowserSelection)
                && IsSqlServerBrowserLoadedEditTarget(target, connectionId))
            {
                _browserWriteabilitySnapshotWritable = true;
                return true;
            }

            if (string.IsNullOrEmpty(errorMessage))
            {
                errorMessage = LocalizationHelper.GetLanguageString("Could not verify whether the current database is writable. No data changes were sent.", "form", nameof(SchemaBrowserForm), "msg", "DatabaseWriteabilityUnverified", "Text");
            }

            ApplyBrowserWriteCommandAvailability();
            MessageBox.Show(errorMessage, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);

            return false;
        }

        private void ClearBrowserWriteabilitySnapshot()
        {
            _browserWriteabilitySnapshotWritable = false;
        }

        private void RefreshBrowserWriteabilitySnapshot()
        {
            ClearBrowserWriteabilitySnapshot();

            var reader = MyGlobal.SqlServerReader;
            var selection = _currentSchemaBrowserSelection;
            var connectionId = _sqlServerLoadedTargetConnectionId;
            var target = _sqlServerLoadedTargetName;

            if (reader != null && IsSqlServerBrowserLoadedEditTarget(target, connectionId)
                && reader.TryVerifyBrowserDatabaseWritable(connectionId, out _)
                && ReferenceEquals(reader, MyGlobal.SqlServerReader)
                && ReferenceEquals(selection, _currentSchemaBrowserSelection)
                && IsSqlServerBrowserLoadedEditTarget(target, connectionId))
            {
                _browserWriteabilitySnapshotWritable = true;
            }
        }

        private bool IsSqlServerBrowserConnectionCurrent(Guid connectionId)
        {
            return connectionId != Guid.Empty
                   && _currentSourceType == DataSourceType.SqlServer
                   && DatabaseSqlExecutor.CurrentDataSource == DataSourceType.SqlServer
                   && _currentSchemaBrowserSelection != null
                   && string.Equals(_currentSchemaBrowserSelection.SchemaNode, DatabaseSqlExecutor.DatabaseName, StringComparison.Ordinal)
                   && MyGlobal.SqlServerReader != null
                   && MyGlobal.SqlServerReader.CurrentOpenConnectionId == connectionId;
        }

        //Read recovery is not write authorization. Reuse the live session; never replace a pending or unverified transaction.
        private bool TryPrepareSqlServerBrowserReadSession()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return FailSqlServerBrowserTargetVerification("ReadSession.RecoveryRequired");
            }

            _sqlServerBrowserTargetFailure = string.Empty;

            var reader = MyGlobal.SqlServerReader;
            var connectionString = DatabaseSqlExecutor.DbConnectionString;

            if (reader == null || _currentSourceType != DataSourceType.SqlServer
                || DatabaseSqlExecutor.CurrentDataSource != DataSourceType.SqlServer || string.IsNullOrWhiteSpace(connectionString))
            {
                return FailSqlServerBrowserTargetVerification("ReadSession.ScopeUnavailable");
            }

            if (reader.CurrentOpenConnectionId == Guid.Empty)
            {
                if (AppConfigHelper.IsNotCommitYet)
                {
                    return FailSqlServerBrowserTargetVerification("ReadSession.PendingWithoutReceipt");
                }

                if (reader.GetState() != System.Data.ConnectionState.Closed)
                {
                    return FailSqlServerBrowserTargetVerification("ReadSession.NotClosedWithoutReceipt");
                }

                if (!reader.TryEnsureConnectionOpen(connectionString, out _))
                {
                    return FailSqlServerBrowserTargetVerification("ReadSession.OpenFailed");
                }
            }

            if (!ReferenceEquals(reader, MyGlobal.SqlServerReader)
                || !string.Equals(connectionString, DatabaseSqlExecutor.DbConnectionString, StringComparison.Ordinal)
                || reader.CurrentOpenConnectionId == Guid.Empty)
            {
                return FailSqlServerBrowserTargetVerification("ReadSession.ReceiptUnavailable");
            }

            return true;
        }

        private bool TryPrepareSqlServerBrowserReadConnection(SchemaExplorerSelectionInfo selection)
        {
            _sqlServerBrowserTargetFailure = string.Empty;

            if (selection == null || selection.SourceType != DataSourceType.SqlServer
                || string.IsNullOrWhiteSpace(selection.SchemaNode)
                || !ReferenceEquals(selection, _currentSchemaBrowserSelection)
                || !string.Equals(selection.SchemaNode, DatabaseSqlExecutor.DatabaseName, StringComparison.Ordinal))
            {
                return FailSqlServerBrowserTargetVerification("ReadSelection.ScopeMismatch");
            }

            if (!TryPrepareSqlServerBrowserReadSession())
            {
                return false;
            }

            if (!ReferenceEquals(selection, _currentSchemaBrowserSelection)
                || !IsSqlServerBrowserConnectionCurrent(MyGlobal.SqlServerReader.CurrentOpenConnectionId))
            {
                return FailSqlServerBrowserTargetVerification("ReadSelection.Changed");
            }

            return true;
        }

        private static string BuildSqlServerBrowserTargetCatalogSql(string schemaType, string objectId)
        {
            var isTable = string.Equals(schemaType, SchemaObjectNames.Tables, StringComparison.Ordinal);
            var isView = string.Equals(schemaType, SchemaObjectNames.Views, StringComparison.Ordinal);

            if (!isTable && !isView)
            {
                return string.Empty;
            }

            var numberStyles = isView && objectId != null && objectId.StartsWith("-", StringComparison.Ordinal)
                               ? System.Globalization.NumberStyles.AllowLeadingSign
                               : System.Globalization.NumberStyles.None;

            if (!int.TryParse(objectId, numberStyles, System.Globalization.CultureInfo.InvariantCulture, out var parsedObjectId)
                || parsedObjectId == 0 || (isTable && parsedObjectId < 0))
            {
                return string.Empty;
            }

            var catalog = isView ? "sys.All_Objects" : "sys.Objects";
            var objectType = isView ? "V" : "U";
            var sbSql = new StringBuilder();

            SqlTraceHelper.AppendHeader(sbSql, "---Get Table/View Identity");

            sbSql.AppendLine("SELECT DB_NAME() AS DatabaseName, s.name AS SchemaName, o.name AS ObjectName");
            sbSql.AppendLine($"  FROM {catalog} o");
            sbSql.AppendLine(" INNER JOIN sys.Schemas s ON o.Schema_ID = s.Schema_ID");
            sbSql.AppendLine($" WHERE o.Object_ID = {parsedObjectId.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
            sbSql.Append($"   AND o.Type = '{objectType}'");

            return sbSql.ToString();
        }

        //ObjectId is authoritative only within the verified current database.
        //Resolve Tables from sys.objects and Views from sys.all_objects, then verify the captured object identity.
        //Never infer a raw identifier by splitting or replacing dots in a display caption.
        private bool TryResolveSqlServerBrowserQualifiedName(SchemaExplorerSelectionInfo selection, out string qualifiedName, out string rawObjectName, out Guid connectionId)
        {
            _sqlServerBrowserTargetFailure = string.Empty;
            qualifiedName = string.Empty;
            rawObjectName = string.Empty;
            connectionId = Guid.Empty;

            if (selection == null || !selection.CanDisplayObject || selection.IsColumnInfoRow
                || selection.SourceType != DataSourceType.SqlServer
                || _currentSourceType != DataSourceType.SqlServer || DatabaseSqlExecutor.CurrentDataSource != DataSourceType.SqlServer
                || DatabaseSqlExecutor.DbServerVersion == "2000"
                || string.IsNullOrWhiteSpace(selection.SchemaNode) || string.IsNullOrWhiteSpace(selection.SchemaDbo) || string.IsNullOrWhiteSpace(selection.SchemaName)
                || !string.Equals(selection.SchemaNode, DatabaseSqlExecutor.DatabaseName, StringComparison.Ordinal))
            {
                return FailSqlServerBrowserTargetVerification("Target.SelectionInvalid");
            }

            var sql = BuildSqlServerBrowserTargetCatalogSql(selection.SchemaType, selection.ObjectId);

            if (string.IsNullOrEmpty(sql))
            {
                return FailSqlServerBrowserTargetVerification("Target.SelectionInvalid");
            }

            var reader = MyGlobal.SqlServerReader;
            var expectedConnectionId = reader?.CurrentOpenConnectionId ?? Guid.Empty;

            if (!IsSqlServerBrowserConnectionCurrent(expectedConnectionId))
            {
                return FailSqlServerBrowserTargetVerification("Target.ConnectionOrTypeInvalid");
            }

            var data = reader.QueryBrowserTargetOnVerifiedConnection(sql, expectedConnectionId, out var catalogError);

            //Preserve the system-query audit trail of the previous catalog reader.
            if (!string.IsNullOrEmpty(JasonQueryRepository.DbMotherPid))
            {
                JasonQueryRepository.UpdateSqlHistory
                (
                    JasonQueryRepository.DbMotherPid,
                    MyGlobal.DateTimeNowfff(),
                    string.Empty,
                    string.Empty,
                    data?.Rows.Count ?? 0,
                    string.IsNullOrEmpty(catalogError) ? "Complete" : "Error",
                    catalogError,
                    sql,
                    "JQ_SYSTEM"
                );
            }

            if (!IsSqlServerBrowserConnectionCurrent(expectedConnectionId)
                || !string.Equals(selection.SchemaNode, DatabaseSqlExecutor.DatabaseName, StringComparison.Ordinal)
                || !string.IsNullOrEmpty(catalogError) || data == null || data.Rows.Count != 1)
            {
                return FailSqlServerBrowserTargetVerification("Target.CatalogOrReceiptInvalid");
            }

            var row = data.Rows[0];
            var databaseName = Convert.ToString(row["DatabaseName"]);
            var schemaName = Convert.ToString(row["SchemaName"]);
            var objectName = Convert.ToString(row["ObjectName"]);

            if (!string.Equals(databaseName, selection.SchemaNode, StringComparison.Ordinal)
                || !string.Equals(schemaName, selection.SchemaDbo, StringComparison.Ordinal)
                || (!string.Equals(objectName, selection.SchemaName, StringComparison.Ordinal)
                    && !string.Equals(schemaName + "." + objectName, selection.SchemaName, StringComparison.Ordinal)))
            {
                return FailSqlServerBrowserTargetVerification("Target.IdentityMismatch");
            }

            var name = BuildSqlServerBrowserQualifiedName(databaseName, schemaName, objectName);

            if (string.IsNullOrEmpty(name))
            {
                return FailSqlServerBrowserTargetVerification("Target.NameUnavailable");
            }

            qualifiedName = name;
            rawObjectName = objectName;
            connectionId = expectedConnectionId;

            return true;
        }

        private static bool IsSqlServerBrowserExecutionOutcomeUnknown(string errorMessage)
        {
            return !string.IsNullOrEmpty(errorMessage) && errorMessage.StartsWith("LRSV02_EXECUTION_OUTCOME_UNKNOWN:", StringComparison.Ordinal);
        }

        private bool TryResolveSqlServerBrowserEditTarget(out string qualifiedName)
        {
            qualifiedName = string.Empty;

            return TryResolveSqlServerBrowserQualifiedName(_currentSchemaBrowserSelection, out qualifiedName, out _, out var connectionId)
                   && IsSqlServerBrowserLoadedEditTarget(qualifiedName, connectionId);
        }

        private bool IsSqlServerBrowserLoadedEditTarget(string qualifiedName, Guid connectionId)
        {
            var selection = _currentSchemaBrowserSelection;

            var isCurrent = selection != null
                            && string.Equals(selection.SchemaType, SchemaObjectNames.Tables, StringComparison.Ordinal)
                            && string.Equals(selection.ObjectId, _sqlServerLoadedTargetObjectId, StringComparison.Ordinal)
                            && IsSqlServerBrowserConnectionCurrent(connectionId)
                            && connectionId == _sqlServerLoadedTargetConnectionId
                            && string.Equals(qualifiedName, _sqlServerLoadedTargetName, StringComparison.Ordinal);

            if (!isCurrent)
            {
                return FailSqlServerBrowserTargetVerification("EditTarget.LoadedReceiptOrObjectMismatch");
            }

            _sqlServerBrowserTargetFailure = string.Empty;
            return true;
        }
    }
}
