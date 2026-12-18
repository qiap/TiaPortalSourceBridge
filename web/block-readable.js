(() => {
  'use strict';const W=window.WorkbenchUI,{n,$,button,field,details,evidence}=W;
  const panel=W.section('blockDetail','程序块详情',$('tab-index'));panel.hidden=true;
  const form=n('div',null,'form-grid');form.append(field('blockReadMode','读取来源','text',[['auto','自动（在线用缓存）'],['cache','仅本地缓存'],['live','仅博途实时导出']]),field('blockReadFormat','展示格式','text',[['readable','结构化可读视图'],['xml','原始源码 / XML']]));panel.append(form);
  const toolbar=n('div',null,'workbench-actions'),note=n('p',null,'workspace-note'),body=n('div');body.id='blockReadBody';note.id='blockReadNotice';
  let selected=null,offset=0,next=null,busy=false,serial=0,searchSerial=0,timer;
  const read=button('blockReadRefresh','读取当前块',()=>load(0),true),prev=button('blockReadPrev','上一批网络',()=>load(Math.max(0,offset-5))),more=button('blockReadNext','下一批网络',()=>load(next));toolbar.append(read,prev,more);panel.append(toolbar,note,body);
  function controls(){read.disabled=busy||!selected;prev.disabled=busy||offset<=0;more.disabled=busy||next==null;$('blockReadMode').disabled=$('blockReadFormat').disabled=busy;}
  function logic(container,value){const stack=[value];let visited=0,opaque=0;while(stack.length&&visited++<10000){const x=stack.pop();if(!x||typeof x!=='object')continue;if(x.boolean_conditions?.length){container.append(n('h4','Bool 条件树'));const pre=n('pre',null,'logic-expression');JSON.stringify(x.boolean_conditions,null,2).split(/(AND|OR|NOT|Coil|SCoil|RCoil)/g).forEach(part=>pre.append(/^(AND|OR|NOT|Coil|SCoil|RCoil)$/.test(part)?n('strong',part):document.createTextNode(part)));container.append(pre);}if(x.opaque||x.raw_xml){opaque++;if(opaque<=200)container.append(details('未覆盖节点 '+(x.anchor||x.kind||''),x.raw_xml||x));}for(const [key,child] of Object.entries(x))if(key!=='raw_xml'&&key!=='boolean_conditions'&&child&&typeof child==='object')stack.push(child);}if(opaque||stack.length)container.classList.add('partial-coverage');if(opaque>200||stack.length)container.append(n('p','局部节点显示达到上限，请查看原始源码。','evidence-warning'));}
  async function load(start){if(!selected||busy)return;busy=true;controls();const ticket=++serial,binding=window.BridgeUI.target(),scope=W.key();body.replaceChildren();note.textContent='正在读取 '+selected.name+'…';
    try{const data=await W.post('block-read',{block_name:selected.name,group_path:selected.group||'/',unit_name:selected.unit_name||'',read_mode:$('blockReadMode').value,format:$('blockReadFormat').value,network_offset:start,network_limit:5},binding);if(ticket!==serial||scope!==W.key())return;
      body.append(evidence(data));
      if(data.source_kind==='index_cache'){
        const hint=data.freshness==='known_stale'?'已过期':data.ok?'未与现场核对':'缺少源码';
        body.append(n('p',[data.engineering_state==='Online'?'博途在线，使用工程快照':'本地工程快照',hint,data.indexed_utc,'仅供分析'].filter(Boolean).join(' · '),'evidence-warning'));
      }
      if(data.ok===false||data.tool_error){note.textContent=[data.error||'读取失败，不代表块已删除。',data.next_action].filter(Boolean).join(' ');next=null;return;}
      offset=start;next=data.view?.next_network_offset??null;note.textContent=selected.name+' · 网络 '+offset+' / '+(data.view?.total_networks??'—');
      if(data.view){if(data.view.coverage==='partial'||data.view.warnings?.length)body.append(n('p','局部覆盖：未覆盖逻辑保留原文，不能视为完整等价程序。 '+(data.view.warnings||[]).join(' '),'evidence-warning'));
        for(const network of data.view.networks||[]){const card=n('section',null,'network-card');card.append(n('h4','网络 '+network.network+' · '+(network.title||'无标题')),n('p',network.comment||''),n('small','CompileUnit: '+network.compile_unit_id));logic(card,network.logic);card.append(details('节点与端口连接',network.logic));body.append(card);}body.append(details('完整可读文本',data.readable_text||''));
      }else body.append(n('pre',data.source||data.xml||'没有返回源码','source-code'));
    }catch(e){if(ticket===serial)note.textContent=e.message;}finally{if(ticket===serial){busy=false;controls();}}}
  const declarations=W.section('indexDeclarations','索引声明',$('tab-index'));
  const copyNote=n('p',null,'workspace-note');
  copyNote.setAttribute('role','status');
  declarations.hidden=true;
  let declarationTicket=0;
  async function showDeclarations(entry,start=0){
    preview.scrollTop=0;
    ++serial;
    busy=false;
    selected=null;
    controls();
    const ticket=++declarationTicket,binding=window.BridgeUI.target(),scope=W.key();
    panel.hidden=true;
    declarations.hidden=false;
    const heading=n('h3',entry.name+' · '+(entry.kind==='plc.type'?'UDT 成员':'变量表声明'));
    declarations.replaceChildren(heading,n('p','正在读取索引声明…'));
    try{
      if(entry.owner!==binding.plc_name)throw Error('此对象属于 '+entry.owner+'，请先切换 PLC。');
      const query=new URLSearchParams({...binding,id:entry.id,hash:entry.content_hash,offset:start});
      const response=await fetch('/api/index/declarations?'+query,{cache:'no-store'});
      const page=await response.json();
      if(ticket!==declarationTicket||scope!==W.key())return;
      if(!response.ok)throw Error(page.error||'索引声明读取失败。');
      const count=page.items.length;
      declarations.replaceChildren(heading,evidence(page));
      if(!count){declarations.append(n('p','当前快照未记录声明。'));return;}
      declarations.append(W.table(['声明','索引位置'],page.items.map(f=>[f.text,f.location])));
      const controls=n('div',null,'workbench-actions');
      const prev=button('','上一页',()=>showDeclarations(entry,Math.max(0,start-100)));
      const next=button('','下一页',()=>showDeclarations(entry,start+count));
      prev.disabled=!start;next.disabled=start+count>=page.total;
      controls.append(prev,n('span',(start+1)+'–'+(start+count)+' / '+page.total),next);
      declarations.append(controls);
    }catch(error){
      if(ticket===declarationTicket&&scope===W.key())declarations.replaceChildren(heading,n('p',error.message));
    }
  }
  // The endpoint exposes a bounded search, not a project-wide enumeration.
  const limit=150, lookup=$('indexLookup'), tbody=$('indexTableBody');
  const results=tbody.closest('.index-results'), searchInput=$('indexSearchInput');
  const tree=n('section',null,'ix-tree'), preview=n('section',null,'ix-preview');
  const split=n('div',null,'ix-split'), bar=n('div',null,'ix-browser-bar');
  const intro=n('div',null,'ix-intro'), meta=n('div',null,'ix-meta');
  const tally=n('span','','ix-count'), info=n('small','','ix-info');
  const status=n('p','','ix-status'), heading=n('h3','工程树');
  const treeMode=button('ixTreeMode','工程树',()=>setMode(false));
  const tableMode=button('ixTableMode','表格',()=>setMode(true));
  const expand=button('ixExpand','全部折叠',()=>toggleAll());
  const switcher=n('div',null,'ix-mode');
  switcher.setAttribute('role','group');switcher.setAttribute('aria-label','检索视图');
  switcher.append(treeMode,tableMode);
  lookup.querySelector('.search-bar').append(switcher);
  lookup.append(split);
  split.append(tree,preview);
  tree.append(bar,info,results,status,copyNote);
  bar.append(heading,tally,expand);
  preview.append(intro,meta,panel,declarations);
  copyNote.className='ix-copy-note';
  status.setAttribute('role','status');
  info.setAttribute('role','status');
  panel.querySelector('h3').hidden=true;
  const kindName={'plc.block':'程序块','plc.tags':'变量表','plc.type':'数据类型','hmi.screens':'HMI 画面','hardware':'硬件'};
  const stateName=state=>({ready:'已缓存',unverified:'待核验',stale:'已失效',error:'错误',catalog_only:'仅目录'})[state]||state||'仅目录';
  let tableView=false, entries=[], activeEntry=null, previousQuery='', copySerial=0;
  let branches=[], collapsed=new Set();
  function icon(path){
    const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');
    for(const [name,value] of Object.entries({viewBox:'0 0 24 24',fill:'none',stroke:'currentColor','stroke-width':'1.7','stroke-linecap':'round','stroke-linejoin':'round','aria-hidden':'true'}))svg.setAttribute(name,value);
    const line=document.createElementNS(svg.namespaceURI,'path');line.setAttribute('d',path);svg.append(line);return svg;
  }
  treeMode.prepend(icon('M3 4h6v5H3zM15 10h6v4h-6zM15 17h6v4h-6zM6 9v10h9M6 12h9'));
  tableMode.prepend(icon('M3 4h18v16H3zM3 9h18M3 14h18M10 9v11'));
  const searchIcon=icon('M17 10a7 7 0 1 1-14 0 7 7 0 1 1 14 0M15 15l6 6');
  lookup.querySelector('.search-bar').prepend(searchIcon);
  function pathOf(entry){
    return [entry.owner,entry.unit_name,entry.group,entry.object_namespace,entry.name]
      .filter(Boolean).map(value=>String(value).replace(/^\/+|\/+$/g,'')).filter(Boolean).join('/');
  }
  function copyPath(entry){
    const path=pathOf(entry), ticket=++copySerial, scope=W.key();
    const report=prefix=>{if(ticket===copySerial && scope===W.key())copyNote.textContent=prefix+path;};
    window.BridgeUI.copyText(path).then(()=>report('已复制 '),()=>report('请手动复制 '));
  }
  const keyOf=e=>e.id||JSON.stringify([e.kind,e.owner,e.unit_name,e.group,e.object_namespace,e.name]);
  function setMode(asTable){
    tableView=asTable;lookup.classList.toggle('ix-tabular',tableView);
    treeMode.setAttribute('aria-pressed',String(!tableView));
    tableMode.setAttribute('aria-pressed',String(tableView));
    heading.textContent=asTable?'结果列表':'工程树';
    renderRows();
  }
  function showIntro(){
    intro.hidden=false;meta.hidden=true;meta.replaceChildren();
    const count=entries.filter(e=>e.state==='ready').length;
    intro.replaceChildren(icon('M5 3h10l4 4v14H5z M14 3v5h5M10 11l-2 3 2 3 M14 11l2 3-2 3'),
      n('h3','选择对象查看详情'),
      n('p','选择程序块可预览源码，已缓存的 UDT 和变量表可查看声明。'));
    if(entries.length)intro.append(n('span','当前结果中 '+count+' 项已缓存'));
    intro.append(n('small',$('blockReadMode').value==='live'
      ? '当前已选择实时读取，下次选择程序块时会从博途获取源码。'
      : $('blockReadMode').value==='cache'?'仅查看本地快照，不访问博途。':'自动模式在离线时读取工程，在在线监视时使用本地快照。'));
    intro.hidden=tableView;
  }
  function clearSelection(){
    ++serial;++declarationTicket;busy=false;selected=null;activeEntry=null;offset=0;next=null;
    panel.hidden=true;declarations.hidden=true;declarations.replaceChildren();body.replaceChildren();
    note.textContent='';controls();showIntro();
  }
  function choose(entry){
    clearSelection();
    activeEntry=entry;
    for(const row of tbody.querySelectorAll('[data-object]'))row.classList.toggle('is-current',row.dataset.object===keyOf(entry));
    intro.hidden=true;meta.hidden=false;preview.scrollTop=0;
    const header=n('div',null,'ix-object-title'), title=n('h3',entry.name);
    const flag=n('span',stateName(entry.state),'ix-state');
    flag.dataset.state=entry.state;
    header.append(title,flag);
    const fields=[kindName[entry.kind]||entry.kind,entry.language,entry.number?'编号 '+entry.number:null].filter(Boolean);
    meta.replaceChildren(header,n('p',fields.join(' · ')),n('p',pathOf(entry),'ix-path'));
    if(entry.error)meta.append(n('p',entry.error,'evidence-warning'));
    if(entry.kind==='plc.block'){
      selected=entry;
      panel.hidden=false;
      if(entry.owner&&entry.owner!==window.BridgeUI.target().plc_name){
        selected=null;note.textContent='此对象属于 '+entry.owner+'，请在控制中心切换到对应 PLC。';controls();
      }else load(0);
    } else if(entry.state==='ready' && ['plc.type','plc.tags'].includes(entry.kind)){
      showDeclarations(entry);
    }else{
      meta.append(n('p',entry.kind==='plc.type'||entry.kind==='plc.tags'
        ?'此对象还没有可用的声明快照。可在索引设置中更新对应范围。'
        :'当前提供索引信息和路径复制。','ix-index-only'));
    }
    if(tableView||innerWidth<=880)preview.scrollIntoView({block:'start'});
  }
  function open(entry){choose(entry);}
  function updateBranches(){
    for(const b of branches){
      const closed=collapsed.has(b.key);
      b.button.setAttribute('aria-expanded',String(!closed));
      for(const row of b.children)row.hidden=b.row.hidden || closed;
    }
    expand.hidden=tableView||!branches.length;
    expand.textContent=collapsed.size?'全部展开':'全部折叠';
  }
  function toggleAll(){
    collapsed=collapsed.size?new Set():new Set(branches.map(b=>b.key));updateBranches();
  }
  function entryRow(entry,depth){
    const row=n('tr',null,'ix-leaf'), name=n('td'), action=n('td');
    row.dataset.object=keyOf(entry);row.style.setProperty('--ix-depth',Math.min(depth,5));
    row.classList.toggle('is-current',!!activeEntry && row.dataset.object===keyOf(activeEntry));
    const link=button('',entry.name,()=>choose(entry));
    link.className='ix-link';link.title=pathOf(entry);
    if(entry.kind!=='plc.block' && !(entry.state==='ready' && ['plc.type','plc.tags'].includes(entry.kind)))
      link.setAttribute('aria-label','查看索引信息 '+entry.name);
    const type=entry.kind==='plc.block'?(entry.language||'块'):
      entry.kind==='plc.type'?'UDT':entry.kind==='plc.tags'?'TAG':entry.kind?.startsWith('hmi.')?'HMI':'HW';
    const chip=n('span',type,'ix-type');chip.title=kindName[entry.kind]||entry.kind;
    chip.dataset.family=entry.kind;
    const wrap=n('div',null,'ix-name');wrap.append(chip,link);name.append(wrap);
    const copy=button('','复制路径',()=>copyPath(entry));
    copy.className='ix-copy';copy.title='复制路径';
    copy.prepend(icon('M8 8h12v13H8zM16 8V3H3v13h5'));
    action.append(copy);
    const cache=n('td',stateName(entry.state),'ix-state');cache.dataset.state=entry.state;cache.title=stateName(entry.state);
    row.append(n('td',kindName[entry.kind]||entry.kind),name,n('td',entry.group||'/'),
      n('td',entry.language||'—'),n('td',entry.number||'—'),cache,action);
    return row;
  }
  function renderRows(){
    const frag=document.createDocumentFragment();branches=[];
    if(tableView) {
      for(const entry of entries)frag.append(entryRow(entry,0));
    }else{
      const root={groups:new Map(),items:[]};
      for(const e of entries){
        const path=[e.owner||'当前工程',e.unit_name,e.object_namespace,kindName[e.kind]||e.kind,
          ...String(e.group||'').split(/[\\/]/)].filter(Boolean);
        let parent=root;
        for(const segment of path){
          let child=parent.groups.get(segment);
          if(!child){child={name:segment,groups:new Map(),items:[],count:0};parent.groups.set(segment,child);}
          child.count++;parent=child;
        }
        parent.items.push(e);
      }
      function add(group,parents,branch){
        for(const [label,g] of group.groups){
          const route=parents.concat(label), key=JSON.stringify(route);
          const row=n('tr',null,'ix-group'), td=n('td'), button=n('button');
          row.style.setProperty('--ix-depth',Math.min(parents.length,5));
          td.colSpan=7;button.type='button';button.title=route.join(' / ');
          button.append(icon('M9 5l7 7-7 7'),icon(parents.length?'M3 6V4h7l2 2h9v13H3zM3 10h18':'M3 4h18v13H3zM12 17v4M7 21h10'),
            n('span',label),n('small',g.count));
          button.onclick=()=>{if(collapsed.has(key))collapsed.delete(key);else collapsed.add(key);updateBranches();};
          td.append(button);row.append(td);frag.append(row);
          if(branch)branch.children.push(row);
          const current={key,button,row,children:[]};
          branches.push(current);add(g,route,current);
        }
        for(const item of group.items){
          const row=entryRow(item,parents.length);frag.append(row);if(branch)branch.children.push(row);
        }
      }
      add(root,[],null);
    }
    tbody.replaceChildren(frag);updateBranches();
    if(!activeEntry)showIntro();
  }
  function search(kind=''){
    clearTimeout(timer);
    const ticket=++searchSerial,scope=W.key(), q=searchInput.value.trim(), query=JSON.stringify([kind,q]);
    if(query!==previousQuery){
      collapsed.clear();results.scrollTop=0;entries=[];previousQuery=query;++copySerial;
      copyNote.textContent=tally.textContent=info.textContent='';
      status.textContent='正在读取工程索引…';
      clearSelection();renderRows();
    }
    const expired=()=>ticket!==searchSerial||scope!==W.key();
    timer=setTimeout(async()=>{
      if(expired())return;
      status.textContent='正在读取工程索引…';
      try{
        const response=await fetch('/api/index/search?'+new URLSearchParams({q,kind}),{cache:'no-store'});
        const data=await response.json();
        if(expired())return;
        if(!response.ok||!Array.isArray(data))throw Error(data.error||'索引读取失败');
        entries=data;
        const match=activeEntry && data.find(e=>keyOf(e)===keyOf(activeEntry));
        if(activeEntry && (!match || match.content_hash!==activeEntry.content_hash || match.state!==activeEntry.state))clearSelection();
        tally.textContent=entries.length+' 项';
        info.textContent=data.length>=limit?'仅显示前 '+limit+' 项，请缩小检索范围。':'';
        status.textContent=data.length?'':(q||kind?'没有符合条件的对象，请更换关键词或类型。':'暂无索引对象，可在下方设置范围后增量刷新。');
        renderRows();
      }catch(e){
        if(expired())return;
        entries=[];tally.textContent='';info.textContent='';
        status.textContent=e.message;clearSelection();renderRows();
      }
    },250);
  }
  $('blockReadMode').onchange=$('blockReadFormat').onchange=()=>load(0);
  W.bind(panel,()=>{
    ++searchSerial;++copySerial;clearTimeout(timer);entries=[];previousQuery='';collapsed.clear();
    $('blockReadMode').value='auto';$('blockReadFormat').value='readable';
    copyNote.textContent=status.textContent=tally.textContent=info.textContent='';
    clearSelection();renderRows();
  });
  window.IndexBrowser={search,open};
  setMode(false);controls();
})();
