//負責 Message Tab 顯示與詳細錯誤訊息組裝

using JasonQuery.Core.Database.Execution;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private void ShowSqlExecuteSimpleErrorMessage(SqlExecuteErrorInfo errorInfo)
        {
            ApplySqlExecuteMessageToMessageTab
            (
                BuildSqlExecuteSimpleErrorMessage(errorInfo),
                QueryExecutionMessageKind.Error
            );
        }

        private bool ShowSqlExecuteDetailedErrorMessage(string message, string errorMessage)
        {
            UpdateMessage(message);

            if (string.IsNullOrEmpty(errorMessage))
            {
                return false;
            }

            SelectSqlExecuteMessageTab(QueryExecutionMessageKind.Error);

            return true;
        }

        private void ApplySqlExecuteMessageToMessageTab(string message, QueryExecutionMessageKind kind)
        {
            UpdateMessage(message);
            SelectSqlExecuteMessageTab(kind);
        }

        private void SelectSqlExecuteMessageTab(QueryExecutionMessageKind kind)
        {
            c1DockingTab1.SelectedTab = tabMessage;
            _queryMessageKind = kind;
        }

        private string BuildSqlExecuteSimpleErrorMessage(SqlExecuteErrorInfo errorInfo)
        {
            if (errorInfo == null)
            {
                return "ErrorMsg: ";
            }

            return $"ErrorMsg: {errorInfo.ErrorMessage}";
        }

        private string BuildSqlExecuteDetailedErrorMessage(string executedResult, string errorCode, string errorMessage, string errorHint, string pointerText,
                                                           string errorMessagePrefix = "ErrorMsg: ", string errorMessageExtra = "", bool includeQueryTextParametersMapping = true)
        {
            var executedResultText = string.IsNullOrEmpty(executedResult) ? string.Empty : $"{executedResult}\r\n";

            var queryTextParametersMappingText = includeQueryTextParametersMapping && !string.IsNullOrEmpty(_queryTextParametersMapping)
                                                 ? $"\r\n\r\n{_queryTextParametersMapping}"
                                                 : string.Empty;

            return $"{executedResultText}{errorCode}{errorMessagePrefix}{errorMessage}{errorMessageExtra}{errorHint}{pointerText}{queryTextParametersMappingText}";
        }
    }
}
