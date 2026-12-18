'use strict';
const assert=require('node:assert/strict'), fixture=require('./workbench-fixture.cjs');
(async()=>{
  const xml={before_xml:'<FlgNet>A</FlgNet>',after_xml:'<FlgNet>B</FlgNet>'};
  const before={formulas:['Ready ← Enable AND Block'],title:'示例',outputs:['Ready']};
  const after={...before,formulas:['Ready ← Enable AND NOT Block']};
  const net={number:1,before,after,inputs:['Enable','Block'],outputs:['Ready'],changes:['P2 常开 Block → P2 常闭 Block']};
  const model={block:'Demo',networks:[net,{number:2,error:'未支持的指令 TON'}],unsupported:1,compare:true,scope:'仅限独立网络'};
  const record={id:'a'.repeat(32),fingerprint:'b'.repeat(64),blocks:['<img src=x>'],tool:'tia_write_logic_patch',created:new Date().toISOString(),state:'pending'};
  let approvals=0,slow=false;
  const f=await fixture(async({route,body})=>{
    if(!route.startsWith('/api/io/change-review/'))return;
    switch(route.split('/').pop()){
      case 'sample':return xml;
      case 'lad':{
        if(!body.network)return model;
        const rows=(body.cases||[{inputs:{Enable:true,Block:false}},{inputs:{Enable:false,Block:false}}])
          .map(({inputs,expected={}},i)=>({inputs,expected,index:i+1,label:'例 '+i,before:{Ready:false},after:{Ready:inputs.Enable},changed:inputs.Enable?['Ready']:[],mismatches:[]}));
        if(slow) await new Promise(r=>setTimeout(r,250));
        return {network:net,rows,compare:true,exhaustive:!body.cases,total:rows.length,changed:rows.filter(x=>x.changed.length).length,asserted:0,failed:0};
      }
      case 'list':return {items:[record],required:false};
      case 'detail':return {review:record,semantic:{status:'structural',changes:[],lad:[{number:1,before:before.formulas,after:after.formulas,changes:net.changes}]},source:{name:'Demo',group:'/',before:xml.before_xml,after:xml.after_xml}};
      case 'decision':
        assert.equal(body.target_token,'token');assert.equal(body.fingerprint,record.fingerprint);
        assert.equal(body.confirm,true);approvals++;
        record.state=body.approve?'approved':'rejected';return record;
      default:throw Error('unexpected request');
    }
  });
  const {page:p}=f;
  p.setDefaultTimeout(4000);
  try {
    await p.evaluate(()=>switchTab('diff'));
    await p.getByRole('button',{name:'LAD 离线对照',exact:true}).click();
    await p.click('#ladSample');await p.waitForSelector('#ladRun');
    assert.equal(await p.isEnabled('#ladAnalyze'),true);assert.equal(await p.isEnabled('#ladSample'),true);
    assert.match(await p.textContent('#ladLab'),/常开 Block → P2 常闭/);
    await p.click('#ladAll');await p.waitForSelector('#ladExport');
    assert.equal(await p.locator('#ladLab tbody tr').count(),1);
    await p.uncheck('#ladOnlyChanges');
    assert.equal(await p.locator('#ladLab tbody tr').count(),2);
    await p.locator('#ladLab .lad-inputs input').first().check();
    assert.equal(await p.locator('#ladExport').count(),0);
    await p.click('#ladRun');await p.waitForSelector('#ladExport');
    assert.match(await p.textContent('#ladLab'),/试算 1 组/);
    slow=true;await p.click('#ladAll');await p.selectOption('#ladNetwork','2');
    await p.waitForTimeout(330);
    assert.match(await p.textContent('#ladLab'),/TON/);assert.equal(await p.locator('#ladExport').count(),0);
    await p.getByRole('button',{name:'AI 变更审批',exact:true}).click();await p.click('#approvalOpen0');
    await p.waitForSelector('#reviewAck');assert.equal(await p.locator('#changeApproval img').count(),0);
    assert.ok(await p.isDisabled('#approvalAccept'));
    await p.check('#reviewAck');p.once('dialog',d=>d.dismiss());await p.click('#approvalAccept');
    assert.equal(approvals,0);
    await p.click('#approvalToLad');await p.waitForSelector('#ladRun');
    assert.match(await p.textContent('#ladStatus'),/审批方案/);
    await p.getByRole('button',{name:'AI 变更审批',exact:true}).click();
    await p.click('#approvalOpen0');await p.check('#reviewAck');
    p.once('dialog',d=>d.accept());await p.click('#approvalAccept');
    await p.waitForFunction(()=>document.querySelector('#approvalStatus').textContent.includes('已批准'));
    assert.equal(approvals,1);
    await p.click('#approvalOpen0');await p.waitForSelector('#approvalToLad');
    assert.equal(await p.locator('#approvalAccept').count(),0);
    assert.deepEqual(f.calls.filter(c=>c.route.startsWith('/api/')&&/apply|download|compile|save-project/.test(c.route)),[]);
    assert.deepEqual(f.errors,[]);
    console.log('PASS: offline LAD controls, delayed replies, review navigation, text escaping, cancellation and approval without execution.');
  } finally {await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
