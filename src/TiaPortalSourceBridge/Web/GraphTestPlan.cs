using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml;
using TiaPortalSourceBridge.Mcp;

namespace TiaPortalSourceBridge.Web
{
    internal sealed class GraphTestPlan
    {
        public int sequence { get; set; }
        public string active_tag { get; set; }
        public string active_type { get; set; }
        public string topology_warning { get; set; }
        public GraphTestStep[] steps { get; set; }
        public GraphTestEdge[] edges { get; set; }
    }

    internal sealed class GraphTestStep
    {
        public int number { get; set; }
        public string name { get; set; }
        public string notes { get; set; }
        public string source_notes { get; set; }
    }

    internal sealed class GraphTestEdge
    {
        public string id { get; set; }
        public int from { get; set; }
        public int to { get; set; }
        public string name { get; set; }
        public string expression { get; set; }
        public string warning { get; set; }
        public int timeout_ms { get; set; }
        public GraphTestCondition[] conditions { get; set; }
        public GraphTestCondition[][] alternatives { get; set; }
    }

    internal sealed class GraphTestCondition
    {
        public string symbol { get; set; }
        public string description { get; set; }
        public string tag { get; set; }
        public string type { get; set; }
        public string mode { get; set; }
        public object expected { get; set; }
        public string expected_tag { get; set; }
        public string expected_symbol { get; set; }
        public string write_tag { get; set; }
        public bool write_value { get; set; }
        public int delay_ms { get; set; }
    }

    internal static class GraphTestPlans
    {
        private const int MaxSteps = 512, MaxEdges = 2048, MaxRoute = 128;

        private static InvalidOperationException Invalid(string message)
        {
            return new InvalidOperationException(message);
        }

        private static IEnumerable<XmlElement> Children(XmlElement parent, string container, string element)
        {
            return parent.SelectNodes("*[local-name()='" + container + "']/*[local-name()='" + element + "']").Cast<XmlElement>();
        }

        private static int Number(XmlElement element)
        {
            int result;
            if (!int.TryParse(element.GetAttribute("Number"), NumberStyles.None, CultureInfo.InvariantCulture, out result)
                || result < 1 || result > 65535) throw Invalid("GRAPH 节点编号无效。");
            return result;
        }

        private static string Endpoint(XmlElement link, string end)
        {
            var nodes = link.SelectNodes("*[local-name()='" + end + "']/*").Cast<XmlElement>().ToArray();
            if (nodes.Length != 1) throw Invalid("GRAPH 连线的端点数不正确。");
            var node = nodes[0];
            switch (node.LocalName)
            {
                case "EndConnection": return "End";
                case "StepRef": return "S" + Number(node);
                case "TransitionRef": return "T" + Number(node);
                case "BranchRef": return "B" + Number(node);
                default: throw Invalid("无法识别 GRAPH 连线端点 " + node.LocalName + "。");
            }
        }

        private static string Comment(XmlElement owner)
        {
            var text = owner.SelectSingleNode("*[local-name()='Comment']");
            if (text == null) return "";
            var localized = text.SelectNodes(".//*[@Culture or @Lang]").Cast<XmlElement>().ToArray();
            var preferred = localized.FirstOrDefault(e => (e.GetAttribute("Culture") + e.GetAttribute("Lang"))
                .StartsWith("zh", StringComparison.OrdinalIgnoreCase)) ?? localized.FirstOrDefault();
            return (preferred ?? text).InnerText.Trim();
        }

        private static string Expression(GraphExpression tree)
        {
            switch (tree.op)
            {
                case "symbol": return tree.symbol;
                case "constant": return tree.constant == true ? "TRUE" : "FALSE";
                case "not": return "NOT " + Expression(tree.children.Single());
                case "and":
                case "or":
                    var operands = tree.children.Where(c => tree.op != "and" || c.op != "constant" || c.constant != true)
                        .Select(Expression).ToArray();
                    if (operands.Length == 0) return "TRUE";
                    return operands.Length == 1 ? operands[0] : "(" + string.Join(tree.op == "and" ? " AND " : " OR ", operands) + ")";
                default: return "待人工绑定（" + tree.reason + "）";
            }
        }

