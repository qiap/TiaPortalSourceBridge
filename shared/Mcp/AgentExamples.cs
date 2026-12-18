using System;
using System.Collections;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        // Generated only for usage lookups. Never publish examples in tools/list, or
        // reuse a client's project, token, target address or consent in a template.
        private static Map UsageExample(AgentOptions view, string version, Map tool)
        {
            string name = StringArg(tool,"name");
            var fields = Properties(tool);
            var args = new Map();
            foreach (string key in RequiredFields(tool))
                args[key] = ExampleValue(name, key, (Map)fields[key], version);
            foreach (string key in new[] {"project_path","plc_name","hmi_name","instance_name","dry_run","confirm",
                                          "complete_screen_confirm","portal_version"})
                if (fields.ContainsKey(key)) args[key] = ExampleValue(name,key,(Map)fields[key],version);

            if (name=="tia_test_lad") {
                args["before_xml"]=LadBuilder.Generate(DemoLad(false),version);
                args["after_xml"]=LadBuilder.Generate(DemoLad(true),version);
                args["network"]=1;
            }
            if (name=="tia_read_block" && fields.ContainsKey("read_mode")) args["read_mode"]="live";
            if (name=="tia_read_hmi_editor") args["action"]="catalog";
            if (name=="tia_read_logic_patch_plan") args["plan_id"]="<已生成的方案编号>";
            if (name=="tia_write_hmi_editor") {
                args["id"]="<已校验的方案编号>";
                args["fingerprint"]="<预览返回的方案指纹>";
            }
            if (name=="tia_query_cross_references") args["target_name"]="DemoBlock";
            if (name=="tia_online_connect") args["ip"]="<已核对的目标地址>";
            if (name=="tia_simulation_download" && version=="V21") args["start_plc"]=false;
            var confirmations = args.Keys.Where(k=>k.StartsWith("confirm",StringComparison.Ordinal)
                                                   || k.EndsWith("_confirm",StringComparison.Ordinal)).ToArray();
            var example = Dict("name",name,"arguments",args,"template_only",true,
                               "access",Entry(tool,view)["access"],"confirmation_fields",confirmations);
            if (confirmations.Length>0)
                example["note"]="确认项均为 false。请核对目标和内容，预检后另行取得执行授权。";
            if (name=="tia_simulation_download" && version=="V21")
                example["note"]="V21 无下载预检。这里保留拒绝执行的确认值，仅展示参数结构。";
            return example;
        }

        private static string GraphExample()
        {
            var idle = new { kind="Step", number=1 };
            var active = new { kind="Step", number=2 };
            var start = new { kind="Transition", number=1 };
            var reset = new { kind="Transition", number=2 };
            var model = new {
                block_name="DemoSequence", block_number=100,
                interface_members=new[]{"Start","Reset"}.Select(n=>new {section="Input",name=n,datatype="Bool"}).ToArray(),
                sequences=new[]{new {
                    title="Demo",
                    steps=new[]{new {number=1,name="Idle",initial=true},new {number=2,name="Active",initial=false}},
                    transitions=new[]{"Start","Reset"}.Select((n,i)=>new {number=i+1,name="T"+n,
                        condition=new {branches=new[]{new[]{new {symbol="#"+n}}}}}).ToArray(),
                    branches=new object[0],
                    connections=new[]{new {from=idle,to=start},new {from=start,to=active},
                                      new {from=active,to=reset},new {from=reset,to=idle}}
                }}
            };
            return new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(model);
        }

        private static object ExampleValue(string tool,string key,Map property,string version)
        {
            var choices = Value(property,"enum") as IEnumerable;
            if (choices!=null) return choices.Cast<object>().First();
            string path = @"C:\Example\Demo.ap"+version.Substring(1);
            switch (key) {
                case "portal_version": return version;
                case "project_path": case "project_path_a": return path;
                case "project_path_b": return path.Replace("Demo.","Compare.");
                case "plc_name": case "plc_name_a": case "plc_name_b": return "PLC_1";
                case "hmi_name": return "HMI_1";
                case "instance_name": return "DemoSimulation";
                case "ip": return "<已核对的仿真实例地址>";
                case "block_name": case "query": return "DemoBlock";
                case "block_names": return new[]{"DemoBlock","Main"};
                case "table_name": return "DemoTags";
                case "text_list_name": return "DemoList";
                case "symbol": case "name": return "DemoReady";
                case "names": return new[]{"DemoReady"};
                case "tags": return new[]{Dict("name","DemoReady","type","Bool")};
                case "format": return "scl";
                case "filter": return "CPU";
                case "dry_run": return true;
                case "group_path": case "parent_path": return "/";
                case "aml_path": return @"C:\Example\Demo.aml";
                case "items": return new[]{Dict("file_path",@"C:\Example\DemoBlock.xml","block_name","DemoBlock","group_path","/")};
                case "model_json":
                    if (tool=="tia_generate_hmi_configuration")
                        return "{\"screens\":[{\"name\":\"Demo\",\"number\":10,\"width\":800,\"height\":480,\"items\":[{\"type\":\"Button\",\"name\":\"Sample\",\"left\":20,\"top\":20,\"width\":120,\"height\":40,\"text\":\"示例\"}]}]}";
                    return GraphExample();
                case "items_json":
                    if (tool=="tia_read_documents_batch") return "[{\"block_name\":\"DemoBlock\",\"kind\":\"block\"}]";
                    if (tool=="tia_import_documents_batch") return "[{\"block_name\":\"DemoBlock\",\"s7dcl\":\"<SimaticSD>\"}]";
                    if (tool=="tia_import_sources_batch") return "[{\"format\":\"scl\",\"source\":\"<SCL>\"}]";
                    if (tool=="tia_write_reviewed_blocks") return "[{\"block_name\":\"DemoBlock\",\"group_path\":\"/\",\"xml\":\"<XML>\",\"expected_recovery_signature\":\"<实时指纹>\"}]";
                    return "[{\"xml\":\"<XML>\",\"group_path\":\"/\"}]";
                case "objects_json": return "[{\"kind\":\"screens\",\"group_path\":\"/\",\"xml\":\"<XML>\"}]";
                case "changes_json": return "[{\"op\":\"update\",\"id\":1,\"texts\":{\"zh-CN\":\"示例报警\"}}]";
                case "networks_json": return "[{\"title\":\"示例\",\"coil\":\"DemoReady\",\"branches\":[[{\"symbol\":\"DemoEnable\"}]]}]";
                case "patches_json": return "[{\"op\":\"set_text\",\"xpath\":\"<唯一节点路径>\",\"value\":\"<新文本>\"}]";
                case "plan_json": return "[{\"op\":\"create_subnet\",\"name\":\"DemoNetwork\",\"type_identifier\":\"<目录中的类型标识>\"}]";
                case "dependencies_json": case "rename_json": return "[]";
                case "group_names_json": return "[\"Demo\"]";
                case "parameters_json": case "configuration_json": return "{}";
                case "bridge_operation_id": return "<本次操作的唯一 GUID>";
                case "fingerprint": return "<预览返回的指纹>";
                case "plan_id": return "<预览返回的方案编号>";
                case "review_id": return "<预检返回的 review.id>";
            }
            switch (StringArg(property,"type")) {
                case "boolean": return false;
                case "integer": case "number": return Value(property,"minimum")??1;
                case "array": return new object[0];
                case "object": return new Map();
                default: return "<"+key+">";
            }
        }
    }
}
