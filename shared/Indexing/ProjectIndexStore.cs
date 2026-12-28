using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Diagnostics;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Indexing
{
    internal sealed partial class ProjectIndexStore
    {
        internal readonly string Root;
        private readonly string projectFile, version, currentProjectPath, projectPathHash;
        private string catalogStamp;
        private IndexCatalog catalog;
        private readonly Dictionary<string, IndexContent> memory = new Dictionary<string, IndexContent>();
        private readonly Queue<KeyValuePair<string,long>> contentOrder = new Queue<KeyValuePair<string,long>>();
        private long contentBytes;
        private Dictionary<string,string> checkpointRows;
        private string checkpointHeader;
        private long checkpointCharacters;
        private string CatalogFile { get { return Path.Combine(Root, "catalog.json"); } }
        private string DirtyFile { get { return Path.Combine(Root, "dirty.json"); } }
        internal bool Exists { get { return File.Exists(CatalogFile); } }
        internal ProjectIndexStore(string projectPath, string version)
        {
            string full = Path.GetFullPath(projectPath); currentProjectPath = full; projectFile = Path.GetFileName(full); this.version = version;
            projectPathHash = IndexJson.Hash(full.ToUpperInvariant());
            Root = Path.Combine(Path.GetDirectoryName(full), ".tia-source-index", projectFile);
        }
        internal IDisposable Lock()
        {
            Directory.CreateDirectory(Root);
            return new FileStream(Path.Combine(Root, "write.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        private static void Atomic(string path, string text)
        { Atomic(path, writer => writer.Write(text)); }
        private static void Atomic(string path, Action<TextWriter> write)
        {
            // Content names already include a 64-character hash. Appending another
            // GUID can exceed MAX_PATH even when the final file is perfectly valid.
            string directory = Path.GetDirectoryName(path);
            Directory.CreateDirectory(directory);
            string temp = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            bool created = false;
            try
            {
                using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None)) {
                    created = true;
                    using (var writer = new StreamWriter(stream, new UTF8Encoding(false), 16384)) write(writer);
                }
                if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
                created = false;
            }
            finally { if (created) File.Delete(temp); }
        }
        private static string ReadShared(string path)
        {
            using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete))
            using (var reader = new StreamReader(stream)) return reader.ReadToEnd();
        }
        // Atomic replacement can preserve length and mtime. Identify each publication
        // from the same open handle. The legacy format and read-only stores need no migration.
        private string CatalogRevision()
        {
            try {
                using (var stream = new FileStream(CatalogFile, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete)) {
                    FileInfoByHandle info;
                    if (Environment.OSVersion.Platform == PlatformID.Win32NT &&
                        GetFileInformationByHandle(stream.SafeFileHandle, out info) && (info.indexLow | info.indexHigh) != 0)
                        return info.volume + "/" + info.indexHigh + "/" + info.indexLow + "/" +
                            info.writeHigh + "/" + info.writeLow + "/" + info.sizeHigh + "/" + info.sizeLow;
                    using (var sha = System.Security.Cryptography.SHA256.Create())
                        return Convert.ToBase64String(sha.ComputeHash(stream));
                }
            }
            catch (FileNotFoundException) { return null; }
            catch (DirectoryNotFoundException) { return null; }
        }
        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
        private struct FileInfoByHandle
        {
            public uint attributes, createdLow, createdHigh, accessedLow, accessedHigh, writeLow, writeHigh;
            public uint volume, sizeHigh, sizeLow, links, indexHigh, indexLow;
        }
        [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true)]
        private static extern bool GetFileInformationByHandle(Microsoft.Win32.SafeHandles.SafeFileHandle file, out FileInfoByHandle info);

        internal IndexCatalog Load()
        {
            for (int attempt = 0; attempt < 3; attempt++)
            {
                string stamp = CatalogRevision();
                if (stamp != null && catalog != null && stamp == catalogStamp) return catalog;
                if (!Exists) throw new InvalidOperationException("尚未建立工程索引，请调用 tia_build_project_index。");
                var loaded = IndexJson.Serializer().Deserialize<IndexCatalog>(ReadShared(CatalogFile));
                if (stamp != CatalogRevision()) continue;
                if (loaded == null || loaded.schema != 1 || loaded.objects == null || loaded.project_file != projectFile || !string.Equals(loaded.portal_version, version, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("索引格式或工程标识不匹配，请重新建立目录。");
                if (!string.IsNullOrEmpty(loaded.project_path_hash) && loaded.project_path_hash != projectPathHash)
                    throw new InvalidOperationException("索引来自另一工程路径，请在当前工程重新建立目录。");
                checkpointRows = null; catalogStamp = stamp; catalog = loaded; return catalog;
            }
            throw new IOException("读取期间索引目录连续变化，请重新读取。");
        }
        private void Save(IndexEntry changed = null)
        {
            try
            {
                var json = IndexJson.Serializer();
                if (changed == null)
                {
                    checkpointRows = null;
                    Atomic(CatalogFile, json.Serialize(catalog));
                }
                else
                {
                    // Each object remains independently resumable. Re-encode only the changed row.
                    if (checkpointRows == null)
                    {
                        checkpointRows = catalog.objects.ToDictionary(e => e.id, e => json.Serialize(e));
                        var metadata = json.Serialize(new { catalog.schema, catalog.project_file, catalog.project_path_hash, catalog.portal_version,
                            catalog.built_utc, catalog.added, catalog.removed, catalog.retained, catalog.warnings });
                        checkpointHeader = metadata.Substring(0, metadata.Length - 1) + ",\"objects\":[";
                        checkpointCharacters = checkpointHeader.Length + 2L + Math.Max(0, checkpointRows.Count - 1) +
                            checkpointRows.Values.Sum(row => (long)row.Length);
                    }
                    else
                    {
                        string encoded = json.Serialize(changed);
                        checkpointCharacters += encoded.Length - checkpointRows[changed.id].Length;
                        checkpointRows[changed.id] = encoded;
                    }
                    if (checkpointCharacters > json.MaxJsonLength) throw new IOException("索引目录超过本版本可读取的 64 Mi 字符上限。");
                    Atomic(CatalogFile, writer => {
                        writer.Write(checkpointHeader);
                        for (int i = 0; i < catalog.objects.Count; i++)
                        {
                            if (i != 0) writer.Write(',');
                            writer.Write(checkpointRows[catalog.objects[i].id]);
                        }
                        writer.Write("]}");
                    });
                }
                catalogStamp = CatalogRevision();
            }
            catch { catalog = null; checkpointRows = null; throw; }
        }
        private IndexDirty Dirty()
        {
            OperationMetrics.Count("index_dirty_reads");
            string raw = DirtyRevision();
            if (raw == null) return new IndexDirty();
            try
            {
                var dirty = IndexJson.Serializer().Deserialize<IndexDirty>(raw);
                if (dirty != null && dirty.names != null && dirty.ids != null && dirty.publish_ids != null &&
                    (dirty.all || dirty.names.Count > 0 || dirty.ids.Count > 0) && dirty.ids.All(id => id != null && HashHexRegex.IsMatch(id))) return dirty;
            }
            catch (ArgumentException) { }
            catch (InvalidOperationException) { }
            return new IndexDirty { all = true, reason = "invalid_dirty_marker" };
        }
        internal void MarkDirty(string[] names, string reason)
        {
            if (!Exists) return;
            using (Lock())
            {
                var d = Dirty(); d.all |= names == null || names.Length == 0;
                d.publish_ids.Clear();
                d.names = d.names.Concat(names ?? new string[0]).Distinct(StringComparer.OrdinalIgnoreCase).ToList(); d.reason = reason; d.revision = Guid.NewGuid().ToString("N");
                Atomic(DirtyFile, IndexJson.Serializer().Serialize(d));
            }
        }
        internal string MarkDirtyIds(string[] ids, string reason)
        {
            if (!Exists || ids == null || ids.Length == 0) return "";
            if (ids.Any(id => id == null || !HashHexRegex.IsMatch(id))) throw new ArgumentException("无效的索引对象 ID。");
            using (Lock())
            {
                var d = Dirty();
                d.publish_ids = ids.Distinct().ToList();
                d.ids = d.ids.Concat(d.publish_ids).Distinct().ToList();
                d.reason = reason;
                d.revision = Guid.NewGuid().ToString("N");
                Atomic(DirtyFile,IndexJson.Serializer().Serialize(d));
                return d.revision;
            }
        }
        private static void Invalidate(IndexEntry e)
        {
            if (e.state == "catalog_only") return;
            e.state = "stale"; e.freshness = "marked_dirty";
        }
        private void ConsumeDirty()
        {
            if (!File.Exists(DirtyFile)) return;
            var d = Snapshot();
            foreach (var e in Load().objects.Where(d.Affected)) Invalidate(e);
            Save(); if (File.Exists(DirtyFile)) File.Delete(DirtyFile);
        }
        // Scanning TIA and exporting content never hold the filesystem writer lock.
        internal object BuildCatalog(Func<List<string>, List<IndexEntry>> scan, bool forceAllStale = false, bool reconcileOnly = false, bool includeHardware = true, string rebuildKind = "", Func<IndexEntry,bool> replaceScope = null)
        {
            string beforeScan = CatalogRevision();
            string dirtyBeforeScan = DirtyRevision();
            var warnings = new List<string>(); var rows = scan(warnings);
            if (replaceScope != null) rows = rows.Where(replaceScope).ToList();
            if (rows.Count > 50000 || rows.Select(e => e.id).Distinct().Count() != rows.Count) throw new InvalidOperationException("工程目录过大或对象身份重复。");
            using (Lock())
            {
                if (CatalogRevision() != beforeScan || DirtyRevision() != dirtyBeforeScan)
                    throw new InvalidOperationException("目录扫描期间索引发生变化，请重试目录核对。");
                var old = new Dictionary<string, IndexEntry>();
                if (Exists) try { old = Load().objects.ToDictionary(e => e.id); }
                catch (Exception ex) {
                    if (replaceScope != null) throw;
                    warnings.Add("Previous index rebuilt: " + ex.Message); catalog = null;
                }
                bool legacyPath = catalog != null && string.IsNullOrEmpty(catalog.project_path_hash);
                var dirty = Snapshot();
                // A failed/omitted subsystem scan is not evidence that its objects were deleted.
                var scannedIds = new HashSet<string>(rows.Select(e => e.id));
                var carried = new List<IndexEntry>();
                foreach (var prior in old.Values)
                {
                    if (scannedIds.Contains(prior.id)) continue;
                    bool failed = warnings.Any(w => w.StartsWith("Hardware catalog:") && prior.kind == "hardware"
                        || w.StartsWith("HMI catalog " + prior.owner + ":") && prior.kind.StartsWith("hmi."));
                    if (!failed && (includeHardware || prior.kind != "hardware") && (replaceScope == null || replaceScope(prior))) continue;
                    var copy = prior.WithQueryState(prior.state);
                    if (legacyPath || dirty.Affected(copy)) Invalidate(copy);
                    else if (failed && copy.state=="ready") { copy.state="unverified"; copy.freshness="catalog_scan_failed"; }
                    carried.Add(copy);
                }
                foreach (var row in rows)
                {
                    IndexEntry prior; if (!old.TryGetValue(row.id, out prior)) continue;
                    row.content_hash = prior.content_hash; row.indexed_utc = prior.indexed_utc; row.error = prior.error; row.fingerprint = prior.fingerprint;
                    bool stamped = !string.IsNullOrEmpty(row.source_stamp) && row.source_stamp == prior.source_stamp;
                    bool metadata = row.language == prior.language && row.number == prior.number && row.object_namespace == prior.object_namespace;
                    bool inScope = row.kind.StartsWith(rebuildKind, StringComparison.OrdinalIgnoreCase);
                    bool forced = forceAllStale && inScope;
                    bool dirtyObject = dirty.Affected(row);
                    bool reuse = !legacyPath && !forced && !dirtyObject && metadata && (stamped ||
                        !inScope && string.IsNullOrEmpty(row.source_stamp) && string.IsNullOrEmpty(prior.source_stamp));
                    row.state = prior.content_hash.Length == 0 ? "catalog_only" : reuse ? prior.state : "stale";
                    row.freshness = reuse ? (stamped && prior.state=="ready" ? "source_stamp_matched" : prior.freshness) : "not_read";
                    if (row.state == "stale" && reconcileOnly && !legacyPath && !forced && !dirtyObject && metadata &&
                        string.IsNullOrEmpty(row.source_stamp) && (prior.state == "ready" || prior.state == "unverified"))
                    { row.state = "unverified"; row.freshness = "unverified_snapshot"; }
                    if (row.state == "stale" && !reuse)
                    {
                        if (legacyPath) row.freshness = "unbound_legacy_catalog";
                        else if (forced) row.freshness = "forced_refresh";
                        else if (dirtyObject) row.freshness = "marked_dirty";
                        else if (!metadata) row.freshness = "metadata_changed";
                        else row.freshness = string.IsNullOrEmpty(row.source_stamp) || string.IsNullOrEmpty(prior.source_stamp)
                            ? "no_comparable_stamp" : "stamp_changed";
                    }
                }
                rows.AddRange(carried);
                if (rows.Count > 50000) throw new InvalidOperationException("合并后的索引目录超过 50000 个对象。");
                if (replaceScope != null && catalog != null)
                    warnings = warnings.Concat(catalog.warnings).Distinct().ToList();
                catalog = new IndexCatalog { project_file = projectFile, project_path_hash = projectPathHash, portal_version = version, built_utc = DateTime.UtcNow.ToString("o"), objects = rows, warnings = warnings,
                    added = rows.Count(e => !old.ContainsKey(e.id)), removed = old.Keys.Except(rows.Select(e => e.id)).Count(), retained = rows.Count(e => old.ContainsKey(e.id)) };
                Save(); if (File.Exists(DirtyFile)) File.Delete(DirtyFile);
                OperationMetrics.Count("index_catalog_builds");
            }
            return Status();
        }
        private string DirtyRevision()
        {
            try { return File.Exists(DirtyFile) ? ReadShared(DirtyFile) : null; }
            catch (FileNotFoundException) { return null; } // Consumed after File.Exists by another process.
        }
        internal object Hydrate(IEnumerable<IndexEntry> selected, Func<IndexEntry, string> read, int limit, bool force, int timeBudgetMs = 15000)
        {
            if (limit < 1 || limit > 1000) throw new ArgumentException("max_objects 必须在1..1000。");
            int updated = 0, reused = 0, failed = 0, conflicts = 0, attempted = 0, onlineSkipped = 0;
            var reasons = new Dictionary<string,int>();
            var errors = new List<object>(); var ids = selected.Select(e => e.id).Distinct().ToArray();
            var timer = Stopwatch.StartNew(); string stop = "completed";
            using (Lock()) { Load(); ConsumeDirty(); }
            var hydrationSnapshot = Snapshot();
            var selectionBase = Load();
            var byId = selectionBase.objects.ToDictionary(n => n.id);
            foreach (string id in ids)
            {
                IndexEntry e;
                if (!byId.TryGetValue(id, out e)) continue;
                if ((State(e, hydrationSnapshot) == "ready" || e.state == "error") && !force) { reused++; continue; }
                if (attempted >= limit) { stop = "batch_limit"; break; }
                if (attempted > 0 && timer.ElapsedMilliseconds >= timeBudgetMs) { stop = "time_budget"; break; }
                string before = IndexJson.Serializer().Serialize(e), dirtyBefore = DirtyRevision(), catalogGeneration = selectionBase.built_utc;
                string source = null; IndexContent content = null; Exception failure = null;
                string reason = force ? "forced_refresh" : e.state == "stale" ? e.freshness : State(e, hydrationSnapshot);
                int count;
                reasons.TryGetValue(reason, out count);
                reasons[reason] = count + 1;
                attempted++;
                try
                {
                    using (OperationMetrics.Measure("index_export")) source = read(e);
                    using (OperationMetrics.Measure("index_parse")) content = e.kind == "hardware" ? LiveIndexSource.Hardware(source) : ContentIndexer.Parse(source);
                    if (e.kind != "hardware" && (content.object_name != e.name || !string.Equals(content.source_version, version, StringComparison.OrdinalIgnoreCase)))
                        throw new InvalidOperationException("读取内容的名称或 TIA 版本与索引对象不匹配。");
                }
                catch (OperationCanceledException) { throw; }
                catch (Openness.OnlineExportBlocked) { onlineSkipped++; continue; }
                catch (Exception ex)
                {
                    if (Openness.PlcAccess.OnlineError(ex)) { onlineSkipped++; continue; }
                    failure = ex;
                }
                using (Lock())
                {
                    var latest = Load();
                    if (!ReferenceEquals(latest, selectionBase))
                    {
                        byId = latest.objects.ToDictionary(n => n.id);
                        selectionBase = latest;
                        hydrationSnapshot = Snapshot();
                    }
                    IndexEntry current;
                    if (latest.built_utc != catalogGeneration || !byId.TryGetValue(id, out current) || IndexJson.Serializer().Serialize(current) != before || DirtyRevision() != dirtyBefore)
                    { conflicts++; continue; } // Concurrent write/refresh wins; never publish an older export as fresh.
                    if (failure == null)
                    {
                        string encoded = IndexJson.Serializer().Serialize(content);
                        Atomic(Path.Combine(Root, "content", content.hash + ".json"), encoded);
                        string sourcePath = Path.Combine(Root, "source", content.hash + (e.kind == "hardware" ? ".json" : ".xml"));
                        Atomic(sourcePath, source);
                        RememberContent(content, 2L * encoded.Length); current.content_hash = content.hash; current.indexed_utc = DateTime.UtcNow.ToString("o");
                        current.state = "ready"; current.freshness = "live_read_snapshot"; current.error = ""; current.fingerprint = content.hash;
                        updated++; OperationMetrics.Count("index_objects_parsed");
                    }
                    else { current.state = "error"; current.error = failure.Message; failed++; errors.Add(new { id = e.id, name = e.name, error = failure.Message }); }
                    Save(current);
                }
            }
            return new { read_reasons = reasons, updated = updated, reused = reused, failed = failed, online_skipped = onlineSkipped, conflicts = conflicts, stop_reason = stop, elapsed_ms = timer.ElapsedMilliseconds, errors = errors.ToArray(), status = Status() };
        }
        internal IEnumerable<IndexEntry> Select(string kind, string owner, string group, string name)
        {
            return Load().objects.Where(e => (kind.Length == 0 || e.kind.StartsWith(kind, StringComparison.OrdinalIgnoreCase))
                && (owner.Length == 0 || e.owner.IndexOf(owner, StringComparison.OrdinalIgnoreCase) >= 0)
                && (group.Length == 0 || e.group == group || e.group.StartsWith(group.TrimEnd('/') + "/", StringComparison.OrdinalIgnoreCase))
                && (name.Length == 0 || e.name.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0));
        }
        private void RememberContent(IndexContent content, long bytes)
        {
            const int budget = 8 * 1024 * 1024;
            if (bytes > budget || memory.ContainsKey(content.hash)) return;
            while (contentOrder.Count >= 128 || contentBytes + bytes > budget)
            {
                var oldest = contentOrder.Dequeue();
                contentBytes -= oldest.Value; memory.Remove(oldest.Key);
            }
            memory.Add(content.hash, content); contentBytes += bytes;
            contentOrder.Enqueue(new KeyValuePair<string,long>(content.hash, bytes));
        }
        internal IndexContent Content(IndexEntry e)
        {
            if (e.content_hash.Length == 0) return null;
            if (!HashHexRegex.IsMatch(e.content_hash)) throw new InvalidOperationException("非法索引内容指纹。");
            string file = Path.Combine(Root, "content", e.content_hash + ".json");
            if (!File.Exists(file)) return null;
            IndexContent c;
            if (memory.TryGetValue(e.content_hash, out c)) return c;
            var json = IndexJson.Serializer(); string encoded = ReadShared(file);
            try { c = json.Deserialize<IndexContent>(encoded); }
            catch (ArgumentException) { c = null; }
            catch (InvalidOperationException) { c = null; }
            bool hardware = e.kind == "hardware";
            if (c == null || c.hash != e.content_hash || (!hardware && (c.parser != ContentIndexer.ParserVersion ||
                c.object_name != e.name || !string.Equals(c.source_version, version, StringComparison.OrdinalIgnoreCase))))
            {
                string source = ReadShared(Path.Combine(Root, "source", e.content_hash + (hardware ? ".json" : ".xml")));
                c = hardware ? LiveIndexSource.Hardware(source) : ContentIndexer.Parse(source);
                if (c.hash != e.content_hash || (!hardware && (c.object_name != e.name || !string.Equals(c.source_version, version, StringComparison.OrdinalIgnoreCase))))
                    throw new IOException("源快照与目录指纹或对象身份不一致，请重新读取：" + e.name);
                encoded = json.Serialize(c);
                using (Lock()) Atomic(file, encoded);
                OperationMetrics.Count("index_local_reparses");
            }
            RememberContent(c, 2L * encoded.Length);
            return c;
        }
        // A query observes one dirty snapshot; no persistent cache hides external edits.
        private sealed class QueryState
        {
            internal readonly bool All;
            internal readonly HashSet<string> Names, Ids;
            internal readonly string Reason;
            internal readonly Dictionary<string, string> States = new Dictionary<string, string>();
            internal readonly Dictionary<string, bool> Files = new Dictionary<string, bool>();
            internal QueryState(IndexDirty dirty)
            {
                All = dirty.all; Names = new HashSet<string>(dirty.names, StringComparer.OrdinalIgnoreCase);
                Ids = new HashSet<string>(dirty.ids); Reason = dirty.reason ?? "";
            }
            internal bool Affected(IndexEntry entry) { return All || Ids.Contains(entry.id) || Names.Contains(entry.name); }
            internal bool IsDirty { get { return All || Names.Count != 0 || Ids.Count != 0; } }
        }
        private QueryState Snapshot() { return new QueryState(Dirty()); }
        internal IndexEntry[] DashboardSearch(string query, string kindFilter)
        {
            var entries = Load().objects;
            var snapshot = Snapshot();
            return entries.Where(e => (string.IsNullOrEmpty(kindFilter) || string.Equals(e.kind,kindFilter,StringComparison.OrdinalIgnoreCase)) &&
                (string.IsNullOrEmpty(query) || (e.name ?? "").IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0 ||
                 (e.group ?? "").IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0 || (e.owner ?? "").IndexOf(query,StringComparison.OrdinalIgnoreCase) >= 0))
                .Take(150).Select(e => e.WithQueryState(State(e,snapshot))).ToArray();
        }
        private sealed class LayerCounts
        {
            public string layer { get; set; }
            public int total, ready, stale, unverified, errors, catalog_only;
            public int pending { get { return total - ready; } }
            internal void Add(string state)
            {
                total++;
                switch (state)
                {
                    case "ready": ready++; break;
                    case "unverified": unverified++; break;
                    case "catalog_only": catalog_only++; break;
                    case "error": errors++; break;
                    default: stale++; break;
                }
            }
        }
        private LayerCounts[] CountLayers(IndexCatalog c,QueryState snapshot,out LayerCounts totals)
        {
            totals = new LayerCounts();
            var layers = new Dictionary<string,LayerCounts>();
            foreach (var e in c.objects)
            {
                int dot = e.kind.IndexOf('.');
                string key = dot < 0 ? e.kind : e.kind.Substring(0,dot);
                LayerCounts layer;
                if (!layers.TryGetValue(key,out layer)) layers.Add(key,layer = new LayerCounts {layer=key});
                string state = State(e,snapshot);
                layer.Add(state); totals.Add(state);
            }
            return layers.Values.ToArray();
        }
        internal object DashboardSummary()
        {
            var c = Load();
            var snapshot = Snapshot();
            LayerCounts counts;
            var layers = CountLayers(c,snapshot,out counts);
            return new { has_index = true, project_file = c.project_file, portal_version = c.portal_version,
                built_utc = c.built_utc, total_objects = c.objects.Count, layers,
                counts.total, counts.ready, counts.unverified, counts.stale, counts.catalog_only, counts.pending, counts.errors,
                dirty = snapshot.IsDirty, dirty_reason = snapshot.Reason,
                blocks_count = c.objects.Count(e => e.kind == "plc.block"), types_count = c.objects.Count(e => e.kind == "plc.type"),
                tags_count = c.objects.Count(e => e.kind == "plc.tags"), hmi_count = c.objects.Count(e => e.kind == "hmi.screens"), warnings = c.warnings };
        }

        internal object Status() { return Status(Snapshot()); }
        private object Status(QueryState snapshot)
        {
            var c = Load();
            LayerCounts counts;
            var layers = CountLayers(c,snapshot,out counts);
            return new { schema = c.schema, project_file = c.project_file, portal_version = c.portal_version, catalog_built_utc = c.built_utc,
                path_binding = string.IsNullOrEmpty(c.project_path_hash) ? "legacy_unverified" : "matched",
                counts.total, counts.ready, counts.unverified, counts.stale, counts.catalog_only, counts.pending, counts.errors,
                dirty = snapshot.IsDirty, dirty_reason = snapshot.Reason,
                catalog_changes = new { added = c.added, removed = c.removed, retained = c.retained }, layers,
                coverage = new { complete = false, excluded = new[] { "hmi.integrated_connections", "non_exportable_hmi_controls", "unified_hmi" }, empty_result = "not_found_in_indexed_scope", absence_proven = false,
                    states = new { catalog_only = "尚未索引内容", unverified = "无法核实快照是否仍有效，需要实时读取", stale = "内容已失效，需要刷新", error = "读取或解析失败，详见对象 error", unsupported = "接口不支持或本索引未覆盖", not_found = "仅在当前索引范围未找到，不证明对象不存在" },
                    note = "HMI 连接结果不包含集成连接；空列表不代表无连接。" },
                warnings = c.warnings.ToArray(), freshness = "snapshot coverage is not live freshness; catalog reconciliation alone does not verify content; manual TIA edits require refresh",
                recommended_tools = version == "V21" ? new[] { "tia_get_task_context", "tia_get_project_tree", "tia_find_references", "tia_query_cross_references" } : new[] { "tia_get_task_context", "tia_get_project_tree", "tia_find_references" } };
        }
        private string State(IndexEntry e, QueryState snapshot)
        {
            string state;
            if (snapshot.States.TryGetValue(e.id, out state)) return state;
            state = e.state;
            if (snapshot.Affected(e)) state = "stale";
            else if (state == "ready" && e.freshness == "unverified_snapshot") state = "unverified";
            else if (state == "ready")
            {
                bool exists;
                if (!snapshot.Files.TryGetValue(e.content_hash, out exists))
                {
                    OperationMetrics.Count("index_content_file_checks");
                    exists = File.Exists(Path.Combine(Root, "content", e.content_hash + ".json"));
                    snapshot.Files[e.content_hash] = exists;
                }
                if (!exists) state = "missing_content";
            }
            snapshot.States[e.id] = state;
            return state;
        }
        private object Locator(IndexEntry e, QueryState snapshot)
        {
            string read = e.kind.StartsWith("hmi.") ? "tia_read_hmi_configuration" : e.kind == "hardware" ? "tia_read_hardware_configuration" : e.kind == "plc.tags" ? "tia_read_tag_table" : e.kind == "plc.type" ? "tia_read_source" : "tia_read_block";
            if (e.kind == "plc.block" && (e.language == "SCL" || e.language == "STL")) read = "tia_read_source";
            var args = new Dictionary<string, object> { { "project_path", currentProjectPath }, { "response_mode", "compact" } };
            if (e.kind.StartsWith("hmi.")) { args["hmi_name"] = e.owner; args["kind"] = e.kind.Substring(4); args["name_filter"] = e.name; args["group_prefix"] = e.group; args["include_xml"] = true; }
            else if (e.kind == "hardware") { args["path_prefix"] = e.group; args["include_attributes"] = true; }
            else { if (!string.IsNullOrEmpty(e.unit_name)) args["unit_name"] = e.unit_name; args["plc_name"] = e.owner; args["group_path"] = e.group.Length == 0 ? "/" : e.group; args[e.kind == "plc.tags" ? "table_name" : "block_name"] = e.name; }
            return new { id = e.id, kind = e.kind, owner = e.owner, unit_name = e.unit_name, object_namespace = e.object_namespace, freshness = e.freshness, group_path = e.group, name = e.name, number = e.number, language = e.language,
                state = State(e, snapshot), indexed_utc = e.indexed_utc, content_hash = e.content_hash, error = e.error, preferred_v21_tool = version == "V21" && (e.kind == "plc.type" || e.kind == "plc.block" && e.language != "GRAPH") ? "tia_read_document" : read, next_read = new { tool = read, arguments = args } };
        }
        internal object Tree(string kind, string owner, string group, string name, int offset, int limit)
        {
            var snapshot = Snapshot();
            var all = Select(kind, owner, group, name).OrderBy(e => e.owner).ThenBy(e => e.unit_name).ThenBy(e => e.kind).ThenBy(e => e.group).ThenBy(e => e.name).ToArray();
            var page = all.Skip(offset).Take(limit).ToArray();
            return new { status = Status(snapshot), total_matches = all.Length, offset = offset, next_offset = offset + page.Length < all.Length ? (int?)(offset + page.Length) : null,
                tree = string.Join("\n", page.Select(e => e.owner + "/" + e.kind + "/" + (e.group.Length > 0 ? e.group + "/" : "") + e.name + " [" + State(e, snapshot) + "]")),
                objects = page.Select(e => Locator(e, snapshot)).ToArray() };
        }
        private static readonly Regex TermTokenRegex = new Regex(@"[A-Za-z_][A-Za-z0-9_]*|[0-9]+|[\p{IsCJKUnifiedIdeographs}]{2,}", RegexOptions.Compiled);
        private static readonly Regex AlphaNumGroupRegex = new Regex(@"[A-Za-z_]+([0-9]+)", RegexOptions.Compiled);
        private static readonly Regex CjkOnlyRegex = new Regex(@"^[\p{IsCJKUnifiedIdeographs}]+$", RegexOptions.Compiled);
        private static readonly Regex AlphaNumWeightRegex = new Regex(@"[A-Za-z_]+[0-9]+", RegexOptions.Compiled);
        private static readonly Regex HashHexRegex = new Regex("^[a-f0-9]{64}$", RegexOptions.Compiled);
        private static readonly Regex StartNonEmptyRegex = new Regex(@"start=[^ ]", RegexOptions.Compiled);

        private struct WeightedTerm
        {
            internal readonly string Text;
            internal readonly int Weight;
            internal WeightedTerm(string text)
            {
                Text = text;
                Weight = Math.Min(text.Length, 8) * (AlphaNumWeightRegex.IsMatch(text) ? 4 : 1);
            }
        }

        private static WeightedTerm[] Terms(string query)
        {
            var terms = TermTokenRegex.Matches(query).Cast<Match>().Select(m => m.Value).ToList();
            terms.AddRange(AlphaNumGroupRegex.Matches(query).Cast<Match>().Select(m => m.Groups[1].Value));
            foreach (string chinese in terms.Where(t => CjkOnlyRegex.IsMatch(t)).ToArray())
                for (int i = 0; i + 1 < chinese.Length; i++) terms.Add(chinese.Substring(i, 2));
            foreach (var pair in new[] { new[] { "气缸", "cylinder" }, new[] { "复位", "reset" }, new[] { "自动", "auto" }, new[] { "报警", "alarm" }, new[] { "映射", "mapping" }, new[] { "画面", "hmi.screens" }, new[] { "流程", "graph" } })
                if (query.Contains(pair[0])) terms.Add(pair[1]);
            return terms.Distinct(StringComparer.OrdinalIgnoreCase).Select(t => new WeightedTerm(t)).ToArray();
        }
        private static int Score(string text, WeightedTerm[] terms)
        {
            int sum = 0;
            for (int i = 0; i < terms.Length; i++)
            {
                if (text.IndexOf(terms[i].Text, StringComparison.OrdinalIgnoreCase) >= 0)
                    sum += terms[i].Weight;
            }
            return sum;
        }
        internal IndexEntry[] Ranked(string query, int limit, string kind = "", string owner = "", string group = "")
        {
            if (query.Length > 1000) throw new ArgumentException("query 最多1000字符。");
            EnsureLookup();
            var terms = Terms(query); if (terms.Length == 0) throw new ArgumentException("query 需要有效的对象名称、符号或任务关键词。");
            string key = PlanKey(query, limit, kind, owner, group); string[] cached;
            if (rankedPlans.TryGetValue(key, out cached)) return cached.Select(id => entriesById[id]).ToArray();
            var ranked = Select(kind, owner, group, "").Select(e => {
                var c = Lookup(e); int score = 4 * Score(e.name + " " + e.object_namespace + " " + e.unit_name + " " + e.group + " " + e.kind + " " + e.language, terms) + (c == null ? 0 : Score(c.search_text ?? "", terms));
                return new { entry = e, score = score };
            }).Where(r => r.score > 0).OrderByDescending(r => r.score).ThenBy(r => r.entry.id).Take(limit).Select(r => r.entry).ToArray();
            Remember(rankedPlans, key, ranked); return ranked;
        }
        private object Summary(IndexEntry e, string query, int facts, QueryState snapshot)
        {
            var c = Content(e); var terms = Terms(query);
            return new { identity = Locator(e, snapshot), facts = c == null ? new object[0] : c.facts.OrderByDescending(f => Score(f.text, terms) + (f.kind == "member_structure" ? 2 : 0) + (f.kind == "hmi_tag" && (f.text.Contains("address=%") || StartNonEmptyRegex.IsMatch(f.text)) ? 3 : 0)).Take(facts).Select(f => (object)new { kind = f.kind, location = f.location, text = f.text.Length > 600 ? f.text.Substring(0, 600) : f.text, truncated = f.text.Length > 600 }).ToArray(),
                references = c == null ? new object[0] : c.references.OrderByDescending(r => Score(r.target, terms)).Take(facts).Select(r => (object)new { relation = r.relation, target = r.target.Length > 500 ? r.target.Substring(0, 500) : r.target, location = r.location, evidence = r.evidence }).ToArray(),
                io_mappings = c == null ? new object[0] : c.mappings.Take(facts).Select(m => (object)new { source = m.source, target = m.target, location = m.location, source_addresses = ResolveAddresses(e, m.source, snapshot), target_addresses = ResolveAddresses(e, m.target, snapshot) }).ToArray(),
                total_facts = c == null ? 0 : c.facts.Count, total_references = c == null ? 0 : c.references.Count,
                static_dependencies = StaticDependencyState(e, c, snapshot, facts),
                warnings = c == null ? new[] { "Content not indexed; hydrate this scope or live-read the target." } : c.warnings.ToArray() };
        }
        internal object Context(string query, int limit, int facts, string kind = "", string owner = "", string group = "")
        {
            var snapshot = Snapshot();
            var selected = Ranked(query, limit, kind, owner, group).ToList(); var direct = selected.Select(e => e.id).ToArray();
            var terms = Terms(query); var related = new Dictionary<string, IndexEntry>(); var relevance = new Dictionary<string, int>();
            string key = PlanKey(query, limit, kind, owner, group); string[] cached;
            if (contextPlans.TryGetValue(key, out cached)) selected = cached.Select(id => entriesById[id]).ToList();
            else {
            foreach (var e in selected.ToArray())
            {
                var c = Content(e); if (c == null) continue;
                foreach (var target in c.references.Select(r => r.target).Distinct().Take(250))
                {
                    var candidates = ResolveDefinitions(target).Where(n => n.id != e.id);
                    if (e.kind.StartsWith("plc.")) candidates = candidates.Where(n =>
                        n.owner == e.owner && n.unit_name == e.unit_name && n.object_namespace == e.object_namespace);
                    foreach (var n in candidates.Where(n => !selected.Contains(n)))
                    {
                        related[n.id] = n; int prior; relevance.TryGetValue(n.id, out prior);
                        var detail = Lookup(n);
                        int score = 4 * Score(n.name + " " + n.group + " " + n.kind, terms) + (detail == null ? 0 : Score(detail.search_text ?? "", terms)) + 2 * Score(target, terms);
                        relevance[n.id] = Math.Max(prior, score);
                    }
                }
            }
            selected.AddRange(related.Values.OrderByDescending(n => relevance[n.id]).ThenBy(n => n.id).Take(limit));
            Remember(contextPlans, key, selected);
            }
            return new { status = Status(snapshot), query = query, match_basis = "keywords and explicit references; relevance is not proof of machine function",
                direct_match_ids = direct, objects = selected.Select(e => Summary(e, query, facts, snapshot)).ToArray(),
                next_step = "Read exact live targets using next_read before modifying. If context is incomplete, build content for the selected kind/owner/group/name; do not assume missing references mean no references." };
        }
        internal object References(string symbol, int offset, int limit)
        {
            if (string.IsNullOrWhiteSpace(symbol)) throw new ArgumentException("symbol 不能为空。");
            symbol = ContentIndexer.NormalizeSymbol(symbol);
            var snapshot = Snapshot();
            EnsureLookup(); List<ReferenceHit> matches;
            if (!referenceLookup.TryGetValue(symbol, out matches)) matches = new List<ReferenceHit>();
            var byId = Load().objects.ToDictionary(e => e.id);
            var rows = matches.Where(h => byId.ContainsKey(h.id)).ToArray();
            return new { status = Status(snapshot), symbol = symbol, total_matches = rows.Length, offset = offset,
                next_offset = offset < rows.Length && limit < rows.Length - offset ? (int?)(offset + limit) : null, references = rows.Skip(offset).Take(limit).Select(h => new { source = Locator(byId[h.id], snapshot), reference = h.reference }).ToArray(),
                coverage_note = "Only indexed snapshots are searched; pending/error objects and dynamic expressions can contain additional references." };
        }
    }
}
