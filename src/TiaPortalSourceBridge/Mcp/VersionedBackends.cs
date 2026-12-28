using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Configuration;

namespace TiaPortalSourceBridge.Mcp
{
    // Keep incompatible Siemens assemblies in the existing per-project STA processes.
    internal sealed partial class McpServer
    {
        private object[] _mergedToolDefinitions;
        private readonly Dictionary<string, IProjectWorker> _localWorkers = new Dictionary<string, IProjectWorker>(StringComparer.OrdinalIgnoreCase);
        internal object[] DashboardToolDefinitions() { return PublishedTools(new AgentOptions(false,null)); }
        internal Dictionary<string, object> DashboardRead(string name, Dictionary<string, object> arguments)
        {
            if (!new[] { "tia_list_open_projects", "tia_list_plcs", "tia_read_hardware_configuration", "tia_list_tag_tables", "tia_read_tag_table", "tia_build_project_index", "tia_query_cross_references" }.Contains(name))
                throw new ArgumentException("看板状态接口只允许读取工程与设备信息。");
            return CallTool(name, arguments);
        }
        // Only the validated cylinder workflow calls this entry point. It is never
        // exposed as an arbitrary tool-name/arguments endpoint in the HTTP API.
        internal Dictionary<string, object> DashboardCylinderCall(string name, Dictionary<string, object> arguments)
        {
            if (!new[] { "tia_connection_status", "tia_import_blocks_batch", "tia_save_project", "tia_compile_plc", "tia_read_block" }.Contains(name))
                throw new ArgumentException("气缸写入流程不支持此操作。");
            if (name == "tia_read_block") { arguments = new Dictionary<string,object>(arguments); arguments["read_mode"]="live"; }
            return CallTool(name, arguments);
        }
        internal Dictionary<string, object> DashboardTagReviewCall(Dictionary<string, object> arguments)
        {
            return CallTool("tia_write_tag_table_review", arguments);
        }
        internal Dictionary<string, object> DashboardReviewedBlocksCall(Dictionary<string, object> arguments)
        {
            return CallTool("tia_write_reviewed_blocks", arguments);
        }
        internal Dictionary<string, object> DashboardPeripheralCall(string action, Dictionary<string, object> arguments)
        {
            if (!new[] { "start", "status", "stop" }.Contains(action)) throw new ArgumentException("Unsupported peripheral action");
            return CallTool("tia_simulation_peripheral_" + action, arguments);
        }
        internal Dictionary<string, object> DashboardWorkbenchCall(string operation, Dictionary<string, object> arguments)
        {
            switch(operation) {
                case "block-read": return CallTool("tia_read_block",arguments);
                case "compare": return CallTool("tia_compare_projects",arguments);
                case "logic-preview": case "logic-status": return CallTool("tia_read_logic_patch_plan",arguments);
                case "logic-apply": return CallTool("tia_write_logic_patch",arguments);
                case "download-preflight": case "download-apply": return CallTool("tia_simulation_download",arguments);
                default: throw new ArgumentException("看板工作区不支持此操作。");
            }
        }
        internal Dictionary<string, object> DashboardHmiCompanionCall(bool apply, Dictionary<string, object> arguments)
        {return CallTool(apply?"tia_write_hmi_companion":"tia_read_hmi_companion_plan",arguments);}
        private string BackendRoot()
        {
            foreach (string start in new[] { Path.GetDirectoryName(_configPath), AppDomain.CurrentDomain.BaseDirectory })
                for (var dir = new DirectoryInfo(start); dir != null; dir = dir.Parent)
                {
                    string candidate = Path.Combine(dir.FullName, "engines", "v21");
                    if (File.Exists(Path.Combine(candidate, "mcp-config.json"))) return candidate;
                }
            throw new DirectoryNotFoundException("缺少合并版 V21 引擎 engines/v21，请运行 Build-All.ps1。");
        }
        private IProjectWorker CreateVersionedWorker(string identity)
        {
            if (PortalRoute.FromIdentity(identity) != "V21")
                return new ProjectWorker(System.Reflection.Assembly.GetEntryAssembly().Location, _configPath, identity);
            string root = BackendRoot();
            return new ProjectWorker(Path.Combine(root, "src", "TiaPortalSourceBridge", "bin", "Release", "net48", "TiaPortalSourceBridge.exe"), Path.Combine(root, "mcp-config.json"), identity);
        }
        private object[] _native21;
        private object[] Native21Tools()
        {
            if (_native21 == null) {
                var json = new JavaScriptSerializer { MaxJsonLength = 16 * 1024 * 1024 };
                var rows = (object[])json.DeserializeObject(File.ReadAllText(Path.Combine(BackendRoot(),"tool-catalog.json")));
                _native21 = rows.Cast<Dictionary<string,object>>().Where(t => !IsDiscovery(StringArg(t,"name"))).ToArray();
            }
            return _native21;
        }

