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
        private const int MaxClients = 12, MaxOutstanding = 8, MaxQueuedChars = 32 * 1024 * 1024;
        private readonly object gate = new object();
        private readonly List<Job> queue = new List<Job>();
        private readonly HashSet<Client> clients = new HashSet<Client>();
        private readonly string pipeName;
        private NamedPipeServerStream listener;
        private bool closed;
        private int queuedChars;
        private Exception acceptFailure;
        private readonly int waitMs;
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
        private sealed class Job
        {
            internal Client Client;
            internal int Chars;
            internal Dictionary<string,object> Request;
            internal object Id;
            internal bool Background, Cache;
            internal readonly Stopwatch Waiting = Stopwatch.StartNew();
        }

        internal HostRequestQueue(string name, Func<Dictionary<string,object>,string> dispatch, Func<Dictionary<string,object>,bool> cacheCandidate = null,
            Func<Dictionary<string,object>,string> readSnapshot = null, int queueWaitMs = 30000)
        {
            pipeName = name; this.dispatch = dispatch; canReadCache = cacheCandidate; readCache = readSnapshot; waitMs = queueWaitMs;
        }

        internal void Run()
        {
            Thread accept = Start(Accept, "MCP pipe listener");
            Thread cache = readCache == null ? null : Start(() => Dispatch(true), "MCP snapshot reader");
            Thread timer = Start(ExpireWaiting, "MCP queue deadlines");
            try { Dispatch(false); }
            finally { Stop(); accept.Join(); timer.Join(); if (cache != null) cache.Join(); }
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
        { return new JavaScriptSerializer().Serialize(new { jsonrpc="2.0", id=id, error=new { code=code, message=message } }); }

        internal bool Busy { get { lock (gate) return queue.Count != 0 || active != 0; } }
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
            lock (gate) {
                if (closed) return;
                closed = true;
                if (listener != null) listener.Dispose();
                foreach (var client in clients.ToArray()) Close(client);
                Monitor.PulseAll(gate);
            }
        }
        private void Remove(Job job)
        { queue.Remove(job); queuedChars -= job.Chars; }

        private void Close(Client client)
        {
            lock (gate) {
                if (client.Closed) return;
                client.Closed = true;
                clients.Remove(client);
                foreach (var job in queue.Where(j => j.Client == client).ToArray()) Remove(job);
                client.Replies.Clear();
                client.Pipe.Dispose();
                Monitor.PulseAll(gate);
            }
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
                    bool snapshot = canReadCache != null && request != null && canReadCache(request);
                    lock (gate) {
                        if (closed || client.Closed) return;
                        if (method == "notifications/cancelled") {
                            object target = Get(args,"requestId");
                            var job = queue.FirstOrDefault(j => j.Client == client && target != null && Equals(j.Id,target));
                            if (job != null) { Remove(job); Reply(client,Error(job.Id,-32800,"请求已在排队阶段取消，尚未执行。")); }
                            continue;
                        }
                        if (client.Outstanding >= MaxOutstanding) return;
                        client.Outstanding++;
                        if (request == null) { Reply(client,Error(null,-32700,"无效或过大的 JSON 请求。")); continue; }
                        if (line.Length > MaxQueuedChars - queuedChars) { Reply(client,Error(id,-32000,"工程请求队列已满，本次请求未执行。")); continue; }
                        queue.Add(new Job { Client=client, Request=request, Chars=line.Length, Id=id, Background=name=="tia_build_project_index" || name=="tia_list_open_projects",
                            Cache=snapshot });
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
                    foreach (var expired in queue.Where(j => j.Waiting.ElapsedMilliseconds >= waitMs).ToArray()) {
                        Remove(expired);
                        Reply(expired.Client, Error(expired.Id,-32000,"排队超时，本次请求未执行。"));
                    }
                    if (!closed && queue.Count > 0) Monitor.Wait(gate, Math.Max(1, waitMs - (int)queue[0].Waiting.ElapsedMilliseconds));
                }
            }
        }

        private void Dispatch(bool cache)
        {
            while (true) {
                Job job;
                lock (gate) {
                    while (true) {
                        if (closed) return;
                        // Preserve order on one connection. Other clients may pass background indexing for at most two seconds.
                        var seen = new HashSet<Client>();
                        var eligible = queue.Where(j => !j.Client.Running && !j.Client.Sending && j.Client.Replies.Count==0 && seen.Add(j.Client) && j.Cache==cache).ToArray();
                        job = eligible.FirstOrDefault(j => !j.Background || j.Waiting.ElapsedMilliseconds >= 2000) ?? eligible.FirstOrDefault();
                        if (job != null) break;
                        Monitor.Wait(gate);
                    }
                    Remove(job);
                    if (job.Waiting.ElapsedMilliseconds >= waitMs) { Reply(job.Client,Error(job.Id,-32000,"排队超时，本次请求未执行。")); continue; }
                    active++; job.Client.Running = true;
                }
                string text;
                try { text = cache ? readCache(job.Request) : dispatch(job.Request); }
                catch (Exception ex) { text = Error(job.Id,-32603,ex.Message); }
                lock (gate) { active--; job.Client.Running=false; Reply(job.Client,text); Monitor.PulseAll(gate); }
            }
        }
    }
}
