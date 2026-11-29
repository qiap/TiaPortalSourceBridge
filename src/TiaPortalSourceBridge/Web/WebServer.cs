using System.Runtime.InteropServices;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Web.Script.Serialization;
using TiaPortalSourceBridge.Configuration;
using TiaPortalSourceBridge.Interactive;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Mcp;
using TiaPortalSourceBridge.Simulation;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Web
{
    internal sealed partial class WebServer
    {
        private readonly HttpListener _listener;
        private readonly ActionTarget actionTargets = new ActionTarget();
        private readonly string _configPath;
        private readonly int _port;
        private readonly DateTime _startTime;
        private static JavaScriptSerializer RequestJson() { return new JavaScriptSerializer { MaxJsonLength = 64 * 1024 * 1024 }; }
        private volatile bool _running;
        private AppConfig _config;

        private static readonly object _plcLock = new object();
        private static DateTime _lastPortalScan = DateTime.MinValue;
        private static DateTime _lastSuccessfulPortalScan = DateTime.MinValue;
        private static IList<PortalProcessInfo> _cachedPortalProcs = new List<PortalProcessInfo>();
        private readonly object selectionGate = new object();
        private static readonly object _portalLock = new object();
        private static bool _portalScanRunning;
        private static string _portalScanError = "";
        private static int _dashboardToolCount;
        private static readonly object _toolCountLock = new object();
        private static Func<AppConfig,IList<PortalProcessInfo>> _portalDiscoveryReader = config => DiscoverDashboardProjects(config.ConfigFilePath);
        private static string _lastDetectedLiveProject = "";
        private static readonly Dictionary<string, List<Dictionary<string, string>>> _projectPlcsCache =
            new Dictionary<string, List<Dictionary<string, string>>>(StringComparer.OrdinalIgnoreCase);

        private static IList<PortalProcessInfo> GetRunningProjectsCached(AppConfig config, bool force = false)
        {
            lock (_portalLock)
            {
                if (!_portalScanRunning && (force || (DateTime.UtcNow - _lastPortalScan).TotalSeconds >= 3)) {
                    _portalScanRunning=true;
                    ThreadPool.QueueUserWorkItem(_ => {
                        IList<PortalProcessInfo> list=null;string error="";
                        try { list=_portalDiscoveryReader(config); }catch(Exception ex){error=ex.Message;}
                        lock(_portalLock) {
                            // Failure is not evidence that the previously seen projects closed.
                            if(list!=null){PruneDisconnectedDevices(_cachedPortalProcs,list);_cachedPortalProcs=list;_lastSuccessfulPortalScan=DateTime.UtcNow;}
                            _portalScanError=error;_lastPortalScan=DateTime.UtcNow;_portalScanRunning=false;
                        }
                    });
                }
                return _cachedPortalProcs;
            }
        }
        private static object PortalDiscoveryState()
        {
            lock(_portalLock)return new { state=_portalScanRunning?"pending":_portalScanError.Length>0?"failed":"ready",
                snapshot_utc=_lastSuccessfulPortalScan==DateTime.MinValue?"":_lastSuccessfulPortalScan.ToString("o"),
                last_attempt_utc=_lastPortalScan==DateTime.MinValue?"":_lastPortalScan.ToString("o"),error=_portalScanError,
                current_verified=!_portalScanRunning&&_portalScanError.Length==0 };
        }

        private static bool PathsEqual(string a, string b)
        {
            if (string.Equals(a, b, StringComparison.OrdinalIgnoreCase)) return true;
            if (string.IsNullOrWhiteSpace(a) || string.IsNullOrWhiteSpace(b)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(a).TrimEnd('\\', '/'), Path.GetFullPath(b).TrimEnd('\\', '/'), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }

        public WebServer(string configPath, int port)
        {
            _configPath = Path.GetFullPath(configPath);
            _port = port;
            _startTime = DateTime.UtcNow;
            _config = ConfigLoader.Load(_configPath);

            _listener = new HttpListener();
            _listener.Prefixes.Add("http://localhost:" + port + "/");
            _listener.Prefixes.Add("http://127.0.0.1:" + port + "/");
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetConsoleWindow();

        [DllImport("user32.dll")]
        private static extern bool ShowWindow(IntPtr hWnd, int nCmdShow);

        public static void HideConsole()
        {
            try
            {
                IntPtr hWnd = GetConsoleWindow();
                if (hWnd != IntPtr.Zero)
                {
                    ShowWindow(hWnd, 0); // SW_HIDE = 0
                }
            }
            catch { }
        }

        private static string CurrentBuildStamp()
        {
            var assembly = typeof(WebServer).Assembly;
            return assembly.Location.ToLowerInvariant() + "|" + assembly.ManifestModule.ModuleVersionId;
        }

        private static Dictionary<string, object> RunningIdentity(int port)
        {
            try
            {
                var request = (HttpWebRequest)WebRequest.Create("http://127.0.0.1:" + port + "/api/build");
                request.Timeout = request.ReadWriteTimeout = 1500;
                request.AllowAutoRedirect = false;
                using (var response = request.GetResponse())
                using (var reader = new StreamReader(response.GetResponseStream(), Encoding.UTF8))
                {
                    char[] buffer = new char[4097];
                    int read = reader.ReadBlock(buffer, 0, buffer.Length);
                    if (read == buffer.Length) return null;
                    return new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(new string(buffer,0,read));
                }
            }
            catch (WebException) { return null; }
            catch (ArgumentException) { return null; }
            catch (InvalidOperationException) { return null; }
            catch (IOException) { return null; }
        }

        public static int Start(string configPath, int preferredPort = 18980, bool openBrowser = true, bool hideConsole = false)
        {
            if (hideConsole)
            {
                HideConsole();
            }

            // 看板与 MCP 使用同一个启动入口：先确保后台有一个无窗口的 mcp-host，
            // 客户端配 args=["mcp-client"] 即可直接接入；已有宿主时这里什么都不做。
            var identity = RunningIdentity(preferredPort);
            if (identity != null && identity.ContainsKey("stamp"))
            {
                object config;
                if (!string.Equals(Convert.ToString(identity["stamp"]),CurrentBuildStamp(),StringComparison.OrdinalIgnoreCase) ||
                    !identity.TryGetValue("config_path",out config) ||
                    !string.Equals(Convert.ToString(config),Path.GetFullPath(configPath),StringComparison.OrdinalIgnoreCase))
                {
                    Console.Error.WriteLine("端口 " + preferredPort + " 已有其他版本或配置的看板。请在原看板完成任务后退出，或指定其他端口。");
                    return 1;
                }
                McpHostProcess.StartIfNeeded(configPath);
                if (openBrowser)
                {
                    try
                    {
                        Process.Start(new ProcessStartInfo
                        {
                            FileName = "http://localhost:" + preferredPort + "/",
                            UseShellExecute = true
                        });
                    }
                    catch { }
                }
                return 0;
            }

            int port = preferredPort;
            WebServer server = null;

            for (int attempt = 0; attempt < 10; attempt++)
            {
                try
                {
                    server = new WebServer(configPath, port);
                    server._listener.Start();
                    break;
                }
                catch (HttpListenerException)
                {
                    port++;
                    if (server != null)
                    {
                        try { server._listener.Close(); } catch { }
                    }
                }
            }

            if (server == null || !server._listener.IsListening)
            {
                Console.Error.WriteLine("无法在端口 " + preferredPort + " 到 " + port + " 启动 Web 服务。");
                return 1;
            }

            try { McpHostProcess.StartIfNeeded(configPath); }
            catch { server._listener.Close(); throw; }
            server._running = true;
            server.StartBrowserLifetime();
            string url = "http://localhost:" + port + "/";

            Console.WriteLine("=================================================");
            Console.WriteLine("  TIA Portal Source Bridge - 可视化控制看板");
            Console.WriteLine("=================================================");
            Console.WriteLine("服务地址: " + url);
            Console.WriteLine("当前配置: " + Path.GetFullPath(configPath));
            Console.WriteLine("按 Ctrl+C 可停止看板服务。");
            Console.WriteLine();

            if (openBrowser)
            {
                try
                {
                    Process.Start(new ProcessStartInfo
                    {
                        FileName = url,
                        UseShellExecute = true
                    });
                }
                catch (Exception ex)
                {
                    Console.WriteLine("自动打开浏览器失败，请手动访问 " + url + " (" + ex.Message + ")");
                }
            }

            server.ListenLoop();
            return 0;
        }

        private int pendingHttp;
        private long rejectedHttp;

        private void ListenLoop()
        {
            while (_running)
            {
                try
                {
                    HttpListenerContext context = _listener.GetContext();
                    if (Interlocked.Increment(ref pendingHttp) > 64)
                    {
                        Interlocked.Decrement(ref pendingHttp);
                        Interlocked.Increment(ref rejectedHttp);
                        try
                        {
                            context.Response.Headers["Retry-After"] = "1";
                            SendJson(context.Response,503,new {error="看板请求队列已满，本次请求未开始。",code="DASHBOARD_BUSY"});
                        }
                        catch (HttpListenerException) { context.Response.Abort(); }
                        continue;
                    }
                    ThreadPool.QueueUserWorkItem(state => {
                        try { ProcessRequest((HttpListenerContext)state); }
                        finally { Interlocked.Decrement(ref pendingHttp); }
                    },context);
                }
                catch (HttpListenerException)
                {
                    if (!_running) break;
                }
                catch (Exception ex)
                {
                    if (!_running) break;
                    Console.Error.WriteLine("Web 服务监听错误: " + ex.Message);
                }
            }
        }

        private void ProcessRequest(HttpListenerContext context)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;

            try
            {
                if (request.HttpMethod == "POST" && !IsDashboardOrigin(request))
                { SendJson(response,403,new {error="写入请求须来自本机看板。"});return; }
                // Legacy read-only clients can continue using the existing GET endpoints.
                response.Headers.Add("Access-Control-Allow-Origin", "*");
                response.Headers.Add("Access-Control-Allow-Methods", "GET, POST, OPTIONS");
                response.Headers.Add("Access-Control-Allow-Headers", "Content-Type");

                if (request.HttpMethod == "OPTIONS")
                {
                    response.StatusCode = 204;
                    response.Close();
                    return;
                }

                string rawUrl = request.RawUrl ?? "/";
                string path = rawUrl.Split('?')[0];

                if (path == "/api/execution-log") {
                    response.Headers.Remove("Access-Control-Allow-Origin");
                    response.Headers["Cache-Control"] = "no-store";
                    if (request.HttpMethod != "GET") SendJson(response, 405, new { error = "仅支持读取" });
                    else SendJson(response, 200, new { tasks = ActionRunner.ExecutionRecords(_configPath) });
                    return;
                }
                if (HandleMcpControl(context,path)) return;
                if (HandleIo(context, path)) return;

                if (path.StartsWith("/api/", StringComparison.OrdinalIgnoreCase))
                {
                    if (request.HttpMethod == "POST" && (path.Equals("/api/plc/select", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/project/switch", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/project/select", StringComparison.OrdinalIgnoreCase)))
                    {
                        lock (selectionGate) HandleApi(context, path);
                    }
                    else HandleApi(context, path);
                }
                else
                {
                    ServeStaticFile(context, path);
                }
            }
            catch (Exception ex)
            {
                // A disconnected browser can fail after headers are already on the wire.
                // Keep failures to send the error response inside this request's thread.
                try
                {
                    SendJson(response, 500, new Dictionary<string, object>
                    {
                        { "error", ex.Message },
                        { "stack", ex.StackTrace }
                    });
                }
                catch (Exception sendError)
                {
                    Console.Error.WriteLine("Web response ended: " + sendError.Message);
                    response.Abort();
                }
            }
        }

        private void ServeStaticFile(HttpListenerContext context, string path)
        {
            HttpListenerResponse response = context.Response;
            string rootDir = Path.GetDirectoryName(_configPath);
            string webDir = Path.Combine(rootDir, "web");

            if (path == "/" || string.IsNullOrWhiteSpace(path))
            {
                path = "/index.html";
            }

            string relativePath = path.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string localFilePath = Path.Combine(webDir, relativePath);

            if (File.Exists(localFilePath))
            {
                string ext = Path.GetExtension(localFilePath).ToLowerInvariant();
                string contentType = "text/html; charset=utf-8";
                if (ext == ".css") contentType = "text/css; charset=utf-8";
                else if (ext == ".js") contentType = "application/javascript; charset=utf-8";
                else if (ext == ".json") contentType = "application/json; charset=utf-8";
                else if (ext == ".svg") contentType = "image/svg+xml";
                else if (ext == ".ico") contentType = "image/x-icon";
                else if (ext == ".png") contentType = "image/png";

                byte[] bytes = File.ReadAllBytes(localFilePath);
                response.ContentType = contentType;
                response.ContentLength64 = bytes.Length;
                response.OutputStream.Write(bytes, 0, bytes.Length);
                response.Close();
                return;
            }

            // Fallback to embedded default HTML
            if (path == "/index.html" || path == "/")
            {
                byte[] htmlBytes = Encoding.UTF8.GetBytes(EmbeddedAssets.GetDashboardHtml());
                response.ContentType = "text/html; charset=utf-8";
                response.ContentLength64 = htmlBytes.Length;
                response.OutputStream.Write(htmlBytes, 0, htmlBytes.Length);
                response.Close();
                return;
            }

            response.StatusCode = 404;
            response.Close();
        }

        private static string GetQueryParam(HttpListenerRequest request, string name)
        {
            string rawUrl = request.RawUrl;
            if (string.IsNullOrEmpty(rawUrl)) return "";
            int qIdx = rawUrl.IndexOf('?');
            if (qIdx < 0 || qIdx >= rawUrl.Length - 1) return "";
            string query = rawUrl.Substring(qIdx + 1);
            string[] pairs = query.Split('&');
            foreach (string pair in pairs)
            {
                int eq = pair.IndexOf('=');
                if (eq > 0)
                {
                    string k = pair.Substring(0, eq);
                    if (string.Equals(k, name, StringComparison.OrdinalIgnoreCase))
                    {
                        string v = pair.Substring(eq + 1);
                        try
                        {
                            return Uri.UnescapeDataString(v.Replace("+", " "));
                        }
                        catch
                        {
                            return v;
                        }
                    }
                }
            }
            return "";
        }

        private static List<Dictionary<string, object>> ReadPortalProcessDetails()
        {
            var procs = new List<Dictionary<string, object>>();
            foreach (var p in Process.GetProcessesByName("Siemens.Automation.Portal"))
            {
                try
                {
                    string exe = p.MainModule != null ? p.MainModule.FileName : "";
                    string ver = "";
                    if (!string.IsNullOrEmpty(exe))
                    {
                        Match m = Regex.Match(exe, @"Portal\s+V(?<ver>\d+(?:[._]\d+)?)", RegexOptions.IgnoreCase);
                        if (m.Success) ver = "V" + m.Groups["ver"].Value;
                    }
                    if (string.IsNullOrEmpty(ver) && p.MainModule != null && p.MainModule.FileVersionInfo != null)
                    {
                        int maj = p.MainModule.FileVersionInfo.FileMajorPart;
                        if (maj >= 1000) maj = maj / 100;
                        if (maj > 0) ver = "V" + maj;
                    }

                    procs.Add(new Dictionary<string, object>
                    {
                        { "pid", p.Id },
                        { "name", p.ProcessName },
                        { "title", p.MainWindowTitle },
                        { "memory_mb", (p.WorkingSet64 / 1024 / 1024) },
                        { "version", ver }
                    });

                }
                catch { }
                finally { p.Dispose(); }
            }

            return procs;
        }

        private static readonly object catalogGate = new object();
        private static string catalogProject;
        private static ProjectIndexStore dashboardIndex;
        private static T ReadIndex<T>(string project,Func<ProjectIndexStore,T> read)
        {
            lock(catalogGate) {
                if(dashboardIndex==null || !PathsEqual(project,catalogProject)) {
                    dashboardIndex=new ProjectIndexStore(project,PortalVersions.FromProjectPath(project));catalogProject=project;
                }
                return read(dashboardIndex);
            }
        }

        private static readonly object offlineDeviceGate = new object();
        private static string offlineDeviceKey;
        private static DateTime offlineDeviceUntil;
        private static Lazy<List<Dictionary<string,string>>> offlineDevices;

        private static List<Dictionary<string,string>> GetPlcsOffline(string rootDir,string project)
        {
            if (string.IsNullOrWhiteSpace(project))return new List<Dictionary<string,string>>();
            string directory=Path.GetDirectoryName(project), backups=Path.Combine(rootDir,"block-backups");
            var catalog=new FileInfo(Path.Combine(directory,".tia-source-index",Path.GetFileName(project),"catalog.json"));
            var hardware=new FileInfo(Path.Combine(directory,"System","PEData.plf"));
            string key=project+"|"+backups+"|"+Directory.GetLastWriteTimeUtc(backups).Ticks+"|"+
                (catalog.Exists?catalog.Length:0)+"|"+catalog.LastWriteTimeUtc.Ticks+"|"+hardware.LastWriteTimeUtc.Ticks;
            Lazy<List<Dictionary<string,string>>> rows;
            lock(offlineDeviceGate) {
                if(offlineDeviceKey!=key || DateTime.UtcNow>=offlineDeviceUntil) {
                    offlineDeviceKey=key; offlineDeviceUntil=DateTime.UtcNow.AddSeconds(30);
                    offlineDevices=new Lazy<List<Dictionary<string,string>>>(()=>ReadOfflineDevices(project,catalog,backups));
                }
                rows=offlineDevices;
            }
            return rows.Value;
        }

        private static List<Dictionary<string,string>> ReadOfflineDevices(string project,FileInfo catalog,string backups)
        {
            var owners=new Dictionary<string,bool>(StringComparer.OrdinalIgnoreCase);
            if(catalog.Exists) try {
                var data=ReadIndex(project,store=>store.Load());
                foreach(var row in data.objects)
                    if(!string.IsNullOrWhiteSpace(row.owner) && row.kind != null && (row.kind.StartsWith("plc.",StringComparison.Ordinal) ||
                        row.kind=="Block" || row.kind=="TagTable")) owners[row.owner]=true;
            } catch(IOException) { } catch(InvalidOperationException) { } catch(ArgumentException) { }
            if(Directory.Exists(backups))
                foreach(var meta in new DirectoryInfo(backups).EnumerateFiles("*.meta.json").OrderByDescending(f=>f.LastWriteTimeUtc).Take(30))
                    try {
                        var data=IndexJson.Serializer().Deserialize<Dictionary<string,object>>(File.ReadAllText(meta.FullName,Encoding.UTF8));
                        string name=Text(data,"Plc");
                        if(string.IsNullOrWhiteSpace(name) || !PathsEqual(Text(data,"ProjectPath"),project) || owners.ContainsKey(name)) continue;
                        if(!owners.Keys.Any(owner=>PathsEqualName(ExtractCpuName(owner),name))) owners[name]=false;
                    } catch(IOException) { } catch(InvalidOperationException) { } catch(ArgumentException) { }
            return owners.Select(pair=>{
                string cpu=ExtractCpuName(pair.Key),station=ExtractStationName(pair.Key);
                var hint=HardwareHint(project,cpu);
                return new Dictionary<string,string>{{"fullName",pair.Key},{"cpuName",cpu},{"stationName",station},
                    {"displayName",hint[0]==""?FormatPlcDisplayName(pair.Key):cpu+" ["+hint[0]+"] ("+station+")"},
                    {"hardwareType",hint[0]},{"orderNumber",hint[1]},{"evidence",pair.Value?"index":"backup"}};
            }).ToList();
        }

        internal static Dictionary<string,string> ResolveDashboardPlc(List<Dictionary<string,string>> entries,string selected)
        {
            var exact=entries.Where(p=>PathsEqualName(p["fullName"],selected)).Take(2).ToArray();
            if(exact.Length==1)return exact[0];
            var aliases=entries.Where(p=>!string.IsNullOrWhiteSpace(selected) && (PathsEqualName(p["cpuName"],selected) ||
                PathsEqualName(p["displayName"],selected) || PathsEqualName(p["stationName"],selected))).Take(2).ToArray();
            if(aliases.Length==1)return aliases[0];
            return string.IsNullOrWhiteSpace(selected) && entries.Count==1 && TextEvidenceAllowsDefault(entries[0]) ? entries[0] : null;
        }

        private static bool TextEvidenceAllowsDefault(Dictionary<string,string> entry)
        { string evidence; return !entry.TryGetValue("evidence",out evidence) || evidence!="backup"; }

        private static bool PathsEqualName(string a,string b)
        { return string.Equals(a,b,StringComparison.OrdinalIgnoreCase); }

        private static readonly object hardwareHintGate = new object();
        private static readonly Dictionary<string,string[]> hardwareHints = new Dictionary<string,string[]>(StringComparer.OrdinalIgnoreCase);

        // Offline PEData contains hints only. Never infer a PLC identity from an unrelated device or the file's existence.
        private static string[] HardwareHint(string project,string plc)
        {
            if (string.IsNullOrWhiteSpace(project) || string.IsNullOrWhiteSpace(plc) || plc.Length > 512) return new[]{"",""};
            try
            {
                var file = new FileInfo(Path.Combine(Path.GetDirectoryName(project),"System","PEData.plf"));
                if (!file.Exists) return new[]{"",""};
                string key = file.FullName + "|" + file.Length + "|" + file.LastWriteTimeUtc.Ticks + "|" + plc;
                string[] hint;
                lock(hardwareHintGate) if(hardwareHints.TryGetValue(key,out hint)) return hint;
                hint = new[]{"",""};
                using(var stream = new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite | FileShare.Delete))
                using(var reader = new StreamReader(stream,Encoding.GetEncoding(28591),false,32768))
                {
                    var buffer = new char[32768]; int count;
                    string carry="";
                    while ((count=reader.ReadBlock(buffer,0,buffer.Length))>0)
                    {
                        string chunk=carry+new string(buffer,0,count);
                        int offset=0,hit;
                        while ((hit=chunk.IndexOf(plc,offset,StringComparison.OrdinalIgnoreCase))>=0)
                        {
                            string near=chunk.Substring(hit,Math.Min(600,chunk.Length-hit));
                            // A match at the chunk boundary could be partial; defer it until the next pass.
                            if(near.Length<600 && reader.Peek()>=0) break;
                            var model=Regex.Match(near,@"CPU/(CPU_[A-Za-z0-9_]+)/MDD_");
                            var order=Regex.Match(near,@"MDD_([0-9A-Z]{3,5}[0-9A-Z\-]{6,16})");
                            if(hint[0]=="" && model.Success) hint[0]=model.Groups[1].Value.Replace("CPU_","CPU ").Replace('_','-').Replace("-PN"," PN");
                            if(hint[1]=="" && order.Success) hint[1]=order.Groups[1].Value.Replace("6ES7","6ES7 ");
                            offset=hit+plc.Length;
                        }
                        if(hint[0]!="" && hint[1]!="")break;
                        carry=chunk.Substring(Math.Max(0,chunk.Length-600-plc.Length));
                    }
                }
                lock(hardwareHintGate) { if(hardwareHints.Count>=32) hardwareHints.Clear(); hardwareHints[key]=hint; }
                return hint;
            }
            catch(IOException) { return new[]{"",""}; }
            catch(UnauthorizedAccessException) { return new[]{"",""}; }
        }

        private static string ExtractCpuName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return "";
            string[] parts = fullName.Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length <= 1) return fullName.Trim();
            // In TIA Portal: parts[0] is Station Name (e.g. "S71500/ET200MP station_1"), parts[last] is CPU Name (e.g. "PLC_CPU1513")
            string candidate = parts[parts.Length - 1].Trim();
            if (!string.IsNullOrEmpty(candidate)) return candidate;
            return parts[0].Trim();
        }

        private static string ExtractStationName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return "";
            string[] parts = fullName.Split(new[] { " / " }, StringSplitOptions.RemoveEmptyEntries);
            return parts.Length > 1 ? parts[0].Trim() : "";
        }

        private static string FormatPlcDisplayName(string fullName)
        {
            if (string.IsNullOrEmpty(fullName)) return "";
            string cpu = ExtractCpuName(fullName);
            string station = ExtractStationName(fullName);
            if (!string.IsNullOrEmpty(station) && !string.Equals(cpu, station, StringComparison.OrdinalIgnoreCase))
            {
                return cpu + " (" + station + ")";
            }
            return cpu;
        }

        private static string ExtractShortName(string fullName)
        {
            return ExtractCpuName(fullName);
        }

        private void HandleApi(HttpListenerContext context, string path)
        {
            HttpListenerRequest request = context.Request;
            HttpListenerResponse response = context.Response;
            string method = request.HttpMethod.ToUpperInvariant();

            string rootDir = Path.GetDirectoryName(_configPath);

            if ((path == "/api/browser/heartbeat" || path == "/api/browser/release") && method == "POST")
            {
                var payload = RequestJson().Deserialize<Dictionary<string, object>>(ReadBody(request));
                string clientId = payload != null && payload.ContainsKey("client_id") ? Convert.ToString(payload["client_id"]) : "";
                string pageId = payload != null && payload.ContainsKey("page_id") ? Convert.ToString(payload["page_id"]) : clientId;
                if (clientId.Length < 8 || clientId.Length > 128) { SendJson(response, 400, new { error = "Invalid browser client" }); return; }
                lock (browserLifetimeGate)
                {
                    if (shutdownRequested) { SendJson(response, 503, new { error = "Service stopping" }); return; }
                    if (path.EndsWith("heartbeat")) browserLeases.Heartbeat(clientId, pageId, DateTime.UtcNow);
                    else browserLeases.Release(clientId, pageId, DateTime.UtcNow);
                }
                SendJson(response, 200, new { success = true });
                return;
            }

            if (path.Equals("/api/build", StringComparison.OrdinalIgnoreCase))
            {
                SendJson(response, 200, new Dictionary<string, object> { { "stamp", CurrentBuildStamp() }, { "config_path", _configPath } });
                return;
            }

            if (path.Equals("/api/shutdown", StringComparison.OrdinalIgnoreCase) && method == "POST")
            {
                SendJson(response, 200, new Dictionary<string, object> { { "success", true }, { "message", "控制看板服务正在安全退出..." } });
                RequestDashboardShutdown();
                return;
            }

            if (path.Equals("/api/status", StringComparison.OrdinalIgnoreCase))
            {
                bool forceRefresh = request.QueryString["refresh"] == "true";
                // Catalog lookup must precede discovery, which may hold DashboardGate for a slow Openness call.
                lock(_toolCountLock)if(_dashboardToolCount==0)_dashboardToolCount=DashboardTools(_configPath).Length;
                IList<PortalProcessInfo> runningPortals;object discoveryState;
                lock(_portalLock) { runningPortals=GetRunningProjectsCached(_config, forceRefresh);discoveryState=PortalDiscoveryState(); }

                var recent = RecentSettings.Load(rootDir);
                string activeProject = !string.IsNullOrWhiteSpace(recent.LastProjectPath) ? recent.LastProjectPath : _config.ProjectPath;

                // Live Project Auto-adaptation:
                var openLiveProjects = runningPortals.Where(p => !string.IsNullOrEmpty(p.ProjectPath)).ToList();
                if (openLiveProjects.Count == 1 && !File.Exists(activeProject))
                {
                    lock (selectionGate)
                    {
                        // A manual selection may have completed while discovery was running.
                        recent = RecentSettings.Load(rootDir);
                        activeProject = string.IsNullOrWhiteSpace(recent.LastProjectPath) ? _config.ProjectPath : recent.LastProjectPath;
                        string currentLive = openLiveProjects[0].ProjectPath;
                        if (!File.Exists(activeProject) && !PathsEqual(_lastDetectedLiveProject, currentLive))
                        {
                            _lastDetectedLiveProject = currentLive;
                            recent.LastPlcName = "";
                            recent.LastProjectPath = currentLive;
                            recent.AddRecentProject(currentLive);
                            recent.Save();
                            _config.PlcName = "";
                            _config.OverrideProject(currentLive, true);
                            activeProject = currentLive;
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(activeProject))
                {
                    recent.AddRecentProject(activeProject);
                }

                var osProcesses = ReadPortalProcessDetails();
                var tiaProcs = runningPortals.OrderByDescending(p => PathsEqual(p.ProjectPath, activeProject)).Select(p => {
                    var info = osProcesses.FirstOrDefault(row => Convert.ToInt32(row["pid"]) == p.ProcessId);
                    return info ?? new Dictionary<string, object> { { "pid", p.ProcessId }, { "version", p.PortalVersion }, { "memory_mb", 0 } };
                }).ToList();

                var activePortal = openLiveProjects.FirstOrDefault(p => PathsEqual(p.ProjectPath, activeProject));
                string detectedVersion = string.IsNullOrWhiteSpace(activeProject) ? "" : AppConfig.DetectProjectVersion(activeProject);
                string versionReason = activePortal != null ? "Openness 实时识别当前打开工程" :
                    string.IsNullOrEmpty(detectedVersion) ? "请选择可识别版本的工程" : "本地工程文件版本（当前未打开）";

                // Build Available Projects List for Dropdown
                var availableProjects = new List<Dictionary<string, object>>();

                // 1. Live Running Projects in TIA Portal
                foreach (var lp in openLiveProjects)
                {
                    bool isActive = PathsEqual(lp.ProjectPath, activeProject);
                    if (!availableProjects.Any(x => PathsEqual(Convert.ToString(x["path"]), lp.ProjectPath)))
                    {
                        availableProjects.Add(new Dictionary<string, object>
                        {
                            { "path", lp.ProjectPath },
                            { "name", Path.GetFileName(lp.ProjectPath) },
                            { "pid", lp.ProcessId },
                            { "version", lp.PortalVersion },
                            { "is_running", true },
                            { "is_active", isActive }
                        });
                    }
                }

                // 2. Recent & Local Projects
                if (recent.RecentProjectPaths != null)
                {
                    foreach (var hist in recent.RecentProjectPaths)
                    {
                        if (!string.IsNullOrWhiteSpace(hist) && File.Exists(hist) && !availableProjects.Any(x => PathsEqual(Convert.ToString(x["path"]), hist)))
                        {
                            availableProjects.Add(new Dictionary<string, object>
                            {
                                { "path", hist },
                                { "name", Path.GetFileName(hist) },
                                { "pid", 0 },
                                { "version", AppConfig.DetectProjectVersion(hist) },
                                { "is_running", false },
                                { "is_active", PathsEqual(hist, activeProject) }
                            });
                        }
                    }
                }

                if (!string.IsNullOrWhiteSpace(_config.ProjectPath) && File.Exists(_config.ProjectPath) && !availableProjects.Any(x => PathsEqual(Convert.ToString(x["path"]), _config.ProjectPath)))
                {
                    availableProjects.Add(new Dictionary<string, object>
                    {
                        { "path", _config.ProjectPath },
                        { "name", Path.GetFileName(_config.ProjectPath) },
                        { "pid", 0 },
                        { "version", AppConfig.DetectProjectVersion(_config.ProjectPath) },
                        { "is_running", false },
                        { "is_active", PathsEqual(_config.ProjectPath, activeProject) }
                    });
                }

                // Fast PLC discovery (non-blocking)
                var availablePlcs = GetPlcsFast(rootDir, activeProject);

                string currentPlc = !string.IsNullOrWhiteSpace(recent.LastPlcName) ? recent.LastPlcName : _config.PlcName;
                string currentStation = "", targetPlc = "";
                string currentHw = "";
                string currentOrder = "";
                string currentDisplay = !string.IsNullOrEmpty(currentHw) ? currentPlc + " [" + currentHw + "]" : currentPlc;
                bool liveProject = openLiveProjects.Any(p => PathsEqual(p.ProjectPath, activeProject));
                if (liveProject && availablePlcs.Count == 0) { currentPlc = ""; currentDisplay = "正在实时读取 PLC…"; }

                if (availablePlcs.Count > 0)
                {
                    var matched = ResolveDashboardPlc(availablePlcs,currentPlc);
                    if (matched != null)
                    {
                        targetPlc = matched["fullName"];
                        currentPlc = matched["cpuName"];
                        currentStation = matched["stationName"];
                        currentDisplay = matched["displayName"];
                        currentHw = matched["hardwareType"];
                        currentOrder = matched["orderNumber"];
                    }
                    else { currentPlc = ""; currentDisplay = "请选择目标 PLC"; }

                }

                int backupCount = 0;
                string backupDir = Path.Combine(rootDir, "block-backups");
                if (Directory.Exists(backupDir))
                {
                    backupCount = Directory.GetFiles(backupDir, "*.meta.json").Length;
                }

                int configBackupCount = 0;
                string configBackupDir = Path.Combine(rootDir, "configuration-backups");
                if (Directory.Exists(configBackupDir))
                {
                    configBackupCount = Directory.GetFiles(configBackupDir, "*.json").Length;
                }

                // Check index status
                bool hasIndex = false;
                string indexPath = "";
                if (!string.IsNullOrWhiteSpace(activeProject))
                {
                    indexPath = Path.Combine(Path.GetDirectoryName(activeProject), ".tia-source-index", Path.GetFileName(activeProject), "catalog.json");
                    hasIndex = File.Exists(indexPath);
                }

                var status = new Dictionary<string, object>
                {
                    { "tool_name", "TIA Portal Source Bridge" },
                    { "tool_version", "v" + ProductVersion.Release },
                    { "server_process_id", Process.GetCurrentProcess().Id },
                    { "browser_clients", BrowserClientCount() },
                    { "tool_count", _dashboardToolCount },
                    { "portal_discovery", discoveryState },
                    { "dashboard_requests", new { pending=Volatile.Read(ref pendingHttp), capacity=64, rejected=Interlocked.Read(ref rejectedHttp) } },
                    { "uptime_seconds", (int)(DateTime.UtcNow - _startTime).TotalSeconds },
                    { "config_path", _configPath },
                    { "project_path", activeProject },
                    { "plc_name", currentPlc },
                    { "target_plc", targetPlc },
                    { "target_token", actionTargets.Sign(activeProject, targetPlc) },
                    { "plc_hardware", currentHw },
                    { "plc_order_number", currentOrder },
                    { "plc_station", currentStation },
                    { "plc_display", currentDisplay },
                    { "available_plcs", availablePlcs },
                    { "available_hmis", HmisFor(activeProject) },
                    { "source_directory", _config.SourceDirectory },
                    { "tia_portal_version", detectedVersion },
                    { "detected_version", detectedVersion },
                    { "version_source", versionReason },
                    { "tia_processes", tiaProcs },
                    { "backup_count", backupCount },
                    { "config_backup_count", configBackupCount },
                    { "has_index", hasIndex },
                    { "index_path", indexPath },
                    { "current_action", ActionRunner.Current },
                    { "active_project", activeProject },
                    { "active_project_name", Path.GetFileName(activeProject) },
                    { "active_project_is_running", openLiveProjects.Any(p => PathsEqual(p.ProjectPath, activeProject)) },
                    { "active_project_pid", openLiveProjects.Where(p => PathsEqual(p.ProjectPath, activeProject)).Select(p => p.ProcessId).FirstOrDefault() },
                    { "available_projects", availableProjects },
                    { "running_projects_count", openLiveProjects.Count }
                };

                SendJson(response, 200, status);
                return;
            }

            if (path.Equals("/api/plcs", StringComparison.OrdinalIgnoreCase))
            {
                var recent = RecentSettings.Load(rootDir);
                string activeProject = !string.IsNullOrWhiteSpace(recent.LastProjectPath) ? recent.LastProjectPath : _config.ProjectPath;
                bool force = string.Equals(GetQueryParam(request, "refresh"), "true", StringComparison.OrdinalIgnoreCase);

                if (force)
                {
                    lock (_plcLock) { _projectPlcsCache.Remove(activeProject); ScanRetryAfter.Remove(activeProject); }
                    TriggerPlcScanAsync(_configPath, activeProject);
                }

                var plcs = GetPlcsFast(rootDir, activeProject);
                SendJson(response, 200, new Dictionary<string, object>
                {
                    { "plcs", plcs },
                    { "hmis", HmisFor(activeProject) }
                });
                return;
            }

            if (path.Equals("/api/plc/select", StringComparison.OrdinalIgnoreCase) && method == "POST")
            {
                string body = ReadBody(request);
                var map = RequestJson().Deserialize<Dictionary<string, object>>(body);
                string newPlc = map != null && map.ContainsKey("plc_name") ? Convert.ToString(map["plc_name"]) : "";

                var recent = RecentSettings.Load(rootDir);
                string active = !string.IsNullOrWhiteSpace(recent.LastProjectPath) ? recent.LastProjectPath : _config.ProjectPath;
                string expected = Text(map,"project_path");
                if(!string.IsNullOrWhiteSpace(expected) && !PathsEqual(active,expected)) {
                    SendJson(response,409,new {error="工程已切换，请重新选择 PLC。"}); return;
                }
                var selected=ResolveDashboardPlc(GetPlcsFast(rootDir,active),newPlc);
                if (!string.IsNullOrWhiteSpace(newPlc) && selected!=null)
                {
                    newPlc=selected["fullName"];
                    recent.LastPlcName = newPlc;
                    recent.Save();
                    _config.PlcName = newPlc;
                    SendJson(response, 200, new Dictionary<string, object> { { "success", true }, { "plc_name", newPlc } });
                    return;
                }
                SendJson(response, 400, new Dictionary<string, object> { { "error", "无效的 PLC 名称。" } });
                return;
            }

            if (path.Equals("/api/projects", StringComparison.OrdinalIgnoreCase))
            {
                var projects = new List<Dictionary<string, object>>();
                var recent = RecentSettings.Load(rootDir);
                string activeProject = !string.IsNullOrWhiteSpace(recent.LastProjectPath) ? recent.LastProjectPath : _config.ProjectPath;

                if (!string.IsNullOrWhiteSpace(activeProject))
                {
                    projects.Add(new Dictionary<string, object>
                    {
                        { "path", activeProject },
                        { "name", Path.GetFileName(activeProject) },
                        { "is_recent", true },
                        { "is_active", true }
                    });
                }

                if (!string.IsNullOrWhiteSpace(_config.ProjectPath) && !string.Equals(_config.ProjectPath, activeProject, StringComparison.OrdinalIgnoreCase))
                {
                    projects.Add(new Dictionary<string, object>
                    {
                        { "path", _config.ProjectPath },
                        { "name", Path.GetFileName(_config.ProjectPath) },
                        { "is_recent", false },
                        { "is_active", false }
                    });
                }

                SendJson(response, 200, projects);
                return;
            }

            if (path.Equals("/api/project/refresh", StringComparison.OrdinalIgnoreCase))
            {
                lock (_portalLock) { _lastPortalScan = DateTime.MinValue; }
                lock (_plcLock) { _projectPlcsCache.Clear(); ProjectHmis.Clear(); }
                SendJson(response, 200, new Dictionary<string, object> { { "success", true }, { "message", "已刷新工程与博途状态缓存" } });
                return;
            }

            if ((path.Equals("/api/project/switch", StringComparison.OrdinalIgnoreCase) || path.Equals("/api/project/select", StringComparison.OrdinalIgnoreCase)) && method == "POST")
            {
                string body = ReadBody(request);
                var map = RequestJson().Deserialize<Dictionary<string, object>>(body);
                string newPath = map != null && map.ContainsKey("project_path") ? Convert.ToString(map["project_path"]) : "";

                if (string.IsNullOrWhiteSpace(newPath) || !File.Exists(newPath))
                {
                    SendJson(response, 400, new Dictionary<string, object> { { "error", "无效的工程文件路径。" } });
                    return;
                }

                var recent = RecentSettings.Load(rootDir);
                if (!PathsEqual(recent.LastProjectPath,newPath)) { recent.LastPlcName=""; _config.PlcName=""; }
                recent.LastProjectPath = Path.GetFullPath(newPath);
                _lastDetectedLiveProject = recent.LastProjectPath;
                recent.AddRecentProject(recent.LastProjectPath);
                recent.Save();
                _config.OverrideProject(newPath, true);


                SendJson(response, 200, new Dictionary<string, object>
                {
                    { "success", true },
                    { "project_path", recent.LastProjectPath },
                    { "project_name", Path.GetFileName(recent.LastProjectPath) },
                    { "source_directory", _config.SourceDirectory }
                });
                return;
            }

            if (path == "/api/backups" || path == "/api/diff")
            {
                response.Headers.Remove("Access-Control-Allow-Origin");
                response.Headers["Cache-Control"] = "no-store";
                if (!IsDashboardOrigin(request))
                { SendJson(response, 403, new { error = "仅允许本地看板访问" }); return; }
                if (request.HttpMethod != "GET") { SendJson(response, 405, new { error = "仅支持读取" }); return; }
                string project = GetQueryParam(request, "project_path"), plc = GetQueryParam(request, "plc_name");
                if (string.IsNullOrWhiteSpace(plc) || !File.Exists(project) || !actionTargets.Verify(project, plc, GetQueryParam(request, "target_token")))
                { SendJson(response, 409, new { error = "请刷新看板并选择有效的工程与 PLC。" }); return; }
                try {
                    string backupDir = Path.Combine(rootDir, "block-backups");
                    object result = path == "/api/backups" ? (object)SnapshotDiff.List(backupDir, project, plc) :
                        SnapshotDiff.Compare(backupDir, GetQueryParam(request, "backup"), project, plc, AppConfig.DetectProjectVersion(project));
                    // Validate before committing response headers; never send a truncated comparison.
                    if (Encoding.UTF8.GetByteCount(RequestJson().Serialize(result)) > 32 * 1024 * 1024) throw new InvalidOperationException("对比结果超过 32 MiB，请缩小对象。");
                    SendJson(response, 200, result);
                } catch (Exception ex) { SendJson(response, 409, new { error = "对比不可用：" + ex.Message }); }
                return;
            }

            if (path.Equals("/api/index/summary", StringComparison.OrdinalIgnoreCase))
            {
                var recent = RecentSettings.Load(rootDir);
                string activeProject = !string.IsNullOrWhiteSpace(recent.LastProjectPath) ? recent.LastProjectPath : _config.ProjectPath;
                if (string.IsNullOrWhiteSpace(activeProject))
                {
                    SendJson(response, 200, new Dictionary<string, object> { { "has_index", false } });
                    return;
                }

                string catalogPath = Path.Combine(Path.GetDirectoryName(activeProject), ".tia-source-index", Path.GetFileName(activeProject), "catalog.json");
                if (!File.Exists(catalogPath))
                {
                    SendJson(response, 200, new Dictionary<string, object>
                    {
                        { "has_index", false },
                        { "project_file", Path.GetFileName(activeProject) },
                        { "catalog_path", catalogPath }
                    });
                    return;
                }

                try
                {
                    SendJson(response, 200, ReadIndex(activeProject, store=>store.DashboardSummary()));
                }
                catch (Exception ex)
                {
                    SendJson(response, 500, new Dictionary<string, object> { { "error", "读取索引失败: " + ex.Message } });
                }
                return;
            }

            if (path.Equals("/api/index/search", StringComparison.OrdinalIgnoreCase))
            {
                string query = GetQueryParam(request, "q").Trim();
                string kindFilter = GetQueryParam(request, "kind").Trim();

                var recent = RecentSettings.Load(rootDir);
                string activeProject = !string.IsNullOrWhiteSpace(recent.LastProjectPath) ? recent.LastProjectPath : _config.ProjectPath;
                string catalogPath = Path.Combine(Path.GetDirectoryName(activeProject), ".tia-source-index", Path.GetFileName(activeProject), "catalog.json");

                if (!File.Exists(catalogPath))
                {
                    SendJson(response, 200, new List<object>());
                    return;
                }

                try
                {
                    var filtered=ReadIndex(activeProject,store=>store.DashboardSearch(query,kindFilter));
                    SendJson(response, 200, filtered);
                }
                catch (Exception ex)
                {
                    SendJson(response, 500, new Dictionary<string, object> { { "error", ex.Message } });
                }
                return;
            }

            if (path.Equals("/api/simulation/status", StringComparison.OrdinalIgnoreCase))
            {
                try
                {
                    var sim = new SimulationTools(rootDir);
                    object status = sim.Status();
                    SendJson(response, 200, status);
                }
                catch (Exception ex)
                {
                    SendJson(response, 200, new Dictionary<string, object>
                    {
                        { "available", false },
                        { "error", ex.Message }
                    });
                }
                return;
            }

            if (path.Equals("/api/logs", StringComparison.OrdinalIgnoreCase))
            {
                string mcpLogPath = Path.Combine(rootDir, "last-mcp-host.log");
                string errorLogPath = Path.Combine(rootDir, "last-error.log");
                string compileLogPath = Path.Combine(rootDir, "last-compile.log");

                var logs = new Dictionary<string, object>
                {
                    { "mcp_log", ReadTail(mcpLogPath, 100) },
                    { "error_log", ReadTail(errorLogPath, 100) },
                    { "compile_log", ReadTail(compileLogPath, 100) }
                };

                SendJson(response, 200, logs);
                return;
            }

            if (path.Equals("/api/tools", StringComparison.OrdinalIgnoreCase))
            {
                SendJson(response, 200, DashboardTools(_configPath));
                return;
            }

            if (path.Equals("/api/action/run", StringComparison.OrdinalIgnoreCase) && method == "POST")
            {
                if (shutdownRequested) { SendJson(response, 503, new { error = "看板正在退出，不能开始新任务。" }); return; }
                string body = ReadBody(request);
                var map = RequestJson().Deserialize<Dictionary<string, object>>(body);
                string action = map != null && map.ContainsKey("action") ? Convert.ToString(map["action"]) : "";

                if (!new[] { "trust", "build-index", "export", "import", "compile" }.Contains(action))
                { SendJson(response, 400, new { error = "不支持的操作。" }); return; }
                string activeProject = Text(map, "project_path"), plcName = Text(map, "plc_name");
                string indexScope = Text(map, "index_scope");
                if (string.IsNullOrEmpty(indexScope)) indexScope = "PLC";
                if (action == "build-index" && !ActionRunner.IsIndexScope(indexScope))
                { SendJson(response, 400, new { error = "索引范围必须是 PLC、HMI、硬件或全部。" }); return; }
                if (action != "trust" && (!File.Exists(activeProject) || (action != "build-index" && string.IsNullOrWhiteSpace(plcName)) || !actionTargets.Verify(activeProject, plcName, Text(map, "target_token"))))
                {
                    SendJson(response, 409, new { error = "工程或 PLC 目标信息无效，请刷新页面并重新选择目标。" }); return;
                }
                string busy; ActionProgress startedTask;
                bool started = ActionRunner.StartAction(action, _configPath, activeProject, plcName, out busy, out startedTask, indexScope, map.ContainsKey("force_rebuild") && object.Equals(map["force_rebuild"], true));
                if (started)
                {
                    SendJson(response, 200, new Dictionary<string, object>
                    {
                        { "success", true },
                        { "action", action },
                        { "message", "任务已启动。" },
                        { "task", ActionRunner.FindTask(startedTask.task_id) }
                    });
                }
                else
                {
                    SendJson(response, 409, new Dictionary<string, object>
                    {
                        { "success", false },
                        { "error", "已有其他任务在执行中，请等待其完成。" }
                    });
                }
                return;
            }

            if (path.Equals("/api/action/status", StringComparison.OrdinalIgnoreCase))
            {
                string taskId = GetQueryParam(request, "task_id");
                var task = string.IsNullOrEmpty(taskId) ? ActionRunner.Current : ActionRunner.FindTask(taskId);
                if (task == null) SendJson(response, 404, new { error = "任务不存在或已从最近 100 项记录中移除。" });
                else SendJson(response, 200, task);
                return;
            }

            SendJson(response, 404, new Dictionary<string, object> { { "error", "API 路径未找到: " + path } });
        }

        private static string ReadBody(HttpListenerRequest request)
        {
            using (var reader = new StreamReader(request.InputStream, Encoding.UTF8))
            {
                return reader.ReadToEnd();
            }
        }

        private static string ReadTail(string filePath, int lineCount)
        {
            if (!File.Exists(filePath)) return "";
            try
            {
                const int maxBytes = 128 * 1024;
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
                {
                    long length = stream.Length;
                    var bytes = new byte[(int)Math.Min(length, maxBytes)];
                    stream.Position = length - bytes.Length;
                    int count = 0, read;
                    while (count < bytes.Length && (read = stream.Read(bytes, count, bytes.Length-count)) > 0) count += read;
                    // The snapshot may start inside a multibyte character or a partial line.
                    int start = 0;
                    while (start < count && (bytes[start] & 0xc0) == 0x80) start++;
                    var lines = new Queue<string>(lineCount);
                    bool lostFirstLine=false;
                    using (var reader = new StringReader(Encoding.UTF8.GetString(bytes,start,count-start).TrimStart('\uFEFF')))
                    {
                        string line;
                        while ((line = reader.ReadLine()) != null)
                        {
                            if (lines.Count == lineCount) {lines.Dequeue();lostFirstLine=true;}
                            lines.Enqueue(line);
                        }
                    }
                    string text = string.Join("\n", lines);
                    return length > maxBytes && !lostFirstLine ? "[显示末尾 128 KiB]\n" + text : text;
                }
            }
            catch (Exception ex)
            {
                return "[读取失败: " + ex.Message + "]";
            }
        }

        private void SendJson(HttpListenerResponse response, int statusCode, object data)
        {
            response.StatusCode = statusCode;
            response.ContentType = "application/json; charset=utf-8";
            string text = RequestJson().Serialize(data);
            byte[] bytes = Encoding.UTF8.GetBytes(text);
            response.ContentLength64 = bytes.Length;
            response.OutputStream.Write(bytes, 0, bytes.Length);
            response.Close();
        }

        private static List<Dictionary<string, object>> GetToolCatalog()
        {
            return new List<Dictionary<string, object>>
            {
                new Dictionary<string, object> { { "name", "tia_build_project_index" }, { "category", "两阶段工程索引" }, { "safe", true }, { "description", "建立可随工程迁移的轻量离线索引与符号引用树" } },
                new Dictionary<string, object> { { "name", "tia_get_project_tree" }, { "category", "两阶段工程索引" }, { "safe", true }, { "description", "按组或类型查询工程目录树（秒级响应）" } },
                new Dictionary<string, object> { { "name", "tia_find_references" }, { "category", "两阶段工程索引" }, { "safe", true }, { "description", "查找符号被哪些程序块或变量显式引用" } },
                new Dictionary<string, object> { { "name", "tia_get_task_context" }, { "category", "两阶段工程索引" }, { "safe", true }, { "description", "按任务关键词一键提取相关程序块与变量上下文" } },

                new Dictionary<string, object> { { "name", "tia_read_source" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "读取单个 SCL/STL/DB/UDT 纯文本源码" } },
                new Dictionary<string, object> { { "name", "tia_read_sources_batch" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "批量读取多个程序块源码，大幅减少 AI 交互往返" } },
                new Dictionary<string, object> { { "name", "tia_import_source" }, { "category", "PLC 源码与块操作" }, { "safe", false }, { "description", "回导单个纯文本源码，自动备份原块并编译" } },
                new Dictionary<string, object> { { "name", "tia_import_sources_batch" }, { "category", "PLC 源码与块操作" }, { "safe", false }, { "description", "批量回导源码（UDT -> FC/FB -> DB 顺序）并统编译" } },
                new Dictionary<string, object> { { "name", "tia_read_block" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "读取单个程序块完整 SimaticML XML（含 LAD/FBD 网络）" } },
                new Dictionary<string, object> { { "name", "tia_import_block" }, { "category", "PLC 源码与块操作" }, { "safe", false }, { "description", "导入 SimaticML XML 块，支持 compile_mode 控制" } },
                new Dictionary<string, object> { { "name", "tia_restore_backup" }, { "category", "PLC 源码与块操作" }, { "safe", false }, { "description", "一键回滚历史 XML 备份，校验指纹与原组" } },
                new Dictionary<string, object> { { "name", "tia_delete_block" }, { "category", "PLC 源码与块操作" }, { "safe", false }, { "description", "安全删除块或 UDT（强制先行导出备份）" } },
                new Dictionary<string, object> { { "name", "tia_generate_lad" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "从零生成梯形图 LAD XML（带局部变量/触点/线圈/运算）" } },
                new Dictionary<string, object> { { "name", "tia_list_blocks" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "列出 PLC 所有程序块，支持按组、语言、名称过滤" } },
                new Dictionary<string, object> { { "name", "tia_list_types" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "列出 PLC 所有用户数据类型 (UDT)" } },
                new Dictionary<string, object> { { "name", "tia_list_tag_tables" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "列出所有变量表及表内变量/常量统计" } },
                new Dictionary<string, object> { { "name", "tia_read_tag_table" }, { "category", "PLC 源码与块操作" }, { "safe", true }, { "description", "读取变量表 SimaticML XML" } },
                new Dictionary<string, object> { { "name", "tia_import_tag_table" }, { "category", "PLC 源码与块操作" }, { "safe", false }, { "description", "导入变量表 XML 并备份原表" } },

                new Dictionary<string, object> { { "name", "tia_read_hmi_alarms" }, { "category", "经典 HMI 与报警" }, { "safe", true }, { "description", "批量读取经典 WinCC 离散量报警" } },
                new Dictionary<string, object> { { "name", "tia_write_hmi_alarms" }, { "category", "经典 HMI 与报警" }, { "safe", false }, { "description", "批量新增/更新经典 WinCC 离散量报警（UIA/Excel 补丁）" } },
                new Dictionary<string, object> { { "name", "tia_generate_hmi_configuration" }, { "category", "经典 HMI 与报警" }, { "safe", true }, { "description", "批量生成经典 HMI 画面与控件结构" } },
                new Dictionary<string, object> { { "name", "tia_compile_hmi" }, { "category", "经典 HMI 与报警" }, { "safe", true }, { "description", "编译经典 WinCC HMI 并返回诊断信息" } },

                new Dictionary<string, object> { { "name", "tia_update_graph" }, { "category", "GRAPH 顺控" }, { "safe", false }, { "description", "通用批量修改 GRAPH 顺序：步、转换、分支、连线" } },
                new Dictionary<string, object> { { "name", "tia_generate_graph" }, { "category", "GRAPH 顺控" }, { "safe", false }, { "description", "从零构建完整 GRAPH 顺控 FB" } },
                new Dictionary<string, object> { { "name", "tia_read_graph_model" }, { "category", "GRAPH 顺控" }, { "safe", true }, { "description", "读取现有 GRAPH 的结构化动作与转换条件模型" } },

                new Dictionary<string, object> { { "name", "tia_simulation_status" }, { "category", "PLCSIM Advanced 仿真" }, { "safe", true }, { "description", "获取本机 PLCSIM Advanced 实例与 Softbus 状态" } },
                new Dictionary<string, object> { { "name", "tia_simulation_create" }, { "category", "PLCSIM Advanced 仿真" }, { "safe", false }, { "description", "创建受管本机仿真实例" } },
                new Dictionary<string, object> { { "name", "tia_simulation_start" }, { "category", "PLCSIM Advanced 仿真" }, { "safe", false }, { "description", "启动仿真实例并切换到 RUN" } },
                new Dictionary<string, object> { { "name", "tia_simulation_stop" }, { "category", "PLCSIM Advanced 仿真" }, { "safe", false }, { "description", "停止仿真实例" } },
                new Dictionary<string, object> { { "name", "tia_simulation_read_symbol" }, { "category", "PLCSIM Advanced 仿真" }, { "safe", true }, { "description", "按符号名读取优化 DB 变量值" } },
                new Dictionary<string, object> { { "name", "tia_simulation_write_symbol" }, { "category", "PLCSIM Advanced 仿真" }, { "safe", false }, { "description", "按符号名写入仿真变量" } },
                new Dictionary<string, object> { { "name", "tia_simulation_auto_reset" }, { "category", "PLCSIM Advanced 仿真" }, { "safe", false }, { "description", "执行自动复位回归测试" } },

                new Dictionary<string, object> { { "name", "tia_read_hardware_configuration" }, { "category", "硬件与网络" }, { "safe", true }, { "description", "读取硬件机架、模块、子网及 IO 系统组态" } },
                new Dictionary<string, object> { { "name", "tia_apply_hardware_configuration" }, { "category", "硬件与网络" }, { "safe", false }, { "description", "执行硬件配置计划（插入模块/连线/地址设置）" } },
                new Dictionary<string, object> { { "name", "tia_compile_hardware_configuration" }, { "category", "硬件与网络" }, { "safe", true }, { "description", "编译硬件与网络组态" } },

                new Dictionary<string, object> { { "name", "tia_online_connect" }, { "category", "在线通道与监视" }, { "safe", true }, { "description", "建立只读 S7 TCP 在线连接" } },
                new Dictionary<string, object> { { "name", "tia_online_read_db" }, { "category", "在线通道与监视" }, { "safe", true }, { "description", "读取标准 DB 原始字节" } },
                new Dictionary<string, object> { { "name", "tia_online_diagnose_graph" }, { "category", "在线通道与监视" }, { "safe", true }, { "description", "在线诊断 GRAPH 活动工步与阻断转换条件" } },

                new Dictionary<string, object> { { "name", "tia_list_process_library" }, { "category", "工艺资料库" }, { "safe", true }, { "description", "检索本地标准工艺模板与参数化知识" } },
                new Dictionary<string, object> { { "name", "tia_render_process_template" }, { "category", "工艺资料库" }, { "safe", true }, { "description", "根据工艺参数渲染标准化程序源码" } }
            };
        }
    }
}
