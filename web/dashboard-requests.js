// Dashboard API transport. Keep Response/HTTP status semantics for existing panels.
(() => {
  const send = window.fetch.bind(window);
  const pending = new Map();
  const smallReads = new Set(['/api/status','/api/build','/api/mcp-control','/api/tools','/api/index/summary']);
  let scope = 0;
  const counters = {sent:0, joined:0, retried:0};
  function invalidate() { scope++; pending.clear(); }
  window.addEventListener('bridge-target-change', invalidate);
  window.BridgeRequests = {stats: () => ({...counters, pending:pending.size})};

  window.fetch = function(input, options = {}) {
    if (typeof input !== 'string' || !input.startsWith('/api/') || options.keepalive)
      return send(input, options);
    const path = input.split('?')[0];
    const method = (options.method || 'GET').toUpperCase();
    const safe = method === 'GET' && smallReads.has(path) && !input.includes('?');
    const switching = method === 'POST' && (path === '/api/project/switch' || path === '/api/project/select' || path === '/api/plc/select');
    if (switching) invalidate();
    // Requests with private headers, custom cancellation or fetch options keep independent lifetimes.
    const share = safe && Object.keys(options).every(k => k === 'cache' || k === 'bridgeTimeout');
    const generation=scope;
    const targetRead = method === 'GET' && (path === '/api/index/summary' || path === '/api/status');
    function checkTarget(response) {
      if (!targetRead || generation === scope) return;
      if (response && response.body) response.body.cancel().catch(() => {});
      throw new DOMException('目标已变化','AbortError');
    }
    const key = JSON.stringify([scope,input,options.cache,options.bridgeTimeout]);
    if (share && pending.has(key)) {
      counters.joined++;
      return pending.get(key).then(r => r.clone());
    }
    const {bridgeTimeout,...init}=options;
    // Default engineering worker limit plus queue and final response allowance.
    const duration=bridgeTimeout || (safe ? 10000 : path === '/api/shutdown' ? 15000 : 700000);
    let timer, fallback, signal;
    const caller = init.signal;
    const forwardAbort = () => fallback.abort(caller.reason);
    function release() {
      if (timer) clearTimeout(timer);
      if (caller && fallback) caller.removeEventListener('abort', forwardAbort);
    }
    if (typeof AbortSignal.timeout === 'function' && (!caller || typeof AbortSignal.any === 'function')) {
      const deadline = AbortSignal.timeout(duration);
      signal = caller ? AbortSignal.any([caller,deadline]) : deadline;
    } else {
      fallback = new AbortController();
      signal = fallback.signal;
      timer = setTimeout(() => fallback.abort(), duration);
      if (caller) {
        if (caller.aborted) forwardAbort();
        else caller.addEventListener('abort', forwardAbort, {once:true});
      }
    }
    function finish(response) {
      if (!fallback || !response.body) { release(); return response; }
      const reader=response.body.getReader();
      return new Response(new ReadableStream({
        async pull(controller) {
          try {
            const part=await reader.read();
            if(part.done) {release();controller.close();}
            else controller.enqueue(part.value);
          } catch(e) {release();controller.error(e);}
        },
        cancel(reason) {release();return reader.cancel(reason);}
      }),{status:response.status,statusText:response.statusText,headers:response.headers});
    }
    async function run() {
      for (let attempt=0;;attempt++) {
        counters.sent++;
        try {
          const response = await send(input, {...init,signal});
          checkTarget(response);
          if (!safe || attempt || ![502,503,504].includes(response.status)) return finish(response);
          if (response.body) await response.body.cancel();
        } catch (error) {
          checkTarget();
          if (signal.aborted || !safe || attempt || !(error instanceof TypeError)) {
            if (method !== 'GET' && (signal.aborted || error instanceof TypeError))
              throw new Error('未收到完整响应，请核对任务记录或实际状态。' + (error.message || ''));
            throw error;
          }
        }
        await new Promise(resolve => setTimeout(resolve, 300));
        if (signal.aborted) throw signal.reason;
        checkTarget();
        counters.retried++;
      }
    }
    const operation = run().catch(error => {release();throw error;}).finally(() => {
      if (share && pending.get(key) === operation) pending.delete(key);
      if (switching) invalidate();
    });
    if (!share) return operation;
    pending.set(key,operation);
    // Resolve the first consumer after all registered clone callbacks can run.
    return operation.then(r => r);
  };
})();
