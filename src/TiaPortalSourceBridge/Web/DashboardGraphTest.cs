using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Xml;
using TiaPortalSourceBridge.Configuration;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Simulation;

namespace TiaPortalSourceBridge.Web
{
    internal sealed class SavedGraphTest
    {
        public string revision { get; set; }
        public GraphTestPlan plan { get; set; }
    }

    internal sealed partial class WebServer
    {
        private readonly object graphTestGate = new object();
        private SimulationTools graphTestRuntime;

        private void CloseGraphTest()
        {
            lock (graphTestGate)
                if (graphTestRuntime != null) graphTestRuntime.GraphTestShutdown();
        }

        private static int GraphInteger(Dictionary<string,object> args, string key)
        {
            object value;
            if (!args.TryGetValue(key, out value) || !(value is int) || (int)value < 0)
                throw new ArgumentException("参数 " + key + " 必须为非负整数。");
            return (int)value;
        }

        private static SavedGraphTest LoadGraphSettings(string path, GraphTestPlan original)
        {
            if (!File.Exists(path)) return new SavedGraphTest { revision = "", plan = original };
            var saved = IndexJson.Serializer().Deserialize<SavedGraphTest>(SnapshotDiff.ReadBounded(path, 4 * 1024 * 1024));
            Guid revision;
            if (saved == null || !Guid.TryParseExact(saved.revision, "N", out revision))
                throw new IOException("已保存的条件记录无效。");
            GraphTestComparisons.RestoreSuggestions(original,saved.plan);
            GraphTestPlans.Validate(original, saved.plan);
            return saved;
        }

        // A suggested DB must declare this specific GRAPH FB as its instance type.
        private static void SuggestGraphInstance(string folder, SourceArchive archive, IndexEntry block, XmlDocument fb, GraphTestPlan draft, int sequences,bool fresh)
        {
            if (sequences!=1) return;
            var outputs=fb.SelectNodes("//*[local-name()='Interface']/*[local-name()='Sections']/*[local-name()='Section' and @Name='Output']/*[local-name()='Member']").Cast<XmlElement>().ToArray();
            if (!outputs.Any(m=>m.GetAttribute("Name")=="S_NO" && m.GetAttribute("Datatype")=="Int") ||
                !outputs.Any(m=>m.GetAttribute("Name")=="S_ACTIVE" && m.GetAttribute("Datatype")=="Bool")) return;
            string match=null;
            foreach(var db in archive.entries.Where(e=>e.kind=="plc.block" && e.language=="DB" && e.unit_name==block.unit_name && e.object_namespace==block.object_namespace)) {
                if(db.state!="ready")return;
                string xml=SnapshotDiff.ReadBounded(SnapshotDiff.Confined(folder,db.id+".xml"),8*1024*1024);
                if(xml.IndexOf("InstanceOfName",StringComparison.Ordinal)<0)continue;
                if(IndexJson.Hash(xml)!=db.content_hash)throw new IOException("背景 DB 快照指纹不匹配，请重新采集。");
                var attrs=Mcp.BlockOperations.ParseBlock(xml).SelectSingleNode("/Document/SW.Blocks.InstanceDB/AttributeList");
                if(attrs==null || attrs["InstanceOfType"]==null || attrs["InstanceOfType"].InnerText!="FB" ||
                    attrs["InstanceOfName"]==null || attrs["InstanceOfName"].InnerText!=block.name)continue;
                if(match!=null || db.name.IndexOfAny(new[]{'.','"','[',']'})>=0)return;
                match=db.name;
            }
            if(match==null)return;
            if(fresh)draft.active_tag=match+".S_NO";
            var suggestions=draft.edges.Where(e=>e.alternatives!=null).SelectMany(e=>e.alternatives).SelectMany(branch=>branch);
            if(fresh)suggestions=suggestions.Concat(draft.edges.SelectMany(e=>e.conditions));
            foreach(var condition in suggestions.Where(c=>c.symbol!=null && c.symbol.StartsWith("#",StringComparison.Ordinal)))
                condition.tag=match+"."+condition.symbol.Substring(1);
        }

