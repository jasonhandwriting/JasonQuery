using C1.Win.C1TrueDBGrid;
using IconLibrary;
using JasonLibrary.Core;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Database.Internal.Repositories;
using JasonQuery.Database.Providers.Readers;
using JasonQuery.UI.Forms;
using JasonQuery.UI.Helpers;
using JasonQuery.UI.Services;
using System;
using System.Collections.Generic;
using System.Data;
using System.Diagnostics;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Windows.Forms;

namespace JasonQuery.Core.Config
{
    public static class MyGlobal
    {
        public static Assembly IconLibrary = null;
        public static string Separator = " ";
        public static string Separator3 = "   ";
        public static string Separator3s = " ` ";
        public static string Separator5 = "     ";
        public static string Separator7 = "       ";
        public static string SeparatorPlus1 = "!~|||~!";
        public static string SeparatorPlus2 = "|~!!!~|";
        public static string SeparatorPlus3 = "¡i¡i¡";
        public static string SeparatorPlus4 = "¡j¡j¡";
        public static string Separator00A1 = "¡"; //20240301 for 定時備份
        public static string Row_Id_PK_JQ = "R_O_W_1_D_P_K_J_Q"; //20240518 RowID 的識別欄位名稱改為全域變數，以避免與使用者 Table 原始欄位名稱重複，引發例外錯誤

        public static string ExecuteNonQuerySqlHistoryScript = string.Empty; //執行「非查詢SQL」，逐筆寫入 SQL History
        public static string CheckExistTabResult = string.Empty;
        public static string TabBackColor = string.Empty; //Main Form Tab Color
        public static string TabActiveForeColor = string.Empty; //Main Form Tab Color
        public static string TabInactiveForeColor = string.Empty; //Main Form Tab Color
        public static bool IsTabShrinkPages = true;
        public static bool IsTabShowArrows = true;
        public static bool IsTabHoverSelect = false;
        public static bool IsTabMultiLine = false;
        public static bool IsTabBold = true;
        public static string DomainUser = WindowsIdentity.GetCurrent().Name;
        public static string OpenFileFromMDIForm = string.Empty; //由主表單觸發，要開啟指定的檔案
        public static string InfoFromMDIForm = string.Empty; //由主表單觸發，傳送特定訊息至指定的子表單
        public static string InfoFromReloadLocalization = string.Empty; //由主表單觸發，傳送特定訊息至所有已開啟的子表單
        public static string CheckFileFromMDIForm = string.Empty; //由主表單觸發，傳送特定訊息至指定的子表單
        public static string FormSchemaBrowserKey = string.Empty; //開啟 Schema Browser，記錄它的 Key
        public static string FormSqlHistoryKey = string.Empty; //開啟 SQL History，記錄它的 Key
        public static string FormCreateTableKey = string.Empty; //開啟 Create Table，記錄它的 Key
        public static string FormOptionsKey = string.Empty; //開啟 Options，記錄它的 Key
        public static bool IsContainsFocusFormOptionsKey = true; //記錄「本程式是否作用中？」
        public static string PendingExternalOpenFileName = string.Empty; //從外面呼叫，開啟指定的檔案
        public static string CancelOpenAndCloseTab = string.Empty; //開啟檔案失敗或使用者取消開啟檔案，關閉空白的 Tab
        public static string SendMessageToInfo = string.Empty;
        public static int CommitRollbackCheck = -1; //-1:未檢查；0:Rollback；1:Commit；2:取消
        public static string BookmarkStyle = string.Empty;
        public static string CsvDelimiters = string.Empty; //匯出至 CSV 的分隔符號
        public static string RequireToRestart = string.Empty;
        public static string AnUnexpectedErrorHasOccurred = string.Empty; //20250514
        public static string StackTrace = string.Empty; //20250514
        public static string PleaseTryAgain = string.Empty; //20250514
        public static string AnErrorHasOccurred = string.Empty; //20250514
        public static string LineName = string.Empty; //20250617

        public static DataTable dtAutoCompleteForAll; //for Query Editor AutoComplete，取得指定的關鍵字
        public static DataTable dtTabList; //for Query Editor，顯示 Tab List

        public static int CommitRollbackIcon = 1;

