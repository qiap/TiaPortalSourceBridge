using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using TiaPortalSourceBridge.Configuration;
using TiaPortalSourceBridge.Indexing;

namespace TiaPortalSourceBridge.Web
{
    internal sealed partial class WebServer
    {
        private sealed class IoJob
        {
            public string id, project, plc, state = "reading", message = "准备读取", error = "";
            public IoSnapshot result, preview;
            public bool publishPoints;
            public bool cached;
            public Action<string> report;
        }
        private readonly object ioGate = new object();
        private readonly Dictionary<string, IoJob> ioJobs = new Dictionary<string, IoJob>();
        private void IoProgress(IoJob job, string message) { lock (ioGate) job.message = message; if (job.report != null) job.report(message); }
        private void PublishIoPoints(IoJob job, IoSnapshot working)
        {
            working.points_read_utc = DateTime.UtcNow.ToString("o");
            if (!job.publishPoints) return;
            // Later mapping and cross-reference passes mutate the working rows.
            var preview = new IoSnapshot { project_path = working.project_path, plc_name = working.plc_name,
                read_started_utc = working.read_started_utc, points_read_utc = working.points_read_utc,
                tables_read = working.tables_read, tables_total = working.tables_total, warnings = working.warnings.ToList(),
                rows = working.rows.OrderBy(r => r.area).ThenBy(IoTable.SortAddress).ThenBy(r => r.name).Select(r => r.CopyPoint()).ToList() };
            lock (ioGate) job.preview = preview;
            IoProgress(job, "点位已读取，正在整理程序引用与映射");
        }
        private void ReadIo(IoJob job)
        {
            try {
                var result = new IoSnapshot { project_path = job.project, plc_name = job.plc, read_started_utc = DateTime.UtcNow.ToString("o") };
                Func<Dictionary<string, object>> args = () => new Dictionary<string, object> { { "project_path", job.project }, { "plc_name", job.plc }, { "response_mode", "compact" } };
                var projectVersion = AppConfig.DetectProjectVersion(job.project);
                var store = new ProjectIndexStore(job.project, projectVersion);
                if (job.cached) {
                    if (!store.Exists) throw new InvalidOperationException("尚无本地源码，请先从博途重新读取。");
                    var cachedTables = store.Select("plc.tags",job.plc,"","").Where(e => string.Equals(e.owner,job.plc,StringComparison.OrdinalIgnoreCase)).ToArray();
                    result.tables_total = cachedTables.Length;
                    foreach (var table in cachedTables) {
                        try {
                            string tableXml = store.IoSource(table);
                            result.rows.AddRange(IoTable.Parse(tableXml,table.name,table.group,table.unit_name));
                            if (PortalVersions.IsClassic(projectVersion)) result.nativeTableSignatures.Add((table.unit_name ?? "") + "\n" + (table.group ?? "") + "\n" + table.name, Mcp.TagTableXml.Signature(tableXml));
                            result.tables_read++;
                        } catch (Exception ex) { result.warnings.Add(table.name + "：" + ex.Message); }
                    }
                    if (result.tables_read == 0) throw new InvalidOperationException("尚无可读的变量表源码，请先从博途重新读取。");
                    PublishIoPoints(job, result);
                    var blocks = store.IoBlocks(job.plc);
                    result.cylinderBlocks = blocks;
                    IoMapping.Expand(result,blocks,store.IoSource);
                    IoDeclarations.Add(result,blocks,store.IoSource);
                    IoTable.AttachIndex(result,IndexJson.Map(store.IoReferenceSnapshot(job.plc)));
                    var times = cachedTables.Concat(blocks).Select(e => e.indexed_utc).Where(t => !string.IsNullOrEmpty(t)).OrderBy(t => t).ToArray();
                    result.reference_coverage = "本地源码快照；源码时间 UTC " + times.FirstOrDefault() + " 至 " + times.LastOrDefault() + "。 " + result.reference_coverage;
                } else {
                    var tables = IoTable.Maps(ReadDashboard(_configPath, "tia_list_tag_tables", args()), "tag_tables").ToArray();
                    result.tables_total = tables.Length;
                    foreach (var table in tables) {
                        string name = Text(table, "name"), group = Text(table, "group_path"), unit = Text(table, "unit_name");
                        IoProgress(job, "变量表 " + (result.tables_read + 1) + "/" + tables.Length + "：" + name);
                        try {
                            var a = args(); a["table_name"] = name; a["group_path"] = group.Length == 0 ? "/" : group; a["unit_name"] = unit;
                            string tableXml = Text(ReadDashboard(_configPath, "tia_read_tag_table", a), "xml");
                            result.rows.AddRange(IoTable.Parse(tableXml, name, group, unit));
                            if (PortalVersions.IsClassic(projectVersion)) result.nativeTableSignatures.Add(unit + "\n" + group + "\n" + name, Mcp.TagTableXml.Signature(tableXml));
                            result.tables_read++;
                        } catch (Exception ex) { result.warnings.Add("变量表 " + unit + "/" + group + "/" + name + " 读取失败：" + ex.Message); }
                    }
                    PublishIoPoints(job, result);
                    bool native = projectVersion == "V21";
                    if (native) {
                        result.reference_source = "V21 官方交叉引用";
                        result.reference_coverage = "逐个变量表读取官方引用；仅在同一变量表和软件单元内关联精确符号或地址。无匹配结果不证明未使用。";
                        foreach (var table in tables) {
                            string unit = Text(table, "unit_name"), name = Text(table, "name"), group = Text(table, "group_path");
                            IoProgress(job, "读取 V21 官方交叉引用：" + unit + "/" + group + "/" + name);
                            try {
                                var a = args(); a["scope_kind"] = "tag_table"; a["target_name"] = name; a["group_path"] = group.Length == 0 ? "/" : group;
                                a["unit_name"] = unit; a["max_results"] = 2000;
                                IoTable.AttachNative(result, ReadDashboard(_configPath, "tia_query_cross_references", a), unit, name, group);
                            } catch (Exception ex) { result.warnings.Add("官方交叉引用 " + unit + "/" + group + "/" + name + " 读取失败：" + ex.Message); }
                        }
                    }
                    if (!native) result.reference_source = "索引显式引用";
                    if (!native) result.reference_coverage = "尚未完成引用读取；零条证据不等于未使用。";
                    try {
                        IoProgress(job, "重新扫描工程目录，准备更新 PLC 引用");
                        var a = args(); a["detail_level"] = "catalog"; a["refresh_catalog"] = true; a["include_hardware"] = false;
                        ReadDashboard(_configPath, "tia_build_project_index", a);

                        store.RefreshIoContent(job.plc);
                        int batches = 0;
                        while (true) {
                            IoProgress(job, "重新读取 PLC 程序块引用，第 " + (++batches) + " 批（只读，不编译或保存）");
                            a = args(); a["detail_level"] = "content"; a["kind_filter"] = "plc.block"; a["owner_filter"] = job.plc;
                            a["max_objects"] = 100; a["time_budget_ms"] = 15000;
                            var batch = ReadDashboard(_configPath, "tia_build_project_index", a);
                            if (Text(batch, "stop_reason") == "completed") break;
                            if (batches >= 1000 || Text(batch, "updated") == "0" && Text(batch, "failed") == "0") {
                                result.warnings.Add("引用读取未全部完成：批次无进展或达到读取上限。"); break;
                            }
                        }
                        var blocks = store.IoBlocks(job.plc);
                        result.cylinderBlocks = blocks;
                        IoMapping.Expand(result,blocks,store.IoSource);
                        IoDeclarations.Add(result,blocks,store.IoSource);
                        if (!native) IoTable.AttachIndex(result, IndexJson.Map(store.IoReferenceSnapshot(job.plc)));
                    } catch (Exception ex) { result.warnings.Add("引用读取失败：" + ex.Message); }
                }
                var programCoverage = store.IoProgramCoverage(job.plc);
                result.cylinderProgramsTotal = programCoverage[0]; result.cylinderProgramsRead = programCoverage[1];
                result.rows = result.rows.OrderBy(r => r.area).ThenBy(IoTable.SortAddress).ThenBy(r => r.name).ToList();
                result.read_completed_utc = DateTime.UtcNow.ToString("o");
                lock (ioGate) { job.result = result; job.preview = null; job.state = "completed"; job.message = result.warnings.Count == 0 ? "读取完成" : "读取完成，存在不完整项，请查看说明"; }
            } catch (Exception ex) {
                lock (ioGate) { job.preview = null; job.result = null; job.state = "failed"; job.error = ex.Message; job.message = "读取失败"; }
                throw;
            }
        }
        private static IEnumerable<string> ProjectGroups(IoRow row)
        {
            if (row.origin != null && row.mapping_fc == null) return new[] { row.group ?? "" };
            if (row.mapping_fc != null) return new[] { row.mapping_group ?? "" };
            return row.references.Select(r => r.group).Concat(new[] { row.group }).Where(g => !string.IsNullOrEmpty(g));
        }
        private static IEnumerable<string> Parents(string path)
        {
            while (!string.IsNullOrEmpty(path)) { yield return path; int split = path.LastIndexOf('/'); path = split < 0 ? "" : path.Substring(0,split); }
        }
        private void HandleIndexCheck(HttpListenerContext context)
        {
            var req=context.Request;var res=context.Response;
            res.Headers["Cache-Control"]="no-store";
            bool write=req.HttpMethod=="POST";
            if(!write && req.HttpMethod!="GET"){SendJson(res,405,new{error="请使用 GET 或 POST。"});return;}
            try {
                Dictionary<string,object> args=null;
                if(write) {
                    if(req.ContentLength64<0 || req.ContentLength64>8192){SendJson(res,413,new{error="设置内容过长。"});return;}
                    if(!(req.ContentType??"").StartsWith("application/json",StringComparison.OrdinalIgnoreCase))
                        throw new ArgumentException("请提交 JSON 格式的索引设置。");
                    args=RequestJson().Deserialize<Dictionary<string,object>>(ReadBody(req));
                    if(args==null)throw new ArgumentException("缺少索引设置。");
                }
                Func<string,string> value=key=>write?Text(args,key):GetQueryParam(req,key);
                string project=value("project_path"),plc=value("plc_name");
                if(!File.Exists(project) || !actionTargets.Verify(project,plc,value("target_token")))
                    throw new InvalidOperationException("工程目标无效，请刷新后重试。");
                var store=new ProjectIndexStore(project,PortalVersions.FromProjectPath(project));
                if(write)store.SaveSettings(IndexMaintenanceSettings.Parse(args));
                string warning="";
                IndexMaintenanceSettings settings;
                try {settings=store.ReadSettings();}
                catch(Exception ex) {
                    if(write)throw;
                    settings=new IndexMaintenanceSettings{enabled=false};
                    warning="索引设置读取失败，已显示停用的默认值。"+ex.Message;
                }
                IndexCheckStatus status;
                try {status=store.ReadCheckStatus();}
                catch(Exception ex){status=new IndexCheckStatus {state="failed",pending=-1,message="核查记录读取失败。"+ex.Message};}
                SendJson(res,200,new{settings,status,warning});
            } catch(Exception ex){SendJson(res,ex is ArgumentException?400:409,new{error=ex.Message});}
        }
        private bool HandleIo(HttpListenerContext context, string path)
        {
            if (!path.StartsWith("/api/io/", StringComparison.Ordinal)) return false;
            var request = context.Request; var response = context.Response;
            // New endpoints are local same-origin only; no arbitrary file paths are accepted.
            response.Headers.Remove("Access-Control-Allow-Origin");
            if (!IsDashboardOrigin(request)) {
                SendJson(response, 403, new { error = "仅允许本地看板访问" }); return true;
            }
            if(path=="/api/io/index-check"){HandleIndexCheck(context);return true;}
            if (HandleAiSkill(context, path) || HandleProgrammingPreferences(context,path)) return true;
            if (HandleChangeReview(context,path)) return true;
            if (HandleGraphTest(context, path) || HandleWorkbench(context, path) || HandleHmiEditor(context, path) || HandleTaskCatalog(context, path) || HandleHmiCompanion(context, path) || HandlePeripheral(context, path) || HandleSourceWrite(context, path) || HandleOnlineMonitor(context, path) || HandleSourceReview(context, path) || HandleTagReview(context, path) || HandleIoReconcile(context, path) || HandleAudit(context, path) || HandleCylinderHistory(context, path) || HandleCylinderRecovery(context, path) || HandleCylinderTemplates(context, path) || HandleCylinderBatchPreview(context, path) || HandleCylinderApply(context, path)) return true;
            if (path == "/api/io/read" && request.HttpMethod == "POST") {
                if (shutdownRequested) { SendJson(response, 503, new { error = "服务正在退出" }); return true; }
                if (request.ContentLength64 < 0 || request.ContentLength64 > 16384) { SendJson(response, 413, new { error = "请求过大" }); return true; }
                var map = RequestJson().Deserialize<Dictionary<string, object>>(ReadBody(request));
                string project = Text(map, "project_path"), plc = Text(map, "plc_name");
                if (plc.Length == 0 || !File.Exists(project) || !actionTargets.Verify(project, plc, Text(map, "target_token"))) {
                    SendJson(response, 409, new { error = "请先选择有效工程与 PLC，等待识别完成后重新读取" }); return true;
                }
                var job = new IoJob { id = Guid.NewGuid().ToString("N"), project = project, plc = plc, publishPoints = true, cached = Text(map, "mode") == "source" };
                lock (ioGate) {
                    if (!ActionRunner.StartIoRead(_configPath, project, plc, report => {
                        job.report = report;
                        ReadIo(job);
                        return job.result.warnings.Count == 0 ? null : "读取完成，警告 " + job.result.warnings.Count + " 项：" + job.result.warnings[0];
                    })) { SendJson(response, 409, new { error = "已有工程任务正在执行，请稍后重新读取" }); return true; }
                    while (ioJobs.Count >= 4) ioJobs.Remove(ioJobs.First().Key);
                    ioJobs.Add(job.id, job);
                }
                SendJson(response, 202, new { id = job.id }); return true;
            }
            if (request.HttpMethod != "GET") { SendJson(response, 405, new { error = "不支持的请求方法" }); return true; }
            IoJob found;
            IoSnapshot snapshot;
            int version;
            lock (ioGate) {
                if (!ioJobs.TryGetValue(GetQueryParam(request, "id"), out found)) { SendJson(response, 404, new { error = "读取结果已过期，请重新读取" }); return true; }
                snapshot = found.state == "completed" ? found.result : found.state == "reading" ? found.preview : null;
                version = snapshot == null ? 0 : found.state == "completed" ? 2 : 1;
                if (path == "/api/io/status") { SendJson(response, 200, new { id = found.id, state = found.state, message = found.message, error = found.error,
                    data_available = snapshot != null, data_version = version, references_pending = version == 1,
                    points_read_utc = snapshot == null ? null : snapshot.points_read_utc, read_completed_utc = snapshot == null ? null : snapshot.read_completed_utc }); return true; }
                if (version == 0 || version == 1 && path != "/api/io/data") { SendJson(response, 409, new { error = "读取尚未完成" }); return true; }
            }
            if (path == "/api/io/cylinder-blocks") {
                var hosts = snapshot.cylinderBlocks.Where(b => b.language != "DB").Select(b => new { b.id, b.group, b.name, b.unit_name });
                SendJson(response, 200, new { blocks = hosts, warnings = snapshot.warnings.Count }); return true;
            }
            if (path == "/api/io/cylinder-template") {
                string block = GetQueryParam(request, "block");
                var host = snapshot.cylinderBlocks.FirstOrDefault(b => b.id == block && b.language != "DB");
                if (host == null) { SendJson(response, 404, new { error = "该块不在本次读取的 PLC 源码中" }); return true; }
                var store = new ProjectIndexStore(snapshot.project_path, AppConfig.DetectProjectVersion(snapshot.project_path));
                var log = TiaPortalSourceBridge.Mcp.ExecutionLog.Begin(_configPath, "看板", "提取气缸样板源码", snapshot.plc_name + " · " + host.name);
                object template;
                try {
                    template = CylinderSource.Read(snapshot, host, store.IoSource, store.Content);
                    log.Update("completed", "已读取宿主源码和点位", true);
                } catch (Exception ex) {
                    log.Update("failed", ex.Message, true);
                    throw;
                }
                SendJson(response, 200, template);
                return true;
            }
            var rows = IoTable.Filter(snapshot.rows, GetQueryParam(request, "area"), GetQueryParam(request, "q"), GetQueryParam(request, "table"));
            string view = GetQueryParam(request,"view"), group = GetQueryParam(request,"group");
            if (view == "points") rows = rows.Where(r => r.mapping_fc != null || r.data_type == "Bool");
            if (view == "raw") rows = rows.Where(r => r.mapping_fc == null && r.origin == null);
            if (!string.IsNullOrEmpty(group)) rows = rows.Where(r => ProjectGroups(r).Any(g => g == group || g.StartsWith(group + "/",StringComparison.OrdinalIgnoreCase)));
            var filtered = rows.ToArray();
            if (path == "/api/io/data") {
                int page; if (!int.TryParse(GetQueryParam(request, "page"), out page) || page < 1) page = 1;
                page = Math.Min(page, Math.Max(1, (filtered.Length + 99) / 100));
                SendJson(response, 200, new { id = found.id, project_path = snapshot.project_path, plc_name = snapshot.plc_name, read_started_utc = snapshot.read_started_utc, read_completed_utc = snapshot.read_completed_utc,
                    data_available = true, data_version = version, references_pending = version == 1, points_read_utc = snapshot.points_read_utc,
                    tables_read = snapshot.tables_read, tables_total = snapshot.tables_total, reference_source = snapshot.reference_source, reference_coverage = snapshot.reference_coverage, warnings = snapshot.warnings,
                    total = filtered.Length, total_all = snapshot.rows.Count, page = page, page_size = 100,
                    groups = snapshot.rows.SelectMany(ProjectGroups).SelectMany(Parents).Distinct().OrderBy(g => g).ToArray(),
                    declared_bits = true,
                    tables = snapshot.rows.Where(r => !string.IsNullOrEmpty(r.table)).Select(r => r.unit + "/" + r.group + "/" + r.table).Distinct().ToArray(),
                    rows = filtered.Skip((page - 1) * 100).Take(100).Select(r => new { r.id, r.table, r.group, r.unit, r.name, r.address, r.area, r.data_type, r.comment, r.value, r.mapping_group, r.mapping_fc, r.carrier, r.origin, reference_count = version == 1 ? (int?)null : r.references.Count }).ToArray() }); return true;
            }
            if (path == "/api/io/references") {
                var row = snapshot.rows.FirstOrDefault(r => r.id == GetQueryParam(request, "row"));
                if (row == null) { SendJson(response, 404, new { error = "变量不存在" }); return true; }
                SendJson(response, 200, new { row.name, row.address, total = row.references.Count, references = row.references, coverage = snapshot.reference_coverage }); return true;
            }
            if (path == "/api/io/export") {
                byte[] bytes = IoWorkbook.Create(snapshot, filtered);
                response.ContentType = "application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";
                response.Headers["Content-Disposition"] = "attachment; filename=\"TIA-IO-" + DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + ".xlsx\"";
                response.ContentLength64 = bytes.Length; response.OutputStream.Write(bytes, 0, bytes.Length); response.Close(); return true;
            }
            SendJson(response, 404, new { error = "接口不存在" }); return true;
        }
    }
}
