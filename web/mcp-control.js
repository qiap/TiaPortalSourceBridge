(() => {
  const section=document.getElementById('mcpControl');
  if (!section) return;
  const byId=id=>document.getElementById(id);
  const start=byId('mcpHostStart'), stop=byId('mcpHostStop');
  const badge=byId('mcpHostBadge'), message=byId('mcpHostMessage');
  let latest=null, busy=false, operationError='';
  const names={running:'运行中',stopped:'已停止',stopping:'正在退出',unmanaged:'其他配置或未受管'};
  function render(data) {
    latest=data;
    const {host,windows}=data;
    badge.textContent=(names[host.state]||'状态待确认')+(host.pid?' · PID '+host.pid:'');
    badge.className='badge '+(host.state==='running'?'badge-green':'badge-amber');
    byId('mcpWindowsUser').textContent='当前 Windows 用户：'+windows.user;
    byId('mcpOpennessGroup').textContent=windows.group+'：'+windows.message;
    const checks=Array.isArray(data.openness_trust)?data.openness_trust:[];
    const trust=byId('mcpOpennessTrust');
    if(trust){
      trust.replaceChildren();
      for(const row of checks){
        const line=document.createElement('p'), path=document.createElement('small');
        line.textContent=row.version+' 白名单 · '+row.message;
        if(row.executable){path.textContent=row.executable;line.append(document.createElement('br'),path);}
        trust.append(line);
      }
      if(checks.some(row=>['missing','other_path','hash_changed','timestamp_changed'].includes(row.state))){
        const tip=document.createElement('p');
        tip.textContent='确认上面的路径后点「注册白名单」，完成 Windows 授权后再点「重新核对」。';
        trust.append(tip);
      }
    }
    const permissions=byId('mcpPermissions');
    if(permissions) {
      const warn=windows.token_member!==true || windows.account_member===false || checks.some(row=>!row.matched);
      if(warn && !permissions.hasAttribute('data-warning'))permissions.open=true;
      permissions.toggleAttribute('data-warning',warn);
    }
    message.textContent=operationError || (host.state==='unmanaged'?'检测到同一用户的其他配置或旧版 MCP 服务，本看板无法控制该实例。':
      host.paused?'已暂停自动启动；点击“启动 MCP”恢复。':'MCP 客户端通过本机服务接入。');
    start.disabled=busy || host.state!=='stopped';
    stop.disabled=busy || host.state!=='running';
  }
  async function update(action) {
    if (busy) return;
    busy=true; start.disabled=true; stop.disabled=true;
    try {
      const options={cache:'no-store'};
      if (action) {
        operationError='';
        options.method='POST';
        options.headers={'X-Mcp-Control':latest.control_token,'X-Mcp-Generation':latest.host.generation};
        message.textContent=action==='start'?'正在启动 MCP…':'正在检查活动请求并停止 MCP…';
      }
      const response=await fetch('/api/mcp-control'+(action?'/'+action:''),options);
      const data=await response.json();
      if (!response.ok) throw new Error(data.error||'MCP 服务状态读取失败。');
      busy=false;render(data);
    } catch (error) {
      busy=false;message.textContent=error.message;
      if (action) operationError=error.message;
      else {latest=null;badge.textContent='状态待确认';}
      if (action) setTimeout(()=>update(),100);
    }
  }
  const recheck=byId('mcpTrustCheck');
  if(recheck)recheck.addEventListener('click',()=>update());
  start.addEventListener('click',()=>update('start'));
  stop.addEventListener('click',()=>update('stop'));
  function visible() {return !document.hidden && section.getClientRects().length>0;}
  update();
  window.addEventListener('bridge-dashboard-refresh',()=>{if(visible()) update();});
})();
