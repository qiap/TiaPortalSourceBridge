using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed class ProgrammingPreferences
    {
        public string language { get; set; }
        public string placement { get; set; }
        public string revision { get; set; }
        internal const string FollowProject = "project";
        internal static readonly string[] Placements = {"project","main_ob1","fb_fc_ob","fb_ob","fc_ob"};
        // Siemens.Engineering.SW.Blocks.ProgrammingLanguage, verified against the V18 and V21 SDKs.
        // Metadata also contains DB types, undefined values and system-generated blocks.
        internal static readonly string[] ReferenceLanguages = {
            "LAD","FBD","SCL","STL","GRAPH","CEM","ST","CFC","SFC","LAD_IEC","FBD_IEC",
            "F_LAD","F_FBD","F_STL","F_LAD_LIB","F_FBD_LIB","F_CALL","S7_PDIAG","ProDiag","ProDiag_OB","RSE","FCP","FLD"
        };
        internal static readonly string[] NonLanguages = {"Undef","DB","CPU_DB","SDB","F_DB","Motion_DB","UDT","GlobalDB","InstanceDB","ArrayDB","PlcStruct"};
        private static readonly Dictionary<string,string> Aliases = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase) {
            {"KOP","LAD"},{"FUP","FBD"},{"AWL","STL"},{"S7-SCL","SCL"},{"S7-GRAPH","GRAPH"},
            {"F-LAD","F_LAD"},{"F-FBD","F_FBD"},{"Cause Effect Matrix","CEM"},{"Cause and Effect Matrix","CEM"}
        };
        internal static string Language(string value)
        {
            string input=(value??"").Trim(), alias;
            if(Aliases.TryGetValue(input,out alias))return alias;
            if(string.Equals(input,FollowProject,StringComparison.OrdinalIgnoreCase))return FollowProject;
            if(!Regex.IsMatch(input,@"\A[A-Za-z][A-Za-z0-9_+.\-]{0,39}\z") || NonLanguages.Contains(input,StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("请选择程序语言，或填写有效原生语言标识。DB 和 UDT 属于数据对象。");
            return ReferenceLanguages.FirstOrDefault(s=>string.Equals(s,input,StringComparison.OrdinalIgnoreCase))??input;
        }
        internal static string PlacementLabel(string placement)
        {
            switch(placement) {
                case "main_ob1": return "新逻辑直接放在 Main [OB1]";
                case "fb_fc_ob": return "封装在 FB 或 FC，由 Main [OB1] 调用";
                case "fb_ob": return "封装在 FB，由 Main [OB1] 调用";
                case "fc_ob": return "封装在 FC，由 Main [OB1] 调用";
                default: return "沿用工程组织方式";
            }
        }
        internal string Guidance()
        {
            return "新程序默认偏好：" + (language==FollowProject?"沿用目标工程或现有块语言":language) + "，" + PlacementLabel(placement)
                + "。用户明确指定的语言、块类型与调用位置优先。保留已有块和显式模板的语言与结构；依据目标 TIA 版本、CPU、块类型、许可证和工具能力判断可行性，有冲突请说明。";
        }
        private static string FilePath(string configPath)
        {
            var folder = new FileInfo(Path.GetFullPath(configPath)).Directory;
            if (string.Equals(Path.GetFileName(configPath),"mcp-config.json",StringComparison.OrdinalIgnoreCase)
                && string.Equals(folder.Name,"v21",StringComparison.OrdinalIgnoreCase) && folder.Parent!=null
                && string.Equals(folder.Parent.Name,"engines",StringComparison.OrdinalIgnoreCase) && folder.Parent.Parent!=null)
                folder=folder.Parent.Parent;
            return Path.Combine(folder.FullName,"programming-preferences.json");
        }
        internal static ProgrammingPreferences Read(string configPath)
        {
            string path=FilePath(configPath);
            if(!File.Exists(path))return new ProgrammingPreferences{language=FollowProject,placement=FollowProject,revision=""};
            if(new FileInfo(path).Length>8192)throw new IOException("编程偏好文件过大。");
            var p=new JavaScriptSerializer().Deserialize<ProgrammingPreferences>(File.ReadAllText(path,Encoding.UTF8));
            Guid revision;
            if(p==null || !Placements.Contains(p.placement) || !Guid.TryParseExact(p.revision,"N",out revision))throw new IOException("编程偏好文件无效。");
            p.language=Language(p.language);
            return p;
        }
        internal static ProgrammingPreferences Save(string configPath,string language,string placement,string previousRevision)
        {
            string path=FilePath(configPath);
            var pref=new ProgrammingPreferences{language=Language(language),placement=placement,revision=Guid.NewGuid().ToString("N")};
            if(!Placements.Contains(placement))throw new ArgumentException("请选择有效的程序组织方式。");
            using(var gate=new FileStream(path+".lock",FileMode.OpenOrCreate,FileAccess.Write,FileShare.None)) {
                if(Read(configPath).revision!=previousRevision)throw new InvalidOperationException("编程偏好已在其他窗口更新，请重新读取。");
                string tmp=path+"."+pref.revision+".tmp";
                try {
                    File.WriteAllText(tmp,new JavaScriptSerializer().Serialize(pref),new UTF8Encoding(false));
                    if(File.Exists(path))File.Replace(tmp,path,null);else File.Move(tmp,path);
                } finally {if(File.Exists(tmp))File.Delete(tmp);}
            }
            return pref;
        }
    }

    internal sealed partial class McpServer
    {
        private string ProgrammingInstructions()
        {
            const string read="每个新的 PLC 编程任务先用 tia_get_programming_preferences 读取看板最新偏好。工程读写均优先使用 MCP。V16–V20 本地 XML/SCL 优先用 tia_import_local_files 预检，核对计划后用原签名和操作编号提交。超时先查任务状态及回读，不盲目重放，不静默切换为直接 Openness 或桌面写入。";
            try { return read+ProgrammingPreferences.Read(_configPath).Guidance(); }
            catch(Exception) { return read; }
        }
        private Dictionary<string,object> ReadProgrammingPreferences()
        {
            var p=ProgrammingPreferences.Read(_configPath);
            return ToolResult(p.Guidance(),false,Dict("language",p.language,"placement",p.placement,"revision",p.revision,"scope","local_bridge"));
        }
        private void AddProgrammingGuidance(string name,Dictionary<string,object> result)
        {
            if ((name!="tia_get_task_context" && name!="tia_list_process_library") || result.ContainsKey("programming_preferences")) return;
            try {
                var p=ProgrammingPreferences.Read(_configPath);
                if(p.revision.Length==0)return;
                object payload;
                var content=result.TryGetValue("content",out payload)?payload as object[]:null;
                if(content==null)return;
                result["content"]=content.Concat(new object[]{Dict("type","text","text",p.Guidance())}).ToArray();
                result["programming_preferences"]=Dict("language",p.language,"placement",p.placement,"revision",p.revision);
            } catch(IOException) { } catch(UnauthorizedAccessException) { } catch(ArgumentException) { } catch(InvalidOperationException) { }
        }
    }
}
