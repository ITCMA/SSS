'use strict';
// Local drafts only. Never copy the effective configuration or its secrets into a file.
const cfgDraft = new Map();
function configPatch(draft) {
  const root = Object.create(null);
  for (const [path, value] of draft) {
    const keys = path.split(':');
    let node = root;
    for (const key of keys.slice(0, -1)) node = node[key] ??= Object.create(null);
    node[keys.at(-1)] = value;
  }
  return JSON.stringify({ Sss: root }, null, 2);
}

let editorState, editorOpen = false, editorBusy = false;
const invalidConfig = Symbol('invalid input');
const invalidValue = value => value === invalidConfig ||
  (Array.isArray(value) ? value.some(invalidValue) : value !== null && typeof value === 'object' && Object.values(value).some(invalidValue));
function previewConfig() {
  const valid = cfgDraft.size > 0 && ![...cfgDraft.values()].some(invalidValue);
  const target = new Set([...cfgDraft.keys()].map(k => editorState.fields.find(f => f.path === k).target));
  const canWrite = target.size === 1 && editorState.resources[[...target][0]] === 'ready';
  $('cfg-export').disabled = editorBusy || !valid;
  $('cfg-validate').disabled = editorBusy || !valid || target.size !== 1;
  $('cfg-save').disabled = editorBusy || !valid || !canWrite || !editorState?.writable || editorState.pending;
  $('cfg-restore').disabled = editorBusy || !!cfgDraft.size || !editorState?.writable || !editorState.backupUtc;
  $('cfg-activate').disabled = editorBusy || !!cfgDraft.size || !editorState?.writable || editorState.status !== 'saved';
  $('cfg-external').hidden = !['external','invalid'].includes(editorState?.status);
  $('cfg-external').disabled = editorBusy;
  $('cfg-preview').hidden = !cfgDraft.size;
  $('cfg-preview').textContent = [...cfgDraft].map(([key, next]) => {
    const f = editorState.fields.find(x => x.path === key);
    return f.target + ' · ' + key + '\n' + JSON.stringify(f.value, null, 2) + ' → ' +
      (invalidValue(next) ? t('cfg_invalid') : next === null ? t('cfgRemove') : JSON.stringify(next, null, 2));
  }).join('\n\n');
}

const limits = {
  RefreshSeconds: [5, 10000000, 'cfgSeconds'], 'Citrix:Workers': [1, 16],
  'Citrix:RequestTimeoutSeconds': [0, 10000000, 'cfgSeconds'], Latitude: [-90, 90], Longitude: [-180, 180],
  ConfigHistoryLimit: [1, 50], ConfigBackupRetentionDays: [1, 365, 'cfgDays']
};
function editControl(name, schema, value, change) {
  const bool = schema.type === 'boolean', numeric = ['integer','number'].includes(schema.type);
  if (schema.type === 'array') {
    const rows = [...(value ?? [])];
    const box = el('div', { class: 'cfg-list' });
    const draw = () => {
      box.replaceChildren(...rows.map((entry, i) => {
        const input = editControl(name + ' ' + (i + 1), schema.items, entry, next => {
          rows[i] = next;
          change(rows.includes('') ? invalidConfig : [...rows]);
        });
        const remove = el('button', { type: 'button', text: t('cfgRemoveRow') });
        remove.onclick = () => { rows.splice(i, 1); change(rows.includes('') ? invalidConfig : [...rows]); draw(); };
        return el('div', { class: 'rowactions' }, input, remove);
      }));
      const add = el('button', { type: 'button', text: t('cfgAddRow') });
      add.onclick = () => { rows.push(schema.items.enum?.[0] ?? ''); change(rows.includes('') ? invalidConfig : [...rows]); draw(); };
      box.append(add);
    };
    draw();
    return box;
  }
  const input = schema.enum ? el('select', {}, ...schema.enum.map(v => el('option', { value: v, text: v || '—' })))
    : el('input', { type: bool ? 'checkbox' : numeric ? 'number' : 'text' });
  input.setAttribute('aria-label', name);
  if (bool) input.checked = value;
  else {
    if (schema.enum && value != null) value = schema.enum.find(v => v.toLowerCase() === String(value).toLowerCase()) ?? value;
    input.value = value ?? '';
  }
  if (numeric) {
    input.step = schema.type === 'integer' ? '1' : 'any';
    const bounds = schema.minimum !== undefined ? [schema.minimum, schema.maximum] : limits[name] ?? (schema.type === 'integer' ? [0, 10000000] : null);
    if (bounds) [input.min, input.max] = bounds;
  }
  input.addEventListener('input', () => change(bool ? input.checked : numeric ?
    (input.validity.valid && input.value !== '' ? input.valueAsNumber : input.validity.valid ? undefined : invalidConfig)
    : input.value));
  return input;
}

