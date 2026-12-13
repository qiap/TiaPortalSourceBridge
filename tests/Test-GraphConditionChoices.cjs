'use strict';
const assert=require('node:assert/strict');
const fixture=require('./workbench-fixture.cjs');
(async()=>{
  const row=(symbol,type,expected)=>({symbol,tag:symbol,mode:'observe',type,expected,description:symbol,write_tag:'',write_value:false,delay_ms:0});
  const compare={...row('LeftId','udint',null),expected_tag:'RightId',expected_symbol:'RightId'};
  const plan={sequence:0,active_type:'int',active_tag:'Inst.S_NO',steps:[{number:1,name:'前步'},{number:2,name:'后步'}],
    edges:[{id:'e1',from:1,to:2,expression:'NOT Using OR LeftId = RightId',warning:'选择测试分支',
      timeout_ms:1000,conditions:[],alternatives:[[row('Using','bool',false)],[compare]]}]};
  let saved;
  const f=await fixture(({route,body})=>{
    if(route==='/api/io/review/list')return [{id:'snap',created_utc:'now'}];
    if(route==='/api/io/review/graph-list')return [{id:'fb',name:'Test'}];
    if(route==='/api/io/graph-test/load')return {plan:saved||plan,saved:!!saved,revision:saved?'1':'',sequence_count:1};
    if(route==='/api/io/graph-test/save'){saved=body.plan;return {revision:'1'};}
  });
  try {
    const page=f.page;await page.evaluate(()=>switchTab('simulation'));await page.click('#simSections [aria-controls="graphTestPanel"]');
    await page.locator('#gtRefresh').click();await page.locator('#gtStepList').selectOption('2');
    assert.equal(await page.locator('#gtEdges fieldset').count(),0);
    await page.getByRole('button',{name:/使用分支 2/}).click();
    const rhs=page.getByLabel('比较变量（实时期望值）');assert.equal(await rhs.inputValue(),'RightId');
    assert.equal(await page.locator('#gtEdges fieldset').count(),1);
    await rhs.fill('UpdatedId');await page.locator('#gtSave').click();await page.waitForFunction(()=>document.getElementById('gtSave').disabled);
    assert.equal(saved.edges[0].conditions[0].expected_tag,'UpdatedId');assert.equal(saved.edges[0].conditions[0].expected,null);
    page.once('dialog',d=>d.accept());await page.getByRole('button',{name:/使用分支 1/}).click();
    assert.equal(await page.locator('#gtEdges fieldset').count(),1);
    assert.equal(await page.getByLabel('观察变量',{exact:true}).inputValue(),'Using');
    assert.equal(await page.getByLabel('期望值',{exact:true}).inputValue(),'false');assert.deepEqual(f.errors,[]);
    console.log('PASS: GRAPH OR branch selection and saved dynamic comparison in dashboard.');
  } finally {await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
