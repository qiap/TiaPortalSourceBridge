const assert = require('node:assert/strict');
const fixture = require('./workbench-fixture.cjs');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');

function checkPanelTimer() {
  const events = {};
  let tab = 'home', started = 0, stopped = 0, syncs = 0;
  const listen = (name, fn) => { events[name] = fn; };
  const window = {addEventListener:listen};
  const document = {hidden:false, addEventListener:listen, getElementById:id => ({
    closest:() => ({classList:{contains:() => tab === id}})
  })};
  vm.runInNewContext(fs.readFileSync(path.join(__dirname,'../web/panel-watch.js'),'utf8'), {
    window, document, setInterval:() => ++started, clearInterval:() => ++stopped
  });
  window.DashboardPanels.watch('io', () => syncs++);
  assert.equal(started,0,'no timer for an inactive panel');
  tab = 'io'; events['bridge-tab-change']();
  window.DashboardPanels.watch('io', () => {});
  assert.equal(started,1,'visible watchers share one timer');
  document.hidden = true; events.visibilitychange();
  assert.equal(stopped,1);
  document.hidden = false; events.visibilitychange();
  assert.equal(started,2);
  tab = 'home'; events['bridge-tab-change']();
  assert.equal(stopped,2,'last visible watcher releases the timer');
  const previous = syncs;
  window.currentStatus = {target_token:'new'};
  events['bridge-target-change']();
  assert.equal(syncs,previous+1,'hidden panels invalidate on target changes');
  assert.equal(started,2);
}

