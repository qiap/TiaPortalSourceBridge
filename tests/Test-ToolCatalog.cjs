'use strict';
const assert = require('node:assert/strict');
const fixture = require('./workbench-fixture.cjs');

(async () => {
  const catalog = [
    {name:'tia_read_hmi_editor',description:'读取面板画面 <img src=x>',category:'TIA',safe:true},
    {name:'tia_write_hmi_editor',description:'写入画面',category:'TIA',safe:false},
    {name:'tia_read_block',description:'读取程序块',category:'TIA',safe:true},
    {name:'tia_simulation_status',description:'读取状态',category:'V21',safe:true},
    {name:'tia_extension_example',description:'新增工具',category:'<img>',safe:'false'}
  ];
  let attempt = 0;
  const f = await fixture(({route}) => {
    if (route !== '/api/tools') return;
    attempt++;
    if (attempt === 1) return {status:500,json:{error:'<img>'}};
    if (attempt === 2) return [];
    return catalog;
  });
  const p = f.page;
  try {
    p.setDefaultTimeout(6000);
    f.setStatus({tool_count:catalog.length});
    assert.equal(attempt,0);
    await p.evaluate(() => switchTab('tools'));
    await p.getByText(/读取工具列表失败/).waitFor();
    await p.locator('#toolRetry').click();
    await p.getByText(/当前没有可用的 MCP 工具/).waitFor();
    await p.locator('#toolRetry').click();
    await p.locator('#toolsTableBody tr').first().waitFor();
    const rows = p.locator('#toolsTableBody tr');
    assert.equal(await rows.count(),5);
    assert.equal(await p.locator('#toolCatalog img').count(),0);
    assert.match(await rows.last().textContent(),/需确认/);
    await p.locator('#toolCategory').selectOption({label:'HMI'});
    assert.equal(await rows.count(),2);
    await p.locator('#toolSafety').selectOption('read');
    await p.locator('#toolQuery').fill(' READ  画面 ');
    assert.equal(await rows.count(),1);
    assert.match(await rows.first().textContent(),/tia_read_hmi_editor/);
    assert.match(await p.locator('#toolMatches').textContent(),/1 项匹配/);
    await p.locator('#toolSafety').selectOption('confirm');
    await p.getByText(/没有符合条件的工具/).waitFor();
    assert.equal(await rows.count(),0);
    await p.locator('#toolClear').click();
    assert.equal(await rows.count(),5);
    assert.ok(await p.locator('#toolClear').isDisabled());
    await p.locator('#toolCategory').selectOption({label:'V21'});
    assert.equal(await rows.count(),1);
    assert.match(await rows.first().textContent(),/tia_simulation_status/);
    await p.evaluate(() => {switchTab('dashboard');switchTab('tools');});
    assert.equal(await rows.count(),1);
    assert.equal(attempt,3);
    assert.equal(await p.locator('#aiSkillInstall').isVisible(),true);
    await p.locator('#toolClear').click();
    for (const width of [1366,960,760,480,390]) {
      await p.setViewportSize({width,height:800});
      assert.ok(await p.locator('#toolCatalog').evaluate(catalog =>
        [catalog, catalog.querySelector('.tool-filters'), catalog.querySelector('.tool-table-wrap')]
          .every(e => e.scrollWidth <= e.clientWidth + 1)), 'Tool catalog overflow at ' + width);
    }
    assert.deepEqual(f.errors,[]);
    console.log('PASS: MCP catalog lazy loading, failed/empty retry, compound filters, clear, safety and escaping');
  } finally {await f.close();}
})().catch(e => {console.error(e);process.exitCode=1;});