        // A conjunction of contacts has a unique set of required values. For OR/opaque expressions
        // the engineer chooses the test inputs after reading the original condition.
        private static bool CollectContacts(GraphExpression tree, List<GraphTestCondition> conditions, string usage)
        {
            if (tree.op == "constant") return tree.constant == true;
            if (tree.op == "and") return tree.children.All(c => CollectContacts(c, conditions, usage));
            bool expected = tree.op == "symbol";
            if (!expected && (tree.op != "not" || tree.children.Count != 1 || tree.children[0].op != "symbol")) return false;
            string symbol = expected ? tree.symbol : tree.children[0].symbol;
            if (!conditions.Any(c => c.symbol == symbol && Equals(c.expected, expected)))
                conditions.Add(new GraphTestCondition { symbol = symbol, tag = SuggestedTag(symbol), type = "bool", expected = expected,
                    mode = "observe", write_tag = "", write_value=expected, description = usage + "，需要 " + symbol + " 为 " + (expected ? "TRUE" : "FALSE") + "。" });
            return true;
        }

        internal static string SuggestedTag(string symbol)
        {
            if(symbol.StartsWith("#",StringComparison.Ordinal)) return "";
            // Source display quotes each component. Preserve quoting when a component itself
            // contains a dot; removing those quotes would silently address a different member.
            var parts = symbol.Substring(1, symbol.Length - 2).Split(new[] { "\".\"" }, StringSplitOptions.None);
            return parts.Any(p => p.Contains(".")) ? "" : string.Join(".", parts);
        }

        private static string OperandHints(XmlElement owner)
        {
            var names = new List<string>();
            foreach (XmlElement access in owner.SelectNodes(".//*[local-name()='Access'][*[local-name()='Symbol']]"))
            {
                var components = access.SelectNodes("*[local-name()='Symbol']/*[local-name()='Component']").Cast<XmlElement>().ToArray();
                if (components.Length==0) continue;
                string name = string.Join(".",components.Select(c=>c.GetAttribute("Name") + (c.HasChildNodes ? "[…]" : "")));
                if (access.GetAttribute("Scope")=="LocalVariable") name = "#" + name;
                if (!names.Contains(name)) names.Add(name);
                if (names.Count>=12) break;
            }
            return names.Count==0 ? "" : " 源码操作数：" + string.Join("、",names) + "。";
        }

        private static HashSet<int> AdjacentSteps(string start, ILookup<string,string> links)
        {
            var found = new HashSet<int>();
            var seen = new HashSet<string>();
            var pending = new Queue<string>();
            pending.Enqueue(start);
            while (pending.Count > 0)
            {
                var node = pending.Dequeue();
                if (!seen.Add(node)) continue;
                foreach (var next in links[node])
                {
                    if (next.StartsWith("S", StringComparison.Ordinal)) found.Add(int.Parse(next.Substring(1),CultureInfo.InvariantCulture));
                    else if (next.StartsWith("B", StringComparison.Ordinal)) pending.Enqueue(next);
                }
            }
            return found;
        }

