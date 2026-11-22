using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Threading;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed class HostControlState
    {
        public string state {get;set;}
        public string generation {get;set;}
        public int? pid {get;set;}
        public bool paused {get;set;}
    }

    // The dashboard addresses a particular host lifetime. It never terminates a PID.
    internal sealed class DashboardHostControl : IDisposable
    {
        private readonly EventWaitHandle request,accepted,rejected;
        private readonly ManualResetEvent exiting = new ManualResetEvent(false);
        private readonly Thread listener;
        private readonly string record;
        private readonly string generation;
        private readonly Func<bool> pending;

        private static string FileFor(string config,string suffix)
        {
            string full=Path.GetFullPath(config);
            return Path.Combine(Path.GetDirectoryName(full),"logs",Path.GetFileName(full)+suffix);
        }
        private static string Signal(string token,string role)
        {
            return @"Local\"+McpHostProcess.PipeName+"-host-"+token+"-"+role;
        }

        internal static bool IsPaused(string config) { return File.Exists(FileFor(config,".mcp-paused")); }
        internal static void Pause(string config,bool pause)
        {
            string file=FileFor(config,".mcp-paused");
            if (pause) { Directory.CreateDirectory(Path.GetDirectoryName(file));File.WriteAllText(file,DateTime.UtcNow.ToString("o")); }
            else if(File.Exists(file)) File.Delete(file);
        }

        internal DashboardHostControl(string config,Func<bool> pending)
        {
            this.pending=pending;
            generation=Guid.NewGuid().ToString("N");
            request=new EventWaitHandle(false,EventResetMode.AutoReset,Signal(generation,"request"));
            accepted=new EventWaitHandle(false,EventResetMode.ManualReset,Signal(generation,"accepted"));
            rejected=new EventWaitHandle(false,EventResetMode.AutoReset,Signal(generation,"busy"));
            record=FileFor(config,".mcp-host");
            Directory.CreateDirectory(Path.GetDirectoryName(record));
            string tmp=record+"."+generation+".tmp";
            try
            {
                using(var self=Process.GetCurrentProcess())
                    File.WriteAllLines(tmp,new[]{Path.GetFullPath(config),self.Id.ToString(CultureInfo.InvariantCulture),
                        self.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture),generation});
                if(File.Exists(record)) File.Replace(tmp,record,null);else File.Move(tmp,record);
            }
            finally { if (File.Exists(tmp)) File.Delete(tmp); }
            listener=new Thread(Listen) {IsBackground=true,Name="MCP control"};
            listener.Start();
        }

        private void Listen()
        {
            while(WaitHandle.WaitAny(new WaitHandle[]{exiting,request})==1)
            {
                try
                {
                    if (!HostLifetime.RequestIdleStop(pending)) { rejected.Set();continue; }
                    accepted.Set();
                    HostLifetime.CloseTransport();
                    return;
                }
                catch(Exception ex)
                {
                    Console.Error.WriteLine("MCP 停止检查失败："+ex.Message);
                    rejected.Set();
                }
            }
        }

        internal static HostControlState Status(string config) { return Status(config,McpHostProcess.IsRunning()); }
        internal static HostControlState Status(string config,bool singletonExists)
        {
            var result=new HostControlState{paused=IsPaused(config),state=singletonExists?"unmanaged":"stopped",generation=""};
            if (!singletonExists) return result;
            try
            {
                var lines=File.ReadAllLines(FileFor(config,".mcp-host"));
                int pid;long ticks;Guid token;
                if (lines.Length!=4 || !string.Equals(lines[0],Path.GetFullPath(config),StringComparison.OrdinalIgnoreCase)
                    || !int.TryParse(lines[1],out pid) || !long.TryParse(lines[2],out ticks) || !Guid.TryParseExact(lines[3],"N",out token)) return result;
                using(var host=Process.GetProcessById(pid))
                {
                    if (host.StartTime.ToUniversalTime().Ticks!=ticks || host.HasExited ||
                        !string.Equals(host.MainModule.FileName,ProcessImage(),StringComparison.OrdinalIgnoreCase)) return result;
                }
                using(EventWaitHandle.OpenExisting(Signal(lines[3],"request")))
                using(var stopping=EventWaitHandle.OpenExisting(Signal(lines[3],"accepted")))
                    result.state=stopping.WaitOne(0)?"stopping":"running";
                result.generation=lines[3];result.pid=pid;
            }
            catch(IOException) {} catch(ArgumentException) {} catch(InvalidOperationException) {}
            catch(WaitHandleCannotBeOpenedException) {} catch(UnauthorizedAccessException) {}
            catch(System.ComponentModel.Win32Exception) {}
            return result;
        }

        private static string ProcessImage()
        {
            using(var self=Process.GetCurrentProcess()) return self.MainModule.FileName;
        }

        internal static void Stop(string config,string expected,HostControlState actual)
        {
            if (actual.state!="running" || string.IsNullOrEmpty(expected) || actual.generation!=expected ||
                Status(config,true).generation!=expected)
                throw new InvalidOperationException("服务实例或配置已变化，请刷新后重试。");
            using(var request=EventWaitHandle.OpenExisting(Signal(expected,"request")))
            using(var busy=EventWaitHandle.OpenExisting(Signal(expected,"busy")))
            using(var accepted=EventWaitHandle.OpenExisting(Signal(expected,"accepted")))
            {
                while(busy.WaitOne(0)) {}
                request.Set();
                int result=WaitHandle.WaitAny(new WaitHandle[]{accepted,busy},4000);
                if(result==1) throw new InvalidOperationException("MCP 正在执行请求，或有后台工程／仿真任务。请在任务完成后再停止。");
                if(result!=0) throw new InvalidOperationException("尚未收到 MCP 停止回执，请刷新实际状态。");
            }
        }

        internal static bool SimulationBusy(string config)
        {
            string lockFile=Path.Combine(Path.GetDirectoryName(Path.GetFullPath(config)),"simulation-sessions","mutation.lock");
            if(!File.Exists(lockFile)) return false;
            try { using(File.Open(lockFile,FileMode.Open,FileAccess.Read,FileShare.None)) return false; }
            catch(IOException) { return true; }
            catch(UnauthorizedAccessException) { return true; }
        }

        public void Dispose()
        {
            exiting.Set();listener.Join();
            exiting.Dispose();request.Dispose();accepted.Dispose();rejected.Dispose();
            try
            {
                if(File.Exists(record) && Array.IndexOf(File.ReadAllLines(record),generation)>=0) File.Delete(record);
            }
            catch(IOException) {} catch(UnauthorizedAccessException) {}
        }
    }
}