        private static SavedGraphTest SaveGraphSettings(string path, GraphTestPlan original, GraphTestPlan edited, string revision)
        {
            GraphTestPlans.Validate(original, edited);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            using (var exclusive = new FileStream(path + ".lock", FileMode.OpenOrCreate, FileAccess.Write, FileShare.None)) {
                if (LoadGraphSettings(path, original).revision != revision)
                    throw new InvalidOperationException("配置已在其他窗口更新，请重新加载后再保存。");
                var saved = new SavedGraphTest { revision = Guid.NewGuid().ToString("N"), plan = edited };
                string content=IndexJson.Serializer().Serialize(saved);
                if(Encoding.UTF8.GetByteCount(content)>4*1024*1024)throw new ArgumentException("测试配置超过 4 MiB，请缩小配置。");
                string tmp = path + "." + saved.revision + ".tmp";
                try {
                    File.WriteAllText(tmp, content, new UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(tmp, path, null);
                    else File.Move(tmp, path);
                } finally { if (File.Exists(tmp)) File.Delete(tmp); }
                return saved;
            }
        }

        private bool HandleGraphTest(HttpListenerContext context, string path)
        {
            const string prefix = "/api/io/graph-test/";
            if (!path.StartsWith(prefix, StringComparison.Ordinal)) return false;
            var request = context.Request;
            var response = context.Response;
            response.Headers["Cache-Control"] = "no-store";
            string action = path.Substring(prefix.Length);
            if (request.HttpMethod != "POST") { SendJson(response,405,new { error="请使用 POST。" }); return true; }
            if (!new[]{"load","save","run","status","stop"}.Contains(action)) { SendJson(response,404,new { error="未知的 GRAPH 测试操作。" }); return true; }
            if (request.ContentLength64 < 0 || request.ContentLength64 > 4*1024*1024) { SendJson(response,413,new { error="测试配置请求超过大小限制。" }); return true; }
            try {
                var json = IndexJson.Serializer();
                var args = json.Deserialize<Dictionary<string,object>>(ReadBody(request));
                if (args == null) throw new ArgumentException("缺少测试参数。");
                string project=Text(args,"project_path"), plc=Text(args,"plc_name"), root=Path.GetDirectoryName(_configPath);
                if (string.IsNullOrWhiteSpace(plc) || !File.Exists(project) || !actionTargets.Verify(project,plc,Text(args,"target_token")))
                    throw new InvalidOperationException("请重新选择目标工程与 PLC。");
                if (PortalVersions.FromProjectPath(project)!="V17") throw new InvalidOperationException("逐步测试当前支持 V17 GRAPH 工程。");
                object result;
                if (action=="status" || action=="stop") {
                    lock (graphTestGate) {
                        if (graphTestRuntime==null) throw new InvalidOperationException("当前服务没有匹配的 GRAPH 测试记录。");
                        result=graphTestRuntime.GraphTestStatus(args,action=="stop");
                    }
                } else {
                    string archiveId=Text(args,"id"), objectId=Text(args,"object_id");
                    var archive=SourceReview.Load(root,archiveId,project,plc,false);
                    var entry=archive.entries.SingleOrDefault(e=>e.id==objectId && e.kind=="plc.block" && e.language=="GRAPH");
                    if (entry==null || archive.version!="V17") throw new ArgumentException("当前 V17 快照没有此 GRAPH 程序块。");
                    string xmlPath=SnapshotDiff.Confined(Path.Combine(root,"source-reviews"), Path.Combine(archive.id,entry.id+".xml"));
                    string xml=SnapshotDiff.ReadBounded(xmlPath,8*1024*1024);
                    if (IndexJson.Hash(xml)!=entry.content_hash) throw new IOException("GRAPH 快照源码指纹不匹配，请重新采集。");
                    int sequence=GraphInteger(args,"sequence");
                    var original=GraphTestPlans.Extract(xml,sequence);
                    string key=IndexJson.Hash(string.Join("\n",new[]{Path.GetFullPath(project).ToUpperInvariant(),plc,entry.id,entry.content_hash,sequence.ToString(System.Globalization.CultureInfo.InvariantCulture)}));
                    string settings=SnapshotDiff.Confined(root,Path.Combine("graph-test-settings",key+".json"));
                    if (action=="save") {
                        object edited;
                        if (!args.TryGetValue("plan",out edited) || !(edited is Dictionary<string,object>) || !args.ContainsKey("revision"))
                            throw new ArgumentException("缺少待保存的测试方案或版本。");
                        result=SaveGraphSettings(settings,original,json.ConvertToType<GraphTestPlan>(edited),Text(args,"revision"));
                    } else {
                        var saved=LoadGraphSettings(settings,original);
                        if (action=="load") {
                            var fb=Mcp.GraphEditor.Parse(xml);
                            int count=fb.SelectNodes("//*[local-name()='Graph']/*[local-name()='Sequence']").Count;
                            SuggestGraphInstance(Path.GetDirectoryName(xmlPath),archive,entry,fb,saved.plan,count,saved.revision.Length==0);
                            result=new {saved.plan,saved.revision,saved=saved.revision.Length!=0,sequence_count=count,entry.content_hash,archive.created_utc};
                        } else {
                            object confirm, rawRoute;
                            if (!args.TryGetValue("confirm",out confirm) || !object.Equals(confirm,true) || saved.revision.Length==0 || Text(args,"revision")!=saved.revision)
                                throw new InvalidOperationException("请保存当前版本的条件并确认仿真实例后运行。");
                            string[] route=args.TryGetValue("route",out rawRoute) ? json.ConvertToType<string[]>(rawRoute) : new string[0];
                            if (route==null || route.Length>128 || route.Any(s=>s==null || s.Length>160)) throw new ArgumentException("指定的转换路径无效。");
                            int target=GraphInteger(args,"target");
                            if (!original.steps.Any(s=>s.number==target)) throw new ArgumentException("目标步不在当前流程。");
                            lock (graphTestGate) {
                                if (shutdownRequested) throw new InvalidOperationException("看板正在退出。");
                                if (graphTestRuntime==null) graphTestRuntime=new SimulationTools(root);
                                result=graphTestRuntime.GraphTestStart(args,saved.plan,target,route);
                            }
                        }
                    }
                }
                SendJson(response,200,result);
            } catch (Exception ex) { SendJson(response,409,new {error=ex.Message}); }
            return true;
        }
    }
}
