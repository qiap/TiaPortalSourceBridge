const assert = require('node:assert/strict');
const fixture = require('./workbench-fixture.cjs');

(async () => {
  let trusted = false;
  const app = await fixture(({route}) => {
    if (route === '/api/tools') return [{name:'tia_list_open_projects', description:'列出已打开工程'}];
    if (route === '/api/mcp-control') return {host:{state:'running'}, windows:{token_member:true},openness_trust:[
      {version:'V17', state:'matched', matched:true, message:'核对通过'},
      {version:'V21', state:trusted?'matched':'other_path', matched:trusted, message:trusted?'核对通过':'仅找到其他目录的登记'}
    ]};
    if (route === '/api/execution-log') return {tasks:[{id:'sample',status:'running',started:new Date().toISOString()}]};
  });
  const {page, calls, setStatus} = app;
  const scans = () => calls.filter(call => call.route === '/api/status');
  try {
    await page.clock.install();
    setStatus({current_action:{actionName:'compile', status:'running'}});
    await page.reload();
    await page.waitForFunction(() => currentStatus.current_action?.status === 'running');
    const routes = ['/api/status','/api/execution-log','/api/mcp-control','/api/io/cylinder-history','/api/browser/heartbeat'];
    const counts = () => routes.map(route => calls.filter(call => call.route === route).length);
    await page.waitForFunction(()=>document.querySelector('#mcpOpennessTrust').textContent.includes('其他目录'));
    assert(await page.locator('#mcpPermissions').evaluate(el=>el.open));
    const oldCount = scans().length;
    trusted = true;
    await page.click('#mcpTrustCheck');
    await page.waitForFunction(()=>document.querySelector('#mcpOpennessTrust').textContent.includes('V21 白名单 · 核对通过'));
    assert.equal(scans().length, oldCount);
    const before = counts();
    await page.clock.fastForward(595000);
    assert.deepEqual(counts(), before);
    assert(!calls.some(call => call.route === '/api/action/status'));
    setStatus({current_action:{actionName:'compile',status:'completed'}});
    await page.clock.fastForward(5100);
    await page.waitForFunction(() => currentStatus.current_action.status === 'completed');
    assert.deepEqual(counts(), before.map(count => count + 1));
    const initial = scans().length;
    setStatus({portal_discovery:{state:'pending', snapshot_utc:''}});
    await page.click('#refreshConnection');
    await page.waitForFunction(() => !statusRequestPending);
    assert.equal(scans().at(-1).query.refresh, 'true');
    assert.equal(scans().length, initial + 1);
    setStatus({portal_discovery:{state:'ready', snapshot_utc:new Date().toISOString()}});
    await page.clock.fastForward(800);
    await page.waitForFunction(() => !statusRequestPending);
    assert.equal(scans().length, initial + 2);
    await page.clock.fastForward(60000);
    assert.equal(scans().length, initial + 2);

    await page.click('#openUserGuide');
    const search = page.locator('#userGuide input');
    await search.fill('openess');
    assert.match(await page.textContent('.guide-body h2'), /Openness/);
    await search.fill('tia_list_open_projects');
    await page.locator('.guide-tool[open]').waitFor();
    await search.fill('Agent');
    await page.locator('.guide-go button').first().click();
    assert(await page.locator('#tab-tools').isVisible());
    assert.deepEqual(app.errors, []);
    console.log('PASS: ten-minute dashboard polling on five routes, manual refresh, async results and searchable help');
  } finally {
    await app.close();
  }
})().catch(error => {console.error(error); process.exitCode = 1;});
