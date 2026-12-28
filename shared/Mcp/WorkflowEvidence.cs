using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using Map = System.Collections.Generic.Dictionary<string,object>;

namespace TiaPortalSourceBridge.Mcp
{
    internal sealed partial class McpServer
    {
        // Evidence is scoped to one call, never to a previous job, PLC state or a log message.
        // Workers can return typed objects or deserialized dictionaries. Look at selected
        // fields only, without round-tripping a potentially very large engineering payload.
        private sealed class WorkflowEvidence
        {
            private readonly string tool;
            private readonly object data, batch;
            private readonly bool failed, simulation, compileOnly, preview, noChange, uncertain;
            private readonly string state;
            internal readonly Map Stages = Dict("write","unknown","compile","unknown","readback","unknown",
                                                "save","unknown","download","unknown","behavior","unverified");
            internal Map Next;
            internal bool Review;

            private static string Text(object obj,string key) { return IndexProperty(obj,key) as string ?? ""; }
            private static bool Yes(object obj,string key) { return Equals(IndexProperty(obj,key),true); }
            private static int? Count(object obj,string key)
            {
                object value=IndexProperty(obj,key);
                if (value is int && (int)value>=0) return (int)value;
                if (value is long && (long)value>=0 && (long)value<=int.MaxValue) return (int)(long)value;
                return null;
            }
            private static object[] Rows(object obj,string key)
            {
                var list=IndexProperty(obj,key) as IList;
                return list==null ? new object[0] : list.Cast<object>().ToArray();
            }
            private static bool Hash(string token) { return token.Length==64 && token.All(Uri.IsHexDigit); }
            private static bool ValidId(string id) { Guid value; return Guid.TryParse(id,out value) && value!=Guid.Empty; }
            private static Map Hint(string action,string message)
            {
                return Dict("action",action,"message",message,"automatic",false);
            }

            internal static Map Navigation(string name, Map result)
            {
                var payload=Value(result,"structuredContent");
                if (Yes(result,"request_rejected")) return Hint("check_arguments","执行前已拒绝。核对清单模式、版本和参数，再选择对应入口。");
                if (Yes(result,"isError") || payload==null) return null;
                if (name=="tia_get_change_review") {
                    if(Text(payload,"state")=="pending") return Hint("await_approval","请在本机看板审查，未完成审批前不要提交。");
                    if(Text(payload,"state")=="approved") return Hint("review_approved",
                        Text(payload,"tool")=="tia_update_graph"?"核对原请求，保留 review_id、expected_hash 和全部原始选项，仍须明确确认。":
                        "请核对原预检编号、指纹和全部参数，原工具执行仍需明确确认。");
                    return Hint("inspect_receipt","请核对已有决定和任务回执，勿重放。");
                }
                if (name=="tia_list_open_projects") {
                    var processes=Rows(payload,"processes");
                    if (Rows(payload,"discovery_errors").Length!=0 || processes.Length!=1 ||
                        String.IsNullOrWhiteSpace(Text(processes[0],"project_path")))
                        return Hint("select_project","核对版本和已打开的工程，明确选择完整工程路径。");
                    return Hint("check_project","核对 processes 中的完整工程路径和版本后，再用 tia_connect 连接。");
                }
                if (name=="tia_connect") return Hint("inspect_target","核对连接的工程和索引状态，用 tia_list_plcs 确认 PLC 与 HMI 名称。");
                if (name=="tia_list_plcs") return Hint("select_target","核对 plcs 与 hmis，后续查询请明确指定工程路径和目标名称。");
                if (name=="tia_get_task_context") return Hint("inspect_context","核对索引覆盖范围，按任务选择 next_read 中的对象，写入前实时读取目标。");
                return null;
            }

