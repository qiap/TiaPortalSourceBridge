using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Serialization;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Configuration;

internal static class IndexChecks
{
    private static int checks;
    private static void Check(bool ok, string text) { if (!ok) throw new Exception(text); checks++; }
    private static Dictionary<string, object> Map(object data) { return IndexJson.Map(data); }
    private static int Num(object data, string key) { return Convert.ToInt32(Map(data)[key]); }
    private static Dictionary<string, object> CallerDependencies(ProjectIndexStore store)
    {
        var summaries = (object[])Map(store.Context("StateCaller",4,4))["objects"];
        var caller = summaries.Cast<Dictionary<string,object>>().Single(s=>Convert.ToString(Map(s["identity"])["name"])=="StateCaller");
        return Map(caller["static_dependencies"]);
    }
    private static bool HasDependencyEvidence(Dictionary<string,object> state,string target,string evidence)
    {
        return ((object[])state["evidence"]).Cast<Dictionary<string,object>>().Any(e=>
            Convert.ToString(e["target"])==target && Convert.ToString(e["state"])==evidence);
    }
    private static string Xml(string name, string body)
    { return "<Document><Engineering version='V17'/><SW.Blocks.FC ID='0'><AttributeList><Name>" + name + "</Name></AttributeList><ObjectList>" + body + "</ObjectList></SW.Blocks.FC></Document>"; }
    private static string Unit(string body)
    { return "<SW.Blocks.CompileUnit ID='1'><AttributeList><NetworkSource>" + body + "</NetworkSource></AttributeList></SW.Blocks.CompileUnit>"; }
    private static IndexEntry Entry(string name, string stamp = "") { return IndexEntry.Create("plc.block", "PLC", "", name, "LAD", "1", "", "", stamp); }
    private static void CheckEqualTimestamp(string root)
    {
        // Build with final source paths under MAX_PATH, but too long to append a second hash.
        string parent = Path.Combine(root, "nested");
        string testPath = Path.Combine(parent,"Long.ap17");
        int slack = 154 - new ProjectIndexStore(testPath,"V17").Root.Length;
        if (slack > 1) parent = Path.Combine(parent,new string('x',slack-1));
        var deep = new ProjectIndexStore(Path.Combine(parent,"Long.ap17"),"V17");
        deep.BuildCatalog(w=>new List<IndexEntry>{Entry("Alpha","v1")});
        deep.Hydrate(deep.Load().objects,e=>Xml(e.name,""),1,false);
        Check(Num(deep.Status(),"ready")==1,"deep directory accommodates atomic source publication");
        var path=Path.Combine(root,"same-time.ap17");
        var store=new ProjectIndexStore(path,"V17");
        var peer=new ProjectIndexStore(path,"V17");
        string file=Path.Combine(store.Root,"catalog.json");
        store.BuildCatalog(w=>new List<IndexEntry>{Entry("Alpha","v1")});
        var stamp=File.GetLastWriteTimeUtc(file);
        Check(peer.Load().objects.Single().name=="Alpha","prime peer cache");
        Action<string,string> replace=(a,b)=>{
            string next=file+".next";
            File.WriteAllText(next,File.ReadAllText(file).Replace(a,b),new System.Text.UTF8Encoding(false));
            File.SetLastWriteTimeUtc(next,stamp);
            Check(new FileInfo(file).Length==new FileInfo(next).Length,"same-length fixture");
            File.Replace(next,file,null);
            File.SetLastWriteTimeUtc(file,stamp);
        };
        replace("Alpha","Bravo");
        Check(peer.Load().objects.Single().name=="Bravo","detect replacement with equal length and mtime");
        bool refused=false;
        try { peer.BuildCatalog(w=>{replace("Bravo","Gamma");return new List<IndexEntry>{Entry("Lost")};}); }
        catch (InvalidOperationException ex) { refused=ex.Message.Contains("扫描期间"); }
        Check(refused && peer.Load().objects.Single().name=="Gamma","never overwrite a concurrent catalog replacement");
    }
    private static void CheckReadbackPublication(string root)
    {
        string path=Path.Combine(root,"readback.ap17");
        var store=new ProjectIndexStore(path,"V17");
        var peer=new ProjectIndexStore(path,"V17");
        var a=Entry("A","a1"); var b=Entry("B","b1");
        var twin=IndexEntry.Create("plc.block","PLC2","","A","LAD","1",sourceStamp:"a2");
        var panel=IndexEntry.Create("hmi.screens","Panel","","A","HMI");
        var rows=new List<IndexEntry>{a,b,twin,panel};
        store.BuildCatalog(w=>rows);
        store.Hydrate(rows,e=>Xml(e.name,""),4,false);
        string xml=Xml("A",Unit("<CallInfo Name='UpdatedTarget' BlockType='FC'/>"));
        var updates=new Dictionary<string,string>{{a.id,xml},{b.id,Xml("B","")}};
        var stamps=new Dictionary<string,string>{{a.id,"changed"}};
        string bFile=Path.Combine(store.Root,"source",b.content_hash+".xml");
        var oldTime=File.GetLastWriteTimeUtc(bFile);
        string first=store.MarkDirtyIds(new[]{a.id,a.id},"first");
        Check(Num(peer.Status(),"ready")==3 && Num(peer.Status(),"stale")==1 &&
            peer.DashboardSearch("A","").Count(e=>e.state=="stale")==1,"ID target ignores namesakes across owners and kinds");
        Check(store.PublishVerified(first,updates,stamps)==0 && Num(store.Status(),"stale")==1,
            "readback cannot publish a different object's unclaimed data");
        string revision=peer.MarkDirtyIds(new[]{a.id,b.id},"second");
        Check(store.PublishVerified(first,new Dictionary<string,string>{{a.id,xml}},stamps)==0,
            "old revision loses to a newer invalidation");
        Check(store.PublishVerified(revision,updates,stamps)==2 && Num(peer.Status(),"ready")==4 &&
            Num(peer.References("UpdatedTarget",0,1),"total_matches")==1,"verified batch and reverse edges visible in another store");
        Check(File.GetLastWriteTimeUtc(bFile)==oldTime,"unchanged source snapshot is reused");
        Check(store.Load().objects.Single(e=>e.id==a.id).source_stamp=="changed" &&
            store.Load().objects.Single(e=>e.id==b.id).source_stamp=="","stamps refreshed or cleared after publication");
        Check(peer.PublishVerified(revision,updates,stamps)==0,"consumed revision cannot replay");
        string target=store.MarkDirtyIds(new[]{a.id,b.id},"bad XML");
        bool refused=false;
        try { store.PublishVerified(target,new Dictionary<string,string>{{a.id,Xml("A","")},{b.id,Xml("Other","")}},null); }
        catch(InvalidDataException) { refused=true; }
        Check(refused && Num(peer.Status(),"stale")==2 && Num(peer.References("UpdatedTarget",0,1),"total_matches")==1,
            "identity mismatch leaves complete previous batch and dirty overlay intact");
        peer.MarkDirty(new[]{"A"},"other pending write");
        string latest=store.MarkDirtyIds(new[]{a.id},"partial write");
        Check(store.PublishVerified(latest,new Dictionary<string,string>{{a.id,Xml("A","")}},stamps)==1 &&
            Num(peer.Status(),"stale")==3 && Num(peer.References("UpdatedTarget",0,1),"total_matches")==0,
            "other IDs and broad name invalidations survive publication");
        store.Hydrate(store.Load().objects,e=>Xml(e.name,""),4,false);
        var newBlock=Entry("Added","v1");
        string adding=store.MarkDirtyIds(new[]{newBlock.id},"new block");
        Check(store.PublishVerified(adding,new Dictionary<string,string>{{newBlock.id,Xml("Added","")}},null,new[]{newBlock})==1 &&
            Num(peer.Status(),"ready")==5,"verified new block enters catalog atomically");
        peer.MarkDirtyIds(new[]{panel.id},"pending HMI");
        var next=Entry("Moved","v2");
        store.BuildCatalog(w=>new List<IndexEntry>{Entry("A","changed"),next},false,true,true,"plc.block",e=>e.owner=="PLC");
        Check(Num(peer.Status(),"total")==4 && Num(peer.Status(),"ready")==2 && Num(peer.Status(),"stale")==1 &&
            peer.Load().objects.Single(e=>e.id==panel.id).state=="stale","scoped merge replaces only one owner, preserving earlier dirty and ready states");
        var counts=Map(peer.DashboardSummary());
        Check(Num(counts,"pending")==2 && Num(counts,"catalog_only")==1 &&
            ((object[])counts["layers"]).Cast<Dictionary<string,object>>().All(x=>Num(x,"pending")==Num(x,"total")-Num(x,"ready")),
            "dashboard and per-layer counters agree");
        var token=peer.MarkDirtyIds(new[]{a.id},"race with authoritative live read");
        store.Hydrate(store.Load().objects.Where(e=>e.id==a.id),e=>Xml("A",""),1,false);
        Check(peer.PublishVerified(token,new Dictionary<string,string>{{a.id,xml}},stamps)==0 &&
            Num(store.References("UpdatedTarget",0,1),"total_matches")==0,"late publication cannot overwrite a later live read");
    }
    private static void CheckIndexerPathsAndLinks()
    {
        string deep = "<Member Name='Outer'><Sections><Section><Member Name='A.B'><Member Name='A&amp;B' Datatype='DInt'/></Member></Section></Sections></Member>";
        string xml = "<Document><SW.Blocks.FB><AttributeList><Name>Test</Name><Interface><Sections xmlns='urn:interface'><Section>" +
            deep + "</Section></Sections></Interface></AttributeList></SW.Blocks.FB></Document>";
        Check(ContentIndexer.Parse(xml).facts.Any(f => f.kind == "member" && f.text == "Outer.\"A.B\".\"A&B\" : DInt = "), "nested dotted and special member path across sections");
        string[] values = { "<LinkList><Value TargetID='#1'/></LinkList>", "<LinkList><Value TargetID='#missing'/></LinkList>",
            "<LinkList><Value TargetID='#1'><Name>Explicit</Name></Value></LinkList>", "<LinkList><Value/></LinkList>",
            "<AttributeList><Value>Literal</Value></AttributeList><LinkList><Value TargetID='#1'/></LinkList>" };
        string parameters = string.Join("", values.Select(v => "<Hmi.Event.FunctionListEntryParameter>" + v + "</Hmi.Event.FunctionListEntryParameter>"));
        string hmi = "<Document><Hmi.Screen.Screen><ObjectList><Target ID='1'><AttributeList><Name>First</Name></AttributeList></Target>" +
            "<Target ID='1'><AttributeList><Name>Second</Name></AttributeList></Target><Hmi.Event.FunctionListEntry><AttributeList><Name>Fn</Name></AttributeList><ObjectList>" +
            parameters + "</ObjectList></Hmi.Event.FunctionListEntry></ObjectList></Hmi.Screen.Screen></Document>";
        Check(ContentIndexer.Parse(hmi).facts.Single(f => f.kind == "hmi_event").text ==
            "Fn(=First; =#missing; =Explicit; =; =Literal)", "lazy HMI link lookup preserves first ID, missing, named, empty and literal targets");
    }
    public static int Main(string[] args)
    {
        if (args.Length == 2 && args[0] == "--interrupt-index")
        {
            var child = new ProjectIndexStore(args[1], "V17");
            child.Hydrate(child.Load().objects, e => {
                if (e.name == "Second") Environment.Exit(71);
                return Xml(e.name, "");
            }, 2, false);
            return 1;
        }
        if (args.Length == 1 && args[0] == "--benchmark-tag-cache")
        {
            TagTableCacheChecks.Run(Check, true);
            var members = Enumerable.Range(0, 256).Select(i =>
                "<Member Name='Group" + i + "' Datatype='Struct'><Member Name='Value' Datatype='Bool'/></Member>");
            var ids = Enumerable.Range(0, 8192).Select(i => "<Item ID='" + i + "'/>");
            string fixture = "<Document><SW.Blocks.GlobalDB><AttributeList><Name>Bench</Name><Interface><Sections><Section>" +
                string.Concat(members) + "</Section></Sections></Interface></AttributeList><ObjectList>" + string.Concat(ids) +
                "</ObjectList></SW.Blocks.GlobalDB></Document>";
            var samples = new List<double>();
            for (int i = 0; i < 12; i++)
            {
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var parsed = ContentIndexer.Parse(fixture);
                clock.Stop();
                Check(parsed.facts.Count(f => f.kind == "member") == 512, "index benchmark member evidence");
                if (i >= 3) samples.Add(clock.Elapsed.TotalMilliseconds);
            }
            Console.WriteLine("ContentIndexer.Parse (512 members, 8192 object IDs): median of 9 warmed parses = {0:F2} ms", samples.OrderBy(v => v).ElementAt(4));
            return 0;
        }
        string root = Path.Combine(Path.GetTempPath(), "tia-index-" + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(root);
        try
        {
            TagTableCacheChecks.Run(Check, false);
            CheckIndexerPathsAndLinks();
            CheckEqualTimestamp(root);
            CheckReadbackPublication(root);
            if (args.Length == 1 && args[0] == "--benchmark")
            {
                var times = new List<long>();
                for (int run = 0; run < 3; run++)
                {
                    var scale = new ProjectIndexStore(Path.Combine(root, "scale" + run + ".ap17"), "V17");
                    scale.BuildCatalog(w => Enumerable.Range(0, 2000).Select(i => Entry("Station" + i, "1")).ToList());
                    var timer = System.Diagnostics.Stopwatch.StartNew();
                    var result = scale.Hydrate(scale.Load().objects.Take(48), e => Xml(e.name, ""), 48, false, 60000);
                    timer.Stop();
                    Check(Num(result, "updated") == 48, "all benchmark objects committed");
                    times.Add(timer.ElapsedMilliseconds);
                }
                Console.WriteLine("INDEX BENCHMARK 2000 catalog objects, 48 durable checkpoints, 3 runs (ms): " +
                    string.Join(", ", times) + "; median=" + times.OrderBy(t => t).ElementAt(1));
                return 0;
            }
            var declarations = new ProjectIndexStore(Path.Combine(root,"decl.ap17"),"V17");
            foreach (string kind in new[] {"plc.type","plc.tags"})
            {
                var objectName=kind=="plc.type"?"MotorType":"Signals";
                declarations.BuildCatalog(w => new List<IndexEntry> {IndexEntry.Create(kind,"PLC","Group",objectName)});
                string xml=kind=="plc.type"
                    ? "<SW.Types.PlcStruct><AttributeList><Name>MotorType</Name><Interface><Sections><Section>"+string.Concat(Enumerable.Range(0,105).Select(i=>"<Member Name='X"+i+"' Datatype='Int'/>"))+"</Section></Sections></Interface></AttributeList></SW.Types.PlcStruct>"
                    : "<SW.Tags.PlcTagTable><AttributeList><Name>Signals</Name></AttributeList><ObjectList><SW.Tags.PlcTag><AttributeList><Name>Ready</Name><LogicalAddress>%I0.1</LogicalAddress><DataTypeName>Bool</DataTypeName></AttributeList></SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable>";
                declarations.Hydrate(declarations.Load().objects,e=>"<Document><Engineering version='V17'/>"+xml+"</Document>",1,false,60000);
                var ent=declarations.Load().objects.Single();
                var result=Map(declarations.Declarations("PLC",ent.id,ent.content_hash,kind=="plc.type"?100:0));
                var rows=(object[])result["items"];
                Check(rows.Length==(kind=="plc.type"?5:1),"page of indexed declarations");
                Check(Convert.ToString(Map(rows[0])["text"]).Contains(kind=="plc.type"?"X100":"%I0.1"),"actual member or tag declaration");
                bool rejected=false;
                try { declarations.Declarations("other",ent.id,ent.content_hash,0); } catch(InvalidOperationException){rejected=true;}
                Check(rejected,"declarations bound to PLC");
                declarations.MarkDirty(new[]{objectName},"test");
                rejected=false;
                try { declarations.Declarations("PLC",ent.id,ent.content_hash,0); } catch(InvalidOperationException){rejected=true;}
                Check(rejected,"dirty declaration refused");
            }
            var store = new ProjectIndexStore(Path.Combine(root, "test.ap17"), "V17");
            store.BuildCatalog(w => new List<IndexEntry> { Entry("A"), Entry("Ghost"), IndexEntry.Create("hardware", "hardware", "rack", "Rack") });
            var stampMethod = typeof(LiveIndexSource).GetMethod("SourceStamp", BindingFlags.NonPublic | BindingFlags.Static);
            if (stampMethod != null)
            {
                var api = FormatterServices.GetUninitializedObject(stampMethod.GetParameters()[0].ParameterType);
                Func<object,bool,string> stamp = (o,isBlock) => (string)stampMethod.Invoke(null,new object[]{api,o,isBlock});
                var now = new DateTime(2026,1,1);
                var type = new { ModifiedDate=now, InterfaceModifiedDate=now, IsConsistent=true };
                var changedType = new { ModifiedDate=now, InterfaceModifiedDate=now.AddTicks(1), IsConsistent=true };
                Check(stamp(type,false).Length>0 && stamp(type,false)!=stamp(changedType,false), "type stamp includes full interface ticks");
                Check(stamp(type,true)=="" && stamp(new { IsConsistent=false },false)=="", "missing block code stamp and inconsistent object force read");
                var block = new { ModifiedDate=now, InterfaceModifiedDate=now, CodeModifiedDate=now, IsConsistent=true };
                var edit = new { ModifiedDate=now, InterfaceModifiedDate=now, CodeModifiedDate=now.AddTicks(1), IsConsistent=true };
                Check(stamp(block,true)!=stamp(edit,true), "code-only edit changes block stamp");
                var session=(TiaPortalSourceBridge.Openness.OpennessSession)FormatterServices.GetUninitializedObject(typeof(TiaPortalSourceBridge.Openness.OpennessSession));
                typeof(TiaPortalSourceBridge.Openness.OpennessSession).GetProperty("Api").GetSetMethod(true).Invoke(session,new[]{api});
                var exporter = new LiveIndexSource(session);
                var verify = typeof(LiveIndexSource).GetMethod("VerifiedExport", BindingFlags.Instance | BindingFlags.NonPublic);
                bool stampRejected=false;
                try {verify.Invoke(exporter,new object[]{Entry("A",stamp(block,true)),edit,(Func<string>)(() => "snapshot")});}
                catch(TargetInvocationException ex) {stampRejected=ex.InnerException is IOException;}
                Check(stampRejected, "edit between catalog scan and authoritative live export is rejected");
            }
            string first = Xml("A", Unit("<CallInfo Name='Callee' BlockType='FC'/><Access Scope='GlobalVariable'><Symbol><Component Name='DB'/><Component Name='literal.dot'/></Symbol></Access>"));
            store.Hydrate(new[] { store.Load().objects[0] }, e => first, 1, false);
            Check(Num(store.References("Callee", 0, 10), "total_matches") == 1, "initial reverse reference");
            Check(Num(store.References("DB", 0, 10), "total_matches") == 1, "parent symbol reference");
            Check(Num(store.References("DB.literal", 0, 10), "total_matches") == 0, "literal dot is not hierarchy");
            Check(Num(store.References("DB.\"literal.dot\"", 0, 10), "total_matches") == 1, "quoted literal exact lookup");
            Check(File.Exists(Path.Combine(store.Root, "query-cache.json")), "lookup persisted");
            var reopened = new ProjectIndexStore(Path.Combine(root, "test.ap17"), "V17");
            Check(Num(reopened.References("Callee", 0, 10), "total_matches") == 1, "cold process lookup cache");
            bool scanConflict = false;
            try { store.BuildCatalog(w => { reopened.MarkDirty(new[] { "Ghost" }, "during catalog scan"); return new List<IndexEntry> { Entry("A") }; }); }
            catch (InvalidOperationException) { scanConflict = true; }
            Check(scanConflict && store.Load().objects.Any(e => e.name == "Ghost"), "concurrent catalog invalidation prevents false deletion");
            store.BuildCatalog(w => new List<IndexEntry> { Entry("A"), Entry("New") }, false, true, false);
            Check(store.Load().removed == 1 && store.Load().added == 1, "reconcile additions and deletions");
            Check(store.Load().objects.Any(e => e.kind == "hardware"), "omitted hardware is not deleted");
            Check(store.Load().objects.First(e => e.name == "A").state == "unverified" && Num(store.Status(),"ready")==0 &&
                Num(store.DashboardSummary(),"unverified")==1, "reconnection cannot verify unstamped snapshots");
            Check(store.Load().objects.First(e => e.name == "A").freshness == "unverified_snapshot", "catalog is not proof of freshness");
            Check(Num(store.Hydrate(store.Select("plc.block","PLC","","A"), e=>first,1,false),"updated")==1,
                "unverified rows hydrate on demand without force");
            store.BuildCatalog(w => new List<IndexEntry> { Entry("A") });
            Check(store.Load().objects[0].state == "stale", "explicit refresh invalidates unstamped content");
            string second = Xml("A", Unit("<CallInfo Name='Other' BlockType='FC'/>"));
            store.Hydrate(store.Load().objects, e => second, 1, false);
            Check(Num(store.References("Callee", 0, 10), "total_matches") == 0, "updated object drops old references");
            Check(Num(store.References("Other", 0, 10), "total_matches") == 1, "updated object adds new references");
            Check(Num(reopened.References("Other", 0, 10), "total_matches") == 1, "other store observes catalog update");
            // Another writer can mark dirty while a slow export is in progress.
            var conflict = store.Hydrate(store.Load().objects, e => { reopened.MarkDirty(new[] { "A" }, "during export"); return first; }, 1, true);
            Check(Num(conflict, "conflicts") == 1, "concurrent invalidation rejects stale export");
            Check(Num(store.Status(), "ready") == 0, "concurrent write stays stale");
            store.Hydrate(store.Load().objects, e => second, 1, false);
            Check(Num(store.Status(), "ready") == 1, "resumes after concurrent conflict");
            var failed = store.Hydrate(store.Load().objects, e => { throw new IOException("export failed"); }, 1, true);
            Check(Num(failed, "failed") == 1, "export failure is checkpointed");
            Check(Num(store.Hydrate(store.Load().objects, e => second, 1, false), "reused") == 1, "resume does not loop on errors");
            store.Hydrate(store.Load().objects, e => second, 1, true);
            Check(Num(store.Status(), "ready") == 1, "forced retry succeeds");
            File.Delete(Path.Combine(store.Root, "content", store.Load().objects[0].content_hash + ".json"));
            Check(Num(store.References("Other", 0, 10), "total_matches") == 0, "missing content does not use in-memory ghost reference");
            store.Hydrate(store.Load().objects, e => second, 1, false);
            Check(Num(store.References("Other", 0, 10), "total_matches") == 1 &&
                Num(reopened.References("Other",0,10),"total_matches")==1,"same-hash content repair restores missing reverse edges in warm/cold lookup");
            // Old parser content can be upgraded from the source snapshot without a TIA call.
            string hash = store.Load().objects[0].content_hash, contentPath = Path.Combine(store.Root, "content", hash + ".json");
            var old = ContentIndexer.Parse(second); old.parser = "structure-v1"; old.references.Clear();
            File.WriteAllText(contentPath, IndexJson.Serializer().Serialize(old)); File.WriteAllText(Path.Combine(store.Root, "query-cache.json"), "invalid cache");
            reopened = new ProjectIndexStore(Path.Combine(root, "test.ap17"), "V17");
            Check(Num(reopened.References("Other", 0, 10), "total_matches") == 1, "local source upgrades old parser and corrupt lookup cache");
            store.BuildCatalog(w => new List<IndexEntry> { Entry("A", "stamp1") });
            store.Hydrate(store.Load().objects, e => second, 1, true);
            store.BuildCatalog(w => new List<IndexEntry> { Entry("A", "stamp1") });
            Check(Num(store.Status(), "ready") == 1, "matching version timestamp reuses snapshot");
            store.BuildCatalog(w => new List<IndexEntry> { Entry("A", "stamp2") });
            Check(Num(store.Status(), "ready") == 0, "changed version timestamp invalidates snapshot");
            store.BuildCatalog(w => new List<IndexEntry> { Entry("A"), Entry("B") });
            var batch = store.Hydrate(store.Load().objects, e => Xml(e.name, ""), 1, false);
            Check(Num(batch, "updated") == 1 && Convert.ToString(Map(batch)["stop_reason"]) == "batch_limit", "bounded build checkpoints");
            Check(Num(store.Hydrate(store.Load().objects, e => Xml(e.name, ""), 1, false), "updated") == 1, "next batch resumes");
            Func<string, List<IndexEntry>> pair = stamp => new List<IndexEntry> { Entry("A", stamp), Entry("B", "fixed") };
            store.BuildCatalog(w => pair("first"));
            store.Hydrate(store.Load().objects, e => Xml(e.name, ""), 10, false);
            store.BuildCatalog(w => pair("first"));
            Check(Num(store.Hydrate(store.Load().objects, e => { throw new Exception("unexpected export"); }, 10, false), "reused") == 2, "unchanged stamped blocks require zero exports");
            store.BuildCatalog(w => pair("changed"));
            var exported = new List<string>();
            var changedBatch = store.Hydrate(store.Load().objects, e => { exported.Add(e.name); return Xml(e.name, ""); }, 10, false);
            Check(Num(Map(changedBatch)["read_reasons"], "stamp_changed") == 1, "read reason counts changed stamp");
            Check(exported.SequenceEqual(new[] { "A" }), "one changed stamp exports exactly one block");
            store.BuildCatalog(w => pair("changed"), true, false, true, "hmi.");
            Check(Num(store.Status(), "ready") == 2, "scoped forced build preserves matching out-of-scope blocks");
            store.BuildCatalog(w => pair("changed"), true, false, true, "plc.");
            Check(Num(store.Status(), "ready") == 0 && Num(store.DashboardSummary(), "blocks_count") == 2, "forced rebuild rereads all eligible blocks; dashboard counts canonical kinds");
            string interruptedPath = Path.Combine(root, "interrupted.ap17");
            var damaged = new ProjectIndexStore(interruptedPath, "V17");
            damaged.BuildCatalog(w => new List<IndexEntry> { Entry("First","1"), Entry("Second","1") });
            using (var child = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
                Assembly.GetExecutingAssembly().Location, "--interrupt-index \"" + interruptedPath + "\"") { UseShellExecute=false, CreateNoWindow=true }))
            {
                Check(child.WaitForExit(15000) && child.ExitCode == 71, "isolated worker stopped during second read");
            }
            Check(Num(damaged.Status(), "ready") == 1, "first checkpoint survives abrupt worker exit");
            var toRead = new List<string>();
            damaged.Hydrate(damaged.Load().objects, e => {toRead.Add(e.name); return Xml(e.name,"");}, 2, false);
            Check(toRead.SequenceEqual(new[]{"Second"}), "successfully resumed from disk");
            var firstEntry = damaged.Load().objects.First(); string dataPath = Path.Combine(damaged.Root,"content",firstEntry.content_hash+".json");
            string sourcePath = Path.Combine(damaged.Root,"source",firstEntry.content_hash+".xml");
            File.WriteAllText(dataPath, "broken");
            Check(new ProjectIndexStore(interruptedPath,"V17").Content(firstEntry).hash == firstEntry.content_hash, "corrupt derived JSON rebuilt from verified source");
            File.WriteAllText(dataPath, "null"); File.WriteAllText(sourcePath, Xml("Wrong",""));
            bool ioRefused=false;try {damaged.IoSource(firstEntry);}catch(IOException){ioRefused=true;}
            Check(ioRefused,"I/O snapshot and recovery readers verify archived source identity");
            bool refused = false; try {new ProjectIndexStore(interruptedPath,"V17").Content(firstEntry);} catch (IOException) {refused=true;}
            Check(refused && File.ReadAllText(dataPath)=="null", "corrupt source never published as current evidence");
            damaged.Hydrate(new[]{firstEntry},e=>Xml(e.name,""),1,true);
            Check(File.ReadAllText(sourcePath)==Xml("First",""),"confirmed live read repairs damaged source even with unchanged content hash");
            File.WriteAllText(Path.Combine(damaged.Root,"dirty.json"), "{");
            Check(Num(damaged.Status(),"ready")==0,"damaged invalidation marker makes all entries stale");
            damaged.Hydrate(damaged.Load().objects,e=>Xml(e.name,""),2,false);
            var sameGeneration = damaged.Hydrate(new[]{firstEntry}, e=>{
                var other=new ProjectIndexStore(interruptedPath,"V17");
                other.BuildCatalog(w=>new List<IndexEntry>{Entry("First","1"),Entry("Second","1")},false,true);
                return Xml(e.name,"");
            },1,true);
            Check(Num(sameGeneration,"conflicts")==1,"catalog reconciliation during export requires revalidation");
            damaged.BuildCatalog(w=>new List<IndexEntry>{Entry("Fresh")});
            bool failedPublish=false;
            using(File.Open(Path.Combine(damaged.Root,"catalog.json"),FileMode.Open,FileAccess.Read,FileShare.Read))
                try { damaged.Hydrate(damaged.Load().objects,e=>Xml(e.name,""),1,true); } catch(IOException){failedPublish=true;}
            Check(failedPublish && Num(damaged.Status(),"ready")==0,"uncommitted rows discarded after failed atomic replacement");
            for(int i=0;i<145;i++)damaged.Hydrate(damaged.Load().objects,e=>Xml(e.name,Unit("<Note>"+i+"</Note>")),1,true);
            var cache=(System.Collections.IDictionary)typeof(ProjectIndexStore).GetField("memory",BindingFlags.NonPublic|BindingFlags.Instance).GetValue(damaged);
            Check(cache.Count<=128,"long-lived store bounds parsed content generations");
            var deps = new ProjectIndexStore(Path.Combine(root,"units.ap17"),"V17");
            deps.BuildCatalog(w=>new List<IndexEntry>{
                IndexEntry.Create("plc.block","PLC","","CallerOnly","LAD","1","U1","NS"),
                IndexEntry.Create("plc.block","PLC","","SharedCallee","LAD","2","U1","NS"),
                IndexEntry.Create("plc.block","PLC","","SharedCallee","LAD","3","U2","NS"),
                IndexEntry.Create("plc.block","PLC","Sub","SharedCallee","LAD","4","U1","Other")});
            deps.Hydrate(deps.Load().objects,e=>Xml(e.name,e.name=="CallerOnly"?Unit("<CallInfo Name='SharedCallee' BlockType='FC'/>"):""),4,false);
            var related=(object[])Map(deps.Context("CallerOnly",4,2))["objects"];
            Check(related.Length==2,"dependency candidates confined to matching PLC, Software Unit and namespace");
            string depPath=Path.Combine(root,"deps.ap17");
            var changing = new ProjectIndexStore(depPath,"V17");
            Func<string,string,List<IndexEntry>> graphRows=(callee,typeStamp)=>new List<IndexEntry>{
                Entry("StateCaller","fixed"),Entry(callee,"same"),
                IndexEntry.Create("plc.type","PLC","","MyType","UDT",sourceStamp:typeStamp)};
            Func<IndexEntry,string> readDependency=e=> e.name=="StateCaller" ?
                Xml(e.name,Unit("<CallInfo Name='OriginalTarget' BlockType='FC'/>")).Replace("</Name></AttributeList>",
                    "</Name><Interface><Sections><Section Name='Temp'><Member Name='v' Datatype='&quot;MyType&quot;'/></Section></Sections></Interface></AttributeList>") : Xml(e.name,"");
            changing.BuildCatalog(w=>graphRows("OriginalTarget","1"));
            changing.Hydrate(changing.Load().objects,readDependency,4,false);
            var good=CallerDependencies(changing);
            Check(Num(good,"checked_count")==2 && Num(good,"unresolved_or_pending")==0,"resolved call and type evidence");
            var external = new ProjectIndexStore(depPath,"V17");
            external.MarkDirty(new[]{"OriginalTarget"},"external change");
            var marked=CallerDependencies(changing);
            Check(HasDependencyEvidence(marked,"OriginalTarget","stale") && Convert.ToString(marked["source_state"])=="ready",
                "cached caller plan rechecks current explicit dirty target without re-export");
            Check(changing.DashboardSearch("original","PLC.BLOCK").Single().state=="stale" &&
                changing.Load().objects.Single(e=>e.name=="OriginalTarget").state=="ready","query state does not mutate catalog");
            changing.BuildCatalog(w=>graphRows("Renamed","2"));
            var changedDeps=CallerDependencies(changing);
            Check(HasDependencyEvidence(changedDeps,"OriginalTarget","unresolved_in_scope") && HasDependencyEvidence(changedDeps,"MyType","stale"),
                "warmed context sees deleted name and modified type stamp");
            var reexports = new List<string>();
            changing.Hydrate(changing.Load().objects,e=>{reexports.Add(e.name);return readDependency(e);},4,false);
            var freshDeps=CallerDependencies(new ProjectIndexStore(depPath,"V17"));
            Check(!reexports.Contains("StateCaller") && Num(freshDeps,"unresolved_or_pending")==1 &&
                HasDependencyEvidence(freshDeps,"OriginalTarget","unresolved_in_scope"),"cold lookup uses repaired type with unresolved original call");
            string alternate=Path.Combine(root,"copy","deps.ap17");
            var copied=new ProjectIndexStore(alternate,"V17");Directory.CreateDirectory(copied.Root);
            string copyCatalog=Path.Combine(copied.Root,"catalog.json");File.Copy(Path.Combine(changing.Root,"catalog.json"),copyCatalog);
            bool wrongPath=false;try{copied.Load();}catch(InvalidOperationException){wrongPath=true;}
            Check(wrongPath,"copied same-name project/catalog rejected on read");
            copied.BuildCatalog(w=>graphRows("Renamed","2"));
            Check(Num(copied.Status(),"ready")==0 && copied.Load().objects.All(e=>e.content_hash==""),
                "fresh catalog in a copied workspace does not inherit old records");
            var legacy=IndexJson.Serializer().Deserialize<IndexCatalog>(File.ReadAllText(Path.Combine(changing.Root,"catalog.json")));
            legacy.project_path_hash=null;
            File.WriteAllText(Path.Combine(changing.Root,"catalog.json"),IndexJson.Serializer().Serialize(legacy));
            var migrating=new ProjectIndexStore(depPath,"V17");
            Check(Convert.ToString(Map(migrating.Status())["path_binding"])=="legacy_unverified","old schema stays readable with identity evidence");
            migrating.BuildCatalog(w=>graphRows("Renamed","2"));
            Check(Num(migrating.Status(),"ready")==0 && Convert.ToString(Map(migrating.Status())["path_binding"])=="matched",
                "legacy stamps alone cannot prove cache reuse across workspaces");
            store.BuildCatalog(w => new List<IndexEntry> { Entry("Moved") }, false, true);
            Check(Num(store.References("Other", 0, 10), "total_matches") == 0, "removed identities disappear from reverse index");
            // Initialize the worker's pending refresh queue. No server loop or TIA session is started.
            var stdout = Console.Out;
            using (var server = new McpServer(Path.Combine(root,"test-config.json"),true))
            {
            Console.SetOut(stdout);
            var mark=typeof(McpServer).GetMethod("InvalidateIndexBeforeMutation",BindingFlags.Instance|BindingFlags.NonPublic);
            var due=typeof(McpServer).GetMethod("NeedsCheck",BindingFlags.Static|BindingFlags.NonPublic);
            if(due!=null)
            {
                var policy=new IndexMaintenanceSettings();
                Func<long,long,bool,bool> eligible=(idle,elapsed,pending)=>
                    (bool)due.Invoke(null,new object[]{policy,idle,elapsed,pending});
                Check(!eligible(4999,60000,true) && eligible(5000,0,true),"coalesced checks wait for five idle seconds");
                Check(!eligible(29000,60000,false) && !eligible(60000,29999,false) && eligible(30000,30000,false),
                    "catalog timer only fires after both interval and foreground quiet period");
                policy.enabled=false;
                Check(!eligible(90000,90000,true),"disabling automation suppresses background reads");
                var dry=new Dictionary<string,object>{{"project_path",interruptedPath},{"dry_run",true},{"confirm",true}};
                using(damaged.Lock()) mark.Invoke(server,new object[]{"tia_import_local_files",dry});
                Check(!eligible(0,90000,true),"foreground wins over stale schedule");
            }
            var argsForCompile=new Dictionary<string,object>{{"project_path",interruptedPath}};
            bool refusedLockedIndex=false;
            using(damaged.Lock())try {mark.Invoke(server,new object[]{"tia_compile_plc",argsForCompile});}
                catch(TargetInvocationException ex){refusedLockedIndex=ex.InnerException is InvalidOperationException;}
            Check(refusedLockedIndex,"write preflight fails before engineering when invalidation cannot be persisted");
            var downloadArgs = new Dictionary<string,object>(argsForCompile) { {"confirm", true}, {"dry_run", true} };
            using(damaged.Lock()) mark.Invoke(server,new object[]{"tia_simulation_download",downloadArgs});
            downloadArgs["dry_run"] = false;
            bool downloadStopped = false;
            using(damaged.Lock()) try { mark.Invoke(server,new object[]{"tia_simulation_download",downloadArgs}); }
                catch(TargetInvocationException ex){ downloadStopped = ex.InnerException is InvalidOperationException; }
            Check(downloadStopped,"simulation apply must persist cache invalidation before compiling; dry-run performs no write");
            mark.Invoke(server,new object[]{"tia_compile_plc",argsForCompile});
            Check(Num(damaged.Status(),"ready")==0,"compile without confirm also invalidates cache");
            typeof(McpServer).GetField("projectIndex", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(server, store);
            typeof(McpServer).GetField("indexedProjectPath", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(server, Path.Combine(root, "test.ap17"));
            var request = new Dictionary<string, object> { { "block_name", "Moved" }, { "use_index", false } };
            typeof(McpServer).GetMethod("PrepareIndexContext", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(server,
                new object[] { "tia_read_block", request, new AppConfig { ProjectPath = Path.Combine(root, "test.ap17"), TiaPortalVersion = "V17" } });
            var payload = new Dictionary<string, object>();
            var response = new Dictionary<string, object> { { "structuredContent", payload } };
            typeof(McpServer).GetMethod("AttachIndexHint", BindingFlags.Instance | BindingFlags.NonPublic).Invoke(server, new object[] { "tia_read_block", request, response });
            Check(payload.ContainsKey("index_context"), "direct reader receives index evidence without client cooperation");
            var audit = Map(((Dictionary<string, object>)response["_meta"])["project_index"]);
            Check(Convert.ToBoolean(audit["index_used"]) && Convert.ToString(audit["lookup_phase"]) == "before_live_operation", "server audit proves lookup before live read");
            }

            string ladder = "<FlgNet><Parts><Access UId='1' Scope='GlobalVariable'><Symbol><Component Name='DB'/><Component Name='lamp.Q50.0'/></Symbol></Access><Access UId='2' Scope='Address'><Address Area='Q' Type='Bit' BitOffset='400'/></Access><Part UId='3' Name='Contact'/><Part UId='4' Name='Coil'/></Parts><Wires><Wire><IdentCon UId='1'/><NameCon UId='3' Name='operand'/></Wire><Wire><IdentCon UId='2'/><NameCon UId='4' Name='operand'/></Wire><Wire><Powerrail/><NameCon UId='3' Name='in'/></Wire><Wire><NameCon UId='3' Name='out'/><NameCon UId='4' Name='in'/></Wire></Wires></FlgNet>";
            var c = ContentIndexer.Parse(Xml("Map", Unit(ladder)));
            var ioIndex = new ProjectIndexStore(Path.Combine(root,"bindings.ap17"),"V17");
            ioIndex.BuildCatalog(w=>new List<IndexEntry>{Entry("LadderMap","stable"),IndexEntry.Create("plc.tags","PLC","","Tags")});
            string connector=ladder.Replace("<Component Name='DB'/><Component Name='lamp.Q50.0'/>","<Component Name='ValveInput'/>");
            Func<string,string> tagXml=addr=>Xml("Tags","<SW.Tags.PlcTag><AttributeList><Name>ValveInput</Name><LogicalAddress>"+
                addr+"</LogicalAddress></AttributeList></SW.Tags.PlcTag>").Replace("SW.Blocks.FC","SW.Tags.PlcTagTable");
            ioIndex.Hydrate(ioIndex.Load().objects,e=>e.kind=="plc.tags"?tagXml("%I1.1"):Xml(e.name,Unit(connector)),2,false);
            Func<Dictionary<string,object>> binding=()=>{
                var objects=(object[])Map(ioIndex.Context("LadderMap",2,4))["objects"];
                var row=objects.Cast<Dictionary<string,object>>().Single(o=>Convert.ToString(Map(o["identity"])["name"])=="LadderMap");
                var mapping=Map(((object[])row["io_mappings"])[0]);return Map(((object[])mapping["source_addresses"])[0]);};
            Check((string)binding()["address"]=="%I1.1","symbolic wire resolves through tag declaration");
            ioIndex.MarkDirty(new[]{"Tags"},"address moved");
            Check((string)binding()["table_state"]=="stale","warm context identifies stale address declaration");
            ioIndex.Hydrate(ioIndex.Load().objects.Where(e=>e.kind=="plc.tags"),e=>tagXml("%I2.2"),1,false);
            Check((string)binding()["address"]=="%I2.2" && (string)binding()["table_state"]=="ready","warm caller binds new tag address without re-export");
            Check(c.references.Any(r => r.relation == "reads" && r.target == "DB.\"lamp.Q50.0\""), "native contact read with literal dot");
            Check(c.references.Any(r => r.relation == "writes" && r.target == "%Q50.0"), "native coil absolute write");
            Check(c.facts.Any(f => f.kind == "direct_mapping" && f.text.Contains("%Q50.0")), "verified direct LAD mapping");
            c = ContentIndexer.Parse(Xml("Map", Unit(ladder.Replace("Name='Contact'/>", "Name='Contact'><Negated Name='operand'/></Part>"))));
            Check(!c.facts.Any(f => f.kind == "direct_mapping"), "negated logic is not reported as direct mapping");
            c = ContentIndexer.Parse(first);
            Check(c.facts.Any(f => f.kind == "call_order" && f.text.Contains("network=1 source_order=1")), "network and call order evidence");
            string scl = "<StructuredText><Access Scope='GlobalVariable'><Symbol><Component Name='DB'/><Component Name='value'/></Symbol></Access><Blank/><Token Text=':='/><Blank/><Access Scope='LiteralConstant'><Constant><ConstantValue>42</ConstantValue></Constant></Access><Token Text=';'/></StructuredText>";
            c = ContentIndexer.Parse(Xml("Text", Unit(scl)));
            Check(c.facts.Any(f => f.kind == "source_excerpt" && f.text.Contains("DB.value := 42;")), "source reconstruction includes Access and tokens");
            c = ContentIndexer.Parse(ContentIndexer.WrapSource("Text", "V17", "\"DB\".value := \"DB\".\"literal.dot\";"));
            Check(c.references.Any(r => r.target == "DB.value"), "text source normalizes optional identifier quotes");
            Check(c.references.Any(r => r.target == "DB.\"literal.dot\""), "text source preserves literal member dot quotes");
            c = ContentIndexer.Parse(ContentIndexer.WrapSource("UDT", "V17", "TYPE \"UDT\" STRUCT a : Bool; END_STRUCT; END_TYPE"));
            Check(c.object_name == "UDT" && c.source_version == "V17" && c.facts.Any(f => f.kind == "source_excerpt"), "text and UDT readback capture");
            c = ContentIndexer.Parse(Xml("AWL", Unit("<StatementList><StlStatement><StlToken Text='T'/><Access Scope='Address'><Address Area='DB' Type='Byte' BlockNumber='1' BitOffset='8'/></Access></StlStatement></StatementList>")));
            Check(c.references.Any(r => r.relation == "writes" && r.target == "DB1.DBB1"), "STL known instruction direction");
            Check(c.facts.Any(f => f.kind == "source_excerpt" && f.text.Contains("T DB1.DBB1")), "STL reconstruction");
            if (args.Length > 0)
            {
                c = ContentIndexer.Parse(File.ReadAllText(args[0]));
                Check(c.facts.Count(f => f.kind == "direct_mapping") == 32, "live fixture has 32 direct output mappings");
                Check(c.references.Any(r => r.relation == "writes" && r.target == "OP275_Q_53_7"), "live fixture output tag write evidence");
            }
            Console.WriteLine("PASS: " + checks + " indexing checks (reconcile, freshness, concurrency, resume, caches, semantics)."); return 0;
        }
        catch (Exception ex) { Console.Error.WriteLine(ex); return 1; }
        finally { Directory.Delete(root, true); }
    }
}
