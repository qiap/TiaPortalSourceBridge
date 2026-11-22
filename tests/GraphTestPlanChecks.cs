using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Web;

internal static class GraphTestPlanChecks
{
    private static int count;
    private static void Check(bool ok,string reason){if(!ok)throw new Exception(reason);count++;}
    private static void Reject(Action run,string reason){try{run();}catch(Exception){count++;return;}throw new Exception(reason);}
    private static GraphTestPlan Copy(GraphTestPlan plan)
    {
        var json=new JavaScriptSerializer();
        return json.Deserialize<GraphTestPlan>(json.Serialize(plan));
    }
    private static string Link(string a,string b)
    {
        Func<string,string> endpoint=n=>(n[0]=='S'?"StepRef":n[0]=='T'?"TransitionRef":"BranchRef")+" Number='"+n.Substring(1)+"'";
        return "<Connection><NodeFrom><"+endpoint(a)+"/></NodeFrom><NodeTo><"+endpoint(b)+"/></NodeTo><LinkType>Direct</LinkType></Connection>";
    }
    private static string Block(string network)
    {
        var ids=new[]{10,11,12,15};
        var steps=ids.Select(n=>"<Step Number='"+n+"' Name='S"+n+"' Init='"+(n==10?"true":"false")+"'><Comment>step "+n+"</Comment></Step>");
        var transitions=Enumerable.Range(1,4).Select(n=>"<Transition Number='"+n+"' Name='trans"+n+"' ProgrammingLanguage='LAD'><Comment>transition "+n+"</Comment>"+network+"</Transition>");
        var links=new[]{Link("S10","B1"),Link("B1","T1"),Link("B1","T2"),Link("T1","S11"),Link("T2","S12"),Link("S11","T3"),
            Link("T3","S15"),Link("S12","T4"),Link("T4","S15")};
        return "<Document><Engineering version='V17'/><SW.Blocks.FB><AttributeList><ProgrammingLanguage>GRAPH</ProgrammingLanguage></AttributeList>"+
            "<Graph xmlns='http://www.siemens.com/automation/Openness/SW/NetworkSource/Graph/v5'><Sequence><Steps>"+string.Concat(steps)+"</Steps><Transitions>"+string.Concat(transitions)+
            "</Transitions><Branches><Branch Number='1' Type='AltBegin' Cardinality='2'/></Branches><Connections>"+string.Concat(links)+"</Connections></Sequence></Graph></SW.Blocks.FB></Document>";
    }
    private static string Net(bool parallel)
    {
        string parts="<Access Scope='GlobalVariable' UId='1'><Symbol><Component Name='Flags'/><Component Name='Ready'/></Symbol></Access>"+
            "<Part Name='Contact' UId='2'><Negated Name='operand'/></Part><Part Name='TrCoil' UId='3'/>";
        string wires="<Wire><Powerrail/><NameCon UId='2' Name='in'/></Wire><Wire><IdentCon UId='1'/><NameCon UId='2' Name='operand'/></Wire>";
        if(parallel){
            parts+="<Access Scope='GlobalVariable' UId='4'><Symbol><Component Name='Bypass'/></Symbol></Access><Part Name='Contact' UId='5'/>";
            wires+="<Wire><Powerrail/><NameCon UId='5' Name='in'/></Wire><Wire><IdentCon UId='4'/><NameCon UId='5' Name='operand'/></Wire>";
        }
        wires+="<Wire><NameCon UId='2' Name='out'/>"+(parallel?"<NameCon UId='5' Name='out'/>":"")+"<NameCon UId='3' Name='in'/></Wire>";
        return "<FlgNet><Parts>"+parts+"</Parts><Wires>"+wires+"</Wires></FlgNet>";
    }
    private static void Main(string[] args)
    {
        var plan=GraphTestPlans.Extract(Block(Net(false)),0);
        var simple=plan.edges[0].conditions.Single();
        Check(plan.steps.Length==4&&plan.edges.Length==4&&plan.topology_warning=="","all steps/alternative links");
        Check(simple.tag=="Flags.Ready"&&simple.symbol=="\"Flags\".\"Ready\""&&Equals(simple.expected,false),"normally closed sensor");
        Check(simple.description.Contains("transition 1")&&plan.steps[0].source_notes=="step 10","original comments");
        Check(simple.mode=="observe"&&string.IsNullOrEmpty(simple.write_tag),"generated plan is passive");
        var edited=Copy(plan); GraphTestPlans.Validate(plan,edited);
        edited.active_tag="Auto.State";edited.steps[0].notes="Operator note";
        edited.edges[0].timeout_ms=1000;edited.edges[0].conditions[0].description="Updated role"; GraphTestPlans.Validate(plan,edited);
        var ok=GraphTestPlans.Route(edited,10,15,new[]{"S10-T1-S11","S11-T3-S15"});
        Check(ok.Count==2 && ok[1].to==15,"explicit route");
        Reject(()=>GraphTestPlans.Route(edited,10,15,null),"alternative routes must not be silently chosen");
        Check(GraphTestPlans.Route(edited,11,15,null).Count==1,"unique route");
        Check(GraphTestPlans.Route(edited,15,15,null).Count==0,"already at target");
        Reject(()=>GraphTestPlans.Route(edited,11,15,new[]{"S10-T1-S11"}),"wrong actual active step");
        Reject(()=>GraphTestPlans.Route(edited,11,10,null),"unreachable");
        edited.edges[0].conditions[0].mode="feedback";edited.edges[0].conditions[0].write_tag="Auto.State";
        Reject(()=>GraphTestPlans.Route(edited,10,11,null),"no writes to active step");
        edited.edges[0].id="forged";Reject(()=>GraphTestPlans.Validate(plan,edited),"tampered id");
        edited=Copy(plan);edited.edges[0].expression="TRUE";Reject(()=>GraphTestPlans.Validate(plan,edited),"tampered expression");
        edited=Copy(plan);edited.steps=new[]{edited.steps[0],edited.steps[0],edited.steps[2],edited.steps[3]};Reject(()=>GraphTestPlans.Validate(plan,edited),"duplicate step");
        edited=Copy(plan);edited.edges[0].conditions[0].type="int";edited.edges[0].conditions[0].expected=70000;Reject(()=>GraphTestPlans.Validate(plan,edited),"int16 overflow");
        var orPlan=GraphTestPlans.Extract(Block(Net(true)),0);
        Check(orPlan.edges[0].expression.Contains(" OR ")&&orPlan.edges[0].conditions.Length==0,"OR preserved, never expanded as AND");
        orPlan.active_tag="Step";Reject(()=>GraphTestPlans.Route(orPlan,10,11,null),"unconfirmed OR");
        orPlan.edges[0].conditions=new[]{simple};Check(GraphTestPlans.Route(orPlan,10,11,null).Count==1,"confirmed OR path");
        var unknown=GraphTestPlans.Extract(Block(Net(false)).Replace("GlobalVariable","LocalVariable"),0);
        Check(unknown.edges[0].warning.Contains("#Flags.Ready")&&unknown.edges[0].conditions.Length==0,"opaque local signal requires explicit simulator binding");
        var simultaneous=GraphTestPlans.Extract(Block(Net(false)).Replace("AltBegin","SimBegin"),0);
        Check(simultaneous.steps.Length==4&&simultaneous.topology_warning.Length>0,"inspect unsupported parallel sequence");
        simultaneous.active_tag="Step";Reject(()=>GraphTestPlans.Route(simultaneous,11,15,null),"single-step value cannot prove parallel state");
        var unsupportedLink=GraphTestPlans.Extract(Block(Net(false)).Replace(">Direct<",">unrecognized<"),0);
        Check(unsupportedLink.topology_warning.Contains("连线类型"),"unrecognized connection marked unsupported");
        var cycle=GraphTestPlans.Extract(Block(Net(false)).Replace(Link("T2","S12"),Link("T2","S10")),0);
        cycle.active_tag="Step";
        Check(GraphTestPlans.Route(cycle,10,15,null).Count==2,"automatic route terminates on cycles");
        Check(GraphTestPlans.Route(cycle,10,15,new[]{"S10-T2-S10","S10-T1-S11","S11-T3-S15"}).Count==3,"intentional retry loop on explicit route");
        Reject(()=>GraphTestPlans.Extract(Block(Net(false)).Replace("version='V17'","version='V18'"),0),"wrong XML version");
        Reject(()=>GraphTestPlans.Extract(Block(Net(false)),1),"invalid sequence");
        var production=GraphTestPlans.Extract(File.ReadAllText(args[0]),0);
        Check(production.steps.Length==1&&production.edges.Single().from==1,"actual V17 standard export");
        Console.WriteLine("PASS: "+count+" GRAPH condition extraction, editable binding and run-path checks");
    }
}
