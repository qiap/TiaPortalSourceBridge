'use strict';
const assert=require('node:assert/strict');
const fixture=require('./workbench-fixture.cjs');
(async()=>{
  let state='running',refuse=true,starts=0,stops=0;
  const model=()=>({host:{state,paused:state==='stopped',pid:state==='running'?423:null,generation:'host1'},
    windows:{user:'工控站\\李工',group:'Siemens TIA Openness',message:'当前登录已具备组权限。'},control_token:'control'});
  const f=await fixture(({route})=>{
    if(route==='/api/mcp-control') return model();
    if(route==='/api/mcp-control/stop'){
      stops++;
      if(refuse) return {status:409,json:{error:'有活动请求，请稍后再停止。'}};
      state='stopped';return model();
    }
    if(route==='/api/mcp-control/start'){starts++;state='running';return model();}
  });
  try {
    const page=f.page, start=page.locator('#mcpHostStart'), stop=page.locator('#mcpHostStop');
    const waitState=text=>page.waitForFunction(t=>document.getElementById('mcpHostBadge').textContent.includes(t),text);
    await waitState('423');
    assert.match(await page.locator('#mcpWindowsUser').textContent(),/李工/);
    assert.match(await page.locator('#mcpOpennessGroup').textContent(),/当前登录已具备组权限/);
    assert.ok(await start.isDisabled());
    await stop.click();
    await page.waitForFunction(()=>document.getElementById('mcpHostMessage').textContent.includes('活动请求'));
    assert.equal(stops,1);refuse=false;
    const pending=page.waitForRequest(req=>req.url().endsWith('/api/mcp-control/stop') && req.method()==='POST');
    await stop.click();const req=await pending;
    assert.equal(req.headers()['x-mcp-control'],'control');assert.equal(req.headers()['x-mcp-generation'],'host1');
    await waitState('已停止');assert.ok(await stop.isDisabled());
    await start.click();await waitState('运行中');assert.equal(starts,1);
    state='unmanaged';await page.click('#refreshConnection');await waitState('未受管');
    assert.ok(await start.isDisabled());assert.ok(await stop.isDisabled());
    assert.equal(f.calls.filter(c=>c.route==='/api/shutdown').length,0);
    console.log('PASS: MCP dashboard user, membership, independent controls, rejected busy stop and foreign host.');
  } finally {await f.close();}
})().catch(err=>{console.error(err);process.exitCode=1;});
