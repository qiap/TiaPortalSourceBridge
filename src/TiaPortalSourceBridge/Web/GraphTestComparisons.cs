using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;

namespace TiaPortalSourceBridge.Web
{
    // A path is one conjunction. Joining the two inputs of O produces alternatives.
    internal sealed class GraphTestComparisons
    {
        internal string expression;
        internal GraphTestCondition[][] alternatives;
        private readonly Dictionary<string,XmlElement> nodes=new Dictionary<string,XmlElement>();
        private readonly Dictionary<string,XmlElement> pins=new Dictionary<string,XmlElement>();
        private readonly HashSet<string> visited=new HashSet<string>(), stack=new HashSet<string>();
        private ISet<string> locals;
        private string usage;

        private static XmlElement[] Elements(XmlElement node) { return node.ChildNodes.OfType<XmlElement>().ToArray(); }
        private static string Id(XmlElement node) { return node.GetAttribute("UId"); }
        private static void Need(bool ok) { if(!ok)throw new InvalidOperationException("超出已验证的比较与并联接线范围。"); }
        private static string Key(XmlElement node) { return Id(node)+":"+node.GetAttribute("Name"); }
        private static void Attributes(XmlElement node,params string[] allowed)
        {
            Need(node.Attributes.Cast<XmlAttribute>().All(a=>a.NamespaceURI=="http://www.w3.org/2000/xmlns/" ||
                (a.NamespaceURI.Length==0 && allowed.Contains(a.Name))));
        }

        internal static GraphTestComparisons TryRead(XmlElement transition,ISet<string> localBools,string usage)
        {
            if(transition.GetAttribute("ProgrammingLanguage")!="LAD")return null;
            try
            {
                var nets=transition.SelectNodes(".//*[local-name()='FlgNet']").Cast<XmlElement>().ToArray();
                Need(nets.Length==1);
                var model=new GraphTestComparisons{locals=localBools,usage=usage};
                model.Read(nets[0]);
                return model;
            }
            catch(InvalidOperationException) {return null;}
        }

        private void Read(XmlElement net)
        {
            var children=Elements(net);
            Need(children.Length==2 && children[0].LocalName=="Parts" && children[1].LocalName=="Wires");
            var parts=Elements(children[0]);var wires=Elements(children[1]);
            Need(parts.Length<=128 && wires.Length<=256 && parts.Any(p=>p.LocalName=="Part" && (p.GetAttribute("Name")=="Eq" || p.GetAttribute("Name")=="O")));
            var ids=new HashSet<string>();
            foreach(var part in parts)
            {
                Need(Id(part)!="" && ids.Add(Id(part)) && (part.LocalName=="Part" || part.LocalName=="Access"));
                Attributes(part,"UId",part.LocalName=="Part"?"Name":"Scope");
                nodes.Add(Id(part),part);
            }
            var usedAccess=new HashSet<string>();
            foreach(var wire in wires)
            {
                Need(wire.LocalName=="Wire" && (Id(wire)=="" || ids.Add(Id(wire))));
                Attributes(wire,"UId");
                var ends=Elements(wire); Need(ends.Length>=2);
                int operands=0,sources=0;
                foreach(var end in ends)
                {
                    Need(!Elements(end).Any());
                    if(end.LocalName=="Powerrail"){Attributes(end);sources++;continue;}
                    XmlElement owner;Need(nodes.TryGetValue(Id(end),out owner));
                    if(end.LocalName=="IdentCon"){Attributes(end,"UId");Need(owner.LocalName=="Access");usedAccess.Add(Id(end));operands++;continue;}
                    Attributes(end,"UId","Name");
                    Need(end.LocalName=="NameCon" && owner.LocalName=="Part" && !pins.ContainsKey(Key(end)));
                    pins.Add(Key(end),wire);
                    string pin=end.GetAttribute("Name");
                    if(pin=="out")sources++;
                    string kind=owner.GetAttribute("Name");
                    bool data=pin=="operand" && kind=="Contact" || (pin=="in1"||pin=="in2") && kind=="Eq";
                    Need((ends.Any(e=>e.LocalName=="IdentCon"))==data);
                }
                Need(operands>0 ? operands==1 && ends.Length==2 && sources==0 : sources==1);
            }
            Need(usedAccess.Count==parts.Count(p=>p.LocalName=="Access"));
            var logic=parts.Where(p=>p.LocalName=="Part").ToArray();
            foreach(var part in logic)
            {
                string kind=part.GetAttribute("Name"), id=Id(part);
                string[] expected;
                switch(kind)
                {
                    case "Contact":
                        expected=new[]{"in","out","operand"};
                        var mods=Elements(part); Need(mods.Length==0 || mods.Length==1 && mods[0].LocalName=="Negated" && mods[0].GetAttribute("Name")=="operand" && !Elements(mods[0]).Any());
                        if(mods.Length==1)Attributes(mods[0],"Name");
                        break;
                    case "Eq": expected=new[]{"pre","out","in1","in2"};CheckTemplate(part,"SrcType","Type","Int","UDInt");break;
                    case "O": expected=new[]{"in1","in2","out"};CheckTemplate(part,"Card","Cardinality","2");break;
                    case "TrCoil": expected=new[]{"in"};Need(Elements(part).Length==0);break;
                    default:throw new InvalidOperationException();
                }
                Need(expected.All(pin=>pins.ContainsKey(id+":"+pin)) && pins.Keys.Count(pin=>pin.StartsWith(id+":",StringComparison.Ordinal))==expected.Length);
            }
            var coil=logic.Single(p=>p.GetAttribute("Name")=="TrCoil");
            alternatives=Branches(Id(coil),"in").Select(path=>path.ToArray()).ToArray();
            Need(visited.Count==logic.Length-1 && alternatives.Length>0);
            expression=string.Join(" OR ",alternatives.Select(a=>{
                var text=string.Join(" AND ",a.Select(Format));
                return a.Length==0?"TRUE":alternatives.Length>1 && a.Length>1?"("+text+")":text;
            }));
        }

