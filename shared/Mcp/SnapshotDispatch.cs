using System;
using System.Collections.Generic;
using System.IO;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private bool CanUseSnapshot(string name, Dictionary<string,object> args)
        {
            if (args == null) return false;
            bool block = IsBlockSnapshotRead(name) && StringArg(args,"read_mode")=="cache";
            if (!block && name != "tia_get_project_tree" && name != "tia_find_references" && name != "tia_get_task_context") return false;
            if (BoolArg(args,"refresh_catalog",false) || (name=="tia_get_task_context" && BoolArg(args,"hydrate",true))) return false;
            string project = StringArg(args,"project_path");
            if (string.IsNullOrWhiteSpace(project)) return false;
            ValidateRoute(args);
            return File.Exists(project) && (block || new ProjectIndexStore(project,PortalRoute.FromProject(project)).Exists);
        }

        internal bool IsSnapshotRequest(Dictionary<string,object> request)
        {
            // A version-pinned client must pass the same outer validation as a normal tool call.
            if (AgentOptions.Default.Version != null || request.ContainsKey(AgentOptions.Field)) return false;
            if (!Equals(Value(request,"method"),"tools/call")) return false;
            var parameters = Value(request,"params") as Dictionary<string,object>;
            try {
                string name;
                Dictionary<string,object> args;
                ReadCallParameters(parameters,out name,out args);
                CheckControls(args);
                // Full validation needs the version catalog on the dispatcher thread.
                foreach (string key in args.Keys) if (EngineFields.Contains(key)) return false;
                return CanUseSnapshot(name,args);
            }
            catch (Exception) { return false; } // Let the normal protocol validation report this request.
        }

        private Dictionary<string,object> ReadSnapshot(string name, Dictionary<string,object> args)
        {
            string project = Path.GetFullPath(StringArg(args,"project_path"));
            string version=PortalRoute.FromProject(project);
            CheckSnapshotProfile(name,version);
            var store = new ProjectIndexStore(project,version);
            if (IsBlockSnapshotRead(name)) {
                BlockReadMode(args);
                return ReadCachedSnapshot(name,args,store);
            }
            var result = CallIndexTool(name,args,null,store);
            var json = new JavaScriptSerializer { MaxJsonLength=32*1024*1024 };
            var data = result["structuredContent"] as Dictionary<string,object>;
            if (data == null) result["structuredContent"] = data = (Dictionary<string,object>)json.DeserializeObject(json.Serialize(result["structuredContent"]));
            data["project_path"]=project;
            data["source"]="index_cache";
            return result;
        }

        private static string SnapshotFailure(Dictionary<string,object> result)
        {
            var data = Value(result,"structuredContent") as Dictionary<string,object>;
            const string fallback = "快照读取未完成，请核对索引范围、对象与逐项错误。";
            if (data == null) return fallback;
            var items = Value(data,"items") as IEnumerable<Dictionary<string,object>>;
            foreach (var row in items ?? new[]{data}) {
                if (!Equals(Value(row,"ok"),false)) continue;
                string code = StringArg(row,"code");
                if (code.Length != 0) return "快照读取未完成："+code+"，请核对逐项错误。";
            }
            return fallback;
        }

        // Uses a per-call store and serializer. This thread never touches an Openness object or the host's protocol writer.
        internal string ReadSnapshotReply(Dictionary<string,object> request)
        {
            var parameters = (Dictionary<string,object>)Value(request,"params");
            string name = StringArg(parameters,"name");
            var args = (Dictionary<string,object>)Value(parameters,"arguments");
            var log = ExecutionLog.Begin(_configPath,"MCP",name,StringArg(args,"project_path"));
            using (var metrics = OperationMetrics.Begin()) {
                Dictionary<string,object> result;
                try {
                    string mode = StringArg(args,"response_mode");
                    if (mode!="" && mode!="compact" && mode!="full") throw new ArgumentException("response_mode 必须为 full 或 compact。");
                    result=ReadSnapshot(name,args);
                    if (mode=="compact") CompactResponse(result);
                    bool failed=Equals(Value(result,"isError"),true);
                    log.Update(failed?"failed":"completed",failed?SnapshotFailure(result):"读取索引快照完成",true);
                } catch (Exception ex) {
                    result=ToolResult("操作失败："+RootMessage(ex),true,null);
                    result["diagnostic"]=ToolTextSummary.Failure(name,args,ex,RootMessage(ex));
                    log.Update("failed",RootMessage(ex),true);
                }
                AttachWorkflow(name,args,result,log);
                ToolTextSummary.Apply(name,args,result);
                metrics.Attach(result);
                var json = new JavaScriptSerializer { MaxJsonLength=32*1024*1024 };
                return json.Serialize(new { jsonrpc="2.0", id=Value(request,"id"), result=result });
            }
        }
    }
}