function configEditor(c) {
  const f = c.field;
  if (!f || editorState.pending) return c.value;
  const draft = cfgDraft.get(c.path);
  const val = structuredClone(draft === null ? f.default : invalidValue(draft) || draft === undefined ? f.value : draft);
  const update = next => {
    if (next === undefined) next = invalidConfig;
    if (!invalidValue(next) && ((JSON.stringify(next) === JSON.stringify(f.value) && f.explicit) || (next === null && !f.explicit))) cfgDraft.delete(c.path);
    else cfgDraft.set(c.path, next);
    $('cfg-feedback').textContent = '';
    previewConfig();
  };
  const box = el('div', { class: 'cfg-edit' });
  if (f.schema.items?.properties) {
    const redraw = () => {
      box.replaceChildren();
      val.forEach((site, i) => {
        const group = el('fieldset', {}, el('legend', { text: t('cfgSite') + ' ' + (i + 1) }));
        for (const [k, schema] of Object.entries(f.schema.items.properties)) {
          const caption = el('span', { text: k, title: schema.description });
          group.append(el('div', {}, caption, editControl(k, schema, site[k], v => {
            if (v === undefined) delete site[k]; else site[k] = v;
            update(val.some(item => Object.values(item).includes(invalidConfig)) ? invalidConfig : val);
          })));
        }
        const remove = el('button', { type: 'button', text: t('cfgRemoveRow') });
        remove.onclick = () => { val.splice(i, 1); update(val); redraw(); };
        group.append(remove);
        box.append(group);
      });
      const add = el('button', { type: 'button', text: t('cfgAddRow') + ' · ' + t('cfgSite') });
      add.onclick = () => { val.push({ Name: '', Networks: [], Kind: '' }); update(val); redraw(); };
      box.append(add);
    };
    redraw();
  } else box.append(editControl(c.path, f.schema, val, update));
  const reset = el('button', { type: 'button', text: t('cfgDefault') });
  reset.onclick = () => { update(structuredClone(f.default)); renderConfigGroups(); };
  const remove = el('button', { type: 'button', text: t('cfgRemove'), disabled: !f.explicit ? '' : null });
  remove.disabled = !f.explicit;
  remove.onclick = () => { update(null); renderConfigGroups(); };
  return el('div', {}, box,
    el('small', { text: t('colSource') + ' · ' + cfgSourceName(c.source) + ' → ' + f.target +
      (limits[c.path]?.[2] ? ' · ' + t(limits[c.path][2]) : '') + (draft === null ? ' · ' + t('cfgRemove') : '') }),
    el('div', { class: 'rowactions' }, reset, remove),
    el('details', {}, el('summary', { text: t('cfgDefault') + ' · ' + JSON.stringify(f.default) }),
      el('p', { text: configDescription(c.path, f.schema.description) })));
}

function configDescription(path, description) {
  const key = 'cfgDesc_' + path;
  const localized = t(key);
  return localized === key ? description : localized;
}
const configGroups = {
  cfgGeneral: ['RefreshSeconds', 'Provider', 'StoreFrontUrl', 'Health'],
  cfgCitrix: ['Citrix'], cfgHelpdesk: ['Helpdesk', 'Reports'], cfgRoles: ['Roles', 'Auth'],
  cfgNetworks: ['Environment:Locations'], cfgGeo: ['Environment:OfflineGeoIp', 'Environment:PreferOfflineGeoIp'],
  cfgNotify: ['Notify', 'Alerts'], cfgPrivacy: ['Privacy'], cfgRetention: ['Trend', 'Environment:LocationHistoryDays', 'ConfigHistoryLimit', 'ConfigBackupRetentionDays'],
  cfgLogging: ['Audit', 'Metrics']
};

