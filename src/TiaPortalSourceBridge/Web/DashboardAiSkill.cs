using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Reflection;
using System.Security.Cryptography;

namespace TiaPortalSourceBridge.Web
{
    internal sealed class AiSkillTarget
    {
        public string client {get;set;}
        public string label {get;set;}
        public string path {get;set;}
        public string state {get;set;}
        public string revision {get;set;}
        public string backup {get;set;}
        public string hint {get;set;}
    }

    internal static class AiSkillInstall
    {
        internal static readonly string[] Clients={"dsh","codex","claude"};
        private static readonly string[] Bundle={"agents/openai.yaml","SKILL.md"};

        private static byte[] Asset(string name)
        {
            using(var stream=typeof(AiSkillInstall).Assembly.GetManifestResourceStream("TiaSkill."+Path.GetFileName(name))) {
                if(stream==null) throw new IOException("安装包缺少内置技能 "+name+"。");
                using(var copy=new MemoryStream()) {stream.CopyTo(copy);return copy.ToArray();}
            }
        }
        internal static string Digest(byte[] bytes)
        {
            using(var hash=SHA256.Create()) return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","");
        }
        internal static string CheckPath(string path)
        {
            path=Path.GetFullPath(path);
            if(path.StartsWith(@"\\",StringComparison.Ordinal)) throw new IOException("客户端配置目录需要位于本机。");
            for(string p=path;p!=null;p=Path.GetDirectoryName(p)) {
                try {if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)throw new IOException("客户端配置路径包含链接，请先核对 "+p);}
                catch(FileNotFoundException){} catch(DirectoryNotFoundException){}
            }
            return path;
        }
        internal static AiSkillTarget Target(string client,string userPath,Func<string,string> environment)
        {
            string name,appDir,hint;
            switch(client) {
                case "dsh": name="DeepSeek DSH"; appDir=environment("DSH_HOME"); if(string.IsNullOrWhiteSpace(appDir))appDir=Path.Combine(userPath,".dsh"); hint="在 DSH 新对话的技能列表中选择 tia-portal。";break;
                case "codex": name="Codex"; appDir=environment("CODEX_HOME"); if(string.IsNullOrWhiteSpace(appDir))appDir=Path.Combine(userPath,".codex"); hint="在 Codex 输入 $tia-portal 选择技能。";break;
                case "claude": name="Claude Code"; appDir=environment("CLAUDE_CONFIG_DIR"); if(string.IsNullOrWhiteSpace(appDir))appDir=Path.Combine(userPath,".claude"); hint="在 Claude Code 输入 /tia-portal 调用技能。";break;
                default: throw new ArgumentException("请选择受支持的 AI 客户端。");
            }
            if(!Path.IsPathRooted(appDir))throw new IOException(name+" 配置目录必须是绝对路径。");
            return new AiSkillTarget {client=client,label=name,path=CheckPath(Path.Combine(appDir,"skills","tia-portal")),hint=hint};
        }
        internal static AiSkillTarget Inspect(AiSkillTarget target)
        {
            bool any=false,match=true;var identities=new List<string>();
            foreach(string name in Bundle) {
                string path=CheckPath(Path.Combine(target.path,name));
                if(!File.Exists(path)) {match=false;identities.Add("-");continue;}
                if(new FileInfo(path).Length>1024*1024)throw new IOException("已有技能文件超过 1 MiB，请人工核对。");
                string hash=Digest(File.ReadAllBytes(path));any=true;identities.Add(hash);
                if(hash!=Digest(Asset(name)))match=false;
            }
            target.revision=string.Join(".",identities);target.state=match?"installed":any?"different":"missing";
            return target;
        }
        internal static AiSkillTarget Install(AiSkillTarget target,string expected)
        {
            string app=Directory.GetParent(Directory.GetParent(target.path).FullName).FullName;
            Directory.CreateDirectory(app);
            using(var gate=new FileStream(CheckPath(Path.Combine(app,".tia-portal-skill.lock")),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None)) {
                Inspect(target);
                if(target.state=="installed")return target;
                if(target.revision!=expected)throw new InvalidOperationException("客户端的技能已变更，请刷新后重试。");
                string backupRoot=CheckPath(Path.Combine(app,"tia-portal-skill-backups",DateTime.UtcNow.ToString("yyyyMMdd-HHmmss")+"-"+Guid.NewGuid().ToString("N")));
                // Publish metadata first and SKILL.md last. Existing user resources keep their paths.
                foreach(string name in Bundle) {
                    string path=CheckPath(Path.Combine(target.path,name));
                    byte[] bytes=Asset(name);
                    if(File.Exists(path) && Digest(File.ReadAllBytes(path))==Digest(bytes))continue;
                    Directory.CreateDirectory(Path.GetDirectoryName(path));
                    string tmp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                    try {
                        File.WriteAllBytes(tmp,bytes);
                        if(File.Exists(path)){
                            string backup=CheckPath(Path.Combine(backupRoot,name));
                            Directory.CreateDirectory(Path.GetDirectoryName(backup));
                            File.Replace(tmp,path,backup);
                            target.backup=backupRoot;
                        } else File.Move(tmp,path);
                    } finally {if(File.Exists(tmp))File.Delete(tmp);}
                }
                return Inspect(target);
            }
        }
    }

    internal sealed partial class WebServer
    {
        private static readonly object CatalogLock = new object();
        internal static string SaveClientCatalog(string configPath,string revision,string selected)
        {
            var options=Mcp.AgentOptions.Parse(selected);
            if (options.Setting!=selected) throw new ArgumentException("清单配置无效。");
            lock(CatalogLock) {
                var path=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)),Mcp.AgentOptions.SettingsFile);
                if (Mcp.AgentOptions.Load(configPath).Setting!=revision)
                    throw new InvalidOperationException("其他页面已更改清单，请刷新安装状态。");
                var temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
                try {
                    File.WriteAllText(temp,selected,new System.Text.UTF8Encoding(false));
                    if (File.Exists(path)) File.Replace(temp,path,null); else File.Move(temp,path);
                } finally { if(File.Exists(temp)) File.Delete(temp); }
                return Mcp.AgentOptions.Load(configPath).Setting;
            }
        }

        private bool HandleAiSkill(HttpListenerContext context,string path)
        {
            bool register=path=="/api/io/ai-skill/register-mcp";
            bool catalog=path=="/api/io/ai-skill/catalog";
            if(!register && !catalog && path!="/api/io/ai-skill/status" && path!="/api/io/ai-skill/install")return false;
            var req=context.Request;var res=context.Response;res.Headers["Cache-Control"]="no-store";
            bool read=path.EndsWith("/status",StringComparison.Ordinal);
            if(req.HttpMethod!=(read?"GET":"POST")){SendJson(res,405,new{error="请求方法无效。"});return true;}
            try {
                Func<string,AiSkillTarget> get=client=>AiSkillInstall.Target(client,Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),Environment.GetEnvironmentVariable);
                if(read) {
                    var rows=AiSkillInstall.Clients.Select(c=>{
                        try{return AiSkillInstall.Inspect(get(c));}
                        catch(Exception ex){return new AiSkillTarget{client=c,label=c,state="error",hint=ex.Message};}
                    }).ToArray();
                    var servers = new Dictionary<string,object>();
                    servers["tia-portal"] = new {command=typeof(WebServer).Assembly.Location,args=new[]{"mcp-client"}};
                    CodexMcpRegistration mcp;
                    try {mcp=CodexMcpRegistration.Inspect(get("codex"));}
                    catch(Exception ex){mcp=new CodexMcpRegistration{state="error",hint=ex.Message};}
                    SendJson(res,200,new {clients=rows,catalog=Mcp.AgentOptions.Load(_configPath).Setting,mcp_config=new {mcpServers=servers},codex_mcp=mcp});return true;
                }
                if(req.ContentLength64<0 || req.ContentLength64>4096 || !(req.ContentType??"").StartsWith("application/json",StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("请从看板选择客户端安装技能。");
                var args=RequestJson().Deserialize<Dictionary<string,object>>(ReadBody(req));
                if(catalog) {
                    if(args==null || args.Count!=2 || !args.ContainsKey("catalog") || !args.ContainsKey("revision"))
                        throw new ArgumentException("需要工具清单及已读取的版本。");
                    SendJson(res,200,new{catalog=SaveClientCatalog(_configPath,Text(args,"revision"),Text(args,"catalog"))});
                    return true;
                }
                if(args==null || args.Count!=2 || !args.ContainsKey("client") || !args.ContainsKey("revision"))throw new ArgumentException("需要客户端和已读取的版本。");
                if(register) {
                    if(Text(args,"client")!="codex")throw new ArgumentException("仅支持注册到 Codex。");
                    SendJson(res,200,CodexMcpRegistration.Register(get("codex"),Text(args,"revision")));
                } else SendJson(res,200,AiSkillInstall.Install(get(Text(args,"client")),Text(args,"revision")));
            } catch(Exception ex){SendJson(res,409,new{error=ex.Message});}
            return true;
        }
    }
}
