using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Sql.Lexing;
using System;
using System.Collections.Generic;

namespace JasonQuery.Core.Database.Execution
{
    internal enum EditorDatabaseSwitchDecision
    {
        OrdinarySql,
        StandaloneUse,
        RejectPending,
        RejectMixedBatch
    }

    //Direct Editor USE only. This is not a general SQL parser or a Dynamic SQL sandbox.
    internal static class EditorDatabaseSwitchPolicy
    {
        internal const string PendingMessage = "A transaction is still pending.\r\n\r\nCommit or roll back the transaction before switching databases.";
        internal const string MixedBatchMessage = "The USE statement must be executed separately from other SQL statements.\r\n\r\nNo SQL statements were executed.\r\n\r\nSelect only the USE statement and execute it again.";

        //Do not recognize foreign identifier delimiters, or accept SQL Server-style comments in MySQL.
        private const SqlTokenizerOptions MySqlOptions = SqlTokenizerOptions.DisableNestedBlockComments
            | SqlTokenizerOptions.MySqlHashStartsCommentInsideWord
            | SqlTokenizerOptions.MySqlDoubleQuotedTextAllowsBackslashEscape;

        internal static EditorDatabaseSwitchDecision Evaluate(DataSourceType provider, string sql, bool hasPendingTransaction)
        {
            var decision = Analyze(provider, sql, out _);

            return decision == EditorDatabaseSwitchDecision.StandaloneUse && hasPendingTransaction
                   ? EditorDatabaseSwitchDecision.RejectPending
                   : decision;
        }

        internal static void EnsureAllowed(DataSourceType provider, string sql, bool hasPendingTransaction, bool isNonQuery)
        {
            var decision = Evaluate(provider, sql, hasPendingTransaction);

            if (decision == EditorDatabaseSwitchDecision.RejectPending)
            {
                throw new InvalidOperationException(PendingMessage);
            }

            if (decision == EditorDatabaseSwitchDecision.RejectMixedBatch || (decision == EditorDatabaseSwitchDecision.StandaloneUse && !isNonQuery))
            {
                throw new InvalidOperationException(MixedBatchMessage);
            }
        }

        //Canonicalize only a verified standalone USE; retain the exact identifier token, not a decoded or re-quoted name.
        //This avoids asking the legacy script splitters to interpret semicolons inside a quoted database name.
        internal static string GetStandaloneUseSql(DataSourceType provider, string sql)
        {
            return Analyze(provider, sql, out var command) == EditorDatabaseSwitchDecision.StandaloneUse ? command : null;
        }

        private static EditorDatabaseSwitchDecision Analyze(DataSourceType provider, string sql, out string command)
        {
            command = null;

            if (provider != DataSourceType.SqlServer && provider != DataSourceType.MySql)
            {
                return EditorDatabaseSwitchDecision.OrdinarySql;
            }

            if (string.IsNullOrWhiteSpace(sql))
            {
                return EditorDatabaseSwitchDecision.OrdinarySql;
            }

            if (provider == DataSourceType.SqlServer)
            {
                return AnalyzeTokens(provider, sql, SqlTokenizerOptions.None, out command);
            }

            var defaultDecision = AnalyzeTokens(provider, sql, MySqlOptions, out var defaultCommand);

            //The editor does not know the live session sql_mode at preflight. Check both interpretations.
            var alternateOptions = (MySqlOptions & ~SqlTokenizerOptions.MySqlDoubleQuotedTextAllowsBackslashEscape)
                                   | SqlTokenizerOptions.DisableMySqlSingleQuotedStringBackslashEscape;

            var alternateDecision = AnalyzeTokens(provider, sql, alternateOptions, out var alternateCommand);

            if (defaultDecision != alternateDecision || !string.Equals(defaultCommand, alternateCommand, StringComparison.Ordinal))
            {
                return EditorDatabaseSwitchDecision.RejectMixedBatch;
            }

            command = defaultCommand;
            return defaultDecision;
        }

