using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using TiaPortalSourceBridge.Configuration;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class ProjectRouter : IDisposable
    {
        private IProjectWorker discoveryWorker;
        private readonly DiscoveryBackoff discoveryRetry = new DiscoveryBackoff();
        internal ProjectRouter(Func<string, IProjectWorker> factory, Func<string> defaultVersion) { this.factory = factory; this.defaultVersion = defaultVersion; }
        internal static string Normalize(string path)
        {
            PortalRoute.RequireMatch(PortalRoute.FromProject(path), "V21");
            var config = new AppConfig(); config.OverrideProject(path, false); return config.ProjectPath;
        }
        internal string GenerationVersion(string projectPath)
        {
            string path = string.IsNullOrWhiteSpace(projectPath) ? SingleProject() ?? initialProject : Normalize(projectPath);
            if (path == null) { PortalRoute.RequireMatch(PortalRoute.Exact(defaultVersion()), "V21"); return "V21"; }
            var config = new AppConfig(); config.OverrideProject(path, false); return config.TiaPortalVersion;
        }
        private Dictionary<string, object> Discover(Dictionary<string, object> arguments, bool direct = false)
        {
            string version = Text(arguments, "portal_version");
            if (string.IsNullOrWhiteSpace(version)) version = defaultVersion();
            if ((discoveryWorker!=null && discoveryWorker.IsBusy) || workers.Values.OfType<ProjectWorker>().Any(w=>w.Discovering))
                throw new InvalidOperationException("V21 发现请求仍在执行，未重复提交。");
            return discoveryRetry.Run(version,direct,()=>DiscoverVersion(version));
        }
        private Dictionary<string,object> DiscoverVersion(string version)
        {
            var existing = workers.Values.FirstOrDefault(w => w.IsAlive && !w.IsBusy && !(w is ProjectWorker && ((ProjectWorker)w).AwaitingLateResult) && Text(w.Describe(), "worker_state") == "ready");
            if (existing != null && string.Equals(version, defaultVersion(), StringComparison.OrdinalIgnoreCase))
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
            if (discoveryWorker!=null && (!discoveryWorker.IsAlive || Text(discoveryWorker.Describe(),"worker_state")=="faulted")) {
                discoveryWorker.Dispose(); discoveryWorker=null;
            }
            if (discoveryWorker==null) discoveryWorker=factory("discovery:"+version);
            return discoveryWorker.Call("tia_list_open_projects",new Dictionary<string,object>{{"portal_version",version}});
        }
        public void Dispose() { discoveryRetry.Clear(); if(discoveryWorker!=null){discoveryWorker.Dispose();discoveryWorker=null;} foreach (var worker in workers.Values) worker.Dispose(); workers.Clear(); }
    }
}
