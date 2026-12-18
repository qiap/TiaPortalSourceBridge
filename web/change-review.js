(() => {
  'use strict';
  const W=window.WorkbenchUI,B=window.BridgeUI;
  if(!W||!B) return;
  const {n,$,button,table,details}=W;
  const host=$('tab-diff'), scope=()=>JSON.stringify(B.target());
  const pane=(id,title)=>{
    const p=W.section(id,title,host);
    p.classList.add('review-pane');
    host.addSubview(title,p);
    return p;
  };
  const approval=pane('changeApproval','AI 变更审批'), lab=pane('ladLab','LAD 离线对照');
  const show=(p)=>{window.switchTab('diff');host.showSubview(p);};
  const block=(cls,...children)=>{const el=n('div',null,cls);el.append(...children);return el;};
  const bar=(...children)=>block('workbench-actions review-actions',...children);
  const note=text=>n('p',text,'workspace-note');
  const status=id=>{const e=note('');e.id=id;e.setAttribute('role','status');return e;};
  const checked=(text,id)=>{
    const label=n('label',null,'review-check'),input=n('input');
    input.type='checkbox';if(id)input.id=id;label.append(input,document.createTextNode(text));return {label,input};
  };
  async function post(action,body) {
    const res=await fetch('/api/io/change-review/'+action,{method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify(body),cache:'no-store'});
    const data=await res.json();
    if(!res.ok||data.error) throw Error(data.error||'请求未完成');
    return data;
  }
  function side(title,values) {
    return block('lad-side',n('span',title,'lad-side-title'),...values.map(v=>n('code',v)));
  }
  const pair=(a,b)=>block('lad-pair',side('改前',a),side('改后',b));
  function diagram(network,other) {
    const nodes=network.drawing;
    if(!nodes?.length || nodes.length>40 || nodes.some(p=>p.from.length>6))return note('此网络请展开元件与连线核对。');
    const svgNS='http://www.w3.org/2000/svg';
    function el(tag,attrs,text){
      const e=document.createElementNS(svgNS,tag);
      for(const [k,v] of Object.entries(attrs))e.setAttribute(k,String(v));
      if(text!=null)e.textContent=text;
      return e;
    }
    // The server supplies a topological order. A pin always points to a preceding
    // node or the left power rail. No pin ordering is inferred from the part UId.
    const positions=new Map(),layers=[];
    for(const node of nodes){
      const col=Math.max(...node.from.map(key=>key==='rail'?0:positions.get(key).col+1));
      const pos={node,col};positions.set(node.id,pos);(layers[col]??=[]).push(pos);
    }
    const width=layers.length*116+32,height=24+Math.max(...layers.map(l=>l.length))*74;
    const svg=el('svg',{viewBox:'0 0 '+width+' '+height,width,height,role:'img',
      'aria-label':'布尔逻辑接线示意图。'+network.formulas.join('。')});
    const group=el('g',{fill:'none',stroke:'currentColor','stroke-width':1.8});
    const highlight=el('g',{});
    svg.append(highlight,group);
    group.append(el('path',{d:'M10 9 V'+(height-9),'stroke-width':3}));
    layers.forEach((items,col)=>items.forEach((pos,row)=>{
      pos.x=74+col*116;pos.y=19+(row+0.5)*(height-24)/items.length;
    }));
    for(const {x,y,node} of positions.values()){
      const fan=node.from.length, wires=[...node.from].sort((a,b)=>(positions.get(a)?.y||y)-(positions.get(b)?.y||y));
      for(const [pin,id] of wires.entries()){
        const prev=positions.get(id);
        const entry=fan===1?y:y-7+14*pin/(fan-1);
        const start=prev?prev.x+23:10,from=prev?prev.y:y;
        group.append(el('path',{d:'M'+start+' '+from+' H'+(x-39)+' V'+entry+' H'+(x-23)}));
      }
    }
    const others=new Map(other?.drawing?.map(node=>[node.id,node])||[]);
    for(const {x,y,node} of positions.values()){
      const previous=others.get(node.id);
      const change=other && (!previous || ['kind','symbol','negated'].some(k=>previous[k]!==node[k]) ||
         node.from.join()!==previous.from.join());
      const icon=el('g',{transform:'translate('+x+' '+y+')',class:change?'changed':'normal'});
      const label=node.symbol||({O:'OR',A:'AND'}[node.kind]+' × '+node.from.length);
      icon.append(el('title',{},node.id+' · '+label));
      if(change)highlight.append(el('rect',{x:x-54,y:y-34,width:108,height:61,rx:6,class:'lad-mark'}));
      const wire=el('g',{fill:'none',stroke:'currentColor','stroke-width':2});
      if(node.kind==='Contact')wire.append(el('path',{d:'M-23 0 H-7 M7 0 H23 M-7 -11 V11 M7 -11 V11'}));
      else if(node.kind==='O'||node.kind==='A'){
        wire.append(el('rect',{x:-23,y:-11,width:46,height:22,rx:4}));
        icon.append(el('text',{x:0,y:4},node.kind==='O'?'≥1':'&'));
      }else{
        wire.append(el('path',{d:'M-23 0 H-15 M-10 -12 Q-21 0 -10 12 M10 -12 Q21 0 10 12 M15 0 H23'}));
        if(node.kind!=='Coil')icon.append(el('text',{x:0,y:4},node.kind==='SCoil'?'S':'R'));
      }
      if(node.negated)wire.append(el('path',{d:'M-12 12 L12 -12'}));
      icon.append(wire,el('text',{x:0,y:-17},label.length>12?label.slice(0,11)+'…':label),
                  el('text',{x:0,y:23,class:'lad-number'},node.id));
      svg.append(icon);
    }
    return block('lad-diagram',svg);
  }
  function delta(changes) {
    const list=n('ul',null,'lad-changes');
    for(const text of changes) list.append(n('li',text));
    return list;
  }
  window.renderLadChanges=(container,data)=>{
    if(!data?.lad?.length) return;
    const summary=n('details',null,'lad-summary');
    summary.open=true;
    summary.append(n('summary','LAD 网络差异与解析提示 · '+data.lad.length+' 项'));
    for(const row of data.lad) {
      const item=n('details');
      item.append(n('summary','NW'+row.number+' · '+(row.error?'无法完整解析':row.changes.length+(row.truncated?'+':'')+' 处变化')));
      if(row.error)item.append(note(row.error));
      else item.append(pair(row.before,row.after),delta(row.changes));
      if(row.truncated)item.append(note('仅展示前 80 项，请核对原文。'));
      summary.append(item);
    }
    container.append(summary);
  };

  // Files are kept in this page. The local service accepts XML values only, never paths.
  const info=status('ladStatus'),editor=block('lad-editor'),output=block('lad-output');
  const file=(id,text)=>{
    const label=n('label',text),el=n('input');el.id=id;el.type='file';el.accept='.xml';el.onchange=resetLab;
    label.append(el);return label;
  };
  const first=file('ladBefore','改前 XML'),second=file('ladAfter','改后 XML（可选）');
  const load=button('ladAnalyze','分析网络',()=>analyze(null),true);
  const sample=button('ladSample','试用示例',()=>analyze('sample'));
  const select=n('select');select.id='ladNetwork';select.setAttribute('aria-label','选择 LAD 网络');select.hidden=true;
  lab.append(note('加载一个块单独试算，或选两份同名 PLC 块 XML 按网络序号对照。只在本机计算，无需连接博途。'),
    block('lad-pair lad-files',first,second),bar(load,sample,select),info,editor,output);
  let sources,model,requestId=0,origin='';
  function resetLab() {
    requestId++; sources=null;model=null;editor.replaceChildren();output.replaceChildren();
    select.hidden=true;info.textContent='';load.disabled=sample.disabled=false;
  }
  async function analyze(input) {
    resetLab();
    const ticket=requestId;load.disabled=sample.disabled=true;
    info.textContent='正在解析 XML…';
    try{
      let files;
      if(input) {
        $('ladBefore').value='';$('ladAfter').value='';
        files=input==='sample'?await post('sample',{}):input;
      } else {
        const a=$('ladBefore').files[0],b=$('ladAfter').files[0];
        if(!a)throw Error('请先选择改前 XML，或试用示例。');
        if(a.size>8388608||b?.size>8388608)throw Error('单个 XML 不得超过 8 MiB。');
        const read=async f=>{const bytes=await f.arrayBuffer(),u=new Uint8Array(bytes);
          const enc=u[0]===255&&u[1]===254?'utf-16le':u[0]===254&&u[1]===255?'utf-16be':'utf-8';
          return new TextDecoder(enc,{fatal:true}).decode(bytes);
        };
        const [before_xml,after_xml]=await Promise.all([read(a),b?read(b):undefined]);
        files={before_xml,after_xml};
      }
      if(ticket!==requestId)return;
      const data=await post('lad',{...files,network:0});
      if(ticket!==requestId)return;
      sources=files;model=data;
      origin=input==='sample'?'示例':input?'审批方案':'本机文件';
      select.replaceChildren(...model.networks.map(row=>new Option('NW'+row.number+'  '+(row.before?.title||row.after?.title||'')+
        (row.error?' · 未覆盖':row.changes?.length?' · 有差异':''),row.number)));
      select.value=String((model.networks.find(row=>row.changes?.length)||model.networks.find(row=>!row.error)||model.networks[0]).number);
      load.disabled=sample.disabled=false;select.hidden=false;drawNetwork();
    } catch(e) {if(ticket===requestId)info.textContent=e.message;}
    finally {if(ticket===requestId)load.disabled=sample.disabled=false;}
  }
  select.onchange=drawNetwork;
  function drawNetwork(){
    requestId++;
    editor.replaceChildren();output.replaceChildren();
    const row=model.networks.find(item=>item.number===Number(select.value));
    info.textContent=origin+' · '+model.block+' · '+model.networks.length+' 个网络，其中 '+model.unsupported+' 个未覆盖。'+model.scope;
    if(!row||row.error){editor.append(n('p',row?.error||'未选择网络','lad-alert'));return;}
    const body=model.compare?pair(row.before.formulas,row.after.formulas):side('当前逻辑',row.before.formulas);
    if(model.compare) {
      body.children[0].append(diagram(row.before,row.after));
      body.children[1].append(diagram(row.after,row.before));
    }else body.append(diagram(row.before));
    editor.append(body,note('布尔接线示意。P 编号按元件在 XML 中的顺序标注，橙色表示与另一侧不同。长变量名可悬停查看。'));
    if(model.compare) editor.append(row.changes.length?delta(row.changes):note('此网络未发现触点、线圈或接线变化。'));
    editor.append(details('元件与连线',model.compare?{改前:row.before,改后:row.after}:row.before));
    const inputs=block('lad-inputs'), switches=new Map();
    const run=button('ladRun','试算当前输入',()=>test('manual'),true);
    const all=button('ladAll','遍历全部组合',()=>test('all'));
    all.disabled=row.inputs.length>10;
    const custom=n('details',null,'advanced-editor'),cases=n('textarea');
    cases.id='ladCases';cases.rows=5;cases.setAttribute('aria-label','自定义布尔用例');
    const values=()=>Object.fromEntries([...switches].map(([k,v])=>[k,v.checked]));
    for(const key of row.inputs){
      const c=checked(key);switches.set(key,c.input);inputs.append(c.label);
    }
    const clear=()=>{requestId++;output.replaceChildren();};
    inputs.onchange=cases.oninput=clear;
    cases.value=JSON.stringify([{label:'用例 1',inputs:values(),expected:{[row.after.outputs[0]]:true}}],null,2);
    custom.append(n('summary','自定义输入与预期输出'),note('每组输入须完整。expected 只校验改后或单块结果，允许省略。'),
      cases,button('ladRunCases','校验用例',()=>test('cases')));
    editor.append(n('h4','输入与线圈原值'),inputs,note('勾选为 TRUE，未勾选为 FALSE。'+(all.disabled?'超过 10 个输入，请指定用例。':'')),bar(run,all),custom);
    async function test(mode) {
      const ticket=++requestId;
      output.replaceChildren(note('正在计算…'));
      try {
        const body={...sources,network:row.number,max_rows:1024};
        if(mode==='manual') body.cases=[{inputs:values()}];
        if(mode==='cases')body.cases=JSON.parse(cases.value);
        const data=await post('lad',body);
        if(ticket===requestId)drawResult(data);
      } catch(e){if(ticket===requestId)output.replaceChildren(n('p',e.message,'lad-alert'));}
    }
  }
  function drawResult(data) {
    const {network:row,compare,rows}=data, filter=checked('只看差异和预期不符','ladOnlyChanges');
    filter.input.checked=!!(data.changed||data.failed);
    const caption='NW'+row.number+' · '+(data.exhaustive?'遍历':'试算')+' '+data.total+' 组'+
      (compare?' · 输出变化 '+data.changed+' 组':'')+' · '+(data.asserted?'预期不符 '+data.failed+' / '+data.asserted:'未设置输出断言');
    const save=button('ladExport','导出结果 JSON',()=>{
      const blob=new Blob([JSON.stringify(data,null,2)],{type:'application/json'});
      const link=n('a');link.download='LAD-NW'+row.number+'.json';link.href=URL.createObjectURL(blob);
      link.click();setTimeout(()=>URL.revokeObjectURL(link.href),2000);
    });
    const wrap=block('lad-table');
    const render=()=>{
      const selected=rows.filter(r=>!filter.input.checked || r.changed.length || r.mismatches.length).sort((a,b)=>a.index-b.index);
      const bits=map=>Object.entries(map).map(([k,v])=>k+'='+(v?'1':'0')).join('  ')||'—';
      const headings=['用例','输入',...(compare?['改前']:[]),compare?'改后':'输出','期望','判定'];
      wrap.replaceChildren();
      let offset=0;
      const more=button('ladMore','再显示 100 组',()=>{
        more.remove();
        wrap.append(table(headings,selected.slice(offset,offset+100).map(c=>[
          c.label,bits(c.inputs),...(compare?[bits(c.before)]:[]),bits(c.after),bits(c.expected),
          n('span',c.mismatches.length?'不符 '+c.mismatches.join('、'):c.changed.length?'变化 '+c.changed.join('、'):
            Object.keys(c.expected).length?'符合预期':compare?'相同':'已计算',c.mismatches.length?'lad-alert':c.changed.length?'lad-highlight':'')
        ])));
        offset+=100;if(offset<selected.length)wrap.append(more);
      });
      if(selected.length)more.click();else wrap.append(note('当前筛选无匹配用例。'));
    };
    filter.input.onchange=render;
    output.replaceChildren(n('h4',caption),bar(filter.label,save),wrap);render();
  }

  const state={pending:'待审批',approved:'已批准',rejected:'已拒绝',consumed:'已使用，需核对执行回执'};
  let epoch=0, bound='', locked=false;
  const list=block('review-list'), detail=block('review-detail'), feedback=status('approvalStatus');
  const pull=button('approvalRefresh','刷新审批列表',()=>reload(),true);
  const policy=checked('此工程和 PLC 对支持的操作要求审批','approvalRequired');
  const settings=button('approvalSet','保存审批设置',async()=>{
    const target=B.target(),required=policy.input.checked;
    if(bound!==scope()||locked)return;
    if(!window.confirm((required?'启用':'关闭')+'审批要求？\n'+target.project_path+'\n'+target.plc_name+
        '\n仅影响支持的预检入口。已有审批方案继续按原记录处理。'))return;
    await change('policy',{required,confirm:true},'审批设置已更新。');
  });
  const policyBox=bar(policy.label,settings);policyBox.hidden=true;
  approval.append(note('仅审查当前工程与 PLC。批准只登记一次性许可，原工具仍须明确确认并复核指纹，审批页不会执行写入。'),
    note('适用于 V16–V20 本机文件导入和受限触点修改，以及 V16–V21 的 GRAPH 补丁。其他工具继续沿用原确认流程。'),
    bar(pull),feedback,policyBox,list,detail);
  function clearReview() {
    epoch++;bound='';locked=false;pull.disabled=false;
    list.replaceChildren();detail.replaceChildren();policyBox.hidden=true;
    feedback.textContent='请选定目标工程与 PLC，刷新审批列表。';
    if(origin==='审批方案') resetLab();
  }
  W.bind(approval,clearReview);
  async function reload(prefix='') {
    if(locked)return;
    const ticket=++epoch, target=B.target(), key=scope();
    if(!target.target_token || !target.plc_name){clearReview();return;}
    bound=key;detail.replaceChildren();list.replaceChildren();policyBox.hidden=true;
    feedback.textContent=prefix+'正在读取审批记录…';
    try{
      const data=await post('list',target);
      if(ticket!==epoch||key!==scope())return;
      policyBox.hidden=false;policy.input.checked=data.required;
      feedback.textContent=prefix+target.project_path+' · '+target.plc_name+' · 最近 '+data.items.length+' 条记录';
      if(!data.items.length){
        list.append(note('暂无记录。在支持的 MCP 预检请求中传入 require_approval=true 即可提交单次审批。'));
        return;
      }
      list.append(table(['提交时间','操作','对象','状态',''],data.items.map((r,i)=>[
        new Date(r.created).toLocaleString(),r.tool,r.blocks.join('、'),state[r.state]||'待核实',
        button('approvalOpen'+i,'查看方案',()=>openReview(r,0))
      ])));
    }catch(e){if(ticket===epoch)feedback.textContent=prefix+e.message;}
  }
  async function change(action,fields,ok) {
    if(locked||bound!==scope())return;
    locked=true;const ticket=++epoch,key=bound;
    detail.replaceChildren();policyBox.hidden=true;pull.disabled=true;
    feedback.textContent='正在登记决定…';
    let message=ok;
    try{
      const r=await post(action,{...B.target(),...fields});
      if(action==='decision' && key===scope()) window.dispatchEvent(new CustomEvent('bridge-review-decision',{detail:r}));
    }
    catch(e){message='未确认结果，请先核对列表。'+e.message+' ';}
    finally{
      if(ticket===epoch&&key===scope()){locked=false;pull.disabled=false;await reload(message);}
      else clearReview();
    }
  }
  async function openReview(r,index){
    if(locked||bound!==scope())return;
    const ticket=++epoch,key=bound, identity={id:r.id,fingerprint:r.fingerprint};
    detail.replaceChildren(note('正在核对审批方案…'));
    try{
      const data=await post('detail',{...B.target(),...identity,index});
      if(ticket!==epoch||key!==scope())return;
      const {review,source,semantic}=data;
      const picker=n('select');picker.setAttribute('aria-label','审批对象');
      picker.append(...review.blocks.map((v,i)=>new Option((i+1)+' / '+review.blocks.length+'  '+v,i)));
      picker.value=String(index);picker.onchange=()=>openReview(review,Number(picker.value));
      const top=bar(picker);
      detail.replaceChildren(n('h4',review.tool+' · '+state[review.state]),note('方案编号 '+review.id),note('审批指纹 '+review.fingerprint),
        note(review.options),top,n('h4',(source.group||'/')+' · '+source.name));
      if(source.before && source.after.includes('FlgNet') && source.before.includes('FlgNet')) {
        top.append(button('approvalToLad','用这组源码离线对照',()=>{show(lab);analyze({before_xml:source.before,after_xml:source.after});}));
      }
      window.renderLadChanges(detail,semantic);
      if(semantic.status==='structural')detail.append(details('结构化变化 · '+semantic.changes.length+' 项',semantic.changes));
      else detail.append(note('请核对源码原文。新增块或非 XML 内容不作结构化比对。'));
      detail.append(details('改前源码',source.before||'新增对象'),details('改后源码',source.after));
      if(review.state!=='pending')return;
      const ack=checked('已核对目标及本方案中的全部 '+review.blocks.length+' 个对象','reviewAck');
      const decide=async approve=>{
        if(ticket!==epoch||key!==scope()||(approve&&!ack.input.checked))return;
        if(!window.confirm((approve?'批准':'拒绝')+'本方案的全部对象？\n'+B.target().plc_name+'\n'+review.id+'\n本次不会执行工程写入。'))return;
        await change('decision',{...identity,approve,confirm:true},approve?'已批准，尚未执行。':'已拒绝。');
      };
      const approve=button('approvalAccept','批准方案',()=>decide(true),true);
      approve.disabled=true;ack.input.onchange=()=>{approve.disabled=!ack.input.checked;};
      detail.append(ack.label,bar(approve,button('approvalReject','拒绝方案',()=>decide(false))));
    }catch(e){if(ticket===epoch)detail.replaceChildren(note(e.message));}
  }
  new MutationObserver(()=>{if(!approval.hidden && !locked)reload();}).observe(approval,{attributes:true,attributeFilter:['hidden']});
  window.openChangeApprovals=()=>show(approval);
})();
