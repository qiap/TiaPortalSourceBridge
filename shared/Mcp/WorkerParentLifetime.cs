using System;
using System.Diagnostics;
using System.Globalization;
using System.Threading;

namespace TiaPortalSourceBridge.Mcp
{
    internal static class WorkerParentLifetime
    {
        private const string ParentKey="TIA_BRIDGE_PROJECT_PARENT", BirthKey="TIA_BRIDGE_PROJECT_PARENT_START";
        private static readonly object gate=new object();
        private static bool enabled, orphaned, activeMutation;

        internal static void Configure(ProcessStartInfo start,bool projectWorker)
        {
            start.EnvironmentVariables.Remove(ParentKey);
            start.EnvironmentVariables.Remove(BirthKey);
            if (!projectWorker) return;
            using (var current=Process.GetCurrentProcess()) {
                start.EnvironmentVariables[ParentKey]=current.Id.ToString(CultureInfo.InvariantCulture);
                start.EnvironmentVariables[BirthKey]=current.StartTime.ToUniversalTime().Ticks.ToString(CultureInfo.InvariantCulture);
            }
        }
        internal static void Start()
        {
            int pid; long ticks;
            if (!int.TryParse(Environment.GetEnvironmentVariable(ParentKey),out pid) ||
                !long.TryParse(Environment.GetEnvironmentVariable(BirthKey),out ticks)) return;
            enabled=true;
            var thread=new Thread(new ThreadStart(delegate {
                while (true) {
                    Thread.Sleep(1500);
                    try {
                        using (var parent=Process.GetProcessById(pid))
                            if (!parent.HasExited && parent.StartTime.ToUniversalTime().Ticks==ticks) continue;
                    } catch (ArgumentException) {} catch (InvalidOperationException) {}
                    catch (System.ComponentModel.Win32Exception) { continue; }
                    lock (gate) {
                        orphaned=true;
                        if (!activeMutation) Environment.Exit(0);
                    }
                }
            })) {Name="Project worker parent", IsBackground=true};
            thread.Start();
        }
        internal static void Enter(bool mutation)
        {
            if (!enabled) return;
            lock (gate) {
                if (orphaned) throw new InvalidOperationException("工程宿主已退出，本次请求未执行。");
                activeMutation=mutation;
            }
        }
        internal static void Leave()
        {
            if (enabled) lock (gate) activeMutation=false;
        }
    }
}
