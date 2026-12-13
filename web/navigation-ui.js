(() => {
  'use strict';const B=window.BridgeUI,n=B.node,nav=document.querySelector('nav.nav-tabs'),buttons=[...nav.querySelectorAll('.tab-btn')];
  const find=id=>buttons.find(b=>(b.dataset.tab||b.getAttribute('onclick')?.match(/switchTab\('([^']+)'\)/)?.[1])===id);
  const paths={dashboard:'M3 3h7v7H3z M14 3h7v7h-7z M3 14h7v7H3z M14 14h7v7h-7z',index:'M4 4h16v16H4z M8 8h8 M8 12h8 M8 16h5',io:'M4 5h16 M4 12h16 M4 19h16 M8 3v4 M16 10v4 M8 17v4',maintenance:'M5 3h10l4 4v14H5z M8 11h8 M8 15h8',diff:'M4 5h6v14H4z M14 5h6v14h-6z M10 12h4',cylinder:'M3 8h13v8H3z M16 12h5 M6 5v3 M6 16v3',audit:'M12 3l8 4v6c0 4-8 8-8 8s-8-4-8-8V7z M8 12l3 3 5-6',simulation:'M5 5h14v14H5z M10 8l6 4-6 4z',monitor:'M3 12h4l3-7 4 14 3-7h4',tasks:'M4 4h16v16H4z M7 8h2 M12 8h5 M7 12h2 M12 12h5 M7 16h2 M12 16h5',logs:'M5 3h14v18H5z M8 7h8 M8 11h8 M8 15h5',tools:'M14 4l-4 4 6 6 4-4 M4 20l8-8 M3 17l4 4','hmi-editor':'M3 4h18v14H3z M8 22h8 M12 18v4'};
  const groups=[
    ['', [['dashboard','控制中心']]],
    ['工程分析',[['index','工程检索'],['io','I/O 点位与引用'],['audit','程序体检'],['diff','变更审查与对比']]],
    ['编辑与生成',[['cylinder','机构生成'],['hmi-editor','HMI 页面编辑'],['maintenance','文本与初始值']]],
    ['调试与仿真',[['monitor','在线监测与归档'],['simulation','仿真驾驶舱']]],
    ['任务与工具',[['tasks','任务中心'],['logs','运行日志'],['tools','MCP 工具字典']]]
  ];
  const counter=document.getElementById('toolCountNav');nav.replaceChildren();for(const [heading,items] of groups){if(heading) nav.append(n('div',heading,'nav-group-label'));for(const [id,title] of items){const b=find(id);if(!b)continue;const icon=document.createElementNS('http://www.w3.org/2000/svg','svg'),p=document.createElementNS(icon.namespaceURI,'path');icon.setAttribute('viewBox','0 0 24 24');icon.setAttribute('aria-hidden','true');icon.setAttribute('fill','none');icon.setAttribute('stroke','currentColor');icon.setAttribute('stroke-width','1.6');p.setAttribute('d',paths[id]);icon.append(p);const left=n('span',null,'nav-icon-label');left.append(icon,n('span',title,'nav-label'));b.replaceChildren(left);b.title=title;b.dataset.tab=id;if(id==='tools'){counter.className='nav-count';b.append(counter);}nav.append(b);}}
  const menu=document.querySelector('.workspace-menu');function menuHint(){menu.title=document.body.classList.contains('nav-collapsed')?'展开导航':'收起导航';}menu.addEventListener('click',menuHint);menuHint();
  const exit=document.querySelector('button[onclick="shutdownServer()"]'),service=n('details',null,'service-menu'),summary=n('summary','服务控制','btn btn-sm');summary.setAttribute('aria-label','服务控制');service.append(summary,exit);document.querySelector('.header-actions').append(service);
  if(!window.IoLayout)document.getElementById('ioView').parentElement.classList.add('filter-grid');
  const banner=document.getElementById('workspaceConnection');
  function compactConnection(){
    const ok=banner.textContent.startsWith('已连接看板');
    banner.classList.toggle('is-connected',ok);
    banner.classList.toggle('is-offline',banner.textContent.startsWith('看板连接中断'));
    if(ok){
      banner.textContent='看板已连接';
      banner.append(n('span','更新于 '+new Date().toLocaleTimeString('zh-CN',{hour12:false})));
    }
    banner.title=ok?'这里只更新看板连接状态。查看最新工程源码需在对应页面重新读取。':'';
  }
  window.addEventListener('bridge-status',compactConnection);compactConnection();
})();
