using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        private delegate bool ForwardEngineering(string name, Dictionary<string,object> args, out Dictionary<string,object> result);
        private ForwardEngineering forwardEngineering = null;
        // Only standalone raw workers can reach project dispatch without a router-supplied project_path.
        // Bind the discovery result before entering a guarded invocation, before any engineering mutation.
        private Dictionary<string,object> ExecuteImplicitProject(string name, Dictionary<string,object> args, string project)
        {
            var bound = new Dictionary<string,object>(args);
            bound["project_path"] = project;
            ValidateRoute(bound);
            return ExecuteLoggedTool(name,bound);
        }
        private Dictionary<string, object> ExecuteLoggedTool(string name, Dictionary<string, object> args)
        {
            // Only the client-facing server records the call. Project workers execute
            // the same RPC internally and would otherwise report it a second time.
            ExecutionLog log = null;
            ProjectOperationGuard operation = null;
            try {
                if (_projects == null) WorkerParentLifetime.Enter(ProjectOperationGuard.IsMutation(name,args));
                ValidateRoute(args);
                string project = StringArg(args, "project_path");
                bool snapshot = CanUseSnapshot(name,args);
                string mode=StringArg(args,"response_mode");
                if (mode!="" && mode!="compact" && mode!="full") throw new ArgumentException("response_mode 必须为 full 或 compact。");
                Dictionary<string,object> forwarded;
                if (!snapshot && forwardEngineering != null && forwardEngineering(name,args,out forwarded)) return forwarded;
                if (_projects != null) {
                    var target = new[] { project, StringArg(args, "plc_name"), StringArg(args, "block_name"), StringArg(args, "table_name") };
                    log = ExecutionLog.Begin(_configPath, "MCP", name, string.Join(" · ", target.Where(s => !string.IsNullOrWhiteSpace(s))), StringArg(args, "bridge_operation_id"));
                }
                if (_projects == null && !string.IsNullOrWhiteSpace(project) && !snapshot) {
                    bool mutation = ProjectOperationGuard.IsMutation(name,args);
                    // A pending/declined approval is not a mutation attempt. Keep the
                    // existing operation ID available for the first approved submission.
                    if(mutation && name=="tia_import_local_files") {
                        Guid id;
                        string root=ChangeReview.Root(_configPath);
                        if(Guid.TryParse(StringArg(args,"bridge_operation_id"),out id) &&
                           id!=Guid.Empty && ChangeReview.Exists(root,id.ToString("N")))
                            ChangeReview.Ready(root,project,StringArg(args,"plc_name"),id.ToString("N"),name);
                    }
                    operation = ProjectOperationGuard.Enter(project, name, StringArg(args,"bridge_operation_id"),mutation,
                        mutation ? ProjectOperationGuard.RequestKey(args) : null);
                }
                preparedIndexContext = null;
                if (project.Length>0) {
                    try { InvalidateIndexBeforeMutation(name, args); }
                    catch { if (operation!=null) operation.Complete(true); throw; }
                }
                var result = snapshot ? ReadSnapshot(name,args) : CallValidatedTool(name, args);
                if (_projects!=null || project.Length>0) AttachIndexHint(name, args, result);
                if (operation != null) {
                    object resultData = Value(result, "structuredContent");
                    bool uncertain = Equals(IndexProperty(resultData, "outcome_unknown"), true) ||
                        Equals(IndexProperty(resultData, "state"), "outcome_unknown");
                    if (!uncertain) operation.Complete(Equals(Value(result, "isError"), true));
                }
                // Project workers format the text summary before routing the response.
                // Attach evidence here too, but only the client-facing layer has a log.
                AttachWorkflow(name,args,result,log);
                if (log != null) {
                    bool failed = Equals(Value(result, "isError"), true);
                    var data = Value(result, "structuredContent") as Dictionary<string, object>;
                    bool warnings = data != null && (Equals(Value(data, "needs_review"), true) ||
                        Convert.ToString(Value(data, "state")) == "needs_review" ||
                        (Value(data, "warnings") is ICollection && ((ICollection)data["warnings"]).Count > 0) ||
                        (Value(data, "warning_count") is int && (int)data["warning_count"] > 0));
                    string message = failed ? "工具返回错误" : warnings ? "调用完成，有警告需检查" : "调用完成";
                    if (failed) {
                        var content = Value(result, "content") as IEnumerable;
                        var first = content == null ? null : content.OfType<Dictionary<string, object>>().FirstOrDefault();
                        if (first != null && Value(first, "text") != null) message = Convert.ToString(first["text"]);
                    }
                    log.Update(failed ? "failed" : warnings ? "warning" : "completed", message, true);
                }
                return result;
            } catch (Exception ex) {
                if (operation != null && !ProjectOperationGuard.IsTransportFailure(ex)) operation.Complete(true);
                string message = RootMessage(ex);
                var failure = ToolResult("操作失败：" + message, true, null);
                failure["diagnostic"] = ToolTextSummary.Failure(name, args, ex, message);
                AttachWorkflow(name,args,failure,log);
                if (log != null) log.Update(ex is TimeoutException || ex is WorkerOutcomeUnknownException ? "unknown" : "failed", message, true);
                return failure;
            } finally {
                try { if (operation != null) operation.Dispose(); }
                finally { if (_projects == null) WorkerParentLifetime.Leave(); }
            }
        }
    }
}
