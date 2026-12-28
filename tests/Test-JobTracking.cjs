'use strict';
const assert = require('node:assert/strict');
const fs = require('node:fs');
const path = require('node:path');
const vm = require('node:vm');
const fixture = require('./workbench-fixture.cjs');

// Deterministic clock. Exercise the actual tracker, including a non-cooperative fetch.
async function clockChecks() {
  const clock = new Map(), window = {}, messages = [], seen = [];
  let now = 0, seq = 0, reads = 0, settle, signal;
  const tick = async ms => {
    now += ms;
    for (const [id, item] of [...clock]) {
      if (item.at <= now && clock.delete(id)) item.fn();
    }
    await Promise.resolve();
  };
  const src = fs.readFileSync(path.join(__dirname,'../web/job-tracking.js'),'utf8');
  vm.runInNewContext(src, {
    window, AbortController, Date:{now:()=>now},
    setTimeout(fn, ms) { clock.set(++seq, {fn,at:now+ms}); return seq; },
    clearTimeout(id) { clock.delete(id); }
  });
  const {limitMs,create} = window.BridgeJobTracking;
  assert.equal(limitMs, 900000);
  const field = {}, stop = {}, t = create(field,stop,text=>messages.push(text));
  const probe = (read,valid=()=>true) => t.observe({
    id:'job', valid, interval:800, read, progress:r=>seen.push(r.state)
  });
  function hung(id,s) {
    reads++; signal=s;
    return new Promise(resolve=>{settle=resolve;});
  }
  const pending = probe(hung);
  assert.throws(()=>probe(hung),/正在跟踪/);
  await tick(limitMs-1);
  assert.equal(reads,1);
  assert.equal(stop.disabled,false);
  await tick(1);
  assert.equal(await pending,null);
  assert.equal(signal.aborted,true);
  assert.equal(stop.disabled,true);
  assert.equal(field.value,'job');
  assert.equal(field.readOnly,false);
  assert.match(messages[0],/15 分钟.*仅停止前端跟踪，未取消后台执行.*job/);
  assert.equal(clock.size,0);
  const old = settle;
  const second = probe(hung);
  old({id:'job',state:'checking'});
  await tick(1);
  assert.deepEqual(seen,[]);
  assert.equal(reads,2);
  assert.equal(signal.aborted,false);
  stop.onclick(); stop.onclick();
  assert.equal(await second,null);
  assert.equal(messages.length,2);
  assert.equal(signal.aborted,true);
  assert.equal(field.value,'job');
  assert.equal(clock.size,0);
  const third = probe(()=>({id:'job',state:'running'}));
  await tick(0);
  assert.equal(clock.size,2);
  await tick(800);
  assert.deepEqual(seen,['running','running']);
  stop.onclick();
  await tick(limitMs);
  assert.equal(await third,null);
  assert.equal(clock.size,0);
  assert.deepEqual(seen,['running','running']);
  let valid = true;
  const fourth = probe(hung,()=>valid);
  valid=false;
  settle({state:'completed'});
  assert.equal(await fourth,null);
  assert.equal(clock.size,0);
  assert.equal(messages.length,3);
  const fifth = probe(hung);
  now+=limitMs; // tab resumed before the timer callback
  settle({state:'completed'});
  assert.equal(await fifth,null);
  assert.match(messages.at(-1),/15 分钟/);
  assert.equal(await probe(()=>({job_id:'other',state:'completed'})),null);
  assert.match(messages.at(-1),/不符/);
  assert.equal(await probe(()=>{throw Error('offline');}),null);
  assert.match(messages.at(-1),/offline.*未取消后台/);
  assert.equal(await probe(()=>({})),null);
  assert.match(messages.at(-1),/未取得有效/);
  for (const state of ['completed','verified_unsaved','failed','outcome_unknown','needs_review','not_started','cancelled','preview']) {
    const result=await probe(id=>({id,state}));
    assert.equal(result.state,state);
    assert.equal(clock.size,0);
  }
  const interrupted=probe(hung);
  t.reset();
  assert.equal(await interrupted,null);
  assert.equal(field.value,'');
  assert.equal(signal.aborted,true);
  assert.equal(clock.size,0);
  assert.throws(()=>t.observe({id:'   '}),/任务号/);
  console.log('PASS: observer deadline, single flight, late reads, repeated stops, stale target, errors and terminal states');
}