        private static void CheckTemplate(XmlElement part,string key,string type,params string[] values)
        {
            var children=Elements(part);
            Need(children.Length==1 && children[0].LocalName=="TemplateValue" && children[0].GetAttribute("Name")==key &&
                children[0].GetAttribute("Type")==type && !Elements(children[0]).Any() && values.Contains(children[0].InnerText));
            Attributes(children[0],"Name","Type");
        }

        private List<List<GraphTestCondition>> Branches(string id,string input)
        {
            var ends=Elements(pins[id+":"+input]);
            if(ends.Any(e=>e.LocalName=="Powerrail"))return new List<List<GraphTestCondition>>{new List<GraphTestCondition>()};
            var source=ends.Single(e=>e.LocalName=="NameCon" && e.GetAttribute("Name")=="out");
            string key=Id(source);
            Need(stack.Add(key) && stack.Count<=64);
            visited.Add(key);
            var part=nodes[key];string kind=part.GetAttribute("Name");
            List<List<GraphTestCondition>> paths;
            if(kind=="O")
            {
                paths=Branches(key,"in1");paths.AddRange(Branches(key,"in2"));
                Need(paths.Count<=16);
            }
            else
            {
                Need(kind=="Eq" || kind=="Contact");
                paths=Branches(key,kind=="Eq"?"pre":"in");
                var c=kind=="Eq"?Comparison(part):Contact(part);
                foreach(var path in paths){Need(path.Count<32);path.Add(c);}
            }
            stack.Remove(key);return paths;
        }

        private XmlElement Operand(XmlElement part,string pin)
        { return nodes[Id(Elements(pins[Id(part)+":"+pin]).Single(e=>e.LocalName=="IdentCon"))]; }

