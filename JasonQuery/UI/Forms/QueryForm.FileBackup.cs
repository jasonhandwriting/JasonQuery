using JasonQuery.Core.Config;
using JasonQuery.Core.Logging;
using JasonQuery.Core.Text;
using JasonQuery.Database.Internal.Repositories;
using JasonQuery.UI.QueryEditor;
using System;
using System.IO;
using System.Text;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private sealed class BackupPersistenceProof
        {
            internal string Identity { get; set; }
            internal string DomainUser { get; set; }
            internal string MotherPid { get; set; }
            internal string BackupPath { get; set; }
            internal string ConnectionString { get; set; }
            internal string TabTitle { get; set; }
            internal string SavedPath { get; set; }
        }

        private BackupPersistenceProof _backupPersistenceProof;
        private string _restoredBackupTabTitle;

        private void InvalidateBackupPersistenceProof()
        {
            _backupPersistenceProof = null;
        }

        private void MarkBackupPersistenceSucceeded()
        {
            _backupPersistenceProof = new BackupPersistenceProof
            {
                Identity = _backupFileName,
                DomainUser = MyGlobal.DomainUser,
                MotherPid = JasonQueryRepository.DbMotherPid,
                BackupPath = AppConfigHelper.BackupPath,
                ConnectionString = JasonQueryRepository.DbConnectionString,
                TabTitle = BuildEditorTabTitle(IsEditorDirty),
                SavedPath = SavedFilePath
            };
        }

        private bool CanSkipEditorBackupPersistence(string backupText)
        {
            //Proof of a successful file/metadata pair is local to this editor and scope.
            //Caret-only changes do not invalidate it.
            return _backupPersistenceProof != null
                   && !string.IsNullOrEmpty(_backupFileName)
                   && string.Equals(_backupPersistenceProof.Identity, _backupFileName, StringComparison.Ordinal)
                   && string.Equals(_backupPersistenceProof.DomainUser, MyGlobal.DomainUser, StringComparison.Ordinal)
                   && string.Equals(_backupPersistenceProof.MotherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal)
                   && string.Equals(_backupPersistenceProof.BackupPath, AppConfigHelper.BackupPath, StringComparison.Ordinal)
                   && string.Equals(_backupPersistenceProof.ConnectionString, JasonQueryRepository.DbConnectionString, StringComparison.Ordinal)
                   && string.Equals(_backupPersistenceProof.TabTitle, BuildEditorTabTitle(IsEditorDirty), StringComparison.Ordinal)
                   && string.Equals(_backupPersistenceProof.SavedPath, SavedFilePath, StringComparison.Ordinal)
                   && BackupFileMatchesEditorText(GetBackupFileFullName(), backupText);
        }

        private static bool BackupFileMatchesEditorText(string fileName, string editorText)
        {
            if (editorText == null)
            {
                return false;
            }

            try
            {
                //Only accept exact UTF-8 content, optionally preceded by its BOM.
                //Do not use the normal file loader (CRLF/Tab normalization).
                using var stream = new FileStream(fileName, FileMode.Open, FileAccess.Read, FileShare.Read);

                var hasBom = stream.ReadByte() == 0xEF && stream.ReadByte() == 0xBB && stream.ReadByte() == 0xBF;

                stream.Position = hasBom ? 3 : 0;

                //Disable BOM detection so it cannot replace the strict UTF-8 decoder.
                using var reader = new StreamReader(stream, new UTF8Encoding(false, true), false);

                var buffer = new char[4096];
                var offset = 0;
                int read;

                while ((read = reader.Read(buffer, 0, buffer.Length)) > 0)
                {
                    if (read > editorText.Length - offset)
                    {
                        return false;
                    }

                    for (var index = 0; index < read; index++)
                    {
                        if (buffer[index] != editorText[offset + index])
                        {
                            return false;
                        }
                    }

                    offset += read;
                }

                return offset == editorText.Length;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException
                                       || ex is ArgumentException || ex is NotSupportedException
                                       || ex is System.Security.SecurityException)
            {
                //Missing, locked, inaccessible or invalid UTF-8 is never positive proof.
                //The normal persistence path handles recovery or reports the failure.
                return false;
            }
        }

        private string _cleanedBackupIdentity;
        private string _cleanedBackupDomainUser;
        private string _cleanedBackupMotherPid;
        private string _cleanedBackupPath;
        private string _cleanedBackupConnectionString;

        private void InvalidateBackupCleanupProof()
        {
            _cleanedBackupIdentity = null;
            _cleanedBackupDomainUser = null;
            _cleanedBackupMotherPid = null;
            _cleanedBackupPath = null;
            _cleanedBackupConnectionString = null;
        }

        private void MarkBackupCleanupSucceeded(string backupIdentity, string domainUser, string motherPid, string backupPath, string connectionString)
        {
            _cleanedBackupDomainUser = domainUser;
            _cleanedBackupMotherPid = motherPid;
            _cleanedBackupPath = backupPath;
            _cleanedBackupConnectionString = connectionString;
            _cleanedBackupIdentity = backupIdentity;
        }

        private bool CanSkipEditorBackupCleanup(string backupIdentity)
        {
            var canSkip = !string.IsNullOrEmpty(_cleanedBackupIdentity)
                          && string.Equals(_cleanedBackupIdentity, backupIdentity, StringComparison.Ordinal)
                          && string.Equals(_backupFileName, backupIdentity, StringComparison.Ordinal)
                          && string.Equals(_cleanedBackupDomainUser, MyGlobal.DomainUser, StringComparison.Ordinal)
                          && string.Equals(_cleanedBackupMotherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal)
                          && string.Equals(_cleanedBackupPath, AppConfigHelper.BackupPath, StringComparison.Ordinal)
                          && string.Equals(_cleanedBackupConnectionString, JasonQueryRepository.DbConnectionString, StringComparison.Ordinal)
                          && !File.Exists(GetBackupFileFullName());

            if (!canSkip)
            {
                return false;
            }

            //File.Exists also returns false for some access errors. Confirm absence rather than using an inaccessible or unexpectedly missing backup directory as positive evidence.
            try
            {
                File.GetAttributes(GetBackupFileFullName());
                return false;
            }
            catch (FileNotFoundException)
            {
                TraceLogger.LogStage("Performance.UI", "Backup.Delete.SkipKnownAbsent", context: null);
                return true;
            }
            catch (Exception)
            {
                return false;
            }
        }

        internal void CleanupEditorBackup(string backupIdentity)
        {
            //The host may call this after the acknowledged close has disposed the form.
            //Use only retained backup identity and cleanup proof, never editor controls.
            InvalidateBackupPersistenceProof();

            if (CanSkipEditorBackupCleanup(backupIdentity))
            {
                return;
            }

            InvalidateBackupCleanupProof();

            if (string.IsNullOrEmpty(backupIdentity) || !string.Equals(backupIdentity, _backupFileName, StringComparison.Ordinal))
            {
                TraceLogger.LogError("Backup.Delete.IdentityMismatch", new InvalidOperationException("Editor backup identity does not match the cleanup request."));
                return;
            }

            var domainUser = MyGlobal.DomainUser;
            var motherPid = JasonQueryRepository.DbMotherPid;
            var backupPath = AppConfigHelper.BackupPath;
            var connectionString = JasonQueryRepository.DbConnectionString;

            if (!MyGlobal.TryDeleteBackupFileInfo(backupIdentity))
            {
                return;
            }

            MarkBackupCleanupSucceeded(backupIdentity, domainUser, motherPid, backupPath, connectionString);
        }

        private void tmrBackup_Tick(object sender, EventArgs e)
        {
            TryPersistEditorBackup();
        }

        internal bool TryPersistEditorBackup()
        {
            try
            {
                using var performanceScope = TraceLogger.Time("Performance.UI", "QueryForm.Backup.Persist", context: null);

                //Stop the pending timer; the same method is used during normal application exit.
                tmrBackup.Enabled = false;

                if (!AppConfigHelper.IsBackupFile || !IsEditorDirty)
                {
                    return true;
                }

                var backupText = editor.Text;

                if (CanSkipEditorBackupPersistence(backupText))
                {
                    TraceLogger.LogStage("Performance.UI", "QueryForm.Backup.SkipKnownCurrent", context: null);
                    return true;
                }

                InvalidateBackupPersistenceProof();
                InvalidateBackupCleanupProof();

                using (TraceLogger.Time("Performance.UI", "QueryForm.Backup.WriteFile", context: null))
                {
                    //CreateDirectory is also safe when the directory already exists.
                    Directory.CreateDirectory(AppConfigHelper.BackupPath);

                    //Only publish recovery metadata after the backup content has been written.
                    File.WriteAllText(GetBackupFileFullName(), backupText, Encoding.UTF8);
                }

                UpdateEditorBackupInfoIfNeeded(IsEditorDirty);
                MarkBackupPersistenceSucceeded();

                //Do not change the external-file timestamp or clear the editor's dirty state.
                return true;
            }
            catch (Exception ex)
            {
                InvalidateBackupPersistenceProof();
                ShowExceptionMessage(ex);

                return false;
            }
        }

        private string GetBackupFileFullName()
        {
            return Path.Combine(AppConfigHelper.BackupPath, _backupFileName);
        }

        private void RestoreBackupFileIfNeeded()
        {
            EnableEditorAfterFormLoad();

            if (string.IsNullOrEmpty(BackupRealFullFileName))
            {
                return;
            }

            var backupFileName = GetBackupFileFullName();

            if (!LoadFile(backupFileName, out _))
            {
                return;
            }

            ApplyRestoredBackupFileState(backupFileName);
            RestoreBackupEditorPosition();
            MarkRestoredBackupAsModifiedIfNeeded();
            TryRememberRestoredBackupPersistence();
        }

        private void TryRememberRestoredBackupPersistence()
        {
            //Only the startup recovery record can certify the original title and path.
            //Do not recreate proof if recovery changed the physical content.
            var restoredTabTitle = _restoredBackupTabTitle;

            _restoredBackupTabTitle = null;

            if (!IsEditorDirty || string.IsNullOrEmpty(_backupFileName) || restoredTabTitle == null)
            {
                return;
            }

            var restoredSavedPath = string.Equals(BackupRealFullFileName, "FileNotSavedYet", StringComparison.Ordinal) ? string.Empty : BackupRealFullFileName;

            if (!string.Equals(restoredTabTitle, BuildEditorTabTitle(IsEditorDirty), StringComparison.Ordinal)
                || !string.Equals(restoredSavedPath, SavedFilePath, StringComparison.Ordinal)
                || !BackupFileMatchesEditorText(GetBackupFileFullName(), editor.Text))
            {
                return;
            }

            MarkBackupPersistenceSucceeded();

            TraceLogger.LogStage("Performance.UI", "QueryForm.Backup.RestoreKnownCurrent", context: null);
        }

        private void EnableEditorAfterFormLoad()
        {
            editor.Enabled = true;
            editor.Focus();
        }

        private void ApplyRestoredBackupFileState(string backupFileName)
        {
            var savedFilePath = string.Equals(BackupRealFullFileName, "FileNotSavedYet", StringComparison.Ordinal) ? string.Empty : BackupRealFullFileName;

            _editorTabState = QueryEditorTabState.Restore(BuildEditorTabTitle(_restoreBackupWasDirty), savedFilePath, out _restoreBackupWasDirty);
            btnSaveRed.Tag = File.GetLastWriteTime(HasSavedFile ? SavedFilePath : backupFileName).ToString(DateTimeFormat);

            PublishEditorTabState(_restoreBackupWasDirty);
        }

        private void RestoreBackupEditorPosition()
        {
            editor.EmptyUndoBuffer();

            SetEditorPositionSafely(BackupCurrentPosition);
        }

        private void MarkRestoredBackupAsModifiedIfNeeded()
        {
            var wasDirty = _restoreBackupWasDirty;

            _restoreBackupWasDirty = false;

            if (!wasDirty)
            {
                return;
            }

            //Recovered content requires saving even with an empty undo buffer.
            _requiresSaveWithoutUndo = true;

            using (TraceLogger.Time("Check Editor Content"))
            {
                CheckEditorContent();
            }

            tmrBackup.Enabled = false;
        }

        private void SetEditorPositionSafely(int position)
        {
            var safePosition = Math.Max(0, Math.Min(position, editor.TextLength));

            editor.SelectionStart = safePosition;
            editor.CurrentPosition = safePosition;
            editor.ScrollCaret();
        }

        /// <summary>
        /// 更新此筆資料庫連線所儲存的暫存檔訊息。
        /// </summary>
        /// <param name="backupFileName">對應 SystemConfig.AttributeValue：備份檔案名稱。</param>
        /// <param name="currentPosition">對應 SystemConfig.AttributeName：備份時的 editor 游標位置。</param>
        /// <param name="tabTitle">對應 SystemConfig.AttributeText：當下主畫面頁籤顯示文字。</param>
        /// <param name="savedFullFileName">對應 SystemConfig.AttributeText2：已儲存檔案完整路徑；未存檔則為空值。</param>
        private void UpdateBackupFileInfo(string backupFileName, int currentPosition, string tabTitle = "", string savedFullFileName = "")
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "QueryForm.Backup.Metadata", context: null);

            var escapedDomainUser = EscapeSqlText(MyGlobal.DomainUser);
            var escapedBackupFileName = EscapeSqlText(backupFileName);
            var escapedTabTitle = EscapeSqlText(tabTitle);
            var escapedSavedFullFileName = EscapeSqlText(savedFullFileName);
            var now = MyGlobal.DateTimeNow();

            if (BackupFileInfoExists(escapedDomainUser, escapedBackupFileName))
            {
                UpdateExistingBackupFileInfo(escapedDomainUser, escapedBackupFileName, currentPosition, escapedTabTitle, escapedSavedFullFileName, now);

                return;
            }

            InsertBackupFileInfo(escapedDomainUser, escapedBackupFileName, currentPosition, escapedTabTitle, escapedSavedFullFileName, now);
        }

        private void UpdateExistingBackupTabTitle(string tabTitle)
        {
            if (!AppConfigHelper.IsBackupFile || !IsEditorDirty || string.IsNullOrEmpty(_backupFileName) || !File.Exists(GetBackupFileFullName()))
            {
                return;
            }

            //Rename changes only the title of an existing recovery record.
            //Do not insert a record or advance the saved caret/path without a backup write.
            var sbSql = new StringBuilder();

            sbSql.AppendLine("UPDATE SystemConfig");
            sbSql.AppendLine($"   SET AttributeText = '{EscapeSqlText(tabTitle)}'");
            sbSql.AppendLine($" WHERE DomainUser = '{EscapeSqlText(MyGlobal.DomainUser)}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'BackupFilename'");
            sbSql.Append($"   AND AttributeValue = '{EscapeSqlText(_backupFileName)}'");

            InvalidateBackupCleanupProof();

            using (TraceLogger.Time("Performance.UI", "QueryForm.Backup.RenameMetadata", context: null))
            {
                JasonQueryRepository.ExecNonQuery(sbSql.ToString(), false);
            }
        }

        private bool BackupFileInfoExists(string escapedDomainUser, string escapedBackupFileName)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "QueryForm.Backup.ReadMetadata", context: null);

            var sbSql = new StringBuilder();

            sbSql.AppendLine("SELECT * FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{escapedDomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'BackupFilename'");
            sbSql.Append($"   AND AttributeValue = '{escapedBackupFileName}'");

            var dtBackupFile = JasonQueryRepository.ReadBackupMetadataOrThrow(sbSql.ToString());

            return dtBackupFile?.Rows.Count > 0;
        }

        private void UpdateExistingBackupFileInfo(string escapedDomainUser, string escapedBackupFileName, int currentPosition, string escapedTabTitle, string escapedSavedFullFileName, string now)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "QueryForm.Backup.WriteMetadata", context: null);

            var sbSql = new StringBuilder();

            sbSql.AppendLine("UPDATE SystemConfig");
            sbSql.AppendLine($"   SET AttributeDate = '{now}',");
            sbSql.AppendLine($"       AttributeName = '{currentPosition}',");
            sbSql.AppendLine($"       AttributeText = '{escapedTabTitle}',");
            sbSql.AppendLine($"       AttributeText2 = '{escapedSavedFullFileName}'");
            sbSql.AppendLine($" WHERE DomainUser = '{escapedDomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'BackupFilename'");
            sbSql.Append($"   AND AttributeValue = '{escapedBackupFileName}'");

            JasonQueryRepository.WriteBackupMetadataOrThrow(sbSql.ToString());
        }

        private void InsertBackupFileInfo(string escapedDomainUser, string escapedBackupFileName, int currentPosition, string escapedTabTitle, string escapedSavedFullFileName, string now)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "QueryForm.Backup.WriteMetadata", context: null);

            var sbSql = new StringBuilder();

            sbSql.AppendLine("INSERT INTO SystemConfig");
            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeValue, AttributeName, AttributeText, AttributeText2, AttributeDate)");
            sbSql.Append("VALUES ");
            sbSql.Append($"('{escapedDomainUser}', ");
            sbSql.Append($"{JasonQueryRepository.DbMotherPid}, ");
            sbSql.Append("'BackupFilename', ");
            sbSql.Append($"'{escapedBackupFileName}', ");
            sbSql.Append($"'{currentPosition}', ");
            sbSql.Append($"'{escapedTabTitle}', ");
            sbSql.Append($"'{escapedSavedFullFileName}', ");
            sbSql.Append($"'{now}')");

            JasonQueryRepository.WriteBackupMetadataOrThrow(sbSql.ToString());
        }

        private static string EscapeSqlText(string value)
        {
            return TextHelper.GetSafeString(value).Replace("'", "''");
        }
    }
}
