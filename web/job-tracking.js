// Observe an existing job only. The submit call is never passed to this module.
(() => {
  'use strict';
  const limitMs = 15 * 60 * 1000;
  const limitText = (limitMs/60000) + ' 分钟';
  const stages = new Set(['accepted','queued','running','checking','importing','compiling','verifying','saving']);

  function create(field, stop, report) {
    let current = null;
    stop.disabled = true;
    stop.title = '每次最多跟踪 ' + limitText + '。仅停止前端跟踪，未取消后台执行。';
    stop.onclick = () => current?.pause('已停止跟踪');

    function reset() {
      current?.finish(null);
      field.value = '';
    }

    // One timer for the whole observation, one for the gap between completed reads.
    // A stopped read may still settle after resume (some transports ignore abort).
    function observe({id, valid, read, interval, progress}) {
      const jobId = String(id ?? '').trim();
      if (!jobId) throw Error('未取得任务号，请先核对执行记录，不要重复提交。');
      if (current) throw Error('正在跟踪任务，请先停止跟踪。');
      if (!valid()) return Promise.resolve(null);
      field.value = jobId;
      field.readOnly = true;
      stop.disabled = false;
      return new Promise(resolve => {
        const start = Date.now();
        const controller = new AbortController();
        const run = {finish, pause};
        current = run;
        let next;
        const deadline = setTimeout(expire, limitMs);

        function finish(result) {
          if (current !== run) return;
          current = null;
          clearTimeout(next);
          clearTimeout(deadline);
          stop.disabled = true;
          field.readOnly = false;
          if (result === null) controller.abort(); // only the status request
          resolve(result);
        }
        function pause(reason) {
          if (current !== run) return;
          finish(null);
          if (valid()) report(reason + '。仅停止前端跟踪，未取消后台执行。任务号 ' + jobId + ' 已保留，可按任务号继续查询，请勿重复提交。');
        }
        function expire() { pause('已达到 ' + limitText + '跟踪上限'); }
        function active() {
          if (current !== run) return false;
          if (!valid()) { finish(null); return false; }
          // Background tabs can wake after a suspended timer's deadline.
          if (Date.now() - start >= limitMs) { expire(); return false; }
          return true;
        }
        async function check() {
          if (!active()) return;
          try {
            const result = await read(jobId, controller.signal);
            if (!active()) return;
            const replyId = result?.job_id ?? result?.id;
            if (replyId != null && String(replyId) !== jobId) throw Error('返回的任务号与查询不符');
            if (!result?.state) throw Error('未取得有效的任务状态');
            if (!stages.has(result.state)) { finish(result); return; }
            progress(result);
            if (active()) next = setTimeout(check, interval);
          } catch (e) {
            if (active()) pause('任务状态待核对，' + e.message);
          }
        }
        check();
      });
    }
    return {observe, reset};
  }

  window.BridgeJobTracking = {create, limitMs};
})();
