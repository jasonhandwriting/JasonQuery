using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Sql.Lexing;
using System;
using System.Collections.Generic;
using System.Data;

namespace JasonQuery.UI.LeftPanel
{
    internal enum SqlNavigatorOutlineStatus
    {
        Complete,
        Partial,
        Unavailable
    }

    //An optional navigation outline, not SQL execution validation. Publish only the reliable leading statements, never resume after an uncertain boundary.
    internal static class SqlNavigatorOutlinePolicy
    {
        internal const int MaximumDocumentLength = 12 * 1024 * 1024;
        private const int MaximumTokens = 500000;
        private const int MaximumRows = 10000;
        private const int MaximumStatementLength = 65536;
        private const string StatusKey = "SqlNavigatorOutlineStatus";

        private static readonly HashSet<string> StatementStarts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "SELECT", "WITH", "INSERT", "UPDATE", "DELETE", "MERGE", "VALUES",
            "EXPLAIN", "SHOW", "DESCRIBE", "DESC", "CREATE", "ALTER", "DROP",
            "TRUNCATE", "COMMIT", "ROLLBACK", "USE", "GRANT", "REVOKE"
        };

        private static readonly HashSet<string> OrdinaryObjects = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "TABLE", "VIEW", "INDEX", "SCHEMA", "DATABASE", "SEQUENCE", "SYNONYM"
        };

        //Retain blank-row navigation for ordinary independent statements, but do not split across common multi-line continuations.
        private static readonly HashSet<string> Continuations = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "AS", "UNION", "ALL", "DISTINCT", "INTERSECT", "EXCEPT", "MINUS",
            "INTO", "BY", "FROM", "JOIN", "WHERE", "AND", "OR", "NOT", "WHEN",
            "THEN", "ELSE", "SET", "ON", "OVER", "FOR", "TO", "USING", "IS"
        };

        internal static DataTable CreateEmptyTable()
        {
            var table = new DataTable();

            table.Columns.Add("Type", typeof(string));
            table.Columns.Add("Sql", typeof(string));
            table.Columns.Add("Position", typeof(int));
            table.ExtendedProperties[StatusKey] = SqlNavigatorOutlineStatus.Unavailable;

            return table;
        }

        internal static SqlNavigatorOutlineStatus GetStatus(DataTable table)
        {
            return table?.ExtendedProperties[StatusKey] is SqlNavigatorOutlineStatus status ? status : SqlNavigatorOutlineStatus.Unavailable;
        }

        private static DataTable FinishIncomplete(DataTable table)
        {
            table.ExtendedProperties[StatusKey] = table.Rows.Count > 0 ? SqlNavigatorOutlineStatus.Partial : SqlNavigatorOutlineStatus.Unavailable;
            return table;
        }

        public static DataTable Build(string editorText, DataSourceType sourceType)
        {
            var table = CreateEmptyTable();

            if (string.IsNullOrEmpty(editorText) || editorText.Length > MaximumDocumentLength || sourceType == DataSourceType.None)
            {
                return table;
            }

            var completeLexing = SqlTokenizer.TryTokenizeBounded(editorText, sourceType, MaximumTokens, out var tokenization);

            if (tokenization == null)
            {
                return table;
            }

            var tokens = tokenization.Tokens;
            var statementStart = -1;
            var lastSignificant = -1;
            var previousEnd = 0;
            var blankBoundary = false;

            for (var index = 0; index < tokens.Count; index++)
            {
                var token = tokens[index];

                //Only inspect whitespace between tokens. Newlines *inside* a quoted literal, identifier or comment are never separators.
                blankBoundary |= HasBlankLine(editorText, previousEnd, token.Start);
                previousEnd = token.EndExclusive;

                if (HasAmbiguousProtectedText(token, sourceType))
                {
                    return FinishIncomplete(table);
                }

                if (token.IsComment)
                {
                    continue;
                }

                if (token.IsSymbol(";"))
                {
                    if (token.Depth != 0)
                    {
                        return FinishIncomplete(table);
                    }

                    if (statementStart >= 0 && !TryAppendRow(table, editorText, tokens, statementStart, lastSignificant, token.EndExclusive))
                    {
                        return FinishIncomplete(table);
                    }

                    statementStart = -1;
                    lastSignificant = -1;
                    blankBoundary = false;

                    continue;
                }

                //GO/DELIMITER and procedural control flow cannot be treated as an ordinary sequence of independent statements.
                if (token.Depth == 0 && IsUnsupportedControlWord(token))
                {
                    return FinishIncomplete(table);
                }

                if (statementStart < 0)
                {
                    if (!IsStatementStart(token))
                    {
                        return FinishIncomplete(table);
                    }

                    statementStart = index;
                }
                else if (blankBoundary && IsStatementStart(token) && CanSplitAtBlankLine(tokens[statementStart], tokens[lastSignificant], token))
                {
                    if (!TryAppendRow(table, editorText, tokens, statementStart, lastSignificant, tokens[lastSignificant].EndExclusive))
                    {
                        return FinishIncomplete(table);
                    }

                    statementStart = index;
                }

                if (token.EndExclusive - tokens[statementStart].Start > MaximumStatementLength)
                {
                    return FinishIncomplete(table);
                }

                lastSignificant = index;
                blankBoundary = false;
            }

            //Never confuse the point where a strict lexer stopped with a real EOF.
            //Only a statement closed before the stopped token is eligible.
            if (!completeLexing)
            {
                return FinishIncomplete(table);
            }

            if (statementStart >= 0 && !TryAppendRow(table, editorText, tokens, statementStart, lastSignificant, tokens[lastSignificant].EndExclusive))
            {
                return FinishIncomplete(table);
            }

            if (table.Rows.Count > 0)
            {
                table.ExtendedProperties[StatusKey] = SqlNavigatorOutlineStatus.Complete;
            }

            return table;
        }

        private static bool IsStatementStart(SqlToken token)
        {
            return token.Depth == 0 && token.Kind == SqlTokenKind.Word && token.Text.Length <= 16 && StatementStarts.Contains(token.Text);
        }

        private static bool IsUnsupportedControlWord(SqlToken token)
        {
            return token.IsWord("GO") || token.IsWord("DELIMITER") || token.IsWord("BEGIN")
                   || token.IsWord("DECLARE") || token.IsWord("EXCEPTION") || token.IsWord("LOOP")
                   || token.IsWord("WHILE") || token.IsWord("PROCEDURE") || token.IsWord("TRIGGER")
                   || token.IsWord("PACKAGE") || token.IsWord("CURSOR") || token.IsWord("EXEC")
                   || token.IsWord("EXECUTE") || token.IsWord("THROW") || token.IsWord("RAISERROR");
        }

        private static bool HasAmbiguousProtectedText(SqlToken token, DataSourceType sourceType)
        {
            if (token.Kind == SqlTokenKind.BlockComment)
            {
                //MySQL executable comments are statements, not trivia.
                if (sourceType == DataSourceType.MySql && (token.Text.StartsWith("/*!", StringComparison.Ordinal) || token.Text.StartsWith("/*M!", StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }

                if ((sourceType == DataSourceType.MySql || sourceType == DataSourceType.Oracle) && token.Text.IndexOf("/*", 2, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            //Escape modes may differ by server/session. Never use a possibly misinterpreted quoted range as navigation authority. Dollar-quoted PostgreSQL text is independent of backslash escape modes.
            return (sourceType == DataSourceType.MySql || sourceType == DataSourceType.PostgreSql)
                   && (token.Kind == SqlTokenKind.StringLiteral || token.Kind == SqlTokenKind.DelimitedIdentifier)
                   && !(sourceType == DataSourceType.PostgreSql && token.Text.StartsWith("$", StringComparison.Ordinal))
                   && token.Text.IndexOf('\\') >= 0;
        }

        private static bool HasBlankLine(string text, int start, int end)
        {
            var lineBreaks = 0;

            for (var index = start; index < end; index++)
            {
                if (text[index] == '\r')
                {
                    lineBreaks++;

                    if (index + 1 < end && text[index + 1] == '\n')
                    {
                        index++;
                    }
                }
                else if (text[index] == '\n')
                {
                    lineBreaks++;
                }

                if (lineBreaks >= 2)
                {
                    return true;
                }
            }

            return false;
        }

        private static bool CanSplitAtBlankLine(SqlToken first, SqlToken previous, SqlToken next)
        {
            if (previous == first || (previous.Kind == SqlTokenKind.Word && Continuations.Contains(previous.Text))
                || (previous.Kind == SqlTokenKind.Symbol && !previous.IsSymbol(")")))
            {
                return false;
            }

            //SELECT may be the body of INSERT ... SELECT, CREATE VIEW or a CTE.
            //ALTER TABLE may contain DROP/ALTER operations. Prefer a single legacy block when such syntax has no explicit terminator.
            if ((next.IsWord("SELECT") && (first.IsWord("INSERT") || first.IsWord("CREATE") || first.IsWord("WITH") || first.IsWord("EXPLAIN")))
                || (first.IsWord("ALTER") && (next.IsWord("DROP") || next.IsWord("ALTER"))))
            {
                return false;
            }

            return true;
        }

        private static bool TryAppendRow(DataTable table, string source, IReadOnlyList<SqlToken> tokens, int firstIndex, int lastIndex, int endExclusive)
        {
            var start = tokens[firstIndex].Start;
            var length = endExclusive - start;

            if (table.Rows.Count >= MaximumRows || length <= 0 || length > MaximumStatementLength || !TryResolveType(tokens, firstIndex, lastIndex, out var type))
            {
                return false;
            }

            //The complete displayed SQL is also the exact source slice used for selection. Position remains the canonical one-based offset.
            table.Rows.Add(type, source.Substring(start, length), start + 1);

            return true;
        }

        private static int NextSignificant(IReadOnlyList<SqlToken> tokens, int start, int last)
        {
            while (start <= last && tokens[start].IsComment)
            {
                start++;
            }

            return start;
        }

        private static bool TryResolveType(IReadOnlyList<SqlToken> tokens, int firstIndex, int lastIndex, out string type)
        {
            type = string.Empty;

            if (firstIndex > lastIndex || !IsStatementStart(tokens[firstIndex]))
            {
                return false;
            }

            var first = tokens[firstIndex];

            if (firstIndex == lastIndex && !first.IsWord("COMMIT") && !first.IsWord("ROLLBACK"))
            {
                return false;
            }

            if (first.IsWord("WITH"))
            {
                //Find the top-level DML following the closing CTE body. A SELECT *inside* the CTE does not describe the outer statement.
                for (var index = firstIndex + 1; index <= lastIndex; index++)
                {
                    var token = tokens[index];

                    if (token.Depth != 0 || !token.IsSymbol(")"))
                    {
                        continue;
                    }

                    var next = NextSignificant(tokens, index + 1, lastIndex);

                    if (next <= lastIndex && (tokens[next].IsWord("SELECT") || tokens[next].IsWord("INSERT")
                        || tokens[next].IsWord("UPDATE") || tokens[next].IsWord("DELETE") || tokens[next].IsWord("MERGE")))
                    {
                        if (NextSignificant(tokens, next + 1, lastIndex) > lastIndex)
                        {
                            return false;
                        }

                        type = ToDisplayType(tokens[next].Text);
                        return true;
                    }
                }

                return false;
            }

            if (first.IsWord("CREATE") || first.IsWord("ALTER") || first.IsWord("DROP"))
            {
                var next = NextSignificant(tokens, firstIndex + 1, lastIndex);

                if (first.IsWord("CREATE") && next <= lastIndex && tokens[next].IsWord("OR"))
                {
                    next = NextSignificant(tokens, next + 1, lastIndex);

                    if (next > lastIndex || !tokens[next].IsWord("REPLACE"))
                    {
                        return false;
                    }

                    next = NextSignificant(tokens, next + 1, lastIndex);
                }

                if (first.IsWord("CREATE") && next <= lastIndex
                    && (tokens[next].IsWord("UNIQUE") || tokens[next].IsWord("TEMP") || tokens[next].IsWord("TEMPORARY") || tokens[next].IsWord("MATERIALIZED")))
                {
                    next = NextSignificant(tokens, next + 1, lastIndex);
                }

                if (next > lastIndex || tokens[next].Kind != SqlTokenKind.Word || !OrdinaryObjects.Contains(tokens[next].Text))
                {
                    return false;
                }
            }

            type = ToDisplayType(first.Text);
            return true;
        }

        private static string ToDisplayType(string word)
        {
            return char.ToUpperInvariant(word[0]) + word.Substring(1).ToLowerInvariant();
        }
    }
}
