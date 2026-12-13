'use strict';
const assert=require('node:assert/strict'), path=require('node:path'), fs=require('node:fs'),fixture=require('./workbench-fixture.cjs');
(async()=>{
  const assets=process.env.TIA_WORK_PAGES_OUTPUT;
  if(assets)fs.mkdirSync(assets,{recursive:true});
  const jobs=new Map();
  const title='OP100 测试画面';
  const groups=['设备状态','运行参数','系统/诊断'];
  const pages=groups.map((g,i)=>({kind:'screens',name:title,group_path:g,protected_page:i===2})).concat([{kind:'screen_templates',name:'标准页头',group_path:'通用'}]);
  const parts=['工位状态','启动','停止','状态指示','当前工步','监测值','手动控制','报警信息'];
  const ctrl=parts.map((name,i)=>{
    const left=34+(i%3)*250,top=46+Math.floor(i/3)*130;
    return {name,type:i%3===0?'TextField':'Button',key:'k'+i,left,top,width:202,height:64,text:name,editable:true,
      fields:[['Left',left],['Top',top],['Width',202],['Height',64],['Text',name]].map(([label,value],j)=>({key:'f'+i+'-'+j,label,kind:j===4?'text':'number',value:String(value)}))};
  });
  const demo={name:title,width:800,height:480,controls:ctrl};
  const f=await fixture(({route,body,calls})=>{
    if(route.startsWith('/api/io/hmi-editor/')){
      const key=route.split('/').pop();
      if(key==='status')return {state:'completed',data:jobs.get(body.job_id)};
      const job_id='job'+calls.length;
      if(key==='catalog')jobs.set(job_id,body.hmi_name?{objects:pages}:{hmis:['OP100 / HMI']});
      if(key==='read')jobs.set(job_id,{snapshot_id:'snap',model:{...demo,name:body.name,read_only:!!body.protected_page,reasons:body.protected_page?['特殊控件只读']:[]},tags:[],screens:[],text_lists:[]});
      return {job_id};
    }
    if(route==='/api/logs')return {mcp_log:'GET 工程目录\n查询 失败 <img src=x>\n已连接',error_log:'ERR 12',compile_log:'OK'};
    if(route==='/api/io/tasks')return {jobs:['cylinder','download','hmi'].map((kind,i)=>({kind,id:'abc'+i,title:'任务 '+i,state:i?'completed':'needs_review'}))};
    if(route==='/api/simulation/status')return {available:true,instances:[{instance_name:'BridgeSim_Test',state:'Run',communication:'Softbus',instance_id:5}]};
    if(route==='/api/io/review/list')return [{id:'a',label:'Alpha',count:1},{id:'b',label:'Beta',count:2}];
    if(route==='/api/backups')return {status:200,json:[]};
  });
  const p=f.page; p.setDefaultTimeout(4600);
  async function go(t){await p.evaluate(t=>switchTab(t),t);}
  async function snap(t){if(assets){await p.waitForTimeout(300);await p.screenshot({path:path.join(assets,t+'.png')});}}
  try{
    await p.setViewportSize({width:1560,height:980});await p.click('#themeToggle');await p.mouse.move(0,0);
    await go('simulation');await p.getByRole('button',{name:'用于预检'}).click();
    assert.equal(await p.inputValue('#downloadInstance'),'BridgeSim_Test');
    assert.ok(await p.evaluate(()=>document.querySelector('#simSections').getBoundingClientRect().bottom<=document.querySelector('#downloadPanel').getBoundingClientRect().top));
    assert.ok(await p.isDisabled('#downloadApply'));
    await p.click('#simSections [aria-controls=simPeripheralPanel]');await p.fill('#peripheralInstance','LocalTest');
    await p.keyboard.press('Control+k');await p.fill('#featureDialog input','下载预检');await p.keyboard.press('Enter');
    assert.equal(await p.inputValue('#downloadInstance'),'BridgeSim_Test');assert.ok(await p.isVisible('#downloadInstance'));
    await snap('simulation');
    await p.click('#simSections [aria-controls=simPeripheralPanel]');assert.equal(await p.inputValue('#peripheralInstance'),'LocalTest');
    await go('logs');await p.waitForFunction(()=>document.querySelector('#logsDisplay').textContent.includes('GET'));
    await p.fill('#logSearch','失败');assert.equal(await p.textContent('#logsDisplay'),'查询 失败 <img src=x>');assert.equal(await p.locator('#logsDisplay img').count(),0);
    await go('tasks');await p.locator('.task-filters button').filter({hasText:'仿真装载'}).click();
    assert.equal(await p.locator('.task-workspace tbody tr').count(),1);
    await p.locator('.task-controls button').click();assert.equal(await p.locator('.task-workspace tbody tr').count(),3);
    await go('diff');await p.click('#reviewRefresh');
    await p.selectOption('#reviewBefore','a');await p.selectOption('#reviewAfter','b');await p.click('#reviewSwap');
    assert.equal(await p.inputValue('#reviewBefore'),'b');assert.equal(await p.inputValue('#reviewAfter'),'a');
    await go('maintenance');assert.equal(await p.inputValue('#maintenanceSnapshot'),'a');
    assert.ok(await p.isDisabled('#sourceWriteApply'));
    await go('hmi-editor');await p.click('#heDevices');await p.selectOption('#heHmi','OP100 / HMI');await p.click('#heCatalog');
    await p.waitForSelector('#heTree button');
    assert.equal(await p.locator('#heTree button').count(),4);
    await p.fill('#heFindPage','运行参数');await p.click('#heTree button');
    await p.click('#heControls button:nth-child(2)');
    assert.equal(f.calls.find(c=>c.route.endsWith('/hmi-editor/read')).body.group_path,'运行参数');
    await p.fill('#heFindPage','');await snap('hmi');
    await p.fill('[data-field="f1-4"]','测试草稿');await p.locator('[data-field="f1-4"]').blur();
    assert.ok(await p.locator('#heTree button').first().isDisabled());
    await p.click('#heUndo');await p.fill('#heFindPage','诊断');await p.click('#heTree button');await p.waitForSelector('#heProtected');
    await p.click('#heControls button:nth-child(2)');assert.ok(await p.isDisabled('[data-field="f1-4"]'));
    assert.ok(await p.isDisabled('#hePreview'));assert.ok(await p.isDisabled('#heApply'));
    for(const width of [1366,960,768,390]){
      await p.setViewportSize({width,height:820});
      assert.ok(await p.evaluate(()=>{const e=document.querySelector('#tab-hmi-editor');return e.scrollWidth<=e.clientWidth+2;}),'HMI width '+width);
    }
    f.setStatus({target_token:'other',target_plc:'Other'});await p.evaluate(()=>fetchStatus(true));
    assert.equal(await p.locator('#heTree button').count(),0);
    assert.equal(await p.locator('#heControls button').count(),0);
    assert.equal(f.calls.filter(c=>/\/(?:apply|run|download-apply|download-preflight|start)$/.test(c.route)).length,0);
    assert.deepEqual(f.errors,[]);
    console.log('PASS: simulation selection, isolation and search navigation, log escaping, task filters, snapshot swap, HMI group identity, draft lock, protected screen and target change.');
  }finally{await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
