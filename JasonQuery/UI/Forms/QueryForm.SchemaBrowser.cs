using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using System;
using System.Drawing;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private void UpdateSchemaInformation(bool isRefreshButton = false, bool isLocation = false) //Metadata Refresh
        {
            Application.UseWaitCursor = true;

            var form = new MessageForm();

            if (isRefreshButton)
            {
                var message = LocalizationHelper.GetLanguageString("Please wait...", "Global", "Global", "msg", "PleaseWait", "Text");

                form.Caption = message;

                message = LocalizationHelper.GetLanguageString("Getting schema information (include all column information of Tables) ...", "Global", "Global", "msg", "GetSchemaInfoIncludeColumn", "Text");
                form.Info = message;

                if (isLocation) //視窗顯示的位置靠近游標所在位置
                {
                    var x = Cursor.Position.X + 25;
                    var y = Cursor.Position.Y;

                    form.Location = new Point(x, y);
                    form.Size = new Size(form.Width, form.Height + 20);
                }
                else
                {
                    form.StartPosition = FormStartPosition.CenterScreen;
                    form.IsNeedToMovePosition = true; //20220706 加入此變數，螢幕置中後，視窗的位置再往上調整一些，當有錯誤訊息時，MessageBox 才不會被蓋住！
                }

                form.TopLevel = true; //20220720 改用 TopLevel，只在 JasonQuery 最上層顯示
                form.Show(this);
                form.Refresh(); //20231104 Refresh 方法要放在 Show 方法之後，Label 才會即時顯示出來
            }

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        using (TraceLogger.Time("Call DatabaseHelper.UpdateSchemaData_Oracle"))
                        {
                            DatabaseSqlExecutor.UpdateSchemaData_Oracle(null);
                        }

                        break;
                    }
                case DataSourceType.PostgreSql:
                    {
                        using (TraceLogger.Time("Call DatabaseHelper.UpdateSchemaData_PostgreSql"))
                        {
                            DatabaseSqlExecutor.UpdateSchemaData_PostgreSql(null, false);
                        }

                        break;
                    }
                case DataSourceType.SqlServer:
                    {
                        using (TraceLogger.Time("Call DatabaseHelper.UpdateSchemaData_SqlServer"))
                        {
                            DatabaseSqlExecutor.UpdateSchemaData_SqlServer(null, false);
                        }

                        break;
                    }
                case DataSourceType.MySql:
                    {
                        using (TraceLogger.Time("Call DatabaseHelper.UpdateSchemaData_MySql"))
                        {
                            DatabaseSqlExecutor.UpdateSchemaData_MySql(null);
                        }

                        break;
                    }
            }

            form.Dispose();
            Application.UseWaitCursor = false;
        }

        private void RefreshSchemaMetadataFromNotification() //跨表單 Metadata 更新
        {
            try
            {
                using (TraceLogger.Time("Update Schema Information, call UpdateSchemaInformation()"))
                {
                    UpdateSchemaInformation(true, true);
                }

                ReloadQueryEditorSetting();

                TransferValueToMainForm($"UpdateSchemaInformationRefreshClick`{AccessibleDescription}");
            }
            catch (Exception ex)
            {
                ShowExceptionMessage(ex);
            }
        }

        //Apply published metadata to this QueryForm's editor without another metadata SQL query.
        internal void ApplyPublishedSharedSchemaMetadata() //新版架構的 Editor Keywords 同步入口
        {
            if (IsDisposed || Disposing)
            {
                return;
            }

            try
            {
                ReloadQueryEditorSetting();
            }
            catch (Exception ex)
            {
                ShowExceptionMessage(ex);
            }
        }
    }
}
