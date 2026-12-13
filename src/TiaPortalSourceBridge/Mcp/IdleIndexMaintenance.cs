using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using TiaPortalSourceBridge.Indexing;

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
        private int _lastHydrate;
        private void ResetMaintenance()
        {
            projectIndex=null;
            indexedProjectPath=null;
            _pendingChecks=Checkpoint.None;
            _pendingObjects.Clear();
            _sinceCheck.Restart();
            _checkPaused=false;
            _nextCheckPoll=DateTime.MinValue;
            _lastHydrate=0;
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
                last.pending=_pendingObjects.Count;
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
            if(_session==null || store==null || idleMs<1000 || waiting() ||
                !string.Equals(indexedProjectPath,_sessionPath,StringComparison.OrdinalIgnoreCase) ||
                DateTime.UtcNow<_nextCheckPoll || !store.Exists)return;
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
                if(!NeedsCheck(settings,idleMs,_sinceCheck.ElapsedMilliseconds,_pendingChecks!=Checkpoint.None))return;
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
                        MaintenanceStatus(store,"running","正在核对活动工程的目录。",scope);
                        CheckCatalog(store,scope,checkpoint);
                        failed=false;
                        _pendingChecks&=~scope;
                        _sinceCheck.Restart();
                        MaintenanceStatus(store,"complete","目录已核对，已更新 "+_lastHydrate+" 个缓存。其余待验证内容按需读取。",scope,watch.Elapsed.TotalMilliseconds);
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

        private void CheckCatalog(ProjectIndexStore store, Checkpoint scope, Action checkpoint)
        {
            var live=new LiveIndexSource(_session);
            bool plc=(scope&Checkpoint.Plc)!=0,hmi=(scope&Checkpoint.Hmi)!=0,hardware=(scope&Checkpoint.Hardware)!=0;
            Func<IndexEntry,bool> included=e=>plc && e.kind.StartsWith("plc.",StringComparison.Ordinal) ||
                hmi && e.kind.StartsWith("hmi.",StringComparison.Ordinal) || hardware && e.kind=="hardware";
            var warnings=new List<string>();
            store.BuildCatalog(w=>{
                var rows=live.CatalogPart(plc,hmi,hardware,w,checkpoint);
                warnings.AddRange(w.Where(x=>x.StartsWith("Hardware catalog:") || x.StartsWith("HMI catalog ")));
                return rows;
            },false,true,hardware,"",included);
            if(warnings.Count>0)throw new IOException(string.Join(" / ",warnings));
            // Never export previously uncached objects just because a catalog exists.
            // Limit opportunistic work and leave the other stale items for live reads.
            var rowsToRead=store.Load().objects.Where(e=>included(e) && !string.IsNullOrEmpty(e.content_hash)
                && (e.state=="stale" || e.state=="unverified") && e.kind!="hardware")
                .OrderByDescending(e=>_pendingObjects.Contains(e.id)).ThenBy(e=>e.indexed_utc).Take(4).ToArray();
            _lastHydrate=0;
            foreach(var entry in rowsToRead)
            {
                checkpoint();
                var result=IndexJson.Map(store.Hydrate(new[]{entry},live.Read,1,true,500));
                _lastHydrate+=Convert.ToInt32(result["updated"]);
                if(Convert.ToInt32(result["failed"])>0)throw new IOException("无法重新读取 "+entry.name+"，已标记为待核查。");
            }
            _pendingObjects.Clear();
        }
    }
}
