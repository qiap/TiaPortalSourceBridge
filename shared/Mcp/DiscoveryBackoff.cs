using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace TiaPortalSourceBridge.Mcp
{
    // Owned by the router's STA. A direct query gets one immediate retry per failure window.
    internal sealed class DiscoveryBackoff
    {
        private readonly Dictionary<string,long> failure = new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> retried = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        private readonly Func<long> milliseconds;
        internal DiscoveryBackoff(Func<long> clock = null)
        {
            var elapsed = Stopwatch.StartNew();
            milliseconds = clock ?? (() => elapsed.ElapsedMilliseconds);
        }
        internal void Clear() { failure.Clear(); retried.Clear(); }
        private void Reset(string version) { failure.Remove(version); retried.Remove(version); }

        internal Dictionary<string,object> Run(string version, bool direct, Func<Dictionary<string,object>> call)
        {
            long at;
            if (failure.TryGetValue(version,out at)) {
                long remaining = at + 5000 - milliseconds();
                if (remaining <= 0) Reset(version);
                else if (!direct || !retried.Add(version))
                    throw new InvalidOperationException(version + " 工程发现暂不可用，请在 " + ((remaining+999)/1000) + " 秒后重试或指定 project_path。");
            }
            bool success = false;
            try {
                var result = call();
                object value;
                success = !result.TryGetValue("isError",out value) || !Convert.ToBoolean(value);
                return result;
            } finally {
                if (success) Reset(version);
                else failure[version] = milliseconds();
            }
        }
    }
}
