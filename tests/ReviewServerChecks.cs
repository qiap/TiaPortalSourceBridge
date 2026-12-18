using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Text;
using System.Threading;
using TiaPortalSourceBridge.Web;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Indexing;

internal static class ReviewServerChecks
{
    static int count;static BindingFlags flags=BindingFlags.NonPublic|BindingFlags.Instance;
    static void Check(bool b,string m){if(!b)throw new Exception(m);count++;}
    static object Field(object o,string n){return o.GetType().GetField(n,flags).GetValue(o);}
    static Dictionary<string,object> D(params object[] args){var d=new Dictionary<string,object>();for(int i=0;i<args.Length;i+=2)d.Add((string)args[i],args[i+1]);return d;}
    static string Text(Dictionary<string,object> d,string key){return CylinderWritePipeline.Text(d,key);}
    static Dictionary<string,object> Request(WebServer server,HttpListener listener,string url,string route,string method,object body,int code,string origin=null,string site=null)
    {
        Exception error=null;var thread=new Thread(()=>{try{typeof(WebServer).GetMethod("ProcessRequest",flags).Invoke(server,new[]{(object)listener.GetContext()});}catch(Exception ex){error=ex;}});thread.Start();
        var request=(HttpWebRequest)WebRequest.Create(url+route);request.Method=method;request.KeepAlive=false;request.Timeout=10000;
        if(origin!=null)request.Headers["Origin"]=origin;if(site!=null)request.Headers["Sec-Fetch-Site"]=site;
        if(body!=null){byte[] bytes=Encoding.UTF8.GetBytes(CylinderWritePipeline.Json().Serialize(body));request.ContentType="application/json";request.ContentLength=bytes.Length;using(var stream=request.GetRequestStream())stream.Write(bytes,0,bytes.Length);}
        HttpWebResponse response;try{response=(HttpWebResponse)request.GetResponse();}catch(WebException ex){response=(HttpWebResponse)ex.Response;if(response==null)throw;}
        string text;using(response)using(var reader=new StreamReader(response.GetResponseStream())){text=reader.ReadToEnd();Check((int)response.StatusCode==code,"expected "+code+" "+route+": "+text);Check(string.IsNullOrEmpty(response.Headers["Access-Control-Allow-Origin"]),"no wildcard CORS");}
        Check(thread.Join(5000)&&error==null,"handler completes");return text.StartsWith("{")?CylinderWritePipeline.Json().Deserialize<Dictionary<string,object>>(text):D("body",text);
    }
    static void Main(string[] args){try{Run(args);}catch(Exception ex){Console.Error.WriteLine(ex.GetType().Name+": "+ex.Message);Environment.ExitCode=1;}}
    static string FormQueryValue(string value)
    {
        // Mirrors URLSearchParams in the browser, including spaces and literal plus signs.
        return Uri.EscapeDataString(value).Replace("%20","+");
    }
    static void CheckProgrammingPreferences(HttpListener listener,WebServer server,string root,string url,ActionTarget signer)
    {
        const string api="/api/io/programming-preferences";
        string folder=Directory.CreateDirectory(Path.Combine(root,"气密 + 装配")).FullName;
        string project=Path.Combine(folder,"测试工程+275.ap17");
        File.WriteAllText(project,"offline preference fixture");
        string plc="",token="";
        for(int i=0;i<512&&!token.Contains("+");i++)
        {
            plc="装配 + 测试 / 控制器+"+i;
            token=signer.Sign(project,plc);
        }
        Check(token.Contains("+"),"fixture contains a signed target token with a literal plus");
        var graph=IndexEntry.Create("plc.block",plc,"自动流程","自动流程","");
        var scl=IndexEntry.Create("plc.block","另一台 PLC","","工位检查","");
        graph.language="GRAPH";scl.language="SCL";
        new ProjectIndexStore(project,"V17").BuildCatalog(w=>new List<IndexEntry>{graph,scl});
        string route=api+"?project_path="+FormQueryValue(project)+"&plc_name="+FormQueryValue(plc)+"&target_token="+FormQueryValue(token);
        var response=Request(server,listener,url,route,"GET",null,200);
        var choices=((IEnumerable)response["choices"]).Cast<Dictionary<string,object>>();
        Check(Text(response,"version")=="V17" && choices.Any(c=>Text(c,"id")=="GRAPH"&&Equals(c["in_project"],true))
            && !choices.Any(c=>Text(c,"id")=="SCL"&&Equals(c["in_project"],true)),"UTF-8 target query selects the exact PLC's indexed languages");
        var defaults=(Dictionary<string,object>)response["preferences"];
        Check(Text(defaults,"language")=="project","new local configuration follows the selected project");
        Request(server,listener,url,route.Replace(FormQueryValue(token),FormQueryValue(token).Replace("%2B","+")),"GET",null,409);
        Request(server,listener,url,route,"GET",null,403,"http://unrelated.invalid");
        var write=D("language","S7-GRAPH","placement","fb_ob","revision",Text(defaults,"revision"));
        Request(server,listener,url,api,"POST",write,200,url);
        Request(server,listener,url,api,"POST",write,409,url);
        var saved=(Dictionary<string,object>)Request(server,listener,url,route,"GET",null,200)["preferences"];
        Check(Text(saved,"language")=="GRAPH"&&Text(saved,"placement")=="fb_ob"&&Text(saved,"revision").Length==32,
            "same-origin save and reread through a Unicode URL preserve canonical preferences");
        Check(File.ReadAllText(project)=="offline preference fixture","programming preferences did not modify fixture project bytes");
    }
    static void CheckGraphTest(HttpListener listener, WebServer server, string root, string url, Dictionary<string,object> target, string xml)
    {
        var entry=IndexEntry.Create("plc.block","PLC","Station/Sequence","GraphTemplate","");
        entry.language="GRAPH";entry.state="ready";entry.content_hash=IndexJson.Hash(xml);entry.id=SourceReview.Identity(entry);
        string id=Guid.NewGuid().ToString("N"),folder=Path.Combine(root,"source-reviews",id);
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder,entry.id+".xml"),xml);
        var entries=new List<IndexEntry>{entry};
        foreach(string unit in new[]{"","AnotherUnit"}) {
            string dbName=unit==""?"DB_自动流程":"OtherInstance";
            var db=IndexEntry.Create("plc.block","PLC","Station/Instances",dbName,"");
            db.unit_name=unit;db.language="DB";db.state="ready";db.id=SourceReview.Identity(db);
            string dbXml="<Document><Engineering version='V17'/><SW.Blocks.InstanceDB ID='0'><AttributeList>"
                +"<Name>"+dbName+"</Name><InstanceOfName>GraphTemplate</InstanceOfName><InstanceOfType>FB</InstanceOfType>"
                +"<ProgrammingLanguage>DB</ProgrammingLanguage></AttributeList></SW.Blocks.InstanceDB></Document>";
            db.content_hash=IndexJson.Hash(dbXml);File.WriteAllText(Path.Combine(folder,db.id+".xml"),dbXml);entries.Add(db);
        }
        var archive=new SourceArchive { schema=1,id=id,project_path=Text(target,"project_path"),plc_name="PLC",version="V17",warnings=new List<string>(),entries=entries };
        File.WriteAllText(Path.Combine(folder,"manifest.json"),IndexJson.Serializer().Serialize(archive));
        const string api="/api/io/graph-test/";
        var args=new Dictionary<string,object>(target){{"id",id},{"object_id",entry.id},{"sequence",0}};
        Request(server,listener,url,api+"load","GET",null,405);
        Request(server,listener,url,api+"load","POST",args,403,"http://other.invalid");
        var invalid=new Dictionary<string,object>(args); invalid["plc_name"]="Other";
        Request(server,listener,url,api+"load","POST",invalid,409);
        var loaded=Request(server,listener,url,api+"load","POST",args,200);
        Check(Equals(loaded["saved"],false) && Equals(loaded["sequence_count"],1),"fresh V17 graph with sequence count");
        var plan=IndexJson.Serializer().ConvertToType<GraphTestPlan>(loaded["plan"]);
        Check(plan.active_tag=="DB_自动流程.S_NO" && plan.active_type=="int","ordinary InstanceDB XML resolves the same-scope GRAPH FB S_NO and S_ACTIVE interface");
        plan.steps[0].notes="Test operator note"; plan.active_tag="Instance.S_NO";
        args["revision"]=loaded["revision"];args["plan"]=plan;
        var saved=Request(server,listener,url,api+"save","POST",args,200);
        Request(server,listener,url,api+"save","POST",args,409);
        Check(Text(saved,"revision").Length==32,"revision generated");
        var reopened=Request(server,listener,url,api+"load","POST",args,200);
        var savedPlan=IndexJson.Serializer().ConvertToType<GraphTestPlan>(reopened["plan"]);
        Check(Equals(reopened["saved"],true) && savedPlan.steps[0].notes=="Test operator note","persisted GRAPH note");
        Check(savedPlan.active_tag=="Instance.S_NO","reloading retains the user binding instead of overwriting it with the instance suggestion");
        args["revision"]=saved["revision"];args["target"]=plan.steps[0].number;args["confirm"]=false;
        Request(server,listener,url,api+"run","POST",args,409);
        args["confirm"]=true;args["revision"]="stale";
        Request(server,listener,url,api+"run","POST",args,409);
        args["revision"]=saved["revision"];plan.steps[0].name="Different topology";
        Request(server,listener,url,api+"save","POST",args,409);
        File.AppendAllText(Path.Combine(folder,entry.id+".xml")," ");
        Request(server,listener,url,api+"load","POST",args,409);
    }
    static void RejectReview(Action action,string message)
    {
        bool denied=false;
        try{action();}catch(InvalidOperationException){denied=true;}
        Check(denied,message);
    }
    static void CheckChangeReview(HttpListener listener,WebServer server,string root,string url,Dictionary<string,object> target)
    {
        string project=Text(target,"project_path"),folder=ChangeReview.Root(Path.Combine(root,"config.json"));
        const string api="/api/io/change-review/";
        Func<string,Dictionary<string,object>,int,Dictionary<string,object>> request=(op,payload,code)=>
            Request(server,listener,url,api+op,"POST",payload,code,url,"same-origin");
        var sample=request("sample",D(),200);
        string before=Text(sample,"before_xml"),after=Text(sample,"after_xml");
        var compare=request("lad",D("before_xml",before,"after_xml",after,"network",1),200);
        Check((int)compare["changed"]==2 && (int)compare["total"]==8,"LAD same-input comparison");
        request("lad",D("before_xml","<x/>"),409);
        string id=Guid.NewGuid().ToString("N"),signature=ChangeReview.Signature(before,after);
        const string tool="tia_import_local_files";
        var data=new[]{new ReviewSource{before=before,after=after,name="DemoRelay",group="/"}};
        Check(!ChangeReview.Required(folder,project,"PLC",false,null),"compatibility default");
        var plan=ChangeReview.Create(folder,id,project,"PLC",tool,signature,data,"fixture");
        Check((string)plan["state"]=="pending" && ChangeReview.Required(folder,project,"PLC",false,id),"pending cannot be bypassed by omission");
        var body=new Dictionary<string,object>(target){{"id",id},{"fingerprint",plan["fingerprint"]},{"index",0}};
        var policy=new Dictionary<string,object>(target){{"required",true},{"confirm",true}};
        Request(server,listener,url,api+"policy","POST",policy,403);
        request("policy",policy,200);
        Check(ChangeReview.Required(folder,project,"PLC",false,null) && !ChangeReview.Required(folder,project,"Other",false,null),"project policy scoped");
        policy["required"]=false;request("policy",policy,200);
        var records=request("list",target,200);
        Check(((IEnumerable)records["items"]).Cast<object>().Count()==1,"list pending");
        RejectReview(()=>ChangeReview.Claim(folder,project,"PLC",id,tool,signature),"pending rejected before write");
        RejectReview(()=>ChangeReview.Query(folder,project,"Other",id),"wrong PLC");
        RejectReview(()=>ChangeReview.Query(folder,project+"x","PLC",id),"wrong project");
        var view=request("detail",body,200);
        Check(Text((Dictionary<string,object>)view["source"],"after")==after,"detail source bound to digest");
        var semantic=(Dictionary<string,object>)view["semantic"];
        Check(((IEnumerable)semantic["lad"]).Cast<object>().Any(),"structured LAD changes in preview");
        body["approve"]=true;request("decision",body,409);
        body["confirm"]=true;body["target_token"]="invalid";request("decision",body,409);
        body["target_token"]=target["target_token"];body["fingerprint"]="wrong";request("decision",body,409);
        body["fingerprint"]=plan["fingerprint"];
        Check(Text(request("decision",body,200),"state")=="approved","approve once");
        request("decision",body,409);
        RejectReview(()=>ChangeReview.Claim(folder,project,"PLC",id,"other",signature),"wrong tool");
        RejectReview(()=>ChangeReview.Claim(folder,project,"PLC",id,tool,signature+"x"),"stale live source");
        ChangeReview.Claim(folder,project,"PLC",id,tool,signature);
        RejectReview(()=>ChangeReview.Claim(folder,project,"PLC",id,tool,signature),"approval spent");
        Check(Text(ChangeReview.Query(folder,project,"PLC",id),"state")=="consumed","consumed receipt");
        string second=Guid.NewGuid().ToString("N");
        var reject=ChangeReview.Create(folder,second,project,"PLC",tool,signature,data,"fixture");
        ChangeReview.Decide(folder,project,"PLC",second,Text(reject,"fingerprint"),false);
        RejectReview(()=>ChangeReview.Claim(folder,project,"PLC",second,tool,signature),"rejection respected");
        string third=Guid.NewGuid().ToString("N");
        var tamper=ChangeReview.Create(folder,third,project,"PLC",tool,signature,data,"fixture");
        File.AppendAllText(Path.Combine(folder,third+".sources")," ");
        RejectReview(()=>ChangeReview.Decide(folder,project,"PLC",third,Text(tamper,"fingerprint"),true),"altered review source");
        var graph=D("require_approval",true,"block_name","Graph","patches_json","[]","expected_hash",signature);
        var g=ChangeReview.Graph(folder,project,"PLC",graph,signature,"after","required","plc","a","b",true);
        graph["review_id"]=g["id"];
        ChangeReview.Decide(folder,project,"PLC",Text(g,"id"),Text(g,"fingerprint"),true);
        RejectReview(()=>ChangeReview.Graph(folder,project,"PLC",graph,signature,"after","required","none","a","b",false),"changed compile option");
        ChangeReview.Graph(folder,project,"PLC",graph,signature,"after","required","plc","a","b",false);
        RejectReview(()=>ChangeReview.Graph(folder,project,"PLC",graph,signature,"after","required","plc","a","b",false),"GRAPH replay");
        Check(ChangeReview.Root(Path.Combine(root,"engines","v21","mcp-config.json"))==folder,"V21 uses same store");
        Console.WriteLine("PASS: review HTTP, scope, confirmation, policy, source digests, replay and offline LAD comparison.");
    }
    static void Run(string[] args)
    {
        string root=Path.GetFullPath(args[0]);Directory.CreateDirectory(root);string project=Path.Combine(root,"Fixture.ap17"),config=Path.Combine(root,"config.json");File.WriteAllText(project,"fixture");File.WriteAllText(config,CylinderWritePipeline.Json().Serialize(D("projectPath",project,"sourceDirectory",root,"tiaPortalVersion","V17")));
        string xml="<Document><Engineering version='V17'/><SW.Tags.PlcTagTable><AttributeList><Name>Tags</Name></AttributeList><ObjectList><SW.Tags.PlcTag><AttributeList><Name>Existing</Name><DataTypeName>Bool</DataTypeName><LogicalAddress>%I0.0</LogicalAddress></AttributeList></SW.Tags.PlcTag></ObjectList></SW.Tags.PlcTagTable></Document>";
        var store=new ProjectIndexStore(project,"V17");
        store.BuildCatalog(w=>new List<IndexEntry>{IndexEntry.Create("plc.tags","PLC","","Tags","")});
        store.Hydrate(store.Load().objects,e=>xml,1,true);
        Check(store.Load().objects.Single().state=="ready"&&store.Load().objects.Single().content_hash!=IndexJson.Hash(xml),"HTTP review uses actual hydrated object hash");
        var probe=new TcpListener(IPAddress.Loopback,0);probe.Start();int port=((IPEndPoint)probe.LocalEndpoint).Port;probe.Stop();var server=new WebServer(config,port);var listener=(HttpListener)Field(server,"_listener");listener.Start();string url="http://127.0.0.1:"+port;
        var targets=(ActionTarget)Field(server,"actionTargets");var target=D("project_path",project,"plc_name","PLC","target_token",targets.Sign(project,"PLC"));
        CheckChangeReview(listener,server,root,url,target);
        var report=new IoReconcileReport{id="report",snapshot_id="snapshot",project_path=project,plc_name="PLC",options=new IoReconcileOptions{scope="native",table="\nTags",type=2,comment=3},nativeTableSignatures=new Dictionary<string,string>{{"\n\nTags",TagTableXml.Signature(xml)}},rows=new List<IoReconcileRow>{new IoReconcileRow{excel_row=2,status="excel_only",name="New",type="Bool",address="I0.1",comment="new point"}}};
        ((IDictionary)Field(server,"reconcileReports")).Add(report.id,report);
        var job=Activator.CreateInstance(typeof(WebServer).GetNestedType("IoJob",BindingFlags.NonPublic),true);foreach(var pair in D("id","snapshot","project",project,"plc","PLC","state","completed","result",new IoSnapshot{project_path=project,plc_name="PLC"}))job.GetType().GetField(pair.Key,BindingFlags.Instance|BindingFlags.Public|BindingFlags.NonPublic).SetValue(job,pair.Value);((IDictionary)Field(server,"ioJobs")).Add("snapshot",job);
        var lanes=(Dictionary<string,ActionProgress>)typeof(ActionRunner).GetField("_lanes",BindingFlags.Static|BindingFlags.NonPublic).GetValue(null);lanes["tia"]=new ActionProgress{status="running",actionName="offline-test-sentinel"};
        try{
            var body=new Dictionary<string,object>(target){{"report_id","report"},{"rows",new[]{2}},{"culture","zh-CN"}};
            Request(server,listener,url,"/api/io/tag-review/preview","POST",body,403,"http://evil.invalid");Request(server,listener,url,"/api/io/tag-review/preview","POST",body,403,null,"cross-site");
            var invalid=new Dictionary<string,object>(body);invalid["target_token"]="wrong";Request(server,listener,url,"/api/io/tag-review/preview","POST",invalid,409);
            var preview=Request(server,listener,url,"/api/io/tag-review/preview","POST",body,200);Check(Text(preview,"table_name")=="Tags"&&Text(preview,"fingerprint").Length==64,"preview bound to plan fingerprint");
            var apply=new Dictionary<string,object>(target){{"id",Text(preview,"id")},{"fingerprint",Text(preview,"fingerprint")},{"confirm",false}};
            Request(server,listener,url,"/api/io/tag-review/apply","POST",apply,409);apply["confirm"]=true;apply["fingerprint"]="changed";Request(server,listener,url,"/api/io/tag-review/apply","POST",apply,409);
            apply["fingerprint"]=preview["fingerprint"];Request(server,listener,url,"/api/io/tag-review/apply","POST",apply,409);Check(!File.Exists(Path.Combine(root,"logs","tag-table-jobs",preview["id"]+".submitted.json")),"busy lane rejects before submission");
            string query="?project_path="+Uri.EscapeDataString(project)+"&plc_name=PLC&target_token="+Uri.EscapeDataString(Text(target,"target_token"))+"&id="+preview["id"];
            var status=Request(server,listener,url,"/api/io/tag-review/status"+query,"GET",null,200);Check(Text(status,"state")=="preview","preview survives disk round trip");
            Request(server,listener,url,"/api/io/tag-review/restore-preview","POST",apply,409);
            var capture=new Dictionary<string,object>(target){{"label","Baseline"}};var saved=Request(server,listener,url,"/api/io/review/capture","POST",capture,200);
            var compare=new Dictionary<string,object>(target){{"before_id",saved["id"]},{"after_id",saved["id"]}};var diff=Request(server,listener,url,"/api/io/review/compare","POST",compare,200);Check(((ArrayList)diff["objects"]).Count==0,"identical independently persisted snapshots compare empty");
            compare["before_id"]="../bad";Request(server,listener,url,"/api/io/review/compare","POST",compare,409);
            foreach(string route in new[]{"monitor/connect","source-write/apply","peripheral/start","hmi-companion/preview","hmi-editor/read","hmi-editor/preview","hmi-editor/apply","hmi-editor/status"}){
                Request(server,listener,url,"/api/io/"+route,"POST",invalid,409);
                Request(server,listener,url,"/api/io/"+route,"POST",body,403,"http://evil.invalid");
            }
            var sourcePlan=new ReviewedSourcePlan{id=Guid.NewGuid().ToString("N"),project_path=project,plc_name="PLC",purpose="fixture",note="fixture",patches=new List<TextPatch>(),unmatched=new List<string>()};
            string sourceDir=Path.Combine(root,"logs","source-write-jobs");Directory.CreateDirectory(sourceDir);File.WriteAllText(Path.Combine(sourceDir,sourcePlan.id+".plan.json"),CylinderWritePipeline.Json().Serialize(sourcePlan));
            var sourceRequest=new Dictionary<string,object>(target){{"id",sourcePlan.id},{"confirm",false},{"fingerprint",XmlBatch.Hash(CylinderWritePipeline.Json().Serialize(sourcePlan))}};
            Request(server,listener,url,"/api/io/source-write/apply","POST",sourceRequest,409);Request(server,listener,url,"/api/io/source-write/restore-preview","POST",sourceRequest,409);
            sourceRequest["confirm"]=true;Request(server,listener,url,"/api/io/source-write/apply","POST",sourceRequest,409);Check(!File.Exists(Path.Combine(sourceDir,sourcePlan.id+".submitted")),"unsupported source plan not submitted");
            var reopened=Request(server,listener,url,"/api/io/source-write/status","POST",sourceRequest,200);
            Check(Text(reopened,"state")=="preview"&&!CylinderWritePipeline.True(reopened,"can_apply"),"unsubmitted source draft reopens for review without authorization");
            string taskQuery="/api/io/tasks?project_path="+Uri.EscapeDataString(project)+"&plc_name=PLC&target_token="+Uri.EscapeDataString(Text(target,"target_token"));
            var catalog=Request(server,listener,url,taskQuery,"GET",null,200);
            Check(CylinderWritePipeline.Rows(catalog,"jobs").Any(r=>Text(r,"id")==sourcePlan.id&&Text(r,"state")=="preview"),"source draft visible without manual identifier");
            string unrelated=Guid.NewGuid().ToString("N");File.WriteAllText(Path.Combine(sourceDir,unrelated+".plan.json"),CylinderWritePipeline.Json().Serialize(D("id",unrelated,"project_path",project,"plc_name","OtherPLC")));
            File.WriteAllText(Path.Combine(sourceDir,sourcePlan.id+".json"),CylinderWritePipeline.Json().Serialize(D("state","importing","saved",false)));
            catalog=Request(server,listener,url,taskQuery,"GET",null,200);
            Check(!CylinderWritePipeline.Rows(catalog,"jobs").Any(r=>Text(r,"id")==unrelated),"task catalog isolates PLC identity");
            Check(CylinderWritePipeline.Rows(catalog,"jobs").Any(r=>Text(r,"id")==sourcePlan.id&&Text(r,"state")=="unknown"),"orphaned running record is not asserted active or successful");
            Request(server,listener,url,taskQuery,"GET",null,403,"http://evil.invalid");
            Request(server,listener,url,"/api/io/tasks?project_path="+Uri.EscapeDataString(project)+"&plc_name=PLC&target_token=wrong","GET",null,409);
            Request(server,listener,url,"/api/io/tasks","POST",target,405);
            var graphRequest=new Dictionary<string,object>(target){{"id",saved["id"]}};Request(server,listener,url,"/api/io/review/graph-list","POST",graphRequest,200);
            graphRequest["object_id"]="missing";Request(server,listener,url,"/api/io/review/graph","POST",graphRequest,409);
            foreach (string extension in new[]{".ap16",".als18",".AP19",".ap20"}) {
                string other = Path.Combine(root,"SameName" + extension);
                File.WriteAllText(other,"offline fixture");
                string targetQuery="?project_path="+Uri.EscapeDataString(other)+"&plc_name=PLC&target_token="+Uri.EscapeDataString(targets.Sign(other,"PLC"));
                var history = Request(server,listener,url,"/api/io/tag-review/history"+targetQuery,"GET",null,200);
                Check(Text(history,"body")=="[]",extension+" has its own reviewed-write history");
            }
            string v21=Path.Combine(root,"Fixture.ap21");File.WriteAllText(v21,"");var unsupported=new Dictionary<string,object>(body);unsupported["project_path"]=v21;unsupported["target_token"]=targets.Sign(v21,"PLC");Request(server,listener,url,"/api/io/tag-review/preview","POST",unsupported,409);
            Request(server,listener,url,"/api/io/hmi-editor/read","POST",unsupported,409);
            Request(server,listener,url,"/api/io/hmi-editor/catalog","GET",null,405);
            var editorRequest=new Dictionary<string,object>(target){{"hmi_name","HMI"},{"job_id","../escape"}};
            Request(server,listener,url,"/api/io/hmi-editor/status","POST",editorRequest,409);
            Request(server,listener,url,"/api/io/hmi-editor/read","POST",editorRequest,409);
            string editorDir=Path.Combine(root,"logs","hmi-editor"),editorId=Guid.NewGuid().ToString("N");Directory.CreateDirectory(editorDir);
            var editorJob=new Dictionary<string,object>(target){{"hmi_name","HMI"},{"job_id",editorId},{"action","apply"}};
            File.WriteAllText(Path.Combine(editorDir,editorId+".job.json"),CylinderWritePipeline.Json().Serialize(editorJob));editorRequest["job_id"]=editorId;
            Check(Text(Request(server,listener,url,"/api/io/hmi-editor/status","POST",editorRequest,200),"state")=="unknown","missing final write result remains unknown");
            editorJob["state"]="completed";editorJob["saved"]=true;File.WriteAllText(Path.Combine(editorDir,editorId+".result.json"),CylinderWritePipeline.Json().Serialize(editorJob));
            Check(Text(Request(server,listener,url,"/api/io/hmi-editor/status","POST",editorRequest,200),"state")=="completed","durable native final result recovered");
            editorRequest["hmi_name"]="Other";Request(server,listener,url,"/api/io/hmi-editor/status","POST",editorRequest,409);
            CheckProgrammingPreferences(listener,server,root,url,targets);
            CheckIndexMaintenance(listener,server,root,url,targets);
            CheckGraphTest(listener,server,root,url,target,File.ReadAllText(args[1]));
            foreach(string client in AiSkillInstall.Clients) {
                var dest=AiSkillInstall.Target(client,root,_=>null);
                var before=AiSkillInstall.Inspect(dest);
                Check(before.state=="missing","skill initially absent");
                Check(AiSkillInstall.Install(dest,before.revision).state=="installed","skill installed for "+client);
                File.WriteAllText(Path.Combine(dest.path,"SKILL.md"),"my existing skill");
                var changed=AiSkillInstall.Inspect(dest);
                Check(changed.state=="different","custom instructions detected");
                var updated=AiSkillInstall.Install(dest,changed.revision);
                Check(updated.state=="installed" && File.ReadAllText(Path.Combine(updated.backup,"SKILL.md"))=="my existing skill","previous skill preserved");
                Check(AiSkillInstall.Install(dest,updated.revision).state=="installed","repeat install is idempotent");
            }
            Request(server,listener,url,"/api/io/ai-skill/install","POST",D("client","../elsewhere","revision",""),409);
            Request(server,listener,url,"/api/io/ai-skill/install","POST",D("client","dsh","revision",""),403,"http://other.invalid");
            CheckCodexRegistration(root,server,listener,url);
            Check(File.ReadAllText(project)=="fixture"&&!Directory.Exists(Path.Combine(root,"block-backups")),"HTTP tests perform no engineering writes or backups");
            Check(lanes["tia"].actionName=="offline-test-sentinel","existing engineering task untouched");
        }finally{lanes.Remove("tia");listener.Close();}
        Console.WriteLine("PASS: "+count+" source and tag review HTTP checks; no TIA connection");
    }
    static void CheckIndexMaintenance(HttpListener listener,WebServer server,string root,string url,ActionTarget signer)
    {
        const string api="/api/io/index-check";
        string path=Path.Combine(root,"索引 + 维护.ap17"),plc="本机 + PLC";
        File.WriteAllText(path,"fixture");
        string token=signer.Sign(path,plc);
        string query=api+"?project_path="+FormQueryValue(path)+"&plc_name="+FormQueryValue(plc)+"&target_token="+FormQueryValue(token);
        var store=new ProjectIndexStore(path,"V17");
        var initial=Request(server,listener,url,query,"GET",null,200);
        var settings=(Dictionary<string,object>)initial["settings"];
        Check(Equals(settings["enabled"],true)&&Equals(settings["idle_seconds"],5)&&Equals(settings["catalog_seconds"],30),"index maintenance defaults");
        Check(!Directory.Exists(store.Root),"reading maintenance defaults does not build the index");
        var body=D("project_path",path,"plc_name",plc,"target_token",token,"enabled",false,"idle_seconds",10,"catalog_seconds",70);
        Request(server,listener,url,api,"POST",body,403,"http://other.invalid");
        var invalid=new Dictionary<string,object>(body);invalid["plc_name"]="wrong";
        Request(server,listener,url,api,"POST",invalid,409);
        foreach(var item in D("enabled","true","idle_seconds",0,"catalog_seconds",86401)) {
            invalid=new Dictionary<string,object>(body);invalid[item.Key]=item.Value;
            Request(server,listener,url,api,"POST",invalid,400);
        }
        Check(!Directory.Exists(store.Root),"rejected requests leave no files");
        Request(server,listener,url,api,"POST",body,200);
        var saved=store.ReadSettings();
        Check(!saved.enabled&&saved.idle_seconds==10&&saved.catalog_seconds==70,"worker reads per-project settings");
        var other=new ProjectIndexStore(Path.Combine(root,"Fixture.ap17"),"V17");
        Check(other.ReadSettings().enabled,"another project's settings are unaffected");
        store.SaveCheckStatus(new IndexCheckStatus{state="complete",pending=3,last_ms=17.5,last_utc=DateTime.UtcNow.ToString("o"),message="模拟核对",scope="PLC"});
        var status=(Dictionary<string,object>)Request(server,listener,url,query,"GET",null,200)["status"];
        Check(Text(status,"message")=="模拟核对" && Equals(status["pending"],3) && Convert.ToDouble(status["last_ms"])==17.5,"dashboard reports worker result");
        Check(!store.Exists,"settings and worker status do not start an index build");
    }
    static void CheckCodexRegistration(string root,WebServer server,HttpListener listener,string url)
    {
        string api="/api/io/ai-skill/register-mcp",home=Path.Combine(root,"模拟 Codex 配置");
        string prior=Environment.GetEnvironmentVariable("CODEX_HOME");
        try {
            Environment.SetEnvironmentVariable("CODEX_HOME",home);
            var row=AiSkillInstall.Target("codex",root,Environment.GetEnvironmentVariable);
            var status=CodexMcpRegistration.Inspect(row);
            Check(status.state=="missing"&&!Directory.Exists(home),"status is read-only");
            var request=D("client","codex","revision",status.revision);
            Request(server,listener,url,api,"POST",request,403,"http://other.invalid");
            Request(server,listener,url,api,"GET",null,405);
            Request(server,listener,url,api,"POST",D("client","dsh","revision","missing"),409);
            Request(server,listener,url,api,"POST",D("client","codex","revision","missing","path","elsewhere"),409);
            Check(!Directory.Exists(home),"rejected requests do not touch config");
            var first=Request(server,listener,url,api,"POST",request,200);
            string cfg=Path.Combine(home,"config.toml");
            string added=File.ReadAllText(cfg);
            Check(Text(first,"state")=="registered"&&added.Contains("tool_timeout_sec = 620")&&added.Contains("mcp-client")&&added.Contains("ReviewServerChecks.exe"),"adds fixed stdio command");
            Request(server,listener,url,api,"POST",request,200);
            Check(File.ReadAllText(cfg)==added,"repeat registration is idempotent");
            string baseline="[projects.'E:\\设备\\test']\r\ntrust_level = 'trusted'\r\n[mcp_servers.other]\r\ncommand = 'user-provided'";
            File.WriteAllText(cfg,baseline,new UTF8Encoding(true));
            var bytes=File.ReadAllBytes(cfg);
            Request(server,listener,url,api,"POST",request,409);
            Check(File.ReadAllBytes(cfg).SequenceEqual(bytes),"stale revision is rejected");
            request["revision"]=CodexMcpRegistration.Inspect(row).revision;
            var done=Request(server,listener,url,api,"POST",request,200);
            Check(File.ReadAllBytes(Text(done,"backup")).SequenceEqual(bytes) && File.ReadAllBytes(cfg).Take(bytes.Length).SequenceEqual(bytes),"byte-exact backup and unchanged prefix");
            foreach(var custom in new[]{"[mcp_servers.'tia-portal']\ncommand = 'user-provided'",added+"enabled = false\n","mcp_servers.tia-portal.command = 'elsewhere'","[mcp_servers]\ntia-portal = { command = 'something' }"}) {
                File.WriteAllText(cfg,custom);
                var conflict=CodexMcpRegistration.Inspect(row);
                Check(conflict.state=="conflict","detect custom config");
                Request(server,listener,url,api,"POST",D("client","codex","revision",conflict.revision),409);
                Check(File.ReadAllText(cfg)==custom,"custom configuration untouched");
            }
        } finally {Environment.SetEnvironmentVariable("CODEX_HOME",prior);}
    }
}
