using C1.Win.C1Command;
using C1.Win.C1Input;
using C1.Win.C1TrueDBGrid;
using IconLibrary;
using JasonLibrary.UI.Controls;
using JasonQuery.Core.Config;
using JasonQuery.Core.Data.DataRows;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.CreateScript.PostgreSql;
using JasonQuery.Core.Database.Execution;
using JasonQuery.Core.Database.Metadata;
using JasonQuery.Core.Localization;
using JasonQuery.Core.Logging;
using JasonQuery.Database.Internal.Repositories;
using JasonQuery.UI.Forms;
using System;
using System.Collections.Generic;
using System.Data;
using System.Drawing;
using System.Linq;
using System.Text;
using System.Windows.Forms;

namespace JasonQuery.UI.Helpers
{
    public static class UIHelper
    {
        public static void SetC1ComboBoxItemsFromDictionary(C1ComboBox cBox, Dictionary<string, string> dic, bool bKey = false)
        {
            cBox.Items.Clear();

            foreach (var OneItem in dic)
            {
                cBox.Items.Add(bKey ? OneItem.Key : OneItem.Value);
            }
        }

        public static void SetC1ComboBoxItemsFromDataTable(C1ComboBox cBox, DataTable dt, int iColIndex = 0)
        {
            cBox.Items.Clear();

            if (dt == null)
            {
                return;
            }

            foreach (DataRow row in dt.Rows)
            {
                cBox.Items.Add(row.Field<string>(iColIndex));
            }
        }

        public static void SetC1TextBoxText(C1TextBox c1Text, string text)
        {
            var bVisible = c1Text.Visible;

            try
            {
                c1Text.Visible = true;
                c1Text.Text = text;
                c1Text.Visible = bVisible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(text: $"SetC1TextBoxText\r\n\r\n{ex.Message}");
            }
        }

        public static void SetC1ComboboxTextIgnoreVisible(C1ComboBox c1Text, string text)
        {
            var bEnable = c1Text.Enabled;
            var bVisible = c1Text.Visible;
            var dStyle = c1Text.DropDownStyle;

            try
            {
                c1Text.Visible = true;
                c1Text.Enabled = true;

                try
                {
                    c1Text.DropDownStyle = DropDownStyle.Default;
                    c1Text.Text = text;
                }
                catch (Exception)
                {
                    c1Text.DropDownStyle = DropDownStyle.DropDownList;
                    c1Text.Text = text;
                }

                c1Text.DropDownStyle = dStyle;
                c1Text.Enabled = bEnable;
                c1Text.Visible = bVisible;
            }
            catch (Exception ex)
            {
                MessageBox.Show(text: $"SetC1ComboboxText\r\n\r\n{ex.Message}");
            }
        }

        public static void SelectC1ComboBoxItemByText(C1ComboBox cBox, string text)
        {
            if (cBox == null)
            {
                return;
            }

            var index = cBox.Items.IndexOf(text);

            if (index >= 0)
            {
                cBox.SelectedIndex = index;
            }
        }

        public static void SetDockingTabColor(C1DockingTab c1Tab, Color cBackColorSelected, Color cForeColorSelected, Color cForeColor)
        {
            foreach (Control tab in c1Tab.Controls)
            {
                var tabPage = (C1DockingTabPage)tab;

                tabPage.TabBackColorSelected = cBackColorSelected;
                tabPage.TabForeColorSelected = cForeColorSelected;
                tabPage.TabForeColor = cForeColor;
            }
        }

