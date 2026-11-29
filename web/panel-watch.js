(() => {
  'use strict';
  const watchers = [];
  let lastScope, timer;
  const active = id => document.getElementById(id)?.closest('.tab-content')?.classList.contains('active');
  function tick() {
    const status = window.currentStatus || {};
    const key = JSON.stringify([status.active_project || status.project_path, status.target_plc, status.target_token]);
    const changed = key !== lastScope;
    lastScope = key;
    for (const {id, fn} of watchers) {
      if (changed || (!document.hidden && active(id))) fn();
    }
  }
  function schedule() {
    const needed = !document.hidden && watchers.some(({id}) => active(id));
    if (needed && timer === undefined) timer = setInterval(tick, 750);
    if (!needed && timer !== undefined) { clearInterval(timer); timer = undefined; }
  }
  function watch(id, fn) {
    watchers.push({id, fn});
    fn();
    schedule();
  }
  async function copyText(text) {
    if (navigator.clipboard?.writeText) return navigator.clipboard.writeText(text);
    const input = document.createElement('textarea');
    input.value = text;
    input.style.cssText = 'position:fixed;opacity:0';
    document.body.append(input);
    try {
      input.select();
      if (!document.execCommand('copy')) throw Error('浏览器未允许复制。');
    } finally { input.remove(); }
  }
  window.DashboardPanels = {watch, tick, copyText};
  document.addEventListener('visibilitychange', () => {schedule(); if (!document.hidden) tick();});
  window.addEventListener('bridge-target-change', tick);
  window.addEventListener('bridge-tab-change', () => { schedule(); tick(); });
})();
