(() => {
  'use strict';
  const {n, $, table} = window.WorkbenchUI;
  const {target, watch} = window.BridgeUI;
  const types = ['bool','int','dint','udint','real','time'];
  const numberTypes = ['int','dint','udint'];
  const terminal = new Set(['completed','stopped','failed','blocked','cancelled','rejected']);
  const storeKey = 'tia-graph-test-run-v1';
  let scope = '', generation = 0, busy = false, plan = null, revision = '', saved = false, dirty = false;
  let instances = [], route = [], run = null, timer = 0, requestId = 0;
  let loadedSource = {};
  const key = () => JSON.stringify(target());
  const selected = () => plan?.steps.find(s => String(s.number) === $('gtStepList').value);
  const activeRun = () => run && !run.finished;
  const message = text => { $('gtNotice').textContent = text; };
  function options(control, rows, value) {
    control.replaceChildren(...rows.map(([v,label]) => new Option(label, String(v))));
    if (value != null && rows.some(([v]) => String(v) === String(value))) control.value = String(value);
  }
  function setStatus(result) {
    const box = $('gtRunResult'), rows = result.conditions || [];
    const states = {running:'执行中',completed:'已抵达',failed:'运行失败',stopped:'已停止',blocked:'前置条件未满足',unknown:'状态待核对',stopping:'正在停止'};
    box.replaceChildren(n('h4',states[result.state] || '任务状态待核对'));
    if (run) box.append(n('p',[run.block,run.instance].filter(Boolean).join(' · ')));
    const step = v => v == null ? '未读到' : 'S' + v;
    box.append(n('p','当前步 ' + step(result.current_step) + ' → 目标步 ' + step(result.target_step ?? run?.targetStep)));
    if (result.message || result.error) box.append(n('p',result.message || result.error));
    if (rows.length) {
      const value = v => v == null ? '未知' : String(v);
      const t = table(['条件作用','观察变量','期望值','实际值','状态'],rows.map(c => [
        c.description || c.symbol || '待说明', c.tag || c.symbol, (c.expected_tag ? c.expected_tag+' = ' : '')+value(c.expected), value(c.actual),
        c.met === true ? '已满足' : c.actual == null || c.met == null ? '未知' : '未满足'
      ]));
      t.querySelectorAll('tbody tr').forEach((tr,i) => { if (rows[i].met !== true) tr.lastElementChild.classList.add('gt-missing'); });
      box.append(t);
    }
  }
  function persistRun() {
    try { if (run) sessionStorage.setItem(storeKey+run.scope,JSON.stringify(run)); } catch (_) {}
  }
  function clearPlan() {
    plan = null; saved = false; dirty = false; revision = ''; route = [];
    $('gtWorkspace').hidden = true; $('gtConfirm').checked = false;
    $('gtEdges').replaceChildren(); $('gtStepList').replaceChildren();
  }
  function versionSupported() {
    const t=target();
    return /\.(ap|als)17$/i.test(t.project_path) && !!t.plc_name && !!t.target_token;
  }
  function instanceProblem() {
    const name=$('gtInstance').value.trim(), inst=instances.find(i => i.instance_name===name);
    if (!name) return '请选择处于 RUN 的本机 Softbus 实例。';
    if (inst && (String(inst.communication).toLowerCase() !== 'softbus' || String(inst.state).toLowerCase() !== 'run'))
      return name+' 当前为 '+inst.communication+' / '+inst.state+'，需要 Softbus / RUN。';
    return '';
  }
  function sync() {
    const working = busy || !!activeRun();
    $('gtSnapshot').disabled = working || !$('gtSnapshot').value;
    $('gtBlock').disabled = working || !$('gtBlock').value;
    $('gtSequence').disabled = working || !$('gtSequence').options.length;
    $('gtCapture').disabled = $('gtRefresh').disabled = working || !versionSupported();
    $('gtReload').disabled = working || !plan;
    $('gtSave').disabled = working || !plan || (saved && !dirty);
    $('gtStop').disabled = busy || !activeRun();
    $('gtStop').hidden = !activeRun();
    $('gtControls').hidden = !plan && !run;
    $('gtRun').hidden = !plan;
    $('gtQuery').hidden = !run || (run.finished && plan != null);
    $('gtQuery').disabled = busy || !run;
    $('gtRun').disabled = working || !versionSupported() || !selected() || !saved || dirty ||
      !plan.active_tag?.trim() || !!plan.topology_warning || !!instanceProblem() || !$('gtConfirm').checked;
    for (const id of ['gtStepList','gtActiveTag','gtActiveType','gtInstance','gtConfirm','gtRouteEdge','gtRouteAdd','gtRouteClear','gtStepNotes'])
      $(id).disabled = working;
    $('gtEdges').inert=working;
    $('gtSaveState').textContent = dirty ? '有未保存的修改' : saved ? (plan.active_tag?.trim() ? '配置已保存' : '配置已保存，运行前请填写活动步号变量。') : plan ? '请核对并保存测试条件' : '';
    $('gtWorkspace').hidden = !plan;
    $('gtInstanceStatus').textContent = instanceProblem() || '运行前将核对实例归属、CPU 状态和变量。';
  }
  function changeScope() {
    if (scope === key()) { sync(); return; }
    generation++; requestId++; scope=key(); busy=false; clearTimeout(timer); run=null; clearPlan();
    for (const id of ['gtSnapshot','gtBlock','gtSequence','gtRunResult']) $(id).replaceChildren();
    $('gtIndex').hidden=true; $('gtInstance').value='';
    message(versionSupported() ? '从已归档快照读取流程，或从当前 PLC 索引生成快照。' : '请选择 V17 工程与 PLC。');
    try {
      const old=JSON.parse(sessionStorage.getItem(storeKey+scope));
      if (old && !old.finished && old.scope===scope) {
        run=old; message('正在查询上次提交的仿真任务。'); poll(old);
      }
    } catch (_) {}
    sync();
  }
  function modified() { dirty=true; $('gtConfirm').checked=false; sync(); }
  function acceptedDiscard() { return !dirty || window.confirm('当前测试条件尚未保存，放弃修改并重新读取？'); }
  async function api(path, body, binding=target(), get=false) {
    const address='/api/io/'+path+(get?'?'+new URLSearchParams(binding):'');
    const response=await fetch(address,get?{cache:'no-store'}:{method:'POST',cache:'no-store',headers:{'Content-Type':'application/json'},body:JSON.stringify({...binding,...body})});
    const data=await response.json();
    if(!response.ok || data.error && !data.state) {
      const e=Error(data.error || data.message || '请求失败'); e.http=response.status; throw e;
    }
    return data;
  }
  async function work(fn) {
    if (busy) return;
    const ticket=++generation,k=key(),valid=()=>ticket===generation && scope===k && key()===k;
    busy=true; sync();
    try {await fn(valid);}
    catch(e) {if(valid())message(e.message);}
    finally {if(valid()){busy=false;sync();}}
  }
  function source() {return {id:$('gtSnapshot').value,object_id:$('gtBlock').value,sequence:Number($('gtSequence').value || 0)};}
  function showPlan(data) {
    const selectionIds=['gtSnapshot','gtBlock','gtSequence'];
    const currentStep=selectionIds.every(id=>loadedSource[id]===$(id).value)?selected()?.number:null;
    plan=data.plan; saved=!!data.saved; revision=data.revision; dirty=false; route=[];
    options($('gtSequence'),Array.from({length:data.sequence_count || 1},(_,i)=>[i,'流程 '+(i+1)]),plan.sequence);
    loadedSource = Object.fromEntries(selectionIds.map(id => [id,$(id).value]));
    options($('gtStepList'),plan.steps.map(s=>[s.number,'S'+s.number+' · '+s.name]),currentStep);
    options($('gtActiveType'),numberTypes.map(t=>[t,t.toUpperCase()]),plan.active_type);
    $('gtActiveTag').value=plan.active_tag || ''; $('gtConfirm').checked=false;
    options($('gtRouteEdge'),plan.edges.map(e=>[e.id,edgeTitle(e)])); drawPath(); drawStep();
    message(plan.topology_warning || (saved ? '已加载这份源码对应的测试配置。' : '已生成条件草稿。核对活动步变量、条件含义与仿真映射后保存。')); sync();
  }
  async function load(valid) {
    const data=await api('graph-test/load',source());
    if(valid())showPlan(data);
  }
  async function blocks(valid) {
    const rows=await api('review/graph-list',{id:$('gtSnapshot').value});
    if(!valid())return;
    clearPlan(); options($('gtBlock'),rows.map(b=>[b.id,[b.unit_name,b.group,b.name].filter(Boolean).join(' / ')]));
    options($('gtSequence'),[[0,'流程 1']]);
    if(rows.length)await load(valid); else message('此快照中没有已归档源码的 GRAPH 块。');
  }
  async function snapshots(valid,preferred) {
    const rows=await api('review/list',{},target(),true); if(!valid())return;
    clearPlan(); $('gtBlock').replaceChildren(); $('gtSequence').replaceChildren();
    options($('gtSnapshot'),rows.map(s=>[s.id,(s.label || s.id)+' · '+s.created_utc]),preferred);
    if(rows.length)await blocks(valid); else message('尚无快照，可从当前工程索引生成。');
  }
  $('gtRefresh').onclick=()=>{if(acceptedDiscard())work(valid=>snapshots(valid,$('gtSnapshot').value));};
  $('gtCapture').onclick=()=>{if(acceptedDiscard())work(async valid=>{
    $('gtIndex').hidden=true;
    try {
      const record=await api('review/capture',{label:'GRAPH 自动流程测试'});
      if(valid())await snapshots(valid,record.id);
    } catch(e) {if(valid())$('gtIndex').hidden=false;throw e;}
  });};
  $('gtIndex').onclick=()=>window.switchTab('index');
  // While the selection is changing the previous plan must never be submitted against a new identity.
  for(const id of ['gtSnapshot','gtBlock','gtSequence']) {
    $(id).onchange=()=>{
      if(!acceptedDiscard()){ $(id).value=loadedSource[id] ?? ''; return; }
      clearPlan();
      if(id!=='gtSequence')$('gtSequence').replaceChildren();
      if(id==='gtSnapshot')$('gtBlock').replaceChildren();
      work(id==='gtSnapshot'?blocks:load);
    };
  }
  $('gtReload').onclick=()=>{if(acceptedDiscard())work(load);};
  $('gtStepList').onchange=()=>{route=[];drawPath();$('gtConfirm').checked=false;drawStep();sync();};
  $('gtActiveTag').oninput=e=>{plan.active_tag=e.target.value;modified();};
  $('gtActiveType').onchange=e=>{plan.active_type=e.target.value;modified();};
  $('gtStepNotes').oninput=e=>{selected().notes=e.target.value;modified();};
  $('gtInstance').oninput=()=>{$('gtConfirm').checked=false;sync();};
  window.addEventListener('bridge-sim-instances',e=>{
    instances=Array.isArray(e.detail)?e.detail:[];
    options($('gtInstances'),instances.map(i=>[i.instance_name,i.instance_name+' · '+i.communication+' / '+i.state]));
    sync();
  });
  $('gtConfirm').onchange=sync;
  function edgeTitle(e) {return 'S'+e.from+' → S'+e.to+' · '+(e.name||e.id);}
  function drawPath() { $('gtRouteText').textContent=route.length?route.map(id=>edgeTitle(plan.edges.find(e=>e.id===id))).join('；'):'自动选取唯一可达路径。'; }
  $('gtRouteAdd').onclick=()=>{
    const e=plan.edges.find(edge=>edge.id===$('gtRouteEdge').value); if(!e)return;
    const previous=plan.edges.find(edge=>edge.id===route.at(-1));
    if(previous && previous.to!==e.from){message('下一段必须从 S'+previous.to+' 开始。');return;}
    route.push(e.id);$('gtConfirm').checked=false;drawPath();sync();
  };
  $('gtRouteClear').onclick=()=>{route=[];$('gtConfirm').checked=false;drawPath();sync();};
  function field(container,label,value,update,choices) {
    const wrap=n('label',label), input=n(choices?'select':'input');
    if(choices)options(input,choices,value);else input.value=value ?? '';
    input.setAttribute('aria-label',label);
    input.addEventListener(choices?'change':'input',()=>{update(input.value);modified();});
    wrap.append(input);container.append(wrap);return input;
  }
  function button(title,action) { const b=n('button',title,'btn');b.type='button';b.onclick=action;return b; }
  const boolChoices=[['true','TRUE'],['false','FALSE']];
  function conditionCard(edge,c,i) {
    const card=n('fieldset');card.append(n('legend',c.symbol || '自定义条件 '+(i+1)));
    const desc=n('div',null,'gt-fields'); card.append(desc);
    field(desc,'条件作用',c.description,v=>{c.description=v;});
    field(desc,'源码信号',c.symbol,v=>{c.symbol=v;});
    const observe=n('div',null,'gt-fields');card.append(observe);
    field(observe,'观察变量',c.tag,v=>{c.tag=v.trim();});
    field(observe,'观察类型',c.type,v=>{c.type=v;c.expected=v==='bool'?true:null;c.expected_tag='';c.expected_symbol='';drawStep();},types.map(t=>[t,t.toUpperCase()]));
    if (c.type==='bool') {
      field(observe,'期望值',c.expected,v=>{c.expected=v==='true';},boolChoices);
    } else if (c.expected_symbol || c.expected_tag) {
      field(observe,'比较变量（实时期望值）',c.expected_tag,v=>{c.expected_tag=v.trim();});
    } else {
      const input=field(observe,'期望值',c.expected,v=>{c.expected=v===''?null:Number(v);});
      input.type='number'; input.step=c.type==='real'?'any':'1';
    }
    field(observe,'满足方式',c.mode,v=>{c.mode=v;drawStep();},[['observe','等待程序或设备'],['feedback','模拟 Bool 反馈']]);
    if(c.mode==='feedback') {
      card.append(n('p','等待本转换的观察条件全部满足，再按延时写入仿真实例的 Bool 输入点。'));
      const feedback=n('div',null,'gt-fields');card.append(feedback);
      field(feedback,'反馈写入变量',c.write_tag,v=>{c.write_tag=v.trim();}).placeholder='输入符号名或 %I0.0';
      field(feedback,'写入值',c.write_value,v=>{c.write_value=v==='true';},boolChoices);
      const delay=field(feedback,'反馈延时 ms',c.delay_ms,v=>{c.delay_ms=v===''?null:Number(v);});
      delay.type='number'; delay.min='0';
    }
    card.append(button('移除此条件',()=>{edge.conditions.splice(i,1);modified();drawStep();}));
    return card;
  }
  function drawStep() {
    const step=selected(), box=$('gtEdges');box.replaceChildren();
    if(!step)return;
    $('gtStepTitle').textContent='S'+step.number+' · '+step.name;
    $('gtStepNotes').value=step.notes || '';
    if(step.source_notes)box.append(n('p',step.source_notes));
    const edges=plan.edges.filter(e=>e.to===step.number);
    if(!edges.length)box.append(n('p','该步没有可配置的进入转换。'));
    for(const e of edges) {
      const section=n('section');section.append(n('h5',edgeTitle(e)),n('code',e.expression));
      if(e.warning)section.append(n('p',e.warning,'evidence-warning'));
      if(e.alternatives?.length) {
        e.alternatives.forEach((branch,index)=>{
          const text=branch.map(c=>c.type==='bool'?(c.expected?'':'NOT ')+c.symbol:c.symbol+' = '+(c.expected_symbol || c.expected)).join(' AND ');
          section.append(button('使用分支 '+(index+1)+' · '+text,()=>{
            if(e.conditions.length && !window.confirm('用该分支替换当前转换的测试条件？'))return;
            const locals=plan.edges.flatMap(edge=>edge.conditions).filter(c=>c.symbol?.startsWith('#') && c.tag);
            e.conditions=branch.map(c=>{
              const item={...c};
              if(!item.tag && item.symbol?.startsWith('#')){
                const matches=[...new Set(locals.filter(x=>x.symbol===item.symbol).map(x=>x.tag))];
                if(matches.length===1)item.tag=matches[0];
              }
              return item;
            });
            modified();drawStep();
          }));
        });
      }
      const time=n('div',null,'gt-fields');section.append(time);
      const timeout=field(time,'转换超时 ms',e.timeout_ms,v=>{e.timeout_ms=v===''?null:Number(v);});
      timeout.type='number'; timeout.min='20'; timeout.max='300000';
      e.conditions.forEach((c,i)=>section.append(conditionCard(e,c,i)));
      section.append(button('添加测试条件',()=>{
        e.conditions.push({symbol:'',description:'',tag:'',type:'bool',expected:true,mode:'observe',write_tag:'',write_value:true,delay_ms:0});modified();drawStep();
      }));box.append(section);
    }
  }
  $('gtSave').onclick=()=>work(async valid=>{
    const data=await api('graph-test/save',{...source(),plan,revision});
    if(!valid())return;revision=data.revision;saved=true;dirty=false;message('测试条件已保存。');
  });
  function binding(task) {return {run_id:task.id,instance_name:task.instance};}
  function validRun(task,ticket) {return task===run && task.scope===key() && ticket===requestId;}
  async function poll(task) {
    if(task!==run||task.scope!==key())return;
    clearTimeout(timer);
    const ticket=++requestId;
    try {
      const result=await api('graph-test/status',binding(task));
      if(!validRun(task,ticket))return;
      setStatus(result);task.finished=terminal.has(result.state);persistRun();sync();
      if(!task.finished && result.state!=='unknown')timer=setTimeout(()=>poll(task),650);
    } catch(e) {
      if(validRun(task,ticket)){message('查询失败：'+e.message+'。可查询原任务。');sync();}
    }
  }
  $('gtQuery').onclick=()=>{if(run)poll(run);};
  $('gtStop').onclick=()=>work(async valid=>{
    const task=run;clearTimeout(timer);requestId++;
    try {
      await api('graph-test/stop',binding(task));
      if(valid() && task===run){message('已请求停止。');poll(task);}
    } catch(e){if(valid() && task===run)poll(task);throw e;}
  });
  $('gtRun').onclick=()=>work(async valid=>{
    const task={id:crypto.randomUUID().replaceAll('-',''),instance:$('gtInstance').value.trim(),block:$('gtBlock').selectedOptions[0]?.textContent,scope:key(),targetStep:selected().number,finished:false};
    run=task;persistRun();$('gtConfirm').checked=false;sync();
    try {
      const result=await api('graph-test/run',{...source(),...binding(task),revision,target:task.targetStep,route:route.slice(),confirm:true});
      if(!valid())return;
      task.id=result.id || task.id;task.finished=terminal.has(result.state);persistRun();setStatus(result);
      if(!task.finished)poll(task);
    } catch(e) {
      if(!valid())return;
      if(e.http>=400 && e.http<500){task.finished=true;persistRun();setStatus({state:'blocked',target_step:task.targetStep,message:e.message});}
      else {message('提交结果待确认，请查询原任务。');poll(task);}
      throw e;
    }
  });
  watch('gtRun',changeScope);
})();
