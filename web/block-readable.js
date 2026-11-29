(() => {
  'use strict';const W=window.WorkbenchUI,{n,$,button,field,details,evidence}=W;
  const panel=W.section('blockDetail','程序块详情',$('tab-index'));panel.hidden=true;
  const form=n('div',null,'form-grid');form.append(field('blockReadMode','读取来源','text',[['cache','从缓存读取'],['live','从博途实时读取']]),field('blockReadFormat','展示格式','text',[['readable','结构化可读视图'],['xml','原始源码 / XML']]));panel.append(form);
  const toolbar=n('div',null,'workbench-actions'),note=n('p',null,'workspace-note'),body=n('div');body.id='blockReadBody';note.id='blockReadNotice';
  let selected=null,offset=0,next=null,busy=false,serial=0,searchSerial=0,timer;
  const read=button('blockReadRefresh','读取当前块',()=>load(0),true),prev=button('blockReadPrev','上一批网络',()=>load(Math.max(0,offset-5))),more=button('blockReadNext','下一批网络',()=>load(next));toolbar.append(read,prev,more);panel.append(toolbar,note,body);
  function controls(){read.disabled=busy||!selected;prev.disabled=busy||offset<=0;more.disabled=busy||next==null;$('blockReadMode').disabled=$('blockReadFormat').disabled=busy;}
  function logic(container,value){const stack=[value];let visited=0,opaque=0;while(stack.length&&visited++<10000){const x=stack.pop();if(!x||typeof x!=='object')continue;if(x.boolean_conditions?.length){container.append(n('h4','Bool 条件树'));const pre=n('pre',null,'logic-expression');JSON.stringify(x.boolean_conditions,null,2).split(/(AND|OR|NOT|Coil|SCoil|RCoil)/g).forEach(part=>pre.append(/^(AND|OR|NOT|Coil|SCoil|RCoil)$/.test(part)?n('strong',part):document.createTextNode(part)));container.append(pre);}if(x.opaque||x.raw_xml){opaque++;if(opaque<=200)container.append(details('未覆盖节点 '+(x.anchor||x.kind||''),x.raw_xml||x));}for(const [key,child] of Object.entries(x))if(key!=='raw_xml'&&key!=='boolean_conditions'&&child&&typeof child==='object')stack.push(child);}if(opaque||stack.length)container.classList.add('partial-coverage');if(opaque>200||stack.length)container.append(n('p','局部节点显示达到上限，请查看原始源码。','evidence-warning'));}
  async function load(start){if(!selected||busy)return;busy=true;controls();const ticket=++serial,binding=window.BridgeUI.target(),scope=W.key();body.replaceChildren();note.textContent='正在读取 '+selected.name+'…';
    try{const data=await W.post('block-read',{block_name:selected.name,group_path:selected.group||'/',unit_name:selected.unit_name||'',read_mode:$('blockReadMode').value,format:$('blockReadFormat').value,network_offset:start,network_limit:5},binding);if(ticket!==serial||scope!==W.key())return;
      body.append(evidence(data));if(data.ok===false||data.tool_error){note.textContent=data.error||'读取失败；不表示块已删除。';next=null;return;}
      offset=start;next=data.view?.next_network_offset??null;note.textContent=selected.name+' · 网络 '+offset+' / '+(data.view?.total_networks??'—');
      if(data.view){if(data.view.coverage==='partial'||data.view.warnings?.length)body.append(n('p','局部覆盖：未覆盖逻辑保留原文，不能视为完整等价程序。 '+(data.view.warnings||[]).join(' '),'evidence-warning'));
        for(const network of data.view.networks||[]){const card=n('section',null,'network-card');card.append(n('h4','网络 '+network.network+' · '+(network.title||'无标题')),n('p',network.comment||''),n('small','CompileUnit: '+network.compile_unit_id));logic(card,network.logic);card.append(details('节点与端口连接',network.logic));body.append(card);}body.append(details('完整可读文本',data.readable_text||''));
      }else body.append(n('pre',data.source||data.xml||'没有返回源码','source-code'));
    }catch(e){if(ticket===serial)note.textContent=e.message;}finally{if(ticket===serial){busy=false;controls();}}}
  const declarations=W.section('indexDeclarations','索引声明',$('tab-index'));
  const copyNote=n('p',null,'workspace-note');
  copyNote.setAttribute('role','status');
  $('indexTableBody').closest('table').after(copyNote);
  declarations.hidden=true;
  let declarationTicket=0;
  async function showDeclarations(entry,start=0){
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
  function copyPath(entry){
    const path=[entry.owner,entry.unit_name,entry.group,entry.object_namespace,entry.name]
      .filter(value=>value&&value!=='/').map(value=>value.replace(/^\/+|\/+$/g,'')).join('/');
    return window.BridgeUI.copyText(path).then(()=>{copyNote.textContent='已复制 '+path;},()=>{copyNote.textContent='请手动复制 '+path;});
  }
  function open(entry){declarationTicket++;declarations.hidden=true;if(busy){note.textContent='正在读取当前块，请完成后再选择其它块。';return;}if(entry.owner&&entry.owner!==window.BridgeUI.target().plc_name){panel.hidden=false;body.replaceChildren();note.textContent='此索引对象属于 '+entry.owner+'，请先在顶栏切换到对应 PLC。';selected=null;controls();return;}selected=entry;panel.hidden=false;offset=0;next=null;load(0);panel.scrollIntoView({block:'nearest'});}
  function search(kind=''){clearTimeout(timer);const ticket=++searchSerial,scope=W.key();timer=setTimeout(async()=>{const tbody=$('indexTableBody');tbody.replaceChildren();const pending=n('tr'),cell=n('td','正在检索工程索引…');cell.colSpan=7;pending.append(cell);tbody.append(pending);try{const response=await fetch('/api/index/search?'+new URLSearchParams({q:$('indexSearchInput').value.trim(),kind}),{cache:'no-store'});const entries=await response.json();if(ticket!==searchSerial||scope!==W.key())return;if(!response.ok||!Array.isArray(entries))throw Error(entries.error||'索引读取失败');tbody.replaceChildren();for(const entry of entries){const row=n('tr');row.append(n('td',entry.kind));const name=n('td');if(entry.kind==='plc.block'||(entry.state==='ready'&&['plc.type','plc.tags'].includes(entry.kind))){const b=button('',entry.name,()=>entry.kind==='plc.block'?open(entry):showDeclarations(entry));b.classList.add('link-button');name.append(b);}else name.textContent=entry.name;row.append(name,n('td',entry.group||''),n('td',entry.language||'—'),n('td',entry.number||'—'),n('td',entry.state||'catalog_only'));const action=n('td');action.append(button('','复制路径',()=>copyPath(entry)));row.append(action);tbody.append(row);}if(!entries.length){const row=n('tr'),td=n('td','未找到匹配的工程资产。');td.colSpan=7;row.append(td);tbody.append(row);}}catch(e){if(ticket!==searchSerial||scope!==W.key())return;const row=n('tr'),td=n('td',e.message);td.colSpan=7;row.append(td);tbody.replaceChildren(row);}},250);}
  $('blockReadMode').onchange=$('blockReadFormat').onchange=()=>load(0);
  W.bind(panel,()=>{serial++;searchSerial++;declarationTicket++;clearTimeout(timer);busy=false;$('indexTableBody').replaceChildren();declarations.hidden=true;declarations.replaceChildren();copyNote.textContent='';selected=null;panel.hidden=true;body.replaceChildren();controls();});window.IndexBrowser={search,open};controls();
})();
