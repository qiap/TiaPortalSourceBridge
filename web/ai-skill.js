(() => {
  'use strict';
  const byId=id=>document.getElementById(id);
  const tab=byId('tab-tools'), client=byId('aiSkillClient'), install=byId('aiSkillInstall');
  const refresh=byId('aiSkillRefresh'), message=byId('aiSkillMessage');
  let items=[], busy=false, config=null, codexMcp=null;
  const mcpPanel=byId('codexMcpPanel'), register=byId('codexMcpRegister'), mcpMessage=byId('codexMcpMessage');
  const copy=byId('aiSkillCopy'), copyStatus=byId('aiSkillCopyStatus');
  copy.onclick=async()=>{
    if(!config)return;
    try{await window.BridgeUI.copyText(JSON.stringify(config,null,2));copyStatus.textContent='已复制 MCP 配置。';}
    catch(error){copyStatus.textContent=error.message;}
  };
  function selected(){return items.find(item=>item.client===client.value);}
  function draw(){
    const row=selected();
    const states={installed:'已安装当前版本',missing:'尚未安装',different:'已有其他版本',error:'无法读取安装目录'};
    install.textContent=row?.state==='different'?'备份并更新技能':row?.state==='installed'?'已安装':'安装技能';
    install.disabled=busy || !row || !['different','missing'].includes(row.state);
    client.disabled=refresh.disabled=busy;copy.disabled=busy||!config;
    message.textContent=row?[states[row.state],row.path,row.hint,row.backup?'原文件已备份到 '+row.backup:''].filter(Boolean).join(' · '):'';
    mcpPanel.hidden=client.value!=='codex';
    register.disabled=busy||codexMcp?.state!=='missing';
    register.textContent=codexMcp?.state==='registered'?'Codex MCP 已注册':'注册 Codex MCP';
    mcpMessage.textContent=codexMcp?[codexMcp.hint,codexMcp.path,codexMcp.command&&codexMcp.command+' mcp-client',
      codexMcp.backup&&'原配置备份到 '+codexMcp.backup].filter(Boolean).join(' · '):'请更新看板服务并刷新安装状态。';
  }
  async function request(write){
    if(busy)return;
    const row=selected();busy=true;draw();message.textContent=write?'正在安装…':'正在读取安装状态…';
    try{
      const res=await fetch('/api/io/ai-skill/'+(write?'install':'status'),write?
        {method:'POST',headers:{'Content-Type':'application/json'},body:JSON.stringify({client:row.client,revision:row.revision})}:{cache:'no-store'});
      const data=await res.json();if(!res.ok)throw Error(data.error || '请求失败');
      if(write)items=items.map(item=>item.client===data.client?data:item);else {items=data.clients;config=data.mcp_config||null;codexMcp=data.codex_mcp||null;}
      busy=false;draw();
    }catch(error){busy=false;items=[];config=codexMcp=null;draw();message.textContent=error.message+' 请刷新安装状态。';}
  }
  register.onclick=async()=>{
    if(busy||client.value!=='codex'||codexMcp?.state!=='missing')return;
    busy=true;draw();mcpMessage.textContent='正在注册本机 MCP 服务…';
    try {
      const res=await fetch('/api/io/ai-skill/register-mcp',{method:'POST',headers:{'Content-Type':'application/json'},
        body:JSON.stringify({client:'codex',revision:codexMcp.revision})});
      const data=await res.json();if(!res.ok)throw Error(data.error||'注册失败');
      codexMcp=data;
    }catch(error){codexMcp={state:'error',hint:error.message+' 请刷新安装状态。'};}
    finally{busy=false;draw();}
  };
  client.onchange=draw;refresh.onclick=()=>request(false);install.onclick=()=>request(true);
  const opened=()=>{if(tab.classList.contains('active') && !items.length)request(false);};
  new MutationObserver(opened).observe(tab,{attributes:true,attributeFilter:['class']});opened();
})();
