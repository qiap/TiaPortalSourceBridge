'use strict';
const assert=require('node:assert/strict'),fixture=require('./workbench-fixture.cjs');
(async()=>{
  const target={project_path:'E:/Fixture.ap17',plc_name:'PLC'};
  const report={...target,coverage:{source_mode:'local_cache',blocks_parsed:6,blocks_total:8},
    findings:['warning','warning','info'].map((severity,i)=>({severity,rule:'multiple_writes',subject:'Output'+i,title:'多处写入',
      locations:[{block:'Main',network:i+1,symbol:'Test'+i,statement:'<img src=x onerror=alert(1)>'}]}))};
  const f=await fixture(({route})=>{
    if(route==='/api/io/audit-run')return {id:'a'};
    if(route==='/api/io/audit-status')return {...target,id:'a',state:'completed',result:report};
    if(route==='/api/io/monitor/connect')return {session_id:'m',read_only:true};
    if(route==='/api/io/monitor/read')return {values:{Ready:{value:false,quality:'good',address:'DB10.DBX0.0'},Offline:{value:9,quality:'bad',address:'DB10.DBX0.1',error:'<img src=x onerror=alert(1)>'}}};
    if(route==='/api/io/monitor/disconnect')return {};
  });
  const p=f.page;p.setDefaultTimeout(4200);
  const widths=async()=>{
    for(const width of [390,768,1152,1440]){
      await p.setViewportSize({width,height:800});
      assert.ok(await p.evaluate(()=>{const e=document.querySelector('main .tab-content.active');return e.scrollWidth<=e.clientWidth+1&&document.documentElement.scrollWidth<=innerWidth+1;}),'overflow at '+width);
    }
  };
  try{
    await p.evaluate(()=>{
      window.cylinderIoState=()=>({id:'fixture',target:BridgeUI.target()});
      switchTab('audit');window.auditSync();
    });
    await p.click('#auditRun');await p.waitForSelector('#auditMetrics');
    assert.equal(await p.locator('#auditGuide').isVisible(),false);
    assert.deepEqual(await p.locator('#auditMetrics strong').allTextContents(),['3','2','1','6 / 8']);
    await p.locator('#auditMetrics [data-level=warning]').click();
    assert.equal(await p.locator('.audit-finding').count(),2);
    await p.fill('#auditSearch','Output1');
    assert.match(await p.locator('.audit-location').textContent(),/Main.*网络 2.*Test1/);
    await p.click('#auditResetFilters');
    assert.equal(await p.locator('.audit-finding').count(),3);
    await p.locator('#auditMetrics [data-level=blocks]').click();
    assert.ok(await p.locator('#auditCoverage').isVisible());
    await p.locator('.audit-finding summary').first().click();
    assert.equal(await p.locator('#auditReport img').count(),0);
    await widths();
    await p.click('#themeToggle');
    await p.evaluate(()=>switchTab('monitor'));
    assert.equal(f.calls.filter(c=>c.route.includes('/monitor/')).length,0);
    await p.locator('#monitorSetup summary').click();
    await p.fill('#monitorTags','Ready | DB10.DBX0.0 | Bool\nOffline | DB10.DBX0.1 | Bool');
    assert.equal(await p.locator('#monitorTagCount').textContent(),'2 项');
    await p.fill('#monitorIp','127.0.0.1');
    await p.click('#monitorConnect');await p.click('#monitorRead');await p.waitForSelector('#monitorValues tbody tr');
    assert.equal(await p.locator('#monitorSessionState').textContent(),'只读已连接');
    const connection=f.calls.find(c=>c.route==='/api/io/monitor/connect');
    assert.ok(connection.body.profile.Tags.every(t=>t.TestWritable===false));
    assert.equal(await p.locator('#monitorValues img').count(),0);
    await p.selectOption('#monitorQuality','bad');
    assert.equal(await p.locator('#monitorValues tr[data-quality]:visible').count(),1);
    assert.match(await p.locator('#monitorValues tr[data-quality]:visible').textContent(),/Offline.*未知.*DB10.DBX0.1/);
    await p.fill('#monitorValueSearch','Ready');assert.match(await p.textContent('.monitor-empty'),/没有符合/);
    await p.fill('#monitorValueSearch','');await widths();
    f.setStatus({target_token:'new'});
    await p.evaluate(()=>fetchStatus(true));
    await p.waitForFunction(()=>document.getElementById('monitorSessionState').textContent==='原目标未断开');
    assert.equal(await p.locator('#monitorValues tr').count(),0);
    assert.ok(await p.locator('#monitorRead').isDisabled());
    await p.click('#monitorDisconnect');await p.waitForFunction(()=>!document.getElementById('monitorConnect').disabled);
    await p.evaluate(()=>switchTab('audit'));
    assert.ok(await p.locator('#auditStale').isVisible());
    assert.ok(await p.locator('#auditExport').isDisabled());
    assert.deepEqual(f.calls.filter(c=>c.route.includes('/monitor/')).map(c=>c.route.split('/').pop()),['connect','read','disconnect']);
    assert.deepEqual(f.errors,[]);
    console.log('PASS: report severity, evidence and coverage controls, read-only values and filters, session isolation, both themes, four widths, no TIA calls.');
  }finally{await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
