(() => {
  'use strict';const W=window.WorkbenchUI,B=window.BridgeUI,{n,$,button,field,table,details}=W,panel=W.section('logicPatch','受限触点修改 · V16–V20',$('tab-diff'));$('tab-diff').addSubview('受限触点修改 · V16–V20',panel);
  panel.append(n('p','只修改指定普通触点的直接符号操作数或常开/常闭。先用实时可读视图核对网络与 UId；不支持数组、间接寻址、沿触点或拓扑重排。','workspace-note'));
  const form=n('div',null,'form-grid');form.append(field('logicBlock','目标程序块'),field('logicGroup','程序组（根组填 /）'),field('logicLanguage','定位方式','text',[['LAD','LAD 网络'],['GRAPH','GRAPH 转换条件']]),field('logicUnit','CompileUnit ID'),field('logicSequence','Sequence 序号（从 0 开始）','number'),field('logicTransition','Transition 编号'),field('logicContact','Contact UId'),field('logicScope','新操作数作用域','text',[['GlobalVariable','全局变量'],['LocalVariable','局部变量']]),field('logicComponents','新成员路径数组（JSON，可留空）'),field('logicNegated','触点常开/常闭','text',[['keep','保持原极性'],['false','常开'],['true','常闭']]));panel.append(form);
  const actions=n('div',null,'workbench-actions'),notice=n('p',null,'workspace-note'),preview=n('div'),output=n('div');notice.id='logicNotice';preview.id='logicPreview';output.id='logicResult';let plan=null,busy=false,sent=false,serial=0;
  const make=button('logicPreviewButton','生成修改预览',generate,true),apply=button('logicApply','应用到离线工程（不自动保存/下载）',execute),confirm=field('logicConfirm','我已核对触点前后接线与完整修改预览','checkbox');actions.append(make,apply);panel.append(actions,confirm,notice,preview,output);
  const history=n('div',null,'form-grid');history.append(field('logicPlanId','任务号（持久化方案编号）'),button('logicReadPlan','查询方案与凭证',()=>loadHistory($('logicPlanId').value,'native')));panel.append(history);
const tracking=W.jobTracker(history,{
    prefix:'logic',fieldId:'logicPlanId',kind:'logic_plan',action:'logic-apply',
    notice,output,render:record=>W.result(output,record),
    begin(){
      busy=true;sent=true;plan=null;$('logicConfirm').checked=false;
      const ticket=++serial;
      sync();return ()=>ticket===serial;
    },
    end(){busy=false;sync();}
  });
  function sync(){tracking.sync(busy);$('logicReadPlan').disabled=busy;form.querySelectorAll('input,select').forEach(e=>e.disabled=busy);$('logicConfirm').disabled=busy;const graph=$('logicLanguage').value==='GRAPH';$('logicUnit').closest('label').hidden=graph;$('logicSequence').closest('label').hidden=$('logicTransition').closest('label').hidden=!graph;make.disabled=busy||!B.target().target_token||!(/\.(?:ap|als)(?:1[6-9]|20)$/i.test(B.target().project_path));apply.disabled=busy||sent||!plan?.id||plan?.result?.tool_error||(plan?.result?.review && plan.result.review.state!=='approved')||!$('logicConfirm').checked;B.disabled('logicApply',sent?'方案已经提交，先查询原记录，不要重复写入。':'先生成有效修改预览，再勾选确认。');}
  function invalidate(){serial++;plan=null;sent=false;$('logicConfirm').checked=false;preview.replaceChildren();sync();}
  function edit(){const graph=$('logicLanguage').value==='GRAPH',e={contact_uid:$('logicContact').value.trim()};if(graph){if(!$('logicSequence').value.trim())throw Error('请明确填写 GRAPH 序列序号，不自动选择第一个序列。');e.sequence_index=Number($('logicSequence').value);e.transition=$('logicTransition').value.trim();}else e.compile_unit_id=$('logicUnit').value.trim();const components=$('logicComponents').value.trim();if(components){e.components=JSON.parse(components);if(!Array.isArray(e.components)||e.components.some(x=>typeof x!=='string'))throw Error('成员路径必须为字符串数组，例如 ["DB_Permit","Ready"]');e.scope=$('logicScope').value;}if($('logicNegated').value!=='keep')e.negated=$('logicNegated').value==='true';return e;}
  function drawPreview(data){preview.replaceChildren();preview.append(table(['项目','原触点','修改后'],[['作用域',data.contact_before?.scope,data.contact_after?.scope],['成员路径',JSON.stringify(data.contact_before?.components),JSON.stringify(data.contact_after?.components)],['常闭',data.contact_before?.negated,data.contact_after?.negated]]),n('p','plan_id: '+data.plan_id),n('p',data.limitations||'', 'workspace-note'),details('完整结构化差异',data.diff),details('预览指纹',{before_signature:data.before_signature,after_signature:data.after_signature}));
    window.renderLadChanges?.(preview,data.diff);
    if(data.review && data.review.state!=='approved') preview.append(button('logicOpenReview','查看 AI 变更审批',()=>window.openChangeApprovals()));
  }
  window.addEventListener('bridge-review-decision',e=>{
    if(plan?.result?.review?.id!==e.detail.id)return;
    plan.result.review.state=e.detail.state;
    $('logicConfirm').checked=false;sync();
    notice.textContent=e.detail.state==='approved'?'方案已批准，请核对本次操作并单独确认。':'此方案已拒绝。';
  });
  async function generate(){if(make.disabled)return;let change;try{change=edit();}catch(e){notice.textContent=e.message;return;}busy=true;sent=false;plan=null;sync();const ticket=++serial,scope=W.key();notice.textContent='正在实时读取目标并生成预览…';try{const r=await W.post('logic-preview',{block_name:$('logicBlock').value.trim(),group_path:$('logicGroup').value.trim(),edit_json:JSON.stringify(change)});if(ticket!==serial||scope!==W.key())return;plan=r;$('logicPlanId').value=r.id;drawPreview(r.result);W.result(output,r);notice.textContent=r.result.review?.state==='pending'?'请先在 AI 变更审批中核对方案。':'请核对原触点、修改后触点及差异，再勾选确认。';}catch(e){if(ticket===serial)notice.textContent=e.message;}finally{busy=false;sync();}}
  function execute(){if(!apply.disabled)return tracking.submit(plan);}
  async function loadHistory(id,source){if(busy||!id)return;busy=true;sent=true;plan=null;sync();const ticket=++serial,scope=W.key();try{const r=await W.post(source==='workbench'?'job':'logic-status',source==='workbench'?{id}:{plan_id:id});if(ticket!==serial||scope!==W.key())return;$('logicPlanId').value=id;const data=r.result||r;if(data.contact_before)drawPreview(data);W.result(output,data.execution?{...data.execution,plan_id:id}:r.state?r:{...r,state:r.execution_state==='needs_review_unknown_outcome'?'needs_review_unknown_outcome':'preview'});notice.textContent='已回查原方案与执行凭证；不会重新提交。';}catch(e){if(ticket===serial)notice.textContent=e.message;}finally{busy=false;sync();}}
  form.addEventListener('input',invalidate);$('logicLanguage').onchange=()=>{invalidate();sync();};$('logicConfirm').onchange=sync;W.bind(panel,()=>{tracking.reset();invalidate();output.replaceChildren();notice.textContent='目标已切换，请重新预览。';});B.watch(panel.id,sync);
  window.addEventListener('bridge-open-record',e=>{if(e.detail.kind!=='logic_plan')return;switchTab('diff');$('tab-diff').showSubview(panel);loadHistory(e.detail.id,e.detail.record_source);});sync();
})();
