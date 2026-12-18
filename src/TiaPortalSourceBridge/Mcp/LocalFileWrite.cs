using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;
using System.Xml;
using TiaPortalSourceBridge.Openness;
using TiaPortalSourceBridge.Indexing;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private static Dictionary<string,object> LocalFilesDefinition()
        {
            var file = ObjectSchema(new[] { "file_path", "block_name", "group_path" },
                Property("file_path", StringProperty("运行桥接服务的电脑上的本地绝对路径，UTF-8 .xml 或 .scl，每个文件一个块。")),
                Property("block_name", StringProperty("与文件内声明完全相同的符号名。")),
                Property("group_path", StringProperty("已有目标组，根组填 /。")),
                Property("create_new", BooleanProperty("仅创建新块时显式设为 true，默认仅覆盖已有同名块。")));
            return Tool("tia_import_local_files",
                "V16–V20 本机 XML/SCL 快速导入。先预检再用原 items、返回的 expected_signature 和 bridge_operation_id、dry_run=false、confirm=true 提交。全批备份，按给定顺序导入，一次 PLC 编译，逐块回读。失败可能部分写入，不自动保存、下载或重放。",
                ObjectSchema(new[] { "project_path", "plc_name", "items" },
                    Property("project_path", StringProperty("本机离线工程绝对路径。")),
                    Property("plc_name", StringProperty("目标 PLC。")),
                    Property("items", Dict("type","array","minItems",1,"maxItems",50,"items",file)),
                    Property("require_approval", BooleanProperty("设为 true 将本次预检提交本机看板审批。审批后仍需原编号、指纹并显式确认。")),
                    Property("dry_run", BooleanProperty("默认 true，仅预检并返回本次方案指纹。")),
                    Property("expected_signature", StringProperty("预检返回的指纹，覆盖工程、PLC、路径、文件内容和原块。")),
                    Property("bridge_operation_id", StringProperty("预检返回的唯一操作编号。超时先核对日志，禁止换号重试。")),
                    Property("confirm", BooleanProperty("确认写入离线工程。"))), false, true, false);
        }

        private Dictionary<string,object> ImportLocalFiles(Dictionary<string,object> args,
            BlockOperations ops, string backupRoot, Func<CompileSummary> compile)
        {
            bool preview = !args.ContainsKey("dry_run") || Equals(args["dry_run"], true);
            if (!preview && (!Equals(args["dry_run"], false) || !Equals(Value(args,"confirm"), true)))
                throw new ArgumentException("提交必须提供布尔值 dry_run=false、confirm=true。");
            var project = StringArg(args, "project_path");
            if (string.IsNullOrWhiteSpace(project) || !Path.IsPathRooted(project) || string.IsNullOrWhiteSpace(StringArg(args,"plc_name")))
                throw new ArgumentException("必须指定 project_path 和 plc_name。");
            Guid operation;
            if (preview) operation = Guid.NewGuid();
            else if (!Guid.TryParse(StringArg(args,"bridge_operation_id"), out operation) || operation == Guid.Empty)
                throw new ArgumentException("提交需要预检返回的 bridge_operation_id。");
            var timer = Stopwatch.StartNew();
            var files = LocalBlockFile.Load(Value(args,"items") as object[]);
            PendingBlockIndex pending = null;
            var payload = ops.RunLocalFiles(files, project, backupRoot, compile, preview,
                operation.ToString("N"), StringArg(args,"expected_signature"), timer,
                owner => pending = BeginBlockIndex(project, owner, files),
                ChangeReview.Root(_configPath),BoolArg(args,"require_approval",false));
            bool ok = Equals(payload["ok"],true);
            if (!preview)
            {
                payload["index_update"] = FinishBlockIndex(pending, files, ok);
                var timings=(Dictionary<string,double>)payload["timings_ms"];
                timings["with_index"]=timer.Elapsed.TotalMilliseconds;
            }
            return ToolResult(!ok ? "本地导入需核查，可能部分写入。请查看 batch 中的逐项结果、备份及日志，勿重放。"
                : preview ? "预检通过，未写入。提交时使用原文件清单和本次签名、操作编号。"
                : "导入、统一编译和逐块回读通过。未保存、未下载。", !ok, payload);
        }
    }

    // Each file is read exactly once per call. Submission uses only these in-memory
    // snapshots. Replacing a file after preflight cannot change what gets imported.
    internal sealed class LocalBlockFile
    {
        internal string PathName, Text, SourceHash, Kind, Number;
        internal bool IsScl, Create;
        internal XmlBatchItem Item;
        internal string VerifiedXml, SourceStamp;
        internal IndexEntry Target;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false,true);
        private const int MaxBytes = 32 * 1024 * 1024;

        internal static LocalBlockFile[] Load(object[] rows)
        {
            if (rows == null || rows.Length < 1 || rows.Length > 50)
                throw new ArgumentException("items 应包含 1～50 个本地文件。");
            int remaining = MaxBytes;
            var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var files = new List<LocalBlockFile>();
            foreach (var row in rows)
            {
                var map = row as Dictionary<string,object>;
                if (map == null || map.Keys.Except(new[] {"file_path","block_name","group_path","create_new"}).Any())
                    throw new ArgumentException("文件清单字段无效。");
                Func<string,string> get = key => map.ContainsKey(key) ? map[key] as string : null;
                string name = get("block_name"), group = get("group_path"), path = get("file_path");
                if (string.IsNullOrWhiteSpace(name) || !names.Add(name) || string.IsNullOrWhiteSpace(group))
                    throw new ArgumentException("必须明确指定唯一块名和目标组，根组填 /。");
                if (map.ContainsKey("create_new") && !(map["create_new"] is bool))
                    throw new ArgumentException("create_new 必须是布尔值。");
                if (path == null || !Regex.IsMatch(path, @"^[A-Za-z]:[\\/]") || path.IndexOf(':',2) >= 0)
                    throw new ArgumentException("仅接受本机磁盘上的文件绝对路径。");
                path = Path.GetFullPath(path);
                string ext = Path.GetExtension(path).ToLowerInvariant();
                if ((ext != ".scl" && ext != ".xml") || new DriveInfo(Path.GetPathRoot(path)).DriveType != DriveType.Fixed)
                    throw new ArgumentException("仅接受本机固定磁盘上的 .xml 或 .scl 文件。");
                for (string p = path; p != null; p = Path.GetDirectoryName(p))
                    if ((File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0)
                        throw new IOException("不接受链接或重解析路径。");
                byte[] bytes;
                using (var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (stream.Length < 1 || stream.Length > remaining)
                        throw new InvalidDataException("文件为空或文件合计超过 32 MiB。");
                    bytes = new byte[(int)stream.Length];
                    for (int pos = 0; pos < bytes.Length;)
                    {
                        int count = stream.Read(bytes,pos,bytes.Length-pos);
                        if (count <= 0) throw new EndOfStreamException();
                        pos += count;
                    }
                }
                remaining -= bytes.Length;
                string text = Utf8.GetString(bytes).TrimStart('\uFEFF');
                if (text.Contains("\0")) throw new InvalidDataException("文件应为 UTF-8 文本。");
                var file = new LocalBlockFile {
                    PathName=path, Text=text, SourceHash=XmlBatch.Hash(text), IsScl=ext==".scl",
                    Create=map.ContainsKey("create_new") && Equals(map["create_new"], true),
                    Item=new XmlBatchItem { block_name=name, group_path=PathTools.NormalizeGroupPath(group),
                        status="pending", verification="not_run" }
                };
                file.Validate();
                files.Add(file);
            }
            return files.ToArray();
        }

        // TIA indents BEGIN bodies and inserts empty lines during GenerateSource.
        // Preserve case, tokens, comments, quoted strings and whitespace within a line.
        internal static bool SameScl(string requested, string actual)
        {
            Func<string,IEnumerable<string>> lines = text=>text.Split(new[] {'\r','\n'},StringSplitOptions.RemoveEmptyEntries)
                .Select(s=>s.Trim(' ','\t')).Where(s=>s.Length!=0);
            return lines(requested).SequenceEqual(lines(actual),StringComparer.Ordinal);
        }

        private void Validate()
        {
            var entry = new ManifestEntry { Name=Item.block_name, Kind="Block", Format=IsScl ? "SCL" : "XML" };
            PlcManifestVerification.ValidateIdentity(entry,Text);
            if (IsScl)
            {
                // Only accept one complete exported unit. Do not treat a declaration
                // inside a comment or string as the target of an overwrite.
                string code = Regex.Replace(Text, @"//[^\r\n]*|/\*[\s\S]*?\*/|\(\*[\s\S]*?\*\)|'(?:\$[\s\S]|''|[^'$])*'|""(?:\$[\s\S]|[^""$])*""",
                    m => m.Value[0]=='/' || m.Value[0]=='(' ? " " : m.Value[0]=='\'' ? "''" : m.Value);
                var head = Regex.Match(code, @"^\s*(FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK)\s+(?:""([^""]+)""|([A-Za-z_]\w*))(?=\s|:|$)", RegexOptions.IgnoreCase);
                string keyword = head.Groups[1].Value.ToUpperInvariant();
                if (!head.Success || (head.Groups[2].Success ? head.Groups[2].Value : head.Groups[3].Value) != Item.block_name ||
                    !Regex.IsMatch(code, @"\bEND_" + keyword + @"\s*;?\s*\z", RegexOptions.IgnoreCase) ||
                    Regex.Matches(Regex.Replace(code,@"""[^""]*"""," "), @"\b(?:END_)?(?:FUNCTION_BLOCK|FUNCTION|ORGANIZATION_BLOCK|DATA_BLOCK|TYPE)\b",RegexOptions.IgnoreCase).Count != 2)
                    throw new ArgumentException("每个 SCL 文件只允许一个同名 FC、FB 或 OB 完整声明。");
                Kind = keyword=="FUNCTION" ? "SW.Blocks.FC" : keyword=="FUNCTION_BLOCK" ? "SW.Blocks.FB" : "SW.Blocks.OB";
                return;
            }
            XmlDocument doc = BlockOperations.ParseBlock(Text);
            BlockOperations.ValidateCompileUnitOrder(doc);
            if (doc.SelectSingleNode("//*[local-name()='Graph']") != null) GraphEditor.ValidateDocument(doc);
            XmlNode block = doc.SelectSingleNode("/Document/*[starts-with(local-name(),'SW.Blocks.')]");
            if (block.SelectSingleNode("AttributeList/Name").InnerText != Item.block_name ||
                doc.SelectNodes("/Document/*[starts-with(local-name(),'SW.')]").Count != 1)
                throw new ArgumentException("XML 需包含一个与目标名称相同的块。");
            Kind=block.Name;
            Number=block.SelectSingleNode("AttributeList/Number").InnerText;
            Item.Xml=Text;
        }
    }

    internal sealed partial class BlockOperations
    {
        internal Dictionary<string,object> RunLocalFiles(LocalBlockFile[] files, string project, string backupRoot,
            Func<CompileSummary> compile, bool preview, string operation, string expected, Stopwatch timer,
            Action<string> beforeWrite = null, string reviewRoot=null, bool requireApproval=false)
        {
            if (!String.Equals(Path.GetFullPath(project), Path.GetFullPath(_session.GetProjectPath()),StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("实际连接的工程与预期不符。");
            var serializer = new JavaScriptSerializer { MaxJsonLength=32*1024*1024 };
            var times = new Dictionary<string,double>();
            // A replacement pins the exact group, name, type and original number.
            // Only a new block needs a PLC-wide collision check.
            _plc.InvalidateBlockCache();
            var catalog = files.Any(f=>f.Create) ? GetCachedBlocks(true) : null;
            var numbers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var root = Api.Get(_plc.Software,"BlockGroup",true);
            foreach (var f in files)
            {
                var it = f.Item;
                var matches = catalog==null ? null : catalog.Where(e=>String.Equals(e.Name,it.block_name,StringComparison.OrdinalIgnoreCase)).ToArray();
                if (matches!=null && matches.Length != (f.Create ? 0 : 1))
                    throw new InvalidOperationException("目标必须唯一存在，且仅允许对不存在的块指定 create_new：" + it.block_name);
                if (!f.IsScl)
                {
                    XmlBatch.CheckReviewedVersion(ParseBlock(f.Text),project);
                    string category = GetBlockCategory(f.Kind);
                    if (!numbers.Add(category+":"+f.Number) || catalog!=null && catalog.Any(e=>e.Name!=it.block_name &&
                        String.Equals(e.Category,category,StringComparison.OrdinalIgnoreCase) && Convert.ToString(e.Number)==f.Number))
                        throw new InvalidOperationException("块号重复：" + it.block_name);
                }
                if (f.Create)
                {
                    ResolveGroup(root,it.group_path,false);
                    it.expected_recovery_signature = "absent";
                }
                else
                {
                    it.Entry = matches!=null ? matches[0] : FindSingleBlockFast(it.block_name, it.group_path.Length==0 ? "/" : it.group_path);
                    if (it.Entry.Name != it.block_name || !String.Equals(it.Entry.GroupPath,it.group_path,StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("块名或组路径不一致：" + it.block_name);
                    it.Before = Export(it.Entry.Item);
                    var block=ParseBlock(it.Before).SelectSingleNode("/Document/*[starts-with(local-name(),'SW.Blocks.')]");
                    if (block.Name!=f.Kind || (!f.IsScl && block.SelectSingleNode("AttributeList/Number").InnerText!=f.Number) ||
                        (f.IsScl && block.SelectSingleNode("AttributeList/ProgrammingLanguage").InnerText!="SCL"))
                        throw new InvalidOperationException("不允许改变原块类型、块号或用 SCL 覆盖非 SCL 块：" + it.block_name);
                    it.before_hash = XmlBatch.Hash(it.Before);
                    it.expected_recovery_signature = XmlBatch.RecoverySignature(it.Before);
                }
            }
            var plan = files.Select(f=>new {file_path=f.PathName, block_name=f.Item.block_name, group_path=f.Item.group_path,
                create_new=f.Create, file_hash=f.SourceHash, before=f.Item.expected_recovery_signature}).ToArray();
            var signature = XmlBatch.Hash(serializer.Serialize(new {project, plc=_plc.DisplayName, operation, plan}));
            var data = new Dictionary<string,object> {{"ok",true},{"dry_run",preview},{"saved",false},{"downloaded",false},
                {"bridge_operation_id",operation},{"expected_signature",signature},{"plan",plan},{"timings_ms",times}};
            times["preflight"] = timer.Elapsed.TotalMilliseconds;
            bool approval=reviewRoot!=null && ChangeReview.Required(reviewRoot,project,_plc.DisplayName,requireApproval,operation);
            if (preview) {
                if(approval) {
                    var sources=files.Select(f=>{
                        string before=f.Create?"":f.Item.Before;
                        if(f.IsScl && !f.Create) {
                            string ext,group;
                            before=ReadSource(f.Item.block_name,f.Item.group_path.Length==0?"/":f.Item.group_path,out ext,out group);
                            if(!String.Equals(group,f.Item.group_path,StringComparison.OrdinalIgnoreCase))
                                throw new InvalidOperationException("审批源码与程序组不匹配。");
                        }
                        return new ReviewSource{name=f.Item.block_name,group=f.Item.group_path,before=before,after=f.Text};
                    }).ToArray();
                    data["review"]=ChangeReview.Create(reviewRoot,operation,project,_plc.DisplayName,"tia_import_local_files",
                        signature,sources,"本机文件 · 统一编译及回读 · 不保存");
                }
                return data;
            }
            if (!String.Equals(signature,expected,StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("预检指纹不匹配。请检查工程、PLC、文件与当前块的变化，未导入。");
            if(approval) ChangeReview.Claim(reviewRoot,project,_plc.DisplayName,operation,"tia_import_local_files",signature);
            string dir = XmlBatch.CreateJournalDirectory(backupRoot,operation);
            // Only mark actual targets after validating the operation, before any engineering write.
            if (beforeWrite != null) beforeWrite(_plc.DisplayName);
            var lookup = files.ToDictionary(f=>f.Item);
            var items = files.Select(f=>f.Item).ToArray();
            // The normal batch journal and restore metadata remain available even if a later import fails.
            File.WriteAllText(Path.Combine(dir,"plan.json"),serializer.Serialize(data),Encoding.UTF8);
            Action<XmlBatchResult> persist = r=>{
                // Persist intent before each mutation, and the entire batch after
                // import and verification. Avoid replacing result.json on each
                // intermediate callback that cannot change the engineering state.
                if (r.phase!="complete" && r.phase!="needs_review" && r.phase!="compile" &&
                    !(r.phase=="import" && r.items.Any(i=>i.status=="importing"))) return;
                r.journal = Path.Combine(dir,"result.json");
                string temp = r.journal+".tmp";
                File.WriteAllText(temp,serializer.Serialize(r),Encoding.UTF8);
                if (File.Exists(r.journal)) File.Replace(temp,r.journal,null); else File.Move(temp,r.journal);
            };
            var measurement = new Stopwatch();
            Action<string,Action> measure = (key,action)=>{
                measurement.Restart();
                try { action(); }
                finally {
                    double ms; times.TryGetValue(key,out ms);
                    times[key] = ms + measurement.Elapsed.TotalMilliseconds;
                }
            };
            try
            {
                var batch = XmlBatch.Run(items, it=>{}, it=>measure("backup",()=>{
                    var f = lookup[it];
                    string requested = Array.IndexOf(items,it).ToString("D2")+".requested."+(f.IsScl?"scl":"xml");
                    File.WriteAllText(Path.Combine(dir,requested),f.Text,Encoding.UTF8);
                    if (!f.Create) it.backup = BackupRecord.Write(dir,it.block_name,it.Before,project,_plc.DisplayName,
                        it.group_path,"Block",it.block_name);
                }), it=>measure("import",()=>{
                    object imported;
                    var f = lookup[it];
                    if (f.IsScl)
                    {
                        var target = ResolveGroup(root,it.group_path,false);
                        GenerateSource(f.Text,"scl",new List<string>{it.block_name},it.group_path,target,
                            it.backup ?? "新建块",true,out imported);
                    }
                    else if (f.Create) Import(f.Text,it.group_path,dir,false,out imported,true,false,true);
                    else
                    {
                        // The archived input is the exact validated snapshot. Keep a
                        // read-only lease until TIA has consumed the entire file.
                        string path = Path.Combine(dir,Array.IndexOf(items,it).ToString("D2")+".requested.xml");
                        var blocks=Api.Get(ResolveGroup(root,it.group_path,false),"Blocks",true);
                        using (var source = new StreamReader(new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read),new UTF8Encoding(false,true),true))
                        {
                            if (source.ReadToEnd()!=f.Text) throw new IOException("归档的 XML 文件已变化。");
                            using (OperationMetrics.Measure("import"))
                                Api.Invoke(blocks,"Import",new FileInfo(path),Api.EnumValue("Siemens.Engineering.ImportOptions","Override"));
                        }
                    }
                }), ()=>{
                    CompileSummary result = null;
                    measure("compile",()=>result=compile());
                    _plc.InvalidateBlockCache();
                    return result;
                }, it=>measure("readback",()=>{
                    var f = lookup[it];
                    string prefix = Path.Combine(dir,Array.IndexOf(items,it).ToString("D2")+".after.");
                    string scope = it.group_path.Length==0 ? "/" : it.group_path;
                    var live = FindSingleBlockFast(it.block_name,scope);
                    string stamp = IndexStamp(live.Item);
                    string after = Export(live.Item);
                    File.WriteAllText(prefix+"xml",after,Encoding.UTF8);
                    it.after_hash = XmlBatch.Hash(after);
                    it.after_recovery_signature = XmlBatch.RecoverySignature(after);
                    if (f.IsScl)
                    {
                        var block = ParseBlock(after).SelectSingleNode("/Document/*[starts-with(local-name(),'SW.Blocks.')]");
                        string ext, group;
                        string source = ReadSource(it.block_name,scope,out ext,out group);
                        File.WriteAllText(prefix+"scl",source,Encoding.UTF8);
                        bool same = block.Name==f.Kind && (f.Create ||
                            block.SelectSingleNode("AttributeList/Number").InnerText==Convert.ToString(it.Entry.Number)) &&
                            String.Equals(group,it.group_path,StringComparison.OrdinalIgnoreCase) &&
                            LocalBlockFile.SameScl(f.Text,source);
                        it.differences = same ? new string[0] : new[] {"SCL source or block identity"};
                    }
                    else
                    {
                        it.differences = XmlBatch.Differences(f.Text,after);
                        if (it.differences.Length==0 && it.after_recovery_signature!=XmlBatch.RecoverySignature(f.Text))
                            it.differences = new[] {"Block attributes or comments"};
                    }
                    it.verification = it.differences.Length==0 ? "matched" : "different";
                    if (it.differences.Length==0 && f.Target!=null && stamp!=null && stamp==IndexStamp(live.Item))
                    {
                        f.VerifiedXml=after;
                        f.SourceStamp=stamp;
                        f.Target.language=live.Language;
                        f.Target.number=Convert.ToString(live.Number);
                        f.Target.source_stamp=stamp;
                    }
                }),persist);
                data["batch"] = batch;
                data["ok"] = batch.ok;
                data["compiled"] = batch.compiled;
                data["error_count"] = batch.error_count;
                data["warning_count"] = batch.warning_count;
                data["outcome_unknown"] = batch.outcome_unknown;
                times["total"] = timer.Elapsed.TotalMilliseconds;
                return data;
            }
            finally { _plc.InvalidateBlockCache(); }
        }

        private string IndexStamp(object item)
        {
            try { return LiveIndexSource.SourceStamp(Api,item,true); }
            catch (Exception) { return null; } // No index metadata failure may turn a verified import into a write failure.
        }
    }
}
