using System;
using System.Linq;
using TiaPortalSourceBridge.Configuration;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Mcp
{
    internal static class CliEngineering
    {
        internal static int Run(string command,string[] args,AppConfig config,string projectOverride,string operationId,Func<OpennessSession,int> run)
        {
            if (command == "project-activity") {
                Console.WriteLine(new System.Web.Script.Serialization.JavaScriptSerializer().Serialize(ProjectOperationGuard.Inspect(config.ProjectPath)));
                return 0;
            }
            if (command == "resolve-operation") {
                if (string.IsNullOrWhiteSpace(projectOverride) || !args.Contains("--confirm"))
                    throw new ArgumentException("核对目标工程后必须提供 --project、--operation-id 和 --confirm。");
                if (ProjectOperationGuard.ResolveStopped(config.ProjectPath, operationId) == 0)
                    throw new InvalidOperationException("没有匹配的未决操作编号。");
                return 0;
            }
            bool mutation = !(command.StartsWith("list-", StringComparison.Ordinal) || command == "archive-copy" ||
                command == "inspect-hmi-tags" || command == "export-review-context" || command == "export-plc" ||
                (command == "export" && !config.CompileBeforeExport));
            using (var lease = ProjectOperationGuard.Enter(config.ProjectPath, "cli:" + command, "", mutation)) {
                OpennessSession session;
                try { session = OpennessSession.Open(config); }
                catch { lease.Complete(true); throw; }
                using (session)
                {
                    if (mutation) Console.Error.WriteLine("工程操作编号：" + lease.OperationId);
                    try {
                        if (mutation) new ProjectIndexStore(config.ProjectPath, config.TiaPortalVersion).MarkDirty(null, "cli:" + command);
                    } catch { lease.Complete(true); throw; }
                    try {
                        int result = run(session);
                        lease.Complete(result != 0);
                        return result;
                    }
                    catch (Exception ex) {
                        if (!(ex is UnconfirmedImportException) && !ProjectOperationGuard.IsTransportFailure(ex)) lease.Complete(true);
                        throw;
                    }
                }
            }
        }
    }
}
