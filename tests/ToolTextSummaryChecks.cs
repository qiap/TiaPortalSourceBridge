using System;
using System.Collections.Generic;
using System.Linq;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Mcp;
class ToolTextSummaryChecks
{
 static int count;
 static void Check(bool b,string message){if(!b)throw new Exception(message);count++;}
 static Dictionary<string,object> D(params object[] v){var d=new Dictionary<string,object>();for(int i=0;i<v.Length;i+=2)d.Add((string)v[i],v[i+1]);return d;}
 static string Text(Dictionary<string,object> r){return string.Join("\n",((object[])r["content"]).Cast<Dictionary<string,object>>().Where(x=>(string)x["type"]=="text").Select(x=>(string)x["text"]));}
 static Dictionary<string,object> Run(object data,bool failed=false){var r=D("content",new object[]{D("type","text","text","结果。")},"isError",failed,"structuredContent",data);ToolTextSummary.Apply("tia_test",D("project_path","P.ap17"),r);return r;}
 static Dictionary<string,object> Workflow(string name,object data,bool error=false,Dictionary<string,object> args=null) {
    var meta=D("existing","keep");
    var raw=D("isError",error,"content",new object[]{D("type","text","text","fixture")},"structuredContent",data,"_meta",meta);
    McpServer.AttachWorkflow("tia_"+name,args??D(),raw,null);
    Check(ReferenceEquals(data,raw["structuredContent"]) && (string)meta["existing"]=="keep","preserve engineering response");
    var next=(Dictionary<string,object>)meta["nextStep"];
    Check(Equals(next["automatic"],false) && !next.ContainsKey("confirm"),"no automatic execution");
    ToolTextSummary.Apply("tia_"+name,D(),raw);
    Check(Text(raw).Contains("stages.") && Text(raw).Contains("nextStep.action"),"visible to text-only clients");
    var stages=(Dictionary<string,object>)meta["stages"];
    Check(Equals(stages["behavior"],"unverified"),"offline actions do not prove runtime behavior");
    return meta;
 }
 static void Stages(Dictionary<string,object> meta,string action,params string[] pairs){
    var stages=(Dictionary<string,object>)meta["stages"];
    var next=(Dictionary<string,object>)meta["nextStep"];
    Check(Equals(next["action"],action),"expected "+action+", got "+next["action"]);
    for(int i=0;i<pairs.Length;i+=2) Check(Equals(stages[pairs[i]],pairs[i+1]),action+" "+pairs[i]+" got "+stages[pairs[i]]);
    if(action!="review_preview") Check(!next.ContainsKey("tool") && !next.ContainsKey("carry"),"no follow-up mutation: "+action);
 }
 static void CheckWorkflow(){
    var unknown = ToolTextSummary.Failure("tia_import_block",D(),new WorkerOutcomeUnknownException(new System.IO.IOException("lost")),"lost");
    Check(Equals(unknown["code"],"OUTCOME_UNKNOWN") && Equals(unknown["automatic_retry"],false),"lost write is not a failed preflight");
    var interrupted = D("isError",true,"diagnostic",unknown);
    McpServer.AttachWorkflow("tia_import_block",D(),interrupted,null);
    Stages((Dictionary<string,object>)interrupted["_meta"],"reconcile");
    string id=Guid.NewGuid().ToString("N"), hash=new string('a',64);
    var plan=D("bridge_operation_id",id,"expected_signature",hash,"ok",true,"dry_run",true,
        "plan",new[]{new {block_name="Demo",file_path="private_input"}},"saved",false,"downloaded",false);
    var preview=Workflow("import_local_files",plan);
    Stages(preview,"review_preview","preflight","passed","write","not_run","compile","not_run","readback","not_run","save","not_run");
    var next=(Dictionary<string,object>)preview["nextStep"];
    var carry=(Dictionary<string,object>)next["carry"];
    Check(Equals(carry["bridge_operation_id"],id) && Equals(carry["expected_signature"],hash) &&
        !new JavaScriptSerializer().Serialize(next).Contains("private_input"),"minimal handoff");
    foreach(string key in new[]{"expected_signature","bridge_operation_id","plan"}) {
        var copy=new Dictionary<string,object>(plan);copy.Remove(key);
        Stages(Workflow("import_local_files",copy),"inspect_preview");
    }
    plan["stale"]=true;
    Stages(Workflow("import_local_files",plan),"review");
    plan.Remove("stale");plan["outcome_unknown"]=true;
    Stages(Workflow("import_local_files",plan,true),"reconcile");
    Stages(Workflow("write_hmi_alarms",D("dry_run",true,"before_hash",hash,"plan",new {changed_count=2})),"review_preview");
    Stages(Workflow("write_hmi_alarms",D("requires_tia_import",true,"saved",false,"compiled",false)),
        "review_file","write","not_run","compile","not_run","save","not_run");
    Stages(Workflow("write_hmi_alarms",D("imported",true,"verified",true,"saved",false,"compiled",false)),
        "check_compile","write","passed","readback","passed","compile","not_run","save","not_run");
    Stages(Workflow("update_graph",D("dry_run",true,"changed",false,"before_hash",hash)),"no_change","write","skipped");
    Stages(Workflow("update_graph",D("dry_run",true,"changed",true,"before_hash",hash)),"review_preview");
    Stages(Workflow("write_hmi_configuration",new {dry_run=true,preflight=new {passed=false},failure_count=1},true),
        "review","preflight","failed","write","not_run");
    Stages(Workflow("apply_hardware_configuration",new {dry_run=true,success=true,runtime_validation_required=true}),
        "inspect_preview","preflight","syntax_only");
    var editor=Workflow("read_hmi_editor",new {state="preview",id=id,fingerprint=hash,differences=new[]{1},preflight=new {passed=true}},
                        false,D("action","preview_batch"));
    Stages(editor,"review_preview","preflight","snapshot_only");
    Check(((string[])((Dictionary<string,object>)editor["nextStep"])["required_confirmation"]).Contains("complete_screen_confirm"),"HMI confirmation");
    Stages(Workflow("read_logic_patch_plan",new {execution_state="not_started",plan_id=id,before_signature=hash,after_signature=new string('c',64)}),"review_preview");
    Stages(Workflow("read_logic_patch_plan",new {execution_state="needs_review_unknown_outcome",plan_id=id}),"reconcile");
    Stages(Workflow("read_logic_patch_plan",new {execution_state="recorded",plan_id=id,execution=new {ok=true}}),"inspect_receipt","write","not_run");
    var item=D("status","imported","verification","matched");
    var batch=D("items",new[]{item},"compiled",true,"error_count",0,"warning_count",0,"phase","complete");
    Stages(Workflow("import_blocks_batch",batch),"review_save","write","passed","compile","passed","readback","passed","save","not_run");
    Stages(Workflow("write_reviewed_blocks",D("batch",batch,"saved",true,"verified",true)),"inspect_receipt","save","passed");
    batch["error_count"]=3;
    Stages(Workflow("import_local_files",D("batch",batch,"saved",false),true),"review","write","passed","compile","failed","readback","passed");
    batch["error_count"]=0;item["verification"]="different";
    Stages(Workflow("import_blocks_batch",batch,true),"review","readback","different","compile","passed");
    batch["items"]=new[]{item,D("status","outcome_unknown","verification","failed")};batch["outcome_unknown"]=true;
    Stages(Workflow("import_local_files",D("batch",batch,"saved",false),true),"reconcile","write","partial","save","not_run");
    Stages(Workflow("import_blocks_batch",new {batch=new {rolled_back=true,success_count=1,failure_count=1},saved=false},true),
        "review","write","rolled_back","compile","unknown");
    Stages(Workflow("import_documents_batch",new {imported_count=2,compile_errors=0,compile_warnings=0,saved=false}),
        "read_back","write","passed","compile","passed","readback","unknown","save","not_run");
    Stages(Workflow("import_document",new {imported_names=new[]{"Demo"},compile_mode="none",saved=false}),
        "check_compile","compile","not_run","readback","unknown");
    Stages(Workflow("import_source",new {compiled=false,error_count=0,backup="example",saved=false}),
        "check_compile","compile","not_run","write","passed");
    Stages(Workflow("write_tag_table_review",new {imported=false,backup="",compiled=false,state="failed"},true),
        "review","write","unknown");
    Stages(Workflow("compile_plc",new {error_count=0,warning_count=1}),"inspect_warnings","compile","warning","readback","not_run","save","not_run");
    Stages(Workflow("simulation_download",new {dry_run=true,ok=true,preflight_ready=true}),"review_simulation","compile","not_run","download","not_run");
    Stages(Workflow("simulation_download",new {state="outcome_unknown",download_issued=true,downloaded=false,compile_status="passed"},true),
        "reconcile","download","unknown","compile","passed");
    Stages(Workflow("simulation_download",new {applied_configurations=new string[0],error_count=0}),"review_simulation","compile","unknown","download","passed");
    Stages(Workflow("save_project",new {saved=true}),"inspect_receipt","save","passed","download","not_run","compile","not_run");
    var timeout=D("diagnostic",D("code","OPERATION_TIMEOUT"),"isError",true);
    McpServer.AttachWorkflow("tia_save_project",D(),timeout,null);
    Stages((Dictionary<string,object>)timeout["_meta"],"reconcile","save","unknown");
    var read=D("structuredContent",D("dry_run",true));
    McpServer.AttachWorkflow("tia_read_block",D(),read,null);
    Check(!read.ContainsKey("_meta"),"no stage inference for ordinary read");
 }
 public static void Main(){
 CheckWorkflow();
 var data=new {connections=new[]{new{project_path="A.ap17",state="alive",process_id=12},new{project_path="B.ap17",state="disconnected",process_id=0}}};
 var r=Run(data);string t=Text(r);Check(t.Contains("A.ap17")&&t.Contains("B.ap17"),"both projects visible");Check(((Dictionary<string,object>)((object[])r["content"])[0])["text"].ToString().Contains("B.ap17"),"first text block includes summary");Check(t.Contains("alive")&&t.Contains("disconnected"),"states visible");Check(t.Contains("12"),"pid visible");Check(ReferenceEquals(data,r["structuredContent"]),"structured DTO preserved");
 r=Run(new{instance=new{instance_name="BridgeSim_1",state="Stop",ip_addresses=new[]{"192.168.0.1"},license_status="OK"}});t=Text(r);foreach(string s in new[]{"BridgeSim_1","Stop","192.168.0.1","OK"})Check(t.Contains(s),"simulation "+s);
 r=Run(new{references=new[]{new{source=new{name="FC_A",group="Station"},reference=new{location="NW2",relation="writes",target="Q0.0"}}},total_matches=1,next_offset=(int?)null});t=Text(r);foreach(string s in new[]{"FC_A","NW2","writes","Q0.0","next_offset"})Check(t.Contains(s),"reference evidence "+s);
 r=Run(new{items=Enumerable.Range(0,31).Select(i=>new{name="B"+i}).ToArray()});t=Text(r);Check(t.Contains("31 项")&&t.Contains("省略 1 项"),"list truncation explicit");Check((bool)((Dictionary<string,object>)r["text_summary"])["truncated"],"truncation metadata");
 string source="IF #A THEN\n  #B := TRUE;\nEND_IF;";r=Run(new{source=source,extension=".scl"});Check(Text(r).Contains(source),"small compact source accessible");
 r=Run(new{xml=new string('x',50000)});Check(Text(r).Length<ToolTextSummary.Budget+1000,"bounded text");Check(Text(r).Contains("摘要截断"),"source omission marked");
 var json=new JavaScriptSerializer();string original=json.Serialize(r);ToolTextSummary.Apply("tia_test",D(),r);Check(original==json.Serialize(r),"host worker idempotence");
 r=Run(new{saved=false,items=new[]{new{status="imported",verification="different",backup="backup.xml"}},error_count=0},true);t=Text(r);Check(t.Contains("different")&&t.Contains("backup.xml")&&t.Contains("False"),"partial failure evidence retained");Check(r.ContainsKey("diagnostic"),"structured failure diagnostic");
 foreach(var e in new Exception[]{new TimeoutException("timeout"),new ArgumentException("bad"),new InvalidOperationException("InterfaceRemoved")}){
 var d=ToolTextSummary.Failure("tia_import_block",D("project_path","P.ap17"),e,e.Message);Check(!(bool)d["automatic_retry"],"no implicit retry");Check((string)d["project_path"]=="P.ap17","error target");if(e is InvalidOperationException)Check((string)d["code"]=="OPERATION_FAILED","no guessed cause from message");}
 r=D("content",new object[]{D("type","text","text","failure")},"isError",true,"diagnostic",ToolTextSummary.Failure("x",D(),new TimeoutException(),"timeout"));ToolTextSummary.Apply("x",D(),r);Check(Text(r).Contains("OPERATION_TIMEOUT"),"diagnostic in text without structured data");
 var cycle=D("saved",true);cycle["self"]=cycle;r=Run(cycle);Check(ReferenceEquals(cycle,r["structuredContent"]),"format failure preserves mutation receipt");Check(Text(r).Contains("SUMMARY_UNAVAILABLE")||Text(r).Contains("摘要生成失败"),"format failure explicit");
 Check(!(bool)r["isError"],"format failure does not change engineering outcome");
 string largeSource=string.Join("\n",Enumerable.Range(0,300).Select(i=>"#Result"+i+" := #Input"+i+"; // source evidence"));
 largeSource=largeSource.Substring(0,9000)+"\nEND_FUNCTION";
 r=Run(new{source=largeSource,extension=".scl"});Check(Text(r).Contains(largeSource),"compact 9KB SCL retained in full");Check(!(bool)((Dictionary<string,object>)r["text_summary"])["truncated"],"9KB source not marked truncated");
 foreach(string key in new[]{"source","xml"}) {
   string payload=key=="xml"?"<Document>"+new string('x',9000)+"</Document>":largeSource;
   var structured=D(key,payload);r=D("content",new object[]{D("type","text","text",payload)},"structuredContent",structured);
   ToolTextSummary.Apply("tia_read_block",D(),r);t=Text(r);
   Check(t.IndexOf(payload,StringComparison.Ordinal)==t.LastIndexOf(payload,StringComparison.Ordinal),"full payload appears exactly once: "+key);
   Check(!t.Contains("摘要截断"),"full payload not falsely truncated: "+key);
   Check(ReferenceEquals(structured,r["structuredContent"]),"full structured payload unchanged: "+key);
 }
 r=Run(new{items=Enumerable.Range(0,30).Select(i=>new{name="FC"+i,number=i,group="Station",language="LAD",state="ready"}).ToArray()});t=Text(r);
 Check(t.Contains("name=FC29")&&t.Contains("state=ready"),"all compact list rows retained");Check(t.Split('\n').Length<45,"list scalars use one line per item");
 r=Run(D("padding",Enumerable.Range(0,30).Select(i=>new{name="START"+i+new string('x',1000)+"END"+i}).ToArray(),"source",largeSource));t=Text(r);
 Check(t.Length<ToolTextSummary.Budget+100,"global summary budget");Check(t.Contains("摘要截断"),"global omission explicit");
 Check(t.Split('\n').Where(x=>x.Contains("name=START")).All(x=>x.TrimEnd('\r').EndsWith("END"+x.Substring(x.IndexOf("START")+5).Split('x')[0])),"global budget never slices list row");
 r=Run(new{source=string.Join("\n",Enumerable.Range(0,1500).Select(i=>"#V"+i+" := TRUE;"))});Check(Text(r).Contains("摘要截断"),"large SCL omission explicit");Check(Text(r).Contains("#V700"),"SCL limit larger than XML limit");
 Console.WriteLine("PASS: "+count+" text-only MCP result checks");
 }
}
