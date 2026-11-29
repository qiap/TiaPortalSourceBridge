/* I/O snapshots are bound to the project/PLC selected when a read starts. */
(() => {
  const state = { id: '', target: null, busy: false, ready: false, phase: 'initial', error: '', data: null, page: 1, pages: 1, sequence: 0, refSequence: 0, generation: 0, dataVersion: 0, expectedVersion: 0, mode: '' };
  let exporting = false;
  const el = id => document.getElementById(id);
  const text = (id, value) => { el(id).textContent = value || ''; };
  const normalize = s => (s || '').replace(/\\/g, '/').toLowerCase();
  const target = () => ({ project_path: currentStatus.active_project || currentStatus.project_path || '', plc_name: currentStatus.target_plc || '', target_token: currentStatus.target_token || '' });
  const same = (a, b) => !!a && !!b && normalize(a.project_path) === normalize(b.project_path) &&
    a.plc_name === b.plc_name && a.target_token === b.target_token;
  const current = () => same(state.target, target());
  const complete = () => state.ready && state.dataVersion >= 2 && !state.busy && current();
  function replaceOptions(id, label, entries) {
    const select = el(id), previous = select.value, values = [...new Set(entries || [])].filter(Boolean);
    select.replaceChildren(new Option(label, ''));
    for (const value of values) select.add(new Option(value, value));
    select.value = values.includes(previous) ? previous : '';
  }
  function invalidate() {
    state.generation++; state.sequence++; state.refSequence++;
    state.ready = false; state.busy = false; state.data = null; state.id = '';
    state.dataVersion = 0; state.expectedVersion = 0;
    el('ioWarningsBox').hidden = true; el('ioReferencesPanel').hidden = true;
    text('ioPageLabel', ''); text('ioSummary', '');
  }
  function fail(reason) {
    invalidate(); state.phase = 'failed'; state.error = reason;
    empty('ioRows', '读取失败：' + reason); message('读取失败：' + reason); controls();
  }
  window.cylinderIoState = () => ({id: complete() ? state.id : '', busy: state.busy, target: target()});
  window.cylinderIoInvalidate = () => {
    invalidate(); state.phase = 'target_changed';
    empty('ioRows','气缸写入操作结束，请从博途重新读取当前工程。');
    el('ioReferencesPanel').hidden = true; el('ioWarningsBox').hidden = true;
    message('请从博途重新读取，获取最新点位和气缸列表。'); controls();
  };
  const message = value => {text('ioMessage', value); if(window.IoLayout)window.IoLayout.progress(value);};
  const cell = value => { const td = document.createElement('td'); td.textContent = value == null ? '' : String(value); td.style.cssText = 'padding:10px;border-bottom:1px solid var(--card-border);white-space:pre-wrap;word-break:break-word;'; return td; };
  const empty = (id, value) => { const tr = document.createElement('tr'); const td = cell(value); td.colSpan = 6; tr.appendChild(td); el(id).replaceChildren(tr); };
  const filters = () => ({ area: el('ioArea').value, q: el('ioSearch').value, table: el('ioTableFilter').value, group: el('ioGroupFilter').value, view: el('ioView').value });
  const url = (path, extra = {}) => '/api/io/' + path + '?' + new URLSearchParams({ id: state.id, ...filters(), ...extra });
  async function json(path, options) {
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 30000);
    try {
      const response = await fetch(path, { cache: 'no-store', ...options, signal: controller.signal });
      const data = await response.json();
      if (!response.ok) throw new Error(data?.error || '请求失败：' + response.status);
      return data;
    } catch (error) {
      if (controller.signal.aborted) throw new Error('请求超时，请检查看板连接。后台读取可能仍在继续。');
      throw error;
    } finally { clearTimeout(timer); }
  }
  function controls() {
    const t = target();
    if(el('ioPager'))el('ioPager').hidden=!state.ready||!current()||!state.data?.total;
    if(el('ioEmpty'))el('ioEmpty').hidden=state.ready||state.busy;
    if(el('ioTableWrap'))el('ioTableWrap').hidden=!state.ready&&!state.busy;
    for(const id of ['ioSourceButton','ioEmptyLive','ioEmptyCache'])if(el(id))el(id).disabled=state.busy||!t.target_token||!t.plc_name;
    if(el('ioSourceBadge')&&!state.ready)el('ioSourceBadge').textContent=state.busy?'读取中…':'尚未读取';
    el('ioReadButton').disabled = state.busy || !t.target_token || !t.plc_name;
    el('ioReadButton').textContent = state.busy ? '读取中…' : '从博途重新读取';
    el('ioExportButton').disabled = exporting || !complete() || !state.data?.total;
    el('ioPrev').disabled = !state.ready || !current() || state.page <= 1;
    el('ioNext').disabled = !state.ready || !current() || state.page >= state.pages;
    if (window.cylinderSync) window.cylinderSync();
    if (window.IoLayout) window.IoLayout.update({...state, current: current(), selected: t});
  }
  window.ioTargetChanged = () => {
    const t = target(); if(!window.IoLayout)text('ioTarget', (t.plc_name || '未选择 PLC') + (state.busy?' · 扫描中':state.ready?' · 已读取快照':''));
    if (state.target && !current()) {
      empty('ioRows', '工程或 PLC 已切换，请重新读取。'); text('ioSummary', '上一份读取结果属于其它目标，已停止显示。');
      el('ioReferencesPanel').hidden = true; el('ioWarningsBox').hidden = true;
      invalidate(); state.target = null;
      state.phase = 'target_changed'; state.error = '';
      message('请选择“从博途重新读取”，获取当前目标的数据。');
    }
    controls();
  };
  window.ioRead = async (mode = "live") => {
    if (window.cylinderApplying) { message('气缸写入任务正在执行，请在气缸页查看进度。'); return; }
    if (state.busy) return;
    const selected = target();
    if (!selected.target_token || !selected.plc_name) { message('请先选择工程与 PLC，等待目标识别完成。'); return; }
    invalidate(); const generation = state.generation;
    replaceOptions('ioGroupFilter', '全部工程组', []);
    replaceOptions('ioTableFilter', '全部变量表', []);
    state.busy = true; state.target = selected; state.page = 1; state.mode = mode;
    state.phase = 'reading'; state.error = ''; state.data = null;
    el('ioReferencesPanel').hidden = true; el('ioWarningsBox').hidden = true; text('ioSummary', '');
    empty('ioRows', '正在读取新的数据快照…'); message('正在启动读取…'); controls();
    try {
      const started = await json('/api/io/read', { method: 'POST', headers: { 'Content-Type': 'application/json' }, body: JSON.stringify({ ...selected, mode }) });
      if (generation !== state.generation || !current()) return;
      if (!started || typeof started.id !== 'string' || !started.id.trim()) throw new Error('看板未返回有效读取任务，请刷新页面后重试。');
      state.id = started.id;
      while (true) {
        const status = await json(url('status'));
        if (generation !== state.generation || !current()) return;
        if (!status || !['reading', 'running', 'completed', 'failed'].includes(status.state)) throw new Error('看板返回了无法识别的读取状态，请刷新页面后重试。');
        if (status.id && status.id !== state.id) throw new Error('读取任务标识与请求不一致。');
        message(status.message);
        if (status.state === 'failed') throw new Error(status.error || '读取失败');
        const completed = status.state === 'completed';
        const version = status.data_version || (completed ? 2 : 0);
        if ((status.data_available || completed) && version > state.expectedVersion) {
          state.expectedVersion = version;
          const loaded = load();
          // Continue polling while the first page is in flight. A late preview
          // cannot delay a final page or hide an intervening task failure.
          if (completed) await loaded;
        }
        if (generation !== state.generation || completed) break;
        await new Promise(resolve => setTimeout(resolve, 1000));
      }
    } catch (error) { if (generation === state.generation && current()) fail(error.message); }
    finally { if (generation === state.generation) { state.busy = false; controls(); } }
  };
  async function load() {
    if (!state.id || !current()) return;
    const sequence = ++state.sequence, id = state.id;
    try {
      const data = await json(url('data', { page: state.page }));
      if (sequence !== state.sequence || id !== state.id || !current()) return;
      if (data.id && data.id !== id) throw new Error('点位快照标识与请求不一致。');
      const version = data.data_version || 2;
      if (version < state.dataVersion || version < state.expectedVersion) return;
      if (el('ioView').value === 'points' && !Array.isArray(data.groups)) {
        fail('当前看板服务尚未支持 Bool 映射点位，请更新或重开看板后再读取。');
        return;
      }
      if (version > state.dataVersion) {
        replaceOptions('ioGroupFilter', '全部工程组', data.groups);
        replaceOptions('ioTableFilter', '全部变量表', data.tables);
      }
      state.dataVersion = version;
      const pending = data.references_pending === true || version === 1;
      const stamp = pending ? data.points_read_utc : data.read_completed_utc;
      const stampText = stamp ? new Date(stamp).toLocaleString() : '未提供';
      state.ready = true; state.page = data.page; state.pages = Math.max(1, Math.ceil(data.total / data.page_size));
      state.phase = pending ? 'points' : 'ready'; state.error = ''; state.data = data;
      if(el('ioSourceBadge'))el('ioSourceBadge').textContent=state.mode==='source'?'本地源码快照 · 可能落后于博途':'实时工程快照 · '+stampText;
      text('ioSummary', '数据来源：' + (state.mode === 'source' ? '本地源码快照（可能落后于博途）' : '本次从博途读取的工程快照') + '\n' + (pending ? '点位读取：' : '读取完成：') + stampText + '  ·  变量表 ' + data.tables_read + '/' + data.tables_total + '  ·  当前筛选 ' + data.total + ' / 全部 ' + data.total_all + ' 项\n' + (pending ? '引用读取中' : data.reference_source + '：' + data.reference_coverage) + '\n此表不是在线实时值；工程修改后请重新读取。');
      el('ioWarningsBox').hidden = data.warnings.length === 0; text('ioWarnings', data.warnings.join('\n'));
      text('ioPageLabel', '第 ' + state.page + ' / ' + state.pages + ' 页 · 每页 100 项');
      const fragment = document.createDocumentFragment();
      data.rows.forEach(row => {
        const tr = document.createElement('tr');
        [row.name, row.address || (row.area === 'CONST' ? '常量 = ' + row.value : row.area === 'DB' ? 'DB 内部' : row.area === 'LOCAL' ? '块内符号' : '—'), row.data_type, row.comment, [row.origin, row.mapping_group, row.mapping_fc, row.carrier, row.table, row.group, row.unit].filter(Boolean).join(' / ')].forEach(v => tr.appendChild(cell(v)));
        const td = cell(''), button = document.createElement('button'); button.className = 'btn btn-sm'; button.disabled = pending; button.textContent = pending ? '引用读取中' : row.reference_count > 0 ? row.reference_count + ' 处' : '未发现引用';
        button.addEventListener('click', () => references(row.id)); td.appendChild(button); tr.appendChild(td); fragment.appendChild(tr);
      });
      el('ioRows').replaceChildren(fragment);
      if (!data.rows.length) empty('ioRows', '当前筛选范围没有变量。可选择“全部变量和常量”或查看读取警告。');
      controls();
    } catch (error) { if (sequence === state.sequence && id === state.id && current()) fail(error.message); }
  }
  window.ioFilter = () => { if (!state.ready) return; state.page = 1; state.refSequence++; el('ioReferencesPanel').hidden = true; load(); };
  let searchTimer;
  window.ioSearchChanged = () => { clearTimeout(searchTimer); searchTimer = setTimeout(window.ioFilter, 300); };
  window.ioPage = delta => { if (!state.ready) return; state.page = Math.max(1, Math.min(state.pages, state.page + delta)); load(); };
  async function references(row) {
    if (!complete()) return;
    const sequence = ++state.refSequence, id = state.id;
    try {
      const data = await json(url('references', { row }));
      if (id !== state.id || !current() || sequence !== state.refSequence) return;
      el('ioReferencesPanel').hidden = false; text('ioReferencesTitle', data.name + '  ' + data.address + ' — ' + data.total + ' 条引用证据');
      text('ioReferencesNote', data.coverage);
      const fragment = document.createDocumentFragment();
      data.references.forEach(r => { const tr = document.createElement('tr'); [r.block, r.group, r.access, r.location, r.evidence, r.source + ' / ' + r.state].forEach(v => tr.appendChild(cell(v))); fragment.appendChild(tr); });
      el('ioReferencesRows').replaceChildren(fragment);
      if (!data.total) empty('ioReferencesRows', '当前读取范围内未匹配到引用；不代表该变量未使用。');
      if(!window.matchMedia||!window.matchMedia('(min-width: 1500px)').matches)el('ioReferencesPanel').scrollIntoView({ behavior: 'smooth', block: 'nearest' });
    } catch (error) { if (id === state.id && current() && sequence === state.refSequence) message('引用读取失败：' + error.message); }
  }
  window.ioExport = async () => {
    if (exporting || !complete()) return;
    const id = state.id, selected = state.target;
    const controller = new AbortController();
    const timer = setTimeout(() => controller.abort(), 30000);
    exporting = true;
    el('ioExportButton').disabled = true;
    try {
      const response = await fetch(url('export'), { cache: 'no-store', signal: controller.signal });
      if (!response.ok) { const data = await response.json(); throw new Error(data.error || '导出失败'); }
      const blob = await response.blob();
      if (id !== state.id || !same(selected, target())) throw new Error('导出期间目标已切换，请重新读取后导出。');
      const objectUrl = URL.createObjectURL(blob), a = document.createElement('a');
      a.href = objectUrl; a.download = 'TIA-IO-' + new Date().toISOString().slice(0, 10) + '.xlsx'; a.click(); setTimeout(() => URL.revokeObjectURL(objectUrl), 10000);
      message('Excel 已导出，包含当前筛选的全部分页、引用明细和读取说明。');
    } catch (error) {
      if (id === state.id && same(selected, target())) message('导出失败：' + (controller.signal.aborted ? '请求超时，请重试导出。' : error.message));
    } finally { clearTimeout(timer); exporting = false; controls(); }
  };
  ioTargetChanged();
})();
