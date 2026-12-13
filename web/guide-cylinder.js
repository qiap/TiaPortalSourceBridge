/* Presentation only. Existing template, queue and write controllers own all request state. */
(() => {
  'use strict';
  const $=id=>document.getElementById(id), n=window.BridgeUI.node;
  const tab=$('tab-cylinder'), bar=tab?.querySelector('.step-nav'), editor=$('cyEditor');
  if(!bar || !editor || bar.dataset.guide)return;
  bar.dataset.guide='true';
  const card=bar.closest('.card'), status=$('cyStatus'), binding=$('cyBinding'), review=$('cyResult'), output=$('cyApplyPanel');
  const action=(label,fn,primary=false)=>{
    const b=n('button',label,'btn'+(primary?' btn-primary':''));b.type='button';b.onclick=fn;return b;
  };
  const wrap=(nodes,cls,tag='div')=>{
    const box=n(tag,null,cls);
    nodes[0].before(box);box.append(...nodes);
    return box;
  };
  const source=$('cyCached').parentElement;
  const top=card.querySelector('.card-header');
  top.querySelector('.card-title').textContent='从项目样板生成机构';
  top.append($('cyTarget'));
  const intro=n('section',null,'cy-source');
  const prompt=n('div',null,'cy-source-copy');
  prompt.append(n('h3','读取工程样板与 I/O 点位'),n('p','本地快照适合快速查看。工程有改动时，请从博途重新读取。'));
  source.classList.add('cy-actions');
  $('cyLive').classList.add('btn-primary');
  intro.append(prompt,source);
  top.after(bar,intro,status);
  const hmi=$('hmiCompanionName').closest('details');
  hmi.classList.add('cy-hmi');card.after(hmi);
  // Keep every input mounted when the user switches steps. Only the original controllers
  // set the hidden flags on cyEditor, cyBinding, cyResult and cyApplyPanel.
  const first=wrap([...editor.children].slice(0,[...editor.children].indexOf(binding)),'cy-page','section');
  const second=wrap([binding],'cy-page','section');
  const third=wrap([review],'cy-page','section');
  const fourth=wrap([output],'cy-page','section');
  const pages=[first,second,third,fourth];
  const labels=['选择样板','名称与点位','核对修改','执行结果'];
  const hints=['读取项目并确认模板','填写名称与分配点位','生成预览后可查看','提交后查看写入进度'];
  const steps=pages.map((page,i)=>{
    page.id='cyPage'+(i+1);
    const b=action('',()=>show(i,true));
    b.className='cy-step';
    b.setAttribute('aria-controls',page.id);
    const col=n('span',null,'cy-step-copy');
    col.append(n('strong',labels[i]),n('small',hints[i]));
    b.append(n('span',String(i+1),'cy-number'),col);
    return b;
  });
  bar.replaceChildren(...steps);
  const selected=n('p',null,'cy-selected');
  status.after(selected);
  first.querySelector('h3').textContent='选择宿主与调用实例';
  wrap([$('cyHost').closest('label'),$('cySample').closest('label')],'cy-fields');
  const templates=$('cySave').parentElement;
  templates.classList.add('cy-actions');
  $('cySave').classList.add('btn-primary');
  const toBinding=action('继续填写名称与点位',()=>show(1,true),true);
  templates.append(toBinding);
  binding.querySelector('h3').textContent='填写机构信息';
  wrap([$('cyDisplayName').closest('label'),$('cyName').closest('label'),$('cyAlarmLabel')],'cy-fields');
  $('cyAvailability').before(n('h3','分配 I/O 点位'));
  const queue=$('cyBatchPanel');
  queue.prepend(n('strong','批量清单'));
  const safety=$('cyGenerate').nextElementSibling;
  const actions=wrap([$('cyGenerate'),$('cyApply')],'cy-actions');
  actions.before(safety);safety.className='cy-notice';
  $('cyGenerate').classList.add('btn-primary');
  $('cyApply').classList.remove('btn-primary');
  actions.prepend(action('返回样板',()=>show(0,true)));
  review.querySelector('h3').textContent='核对调用和点位修改';
  const endActions=wrap([$('cyApplyPreview'),$('cyDownload'),$('cyDownloadPlan')],'cy-actions');
  endActions.prepend(action('返回修改',()=>show(1,true)));
  endActions.before(n('p','写入时重新检查占用并备份。编译和回读通过后保存整个离线工程，包括其他未保存的改动。不会下载到 PLC。','cy-notice'));
  const end=action('返回选择样板',()=>show(0,true));
  output.append(end);
  const writeBusy=()=>!!window.cylinderApplying && !!$('cyApplyStatus').textContent;
  function available(){
    const ready=!editor.hidden && !binding.hidden;
    return [true,ready,ready&&!review.hidden,!output.hidden];
  }
  let active=0, enabled=available(), lastWrite=false;
  function show(i,scroll=false){
    if(!enabled[i])return;
    active=i;
    for(const [j,page] of pages.entries()){
      page.hidden=j!==active;
      const b=steps[j];
      b.disabled=!enabled[j];
      b.title=b.disabled?hints[j]:labels[j];
      if(j===active)b.setAttribute('aria-current','step');else b.removeAttribute('aria-current');
      b.classList.toggle('cy-done',j<active && enabled[j] && enabled[j+1] && j<2);
    }
    const empty=editor.hidden && active===0;
    intro.hidden=active!==0;
    intro.classList.toggle('cy-empty',empty);
    prompt.hidden=!empty;
    status.hidden=active===3;
    toBinding.hidden=!enabled[1];
    $('cySave').classList.toggle('btn-primary',!enabled[1]);
    selected.hidden=active!==1 && active!==2;
    if(!selected.hidden)selected.textContent='当前样板　'+[$('cyHost').selectedOptions[0]?.textContent,$('cySample').selectedOptions[0]?.textContent].filter(Boolean).join('　/　');
    end.disabled=!!window.cylinderApplying;
    const sourceMissing=!window.cylinderIoState?.().target?.plc_name;
    const noRead=!!$('cyLive').disabled;
    const reason=sourceMissing?'请先在控制中心选择工程和 PLC。':window.cylinderApplying?'当前工程任务正在执行。':'读取进行中或尚未确认工程与 PLC。';
    for(const button of [$('cyCached'),$('cyLive')])button.title=noRead?reason:'';
    if(scroll&&tab.classList.contains('active')){
      bar.scrollIntoView({block:'start',behavior:'instant'});
      steps[i].focus({preventScroll:true});
    }
  }
  function sync(records=[]){
    const was=enabled, now=available(), writing=writeBusy();
    enabled=now;
    const previewed=records.some(r=>r.target===review && r.attributeName==='hidden') && now[2];
    let next=active;
    if(writing && !lastWrite && now[3])next=3;
    else if(!now[active])next=now[1]?1:0;
    else if(active!==3 && previewed)next=2;
    else if(active===0 && !was[1] && now[1])next=1;
    lastWrite=writing;
    show(next,next!==active && tab.classList.contains('active'));
  }
  const changes=new MutationObserver(sync);
  for(const e of [editor,binding,review,output,$('cyLive')])changes.observe(e,{attributes:true,attributeFilter:['hidden','disabled']});
  changes.observe($('cyApplyStatus'),{childList:true});
  window.addEventListener('cylinder-job-finished',()=>queueMicrotask(()=>{enabled=available();if(enabled[3])show(3);}));
  window.addEventListener('bridge-tab-change',e=>{if(e.detail==='cylinder')sync();});
  show(writeBusy() && enabled[3]?3:enabled[1]?1:0);
})();
