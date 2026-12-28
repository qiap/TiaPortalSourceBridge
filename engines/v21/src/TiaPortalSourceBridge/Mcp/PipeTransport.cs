using System;
using System.IO;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text;
using System.Threading;

namespace TiaPortalSourceBridge.Mcp
{
    // All Openness calls stay on the host's STA thread; the console client only relays JSON lines.
    internal static class PipeTransport
    {
        private static string PipeName
        {
            get { using (var identity = WindowsIdentity.GetCurrent()) return "TiaPortalSourceBridge-V21-" + identity.User.Value.Replace('-', '_'); }
        }

        private static string OnlinePipeName { get { return PipeName + "-Online"; } }

        public static int Host(string configPath, string projectPath, bool onlineOnly = false)
        {
            string selectedPipe = onlineOnly ? OnlinePipeName : PipeName;
            using (Mutex singleton = new Mutex(false, "Local\\" + selectedPipe))
            {
                bool owned;
                try { owned = singleton.WaitOne(0); }
                catch (AbandonedMutexException) { owned = true; }
                if (!owned)
                {
                    Console.Error.WriteLine("服务窗口已经运行，请使用现有窗口。");
                    return 1;
                }
                TextWriter originalError = Console.Error;
                HostLog hostLog = null;
                try
                {
                    string logPath = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(configPath)), onlineOnly ? "last-online-host.log" : "last-mcp-host.log");
                    hostLog = new HostLog(originalError, logPath);
                    Console.SetError(hostLog);
                    Console.Title = onlineOnly ? "TIA MCP - Online Monitor" : "TIA MCP - Persistent Connection";
                    Console.WriteLine("TIA MCP 服务已启动。保持此窗口打开；Ctrl+C 退出。不自动下载 PLC；在线通道默认只读。");
                    Console.WriteLine("配置：" + Path.GetFullPath(configPath));
                    // Local handshake/catalog calls use a separate writer and serializer on the snapshot lane.
                    using (McpServer protocol = new McpServer(configPath))
                    using (McpServer server = new McpServer(configPath))
                    {
                        try
                        {
                            if (!onlineOnly) server.ConfigureInitialProject(projectPath);
                            Console.Error.WriteLine("入口已就绪；工程将在 tia_connect 或首次工程操作时按需连接。");
                        }
                        catch (Exception ex)
                        {
                            Console.Error.WriteLine("暂未连接：" + ex.Message + Environment.NewLine + "服务仍可用；打开 TIA 项目后调用 tia_connect。");
                        }
                        var dispatcher = new HostRequestQueue(selectedPipe,server.HostReply,server.IsSnapshotRequest,server.ReadSnapshotReply,localProtocol:protocol.HostReply);
                        dispatcher.Run();
                        return 0;
                    }
                }
                finally
                {
                    Console.SetError(originalError);
                    if (hostLog != null) hostLog.Dispose();
                    singleton.ReleaseMutex();
                }
            }
        }

        public static int Client(bool onlineOnly = false)
        {
            Console.InputEncoding = new UTF8Encoding(false);
            Console.OutputEncoding = new UTF8Encoding(false);
            try
            {
                using (NamedPipeClientStream pipe = new NamedPipeClientStream(".", onlineOnly ? OnlinePipeName : PipeName, PipeDirection.InOut, PipeOptions.Asynchronous))
                {
                    try { pipe.Connect(8000); }
                    catch (TimeoutException) {
                        Console.Error.WriteLine("连接 MCP 服务超时，请先启动看板或 StartMcp.bat。");
                        return 1;
                    }
                    PipeClientRelay.Run(pipe, Console.In, Console.Out, AgentOptions.Relay);
                }
                return 0;
            }
            catch (Exception ex)
            {
                Console.Error.WriteLine("MCP 通信失败：" + ex.Message);
                return 1;
            }
        }

        private sealed class HostLog : TextWriter
        {
            private readonly TextWriter _console;
            private readonly DiagnosticLogWriter _file;
            public override Encoding Encoding { get { return Encoding.UTF8; } }
            public HostLog(TextWriter console, string path)
            {
                _console = console;
                _file = new DiagnosticLogWriter(path);
            }
            public override void WriteLine(string value)
            {
                _console.WriteLine(value);
                _file.WriteLine(value);
            }
            public override void Write(string value)
            {
                _console.Write(value);
                _file.Write(value);
            }
            public override void Flush()
            {
                _console.Flush();
                _file.Flush();
            }
            protected override void Dispose(bool disposing)
            {
                if (disposing)
                {
                    try { _file.Flush(); _file.Dispose(); }
                    catch { }
                }
                base.Dispose(disposing);
            }
        }
    }
}
