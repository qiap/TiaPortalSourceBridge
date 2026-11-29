using System;
using System.IO;
using System.Text;

namespace TiaPortalSourceBridge.Mcp
{
    // Diagnostic streams only. Recovery journals and write receipts have their own retention policy.
    internal sealed class DiagnosticLogWriter : TextWriter
    {
        private const int Limit = 4 * 1024 * 1024;
        private static readonly UTF8Encoding Utf8 = new UTF8Encoding(false);
        private readonly string path;
        private readonly object gate = new object();
        internal DiagnosticLogWriter(string path) { this.path = path; }
        public override Encoding Encoding { get { return Utf8; } }
        public override void Write(string value) { Append(value ?? ""); }
        public override void WriteLine(string value) { Append((value ?? "") + Environment.NewLine); }

        private void Append(string value)
        {
            // Bound individual stderr messages as well as the total diagnostic log.
            if (value.Length > 65536) value = value.Substring(0, 65536) + " …[诊断行截断]" + Environment.NewLine;
            byte[] data = Utf8.GetBytes(value);
            lock (gate)
            {
                try
                {
                    var info = new FileInfo(path);
                    if (info.Exists && info.Length + data.Length > Limit)
                    {
                        string previous = path + ".1";
                        if (File.Exists(previous)) File.Replace(path, previous, null);
                        else File.Move(path, previous);
                    }
                    using (var stream = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete))
                        stream.Write(data, 0, data.Length);
                }
                catch (IOException) { /* Another process can rotate or own the same diagnostic file. */ }
                catch (UnauthorizedAccessException) { /* Diagnostics must not invalidate an engineering result. */ }
            }
        }
    }
}
