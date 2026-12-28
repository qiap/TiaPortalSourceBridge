(() => {
  'use strict';
  const $=id=>document.getElementById(id), n=(tag,text,cls)=>{const e=document.createElement(tag);if(text!=null)e.textContent=text;if(cls)e.className=cls;return e;};
  const css=n('link');css.rel='stylesheet';css.href='/hmi-editor.css';document.head.append(css);
  const panel=n('section',null,'tab-content');panel.id='tab-hmi-editor';document.querySelector('main').append(panel);
  const nav=n('button','HMI 页面编辑','tab-btn');nav.dataset.tab='hmi-editor';nav.onclick=()=>window.switchTab('hmi-editor');document.querySelector('nav.nav-tabs').append(nav);
  // Markup is entirely application-owned. All engineering values use textContent.
  panel.innerHTML=`<div class="he-head"><span id="heTarget" class="he-target">等待选择工程</span><span class="he-mode">V17 · 离线页面编辑</span></div>
  <div class="he-toolbar"><button id="heDevices">读取 HMI 设备</button><label>HMI 设备<select id="heHmi" aria-label="HMI 设备"><option value="">先读取设备</option></select></label><button id="heCatalog">读取页面目录</button><label>画面 / 模板<select id="hePage" aria-label="页面"><option value="">先读取页面目录</option></select></label><button id="heRead" class="he-primary">打开页面</button></div>
  <div class="he-actions he-tracking"><label>任务号 <input id="heJobId" aria-label="HMI 任务号" placeholder="填写任务号或从执行记录选择"></label><button id="heStop" disabled>停止跟踪并保留任务号</button><button id="heCheck" disabled>按任务号继续查询</button></div>
<p id="heStatus" class="he-notice" role="status">选择 V17 工程与 PLC 后，读取 HMI 设备。</p><div id="heProtected" class="he-protected" hidden></div>
  <div class="he-workbench" id="heWorkbench"><aside class="he-library">
    <div class="he-panel-head">画面目录 <span id="hePagesCount" class="he-count">0</span></div>
    <input id="heFindPage" class="he-search" type="search" placeholder="搜索画面、模板或路径" aria-label="搜索画面、模板或路径">
    <fieldset id="heTree" aria-label="画面目录"></fieldset>
    <div class="he-panel-head he-list-title">当前画面控件 <span id="heCount" class="he-count">0</span></div><input id="heSearch" class="he-search" placeholder="搜索控件名称或文字" aria-label="搜索控件"><div id="heControls" class="he-control-list"></div></aside><div class="he-stage"><div class="he-stage-tools"><span id="heCanvasTitle">页面预览</span><label>缩放 <select id="heZoom" class="he-zoom" aria-label="预览缩放"><option value="fit">适应窗口</option><option value="0.5">50%</option><option value="0.75">75%</option><option value="1">100%</option><option value="1.5">150%</option></select></label></div><div id="heCanvasWrap" class="he-canvas-wrap"><div class="he-empty"><strong>先打开一个页面</strong>页面结构、文字和控件位置会显示在这里。此预览不会控制 PLC。</div></div><div class="he-caption">布局示意仅显示控件和文字。实际数值、图片、模板叠加和动态效果需在运行环境中核对。</div></div><aside class="he-inspector"><div class="he-panel-head" id="heInspectorTitle">控件属性</div><div id="heProperties" class="he-props"><p class="he-note">点选画布或左侧列表中的控件。</p></div></aside></div>
  <div class="he-actions"><button id="heUndo">撤销</button><button id="heRedo">重做</button><button id="heDiscard">放弃本地修改</button><button id="heQueueAdd">加入批量待办</button><button id="hePreview" class="he-primary">校验并预览修改</button><span id="heDirty" class="he-draft-count">尚未修改</span></div>
  <section class="he-review"><div id="heQueue"></div><h3>修改核对与写入</h3><div id="heDiff" class="he-diff">没有待写入的修改。</div><label class="he-confirm"><input type="checkbox" id="heConfirm">已核对全部修改，确认此普通页面不含报警视图、诊断视图等不能完整导出的复合控件；同意编译与回读通过后保存整个离线工程。</label><div class="he-actions"><button id="heApply" class="he-primary">写入、编译并保存</button></div><div id="heResult" class="he-result" role="status"></div></section>
  <details class="he-history"><summary>页面编辑执行记录</summary><button id="heHistoryRefresh">刷新记录</button><div id="heHistory"></div></details>`;
  let queue=[],catalog=[],snapshot=null,selected='',draft=new Map(),undo=[],redo=[],plan=null,busy=false,serial=0,scope='',lastJob=null,svg=null,drag=null;
  const target=()=>({project_path:window.currentStatus?.active_project||window.currentStatus?.project_path||'',plc_name:window.currentStatus?.target_plc||'',target_token:window.currentStatus?.target_token||''});
  const targetKey=()=>JSON.stringify(target()), context=()=>({...target(),hmi_name:$('heHmi').value}),contextKey=()=>JSON.stringify(context());
  const message=(s,error=false)=>{$('heStatus').textContent=s;$('heStatus').dataset.tone=error?'error':'normal';};
  const tracking=window.BridgeJobTracking.create($('heJobId'),$('heStop'),message);
  const typeLabels={Button:'按钮',TextField:'文字',IOField:'输入输出框',SymbolicIOField:'文本列表框',Circle:'指示灯 / 圆',Ellipse:'椭圆',Rectangle:'矩形',Line:'线条',GraphicIOField:'图片控件',DateTimeField:'日期时间',Group:'控件组'};
  const fieldLabels={Left:'左侧位置 X',Top:'顶部位置 Y',Width:'宽度',Height:'高度',BackColor:'背景颜色 R, G, B',ForeColor:'前景颜色 R, G, B',BorderWidth:'边框宽度',Text:'文字',TextOff:'松开时文字',TextOn:'按下时文字'};
  const fields=()=>snapshot?.model.controls.flatMap(c=>c.fields)||[], field=key=>fields().find(f=>f.key===key), value=f=>draft.has(f.key)?draft.get(f.key):f.value;
  const safeColor=(s,fallback)=>/^\d{1,3},\s*\d{1,3},\s*\d{1,3}$/.test(s||'')&&s.split(',').every(v=>Number(v)<=255)?'rgb('+s+')':fallback;
  function invalidatePlan(){if(lastJob)lastJob.done=null;plan=null;$('heConfirm').checked=false;$('heResult').textContent='';}
  // Use the original catalog index as the key, including for duplicate page names.
  let drawnCatalog=null;
  function renderTree(){
    if(catalog!==drawnCatalog)$('heFindPage').value='';
    drawnCatalog=catalog;
    const root=$('heTree'),q=$('heFindPage').value.toLowerCase().trim();
    root.replaceChildren();
    const folders=new Map();
    function section(title,parent){
      const d=n('details'); d.open=true; d.append(n('summary',title));
      parent.append(d);return d;
    }
    let total=0;
    catalog.forEach((page,i)=>{
      const kind=page.kind==='screen_templates'?'模板':'画面';
      if(q && ![kind,page.name,page.group_path].join(' ').toLowerCase().includes(q))return;
      let current=root,path='';
      for(const part of [kind,...String(page.group_path||'').split(/[\\/]/).filter(Boolean)]){
        path+='/'+part;
        if(!folders.has(path))folders.set(path,section(part,current));
        current=folders.get(path);
      }
      const b=n('button',page.name,'he-page-item');
      b.type='button';b.dataset.catalog=String(i);b.title=[page.group_path,page.name].filter(Boolean).join('/');
      if(page.protected_page)b.append(n('small','只读'));
      b.onclick=()=>{
        sync();if($('hePage').disabled||catalog[i]!==page)return;
        const select=$('hePage');
        if(select.value!==String(i)){select.value=String(i);select.dispatchEvent(new Event('change'));}
        if(!$('heRead').disabled && !snapshot)$('heRead').click();
      };
      current.append(b);total++;
    });
    $('hePagesCount').textContent=q?total+' / '+catalog.length:String(total);
    if(!total)root.append(n('p',q?'没有匹配的画面':'读取目录后，可从这里打开画面或模板。','he-tree-note'));
    markPage();
  }
  function markPage(){
    const selected=$('hePage').value;
    const old=$('heTree').querySelector('[aria-current="page"]');
    if(old?.dataset.catalog===selected)return;
    old?.removeAttribute('aria-current');
    if(/^\d+$/.test(selected)){
      const b=$('heTree').querySelector('[data-catalog="'+selected+'"]');
      if(b) {
        b.setAttribute('aria-current','page');
        for(let parent=b.parentElement;parent?.tagName==='DETAILS';parent=parent.parentElement)parent.open=true;
      }
    }
  }
  $('heFindPage').oninput=renderTree;
  function canvasPlaceholder(){
    drag=null;svg=null;
    const empty=n('div',null,'he-empty');
    empty.append(n('strong','尚未打开画面'),n('p','读取 HMI 设备与页面目录后，点击左侧画面查看布局。'));
    $('heCanvasWrap').replaceChildren(empty);
    $('heControls').replaceChildren(n('p','打开画面后，可在这里搜索和选择控件。','he-tree-note'));
    $('heCanvasTitle').textContent='画面预览';
    $('heCount').textContent='0';$('heSearch').value='';
  }
  function clearPage(){
    serial++;snapshot=null;selected='';draft.clear();undo=[];redo=[];invalidatePlan();
    $('heProtected').hidden=true;canvasPlaceholder();
    $('heProperties').replaceChildren(n('p','点选控件查看属性。','he-note'));$('heInspectorTitle').textContent='控件属性';
    showDiff();sync();
  }
  function sync(){
    const t=target();if(scope!==targetKey()){scope=targetKey();tracking.reset();$('heHistory').replaceChildren();queue=[];renderQueue();catalog=[];$('heHmi').replaceChildren(new Option('先读取设备',''));$('hePage').replaceChildren(new Option('先读取页面目录',''));lastJob=null;clearPage();message('工程选择已更新，请重新读取 HMI。');}
    const allowed=/\.ap17$/i.test(t.project_path)&&!!t.target_token&&!!t.plc_name,editable=snapshot&&!snapshot.model.read_only;
    $('heTarget').textContent=(t.project_path.split(/[\\/]/).pop()||'未选择工程')+' · '+(t.plc_name||'未选择 PLC');
    $('heDevices').disabled=busy||!allowed||!!draft.size||!!queue.length;$('heCatalog').disabled=busy||!allowed||!!draft.size||!$('heHmi').value;$('heRead').disabled=busy||!allowed||!!draft.size||!$('hePage').value;
    for(const id of ['heHmi','hePage'])$(id).disabled=busy||!!draft.size||(id==='heHmi'&&!!queue.length);
    if(catalog!==drawnCatalog)renderTree();
    $('heTree').disabled=$('hePage').disabled||!allowed;
    $('heTree').title=draft.size?'有未处理的修改，请先加入待办或处理当前草稿。':'';
    markPage();
    $('heQueueAdd').disabled=busy||!editable||!draft.size;$('hePreview').disabled=busy||(!queue.length&&(!editable||!draft.size));$('heApply').disabled=busy||!allowed||!plan||!$('heConfirm').checked; $('heQueue').querySelectorAll('button').forEach(b=>b.disabled=busy);
    $('heUndo').disabled=busy||!undo.length;$('heRedo').disabled=busy||!redo.length;$('heDiscard').disabled=busy||!draft.size;$('heJobId').readOnly=busy;$('heCheck').disabled=busy||!allowed||!$('heJobId').value.trim();$('heHistoryRefresh').disabled=busy||!allowed;
    $('heWorkbench').setAttribute('aria-busy',String(busy));$('heDirty').textContent=draft.size?draft.size+' 项本地修改':'尚未修改';
    $('heProperties').querySelectorAll('input,select,textarea').forEach(e=>e.disabled=busy||!editable);
  }
  function setDraft(changes){undo.push(new Map(draft));if(undo.length>100)undo.shift();redo=[];for(const [key,v] of changes){const f=field(key);if(!f)continue;if(v===f.value)draft.delete(key);else draft.set(key,String(v));}invalidatePlan();render();}
  function showDiff(rows){
    const box=$('heDiff');box.replaceChildren();rows=rows||Array.from(draft,([key,after])=>{const f=field(key),c=snapshot.model.controls.find(c=>c.fields.some(f=>f.key===key));return {control:c?.name,field:f?.label,before:f?.value,after};});
    if(!rows.length){box.textContent='没有待写入的修改。';return;}
    const table=n('table'),head=table.createTHead().insertRow();['页面','控件','属性','修改前','修改后'].forEach(s=>head.append(n('th',s)));const body=table.createTBody();for(const entry of rows){const row=entry.change||entry,tr=body.insertRow();[entry.page||snapshot?.model.name||'',row.control,row.field,row.before,row.after].forEach(s=>tr.append(n('td',s)));}box.append(table);
  }
  function inspector(){
    const c=snapshot?.model.controls.find(c=>c.key===selected),box=$('heProperties');box.replaceChildren();$('heInspectorTitle').textContent=c?c.name:'控件属性';
    if(!c){box.append(n('p','在画布或左侧列表中选择控件。','he-note'));return;}
    box.append(n('small',(typeLabels[c.type]||c.type)+(snapshot.model.read_only?' · 只读':''),'he-type'));
    let lastGroup='';

    if(!c.fields.length)box.append(n('p','此控件仅预览，原始内容会保留。','he-note'));
    for(const f of c.fields){const label=n('label'),caption=f.label.split(' · ').map(s=>fieldLabels[s]||s).join(' · ');label.append(n('span',caption));let input;
      const group=['Left','Top','Width','Height'].includes(f.label)?'位置与尺寸':
        f.kind==='text'?'显示文字':['tag','screen','text_list','mode'].includes(f.kind)?'关联与行为':'外观与其他';
      if(group!==lastGroup){box.append(n('h4',group));lastGroup=group;}
      if(group==='位置与尺寸')label.classList.add('he-dimension');
      if(['tag','screen','text_list','mode'].includes(f.kind)){
        input=n('select');let options=f.kind==='tag'?snapshot.tags.filter(t=>t.type&&t.type===snapshot.tags.find(t=>t.name===f.value)?.type).map(t=>t.name):f.kind==='screen'?snapshot.screens:f.kind==='text_list'?snapshot.text_lists:['Input','Output','InOutput'];
        options=[...new Set([f.value,...options])];for(const v of options)input.append(new Option(f.kind==='mode'?({Input:'输入',Output:'只读输出',InOutput:'输入和输出'}[v]||v):v,v));
      }else{input=n(f.kind==='text'?'textarea':'input');if(f.kind==='number'){input.type='number';input.min=['Width','Height'].includes(f.label)?'1':'0';input.max=f.label==='BorderWidth'?'20':'4096';input.step='1';}}
      input.value=value(f);input.dataset.field=f.key;input.setAttribute('aria-label',caption);input.disabled=!!snapshot.model.read_only;input.onchange=()=>setDraft([[f.key,input.value]]);label.append(input);box.append(label);
      if(f.kind==='tag'&&!snapshot.tags.find(t=>t.name===f.value)?.type)box.append(n('p','成员类型尚不能完整核验，此绑定保持原值。','he-note'));
    }
  }
  function select(key){selected=key;render();}
  const NS='http://www.w3.org/2000/svg',snode=(type,attrs)=>{const e=document.createElementNS(NS,type);for(const [key,v]of Object.entries(attrs||{}))e.setAttribute(key,String(v));return e;};
  function canvas(){
    if(!snapshot)return;const model=snapshot.model,wrap=$('heCanvasWrap');svg=snode('svg',{viewBox:`0 0 ${model.width} ${model.height}`,role:'img','aria-label':model.name+' 页面布局预览'});svg.classList.add('he-canvas');
    const chosen=$('heZoom').value,scale=chosen==='fit'?Math.min(1.2,Math.max(.08,(wrap.clientWidth-48)/model.width),Math.max(.08,(wrap.clientHeight-48)/model.height)):Number(chosen);svg.style.width=model.width*scale+'px';svg.style.height=model.height*scale+'px';svg.append(snode('rect',{width:model.width,height:model.height,fill:'#b6b6b6'}));
    for(const c of model.controls){if(c.type==='Group')continue;const attr=(name,fallback)=>{const f=c.fields.find(f=>f.label===name);return f?value(f):fallback;};const x=Number(attr('Left',c.left)),y=Number(attr('Top',c.top)),w=Math.max(1,Number(attr('Width',c.width))),h=Math.max(1,Number(attr('Height',c.height)));if(![x,y,w,h].every(Number.isFinite))continue;
      const g=snode('g',{'data-control':c.key,transform:`translate(${x} ${y})`,tabindex:0,role:'button','aria-label':c.name});g.onclick=()=>{if(!drag?.moved)select(c.key);};g.onkeydown=e=>{if(e.key==='Enter'||e.key===' '){e.preventDefault();select(c.key);}};
      const fill=safeColor(attr('BackColor',c.back_color),c.type==='TextField'?'transparent':'#d2d2d2'),stroke=selected===c.key?'#06b6d4':'#727f91';
      if(['Circle','Ellipse'].includes(c.type))g.append(snode('ellipse',{cx:w/2,cy:h/2,rx:w/2,ry:h/2,fill,stroke,'stroke-width':selected===c.key?2:1}));
      else if(c.type==='Line')g.append(snode('line',{x1:c.reverse_x?w:0,y1:c.reverse_y?h:0,x2:c.reverse_x?0:w,y2:c.reverse_y?0:h,stroke,'stroke-width':2}));
      else g.append(snode('rect',{width:w,height:h,rx:c.type==='Button'?2:0,fill,stroke:c.type==='TextField'&&selected!==c.key?'transparent':stroke,'stroke-width':selected===c.key?2:1}));
      const textField=c.fields.find(f=>f.kind==='text'),binding=c.fields.find(f=>f.kind==='tag'),text=textField?value(textField):c.text||(['IOField','SymbolicIOField'].includes(c.type)?(binding?'['+value(binding)+']':'输入输出框'):c.type==='GraphicIOField'?'[图片]':c.type==='DateTimeField'?'日期 / 时间':'');
      if(text){const clip=snode('clipPath',{id:'heClip'+model.controls.indexOf(c)});clip.append(snode('rect',{width:w,height:h}));g.append(clip);const label=snode('text',{x:Math.min(6,w/8),y:Math.min(h-2,Math.max(12,h/2+4)),'font-size':Math.min(13,Math.max(8,h*.55)),fill:safeColor(attr('ForeColor',c.fore_color),'#172033'),'clip-path':'url(#heClip'+model.controls.indexOf(c)+')'});label.textContent=text.replace(/\s+/g,' ');g.append(label);}
      g.onpointerdown=e=>{if(e.button!==0||busy||model.read_only||!c.editable)return;const left=c.fields.find(f=>f.label==='Left'),top=c.fields.find(f=>f.label==='Top');if(!left||!top)return;const box=svg.getBoundingClientRect();drag={key:c.key,left,top,x,y,px:e.clientX,py:e.clientY,ratio:model.width/box.width,g,moved:false};svg.setPointerCapture(e.pointerId);};svg.append(g);
    }
    svg.onpointermove=e=>{if(!drag)return;const dx=(e.clientX-drag.px)*drag.ratio,dy=(e.clientY-drag.py)*drag.ratio;if(Math.abs(dx)+Math.abs(dy)<3&&!drag.moved)return;drag.moved=true;drag.nx=Math.max(0,Math.min(4096,Math.round(drag.x+dx)));drag.ny=Math.max(0,Math.min(4096,Math.round(drag.y+dy)));drag.g.setAttribute('transform',`translate(${drag.nx} ${drag.ny})`);};
    svg.onpointerup=()=>{const d=drag;drag=null;if(d?.moved){selected=d.key;setDraft([[d.left.key,String(d.nx)],[d.top.key,String(d.ny)]]);}};svg.onpointercancel=()=>{drag=null;canvas();};wrap.replaceChildren(svg);
  }
  function render(){if(!snapshot)return;$('heCount').textContent=snapshot.model.controls.length;$('heCanvasTitle').textContent=snapshot.model.name+' · '+snapshot.model.width+' × '+snapshot.model.height;const list=$('heControls'),q=$('heSearch').value.toLowerCase();list.replaceChildren();for(const c of snapshot.model.controls){if(![c.name,c.text,c.type,typeLabels[c.type],...c.fields.filter(f=>f.kind==='text'||f.kind==='tag').map(value)].join(' ').toLowerCase().includes(q))continue;const b=n('button',c.name,'he-control');b.setAttribute('aria-pressed',String(c.key===selected));b.append(n('small',typeLabels[c.type]||c.type));b.onclick=()=>select(c.key);list.append(b);}if(!list.children.length)list.append(n('p',q?'没有匹配的控件':'当前画面没有可列出的控件。','he-tree-note'));const protectedBox=$('heProtected');protectedBox.hidden=!snapshot.model.read_only;protectedBox.textContent=snapshot.model.reasons.join(' ');canvas();inspector();showDiff();sync();}
  async function request(action,body,ctx=context(),signal){const r=await fetch('/api/io/hmi-editor/'+action,{signal,method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({...ctx,...body})});const data=await r.json();if(!r.ok)throw Error(data.error||'请求失败');return data;}
  const labels={catalog:'读取目录',read:'读取页面',preview:'校验修改',preview_batch:'校验批量修改',apply:'写入页面'},phases={checking:'核对最新页面与依赖',importing:'备份、导入与初次回读',compiling:'编译 HMI',verifying:'编译后回读核对',saving:'保存工程',completed:'已完成'};
  function showResult(data){const lines=[];if(data.unchanged)lines.push('内容无变化，已跳过导入、编译和保存。');if(data.stage_ms)lines.push('阶段耗时：'+Object.entries(data.stage_ms).filter(([k])=>k!=='completed').map(([k,v])=>(phases[k]||k)+' '+(v/1000).toFixed(1)+' 秒').join(' · '));if(data.error)lines.push(data.error);if(data.import_result)lines.push('导入：成功 '+data.import_result.success_count+' 项，失败 '+data.import_result.failure_count+' 项');if('compiled'in data&&!data.unchanged)lines.push('编译：'+(data.compiled?'已完成，错误 '+data.error_count+'，警告 '+data.warning_count:'未完成'));if('verified'in data)lines.push('回读核对：'+(data.verified?'修改字段一致':'尚未确认'));if('saved'in data&&!data.unchanged)lines.push('工程保存：'+(data.saved?'已保存':'未保存'));for(const item of data.import_result?.items||[]){if(item.backup)lines.push((item.name||'页面')+'备份：'+item.backup);if(item.error)lines.push((item.name||'页面')+'：'+item.error);if(item.may_have_changed)lines.push((item.name||'页面')+'可能已改变，尚未确认恢复。');}for(const issue of data.import_result?.preflight?.issues||[])lines.push('预检查：'+JSON.stringify(issue));for(const diff of data.verification_differences||[])lines.push('回读差异：'+JSON.stringify(diff));if(data.import_result?.native_error)lines.push(data.import_result.native_error);$('heResult').textContent=lines.join('\n');}
  function progress(job,result){
    const phase=phases[result.state];
    const started=Date.parse(result.data?.phase_started_utc);
    const elapsed=Number.isFinite(started)?' · 本阶段 '+Math.max(0,Math.round((Date.now()-started)/1000))+' 秒':'';
    message(phase?phase+'，仍在等待'+elapsed+'…':(labels[job.action]||'任务')+'进行中，请等待结果…');
    if(result.data?.stage_ms)showResult(result.data);
  }
  async function follow(job,valid){
    const result=await tracking.observe({
      id:job.id,valid,interval:1200,
      read:(job_id,signal)=>request('status',{job_id},job.context,signal),
      progress:r=>progress(job,r)
    });
    if(!valid()||!result)return;
    // Only finish the original UI operation once, and never overwrite a newer draft.
    const done=job.done;
    job.done=null;
    if(result.state!=='completed'){
      showResult(result.data||result);
      message(result.error||result.data?.error||'结果未完整确认，请检查执行记录。',true);
    }else if(done)await done(result.data);
    else{showResult(result.data||result);message('已取得任务结果。');}
  }
  async function run(action,body,done){
    sync();if(busy)return;
    busy=true;sync();
    const ticket=++serial,ctx=context(),key=contextKey();
    const valid=()=>ticket===serial&&key===contextKey();
    try{
      message((labels[action]||'操作')+'中…');
      const accepted=await request(action,body,ctx);
      if(!valid())return;
      lastJob={id:accepted.job_id,context:ctx,action,done};
      await follow(lastJob,valid);
    }catch(e){if(valid())message(e.message,true);}
    finally{busy=false;sync();}
  }
  $('heDevices').onclick=()=>{$('heHmi').value='';catalog=[];$('hePage').replaceChildren(new Option('先读取页面目录',''));clearPage();run('catalog',{},data=>{$('heHmi').replaceChildren(new Option('选择 HMI',''),...(data.hmis||[]).map(v=>new Option(v,v)));message('已读取 HMI 设备，请选择设备。');});};
  $('heCatalog').onclick=()=>run('catalog',{},data=>{catalog=data.objects||[];$('hePage').replaceChildren(new Option('选择页面',''),...catalog.map((p,i)=>new Option((p.kind==='screen_templates'?'模板 · ':'')+(p.group_path?p.group_path+'/':'')+p.name+(p.protected_page?' · 只读':''),String(i))));message('已读取 '+catalog.length+' 个页面与模板。');});
  $('heRead').onclick=()=>{if(draft.size){message('请先写入或放弃本地修改，再重新读取页面。',true);return;}const p=catalog[Number($('hePage').value)];if(!p)return;clearPage();run('read',p,data=>{snapshot=data;render();message(data.model.read_only?'此页面只读，特殊控件不会被覆盖。':'页面已读取。点选控件编辑，拖动调整位置。');});};
  $('heHmi').onchange=()=>{tracking.reset();lastJob=null;$('heHistory').replaceChildren();catalog=[];$('hePage').replaceChildren(new Option('先读取页面目录',''));clearPage();};$('hePage').onchange=()=>{if(draft.size){message('当前页面还有本地修改；可先核对写入，或点击放弃。');}else clearPage();};
  $('heSearch').oninput=()=>render();$('heZoom').onchange=canvas;$('heConfirm').onchange=sync;
  $('heUndo').onclick=()=>{if(!undo.length)return;redo.push(new Map(draft));draft=undo.pop();invalidatePlan();render();};$('heRedo').onclick=()=>{if(!redo.length)return;undo.push(new Map(draft));draft=redo.pop();invalidatePlan();render();};$('heDiscard').onclick=()=>{undo.push(new Map(draft));draft.clear();redo=[];invalidatePlan();render();};
  const changes=()=>JSON.stringify(Array.from(draft,([key,value])=>({key,value})));
  function renderQueue(){const box=$('heQueue');box.replaceChildren();if(!queue.length)return;box.append(n('p','批量待办：'+queue.length+' / 20 个页面。全部核对后统一导入、编译并保存。'));queue.forEach((item,i)=>{const row=n('div',null,'he-actions');row.append(n('span',item.name+' · '+JSON.parse(item.changes_json).length+' 项修改'));const remove=n('button','移除');remove.onclick=()=>{queue.splice(i,1);invalidatePlan();renderQueue();sync();};row.append(remove);box.append(row);});}
  function pendingPages(){const pages=queue.map(p=>({...p}));if(draft.size){const page={snapshot_id:snapshot.snapshot_id,name:snapshot.model.name,changes_json:changes()},i=pages.findIndex(p=>p.name===page.name);if(i>=0)throw Error('此页面已加入待办；请先移除原待办再重新编辑。');pages.push(page);}if(pages.length>20)throw Error('每批最多 20 个页面。');return pages;}
  $('heQueueAdd').onclick=()=>{try{queue=pendingPages();draft.clear();undo=[];redo=[];clearPage();renderQueue();sync();message('已加入批量待办，可以打开其他页面继续编辑。');}catch(e){message(e.message,true);}};
  $('hePreview').onclick=()=>{let pages;try{pages=pendingPages();}catch(e){message(e.message,true);return;}invalidatePlan();const batch=queue.length>0;run(batch?'preview_batch':'preview',batch?{pages_json:JSON.stringify(pages.map(({snapshot_id,changes_json})=>({snapshot_id,changes_json})))}:{snapshot_id:snapshot.snapshot_id,changes_json:changes()},data=>{plan=data;showDiff(data.differences);message('快照校验通过，请核对全部页面差异；写入前会检查最新工程。');$('heResult').textContent=['方案已准备，尚未写入博途。',...(data.preflight?.warnings||[])].join('\n');sync();});};
  $('heApply').onclick=()=>{sync();if($('heApply').disabled)return;const selectedPlan=plan;plan=null;$('heConfirm').checked=false;run('apply',{id:selectedPlan.id,fingerprint:selectedPlan.fingerprint,confirm:true,complete_screen_confirm:true},data=>{showResult(data);queue=[];renderQueue();snapshot=null;selected='';draft.clear();undo=[];redo=[];canvasPlaceholder();$('heInspectorTitle').textContent='控件属性';$('heProperties').replaceChildren(n('p','写入完成。请重新打开页面，取得新的可编辑快照。','he-note'));message(data.unchanged?'内容无变化，已跳过写入、编译和保存。':'页面已写入、编译、回读并保存。可重新打开查看。');});};
  $('heJobId').oninput=sync;
  $('heCheck').onclick=async()=>{
    sync();if($('heCheck').disabled)return;
    const id=$('heJobId').value.trim();
    // A history row has a recorded HMI name even if the device list is not open.
    const job=lastJob?.id===id?lastJob:{id,context:context()};
    const key=contextKey(),ticket=++serial;
    const valid=()=>ticket===serial&&key===contextKey();
    busy=true;sync();message('正在按任务号查询，不会重新提交。');
    try{await follow(job,valid);}
    catch(e){if(valid())message(e.message,true);}
    finally{busy=false;sync();}
  };
  $('heHistoryRefresh').onclick=async()=>{const ctx=context(),key=contextKey();try{const result=await request('recent',{},ctx);if(busy||key!==contextKey())return;const box=$('heHistory');box.replaceChildren();for(const row of result.jobs||[]){const div=n('div',null,'he-history-row');div.append(n('span',(labels[row.action]||row.action)+' · '+(row.name||row.hmi_name||'设备目录')+' · '+new Date(row.created_utc).toLocaleString()));const b=n('button','查看结果');b.onclick=()=>{if(busy||key!==contextKey())return;$('heJobId').value=row.job_id;lastJob={id:row.job_id,context:{...ctx,hmi_name:row.hmi_name},action:row.action};sync();$('heCheck').click();};div.append(b);box.append(div);}if(!box.children.length)box.textContent='暂无当前目标的执行记录。';}catch(e){if(!busy&&key===contextKey())message(e.message,true);}};
  new ResizeObserver(()=>{if(snapshot&&!drag)canvas();}).observe($('heCanvasWrap'));
  if(window.BridgeUI)window.BridgeUI.watch('heDevices',sync);else setInterval(sync,750);
  window.addEventListener('bridge-tab-change',e=>{if(e.detail==='hmi-editor'){sync();if(snapshot)canvas();}});sync();
})();
