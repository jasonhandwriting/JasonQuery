using JasonLibrary.Core.Schema;
using System;
using System.Collections.Generic;

namespace JasonQuery.Core.Schema
{
    public sealed class ColumnInfoCollector
    {
        private const char SourceKeySeparator = '\u001F';

        private readonly Dictionary<string, ColumnInfo> _map;
        private readonly Dictionary<string, ColumnInfo> _sourceMap = new Dictionary<string, ColumnInfo>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<(string ColumnName, string SchemaName, string TableName), ColumnInfo> _exactSourceMap;
        private readonly HashSet<string> _ambiguousColumns;

        public ColumnInfoCollector() : this(false)
        {
        }

        internal ColumnInfoCollector(bool useExactIdentity)
        {
            _map = new Dictionary<string, ColumnInfo>(useExactIdentity ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);

            if (useExactIdentity)
            {
                _exactSourceMap = new Dictionary<(string ColumnName, string SchemaName, string TableName), ColumnInfo>();
                _ambiguousColumns = new HashSet<string>(StringComparer.Ordinal);
            }
        }

        public void AddOrUpdate(ColumnInfo info)
        {
            if (info == null || string.IsNullOrWhiteSpace(info.ColumnName))
            {
                return;
            }

            if (_exactSourceMap != null)
            {
                var key = (info.ColumnName, info.BaseSchemaName, info.BaseTableName);

                //A name shared by multiple source objects is not a unique unscoped lookup.
                if (_map.TryGetValue(info.ColumnName, out var previous)
                    && (!string.Equals(previous.BaseSchemaName, info.BaseSchemaName, StringComparison.Ordinal)
                        || !string.Equals(previous.BaseTableName, info.BaseTableName, StringComparison.Ordinal)))
                {
                    _ambiguousColumns.Add(info.ColumnName);
                }

                _exactSourceMap[key] = info;
                _map[info.ColumnName] = info;

                return;
            }

            _map[info.ColumnName] = info;
            _sourceMap[BuildSourceKey(info.ColumnName, info.BaseSchemaName, info.BaseTableName)] = info;
        }

        public bool TryGet(string sColumnName, out ColumnInfo info)
        {
            if (_exactSourceMap != null && (string.IsNullOrEmpty(sColumnName) || _ambiguousColumns.Contains(sColumnName)))
            {
                info = null;
                return false;
            }

            return _map.TryGetValue(sColumnName, out info);
        }

        public bool TryGet(string sColumnName, string sBaseSchemaName, string sBaseTableName, out ColumnInfo info)
        {
            if (_exactSourceMap != null)
            {
                if (string.IsNullOrEmpty(sColumnName) || string.IsNullOrEmpty(sBaseSchemaName) || string.IsNullOrEmpty(sBaseTableName))
                {
                    info = null;
                    return false;
                }

                return _exactSourceMap.TryGetValue((sColumnName, sBaseSchemaName, sBaseTableName), out info);
            }

            var key = BuildSourceKey(sColumnName, sBaseSchemaName, sBaseTableName);

            if (_sourceMap.TryGetValue(key, out info))
            {
                return true;
            }

            return TryGet(sColumnName, out info);
        }

        private static string BuildSourceKey(string columnName, string baseSchemaName, string baseTableName)
        {
            return string.Concat
            (
                columnName ?? string.Empty,
                SourceKeySeparator,
                baseSchemaName ?? string.Empty,
                SourceKeySeparator,
                baseTableName ?? string.Empty
            );
        }

        /// <summary>
        /// Returns all collected column metadata as a read-only collection.
        /// The returned collection represents a stable snapshot and must not be modified.
        /// </summary>
        public IReadOnlyCollection<ColumnInfo> GetAll()
        {
            if (_exactSourceMap != null)
            {
                return _exactSourceMap.Values;
            }

            return _map.Values;
        }
    }
}
