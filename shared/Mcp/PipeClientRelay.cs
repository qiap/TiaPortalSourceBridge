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
        // Normal MCP frames put the id before the (potentially very large) payload.
        // Restrict the common path to the header, regardless of the payload content.
        // A string "1" is distinct from 1.
        private static readonly System.Text.RegularExpressions.Regex LeadingId =
            new System.Text.RegularExpressions.Regex(@"^\s*\{\s*(?:""jsonrpc""\s*:\s*""2\.0""\s*,\s*)?""id""\s*:\s*(-?\d+|""[^""\\]*""|null)\s*[,}]");

        internal static string ReplyKey(string line, bool input)
        {
            var match = LeadingId.Match(line, 0, Math.Min(line.Length, 256));
            if (match.Success) {
                string raw = match.Groups[1].Value;
                if (raw[0] == '"') return "s:" + raw.Substring(1,raw.Length - 2);
                return raw == "-0" ? "0" : raw;
            }
            object id;
            bool notification;
            if (RpcEnvelope.TryReadId(line, out id, out notification))
                return id is string ? "s:" + id : new JavaScriptSerializer().Serialize(id);
            if (notification) return null;
            if (input) return "null";
            throw new IOException("MCP 响应编号缺失，结果未确认，请核实在途操作。");
        }

        internal static int DeadlineMs()
        {
            int seconds;
            if (!int.TryParse(Environment.GetEnvironmentVariable("TIA_BRIDGE_REQUEST_TIMEOUT_SECONDS"),out seconds)
                || seconds < 1 || seconds > 3600) seconds = 600;
            return (seconds + 10) * 1000 + HostRequestQueue.MaxQueueWaitMs;
        }

        internal static void Run(Stream pipe, TextReader input, TextWriter output, Func<string,string> prepare = null,
                                 int deadlineMs = 0)
        {
            if (deadlineMs <= 0) deadlineMs = DeadlineMs();
            object gate = new object();
            var clock = Stopwatch.StartNew();
            var waiting = new LinkedList<KeyValuePair<string,long>>();
            bool disconnected = false;
            Exception readFault = null;
            var relay = new Thread(delegate() {
                try {
                    using (var reader = new StreamReader(pipe,new UTF8Encoding(false),false,65536,true)) {
                        string response;
                        while ((response = reader.ReadLine()) != null) {
                            string key = ReplyKey(response, false);
                            LinkedListNode<KeyValuePair<string,long>> entry = null;
                            if (key != null) lock (gate) {
                                entry = waiting.First;
                                while (entry != null && entry.Value.Key != key) entry = entry.Next;
                                if (entry == null) throw new IOException("未匹配的 MCP 回包，请核实在途结果。");
                            }
                            output.WriteLine(response);
                            output.Flush();
                            if (entry != null) lock (gate) { waiting.Remove(entry); Monitor.PulseAll(gate); }
                        }
                    }
                } catch (Exception ex) { lock (gate) readFault = ex; }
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
                            string key=ReplyKey(line,true);
                            lock(gate) {
                                if(disconnected) return;
                                if (key != null) {
                                    waiting.AddLast(new KeyValuePair<string,long>(key,clock.ElapsedMilliseconds + deadlineMs));
                                    Monitor.PulseAll(gate);
                                }
                            }
                            writer.WriteLine(prepare == null ? line : prepare(line));
                        }
                    }
                } catch(Exception ex) { lock(gate) sendFault=ex; }
                finally { lock(gate) { submitted=true; Monitor.PulseAll(gate); } }
            }) { IsBackground=true,Name="MCP client input" };
            submit.Start();
            lock (gate) {
                while (true) {
                    if (sendFault != null || readFault != null)
                        throw new IOException("MCP 传输中断，请先核实在途结果，勿重发写入。",sendFault ?? readFault);
                    if (waiting.Count == 0) {
                        if (submitted) return;
                        if (disconnected) throw new IOException("MCP 服务已断开，请核实状态后重新连接客户端。");
                        Monitor.Wait(gate); // No deadline for an idle session.
                        continue;
                    }
                    long remaining = waiting.First.Value.Value - clock.ElapsedMilliseconds;
                    if (disconnected || remaining <= 0) {
                        disconnected = true;
                        throw new IOException("MCP 响应不完整或超时，结果未确认。请先检查执行日志和工程状态，勿重复提交写入。");
                    }
                    Monitor.Wait(gate,(int)remaining);
                }
            }
        }
    }
}