        public static Dictionary<string, string> dicBookmarkStyle = new Dictionary<string, string>();
        public static Dictionary<string, string> dicWordWrapIndentMode = new Dictionary<string, string>();
        public static Dictionary<string, string> dicRowSizing = new Dictionary<string, string>();
        public static Dictionary<string, string> dicCsvDelimiters = new Dictionary<string, string>();
        public static Dictionary<string, string> dicDirection = new Dictionary<string, string>();
        public static Dictionary<string, Dictionary<string, string>> dicAll = new Dictionary<string, Dictionary<string, string>>();

        public static string RowSize = string.Empty;
        public static string AutoDisconnect = string.Empty;
        public static bool IsPendingTransactionWarning = true;
        public static int PendingTransactionWarningIntervalMilliseconds = 5 * 60 * 1000; //5分鐘
        public static string SpecifiedSqlFile1 = string.Empty;
        public static string SpecifiedSqlFile2 = string.Empty;

        public static bool IsAutoListMembers = false;
        public static bool ShouldSavePoint = false;
        public static int ProgressInsertInto = 0;
        public static bool IsProgressCancel = false;
        public static string WordWrapIndentMode = string.Empty;
        public static int TabWidth = 4;
        public static bool IsPreviewCLOBData = false;

        public static string GlobalTemp = string.Empty; //暫存變數，判斷用！
        public static string GlobalTemp2 = string.Empty; //暫存變數，判斷用！
        public static string GlobalTemp3 = string.Empty; //暫存變數，判斷用！
        public static string GlobalTemp4 = string.Empty; //暫存變數，判斷用！
        public static string GlobalTemp5 = string.Empty; //暫存變數，判斷用！
        public static string GlobalTempDialog = string.Empty; //判斷 Dialog 視窗

        public static OracleReader OracleReader = new OracleReader();
        public static PostgreSqlReader PostgreSqlReader = new PostgreSqlReader();
        public static SqlServerReader SqlServerReader = new SqlServerReader();
        public static MySqlReader MySqlReader = new MySqlReader();

        public static string SchemaAccessibleDescription = string.Empty;

        //20250603 允許的空值樣式
        public static readonly HashSet<string> AllowedNullValueIndicators = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "<NULL>", "{NULL}", "(NULL)" };

        public static string OptionsTabName = string.Empty;
        public static string SchemaBrowserTabName = string.Empty;
        public static string SqlHistoryTabName = string.Empty;
        public static string CreateTableTabName = string.Empty;
        public static string OptionsTabName_Before = string.Empty;
        public static string SchemaBrowserTabName_Before = string.Empty;
        public static string SqlHistoryTabName_Before = string.Empty;
        public static string CreateTableTabName_Before = string.Empty;

        [DllImport("kernel32.dll", EntryPoint = "SetProcessWorkingSetSize")]
        private static extern int SetProcessWorkingSetSize(IntPtr process, int minSize, int maxSize);

        public static string GetIPAddress()
        {
            var ipAddress = string.Empty;
            var hostName = Dns.GetHostName().ToUpper();

            try
            {
                var ipHostEntry = Dns.GetHostEntry(hostName);

                //取得所有 IP 位址 (只取 IP V4 的 Address)
                ipAddress = ipHostEntry.AddressList.Where(ipaddress => ipaddress.AddressFamily == AddressFamily.InterNetwork).Aggregate(ipAddress, (current, ipaddress) => $"{current}{ipaddress};");

                //20230129 忽略 169.254 網段的 IP
                var parts = ipAddress.Split(new[] { ";" }, StringSplitOptions.RemoveEmptyEntries);

                ipAddress = string.Empty;

                for (var i = 0; i < parts.Length; i++)
                {
                    if (!parts[i].StartsWith("169.254.", StringComparison.Ordinal))
                    {
                        ipAddress += $"{parts[i]};";
                    }
                }

                ipAddress = ipAddress.TrimEnd(';');
            }
            catch (Exception ex)
            {
                ExceptionDialogService.Show(ex);
            }

            if (string.IsNullOrEmpty(ipAddress))
            {
                ipAddress = hostName;
            }

            return ipAddress;
        }

