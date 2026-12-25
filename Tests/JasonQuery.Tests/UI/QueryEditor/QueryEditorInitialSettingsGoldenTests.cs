using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards. Persisted values, new-editor defaults, dropdown behavior and latency require VM verification.
    [TestClass]
    [TestCategory("UIPERFED1")]
    public sealed class QueryEditorInitialSettingsGoldenTests
    {
        private static string Source(params string[] relativePath)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, Path.Combine(relativePath));

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Source file not found: " + Path.Combine(relativePath));
            return string.Empty;
        }

        private static string FormSource(string fileName)
        {
            return Source("JasonQuery", "UI", "Forms", fileName);
        }

        private static string RepositorySource()
        {
            return Source("JasonQuery", "Database", "Internal", "Repositories", "JasonQueryRepository.cs");
        }

        private static string BlockBody(string source, string anchor)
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
                else if (source[index] == '}')
                {
                    depth--;

                    if (depth == 0)
                    {
                        return source.Substring(open, index - open + 1);
                    }
                }
            }

            Assert.Fail("Missing closing brace: " + anchor);
            return string.Empty;
        }

        private static void AssertBefore(string source, string first, string second)
        {
            var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
            var secondIndex = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(firstIndex >= 0 && secondIndex > firstIndex, first + " must precede " + second);
        }

        [TestMethod]
        public void UIPERFED101_BothLiveSplittersRetainTheirExistingDefaults()
        {
            var query = FormSource("QueryForm.cs");
            var baseUi = BlockBody(FormSource("QueryForm.FormLoad.cs"), "private void InitializeFormLoadBaseUi()");
            var show = BlockBody(query, "private void ShowMainContentAfterOpening()");
            var apply = BlockBody(query, "private void LoadSplitterData(");

            Assert.IsTrue(baseUi.Contains("LoadSplitterData(\"LL/RR\")"));
            Assert.IsTrue(show.Contains("LoadSplitterData(\"U/D\")"));
            Assert.IsTrue(apply.Contains("splitContainer4.SplitterDistance = settings.LeftRightSplitterDistance ?? 250;"));
            Assert.IsTrue(apply.Contains("settings.UpDownSplitterDistance.HasValue"));
            Assert.IsTrue(apply.Contains("splitContainer3.SplitterDistance = settings.UpDownSplitterDistance.Value;"));
            Assert.IsFalse(apply.Contains("case \"L/R\":"));
        }

        [TestMethod]
        public void UIPERFED102_AllNewEditorsUseOneHostOwnedSplitterDefaultsRoute()
        {
            var main = FormSource("MainForm.cs");
            var create = BlockBody(main, "private TabPage CreateNewTabCore(");
            var get = BlockBody(main, "private QueryForm.OpeningSettingsSnapshot GetQueryEditorOpeningSettings()");

            Assert.IsTrue(main.Contains("private QueryForm.OpeningSettingsSnapshot _queryEditorOpeningSettings;"));
            Assert.IsTrue(Regex.IsMatch(create, @"InitialOpeningSettings\s*=\s*GetQueryEditorOpeningSettings\(\)"));
            Assert.IsTrue(get.Contains("QueryForm.TryLoadOpeningSettings("));
            Assert.AreEqual(1, Regex.Matches(main, @"\bQueryForm\s*\.\s*TryLoadOpeningSettings\s*\(").Count);
            Assert.IsFalse(Regex.IsMatch(main, @"\bQueryForm\s*\.\s*LoadOpeningSettings\s*\("));
            Assert.IsFalse(main.Contains("openingSettings:"));
        }

        [TestMethod]
        public void UIPERFED103_SharedDefaultsRequireExactProfileAndResetForNewWorkspace()
        {
            var query = FormSource("QueryForm.cs");
            var main = FormSource("MainForm.cs");
            var match = BlockBody(query, "internal bool MatchesScope(string domainUser, string motherPid)");
            var get = BlockBody(main, "private QueryForm.OpeningSettingsSnapshot GetQueryEditorOpeningSettings()");
            var connection = BlockBody(main, "private bool LoadConnectionForm()");

            Assert.IsTrue(match.Contains("string.Equals(DomainUser, domainUser, StringComparison.Ordinal)"));
            Assert.IsTrue(match.Contains("string.Equals(MotherPid, motherPid, StringComparison.Ordinal)"));
            Assert.IsTrue(get.Contains("MyGlobal.DomainUser"));
            Assert.IsTrue(get.Contains("JasonQueryRepository.DbMotherPid"));

            AssertBefore(get, "MatchesScope(domainUser, motherPid)", "return _queryEditorOpeningSettings;");
            AssertBefore(connection, "_queryEditorOpeningSettings = null;", "_hasLogicalWorkspaceConnection = true;");
        }

        [TestMethod]
        public void UIPERFED104_SplitterReadIsScopedAndDoesNotLoadGridHistoryOrRepeatPerEditor()
        {
            var query = FormSource("QueryForm.cs");
            var snapshot = BlockBody(query, "internal sealed class OpeningSettingsSnapshot");
            var load = BlockBody(query, "internal static bool TryLoadOpeningSettings(");
            var get = BlockBody(query, "private OpeningSettingsSnapshot GetOpeningSettings()");
            var mainGet = BlockBody(FormSource("MainForm.cs"), "private QueryForm.OpeningSettingsSnapshot GetQueryEditorOpeningSettings()");

            Assert.IsTrue(load.Contains("QueryEditor_LL/RR"));
            Assert.IsTrue(load.Contains("QueryEditor_U/D"));
            Assert.IsTrue(load.Contains("DomainUser ="));
            Assert.IsTrue(load.Contains("MPID ="));
            Assert.IsTrue(load.Contains("SplitterConfig"));
            Assert.IsTrue(load.Contains("ORDER BY AttributeDate DESC"));
            Assert.IsFalse(load.Contains("FindList_Grid"));
            Assert.IsFalse(snapshot.Contains("GridFindHistory"));
            Assert.IsFalse(Regex.IsMatch(get, @"\b(?:TryLoadOpeningSettings|LoadOpeningSettings|ExecQuery)\s*\("));
            Assert.IsTrue(Regex.IsMatch(mainGet, @"if\s*\(\s*QueryForm\.TryLoadOpeningSettings\s*\([^;]*?\)\s*\)\s*\{[^{}]*?_queryEditorOpeningSettings\s*=", RegexOptions.Singleline), "Only a successful database read may publish shared defaults. Failure may use local defaults but must remain retryable.");
        }

        [TestMethod]
        public void UIPERFED105_OnlySuccessfulSplitterPersistencePublishesNewDefaults()
        {
            var query = FormSource("QueryForm.cs");
            var save = BlockBody(query, "private void SaveSplitterData(");
            var remember = BlockBody(query, "internal void RememberSplitterDistance(");
            var publish = BlockBody(FormSource("MainForm.cs"), "internal void RememberQueryEditorSplitterDistance(");
            var show = BlockBody(query, "private void ShowMainContentAfterOpening()");

            AssertBefore(save, "MatchesScope(", "JasonQueryRepository.WriteSplitterSettingOrThrow");
            AssertBefore(save, "JasonQueryRepository.WriteSplitterSettingOrThrow", "RememberQueryEditorSplitterDistance(");

            Assert.IsFalse(save.Contains("ReadQueryEditorSplitterSettingsOrThrow("));

            Assert.AreEqual(1, Regex.Matches(save, @"\bRememberQueryEditorSplitterDistance\s*\(").Count);
            Assert.IsFalse(Regex.IsMatch(show, @"\b_openingSettings\s*=\s*null\s*;"), "Keep the captured settings scope available for manual persistence.");

            AssertBefore(publish, "MatchesScope(domainUser, motherPid)", "RememberSplitterDistance(");

            Assert.IsFalse(publish.Contains("GetQueryEditorOpeningSettings("), "A successful save updates already loaded defaults, not an additional database read.");
            Assert.IsFalse(Regex.IsMatch(save, @"\bJasonQueryRepository\s*\.\s*ExecNonQuery\s*\("), "The generic write wrapper swallows errors; it cannot authorize publishing persisted defaults.");
            Assert.IsTrue(remember.Contains("LeftRightSplitterDistance = splitterValue"));
            Assert.IsTrue(remember.Contains("UpDownSplitterDistance = splitterValue"));
            Assert.IsFalse(remember.Contains("splitContainer"));
        }

        [TestMethod]
        public void UIPERFED106_GridHistoryIsNotPopulatedDuringEditorInitialization()
        {
            var query = FormSource("QueryForm.cs");
            var initialize = BlockBody(FormSource("QueryForm.FormLoad.cs"), "private void InitializeFormLoadFindAutoReplaceAndGrid()");
            var dropdown = BlockBody(query, "private void cboFindGrid_BeforeDropDownOpen(");
            var save = BlockBody(query, "private void SaveFindList(");

            Assert.IsFalse(initialize.Contains("ApplyInitialGridFindHistory("));
            Assert.IsFalse(Regex.IsMatch(initialize, @"\bLoadFindList\s*\("));
            Assert.IsFalse(query.Contains("void ApplyInitialGridFindHistory("));
            Assert.IsTrue(dropdown.Contains("LoadFindList(\"Grid\", cboFindGrid);"));
            Assert.IsTrue(save.Contains("LoadFindList(fun, cboFindGrid);"), "History is still refreshed after an actual search-history write; no eager per-editor load.");
        }

        [TestMethod]
        public void UIPERFED107_TypedGridFindAndHistoryOrderRemainAvailableWithoutDropdown()
        {
            var query = FormSource("QueryForm.cs");
            var key = BlockBody(query, "private void cboFindGrid_KeyPress(");
            var update = BlockBody(query, "private void UpdateFindGridList()");
            var load = BlockBody(query, "private void LoadFindList(");
            var save = BlockBody(query, "private void SaveFindList(");

            AssertBefore(key, "UpdateFindGridList();", "btnFindNextGrid.PerformClick();");

            Assert.IsTrue(update.Contains("SaveFindList(\"Grid\", cboFindGrid.Text)"));
            Assert.IsTrue(load.Contains("DomainUser ="));
            Assert.IsTrue(load.Contains("MPID ="));
            Assert.IsTrue(load.Contains("ORDER BY AttributeDate DESC"));
            Assert.IsTrue(load.Contains("if (i > 20)"));
            Assert.IsTrue(save.Contains("UPDATE SystemConfig"));
            Assert.IsTrue(save.Contains("INSERT INTO SystemConfig"));
            Assert.IsTrue(save.Contains("AttributeValue ="));
        }

        [TestMethod]
        public void UIPERFED108_ManualSplitterPersistenceRemainsSeparatedByExistingKeys()
        {
            var query = FormSource("QueryForm.cs");
            var column = FormSource("QueryForm.ColumnNavigator.cs");
            var vertical = BlockBody(query, "private void splitContainer3_SplitterMoved(");
            var horizontal = BlockBody(column, "private void splitContainer4_SplitterMoved(");
            var save = BlockBody(query, "private void SaveSplitterData(");

            AssertBefore(vertical, "if (!_isSplitterSaveRequired)", "SaveSplitterData(\"U/D\",");
            AssertBefore(horizontal, "if (!_isSplitterSaveRequired)", "SaveSplitterData(\"LL/RR\",");

            var builder = BlockBody(RepositorySource(), "private static IReadOnlyList<string> BuildSplitterSettingStatements(");

            Assert.IsTrue(save.Contains("QueryEditor_{splitterKey}"));
            Assert.IsTrue(Regex.IsMatch(save, @"WriteSplitterSettingOrThrow\s*\(\s*domainUser\s*,\s*motherPid\s*,\s*attributeName\s*,\s*splitterValue\s*\)"));
            Assert.IsTrue(builder.Contains("SplitterConfig"));
            Assert.IsTrue(builder.Contains("DomainUser ="));
            Assert.IsTrue(builder.Contains("MPID ="));
            Assert.IsTrue(builder.Contains("AttributeName ="));
        }

        [TestMethod]
        public void UIPERFED109_SplitterRepositoryDoesNotTreatDatabaseErrorsAsEmptyOrSuccessful()
        {
            var repository = RepositorySource();
            var read = BlockBody(repository, "internal static DataTable ReadQueryEditorSplitterSettingsOrThrow(");
            var write = BlockBody(repository, "internal static void WriteSplitterSettingOrThrow(");
            var load = BlockBody(FormSource("QueryForm.cs"), "internal static bool TryLoadOpeningSettings(");

            Assert.IsTrue(read.Contains("GetRuntime().ExecuteQuery"));
            Assert.IsTrue(write.Contains("GetRuntime().ExecuteBatchNonQuery"));
            Assert.IsFalse(read.Contains("catch"));
            Assert.IsFalse(write.Contains("catch"));
            Assert.IsTrue(load.Contains("ReadQueryEditorSplitterSettingsOrThrow("));
            Assert.IsTrue(load.Contains("catch"));
            Assert.IsTrue(load.Contains("return false;"));

            AssertBefore(load, "ReadQueryEditorSplitterSettingsOrThrow(", "return true;");
        }
    }
}