function renderConfigGroups() {
  if (!editorOpen || !editorState) return;
  const groups = new Map();
  for (const row of state.cfg) {
    const key = Object.keys(configGroups).find(k => configGroups[k].some(p => row.path === p || row.path.startsWith(p + ':'))) ?? 'cfgAdvanced';
    if (!groups.has(key)) groups.set(key, []);
    if (row.field) groups.get(key).push(row);
  }
  const container = $('cfg-groups');
  const existing = new Set([...container.querySelectorAll('details[data-cfg-group][open]')].map(e => e.dataset.cfgGroup));
  if (!container.childElementCount) existing.add('cfgGeneral');
  container.replaceChildren(...[...groups].map(([key, rows]) => {
    const details = el('details', { class: 'fold', 'data-cfg-group': key }, el('summary', { text: t(key) }),
      ...(rows.length ? rows.map(row => el('div', { class: 'cfg-field' },
        el('strong', { text: configDescription(row.path, row.path) }),
        el('small', { class: 'muted', text: ' ' + row.path }), configEditor(row)))
      : [el('p', { class: 'muted', text: t('cfgSeeExpert') })]));
    details.open = existing.has(key);
    return details;
  }));
}

async function submitConfig(action, snapshot) {
  const feedback = $('cfg-feedback');
  if (editorBusy || !editorState) return;
  if (!action.startsWith('validate') && !confirm(t('cfg' + action[0].toUpperCase() + action.slice(1)) + '?\n' +
    (action === 'save' ? $('cfg-preview').textContent : $('cfg-mode').textContent))) return;
  editorBusy = true;
  previewConfig();
  feedback.textContent = '…';
  try {
    const response = await fetch('api/helpdesk/config/' + action, {
      method: 'POST', headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' },
      body: JSON.stringify({ revision: editorState.revision, changes: Object.fromEntries(cfgDraft), reason: $('cfg-reason').value, snapshot })
    });
    const result = await response.json();
    if (!response.ok) {
      feedback.textContent = t('error') + ' · ' + (result.error?.includes(':') ? result.error : t('cfg_' + result.error)) +
        (result.operation ? ' · ' + result.operation : '');
      return;
    }
    if (action === 'activate') {
      feedback.textContent = t('cfgRestart') + (result.audited === false ? ' · ' + t('cfgAuditWarning') : '');
      return;
    }
    if (action === 'restore' || action === 'save') {
      cfgDraft.clear();
      state.cfg = null;
      await loadCfg();
    }
    feedback.textContent = '✓ ' + result.file + (action === 'validate-external' ? ' · ' + t('cfgExternalRestart') : '') +
      (result.audited === false ? ' · ' + t('cfgAuditWarning') : '') + ' · ' + result.operation;
  } catch { feedback.textContent = t('error'); }
  finally { editorBusy = false; previewConfig(); }
}

function renderConfigHistory() {
  $('cfg-history-diff').hidden = true;
  $('cfg-history').replaceChildren(...editorState.history.map(v => {
    const compare = el('button', { type: 'button', text: t('cfgCompare') });
    const restore = el('button', { type: 'button', text: t('cfgRestore') });
    const against = el('select', { 'aria-label': t('cfgCompare') },
      el('option', { value: '', text: t('cfgCompareCurrent') }),
      ...editorState.history.filter(other => other.id !== v.id && other.target === v.target).map(other =>
        el('option', { value: other.id, text: new Date(other.at).toLocaleString() + ' · ' + (other.actor ?? other.id) })));
    against.onchange = () => restore.remove();
    restore.disabled = !editorState.writable || (!v.current && editorState.pending);
    compare.onclick = async () => {
      const out = $('cfg-history-diff');
      out.hidden = false;
      try {
        const r = await fetch('api/helpdesk/config/history/' + v.id + '?revision=' + encodeURIComponent(editorState.revision) +
          (against.value ? '&other=' + encodeURIComponent(against.value) : ''), { cache: 'no-store' });
        if (!r.ok) throw new Error();
        out.textContent = (await r.json()).map(row => row.path + ' · ' +
          (row.changed ? JSON.stringify(row.current) + ' → ' + JSON.stringify(row.previous) : ' =')).join('\n');
        restore.onclick = () => { if (!cfgDraft.size) submitConfig('restore', v.id); };
        if (!against.value) compare.after(restore);
      } catch { out.textContent = t('error'); }
    };
    return el('p', { class: 'rowactions' }, new Date(v.at).toLocaleString() + ' · ' + v.target + ' · ' +
      (v.actor ?? '') + ' · ' + v.fields.join(', ') + ' · ' + v.id, against, compare);
  }));
}

