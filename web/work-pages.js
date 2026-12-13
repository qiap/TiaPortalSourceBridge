(() => {
  'use strict';
  const {n,$} = window.WorkbenchUI;
  const action = (label,fn,cls='btn btn-sm') => {
    const b=n('button',label,cls); b.type='button'; b.onclick=fn;return b;
  };
  function group(title, nodes, cls='') {
    const box=n('section',null,'work-group '+cls);
    box.append(n('h4',title),...nodes);
    return box;
  }

  // The four panels share instance discovery. Switching is a presentation change only.
  const areas=[
    ['simInstancePanel','本机实例'],['downloadPanel','下载预检与装载'],
    ['graphTestPanel','自动流程测试'],['simPeripheralPanel','外设仿真']
  ];
  const bar=$('simSections'), pending=$('simPending');
  // The legacy download controller prepends its card on startup.
  $('tab-simulation').prepend(bar,pending);
  const activeTasks=[
    ['downloadPanel','预检或装载处理中',()=>$('downloadInstance').disabled],
    ['graphTestPanel','流程测试待跟进',()=>!$('gtStop').hidden||!$('gtQuery').hidden],
    ['simPeripheralPanel','外设仿真待跟进',()=>!$('peripheralStop').disabled]
  ];
  let activePage='',lastPending='';
  function updatePending(){
    const links=activeTasks.filter(([id,,visible])=>activePage!==id && visible());
    const next=links.map(([id])=>id).join('-');
    if(next===lastPending)return;
    lastPending=next;
    pending.hidden=!links.length;
    pending.replaceChildren(...links.map(([id,title])=>action(title+' · 查看',()=>show(id))));
  }
  function show(id) {
    if(!areas.some(([key])=>key===id))return;
    activePage=id;
    areas.forEach(([key],i)=>{
      $(key).hidden=id!==key;
      bar.children[i].setAttribute('aria-pressed',String(key===id));
    });
    updatePending();
  }
  for(const [id,label] of areas){
    const b=action(label,()=>show(id));b.setAttribute('aria-controls',id);
    $(id).setAttribute('aria-label',label);bar.append(b);
  }
  const updates=new MutationObserver(updatePending);
  for(const id of ['gtStop','gtQuery','peripheralStop','downloadInstance']){
    updates.observe($(id),{attributes:true,attributeFilter:['hidden','disabled']});
  }
  window.openSimulationPage=show;
  show('simInstancePanel');
  window.addEventListener('bridge-tab-change',e=>{
    if(e.detail!=='simulation')return;
    if(!$('gtStop').hidden)show('graphTestPanel');
    else if(!$('peripheralStop').disabled)show('simPeripheralPanel');
  });
  window.addEventListener('bridge-open-record',e=>{if(e.detail.kind==='download')show('downloadPanel');},true);
  $('downloadInstance').setAttribute('list','simNames');
  $('downloadInstance').placeholder='选择或输入受管实例名称';
  const panel=$('downloadPanel'),form=$('downloadInstance').closest('.form-grid');
  const preflight=$('downloadPreflight'),apply=$('downloadApply'),history=$('downloadRecordId').closest('.form-grid');
  for(const id of ['downloadConfirm','downloadEnableSupport']){
    const box=$(id);
    box.parentElement.prepend(box);
  }
  const check=group('1　选择实例并检查',[form,$('downloadEnableSupport').closest('label'),preflight,$('downloadNotice')]);
  const load=group('2　核对后装载',[$('downloadConfirm').closest('label'),apply,$('downloadApplyReason')].filter(Boolean));
  const setup=n('div',null,'pair-grid');setup.append(check,load);
  const old=panel.querySelector('.workbench-actions');if(old)old.remove();
  $('downloadPreview').before(setup);
  panel.append(group('查询已有任务',[history],'download-history'));
  window.renderSimulationList=(box,instances,available)=>{
    box.replaceChildren();
    if(!instances.length){
      const empty=n('div',null,'sim-empty');
      const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
      svg.setAttribute('viewBox','0 0 64 56');svg.setAttribute('aria-hidden','true');
      const p=document.createElementNS(svg.namespaceURI,'path');
      p.setAttribute('d','M8 7h48v34H8zM24 50h16M32 41v9M17 25h7l4-9 7 18 4-9h8');
      svg.append(p);
      empty.append(svg,n('h3',available?'没有检测到仿真实例':'PLCSIM Advanced 暂不可用'),
        n('p',available?'可通过 MCP 工具 tia_simulation_create 创建受管实例，随后刷新列表。':'请检查本机 PLCSIM Advanced 是否已安装并启动，然后刷新列表。'));
      box.append(empty);return;
    }
    const rows=instances.map(inst=>{
      const status=n('span',inst.state||'未知','badge '+(inst.state==='Run'?'badge-green':'badge-amber'));
      const pick=action('用于预检',()=>{
        const field=$('downloadInstance');
        if(field.disabled || !inst.instance_name)return;
        show('downloadPanel');
        if(field.value!==inst.instance_name){
          field.value=inst.instance_name;
          field.dispatchEvent(new Event('input',{bubbles:true}));
        }
        field.focus();
      });
      pick.disabled=!inst.instance_name;
      return [inst.instance_name,inst.instance_id,status,inst.communication,inst.ip_addresses||'未分配',inst.license_status,pick];
    });
    box.append(window.WorkbenchUI.table(['名称','ID','状态','通信','IP 地址','授权','操作'],rows));
  };

  // Independent source and parameter inputs share the existing validated plan and apply controls.
  const maintenance=$('tab-maintenance').querySelector('.card');
  const details=$('sourceWriteApply').closest('details');
  const baseline=$('maintenanceSnapshot'),refresh=baseline.nextElementSibling;
  const sourceText=$('sourceTextFile').parentElement, parameter=$('sourceParameterId').parentElement;
  const note=baseline.previousElementSibling;
  if(!baseline.options.length)baseline.add(new Option('先读取本工程的源码快照列表',''));
  baseline.title='变更审查中选定的“之后”快照也会同步到这里。';
  note.textContent='选择本次修改的基准快照。快照与变更审查的“之后”版本同步。';
  const baseBar=n('div',null,'source-base');baseBar.append(baseline,refresh);
  note.after(baseBar);
  const inputs=n('div',null,'pair-grid');
  sourceText.previousElementSibling.textContent='导出并校对 PLC 现有语言文本，再选择翻译表预览差异。';
  parameter.previousElementSibling.textContent='选择在线监测中已归档的参数，核对符号和标准 DB 地址。';
  inputs.append(group('翻译表回填',[sourceText.previousElementSibling,sourceText]),
    group('参数初始值',[parameter.previousElementSibling,parameter]));
  const initial=group('预览与确认',[$('sourceWriteStatus'),$('sourceWritePreview'),$('sourceWriteConfirm').parentElement,$('sourceWriteApply').parentElement]);
  const jobs=group('查询与恢复',[$('sourceWriteJobId').parentElement,$('sourceWriteResult')]);
  details.replaceWith(inputs,initial,jobs);maintenance.classList.add('source-workspace');

  // Reuse the two original snapshot selects; swapping triggers normal invalidation.
  const capture=$('reviewCapture').parentElement, compare=$('reviewBefore').parentElement.parentElement;
  capture.classList.add('snapshot-capture');
  compare.classList.add('snapshot-compare');
  const swap=action('交换版本',()=>{
    const a=$('reviewBefore'),b=$('reviewAfter');
    if(a.disabled||b.disabled)return;
    [a.value,b.value]=[b.value,a.value];
    for(const el of [a,b])el.dispatchEvent(new Event('change',{bubbles:true}));
  });
  swap.id='reviewSwap';$('reviewBefore').parentElement.after(swap);
  const comparison=n('div',null,'pair-grid review-select');
  capture.before(comparison);
  comparison.append(group('保存当前快照',[capture]),group('对比两个版本',[compare]));
  const state=$('reviewStatus');
  state.classList.add('workspace-note');
  $('reviewLabel').placeholder='输入快照名称';
  $('reviewDocument').textContent='导出所选版本资料';
  $('reviewDocument').title='导出“之后”快照的交付资料';
  $('logFollow').onchange=()=>{if($('logFollow').checked)renderActiveLog();};
  const filter=$('taskFilter');
  filter.setAttribute('aria-label','任务状态');
  const taskSearch=filter.nextElementSibling;
  taskSearch.type='search';taskSearch.placeholder='搜索任务、对象或执行编号';
  const taskBar=filter.parentElement;
  taskBar.classList.add('task-controls');
  const stamp=taskBar.nextElementSibling;
  if(stamp)stamp.classList.add('task-meta');
  $('tab-tasks').querySelector('.card').classList.add('task-workspace');
})();
