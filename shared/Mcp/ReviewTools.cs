using System;
using System.IO;
using System.Linq;
using Map=System.Collections.Generic.Dictionary<string,object>;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private static Map LadTestTool() {
            return Tool("tia_test_lad","只读 LAD 离线对照。仅解析提供的 XML，不访问博途或 PLC。可遍历至多 10 个布尔输入，或提供自定义用例。结果仅代表当前网络。",
                ObjectSchema(new[]{"before_xml"},
                    Property("before_xml",StringProperty("改前单块 SimaticML XML，或单独测试的块 XML。")),
                    Property("after_xml",StringProperty("改后同名同类型块 XML，可省略。")),
                    Property("network",Dict("type","integer","minimum",0,"maximum",256,"description","从 1 开始，默认 1。填 0 仅列出网络与差异。")),
                    Property("cases",Dict("type","array","minItems",1,"maxItems",1024,"description","按 inputs 给齐布尔值，可用 expected 检查改后输出。省略自动遍历。",
                        "items",ObjectSchema(new[]{"inputs"},Property("label",StringProperty("用例名称")),
                            Property("inputs",Dict("type","object","additionalProperties",Dict("type","boolean"))),
                            Property("expected",Dict("type","object","additionalProperties",Dict("type","boolean")))))),
                    Property("max_rows",Dict("type","integer","minimum",1,"maximum",1024,"description","默认展示 32 行，优先返回存在差异或断言失败的用例。统计覆盖所有用例。"))),
                true,false,true);
        }
        private static Map ApprovalQueryTool() {
            return Tool("tia_get_change_review","只读查询本机 AI 变更审批状态，不能批准或执行。必须提供原工程、PLC 和审批编号。",
                ObjectSchema(new[]{"project_path","plc_name","review_id"},Property("project_path",StringProperty("原工程绝对路径。")),
                    Property("plc_name",StringProperty("预览中返回的目标 PLC 完整名称。")),
                    Property("review_id",StringProperty("预览中 review.id 的值。"))),true,false,true);
        }
        internal static object LadAnalysis(Map args) {
            if(args.ContainsKey("cases") && !(args["cases"] is object[]) ||
               args.ContainsKey("after_xml") && !(args["after_xml"] is string))
                throw new ArgumentException("cases 需要数组，after_xml 需要 XML 字符串。");
            return LadOffline.Analyze(Value(args,"before_xml") as string,Value(args,"after_xml") as string,
                IndexInt(args,"network",1,0,256),Value(args,"cases") as object[],IndexInt(args,"max_rows",32,1,1024));
        }
        internal static Map DemoLad(bool changed) {
            var args=Dict("block_name","DemoRelay","block_number",10,"networks_json",
                "[{\"title\":\"示例许可\",\"coil\":\"Ready\",\"branches\":[[{\"symbol\":\"Enable\"},{\"symbol\":\"Block\",\"negated\":"+
                (changed?"true":"false")+"}],[{\"symbol\":\"Test\"}]]}]");
            return args;
        }
        private Map ReviewQuery(string name,Map args) {
            if(name=="tia_test_lad") {
                var result=LadAnalysis(args);
                bool mismatch=Convert.ToInt32(IndexProperty(result,"failed"))>0;
                return ToolResult(mismatch?"存在未满足的改后输出断言。":LadOffline.Scope,mismatch,result);
            }
            var receipt=ChangeReview.Query(ChangeReview.Root(_configPath),StringArg(args,"project_path"),
                StringArg(args,"plc_name"),StringArg(args,"review_id"));
            return ToolResult("仅查询审批状态，本次没有执行工程操作。",false,receipt);
        }
    }
}
