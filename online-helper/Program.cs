using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;
using PlcsimS7online;

// Only one job is negotiated. Replies from a completed request cannot release the next caller.
internal sealed class WorkerReplies
{
    private readonly object gate = new object();
    private TaskCompletionSource<byte[]> pending;
    private int? reference;
    private string failure;
    private bool connected;

    internal Task<byte[]> Begin(int? pduReference)
    {
        lock (gate)
        {
            if (failure != null) throw new InvalidOperationException(failure);
            if (pending != null && !pending.Task.IsCompleted) throw new InvalidOperationException("S7ONLINE request in progress.");
            if (pduReference.HasValue != connected) throw new InvalidOperationException("S7ONLINE session state changed.");
            reference = pduReference;
            pending = new TaskCompletionSource<byte[]>();
            return pending.Task;
        }
    }
    internal bool IsPending(Task<byte[]> task)
    {
        lock (gate) return failure == null && pending != null && pending.Task == task && !task.IsCompleted;
    }
    internal void Connected()
    {
        lock (gate)
        {
            if (failure != null || pending == null || reference.HasValue || connected) return;
            connected = true;
            pending.TrySetResult(null);
        }
    }
    internal void AcceptPdu(byte[] pdu)
    {
        lock (gate)
        {
            if (failure != null || !connected || pending == null || !reference.HasValue) return;
            if (pdu == null || pdu.Length < 6 || pdu[0] != 0x32 || pdu[1] != 3)
            {
                Fail("Malformed S7ONLINE response.");
                return;
            }
            if (((pdu[4] << 8) | pdu[5]) == reference.Value) pending.TrySetResult(pdu);
        }
    }
    internal void Fail(string reason)
    {
        lock (gate)
        {
            if (failure == null) failure = String.IsNullOrEmpty(reason) ? "S7ONLINE worker disconnected." : reason;
            if (pending != null) pending.TrySetResult(null);
        }
    }
    internal byte[] Wait(Task<byte[]> task, int milliseconds)
    {
        bool completed = task.Wait(milliseconds);
        lock (gate)
        {
            if (!completed && !task.IsCompleted)
            {
                Fail("S7ONLINE response timeout. Reconnect and read the current state.");
                throw new TimeoutException(failure);
            }
            if (failure != null) throw new InvalidOperationException(failure);
            return task.Result;
        }
    }
}

internal static class OnlineWorker
{
    private static readonly WorkerReplies replies = new WorkerReplies();
    private static PlcS7onlineMsgPumpS7 pump;
    private static Thread thread;

    [STAThread]
    private static int Main()
    {
        Console.InputEncoding = Console.OutputEncoding = new UTF8Encoding(false);
        var json = new JavaScriptSerializer();
        int timeoutMs = 5000; // Keep compatibility with older callers.
        string line;
        try
        {
            while ((line = Console.ReadLine()) != null)
            {
                try
                {
                    var args = json.Deserialize<Dictionary<string, object>>(line);
                    string op = Convert.ToString(args["op"]);
                    object value;
                    if (op == "connect")
                    {
                        if (thread != null) throw new InvalidOperationException("Use a fresh S7ONLINE worker to reconnect.");
                        object requested;
                        if (args.TryGetValue("timeout_ms", out requested)) {
                            if (!(requested is int) || (int)requested < 1000 || (int)requested > 30000)
                                throw new ArgumentOutOfRangeException("timeout_ms");
                            timeoutMs = (int)requested;
                        }
                        IPAddress ip = IPAddress.Parse(Convert.ToString(args["ip"]));
                        int rack = Convert.ToInt32(args["rack"]), slot = Convert.ToInt32(args["slot"]);
                        var pending = replies.Begin(null);
                        thread = new Thread(delegate()
                        {
                            try
                            {
                                using (var window = new PlcS7onlineMsgPumpS7(ip, rack, slot))
                                {
                                    Interlocked.Exchange(ref pump, window);
                                    IntPtr handle = window.Handle;
                                    window.eventOnDataFromPlcsimReceived += OnResponse;
                                    window.BeginInvoke(new Action(delegate { if (replies.IsPending(pending)) window.Connect(); }));
                                    window.Run();
                                }
                            }
                            catch (Exception ex) { replies.Fail(ex.Message); }
                            finally { replies.Fail("S7ONLINE message pump exited."); }
                        });
                        thread.IsBackground = true;
                        thread.SetApartmentState(ApartmentState.STA);
                        thread.Start();
                        replies.Wait(pending, timeoutMs);
                        value = true;
                    }
                    else if (op == "exchange")
                    {
                        byte[] pdu = Convert.FromBase64String(Convert.ToString(args["pdu"]));
                        if (pdu.Length < 10 || pdu.Length > 960 || pdu[0] != 0x32 || pdu[1] != 1)
                            throw new ArgumentException("Invalid S7 job.");
                        var pending = replies.Begin((pdu[4] << 8) | pdu[5]);
                        var window = Volatile.Read(ref pump);
                        window.BeginInvoke(new Action(delegate { if (replies.IsPending(pending)) window.SendPdu(pdu); }));
                        value = Convert.ToBase64String(replies.Wait(pending, timeoutMs));
                    }
                    else if (op == "close") { Close(); value = true; }
                    else throw new ArgumentException("Unknown operation.");
                    Console.WriteLine(json.Serialize(new { ok = true, value = value }));
                }
                catch (Exception ex)
                {
                    replies.Fail(ex.Message);
                    Console.WriteLine(json.Serialize(new { ok = false, error = ex.Message }));
                    return 1;
                }
            }
            return 0;
        }
        finally { Close(); }
    }

    private static void OnResponse(PlcS7onlineMsgPump.MessageFromPlcsim message)
    {
        switch (message.type)
        {
            case PlcS7onlineMsgPump.MessageFromPlcsimType.ConnectSuccess: replies.Connected(); break;
            case PlcS7onlineMsgPump.MessageFromPlcsimType.Pdu: replies.AcceptPdu(message.pdu); break;
            case PlcS7onlineMsgPump.MessageFromPlcsimType.ConnectError:
            case PlcS7onlineMsgPump.MessageFromPlcsimType.ErrorMessage: replies.Fail(message.textmessage); break;
        }
    }
    private static void Close()
    {
        replies.Fail("S7ONLINE worker closed.");
        var window = Interlocked.Exchange(ref pump, null);
        if (thread == null || !thread.IsAlive) return;
        try { if (window != null) window.BeginInvoke(new Action(window.Shutdown)); }
        catch (InvalidOperationException) { /* handle already closed */ }
        thread.Join(1500);
    }
}
