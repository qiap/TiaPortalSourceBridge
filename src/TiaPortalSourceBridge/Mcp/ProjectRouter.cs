using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Text.RegularExpressions;
using System.Linq;
using TiaPortalSourceBridge.Configuration;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class ProjectRouter : IDisposable
    {
        private readonly Dictionary<string, IProjectWorker> discoveryWorkers = new Dictionary<string, IProjectWorker>(StringComparer.OrdinalIgnoreCase);
        internal bool HasPendingRequests { get { return workers.Values.Concat(discoveryWorkers.Values).Any(worker => worker.IsBusy); } }
        private readonly DiscoveryBackoff discoveryRetry = new DiscoveryBackoff();
        private readonly Func<IEnumerable<string>> runningVersions;
        internal ProjectRouter(Func<string, IProjectWorker> factory, Func<string> defaultVersion, Func<IEnumerable<string>> runningVersions = null)
        {
            this.factory = factory;
            this.defaultVersion = defaultVersion;
            this.runningVersions = runningVersions ?? RunningVersions;
        }

        private static IEnumerable<string> RunningVersions()
        {
            var versions = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var process in Process.GetProcessesByName("Siemens.Automation.Portal"))
            {
                using (process)
                {
                    try
                    {
                        var module = process.MainModule;
                        if (module == null) { versions.Add(""); continue; }
                        var folder = Regex.Match(module.FileName, @"[\\/]Portal\s+V(\d+)[\\/]", RegexOptions.IgnoreCase);
                        string major = folder.Success ? folder.Groups[1].Value : module.FileVersionInfo.ProductMajorPart.ToString();
                        versions.Add(PortalVersions.Normalize(major) ?? "");
                    }
                    catch (InvalidOperationException) { /* The process exited during enumeration. */ }
                    catch (System.ComponentModel.Win32Exception) { versions.Add(""); }
                    catch (ArgumentException) { versions.Add(""); }
                }
            }
            return versions;
        }
        internal static string Normalize(string path)
        {
            PortalRoute.FromProject(path);
            var config = new AppConfig(); config.OverrideProject(path, false); return config.ProjectPath;
        }
        internal string GenerationVersion(string projectPath)
        {
            string path = string.IsNullOrWhiteSpace(projectPath) ? SingleProject() ?? initialProject : Normalize(projectPath);
            return path == null ? PortalRoute.Exact(defaultVersion()) : PortalRoute.FromProject(path);
        }
        private Dictionary<string, object> Discover(Dictionary<string, object> arguments, bool direct = false)
        {
            string version = Text(arguments, "portal_version");
            if (string.IsNullOrWhiteSpace(version))
            {
                var rows = new List<object>();
                var errors = new List<string>();
                var observed = runningVersions().ToList();
                if (observed.Any(string.IsNullOrEmpty))
                    errors.Add("存在无法确认版本的博途进程；请指定 portal_version 查询。");
                var candidates = observed.Where(v => !string.IsNullOrEmpty(v)).Concat(workers.Keys.Select(PortalRoute.FromProject))
                    .Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(v => v).ToArray();
                foreach (var idleVersion in discoveryWorkers.Keys.Except(candidates, StringComparer.OrdinalIgnoreCase).ToList())
                {
                    var idle = discoveryWorkers[idleVersion];
                    if (idle.IsBusy) continue;
                    idle.Dispose();
                    discoveryWorkers.Remove(idleVersion);
                }
                foreach (string candidate in candidates)
                {
                    try
                    {
                        var reply = Discover(new Dictionary<string, object> { { "portal_version", candidate } },direct);
                        object processes;
                        if (!Error(reply) && Data(reply).TryGetValue("processes", out processes))
                            rows.AddRange(processes as object[] ?? new object[0]);
                        else errors.Add(candidate + ": discovery failed");
                    }
                    catch (Exception ex) { errors.Add(candidate + ": " + ex.Message); }
                }
                return Result("已检查各版本的打开工程；多个工程时请明确 project_path。", new Dictionary<string, object> { { "processes", rows.ToArray() }, { "discovery_errors", errors.ToArray() }, { "versions_checked", candidates } });
            }
            version = PortalRoute.Exact(version);
            IProjectWorker probe;
            if ((discoveryWorkers.TryGetValue(version,out probe) && probe.IsBusy) ||
                workers.Where(pair => PortalRoute.FromProject(pair.Key)==version).Select(pair => pair.Value).OfType<ProjectWorker>().Any(w=>w.Discovering))
                throw new InvalidOperationException(version + " 发现请求仍在执行，未重复提交。");
            return discoveryRetry.Run(version,direct,()=>DiscoverVersion(version));
        }
        private Dictionary<string,object> DiscoverVersion(string version)
        {
            var existing = workers.Where(pair => string.Equals(AppConfig.DetectProjectVersion(pair.Key), version, StringComparison.OrdinalIgnoreCase))
                .Select(pair => pair.Value).FirstOrDefault(w => w.IsAlive && !w.IsBusy && !(w is ProjectWorker && ((ProjectWorker)w).AwaitingLateResult) && Text(w.Describe(), "worker_state") == "ready");
            if (existing != null)
            {
                try
                {
                    return existing.Call("tia_list_open_projects", new Dictionary<string, object> { { "portal_version", version } });
                }
                catch (TimeoutException) { throw; } // The original discovery is still active.
                catch
                {
                    // Fallback to isolated discovery worker if existing worker fails
                }
            }
            IProjectWorker worker;
            if (discoveryWorkers.TryGetValue(version,out worker) &&
                (!worker.IsAlive || Text(worker.Describe(),"worker_state")=="faulted")) {
                worker.Dispose(); discoveryWorkers.Remove(version); worker=null;
            }
            if (worker==null) { worker=factory("discovery:"+version); discoveryWorkers[version]=worker; }
            return worker.Call("tia_list_open_projects",new Dictionary<string,object>{{"portal_version",version}});
        }
        internal bool NeedsLocalReconciliation { get { return workers.Values.OfType<ProjectWorker>().Any(w => w.AwaitingLateResult); } }
        internal void ReleaseForSharedHost()
        {
            if (workers.Count != 0 || discoveryWorkers.Count != 0) Dispose();
        }
        public void Dispose() { foreach (var worker in workers.Values) worker.Dispose(); workers.Clear(); foreach(var worker in discoveryWorkers.Values) worker.Dispose(); discoveryWorkers.Clear(); discoveryRetry.Clear(); }
    }
}
