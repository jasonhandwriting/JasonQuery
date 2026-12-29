using JasonQuery.Core.Database.Connection;
using JasonQuery.UI.LeftPanel;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Data;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.LeftPanel
{
    [TestClass]
    [TestCategory("LSFC")]
    public sealed class SqlNavigatorScalabilityGoldenTests
    {
        private const string Identity = "Query-LSFC";
        private const string Forms = "JasonQuery/UI/Forms/";
        private const string Navigator = Forms + "QueryForm.SqlNavigator.cs";
        private const string PolicyPath = "JasonQuery/UI/LeftPanel/SqlNavigatorOutlinePolicy.cs";

        private static string ReadSource(string relativePath)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, relativePath.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate repository source: " + relativePath);
            return string.Empty;
        }

        private static string Compact(string text)
        {
            return Regex.Replace(text, @"\s+", string.Empty);
        }

        private static string Member(string path, string declaration)
        {
            var source = ReadSource(path).Replace("\r\n", "\n").Replace("\r", "\n");
            var signature = string.Join(@"\s+", declaration.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries).Select(Regex.Escape));
            var start = Regex.Match(source, @"(?m)^(?<indent>[ \t]*)" + signature + @"\s*\(");

            Assert.IsTrue(start.Success, "Missing method: " + declaration);

            var tail = source.Substring(start.Index + start.Length);
            var end = Regex.Match(tail, @"(?m)^" + Regex.Escape(start.Groups["indent"].Value) + @"\}[ \t]*$");

            Assert.IsTrue(end.Success, "Missing end: " + declaration);
            return Compact(source.Substring(start.Index, start.Length + end.Index + end.Length));
        }

        private static void Require(string body, string token)
        {
            Assert.IsTrue(body.Contains(Compact(token)), "Missing: " + token);
        }

        private static void Reject(string body, string token)
        {
            Assert.IsFalse(body.Contains(Compact(token)), "Unexpected: " + token);
        }

        private static void Before(string body, string first, string second)
        {
            var a = body.IndexOf(Compact(first), StringComparison.Ordinal);
            var b = body.IndexOf(Compact(second), StringComparison.Ordinal);

            Assert.IsTrue(a >= 0 && b > a, first + " must precede " + second);
        }

        //Reflection keeps Golden First compilable before the new pure policy exists.
        //The tests exercise actual DataTable results, not an invented parser in Tests.
        private static DataTable Build(string text, DataSourceType source = DataSourceType.MySql)
        {
            var type = typeof(SharedSqlNavigatorSnapshot).Assembly.GetType("JasonQuery.UI.LeftPanel.SqlNavigatorOutlinePolicy");

            Assert.IsNotNull(type, "LSFC: bounded outline policy has not been implemented.");

            var method = type.GetMethod("Build", BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic, null, new[] { typeof(string), typeof(DataSourceType) }, null);

            Assert.IsNotNull(method, "LSFC: Build(string, DataSourceType) is required.");

            var table = method.Invoke(null, new object[] { text, source }) as DataTable;

            Assert.IsNotNull(table);
            Assert.AreEqual(3, table.Columns.Count);
            Assert.AreEqual("Type", table.Columns[0].ColumnName);
            Assert.AreEqual("Sql", table.Columns[1].ColumnName);
            Assert.AreEqual("Position", table.Columns[2].ColumnName);
            Assert.AreEqual(typeof(int), table.Columns[2].DataType);

            return table;
        }

        private static void AssertRows(DataTable table, string source, params string[] statements)
        {
            Assert.AreEqual(statements.Length, table.Rows.Count);

            var previousEnd = 0;

            for (var index = 0; index < statements.Length; index++)
            {
                var expected = statements[index];
                var start = source.IndexOf(expected, previousEnd, StringComparison.Ordinal);

                Assert.IsTrue(start >= 0, "Test fixture must contain the expected statement.");
                Assert.AreEqual(expected, table.Rows[index]["Sql"], "SQL at row " + index);
                Assert.AreEqual(start + 1, table.Rows[index]["Position"], "One-based UTF-16 position at row " + index);

                previousEnd = start + expected.Length;
            }
        }

        private static LeftPanelContext Context()
        {
            return new LeftPanelContext(true, LeftPanelTargetKind.QueryForm, false, false, true, true);
        }

        private static DataTable CreateSource(string first, string second)
        {
            var source = new DataTable();

            source.Columns.Add("Type", typeof(string));
            source.Columns.Add("Sql", typeof(string));
            source.Columns.Add("Position", typeof(int));
            source.Rows.Add("Select", first, 1);
            source.Rows.Add("Select", second, first.Length + 3);

            return source;
        }

        [TestMethod]
        public void LSFC01_ExistingSnapshotIsolationAndOneBasedIdentityRemain()
        {
            const string first = "SELECT '中文';";
            const string second = "SELECT 2;";

            var text = first + "\r\n" + second;

            using var source = CreateSource(first, second);

            var snapshot = SharedSqlNavigatorSnapshotPolicy.Create(Identity, source, text);

            Assert.AreNotSame(source, snapshot.Table);
            Assert.IsTrue(snapshot.TryResolvePosition(Context(), Identity, source, text, first.Length + 3, out var start));
            Assert.AreEqual(first.Length + 2, start);
            Assert.IsFalse(snapshot.TryResolvePosition(Context(), "Other", source, text, first.Length + 3, out _));
            Assert.IsFalse(snapshot.TryResolvePosition(Context(), Identity, source, text + " ", first.Length + 3, out _));
        }

        [TestMethod]
        public void LSFC02_ExistingOnDemandAndF7InvalidationRemain()
        {
            var change = Member(Forms + "QueryForm.cs", "private void editor_TextChanged");
            var invalidation = Member(Navigator, "internal void InvalidateSqlNavigator");
            var host = Member(Forms + "MainForm.SharedSqlNavigator.cs", "internal void NotifySharedSqlNavigatorInvalidated");
            var refresh = Member(Forms + "MainForm.SharedSqlNavigator.cs", "private void RefreshSharedSqlNavigator");

            Before(change, "InvalidateSqlNavigator()", "if (!_isFormLoadFinished)");

            Reject(invalidation, "BuildSqlNavigatorTable(");

            Require(host, "c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer");

            Reject(host, "EnsureSharedSqlNavigatorCurrent()");
            Reject(refresh, "EnsureSharedSqlNavigatorCurrent()");
            Reject(refresh, "EnsureSqlNavigatorCurrent()");
        }

        [TestMethod]
        public void LSFC03_VideoReproThreeAdjacentStatementsBecomeThreeRows()
        {
            const string first = "SELECT 10;";
            const string second = "SELECT 12;";
            const string third = "SELECT 13;";
            const string fourth = "SELECT 14;";
            const string last = "SELECT film_id, title\r\nFROM film\r\nWHERE film_id <= 750\r\nORDER BY film_id;";

            var text = string.Join("\r\n", new[]
            {
                "SELECT 1;", "", "SELECT 3;", "", "SELECT 5;", "", "SELECT 7;", "", "",
                first, "", second, third, fourth, "", last
            });

            using var table = Build(text);

            AssertRows(table, text, "SELECT 1;", "SELECT 3;", "SELECT 5;", "SELECT 7;", first, second, third, fourth, last);

            CollectionAssert.AreEqual(new[] { 10, 12, 13, 14, 16 }, table.Rows.Cast<DataRow>().Skip(4).Select(row => 1 + text.Substring(0, (int)row["Position"] - 1).Count(c => c == '\n')).ToArray());
        }

        [TestMethod]
        public void LSFC04_SameLineSemicolonsAndLegacyBlankLinesBothWork()
        {
            const string text = "SELECT 1; SELECT 2;\r\n\r\nSELECT 3\r\n\r\nSELECT 4";

            using var table = Build(text);

            AssertRows(table, text, "SELECT 1;", "SELECT 2;", "SELECT 3", "SELECT 4");
        }

        [TestMethod]
        public void LSFC05_DialectProtectedSemicolonsAreNotDelimiters()
        {
            var cases = new[]
            {
                new { Source = DataSourceType.MySql, Sql = "SELECT 'a;b', `a;b`;", Next = "SELECT 2;" },
                new { Source = DataSourceType.PostgreSql, Sql = "SELECT $tag$a;b$tag$, \"a;b\";", Next = "SELECT 2;" },
                new { Source = DataSourceType.SqlServer, Sql = "SELECT 'a;b', [a;b];", Next = "SELECT 2;" },
                new { Source = DataSourceType.Oracle, Sql = "SELECT q'[a;b]' FROM dual;", Next = "SELECT 2 FROM dual;" }
            };

            foreach (var item in cases)
            {
                var text = item.Sql + "\r\n" + item.Next;

                using var table = Build(text, item.Source);

                AssertRows(table, text, item.Sql, item.Next);
            }
        }

        [TestMethod]
        public void LSFC06_BlankLinesInsideProtectedTextAndCommentsDoNotSplit()
        {
            const string first = "SELECT 'a\r\n\r\nb;c', /* x;\r\n\r\ny */ 1;";
            const string second = "SELECT 2;";

            var text = "-- heading;\r\n" + first + "\r\n-- trailing;\r\n\r\n# comment;\r\n" + second + "\r\n-- final;";

            using var table = Build(text);

            AssertRows(table, text, first, second);
        }

        [TestMethod]
        public void LSFC07_WhitespaceAndBlankRowsInMultilineSqlPreserveContinuation()
        {
            const string first = "SELECT film_id, title\r\n\r\nFROM film\r\nWHERE film_id <= 750";
            const string second = "SELECT 2";

            var text = " \r\n  " + first + "\r\n\r\n    " + second + "   ";

            using var table = Build(text);

            AssertRows(table, text, first, second);

            const string union = "SELECT 1 UNION ALL\r\n\r\nSELECT 2;";

            using var combined = Build(union);

            AssertRows(combined, union, union);
        }

        [TestMethod]
        public void LSFC08_UnicodeCrLfAndLfOffsetsMatchExactSource()
        {
            const string first = "SELECT '中文😀';";
            const string second = "SELECT '繁體';";
            const string third = "SELECT 3;";

            var text = first + "\r\n" + second + "\n  " + third;

            using var table = Build(text);

            AssertRows(table, text, first, second, third);
        }

        private static string Status(DataTable table)
        {
            return Convert.ToString(table.ExtendedProperties["SqlNavigatorOutlineStatus"]);
        }

        [TestMethod]
        public void LSFC09_ComplexAndUnfinishedScriptsDoNotPublishMisleadingPartialRows()
        {
            var cases = new[]
            {
                new { Source = DataSourceType.SqlServer, Sql = "SELECT 1;\r\nIF 1 = 1 BEGIN SELECT 2; END;" },
                new { Source = DataSourceType.SqlServer, Sql = "SELECT 1;\r\nGO\r\nSELECT 2;" },
                new { Source = DataSourceType.MySql, Sql = "DELIMITER $$\r\nCREATE PROCEDURE p() BEGIN SELECT 1; END$$" },
                new { Source = DataSourceType.Oracle, Sql = "BEGIN\r\nNULL;\r\nEND;" },
                new { Source = DataSourceType.PostgreSql, Sql = "DO $$ BEGIN PERFORM 1; END $$;" },
                new { Source = DataSourceType.MySql, Sql = "SELECT 1; SELECT 'unfinished; SELECT 2;" },
                new { Source = DataSourceType.MySql, Sql = "SELECT 1; /* unfinished" },
                new { Source = DataSourceType.MySql, Sql = "SELECT 1; SELECT (2;" },
                new { Source = DataSourceType.MySql, Sql = "SELECT 1; SELECT 2);" },
                new { Source = DataSourceType.MySql, Sql = "SELECT 1; /*! SELECT 2; */" },
                new { Source = DataSourceType.PostgreSql, Sql = "SELECT 1; SELECT $tag$unfinished;" },
                new { Source = DataSourceType.Oracle, Sql = "SELECT 1 FROM dual; SELECT q'[unfinished;' FROM dual;" },
                new { Source = DataSourceType.SqlServer, Sql = "SELECT 1; SELECT [unfinished;" },
                new { Source = DataSourceType.PostgreSql, Sql = "SELECT 1; /* outside /* inside */" }
            };

            foreach (var item in cases)
            {
                using var table = Build(item.Sql, item.Source);

                var prefix = item.Sql.StartsWith("SELECT 1 FROM dual;", StringComparison.Ordinal)
                    ? "SELECT 1 FROM dual;"
                    : item.Sql.StartsWith("SELECT 1;", StringComparison.Ordinal) ? "SELECT 1;" : null;

                if (prefix == null)
                {
                    Assert.AreEqual(0, table.Rows.Count);
                    Assert.AreEqual("Unavailable", Status(table));
                }
                else
                {
                    AssertRows(table, item.Sql, prefix);
                    Assert.AreEqual("Partial", Status(table));
                }
            }

            using var commentsOnly = Build("-- comment;\r\n\r\n/* another; */");

            Assert.AreEqual(0, commentsOnly.Rows.Count);
        }

        [TestMethod]
        public void LSFC10_LexicalTypeLabelsSupportOrdinaryStatementsWithoutProviderReaders()
        {
            var statements = new[]
            {
                "SELECT 1;", "INSERT INTO t VALUES (1);", "UPDATE t SET id = 1;", "DELETE FROM t;",
                "CREATE TABLE t (id INT);", "ALTER TABLE t ADD note INT;", "DROP TABLE t;",
                "TRUNCATE TABLE t;", "COMMIT;", "ROLLBACK;", "WITH c AS (SELECT 1 AS id) SELECT id FROM c;"
            };

            var text = string.Join("\r\n", statements);

            using var table = Build(text);

            AssertRows(table, text, statements);

            CollectionAssert.AreEqual(new[] { "Select", "Insert", "Update", "Delete", "Create", "Alter", "Drop", "Truncate", "Commit", "Rollback", "Select" }, table.Rows.Cast<DataRow>().Select(row => (string)row["Type"]).ToArray());
        }

        [TestMethod]
        public void LSFC11_BudgetExceededPublishesOnlyConfirmedPrefix()
        {
            //Release bounds are UTF-16 units, token count, ordinary statement size and row count.
            using var document = Build("SELECT 1;" + new string(' ', 12 * 1024 * 1024));
            using var denseTokens = Build("SELECT 1; SELECT " + new string('+', 500001) + "1;");
            using var giantStatement = Build("SELECT 1; SELECT '" + new string('x', 65537) + "';");

            var rows = new StringBuilder();

            for (var i = 0; i <= 10000; i++)
            {
                rows.Append("SELECT 1;\r\n");
            }

            using var manyRows = Build(rows.ToString());

            Assert.AreEqual(0, document.Rows.Count);
            Assert.AreEqual("Unavailable", Status(document));

            AssertRows(denseTokens, "SELECT 1; SELECT " + new string('+', 500001) + "1;", "SELECT 1;");

            Assert.AreEqual("Partial", Status(denseTokens));

            AssertRows(giantStatement, "SELECT 1; SELECT '" + new string('x', 65537) + "';", "SELECT 1;");

            Assert.AreEqual("Partial", Status(giantStatement));
            Assert.AreEqual(10000, manyRows.Rows.Count);
            Assert.AreEqual("Partial", Status(manyRows));
            Assert.AreEqual(1 + 9999 * "SELECT 1;\r\n".Length, manyRows.Rows[9999]["Position"]);
        }

        [TestMethod]
        public void LSFC12_LargeOrdinaryDenseAndSparseDocumentsRemainNavigable()
        {
            const string first = "SELECT 1;";
            const string second = "SELECT 2;";

            var dense = new StringBuilder();

            for (var i = 0; i < 10000; i++)
            {
                dense.Append(first).Append("\r\n-- ").Append('x', 240).Append("\r\n\r\n");
            }

            using var denseTable = Build(dense.ToString());

            Assert.AreEqual(10000, denseTable.Rows.Count);
            Assert.AreEqual("Complete", Status(denseTable));
            Assert.AreEqual(first.Length + 2 + 3 + 240 + 4 + 1, denseTable.Rows[1]["Position"]);

            //A long comment after a terminator is not an oversized SQL statement.
            var sparse = first + "\r\n-- " + new string('x', 5 * 1024 * 1024) + "\r\n\r\n" + second;

            using var sparseTable = Build(sparse);

            AssertRows(sparseTable, sparse, first, second);
        }

        [TestMethod]
        public void LSFC13_PublishedRangeMatchesSourceAndRejectsStaleOrTamperedRows()
        {
            const string first = "SELECT '中文😀';";
            const string second = "SELECT 2;";

            var text = first + "\r\n" + second;
            var position = first.Length + 3;

            using var source = CreateSource(first, second);

            var snapshot = SharedSqlNavigatorSnapshotPolicy.Create(Identity, source, text);

            var method = typeof(SharedSqlNavigatorSnapshot).GetMethod("TryResolveRange",
                BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null,
                new[] { typeof(LeftPanelContext), typeof(string), typeof(DataTable), typeof(string),
                    typeof(int), typeof(int).MakeByRefType(), typeof(int).MakeByRefType() }, null);

            Assert.IsNotNull(method, "LSFC: exact source range resolution has not been implemented.");

            snapshot.Table.DefaultView.RowFilter = "Sql = 'SELECT 2;'";

            var args = new object[] { Context(), Identity, source, text, position, -1, -1 };

            Assert.IsTrue((bool)method.Invoke(snapshot, args));
            Assert.AreEqual(position - 1, args[5]);
            Assert.AreEqual(position - 1 + second.Length, args[6]);

            args[3] = text + " ";

            Assert.IsFalse((bool)method.Invoke(snapshot, args));

            args[3] = text;
            snapshot.Table.Rows[1]["Sql"] = "SELECT 999;";

            Assert.IsFalse((bool)method.Invoke(snapshot, args));
        }

        [TestMethod]
        public void LSFC14_ProductionBuildAndNavigationUseOneBoundedOutlineAndExactRange()
        {
            var source = Compact(ReadSource(Navigator));
            var build = Member(Navigator, "private DataTable BuildSqlNavigatorTable");
            var navigate = Member(Navigator, "internal bool TryNavigateSharedSqlNavigatorPosition");

            Require(build, "SqlNavigatorOutlinePolicy.Build(editorText, _currentSourceType)");

            Reject(source, "new Devart.Data.Oracle.OracleScript(");
            Reject(source, ".GetResultString(");

            var ensure = Member(Navigator, "internal bool EnsureSqlNavigatorCurrent");

            Before(ensure, "editor.TextLength > SqlNavigatorOutlinePolicy.MaximumDocumentLength", "var editorText = editor.Text;");
            Before(navigate, "snapshot.TryResolveRange(", "editor.SetSelection(zeroBasedStart, endExclusive)");

            Reject(navigate, "SelectCurrentBlock()");
        }

        [TestMethod]
        public void LSFC15_BoundedLexingDoesNotRewriteGeneralEditorOrExecutionPaths()
        {
            var policy = Compact(ReadSource(PolicyPath));

            Require(policy, "SqlTokenizer.TryTokenizeBounded(");

            const string tokenizerPath = "JasonQuery/Core/Sql/Lexing/SqlTokenizer.cs";
            var tokenizer = Compact(ReadSource(tokenizerPath));
            var core = Member(tokenizerPath, "private static SqlTokenizationResult TokenizeCore");

            Require(tokenizer, "TokenizeCore(sql, dataSourceType, options, int.MaxValue, false)");
            Require(tokenizer, "TokenizeCore(sql, dataSourceType, options, maximumTokens, true)");
            Before(core, "tokens.Count >= maximumTokens", "TryReadLineComment(");

            Reject(policy, "Devart.");
            Reject(policy, "MyGlobal.");

            var editor = Member(Forms + "QueryForm.cs", "private string SelectCurrentBlock");

            Require(editor, "_editorBlockSelectionService.SelectCurrentStatement(_currentSourceType)");
            Require(editor, "_editorBlockSelectionService.SelectCurrentBlock(false)");
        }

        [TestMethod]
        public void LSFC16_StatusBarUsesNativeLineCountAndSinglePositionRead()
        {
            var status = Member(Forms + "QueryForm.cs", "private void UpdateEditorStatusBarLanguage");

            Require(status, "editor.Lines.Count");
            Require(status, "var position = editor.CurrentPosition");
            Require(status, "var selectionStart = editor.SelectionStart");
            Require(status, "var selectionEnd = editor.SelectionEnd");

            Reject(status, "editor.Text.Split(");

            Assert.AreEqual(1, Regex.Matches(status, @"editor\.CurrentPosition").Count);
        }

        [TestMethod]
        public void LSFC17_CommandContentCacheIsClearedByEveryEditorTextChange()
        {
            var textChanged = Member(Forms + "QueryForm.cs", "private void editor_TextChanged");
            var content = Member(Forms + "QueryForm.EditorContentState.cs", "private bool HasEditorContent");

            Before(textChanged, "_cachedEditorHasContent = null", "InvalidateSqlNavigator()");
            Before(textChanged, "_cachedEditorHasContent = null", "if (!_isFormLoadFinished)");
            Before(content, "if (!_cachedEditorHasContent.HasValue)", "!string.IsNullOrWhiteSpace(editor.Text)");

            Require(content, "return _cachedEditorHasContent.Value");
        }

        [TestMethod]
        public void LSFC18_ActiveF9TabActivationDemandsOnlyMissingSnapshot()
        {
            var activate = Member(Forms + "MainForm.SharedLeftPanelHost.cs", "private void SharedLeftPanelTabSelectionChanged");
            var passive = Member(Forms + "MainForm.SharedSqlNavigator.cs", "private void RefreshSharedSqlNavigator");
            var demand = Member(Forms + "MainForm.SharedSqlNavigator.cs", "private void EnsureSharedSqlNavigatorCurrent");

            Before(activate, "RefreshSharedLeftPanelHostState()", "EnsureSharedSqlNavigatorCurrent()");
            Before(activate, "AppConfigHelper.EnableSqlNavigator", "EnsureSharedSqlNavigatorCurrent()");
            Before(activate, "!_deferFileOpeningPaint", "EnsureSharedSqlNavigatorCurrent()");
            Before(activate, "_sharedSqlNavigatorSnapshot == null", "EnsureSharedSqlNavigatorCurrent()");
            Before(activate, "c1DockingTabLeftPanel.SelectedTab == tabLeftSqlNavigator", "EnsureSharedSqlNavigatorCurrent()");
            Before(demand, "_deferFileOpeningPaint", "query.EnsureSqlNavigatorCurrent()");

            Reject(passive, "EnsureSharedSqlNavigatorCurrent()");
            Reject(passive, "EnsureSqlNavigatorCurrent()");
        }

        [TestMethod]
        public void LSFC19_NavigationTraceIsLocalAndExactSelectionIsPreserved()
        {
            var navigate = Member(Navigator, "internal bool TryNavigateSharedSqlNavigatorPosition");
            var updateUI = Member(Forms + "QueryForm.cs", "private void editor_UpdateUI");
            var mouse = Member(Forms + "MainForm.SharedSqlNavigator.cs", "private void SharedSqlNavigatorMouseDoubleClick");

            Before(navigate, "_sqlNavigatorNavigating = true", "snapshot.TryResolveRange(");
            Before(navigate, "snapshot.TryResolveRange(", "editor.SetSelection(zeroBasedStart, endExclusive)");
            Before(navigate, "editor.SetSelection(zeroBasedStart, endExclusive)", "editor.Focus()");
            Before(navigate, "editor.Focus()", "editor.ScrollCaret()");
            Before(navigate, "finally", "_sqlNavigatorNavigating = false");

            Require(navigate, "QueryForm.SqlNavigator.Navigate.Validate");
            Require(navigate, "QueryForm.SqlNavigator.Navigate.SetSelection");
            Require(navigate, "QueryForm.SqlNavigator.Navigate.Focus");
            Require(navigate, "QueryForm.SqlNavigator.Navigate.ScrollCaret");
            Require(updateUI, "_sqlNavigatorNavigating ? TraceLogger.Time");
            Require(mouse, "MainForm.SqlNavigator.Navigate.Mouse");

            Reject(navigate, "SelectCurrentBlock()");
        }

        [TestMethod]
        public void LSFC20_MySqlDecorativeSuffixDoesNotEraseConfirmedStatementsOrResumeAfterIt()
        {
            var statements = new[] { "SELECT '中文';", "SELECT 222;", "SELECT 333;", "SELECT 444;" };
            var prefix = string.Join("\r\n\r\n", statements);

            foreach (var suffix in new[] { "------123456789", "---LF-----\r\n\r\n---LF-----" })
            {
                var text = prefix + "\r\n\r\n" + suffix + "\r\nSELECT 555;";

                using var table = Build(text);

                AssertRows(table, text, statements);
                Assert.AreEqual("Partial", Status(table));
            }

            using var normal = Build(prefix + "\r\n-- LF-----");

            Assert.AreEqual("Complete", Status(normal));
        }

        [TestMethod]
        public void LSFC21_StoppedLexerNeverPublishesUnterminatedCurrentStatement()
        {
            using var none = Build("SELECT 'unfinished;");

            Assert.AreEqual("Unavailable", Status(none));
            Assert.AreEqual(0, none.Rows.Count);

            const string text = "SELECT 1; SELECT 2 + (3";

            using var partial = Build(text);

            AssertRows(partial, text, "SELECT 1;");

            Assert.AreEqual("Partial", Status(partial));

            using var complete = Build("SELECT 1; SELECT 2");

            Assert.AreEqual("Complete", Status(complete));
            Assert.AreEqual(2, complete.Rows.Count);
        }

        [TestMethod]
        public void LSFC22_StatusPublicationIsSeparateFromGridNavigationAndClearedOnChange()
        {
            const string host = Forms + "MainForm.SharedSqlNavigator.cs";

            var refresh = Member(host, "private void RefreshSharedSqlNavigator");
            var clear = Member(host, "private void ClearSharedSqlNavigator");
            var label = Member(host, "private void RefreshSharedSqlNavigatorStatusLabel");
            var status = Member(Navigator, "internal bool TryGetCurrentSqlNavigatorStatus");

            Before(refresh, "query.TryGetCurrentSqlNavigatorStatus(", "var snapshot = query.CaptureSharedSqlNavigatorSnapshot()");
            Before(refresh, "status == SqlNavigatorOutlineStatus.Unavailable", "SetSharedSqlNavigatorStatus(status, 0)");

            Require(refresh, "SetSharedSqlNavigatorStatus(status, rowCount)");
            Require(clear, "SetSharedSqlNavigatorStatus(null, 0)");
            Require(label, "SqlNavigatorPartial");
            Require(label, "SqlNavigatorUnavailable");
            Require(status, "string.Equals(AccessibleDescription, activeIdentity, StringComparison.Ordinal)");
            Require(status, "string.Equals(_sqlNavigatorSourceEditorText, editor.Text, StringComparison.Ordinal)");

            Reject(label, "Rows.Add");
        }

        [TestMethod]
        public void LSFC23_NativeIncrementalStylingAndDeferredPaintObservationRemainLocal()
        {
            var mode = Member(Navigator, "private void UpdateLargeEditorStylingMode");
            var change = Member(Forms + "QueryForm.cs", "private void editor_TextChanged");
            var navigate = Member(Navigator, "internal bool TryNavigateSharedSqlNavigatorPosition");
            var paint = Member(Navigator, "private void OnSqlNavigatorFirstPainted");
            var begin = Member(Navigator, "private void BeginSqlNavigatorPaintObservation");

            Require(mode, "editor.TextLength >= LargeEditorStylingThreshold");
            Require(mode, "ScintillaNET.IdleStyling.ToVisible");
            Require(mode, "ScintillaNET.IdleStyling.None");

            Before(change, "UpdateLargeEditorStylingMode()", "if (!_isFormLoadFinished)");
            Before(navigate, "BeginSqlNavigatorPaintObservation(zeroBasedStart)", "editor.SetSelection(zeroBasedStart, endExclusive)");
            Before(navigate, "editor.ScrollCaret()", "editor.Painted += OnSqlNavigatorFirstPainted");

            Require(begin, "editor.GetEndStyled()");
            Require(paint, "editor.GetEndStyled()");
            Require(paint, "CancelSqlNavigatorPaintObservation()");

            Reject(mode, "SetCodeFolding");
            Reject(mode, "editor.Text =");
        }

        [TestMethod]
        public void LSFC24_StylingFeedbackObservesNativeVisibleDocumentRangeNotFullText()
        {
            var refresh = Member(Navigator, "private void RefreshLargeEditorStylingCursor");
            var visibleEnd = Member(Navigator, "private int GetVisibleEditorStylingEnd");

            Require(refresh, "editor.IdleStyling != ScintillaNET.IdleStyling.ToVisible");

            Before(refresh, "editor.GetEndStyled() >= GetVisibleEditorStylingEnd()", "editor.UseWaitCursor = true");

            Require(visibleEnd, "editor.FirstVisibleLine + Math.Max(1, editor.LinesOnScreen) - 1");
            Require(visibleEnd, "editor.DirectMessage(SciDocLineFromVisible, new IntPtr(lastDisplayLine), IntPtr.Zero)");
            Require(visibleEnd, "editor.Lines[lastDocumentLine].EndPosition");

            Reject(refresh, "editor.Text");
            Reject(visibleEnd, "editor.Text");
            Reject(refresh, "Colorize(");
            Reject(refresh, "Application.DoEvents()");
        }

        [TestMethod]
        public void LSFC25_StylingFeedbackIsIndependentOfNavigatorAndTracing()
        {
            var init = Member(Navigator, "private void InitializeLargeEditorStylingFeedback");
            var queryInit = Member(Forms + "QueryForm.cs", "public QueryForm");
            var updateUI = Member(Forms + "QueryForm.cs", "private void editor_UpdateUI");
            var mode = Member(Navigator, "private void UpdateLargeEditorStylingMode");
            var observe = Member(Navigator, "private void OnLargeEditorStylingFeedbackChanged");
            var refresh = Member(Navigator, "private void RefreshLargeEditorStylingCursor");
            var navigate = Member(Navigator, "internal bool TryNavigateSharedSqlNavigatorPosition");

            Before(queryInit, "InitializeComponent()", "InitializeLargeEditorStylingFeedback()");

            Require(init, "editor.Painted += OnLargeEditorStylingFeedbackChanged");
            Require(init, "editor.VisibleChanged += OnLargeEditorStylingFeedbackChanged");
            Require(updateUI, "RefreshLargeEditorStylingCursor()");
            Require(mode, "RefreshLargeEditorStylingCursor()");
            Require(observe, "RefreshLargeEditorStylingCursor()");

            Before(navigate, "editor.ScrollCaret()", "RefreshLargeEditorStylingCursor()");

            Reject(refresh, "EnableSqlNavigator");
            Reject(refresh, "TraceLogger");
        }

        [TestMethod]
        public void LSFC26_StylingCursorRemainsLocallyOwnedAndOnlyPendingStylingStartsTimer()
        {
            var refresh = Member(Navigator, "private void RefreshLargeEditorStylingCursor");
            var release = Member(Navigator, "private void ReleaseLargeEditorStylingCursor");

            Before(refresh, "Application.UseWaitCursor || UseWaitCursor || _isBusy", "_ownsLargeEditorStylingCursor = true");
            Before(refresh, "if (editor.UseWaitCursor)", "_ownsLargeEditorStylingCursor = true");
            Before(refresh, "_ownsLargeEditorStylingCursor = true", "_largeEditorStylingCursorTimer.Start()");

            Require(refresh, "_largeEditorStylingCursorTimer.Tick += OnLargeEditorStylingFeedbackChanged");

            Before(release, "if (!_ownsLargeEditorStylingCursor)", "editor.UseWaitCursor = false");

            Reject(refresh, "Application.UseWaitCursor =");
            Reject(release, "Application.UseWaitCursor");
            Reject(refresh, "_isBusy =");
            Reject(release, "_isBusy");
        }

        [TestMethod]
        public void LSFC27_StylingCursorReleasesOnHiddenSmallCompletedOrDisposedEditor()
        {
            var init = Member(Navigator, "private void InitializeLargeEditorStylingFeedback");
            var refresh = Member(Navigator, "private void RefreshLargeEditorStylingCursor");
            var release = Member(Navigator, "private void ReleaseLargeEditorStylingCursor");
            var disposed = Member(Navigator, "private void OnLargeEditorStylingDisposed");

            Require(init, "editor.Disposed += OnLargeEditorStylingDisposed");
            Require(disposed, "ReleaseLargeEditorStylingCursor()");

            Before(refresh, "!editor.Visible", "ReleaseLargeEditorStylingCursor()");
            Before(refresh, "editor.IdleStyling != ScintillaNET.IdleStyling.ToVisible", "ReleaseLargeEditorStylingCursor()");

            //A distinct completion branch must release, not merely observe the first paint.
            Require(refresh, "if (editor.GetEndStyled() >= GetVisibleEditorStylingEnd()) { ReleaseLargeEditorStylingCursor(); return; }");
            Require(release, "_largeEditorStylingCursorTimer?.Dispose()");
            Require(release, "_largeEditorStylingCursorTimer = null");

            Before(release, "editor.IsHandleCreated", "editor.UseWaitCursor = false");
        }

        [TestMethod]
        public void LSFC28_CloseReconcilesOnlyChangedFinalSelectionAfterVisualScopeRestored()
        {
            var close = Member(Forms + "MainForm.cs", "private bool CloseTabPages");

            Before(close, "var selectedPageBeforeClose = tabControl1.SelectedTab", "TryCloseTabPage(targetPage)");
            Before(close, "_isClosingTabPages = false", "closeVisualScope?.Dispose()");
            Before(close, "CreateNewTab(", "closeVisualScope?.Dispose()");
            Before(close, "UpdateTabList()", "closeVisualScope?.Dispose()");
            Before(close, "closeVisualScope?.Dispose()", "RefreshSharedSqlNavigatorAfterTabClose()");
            Before(close, "restoreEmptyEditor && !_isClosingApplication", "RefreshSharedSqlNavigatorAfterTabClose()");
            Before(close, "!ReferenceEquals(selectedPageBeforeClose, tabControl1.SelectedTab)", "RefreshSharedSqlNavigatorAfterTabClose()");

            Require(close, "using var closeVisualScope");

            Assert.AreEqual(1, Regex.Matches(close, Regex.Escape("RefreshSharedSqlNavigatorAfterTabClose()")).Count);
        }

        [TestMethod]
        public void LSFC29_PostCloseF9PublishesFinalCacheBeforeDemandingMissingResult()
        {
            const string host = Forms + "MainForm.SharedSqlNavigator.cs";

            var reconcile = Member(host, "private void RefreshSharedSqlNavigatorAfterTabClose");
            var refresh = Member(host, "private void RefreshSharedSqlNavigator");

            Before(reconcile, "!AppConfigHelper.EnableSqlNavigator", "RefreshSharedSqlNavigator()");
            Before(reconcile, "_isClosingTabPages || _isClosingApplication || _deferFileOpeningPaint", "RefreshSharedSqlNavigator()");
            Before(reconcile, "c1DockingTabLeftPanel.SelectedTab != tabLeftSqlNavigator", "RefreshSharedSqlNavigator()");
            Before(reconcile, "RefreshSharedSqlNavigator()", "_sharedSqlNavigatorSnapshot == null && !_sharedSqlNavigatorStatus.HasValue");
            Before(reconcile, "_sharedSqlNavigatorSnapshot == null && !_sharedSqlNavigatorStatus.HasValue", "EnsureSharedSqlNavigatorCurrent()");

            Require(refresh, "var selectedTab = tabControl1.SelectedTab");
            Require(refresh, "query.TryGetCurrentSqlNavigatorStatus(identity, out var status, out var rowCount)");

            Reject(refresh, "EnsureSharedSqlNavigatorCurrent()");
            Reject(reconcile, "BuildSqlNavigatorTable(");
        }

        [TestMethod]
        public void LSFC30_CloseBatchDoesNotDemandIntermediateEditorsOrChangeFileOpeningGuard()
        {
            const string host = Forms + "MainForm.SharedSqlNavigator.cs";

            var demand = Member(host, "private void EnsureSharedSqlNavigatorCurrent");
            var reconcile = Member(host, "private void RefreshSharedSqlNavigatorAfterTabClose");
            var close = Member(Forms + "MainForm.cs", "private bool CloseTabPages");

            Before(demand, "_isClosingTabPages", "query.EnsureSqlNavigatorCurrent()");
            Before(demand, "_deferFileOpeningPaint", "query.EnsureSqlNavigatorCurrent()");
            Before(demand, "!AppConfigHelper.EnableSqlNavigator", "query.EnsureSqlNavigatorCurrent()");
            Before(reconcile, "_deferFileOpeningPaint", "EnsureSharedSqlNavigatorCurrent()");
            Before(close, "finally", "RefreshSharedSqlNavigatorAfterTabClose()");
            Before(close, "foreach (var targetPage in targets.Reverse())", "RefreshSharedSqlNavigatorAfterTabClose()");

            Reject(reconcile, "SelectedTab = tabLeftSqlNavigator");
        }
    }
}
