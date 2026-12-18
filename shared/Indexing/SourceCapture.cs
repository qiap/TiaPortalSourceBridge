using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;

namespace TiaPortalSourceBridge.Indexing
{
    internal sealed partial class ProjectIndexStore
    {
        internal bool HasSourceFiles(IndexEntry entry)
        {
            return HashHexRegex.IsMatch(entry.content_hash ?? "") &&
                File.Exists(Path.Combine(Root,"source",entry.content_hash+".xml")) &&
                File.Exists(Path.Combine(Root,"content",entry.content_hash+".json"));
        }

        // Capture the catalog identity BEFORE Openness export. Never mark a dirty
        // object clean, or publish over a concurrent index writer / changed stamp.
        internal Func<string,string,string> PrepareCapture(string owner,string unit,string group,string name)
        {
            if (!Exists || !ReadSettings().enabled) return null;
            var catalogBefore=Load();
            if (catalogBefore.project_path_hash!=projectPathHash) return null;
            var entry=catalogBefore.objects.SingleOrDefault(e=>e.kind=="plc.block" && e.owner==owner &&
                (e.unit_name??"")==unit && e.group==group && e.name==name);
            if (entry==null) return null;
            long generation=catalogStamp;
            string revision=DirtyRevision();
            return (xml, stamp)=>{
                if (Encoding.UTF8.GetByteCount(xml)>8*1024*1024) return "too_large";
                if (!string.IsNullOrEmpty(entry.source_stamp) && stamp!=entry.source_stamp) return "stamp_changed";
                XmlDocument doc;
                var id=ContentIndexer.Identity(xml,out doc);
                if (id.object_name!=entry.name || !string.Equals(id.source_version,version,StringComparison.OrdinalIgnoreCase) ||
                    doc.SelectSingleNode("/Document/*[starts-with(local-name(),'SW.Blocks.')]")==null) return "identity_mismatch";
                if(entry.content_hash==id.hash && entry.state=="ready" && HasSourceFiles(entry) &&
                   entry.freshness=="live_read_snapshot" && File.GetLastWriteTimeUtc(CatalogFile).Ticks==generation &&
                   revision==DirtyRevision() && !Snapshot().Affected(entry)) return "unchanged";
                var content=ContentIndexer.Parse(xml);
                string encoded=IndexJson.Serializer().Serialize(content);
                using (Lock())
                {
                    if (!Exists || File.GetLastWriteTimeUtc(CatalogFile).Ticks!=generation ||
                        revision!=DirtyRevision() || !ReferenceEquals(catalogBefore,Load())) return "conflict";
                    Atomic(Path.Combine(Root,"content",content.hash+".json"),encoded);
                    Atomic(Path.Combine(Root,"source",content.hash+".xml"),xml);
                    RememberContent(content,2L*encoded.Length);
                    entry.content_hash=entry.fingerprint=content.hash;
                    entry.indexed_utc=DateTime.UtcNow.ToString("o");
                    entry.source_stamp=stamp??"";
                    entry.error="";
                    entry.state="ready";
                    entry.freshness="live_read_snapshot";
                    Save(entry);
                    return Snapshot().Affected(entry) ? "saved_pending_recheck" : "saved";
                }
            };
        }
    }
}
