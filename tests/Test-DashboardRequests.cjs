const assert = require('node:assert/strict');
const fs = require('node:fs'), path = require('node:path'), vm = require('node:vm');
const code = fs.readFileSync(path.join(__dirname,'../web/dashboard-requests.js'),'utf8');
(async () => {
  let calls = 0, next, invalidate;
  const window = {fetch:async (url,opts) => {calls++;return next(url,opts);},
    addEventListener:(name,fn)=>{if(name==='bridge-target-change')invalidate=fn;}};
  vm.runInNewContext(code,{window,Response,AbortSignal,AbortController,DOMException,TypeError,ReadableStream,setTimeout,clearTimeout});
  next = async () => new Response('ok');
  const pending = Array.from({length:32},()=>window.fetch('/api/tools'));
  const responses = await Promise.all(pending);
  assert.deepEqual(await Promise.all(responses.map(r=>r.text())),Array(32).fill('ok'));
  assert.equal(calls,1);
  next = async () => new Response('retry',{status:calls===2?503:200});
  assert.equal((await window.fetch('/api/status')).status,200);
  assert.equal(calls,3);
  next = async () => {throw new TypeError('link lost');};
  await assert.rejects(window.fetch('/api/action',{method:'POST'}),/核对任务/);
  assert.equal(calls,4);
  await assert.rejects(window.fetch('/api/status?refresh=true'));
  assert.equal(calls,5);
  next = async (url,opts) => {opts.signal.throwIfAborted();return new Response('ok');};
  await assert.rejects(window.fetch('/api/status',{signal:AbortSignal.abort()}));
  const first=window.fetch('/api/tools');invalidate();const second=window.fetch('/api/tools');
  await Promise.all([first,second]);assert.equal(calls,8);
  const firstHeaders=window.fetch('/api/tools',{headers:{'X-View':'one'}});
  const secondHeaders=window.fetch('/api/tools',{headers:{'X-View':'two'}});
  await Promise.all([firstHeaders,secondHeaders]);assert.equal(calls,10);
  next = async (_url,opts) => new Promise((resolve,reject) => {
    const wake = setTimeout(() => resolve(new Response('slow')),80);
    opts.signal.addEventListener('abort',() => {clearTimeout(wake);reject(opts.signal.reason);},{once:true});
  });
  await assert.rejects(window.fetch('/api/tools',{signal:new AbortController().signal,bridgeTimeout:10}));
  for (const path of ['/api/status','/api/index/summary']) {
    let reply;
    next = () => new Promise(resolve => {reply=resolve;});
    const obsolete = window.fetch(path);
    invalidate();
    const body = new Response('old target');
    reply(body);
    await assert.rejects(obsolete,{name:'AbortError'});
    assert.ok(body.bodyUsed);
    const before = calls;
    next = async () => new Response('busy',{status:503});
    const retry = window.fetch(path);
    setTimeout(invalidate,10);
    await assert.rejects(retry,{name:'AbortError'});
    assert.equal(calls,before+1,'a switch must not trigger a retry on a new target');
  }
  assert.equal(window.BridgeRequests.stats().pending,0);
  console.log('PASS: 32 simultaneous ordinary reads -> 1 request; independent response bodies, cancellation, target invalidation, transient read retry, no mutation replay.');
})().catch(e=>{console.error(e);process.exitCode=1;});
