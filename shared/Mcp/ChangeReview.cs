using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed class ReviewSource
    {
        public string name, group, before, after;
    }

    // Dashboard decisions do not call engineering APIs. A write must still pass the
    // original confirmation, live target validation and no-replay guards.
    internal static class ChangeReview
    {
        private sealed class Record {
            public string id, project, plc, tool, signature, created, body_hash, options;
            public string[] blocks;
        }
        private sealed class Decision {
            public string fingerprint, state, decided;
        }
        private static JavaScriptSerializer Json() { return new JavaScriptSerializer{MaxJsonLength=32*1024*1024}; }
        private static string Hash(string text) {
            using(var sha=SHA256.Create()) return BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(text))).Replace("-","");
        }
        internal static string Root(string config) {
            var parent=new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(config)));
            if(parent.Parent!=null && parent.Parent.Parent!=null && parent.Name.Equals("v21",StringComparison.OrdinalIgnoreCase)
                && parent.Parent.Name.Equals("engines",StringComparison.OrdinalIgnoreCase)) parent=parent.Parent.Parent;
            return Path.Combine(parent.FullName,"logs","ai-review");
        }
        private static void Check(bool ok,string message) { if(!ok) throw new InvalidOperationException(message); }
        private static string Key(string id) {
            Guid value;
            if(!Guid.TryParseExact(id,"N",out value)||value==Guid.Empty) throw new ArgumentException("审批编号格式无效。");
            return value.ToString("N");
        }
        private static string FileAt(string root,string id,string suffix) {
            string path=Path.Combine(root,Key(id)+suffix);
            foreach(string entry in new[]{Path.GetDirectoryName(root),root,path}) {
                try { Check((File.GetAttributes(entry)&FileAttributes.ReparsePoint)==0,"审批存储路径不支持链接。"); }
                catch(FileNotFoundException){}catch(DirectoryNotFoundException){}
            }
            return path;
        }
        private static void WriteOnce(string path,string content) {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
            try {
                using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                using(var writer=new StreamWriter(stream,new UTF8Encoding(false))) writer.Write(content);
                File.Move(temp,path);
            } finally { if(File.Exists(temp)) File.Delete(temp); }
        }
        private static string Read(string path,int limit) {
            var file=new FileInfo(path);
            Check(file.Exists && file.Length>0 && file.Length<=limit,"审批记录不存在或大小超限。");
            return File.ReadAllText(path,new UTF8Encoding(false,true));
        }
        private static string Scope(string root,string project,string plc) {
            Check(!String.IsNullOrWhiteSpace(project) && Path.IsPathRooted(project) && !String.IsNullOrWhiteSpace(plc),"需明确工程与 PLC。");
            string key=Hash(Path.GetFullPath(project).ToUpperInvariant()+"\0"+plc.ToUpperInvariant()).Substring(0,32);
            return FileAt(root,key,".required");
        }
        internal static bool Enabled(string root,string project,string plc) { return File.Exists(Scope(root,project,plc)); }
        internal static void SetPolicy(string root,string project,string plc,bool enabled) {
            string path=Scope(root,project,plc);
            if(enabled && !File.Exists(path)) WriteOnce(path,"1");
            if(!enabled && File.Exists(path)) File.Delete(path);
        }
        internal static bool Required(string root,string project,string plc,bool requested,string id) {
            return requested || Enabled(root,project,plc) || (!string.IsNullOrEmpty(id) && Exists(root,id));
        }
        internal static bool Exists(string root,string id) { return File.Exists(FileAt(root,id,".plan")); }
        internal static Map Create(string root,string id,string project,string plc,string tool,string signature,
                                   ReviewSource[] sources,string options) {
            Scope(root,project,plc);
            Check(signature.Length==64 && sources.Length>0 && sources.Length<=50,"审批方案内容无效。");
            string body=Json().Serialize(sources);
            Check(Encoding.UTF8.GetByteCount(body)<=16*1024*1024,"本次审批的前后源码合计超过 16 MiB，请拆分批次。");
            var plan=new Record{id=Key(id),project=Path.GetFullPath(project),plc=plc,tool=tool,signature=signature,
                created=DateTime.UtcNow.ToString("o"),blocks=sources.Select(s=>s.name).ToArray(),body_hash=Hash(body),options=options};
            string text=Json().Serialize(plan);
            Check(Encoding.UTF8.GetByteCount(text)<65536,"审批清单过大。");
            WriteOnce(FileAt(root,id,".sources"),body);
            WriteOnce(FileAt(root,id,".plan"),text);
            return Query(root,project,plc,id);
        }
        private static Record Load(string root,string project,string plc,string id,out string fingerprint) {
            string text=Read(FileAt(root,id,".plan"),65536);
            var plan=Json().Deserialize<Record>(text);
            Check(plan!=null && plan.id==Key(id) && plan.plc==plc &&
                String.Equals(plan.project,Path.GetFullPath(project),StringComparison.OrdinalIgnoreCase),"审批记录与目标工程或 PLC 不匹配。");
            fingerprint=Hash(text);
            return plan;
        }
        private static string State(string root,string id,string hash,out string at) {
            at="";
            string decision=FileAt(root,id,".decision");
            if(!File.Exists(decision)) return "pending";
            var result=Json().Deserialize<Decision>(Read(decision,2048));
            Check(result!=null && result.fingerprint==hash && (result.state=="approved" || result.state=="rejected"),"审批回执与方案不匹配。");
            at=result.decided;
            return File.Exists(FileAt(root,id,".used"))?"consumed":result.state;
        }
        internal static Map Query(string root,string project,string plc,string id) {
            string fp,at;
            var p=Load(root,project,plc,id,out fp);
            string state=State(root,id,fp,out at);
            return new Map{{"id",p.id},{"tool",p.tool},{"plc_name",p.plc},{"blocks",p.blocks},{"created",p.created},
                {"fingerprint",fp},{"state",state},{"decided",at},{"options",p.options},{"automatic",false}};
        }
        internal static Map[] List(string root,string project,string plc) {
            Scope(root,project,plc);
            if(!Directory.Exists(root)) return new Map[0];
            var list=new List<Map>();
            foreach(var file in new DirectoryInfo(root).EnumerateFiles("*.plan").OrderByDescending(x=>x.LastWriteTimeUtc)) {
                string id=Path.GetFileNameWithoutExtension(file.Name);
                Guid parsed;
                if(!Guid.TryParseExact(id,"N",out parsed)) continue;
                var plan=Json().Deserialize<Record>(Read(FileAt(root,id,".plan"),65536));
                if(plan!=null && plan.plc==plc && String.Equals(plan.project,Path.GetFullPath(project),StringComparison.OrdinalIgnoreCase))
                    list.Add(Query(root,project,plc,id));
                if(list.Count>=100) break;
            }
            return list.ToArray();
        }
        internal static ReviewSource[] Sources(string root,string project,string plc,string id,string fingerprint) {
            string fp;
            var plan=Load(root,project,plc,id,out fp);
            Check(fp==fingerprint,"方案已改变，请重新审查。");
            string body=Read(FileAt(root,id,".sources"),16*1024*1024);
            Check(Hash(body)==plan.body_hash,"审批源码指纹不一致，请重新预检。");
            return Json().Deserialize<ReviewSource[]>(body);
        }
        internal static Map Decide(string root,string project,string plc,string id,string fingerprint,bool approve) {
            Sources(root,project,plc,id,fingerprint);
            string ignored;
            Check(State(root,id,fingerprint,out ignored)=="pending","方案已有审批结果，请刷新。");
            var decision=new Decision{fingerprint=fingerprint,state=approve?"approved":"rejected",decided=DateTime.UtcNow.ToString("o")};
            WriteOnce(FileAt(root,id,".decision"),Json().Serialize(decision));
            return Query(root,project,plc,id);
        }
        internal static void Ready(string root,string project,string plc,string id,string tool) {
            var row=Query(root,project,plc,id);
            Check(Equals(row["state"],"approved") && Equals(row["tool"],tool),"需要本机看板审批通过的未使用方案。当前状态 "+row["state"]+"。");
        }
        internal static void Claim(string root,string project,string plc,string id,string tool,string actual) {
            string fp;
            var plan=Load(root,project,plc,id,out fp);
            Ready(root,project,plc,id,tool);
            Check(actual==plan.signature,"目标、内容或执行参数已改变，请重新预检和审批。");
            Sources(root,project,plc,id,fp);
            WriteOnce(FileAt(root,id,".used"),DateTime.UtcNow.ToString("o"));
        }
        internal static Map Graph(string root,string project,string plc,Map args,string beforeHash,string afterHash,
                                  string backup,string compile,string before,string after,bool dry) {
            string id=args.ContainsKey("review_id")?Convert.ToString(args["review_id"]):"";
            if(args.ContainsKey("require_approval") && !(args["require_approval"] is bool))
                throw new ArgumentException("require_approval 必须是布尔值。");
            bool requested=args.ContainsKey("require_approval") && Equals(args["require_approval"],true);
            if(!requested && id=="" && !Enabled(root,project,plc)) return null;
            if(beforeHash==afterHash) {
                if(!dry) throw new InvalidOperationException("GRAPH 内容未变化，无需写入。");
                return null;
            }
            if(backup=="skip") throw new InvalidOperationException("审批流程要求保留备份。");
            Func<string,string> get=k=>args.ContainsKey(k)?Convert.ToString(args[k]):"";
            string name=get("block_name"),group=get("group_path"),unit=get("unit_name");
            string signature=Signature(name,group,unit,beforeHash,afterHash,backup,compile,get("patches_json"));
            if(dry) return Create(root,Guid.NewGuid().ToString("N"),project,plc,"tia_update_graph",signature,
                new[]{new ReviewSource{name=name,group=group,before=before,after=after}},
                "GRAPH · "+unit+" · 编译范围 "+compile+" · 不保存");
            Check(id.Length>0 && get("expected_hash")==beforeHash,"需传入已审批的 review_id 和原始 expected_hash。");
            Claim(root,project,plc,id,"tia_update_graph",signature);
            return null;
        }
        internal static string Signature(params string[] fields) {return Hash(Json().Serialize(fields));}
    }
}
