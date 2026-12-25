using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;
using System.Web.Script.Serialization;

namespace TiaPortalSourceBridge.Mcp
{
    // Both runtime editions use the same duplex JSON-lines relay. Closing stdin ends
    // submission only. Keep the pipe open until every expected reply has been flushed.
    internal static class PipeClientRelay
    {
        private static bool ExpectsReply(string line)
        {
            // The host suppresses notifications/*, but replies even to malformed input.
            // Avoid deserializing routine XML and source submissions a second time.
            if (line.IndexOf("notifications",StringComparison.Ordinal)<0 &&
                line.IndexOf("\\u",StringComparison.Ordinal)<0) return true;
            try {
                var json = new JavaScriptSerializer { MaxJsonLength = 32 * 1024 * 1024 };
                var request = json.DeserializeObject(line.TrimStart('\uFEFF')) as Dictionary<string,object>;
                object method;
                return request == null || !request.TryGetValue("method",out method) ||
                    !Convert.ToString(method).StartsWith("notifications/",StringComparison.Ordinal);
            } catch (ArgumentException) { return true; }
              catch (InvalidOperationException) { return true; }
        }

        internal static void Run(Stream pipe, TextReader input, TextWriter output, Func<string,string> prepare = null)
        {
            object gate = new object();
            long expected = 0, flushed = 0;
            bool disconnected = false;
            var relay = new Thread(delegate() {
                try {
                    using (var reader = new StreamReader(pipe,new UTF8Encoding(false),false,65536,true)) {
                        string response;
                        while ((response = reader.ReadLine()) != null) {
                            output.WriteLine(response);
                            output.Flush();
                            lock (gate) { flushed++; Monitor.PulseAll(gate); }
                        }
                    }
                } catch (IOException) { } catch (ObjectDisposedException) { }
                finally { lock (gate) { disconnected = true; Monitor.PulseAll(gate); } }
            }) { IsBackground = true, Name = "MCP client relay" };
            relay.Start();
            // Console.In may block indefinitely after the dashboard process exits. Observe the
            // reader independently so the Agent can reconnect instead of sending into a dead pipe.
            bool submitted=false;
            Exception sendFault=null;
            var submit=new Thread(delegate() {
                try {
                    using (var writer = new StreamWriter(pipe,new UTF8Encoding(false),65536,true) { AutoFlush = true }) {
                        string line;
                        while ((line = input.ReadLine()) != null) {
                            if (string.IsNullOrWhiteSpace(line)) continue;
                            bool counted=ExpectsReply(line);
                            lock(gate) {
                                if(disconnected) return;
                                if(counted) expected++;
                            }
                            writer.WriteLine(prepare == null ? line : prepare(line));
                        }
                    }
                } catch(Exception ex) { lock(gate) sendFault=ex; }
                finally { lock(gate) { submitted=true; Monitor.PulseAll(gate); } }
            }) { IsBackground=true,Name="MCP client input" };
            submit.Start();
            int seconds;
            if (!int.TryParse(Environment.GetEnvironmentVariable("TIA_BRIDGE_REQUEST_TIMEOUT_SECONDS"),out seconds)
                || seconds < 1 || seconds > 3600) seconds = 600;
            lock (gate) {
                while (!disconnected && !submitted) Monitor.Wait(gate);
                if (sendFault!=null) throw new IOException("MCP 请求发送中断，请先核实在途结果，勿重发写入。",sendFault);
                if (disconnected && !submitted && flushed>=expected)
                    throw new IOException("MCP 服务已断开，请在看板确认服务状态后重新连接客户端。");
                var timer = Stopwatch.StartNew();
                while (flushed < expected) {
                    // Include host queue time and leave room for the worker timeout report.
                    long remaining = (seconds + 10) * 1000L + HostRequestQueue.MaxQueueWaitMs - timer.ElapsedMilliseconds;
                    if (disconnected || remaining <= 0)
                        throw new IOException("MCP 响应不完整，结果未确认。请先检查执行日志和工程状态，勿重复提交写入。");
                    Monitor.Wait(gate,(int)remaining);
                }
            }
        }
    }
}