            internal WorkflowEvidence(string name, Map result)
            {
                tool=name;
                data=Value(result,"structuredContent");
                batch=IndexProperty(data,"batch")??data;
                state=Text(data,"state");
                simulation=tool=="tia_simulation_download";
                compileOnly=tool.StartsWith("tia_compile_",StringComparison.Ordinal);
                failed=Yes(result,"isError") || Equals(IndexProperty(data,"ok"),false) ||
                       Equals(IndexProperty(data,"success"),false) || Count(data,"failure_count")>0 ||
                       state=="failed" || state=="blocked" || Yes(data,"blocked") ||
                       Equals(IndexProperty(IndexProperty(data,"preflight"),"passed"),false);
                uncertain=Text(data,"mutation_state")=="unknown" || Yes(data,"outcome_unknown") || Yes(batch,"outcome_unknown") || state=="outcome_unknown" ||
                          Text(data,"execution_state")=="needs_review_unknown_outcome" ||
                          Text(Value(result,"diagnostic"),"code")=="OPERATION_TIMEOUT" ||
                          Text(Value(result,"diagnostic"),"code")=="OUTCOME_UNKNOWN";
                preview=Yes(data,"dry_run") || (tool=="tia_read_logic_patch_plan" &&
                         Text(data,"execution_state")=="not_started") || state=="preview";
                noChange=Yes(data,"unchanged") || (tool=="tia_update_graph" && Equals(IndexProperty(data,"changed"),false)
                         && !Yes(data,"imported")) || (!preview && tool=="tia_write_hmi_configuration" &&
                         Count(data,"changed_count")==0 && !failed);
                Review=failed || uncertain || Yes(data,"needs_review") || state=="needs_review" ||
                       Text(batch,"phase")=="needs_review" || Yes(data,"may_have_changed") ||
                       Rows(data,"blockers").Length>0 || Yes(data,"stale") || state=="stale" ||
                       (preview && (Yes(data,"imported") || Yes(data,"saved") || Yes(data,"downloaded") ||
                                    Yes(data,"mutation_started") || Yes(data,"compiled")));
                if (Yes(result,"request_rejected")) {
                    foreach(string key in new[]{"write","compile","readback","save","download"}) Stages[key]="not_run";
                    Next=Hint("check_arguments","请求在执行前被拒绝。核对当前模式、工程版本与工具参数。");
                    return;
                }
                Evaluate();
                SelectNext();
            }

            private void Evaluate()
            {
                if (preview && !Yes(data,"imported") && !Yes(data,"saved") && !Yes(data,"downloaded") &&
                    !Yes(data,"mutation_started") && !Yes(data,"compiled")) {
                    Stages["preflight"]=uncertain?"unknown":Review?"failed":Yes(data,"runtime_validation_required")?"syntax_only":"passed";
                    foreach(string key in new[]{"write","compile","readback","save","download"}) Stages[key]="not_run";
                    if (noChange) Stages["write"]="skipped";
                    if (tool=="tia_read_hmi_editor" && !Review) Stages["preflight"]="snapshot_only";
                    return;
                }
                if (data==null) return;
                if (tool=="tia_read_logic_patch_plan") {
                    foreach(string key in new[]{"write","compile","readback","save","download"}) Stages[key]="not_run";
                    return;
                }
                if (compileOnly || tool=="tia_save_project" || simulation) {
                    Stages["write"]="not_run";
                    Stages["readback"]="not_run";
                }
                if (tool=="tia_save_project") Stages["compile"]="not_run";
                if (compileOnly || simulation) Stages["save"]="not_run";
                foreach (string key in new[]{"save","download"}) {
                    object v=IndexProperty(data,key=="save"?"saved":"downloaded");
                    if (v is bool) Stages[key]=(bool)v?"passed":"not_run";
                }
                if (!simulation) Stages["download"]="not_run"; // Offline tools in the explicit allowlist only.
                if (simulation) {
                    if (Yes(data,"download_issued") && !Yes(data,"downloaded"))
                        Stages["download"]=uncertain?"unknown":"failed";
                    // V21 returns download counts and compilation counts separately.
                    if (IndexProperty(data,"applied_configurations")!=null && Count(data,"error_count")==0 && !failed)
                        Stages["download"]="passed";
                }
                if (noChange) {
                    Stages["write"]="skipped";
                    Stages["readback"]="not_run";
                }
                CompileStage();
                if (!compileOnly && tool!="tia_save_project" && !simulation && !noChange) WriteStages();
                if (uncertain && Yes(data,"may_have_changed") && !Yes(data,"imported")) Stages["write"]="unknown";
                if (Stages.Values.Any(v=>Equals(v,"failed") || Equals(v,"partial") || Equals(v,"different") ||
                                        Equals(v,"rolled_back"))) Review=true;
            }