        public static GraphTestPlan Extract(string xml, int sequence)
        {
            var doc = GraphEditor.Parse(xml);
            var engineering = doc.SelectSingleNode("/Document/Engineering/@version");
            if (engineering != null && !string.Equals(engineering.Value,"V17",StringComparison.OrdinalIgnoreCase))
                throw Invalid("自动流程测试需要来自 V17 的 GRAPH 快照。");
            GraphEditor.Inspect(doc,false);
            var sequences = doc.SelectNodes("//*[local-name()='Graph']/*[local-name()='Sequence']").Cast<XmlElement>().ToArray();
            if (sequence < 0 || sequence >= sequences.Length) throw Invalid("所选 GRAPH 顺序不存在。");
            var seq = sequences[sequence];
            var instanceBools=new HashSet<string>(doc.SelectNodes("//*[local-name()='Interface']/*[local-name()='Sections']/*[local-name()='Section' and (@Name='Input' or @Name='Output' or @Name='Static')]/*[local-name()='Member' and @Datatype='Bool']").Cast<XmlElement>().Select(m=>m.GetAttribute("Name")),StringComparer.Ordinal);
            var steps = Children(seq,"Steps","Step").Select(s => {
                var notes = new List<string>();
                string text = Comment(s);
                if (text.Length != 0) notes.Add(text);
                foreach (var condition in s.SelectNodes("*[local-name()='Interlocks' or local-name()='Supervisions']/*").Cast<XmlElement>())
                {
                    string kind = condition.LocalName == "Interlock" ? "步内互锁" : "步内监视";
                    notes.Add(kind + "：" + Expression(GraphMonitor.ParseCondition(condition)));
                }
                return new GraphTestStep {number=Number(s), name=s.GetAttribute("Name"), source_notes=string.Join("\n",notes), notes=""};
            }).ToArray();
            if (steps.Length > MaxSteps) throw Invalid("首版支持每个顺序最多 512 个步。");
            var warnings = new HashSet<string>();
            var connections = Children(seq, "Connections", "Connection").ToArray();
            foreach (var connection in connections)
            {
                var link = connection.SelectSingleNode("*[local-name()='LinkType']");
                if (link == null || (link.InnerText != "Direct" && link.InnerText != "Jump"))
                    warnings.Add("顺序含未知连线类型，无法确认转换路径。");
            }
            var links = connections.Select(c => new { a = Endpoint(c,"NodeFrom"), b = Endpoint(c,"NodeTo") }).ToArray();
            if (links.Length > 8192) throw Invalid("GRAPH 连线超过读取上限。");
            var outgoing = links.ToLookup(c => c.a, c => c.b);
            var incoming = links.ToLookup(c => c.b, c => c.a);
            if (Children(seq,"Steps","Step").Count(s=>s.GetAttribute("Init")=="true")>1)
                warnings.Add("顺序含多个同时激活的初始步。");
            if (Children(seq,"Branches","Branch").Any(b => !new[]{"AltBegin","AltEnd"}.Contains(b.GetAttribute("Type"))))
                warnings.Add("顺序含并行或未知分支，单个活动步号无法证明所有分支的状态。");
            var edges = new List<GraphTestEdge>();
            foreach (var t in Children(seq,"Transitions","Transition"))
            {
                string tid = "T" + Number(t);
                var sources = AdjacentSteps(tid,incoming);
                var destinations = AdjacentSteps(tid,outgoing);
                if (sources.Count == 0 || (destinations.Count == 0 && !outgoing[tid].Contains("End")))
                    warnings.Add(tid + " 的连接不完整。");
                var tree = GraphMonitor.ParseCondition(t,instanceBools);
                foreach (int from in sources.OrderBy(n => n))
                foreach (int to in destinations.OrderBy(n => n))
                {
                    if (edges.Count == MaxEdges) throw Invalid("GRAPH 连接路径超过 2048 条。");
                    string name = tid + " " + t.GetAttribute("Name");
                    string comment = Comment(t);
                    string use = comment.Length > 0 ? comment : "允许 S" + from + " 经 " + tid + " 进入 S" + to;
                    var conditions = new List<GraphTestCondition>();
                    bool known = CollectContacts(tree,conditions,use);
                    if (!known) conditions.Clear();
                    var comparison=known?null:GraphTestComparisons.TryRead(t,instanceBools,use);
                    var choices=comparison==null?null:comparison.alternatives;
                    if (choices!=null && choices.Length==1) { conditions.AddRange(choices[0]);known=true; }
                    if (t.GetAttribute("IsMissing") == "true") warnings.Add(tid + " 被标记为缺失。");
                    edges.Add(new GraphTestEdge { id="S"+from+"-"+tid+"-S"+to, from=from, to=to, name=name,
                        expression=comparison==null?Expression(tree):comparison.expression, alternatives=choices!=null && choices.Length>1?choices:null,
                        warning=known ? "" : choices!=null?"并联转换：任选一个完整分支作为本次测试条件。":"请为并联或未解析的转换选择测试条件并绑定仿真信号。" + OperandHints(t),
                        timeout_ms=5000, conditions=conditions.ToArray() });
                }
            }
            return new GraphTestPlan {sequence=sequence, active_tag="", active_type="int",
                topology_warning=string.Join(" ",warnings.OrderBy(w=>w)),steps=steps,edges=edges.ToArray()};
        }

