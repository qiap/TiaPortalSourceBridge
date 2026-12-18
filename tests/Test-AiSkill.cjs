'use strict';
const assert=require('node:assert/strict');
const fixture=require('./workbench-fixture.cjs');

(async()=>{
  const rows=[
    {client:'dsh',state:'missing',revision:'new',path:'fixture/dsh/skills/tia-portal'},
    {client:'codex',state:'different',revision:'custom',path:'fixture/codex/skills/tia-portal'},
    {client:'claude',state:'installed',revision:'current',path:'fixture/claude/skills/tia-portal'}
  ];
  const f=await fixture(({route,body})=>{
    if(route==='/api/io/ai-skill/status')return {clients:rows,catalog:'full:auto',codex_mcp:{state:'missing',path:'fixture/config.toml',revision:'cfg'}};
    if(route==='/api/io/ai-skill/catalog'){
      assert.deepEqual(body,{revision:'full:auto',catalog:'compact:V17'});
      return {catalog:body.catalog};
    }
    if(route==='/api/io/ai-skill/register-mcp'){
      assert.deepEqual(body,{client:'codex',revision:'cfg'});
      return {state:'registered',path:'fixture/config.toml',backup:'fixture/config.bak'};
    }
    if(route==='/api/io/ai-skill/install'){
      const row=rows.find(s=>s.client===body.client);
      assert.deepEqual(body,{client:row.client,revision:row.revision});
      return {...row,state:'installed',backup:row.state==='different'?'fixture/backup':''};
    }
  });
  try{
    await f.page.evaluate(()=>switchTab('tools'));
    const button=f.page.locator('#aiSkillInstall'),client=f.page.locator('#aiSkillClient');
    const register=f.page.locator('#codexMcpRegister');
    await f.page.locator('#aiSkillMessage').getByText(/尚未安装/).waitFor();
    assert.equal(await register.isVisible(),false);
    const profile=f.page.locator('#catalogProfile'),apply=f.page.locator('#catalogApply');
    assert.equal(await profile.inputValue(),'full');
    assert(await apply.isDisabled());
    await profile.selectOption('compact');await f.page.selectOption('#catalogVersion','V17');
    assert.match(await f.page.textContent('#catalogHelp'),/tia_find_tools/);
    await apply.click();
    await f.page.waitForFunction(()=>document.querySelector('#catalogFeedback').textContent.includes('已保存'));
    assert(await apply.isDisabled());
    assert.equal(f.calls.filter(x=>x.route.endsWith('/catalog')).length,1);
    await button.click();
    await f.page.locator('#aiSkillMessage').getByText(/已安装当前版本/).waitFor();
    assert.equal(await button.isDisabled(),true);
    await client.selectOption('codex');
    assert.equal(await button.textContent(),'备份并更新技能');
    await button.click();
    await f.page.locator('#aiSkillMessage').getByText(/fixture\/backup/).waitFor();
    assert.equal(f.calls.filter(x=>x.route.endsWith('/register-mcp')).length,0);
    await register.click();
    await f.page.locator('#codexMcpMessage').getByText(/fixture\/config.bak/).waitFor();
    assert.equal(await register.isDisabled(),true);
    await client.selectOption('claude');
    assert.equal(await register.isVisible(),false);
    assert.equal(await button.isDisabled(),true);
    assert.deepEqual(f.errors,[]);
    console.log('PASS: AI skill client selection, install, backed-up update and installed state');
  }finally{await f.close();}
})().catch(e=>{console.error(e);process.exitCode=1;});
