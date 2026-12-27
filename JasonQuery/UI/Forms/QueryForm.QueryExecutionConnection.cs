using JasonQuery.Core.Config;
using JasonQuery.Core.Database.Connection;
using JasonQuery.Core.Database.Transactions;
using JasonQuery.Database.Providers.Readers;
using System;
using System.Windows.Forms;

namespace JasonQuery.UI.Forms
{
    public partial class QueryForm
    {
        private Action _detachQueryExecutionCompleted;

        private bool TryPrepareQueryExecutionReader()
        {
            if (TransactionRecoveryState.Current.IsRequired)
            {
                MessageBox.Show(DatabaseTransactionActionHelper.GetRecoveryRequiredMessage(), AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return false;
            }

            switch (_currentSourceType)
            {
                case DataSourceType.Oracle:
                    {
                        return TryPrepareQueryReader
                        (
                            MyGlobal.OracleReader,
                            nameof(OracleReader),
                            reader => reader.TryEnsureConnectionOpen(out var errorMessage) ? string.Empty : errorMessage,
                            reader =>
                            {
                                reader.QueryCompleted -= QueryCompleted;
                                reader.QueryCompleted += QueryCompleted;
                            },
                            reader => reader.QueryCompleted -= QueryCompleted
                        );
                    }

                case DataSourceType.PostgreSql:
                    {
                        return TryPrepareQueryReader
                        (
                            MyGlobal.PostgreSqlReader,
                            nameof(PostgreSqlReader),
                            reader => reader.TryEnsureConnectionOpen(out var errorMessage) ? string.Empty : errorMessage,
                            reader =>
                            {
                                reader.QueryCompleted -= QueryCompleted;
                                reader.QueryCompleted += QueryCompleted;
                            },
                            reader => reader.QueryCompleted -= QueryCompleted
                        );
                    }

                case DataSourceType.SqlServer:
                    {
                        return TryPrepareQueryReader
                        (
                            MyGlobal.SqlServerReader,
                            nameof(SqlServerReader),
                            reader => reader.TryEnsureConnectionOpen(out var errorMessage) ? string.Empty : errorMessage,
                            reader =>
                            {
                                reader.QueryCompleted -= QueryCompleted;
                                reader.QueryCompleted += QueryCompleted;
                            },
                            reader => reader.QueryCompleted -= QueryCompleted
                        );
                    }

                case DataSourceType.MySql:
                    {
                        return TryPrepareQueryReader
                        (
                            MyGlobal.MySqlReader,
                            nameof(MySqlReader),
                            reader => reader.TryEnsureConnectionOpen(out var errorMessage) ? string.Empty : errorMessage,
                            reader =>
                            {
                                reader.QueryCompleted -= QueryCompleted;
                                reader.QueryCompleted += QueryCompleted;
                            },
                            reader => reader.QueryCompleted -= QueryCompleted
                        );
                    }

                default:
                    {
                        return false;
                    }
            }
        }

        private bool TryPrepareQueryReader<TReader>(TReader reader, string readerName, Func<TReader, string> ensureConnection,
                                                    Action<TReader> subscribeCompleted, Action<TReader> unsubscribeCompleted) where TReader : class
        {
            if (reader == null)
            {
                throw new InvalidOperationException($"{readerName} has not been initialized.");
            }

            var errorMessage = ensureConnection(reader);

            if (!ShowQueryConnectionErrorIfNeeded(errorMessage))
            {
                return false;
            }

            //Capture the exact Reader before subscribing, including a partially completed setup.
            _detachQueryExecutionCompleted = () => unsubscribeCompleted(reader);

            subscribeCompleted(reader);

            return true;
        }

        private void DetachQueryExecutionCompleted()
        {
            var unsubscribe = _detachQueryExecutionCompleted;

            _detachQueryExecutionCompleted = null;
            unsubscribe?.Invoke();
        }

        private bool ShowQueryConnectionErrorIfNeeded(string result)
        {
            if (string.IsNullOrEmpty(result))
            {
                return true;
            }

            MessageBox.Show(result, AppConfigHelper.MessageBoxCaption, MessageBoxButtons.OK, MessageBoxIcon.Exclamation);
            return false;
        }
    }
}
