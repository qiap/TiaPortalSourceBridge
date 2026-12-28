(() => {
  'use strict';const W=window.WorkbenchUI,B=window.BridgeUI,{n,$,button,field,table,details}=W;
  const panel=W.section('downloadPanel','下载预检与受管装载',$('tab-simulation'));$('tab-simulation').prepend(panel);
  const form=n('div',null,'form-grid');form.append(field('downloadInstance','受管本机实例名称'));panel.append(form);
  const allow=field('downloadEnableSupport','允许在离线工程中开启仿真编译支持（不保存工程）','checkbox'),confirm=field('downloadConfirm','我已核对预检结果，确认装载硬件与软件到受管本机实例','checkbox');panel.append(allow);
  const actions=n('div',null,'workbench-actions'),notice=n('p',null,'workspace-note'),preview=n('div'),output=n('div');notice.id='downloadNotice';preview.id='downloadPreview';output.id='downloadResult';
  let plan=null,busy=false,sent=false,serial=0;
  const preflight=button('downloadPreflight','执行下载预检（只读）',check,true),apply=button('downloadApply','确认装载',execute);actions.append(preflight,apply);panel.append(actions,confirm,notice,preview,output);
  const history=n('div',null,'form-grid');history.append(field('downloadRecordId','任务号（预检 / 装载记录编号）'),button('downloadRecordRead','查询记录',()=>loadRecord($('downloadRecordId').value,'workbench')));panel.append(history);
const tracking=W.jobTracker(history,{
    prefix:'download',fieldId:'downloadRecordId',kind:'download',action:'download-apply',
    notice,output,render:draw,
    begin(){
      busy=true;sent=true;plan=null;$('downloadConfirm').checked=false;
      const ticket=++serial;
      sync();return ()=>ticket===serial;
    },
    end(){busy=false;sync();}
  });
  const input=()=>({instance_name:$('downloadInstance').value.trim(),enable_simulation_support:$('downloadEnableSupport').checked});
  function sync(){tracking.sync(busy);$('downloadRecordRead').disabled=busy;for(const id of ['downloadInstance','downloadEnableSupport','downloadConfirm'])$(id).disabled=busy;const enabled=!!B.target().target_token&&/\.ap17$/i.test(B.target().project_path);preflight.disabled=busy||!enabled||!input().instance_name;apply.disabled=busy||sent||!plan?.result?.preflight_ready||plan?.result?.tool_error||!$('downloadConfirm').checked;B.disabled('downloadApply',sent?'本预检已经提交，先查询原记录。':plan?.result?.blockers?.length?'仍有阻塞项，请解除后重新预检。':'先通过预检，再勾选确认。');}
  function invalidate(){serial++;plan=null;sent=false;$('downloadConfirm').checked=false;preview.replaceChildren();sync();}
  function draw(record){const data=record.result||record;preview.replaceChildren();preview.append(table(['检查项','结果'],[['实例状态',data.instance?.state],['TIA 在线状态',data.tia_online_state],['Softbus 接口数量',data.softbus_interfaces?.length],['实例 IP',data.runtime_addresses?.join(', ')],['仿真编译支持',data.simulation_support_enabled],['编译检查',data.compile_status],['凭证',data.id||record.id]]));
    for(const blocker of data.blockers||[]){const p=n('div',null,'evidence-warning');p.append(n('strong',blocker.code),n('p',blocker.message),n('p',blocker.next_action));preview.append(p);}
    if(data.timeline?.length){const stages=n('ol',null,'download-stages');for(const stage of ['preflight','compile','prepare_download','download','complete'])stages.append(n('li',stage,data.timeline.some(x=>x.phase===stage)?'done':''));preview.append(stages,details('阶段与时间',data.timeline));}if(data.compile_report)preview.append(details('编译诊断',data.compile_report));if(data.diagnostic)preview.append(details('原始诊断',data.diagnostic));W.result(output,record);}
  async function check(){if(preflight.disabled)return;busy=true;sent=false;plan=null;sync();const ticket=++serial,scope=W.key();notice.textContent='正在只读预检；不会编译、切换在线状态或下载。';try{const record=await W.post('download-preflight',input());if(ticket!==serial||scope!==W.key())return;plan=record;$('downloadRecordId').value=record.id;draw(record);notice.textContent=record.result.preflight_ready?'预检通过，请核对后勾选确认。':'预检存在阻塞项，请按建议处理。';}catch(e){if(ticket===serial)notice.textContent=e.message;}finally{busy=false;sync();}}
  function execute(){if(!apply.disabled)return tracking.submit(plan);}
  async function loadRecord(id,source){if(busy||!id)return;const scope=W.key(),ticket=++serial;busy=true;sent=true;sync();try{const r=await W.post(source==='native'?'download-status':'job',{id});if(scope!==W.key()||ticket!==serial)return;$('downloadRecordId').value=id;draw(r);notice.textContent='已读取持久化记录；不会重放操作。';}catch(e){if(ticket===serial)notice.textContent=e.message;}finally{busy=false;sync();}}
  for(const id of ['downloadInstance','downloadEnableSupport'])$(id).addEventListener('input',invalidate);$('downloadConfirm').onchange=sync;
  W.bind(panel,()=>{tracking.reset();invalidate();output.replaceChildren();notice.textContent='目标已切换，请重新预检。';});B.watch(panel.id,sync);
  window.addEventListener('bridge-open-record',e=>{if(e.detail.kind!=='download')return;switchTab('simulation');loadRecord(e.detail.id,e.detail.record_source);panel.scrollIntoView({block:'start'});});sync();
})();
