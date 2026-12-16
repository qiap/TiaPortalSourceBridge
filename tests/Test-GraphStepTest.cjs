'use strict';
const assert = require('node:assert/strict');
const fixture = require('./workbench-fixture.cjs');

async function test() {
  let captured=false, stored=null, revision='', captureError=true, pollState='failed';
  let task=null;
  const plan={
    sequence:0, active_tag:'', active_type:'int', topology_warning:'',
    steps:[{number:10,name:'待机',notes:''},{number:11,name:'夹紧',notes:''}],
    edges:[{id:'T1',from:10,to:11,name:'夹紧到位',expression:'sensor',warning:'',timeout_ms:5000,
      conditions:[{symbol:'sensor',description:'确认到位',tag:'Sensor',type:'bool',mode:'observe',expected:true,write_tag:'',write_value:true,delay_ms:0}]}]
  };
  const f=await fixture(({route,body})=>{
    if(route==='/api/simulation/status')return {available:true,instances:[
      {instance_name:'Sim1',communication:'Softbus',state:'Run'},
      {instance_name:'Other',communication:'TCPIP',state:'Run'}]};
    if(route==='/api/io/review/list')return captured?[{id:'snapshot',label:'测试归档',created_utc:'2026-11-01'}]:[];
    if(route==='/api/io/review/capture'){
      if(captureError)return {status:400,json:{error:'索引尚未就绪'}};
      captured=true;return {id:'snapshot'};
    }
    if(route==='/api/io/review/graph-list')return [{id:'fb',group:'工站',name:'自动流程'}];
    if(route==='/api/io/graph-test/load')return {plan:structuredClone(stored||plan),saved:!!stored,revision,sequence_count:1};
    if(route==='/api/io/graph-test/save'){
      stored=structuredClone(body.plan);revision='r1';return {revision};
    }
    if(route==='/api/io/graph-test/run'){
      task=body;return {id:body.run_id,state:'running',target_step:11,current_step:10};
    }
    if(route==='/api/io/graph-test/stop'){pollState='stopped';return {id:body.run_id,state:'stopped'};}
    if(route==='/api/io/graph-test/status')return {id:body.run_id,state:pollState,target_step:11,current_step:10,
      message:pollState==='failed'?'S10 → S11 超时':'正在等待',
      conditions:[{description:'确认夹紧',tag:'Sensor',actual:false,expected:true,met:false}]};
  });
  try {
    const page=f.page, loc=id=>page.locator('#'+id);
    const readyText=(id,text)=>loc(id).getByText(text,{exact:false}).first().waitFor();
    await page.evaluate(()=>switchTab('simulation'));await page.click('#simSections [aria-controls="graphTestPanel"]');
    await loc('gtRefresh').click();await readyText('gtNotice','尚无快照');
    await loc('gtCapture').click();await loc('gtIndex').waitFor();
    captureError=false;
    await loc('gtCapture').click();await loc('gtStepList').waitFor();
    assert.equal(await loc('gtSnapshot').inputValue(),'snapshot');
    assert.equal(await loc('gtBlock').inputValue(),'fb');
    assert.equal(await loc('gtIndex').isVisible(),false);
    await loc('gtActiveTag').fill('Sequence.ActiveStep');
    await loc('gtStepList').selectOption('11');await loc('gtStepNotes').fill('夹紧后开始测量');
    await page.getByLabel('条件作用',{exact:true}).fill('<img src=x>确认夹紧');
    await page.getByLabel('满足方式').selectOption('feedback');
    await page.getByLabel('反馈写入变量').fill('%I1.0');
    await page.getByLabel('反馈延时 ms').fill('250');
    await loc('gtStepList').selectOption('10');await loc('gtStepList').selectOption('11');
    assert.equal(await page.getByLabel('条件作用',{exact:true}).inputValue(),'<img src=x>确认夹紧');
    assert.equal(await page.getByLabel('反馈延时 ms').inputValue(),'250');
    assert.equal(await loc('gtStepNotes').inputValue(),'夹紧后开始测量');
    await page.getByRole('button',{name:'添加测试条件'}).click();
    assert.equal(await loc('gtEdges').locator('fieldset').count(),2);
    await page.getByLabel('观察类型').last().selectOption('int');
    await page.getByLabel('期望值').last().fill('12');
    await loc('gtSave').click();await readyText('gtNotice','测试条件已保存');
    assert.equal(stored.edges[0].conditions[1].expected,12);
    await loc('gtEdges').getByRole('button',{name:'移除此条件'}).last().click();
    await loc('gtSave').click();await page.waitForFunction(()=>document.querySelector('#gtSaveState').textContent==='配置已保存');
    assert.equal(stored.edges[0].conditions.length,1);
    assert.equal(stored.edges[0].conditions[0].write_tag,'%I1.0');
    assert.equal(stored.edges[0].conditions[0].delay_ms,250);
    await loc('gtReload').click();await readyText('gtNotice','已加载');
    await loc('gtStepList').selectOption('11');assert.equal(await loc('gtStepNotes').inputValue(),'夹紧后开始测量');
    assert.equal(await loc('gtWorkspace').locator('img').count(),0);
    await loc('gtInstance').fill('Other');await loc('gtConfirm').check();
    assert.equal(await loc('gtRun').isDisabled(),true);
    assert.match(await loc('gtInstanceStatus').textContent(),/TCPIP/);
    await loc('gtInstance').fill('Sim1');
    assert.equal(await loc('gtConfirm').isChecked(),false);
    await loc('gtRoute').locator('summary').click();await loc('gtRouteAdd').click();
    assert.equal(f.calls.filter(c=>c.route==='/api/io/graph-test/run').length,0);
    await loc('gtConfirm').check();await loc('gtRun').click();
    await readyText('gtRunResult','超时');assert.match(await loc('gtRunResult').textContent(),/确认夹紧.*Sensor.*true.*false.*未满足/);
    assert.deepEqual(task.route,['T1']);
    assert.equal(task.project_path,'E:/Fixture.ap17');assert.equal(task.target_token,'token');
    assert.equal(task.revision,'r1');assert.equal(task.target,11);assert.equal(task.confirm,true);
    pollState='running';await loc('gtConfirm').check();await loc('gtRun').click();await readyText('gtRunResult','正在等待');
    await page.reload();await page.waitForFunction(()=>window.WorkbenchUI && window.currentStatus?.target_token==='token');
    await page.evaluate(()=>switchTab('simulation'));await loc('gtStop').waitFor();
    await loc('gtStop').click();await readyText('gtRunResult','已停止');
    assert.equal(f.calls.filter(c=>c.route==='/api/io/graph-test/run').length,2);
    assert.equal(f.calls.filter(c=>c.route==='/api/io/graph-test/stop').length,1);
    f.setStatus({active_project:'E:/Other.ap17',project_path:'E:/Other.ap17',target_token:'token2'});
    await page.click('#refreshConnection');
    await page.waitForFunction(()=>window.currentStatus?.target_token==='token2');
    await loc('gtControls').waitFor({state:'hidden'});
    assert.equal(await loc('gtRunResult').textContent(),'');
    assert.deepEqual(f.errors,[]);console.log('PASS: GRAPH step condition panel, persistence, simulation controls and diagnostics');
  } finally {await f.close();}
}
test().catch(e=>{console.error(e);process.exitCode=1;});
