using JasonQuery.Database.Internal.Repositories;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.Data;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    [TestClass]
    [TestCategory("UIPERFED2F5E")]
    public sealed class MainFormLocationPersistenceGoldenTests
    {
        private const string DomainUser = @"DOMAIN\O'Neil";
        private const string Date = "2026/12/24 06:30:00";

        private static string Source(params string[] parts)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var path = Path.Combine(directory.FullName, Path.Combine(parts));

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }
                }
            }

            Assert.Fail("Source file not found: " + Path.Combine(parts));
            return string.Empty;
        }

        private static string MainSource()
        {
            return Source("JasonQuery", "UI", "Forms", "MainForm.cs");
        }

        private static string RepositorySource()
        {
            return Source("JasonQuery", "Database", "Internal", "Repositories", "JasonQueryRepository.cs");
        }

        private static string Body(string source, string anchor)
        {
            var start = source.IndexOf(anchor, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing source anchor: " + anchor);

            var open = source.IndexOf('{', start + anchor.Length);

            Assert.IsTrue(open >= 0, "Missing opening brace: " + anchor);

            var depth = 0;

            for (var index = open; index < source.Length; index++)
            {
                if (source[index] == '{')
                {
                    depth++;
                }
                else if (source[index] == '}' && --depth == 0)
                {
                    return source.Substring(open, index - open + 1);
                }
            }

            Assert.Fail("Missing closing brace: " + anchor);
            return string.Empty;
        }

        private static void Before(string source, string first, string second)
        {
            var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
            var secondIndex = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(firstIndex >= 0 && secondIndex > firstIndex, first + " must precede " + second);
        }

        private static string Normalize(string sql)
        {
            return Regex.Replace(sql.Trim(), @"\s+", " ");
        }

        private static object Invoke(string methodName, Type[] parameters, params object[] args)
        {
            var method = typeof(JasonQueryRepository).GetMethod
            (
                methodName,
                BindingFlags.Static | BindingFlags.NonPublic,
                null,
                parameters,
                null
            );

            Assert.IsNotNull(method, "Missing scoped location contract: " + methodName);
            return method.Invoke(null, args);
        }

        private static IReadOnlyList<string> Inserts(bool hasX, bool hasY)
        {
            return (IReadOnlyList<string>)Invoke
            (
                "BuildMainFormLocationInsertStatements",
                new[] { typeof(string), typeof(bool), typeof(bool), typeof(string) },
                DomainUser, hasX, hasY, Date
            );
        }

        private static IReadOnlyList<string> Updates(int? savedX, int? savedY, int x, int y)
        {
            return (IReadOnlyList<string>)Invoke
            (
                "BuildMainFormLocationUpdateStatements",
                new[] { typeof(string), typeof(int?), typeof(int?), typeof(int), typeof(int), typeof(string) },
                DomainUser, savedX, savedY, x, y, Date
            );
        }

        private static DataRow Find(DataTable table, string name)
        {
            return (DataRow)Invoke
            (
                "FindMainFormLocationSettingRow",
                new[] { typeof(DataTable), typeof(string), typeof(string) },
                table, DomainUser, name
            );
        }

        private static string Predicate(string name)
        {
            return "DomainUser = 'DOMAIN\\O''Neil' AND MPID = 0 AND AttributeKey = 'GlobalConfig' AND AttributeName = '" + name + "'";
        }

        [TestMethod]
        public void UIPERFED2F5E01_StartupReusesItsExistingGlobalReadAndInitializesOnlyOncePerLoad()
        {
            var load = Body(MainSource(), "private void LoadGlobalSetting(");
            var read = Body(RepositorySource(), "internal static DataTable ReadGlobalSettingsOrThrow(");

            Before(load, "ReadGlobalSettingsOrThrow(", "InitializeMainFormLocationSettings(");

            Assert.AreEqual(1, Regex.Matches(load, @"\bReadGlobalSettingsOrThrow\s*\(").Count);
            Assert.IsTrue(Regex.IsMatch(load, @"if\s*\(\s*!bChangeLocalization\s*\)\s*\{\s*InitializeMainFormLocationSettings\(dtData\);"));
            Assert.IsFalse(load.Contains("AppConfigHelper.MainFormLocationX = GetInt("));
            Assert.IsFalse(load.Contains("AppConfigHelper.MainFormLocationY = GetInt("));
            Assert.AreEqual(1, Regex.Matches(read, @"\bExecuteQuery\s*\(").Count);
            Assert.IsFalse(read.Contains("catch"), "A failed read must not be treated as an empty successful read.");
        }

        [TestMethod]
        public void UIPERFED2F5E02_OnlyExactGlobalRowsSatisfyTheExistenceContract()
        {
            using var table = new DataTable();

            table.Columns.Add("DomainUser", typeof(string));
            table.Columns.Add("MPID", typeof(long));
            table.Columns.Add("AttributeKey", typeof(string));
            table.Columns.Add("AttributeName", typeof(string));
            table.Columns.Add("AttributeValue", typeof(string));

            table.Rows.Add(DomainUser, 42L, "GlobalConfig", "MainFormLocationX", "999");
            table.Rows.Add("another user", 0L, "GlobalConfig", "MainFormLocationX", "888");
            table.Rows.Add(DomainUser, 0L, "SplitterConfig", "MainFormLocationX", "777");
            table.Rows.Add(DomainUser, DBNull.Value, "GlobalConfig", "MainFormLocationY", "666");

            Assert.IsNull(Find(table, "MainFormLocationX"));
            Assert.IsNull(Find(table, "MainFormLocationY"));

            var x = table.Rows.Add(DomainUser, 0L, "GlobalConfig", "MainFormLocationX", "123");
            var y = table.Rows.Add(DomainUser, 0L, "GlobalConfig", "MainFormLocationY", "invalid");

            Assert.AreSame(x, Find(table, "MainFormLocationX"));
            Assert.AreSame(y, Find(table, "MainFormLocationY"), "An invalid value is not a missing row.");
        }

        [TestMethod]
        public void UIPERFED2F5E03_StartupInsertsOnlyMissingAxesWithExactScopeAndExistingDefaults()
        {
            Assert.AreEqual(0, Inserts(true, true).Count);
            Assert.AreEqual(1, Inserts(false, true).Count);
            Assert.AreEqual(1, Inserts(true, false).Count);

            var both = Inserts(false, false);

            Assert.AreEqual(2, both.Count);

            foreach (var name in new[] { "MainFormLocationX", "MainFormLocationY" })
            {
                var insert = Normalize(name.EndsWith("X", StringComparison.Ordinal) ? both[0] : both[1]);

                Assert.StartsWith("INSERT INTO SystemConfig", insert);
                Assert.Contains("DomainUser, MPID, AttributeKey, AttributeName, AttributeValue, AttributeDate", insert);
                Assert.Contains("SELECT 'DOMAIN\\O''Neil', 0, 'GlobalConfig', '" + name + "', '1', '" + Date + "'", insert);
                Assert.Contains("WHERE NOT EXISTS", insert);
                Assert.Contains(Predicate(name), insert);
                Assert.IsFalse(Regex.IsMatch(insert, @"\b(?:UPDATE|REPLACE|DELETE)\b"));
            }
        }

        [TestMethod]
        public void UIPERFED2F5E04_EnsureUsesNoRuntimeOnNormalStartupAndPublishesOnlyAfterSuccess()
        {
            var ensure = Body(RepositorySource(), "internal static void EnsureMainFormLocationSettingsOrThrow(");
            var initialize = Body(MainSource(), "private void InitializeMainFormLocationSettings(");

            Before(ensure, "BuildMainFormLocationInsertStatements(", "GetRuntime().ExecuteBatchNonQuery");
            Before(ensure, "statements.Count == 0", "GetRuntime().ExecuteBatchNonQuery");

            Assert.IsTrue(Regex.IsMatch(ensure, @"if\s*\(\s*statements\.Count\s*==\s*0\s*\)\s*\{\s*return;\s*\}"));
            Assert.AreEqual(1, Regex.Matches(ensure, @"\bExecuteBatchNonQuery\s*\(").Count);
            Assert.IsFalse(Regex.IsMatch(ensure, @"\b(?:ExecuteQuery|ExecQuery|ExecNonQuery|UpdateSetting)\s*\("));
            Assert.IsFalse(ensure.Contains("catch"));

            Before(initialize, "FindMainFormLocationSettingRow(", "EnsureMainFormLocationSettingsOrThrow(");
            Before(initialize, "EnsureMainFormLocationSettingsOrThrow(", "_savedMainFormLocationX =");
            Before(initialize, "EnsureMainFormLocationSettingsOrThrow(", "_savedMainFormLocationY =");
            Before(initialize, "EnsureMainFormLocationSettingsOrThrow(", "_mainFormLocationSettingsInitialized = true;");

            Assert.IsFalse(Regex.IsMatch(initialize, @"\b(?:ExecQuery|ExecuteQuery|GetSettingValue)\s*\("));
            Assert.IsFalse(initialize.Contains("catch"), "Do not claim initialization success after a failed write.");
        }

        [TestMethod]
        public void UIPERFED2F5E05_OnlyChangedPositiveCoordinatesProduceWrites()
        {
            Assert.AreEqual(0, Updates(100, 200, 100, 200).Count);
            Assert.AreEqual(0, Updates(100, 200, 0, -20).Count);
            Assert.AreEqual(0, Updates(100, 200, -10, 200).Count);
            Assert.AreEqual(1, Updates(100, 200, 120, 200).Count);
            Assert.AreEqual(1, Updates(100, 200, 100, 220).Count);
            Assert.AreEqual(2, Updates(100, 200, 120, 220).Count);
            Assert.AreEqual(1, Updates(null, 200, 1, 200).Count, "Invalid stored X must not be mistaken for an already persisted default.");
            Assert.AreEqual(0, Updates(null, null, 0, -1).Count);
        }

        [TestMethod]
        public void UIPERFED2F5E06_CloseWritesUpdateOnlyWithFullScopeAndExistingDateSemantics()
        {
            var statements = Updates(100, 200, 120, 220);

            Assert.AreEqual(2, statements.Count);

            for (var index = 0; index < statements.Count; index++)
            {
                var update = Normalize(statements[index]);
                var name = index == 0 ? "MainFormLocationX" : "MainFormLocationY";
                var value = index == 0 ? "120" : "220";

                Assert.StartsWith("UPDATE SystemConfig SET AttributeValue = '" + value + "'", update);
                Assert.Contains("AttributeDate = '" + Date + "'", update);
                Assert.Contains("WHERE " + Predicate(name), update);
                Assert.IsFalse(Regex.IsMatch(update, @"\b(?:SELECT|INSERT|REPLACE|DELETE)\b"));
            }

            Assert.Contains("MainFormLocationX", Updates(100, 200, 120, 200)[0]);
            Assert.Contains("MainFormLocationY", Updates(100, 200, 100, 220)[0]);
        }

        [TestMethod]
        public void UIPERFED2F5E07_CommittedCloseUsesSingleBatchAndSkipsUninitializedSettings()
        {
            var closed = Body(MainSource(), "private void MainForm_FormClosed(");
            var writer = Body(RepositorySource(), "internal static void WriteMainFormLocationOrThrow(");

            Before(closed, "CloseReason.WindowsShutDown", "JasonQueryRepository.WriteMainFormLocationOrThrow");
            Before(closed, "_mainFormLocationSettingsInitialized", "JasonQueryRepository.WriteMainFormLocationOrThrow");

            Assert.IsTrue(Regex.IsMatch(closed, @"if\s*\(\s*!_mainFormLocationSettingsInitialized\s*\)\s*\{\s*return;\s*\}"));
            Assert.AreEqual(1, Regex.Matches(closed, @"\bWriteMainFormLocationOrThrow\s*\(").Count);
            Assert.IsFalse(closed.Contains("JasonQueryRepository.UpdateSetting("));
            Assert.IsTrue(closed.Contains("_savedMainFormLocationX") && closed.Contains("_savedMainFormLocationY"));

            Before(writer, "BuildMainFormLocationUpdateStatements(", "GetRuntime().ExecuteBatchNonQuery");

            Assert.IsTrue(Regex.IsMatch(writer, @"if\s*\(\s*statements\.Count\s*==\s*0\s*\)\s*\{\s*return;\s*\}"));
            Assert.AreEqual(1, Regex.Matches(writer, @"\bExecuteBatchNonQuery\s*\(").Count);
            Assert.IsFalse(Regex.IsMatch(writer, @"\b(?:ExecuteQuery|ExecQuery|ExecNonQuery|UpdateSetting)\s*\("));
            Assert.IsFalse(writer.Contains("catch"));
        }

        [TestMethod]
        public void UIPERFED2F5E08_ExistingWindowsCloseGuardAndResourceCleanupRemain()
        {
            var main = MainSource();
            var closing = Body(main, "private void MainForm_FormClosing(");
            var closed = Body(main, "private void MainForm_FormClosed(");

            Assert.IsTrue(closing.Contains("CanAcceptWindowsSessionEnding()"));
            Assert.IsTrue(closing.Contains("e.Cancel = true;"));
            Assert.IsTrue(Regex.IsMatch(closed, @"if\s*\(\s*e\.CloseReason\s*==\s*CloseReason\.WindowsShutDown\s*\)\s*\{\s*return;\s*\}"));

            foreach (var cleanup in new[] { "DisposeSharedAutoReplace();", "DisposeSharedSqlNavigator();", "DisposeSharedTabList();", "DisposeSharedLeftPanelHost();", "MessageBoxManager.Unregister();" })
            {
                Assert.AreEqual(1, Regex.Matches(closed, Regex.Escape(cleanup)).Count);

                Before(closed, cleanup, "CloseReason.WindowsShutDown");

                Assert.IsFalse(closing.Contains(cleanup));
            }
        }

        [TestMethod]
        public void UIPERFED2F5E09_OtherSettingAndSplitterWriteRoutesAreRetained()
        {
            var repository = RepositorySource();
            var generic = Body(repository, "public static void UpdateSetting(");
            var splitter = Body(repository, "internal static void WriteSplitterSettingOrThrow(");

            Assert.IsTrue(generic.Contains("isInsertDirectly"));
            Assert.IsTrue(generic.Contains("CheckForUpdateDays"));
            Assert.IsTrue(generic.Contains("isAttributeText"));
            Assert.IsTrue(splitter.Contains("BuildSplitterSettingStatements("));
            Assert.AreEqual(1, Regex.Matches(splitter, @"\bExecuteBatchNonQuery\s*\(").Count);
        }
    }
}
