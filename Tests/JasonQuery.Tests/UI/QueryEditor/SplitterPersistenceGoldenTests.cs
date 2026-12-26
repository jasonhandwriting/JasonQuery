using JasonQuery.Database.Internal.Repositories;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    [TestClass]
    [TestCategory("UIPERFED2F5")]
    public sealed class SplitterPersistenceGoldenTests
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

        private static void Before(string source, string first, string second)
        {
            var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
            var secondIndex = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(firstIndex >= 0 && secondIndex > firstIndex, first + " must precede " + second);
        }

        private static string Normalize(string value)
        {
            return Regex.Replace(value.Trim(), @"\s+", " ");
        }

        //Invoke the future pure SQL-builder contract by reflection, so the RED build does not require changing the production assembly or opening a real database.
        private static IReadOnlyList<string> Build(string user, string pid, string name, int distance)
        {
            var method = typeof(JasonQueryRepository).GetMethod
            (
                "BuildSplitterSettingStatements",
                BindingFlags.Static | BindingFlags.NonPublic,
                null,
                new[] { typeof(string), typeof(string), typeof(string), typeof(int), typeof(string) },
                null
            );

            Assert.IsNotNull(method, "Missing scoped Splitter SQL-builder contract.");

            var result = method.Invoke(null, new object[] { user, pid, name, distance, "2026/12/24 06:30:00" });

            Assert.IsInstanceOfType(result, typeof(IReadOnlyList<string>));

            var statements = (IReadOnlyList<string>)result;

            Assert.AreEqual(2, statements.Count, "One update, then one conditional insert.");
            return statements;
        }

        private static void Reject(string user, string pid, string name, int distance)
        {
            try
            {
                Build(user, pid, name, distance);
            }
            catch (TargetInvocationException ex)
            {
                Assert.IsTrue(ex.InnerException is ArgumentException || ex.InnerException is InvalidOperationException, "Unexpected validation exception: " + ex.InnerException);
                return;
            }

            Assert.Fail("Invalid splitter scope or value was accepted.");
        }

        [TestMethod]
        public void UIPERFED2F501_MainWorkspacePersistsExactSettingBeforePublishingPreferredDistance()
        {
            var source = FormSource("MainForm.SharedLeftPanelHost.cs");
            var capture = Body(source, "private void CaptureSharedWorkspaceSplitterDistance(");
            var scope = Body(source, "private bool MatchesSharedWorkspaceSplitterScope(");
            var flush = Body(source, "private void FlushPendingSharedWorkspaceSplitterPersistence()");
            var persist = Body(source, "private void PersistSharedWorkspaceSplitterDistance(");

            Assert.IsTrue(source.Contains("SharedWorkspaceSplitterSettingName = \"MainForm_L/R\""));

            Before(capture, "MainFormSplitterDistancePolicy.ShouldPersist(", "QueueSharedWorkspaceSplitterPersistence(");

            Assert.IsTrue(scope.Contains("string.Equals(domainUser, MyGlobal.DomainUser, StringComparison.Ordinal)"));
            Assert.IsTrue(scope.Contains("string.Equals(motherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal)"));
            Assert.IsTrue(flush.Contains("PersistSharedWorkspaceSplitterDistance(pending.Value.DomainUser, pending.Value.MotherPid, pending.Value.Distance)"));
            Assert.IsTrue(Regex.IsMatch(persist, @"WriteSplitterSettingOrThrow\s*\(\s*domainUser\s*,\s*motherPid\s*,\s*SharedWorkspaceSplitterSettingName\s*,\s*currentDistance\s*\)"));

            Before(persist, "MatchesSharedWorkspaceSplitterScope(domainUser, motherPid)", "WriteSplitterSettingOrThrow");
            Before(persist, "WriteSplitterSettingOrThrow", "_sharedWorkspacePreferredDistance = currentDistance;");

            Assert.AreEqual(1, Regex.Matches(persist, @"_sharedWorkspacePreferredDistance\s*=\s*currentDistance\s*;").Count);
            Assert.IsTrue(Regex.IsMatch(persist, @"try\s*\{[^{}]*WriteSplitterSettingOrThrow[^{}]*_sharedWorkspacePreferredDistance\s*=\s*currentDistance\s*;[^{}]*\}\s*finally", RegexOptions.Singleline), "A failed save must not publish the preferred distance.");

            Before(persist, "finally", "catch (Exception");

            Assert.IsTrue(persist.Contains("ExceptionDialogService."));
            Assert.IsFalse(Regex.IsMatch(persist, @"JasonQueryRepository\.UpdateSetting\s*\("));
        }

        [TestMethod]
        public void UIPERFED2F502_QueryEditorUsesCapturedProfileAndPublishesOnlyAfterBatchSuccess()
        {
            var save = Body(FormSource("QueryForm.cs"), "private void SaveSplitterData(");

            Assert.IsTrue(save.Contains("splitterKey != \"U/D\" && splitterKey != \"LL/RR\""));

            Before(save, "MatchesScope(domainUser, motherPid)", "WriteSplitterSettingOrThrow");

            Assert.IsTrue(save.Contains("QueryEditor_{splitterKey}"));
            Assert.IsTrue(Regex.IsMatch(save, @"WriteSplitterSettingOrThrow\s*\(\s*domainUser\s*,\s*motherPid\s*,\s*attributeName\s*,\s*splitterValue\s*\)"));

            Before(save, "WriteSplitterSettingOrThrow", "RememberQueryEditorSplitterDistance(domainUser, motherPid, splitterKey, splitterValue)");

            Assert.AreEqual(1, Regex.Matches(save, @"\bRememberQueryEditorSplitterDistance\s*\(").Count);
            Assert.IsFalse(save.Contains("ReadQueryEditorSplitterSettingsOrThrow"));
            Assert.IsFalse(save.Contains("WriteQueryEditorSplitterSettingOrThrow"));
            Assert.IsFalse(save.Contains("SELECT * FROM SystemConfig"));
            Assert.IsFalse(save.Contains("catch"));
        }

        [TestMethod]
        public void UIPERFED2F503_RepositoryUsesOneInternalRuntimeBatchAndPropagatesFailure()
        {
            var source = RepositorySource();
            var write = Body(source, "internal static void WriteSplitterSettingOrThrow(");

            Before(write, "BuildSplitterSettingStatements(", "GetRuntime().ExecuteBatchNonQuery");

            Assert.AreEqual(1, Regex.Matches(write, @"\bExecuteBatchNonQuery\s*\(").Count);
            Assert.IsTrue(write.Contains("DbConnectionString"));
            Assert.IsTrue(write.Contains("DbConnectionPassword"));
            Assert.IsFalse(Regex.IsMatch(write, @"\b(?:ExecuteQuery|ExecuteNonQuery|ExecQuery|ExecNonQuery|UpdateSetting|Commit)\s*\("));
            Assert.IsFalse(write.Contains("catch"), "Repository errors must reach the existing UI failure boundary.");
        }

        [TestMethod]
        public void UIPERFED2F504_ExactScopeIsSharedByUpdateAndConditionalInsert()
        {
            foreach (var name in new[] { "MainForm_L/R", "QueryEditor_U/D", "QueryEditor_LL/RR" })
            {
                var statements = Build("DOMAIN\\O'Neil", "42", name, 321);
                var update = Normalize(statements[0]);
                var insert = Normalize(statements[1]);
                var predicate = "DomainUser = 'DOMAIN\\O''Neil' AND MPID = 42 AND AttributeKey = 'SplitterConfig' AND AttributeName = '" + name + "'";

                Assert.StartsWith("UPDATE SystemConfig SET AttributeValue = '321'", update);
                Assert.Contains("WHERE " + predicate, update);
                Assert.StartsWith("INSERT INTO SystemConfig", insert);
                Assert.Contains("SELECT 'DOMAIN\\O''Neil', 42, 'SplitterConfig', '" + name + "', '321'", insert);
                Assert.Contains("WHERE NOT EXISTS", insert);

                Assert.IsTrue(Regex.IsMatch(insert, @"WHERE NOT EXISTS\s*\(\s*SELECT 1 FROM SystemConfig WHERE " + Regex.Escape(predicate) + @"\s*\)"));
                Assert.IsFalse(Regex.IsMatch(insert, @"\b(?:REPLACE|DELETE)\b"));
            }
        }

        [TestMethod]
        public void UIPERFED2F505_ExistingDateSemanticsAreRetainedForAllThreeKeys()
        {
            var main = Build("user", "42", "MainForm_L/R", 300);

            Assert.Contains("AttributeDate = '2026/12/24 06:30:00'", Normalize(main[0]));
            Assert.Contains("AttributeValue, AttributeDate", Normalize(main[1]));
            Assert.Contains("'300', '2026/12/24 06:30:00'", Normalize(main[1]));

            foreach (var name in new[] { "QueryEditor_U/D", "QueryEditor_LL/RR" })
            {
                var query = Build("user", "42", name, 300);

                Assert.IsFalse(query[0].Contains("AttributeDate"));
                Assert.IsFalse(query[1].Contains("AttributeDate"));
            }
        }

        [TestMethod]
        public void UIPERFED2F506_UnknownKeysAndInvalidProfileOrDistanceFailClosed()
        {
            Reject("user", "42", "QueryEditor_L/R", 300);
            Reject("user", "42", "MainFormLocationX", 300);
            Reject("user", "42", "mainform_l/r", 300);
            Reject("user", "42; DELETE FROM SystemConfig", "MainForm_L/R", 300);
            Reject("user", "", "MainForm_L/R", 300);
            Reject("user", "-1", "MainForm_L/R", 300);
            Reject(null, "42", "QueryEditor_U/D", 300);
            Reject("user", "42", "QueryEditor_U/D", -1);

            //The valid integer boundary is still governed by each control's existing layout policy.
            Build("user", "42", "QueryEditor_LL/RR", 0);
        }

        [TestMethod]
        public void UIPERFED2F507_ManualGestureAndProgrammaticLayoutGuardsStayInPlace()
        {
            var main = FormSource("MainForm.SharedLeftPanelHost.cs");
            var move = Body(main, "private void SharedWorkspaceSplitterMoving(");
            var moved = Body(main, "private void SharedWorkspaceSplitterMoved(");
            var apply = Body(main, "private void ApplySharedWorkspacePreferredDistance()");

            Assert.IsTrue(move.Contains("_sharedWorkspaceSplitterUserDragging = true;"));

            Before(moved, "var userDragging = _sharedWorkspaceSplitterUserDragging;", "_sharedWorkspaceSplitterUserDragging = false;");

            var capture = Body(main, "private void CaptureSharedWorkspaceSplitterDistance(");

            Assert.IsTrue(capture.Contains("allowedDistance != currentDistance"));
            Assert.IsTrue(capture.Contains("MainFormSplitterDistancePolicy.ShouldPersist(true, _sharedWorkspaceSplitterRestoring, workspace.Visible, !_sharedWorkspaceLeftPanelVisible"));
            Assert.IsTrue(apply.Contains("_sharedWorkspaceSplitterRestoring = true;"));
            Assert.IsTrue(apply.Contains("_sharedWorkspaceSplitterRestoring = false;"));
            Assert.IsFalse(apply.Contains("JasonQueryRepository."));

            var query = FormSource("QueryForm.cs");
            var column = FormSource("QueryForm.ColumnNavigator.cs");

            Before(Body(query, "private void splitContainer3_SplitterMoved("), "if (!_isSplitterSaveRequired)", "SaveSplitterData(\"U/D\",");
            Before(Body(column, "private void splitContainer4_SplitterMoved("), "if (!_isSplitterSaveRequired)", "SaveSplitterData(\"LL/RR\",");
        }

        [TestMethod]
        public void UIPERFED2F508_ExistingLayoutFocusAndTraceRemainWithOnlyMainWorkspaceDeferredPersistence()
        {
            var query = FormSource("QueryForm.cs");
            var column = FormSource("QueryForm.ColumnNavigator.cs");
            var mainSource = FormSource("MainForm.SharedLeftPanelHost.cs");
            var mainMoved = Body(mainSource, "private void SharedWorkspaceSplitterMoved(");
            var main = Body(mainSource, "private void PersistSharedWorkspaceSplitterDistance(");
            var queue = Body(mainSource, "private void QueueSharedWorkspaceSplitterPersistence(");

            Assert.AreEqual(1, Regex.Matches(mainMoved, @"\bBeginInvoke\s*\(").Count);

            Before(mainMoved, "BeginInvoke(", "CaptureSharedWorkspaceSplitterDistance(");

            Assert.IsFalse(mainMoved.Contains("WriteSplitterSettingOrThrow("));
            Assert.IsFalse(Regex.IsMatch(mainMoved, @"\b(?:DoEvents|Task\.Run|Application\.Idle|Thread\.Sleep)\b"));

            var ud = Body(query, "private void splitContainer3_SplitterMoved(");
            var llrr = Body(column, "private void splitContainer4_SplitterMoved(");
            var save = Body(query, "private void SaveSplitterData(");

            Before(ud, "HideAutoCompleteGrid();", "SaveSplitterData(");

            Assert.IsTrue(ud.Contains("editor.Focus();"));

            Before(llrr, "LimitColumnNavigatorWidth();", "ResizeColumnNavigator();");
            Before(llrr, "ResizeColumnNavigator();", "SaveSplitterData(");

            Assert.IsTrue(Body(column, "private void ResizeColumnNavigator()").Contains("c1GridColumns.Refresh();"));
            Assert.IsTrue(ud.Contains("_isSplitterSaveRequired = false;"));
            Assert.IsTrue(llrr.Contains("_isSplitterSaveRequired = false;"));
            Assert.IsTrue(main.Contains("MainForm.Splitter.LR.Persistence"));
            Assert.IsTrue(queue.Contains("MainForm.Splitter.LR.Persistence.DeferredUntilIdle"));
            Assert.IsTrue(queue.Contains("Application.Idle += SharedWorkspaceSplitterPersistenceOnIdle;"));
            Assert.IsTrue(save.Contains("QueryForm.Splitter.Persistence"));

            foreach (var body in new[] { main, ud, llrr, save })
            {
                Assert.IsFalse(Regex.IsMatch(body, @"\b(?:DoEvents|BeginInvoke|Task\.Run|Application\.Idle)\b"));
            }
        }

        [TestMethod]
        public void UIPERFED2F509_GenericSettingsAndInitialReadRemainOutsideThisChange()
        {
            var repository = RepositorySource();
            var generic = Body(repository, "public static void UpdateSetting(string attributeKey,");
            var read = Body(repository, "internal static DataTable ReadQueryEditorSplitterSettingsOrThrow(");

            Assert.IsTrue(generic.Contains("SELECT * FROM SystemConfig"));
            Assert.IsTrue(generic.Contains("ExecQuery(sql)"));
            Assert.IsTrue(generic.Contains("ExecNonQuery(sql)"));
            Assert.IsTrue(read.Contains("GetRuntime().ExecuteQuery"));
            Assert.IsFalse(read.Contains("catch"));
            Assert.IsFalse(read.Contains("ExecuteBatchNonQuery"));
        }

        [TestMethod]
        public void UIPERFED2F510_ColumnFilterFitsActualPanelAndReusesLayoutAfterLocalization()
        {
            var column = FormSource("QueryForm.ColumnNavigator.cs");
            var resize = Body(column, "private void ResizeColumnFilterTextBox()");
            var navigator = Body(column, "private void ResizeColumnNavigator()");
            var localization = Body(FormSource("QueryForm.Localization.cs"), "private void ApplyLocalizationBaseTexts(");

            Assert.IsTrue(Regex.IsMatch(column, @"ColumnNavigatorFilterPadding\s*=\s*1\s*;"));
            Assert.IsTrue(Normalize(resize).Contains("Math.Max(0, splitContainer4.Panel1.ClientSize.Width - txtColumnFilter.Left - ColumnNavigatorFilterPadding)"));
            Assert.IsTrue(Normalize(resize).Contains("txtColumnFilter.Size = new Size(width, ColumnNavigatorFilterHeight);"));
            Assert.IsFalse(resize.Contains("ColumnNavigatorMinColumnWidth"));

            Before(navigator, "ResizeColumnFilterTextBox();", "IsDataTableSourceNullOrEmpty()");
            Before(localization, "txtColumnFilter.Location =", "ResizeColumnFilterTextBox();");

            Assert.IsFalse(localization.Contains("txtColumnFilter.Size ="));

            //The Grid column's own minimum and right-side allowance are independent of the filter textbox.
            Assert.IsTrue(Regex.IsMatch(column, @"ColumnNavigatorGridPadding\s*=\s*21\s*;"));
            Assert.IsTrue(Normalize(navigator).Contains("var columnWidth = c1GridColumns.Width - ColumnNavigatorGridPadding;"));
            Assert.IsTrue(navigator.Contains("ColumnNavigatorMinColumnWidth"));
        }
    }
}
