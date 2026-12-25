'use strict';
const assert=require('node:assert/strict');
const fixture=require('./workbench-fixture.cjs');
(async()=>{
  const log=['completed','warning','failed','running'].map((status,i)=>({source:'MCP',action:['tia_list_blocks','tia_compile_plc','tia_connect','tia_read_block'][i],target:'E:/Line/OP100/DemoLine_V17.ap17',started:'2026-12-12T08:30:40Z',updated:'2026-12-12T08:30:41Z',status,message:i===2?'网络中断 <img src=x>':'核对完成'}));
  log[1].stages={write:'not_run',compile:'warning',readback:'unknown',save:'not_run',download:'not_run',behavior:'unverified'};
  log[1].next_action='查看编译警告 <img src=x>';
  const poll={...log[0],action:'tia_list_open_projects'};
  log.push(poll,poll,{...poll,status:'failed',message:'发现失败'},{...log[0]});
  const f=await fixture(({route})=>{
    if(route==='/api/execution-log')return {tasks:log};
    if(route==='/api/mcp-control')return {windows:{user:'test',group:'TIA',message:'test'},host:{state:'running',pid:23}};
    if(route==='/api/tools')return {status:200,json:[{name:'tia_read_block',description:'读取',safe:true,category:'TIA'}]};
    if(route==='/api/backups')return {status:200,json:[]};
  });
  const {page:p}=f;
  p.setDefaultTimeout(4000);
  try{
    await p.waitForSelector('#journalFilters button');
    const mark=p.locator('img.bridge-mark');
    assert.ok(await mark.isVisible());
    const icon=await mark.evaluate(async img=>{
      await img.decode();
      return {src:img.src,width:img.naturalWidth,favicon:document.querySelector('link[rel="icon"]').href};
    });
    assert.equal(icon.src,icon.favicon);
    assert.ok(icon.width>0);
    assert.equal(await p.locator('#executionRows tr').count(),7);
    assert.equal(await p.locator('.workflow-evidence').count(),1);
    await p.locator('.workflow-evidence summary').click();
    const detail=p.locator('.workflow-evidence[open]');
    assert.equal(await detail.locator('li').count(),6);
    assert.match(await detail.textContent(),/编译 有警告.*回读 待核实.*运行行为 未验证.*查看编译警告/);
    assert.equal(await detail.locator('img').count(),0);
    await p.fill('#journalSearch','回读 待核实');
    assert.equal(await p.locator('#executionRows tr').count(),1);
    await p.fill('#journalSearch','');
    await p.locator('.journal-repeat').click();
    assert.equal(await p.locator('#executionRows tr').count(),8);
    await p.locator('#journalFilters [data-status=failed]').click();
    assert.equal(await p.locator('#executionRows tr').count(),2);
    assert.equal(await p.locator('#executionRows img').count(),0);
    await p.locator('#executionRows summary').first().click();
    assert.ok(await p.locator('#executionRows details[open] div').isVisible());
    await p.fill('#journalSearch','OP100');
    assert.match(await p.textContent('#executionRows'),/网络中断/);
    await p.fill('#journalSearch','编译');
    assert.match(await p.textContent('#executionRows'),/没有符合条件/);
    await p.locator('#journalFilters [data-status=attention]').click();
    assert.match(await p.textContent('#executionRows'),/tia_compile_plc/);
    await p.locator('#compareProjects').click();
    assert.ok(await p.locator('#projectCompare').isVisible());
    await p.keyboard.press('Control+k');
    await p.fill('#featureDialog input','白名单');
    await p.keyboard.press('Enter');
    const access = p.locator('#mcpPermissions[open]');
    assert.ok(await access.getByRole('button',{name:'注册白名单',exact:true}).isVisible());
    assert.ok(await access.getByRole('button',{name:'重新核对',exact:true}).isVisible());
    await p.click('#openBackups');
    assert.ok(await p.locator('.diff-container').isVisible());
    await p.click('#featureFinder');
    await p.fill('#featureDialog input','Excel');
    await p.keyboard.press('Enter');
    assert.ok(await p.locator('#recFile').isVisible());
    assert.ok(await p.locator('#recRun').isHidden()); // shown only after loading a workbook
    await p.keyboard.press('Control+k');
    await p.fill('#featureDialog input','仿真');
    await p.keyboard.press('Escape');
    assert.equal(await p.locator('#featureDialog').isVisible(),false);
    assert.equal(f.calls.some(c=>/^\/api\/(action\/run|shutdown|mcp-control\/|plc\/select)/.test(c.route)),false);
    const issues=[];
    for(const width of [1920,1366,1152,1024,768,480,390]){
      await p.setViewportSize({width,height:width>1152?800:750});
      await p.evaluate(()=>switchTab('dashboard'));
      await p.waitForTimeout(50);
      assert.equal(await p.locator('#executionJournal').count(),1);
      const report=await p.evaluate(()=>{
        const list=[];
        const pages=Array.from(document.querySelectorAll('nav.nav-tabs .tab-btn')).map(b=>b.dataset.tab);
        for(const id of pages){
          switchTab(id);
          const page=document.querySelector('.tab-content.active');
          if(!page || page.id!=='tab-'+id)throw Error('tab '+id);
          const overflow=document.documentElement.scrollWidth-innerWidth;
          if(overflow>1 || page.scrollWidth-page.clientWidth>2)list.push([innerWidth,id,overflow,page.scrollWidth-page.clientWidth]);
        }
        return list;
      });
      issues.push(...report);
    }
    assert.deepEqual(f.errors,[]);
    assert.deepEqual(issues,[],JSON.stringify(issues));
    console.log('PASS: journal filters and text safety, Ctrl K navigation, no write actions, 13 tabs across 7 viewport widths.');
  }finally{await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
