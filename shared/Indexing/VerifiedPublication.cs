using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Indexing
{
    internal sealed partial class ProjectIndexStore
    {
        // A revision is a one-shot claim, scoped to the IDs marked before the mutation.
        // A new marker, another catalog scan or hydration always supersedes this claim.
        internal int PublishVerified(string revision, IDictionary<string,string> xmlById,
            IDictionary<string,string> stampsById, IEnumerable<IndexEntry> newEntries = null)
        {
            if (string.IsNullOrEmpty(revision) || xmlById == null || xmlById.Count == 0 || !Exists) return 0;
            var dirty = Dirty();
            if (revision != dirty.revision) return 0;
            var claims = new HashSet<string>(dirty.publish_ids);
            if (xmlById.Keys.Any(id => !claims.Contains(id))) return 0;
            var basis = Load();
            if (basis.project_path_hash != projectPathHash) return 0;
            var byId = basis.objects.ToDictionary(e=>e.id);
            var extra = (newEntries ?? Enumerable.Empty<IndexEntry>()).ToDictionary(e=>e.id);
            var updates = new Dictionary<string,IndexEntry>();
            var payloads = new Dictionary<string,VerifiedContent>();
            // Complete all identity checks and expensive parsing before taking the file lock.
            foreach (var row in xmlById)
            {
                IndexEntry prior, descriptor;
                byId.TryGetValue(row.Key,out prior);
                if (!extra.TryGetValue(row.Key,out descriptor)) descriptor = prior;
                if (descriptor == null) return 0;
                var entry = IndexEntry.Create(descriptor.kind,descriptor.owner,descriptor.group,descriptor.name,
                    descriptor.language,descriptor.number,descriptor.unit_name,descriptor.object_namespace);
                if (entry.id != row.Key) throw new InvalidDataException("回读对象标识与目录不一致。");
                XmlDocument doc;
                var identity = ContentIndexer.Identity(row.Value,out doc);
                var root = doc.SelectSingleNode("/Document/*[starts-with(local-name(),'SW.') or starts-with(local-name(),'Hmi.')]");
                if (root == null || identity.object_name != entry.name ||
                    !string.Equals(identity.source_version,version,StringComparison.OrdinalIgnoreCase) ||
                    (entry.kind=="plc.block" && !root.LocalName.StartsWith("SW.Blocks.",StringComparison.Ordinal)) ||
                    (entry.kind=="plc.tags" && root.LocalName!="SW.Tags.PlcTagTable") ||
                    (entry.kind=="plc.type" && !root.LocalName.StartsWith("SW.Types.",StringComparison.Ordinal)) ||
                    (entry.kind.StartsWith("hmi.") && !root.LocalName.StartsWith("Hmi.",StringComparison.Ordinal)) ||
                    entry.kind=="hardware")
                    throw new InvalidDataException("回读 XML 与目录对象或博途版本不匹配：" + entry.name);
                if (!payloads.ContainsKey(identity.hash))
                {
                    IndexContent parsed = null;
                    if (prior != null && prior.content_hash == identity.hash)
                    {
                        // A missing or corrupt cache is recoverable from this authoritative export.
                        try { parsed = Content(prior); }
                        catch (IOException) { }
                        catch (XmlException) { }
                    }
                    string encoded = null;
                    if (parsed == null)
                    {
                        using (OperationMetrics.Measure("index_parse")) parsed = ContentIndexer.ParseDocument(identity,doc);
                        encoded = IndexJson.Serializer().Serialize(parsed);
                        OperationMetrics.Count("index_objects_parsed");
                    }
                    payloads.Add(identity.hash,new VerifiedContent { Parsed=parsed, Encoded=encoded, Xml=row.Value });
                }
                string stamp;
                entry.source_stamp = stampsById!=null && stampsById.TryGetValue(row.Key,out stamp) ? stamp ?? "" : "";
                entry.content_hash = entry.fingerprint = identity.hash;
                entry.indexed_utc = DateTime.UtcNow.ToString("o");
                entry.state = "ready"; entry.freshness = "live_read_snapshot";
                updates.Add(row.Key,entry);
            }
            using (Lock())
            {
                if (Dirty().revision != revision || !ReferenceEquals(basis,Load())) return 0;
                var remaining = new QueryState(dirty);
                var rows = new List<IndexEntry>(basis.objects.Count);
                foreach (var existing in basis.objects)
                {
                    IndexEntry updated;
                    if (updates.TryGetValue(existing.id,out updated)) rows.Add(updated);
                    else if (remaining.Affected(existing))
                    {
                        // Consume the overlay only after persisting all other invalidations,
                        // including names and global marks from earlier or partial writes.
                        var copy = existing.WithQueryState(existing.state);
                        Invalidate(copy); rows.Add(copy);
                    }
                    else rows.Add(existing);
                }
                rows.AddRange(updates.Values.Where(e=>!byId.ContainsKey(e.id)));
                if (rows.Count>50000) throw new InvalidOperationException("合并后的索引目录超过 50000 个对象。");
                foreach (var item in payloads.Values)
                {
                    string hash = item.Parsed.hash;
                    string json = Path.Combine(Root,"content",hash+".json");
                    string xml = Path.Combine(Root,"source",hash+".xml");
                    if (item.Encoded!=null || !File.Exists(json))
                    {
                        string encoded = item.Encoded ?? IndexJson.Serializer().Serialize(item.Parsed);
                        Atomic(json,encoded);
                        RememberContent(item.Parsed,2L*encoded.Length);
                    }
                    if (item.Encoded!=null || !File.Exists(xml)) Atomic(xml,item.Xml);
                }
                if (rows.Count != basis.objects.Count)
                {
                    catalog.added = rows.Count - basis.objects.Count;
                    catalog.retained = basis.objects.Count; catalog.removed = 0;
                    catalog.built_utc = DateTime.UtcNow.ToString("o");
                }
                catalog.objects = rows;
                Save();
                File.Delete(DirtyFile);
                OperationMetrics.Count("index_readback_publications");
            }
            return updates.Count;
        }

        private sealed class VerifiedContent
        {
            internal IndexContent Parsed;
            internal string Encoded, Xml;
        }
    }
}
