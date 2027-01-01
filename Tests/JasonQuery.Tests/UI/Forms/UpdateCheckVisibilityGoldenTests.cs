using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;

namespace JasonQuery.Tests.UI.Forms
{
    //Golden-first source contracts. Actual WinForms visibility and timing require VM GUI qualification.
    [TestClass]
    [TestCategory("UCV")]
    public sealed class UpdateCheckVisibilityGoldenTests
    {
        private const string Main = "JasonQuery/UI/Forms/MainForm.cs";
        private const string Update = "JasonQuery/UI/Forms/UpdateForm.cs";

        private static string ReadSource(string path)
        {
            foreach (var origin in new[] { AppDomain.CurrentDomain.BaseDirectory, Directory.GetCurrentDirectory() })
            {
                var directory = new DirectoryInfo(origin);

                for (var depth = 0; depth < 12 && directory != null; depth++, directory = directory.Parent)
                {
                    var candidate = Path.Combine(directory.FullName, path.Replace('/', Path.DirectorySeparatorChar));

                    if (File.Exists(candidate))
                    {
                        return File.ReadAllText(candidate);
                    }
                }
            }

            Assert.Fail("Cannot locate repository source: " + path);
            return string.Empty;
        }

        private static string Compact(string source)
        {
            //Ignore standalone comments, whitespace and line endings.
            return Regex.Replace(Regex.Replace(source, @"(?m)^\s*//[^\r\n]*", string.Empty), @"\s+", string.Empty);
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

        private static string Between(string source, string begin, string end)
        {
            var start = source.IndexOf(begin, StringComparison.Ordinal);

            Assert.IsTrue(start >= 0, "Missing start: " + begin);

            var finish = source.IndexOf(end, start + begin.Length, StringComparison.Ordinal);

            Assert.IsTrue(finish >= 0, "Missing end: " + end);
            return source.Substring(start, finish - start);
        }

        private static void Require(string source, string token)
        {
            Assert.IsTrue(Compact(source).Contains(Compact(token)), "Missing: " + token);
        }

        private static void Reject(string source, string token)
        {
            Assert.IsFalse(Compact(source).Contains(Compact(token)), "Unexpected: " + token);
        }

        private static void RequireInOrder(string source, params string[] tokens)
        {
            var compact = Compact(source);
            var offset = 0;

            foreach (var token in tokens)
            {
                var part = Compact(token);
                var index = compact.IndexOf(part, offset, StringComparison.Ordinal);

                Assert.IsTrue(index >= 0, "Missing or out of order: " + token);

                offset = index + part.Length;
            }
        }

        private static string StartupEntry()
        {
            var source = Member(Main, "private void MainForm_Load");

            return Between(source, "if(MyLibrary.CheckForUpdate)", "lblDomainUser.Text=");
        }

        private static string SharedCheck()
        {
            //Allow the shared Task to return its failure message in B2.
            var source = Compact(ReadSource(Update));

            var declaration = source.Contains("privateasyncTask<string>CheckForUpdatesAsync(")
                              ? "private async Task<string> CheckForUpdatesAsync"
                              : "private async Task CheckForUpdatesAsync";

            return Member(Update, declaration);
        }

        private static string StartupCheck()
        {
            return Member(Update, "public void RunStartupCheck");
        }

        [TestMethod]
        public void UCV01_ExistingCheckScheduleAndManualEntryRemain()
        {
            var startup = StartupEntry();

            RequireInOrder(startup, "if(MyLibrary.CheckForUpdate)", "MyLibrary.CheckForUpdateValue == 0 || VerifyCheckForUpdate(UpdateCheckScheduleOperation.Query)", "if(isNeedToCheckUpdate)", "new UpdateForm", "if(form.UpdateCheckCompletedSuccessfully)", "VerifyCheckForUpdate(UpdateCheckScheduleOperation.MarkCompleted);");

            Assert.AreEqual(1, Regex.Matches(startup, @"VerifyCheckForUpdate\(UpdateCheckScheduleOperation\.MarkCompleted\)").Count);

            var manual = Member(Main, "private void mnuCheckForUpdatesManually_Click");

            RequireInOrder(manual, "using(var form = new UpdateForm())", "form.ShowDialog();");
        }

        [TestMethod]
        public void UCV02_ExistingSingleAsyncLoadAndVerifiedReleaseSelectionRemain()
        {
            var check = SharedCheck();

            RequireInOrder(check, "UpdateCheckCompletedSuccessfully = false;", "_selectedRelease = null;", "_selectedPackageLocation = null;", "UpdateSourceResolver.ResolveMetadata(source, localFolder)", "UpdateChannelResolver.Resolve(AppConfigHelper.LocalVersion)", "await provider.LoadAsync(source, localFolder, CancellationToken.None)", "selector.FindUpdate", "ConfigureCompanyUpdatePackageLink(latestProductionRelease)", "ResolveAvailablePackageLocation", "btnUpdateNow.Enabled = _selectedRelease != null && _selectedPackageLocation != null;");

            Assert.AreEqual(1, Regex.Matches(check, @"provider\.LoadAsync\(").Count);

            Require(check, "lblInfoHasNewVersion");
            Require(check, "lblInfoLatest");
            Require(check, "BuildUpdateCheckFailureMessage(ex, source, metadataLocation)");
        }

        [TestMethod]
        public void UCV03_ExistingVerifiedUpdaterRequestContractRemains()
        {
            var launch = Member(Update, "private void btnUpdateNow_Click");

            RequireInOrder(launch, "File.Exists(executeName) && _selectedRelease != null && _selectedPackageLocation != null", "IsUpdaterRunning(executeName)", "new UpdateExecutionRequest", "PackageLocation = _selectedPackageLocation.Value", "ExpectedSize = _selectedRelease.Asset.Size", "ExpectedDigest = _selectedRelease.Asset.Digest", "TargetVersion = _selectedRelease.Version", "UpdateExecutionRequestFile.Write(request)", "Process.Start(infoExe);");

            Require(launch, "UpdateExecutionRequestFile.TryDelete(requestPath);");
        }

        [TestMethod]
        public void UCV04_StartupDispatchesHiddenCheckBeforeScheduleCompletion()
        {
            var startup = StartupEntry();

            RequireInOrder(startup, "new UpdateForm", "form.RunStartupCheck();", "if(form.UpdateCheckCompletedSuccessfully)", "VerifyCheckForUpdate(UpdateCheckScheduleOperation.MarkCompleted);");

            Assert.AreEqual(1, Regex.Matches(startup, @"form\.RunStartupCheck\(\)").Count);

            Reject(startup, "form.ShowDialog(");
            Reject(startup, "form.Show(");
        }

        [TestMethod]
        public void UCV05_FormLoadInitializesOnlyAndNeverStartsOrShowsAnUpdate()
        {
            var load = Member(Update, "private void Form_Load");

            Require(load, "InitializeUpdateForm();");

            Reject(load, "CheckForUpdatesAsync(");
            Reject(load, "RunStartupCheck(");
            Reject(load, "Hide();");
            Reject(load, "Show();");
            Reject(load, "ShowDialog(");
            Reject(load, "await ");
        }

        [TestMethod]
        public void UCV06_InitializationIsIdempotentAndPrecedesStartupWork()
        {
            var init = Member(Update, "private void InitializeUpdateForm");

            RequireInOrder(init, "if(_isInitialized){return;}", "LocalizationHelper.ApplyLanguageInfo(this, false);", "ConfigureMetadataLink(", "lnkDownloadJasonQuery64.Enabled = false;", "btnUpdateNow.Enabled = false;", "grpDownloadInfo.Text +=", "_isInitialized = true;");
            RequireInOrder(StartupCheck(), "InitializeUpdateForm();", "new MessageForm()", "await CheckForUpdatesAsync()");

            Reject(init, "CheckForUpdatesAsync(");
            Reject(init, "ShowDialog(");
        }

        [TestMethod]
        public void UCV07_ProgressDialogOwnsOneAsyncCheckAndAlwaysFinishes()
        {
            var startup = StartupCheck();

            RequireInOrder(startup, "using(var progress = new MessageForm())", "var checkFinished = false;", "progress.FormClosing +=", "if(!checkFinished && args.CloseReason == CloseReason.UserClosing)", "args.Cancel = true;", "progress.Shown += async", "try", "await CheckForUpdatesAsync()", "finally", "checkFinished = true;", "progress.Close();", "progress.ShowDialog();");

            Assert.AreEqual(1, Regex.Matches(startup, @"awaitCheckForUpdatesAsync\(\)").Count);

            RequireInOrder(startup, "progress.ShowDialog();", "if(!checkFinished)", "return;");

            Reject(startup, "Application.DoEvents(");
            Reject(startup, ".GetAwaiter().GetResult()");
            Reject(startup, "Task.Run(");
        }

        [TestMethod]
        public void UCV08_OnlyVerifiedNewReleaseShowsStartupUpdateFormAfterProgress()
        {
            var startup = StartupCheck();

            RequireInOrder(startup, "progress.ShowDialog();", "if(!checkFinished)", "if(!string.IsNullOrEmpty(failureMessage))", "ShowUpdateCheckError(failureMessage);", "return;", "if(UpdateCheckCompletedSuccessfully && _selectedRelease != null){ShowDialog();}");

            Assert.AreEqual(1, Regex.Matches(startup, @"(?<![\w.])ShowDialog\(\)").Count);

            Reject(startup, "Opacity");
            Reject(startup, "Hide();");
        }

        [TestMethod]
        public void UCV09_SharedCheckReturnsOutcomeWithoutFormLifetimeChanges()
        {
            var check = SharedCheck();

            Require(check, "private async Task<string> CheckForUpdatesAsync()");

            RequireInOrder(check, "UpdateCheckCompletedSuccessfully = false;", "await provider.LoadAsync(", "btnUpdateNow.Enabled = _selectedRelease != null && _selectedPackageLocation != null;", "lblInfoHasNewVersion", "lblInfoLatest", "UpdateCheckCompletedSuccessfully = true;", "return null;");

            Require(check, "return BuildUpdateCheckFailureMessage(ex, source, metadataLocation);");

            RequireInOrder(check, "finally", "if(!IsDisposed)", "Cursor = Cursors.Default;", "btnCheckForUpdates.Enabled = true;");

            Reject(check, "IsCheckOnStartup");
            Reject(check, "Show();");
            Reject(check, "ShowDialog(");
            Reject(check, "Hide();");
            Reject(check, "Close();");
            Reject(check, "CloseStartupMessage(");
            Reject(check, "MessageBox.Show(");
        }

        [TestMethod]
        public void UCV10_ManualCheckReportsFailureWithoutClosingAndStartupReportsAfterProgress()
        {
            var manual = Member(Update, "private async void btnCheckForUpdates_Click");

            RequireInOrder(manual, "await CheckForUpdatesAsync()", "if(!string.IsNullOrEmpty(failureMessage))", "ShowUpdateCheckError(failureMessage);");

            Assert.AreEqual(1, Regex.Matches(manual, @"awaitCheckForUpdatesAsync\(\)").Count);

            Reject(manual, "Close();");
            Reject(manual, "Hide();");
            Reject(manual, "RunStartupCheck(");

            var report = Member(Update, "private void ShowUpdateCheckError");

            Require(report, "MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);");

            RequireInOrder(StartupCheck(), "progress.Close();", "progress.ShowDialog();", "ShowUpdateCheckError(failureMessage);");
        }
    }
}