            private void CompileStage()
            {
                string status=Text(data,"compile_status");
                object compiled=IndexProperty(data,"compiled")??IndexProperty(batch,"compiled");
                int? errors=Count(data,"compile_errors"), warnings=Count(data,"compile_warnings");
                if (!simulation) {
                    errors=errors??Count(data,"error_count")??Count(batch,"error_count");
                    warnings=warnings??Count(data,"warning_count")??Count(batch,"warning_count");
                }
                if (Text(data,"compile_error").Length>0 || status=="failed" || errors>0 ||
                    (compileOnly && state=="Error") || Text(data,"compile_state")=="Error")
                    Stages["compile"]=uncertain && errors==null && status!="failed"?"unknown":"failed";
                else if (Equals(compiled,false) && Rows(batch,"items").Any(i=>Text(i,"status")=="imported" ||
                         Text(i,"status")=="outcome_unknown") && Text(batch,"error").Length>0) Stages["compile"]="unknown";
                else if (Equals(compiled,false) || Text(data,"compile_mode")=="none" ||
                         status=="not_checked_read_only_preflight") Stages["compile"]="not_run";
                else if (status=="passed" || errors==0) Stages["compile"]=warnings>0?"warning":"passed";
            }

            private void WriteStages()
            {
                var items=Rows(batch,"items");
                bool xml=items.Any(i=>Text(i,"status")=="imported" || Text(i,"status")=="outcome_unknown" ||
                                     Text(i,"verification")=="not_run");
                if (xml) {
                    int written=items.Count(i=>Text(i,"status")=="imported");
                    Stages["write"]=written==items.Length?"passed":written>0?"partial":
                        items.Any(i=>Text(i,"status")=="outcome_unknown")?"unknown":"not_run";
                    var checks=items.Select(i=>Text(i,"verification")).ToArray();
                    Stages["readback"]=checks.Contains("different")?"different":
                        checks.Contains("failed") || Rows(batch,"related_items").Any(i=>Text(i,"status")=="readback_failed")?"failed":
                        checks.All(v=>v=="matched")?"passed":checks.All(v=>v=="not_run")?"not_run":"unknown";
                    if (tool=="tia_import_blocks_batch") Stages["save"]="not_run";
                    if (tool=="tia_write_logic_patch" && state!="verified_unsaved" && Equals(Stages["readback"],"passed"))
                        Stages["readback"]="unknown"; // The separate full-block signature may have failed.
                } else {
                    int? success=Count(data,"imported_count")??Count(batch,"success_count");
                    if (tool=="tia_write_hmi_configuration") success=Count(data,"changed_count");
                    if (Yes(batch,"rolled_back")) Stages["write"]="rolled_back";
                    else if (success>0) Stages["write"]=Count(batch,"failure_count")>0 || Count(batch,"skipped_count")>0?"partial":"passed";
                    else if (Yes(data,"imported") || Rows(data,"imported_names").Length>0 ||
                             (tool=="tia_apply_hardware_configuration" && Yes(data,"success")) ||
                             (tool=="tia_write_hmi_editor" && Yes(data,"verified")) ||
                             (tool=="tia_write_hmi_companion" && state=="completed") ||
                             (tool!="tia_write_tag_table_review" && IndexProperty(data,"backup")!=null &&
                              (IndexProperty(data,"compiled")!=null || !failed)))
                        Stages["write"]="passed";
                    else if (Yes(data,"requires_tia_import")) Stages["write"]="not_run";
                    if (tool=="tia_write_hmi_configuration" && items.Length>0) {
                        if (items.Any(i=>Rows(i,"verification_differences").Length>0)) Stages["readback"]="different";
                        else if (success>0 && items.All(i=>Yes(i,"unchanged") || Text(i,"verification")=="requested_fields_verified"))
                            Stages["readback"]="passed";
                    }
                }
                if (Yes(data,"verified") && Equals(Stages["readback"],"unknown")) Stages["readback"]="passed";
                if (Text(data,"readback_error").Length>0) Stages["readback"]="failed";
                if (Yes(data,"requires_tia_import")) Stages["readback"]="not_run";
            }