        private string Symbol(XmlElement access,bool allowLocal)
        {
            var children=Elements(access);Need(children.Length==1 && children[0].LocalName=="Symbol");
            Attributes(children[0]);
            var components=Elements(children[0]);
            Need(components.Length>=1 && components.All(c=>c.LocalName=="Component" && !Elements(c).Any() &&
                c.GetAttribute("Name")!="" && !c.GetAttribute("Name").Contains("\"") && c.Attributes.Count==1));
            string scope=access.GetAttribute("Scope"),name=components[0].GetAttribute("Name");
            if(scope=="LocalVariable"){Need(allowLocal && components.Length==1 && locals.Contains(name));return "#"+name;}
            Need(scope=="GlobalVariable");
            return string.Join(".",components.Select(c=>"\""+c.GetAttribute("Name")+"\""));
        }

        private GraphTestCondition Contact(XmlElement part)
        {
            string symbol=Symbol(Operand(part,"operand"),true);bool expected=Elements(part).Length==0;
            return new GraphTestCondition{symbol=symbol,tag=GraphTestPlans.SuggestedTag(symbol),expected=expected,type="bool",mode="observe",
                write_tag="",write_value=expected,description=usage+"，需要 "+symbol+" 为 "+(expected?"TRUE":"FALSE")+"。"};
        }

        private static int IntLiteral(XmlElement access)
        {
            var a=Elements(access);Need(a.Length==1 && a[0].LocalName=="Constant");
            Attributes(a[0]);
            var v=Elements(a[0]); short value=0;
            Need(v.Length==2 && v[0].LocalName=="ConstantType" && v[0].InnerText=="Int" && v[1].LocalName=="ConstantValue" &&
                !Elements(v[0]).Any() && !Elements(v[1]).Any() && short.TryParse(v[1].InnerText,NumberStyles.AllowLeadingSign,CultureInfo.InvariantCulture,out value));
            Attributes(v[0]);Attributes(v[1]);
            return value;
        }

        private GraphTestCondition Comparison(XmlElement part)
        {
            var a=Operand(part,"in1");var b=Operand(part,"in2");
            if(a.GetAttribute("Scope")=="LiteralConstant"){var temp=a;a=b;b=temp;}
            string symbol=Symbol(a,false),type=Elements(part)[0].InnerText.ToLowerInvariant();
            var c=new GraphTestCondition{symbol=symbol,tag=GraphTestPlans.SuggestedTag(symbol),type=type,mode="observe",write_tag=""};
            if(b.GetAttribute("Scope")=="LiteralConstant"){Need(type=="int");c.expected=IntLiteral(b);}
            else
            {
                Need(type=="udint"); c.expected_symbol=Symbol(b,false);c.expected_tag=GraphTestPlans.SuggestedTag(c.expected_symbol);
            }
            c.description=usage+"，比较 "+Format(c)+"。";return c;
        }

        internal static string Format(GraphTestCondition c)
        {
            if(c.type=="bool")return Equals(c.expected,true)?c.symbol:"NOT "+c.symbol;
            return c.symbol+" = "+(string.IsNullOrEmpty(c.expected_symbol)?Convert.ToString(c.expected,CultureInfo.InvariantCulture):c.expected_symbol);
        }

        // The enclosing store already binds the draft to the exact FB source hash. Preserve
        // user-edited tests when an earlier release displayed these same operands as opaque.
        internal static void RestoreSuggestions(GraphTestPlan original,GraphTestPlan saved)
        {
            if(saved==null || saved.edges==null)return;
            var verified=original.edges.ToDictionary(e=>e.id,StringComparer.Ordinal);
            foreach(var edge in saved.edges)
            {
                GraphTestEdge source;
                if(edge==null || edge.id==null || !verified.TryGetValue(edge.id,out source))continue;
                edge.alternatives=source.alternatives;
                if(edge.expression=="待人工绑定（包含沿、比较、计时或其他未支持指令。）" &&
                    (edge.warning??"").StartsWith("请为并联或未解析的转换选择测试条件并绑定仿真信号。",StringComparison.Ordinal) &&
                    source.expression!=edge.expression && (source.alternatives!=null || source.conditions.Any(c=>c.type=="int" || c.type=="udint")))
                {
                    edge.expression=source.expression;edge.warning=source.warning;
                }
                if(source.alternatives==null && edge.conditions!=null && edge.conditions.Length==0 && source.conditions.Length>0)
                    edge.alternatives=new[]{source.conditions};
            }
        }
    }
}
