using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed class ProjectActivityState
    {
        public bool Busy { get; set; }
        public bool Unresolved { get; set; }
        public bool Unavailable { get; set; }
        public string Reason { get; set; }
        public string[] OperationIds { get; set; }
        public string[] ActiveOperationIds { get; set; }
    }

    // The actual worker owns this handle for the duration of a call. A parent
    // dashboard exiting cannot release it; Windows releases it if the worker dies.
    // Receipts live outside an installation so two installed copies share the guard.
    internal sealed class ProjectOperationGuard : IDisposable
    {
        private sealed class Receipt
        {
            public int version = 1, pid;
            public long process_start;
            public string id, operation_id, request_key, project, tool, state, started, updated;
            public bool mutation;
        }
        private readonly FileStream handle;
        private readonly string directory;
        private readonly Receipt receipt;
        private bool completed, disposed;
        private static JavaScriptSerializer Json() { return new JavaScriptSerializer(); }
        internal static string StorageDirectory(string project)
        {
            string normalized = Path.GetFullPath(project).TrimEnd(Path.DirectorySeparatorChar).ToUpperInvariant();
            string key;
            using (var sha = SHA256.Create()) key = BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(normalized))).Replace("-", "");
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "TiaPortalSourceBridge", "project-activity", key);
        }
        private static bool SharingViolation(IOException ex)
        { int code = ex.HResult & 0xffff; return code == 32 || code == 33; }
        private static FileStream Acquire(string directory, bool create)
        {
            if (create) Directory.CreateDirectory(directory);
            return new FileStream(Path.Combine(directory, "activity.lock"), create ? FileMode.OpenOrCreate : FileMode.Open,
                FileAccess.ReadWrite, FileShare.Read);
        }
        private static IEnumerable<Receipt> ReadReceipts(string directory, string project)
        {
            foreach (string file in Directory.GetFiles(directory, "*.json")) {
                Receipt row;
                FileStream stream;
                try { stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete); }
                catch (FileNotFoundException) { continue; } // An active read completed while Inspect was sampling.
                using (stream)
                using (var reader = new StreamReader(stream)) row = Json().Deserialize<Receipt>(reader.ReadToEnd());
                Guid id, operation;
                if (row == null || row.version != 1 || !Guid.TryParse(row.id, out id) || id == Guid.Empty ||
                    !Guid.TryParse(row.operation_id, out operation) || operation == Guid.Empty || row.pid <= 0 || row.process_start <= 0 ||
                    !string.Equals(Path.GetFullPath(row.project), Path.GetFullPath(project), StringComparison.OrdinalIgnoreCase) ||
                    !new[] { "running", "unknown", "completed", "failed", "resolved" }.Contains(row.state) ||
                    !string.Equals(Path.GetFileNameWithoutExtension(file), row.id, StringComparison.Ordinal))
                    throw new InvalidOperationException("工程执行凭证损坏，无法确认是否仍在执行。");
                yield return row;
            }
        }
        // null is deliberately distinct from stopped (for example access denied).
        private static bool? OwnerAlive(Receipt row)
        {
            try { using (var process = Process.GetProcessById(row.pid)) return !process.HasExited && process.StartTime.ToUniversalTime().Ticks == row.process_start; }
            catch (ArgumentException) { return false; }
            catch (InvalidOperationException) { return false; }
            catch (System.ComponentModel.Win32Exception) { return null; }
        }
        private static void Write(string directory, Receipt row)
        {
            row.updated = DateTime.UtcNow.ToString("o");
            string path = Path.Combine(directory, row.id + ".json"), temp = path + ".tmp";
            File.WriteAllText(temp, Json().Serialize(row), new UTF8Encoding(false));
            if (File.Exists(path)) File.Replace(temp, path, null); else File.Move(temp, path);
        }
        internal static ProjectActivityState Inspect(string project)
        {
            var result = new ProjectActivityState { Reason = "未发现正在执行的工程调用", OperationIds = new string[0], ActiveOperationIds = new string[0] };
            try {
                string directory = StorageDirectory(project);
                if (!Directory.Exists(directory)) return result;
                FileStream probe = null;
                try { if (File.Exists(Path.Combine(directory, "activity.lock"))) probe = Acquire(directory, false); }
                catch (IOException ex) { if (SharingViolation(ex)) result.Busy = true; else throw; }
                try {
                    var running = ReadReceipts(directory, project).Where(r => r.state == "running" || r.state == "unknown").ToArray();
                    result.ActiveOperationIds = result.Busy ? running.Where(r => r.state == "running" && OwnerAlive(r) != false).Select(r => r.operation_id).Distinct().ToArray() : new string[0];
                    result.OperationIds = running.Where(r => r.mutation).Select(r => r.operation_id).Distinct().ToArray();
                    result.Unresolved = result.OperationIds.Length > 0;
                    if (result.Busy) result.Reason = "该工程的后台调用仍在执行；请等待最终结果，不要重新提交。";
                    else if (result.Unresolved) result.Reason = "存在没有最终结果的工程写入，须先核对当前工程；不会自动重放。";
                    if (running.Any(r => OwnerAlive(r) == null)) {
                        result.Unavailable = true;
                        result.Reason = "无法核实旧后台进程身份；请先恢复进程状态查询。";
                    }
                } finally { if (probe != null) probe.Dispose(); }
            } catch (Exception ex) {
                result.Unavailable = true; result.Reason = "无法读取工程执行凭证：" + ex.Message;
            }
            return result;
        }
        internal static ProjectOperationGuard Enter(string project, string tool, string operationId, bool mutation, string requestKey = null)
        {
            string directory = StorageDirectory(project); FileStream handle;
            try { handle = Acquire(directory, true); }
            catch (IOException ex) {
                if (SharingViolation(ex)) throw new InvalidOperationException("另一个后台正在操作此工程；本次请求未执行，请等待并核对结果。", ex);
                throw;
            }
            try {
                // The exclusive OS handle serializes reads with active workers. Only a mutation needs to validate prior write outcomes.
                var rows = mutation ? ReadReceipts(directory, project).ToArray() : new Receipt[0];
                if (mutation && rows.Any(r => (r.state == "running" || r.state == "unknown") && r.mutation))
                    throw new InvalidOperationException("该工程存在未确认结果的旧写入；先核对并明确继续或恢复，不能重复提交。");
                Guid parsed;
                // The OS lock allows one reader only. Reuse one reserved non-v4 receipt name, so a killed read cannot accumulate files.
                string id = mutation ? Guid.NewGuid().ToString("N") : "00000000000000000000000000000001";
                string operation = Guid.TryParse(operationId, out parsed) && parsed != Guid.Empty ? parsed.ToString("N") : (mutation ? id : Guid.NewGuid().ToString("N"));
                if (mutation && !string.IsNullOrEmpty(requestKey) && rows.Any(r => r.operation_id == operation && r.tool == tool &&
                    r.request_key == requestKey && r.state != "resolved"))
                    throw new InvalidOperationException("同一操作编号下的相同写入已有执行凭证，请先核对结果，禁止重复提交。");
                Receipt row;
                using (var process = Process.GetCurrentProcess()) row = new Receipt { id = id, operation_id = operation, request_key = requestKey,
                    project = Path.GetFullPath(project), tool = tool, mutation = mutation, state = "running",
                    pid = process.Id, process_start = process.StartTime.ToUniversalTime().Ticks, started = DateTime.UtcNow.ToString("o") };
                foreach (var abandoned in rows.Where(r => !r.mutation && r.state == "running" && OwnerAlive(r) == false))
                    File.Delete(Path.Combine(directory, abandoned.id + ".json"));
                // Only completed receipts are pruned; unresolved writes are retained.
                foreach (var old in rows.Where(r => r.state != "running" && r.state != "unknown").OrderByDescending(r => r.updated, StringComparer.Ordinal).Skip(256))
                    File.Delete(Path.Combine(directory, old.id + ".json"));
                // A stale read receipt uses the same reserved name as the next reader.
                // Publish last so pruning cannot delete the new row or strand a phantom write.
                Write(directory, row);
                return new ProjectOperationGuard(handle, directory, row);
            } catch { handle.Dispose(); throw; }
        }
        private ProjectOperationGuard(FileStream handle, string directory, Receipt receipt)
        { this.handle = handle; this.directory = directory; this.receipt = receipt; }
        internal void Complete(bool failed)
        {
            if (receipt.mutation) { receipt.state = failed ? "failed" : "completed"; Write(directory, receipt); }
            else File.Delete(Path.Combine(directory, receipt.id + ".json"));
            completed = true;
        }
        internal string OperationId { get { return receipt.operation_id; } }
        internal static string RequestKey(Dictionary<string,object> args)
        {
            object id; Guid operation;
            if (!args.TryGetValue("bridge_operation_id",out id) || !Guid.TryParse(Convert.ToString(id),out operation) || operation==Guid.Empty) return null;
            using (var sha=SHA256.Create())
            using (var stream=new CryptoStream(Stream.Null,sha,CryptoStreamMode.Write))
            using (var writer=new BinaryWriter(stream,new UTF8Encoding(false),true)) {
                foreach (var item in args.Where(p=>p.Key!="response_mode" && p.Key!="bridge_operation_id").OrderBy(p=>p.Key,StringComparer.Ordinal)) {
                    writer.Write(item.Key);
                    writer.Write(item.Value is string ? "s" : "j");
                    writer.Write(item.Value as string ?? new JavaScriptSerializer { MaxJsonLength=64*1024*1024 }.Serialize(item.Value));
                }
                writer.Flush();stream.FlushFinalBlock();
                return BitConverter.ToString(sha.Hash).Replace("-","");
            }
        }
        internal static bool IsTransportFailure(Exception ex)
        {
            for (; ex != null; ex = ex.InnerException) {
                if (ex is TimeoutException || ex is System.Runtime.Remoting.RemotingException ||
                    ex is System.Runtime.InteropServices.COMException || ex is ObjectDisposedException || ex is IOException) return true;
                string type = ex.GetType().FullName;
                if (type.StartsWith("Siemens.Engineering.", StringComparison.Ordinal) &&
                    (type.IndexOf("Communication", StringComparison.OrdinalIgnoreCase) >= 0 ||
                     type.IndexOf("ObjectDisposed", StringComparison.OrdinalIgnoreCase) >= 0)) return true;
            }
            return false;
        }
        public void Dispose()
        {
            if (disposed) return; disposed = true;
            // A failed receipt write must stay unknown instead of fabricating success.
            try {
                if (!completed && receipt.mutation) { receipt.state = "unknown"; Write(directory, receipt); }
                else if (!completed) File.Delete(Path.Combine(directory, receipt.id + ".json"));
            }
            finally { handle.Dispose(); }
        }
        // Called only after explicit recovery was selected and fresh engineering
        // verification passed. Never acknowledges another operation or a live owner.
        internal static int ResolveStopped(string project, string operationId)
        {
            Guid parsed;
            if (!Guid.TryParse(operationId, out parsed) || parsed == Guid.Empty) throw new ArgumentException("无效的原操作编号。");
            string directory = StorageDirectory(project);
            if (!Directory.Exists(directory)) return 0;
            using (var guard = Acquire(directory, true)) {
                var rows = ReadReceipts(directory, project).Where(r => (r.state == "running" || r.state == "unknown") && r.mutation && r.operation_id == parsed.ToString("N")).ToArray();
                if (rows.Any(r => r.state == "running" && OwnerAlive(r) != false)) throw new InvalidOperationException("原后台未确认退出，不能解除未决写入保护。");
                foreach (var row in rows) { row.state = "resolved"; Write(directory, row); }
                return rows.Length;
            }
        }
        internal static bool IsMutation(string name, Dictionary<string, object> args)
        {
            object dry;
            if (name == "tia_import_local_files")
                return args.TryGetValue("dry_run", out dry) && !Equals(dry, true);
            if (name == "tia_simulation_download") {
                // Classic defaults to a preview. V21 accepts a confirmed download without dry_run.
                // A missing confirmation with no explicit write cannot start either download.
                if (args.TryGetValue("dry_run", out dry)) return !Equals(dry, true);
                return args.ContainsKey("confirm");
            }
            if (new[] { "tia_apply_hardware_configuration", "tia_write_hmi_configuration", "tia_update_graph" }.Contains(name)
                && args.TryGetValue("dry_run", out dry) && Equals(dry, true)) return false;
            // Compile may update instance DBs. Unknown project operations fail closed.
            return !(name=="tia_test_lad" || name=="tia_online_diagnose" || name=="tia_online_read" || name=="tia_online_status" || name.StartsWith("tia_read_", StringComparison.Ordinal) || name.StartsWith("tia_list_", StringComparison.Ordinal) ||
                name.StartsWith("tia_query_", StringComparison.Ordinal) || name.StartsWith("tia_get_", StringComparison.Ordinal) ||
                name.StartsWith("tia_search_", StringComparison.Ordinal) || name.StartsWith("tia_generate_", StringComparison.Ordinal) ||
                new[] { "tia_connect", "tia_disconnect", "tia_disconnect_all", "tia_connection_status", "tia_find_references", "tia_build_project_index", "tia_patch_graph", "tia_compare_projects" }.Contains(name));
        }
    }
}
