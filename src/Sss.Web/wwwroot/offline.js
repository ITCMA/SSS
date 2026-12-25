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

let editorState;
const lines = value => value.split(/\r?\n/).map(x => x.trim()).filter(Boolean);
function previewConfig() {
  const invalid = !cfgDraft.size || [...cfgDraft.values()].some(v => JSON.stringify(v).includes('":null') || v === null);
  $('cfg-export').disabled = invalid;
  $('cfg-validate').disabled = invalid;
  $('cfg-save').disabled = invalid || !editorState?.writable || editorState.pending;
  $('cfg-restore').disabled = !!cfgDraft.size || !editorState?.writable || !editorState.backupUtc;
  $('cfg-activate').disabled = !!cfgDraft.size || !editorState?.writable || !editorState.pending;
  $('cfg-preview').hidden = !cfgDraft.size;
  $('cfg-preview').textContent = [...cfgDraft].map(([key, next]) => {
    const f = editorState.fields.find(x => x.path === key);
    return f.target + ' · ' + key + '\n' + JSON.stringify(f.value, null, 2) + ' → ' + JSON.stringify(next, null, 2);
  }).join('\n\n');
  $('cfg-feedback').textContent = '';
}

function editControl(name, schema, value, change) {
  const bool = schema.type === 'boolean', numeric = ['integer','number'].includes(schema.type);
  const input = schema.enum ? el('select', {}, ...schema.enum.map(v => el('option', { value: v, text: v || '—' })))
    : schema.type === 'array' ? el('textarea', { rows: 4 })
    : el('input', { type: bool ? 'checkbox' : numeric ? 'number' : 'text' });
  input.setAttribute('aria-label', name);
  if (bool) input.checked = value;
  else input.value = Array.isArray(value) ? value.join('\n') : value ?? '';
  if (numeric) input.step = schema.type === 'integer' ? '1' : 'any';
  input.addEventListener('input', () => change(bool ? input.checked : numeric ?
    (input.validity.valid && input.value !== '' ? input.valueAsNumber : null)
    : schema.type === 'array' ? lines(input.value) : input.value));
  return input;
}

function configEditor(c) {
  const f = c.field;
  if (!f || editorState.pending) return c.value;
  const val = cfgDraft.has(c.path) ? cfgDraft.get(c.path) : structuredClone(f.value);
  const update = next => {
    if (JSON.stringify(next) === JSON.stringify(f.value)) cfgDraft.delete(c.path);
    else cfgDraft.set(c.path, next);
    previewConfig();
  };
  const box = el('div', { class: 'cfg-edit' });
  if (f.schema.items?.properties) {
    const redraw = () => {
      box.replaceChildren();
      val.forEach((site, i) => {
        const group = el('fieldset');
        for (const [k, schema] of Object.entries(f.schema.items.properties)) {
          group.append(el('label', { text: k, title: schema.description }, editControl(k, schema, site[k], v => {
            if (v === null) delete site[k]; else site[k] = v;
            update(val);
          })));
        }
        const remove = el('button', { type: 'button', text: '− ' + t('cfgSite') });
        remove.onclick = () => { val.splice(i, 1); update(val); redraw(); };
        group.append(remove);
        box.append(group);
      });
      const add = el('button', { type: 'button', text: '+ ' + t('cfgSite') });
      add.onclick = () => { val.push({ Name: '', Networks: [], Kind: '' }); update(val); redraw(); };
      box.append(add);
    };
    redraw();
  } else box.append(editControl(c.path, f.schema, val, update));
  return el('div', {}, box, el('small', { text: '→ ' + f.target }),
    el('details', {}, el('summary', { text: '?' }), el('p', { text: f.schema.description })));
}

async function setupEditor() {
  const r = await fetch('api/helpdesk/config/editor', { cache: 'no-store' });
  if (!r.ok) { $('cfg-mode').textContent = t('cfgRead'); return; }
  editorState = await r.json();
  const e = editorState;
  for (const field of e.fields) {
    let c = state.cfg.find(row => row.path === field.path);
    if (!c) {
      state.cfg = state.cfg.filter(row => !row.path.startsWith(field.path + ':'));
      c = { path: field.path, source: field.value.length ? field.target : 'default', explicit: !!field.value.length, value: JSON.stringify(field.value) };
      state.cfg.push(c);
    }
    c.field = field;
  }
  $('cfg-mode').textContent = [e.pending && t('cfgPending'), !e.writable && t('cfgRead'),
    e.backupUtc && t('cfgRestore') + ' · ' + new Date(e.backupUtc).toLocaleString()].filter(Boolean).join(' · ');
  for (const action of ['validate','save','restore','activate']) {
    $('cfg-' + action).onclick = async () => {
      const feedback = $('cfg-feedback');
      if (action !== 'validate' && !confirm($('cfg-' + action).textContent + '?\n' +
        (action === 'save' ? $('cfg-preview').textContent : $('cfg-mode').textContent))) return;
      feedback.textContent = '…';
      try {
        const response = await fetch('api/helpdesk/config/' + action, {
          method: 'POST', headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' },
          body: JSON.stringify({ revision: e.revision, changes: Object.fromEntries(cfgDraft), reason: $('cfg-reason').value })
        });
        const result = await response.json();
        if (!response.ok) {
          feedback.textContent = t('error') + ' · ' + (['mixed','conflict','readonly','reason','missing','invalid'].includes(result.error)
            ? t('cfg_' + result.error) : result.error);
          return;
        }
        if (action === 'activate') {
          feedback.textContent = t('cfgRestart');
          return;
        }
        if (action !== 'validate') {
          cfgDraft.clear();
          state.cfg = null;
          await loadCfg();
        }
        feedback.textContent = '✓ ' + $('cfg-' + action).textContent + ' · ' + result.file;
      } catch { feedback.textContent = t('error'); }
    };
  }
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
  $('cfg-reset').onclick = () => { cfgDraft.clear(); previewConfig(); renderCfg(); };
  $('cfg-export').onclick = () => saveLocal(new Blob([configPatch(cfgDraft)], { type: 'application/json' }), 'sss.changes.json');
  refreshGeoStatus();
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
