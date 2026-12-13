using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using TiaPortalSourceBridge.Indexing;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private sealed class PendingBlockIndex
        {
            internal ProjectIndexStore Store;
            internal string Revision;
            internal HashSet<string> Ids;
        }

        // Keys include path-bound project storage, PLC, unit, group and object kind.
        // A cached caller may be affected by interface/instance DB regeneration during compile.
        internal static HashSet<string> RelatedIndexEntries(ProjectIndexStore store, string owner,
            IEnumerable<string> targets, IEnumerable<string> names, bool includeHmi)
        {
            var dirty = new HashSet<string>(targets, StringComparer.Ordinal);
            var symbols = new HashSet<string>(names, StringComparer.OrdinalIgnoreCase);
            if (symbols.Count==0) return dirty;
            foreach (var row in store.Load().objects)
            {
                bool samePlc = row.owner==owner && row.kind=="plc.block";
                if (!samePlc && !(includeHmi && row.kind.StartsWith("hmi.",StringComparison.Ordinal))) continue;
                if (dirty.Contains(row.id) || string.IsNullOrEmpty(row.content_hash)) continue;
                try
                {
                    var content=store.Content(row);
                    if (content==null || content.references==null ||
                        content.references.Any(r=>symbols.Contains((r.target??"").Trim('"').Split('.')[0].Trim('"'))) ||
                        (includeHmi && content.bindings!=null && content.bindings.Any(b=>symbols.Any(
                            s=>(b.symbol??"").IndexOf(s,StringComparison.OrdinalIgnoreCase)>=0))))
                        dirty.Add(row.id);
                }
                catch (Exception) { dirty.Add(row.id); }
            }
            return dirty;
        }

        private PendingBlockIndex BeginBlockIndex(string path, string owner, LocalBlockFile[] files)
        {
            var store=Index(NewProjectConfig(path,owner,""));
            if (!store.Exists) return null;
            var rows=store.Load().objects;
            var ids=new HashSet<string>();
            foreach (var f in files)
            {
                string group=f.Item.group_path;
                var old=rows.Where(e=>e.owner==owner && e.kind=="plc.block" && string.IsNullOrEmpty(e.unit_name)
                        && e.name.Equals(f.Item.block_name,StringComparison.OrdinalIgnoreCase)).ToArray();
                foreach(var x in old) ids.Add(x.id);
                var found=old.FirstOrDefault(e=>string.Equals(e.group,group,StringComparison.OrdinalIgnoreCase));
                f.Target=IndexEntry.Create("plc.block",owner,found==null?group:found.group,f.Item.block_name);
                ids.Add(f.Target.id);
            }
            bool dataChange=files.Any(f=>f.Kind.EndsWith("DB",StringComparison.OrdinalIgnoreCase));
            var affected=RelatedIndexEntries(store,owner,ids,files.Select(f=>f.Item.block_name),dataChange);
            string revision=store.MarkDirtyIds(affected.ToArray(),"tia_import_local_files");
            ScheduleIndexCheck(store,Checkpoint.Plc,affected);
            return new PendingBlockIndex{Store=store,Revision=revision,Ids=affected};
        }

        private object FinishBlockIndex(PendingBlockIndex batch, LocalBlockFile[] files, bool success)
        {
            if (batch==null) return new {state="not_built",updated=0};
            if (!success || files.Any(f=>string.IsNullOrEmpty(f.VerifiedXml)))
                return new {state="pending",updated=0,reason="批次未完整核验或回读期间对象变化，保留失效标记。"};
            var watch=Stopwatch.StartNew();
            try
            {
                int count=batch.Store.PublishVerified(batch.Revision,
                    files.ToDictionary(f=>f.Target.id,f=>f.VerifiedXml),
                    files.ToDictionary(f=>f.Target.id,f=>f.SourceStamp),
                    files.Select(f=>f.Target).ToArray());
                if (count==files.Length)
                {
                    foreach(var f in files) _pendingObjects.Remove(f.Target.id);
                    MaintenanceStatus(batch.Store,"pending","已复用编译后的回读，等待核对关联对象。");
                }
                return new {state=count==files.Length?"updated":"pending",updated=count,
                    affected=batch.Ids.Count,elapsed_ms=watch.Elapsed.TotalMilliseconds};
            }
            catch (Exception ex)
            {
                // The write, journal and readback already completed. Report index errors separately.
                MaintenanceStatus(batch.Store,"failed",RootMessage(ex));
                return new {state="pending",updated=0,reason=RootMessage(ex),elapsed_ms=watch.Elapsed.TotalMilliseconds};
            }
        }

        private void InvalidateScope(ProjectIndexStore store,string name,Dictionary<string,object> args,string[] names,string reason)
        {
            if(!store.Exists)return;
            bool hmi=name.Contains("hmi");
            bool hardware=name.Contains("hardware");
            bool tags=name.Contains("tag_table");
            bool compile=name.StartsWith("tia_compile_",StringComparison.Ordinal);
            string owner=StringArg(args,hmi?"hmi_name":"plc_name");
            string prefix=hardware?"hardware":hmi?"hmi.":tags?"plc.tags":"plc.";
            Checkpoint scope=hardware?Checkpoint.Hardware:hmi?Checkpoint.Hmi:Checkpoint.Plc;
            var rows=store.Load().objects.Where(e=>e.kind.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
            var owners=rows.Where(e=>e.owner==owner || e.owner.EndsWith(" / "+owner,StringComparison.OrdinalIgnoreCase))
                .Select(e=>e.owner).Distinct().ToArray();
            if(owners.Length==1) rows=rows.Where(e=>e.owner==owners[0]).ToArray();
            var targets=rows.Where(e=>names==null || names.Length==0 || names.Contains(e.name,StringComparer.OrdinalIgnoreCase)).ToArray();
            var ids=new HashSet<string>(targets.Select(t=>t.id));
            if(!hardware && !hmi && !compile)
            {
                foreach(string plc in rows.Select(e=>e.owner).Distinct())
                    ids.UnionWith(RelatedIndexEntries(store,plc,ids,names??new string[0],true));
                // Tag addresses and type definitions can affect PLC and HMI symbols
                // whose dependencies cannot be narrowed using the table name alone.
                if(tags || name.Contains("source") || targets.Any(t=>t.kind=="plc.type"))
                    ids.UnionWith(store.Load().objects.Where(e=>!string.IsNullOrEmpty(e.content_hash)
                        && (e.kind.StartsWith("hmi.") || e.kind=="plc.block" && (owners.Length!=1 || e.owner==owners[0]))).Select(e=>e.id));
            }
            if (hardware)
            {
                scope|=Checkpoint.Plc;
                ids.UnionWith(store.Load().objects.Where(e=>e.kind=="plc.tags" || e.kind=="plc.block").Select(e=>e.id));
            }
            if (ids.Count==0) ids.UnionWith(rows.Select(e=>e.id));
            if (ids.Count>0) store.MarkDirtyIds(ids.ToArray(),reason);
            else store.MarkDirty(names,reason);
            ScheduleIndexCheck(store,scope,ids);
        }
    }
}
