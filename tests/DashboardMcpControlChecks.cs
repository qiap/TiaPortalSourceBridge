using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using System.Collections.Generic;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Web;
using TiaPortalSourceBridge.Mcp;

internal static class DashboardMcpControlChecks
{
    private static int count;
    static void Check(bool good,string why){if(!good)throw new Exception(why);count++;}
    static void Denied(Action action,string why){try{action();}catch(InvalidOperationException){count++;return;}throw new Exception(why);}
    public static int Main(string[] args)
    {
        if(args.Length>1 && args[0]=="orphan-parent") {
            var init=new ProcessStartInfo(typeof(DashboardMcpControlChecks).Assembly.Location,"orphan-child \""+args[1]+"\" "+args[2]) { UseShellExecute=false,CreateNoWindow=true };
            WorkerParentLifetime.Configure(init,true);
            using(var child=Process.Start(init)) File.WriteAllText(Path.Combine(args[1],"pid"),child.Id.ToString());
            if (!SpinWait.SpinUntil(()=>File.Exists(Path.Combine(args[1],"ready")),5000)) return 7;
            return 0;
        }
        if(args.Length>1 && args[0]=="orphan-child") {
            WorkerParentLifetime.Start();
            WorkerParentLifetime.Enter(args[2]=="write");
            File.WriteAllText(Path.Combine(args[1],"ready"),"entered");
            while(!File.Exists(Path.Combine(args[1],"finish")))Thread.Sleep(20);
            File.WriteAllText(Path.Combine(args[1],"done"),"done");
            WorkerParentLifetime.Leave();return 0;
        }
        if(args.Length>1 && args[0]=="mcp-project-worker") {
            // Match the real worker. A UTF-8 .NET Framework parent can put a BOM on the redirected pipe.
            Console.InputEncoding=new UTF8Encoding(false);
            var json=new JavaScriptSerializer();
            var request=(Dictionary<string,object>)json.DeserializeObject(Console.ReadLine().TrimStart('\uFEFF'));
            var arguments=(Dictionary<string,object>)request["params"];
            var data=(Dictionary<string,object>)arguments["arguments"];
            File.WriteAllText((string)data["ready"],"active");
            while(!File.Exists((string)data["finish"]))Thread.Sleep(20);
            File.WriteAllText((string)data["done"],"completed");
            return 0;
        }
        if(args.Length>1) return PipeTransport.HostOn(args[1],args[0],null,false);
        try { Test(args[0]);Console.WriteLine("PASS: "+count+" MCP control checks, isolated host and pipe.");return 0; }
        catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
    }
    private sealed class TestClient : IDisposable
    {
        private readonly NamedPipeClientStream pipe;
        private readonly StreamWriter write;
        private readonly StreamReader read;
        internal TestClient(string name) {
            pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous);pipe.Connect(3000);
            read=new StreamReader(pipe,new UTF8Encoding(false),false,4096,true);
            write=new StreamWriter(pipe,new UTF8Encoding(false),4096,true){AutoFlush=true};
        }
        internal void Request(int id,string method,string name="") {
            write.WriteLine(new JavaScriptSerializer().Serialize(new {jsonrpc="2.0",method=method,id=id,@params=new{name=name}}));
        }
        internal void Cancel(int id) {
            write.WriteLine(new JavaScriptSerializer().Serialize(new {jsonrpc="2.0",method="notifications/cancelled",@params=new{requestId=id}}));
        }
        internal string Response() { var task=read.ReadLineAsync();if(!task.Wait(5000))throw new TimeoutException("fixture response");return task.Result; }
        public void Dispose(){pipe.Dispose();}
    }

    static void TestMessageFrames()
    {
        var utf8=new UTF8Encoding(false);
        // End the first byte buffer inside a Chinese character; also cover a surrogate pair.
        string payload=new string('a',65535)+"测试\U0001F4A1";
        using(var stream=new MemoryStream(utf8.GetBytes(payload+"\n二\n\n末"))) {
            var lines=new HostRequestQueue.BoundedLines(stream,payload.Length);
            Check(lines.Next()==payload && lines.Next()=="二" && lines.Next()=="" && lines.Next()=="末" && lines.Next()==null,
                "UTF-8 code points split between reads, coalesced frames and EOF");
        }
        using(var stream=new MemoryStream(utf8.GetBytes(payload+"x\n"))) {
            try { new HostRequestQueue.BoundedLines(stream,payload.Length).Next(); throw new Exception("overlong message accepted"); }
            catch(IOException) { count++; }
        }
        string name="TiaBridgeFrames-"+Guid.NewGuid().ToString("N");
        var queue=new HostRequestQueue(name,request=>{
            if ((string)request["method"]=="notifications/initialized") return null;
            if ((int)request["id"]==9) Thread.Sleep(750);
            return "reply:"+request["id"];
        });
        var host=new Thread(queue.Run){IsBackground=true};host.Start();
        try {
            using(var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous)) {
                pipe.Connect(3000);
                var input=new StreamReader(pipe,utf8,false,4096,true);
                string prefix="{\"jsonrpc\":\"2.0\",\"id\":2,\"method\":\"ping\",\"probe\":\"";
                string suffix="\"}\r\n";
                foreach(int size in new[]{8191,8192,8193,16000,16384,16385,31376,32768,32769,65535,65536,65537,300000,1480000}) {
                    byte[] request=utf8.GetBytes(prefix+new string('a',size-prefix.Length-suffix.Length)+suffix);
                    pipe.Write(request,0,request.Length);
                    // No trailing ping. Each complete frame has to be handled on its own.
                    var answer=input.ReadLineAsync();
                    Check(answer.Wait(5000) && answer.Result=="reply:2","standalone pipe frame "+size);
                }
            }
            using(var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous)) {
                pipe.Connect(3000);
                var input=new StringReader("{\"method\":\"notifications/initialized\"}\n{\"id\":8,\"method\":\"ping\"}\n{\"id\":9,\"method\":\"ping\"}\n");
                var output=new StringWriter();
                var run=Task.Run(()=>PipeClientRelay.Run(pipe,input,output));
                Check(run.Wait(5000) && output.ToString()=="reply:8"+Environment.NewLine+"reply:9"+Environment.NewLine,
                    "stdin EOF waits for slow replies and ignores notifications");
            }
        } finally {queue.Stop();Check(host.Join(5000),"message fixture exited");}
        using(var server=LocalPipeHelper.CreateLocalServerPipe(name,65536,true))
        using(var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous)) {
            pipe.Connect(3000);server.WaitForConnection();
            var interrupted=Task.Run(()=>{
                try { PipeClientRelay.Run(pipe,new StringReader("{\"id\":10,\"method\":\"ping\"}\n"),TextWriter.Null);return false; }
                catch(IOException) { return true; }
            });
            var request=new StreamReader(server).ReadLineAsync();
            Check(request.Wait(3000) && request.Result.Contains("ping"),"pending call reached host");
            server.Close();
            Check(interrupted.Wait(3000) && interrupted.Result,"host disconnect before reply must not report success");
        }
    }

    static void TestQueue()
    {
        string name="TiaBridgeQueue-"+Guid.NewGuid().ToString("N");
        var called=new List<int>();var entered=new ManualResetEventSlim();var finish=new ManualResetEventSlim();
        var queue=new HostRequestQueue(name,request=>{
            int id=(int)request["id"];lock(called)called.Add(id);
            if(id==1){entered.Set();finish.Wait(10000);}return "run:"+id;
        }, request=>Equals(request["method"],"snapshot"),request=>"snapshot:"+request["id"],500);
        var host=new Thread(queue.Run){IsBackground=true};host.Start();
        try {
            using(var blocked=new TestClient(name))
            using(var other=new TestClient(name))
            using(var cache=new TestClient(name)) {
                blocked.Request(1,"tools/call");Check(entered.Wait(5000),"engineering dispatch started");
                other.Request(2,"tools/call");other.Cancel(2);
                Check(other.Response().Contains("-32800"),"queued cancellation acknowledges without dispatch");
                cache.Request(3,"snapshot");Check(cache.Response()=="snapshot:3","snapshot read completes while engineering is blocked");
                other.Request(4,"tools/call");Check(other.Response().Contains("排队超时"),"queued work expires before engineering call finishes");
                using(var abandoned=new TestClient(name)){abandoned.Request(5,"tools/call");}
                Thread.Sleep(80);
                using(var background=new TestClient(name)){
                    background.Request(6,"tools/call","tia_build_project_index");other.Request(7,"tools/call","tia_read_block");
                    Thread.Sleep(60);finish.Set();
                    Check(blocked.Response()=="run:1" && other.Response()=="run:7" && background.Response()=="run:6","priority and all client responses");
                }
                lock(called)Check(string.Join(",",called)=="1,7,6","queued mutation not executed after cancellation, timeout or disconnect; foreground precedes background");
            }
        } finally {finish.Set();queue.Stop();Check(host.Join(5000),"idle readers and acceptor reaped");entered.Dispose();finish.Dispose();}
    }

    static void TestWorkerShutdown(string root,string config,bool write)
    {
        string folder=Path.Combine(root,write?"write-worker":"read-worker");Directory.CreateDirectory(folder);
        string ready=Path.Combine(folder,"active"),finish=Path.Combine(folder,"release"),done=Path.Combine(folder,"done");
        using (var worker=new ProjectWorker(typeof(DashboardMcpControlChecks).Assembly.Location,config,Path.Combine(root,"fixture.ap17"),300)) {
            int pid=(int)worker.Describe()["worker_process_id"];
            using (var child=Process.GetProcessById(pid)) {
                try {
                    try {worker.Call(write?"tia_import_block":"tia_connect",new Dictionary<string,object>{{"ready",ready},{"finish",finish},{"done",done}});throw new Exception("expected timeout");}
                    catch(TimeoutException) {}
                    Check(SpinWait.SpinUntil(() => File.Exists(ready), 5000),"worker received the request before forced shutdown test");
                    worker.Dispose();
                    if(write) {
                        Check(!child.HasExited,"unknown write survives host disposal");
                        File.WriteAllText(finish,"release");Check(child.WaitForExit(3000)&& File.Exists(done),"original write finishes exactly once");
                    }
                    else Check(child.WaitForExit(4000)&&!File.Exists(done),"hung attach helper reaped");
                } finally {File.WriteAllText(finish,"release");if(!child.WaitForExit(1500))child.Kill();}
            }
        }
    }
    static void TestOrphan(string root,bool write)
    {
        string folder=Path.Combine(root,write?"orphan-write":"orphan-read");Directory.CreateDirectory(folder);
        var init=new ProcessStartInfo(typeof(DashboardMcpControlChecks).Assembly.Location,
            "orphan-parent \""+folder+"\" "+(write?"write":"read")){UseShellExecute=false,CreateNoWindow=true};
        using(var parent=Process.Start(init)) Check(parent.WaitForExit(8000) && parent.ExitCode==0,"parent fixture exited with verified child ready");
        int pid=int.Parse(File.ReadAllText(Path.Combine(folder,"pid")));
        using(var orphan=Process.GetProcessById(pid)) {
            try {
                if (write) {
                    Check(!orphan.WaitForExit(2000),"orphan watchdog preserves active mutation");
                    File.WriteAllText(Path.Combine(folder,"finish"),"allow completion");
                    Check(orphan.WaitForExit(4000) && File.Exists(Path.Combine(folder,"done")),"orphan write finished");
                } else Check(orphan.WaitForExit(5000) && !File.Exists(Path.Combine(folder,"done")),"orphaned hung read reaped on parent death");
            } finally {
                File.WriteAllText(Path.Combine(folder,"finish"),"release");
                if(!orphan.WaitForExit(2000))orphan.Kill();
            }
        }
    }

    static void LocalFiles(string root)
    {
        string path=Path.Combine(root,"基准.scl");
        const string code="FUNCTION \"Bench\" : Void\nBEGIN\n// 中文\n#s := 'A  B';\nEND_FUNCTION";
        File.WriteAllText(path,code,Encoding.UTF8);
        var item=new Dictionary<string,object>{{"block_name","Bench"},{"group_path","/"},{"file_path",path}};
        var batch=LocalBlockFile.Load(new object[]{item});
        Check(batch[0].Text==code && batch[0].IsScl && !batch[0].Create,"UTF8 local file");
        Check(LocalBlockFile.SameScl(code,code.Replace("\n","\r\n\r\n\t ")),"SCL exported indentation");
        foreach(string changed in new[]{code.Replace("A  B","A B"),code.Replace("中文","注释"),code.Replace("#s","#v")})
            Check(!LocalBlockFile.SameScl(code,changed),"SCL content change");
        Action<object[]> reject=rows=>{
            try { LocalBlockFile.Load(rows); }
            catch(ArgumentException){count++;return;}
            catch(InvalidDataException){count++;return;}
            throw new Exception("bad local batch accepted");
        };
        reject(new object[]{item,item});
        foreach(string text in new[]{code+"\n"+code,code.Replace("Bench","Wrong"),code+" FUNCTION \"Other\" : Void BEGIN END_FUNCTION"})
        { File.WriteAllText(path,text); reject(new object[]{item}); }
        Check(batch[0].Text==code,"no second read of approved data");
        item["file_path"]="relative.xml";reject(new object[]{item});
        item["file_path"]=@"\\remote\folder\a.scl";reject(new object[]{item});
        item["file_path"]=Path.Combine(root,"obj.xml");
        File.WriteAllText((string)item["file_path"],"<Document><Engineering version='V17'/><SW.Blocks.FC><AttributeList><Name>Bench</Name><Number>1</Number></AttributeList></SW.Blocks.FC></Document>");
        Check(LocalBlockFile.Load(new object[]{item})[0].Number=="1","XML local file");
        var flags=new Dictionary<string,object>();
        Check(!ProjectOperationGuard.IsMutation("tia_import_local_files",flags),"preview default");
        flags["dry_run"]=false;
        Check(ProjectOperationGuard.IsMutation("tia_import_local_files",flags),"apply guarded");
    }
    static void TestAgentClients(string root, string config, string pipeName)
    {
        // Isolated host process, real pipe, independent client preferences. No project binding.
        var engine=Path.Combine(root,"engines","v21");
        Directory.CreateDirectory(engine);
        File.WriteAllText(Path.Combine(engine,"mcp-config.json"),"{}");
        File.WriteAllText(Path.Combine(engine,"tool-catalog.json"),"[]");
        Check(AgentOptions.Load(config).Setting=="full:auto","unconfigured client preserves full mode");
        Check(TiaPortalSourceBridge.Web.WebServer.SaveClientCatalog(config,"full:auto","compact:V17")=="compact:V17","save default catalog");
        Denied(()=>TiaPortalSourceBridge.Web.WebServer.SaveClientCatalog(config,"full:auto","compact:V20"),"reject stale client setting");
        try{TiaPortalSourceBridge.Web.WebServer.SaveClientCatalog(config,"compact:V17","bad:V21");throw new Exception("bad profile accepted");}
        catch(ArgumentException){count++;}
        var json=new JavaScriptSerializer();
        foreach(var cli in new[]{new[]{"mcp-client"},new[]{"mcp-client","--profile","full"},new[]{"mcp-client"}}) {
            bool compact=cli.Length==1;
            Check(AgentOptions.Configure(cli,false,config)&&AgentOptions.Default.Compact==compact,"profile selection precedence");
            using(var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous)) {
                pipe.Connect(3000);
                var input=new StringReader("{\"method\":\"initialize\",\"id\":1}\n{\"method\":\"tools/list\",\"id\":2}\n");
                var output=new StringWriter();
                PipeClientRelay.Run(pipe,input,output,AgentOptions.Relay);
                var lines=output.ToString().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                Check(lines.Length==2 && lines[0].Contains(compact?"compact":"full"),"client instructions");
                var reply=(Dictionary<string,object>) json.DeserializeObject(lines[1]);
                var items=(object[]) ((Dictionary<string,object>)reply["result"])["tools"];
                Check(compact?items.Length==27:items.Length>70,"pipe roster isolated per client");
            }
        }
        Check(TiaPortalSourceBridge.Web.WebServer.SaveClientCatalog(config,"compact:V17","full:auto")=="full:auto","restore default");
        AgentOptions.Default=AgentOptions.Load(config);
    }

    static void Test(string root)
    {
        string config=Path.Combine(root,"config.json"),other=Path.Combine(root,"different.json");
        Directory.CreateDirectory(root);File.WriteAllText(config,"{}");
        LocalFiles(root);
        TestMessageFrames();
        TestQueue();
        TestWorkerShutdown(root,config,false);
        TestWorkerShutdown(root,config,true);
        TestOrphan(root,false);TestOrphan(root,true);
        var user=OpennessUserStatus.Current();
        Check(!string.IsNullOrWhiteSpace(user.user) && user.group=="Siemens TIA Openness" && !string.IsNullOrWhiteSpace(user.message),"readonly current user and membership");
        Check(DashboardHostControl.Status(config,false).state=="stopped","stopped");
        DashboardHostControl.Pause(config,true);
        Check(DashboardHostControl.IsPaused(config) && !DashboardHostControl.IsPaused(other),"pause is config-bound");
        DashboardHostControl.Pause(config,false);
        Check(!DashboardHostControl.IsPaused(config),"resume");
        var exe=System.Reflection.Assembly.GetExecutingAssembly().Location;
        string pipeName="TiaBridgeControlFixture-"+Guid.NewGuid().ToString("N");
        var start=new ProcessStartInfo(exe,"\""+config+"\" "+pipeName){UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=root};
        start.EnvironmentVariables.Remove("TIA_BRIDGE_PARENT_PID");
        using(var host=Process.Start(start))
        {
            try
            {
                HostControlState info=null;
                for(int i=0;i<100;i++)
                {
                    info=DashboardHostControl.Status(config,true);
                    if(info.state=="running")break;
                    if(host.HasExited)throw new Exception("fixture host exited "+host.ExitCode);
                    Thread.Sleep(40);
                }
                Check(info.state=="running" && info.pid==host.Id && info.generation.Length==32,"verified child host identity");
                TestAgentClients(root,config,pipeName);
                var alien=DashboardHostControl.Status(other,true);
                Check(alien.state=="unmanaged" && alien.pid==null,"different config rejects status");
                Denied(()=>DashboardHostControl.Stop(other,info.generation,info),"refuse foreign config even with current PID");
                Denied(()=>DashboardHostControl.Stop(config,Guid.NewGuid().ToString("N"),info),"stale stop command");
                using(var pipe=new NamedPipeClientStream(".",pipeName,PipeDirection.InOut,PipeOptions.Asynchronous))
                {
                    pipe.Connect(3000);
                    var utf8=new UTF8Encoding(false);
                    using(var input=new StreamReader(pipe,utf8,false,4096,true))
                    using(var output=new StreamWriter(pipe,utf8,4096,true){AutoFlush=true})
                    {
                        output.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"ping\",\"id\":1}");
                        Check(input.ReadLine().Contains("\"id\":1"),"real MCP ping before stop");
                        using(var second=new TestClient(pipeName)) {
                            second.Request(3,"ping");
                            Check(second.Response().Contains("\"id\":3"),"idle first MCP client does not monopolize the host");
                        }
                        var remote=McpServer.CallSharedHost(config,pipeName,info,"tia_connection_status",new Dictionary<string,object>());
                        // A standalone fixture has no tool catalog beside its executable. The tool error still proves the correlated reply completed.
                        Check(remote.ContainsKey("content"),"verified same-host client round trip");
                        string sessions=Path.Combine(root,"simulation-sessions");Directory.CreateDirectory(sessions);
                        using(File.Open(Path.Combine(sessions,"mutation.lock"),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None))
                        {
                            Denied(()=>DashboardHostControl.Stop(config,info.generation,info),"active simulation must survive");
                            Check(!host.HasExited,"host remains running when busy");
                            output.WriteLine("{\"jsonrpc\":\"2.0\",\"method\":\"ping\",\"id\":2}");
                            Check(input.ReadLine().Contains("\"id\":2"),"idle admission resumed after refused stop");
                        }
                        DashboardHostControl.Stop(config,info.generation,info);
                        Check(host.WaitForExit(5000) && host.ExitCode==0,"graceful exit with connected idle client");
                    }
                }
                Check(DashboardHostControl.Status(config,false).state=="stopped","exit confirmed");
                Check(!File.Exists(Path.Combine(root,"logs","config.json.mcp-host")),"generation receipt released");
            }
            finally
            {
                // This handle belongs solely to the newly created isolated test child.
                if(!host.HasExited){host.Kill();host.WaitForExit(3000);}
            }
        }
        Check(HostLifetime.TryEnter(),"admit work");
        Check(!HostLifetime.RequestIdleStop(()=>false),"in-flight engineering request refuses stop");
        HostLifetime.Leave();
        Check(HostLifetime.RequestIdleStop(()=>false) && !HostLifetime.TryEnter(),"stop closes admission atomically");
    }
}
