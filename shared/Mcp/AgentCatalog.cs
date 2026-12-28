using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private const string FindName = "tia_find_tools";
        private const string UsageName = "tia_get_tool_usage";
        private const string ReadName = "tia_call_readonly_tool";
        private static bool IsDiscovery(string name) { return name==FindName || name==UsageName || name==ReadName; }
        private static readonly HashSet<string> CommonTools = new HashSet<string>(StringComparer.Ordinal) {
            "tia_get_programming_preferences","tia_list_open_projects","tia_list_connections","tia_connect",
            "tia_connection_status","tia_list_plcs","tia_build_project_index","tia_get_project_tree",
            "tia_get_task_context","tia_list_blocks","tia_read_block","tia_read_blocks_batch","tia_read_tag_table",
            "tia_read_hardware_configuration","tia_read_hmi_configuration","tia_read_hmi_alarms",
            "tia_read_graph_model","tia_compare_projects","tia_compile_plc","tia_compile_hmi","tia_save_project"
        };
        // No prefix-based dispatch. In particular, do not proxy connection, online/PLCSIM, write,
        // workspace generation, background hydration, compile or save through a read-only tool.
        private static readonly HashSet<string> ProxyReads = new HashSet<string>(StringComparer.Ordinal) {
            "tia_test_lad","tia_get_change_review",
            "tia_get_programming_preferences","tia_connection_status","tia_list_connections","tia_list_open_projects",
            "tia_list_plcs","tia_list_blocks","tia_list_block_groups","tia_list_types","tia_list_tag_tables",
            "tia_read_tag_table","tia_read_source","tia_read_sources_batch","tia_read_block","tia_read_blocks_batch",
            "tia_read_graph","tia_read_graph_model","tia_read_hmi_configuration","tia_list_hmi_text_lists",
            "tia_read_hmi_text_list","tia_read_hmi_editor","tia_read_hmi_alarms","tia_read_hardware_configuration",
            "tia_list_process_library","tia_read_process_library","tia_get_project_tree","tia_find_references",
            "tia_list_software_units","tia_query_cross_references","tia_read_document","tia_read_documents_batch",
            "tia_read_unified_hmi","tia_search_hardware_catalog"
        };

        private static bool CoreTool(string name,string version)
        {
            if (CommonTools.Contains(name)) return true;
            if (version=="V21") return name=="tia_query_cross_references" || name=="tia_read_document" ||
                name=="tia_import_documents_batch" || (NativeV21 && name=="tia_list_software_units");
            return name=="tia_find_references" || name=="tia_read_source" ||
                (version==null ? name=="tia_list_tag_tables" : name=="tia_import_local_files");
        }

        private static string CatalogInstructions(AgentOptions view)
        {
            return "MCP 工具清单 " + (view.Compact ? "compact" : "full") + " · " + (view.Version ?? "多版本") +
                "。用 tia_find_tools 按关键词查找，tia_get_tool_usage 按工程或版本核对参数并获取示例。执行后参考 _meta.stages 和 _meta.nextStep，仅作提示，不能作为授权。" +
                "只读白名单可用 tia_call_readonly_tool；其他操作使用专用工具，未列出时切回 full，禁止借只读工具写入。\n";
        }

        private static Map Properties(Map tool)
        { return (Map)((Map)tool["inputSchema"])["properties"]; }
        private static string[] RequiredFields(Map tool)
        {
            var fields = Value((Map)tool["inputSchema"],"required") as IEnumerable;
            return fields==null ? new string[0] : fields.Cast<object>().Select(x=>Convert.ToString(x)).ToArray();
        }
        private static bool ReadHint(Map tool)
        { return tool.ContainsKey("annotations") && Equals(Value((Map)tool["annotations"],"readOnlyHint"),true); }
        private static bool MayProxy(Map tool)
        { return ProxyReads.Contains(StringArg(tool,"name")) && ReadHint(tool); }

        private static Map DiscoveryTool(string name,string title,Map props,params string[] required)
        {
            props["portal_version"] = StringProperty("可选 V16–V21。");
            props["project_path"] = StringProperty("按 .apXX / .alsXX 选择版本。查目录无需打开工程。");
            return Dict("name",name,"description",title,
                "inputSchema",Dict("type","object","properties",props,"required",required,"additionalProperties",false),
                "annotations",Dict("readOnlyHint",true,"destructiveHint",false,"idempotentHint",true,"openWorldHint",false));
        }
        private static IEnumerable<Map> DiscoveryTools()
        {
            yield return DiscoveryTool(FindName,"按中文用途、英文名称或模块检索全目录，支持版本筛选。返回可代理标志及下一页位置。",
                Dict("query",StringProperty("例如 报警、梯形图、tag table。空值列出目录。"),
                     "offset",Dict("type","integer","minimum",0,"description","从 0 开始，续页用 next_offset。"),
                     "limit",Dict("type","integer","minimum",1,"maximum",30,"description","默认 10，最多 30。")));
            yield return DiscoveryTool(UsageName,"查询指定工具的用法、必填参数、版本差异和调用方式。不会执行该工具。",
                Dict("tool_name",StringProperty("tia_find_tools 返回的完整工具名。")),"tool_name");
            yield return DiscoveryTool(ReadName,"仅代理获准的只读查询。调用前核对 can_proxy 和版本，禁止嵌套、写入、在线操作或编译。",
                Dict("tool_name",StringProperty("can_proxy=true 的工具名。"),
                     "arguments",Dict("type","object","description","按该版本工具的 inputSchema 传参。")),"tool_name","arguments");
        }

        // Inputs can reuse a schema object for several fields. Never mutate that object.
        private static string ParameterHelp(string name,string key)
        {
            switch(key) {
                case "block_names": return name=="tia_online_diagnose"?"联合诊断的缓存块名，最多 8 个。":"1–30 个不重复的块名。";
                case "offset": return "起始位置，续页用上次返回的偏移。";
                case "limit": return "单页条目上限。";
                case "network_offset": return "从 0 开始，续读用 next_network_offset。";
                case "network_limit": return "每块每页网络数，1–20，默认 5。";
                case "items": return "按依赖顺序排列本机文件。预检与提交保持一致。";
                case "block_number": return "目标程序块编号。";
                case "new_block_number": return "新块编号，请核对占用情况。";
                case "detail_level": return "catalog 建立目录，content 分批读取内容。";
                case "action": return "对本机受管仿真实例执行的操作。";
                case "tags": return "仿真读取的变量列表。";
                case "field": return "允许测试写入的仿真字段。";
                case "event_offset": return "事件起点，续查用 next_event_offset。";
                case "event_limit": return "返回事件数上限。";
                case "transport": return "按实际目标选用 s7online 或 s7tcp。";
                case "ip": return "经核对的目标 IPv4 地址。";
                case "port": return "目标 TCP 端口。";
                case "rack": return "目标 CPU 机架号。";
                case "slot": return "目标 CPU 槽位号。";
                case "timeout_ms": return "通信超时，毫秒。";
                case "profile_path": return "本机在线点表配置文件路径。";
                case "target_mode": return "区分真实设备与仿真目标，不能仅按地址推定。";
                case "enable_simulation_writes": return "仅在明确授权的仿真目标启用受限测试写入。";
                case "confirm_simulation_target": return "操作者已核实仿真目标时才可确认。";
                case "session_id": return "在线状态返回的当前会话标识。";
                case "expected_target": return "与在线会话核对的目标。";
                case "project_path": return "索引所绑定工程的本机完整路径。";
                case "group_path": return "程序块组相对路径，根组为 /。";
                case "unit_name": return "V21 软件单元名称，区分同名对象。";
                case "names": return "采样的变量名或接口支持的绝对地址列表。";
                case "name": return "已授权的仿真测试点名。";
                case "value": return "与测试点类型一致的设定值。";
                case "confirm": return "仅在明确授权后确认本次测试写入。";
                case "lease_seconds": return "测试写入的有效时长，秒。";
                case "interval_ms": return "采样周期，毫秒。";
                case "duration_seconds": return "持续采样时长，秒。";
                default: return null;
            }
        }

        private static Map WithFieldHelp(Map tool)
        {
            Map copy=null;
            foreach(var p in Properties(tool)) {
                var field=(Map)p.Value;
                if (!string.IsNullOrWhiteSpace(StringArg(field,"description"))) continue;
                string text=ParameterHelp(StringArg(tool,"name"),p.Key);
                if (text==null) continue;
                if(copy==null) {
                    copy=new Map(tool);
                    var schema=new Map((Map)tool["inputSchema"]);
                    copy["inputSchema"]=schema;
                    schema["properties"]=new Map(Properties(tool));
                }
                var item=new Map(field);
                item["description"]=text;
                Properties(copy)[p.Key]=item;
            }
            return copy??tool;
        }

        private IEnumerable<Map> ForVersion(string version)
        {
            foreach (var t in VersionTools(version)) {
                string name = StringArg(t,"name");
                if (IsDiscovery(name)) continue;
                if (version!=null && version!="V17" && (name.StartsWith("tia_simulation_peripheral_",StringComparison.Ordinal)
                    || name=="tia_read_hmi_companion_plan" || name=="tia_write_hmi_companion")) continue;
                yield return WithFieldHelp(t);
            }
        }

        private object[] PublishedTools(AgentOptions view)
        {
            var tools=ForVersion(view.Version);
            if (view.Compact) tools=tools.Where(t=>CoreTool(StringArg(t,"name"),view.Version));
            return tools.Concat(DiscoveryTools()).Cast<object>().ToArray();
        }

        private static string Aliases(string name)
        {
            if (name=="tia_test_lad") return "梯形图 离线测试 真值表 对比 LAD diff";
            if (name=="tia_get_change_review") return "审批 变更 审核";
            if (name.Contains("alarm")) return "报警 离散 告警";
            if (name.Contains("lad") && !name.Contains("download")) return "梯形图";
            if (name.Contains("reference")) return "交叉引用 读写";
            if (name.Contains("graph")) return "顺控 步序 步号 流程";
            if (name.Contains("tag_table")) return "点表 变量表 标签";
            if (name.Contains("simulation")) return "仿真 plcsim";
            if (name.Contains("document")) return "simaticsd s7dcl 文档";
            return "";
        }
        private static int CatalogNumber(Map args,string key,int fallback,int min,int max)
        {
            object x;
            if (!args.TryGetValue(key,out x)) return fallback;
            if (!(x is int) || (int)x<min || (int)x>max) throw new ArgumentException(key+" 超出允许范围。");
            return (int)x;
        }
        private static Map Entry(Map tool, AgentOptions view)
        {
            string name=StringArg(tool,"name");
            bool listed=!view.Compact || CoreTool(name,view.Version);
            return Dict("name",name,"description",tool["description"],"group",GetToolProfile(name),
                "required",RequiredFields(tool),"read_only_hint",ReadHint(tool),"can_proxy",MayProxy(tool),
                "access",listed?"direct":MayProxy(tool)?ReadName:"full");
        }

        private Map Discover(AgentOptions view,string version,Map args)
        {
            string q=StringArg(args,"query").Trim().ToLowerInvariant();
            if (q.Length>160) throw new ArgumentException("query 最多 160 个字符。");
            var tokens=q.Split(new[]{' ','\t','_','-','　'},StringSplitOptions.RemoveEmptyEntries);
            int offset=CatalogNumber(args,"offset",0,0,100000), limit=CatalogNumber(args,"limit",10,1,30);
            var hits=ForVersion(version).Select(t=>{
                string n=StringArg(t,"name");
                string text=(n+" "+GetToolProfile(n)+" "+Aliases(n)+" "+t["description"]+" "+string.Join(" ",Properties(t).Keys)).ToLowerInvariant();
                int score=tokens.All(s=>text.Contains(s)) ? 1 : 0;
                if(q.Length>0 && score>0) score=n==q?100:n.Contains(q)?50:tokens.All(s=>n.Contains(s))?20:score;
                return new {tool=t,name=n,score=score};
            }).Where(x=>x.score>0).OrderByDescending(x=>x.score).ThenBy(x=>x.name,StringComparer.Ordinal).ToArray();
            var items=hits.Skip(offset).Take(limit).Select(x=>Entry(x.tool,view)).ToArray();
            return Dict("portal_version",version??"auto","total",hits.Length,"items",items,
                "next_offset",offset+items.Length<hits.Length?(object)(offset+items.Length):null);
        }

        private Map Lookup(string name,string version)
        {
            if (IsDiscovery(name) || name.Length==0) throw new ArgumentException("请指定非嵌套的工程工具全名。");
            var tool=ForVersion(version).FirstOrDefault(t=>StringArg(t,"name")==name);
            if (tool==null) throw new ArgumentException((version??"当前目录")+" 不支持或已禁用该工具："+name);
            return tool;
        }

        private Map Usage(AgentOptions view,string version,Map tool)
        {
            var info=Entry(tool,view);
            info["portal_version"]=version??"auto";
            info["inputSchema"]=tool["inputSchema"];
            info["annotations"]=tool["annotations"];
            string name=StringArg(tool,"name");
            if (version==null) {
                var variants=new Dictionary<string,object>();
                foreach (string id in new[]{"V17","V21"}) {
                    var def=ForVersion(id).FirstOrDefault(t=>StringArg(t,"name")==name);
                    if (def!=null) variants[id]=Dict("required",RequiredFields(def),"parameters",Properties(def).Keys.ToArray(),
                                                     "example",UsageExample(view,id,def));
                }
                info["examples_by_version"]=variants;
            } else info["examples"]=new[]{UsageExample(view,version,tool)};
            info["example_note"]="示例仅说明参数形状。替换示例路径、对象、占位符及 JSON 内容，按 access 选择入口。确认仅限本次授权。";
            if (Properties(tool).ContainsKey("require_approval"))
                info["approval_note"]="预检时可指定 require_approval=true，在本机看板核准。用 tia_get_change_review 查状态，仅 approved 可按原流程明确确认。GRAPH 需传 review_id 与 expected_hash。";
            if (name=="tia_simulation_download") {
                info["preflight_supported"]=version==null ? null : (object)(version!="V21");
                info["version_note"]="主引擎默认只预检。V21 不支持下载预检，需明确确认且虚拟实例 IP 唯一匹配；默认编译并启动虚拟 PLC。";
            }
            return info;
        }

        private static void CheckProxy(Map tool,Map args)
        {
            if (!MayProxy(tool)) throw new ArgumentException("仅允许白名单内的只读工具。请使用专用入口。");
            var props=Properties(tool);
            foreach (string key in args.Keys) {
                if (!props.ContainsKey(key) || key.StartsWith("confirm",StringComparison.OrdinalIgnoreCase)
                    || key=="refresh_catalog" && !Equals(args[key],false))
                    throw new ArgumentException("只读代理不接受参数："+key);
            }
            foreach (string key in RequiredFields(tool))
                if (!args.ContainsKey(key) || args[key]==null) throw new ArgumentException("缺少必填参数："+key);
        }

        private static void BindTarget(Map target, Map outer, string version)
        {
            string path=StringArg(outer,"project_path");
            if (!string.IsNullOrWhiteSpace(path)) {
                string inner=StringArg(target,"project_path");
                if (!string.IsNullOrEmpty(inner) && !inner.Equals(path,StringComparison.OrdinalIgnoreCase))
                    throw new ArgumentException("只读代理的工程路径冲突。");
                target["project_path"]=path;
            }
            PortalRoute.RequireMatch(version,PortalRoute.Requested(target));
        }

        private static void ReadCallParameters(Map parameters, out string name, out Map arguments)
        {
            name = Value(parameters,"name") as string;
            if (string.IsNullOrWhiteSpace(name)) throw new ArgumentException("tools/call 需要有效的工具名。");
            object raw;
            if (!parameters.TryGetValue("arguments",out raw)) { arguments = new Map(); return; }
            arguments = raw as Map;
            if (arguments == null) throw new ArgumentException("arguments 必须是对象，不能以空参数替代。");
        }

        private static bool BoolArg(Map args, string name, bool defaultValue)
        {
            object value;
            if (!args.TryGetValue(name,out value)) return defaultValue;
            if (!(value is bool)) throw new ArgumentException(name+" 必须为布尔值 true 或 false。");
            return (bool)value;
        }

        // Validate execution controls before entering the operation guard, including
        // the raw worker path. A malformed preview/confirmation must never change mode.
        private static readonly string[] ControlFlags = {
            "dry_run", "confirm", "confirm_simulation_target", "enable_simulation_writes",
            "require_approval", "complete_screen_confirm", "start_plc", "compile_before_download",
            "enable_simulation_support", "force", "compile", "run", "create_group_if_missing"
        };

        private static void CheckControls(Map args)
        {
            foreach (var key in ControlFlags) BoolArg(args,key,false);
            foreach (var key in new[]{"project_path","portal_version","plc_name","unit_name","group_path"})
                if (args.ContainsKey(key) && !(args[key] is string)) throw new ArgumentException(key+" 必须为字符串。");
            if (args.ContainsKey("response_mode") && !Equals(args["response_mode"],"full") && !Equals(args["response_mode"],"compact"))
                throw new ArgumentException("response_mode 必须为 full 或 compact。");
        }

        // Only the union catalog has both engines' parameters. Resolve the concrete
        // contract before dispatch. Do not strip a scope or backup parameter silently.
        private static readonly HashSet<string> EngineFields = new HashSet<string>(StringComparer.Ordinal) {
            "unit_name", "strip_document_info", "namespace", "sw_import_options",
            "compile_mode", "create_group_if_missing", "related_blocks_json"
        };

        private void CheckEngineFields(string name, Map args, string version)
        {
            if (version == null || !args.Keys.Any(EngineFields.Contains)) return;
            var fields = Properties(Lookup(name,version));
            foreach (var key in args.Keys)
                if (EngineFields.Contains(key) && !fields.ContainsKey(key))
                    throw new ArgumentException(version+" 的 "+name+" 不支持参数 "+key+"，请用 tia_get_tool_usage 核对目标版本。");
        }

        private Map AgentDispatch(AgentOptions view,ref string name,ref Map args)
        {
            try {
                CheckControls(args);
                if (_projects == null)
                    CheckEngineFields(name, args, _workerMajor ?? view.Version);
                else {
                    var metadata = PrepareAgentRequest(view, ref name, ref args);
                    if (metadata != null) return metadata;
                }
            } catch (Exception e) {
                var result=ToolResult("工具请求已拒绝："+RootMessage(e),true,null);
                result["diagnostic"]=ToolTextSummary.Failure(name,args,e,RootMessage(e));
                result["request_rejected"]=true;
                AttachWorkflow(name,args,result,null);
                return result;
            }
            // Preserve target logging, version routing, snapshot restrictions, and the original write guards.
            return ExecuteLoggedTool(name,args);
        }

        // Only a rejected preflight is known not to have executed. Never classify an
        // execution or cleanup failure as a request that is safe to submit again.
        private Map PrepareAgentRequest(AgentOptions view, ref string name, ref Map args)
        {
            bool proxy=name==ReadName;
            if (IsDiscovery(name)) {
                string version=PortalRoute.Requested(args);
                PortalRoute.RequireMatch(view.Version,version);
                version=version??view.Version;
                if (name==FindName) {
                    var hits=Discover(view,version,args);
                    return ToolResult(_json.Serialize(hits),false,hits);
                }
                string target=StringArg(args,"tool_name");
                if (!proxy) {
                    var info=Usage(view,version,Lookup(target,version));
                    return ToolResult(_json.Serialize(info),false,info);
                }
                var nested=Value(args,"arguments") as Map;
                if (nested==null) throw new ArgumentException("arguments 必须是对象。");
                var input=new Map(nested);
                BindTarget(input,args,version);
                version=PortalRoute.Requested(input)??version;
                var definition=Lookup(target,version);
                CheckProxy(definition,input);
                if (version!=null && Properties(definition).ContainsKey("portal_version")) input["portal_version"]=version;
                name=target;
                args=input;
            }
            if (proxy) CheckControls(args);
            if (view.Compact && !proxy && !CoreTool(name,view.Version))
                throw new ArgumentException("精简模式未列出此工具。请先 tia_find_tools，写入等操作须切换到 full 专用入口。");
            if (view.Version!=null && !NativeV21) {
                PortalRoute.RequireMatch(view.Version,PortalRoute.Requested(args));
                var tool=Lookup(name,view.Version);
                if (Properties(tool).ContainsKey("portal_version")) args["portal_version"]=view.Version;
            }
            if (args.Keys.Any(EngineFields.Contains))
                CheckEngineFields(name,args,PortalRoute.Requested(args) ?? view.Version);
            if (name=="tia_simulation_start" || name=="tia_simulation_download") {
                string version=PortalRoute.Requested(args) ?? view.Version;
                if (version!=null) {
                    if (version=="V21" && name=="tia_simulation_download" && Equals(Value(args,"dry_run"),true))
                        throw new ArgumentException("V21 暂无下载预检，未执行下载。");
                    var tool=Lookup(name,version);
                    foreach (string key in RequiredFields(tool))
                        if (!args.ContainsKey(key) || string.IsNullOrWhiteSpace(Convert.ToString(args[key])))
                            throw new ArgumentException(version+" 缺少参数："+key);
                    foreach (string key in args.Keys)
                        if (key!="portal_version" && key!="project_path" && !Properties(tool).ContainsKey(key))
                            throw new ArgumentException(version+" 不支持该仿真参数："+key);
                }
            }
            return null;
        }
    }
}
