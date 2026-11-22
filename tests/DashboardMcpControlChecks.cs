using System;
using System.Diagnostics;
using System.IO;
using System.IO.Pipes;
using System.Text;
using System.Threading;
using TiaPortalSourceBridge.Web;
using TiaPortalSourceBridge.Mcp;

internal static class DashboardMcpControlChecks
{
    private static int count;
    static void Check(bool good,string why){if(!good)throw new Exception(why);count++;}
    static void Denied(Action action,string why){try{action();}catch(InvalidOperationException){count++;return;}throw new Exception(why);}
    public static int Main(string[] args)
    {
        if(args.Length>1) return PipeTransport.HostOn(args[1],args[0],null,false);
        try { Test(args[0]);Console.WriteLine("PASS: "+count+" MCP control checks, isolated host and pipe.");return 0; }
        catch(Exception ex){Console.Error.WriteLine(ex.Message);return 1;}
    }
    static void Test(string root)
    {
        string config=Path.Combine(root,"config.json"),other=Path.Combine(root,"different.json");
        Directory.CreateDirectory(root);File.WriteAllText(config,"{}");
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
