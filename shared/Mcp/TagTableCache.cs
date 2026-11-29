using System;
using System.Collections.Generic;
using System.Linq;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Openness
{
    internal sealed class CachedTagTableEntry
    {
        public string Name;
        public string GroupPath;
        public string UnitName;
        public object Item;
    }

    internal sealed partial class PlcContext
    {
        public List<CachedTagTableEntry> TagTableCache { get; private set; }
        internal readonly Dictionary<string, ILookup<string, CachedTagTableEntry>> TagTablesByUnit =
            new Dictionary<string, ILookup<string, CachedTagTableEntry>>(StringComparer.OrdinalIgnoreCase);

        internal void StoreTagTableScope(string unitName, List<CachedTagTableEntry> entries)
        {
            if (TagTableCache == null) TagTableCache = new List<CachedTagTableEntry>();
            else if (TagTablesByUnit.ContainsKey(unitName))
                TagTableCache.RemoveAll(e => string.Equals(e.UnitName, unitName, StringComparison.OrdinalIgnoreCase));
            TagTableCache.AddRange(entries);
            TagTablesByUnit[unitName] = entries.ToLookup(e => e.Name, StringComparer.OrdinalIgnoreCase);
        }

        public void InvalidateTagTableCache()
        {
            TagTableCache = null;
            TagTablesByUnit.Clear();
        }
    }
}

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class BlockOperations
    {
        private int CountCollection(object collection)
        {
            object count = Api.Get(collection, "Count", false);
            return count is int ? (int)count : Api.Items(collection).Count();
        }

        private List<CachedTagTableEntry> ScanTagTableScope(string unitName, object rootGroup)
        {
            var entries = TagTables(rootGroup, "").Select(e => new CachedTagTableEntry
            {
                Name = Api.GetString(e.Item2, "Name"), GroupPath = e.Item1, UnitName = unitName, Item = e.Item2
            }).ToList();
            _plc.StoreTagTableScope(unitName, entries);
            return entries;
        }

        private ILookup<string, CachedTagTableEntry> GetCachedTagTables(bool forceRefresh = false, string unitName = "")
        {
            ILookup<string, CachedTagTableEntry> tables;
            if (!forceRefresh && _plc.TagTablesByUnit.TryGetValue(unitName, out tables)) return tables;
            ScanTagTableScope(unitName, ResolveTagTableRoot(unitName));
            return _plc.TagTablesByUnit[unitName];
        }

        private CachedTagTableEntry FindSingleTagTable(string name, string groupPath, string unitName)
        {
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("table_name 不能为空。");
            string trimmedName = name.Trim();
            string unit = (unitName ?? "").Trim();
            string normalizedGroup = PathTools.NormalizeGroupPath(groupPath);
            bool canRefresh = _plc.TagTablesByUnit.ContainsKey(unit);
            bool refresh = false;
            do
            {
                var matches = GetCachedTagTables(refresh, unit)[trimmedName].Where(e =>
                    string.IsNullOrWhiteSpace(groupPath) || string.Equals(e.GroupPath, normalizedGroup, StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches.Length == 1) return matches[0];
                if (matches.Length > 1)
                    throw new InvalidOperationException("存在多个同名 PLC 变量表 '" + trimmedName + "'，请指定 group_path: "
                        + string.Join(", ", matches.Select(m => m.GroupPath)));
                if (!canRefresh || refresh) break;
                refresh = true;
            } while (true);
            throw new InvalidOperationException("找不到 PLC 变量表 '" + trimmedName + "'。");
        }
    }
}
