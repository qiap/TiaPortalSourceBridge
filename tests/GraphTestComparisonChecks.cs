using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml;
using TiaPortalSourceBridge.Web;
using TiaPortalSourceBridge.Simulation;

internal static class GraphTestComparisonChecks
{
    static int checks;
    static void Check(bool value,string why){if(!value)throw new Exception(why);checks++;}
    static string Part(string name,int id,string body=""){return "<Part Name='"+name+"' UId='"+id+"'>"+body+"</Part>";}
    static string Symbol(int id,string name,bool local=false){return "<Access Scope='"+(local?"Local":"Global")+"Variable' UId='"+id+"'><Symbol><Component Name='"+name+"'/></Symbol></Access>";}
    static string NC(int id,string pin){return "<NameCon UId='"+id+"' Name='"+pin+"'/>";}
    static string Wire(string ends){return "<Wire>"+ends+"</Wire>";}
    static string Arg(int access,int part,string pin){return Wire("<IdentCon UId='"+access+"'/>"+NC(part,pin));}
    static string Net(bool parallel,bool variable)
    {
        var literal="<Access UId='3' Scope='LiteralConstant'><Constant><ConstantType>Int</ConstantType><ConstantValue>-2</ConstantValue></Constant></Access>";
        string parts=Symbol(1,"Enable",true)+Symbol(2,"Counter")+(variable?Symbol(3,"TargetId"):literal)+Part("Contact",10)+
            Part("Eq",11,"<TemplateValue Name='SrcType' Type='Type'>"+(variable?"UDInt":"Int")+"</TemplateValue>")+Part("TrCoil",12);
        string wires=Wire("<Powerrail/>"+NC(10,"in"))+Arg(1,10,"operand")+Arg(2,11,"in1")+Arg(3,11,"in2");
        if(parallel)
        {
            parts+=Symbol(4,"UseStation")+Part("Contact",13,"<Negated Name='operand'/>")+Part("O",14,"<TemplateValue Name='Card' Type='Cardinality'>2</TemplateValue>");
            wires+=Wire(NC(10,"out")+NC(11,"pre")+NC(13,"in"))+Arg(4,13,"operand")+Wire(NC(11,"out")+NC(14,"in1"))+
                Wire(NC(13,"out")+NC(14,"in2"))+Wire(NC(14,"out")+NC(12,"in"));
        }
        else wires+=Wire(NC(10,"out")+NC(11,"pre"))+Wire(NC(11,"out")+NC(12,"in"));
        return "<Transition ProgrammingLanguage='LAD'><FlgNet><Parts>"+parts+"</Parts><Wires>"+wires+"</Wires></FlgNet></Transition>";
    }
    static GraphTestComparisons Read(string net)
    {
        var doc=new XmlDocument();doc.LoadXml(net);
        return GraphTestComparisons.TryRead(doc.DocumentElement,new HashSet<string>{"Enable"},"进入测试步");
    }
    static void Main(string[] args)
    {
        try
        {
            string series=Net(false,false), choice=Net(true,false);
            var fixedValue=Read(series);
            Check(fixedValue.alternatives.Length==1 && (int)fixedValue.alternatives[0][1].expected==-2,"typed signed int literal");
            Check(fixedValue.expression.Contains("#Enable AND \"Counter\" = -2"),"power prerequisite maintained");
            Check(Read(series.Replace(NC(11,"in1"),"PLACEHOLDER").Replace(NC(11,"in2"),NC(11,"in1")).Replace("PLACEHOLDER",NC(11,"in2")))!=null,"literal on first operand");
            var branches=Read(choice);
            Check(branches.expression.Contains(" OR ") && branches.alternatives.Length==2,"explicit OR");
            Check(branches.alternatives.All(a=>a.Length==2 && a[0].symbol=="#Enable") &&
                branches.alternatives[1][1].tag=="UseStation" && Equals(branches.alternatives[1][1].expected,false),"both branches include shared prerequisites, negated contact kept");
            Check(Read(choice.Replace("Cardinality'>2","Cardinality'>3"))==null,"wrong cardinality");
            Check(Read(series.Replace("-2<","40000<"))==null,"Int range");
            Check(Read(series.Replace(NC(11,"in1"),NC(11,"in2")))==null,"repeated pin");
            Check(Read(choice.Replace(NC(14,"in2"),NC(999,"in2")))==null,"dangling ID");
            Check(Read(choice.Replace("</Parts>",Part("Coil",99)+"</Parts>"))==null,"unknown instruction");
            Check(Read(choice.Replace(NC(11,"pre"),""))==null,"missing pre");
            Check(Read(series.Replace("Name='Counter'","Name='Counter' Indexed='true'"))==null,"modified operand");
            var dynamic=Read(Net(false,true));
            var eq=dynamic.alternatives[0].Last();
            Check(eq.type=="udint" && eq.expected==null && eq.tag=="Counter" && eq.expected_tag=="TargetId","two UDInt runtime operands");
            var rowPlan=new GraphTestPlan{active_tag="Step",active_type="int",steps=new[]{new GraphTestStep{number=1},new GraphTestStep{number=2}},
                edges=new[]{new GraphTestEdge{id="T",from=1,to=2,name="T",warning="",expression=dynamic.expression,timeout_ms=1000,conditions=new[]{eq}}}};
            GraphTestPlans.Validate(rowPlan,rowPlan);
            var runner=new GraphTestProgress(rowPlan,2,null);
            uint rhs=5;
            Func<string,string,object> read=(name,type)=>name=="Step"?(object)(short)1:name=="TargetId"?rhs:4u;
            runner.Tick(0,read,route=>{},(name,v)=>{throw new Exception();});
            Func<Dictionary<string,object>> sample=()=>((Dictionary<string,object>[])runner.Report("test")["conditions"])[0];
            Check(Equals(sample()["expected"],5u) && Equals(sample()["met"],false),"expected side sampled, mismatch reported");
            rhs=4;runner.Tick(40,read,route=>{},(name,v)=>{throw new Exception();});
            Check(Equals(sample()["expected"],4u) && Equals(sample()["met"],true),"expected side sampled again on new tick");
            var legacyEdge=new GraphTestEdge{id="T",from=1,to=2,name="T",timeout_ms=2000,conditions=new GraphTestCondition[0],
                warning="请为并联或未解析的转换选择测试条件并绑定仿真信号。 源码操作数：Counter。",
                expression="待人工绑定（包含沿、比较、计时或其他未支持指令。）"};
            var saved=new GraphTestPlan{active_tag="OriginalDB.Step",active_type="int",steps=rowPlan.steps,edges=new[]{legacyEdge}};
            GraphTestComparisons.RestoreSuggestions(rowPlan,saved);GraphTestPlans.Validate(rowPlan,saved);
            Check(legacyEdge.conditions.Length==0 && legacyEdge.alternatives.Length==1 &&
                legacyEdge.timeout_ms==2000 && saved.active_tag=="OriginalDB.Step","older source-matched draft retains edits and explicit opt-in");
            if(args.Length>0)
            {
                var plan=GraphTestPlans.Extract(File.ReadAllText(args[0]),0);
                foreach(int t in new[]{102,103,116,117})
                {
                    var edge=plan.edges.First(e=>e.id.Contains("-T"+t+"-"));
                    bool or=t==103||t==116;
                    Check(or ? edge.alternatives!=null && edge.alternatives.Length==2 && edge.conditions.Length==0 : edge.conditions.Length>=1,"real T"+t);
                    Console.WriteLine(edge.id+" :: "+edge.expression);
                }
            }
            Console.WriteLine("PASS: "+checks+" GRAPH comparison and branch checks.");
        }
        catch(Exception ex) { Console.Error.WriteLine("FAIL: "+ex.Message);Environment.ExitCode=1; }
    }
}