async function setupEditor() {
  const r = await fetch('api/helpdesk/config/editor', { cache: 'no-store' });
  editorState = r.ok ? await r.json() : null;
  $('cfg-toggle').hidden = !editorState;
  $('cfg-workspace').hidden = !editorState || !editorOpen;
  $('cfg-access').hidden = !!editorState;
  if (!editorState) return;
  const e = editorState;
  for (const field of e.fields) {
    let c = state.cfg.find(row => row.path === field.path);
    if (!c) {
      state.cfg = state.cfg.filter(row => !row.path.startsWith(field.path + ':'));
      c = { path: field.path, source: field.explicit ? field.target : 'default', explicit: field.explicit, value: JSON.stringify(field.value) };
      state.cfg.push(c);
    }
    c.field = field;
  }
  $('cfg-toggle').onclick = () => {
    editorOpen = !editorOpen;
    $('cfg-toggle').textContent = t(editorOpen ? 'cfgClose' : 'cfgOpen');
    $('cfg-toggle').setAttribute('aria-pressed', String(editorOpen));
    $('cfg-workspace').hidden = !editorOpen;
    if (editorOpen) $('cfg-expert').open = false;
    renderConfigGroups();
  };
  $('cfg-mode').textContent = [t('cfgStatus_' + e.status), !e.writable && t('cfgRead')].filter(Boolean).join(' · ');
  $('cfg-resources').replaceChildren(...Object.entries(e.resources).map(([name, status]) =>
    el('li', { text: (name.endsWith('.json') ? name : t('cfgRes_' + name)) + ' · ' + t('cfgRes_' + status) })));
  for (const action of ['validate','save','restore','activate']) $('cfg-' + action).onclick = () => submitConfig(action);
  $('cfg-external').onclick = () => submitConfig('validate-external');
  renderConfigGroups();
  renderConfigHistory();
  previewConfig();
}

function saveLocal(blob, name) {
  const url = URL.createObjectURL(blob);
  const a = el('a', { href: url, download: name });
  a.click();
  setTimeout(() => URL.revokeObjectURL(url), 60000);
}

async function unpackCity(file) {
  const limit = 512 * 1024 * 1024;
  if (!file || file.size > limit) throw new Error('size');
  let stream = file.stream();
  if (/\.gz$/i.test(file.name)) stream = stream.pipeThrough(new DecompressionStream('gzip'));
  const chunks = [];
  let size = 0;
  const reader = stream.getReader();
  for (;;) {
    const { done, value } = await reader.read();
    if (done) break;
    size += value.byteLength;
    if (size > limit) { await reader.cancel(); throw new Error('size'); }
    chunks.push(value);
  }
  const blob = new Blob(chunks, { type: 'application/octet-stream' });
  // A format check only. The server verifies the database type when opening it.
  const tail = new Uint8Array(await blob.slice(-131072).arrayBuffer());
  const marker = [171, 205, 239, ...new TextEncoder().encode('MaxMind.com')];
  if (!tail.some((b, i) => b === 171 && marker.every((v, j) => tail[i + j] === v))) throw new Error('format');
  return blob;
}

