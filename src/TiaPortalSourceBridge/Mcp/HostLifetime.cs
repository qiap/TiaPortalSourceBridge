using System;
using System.Diagnostics;
using System.Threading;

namespace TiaPortalSourceBridge.Mcp
{
    /// <summary>
    /// 后台 mcp-host 的生命周期：由看板以 TIA_BRIDGE_PARENT_PID 启动时，父进程（看板）
    /// 退出后自行结束。退出前等当前请求做完，避免把写到一半的工程操作打断。
    /// 手动启动的服务窗口没有这个环境变量，因此行为不变（常驻直到关窗口）。
    /// </summary>
    internal static class HostLifetime
    {
        private static int busy;
        private static readonly object admission = new object();
        private static int watchStarted;
        private static volatile bool stopRequested;
        private static Action stopTransport;
        private static volatile Func<bool> transportBusy;
        internal static bool StopRequested { get { return stopRequested; } }
        internal static void RegisterTransport(Action close, Func<bool> draining = null)
        {
            transportBusy = draining;
            stopTransport = close;
            if (stopRequested && close != null) close();
        }

        internal static bool Busy
        {
            // 只在看板启动的宿主里使用，读多写少，Volatile 足够。
            get { return Volatile.Read(ref busy) > 0; }
        }

        internal static bool TryEnter()
        {
            lock (admission)
            {
                if (stopRequested) return false;
                Interlocked.Increment(ref busy);
                return true;
            }
        }
        internal static void Leave() { Interlocked.Decrement(ref busy); }

        internal static bool RequestIdleStop(Func<bool> pending)
        {
            lock (admission)
            {
                if (Busy || pending()) return false;
                stopRequested = true;
                return true;
            }
        }

        internal static void CloseTransport()
        {
            var close = stopTransport;
            if (close != null) try { close(); } catch (ObjectDisposedException) { }
        }

        /// <summary>按环境变量启动父进程看护；没有该变量时什么都不做。</summary>
        internal static void WatchParentFromEnvironment()
        {
            string raw = Environment.GetEnvironmentVariable("TIA_BRIDGE_PARENT_PID");
            if (string.IsNullOrWhiteSpace(raw)) return;
            int pid;
            if (!int.TryParse(raw, out pid) || pid <= 0) return;
            if (Interlocked.Exchange(ref watchStarted, 1) == 1) return;

            long ticks;
            long.TryParse(Environment.GetEnvironmentVariable("TIA_BRIDGE_PARENT_START_TICKS"),out ticks);
            Thread watchdog = new Thread(delegate() { Watch(pid,ticks); })
            {
                IsBackground = true,
                Name = "ParentWatchdog"
            };
            watchdog.Start();
        }

        private static void Watch(int parentPid,long ticks)
        {
            while (true)
            {
                Thread.Sleep(1500);
                if (IsAlive(parentPid,ticks)) continue;

                // Reject new work, but finish an existing operation without a forced deadline.
                lock (admission) stopRequested = true;
                // Leave time to flush the last reply, even after the engineering call has returned.
                var deadline = Stopwatch.StartNew();
                while (true) {
                    var pending = transportBusy;
                    if (!Busy && (pending == null || !pending() || deadline.ElapsedMilliseconds >= 10000)) break;
                    if (Busy) deadline.Restart();
                    Thread.Sleep(100);
                }

                try { Console.Error.WriteLine("看板已关闭，后台 MCP 服务随之退出" + (Busy ? "（仍有请求在执行，未等其完成）" : "。") + Environment.NewLine); }
                catch (Exception) { }
                McpHostProcess.CleanupPidFile();
                var close = stopTransport;
                if (close != null) try { close(); } catch { }
                return;
            }
        }

        private static bool IsAlive(int pid,long ticks)
        {
            try
            {
                using (Process p = Process.GetProcessById(pid))
                {
                    return !p.HasExited && (ticks==0 || p.StartTime.ToUniversalTime().Ticks==ticks);
                }
            }
            catch (ArgumentException)
            {
                return false; // 进程已不存在
            }
            catch (Exception)
            {
                return true; // 查不到时保守认为还活着，宁可晚退也不误杀
            }
        }
    }
}