        public static string DateDiff(DateTime dateTime1, DateTime dateTime2, string minutes = "")
        {
            var ts1 = new TimeSpan(dateTime1.Ticks);
            var ts2 = new TimeSpan(dateTime2.Ticks);
            var ts = ts1.Subtract(ts2).Duration();
            var dateDiff = $"{ts.Minutes:00}:{ts.Seconds:00}.{ts.Milliseconds:000}";

            return string.IsNullOrEmpty(minutes) ? dateDiff : ts.Minutes.ToString("00");
        }

        public static bool IsNumeric(string expression)
        {
            var isNumeric = double.TryParse(expression, NumberStyles.Any, NumberFormatInfo.InvariantInfo, out _);

            return isNumeric;
        }

        public static void AddAutoCompleteData(string objectName, string objectSource)
        {
            if (dtAutoCompleteForAll == null || string.IsNullOrWhiteSpace(objectName))
            {
                return;
            }

            AddAutoCompleteDataCore(dtAutoCompleteForAll, objectName, objectSource);
        }

        public static void AddAutoCompleteDataRange(IEnumerable<string> objectNames, string objectSource)
        {
            if (dtAutoCompleteForAll == null || objectNames == null)
            {
                return;
            }

            dtAutoCompleteForAll.BeginLoadData();

            try
            {
                foreach (var objectName in objectNames)
                {
                    if (string.IsNullOrWhiteSpace(objectName))
                    {
                        continue;
                    }

                    AddAutoCompleteDataCore(dtAutoCompleteForAll, objectName, objectSource);
                }
            }
            finally
            {
                dtAutoCompleteForAll.EndLoadData();
            }
        }

        private static void AddAutoCompleteDataCore(DataTable dtTarget, string objectName, string objectSource)
        {
            var row = dtTarget.NewRow();

            row["ObjectName"] = objectName;
            row["ObjectSource"] = $"[{objectSource}]";

            dtTarget.Rows.Add(row);
        }

        public static void MouseDownDataGridExportDataToFile(C1TrueDBGrid c1Grid, int x, int y, ContextMenuStrip gridContextMenu)
        {
            var isCornerSelected = false;

            c1Grid.ContextMenuStrip = null;

            //取得滑鼠所在列的儲存格行列位置
            var row = c1Grid.RowContaining(y);
            var col = c1Grid.ColContaining(x);

            if (row == -1 && col == -1)
            {
                isCornerSelected = y <= c1Grid.Splits[0].ColumnCaptionHeight;
            }

            if (isCornerSelected) //按下 Grid's 左上角
            {
                return;
            }

            if (row == -1)
            {
                return;
            }

            if (col == -1) //使用者點到最左側，略過！
            {
                return;
            }

            var columnName = c1Grid.Splits[0].DisplayColumns[col].ToString();
            var temp = LocalizationHelper.GetLanguageString("Export All Data to File (Excel/CSV...)", "form", "QueryForm", "menugrid", "ExportAllDataToFile", "Text");

            gridContextMenu.Items.Add(temp);
            gridContextMenu.Items[0].Image = IconManager.GetImage(IconLibrary, "Export 16x16.ico");

            gridContextMenu.Items[0].Click += delegate
            {
                using (var form = new ExportToFileForm())
                {
                    var dt = c1Grid.GetDataTableSourceOrNull();

                    form.dtData = dt;
                    form.dtSchemaTable = dt;
                    form.FontName = c1Grid.Font.Name;
                    form.FontSize = c1Grid.Font.Size;
                    form.ShowDialog();
                }
            };

            c1Grid.ContextMenuStrip = gridContextMenu;

            gridContextMenu.BackColor = ColorTranslator.FromHtml("#FAFAD2"); //淺黃
            gridContextMenu.Show(c1Grid, new Point(x, y));

            c1Grid.SetActiveCell(row, col);
        }

        /// <summary>
        /// 關閉頁籤時，刪除此筆資料庫連線所儲存的暫存檔訊息
        /// </summary>
        /// <param name="backupFileName">【對應 SystemConfig 欄位：AttributeValue】備份的檔案訊息：DomainUser+MPID+年月日時分秒毫秒</param>
        public static void DeleteBackupFileInfo(string backupFileName)
        {
            TryDeleteBackupFileInfo(backupFileName);
        }

