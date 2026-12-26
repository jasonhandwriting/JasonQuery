using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.QueryEditor
{
    //Source wiring guards for startup cover lifetime. Actual WinForms docking and paint order require VM verification.
    [TestClass]
    [TestCategory("UIPERFED2F4")]
    public sealed class QueryEditorWorkspaceOverlayGoldenTests
    {
        private static string FormSource(string fileName)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++)
                {
                    var path = Path.Combine(directory.FullName, "JasonQuery", "UI", "Forms", fileName);

                    if (File.Exists(path))
                    {
                        return File.ReadAllText(path);
                    }

                    directory = directory.Parent;
                }
            }

            Assert.Fail("Form source not found: " + fileName);
            return string.Empty;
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

        private static string Compact(string source)
        {
            return Regex.Replace(source, @"\s+", string.Empty);
        }

        private static string CompactBody(string source, string anchor)
        {
            return Compact(Body(source, anchor));
        }

        private static void AssertBefore(string source, string first, string second)
        {
            var firstIndex = source.IndexOf(first, StringComparison.Ordinal);
            var secondIndex = source.IndexOf(second, StringComparison.Ordinal);

            Assert.IsTrue(firstIndex >= 0 && secondIndex > firstIndex, first + " must precede " + second);
        }

        [TestMethod]
        public void UIPERFED2F401_ExistingDesignerPanelHasWorkspaceOverlayIdentityAndDocking()
        {
            var main = FormSource("MainForm.cs");
            var designer = Compact(FormSource("MainForm.designer.cs"));

            Assert.IsFalse(main.Contains("pnlArrow") || designer.Contains("pnlArrow"), "Retire the old responsibility-specific name throughout MainForm.");
            Assert.IsTrue(designer.Contains("privateSystem.Windows.Forms.PanelpnlWorkspaceOverlay;"));
            Assert.IsTrue(designer.Contains("this.pnlWorkspaceOverlay=newSystem.Windows.Forms.Panel();"));
            Assert.IsTrue(designer.Contains("this.pnlWorkspaceOverlay.Name=\"pnlWorkspaceOverlay\";"));
            Assert.IsTrue(designer.Contains("this.pnlWorkspaceOverlay.Dock=System.Windows.Forms.DockStyle.Fill;"));
            Assert.IsTrue(designer.Contains("this.pnlWorkspaceOverlay.Controls.Add(this.picArrow);"));
            Assert.IsTrue(designer.Contains("this.pnlWorkspaceOverlay.Controls.Add(this.lblPrompt4NewConnection);"));

            //Retain the existing sibling relationship and docking order, not a new overlay inside MagicLibrary.
            AssertBefore(designer, "this.Controls.Add(this.pnlWorkspaceOverlay);", "this.Controls.Add(this.c1SplitContainerMainWorkspace);");
            AssertBefore(designer, "this.Controls.Add(this.c1SplitContainerMainWorkspace);", "this.Controls.Add(this.mnuMainForm);");

            Assert.IsFalse(FormSource("MainForm.resx").Contains("pnlArrow"), "No stale Designer resource key may remain.");
        }

        [TestMethod]
        public void UIPERFED2F402_StartupOwnsOverlayOutsideTheExistingVisualScope()
        {
            var load = CompactBody(FormSource("MainForm.cs"), "private bool LoadConnectionForm()");

            //The existing modal connection decision is made before acquiring either scope.
            AssertBefore(load, "form.ShowDialog();", "usingvarworkspaceOverlayScope=newWorkspaceOpeningOverlayScope(this);");
            AssertBefore(load, "usingvarworkspaceOverlayScope=newWorkspaceOpeningOverlayScope(this);", "usingvaropeningVisualScope=newFileOpeningVisualScope(this);");
            AssertBefore(load, "if(DatabaseSqlExecutor.CurrentDataSource==DataSourceType.None||!isConnectToDatabase)", "workspaceOverlayScope.Show();");
            AssertBefore(load, "workspaceOverlayScope.Show();", "tabControl1.Visible=true;");
            AssertBefore(load, "workspaceOverlayScope.Show();", "c1SplitContainerMainWorkspace.Visible=true;");
            AssertBefore(load, "workspaceOverlayScope.Show();", "LoadDefaultSetting();");

            var disconnected = CompactBody(load, "if(DatabaseSqlExecutor.CurrentDataSource==DataSourceType.None||!isConnectToDatabase)");

            Assert.IsFalse(disconnected.Contains("workspaceOverlayScope.Show("), "The disconnected path is a prompt, not a loading cover.");
            Assert.AreEqual(1, Regex.Matches(load, @"workspaceOverlayScope\.Show\(\);").Count);
            Assert.IsFalse(load.Contains("pnlWorkspaceOverlay.Visible=false;") || load.Contains("workspaceOverlayScope.Dispose("), "Keep the cover until the method exits, after the inner visual scope unwinds.");
        }

        [TestMethod]
        public void UIPERFED2F403_ActiveOverlayCoversUnderlyingWorkspaceWithoutSuppressingItsLifecycle()
        {
            var main = FormSource("MainForm.cs");
            var scope = Body(main, "private sealed class WorkspaceOpeningOverlayScope");
            var show = CompactBody(scope, "internal void Show()");
            var constructor = CompactBody(scope, "internal WorkspaceOpeningOverlayScope(");

            Assert.IsTrue(constructor.Contains("_owner=owner;"));
            Assert.IsFalse(constructor.Contains(".Show(") || constructor.Contains(".Visible="), "Construction alone must not acquire a cover before connection succeeds.");
            Assert.IsTrue(show.Contains("_owner.IsDisposed") && show.Contains("_owner.Disposing"));

            AssertBefore(show, "_active=true;", "_owner.pnlWorkspaceOverlay.Visible=true;");
            AssertBefore(show, "_owner.picArrow.Visible=false;", "_owner.pnlWorkspaceOverlay.Visible=true;");
            AssertBefore(show, "_owner.lblPrompt4NewConnection.Visible=false;", "_owner.pnlWorkspaceOverlay.Visible=true;");
            AssertBefore(show, "_owner.pnlWorkspaceOverlay.BringToFront();", "_owner.pnlWorkspaceOverlay.Visible=true;");

            var compactScope = Compact(scope);

            Assert.IsFalse(Regex.IsMatch(compactScope, @"(?:tabControl1|c1SplitContainerMainWorkspace)\.(?:Visible|Enabled)=|Application\.DoEvents\(|Thread\.Sleep\(|Task\.Run\(|LockWindowUpdate\(|SendRedrawMessage\(|\.Refresh\(\)|\.Update\(\)|\.Focus\(\)"));
            Assert.IsFalse(compactScope.Contains("Application.UseWaitCursor=") || compactScope.Contains("Cursor.Current="), "The existing visual scope remains the sole busy-cursor owner.");
        }

        [TestMethod]
        public void UIPERFED2F404_OverlayDisposesOnlyItsOwnCoverAndPreservesDisconnectedPrompt()
        {
            var scope = Body(FormSource("MainForm.cs"), "private sealed class WorkspaceOpeningOverlayScope");
            var dispose = CompactBody(scope, "public void Dispose()");

            Assert.IsTrue(dispose.Contains("if(!_active){return;}"), "Disposal must be harmless if connection failed or the cover was already released.");

            AssertBefore(dispose, "_active=false;", "_owner.pnlWorkspaceOverlay.Visible=");
            AssertBefore(dispose, "_owner.IsDisposed", "_owner.pnlWorkspaceOverlay.Visible=");
            AssertBefore(dispose, "_owner.Disposing", "_owner.pnlWorkspaceOverlay.Visible=");

            Assert.IsTrue(dispose.Contains("varshowPrompt=!_owner._hasLogicalWorkspaceConnection;"));

            AssertBefore(dispose, "_owner.picArrow.Visible=showPrompt;", "_owner.pnlWorkspaceOverlay.Visible=showPrompt;");
            AssertBefore(dispose, "_owner.lblPrompt4NewConnection.Visible=showPrompt;", "_owner.pnlWorkspaceOverlay.Visible=showPrompt;");

            Assert.IsFalse(dispose.Contains("_owner._hasLogicalWorkspaceConnection="), "The visual cover must never grant or revoke a database connection.");
        }

        [TestMethod]
        public void UIPERFED2F405_DisconnectedAndCancelledConnectionKeepExistingPromptAndWorkspaceRules()
        {
            var load = CompactBody(FormSource("MainForm.cs"), "private bool LoadConnectionForm()");
            var empty = CompactBody(load, "if(DatabaseSqlExecutor.CurrentDataSource==DataSourceType.None||!isConnectToDatabase)");

            Assert.IsTrue(Regex.IsMatch(empty, @"(?:pnlArrow|pnlWorkspaceOverlay)\.Visible=true;"));
            Assert.IsTrue(empty.Contains("picArrow.Visible=true;") && empty.Contains("lblPrompt4NewConnection.Visible=true;"));
            Assert.IsTrue(empty.Contains("_hasLogicalWorkspaceConnection=false;"));
            Assert.IsTrue(empty.Contains("tabControl1.Visible=false;") && empty.Contains("c1SplitContainerMainWorkspace.Visible=false;"));
            Assert.IsTrue(empty.Contains("RefreshSharedLeftPanelHostState();"));

            var modal = CompactBody(load, "using(varform=newConnectionForm())");

            Assert.IsTrue(modal.Contains("form.ShowDialog();"));
            Assert.IsTrue(modal.Contains("if(form.IsApplicationExitRequested)") && modal.Contains("TryPrepareApplicationClose()"));
            Assert.IsTrue(modal.Contains("Close();") && modal.Contains("returnfalse;"));
            Assert.IsTrue(modal.Contains("_connectionFormChangeLocalization==-2") && modal.Contains("returntrue;"));
        }

        [TestMethod]
        public void UIPERFED2F406_NormalWorkspaceInitializationKeepsRestoreFallbackAndReceiptBoundaries()
        {
            var load = CompactBody(FormSource("MainForm.cs"), "private bool LoadConnectionForm()");

            AssertBefore(load, "_hasLogicalWorkspaceConnection=true;", "c1SplitContainerMainWorkspace.Visible=true;");
            AssertBefore(load, "c1SplitContainerMainWorkspace.Visible=true;", "RestoreSharedWorkspaceSplitterDistance();");
            AssertBefore(load, "InitializeSharedSchemaExplorerMetadata();", "CreateNewTab(\"Query\",temp,MyGlobal.SpecifiedSqlFile1,fileCompleted:startupBatch.Register());");
            AssertBefore(load, "AppConfigHelper.AskBeforeOpenUnsavedFiles", "usingvarrestoreRedrawScope=BeginFileOpeningRedraw();");
            AssertBefore(load, "usingvarrestoreRedrawScope=BeginFileOpeningRedraw();", "CreateNewTab(\"Query3\",tabTitle,fileNameBackup,fileNameSaved,backupCurrentPosition2.ToString());");
            AssertBefore(load, "CreateNewTab(\"Query3\",tabTitle,fileNameBackup,fileNameSaved,backupCurrentPosition2.ToString());", "EnsureStartupQueryEditor();");

            Assert.IsTrue(Regex.IsMatch(load, @"finally\{startupBatch\.FinishRegistration\(\);\}"));

            AssertBefore(load, "startupBatch.FinishRegistration();", "CompleteSharedSchemaExplorerStartup();");

            Assert.IsTrue(load.Contains("if(Visible){CompleteSharedSchemaExplorerStartup();}"));
        }

        [TestMethod]
        public void UIPERFED2F407_OrdinaryFileOpeningClosingAndShownFollowupRemainSeparate()
        {
            var main = FormSource("MainForm.cs");
            var constructor = CompactBody(main, "public MainForm()");

            Assert.IsTrue(constructor.Contains("Shown+=(sender,e)=>CompleteSharedSchemaExplorerStartup();"));

            foreach (var anchor in new[]
            {
                "private void CreateNewTab(", "private TabPage CreateNewTabCore(",
                "private void OpenFileSelection(", "private bool CloseTabPages(",
                "private sealed class FileOpeningVisualScope", "private sealed class FileOpeningRedrawScope",
                "private sealed class QueryEditorCloseVisualScope"
            })
            {
                var body = CompactBody(main, anchor);

                Assert.IsFalse(body.Contains("pnlWorkspaceOverlay") || body.Contains("WorkspaceOpeningOverlayScope"), "Do not add a persistent cover to ordinary operations: " + anchor);
            }
        }
    }
}
