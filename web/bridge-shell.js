(() => {
  'use strict';
  const $ = id => document.getElementById(id);
  const {node} = window.BridgeUI;
  const icons = {
    rail: 'M3 5h18v14H3z M9 5v14 M5.8 9h.3 M5.8 12h.3',
    search: 'M17.5 10.5a7 7 0 1 1-14 0 7 7 0 1 1 14 0ZM16 16l5 5',
    forward: 'M5 12h14M14 7l5 5-5 5',
    info: 'M21 12a9 9 0 1 1-18 0 9 9 0 1 1 18 0ZM12 11v5 M12 8h.01',
    compile: 'M4 3h11l4 4v6M4 3v18h8M14 3v5h5M8 11h4M8 15h2M14 17l2.5 2.5L22 14',
    export: 'M4 8V4h6l2 2h8v5M3 8h9M3 8v12h18v-5M12 10v7m-3-3 3 3 3-3',
    import: 'M3 8V4h7l2 2h8v5M3 8h9M3 8v12h18v-5M12 17v-7m-3 3 3-3 3 3',
    compare: 'M4 4h6v16H4z M14 4h6v16h-6z M7 9h0M17 15h0',
    service: 'M3 6h3m4 0h11M3 12h11m4 0h3M3 18h5m4 0h9M10 6a2 2 0 1 1-4 0 2 2 0 1 1 4 0M18 12a2 2 0 1 1-4 0 2 2 0 1 1 4 0M12 18a2 2 0 1 1-4 0 2 2 0 1 1 4 0',
    down: 'M6 9l6 6 6-6', arrow:'M10 6l6 6-6 6',
    journal:'M5 3h14v18H5zM9 8h6M9 12h6M9 16h3',
    folder:'M3 6a2 2 0 0 1 2-2h5l2 2h7a2 2 0 0 1 2 2v10a2 2 0 0 1-2 2H5a2 2 0 0 1-2-2z M3 10h18'
  };
  function icon(key){
    const s=document.createElementNS('http://www.w3.org/2000/svg','svg');
    for(const [k,v] of Object.entries({viewBox:'0 0 24 24',fill:'none',stroke:'currentColor','stroke-linecap':'round','stroke-linejoin':'round','stroke-width':'1.8','aria-hidden':'true',class:'ui-icon'})) s.setAttribute(k,v);
    const p=document.createElementNS(s.namespaceURI,'path');
    p.setAttribute('d',icons[key]);s.append(p);return s;
  }
  const nav=document.querySelector('nav.nav-tabs');
  const tabs=Array.from(nav.querySelectorAll('.tab-btn'));
  const service=document.querySelector('.service-menu');
  const heading=document.querySelector('.page-heading');
  heading.append($('workspaceConnection'));
  document.querySelector('.workspace-menu').replaceChildren(icon('rail'));
  document.querySelector('.project-pill-btn').prepend(icon('folder'));
  service.firstElementChild.replaceChildren(icon('service'),node('span','服务控制'),icon('down'));
  service.firstElementChild.title='服务控制';
  $('featureFinder').prepend(icon('search'));
  $('portalInfo').append(icon('info'));
  $('portalInfo').addEventListener('click',()=>{
    const box=$('portalInfoText'), rect=$('portalInfo').getBoundingClientRect();
    box.style.left=Math.max(12,Math.min(rect.left-50,innerWidth-320))+'px';
    box.style.top=Math.max(12,Math.min(rect.bottom+6,innerHeight-144))+'px';
  });
  for(const link of document.querySelectorAll('.metric-bottom .text-link'))link.append(icon('forward'));
  for(const b of document.querySelectorAll('.quick-links button')){
    const img=node('span');img.append(icon(b.dataset.icon));b.prepend(img);b.append(icon('arrow'));
  }
  const searchBox=node('label',null,'journal-search');
  $('journalSearch').before(searchBox);searchBox.append(icon('search'),$('journalSearch'));
  const prefs=$('programmingPreferences');
  if(prefs)document.querySelector('.home-side').append(prefs);
  // Keep selected search details next to the results, above maintenance settings.
  $('tab-index').append($('indexOverview'));
  const taskTitle=$('tab-tasks').querySelector('.workspace-heading h2');
  if(taskTitle)taskTitle.textContent='工程任务记录';
  const ioHeading=$('ioMainCard')?.querySelector('.card-title');
  if(ioHeading)ioHeading.textContent='PLC 变量表';
  document.addEventListener('click',e=>{if(!service.contains(e.target))service.open=false;});
  document.addEventListener('keydown',e=>{
    if(e.key==='Escape'){
      if(service.open){service.open=false; service.firstElementChild.focus();}
      if($('projectDropdownWrapper').classList.contains('open')){
        $('projectDropdownWrapper').classList.remove('open');
        document.querySelector('.project-pill-btn').focus();
      }
    }
  });
  function showSection(id){
    for(const b of tabs){
      const selected=b.dataset.tab===id;
      b.setAttribute('aria-controls','tab-'+b.dataset.tab);
      if(!selected){b.removeAttribute('aria-current'); continue;}
      b.setAttribute('aria-current','page');
      $('pageTitle').textContent=b.title;
      if(innerWidth<=1100)nav.scrollLeft=b.offsetLeft-Math.max(0,(nav.clientWidth-b.offsetWidth)/2);
      else if(b.offsetTop<nav.scrollTop || b.offsetTop+b.offsetHeight>nav.scrollTop+nav.clientHeight)nav.scrollTop=b.offsetTop-16;
    }
    window.scrollTo(0,0);
  }
  window.addEventListener('bridge-tab-change',e=>showSection(e.detail));
  showSection(tabs.find(b=>b.classList.contains('active'))?.dataset.tab || 'dashboard');
  function navigate(tab,anchor,subpage){
    window.switchTab(tab);
    const target=anchor && $(anchor);
    if(tab==='simulation' && target)window.openSimulationPage?.(target.closest('.card')?.id || 'simInstancePanel');
    const sub=subpage && document.querySelector('#tab-'+tab+' .workspace-subnav');
    if(sub)Array.from(sub.children).find(b=>b.textContent.includes(subpage))?.click();
    if(!target)return;
    for(let e=target;e;e=e.parentElement)if(e.tagName==='DETAILS')e.open=true;
    requestAnimationFrame(()=>{
      target.scrollIntoView({block:'nearest'});
      if(target.matches('input[type=search],input[type=text]'))target.focus({preventScroll:true});
      else {
        target.classList.remove('jump-highlight');
        requestAnimationFrame(()=>target.classList.add('jump-highlight'));
      }
    });
  }
  $('openBackups').onclick=()=>navigate('diff',null,'历史备份差异');
  $('compareProjects').onclick=()=>navigate('diff',null,'双工程对比');

  // Search resolves only navigation destinations. No command is run by selecting a result.
  const aliases = {dashboard:'首页 工作台 总览',index:'DB FB FC OB UDT 查找 程序块 变量表',io:'IO 表 地址 交叉引用',diff:'Diff 差异 源码 快照 影响',audit:'诊断 检查 调用图',monitor:'录波 曲线 监控',tasks:'任务 进度 记录',tools:'API 接口',cylinder:'气缸 模板 批量',maintenance:'翻译 回填 参数',simulation:'PLCSIM 虚拟', 'hmi-editor':'触摸屏 画面 WinCC'};
  const places=tabs.map(b=>[b.title,b.dataset.tab,aliases[b.dataset.tab],
    {index:'indexSearchInput',tools:'toolQuery'}[b.dataset.tab],{io:'点位与引用',diff:'源码快照'}[b.dataset.tab]]);
  places.push(
    ['工程索引设置','index','增量 更新 重建 自动 核查 缓存','indexOverview'],
    ['HMI 画面目录','hmi-editor','触摸屏模板 搜索页面','heFindPage'],
    ['归档参数回填','maintenance','参数初始值 恢复','sourceParameterId'],
    ['任务查询与恢复','maintenance','源码执行编号','sourceWriteJobId'],
    ['服务与编译日志','logs','MCP 错误 查找','logSearch'],
    ['I/O 表对账与写回','io','IO excel 表格 核对',null,'Excel'],
    ['历史备份差异','diff','恢复 对比 备份 Diff',null,'历史备份'],
    ['双工程对比','diff','项目比较 比对 Diff',null,'双工程对比'],
    ['受限触点修改','diff','梯形图 LAD',null,'受限触点'],
    ['PLC 编程偏好','dashboard','设置 SCL GRAPH 语言 默认','programmingPreferences'],
    ['常用操作','dashboard','编译 PLC 导入 导回 源码 导出 索引','quickPanel'],
    ['本机 MCP 服务','dashboard','启动 停止 连接 设置','mcpControl'],
    ['Openness 权限与白名单','dashboard','注册 授权','mcpPermissions'],
    ['执行日志','dashboard','失败 错误 警告','journalSearch'],
    ['气缸变更记录与恢复','dashboard','回退 历史','cylinderHistory'],
    ['任务控制台','dashboard','控制台 日志','homeConsole'],
    ['AI 客户端与技能','tools','安装 注册 Codex MCP JSON 配置','aiSkillTitle'],
    ['GRAPH 步进测试','simulation','顺控 仿真','gtTitle'],
    ['下载预检与受管装载','simulation','PLCSIM 仿真 实例','downloadPanel'],
    ['仿真实例','simulation','PLCSIM Advanced 仿真控制器','simAvailBadge'],
    ['外设仿真','simulation','激励 反馈','peripheralHeading'],
    ['GRAPH 条件监测','monitor','步 变量 条件','graphBlock']
  );
  const finder=node('dialog');finder.id='featureDialog';finder.setAttribute('aria-label','搜索功能');
  const input=node('input'), top=node('div',null,'finder-top'), results=node('div',null,'finder-list'), close=node('button','Esc','btn btn-sm');
  input.type='search';input.placeholder='搜索功能，例如「备份」或「仿真」';input.setAttribute('aria-label','功能关键词');input.autocomplete='off';
  results.id='finderResults'; results.setAttribute('role','listbox'); results.setAttribute('aria-label','功能');
  input.setAttribute('role','combobox');input.setAttribute('aria-controls',results.id);input.setAttribute('aria-expanded','true');
  close.onclick=()=>finder.close();
  top.append(icon('search'),input,close);finder.append(top,results,node('div','↑ ↓  选择　　 Enter  打开页面　　 Esc  关闭','finder-tip'));document.body.append(finder);
  let selected=0;
  function highlight(i){
    const options=results.querySelectorAll('[role=option]');
    if(!options.length){input.removeAttribute('aria-activedescendant');return;}
    selected=(i+options.length)%options.length;
    options.forEach((b,j)=>b.setAttribute('aria-selected',String(j===selected)));
    input.setAttribute('aria-activedescendant',options[selected].id);
    options[selected].scrollIntoView({block:'nearest'});
  }
  function render(){
    results.replaceChildren();
    const query=input.value.trim().toLowerCase().split(/\s+/);
    const match=places.filter(p=>query.every(w=>p.slice(0,3).join(' ').toLowerCase().includes(w)));
    for(const [i,[title,tab,,anchor,sub]] of match.entries()){
      const b=node('button',title);b.id='jump-'+i;b.type='button';b.tabIndex=-1;b.setAttribute('role','option');
      const link=tabs.find(t=>t.dataset.tab===tab);
      b.prepend(link.querySelector('svg').cloneNode(true));
      b.append(node('small',title===link.title?'':link.title),icon('arrow'));
      b.onclick=()=>{finder.close();navigate(tab,anchor,sub);};
      results.append(b);
    }
    if(!match.length)results.append(node('p','没有匹配的功能，请换个关键词。'));
    results.scrollTop=0;highlight(0);
  }
  function open(){
    if(finder.open || document.querySelector('.modal-overlay.open'))return;
    service.open=false;$('projectDropdownWrapper').classList.remove('open');
    input.value='';finder.showModal();input.focus();render();
  }
  $('featureFinder').onclick=open;
  finder.onclick=e=>{if(e.target===finder)finder.close();};
  input.oninput=render;
  input.onkeydown=e=>{
    if(e.isComposing)return;
    if(e.key==='Escape'){e.preventDefault();finder.close();return;}
    if(e.key==='ArrowDown'||e.key==='ArrowUp'){e.preventDefault();highlight(selected+(e.key==='ArrowDown'?1:-1));}
    if(e.key==='Enter'){e.preventDefault();results.querySelector('[aria-selected=true]')?.click();}
  };
  document.addEventListener('keydown',e=>{
    if((e.ctrlKey||e.metaKey) && e.key.toLowerCase()==='k' && !e.isComposing){
      e.preventDefault();open();
    }
  });
})();
