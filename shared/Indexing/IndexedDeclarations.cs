using System;
using System.IO;
using System.Linq;

namespace TiaPortalSourceBridge.Indexing
{
    internal sealed partial class ProjectIndexStore
    {
        internal object Declarations(string owner, string id, string hash, int offset)
        {
            long stamp = File.GetLastWriteTimeUtc(CatalogFile).Ticks;
            string dirty = DirtyRevision();
            var entry = Load().objects.SingleOrDefault(e => e.owner == owner && e.id == id &&
                (e.kind == "plc.type" || e.kind == "plc.tags"));
            if (entry == null || !HashHexRegex.IsMatch(hash ?? "") || entry.content_hash != hash || State(entry,Snapshot()) != "ready")
                throw new InvalidOperationException("声明快照缺失或已变化，请重新检索工程索引。");
            var content = Content(entry);
            if (content == null || content.facts == null) throw new IOException("索引中缺少声明内容。");
            string kind = entry.kind == "plc.type" ? "member" : "plc_tag";
            var declarations = content.facts.Where(f => f.kind == kind);
            int total = declarations.Count();
            if (offset < 0 || offset > total) throw new ArgumentOutOfRangeException("offset");
            var page = declarations.Skip(offset).Take(100).ToArray();
            if (stamp != File.GetLastWriteTimeUtc(CatalogFile).Ticks || dirty != DirtyRevision())
                throw new IOException("读取期间索引发生变化，请重新检索。");
            return new {entry.name,entry.kind,entry.indexed_utc,source="index_cache",total,offset,items=page};
        }
    }
}