        /// <summary>
        /// 依據傳入的屬性名稱與預設值，從 SystemConfig 讀取寬、高設定，找不到則回傳預設值。
        /// </summary>
        /// <param name="domainUser">DomainUser</param>
        /// <param name="widthName">AttributeName 中代表「寬」的名稱</param>
        /// <param name="heightName">AttributeName 中代表「高」的名稱</param>
        /// <param name="defaultWidth">找不到寬時的預設值</param>
        /// <param name="defaultHeight">找不到高時的預設值</param>
        /// <returns>Tuple：Item1 = 寬, Item2 = 高</returns>
        public static (int Width, int Height) GetFormWidthHeightSettings(string domainUser, string widthName, string heightName, int defaultWidth, int defaultHeight)
        {
            int width2 = defaultWidth; //預設值
            int height2 = defaultHeight; //預設值
            var sbSql = new StringBuilder();

            //取得指定表單的寬、高數值
            sbSql.AppendLine("SELECT AttributeName, AttributeValue");
            sbSql.AppendLine("  FROM SystemConfig");
            sbSql.AppendLine($" WHERE DomainUser = '{domainUser}'");
            sbSql.AppendLine("   AND AttributeKey = 'GlobalConfig'");
            sbSql.Append($"   AND (AttributeName = '{widthName}' OR AttributeName = '{heightName}')");

            var sql = sbSql.ToString();
            var dtTemp = JasonQueryRepository.ExecQuery(sql);

            if (dtTemp?.Rows.Count > 0)
            {
                foreach (DataRow dr in dtTemp?.AsEnumerable() ?? Enumerable.Empty<DataRow>())
                {
                    var attributeName = dr.GetSafeString("AttributeName");
                    var attributeValue = dr.GetSafeString("AttributeValue");

                    if (string.IsNullOrEmpty(attributeName) || string.IsNullOrEmpty(attributeValue))
                    {
                        continue;
                    }

                    if (!int.TryParse(attributeValue, out int parsed))
                    {
                        continue;
                    }

                    if (attributeName == widthName)
                    {
                        width2 = parsed;
                    }
                    else if (attributeName == heightName)
                    {
                        height2 = parsed;
                    }
                }
            }

            return (width2, height2);
        }

        public static void ShowDDL(string schemaType, string schemaName, string schemaNode, string schemaDbo, string packageSpecBody = "", string subTitle = "")
        {
            try
            {
                var text = subTitle != string.Empty ? subTitle : LocalizationHelper.GetLanguageString("DDL Statement Viewer", "Global", "Global", "msg", "DDLViewer", "Text");

                using (var form = new SqlStatementViewerForm())
                {
                    form.Icon = IconManager.GetIcon(MyGlobal.IconLibrary, "Show SQL Statement 16x16.ico");
                    form.Title = text;
                    form.SchemaType = schemaType;
                    form.SchemaName = schemaName;

                    switch (DatabaseSqlExecutor.CurrentDataSource)
                    {
                        case DataSourceType.Oracle:
                            {
                                form.CellText = DatabaseSqlExecutor.GetCreateScript_Oracle(schemaType, schemaName.ToUpper(), packageSpecBody);
                                break;
                            }
                        case DataSourceType.PostgreSql:
                            {
                                var script = DatabaseSqlExecutor.GetCreateScript_PostgreSql(schemaNode, schemaType, schemaName);

                                if (SchemaObjectTypeHelper.Is(schemaType, SchemaObjectNames.Tables))
                                {
                                    form.CellText = PostgreSqlCreateTableScriptBeautifier.Beautify(script);
                                }
                                else
                                {
                                    form.CellText = script;
                                }

                                break;
                            }
                        case DataSourceType.SqlServer:
                            {
                                form.CellText = DatabaseSqlExecutor.GetCreateScript_SqlServer(schemaType, schemaNode, schemaDbo, schemaName);
                                break;
                            }
                        case DataSourceType.MySql:
                            {
                                form.CellText = DatabaseSqlExecutor.GetCreateScript_MySql(schemaType, schemaNode, schemaName);
                                break;
                            }
                    }

                    //20250426 改寫 Width/Height 取值方法
                    var (formWidth, formHeight) = UIHelper.GetFormWidthHeightSettings(MyGlobal.DomainUser, "SQLStatementViewerFormWidth", "SQLStatementViewerFormHeight", defaultWidth: form.ClientSize.Width, defaultHeight: form.ClientSize.Height);

                    form.ClientSize = new Size(formWidth - 16, formHeight - 38);
                    form.ShowDialog();
                }
            }
            catch (Exception ex)
            {
                var message = TraceLogger.GetStackTraceMessageAndContent(ex.StackTrace, ex.Message);

                MessageBox.Show(message, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            }
        }

        public static void ApplyEditColumnFormSize(EditColumnForm form)
        {
            var (formWidth, formHeight) = UIHelper.GetFormWidthHeightSettings(MyGlobal.DomainUser, "EditColumnFormWidth", "EditColumnFormHeight", defaultWidth: form.ClientSize.Width, defaultHeight: form.ClientSize.Height);

            form.ClientSize = new Size(formWidth - 16, formHeight - 38);
        }

        public static void ApplyEditTableFormSize(EditTableForm form)
        {
            var (formWidth, formHeight) = UIHelper.GetFormWidthHeightSettings(MyGlobal.DomainUser, "EditTableFormWidth", "EditTableFormHeight", defaultWidth: form.ClientSize.Width, defaultHeight: form.ClientSize.Height);

            form.ClientSize = new Size(formWidth - 16, formHeight - 38);
        }
    }
}