            // A receipt supplies evidence, never permission. Only pass validated identifiers,
            // never project contents, paths or arbitrary arguments into next-step metadata.
            private void PreviewHint()
            {
                string target=tool;
                var carry=new Map();
                string[] reuse;
                string note="核对预览差异和目标，取得明确授权后再提交。";
                if (tool=="tia_import_local_files") {
                    string id=Text(data,"bridge_operation_id"), sig=Text(data,"expected_signature");
                    if (!Yes(data,"ok") || !ValidId(id) || !Hash(sig) || Rows(data,"plan").Length==0) return;
                    carry["bridge_operation_id"]=id;
                    carry["expected_signature"]=sig;
                    reuse=new[]{"project_path","plc_name","items"};
                    note="核对计划和文件内容，保留原工程、PLC、items 顺序及本次编号和指纹。内容变化须重新预检。";
                } else if (tool=="tia_update_graph") {
                    if (!Yes(data,"changed") || !Hash(Text(data,"before_hash"))) return;
                    carry["expected_hash"]=Text(data,"before_hash");
                    reuse=new[]{"project_path","plc_name","block_name","group_path","patches_json"};
                } else if (tool=="tia_write_hmi_alarms") {
                    if (!(Count(IndexProperty(data,"plan"),"changed_count")>0) || !Hash(Text(data,"before_hash"))) return;
                    carry["expected_hash"]=Text(data,"before_hash");
                    reuse=new[]{"project_path","hmi_name","source_file","changes_json","output_file"};
                    if (Text(data,"source")=="native_file") note="仅生成报警工作簿。核对原文件、输出路径和变更内容，单独确认。";
                } else if (tool=="tia_read_logic_patch_plan") {
                    string id=Text(data,"plan_id");
                    if (!ValidId(id) || Text(data,"execution_state")!="not_started" || IndexProperty(data,"execution")!=null ||
                        !Hash(Text(data,"before_signature")) || !Hash(Text(data,"after_signature")) ||
                        Text(data,"before_signature")==Text(data,"after_signature")) return;
                    target="tia_write_logic_patch";
                    carry["plan_id"]=id;
                    reuse=new[]{"project_path","plc_name"};
                } else if (tool=="tia_read_hmi_editor" || tool=="tia_read_hmi_companion_plan") {
                    string id=Text(data,"id"), fingerprint=Text(data,"fingerprint");
                    if (!ValidId(id) || !Hash(fingerprint)) return;
                    if (tool=="tia_read_hmi_editor") {
                        if (!Yes(IndexProperty(data,"preflight"),"passed") || Rows(data,"differences").Length==0) return;
                        target="tia_write_hmi_editor";
                        carry["id"]=id;
                        note="仅完成快照预览。须核对实时页面、不可导出的控件及整个工程的保存范围，再分别确认。";
                    } else {
                        if (!Yes(data,"text_changed") && !(Count(data,"alarm_changes")>0)) return;
                        target="tia_write_hmi_companion";
                        carry["bridge_operation_id"]=id;
                        note="核对报警与文本表方案。此操作核验后会保存整个离线工程，需单独确认。";
                    }
                    carry["fingerprint"]=fingerprint;
                    reuse=new[]{"project_path","plc_name","hmi_name"};
                } else if (tool=="tia_write_hmi_configuration") {
                    object check=IndexProperty(data,"preflight");
                    if (!Yes(check,"passed") || Rows(check,"issues").Length!=0 || Rows(check,"warnings").Length!=0) return;
                    reuse=new[]{"project_path","hmi_name","objects_json","connection_plcs_json"};
                } else return;
                object review=IndexProperty(data,"review");
                if(review!=null) {
                    string status=Text(review,"state");
                    if(status!="approved") {
                        Next=Hint(status=="pending"?"await_approval":"inspect_receipt",
                            status=="pending"?"请在变更审查与对比 → AI 变更审批核对原方案，再查询审批状态。":"此方案已拒绝或已使用，请核对原记录，勿重放。");
                        if(ValidId(Text(review,"id"))) {
                            Next["tool"]="tia_get_change_review";
                            Next["carry"]=Dict("review_id",Text(review,"id"));
                            Next["reuse"]=new[]{"project_path","plc_name"};
                        }
                        return;
                    }
                }
                Next=Hint("review_preview",note);
                Next["tool"]=target;
                Next["carry"]=carry;
                Next["reuse"]=reuse;
                Next["required_confirmation"]=target=="tia_write_hmi_editor"?
                    new[]{"confirm","complete_screen_confirm"}:new[]{"confirm"};
                if (target!=tool) Next["check_access_with"]="tia_get_tool_usage";
                if (target==tool) Next["after_approval"]=Dict("dry_run",false);
            }

