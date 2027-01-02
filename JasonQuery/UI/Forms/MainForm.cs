using IconLibrary;
using JasonLibrary.Core;
using JasonLibrary.Core.Events;
using JasonLibrary.Core.Text.Formatting;
using JasonLibrary.Core.Update;
using JasonQuery.Core.Config;
using JasonQuery.Core.Data;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Core.QueryEngine.Editor.Editing;
using JasonQuery.Core.SchemaExplorer.Selection;
using JasonQuery.Core.SystemInfo;
using JasonQuery.Core.Text;
using JasonQuery.Database.Internal.Repositories;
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
using System.Reflection;
using System.Text;
using System.Threading;
using System.Windows.Forms;
using TabPage = Crownwood.Magic.Controls.TabPage;

//快速提示(關鍵字)
//LoadConnectionForm 關鍵字如右「檢查是否有暫存檔案需要開啟(還原)」

namespace JasonQuery.UI.Forms
{
    public partial class MainForm : Form
    {
        private QueryForm _queryForm;
        private QueryForm _schemaBrowserSqlEditor;
        private SchemaBrowserForm _schemaBrowserForm;
        private SqlHistoryForm _sqlHistoryForm;
        private OptionsForm _optionsForm;
        private ContextMenuStrip _cMenu = new ContextMenuStrip();
        private readonly ToolTip _toolTip1;
        private readonly System.Windows.Forms.Timer _tabTooltipTimer;
        private TabPage _hoveredTooltipPage;
        private string _tabToolTip = string.Empty;
        private bool _tabTooltipShown;
        private QueryForm _pendingFileWatchQuery;
        private bool _wasMainFormFocused = true;
        private bool _isFileWatchCheckInProgress;
        private bool _deferFileOpeningPaint;
        private QueryForm.OpeningSettingsSnapshot _queryEditorOpeningSettings;
        private bool _isClosingTabPages;
        private QueryEditorCloseVisualScope _queryEditorCloseVisualScope;
        private FileOpeningRedrawScope _fileOpeningRedrawScope;
        private OptionsCloseVisualScope _optionsCloseVisualScope;
        private bool _isClosingApplication;
        private HashSet<string> _MenuItems;
        private string _languageText = string.Empty;
        private bool _isMenuEnable = true;
        private bool _isFormLoadFinished = false; //表單是否載入完畢 (避免觸發事件)
        private bool _mainFormLocationSettingsInitialized;
        private string _mainFormLocationDomainUser;
        private int? _savedMainFormLocationX;
        private int? _savedMainFormLocationY;
        private int _changeFormSizeManually;
        private int _connectionFormChangeLocalization = -1;
        private readonly Queue<string> _mruList = new Queue<string>();
        private List<string> _lstGridHeader = new List<string>();
        private int _mouseMove = -1;
        private DataTable _dtDatabase;
        private DateTime? _pendingTransactionWarningStartTime;
        private DateTime? _pendingTransactionWarningNextTime; //按下 OK 後，間隔 5 分鐘後再跳一次提示訊息，避免使用者忘記 Commit 或 Rollback
        private string _pendingTransactionMessage = string.Empty;
        private static HashSet<string> SpecialTabName; //Rename validation only; not form identity.
        private const string SqlHistoryAutoDeleteSettingName = "AutoDeleteSqlHistory";
        private const string SqlHistoryRetentionDaysSettingName = "SqlHistoryRetentionDays";
        private const int DefaultSqlHistoryRetentionDays = 30;
        private static readonly int[] SqlHistoryRetentionDaysOptions = { 30, 60, 90, 180, 365 };
        private readonly HashSet<int> _sqlHistoryAutoCleanupAttemptedMpids = new HashSet<int>();

        private enum UpdateCheckScheduleOperation
        {
            Query,
            MarkCompleted
        }

        //20250602 簡化資料庫判斷方式
        private DataSourceType _currentSourceType;
        private bool _hasLogicalWorkspaceConnection;
        private bool IsOracle => _currentSourceType == DataSourceType.Oracle;
        private bool IsPostgreSql => _currentSourceType == DataSourceType.PostgreSql;
        private bool IsSqlServer => _currentSourceType == DataSourceType.SqlServer;
        private bool IsMySql => _currentSourceType == DataSourceType.MySql;

        public MainForm()
        {
            InitializeComponent();

            _toolTip1 = new ToolTip(components);
            _toolTip1.ForeColor = Color.Blue;
            _toolTip1.BackColor = Color.Gray;
            _toolTip1.UseAnimation = true;
            _toolTip1.AutoPopDelay = 3600;
            _toolTip1.InitialDelay = 1000;
            _tabTooltipTimer = new System.Windows.Forms.Timer(components);
            _tabTooltipTimer.Tick += ShowPendingTabTooltip;

            tabControl1.MouseLeave += tabControl1_MouseLeave;
            tabControl1.HandleDestroyed += (sender, e) => ClearTabTooltip();
            tabControl1.VisibleChanged += (sender, e) =>
            {
                if (!tabControl1.Visible)
                {
                    ClearTabTooltip();
                }
            };

            Deactivate += (sender, e) => ClearTabTooltip();

            mnuRecentFiles.DropDownOpening += (sender, e) => LoadRecentList();

            InitializeSharedAutoReplace();
            InitializeSharedSqlNavigator();
            InitializeSharedLeftPanelHost();
            InitializeSharedTabList();
            InitializeSharedWorkspaceShortcuts();

            Shown += (sender, e) => CompleteSharedSchemaExplorerStartup();
        }

        private void InitializePendingTransactionStatus()
        {
            _pendingTransactionMessage = LocalizationHelper.GetLanguageString("Not yet committed or rolled back!", "form", GetType().Name, "msg", "CommitPrompt", "Text");
            SetPendingTransactionStatus(AppConfigHelper.IsNotCommitYet); //20260704 此處的簽名帶入 AppConfigHelper.IsNotCommitYet，切換語系時才不會誤判！
        }

        private PendingTransactionReminderState GetPendingTransactionReminderState()
        {
            return new PendingTransactionReminderState
            {
                IsPending = AppConfigHelper.IsNotCommitYet,
                PendingSince = _pendingTransactionWarningStartTime,
                NextWarningTime = _pendingTransactionWarningNextTime
            };
        }

        private void ApplyPendingTransactionReminderState(PendingTransactionReminderState state)
        {
            if (state == null)
            {
                state = new PendingTransactionReminderState();
            }

            AppConfigHelper.IsNotCommitYet = state.IsPending;
            _pendingTransactionWarningStartTime = state.PendingSince;
            _pendingTransactionWarningNextTime = state.NextWarningTime;
        }

        private void SetPendingTransactionStatus(bool isPending)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                tmrPendingTransactionIdleCheck.Enabled = false;
                return;
            }

            var state = PendingTransactionReminderPolicy.SetPending
                        (
                            GetPendingTransactionReminderState(),
                            isPending,
                            DateTime.Now,
                            MyGlobal.PendingTransactionWarningIntervalMilliseconds
                        );

            ApplyPendingTransactionReminderState(state);

            spNotCommitYet.Visible = state.IsPending;
            lblNotCommitYet.Visible = state.IsPending;
            lblNotCommitYetTime.Visible = state.IsPending;

