using System;
using System.IO;
using System.Text;
using System.Text.RegularExpressions;

namespace TiaPortalSourceBridge.Web
{
    // Append one fixed stdio service. No command, path or TOML is accepted from HTTP.
    internal sealed class CodexMcpRegistration
    {
        public string path {get;set;}
        public string command {get;set;}
        public string state {get;set;}
        public string revision {get;set;}
        public string backup {get;set;}
        public string hint {get;set;}

        private static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
        private static readonly string Exe=typeof(CodexMcpRegistration).Assembly.Location;
        private const int MaxBytes=4*1024*1024;
        private const string Header="[mcp_servers.tia-portal]";
        private static string Quote(string s) { return "\""+s.Replace("\\","\\\\").Replace("\"","\\\"")+"\""; }

        private static string Section(string nl)
        {
            return string.Join(nl,new[]{Header,"command = "+Quote(Exe),"args = [\"mcp-client\"]",
                "startup_timeout_sec = 30","tool_timeout_sec = 620",""});
        }

        // Recognise basic and quoted table names. Leave inline, dotted, escaped or
        // ambiguous definitions untouched instead of rewriting the user's TOML.
        private static string Classify(string text)
        {
            bool inside=false,found=false,commandOk=false,argsOk=false;
            using(var sr=new StringReader(text.TrimStart('\uFEFF'))) {
                string line;
                while((line=sr.ReadLine())!=null) {
                    line=line.Trim();
                    if(line.Length==0 || line.StartsWith("#"))continue;
                    string key=Regex.Replace(line.Split('=','#')[0],@"[\s""']","");
                    if(line.StartsWith("[")) {
                        inside=key==Header;
                        if(inside) {
                            if(found)return "conflict";
                            found=true;
                        } else if(key=="[mcp_servers]" || (key.StartsWith("[mcp_servers.tia-portal.") && !found) ||
                            key.StartsWith("[[mcp_servers") || (key.StartsWith("[mcp_servers.") && key.Contains(@"\")) ||
                            key.StartsWith(@"[\u") || key.StartsWith(@"[\U"))return "conflict";
                        continue;
                    }
                    if(key=="mcp_servers" || key.StartsWith("mcp_servers.") || key.Contains(@"\u") || key.Contains(@"\U"))
                        return "conflict";
                    if(!inside)continue;
                    if(key=="command") {
                        var value=line.Substring(line.IndexOf('=')+1).Trim();
                        commandOk=Regex.IsMatch(value,"^(?:"+Regex.Escape(Quote(Exe))+"|"+Regex.Escape("'"+Exe+"'")+")\\s*(?:#.*)?$",RegexOptions.IgnoreCase);
                    }
                    if(key=="args")argsOk=Regex.IsMatch(line,@"=\s*\[\s*[""']mcp-client[""']\s*,?\s*\]\s*(?:#.*)?$");
                    if(key=="enabled" && !Regex.IsMatch(line,@"=\s*true\s*(?:#.*)?$"))return "conflict";
                }
            }
            if(found)return commandOk && argsOk?"registered":"conflict";
            if(text.IndexOf("TiaPortalSourceBridge.exe",StringComparison.OrdinalIgnoreCase)>=0)return "conflict";
            return "missing";
        }

        private static CodexMcpRegistration Read(AiSkillTarget target,out string text)
        {
            if(target.client!="codex")throw new ArgumentException("请选择 Codex。");
            string folder=Directory.GetParent(Directory.GetParent(target.path).FullName).FullName;
            string path=AiSkillInstall.CheckPath(Path.Combine(folder,"config.toml"));
            var f=new FileInfo(path);
            if(f.Exists && f.Length>MaxBytes)throw new IOException("Codex 配置超过 4 MiB，请手动核对。");
            byte[] bytes=f.Exists?File.ReadAllBytes(path):null;
            text=bytes==null?"":Utf8.GetString(bytes);
            if(text.IndexOf('\0')>=0)throw new IOException("Codex 配置需要使用 UTF-8。");
            string state=Classify(text);
            return new CodexMcpRegistration {path=path,command=Exe,state=state,
                revision=bytes==null?"missing":AiSkillInstall.Digest(bytes),
                hint=state=="registered"?"已注册本机 tia-portal。保持看板运行，重启 Codex 后检查 MCP 工具列表。":
                     state=="missing"?"未注册。将备份已有配置并添加 tia-portal，单次工具超时 620 秒。":
                     "检测到已有或自定义配置，请核对 tia-portal 的命令、参数和启用状态。已保留原配置。"};
        }

        internal static CodexMcpRegistration Inspect(AiSkillTarget target)
        {
            string text;return Read(target,out text);
        }

        internal static CodexMcpRegistration Register(AiSkillTarget target,string expected)
        {
            string text;
            var initial=Read(target,out text);
            if(initial.state=="registered")return initial;
            if(initial.state!="missing" || initial.revision!=expected)throw new InvalidOperationException("Codex 配置已变更或冲突，请刷新状态。");
            string dir=Path.GetDirectoryName(initial.path);
            Directory.CreateDirectory(dir);
            using(var gate=new FileStream(AiSkillInstall.CheckPath(Path.Combine(dir,".tia-portal-mcp.lock")),FileMode.OpenOrCreate,FileAccess.Write,FileShare.None)) {
                string nl=text.Contains("\r\n")?"\r\n":"\n";
                string next=text+(text.Length==0?"":nl+nl)+Section(nl);
                if(Utf8.GetByteCount(next)>MaxBytes || Classify(next)!="registered")throw new IOException("无法添加 Codex 服务，请核对配置。");
                string temp=initial.path+"."+Guid.NewGuid().ToString("N")+".tmp",backup=null;
                try {
                    File.WriteAllText(temp,next,Utf8);
                    if(Inspect(target).revision!=expected)throw new InvalidOperationException("Codex 配置已变更，请刷新状态。");
                    if(expected=="missing") File.Move(temp,initial.path);
                    else {
                        backup=initial.path+".tia-portal-"+Guid.NewGuid().ToString("N")+".bak";
                        File.Replace(temp,initial.path,backup);
                    }
                } finally {if(File.Exists(temp))File.Delete(temp);}
                var result=Inspect(target);
                result.backup=backup;return result;
            }
        }
    }
}