function initOfflineTools() {
  $('cfg-reset').onclick = () => { cfgDraft.clear(); $('cfg-feedback').textContent = ''; previewConfig(); renderConfigGroups(); };
  $('cfg-export').onclick = () => saveLocal(new Blob([configPatch(cfgDraft)], { type: 'application/json' }), 'sss.changes.json');
  refreshGeoStatus();
  initGeoTools();
  $('geo-save').onclick = async () => {
    const button = $('geo-save');
    button.disabled = true;
    $('geo-result').textContent = '…';
    try {
      const file = await unpackCity($('geo-file').files[0]);
      saveLocal(file, 'city.mmdb');
      $('geo-result').textContent = 'Sss:DataDirectory → geo/city.mmdb · ' + (file.size / 1048576).toFixed(1) + ' MiB';
    } catch { $('geo-result').textContent = t('geoInvalid'); }
    finally { button.disabled = false; }
  };
}

let operationsRequest = 0;
async function loadOperationsSummary() {
  const request = ++operationsRequest;
  const summary = $('operations-summary');
  try {
    const response = await fetch('api/helpdesk/operations-summary', { cache: 'no-store' });
    if (!response.ok) throw new Error();
    const data = await response.json();
    if (request !== operationsRequest) return;
    const c = data.controllers;
    const values = [];
    if (c.total) values.push(t('opsControllers', { n: c.reachable, total: c.total, unknown: c.total - c.reachable - c.unreachable }));
    if (data.pendingReports != null) values.push(t('opsPending', { n: data.pendingReports }));
    for (const sweep of data.retention) {
      const label = t('opsRetention_' + sweep.store);
      values.push(label + ' · ' + t(sweep.ok ? 'statusOk' : sweep.ok === false ? 'statusFail' : 'statusWarn') +
        (sweep.lastSuccess ? ' · ' + new Date(sweep.lastSuccess).toLocaleString() : ''));
    }
    summary.replaceChildren(...values.map(text => el('span', { class: 'badge', text })));
  } catch {
    if (request === operationsRequest) summary.textContent = t('error');
  }
}

function initSecurityAndUpdates() {
  const details = $('security-detail');
  $('security-load').onclick = async () => {
    const button = $('security-load');
    button.disabled = true;
    try {
      const r = await fetch('api/helpdesk/security', { cache: 'no-store' });
      if (!r.ok) throw new Error();
      const { configuration, audit } = await r.json();
      const resources = Object.entries(configuration.resources).map(([name, state]) =>
        (name.endsWith('.json') ? name : t('cfgRes_' + name)) + ' · ' + t('cfgRes_' + state) +
        (configuration.fileAcls[name] ? ' · ' + t('securityAcl_' + configuration.fileAcls[name]) : ''));
      details.replaceChildren(...[
        t('securityMode_' + configuration.mode),
        t('securityAuditCounts', { checked: audit.checkedFiles, failed: audit.failed, skipped: audit.skipped }),
        t('securityBackup_' + configuration.backupAcl), ...resources
      ].map(text => el('li', { text })));
    } catch { details.replaceChildren(el('li', { text: t('error') })); }
    finally { button.disabled = false; }
  };
  const button = $('update-online-check');
  fetch('api/helpdesk/updates', { cache: 'no-store' }).then(async r => {
    button.hidden = !r.ok || !(await r.json()).online;
  }).catch(() => { button.hidden = true; });
  button.onclick = async () => {
    const out = $('update-online-result');
    button.disabled = true;
    out.hidden = false;
    out.textContent = t('loading');
    try {
      const response = await fetch('api/helpdesk/updates/check', { method: 'POST', headers: { 'X-CSRF-TOKEN': await csrf() } });
      if (!response.ok) throw new Error();
      const result = await response.json();
      out.replaceChildren(t(result.updateAvailable ? 'updateNewVersion' : 'updateCurrentVersion') + ' ',
        el('a', { text: result.latest, href: result.url, target: '_blank', rel: 'noopener noreferrer' }));
    } catch { out.textContent = t('updateOnlineUnavailable'); }
    finally { button.disabled = false; }
  };
}

