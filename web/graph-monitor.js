(() => {
  'use strict';const el=id=>document.getElementById(id),node=(tag,text)=>{const n=document.createElement(tag);n.textContent=text??'';return n;};
  let data=null,sample=null,received=0,busy=false,generation=0,scope='',bindings=new Map();
  const target=()=>({project_path:window.currentStatus?.active_project||window.currentStatus?.project_path||'',plc_name:window.currentStatus?.target_plc||'',target_token:window.currentStatus?.target_token||''});
  const key=t=>JSON.stringify([t.project_path,t.plc_name]);
  function reset(){generation++;data=null;bindings.clear();el('graphStep').replaceChildren();el('graphBindings').replaceChildren();el('graphConditions').replaceChildren();}
  function sync(){if(scope!==key(target())){scope=key(target());reset();sample=null;el('graphSnapshot').replaceChildren();el('graphBlock').replaceChildren();el('graphStatus').textContent='请选择当前工程的源码快照。';}for(const id of ['graphSnapshots','graphLoad','graphInspect'])el(id).disabled=busy||!target().target_token;el('graphEvaluate').disabled=busy||!data;}
  async function request(action,body){const t=target(),get=action==='list',r=await fetch('/api/io/review/'+action+(get?'?'+new URLSearchParams(t):''),get?{}:{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({...t,...body})});const result=await r.json();if(!r.ok)throw Error(result.error||'读取失败');return result;}
  async function work(fn){sync();if(busy)return;busy=true;sync();const ticket=generation,k=scope;try{await fn(()=>ticket===generation&&k===key(target()));}catch(e){if(ticket===generation)el('graphStatus').textContent=e.message;}finally{busy=false;sync();}}
  el('graphSnapshots').onclick=()=>work(async valid=>{const rows=await request('list');if(!valid())return;reset();el('graphSnapshot').replaceChildren();for(const row of rows){const o=node('option',row.label+' · '+row.created_utc);o.value=row.id;el('graphSnapshot').append(o);}el('graphStatus').textContent=rows.length?'请选择快照。':'尚无源码快照，请在变更审查页保存。';});
  el('graphSnapshot').onchange=()=>{reset();el('graphBlock').replaceChildren();};
  el('graphLoad').onclick=()=>work(async valid=>{const rows=await request('graph-list',{id:el('graphSnapshot').value});if(!valid())return;reset();el('graphBlock').replaceChildren();for(const row of rows){const o=node('option',[row.unit_name,row.group,row.name].filter(Boolean).join(' / '));o.value=row.id;el('graphBlock').append(o);}el('graphStatus').textContent=rows.length+' 个已归档 GRAPH 块。';});
  el('graphBlock').onchange=reset;
  el('graphInspect').onclick=()=>work(async valid=>{const result=await request('graph',{id:el('graphSnapshot').value,object_id:el('graphBlock').value});if(!valid())return;reset();data=result;for(const seq of data.sequences)for(const step of seq.steps){const o=node('option','流程 '+seq.index+' / S'+step.number+' '+step.name);o.value=seq.index+':'+step.number;el('graphStep').append(o);}el('graphStatus').textContent=result.name+' · 源码快照 '+result.created_utc+'；请确认与在线程序一致。';render();});
  function selectedConditions(){if(!data)return[];const [index,number]=el('graphStep').value.split(':'),seq=data.sequences.find(s=>String(s.index)===index),step=seq?.steps.find(s=>s.number===number);if(!step)return[];
    const output=step.conditions.map(c=>({...c,label:c.kind==='Interlock'?'步互锁条件':'步监视条件'})),queue=['Step'+number],seen=new Set(),transitions=new Set();let truncated=false;
    while(queue.length){const id=queue.shift();if(seen.has(id))continue;if(seen.size>=256){truncated=true;break;}seen.add(id);for(const edge of seq.connections.filter(c=>c.from===id)){if(edge.to.startsWith('Transition'))transitions.add(edge.to.slice(10));else if(edge.to.startsWith('Branch'))queue.push(edge.to);}}
    for(const t of seq.transitions.filter(t=>transitions.has(t.number)))output.push({...t,label:'后续转换 T'+t.number+' '+t.name});
    if(truncated)output.push({label:'连接范围',tree:{op:'unknown',reason:'分支遍历超过 256 个节点。'}});if(!transitions.size)output.push({label:'后续转换',tree:{op:'unknown',reason:'未找到可直接追踪的后续转换，不能判定为无条件通过。'}});return output;
  }
  function symbols(tree,result){if(tree?.op==='symbol')result.add(tree.symbol);for(const c of tree?.children||[])symbols(c,result);}
  function render(){const conditions=selectedConditions(),names=new Set();conditions.forEach(c=>symbols(c.tree,names));const box=el('graphBindings');box.replaceChildren(node('p','为每个源码符号填写监测配置中的变量名称，再点击“读取一次”。未绑定、过期或质量不良均显示未知。'));
    for(const name of names){const label=node('label',name+' → '),input=node('input','');input.value=bindings.get(name)||'';input.placeholder='监测变量名称';input.setAttribute('aria-label',name);input.oninput=()=>{bindings.set(name,input.value.trim());evaluate();};label.append(input);const line=node('p','');line.append(label);box.append(line);}evaluate();}
  function value(tree){if(tree.op==='unknown')return null;if(tree.op==='constant')return tree.constant===true;if(tree.op==='symbol'){const v=sample?.values?.[bindings.get(tree.symbol)],stamp=Date.parse(v?.timestamp_utc);return Date.now()-received<=10000&&Number.isFinite(stamp)&&Math.abs(Date.now()-stamp)<=10000&&v?.quality==='good'&&typeof v.value==='boolean'?v.value:null;}const values=(tree.children||[]).map(value);if(values.some(v=>v===null))return null;if(tree.op==='not'&&values.length===1)return !values[0];if(tree.op==='and')return values.length?values.every(Boolean):null;if(tree.op==='or')return values.length?values.some(Boolean):null;return null;}
  function draw(tree){const v=value(tree),box=node('div','');box.style.cssText='margin:6px 0 6px 18px;border-left:2px solid #667080;padding-left:10px';const label=tree.symbol||({and:'串联 AND',or:'并联 OR',not:'常闭 NOT',constant:'电源',unknown:'未解析'}[tree.op]||tree.op);box.append(node('span',(v===null?'⚪ 未知':v?'🟢 TRUE':'🔴 FALSE')+' · '+label+(tree.reason?' · '+tree.reason:'')));for(const c of tree.children||[])box.append(draw(c));return box;}
  function evaluate(){const box=el('graphConditions');box.replaceChildren(node('p','以下只反映所选条件的采样值，不表示步正在活动、可安全运动或真正的卡步根因；各变量可能不在同一扫描周期。'));
    for(const condition of selectedConditions()){const card=node('section','');card.append(node('h4',condition.label),draw(condition.tree));if(condition.xml){const detail=node('details','');detail.append(node('summary','查看原始条件'),node('pre',condition.xml));card.append(detail);}box.append(card);}}
  el('graphStep').onchange=render;el('graphEvaluate').onclick=evaluate;
  window.addEventListener('bridge-monitor-sample',event=>{const detail=event.detail;sample=detail&&key(detail.target||{})===key(target())?detail.sample:null;received=Date.now();if(data&&visible())evaluate();else redraw=true;});
  let redraw=false;
  function visible(){return !document.hidden && el('graphStatus').closest('.tab-content')?.classList.contains('active');}
  (window.BridgeUI || window.DashboardPanels).watch('graphStatus',()=>{
    sync();
    if(!data||!visible())return;
    if(received&&Date.now()-received>10000){received=0;redraw=true;}
    if(redraw){redraw=false;evaluate();}
  });
})();