            if (state.IsPending)
            {
                lblNotCommitYet.Text = _pendingTransactionMessage;
                UpdatePendingTransactionElapsedTime();

                tmrPendingTransactionIdleCheck.Interval = 1000;
                tmrPendingTransactionIdleCheck.Enabled = true;
            }
            else
            {
                lblNotCommitYet.Text = string.Empty;
                lblNotCommitYetTime.Text = string.Empty;
                tmrPendingTransactionIdleCheck.Enabled = false;
            }
        }

        private void UpdatePendingTransactionElapsedTime()
        {
            var state = GetPendingTransactionReminderState();

            if (!state.IsPending || !state.PendingSince.HasValue)
            {
                lblNotCommitYetTime.Text = string.Empty;
                return;
            }

            var elapsed = PendingTransactionReminderPolicy.GetElapsed(state, DateTime.Now);

            lblNotCommitYetTime.Text = elapsed.TotalHours >= 1 ? elapsed.ToString(@"hh\:mm\:ss") : elapsed.ToString(@"mm\:ss");
        }

        private void MainForm_Load(object sender, EventArgs e)
        {
            try
            {
                lblPrompt4NewConnection.ForeColor = Color.FromArgb(192, 0, 0);

                var dbFilePath = Path.Combine(Application.StartupPath, "JasonQuery.db");
                var wasDatabaseMissingAtStartup = !File.Exists(dbFilePath); //啟動時 JasonQuery.db 是否不存在；僅用於決定第一次主畫面的起始位置

                var noneExistFileList = string.Empty;

                using (TraceLogger.Time("Check that all necessary dll files exist"))
                {
                    noneExistFileList = CheckFileExists();
                }

                var beVerb = " is";

                if (!string.IsNullOrEmpty(noneExistFileList))
                {
                    if ((noneExistFileList.Length - noneExistFileList.Replace("\r\n", string.Empty).Length) == 2)
                    {
                        beVerb = "s are"; //如果有換行符號，就表示有多個 dll 檔案找不到
                    }

                    _languageText = $"The program can't start because the following file{beVerb} missing from your computer.\r\n\r\nTry reinstalling the program to fix this problem.";
                    MessageBox.Show($"{_languageText}\r\n\r\n{noneExistFileList}", @"JasonQuery - System Error", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    Environment.Exit(Environment.ExitCode);
                }

                using (TraceLogger.Time("Load IconLibrary.dll"))
                {
                    //20250413 載入 IconLibrary
                    string dllPath = Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "IconLibrary.dll");

                    MyGlobal.IconLibrary = Assembly.LoadFrom(dllPath);
                }

                //新增語系時，此處要維護
                LocalizationHelper.LocalizationList = "English;english.xml`Chinese (Traditional) - 中文繁體;chinese-cht.xml`Chinese (Simplified) - 中文简体;chinese-chs.xml";
                LocalizationHelper.InitializeLocalizationMap(); //20260904 初始化語系 Map
                JasonQueryRepository.DbFileName = dbFilePath;
                JasonQueryRepository.DbConnectionString = $"Data Source={JasonQueryRepository.DbFileName};Version=3;New=False;Compress=True;";

                var versionInfo = FileVersionInfo.GetVersionInfo(Process.GetCurrentProcess().MainModule?.FileName);

                //20240807 針對測試版本，MAJOR.MINOR.RELEASE.REVISION，使用第 3 個 RELEASE 版號，做為「測試版本的識別碼」
                AppConfigHelper.LocalVersion = versionInfo.FileVersion.Replace(".0.0", string.Empty).Replace(".0", string.Empty);

                var version = !MyLibrary.ShowVersion ? string.Empty : $" {AppConfigHelper.LocalVersion}";

                //尚未登入前，標題列顯示的內容
                Text = $"{Tag}{version}";

                AppConfigHelper.MessageBoxCaption = MessageBoxCaptionBuilder.Build
                (
                    $"{Tag} {AppConfigHelper.LocalVersion}",
                    WindowsVersionInfoProvider.Current.ShortName
                );

                InitializeDatabaseSecurity(dbFilePath);

                using (TraceLogger.Time("Load Global Setting"))
                {
                    LoadGlobalSetting();
                }

                if (AppConfigHelper.IsMainFormMaximized)
                {
                    WindowState = FormWindowState.Maximized;
                }
                else
                {
                    if (wasDatabaseMissingAtStartup)
                    {
                        Location = (Point)new Size(400, 150);
                    }
                    else
                    {
                        Location = (Point)new Size(AppConfigHelper.MainFormLocationX, AppConfigHelper.MainFormLocationY);
                    }

                    WindowState = FormWindowState.Normal;
                    ClientSize = new Size(AppConfigHelper.MainFormWidth - 16, AppConfigHelper.MainFormHeight - 38);
                }

                using (TraceLogger.Time("Load Localization XML file"))
                {
                    LocalizationHelper.LoadLocalizationXML();
                }

                using (TraceLogger.Time("Apply Localization"))
                {
                    ApplyLocalization();
                }

                #region 判斷是否要檢查新版本
                if (MyLibrary.CheckForUpdate)
                {
                    var isNeedToCheckUpdate = MyLibrary.CheckForUpdateValue == 0 || VerifyCheckForUpdate(UpdateCheckScheduleOperation.Query);

                    if (isNeedToCheckUpdate)
                    {
                        using (var form = new UpdateForm())
                        {
                            form.RunStartupCheck();

                            if (form.UpdateCheckCompletedSuccessfully)
                            {
                                VerifyCheckForUpdate(UpdateCheckScheduleOperation.MarkCompleted);
                            }
                        }
                    }
                }
                #endregion

                lblDomainUser.Text = System.Security.Principal.WindowsIdentity.GetCurrent().Name;

                if (MyLibrary.ShowIP)
                {
                    btnIP.Text = MyGlobal.GetIPAddress();
                }
                else
                {
                    btnIP.Visible = false;
                    spDomainUser.Visible = false;
                }

                using (TraceLogger.Time("Enable Close Tab Menu"))
                {
                    EnableCloseTabMenu(false);
                }

                if (!LoadConnectionForm())
                {
                    return;
                }

                AppConfigHelper.MessageBoxCaption = MessageBoxCaptionBuilder.Build
                (
                    $"{Tag} {AppConfigHelper.LocalVersion}",
                    DatabaseSqlExecutor.DatabaseVersionDisplayText,
                    WindowsVersionInfoProvider.Current.ShortName
                );

                AppConfigHelper.MainFormLeft = Left;
                AppConfigHelper.MainFormTop = Top;

                _isFormLoadFinished = true;

                using (TraceLogger.Time("Update Tab List"))
                {
                    UpdateTabList();
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void ApplyLocalization()
        {
            MessageBoxManager.Unregister();

            _languageText = LocalizationHelper.GetLanguageString("&OK", "Global", "Global", "messagebox", "OK", "Text");
            MessageBoxManager.OK = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("&Cancel", "Global", "Global", "messagebox", "Cancel", "Text");
            MessageBoxManager.Cancel = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("&Abort", "Global", "Global", "messagebox", "Abort", "Text");
            MessageBoxManager.Abort = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("&Retry", "Global", "Global", "messagebox", "Retry", "Text");
            MessageBoxManager.Retry = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("&Ignore", "Global", "Global", "messagebox", "Ignore", "Text");
            MessageBoxManager.Ignore = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("&Yes", "Global", "Global", "messagebox", "Yes", "Text");
            MessageBoxManager.Yes = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("&No", "Global", "Global", "messagebox", "No", "Text");
            MessageBoxManager.No = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("&Make New Folder", "Global", "Global", "messagebox", "MakeNewFolder", "Text");
            MessageBoxManager.CreateNewFolder = _languageText;
            _languageText = LocalizationHelper.GetLanguageString("Browse For Folder", "Global", "Global", "messagebox", "FolderBrowserDialogTitle", "Text");
            MessageBoxManager.FolderBrowserDialogTitle = _languageText;
            MessageBoxManager.Register();

            ApplySharedSchemaExplorerLocalization();
            ApplySharedAutoReplaceLocalization();
            ApplySharedAutoReplaceVisualParity();
            ApplySharedTabListLocalization();
            ApplySharedTabListVisualParity();
            ApplySharedSqlNavigatorLocalization();
            ApplySharedSqlNavigatorVisualParity();
            ApplySharedLeftPanelTabAppearance();

            var myItems = GetItems(mnuMainForm);

            var Check3DotText = new HashSet<string>
            {
                "mnuNewConnection", "mnuOptions", "mnuSchemaBrowser", "mnuSqlHistory", "mnuFileSplitter", "mnuWelcome", "mnuCheckForUpdatesManually", "mnuUpdateNow", "mnuReleaseNotes", "mnuReportBugs", "mnuAbout"
            };

            foreach (var item in myItems)
            {
                var name = item.Name;

                if (_MenuItems != null && _MenuItems.Contains(name)) //後面要自動加上 ... 的功能表項目
                {
                    item.Enabled = _isMenuEnable;
                }
                else
                {
                    if (name == "mnuOpenMethod")
                    {
                        item.Enabled = false; //20240206 有時會碰到 mnuOpenMethod 莫名變成 Enabled = true，故強制切換為 false
                    }
                    else
                    {
                        if (name != "mnuMyFavorite" && name != "mnuRecentFiles") //20250831 忽略這兩個選單
                        {
                            item.Enabled = !_isMenuEnable;
                        }
                    }
                }

                var text = LocalizationHelper.GetLanguageString(item.Text, "form", GetType().Name, "menu", name, "Text");
                var points = Check3DotText.Contains(name) ? "..." : string.Empty;

                item.Text = $"{text}{points}";
                item.ToolTipText = LocalizationHelper.GetLanguageString(item.ToolTipText, "form", GetType().Name, "menu", name, "ToolTipText");
                item.ShortcutKeyDisplayString = LocalizationHelper.GetLanguageString(item.ShortcutKeyDisplayString, "form", GetType().Name, "menu", name, "ShortcutKeyDisplayString");

                var textTrimEnd = item.Text.TrimEnd('.', '…');

                switch (name)
                {
                    case "mnuCreateTable":
                        {
                            switch (_currentSourceType)
                            {
                                case DataSourceType.Oracle: //20240408
                                    {
                                        item.Enabled = true;
                                        break;
                                    }
                                default:
                                    {
                                        item.Enabled = false;
                                        break;
                                    }
                            }

                            MyGlobal.CreateTableTabName = textTrimEnd;
                            break;
                        }
                    case "mnuImportTableData":
                        {
                            switch (_currentSourceType)
                            {
                                case DataSourceType.Oracle: //未完成
                                    {
                                        item.Enabled = false;
                                        break;
                                    }
                                default:
                                    {
                                        item.Enabled = false;
                                        break;
                                    }
                            }

                            break;
                        }
                    case "mnuOptions":
                        {
                            MyGlobal.OptionsTabName = textTrimEnd;
                            break;
                        }
                    case "mnuSchemaBrowser":
                        {
                            MyGlobal.SchemaBrowserTabName = textTrimEnd;
                            break;
                        }
                    case "mnuSqlHistory":
                        {
                            MyGlobal.SqlHistoryTabName = textTrimEnd;
                            break;
                        }
                    default:
                        {
                            break;
                        }
                }
            }

            MyGlobal.dicWordWrapIndentMode = new Dictionary<string, string>();

            _languageText = LocalizationHelper.GetLanguageString("Fixed", "form", "OptionsForm", "dropdownlist", "IndentMode_Fixed", "Text");
            MyGlobal.dicWordWrapIndentMode.Add("Fixed", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Same", "form", "OptionsForm", "dropdownlist", "IndentMode_Same", "Text");
            MyGlobal.dicWordWrapIndentMode.Add("Same", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Indent", "form", "OptionsForm", "dropdownlist", "IndentMode_Indent", "Text");
            MyGlobal.dicWordWrapIndentMode.Add("Indent", _languageText);

            MyGlobal.dicDirection = new Dictionary<string, string>();

            _languageText = LocalizationHelper.GetLanguageString("Down", "form", "OptionsForm", "dropdownlist", "Down", "Text");
            MyGlobal.dicDirection.Add("Down", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Right", "form", "OptionsForm", "dropdownlist", "Right", "Text");
            MyGlobal.dicDirection.Add("Right", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Up", "form", "OptionsForm", "dropdownlist", "Up", "Text");
            MyGlobal.dicDirection.Add("Up", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Left", "form", "OptionsForm", "dropdownlist", "Left", "Text");
            MyGlobal.dicDirection.Add("Left", _languageText);

            MyGlobal.dicRowSizing = new Dictionary<string, string>();

            _languageText = LocalizationHelper.GetLanguageString("All Rows", "form", "OptionsForm", "dropdownlist", "RowHeightResizing_AllRows", "Text");
            MyGlobal.dicRowSizing.Add("AllRows", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Individual Rows", "form", "OptionsForm", "dropdownlist", "RowHeightResizing_IndividualRows", "Text");
            MyGlobal.dicRowSizing.Add("IndividualRows", _languageText);

            MyGlobal.dicBookmarkStyle = new Dictionary<string, string>();

            _languageText = LocalizationHelper.GetLanguageString("Arrow", "form", "OptionsForm", "dropdownlist", "BookmarkStyle_Arrow", "Text");
            MyGlobal.dicBookmarkStyle.Add("Arrow", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Circle", "form", "OptionsForm", "dropdownlist", "BookmarkStyle_Circle", "Text");
            MyGlobal.dicBookmarkStyle.Add("Circle", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("RoundRect", "form", "OptionsForm", "dropdownlist", "BookmarkStyle_RoundRect", "Text");
            MyGlobal.dicBookmarkStyle.Add("RoundRect", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("ShortArrow", "form", "OptionsForm", "dropdownlist", "BookmarkStyle_ShortArrow", "Text");
            MyGlobal.dicBookmarkStyle.Add("ShortArrow", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("SmallRect", "form", "OptionsForm", "dropdownlist", "BookmarkStyle_SmallRect", "Text");
            MyGlobal.dicBookmarkStyle.Add("SmallRect", _languageText);

            MyGlobal.dicCsvDelimiters = new Dictionary<string, string>();

            _languageText = LocalizationHelper.GetLanguageString("Tab", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Tab", "Text");
            MyGlobal.dicCsvDelimiters.Add("Tab", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Semicolon", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Semicolon", "Text");
            MyGlobal.dicCsvDelimiters.Add("Semicolon", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Comma", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Comma", "Text");
            MyGlobal.dicCsvDelimiters.Add("Comma", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Space", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Space", "Text");
            MyGlobal.dicCsvDelimiters.Add("Space", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Colon", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Colon", "Text");
            MyGlobal.dicCsvDelimiters.Add("Colon", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Slash", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Slash", "Text");
            MyGlobal.dicCsvDelimiters.Add("Slash", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Backslash", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Backslash", "Text");
            MyGlobal.dicCsvDelimiters.Add("Backslash", _languageText);
            _languageText = LocalizationHelper.GetLanguageString("Pipe", "form", "ExportToFileForm", "dropdownlist", "Delimiters_Pipe", "Text");
            MyGlobal.dicCsvDelimiters.Add("Pipe", _languageText);

            _lstGridHeader = new List<string>();

            _languageText = LocalizationHelper.GetLanguageString("Close", "form", GetType().Name, "menu", "Close", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Close all windows", "form", GetType().Name, "menu", "CloseAll", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Close all windows except for this one", "form", GetType().Name, "menu", "CloseAllButThis", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Close all windows on the left", "form", GetType().Name, "menu", "CloseAllLeft", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Close all windows on the right", "form", GetType().Name, "menu", "CloseAllRight", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Close all saved file(s)", "form", GetType().Name, "menu", "CloseAllSavedFiles", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Close all unsaved file(s)", "form", GetType().Name, "menu", "CloseAllUnsavedFiles", "Text");
            _lstGridHeader.Add(_languageText);
            _lstGridHeader.Add("-");
            _languageText = LocalizationHelper.GetLanguageString("RenameTab", "form", GetType().Name, "menu", "RenameTab", "Text");
            _lstGridHeader.Add(_languageText);
            _lstGridHeader.Add("-");
            _languageText = LocalizationHelper.GetLanguageString("&New SQL Editor", "form", GetType().Name, "menu", "NewSQLEditor", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("&Open File(s)", "form", GetType().Name, "menu", "OpenFiles", "Text");
            _lstGridHeader.Add(_languageText);
            _lstGridHeader.Add("-");
            _languageText = LocalizationHelper.GetLanguageString("Add to \"My Favorite\"", "form", GetType().Name, "menu", "AddToMyFavorite", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Remove from \"My Favorite\"", "form", GetType().Name, "menu", "RemoveFromMyFavorite", "Text");
            _lstGridHeader.Add(_languageText);
            _lstGridHeader.Add("-");
            _languageText = LocalizationHelper.GetLanguageString("Open Containing Folder in Explorer", "form", GetType().Name, "menu", "OpenFolder", "Text");
            _lstGridHeader.Add(_languageText);
            _lstGridHeader.Add("-");
            _languageText = LocalizationHelper.GetLanguageString("Copy Full File Path to Clipboard", "form", GetType().Name, "menu", "CopyFullFilePath", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Copy File Name to Clipboard", "form", GetType().Name, "menu", "CopyFileName", "Text");
            _lstGridHeader.Add(_languageText);
            _languageText = LocalizationHelper.GetLanguageString("Copy Current Dir. Path to Clipboard", "form", GetType().Name, "menu", "CopyCurrentPath", "Text");
            _lstGridHeader.Add(_languageText);

            //20240222 將 ContextMenu 改為 ContextMenuStrip
            _cMenu = new ContextMenuStrip();

            _cMenu.Items.Add(_lstGridHeader[MapColumn.Close]);

            _cMenu.Items[MapColumn.Close].Click += delegate
            {
                CloseIt(null, null);
            };

            _cMenu.Items[MapColumn.Close].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Close 16x16.ico");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CloseAll]);

            _cMenu.Items[MapColumn.CloseAll].Click += delegate
            {
                CloseTabPages(tabControl1.TabPages.Cast<TabPage>().ToArray());
            };

            _cMenu.Items[MapColumn.CloseAll].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Close All 16x16.ico");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CloseAllButThis]);

            _cMenu.Items[MapColumn.CloseAllButThis].Click += delegate
            {
                CloseRelativeTabs(true, true);
            };

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CloseAllLeft]);

            _cMenu.Items[MapColumn.CloseAllLeft].Click += delegate
            {
                CloseRelativeTabs(true, false);
            };

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CloseAllRight]);

            _cMenu.Items[MapColumn.CloseAllRight].Click += delegate
            {
                CloseRelativeTabs(false, true);
            };

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CloseAllSavedFiles]);

            _cMenu.Items[MapColumn.CloseAllSavedFiles].Click += delegate
            {
                CloseTabPages
                (
                    tabControl1.TabPages.Cast<TabPage>()
                                        .Where(tabPage => tabPage.Control is QueryForm query && !query.IsEditorDirty)
                                        .ToArray()
                );
            };

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CloseAllUnsavedFiles]);

            _cMenu.Items[MapColumn.CloseAllUnsavedFiles].Click += delegate
            {
                CloseTabPages
                (
                    tabControl1.TabPages.Cast<TabPage>()
                                        .Where(tabPage => tabPage.Control is QueryForm query && query.IsEditorDirty)
                                        .ToArray()
                );
            };

            _cMenu.Items.Add("-");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.RenameTab]);

            _cMenu.Items[MapColumn.RenameTab].Click += delegate
            {
                var tabPage = tabControl1.SelectedTab;

                if (!(tabPage?.Control is QueryForm query) || !query.CanRenameEditorTab)
                {
                    return;
                }

                var tabIdentity = tabPage.AccessibleDescription;

                using (var form = new RenameTabDialog())
                {
                    form.Location = new Point(Cursor.Position.X - 30, Cursor.Position.Y - 72);
                    form.TabTitle = query.EditorTabDisplayName;
                    form.IsNameAllowed = name => SpecialTabName == null || !SpecialTabName.Contains(name);

                    if (form.ShowDialog(this) != DialogResult.OK
                        || !ReferenceEquals(tabControl1.SelectedTab, tabPage)
                        || !ReferenceEquals(tabPage.Control, query)
                        || !string.Equals(tabIdentity, query.AccessibleDescription, StringComparison.Ordinal))
                    {
                        return;
                    }

                    query.TryRenameEditorTab(form.RenamedTabTitle);
                }
            };

            _cMenu.Items[MapColumn.RenameTab].Image = IconManager.GetImage(MyGlobal.IconLibrary, "RenameTab 16x16.ico"); //20241221

            _cMenu.Items.Add("-");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.NewSqlEditor]);

            _cMenu.Items[MapColumn.NewSqlEditor].Click += delegate
            {
                CreateNewTab("Query", CheckTabNameExist()); //Tab頁籤的右鍵選單
            };

            _cMenu.Items[MapColumn.NewSqlEditor].Image = IconManager.GetImage(MyGlobal.IconLibrary, "New File 16x16.ico");
            ((ToolStripMenuItem)_cMenu.Items[MapColumn.NewSqlEditor]).ShortcutKeys = Keys.Control | Keys.N;

            _cMenu.Items.Add(_lstGridHeader[MapColumn.OpenFile]);

            _cMenu.Items[MapColumn.OpenFile].Click += delegate
            {
                OpenFile();
            };

            _cMenu.Items[MapColumn.OpenFile].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Open 16x16.ico");
            ((ToolStripMenuItem)_cMenu.Items[MapColumn.OpenFile]).ShortcutKeys = Keys.Control | Keys.O;

            _cMenu.Items.Add("-");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.AddToMyFavorite]);

            _cMenu.Items[MapColumn.AddToMyFavorite].Click += delegate
            {
                AddToMyFavoriteFiles(_cMenu.Items[MapColumn.AddToMyFavorite], null);
            };

            _cMenu.Items[MapColumn.AddToMyFavorite].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Add 16x16.ico");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.RemoveFromMyFavorite]);

            _cMenu.Items[MapColumn.RemoveFromMyFavorite].Click += delegate
            {
                RemoveFromMyFavoriteFiles(_cMenu.Items[MapColumn.RemoveFromMyFavorite], null);
            };

            _cMenu.Items[MapColumn.RemoveFromMyFavorite].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Remove 16x16.ico");

            _cMenu.Items.Add("-");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.OpenFolder]);

            _cMenu.Items[MapColumn.OpenFolder].Click += delegate
            {
                OpenFolder(_cMenu.Items[MapColumn.OpenFolder], null);
            };

            _cMenu.Items[MapColumn.OpenFolder].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Open Path 16x16.ico");

            _cMenu.Items.Add("-");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CopyFullFilePath]);

            _cMenu.Items[MapColumn.CopyFullFilePath].Click += delegate
            {
                CopyFullFilePath(_cMenu.Items[MapColumn.CopyFullFilePath], null);
            };

            _cMenu.Items[MapColumn.CopyFullFilePath].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Paste 16x16.ico");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CopyFileName]);

            _cMenu.Items[MapColumn.CopyFileName].Click += delegate
            {
                CopyFileName(_cMenu.Items[MapColumn.CopyFileName], null);
            };

            _cMenu.Items[MapColumn.CopyFileName].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Paste Filename 16x16.ico");

            _cMenu.Items.Add(_lstGridHeader[MapColumn.CopyCurrentPath]);

            _cMenu.Items[MapColumn.CopyCurrentPath].Click += delegate
            {
                CopyCurrentPath(_cMenu.Items[MapColumn.CopyCurrentPath], null);
            };

            _cMenu.Items[MapColumn.CopyCurrentPath].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Paste Path 16x16.ico");

            if (string.IsNullOrEmpty(MyGlobal.TabBackColor))
            {
                //20250413 提示使用者
                lblPrompt4NewConnection.Text = LocalizationHelper.GetLanguageString("You can create or select database connection from [File] > [New Connection]!", "form", GetType().Name, "object", "lblPrompt4NewConnection", "Text");

                return;
            }

            tabControl1.BackColor = ColorTranslator.FromHtml(MyGlobal.TabBackColor);
            tabControl1.ForeColor = ColorTranslator.FromHtml(MyGlobal.TabActiveForeColor);
            tabControl1.TextInactiveColor = ColorTranslator.FromHtml(MyGlobal.TabInactiveForeColor);
            tabControl1.ShrinkPagesToFit = MyGlobal.IsTabShrinkPages;
            tabControl1.ShowArrows = MyGlobal.IsTabShowArrows;
            tabControl1.HoverSelect = MyGlobal.IsTabHoverSelect;
            tabControl1.Multiline = MyGlobal.IsTabMultiLine;
            tabControl1.ShowClose = !mnuNewConnection.Enabled;

            tabControl1.Style = MyLibrary.TabStyle == "IDE" ? Crownwood.Magic.Common.VisualStyle.IDE : Crownwood.Magic.Common.VisualStyle.Plain;

            switch (MyLibrary.TabAppearance)
            {
                case "MultiDocument":
                    {
                        tabControl1.Appearance = Crownwood.Magic.Controls.TabControl.VisualAppearance.MultiDocument;
                        break;
                    }
                case "MultiForm":
                    {
                        tabControl1.Appearance = Crownwood.Magic.Controls.TabControl.VisualAppearance.MultiForm;
                        break;
                    }
                default:
                    {
                        tabControl1.Appearance = Crownwood.Magic.Controls.TabControl.VisualAppearance.MultiBox;
                        break;
                    }
            }

            tabControl1.PositionTop = true;
            tabControl1.BoldSelectedPage = true;
            tabControl1.BorderStyle = BorderStyle.None;

            //20220802
            if (IsPostgreSql)
            {
                btnAutoRollbackOnErrorOn.Text = LocalizationHelper.GetLanguageString("Auto Rollback on error", "form", GetType().Name, "object", "btnAutoRollbackOnError", "Text");
                btnAutoRollbackOnErrorOff.Text = LocalizationHelper.GetLanguageString("Auto Rollback on error", "form", GetType().Name, "object", "btnAutoRollbackOnError", "Text");

                if (DatabaseSqlExecutor.UseAutoRollback)
                {
                    btnAutoRollbackOnErrorOn.Visible = true;
                }
                else
                {
                    btnAutoRollbackOnErrorOff.Visible = true;
                }

                spAutoRollbackOnError.Visible = true;
            }

            lblAutoCommit.Text = LocalizationHelper.GetLanguageString("Auto Commit is off", "form", GetType().Name, "object", "lblAutoCommit", "Text");

            //20240314 變更提示
            switch (LocalizationHelper.LocalizationCode)
            {
                case "zh-TW":
                case "zh-CN":
                    {
                        mnuReleaseNotes.ToolTipText = LocalizationHelper.GetLanguageString("Use default browser to open the \"releasenotes.html\"", "form", GetType().Name, "menu", "mnuReleaseNotes", "ToolTipText").Replace("releasenotes.html", "releasenotes_cht.html");
                        break;
                    }
            }

            #region 20240507 把這段從 Form_Load 移到此處，每次切換語系時，才會重新載入
            //新增語系時，此處要維護
            switch (LocalizationHelper.Localization)
            {
                case "Chinese (Traditional) - 中文繁體":
                    {
                        _languageText = "zh-TW";
                        break;
                    }
                case "Chinese (Simplified) - 中文简体":
                    {
                        _languageText = "zh-CN";
                        break;
                    }
                default: //English
                    {
                        _languageText = "en-US";
                        break;
                    }
            }

            LocalizationHelper.LocalizationCode = _languageText;

            var cultureInfo = new CultureInfo(_languageText)
            {
                DateTimeFormat =
                {
                    ShortDatePattern = MyLibrary.DateFormat,
                    ShortTimePattern = "HH:mm:ss",
                    LongDatePattern = MyLibrary.DateFormat,
                    LongTimePattern = "HH:mm:ss"
                }
            };

            Thread.CurrentThread.CurrentCulture = cultureInfo;
            Thread.CurrentThread.CurrentUICulture = cultureInfo;
            #endregion

            SetSpecialTabName();
            InitializePendingTransactionStatus();
        }

        private void SetSpecialTabName()
        {
            //20250615 依語系變化，取得最新的值
            SpecialTabName = new HashSet<string>
            {
                MyGlobal.OptionsTabName, MyGlobal.SchemaBrowserTabName, MyGlobal.SqlHistoryTabName, MyGlobal.CreateTableTabName
            };
        }

        private static string CheckFileExists()
        {
            var sbResult = new StringBuilder();

            if (!File.Exists($"{Application.StartupPath}\\C1.C1Excel.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.C1Excel.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.C1Zip.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.C1Zip.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.Bitmap.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.Bitmap.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1Command.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1Command.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1DX.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1DX.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1Input.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1Input.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1Ribbon.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1Ribbon.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1SuperTooltip.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1SuperTooltip.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1Themes.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1Themes.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1Themes.Extended.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1Themes.Extended.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1TrueDBGrid.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1TrueDBGrid.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.C1TrueDBGrid.Excel.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.C1TrueDBGrid.Excel.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.Calendar.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.Calendar.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\C1.Win.Ribbon.4.5.2.dll"))
            {
                sbResult.AppendLine("C1.Win.Ribbon.4.5.2.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\Devart.Data.dll"))
            {
                sbResult.AppendLine("Devart.Data.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\Devart.Data.Oracle.dll"))
            {
                sbResult.AppendLine("Devart.Data.Oracle.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\Devart.Data.PostgreSql.dll"))
            {
                sbResult.AppendLine("Devart.Data.PostgreSql.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\Devart.Data.SqlServer.dll"))
            {
                sbResult.AppendLine("Devart.Data.SqlServer.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\Devart.Data.MySql.dll"))
            {
                sbResult.AppendLine("Devart.Data.MySql.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\JasonLibrary.dll"))
            {
                sbResult.AppendLine("JasonLibrary.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\IconLibrary.dll"))
            {
                sbResult.AppendLine("IconLibrary.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\MagicLibrary.dll"))
            {
                sbResult.AppendLine("MagicLibrary.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\Microsoft.SqlServer.TransactSql.ScriptDom.dll"))
            {
                sbResult.AppendLine("Microsoft.SqlServer.TransactSql.ScriptDom.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\SQL.Formatter.dll"))
            {
                sbResult.AppendLine("SQL.Formatter.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\ScintillaNET.dll"))
            {
                sbResult.AppendLine("ScintillaNET.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\SQLite.Interop.dll"))
            {
                sbResult.AppendLine("SQLite.Interop.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\System.Data.SQLite.dll"))
            {
                sbResult.AppendLine("System.Data.SQLite.dll");
            }

            if (!File.Exists($"{Application.StartupPath}\\System.Threading.Tasks.Extensions.dll"))
            {
                sbResult.AppendLine("System.Threading.Tasks.Extensions.dll");
            }

            return sbResult.ToString();
        }

        private void btnAutoRollbackOnError_Click(object sender, EventArgs e)
        {
            btnAutoRollbackOnErrorOn.Visible = !btnAutoRollbackOnErrorOn.Visible;
            btnAutoRollbackOnErrorOff.Visible = !btnAutoRollbackOnErrorOn.Visible;

            DatabaseSqlExecutor.UseAutoRollback = btnAutoRollbackOnErrorOn.Visible;
        }

        private string GetLanguage(CultureInfo culture)
        {
            if (!string.Equals(culture.TwoLetterISOLanguageName, "zh", StringComparison.OrdinalIgnoreCase))
            {
                return "English";
            }

            var cultureName = culture.Name;

            //判斷繁體中文
            var traditionalSuffixes = new[] { "hant", "tw", "hk", "mo" };
            var isTraditional = traditionalSuffixes.Any(suffix => cultureName.IndexOf(suffix, StringComparison.OrdinalIgnoreCase) >= 0);

            if (isTraditional)
            {
                return "Chinese (Traditional) - 中文繁體"; //此處使用 LocalizationHelper.sLocalizationList 變數的定義
            }

            //判斷簡體中文 (新加坡大部份使用簡體中文)
            var simplifiedSuffixes = new[] { "hant", "tw", "hk", "mo" };
            var isSimplified = simplifiedSuffixes.Any(suffix => cultureName.IndexOf(suffix, StringComparison.OrdinalIgnoreCase) >= 0);

            if (isSimplified)
            {
                return "Chinese (Simplified) - 中文简体"; //此處使用 LocalizationHelper.sLocalizationList 變數的定義
            }

            return "English";
        }

        private void LoadGlobalSetting(bool bChangeLocalization = false)
        {
            #region 載入 Global 設定值
            //檢查是否有此帳號的 Global 設定值，若沒有，則 Insert 預設值
            var sbSql = new StringBuilder();

            var safeDomainUser = (MyGlobal.DomainUser ?? string.Empty).Replace("'", "''");

            sbSql.AppendLine("SELECT * FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{safeDomainUser}'");
            sbSql.AppendLine("   AND AttributeKey = 'GlobalConfig'");
            sbSql.Append("   AND MPID IS NOT NULL");

            var sql = sbSql.ToString();

            using var dtData = JasonQueryRepository.ReadGlobalSettingsOrThrow(sql);

            if (!bChangeLocalization)
            {
                InitializeMainFormLocationSettings(dtData);
            }

            //建立 Dictionary<Name,Value> 加速取值，若有重複則取第一筆
            var configTable = (dtData.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                .GroupBy
                 (
                     row => row.GetSafeString("AttributeName"), StringComparer.OrdinalIgnoreCase
                 )
                .ToDictionary
                 (
                     g => g.Key,
                     g => g.First().GetSafeString("AttributeValue"),
                     StringComparer.OrdinalIgnoreCase
                 );

            //需要 Insert 資料 (並回傳是否為新插入)
            bool EnsureInsert(string sName, string sValue)
            {
                if (!configTable.ContainsKey(sName))
                {
                    sbSql.Clear();
                    sbSql.AppendLine("INSERT INTO SystemConfig");
                    sbSql.AppendLine("       (DomainUser, AttributeKey, AttributeName, AttributeValue, AttributeDate)");
                    sbSql.Append($"VALUES ('{safeDomainUser}', 'GlobalConfig', '{sName}', '{sValue}', '{MyGlobal.DateTimeNow()}')");

                    var sqlInsert = sbSql.ToString();

                    JasonQueryRepository.ExecNonQuery(sqlInsert);

                    configTable[sName] = sValue; //同步放入字典，供後續查詢
                    return true;
                }

                return false;
            }

            //取值 - 字串
            string GetString(string sName, string defaultValue = "") =>
                   configTable.TryGetValue(sName, out var value) ? value : defaultValue;

            //取值 - 布林值
            bool GetBool(string name, bool defaultValue) =>
                 configTable.TryGetValue(name, out var value) ? (value == "1") : defaultValue;

            //取值 - 數值
            int GetInt(string name, int defaultValue) =>
                configTable.TryGetValue(name, out var value) && int.TryParse(value, out var i) ? i : defaultValue;

            if (!bChangeLocalization)
            {
                //取得語系設定
                LocalizationHelper.Localization = GetString("Localization");

                //20250406 如果是第一次執行 JasonQuery，依作業系統的語系決定 LocalizationHelper.sLocalization 的預設值
                if (string.IsNullOrEmpty(LocalizationHelper.Localization))
                {
                    CultureInfo osCulture = CultureInfo.InstalledUICulture;
                    CultureInfo userCulture = CultureInfo.CurrentUICulture;
                    string osLanguage = GetLanguage(osCulture); //取得作業系統安裝時的預設 UI 語言
                    string userLanguage = GetLanguage(userCulture); //取得目前使用者所設定的 UI 語言 (如果使用者有更改過區域設置，這裡會不同於 osCulture)

                    LocalizationHelper.Localization = osLanguage;
                }
            }

            bool isNewInsert = EnsureInsert("EnableCheckForUpdate", "1");

            MyLibrary.CheckForUpdate = isNewInsert ? false : GetBool("EnableCheckForUpdate", true);

            //CheckForUpdateDays：若新插入則預設 7，並取值
            EnsureInsert("CheckForUpdateDays", "7"); //20200715 此處要寫入記錄，否則第一次啟動時找不到 JasonQuery.db，產生 JasonQuery.db 後，馬上就會檢查更新
            MyLibrary.CheckForUpdateValue = GetInt("CheckForUpdateDays", 7);

            MyLibrary.UpdateMetadataSource = UpdateMetadataSettingsContract.ParseSource
            (
                GetString
                (
                    UpdateMetadataSettingsContract.SourceSettingName,
                    UpdateMetadataSettingsContract.DefaultSource.ToString()
                )
            );

            MyLibrary.UpdateMetadataLocalFolder = GetString
            (
                UpdateMetadataSettingsContract.LocalFolderSettingName,
                string.Empty
            );

            AppConfigHelper.IsBackupFile = GetBool("BackupFile", true);
            AppConfigHelper.AskBeforeOpenUnsavedFiles = GetBool("AskMeBeforeOpenUnsavedFiles", false);

            var temp01 = Path.Combine(Application.StartupPath, "backup");

            //備份路徑
            AppConfigHelper.BackupPath = $"{temp01}{Path.DirectorySeparatorChar}";

            if (!Directory.Exists(AppConfigHelper.BackupPath))
            {
                try
                {
                    Directory.CreateDirectory(AppConfigHelper.BackupPath);
                }
                catch (Exception)
                {
                    AppConfigHelper.IsBackupFile = false;
                }
            }

            MyLibrary.DateFormat = GetString("DateFormat");
            MyLibrary.ShowDatabaseName = GetBool("ShowDatabaseName", true);
            MyLibrary.ShowVersion = GetBool("ShowVersion", true);
            MyLibrary.ShowIP = GetBool("ShowIP", true);

            AppConfigHelper.IsMainFormMaximized = GetBool("MainFormMaximized", false);
            AppConfigHelper.MainFormWidth = GetInt("MainFormWidth", 1024);
            AppConfigHelper.MainFormHeight = GetInt("MainFormHeight", 768);
            AppConfigHelper.LargeTextPreviewLength = GetInt("LargeTextPreviewLength", 50);

            MyLibrary.RecentFilesQty = GetInt("RecentFilesQty", 20);
            MyLibrary.MyFavoriteQty = GetInt("MyFavoriteQty", 20);

            //Commit/Rollback 圖示
            var iconValue = GetInt("CommitRollbackIcon", 1);

            MyGlobal.CommitRollbackIcon = (iconValue >= 1 && iconValue <= 6) ? iconValue : 1;

            if (MyLibrary.CommitRollbackIcon == -1)
            {
                MyLibrary.CommitRollbackIcon = MyGlobal.CommitRollbackIcon; //20240724 每次重啟才會變更
            }

            MyLibrary.ColorOptionsTabActiveForeColor = GetString("OptionsTabActiveForeColor");
            MyLibrary.ColorOptionsTabActiveBackColor = GetString("OptionsTabActiveBackColor");
            MyLibrary.ColorOptionsTabInactiveForeColor = GetString("OptionsTabInactiveForeColor");
            MyLibrary.TabStyle = GetString("TabStyle");
            MyLibrary.TabAppearance = GetString("TabAppearance");
            MyGlobal.IsTabBold = GetBool("TabBold", true);
            MyGlobal.IsTabShrinkPages = GetBool("TabShrinkPages", true);
            MyGlobal.IsTabShowArrows = GetBool("TabShowArrows", false);
            MyGlobal.IsTabHoverSelect = GetBool("TabHoverSelect", false);
            MyGlobal.IsTabMultiLine = GetBool("TabMultiLine", false);
            #endregion

            #region 載入 EditTableData 設定值
            MyLibrary.ColorNewRowForeColor = GetString("EditTableData_NewRowForeColor");
            MyLibrary.ColorNewRowBackColor = GetString("EditTableData_NewRowBackColor");
            MyLibrary.ColorDeletedRowForeColor = GetString("EditTableData_DeletedRowForeColor");
            MyLibrary.ColorDeletedRowBackColor = GetString("EditTableData_DeletedRowBackColor");
            MyLibrary.ColorChangedCellForeColor = GetString("EditTableData_ChangedCellForeColor");
            MyLibrary.ColorChangedCellBackColor = GetString("EditTableData_ChangedCellBackColor");
            #endregion

            //20260620 將中斷連線改為 Pending transaction warning
            MyGlobal.IsPendingTransactionWarning = GetBool("PendingTransactionIdleWarningEnabled", true);
        }

        private void InitializeMainFormLocationSettings(DataTable globalSettings)
        {
            _mainFormLocationSettingsInitialized = false;

            var domainUser = MyGlobal.DomainUser;
            var xRow = JasonQueryRepository.FindMainFormLocationSettingRow(globalSettings, domainUser, "MainFormLocationX");
            var yRow = JasonQueryRepository.FindMainFormLocationSettingRow(globalSettings, domainUser, "MainFormLocationY");

            JasonQueryRepository.EnsureMainFormLocationSettingsOrThrow(domainUser, xRow != null, yRow != null);

            _savedMainFormLocationX = ReadSavedMainFormCoordinate(xRow);
            _savedMainFormLocationY = ReadSavedMainFormCoordinate(yRow);
            _mainFormLocationDomainUser = domainUser;

            AppConfigHelper.MainFormLocationX = _savedMainFormLocationX ?? 1;
            AppConfigHelper.MainFormLocationY = _savedMainFormLocationY ?? 1;

            _mainFormLocationSettingsInitialized = true;
        }

        private static int? ReadSavedMainFormCoordinate(DataRow row)
        {
            //A missing row has now been initialized to the existing default.
            if (row == null)
            {
                return 1;
            }

            //Invalid stored text is not the same as a successfully persisted default.
            return int.TryParse(Convert.ToString(row["AttributeValue"], CultureInfo.InvariantCulture), NumberStyles.Integer, CultureInfo.InvariantCulture, out var value)
                ? (int?)value
                : null;
        }

        private void ApplyConnectionTitle()
        {
            var titleTemp = MyLibrary.ShowDatabaseName ? DatabaseSqlExecutor.DbConnectionTitle : DatabaseSqlExecutor.DbConnectionTitle.Replace($"({DatabaseSqlExecutor.DataSourceDisplayName}/MariaDB) ", string.Empty).Replace($"({DatabaseSqlExecutor.DataSourceDisplayName}) ", string.Empty);
            var localVersion = !MyLibrary.ShowVersion ? string.Empty : $" {AppConfigHelper.LocalVersion}";

            Text = $"{titleTemp} - {Tag}{localVersion}";
        }

        private void UpdateConnectionTitleAfterDatabaseSwitch()
        {
            if (!IsPostgreSql && !IsSqlServer && !IsMySql)
            {
                return;
            }

            var databaseName = DatabaseSqlExecutor.DatabaseName;

            if (string.IsNullOrWhiteSpace(databaseName))
            {
                return;
            }

            var provider = DatabaseSqlExecutor.DataSourceDisplayName;
            var connectionName = DatabaseSqlExecutor.DbConnectionName;
            var user = DatabaseSqlExecutor.DbUser;
            var server = DatabaseSqlExecutor.DbConnectionServer;
            var endpoint = IsPostgreSql ? $"{server}:{DatabaseSqlExecutor.DbConnectionPort}" : server;

            DatabaseSqlExecutor.DbConnectionTitle = $"({provider}) ({connectionName}) {databaseName} on {user}@{endpoint}";

            ApplyConnectionTitle();
        }

        private bool LoadConnectionForm()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            FlushPendingSharedWorkspaceSplitterPersistence();

            //A settings error dialog may have pumped messages. Retain the existing Recovery gate.
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            string temp;
            var isConnectToDatabase = true;

            //20250413 提示訊息
            picArrow.Visible = false;
            lblPrompt4NewConnection.Visible = false;

            using (var form = new ConnectionForm())
            {
                form.ShowInTaskbar = false;
                form.StartPosition = FormStartPosition.CenterScreen;
                form.ShowDialog();

                if (form.IsApplicationExitRequested)
                {
                    if (!_isFormLoadFinished || TryPrepareApplicationClose())
                    {
                        Close();
                    }

                    return false;
                }

                if (_connectionFormChangeLocalization > -1)
                {
                    _connectionFormChangeLocalization = -2;
                }
                else if (_connectionFormChangeLocalization == -2)
                {
                    return true;
                }
            }

            //The startup cover must outlive the opening visual scope and its native redraw scopes.
            using var workspaceOverlayScope = new WorkspaceOpeningOverlayScope(this);
            using var openingVisualScope = new FileOpeningVisualScope(this);

            //A new logical workspace must not inherit prior splitter defaults.
            _queryEditorOpeningSettings = null;

            if (DatabaseSqlExecutor.CurrentDataSource != DataSourceType.None)
            {
                _currentSourceType = DatabaseSqlExecutor.CurrentDataSource;

                var connectTo = ConnectToDatabase(); //嘗試連線資料庫

                if (!string.IsNullOrEmpty(connectTo))
                {
                    var sb = new StringBuilder();

                    _languageText = LocalizationHelper.GetLanguageString("Error connecting to the server:", "Global", "Global", "msg", "ErrorConnectingToTheServer", "Text");
                    sb.AppendLine(_languageText);
                    sb.AppendLine();
                    _languageText = LocalizationHelper.GetLanguageString("Connection Name:", "form", "ConnectionForm", "object", "lblConnectionName", "Text");
                    sb.AppendLine($"{_languageText} {DatabaseSqlExecutor.DbConnectionName}");
                    _languageText = LocalizationHelper.GetLanguageString("Server:", "form", "ConnectionForm", "object", "lblServer", "Text");
                    sb.AppendLine($"{_languageText} {DatabaseSqlExecutor.DbConnectionServer}");
                    sb.AppendLine();
                    sb.AppendLine(connectTo);

                    MessageBox.Show(sb.ToString(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Error);
                    isConnectToDatabase = false;
                }
            }

            if (DatabaseSqlExecutor.CurrentDataSource == DataSourceType.None || !isConnectToDatabase)
            {
                EnableCloseTabMenu(false);
                _isMenuEnable = true; //只能使用「基本功能」裡面的項目

                //20250613 改為 HashSet
                _MenuItems = new HashSet<string>
                {
                    "mnuFile", "mnuNewConnection", "mnuExit", "mnuHelp", "mnuWelcome", "mnuCheckForUpdatesManually", "mnuUpdateNow", "mnuReleaseNotes", "mnuReportBugs", "mnuAbout", "mnuAssistant", "mnuWindowsExplorer", "mnuNotepad", "mnuCalculator", "mnuPaint", "mnuColorPicker", "mnuDesktop", "mnuTemporary", "mnuStartupAllUser", "mnuStartupPersonal", "mnuJasonQueryLocated", "mnuAsciiTable", "mnuBlobViewer", "mnuFileSplitter"
                };

                //20250413 提示訊息
                pnlWorkspaceOverlay.Visible = true;
                picArrow.Visible = true;
                lblPrompt4NewConnection.Visible = true;

                _hasLogicalWorkspaceConnection = false;
                mnuRecentFiles.Enabled = false;

                ClearRecentFilesMenu();

                tabControl1.Visible = false;
                c1SplitContainerMainWorkspace.Visible = false;

                RefreshSharedLeftPanelHostState();
            }
            else
            {
                workspaceOverlayScope.Show();

                //A successful connection starts a new logical workspace, even before MainForm is shown.
                if (_hasLogicalWorkspaceConnection)
                {
                    _hasLogicalWorkspaceConnection = false;

                    RefreshSharedLeftPanelHostState();
                }

                _hasLogicalWorkspaceConnection = true;
                tabControl1.Visible = true;
                c1SplitContainerMainWorkspace.Visible = true;

                //The shared left workspace belongs to MainForm, not to the selected right-hand Tab.
                RefreshSharedLeftPanelHostState();
                RestoreSharedWorkspaceSplitterDistance();

                using (TraceLogger.Time("Load Default Setting"))
                {
                    //載入各項預設值
                    LoadDefaultSetting();
                }

                //F7-U4B-A v1.2: GridConfig is now loaded for this connection.
                ApplySharedSchemaExplorerVisualParity();

                //F7-U4B-B: reapply global tab colors after connection theme loading.
                ApplySharedLeftPanelTabAppearance();

                TryAutoDeleteSqlHistoryForCurrentConnection();

                _isMenuEnable = false; //使用者有指定連線

                //20250613 改為 HashSet
                _MenuItems = new HashSet<string>
                {
                    "mnuNewConnection", "mnuOpenConnection"
                };

                ApplyConnectionTitle();

                EnableCloseTabMenu(true);

                temp = string.Empty;

                var sql = string.Empty;
                var sbSql = new StringBuilder();
                var rawDbVersion = string.Empty;
                DataTable dtTemp;

                DatabaseSqlExecutor.ClearDbServerVersion();

                //20220102 針對每個資料庫，視需要取得版號
                //20220309 取得每個資料庫的版號，並顯示在主畫面的狀態列上
                switch (_currentSourceType)
                {
                    case DataSourceType.Oracle:
                        {
                            SqlTraceHelper.AppendHeader(sbSql, "---Get all Database Name");

                            sbSql.Append("SELECT * FROM Product_Component_Version");

                            sql = sbSql.ToString();
                            dtTemp = MyGlobal.OracleReader.ExecuteQueryToDataTable(sql);

                            if (dtTemp?.Rows.Count > 0)
                            {
                                var version = dtTemp.Rows[0].GetSafeString("Version");

                                DatabaseSqlExecutor.DbServerVersion = version;
                                rawDbVersion = version;
                            }

                            break;
                        }
                    case DataSourceType.PostgreSql:
                        {
                            //20220805 取得所有 database name
                            SqlTraceHelper.AppendHeader(sbSql, "---Get all Database Name");

                            sbSql.AppendLine("SELECT datname FROM pg_database WHERE datname <> 'template0'");

                            sql = sbSql.ToString();
                            _dtDatabase = MyGlobal.PostgreSqlReader.ExecuteQueryToDataTable(sql);

                            sbSql.Clear();

                            SqlTraceHelper.AppendHeader(sbSql, "---Get Database Version");

                            //server_version 供狀態列顯示；server_version_num 供程式進行版本能力判斷。
                            sbSql.AppendLine("SELECT current_setting('server_version') AS \"Server_Version\",");
                            sbSql.Append("       current_setting('server_version_num') AS \"Server_Version_Num\";");

                            sql = sbSql.ToString();
                            dtTemp = MyGlobal.PostgreSqlReader.ExecuteQueryToDataTable(sql);

                            if (dtTemp?.Rows.Count > 0)
                            {
                                var row = dtTemp.Rows[0];

                                rawDbVersion = row.GetSafeString("Server_Version");

                                DatabaseSqlExecutor.DbServerVersion = ResolvePostgreSqlCompatibilityVersion
                                (
                                    row.GetSafeString("Server_Version_Num"),
                                    rawDbVersion
                                );
                            }

                            break;
                        }
                    case DataSourceType.SqlServer:
                        {
                            //20220808 取得所有 Database Name
                            SqlTraceHelper.AppendHeader(sbSql, "---Get all Database Name");

                            sbSql.AppendLine("SELECT Name FROM master.sys.databases ORDER BY Name;");

                            sql = sbSql.ToString();

                            //20220810 此處列出全部的 DB，因為使用者可能需要切換至系統資料庫。
                            _dtDatabase = MyGlobal.SqlServerReader.ExecuteQueryToDataTable(sql);

                            sbSql.Clear();

                            SqlTraceHelper.AppendHeader(sbSql, "---Get Database Version");

                            //20210623 取得 SQL Server 版號
                            sbSql.Append
                            (
                                "SELECT CONVERT(nvarchar(128), " +
                                "SERVERPROPERTY('ProductVersion')) AS ProductVersion"
                            );

                            sql = sbSql.ToString();
                            dtTemp = MyGlobal.SqlServerReader.ExecuteQueryToDataTable(sql);

                            if (dtTemp?.Rows.Count > 0)
                            {
                                var productVersion = dtTemp.Rows[0].GetSafeString("ProductVersion");

                                DatabaseSqlExecutor.SetSqlServerVersion(productVersion);

                                rawDbVersion = DatabaseSqlExecutor.SqlServerVersion.ProductVersion;
                            }

                            break;
                        }
                    case DataSourceType.MySql:
                        {
                            //20220808 取得所有 Database Name
                            SqlTraceHelper.AppendHeader(sbSql, "---Get all Database Name");

                            sbSql.AppendLine("SELECT Schema_Name AS Name");
                            sbSql.AppendLine("  FROM Information_Schema.Schemata");
                            sbSql.Append(" ORDER BY Schema_Name");

                            sql = sbSql.ToString();
                            _dtDatabase = MyGlobal.MySqlReader.ExecuteQueryToDataTable(sql);

                            sbSql.Clear();

                            SqlTraceHelper.AppendHeader(sbSql, "---Get Database Version");

                            sbSql.Append("SELECT Version() AS Version;");

                            sql = sbSql.ToString();
                            dtTemp = MyGlobal.MySqlReader.ExecuteQueryToDataTable(sql);

                            if (dtTemp?.Rows.Count > 0)
                            {
                                rawDbVersion = dtTemp.Rows[0].GetSafeString("Version");
                            }

                            break;
                        }
                    case DataSourceType.None:
                        {
                            break;
                        }
                }

                DatabaseSqlExecutor.SetDatabaseServerVersion(_currentSourceType, rawDbVersion);

                spDBVersion.Visible = !string.IsNullOrWhiteSpace(DatabaseSqlExecutor.DatabaseVersionDisplayText);
                lblDBVersion.Text = DatabaseSqlExecutor.DatabaseVersionDisplayText;

                //Database title belongs to the logical workspace, not each restored editor.
                var showDatabase = _currentSourceType != DataSourceType.Oracle
                                   && !string.IsNullOrWhiteSpace(DatabaseSqlExecutor.DatabaseName);

                btnDatabase.Text = showDatabase ? DatabaseSqlExecutor.DatabaseName : string.Empty;
                btnDatabase.Visible = showDatabase;
                spDatabase.Visible = showDatabase;

                try
                {
                    using (TraceLogger.Time("Initialize Shared Schema Explorer Metadata"))
                    {
                        InitializeSharedSchemaExplorerMetadata();
                    }
                }
                finally
                {
                    //Release the physical connection after startup metadata work, not before it.
                    //Never close a session with a pending transaction.
                    if (!AppConfigHelper.IsNotCommitYet)
                    {
                        DisconnectDatabase(true);
                    }
                }

                var startupBatch = CreateRecentFileOpeningBatch();

                try
                {
                    if (!string.IsNullOrEmpty(MyGlobal.SpecifiedSqlFile1) && File.Exists(MyGlobal.SpecifiedSqlFile1)) //20240301 檢查指定檔案是否存在
                    {
                        temp = CheckTabNameExist(); //取得下一個空白編號

                        CreateNewTab("Query", temp, MyGlobal.SpecifiedSqlFile1, fileCompleted: startupBatch.Register());
                    }

                    if (!string.IsNullOrEmpty(MyGlobal.SpecifiedSqlFile2) && !CheckOpenedFilePath(MyGlobal.SpecifiedSqlFile2) && !TrySelectPendingFile(MyGlobal.SpecifiedSqlFile2) && File.Exists(MyGlobal.SpecifiedSqlFile2)) //20240301 檢查指定檔案是否存在
                    {
                        temp = CheckTabNameExist(); //取得下一個空白編號

                        CreateNewTab("Query", temp, MyGlobal.SpecifiedSqlFile2, fileCompleted: startupBatch.Register());
                    }

                    //20240302 檢查是否有暫存檔案需要開啟(還原)
                    //20250830 判斷是否有開啟檔案備案功能
                    if (AppConfigHelper.IsBackupFile)
                    {
                        var temp2 = $"{MyGlobal.DomainUser.Replace("\\", "@")}{MyGlobal.Separator00A1}{JasonQueryRepository.DbMotherPid}{MyGlobal.Separator00A1}";
                        var likeContent = temp2.Replace("'", "''");

                        sbSql.Clear();
                        sbSql.AppendLine("SELECT * FROM SystemConfig");
                        sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                        sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
                        sbSql.AppendLine("   AND AttributeKey = 'BackupFilename'");
                        sbSql.AppendLine($"   AND AttributeValue LIKE '{likeContent}%'");
                        sbSql.Append(" ORDER BY AttributeValue");

                        sql = sbSql.ToString();

                        var dtBackup = JasonQueryRepository.ExecQuery(sql);

                        if (dtBackup?.Rows.Count > 0)
                        {
                            var result = true;

                            if (AppConfigHelper.AskBeforeOpenUnsavedFiles)
                            {
                                var message = LocalizationHelper.GetLanguageString("Do you want to open \"All unsaved files\" ?\r\nThere are {QTY} file(s) in total.", "form", GetType().Name, "msg", "AskMeBeforeOpenUnsavedFiles", "Text").Replace("{QTY}", dtBackup.Rows.Count.ToString());

                                if (MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                                {
                                    result = false;
                                }
                            }

                            if (result)
                            {
                                using var restoreRedrawScope = BeginFileOpeningRedraw();

                                foreach (DataRow dr in dtBackup?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                                {
                                    var tabTitle = dr.GetSafeString("AttributeText"); //TabTile(主畫面的頁籤要顯示的文字，若已存檔是檔名；若未存檔則是 *SQL Editor 1 之類的
                                    var attributeValue = dr.GetSafeString("AttributeValue");
                                    var fileNameBackup = $"{AppConfigHelper.BackupPath}{attributeValue}"; //暫存檔的完整路徑+檔案名稱
                                    var fileNameSaved = dr.GetSafeString("AttributeText2"); //使用者實際存檔的完整路徑+檔案名稱(此變數若為空值，表示使用者當初並未儲檔)
                                    var backupCurrentPosition = dr.GetSafeString("AttributeName"); //暫存檔內容的當時游標所在位置

                                    int.TryParse(backupCurrentPosition, out var backupCurrentPosition2); //如果是空值，轉換為數字 0

                                    if (File.Exists(fileNameBackup))
                                    {
                                        CreateNewTab("Query3", tabTitle, fileNameBackup, fileNameSaved, backupCurrentPosition2.ToString()); //開啟備份的暫存檔案，但實際要指向已存檔的完整檔案(若當初未存檔，則是空值)
                                    }
                                    else
                                    {
                                        //暫存檔案已不存在，將此筆 Record 刪除，避免下次又重複開啟此暫存檔案
                                        MyGlobal.DeleteBackupFileInfo(fileNameBackup);
                                    }
                                }
                            }
                        }
                    }

                    EnsureStartupQueryEditor();
                }
                finally
                {
                    startupBatch.FinishRegistration();
                }
            }

            ApplyLocalization();

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        break;
                    }
                case DataSourceType.PostgreSql:
                    {
                        LoadPostgreSqlDatabase();
                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        LoadSqlServerDatabase();
                        break;
                    }
                case DataSourceType.MySql:
                    {
                        LoadMySqlDatabase();
                        break;
                    }
                case DataSourceType.None:
                    {
                        break;
                    }
            }

            if (Visible)
            {
                CompleteSharedSchemaExplorerStartup();
            }

            return true;
        }

        private void TryAutoDeleteSqlHistoryForCurrentConnection()
        {
            if (!int.TryParse(JasonQueryRepository.DbMotherPid, NumberStyles.Integer, CultureInfo.InvariantCulture, out var motherPid) || motherPid <= 0)
            {
                return;
            }

            if (_sqlHistoryAutoCleanupAttemptedMpids.Contains(motherPid))
            {
                return;
            }

            var autoDeleteValue = JasonQueryRepository.GetSettingValue
            (
                "GeneralConfig",
                SqlHistoryAutoDeleteSettingName,
                "0"
            );

            if (autoDeleteValue != "1")
            {
                return;
            }

            var retentionValue = JasonQueryRepository.GetSettingValue
            (
                "GeneralConfig",
                SqlHistoryRetentionDaysSettingName,
                DefaultSqlHistoryRetentionDays.ToString(CultureInfo.InvariantCulture)
            );

            var retentionDays = DefaultSqlHistoryRetentionDays;

            if (int.TryParse(retentionValue, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedRetentionDays) && SqlHistoryRetentionDaysOptions.Contains(parsedRetentionDays))
            {
                retentionDays = parsedRetentionDays;
            }

            _sqlHistoryAutoCleanupAttemptedMpids.Add(motherPid);

            var cutoff = DateTime.Today.AddDays(-retentionDays).ToString("yyyy/MM/dd 00:00:00", CultureInfo.InvariantCulture);
            var sbSql = new StringBuilder();

            sbSql.AppendLine("DELETE FROM SqlHistory");
            sbSql.AppendLine($" WHERE MPID = {motherPid}");
            sbSql.Append($"   AND ExecutionDate < '{cutoff}'");

            var result = JasonQueryRepository.BatchDeleteRecord(sbSql.ToString());
            var stage = string.IsNullOrEmpty(result) ? "Completed" : "Failed";

            TraceLogger.LogStage($"SqlHistory.AutoDelete.{stage}; RetentionDays={retentionDays}");
        }

        private static string ResolvePostgreSqlCompatibilityVersion(string serverVersionNumber, string rawVersion)
        {
            const int postgreSql11VersionNumber = 110000;

            if (int.TryParse(serverVersionNumber, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsedVersionNumber))
            {
                return parsedVersionNumber >= postgreSql11VersionNumber ? ">=11" : "<=10";
            }

            //防禦性 fallback：若 server_version_num 無法取得，改由一般版本資訊判斷。
            var versionInfo = DatabaseServerVersionInfo.Create(DataSourceType.PostgreSql, rawVersion);

            return versionInfo.MajorVersion >= 11 ? ">=11" : "<=10";
        }

        private string ConnectToDatabase()
        {
            var result = string.Empty;

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        result = MyGlobal.OracleReader.ConnectTo();
                        break;
                    }
                case DataSourceType.PostgreSql:
                    {
                        result = MyGlobal.PostgreSqlReader.ConnectTo(DatabaseSqlExecutor.DbConnectionString);
                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        result = MyGlobal.SqlServerReader.ConnectTo(DatabaseSqlExecutor.DbConnectionString);
                        break;
                    }
                case DataSourceType.MySql:
                    {
                        result = MyGlobal.MySqlReader.ConnectTo(DatabaseSqlExecutor.DbConnectionString);
                        break;
                    }
                case DataSourceType.None:
                    {
                        break;
                    }
            }

            return result;
        }

        private void LoadDefaultSetting()
        {
            Cursor = Cursors.WaitCursor;

            //查出所有指定的 AttributeKey
            var keys = new string[]
            {
                "GeneralConfig", "EditorConfig", "AutoCompleteConfig", "AutoReplaceConfig", "GridConfig",
                "SQLFormatterConfig", "SQL2CodeConfig", "GenerateSQLConfig", "KeywordsConfig"
            };

            var selectCondition = $"'{string.Join("', '", keys)}'";
            var sbSql = new StringBuilder();

            sbSql.AppendLine("SELECT * FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine($"   AND AttributeKey IN ({selectCondition})");
            sbSql.Append("   AND AttributeName <> 'MainFormIconStyle'"); //20241207 此處要排除 AttributeName = 'MainFormIconStyle'，否則導入新的連線設定時，不會自動建立關鍵字等相關設定值 (但後續要再單獨撈取此設定)

            var sql = sbSql.ToString();
            var dtData = JasonQueryRepository.ExecQuery(sql);

            #region 檢查是否有此連線的一般設定值，若沒有，則新增此連線一般設定值的預設值
            if (dtData == null || dtData.Rows.Count == 0)
            {
                //新增預設關鍵字
                AddBuiltInFunctionsKeywords();
                AddBuiltInKeywords();

                if (MyLibrary.IsDarkMode)
                {
                    #region for DarkMode Color
                    JasonQueryRepository.UpdateSetting("GridConfig", "HeadingForeColor", "#000000");
                    JasonQueryRepository.UpdateSetting("GridConfig", "EvenRowForeColor", "#000000");
                    JasonQueryRepository.UpdateSetting("GridConfig", "EvenRowBackColor", "#FFFFFF");
                    JasonQueryRepository.UpdateSetting("GridConfig", "OddRowForeColor", "#000000");
                    JasonQueryRepository.UpdateSetting("GridConfig", "OddRowBackColor", "#FFFFC1");
                    JasonQueryRepository.UpdateSetting("GridConfig", "NullShowColor", "#FFFF00");

                    JasonQueryRepository.UpdateSetting("GlobalConfig", "OptionsTabActiveForeColor", "#000000");
                    JasonQueryRepository.UpdateSetting("GlobalConfig", "OptionsTabActiveBackColor", "#E6FFFF");
                    JasonQueryRepository.UpdateSetting("GlobalConfig", "OptionsTabInactiveForeColor", "#A5A5A5"); //20210120 深色模式，這裡調亮一點

                    JasonQueryRepository.UpdateSetting("EditorConfig", "ToolstripBackground", "#E3FDCA");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "EditorBackground", "#FFFFFF");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "CurrentLineBackground", "#FFFFE0");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "SelectedTextBackground", "#ADD8E6");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "Comments", "#008000");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "TextIdentifier", "#000000");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "Number", "#800000");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "OperatorSymbol", "#800000");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "OperatorKeywords", "#366092");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "String", "#FF0000");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "Character", "#FF0000");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "BuiltinFunctions", "#FF00FF");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "BuiltInKeywords", "#0000FF");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "UserDefinedKeywords", "#FFA500");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "WhiteSpace", "#00FFFF");
                    JasonQueryRepository.UpdateSetting("EditorConfig", "HighlightForeColor", "#000000");
                    #endregion
                }

                //新增 OperatorKeyword
                AddOperatorKeywords();

                //AutoReplace 範例
                #region AutoReplace 範例
                sbSql.Clear();
                sbSql.AppendLine("INSERT INTO SystemConfig");
                sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'scf{MyGlobal.Separator3s}select count(*) from')");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);

                sbSql.Clear();
                sbSql.AppendLine("INSERT INTO SystemConfig");
                sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'sf{MyGlobal.Separator3s}select * from')");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);

                sbSql.Clear();
                sbSql.AppendLine("INSERT INTO SystemConfig");
                sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'sfe{MyGlobal.Separator3s}select * from employee')");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);

                sbSql.Clear();
                sbSql.AppendLine("INSERT INTO SystemConfig");
                sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                sbSql.AppendLine($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'sfew{MyGlobal.Separator3s}select * from employee");
                sbSql.Append("where name like ''J^%''')");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);

                switch (_currentSourceType)
                {
                    case DataSourceType.PostgreSql:
                    case DataSourceType.MySql:
                        {
                            sbSql.Clear();
                            sbSql.AppendLine("INSERT INTO SystemConfig");
                            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                            sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'l1{MyGlobal.Separator3s}limit 1')");

                            sql = sbSql.ToString();
                            JasonQueryRepository.ExecNonQuery(sql);
                            break;
                        }
                    case DataSourceType.SqlServer:
                        {
                            sbSql.Clear();
                            sbSql.AppendLine("INSERT INTO SystemConfig");
                            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                            sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'stf{MyGlobal.Separator3s}select top 100 * from')");

                            sql = sbSql.ToString();
                            JasonQueryRepository.ExecNonQuery(sql);
                            break;
                        }
                    default:
                        {
                            sbSql.Clear();
                            sbSql.AppendLine("INSERT INTO SystemConfig");
                            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                            sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'r1{MyGlobal.Separator3s}rownum<=1')");

                            sql = sbSql.ToString();
                            JasonQueryRepository.ExecNonQuery(sql);

                            sbSql.Clear();
                            sbSql.AppendLine("INSERT INTO SystemConfig");
                            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                            sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'AutoReplaceConfig', 'AutoReplace', 'w1{MyGlobal.Separator3s}where rownum<=1')");

                            sql = sbSql.ToString();
                            JasonQueryRepository.ExecNonQuery(sql);
                            break;
                        }
                }
                #endregion

                //Generate SQL 預設值
                sbSql.Clear();
                sbSql.AppendLine("INSERT INTO SystemConfig");
                sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeValue)");
                sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'GenerateSQLConfig', 'Numbers', '5')");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);

                //重新再 Select 一次
                sbSql.Clear();
                sbSql.AppendLine("SELECT * FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                sbSql.AppendLine($"  AND MPID = {JasonQueryRepository.DbMotherPid}");
                sbSql.AppendLine($"  AND AttributeKey IN ({selectCondition})");
                sbSql.Append("  AND AttributeName <> 'MainFormIconStyle'");

                sql = sbSql.ToString();
                dtData = JasonQueryRepository.ExecQuery(sql);
            }
            #endregion

            //建立雙層字典：Outer=AttributeKey, Inner=AttributeName→AttributeValue
            var attributeValueMap = (dtData.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                .GroupBy
                 (
                     r => r.GetSafeString("AttributeKey"), StringComparer.OrdinalIgnoreCase
                 )
                .ToDictionary
                 (
                     g => g.Key,
                     g => g.GroupBy
                            (
                                r => r.GetSafeString("AttributeName"), StringComparer.OrdinalIgnoreCase
                            )
                           .ToDictionary
                            (
                                gg => gg.Key,
                                gg => gg.First().GetSafeString("AttributeValue"), StringComparer.OrdinalIgnoreCase
                            ), StringComparer.OrdinalIgnoreCase
                 );

            //建立雙層字典：Outer=AttributeKey, Inner=AttributeName→AttributeText
            var attributeTextMap = (dtData.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                .GroupBy
                 (
                     r => r.GetSafeString("AttributeKey"), StringComparer.OrdinalIgnoreCase
                 )
                .ToDictionary
                 (
                     g => g.Key,
                     g => g.GroupBy
                            (
                                r => r.GetSafeString("AttributeName"), StringComparer.OrdinalIgnoreCase
                            )
                           .ToDictionary
                            (
                                gg => gg.Key,
                                gg => gg.First().GetSafeString("AttributeText"), StringComparer.OrdinalIgnoreCase
                            ), StringComparer.OrdinalIgnoreCase
                 );

            //取值 - 字串 AttributeValue
            string GetStringValue(string section, string name, string defaultValue = "")
                   => attributeValueMap.TryGetValue(section, out var sec) && sec.TryGetValue(name, out var value) ? value : defaultValue;

            //取值 - 字串 AttributeText
            string GetStringText(string section, string name, string defaultValue = "")
                   => attributeTextMap.TryGetValue(section, out var sec) && sec.TryGetValue(name, out var value) ? value : defaultValue;

            //取值 - 布林值
            bool GetBool(string section, string name, bool defaultValue = false)
            {
                if (attributeValueMap.TryGetValue(section, out var sec) && sec.ContainsKey(name))
                {
                    return sec[name] == "1";
                }

                return defaultValue;
            }

            //取值 - 數值
            int GetInt(string section, string name, int defaultValue = 0)
                => int.TryParse(GetStringValue(section, name, defaultValue.ToString()), out var i) ? i : defaultValue;

            //載入設定值
            LoadGeneralConfig();
            LoadQueryEditorConfig();
            LoadAutoCompleteConfig();
            LoadAutoReplaceConfig();
            LoadGridConfig();
            LoadKeywordsConfig();
            LoadSql2CodeConfig();
            LoadSqlFormatterMetaConfig();
            LoadGenerateSqlConfig();

            //處理 MainFormIconStyle
            LoadMainFormIconStyle();

            //載入最近使用清單與我的最愛
            PrepareRecentFilesMenu();
            LoadMyFavoriteFiles();

            RefreshSharedAutoReplace(dtData);
            ApplySharedTabListVisualParity();
            ApplySharedSqlNavigatorVisualParity();

            Cursor = Cursors.Default;

            void LoadGeneralConfig()
            {
                MyLibrary.IsDarkMode = GetBool("GeneralConfig", "DarkMode", false);

                if (MyLibrary.IsDarkMode)
                {
                    C1.Win.C1Themes.C1ThemeController.ApplicationTheme = "VS2013Dark";
                    c1ThemeController1.SetTheme(tabControl1, "VS2013Dark");
                    c1ThemeController1.SetTheme(mnuMainForm, "ExpressionLight");
                    c1ThemeController1.SetTheme(c1StatusBar1, "ExpressionLight");
                }
                else
                {
                    c1SplitContainerMainWorkspace.SplitterColor = SystemColors.Control;
                }

                c1SplitContainerMainWorkspace.SplitterWidth = 2;

                MyGlobal.SpecifiedSqlFile1 = GetStringValue("GeneralConfig", "SpecifiedSQLFile1");
                MyGlobal.SpecifiedSqlFile2 = GetStringValue("GeneralConfig", "SpecifiedSQLFile2");
            }

            void LoadQueryEditorConfig()
            {
                MyLibrary.ColorToolstripBackground = GetStringValue("EditorConfig", "ToolstripBackground");
                MyLibrary.ColorEditorBackground = GetStringValue("EditorConfig", "EditorBackground");
                MyLibrary.ColorCurrentLineBackground = GetStringValue("EditorConfig", "CurrentLineBackground");
                MyLibrary.ColorSelectedTextBackground = GetStringValue("EditorConfig", "SelectedTextBackground");
                MyLibrary.ColorErrorLineBackground = GetStringValue("EditorConfig", "ErrorLineBackground");
                MyLibrary.ColorBookmarkBackground = GetStringValue("EditorConfig", "BookmarkBackground");
                MyLibrary.BookmarkStyle = GetStringValue("EditorConfig", "BookmarkStyle");
                MyGlobal.BookmarkStyle = TextHelper.GetValueFromDictionary(MyGlobal.dicBookmarkStyle, MyLibrary.BookmarkStyle);
                MyLibrary.ColorComments = GetStringValue("EditorConfig", "Comments");
                MyLibrary.ColorTextIdentifier = GetStringValue("EditorConfig", "TextIdentifier");
                MyLibrary.ColorBuiltInKeywords = GetStringValue("EditorConfig", "BuiltInKeywords");
                MyLibrary.ColorUserDefinedKeywords = GetStringValue("EditorConfig", "UserDefinedKeywords");
                MyLibrary.ColorNumber = GetStringValue("EditorConfig", "Number");
                MyLibrary.ColorOperatorSymbol = GetStringValue("EditorConfig", "OperatorSymbol");
                MyLibrary.ColorOperatorKeywords = GetStringValue("EditorConfig", "OperatorKeywords");
                MyLibrary.ColorString = GetStringValue("EditorConfig", "String");
                MyLibrary.ColorCharacter = GetStringValue("EditorConfig", "Character");
                MyLibrary.ColorBuiltInFunctions = GetStringValue("EditorConfig", "BuiltinFunctions");
                MyLibrary.ColorWhiteSpace = GetStringValue("EditorConfig", "WhiteSpace");
                MyLibrary.ColorUserDefinedTablesViews = GetStringValue("EditorConfig", "UserDefinedTables");
                MyLibrary.ColorUserDefinedFunctionsTriggers = GetStringValue("EditorConfig", "UserDefinedFunctions");

                //Query Editor 頁籤：載入 Highlight 設定
                MyLibrary.HighlightColorForeColor = GetStringValue("EditorConfig", "HighlightForeColor");
                MyLibrary.HighlightColorStyle = GetStringValue("EditorConfig", "HighlightStyle");
                MyLibrary.HighlightColorOutlineAlpha = GetStringValue("EditorConfig", "HighlightOutlineAlpha");
                MyLibrary.HighlightColorAlpha = GetStringValue("EditorConfig", "HighlightAlpha");

                //Query Editor 頁籤：載入 Preferences 設定
                MyLibrary.QueryEditorFontName = GetStringValue("EditorConfig", "EditorFontName");
                MyLibrary.SetQueryEditorFontSizeFromText(GetStringValue("EditorConfig", "EditorFontSize")); //20260531 修改取值方法
                MyLibrary.SetQueryEditorZoomFromText(GetStringValue("EditorConfig", "EditorZoom")); //20260531 修改取值方法
                MyLibrary.WordWrap = GetBool("EditorConfig", "WordWrap", false);
                MyLibrary.WordWrapVisualFlags_Start = GetBool("EditorConfig", "WordWrapVisualFlags_Start", false);
                MyLibrary.WordWrapVisualFlags_End = GetBool("EditorConfig", "WordWrapVisualFlags_End", true);
                MyLibrary.WordWrapVisualFlags_Margin = GetBool("EditorConfig", "WordWrapVisualFlags_Margin", false);
                MyLibrary.WordWrapIndentMode = GetStringValue("EditorConfig", "WordWrapIndentMode");
                MyGlobal.WordWrapIndentMode = TextHelper.GetValueFromDictionary(MyGlobal.dicWordWrapIndentMode, MyLibrary.WordWrapIndentMode);
                MyLibrary.KeywordFontBold = GetBool("EditorConfig", "KeywordFontBold", false);
                MyLibrary.CopyAsHTML = GetBool("EditorConfig", "CopyAsHTML", true);
                MyLibrary.ShowAllCharacters = GetBool("EditorConfig", "ShowAllCharacters", false);
                MyLibrary.ShowSaveAsButton = true; //20260504 改為固定值 true (省去計算 QueryForm 的 txtIndentWord 的位置)
                MyLibrary.ShowIndentGuide = GetBool("EditorConfig", "ShowIndentGuide", false);
                MyGlobal.TabWidth = GetInt("EditorConfig", "TabWidth", 4);
                //MyLibrary.EntireBlankRowAsEmptyRow = GetBool("EditorConfig", "EntireBlankRowAsEmptyRow4SelectBlock", false);
                MyLibrary.EntireBlankRowAsEmptyRow = true; //20250211 改為固定值 true (不勾選有 bug，暫時不花時間修復)
                MyLibrary.HighlightSelection = GetBool("EditorConfig", "HighlightSelection", true);
                MyGlobal.IsAutoListMembers = GetBool("EditorConfig", "AutoListMembers", true);
                MyGlobal.ShouldSavePoint = IsPostgreSql && GetBool("EditorConfig", "SavePoint", true);
                AppConfigHelper.IsAfterPasteFocusOnQueryEditor = GetBool("EditorConfig", "AfterPasteFocusOnQueryEditor", true);
                AppConfigHelper.EnableSqlNavigator = GetBool("EditorConfig", "EnableSqlNavigator", false);
            }

            void LoadAutoCompleteConfig()
            {
                MyLibrary.EnableAutoComplete = GetBool("AutoCompleteConfig", "EnableAutoComplete2", true);
                MyLibrary.AutoCompleteMinFragmentLength = GetInt("AutoCompleteConfig", "MinFragmentLength2", 2);
                MyLibrary.AutoCompleteFirstCharChecking = GetBool("AutoCompleteConfig", "FirstCharChecking2", true);
                MyLibrary.AutoCompleteBuiltInKeywords = GetBool("AutoCompleteConfig", "BuiltInKeywords2", true); //20201231 Built-In Keywords & Functions, 共用同一個變數
                MyLibrary.AutoCompleteBuiltInFunctions = GetBool("AutoCompleteConfig", "BuiltInFunctions2", true);
                MyLibrary.AutoCompleteUserDefinedKeywords = GetBool("AutoCompleteConfig", "UserDefinedKeywords2", true);
                MyLibrary.AutoCompleteUserDefinedFunctions = GetBool("AutoCompleteConfig", "UserDefinedFunctions2", true);
                MyLibrary.AutoCompleteUserDefinedTables = GetBool("AutoCompleteConfig", "UserDefinedTables2", true);
                MyLibrary.AutoCompleteUserDefinedTriggers = GetBool("AutoCompleteConfig", "UserDefinedTriggers2", true);
                MyLibrary.AutoCompleteUserDefinedViews = GetBool("AutoCompleteConfig", "UserDefinedViews2", true);
            }

            void LoadAutoReplaceConfig()
            {
                //載入 Auto Replace 設定值 (此處只要載入「是否啟用」即可，其他的在 QueryForm 確認／載入)
                MyLibrary.EnableAutoReplace = GetBool("AutoReplaceConfig", "EnableAutoReplace", true);
            }

            void LoadGridConfig()
            {
                //載入 Grid 設定值
                MyLibrary.GridQuotationMarks = GetStringValue("GridConfig", "QuotingWith");
                MyLibrary.GridFieldSeparator = GetStringValue("GridConfig", "FieldSeparator");
                MyLibrary.GridShowColumnDataType = GetBool("GridConfig", "ShowColumnDataType", false);
                MyLibrary.GridShowFilterRow = GetBool("GridConfig", "ShowFilterRow", false);
                MyLibrary.GridShowGroupingRow = GetBool("GridConfig", "ShowGroupingRow", false);
                MyLibrary.GridResize = GetBool("GridConfig", "Resize", true); //20230915 預設值變更為「自動調整欄寬」

                #region 取得欄位寬度設定值
                var maxWidth = GetStringValue("GridConfig", "MaxWidth", "500");

                int.TryParse(maxWidth, out GridHelper.MaxWidth);

                if (GridHelper.MaxWidth == 0)
                {
                    GridHelper.MaxWidth = 500;
                }
                #endregion

                MyGlobal.IsPreviewCLOBData = false; //20260115 預設值變更為 false (避免內容太多，顯示時引發例外錯誤) GetBool("GridConfig", "PreviewCLOBData", false);
                MyLibrary.GridShowColumnComment = GetBool("GridConfig", "ShowColumnComment", false);
                MyLibrary.GridRawDataMode = GetBool("GridConfig", "RawDataMode", false);
                MyLibrary.GridNullShowAs = string.IsNullOrEmpty(MyLibrary.GridNullShowAs) ? GetStringValue("GridConfig", "NullShowAs") : MyLibrary.GridNullShowAs; //20260505 改為只在啟動時取得，之後從選項中變更則不再更新
                MyLibrary.GridNullShowColor = GetStringValue("GridConfig", "NullShowColor");
                MyLibrary.GridPagingQuery = GetBool("GridConfig", "PagingQuery", true); //預設啟用「分頁查詢」功能
                MyLibrary.GridRowsPerPage = GetStringValue("GridConfig", "RowsPerPage", "500");
                MyLibrary.GridAppendingQueries = GetBool("GridConfig", "AppendingQueries", true); //預設啟用「附加查詢」功能
                MyLibrary.GridSetFocusAfterQuery = GetBool("GridConfig", "SetFocusAfterQuery", false);
                MyLibrary.GridVisualStyle = GetStringValue("GridConfig", "VisualStyle");
                MyLibrary.SetGridZoomFromText(GetStringValue("GridConfig", "Zoom")); //20260531 修改取值方法
                MyLibrary.GridFontName = GetStringValue("GridConfig", "FontName");
                MyLibrary.SetGridFontSizeFromText(GetStringValue("GridConfig", "FontSize")); //20260531 修改取值方法
                MyLibrary.GridSheetName = GetStringValue("GridConfig", "SheetName");
                MyLibrary.GridHeadingForeColor = GetStringValue("GridConfig", "HeadingForeColor");
                MyLibrary.GridEvenRowForeColor = GetStringValue("GridConfig", "EvenRowForeColor");
                MyLibrary.GridEvenRowBackColor = GetStringValue("GridConfig", "EvenRowBackColor");
                MyLibrary.GridOddRowForeColor = GetStringValue("GridConfig", "OddRowForeColor");
                MyLibrary.GridOddRowBackColor = GetStringValue("GridConfig", "OddRowBackColor");
                MyLibrary.GridHighlightForeColor = GetStringValue("GridConfig", "HighlightForeColor");
                MyLibrary.GridHighlightBackColor = GetStringValue("GridConfig", "HighlightBackColor");
                MyLibrary.GridSelectedForeColor = GetStringValue("GridConfig", "SelectedForeColor");
                MyLibrary.GridSelectedBackColor = GetStringValue("GridConfig", "SelectedBackColor");
                MyLibrary.RowSizing = GetStringValue("GridConfig", "RowResizing");
                MyGlobal.RowSize = TextHelper.GetValueFromDictionary(MyGlobal.dicRowSizing, MyLibrary.RowSizing);
                MyLibrary.GridInteractionDirection = GetStringValue("GridConfig", "Direction");
                GridHelper.Direction = TextHelper.GetValueFromDictionary(MyGlobal.dicDirection, MyLibrary.GridInteractionDirection);
                MyLibrary.GridExcelFileName = GetStringValue("GridConfig", "ExcelFilename");
                MyLibrary.GridExcelSaveAsType = GetStringValue("GridConfig", "ExcelSaveAsType", "Excel 2007 (*.xlsx)");
                MyLibrary.GridExcelWorksheetName = GetStringValue("GridConfig", "ExcelWorksheetName", "data");
                MyLibrary.GridCSVDelimiters = GetStringValue("GridConfig", "CSVDelimiters", "Comma");
                MyGlobal.CsvDelimiters = TextHelper.GetValueFromDictionary(MyGlobal.dicCsvDelimiters, MyLibrary.GridCSVDelimiters);
                MyLibrary.GridEncoding = GetStringValue("GridConfig", "Encoding", "UTF-8");
                MyLibrary.GridExcelAutoOpen = GetBool("GridConfig", "ExcelAutoOpen", true);
                MyLibrary.GridExcelAutoColumnResize = GetBool("GridConfig", "ExcelAutoColumnResize", true);
                MyLibrary.GridExcelCustom = GetBool("GridConfig", "ExcelCustom", false);
                MyLibrary.GridExcelHeadingBackColor = GetStringValue("GridConfig", "ExcelHeadingBackColor", "LightSkyBlue");
                MyLibrary.GridExcelEvenRowBackColor = GetStringValue("GridConfig", "ExcelEvenRowBackColor", "White");
                MyLibrary.GridExcelOddRowBackColor = GetStringValue("GridConfig", "ExcelOddRowBackColor", "LightYellow");
                MyLibrary.GridExcelFontName = GetStringValue("GridConfig", "ExcelFontName", "Consolas");
                MyLibrary.GridExcelFontSize = GetStringValue("GridConfig", "ExcelFontSize", "12");
                MyLibrary.GridExcelRowHeight = GetStringValue("GridConfig", "ExcelRowHeight", "20");
            }

            void LoadKeywordsConfig()
            {
                //載入 Keywords 設定值
                MyLibrary.KeywordsOperatorKeywords = GetStringText("KeywordsConfig", "OperatorKeywords");
                MyLibrary.KeywordsUserDefinedKeywords = GetStringText("KeywordsConfig", "UserDefinedKeywords");
                MyLibrary.KeywordsBuiltInFunctions = GetStringText("KeywordsConfig", "BuiltInFunctions");
                MyLibrary.KeywordsBuiltInKeywords = GetStringText("KeywordsConfig", "BuiltInKeywords");

                //20250525 因 bug 因素，導致關鍵字可能被清空，此處再次檢查並視結果新增預設關鍵字
                if (string.IsNullOrEmpty(MyLibrary.KeywordsOperatorKeywords))
                {
                    AddOperatorKeywords(); //LoadDefaultSetting, 因空值而主動添加
                }

                if (string.IsNullOrEmpty(MyLibrary.KeywordsBuiltInFunctions))
                {
                    AddBuiltInFunctionsKeywords(); //LoadDefaultSetting, 因空值而主動添加
                }

                if (string.IsNullOrEmpty(MyLibrary.KeywordsBuiltInKeywords))
                {
                    AddBuiltInKeywords(); //LoadDefaultSetting, 因空值而主動添加
                }
            }

            void LoadSql2CodeConfig()
            {
                //載入 SQL to Code 設定值
                MyLibrary.SqlToCodeSqlVariableName = GetStringValue("SQL2CodeConfig", "SqlVariableName");

                if (string.IsNullOrEmpty(MyLibrary.SqlToCodeSqlVariableName))
                {
                    MyLibrary.SqlToCodeSqlVariableName = GetStringValue("SQL2CodeConfig", "VariableName");

                    if (string.IsNullOrEmpty(MyLibrary.SqlToCodeSqlVariableName))
                    {
                        JasonQueryRepository.UpdateSetting("SQL2CodeConfig", "SqlVariableName", "sql");
                    }
                    else
                    {
                        JasonQueryRepository.UpdateSetting("SQL2CodeConfig", "SqlVariableName", MyLibrary.SqlToCodeSqlVariableName);
                    }
                }

                MyLibrary.SqlToCodeStringBuilderVariableName = GetStringValue("SQL2CodeConfig", "StringBuilderVariableName");
            }

            void LoadSqlFormatterMetaConfig()
            {
                //載入 SQL Formatter 設定值
                MyLibrary.SqlFormatterIndentSize = GetInt("SQLFormatterConfig", "IndentSize", 4);
                MyLibrary.SqlFormatterMaxLineWidth = GetInt("SQLFormatterConfig", "MaxLineWidth", 999);
                MyLibrary.SqlFormatterBlankLinesBetweenStatements = GetInt("SQLFormatterConfig", "BlankLinesBetweenStatements", 1);
                MyLibrary.SqlFormatterListItemsPerLine = GetInt(SqlFormatterSettingsContract.SectionName, SqlFormatterSettingsContract.ListItemsPerLineSettingName, SqlFormatOptions.DefaultListItemsPerLine);
                MyLibrary.SqlFormatterConvertCaseForKeywords = GetBool("SQLFormatterConfig", "ConvertCaseForKeywords", true);
                MyLibrary.SqlFormatterConvertCaseForKeywordsCase = GetInt("SQLFormatterConfig", "ConvertCaseForKeywordsCase", 1);

                var providerKind = DataSourceTypeMapper.ToDatabaseProviderKind(_currentSourceType);

                MyLibrary.SqlFormatterEngine = SqlFormatterEnginePreferenceResolver.Parse
                (
                    providerKind,
                    GetStringValue("SQLFormatterConfig", "EngineKind", SqlFormatterEngineKind.Unknown.ToString())
                );
            }

            void LoadGenerateSqlConfig()
            {
                //載入 Generate SQL 預設值
                MyLibrary.GenerateSqlNumbers = GetInt("GenerateSQLConfig", "Numbers", 5);
            }

            void LoadMainFormIconStyle()
            {
                //20241207 最後要再單獨撈取 Icon 的設定值
                sbSql.Clear();
                sbSql.AppendLine("SELECT * FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
                sbSql.AppendLine("   AND AttributeKey = 'GeneralConfig'");
                sbSql.Append("   AND AttributeName = 'MainFormIconStyle'");

                sql = sbSql.ToString();

                var dtTemp = JasonQueryRepository.ExecQuery(sql);

                int.TryParse(dtTemp?.Rows.Count > 0 ? dtTemp.Rows[0]["AttributeValue"].ToString() : "0", out AppConfigHelper.MainFormIconStyle); //20240210 預設值為第 0 組圖示

                if (AppConfigHelper.MainFormIconStyle < 0 || AppConfigHelper.MainFormIconStyle > 9)
                {
                    AppConfigHelper.MainFormIconStyle = 0;
                }

                //20240107 根據資料庫顯示不同的圖示 (主要體現在主畫面、工作列)
                var iconMapping = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
                    {
                        { "Oracle", "Oracle" },
                        { "PostgreSQL", "PostgreSQL" },
                        { "SQL Server", "SQL Server" },
                        { "MySQL", "MySQL" },
                        { "MySQL/MariaDB", "MySQL" },
                        { "SQLite", "SQLite" },
                        { "SQLCipher", "SQLite" }
                    };

                if (iconMapping.TryGetValue(DatabaseSqlExecutor.DataSourceDisplayName, out var iconKey))
                {
                    var iconName = $"{iconKey} {AppConfigHelper.MainFormIconStyle} 16x16.ico";

                    Icon = IconManager.GetIcon(MyGlobal.IconLibrary, iconName);
                }
            }
        }

        private void AddBuiltInFunctionsKeywords()
        {
            var sql = string.Empty;
            var sbSql = new StringBuilder();
            var keywordsBuiltInFunctions = string.Empty;
            var postgreSqlBuiltInFunctionsKeywords = "abbrev abs acos age area array_agg array_append array_cat array_dims array_fill array_length array_lower array_ndims array_prepend array_to_string array_upper ascii asin atan atan2 avg bit_and bit_length bit_or bool_and bool_or box broadcast btrim cbrt ceil ceiling center char_length chr circle clock_timestamp coalesce col_description concat concat_ws convert convert_from convert_to corr cos cot count covar_pop covar_samp cume_dist current_catalog current_database current_date current_query current_schema current_schemas current_setting current_time current_timestamp current_user currval cursor_to_xml cursor_to_xmlschema database_to_xml database_to_xml_and_xmlschema database_to_xmlschema date_part date_trunc decode degrees dense_rank diameter div encode enum_first enum_last enum_range every exists exp extract family first_value floor format format_type generate_series generate_subscripts get_bit get_byte get_current_ts_config greatest has_any_column_privilege has_column_privilege has_database_privilege has_foreign_data_wrapper_privilege has_function_privilege has_language_privilege has_schema_privilege has_sequence_privilege has_server_privilege has_table_privilege has_tablespace_privilege height host hostmask inet_client_addr inet_client_port inet_server_addr inet_server_port initcap isclosed isfinite isopen justify_days justify_hours justify_interval lag last_value lastval lead least left length ln localtime localtimestamp log lower lpad lseg ltrim masklen max md5 min mod netmask network nextval now npoints nth_value ntile nullif numnode obj_description octet_length overlay path pclose percent_rank pg_advisory_lock pg_advisory_lock_shared pg_advisory_unlock pg_advisory_unlock_all pg_advisory_unlock_shared pg_advisory_xact_lock pg_advisory_xact_lock_shared pg_backend_pid pg_cancel_backend pg_client_encoding pg_collation_is_visible pg_column_size pg_conf_load_time pg_conversion_is_visible pg_create_restore_point pg_current_xlog_insert_location pg_current_xlog_location pg_database_size pg_describe_object pg_function_is_visible pg_get_constraintdef pg_get_expr pg_get_function_arguments pg_get_function_identity_arguments pg_get_function_result pg_get_functiondef pg_get_indexdef pg_get_keywords pg_get_ruledef pg_get_serial_sequence pg_get_triggerdef pg_get_userbyid pg_get_viewdef pg_has_role pg_indexes_size pg_is_in_recovery pg_is_other_temp_schema pg_is_xlog_replay_paused pg_last_xact_replay_timestamp pg_last_xlog_receive_location pg_last_xlog_replay_location pg_listening_channels pg_ls_dir pg_my_temp_schema pg_opclass_is_visible pg_operator_is_visible pg_options_to_table pg_postmaster_start_time pg_read_binary_file pg_read_file pg_relation_filenode pg_relation_filepath pg_relation_size pg_reload_conf pg_rotate_logfile pg_size_pretty pg_sleep pg_start_backup pg_stat_file pg_stop_backup pg_switch_xlog pg_table_is_visible pg_table_size pg_tablespace_databases pg_tablespace_size pg_terminate_backend pg_total_relation_size pg_try_advisory_lock pg_try_advisory_lock_shared pg_try_advisory_xact_lock pg_try_advisory_xact_lock_shared pg_ts_config_is_visible pg_ts_dict_is_visible pg_ts_parser_is_visible pg_ts_template_is_visible pg_type_is_visible pg_typeof pg_xlog_replay_pause pg_xlog_replay_resume pg_xlogfile_name pg_xlogfile_name_offset pi plainto_tsquery point polygon popen position power query_to_xml query_to_xml_and_xmlschema query_to_xmlschema querytree quote_ident quote_literal quote_nullable radians radius random rank regexp_matches regexp_replace regexp_split_to_array regexp_split_to_table regr_avgx regr_avgy regr_count regr_intercept regr_r2 regr_slope regr_sxx regr_sxy regr_syy repeat replace reverse right round row_number rpad rtrim schema_to_xml schema_to_xml_and_xmlschema schema_to_xmlschema session_user set_bit set_byte set_config set_masklen setseed setval setweight shobj_description sign sin split_part sqrt statement_timestamp stddev stddev_pop stddev_samp string_agg string_to_array strip strpos substr substring sum table_to_xml table_to_xml_and_xmlschema table_to_xmlschema tan text timeofday to_ascii to_char to_date to_hex to_number to_timestamp to_tsquery to_tsvector transaction_timestamp translate trim trunc ts_debug ts_headline ts_lexize ts_parse ts_rank ts_rank_cd ts_rewrite ts_stat ts_token_type tsvector_update_trigger tsvector_update_trigger_column txid_current txid_current_snapshot txid_snapshot_xip txid_snapshot_xmax txid_snapshot_xmin txid_visible_in_snapshot unnest upper user var_pop var_samp variance version width width_bucket xip_list xmax xmin xml_is_well_formed xml_is_well_formed_content xml_is_well_formed_document xmlagg xmlcomment xmlconcat xmlelement xmlexists xmlforest xmlpi xmlroot xpath array_position array_positions array_remove array_replace array_sample array_shuffle cardinality date_bin gen_random_uuid json_agg json_array json_arrayagg json_array_elements json_array_elements_text json_build_array json_build_object json_each json_each_text json_extract_path json_extract_path_text json_object json_object_agg json_objectagg json_populate_record json_strip_nulls json_to_record jsonb_agg jsonb_array_elements jsonb_array_elements_text jsonb_build_array jsonb_build_object jsonb_each jsonb_each_text jsonb_extract_path jsonb_extract_path_text jsonb_insert jsonb_object_agg jsonb_path_exists jsonb_path_query jsonb_path_query_array jsonb_path_query_first jsonb_populate_record jsonb_pretty jsonb_set jsonb_set_lax jsonb_strip_nulls jsonb_to_record jsonb_typeof jsonb_array_length json_array_length pg_current_wal_flush_lsn pg_current_wal_insert_lsn pg_current_wal_lsn pg_last_wal_receive_lsn pg_last_wal_replay_lsn pg_wal_lsn_diff regexp_count regexp_instr regexp_like regexp_substr uuidv4 ";
            var keywordsMySqlBuiltInFunctions = "abs acos adddate addtime aes_decrypt aes_encrypt any_value ascii asin atan atan2 avg benchmark bin bin_to_uuid bit_and bit_count bit_length bit_or bit_xor cast ceil ceiling char char_length character_length coalesce collation compress concat concat_ws connection_id conv convert convert_tz cos cot count crc32 cume_dist curdate current_date current_role current_time current_timestamp current_user curtime database date date_add date_format date_sub datediff day dayname dayofmonth dayofweek dayofyear degrees dense_rank elt exp export_set extract extractvalue field find_in_set first_value floor format found_rows from_base64 from_days from_unixtime get_format get_lock greatest group_concat grouping hex hour if ifnull inet6_aton inet6_ntoa inet_aton inet_ntoa instr interval is_free_lock is_used_lock isnull json_array json_array_append json_array_insert json_contains json_contains_path json_depth json_extract json_insert json_keys json_length json_merge_patch json_object json_overlaps json_pretty json_quote json_remove json_replace json_schema_valid json_search json_set json_table json_type json_unquote json_valid lag last_day last_insert_id last_value lcase lead least left length ln load_file localtime localtimestamp locate log log10 log2 lower lpad ltrim make_set makedate maketime max md5 microsecond mid min minute mod month monthname now nth_value ntile nullif oct octet_length ord percent_rank pi position pow power quarter quote radians rand rank regexp_instr regexp_like regexp_replace regexp_substr release_lock repeat replace reverse right round row_count row_number rpad rtrim schema sec_to_time second session_user sha1 sha2 sign sin sleep soundex space sqrt std stddev stddev_pop stddev_samp str_to_date strcmp substr substring substring_index sum sysdate system_user tan time time_format time_to_sec timediff timestamp timestampadd timestampdiff to_base64 to_days to_seconds trim truncate ucase uncompress uncompressed_length unhex unix_timestamp upper user utc_date utc_time utc_timestamp uuid uuid_short uuid_to_bin var_pop var_samp variance version week weekday weekofyear year ";
            var keywordsSqlServerBuiltInFunctions = "abs acos app_name applock_mode applock_test ascii asin assemblyproperty atan atn2 avg binary_checksum cast ceiling certencoded certprivatekey char charindex checksum checksum_agg choose coalesce col_length col_name columnproperty compress concat concat_ws connectionproperty context_info convert cos cot count count_big cume_dist current_request_id current_timestamp current_transaction_id current_user cursor_status database_principal_id databasepropertyex datalength date_trunc dateadd datediff datediff_big datefromparts datename datepart datetime2fromparts datetimefromparts datetimeoffsetfromparts day db_id db_name decompress degrees dense_rank difference eomonth error_line error_message error_number error_procedure error_severity error_state exp file_id file_idex file_name filegroup_id filegroup_name filegroupproperty fileproperty first_value floor format formatmessage fulltextcatalogproperty fulltextserviceproperty get_filestream_transaction_context getansinull getdate getutcdate greatest grouping grouping_id has_perms_by_name hashbytes host_id host_name iif index_col indexkey_property indexproperty is_member is_rolemember is_srvrolemember isdate isjson isnull isnumeric json_modify json_query json_value lag last_value lead least left len log log10 lower ltrim max min min_active_rowversion month nchar newid newsequentialid ntile nullif object_definition object_id object_name object_schema_name objectproperty objectpropertyex opendatasource openjson openquery openrowset openxml original_db_name original_login parse parsename patindex percent_rank percentile_cont percentile_disc permissions pi power pwdcompare pwdencrypt quotename radians rand rank replace replicate reverse right round row_number rowcount_big rtrim schema_id schema_name scope_identity serverproperty session_context session_user sign sin smalldatetimefromparts soundex sp_helplanguage space sqrt square stats_date stdev stdevp str string_agg string_escape string_split stuff substring sum suser_id suser_name suser_sid suser_sname switchoffset sysdatetime sysdatetimeoffset system_user sysutcdatetime tan textptr textvalid timefromparts todatetimeoffset translate trim try_cast try_convert try_parse type_id type_name typeproperty unicode upper user_id user_name var variance varp xact_state year ";
            var keywordsOracleBuiltInFunctions = "ABS ACOS ADD_MONTHS APPENDCHILDXML ASCII ASCIISTR ASIN ATAN ATAN2 AVG BFILENAME BIN_TO_NUM BITAND CARDINALITY CASE CAST CEIL CHARTOROWID CHR CLUSTER_ID CLUSTER_PROBABILITY CLUSTER_SET COALESCE COLLECT COMPOSE CONCAT CONVERT CORR CORR_K CORR_S COS COSH COUNT COVAR_POP COVAR_SAMP CUME_DIST CURRENT_DATE CURRENT_TIMESTAMP CV DBTIMEZONE DECODE DECOMPOSE DELETEXML DENSE_RANK DEPTH DEREF DUMP EMPTY_BLOB EMPTY_CLOB EXISTSNODE EXP EXTRACT EXTRACTVALUE FEATURE_ID FEATURE_SET FEATURE_VALUE FIRST FIRST_VALUE FLOOR FROM_TZ GREATEST GROUP_ID GROUPING GROUPING_ID HEXTORAW INITCAP INSERTCHILDXML INSERTXMLBEFORE INSTR INSTR2 INSTR4 INSTRB INSTRC ITERATION_NUMBER LAG LAST LAST_DAY LAST_VALUE LEAD LEAST LENGTH LENGTH2 LENGTH4 LENGTHB LENGTHC LISTAGG LN LNNVL LOCALTIMESTAMP LOG LOWER LPAD LTRIM MAKE_REF MAX MEDIAN MIN MOD MONTHS_BETWEEN NANVL NCHR NEW_TIME NEXT_DAY NLS_CHARSET_DECL_LEN NLS_CHARSET_ID NLS_CHARSET_NAME NLS_INITCAP NLS_LOWER NLS_UPPER NLSSORT NTH_VALUE NTILE NULLIF NUMTODSINTERVAL NUMTOYMINTERVAL NVL NVL2 ORA_HASH PATH PERCENT_RANK PERCENTILE_CONT PERCENTILE_DISC POWER POWERMULTISET POWERMULTISET_BY_CARDINALITY PREDICTION PREDICTION_COST PREDICTION_DETAILS PREDICTION_PROBABILITY PREDICTION_SET PRESENTNNV PRESENTV PREVIOUS RANK RATIO_TO_REPORT RAWTOHEX RAWTONHEX REF REFTOHEX REGEXP_COUNT REGEXP_INSTR REGEXP_REPLACE REGEXP_SUBSTR REGR_AVGX REGR_AVGY REGR_COUNT REGR_INTERCEPT REGR_R2 REGR_SLOPE REGR_SXX REGR_SYY REMAINDER REPLACE ROUND ROW_NUMBER ROWIDTOCHAR ROWIDTONCHAR ROWNUM RPAD RTRIM SCN_TO_TIMESTAMP SESSIONTIMEZONE SIGN SIN SINH SOUNDEX SQRT STATS_BINOMIAL_TEST STATS_CROSSTAB STATS_F_TEST STATS_KS_TEST STATS_MODE STATS_MW_TEST STATS_ONE_WAY_ANOVA STATS_T_TEST_INDEP STATS_T_TEST_INDEPU STATS_T_TEST_ONE STATS_T_TEST_PAIRED STATS_WSR_TEST STDDEV STDDEV_POP STDDEV_SAMP SUBSTR SUM SYS_CONNECT_BY_PATH SYS_CONTEXT SYS_DBURIGEN SYS_EXTRACT_UTC SYS_GUID SYS_TYPEID SYS_XMLAGG SYS_XMLGEN SYSDATE SYSTIMESTAMP TAN TANH TIMESTAMP_TO_SCN TO_BINARY_DOUBLE TO_BINARY_FLOAT TO_CHAR TO_CLOB TO_DATE TO_DSINTERVAL TO_LOB TO_MULTI_BYTE TO_NCLOB TO_NUMBER TO_SINGLE_BYTE TO_TIMESTAMP TO_TIMESTAMP_TZ TO_YMINTERVAL TRANSLATE TREAT TRIM TRUNC TZ_OFFSET UID UNISTR UPDATEXML UPPER USER USERENV VALUE VAR_POP VAR_SAMP VARIANCE VSIZE WIDTH_BUCKET XMLAGG XMLCDATA XMLCOLATTVAL XMLCOMMENT XMLCONCAT XMLFOREST XMLPARSE XMLPI XMLQUERY XMLROOT XMLSEQUENCE XMLSERIALIZE XMLTABLE XMLTRANSFORM ";

            sbSql.AppendLine("DELETE FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'KeywordsConfig'");
            sbSql.Append("   AND AttributeName = 'BuiltInFunctions'");

            sql = sbSql.ToString();
            JasonQueryRepository.ExecNonQuery(sql);

            switch (_currentSourceType)
            {
                case DataSourceType.PostgreSql: //20231017 部份關鍵字不一樣，獨立出來
                    {
                        keywordsBuiltInFunctions = postgreSqlBuiltInFunctionsKeywords;
                        break;
                    }
                case DataSourceType.MySql:
                    {
                        keywordsBuiltInFunctions = keywordsMySqlBuiltInFunctions;
                        break;
                    }
                case DataSourceType.SqlServer: //20200308 部份關鍵字不一樣，獨立出來，並改為小寫
                    {
                        keywordsBuiltInFunctions = keywordsSqlServerBuiltInFunctions;
                        break;
                    }
                default: //Oracle
                    {
                        keywordsBuiltInFunctions = keywordsOracleBuiltInFunctions;
                        break;
                    }
            }

            sbSql.Clear();
            sbSql.AppendLine("INSERT INTO SystemConfig");
            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeText, AttributeDate)");
            sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'KeywordsConfig', 'BuiltInFunctions', '{keywordsBuiltInFunctions}', '{MyGlobal.DateTimeNow()}')");

            sql = sbSql.ToString();
            JasonQueryRepository.ExecNonQuery(sql);

            MyLibrary.KeywordsBuiltInFunctions = keywordsBuiltInFunctions;
        }

        private void AddBuiltInKeywords()
        {
            var sql = string.Empty;
            var sbSql = new StringBuilder();
            var builtInKeywords = string.Empty;
            var oracleBuiltInKeywords = "ABORT ACCEPT ACCESS ADD ADMIN AFTER ALL ALLOCATE ALTER ANALYZE AND ANY ARCHIVE ARCHIVELOG ARRAY ARRAYLEN AS ASC ASSERT ASSIGN AT AUDIT AUTHORIZATION AVG BACKUP BASE_TABLE BECOME BEFORE BEGIN BETWEEN BINARY_INTEGER BLOCK BODY BOOLEAN BY CACHE CANCEL CASCADE CASE CHANGE CHAR CHAR_BASE CHARACTER CHECK CHECKPOINT CLOSE CLUSTER CLUSTERS COBOL COLAUTH COLUMN COLUMNS COMMENT COMMIT COMPILE COMPRESS CONNECT CONSTANT CONSTRAINT CONSTRAINTS CONTENTS CONTINUE CONTROLFILE COUNT CRASH CREATE CURRENT CURRVAL CURSOR CYCLE DATA_BASE DATABASE DATAFILE DATE DBA DEBUGOFF DEBUGON DEC DECIMAL DECLARE DEFAULT DEFINITION DELAY DELETE DELTA DESC DIGITS DISABLE DISMOUNT DISPOSE DISTINCT DO DOUBLE DROP DUMP EACH ELSE ELSIF ENABLE END ENTRY ESCAPE EVENTS EXCEPT EXCEPTION EXCEPTION_INIT EXCEPTIONS EXCLUSIVE EXEC EXECUTE EXISTS EXIT EXPLAIN EXTENT EXTERNALLY FETCH FILE FLOAT FLUSH FOR FORCE FOREIGN FORM FORTRAN FOUND FREELIST FREELISTS FROM FUNCTION GENERIC GO GOTO GRANT GROUP GROUPING GROUPS HAVING IDENTIFIED IF IMMEDIATE IN INCLUDING INCREMENT INDEX INDEXES INDICATOR INITIAL INITRANS INSERT INSTANCE INT INTEGER INTERSECT INTO IS KEY LANGUAGE LAYER LEVEL LIKE LIMITED LINK LISTS LOCK LOGFILE LONG LOOP MANAGE MANUAL MAX MAXDATAFILES MAXEXTENTS MAXINSTANCES MAXLOGFILES MAXLOGHISTORY MAXLOGMEMBERS MAXTRANS MAXVALUE MIN MINEXTENTS MINUS MINVALUE MLSLABEL MOD MODE MODIFY MODULE MOUNT NATURAL NEW NEXT NEXTVAL NOARCHIVELOG NOAUDIT NOCACHE NOCOMPRESS NOCYCLE NOMAXVALUE NOMINVALUE NONE NOORDER NORESETLOGS NORMAL NOSORT NOT NOTFOUND NOWAIT NULL NUMBER NUMBER_BASE NUMERIC OF OFF OFFLINE OLD ON ONLINE ONLY OPEN OPTIMAL OPTION OR ORDER OTHERS OUT OWN PACKAGE PARALLEL PARTITION PCTFREE PCTINCREASE PCTUSED PLAN PLI POSITIVE PRAGMA PRECISION PRIMARY PRIOR PRIVATE PRIVILEGES PROCEDURE PROFILE PUBLIC QUOTA RAISE RANGE RAW READ REAL RECORD RECOVER REFERENCES REFERENCING RELEASE REMR RENAME RESETLOGS RESOURCE RESTRICTED RETURN REUSE REVERSE REVOKE ROLE ROLES ROLLBACK ROW ROWID ROWLABEL ROWNUM ROWS ROWTYPE RUN SAVEPOINT SCHEMA SCN SECTION SEGMENT SELECT SEPARATE SEQUENCE SESSION SET SHARE SHARED SIZE SMALLINT SNAPSHOT SOME SORT SPACE SQL SQLBUF SQLCODE SQLERRM SQLERROR SQLSTATE START STATEMENT STATEMENT_ID STATISTICS STDDEV STOP STORAGE SUBTYPE SUCCESSFUL SUM SWITCH SYNONYM SYSDATE SYSTEM TABAUTH TABLE TABLES TABLESPACE TASK TEMPORARY TERMINATE THEN THREAD TIME TO TRACING TRANSACTION TRIGGER TRIGGERS TRUNCATE TYPE UID UNDER UNION UNIQUE UNLIMITED UNTIL UPDATE USE USER USING VALIDATE VALUES VARCHAR VARCHAR2 VARIANCE VIEW VIEWS WHEN WHENEVER WHERE WHILE WITH WITHIN WORK WRITE XOR FALSE TRUE AUTHID BULK COLLATE CONNECT_BY_ISCYCLE CONNECT_BY_ISLEAF CONNECT_BY_ROOT DAY DETERMINISTIC DUAL FLASHBACK FORALL FULL HIERARCHY IDENTITY LOCAL MATERIALIZED MERGE OBJECT OFFSET OVER PIPELINED RESULT_CACHE RETURNING TIMESTAMP VIRTUAL XMLTYPE ";
            var postgreSqlBuiltInKeywordsKeywords = "abort absent absolute access according action add admin after aggregate all allocate also alter always analyse analyze and any are array array_max_cardinality as asc asensitive assertion assignment asymmetric at atomic attribute attributes authorization backward base64 before begin begin_frame begin_partition bernoulli between bigint binary bit blob blocked bom boolean both breadth by bytea cache call called cardinality cascade cascaded case cast catalog catalog_name chain char character characteristics characters character_length character_set_catalog character_set_name character_set_schema check checkpoint class class_origin clob close cluster cobol collate collation collation_catalog collation_name collation_schema collect column columns column_name command_function command_function_code comment comments commit committed concurrently condition condition_number configuration conflict connect connection connection_name constraint constraints constraint_catalog constraint_name constraint_schema constructor contains content continue control conversion copy corresponding cost create cross csv cube current current_default_transform_group current_path current_role current_row current_transform_group_for_type cursor cursor_name cycle data database datalink date datetime_interval_code datetime_interval_precision day db deallocate dec decimal declare default defaults deferrable deferred defined definer degree delete delimiter delimiters depends depth deref derived desc describe descriptor deterministic diagnostics dictionary disable discard disconnect dispatch distinct dlnewcopy dlpreviouscopy dlurlcomplete dlurlcompleteonly dlurlcompletewrite dlurlpath dlurlpathonly dlurlpathwrite dlurlscheme dlurlserver dlvalue do document domain double drop dynamic dynamic_function dynamic_function_code each element else empty enable encoding encrypted end end_frame end_partition enforced enum equals escape event except exception exclude excluding exclusive exec execute explain expression extension external false fetch file filter final first flag float following for force foreign fortran forward found frame_row free freeze from fs full function functions fusion general generated get global go goto grant granted group grouping groups handler having header hex hierarchy hold hour id identity if ignore ilike immediate immediately immutable implementation implicit import in including increment indent index indexes indicator inherit inherits initially inline inner inout input insensitive insert instance instantiable instead int integer integrity intersect intersection interval into invoker is isnull isolation join key key_member key_type label language large last lateral leading leakproof level library like like_regex limit link listen load local location locator lock locked logged map mapping match matched materialized maxvalue max_cardinality member merge message_length message_octet_length message_text method minute minvalue mode modifies module month more move multiset mumps name names namespace national natural nchar nclob nesting new next nfc nfd nfkc nfkd nil no none normalize normalized not nothing notify notnull nowait null nullable nulls number numeric object occurrences_regex octets of off offset oids old on only open operator option options or order ordering ordinality others out outer output over overlaps overriding owned owner pad parallel parameter parameter_mode parameter_name parameter_ordinal_position parameter_specific_catalog parameter_specific_name parameter_specific_schema parser partial partition pascal passing passthrough password percent percentile_cont percentile_disc period permission placing plans pli policy portion position_regex precedes preceding precision prepare prepared preserve primary prior privileges procedural procedure program public quote range read reads real reassign recheck recovery recursive ref references referencing refresh reindex relative release rename repeatable replica requiring reset respect restart restore restrict result return returned_cardinality returned_length returned_octet_length returned_sqlstate returning returns revoke role rollback rollup routine routine_catalog routine_name routine_schema row rows row_count rule savepoint scale schema schema_name scope scope_catalog scope_name scope_schema scroll search second section security select selective self sensitive sequence sequences serializable server server_name session set setof sets share show similar simple size skip smallint snapshot some source space specific specifictype specific_name sql sqlcode sqlerror sqlexception sqlstate sqlwarning stable standalone start state statement static statistics stdin stdout storage strict structure style subclass_origin submultiset substring_regex succeeds symmetric sysid system system_time system_user table tables tablesample tablespace table_name temp template temporary then ties time timestamp timezone_hour timezone_minute to token top_level_count trailing transaction transactions_committed transactions_rolled_back transaction_active transform transforms translate_regex translation treat trigger trigger_catalog trigger_name trigger_schema trim_array true truncate trusted type types uescape unbounded uncommitted under unencrypted union unique unknown unlink unlisten unlogged unnamed until untyped update uri usage use user_defined_type_catalog user_defined_type_code user_defined_type_name user_defined_type_schema using vacuum valid validate validator value values value_of varbinary varchar variadic varying verbose versioning view views volatile when whenever where whitespace window with within without work wrapper write xml xmlattributes xmlbinary xmlcast xmldeclaration xmldocument xmliterate xmlnamespaces xmlparse xmlquery xmlschema xmlserialize xmltable xmltext xmlvalidate year yes zone attach detach json jsonb oid placement publication serial subscription timestamptz timetz ";
            var sqlServerBuiltInKeywords = "add all alter and any apply as asc authorization backup begin between bigint binary bit break browse bulk by cascade case catch char character check checkpoint close clustered coalesce collate column commit compute constraint contains containstable continue convert create cross current current_date current_time current_timestamp current_user cursor database date datetime datetime2 datetimeoffset dbcc deallocate dec decimal declare default delete deny desc disk distinct distributed double drop dump else end errlvl escape except exec execute exists exit external fetch file fillfactor float for foreign freetext freetexttable from full function geography geometry go goto grant group having hierarchyid holdlock identity identity_insert identitycol if image in index inner insert int integer intersect into is isolation join key kill language left like lineno load merge money national nchar nocheck nonclustered not ntext null nullif numeric nvarchar of off offset offsets on open opendatasource openquery openrowset openxml option or order outer output over partition percent pivot plan precision primary print proc procedure public raiserror range read readpast readtext real reconfigure recursive references replication restore restrict return returns revert revoke right role rollback row rowcount rowguidcol rowlock rows rowversion rule save savepoint schema securityaudit select semantickeyphrasetable semanticsimilaritydetailstable semanticsimilaritytable serializable session_user set setuser shutdown smalldatetime smallint smallmoney snapshot some sql_variant statistics sysname system_user table tablesample tablock tablockx text textsize then throw time timestamp tinyint to top tran transaction trigger truncate try try_convert tsequal type union unique uniqueidentifier unpivot update updatetext updlock use user using values varbinary varchar varying view waitfor when where while with within work writetext xlock xml ";
            var mySqlBuiltInKeywords = "absent accessible action add admin after aggregate alter always analyze array as asc asensitive at attribute auto_increment before begin bernoulli bigint binary binlog bit blob bool boolean both by cache call cascade cascaded case catalog_name chain change char character check checksum class_origin close collate column column_name columns comment commit committed condition connection constraint constraint_catalog constraint_name constraint_schema contains continue create cube current cursor cursor_name data databases date datetime day_hour day_microsecond day_minute day_second deallocate dec decimal declare default definer delayed delete desc describe deterministic diagnostics disable discard distinct distinctrow div do double drop dual dynamic each else elseif empty enable end enforced engine enum escape escaped event events every except exclude execute explain external false fetch file filter first float following for force foreign found from full function general generated get global grant group groups handler having header high_priority host hour_microsecond hour_minute hour_second ignore import index indexes infile inout insensitive insert instance int integer intersect into invoker io_after_gtids isolation iterate json key keys kill language last lateral leading leave level library limit linear lines load local lock locked long longblob longtext loop low_priority master match maxvalue mediumblob mediumint mediumtext member merge message_text middleint minute_microsecond minute_second mode modifies name names national natural nchar new next no no_write_to_binlog none nowait nulls number numeric nvarchar of off offset old on only open optimize option optionally options order ordinality others out outfile over owner parallel parser partial partition partitions password path point polygon precedes preceding precision prepare preserve primary privileges procedure purge random range read reads real recursive references regexp release rename repeatable replica require reset resignal respect restart restore restrict return returned_sqlstate returning returns revoke rlike role rollback rollup routine row rows savepoint schema_name schemas second_microsecond security select sensitive separator serializable server session set share show signal simple skip smallint snapshot source spatial specific sql sqlexception sqlstate sqlwarning ssl start starting storage stored straight_join subclass_origin system table table_name tables tablesample tablespace temporary terminated text then ties time tinyblob tinyint tinytext to trailing transaction trigger true type types unbounded uncommitted undo union unique unknown unlock unsigned until update uri usage use using value values varbinary varchar variables varying view virtual when where while window with without work wrapper write xml xor year_month zerofill zone ";

            sbSql.AppendLine("DELETE FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'KeywordsConfig'");
            sbSql.Append("   AND AttributeName = 'BuiltInKeywords'");

            sql = sbSql.ToString();
            JasonQueryRepository.ExecNonQuery(sql);

            switch (_currentSourceType)
            {
                case DataSourceType.PostgreSql: //20231017 部份關鍵字不一樣，獨立出來
                    {
                        builtInKeywords = postgreSqlBuiltInKeywordsKeywords;
                        break;
                    }
                case DataSourceType.MySql:
                    {
                        builtInKeywords = mySqlBuiltInKeywords;
                        break;
                    }
                case DataSourceType.SqlServer: //20200308 部份關鍵字不一樣，獨立出來，並改為小寫
                    {
                        builtInKeywords = sqlServerBuiltInKeywords;
                        break;
                    }
                default: //Oracle
                    {
                        builtInKeywords = oracleBuiltInKeywords;
                        break;
                    }
            }

            sbSql.Clear();
            sbSql.AppendLine("INSERT INTO SystemConfig");
            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeText, AttributeDate)");
            sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'KeywordsConfig', 'BuiltInKeywords', '{builtInKeywords}', '{MyGlobal.DateTimeNow()}')");

            sql = sbSql.ToString();
            JasonQueryRepository.ExecNonQuery(sql);

            MyLibrary.KeywordsBuiltInKeywords = builtInKeywords;
        }

        private void AddOperatorKeywords()
        {
            var sql = string.Empty;
            var sbSql = new StringBuilder();
            var operatorKeywords = "all and any between cross exists in inner is join left like not null or outer pivot right some unpivot ( ) *";

            sbSql.AppendLine("DELETE FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'KeywordsConfig'");
            sbSql.Append("   AND AttributeName = 'OperatorKeywords'");

            sql = sbSql.ToString();
            JasonQueryRepository.ExecNonQuery(sql);

            sbSql.Clear();
            sbSql.AppendLine("INSERT INTO SystemConfig");
            sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeName, AttributeText, AttributeDate)");
            sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'KeywordsConfig', 'OperatorKeywords', '{operatorKeywords}', '{MyGlobal.DateTimeNow()}')");

            sql = sbSql.ToString();
            JasonQueryRepository.ExecNonQuery(sql);

            MyLibrary.KeywordsOperatorKeywords = operatorKeywords;
        }

        //A Windows close query is not an interactive application exit.
        //Inspect existing state only; do not process queued notifications or perform DB work.
        private bool CanAcceptWindowsSessionEnding()
        {
            if (!_isFormLoadFinished || _isClosingApplication || _isClosingTabPages || _isFileWatchCheckInProgress
                || IsDisposed || Disposing || InvokeRequired || _sharedSchemaPreviewBinding
                || AppConfigHelper.IsNotCommitYet || TransactionRecoveryState.Current.IsRequired
                || !string.IsNullOrEmpty(MyGlobal.GlobalTemp) || !string.IsNullOrEmpty(MyGlobal.GlobalTemp2)
                || !string.IsNullOrEmpty(MyGlobal.GlobalTemp3) || !string.IsNullOrEmpty(MyGlobal.InfoFromMDIForm))
            {
                return false;
            }

            foreach (TabPage page in tabControl1.TabPages)
            {
                if (page.Control is QueryForm query && (query.IsEditorDirty || !query.CanProcessDatabaseSwitch))
                {
                    return false;
                }

                if (page.Control is SchemaBrowserForm browser && !browser.CanProcessDatabaseSwitch)
                {
                    return false;
                }
            }

            return true;
        }

        private void MainForm_FormClosing(object sender, FormClosingEventArgs e)
        {
            if (e.CloseReason == CloseReason.WindowsShutDown && !CanAcceptWindowsSessionEnding())
            {
                e.Cancel = true;
            }

            if (!e.Cancel && e.CloseReason != CloseReason.WindowsShutDown)
            {
                FlushPendingSharedWorkspaceSplitterPersistence();
            }
        }

        private void MainForm_FormClosed(object sender, FormClosedEventArgs e)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.Close.FormClosed", context: null);

            var closingLocation = Location;

            using (TraceLogger.Time("Performance.UI", "MainForm.Close.DisposeSharedWorkspace", context: null))
            {
                DisposeSharedAutoReplace();
                DisposeSharedSqlNavigator();
                DisposeSharedTabList();
                DisposeSharedLeftPanelHost();

                MessageBoxManager.Unregister();
            }

            //Skip nonessential local DB writes after Windows has confirmed session ending.
            if (e.CloseReason == CloseReason.WindowsShutDown)
            {
                return;
            }

            if (!_mainFormLocationSettingsInitialized)
            {
                return;
            }

            //The loaded location baseline belongs to this Windows account, not a connection profile.
            if (!string.Equals(_mainFormLocationDomainUser, MyGlobal.DomainUser, StringComparison.Ordinal))
            {
                return;
            }

            using (TraceLogger.Time("Performance.UI", "MainForm.Close.SaveWindowLocation", context: null))
            {
                try
                {
                    JasonQueryRepository.WriteMainFormLocationOrThrow
                    (
                        _mainFormLocationDomainUser,
                        _savedMainFormLocationX,
                        _savedMainFormLocationY,
                        closingLocation.X,
                        closingLocation.Y
                    );
                }
                catch (Exception ex)
                {
                    ExceptionDialogService.Show(ex);
                }
            }
        }

        private static List<ToolStripMenuItem> GetItems(ToolStrip menuStrip)
        {
            var items = new List<ToolStripMenuItem>();

            foreach (ToolStripMenuItem i in menuStrip.Items)
            {
                GetMenuItems(i, items);
            }

            return items;
        }

        private static void GetMenuItems(ToolStripMenuItem item, ICollection<ToolStripMenuItem> items)
        {
            items.Add(item);

            foreach (ToolStripItem i in item.DropDownItems)
            {
                if (i is ToolStripMenuItem menuItem)
                {
                    GetMenuItems(menuItem, items);
                }
            }
        }

        private void CloseIt(object sender, EventArgs e) //在 Tab 上按右鍵選單選擇「關閉」
        {
            CloseTab();
        }

        private void tabControl1_ClosePressed(object sender, EventArgs e) //按下 tabControl 的右上角 X
        {
            CloseTab();
        }

        private void CloseTab()
        {
            var selectedPage = tabControl1.SelectedTab;

            if (selectedPage != null)
            {
                CloseTabIndex(tabControl1.TabPages.IndexOf(selectedPage));
            }
        }

        private void CloseTabIndex(int tabIndex)
        {
            if (tabIndex < 0 || tabIndex >= tabControl1.TabPages.Count)
            {
                return;
            }

            var tabPage = tabControl1.TabPages[tabIndex];

            CloseTabPages(new[] { tabPage });
        }

        private void CloseRelativeTabs(bool closeLeft, bool closeRight)
        {
            var selectedPage = tabControl1.SelectedTab;
            var originalPages = tabControl1.TabPages.Cast<TabPage>().ToArray();
            var selectedIndex = Array.FindIndex(originalPages, tabPage => ReferenceEquals(tabPage, selectedPage));

            if (selectedIndex < 0)
            {
                return;
            }

            var targets = originalPages.Where((tabPage, index) => (closeLeft && index < selectedIndex) || (closeRight && index > selectedIndex)).ToArray();

            CloseTabPages(targets);
        }

        private bool ContainsTabPage(TabPage targetPage)
        {
            return tabControl1.TabPages.Cast<TabPage>().Any(tabPage => ReferenceEquals(tabPage, targetPage));
        }

        private bool CloseTabPages(TabPage[] targets, bool restoreEmptyEditor = true)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.CloseTabPages", context: null);

            if (_isClosingTabPages || _isFileWatchCheckInProgress || IsDisposed || Disposing
                || (_isClosingApplication && restoreEmptyEditor) || _queryEditorCloseVisualScope != null)
            {
                return false;
            }

            var selectedPageBeforeClose = tabControl1.SelectedTab;

            //The reverse traversal's final live target owns the optional visual transition.
            //The scope stays inactive until that exact editor has consented to close.
            using var closeVisualScope = restoreEmptyEditor ? new QueryEditorCloseVisualScope(this, targets.FirstOrDefault(ContainsTabPage)) : null;

            _queryEditorCloseVisualScope = closeVisualScope;
            _isClosingTabPages = true;

            var completed = false;

            try
            {
                //The target list is captured before opening any confirmation dialog.
                //Keep the existing right-to-left close order.
                foreach (var targetPage in targets.Reverse())
                {
                    if (!ContainsTabPage(targetPage))
                    {
                        continue;
                    }

                    if (!TryCloseTabPage(targetPage))
                    {
                        return false;
                    }
                }

                completed = true;
                return true;
            }
            catch (Exception ex)
            {
                ExceptionDialogService.Show(this, ex);

                return false;
            }
            finally
            {
                _isClosingTabPages = false;

                if (!IsDisposed && !Disposing)
                {
                    //Do not open an editor during application shutdown or after cancellation.
                    if (completed && restoreEmptyEditor && !tabControl1.TabPages.Cast<TabPage>().Any(tabPage => tabPage.Control is QueryForm))
                    {
                        CreateNewTab("Query", CheckTabNameExist());
                    }

                    UpdateTabList();
                    RequestSelectedFileWatchCheck();

                    //The selection notification may have occurred under the close redraw scope.
                    //Restore that scope before demanding the final selected editor, not an intermediate tab.
                    closeVisualScope?.Dispose();

                    if (restoreEmptyEditor && !_isClosingApplication
                        && !ReferenceEquals(selectedPageBeforeClose, tabControl1.SelectedTab))
                    {
                        RefreshSharedSqlNavigatorAfterTabClose();
                    }
                }
            }
        }

        private bool TryCloseTabPage(TabPage tabPage)
        {
            if (tabPage == null || !ContainsTabPage(tabPage))
            {
                return false;
            }

            var targetControl = tabPage.Control;
            var tabIdentity = tabPage.AccessibleDescription;
            var backupIdentity = tabPage.AccessibleName;

            if (targetControl == null || targetControl.IsDisposed || targetControl.Disposing
                || string.IsNullOrEmpty(tabIdentity)
                || !string.Equals(tabIdentity, targetControl.AccessibleDescription, StringComparison.Ordinal))
            {
                return false;
            }

            if (targetControl is QueryForm query)
            {
                if (!query.CanProcessEditorTabClose || !TryDispatchQueryTabClose(query, tabIdentity))
                {
                    return false;
                }

                //Only the exact editor's successful close authorizes removing the page.
                //Never use a mutable index or the currently selected page after dispatch.
                if (ContainsTabPage(tabPage))
                {
                    if (!ReferenceEquals(tabPage.Control, query) || !string.Equals(tabPage.AccessibleDescription, tabIdentity, StringComparison.Ordinal))
                    {
                        return false;
                    }

                    RemoveClosedTabPage(tabPage);
                }

                using (TraceLogger.Time("Performance.UI", "MainForm.CloseTab.DeleteBackup", context: null))
                {
                    query.CleanupEditorBackup(backupIdentity);
                }

                return true;
            }

            if (targetControl is OptionsForm optionsForm)
            {
                //Reuse the existing cancel-settings cleanup and sender-based callback.
                //This is synchronous; no mutable index or timer acknowledgement is needed.
                return optionsForm.TryCloseFromTabHost() && !ContainsTabPage(tabPage);
            }

            if (targetControl is SchemaBrowserForm schemaBrowser)
            {
                //Do not infer consent from an empty shared command string.
                if (!schemaBrowser.TryConfirmTabClose())
                {
                    return false;
                }

                if (!ContainsTabPage(tabPage) || !ReferenceEquals(tabPage.Control, schemaBrowser)
                    || !string.Equals(tabPage.AccessibleDescription, tabIdentity, StringComparison.Ordinal))
                {
                    return false;
                }

                MyGlobal.FormSchemaBrowserKey = string.Empty;
                mnuSchemaBrowser.Enabled = true;

                var suppressSplit = string.IsNullOrEmpty(MyGlobal.GlobalTemp);

                if (suppressSplit)
                {
                    MyGlobal.GlobalTemp = "NoSplit";
                }

                try
                {
                    RemoveClosedTabPage(tabPage);
                }
                finally
                {
                    if (suppressSplit && MyGlobal.GlobalTemp == "NoSplit")
                    {
                        MyGlobal.GlobalTemp = string.Empty;
                    }
                }

                if (!tabControl1.TabPages.Cast<TabPage>().Any(page => page.Control is SchemaBrowserForm))
                {
                    mnuSchemaBrowser.Checked = false;
                    AppConfigHelper.HasMultiOpenSchemaBrowser = false;
                }

                return true;
            }

            if (targetControl is SqlHistoryForm)
            {
                mnuSqlHistory.Enabled = true;
                mnuSqlHistory.Checked = false;
            }
            else if (targetControl is OracleCreateTableWizardForm)
            {
                mnuCreateTable.Enabled = true;
                mnuCreateTable.Checked = false;
            }
            else
            {
                //Unknown forms are not authorized by a display title.
                return false;
            }

            RemoveClosedTabPage(tabPage);

            return true;
        }

        private bool TryDispatchQueryTabClose(QueryForm query, string tabIdentity)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.CloseQuery.Dispatch", context: null);

            return query.TryCloseFromTabHost(tabIdentity);
        }

        internal void BeginConfirmedQueryCloseVisualTransition(QueryForm query, string expectedTabIdentity)
        {
            if (!_isClosingTabPages || _isClosingApplication || IsDisposed || Disposing || InvokeRequired
                || _queryEditorCloseVisualScope == null || query == null || query.IsDisposed || query.Disposing
                || !ReferenceEquals(query.DatabaseSwitchHost, this) || !query.CanProcessEditorTabClose
                || string.IsNullOrEmpty(expectedTabIdentity)
                || !string.Equals(query.AccessibleDescription, expectedTabIdentity, StringComparison.Ordinal))
            {
                return;
            }

            try
            {
                var page = tabControl1.TabPages.Cast<TabPage>().FirstOrDefault(tabPage => ReferenceEquals(tabPage.Control, query)
                           && string.Equals(tabPage.AccessibleDescription, expectedTabIdentity, StringComparison.Ordinal));

                if (page != null)
                {
                    _queryEditorCloseVisualScope.TryBegin(page);
                }
            }
            catch (Exception ex)
            {
                //Visual work is optional and must not authorize or deny the actual close.
                TraceLogger.LogError("MainForm.CloseVisualScope.Begin", ex);
            }
        }

        private void RemoveClosedTabPage(TabPage tabPage)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.RemoveClosedTabPage", context: null);

            if (!ContainsTabPage(tabPage))
            {
                return;
            }

            if (ReferenceEquals(tabPage.Control, _schemaBrowserSqlEditor))
            {
                _schemaBrowserSqlEditor = null;
            }

            ClearTabTooltip();

            using (TraceLogger.Time("Performance.UI", "MainForm.RemoveClosedTabPage.DisposeAndRemove", context: null))
            {
                tabPage.Dispose();
                tabControl1.TabPages.Remove(tabPage);
            }

            using (TraceLogger.Time("Performance.UI", "MainForm.RemoveClosedTabPage.ClearMemory", context: null))
            {
                MyGlobal.ClearMemory();
            }
        }

        private void RemoveDiscardedQueryTab(QueryForm query)
        {
            var tabPage = tabControl1.TabPages.Cast<TabPage>().FirstOrDefault(page => ReferenceEquals(page.Control, query) && string.Equals(page.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal));

            if (tabPage == null)
            {
                return;
            }

            RemoveClosedTabPage(tabPage);

            if (!_isClosingApplication && !_isClosingTabPages && !tabControl1.TabPages.Cast<TabPage>().Any(page => page.Control is QueryForm))
            {
                CreateNewTab("Query", CheckTabNameExist());
            }

            UpdateTabList();
            RequestSelectedFileWatchCheck();
        }

        private QueryForm.OpeningSettingsSnapshot GetQueryEditorOpeningSettings()
        {
            var domainUser = MyGlobal.DomainUser;
            var motherPid = JasonQueryRepository.DbMotherPid;

            if (_queryEditorOpeningSettings?.MatchesScope(domainUser, motherPid) == true)
            {
                return _queryEditorOpeningSettings;
            }

            _queryEditorOpeningSettings = null;

            if (QueryForm.TryLoadOpeningSettings(domainUser, motherPid, out var settings, ReleaseFileOpeningRedrawForDialog))
            {
                _queryEditorOpeningSettings = settings;
            }

            //Failed reads return local defaults only; the next editor may retry.
            return settings;
        }

        internal void RememberQueryEditorSplitterDistance(string domainUser, string motherPid, string splitterKey, int splitterValue)
        {
            if (!_hasLogicalWorkspaceConnection
                || !string.Equals(domainUser, MyGlobal.DomainUser, StringComparison.Ordinal)
                || !string.Equals(motherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal)
                || _queryEditorOpeningSettings?.MatchesScope(domainUser, motherPid) != true)
            {
                return;
            }

            //Update the defaults only; do not reposition any existing editor.
            _queryEditorOpeningSettings.RememberSplitterDistance(splitterKey, splitterValue);
        }

        private static bool IsQueryEditorOpeningFunction(string functionName)
        {
            return functionName == "Query" || functionName == "Query1" || functionName == "Query2"
                   || functionName == "Query3" || functionName == "SQLEditor";
        }

        private static bool IsOrdinaryFileOpeningFunction(string functionName)
        {
            return functionName == "Query" || functionName == "Query1" || functionName == "Query2";
        }

        private bool IsFileOpeningContextCurrent(string domainUser, string motherPid)
        {
            return _hasLogicalWorkspaceConnection && !_isClosingApplication && !_isClosingTabPages
                   && !IsDisposed && !Disposing
                   && string.Equals(domainUser, MyGlobal.DomainUser, StringComparison.Ordinal)
                   && string.Equals(motherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal);
        }

        private void EnsureStartupQueryEditor()
        {
            if (!_hasLogicalWorkspaceConnection || _isClosingApplication || IsDisposed || Disposing)
            {
                return;
            }

            if (!tabControl1.TabPages.Cast<TabPage>().Any(page => page.Control is QueryForm query && !query.IsDisposed && !query.Disposing))
            {
                CreateNewTab("Query", CheckTabNameExist());
            }
        }

        private void CreateNewTab(string functionName, string tabTitle, string optional = "", string optional2 = "", string optional3 = "", Action<string> fileCompleted = null, Action<string, string> deferBinaryWarning = null)
        {
            var isQueryEditor = IsQueryEditorOpeningFunction(functionName);
            var opensFile = (IsOrdinaryFileOpeningFunction(functionName) && !string.IsNullOrEmpty(optional)) || functionName == "Query3";

            using var openingVisualScope = isQueryEditor && !_deferFileOpeningPaint && !_isClosingTabPages
                                           && !_isClosingApplication && _queryEditorCloseVisualScope == null
                                           ? new FileOpeningVisualScope(this, opensFile) : null;

            using var openingRedrawScope = isQueryEditor ? BeginFileOpeningRedraw() : null;

            QueryForm.PreparedHostFileOpen preloadedFile = null;

            if (IsOrdinaryFileOpeningFunction(functionName) && !string.IsNullOrEmpty(optional) && File.Exists(optional))
            {
                var domainUser = MyGlobal.DomainUser;
                var motherPid = JasonQueryRepository.DbMotherPid;

                if (!IsFileOpeningContextCurrent(domainUser, motherPid))
                {
                    fileCompleted?.Invoke(null);
                    return;
                }

                if (CheckOpenedFilePath(optional))
                {
                    fileCompleted?.Invoke(functionName == "Query1" ? optional : null);
                    return;
                }

                if (TrySelectPendingFile(optional))
                {
                    fileCompleted?.Invoke(null);
                    return;
                }

                preloadedFile = QueryForm.PreloadFileForHost(this, optional);

                //Large-file consent and error dialogs may pump messages.
                if (!IsFileOpeningContextCurrent(domainUser, motherPid))
                {
                    fileCompleted?.Invoke(null);
                    return;
                }

                if (preloadedFile == null || !preloadedFile.LoadResult.IsSuccess)
                {
                    fileCompleted?.Invoke(null);

                    if (preloadedFile?.LoadResult.IsBinaryFile == true)
                    {
                        if (deferBinaryWarning != null)
                        {
                            deferBinaryWarning(optional, preloadedFile.LoadResult.BinaryFileType);
                        }
                        else
                        {
                            QueryForm.ShowBinaryFileOpenFailedMessageForHost(this, optional, preloadedFile.LoadResult.BinaryFileType);
                        }
                    }

                    return;
                }

                if (CheckOpenedFilePath(optional))
                {
                    fileCompleted?.Invoke(functionName == "Query1" ? optional : null);
                    return;
                }

                if (TrySelectPendingFile(optional))
                {
                    fileCompleted?.Invoke(null);
                    return;
                }
            }

            var page = CreateNewTabCore(functionName, tabTitle, optional, optional2, optional3, null, fileCompleted, preloadedFile);

            if (page?.Control is QueryForm query)
            {
                query.ReleaseHostFileOpen();
            }
            else
            {
                fileCompleted?.Invoke(null);
            }
        }

        private TabPage CreateNewTabCore(string functionName, string tabTitle, string optional, string optional2, string optional3, SchemaExplorerSelectionInfo initialSchemaSelection, Action<string> fileCompleted = null, QueryForm.PreparedHostFileOpen preloadedFile = null)
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.CreateNewTab", context: null);

            Control controlToAdd = null;
            TabPage tabPage = null;
            var previousPage = tabControl1.SelectedTab;
            var previousSchemaBrowser = _schemaBrowserForm;
            var previousSchemaBrowserKey = MyGlobal.FormSchemaBrowserKey;
            var isBrowserOpening = functionName == MyGlobal.SchemaBrowserTabName;
            var previousUseWaitCursor = Application.UseWaitCursor;
            var previousCursor = Cursor.Current;

            try
            {
                if (isBrowserOpening)
                {
                    Application.UseWaitCursor = true;
                    Cursor.Current = Cursors.WaitCursor;
                }

                var now = DateTime.Now;
                var accessibleDescription = $"{now:yyyyMMddHHmmssfff}";

                //Keep the established timestamp identity format; rapid tab creation must not reuse it.
                while (tabControl1.TabPages.Cast<TabPage>().Any(page => string.Equals(page.AccessibleDescription, accessibleDescription, StringComparison.Ordinal)))
                {
                    now = now.AddMilliseconds(1);
                    accessibleDescription = $"{now:yyyyMMddHHmmssfff}";
                }

                //20240301 記錄備份的訊息
                var accessibleName = $"{MyGlobal.DomainUser.Replace("\\", "@")}{MyGlobal.Separator00A1}{JasonQueryRepository.DbMotherPid}{MyGlobal.Separator00A1}{accessibleDescription}";

                switch (functionName)
                {
                    case "Query":
                    case "Query1":
                    case "Query2":
                    case "Query3":
                    case "SQLEditor":
                        {
                            _queryForm = new QueryForm
                            {
                                InitialOpeningSettings = GetQueryEditorOpeningSettings(),
                                DeferOpeningPaint = _deferFileOpeningPaint,
                                OpenDroppedFiles = paths => OpenFileSelection(paths),
                                MdiParent = this,
                                DatabaseSwitchHost = this,
                                SharedAutoReplaceMapProvider = GetSharedAutoReplaceMap,
                                AccessibleDefaultActionDescription = string.Empty
                            };

                            controlToAdd = _queryForm;

                            if (functionName == "SQLEditor")
                            {
                                _queryForm.AccessibleDefaultActionDescription = $"SQL:{optional}";
                                _schemaBrowserSqlEditor = _queryForm;
                            }
                            else if (IsOrdinaryFileOpeningFunction(functionName))
                            {
                                if (!string.IsNullOrEmpty(optional))
                                {
                                    switch (functionName)
                                    {
                                        case "Query1":
                                            {
                                                _queryForm.AccessibleDefaultActionDescription = $"OPEN1:{optional}";
                                                break;
                                            }
                                        case "Query2":
                                            {
                                                _queryForm.AccessibleDefaultActionDescription = $"OPEN2:{optional}";
                                                break;
                                            }
                                        default:
                                            {
                                                _queryForm.AccessibleDefaultActionDescription = $"OPEN0:{optional}";
                                                break;
                                            }
                                    }
                                }
                            }

                            if (_queryForm.AccessibleDefaultActionDescription.StartsWith("OPEN", StringComparison.Ordinal))
                            {
                                _queryForm.PrepareHostFileOpen(fileCompleted, preloadedFile);
                            }

                            _queryForm.AccessibleDescription = accessibleDescription;
                            _queryForm.AccessibleName = accessibleName;

                            if (functionName == "Query3")
                            {
                                var originalAccessibleName = Path.GetFileName(optional);

                                accessibleName = originalAccessibleName;
                                accessibleDescription = originalAccessibleName.Split(new[] { MyGlobal.Separator00A1 }, StringSplitOptions.None)[2];

                                _queryForm.AccessibleDescription = accessibleDescription; //延用原本的時間戳記
                                _queryForm.AccessibleName = accessibleName; //延用原本的 AccessibleName
                                _queryForm.BackupRealFullFileName = !string.IsNullOrEmpty(optional2) ? optional2 : "FileNotSavedYet"; //使用者實際存檔的完整路徑+檔案名稱(此變數若為空值，表示使用者當初並未儲檔)【sFileNameSaved】

                                int.TryParse(optional3, out var backupCurrentPosition);

                                _queryForm.BackupCurrentPosition = backupCurrentPosition;
                            }

                            _queryForm.InitializeEditorTabState(tabTitle, functionName == "Query3");
                            _queryForm.ValueUpdated += ValueUpdated;
                            _queryForm.SqlNavigatorInvalidated += NotifySharedSqlNavigatorInvalidated;
                            _queryForm.EditorTabStateChanged += ApplyEditorTabState;

                            break;
                        }
                    case "":
                        {
                            break;
                        }
                    default:
                        {
                            if (functionName == MyGlobal.SchemaBrowserTabName)
                            {
                                var openingScope = GetSharedSchemaDatabaseScope();
                                var browser = new SchemaBrowserForm();

                                controlToAdd = browser;
                                browser.InitialSchemaBrowserSelection = initialSchemaSelection;
                                browser.Tag = tabTitle;
                                browser.AccessibleDescription = accessibleDescription;
                                browser.AccessibleDefaultActionDescription = optional;
                                browser.ValueUpdated += ValueUpdated;
                                browser.TransactionRefreshHost = this;
                                browser.MdiParent = this;

                                //Prepare the child at its eventual host bounds, without publishing a tab or showing the form.
                                browser.TopLevel = false;
                                browser.Parent = tabControl1;
                                browser.FormBorderStyle = FormBorderStyle.None;

                                if (previousPage?.Control != null)
                                {
                                    browser.Bounds = previousPage.Control.Bounds;
                                }

                                browser.PrepareForHostOpening();

                                if (IsDisposed || Disposing || _isClosingApplication || _isClosingTabPages
                                    || !string.Equals(openingScope, GetSharedSchemaDatabaseScope(), StringComparison.Ordinal))
                                {
                                    throw new InvalidOperationException("Schema Browser opening context changed.");
                                }

                                //The requested object must be established before the page is published.
                                if (initialSchemaSelection != null && (TransactionRecoveryState.Current.IsRequired || !browser.IsInitialSchemaBrowserSelectionReady))
                                {
                                    throw new InvalidOperationException("Schema Browser initialization did not establish the requested object.");
                                }

                                Cursor.Current = Cursors.WaitCursor;
                                _schemaBrowserForm = browser;
                                MyGlobal.FormSchemaBrowserKey = accessibleDescription;
                            }
                            else if (functionName == MyGlobal.SqlHistoryTabName)
                            {
                                var history = new SqlHistoryForm();

                                try
                                {
                                    //Match the tab host's eventual parent and bounds, but do not publish or show the page yet.
                                    history.MdiParent = this;
                                    history.Tag = tabTitle;
                                    history.AccessibleDescription = accessibleDescription;
                                    history.TopLevel = false;
                                    history.Parent = tabControl1;
                                    history.FormBorderStyle = FormBorderStyle.None;

                                    if (previousPage?.Control != null)
                                    {
                                        history.Bounds = previousPage.Control.Bounds;
                                    }

                                    history.PrepareForHostOpening();
                                }
                                catch
                                {
                                    history.Dispose();
                                    throw;
                                }

                                _sqlHistoryForm = history;
                                MyGlobal.FormSqlHistoryKey = accessibleDescription;
                                history.ValueUpdated += ValueUpdated;
                                controlToAdd = history;
                            }
                            else if (functionName == MyGlobal.CreateTableTabName)
                            {
                                switch (_currentSourceType)
                                {
                                    case DataSourceType.Oracle:
                                        {
                                            var oracleCreateTableWizardForm = new OracleCreateTableWizardForm
                                            {
                                                MdiParent = this,
                                                Tag = tabTitle,
                                                AccessibleDescription = accessibleDescription
                                            };

                                            MyGlobal.FormCreateTableKey = accessibleDescription;
                                            oracleCreateTableWizardForm.ValueUpdated += ValueUpdated;
                                            controlToAdd = oracleCreateTableWizardForm;

                                            break;
                                        }
                                    case DataSourceType.PostgreSql:
                                    case DataSourceType.SqlServer:
                                    case DataSourceType.MySql:
                                        {
                                            break;
                                        }
                                    case DataSourceType.None:
                                        {
                                            break;
                                        }
                                }
                            }
                            else if (functionName == MyGlobal.OptionsTabName)
                            {
                                _optionsForm = new OptionsForm
                                {
                                    MdiParent = this,
                                    CloseVisualHost = this,
                                    Tag = tabTitle,
                                    AccessibleDescription = accessibleDescription
                                };

                                MyGlobal.FormOptionsKey = accessibleDescription;
                                _optionsForm.ValueUpdated += ValueUpdated;
                                controlToAdd = _optionsForm;
                            }

                            break;
                        }
                }

                tabPage = new TabPage(tabTitle, controlToAdd, null, 0)
                {
                    Selected = true,
                    AccessibleDescription = accessibleDescription,
                    AccessibleName = accessibleName
                };

                //20240203 頁籤加上圖示
                if (functionName == MyGlobal.SchemaBrowserTabName)
                {
                    tabPage.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "Schema Browser 16x16.ico");
                }
                else if (functionName == MyGlobal.SqlHistoryTabName)
                {
                    tabPage.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "SQL History 16x16.ico"); //
                }
                else if (functionName == MyGlobal.CreateTableTabName)
                {
                    tabPage.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "Create Table 16x16.ico");
                }
                else if (functionName == MyGlobal.OptionsTabName)
                {
                    tabPage.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "Options 16x16.ico");
                }
                else
                {
                    tabPage.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "SQL Editor Blue 16x16.ico");
                }

                tabControl1.TabPages.Add(tabPage);

                //The initial selection is a one-time handoff, consumed only after publication.
                if (initialSchemaSelection != null && controlToAdd is SchemaBrowserForm targetedBrowser)
                {
                    tabPage.Selected = true;
                    targetedBrowser.InitialSchemaBrowserSelection = null;
                }

                RefreshSharedSqlNavigator();

                tsMainMenuToolBar.Visible = false;

                EnableCloseTabMenu(true);

                if (_isFormLoadFinished)
                {
                    UpdateTabList();
                }

                return tabPage;
            }
            catch (Exception ex)
            {
                if (controlToAdd is QueryForm failedQuery)
                {
                    failedQuery.CancelHostFileOpen();
                }

                //Only the new Browser is owned by this opening attempt, including an unpublished empty Browser.
                if (controlToAdd is SchemaBrowserForm failedBrowser)
                {
                    try
                    {
                        if (tabPage != null && ContainsTabPage(tabPage) && ReferenceEquals(tabPage.Control, failedBrowser))
                        {
                            RemoveClosedTabPage(tabPage);
                        }

                        if (!failedBrowser.IsDisposed)
                        {
                            failedBrowser.Dispose();
                        }

                        if (previousPage != null && ContainsTabPage(previousPage))
                        {
                            previousPage.Selected = true;
                        }

                        UpdateTabList();
                    }
                    finally
                    {
                        _schemaBrowserForm = previousSchemaBrowser;
                        MyGlobal.FormSchemaBrowserKey = previousSchemaBrowserKey;
                    }
                }

                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                ReleaseFileOpeningRedrawForDialog();

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                return null;
            }
            finally
            {
                if (isBrowserOpening)
                {
                    try
                    {
                        Application.UseWaitCursor = previousUseWaitCursor;
                    }
                    finally
                    {
                        Cursor.Current = previousCursor;
                    }
                }
            }
        }

        private string CheckTabNameExist()
        {
            var numbers = new List<int>();

            foreach (TabPage tab in tabControl1.TabPages)
            {
                var sTitle = tab.Title.TrimStart('*').ToUpper();

                if (sTitle.StartsWith("SQL EDITOR", StringComparison.OrdinalIgnoreCase))
                {
                    //移除標題中的 SQL Editor 與 .SQL
                    //20250815 不處理 .SQL (忽略已存檔的頁籤，避免使用者存檔為「SQL Editor 155.sql」，取得 156)
                    var sNumPart = sTitle.Replace("SQL EDITOR", string.Empty)
                                         //.Replace(".SQL", string.Empty)
                                         .Trim();

                    if (int.TryParse(sNumPart, out var iNum))
                    {
                        numbers.Add(iNum);
                    }
                }
            }

            int iNextNumber = numbers.Count > 0 ? numbers.Max() + 1 : 1;

            return $"SQL Editor {iNextNumber}";
        }

        private bool CheckTabNameExist(string tabName)
        {
            try
            {
                foreach (TabPage tabPage in tabControl1.TabPages)
                {
                    if (!(tabPage.Control is QueryForm query) || query.HasSavedFile
                        || !string.Equals(query.EditorTabDisplayName, tabName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    tabPage.Selected = true;
                    return true;
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }

            return false;
        }

        private bool TrySelectSpecialTab<TForm>() where TForm : Form
        {
            foreach (TabPage tabPage in tabControl1.TabPages)
            {
                if (!(tabPage.Control is TForm form) || form.IsDisposed || form.Disposing)
                {
                    continue;
                }

                tabPage.Selected = true;
                return true;
            }

            return false;
        }

        private bool TrySelectPendingFile(string filePath)
        {
            foreach (TabPage tabPage in tabControl1.TabPages)
            {
                if (!(tabPage.Control is QueryForm query) || !query.MatchesPendingFilePath(filePath))
                {
                    continue;
                }

                tabPage.Selected = true;
                return true;
            }

            return false;
        }

        private bool CheckOpenedFilePath(string filePath)
        {
            foreach (TabPage tabPage in tabControl1.TabPages)
            {
                if (!(tabPage.Control is QueryForm query) || !query.MatchesSavedFilePath(filePath))
                {
                    continue;
                }

                tabPage.Selected = true;
                return true;
            }

            return false;
        }

        private void tabControl1_MouseDoubleClick(object sender, MouseEventArgs e)
        {
            CreateNewTab("Query", CheckTabNameExist()); //Tab頁籤，雙擊左鍵
        }

        private void tabControl1_MouseDown(object sender, MouseEventArgs e)
        {
            ClearTabTooltip();

            if (e.Button == MouseButtons.Right)
            {
                if (tabControl1.TabPages.Count > 0)
                {
                    EnableCloseTabMenu(true, true);
                }
                else
                {
                    return;
                }

                _cMenu.Show(tabControl1, new Point(e.X, e.Y));
            }
            else
            {
                RequestSelectedFileWatchCheck();
            }
        }

        private void RequestSelectedFileWatchCheck()
        {
            if (!_isFormLoadFinished || IsDisposed || Disposing || _isFileWatchCheckInProgress)
            {
                return;
            }

            var tabPage = tabControl1.SelectedTab;
            var query = tabPage?.Control as QueryForm;

            _pendingFileWatchQuery = query != null && !query.IsDisposed && !query.Disposing
                                     && query.HasSavedFile && !string.IsNullOrEmpty(query.AccessibleDescription)
                                     && string.Equals(tabPage.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal) ? query : null;
        }

        private void ProcessSelectedFileWatchCheck()
        {
            //A MessageBox runs a nested UI message loop. Do not sample focus or dispatch another file check while the current check (including its dialogs) is active.
            if (!_isFormLoadFinished || IsDisposed || Disposing || _isFileWatchCheckInProgress || _isClosingTabPages || _isClosingApplication)
            {
                return;
            }

            var hasFocus = ContainsFocus;
            var regainedFocus = hasFocus && !_wasMainFormFocused;

            _wasMainFormFocused = hasFocus;

            if (!hasFocus)
            {
                _pendingFileWatchQuery = null;
                return;
            }

            if (regainedFocus)
            {
                RequestSelectedFileWatchCheck();
            }

            var query = _pendingFileWatchQuery;
            var tabPage = tabControl1.SelectedTab;

            if (query == null)
            {
                return;
            }

            if (query.IsDisposed || query.Disposing || !query.HasSavedFile || tabPage == null
                || !ReferenceEquals(tabPage.Control, query)
                || !string.Equals(tabPage.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal))
            {
                _pendingFileWatchQuery = null;
                return;
            }

            //Defer until the selected QueryForm can safely handle the check.
            if (!query.CanCheckWatchedFile)
            {
                return;
            }

            _pendingFileWatchQuery = null;
            _isFileWatchCheckInProgress = true;

            try
            {
                query.CheckFileDateTimeAndExist();
            }
            finally
            {
                //Consume the internal dialog's focus transition before allowing another check.
                _wasMainFormFocused = !IsDisposed && !Disposing && ContainsFocus;
                _isFileWatchCheckInProgress = false;
            }
        }

        private void EnableCloseTabMenu(bool bEnable, bool bCheckFavorite = false)
        {
            _cMenu.Items[MapColumn.Close].Enabled = bEnable;
            tabControl1.ShowClose = bEnable;
            _cMenu.Items[MapColumn.NewSqlEditor].Enabled = true;

            if (!bCheckFavorite)
            {
                return;
            }

            var query = tabControl1.SelectedTab?.Control as QueryForm;
            var hasSavedFile = query != null && query.HasSavedFile;
            var savedFilePath = hasSavedFile ? query.SavedFilePath : string.Empty;
            var isFavorite = hasSavedFile && CheckExist4MyFavoriteFiles(savedFilePath);

            _cMenu.Items[MapColumn.RenameTab].Enabled = query != null && query.CanRenameEditorTab;
            _cMenu.Items[MapColumn.AddToMyFavorite].Enabled = hasSavedFile && !isFavorite;
            _cMenu.Items[MapColumn.RemoveFromMyFavorite].Enabled = hasSavedFile && isFavorite;
            _cMenu.Items[MapColumn.AddToMyFavorite].Tag = savedFilePath;
            _cMenu.Items[MapColumn.RemoveFromMyFavorite].Tag = savedFilePath;
            _cMenu.Items[MapColumn.OpenFolder].Enabled = hasSavedFile;
            _cMenu.Items[MapColumn.OpenFolder].Tag = savedFilePath;
            _cMenu.Items[MapColumn.CopyFullFilePath].Enabled = hasSavedFile;
            _cMenu.Items[MapColumn.CopyFullFilePath].Tag = savedFilePath;
            _cMenu.Items[MapColumn.CopyFileName].Enabled = hasSavedFile;
            _cMenu.Items[MapColumn.CopyFileName].Tag = savedFilePath;
            _cMenu.Items[MapColumn.CopyCurrentPath].Enabled = hasSavedFile;
            _cMenu.Items[MapColumn.CopyCurrentPath].Tag = savedFilePath;
        }

        private static bool CheckExist4MyFavoriteFiles(string fullFileName)
        {
            bool result;
            var sbSql = new StringBuilder();

            sbSql.AppendLine("SELECT * FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'MyFavoriteFiles'");
            sbSql.Append($"   AND AttributeText = '{fullFileName.Replace("'", "''")}'");

            var sql = sbSql.ToString();
            var dtTemp = JasonQueryRepository.ExecQuery(sql);

            result = dtTemp?.Rows.Count > 0;
            return result;
        }

        private void AddToMyFavoriteFiles(object sender, EventArgs e)
        {
            if (!(sender is ToolStripMenuItem mnuItem))
            {
                return;
            }

            var sFileName = TextHelper.GetSafeString(mnuItem.Tag);

            try
            {
                //去掉最前面的 * 符號
                sFileName = sFileName.TrimStart('*');

                var sAliasName = string.Empty;
                var sTitle = LocalizationHelper.GetLanguageString("Add to \"My Favorite\"", "form", GetType().Name, "menu", "AddToMyFavorite", "Text");
                var sPromptText = LocalizationHelper.GetLanguageString("alias", "form", GetType().Name, "msg", "AliasName", "Text");
                var sPromptText2 = LocalizationHelper.GetLanguageString("file", "form", GetType().Name, "msg", "FileName", "Text");

                if (AliasName(sTitle, sPromptText, sPromptText2, Cursor.Position.X, Cursor.Position.Y, sFileName, ref sAliasName) != DialogResult.OK)
                {
                    return;
                }

                SaveMyFavoriteFiles(sFileName, false, false, sAliasName);
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private static DialogResult AliasName(string sTitle, string sPromptText, string sPromptText2, int iX, int iY, string sFileName, ref string sAliasName)
        {
            var form = new Form();
            var lblAliasName = new Label();
            var lblFileName = new Label();
            var txtAliasName = new TextBox();
            var txtFileName = new TextBox();
            var btnOk = new C1.Win.C1Input.C1Button();
            var btnCancel = new C1.Win.C1Input.C1Button();

            form.Text = sTitle;
            form.ClientSize = new Size(400, 215);
            form.Controls.AddRange(new Control[] { lblAliasName, lblFileName, txtAliasName, txtFileName, btnOk, btnCancel });
            form.FormBorderStyle = FormBorderStyle.FixedDialog;
            form.Font = new Font("Microsoft JhengHei", 9F, FontStyle.Regular, GraphicsUnit.Point, 136);

            lblAliasName.Text = sPromptText;
            txtAliasName.Text = string.Empty;

            lblFileName.Text = sPromptText2;
            txtFileName.Text = sFileName;
            txtFileName.ReadOnly = true;

            var sName = LocalizationHelper.GetLanguageString("&OK", "Global", "Global", "messagebox", "OK", "Text");

            btnOk.Text = sName;
            sName = LocalizationHelper.GetLanguageString("&Cancel", "Global", "Global", "messagebox", "Cancel", "Text");
            btnCancel.Text = sName;

            btnOk.DialogResult = DialogResult.OK;
            btnCancel.DialogResult = DialogResult.Cancel;

            lblAliasName.SetBounds(14, 18, 372, 13);
            lblFileName.SetBounds(14, 85, 372, 13);
            lblAliasName.Font = new Font("Microsoft JhengHei", 9F, FontStyle.Bold, GraphicsUnit.Point, 136);
            lblFileName.Font = new Font("Microsoft JhengHei", 9F, FontStyle.Bold, GraphicsUnit.Point, 136);
            btnOk.SetBounds(215, 160, 75, 37);
            btnCancel.SetBounds(304, 160, 75, 37);

            lblAliasName.AutoSize = true;
            btnOk.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;
            btnCancel.Anchor = AnchorStyles.Bottom | AnchorStyles.Right;

            txtAliasName.SetBounds(16, 39, 150, 20);
            txtFileName.SetBounds(16, 106, 362, 20);

            form.StartPosition = FormStartPosition.Manual;
            form.Location = new Point(iX - 62, iY - 62);

            form.MinimizeBox = false;
            form.MaximizeBox = false;
            form.AcceptButton = btnOk;
            form.CancelButton = btnCancel;

            var dialogResult = form.ShowDialog();

            sAliasName = txtAliasName.Text.Trim();
            return dialogResult;
        }

        private void RemoveFromMyFavoriteFiles(object sender, EventArgs e)
        {
            if (!(sender is ToolStripMenuItem mnuItem))
            {
                return;
            }

            RemoveMyFavoriteFiles(TextHelper.GetSafeString(mnuItem.Tag));
        }

        private static void OpenFolder(object sender, EventArgs e) //20191003
        {
            if (!(sender is ToolStripMenuItem mnuItem))
            {
                return;
            }

            var sFileName = TextHelper.GetSafeString(mnuItem.Tag);

            //去掉最前面的 * 符號
            sFileName = sFileName.TrimStart('*');

            sFileName = !File.Exists(sFileName) ? Path.GetDirectoryName(sFileName) : $"/select, \"{sFileName}\"";
            Process.Start("explorer.exe", sFileName); //自動移至指定的路徑下的指定檔案
        }

        private static void CopyFullFilePath(object sender, EventArgs e)
        {
            if (sender is ToolStripMenuItem mnuItem)
            {
                Clipboard.SetText(TextHelper.GetSafeString(mnuItem.Tag));
            }
        }

        private static void CopyFileName(object sender, EventArgs e)
        {
            if (sender is ToolStripMenuItem mnuItem)
            {
                Clipboard.SetText(Path.GetFileName(TextHelper.GetSafeString(mnuItem.Tag)));
            }
        }

        private static void CopyCurrentPath(object sender, EventArgs e)
        {
            if (sender is ToolStripMenuItem mnuItem)
            {
                var sText = TextHelper.GetSafeString(mnuItem.Tag);

                //20240222 複製時，去掉前面的 * 符號
                sText = sText.TrimStart('*');

                Clipboard.SetText(Path.GetDirectoryName(sText));
            }
        }

        private void MyFavoriteFilesClick(object sender, EventArgs e)
        {
            if (!(sender is ToolStripMenuItem mnuItem))
            {
                return;
            }

            try
            {
                if (TextHelper.GetSafeString(mnuItem.Tag) == "Empty My Favorite")
                {
                    var message = LocalizationHelper.GetLanguageString("Are you sure you want to empty \"My Favorite\" ?", "form", GetType().Name, "msg", "EmptyMyFavorite", "Text");

                    if (MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                    {
                        return;
                    }

                    SaveMyFavoriteFiles(TextHelper.GetSafeString(mnuItem.Tag), false, true);
                    LoadMyFavoriteFiles();
                }
                else
                {
                    SaveMyFavoriteFiles(TextHelper.GetSafeString(mnuItem.Tag), true);
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void LoadMyFavoriteFiles()
        {
            var i = 0;

            _mruList.Clear();
            mnuMyFavorite.DropDownItems.Clear();

            var sbSql = new StringBuilder();

            sbSql.AppendLine("SELECT AttributeText, AttributeText2");
            sbSql.AppendLine("  FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'MyFavoriteFiles'");
            sbSql.Append(" ORDER BY AttributeDate DESC");

            var sql = sbSql.ToString();
            var dtMyFavoriteFiles = JasonQueryRepository.ExecQuery(sql);
            var iNum = MyLibrary.MyFavoriteQty - 1; //從 0 開始，要減 1

            foreach (DataRow dr in dtMyFavoriteFiles?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
            {
                if (i <= iNum)
                {
                    i++;

                    var sAttributeText = dr.GetSafeString("AttributeText");
                    var sAttributeText2 = dr.GetSafeString("AttributeText2");

                    sAttributeText2 = string.IsNullOrEmpty(sAttributeText2) ? string.Empty : $"```{sAttributeText2}";
                    _mruList.Enqueue($"{sAttributeText}{sAttributeText2}");
                }
                else
                {
                    break;
                }
            }

            var k = 0;

            if (i == 0)
            {
                mnuMyFavorite.Enabled = false;
            }
            else
            {
                mnuMyFavorite.Enabled = true;

                _languageText = LocalizationHelper.GetLanguageString("Empty My Favorite", "form", GetType().Name, "menu", "EmptyMyFavorite", "Text");
                mnuMyFavorite.DropDownItems.Add(_languageText);
                mnuMyFavorite.DropDownItems[k].Tag = "Empty My Favorite";
                mnuMyFavorite.DropDownItems[k].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Delete 16x16.ico");
                mnuMyFavorite.DropDownItems[k].Click += MyFavoriteFilesClick;
                mnuMyFavorite.DropDownItems.Add("-");

                k = 2; //因為前面有加上一個 "Manage My Favorite" and "-"，所以這裡要改成從 2 開始，否則不會觸發 menu event

                foreach (var fileMyFavoriteFiles in _mruList.Select(item => new ToolStripMenuItem(item)))
                {
                    var sTemp = fileMyFavoriteFiles.ToString();
                    var sFullFileName = string.Empty;
                    var sAliasName = string.Empty;

                    if (sTemp.IndexOf("```", StringComparison.Ordinal) == -1)
                    {
                        sFullFileName = sTemp;
                    }
                    else
                    {
                        var sInfo = sTemp.Split(new[] { "```" }, StringSplitOptions.None);

                        sFullFileName = sInfo[0];
                        sAliasName = $"({sInfo[1]}) ";
                    }

                    var sFileName = $"{sAliasName}{Path.GetFileName(sFullFileName)}";

                    //獨立下拉功能表
                    mnuMyFavorite.DropDownItems.Add($"{k - 1}: {sFileName}");
                    mnuMyFavorite.DropDownItems[k].ToolTipText = sFullFileName;
                    mnuMyFavorite.DropDownItems[k].Tag = sFullFileName;
                    mnuMyFavorite.DropDownItems[k].Click += MyFavoriteFilesClick;

                    k++;
                }
            }
        }

        private void SaveMyFavoriteFiles(string sFullFileName, bool bInformChildForm = false, bool bEmptyMyFavorite = false, string sAliasName = "")
        {
            string sql;
            var sbSql = new StringBuilder();

            if (bEmptyMyFavorite)
            {
                sbSql.AppendLine("DELETE FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
                sbSql.Append("   AND AttributeKey = 'MyFavoriteFiles'");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);

                mnuMyFavorite.DropDownItems.Clear();
                return;
            }

            sbSql.AppendLine("SELECT * FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.AppendLine("   AND AttributeKey = 'MyFavoriteFiles'");
            sbSql.Append($"   AND AttributeText = '{sFullFileName.Replace("'", "''")}'");

            sql = sbSql.ToString();

            var dtMyFavoriteFiles = JasonQueryRepository.ExecQuery(sql);

            if (dtMyFavoriteFiles?.Rows.Count > 0)
            {
                sbSql.Clear();
                sbSql.AppendLine("UPDATE SystemConfig");
                sbSql.AppendLine($"   SET AttributeDate = '{MyGlobal.DateTimeNow()}'");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
                sbSql.AppendLine("   AND AttributeKey = 'MyFavoriteFiles'");
                sbSql.AppendLine($"   AND AttributeText = '{sFullFileName.Replace("'", "''")}'");
                sbSql.Append($"   AND AttributeText2 = '{sAliasName}'");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);
            }
            else
            {
                sbSql.Clear();
                sbSql.AppendLine("INSERT INTO SystemConfig");
                sbSql.AppendLine("       (DomainUser, MPID, AttributeKey, AttributeText, AttributeText2, AttributeDate)");
                sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', {JasonQueryRepository.DbMotherPid}, 'MyFavoriteFiles', '{sFullFileName.Replace("'", "''")}', '{sAliasName}', '{MyGlobal.DateTimeNow()}')");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);
            }

            //Reload
            LoadMyFavoriteFiles();

            //是否需要傳訊息給子表單
            if (!bInformChildForm)
            {
                return;
            }

            if (CheckOpenedFilePath(sFullFileName))
            {
                return;
            }

            var sTabName = CheckTabNameExist();

            CreateNewTab("Query2", sTabName, sFullFileName); //開啟我的最愛裡面的文件
        }

        private void RemoveMyFavoriteFiles(string sPath)
        {
            try
            {
                var sbSql = new StringBuilder();

                sPath = sPath.Replace("'", "''");
                sbSql.AppendLine("DELETE FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
                sbSql.AppendLine("   AND AttributeKey = 'MyFavoriteFiles'");
                sbSql.Append($"   AND AttributeText = '{sPath}'");

                var sql = sbSql.ToString();

                JasonQueryRepository.ExecNonQuery(sql);

                //Reload
                LoadMyFavoriteFiles();
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void tmrTimeAndKeyStatus_Tick(object sender, EventArgs e)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                mnuNewConnection.Enabled = false;
                mnuOpenConnection.Enabled = false;
                mnuCloseConnection.Enabled = false;
                mnuSwitchDatabase.Enabled = false;
                tmrPendingTransactionIdleCheck.Enabled = false;
            }

            var sTemp = string.Empty;

            if (MyGlobal.GlobalTemp3.StartsWith("SQLServerSwitchDatabaseByUsing`", StringComparison.Ordinal)) //透過 USE 指令切換資料庫
            {
                var database = MyGlobal.GlobalTemp3.Substring("SQLServerSwitchDatabaseByUsing`".Length);

                MyGlobal.GlobalTemp3 = string.Empty;

                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                try
                {
                    LoadSqlServerDatabase(database);
                }
                catch (Exception ex)
                {
                    var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                    MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                }

                return;
            }

            if (MyGlobal.GlobalTemp3.StartsWith("MySQLSwitchDatabaseByUsing`", StringComparison.Ordinal)) //透過 USE 指令切換資料庫
            {
                var sDatabase = MyGlobal.GlobalTemp3.Replace("MySQLSwitchDatabaseByUsing`", string.Empty);

                MyGlobal.GlobalTemp3 = string.Empty;

                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                try
                {
                    LoadMySqlDatabase(sDatabase);
                }
                catch (Exception ex)
                {
                    var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                    MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                }

                return;
            }

            if (MyGlobal.GlobalTemp5.StartsWith("UpdateSchemaInformation`", StringComparison.Ordinal)) //更新 QueryForm 的 Schema Info
            {
                var sb2 = new StringBuilder();

                MyGlobal.GlobalTemp5 = string.Empty;

                for (var i = 0; i < tabControl1.TabPages.Count; i++)
                {
                    var tabPage = tabControl1.TabPages[i];
                    var tabAccessibleDescription = tabPage.AccessibleDescription;

                    if (tabPage.Control is QueryForm)
                    {
                        sb2.Append(tabAccessibleDescription).Append(";");
                    }
                }

                MyGlobal.GlobalTemp5 = sb2.Length == 0 ? string.Empty : $"UpdateSchemaInformation`{sb2}";
            }
            else if (MyGlobal.GlobalTemp.StartsWith("PasteFromSchemaBrowser`", StringComparison.Ordinal)) //是否為 Schema Browser 要貼上 SQL
            {
                sTemp = MyGlobal.GlobalTemp.Replace("PasteFromSchemaBrowser`", string.Empty);
                MyGlobal.GlobalTemp = string.Empty;
                PasteFromSchemaBrowser(sTemp);
                return;
            }
            else if (MyGlobal.GlobalTemp == "Rename4SchemaBrowser") //是否要修正 Schema Browser's Tab Name?
            {
                MyGlobal.GlobalTemp = string.Empty;

                var generatedEditorTab = FindSchemaBrowserSqlEditorTab();

                foreach (TabPage theTab in tabControl1.TabPages)
                {
                    var tabAccessibleDescription = theTab.AccessibleDescription;

                    if (theTab.Control is SchemaBrowserForm && tabAccessibleDescription == MyGlobal.FormSchemaBrowserKey)
                    {
                        theTab.Title = MyGlobal.SchemaBrowserTabName;
                        ClearTabTooltip();
                    }

                    if (ReferenceEquals(theTab, generatedEditorTab))
                    {
                        theTab.Selected = true;
                    }
                }

                return;
            }

            ProcessSelectedFileWatchCheck();
        }

        private void PasteFromSchemaBrowser(string sql)
        {
            var tabPage = FindSchemaBrowserSqlEditorTab();

            if (tabPage != null)
            {
                MyGlobal.InfoFromMDIForm = $"TransferSelectSQL`{tabPage.AccessibleDescription};{sql}";
                return;
            }

            CreateNewTab("SQLEditor", "*SQL Editor", sql);
        }

        private TabPage FindSchemaBrowserSqlEditorTab()
        {
            var query = _schemaBrowserSqlEditor;

            if (query == null || query.IsDisposed || query.Disposing || query.HasSavedFile
                || !query.IsEditorDirty || !string.Equals(query.EditorTabDisplayName, "SQL Editor", StringComparison.Ordinal))
            {
                return null;
            }

            return tabControl1.TabPages.Cast<TabPage>().FirstOrDefault(page => ReferenceEquals(page.Control, query)
                   && string.Equals(page.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal));
        }

        internal void ReceiveValueFromChildForm(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return;
            }

            ValueUpdated(this, new ValueUpdatedEventArgs(value));
        }

        //C1: keep a pre-switch reference so a stale dtSchema cannot be relabelled with a different database scope just because DatabaseName changed.
        private DataTable _sharedSchemaBeforeDatabaseSwitch;
        private DataSourceType _sharedSchemaPendingSwitchProvider = DataSourceType.None;
        private string _sharedSchemaPendingSwitchScope = string.Empty;

        private static bool CanPublishCompletedDatabaseSwitch(DataSourceType expectedProvider, DataSourceType currentProvider, string expectedScope, string currentScope, DataTable previousSchema, DataTable reloadedSchema)
        {
            if (expectedProvider == DataSourceType.None || expectedProvider == DataSourceType.Oracle || expectedProvider != currentProvider)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(expectedScope) || !string.Equals(expectedScope, currentScope, StringComparison.Ordinal))
            {
                return false;
            }

            return reloadedSchema != null
                   && !ReferenceEquals(previousSchema, reloadedSchema)
                   && reloadedSchema.Columns.Contains("SchemaObject")
                   && reloadedSchema.Columns.Contains("SchemaType")
                   && reloadedSchema.Columns.Contains("SchemaName");
        }

        private void ResetSchemaBrowsersAfterDatabaseSwitch(string previousDatabase, string currentDatabase)
        {
            if (string.Equals(previousDatabase, currentDatabase, StringComparison.Ordinal))
            {
                return;
            }

            var browsers = tabControl1.TabPages.Cast<TabPage>().Select(page => page.Control).OfType<SchemaBrowserForm>().ToArray();

            foreach (var browser in browsers)
            {
                if (!browser.IsDisposed && !browser.Disposing)
                {
                    browser.ResetForDatabaseSwitch();
                }
            }
        }

        private void BeginSharedSchemaDatabaseSwitch(DataSourceType provider)
        {
            if (provider != _currentSourceType || provider == DataSourceType.None || provider == DataSourceType.Oracle)
            {
                return;
            }

            var targetScope = GetSharedSchemaDatabaseScope();

            if (string.IsNullOrWhiteSpace(targetScope))
            {
                return;
            }

            if (_sharedSchemaPendingSwitchProvider != provider || !string.Equals(_sharedSchemaPendingSwitchScope, targetScope, StringComparison.Ordinal))
            {
                _sharedSchemaBeforeDatabaseSwitch = DatabaseSqlExecutor.dtSchema;
                _sharedSchemaPendingSwitchProvider = provider;
                _sharedSchemaPendingSwitchScope = targetScope;
            }

            InvalidateSharedSchemaExplorerMetadataIfStale();
            SyncSharedSchemaExplorerPreviewUI();

            if (_sharedSchemaPreviewStatus != null && !IsSharedSchemaSnapshotInCurrentScope())
            {
                _sharedSchemaPreviewStatus.Text = "F7: database changed; waiting for refreshed metadata.";
            }
        }

        //Only called after an existing provider loader has completed successfully.
        //Never issue another metadata query from this notification.
        private void CompleteSharedSchemaDatabaseSwitch(DataSourceType provider)
        {
            var currentScope = GetSharedSchemaDatabaseScope();

            var ready = CanPublishCompletedDatabaseSwitch
            (
                _sharedSchemaPendingSwitchProvider,
                provider,
                _sharedSchemaPendingSwitchScope,
                currentScope,
                _sharedSchemaBeforeDatabaseSwitch,
                DatabaseSqlExecutor.dtSchema
            );

            if (!ready)
            {
                InvalidateSharedSchemaExplorerMetadataIfStale();
                SyncSharedSchemaExplorerPreviewUI();

                if (_sharedSchemaPreviewStatus != null)
                {
                    _sharedSchemaPreviewStatus.Text = "F7: switched database metadata unavailable. Use Refresh.";
                }

                return;
            }

            _sharedSchemaBeforeDatabaseSwitch = null;
            _sharedSchemaPendingSwitchProvider = DataSourceType.None;
            _sharedSchemaPendingSwitchScope = string.Empty;

            TryBindSharedSchemaExplorerAfterLegacyReload();

            if (_sharedSchemaPreviewStatus != null)
            {
                _sharedSchemaPreviewStatus.Text = IsSharedSchemaSnapshotInCurrentScope() ? "F7: metadata synchronized after database switch." : "F7: switched database metadata unavailable. Use Refresh.";
            }
        }

        //Apply already-published metadata directly; do not queue it in GlobalTemp5.
        private void ApplyPublishedSharedSchemaMetadataToOtherQueryForms(string sourceTabId)
        {
            var queries = tabControl1.TabPages.Cast<TabPage>()
                                              .Where(tab => tab.AccessibleDescription != sourceTabId)
                                              .Select(tab => tab.Control)
                                              .OfType<QueryForm>()
                                              .ToArray();

            foreach (var query in queries)
            {
                query.ApplyPublishedSharedSchemaMetadata();
            }
        }

        private void ValueUpdated(object sender, ValueUpdatedEventArgs e)
        {
            var newValue = e.NewValue;

            if (newValue.StartsWith("SQLServerSwitchOKDatabaseByUseCommand`", StringComparison.Ordinal)) //20220818 使用者透過 USE 指令 切換資料庫，清空其他頁籤的訊息、並更新 Editor's SchemaBrowser 資訊
            {
                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                var info = newValue.Replace("SQLServerSwitchOKDatabaseByUseCommand`", string.Empty);

                CompleteSharedSchemaDatabaseSwitch(DataSourceType.SqlServer);

                var temp = tabControl1.TabPages.Cast<TabPage>()
                                               .Where
                                                (
                                                    tab => tab.Control is QueryForm && tab.AccessibleDescription != info
                                                )
                                               .Aggregate
                                                (
                                                    string.Empty, (current, tab) => $"{current}{tab.AccessibleDescription}`"
                                                );

                if (string.IsNullOrEmpty(temp))
                {
                    return;
                }

                MyGlobal.GlobalTemp4 = $"SQLServerSwitchOKDatabaseFromMainForm{MyGlobal.Separator}{temp}"; //清空其他頁籤的訊息

                ApplyPublishedSharedSchemaMetadataToOtherQueryForms(info);
            }
            else if (newValue.StartsWith("MySQLSwitchOKDatabaseByUseCommand`", StringComparison.Ordinal)) //20220818 使用者透過 USE 指令 切換資料庫，清空其他頁籤的訊息、並更新 Editor's SchemaBrowser 資訊
            {
                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                var info = newValue.Replace("MySQLSwitchOKDatabaseByUseCommand`", string.Empty);

                CompleteSharedSchemaDatabaseSwitch(DataSourceType.MySql);

                var temp = tabControl1.TabPages.Cast<TabPage>()
                                               .Where
                                                (
                                                    tab => tab.Control is QueryForm && tab.AccessibleDescription != info
                                                )
                                               .Aggregate
                                                (
                                                    string.Empty, (current, tab) => $"{current}{tab.AccessibleDescription}`"
                                                );

                if (string.IsNullOrEmpty(temp))
                {
                    return;
                }

                MyGlobal.GlobalTemp4 = $"MySQLSwitchOKDatabaseFromMainForm{MyGlobal.Separator}{temp}"; //清空其他頁籤的訊息

                ApplyPublishedSharedSchemaMetadataToOtherQueryForms(info);
            }
            else if (newValue.StartsWith("P`", StringComparison.OrdinalIgnoreCase)) //查詢完畢，從子表單傳過來的訊息
            {
                lblInfo.Text = newValue.Substring(2);
            }
            else if (newValue.StartsWith("CloseQueryForm`", StringComparison.Ordinal))
            {
                if (sender is QueryForm query && string.Equals(newValue.Substring("CloseQueryForm`".Length), query.AccessibleDescription, StringComparison.Ordinal))
                {
                    RemoveDiscardedQueryTab(query);
                }
            }
            else if (newValue.StartsWith("CloseOptionsTab`", StringComparison.Ordinal))
            {
                if (!(sender is OptionsForm optionsForm))
                {
                    return;
                }

                var tabPage = tabControl1.TabPages.Cast<TabPage>().FirstOrDefault(page => ReferenceEquals(page.Control, optionsForm)
                              && string.Equals(page.AccessibleDescription, optionsForm.AccessibleDescription, StringComparison.Ordinal));

                if (tabPage == null)
                {
                    return;
                }

                using var closeTrace = TraceLogger.Time("Performance.UI", "MainForm.OptionsClose.RemoveAndRestore", context: null);

                try
                {
                    if (IsOptionsCloseInProgress(optionsForm))
                    {
                        Cursor.Current = Cursors.WaitCursor;

                        ApplyPendingBrowserLocalizationBeforeOptionsClose();

                        //A modal error or callback must not authorize removal of a different page.
                        if (optionsForm.IsDisposed || optionsForm.Disposing || !ContainsTabPage(tabPage) || !ReferenceEquals(tabPage.Control, optionsForm)
                            || !string.Equals(tabPage.AccessibleDescription, optionsForm.AccessibleDescription, StringComparison.Ordinal))
                        {
                            return;
                        }
                    }

                    var closingIdentity = tabPage.AccessibleDescription;

                    RemoveClosedTabPage(tabPage);
                    RemoveClosedOptionsLocalizationRecipient(closingIdentity);

                    mnuOptions.Enabled = true;
                    mnuOptions.Checked = false;

                    if (!_isClosingTabPages)
                    {
                        if (tabControl1.TabPages.Count == 0)
                        {
                            CreateNewTab("Query", CheckTabNameExist());
                        }

                        UpdateTabList();
                        RequestSelectedFileWatchCheck();
                    }

                    TryAutoDeleteSqlHistoryForCurrentConnection();
                }
                catch (Exception ex)
                {
                    _optionsCloseVisualScope?.ResumeRedraw();

                    ExceptionDialogService.Show(this, ex);
                }
            }
            else if (newValue.StartsWith("CloseEmptyTab`", StringComparison.Ordinal))
            {
                //Only a clean, unsaved editor that requested cancellation may be removed.
                if (sender is QueryForm query && !query.HasSavedFile && !query.IsEditorDirty)
                {
                    RemoveDiscardedQueryTab(query);
                }
            }
            else if (newValue.StartsWith("RemoveFromMyFavoriteLists`", StringComparison.Ordinal))
            {
                RemoveMyFavoriteFiles(newValue.Substring(26)); //確認要刪除 My Favorite List - Query Form 再透過 MainForm
            }
            else if (newValue.StartsWith("RemoveFromRecentFiles`", StringComparison.Ordinal))
            {
                RemoveRecentFiles(newValue.Substring(22));
            }
            else if (newValue.StartsWith("CreateNewTab`", StringComparison.Ordinal))
            {
                if (newValue == "CreateNewTab`") //單純地開啟一個空白的 SQL Editor
                {
                    using (TraceLogger.Time("Update Schema Data"))
                    {
                        CreateNewTab("Query", CheckTabNameExist());
                        MyGlobal.ClearMemory();
                    }
                }
                else
                {
                    //20191005 傳入要開啟的檔名
                    var info = newValue.Substring(13);

                    if (string.Equals(info, "OPENFILE", StringComparison.OrdinalIgnoreCase))
                    {
                        OpenFile();
                    }
                    else if (info.Length > 8 && info.StartsWith("OPENFILE", StringComparison.OrdinalIgnoreCase))
                    {
                        info = info.Substring(9);
                        OpenFileSelection(new[] { info }, "Query1");
                    }
                }
            }
            else if (newValue.StartsWith("CheckExistTab`", StringComparison.Ordinal))
            {
                //20190930 改用 full path + filename 判斷是否已存在，因為有可能是同檔名但不同路徑
                MyGlobal.CheckExistTabResult = !CheckOpenedFilePath(newValue.Substring(14)) ? "FALSE" : "TRUE";
            }
            else if (newValue.StartsWith("UpdateDatabaseInfo`", StringComparison.Ordinal)) //更新 Database 資訊
            {
                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                var info = newValue.Substring(19);

                if (string.IsNullOrEmpty(info))
                {
                    return;
                }

                var previousDatabase = btnDatabase.Text;

                btnDatabase.Visible = true;
                btnDatabase.Text = info;
                spDatabase.Visible = true;
                DatabaseSqlExecutor.DatabaseName = info;

                ResetSchemaBrowsersAfterDatabaseSwitch(previousDatabase, info);
                UpdateConnectionTitleAfterDatabaseSwitch();

                //A direct USE reports the target before its metadata load completes.
                BeginSharedSchemaDatabaseSwitch(_currentSourceType);
            }
            else if (newValue.StartsWith("UpdateRecentFiles`", StringComparison.Ordinal)) //更新 Recent Files 清單
            {
                SaveRecentList(newValue.Substring(18));
            }
            else if (newValue.StartsWith("ReloadTableEditColors`", StringComparison.Ordinal))
            {
                if (sender is OptionsForm)
                {
                    RefreshTableEditColorsForOpenBrowsers();
                }
            }
            else if (newValue.StartsWith("ReloadQueryEditorSetting`", StringComparison.Ordinal)) //重新載入 Query Editor 的設定值
            {
                ApplySharedSqlNavigatorPreference();

                ReloadQueryEditorSettingsForOpenEditors();
            }
            else if (newValue.StartsWith("F7EditorStructuralDdl`", StringComparison.Ordinal))
            {
                //F2-C2: Reader acknowledged a completed structural DDL script.
                MarkF7EditorStructuralDdl();
            }
            else if (string.Equals(newValue, "TransactionRecoveryRequired`", StringComparison.Ordinal))
            {
                //Recovery is not transaction completion. Keep Pending and invalidate old Browser write targets only.
                foreach (TabPage tabPage in tabControl1.TabPages)
                {
                    if (tabPage.Control is SchemaBrowserForm browser && !browser.IsDisposed && !browser.Disposing)
                    {
                        browser.InvalidateBrowserWriteTargetForTransactionRecovery();
                    }
                }
            }
            else if (newValue.StartsWith("ExecuteCommitRollback`", StringComparison.Ordinal)) //執行 Commit / Rollback 指令：設定按鈕狀態
            {
                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                SetPendingTransactionStatus(false);
                BroadcastCommitRollbackButtonState(false);

                //F2-C2: refresh once only after the actual transaction closes.
                //A failed/skipped reload must keep Schema Dirty for a later attempt.
                RefreshF7MetadataAfterTransactionClosed(newValue.Substring("ExecuteCommitRollback`".Length));

                //The selected Browser must not depend on the delayed shared mailbox to reload.
                if (tabControl1.SelectedTab?.Control is SchemaBrowserForm browser)
                {
                    browser.QueueTransactionDataReload();
                }
            }
            else if (newValue.StartsWith("UpdateCommitRollbackButton`", StringComparison.Ordinal)) //執行 nonquery 指令：更新按鈕狀態
            {
                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                SetPendingTransactionStatus(true);
                BroadcastCommitRollbackButtonState(true);
            }
            else if (newValue.StartsWith("DisconnectAfterQueryOnly`", StringComparison.Ordinal)) //單純執行 query 指令，且不需要等待 Commit / Rollback：中斷連線
            {
                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                if (!AppConfigHelper.IsNotCommitYet)
                {
                    //A query-only completion must not invalidate a live SQL Server Browser Grid receipt.
                    var hasBrowserReceipt = _currentSourceType == DataSourceType.SqlServer && tabControl1.TabPages.Cast<TabPage>().Any(page => page.Control is SchemaBrowserForm browser && browser.HasCurrentSqlServerBrowserDataReceipt);

                    if (!hasBrowserReceipt)
                    {
                        DisconnectDatabase();
                    }
                }
            }
            else if (newValue.StartsWith("DisconnectAfterExecuteError`", StringComparison.Ordinal)) //執行指令有錯誤：中斷連線
            {
                if (TransactionRecoveryState.Current.IsRequired)
                {
                    return;
                }

                var sbInfo = new StringBuilder();

                for (var i = 0; i < tabControl1.TabPages.Count; i++)
                {
                    var tabPage = tabControl1.TabPages[i];
                    var tabAccessibleDescription = tabPage.AccessibleDescription;

                    if (tabPage.Control is QueryForm)
                    {
                        sbInfo.Append($"{tabAccessibleDescription};");
                    }
                }

                var info = sbInfo.ToString();

                if (!string.IsNullOrWhiteSpace(info))
                {
                    MyGlobal.InfoFromMDIForm = $"DisconnectAfterExecuteError`{info}";
                }
                else
                {
                    MyGlobal.InfoFromMDIForm = string.Empty;
                }
            }
            else if (newValue.StartsWith("ReloadLocalization`", StringComparison.Ordinal)) //重新載入 Localization 的設定值
            {
                using var localizationTrace = TraceLogger.Time("Performance.UI", "MainForm.ReloadLocalization", context: null);

                try
                {
                    using var globalTrace = TraceLogger.Time("Performance.UI", "MainForm.ReloadLocalization.Global", context: null);

                    LoadGlobalSetting(true);
                    LocalizationHelper.LoadLocalizationXML();
                    ApplyLocalization();
                }
                catch (Exception ex)
                {
                    var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                    _optionsCloseVisualScope?.ResumeRedraw();
                    MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                }

                if (newValue.Length > 25)
                {
                    _connectionFormChangeLocalization++;

                    try
                    {
                        if (!LoadConnectionForm())
                        {
                            return;
                        }
                    }
                    catch (Exception ex)
                    {
                        var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                        _optionsCloseVisualScope?.ResumeRedraw();
                        MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                    }
                }
                else
                {
                    try
                    {
                        using var defaultTrace = TraceLogger.Time("Performance.UI", "MainForm.ReloadLocalization.Defaults", context: null);

                        LoadDefaultSetting();
                    }
                    catch (Exception ex)
                    {
                        var root = ex.GetBaseException();

                        var message = $"Root Exception: {root.GetType().FullName}\r\n"
                                      + $"Root Message: {root.Message}\r\n\r\n"
                                      + ex.ToString();

                        _optionsCloseVisualScope?.ResumeRedraw();
                        MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                    }

                    var sbInfo = new StringBuilder();
                    var localizationPreviewRecipient = string.Empty;

                    try
                    {
                        for (var i = 0; i < tabControl1.TabPages.Count; i++)
                        {
                            var tabPage = tabControl1.TabPages[i];
                            var localizationTarget = tabPage.Control;
                            var tabAccessibleDescription = tabPage.AccessibleDescription;

                            if (localizationTarget is OptionsForm)
                            {
                                tabPage.Title = MyGlobal.OptionsTabName;
                            }
                            else if (localizationTarget is SchemaBrowserForm)
                            {
                                tabPage.Title = MyGlobal.SchemaBrowserTabName;
                            }
                            else if (localizationTarget is SqlHistoryForm)
                            {
                                tabPage.Title = MyGlobal.SqlHistoryTabName;
                            }
                            else if (localizationTarget is OracleCreateTableWizardForm)
                            {
                                tabPage.Title = MyGlobal.CreateTableTabName;
                            }

                            var supportsLocalizationReload = localizationTarget is QueryForm || localizationTarget is OptionsForm || localizationTarget is SchemaBrowserForm || localizationTarget is SqlHistoryForm || localizationTarget is OracleCreateTableWizardForm;

                            if (supportsLocalizationReload && !string.IsNullOrWhiteSpace(tabAccessibleDescription)
                                && !(ReferenceEquals(localizationTarget, sender) && sender is OptionsForm closingOptions && IsOptionsCloseInProgress(closingOptions)))
                            {
                                if (ReferenceEquals(localizationTarget, sender) && sender is OptionsForm previewOptions
                                    && previewOptions.IsLocalizationPreviewInProgress
                                    && string.Equals(tabAccessibleDescription, previewOptions.AccessibleDescription, StringComparison.Ordinal))
                                {
                                    localizationPreviewRecipient = tabAccessibleDescription;
                                }
                                else
                                {
                                    sbInfo.Append($"{tabAccessibleDescription};");
                                }
                            }
                        }
                    }
                    catch (Exception ex)
                    {
                        var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                        _optionsCloseVisualScope?.ResumeRedraw();
                        MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                    }

                    //Only an interactive Options language preview waits for its own final receipt.
                    //The relative order of every other recipient and the close route remain unchanged.
                    if (!string.IsNullOrEmpty(localizationPreviewRecipient))
                    {
                        sbInfo.Append($"{localizationPreviewRecipient};");
                    }

                    var info = sbInfo.ToString();

                    if (!string.IsNullOrWhiteSpace(info))
                    {
                        MyGlobal.InfoFromReloadLocalization = $"ReloadLocalization`{info}";
                    }
                    else
                    {
                        MyGlobal.InfoFromReloadLocalization = string.Empty;
                    }
                }

                try
                {
                    //20220826 這裡要再重新載入一次，要把已切換的資料庫的 MenuItem 變成 Disable
                    switch (_currentSourceType)
                    {
                        case DataSourceType.Oracle:
                            {
                                break;
                            }
                        case DataSourceType.PostgreSql:
                            {
                                LoadPostgreSqlDatabase();
                                break;
                            }
                        case DataSourceType.SqlServer:
                            {
                                LoadSqlServerDatabase();
                                break;
                            }
                        case DataSourceType.MySql:
                            {
                                LoadMySqlDatabase();
                                break;
                            }
                        case DataSourceType.None:
                            {
                                break;
                            }
                    }

                    UpdateTabList();
                    ClearTabTooltip();

                    //這裡要再針對頁籤色彩調整一次
                    tabControl1.BackColor = ColorTranslator.FromHtml(MyGlobal.TabBackColor);
                    tabControl1.ForeColor = ColorTranslator.FromHtml(MyGlobal.TabActiveForeColor);
                    tabControl1.TextInactiveColor = ColorTranslator.FromHtml(MyGlobal.TabInactiveForeColor);
                }
                catch (Exception ex)
                {
                    var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                    _optionsCloseVisualScope?.ResumeRedraw();
                    MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                }
            }
            else if (newValue.StartsWith("TransferSelectSQL`", StringComparison.Ordinal)) //傳遞 SQL (建立新的 Tab)
            {
                var info = newValue.Split('`')[1];

                PasteFromSchemaBrowser(info);
            }
            else if (newValue.StartsWith("UpdateSchemaInformation`", StringComparison.Ordinal)) //20241013
            {
                var sbInfo = new StringBuilder();
                var temp = newValue.Replace("UpdateSchemaInformation`", string.Empty); //忽略呼叫方

                MyGlobal.GlobalTemp5 = string.Empty;

                for (var i = 0; i < tabControl1.TabPages.Count; i++)
                {
                    var tabPage = tabControl1.TabPages[i];
                    var tabAccessibleDescription = tabPage.AccessibleDescription;

                    if (tabPage.Control is QueryForm && temp != tabAccessibleDescription)
                    {
                        sbInfo.Append($"{tabAccessibleDescription};");
                    }
                }

                var info = sbInfo.ToString();

                if (!string.IsNullOrWhiteSpace(info))
                {
                    MyGlobal.InfoFromMDIForm = $"UpdateSchemaInformation`{info}";
                }
                else
                {
                    MyGlobal.InfoFromMDIForm = string.Empty;
                }

                TryBindSharedSchemaExplorerAfterLegacyReload();
            }
            else if (newValue.StartsWith("UpdateSchemaInformationRefreshClick`", StringComparison.Ordinal)) //20241011 在 QueryForm 按下 Refresh 更新 Schema 資訊
            {
                var sbInfo = new StringBuilder();
                var temp = newValue.Replace("UpdateSchemaInformationRefreshClick`", string.Empty); //忽略呼叫方

                MyGlobal.GlobalTemp5 = string.Empty;

                for (var i = 0; i < tabControl1.TabPages.Count; i++)
                {
                    var tabPage = tabControl1.TabPages[i];
                    var tabAccessibleDescription = tabPage.AccessibleDescription;

                    if (tabPage.Control is QueryForm && temp != tabAccessibleDescription)
                    {
                        sbInfo.Append($"{tabAccessibleDescription};");
                    }
                }

                var info = sbInfo.ToString();

                if (!string.IsNullOrWhiteSpace(info))
                {
                    MyGlobal.InfoFromMDIForm = $"UpdateSchemaInformationRefreshClick`{info}";
                }
                else
                {
                    MyGlobal.InfoFromMDIForm = string.Empty;
                }

                TryBindSharedSchemaExplorerAfterLegacyReload();
            }
        }

        private void ApplyPendingBrowserLocalizationBeforeOptionsClose()
        {
            using var trace = TraceLogger.Time("Performance.UI", "MainForm.OptionsClose.BrowserLocalization", context: null);

            var pages = tabControl1.TabPages.Cast<TabPage>().Where(page => page.Control is SchemaBrowserForm).ToArray();

            foreach (var page in pages)
            {
                if (ContainsTabPage(page) && page.Control is SchemaBrowserForm browser && !browser.IsDisposed && !browser.Disposing
                    && !string.IsNullOrEmpty(page.AccessibleDescription)
                    && string.Equals(page.AccessibleDescription, browser.AccessibleDescription, StringComparison.Ordinal))
                {
                    try
                    {
                        browser.ApplyPendingLocalizationBeforeOptionsClose();
                    }
                    catch (Exception ex)
                    {
                        //A visual setting failure is not a transaction failure or a close veto.
                        _optionsCloseVisualScope?.ResumeRedraw();

                        TraceLogger.LogError("MainForm.OptionsClose.BrowserLocalization", ex);
                        ExceptionDialogService.Show(this, ex);
                    }
                }
            }
        }

        internal void RemoveMissingOptionsPreviewLocalizationRecipients(OptionsForm optionsForm)
        {
            if (IsDisposed || Disposing || InvokeRequired || optionsForm == null || optionsForm.IsDisposed
                || optionsForm.Disposing || !optionsForm.IsLocalizationPreviewInProgress)
            {
                return;
            }

            var livePages = tabControl1.TabPages.Cast<TabPage>()
                .Where(page => page.Control != null && !page.Control.IsDisposed && !page.Control.Disposing
                               && !string.IsNullOrEmpty(page.AccessibleDescription)
                               && string.Equals(page.AccessibleDescription, page.Control.AccessibleDescription, StringComparison.Ordinal))
                .ToArray();

            if (!livePages.Any(page => ReferenceEquals(page.Control, optionsForm)))
            {
                return;
            }

            const string command = "ReloadLocalization`";
            var message = MyGlobal.InfoFromReloadLocalization;

            if (string.IsNullOrEmpty(message) || !message.StartsWith(command, StringComparison.Ordinal))
            {
                return;
            }

            var recipients = message.Substring(command.Length).Split(';').Where(identity => !string.IsNullOrEmpty(identity)).ToArray();
            var liveIdentities = new HashSet<string>(livePages.Select(page => page.AccessibleDescription), StringComparer.Ordinal);
            var remaining = recipients.Where(liveIdentities.Contains).ToArray();

            if (remaining.Length != recipients.Length)
            {
                //A page closed between timer deliveries must not strand the preview's Busy cursor.
                //Never skip a live receipt or change the transaction mailbox.
                MyGlobal.InfoFromReloadLocalization = remaining.Length == 0 ? string.Empty : $"{command}{string.Join(";", remaining)};";
            }
        }

        private static void RemoveClosedOptionsLocalizationRecipient(string identity)
        {
            const string command = "ReloadLocalization`";
            var message = MyGlobal.InfoFromReloadLocalization;

            if (string.IsNullOrEmpty(identity) || string.IsNullOrEmpty(message) || !message.StartsWith(command, StringComparison.Ordinal))
            {
                return;
            }

            var recipients = message.Substring(command.Length).Split(';');

            if (!recipients.Contains(identity, StringComparer.Ordinal))
            {
                return;
            }

            //Remove only the closed Options instance, keeping all other recipients in their original order.
            var remaining = recipients.Where(recipient => !string.IsNullOrEmpty(recipient) && !string.Equals(recipient, identity, StringComparison.Ordinal)).ToArray();

            MyGlobal.InfoFromReloadLocalization = remaining.Length == 0 ? string.Empty : $"{command}{string.Join(";", remaining)};";
        }

        private void ReloadQueryEditorSettingsForOpenEditors()
        {
            //Only QueryForm consumes editor settings. Do not leave a shared mailbox waiting for non-recipients.
            var pages = tabControl1.TabPages.Cast<TabPage>().Where(page => page.Control is QueryForm).ToArray();

            foreach (var page in pages)
            {
                if (ContainsTabPage(page) && page.Control is QueryForm query && !query.IsDisposed && !query.Disposing
                    && !string.IsNullOrEmpty(page.AccessibleDescription)
                    && string.Equals(page.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal))
                {
                    query.ReloadQueryEditorSettingsFromHost();
                }
            }
        }

        private void RefreshTableEditColorsForOpenBrowsers()
        {
            foreach (TabPage page in tabControl1.TabPages)
            {
                if (page.Control is SchemaBrowserForm browser && !browser.IsDisposed && !browser.Disposing)
                {
                    browser.RefreshTableEditColors();
                }
            }
        }

        private void BroadcastCommitRollbackButtonState(bool enabled)
        {
            var descriptions = GetCommitRollbackButtonBroadcastAccessibleDescriptions();

            if (descriptions.Count == 0)
            {
                return;
            }

            //Revoke the previous data baseline before a newer message can replace the mailbox.
            if (!enabled)
            {
                foreach (TabPage page in tabControl1.TabPages)
                {
                    if (page.Control is SchemaBrowserForm browser && !browser.IsDisposed && !browser.Disposing)
                    {
                        browser.MarkBrowserDataRefreshRequiredAfterTransaction();
                    }
                }
            }

            var command = enabled ? "UpdateCommitRollbackButton`" : "ExecuteCommitRollback`";

            MyGlobal.InfoFromMDIForm = $"{command}{string.Join(";", descriptions)};";
        }

        private List<string> GetCommitRollbackButtonBroadcastAccessibleDescriptions()
        {
            return tabControl1.TabPages.Cast<TabPage>()
                                       .Where(ShouldBroadcastCommitRollbackButtonState)
                                       .Select(tab => tab.AccessibleDescription)
                                       .Where(description => !string.IsNullOrWhiteSpace(description))
                                       .Distinct()
                                       .ToList();
        }

        private bool ShouldBroadcastCommitRollbackButtonState(TabPage tab)
        {
            return tab?.Control is QueryForm || tab?.Control is SchemaBrowserForm;
        }

        private List<string> GetNormalQueryFormAccessibleDescriptions()
        {
            return tabControl1.TabPages.Cast<TabPage>()
                                       .Where(tab => tab.Control is QueryForm)
                                       .Select(tab => tab.AccessibleDescription)
                                       .Where(description => !string.IsNullOrWhiteSpace(description))
                                       .Distinct()
                                       .ToList();
        }

        private void ApplyEditorTabState(QueryForm source, string displayTitle, string tooltip, bool isDirty)
        {
            if (IsDisposed || Disposing || source == null || source.IsDisposed || source.Disposing
                || string.IsNullOrWhiteSpace(source.AccessibleDescription))
            {
                return;
            }

            foreach (TabPage tabPage in tabControl1.TabPages)
            {
                if (!ReferenceEquals(tabPage.Control, source)
                    || !string.Equals(tabPage.AccessibleDescription, source.AccessibleDescription, StringComparison.Ordinal))
                {
                    continue;
                }

                var titleChanged = !string.Equals(tabPage.Title, displayTitle, StringComparison.Ordinal);

                tabPage.Title = displayTitle;
                tabPage.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, isDirty ? "SQL Editor Red 16x16.ico" : "SQL Editor Blue 16x16.ico");

                //Only a changed title geometry or changed text for the actual hovered tab invalidates the hover.
                if (titleChanged || (ReferenceEquals(_hoveredTooltipPage, tabPage) && !string.Equals(_tabToolTip, tooltip, StringComparison.Ordinal)))
                {
                    ClearTabTooltip();
                }

                if (titleChanged)
                {
                    UpdateTabList();
                }

                return;
            }
        }

        private static string ResolveTabTooltip(TabPage tabPage)
        {
            if (tabPage == null)
            {
                return string.Empty;
            }

            if (tabPage.Control is QueryForm query && query.HasSavedFile)
            {
                //Title is the current published UI projection, not file identity or save authority.
                var dirtyPrefix = tabPage.Title.StartsWith("*", StringComparison.Ordinal) ? "*" : string.Empty;

                return $"{dirtyPrefix}{query.SavedFilePath}";
            }

            return tabPage.Title;
        }

        private bool IsTabTooltipSuppressed()
        {
            return IsDisposed || Disposing || !_isFormLoadFinished || _toolTip1 == null || _tabTooltipTimer == null
                   || _deferFileOpeningPaint || _queryEditorCloseVisualScope?.IsActive == true
                   || _isClosingTabPages || _isClosingApplication || Application.UseWaitCursor
                   || !ContainsFocus || !Enabled || Control.MouseButtons != MouseButtons.None
                   || tabControl1 == null || tabControl1.IsDisposed || tabControl1.Disposing
                   || !tabControl1.IsHandleCreated || !tabControl1.Visible || !tabControl1.Enabled;
        }

        private void ClearTabTooltip()
        {
            if (_hoveredTooltipPage == null && !_tabTooltipShown)
            {
                return;
            }

            var wasShown = _tabTooltipShown;

            //Release the managed candidate before any native callback can reenter this method.
            _hoveredTooltipPage = null;
            _tabToolTip = string.Empty;
            _tabTooltipShown = false;

            if (IsDisposed || Disposing || _tabTooltipTimer == null)
            {
                return; //The form's component container owns disposal.
            }

            try
            {
                _tabTooltipTimer.Stop();

                if (wasShown && _toolTip1 != null && tabControl1 != null
                    && !tabControl1.IsDisposed && !tabControl1.Disposing && tabControl1.IsHandleCreated)
                {
                    _toolTip1.Hide(tabControl1);
                }
            }
            catch (Exception ex)
            {
                //Tooltip cleanup must not prevent file, tab or application lifecycle operations.
                TraceLogger.LogError("MainForm.ClearTabTooltip", ex);
            }
        }

        private void UpdateTabTooltip(TabPage hoveredPage)
        {
            if (IsTabTooltipSuppressed() || hoveredPage == null || hoveredPage.IsDisposed || hoveredPage.Disposing)
            {
                ClearTabTooltip();
                return;
            }

            var tooltip = ResolveTabTooltip(hoveredPage);

            if (string.IsNullOrEmpty(tooltip))
            {
                ClearTabTooltip();

                return;
            }

            //Do not restart the dwell or redisplay an expired popup on the same page/text.
            if (ReferenceEquals(_hoveredTooltipPage, hoveredPage) && string.Equals(_tabToolTip, tooltip, StringComparison.Ordinal))
            {
                return;
            }

            ClearTabTooltip();

            _hoveredTooltipPage = hoveredPage;
            _tabToolTip = tooltip;
            _tabTooltipTimer.Interval = _toolTip1.InitialDelay;
            _tabTooltipTimer.Start();
        }

        private void ShowPendingTabTooltip(object sender, EventArgs e)
        {
            _tabTooltipTimer.Stop();

            try
            {
                var hoveredPage = _hoveredTooltipPage;

                if (IsTabTooltipSuppressed() || hoveredPage == null || hoveredPage.IsDisposed || hoveredPage.Disposing
                    || !ContainsTabPage(hoveredPage) || string.IsNullOrEmpty(_tabToolTip))
                {
                    ClearTabTooltip();

                    return;
                }

                var mousePosition = tabControl1.PointToClient(Cursor.Position);

                if (!tabControl1.TabsAreaRect.Contains(mousePosition)
                    || !ReferenceEquals(hoveredPage, tabControl1.TabPageFromPoint(mousePosition))
                    || !string.Equals(_tabToolTip, ResolveTabTooltip(hoveredPage), StringComparison.Ordinal))
                {
                    ClearTabTooltip();

                    return;
                }

                //Use a finite, explicit popup below the header rather than registering text for the whole host.
                var location = new Point(mousePosition.X, tabControl1.TabsAreaRect.Bottom + 2);

                _tabTooltipShown = true;
                _toolTip1.Show(_tabToolTip, tabControl1, location, _toolTip1.AutoPopDelay);
            }
            catch (Exception ex)
            {
                ClearTabTooltip();

                TraceLogger.LogError("MainForm.ShowPendingTabTooltip", ex);
            }
        }

        private void tabControl1_MouseMove(object sender, MouseEventArgs e)
        {
            if (IsTabTooltipSuppressed())
            {
                ClearTabTooltip();

                return;
            }

            var mousePosition = e.Location;

            if (!tabControl1.TabsAreaRect.Contains(mousePosition))
            {
                ClearTabTooltip();

                return;
            }

            var hoveredPage = tabControl1.TabPageFromPoint(mousePosition);

            if (hoveredPage == null)
            {
                ClearTabTooltip();

                return;
            }

            UpdateTabTooltip(hoveredPage);
        }

        private void tabControl1_MouseLeave(object sender, EventArgs e)
        {
            ClearTabTooltip();
        }

        internal bool IsActiveSchemaBrowser(SchemaBrowserForm browser)
        {
            var active = browser != null && !IsDisposed && !Disposing && !InvokeRequired
                         && _hasLogicalWorkspaceConnection && !_isClosingApplication && !_isClosingTabPages
                         && !browser.IsDisposed && !browser.Disposing
                         && ReferenceEquals(tabControl1.SelectedTab?.Control, browser);

            if (!active && TraceLogger.IsEnabled && !IsDisposed && !Disposing && !InvokeRequired)
            {
                TraceLogger.LogStage("SchemaBrowser", "BTR.HostGate", new TraceLogContext
                {
                    Message = $"WorkspaceConnected={_hasLogicalWorkspaceConnection}; ClosingApplication={_isClosingApplication}; ClosingTabs={_isClosingTabPages}; "
                              + $"BrowserDisposed={browser?.IsDisposed}; BrowserDisposing={browser?.Disposing}; SelectedBrowser={ReferenceEquals(tabControl1.SelectedTab?.Control, browser)}"
                });
            }

            return active;
        }

        private void tabControl1_SelectionChanged(object sender, EventArgs e)
        {
            ClearTabTooltip();
            RequestSelectedFileWatchCheck();

            if (tabControl1.SelectedTab?.Control is SchemaBrowserForm browser)
            {
                browser.QueueTransactionDataReload();
            }
        }

        private void btnNewSqlEditor_Click(object sender, EventArgs e)
        {
            CreateNewTab("Query", CheckTabNameExist()); //開新檔案的按鈕：開啟一個空白的 SQL Editor
        }

        private void ClearRecentFilesMenu()
        {
            var items = mnuRecentFiles.DropDownItems.Cast<ToolStripItem>().ToArray();

            mnuRecentFiles.DropDownItems.Clear();

            foreach (var item in items)
            {
                item.Dispose();
            }
        }

        private void PrepareRecentFilesMenu()
        {
            ClearRecentFilesMenu();

            mnuRecentFiles.DropDownItems.Add(new ToolStripMenuItem("—") { Enabled = false });
            mnuRecentFiles.Enabled = _hasLogicalWorkspaceConnection;
        }

        private void LoadRecentList()
        {
            var i = 0;
            var recentFiles = new List<string>();

            if (!_hasLogicalWorkspaceConnection)
            {
                return;
            }

            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.LoadRecentList", context: null);

            ClearRecentFilesMenu();

            try
            {
                var sbSql = new StringBuilder();

                sbSql.AppendLine("SELECT AttributeText FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser.Replace("'", "''")}'");
                sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
                sbSql.AppendLine("   AND AttributeKey = 'RecentFile'");
                sbSql.Append(" ORDER BY AttributeDate DESC");

                var sql = sbSql.ToString();
                var dtRecent = JasonQueryRepository.ExecQuery(sql);
                var favoriteQty = MyLibrary.MyFavoriteQty - 1; //從 0 開始，要減 1

                foreach (DataRow dr in dtRecent?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    if (i <= favoriteQty) //從 0 開始，要減 1
                    {
                        var attributeText = dr.GetSafeString("AttributeText");

                        i++;
                        recentFiles.Add(attributeText);
                    }
                    else
                    {
                        break;
                    }
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }

            var k = 0;

            if (i == 0)
            {
                mnuRecentFiles.DropDownItems.Add(new ToolStripMenuItem("—") { Enabled = false });
            }
            else
            {
                mnuRecentFiles.Enabled = true;

                _languageText = LocalizationHelper.GetLanguageString("Empty Recent Files", "form", GetType().Name, "menu", "EmptyRecentFiles", "Text");
                mnuRecentFiles.DropDownItems.Add(_languageText);
                mnuRecentFiles.DropDownItems[k].Tag = "Empty Recent Files";

                mnuRecentFiles.DropDownItems[k].Image = IconManager.GetImage(MyGlobal.IconLibrary, "Delete 16x16.ico");
                mnuRecentFiles.DropDownItems[k].Click += new EventHandler(RecentFileClick);
                mnuRecentFiles.DropDownItems.Add("-");

                k = 2; //因為前面有加上一個 "Empty Recent Files List" and "-"，所以這裡要改成從 2 開始，否則不會觸發 menu event

                foreach (var fileRecent in recentFiles)
                {
                    //獨立下拉功能表
                    mnuRecentFiles.DropDownItems.Add($"{k - 1}: {Path.GetFileName(fileRecent)}"); //add the menu to "recent" menu
                    mnuRecentFiles.DropDownItems[k].ToolTipText = fileRecent;
                    mnuRecentFiles.DropDownItems[k].Tag = fileRecent;
                    mnuRecentFiles.DropDownItems[k].Click += RecentFileClick;

                    k++;
                }
            }
        }

        private void SaveRecentList(string path)
        {
            SaveRecentList(new[] { path }, MyGlobal.DomainUser, JasonQueryRepository.DbMotherPid);
        }

        private void SaveRecentList(IReadOnlyList<string> paths, string domainUser, string motherPid)
        {
            if (!_hasLogicalWorkspaceConnection || paths.Count == 0
                || !string.Equals(domainUser, MyGlobal.DomainUser, StringComparison.Ordinal)
                || !string.Equals(motherPid, JasonQueryRepository.DbMotherPid, StringComparison.Ordinal))
            {
                return;
            }

            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.SaveRecentList", context: null);

            try
            {
                JasonQueryRepository.SaveRecentFiles(paths, domainUser, motherPid);
            }
            catch (Exception ex)
            {
                ReleaseFileOpeningRedrawForDialog();

                ExceptionDialogService.Show(this, ex);
            }
        }

        private void EmptyRecentFiles()
        {
            var domainUser = MyGlobal.DomainUser.Replace("'", "''");
            var sbSql = new StringBuilder();

            sbSql.AppendLine("DELETE FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{domainUser}'");
            sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
            sbSql.Append("   AND AttributeKey = 'RecentFile'");

            JasonQueryRepository.ExecNonQuery(sbSql.ToString());
        }

        private void RemoveRecentFiles(string path)
        {
            try
            {
                var sbSql = new StringBuilder();

                path = path.Replace("'", "''");
                sbSql.AppendLine("DELETE FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser.Replace("'", "''")}'");
                sbSql.AppendLine($"   AND MPID = {JasonQueryRepository.DbMotherPid}");
                sbSql.AppendLine("   AND AttributeKey = 'RecentFile'");
                sbSql.Append($"   AND AttributeText = '{path}'");

                var sql = sbSql.ToString();

                JasonQueryRepository.ExecNonQuery(sql);
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void RecentFileClick(object sender, EventArgs e)
        {
            var fileName = string.Empty;

            if (sender is ToolStripMenuItem mnuItem)
            {
                fileName = TextHelper.GetSafeString(mnuItem.Tag);
            }

            if (fileName == "Empty Recent Files")
            {
                var message = "Are you sure you want to empty \"Recent Files\" ?";

                message = LocalizationHelper.GetLanguageString(message, "form", GetType().Name, "msg", "EmptyRecentFiles", "Text");

                if (MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.YesNo, MessageBoxIcon.Question) != DialogResult.Yes)
                {
                    return;
                }

                EmptyRecentFiles();
            }
            else
            {
                OpenFileSelection(new[] { fileName }, "Query1");
            }
        }

        private void mnuOptions_Click(object sender, EventArgs e)
        {
            if (!string.IsNullOrEmpty(MyGlobal.RequireToRestart))
            {
                MessageBox.Show(MyGlobal.RequireToRestart, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }

            var title = tabControl1.TabPages.Cast<TabPage>().Aggregate(string.Empty, (current, theTab) => current + theTab.Title.Trim().Replace("*", string.Empty) + ";");

            title += MyGlobal.OptionsTabName;
            MyGlobal.GlobalTemp = title;

            if (!TrySelectSpecialTab<OptionsForm>())
            {
                //Keep the opening cursor active through construction, Load and tab creation.
                var previousUseWaitCursor = Application.UseWaitCursor;
                var previousCursor = Cursor.Current;

                try
                {
                    Application.UseWaitCursor = true;
                    Cursor.Current = Cursors.WaitCursor;

                    CreateNewTab(MyGlobal.OptionsTabName, MyGlobal.OptionsTabName); //從主選單開啟選項頁籤
                }
                finally
                {
                    try
                    {
                        Application.UseWaitCursor = previousUseWaitCursor;
                    }
                    finally
                    {
                        Cursor.Current = previousCursor;
                    }
                }
            }

            //20200825 改成可重複開啟 (第二次開啟，自動切換到該頁籤)
            mnuOptions.Checked = true;
        }

        private void mnuSqlHistory_Click(object sender, EventArgs e)
        {
            if (!TrySelectSpecialTab<SqlHistoryForm>())
            {
                //Keep the opening cursor active through construction, Load and tab creation.
                var previousUseWaitCursor = Application.UseWaitCursor;
                var previousCursor = Cursor.Current;

                try
                {
                    Application.UseWaitCursor = true;
                    Cursor.Current = Cursors.WaitCursor;

                    CreateNewTab(MyGlobal.SqlHistoryTabName, MyGlobal.SqlHistoryTabName); //從主選單開啟SQL歷史記錄頁籤
                }
                finally
                {
                    try
                    {
                        Application.UseWaitCursor = previousUseWaitCursor;
                    }
                    finally
                    {
                        Cursor.Current = previousCursor;
                    }
                }
            }

            mnuSqlHistory.Checked = tabControl1.TabPages.Cast<TabPage>().Any(page => page.Control is SqlHistoryForm history && !history.IsDisposed && !history.Disposing);
        }

        private void mnuSchemaBrowser_Click(object sender, EventArgs e)
        {
            if (IsSqlServer && DatabaseSqlExecutor.DbServerVersion == "2000")
            {
                var temp = LocalizationHelper.GetLanguageString("The function is not yet complete!", "Global", "Global", "msg", "FunctionNotYet", "Text");

                _languageText = $"for SQL Server 2000 (or lower)\r\n{temp}";

                MessageBox.Show(_languageText, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);

                return;
            }

            //20231011 允許重複開啟多個 SchemaBrowser
            //Count existing Browsers without selecting one before the new page is ready.
            var hasExistingBrowser = tabControl1.TabPages.Cast<TabPage>().Any(page => page.Control is SchemaBrowserForm browser && !browser.IsDisposed && !browser.Disposing);
            var pageCreated = CreateNewTabCore(MyGlobal.SchemaBrowserTabName, MyGlobal.SchemaBrowserTabName, string.Empty, string.Empty, string.Empty, null);

            if (pageCreated?.Control is SchemaBrowserForm)
            {
                AppConfigHelper.HasMultiOpenSchemaBrowser = hasExistingBrowser;
                mnuSchemaBrowser.Checked = true;
            }
        }

        private void mnuGenerateSqlStatement_Click(object sender, EventArgs e)
        {
            using (var form = new GenerateSqlForm())
            {
                var (formWidth, formHeight) = UIHelper.GetFormWidthHeightSettings(MyGlobal.DomainUser, "GenerateSqlFormWidth", "GenerateSqlFormHeight", defaultWidth: form.ClientSize.Width, defaultHeight: form.ClientSize.Height);

                form.ClientSize = new Size(formWidth - 16, formHeight - 38);
                form.ShowDialog();
            }
        }

        private void mnuSchemaSearch_Click(object sender, EventArgs e)
        {
            //using (var form = new SchemaSearchForm())
            //{
            //    var (formWidth, formHeight) = TextHelper.GetFormDimensionSettings(MyGlobal.sDomainUser, "SchemaSearchFormWidth", "SchemaSearchFormHeight", defaultWidth: form.ClientSize.Width, defaultHeight: form.ClientSize.Height);

            //    form.ClientSize = new Size(formWidth - 16, formHeight - 38);
            //    form.ShowDialog();
            //}
        }

        private void mnuCreateTable_Click(object sender, EventArgs e)
        {
            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                case DataSourceType.PostgreSql:
                    {
                        if (!TrySelectSpecialTab<OracleCreateTableWizardForm>())
                        {
                            CreateNewTab(MyGlobal.CreateTableTabName, MyGlobal.CreateTableTabName);
                        }

                        mnuCreateTable.Enabled = false;
                        mnuCreateTable.Checked = true;

                        break;
                    }
                case DataSourceType.SqlServer:
                case DataSourceType.MySql:
                    {
                        break;
                    }
                case DataSourceType.None:
                    {
                        break;
                    }
            }
        }

        private void mnuImportTableData_Click(object sender, EventArgs e)
        {
            //var form = new OracleImportTableDataWizardForm();

            //form.ShowInTaskbar = false;
            //form.TopLevel = true; //只在 JasonQuery 最上層顯示
            //form.Show(this); //20250227 此處要加上 this，TopLevel 才會有效果
            //form.Refresh();
        }

        protected override void WndProc(ref Message m)
        {
            const int WM_SYSCOMMAND = 0x0112;
            const int SC_CLOSE = 0xF060;

            if (m.Msg == WM_SYSCOMMAND && (int)m.WParam == SC_CLOSE) //使用者將 MainForm 整個關閉
            {
                using (TraceLogger.Time("BeforeCloseApplication - WndProc"))
                {
                    if (!TryPrepareApplicationClose())
                    {
                        return;
                    }
                }
            }

            base.WndProc(ref m);
        }

        //Only the outer close attempt consumes a deferred F7 refresh request.
        private bool TryPrepareApplicationClose()
        {
            if (_isClosingApplication)
            {
                return false;
            }

            //An exception is not an explicit cancellation that authorizes metadata work.
            var canClose = true;

            try
            {
                canClose = BeforeCloseApplication();
                return canClose;
            }
            finally
            {
                CompleteDeferredF7RefreshAfterApplicationClose(canClose);
            }
        }

        private bool BeforeCloseApplication()
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.Close.BeforeCloseApplication", context: null);

            if (_isClosingApplication || _isClosingTabPages || _isFileWatchCheckInProgress || IsDisposed || Disposing)
            {
                return false;
            }

            _isClosingApplication = true;

            try
            {
                //Each accepted application-close request needs its own transaction decision.
                MyGlobal.CommitRollbackCheck = -1;

                var sb = new StringBuilder();

                using (TraceLogger.Time("Performance.UI", "MainForm.Close.TransactionCheck", context: null))
                {
                    sb.Append("CloseQueryFormAndCheckCommit`");

                    //判斷是否需要 Commit，由使用者決定
                    foreach (TabPage theTab in tabControl1.TabPages)
                    {
                        var accessibleDescription = theTab.AccessibleDescription;

                        if (theTab.Control is QueryForm)
                        {
                            sb.Append(accessibleDescription).Append(';');
                        }
                    }

                    MyGlobal.GlobalTemp = sb.ToString();

                    if (string.IsNullOrEmpty(MyGlobal.GlobalTemp) || MyGlobal.GlobalTemp == "CloseQueryFormAndCheckCommit`") //沒有開啟 Editor，所以不需要 Commit
                    {
                        if (TransactionRecoveryState.Current.IsRequired)
                        {
                            if (!TransactionRecoveryState.Current.TryConfirmClose(() =>
                                MessageBox.Show(this, DatabaseTransactionActionHelper.GetRecoveryCloseConsentMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2) == DialogResult.Yes))
                            {
                                MyGlobal.GlobalTemp = string.Empty;
                                return false;
                            }

                            MyGlobal.CommitRollbackCheck = QueryForm.RecoveryCloseApproved;
                        }
                        else
                        {
                            MyGlobal.CommitRollbackCheck = 0;
                        }

                        MyGlobal.GlobalTemp = string.Empty; //沒有開啟 Editor
                    }

                    while (MyGlobal.CommitRollbackCheck == -1 && !string.IsNullOrEmpty(MyGlobal.GlobalTemp))
                    {
                        Application.DoEvents();
                    }

                    if (MyGlobal.CommitRollbackCheck == 2)
                    {
                        //使用者取消，不用關閉了
                        return false; //這裡要用 return，否則程式還是會被整個關閉
                    }
                }

                var recoveryCloseApproved = MyGlobal.CommitRollbackCheck == QueryForm.RecoveryCloseApproved;

                //20240823 此處設定由 -1 改為 0，方便關閉 Schema Brower 時，判斷是否由 Main Form 關閉的
                MyGlobal.CommitRollbackCheck = 0; //Mark the application-close phase for SchemaBrowser.

                //Confirm all live Browsers directly; a transaction notification must never block application close.
                using (TraceLogger.Time("Performance.UI", "MainForm.Close.SchemaBrowserCheck", context: null))
                {
                    if (!TryConfirmApplicationBrowserClose())
                    {
                        return false;
                    }
                }

                //Recovery consent is not permission to bypass local-edit, backup or Save As checks.
                if (recoveryCloseApproved)
                {
                    var canClose = AppConfigHelper.IsBackupFile ? TryPersistDirtyEditorBackupsBeforeClose() : CloseTabBeforeCloseApplication();

                    if (canClose)
                    {
                        ReleaseRecoveryConnectionBeforeExit();
                    }

                    return canClose;
                }

                if (TransactionRecoveryState.Current.IsRequired)
                {
                    MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return false;
                }

                //Backup-enabled exit requires successful persistence of every dirty editor.
                if (AppConfigHelper.IsBackupFile)
                {
                    return TryPersistDirtyEditorBackupsBeforeClose() && !TransactionRecoveryState.Current.IsRequired;
                }

                //20250903 使用者沒有啟用備份，此處用函數判斷是否需要存檔並繼續「關閉」JasonQuery
                return CloseTabBeforeCloseApplication() && !TransactionRecoveryState.Current.IsRequired;
            }
            finally
            {
                //A cancelled Save As, declined SchemaBrowser close or exception must not leak the previous decision.
                MyGlobal.CommitRollbackCheck = -1;
                _isClosingApplication = false;
            }
        }

        private bool TryConfirmApplicationBrowserClose()
        {
            //Capture the exact hosted Browser identities before showing any confirmation.
            var targets = tabControl1.TabPages.Cast<TabPage>()
                                     .Where(page => page.Control is SchemaBrowserForm)
                                     .Select(page => new { Page = page, Browser = (SchemaBrowserForm)page.Control, Identity = page.AccessibleDescription })
                                     .ToArray();

            foreach (var target in targets)
            {
                if (!IsCurrentApplicationBrowserCloseTarget(target.Page, target.Browser, target.Identity)
                    || !target.Browser.TryConfirmTabClose()
                    || !IsCurrentApplicationBrowserCloseTarget(target.Page, target.Browser, target.Identity))
                {
                    return false;
                }
            }

            //A modal confirmation can pump messages. Consent for an old target cannot authorize a new one.
            return tabControl1.TabPages.Cast<TabPage>().Count(page => page.Control is SchemaBrowserForm) == targets.Length
                   && targets.All(target => IsCurrentApplicationBrowserCloseTarget(target.Page, target.Browser, target.Identity));
        }

        private bool IsCurrentApplicationBrowserCloseTarget(TabPage page, SchemaBrowserForm browser, string identity)
        {
            return !IsDisposed && !Disposing && browser != null && !browser.IsDisposed && !browser.Disposing
                   && !browser.InvokeRequired && ContainsTabPage(page) && ReferenceEquals(page.Control, browser)
                   && !string.IsNullOrEmpty(identity) && string.Equals(page.AccessibleDescription, identity, StringComparison.Ordinal)
                   && string.Equals(browser.AccessibleDescription, identity, StringComparison.Ordinal);
        }

        private void ReleaseRecoveryConnectionBeforeExit()
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.Close.ReleaseRecoveryConnection", context: null);

            //Called only after explicit Recovery consent and successful existing close checks.
            //Normal provider resource cleanup is not evidence of transaction completion.
            var disconnected = false;
            var diagnostic = string.Empty;

            try
            {
                switch (_currentSourceType)
                {
                    case DataSourceType.Oracle:
                        {
                            disconnected = MyGlobal.OracleReader?.Disconnect() ?? false;
                            break;
                        }
                    case DataSourceType.PostgreSql:
                        {
                            disconnected = MyGlobal.PostgreSqlReader?.Disconnect() ?? false;
                            break;
                        }
                    case DataSourceType.SqlServer:
                        {
                            disconnected = MyGlobal.SqlServerReader?.Disconnect() ?? false;
                            break;
                        }
                    case DataSourceType.MySql:
                        {
                            disconnected = MyGlobal.MySqlReader?.Disconnect() ?? false;
                            break;
                        }
                }
            }
            catch (Exception ex)
            {
                diagnostic = ex.ToString();
            }

            if (TraceLogger.IsEnabled)
            {
                DatabaseTransactionActionHelper.LogRecoveryDiagnostic("RecoveryExitCleanup", $"Provider={_currentSourceType}; Disconnected={disconnected}; Diagnostic={diagnostic}");
            }

            if (!disconnected)
            {
                var warning = DatabaseTransactionActionHelper.GetRecoveryCleanupFailedMessage();

                try
                {
                    //Keep an Error history record even when optional Runtime Logs are disabled.
                    var historyMessage = string.IsNullOrEmpty(diagnostic) ? warning : warning + "\r\n" + diagnostic;

                    JasonQueryRepository.UpdateSqlHistory(JasonQueryRepository.DbMotherPid, MyGlobal.DateTimeNowfff(), string.Empty, string.Empty, 0, "Error", historyMessage, string.Empty, string.Empty);
                }
                catch (Exception ex)
                {
                    DatabaseTransactionActionHelper.LogRecoveryDiagnostic("RecoveryExitHistoryFailed", ex.ToString());
                }

                MessageBox.Show(this, warning, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private bool TryPersistDirtyEditorBackupsBeforeClose()
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.Close.PersistDirtyBackups", context: null);

            foreach (TabPage tabPage in tabControl1.TabPages)
            {
                if (tabPage.Control is QueryForm query && query.IsEditorDirty && !query.TryPersistEditorBackup())
                {
                    return false;
                }
            }

            return true;
        }

        private bool CloseTabBeforeCloseApplication()
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.Close.SaveDirtyEditors", context: null);

            var targets = tabControl1.TabPages.Cast<TabPage>()
                                     .Where(tabPage => tabPage.Control is QueryForm query && query.IsEditorDirty)
                                     .ToArray();

            return CloseTabPages(targets, false);
        }

        private void mnuNewConnection_Click(object sender, EventArgs e)
        {
            try
            {
                LoadConnectionForm();
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void mnuDatabaseConnectionViewMode_Click(object sender, EventArgs e)
        {
            using (var myForm = new ConnectionForm())
            {
                myForm.ShowInTaskbar = false;
                myForm.StartPosition = FormStartPosition.CenterScreen;
                myForm.IsViewMode = true;
                myForm.ShowDialog();
            }
        }

        private void mnuExit_Click(object sender, EventArgs e)
        {
            if (TryPrepareApplicationClose())
            {
                Close();
            }
        }

        private void mnuCompactMDB_Click(object sender, EventArgs e)
        {
            //
        }

        private void mnuAbout_Click(object sender, EventArgs e)
        {
            using (var form = new AboutForm())
            {
                form.ShowDialog();
            }
        }

        private void mnuCheckForUpdatesManually_Click(object sender, EventArgs e)
        {
            using (var form = new UpdateForm())
            {
                form.ShowDialog();
            }
        }

        private void mnuUpdateNow_Click(object sender, EventArgs e)
        {
            var executeName = $@"{Application.StartupPath}\Updater.exe";

            if (File.Exists(executeName))
            {
                var infoExe = new ProcessStartInfo
                {
                    FileName = executeName,
                    WorkingDirectory = $@"{Application.StartupPath}\",
                    Arguments = $"{LocalizationHelper.LocalizationCode}|{LocalizationHelper.XmlFileName}",
                    UseShellExecute = false,
                    CreateNoWindow = true,
                    WindowStyle = ProcessWindowStyle.Normal
                };

                Process.Start(infoExe);
            }
            else
            {
                var message = LocalizationHelper.GetLanguageString("File not found:", "form", GetType().Name, "msg", "UpdaterNotFound", "Text");

                MessageBox.Show($"{message}\r\n\r\n{executeName}", AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        }

        private void mnuNewSqlEditor_Click(object sender, EventArgs e)
        {
            CreateNewTab("Query", CheckTabNameExist()); //從主選單開啟新的 SQL Editor 頁籤
        }

        private void mnuOpenQueryFile_Click(object sender, EventArgs e)
        {
            OpenFile();
        }

        internal bool IsOptionsCloseInProgress(OptionsForm optionsForm)
        {
            return _optionsCloseVisualScope?.Owns(optionsForm) == true;
        }

        internal IDisposable BeginOptionsCloseVisualScope(OptionsForm optionsForm)
        {
            if (optionsForm == null || optionsForm.IsDisposed || optionsForm.Disposing || IsDisposed || Disposing
                || InvokeRequired || _isClosingApplication || _optionsCloseVisualScope != null)
            {
                return null;
            }

            var page = tabControl1.TabPages.Cast<TabPage>().FirstOrDefault(target => ReferenceEquals(target.Control, optionsForm)
                       && !string.IsNullOrEmpty(target.AccessibleDescription)
                       && string.Equals(target.AccessibleDescription, optionsForm.AccessibleDescription, StringComparison.Ordinal));

            if (page == null)
            {
                return null;
            }

            var scope = new OptionsCloseVisualScope(this, page, optionsForm);

            _optionsCloseVisualScope = scope;

            try
            {
                scope.BeginBusy();
                return scope;
            }
            catch (Exception ex)
            {
                scope.Dispose();
                TraceLogger.LogError("MainForm.OptionsClose.VisualScope.Enter", ex);

                return null;
            }
        }

        internal void BeginOptionsCloseRedraw(OptionsForm optionsForm)
        {
            if (IsOptionsCloseInProgress(optionsForm))
            {
                _optionsCloseVisualScope.TryBeginRedraw();
            }
        }

        //Scope only the active tab host, never the MainForm, F7 or another window.
        //Busy starts before the operation; redraw deferral starts only once Apply has committed settings.
        private sealed class OptionsCloseVisualScope : IDisposable
        {
            private readonly MainForm _owner;
            private readonly TabPage _page;
            private readonly OptionsForm _options;
            private readonly bool _previousUseWaitCursor;
            private readonly Cursor _previousCursor;
            private IntPtr _redrawHandle;
            private bool _disposed;

            internal OptionsCloseVisualScope(MainForm owner, TabPage page, OptionsForm options)
            {
                _owner = owner;
                _page = page;
                _options = options;
                _previousUseWaitCursor = Application.UseWaitCursor;
                _previousCursor = Cursor.Current;
            }

            internal bool Owns(OptionsForm options)
            {
                return !_disposed && ReferenceEquals(_options, options);
            }

            internal void BeginBusy()
            {
                _owner.ClearTabTooltip();

                Application.UseWaitCursor = true;
                Cursor.Current = Cursors.WaitCursor;

                TraceLogger.LogStage("Performance.UI", "MainForm.OptionsClose.Busy.Enter", context: null);
            }

            internal void TryBeginRedraw()
            {
                if (_disposed || _redrawHandle != IntPtr.Zero || _owner.IsDisposed || _owner.Disposing
                    || _owner._isClosingApplication || _owner._fileOpeningRedrawScope != null
                    || _owner._queryEditorCloseVisualScope?.IsActive == true
                    || !_owner.ContainsTabPage(_page) || !ReferenceEquals(_owner.tabControl1.SelectedTab, _page)
                    || !ReferenceEquals(_page.Control, _options))
                {
                    return;
                }

                var host = _owner.tabControl1;

                if (host.IsDisposed || host.Disposing || !host.IsHandleCreated || !host.Visible)
                {
                    return;
                }

                try
                {
                    var handle = host.Handle;

                    if (host.IsDisposed || host.Disposing || !host.IsHandleCreated || !host.Visible || host.Handle != handle)
                    {
                        return;
                    }

                    _redrawHandle = handle;

                    SendRedrawMessage(_redrawHandle, SetRedrawMessage, IntPtr.Zero, IntPtr.Zero);
                    TraceLogger.LogStage("Performance.UI", "MainForm.OptionsClose.Redraw.Enter", context: null);
                }
                catch (Exception ex)
                {
                    ResumeRedraw();
                    TraceLogger.LogError("MainForm.OptionsClose.Redraw.Enter", ex);
                }
            }

            internal void ResumeRedraw()
            {
                var handle = _redrawHandle;

                _redrawHandle = IntPtr.Zero;

                if (handle == IntPtr.Zero)
                {
                    return;
                }

                try
                {
                    var host = _owner.tabControl1;

                    //The native suspension can affect visibility; always resume the exact live handle.
                    if (host != null && !host.IsDisposed && !host.Disposing && host.IsHandleCreated && host.Handle == handle)
                    {
                        SendRedrawMessage(handle, SetRedrawMessage, new IntPtr(1), IntPtr.Zero);

                        host.Invalidate(true);
                        host.Update();

                        TraceLogger.LogStage("Performance.UI", "MainForm.OptionsClose.Redraw.Exit", context: null);
                    }
                }
                catch (Exception ex)
                {
                    TraceLogger.LogError("MainForm.OptionsClose.Redraw.Exit", ex);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;

                try
                {
                    ResumeRedraw();
                }
                finally
                {
                    try
                    {
                        Application.UseWaitCursor = _previousUseWaitCursor;
                    }
                    catch (Exception ex)
                    {
                        TraceLogger.LogError("MainForm.OptionsClose.RestoreUseWaitCursor", ex);
                    }
                    finally
                    {
                        try
                        {
                            Cursor.Current = _previousCursor;

                            TraceLogger.LogStage("Performance.UI", "MainForm.OptionsClose.Busy.Exit", context: null);
                        }
                        catch (Exception ex)
                        {
                            TraceLogger.LogError("MainForm.OptionsClose.RestoreCursor", ex);
                        }
                        finally
                        {
                            if (ReferenceEquals(_owner._optionsCloseVisualScope, this))
                            {
                                _owner._optionsCloseVisualScope = null;
                            }
                        }
                    }
                }
            }
        }

        private FileOpeningRedrawScope BeginFileOpeningRedraw()
        {
            if (_fileOpeningRedrawScope != null || _queryEditorCloseVisualScope != null || _optionsCloseVisualScope != null
                || _isClosingTabPages || _isClosingApplication || IsDisposed || Disposing)
            {
                return null;
            }

            var scope = new FileOpeningRedrawScope(this);

            //Keep one owner for the full operation, even after a prompt resumes painting.
            _fileOpeningRedrawScope = scope;
            scope.TryBegin();

            return scope;
        }

        internal void ReleaseFileOpeningRedrawForDialog()
        {
            _fileOpeningRedrawScope?.ResumeRedraw(true);
        }

        //Optional native redraw deferral for editor opening only; do not freeze the shared workspace.
        private sealed class FileOpeningRedrawScope : IDisposable
        {
            private readonly MainForm _owner;
            private IntPtr _redrawHandle;
            private bool _disposed;

            internal FileOpeningRedrawScope(MainForm owner)
            {
                _owner = owner;
            }

            internal bool IsRedrawSuspended => _redrawHandle != IntPtr.Zero;

            internal void TryBegin()
            {
                try
                {
                    if (_disposed || IsRedrawSuspended || _owner.IsDisposed || _owner.Disposing)
                    {
                        return;
                    }

                    var host = _owner.tabControl1;

                    if (host == null || host.IsDisposed || host.Disposing || !host.IsHandleCreated || !host.Visible)
                    {
                        return;
                    }

                    var handle = host.Handle;

                    //Only the original live tab host may be suspended.
                    if (host.IsDisposed || host.Disposing || !host.IsHandleCreated || !host.Visible || host.Handle != handle)
                    {
                        return;
                    }

                    _redrawHandle = handle;

                    SendRedrawMessage(_redrawHandle, SetRedrawMessage, IntPtr.Zero, IntPtr.Zero);

                    TraceLogger.LogStage("Performance.UI", "MainForm.OpeningRedrawScope.Enter", context: null);
                }
                catch (Exception ex)
                {
                    ResumeRedraw(true);

                    TraceLogger.LogError("MainForm.OpeningRedrawScope.Enter", ex);
                }
            }

            internal void ResumeRedraw(bool invalidate)
            {
                var handle = _redrawHandle;

                _redrawHandle = IntPtr.Zero;

                if (handle == IntPtr.Zero)
                {
                    return;
                }

                try
                {
                    var host = _owner.tabControl1;

                    //Native redraw suspension can hide the window; visibility is not a restore gate.
                    if (host != null && !host.IsDisposed && !host.Disposing && host.IsHandleCreated && host.Handle == handle)
                    {
                        SendRedrawMessage(handle, SetRedrawMessage, new IntPtr(1), IntPtr.Zero);

                        if (invalidate)
                        {
                            host.Invalidate(true);
                        }

                        TraceLogger.LogStage("Performance.UI", "MainForm.OpeningRedrawScope.Exit", context: null);
                    }
                }
                catch (Exception ex)
                {
                    TraceLogger.LogError("MainForm.OpeningRedrawScope.Exit", ex);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;

                try
                {
                    //The outer managed scope queues the final repaint after native redraw resumes.
                    ResumeRedraw(false);
                }
                finally
                {
                    if (ReferenceEquals(_owner._fileOpeningRedrawScope, this))
                    {
                        _owner._fileOpeningRedrawScope = null;
                    }
                }
            }
        }

        //Defer the final ordinary close visual transition until after consent.
        //Do not suspend the MainForm, shared left workspace or other native hosts.
        private sealed class QueryEditorCloseVisualScope : IDisposable
        {
            private readonly MainForm _owner;
            private readonly TabPage _targetPage;
            private FileOpeningVisualScope _openingVisualScope;
            private IntPtr _redrawHandle;
            private bool _disposed;

            internal QueryEditorCloseVisualScope(MainForm owner, TabPage targetPage)
            {
                _owner = owner;
                _targetPage = targetPage;
            }

            internal bool IsActive => !_disposed && _openingVisualScope != null;

            internal void TryBegin(TabPage page)
            {
                if (_disposed || IsActive || _owner._fileOpeningRedrawScope?.IsRedrawSuspended == true || _owner._optionsCloseVisualScope != null
                    || !ReferenceEquals(page, _targetPage) || !_owner.ContainsTabPage(page))
                {
                    return;
                }

                var host = _owner.tabControl1;

                if (host.IsDisposed || host.Disposing || !host.IsHandleCreated || !host.Visible)
                {
                    return;
                }

                var handle = host.Handle;

                try
                {
                    _openingVisualScope = new FileOpeningVisualScope(_owner, false);

                    //Do not force handle creation or suspend a host that changed during setup.
                    if (host.IsDisposed || host.Disposing || !host.IsHandleCreated || !host.Visible || host.Handle != handle)
                    {
                        Dispose();
                        return;
                    }

                    _redrawHandle = handle;

                    SendRedrawMessage(_redrawHandle, SetRedrawMessage, IntPtr.Zero, IntPtr.Zero);

                    TraceLogger.LogStage("Performance.UI", "MainForm.CloseVisualScope.Enter", context: null);
                }
                catch (Exception ex)
                {
                    //Undo partial setup before falling back to normal close behavior.
                    Dispose();

                    TraceLogger.LogError("MainForm.CloseVisualScope.Enter", ex);
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;

                try
                {
                    var host = _owner.tabControl1;

                    //WM_SETREDRAW may make the native window appear hidden. Do not use Visible as a condition for resuming the original live window.
                    if (_redrawHandle != IntPtr.Zero && !host.IsDisposed && !host.Disposing
                        && host.IsHandleCreated && host.Handle == _redrawHandle)
                    {
                        SendRedrawMessage(_redrawHandle, SetRedrawMessage, new IntPtr(1), IntPtr.Zero);

                        TraceLogger.LogStage("Performance.UI", "MainForm.CloseVisualScope.Exit", context: null);
                    }
                }
                catch (Exception ex)
                {
                    TraceLogger.LogError("MainForm.CloseVisualScope.Exit", ex);
                }
                finally
                {
                    try
                    {
                        //Resume native painting before the outer managed scope queues a repaint.
                        _openingVisualScope?.Dispose();
                    }
                    catch (Exception ex)
                    {
                        TraceLogger.LogError("MainForm.CloseVisualScope.RestoreBusyState", ex);
                    }
                    finally
                    {
                        _openingVisualScope = null;
                        _redrawHandle = IntPtr.Zero;

                        if (ReferenceEquals(_owner._queryEditorCloseVisualScope, this))
                        {
                            _owner._queryEditorCloseVisualScope = null;
                        }
                    }
                }
            }
        }

        //This visual cover belongs only to successful logical workspace opening.
        private sealed class WorkspaceOpeningOverlayScope : IDisposable
        {
            private readonly MainForm _owner;
            private bool _active;

            internal WorkspaceOpeningOverlayScope(MainForm owner)
            {
                _owner = owner;
            }

            internal void Show()
            {
                if (_active || _owner.IsDisposed || _owner.Disposing)
                {
                    return;
                }

                _active = true;

                _owner.picArrow.Visible = false;
                _owner.lblPrompt4NewConnection.Visible = false;
                _owner.pnlWorkspaceOverlay.BringToFront();
                _owner.pnlWorkspaceOverlay.Visible = true;
            }

            public void Dispose()
            {
                if (!_active)
                {
                    return;
                }

                _active = false;

                if (_owner.IsDisposed || _owner.Disposing)
                {
                    return;
                }

                //Preserve the original disconnected prompt if no logical workspace was acquired.
                var showPrompt = !_owner._hasLogicalWorkspaceConnection;

                _owner.picArrow.Visible = showPrompt;
                _owner.lblPrompt4NewConnection.Visible = showPrompt;
                _owner.pnlWorkspaceOverlay.Visible = showPrompt;
            }
        }

        private void SelectSharedSchemaExplorerForFileOpen()
        {
            if (IsDisposed || Disposing || c1DockingTabLeftPanel.IsDisposed || tabLeftSchemaExplorer.IsDisposed
                || !tabLeftSchemaExplorer.TabVisible)
            {
                return;
            }

            c1DockingTabLeftPanel.SelectedTab = tabLeftSchemaExplorer;
        }

        //Keep the existing synchronous editor lifecycle; defer only forced opening paints.
        private sealed class FileOpeningVisualScope : IDisposable
        {
            private readonly MainForm _owner;
            private readonly bool _previousDeferOpeningPaint;
            private readonly bool _previousUseWaitCursor;
            private readonly Cursor _previousCursor;
            private bool _disposed;

            internal FileOpeningVisualScope(MainForm owner, bool selectSchemaExplorerForFileOpen = true)
            {
                using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.OpeningVisualScope.Enter", context: null);

                _owner = owner;
                _previousDeferOpeningPaint = owner._deferFileOpeningPaint;
                _previousUseWaitCursor = Application.UseWaitCursor;
                _previousCursor = Cursor.Current;

                try
                {
                    owner._deferFileOpeningPaint = true;
                    owner.ClearTabTooltip();
                    Application.UseWaitCursor = true;
                    Cursor.Current = Cursors.WaitCursor;

                    if (!_previousDeferOpeningPaint)
                    {
                        if (selectSchemaExplorerForFileOpen)
                        {
                            owner.SelectSharedSchemaExplorerForFileOpen();
                        }
                    }
                }
                catch
                {
                    Dispose();

                    throw;
                }
            }

            public void Dispose()
            {
                if (_disposed)
                {
                    return;
                }

                using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.OpeningVisualScope.Exit", context: null);

                _disposed = true;
                _owner._deferFileOpeningPaint = _previousDeferOpeningPaint;

                try
                {
                    //Only the outer scope requests a repaint; a hidden startup host paints normally when shown.
                    if (!_previousDeferOpeningPaint && !_owner.IsDisposed && !_owner.Disposing
                        && _owner.tabControl1.IsHandleCreated && _owner.tabControl1.Visible)
                    {
                        _owner.tabControl1.Invalidate(true);
                    }
                }
                finally
                {
                    try
                    {
                        Application.UseWaitCursor = _previousUseWaitCursor;
                    }
                    finally
                    {
                        Cursor.Current = _previousCursor;
                    }
                }
            }
        }

        private sealed class RecentFileOpeningBatch
        {
            private readonly Action<IReadOnlyList<string>> _publish;
            private readonly List<string> _paths = new List<string>();
            private int _pending;
            private bool _registrationFinished;
            private bool _published;

            internal RecentFileOpeningBatch(Action<IReadOnlyList<string>> publish)
            {
                _publish = publish;
            }

            internal Action<string> Register()
            {
                var index = _paths.Count;

                _paths.Add(null);
                _pending++;

                var completed = false;

                return path =>
                {
                    if (completed)
                    {
                        return;
                    }

                    completed = true;
                    _paths[index] = path;
                    _pending--;

                    PublishIfComplete();
                };
            }

            internal void FinishRegistration()
            {
                _registrationFinished = true;

                PublishIfComplete();
            }

            private void PublishIfComplete()
            {
                if (!_registrationFinished || _pending != 0 || _published)
                {
                    return;
                }

                _published = true;

                var successful = _paths.Where(path => !string.IsNullOrEmpty(path)).ToArray();

                if (successful.Length > 0)
                {
                    _publish(successful);
                }
            }
        }

        private RecentFileOpeningBatch CreateRecentFileOpeningBatch()
        {
            var domainUser = MyGlobal.DomainUser;
            var motherPid = JasonQueryRepository.DbMotherPid;

            return new RecentFileOpeningBatch(paths =>
            {
                if (!_isClosingApplication && !IsDisposed && !Disposing)
                {
                    SaveRecentList(paths, domainUser, motherPid);
                }
            });
        }

        private void OpenFileSelection(IReadOnlyList<string> paths, string functionName = "Query")
        {
            if (paths == null || paths.Count == 0 || !_hasLogicalWorkspaceConnection)
            {
                return;
            }

            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.OpenFile.Selection", context: null);
            var binaryWarnings = new List<(string FileName, string BinaryFileType)>();
            var domainUser = MyGlobal.DomainUser;
            var motherPid = JasonQueryRepository.DbMotherPid;

            try
            {
                using var openingVisualScope = new FileOpeningVisualScope(this);
                using var openingRedrawScope = BeginFileOpeningRedraw();

                var batch = CreateRecentFileOpeningBatch();

                try
                {
                    foreach (var fileName in paths.Where(path => !string.IsNullOrWhiteSpace(path)).Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        if (!IsFileOpeningContextCurrent(domainUser, motherPid))
                        {
                            break;
                        }

                        if (CheckOpenedFilePath(fileName))
                        {
                            if (functionName == "Query1")
                            {
                                var complete = batch.Register();

                                complete(fileName);
                            }

                            continue;
                        }

                        if (TrySelectPendingFile(fileName))
                        {
                            continue;
                        }

                        CreateNewTab(functionName, CheckTabNameExist(), fileName, fileCompleted: batch.Register(),
                                     deferBinaryWarning: (path, type) => binaryWarnings.Add((path, type)));
                    }

                    UpdateTabList();
                }
                catch (Exception ex)
                {
                    ReleaseFileOpeningRedrawForDialog();

                    ExceptionDialogService.Show(this, ex);
                }
                finally
                {
                    batch.FinishRegistration();
                }
            }
            finally
            {
                //Both scopes have disposed before the notification-only warnings are shown.
                if (IsFileOpeningContextCurrent(domainUser, motherPid))
                {
                    ShowDeferredBinaryWarnings(binaryWarnings);
                }
            }
        }

        private void ShowDeferredBinaryWarnings(IReadOnlyList<(string FileName, string BinaryFileType)> binaryWarnings)
        {
            foreach (var warning in binaryWarnings)
            {
                if (_isClosingApplication || IsDisposed || Disposing)
                {
                    break;
                }

                QueryForm.ShowBinaryFileOpenFailedMessageForHost(this, warning.FileName, warning.BinaryFileType);
            }
        }

        private void OpenFile()
        {
            using var of = new OpenFileDialog
            {
                Multiselect = true,
                Title = LocalizationHelper.GetLanguageString("Open File", "Global", "Global", "msg", "OpenFile", "Text"),
                Filter = @"Query file (*.sql)|*.sql|All files (*.*)|*.*".Replace("All files", LocalizationHelper.GetLanguageString("All files", "Global", "Global", "msg", "AllFiles", "Text")).Replace("Query file", LocalizationHelper.GetLanguageString("Query file", "Global", "Global", "msg", "QueryFile", "Text"))
            };

            if (of.ShowDialog() != DialogResult.OK)
            {
                return;
            }

            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.OpenFile.Batch", context: null);

            OpenFileSelection(of.FileNames);
        }

        private void mnuFileSplitter_Click(object sender, EventArgs e)
        {
            using (var form = new FileSplitterForm())
            {
                form.ShowDialog();
            }
        }

        private void mnuFile_Save_Click(object sender, EventArgs e)
        {
            GetActiveQueryForm()?.ExecuteSaveCommand();
        }

        private void mnuFile_SaveAs_Click(object sender, EventArgs e)
        {
            GetActiveQueryForm()?.ExecuteSaveAsCommand();
        }

        private QueryForm GetActiveQueryForm()
        {
            return tabControl1.SelectedTab?.Control as QueryForm;
        }

        private void MainForm_SizeChanged(object sender, EventArgs e)
        {
            _changeFormSizeManually++; //經過這裡，才可以判定是使用者改變 Form 大小，而不是按下「放至最大」「縮至最小」按鈕

            if (Left == -32000 && Top == -32000)
            {
                HideAutoCompleteList();
            }
            else
            {
                AppConfigHelper.MainFormLeft = Left;
                AppConfigHelper.MainFormTop = Top;
            }
        }

        private void MainForm_ResizeBegin(object sender, EventArgs e)
        {
            _changeFormSizeManually++;
        }

        private void MainForm_ResizeEnd(object sender, EventArgs e)
        {
            if (_changeFormSizeManually > 1)
            {
                JasonQueryRepository.UpdateSetting("GlobalConfig", "MainFormWidth", Size.Width.ToString());
                JasonQueryRepository.UpdateSetting("GlobalConfig", "MainFormHeight", Size.Height.ToString());
            }

            _changeFormSizeManually = 0;
            AppConfigHelper.MainFormLeft = Left;
            AppConfigHelper.MainFormTop = Top;
        }

        private static bool VerifyCheckForUpdate(UpdateCheckScheduleOperation operation)
        {
            var sql = string.Empty;
            var result = false;
            var sbSql = new StringBuilder();

            if (operation == UpdateCheckScheduleOperation.Query)
            {
                //查詢是否需要更新
                sbSql.AppendLine("SELECT AttributeDate FROM SystemConfig");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                sbSql.AppendLine("   AND AttributeKey = 'GlobalConfig'");
                sbSql.Append("   AND AttributeName = 'CheckForUpdateDays'");

                sql = sbSql.ToString();

                var dt = JasonQueryRepository.ExecQuery(sql);

                if (dt?.Rows.Count > 0)
                {
                    try
                    {
                        var ts1 = new TimeSpan(Convert.ToDateTime(dt.Rows[0]["AttributeDate"].ToString()).Ticks);
                        var ts2 = new TimeSpan(DateTime.Now.Ticks);
                        var ts = ts1.Subtract(ts2).Duration();

                        if ((ts.Days * 24 + ts.Hours) >= (MyLibrary.CheckForUpdateValue * 24))
                        {
                            result = true;
                        }
                    }
                    catch (Exception)
                    {
                        //日期格式有錯誤
                        sbSql.Clear();
                        sbSql.AppendLine("UPDATE SystemConfig");
                        sbSql.AppendLine($"   SET AttributeDate = '{DateTime.Now:yyyy/MM/dd 00:00:00}'");
                        sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                        sbSql.AppendLine("   AND AttributeKey = 'GlobalConfig'");
                        sbSql.Append("   AND AttributeName = 'CheckForUpdateDays'");

                        sql = sbSql.ToString();
                        JasonQueryRepository.ExecNonQuery(sql);
                        result = true;
                    }
                }
                else
                {
                    sbSql.Clear();
                    sbSql.AppendLine("INSERT INTO SystemConfig");
                    sbSql.AppendLine("       (DomainUser, AttributeKey, AttributeName, AttributeValue, AttributeDate)");
                    sbSql.Append($"VALUES ('{MyGlobal.DomainUser}', 'GlobalConfig', 'CheckForUpdateDays', '{MyLibrary.CheckForUpdateValue}', '{DateTime.Now:yyyy/MM/dd 00:00:00}')");

                    sql = sbSql.ToString();
                    JasonQueryRepository.ExecNonQuery(sql);
                    result = true;
                }
            }
            else
            {
                sbSql.Clear();
                sbSql.AppendLine("UPDATE SystemConfig");
                sbSql.AppendLine($"   SET AttributeDate = '{DateTime.Now:yyyy/MM/dd 00:00:00}'");
                sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                sbSql.AppendLine("   AND AttributeKey = 'GlobalConfig'");
                sbSql.Append("   AND AttributeName = 'CheckForUpdateDays'");

                sql = sbSql.ToString();
                JasonQueryRepository.ExecNonQuery(sql);
            }

            return result;
        }

        private void mnuFile_Click(object sender, EventArgs e)
        {
            UpdateFileMenuState();
        }

        private void mnuFile_MouseHover(object sender, EventArgs e)
        {
            UpdateFileMenuState();
        }

        private void UpdateFileMenuState()
        {
            var hasActiveQueryForm = GetActiveQueryForm() != null;

            mnuFile_Save.Enabled = hasActiveQueryForm;
            mnuFile_SaveAs.Enabled = hasActiveQueryForm;
        }

        private void tmrPendingTransactionIdleCheck_Tick(object sender, EventArgs e)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                tmrPendingTransactionIdleCheck.Enabled = false;
                return;
            }

            var decision = PendingTransactionReminderPolicy.Evaluate
                           (
                               GetPendingTransactionReminderState(),
                               DateTime.Now,
                               MyGlobal.IsPendingTransactionWarning,
                               MyGlobal.PendingTransactionWarningIntervalMilliseconds
                           );

            ApplyPendingTransactionReminderState(decision.State);

            if (!decision.State.IsPending)
            {
                SetPendingTransactionStatus(false);

                return;
            }

            UpdatePendingTransactionElapsedTime();

            if (!decision.ShouldShowWarning)
            {
                tmrPendingTransactionIdleCheck.Enabled = decision.ShouldEnableTimer;
                return;
            }

            tmrPendingTransactionIdleCheck.Enabled = false;

            ShowPendingTransactionIdleWarning();
        }

        private void ShowPendingTransactionIdleWarning()
        {
            try
            {
                var message = LocalizationHelper.GetLanguageString("There is a pending transaction that has not been committed or rolled back.\r\n\r\nPlease return to any QueryForm tab and click the Commit or Rollback button.", "form", GetType().Name, "msg", "PendingTransactionIdleWarning", "Text");

                MessageBox.Show(message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            finally
            {
                if (!TransactionRecoveryState.Current.IsRequired && AppConfigHelper.IsNotCommitYet)
                {
                    var state = PendingTransactionReminderPolicy.ScheduleNextWarning
                                (
                                    GetPendingTransactionReminderState(),
                                    DateTime.Now,
                                    MyGlobal.PendingTransactionWarningIntervalMilliseconds
                                );

                    ApplyPendingTransactionReminderState(state);

                    tmrPendingTransactionIdleCheck.Enabled = true;
                }
                else
                {
                    SetPendingTransactionStatus(false);
                }
            }
        }

        private void mnuCloseConnection_Click(object sender, EventArgs e)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            FlushPendingSharedWorkspaceSplitterPersistence();

            //A settings error dialog may have pumped messages. Retain the existing Recovery gate.
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            var descriptions = tabControl1.TabPages.Cast<TabPage>().Where(tab => tab.Control is QueryForm).Select(tab => tab.AccessibleDescription);
            var temp = $"AutoDisconnect`{string.Join(";", descriptions)};";

            MyGlobal.GlobalTemp = temp;

            mnuNewConnection.Enabled = false;
            mnuOpenConnection.Enabled = true;
            mnuCloseConnection.Enabled = false;

            //20250413 提示使用者
            pnlWorkspaceOverlay.Visible = mnuNewConnection.Enabled;
        }

        private void DisconnectDatabase(bool started = false)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return;
            }

            FlushPendingSharedWorkspaceSplitterPersistence();

            //A settings error dialog may have pumped messages. Retain the existing Recovery gate.
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return;
            }

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        MyGlobal.OracleReader.Disconnect();
                        break;
                    }
                case DataSourceType.PostgreSql:
                    {
                        MyGlobal.PostgreSqlReader.Disconnect();
                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        MyGlobal.SqlServerReader.Disconnect();
                        break;
                    }
                case DataSourceType.MySql:
                    {
                        MyGlobal.MySqlReader.Disconnect();
                        break;
                    }
                case DataSourceType.None:
                    {
                        break;
                    }
            }

            mnuDatabaseConnectionViewMode.Visible = true;

            if (started)
            {
                return;
            }

            mnuNewConnection.Enabled = false;
            mnuOpenConnection.Enabled = true;
            mnuCloseConnection.Enabled = false;

            //20250413 提示使用者
            pnlWorkspaceOverlay.Visible = mnuNewConnection.Enabled;
        }

        private void mnuOpenConnection_Click(object sender, EventArgs e)
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return;
            }

            string result;

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        result = MyGlobal.OracleReader.ConnectTo();

                        if (!string.IsNullOrEmpty(result))
                        {
                            MessageBox.Show(result, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                        }

                        break;
                    }
                case DataSourceType.PostgreSql:
                    {
                        result = MyGlobal.PostgreSqlReader.ConnectTo(DatabaseSqlExecutor.DbConnectionString);

                        if (!string.IsNullOrEmpty(result))
                        {
                            MessageBox.Show(result, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                        }

                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        result = MyGlobal.SqlServerReader.ConnectTo(DatabaseSqlExecutor.DbConnectionString);

                        if (!string.IsNullOrEmpty(result))
                        {
                            MessageBox.Show(result, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                        }

                        break;
                    }
                case DataSourceType.MySql:
                    {
                        result = MyGlobal.MySqlReader.ConnectTo(DatabaseSqlExecutor.DbConnectionString);

                        if (!string.IsNullOrEmpty(result))
                        {
                            MessageBox.Show(result, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
                        }

                        break;
                    }
                case DataSourceType.None:
                    {
                        break;
                    }
            }

            mnuNewConnection.Enabled = false;
            mnuOpenConnection.Enabled = false;
            mnuCloseConnection.Enabled = true;

            //20250413 提示使用者
            pnlWorkspaceOverlay.Visible = mnuNewConnection.Enabled;
        }

        private void mnuReleaseNotes_Click(object sender, EventArgs e)
        {
            //20240309 新增繁體中文 Release Notes
            switch (LocalizationHelper.LocalizationCode)
            {
                case "zh-TW":
                case "zh-CN":
                    {
                        Process.Start("https://jasonquery.org/releasenotes_cht.html");
                        break;
                    }
                default: //English
                    {
                        Process.Start("https://jasonquery.org/releasenotes.html");
                        break;
                    }
            }
        }

        private void mnuReportBugs_Click(object sender, EventArgs e)
        {
            Process.Start("https://jasonquery.org/reportbugs.html");
        }

        private void mnuMainForm_MouseEnter(object sender, EventArgs e)
        {
            //20220725 判斷 Editor 是否有顯示下拉清單？
            _mouseMove = 1;
        }

        private void mnuMainForm_MouseLeave(object sender, EventArgs e)
        {
            _mouseMove = -1;
        }

        private void mnuMainForm_MouseMove(object sender, MouseEventArgs e)
        {
            if (_mouseMove == -1)
            {
                return;
            }

            _mouseMove = -1;

            HideAutoCompleteList();
        }

        private void HideAutoCompleteList() //視窗最小化、滑鼠移到功能表區域
        {
            if (_isClosingTabPages || _isClosingApplication)
            {
                return;
            }

            var sb = new StringBuilder();

            sb.Append("HideAutoCompleteList`");

            foreach (TabPage theTab in tabControl1.TabPages)
            {
                var tabAccessibleDescription = theTab.AccessibleDescription;

                if (theTab.Control is QueryForm)
                {
                    //隱藏 AutoComplete 下拉清單
                    sb.Append(tabAccessibleDescription).Append(";");
                }
            }

            MyGlobal.GlobalTemp = sb.ToString();
        }

        private void LoadPostgreSqlDatabase()
        {
            mnuSwitchDatabase.Visible = true;
            mnuSwitchDatabase.DropDownItems.Clear();

            if (_dtDatabase == null)
            {
                return;
            }

            for (var i = 0; i < _dtDatabase.Rows.Count; i++)
            {
                var dbName = _dtDatabase.Rows[i].GetSafeString("datname");

                mnuSwitchDatabase.DropDownItems.Add(dbName);
                mnuSwitchDatabase.DropDownItems[i].Tag = dbName;
                mnuSwitchDatabase.DropDownItems[i].Enabled = dbName != DatabaseSqlExecutor.DatabaseName;
                //mnuSwitchDatabase.DropDownItems[i].Name = dbName;

                if (dbName == DatabaseSqlExecutor.DatabaseName)
                {
                    //20220825 指定 icon
                    mnuSwitchDatabase.DropDownItems[i].Image = IconManager.GetImage(MyGlobal.IconLibrary, "PostgreSQL 0 16x16.ico");
                    ((ToolStripMenuItem)mnuSwitchDatabase.DropDownItems[i]).Checked = true;
                }

                mnuSwitchDatabase.DropDownItems[i].Click += SwitchDatabase_PostgreSql;
            }
        }

        internal bool OwnsDatabaseSwitchEditor(QueryForm query)
        {
            if (query == null || !ReferenceEquals(query.DatabaseSwitchHost, this) || IsDisposed || Disposing || InvokeRequired)
            {
                return false;
            }

            return !string.IsNullOrWhiteSpace(query.AccessibleDescription)
                   && tabControl1.TabPages.Cast<TabPage>().Any(page => ReferenceEquals(page.Control, query)
                   && string.Equals(page.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal));
        }

        private bool HasPendingBrowserTransactionCompletionNotification()
        {
            const string command = "ExecuteCommitRollback`";
            var message = MyGlobal.InfoFromMDIForm;

            if (string.IsNullOrEmpty(message) || !message.StartsWith(command, StringComparison.Ordinal))
            {
                return false;
            }

            var pages = tabControl1.TabPages.Cast<TabPage>()
                                            .Where(page => ShouldBroadcastCommitRollbackButtonState(page) && !page.Control.IsDisposed && !page.Control.Disposing)
                                            .ToArray();

            var live = new HashSet<string>(pages.Select(page => page.AccessibleDescription), StringComparer.Ordinal);
            var recipients = message.Substring(command.Length).Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries);
            var remaining = recipients.Where(live.Contains).ToArray();

            //An already-closed recipient must not strand the remaining live recipients.
            //Do not remove any live recipient or change other notification kinds.
            if (remaining.Length != recipients.Length || remaining.Length == 0)
            {
                MyGlobal.InfoFromMDIForm = remaining.Length == 0 ? string.Empty : command + string.Join(";", remaining) + ";";
            }

            var browserIds = new HashSet<string>(pages.Where(page => page.Control is SchemaBrowserForm)
                                                      .Select(page => page.AccessibleDescription), StringComparer.Ordinal);

            return remaining.Any(browserIds.Contains);
        }

        internal bool CanProcessDatabaseSwitchRequest()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                return false;
            }

            if (AppConfigHelper.IsNotCommitYet || _isClosingApplication || _isClosingTabPages || _isFileWatchCheckInProgress
                || IsDisposed || Disposing || InvokeRequired || _sharedSchemaPreviewBinding
                || !string.IsNullOrEmpty(MyGlobal.GlobalTemp)
                || !string.IsNullOrEmpty(MyGlobal.GlobalTemp2)
                || !string.IsNullOrEmpty(MyGlobal.GlobalTemp3))
            {
                return false;
            }

            if (HasPendingBrowserTransactionCompletionNotification())
            {
                return false;
            }

            var pages = tabControl1.TabPages.Cast<TabPage>().ToArray();
            var editors = pages.Where(page => page.Control is QueryForm).ToArray();

            return editors.Length > 0
                   && editors.All(page => page.Control is QueryForm query
                                          && ReferenceEquals(query.DatabaseSwitchHost, this)
                                          && query.CanProcessEditorTabClose
                                          && query.CanProcessDatabaseSwitch
                                          && !string.IsNullOrWhiteSpace(query.AccessibleDescription)
                                          && string.Equals(page.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal))
                   && pages.All(page => !(page.Control is SchemaBrowserForm browser) || browser.CanProcessDatabaseSwitch);
        }

        private bool TryConfirmPendingTransactionBeforeDatabaseSwitch()
        {
            if (AppConfigHelper.IsNotCommitYet)
            {
                var message = LocalizationHelper.GetLanguageString(EditorDatabaseSwitchPolicy.PendingMessage, "form", "QueryForm", "msg", "DatabaseSwitchPendingTransaction", "Text");

                MessageBox.Show(this, message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            if (!CanProcessDatabaseSwitchRequest())
            {
                var notReadyMessage = LocalizationHelper.GetLanguageString("The database cannot be switched at this time.\r\n\r\nPlease make sure the current operations have finished and try again.", "form", "MainForm", "msg", "DatabaseSwitchNotReady", "Text");

                MessageBox.Show(this, notReadyMessage, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            return true;
        }

        private void SwitchDatabase_PostgreSql(object sender, EventArgs e)
        {
            if (!(sender is ToolStripMenuItem mnuItem))
            {
                return;
            }

            if (TextHelper.IsNullOrEmptyTag(mnuItem.Tag))
            {
                return;
            }

            var tag = TextHelper.GetSafeString(mnuItem.Tag);
            var originalScope = DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope();

            if (!TryConfirmPendingTransactionBeforeDatabaseSwitch())
            {
                return;
            }

            Application.UseWaitCursor = true;

            var sbTabsInfo = new StringBuilder();

            sbTabsInfo.Append("ReloadSchemaInfo`"); //重新載入 Schema Info

            try
            {
                foreach (TabPage theTab in tabControl1.TabPages)
                {
                    if (!(theTab.Control is QueryForm))
                    {
                        continue;
                    }

                    sbTabsInfo.Append(theTab.AccessibleDescription).Append(";");
                }

                //Only show progress after the strict database switch gate has passed.
                using (var form = new MessageForm())
                {
                    form.Caption = LocalizationHelper.GetLanguageString("Please wait...", "Global", "Global", "msg", "PleaseWait", "Text");

                    form.Info = LocalizationHelper.GetLanguageString("Getting schema information (include all column information of Tables) ...", "Global", "Global", "msg", "GetSchemaInfoIncludeColumn", "Text");

                    form.IsNeedToMovePosition = true;
                    form.StartPosition = FormStartPosition.CenterScreen;
                    form.TopLevel = true;
                    form.Show(this);
                    form.Refresh();

                    //Recheck after showing the progress form; it can process UI messages.
                    if (AppConfigHelper.IsNotCommitYet || !CanProcessDatabaseSwitchRequest()
                        || DatabaseSqlExecutor.CurrentDataSource != DataSourceType.PostgreSql
                        || !originalScope.Equals(DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope()))
                    {
                        return;
                    }

                    var builder = new System.Data.Common.DbConnectionStringBuilder
                    {
                        ConnectionString = DatabaseSqlExecutor.DbConnectionString
                    };

                    builder["Database"] = tag;

                    //Only replace an idle connection. Never publish the requested name before a verified open.
                    var reader = MyGlobal.PostgreSqlReader;

                    if (reader == null || !reader.Disconnect())
                    {
                        throw new InvalidOperationException("PostgreSQL database switch could not close the idle connection.");
                    }

                    var connectError = reader.ConnectTo(builder.ConnectionString);

                    if (!string.IsNullOrEmpty(connectError) || reader.CurrentOpenConnectionId == Guid.Empty
                        || !string.Equals(reader.CurrentOpenDatabaseName, tag, StringComparison.Ordinal))
                    {
                        reader.Disconnect();
                        throw new InvalidOperationException("PostgreSQL database switch connection failed: " + connectError);
                    }

                    var previousDatabase = btnDatabase.Text;

                    DatabaseSqlExecutor.DbConnectionString = builder.ConnectionString;
                    DatabaseSqlExecutor.DatabaseName = tag;
                    btnDatabase.Text = tag;

                    ResetSchemaBrowsersAfterDatabaseSwitch(previousDatabase, tag);
                    BeginSharedSchemaDatabaseSwitch(DataSourceType.PostgreSql);

                    UpdateConnectionTitleAfterDatabaseSwitch();

                    LoadPostgreSqlDatabase(); //切換資料庫後，重新產生功能表資訊

                    var c1Grid = new C1.Win.C1TrueDBGrid.C1TrueDBGrid();

                    DatabaseSqlExecutor.UpdateSchemaData_PostgreSql(c1Grid, false); //切換資料庫後，重新撈取 Schema Info

                    CompleteSharedSchemaDatabaseSwitch(DataSourceType.PostgreSql);

                    MyGlobal.GlobalTemp = sbTabsInfo.ToString();
                }

                Application.UseWaitCursor = false;

                _languageText = LocalizationHelper.GetLanguageString("The database has been switched to {db} successfully!", "form", GetType().Name, "msg", "SwitchedDatabase", "Text").Replace("{db}", tag);
                MessageBox.Show(_languageText, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Information);
            }
            catch (Exception ex)
            {
                //The using block already disposed of MessageForm before this error dialog.
                Application.UseWaitCursor = false;

                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
            finally
            {
                //Also covers the user's Cancel/return path.
                Application.UseWaitCursor = false;
            }
        }

        private void LoadSqlServerDatabase(string database = "")
        {
            mnuSwitchDatabase.Visible = true;
            mnuSwitchDatabase.DropDownItems.Clear();

            if (_dtDatabase == null)
            {
                return;
            }

            if (string.IsNullOrEmpty(database))
            {
                database = DatabaseSqlExecutor.DatabaseName;
            }

            for (var i = 0; i < _dtDatabase.Rows.Count; i++)
            {
                var dbName = _dtDatabase.Rows[i].GetSafeString("name");

                mnuSwitchDatabase.DropDownItems.Add(dbName.Replace("&", "&&"));
                mnuSwitchDatabase.DropDownItems[i].Tag = dbName;
                mnuSwitchDatabase.DropDownItems[i].Enabled = !string.Equals(dbName, database, StringComparison.Ordinal);

                if (string.Equals(dbName, DatabaseSqlExecutor.DatabaseName, StringComparison.Ordinal)) //使用 USE 指令切換
                {
                    //20220825 指定 icon
                    mnuSwitchDatabase.DropDownItems[i].Image = IconManager.GetImage(MyGlobal.IconLibrary, "SQL Server 0 16x16.ico");
                    ((ToolStripMenuItem)mnuSwitchDatabase.DropDownItems[i]).Checked = true;
                }

                mnuSwitchDatabase.DropDownItems[i].Click += SwitchDatabase_SqlServer;
            }
        }

        private void SwitchDatabase_SqlServer(object sender, EventArgs e)
        {
            if (!(sender is ToolStripMenuItem mnuItem))
            {
                return;
            }

            var tag = mnuItem.Tag as string;

            if (string.IsNullOrEmpty(tag))
            {
                return;
            }

            var originalScope = DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope();

            if (!TryConfirmPendingTransactionBeforeDatabaseSwitch())
            {
                return;
            }

            var targetPage = tabControl1.SelectedTab;

            if (!(targetPage?.Control is QueryForm))
            {
                targetPage = tabControl1.TabPages.Cast<TabPage>().FirstOrDefault(tabPage => tabPage.Control is QueryForm);
            }

            if (!(targetPage?.Control is QueryForm query) || query.IsDisposed || query.Disposing
                || string.IsNullOrWhiteSpace(query.AccessibleDescription)
                || !string.Equals(targetPage.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal))
            {
                return;
            }

            Application.UseWaitCursor = true;

            try
            {
                if (!ContainsTabPage(targetPage) || !ReferenceEquals(targetPage.Control, query)
                    || query.IsDisposed || query.Disposing
                    || !string.Equals(targetPage.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal))
                {
                    return;
                }

                if (AppConfigHelper.IsNotCommitYet || !CanProcessDatabaseSwitchRequest()
                    || DatabaseSqlExecutor.CurrentDataSource != DataSourceType.SqlServer
                    || !originalScope.Equals(DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope()))
                {
                    return;
                }

                var accessibleDescription = query.AccessibleDescription;

                MyGlobal.GlobalTemp = $"SQLServerSwitchDatabaseFromMainForm{MyGlobal.Separator}{accessibleDescription};{tag}";

                //Keep the current database identity until the Reader confirms USE.
                BeginSharedSchemaDatabaseSwitch(DataSourceType.SqlServer);
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
            finally
            {
                Application.UseWaitCursor = false;
            }
        }

        private void LoadMySqlDatabase(string database = "")
        {
            mnuSwitchDatabase.Visible = true;
            mnuSwitchDatabase.DropDownItems.Clear();

            if (_dtDatabase == null)
            {
                return;
            }

            if (string.IsNullOrEmpty(database))
            {
                database = DatabaseSqlExecutor.DatabaseName;
            }

            for (var i = 0; i < _dtDatabase.Rows.Count; i++)
            {
                var dbName = _dtDatabase.Rows[i].GetSafeString("name");

                mnuSwitchDatabase.DropDownItems.Add(dbName);
                mnuSwitchDatabase.DropDownItems[i].Tag = dbName;
                mnuSwitchDatabase.DropDownItems[i].Enabled = !string.Equals(dbName, database, StringComparison.CurrentCultureIgnoreCase);

                if (string.Equals(dbName, DatabaseSqlExecutor.DatabaseName, StringComparison.CurrentCultureIgnoreCase)) //使用 USE 指令切換，大小寫會有差異
                {
                    //20220825 指定 icon
                    mnuSwitchDatabase.DropDownItems[i].Image = IconManager.GetImage(MyGlobal.IconLibrary, "MySQL 0 16x16.ico");
                    ((ToolStripMenuItem)mnuSwitchDatabase.DropDownItems[i]).Checked = true;
                }

                mnuSwitchDatabase.DropDownItems[i].Click += SwitchDatabase_MySql;
            }
        }

        private void SwitchDatabase_MySql(object sender, EventArgs e)
        {
            if (!(sender is ToolStripMenuItem mnuItem))
            {
                return;
            }

            var tag = TextHelper.GetSafeString(mnuItem.Tag);

            if (string.IsNullOrEmpty(tag))
            {
                return;
            }

            var originalScope = DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope();

            if (!TryConfirmPendingTransactionBeforeDatabaseSwitch())
            {
                return;
            }

            var targetPage = tabControl1.SelectedTab;

            if (!(targetPage?.Control is QueryForm))
            {
                targetPage = tabControl1.TabPages.Cast<TabPage>().FirstOrDefault(tabPage => tabPage.Control is QueryForm);
            }

            if (!(targetPage?.Control is QueryForm query) || query.IsDisposed || query.Disposing
                || string.IsNullOrWhiteSpace(query.AccessibleDescription)
                || !string.Equals(targetPage.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal))
            {
                return;
            }

            Application.UseWaitCursor = true;

            try
            {
                if (!ContainsTabPage(targetPage) || !ReferenceEquals(targetPage.Control, query)
                    || query.IsDisposed || query.Disposing
                    || !string.Equals(targetPage.AccessibleDescription, query.AccessibleDescription, StringComparison.Ordinal))
                {
                    return;
                }

                if (AppConfigHelper.IsNotCommitYet || !CanProcessDatabaseSwitchRequest()
                    || DatabaseSqlExecutor.CurrentDataSource != DataSourceType.MySql
                    || !originalScope.Equals(DatabaseSqlExecutor.CurrentConnection.CaptureLogicalScope()))
                {
                    return;
                }

                var accessibleDescription = query.AccessibleDescription;

                var temp = string.Join("`", tabControl1.TabPages.Cast<TabPage>()
                                                                .Where
                                                                (
                                                                    tab => tab.Control is QueryForm && tab.AccessibleDescription != accessibleDescription
                                                                )
                                                                .Select
                                                                (
                                                                    tab => tab.AccessibleDescription)
                                                                ) + "`";

                MyGlobal.GlobalTemp = $"MySQLSwitchDatabaseFromMainForm{MyGlobal.Separator}{accessibleDescription};{tag};{temp}";

                //Keep the current database identity until the Reader confirms USE.
                BeginSharedSchemaDatabaseSwitch(DataSourceType.MySql);
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
            finally
            {
                Application.UseWaitCursor = false;
            }
        }

        private void mnuBlobViewer_Click(object sender, EventArgs e)
        {
            try
            {
                using (var form = new BlobViewerForm())
                {
                    MyLibrary.IsBlobReadOnly = true;
                    form.FileName = string.Empty;
                    form.FieldName = string.Empty;

                    var blobViewerFontSize = 0;
                    var sbSql = new StringBuilder();

                    sbSql.AppendLine("SELECT AttributeValue FROM SystemConfig");
                    sbSql.AppendLine($" WHERE DomainUser = '{MyGlobal.DomainUser}'");
                    sbSql.AppendLine("   AND AttributeKey = 'GlobalConfig'");
                    sbSql.Append("   AND AttributeName = 'BlobViewerFontSize'");

                    var sql = sbSql.ToString();
                    var dtData = JasonQueryRepository.ExecQuery(sql);

                    if (dtData?.Rows.Count > 0)
                    {
                        int.TryParse(dtData.Rows[0].GetSafeString(0), out blobViewerFontSize);
                    }
                    else
                    {
                        blobViewerFontSize = 10;
                        JasonQueryRepository.UpdateSetting("GlobalConfig", "BlobViewerFontSize", "10");
                    }

                    //20250426 改寫 Width/Height 取值方法
                    var (formWidth, formHeight) = UIHelper.GetFormWidthHeightSettings(MyGlobal.DomainUser, "BlobViewerFormWidth", "BlobViewerFormHeight", defaultWidth: form.ClientSize.Width, defaultHeight: form.ClientSize.Height);

                    form.ClientSize = new Size(formWidth - 16, formHeight - 38);
                    form.FontSize = blobViewerFontSize;
                    form.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        private void Assistant_Click(object sender, EventArgs e)
        {
            var applicationName = string.Empty;
            var path = string.Empty;
            var mnu = sender as ToolStripMenuItem;
            var tag = TextHelper.GetSafeString(mnu.Tag);

            switch (tag)
            {
                case "Windows Explorer":
                    {
                        applicationName = "explorer.exe";
                        break;
                    }
                case "Notepad":
                    {
                        applicationName = "notepad.exe";
                        break;
                    }
                case "Calculator":
                    {
                        applicationName = "calc.exe";
                        break;
                    }
                case "Paint":
                    {
                        applicationName = "mspaint.exe";
                        break;
                    }
                case "Desktop":
                    {
                        path = Environment.GetFolderPath(Environment.SpecialFolder.Desktop);
                        break;
                    }
                case "Temporary":
                    {
                        path = Path.GetTempPath();
                        break;
                    }
                case "StartupAllUser":
                    {
                        path = Environment.GetFolderPath(Environment.SpecialFolder.CommonStartup);
                        break;
                    }
                case "StartupPersonal":
                    {
                        path = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
                        break;
                    }
                case "JasonQueryLocated":
                    {
                        path = $"/select, {Application.ExecutablePath}";
                        break;
                    }
            }

            if (!string.IsNullOrEmpty(path))
            {
                if (Directory.Exists(path) || tag == "JasonQueryLocated")
                {
                    Process.Start("explorer.exe", path);
                }
                else
                {
                    var message = LocalizationHelper.GetLanguageString("Path not found!", "Global", "Global", "msg", "PathNotFound", "Text");

                    MessageBox.Show($"{message}\r\n\r\n{path}", AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                }
            }
            else
            {
                Process.Start(applicationName);
            }
        }

        private void mnuAsciiTable_Click(object sender, EventArgs e)
        {
            using (var form = new AsciiTableForm())
            {
                form.ShowDialog();
            }
        }

        private void mnuColorPicker_Click(object sender, EventArgs e)
        {
            using (var form = new ColorConverterDialog())
            {
                form.ShowDialog();
            }
        }

        private void UpdateTabList()
        {
            using var performanceScope = TraceLogger.Time("Performance.UI", "MainForm.UpdateTabList", context: null);

            MyGlobal.dtTabList = new DataTable();
            MyGlobal.dtTabList.Columns.Add("Tab");
            MyGlobal.dtTabList.Columns.Add("AccessibleDescription");

            foreach (TabPage theTab in tabControl1.TabPages)
            {
                var row = MyGlobal.dtTabList.NewRow();

                row["Tab"] = theTab.Title;
                row["AccessibleDescription"] = theTab.AccessibleDescription;
                MyGlobal.dtTabList.Rows.Add(row);
            }

            RefreshSharedTabList();
        }

        private static class MapColumn
        {
            public const int Close = 0;
            public const int CloseAll = 1;
            public const int CloseAllButThis = 2;
            public const int CloseAllLeft = 3;
            public const int CloseAllRight = 4;
            public const int CloseAllSavedFiles = 5;
            public const int CloseAllUnsavedFiles = 6;
            public const int Dash0 = 7;
            public const int RenameTab = 8;
            public const int Dash1 = 9;
            public const int NewSqlEditor = 10;
            public const int OpenFile = 11;
            public const int Dash2 = 12;
            public const int AddToMyFavorite = 13;
            public const int RemoveFromMyFavorite = 14;
            public const int Dash3 = 15;
            public const int OpenFolder = 16;
            public const int Dash4 = 17;
            public const int CopyFullFilePath = 18;
            public const int CopyFileName = 19;
            public const int CopyCurrentPath = 20;
        }
    }
}