        // Build the neutral view on copies. Keep each engine's required fields and defaults
        // separate for tools/list with a pinned release and for tia_get_tool_usage.
        private IEnumerable<Dictionary<string,object>> VersionTools(string version)
        {
            if (version == null) return ToolDefinitions().Cast<Dictionary<string,object>>();
            if (version != "V21") return LocalToolDefinitions().Cast<Dictionary<string,object>>().Select(RoutedTool);
            var profiles = new JavaScriptSerializer().Deserialize<PortalToolProfiles>(
                File.ReadAllText(Path.Combine(BackendRoot(),"mcp-config.json")));
            if (profiles == null) throw new InvalidDataException("无法读取 V21 工具组配置。");
            var native = Native21Tools().Cast<Dictionary<string,object>>()
                .Where(t => PortalToolProfiles.Allows(profiles.ToolProfiles,GetToolProfile(StringArg(t,"name"))))
                .Select(RoutedTool);
            // Comparison is handled by the unified router, not the V21 worker.
            return native.Concat(LocalToolDefinitions().Cast<Dictionary<string,object>>()
                .Where(t => StringArg(t,"name") == "tia_compare_projects"));
        }

        private static Dictionary<string,object> RoutedTool(Dictionary<string,object> tool)
        {
            var result = new Dictionary<string,object>(tool);
            var schema = new Dictionary<string,object>((Dictionary<string,object>)tool["inputSchema"]);
            var props = new Dictionary<string,object>((Dictionary<string,object>)schema["properties"]);
            schema["properties"] = props;
            result["inputSchema"] = schema;
            string name = StringArg(tool,"name");
            bool local = name.StartsWith("tia_simulation_",StringComparison.Ordinal) ||
                name.StartsWith("tia_generate_",StringComparison.Ordinal) || name=="tia_patch_graph";
            if (local && !props.ContainsKey("project_path"))
                props["project_path"] = StringProperty("可选，用工程路径选择引擎。多工程时请明确指定。");
            if (props.ContainsKey("project_path") && !props.ContainsKey("portal_version"))
                props["portal_version"] = StringProperty("V16 至 V21，须与工程版本一致。");
            return result;
        }

