using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using TiaPortalSourceBridge.Indexing;
using TiaPortalSourceBridge.Openness;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        [Flags] private enum Checkpoint { None=0, Plc=1, Hmi=2, Hardware=4 }
        private Checkpoint _pendingChecks;
        private readonly HashSet<string> _pendingObjects=new HashSet<string>();
        private readonly Stopwatch _sinceCheck=Stopwatch.StartNew();
        private bool _checkPaused;
        private DateTime _nextCheckPoll;
        private bool _warmPending;
        private bool _autoAllowed;
        private int _warmRemaining;
        private readonly Dictionary<string,DateTime> _retryAfter = new Dictionary<string,DateTime>();

        private void BeginMaintenance(Configuration.AppConfig config)
        {
            // A new connection should not require an explicit "build index" command.
            // The worker owns the STA. Never create another Openness session here.
            Index(config);
            _autoAllowed = config.TiaPortalVersion!="V21" || AllowPlcIndex();
            _pendingChecks |= Checkpoint.Plc;
        }
        private bool AllowPlcIndex()
        {
            try
            {
                PortalToolProfiles.RequireSnapshot(_configPath,"tia_read_block");
                PortalToolProfiles.RequireSnapshot(_configPath,"tia_get_task_context");
                return true;
            }
            catch (Exception) { return false; }
        }
        private void ResetMaintenance()
        {
            projectIndex=null;
            indexedProjectPath=null;
            _pendingChecks=Checkpoint.None;
            _pendingObjects.Clear();
            _sinceCheck.Restart();
            _checkPaused=false;
            _nextCheckPoll=DateTime.MinValue;
            _warmPending=false;
            _warmRemaining=0;
            _retryAfter.Clear();
        }

        // Only stdin is read in a separate thread. Openness and all project state
        // stay on the owning STA, including idle reads and shutdown.
        private sealed class ProjectInput : TextReader
        {
            private readonly BlockingCollection<string> input=new BlockingCollection<string>(1);
            private readonly Action<Func<bool>,long> tick;
            private Exception error;
            internal ProjectInput(TextReader reader,Action<Func<bool>,long> idle)
            {
                tick=idle;
                var pump=new Thread(new ThreadStart(delegate {
                    try { string line; while((line=reader.ReadLine())!=null)input.Add(line); }
                    catch(Exception ex){error=ex;}
                    finally{input.CompleteAdding();}
                })){IsBackground=true,Name="Project RPC input"};
                pump.Start();
            }
            public override string ReadLine()
            {
                var idle=Stopwatch.StartNew();
                while(!input.IsCompleted)
                {
                    string request;
                    if(input.TryTake(out request,250))return request;
                    if(!input.IsCompleted && input.Count==0)
                        tick(()=>input.Count!=0 || input.IsAddingCompleted,idle.ElapsedMilliseconds);
                }
                if(error!=null)throw new IOException("无法继续读取工程请求。",error);
                return null;
            }
        }
        private int RunProjectInput(TextReader input,TextWriter output)
        { return Run(new ProjectInput(input,IdleTick),output); }

        private void ScheduleIndexCheck(ProjectIndexStore store, Checkpoint scope,IEnumerable<string> ids)
        {
            _pendingChecks|=scope;
            _pendingObjects.UnionWith(ids);
            MaintenanceStatus(store,"pending","已合并本工程的待核对对象。");
        }

        private void MaintenanceStatus(ProjectIndexStore store,string state,string message,
            Checkpoint scope=Checkpoint.None,double elapsed=-1)
        {
            try
            {
                IndexCheckStatus last;
                try { last=store.ReadCheckStatus(); }
                catch (Exception) { last=new IndexCheckStatus(); }
                last.state=state;last.message=message;
                last.scope=(scope==Checkpoint.None?_pendingChecks:scope).ToString();
                last.pending=Math.Max(_pendingObjects.Count,_warmRemaining);
                if(elapsed>=0){last.last_ms=Math.Round(elapsed,1);last.last_utc=DateTime.UtcNow.ToString("o");}
                store.SaveCheckStatus(last);
            }
            catch(Exception ex){Console.Error.WriteLine("[索引核对状态] "+ex.Message);}
        }

        internal static bool NeedsCheck(IndexMaintenanceSettings settings,long idleMs,long sinceMs,bool pending)
        {
            return settings.enabled && idleMs>=1000L*settings.idle_seconds &&
                (pending || sinceMs>=1000L*settings.catalog_seconds && idleMs>=1000L*settings.catalog_seconds);
        }

        private void IdleTick(Func<bool> waiting,long idleMs)
        {
            var store=projectIndex;
            if(!_autoAllowed || _session==null || store==null || idleMs<1000 || waiting() ||
                !string.Equals(indexedProjectPath,_sessionPath,StringComparison.OrdinalIgnoreCase) ||
                DateTime.UtcNow<_nextCheckPoll)return;
            _nextCheckPoll=DateTime.UtcNow.AddSeconds(1);
            try
            {
                var settings=store.ReadSettings();
                if(!settings.enabled)
                {
                    if(!_checkPaused) MaintenanceStatus(store,"paused","自动核查已暂停。");
                    _checkPaused=true;
                    return;
                }
                if(_checkPaused){_checkPaused=false;_pendingChecks|=Checkpoint.Plc;}
                bool scan = NeedsCheck(settings,idleMs,_sinceCheck.ElapsedMilliseconds,_pendingChecks!=Checkpoint.None);
                if(!scan && !(_warmPending && idleMs>=1000L*settings.idle_seconds))return;
                var activity=ProjectOperationGuard.Inspect(_sessionPath);
                if(waiting() || activity.Busy || activity.Unresolved || activity.Unavailable)return;
                Action checkpoint=()=>{if(waiting())throw new OperationCanceledException();};
                var scope=_pendingChecks==Checkpoint.None?Checkpoint.Plc:_pendingChecks;
                using(var guard=ProjectOperationGuard.Enter(_sessionPath,"index_idle_check","",false))
                {
                    bool failed=true;
                    try
                    {
                        if(!_session.IsAlive() || !string.Equals(Path.GetFullPath(_session.GetProjectPath()),Path.GetFullPath(_sessionPath),StringComparison.OrdinalIgnoreCase))
                            throw new IOException("工程已关闭或切换，自动核查等待重新连接。");
                        var watch=Stopwatch.StartNew();
                        var offline = new HashSet<string>(_session.GetPlcDisplayNames().Where(n =>
                            PlcAccess.State(_session, _session.SelectPlc(n)) == "Offline"));
                        if(offline.Count==0 && scope==Checkpoint.Plc)
                        {
                            // Do not retry export, compile, or disconnect an engineer's monitoring session.
                            _nextCheckPoll=DateTime.UtcNow.AddSeconds(5);
                            MaintenanceStatus(store,"paused","未确认有离线 PLC，保留已有快照。",scope);
                            failed=false;
                            return;
                        }
                        if(scan || !store.Exists)
                        {
                            CheckCatalog(store,scope,checkpoint,offline);
                            _pendingChecks&=~scope;
                            _warmPending=true;
                            _sinceCheck.Restart();
                        }
                        checkpoint();
                        string message=WarmSources(store,offline,checkpoint);
                        MaintenanceStatus(store,_warmPending?"pending":"complete",message,scope,watch.Elapsed.TotalMilliseconds);
                        failed=false;
                    }
                    finally{guard.Complete(failed);}
                }
            }
            catch(OperationCanceledException)
            {
                MaintenanceStatus(store,"pending","已让出工程连接，空闲时继续核对。");
            }
            catch(Exception ex)
            {
                _nextCheckPoll=DateTime.UtcNow.AddSeconds(30);
                MaintenanceStatus(store,"failed",RootMessage(ex));
            }
        }

        private void CheckCatalog(ProjectIndexStore store, Checkpoint scope, Action checkpoint,HashSet<string> offline)
        {
            var live=new LiveIndexSource(_session);
            bool plc=(scope&Checkpoint.Plc)!=0 || !store.Exists,hmi=(scope&Checkpoint.Hmi)!=0 || !store.Exists,hardware=(scope&Checkpoint.Hardware)!=0;
            Func<IndexEntry,bool> included=e=>plc && offline.Contains(e.owner) && e.kind.StartsWith("plc.",StringComparison.Ordinal) ||
                hmi && e.kind.StartsWith("hmi.",StringComparison.Ordinal) || hardware && e.kind=="hardware";
            var warnings=new List<string>();
            store.BuildCatalog(w=>{
                var rows=live.CatalogPart(plc,hmi,hardware,w,checkpoint,offline.Contains);
                warnings.AddRange(w.Where(x=>x.StartsWith("Hardware catalog:") || x.StartsWith("HMI catalog ")));
                return rows;
            },false,true,hardware,"",included);
            if(warnings.Count>0)throw new IOException(string.Join(" / ",warnings));
            // Keep the original bounded refresh for already cached HMI objects.
            if(hmi)
            {
                var previous=store.Load().objects.Where(e=>e.kind.StartsWith("hmi.",StringComparison.Ordinal) &&
                    !string.IsNullOrEmpty(e.content_hash) && (e.state=="stale" || e.state=="unverified")).Take(4);
                store.Hydrate(previous,e=>{checkpoint();return live.Read(e);},4,true,500);
            }
        }

        internal static IndexEntry[] WarmCandidates(ProjectIndexStore store, HashSet<string> offline,
            HashSet<string> changed, IDictionary<string,DateTime> retryAfter, DateTime now)
        {
            var catalog=store.Load();
            return catalog.objects.Where(e=>{
                if (!offline.Contains(e.owner) || (e.kind!="plc.block" && e.kind!="plc.type" && e.kind!="plc.tags")) return false;
                DateTime until;
                if(retryAfter.TryGetValue(e.id,out until) && now<until)return false;
                if(e.state=="catalog_only" || e.state=="stale" || e.state=="error" || string.IsNullOrEmpty(e.content_hash))return true;
                if(e.state=="unverified" && (changed.Contains(e.id) || string.CompareOrdinal(e.indexed_utc, now.AddMinutes(-10).ToString("o"))<0))return true;
                return !store.HasSourceFiles(e);
            }).OrderByDescending(e=>changed.Contains(e.id)).ThenByDescending(e=>e.state=="stale")
              .ThenBy(e=>e.kind=="plc.block"?0:1).ThenBy(e=>e.indexed_utc).ToArray();
        }

        private string WarmSources(ProjectIndexStore store,HashSet<string> offline,Action checkpoint)
        {
            var entries=WarmCandidates(store,offline,_pendingObjects,_retryAfter,DateTime.UtcNow);
            var live=new LiveIndexSource(_session);
            int attempted=0,updated=0,failed=0;
            if(entries.Length>0)
            {
                var result=IndexJson.Map(store.Hydrate(entries,e=>{
                    checkpoint();
                    if(PlcAccess.State(_session,_session.SelectPlc(e.owner))!="Offline")throw new OnlineExportBlocked();
                    attempted++;
                    _pendingObjects.Remove(e.id);
                    try {
                        var xml=live.Read(e);
                        _retryAfter.Remove(e.id);
                        return xml;
                    }
                    catch(OperationCanceledException){throw;}
                    catch(Exception) { _retryAfter[e.id]=DateTime.UtcNow.AddMinutes(5); throw; }
                },8,true,600));
                updated=Convert.ToInt32(result["updated"]);
                failed=Convert.ToInt32(result["failed"]);
                foreach(var row in entries.Take(attempted))
                    if(row.state=="error")_retryAfter[row.id]=DateTime.UtcNow.AddMinutes(5);
            }
            _warmRemaining=Math.Max(0,entries.Length-attempted);
            _warmPending=_warmRemaining>0 && attempted>0;
            if(!_warmPending)_pendingObjects.Clear();
            return "本轮已缓存 "+updated+" 个对象，失败 "+failed+" 个，待补齐 "+_warmRemaining+" 个。仅处理离线 PLC。";
        }
    }
}