function initAdminTools(checks) {
  const highlights = ['version','uptime','broker','monitor','controllers','audit','notify','geoip','config-editor','https'];
  $('admin-summary').replaceChildren(...highlights.flatMap(id => {
    const rows = checks.filter(c => c.id === id);
    if (!rows.length) return [];
    const health = rows.some(c => c.ok === false) ? 'critical' : rows.some(c => c.ok === null) ? 'warning' : 'good';
    return [el('span', { class: 'badge h-' + health, text: t(CHECK_LABEL[id] ?? id) + ' · ' +
      (id === 'version' || id === 'uptime' ? rows[0].detail : t(health === 'good' ? 'statusOk' : health === 'warning' ? 'statusWarn' : 'statusFail')) })];
  }));
  loadOperationsSummary();
  initSecurityAndUpdates();
  const version = checks.find(c => c.id === 'version')?.detail ?? '—';
  $('update-version').textContent = t('stVersion') + ' · ' + version;
  const connectivity = $('connectivity-detail');
  $('connectivity-load').onclick = async () => {
    connectivity.replaceChildren(t('loading'));
    try {
      const [r, regular] = await Promise.all(['connectivity', 'connectivity/requests'].map(path =>
        fetch('api/helpdesk/' + path, { cache: 'no-store' })));
      if (!r.ok || !regular.ok) throw new Error();
      const data = await r.json(), requests = await regular.json();
      const value = n => n == null ? '—' : n + ' ms';
      const date = iso => iso ? new Date(iso).toLocaleString() : '—';
      connectivity.replaceChildren(el('p', { text: t(data.warmingUp ? 'probeWarm' : 'stUptime') + ' · ' +
        date(data.startedUtc) + ' · ' + t('probeChanges') + ' ' + data.controllerChanges }),
      el('h4', { text: t('probeSynthetic') }),
      ...Object.entries(data.probes).map(([id, probe]) => el('p', {}, el('strong', { text: t(CHECK_LABEL[id] ?? id) + ' ' }),
        t('probeNow') + ' ' + value(probe.currentMs) + ' · ' + t('probeWindow') + ' ' +
        value(probe.meanMs) + ' / ' + value(probe.samples ? probe.maxMs : null) + ' / ' + value(probe.p95Ms) + ' · ' +
        t('probeTimeouts') + ' ' + probe.timeouts + ' · ' + t('probeFailures') + ' ' + probe.failures +
        ' · ' + t('probeLastOk') + ' ' + date(probe.lastSuccess) + ' · ' + t('probeLastError') + ' ' + date(probe.lastError))),
      el('h4', { text: t('probeRegular') }),
      ...(Object.keys(requests).length ? Object.entries(requests).map(([id, request]) => el('p', {},
        el('strong', { text: t(CHECK_LABEL[id] ?? id) + ' ' }),
        t('probeSamples', { n: request.samples, errors: request.errors, timeouts: request.timeouts }) +
        ' · ' + t('probeWindow') + ' ' + value(request.meanMs) + ' / ' + value(request.maxMs) + ' / ' + value(request.p95Ms) +
        ' · ' + t('probeLastOk') + ' ' + date(request.lastSuccess) + ' · ' + t('probeLastError') + ' ' + date(request.lastError)))
        : [el('p', { text: t('probeNoRequests') })]));
    } catch { connectivity.replaceChildren(t('error')); }
  };
  const report = $('diag-report');
  let diagnostic;
  $('diag-preview').onclick = async () => {
    report.hidden = false;
    $('diag-save').disabled = true;
    try {
      const r = await fetch('api/helpdesk/diagnostics', { cache: 'no-store' });
      if (!r.ok) throw new Error();
      diagnostic = JSON.stringify(await r.json(), null, 2);
      report.textContent = diagnostic;
      $('diag-save').disabled = false;
    } catch { report.textContent = t('error'); }
  };
  $('diag-save').onclick = () => saveLocal(new Blob([diagnostic], { type: 'application/json' }), 'sss-diagnostics.json');
  for (const id of ['update-zip','update-hash']) $(id).oninput = () => { $('update-result').textContent = ''; };
  $('update-verify').onclick = async () => {
    const result = $('update-result');
    const file = $('update-zip').files[0], expected = $('update-hash').value.trim().toLowerCase();
    try {
      if (!file || file.size > 512 * 1024 * 1024 || !/^[0-9a-f]{64}$/.test(expected)) throw new Error();
      const zip = new Uint8Array(await file.arrayBuffer());
      if (zip[0] !== 80 || zip[1] !== 75 || zip[2] !== 3 || zip[3] !== 4) throw new Error();
      const hash = [...new Uint8Array(await crypto.subtle.digest('SHA-256', zip))].map(x => x.toString(16).padStart(2, '0')).join('');
      result.textContent = hash === expected ? t('updateReady') : t('updateMismatch');
    } catch { result.textContent = t('updateInvalid'); }
  };
}

