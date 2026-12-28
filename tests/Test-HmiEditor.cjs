const assert=require('node:assert/strict'),fs=require('node:fs'),path=require('node:path');
let pw;for(const p of ['playwright',path.join(process.env.USERPROFILE,'.cache/codex-runtimes/codex-primary-runtime/dependencies/node/node_modules/playwright')]){try{pw=require(p);break;}catch{}}
const root=path.join(__dirname,'..'),fields=[['x','Left','number','40'],['y','Top','number','40'],['w','Width','number','150'],['h','Height','number','50'],['t','TextOff · zh-CN','text','启动'],['tag','变量','tag','Old']].map(([key,label,kind,value])=>({key,label,kind,value}));
const model={name:'Process',width:800,height:480,read_only:false,reasons:[],controls:[{key:'button',name:'启动按钮',type:'Button',left:40,top:40,width:150,height:50,text:'启动',editable:true,fields}]};
(async()=>{const browser=await pw.chromium.launch({channel:'msedge',headless:true});try{
 const context=await browser.newContext({viewport:{width:1500,height:1000}}),page=await context.newPage(),jobs=new Map(),calls=[],errors=[];let count=0,noop=false;const pending=new Set();
 page.on('pageerror',e=>errors.push(e.message));
 await page.route('**/*',async route=>{const u=new URL(route.request().url());if(u.pathname==='/')return route.fulfill({contentType:'text/html',body:'<!doctype html><html><head><style>body{margin:20px;background:#111827;color:#fff;font-family:Arial}button,input,select,textarea{font:inherit}main{max-width:1600px;margin:auto}</style></head><body><nav class="nav-tabs"></nav><main></main></body></html>'});if(u.pathname==='/hmi-editor.css')return route.fulfill({contentType:'text/css',body:fs.readFileSync(path.join(root,'web/hmi-editor.css'),'utf8')});
 const a=u.pathname.split('/').pop(),b=route.request().postDataJSON();calls.push({a,b});if(a==='status'){if(pending.delete(b.job_id))return route.fulfill({json:{state:'compiling',data:{phase_started_utc:new Date().toISOString(),stage_ms:{checking:12,importing:100}}}});return route.fulfill({json:{state:'completed',data:jobs.get(b.job_id)}});}if(a==='recent')return route.fulfill({json:{jobs:[]}});
 let data;if(a==='catalog')data=b.hmi_name?{objects:[{kind:'screens',name:'Process',group_path:''},{kind:'screens',name:'Alarm',group_path:'',protected_page:true},{kind:'screens',name:'Process2',group_path:''}]}:{hmis:['Station / HMI']};
 if(a==='read')data={snapshot_id:'snapshot-'+b.name,model:{...model,name:b.name,read_only:b.name==='Alarm',reasons:b.name==='Alarm'?['报警页面只读']:[]},tags:[{name:'Old',type:'Bool'},{name:'New',type:'Bool'},{name:'Wrong',type:'Int'}],screens:['Process'],text_lists:[]};
 if(a==='preview')data={id:'plan',fingerprint:'fp',differences:JSON.parse(b.changes_json).map(c=>({control:'启动按钮',field:c.key,before:'old',after:c.value}))};if(a==='preview_batch')data={id:'batch-plan',fingerprint:'batch-fp',differences:JSON.parse(b.pages_json).flatMap((p,i)=>JSON.parse(p.changes_json).map(c=>({page:'Page'+i,change:{control:'启动按钮',field:c.key,before:'old',after:c.value}})))};if(a==='apply')data=noop?{unchanged:true,compiled:false,verified:true,saved:false,stage_ms:{checking:12,importing:10},import_result:{success_count:2,failure_count:0,changed_count:0}}:{compiled:true,error_count:0,warning_count:2,verified:true,saved:true,import_result:{success_count:1,failure_count:0}};
 const id='job'+calls.length;jobs.set(id,data);if(a==='apply')pending.add(id);return route.fulfill({status:202,json:{job_id:id}});
 });
 await page.goto('http://localhost/');await page.evaluate(()=>{window.currentStatus={active_project:'E:/Fixture.ap17',target_plc:'PLC',target_token:'token'};window.switchTab=()=>{};});for(const file of ['job-tracking.js','hmi-editor.js'])await page.addScriptTag({content:fs.readFileSync(path.join(root,'web',file),'utf8')});
 await page.locator('#heDevices').click();await page.waitForFunction(()=>document.querySelectorAll('#heHmi option').length===2);await page.locator('#heHmi').selectOption('Station / HMI');await page.locator('#heCatalog').click();await page.waitForFunction(()=>document.querySelectorAll('#hePage option').length===4);await page.locator('#hePage').selectOption('0');await page.locator('#heRead').click();await page.locator('#heControls button').click();
 assert.equal(await page.locator('[data-field="tag"] option').count(),2);count++;
 await page.locator('[data-field="t"]').fill('<img src=x> 中文');await page.locator('[data-field="t"]').blur();assert.equal(await page.locator('#heDiff img').count(),0);assert.equal(await page.locator('#hePage').isDisabled(),true);count++;
 await page.locator('#heUndo').click();assert.equal(await page.locator('[data-field="t"]').inputValue(),'启动');await page.locator('#heRedo').click();assert.equal(await page.locator('[data-field="t"]').inputValue(),'<img src=x> 中文');count++;
 const control=page.locator('g[data-control="button"]'),box=await control.boundingBox();await page.mouse.move(box.x+20,box.y+20);await page.mouse.down();await page.mouse.move(box.x+60,box.y+40,{steps:4});await page.mouse.up();assert.notEqual(await page.locator('[data-field="x"]').inputValue(),'40');count++;
 await page.locator('#hePreview').click();await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('校验通过'));assert.equal(await page.locator('#heApply').isDisabled(),true);await page.locator('#heConfirm').check();assert.equal(await page.locator('#heApply').isDisabled(),false);count++;
 await page.locator('[data-field="t"]').fill('新文字');await page.locator('[data-field="t"]').blur();assert.equal(await page.locator('#heApply').isDisabled(),true);assert.equal(await page.locator('#heConfirm').isChecked(),false);count++;
 await page.locator('#hePreview').click();await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('校验通过'));await page.locator('#heConfirm').check();
 const out=path.join(root,'.work/hmi-editor-checks');fs.mkdirSync(out,{recursive:true});await page.screenshot({path:path.join(out,'desktop.png'),fullPage:true});
 await page.locator('#heApply').click();await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('编译 HMI'));count++;
 const submittedId=await page.inputValue('#heJobId');
 await page.click('#heStop');
 assert.equal(await page.inputValue('#heJobId'),submittedId);
 assert.match(await page.textContent('#heStatus'),/仅停止前端跟踪，未取消后台执行/);
 assert.ok(await page.isDisabled('#heApply'));
 await page.click('#heCheck');
 count++;
 await page.waitForFunction(()=>document.getElementById('heResult').textContent.includes('已保存'));assert.equal(calls.filter(c=>c.a==='apply').length,1);assert.equal(calls.find(c=>c.a==='apply').b.fingerprint,'fp');assert.equal(await page.locator('#heApply').isDisabled(),true);count++;

 for(const index of ['0','2']){await page.locator('#hePage').selectOption(index);await page.locator('#heRead').click();await page.locator('#heControls button').click();await page.locator('[data-field="t"]').fill('批量修改'+index);await page.locator('[data-field="t"]').blur();
   if(index==='0'){
     // Editing after a paused apply invalidates its completion callback, not the job receipt.
     await page.click('#hePreview');
     await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('校验通过'));
     await page.check('#heConfirm');await page.click('#heApply');
     await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('编译 HMI'));
     await page.click('#heStop');
     const text=page.locator('[data-field="t"]');
     await text.fill('跟踪停止后的新草稿');await text.blur();
     await page.click('#heCheck');
     await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('已取得任务结果'));
     assert.equal(await text.inputValue(),'跟踪停止后的新草稿');
     assert.equal(calls.filter(c=>c.a==='apply').length,2);
     assert.ok(await page.isDisabled('#heApply'));count++;
   }
   await page.locator('#heQueueAdd').click();
 }
 assert.equal(await page.locator('#heQueue button').count(),2);assert.equal(await page.locator('#heHmi').isDisabled(),true);assert.equal(await page.locator('#hePreview').isDisabled(),false);count++;
 await page.locator('#hePreview').click();await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('校验通过'));const batchCall=calls.find(c=>c.a==='preview_batch');assert.equal(JSON.parse(batchCall.b.pages_json).length,2);assert.ok(!JSON.stringify(batchCall).includes('<Document'));assert.ok((await page.locator('#heDiff').textContent()).includes('Page1'));count++;
 noop=true;await page.locator('#heConfirm').check();await page.locator('#heApply').click();await page.waitForFunction(()=>document.getElementById('heStatus').textContent.includes('内容无变化'));assert.equal(await page.locator('#heQueue button').count(),0);assert.ok((await page.locator('#heResult').textContent()).includes('跳过导入、编译和保存'));assert.ok((await page.locator('#heResult').textContent()).includes('阶段耗时'));count++;
 await page.locator('#hePage').selectOption('1');await page.locator('#heRead').click();await page.locator('#heControls button').click();assert.equal(await page.locator('[data-field="t"]').isDisabled(),true);assert.equal(await page.locator('#hePreview').isDisabled(),true);count++;
 await page.setViewportSize({width:800,height:1000});await page.screenshot({path:path.join(out,'narrow.png'),fullPage:true});
 await page.evaluate(()=>currentStatus.target_plc='Other');await page.waitForFunction(()=>!document.querySelector('#heControls button'));assert.equal(await page.locator('#heApply').isDisabled(),true);assert.deepEqual(errors,[]);count++;
 console.log('PASS: '+count+' HMI editor browser workflows; screenshots in '+out);
 }finally{await browser.close();}})().catch(e=>{console.error(e);process.exitCode=1;});
