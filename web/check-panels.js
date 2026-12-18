// Layout only. Keep original controls and their guarded event handlers alive.
(() => {
  'use strict';
  const {node:n}=window.BridgeUI;
  const $=id=>document.getElementById(id);
  const button=(label,click,cls='btn btn-sm')=>{
    const b=n('button',label,cls);
    b.type='button';b.onclick=click;return b;
  };
  function head(title,...actions) {
    const row=n('div',null,'card-header');
    row.append(n('h3',title),...actions);return row;
  }
  function block(id,title,...actions) {
    const panel=n('section',null,'card');panel.id=id;
    panel.append(head(title,...actions));return panel;
  }
  function labeled(title,control) {
    const l=n('label',title);l.append(control);return l;
  }
  function auditLayout(){
    const tab=$('tab-audit'), card=$('auditTarget').closest('.card');
    const report=$('auditReport'), actions=$('auditCached').parentElement;
    const coverage=n('details'), metrics=n('div',null,'quality-counts');
    coverage.id='auditScopeDetail';
    coverage.append(n('summary','数据来源、读取时间与覆盖统计'),$('auditSourceNote'),$('auditSnapshot'),$('auditCoverage'));
    metrics.id='auditMetrics';metrics.setAttribute('role','group');metrics.setAttribute('aria-label','按检查级别筛选');
    for (const [level,label] of [['all','全部发现'],['warning','待核对'],['info','提示'],['blocks','已解析 / 总块数']]){
      const b=button('',()=>{
        if(level==='blocks'){
          coverage.open=!coverage.open;
          if(coverage.open) coverage.scrollIntoView({block:'nearest'});
          return;
        }
        $('auditFindingsView').click();
        $('auditSeverity').value=level;
        $('auditSeverity').dispatchEvent(new Event('change'));
      },'quality-count');
      b.dataset.level=level;
      b.append(n('span',label),n('strong','—'));
      if(level==='blocks') {
        b.setAttribute('aria-controls',coverage.id);
        b.setAttribute('aria-expanded','false');
        coverage.ontoggle=()=>b.setAttribute('aria-expanded',String(coverage.open));
      }
      metrics.append(b);
    }
    // Source identity and the stale-report warning remain visible even when details are folded.
    const reportHead=report.querySelector('h3');
    reportHead.after($('auditSource'),$('auditReportTarget'),metrics,coverage);
    $('auditSummary').classList.add('audit-summary-alt');
    const filters=$('auditSeverity').parentElement;
    const clear=button('清空筛选',()=>{
      $('auditSeverity').value='all';$('auditRule').value='all';$('auditSearch').value='';
      $('auditSearch').dispatchEvent(new Event('input'));
    });
    clear.id='auditResetFilters';filters.append(clear);
    $('auditSearch').type='search';
    filters.prepend($('auditSearch'));
    const pager=$('auditPage').parentElement;
    pager.classList.add('quality-pager');
    pager.prepend($('auditFilterSummary'));
    const intro=$('auditTarget').nextElementSibling;
    intro.textContent='检查源码快照并定位证据。全程只读，不编译、不修改工程，也不下载到 PLC。';
    const startTitle=card.querySelector('.card-header');
    startTitle.querySelector('.card-title').textContent='选择检查来源';
    startTitle.append(n('span','只读检查','badge badge-blue'));
    actions.classList.add('quality-controls');
    actions.prepend($('auditLive'));
    $('auditLive').classList.add('btn-primary');
    $('auditRun').classList.remove('btn-primary');
    const guide=block('auditGuide','检查内容');
    const items=n('div',null,'check-types');
    for(const [label,note,mark] of [
      ['地址重叠','定位变量声明和地址范围','%'],
      ['多处写入','核对同一变量的写入位置，包含可识别的 SCL 显式写入',':='],
      ['模板接线','核对样板调用的参数连接','IN'],
      ['实例复用','定位同一实例的多个调用点','DB'],
      ['OB 调用路径','查看入口与程序块之间的显式调用','OB']
    ]){
      const item=n('div');
      item.append(n('span',mark),n('strong',label),n('p',note));items.append(item);
    }
    guide.append(items,n('p','读取后可按级别、规则、程序块或地址筛选结果。请结合报告中的未覆盖项复核。','workspace-note'));
    report.classList.add('card');
    tab.append(report,guide);
  }

  function monitorLayout(){
    const tab=$('tab-monitor'),raw=$('monitorTags');
    const tags=raw.closest('details'), fields=tags.previousElementSibling;
    const graph=$('graphBlock').closest('details'), archive=$('monitorArchive').closest('details');
    const traceTools=tab.querySelector('.trace-toolbar'), readout=tab.querySelector('.trace-readout');
    const traceControls=$('monitorInterval').closest('.audit-actions');
    const state=n('span','未连接','badge');state.id='monitorSessionState';
    const connect=block('monitorConnection','通信设置',state);
    const form=n('div',null,'monitor-form');
    form.append(labeled('通信目标',$('monitorMode')),labeled('通信方式',$('monitorTransport')),
      $('monitorIp').closest('label'),$('monitorRack').closest('label'),$('monitorSlot').closest('label'));
    const row=n('div',null,'monitor-buttons');
    const reason=$('monitorConnectReason');
    $('monitorConnect').classList.add('btn-primary');
    row.append($('monitorConnect'),$('monitorDisconnect'));
    connect.append(form,row);
    if(reason)connect.append(reason);
    const status=$('monitorStatus');
    const hint=$('monitorTarget').nextElementSibling;
    hint.textContent='可读标准 DB 和 I/Q/M，例如 %IW44、I45.1、Q224.2、MW0。暂不支持优化 DB。请核对实际通信地址，多个变量可能来自不同扫描周期，采样可能遗漏短脉冲。';
    connect.append(hint);
    const count=n('span','0 项','badge badge-blue');count.id='monitorTagCount';
    const settings=block('monitorSetup','监测变量',count);
    fields.querySelector('h4')?.remove();
    const help=tags.querySelector('summary');
    help.textContent='按行批量粘贴变量';
    help.after(n('p','格式为「符号名称 | 只读地址 | 类型」，每行填写一个变量。','workspace-note'));
    settings.append(fields,tags);
    const updateCount=()=>{count.textContent=raw.value.split(/\r?\n/).filter(s=>s.trim()).length+' 项';};
    raw.addEventListener('input',updateCount);
    fields.addEventListener('click',()=>queueMicrotask(updateCount));
    updateCount();

    const filters=n('div',null,'monitor-buttons');
    const values=block('monitorReading','变量监控表',filters);
    const quality=n('select');quality.id='monitorQuality';quality.setAttribute('aria-label','筛选数据质量');
    quality.append(new Option('全部质量','all'),new Option('仅异常或未知','bad'),new Option('仅正常','good'));
    const search=n('input');search.type='search';search.id='monitorValueSearch';
    search.placeholder='搜索变量或地址';search.setAttribute('aria-label','搜索读取结果');
    const result=n('p','','workspace-note');result.id='monitorReadCount';
    const table=$('monitorValues');
    const empty=n('p','连接后点击「读取一次」，查看变量值、数据质量和采集时间。','monitor-empty');
    const filter=()=>{
      const rows=Array.from(table.querySelectorAll('tbody tr'));
      const q=search.value.trim().toLowerCase();
      for(const row of rows) row.hidden=!!((quality.value!=='all' && quality.value!==row.dataset.quality) ||
        ![row.cells[0].textContent,row.cells[4].textContent].join(' ').toLowerCase().includes(q));
      const visible=rows.filter(r=>!r.hidden).length;
      result.textContent=rows.length?'显示 '+visible+' / '+rows.length+' 项，异常或未知 '+rows.filter(r=>r.dataset.quality!=='good').length+' 项。表内显示最近一次读取快照。':'';
      empty.hidden=visible>0;
      if(!visible)empty.textContent=rows.length?'没有符合筛选条件的变量。':'连接后点击「读取一次」，查看变量值、数据质量和采集时间。';
      search.disabled=quality.disabled=!rows.length;
    };
    new MutationObserver(filter).observe(table,{childList:true});
    quality.onchange=search.oninput=filter;
    window.addEventListener('bridge-target-change',()=>{search.value='';quality.value='all';filter();});
    filters.append(search,quality,$('monitorRead'),$('monitorSnapshot'));
    values.append(table,empty,result,archive,graph);
    const trace=block('monitorTrend','趋势与录波');
    const note=$('monitorTraceStatus');
    trace.append(traceControls,note,traceTools,readout,$('monitorWaveforms'));
    const grid=n('div',null,'monitor-config');
    grid.append(connect,settings);
    const address=n('div',null,'monitor-target-line');
    address.append(n('span','只读监测','badge badge-blue'),$('monitorTarget'));
    tab.replaceChildren(address,grid,status,values,trace);
    filter();
  }
  auditLayout();
  monitorLayout();
})();