            private void SelectNext()
            {
                if (uncertain) Next=Hint("reconcile","结果未确定。先核对任务回执、备份与实时回读，禁止自动重放。");
                else if (Review) Next=Hint("review","检查错误、差异和逐项状态，确认是否已有部分写入。");
                else if (noChange) Next=Hint("no_change","目标内容未变化，无需重复提交。");
                else if (simulation) Next=Hint("review_simulation","核对仿真目标和诊断。预检或装载结果不能证明运行行为。");
                else if (preview) {
                    Next=Hint("inspect_preview","仅有预检信息。先核对范围、预检限制和实际目标。");
                    PreviewHint();
                }
                else if (tool=="tia_read_logic_patch_plan") Next=Hint("inspect_receipt","核对 execution 中已有记录，不重复提交。");
                else if (Yes(data,"requires_tia_import")) Next=Hint("review_file","仅生成文件。请核对生成内容，工程尚未导入。");
                else if (Equals(Stages["compile"],"warning")) Next=Hint("inspect_warnings","编译有警告，请核对警告及回读结果。");
                else if (compileOnly) Next=Hint("inspect_compile","核对编译范围和诊断。另行核验变更内容及运行行为。");
                else if (tool=="tia_save_project" || Yes(data,"saved")) Next=Hint("inspect_receipt","核对保存回执和验证范围，运行行为仍待独立验证。");
                else if (!Equals(Stages["write"],"passed")) Next=Hint("inspect_receipt","请核对操作回执和实际对象状态，不自动重试。");
                else if (!Equals(Stages["compile"],"passed")) Next=Hint("check_compile","核对编译范围和结果，按需离线编译并回读。");
                else if (!Equals(Stages["readback"],"passed")) Next=Hint("read_back","实时回读目标并与预期比对，确认后再决定是否保存。");
                else Next=Hint("review_save","核对修改范围及其他未保存更改。保存整个工程需要单独确认。");
            }
        }

        private static readonly HashSet<string> WorkflowTools=new HashSet<string>(StringComparer.Ordinal) {
            "tia_compile_plc","tia_compile_hmi","tia_compile_hardware_configuration","tia_compile_unified_hmi",
            "tia_import_local_files","tia_import_block","tia_import_source","tia_import_blocks_batch","tia_import_sources_batch",
            "tia_import_document","tia_import_documents_batch","tia_import_plc_sources","tia_restore_backup","tia_delete_block",
            "tia_import_tag_table","tia_import_hmi_text_list","tia_write_reviewed_blocks","tia_write_tag_table_review",
            "tia_read_logic_patch_plan","tia_write_logic_patch","tia_update_graph","tia_write_graph",
            "tia_write_hmi_configuration","tia_write_hmi_alarms","tia_write_hmi_editor","tia_apply_hardware_configuration",
            "tia_read_hmi_editor","tia_read_hmi_companion_plan","tia_write_hmi_companion","tia_save_project","tia_simulation_download"
        };

        internal static void AttachWorkflow(string name,Map args,Map result,ExecutionLog log)
        {
            try {
                if (!WorkflowTools.Contains(name)) {
                    if (name!="tia_list_open_projects" && name!="tia_connect" && name!="tia_list_plcs" &&
                        name!="tia_get_task_context" && name!="tia_get_change_review" && !Equals(Value(result,"request_rejected"),true)) return;
                    var next=WorkflowEvidence.Navigation(name,result);
                    if (next!=null) {
                        var context=Value(result,"_meta") as Map;
                        if (context==null) result["_meta"]=context=new Map();
                        context["nextStep"]=next;
                    }
                    return;
                }
                if (name=="tia_read_hmi_editor" && StringArg(args,"action")!="preview" && StringArg(args,"action")!="preview_batch") return;
                var receipt=new WorkflowEvidence(name,result);
                var meta=Value(result,"_meta") as Map;
                if (meta==null) result["_meta"]=meta=new Map();
                meta["stages"]=receipt.Stages;
                meta["nextStep"]=receipt.Next;
                if (log!=null) log.SetWorkflow(receipt.Stages,StringArg(receipt.Next,"message"),
                    StringArg(receipt.Next,"action")=="reconcile",receipt.Review || Equals(receipt.Stages["compile"],"warning"));
            } catch (Exception) {
                // Never turn a completed action into a failed RPC due to optional presentation.
                result["workflow_unavailable"]=true;
            }
        }
    }
}