        private static void Text(string text, int maxLength, string field)
        {
            if (text != null && (text.Length > maxLength || text.IndexOf('\0') >= 0))
                throw Invalid(field + " 长度或格式无效。");
        }

        public static void Validate(GraphTestPlan original, GraphTestPlan edited)
        {
            if (edited == null || edited.sequence != original.sequence || edited.steps == null || edited.edges == null
                || edited.steps.Length != original.steps.Length || edited.edges.Length != original.edges.Length
                || edited.topology_warning != original.topology_warning)
                throw Invalid("GRAPH 顺序或连接结构已变化，请重新读取快照。");
            Text(edited.active_tag,512,"活动步变量");
            if (!new[]{"int","dint","udint"}.Contains(edited.active_type)) throw Invalid("活动步类型需要 int、dint 或 udint。");
            var steps = original.steps.ToDictionary(s => s.number);
            foreach (var step in edited.steps)
            {
                GraphTestStep source;
                if (step==null || !steps.TryGetValue(step.number,out source) || step.name != source.name || step.source_notes != source.source_notes)
                    throw Invalid("步标识或源码信息与快照不一致。");
                steps.Remove(step.number);
                Text(step.notes,2048,"步说明");
            }
            var edges = original.edges.ToDictionary(e => e.id,StringComparer.Ordinal);
            foreach (var edge in edited.edges)
            {
                GraphTestEdge source;
                if (edge==null || edge.id==null || !edges.TryGetValue(edge.id,out source) || edge.from!=source.from || edge.to!=source.to
                    || edge.name!=source.name || edge.expression!=source.expression || edge.warning!=source.warning)
                    throw Invalid("转换身份或源码表达式与快照不一致。");
                edges.Remove(edge.id);
                if (edge.timeout_ms<20 || edge.timeout_ms>300000 || edge.conditions==null || edge.conditions.Length>32)
                    throw Invalid(edge.id+" 请设置 20–300000 ms 超时，最多配置 32 项条件。");
                foreach (var c in edge.conditions)
                {
                    if (c==null || !new[]{"observe","feedback"}.Contains(c.mode)
                        || !new[]{"bool","int","dint","udint","real","time"}.Contains(c.type) || c.delay_ms<0 || c.delay_ms>edge.timeout_ms)
                        throw Invalid(edge.id+" 条件类型、模式或延时无效。");
                    Text(c.symbol,512,"来源"); Text(c.tag,512,"观察变量"); Text(c.write_tag,512,"反馈变量"); Text(c.description,2048,"条件作用");
                    Text(c.expected_tag,512,"比较变量");Text(c.expected_symbol,512,"比较操作数");
                    if (!string.IsNullOrWhiteSpace(c.expected_tag) && (c.type!="udint" || c.expected!=null))
                        throw Invalid("变量对比需要 UDInt 类型，不能同时设置固定期望值。");
                    if (c.expected != null) ValidateValue(c);
                }
            }
        }

