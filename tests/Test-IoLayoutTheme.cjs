const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path'),fixture=require('./workbench-fixture.cjs');
(async()=>{let fail=false,total=240,mode='live',pending=false;const sourceTime='2026-11-14T10:20:00.0000000Z',readTime='2026-11-15T10:30:00Z';
let progressive = false, version = 0, hold = null;
const data=query=>({page:Number(query.page||1),page_size:100,total:query.q==='missing'?0:total,total_all:total,tables:['/G/Tags'],groups:['G'],tables_read:1,tables_total:1,read_completed_utc:readTime,reference_source:'index',reference_coverage:mode==='source'?'本地源码快照；源码时间 UTC '+sourceTime+' 至 '+sourceTime+'。 显式引用':'仅当前快照中的显式引用',warnings:[],rows:query.q==='missing'||!total?[]:Array.from({length:100},(_,i)=>({id:'point'+i,name:i===0?'I_夹紧到位':i===1?'I_备用':'Point '+i,address:'%I'+Math.floor(i/8)+'.'+i%8,data_type:'Bool',comment:i===0?'传感器 <img src=x>':'反馈 '+i,table:'Tags',group:'G',mapping_group:'G',reference_count:i===1?0:2}))});
const f=await fixture(async ({route,body,query})=>{
  if (progressive && route === '/api/io/status') return fail ? {state:'failed', error:'引用扫描中断'} :
    {state:version === 2 ? 'completed' : 'reading', data_available:version > 0, data_version:version, references_pending:version === 1};
  if (progressive && route === '/api/io/data') {
    const captured = version, page = data(query);
    if (hold && captured === 1) { const gate = hold; hold = null; gate.started(); await gate.promise; }
    page.rows.forEach(row => { row.name = '版本' + captured + '-' + row.name; });
    return {...page, data_version:captured, references_pending:captured === 1, points_read_utc:sourceTime,
      read_completed_utc:captured === 1 ? null : readTime,
      groups:captured === 1 ? ['G','G'] : ['G','G','New'], tables:['/G/Tags','/G/Tags']};
  }
  if(route==='/api/io/read'){mode=body.mode;return{id:'job'};}if(route==='/api/io/status')return fail?{state:'failed',error:'变量表读取失败 <img>'}:pending?{state:'running',message:'正在读取变量表 1 / 2'}:{state:'completed',message:'正在整理引用'};if(route==='/api/io/data')return data(query);if(route==='/api/io/references')return{name:'I_夹紧到位',address:'%I0.0',total:0,coverage:'未发现显式引用不代表未使用',references:[]};});let checks=0;try{
await f.page.context().grantPermissions(['clipboard-read','clipboard-write']);await f.page.evaluate(()=>switchTab('io'));assert.equal(await f.page.locator('html').getAttribute('data-theme'),'dark');assert.equal(await f.page.locator('#ioFilters').isVisible(),false);assert.equal(await f.page.locator('#ioPager').isVisible(),false);assert.equal(await f.page.locator('#ioTableWrap').isVisible(),false);assert.match(await f.page.locator('#ioEmpty').textContent(),/尚未加载工程变量与交叉引用/);assert.ok((await f.page.locator('#ioEmpty').boundingBox()).height>=260);checks++;
const raw='S71500/ET200MP station_1 / PLC_CPU1513 / PLC_CPU1513';f.setStatus({target_plc:raw,plc_name:'PLC_CPU1513',detected_version:'V17'});await f.page.evaluate(()=>fetchStatus(true));await f.page.locator('#ioTargetDetails > summary').click();assert.equal(await f.page.evaluate(()=>IoLayout.displayPath(currentStatus.target_plc)),'S71500 / ET200MP station_1 / PLC_CPU1513');await f.page.getByRole('button',{name:'复制原始 PLC 标识',exact:true}).click();assert.equal(await f.page.evaluate(()=>navigator.clipboard.readText()),raw);await f.page.locator('#ioTargetDetails > summary').click();checks++;
await f.page.evaluate(()=>window.cylinderApplying=true);const readBeforeGuard=f.calls.filter(c=>c.route==='/api/io/read').length;await f.page.locator('#ioEmptyLive').click();assert.match(await f.page.locator('#ioEmpty p').textContent(),/气缸写入任务正在执行/);assert.equal(f.calls.filter(c=>c.route==='/api/io/read').length,readBeforeGuard);await f.page.evaluate(()=>window.cylinderApplying=false);checks++;
pending=true;await f.page.locator('#ioEmptyLive').click();await f.page.waitForFunction(()=>document.getElementById('ioEmpty').textContent.includes('变量表 1 / 2'));assert.equal(await f.page.locator('#ioFilters').isVisible(),false);pending=false;await f.page.waitForFunction(()=>!document.getElementById('ioTableWrap').hidden);assert.equal(f.calls.find(c=>c.route==='/api/io/read').body.plc_name,raw);assert.equal(await f.page.locator('#ioReadButton').textContent(),'重新读取数据');assert.match(await f.page.locator('.io-data-meta').textContent(),/不含 PLC 在线实时值/);assert.equal(await f.page.locator('#ioPointTable img').count(),0);assert.match(await f.page.locator('#ioCounts').textContent(),/240/);checks++;
assert.equal(await f.page.locator('#ioCopyNotice').textContent(),'');assert.equal(await f.page.locator('#ioFilters').evaluate(e=>getComputedStyle(e).display),'flex');const search=await f.page.locator('.io-search-field').boundingBox();assert.ok(search.width>=260);await f.page.getByRole('button',{name:'复制地址',exact:true}).first().click();assert.equal(await f.page.evaluate(()=>navigator.clipboard.readText()),'%I0.0');checks++;
assert.ok(await f.page.locator('#ioTableWrap').evaluate(e=>e.scrollHeight>e.clientHeight&&e.clientHeight<innerHeight));await f.page.locator('#ioTableWrap').evaluate(e=>e.scrollTop=350);assert.ok(await f.page.locator('#ioTableWrap').evaluate(e=>e.scrollTop>0));const headerY=await f.page.locator('#ioPointTable th').first().evaluate(e=>e.getBoundingClientRect().top),boxY=await f.page.locator('#ioTableWrap').evaluate(e=>e.getBoundingClientRect().top);assert.ok(Math.abs(headerY-boxY)<=2);assert.ok((await f.page.locator('#ioTableWrap').boundingBox()).height>180);checks++;

for(const width of [960,768,480,390]){await f.page.setViewportSize({width,height:900});assert.ok((await f.page.locator('#ioTableWrap').boundingBox()).height>=280,'Loaded I/O table must not collapse at width '+width);assert.ok(await f.page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));await f.page.locator('#ioPager').scrollIntoViewIfNeeded();const pager=await f.page.locator('#ioPager').boundingBox();assert.ok(pager.y>=0&&pager.y+pager.height<=900,'Pagination remains reachable at width '+width);}await f.page.locator('#ioTableWrap').evaluate(e=>e.scrollTop=0);await f.page.getByRole('button',{name:'未发现引用',exact:true}).click();await f.page.waitForFunction(()=>!document.getElementById('ioReferencesPanel').hidden);assert.ok((await f.page.locator('#ioTableWrap').boundingBox()).height>=280);await f.page.locator('#ioReferencesPanel').scrollIntoViewIfNeeded();const narrowRef=await f.page.locator('#ioReferencesPanel').boundingBox();assert.ok(narrowRef.height>=160&&narrowRef.y<900);await f.page.getByRole('button',{name:'关闭引用详情'}).click();await f.page.setViewportSize({width:1366,height:900});await f.page.evaluate(()=>window.scrollTo(0,0));checks++;
await f.page.locator('.io-column-options > summary').click();await f.page.getByLabel('显示类型列',{exact:true}).uncheck();assert.equal(await f.page.locator('#ioPointTable th[data-column="3"]').isVisible(),false);await f.page.getByLabel('显示来源列',{exact:true}).check();assert.equal(await f.page.locator('#ioPointTable th[data-column="4"]').isVisible(),true);await f.page.getByLabel('调整变量名列宽',{exact:true}).focus();const before=await f.page.locator('#ioPointTable col').first().getAttribute('style');await f.page.keyboard.press('ArrowRight');assert.notEqual(await f.page.locator('#ioPointTable col').first().getAttribute('style'),before);await f.page.locator('.io-column-options > summary').click();checks++;
await f.page.locator('#ioSearch').fill('missing');await f.page.waitForFunction(()=>document.getElementById('ioEmpty').textContent.includes('没有符合筛选条件'));assert.equal(await f.page.locator('#ioPager').isVisible(),false);assert.equal(await f.page.locator('#ioExportButton').isDisabled(),true);await f.page.locator('#ioEmptyClear').click();await f.page.waitForFunction(()=>!document.getElementById('ioTableWrap').hidden);assert.equal(f.calls.filter(c=>c.route==='/api/io/data').at(-1).query.q,'');checks++;
await f.page.setViewportSize({width:1920,height:1080});await f.page.locator('#ioTableWrap').evaluate(e=>e.scrollTop=0);await f.page.getByRole('button',{name:'未发现引用',exact:true}).click();await f.page.waitForFunction(()=>!document.getElementById('ioReferencesPanel').hidden);const ref=await f.page.locator('#ioReferencesPanel').boundingBox(),grid=await f.page.locator('#ioTableWrap').boundingBox();assert.ok(ref.x>grid.x+grid.width-2);assert.match(await f.page.locator('#ioReferencesNote').textContent(),/不代表未使用/);await f.page.getByRole('button',{name:'关闭引用详情'}).click();checks++;
const reads=f.calls.filter(c=>c.route==='/api/io/read').length;await f.page.locator('#themeToggle').click();assert.equal(await f.page.locator('html').getAttribute('data-theme'),'light');assert.equal(await f.page.evaluate(()=>localStorage.getItem('tia-ui-theme')),'light');assert.equal(f.calls.filter(c=>c.route==='/api/io/read').length,reads);const colors=await f.page.evaluate(()=>({body:getComputedStyle(document.body).backgroundColor,card:getComputedStyle(document.getElementById('ioMainCard')).backgroundColor}));assert.equal(colors.card,'rgb(255, 255, 255)');assert.notEqual(colors.body,'rgb(11, 17, 32)');checks++;
const directory=path.join(f.root,'.work/io-theme-review');fs.mkdirSync(directory,{recursive:true});await f.page.waitForTimeout(250);await f.page.screenshot({path:path.join(directory,'io-day-data.png'),fullPage:true});await f.page.locator('#themeToggle').click();await f.page.waitForTimeout(250);await f.page.screenshot({path:path.join(directory,'io-night-data.png'),fullPage:true});await f.page.locator('#themeToggle').click();
await f.page.locator('#ioSourceButton').click();await f.page.waitForFunction(()=>document.getElementById('ioSourceBadge').textContent.includes('本地源码快照'));assert.match(await f.page.locator('#ioSnapshotTime').textContent(),/源码采集：/);assert.ok(!(await f.page.locator('#ioSnapshotTime').textContent()).includes('未提供'));const timestamp=await f.page.locator('#ioSnapshotTime').textContent();await f.page.evaluate(()=>fetchStatus(true));assert.equal(await f.page.locator('#ioSnapshotTime').textContent(),timestamp);checks++;
total=0;await f.page.locator('#ioReadButton').click();await f.page.waitForFunction(()=>document.getElementById('ioEmpty').textContent.includes('当前读取范围内没有找到点位'));assert.equal(await f.page.locator('#ioPager').isVisible(),false);checks++;
fail=true;await f.page.locator('#ioReadButton').click();await f.page.waitForFunction(()=>document.getElementById('ioEmpty').textContent.includes('读取失败'));assert.equal(await f.page.locator('#ioEmpty img').count(),0);assert.match(await f.page.locator('#ioEmptyLive').textContent(),/重试/);checks++;
await f.page.reload();await f.page.waitForFunction(()=>window.IoLayout&&window.currentStatus?.target_token);await f.page.evaluate(()=>switchTab('io'));assert.equal(await f.page.locator('html').getAttribute('data-theme'),'light');await f.page.locator('.io-column-options').evaluate(e=>e.open=true);assert.equal(await f.page.getByLabel('显示类型列',{exact:true}).isChecked(),false);checks++;
for(const width of [1366,960,768,480]){await f.page.setViewportSize({width,height:900});assert.ok(await f.page.evaluate(()=>document.documentElement.scrollWidth<=innerWidth+1));}await f.page.waitForTimeout(250);await f.page.screenshot({path:path.join(directory,'io-day-mobile-empty.png'),fullPage:true});assert.deepEqual(f.errors,[]);checks++;
// Run the real table and status polling against controlled version transitions.
await f.page.setViewportSize({width:1366,height:900});
progressive=true; pending=false; fail=false; version=1; total=240;
await f.page.locator('#ioEmptyLive').click();
await f.page.getByRole('button',{name:'引用读取中',exact:true}).first().waitFor();
assert.equal(await f.page.locator('#ioFilters').isVisible(),true);
assert.equal(await f.page.locator('#ioPager').isVisible(),true);
assert.equal(await f.page.getByRole('button',{name:'引用读取中',exact:true}).first().isDisabled(),true);
assert.equal(await f.page.locator('#ioExportButton').isDisabled(),true);
assert.equal(await f.page.evaluate(()=>cylinderIoState().id),'');
assert.match(await f.page.locator('#ioSnapshotTime').textContent(),/点位读取.+引用读取中/);
assert.doesNotMatch(await f.page.locator('#ioSnapshotTime').textContent(),/Invalid Date|1970|未提供/);
checks++;
const searchResult=f.page.waitForResponse(r=>new URL(r.url()).searchParams.get('q')==='test');
await f.page.locator('#ioSearch').fill('test');
await searchResult;
await f.page.locator('#ioGroupFilter').selectOption('G');
await f.page.locator('#ioTableFilter').selectOption('/G/Tags');
await f.page.locator('#ioNext').click();
await f.page.waitForFunction(()=>document.getElementById('ioPageLabel').textContent.includes('2 / 3'));
let release, entered;
const started = new Promise(r=>{entered=r;});
hold = {started:entered, promise:new Promise(r=>{release=r;})};
await f.page.locator('#ioNext').click(); await started;
version=2;
await f.page.waitForFunction(()=>cylinderIoState().id==='job');
assert.match(await f.page.locator('#ioRows').textContent(),/版本2/);
assert.equal(await f.page.locator('#ioSearch').inputValue(),'test');
assert.equal(await f.page.locator('#ioGroupFilter').inputValue(),'G');
assert.equal(await f.page.locator('#ioTableFilter').inputValue(),'/G/Tags');
assert.equal(await f.page.locator('#ioGroupFilter option').count(),3);
assert.equal(await f.page.locator('#ioTableFilter option').count(),2);
assert.match(await f.page.locator('#ioPageLabel').textContent(),/3 \/ 3/);
const delivered = f.page.waitForResponse(response=>response.url().includes('/api/io/data'));
release(); await delivered;
await f.page.evaluate(()=>new Promise(requestAnimationFrame));
assert.doesNotMatch(await f.page.locator('#ioRows').textContent(),/版本1/);
assert.equal(await f.page.locator('#ioExportButton').isDisabled(),false);checks++;
version=1;
const firstStarted=new Promise(r=>{entered=r;});
hold={started:entered,promise:new Promise(r=>{release=r;})};
await f.page.locator('#ioReadButton').click(); await firstStarted; version=2;
await f.page.waitForFunction(()=>cylinderIoState().id==='job');
const firstDelivered=f.page.waitForResponse(response=>response.url().includes('/api/io/data'));
release(); await firstDelivered; await f.page.evaluate(()=>new Promise(requestAnimationFrame));
assert.match(await f.page.locator('#ioRows').textContent(),/版本2/);
assert.equal(await f.page.getByRole('button',{name:'引用读取中',exact:true}).count(),0);checks++;
version=1; await f.page.locator('#ioReadButton').click();
await f.page.getByRole('button',{name:'引用读取中',exact:true}).first().waitFor();
fail=true; await f.page.waitForFunction(()=>document.getElementById('ioEmpty').dataset.state==='failed');
assert.match(await f.page.locator('#ioEmpty').textContent(),/引用扫描中断/);
assert.equal(await f.page.locator('#ioTableWrap').isVisible(),false);
assert.equal(await f.page.evaluate(()=>cylinderIoState().id),'');checks++;
console.log('PASS: '+checks+' I/O state, snapshot identity, copy, column, sticky header, reference layout and theme workflows');
}finally{await f.close();}})().catch(e=>{console.error(e);process.exitCode=1;});
