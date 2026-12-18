using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Simulation;
using TiaPortalSourceBridge.Web;

internal static class GraphTestRunChecks
{
    private static int checks;
    private static void Check(bool value,string message)
    {
        if (!value) throw new Exception(message);
        checks++;
    }

    private static void Throws(Action action,string message)
    {
        try { action(); } catch { checks++; return; }
        throw new Exception(message);
    }

    private sealed class Tag
    {
        public string Name,Area,DataType;
        public uint Offset;
        public byte Bit;
        public Tag(string name,string area,uint offset,byte bit,string type="Bool")
        { Name=name;Area=area;Offset=offset;Bit=bit;DataType=type; }
    }

    private sealed class Fake : ISimulationRuntime
    {
        public string ApiPath {get;set;}
        internal string comm="Softbus",cpu="Run",controller="PLC1";
        internal int id=7;
        internal bool allow, feedback, manualAdvance;
        internal volatile int writes;
        internal int state=1;
        internal readonly object inputArea=new object();
        internal byte packed=0x95;
        internal object[] tags={ new Tag("Sensor","Input",12,1),new Tag("Valve","Output",13,2) };
        public object[] Instances(){return new object[0];}
        public object Register(string name,string cpuType){ throw new Exception("unexpected creation"); }
        public object Open(string name){return this;}
        public object Get(object target,string name)
        {
            switch(name)
            {
                case "ID":return id;
                case "OperatingState":return cpu;
                case "CommunicationInterface":return comm;
                case "ControllerName":return controller;
                case "TagInfos":return tags;
                case "InputArea":return inputArea;
                default:throw new Exception("unexpected property "+name);
            }
        }
        public void Set(object target,string name,object value){throw new Exception("unexpected mutation "+name);}
        public object Call(object target,string method,params object[] args)
        {
            switch(method)
            {
                case "UpdateTagList":return null;
                case "ReadInt16":
                    if ((string)args[0]!="DB.Active") throw new Exception("step tag");
                    if (feedback && !manualAdvance) state=2;
                    return (short)state;
                case "ReadBool":return Read((string)args[0]);
                case "ReadBit":
                    if(target!=inputArea || (uint)args[0]!=15 || (byte)args[1]!=1)throw new Exception("wrong input bit read");
                    return (packed & 2)!=0;
                case "WriteBit":
                    if(target!=inputArea || (uint)args[0]!=15 || (byte)args[1]!=1)throw new Exception("wrong input bit write");
                    feedback=(bool)args[2];packed=(byte)(feedback?packed|2:packed & ~2);writes++;return null;
                case "WriteBool":
                    if ((string)args[0]!="Sensor") throw new Exception("unexpected write target");
                    feedback=(bool)args[1]; writes++; return null;
                default:throw new Exception("unexpected call "+method);
            }
        }
        internal bool Read(string name)
        {
            if (name=="Valve") return allow;
            if (name=="Sensor") return feedback;
            throw new InvalidOperationException("missing "+name);
        }
    }

    private static GraphTestPlan Plan()
    {
        var conditions=new[]{
            new GraphTestCondition{description="伸出阀得电",tag="Valve",symbol="Valve",type="bool",mode="observe",expected=true},
            new GraphTestCondition{description="伸出位置反馈",tag="Sensor",symbol="Sensor",type="bool",mode="feedback",expected=true,write_tag="%I12.1",write_value=true,delay_ms=20}};
        return new GraphTestPlan{sequence=1,active_tag="DB.Active",active_type="int",topology_warning="",
            steps=new[]{1,2,3}.Select(n=>new GraphTestStep{number=n}).ToArray(),
            edges=new[]{new GraphTestEdge{id="S1-T1-S2",from=1,to=2,warning="",expression="Valve AND Sensor",timeout_ms=500,conditions=conditions}}};
    }

