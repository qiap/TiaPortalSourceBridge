using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using PlcsimS7online;
using System.Threading;
using TiaPortalSourceBridge.Online;

internal static class S7SessionChecks
{
    private sealed class Probe : IPduTransport
    {
        internal int Calls, Active, Peak, Closes, Delay;
        internal bool Late, Drop, Refuse;
        public byte[] Exchange(byte[] request)
        {
            Interlocked.Increment(ref Calls);
            int active = Interlocked.Increment(ref Active), peak;
            do { peak = Peak; } while (active > peak && Interlocked.CompareExchange(ref Peak, active, peak) != peak);
            try
            {
                if (Delay != 0) Thread.Sleep(Delay);
                if (Drop) throw new TimeoutException("fixture stopped responding");
                bool setup = request[10] == 0xF0;
                byte[] ack = setup ? new byte[20] : new byte[19];
                ack[0] = 0x32; ack[1] = 3; ack[4] = request[4]; ack[5] = request[5];
                if (Late) ack[5]--;
                ack[7] = (byte)(setup ? 8 : 2); ack[12] = request[10];
                if (setup) { ack[18] = 1; ack[19] = 224; }
                else { ack[9] = 5; ack[13] = 1; ack[14] = Refuse ? (byte)5 : (byte)255; ack[15] = 4; ack[17] = 8; ack[18] = request[5]; }
                return ack;
            }
            finally { Interlocked.Decrement(ref Active); }
        }
        public void Dispose() { Closes++; }
    }

    private static int checks;
    private static bool Failed(Action call) { try { call(); return false; } catch { return true; } }
    private static void Check(bool pass, string name) { if (!pass) throw new Exception(name); checks++; }

    private static void Main(string[] args)
    {
        string pidFile = Environment.GetEnvironmentVariable("BRIDGE_S7_FIXTURE_PIDFILE");
        if (pidFile != null)
        {
            File.WriteAllText(pidFile, Process.GetCurrentProcess().Id.ToString());
            string connect = Console.ReadLine();
            if (connect == null || !connect.Contains("\"timeout_ms\":1000")) return;
            Console.WriteLine("{\"ok\":true,\"value\":true}");
            Console.ReadLine(); Thread.Sleep(20000);
            return;
        }
        var probe = new Probe(); var conn = new S7Connection(probe);
        probe.Delay = 2;
        var gate = new ManualResetEventSlim(); var threads = new List<Thread>(); int errors = 0;
        for (int i = 0; i < 8; i++)
        {
            var t = new Thread(delegate() {
                gate.Wait();
                for (int j = 0; j < 4; j++) if (Failed(delegate { conn.Read(1, 0, 1); })) Interlocked.Increment(ref errors);
            });
            t.Start(); threads.Add(t);
        }
        gate.Set();
        foreach (var t in threads) Check(t.Join(10000), "reader did not finish");
        gate.Dispose();
        Check(errors == 0, "parallel reads failed");
        Console.WriteLine("peak in-flight PDU requests (8 readers): " + probe.Peak);
#if !BASELINE
        Check(probe.Peak == 1, "negotiated single job exceeded");
#endif
        conn.Dispose();
        foreach (bool timeout in new[] { false, true })
        {
            probe = new Probe(); conn = new S7Connection(probe);
            probe.Drop = timeout; probe.Late = !timeout;
            Check(Failed(delegate { conn.Read(1, 0, 1); }), "bad response should fail");
            probe.Drop = probe.Late = false;
            int first = probe.Calls;
            bool rejected = Failed(delegate { conn.Read(1, 0, 1); });
            Console.WriteLine((timeout ? "timeout" : "mismatched reference") + ": additional sends on failed session = " + (probe.Calls - first));
#if !BASELINE
            Check(rejected && probe.Calls == first, "session must refuse subsequent requests");
#endif
            conn.Dispose(); conn.Dispose();
#if !BASELINE
            Check(probe.Closes == 1, "single transport release");
#endif
        }
        probe = new Probe();
        using (var live = new S7Connection(probe))
        {
            probe.Refuse = true;
            Check(Failed(delegate { live.Read(1, 0, 1); }), "item rejection");
            probe.Refuse = false;
            Check(live.Read(1, 0, 1).Length == 1, "connection after item rejection");
            for (int i = 0; i < 1000; i++) live.Read(1,0,1);
            long before = GC.GetTotalMemory(true);
            var timer = Stopwatch.StartNew();
            for (int i = 0; i < 100000; i++) live.Read(1, 0, 1);
            timer.Stop();
            long delta = GC.GetTotalMemory(true) - before;
            Console.WriteLine("100000 direct mock exchanges, including sequence wrap: " + timer.ElapsedMilliseconds + " ms, retained managed byte delta " + delta);
            Check(probe.Calls == 101003, "exchange loss or replay");
        }
#if !BASELINE
        CheckWorkerReplies();
        CheckProcessReap();
        CheckTcpDeadline();
        NativeBlock.CheckRoundtrip();
        if (args.Length == 1) RunReplySoak(int.Parse(args[0]));
#endif
        Console.WriteLine("PASS: " + checks + " offline S7 session checks");
    }
#if !BASELINE
    private static void CheckProcessReap()
    {
        string pidFile = Path.GetTempFileName();
        string previous = Environment.GetEnvironmentVariable("BRIDGE_S7_FIXTURE_PIDFILE");
        try
        {
            Environment.SetEnvironmentVariable("BRIDGE_S7_FIXTURE_PIDFILE", pidFile);
            var timer = Stopwatch.StartNew();
            string exe = typeof(S7SessionChecks).Assembly.Location;
            using (var transport = new S7OnlineTransport(exe, "127.0.0.1", 0, 1, 1000))
            {
                Check(Failed(delegate { new S7Connection(transport); }), "unresponsive helper must fail negotiation");
            }
            int pid = int.Parse(File.ReadAllText(pidFile));
            try { using (var exited = Process.GetProcessById(pid)) Check(exited.HasExited, "helper survived cleanup"); }
            catch (ArgumentException) { checks++; }
            Check(timer.Elapsed < TimeSpan.FromSeconds(8), "bounded helper shutdown");
            Console.WriteLine("simulated hung helper reaped in " + timer.ElapsedMilliseconds + " ms");
        }
        finally
        {
            Environment.SetEnvironmentVariable("BRIDGE_S7_FIXTURE_PIDFILE", previous);
            File.Delete(pidFile);
        }
    }

