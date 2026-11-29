using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Text;
using System.Web.Script.Serialization;
using Microsoft.Win32.SafeHandles;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        [DllImport("kernel32.dll", SetLastError=true)]
        private static extern bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

        // The host record binds the configured installation and process lifetime; verify the server at the other end
        // of the actual pipe too. Only the pre-dispatch "host absent" case can use the standalone router.
        private bool TrySharedEngineeringCall(string name, Dictionary<string,object> args, out Dictionary<string,object> result)
        {
            result = null;
            if (name.StartsWith("tia_online_",StringComparison.Ordinal) ||
                (name.StartsWith("tia_simulation_",StringComparison.Ordinal) && name!="tia_simulation_download") ||
                name.StartsWith("tia_generate_",StringComparison.Ordinal) || name=="tia_patch_graph" ||
                name=="tia_get_programming_preferences" || name.Contains("process_library")) return false;
            var host=DashboardHostControl.Status(_configPath);
            if (host.state=="stopped" || host.state=="unmanaged") return false;
            if (host.state!="running") throw new InvalidOperationException("工程服务正在退出，本次请求尚未执行。");
            if (_projects.HasPendingRequests || _projects.NeedsLocalReconciliation) return false;
            // Only the shared host should retain the Openness connection while it is available.
            _projects.ReleaseForSharedHost();
            result=CallSharedHost(_configPath,McpHostProcess.PipeName,host,name,args);
            return true;
        }

        internal static Dictionary<string,object> CallSharedHost(string config, string pipeName, HostControlState host,
            string name, Dictionary<string,object> args)
        {
            var json=new JavaScriptSerializer { MaxJsonLength=64*1024*1024, RecursionLimit=128 };
            using (var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous)) {
                pipe.Connect(4000);
                uint pid;
                if (!GetNamedPipeServerProcessId(pipe.SafePipeHandle,out pid) || !host.pid.HasValue || pid!=host.pid.Value ||
                    DashboardHostControl.Status(config,true).generation!=host.generation)
                    throw new InvalidOperationException("工程服务身份已变化，本次请求尚未执行。");
                var utf8=new UTF8Encoding(false);
                using (var output=new StreamWriter(pipe,utf8,65536,true){ AutoFlush=true })
                using (var input=new StreamReader(pipe,utf8,false,65536,true)) {
                    string id=Guid.NewGuid().ToString("N");
                    output.WriteLine(json.Serialize(new { jsonrpc="2.0",id=id,method="tools/call",@params=new { name=name,arguments=args } }));
                    var pending=input.ReadLineAsync();
                    int seconds;
                    if (!int.TryParse(Environment.GetEnvironmentVariable("TIA_BRIDGE_REQUEST_TIMEOUT_SECONDS"),out seconds) ||
                        seconds<1 || seconds>3600) seconds=600;
                    if (!pending.Wait(TimeSpan.FromSeconds(seconds+45)))
                        throw new TimeoutException("等待共享工程服务响应超时，结果待核对。");
                    string line=pending.GetAwaiter().GetResult();
                    if (line==null) throw new EndOfStreamException("工程服务在返回结果前断开。");
                    var reply=json.DeserializeObject(line) as Dictionary<string,object>;
                    if (!Equals(Value(reply,"id"),id)) throw new IOException("工程响应未匹配请求编号。");
                    var error=Value(reply,"error") as Dictionary<string,object>;
                    if (error!=null) throw new InvalidOperationException("工程服务：" + Value(error,"message"));
                    var result=Value(reply,"result") as Dictionary<string,object>;
                    if (result==null) throw new IOException("工程服务未返回工具结果。");
                    var diagnostic=Value(result,"diagnostic") as Dictionary<string,object>;
                    if (Equals(Value(diagnostic,"code"),"OPERATION_TIMEOUT")) throw new TimeoutException(Convert.ToString(Value(diagnostic,"message")));
                    return result;
                }
            }
        }
    }
}
