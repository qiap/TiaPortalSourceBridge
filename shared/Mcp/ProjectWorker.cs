using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Mcp
{
    // Only raised after handing a mutation to the transport. A local validation
    // or routing failure before sending must not be reported as a possible write.
    internal sealed class WorkerOutcomeUnknownException : IOException
    {
        internal WorkerOutcomeUnknownException(Exception cause)
            : base("后台响应中断，执行结果未确认。请先核对连接、操作记录和工程，不要重发写入。 " + cause.Message, cause) {}
    }

    internal interface IProjectWorker : IDisposable
    {
        bool IsAlive { get; }
        bool IsBusy { get; }
        Dictionary<string, object> Describe();
        Dictionary<string, object> Call(string tool, Dictionary<string, object> arguments);
    }

    // A separate STA executable owns each project's Siemens assemblies and Openness objects.
    internal sealed class ProjectWorker : IProjectWorker
    {
        private readonly Process process;
        private readonly StreamWriter input;
        private readonly JavaScriptSerializer json = new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024, RecursionLimit = 128 };
        private readonly int timeoutMs;
        private readonly DiagnosticLogWriter workerLog;
        private readonly string logPath;
        private Task<string> pending;
        private int requestId;
        private string pendingTool;
        private object lateResult;
        private string lateTool;
        private int? lateRequestId;

        private static bool IsStateProbe(string tool)
        {
            return tool == "tia_connection_status" || tool == "tia_list_open_projects";
        }
        private bool disposed;
        private bool broken, pendingMutation;
        private readonly bool ownedEngineeringWorker;
        private readonly string workerExe,workerVersion;

        internal ProjectWorker(string executable, string configPath, string identity, int timeoutMs = 0)
        {
            int seconds;
            this.timeoutMs = timeoutMs > 0 ? timeoutMs : int.TryParse(Environment.GetEnvironmentVariable("TIA_BRIDGE_REQUEST_TIMEOUT_SECONDS"), out seconds) && seconds >= 1 && seconds <= 3600 ? seconds * 1000 : 600000;
            string directory = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)), "logs", "project-workers");
            Directory.CreateDirectory(directory);
            string key;
            using (var sha = SHA256.Create()) key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(identity.ToUpperInvariant()))).Replace("-", "").Substring(0, 20);
            logPath = Path.Combine(directory, key + ".log");
            workerLog = new DiagnosticLogWriter(logPath);
            var start = new ProcessStartInfo(executable, "mcp-project-worker --config " + Quote(configPath))
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
                StandardOutputEncoding = new UTF8Encoding(false), StandardErrorEncoding = new UTF8Encoding(false)
            };
            workerExe=executable; workerVersion=PortalRoute.FromIdentity(identity);
            start.EnvironmentVariables[PortalRoute.WorkerEnvironmentKey] = workerVersion;
            ownedEngineeringWorker = !identity.StartsWith("local:",StringComparison.OrdinalIgnoreCase);
            WorkerParentLifetime.Configure(start,ownedEngineeringWorker);
            process = new Process { StartInfo = start };
            process.ErrorDataReceived += delegate(object sender, DataReceivedEventArgs e)
            {
                if (e.Data == null) return;
                workerLog.WriteLine(DateTime.UtcNow.ToString("o") + " " + e.Data);
            };
            try
            {
                if (!process.Start()) throw new InvalidOperationException("无法启动项目后台进程。");
                // The pipe protocol stays UTF-8 even when mcp-host runs in a legacy Chinese console.
                input = new StreamWriter(process.StandardInput.BaseStream, new UTF8Encoding(false), 65536) { AutoFlush = true };
                process.BeginErrorReadLine();
            }
            catch
            {
                // Construction failed before the first request. Release only our own child.
                try {
                    if (!process.HasExited) { process.Kill(); process.WaitForExit(2000); }
                } catch (InvalidOperationException) { /* Process.Start failed or child exited. */ }
                catch (System.ComponentModel.Win32Exception ex) { workerLog.WriteLine(ex.Message); }
                finally { process.Dispose(); }
                throw;
            }
        }

        private static string Quote(string value)
        {
            // Config is a filename, so a double quote/newline cannot be part of a valid Windows path.
            if (value.IndexOfAny(new[] { '"', '\r', '\n' }) >= 0) throw new ArgumentException("配置路径包含非法字符。");
            return "\"" + Path.GetFullPath(value) + "\"";
        }
        public bool IsAlive { get { return !disposed && !process.HasExited; } }
        public bool IsBusy { get { return pending != null && !pending.IsCompleted; } }
        private Dictionary<string, object> ParseResponse(string line)
        {
            if (line == null) throw new IOException("项目后台进程已断开；操作结果可能未知，请核实后显式重新连接。日志：" + logPath);
            var reply = json.DeserializeObject(line) as Dictionary<string, object>;
            if (reply == null || !reply.ContainsKey("id") || !Equals(reply["id"],requestId) ||
                !reply.ContainsKey("jsonrpc") || !Equals(reply["jsonrpc"],"2.0") ||
                reply.ContainsKey("result") == reply.ContainsKey("error"))
                throw new IOException("项目后台返回了无效响应，不会自动重试。日志：" + logPath);
            if (reply.ContainsKey("error"))
            {
                var error = reply["error"] as Dictionary<string,object>;
                object code, message;
                if (error == null || !error.TryGetValue("code",out code) || !(code is int) ||
                    !error.TryGetValue("message",out message) || !(message is string))
                    throw new IOException("项目后台错误帧格式无效。日志：" + logPath);
                // A framed error consumes exactly one request. For a write its outcome still needs verification.
                if (pendingMutation) throw new IOException("写入结果未确认，请先核实工程，不要重试。后台返回：" + message);
                return new Dictionary<string,object> {
                    { "isError",true }, { "content",new object[]{new { type="text",text=(string)message }} },
                    { "structuredContent",new Dictionary<string,object>{{"error",message},{"rpc_code",code},{"worker_available",true}} }
                };
            }
            var result = reply["result"] as Dictionary<string, object>;
            if (result == null) throw new IOException("项目后台结果格式错误。");
            return result;
        }
        public Dictionary<string, object> Describe()
        {
            if (pending != null && pending.IsCompleted)
            {
                // Parse every frame to validate synchronization, including a late status
                // probe. A second timeout while reconciling must not erase the original
                // operation's evidence or relabel it with the status request's id.
                object completed;
                try {
                    completed = ParseResponse(pending.GetAwaiter().GetResult());
                    // A matching reply reconciles the write. A lost/malformed
                    // response must keep the mutation guard until explicit recovery.
                    pendingMutation = false;
                } catch (Exception ex) {
                    broken = true;
                    completed = new { error = ex.Message, outcome_unknown = pendingMutation, automatic_retry = false };
                }
                if (lateResult == null || !IsStateProbe(pendingTool)) {
                    lateTool = pendingTool;
                    lateRequestId = requestId;
                    lateResult = completed;
                }
                pending = null;
            }
            return new Dictionary<string, object> {
                { "worker_process_id", process.Id }, { "worker_alive", IsAlive },
                { "worker_state", !IsAlive ? "exited" : broken ? "faulted" : pending != null ? "busy_outcome_unknown" : "ready" },
                { "request_id", requestId }, { "request_timeout_ms", timeoutMs }, { "recovery", pending != null ? "查询 tia_connection_status 获取最终结果；不要重复提交写入。" : broken ? "核实工程状态后显式 tia_connect；不会自动重放。" : "" }, { "pending_tool", pending == null ? "" : pendingTool }, { "late_tool", lateTool ?? "" }, { "late_request_id", lateRequestId }, { "late_result", lateResult }, { "log_path", logPath }
            };
        }
        public Dictionary<string, object> Call(string tool, Dictionary<string, object> arguments)
        {
            if (pending != null) throw new InvalidOperationException("该项目上次请求超时，禁止继续或重试写入；请先查询 tia_connection_status 核实延迟结果。");
            if (!IsAlive || broken) throw new IOException("项目后台进程不可用；不会自动重放操作，请核实后显式调用 tia_connect。日志：" + logPath);
            // Serialization happens before touching the pipe and cannot desynchronize a healthy worker.
            var frame = json.Serialize(new { jsonrpc = "2.0", id = requestId + 1, method = "tools/call", @params = new { name = tool, arguments = arguments } });
            requestId++;
            pendingTool = tool;
            pendingMutation = ProjectOperationGuard.IsMutation(tool,arguments);
            if (!IsStateProbe(tool)) { lateResult = null; lateTool = null; lateRequestId = null; }
            try
            {
                pending = SendReceive(frame);
                if (!pending.Wait(timeoutMs)) {
                    var trust = ownedEngineeringWorker ? Openness.OpennessTrust.Inspect(workerVersion,workerExe) : null;
                    string hint = trust!=null && !trust.matched ? " " + trust.Hint() : "";
                    throw new TimeoutException("项目请求超时，后台操作可能仍在执行。不会重试或终止写入，请查询 tia_connection_status。日志：" + logPath + hint);
                }
                string line = pending.GetAwaiter().GetResult();
                pending = null;
                var result = ParseResponse(line);
                pendingMutation = false;
                return result;
            }
            catch (TimeoutException) { throw; }
            catch (Exception ex) {
                broken = true;
                if (pending != null && pending.IsCompleted) pending = null;
                if (pendingMutation) throw new WorkerOutcomeUnknownException(ex);
                throw;
            }
        }
        private async Task<string> SendReceive(string line)
        {
            await input.WriteLineAsync(line).ConfigureAwait(false);
            return await process.StandardOutput.ReadLineAsync().ConfigureAwait(false);
        }

        internal bool CanRenewForRead(string tool, Dictionary<string,object> args)
        {
            // Only the next independent read may renew a dead read worker. Never resubmit the failed request.
            return !disposed && pending == null && !pendingMutation && (broken || !IsAlive)
                && !ProjectOperationGuard.IsMutation(tool,args) && tool != "tia_connect";
        }

        internal bool Discovering { get { return pendingTool=="tia_list_open_projects" && IsBusy; } }
        internal bool AwaitingLateResult { get { return pending != null; } }

        public void Dispose()
        {
            if (disposed) return;
            disposed = true;
            // EOF lets a running request finish, then releases Openness. Never kill a possible write.
            try { input.Close(); } catch (IOException) { } catch (InvalidOperationException) { }
            // An attached project/discovery helper doing a confirmed read can be reclaimed if Openness hangs.
            // Local simulation workers and a worker handling a mutation are never forcibly stopped here.
            if (!IsBusy || (ownedEngineeringWorker && !pendingMutation)) {
                try {
                    if (!process.WaitForExit(2000) && ownedEngineeringWorker && !pendingMutation) {
                        process.Kill(); process.WaitForExit(2000);
                    }
                } catch (InvalidOperationException) {} catch (System.ComponentModel.Win32Exception) {}
            }
            process.Dispose();
        }
    }
}
