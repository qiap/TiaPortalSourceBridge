using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Online;
using Dict=System.Collections.Generic.Dictionary<string,object>;

internal static class OnlineAnalysisChecks
{
    static int count;
    static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);count++;}
    static void Reject(Action action,string reason)
    {
        try{action();}catch(ArgumentException){count++;return;}catch(InvalidOperationException){count++;return;}
        throw new Exception(reason);
    }
    const BindingFlags Hidden=BindingFlags.NonPublic|BindingFlags.Instance;
    static FieldInfo Field(object target,string field){return target.GetType().GetField(field,Hidden);}
    static Dict Invoke(McpServer server,string method,params object[] args)
    {
        try{return (Dict)server.GetType().GetMethod(method,Hidden).Invoke(server,args);}
        catch(TargetInvocationException ex){throw ex.InnerException;}
    }
    static Dict Data(Dict result){return (Dict)result["structuredContent"];}
    static string Xml(string version)
    {
        return "<Document><Engineering version='"+version+"'/><SW.Blocks.FB ID='0'><AttributeList><Name>Example</Name><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList><ObjectList><SW.Blocks.CompileUnit ID='1'><AttributeList><NetworkSource><FlgNet><Parts><Part UId='1' Name='Coil'/></Parts><Wires><Wire UId='2'><Powerrail/><NameCon UId='1' Name='in'/></Wire></Wires></FlgNet></NetworkSource><ProgrammingLanguage>LAD</ProgrammingLanguage></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB></Document>";
    }

    // In-memory replies only. Fail immediately if any test calls a writing function.
    sealed class Reader : IPduTransport
    {
        internal readonly List<int> Areas=new List<int>();
        internal bool DenyMarker;
        public byte[] Exchange(byte[] request)
        {
            byte[] data;
            if(request[10]==0xF0){data=new byte[20];data[7]=8;data[12]=0xF0;data[18]=1;data[19]=0xE0;}
            else
            {
                Check(request[10]==4,"unexpected write");
                int area=request[20],db=S7Connection.Get16(request,18),length=S7Connection.Get16(request,16);
                Check(area==0x84?db==1:db==0,"DB number escaped its address space");
                Areas.Add(area);
                data=new byte[18+length]; data[7]=2;data[9]=(byte)(4+length);data[12]=4;data[13]=1;
                data[14]=(byte)(DenyMarker && area==0x83?5:255);data[15]=4;data[17]=(byte)(8*length);
                for(int i=0;i<length;i++)data[18+i]=(byte)(i==0?0x12:0x37);
            }
            data[0]=0x32;data[1]=3;data[4]=request[4];data[5]=request[5];return data;
        }
        public void Dispose(){}
    }

    static void CheckProject(string root,string version)
    {
        var cfg=Path.Combine(root,"test.json");
        File.WriteAllText(cfg,"{}");
        var project=Path.Combine(root,"Demo.ap"+version.Substring(1));File.WriteAllText(project,"");
        var store=new ProjectIndexStore(project,version);
        var unit=version=="V21"?"UnitA":"";
        store.BuildCatalog(w=>new List<IndexEntry>{
            IndexEntry.Create("plc.block","PLC","G","Example","LAD","1",unit),
            IndexEntry.Create("plc.block","PLC","G","Other","SCL","2",unit),
            IndexEntry.Create("plc.block","PLC_OTHER","G","Example","LAD"),
            IndexEntry.Create("plc.type","PLC","G","Struct1","UDT"),
            IndexEntry.Create("plc.tags","PLC","","Tags"),
            IndexEntry.Create("hardware","hardware","","Rack")});
        var offline=new HashSet<string>{"PLC"};
        var pending=new HashSet<string>();
        var retry=new Dictionary<string,DateTime>();
        Func<IndexEntry[]> warm=()=>McpServer.WarmCandidates(store,offline,pending,retry,DateTime.UtcNow);
        Check(warm().Length==4,"catalog-only PLC sources not selected");
        offline.Clear();Check(warm().Length==0,"online PLC exported");offline.Add("PLC");
        var first=warm()[0];
        retry[first.id]=DateTime.UtcNow.AddMinutes(1);
        Check(warm().Length==3,"retry backoff");retry.Clear();
        var capture=store.PrepareCapture("PLC",unit,"G","Example");
        Check(capture(Xml(version=="V17"?"V21":"V17"),"")=="identity_mismatch","wrong version");
        Check(capture(Xml(version).Replace(">Example<",">Other<"),"")=="identity_mismatch","wrong object");
        store.MarkDirty(new[]{"Other"},"conflict");
        Check(capture(Xml(version),"")=="conflict","dirty marker changed mid-read");
        Check(store.PrepareCapture("PLC",unit,"G","Example")(Xml(version),"")=="saved","foreground capture");
        Check(warm().Length==3,"already cached source selected again");
        store.SaveSettings(new IndexMaintenanceSettings{enabled=false});
        Check(store.PrepareCapture("PLC",unit,"G","Example")==null,"disabled cache");
        store.SaveSettings(new IndexMaintenanceSettings());
        var result=IndexJson.Map(store.Hydrate(new[]{first},e=>{throw new TiaPortalSourceBridge.Openness.OnlineExportBlocked();},1,true));
        Check((int)result["online_skipped"]==1 && (int)result["failed"]==0,"online skip must keep existing source");
        store.MarkDirty(new[]{"Example"},"test");
        var output=Console.Out;
        using(var server=new McpServer(cfg,true))
        {
            Console.SetOut(output);
            var args=new Dict{{"block_name","Example"},{"group_path","G"},{"unit_name",unit},{"project_path",project},{"plc_name","PLC"}};
            var cache=Data(Invoke(server,"OnlineBlocks","tia_read_block",args,store,"PLC"));
            Check((bool)cache["ok"] && !(bool)cache["write_baseline"] && (string)cache["freshness"]=="known_stale","auto fallback provenance");
            Check((string)cache["engineering_state"]=="Online" && (string)cache["source_kind"]=="index_cache","cache hidden");
            args["read_mode"]="live";
            Check(!(bool)Data(Invoke(server,"OnlineBlocks","tia_read_block",args,store,"PLC"))["ok"],"strict live used snapshot");
            args["read_mode"]="auto";args["block_name"]="Other";
            Check((string)Data(Invoke(server,"OnlineBlocks","tia_read_block",args,store,"PLC"))["code"]=="CACHE_SOURCE_UNAVAILABLE","missing not explicit");
            Check(!(bool)Data(Invoke(server,"OnlineBlocks","tia_read_block",args,store,"PLC_OTHER"))["ok"],"cross PLC read");

            var online=(OnlineTools)Field(server,"_online").GetValue(server);
            string absent=Path.Combine(root,"absent.json");
            var raw=new Dict{{"ip","127.0.0.1"},{"transport","s7tcp"}};
            Check(online.ReadProfile(raw,absent).Tags.Length==0,"no absolute read without profile");
            raw["profile_path"]=absent;
            Reject(()=>online.ReadProfile(raw,absent),"missing explicit profile bypassed");
            raw.Remove("profile_path"); raw["enable_simulation_writes"]=true;
            Reject(()=>online.ReadProfile(raw,absent),"missing writable profile bypassed");
            Reject(()=>online.ReadProfile(new Dict(),absent),"implicit target");
            var transport=new Reader();
            var connection=new S7Connection(transport);
            Field(online,"connection").SetValue(online,connection);
            Field(online,"profile").SetValue(online,new OnlineProfile{Tags=new OnlineTag[0]});
            Field(online,"sessionId").SetValue(online,"sample");
            Field(online,"ip").SetValue(online,"127.0.0.1");
            args["block_names"]=new[]{"Example"};
            args["names"]=new[]{"%IW44","I45.1","%Q44.1","MW44","DB1.DBW44"};
            args["session_id"]="wrong";
            args["expected_target"]="127.0.0.1";
            Reject(()=>Invoke(server,"DiagnoseOnline",args),"wrong session sampled");
            args["session_id"]="sample";args["expected_target"]="127.0.0.2";
            Reject(()=>Invoke(server,"DiagnoseOnline",args),"wrong endpoint sampled");
            args["expected_target"]="127.0.0.1";Field(online,"writesEnabled").SetValue(online,true);
            Reject(()=>Invoke(server,"DiagnoseOnline",args),"writable session accepted");
            Field(online,"writesEnabled").SetValue(online,false);
            Reject(()=>connection.WriteBool(PlcAddress.ParseRead("Q0.1",null),true),"I/O write escaped");
            Reject(()=>OnlineTools.ValidateProfile(new OnlineProfile{Tags=new[]{new OnlineTag{Name="bad",Address="M4.0",Type="Bool",TestWritable=true}}}),"writable flag on marker");
            Check(transport.Areas.Count==0,"invalid input issued request");
            var d=Data(Invoke(server,"DiagnoseOnline",args));
            var sample=(Dict)d["sample"];
            var values=(Dict)sample["values"];
            Check(!(bool)d["source_verified_against_cpu"] && (bool)d["source_available"] && !(bool)d["write_baseline"],"diagnostic evidence");
            Check(transport.Areas.SequenceEqual(new[]{129,130,131,132}),"address spaces coalesced");
            var word=(Dict)values["%IW44"];
            Check((string)word["hex"]=="16#1237" && ((int[])word["bits_lsb_first"])[1]==1 && (bool)((Dict)values["I45.1"])["value"],"big-endian word / bit");
            Check(!(bool)sample["atomic_across_groups"] && (string)sample["session_id"]=="sample","snapshot scope");
            transport.DenyMarker=true;
            args["block_names"]=new[]{"Other"};
            var partial=Invoke(server,"DiagnoseOnline",args);
            var partialValues=(Dict)((Dict)Data(partial)["sample"])["values"];
            Check((bool)partial["isError"] && !(bool)Data(partial)["source_available"],"missing source hidden");
            Check(((Dict)partialValues["MW44"])["value"]==null && (string)((Dict)partialValues["DB1.DBW44"])["quality"]=="good","partial read discarded valid points");
            Check(connection.IsOpen,"rejected point closed session");
        }
        foreach(var a in new[]{"I0.8","QB4.0","MB2097152","MW2097151","I0","PIW22","%QW-1","DB1.DBX0.9","%IM0.1"})
            Reject(()=>PlcAddress.ParseRead(a,null),"bad address accepted: "+a);
        Reject(()=>PlcAddress.ParseRead("QB4","Real"),"wrong width accepted");
        Reject(()=>PlcAddress.Parse("Q4.1",null),"write parser accepts process image");
    }

    public static int Main(string[] argv)
    {
        var dir=Directory.CreateDirectory(Path.Combine(Path.GetTempPath(),"bridge-read-"+Guid.NewGuid().ToString("N")));
        try {CheckProject(dir.FullName,argv[0]);Console.WriteLine("PASS: "+argv[0]+" "+count+" cache and read-only diagnostic checks, mock transport only.");return 0;}
        catch(Exception ex){Console.Error.WriteLine(ex);return 1;}
        finally {dir.Delete(true);}
    }
}
