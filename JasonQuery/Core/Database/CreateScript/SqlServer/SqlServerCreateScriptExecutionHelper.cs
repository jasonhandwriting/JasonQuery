using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.DdlPreview;
using System.Globalization;
using System;
using System.Data;

namespace JasonQuery.Core.Database.CreateScript.SqlServer
{
    internal static class SqlServerCreateScriptExecutionHelper
    {
        internal static string ReadCatalogName(DataRow row, string column)
        {
            return row != null && row.Table.Columns.Contains(column) && !row.IsNull(column)
                   ? Convert.ToString(row[column], CultureInfo.InvariantCulture)
                   : string.Empty;
        }

        internal static bool ReadCatalogFlag(DataRow row, string column)
        {
            return string.Equals(ReadCatalogName(row, column), "True", StringComparison.OrdinalIgnoreCase) || ReadCatalogName(row, column) == "1";
        }

        internal static bool HasNonzeroCatalogValue(DataRow row, string column)
        {
            var value = ReadCatalogName(row, column);

            return !string.IsNullOrEmpty(value) && value != "0";
        }

        internal static bool IsSupportedFilegroup(DataRow row, string column)
        {
            var type = ReadCatalogName(row, column);

            return string.IsNullOrEmpty(type) || type == "FG";
        }

        internal static bool IsValidIdentifier(string name)
        {
            return !string.IsNullOrEmpty(DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, name));
        }

        internal static string QuoteIdentifier(string name)
        {
            var quoted = DdlIdentifierQuotingPolicy.QuoteRawIdentifier(DataSourceType.SqlServer, name);

            if (string.IsNullOrEmpty(quoted))
            {
                throw new InvalidCatalogIdentityException();
            }

            return quoted;
        }

        internal static string UnicodeLiteral(string value)
        {
            return "N'" + (value ?? string.Empty).Replace("'", "''") + "'";
        }

        internal static bool TryNormalizeObjectId(string value, out string normalized)
        {
            normalized = string.Empty;

            if (!int.TryParse(value, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) || id == 0)
            {
                return false;
            }

            normalized = id.ToString(CultureInfo.InvariantCulture);
            return true;
        }

        internal static string ObjectIdPredicate(string value)
        {
            return TryNormalizeObjectId(value, out var normalized) ? normalized : "NULL";
        }

        internal static bool TryVerifyObjectId(string requested, string actual, out string normalized)
        {
            if (!TryNormalizeObjectId(actual, out normalized))
            {
                return false;
            }

            return string.IsNullOrEmpty(requested) || (TryNormalizeObjectId(requested, out var expected) && expected == normalized);
        }

        //Only catalog identity failures are handled by the script generation boundary.
        internal sealed class InvalidCatalogIdentityException : Exception
        {
        }

        public static DataTable ExecuteAndLog(string sql, Func<string, DataTable> executeQuery)
        {
            return executeQuery?.Invoke(sql);
        }

        public static string RemoveWrappingParentheses(string text, int maxRounds)
        {
            var result = text ?? string.Empty;

            for (var i = 0; i < maxRounds; i++)
            {
                if (result.Length > 2 && result.StartsWith("(", StringComparison.Ordinal) && result.EndsWith(")", StringComparison.Ordinal))
                {
                    result = result.Substring(1, result.Length - 2);
                }
                else
                {
                    break;
                }
            }

            return result;
        }

        public static string BuildUnsupportedPackageText()
        {
            return "-- SQL Server does not have an Oracle-style native PACKAGE schema object.\r\n" +
                   "-- If you meant SSIS packages, those belong to Integration Services, not database schema objects.";
        }
    }
}