async function browserChecks(){
  const ids={he:'a'.repeat(32),logic:'b'.repeat(32),download:'c'.repeat(32),sourceWrite:'d'.repeat(32)};
  const complete=new Set();
  const f=await fixture(({route,body})=>{
    const id=body.job_id||body.id;
    const state=complete.has(id)?'completed':'running';
    if(route.endsWith('/logic-preview'))return {id:ids.logic,state:'preview',fingerprint:'fp',result:{plan_id:ids.logic,contact_before:{components:['A']},contact_after:{components:['B']},diff:{changes:[]}}};
    if(route.endsWith('/download-preflight'))return {id:ids.download,state:'preview',fingerprint:'fp',result:{id:ids.download,preflight_ready:true,blockers:[]}};
    if(route.endsWith('/parameter-preview'))return {id:ids.sourceWrite,fingerprint:'fp',state:'preview',can_apply:true,patches:[]};
    if(route.endsWith('/hmi-editor/catalog'))return {job_id:ids.he,state:'accepted'};
    if(route.endsWith('/hmi-editor/status'))return {job_id:id,state,data:{hmis:['Fixture HMI']}};
    if(route.endsWith('/source-write/status'))return {id,state,saved:state==='completed'};
    if(route.endsWith('/workbench/job'))return {id,state,kind:id===ids.logic?'logic_plan':'download',result:{id,state}};
    if(route.endsWith('apply'))return {id,state:'accepted'};
  });
  const p=f.page, requests=part=>f.calls.filter(c=>c.route.endsWith(part));
  p.setDefaultTimeout(6000);
  async function check(prefix,input,resume,notice,apply,status,expire=false){
    const id=ids[prefix], stop='#'+prefix+'Stop', field='#'+input;
    await p.waitForFunction(s=>!document.querySelector(s).disabled,stop);
    assert.equal(await p.inputValue(field),id);
    assert.equal(await p.isDisabled('#'+resume),true);
    assert.ok(await p.isVisible(stop));
    if(expire)await p.evaluate(()=>window.expireObservation());
    else await p.click(stop);
    await p.waitForFunction(s=>!document.querySelector(s).disabled,'#'+resume);
    assert.equal(await p.inputValue(field),id);
    assert.match(await p.textContent('#'+notice),/仅停止前端跟踪，未取消后台执行/);
    if(expire)assert.match(await p.textContent('#'+notice),/15 分钟/);
    assert.ok(await p.isDisabled(stop));
    const viewport=p.viewportSize();
    for (const width of [480,800,1366]) {
      await p.setViewportSize({width,height:900});
      assert.ok(await p.locator(field).evaluate(e=>e.clientWidth>0 && e.scrollWidth<=e.clientWidth),
        'task id must fit '+field+' at width '+width);
    }
    if(viewport)await p.setViewportSize(viewport);
    const before=requests(status).length;
    complete.add(id);
    await p.click('#'+resume);
    await p.waitForFunction(s=>!document.querySelector(s).disabled,'#'+resume);
    assert.equal(requests(status).length,before+1);
    const body=requests(status).at(-1).body;
    assert.equal(body.id || body.job_id,id);
    assert.equal(body.target_token,'token');
    assert.equal(requests(apply).length,1);
    assert.ok(await p.isDisabled(stop));
    if(prefix!=='he')assert.ok(await p.isDisabled('#'+prefix+'Apply'));
    assert.doesNotMatch(await p.textContent('#'+notice),/未取消后台/);
  }
  try{
    await p.evaluate(()=>{
      const timeout=window.setTimeout;
      window.setTimeout=(fn,ms,...args)=>{
        if(ms===window.BridgeJobTracking.limitMs)window.expireObservation=fn;
        return timeout(fn,ms,...args);
      };
      switchTab('hmi-editor');
    });
    await p.click('#heDevices');
    await check('he','heJobId','heCheck','heStatus','/hmi-editor/catalog','/hmi-editor/status',true);
    assert.match(await p.textContent('#heHmi'),/Fixture HMI/);
    await p.evaluate(()=>{switchTab('diff');document.getElementById('tab-diff').showSubview(document.getElementById('logicPatch'));});
    await p.fill('#logicBlock','Fixture');await p.fill('#logicUnit','1');await p.fill('#logicContact','2');
    await p.selectOption('#logicNegated','true');await p.click('#logicPreviewButton');
    await p.waitForFunction(()=>document.getElementById('logicPlanId').value);
    await p.check('#logicConfirm');await p.click('#logicApply');
    await check('logic','logicPlanId','logicResume','logicNotice','/logic-apply','/workbench/job');
    await p.evaluate(()=>switchTab('simulation'));
    await p.click('#simSections [aria-controls="downloadPanel"]');
    await p.fill('#downloadInstance','BridgeSim_Test');
    await p.click('#downloadPreflight');
    await p.waitForFunction(()=>document.getElementById('downloadRecordId').value);
    await p.check('#downloadConfirm');await p.click('#downloadApply');
    await check('download','downloadRecordId','downloadResume','downloadNotice','/download-apply','/workbench/job',true);
    await p.evaluate(()=>{
      switchTab('maintenance');
      const after=document.getElementById('reviewAfter');after.append(new Option('Fixture','example'));after.value='example';
      window.DashboardPanels.tick();
    });
    await p.fill('#sourceParameterId','parameter');await p.click('#sourceParameterPreview');
    await p.waitForFunction(()=>document.getElementById('sourceWriteStatus').textContent.includes('已生成'));
    await p.check('#sourceWriteConfirm');await p.click('#sourceWriteApply');
    await check('sourceWrite','sourceWriteJobId','sourceWriteCheck','sourceWriteStatus','/source-write/apply','/source-write/status');
    assert.match(await p.textContent('#sourceWriteStatus'),/保存完成/);

    // A manually entered job only sends status. A target switch invalidates every old observer.
    const other='e'.repeat(32);
    await p.fill('#sourceWriteJobId',other);
    await p.click('#sourceWriteCheck');
    await p.waitForFunction(()=>!document.getElementById('sourceWriteStop').disabled);
    await p.waitForFunction(()=>document.getElementById('sourceWriteResult').textContent.includes('进行中')||document.getElementById('sourceWriteResult').textContent.includes('执行中'));
    assert.equal(requests('/source-write/status').at(-1).body.id,other);
    f.setStatus({target_token:'different'});
    await p.evaluate(async()=>{await fetchStatus(true);window.DashboardPanels.tick();});
    await p.waitForFunction(()=>document.getElementById('sourceWriteStop').disabled);
    for (const s of ['#sourceWriteJobId','#heJobId','#logicPlanId','#downloadRecordId'])assert.equal(await p.inputValue(s),'');
    assert.equal(requests('/source-write/apply').length,1);
    assert.deepEqual(f.calls.filter(c=>/cancel|\/stop$/.test(c.route)),[]);
    assert.deepEqual(f.errors,[]);
    console.log('PASS: HMI, LAD, simulation and source write stop/deadline, resume by id, no resubmit, target isolation');
  }finally{await f.close();}
}

(async()=>{await clockChecks();await browserChecks();})().catch(e=>{console.error(e);process.exitCode=1;});
