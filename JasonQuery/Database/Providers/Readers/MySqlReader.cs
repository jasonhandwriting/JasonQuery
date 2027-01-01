using Devart.Data.MySql;
using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.CreateScript.MySql;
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

//Devart MySQL free version does not provide MySqlScript.
//Use OracleScript only as a statement splitter.

namespace JasonQuery.Database.Providers.Readers
{
    public class MySqlReader
    {
        public delegate void QueryCompletedEventHandler();
        public event QueryCompletedEventHandler QueryCompleted;
        public MySqlDataReader DataReader { get; private set; }
        public DataTable dtQuerySchema { get; set; }
        public int QueryTimeout { get; set; }

        private MySqlConnection _conn;
        private MySqlTransaction _transaction;
        private MySqlCommand _command;
        private string _sqlType = string.Empty;
        private string _sqlStatementType = string.Empty;

        //F7-U2-C3B: per-open-connection token only. This is NOT database/target authorization.
        //Live scope and exact target checks are the C3-C caller's responsibility.
        private Guid _f7DdlConnectionId = Guid.Empty;
        private bool _f7DdlConnectionRetirementFailed;
        private bool _f7DdlExecutionOutcomeUnknown;

        private const string F7DdlRetirementFailedMessage = "ErrorMsg: The MySQL schema change completed, but its connection could not be safely retired. Save your work and restart JasonQuery before continuing.";
        private const string F7DdlOutcomeUnknownMessage = "ErrorMsg: The MySQL schema change outcome could not be verified. Do not retry it. Verify the schema independently, save your work, and restart JasonQuery before continuing.";

        public Guid CurrentOpenConnectionId
        {
            get
            {
                return _conn != null && _conn.State == ConnectionState.Open && _transaction != null ? _f7DdlConnectionId : Guid.Empty;
            }
        }


        internal static bool CanOpenIndexMetadataConnection(bool recoveryRequired, bool pending, bool hasConnection, bool hasTransaction, Guid connectionId)
        {
            return !recoveryRequired && !pending && !hasConnection && !hasTransaction && connectionId == Guid.Empty;
        }

        //MY-IDX: read exact catalog identity on the verified session.
        //A normally disconnected clean Reader may open a session; a pending transaction must retain its original session.
        internal bool TryReadVerifiedIndexMetadataOnConnection(string database, string table, string index, out MySqlCreateScriptRequest request, out DataTable metadata, out string errorMessage)
        {
            request = null;
            metadata = null;
            errorMessage = "MYIDX_CONNECTION_UNVERIFIED";

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return false;
            }

            if (CanOpenIndexMetadataConnection(TransactionRecoveryState.Current.IsRequired, AppConfigHelper.IsNotCommitYet, _conn != null, _transaction != null, _f7DdlConnectionId))
            {
                if (!TryEnsureConnectionOpen(out var openError))
                {
                    errorMessage = "MYIDX_CONNECTION_OPEN_FAILED: " + openError;
                    return false;
                }

                if (TransactionRecoveryState.Current.IsRequired)
                {
                    errorMessage = TransactionRecoveryState.BlockedMessage;
                    return false;
                }

                if (AppConfigHelper.IsNotCommitYet)
                {
                    return false;
                }
            }

            var connection = _conn;
            var transaction = _transaction;
            var pending = AppConfigHelper.IsNotCommitYet;
            var token = transaction == null ? _f7DdlConnectionId : CurrentOpenConnectionId;

            bool IsSameConnection()
            {
                return connection != null && connection.State == ConnectionState.Open
                       && token != Guid.Empty && ReferenceEquals(_conn, connection)
                       && ReferenceEquals(_transaction, transaction)
                       && (transaction == null ? !pending && _f7DdlConnectionId == token : CurrentOpenConnectionId == token && ReferenceEquals(transaction.Connection, connection))
                       && AppConfigHelper.IsNotCommitYet == pending
                       && !TransactionRecoveryState.Current.IsRequired;
            }

            bool TryReadSession(out long id, out string name, out string version)
            {
                id = 0;
                name = string.Empty;
                version = string.Empty;

                if (!IsSameConnection())
                {
                    return false;
                }

                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = "SELECT CONNECTION_ID(), DATABASE(), VERSION()";
                    command.CommandTimeout = QueryTimeout;

                    using (var rows = command.ExecuteReader())
                    {
                        if (!rows.Read() || rows.IsDBNull(0) || rows.IsDBNull(1) || rows.IsDBNull(2))
                        {
                            return false;
                        }

                        id = Convert.ToInt64(rows.GetValue(0));
                        name = Convert.ToString(rows.GetValue(1));
                        version = Convert.ToString(rows.GetValue(2));
                    }
                }

                return id > 0 && !string.IsNullOrWhiteSpace(version) && IsSameConnection();
            }

            DataTable candidate = null;

            try
            {
                if (!IsSameConnection())
                {
                    return false;
                }

                if (!TryReadSession(out var initialId, out var initialDatabase, out var version)
                    || !string.Equals(initialDatabase, database, StringComparison.Ordinal))
                {
                    errorMessage = "MYIDX_DATABASE_UNVERIFIED";
                    return false;
                }

                var exactRequest = MySqlCreateScriptRequest.CreateIndex(database, table, index, version);

                if (!exactRequest.SupportsExactIndexPreview)
                {
                    errorMessage = "MYIDX_UNSUPPORTED_SERVER_OR_IDENTITY";
                    return false;
                }

                if (!IsSameConnection())
                {
                    return false;
                }

                candidate = new DataTable();

                using (TraceLogger.Time("SQL: Get Index Definition"))
                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = MySqlCreateScriptSqlBuilder.BuildIndexMetadataSql(exactRequest);
                    command.CommandTimeout = QueryTimeout;

                    using (var rows = command.ExecuteReader())
                    {
                        candidate.Load(rows);
                    }
                }

                if (!TryReadSession(out var finalId, out var finalDatabase, out var finalVersion)
                    || initialId != finalId
                    || !string.Equals(initialDatabase, finalDatabase, StringComparison.Ordinal)
                    || !string.Equals(version, finalVersion, StringComparison.Ordinal))
                {
                    if (pending && finalId > 0 && finalId != initialId)
                    {
                        TransactionRecoveryState.Current.Observe(DatabaseTransactionExecutionOutcome.TransactionUnavailable);
                    }

                    errorMessage = "MYIDX_SESSION_CHANGED";
                    return false;
                }

                request = exactRequest;
                metadata = candidate;
                candidate = null;
                errorMessage = string.Empty;

