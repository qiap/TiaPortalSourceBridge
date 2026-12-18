using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using TiaPortalSourceBridge.Mcp;

namespace TiaPortalSourceBridge.Web
{
    internal sealed partial class WebServer
    {
        private sealed class StaticAsset
        {
            internal long Ticks, Length, LastUse;
            internal string ETag, ContentType, FilePath;
            internal byte[] Bytes;
        }
        private const long StaticCacheBytes = 16 * 1024 * 1024;
        private const int StaticCacheEntries = 128;
        private readonly Dictionary<string, StaticAsset> staticAssets = new Dictionary<string, StaticAsset>(StringComparer.OrdinalIgnoreCase);
        private readonly object staticAssetGate = new object();
        private long assetClock, retainedBytes;
        private static readonly Lazy<StaticAsset> embeddedDashboard = new Lazy<StaticAsset>(() =>
            BufferedAsset("text/html; charset=utf-8", Encoding.UTF8.GetBytes(EmbeddedAssets.GetDashboardHtml()), 0));

        private static string QuotedHash(byte[] hash)
        {
            return "\"" + Convert.ToBase64String(hash) + "\"";
        }

        private static bool NotModified(HttpListenerContext context, string tag, string policy)
        {
            var response = context.Response;
            response.Headers["ETag"] = tag;
            response.Headers["Cache-Control"] = policy;
            var request = context.Request;
            string validators = request.Headers["If-None-Match"];
            if ((request.HttpMethod != "GET" && request.HttpMethod != "HEAD") || string.IsNullOrEmpty(validators))
                return false;
            string opaque = tag.StartsWith("W/", StringComparison.Ordinal) ? tag.Substring(2) : tag;
            foreach (string part in validators.Split(',')) {
                string candidate = part.Trim();
                if (candidate.StartsWith("W/", StringComparison.Ordinal)) candidate = candidate.Substring(2);
                if (candidate != "*" && candidate != opaque) continue;
                response.StatusCode = 304;
                response.Close();
                return true;
            }
            return false;
        }

        private void SendExecutionRecords(HttpListenerContext context)
        {
            var tasks = ActionRunner.ExecutionRecords(_configPath);
            string tag;
            // Length-delimited fields include the in-memory progress message and order of the returned rows.
            using (var digest = SHA256.Create())
            using (var bytes = new MemoryStream()) {
                using (var writer = new BinaryWriter(bytes, Encoding.UTF8, true)) {
                    foreach (var task in tasks) {
                        WriteField(writer, task.id); WriteField(writer, task.status); WriteField(writer, task.updated);
                        WriteField(writer, task.message); WriteField(writer, task.operation_id); WriteField(writer, task.source);
                        WriteField(writer, task.action); WriteField(writer, task.target); WriteField(writer, task.started);
                        WriteField(writer, task.next_action);
                        writer.Write(task.stages==null ? 0 : task.stages.Count);
                        if (task.stages!=null) foreach(var stage in task.stages) {
                            WriteField(writer, stage.Key); WriteField(writer, Convert.ToString(stage.Value));
                        }
                        writer.Write(task.pid); writer.Write(task.processStart);
                    }
                }
                bytes.Position = 0;
                tag = "W/" + QuotedHash(digest.ComputeHash(bytes));
            }
            if (!NotModified(context, tag, "private, no-store")) SendJson(context.Response, 200, new { tasks = tasks });
        }

        private static void WriteField(BinaryWriter writer, string value)
        {
            writer.Write(value != null);
            if (value != null) writer.Write(value);
        }

        private static string AssetType(string file)
        {
            switch (Path.GetExtension(file).ToLowerInvariant()) {
                case ".css": return "text/css; charset=utf-8";
                case ".js": return "application/javascript; charset=utf-8";
                case ".json": return "application/json; charset=utf-8";
                case ".svg": return "image/svg+xml";
                case ".ico": return "image/x-icon";
                case ".png": return "image/png";
                default: return "text/html; charset=utf-8";
            }
        }

        private static StaticAsset BufferedAsset(string type, byte[] bytes, long ticks)
        {
            using (var hash = SHA256.Create()) {
                return new StaticAsset { Ticks = ticks, Length = bytes.LongLength, Bytes = bytes,
                    ContentType = type, ETag = QuotedHash(hash.ComputeHash(bytes)) };
            }
        }

        private StaticAsset GetStaticAsset(string path)
        {
            lock (staticAssetGate) {
                var file = new FileInfo(path);
                StaticAsset old;
                staticAssets.TryGetValue(path, out old);
                if (old != null) {
                    if (file.Exists && old.Ticks == file.LastWriteTimeUtc.Ticks && old.Length == file.Length) {
                        old.LastUse = ++assetClock;
                        return old;
                    }
                    staticAssets.Remove(path);
                    retainedBytes -= old.Length;
                }
                if (!file.Exists) return null;
                string type = AssetType(path);
                long ticks = file.LastWriteTimeUtc.Ticks;
                // Oversized local assets can still revalidate without occupying the process cache.
                if (file.Length > StaticCacheBytes)
                    return new StaticAsset { FilePath = path, ContentType = type };
                var asset = BufferedAsset(type, File.ReadAllBytes(path), ticks);
                file.Refresh();
                if (!file.Exists || file.LastWriteTimeUtc.Ticks != ticks || file.Length != asset.Length || asset.Length > StaticCacheBytes)
                    return asset;
                while (staticAssets.Count >= StaticCacheEntries || retainedBytes + asset.Length > StaticCacheBytes) {
                    var evicted = staticAssets.OrderBy(pair => pair.Value.LastUse).First();
                    retainedBytes -= evicted.Value.Length;
                    staticAssets.Remove(evicted.Key);
                }
                asset.LastUse = ++assetClock;
                staticAssets.Add(path, asset);
                retainedBytes += asset.Length;
                return asset;
            }
        }

        private static void SendAsset(HttpListenerContext context, StaticAsset asset)
        {
            var response = context.Response;
            response.ContentType = asset.ContentType;
            if (asset.FilePath == null) {
                if (NotModified(context, asset.ETag, "no-cache")) return;
                response.ContentLength64 = asset.Length;
                if (context.Request.HttpMethod != "HEAD") response.OutputStream.Write(asset.Bytes, 0, asset.Bytes.Length);
            } else {
                using (var input = File.OpenRead(asset.FilePath)) {
                    long ticks = File.GetLastWriteTimeUtc(asset.FilePath).Ticks;
                    string tag = "W/\"" + ticks.ToString("x") + "-" + input.Length.ToString("x") + "\"";
                    if (NotModified(context, tag, "no-cache")) return;
                    response.ContentLength64 = input.Length;
                    if (context.Request.HttpMethod != "HEAD") input.CopyTo(response.OutputStream);
                }
            }
            response.Close();
        }
    }
}