(async () => {
  checkPanelTimer();
  let selection = {cancelled:false,path:'E:\\工程 A\\设备.als21'};
  const config = {mcpServers:{'tia-portal':{command:'D:\\桥 接\\TiaPortalSourceBridge.exe',args:['mcp-client']}}};
  let second=false, summaryFails=false;
  let maintenance={enabled:true,idle_seconds:5,catalog_seconds:30};
  const f = await fixture(({route,query,body}) => {
    if (route === '/api/project/browse') return selection;
    if (route === '/api/io/ai-skill/status') return {clients:[],mcp_config:config};
    if (route === '/api/io/index-check') {
      if(body.target_token){
        assert.deepEqual(body,{project_path:'E:/Fixture.ap17',plc_name:'PLC',target_token:'token',enabled:false,idle_seconds:8,catalog_seconds:65});
        maintenance=body;
      }
      return {status:200,json:{settings:maintenance,status:{state:'complete',pending:2,last_utc:'2026-11-09T11:12:13Z',last_ms:62,message:'索引更新成功',scope:'PLC'}}};
    }
    if (route === '/api/index/summary') return summaryFails?{status:409,json:{error:'目录已变化'}}:{has_index:true,layers:[],
      total_objects:11,ready:4,stale:2,errors:1,unverified:3,catalog_only:1,pending:7};
    if (route === '/api/index/search' && second) return [{kind:'plc.type',name:'OtherType',owner:'PLC',state:'catalog_only'}];
    if (route === '/api/index/search') return [
      {kind:'plc.type',id:'u',content_hash:'h1',name:'Motor',owner:'PLC',group:'Line/A',unit_name:'Unit',state:'ready'},
      {kind:'plc.tags',id:'t',content_hash:'h2',name:'Signals',owner:'PLC',group:'Line/B',state:'ready'},
      {kind:'plc.type',id:'x',name:'Future',owner:'PLC',state:'catalog_only'}];
    if (route === '/api/index/declarations') {
      assert.equal(query.target_token,'token');
      assert.equal(query.plc_name,'PLC');
      assert.equal(query.hash,query.id==='u'?'h1':'h2');
      const offset=Number(query.offset),type=query.id==='u',count=type?101:1;
      const items=Array.from({length:Math.min(100,count-offset)},(_,i)=>({text:type?'X'+(i+offset)+' : Int':'Ready address=%I0.1',location:'<decl>'}));
      return {name:type?'Motor':'Signals',source:'index_cache',indexed_utc:'2026-11-01',total:count,items};
    }
  });
  const p=f.page;
  try {
    await p.evaluate(()=>{
      Object.defineProperty(navigator,'clipboard',{configurable:true,value:{writeText:async text=>window.copied=text}});
      openProjectModal();
    });
    await p.locator('#browseProject').click();
    await p.waitForFunction(()=>document.getElementById('switchProjectInput').value.endsWith('.als21'));
    selection={cancelled:true,path:''};
    await p.locator('#browseProject').click();
    await p.getByText('已取消选择。',{exact:true}).waitFor();
    assert.equal(await p.locator('#switchProjectInput').inputValue(),'E:\\工程 A\\设备.als21');
    selection={status:400,json:{error:'当前服务没有交互桌面'}};
    await p.locator('#browseProject').click();
    await p.locator('#browseProjectNotice').getByText('当前服务没有交互桌面').waitFor();
    assert.equal(f.calls.filter(c=>c.route==='/api/project/switch').length,0);
    await p.evaluate(()=>{closeProjectModal();switchTab('tools');});
    await p.locator('#aiSkillCopy').click();
    assert.deepEqual(JSON.parse(await p.evaluate(()=>window.copied)),config);
    await p.evaluate(()=>{switchTab('index');window.IndexBrowser.search();});
    await p.locator('#idxCheckTime').getByText(/耗时 62 毫秒/).waitFor();
    await p.locator('#idxReady').getByText('4',{exact:true}).waitFor();
    assert.equal(await p.locator('#idxUnverified').textContent(),'3');
    assert.equal(await p.locator('#idxPending').textContent(),'7');
    await p.locator('#idxAuto').uncheck();
    await p.locator('#idxIdle').fill('8');
    await p.locator('#idxInterval').fill('65');
    await p.evaluate(()=>fetchStatus(true));
    assert.equal(await p.locator('#idxInterval').inputValue(),'65','a status refresh preserves edits');
    await p.locator('#idxSave').click();
    await p.locator('#idxSettingsNote').getByText(/已保存/).waitFor();
    assert.equal(await p.locator('#idxCheckState').textContent(),'自动核查已关闭');
    assert.equal(f.calls.filter(c=>c.route==='/api/action/run').length,0,'viewing and saving settings do not trigger index builds');
    await p.getByRole('button',{name:'Motor',exact:true}).click();
    const pane=p.locator('#indexDeclarations');
    await pane.getByText('X0 : Int',{exact:true}).waitFor();
    await pane.getByRole('button',{name:'下一页'}).click();
    await pane.getByText('X100 : Int',{exact:true}).waitFor();
    await p.getByRole('button',{name:'Signals',exact:true}).click();
    await pane.getByText('Ready address=%I0.1',{exact:true}).waitFor();
    assert.equal(await p.getByRole('button',{name:'Future',exact:true}).count(),0);
    await p.getByRole('row').filter({has:p.getByRole('button',{name:'Motor',exact:true})}).getByText('复制路径').click();
    assert.equal(await p.evaluate(()=>window.copied),'PLC/Unit/Line/A/Motor');
    await p.evaluate(()=>{
      window.wakes={io:0,index:0};
      BridgeUI.watch('recRun',()=>wakes.io++);
      BridgeUI.watch('indexTableBody',()=>wakes.index++);
      wakes.io=0;wakes.index=0;
      BridgeUI.tick();BridgeUI.tick();
    });
    assert.deepEqual(await p.evaluate(()=>wakes),{io:0,index:2});
    second=true;
    f.setStatus({active_project:'E:/Other.ap17',target_token:'changed'});
    await p.evaluate(()=>fetchStatus(true));
    await pane.waitFor({state:'hidden'});
    await p.locator('#indexTableBody').getByText('OtherType',{exact:true}).waitFor();
    assert.equal(await p.getByRole('button',{name:'Motor',exact:true}).count(),0);
    summaryFails=true;
    f.setStatus({active_project:'E:/Third.ap17',target_token:'third'});
    await p.evaluate(()=>fetchStatus(true));
    await p.locator('#indexCoverage').getByText('目录已变化').waitFor();
    assert.equal(await p.locator('#indexTableBody tr').count(),0);
    assert.deepEqual(f.errors,[]);
    console.log('PASS: desktop picker, cancellation, target-bound declarations, paging, clipboard and inactive-tab scheduling');
  } finally {await f.close();}
})().catch(error=>{console.error(error);process.exitCode=1;});
