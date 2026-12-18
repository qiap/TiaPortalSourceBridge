using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Xml;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace TiaPortalSourceBridge.Mcp
{
    // A bounded Boolean network evaluator. Each network receives the same explicit
    // entry values on both sides. There is no CPU, process image or scan scheduler.
    internal static class LadOffline
    {
        internal const string Scope = "按网络序号对齐，独立计算单次布尔逻辑。置位/复位线圈需给出原值。未模拟扫描周期、地址别名、时序、硬件或安全功能。";
        private static XmlElement[] Kids(XmlNode n) { return BlockReadable.Children(n); }
        private static string A(XmlElement e,string key) { return e.GetAttribute(key); }
        private static void Need(bool ok,string why) { if(!ok) throw new ArgumentException(why); }
        private static string Id(XmlElement e) {
            string v=A(e,"UId");
            Need(v.Length>0 && v.Length<=16 && v.All(c=>c>='0' && c<='9'),"UId 缺失或格式错误。");
            return v;
        }
        private static XmlElement Only(XmlElement e,string expected) {
            var children=Kids(e);
            Need(children.Length==1 && children[0].LocalName==expected,"预期单个 "+expected+"，发现不支持的结构。");
            return children[0];
        }
        private static string Operand(XmlElement access) {
            string scope=A(access,"Scope");
            if(scope=="LiteralConstant") {
                var constant=Only(access,"Constant");
                var parts=Kids(constant);
                Need(parts.Length==2 && parts[0].LocalName=="ConstantType" && parts[0].InnerText.Equals("Bool",StringComparison.OrdinalIgnoreCase)
                     && parts[1].LocalName=="ConstantValue","只支持 Bool 字面量。");
                bool value;
                Need(bool.TryParse(parts[1].InnerText,out value),"布尔字面量无效。");
                return value?"TRUE":"FALSE";
            }
            Need(scope=="LocalVariable" || scope=="GlobalVariable","不支持此寻址方式 "+scope);
            var names=Kids(Only(access,"Symbol"));
            Need(names.Length>0 && names.Length<=16,"符号层级无效。");
            string result=scope=="LocalVariable"?"#":"";
            foreach(var part in names) {
                string s=A(part,"Name");
                Need(part.LocalName=="Component" && s.Length>0 && !s.Any(Char.IsControl) && !part.HasAttribute("AccessModifier"),
                     "变量有未知修饰或成员。");
                if(part!=names[0]) result+=".";
                result+=s.All(c=>char.IsLetterOrDigit(c)||c=='_') && s!="TRUE" && s!="FALSE"?s:"\""+s.Replace("\"","\"\"")+"\"";
                foreach(var index in Kids(part)) {
                    Need(index.LocalName=="Access" && A(index,"Scope")=="LiteralConstant","不支持动态下标。");
                    var constant=Kids(Only(index,"Constant"));
                    int n;
                    Need(constant.Length==2 && constant[1].LocalName=="ConstantValue","下标结构无效。");
                    Need(Int32.TryParse(constant[1].InnerText,out n),"下标必须为整数。");
                    result+="["+n+"]";
                }
            }
            Need(result.Length<=160,"符号过长。");
            return result;
        }
        private sealed class Part
        {
            internal string Id, Kind, Symbol, Label, Text;
            internal bool Negated;
            internal int Card=1;
            internal readonly Dictionary<string,string> Feed=new Dictionary<string,string>();
        }
        internal sealed class Network
        {
            public int number { get; set; }
            public string title { get; set; }
            public string error { get; set; }
            public string[] inputs { get; set; }
            public string[] outputs { get; set; }
            public string[] formulas { get; set; }
            public string[] elements { get; set; }
            public string[] wires { get; set; }
            public object[] drawing { get; set; }
            private readonly Dictionary<string,Part> parts=new Dictionary<string,Part>();
            private readonly List<Part> order=new List<Part>();
            private static bool Coil(Part p) { return p.Kind=="Coil" || p.Kind=="SCoil" || p.Kind=="RCoil"; }
            private static bool Literal(string s) { return s=="TRUE" || s=="FALSE"; }
            private void AddPart(XmlElement e) {
                var p=new Part {Id=Id(e),Kind=A(e,"Name")};
                Need(e.LocalName=="Part" && (p.Kind=="Contact" || p.Kind=="O" || p.Kind=="A" || Coil(p)),
                     "未支持的指令 "+(e.LocalName=="Part"?p.Kind:e.LocalName)+" (UId "+p.Id+")");
                Need(e.Attributes.Cast<XmlAttribute>().All(a=>a.Name=="Name" || a.Name=="UId" || a.Name=="xmlns"),
                     "指令带有未建模属性 "+p.Kind);
                bool gate=p.Kind=="O" || p.Kind=="A";
                foreach(var c in Kids(e)) {
                    if(gate && c.LocalName=="TemplateValue" && A(c,"Name")=="Card" && p.Card==1) {
                        int count;
                        Need(Int32.TryParse(c.InnerText,out count) && count>=2 && count<=64,"并联端口数量无效。");
                        p.Card=count;
                    } else if(!gate && c.LocalName=="Negated" && A(c,"Name")=="operand" && !p.Negated &&
                              (p.Kind=="Contact" || p.Kind=="Coil") && Kids(c).Length==0) p.Negated=true;
                    else throw new ArgumentException("未支持的引脚或修饰 "+p.Kind+" / "+c.LocalName);
                }
                Need(!gate || p.Card>1,"逻辑门缺少输入基数。");
                p.Label="P"+(parts.Count+1);
                parts.Add(p.Id,p);
            }
            private void Wire(XmlElement wire,Dictionary<string,string> symbols,HashSet<string> used) {
                var ends=Kids(wire);
                Need(wire.LocalName=="Wire" && ends.Length>=2 && ends.Length<=128,"连线缺失或端点过多。");
                var drivers=ends.Where(x=>x.LocalName=="Powerrail" || x.LocalName=="IdentCon" ||
                    (x.LocalName=="NameCon" && A(x,"Name")=="out")).ToArray();
                Need(drivers.Length==1,"连线缺少唯一信号源，或含未支持的端口。");
                var src=drivers[0];
                bool value=src.LocalName=="IdentCon";
                string source=src.LocalName=="Powerrail"?"rail":Id(src);
                if(value) { Need(symbols.ContainsKey(source),"操作数引用无效。"); used.Add(source); }
                else if(source!="rail") Need(parts.ContainsKey(source) && !Coil(parts[source]),"不支持从线圈继续接线或悬空输出。");
                foreach(var end in ends.Where(e=>e!=src)) {
                    Need(end.LocalName=="NameCon" && parts.ContainsKey(Id(end)),"存在未识别端点。");
                    var p=parts[Id(end)];
                    string port=A(end,"Name");
                    if(value) {
                        Need(port=="operand" && p.Card==1 && p.Symbol==null,"操作数重复或连接错误。");
                        p.Symbol=symbols[source];
                    } else {
                        Need(!p.Feed.ContainsKey(port) && (p.Card==1 ? port=="in" : Enumerable.Range(1,p.Card).Any(i=>port=="in"+i)),
                             "端口重复或无法识别 "+p.Label+"."+port);
                        p.Feed.Add(port,source);
                    }
                }
            }
            private void Visit(Part p,int depth) {
                Need(depth<=64,"网络存在回路或串联深度超过 64。");
                if(p.Text!=null) return;
                var terms=new List<string>();
                int size=0;
                foreach(var pin in p.Feed.OrderBy(x=>x.Key)) {
                    if(pin.Value=="rail") {terms.Add("TRUE");continue;}
                    var prev=parts[pin.Value];Visit(prev,depth+1);
                    size+=prev.Text.Length;Need(size<4096,"逻辑表达式过大。");
                    terms.Add(prev.Text);
                }
                if(p.Card>1) p.Text="("+string.Join(p.Kind=="O"?" OR ":" AND ",terms)+")";
                else if(p.Kind=="Contact") p.Text=(terms[0]=="TRUE"?"":terms[0]+" AND ")+(p.Negated?"NOT ":"")+p.Symbol;
                else p.Text=p.Symbol+" "+(p.Kind=="SCoil"?"(S)":p.Kind=="RCoil"?"(R)":"←")+" "+
                        (p.Negated?"NOT ("+terms[0]+")":terms[0]);
                order.Add(p);
            }
            internal void Parse(XmlElement source) {
                var net=Only(source,"FlgNet");
                var sections=Kids(net);
                Need(sections.Length==2 && sections[0].LocalName=="Parts" && sections[1].LocalName=="Wires","缺少 Parts/Wires。");
                var symbols=new Dictionary<string,string>();
                var ids=new HashSet<string>();
                foreach(var e in Kids(sections[0])) {
                    Need(ids.Add(Id(e)),"网络编号重复。");
                    if(e.LocalName=="Access") symbols.Add(Id(e),Operand(e)); else AddPart(e);
                }
                Need(parts.Count>0 && parts.Count<=256 && symbols.Count<=256,"空网络或元件超过 256 个。");
                var used=new HashSet<string>();
                foreach(var w in Kids(sections[1])) { Need(ids.Add(Id(w)),"连线编号重复。");Wire(w,symbols,used); }
                Need(used.Count==symbols.Count,"存在未接入的操作数。");
                var all=Kids(sections[0]).Where(x=>x.LocalName=="Part").Select(p=>parts[Id(p)]).ToArray();
                Need(all.All(p=>p.Feed.Count==p.Card && (p.Card>1 || p.Symbol!=null)),"存在未连接输入或操作数。");
                var coils=all.Where(Coil).ToArray();
                outputs=coils.Select(p=>p.Symbol).ToArray();
                Need(outputs.Length>0 && !outputs.Any(Literal) && outputs.Distinct(StringComparer.OrdinalIgnoreCase).Count()==outputs.Length,
                    "缺少线圈、目标非法或同一线圈重复写入。");
                foreach(var p in coils) Visit(p,0);
                Need(order.Count==parts.Count,"存在未连至线圈的元件。");
                var contacts=all.Where(p=>p.Kind=="Contact" && !Literal(p.Symbol)).Select(p=>p.Symbol).ToArray();
                Need(!contacts.Intersect(outputs,StringComparer.OrdinalIgnoreCase).Any(),"同一网络读写同名变量，需核实执行顺序。");
                inputs=contacts.Concat(coils.Where(p=>p.Kind!="Coil").Select(p=>p.Symbol)).Distinct().OrderBy(x=>x,StringComparer.Ordinal).ToArray();
                Need(inputs.Length<=64 && outputs.Length<=32,"单网络输入或输出数量过多。");
                formulas=coils.Select(p=>p.Text).ToArray();
                if(order.Count<=40) drawing=order.Select(p=>(object)new {
                    id=p.Label,kind=p.Kind,symbol=p.Symbol,negated=p.Negated,
                    from=p.Feed.OrderBy(f=>f.Key).Select(f=>f.Value=="rail"?"rail":parts[f.Value].Label).ToArray()
                }).ToArray();
                elements=all.Select(p=>p.Label+" "+(p.Kind=="Contact"?(p.Negated?"常闭":"常开"):
                    p.Kind=="Coil"?(p.Negated?"反相线圈":"线圈"):p.Kind=="SCoil"?"置位":p.Kind=="RCoil"?"复位":
                    p.Kind=="O"?"并联 OR":"与门 AND")+" "+(p.Symbol??p.Card.ToString())).ToArray();
                wires=all.SelectMany(p=>p.Feed.OrderBy(k=>k.Key).Select(f=>(f.Value=="rail"?"母线":parts[f.Value].Label)+
                     " → "+p.Label+"."+f.Key)).ToArray();
            }
            internal Dictionary<string,bool> Run(Dictionary<string,bool> input) {
                var state=new Dictionary<string,bool>{{"rail",true}};
                var output=new Dictionary<string,bool>();
                foreach(var p in order) {
                    bool powered=p.Kind=="O"?p.Feed.Values.Any(k=>state[k]):p.Feed.Values.All(k=>state[k]);
                    if(p.Kind=="Contact") powered &= (Literal(p.Symbol)?p.Symbol=="TRUE":input[p.Symbol]) ^ p.Negated;
                    if(Coil(p)) output.Add(p.Symbol,p.Kind=="Coil"?powered^p.Negated:powered?p.Kind=="SCoil":input[p.Symbol]);
                    state.Add(p.Id,powered);
                }
                return output;
            }
        }

        private sealed class Block {
            internal string Name,Kind;
            internal Network[] Networks;
        }
        private static Block Read(string xml) {
            var doc=BlockReadable.Parse(xml);
            var blocks=Kids(doc.DocumentElement).Where(x=>x.LocalName.StartsWith("SW.Blocks.",StringComparison.Ordinal)).ToArray();
            Need(blocks.Length==1,"请选择只包含一个 PLC 程序块的 SimaticML XML。");
            var block=blocks[0];
            XmlNode name=block.SelectSingleNode("AttributeList/Name");
            Need(name!=null && !String.IsNullOrWhiteSpace(name.InnerText),"块名缺失。");
            var units=block.SelectNodes("ObjectList/SW.Blocks.CompileUnit").OfType<XmlElement>().ToArray();
            Need(units.Length>0 && units.Length<=256,"需有 1 至 256 个网络。");
            var list=new List<Network>();
            foreach(var unit in units) {
                var title=unit.SelectSingleNode("ObjectList/MultilingualText[@CompositionName='Title']//Text");
                var network=new Network{number=list.Count+1,title=title==null?"":title.InnerText};
                try {
                    var lang=unit.SelectSingleNode("AttributeList/ProgrammingLanguage")??block.SelectSingleNode("AttributeList/ProgrammingLanguage");
                    Need(lang!=null && lang.InnerText=="LAD","非 LAD 网络。");
                    var source=unit.SelectNodes("AttributeList/NetworkSource");
                    Need(source.Count==1,"缺少唯一的 NetworkSource。");
                    network.Parse((XmlElement)source[0]);
                } catch(ArgumentException ex) {
                    network=new Network{number=network.number,title=network.title,error=ex.Message};
                }
                list.Add(network);
            }
            return new Block{Name=name.InnerText,Kind=block.LocalName,Networks=list.ToArray()};
        }
        internal sealed class Pair {
            public int number {get;set;}
            public Network before {get;set;}
            public Network after {get;set;}
            public string[] inputs {get;set;}
            public string[] outputs {get;set;}
            public string[] changes {get;set;}
            public string error {get;set;}
        }
        private static Pair[] Pairs(Block a,Block b) {
            Need(a.Name==b.Name && a.Kind==b.Kind,"请对比同一类型和名称的程序块。");
            var results=new List<Pair>();
            for(int i=0;i<Math.Max(a.Networks.Length,b.Networks.Length);i++) {
                var x=a.Networks.ElementAtOrDefault(i); var y=b.Networks.ElementAtOrDefault(i);
                var item=new Pair{number=i+1,before=x,after=y};
                results.Add(item);
                if(x==null || y==null || x.error!=null || y.error!=null) {
                    item.error=x==null?"仅改后有此网络。":y==null?"仅改前有此网络。":
                        string.Join(" ",new[]{x.error==null?null:"改前 "+x.error,y.error==null?null:"改后 "+y.error}.Where(s=>s!=null));
                    continue;
                }
                item.inputs=x.inputs.Union(y.inputs).OrderBy(s=>s,StringComparer.Ordinal).ToArray();
                item.outputs=x.outputs.Union(y.outputs).ToArray();
                var notes=new List<string>();
                if(x.title!=y.title) notes.Add("标题 "+x.title+" → "+y.title);
                for(int k=0;k<Math.Max(x.elements.Length,y.elements.Length);k++) {
                    string left=x.elements.ElementAtOrDefault(k),right=y.elements.ElementAtOrDefault(k);
                    if(left!=right) notes.Add((left??"新增")+" → "+(right??"删除"));
                }
                notes.AddRange(x.wires.Except(y.wires).Select(s=>"移除连线 "+s));
                notes.AddRange(y.wires.Except(x.wires).Select(s=>"新增连线 "+s));
                item.changes=notes.ToArray();
            }
            return results.ToArray();
        }
        internal static object[] Differences(string before,string after) {
            if(before.IndexOf("FlgNet",StringComparison.Ordinal)<0 && after.IndexOf("FlgNet",StringComparison.Ordinal)<0)
                return null;
            return Pairs(Read(before),Read(after)).Where(p=>p.error!=null || p.changes.Length>0)
                .Select(p=>(object)new {p.number,p.error,changes=p.changes==null?null:p.changes.Take(80).ToArray(),
                    truncated=p.changes!=null && p.changes.Length>80,
                    before=p.before==null?null:p.before.formulas,after=p.after==null?null:p.after.formulas}).ToArray();
        }
        private static Dictionary<string,bool> Values(object raw,string[] allowed,bool all) {
            var map=raw as Map;
            Need(map!=null && (!all || map.Count==allowed.Length) && map.All(k=>allowed.Contains(k.Key) && k.Value is bool),
                all?"inputs 必须完整提供当前网络的全部 BOOL 输入，禁止缺项、多项或非布尔值。":"expected 必须使用改后的输出名称及布尔值。");
            return map.ToDictionary(p=>p.Key,p=>(bool)p.Value);
        }
        internal static object Analyze(string before,string after,int network,object[] cases,int limit) {
            Need(!String.IsNullOrWhiteSpace(before),"缺少改前 XML。");
            Need(limit>=1 && limit<=1024,"max_rows 范围为 1–1024。");
            Block a=Read(before);
            bool compare=after!=null;
            var pairs=Pairs(a,compare?Read(after):a);
            Need(network>=0 && network<=pairs.Length,"网络序号超出范围。");
            if(network==0) {
                Need(cases==null,"请先选择要测试的网络。");
                return new {block=a.Name,scope=Scope,compare,networks=pairs,unsupported=pairs.Count(item=>item.error!=null)};
            }
            var p=pairs[network-1];
            Need(p.error==null,"NW"+network+" 无法测试。"+p.error);
            bool exhaustive=cases==null;
            Need(!exhaustive || p.inputs.Length<=10,"自动枚举最多 10 个输入，请提供指定测试用例。");
            int count=exhaustive?1<<p.inputs.Length:cases.Length;
            Need(count>0 && count<=1024,"用例数须在 1–1024 之间。");
            var examples=new List<object>();var same=new List<object>();
            int changed=0,asserted=0,failed=0;
            for(int i=0;i<count;i++) {
                var input=new Dictionary<string,bool>();
                var expected=new Dictionary<string,bool>();
                string label=(i+1).ToString();
                if(exhaustive) {
                    for(int j=0;j<p.inputs.Length;j++) input[p.inputs[j]]=(i&(1<<j))!=0;
                } else {
                    var c=cases[i] as Map;
                    Need(c!=null && c.ContainsKey("inputs") && !c.Keys.Except(new[]{"label","inputs","expected"}).Any(),"无效用例 "+label);
                    input=Values(c["inputs"],p.inputs,true);
                    if(c.ContainsKey("label")) {label=c["label"] as string;Need(label!=null && label.Length<=100,"用例名称过长或格式不正确。");}
                    if(c.ContainsKey("expected")) {
                        expected=Values(c["expected"],p.after.outputs,false);
                        Need(expected.Count>0,"expected 不能为空。");
                        asserted++;
                    }
                }
                var x=p.before.Run(input);var y=p.after.Run(input);
                var diff=p.outputs.Where(n=>!x.ContainsKey(n)||!y.ContainsKey(n)||x[n]!=y[n]).ToArray();
                var wrong=expected.Where(k=>y[k.Key]!=k.Value).Select(k=>k.Key).ToArray();
                if(diff.Length>0) changed++;
                if(wrong.Length>0) failed++;
                var rows=wrong.Length>0 || diff.Length>0?examples:same;
                if(rows.Count<limit) rows.Add(new {index=i+1,label,inputs=input,before=x,after=y,expected,changed=diff,mismatches=wrong});
            }
            return new {block=a.Name,scope=Scope,compare,network=p,exhaustive,total=count,changed,asserted,failed,
                truncated=count>limit,rows=examples.Concat(same).Take(limit).ToArray()};
        }
    }
}
