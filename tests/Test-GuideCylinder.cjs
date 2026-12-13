'use strict';
// All HTTP traffic is fulfilled by the existing browser fixture, including writes.
const assert=require('node:assert/strict'), fixture=require('./workbench-fixture.cjs');
const old=['旧气缸伸出到位I1.0','旧气缸伸出阀Q1.0'];
const pins=['i_Wpos','oOutput_W'];
const xml=`<Document><SW.Blocks.FB><AttributeList><Interface><Sections><Section Name="Static"><Member Name="Z01" Datatype="&quot;Cylinder.FB&quot;"/></Section></Sections></Interface></AttributeList><ObjectList>
  <SW.Blocks.CompileUnit><AttributeList><NetworkSource><FlgNet xmlns="http://www.siemens.com/automation/Openness/SW/NetworkSource/FlgNet/v4"><Parts>
  ${old.map((name,i)=>`<Access Scope="GlobalVariable" UId="${i+1}"><Symbol><Component Name="${name}"/></Symbol></Access>`).join('')}
  <Call UId="100"><CallInfo Name="Cylinder.FB" BlockType="FB"><Instance Scope="LocalVariable"><Component Name="Z01"/></Instance>
  <Parameter Name="i_Wpos" Section="Input" Type="Bool"/><Parameter Name="oOutput_W" Section="Output" Type="Bool"/></CallInfo></Call></Parts><Wires>
  <Wire><Powerrail/><NameCon UId="100" Name="en"/></Wire>
  ${pins.map((pin,i)=>`<Wire><IdentCon UId="${i+1}"/><NameCon UId="100" Name="${pin}"/></Wire>`).join('')}
  </Wires></FlgNet></NetworkSource></AttributeList></SW.Blocks.CompileUnit></ObjectList></SW.Blocks.FB></Document>`;
const areas=['I','Q'],points=areas.flatMap((area,j)=>[0,1,2].map(i=>({id:area+i,area,address:area+'1.'+i,symbol:'"'+(i===0?old[j]:area+'1.'+i)+'"',availability:i===0?'used':'unused',bank:'station'})));
(async()=>{
  const writes=[];
  const f=await fixture(({route,body})=>{
    if(route==='/api/io/read')return {id:'sample'};
    if(route==='/api/io/status')return {state:'completed'};
    if(route==='/api/io/data')return {groups:[],tables:[],page:1,page_size:100,total:0,total_all:0,rows:[],warnings:[]};
    if(route==='/api/io/cylinder-blocks')return {blocks:[{id:'host',name:'HostCylinder',group:'Cylinders'}]};
    if(route==='/api/io/cylinder-template')return {xml,host:'HostCylinder',hash:'host-v1',project:'E:/Fixture.ap17',plc:'PLC',members:{},writes:{},readAt:'2026-01-01',points};
    if(route==='/api/io/cylinder-templates')return {context:{sample_fingerprint:'a'.repeat(64)},matches:!!body.rules,template:body.rules?{rules:body.rules}:null};
    if(route==='/api/io/cylinder-batch-preview')return {summary:{cylinders:body.batch,blocks:2}};
    if(route==='/api/io/cylinder-apply'){writes.push(body);return {id:'a'.repeat(32)};}
    if(route==='/api/io/cylinder-apply-status')return {id:'a'.repeat(32),state:'completed',message:'已编译并保存',result:{saved:true}};
  });
  const p=f.page;p.setDefaultTimeout(5500);
  const expectStep=async i=>p.waitForSelector('#tab-cylinder .cy-step:nth-child('+i+')[aria-current=step]');
  const widthCheck=async()=>{
    for(const width of [1440,768,390]){
      await p.setViewportSize({width,height:860});
      const overflow=await p.locator('#tab-cylinder').evaluate(e=>e.scrollWidth-e.clientWidth);
      assert.ok(overflow<=1,'overflow '+overflow+' at '+width);
    }
    await p.setViewportSize({width:1440,height:860});
  };
  try{
    await p.click('nav [data-tab="cylinder"]');await expectStep(1);
    await widthCheck();
    assert.ok(await p.isDisabled('#tab-cylinder .cy-step:nth-child(2)'));
    await p.click('#cyCached');
    await p.waitForSelector('#cyHost option[value=host]',{state:'attached'});
    await p.selectOption('#cyHost','host');await p.waitForSelector('#cySave:enabled');await widthCheck();
    await p.click('#cySave');await expectStep(2);await widthCheck();
    const fill=async i=>{
      await p.fill('#cyDisplayName','测试气缸'+i);await p.fill('#cyName','Z0'+(i+1));
      for(const j of [0,1])await p.selectOption('#cyPoints [data-pin="'+pins[j]+'"]',areas[j]+i);
    };
    await fill(1);await p.click('#cyGenerate');await expectStep(3);await widthCheck();
    assert.match(await p.textContent('#cyCode'),/Z02/);
    await p.click('#tab-cylinder .cy-step:nth-child(2)');
    assert.equal(await p.inputValue('#cyDisplayName'),'测试气缸1');
    await p.click('#cyGenerate');await expectStep(3);
    await p.click('#tab-cylinder .cy-step:nth-child(2)');await p.fill('#cyDisplayName','测试气缸1A');
    assert.ok(await p.isDisabled('#tab-cylinder .cy-step:nth-child(3)'));
    await p.click('#cyBatchAdd');await fill(1);await p.click('#cyBatchAdd');
    await expectStep(2);
    assert.ok(await p.isDisabled('#tab-cylinder .cy-step:nth-child(3)'));
    assert.match(await p.textContent('#cyBatchStatus'),/未加入/);
    await fill(2);await p.click('#cyBatchAdd');await p.click('#cyGenerate');await expectStep(3);
    assert.match(await p.textContent('#cyWarnings'),/2 个气缸/);
    assert.equal(writes.length,0);
    await p.click('#cyApplyPreview');await expectStep(4);
    await p.waitForSelector('#cyApplySummary button');await widthCheck();
    assert.equal(writes.length,1);assert.equal(writes[0].batch.length,2);
    await p.click('#tab-cylinder .cy-step:nth-child(1)');
    assert.ok(await p.isVisible('#cyLive'));
    assert.ok(await p.isDisabled('#tab-cylinder .cy-step:nth-child(2)'));
    await p.click('#tab-cylinder .cy-hmi > summary');
    assert.ok(await p.isVisible('#hmiCompanionName'));
    assert.deepEqual(f.errors,[]);
    console.log('PASS: cylinder wizard stages, draft invalidation, duplicate batch handling, one mocked submission, HMI access and responsive layout.');
  }catch(e){
    console.error(await p.locator('#tab-cylinder').innerText(),f.errors);throw e;
  }finally{await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