        internal static bool TryDeleteBackupFileInfo(string backupFileName)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "Backup.Delete", context: null);

            try
            {
                var domainUser = DomainUser;
                var motherPid = JasonQueryRepository.DbMotherPid;
                var backupPath = AppConfigHelper.BackupPath;

                if (string.IsNullOrWhiteSpace(domainUser) || string.IsNullOrWhiteSpace(backupPath)
                    || !Path.IsPathRooted(backupPath)
                    || !long.TryParse(motherPid, NumberStyles.None, CultureInfo.InvariantCulture, out var numericMotherPid))
                {
                    throw new InvalidOperationException("Backup cleanup scope is invalid.");
                }

                var originalFileName = backupFileName;

                backupFileName = Path.GetFileName(backupFileName);

                var prefix = $"{domainUser.Replace("\\", "@")}{Separator00A1}{motherPid}{Separator00A1}";

                //Accept only the established user/profile/timestamp backup identity.
                if (string.IsNullOrEmpty(backupFileName) || !backupFileName.StartsWith(prefix, StringComparison.Ordinal)
                    || backupFileName.Length != prefix.Length + 17
                    || backupFileName.Skip(prefix.Length).Any(character => character < '0' || character > '9')
                    || backupFileName.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                {
                    throw new InvalidOperationException("Backup cleanup identity is invalid.");
                }

                var fileName = Path.Combine(backupPath, backupFileName);

                //The compatibility caller may supply the full backup path, not an unrelated path.
                if (!string.Equals(originalFileName, backupFileName, StringComparison.Ordinal)
                    && (!Path.IsPathRooted(originalFileName)
                        || !string.Equals(Path.GetFullPath(originalFileName), Path.GetFullPath(fileName), StringComparison.OrdinalIgnoreCase)))
                {
                    throw new InvalidOperationException("Backup cleanup path does not match its identity.");
                }

                var sbSql = new StringBuilder();

                sbSql.AppendLine("DELETE FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{domainUser.Replace("'", "''")}' COLLATE BINARY");
                sbSql.AppendLine($"   AND MPID = {numericMotherPid.ToString(CultureInfo.InvariantCulture)}");
                sbSql.AppendLine("   AND AttributeKey = 'BackupFilename' COLLATE BINARY");
                sbSql.Append($"   AND AttributeValue = '{backupFileName.Replace("'", "''")}' COLLATE BINARY");

                //Zero affected rows is a successful, exact metadata cleanup.
                using (TraceLogger.Time("Performance.UI", "Backup.Delete.WriteMetadata", context: null))
                {
                    JasonQueryRepository.WriteBackupMetadataOrThrow(sbSql.ToString());
                }

                using (TraceLogger.Time("Performance.UI", "Backup.Delete.File", context: null))
                {
                    //Delete is a no-op when the file is absent; do not hide an access failure behind File.Exists.
                    File.Delete(fileName);
                }

                return true;
            }
            catch (Exception ex)
            {
                TraceLogger.LogError("Backup.Delete.Failed", ex);
                return false;
            }
        }

        public static string DateTimeNowfff()
        {
            return $"{DateTime.Now:yyyy/MM/dd HH:mm:ss.fff}";
        }

        public static string DateTimeNow()
        {
            return $"{DateTime.Now:yyyy/MM/dd HH:mm:ss}";
        }

        public static string DateTimeNowWithDateFormat()
        {
            return DateTime.Now.ToString($"{MyLibrary.DateFormat} HH:mm:ss");
        }

        public static void ClearMemory()
        {
            long memoryUsed = Process.GetCurrentProcess().PrivateMemorySize64;
            double memoryUsedMB = memoryUsed / (1024.0 * 1024.0); //轉換為 MB
            const double memoryThresholdMB = 200.0; //記憶體閾值，當使用量超過此值時進行回收

            //檢查是否超過閾值
            if (memoryUsedMB > memoryThresholdMB)
            {
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, true, true);
                GC.WaitForPendingFinalizers();
                GC.Collect();
            }

            if (Environment.OSVersion.Platform == PlatformID.Win32NT)
            {
                SetProcessWorkingSetSize(Process.GetCurrentProcess().Handle, -1, -1);
            }
        }
    }
}
