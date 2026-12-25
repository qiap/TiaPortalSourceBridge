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
using TiaPortalSourceBridge.Openness;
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
            if(data.ContainsKey("reply")) {
                Console.OutputEncoding=new UTF8Encoding(false);
                do {
                    int id=(int)request["id"];
                    string mode=(string)data["reply"];
                    if(mode=="quit")return 0;
                    if(mode=="wrong-id")id++;
                    if(mode=="late")Thread.Sleep(700);
                    if(mode=="invalid")Console.WriteLine("{bad reply");
                    else if(mode=="error" || mode=="late")
                        Console.WriteLine(json.Serialize(new{jsonrpc="2.0",id=id,error=new{code=-32602,message="fixture invalid parameter"}}));
                    else Console.WriteLine(json.Serialize(new{jsonrpc="2.0",id=id,result=new{isError=false}}));
                    var line=Console.ReadLine();if(line==null)return 0;
                    request=(Dictionary<string,object>)json.DeserializeObject(line);
                    arguments=(Dictionary<string,object>)request["params"];data=(Dictionary<string,object>)arguments["arguments"];
                } while(true);
            }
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

    private sealed class IdleInput : TextReader
    {
        internal readonly ManualResetEventSlim Release=new ManualResetEventSlim();
        public override string ReadLine(){Release.Wait(5000);return null;}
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
        using(var server=LocalPipeHelper.CreateLocalServerPipe(name,65536,true))
        using(var pipe=new NamedPipeClientStream(".",name,PipeDirection.InOut,PipeOptions.Asynchronous)){
            pipe.Connect(3000);server.WaitForConnection();
            var idle=new IdleInput();
            var run=Task.Run(()=>{try{PipeClientRelay.Run(pipe,idle,TextWriter.Null);return false;}catch(IOException){return true;}});
            server.Close();
            try{Check(run.Wait(3000)&&run.Result,"a dead host is detected while Agent stdin is still open");}
            finally{idle.Release.Set();}
        }
    }

    static void TestQueue()
    {
        string name="TiaBridgeQueue-"+Guid.NewGuid().ToString("N");
        var called=new List<int>();var entered=new ManualResetEventSlim();var finish=new ManualResetEventSlim();
        var queue=new HostRequestQueue(name,request=>{
            int id=(int)request["id"];lock(called)called.Add(id);
            if(id==1){entered.Set();finish.Wait(10000);}return "run:"+id;
        }, request=>Equals(request["method"],"snapshot"),request=>"snapshot:"+request["id"],500,request=>"protocol:"+request["id"]);
        var host=new Thread(queue.Run){IsBackground=true};host.Start();
        try {
            using(var blocked=new TestClient(name))
            using(var other=new TestClient(name))
            using(var cache=new TestClient(name)) {
                blocked.Request(1,"tools/call");Check(entered.Wait(5000),"engineering dispatch started");
                other.Request(2,"tools/call");other.Cancel(2);
                Check(other.Response().Contains("-32800"),"queued cancellation acknowledges without dispatch");
                cache.Request(3,"snapshot");Check(cache.Response()=="snapshot:3","snapshot read completes while engineering is blocked");
                cache.Request(31,"initialize");cache.Request(32,"tools/list");cache.Request(33,"ping");
                Check(cache.Response()=="protocol:31" && cache.Response()=="protocol:32" && cache.Response()=="protocol:33","new session protocol bypasses stalled compile");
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

    static void TestTrust()
    {
        Check(OpennessTrust.Subkey("V17").EndsWith(@"17.0\Whitelist\TiaPortalSourceBridge.exe") &&
            OpennessTrust.Subkey("V21").EndsWith(@"Openness\AllowList\TiaPortalSourceBridge.exe"),"registry roots by engine");
        var entries=new List<string[]>();
        Func<string> state=()=>OpennessTrust.Compare("Test.exe","time","Ab",entries);
        Check(state()=="missing","missing entry");
        entries.Add(new[]{"Old.exe","time","Ab"});Check(state()=="other_path","old directory");
        entries.Add(new[]{"test.exe","time","ab"});Check(state()=="hash_changed","base64 is case sensitive");
        entries.Add(new[]{"test.exe","old","Ab"});Check(state()=="timestamp_changed","timestamp must match");
        entries.Add(new[]{"TEST.exe","time","Ab"});Check(state()=="matched","matching entry among stale ones");
        entries.Reverse();Check(state()=="matched","entry order independent");
    }
    static void TestDiscoveryAndBudgets()
    {
        long clock=0;
        int attempted=0;
        var backoff=new DiscoveryBackoff(()=>clock);
        Func<Dictionary<string,object>> fail=()=>{attempted++;return new Dictionary<string,object>{{"isError",true}};};
        Func<Dictionary<string,object>> ok=()=>new Dictionary<string,object>{{"isError",false}};
        backoff.Run("V17",false,fail);
        Denied(()=>backoff.Run("V17",false,fail),"implicit discovery must back off");
        backoff.Run("V17",true,fail);
        clock=4999;
        Denied(()=>backoff.Run("V17",true,fail),"no explicit retry storm");
        backoff.Run("V21",false,ok);
        clock=5000;
        backoff.Run("V17",false,fail);
        backoff.Run("V17",true,ok);
        backoff.Run("V17",false,ok);
        Check(attempted==3,"backoff per version and reset on success");
        Check(HostRequestQueue.QueueBudget("tools/call","tia_read_blocks_batch",null)==90000,"read budget");
        Check(HostRequestQueue.QueueBudget("tools/call","tia_compile_plc",null)==30000 &&
              HostRequestQueue.QueueBudget("tools/call","tia_unclassified",null)==30000,"do not lengthen the write queue");
    }

    static void TestBusyHeartbeat()
    {
        string name="BridgeBusyPing-"+Guid.NewGuid().ToString("N");
        var compiling=new ManualResetEventSlim();var finishCompile=new ManualResetEventSlim();
        var reading=new ManualResetEventSlim();var finishRead=new ManualResetEventSlim();
        var overlap=new ManualResetEventSlim();
        var queue=new HostRequestQueue(name,request=>{
            int id=(int)request["id"];
            if(id==1){compiling.Set();finishCompile.Wait(15000);}
            return "run:"+id;
        },request=>Equals(request["method"],"snapshot"),request=>{
            int id=(int)request["id"];
            if(id==10){reading.Set();finishRead.Wait(15000);}
            if(id==2 && !finishCompile.IsSet)overlap.Set();
            return "snapshot:"+id;
        },2500,request=>"protocol:"+request["id"]);
        var host=new Thread(queue.Run){IsBackground=true};host.Start();
        try {
            using(var a=new TestClient(name))
            using(var b=new TestClient(name)){
                a.Request(1,"tools/call","tia_compile_plc");b.Request(10,"snapshot");
                Check(compiling.Wait(3000)&&reading.Wait(3000),"both work lanes occupied");
                a.Request(2,"snapshot");a.Request(3,"tools/call","tia_read_blocks_batch");a.Request(4,"tools/list");
                a.Request(5,"ping");b.Request(11,"ping");
                Check(a.Response()=="protocol:5","same-pipe ping passes running compile and queued work");
                Check(b.Response()=="protocol:11","same-pipe ping passes running snapshot");
                finishRead.Set();
                Check(b.Response()=="snapshot:10","busy snapshot returns once");
                b.Request(12,"snapshot");
                Check(b.Response()=="snapshot:12"&&!overlap.IsSet,"ping never clears the compile's running flag");
                a.Request(6,"ping");
                Check(a.Response()=="protocol:6"&&queue.Busy,"second ping while still compiling");
                finishCompile.Set();
                Check(a.Response()=="run:1"&&a.Response()=="snapshot:2"&&a.Response()=="run:3"&&a.Response()=="protocol:4",
                    "compile, snapshot, read and tools/list preserve order after ping");
                a.Request(7,"ping");
                Check(a.Response()=="protocol:7","original connection stays usable");
            }
        } finally {
            finishRead.Set();finishCompile.Set();queue.Stop();Check(host.Join(5000),"busy heartbeat host shutdown");
            compiling.Dispose();finishCompile.Dispose();reading.Dispose();finishRead.Dispose();overlap.Dispose();
        }
    }

    static void TestBurst()
    {
        var name="BridgeBurst-"+Guid.NewGuid().ToString("N");
        var entered=new ManualResetEventSlim();var release=new ManualResetEventSlim();
        var called=new List<int>();
        var queue=new HostRequestQueue(name,request=>{
            int id=(int)request["id"];lock(called)called.Add(id);
            if(id==1){entered.Set();release.Wait(15000);}return "accepted:"+id;
        },localProtocol:request=>"protocol:"+request["id"]);
        var host=new Thread(queue.Run){IsBackground=true};host.Start();
        try {
            using(var client=new TestClient(name)){
                client.Request(1,"tools/call","tia_compile_plc");
                Check(entered.Wait(3000),"burst blocker entered");
                for(int id=2;id<=40;id++)client.Request(id,"tools/call",id>32?"tia_save_project":"tia_read_blocks_batch");
                var json=new JavaScriptSerializer();
                for(int id=33;id<=40;id++){
                    var reply=(Dictionary<string,object>)json.DeserializeObject(client.Response());
                    var error=(Dictionary<string,object>)reply["error"];
                    var data=(Dictionary<string,object>)error["data"];
                    Check((int)reply["id"]==id && (int)error["code"]==-32001 && Equals(data["executed"],false),"overload must reject only the excess id");
                }
                client.Request(42,"ping");Check(client.Response()=="protocol:42","heartbeat at full request capacity");
                client.Cancel(20);Check(client.Response().Contains("-32800"),"queue cancellation at capacity");
                release.Set();
                for(int id=1;id<=32;id++)if(id!=20)Check(client.Response()=="accepted:"+id,"burst FIFO "+id);
                client.Request(41,"tools/call");Check(client.Response()=="accepted:41","same pipe works after overflow");
                lock(called)Check(called.Count==32&&!called.Contains(20)&&!called.Exists(x=>x>32&&x<=40),"no lost, replayed or rejected operations executed");
            }
        } finally {release.Set();queue.Stop();Check(host.Join(5000),"burst host shutdown");entered.Dispose();release.Dispose();}
    }

    static void TestRouterRecovery(string root,string config)
    {
        string exe=typeof(DashboardMcpControlChecks).Assembly.Location;
        string path=Path.Combine(root,"recovery.ap17");
        File.WriteAllText(path,"offline routing fixture");
        int created=0;
        Func<string,Dictionary<string,object>> arg=mode=>new Dictionary<string,object>{{"project_path",path},{"reply",mode}};
        using(var router=new ProjectRouter(identity=>{created++;return new ProjectWorker(exe,config,identity,3000);},()=>"V17")) {
            try{router.Call("tia_read_block",arg("wrong-id"));throw new Exception("bad frame");}catch(IOException){}
            Check(created==1,"no immediate replay");
            Check(Equals(router.Call("tia_read_block",arg("ok"))["isError"],false)&&created==2,"next read can recover automatically once");
            try{router.Call("tia_import_block",arg("error"));throw new Exception("unknown write");}catch(IOException){}
            try{router.Call("tia_read_block",arg("ok"));throw new Exception("ambiguous write allowed to renew");}catch(IOException){}
            Check(created==2,"unknown write requires explicit reconnect");
            Check(Equals(router.Call("tia_connect",arg("ok"))["isError"],false)&&created==3,"explicit reconnect creates one new worker");
        }
    }
    static void TestWorkerReplies(string root,string config)
    {
        string exe=typeof(DashboardMcpControlChecks).Assembly.Location;
        string path=Path.Combine(root,"fixture.ap17");
        Func<string,Dictionary<string,object>> arg=mode=>new Dictionary<string,object>{{"reply",mode}};
        using(var worker=new ProjectWorker(exe,config,path,400)){
            var cycle=new Dictionary<string,object>();cycle["circular"]=cycle;
            Denied(()=>worker.Call("tia_read_block",cycle),"invalid local payload");
            Check(Equals(worker.Describe()["worker_state"],"ready"),"serialization error leaves pipe clean");
            var result=worker.Call("tia_read_block",arg("error"));
            Check(Equals(result["isError"],true)&&Equals(worker.Describe()["worker_state"],"ready"),"matched RPC error is a tool failure, not a lost pipe");
            Check(Equals(worker.Call("tia_read_block",arg("ok"))["isError"],false),"read after error on same worker");
            try{worker.Call("tia_read_block",arg("late"));throw new Exception("expected timeout");}catch(TimeoutException){}
            Denied(()=>worker.Call("tia_save_project",arg("ok")),"no retry while pending");
            Check(SpinWait.SpinUntil(()=>!worker.IsBusy,3000),"late response ready");
            var state=worker.Describe();
            Check(Equals(state["worker_state"],"ready")&&Equals(((Dictionary<string,object>)state["late_result"])["isError"],true),"reconcile late read error");
        }
        foreach(string mode in new[]{"wrong-id","invalid","quit","error"})using(var worker=new ProjectWorker(exe,config,path,3000)){
            try{worker.Call(mode=="error"?"tia_import_block":"tia_read_block",arg(mode));throw new Exception("invalid response accepted");}
            catch(IOException){}catch(ArgumentException){}
            Check(worker.CanRenewForRead("tia_read_block",arg("ok"))==(mode!="error") && !worker.CanRenewForRead("tia_save_project",arg("ok")),"allow only subsequent reads to renew a lost read worker");
            Check(!Equals(worker.Describe()["worker_state"],"ready"),"quarantine bad frames and ambiguous writes "+mode);
        }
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
        TestBusyHeartbeat();
        TestBurst();
        TestDiscoveryAndBudgets();
        TestTrust();
        TestWorkerReplies(root,config);
        TestRouterRecovery(root,config);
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