                return true;
            }
            catch (Exception ex)
            {
                errorMessage = "MYIDX_METADATA_READ_FAILED: " + ex.Message;
                return false;
            }
            finally
            {
                candidate?.Dispose();
            }
        }

        //Read VERSION() on the already-verified physical MySQL transaction.
        //Never reconnect or infer server capabilities from the Devart client version.
        internal bool TryReadServerVersionOnVerifiedConnection(Guid expectedConnectionId, out string serverVersion, out string errorMessage)
        {
            serverVersion = string.Empty;
            errorMessage = string.Empty;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return false;
            }

            var connection = _conn;
            var transaction = _transaction;

            if (expectedConnectionId == Guid.Empty || CurrentOpenConnectionId != expectedConnectionId
                || connection == null || transaction == null || connection.State != ConnectionState.Open
                || !ReferenceEquals(transaction.Connection, connection))
            {
                errorMessage = "F7U3C4_SERVER_VERSION_CONNECTION_UNVERIFIED";
                return false;
            }

            try
            {
                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = "SELECT VERSION()";
                    command.CommandTimeout = QueryTimeout;

                    var value = command.ExecuteScalar();

                    serverVersion = value == null || value == DBNull.Value ? string.Empty : Convert.ToString(value);
                }
            }
            catch (Exception ex)
            {
                errorMessage = "F7U3C4_SERVER_VERSION_READ_FAILED: " + ex.Message;
                serverVersion = string.Empty;

                return false;
            }

            if (!ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction)
                || CurrentOpenConnectionId != expectedConnectionId || connection.State != ConnectionState.Open
                || !ReferenceEquals(transaction.Connection, connection))
            {
                errorMessage = "F7U3C4_SERVER_VERSION_CONNECTION_CHANGED";
                serverVersion = string.Empty;

                return false;
            }

            if (string.IsNullOrWhiteSpace(serverVersion))
            {
                errorMessage = "F7U3C4_SERVER_VERSION_UNVERIFIED";
                return false;
            }

            return true;
        }


        //Verified Reader-only SESSION mode lookup: never calls EnsureConnectionOpen or dispatches SQL DDL.
        internal bool TryReadVerifiedSessionSqlModeOnConnection(Guid expectedConnectionId, out string sessionSqlMode, out string errorMessage)
        {
            sessionSqlMode = string.Empty;
            errorMessage = "F7S1_C3C_SQL_MODE_CONNECTION_UNVERIFIED";

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return false;
            }

            var connection = _conn;
            var transaction = _transaction;

            if (expectedConnectionId == Guid.Empty || CurrentOpenConnectionId != expectedConnectionId
                || connection == null || transaction == null || connection.State != ConnectionState.Open
                || !ReferenceEquals(transaction.Connection, connection))
            {
                return false;
            }

            try
            {
                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = "SELECT @@SESSION.sql_mode";
                    command.CommandTimeout = QueryTimeout;

                    var result = command.ExecuteScalar();

                    sessionSqlMode = result == null || result == DBNull.Value ? null : Convert.ToString(result);
                }
            }
            catch (Exception)
            {
                errorMessage = "F7S1_C3C_SQL_MODE_READ_FAILED";
                sessionSqlMode = string.Empty;

                return false;
            }

            if (!ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction)
                || CurrentOpenConnectionId != expectedConnectionId || connection.State != ConnectionState.Open
                || !ReferenceEquals(transaction.Connection, connection))
            {
                errorMessage = "F7S1_C3C_SQL_MODE_CONNECTION_CHANGED";
                sessionSqlMode = string.Empty;

                return false;
            }

            if (!Core.Database.DdlPreview.MySqlColumnCommentSessionModePolicy.TryParse(sessionSqlMode, out _))
            {
                errorMessage = "F7S1_C3C_SQL_MODE_UNVERIFIED";
                sessionSqlMode = string.Empty;

                return false;
            }

            errorMessage = string.Empty;
            return true;
        }

        //F7-U3-C4C2-C2: validates values from one INFORMATION_SCHEMA.COLLATIONS result row.
        //A true result is only an attribute match, never provenance, a receipt or an Execute permit.
        internal static bool IsExactCharacterSetCollationCatalogPair(string expectedCharset, string expectedCollation, string catalogCharset, string catalogCollation, int catalogRowCount)
        {
            const string safeName = @"\A[A-Za-z][A-Za-z0-9_]{0,63}\z";

            return catalogRowCount == 1
                   && !string.IsNullOrEmpty(expectedCharset) && !string.IsNullOrEmpty(expectedCollation)
                   && !string.IsNullOrEmpty(catalogCharset) && !string.IsNullOrEmpty(catalogCollation)
                   && Regex.IsMatch(expectedCharset, safeName, RegexOptions.CultureInvariant)
                   && Regex.IsMatch(expectedCollation, safeName, RegexOptions.CultureInvariant)
                   && Regex.IsMatch(catalogCharset, safeName, RegexOptions.CultureInvariant)
                   && Regex.IsMatch(catalogCollation, safeName, RegexOptions.CultureInvariant)
                   && string.Equals(expectedCharset, catalogCharset, StringComparison.OrdinalIgnoreCase)
                   && string.Equals(expectedCollation, catalogCollation, StringComparison.OrdinalIgnoreCase);
        }

        //F7-U3-C4B3A: read-only, verified-connection metadata receipt for a VERY small MySQL integer-column subset. Never reconnect or execute DDL.
        //B3-B must still re-read on Execute and compare receipts, identities and SQL.
        internal bool TryReadVerifiedColumnDefinitionOnConnection(Guid expectedConnectionId, string databaseName, string tableName, string columnName, out Core.Database.DdlPreview.MySqlVerifiedColumnDefinitionSnapshot snapshot, out string errorMessage)
        {
            snapshot = null;
            errorMessage = "F7U3C4B3_DEFINITION_UNVERIFIED";

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return false;
            }

            //Only simple raw identifiers are supported in the first qualification.
            //This also makes metadata query literals and SHOW CREATE identifiers exact.
            var simpleName = @"\A[A-Za-z_][A-Za-z0-9_]*\z";

            if (string.IsNullOrWhiteSpace(databaseName) || databaseName.Length > 64
                || string.IsNullOrWhiteSpace(tableName) || tableName.Length > 64
                || string.IsNullOrWhiteSpace(columnName) || columnName.Length > 64
                || !Regex.IsMatch(databaseName, simpleName, RegexOptions.CultureInvariant)
                || !Regex.IsMatch(tableName, simpleName, RegexOptions.CultureInvariant)
                || !Regex.IsMatch(columnName, simpleName, RegexOptions.CultureInvariant))
            {
                return false;
            }

            var connection = _conn;
            var transaction = _transaction;

            if (expectedConnectionId == Guid.Empty || CurrentOpenConnectionId != expectedConnectionId
                || connection == null || transaction == null || connection.State != ConnectionState.Open
                || !ReferenceEquals(transaction.Connection, connection))
            {
                errorMessage = "F7U3C4B3_CONNECTION_UNVERIFIED";
                return false;
            }

            //Check the server session id as well as the managed per-open token; providers may transparently reconnect without replacing _conn.
            long serverConnectionId;

            try
            {
                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = "SELECT CONNECTION_ID()";
                    command.CommandTimeout = QueryTimeout;
                    serverConnectionId = Convert.ToInt64(command.ExecuteScalar());
                }
            }
            catch
            {
                return false;
            }

            if (serverConnectionId <= 0 || CurrentOpenConnectionId != expectedConnectionId
                || !ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction)
                || !TryReadServerVersionOnVerifiedConnection(expectedConnectionId, out var version, out _)
                || Core.Database.DdlPreview.MySqlColumnDdlVersionPolicy.SelectRenameSyntax(version) == Core.Database.DdlPreview.MySqlColumnRenameSyntax.Unknown)
            {
                errorMessage = "F7U3C4B3_VERSION_UNVERIFIED";
                return false;
            }

            if (!TryReadVerifiedSessionSqlModeOnConnection(expectedConnectionId, out var initialSessionSqlMode, out var initialModeError)
                || !Core.Database.DdlPreview.MySqlColumnCommentSessionModePolicy.TryParse(initialSessionSqlMode, out var initialNoBackslashEscapes))
            {
                errorMessage = string.IsNullOrEmpty(initialModeError) ? "F7S1_C3C_SQL_MODE_UNVERIFIED" : initialModeError;
                return false;
            }

            try
            {
                //COLUMNS alone cannot prove the presence of a DEFAULT clause. Require SHOW CREATE and corroborate each supported attribute below.
                //C3-B3B: the same verified Reader connection supplies column attributes and table defaults.
                //COLUMN_DEFAULT SQL NULL is NOT sufficient alone; SHOW CREATE must contain DEFAULT NULL.
                var metadataSql = "SELECT c.TABLE_SCHEMA, c.TABLE_NAME, c.COLUMN_NAME, "
                    + "c.COLUMN_TYPE, c.IS_NULLABLE, c.COLUMN_DEFAULT, c.COLUMN_COMMENT, "
                    + "c.EXTRA, c.GENERATION_EXPRESSION, c.COLUMN_KEY, "
                    + "c.CHARACTER_SET_NAME, c.COLLATION_NAME, t.ENGINE, t.TABLE_COLLATION "
                    + "FROM INFORMATION_SCHEMA.COLUMNS c "
                    + "INNER JOIN INFORMATION_SCHEMA.TABLES t "
                    + "ON t.TABLE_SCHEMA = c.TABLE_SCHEMA AND t.TABLE_NAME = c.TABLE_NAME "
                    + "WHERE t.TABLE_TYPE = 'BASE TABLE' "
                    + "AND c.TABLE_SCHEMA = '" + databaseName + "' "
                    + "AND c.TABLE_NAME = '" + tableName + "' "
                    + "AND c.COLUMN_NAME = '" + columnName + "'";

                string columnType;
                string isNullable;
                string defaultValue;
                string oldComment;
                string characterSet;
                string collation;
                string tableCollation;
                string extra;
                string generationExpression;
                string columnKey;
                bool characterColumn;

                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = metadataSql;
                    command.CommandTimeout = QueryTimeout;

                    using (var rows = command.ExecuteReader())
                    {
                        if (!rows.Read()
                            || !string.Equals(Convert.ToString(rows["TABLE_SCHEMA"]), databaseName, StringComparison.Ordinal)
                            || !string.Equals(Convert.ToString(rows["TABLE_NAME"]), tableName, StringComparison.Ordinal)
                            || !string.Equals(Convert.ToString(rows["COLUMN_NAME"]), columnName, StringComparison.Ordinal)
                            || !string.Equals(Convert.ToString(rows["ENGINE"]), "InnoDB", StringComparison.OrdinalIgnoreCase))
                        {
                            errorMessage = "F7U3C4B3_METADATA_OUTSIDE_SAFE_SUBSET";
                            return false;
                        }

                        columnType = Convert.ToString(rows["COLUMN_TYPE"]);
                        isNullable = Convert.ToString(rows["IS_NULLABLE"]);
                        defaultValue = rows["COLUMN_DEFAULT"] == DBNull.Value ? null : Convert.ToString(rows["COLUMN_DEFAULT"]);
                        oldComment = rows["COLUMN_COMMENT"] == DBNull.Value ? null : Convert.ToString(rows["COLUMN_COMMENT"]);
                        extra = rows["EXTRA"] == DBNull.Value ? null : Convert.ToString(rows["EXTRA"]);
                        generationExpression = rows["GENERATION_EXPRESSION"] == DBNull.Value ? null : Convert.ToString(rows["GENERATION_EXPRESSION"]);
                        columnKey = rows["COLUMN_KEY"] == DBNull.Value ? null : Convert.ToString(rows["COLUMN_KEY"]);
                        tableCollation = rows["TABLE_COLLATION"] == DBNull.Value ? string.Empty : Convert.ToString(rows["TABLE_COLLATION"]);

                        var hasCharset = rows["CHARACTER_SET_NAME"] != DBNull.Value;
                        var hasCollation = rows["COLLATION_NAME"] != DBNull.Value;

                        characterColumn = hasCharset && hasCollation;
                        characterSet = hasCharset ? Convert.ToString(rows["CHARACTER_SET_NAME"]) : string.Empty;
                        collation = hasCollation ? Convert.ToString(rows["COLLATION_NAME"]) : string.Empty;

                        if (hasCharset != hasCollation || rows.Read())
                        {
                            errorMessage = "F7U3C4B3_METADATA_AMBIGUOUS";
                            return false;
                        }
                    }
                }

                string createTable;

                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = "SHOW CREATE TABLE `" + databaseName + "`.`" + tableName + "`";
                    command.CommandTimeout = QueryTimeout;

                    using (var rows = command.ExecuteReader())
                    {
                        if (!rows.Read() || rows.IsDBNull(1))
                        {
                            errorMessage = "F7U3C4B3_SHOW_CREATE_UNAVAILABLE";
                            return false;
                        }

                        createTable = rows.GetString(1);

                        if (rows.Read())
                        {
                            errorMessage = "F7U3C4B3_SHOW_CREATE_AMBIGUOUS";
                            return false;
                        }
                    }
                }

                //Preserve the previous exact, single-line SHOW CREATE declaration boundary.
                //Nested expressions, multi-line values and escaped identifiers stay out of scope.
                var prefix = "  `" + columnName + "` ";
                string completeDefinition = null;

                foreach (var rawLine in createTable.Split('\n'))
                {
                    var line = rawLine.TrimEnd('\r');

                    if (!line.StartsWith(prefix, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (completeDefinition != null)
                    {
                        errorMessage = "F7U3C4B3_MULTIPLE_COLUMN_DECLARATIONS";
                        return false;
                    }

                    var definition = line.Substring(prefix.Length);

                    completeDefinition = definition.EndsWith(",", StringComparison.Ordinal) ? definition.Substring(0, definition.Length - 1) : definition;
                }

                if (completeDefinition == null || !Core.Database.DdlPreview.MySqlCompleteColumnDefinitionSqlBuilder.TryQualifyCompleteDefinition(completeDefinition, initialNoBackslashEscapes, out _))
                {
                    errorMessage = "F7U3C4B3_DEFINITION_NOT_QUALIFIED";
                    return false;
                }

                //C3-B4-C1B: COLUMN_KEY=PRI is only a hint (some NOT NULL UNIQUE keys also report PRI).
                //Require an exact, single-column PRIMARY KEY in the same verified SHOW CREATE result.
                //Any unknown, composite or inconsistent index remains fail-closed.
                var verifiedPrimaryKey = false;

                if (string.Equals(columnKey, "PRI", StringComparison.Ordinal))
                {
                    verifiedPrimaryKey = Core.Database.DdlPreview.MySqlPrimaryKeyColumnProofPolicy.TryQualifySingleColumnPrimaryKey
                    (
                        createTable, columnName, columnKey, isNullable, out _
                    );

                    if (!verifiedPrimaryKey)
                    {
                        errorMessage = "F7U3C4B3_METADATA_OUTSIDE_SAFE_SUBSET";
                        return false;
                    }
                }

                //A catalog-backed charset/collation pair is mandatory for either explicit or inherited CHAR/VARCHAR, but numeric columns do not require a catalog lookup.
                var verifiedPair = false;
                var tableCharacterSet = string.Empty;

                if (characterColumn)
                {
                    const string safeName = @"\A[A-Za-z][A-Za-z0-9_]{0,63}\z";

                    if (!Regex.IsMatch(collation, safeName, RegexOptions.CultureInvariant) || !Regex.IsMatch(characterSet, safeName, RegexOptions.CultureInvariant))
                    {
                        errorMessage = "F7U3C4C2B_CHARSET_COLLATION_PAIR_UNVERIFIED";
                        return false;
                    }

                    var catalogSql = "SELECT COLLATION_NAME, CHARACTER_SET_NAME "
                                     + "FROM INFORMATION_SCHEMA.COLLATIONS "
                                     + "WHERE COLLATION_NAME = '" + collation + "'";

                    var catalogRows = 0;
                    var catalogCharset = string.Empty;
                    var catalogCollation = string.Empty;

                    using (var command = new MySqlCommand())
                    {
                        command.Connection = connection;
                        command.Transaction = transaction;
                        command.CommandType = CommandType.Text;
                        command.CommandText = catalogSql;
                        command.CommandTimeout = QueryTimeout;

                        using (var rows = command.ExecuteReader())
                        {
                            while (rows.Read())
                            {
                                catalogRows++;

                                if (catalogRows > 1)
                                {
                                    break;
                                }

                                catalogCharset = rows["CHARACTER_SET_NAME"] == DBNull.Value ? string.Empty : Convert.ToString(rows["CHARACTER_SET_NAME"]);
                                catalogCollation = rows["COLLATION_NAME"] == DBNull.Value ? string.Empty : Convert.ToString(rows["COLLATION_NAME"]);
                            }
                        }
                    }

                    verifiedPair = IsExactCharacterSetCollationCatalogPair
                    (
                        characterSet, collation, catalogCharset, catalogCollation, catalogRows
                    );

                    //TABLE_COLLATION is the effective table default. Only claim inherited table charset when the independently verified catalog pair exactly names that default.
                    if (verifiedPair && string.Equals(tableCollation, catalogCollation, StringComparison.OrdinalIgnoreCase))
                    {
                        tableCharacterSet = catalogCharset;
                    }
                }

                var proofStatus = Core.Database.DdlPreview.MySqlCommonColumnDefinitionProofPolicy.Validate
                (
                    completeDefinition, columnType, isNullable, defaultValue, oldComment,
                    characterSet, collation, tableCharacterSet, tableCollation,
                    extra, generationExpression, columnKey, verifiedPair, verifiedPrimaryKey, initialNoBackslashEscapes
                );

                if (!string.IsNullOrEmpty(proofStatus))
                {
                    errorMessage = proofStatus;
                    return false;
                }

                var verifiedAttributesSignature = Core.Database.DdlPreview.MySqlCommonColumnDefinitionProofPolicy.BuildVerifiedAttributesSignature
                (
                    columnType, isNullable, defaultValue, oldComment,
                    characterSet, collation, tableCharacterSet, tableCollation,
                    extra, generationExpression, columnKey
                );

                long finalServerConnectionId;

                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = "SELECT CONNECTION_ID()";
                    command.CommandTimeout = QueryTimeout;
                    finalServerConnectionId = Convert.ToInt64(command.ExecuteScalar());
                }

                if (finalServerConnectionId != serverConnectionId
                    || !ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction)
                    || CurrentOpenConnectionId != expectedConnectionId || connection.State != ConnectionState.Open
                    || !ReferenceEquals(transaction.Connection, connection))
                {
                    errorMessage = "F7U3C4B3_CONNECTION_CHANGED";
                    return false;
                }

                if (!TryReadVerifiedSessionSqlModeOnConnection(expectedConnectionId, out var verifiedSessionSqlMode, out var modeError))
                {
                    errorMessage = modeError;
                    return false;
                }

                if (!string.Equals(initialSessionSqlMode, verifiedSessionSqlMode, StringComparison.OrdinalIgnoreCase))
                {
                    errorMessage = "F7S1_C3C_SQL_MODE_CHANGED";
                    return false;
                }

                //Detect a provider-side reconnect even if the managed connection object was reused.
                long modeServerConnectionId;

                using (var command = new MySqlCommand())
                {
                    command.Connection = connection;
                    command.Transaction = transaction;
                    command.CommandType = CommandType.Text;
                    command.CommandText = "SELECT CONNECTION_ID()";
                    command.CommandTimeout = QueryTimeout;
                    modeServerConnectionId = Convert.ToInt64(command.ExecuteScalar());
                }

                if (modeServerConnectionId != serverConnectionId
                    || CurrentOpenConnectionId != expectedConnectionId
                    || !ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction))
                {
                    errorMessage = "F7S1_C3C_SQL_MODE_CONNECTION_CHANGED";
                    return false;
                }

                snapshot = new Core.Database.DdlPreview.MySqlVerifiedColumnDefinitionSnapshot
                (
                    expectedConnectionId, databaseName, tableName, columnName, version,
                    completeDefinition, serverConnectionId, verifiedAttributesSignature, verifiedSessionSqlMode
                );

                errorMessage = string.Empty;
                return true;
            }
            catch (Exception ex)
            {
                errorMessage = "F7U3C4B3_READ_FAILED: " + ex.Message;
                snapshot = null;

                return false;
            }
        }

        public string ConnectTo(string connectionString)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return TransactionRecoveryState.BlockedMessage;
            }

            //A failed retirement or unconfirmed dispatch must not be repaired by a routine open.
            if (_f7DdlConnectionRetirementFailed)
            {
                return F7DdlRetirementFailedMessage;
            }

            if (_f7DdlExecutionOutcomeUnknown)
            {
                return F7DdlOutcomeUnknownMessage;
            }

            var errorMessage = string.Empty;

            _f7DdlConnectionId = Guid.Empty;

            _command = new MySqlCommand();
            _conn = new MySqlConnection(connectionString);

            try
            {
                _conn.Open();
                _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
                _f7DdlConnectionId = Guid.NewGuid();
            }
            catch (MySqlException ex)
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
            catch (MySqlException ex)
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
            catch (MySqlException ex)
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
            catch (MySqlException ex)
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
            catch (MySqlException ex)
            {
                result = $"ErrorCode: {ex.ErrorCode}\r\nErrorMsg: {ex.Message}";
            }
            catch (Exception ex)
            {
                result = $"ErrorMsg: {ex.Message}";
            }

            return result;
        }

        public string ReleasePoint(string savePoint)
        {
            var result = string.Empty;

            try
            {
                _transaction.Release(savePoint);
            }
            catch (MySqlException ex)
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

        public void ExecuteQueryPaged(object sqlQuery)
        {
            var executionRequest = sqlQuery as QueryExecutionRequest;
            var diagnosticStartedTimestamp = SqlExecutionFailureDiagnostics.CaptureStartTimestamp();
            var startRow = 0;
            var pageLength = 0;
            var selectionStart = 0;
            var positionAdjust = 0;
            var positionOffset = 0;
            var position = -1;
            var sql = string.Empty;
            var crlf = 0;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;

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

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.MySql, sql, AppConfigHelper.IsNotCommitYet, false);

                EnsureConnectionOpen();

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
                {
                    sql = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n"); //經過 OracleScript(sql) 解析的 SQL 指令，部份換行符號會被替換成 \n，故此處要統一替換為 \r\n
                    positionOffset = script.Statements[0].Offset; //去掉註解後，真正要執行的 SQL 指令
                }

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.MySql, sql, AppConfigHelper.IsNotCommitYet, false);

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.CommandTimeout = QueryTimeout;
                _command.Connection = _conn;

                var useSinglePassReader = DatabaseLockingQueryExecutionPolicy.ShouldUseSinglePassReader
                (
                    DataSourceType.MySql,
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
            catch (MySqlException ex)
            {
                executionRequest?.ObserveProviderCancellation(ex.Code == 1317);

                if (executionRequest?.ProviderCancellationConfirmed == true)
                {
                    TryDisposeAndClearDataReader();

                    dtQuerySchema = null;
                }

                position = 0;
                errorCode = string.IsNullOrEmpty(ex.SqlState) ? string.Empty : $"ErrorCode: {ex.SqlState}\r\n";
                errorHint = string.Empty;
                errorMessage = ex.Message;

                var from = errorMessage.IndexOf('\'') + 1;
                var to = errorMessage.LastIndexOf('\'');

                if (TextHelper.CheckTextStartWithAndContains(errorMessage, "Unknown column '", " in 'where clause'"))
                {
                    from = errorMessage.Replace(" in 'where clause'", string.Empty).IndexOf('\'') + 1;
                    to = errorMessage.Replace(" in 'where clause'", string.Empty).LastIndexOf('\'');
                }
                else if (TextHelper.CheckTextStartWithAndContains(errorMessage, "Table", "doesn't exist"))
                {
                    from = errorMessage.Replace("doesn't exist", string.Empty).IndexOf('\'') + 1;
                    to = errorMessage.Replace("doesn't exist", string.Empty).LastIndexOf('\'');
                }

                //20230909 判斷是否有兩個以上的單引號
                if (from > 0 && to > 0 && to > from)
                {
                    var tempWord = errorMessage.Substring(from, to - from);
                    string pagedWord;
                    var limit1 = tempWord.IndexOf(" limit 0,", StringComparison.Ordinal);
                    var limit2 = tempWord.IndexOf("\r\nlimit 0,", StringComparison.Ordinal);

                    if (limit1 >= 0)
                    {
                        pagedWord = tempWord.Substring(limit1);
                        errorMessage = errorMessage.Replace(pagedWord, string.Empty);
                        tempWord = tempWord.Substring(0, limit1);
                    }
                    else if (limit2 >= 0)
                    {
                        pagedWord = tempWord.Substring(limit2);
                        errorMessage = errorMessage.Replace(pagedWord, string.Empty);
                        tempWord = tempWord.Substring(0, limit2);
                    }

                    //20250510 當錯誤訊息是某個欄位模棱兩可時，找出該欄位名稱前面不帶 . 符號的位置 (沒有使用 alias 名稱)
                    var matchAmbiguous = Regex.Match(errorMessage, @"Column '([^']+)'.*in where clause is ambiguous", RegexOptions.IgnoreCase);

                    if (matchAmbiguous.Success)
                    {
                        //iFrom = matchAmbiguous.Groups[1].Index;
                        //iTo = iFrom + matchAmbiguous.Groups[1].Value.Length;

                        var pattern = @"(?<!\.)\b" + Regex.Escape(tempWord) + @"\b";
                        var regex = new Regex(pattern, RegexOptions.IgnoreCase);
                        var match = regex.Match(sql);

                        if (match.Success)
                        {
                            position = match.Index;
                        }
                    }
                    else if (sql.IndexOf(tempWord, StringComparison.OrdinalIgnoreCase) >= 0)
                    {
                        position = sql.ToUpper().IndexOf(tempWord.ToUpper(), StringComparison.Ordinal);
                    }
                }

                //20250720 處理特殊錯誤訊息
                if (errorMessage.IndexOf("; check the manual that corresponds to your MySQL server version for the right syntax to use near '", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var isErrorAtLine = CheckErrorMessage(errorMessage, out var word); //ExecuteQueryPaged

                    if (isErrorAtLine)
                    {
                        errorMessage = errorMessage.Replace($"; check the manual that corresponds to your MySQL server version for the right syntax to use near '{word}'", string.Empty).Trim();
                    }

                    //以下 SQL 會引發這個錯誤，原因是因為 Devart 自動加上了分頁查詢的語法
                    //select * from sakila.
                }
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderPagedQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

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
                var sql0 = string.Empty;

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
                {
                    sql0 = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n"); //經過 OracleScript(sql) 解析的 SQL 指令，部份換行符號會被替換成 \n，故此處要統一替換為 \r\n
                }

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql0; //20250218 此處所執行的 SQL 陳述式不可以帶註解，否則 MySQL 會直接報錯！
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
            catch (MySqlException ex)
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
                using (var command = new MySqlCommand(sql, _conn))
                {
                    var lob = new MySqlBlob(reader.ReadBytes((int)stream.Length));

                    command.CommandType = CommandType.Text;
                    command.CommandTimeout = QueryTimeout;
                    command.Parameters.Add(fieldName, lob);

                    affectedRows = command.ExecuteNonQuery();
                }
            }
            catch (ThreadAbortException ex)
            {
                errorMessage = ex.Message;
            }
            catch (MySqlException ex)
            {
                errorMessage = ex.Message;
            }
            catch (InvalidOperationException ex)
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
            var position = -1;
            var sql = string.Empty;
            var crlf = 0;
            var accessibleDescription = string.Empty; //識別從哪一個 QueryEditor 傳過來的 SQL

            //20231104 將以下變數抽出，以利在 try/catch 的 finally 中處理
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;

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

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.MySql, sql, AppConfigHelper.IsNotCommitYet, false);

                EnsureConnectionOpen();

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
                {
                    sql = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n"); //經過 OracleScript(sql) 解析的 SQL 指令，部份換行符號會被替換成 \n，故此處要統一替換為 \r\n
                    positionOffset = script.Statements[0].Offset; //去掉註解後，真正要執行的 SQL 指令
                }

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.MySql, sql, AppConfigHelper.IsNotCommitYet, false);

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql;
                _command.CommandTimeout = QueryTimeout;
                _command.Connection = _conn;

                var useSinglePassReader = DatabaseLockingQueryExecutionPolicy.ShouldUseSinglePassReader
                (
                    DataSourceType.MySql,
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
            catch (MySqlException ex)
            {
                executionRequest?.ObserveProviderCancellation(ex.Code == 1317);

                if (executionRequest?.ProviderCancellationConfirmed == true)
                {
                    TryDisposeAndClearDataReader();

                    dtQuerySchema = null;
                }

                position = 0;
                errorMessage = ex.Message;

                if (TextHelper.CheckTextStartWithAndContains(errorMessage, "Parameter", "' is missing"))
                {
                    var temp = TextHelper.GetStringBetween(errorMessage, "'", "'");
                    var word = $":{temp}";

                    position = sql.IndexOf(word, StringComparison.Ordinal) + 1;
                }

                errorCode = $"ErrorCode: {ex.ErrorCode}\r\n";
                errorHint = string.Empty;

                //20250720 處理特殊錯誤訊息
                if (errorMessage.IndexOf("; check the manual that corresponds to your MySQL server version for the right syntax to use near '", StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    var isErrorAtLine = CheckErrorMessage(errorMessage, out var word);

                    if (isErrorAtLine)
                    {
                        errorMessage = errorMessage.Replace($"; check the manual that corresponds to your MySQL server version for the right syntax to use near '{word}'", string.Empty).Trim();
                    }

                    //以下 SQL 會引發這個錯誤
                    //select * from sakila.
                }
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderQuery, accessibleDescription, startedTimestamp: diagnosticStartedTimestamp);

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
            var crlf = 0;
            var queryEditor = LocalizationHelper.GetLanguageString("Query Editor", "Global", "Global", "msg", "QueryEditor", "Text");

            var position = -1;
            var errorCode = string.Empty;
            var errorHint = string.Empty;
            var errorMessage = string.Empty;
            var result = string.Empty;
            var databaseName = string.Empty;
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

                EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.MySql, sql, AppConfigHelper.IsNotCommitYet, true);

                var standaloneUseSql = EditorDatabaseSwitchPolicy.GetStandaloneUseSql(DataSourceType.MySql, sql);

                EnsureConnectionOpen();

                using (var script = new Devart.Data.Oracle.OracleScript(standaloneUseSql == null ? sql : string.Empty))
                {
                    if (standaloneUseSql == null)
                    {
                        for (var statementIndex = 0; statementIndex < script.Statements.Count; statementIndex++)
                        {
                            if (EditorDatabaseSwitchPolicy.Evaluate(DataSourceType.MySql, script.Statements[statementIndex].Text, false) != EditorDatabaseSwitchDecision.OrdinarySql)
                            {
                                throw new InvalidOperationException(EditorDatabaseSwitchPolicy.MixedBatchMessage);
                            }
                        }
                    }

                    _command.CommandTimeout = QueryTimeout;

                    if (standaloneUseSql == null && script.Statements.Count > 1)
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
                                    databaseName = string.Empty;

                                    var statementType = script.Statements[i].StatementType.ToString();
                                    var firstWord = GetFirstWord(sqlExecuted);

                                    if (!string.Equals(statementType, "SELECT", StringComparison.OrdinalIgnoreCase))
                                    {
                                        _command.CommandText = sqlExecuted;
                                        affectedRows = EditorTransactionCommandPolicy.ExecuteWithRecovery(sqlExecuted, TransactionRecoveryState.Current, () => _command.ExecuteNonQuery());
                                    }

                                    queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);

                                    result = GetResultString(statementType, firstWord, affectedRows, out _sqlStatementType, sqlExecuted);

                                    executedResult += $"{result}\r\n";

                                    DatabaseTransactionStatePolicy.Apply
                                    (
                                        DataSourceType.MySql,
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
                        var scriptText = standaloneUseSql ?? script.Statements[0].Text;
                        var statementType = standaloneUseSql != null ? "UNKNOWN" : script.Statements[0].StatementType.ToString();
                        var firstWord = GetFirstWord(scriptText);

                        databaseName = string.Empty;

                        dtStartTime = DateTime.Now;
                        sqlExecuted = sql;

                        _command.CommandType = CommandType.Text;
                        _command.CommandText = scriptText;
                        _command.CommandTimeout = QueryTimeout;
                        _command.Connection = _conn;

                        if (standaloneUseSql != null)
                        {
                            EditorDatabaseSwitchPolicy.EnsureAllowed(DataSourceType.MySql, standaloneUseSql, AppConfigHelper.IsNotCommitYet, true);
                        }

                        affectedRows = EditorTransactionCommandPolicy.ExecuteWithRecovery(scriptText, TransactionRecoveryState.Current, () => _command.ExecuteNonQuery());

                        queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);

                        result = GetResultString(statementType, firstWord, affectedRows, out _sqlStatementType, scriptText);
                        executedResult = result;

                        if (result == "Use script - Database changed!")
                        {
                            //Confirm the actual session database on the same connection before publication.
                            var connection = _conn;
                            var transaction = _transaction;

                            try
                            {
                                using (var identityCommand = new MySqlCommand())
                                {
                                    identityCommand.Connection = connection;
                                    identityCommand.Transaction = transaction;
                                    identityCommand.CommandType = CommandType.Text;
                                    identityCommand.CommandText = "SELECT DATABASE()";
                                    identityCommand.CommandTimeout = QueryTimeout;
                                    databaseName = Convert.ToString(identityCommand.ExecuteScalar());
                                }

                                if (string.IsNullOrWhiteSpace(databaseName) || !ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction))
                                {
                                    throw new InvalidOperationException("The database identity could not be confirmed after USE.");
                                }
                            }
                            catch (Exception ex)
                            {
                                executedResult = string.Empty;

                                if (ReferenceEquals(_conn, connection) && ReferenceEquals(_transaction, transaction))
                                {
                                    _f7DdlConnectionId = Guid.Empty;

                                    //USE was authorized only with no pending user work. Do not discard a newly pending transaction.
                                    if (!AppConfigHelper.IsNotCommitYet)
                                    {
                                        Disconnect();
                                    }
                                }

                                throw new InvalidOperationException("The database identity could not be confirmed after USE. Verify the connection before retrying.", ex);
                            }

                            executedResult = $"Database ({databaseName}) changed!";
                            DatabaseSqlExecutor.DatabaseName = databaseName;
                            MyGlobal.GlobalTemp2 = $"MySQLSwitchDatabase{MyGlobal.Separator}{accessibleDescription};{databaseName}";
                            MyGlobal.GlobalTemp3 = $"MySQLSwitchDatabaseByUsing`{databaseName}";
                        }

                        DatabaseTransactionStatePolicy.Apply
                        (
                            DataSourceType.MySql,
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
            catch (MySqlException ex)
            {
                executionRequest?.ObserveProviderCancellation(ex.Code == 1317);

                if (batchRunQty > 0)
                {
                    MyGlobal.ProgressInsertInto = batchRunQty; //for Batch Run
                }

                queryTime = MyGlobal.DateDiff(dtStartTime, DateTime.Now);

                position = 0;
                errorCode = $"Error: {ex.Code} ({ex.SqlState})";
                errorHint = string.Empty;
                errorMessage = ex.Message;

                if (result == "Use script - Database changed!")
                {
                    executedResult = string.Empty;
                }

                var errorMessageTemp = $"ErrorMsg: {errorMessage}";
                var batch = (batchRunQty == 0 ? string.Empty : $"/*Batch {i + 1} of {batchRunQty}*/") + sqlExecuted;
                var seqNoTemp = $"{_sqlType}{seqNo}";

                //20240723 寫入 SQL 歷史記錄
                if (executionRequest != null)
                {
                    MyGlobal.ExecuteNonQuerySqlHistoryScript = "OK";
                }

                var errorHistoryMessage = executionRequest?.PrepareNonQueryHistoryMessage(errorMessageTemp) ?? errorMessageTemp;

                JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), queryTime, queryTime, affectedRows, executionRequest?.ProviderCancellationConfirmed == true ? "Cancel" : "Error", errorHistoryMessage, batch, queryEditor, seqNoTemp);

                executionRequest?.MarkNonQueryHistoryMessagePublished(errorHistoryMessage);
            }
            catch (InvalidOperationException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);

                position = 0;
                errorMessage = ex.Message;
            }
            catch (ExternalException ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);

                position = 0;
                errorMessage = ex.Message;
            }
            catch (Exception ex)
            {
                SqlExecutionFailureDiagnostics.Report(ex, DataSourceType.MySql, SqlExecutionFailureStage.ReaderNonQuery, accessibleDescription, batchStatementNumber: diagnosticBatchStatement, startedTimestamp: diagnosticStartedTimestamp);

                position = 0;
                errorMessage = ex.Message;
            }
            finally
            {
                //20231104 改在 finally 判斷要不要處理 Exception 錯誤
                if (position != -1) //20231104 如果不是 -1，表示有進入其中一個 Exception
                {
                    //傳回 SQL 錯誤的字串位置、錯誤訊息，由「該 QueryEditor」將錯誤的字串標示波浪底線
                    selectionStart += positionOffset + position; //錯誤的定位點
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

        private static bool IsUseStatement(string statementType, string firstWord)
        {
            return string.Equals(statementType, "UNKNOWN", StringComparison.OrdinalIgnoreCase)
                   && string.Equals(firstWord, "USE", StringComparison.OrdinalIgnoreCase);
        }

        private static string GetMySqlDatabaseNameFromUseStatement(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql))
            {
                return string.Empty;
            }

            var databaseName = sql.Trim();

            if (databaseName.StartsWith("USE", StringComparison.OrdinalIgnoreCase))
            {
                databaseName = databaseName.Substring(3).Trim();
            }

            databaseName = databaseName.TrimEnd(';').Trim();
            databaseName = databaseName.Trim('`');

            return databaseName;
        }


        //F7-U2-C3B: DDL-only. Deliberately does NOT call EnsureConnectionOpen or retry.
        //C3-C must verify live database, table identity, transaction and exact builder SQL on this same physical connection immediately before dispatch.
        public int ExecuteSingleNonQueryOnVerifiedConnection(string sql, Guid expectedConnectionId, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            return ExecuteVerifiedF7DdlOnConnection(sql, expectedConnectionId, null, null, out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand);
        }

        //F7-U3-C4B3B2A: distinct, reader-owned complete-definition DDL path.
        //B3-B2A does NOT wire this to the GUI; the opt-in remains closed until B3-B2B.
        //Re-read metadata on the CURRENT physical connection and rebuild exact SQL before dispatch.
        //The earlier preview may have come from a disconnected reader session.
        internal int ExecuteCompleteColumnDdlOnVerifiedConnection(string sql, Guid expectedConnectionId, Core.Database.DdlPreview.ColumnDdlOperation operation, Core.Database.DdlPreview.MySqlVerifiedColumnDefinitionSnapshot preview, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand)
        {
            errorMessage = "F7U3C4B3B2_RECEIPT_UNVERIFIED";
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            if (AppConfigHelper.IsNotCommitYet || expectedConnectionId == Guid.Empty
                || preview == null || preview.ConnectionId == Guid.Empty
                || preview.ServerConnectionId <= 0 || CurrentOpenConnectionId != expectedConnectionId
                || (operation != Core.Database.DdlPreview.ColumnDdlOperation.Rename && operation != Core.Database.DdlPreview.ColumnDdlOperation.Comment))
            {
                return 0;
            }

            if (!TryReadVerifiedColumnDefinitionOnConnection(expectedConnectionId, preview.DatabaseName, preview.TableName, preview.ColumnName, out var live, out var metadataError))
            {
                errorMessage = string.IsNullOrEmpty(metadataError) ? "F7U3C4B3B2_METADATA_UNVERIFIED" : metadataError;
                return 0;
            }

            //The only identifiers the verified-definition Reader accepts are simple raw names.
            //Extract *new* intent from the SQL, and re-create the statement from the verified definition.
            //No arbitrary SQL text or caller-reported version may bypass this check.
            var prefix = "ALTER TABLE `" + preview.DatabaseName + "`.`" + preview.TableName + "` ";

            var request = new Core.Database.DdlPreview.ColumnDdlRequest
            {
                DataSourceType = DataSourceType.MySql,
                Operation = operation,
                SchemaDatabase = preview.DatabaseName,
                TableName = preview.TableName,
                ColumnName = preview.ColumnName
            };

            if (string.IsNullOrWhiteSpace(sql) || !sql.StartsWith(prefix, StringComparison.Ordinal))
            {
                errorMessage = "F7U3C4B3B2_SQL_NOT_EXACT";
                return 0;
            }

            if (operation == Core.Database.DdlPreview.ColumnDdlOperation.Rename)
            {
                var renamePrefix = prefix + "CHANGE COLUMN `" + preview.ColumnName + "` `";
                var match = Regex.Match(sql.Substring(prefix.Length), @"\ACHANGE COLUMN `" + Regex.Escape(preview.ColumnName) + @"` `(?<new>[A-Za-z_][A-Za-z0-9_]*)` ", RegexOptions.CultureInvariant);

                if (!sql.StartsWith(renamePrefix, StringComparison.Ordinal) || !match.Success)
                {
                    errorMessage = "F7U3C4B3B2_SQL_RENAME_UNQUALIFIED";
                    return 0;
                }

                request.NewColumnName = match.Groups["new"].Value;
            }
            else
            {
                //Canonical extraction is target/definition-bound; a semicolon inside the quoted COMMENT remains data.
                //Verified SQL mode is mandatory for mode-sensitive literals, including backslash escapes.
                if (!live.HasVerifiedSessionSqlMode
                    || !Core.Database.DdlPreview.MySqlColumnCommentSessionModePolicy.TryParse(live.VerifiedSessionSqlMode, out var noBackslashEscapes)
                    || !Core.Database.DdlPreview.MySqlColumnCommentSqlIntentPolicy.TryExtractCanonicalComment(sql, preview.DatabaseName, preview.TableName, preview.ColumnName, live.CompleteDefinition, noBackslashEscapes, out var decodedComment))
                {
                    errorMessage = "F7U3C4B3B2_SQL_COMMENT_UNQUALIFIED";
                    return 0;
                }

                request.Comment = decodedComment;
            }

            var status = Core.Database.DdlPreview.MySqlVerifiedColumnDefinitionExecutionPolicy.Validate (operation, preview, live, request, sql);

            if (!string.IsNullOrEmpty(status) || CurrentOpenConnectionId != expectedConnectionId)
            {
                errorMessage = string.IsNullOrEmpty(status) ? "F7U3C4B3B2_CONNECTION_CHANGED" : status;
                return 0;
            }

            //Existing single-statement Reader guard handles actual dispatch, token invalidation, unknown outcomes and MySQL implicit commit; no retry and no generic SQL fallback.
            //The specialized path may use a verified mode-aware COMMENT shape. The common dispatch still guards one SQL statement, the same live connection and the transaction state.
            return ExecuteVerifiedF7DdlOnConnection
            (
                sql, expectedConnectionId, null, operation,
                out errorMessage, out hasPendingTransactionAfterExecute, out isTransactionClosedBySqlCommand,
                operation == Core.Database.DdlPreview.ColumnDdlOperation.Comment ? live.VerifiedSessionSqlMode : null
            );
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

        private int ExecuteVerifiedF7DdlOnConnection(string sql, Guid expectedConnectionId, Core.Database.DdlPreview.TableDdlOperation? tableOperation, Core.Database.DdlPreview.ColumnDdlOperation? columnOperation, out string errorMessage, out bool hasPendingTransactionAfterExecute, out bool isTransactionClosedBySqlCommand, string verifiedSessionSqlMode = null)
        {
            errorMessage = string.Empty;
            hasPendingTransactionAfterExecute = false;
            isTransactionClosedBySqlCommand = false;

            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return 0;
            }

            if (AppConfigHelper.IsNotCommitYet)
            {
                errorMessage = "F7U2C2_TRANSACTION_UNSAFE";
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
            var ddlConfirmed = false;
            var affectedRows = 0;

            try
            {
                if (connection == null || transaction == null || connection.State != ConnectionState.Open || !ReferenceEquals(transaction.Connection, connection))
                {
                    errorMessage = "F7U2C3B_TRANSACTION_UNVERIFIED";
                    return 0;
                }

                //Retain the existing provider's SQL splitter, but reject batches.
                //Never silently take only Statements[0] for this privileged entry.
                using (var script = new Devart.Data.Oracle.OracleScript(sql))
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
                    //Never trust a generic SQL splitter to rewrite a mode-sensitive Comment literal.
                    //If it changes the text, fail closed before dispatch.
                    var modeAwareComment = columnOperation == Core.Database.DdlPreview.ColumnDdlOperation.Comment && verifiedSessionSqlMode != null;
                    var noBackslashEscapes = false;
                    var modeQualified = modeAwareComment && Core.Database.DdlPreview.MySqlColumnCommentSessionModePolicy.TryParse(verifiedSessionSqlMode, out noBackslashEscapes);

                    if (modeAwareComment && (!modeQualified || !string.Equals(scriptText.TrimEnd(';'), sql.TrimEnd(';'), StringComparison.Ordinal)))
                    {
                        errorMessage = "F7S1_C3C_SQL_SPLITTER_CHANGED_LITERAL";
                        return 0;
                    }

                    var qualifiedSql = modeAwareComment
                        ? Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedMySqlCommentSqlForSessionMode(scriptText, noBackslashEscapes)
                        : columnOperation.HasValue ? Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedColumnDdlSql(DataSourceType.MySql, columnOperation.Value, scriptText)
                        : tableOperation.HasValue ? Core.Database.DdlPreview.NonOracleSchemaExplorerDdlExecuteGate.IsQualifiedTableDdlSql(DataSourceType.MySql, tableOperation.Value, scriptText) : string.Equals(statementType, "ALTER", StringComparison.OrdinalIgnoreCase) && Regex.IsMatch(scriptText ?? string.Empty, @"^\s*ALTER\s+TABLE\s+.+?\s+ADD\s+(?:COLUMN\s+)?", RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.CultureInvariant);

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

                    if (modeAwareComment)
                    {
                        //The connection's mode must still be identical immediately before DDL dispatch.
                        if (!TryReadVerifiedSessionSqlModeOnConnection(expectedConnectionId, out var actualMode, out _)
                            || !string.Equals(actualMode, verifiedSessionSqlMode, StringComparison.OrdinalIgnoreCase))
                        {
                            errorMessage = "F7S1_C3C_SESSION_MODE_CHANGED";
                            return 0;
                        }
                    }

                    if (TransactionRecoveryState.Current.IsRequired || AppConfigHelper.IsNotCommitYet)
                    {
                        errorMessage = TransactionRecoveryState.Current.IsRequired ? TransactionRecoveryState.BlockedMessage : "F7U2C2_TRANSACTION_UNSAFE";
                        return 0;
                    }

                    using (var command = new MySqlCommand())
                    {
                        command.CommandType = CommandType.Text;
                        command.CommandText = scriptText;
                        command.CommandTimeout = QueryTimeout;
                        command.Connection = connection;
                        command.Transaction = transaction;

                        //After this point, errors may mean the server executed the DDL.
                        //Never auto-reconnect, auto-commit, roll back, or retry.
                        dispatched = true;

                        affectedRows = command.ExecuteNonQuery();
                        ddlConfirmed = true;
                        isTransactionClosedBySqlCommand = true; //MySQL ALTER TABLE implicitly commits.

                        GetResultString(statementType, tableOperation.HasValue ? tableOperation.Value.ToString().ToUpperInvariant() : "ALTER", affectedRows, out _sqlStatementType, scriptText);

                        return affectedRows;
                    }
                }
            }
            catch (Exception ex)
            {
                if (ddlConfirmed)
                {
                    //Provider return is execution evidence; formatting or command disposal cannot undo it.
                    DatabaseTransactionActionHelper.LogRecoveryDiagnostic("MDC.ConfirmedDdlLocalFailure", "ExceptionType=" + ex.GetType().Name);

                    return affectedRows;
                }

                if (dispatched)
                {
                    //A transport failure may hide a successful DDL. Keep the original session unqualified.
                    if (_f7DdlConnectionId == expectedConnectionId || _f7DdlConnectionId == Guid.Empty)
                    {
                        _f7DdlConnectionId = Guid.Empty;
                        _f7DdlExecutionOutcomeUnknown = true;
                    }
                }

                errorMessage = dispatched ? "F7U2C3B_EXECUTION_OUTCOME_UNKNOWN: " + ex.Message : "F7U2C3B_PREPARATION_FAILED: " + ex.Message;
                return 0;
            }
            finally
            {
                //Both using scopes have exited. Never dispose a command while it is in flight.
                if (ddlConfirmed)
                {
                    RetireVerifiedF7DdlConnection(connection, transaction, expectedConnectionId);
                }

                if (dispatched)
                {
                    try
                    {
                        NotifyQueryCompleted();
                    }
                    catch (Exception ex)
                    {
                        if (!ddlConfirmed)
                        {
                            //Keep the existing unknown-outcome failure path without touching any replacement session.
                            throw;
                        }

                        DatabaseTransactionActionHelper.LogRecoveryDiagnostic("MDC.ConfirmedDdlCompletionNotificationFailed", "ExceptionType=" + ex.GetType().Name);
                    }
                }
            }
        }

        private void RetireVerifiedF7DdlConnection(MySqlConnection connection, MySqlTransaction transaction, Guid expectedConnectionId)
        {
            var outcome = "OwnershipChanged";

            try
            {
                //Do not consult the implicit-commit transaction's Connection property after the server returned.
                if (expectedConnectionId == Guid.Empty || _f7DdlConnectionId != expectedConnectionId
                    || !ReferenceEquals(_conn, connection) || !ReferenceEquals(_transaction, transaction))
                {
                    //A replacement token is not ours. If our old token survived an ownership change, revoke it.
                    if ((expectedConnectionId != Guid.Empty && _f7DdlConnectionId == expectedConnectionId)
                        || (_f7DdlConnectionId == Guid.Empty && ReferenceEquals(_conn, connection) && ReferenceEquals(_transaction, transaction)))
                    {
                        _f7DdlConnectionRetirementFailed = true;
                        _f7DdlConnectionId = Guid.Empty;
                    }

                    return;
                }

                _f7DdlConnectionId = Guid.Empty;

                if (AppConfigHelper.IsNotCommitYet || TransactionRecoveryState.Current.IsRequired)
                {
                    _f7DdlConnectionRetirementFailed = true;
                    outcome = "UnsafeState";

                    return;
                }

                //MySQL has already implicitly committed the DDL. Retire only the verified old client session.
                if (!Disconnect())
                {
                    _f7DdlConnectionRetirementFailed = true;
                    outcome = "CleanupFailed";

                    return;
                }

                outcome = "Retired";
            }
            catch (Exception)
            {
                //A confirmed schema change remains successful, even if local cleanup could not complete.
                _f7DdlConnectionRetirementFailed = true;
                outcome = "CleanupFailed";
            }
            finally
            {
                try
                {
                    if (TraceLogger.IsEnabled)
                    {
                        TraceLogger.LogStage("Database", "MDC.RetireVerifiedF7DdlConnection", new TraceLogContext { Message = "Outcome=" + outcome });
                    }
                }
                catch (Exception)
                {
                    //Optional diagnostics must never change a confirmed execution result.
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
                        DataSourceType.MySql,
                        _sqlStatementType,
                        ref hasPendingTransactionAfterExecute,
                        ref isTransactionClosedBySqlCommand
                    );
                }
            }
            catch (MySqlException ex)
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
                                    _sqlType = "Lock";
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
                            case "RENAME":
                                {
                                    _sqlType = "DDL";
                                    result = "Rename script - process OK!";
                                    sqlStatementType = "Rename";

                                    break;
                                }
                            case "ANALYZE":
                                {
                                    _sqlType = "DDL";
                                    result = "Analyze script - process OK!";
                                    sqlStatementType = "Analyze";

                                    break;
                                }
                            case "OPTIMIZE":
                                {
                                    _sqlType = "DDL";
                                    result = "Optimize script - process OK!";
                                    sqlStatementType = "Optimize";

                                    break;
                                }
                            case "REPAIR":
                                {
                                    _sqlType = "DDL";
                                    result = "Repair script - process OK!";
                                    sqlStatementType = "Repair";

                                    break;
                                }
                            case "CHECK":
                                {
                                    _sqlType = "DDL";
                                    result = "Check script - process OK!";
                                    sqlStatementType = "Check";

                                    break;
                                }
                            case "UNLOCK":
                                {
                                    _sqlType = "Unlock";
                                    result = "Unlock script - process OK!";
                                    sqlStatementType = "Unlock";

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

                var sql0 = string.Empty;

                using (var script = new Devart.Data.Oracle.OracleScript(sql))
                {
                    sql0 = Regex.Replace(script.Statements[0].Text, @"(?<!\r)\n", "\r\n"); //經過 OracleScript(sql) 解析的 SQL 指令，部份換行符號會被替換成 \n，故此處要統一替換為 \r\n
                }

                _command.CommandType = CommandType.Text;
                _command.CommandText = sql0; //20250218 此處所執行的 SQL 陳述式不可以帶註解，否則 MySQL 會直接報錯！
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
            catch (MySqlException ex) //如果沒有權限也會跑來這裡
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

        private bool CheckErrorMessage(string errorMessage, out string result)
        {
            bool value = false;

            result = string.Empty;

            //取出單引號中間的文字(不含單引號)
            var pattern = @"'([^']*)'";
            var match = Regex.Match(errorMessage, pattern);

            if (match.Success)
            {
                result = match.Groups[1].Value; //單引號中的文字
                value = true;
            }

            return value;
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
            if (!TryEnsureConnectionOpen(connectionString, out var errorMessage))
            {
                throw new InvalidOperationException(errorMessage);
            }
        }

        public bool TryEnsureConnectionOpen(out string errorMessage)
        {
            return TryEnsureConnectionOpen(DatabaseSqlExecutor.DbConnectionString, out errorMessage);
        }

        public bool TryEnsureConnectionOpen(string connectionString, out string errorMessage)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                errorMessage = TransactionRecoveryState.BlockedMessage;
                return false;
            }

            if (_f7DdlConnectionRetirementFailed)
            {
                errorMessage = F7DdlRetirementFailedMessage;
                return false;
            }

            if (_f7DdlExecutionOutcomeUnknown)
            {
                errorMessage = F7DdlOutcomeUnknownMessage;
                return false;
            }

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
                    errorMessage = "MySQL connection is not open.";
                    return false;
                }

                if (_transaction == null)
                {
                    _transaction = _conn.BeginTransaction(IsolationLevel.ReadCommitted);
                }

                return true;
            }
            catch (MySqlException ex)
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