    private static void Model()
    {
        var plan=Plan();var fake=new Fake{manualAdvance=true};
        var model=new GraphTestProgress(plan,2,null);
        Action<long> tick=at=>model.Tick(at,(name,type)=>type=="int"?(object)(short)fake.state:fake.Read(name),edges=>{},(n,v)=>{fake.writes++;fake.feedback=v;});
        tick(0);
        Check(model.State=="running" && model.Current==1 && model.Message.Contains("伸出阀得电"),"blocked explanation");
        // Force cancellation inside a condition read (not at the loop boundary).
        // A sampling error must not swallow the stop signal or enable feedback writes.
        using (var stop=new CancellationTokenSource())
        {
            var duringRead=new GraphTestProgress(Plan(),2,null);
            bool observed=false;
            try {
                duringRead.Tick(0,(name,type)=>{
                    if(type=="int") return (object)(short)1;
                    stop.Cancel(); stop.Token.ThrowIfCancellationRequested(); return false;
                },edges=>{},(n,v)=>{fake.writes++;});
            } catch(OperationCanceledException ex) { observed=ex.CancellationToken==stop.Token; }
            Check(observed && fake.writes==0,"cancel during condition read reaches stop handler without feedback");
        }
        var graphOutput=Plan();graphOutput.active_tag="Inst.S_NO";
        var selectedOnly=new GraphTestProgress(graphOutput,2,null);
        Throws(()=>selectedOnly.Tick(0,(tag,type)=>tag=="Inst.S_ACTIVE"?(object)false:(short)2,edges=>{},(n,v)=>{}),"inactive selected GRAPH step must not count as reached");
        selectedOnly.Tick(0,(tag,type)=>tag=="Inst.S_ACTIVE"?(object)true:(short)2,edges=>{},(n,v)=>{});
        Check(selectedOnly.State=="completed","active selected GRAPH step confirmed");
        fake.allow=true;tick(10);fake.allow=false;tick(25);fake.allow=true;tick(30);tick(49);
        Check(fake.writes==0,"delay resets on observed prerequisite drop");
        tick(50);tick(51);
        Check(fake.writes==1 && model.State=="running","exactly one feedback, never blindly completes");
        fake.state=2;tick(100);
        Check(model.State=="completed" && model.Current==2,"actual target observed");
        fake.state=1;fake.feedback=false;fake.writes=0;fake.allow=false;model=new GraphTestProgress(plan,2,null);tick(0);tick(501);
        Check(model.State=="failed" && model.Message.Contains("实际 False") && model.Message.Contains("Valve") && fake.writes==0,"timeout has actual unmet guard");
        fake.allow=true;model=new GraphTestProgress(plan,2,null);tick(0);fake.state=3;tick(50);
        Check(model.State=="failed" && model.Current==3 && fake.writes==0,"wrong branch aborts");
        fake.state=1;plan.edges[0].conditions[0].tag="Unavailable"; model=new GraphTestProgress(plan,2,null);tick(0);
        var values=(Dictionary<string,object>[])model.Report("x")["conditions"];
        Check(model.State=="failed" && values[0]["met"]==null && values[0]["actual"]==null && values[0].ContainsKey("error"),"unknown read value retained");
        fake.state=2;model=new GraphTestProgress(plan,2,null);tick(0);
        Check(model.State=="completed" && fake.writes==0,"already at target only reads");
        var tags=new GraphInputBindings(fake.tags);
        Check(tags.Resolve("%I12.1").name=="Sensor" && tags.ReadName("I12.1")=="Sensor","address resolved against hardware metadata");
        Throws(()=>tags.Resolve("Valve"),"output must be rejected");
        Throws(()=>tags.Resolve("DB.Active"),"arbitrary DB write must be rejected");
        tags=new GraphInputBindings(fake.tags.Concat(new[]{new Tag("Alias","Input",12,1)}));
        Throws(()=>tags.Resolve("Sensor"),"different symbols aliasing physical address rejected");
        tags=new GraphInputBindings(fake.tags.Concat(new[]{new Tag("Sensor","Marker",12,0)}));
        Throws(()=>tags.Resolve("%I12.1"),"ambiguous symbolic target rejected");
        tags=new GraphInputBindings(new[]{new Tag("NotBool","Input",20,1,"Int")});
        Throws(()=>tags.Resolve("NotBool"),"non Bool input rejected");
        Throws(()=>tags.CheckActive("NotBool"),"physical input cannot impersonate active state");
        tags=new GraphInputBindings(new[]{new Tag("IB8","Input",8,0,"Byte"),new Tag("Inputs","Input",12,0,"DWord"),new Tag("Word","Input",16,0,"Word")});
        Check(tags.Resolve("I0008.7").nativeBit && tags.Resolve("%I15.1").name=="Inputs" && tags.Resolve("I17.0").name=="Word","explicit bit in declared byte/word/dword");
        Throws(()=>tags.Resolve("%I18.0"),"byte outside declared input range");
        Throws(()=>tags.Resolve("%I15.8"),"illegal bit number");
        Throws(()=>tags.Resolve("%Q15.1"),"output address is not an input");
        Throws(()=>tags.Resolve("Inputs"),"cannot write a whole input aggregate");
        tags=new GraphInputBindings(new[]{new Tag("IW10","Input",10,0,"Word"),new Tag("Other","Input",11,0,"Byte")});
        Throws(()=>tags.Resolve("%I11.5"),"overlapping packed declarations rejected");
        tags=new GraphInputBindings(new[]{new Tag("IW10","Input",10,0,"Word"),new Tag("Sensor","Input",11,2)});
        Throws(()=>tags.Resolve("%I11.2"),"duplicate bit plus word rejected");
        Throws(()=>tags.Resolve("Sensor"),"symbolic alias also rejected");
        Throws(()=>tags.CheckActive("%EW12"),"input word alias overlapping a writable bit");
        plan=Plan();
        var self=new GraphTestEdge{id="self",from=1,to=1,warning="",expression="TRUE",conditions=new GraphTestCondition[0]};
        plan.edges=new[]{self,plan.edges[0]};
        model=new GraphTestProgress(plan,2,new[]{"self","S1-T1-S2"});fake.state=1;
        Throws(()=>tick(0),"a self-transition cannot be proven with sampled step numbers");
    }