        private static void ValidateValue(GraphTestCondition c)
        {
            if (c.type=="int")
            {
                var number = (int)Simulation.ScenarioModel.Value("dint",c.expected);
                if (number < short.MinValue || number > short.MaxValue) throw Invalid("Int 条件应在 -32768 到 32767 范围内。");
            }
            else Simulation.ScenarioModel.Value(c.type,c.expected);
        }

        private static void Runnable(GraphTestPlan plan, GraphTestEdge edge)
        {
            if (edge.conditions.Length == 0 && (!string.IsNullOrEmpty(edge.warning) || edge.expression != "TRUE"))
                throw Invalid(edge.id+" 缺少已确认的测试条件。");
            var writes = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var condition in edge.conditions)
            {
                if (string.IsNullOrWhiteSpace(condition.tag) || (condition.expected==null && string.IsNullOrWhiteSpace(condition.expected_tag)) || string.IsNullOrWhiteSpace(condition.description))
                    throw Invalid(edge.id+" 有未填写的仿真变量、期望值或条件作用。");
                if (condition.mode=="feedback" && (string.IsNullOrWhiteSpace(condition.write_tag)
                    || string.Equals(plan.active_tag.Trim(),condition.write_tag.Trim(),StringComparison.OrdinalIgnoreCase)
                    || !writes.Add(condition.write_tag.Trim())))
                    throw Invalid(edge.id+" 反馈目标缺失、重复或指向活动步变量。");
            }
        }

        public static List<GraphTestEdge> Route(GraphTestPlan p, int from, int target, string[] route)
        {
            if (p == null || !p.steps.Any(s=>s.number==from) || !p.steps.Any(s=>s.number==target))
                throw Invalid("当前步或目标步未在所选顺序中找到。");
            if (!string.IsNullOrEmpty(p.topology_warning)) throw Invalid(p.topology_warning);
            if (string.IsNullOrWhiteSpace(p.active_tag)) throw Invalid("请先绑定当前 GRAPH 实例的活动步号。");
            var result=new List<GraphTestEdge>();
            if (route!=null && route.Length>0)
            {
                if (route.Length>MaxRoute) throw Invalid("一次最多运行 128 个转换。");
                var lookup=p.edges.ToDictionary(e=>e.id,StringComparer.Ordinal);
                int current=from;
                foreach(string id in route)
                {
                    GraphTestEdge edge;
                    if (current==target || id==null || !lookup.TryGetValue(id,out edge) || edge.from!=current)
                        throw Invalid("所选路径与实际活动步或转换连接不一致。");
                    result.Add(edge); current=edge.to;
                }
                if(current!=target) throw Invalid("所选路径没有抵达目标步。");
            }
            else if(from!=target)
            {
                var incoming=p.edges.ToLookup(e=>e.to);
                var reachable=new HashSet<int>{target};
                var work=new Queue<int>();work.Enqueue(target);
                while(work.Count>0)foreach(var edge in incoming[work.Dequeue()])if(reachable.Add(edge.from))work.Enqueue(edge.from);
                var outgoing=p.edges.Where(e=>reachable.Contains(e.to)).ToLookup(e=>e.from);
                var path=new List<GraphTestEdge>();
                var seen=new HashSet<int>{from};
                int attempts=0, paths=0;
                Action<int> visit=null;
                visit=current=>{
                    if (++attempts>8192 || path.Count>MaxRoute) throw Invalid("路径较复杂，请明确选择目标路径。");
                    if (current==target)
                    {
                        if (++paths>1) throw Invalid("通往目标步存在多条路径，请选择要测试的分支。");
                        result.AddRange(path);return;
                    }
                    foreach (var edge in outgoing[current])
                    {
                        if (!seen.Add(edge.to)) continue;
                        path.Add(edge);visit(edge.to);path.RemoveAt(path.Count-1);seen.Remove(edge.to);
                    }
                };
                visit(from);
                if (paths==0) throw Invalid("从当前步找不到到达目标步的路径。");
            }
            foreach (var edge in result) Runnable(p,edge);
            return result;
        }
    }
}