        private static EditorDatabaseSwitchDecision AnalyzeTokens(DataSourceType provider, string sql, SqlTokenizerOptions options, out string command)
        {
            command = null;

            var tokens = new List<SqlToken>();
            var hasExecutableComment = false;
            var hasIncompleteComment = false;

            foreach (var token in SqlTokenizer.Tokenize(sql, provider, options).Tokens)
            {
                if (token.IsComment)
                {
                    if (token.Kind == SqlTokenKind.BlockComment)
                    {
                        var executablePrefixLength = provider == DataSourceType.MySql ? GetExecutableCommentPrefixLength(token.Text) : 0;

                        if (executablePrefixLength > 0)
                        {
                            hasExecutableComment = true;

                            if (ContainsExecutableCommentUse(token.Text, executablePrefixLength, options))
                            {
                                return EditorDatabaseSwitchDecision.RejectMixedBatch;
                            }
                        }

                        if (!IsCompleteBlockComment(token.Text, provider == DataSourceType.SqlServer))
                        {
                            hasIncompleteComment = true;
                        }
                    }

                    continue;
                }

                tokens.Add(token);
            }

            var containsUse = false;

            for (var index = 0; index < tokens.Count; index++)
            {
                if (tokens[index].IsWord("USE") && !IsVariableName(tokens, index) && !IsQueryHint(provider, tokens, index))
                {
                    containsUse = true;
                    break;
                }
            }

            if (!containsUse)
            {
                return EditorDatabaseSwitchDecision.OrdinarySql;
            }

            //Only USE <one raw database identifier> [;] is an authorized direct switch.
            var count = tokens.Count;

            while (count > 0 && tokens[count - 1].IsSymbol(";"))
            {
                count--;
            }

            if (hasExecutableComment || hasIncompleteComment || count != 2 || !tokens[0].IsWord("USE") || !IsCompleteDatabaseIdentifier(tokens[1]))
            {
                return EditorDatabaseSwitchDecision.RejectMixedBatch;
            }

            command = "USE " + tokens[1].Text;
            return EditorDatabaseSwitchDecision.StandaloneUse;
        }

        private static bool IsVariableName(List<SqlToken> tokens, int index)
        {
            return index > 0 && tokens[index - 1].IsSymbol("@") && tokens[index - 1].EndExclusive == tokens[index].Start;
        }

        private static bool IsQueryHint(DataSourceType provider, List<SqlToken> tokens, int index)
        {
            if (index == 0 || index + 2 >= tokens.Count || tokens[index - 1].IsSymbol(";"))
            {
                return false;
            }

            if (provider == DataSourceType.SqlServer)
            {
                return tokens[index].Depth > 0 && tokens[index + 1].IsWord("HINT") && tokens[index + 2].IsSymbol("(");
            }

            //MySQL USE INDEX/KEY [FOR JOIN|ORDER BY|GROUP BY] (...).
            if (!tokens[index + 1].IsWord("INDEX") && !tokens[index + 1].IsWord("KEY"))
            {
                return false;
            }

            var next = index + 2;

            if (tokens[next].IsWord("FOR"))
            {
                next++;

                if (next < tokens.Count && tokens[next].IsWord("JOIN"))
                {
                    next++;
                }
                else if (next + 1 < tokens.Count && (tokens[next].IsWord("ORDER") || tokens[next].IsWord("GROUP")) && tokens[next + 1].IsWord("BY"))
                {
                    next += 2;
                }
                else
                {
                    return false;
                }
            }

            return next < tokens.Count && tokens[next].IsSymbol("(");
        }

        private static int GetExecutableCommentPrefixLength(string text)
        {
            if (text.StartsWith("/*!", StringComparison.Ordinal))
            {
                return 3;
            }

            return text.StartsWith("/*M!", StringComparison.OrdinalIgnoreCase) ? 4 : 0;
        }

        private static bool ContainsExecutableCommentUse(string text, int prefixLength, SqlTokenizerOptions options)
        {
            var end = text.EndsWith("*/", StringComparison.Ordinal) ? text.Length - 2 : text.Length;
            var start = prefixLength;

            //A leading version marker is not part of the executable statement.
            while (start < end && char.IsDigit(text[start]))
            {
                start++;
            }

            if (start >= end)
            {
                return false;
            }

            foreach (var token in SqlTokenizer.Tokenize(text.Substring(start, end - start), DataSourceType.MySql, options).Tokens)
            {
                if (token.IsWord("USE"))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool IsCompleteBlockComment(string text, bool nested)
        {
            var depth = 1;

            for (var index = 2; index + 1 < text.Length; index++)
            {
                if (nested && text[index] == '/' && text[index + 1] == '*')
                {
                    depth++;
                    index++;
                }
                else if (text[index] == '*' && text[index + 1] == '/')
                {
                    depth--;
                    index++;

                    if (depth == 0)
                    {
                        return index == text.Length - 1;
                    }
                }
            }

            return false;
        }

        private static bool IsCompleteDatabaseIdentifier(SqlToken token)
        {
            if (token.Kind == SqlTokenKind.Word)
            {
                return token.Text.Length > 0;
            }

            if (token.Kind != SqlTokenKind.DelimitedIdentifier || token.Text.Length < 3)
            {
                return false;
            }

            var text = token.Text;
            var close = text[0] == '[' ? ']' : text[0];

            for (var index = 1; index < text.Length; index++)
            {
                if (text[index] != close)
                {
                    continue;
                }

                if (index + 1 < text.Length && text[index + 1] == close)
                {
                    index++;
                    continue;
                }

                return index == text.Length - 1;
            }

            return false;
        }
    }
}