    private static void CheckTcpDeadline()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var peer = new Thread(delegate()
        {
            try
            {
                using (var client = listener.AcceptTcpClient())
                {
                    client.NoDelay = true; client.ReceiveTimeout = 3000;
                    var socket = client.GetStream();
                    for (int i = 0; i < 22; i++) if (socket.ReadByte() == -1) return;
                    byte[] confirm = {3,0,0,11,6,0xd0,0,0,0,0,0};
                    socket.Write(confirm,0,confirm.Length);
                    // One valid ACK frame split into pieces; each arrives within the socket timeout.
                    byte[] ack = {3,0,0,27,2,0xf0,0x80,0x32,3,0,0,0,1,0,8,0,0,0,0,0xf0,0,0,1,0,1,1,0xe0};
                    foreach (byte b in ack) { socket.WriteByte(b); Thread.Sleep(30); }
                }
            }
            catch (IOException) { /* client closed its timed-out socket */ }
            catch (SocketException) { /* client closed during handshake */ }
        });
        peer.IsBackground = true; peer.Start();
        try
        {
            var ip = (IPEndPoint)listener.LocalEndpoint;
            using (var transport = new S7TcpTransport("127.0.0.1", ip.Port, 0, 1, 220))
            {
                Check(Failed(delegate { new S7Connection(transport); }), "deadline must cover all fragments");
            }
        }
        finally { listener.Stop(); Check(peer.Join(3000), "loopback reader cleaned up"); }
    }

    private sealed class NativeBlock : PlcS7onlineMsgPumpS7
    {
        private NativeBlock() : base(IPAddress.Loopback,0,1) { }
        internal static void CheckRoundtrip()
        {
            var block = new S7OexchangeBlock { opcode=7, fill_length_1=4, headerlength=80, user_data_1=new byte[1024] };
            block.user_data_1[0]=42; block.user_data_1[1023]=123;
            byte[] buffer = new byte[Marshal.SizeOf(typeof(S7OexchangeBlock))];
            for (int i=0; i<10000; i++)
            {
                WriteInlineStruct(block,buffer);
                var read = ReadBlock(buffer);
                if (read.opcode != 7 || read.fill_length_1 != 4 || buffer[80] != 42 || read.user_data_1[1023] != 123)
                    throw new Exception("driver block marshal mismatch");
            }
            checks++;
            Check(Failed(delegate { WriteInlineStruct(block,new byte[1]); }), "bounded marshal destination");
        }
    }

    private static void RunReplySoak(int seconds)
    {
        var replies = new WorkerReplies(); var connect = replies.Begin(null); replies.Connected(); replies.Wait(connect,1000);
        using (var process = Process.GetCurrentProcess())
        using (var queue = new BlockingCollection<byte[]>(1))
        {
            var receiver = new Thread(delegate()
            {
                foreach (var pdu in queue.GetConsumingEnumerable()) replies.AcceptPdu(pdu);
            });
            receiver.IsBackground = true; receiver.Start();
            int count = 0, baselineHandles = 0; long baselineBytes = 0;
            var watch = Stopwatch.StartNew();
            while (count < 1000 || watch.Elapsed < TimeSpan.FromSeconds(seconds))
            {
                ushort reference = unchecked((ushort)count++);
                var current = replies.Begin(reference);
                var pdu = new byte[]{0x32,3,0,0,(byte)(reference >> 8),(byte)reference};
                queue.Add(pdu);
                if (!Object.ReferenceEquals(replies.Wait(current,5000),pdu)) throw new Exception("stale worker reply");
                if (count == 1000)
                {
                    // Initialize Process.HandleCount's framework cache before measuring retained memory.
                    process.Refresh(); baselineHandles = process.HandleCount;
                    GC.Collect(); GC.WaitForPendingFinalizers(); baselineBytes = GC.GetTotalMemory(true);
                }
                if ((count & 255) == 0) Thread.Sleep(2);
            }
            process.Refresh();
            int finalHandles = process.HandleCount, growth = finalHandles - baselineHandles;
            GC.Collect(); GC.WaitForPendingFinalizers();
            long finalBytes = GC.GetTotalMemory(true), retained = finalBytes - baselineBytes;
            queue.CompleteAdding(); Check(receiver.Join(3000), "soak receiver stopped");
            Console.WriteLine("callback soak: " + watch.ElapsedMilliseconds + " ms, " + count + " exchanges, retained managed bytes delta "
                + retained + " (" + baselineBytes + " -> " + finalBytes + "), process handles delta " + growth
                + " (" + baselineHandles + " -> " + finalHandles + ")");
            Check(retained < 1024*1024 && growth <= 12, "bounded worker callback resources");
        }
    }

    private static void CheckWorkerReplies()
    {
        var replies = new WorkerReplies();
        var connect = replies.Begin(null);
        replies.AcceptPdu(new byte[]{0x32, 3, 0, 0, 0, 4});
        Check(!connect.IsCompleted, "PDU cannot satisfy connect");
        replies.Connected();
        replies.Wait(connect, 100);
        var current = replies.Begin(7);
        replies.Connected();
        replies.AcceptPdu(new byte[]{0x32, 3, 0, 0, 0, 6});
        Check(!current.IsCompleted, "ignore previous job and duplicate connect");
        var valid = new byte[]{0x32, 3, 0, 0, 0, 7};
        replies.AcceptPdu(valid);
        Check(Object.ReferenceEquals(valid, replies.Wait(current, 100)), "PDU from current job");
        current = replies.Begin(8);
        Check(Failed(delegate { replies.Wait(current, 10); }), "bounded response timeout");
        replies.AcceptPdu(new byte[]{0x32, 3, 0, 0, 0, 8});
        Check(Failed(delegate { replies.Begin(9); }), "ignore late response after timeout");
        var failed = new WorkerReplies(); var pending = failed.Begin(null); failed.Fail("worker exited");
        Check(Failed(delegate { failed.Wait(pending, 100); }), "unexpected worker exit");
        Check(Failed(delegate { failed.Begin(null); }), "failed worker cannot connect");
    }
#endif
}