    private static void Managed(string root)
    {
        Directory.CreateDirectory(root);
        var fake=new Fake{ApiPath=Path.Combine(root,"5.0","sdk.dll"),allow=true};
        var tools=new SimulationTools(root,()=>fake);
        string project=Path.Combine(root,"test.ap17"), instance="BridgeSim_Unit";
        File.WriteAllText(project,"offline test fixture");
        var args=SimulationTools.Map("project_path",project,"plc_name","station / PLC1","instance_name",instance,"run_id",Guid.NewGuid().ToString("N"));
        var json=new JavaScriptSerializer();
        Func<Dictionary<string,object>> poll=()=>{
            var until=DateTime.UtcNow.AddSeconds(4);
            while (DateTime.UtcNow<until)
            {
                var result=(Dictionary<string,object>)tools.GraphTestStatus(args,false);
                if ((string)result["state"]!="running") return result;
                Thread.Sleep(5);
            }
            throw new Exception("fake simulation did not finish");
        };
        Func<GraphTestPlan,Dictionary<string,object>> run=p=>{
            args["run_id"]=Guid.NewGuid().ToString("N");tools.GraphTestStart(args,p,2,null);return poll();
        };
        Check((string)run(Plan())["state"]=="failed" && fake.writes==0,"unmanaged instance rejected");
        var receiptPath=(string)typeof(SimulationTools).GetMethod("Manifest",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).Invoke(tools,new object[]{instance});
        Directory.CreateDirectory(Path.GetDirectoryName(receiptPath));
        File.WriteAllText(receiptPath,json.Serialize(SimulationTools.Map("instance_name",instance,"project_path",Path.GetFullPath(project),"instance_id",7,"created_at_utc",DateTime.UtcNow.AddHours(-2).ToString("o"))));
        fake.comm="Tcpip";Check((string)run(Plan())["state"]=="failed","TCP/IP instance rejected");
        fake.comm="Softbus";fake.cpu="Stop";Check((string)run(Plan())["state"]=="failed","STOP instance remains stopped");
        fake.cpu="Run";fake.controller="PLC2";Check((string)run(Plan())["state"]=="failed","manually loaded unrelated PLC");
        fake.controller="PLC1";fake.id=8;Check((string)run(Plan())["state"]=="failed","different instance ID");
        fake.id=7;fake.ApiPath=Path.Combine(root,"8.0","sdk.dll");Check((string)run(Plan())["state"]=="failed","different runtime version");
        fake.ApiPath=Path.Combine(root,"5.0","sdk.dll");var plan=Plan();plan.edges[0].conditions[1].write_tag="Valve";
        Check((string)run(plan)["state"]=="failed" && fake.writes==0,"don't write outputs even when configured");
        var complete=run(Plan());Check((string)complete["state"]=="completed" && fake.writes==1 && (int)complete["current_step"]==2,"managed simulated run");
        Throws(()=>tools.GraphTestStart(args,Plan(),2,null),"duplicate run ID must not replay");
        fake.state=1;fake.feedback=false;fake.allow=false;args["run_id"]=Guid.NewGuid().ToString("N");
        tools.GraphTestStart(args,Plan(),2,null);
        Throws(()=>tools.AcquireSimulationMutation(),"global mutation lease blocks competing commands");
        var other=new Dictionary<string,object>(args);other["plc_name"]="PLC2";
        Throws(()=>tools.GraphTestStatus(other,true),"other PLC cannot cancel test");
        tools.GraphTestStatus(args,true);
        Check((string)poll()["state"]=="stopped" && fake.writes==1,"cancel prevents subsequent writes");
        using (tools.AcquireSimulationMutation()) { checks++; }
        string downloads=Path.Combine(root,"simulation-downloads");Directory.CreateDirectory(downloads);
        var receipt=SimulationTools.Map("instance_name",instance,"project_path",project,"plc","otherPLC","instance",SimulationTools.Map("instance_id",7),
            "download_issued",true,"downloaded",true,"ok",true);
        File.WriteAllText(Path.Combine(downloads,"latest.json"),json.Serialize(receipt));
        Check((string)run(Plan())["state"]=="failed","ambiguous download identity blocks");
        receipt["plc"]=args["plc_name"];receipt["downloaded"]=false;
        File.WriteAllText(Path.Combine(downloads,"latest.json"),json.Serialize(receipt));
        Check((string)run(Plan())["state"]=="failed","partial download does not qualify");
        receipt["downloaded"]=true;File.WriteAllText(Path.Combine(downloads,"latest.json"),json.Serialize(receipt));fake.allow=true;
        Check((string)run(Plan())["state"]=="completed","matching verified receipt");
        fake.state=1;fake.feedback=false;
        fake.tags=new[]{new Tag("InputWord","Input",14,0,"Word"),new Tag("Valve","Output",13,2)};
        var packed=Plan();packed.edges[0].conditions[1].tag="%I15.1";packed.edges[0].conditions[1].write_tag="%I15.1";
        Check((string)run(packed)["state"]=="completed" && fake.packed==0x97,"physical single-bit write preserves neighbours");
    }
    internal static void Main(string[] args)
    {
        try { Model();Managed(args[0]);Console.WriteLine("PASS: "+checks+" GRAPH step execution checks (fake runtime, no PLC writes)."); }
        catch(Exception ex) { Console.Error.WriteLine("FAIL after "+checks+" checks: "+ex.GetType().Name+" "+ex.Message);Environment.ExitCode=1; }
    }
}
