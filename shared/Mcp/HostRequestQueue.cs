using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Linq;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Mcp
{
    // Each connection has its own reader and bounded reply buffer. Only the dispatcher runs engineering code.
    internal sealed class HostRequestQueue
    {
        private const int MaxClients = 12, MaxOutstanding = 32, MaxQueuedChars = 32 * 1024 * 1024;
        private readonly object gate = new object();
        private readonly List<Job> queue = new List<Job>();
        private readonly HashSet<Client> clients = new HashSet<Client>();
        private readonly string pipeName;
        private NamedPipeServerStream listener;
        private bool closed;
        private int queuedChars;
        private Exception acceptFailure;
        internal const int MaxQueueWaitMs = 90000;
        private readonly int waitMs;
        private readonly Func<Dictionary<string,object>,string> protocolReply;
        private readonly Func<Dictionary<string,object>, string> dispatch;
        private readonly Func<Dictionary<string,object>,bool> canReadCache;
        private readonly Func<Dictionary<string,object>,string> readCache;

        private sealed class Client
        {
            internal NamedPipeServerStream Pipe;
            internal int Outstanding;
            internal bool Closed, Running, Sending;
            internal readonly Queue<string> Replies = new Queue<string>();
        }
        private enum Lane { Engineering, Snapshot, Protocol }
        private sealed class Job
        {
            internal Client Client;
            internal int Chars;
            internal Dictionary<string,object> Request;
            internal object Id;
            internal bool Background, Heartbeat;
            internal Lane Target;
            internal int WaitLimit;
            internal readonly Stopwatch Waiting = Stopwatch.StartNew();
        }

        internal HostRequestQueue(string name, Func<Dictionary<string,object>,string> dispatch, Func<Dictionary<string,object>,bool> cacheCandidate = null,
            Func<Dictionary<string,object>,string> readSnapshot = null, int queueWaitMs = 0,
            Func<Dictionary<string,object>,string> localProtocol = null)
        {
            pipeName = name; this.dispatch = dispatch; canReadCache = cacheCandidate; readCache = readSnapshot; waitMs = queueWaitMs; protocolReply = localProtocol;
        }

        internal void Run()
        {
            Thread accept = Start(Accept, "MCP pipe listener");
            Thread cache = readCache == null ? null : Start(() => Dispatch(Lane.Snapshot), "MCP snapshot reader");
            // Keep the local protocol handler single-threaded and independent of slow snapshot reads.
            Thread protocol = protocolReply == null ? null : Start(() => Dispatch(Lane.Protocol), "MCP local protocol");
            Thread timer = Start(ExpireWaiting, "MCP queue deadlines");
            try { Dispatch(Lane.Engineering); }
            finally {
                Stop(); accept.Join(); timer.Join();
                if (cache != null) cache.Join();
                if (protocol != null) protocol.Join();
            }
            if (acceptFailure != null) throw new IOException("MCP 管道接入失败。", acceptFailure);
        }

        private static Thread Start(ThreadStart work, string name)
        {
            var thread = new Thread(work) { IsBackground = true, Name = name };
            thread.Start();
            return thread;
        }
        private static object Get(Dictionary<string,object> map, string key)
        { object value; return map != null && map.TryGetValue(key,out value) ? value : null; }

        private static string Error(object id, int code, string message)
        {
            return EncodeError(id, new { code=code, message=message }, MaxQueuedChars + 4096);
        }

        internal static string EncodeError(object id, object error, int limit)
        {
            // The serialized id may expand when JSON escapes are added. This also
            // applies to overload and expiry replies, which run on scheduler threads.
            try {
                return new JavaScriptSerializer { MaxJsonLength = limit }.Serialize(
                    new { jsonrpc="2.0", id=id, error=error });
            } catch (InvalidOperationException) {
                return new JavaScriptSerializer().Serialize(new { jsonrpc="2.0", id=(object)null,
                    error=new { code=-32603, message="错误响应过长，执行结果待核实。" } });
            }
        }

        // Do not let a long compile make a read expire prematurely or give a stale write more time.
        internal static int QueueBudget(string method, string name, Dictionary<string,object> args)
        {
            if (method != "tools/call" || name == "tia_list_open_projects" || string.IsNullOrEmpty(name)) return 30000;
            return ProjectOperationGuard.IsMutation(name,args ?? new Dictionary<string,object>()) ? 30000 : MaxQueueWaitMs;
        }
        private static string Rejected(object id, bool full, long waitingMs)
        {
            return EncodeError(id, new {
                code=full ? -32001 : -32000,
                message=full ? "MCP 请求队列已满，本次请求未执行。请降低并发后重试。" : "排队超时，本次请求未执行。",
                data=new { reason=full ? "MCP_QUEUE_FULL" : "MCP_QUEUE_TIMEOUT", executed=false, waited_ms=waitingMs,
                    max_outstanding=MaxOutstanding, nextStep="请等待在途请求结束，再单独提交被拒绝的请求。不要重发其他请求。" }
            }, MaxQueuedChars + 4096);
        }

        internal bool Busy { get { lock (gate) return queue.Count != 0 || active != 0 || clients.Any(c => c.Outstanding != 0); } }
        private int active;

        private void Accept()
        {
            try {
                while (true) {
                    NamedPipeServerStream pipe;
                    lock (gate) {
                        while (!closed && clients.Count >= MaxClients) Monitor.Wait(gate);
                        if (closed) return;
                        pipe = listener = LocalPipeHelper.CreateLocalServerPipe(pipeName, 65536, true, MaxClients + 1);
                    }
                    pipe.EndWaitForConnection(pipe.BeginWaitForConnection(null,null));
                    lock (gate) {
                        if (closed) return;
                        listener = null;
                        var client = new Client { Pipe=pipe };
                        clients.Add(client);
                        Start(() => Read(client), "MCP client input");
                        Start(() => Write(client), "MCP client output");
                    }
                }
            } catch (Exception ex) {
                lock (gate) if (!closed) acceptFailure = ex;
                Stop();
            }
        }

        internal void Stop()
        {
            NamedPipeServerStream accepting;
            Client[] closing;
            lock (gate) {
                if (closed) return;
                closed = true;
                accepting = listener;
                listener = null;
                closing = clients.ToArray();
                foreach (var client in closing) Detach(client);
                Monitor.PulseAll(gate);
            }
            // Cancel pending OS I/O outside the scheduler lock. A reader or writer
            // completing during disposal must be able to observe the closed flag.
            if (accepting != null) accepting.Dispose();
            foreach (var client in closing) client.Pipe.Dispose();
        }

        private void Detach(Client client)
        {
            client.Closed = true;
            clients.Remove(client);
            foreach (var job in queue.Where(j => j.Client == client).ToArray()) Remove(job);
            client.Replies.Clear();
        }

        private void Remove(Job job)
        { queue.Remove(job); queuedChars -= job.Chars; }

        private void Close(Client client)
        {
            lock (gate) {
                if (client.Closed) return;
                Detach(client);
                Monitor.PulseAll(gate);
            }
            client.Pipe.Dispose();
        }

        private void Reply(Client client, string text)
        {
            if (client.Closed) return;
            if (string.IsNullOrWhiteSpace(text)) client.Outstanding--;
            else client.Replies.Enqueue(text.TrimEnd('\r','\n'));
            Monitor.PulseAll(gate);
        }

        // Read the bytes that are already available. StreamReader.Read(char[],...) can
        // wait for another pipe write even though its buffered tail contains '\n'.
        internal sealed class BoundedLines
        {
            private static readonly Encoding Utf8 = new UTF8Encoding(false,true);
            private readonly Stream input;
            private readonly int limit;
            private readonly byte[] bytes = new byte[65536];
            private readonly Decoder decoder = Utf8.GetDecoder();
            private readonly char[] chunk = new char[Utf8.GetMaxCharCount(65536)];
            private int next, end;
            internal BoundedLines(Stream input) : this(input,MaxQueuedChars) {}
            internal BoundedLines(Stream input,int limit) { this.input = input; this.limit = limit; }
            internal string Next()
            {
                var line = new StringBuilder();
                while (true) {
                    if (next == end) {
                        int size = input.Read(bytes,0,bytes.Length);
                        // Keep incomplete multi-byte code points until the next read.
                        next = 0;
                        end = decoder.GetChars(bytes,0,size,chunk,0,size == 0);
                        if (size == 0) return line.Length == 0 ? null : line.ToString();
                        if (end == 0) continue;
                    }
                    int newline = Array.IndexOf(chunk,'\n',next,end-next);
                    int count = (newline >= 0 ? newline : end) - next;
                    if (line.Length > limit - count) throw new IOException("MCP 消息超过长度限制。");
                    line.Append(chunk,next,count);
                    next += count;
                    if (newline >= 0) { next++; return line.ToString(); }
                }
            }
        }

        private void Read(Client client)
        {
            try {
                var json = new JavaScriptSerializer { MaxJsonLength = MaxQueuedChars };
                string line;
                var lines = new BoundedLines(client.Pipe);
                while ((line = lines.Next()) != null) {
                    if (string.IsNullOrWhiteSpace(line)) continue;
                    Dictionary<string,object> request = null;
                    if (line.Length <= MaxQueuedChars) try { request = json.DeserializeObject(line.TrimStart('\uFEFF')) as Dictionary<string,object>; }
                        catch (ArgumentException) { } catch (InvalidOperationException) { }
                    object id = Get(request,"id");
                    var args = Get(request,"params") as Dictionary<string,object>;
                    string method = Convert.ToString(Get(request,"method")), name = Convert.ToString(Get(args,"name"));
                    bool notification = RpcEnvelope.IsNotification(request);
                    if (request == null) {
                        // Correlation only. Even with a recoverable id this frame
                        // must never reach the command dispatcher.
                        if (!RpcEnvelope.ShouldReplyToRejection(line, out id)) continue;
                    }
                    if (notification && method != "notifications/cancelled") continue;
                    bool protocol = protocolReply != null && (method == "ping" || method == "initialize" || method == "tools/list");
                    bool heartbeat = protocol && method == "ping";
                    bool snapshot = !protocol && canReadCache != null && request != null && canReadCache(request);
                    int limit = waitMs > 0 ? waitMs : QueueBudget(method,name,Get(args,"arguments") as Dictionary<string,object>);
                    lock (gate) {
                        if (closed || client.Closed) return;
                        if (notification && method == "notifications/cancelled") {
                            object target = Get(args,"requestId");
                            var job = queue.FirstOrDefault(j => j.Client == client && target != null && Equals(j.Id,target));
                            if (job != null) { Remove(job); Reply(client,Error(job.Id,-32800,"请求已在排队阶段取消，尚未执行。")); }
                            continue;
                        }
                        // Share one bounded extra slot between a heartbeat and an overload reply.
                        // Reject at admission even if a slot becomes free while the error is being flushed.
                        if (client.Outstanding >= MaxOutstanding) {
                            while (!closed && !client.Closed && client.Outstanding > MaxOutstanding) Monitor.Wait(gate);
                            if (closed || client.Closed) return;
                            if (!heartbeat) {
                                client.Outstanding++;
                                Reply(client,Rejected(id,true,0));
                                continue;
                            }
                        }
                        client.Outstanding++;
                        if (request == null) { Reply(client,Error(id,-32700,"JSON 请求无效、过大或嵌套过深。")); continue; }
                        if (line.Length > MaxQueuedChars - queuedChars) { Reply(client,Rejected(id,true,0)); continue; }
                        queue.Add(new Job { Client=client, Request=request, Chars=line.Length, Id=id, Background=name=="tia_build_project_index" || name=="tia_list_open_projects",
                            Target=protocol ? Lane.Protocol : snapshot ? Lane.Snapshot : Lane.Engineering, Heartbeat=heartbeat, WaitLimit=limit });
                        queuedChars += line.Length;
                        Monitor.PulseAll(gate);
                    }
                }
            } catch (IOException) { } catch (ObjectDisposedException) { }
            catch (Exception ex) { Console.Error.WriteLine("MCP 客户端接入失败：" + ex.Message); }
            finally { Close(client); }
        }

        private void Write(Client client)
        {
            try {
                using (var writer = new StreamWriter(client.Pipe,new UTF8Encoding(false),65536,true) { AutoFlush=true }) {
                    while (true) {
                        string text;
                        lock (gate) {
                            while (!client.Closed && client.Replies.Count == 0) Monitor.Wait(gate);
                            if (client.Closed) return;
                            text = client.Replies.Dequeue();
                            client.Sending = true;
                        }
                        writer.WriteLine(text);
                        lock (gate) { client.Sending=false; client.Outstanding--; Monitor.PulseAll(gate); }
                    }
                }
            } catch (IOException) { } catch (ObjectDisposedException) { }
            finally { Close(client); }
        }

        private void ExpireWaiting()
        {
            lock (gate) {
                while (!closed) {
                    if (queue.Count == 0) { Monitor.Wait(gate); continue; }
                    foreach (var expired in queue.Where(j => j.Waiting.ElapsedMilliseconds >= j.WaitLimit).ToArray()) {
                        Remove(expired);
                        Reply(expired.Client, Rejected(expired.Id,false,expired.Waiting.ElapsedMilliseconds));
                    }
                    if (!closed && queue.Count > 0) Monitor.Wait(gate, Math.Max(1, queue.Min(j => j.WaitLimit - (int)j.Waiting.ElapsedMilliseconds)));
                }
            }
        }

        private void Dispatch(Lane lane)
        {
            while (true) {
                Job job;
                lock (gate) {
                    while (true) {
                        if (closed) return;
                        // Only ping may pass running or queued work. Check FIFO across lanes before
                        // selecting this lane, and let the one writer drain any previous frame first.
                        var seen = new HashSet<Client>();
                        var eligible = queue.Where(j => !j.Client.Sending && j.Client.Replies.Count == 0
                            && ((seen.Add(j.Client) && !j.Client.Running) || j.Heartbeat) && j.Target == lane).ToArray();
                        job = eligible.FirstOrDefault(j => !j.Background || j.Waiting.ElapsedMilliseconds >= 2000) ?? eligible.FirstOrDefault();
                        if (job != null) break;
                        Monitor.Wait(gate);
                    }
                    Remove(job);
                    if (job.Waiting.ElapsedMilliseconds >= job.WaitLimit) { Reply(job.Client,Rejected(job.Id,false,job.Waiting.ElapsedMilliseconds)); continue; }
                    active++;
                    if (!job.Heartbeat) job.Client.Running = true;
                }
                string text;
                try {
                    text = lane == Lane.Protocol ? protocolReply(job.Request)
                        : lane == Lane.Snapshot ? readCache(job.Request) : dispatch(job.Request);
                }
                catch (Exception ex) { text = Error(job.Id,-32603,ex.Message); }
                lock (gate) {
                    active--;
                    // A ping does not own the running flag of the interrupted connection.
                    if (!job.Heartbeat) job.Client.Running = false;
                    Reply(job.Client,text);
                    Monitor.PulseAll(gate);
                }
            }
        }
    }
}
