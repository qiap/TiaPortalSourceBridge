(() => {
  'use strict';
  const {n,$,section}=window.WorkbenchUI, bridge=window.BridgeUI;
  const panel=section('programmingPreferences','PLC 编程偏好',$('tab-dashboard'));
  const form=n('form',null,'workspace-form'),status=n('p','','workspace-note');
  const origin=n('p','','workspace-note'), language=n('select'), raw=n('input'), placement=n('select');
  const save=n('button','保存偏好','btn btn-primary'), reload=n('button','读取当前偏好','btn');
  const details=n('details'), summary=n('summary','配置默认语言与程序位置');
  details.append(summary);panel.append(details);
  const row=n('div',null,'workspace-form-row');
  function field(text,control) {
    const label=n('label',text);control.setAttribute('aria-label',text);label.append(control);row.append(label);return label;
  }
  field('默认编程语言',language);const custom=field('原生语言标识',raw);custom.hidden=true;
  raw.maxLength=40;raw.placeholder='例如工程块属性中的语言标识';
  field('新逻辑的位置',placement);
  for(const [id,text] of [['project','沿用工程结构'],['main_ob1','直接编写在 Main [OB1]'],['fb_fc_ob','FB 或 FC，由 Main [OB1] 调用'],['fb_ob','FB，由 Main [OB1] 调用'],['fc_ob','FC，由 Main [OB1] 调用']])
    placement.add(new Option(text,id));
  const action=n('div',null,'workspace-toolbar');save.type='submit';reload.type='button';
  action.append(save,reload);form.append(row,origin,action);details.append(n('p','本机默认值用于新任务中未指定的选项。已有块沿用原语言，用户明确指定的语言与位置优先。'),form,status);
  const help=n('details'), siemens=n('a','西门子 STEP 7 工程选件');
  siemens.href='https://docs.tia.siemens.cloud/r/en-us/v20/system-overview-tia-portal/options-for-step-7-engineering-system';
  siemens.target='_blank';siemens.rel='noopener noreferrer';
  help.append(n('summary','专用工具链与语言标识'),n('p','CFC 使用图表选件。Safety 语言需要 F-CPU 和安全工程环境。ProDiag 用于过程监控块。ODK/MFP 的 C/C++ 使用专用 SDK；迁移 HiGraph 项目时请核对原工程与目标编辑器。可在“自定义工程原生标识”中保存专用标识。'),siemens);
  details.append(help);
  status.setAttribute('role','status');
  const labels={LAD:'LAD · 梯形图 / KOP',FBD:'FBD · 功能块图 / FUP',SCL:'SCL · 结构化控制语言 / S7-SCL',STL:'STL · 语句表 / AWL',GRAPH:'GRAPH · 顺序功能图 / S7-GRAPH',CEM:'CEM · 因果矩阵',CFC:'CFC · 连续功能图（选件）',ProDiag:'ProDiag · 监控功能块',ProDiag_OB:'ProDiag_OB · 诊断组织块',S7_PDIAG:'S7_PDIAG · 诊断块'};
  const specialty=id=>id.startsWith('F_')?'Safety 专用对象':id==='CFC'||id==='SFC'?'图表与选件':['ProDiag','ProDiag_OB','S7_PDIAG'].includes(id)?'诊断对象':null;
  const binding=()=>{
    const t=bridge.target();
    return (t.project_path&&t.plc_name&&t.target_token)?t:{};
  };
  let scope='',generation=0,revision=null,busy=false,dirty=false;
  function sync() {
    custom.hidden=language.value!=='custom';
    for(const control of [language,raw,placement])control.disabled=busy||revision===null;
    save.disabled=busy||!dirty||revision===null||(language.value==='custom'&&!raw.value.trim());
    reload.disabled=busy;
  }
  function renderLanguages(result) {
    language.replaceChildren(new Option('沿用工程或现有块语言','project'));
    const groups=new Map();
    for(const entry of result.choices) {
      const group=entry.in_project?'当前 PLC 索引中出现':specialty(entry.id)||(labels[entry.id]?'编程语言':'其他原生块语言');
      if(!groups.has(group)){const opt=n('optgroup');opt.label=group;groups.set(group,opt);language.append(opt);}
      const evidence=entry.in_project?' · 工程已见':result.sdk_available?(entry.in_sdk?' · SDK 标识':' · 当前 SDK 未列出'):'';
      groups.get(group).append(new Option((labels[entry.id]||entry.id)+evidence,entry.id));
    }
    language.add(new Option('自定义工程原生标识…','custom'));
    const pref=result.preferences;
    language.value=[...language.options].some(o=>o.value===pref.language&&o.value!=='custom')?pref.language:'custom';
    raw.value=language.value==='custom'?pref.language:'';
    placement.value=pref.placement;
    const native=result.version?(result.sdk_available?result.version+' SDK 枚举已读取。':result.version+' 使用参考语言清单。'):'请选择 PLC 可查看工程索引和 SDK 的语言标识。';
    origin.textContent=[native,'生成前按目标 CPU、块类型及选件核对。Safety、CFC 和诊断对象需对应工作流。',...(result.warnings||[])].join(' ');
  }
  async function load() {
    const ticket=++generation,t=binding(), stamp=JSON.stringify(t);
    scope=stamp;busy=true;revision=null;sync();status.textContent='正在读取本机偏好…';
    try {
      const response=await fetch('/api/io/programming-preferences?'+new URLSearchParams(t),{cache:'no-store'});
      const result=await response.json();if(ticket!==generation||stamp!==JSON.stringify(binding()))return;
      if(!response.ok)throw Error(result.error||'读取偏好失败');
      renderLanguages(result);revision=result.preferences.revision;dirty=false;status.textContent='';
    } catch(e) {if(ticket===generation)status.textContent=e.message;}
    finally {if(ticket===generation){busy=false;sync();}}
  }
  function edited(){dirty=true;status.textContent='有未保存的偏好';sync();}
  language.onchange=placement.onchange=raw.oninput=edited;
  reload.onclick=()=>{if(!dirty||confirm('放弃尚未保存的偏好并重新读取？'))load();};
  details.ontoggle=()=>{if(details.open&&!busy&&revision===null)load();};
  form.onsubmit=async event=>{
    event.preventDefault();if(save.disabled)return;
    const ticket=++generation;busy=true;sync();
    try {
      const response=await fetch('/api/io/programming-preferences',{method:'POST',headers:{'Content-Type':'application/json'},cache:'no-store',body:JSON.stringify({
        language:language.value==='custom'?raw.value.trim():language.value,placement:placement.value,revision
      })});
      const result=await response.json();if(ticket!==generation)return;
      if(!response.ok)throw Error(result.error||'保存失败');
      revision=result.preferences.revision;dirty=false;status.textContent='已保存。MCP 可立即读取最新偏好。';
      const resolved=result.preferences.language;
      if(language.value==='custom'&&[...language.options].some(o=>o.value===resolved))language.value=resolved;
    } catch(e){if(ticket===generation)status.textContent=e.message;}
    finally {if(ticket===generation){busy=false;sync();}}
  };
  bridge.watch(panel.id,()=>{
    const next=JSON.stringify(binding());
    if(scope===next)return;
    scope=next;generation++;busy=false;revision=null;dirty=false;sync();
    if(details.open)load();
  });
  sync();
})();
