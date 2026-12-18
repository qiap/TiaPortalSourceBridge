using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using TiaPortalSourceBridge.Configuration;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Web;

namespace TiaPortalSourceBridge.Simulation
{
    // Feedback may address a named Bool or a single bit covered by a declared input.
    internal sealed class GraphInputBindings
    {
        private readonly Dictionary<string,List<Point>> points = new Dictionary<string,List<Point>>(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<uint,List<Point>> byteInputs = new Dictionary<uint,List<Point>>();
        private static readonly Regex InputBit = new Regex(@"^%?I([0-9]+)\.([0-7])$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
        internal sealed class Point
        {
            internal string name, area, address, type;
            internal uint offset;
            internal byte bit;
            internal bool nativeBit;
            internal object ReadBit(ISimulationRuntime api,object instance)
            {
                return api.Call(api.Get(instance,"InputArea"),"ReadBit",offset,bit);
            }
            internal void Write(ISimulationRuntime api,object instance,bool value)
            {
                if (nativeBit) api.Call(api.Get(instance,"InputArea"),"WriteBit",offset,bit,value);
                else api.Call(instance,"WriteBool",name,value);
            }
        }

        private void Add(string key, Point point)
        {
            List<Point> entries;
            if (!points.TryGetValue(key,out entries)) points[key] = entries = new List<Point>();
            if (!entries.Contains(point)) entries.Add(point);
        }

        internal GraphInputBindings(IEnumerable tags)
        {
            foreach (var row in tags)
            {
                var type = row.GetType();
                string name = Convert.ToString(type.GetField("Name").GetValue(row));
                if (string.IsNullOrWhiteSpace(name)) continue;
                var point = new Point { name=name, area=SimulationTools.EnumText(type.GetField("Area").GetValue(row)) };
                Add(name,point);
                if (point.area!="Input") continue;
                point.type=SimulationTools.EnumText(type.GetField("DataType").GetValue(row));
                uint offset = Convert.ToUInt32(type.GetField("Offset").GetValue(row));
                int bit = Convert.ToInt32(type.GetField("Bit").GetValue(row));
                if (point.type!="Bool") {
                    int width=InputWidth(point.type);
                    for(int i=0;i<width && (ulong)offset+(uint)i<=uint.MaxValue;i++) {
                        uint index=offset+(uint)i;
                        List<Point> cover;
                        if (!byteInputs.TryGetValue(index,out cover)) byteInputs[index]=cover=new List<Point>();
                        cover.Add(point);
                    }
                    continue;
                }
                if (bit<0 || bit>7) continue;
                point.offset=offset;
                point.bit=(byte)bit;
                point.address = "%I"+offset.ToString(CultureInfo.InvariantCulture)+"."+bit.ToString(CultureInfo.InvariantCulture);
                Add(point.address,point);
                Add(point.address.Substring(1),point);
            }
        }

        private static int InputWidth(string type)
        {
            switch(type) {
                case "Byte":case "SInt":case "USInt":case "Char":return 1;
                case "Word":case "Int":case "UInt":case "WChar":return 2;
                case "DWord":case "DInt":case "UDInt":case "Real":case "Time":return 4;
                case "LWord":case "LInt":case "ULInt":case "LReal":case "LTime":return 8;
                default:return 1;
            }
        }

        internal Point Resolve(string tag)
        {
            const string message="反馈目标必须唯一对应已声明的仿真 Bool 输入，或输入 Byte/Word/DWord 内的一个位：";
            List<Point> found;
            tag=(tag??"").Trim();
            var address=InputBit.Match(tag);
            uint offset;List<Point> cover;
            if(address.Success && uint.TryParse(address.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out offset)) {
                string key="%I"+offset.ToString(CultureInfo.InvariantCulture)+"."+address.Groups[2].Value;
                if (byteInputs.TryGetValue(offset,out cover)) {
                    var owner=cover[0];
                    if(cover.Count!=1 || (owner.type!="Byte" && owner.type!="Word" && owner.type!="DWord") ||
                        points[owner.name].Count!=1 || points.ContainsKey(key) || points.ContainsKey(key.Substring(1)))
                        throw new InvalidOperationException(message+tag);
                    return new Point {name=owner.name,area="Input",type=owner.type,address=key,offset=offset,
                        bit=byte.Parse(address.Groups[2].Value,CultureInfo.InvariantCulture),nativeBit=true};
                }
                tag=key;
            }
            if (!points.TryGetValue(tag,out found) || found.Count!=1 || found[0].address==null ||
                points[found[0].name].Count!=1 || points[found[0].address].Count!=1)
                throw new InvalidOperationException(message+tag);
            if (byteInputs.ContainsKey(found[0].offset)) throw new InvalidOperationException(message+tag);
            return found[0];
        }

        internal string ReadName(string tag)
        {
            List<Point> found;
            return points.TryGetValue(tag,out found) && found.Count==1 && found[0].address!=null ? Resolve(tag).name : tag;
        }

        internal static bool IsInputBit(string tag) { return InputBit.IsMatch(tag); }

        internal void CheckActive(string tag)
        {
            tag=tag.Trim();
            List<Point> found;
            if (Regex.IsMatch(tag,@"^%?[IEQA](?:[XBWD])?\d+(?:\.\d+)?$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant) ||
                (points.TryGetValue(tag,out found) && found.Any(point=>point.area=="Input" || point.area=="Output")))
                throw new InvalidOperationException("活动步号必须绑定顺控的实际步号变量，不能使用 I/Q 点或其地址别名。");
        }
    }

    // A tick is driven by a real step-number sample. It never assigns the active step.
    internal sealed class GraphTestProgress
    {
        private readonly GraphTestPlan plan;
        private readonly string[] selected;
        private readonly int target;
        private List<GraphTestEdge> path;
        private int position;
        private long entered, readySince = -1;
        private readonly HashSet<string> issued = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly List<object> history = new List<object>();
        private Dictionary<string,object>[] values = new Dictionary<string,object>[0];
        internal string State = "running", Message = "正在核对本机仿真实例与活动步。";
        internal int? Current;

        internal GraphTestProgress(GraphTestPlan plan, int target, string[] selected)
        {
            this.plan=plan; this.target=target; this.selected=selected;
        }

        internal void End(string state,string message) { State=state; Message=message; }
        internal Dictionary<string,object> Report(string id)
        {
            return SimulationTools.Map("id",id,"state",State,"current_step",Current,"target_step",target,"message",Message,
                "edge_id",path!=null && position<path.Count ? path[position].id : null,
                "conditions",values,"history",history.ToArray());
        }

        private static object Typed(string type,object value)
        {
            if (type=="int") return checked((short)(int)ScenarioModel.Value("dint",value));
            return ScenarioModel.Value(type,value);
        }

        private int Active(Func<string,string,object> read)
        {
            string name=plan.active_tag.Trim();
            object active=read(name,plan.active_type);
            // GRAPH can display a manually selected, inactive step at S_NO.
            if (name.EndsWith(".S_NO",StringComparison.OrdinalIgnoreCase)) {
                string activeFlag=name.Substring(0,name.Length-4)+"S_ACTIVE";
                object confirmed=read(activeFlag,"bool");
                if (!object.Equals(confirmed,true)) {
                    values=new[]{SimulationTools.Map("symbol",activeFlag,"description","GRAPH 显示步已激活","tag",activeFlag,"expected",true,"actual",confirmed,"met",false)};
                    throw new InvalidOperationException(name+" = "+active+"，"+activeFlag+" = "+confirmed+"。请按该工站的启动或回原位流程激活顺控后再运行。");
                }
                if (!object.Equals(read(name,plan.active_type),active))
                    throw new InvalidOperationException("采样期间 GRAPH 状态变化，请重新核对活动步。");
            }
            return Convert.ToInt32(Typed(plan.active_type,active),CultureInfo.InvariantCulture);
        }

        private static Dictionary<string,object> Sample(GraphTestCondition c, Func<string,string,object> read)
        {
            var row=SimulationTools.Map("symbol",c.symbol,"description",c.description,"tag",c.tag,"expected",c.expected,"expected_tag",c.expected_tag,
                "actual",null,"met",null,"mode",c.mode,"write_tag",c.write_tag,"delay_ms",c.delay_ms);
            try
            {
                object actual=Typed(c.type,read(c.tag,c.type));
                row["actual"]=actual;
                var expected=string.IsNullOrWhiteSpace(c.expected_tag)?Typed(c.type,c.expected):Typed(c.type,read(c.expected_tag,c.type));
                row["expected"]=expected;row["met"]=Equals(actual,expected);
            }
            catch(Exception ex)
            {
                // Cooperative stop may occur between the active-step and condition reads.
                var stop=ex as OperationCanceledException;
                if (stop!=null && stop.CancellationToken.IsCancellationRequested) throw;
                row["error"]=ex.GetBaseException().Message;
            }
            return row;
        }

        internal void Tick(long elapsed,Func<string,string,object> read,Action<List<GraphTestEdge>> prepare,Action<string,bool> write)
        {
            if (State!="running") return;
            int active=Active(read);
            Current=active;
            if (path==null)
            {
                path=GraphTestPlans.Route(plan,active,target,selected);
                if (path.Any(link=>link.from==link.to))
                    throw new InvalidOperationException("所选路径包含回到同一步的转换，仅靠步号无法确认该转换已实际执行。");
                prepare(path);
                entered=elapsed;
                history.Add(SimulationTools.Map("step",active,"elapsed_ms",elapsed));
            }
            else if (position<path.Count && active==path[position].to)
            {
                history.Add(SimulationTools.Map("step",active,"elapsed_ms",elapsed));
                position++; entered=elapsed; readySince=-1; issued.Clear(); values=new Dictionary<string,object>[0];
            }
            if (position==path.Count && active==target)
            {
                End("completed","已从仿真实例回读到目标步 S"+target+"。"); return;
            }
            var edge=path[position];
            if (active!=edge.from)
            {
                End("failed","实际活动步 S"+active+" 偏离所选路径，预期 S"+edge.from+" → S"+edge.to+"。"); return;
            }
            var rows=edge.conditions.Select(c=>Sample(c,read)).ToArray();
            values=rows;
            var unread=rows.FirstOrDefault(r=>r.ContainsKey("error"));
            if (unread!=null)
            {
                End("failed","条件读取失败："+unread["description"]+"（"+unread["tag"]+"） "+unread["error"]); return;
            }
            string[] missing=rows.Where(r=>!(bool)r["met"]).Select(r=>r["description"]+"（"+r["tag"]+"，期望 "+r["expected"]+"，实际 "+r["actual"]+"）").ToArray();
            Message=missing.Length==0?"条件已满足，等待实际活动步进入 S"+edge.to+"。":"等待 "+string.Join("；",missing);
            if (elapsed-entered>=edge.timeout_ms)
            {
                End("failed", "S"+edge.from+" → S"+edge.to+" 超时。"+Message); return;
            }
            if (rows.Any(r=>(string)r["mode"]=="observe" && !(bool)r["met"]))
            {
                readySince=-1; return;
            }
            if (readySince<0) readySince=elapsed;
            for (int i=0;i<rows.Length;i++)
            {
                var c=edge.conditions[i];
                if (c.mode!="feedback" || (bool)rows[i]["met"] || issued.Contains(c.write_tag) || elapsed-readySince<c.delay_ms) continue;
                if (Active(read)!=edge.from) return;
                foreach (var guard in edge.conditions.Where(v=>v.mode=="observe"))
                {
                    var now=Sample(guard,read);
                    if (now.ContainsKey("error")) throw new InvalidOperationException("反馈前复核失败："+guard.tag+" "+now["error"]);
                    if (!(bool)now["met"]) { readySince=-1; return; }
                }
                write(c.write_tag,c.write_value);
                issued.Add(c.write_tag);
                history.Add(SimulationTools.Map("step",edge.from,"edge_id",edge.id,"elapsed_ms",elapsed,"write_tag",c.write_tag,"value",c.write_value));
            }
        }
    }

    internal sealed partial class SimulationTools
    {
        private readonly object graphRunGate = new object();
        private CancellationTokenSource graphRunCancel;
        private string graphRunId,graphProject,graphPlc,graphInstance;
        private Dictionary<string,object> graphReport;

        private object GraphRunInstance(Dictionary<string,object> args)
        {
            var instance=Owned(args);
            if (EnumText(Api.Get(instance,"OperatingState"))!="Run")
                throw new InvalidOperationException("所选受管本机仿真 CPU 未处于 RUN。");
            return instance;
        }

        private void CheckGraphCpu(object instance)
        {
            if (EnumText(Api.Get(instance,"CommunicationInterface"))!="Softbus" || EnumText(Api.Get(instance,"OperatingState"))!="Run")
                throw new InvalidOperationException("本机仿真实例已离开 Softbus 或 RUN，测试已停止。");
        }

        private void VerifyGraphDownload(Dictionary<string,object> args, object instance)
        {
            string path=Path.Combine(root,"simulation-downloads");
            string project=ProjectRouter.Normalize(Text(args,"project_path")), plc=Text(args,"plc_name");
            var manifest=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(Manifest(Text(args,"instance_name"))));
            DateTime born=DateTime.Parse(Text(manifest,"created_at_utc"),CultureInfo.InvariantCulture,DateTimeStyles.RoundtripKind).ToUniversalTime();
            if (Directory.Exists(path))
            {
                foreach (var file in new DirectoryInfo(path).EnumerateFiles("*.json").Where(f=>f.LastWriteTimeUtc>=born).OrderByDescending(f=>f.LastWriteTimeUtc))
                {
                    var receipt=json.Deserialize<Dictionary<string,object>>(File.ReadAllText(file.FullName));
                    if (Text(receipt,"instance_name")!=Text(args,"instance_name") || !Flag(receipt,"download_issued")) continue;
                    object raw;
                    var detail=receipt.TryGetValue("instance",out raw)?raw as Dictionary<string,object>:null;
                    if (detail==null || Text(detail,"instance_id")!=Convert.ToString(Api.Get(instance,"ID")) ||
                        !string.Equals(project,Text(receipt,"project_path"),StringComparison.OrdinalIgnoreCase) ||
                        !string.Equals(plc,Text(receipt,"plc"),StringComparison.OrdinalIgnoreCase) ||
                        !Flag(receipt,"downloaded") || !Flag(receipt,"ok"))
                        throw new InvalidOperationException("该受管实例最近的实际下载记录与当前工程、PLC 或实例身份不符，或下载结果尚未确认。");
                    return;
                }
            }
            // A manually loaded program has no download receipt. Verify the controller on the
            // already project-bound instance; a missing or ambiguous identity must not pass.
            var leaf=plc.Split(new[]{" / "},StringSplitOptions.RemoveEmptyEntries).Last().Trim();
            string controller=Convert.ToString(Api.Get(instance,"ControllerName"));
            if (!string.Equals(leaf,controller,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("没有此实例的下载记录，且仿真 CPU 名称（"+controller+"）与所选 PLC（"+leaf+"）不匹配。");
        }

        internal object GraphTestStart(Dictionary<string,object> args,GraphTestPlan plan,int target,string[] route)
        {
            var bound=new Dictionary<string,object>(args);
            string project=ProjectRouter.Normalize(Text(bound,"project_path")), plc=Text(bound,"plc_name"), instance=Text(bound,"instance_name");
            if (AppConfig.DetectProjectVersion(project)!="V17" || string.IsNullOrWhiteSpace(plc) || string.IsNullOrWhiteSpace(instance))
                throw new ArgumentException("请选择 V17 工程、目标 PLC 和本机受管仿真实例。");
            if (plan==null || string.IsNullOrWhiteSpace(plan.active_tag) || !new[]{"int","dint","udint"}.Contains(plan.active_type))
                throw new ArgumentException("请绑定当前 GRAPH 实例的整数活动步号。");
            string id=Text(bound,"run_id");
            if (id.Length==0) id=Guid.NewGuid().ToString("N");
            Guid guid;
            if (!Guid.TryParseExact(id,"N",out guid) && !Guid.TryParseExact(id,"D",out guid)) throw new ArgumentException("run_id 必须为 GUID。");
            lock (graphRunGate)
            {
                if (graphRunCancel!=null) throw new InvalidOperationException("已有 GRAPH 仿真测试正在运行。");
                var lease=AcquireSimulationMutation();
                var cancel=new CancellationTokenSource();
                try
                {
                    string dir=Path.Combine(root,"graph-test-runs");Directory.CreateDirectory(dir);
                    using (File.Open(Path.Combine(dir,guid.ToString("N")+".claim"),FileMode.CreateNew,FileAccess.Write,FileShare.Read)) {}
                    var runner=new GraphTestProgress(plan,target,route);
                    graphRunId=id; graphProject=project; graphPlc=plc; graphInstance=instance; graphRunCancel=cancel;
                    graphReport=runner.Report(id);
                    Task.Run(()=>RunGraphTest(bound,plan,runner,id,cancel,lease));
                    return graphReport;
                }
                catch { lease.Dispose(); cancel.Dispose(); graphRunCancel=null; throw; }
            }
        }

        private void RunGraphTest(Dictionary<string,object> bound,GraphTestPlan plan,GraphTestProgress runner,string id,CancellationTokenSource cancel,IDisposable lease)
        {
            try
            {
                var token=cancel.Token; token.ThrowIfCancellationRequested();
                if (Path.GetFileName(Path.GetDirectoryName(Api.ApiPath))!="5.0")
                    throw new InvalidOperationException("该测试需要本机 PLCSIM Advanced V5.0 API，当前为 "+Api.ApiPath);
                object instance=GraphRunInstance(bound);
                VerifyGraphDownload(bound,instance);
                Api.Call(instance,"UpdateTagList");
                var inputs=new GraphInputBindings((IEnumerable)Api.Get(instance,"TagInfos"));
                inputs.CheckActive(plan.active_tag);
                var bindings=new Dictionary<string,GraphInputBindings.Point>(StringComparer.OrdinalIgnoreCase);
                Func<string,string,object> read=(tag,type)=>{
                    token.ThrowIfCancellationRequested();
                    if (GraphInputBindings.IsInputBit(tag.Trim())) {
                        if (type!="bool") throw new ArgumentException("显式输入位只能按 Bool 读取。");
                        var point=inputs.Resolve(tag);
                        return point.nativeBit ? point.ReadBit(Api,instance) : Api.Call(instance,"ReadBool",point.name);
                    }
                    string name=inputs.ReadName(tag.Trim());
                    return type=="int"?Api.Call(instance,"ReadInt16",name):ReadValue(instance,name,type);
                };
                var clock=Stopwatch.StartNew();
                while (runner.State=="running")
                {
                    token.ThrowIfCancellationRequested();
                    CheckGraphCpu(instance);
                    runner.Tick(clock.ElapsedMilliseconds,read,edges=>{
                        foreach (var edge in edges)
                        {
                            var used=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            foreach (var c in edge.conditions.Where(c=>c.mode=="feedback"))
                            {
                                var point=inputs.Resolve(c.write_tag);
                                if (!used.Add(point.address)) throw new InvalidOperationException(edge.id+" 有多个反馈映射到同一个输入点 "+point.address+"。");
                                bindings[c.write_tag]=point;
                            }
                        }
                    },(name,value)=>{
                        lock (graphRunGate)
                        {
                            token.ThrowIfCancellationRequested();
                            instance=GraphRunInstance(bound);
                            var point=bindings[name];
                            Api.Call(instance,"UpdateTagList");
                            var refreshed=new GraphInputBindings((IEnumerable)Api.Get(instance,"TagInfos"));
                            refreshed.CheckActive(plan.active_tag);
                            var current=refreshed.Resolve(name);
                            if (current.address!=point.address || current.name!=point.name || current.type!=point.type || current.nativeBit!=point.nativeBit)
                                throw new InvalidOperationException("受管实例的输入绑定发生变化："+name);
                            inputs=refreshed;
                            if (Convert.ToInt32(read(plan.active_tag,plan.active_type))!=runner.Current)
                                throw new InvalidOperationException("写入前实际活动步已变化，已停止本次反馈。");
                            current.Write(Api,instance,value);
                        }
                    });
                    lock (graphRunGate) if (runner.State=="running") graphReport=runner.Report(id);
                    if (runner.State=="running") token.WaitHandle.WaitOne(40);
                }
            }
            catch(OperationCanceledException) { runner.End("stopped","已停止本次测试。"); }
            catch(Exception ex) { runner.End("failed",ex.GetBaseException().Message); }
            finally
            {
                lock (graphRunGate)
                {
                    if (cancel.IsCancellationRequested && runner.State=="running") runner.End("stopped","已停止本次测试。");
                    graphReport=runner.Report(id);
                    lease.Dispose(); graphRunCancel=null; cancel.Dispose();
                }
            }
        }

        internal object GraphTestStatus(Dictionary<string,object> args,bool stop)
        {
            lock(graphRunGate)
            {
                if (graphReport==null || Text(args,"run_id")!=graphRunId ||
                    !string.Equals(ProjectRouter.Normalize(Text(args,"project_path")),graphProject,StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(Text(args,"plc_name"),graphPlc,StringComparison.OrdinalIgnoreCase) || Text(args,"instance_name")!=graphInstance)
                    throw new InvalidOperationException("找不到与当前工程、PLC 和仿真实例匹配的运行记录。");
                if (stop && graphRunCancel!=null)
                {
                    graphRunCancel.Cancel();
                    var stopping=new Dictionary<string,object>(graphReport);
                    stopping["message"]="已请求停止，正在结束本次采样。";
                    return stopping;
                }
                return graphReport;
            }
        }

        internal void GraphTestShutdown()
        {
            lock(graphRunGate) if (graphRunCancel!=null) graphRunCancel.Cancel();
        }
    }
}