        private object[] ToolDefinitions()
        {
            if (_mergedToolDefinitions != null) return _mergedToolDefinitions;
            var definitions = LocalToolDefinitions().Cast<Dictionary<string,object>>().Select(RoutedTool)
                .ToDictionary(t => StringArg(t,"name"),StringComparer.Ordinal);
            foreach (var native in Native21Tools().Cast<Dictionary<string,object>>()) {
                var tool = RoutedTool(native);
                string name = StringArg(tool,"name");
                Dictionary<string,object> current;
                if (!definitions.TryGetValue(name,out current)) {
                    tool["description"] = "[V21] " + tool["description"];
                    definitions.Add(name,tool);
                    continue;
                }
                var props = Properties(current);
                foreach (var pair in Properties(tool)) {
                    if (props.ContainsKey(pair.Key)) continue;
                    var field = new Dictionary<string,object>((Dictionary<string,object>)pair.Value);
                    field["description"] = "[V21] " + StringArg(field,"description");
                    props.Add(pair.Key,field);
                }
                if (name == "tia_simulation_start" || name == "tia_simulation_download") {
                    // A portable root object: do not force incompatible required fields onto both engines.
                    var schema = (Dictionary<string,object>)current["inputSchema"];
                    schema["required"] = RequiredFields(current).Intersect(RequiredFields(tool)).ToArray();
                    props["project_path"] = StringProperty("V16–V20 必填。V21 多工程时必填，且版本须与目标一致。");
                    props["instance_name"] = StringProperty("主引擎使用受管 BridgeSim_ 实例。V21 默认 TIA_V21_SIM。");
                    current["description"] = name == "tia_simulation_start"
                        ? "仅本机虚拟 PLC，需 confirm=true。V16–V20 还需 project_path，V21 可选 ip、run 等参数。先用 tia_get_tool_usage 查询目标版本。"
                        : "仅本机仿真。主引擎要求 project_path、instance_name，默认预检，实际下载需确认，不自动 RUN。V21 需 ip、confirm=true，不支持预检，默认编译并启动虚拟 PLC。请先用 tia_get_tool_usage 查版本。";
                    if (name=="tia_simulation_download") {
                        props["dry_run"] = BooleanProperty("主引擎默认 true。V21 不支持下载预检，传 true 会拒绝。");
                        props["ip"] = StringProperty("[V21] 必填，须匹配本机虚拟实例。");
                    }
                }
            }
            return _mergedToolDefinitions = definitions.Values.Cast<object>().ToArray();
        }
        // These workers have no project path. Only explicit aggregate status reads
        // reconcile their late replies. Never retry a simulation command here.
        private void AddLocalWorkerStatus(Dictionary<string, object> result, Dictionary<string, object> args)
        {
            if (_localWorkers.Count == 0 || StringArg(args, "project_path").Length != 0) return;
            var data = Value(result, "structuredContent") as Dictionary<string,object>;
            string version = PortalRoute.Requested(args);
            if (data != null) data["local_workers"] = _localWorkers
                .Where(pair => version == null || pair.Key == version)
                .Select(pair => {
                    var state = pair.Value.Describe();
                    state["portal_version"] = pair.Key;
                    return state;
                }).ToArray();
        }

        private bool TryVersionedLocalCall(string name, Dictionary<string, object> arguments, out Dictionary<string, object> result)
        {
            result = null;
            if (_projects == null) return false; // Legacy project workers must never forward recursively.
            bool local = name.StartsWith("tia_simulation_", StringComparison.Ordinal) && name != "tia_simulation_download"
                || name == "tia_generate_lad" || name == "tia_generate_graph" || name == "tia_generate_hmi_configuration" || name == "tia_patch_graph";
            if (!local) return false;
            string version = PortalRoute.Requested(arguments);
            string xmlVersion = name == "tia_patch_graph" ? PortalRoute.XmlVersion(StringArg(arguments, "xml"))
                : name == "tia_generate_graph" ? PortalRoute.XmlVersion(StringArg(arguments, "base_xml")) : null;
            PortalRoute.RequireMatch(version, xmlVersion);
            version = version ?? xmlVersion ?? _projects.GenerationVersion("");
            if (name == "tia_simulation_stop" && version != "V21")
                throw new ArgumentException("tia_simulation_stop 需要 portal_version=V21；V16 至 V20 请使用 tia_simulation_control。");
            if (version == "V21" && name.StartsWith("tia_simulation_", StringComparison.Ordinal) && !new[] { "tia_simulation_status", "tia_simulation_start", "tia_simulation_stop" }.Contains(name))
                throw new ArgumentException("该扩展仿真工具尚未适配 V21，请使用 V21 的 status/start/stop/download 接口。");

            IProjectWorker worker;
            if (_localWorkers.TryGetValue(version, out worker))
            {
                var child = worker as ProjectWorker;
                if (child != null && child.CanRenewForRead(name, arguments))
                {
                    var replacement = CreateVersionedWorker("local:" + version);
                    _localWorkers[version] = replacement;
                    worker.Dispose();
                    worker = replacement;
                }
            }
            else
            {
                worker = CreateVersionedWorker("local:" + version);
                _localWorkers.Add(version, worker);
            }
            var scoped = new Dictionary<string, object>(arguments);
            scoped["portal_version"] = version;
            result = worker.Call(name, scoped);
            return true;
        }
    }
}