function initGeoTools() {
  const out = $('geo-diagnosis');
  let staged;
  const showGeo = async (endpoint, address) => {
    out.hidden = false;
    out.textContent = '…';
    try {
      const r = await fetch('api/helpdesk/geo/' + endpoint, address === undefined ? { cache: 'no-store' } : {
        method: 'POST', headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' },
        body: JSON.stringify({ address })
      });
      if (!r.ok) throw new Error();
      const value = await r.json();
      if (endpoint === 'diagnose') {
        out.textContent = [t('geoKind_' + value.kind), t('geoWhy_' + value.reason),
          value.matches.join(' · '), [value.city,value.country].filter(Boolean).join(', '),
          value.latitude != null && value.longitude != null ? value.latitude + ', ' + value.longitude : ''].filter(Boolean).join('\n');
      } else {
        out.textContent = t('geoStats') + ' · ' + value.total + ' · ' + value.percent.toFixed(1) + '%\n' +
          Object.entries(value.sources).map(([k, n]) => t('geoWhy_' + k) + ' · ' + n).join('\n') +
          '\n' + t('geoDiscrepancies') + ' · ' + value.discrepancies +
          (value.builtUtc ? '\nMMDB · ' + value.builtUtc + ' UTC' : '');
      }
    } catch { out.textContent = t('error'); }
  };
  $('geo-check').onclick = () => showGeo('diagnose', $('geo-address').value.trim());
  $('geo-stats').onclick = () => showGeo('statistics');
  $('geo-file').onchange = () => { staged = null; $('geo-apply').disabled = true; };
  const upload = async install => {
    const output = $('geo-result');
    $('geo-prepare').disabled = $('geo-apply').disabled = true;
    try {
      const file = $('geo-file').files[0];
      if (!file) throw new Error();
      const blob = install ? staged.blob : await unpackCity(file);
      if (blob.size > 256 * 1024 * 1024) throw new Error();
      const r = await fetch('api/helpdesk/geo/import?install=' + install + (install ? '&revision=' + encodeURIComponent(staged.revision) : ''), {
        method: 'POST', headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/octet-stream' }, body: blob
      });
      if (!r.ok) throw new Error();
      const { result, audited } = await r.json();
      staged = install ? null : { blob, revision: result.current };
      output.textContent = (install ? t('geoApply') + ' · ✓ · ' + t('geoDb_' + result.status) : result.existingBuild ?? '—') +
        ' → ' + result.type + ' · ' + result.build + ' UTC' + (!audited ? ' · ' + t('cfgAuditWarning') : '');
      if (install) refreshGeoStatus();
    } catch { output.textContent = t('geoInvalid'); }
    finally { $('geo-prepare').disabled = false; $('geo-apply').disabled = !staged; }
  };
  $('geo-prepare').onclick = () => upload(false);
  $('geo-apply').onclick = () => { if (staged && confirm(t('geoApply') + '?')) upload(true); };
}

async function refreshGeoStatus() {
  const box = $('geo-state');
  try {
    const r = await fetch('api/helpdesk/geo/status', { cache: 'no-store' });
    if (!r.ok) throw new Error();
    const d = await r.json();
    box.textContent = ['MMDB · ' + t('geoDb_' + d.database), t(d.fileFound ? 'geoFound' : 'geoAbsent'),
      d.path, d.databaseType, d.builtUtc && t('geoBuild') + ' ' + d.builtUtc + ' UTC',
      t('geoHits') + ' ' + d.hits + '/' + d.lookups].filter(Boolean).join(' · ');
  } catch { box.textContent = t('error'); }
}
