'use strict';

// SSS front end: a dependency-free single page.
// - All URLs are relative ("api/me"), because the app is hosted below a path such as /sss/ in IIS.
// - Text is only ever written with textContent / attributes, never innerHTML (XSS).
// - Which sessions are shown is decided by the server from the Windows identity; this file only renders.

const LANGS = ['en', 'de', 'fr', 'es', 'zh'];
const $ = (id) => document.getElementById(id);
const store = {
  get(k) { try { return localStorage.getItem(k); } catch { return null; } },
  set(k, v) { try { localStorage.setItem(k, v); } catch { /* ignore */ } },
};

const state = {
  lang: 'en', dict: {}, fallback: {}, range: '24h', filter: '', csrf: null, data: null, timer: null,
  sort: { live: { key: 'started', dir: -1 }, hist: { key: 'ended', dir: -1 }, hd: { key: 'user', dir: 1 } },
  // view: 'mine' = own sessions, 'hdlist' = helpdesk search/overview, 'hduser' = sessions of the chosen user
  liveSeconds: 0, vda: new Map(),   // live measurements read on the VDAs, per session, kept while the page is open
  view: 'mine', target: null, shadow: false, helpdesk: false, caps: {}, cfg: null, reasonRequired: false, hdFilter: '', hdLive: null, expert: false, detailsCtx: null, msgTarget: null, limits: { rttWarn: 80, loadWarn: 7000 }, quality: null,
};

const t = (key, vars = {}) => {
  let s = state.dict[key] ?? state.fallback[key] ?? key;
  for (const [k, v] of Object.entries(vars)) s = s.replaceAll(`{${k}}`, v);
  return s;
};

// ---------- i18n ----------
async function loadDict(lang) {
  const r = await fetch(`i18n/${lang}.json`, { credentials: 'same-origin' });
  if (!r.ok) throw new Error('i18n');
  return r.json();
}

async function setLang(lang) {
  if (!LANGS.includes(lang)) lang = 'en';
  state.lang = lang;
  state.dict = lang === 'en' ? state.fallback : await loadDict(lang);
  document.documentElement.lang = lang;
  $('lang').value = lang;
  store.set('sss.lang', lang);
  for (const el of document.querySelectorAll('[data-i18n]')) el.textContent = t(el.dataset.i18n);
  for (const el of document.querySelectorAll('[data-i18n-ph]')) el.placeholder = t(el.dataset.i18nPh);
  for (const el of document.querySelectorAll('[data-i18n-aria]')) el.setAttribute('aria-label', t(el.dataset.i18nAria));
  buildHeads();
  render();
  renderHd();
}

// ?lang=xx and ?theme=light|dark let the README screenshots be reproduced; they only set the usual preferences.
const QUERY = new URLSearchParams(location.search);

function detectLang() {
  const q = QUERY.get('lang');
  if (q && LANGS.includes(q)) return q;
  const saved = store.get('sss.lang');
  if (saved && LANGS.includes(saved)) return saved;
  const nav = (navigator.language || 'en').slice(0, 2).toLowerCase();
  return LANGS.includes(nav) ? nav : 'en';
}

// ---------- formatting ----------
// Times are shown to the second; Citrix timestamps in the expert view even to the millisecond.
const fmtDate = (iso) => iso ? new Intl.DateTimeFormat(state.lang, { dateStyle: 'short', timeStyle: 'medium' }).format(new Date(iso)) : '–';
const fmtDateMs = (iso) => new Intl.DateTimeFormat(state.lang, { year: '2-digit', month: '2-digit', day: '2-digit', hour: '2-digit', minute: '2-digit', second: '2-digit', fractionalSecondDigits: 3 }).format(new Date(iso));

function fmtDur(seconds) {
  if (seconds == null || seconds < 0) return '–';
  const d = Math.floor(seconds / 86400), h = Math.floor(seconds % 86400 / 3600), m = Math.floor(seconds % 3600 / 60), sec = Math.floor(seconds % 60);
  if (d) return `${d}d ${h}h`;
  if (h) return `${h}h ${m}m`;
  if (m) return `${m}m ${sec}s`;
  return `${sec}s`;
}

// Milliseconds in a sensible precision: 46 ms, 2.08 s, 10.6 s, 1 min 12 s.
function fmtMs(ms) {
  if (ms == null || !Number.isFinite(ms)) return '–';
  const a = Math.abs(ms), nf = (n, d) => new Intl.NumberFormat(state.lang, { maximumFractionDigits: d }).format(n);
  if (a < 1000) return `${nf(ms, 0)} ms`;
  if (a < 10000) return `${nf(ms / 1000, 2)} s`;
  if (a < 60000) return `${nf(ms / 1000, 1)} s`;
  const total = Math.round(a / 1000);
  return `${Math.floor(total / 60)} min ${total % 60} s`;
}

// Rating of a duration: good / norm(al) / bad, from limits in ms [good below, bad from]. Logon steps use rules of thumb,
// the whole logon uses the thresholds of the traffic light. Unknown steps have no rating.
const STEP_LIMITS = [
  [/^brokering/i, [1000, 3000]], [/^(vmstart|machinestart)/i, [30000, 90000]], [/^hdx/i, [1500, 4000]], [/^authentication/i, [2000, 6000]],
  [/^(gpo|grouppolicy)/i, [5000, 15000]], [/^logonscripts?/i, [5000, 15000]], [/^profileload/i, [5000, 15000]], [/^interactive/i, [8000, 20000]],
];
function stepLimits(name) {
  if (/^(client)?log_?on$/i.test(name) && state.quality) return [state.quality.logonWarnSeconds * 1000, state.quality.logonCritSeconds * 1000];
  return STEP_LIMITS.find(([re]) => re.test(name.replace(/[^A-Za-z]/g, '')))?.[1] ?? null;
}
function rateMs(name, ms) {
  const lim = stepLimits(name);
  return !lim || ms == null ? null : ms >= lim[1] ? 'bad' : ms < lim[0] ? 'good' : 'norm';
}
const RATE_SYMBOL = { good: '✔', norm: '●', bad: '✖' };
const RATE_WORD = { good: 'rateGood', norm: 'rateNorm', bad: 'rateBad' };
const rateEl = (rate, text, cls = '') => rate
  ? el('span', { class: `rt r-${rate} ${cls}`.trim(), title: t(RATE_WORD[rate]) }, el('span', { class: 'dot', 'aria-hidden': 'true', text: RATE_SYMBOL[rate] }), el('span', { text }), el('span', { class: 'sr', text: ` (${t(RATE_WORD[rate])})` }))
  : el('span', { class: cls, text });
const durationOf = (s) => Math.round(((s.endTime ? new Date(s.endTime) : new Date()) - new Date(s.startTime)) / 1000);

// ---------- columns ----------
const LIVE_COLS = [
  { key: 'resource', label: 'colResource', val: (s) => s.resourceName.toLowerCase() },
  { key: 'group', label: 'colGroup', val: (s) => s.deliveryGroup.toLowerCase() },
  { key: 'machine', label: 'colMachine', val: (s) => s.machine.toLowerCase() },
  { key: 'state', label: 'colState', val: (s) => s.state },
  { key: 'started', label: 'colStarted', val: (s) => s.startTime },
  { key: 'duration', label: 'colDuration', val: durationOf },
  { key: 'idle', label: 'colIdle', val: (s) => s.idleSeconds ?? -1 },
  { key: 'client', label: 'colClient', val: (s) => (s.clientName ?? '').toLowerCase() },
  { key: 'quality', label: 'colQuality', val: (s) => worst(s.quality) },
  { key: 'action', label: 'colAction', val: null },
];
const HIST_COLS = [
  { key: 'resource', label: 'colResource', val: (s) => s.resourceName.toLowerCase() },
  { key: 'group', label: 'colGroup', val: (s) => s.deliveryGroup.toLowerCase() },
  { key: 'machine', label: 'colMachine', val: (s) => s.machine.toLowerCase() },
  { key: 'started', label: 'colStarted', val: (s) => s.startTime },
  { key: 'ended', label: 'colEnded', val: (s) => s.endTime },
  { key: 'duration', label: 'colDuration', val: durationOf },
  { key: 'client', label: 'colClient', val: (s) => (s.clientName ?? '').toLowerCase() },
  { key: 'quality', label: 'colQuality', val: (s) => worst(s.quality) },
  { key: 'action', label: 'colAction', val: null, expertOnly: true },
];

// Farm-wide overview for the helpdesk (rows are { session, userName, userSid })
const HD_COLS = [
  { key: 'user', label: 'colUser', val: (h) => h.userName.toLowerCase() },
  { key: 'resource', label: 'colResource', val: (h) => h.session.resourceName.toLowerCase() },
  { key: 'group', label: 'colGroup', val: (h) => h.session.deliveryGroup.toLowerCase() },
  { key: 'machine', label: 'colMachine', val: (h) => h.session.machine.toLowerCase() },
  { key: 'state', label: 'colState', val: (h) => h.session.state },
  { key: 'started', label: 'colStarted', val: (h) => h.session.startTime },
  { key: 'client', label: 'colClient', val: (h) => (h.session.clientName ?? '').toLowerCase() },
  { key: 'action', label: 'colAction', val: null },
];

const RANK = { unknown: 0, good: 1, warning: 2, critical: 3 };
const worst = (q) => Math.max(RANK[q.frontend], RANK[q.backend]);

function el(tag, props = {}, ...kids) {
  const e = document.createElement(tag);
  for (const [k, v] of Object.entries(props)) {
    if (k === 'class') e.className = v; else if (k === 'text') e.textContent = v; else if (k === 'style') e.style.cssText = v; else e.setAttribute(k, v);   // style through the CSSOM: the page's CSP blocks style attributes
  }
  for (const k of kids) if (k) e.append(k);
  return e;
}

function buildHeads() {
  for (const [id, cols, key] of [['live', LIVE_COLS, 'live'], ['hist', HIST_COLS, 'hist'], ['hd-live', HD_COLS, 'hd']]) {
    const tr = el('tr');
    for (const c of cols.filter((c) => !c.expertOnly || state.expert)) {
      const th = el('th', { scope: 'col' });
      const so = state.sort[key];
      th.setAttribute('aria-sort', c.val && so.key === c.key ? (so.dir > 0 ? 'ascending' : 'descending') : 'none');
      if (c.val) {
        const b = el('button', { type: 'button', text: t(c.label) });
        b.addEventListener('click', () => {
          so.dir = so.key === c.key ? -so.dir : 1;
          so.key = c.key;
          buildHeads();
          render();
          renderHd();
        });
        th.append(b);
      } else {
        th.textContent = t(c.label);
      }
      tr.append(th);
    }
    const thead = $(id).tHead;
    thead.replaceChildren(tr);
  }
}

// ---------- rendering ----------
const SYMBOL = { good: '✔', warning: '▲', critical: '✖', unknown: '?' };

function qualityCell(q, live = false, vda = null) {
  const line = (labelKey, health, detail) => el('span', { class: `badge h-${health}`, title: detail },
    el('span', { class: 'dot', 'aria-hidden': 'true', text: SYMBOL[health] }),
    el('span', { text: `${t(labelKey)}: ${t('health' + health[0].toUpperCase() + health.slice(1))}` }));
  // the measured values stand under each light; for a running session a missing one is shown as such
  const value = (label, v, text) => (v != null ? `${t(label)} ${text}` : live ? `${t(label)} –` : null);
  // what the Monitor does not know is taken from the live reading of the VDA and says so
  const fromVda = q.icaRttMs == null ? vda?.rttMs ?? null : null;
  const used = q.bandwidthKbps == null && vda?.outputKbps != null ? `${t('bandwidthUsed')} ${fmtBps(vda.outputKbps * 1000)} (${t('liveTag')})` : null;
  const fe = [fromVda != null ? `${t('rtt')} ${fromVda} ms (${t('liveTag')})` : value('rtt', q.icaRttMs, `${q.icaRttMs} ms`),
    used ?? value('bandwidth', q.bandwidthKbps, `${new Intl.NumberFormat(state.lang, { maximumFractionDigits: 1 }).format((q.bandwidthKbps ?? 0) / 1000)} Mbit/s`)].filter(Boolean).join(' · ');
  const frontend = q.frontend === 'unknown' && fromVda != null ? rttHealth(fromVda) : q.frontend;
  const be = [value('logon', q.logonSeconds, `${q.logonSeconds} s`), value('load', q.loadIndex, `${q.loadIndex}`)].filter(Boolean).join(' · ');
  const hints = [];
  if (frontend === 'warning' || frontend === 'critical') {
    // name the metric that caused the rating, so the hint is specific
    if ((q.icaRttMs ?? fromVda) != null && (q.icaRttMs ?? fromVda) >= (state.limits.rttWarn)) hints.push(t('hintClientRtt'));
    else hints.push(t('hintClientBw'));
  }
  if (live && frontend === 'unknown') hints.push(t('hintClientUnknown'));
  const values = (text) => (text ? el('small', { class: 'qvals', text }) : null);
  if (q.backend === 'warning' || q.backend === 'critical') hints.push(t(q.loadIndex != null && q.loadIndex >= state.limits.loadWarn ? 'hintBackendLoad' : 'hintBackendLogon'));
  const box = el('div', { class: 'q' }, line('qualityClient', frontend, fe), values(fe), line('qualityBackend', q.backend, be), values(be));
  for (const h of hints) box.append(el('small', { class: 'hint', text: h }));
  return box;
}

function cell(label, ...kids) {
  const td = el('td', { 'data-label': label });
  td.append(...kids.filter((k) => k != null));
  return td;
}

function matches(s, f) {
  if (!f) return true;
  return [s.resourceName, s.deliveryGroup, s.machine, s.clientName, s.clientAddress, s.resourceType]
    .some((v) => (v ?? '').toLowerCase().includes(f));
}

function sorted(list, cols, so) {
  const col = cols.find((c) => c.key === so.key && c.val);
  if (!col) return list;
  return [...list].sort((a, b) => {
    const x = col.val(a), y = col.val(b);
    return (x < y ? -1 : x > y ? 1 : 0) * so.dir;
  });
}

// Buttons of a row: log off (live sessions), expert details, and (helpdesk) a message to the session.
function actions(s, logoffBtn, live = false) {
  const box = el('div', { class: 'rowactions' });
  if (logoffBtn) box.append(logoffBtn);
  // in a user's helpdesk view the button is always there (level 3); elsewhere it belongs to the expert view
  if ((state.expert || state.view === 'hduser') && state.processes && s.state !== 'ended' && s.uid && live && (state.view !== 'hduser' || state.caps.deep)) {
    const p = el('button', { type: 'button', text: t('procButton'), 'aria-label': `${t('procButton')}: ${s.resourceName} (${s.machine})` });
    p.addEventListener('click', () => openProcesses(s));
    box.append(p);
  }
  if (state.expert && s.sessionKey) {
    const b = el('button', { type: 'button', text: t('details'), 'aria-label': `${t('details')}: ${s.resourceName} (${s.machine})` });
    b.addEventListener('click', () => openDetails(s));
    box.append(b);
  }
  if (state.view === 'hduser' && live && state.shadow && s.uid) {
    const sh = el('button', { type: 'button', text: t('shadowButton'), 'aria-label': `${t('shadowButton')}: ${s.resourceName} (${s.machine})` });
    sh.addEventListener('click', () => startShadow(s));
    box.append(sh);
  }
  if (state.view === 'hduser' && live && state.caps.act) {
    const m = el('button', { type: 'button', class: 'needs-broker', text: t('hdMessage'), 'aria-label': `${t('hdMessage')}: ${s.resourceName}` });
    m.addEventListener('click', () => openMessage(s));
    box.append(m);
  }
  return box;
}

// The machine without its domain, which only takes up room in the tables; the full name is the tooltip.
const hostName = (m) => el('span', { text: (m ?? '').split('.')[0], ...(m ? { title: m } : {}) });

// Device and address, the Workspace app version when Citrix delivers it, and a hint when the own client is older than the minimum version.
function clientCell(s) {
  const box = el('span', {}, `${s.clientName ?? '–'} `, s.clientAddress ? el('span', { class: s.clientAddress.length < 16 ? 'nobr' : '', text: `(${s.clientAddress})` }) : '');
  if (s.clientVersion) box.append(el('small', { class: 'block', text: t('clientVersion', { v: s.clientVersion, p: s.clientPlatform ? ` · ${s.clientPlatform}` : '' }) }));
  if (s.clientOutdated) box.append(el('small', { class: 'block state-disconnected', text: `⚠ ${t(state.view === 'mine' ? 'clientOutdated' : 'clientOutdatedHd')}` }));
  return box;
}

function resCell(s) {
  const td = el('td', { 'data-label': t('colResource'), class: 'res' });
  td.append(el('strong', { text: s.resourceName }),
    el('small', { text: t(s.resourceType === 'Desktop' ? 'typeDesktop' : 'typeApp') }));
  return td;
}

// "No sessions" and "no hits for the filter" are different things: say which, and offer to reset the filter.
function emptyNote(p, shown, total, filter, reset, emptyKey = 'noLive') {
  p.hidden = shown > 0;
  if (shown > 0) return;
  if (filter && total > 0) {
    const b = el('button', { type: 'button', text: t('filterReset') });
    b.addEventListener('click', reset);
    p.replaceChildren(`${t('noMatch')} `, b);
  } else p.textContent = t(emptyKey);
}

// The own sessions as cards: is it running, is there a problem, what can I do. The technical columns are behind "Details".
function liveCards(live) {
  const problem = live.some((s) => [s.quality.frontend, s.quality.backend].some((h) => h === 'warning' || h === 'critical'));
  const active = live.filter((s) => s.state === 'active').length;
  const summary = el('p', { class: `cardsummary ${problem ? 'attention' : 'fine'}` },
    el('strong', { text: `${problem ? '▲' : '✔'} ${t(problem ? 'cardsAttention' : 'cardsAllGood')}` }),
    ` ${t('cardsCount', { n: live.length, a: active, d: live.length - active })}`);
  return [summary, ...live.map((s) => {
    const logoff = el('button', { type: 'button', class: 'danger-outline', text: t('logoff'), 'aria-label': `${t('logoff')}: ${s.resourceName} (${s.machine})` });
    logoff.addEventListener('click', () => logoffSelected(s, t('confirmOne', { name: s.resourceName, machine: s.machine })));
    const row = (k, v) => v == null || v === '' ? '' : el('div', {}, el('dt', { text: t(k) }), el('dd', { text: v }));
    return el('article', { class: 'card' },
      el('div', { class: 'card-head' },
        el('h3', { text: s.resourceName }), el('small', { class: 'muted', text: t(s.resourceType === 'Desktop' ? 'typeDesktop' : 'typeApp') }),
        el('span', { class: `state-${s.state}`, text: ` ${t(s.state === 'active' ? 'stateActive' : 'stateDisconnected')}` })),
      qualityCell(s.quality, true, vdaSample(s)),
      el('div', { class: 'rowactions' }, logoff),
      keepOpen(el('details', {}, el('summary', { text: t('details') }),
        el('dl', { class: 'facts' }, row('colGroup', s.deliveryGroup), row('colMachine', s.machine), row('colStarted', fmtDate(s.startTime)),
          row('colDuration', fmtDur(durationOf(s))), row('colIdle', s.idleSeconds == null ? '' : fmtDur(s.idleSeconds)),
          row('colClient', [s.clientName, s.clientAddress && `(${s.clientAddress})`].filter(Boolean).join(' ')))), `card:${s.uid}`));
  })];
}

// The page rebuilds its parts at every refresh. What somebody has opened stays open: the choice is kept here under a name and given to the new element.
const opened = new Map();
function keepOpen(details, key, open = false) {
  details.open = opened.get(key) ?? open;
  // only a real click counts as a choice (the event also fires when the page sets the state itself)
  details.querySelector('summary')?.addEventListener('click', () => opened.set(key, !details.open));
  return details;
}

function render() { keepFocus(renderTables); }
function renderTables() {
  // headings that depend on the view (setLang resets the data-i18n texts, so set them on every render)
  if (state.view === 'hduser' && state.target) {
    $('live-h').textContent = t('hdSessionsOf', { name: state.target.name });
    $('target-name').textContent = t('hdSessionsOf', { name: state.target.name });
  } else {
    $('live-h').textContent = t('liveTitle');
  }
  if (!state.data) return;
  const f = state.filter.trim().toLowerCase();
  const live = sorted(state.data.live.filter((s) => matches(s, f)), LIVE_COLS, state.sort.live);
  const hist = sorted(state.data.history.filter((s) => matches(s, f)), HIST_COLS, state.sort.hist);

  const lb = $('live').tBodies[0];
  lb.replaceChildren(...live.map((s) => {
    const canAct = state.view !== 'hduser' || state.caps.act;
    const btn = canAct ? el('button', { type: 'button', class: 'danger-outline', text: t('logoff'),
      'aria-label': `${t('logoff')}: ${s.resourceName} (${s.machine})` }) : null;
    btn?.addEventListener('click', () => logoffSelected(s, t('confirmOne', { name: s.resourceName, machine: s.machine })));
    return el('tr', {},
      resCell(s),
      cell(t('colGroup'), s.deliveryGroup),
      cell(t('colMachine'), hostName(s.machine)),
      cell(t('colState'), el('span', { class: `state-${s.state}`, text: t(s.state === 'active' ? 'stateActive' : 'stateDisconnected') })),
      cell(t('colStarted'), fmtDate(s.startTime)),
      cell(t('colDuration'), fmtDur(durationOf(s))),
      cell(t('colIdle'), fmtDur(s.idleSeconds)),
      cell(t('colClient'), clientCell(s)),
      cell(t('colQuality'), qualityCell(s.quality, true, vdaSample(s))),
      cell(t('colAction'), actions(s, btn, true)));
  }));
  emptyNote($('live-empty'), live.length, state.data.live.length, f, () => { state.filter = ''; $('filter').value = ''; render(); });
  const asCards = state.view === 'mine' && !state.expert;
  $('live').hidden = live.length === 0;
  $('live-wrap').hidden = asCards || live.length === 0;
  $('cards').hidden = !asCards || live.length === 0;
  if (asCards) $('cards').replaceChildren(...liveCards(live));

  const hb = $('hist').tBodies[0];
  hb.replaceChildren(...hist.map((s) => el('tr', {},
    resCell(s),
    cell(t('colGroup'), s.deliveryGroup),
    cell(t('colMachine'), hostName(s.machine)),
    cell(t('colStarted'), fmtDate(s.startTime)),
    cell(t('colEnded'), fmtDate(s.endTime)),
    cell(t('colDuration'), fmtDur(durationOf(s))),
    cell(t('colClient'), clientCell(s)),
    cell(t('colQuality'), qualityCell(s.quality)),
    ...(state.expert ? [cell(t('colAction'), actions(s))] : []))));
  emptyNote($('hist-empty'), hist.length, state.data.history.length, f, () => { state.filter = ''; $('filter').value = ''; render(); }, 'noHistory');
  $('hist').hidden = hist.length === 0;

  const all = state.data.live;
  const mayAct = state.view !== 'hduser' || state.caps.act;
  $('logoff-disc').hidden = !mayAct || !all.some((s) => s.state === 'disconnected');
  $('logoff-all').hidden = !mayAct || all.length === 0;
  $('updated').textContent = t('lastUpdated', { time: new Intl.DateTimeFormat(state.lang, { timeStyle: 'medium' }).format(new Date(state.data.generatedAt)) });
  $('export').href = `api/sessions.csv?range=${encodeURIComponent(state.range)}`;
  $('export').hidden = state.view !== 'mine';
  $('report-open').hidden = !(state.reports && state.view === 'mine');
  renderOverlap();
  loadUserSummary();
  loadUserPlaces().catch(() => {});
}

// ---------- parallel sessions ----------
const fmtMin = (seconds) => { if (seconds < 60) return t('ovSec', { n: Math.max(1, Math.round(seconds)) }); const m = Math.max(1, Math.round(seconds / 60)); return m < 60 ? t('ovMin', { n: m }) : t('ovHourMin', { h: Math.floor(m / 60), m: m % 60 }); };
const ovTime = (iso) => new Intl.DateTimeFormat(state.lang, { dateStyle: 'short', timeStyle: 'short' }).format(new Date(iso));

// One time axis per group of overlapping sessions, one row per session; the shaded times are those with at least two sessions.
function ovTimeline(g) {
  const now = new Date(state.data.generatedAt).getTime();
  const ms = (x) => new Date(x).getTime(), end = (s) => (s.end ? ms(s.end) : now);
  const lo = Math.min(...g.sessions.map((s) => ms(s.start))), hi = Math.max(...g.sessions.map(end)), span = Math.max(1, hi - lo);
  // Very short stretches get a minimum width around their middle, so a few seconds stay visible without moving to the side.
  const pos = (from, to, min) => {
    const width = Math.max(min, ((to - from) / span) * 100);
    const left = Math.min(100 - width, Math.max(0, (((from + to) / 2 - lo) / span) * 100 - width / 2));
    return `left:${left.toFixed(2)}%;width:${width.toFixed(2)}%`;
  };
  const row = (s) => el('li', { class: 'ovrow' },
    el('div', { class: 'ovwho' }, el('strong', { text: s.machine }),
      el('span', { class: 'muted', text: [s.group, s.client ? t('ovClient', { name: s.client }) : null].filter(Boolean).join(' · ') }),
      el('span', { class: 'muted', text: `${ovTime(s.start)} – ${s.end ? ovTime(s.end) : t('ovNow')} (${t(`ovState_${s.state}`)})` })),
    el('div', { class: 'ovtrack', 'aria-hidden': 'true' },
      ...g.shared.map((x) => el('i', { class: 'ovband', style: pos(ms(x.from), ms(x.to), 0.6) })),
      el('i', { class: 'ovbar', style: pos(ms(s.start), end(s), 0.6) })));
  return el('div', { class: 'ovline' },
    el('ul', { class: 'ovrows' }, ...g.sessions.map(row)),
    el('div', { class: 'ovaxis muted' }, el('span', { text: ovTime(lo) }), el('span', { text: g.ongoing ? t('ovNow') : ovTime(hi) })));
}

function renderOverlap() {
  const box = $('overlap'), ov = state.data?.overlap;
  if (!ov?.groups?.length) { box.hidden = true; box.replaceChildren(); return; }
  const hd = state.view === 'hduser';
  const last = ov.groups[0];
  const args = { count: ov.groupCount, days: ov.days, last: ovTime(last.from), peak: last.peak, duration: fmtMin(last.seconds), longest: fmtMin(Math.max(...ov.groups.map((g) => g.seconds))) };
  const head = el('h2', { id: 'overlap-h', text: t(ov.sameGroup ? (hd ? 'ovTitleSameHd' : 'ovTitleSame') : 'ovTitleOther') });
  const lead = el('p', { text: t(hd ? 'ovBodyHd' : 'ovBodyUser', args) + (ov.ongoing ? ` ${t('ovOngoing')}` : '') });
  const why = el('p', { class: 'ovwhy', hidden: true, text: t('ovWhyText') });
  const detail = el('div', { class: 'ovdetail', hidden: true },
    el('p', { class: 'ovlegend' }, el('i', { class: 'ovkey band' }), el('span', { text: t('ovShared') })),
    ...ov.groups.map((g) => el('div', { class: 'ovitem' },
      el('h3', { text: `${t('ovGroupHead', { from: ovTime(g.from), to: g.ongoing ? t('ovNow') : ovTime(g.to), peak: g.peak, duration: fmtMin(g.seconds) })}${g.ongoing ? ` · ${t('ovOngoingShort')}` : ''}` }),
      ovTimeline(g))),
    ov.groupCount > ov.groups.length ? el('p', { class: 'muted', text: t('ovMore', { n: ov.groups.length, total: ov.groupCount }) }) : null);
  const who = hd ? state.target?.sid : 'mine';
  const toggle = (label, target, part) => {
    const key = `ov:${who}:${part}`, b = el('button', { type: 'button', text: label });
    const show = (open) => { target.hidden = !open; b.setAttribute('aria-expanded', String(open)); };
    b.addEventListener('click', () => { opened.set(key, target.hidden); show(target.hidden); });
    show(opened.get(key) ?? false);
    return b;
  };
  const hadFocus = [...box.querySelectorAll('button')].indexOf(document.activeElement);
  box.className = `overlap ${ov.sameGroup ? 'warn' : 'note'}`;
  box.replaceChildren(el('div', { class: 'ovicon', 'aria-hidden': 'true', text: ov.sameGroup ? '▲' : 'ℹ' }),
    el('div', { class: 'ovbody' }, head, lead, el('div', { class: 'ovactions' }, toggle(t('ovDetails'), detail, 'detail'), toggle(t('ovWhy'), why, 'why')), why, detail));
  box.hidden = false;
  if (hadFocus >= 0) box.querySelectorAll('button')[hadFocus]?.focus();
}

function renderOverlapList(more) {
  const rows = more.overlaps ?? [], table = $('ins-ov');
  table.tHead.replaceChildren(el('tr', {}, ...['insUser', 'colGroup', 'ovCount', 'ovLongest', 'ovLast', 'colAction'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  table.tBodies[0].replaceChildren(...rows.map((r) => {
    const b = el('button', { type: 'button', text: t('insOpenUser'), 'aria-label': `${t('insOpenUser')}: ${r.name}` });
    b.hidden = !r.sid;
    b.addEventListener('click', () => openUser(r.sid, r.name));
    return el('tr', {}, cell(t('insUser'), r.name), cell(t('colGroup'), r.group), cell(t('ovCount'), el('span', { class: r.ongoing ? 'state-disconnected' : '', text: `${r.count}${r.ongoing ? ` (${t('ovOngoingShort')})` : ''}` })),
      cell(t('ovLongest'), fmtMin(r.longestSeconds)), cell(t('ovLast'), ovTime(r.last)), cell(t('colAction'), b));
  }));
  table.hidden = rows.length === 0;
  $('ins-ov-none').hidden = rows.length > 0;
}

// ---------- helpdesk ----------
// Which view is visible. The server enforces who may use the helpdesk; this only shows or hides.
function showView(view) {
  state.view = view;
  state.data = null;
  const hdList = view === 'hdlist';
  $('hd').hidden = !hdList;
  $('sys').hidden = view !== 'sys';
  $('audit').hidden = view !== 'audit';
  $('env').hidden = view !== 'env';
  $('insights').hidden = view !== 'insights';
  $('map').hidden = view !== 'map';
  $('panel').hidden = hdList || view === 'sys' || view === 'audit' || view === 'env' || view === 'insights' || view === 'map';
  $('target').hidden = view !== 'hduser';
  syncTabs();
  $('tab-mine').setAttribute('aria-pressed', String(view === 'mine'));
  $('tab-hd').setAttribute('aria-pressed', String(view === 'hdlist' || view === 'hduser'));
  $('tab-sys').setAttribute('aria-pressed', String(view === 'sys'));
  $('tab-audit').setAttribute('aria-pressed', String(view === 'audit'));
  $('tab-env').setAttribute('aria-pressed', String(view === 'env'));
  $('tab-insights').setAttribute('aria-pressed', String(view === 'insights'));
  $('tab-map').setAttribute('aria-pressed', String(view === 'map'));
  setStatus('');
  render();
  load();
}

// Tabs follow the roles of the caller (the server enforces them too).
function syncTabs() {
  $('tab-hd').hidden = !state.helpdesk;
  $('tab-sys').hidden = !state.caps.admin;
  $('tab-audit').hidden = !state.caps.audit;
  $('tab-env').hidden = !state.caps.admin;
  $('tab-insights').hidden = !state.helpdesk;
  $('tab-map').hidden = !state.helpdesk;
  $('tabs').hidden = !(state.helpdesk || state.caps.admin || state.caps.audit);
}

// Ticket number or reason for helpdesk actions. Required when the server says so; the content is not checked.
function needReason(out) {
  const v = $('reason').value.trim();
  if (state.reasonRequired && !v) {
    (out ?? { set textContent(m) { setStatus(m, true); } }).textContent = t('hdReasonRequired');
    return null;
  }
  return v;
}

function openUser(sid, name) {
  state.target = { sid, name };
  const label = document.querySelector('#target label span');
  label.setAttribute('data-i18n', state.reasonRequired ? 'hdReason' : 'hdReasonOptional');
  label.textContent = t(state.reasonRequired ? 'hdReason' : 'hdReasonOptional');
  $('reason').value = '';
  showView('hduser');
}

function renderHd() { keepFocus(renderHdTable); }
function renderHdTable() {
  const d = state.hdLive;
  if (!d) return;
  const f = state.hdFilter.trim().toLowerCase();
  const rows = sorted(d.sessions.filter((h) => !f || [h.userName, h.session.resourceName, h.session.deliveryGroup, h.session.machine, h.session.clientName]
    .some((v) => (v ?? '').toLowerCase().includes(f))), HD_COLS, state.sort.hd);
  $('hd-live').tBodies[0].replaceChildren(...rows.map((h) => {
    const s = h.session;
    const open = el('button', { type: 'button', text: t('hdOpen'), 'aria-label': `${t('hdOpen')}: ${h.userName}` });
    open.addEventListener('click', () => openUser(h.userSid, h.userName));
    // level 3: straight to the processes of this session (opens the user's view first, where the reason is entered)
    const procs = state.processes && state.caps.deep && s.uid
      ? el('button', { type: 'button', text: t('procButton'), 'aria-label': `${t('procButton')}: ${s.resourceName} (${s.machine}) ${h.userName}` }) : null;
    procs?.addEventListener('click', () => { state.afterOpen = s.uid; openUser(h.userSid, h.userName); });
    return el('tr', {},
      cell(t('colUser'), h.userName),
      resCell(s),
      cell(t('colGroup'), s.deliveryGroup),
      cell(t('colMachine'), hostName(s.machine)),
      cell(t('colState'), el('span', { class: `state-${s.state}`, text: t(s.state === 'active' ? 'stateActive' : 'stateDisconnected') })),
      cell(t('colStarted'), fmtDate(s.startTime)),
      cell(t('colClient'), clientCell(s)),
      cell(t('colAction'), el('div', { class: 'rowactions' }, open, procs)));
  }));
  $('hd-live').hidden = rows.length === 0;
  emptyNote($('hd-live-empty'), rows.length, d.sessions.length, f, () => { state.hdFilter = ''; $('hd-filter').value = ''; renderHd(); });
  $('hd-trunc').hidden = !d.truncated;
}

async function loadHdList() {
  const r = await fetch('api/helpdesk/live', { credentials: 'same-origin' });
  if (r.status === 403) { state.helpdesk = false; showView('mine'); return; }
  if (r.status === 503) { setStatus(t('unavailable'), true); return; }
  if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
  if (!r.ok) throw new Error(String(r.status));
  state.hdLive = await r.json();
  loaded();
  renderHd();
  loadReports().catch(() => setStatus(t('error'), true));
  $('updated').textContent = t('lastUpdated', { time: new Intl.DateTimeFormat(state.lang, { timeStyle: 'medium' }).format(new Date()) });
}

async function searchUsers(q) {
  const list = $('hd-users'), seq = state.searchSeq = (state.searchSeq ?? 0) + 1;
  list.replaceChildren();
  $('hd-nousers').hidden = true;
  try {
    const r = await fetch(`api/helpdesk/users?q=${encodeURIComponent(q)}`, { credentials: 'same-origin' });
    if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
    if (r.status === 503) { setStatus(t('unavailable'), true); return; }
    if (!r.ok) throw new Error(String(r.status));
    const users = await r.json();
    if (seq !== state.searchSeq) return;   // a later search was faster
    list.replaceChildren(...users.map((u) => {
      const b = el('button', { type: 'button', text: u.name });
      if (u.hasLiveSession) b.append(el('small', { text: t('hdLiveBadge') }));
      b.addEventListener('click', () => openUser(u.sid, u.name));
      return el('li', {}, b);
    }));
    $('hd-nousers').hidden = users.length > 0;
    setStatus('');
  } catch {
    setStatus(t('error'), true);
  }
}

async function logoffHd(scope, uids, question) {
  if (needReason() === null) { $('reason').focus(); return; }
  if (!(await confirmDialog(question))) return;
  setStatus(t('loggingOff'));
  try {
    const r = await fetch('api/helpdesk/logoff', {
      method: 'POST', credentials: 'same-origin',
      headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' },
      body: JSON.stringify({ sid: state.target.sid, scope, uids, reason: $('reason').value }),
    });
    if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
    if (!r.ok) throw new Error(String(r.status));
    const res = await r.json();
    followUp();
    setStatus(res.rejected.length ? t('partial', { n: res.loggedOff.length, m: res.rejected.length }) : t('done', { n: res.loggedOff.length }));
  } catch {
    state.csrf = null;
    setStatus(t('error'), true);
  }
  await load();
}

const logoffSelected = (s, question) => state.view === 'hduser'
  ? logoffHd('selected', [s.uid], question)
  : logoff(`api/sessions/${encodeURIComponent(s.uid)}/logoff`, question);

// ---------- status page (helpdesk) ----------
const CHECK_LABEL = { version: 'stVersion', provider: 'stProvider', identity: 'stIdentity', uptime: 'stUptime', audit: 'stAudit', config: 'stConfig',
  helpdesk: 'stHelpdesk', 'processes-role': 'stProcessesRole', broker: 'stBroker', monitor: 'stMonitor', 'monitor-https': 'stMonitorHttps',
  controllers: 'stControllers', controller: 'stController', 'monitor-data': 'stMonitorData', notify: 'stNotify', geoip: 'geoTools', retention: 'stRetention', sink: 'stSink', instances: 'stInstances', instance: 'stInstance', https: 'stWebHttps', 'windows-auth': 'stWindowsAuth', 'admin-role': 'stAdminRole', production: 'stProduction', 'config-editor': 'cfgOpen' };

async function loadSys() {
  const r = await fetch('api/helpdesk/status', { credentials: 'same-origin' });
  if (r.status === 403) { state.helpdesk = false; showView('mine'); return; }
  if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
  if (!r.ok) throw new Error(String(r.status));
  const checks = await r.json();
  initAdminTools(checks);
  if ($('cfg').open) refreshGeoStatus();
  loaded();
  const tr = el('tr', {}, el('th', { scope: 'col', text: t('colCheck') }), el('th', { scope: 'col', text: t('colResult') }), el('th', { scope: 'col', text: '' }));
  $('sys-table').tHead.replaceChildren(tr);
  $('sys-table').tBodies[0].replaceChildren(...checks.map((c) => {
    const health = c.ok === true ? 'good' : c.ok === false ? 'critical' : 'warning';
    const word = c.ok === true ? 'statusOk' : c.ok === false ? 'statusFail' : 'statusWarn';
    return el('tr', {},
      cell(t('colCheck'), t(CHECK_LABEL[c.id] ?? c.id) + (c.label ? `: ${c.label}` : '')),
      cell(t('colResult'), el('span', { class: `badge h-${health}` },
        el('span', { class: 'dot', 'aria-hidden': 'true', text: SYMBOL[health] }), el('span', { text: t(word) }))),
      cell('', c.detail));
  }));
}


// ---------- effective configuration (admin, read only) ----------
async function loadCfg() {
  if (state.cfg) { renderCfg(); return; }
  const r = await fetch('api/helpdesk/config', { credentials: 'same-origin' });
  if (!r.ok) { setStatus(t(r.status === 429 ? 'rateLimited' : 'error'), true); return; }
  state.cfg = await r.json();
  initOfflineTools();
  await setupEditor();
  renderCfg();
}

const cfgSourceName = (src) => src === 'default' ? t('cfgDefault') : src === 'EnvironmentVariables' ? t('cfgEnv') : src;

function renderCfg() {
  // the source list: every file the values come from, kept apart (sss.config.json, sss.local.json, appsettings.json = shipped defaults ...)
  const sel = $('cfg-source'), keep = sel.value;
  const sources = [...new Set((state.cfg ?? []).map((c) => c.source))];
  sel.replaceChildren(el('option', { value: '', text: t('cfgSourceAll') }), ...sources.map((s) => el('option', { value: s, text: cfgSourceName(s) })));
  sel.value = sources.includes(keep) ? keep : '';
  const f = $('cfg-filter').value.trim().toLowerCase(), onlyChanged = $('cfg-changed').checked && !sel.value;
  const rows = (state.cfg ?? []).filter((c) => (!sel.value || c.source === sel.value) && (!onlyChanged || c.explicit) && (!f || `${c.path} ${c.value} ${c.source}`.toLowerCase().includes(f)));
  $('cfg-table').tHead.replaceChildren(el('tr', {}, ...['colSetting', 'colValue', 'colSource'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('cfg-table').tBodies[0].replaceChildren(...rows.map((c) => el('tr', {},
    cell(t('colSetting'), c.path), cell(t('colValue'), c.value),
    cell(t('colSource'), cfgSourceName(c.source)))));
  for (const td of $('cfg-table').querySelectorAll('td')) td.classList.add('wrap');
  $('cfg-table').hidden = rows.length === 0;
  $('cfg-none').hidden = rows.length > 0;
}

// ---------- environment (admin): client versions and locations ----------
// A horizontal bar for one row; the width is the share of the largest value.
function shareBar(value, max, bad = false) {
  const W = 120, svg = svgEl('svg', { viewBox: `0 0 ${W} 12`, preserveAspectRatio: 'xMinYMid meet', width: String(W), height: '12', 'aria-hidden': 'true' });
  svg.append(svgEl('rect', { class: bad ? 'bar barbad' : 'bar', x: '0', y: '1', width: String(Math.max(2, W * value / Math.max(1, max))), height: '10', rx: '2' }));
  return svg;
}

async function loadEnv() {
  const r = await fetch(freshly('api/helpdesk/environment'), { credentials: 'same-origin' });
  if (r.status === 403) { state.caps.admin = false; syncTabs(); showView('mine'); return; }
  if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
  if (r.status === 503) { setStatus(t('unavailable'), true); return; }
  if (!r.ok) throw new Error(String(r.status));
  renderEnv(await r.json());
  loaded();
}

// ---------- small charts for the Environment tab ----------
const CAT = ['cat0', 'cat1', 'cat2', 'cat3', 'cat4', 'cat5'];
function envLegend(parts) {
  return el('ul', { class: 'legend envlegend' }, ...parts.map((p) => el('li', {}, el('span', { class: `swatch ${p.cls}`, 'aria-hidden': 'true' }), `${p.label}: `, el('strong', { text: String(p.value) }))));
}
function donutChart(title, parts) {
  parts = parts.filter((p) => p.value > 0);
  const total = parts.reduce((a, p) => a + p.value, 0);
  if (!total) return null;
  const R = 52, r = 32, svg = svgEl('svg', { viewBox: '0 0 120 120', width: '120', height: '120', role: 'img', 'aria-label': title });
  let a0 = -Math.PI / 2;
  for (const p of parts) {
    const a1 = a0 + (p.value / total) * Math.PI * 2 - (parts.length > 1 ? 0.012 : 0), big = a1 - a0 > Math.PI ? 1 : 0;
    const pt = (rad, a) => `${60 + rad * Math.cos(a)} ${60 + rad * Math.sin(a)}`;
    const path = svgEl('path', { class: `slice ${p.cls}`, d: parts.length === 1
      ? `M60 ${60 - R} A${R} ${R} 0 1 1 59.9 ${60 - R} L59.9 ${60 - r} A${r} ${r} 0 1 0 60 ${60 - r} Z`
      : `M${pt(R, a0)} A${R} ${R} 0 ${big} 1 ${pt(R, a1)} L${pt(r, a1)} A${r} ${r} 0 ${big} 0 ${pt(r, a0)} Z` });
    const tip = svgEl('title'); tip.textContent = `${p.label}: ${p.value} (${Math.round(p.value / total * 100)} %)`; path.append(tip);
    svg.append(path);
    a0 += (p.value / total) * Math.PI * 2;
  }
  const c = svgEl('text', { x: '60', y: '65', 'text-anchor': 'middle', class: 'donut-total' }); c.textContent = String(total); svg.append(c);
  return el('figure', { class: 'envchart' }, el('h3', { text: title }), el('div', { class: 'donutrow' }, svg, envLegend(parts)));
}
function stackBar(title, parts) {
  parts = parts.filter((p) => p.value > 0);
  const total = parts.reduce((a, p) => a + p.value, 0);
  if (!total) return null;
  const W = 300, svg = svgEl('svg', { viewBox: `0 0 ${W} 26`, preserveAspectRatio: 'none', class: 'stack', role: 'img', 'aria-label': title });
  let x = 0;
  for (const p of parts) {
    const w = (p.value / total) * W, rect = svgEl('rect', { class: `slice ${p.cls}`, x, y: 2, width: Math.max(1, w - 1), height: 22 });
    const tip = svgEl('title'); tip.textContent = `${p.label}: ${p.value}`; rect.append(tip); svg.append(rect); x += w;
  }
  return el('figure', { class: 'envchart' }, el('h3', { text: title }), svg, envLegend(parts));
}
function barChart(title, rows) {
  if (!rows.length) return null;
  const max = Math.max(1, ...rows.map((r) => r.value)), L = 150, W = 420, rowH = 22;
  const svg = svgEl('svg', { viewBox: `0 0 ${W} ${rows.length * rowH + 4}`, class: 'hbars', role: 'img', 'aria-label': title });
  rows.forEach((r, i) => {
    const y = 2 + i * rowH;
    const name = svgEl('text', { x: L - 6, y: y + 14, 'text-anchor': 'end' }); name.textContent = r.label.length > 22 ? `${r.label.slice(0, 21)}…` : r.label;
    const track = svgEl('rect', { class: 'track', x: L, y: y + 2, width: W - L - 40, height: rowH - 8, rx: (rowH - 8) / 2 });
    const bar = svgEl('rect', { class: 'slice cat0', x: L, y: y + 2, width: Math.max(4, (r.value / max) * (W - L - 40)), height: rowH - 8, rx: (rowH - 8) / 2, 'fill-opacity': String(1 - 0.6 * (i / Math.max(1, rows.length - 1))) });
    const val = svgEl('text', { x: L + Math.max(2, (r.value / max) * (W - L - 40)) + 5, y: y + 14 }); val.textContent = String(r.value);
    const tip = svgEl('title'); tip.textContent = `${r.label}: ${r.value}`; bar.append(tip);
    svg.append(name, track, bar, val);
  });
  return el('figure', { class: 'envchart wide' }, el('h3', { text: title }), svg);
}
function renderEnvCharts(d) {
  const top = (list, n, other) => {
    const s = [...list].sort((a, b) => b.value - a.value), head = s.slice(0, n), rest = s.slice(n).reduce((a, x) => a + x.value, 0);
    return (rest ? [...head, { label: other, value: rest }] : head).map((p, i) => ({ ...p, cls: CAT[i % CAT.length] }));
  };
  const byPlatform = new Map();
  for (const v of d.versions) byPlatform.set(v.platform === '?' ? t('envUnknown') : v.platform, (byPlatform.get(v.platform === '?' ? t('envUnknown') : v.platform) ?? 0) + v.sessions);
  const loc = (d.citrixLocations ?? []).map((l) => ({ label: [l.city, l.country].filter(Boolean).join(', ') || t('envNoCitrixLocation'), value: l.sessions }));
  const ml = d.machineList ?? [];
  const reg = ml.filter((m) => m.registration === 1 && !m.maintenance).length, maint = ml.filter((m) => m.maintenance).length, notReg = ml.filter((m) => m.registration !== 1 && !m.maintenance).length;
  const apps = (d.apps ?? []).slice(0, 8).map((a) => ({ label: a.name, value: a.launches }));
  const charts = [
    donutChart(t('envChartPlatform'), top([...byPlatform].map(([label, value]) => ({ label, value })), 5, t('envOther'))),
    donutChart(t('envChartLocation'), top(loc, 5, t('envOther'))),
    stackBar(t('envChartMachines'), [{ label: t('regRegistered'), value: reg, cls: 'cat1' }, { label: t('colMaintenance'), value: maint, cls: 'cat3' }, { label: t('envNotRegistered'), value: notReg, cls: 'cat4' }]),
    donutChart(t('envChartVersions'), top(d.versions.filter((v) => v.sessions > 0).map((v) => ({ label: `${v.version || t('envUnknown')} - ${v.platform === '?' ? t('envUnknown') : v.platform}`, value: v.sessions })), 6, t('envOther'))),
    stackBar(t('envChartPath'), (d.paths ?? []).map((p, i) => ({ label: p.kind === 'gateway' ? `${t('envPathGateway')} ${p.name.split('.')[0]}` : p.kind === 'direct' ? t('envPathDirect') : t('envUnknown'), value: p.sessions, cls: p.kind === 'direct' ? 'cat1' : p.kind === 'unknown' ? 'cat5' : ['cat0', 'cat2', 'cat3', 'cat4'][i % 4] }))),
    barChart(t('envChartApps'), apps),
    barChart(t('envChartPeak'), [...(d.apps ?? [])].sort((a, b) => b.peakConcurrent - a.peakConcurrent).slice(0, 8).map((a) => ({ label: a.name, value: a.peakConcurrent })).filter((a) => a.value > 0)),
  ].filter(Boolean);
  charts.find((c) => c.querySelector('h3')?.textContent === t('envChartPath'))?.classList.add('fullrow');
  if ((d.trend ?? []).length) charts.splice(charts.findIndex((c) => c.querySelector('h3')?.textContent === t('envChartPath')) + 1, 0, pathTrendChart(d.trend));
  $('env-charts').replaceChildren(...charts);
}

function renderEnv(d) {
  renderEnvCharts(d);
  const tile = (n, label, bad = false) => el('div', {}, el('h3', { text: label }), el('p', { class: bad && n > 0 ? 'state-disconnected' : '', text: String(n) }));
  $('env-tiles').replaceChildren(tile(d.sessions, t('envSessions')), tile(d.devices, t('envDevices')), tile(d.users, t('envUsers')), tile(d.outdated, t('envOutdated'), true));

  const vNote = $('env-versions-note');
  vNote.hidden = false;
  vNote.textContent = !d.versionAvailable ? t('envNoVersionField') : d.withoutVersion > 0 ? t('envNoVersion', { n: d.withoutVersion }) : t('envAsOf', { time: fmtDate(d.at) });
  const maxV = Math.max(1, ...d.versions.map((v) => v.devices));
  $('env-versions').tHead.replaceChildren(el('tr', {}, ...['colVersion', 'colPlatform', 'colDevices', 'colSessions', 'colShare'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('env-versions').tBodies[0].replaceChildren(...d.versions.map((v) => el('tr', {},
    cell(t('colVersion'), el('span', {}, v.version || t('envUnknown'), v.outdated ? el('span', { class: 'state-disconnected', text: ` ✖ ${t('envOutdatedMark')}` }) : '')),
    cell(t('colPlatform'), v.platform), cell(t('colDevices'), String(v.devices)), cell(t('colSessions'), String(v.sessions)),
    cell(t('colShare'), shareBar(v.devices, maxV, v.outdated)))));
  $('env-versions').hidden = d.versions.length === 0;

  const lNote = $('env-locations-note');
  lNote.hidden = d.locationsConfigured;
  lNote.textContent = t('envNoLocations');
  const maxL = Math.max(1, ...d.locations.map((l) => l.sessions));
  $('env-locations').tHead.replaceChildren(el('tr', {}, ...['colLocation', 'colSessions', 'colDevices', 'colUsers', 'colShare'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('env-locations').tBodies[0].replaceChildren(...d.locations.map((l) => el('tr', {},
    cell(t('colLocation'), l.name || t('envUnassigned')), cell(t('colSessions'), String(l.sessions)), cell(t('colDevices'), String(l.devices)),
    cell(t('colUsers'), String(l.users)), cell(t('colShare'), shareBar(l.sessions, maxL)))));
  $('env-locations').hidden = d.locations.length === 0;

  const cl = d.citrixLocations ?? [], maxC = Math.max(1, ...cl.map((l) => l.sessions));
  $('env-citrix-h').hidden = cl.length === 0;
  $('env-citrix').hidden = cl.length === 0;
  $('env-citrix').tHead.replaceChildren(el('tr', {}, ...['colCountry', 'colCity', 'colSessions', 'colDevices', 'colUsers', 'colShare'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('env-citrix').tBodies[0].replaceChildren(...cl.map((l) => el('tr', {},
    cell(t('colCountry'), l.country || (l.city ? t('envUnknown') : t('envNoCitrixLocation'))), cell(t('colCity'), l.city || (l.country ? t('envUnknown') : '')), cell(t('colSessions'), String(l.sessions)),
    cell(t('colDevices'), String(l.devices)), cell(t('colUsers'), String(l.users)), cell(t('colShare'), shareBar(l.sessions, maxC)))));

  const ms = d.machines ?? [], maxM = Math.max(1, ...ms.map((m) => m.machines));
  $('env-machines-h').hidden = ms.length === 0;
  $('env-machines').hidden = ms.length === 0;
  $('env-machines').tHead.replaceChildren(el('tr', {}, ...['colAgent', 'colOs', 'colMachines', 'colMaintenance', 'colUnregistered', 'colShare'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('env-machines').tBodies[0].replaceChildren(...ms.map((m) => el('tr', {},
    cell(t('colAgent'), m.agentVersion || t('envNoAgent')), cell(t('colOs'), m.agentVersion ? m.os : t('envNoAgentGroup', { g: m.deliveryGroup || '–' })), cell(t('colMachines'), `${m.machines}${m.poweredOff ? ` (${t('envOffCount', { n: m.poweredOff })})` : ''}`), cell(t('colMaintenance'), String(m.inMaintenance)),
    cell(t('colUnregistered'), el('span', { class: m.unregistered > 0 ? 'state-disconnected' : '', text: String(m.unregistered) })), cell(t('colShare'), shareBar(m.machines, maxM)))));

  const ml = [...(d.machineList ?? [])].sort((a, b) => (a.registration === 1 ? 0 : 1) - (b.registration === 1 ? 0 : 1) || (a.group ?? '').localeCompare(b.group ?? '') || a.name.localeCompare(b.name));
  $('env-machlist-h').hidden = ml.length === 0;
  $('env-machlist').hidden = ml.length === 0;
  const REG = (m) => m.registration == null ? '' : m.registration === 1 ? t('regRegistered') : t('regNot', { n: m.registration });
  const POW = { 2: 'powerOff', 3: 'powerOn', 4: 'powerSuspended' };
  $('env-machlist').tHead.replaceChildren(el('tr', {}, ...['colMachine', 'colGroup', 'colAgent', 'colOs', 'colRegistration', 'colPower', 'colSessions', 'colMaintenance', 'colChanged'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('env-machlist').tBodies[0].replaceChildren(...ml.map((m) => el('tr', {},
    cell(t('colMachine'), m.name), cell(t('colGroup'), m.group), cell(t('colAgent'), m.agentVersion), cell(t('colOs'), m.os),
    cell(t('colRegistration'), el('span', { class: m.registration != null && m.registration !== 1 ? 'state-disconnected' : '', text: REG(m) })),
    cell(t('colPower'), POW[m.power] ? t(POW[m.power]) : ''), cell(t('colSessions'), m.sessions == null ? '' : String(m.sessions)),
    cell(t('colMaintenance'), m.maintenance ? t('yes') : ''), cell(t('colChanged'), m.registrationChanged ? fmtDate(m.registrationChanged) : ''))));
  const lhc = d.lhc ?? [];
  $('env-lhc-h').hidden = lhc.length === 0;
  $('env-lhc-note').hidden = lhc.length === 0;
  $('env-lhc').hidden = lhc.length === 0;
  const lcols = [...new Set(lhc.flatMap((r) => r.map((i) => i.key)))].filter((k) => !/(Id|Key)$/.test(k)).slice(0, 10);
  $('env-lhc').tHead.replaceChildren(el('tr', {}, ...lcols.map((c) => el('th', { scope: 'col', text: fieldLabel(c) }))));
  $('env-lhc').tBodies[0].replaceChildren(...lhc.map((r) => el('tr', {}, ...lcols.map((c) => { const i = r.find((x) => x.key === c); return cell(fieldLabel(c), i ? fmtItem(i) : ''); }))));

  const apps = d.apps ?? [], maxA = Math.max(1, ...apps.map((a) => a.launches));
  $('env-apps-note').textContent = apps.length ? t('envAppsNote') : t('envNoApps');
  $('env-apps').hidden = apps.length === 0;
  $('env-apps').tHead.replaceChildren(el('tr', {}, ...['colApp', 'colLaunches', 'colPeak', 'colUsersDay', 'colMachines', 'colShare'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('env-apps').tBodies[0].replaceChildren(...apps.map((a) => el('tr', {},
    cell(t('colApp'), el('span', {}, a.name, a.process ? el('small', { class: 'block muted', text: a.process }) : '')), cell(t('colLaunches'), String(a.launches)), cell(t('colPeak'), String(a.peakConcurrent)),
    cell(t('colUsersDay'), String(a.usersPerDay)), cell(t('colMachines'), String(a.machines)), cell(t('colShare'), shareBar(a.launches, maxA)))));
}

// ---------- insights (helpdesk) ----------
const SEV = { crit: ['✖', 'crit'], warn: ['▲', 'warn'], info: ['ℹ', ''] };

function insightText(f) {
  const p = { subject: f.subject, detail: f.detail, group: f.group ?? '', machine: f.machine ?? '', n: f.value ?? '' };
  return t(`insKind_${f.kind}`, p);
}

// "Open user" for findings about a person, "Show sessions" (filtered list) for a machine or delivery group.
function findingAction(f) {
  const b = (key, fn) => { const x = el('button', { type: 'button', text: t(key) }); x.addEventListener('click', fn); return x; };
  if (f.userSid) return b('insOpenUser', () => openUser(f.userSid, f.userName ?? f.subject));
  const term = f.kind === 'group' ? f.group : f.machine ? f.machine.split('.')[0] : '';
  if (!term) return null;
  return b('insShowSessions', () => { state.hdFilter = term; $('hd-filter').value = term; showView('hdlist'); });
}

async function loadInsights() {
  const r = await fetch(freshly('api/helpdesk/insights'), { credentials: 'same-origin' });
  if (r.status === 403) { showView('mine'); return; }
  if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
  if (r.status === 503) { setStatus(t('unavailable'), true); return; }
  if (!r.ok) throw new Error(String(r.status));
  records.clear();
  state.insFailing = new Set();
  const d = await r.json();
  loaded();
  renderInsights(d);
  await Promise.all([loadRecords('faults'), loadRecords('failures'), loadMore(), loadTrend()].map((p) => p.catch(() => {})));
}

// What is different today: whole sentences, so nobody has to read it out of the charts. The server compares with the days before, up to the same time of day.
function renderToday(d) {
  const list = $('ins-today'), note = $('ins-today-note');
  if (!d) { list.replaceChildren(); note.textContent = t('todayFailed'); return; }
  const SIGN = { warn: '▲', info: 'ℹ', good: '✔' }, SHOW = { logonTime: 'ins-groups', logons: 'ins-day', faults: 'ins-crash', failures: 'ins-fail' };
  const text = (c) => {
    const pct = c.usual > 0 ? Math.round((Math.abs(c.now - c.usual) / c.usual) * 100) : 0, key = { logonTime: c.now > c.usual ? 'todaySlower' : 'todayFaster', logons: c.now > c.usual ? 'todayMore' : 'todayFewer', faults: 'todayFaults', failures: 'todayFailures' }[c.kind];
    const where = [c.machine?.split('.')[0], c.group, cause(c.name)].filter(Boolean).join(', ');
    return t(key, { now: c.now, usual: c.usual, pct }) + (where ? ` ${t('todayWhere', { where })}` : '');
  };
  list.replaceChildren(...d.changes.map((c) => {
    const b = el('button', { type: 'button', text: t('todayShow'), 'aria-label': `${t('todayShow')}: ${text(c)}` });
    b.addEventListener('click', () => (c.machine ? openMachine(c.machine) : $(SHOW[c.kind]).scrollIntoView({ behavior: 'smooth', block: 'start' })));
    return el('li', { class: `finding ${c.severity}` }, el('span', { class: 'sym', 'aria-hidden': 'true', text: SIGN[c.severity] ?? 'ℹ' }), el('span', { class: 'grow', text: text(c) }), b);
  }), ...(d.checked.length && !d.changes.length ? [el('li', { class: 'finding good' }, el('span', { class: 'sym', 'aria-hidden': 'true', text: '✔' }), el('span', { class: 'grow', text: t('todaySame') }))] : []));
  note.textContent = d.checked.length ? t('todayNote', { days: d.days, list: d.checked.map((k) => t(`today_${k}`)).join(', ') }) : t('todayTooFew', { n: d.logons });
}

// The site over a week, a month or a quarter against the time before. The figures per day are kept by SSS, because the Monitor deletes its data after a while.
const TREND_DAYS = [7, 30, 90];
function trendDays() {
  let saved = null; try { saved = Number(localStorage.getItem('sss.trend')); } catch { /* no storage */ }
  return state.trendDays ??= TREND_DAYS.includes(saved) ? saved : 7;
}

async function loadTrend() {
  const n = trendDays();
  $('trend-periods').replaceChildren(...TREND_DAYS.map((d) => {
    const b = el('button', { type: 'button', text: t('trendDays', { n: d }), 'aria-pressed': String(d === n) });
    b.addEventListener('click', () => { state.trendDays = d; try { localStorage.setItem('sss.trend', String(d)); } catch { /* no storage */ } loadTrend().catch(() => {}); });
    return b;
  }));
  const r = await fetch(`api/helpdesk/insights/trend?days=${n}`, { credentials: 'same-origin' });
  if (n !== trendDays()) return;   // another period was chosen meanwhile
  $('ins-trend').hidden = r.status === 404;   // switched off in the configuration
  if (r.status === 404) return;
  if (!r.ok) { $('trend-verdict').textContent = t('todayFailed'); $('trend-table').hidden = true; $('trend-movers').replaceChildren(); $('trend-people').replaceChildren(); $('trend-note').textContent = ''; return; }
  renderTrend(await r.json());
}

function renderTrend(d) {
  const num = (v) => new Intl.NumberFormat(state.lang, { maximumFractionDigits: 1 }).format(v);
  const UNIT = { logon: ' s', faults: '', failures: '', availability: ' %', cpu: ' %', memory: ' %', logons: '', away: ' h' };
  const val = (k, v) => (v == null ? '–' : `${num(v)}${UNIT[k]}`);
  // times and counts change in percent, percentages in points
  const diff = (r) => {
    if (r.now == null || r.before == null) return '';
    const sign = r.now > r.before ? '+' : '−', by = Math.abs(r.now - r.before);
    if (['availability', 'cpu', 'memory'].includes(r.kind)) return `${sign}${num(by)} ${t('trendPoints')}`;
    return r.before > 0 ? `${sign}${Math.round((by / r.before) * 100)} %` : `${sign}${num(by)}`;
  };
  const STATE = { good: ['✔', 'state-active', 'insHealthGood'], warn: ['▲', 'state-disconnected', 'insGcAttention'], crit: ['✖', 'state-disconnected', 'insHealthCrit'] };
  const DIR = { better: ['✔', 'state-active'], worse: ['▲', 'state-disconnected'] };
  const names = (dir) => d.rows.filter((r) => r.direction === dir).map((r) => `${t(`trend_${r.kind}`)} (${diff(r)})`).join(', ');
  const worse = names('worse'), better = names('better'), compared = d.rows.some((r) => !['unknown'].includes(r.direction));
  $('trend-verdict').replaceChildren(...(d.verdict === 'few' ? [t('trendFew')] : [
    el('strong', { class: STATE[d.verdict][1], text: `${STATE[d.verdict][0]} ${t(`trendIs_${d.verdict}`)}` }), ' ',
    !compared ? (d.compareFrom ? t('trendCompareFrom', { n: d.days, date: new Intl.DateTimeFormat(state.lang, { dateStyle: 'long', timeZone: 'UTC' }).format(new Date(d.compareFrom)) }) : t('trendNoBefore', { n: d.days })) : [worse && t('trendWorse', { list: worse }), better && t('trendBetter', { list: better }), !worse && !better && t('trendSame', { n: d.days })].filter(Boolean).join(' ')]));
  const table = $('trend-table'), rows = d.rows.filter((r) => r.now != null);
  table.hidden = rows.length === 0;
  table.tHead.replaceChildren(el('tr', {}, ...[t('trendCol'), t('colState'), t('trendNow', { n: d.days }), t('trendBefore', { n: d.days }), t('trendChange'), t('insTrend_course')].map((x) => el('th', { scope: 'col', text: x }))));
  table.tBodies[0].replaceChildren(...rows.map((r) => {
    const st = STATE[r.state], dir = DIR[r.direction];
    return el('tr', {},
      cell(t('trendCol'), el('span', {}, t(`trend_${r.kind}`), el('small', { class: 'muted why', text: t(`trendHint_${r.kind}`) }))),
      cell(t('colState'), st ? el('span', { class: st[1], text: `${st[0]} ${t(st[2])}` }) : r.kind === 'logons' ? '–' : t('trendNotRated')),
      cell(t('trendNow', { n: d.days }), el('strong', { text: val(r.kind, r.now) })),
      cell(t('trendBefore', { n: d.days }), val(r.kind, r.before)),
      cell(t('trendChange'), r.direction === 'unknown' ? t('trendUnknown') : el('span', dir ? { class: dir[1], text: `${dir[0]} ${t(`trendDir_${r.direction}`)} (${diff(r)})` } : { text: r.direction === 'same' ? t('trendDir_same') : `${t(`trendDir_${r.direction}`)} (${diff(r)})` })),
      cell(t('insTrend_course'), sparkline(r.daily, r.state === 'warn' || r.state === 'crit', UNIT[r.kind], ['faults', 'failures'].includes(r.kind) ? 0.5 : 1)));
  }));
  const side = (title, list) => (list.length ? [el('div', {}, el('h4', { text: title }), el('ul', {}, ...list.map((m) => {
    let name = m.group;
    if (m.machine) { name = el('button', { type: 'button', class: 'linkish', text: m.machine.split('.')[0], title: m.machine }); name.addEventListener('click', () => openMachine(m.machine)); }
    return el('li', {}, name, `: ${t(`trend_${m.kind}`)} ${t('trendFromTo', { from: val(m.kind, m.before), to: val(m.kind, m.now) })}`);
  })))] : []);
  $('trend-movers').replaceChildren(...side(t('trendMoversWorse'), d.movers.filter((m) => !m.better)), ...side(t('trendMoversBetter'), d.movers.filter((m) => m.better)));
  // why people did not get in, and the machines where that happens far more often than elsewhere
  const spots = d.spots ?? [], causes = d.causes ?? [];
  $('trend-causes').replaceChildren(...(d.blocked ? [el('div', {}, el('h4', { text: t('trendCauses') }), el('p', { class: 'muted', text: t('trendCausesNote', { n: d.blocked, all: d.failures }) }),
    el('ul', {}, ...causes.map((c) => el('li', { text: `${cause(c.name)}: ${c.count} (${Math.round((c.count / d.blocked) * 100)} %)` }))))] : []),
  ...(spots.length ? [el('div', {}, el('h4', { text: t('trendSpots') }), el('ul', {}, ...spots.map((s) => {
    const b = el('button', { type: 'button', class: 'linkish', text: s.machine.split('.')[0], title: s.machine });
    b.addEventListener('click', () => openMachine(s.machine));
    return el('li', {}, b, `: ${t('trendSpot', { n: s.failures, logons: s.logons, rate: num(s.rate) })}`);
  })))] : []));
  // the first ten, the rest on request
  const listOf = (items) => [el('ul', {}, ...items.slice(0, 10)), items.length > 10 ? el('details', { id: 'trend-more', ...(moreOpen ? { open: '' } : {}) }, el('summary', { text: t('trendMore', { n: items.length - 10 }) }), el('ul', {}, ...items.slice(10))) : ''];
  const moreOpen = $('trend-more')?.open;
  // null = the configuration says that nothing is kept about users
  $('trend-people').replaceChildren(...(d.people?.length ? [el('div', {}, el('h4', { text: t('trendPeople') }), d.peopleTotal > 1 ? el('p', { class: 'muted', text: t('trendPeopleNote', { n: d.peopleTotal }) }) : '', ...listOf(d.people.map((p) => {
    let name = p.name;
    if (p.sid) { name = el('button', { type: 'button', class: 'linkish', text: p.name }); name.addEventListener('click', () => openUser(p.sid, p.name)); }
    const what = [p.slowDays && t('trendSlowDays', { n: p.slowDays, s: p.slowestSeconds }), p.failures && t('trendFailuresN', { n: p.failures }) + (p.cause ? ` (${t('trendMostly', { cause: cause(p.cause) })})` : ''), p.crashes && t('trendCrashesN', { n: p.crashes })].filter(Boolean).join(', ');
    return el('li', {}, name, `: ${t('trendOnDays', { n: p.days })} – ${what}`);
  })))] : []));
  const pending = $('trend-pending');
  pending.hidden = !d.pending;
  pending.textContent = d.pending ? `${d.stuck ? '▲' : 'ℹ'} ${t(d.stuck ? 'trendStuck' : 'trendPending', { n: d.pending, days: d.days })}` : '';
  const missing = d.rows.filter((r) => r.now == null).map((r) => t(`trend_${r.kind}`)).join(', ');
  $('trend-note').textContent = [t('trendNote', { now: d.daysNow, before: d.daysBefore, n: d.days, stored: d.stored }), t(d.userDays ? 'trendUsersKept' : 'trendUsersOff', { n: d.userDays }), missing && d.verdict !== 'few' ? t('trendMissing', { list: missing }) : ''].filter(Boolean).join(' ');
}

// What the Monitor did not answer: an empty list below must not be read as "nothing happened".
function insMissing(kinds) {
  for (const k of kinds ?? []) state.insFailing.add(k);
  const p = $('ins-missing');
  p.hidden = state.insFailing.size === 0;
  p.textContent = p.hidden ? '' : `▲ ${t('insMissing', { list: [...state.insFailing].map((k) => t(`fail_${k}`)).join(', ') })}`;
}

// The average logon time of the last days as a small curve (gaps for days without sessions).
function sparkline(values, bad, unit = ' s', minSpan = 1) {
  const v = (values ?? []).map((x) => (x == null ? null : x)), known = v.filter((x) => x != null);
  const W = 90, H = 24, svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}`, width: String(W), height: String(H), role: 'img', 'aria-label': t('insTrend') });
  if (known.length < 2) return svg;
  const max = Math.max(...known), min = Math.min(...known), span = Math.max(minSpan, max - min);
  const pts = v.map((x, i) => (x == null ? null : [(i / (v.length - 1)) * (W - 6) + 3, H - 4 - ((x - min) / span) * (H - 8)]));
  svg.append(svgEl('polyline', { class: `spark${bad ? ' bad' : ''}`, fill: 'none', points: pts.filter(Boolean).map((p) => p.join(',')).join(' ') }));
  const last = [...pts].reverse().find(Boolean);
  svg.append(svgEl('circle', { class: `sparkdot${bad ? ' bad' : ''}`, cx: last[0], cy: last[1], r: 2.5 }));
  const tip = svgEl('title'); tip.textContent = v.map((x) => (x == null ? '–' : `${x}${unit}`)).join(' → '); svg.append(tip);
  return svg;
}

// Crashes and failures: counted by application or reason, switchable between the last 1 and 24 hours, with a detail dialog per row.
const recState = { faults: { hours: 24, data: null }, failures: { hours: 24, data: null } };
const fmtTime = (iso) => (iso ? new Intl.DateTimeFormat(state.lang, { dateStyle: 'short', timeStyle: 'medium' }).format(new Date(iso)) : '');

// The Monitor often has only a number for the cause of a connection failure: said in words where it is known.
const cause = (name) => { const m = /^Code (\d+)$/.exec(name ?? ''), key = m && `cause_${m[1]}`; return key && t(key) !== key ? t(key) : name; };
const withCauses = (d) => { for (const x of [...(d?.summary ?? []), ...(d?.rows ?? [])]) x.name = cause(x.name); return d; };

// The same records are needed in several places of the page: asked for once per refresh.
const records = new Map();
function fetchRecords(kind, hours) {
  const key = `${kind}|${hours}`;
  if (!records.has(key)) records.set(key, fetch(`api/helpdesk/insights/records?kind=${kind}&hours=${hours}`, { credentials: 'same-origin' }).then((r) => (r.ok ? r.json() : null)).then(withCauses));
  return records.get(key);
}

async function loadRecords(kind) {
  const st = recState[kind], hours = st.hours, data = await fetchRecords(kind, hours);
  if (hours !== st.hours) return;   // another period was chosen meanwhile
  st.data = data;
  if (!data || data.failed) insMissing([kind]);
  renderRecords(kind);
}

function renderRecords(kind) {
  const st = recState[kind], table = $(`ins-${kind}`), sum = st.data?.summary ?? [];
  const max = Math.max(1, ...sum.map((s) => s.count));
  table.tHead.replaceChildren(el('tr', {}, ...['insName', 'insCount', 'insUsers', 'insMachinesCount', 'insFirst', 'insLast', 'colAction'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  table.tBodies[0].replaceChildren(...sum.map((s) => {
    const b = el('button', { type: 'button', text: t('insDetails'), 'aria-label': `${t('insDetails')}: ${s.name}` });
    b.addEventListener('click', () => openRecordDetail(kind, s));
    return el('tr', {}, cell(t('insName'), s.name), cell(t('insCount'), el('span', {}, `${s.count} `, shareBar(s.count, max))),
      cell(t('insUsers'), String(s.users)), cell(t('insMachinesCount'), s.topMachine && s.machines > 1 ? `${s.machines} (${s.topMachine})` : (s.topMachine ?? String(s.machines))),
      cell(t('insFirst'), fmtTime(s.first)), cell(t('insLast'), fmtTime(s.last)), cell(t('colAction'), b));
  }));
  table.hidden = sum.length === 0;
  $(`ins-${kind}-none`).hidden = sum.length > 0;
  $(`ins-${kind}-none`).textContent = t(!st.data || st.data.failed ? 'insRecFailed' : 'insRecNone');
  // how many of the machines are affected, so "3 of 15" is stated and not guessed
  let note = $(`ins-${kind}-note`);
  if (!note) { note = el('p', { id: `ins-${kind}-note`, class: 'muted' }); table.closest('.table-wrap').after(note); }
  const total = st.data?.machines ?? 0, hit = new Set((st.data?.rows ?? []).map((r) => r.machine).filter(Boolean)).size;
  note.textContent = sum.length > 0 && total > 0 ? t('insMachinesAffected', { n: hit, m: total }) : '';
}

function openRecordDetail(kind, s) {
  const rows = (recState[kind].data?.rows ?? []).filter((r) => r.name.toLowerCase() === s.name.toLowerCase());
  $('ins-detail-h').textContent = s.name;
  $('ins-detail-sub').textContent = t('insDetailSub', { n: s.count, users: s.users, machines: s.machines, hours: recState[kind].data.hours })
    + (s.versions?.length ? ` · ${t('insVersions')}: ${s.versions.join(', ')}` : '');
  const hint = $('ins-detail-hint');
  hint.textContent = s.hint === 'few' ? '' : t(`insHint_${s.hint}`, { machine: s.topMachine ?? '', user: s.topUser ?? '' });
  hint.hidden = !hint.textContent;
  const itemKeys = [...new Set(rows.flatMap((r) => r.items.map((i) => i.key)))].slice(0, 8);
  const head = ['insWhen', 'insUser', 'colMachine', 'colGroup', 'colClient'];
  const table = $('ins-detail-table');
  table.replaceChildren(el('thead', {}, el('tr', {}, ...head.map((k) => el('th', { scope: 'col', text: t(k) })), ...itemKeys.map((k) => el('th', { scope: 'col', text: fieldLabel(k) })))),
    el('tbody', {}, ...rows.map((r) => {
      const userCell = r.userSid ? (() => { const b = el('button', { type: 'button', text: r.user }); b.addEventListener('click', () => { $('ins-detail').close(); openUser(r.userSid, r.user); }); return b; })() : (r.user ?? '');
      return el('tr', {}, cell(t('insWhen'), fmtTime(r.at)), cell(t('insUser'), userCell), cell(t('colMachine'), r.machine ?? ''), cell(t('colGroup'), r.group ?? ''), cell(t('colClient'), r.client ?? ''),
        ...itemKeys.map((k) => { const i = r.items.find((x) => x.key === k); return cell(fieldLabel(k), i ? fmtItem(i) : ''); }));
    })));
  $('ins-detail').showModal();
}

function renderDisconnected(rows) {
  const table = $('ins-disc');
  table.tHead.replaceChildren(el('tr', {}, ...['insUser', 'colResource', 'colMachine', 'colGroup', 'insSince', 'colAction'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  table.tBodies[0].replaceChildren(...rows.map((r) => {
    const b = el('button', { type: 'button', text: t('insOpenUser'), 'aria-label': `${t('insOpenUser')}: ${r.user}` });
    b.addEventListener('click', () => openUser(r.userSid, r.user));
    return el('tr', {}, cell(t('insUser'), r.user), cell(t('colResource'), r.application), cell(t('colMachine'), r.machine), cell(t('colGroup'), r.group),
      cell(t('insSince'), el('span', { class: r.hours >= 4 ? 'state-disconnected' : '', text: r.since ? `${fmtTime(r.since)} (${t('insHours', { n: r.hours })})` : '' })), cell(t('colAction'), r.userSid ? b : ''));
  }));
  table.hidden = rows.length === 0;
  $('ins-disc-none').hidden = rows.length > 0;
  $('ins-disc-n').textContent = rows.length ? `(${rows.length})` : '';
}

// A row of buttons instead of a drop-down (like the period switch of Director); the hidden select keeps the value and the existing handlers.
function segmented(select) {
  select.hidden = true;
  let box = select.parentElement.querySelector('.seg');
  if (!box) { box = el('div', { class: 'seg', role: 'group', 'aria-label': t('insPeriod') }); select.after(box); }
  box.replaceChildren(...[...select.options].map((o) => {
    const b = el('button', { type: 'button', text: t('insHoursShort', { n: o.value }), 'aria-pressed': String(o.value === select.value) });
    b.addEventListener('click', () => { select.value = o.value; select.dispatchEvent(new Event('change')); for (const x of box.children) x.setAttribute('aria-pressed', String(x === b)); });
    return b;
  }));
}

function renderInsights(d) {
  state.groups = d.groups;
  for (const o of document.querySelectorAll('.ins-hours option')) o.textContent = t('insLastHours', { n: o.value });
  for (const sel of document.querySelectorAll('.ins-hours')) segmented(sel);
  insMissing(d.failing);
  state.sessionsNow = { all: d.liveSessions, active: d.activeSessions ?? 0, disconnected: d.disconnectedSessions ?? 0 };
  renderDisconnected(d.disconnected ?? []);
  const line = (f) => {
    const [sym, cls] = SEV[f.severity] ?? SEV.info;
    return el('li', { class: `finding ${cls}` }, el('span', { class: 'sym', 'aria-hidden': 'true', text: sym }), el('span', { class: 'grow', text: insightText(f) }), findingAction(f) ?? '');
  };
  // problems are always visible, notes (nothing has to be done today) are one click away
  const problems = d.findings.filter((f) => f.severity !== 'info'), notes = d.findings.filter((f) => f.severity === 'info');
  $('ins-findings').replaceChildren(...problems.map(line));
  $('ins-none').hidden = problems.length > 0;
  $('ins-hints').hidden = notes.length === 0;
  $('ins-hints').querySelector('summary').textContent = t('insHints', { n: notes.length });
  $('ins-hintlist').replaceChildren(...notes.map(line));

  state.machines = d.machines;
  state.leftovers = d.leftovers ?? [];
  renderGroups([], []);
  if (state.tilesInit === undefined) {
    // tiles are on for a small site and off for a big one, unless the choice was made before
    let saved = null; try { saved = localStorage.getItem('sss.tiles'); } catch { /* no storage */ }
    const on = saved === null ? d.machines.length <= 40 : saved === '1';
    state.tilesInit = true;
    $('ins-mtoggle').setAttribute('aria-expanded', String(on));
    $('ins-mtoggle').textContent = t(on ? 'insTilesHide' : 'insTilesShow');
  }
  renderMachines();
}

// Machines: tiles per delivery group (collapsible) and the table, both filtered while you type (every word must be part of the name, group or state).
const MHEALTH = { crit: ['✖', 'state-disconnected', 'insHealthCrit'], warn: ['▲', 'state-disconnected', 'insHealthWarn'], good: ['✔', 'state-active', 'insHealthGood'], info: ['ℹ', '', 'insHealthMaint'], off: ['○', '', 'insHealthOff'] };
function machineMatches(m) {
  const words = ($('ins-mq').value || '').toLowerCase().split(/\s+/).filter(Boolean);
  if (words.length === 0 && !$('ins-mprob').checked) return true;
  if ($('ins-mprob').checked && !['crit', 'warn'].includes(m.health)) return false;
  const hay = `${m.name} ${m.group} ${t((MHEALTH[m.health] ?? MHEALTH.off)[2])}`.toLowerCase();
  return words.every((w) => hay.includes(w));
}
const showMachineSessions = (m) => { state.hdFilter = m.name.split('.')[0]; $('hd-filter').value = state.hdFilter; showView('hdlist'); };

function renderMachines() {
  const all = state.machines ?? [], list = all.filter(machineMatches);
  $('ins-mcount').textContent = t('insMachinesShown', { n: list.length, m: all.length });
  $('ins-machines-wrap').hidden = all.length === 0;
  $('ins-leftovers').hidden = !state.leftovers?.length;
  $('ins-leftovers').textContent = state.leftovers?.length ? t('insLeftovers', { names: state.leftovers.map((n) => n.split('.')[0]).join(', ') }) : '';
  // table
  $('ins-machines').tHead.replaceChildren(el('tr', {}, ...['colMachine', 'colGroup', 'colState', 'insLoad', 'colSessions', 'insUptime', 'insScore', 'colAction'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('ins-machines').tBodies[0].replaceChildren(...list.map((m) => {
    const [sym, cls, key] = MHEALTH[m.health] ?? MHEALTH.off;
    const go = el('button', { type: 'button', text: t('insShowSessions'), 'aria-label': `${t('insShowSessions')}: ${m.name}` });
    go.addEventListener('click', () => showMachineSessions(m));
    const nm = el('button', { type: 'button', class: 'linkish', text: m.name }); nm.addEventListener('click', () => openMachine(m.name));
    return el('tr', {}, cell(t('colMachine'), nm), cell(t('colGroup'), m.group),
      cell(t('colState'), el('span', { class: cls, text: `${sym} ${t(key)}` })),
      cell(t('insLoad'), m.loadIndex == null ? '' : el('span', {}, `${m.loadIndex} `, shareBar(m.loadIndex, 10000, m.health === 'crit' || m.health === 'warn'))),
      cell(t('colSessions'), m.sessions == null ? '' : String(m.sessions)),
      cell(t('insUptime'), m.uptimeDays == null ? '' : daysText(m.uptimeDays)),
      cell(t('insScore'), scoreCell(m.score)), cell(t('colAction'), go));
  }));
  $('ins-machines').hidden = list.length === 0;
  // tiles, grouped by delivery group; a group with a problem is open, the others as chosen
  const tilesOn = $('ins-mtoggle').getAttribute('aria-expanded') === 'true';
  $('ins-tiles').hidden = !tilesOn;
  const groups = new Map();
  for (const m of list) { if (!groups.has(m.group)) groups.set(m.group, []); groups.get(m.group).push(m); }
  const filtering = !!$('ins-mq').value || $('ins-mprob').checked;
  $('ins-tiles').replaceChildren(...[...groups].map(([g, ms]) => {
    const bad = ms.filter((m) => m.health === 'crit').length, warn = ms.filter((m) => m.health === 'warn').length;
    const sum = el('summary', {}, el('strong', { text: g || t('insNoGroup') }), el('span', { class: 'muted', text: ` (${ms.length})` }),
      bad ? el('span', { class: 'state-disconnected', text: ` ✖ ${bad}` }) : '', warn ? el('span', { class: 'state-disconnected', text: ` ▲ ${warn}` }) : '');
    const grid = el('div', { class: 'mtiles', role: 'list' }, ...ms.map((m) => {
      const [sym, cls, key] = MHEALTH[m.health] ?? MHEALTH.off;
      const b = el('button', { type: 'button', class: `mtile h-${m.health}`, role: 'listitem', title: `${m.name}\n${m.group}\n${t(key)}${m.score == null ? '' : ` · ${t('insScore')} ${m.score}`}`,
        'aria-label': `${m.name}: ${t(key)}, ${t('colSessions')} ${m.sessions ?? 0}` },
        el('span', { class: 'mt-name' }, el('span', { class: cls, 'aria-hidden': 'true', text: `${sym} ` }), m.name.split('.')[0]),
        el('span', { class: 'mt-load' }, m.loadIndex == null ? el('span', { class: 'muted', text: '–' }) : shareBar(m.loadIndex, 10000, m.health === 'crit' || m.health === 'warn')),
        el('span', { class: 'mt-meta', text: `${m.sessions ?? 0} ${t('colSessions')}${m.score == null ? '' : ` · ${m.score}`}` }));
      b.addEventListener('click', () => openMachine(m.name));
      return b;
    }));
    const det = el('details', { class: 'mgroup' }, sum, grid);
    if (filtering) { det.open = true; return det; }
    return keepOpen(det, `mgroup:${g}`, bad > 0 || warn > 0 || groups.size === 1);
  }));
}

// Health score 0-100 as number with word and symbol (never colour alone).
function scoreCell(score) {
  if (score == null) return '';
  const [sym, cls] = score >= 80 ? ['✔', 'state-active'] : score >= 50 ? ['▲', 'state-disconnected'] : ['✖', 'state-disconnected'];
  return el('span', { class: cls, text: `${sym} ${score}` });
}

// One row per delivery group with everything that says how it is doing. The worst of logon time, machines, crashes and failures decides the state, and the
// reason is written next to it.
function renderGroups(faults, failures) {
  const q = state.quality ?? { logonWarnSeconds: 45, logonCritSeconds: 90 }, rank = { good: 0, warn: 1, crit: 2 }, limit = q.logonWarnSeconds;
  const names = new Set([...(state.groups ?? []).map((g) => g.group), ...(state.machines ?? []).map((m) => m.group).filter(Boolean)]);
  const lvl = (v, warn, crit) => (v >= crit ? 'crit' : v >= warn ? 'warn' : 'good');
  const mark = { good: ['✔', 'state-active', 'insHealthGood'], warn: ['▲', 'state-disconnected', 'insGcAttention'], crit: ['✖', 'state-disconnected', 'insHealthCrit'] };
  const scale = Math.max(limit * 1.4, ...(state.groups ?? []).map((g) => g.p90Seconds));
  const rows = [...names].map((g) => {
    const lg = (state.groups ?? []).find((x) => x.group === g), ms = (state.machines ?? []).filter((m) => m.group === g), rated = lg && lg.sessions >= 5;
    const crashes = faults.filter((r) => r.group === g).length, fails = failures.filter((r) => r.group === g).length, bad = ms.filter((m) => ['crit', 'warn'].includes(m.health)).length;
    const parts = [
      rated ? [lvl(lg.avgSeconds, limit, q.logonCritSeconds), t('insWhyLogon')] : null,
      bad ? [ms.some((m) => m.health === 'crit') ? 'crit' : 'warn', t('insWhyMachines')] : null,
      crashes ? [lvl(crashes, 1, 5), t('insWhyCrashes')] : null, fails ? [lvl(fails, 1, 5), t('insWhyFailures')] : null,
    ].filter((p) => p && p[0] !== 'good');
    const worst = parts.reduce((a, p) => (rank[p[0]] > rank[a] ? p[0] : a), 'good');
    return { g, lg, ms, rated, crashes, fails, bad, parts, worst };
  }).sort((a, b) => rank[b.worst] - rank[a.worst] || a.g.localeCompare(b.g));
  // average as a bar, 90th percentile as a tick, the limit as a line: all on one scale for every row
  const bar = (x) => {
    const w = 150, sc = w / scale, svg = svgEl('svg', { viewBox: `0 0 ${w} 16`, width: String(w), height: '16', class: 'gbar', role: 'img', 'aria-label': `${t('insAvg')} ${x.lg.avgSeconds} s, ${t('insP90')} ${x.lg.p90Seconds} s, ${t('chLimit', { s: limit })}` });
    svg.append(svgEl('rect', { class: 'trk', x: 0, y: 4, width: w, height: 8, rx: 4 }), svgEl('rect', { class: `val${x.lg.avgSeconds >= limit && x.rated ? ' bad' : ''}`, x: 0, y: 4, width: Math.max(3, x.lg.avgSeconds * sc), height: 8, rx: 4 }),
      svgEl('line', { class: 'p90', x1: x.lg.p90Seconds * sc - 1, x2: x.lg.p90Seconds * sc - 1, y1: 2, y2: 14 }), svgEl('line', { class: 'limit', x1: limit * sc, x2: limit * sc, y1: 0, y2: 16 }));
    const tip = svgEl('title'); tip.textContent = `Ø ${x.lg.avgSeconds} s · ${t('insMedian')} ${x.lg.medianSeconds} s · ${t('insP90')} ${x.lg.p90Seconds} s · ${t('chLimit', { s: limit })}`; svg.append(tip);
    return svg;
  };
  const table = $('ins-groups');
  table.tHead.replaceChildren(el('tr', {}, ...['colGroup', 'colState', 'insColLogon', 'insTrend', 'insMachines', 'insColCrashes', 'insColFailures'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  table.tBodies[0].replaceChildren(...rows.map((x) => {
    const go = el('button', { type: 'button', class: 'linkish', text: x.g || '?' });
    go.addEventListener('click', () => { $('ins-mq').value = x.g; $('ins-mprob').checked = false; renderMachines(); $('ins-machines-wrap').scrollIntoView({ behavior: 'smooth', block: 'start' }); });
    return el('tr', {}, cell(t('colGroup'), go),
      cell(t('colState'), el('span', { class: mark[x.worst][1], text: `${mark[x.worst][0]} ${t(mark[x.worst][2])}` }), x.parts.length ? el('small', { class: 'muted why', text: x.parts.map((p) => p[1]).join(', ') }) : ''),
      cell(t('insColLogon'), x.lg ? el('span', { class: 'gl' }, bar(x), el('span', {}, el('strong', { text: `${x.lg.avgSeconds} s` }), el('small', { class: 'muted', text: x.rated ? ` · ${t('insLogonsN', { n: x.lg.sessions })}` : ` · ${t('insFew')}` }))) : '–'),
      cell(t('insTrend'), x.lg ? sparkline(x.lg.daily, x.rated && x.lg.avgSeconds >= limit) : ''),
      cell(t('insMachines'), x.ms.length ? (x.bad ? t('insBadOf', { n: x.bad, m: x.ms.length }) : String(x.ms.length)) : '–'),
      cell(t('insColCrashes'), String(x.crashes)), cell(t('insColFailures'), String(x.fails)));
  }));
  table.hidden = rows.length === 0;
}

// The load of each machine hour by hour over the last 24 hours as a row of cells (darker = busier); a red mark where it lost its registration.
function renderStrips(more) {
  const rows = more.strips ?? [], box = $('ins-strips');
  if (!rows.length) { box.replaceChildren(el('p', { class: 'muted', text: t('insStripsNone') })); return; }
  state.stripStart = new Date(more.hourly?.[0]?.at ?? Date.now()).getTime();
  state.stripLost = (more.timeline ?? []).filter((e) => e.kind === 'unregistered');
  const grid = el('div', { class: 'stripgrid' });
  renderStripRows(grid, rows);
  const legend = el('div', { class: 'striplegend' }, ...[['c0', '< 15 %'], ['c1', '15–40'], ['c2', '40–65'], ['c3', '65–85'], ['c4', '≥ 85 %'], ['none', t('insStripNone')]].map(([c, l]) => el('span', {}, el('span', { class: `swatch ${c}` }), l)));
  box.replaceChildren(grid, legend);
}

// The cells of the rows (also used in the machine dialog).
const shade = (v) => (v == null ? 'none' : v >= 85 ? 'c4' : v >= 65 ? 'c3' : v >= 40 ? 'c2' : v >= 15 ? 'c1' : 'c0');
function renderStripRows(grid, rows) {
  const start = state.stripStart ?? Date.now() - 23 * 3600000, tf = new Intl.DateTimeFormat(state.lang, { hour: '2-digit', minute: '2-digit' });
  for (const r of rows) {
    const name = el('button', { type: 'button', class: 'linkish', text: r.machine.split('.')[0], title: r.machine });
    name.addEventListener('click', () => openMachine(r.machine));
    const svg = svgEl('svg', { viewBox: '0 0 240 16', class: 'strip', role: 'img', 'aria-label': `${r.machine}: CPU` });
    r.cpu.forEach((v, i) => {
      const c = svgEl('rect', { class: `cell ${shade(v)}`, x: i * 10, y: 0, width: 9, height: 16, rx: 2 });
      const tip = svgEl('title'); tip.textContent = `${tf.format(new Date(start + i * 3600000))}: ${v == null ? t('insStripNone') : `${v} % CPU`}`; c.append(tip); svg.append(c);
    });
    for (const e of (state.stripLost ?? []).filter((x) => x.subject.split('.')[0] === r.machine.split('.')[0])) {
      const i = Math.floor((new Date(e.at).getTime() - start) / 3600000);
      if (i >= 0 && i < 24) { const m = svgEl('text', { x: i * 10 + 4.5, y: 12, 'text-anchor': 'middle', class: 'lostmark' }); m.textContent = '✖'; const tip = svgEl('title'); tip.textContent = `${tf.format(new Date(e.at))}: ${t('tl_unregistered')}`; m.append(tip); svg.append(m); }
    }
    grid.append(name, svg, el('span', { class: 'muted sg', text: r.group }));
  }
}

const daysText = (n) => (n < 1 ? t('insDaysUnderOne') : n === 1 ? t('insDayOne') : t('insDays', { n }));

// One machine on one page: state, load, the strip, crashes and failures there, what changed, and the sessions running on it.
async function openMachine(name) {
  const dlg = $('machine-dlg'), body = $('machine-body');
  $('machine-h').textContent = name.split('.')[0];
  $('machine-sub').textContent = t('detailsLoading');
  body.replaceChildren();
  state.machineName = name;
  if (!dlg.open) dlg.showModal();
  const r = await fetch(`api/helpdesk/insights/machine?name=${encodeURIComponent(name)}`, { credentials: 'same-origin' });
  if (state.machineName !== name) return;   // another machine was opened meanwhile
  if (!r.ok) { $('machine-sub').textContent = t(r.status === 404 ? 'detailsNone' : 'error'); return; }
  const d = await r.json(), row = d.row, fmt = (iso) => (iso ? fmtTime(iso) : '–');
  const [sym, cls, key] = MHEALTH[row.health] ?? MHEALTH.off;
  $('machine-sub').replaceChildren(el('span', { class: cls, text: `${sym} ${t(key)}` }), ` · ${row.group || t('insNoGroup')}${row.score == null ? '' : ` · ${t('insScore')} ${row.score}/100`}`);
  const facts = [[t('colSessions'), row.sessions ?? 0], [t('insLoad'), row.loadIndex ?? '–'], [t('insUptime'), row.uptimeDays == null ? '–' : daysText(row.uptimeDays)],
    d.info ? [t('envColAgent'), d.info.agentVersion] : null, d.info ? [t('envColOs'), d.info.os] : null, d.info?.registrationChanged ? [t('machRegChanged'), fmt(d.info.registrationChanged)] : null,
    d.usage ? [t('insCpu'), `${d.usage.cpu} % / ${d.usage.peakCpu} %`] : null, d.usage ? [t('insMem'), `${d.usage.memory} % / ${d.usage.peakMemory} %`] : null].filter(Boolean);
  const sect = (title, ...kids) => el('section', { class: 'group' }, el('h3', { text: title }), ...kids);
  const recTable = (rows) => rows.length ? el('div', { class: 'table-wrap' }, el('table', { class: 'smalltable' }, el('tbody', {}, ...rows.map((x) => el('tr', {},
    el('td', { text: fmt(x.at) }), el('td', { text: cause(x.name) }), el('td', { text: x.user ?? '' })))))) : el('p', { class: 'muted', text: t('machNone') });
  body.replaceChildren(
    el('dl', { class: 'facts' }, ...facts.map(([k, v]) => el('div', {}, el('dt', { text: k }), el('dd', { text: String(v) })))),   // one box per pair, or the grid separates label and value
    sect(t('machAvail'), availabilityBand(d.outages ?? [], d.info)),
    d.strip ? sect(t('insStrips'), (() => { const w = el('div', { class: 'stripgrid one' }); renderStripsInto(w, d.strip); return w; })()) : '',
    sect(t('insFaults'), recTable(d.faults)), sect(t('insFailures'), recTable(d.failures)),
    sect(t('insTimeline'), d.events.length ? el('ul', { class: 'hints' }, ...d.events.map((e) => el('li', { text: `${fmt(e.at)} · ${t(`tl_${e.kind}`)}` }))) : el('p', { class: 'muted', text: t('machNone') })),
    sect(t('machSessions'), el('div', { id: 'machine-sessions' }, el('p', { class: 'muted', text: t('detailsLoading') }))));
  const lr = await fetch('api/helpdesk/live', { credentials: 'same-origin' });
  const list = lr.ok ? (await lr.json()).sessions.filter((h) => (h.session.machine ?? '').split('.')[0].toLowerCase() === name.split('.')[0].toLowerCase()) : [];
  if (state.machineName !== name) return;
  $('machine-sessions').replaceChildren(list.length ? el('div', { class: 'table-wrap' }, el('table', { class: 'smalltable' }, el('tbody', {}, ...list.map((h) => {
    const b = el('button', { type: 'button', text: t('insOpenUser'), 'aria-label': `${t('insOpenUser')}: ${h.userName}` });
    b.addEventListener('click', () => { dlg.close(); openUser(h.userSid, h.userName); });
    return el('tr', {}, el('td', { text: h.userName }), el('td', { text: h.session.resourceName }), el('td', { text: t(h.session.state === 'active' ? 'stateActive' : 'stateDisconnected') }), el('td', {}, b));
  })))) : el('p', { class: 'muted', text: t('machNone') }));
}
function renderStripsInto(box, strip) { renderStripRows(box, [strip]); }

// The last 7 days of one machine as a band: green while it was registered, red where the failure log of the Monitor shows it had lost the registration.
function availabilityBand(outages, info) {
  // a machine that is not registered now has been away since its registration changed, also when the failure log says nothing (it was shut down, or is gone)
  const away = info && info.registration !== 1, since = away && info.registrationChanged ? new Date(info.registrationChanged).getTime() : null;
  if (since != null && !outages.some((o) => !o.end)) outages = [...outages.filter((o) => new Date(o.start).getTime() < since), { start: info.registrationChanged, end: null }];
  const now = Date.now(), from = now - 7 * 86400000, W = 1100, L = 6, R = 6, H = 58, x = (ms) => L + ((Math.min(now, Math.max(from, ms)) - from) / (now - from)) * (W - L - R);
  const df = new Intl.DateTimeFormat(state.lang, { weekday: 'short' }), tf = new Intl.DateTimeFormat(state.lang, { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' });
  const svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}`, class: 'availband', role: 'img', 'aria-label': t('machAvail') });
  svg.append(svgEl('rect', { class: away && since == null ? 'avunk' : 'avok', x: L, y: 6, width: W - L - R, height: 26, rx: 5 }));
  const mid = new Date(); mid.setHours(0, 0, 0, 0);
  for (let k = 0; k < 7; k++) {
    const at = mid.getTime() - k * 86400000, px = x(at);
    if (px > L + 2 && px < W - R - 2) { svg.append(svgEl('line', { class: 'avtick', x1: px, y1: 6, x2: px, y2: 32 })); const tx = svgEl('text', { x: px + 4, y: 50 }); tx.textContent = df.format(new Date(at)); svg.append(tx); }
  }
  let down = 0;
  for (const o of outages) {
    const a = new Date(o.start).getTime(), b = o.end ? new Date(o.end).getTime() : now;
    down += Math.max(0, Math.min(b, now) - Math.max(a, from));
    const r = svgEl('rect', { class: 'avbad', x: x(a), y: 6, width: Math.max(3, x(b) - x(a)), height: 26, rx: 3 });
    const tip = svgEl('title'); tip.textContent = `${tf.format(new Date(a))} – ${o.end ? tf.format(new Date(b)) : t('machAvailOngoing')} (${fmtDuration(b - a)})`; r.append(tip); svg.append(r);
  }
  const pct = Math.max(0, 100 - (down / (now - from)) * 100);
  const sum = away ? (since == null ? t('machAvailOff') : t('machAvailSince', { time: fmtTime(info.registrationChanged) })) : outages.length ? t('machAvailSummary', { pct: pct.toFixed(pct >= 99.95 ? 0 : 1), n: outages.length }) : t('machAvailNone');
  return el('div', { class: 'daycard' }, el('div', { class: 'dayhead' }, el('strong', { text: sum }),
    el('div', { class: 'daykey' }, el('span', {}, el('span', { class: 'kok' }), t('regRegistered')), el('span', {}, el('span', { class: 'kbad' }), t('machAvailLost')))), svg);
}
function fmtDuration(ms) { const m = Math.round(ms / 60000); return m < 60 ? `${m} min` : m < 2880 ? `${(m / 60).toFixed(1)} h` : `${(m / 1440).toFixed(1)} d`; }

// The connections of the last days by path as bars (gateway, direct, unknown) with the gateway share above each bar; hovering a day shows the numbers.
function pathTrendChart(days) {
  const W = 1100, H = 190, L = 54, R = 14, base = 150, top = 22, slot = (W - L - R) / days.length, bw = Math.min(110, slot * 0.6);
  const tot = (d) => d.gateway + d.direct + d.unknown, maxN = niceStep(Math.max(1, ...days.map(tot))), y = (n) => base - (n / maxN) * (base - top);
  const svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}`, class: 'dayc', role: 'img', 'aria-label': t('envPathTrend') });
  const hl = svgEl('rect', { class: 'dhl', x: 0, y: top - 6, width: slot, height: 0 });
  svg.append(hl);
  const tx = (px, py, txt, anchor = 'start', cls = '') => { const e = svgEl('text', { x: px, y: py, 'text-anchor': anchor, class: cls }); e.textContent = txt; return e; };
  const df = new Intl.DateTimeFormat(state.lang, { weekday: 'short', day: '2-digit', month: '2-digit', timeZone: 'UTC' });
  for (let i = 0; i <= 3; i++) { const n = (maxN / 3) * i; svg.append(svgEl('line', { class: i === 0 ? 'axis' : 'grid', x1: L, y1: y(n), x2: W - R, y2: y(n) }), tx(L - 5, y(n) + 4, String(Math.round(n)), 'end')); }
  const tipBox = el('div', { class: 'daytip', role: 'status', hidden: '' });
  days.forEach((d, i) => {
    const cx = L + i * slot + slot / 2, x0 = cx - bw / 2, total = tot(d);
    let acc = 0;
    for (const [n, cls] of [[d.direct, 'cat1'], [d.unknown, 'cat5'], [d.gateway, 'cat0']]) {
      if (n === 0) continue;
      svg.append(svgEl('rect', { class: `slice ${cls}`, x: x0, y: y(acc + n), width: bw, height: Math.max(1, y(acc) - y(acc + n)) })); acc += n;
    }
    svg.append(tx(cx, H - 6, df.format(new Date(d.day)), 'middle'));
    if (total > 0) svg.append(tx(cx, y(total) - 5, `${Math.round((d.gateway / total) * 100)} %`, 'middle', 'peak'));
    const col = svgEl('rect', { class: 'dhit', x: L + i * slot, y: top - 6, width: slot, height: base - top + 6, fill: 'transparent' });
    const show = () => {
      const pc = (n) => (total ? ` (${Math.round((n / total) * 100)} %)` : '');
      tipBox.replaceChildren(el('strong', { text: df.format(new Date(d.day)) }), el('div', { text: `${t('envPathGateway')}: ${d.gateway}${pc(d.gateway)}` }),
        el('div', { text: `${t('envPathDirect')}: ${d.direct}${pc(d.direct)}` }), el('div', { text: `${t('envUnknown')}: ${d.unknown}${pc(d.unknown)}` }));
      tipBox.hidden = false;
      const host = tipBox.parentElement.getBoundingClientRect(), r = col.getBoundingClientRect();
      tipBox.style.left = `${Math.min(host.width - tipBox.offsetWidth - 4, Math.max(4, r.left - host.left + r.width / 2 - tipBox.offsetWidth / 2))}px`;
      tipBox.style.top = `${Math.max(0, r.top - host.top - tipBox.offsetHeight - 4)}px`;
      hl.setAttribute('x', L + i * slot); hl.setAttribute('height', base - top + 6);
    };
    col.addEventListener('mouseenter', show); col.addEventListener('click', show);
    svg.addEventListener('mouseleave', () => { tipBox.hidden = true; hl.setAttribute('height', 0); });
    svg.append(col);
  });
  const key = (cls, txt) => el('span', {}, el('span', { class: `swatch ${cls}` }), txt);
  return el('figure', { class: 'envchart fullrow daycard' }, el('div', { class: 'dayhead' }, el('strong', { text: t('envPathTrend') }),
    el('div', { class: 'daykey' }, key('cat0', t('envPathGateway')), key('cat1', t('envPathDirect')), key('cat5', t('envUnknown')))),
    el('div', { class: 'daywrap' }, svg, tipBox), el('p', { class: 'muted', text: t('envPathTrendHint') }));
}

// The day at a glance: logons per hour as bars, the average logon time as a line (its own scale on the right) and crashes and connection failures
// as marks on the same time axis, so "what happened when" reads off one picture.
function niceStep(max) { const m = Math.max(1, max), p = 10 ** Math.floor(Math.log10(m)), n = m / p; return (n <= 1 ? 1 : n <= 2 ? 2 : n <= 5 ? 5 : 10) * p; }

// The last 24 hours in three strips on one time axis: how many logons, how long they took, and what crashed or failed. Every strip has its own scale and title.
function incidentDayChart(hours, faults, failures) {
  const W = 1100, L = 70, R = 14, slot = (W - L - R) / hours.length, bw = slot - 10;
  const A = { top: 24, base: 104 }, B = { top: 140, base: 210 }, base = 222, H = 300;
  const maxN = niceStep(Math.max(1, ...hours.map((h) => h.logons))), warn = state.quality?.logonWarnSeconds ?? 45;
  const maxS = niceStep(Math.max(warn * 1.1, ...hours.map((h) => h.avgSeconds ?? 0)));
  const yN = (n) => A.base - (n / maxN) * (A.base - A.top), yS = (v) => B.base - (v / maxS) * (B.base - B.top);
  const start = new Date(hours[0].at).getTime(), xAt = (ms) => Math.min(W - R, Math.max(L, L + ((ms - start) / 3600000) * slot));
  const svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}`, class: 'dayc', role: 'img', 'aria-label': t('insDayTitle') });
  const top = A.top, hl = svgEl('rect', { class: 'dhl', x: 0, y: top - 4, width: slot, height: 0 });
  svg.append(hl);
  const tx = (x, y, txt, anchor = 'start', cls = '') => { const e = svgEl('text', { x, y, 'text-anchor': anchor, class: cls }); e.textContent = txt; return e; };
  const tf = new Intl.DateTimeFormat(state.lang, { hour: '2-digit', minute: '2-digit' });
  const frame = (p, title, y, max, unit) => {
    svg.append(tx(L, p.top - 9, title, 'start', 'ptitle'));
    for (const v of [0, max / 2, max]) svg.append(svgEl('line', { class: v === 0 ? 'axis' : 'grid', x1: L, y1: y(v), x2: W - R, y2: y(v) }), tx(L - 6, y(v) + 4, `${+v.toFixed(1)}${unit}`, 'end'));
  };
  frame(A, t('insDayLogonsTitle'), yN, maxN, '');
  frame(B, t('insDayAvgTitle', { s: warn }), yS, maxS, ' s');
  hours.forEach((h, i) => {
    const x = L + i * slot + 5;
    if (h.logons > 0) { const bh = Math.max(3, A.base - yN(h.logons)); svg.append(svgEl('rect', { class: 'dbar', x, y: A.base - bh, width: bw, height: bh, rx: 3 })); }
    if (h.avgSeconds != null) { const bh = Math.max(3, B.base - yS(h.avgSeconds)); svg.append(svgEl('rect', { class: `dbar2${h.avgSeconds >= warn ? ' slow' : ''}`, x, y: B.base - bh, width: bw, height: bh, rx: 3 })); }
    if (i % 3 === 0) svg.append(tx(L + i * slot + slot / 2, H - 4, tf.format(new Date(h.at)), 'middle'));
  });
  svg.append(svgEl('line', { class: 'ref warn', x1: L, y1: yS(warn), x2: W - R, y2: yS(warn) }));
  const peak = hours.reduce((a, h) => (h.logons > a.logons ? h : a), hours[0]);
  if (peak.logons > 0) svg.append(tx(L + hours.indexOf(peak) * slot + slot / 2, yN(peak.logons) - 4, String(peak.logons), 'middle', 'peak'));
  svg.append(tx(L - 6, base + 27, t('insDayCrash'), 'end'), tx(L - 6, base + 51, t('insDayFail'), 'end'), svgEl('line', { class: 'grid', x1: L, y1: base + 34, x2: W - R, y2: base + 34 }), svgEl('line', { class: 'grid', x1: L, y1: base + 58, x2: W - R, y2: base + 58 }));
  const place = (list, row, make) => {
    const used = [];
    for (const r of list) {
      const x = xAt(new Date(r.at).getTime()); let lift = 0;
      while (used.some((u) => u.lift === lift && Math.abs(u.x - x) < 11)) lift += 1;
      used.push({ x, lift });
      const m = make(x, base + row - lift * 9), tip = svgEl('title'); tip.textContent = `${tf.format(new Date(r.at))} · ${r.name}${r.machine ? ` · ${r.machine}` : ''}${r.user ? ` · ${r.user}` : ''}`; m.append(tip); svg.append(m);
    }
  };
  place(faults, 30, (x, y) => svgEl('polygon', { class: 'mcrash', points: `${x - 6},${y} ${x},${y - 12} ${x + 6},${y}` }));
  place(failures, 52, (x, y) => svgEl('circle', { class: 'mfail', cx: x, cy: y - 4, r: 5 }));
  // one invisible column per hour: hovering (or tapping) it shows the hour with its logons, crashes and failures in a tip
  const tipBox = el('div', { class: 'daytip', role: 'status', hidden: '' });
  const inHour = (list, h) => list.filter((r) => { const x = new Date(r.at).getTime(), a = new Date(h.at).getTime(); return x >= a && x < a + 3600000; });
  hours.forEach((h, i) => {
    const col = svgEl('rect', { class: 'dhit', x: L + i * slot, y: top - 4, width: slot, height: base + 62 - top, fill: 'transparent' });
    const show = (ev) => {
      const f = inHour(faults, h), g = inHour(failures, h), a = new Date(h.at), b = new Date(a.getTime() + 3600000);
      tipBox.replaceChildren(el('strong', { text: `${tf.format(a)} – ${tf.format(b)}` }),
        el('div', { text: `${t('insHourlyTip', { n: h.logons })}${h.avgSeconds == null ? '' : ` · Ø ${h.avgSeconds} s`}` }),
        ...f.slice(0, 6).map((r) => el('div', { class: 'tcrash', text: `▲ ${r.name} · ${r.machine ?? ''}${r.user ? ` · ${r.user}` : ''}` })),
        ...g.slice(0, 6).map((r) => el('div', { class: 'tfail', text: `● ${r.name} · ${r.machine ?? ''}${r.user ? ` · ${r.user}` : ''}` })),
        f.length + g.length > 12 ? el('div', { class: 'muted', text: '…' }) : '');
      tipBox.hidden = false;
      const host = tipBox.parentElement.getBoundingClientRect(), r = col.getBoundingClientRect();
      const left = Math.min(host.width - tipBox.offsetWidth - 4, Math.max(4, r.left - host.left + r.width / 2 - tipBox.offsetWidth / 2));
      tipBox.style.left = `${left}px`; tipBox.style.top = `${Math.max(0, r.top - host.top - tipBox.offsetHeight - 6)}px`;
      hl.setAttribute('x', L + i * slot); hl.setAttribute('height', base + 62 - top);
    };
    col.addEventListener('mouseenter', show); col.addEventListener('click', show);
    svg.addEventListener('mouseleave', () => { tipBox.hidden = true; hl.setAttribute('height', 0); });
    svg.append(col);
  });
  return el('div', { class: 'daycard' }, el('div', { class: 'daywrap' }, svg, tipBox), el('p', { class: 'muted chhint', text: t('insDayHint') }));
}

function renderKpis(more, faults, failures) {
  const hours = more.hourly ?? [], logons = hours.reduce((a, h) => a + h.logons, 0);
  const weighted = hours.filter((h) => h.avgSeconds != null && h.logons > 0), wsum = weighted.reduce((a, h) => a + h.logons, 0);
  const avg = wsum ? Math.round(weighted.reduce((a, h) => a + h.avgSeconds * h.logons, 0) / wsum) : null;
  const peak = hours.reduce((a, h) => (h.logons > (a?.logons ?? 0) ? h : a), null);
  const gs = (state.groups ?? []).filter((g) => g.sessions >= 5), gAvg = gs.length ? Math.round(gs.reduce((a, g) => a + g.avgSeconds * g.sessions, 0) / gs.reduce((a, g) => a + g.sessions, 0)) : null;
  const ms = state.machines ?? [], bad = ms.filter((m) => ['crit', 'warn'].includes(m.health)).length, down = ms.filter((m) => m.health === 'crit').length;
  const tf = new Intl.DateTimeFormat(state.lang, { hour: '2-digit', minute: '2-digit' });
  // the course of the last 24 hours as a small line, and for the logons the change against the 24 hours before (from the 7-day figures)
  const heat = more.heat, sum = (a) => a.reduce((x, y) => x + y, 0);
  const prev = heat?.logons?.length === 168 ? sum(heat.logons.slice(120, 144)) : null, curr = heat?.logons?.length === 168 ? sum(heat.logons.slice(144)) : null;
  const wavg = (arr, w) => { const n = w.reduce((x, y, i) => x + (arr[i] != null ? y : 0), 0); return n ? arr.reduce((x, v, i) => x + (v != null ? v * w[i] : 0), 0) / n : null; };
  const pAvg = heat?.logons?.length === 168 ? wavg(heat.avgSeconds.slice(120, 144), heat.logons.slice(120, 144)) : null, cAvg = heat?.logons?.length === 168 ? wavg(heat.avgSeconds.slice(144), heat.logons.slice(144)) : null;
  const perHour = (list) => hours.map((h) => list.filter((r) => { const x = new Date(r.at).getTime(), a = new Date(h.at).getTime(); return x >= a && x < a + 3600000; }).length);
  const delta = (now, before, worseUp, unit = '') => {
    if (now == null || before == null || before === 0) return '';
    const pct = Math.round(((now - before) / before) * 100);
    if (pct === 0) return el('span', { class: 'kd', text: `= ${t('chVsPrev')}` });
    return el('span', { class: `kd ${worseUp && Math.abs(pct) >= 10 ? (pct > 0 ? 'bad' : 'ok') : ''}`, text: `${pct > 0 ? '▲' : '▼'} ${Math.abs(pct)} % ${t('chVsPrev')}${unit}` });
  };
  const card = (label, value, sub, cls, target, spark, extra) => {
    const b = el('button', { type: 'button', class: `kpi ${cls}` }, el('span', { class: 'kl', text: label }), el('span', { class: 'kv', text: value }), el('span', { class: 'ks', text: sub }), extra || '', spark ? sparkSvg(spark, spark.cls) : '');
    b.addEventListener('click', () => { const x = $(target); if (x?.tagName === 'DETAILS') x.open = true; x?.scrollIntoView({ behavior: 'smooth', block: 'start' }); });
    return b;
  };
  const users = (list) => new Set(list.map((r) => r.user).filter(Boolean)).size, machines = (list) => new Set(list.map((r) => r.machine).filter(Boolean)).size;
  const now = state.sessionsNow ?? { all: 0, disconnected: 0 };
  $('ins-kpi').replaceChildren(
    card(t('insKpiSessions'), String(now.all), now.disconnected ? t('insKpiDisc', { n: now.disconnected }) : '', '', 'ins-f-disc'),
    card(t('insKpiLogons'), String(logons), peak?.logons ? t('insKpiPeak', { time: tf.format(new Date(peak.at)), n: peak.logons }) : '', '', 'ins-day', Object.assign(hours.map((h) => h.logons), { cls: 'cat0' }), delta(curr, prev, false)),
    card(t('insKpiAvg'), avg == null ? '–' : `${avg} s`, gAvg == null ? '' : t('insKpiGroup', { s: gAvg }), avg != null && avg >= (state.quality?.logonWarnSeconds ?? 45) ? 'warn' : '', 'ins-groups', Object.assign(hours.map((h) => h.avgSeconds), { cls: 'cat2' }), delta(cAvg, pAvg, true)),
    card(t('insKpiCrashes'), String(faults.length), faults.length ? t('insKpiOnMachines', { n: machines(faults) }) : '', faults.length ? 'crit' : '', 'ins-crash', Object.assign(perHour(faults), { cls: 'cat4' })),
    card(t('insKpiFailures'), String(failures.length), failures.length ? t('insKpiUsers', { n: users(failures) }) : '', failures.length ? 'warn' : '', 'ins-fail', Object.assign(perHour(failures), { cls: 'cat3' })),
    card(t('insKpiMachines'), `${bad} / ${ms.length}`, down ? t('insKpiUnreg', { n: down }) : '', bad ? 'crit' : '', 'ins-machines-wrap'));
}

// Utilisation, application start times, costs and the timeline of changes (their own request, cached for ten minutes on the server).
async function loadMore() {
  const r = await fetch('api/helpdesk/insights/more', { credentials: 'same-origin' });
  if (!r.ok) { renderToday(null); return; }
  const d = await r.json();
  renderToday(d.today);
  const fill = (id, noneId, heads, rows, make) => {
    const tb = $(id);
    tb.tHead.replaceChildren(el('tr', {}, ...heads.map((k) => el('th', { scope: 'col', text: t(k), ...(state.dict[`${k}Tip`] ?? state.fallback[`${k}Tip`] ? { title: t(`${k}Tip`) } : {}) }))));
    tb.tBodies[0].replaceChildren(...rows.map(make));
    tb.hidden = rows.length === 0;
    $(noneId).hidden = rows.length > 0;
  };
  insMissing(d.failing);
  const [faults, failures] = (await Promise.all([fetchRecords('faults', 24), fetchRecords('failures', 24)])).map((x) => x?.rows ?? []);
  renderKpis(d, faults, failures);
  renderHeat(d);
  renderUsageChart(d.usage);
  renderStartsChart(d.appStarts);
  renderCostsChart(d.costs);
  renderGroups(faults, failures);
  renderStrips(d);
  renderOverlapList(d);
  $('ins-day').replaceChildren(d.hourly?.length ? incidentDayChart(d.hourly, faults, failures) : el('p', { class: 'muted', text: t('insHourlyNone') }));
  const HEALTH = { crit: ['✖', 'state-disconnected'], warn: ['▲', 'state-disconnected'], good: ['✔', 'state-active'] };
  const sec = (ms) => `${(ms / 1000).toFixed(1)} s`;
  fill('ins-usage', 'ins-usage-none', ['colMachine', 'colGroup', 'insCpu', 'insMem', 'colState'], d.usage, (u) => el('tr', {},
    cell(t('colMachine'), u.machine), cell(t('colGroup'), u.group),
    cell(t('insCpu'), el('span', {}, `${u.cpu} % / ${u.peakCpu} % `, shareBar(u.cpu, 100, u.health !== 'good'))),
    cell(t('insMem'), el('span', {}, `${u.memory} % / ${u.peakMemory} % `, shareBar(u.memory, 100, u.health !== 'good'))),
    cell(t('colState'), el('span', { class: HEALTH[u.health][1], text: `${HEALTH[u.health][0]} ${t(u.health === 'good' ? 'insHealthGood' : u.health === 'warn' ? 'insHealthWarn' : 'insHealthCrit')}` }))));
  $('ins-starts-none').textContent = d.appLaunchesRead > 0 ? t('insStartsFew', { n: d.appLaunchesRead }) : t('insStartsNone');
  $('ins-usage-none').textContent = d.usageSamples === 0 ? t('insUsageNone') : t('insUsageNoMatch');
  fill('ins-starts', 'ins-starts-none', ['colApp', 'insStarts', 'insAvgStart', 'insP90Start', 'insSlowOn'], d.appStarts, (a) => el('tr', {},
    cell(t('colApp'), a.name), cell(t('insStarts'), String(a.launches)), cell(t('insAvgStart'), sec(a.avgMs)), cell(t('insP90Start'), sec(a.p90Ms)),
    cell(t('insSlowOn'), a.slowMachine ? `${a.slowMachine} (${sec(a.slowMachineMs)})` : '')));
  const money = (v, cur) => `${new Intl.NumberFormat(state.lang, { minimumFractionDigits: 2, maximumFractionDigits: 2 }).format(v)} ${cur}`.trim();
  fill('ins-costs', 'ins-costs-none', ['colGroup', 'insCompute', 'insStorage', 'insSavings'], d.costs, (c) => el('tr', {},
    cell(t('colGroup'), c.group), cell(t('insCompute'), money(c.compute, c.currency)), cell(t('insStorage'), money(c.storage, c.currency)), cell(t('insSavings'), money(c.savings, c.currency))));
  fill('ins-timeline', 'ins-timeline-none', ['colWhen', 'insWhat', 'insSubject', 'insBy'], d.timeline, (e) => el('tr', {},
    cell(t('colWhen'), fmtTime(e.at)), cell(t('insWhat'), (state.dict[`tl_${e.kind}`] ?? state.fallback[`tl_${e.kind}`]) ? t(`tl_${e.kind}`) : e.kind), cell(t('insSubject'), [e.subject, e.detail].filter(Boolean).join(' · ')), cell(t('insBy'), e.actor ?? '')));
}

// ---------- places of a user ----------
const KIND_ICON = { office: '🏢', home: '🏠', vpn: '🔒', usual: '📍', regular: '🔁', away: '✈', other: '📍' };
const placeName = (p) => (p.city || p.country ? [p.city, p.country].filter(Boolean).join(', ') + (p.network && p.network !== p.city ? ` (${p.network})` : '') : p.network) || t(p.way === 'gateway' ? 'plOutside' : p.internal ? 'plInternal' : 'plUnknown');
const wayText = (way) => t(way === 'gateway' ? 'plViaGateway' : way === 'direct' ? 'plDirect' : 'plWayUnknown');
const placesCache = new Map();
async function userPlaces(sid) {
  let c = placesCache.get(sid);
  if (!c || state.fresh || Date.now() - c.at > 300000) {
    const r = await fetch(`api/helpdesk/users/places?sid=${encodeURIComponent(sid)}`, { credentials: 'same-origin' });
    if (!r.ok && r.status !== 404) return c?.data ?? { failed: true, places: [] };
    c = { at: Date.now(), data: r.ok ? await r.json() : null };
    placesCache.set(sid, c);
  }
  return c.data;
}
function placeList(d) {
  const df = new Intl.DateTimeFormat(state.lang, { dateStyle: 'short', timeStyle: 'short' });
  return el('ul', { class: 'placelist' }, ...d.places.map((p) => el('li', {},
    el('span', { class: 'plicon', 'aria-hidden': 'true', text: p.kind === 'regular' && p.way === 'gateway' ? KIND_ICON.home : KIND_ICON[p.kind] ?? (p.way === 'gateway' ? '🌐' : '•') }),
    el('span', { class: 'grow' }, el('strong', { text: placeName(p) }), p.kind ? el('span', { class: `tag k-${p.kind}`, text: t(p.kind === 'regular' && p.way === 'gateway' ? 'plKind_regularOut' : `plKind_${p.kind}`) }) : '',
      el('small', { class: 'muted', text: [p.source === 'geoip' ? t('geoEstimate') : p.source === 'network' ? t('geoNetwork') : p.source === 'citrix' ? 'Citrix' : '', wayText(p.way), t('plDays', { n: p.days }), p.devices.join(', ')].filter(Boolean).join(' · ') })),
    el('span', { class: 'plwhen', text: p.current ? t('plNow') : df.format(new Date(p.last)) }))));
}
async function loadUserPlaces() {
  const box = $('user-places'), target = state.target;
  if (state.view !== 'hduser' || !target || !state.mapPeriods || state.mapPeriods.length < 2) { box.hidden = true; return; }
  if (box.dataset.sid !== target.sid) { box.hidden = true; box.replaceChildren(); box.dataset.sid = target.sid; }
  const d = await userPlaces(target.sid);
  if (state.view !== 'hduser' || state.target?.sid !== target.sid) return;
  box.hidden = !d;
  if (!d) return;
  const show = el('button', { type: 'button', text: t('mapShowOnMap') });
  show.addEventListener('click', () => { mapState.wantUser = target; showView('map'); });
  const known = d.places.some((p) => p.country);
  box.replaceChildren(el('div', { class: 'section-head' }, el('h2', { id: 'user-places-h', text: t('plTitle', { days: d.days ?? 30 }) }), known ? show : ''),
    d.places.length ? placeList(d) : el('p', { class: 'muted', text: t(d.failed ? 'plFailed' : 'plNone') }),
    d.places.length && !known ? el('p', { class: 'muted chhint', text: t('plNoPlace') }) : '');
}

// ---------- problem reports ----------
const REPORT_KINDS = ['slow', 'disconnect', 'app', 'print', 'sound', 'other'];
function openReport() {
  const live = state.data?.live ?? [];
  $('report-session').replaceChildren(...live.map((s) => el('option', { value: s.uid, text: `${s.resourceName} (${s.machine})` })), el('option', { value: '', text: t('repNoSession') }));
  $('report-kind').replaceChildren(...REPORT_KINDS.map((k) => el('option', { value: k, text: t(`rep_${k}`) })));
  $('report-text').value = '';
  $('report').returnValue = 'cancel';
  $('report').showModal();
}
async function sendReport() {
  setStatus(t('repSending'));
  try {
    const r = await fetch('api/reports', { method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' },
      body: JSON.stringify({ uid: $('report-session').value || null, category: $('report-kind').value, text: $('report-text').value.trim() }) });
    if (r.status === 429) { setStatus(t('repTooMany'), true); return; }
    if (!r.ok) throw new Error(String(r.status));
    setStatus(t('repDone', { id: (await r.json()).number }));
  } catch {
    state.csrf = null;
    setStatus(t('error'), true);
  }
}
let reportPage = 1, reportSeq = 0, reportTimer;
async function loadReports() {
  if (!state.reports) return;
  const seq = ++reportSeq;
  const number = $('rep-number').value.trim();
  const query = new URLSearchParams({ page: reportPage, sort: $('rep-sort').value, number });
  const r = await fetch(`api/helpdesk/reports?${query}`, { credentials: 'same-origin' });
  if (!r.ok) throw new Error(String(r.status));
  const result = await r.json();
  if (seq !== reportSeq) return;
  reportPage = result.page;
  $('rep-prev').disabled = reportPage <= 1;
  $('rep-next').disabled = reportPage >= result.pages;
  $('rep-page').textContent = t('repPage', { page: reportPage, pages: result.pages, n: result.total });
  const card = (x) => {
    const user = el('button', { type: 'button', text: t('insOpenUser'), 'aria-label': `${t('insOpenUser')}: ${x.user}` });
    user.addEventListener('click', () => openUser(x.sid, x.user));
    const ready = !x.doneAt && state.caps.act ? el('button', { type: 'button', text: t('repClose'), 'aria-label': `${t('repClose')}: ${x.user}` }) : '';
    if (ready) ready.addEventListener('click', async () => {
      const dialog = $('rep-finish'), input = $('rep-reason');
      $('rep-finish-title').textContent = `${t('repClose')} · #${x.id.slice(0, 8)} · ${x.user}`;
      $('rep-reason-label').textContent = t(state.reasonRequired ? 'hdReason' : 'hdReasonOptional');
      input.value = '';
      input.required = state.reasonRequired;
      dialog.returnValue = 'cancel';
      dialog.showModal();
      await new Promise(resolve => dialog.addEventListener('close', resolve, { once: true }));
      if (dialog.returnValue !== 'ok') return;
      const reason = input.value.trim();
      if (state.reasonRequired && !reason) { setStatus(t('hdReasonRequired'), true); return; }
      ready.disabled = true;
      try {
        const p = await fetch(`api/helpdesk/reports/${encodeURIComponent(x.id)}/done`, { method: 'POST', credentials: 'same-origin',
          headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' }, body: JSON.stringify({ reason }) });
        if (!p.ok) throw new Error(String(p.status));
        const result = await p.json();
        await loadReports();
        if (result.audited === false) setStatus(t('cfgAuditWarning') + ' · ' + result.operation, true);
      } catch { state.csrf = null; ready.disabled = false; setStatus(t('error'), true); }
    });
    const cancel = x.queued && state.caps.act ? el('button', { type: 'button', text: t('repCancelDelivery') }) : '';
    if (cancel) cancel.onclick = async () => {
      if (!confirm(t('repCancelDelivery') + '?')) return;
      cancel.disabled = true;
      try {
        const response = await fetch('api/helpdesk/reports/' + encodeURIComponent(x.id) + '/cancel-delivery', {
          method: 'POST', headers: { 'X-CSRF-TOKEN': await csrf() }
        });
        if (!response.ok) throw new Error();
        await loadReports();
      } catch { setStatus(t('error'), true); cancel.disabled = false; }
    };
    return el('article', { class: `report${x.doneAt ? ' done' : ''}` },
      el('div', { class: 'section-head' }, el('h4', { text: `#${x.id.slice(0, 8)} · ${t(`rep_${x.category}`)} · ${x.user}` }), el('span', { class: 'muted', text: fmtDate(x.at) })),
      el('small', { text: Object.entries(x.deliverySummary ?? {}).map(([k, n]) => t('repDelivery_' + k) + ' · ' + n).join(' · ') }),
      !x.doneAt && Date.now() - Date.parse(x.at) >= 86400000 ? el('strong', { text: t('repAged') }) : '',
      x.text ? el('p', { class: 'reptext', text: x.text }) : '',
      x.facts.length ? keepOpen(el('details', {}, el('summary', { text: t('repFacts') }), el('dl', { class: 'facts' }, ...x.facts.map((f) => el('div', {}, el('dt', { text: f.key }), el('dd', { text: f.value }))))), `rep:${x.id}`) : '',
      el('div', { class: 'rowactions' }, user, ready, cancel), x.doneAt ? el('small', { class: 'muted', text: t('repDoneBy', { name: x.doneBy ?? '', time: fmtTime(x.doneAt) }) }) : '');
  };
  $('hd-reports').hidden = false;
  $('hd-reports-h').textContent = t('repOpenCount', { n: result.open });
  $('hd-reports-open').replaceChildren(...result.items.map(card));
  $('hd-reports-none').hidden = result.total > 0;
}

// A short history of the user whose sessions are shown (helpdesk): sessions, logon time against the delivery group, failures, reconnects.
const summaryCache = new Map();
async function loadUserSummary() {
  const p = $('user-summary');
  if (state.view !== 'hduser' || !state.target) { p.hidden = true; return; }
  const sid = state.target.sid;
  let s = summaryCache.get(sid);
  if (!s || Date.now() - s.at > 300000) {
    try {
      const r = await fetch(`api/helpdesk/users/summary?sid=${encodeURIComponent(sid)}&days=30`, { credentials: 'same-origin' });
      s = { at: Date.now(), data: r.ok ? await r.json() : null };
    } catch { s = { at: Date.now(), data: null }; }
    summaryCache.set(sid, s);
  }
  if (state.view !== 'hduser' || state.target?.sid !== sid) return;
  const d = s.data;
  p.hidden = !d || d.sessions === 0;
  if (p.hidden) return;
  const sym = { ok: '✔', attention: '▲', poor: '✖' }[d.verdict] ?? '';
  const tile = (label, big, cls, ...more) => el('div', { class: `sumtile ${cls}` }, el('small', { text: label }), el('strong', { text: big }), ...more);
  // the user's average logon time against the group's, as two bars on one scale
  const scale = Math.max(d.avgLogonSeconds ?? 0, d.groupAvgSeconds ?? 0, 1);
  const bar = (label, v, cls) => {
    const w = 140, svg = svgEl('svg', { viewBox: `0 0 ${w} 8`, width: String(w), height: '8', 'aria-hidden': 'true' });
    svg.append(svgEl('rect', { class: `slice ${cls}`, x: '0', y: '0', width: String(Math.max(2, w * v / scale)), height: '8', rx: '2' }));
    return el('div', { class: 'cmpbar' }, el('span', { text: label }), svg, el('span', { text: `${v} s` }));
  };
  const slow = d.groupAvgSeconds != null && d.avgLogonSeconds != null && d.avgLogonSeconds >= d.groupAvgSeconds * 1.5;
  const tiles = [
    tile(t('sumTileSessions'), String(d.sessions), ''),
    d.avgLogonSeconds == null ? null : tile(t('sumTileLogon'), `${d.avgLogonSeconds} s`, slow ? 'bad' : '',
      ...(d.groupAvgSeconds != null ? [bar(t('sumYou'), d.avgLogonSeconds, slow ? 'cat4' : 'cat0'), bar(t('sumGroupShort'), d.groupAvgSeconds, 'cat1')] : [])),
    tile(t('sumTileFailures'), String(d.failures), d.failures > 0 ? (d.failures >= 5 ? 'bad' : 'warn') : 'good'),
    tile(t('sumTileReconnects'), String(d.reconnects), d.reconnects > 0 ? (d.reconnects >= 5 ? 'bad' : 'warn') : 'good'),
  ].filter(Boolean);
  p.className = `usersummary ${d.verdict}`;
  $('user-summary-body').replaceChildren(
    el('p', { class: 'sumverdict' }, el('span', { class: 'sumsym', 'aria-hidden': 'true', text: sym }), el('strong', { text: ` ${t(`sumVerdict_${d.verdict}`)}` }), d.score == null ? '' : el('span', { class: 'muted', text: ` · ${t('sumScore')}: ${d.score}/100` }), el('span', { class: 'muted', text: ` · ${t('sumTitle', { days: d.days })}` })),
    el('div', { class: 'sumtiles' }, ...tiles));
}

// ---------- audit trail (auditor role) ----------
const auditQuery = () => {
  const p = new URLSearchParams({ days: $('a-days').value });
  for (const [id, key] of [['a-actor', 'actor'], ['a-target', 'target'], ['a-action', 'action'], ['a-result', 'result'], ['a-server', 'server'], ['a-q', 'q'], ['a-stream', 'stream']]) {
    const v = $(id).value.trim();
    if (v) p.set(key, v);
  }
  return p.toString();
};

// A short list whose entries fill a filter field when clicked.
function topList(title, items, field) {
  const ul = el('ul');
  for (const i of items) {
    const b = el('button', { type: 'button', text: i.key });
    b.addEventListener('click', () => { $(field).value = i.key; loadAudit(); });
    ul.append(el('li', {}, b, el('span', { text: String(i.n) })));
  }
  return el('div', {}, el('h3', { text: title }), items.length ? ul : el('p', { class: 'muted', text: '–' }));
}

function dayChart(days) {
  const W = 360, H = 120, pad = 18, max = Math.max(1, ...days.map((d) => d.n));
  const svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}`, role: 'img', 'aria-label': t('auditByDay') });
  const bw = days.length ? Math.min(40, (W - pad) / days.length - 4) : 0;
  days.forEach((d, i) => {
    const h = Math.max(1, (H - 2 * pad) * d.n / max), x = pad + i * ((W - pad) / days.length);
    const r = svgEl('rect', { class: 'bar', x: String(x), y: String(H - pad - h), width: String(bw), height: String(h) });
    r.append(Object.assign(svgEl('title'), { textContent: `${d.key}: ${d.n}` }));
    svg.append(r);
    if (days.length <= 10 || i % Math.ceil(days.length / 8) === 0) {
      const tx = svgEl('text', { x: String(x), y: String(H - 4) });
      tx.textContent = d.key.slice(5);
      svg.append(tx);
    }
  });
  return el('div', {}, el('h3', { text: t('auditByDay') }), svg);
}

async function loadAudit() {
  const r = await fetch(`api/audit?${auditQuery()}&limit=300`, { credentials: 'same-origin' });
  if (r.status === 403) { state.caps.audit = false; syncTabs(); showView('mine'); return; }
  if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
  if (!r.ok) throw new Error(String(r.status));
  const d = await r.json();
  $('a-export').href = `api/audit/export.csv?${auditQuery()}`;
  $('a-summary').textContent = t('auditSummary', { n: d.matching, p: d.summary.problems, s: d.sources.length })
    + (d.truncated ? ' ' + t('auditTruncated') : '') + (d.matching > d.events.length ? ' ' + t('auditShown', { n: d.events.length }) : '');
  $('a-charts').replaceChildren(dayChart(d.summary.byDay), topList(t('auditByActor'), d.summary.byActor, 'a-actor'),
    topList(t('auditByAction'), d.summary.byAction, 'a-action'), topList(t('auditByResult'), d.summary.byResult, 'a-result'),
    topList(t('auditByServer'), d.summary.byServer, 'a-server'));
  $('a-events').tHead.replaceChildren(el('tr', {}, ...['colTime', 'colActor', 'colRole', 'auditAction', 'colUser', 'colSession', 'auditResult', 'colTicket', 'colDetail', 'auditServer']
    .map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('a-events').tBodies[0].replaceChildren(...d.events.map((e) => {
    const bad = /^(fail|rejected|denied|error|warning)/i.test(e.result) || e.stream === 'ops' || e.action.startsWith('alert:');
    return el('tr', {},
      cell(t('colTime'), fmtDateMs(e.time)), cell(t('colActor'), e.actor ?? ''), cell(t('colRole'), e.role ?? ''), cell(t('auditAction'), e.action),
      cell(t('colUser'), e.user ?? ''), cell(t('colSession'), e.session ?? ''),
      cell(t('auditResult'), el('span', { class: bad ? 'state-disconnected' : '', text: (bad ? '✖ ' : '') + e.result })),
      cell(t('colTicket'), e.reason ?? ''), cell(t('colDetail'), e.detail ?? ''), cell(t('auditServer'), e.server ?? ''));
  }));
  for (const td of $('a-events').querySelectorAll('td')) td.classList.add('wrap');
  $('a-events').hidden = d.events.length === 0;
  $('a-none').hidden = d.events.length > 0;
  await loadSinks();
}

async function loadSinks() {
  const r = await fetch('api/audit/sinks', { credentials: 'same-origin' });
  if (!r.ok) return;
  const sinks = await r.json();
  $('a-nosinks').hidden = sinks.length > 0;
  $('a-sinks').hidden = sinks.length === 0;
  $('a-sinks').tHead.replaceChildren(el('tr', {}, ...['colName', 'colTarget', 'colResult', 'sinkSent', 'sinkPending'].map((k) => el('th', { scope: 'col', text: t(k) }))));
  $('a-sinks').tBodies[0].replaceChildren(...sinks.map((s) => {
    const failing = s.error && (!s.lastSuccess || new Date(s.lastError) > new Date(s.lastSuccess));
    return el('tr', {},
      cell(t('colName'), `${s.name} (${s.kind})`), cell(t('colTarget'), s.target),
      cell(t('colResult'), el('span', { class: failing ? 'state-disconnected' : '', text: failing ? `✖ ${s.error}` : (s.lastSuccess ? `✔ ${fmtDate(s.lastSuccess)}` : '–') })),
      cell(t('sinkSent'), String(s.sent)), cell(t('sinkPending'), `${Math.round((s.pendingBytes || 0) / 1024)} KB`));
  }));
}

async function verifyAudit() {
  $('a-integrity').textContent = '…';
  const r = await fetch('api/audit/verify?days=30', { credentials: 'same-origin' });
  if (!r.ok) { $('a-integrity').textContent = t('error'); return; }
  const files = await r.json();
  const bad = files.find((f) => !f.ok);
  $('a-integrity').textContent = bad ? `✖ ${t('auditIntegrityBad', { file: bad.file, n: bad.firstBad })}`
    : `✔ ${t('auditIntegrityOk', { n: files.reduce((a, f) => a + f.lines, 0), f: files.length })}`;
}

// ---------- expert details ----------
const GROUP_TITLE = { session: 'groupSession', logon: 'groupLogon', client: 'groupClient', network: 'groupNetwork', machine: 'groupMachine', technical: 'groupTechnical' };
const TABLE_TITLE = { connections: 'tableConnections', failures: 'tableFailures', applications: 'tableApplications', launches: 'tableLaunches', faults: 'tableFaults', gpo: 'tableGpo', appx: 'tableAppx', reconnects: 'tableReconnects', history: 'tableHistory', EndpointMetrics: 'tableEndpoint', ResourceUtilization: 'tableMachine' };
const SVGNS = 'http://www.w3.org/2000/svg';
const svgEl = (tag, attrs = {}) => { const e = document.createElementNS(SVGNS, tag); for (const [k, v] of Object.entries(attrs)) e.setAttribute(k, v); return e; };
const ISO = /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}/;

// Citrix durations are milliseconds; show seconds as well once they are long enough to be hard to read.
function fmtItem(i, group) {
  if (ISO.test(i.value)) return fmtDateMs(i.value);
  if (group === 'network' && i.value === '0' && /Rtt|Latency/i.test(i.key)) return t('qNotMeasured');   // the Monitor writes 0 for "no measurement"
  if (i.unit === 'ms' || (/Duration$/.test(i.key) && /^\d+$/.test(i.value))) {
    const ms = Number(i.value);
    return ms >= 1000 ? `${ms} ms (${fmtMs(ms)})` : `${ms} ms`;
  }
  if (ENUMS[i.key]?.[i.value] && group !== 'network') return `${ENUMS[i.key][i.value]} (${i.value})`;
  return localDecimal(i.unit ? `${i.value} ${i.unit}` : i.value);
}
// numbers of the Monitor that stand for a name (Citrix Monitor OData enumerations, shown with the Citrix term and the number)
const ENUMS = {
  ConnectionState: ['Unknown', 'Connected', 'Disconnected', 'Terminated', 'PreparingSession', 'Active', 'Reconnecting', 'NonBrokeredSession', 'Other', 'Pending'],
  SessionType: ['Desktop', 'Application'],
  CurrentRegistrationState: ['Unknown', 'Registered', 'Unregistered'],
  CurrentPowerState: ['Unknown', 'Unavailable', 'Off', 'On', 'Suspended', 'TurningOn', 'TurningOff', 'Suspending', 'Resuming', 'Unmanaged', 'NotSupported', 'VirtualMachineNotFound'],
};
// "8.7 GB" or "36.2 Mbit/s" with the decimal sign of the chosen language
function localDecimal(text) {
  const sign = new Intl.NumberFormat(state.lang).format(1.1).charAt(1);
  return typeof text === 'string' ? text.replace(/^(\d+)\.(\d+) (KB|MB|GB|TB|kbit\/s|Mbit\/s)$/, `$1${sign}$2 $3`) : text;
}

const isDurationItem = (i) => /Duration$/.test(i.key) && /^\d+(\.\d+)?$/.test(i.value) && i.unit !== 'kbit/s';

// A value cell: durations are colored by rating, and behind the end of a Start/End pair the difference is shown.
function valueNode(i, byKey, group) {
  const text = fmtItem(i, group);
  if (isDurationItem(i)) return rateEl(rateMs(i.key.replace(/Duration$/, ''), Number(i.value)), text);
  const m = /^(.*)EndDate$/.exec(i.key), start = m && byKey.get(`${m[1]}StartDate`);
  if (m && start && ISO.test(i.value) && ISO.test(start.value)) {
    const ms = new Date(i.value) - new Date(start.value);
    if (ms >= 0) return el('span', {}, text, ' ', rateEl(m[1] ? rateMs(m[1], ms) : null, `Δ ${fmtMs(ms)}`, 'delta'));
  }
  // every other timestamp of the group: how long after the start of the logon (or of the session) it happened
  if (ISO.test(i.value) && /Date$/.test(i.key) && !/^(LogOnStart|Start|Created|Modified)Date$/.test(i.key)) {
    const anchor = byKey.get('LogOnStartDate') ?? byKey.get('StartDate');
    const ms = anchor && ISO.test(anchor.value) ? new Date(i.value) - new Date(anchor.value) : -1;
    if (ms >= 0 && ms < 86400000) return el('span', {}, text, ' ', el('span', { class: 'delta', title: t(byKey.has('LogOnStartDate') ? 'deltaSinceLogon' : 'deltaSinceStart'), text: `+${fmtMs(ms)}` }));
  }
  return text;
}

// "IcaRttMS" -> "Ica Rtt MS": Citrix property names are shown as they are, only easier to read.
const fieldLabel = (k) => k.replace(/([a-z0-9])([A-Z])/g, '$1 $2');

function groupBox(g) {
  const dl = el('dl'), byKey = new Map(g.items.map((i) => [i.key, i]));
  const items = [...new Map(g.items.map((i) => [`${i.key}=${i.value}`, i])).values()];
  for (const i of items) dl.append(el('dt', { text: fieldLabel(i.key) }), el('dd', {}, valueNode(i, byKey, g.id)));
  return el('section', { class: 'group' }, el('h3', { text: t(GROUP_TITLE[g.id] ?? g.id) }), dl);
}

// Axis steps that read well: 1, 2, 5 times a power of ten.
function niceMax(v) {
  const p = 10 ** Math.floor(Math.log10(v)), f = v / p;
  return (f <= 1 ? 1 : f <= 2 ? 2 : f <= 5 ? 5 : 10) * p;
}

// Splits a series where the samples are further apart than 3 typical intervals (at least 5 minutes).
function segments(points) {
  const d = points.slice(1).map((p, i) => p[0] - points[i][0]).sort((a, b) => a - b);
  const gap = Math.max(5 * 60000, 3 * (d[Math.floor(d.length / 2)] ?? 0));
  const out = [[]];
  for (const p of points) {
    const cur = out[out.length - 1];
    if (cur.length && p[0] - cur[cur.length - 1][0] > gap) out.push([p]); else cur.push(p);
  }
  return out;
}

const TIME_STEPS_MIN = [1, 2, 5, 10, 15, 30, 60, 120, 180, 360, 720, 1440, 2880, 10080];

// Time ticks on round local times (full hours, quarter hours, midnight) so values can be read at a glance.
function timeTicks(x0, x1, maxTicks) {
  const span = (x1 - x0) / 60000;
  const step = (TIME_STEPS_MIN.find((m) => span / m <= maxTicks) ?? 10080) * 60000;
  const tzMs = new Date(x0).getTimezoneOffset() * 60000;
  const ticks = [];
  for (let x = Math.ceil((x0 - tzMs) / step) * step + tzMs; x <= x1; x += step) ticks.push(x);
  return ticks;
}

// opts.lines: horizontal reference lines [{ y, cls }] (e.g. the warning and critical limit of the traffic light).
function chart(title, series, opts = {}) {
  const W = opts.width ?? 420, H = opts.height ?? 180, L = 46, R = 10, T = 12, B = 24;
  const pts = series.flatMap((s) => s.points);
  const x0 = Math.min(...pts.map((p) => p[0])), x1 = Math.max(...pts.map((p) => p[0]));
  const refs = opts.lines ?? [];
  const yMax = niceMax(Math.max(1, ...pts.map((p) => p[1]), ...refs.map((r) => r.y)));
  const sx = (x) => L + (x1 === x0 ? 0 : (x - x0) / (x1 - x0)) * (W - L - R);
  const sy = (y) => H - B - (y / yMax) * (H - T - B);
  const svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}`, role: 'img', 'aria-label': title });
  const label = (txt, x, y, anchor) => { const e = svgEl('text', { x, y, 'text-anchor': anchor }); e.textContent = txt; return e; };
  const num = new Intl.NumberFormat(state.lang, { notation: 'compact', maximumFractionDigits: 1 });
  const multiDay = x1 - x0 > 20 * 3600000, short = x1 - x0 < 2 * 60000;   // a live curve that just started: minutes alone would repeat
  const tf = new Intl.DateTimeFormat(state.lang, multiDay ? { day: '2-digit', month: '2-digit', hour: '2-digit', minute: '2-digit' } : { hour: '2-digit', minute: '2-digit', ...(short ? { second: '2-digit' } : {}) });
  const full = new Intl.DateTimeFormat(state.lang, { dateStyle: 'short', timeStyle: 'medium' });
  const val = new Intl.NumberFormat(state.lang, { maximumFractionDigits: 1 });

  // whole numbers (a number of sessions) get whole grid lines, not 0.3 and 0.8
  const parts = pts.every((p) => Number.isInteger(p[1])) ? [4, 5, 2, 1].find((n) => yMax % n === 0) ?? 4 : 4;
  for (let i = 0; i <= parts; i++) {
    const y = sy((yMax / parts) * i);
    svg.append(svgEl('line', { class: i === 0 ? 'axis' : 'grid', x1: L, y1: y, x2: W - R, y2: y }), label(num.format((yMax / parts) * i), L - 4, y + 4, 'end'));
  }
  const ticks = short ? [] : timeTicks(x0, x1, 5);
  let labelEnd = -Infinity;   // a time that would run into the one before keeps its grid line but not its text
  ticks.forEach((x) => {
    svg.append(svgEl('line', { class: 'grid', x1: sx(x), y1: T, x2: sx(x), y2: H - B }));
    const anchor = sx(x) < L + 22 ? 'start' : sx(x) > W - R - 22 ? 'end' : 'middle';
    const text = tf.format(x), width = text.length * 5.8, from = sx(x) - (anchor === 'start' ? 0 : anchor === 'end' ? width : width / 2);
    if (from < labelEnd + 4) return;
    labelEnd = from + width;
    svg.append(label(text, sx(x), H - 7, anchor));
  });
  if (!ticks.length) svg.append(label(tf.format(x0), L, H - 7, 'start'), ...(x1 > x0 ? [label(tf.format(x1), W - R, H - 7, 'end')] : []));

  for (const r of refs) {
    svg.append(svgEl('line', { class: `ref ${r.cls}`, x1: L, y1: sy(r.y), x2: W - R, y2: sy(r.y) }));
    svg.append(label(r.label, W - R - 3, sy(r.y) - 3, 'end'));
    svg.lastChild.setAttribute('class', `reflabel ${r.cls}`);
  }

  const legend = el('ul', { class: 'legend' });
  series.forEach((s, n) => {
    // a gap in the samples (value not measured) breaks the line instead of drawing a false connection
    for (const seg of segments(s.points)) {
      if (seg.length === 1) svg.append(svgEl('circle', { class: `pt s${n % 4}`, cx: sx(seg[0][0]), cy: sy(seg[0][1]), r: 2 }));
      else svg.append(svgEl('polyline', { class: `line s${n % 4}`, points: seg.map((p) => `${sx(p[0]).toFixed(1)},${sy(p[1]).toFixed(1)}`).join(' ') }));
    }
    const last = s.points[s.points.length - 1][1];
    legend.append(el('li', { class: `k${n % 4}`, text: `■ ${fieldLabel(s.name)}${s.unit ? ` (${s.unit})` : ''}: ${val.format(last)}` }));
  });

  // Hover (mouse, pen and touch): vertical line, a dot per series and a box with the time and the values.
  const cross = svgEl('line', { class: 'cross', y1: T, y2: H - B, visibility: 'hidden' });
  const dots = series.map((_, n) => svgEl('circle', { class: `dot s${n % 4}`, r: 3.5, visibility: 'hidden' }));
  const hit = svgEl('rect', { class: 'hit', x: L, y: T, width: W - L - R, height: H - T - B });
  svg.append(cross, ...dots, hit);
  const tip = el('div', { class: 'tip', hidden: '' });
  const stat = series.length === 1 && series[0].points.length > 1 ? series[0].points.map((p) => p[1]) : null;   // one sample has no minimum or average
  const stats = stat && el('p', { class: 'muted stats', text: t('chartStats', { min: val.format(Math.min(...stat)), avg: val.format(stat.reduce((a, b) => a + b, 0) / stat.length), max: val.format(Math.max(...stat)), n: stat.length }) });
  const fig = el('figure', { class: 'chart' }, el('h3', { text: title }), svg, legend, stats, tip);
  const hide = () => { cross.setAttribute('visibility', 'hidden'); dots.forEach((d) => d.setAttribute('visibility', 'hidden')); tip.hidden = true; };
  const show = (ev) => {
    const box = svg.getBoundingClientRect();
    if (!box.width) return;
    const x = x0 + ((ev.clientX - box.left) / box.width * W - L) / (W - L - R) * (x1 - x0);
    const near = series.map((s) => s.points.reduce((best, p) => (Math.abs(p[0] - x) < Math.abs(best[0] - x) ? p : best), s.points[0]));
    const at = near.reduce((best, p) => (Math.abs(p[0] - x) < Math.abs(best[0] - x) ? p : best), near[0]);
    cross.setAttribute('x1', sx(at[0])); cross.setAttribute('x2', sx(at[0])); cross.setAttribute('visibility', 'visible');
    near.forEach((p, n) => { dots[n].setAttribute('cx', sx(p[0])); dots[n].setAttribute('cy', sy(p[1])); dots[n].setAttribute('visibility', 'visible'); });
    tip.replaceChildren(el('strong', { text: full.format(at[0]) }),
      ...near.map((p, n) => el('div', { class: `k${n % 4}`, text: `■ ${fieldLabel(series[n].name)}: ${val.format(p[1])}${series[n].unit ? ` ${series[n].unit}` : ''}` })));
    tip.hidden = false;
    const fb = fig.getBoundingClientRect();
    const px = box.left - fb.left + (sx(at[0]) / W) * box.width;
    tip.style.left = `${Math.max(0, Math.min(px + 12, fb.width - tip.offsetWidth))}px`;
    tip.style.top = `${box.top - fb.top + 8}px`;
  };
  for (const type of ['pointermove', 'pointerdown']) hit.addEventListener(type, show);
  hit.addEventListener('pointerleave', hide);
  return fig;
}

// Logon waterfall: one bar per step on a common time axis, so the step that eats the time stands out.
// Bars are colored by rating (green good, blue normal, red slow); the longest measured step gets an outline.
function buildWaterfall(w) {
  if (!w || !w.steps.length) return el('div');
  const stepName = (id) => t(`step${id}`) === `step${id}` ? fieldLabel(id) : t(`step${id}`);
  const R = 190, rowH = 24, T = 8, B = 26, W = 980;
  const indent = 12;   // sub-steps sit a little to the right of their parent
  const L = Math.min(280, Math.max(120, Math.ceil(Math.max(...w.steps.map((s) => stepName(s.id).length + (s.parent ? 2 : 0))) * 6.6) + 16));
  const H = T + w.steps.length * rowH + B;
  const unit = w.totalMs >= 40000 ? 10000 : w.totalMs >= 20000 ? 5000 : w.totalMs >= 8000 ? 2000 : w.totalMs >= 3000 ? 1000 : 500;
  const sx = (ms) => L + (ms / w.totalMs) * (W - L - R);
  const svg = svgEl('svg', { viewBox: `0 0 ${W} ${H}`, role: 'img', 'aria-label': t('waterfallTitle') });
  const text = (txt, x, y, anchor, cls) => { const e = svgEl('text', { x, y, 'text-anchor': anchor, ...(cls ? { class: cls } : {}) }); e.textContent = txt; return e; };
  for (let ms = 0; ms <= w.totalMs; ms += unit) {
    svg.append(svgEl('line', { class: 'grid', x1: sx(ms), y1: T, x2: sx(ms), y2: H - B }), text(fmtMs(ms), sx(ms), H - 8, ms === 0 ? 'start' : 'middle'));
  }
  const measured = w.steps.filter((s) => !s.estimated && s.id !== 'Unaccounted');
  const slowest = (measured.length ? measured : w.steps).reduce((a, b) => (b.durationMs > a.durationMs ? b : a));
  w.steps.forEach((s, i) => {
    const y = T + i * rowH, name = stepName(s.id), rate = s.id === 'Unaccounted' ? null : rateMs(s.id, s.durationMs);
    const pct = Math.round((s.durationMs / w.totalMs) * 100);
    const bar = svgEl('rect', { class: `wbar${rate ? ` r-${rate}` : ''}${s.estimated ? ' est' : ''}${s.id === 'Unaccounted' ? ' gap' : ''}${s === slowest ? ' slow' : ''}`, x: sx(s.startMs), y: y + 4, width: Math.max(2, sx(s.durationMs) - sx(0)), height: rowH - 10, rx: 3 });
    const when = s.startAt ? `\n${fmtDateMs(s.startAt)}${s.endAt ? ` – ${fmtDateMs(s.endAt)}` : ''}` : '';
    const avg = s.avgUserMs ? `\n${t('waterfallAvgUser', { s: fmtMs(s.avgUserMs) })}` : '';
    const tip = svgEl('title'); tip.textContent = `${name}: ${fmtMs(s.durationMs)} (${pct} %), ${t('waterfallAt', { s: fmtMs(s.startMs) })}${rate ? ` – ${t(RATE_WORD[rate])}` : ''}${s.estimated ? ` – ${t('waterfallEstimated')}` : ''}${when}${avg}`;
    bar.append(tip);
    // the comparison with the user's earlier logons: slower or faster by more than a third
    const cmp = s.avgUserMs ? (s.durationMs > s.avgUserMs * 1.33 ? ` ▲ Ø ${fmtMs(s.avgUserMs)}` : s.durationMs < s.avgUserMs * 0.75 ? ` ▼ Ø ${fmtMs(s.avgUserMs)}` : ` ≈ Ø ${fmtMs(s.avgUserMs)}`) : '';
    svg.append(text((s.parent ? '↳ ' : '') + name, L - 8, y + rowH / 2 + 4, 'end', s.parent ? 'wsub' : ''), bar, text(fmtMs(s.durationMs) + cmp, sx(s.startMs + s.durationMs) + 5, y + rowH / 2 + 4, 'start', 'wval'));
  });
  const legend = el('ul', { class: 'legend rates' }, ...['good', 'norm', 'bad'].map((r) => el('li', {}, rateEl(r, t(RATE_WORD[r])))));
  return el('figure', { class: 'chart waterfall' }, el('h3', { text: t('waterfallTitle') }), svg, legend,
    el('p', { class: 'muted', text: t('waterfallSlowest', { name: stepName(slowest.id), s: fmtMs(slowest.durationMs), p: Math.round((slowest.durationMs / w.totalMs) * 100) }) }),
    el('p', { class: 'muted', text: t('waterfallNoRating') }),
    w.steps.some((s) => s.estimated) ? el('p', { class: 'muted', text: t('waterfallEstimated') }) : el('span'));
}

// Endpoint -> gateway -> VDA with the latencies in between, from the connection record and the latest metrics (like the session topology of Director).
// Without a gateway the connection goes straight to the VDA and says so.
function buildTopology(d, s) {
  const all = new Map(d.groups.flatMap((g) => g.items.map((i) => [i.key, i])));
  const v = (k) => all.get(k)?.value;
  const last = (name) => { const sr = d.series.find((x) => x.name === name); return sr ? sr.points[sr.points.length - 1][1] : null; };
  const node = (title, ...lines) => el('div', { class: 'node' }, el('h4', { text: title }), ...lines.filter(Boolean).map((l) => el('small', { text: l })));
  const ms = (x) => `${Math.round(x)} ms`;
  const link = (head, ...parts) => el('div', { class: 'link' }, ...(head ? [el('strong', { text: head })] : []), ...parts.filter(([, x]) => x != null).map(([label, x]) => el('div', { text: `${label}: ${ms(x)}` })));
  // Direct or via a gateway: a gateway shows up as a "connected via" host that is neither the client nor the VDA itself. Without a host name the
  // address decides (a direct connection records the client's own address). A gateway pop (Citrix Cloud) is always a gateway.
  const same = (a, b) => a && b && a.toLowerCase().split('.')[0] === b.toLowerCase().split('.')[0];
  const viaHost = v('ConnectedViaHostName'), viaIp = v('ConnectedViaIPAddress');
  const vdaName = s.machine, vdaIp = v('Machine.IPAddress') ?? v('IPAddress');
  const loopback = (h) => /^(localhost|127\.\d+\.\d+\.\d+|::1)$/i.test((h ?? '').trim());   // a connection from the machine itself is no gateway
  const isClientOrVda = loopback(viaHost) || loopback(viaIp) || (viaHost ? same(viaHost, v('ClientName')) || same(viaHost, vdaName)
    : same(viaIp, v('ClientAddress')) || same(viaIp, v('ClientPublicIP')) || (viaIp && vdaIp && viaIp === vdaIp));
  const direct = !v('GatewayPopName') && (viaHost || viaIp) && isClientOrVda;
  const via = direct ? null : viaHost ?? viaIp;
  const popName = v('GatewayPopName');
  const rtt = last('IcaRttMS'), wan = last('WanLatency'), dc = last('DcLatency'), net = last('IcaLatency');
  const endpoint = [v('ClientName'), v('ClientAddress'), [v('ClientPlatform'), v('ClientVersion')].filter(Boolean).join(' '), [v('ClientLocationCity'), v('ClientLocationCountry')].filter(Boolean).join(', '),
    /\D/.test(v('ClientNetworkInterfaceType') ?? '0') && `${t('topoNetworkType')}: ${v('ClientNetworkInterfaceType')}`, v('ClientISP')];
  if (!endpoint.some(Boolean) && !via) return el('div');
  const nodes = [node(t('topoClient'), ...endpoint)];
  if (via) nodes.push(link(null, [t('topoWan'), wan], [t('topoNetwork'), net]), node(t('topoGateway'), v('ConnectedViaHostName'), v('ConnectedViaIPAddress'), popName && `${t('topoPop')}: ${popName}`), link(null, [t('topoDc'), dc]));
  else nodes.push(link(t('topoDirect'), [t('topoNetwork'), net ?? wan], [t('topoDc'), dc]));
  nodes.push(node(t('topoVda'), s.machine, v('DesktopGroup.Name')));
  const hdx = v('HdxProtocolName') ? `${v('HdxProtocolName')}${v('EdtMtu') ? ` (MTU ${v('EdtMtu')})` : ''}` : v('Protocol');
  const facts = [rtt != null && `ICARTT ${ms(rtt)}`, hdx && `${t('topoProtocol')}: ${hdx}`, all.get('IsSecureIca')?.value === 'true' && t('topoSecure'), /\D/.test(v('WorkspaceType') ?? '0') && v('WorkspaceType'),
    v('LaunchedViaHostName') && `${t('topoLaunched')}: ${v('LaunchedViaHostName')}`].filter(Boolean).join(' · ');
  return el('section', { class: 'group' }, el('h3', { text: t('topoTitle') }), el('div', { class: 'topo' }, ...nodes),
    el('p', { class: 'muted', text: facts }));
}
const ctxMachine = (s) => s.machine;

// sessionHint: in the view of one session say why the curves of the session itself are missing, instead of showing only those of the machines
function buildCharts(series, sessionHint) {
  const is = (re) => (s) => re.test(s.name);
  const bw = series.filter(is(/Bandwidth/i));
  const dc = series.filter(is(/^(Dc|Server)/i));
  const net = series.filter((s) => /Latency|Rtt/i.test(s.name) && !/^(Dc|Server)/i.test(s.name) && !/Bandwidth/i.test(s.name));
  const ep = series.filter(is(/^Endpoint\./)), vda = series.filter(is(/^Vda\./));
  const strip = (list, re) => list.map((x) => ({ ...x, name: x.name.replace(re, '') }));
  const used = new Set([...bw, ...dc, ...net, ...ep, ...vda]);
  const more = series.filter((s) => !used.has(s));
  const box = el('div', { class: 'charts' });
  const bwAvail = bw.filter(is(/Available/i)), bwUsed = bw.filter((x) => !bwAvail.includes(x));
  const Q = state.quality;
  // the limits of the traffic light as reference lines, so a curve can be judged at a glance
  const rttLines = Q && net.some(is(/Rtt/i)) ? [{ y: Q.rttWarnMs, cls: 'warn', label: `${t('healthWarning')} ${Q.rttWarnMs} ms` }, { y: Q.rttCritMs, cls: 'crit', label: `${t('healthCritical')} ${Q.rttCritMs} ms` }] : [];
  const epCpu = strip(ep.filter(is(/Percent/i)), /^Endpoint\./), epNet = strip(ep.filter(is(/Throughput|Wifi/i)), /^Endpoint\./);
  const vdaLoad = strip(vda.filter(is(/Percent/i)), /^Vda\./), vdaSessions = strip(vda.filter(is(/SessionCount/i)), /^Vda\./);
  for (const [title, list, lines] of [[t('chartNetwork'), net, rttLines], [t('chartBandwidth'), bwUsed], [t('chartBandwidthAvail'), bwAvail], [t('chartDatacenter'), dc],
    [t('chartEndpointLoad'), epCpu], [t('chartEndpointNet'), epNet], [t('chartVdaLoad'), vdaLoad], [t('chartVdaSessions'), vdaSessions]])
    if (list.length) box.append(chart(title, list.slice(0, 4), { lines }));
    // in the view of one session every curve of the session has its place: without values it says so instead of silently missing
    else if (sessionHint && ![t('chartVdaLoad'), t('chartVdaSessions')].includes(title))
      box.append(el('figure', { class: 'chart empty' }, el('h3', { text: title }), el('p', { class: 'muted', text: t('chartEmpty') })));
  const out = [box.childElementCount ? box : el('p', { class: 'muted', text: t('chartNoData') })];
  if (sessionHint && !net.length && !bw.length && !dc.length) out.unshift(el('p', { class: 'muted', text: t('chartNoSession') }));
  if (more.length) {
    const rest = el('div', { class: 'charts' });
    for (const s of more.slice(0, 12)) rest.append(chart(fieldLabel(s.name), [s]));
    out.push(el('details', { class: 'morecharts' }, el('summary', { text: `${t('chartMore')} (${Math.min(more.length, 12)})` }), rest));
  }
  return el('div', {}, ...out);
}

// ---------- why a traffic light is what it is ----------
const rateValue = (v, warn, crit, higher) => v == null ? 'unknown' : higher ? (v >= crit ? 'critical' : v >= warn ? 'warning' : 'good') : (v <= crit ? 'critical' : v <= warn ? 'warning' : 'good');
const healthWord = (h) => t('health' + h[0].toUpperCase() + h.slice(1));

// The logon time of this session against the delivery group's last 7 days (helpdesk only; the group statistics need the Monitor).
function buildGroupLogon(s) {
  const p = el('p', { class: 'muted grouplogon', hidden: 'hidden' });
  if (!state.helpdesk || !s.deliveryGroup || !s.quality?.logonSeconds) return p;
  fetch(`api/helpdesk/insights/group?name=${encodeURIComponent(s.deliveryGroup)}`, { credentials: 'same-origin' })
    .then((r) => (r.ok ? r.json() : null))
    .then((g) => {
      if (!g || g.sessions < 3) return;
      const own = s.quality.logonSeconds, rel = own > g.avgSeconds * 1.33 ? '▲' : own < g.avgSeconds * 0.75 ? '▼' : '≈';
      p.textContent = t('logonCompare', { own, group: s.deliveryGroup, avg: g.avgSeconds, median: g.medianSeconds, p90: g.p90Seconds, rel });
      p.hidden = false;
    }).catch(() => {});
  return p;
}

// Counts of connections, connection failures and automatic reconnects of the session: how stable the connection was.
function buildStability(d) {
  const n = (id) => d.tables.find((x) => x.id === id)?.rows.length;
  const parts = [['stabConnections', n('connections')], ['stabFailures', n('failures')], ['stabReconnects', n('reconnects')]];
  if (parts.every(([, c]) => c == null)) return el('div');
  const bad = (n('failures') ?? 0) + (n('reconnects') ?? 0) > 0;
  return el('section', { class: 'group' }, el('h3', { text: t('stabTitle') }),
    el('ul', { class: 'legend' }, ...parts.map(([k, c]) => el('li', {}, `${t(k)}: `, el('strong', { text: String(c ?? 0) })))),
    el('p', { class: bad ? 'state-disconnected' : 'muted', text: t(bad ? 'stabUnstable' : 'stabStable') }));
}

function buildQuality(s, vda = null) {
  const Q = state.quality;
  if (!Q) return el('div');
  // the Monitor stays the source; only a latency it does not know comes from the live reading of the VDA
  const fromVda = s.quality.icaRttMs == null && vda?.rttMs != null;
  const q = fromVda ? { ...s.quality, icaRttMs: vda.rttMs, frontend: s.quality.frontend === 'unknown' ? rttHealth(vda.rttMs) : s.quality.frontend } : s.quality;
  const num = new Intl.NumberFormat(state.lang, { maximumFractionDigits: 1 });
  const sides = [
    ['qualityClient', q.frontend, 'client', [
      { label: t('metricRtt'), v: q.icaRttMs, text: (v) => `${num.format(v)} ms${fromVda ? ` (${t('liveTag')})` : ''}`, health: rateValue(q.icaRttMs, Q.rttWarnMs, Q.rttCritMs, true),
        rule: t('ruleHigher', { warn: `${Q.rttWarnMs} ms`, crit: `${Q.rttCritMs} ms` }) },
      { label: t('metricBandwidth'), v: q.bandwidthKbps, text: (v) => `${num.format(v / 1000)} Mbit/s`, health: rateValue(q.bandwidthKbps, Q.bandwidthWarnKbps, Q.bandwidthCritKbps, false),
        rule: t('ruleLower', { warn: `${num.format(Q.bandwidthWarnKbps / 1000)} Mbit/s`, crit: `${num.format(Q.bandwidthCritKbps / 1000)} Mbit/s` }) },
    ]],
    ['qualityBackend', q.backend, 'backend', [
      { label: t('metricLogon'), v: q.logonSeconds, text: (v) => fmtMs(v * 1000), health: rateValue(q.logonSeconds, Q.logonWarnSeconds, Q.logonCritSeconds, true),
        rule: t('ruleHigher', { warn: fmtMs(Q.logonWarnSeconds * 1000), crit: fmtMs(Q.logonCritSeconds * 1000) }) },
      ...(q.loadIndex != null ? [{ label: t('metricLoad'), v: q.loadIndex, text: (v) => num.format(v), health: rateValue(q.loadIndex, Q.loadWarn, Q.loadCrit, true),
        rule: t('ruleHigher', { warn: String(Q.loadWarn), crit: String(Q.loadCrit) }) }] : []),
    ]],
  ];
  const box = el('section', { class: 'group quality' }, el('h3', { text: t('qTitle') }), el('p', { class: 'muted', text: t('qIntro') }));
  for (const [titleKey, health, kind, rows] of sides) {
    const bad = rows.filter((r) => r.health === 'warning' || r.health === 'critical');
    let why;
    if (health === 'unknown') {
      why = t(s.state === 'ended' && kind === 'client' ? 'qUnknownEnded' : kind === 'client' ? 'qUnknownClient' : 'qUnknownBackend');
      if (kind === 'client' && s.state !== 'ended' && state.processes) why += ` ${t('qSeeHdx')}`;
    } else if (bad.length) why = t('qCause', { list: bad.map((r) => `${r.label} ${r.text(r.v)} (${healthWord(r.health)})`).join('; ') });
    else why = t('qAllGood');
    if (kind === 'client' && fromVda) why += ` ${t('qFromVda')}`;
    const hint = [];
    if (kind === 'client' && (health === 'warning' || health === 'critical')) hint.push(t(q.icaRttMs != null && q.icaRttMs >= Q.rttWarnMs ? 'hintClientRtt' : 'hintClientBw'));
    if (kind === 'backend' && (health === 'warning' || health === 'critical')) hint.push(t(q.loadIndex != null && q.loadIndex >= Q.loadWarn ? 'hintBackendLoad' : 'hintBackendLogon'));
    const table = el('table', { class: 'smalltable qtable' },
      el('thead', {}, el('tr', {}, ...['qMetric', 'qValue', 'qRating', 'qRule'].map((k) => el('th', { scope: 'col', text: t(k) })))),
      el('tbody', {}, ...rows.map((r) => el('tr', {},
        el('td', { 'data-label': t('qMetric'), text: r.label }),
        el('td', { 'data-label': t('qValue'), text: r.v != null ? r.text(r.v) : t('qNotMeasured') }),
        el('td', { 'data-label': t('qRating') }, el('span', { class: `badge h-${r.health}` }, el('span', { class: 'dot', 'aria-hidden': 'true', text: SYMBOL[r.health] }), el('span', { text: healthWord(r.health) }))),
        el('td', { 'data-label': t('qRule'), class: 'muted', text: r.rule })))));
    const reading = kind === 'client' && vda ? el('p', { class: 'muted', text: t('liveNow', { time: liveTime(vda), values: liveValues(vda) }) }) : null;
    const measured = kind === 'client' && q.measuredAt
      ? el('p', { class: 'muted', text: t('qMeasuredAt', { time: fmtDate(q.measuredAt), age: fmtDur(Math.max(0, Math.round((Date.now() - new Date(q.measuredAt)) / 1000))) }) }) : null;
    box.append(el('div', { class: 'qside' },
      el('h4', {}, el('span', { class: `badge h-${health}` }, el('span', { class: 'dot', 'aria-hidden': 'true', text: SYMBOL[health] }), el('span', { text: `${t(titleKey)}: ${healthWord(health)}` }))),
      el('p', { text: why }), ...hint.map((h) => el('p', { class: 'muted', text: h })), table, ...[measured, reading].filter(Boolean)));
  }
  box.append(el('p', { class: 'muted', text: t('qNote') }));
  return box;
}

// Tabs of the details dialog: the page stays short and a section is one click away.
function buildTabs(defs, first) {
  const nav = el('div', { class: 'tabbar', role: 'tablist' }), body = el('div');
  const buttons = [];
  const select = (id, focus = false) => defs.forEach((d, n) => {
    const on = d.id === id;
    buttons[n].setAttribute('aria-selected', String(on));
    buttons[n].tabIndex = on ? 0 : -1;
    d.panel.hidden = !on;
    if (on && focus) buttons[n].focus();
  });
  defs.forEach((d, n) => {
    d.panel = el('div', { role: 'tabpanel', id: `dp-${d.id}`, 'aria-labelledby': `dt-${d.id}`, tabindex: '0' }, d.node);
    const b = el('button', { type: 'button', role: 'tab', id: `dt-${d.id}`, 'aria-controls': `dp-${d.id}`, text: d.label });
    b.addEventListener('click', () => select(d.id));
    b.addEventListener('keydown', (e) => {
      const step = e.key === 'ArrowRight' ? 1 : e.key === 'ArrowLeft' ? -1 : 0;
      if (step) { e.preventDefault(); select(defs[(n + step + defs.length) % defs.length].id, true); }
    });
    buttons.push(b);
    nav.append(b);
    body.append(d.panel);
  });
  select(defs.some((d) => d.id === first) ? first : defs[0].id);
  return [nav, body];
}

function detailTable(tb) {
  const cols = [...new Set(tb.rows.flatMap((r) => r.map((i) => i.key)))].filter((k) => !/(Id|Key)$/.test(k)).slice(0, 12);
  const table = el('table', { class: 'smalltable' });
  table.append(el('caption', { class: 'sr', text: t(TABLE_TITLE[tb.id] ?? tb.id) }),
    el('thead', {}, el('tr', {}, ...cols.map((c) => el('th', { scope: 'col', text: fieldLabel(c) })))),
    el('tbody', {}, ...tb.rows.map((r) => el('tr', {}, ...cols.map((c) => {
      const i = r.find((x) => x.key === c);
      return el('td', { 'data-label': fieldLabel(c), text: i ? fmtItem(i) : '' });
    })))));
  return el('section', {}, el('h3', { text: t(TABLE_TITLE[tb.id] ?? tb.id) }), el('div', { class: 'table-wrap' }, table));
}

// ---------- profile type and size (read on the VDA, on demand) ----------
const fmtMb = (mb) => mb == null ? '–' : mb >= 1024 ? `${new Intl.NumberFormat(state.lang, { maximumFractionDigits: 1 }).format(mb / 1024)} GB` : `${mb} MB`;
const folderName = (path) => path.replaceAll('(files)', t('profileLooseFiles'));
const PROFILE_TYPE = { Local: 'profileTypeLocal', Roaming: 'profileTypeRoaming', 'Citrix UPM': 'profileTypeUpm', FSLogix: 'profileTypeFslogix' };

function profileRows(p) {
  const rows = [[t('profileType'), t(PROFILE_TYPE[p.type] ?? 'profileTypeLocal')], [t('profileLoaded'), t(p.loaded ? 'yes' : 'no')]];
  if (p.localPath) rows.push([t('profilePath'), p.localPath]);
  if (p.storePath) rows.push([t('profileStore'), p.storePath]);
  if (p.container) rows.push([t('profileContainer'), p.container]);
  if (p.containerMb != null) rows.push([t('profileContainerSize'), p.containerMaxMb ? `${fmtMb(p.containerMb)} / ${fmtMb(p.containerMaxMb)}` : fmtMb(p.containerMb)]);
  if (p.sizeMb != null) rows.push([t('profileSize'), `${fmtMb(p.sizeMb)}${p.sizePartial ? ` ${t('profilePartial')}` : ''}`]);
  const top = p.tree.filter((n) => !n.path.includes('\\')).slice(0, 5);
  if (top.length) rows.push([t('profileTop'), top.map((f) => `${folderName(f.path)} ${fmtMb(f.mb)}`).join(', ')]);
  if (p.redirected.length) rows.push([t('profileRedirected'), p.redirected.map((r) => r.name).join(', ')]);
  else if (p.type !== 'Local') rows.push([t('profileRedirected'), t('profileNoneFound')]);
  const flags = [p.temporary && t('profileTemporary'), p.mandatory && t('profileMandatory')].filter(Boolean);
  if (flags.length) rows.push([t('profileNotes'), flags.join('; ')]);
  return rows;
}

// Folder tree like a disk analyzer: nested, largest first, with a bar for the share of the whole profile.
function profileTree(p) {
  const total = Math.max(1, p.sizeMb || 1);
  const set = new Map(p.tree.map((n) => [n.path.toLowerCase(), { ...n, kids: [] }]));
  const roots = [];
  for (const n of set.values()) {
    const parts = n.path.split('\\');
    let parent = null;
    for (let i = parts.length - 1; i > 0 && !parent; i--) parent = set.get(parts.slice(0, i).join('\\').toLowerCase());
    (parent ? parent.kids : roots).push(n);
  }
  const row = (n) => {
    const line = el('span', { class: 'tnode' }, el('span', { class: 'tname', text: folderName(n.path.split('\\').pop()) }),
      el('progress', { value: n.mb, max: total, 'aria-label': `${folderName(n.path)} ${fmtMb(n.mb)}` }), el('span', { class: 'tsize', text: fmtMb(n.mb) }));
    if (!n.kids.length) return el('div', { class: 'tleaf' }, line);
    n.kids.sort((a, b) => b.mb - a.mb);
    return el('details', {}, el('summary', {}, line), ...n.kids.map(row));
  };
  roots.sort((a, b) => b.mb - a.mb);
  return roots.map(row);
}

function profileHints(p, d) {
  const hints = [...p.hints];
  const step = d?.waterfall?.steps.find((s) => s.id === 'ProfileLoad' && !s.estimated);
  if (step && step.durationMs >= 20000)
    hints.push({ id: 'profileLoadSlow', level: 'warn', args: { s: Math.round(step.durationMs / 1000), p: Math.round((step.durationMs / d.waterfall.totalMs) * 100) } });
  const order = { crit: 0, warn: 1, info: 2 };
  return hints.sort((a, b) => order[a.level] - order[b.level]).map((h) => el('li', { class: `finding ${h.level}` }, el('span', { class: 'dot', 'aria-hidden': 'true', text: h.level === 'info' ? 'ℹ' : h.level === 'warn' ? '▲' : '✖' }),
    el('span', { text: t(`hint_${h.id}`, localSizes(h.args ?? {})) })));
}
// sizes arrive as "8.7 GB": written with the decimal sign of the chosen language
const localSizes = (args) => Object.fromEntries(Object.entries(args).map(([k, v]) => [k, localDecimal(v)]));

function profileConfig(p) {
  const parts = [];
  if (p.settings.length) parts.push(el('h4', { text: t('profileSettings') }), el('dl', {}, ...p.settings.flatMap((s) => [el('dt', { text: `${s.source}: ${s.name}` }), el('dd', { text: s.value })])));
  if (p.exclusions.length) parts.push(el('h4', { text: t('profileExclusions') }), el('ul', {}, ...p.exclusions.map((x) => el('li', { text: `${x.item}  (${x.source})` }))));
  if (p.redirected.length) parts.push(el('h4', { text: t('profileRedirected') }), el('dl', {}, ...p.redirected.flatMap((r) => [el('dt', { text: r.name }), el('dd', { text: r.target })])));
  return parts.length ? el('details', { class: 'pconfig' }, el('summary', { text: t('profileConfig') }), ...parts) : null;
}

function renderProfile(ctx, out) {
  const p = ctx.profile;
  const dl = el('dl');
  for (const [k, v] of profileRows(p)) dl.append(el('dt', { text: k }), el('dd', { text: v }));
  const hints = profileHints(p, ctx.d);
  out.replaceChildren(...[dl,
    hints.length ? el('ul', { class: 'hints' }, ...hints) : null,
    p.tree.length ? el('div', { class: 'ptree' }, el('h4', { text: t('profileTree') }), ...profileTree(p)) : null,
    p.files.length ? el('div', { class: 'pfiles' }, el('h4', { text: t('profileFiles') }),
      ...p.files.map((f) => el('div', { class: 'tleaf' }, el('span', { class: 'tnode' }, el('span', { class: 'tname', text: f.path.split('\\').pop(), title: f.path }),
        el('span', { class: 'tpath', text: f.path }), el('span', { class: 'tsize', text: fmtMb(f.mb) }))))) : null,
    profileConfig(p)].filter(Boolean));
}

function buildProfileSection(ctx) {
  const out = el('div'), btn = el('button', { type: 'button', text: t('profileScan') });
  btn.addEventListener('click', async () => {
    if (state.view === 'hduser' && state.reasonRequired && !$('reason').value.trim()) { out.replaceChildren(el('p', { class: 'muted', text: t('hdReasonFirst') })); return; }
    btn.disabled = true;
    out.replaceChildren(el('p', { class: 'muted', text: t('profileScanning') }));
    try {
      const hd = state.view === 'hduser';
      const r = await fetch(hd ? `api/helpdesk/sessions/${encodeURIComponent(ctx.s.uid)}/profile?sid=${encodeURIComponent(state.target.sid)}&reason=${encodeURIComponent($('reason').value.trim())}` : `api/sessions/${encodeURIComponent(ctx.s.uid)}/profile`,
        { credentials: 'same-origin' });
      if (state.detailsCtx !== ctx) return;
      if (r.status === 429) { out.replaceChildren(el('p', { class: 'muted', text: t('rateLimited') })); return; }
      if (!r.ok) { out.replaceChildren(el('p', { class: 'muted', text: t(r.status === 503 ? 'profileUnavailable' : r.status === 403 ? 'noRight' : 'error') })); return; }
      ctx.profile = await r.json();
      renderProfile(ctx, out);
    } catch { out.replaceChildren(el('p', { class: 'muted', text: t('error') })); }
    finally { btn.disabled = false; }
  });
  return el('section', { class: 'group profile' }, el('h3', { text: t('profileTitle') }), el('p', { class: 'muted', text: t('profileHint') }), btn, out);
}

// Citrix policy values in force in the session (read on the VDA, helpdesk level 3).
function buildPolicySection(ctx) {
  const out = el('div'), btn = el('button', { type: 'button', text: t('policiesRead') });
  btn.addEventListener('click', async () => {
    if (state.reasonRequired && !$('reason').value.trim()) { out.replaceChildren(el('p', { class: 'muted', text: t('hdReasonFirst') })); return; }
    btn.disabled = true;
    out.replaceChildren(el('p', { class: 'muted', text: t('profileScanning') }));
    try {
      const r = await fetch(`api/helpdesk/sessions/${encodeURIComponent(ctx.s.uid)}/policies?sid=${encodeURIComponent(state.target.sid)}&reason=${encodeURIComponent($('reason').value.trim())}`, { credentials: 'same-origin' });
      if (state.detailsCtx !== ctx) return;
      if (!r.ok) { out.replaceChildren(el('p', { class: 'muted', text: t(r.status === 503 ? 'profileUnavailable' : r.status === 403 ? 'noRight' : 'error') })); return; }
      const rows = (await r.json()).entries;
      const filter = el('input', { type: 'search', autocomplete: 'off', placeholder: t('policiesFilterPh'), 'aria-label': t('filter') });
      const body = el('tbody');
      const draw = () => {
        const f = filter.value.trim().toLowerCase();
        body.replaceChildren(...rows.filter((e) => !f || `${e.path} ${e.name} ${e.value}`.toLowerCase().includes(f)).map((e) => el('tr', {},
          cell(t('colPath'), e.path || '–'), cell(t('colName'), e.name), cell(t('colValue'), e.value))));
      };
      filter.addEventListener('input', draw);
      draw();
      out.replaceChildren(rows.length ? el('div', {}, el('p', { class: 'muted', text: t('policiesNote') }), filter,
        el('div', { class: 'table-wrap' }, el('table', { class: 'smalltable' }, el('thead', {}, el('tr', {}, ...['colPath', 'colName', 'colValue'].map((k) => el('th', { scope: 'col', text: t(k) })))), body)))
        : el('p', { class: 'muted', text: t('policiesNone') }));
    } catch { out.replaceChildren(el('p', { class: 'muted', text: t('error') })); }
    finally { btn.disabled = false; }
  });
  return el('section', { class: 'group profile' }, el('h3', { text: t('policiesTitle') }), el('p', { class: 'muted', text: t('policiesHint') }), btn, out);
}

// ---------- HDX: channels from the policies, live values of the VDA, measurements of the Monitor ----------
const HDX_IDS = ['drive', 'clipboard', 'printing', 'audio', 'usb', 'graphics', 'network'];
const HDX_COUNTER = { drive: /Drive/i, clipboard: /Clipboard/i, printing: /Printer/i, audio: /Audio/i, usb: /USB/i, graphics: /Thinwire|Graphics|Framehawk|Display/i };
const HDX_GLYPH = { allowed: '✔', limited: '▲', blocked: '✖', configured: 'ℹ', unknown: '?' };
const fmtBps = (bps) => (bps >= 1e6 ? localDecimal(`${(bps / 1e6).toFixed(1)} Mbit/s`) : `${Math.round(bps / 1e3)} kbit/s`);
// the counters of the VDA, read as bits per second; line speed and "available" counters are not use
const hdxUse = (live, re) => (live?.counters ?? []).filter((c) => /Bandwidth/i.test(c.name) && !/Available|Line Speed/i.test(c.name) && re.test(c.name)).reduce((a, c) => a + c.value, 0);

function hdxMetric(label, value, more) { return el('div', { class: 'hdxmetric' }, el('span', { class: 'muted', text: label }), el('b', { text: value }), more ? el('small', { class: 'muted', text: more }) : null); }

// policy names of switched-off sub-functions in words; unknown ones stay as the VDA names them
const HDX_OFF = [[/^(Network|Remote)Drives?$/i, 'network'], [/^FixedDrives?$/i, 'fixed'], [/^(Floppy|Removable)Drives?$/i, 'removable'], [/^CD-?ROMDrives?$/i, 'cdrom']];
const hdxOffText = (names) => names.map((n) => { const m = HDX_OFF.find(([re]) => re.test(n)); return m ? t(`hdxOff_${m[1]}`) : n; }).join(', ');

// the same device name several times (microphone and speaker of one headset) is one line with a count; "OK" says nothing and is left out
function hdxDeviceLines(list) {
  const seen = new Map();
  for (const d of list) {
    const detail = (d.detail ?? '').replace(/(^| [·/] )OK$/, '');
    const text = detail ? `${d.name} · ${detail}` : d.name;
    seen.set(text, (seen.get(text) ?? 0) + 1);
  }
  return [...seen].map(([text, n]) => el('li', { text: n > 1 ? `${text} (${n}×)` : text }));
}

function hdxDriveList(drives) {
  return el('ul', {}, ...drives.map((d) => el('li', {}, d.letter ? el('b', { text: `${d.letter} ` }) : null, el('span', { text: d.path }),
    d.type ? el('small', { class: 'muted', text: ` · ${t(`hdxType_${d.type}`)}` }) : null,
    d.fromProfile ? el('small', { class: 'muted', text: ` · ${t('hdxFromProfile')}` }) : null)));
}

function renderHdx(ctx, v, out) {
  const live = v.live, helpdesk = state.view === 'hduser';
  const q = ctx.s.quality ?? {};
  const find = (re) => live?.counters.find((c) => re.test(c.name))?.value;
  const proto = (ctx.d?.groups ?? []).flatMap((g) => g.items).filter((i) => /^(hdxprotocol|protocol|transport|encryptionlevel|encryptionprotocol)$/i.test(i.key) && !/^\d{4}-\d\d-\d\d/.test(i.value)).slice(0, 2).map((i) => i.value).join(' · ');
  const rtt = q.icaRttMs ?? find(/Latency - Session Average/i);
  const clientBits = [ctx.s.clientName, ctx.s.clientAddress, ctx.s.clientPlatform, ctx.s.clientVersion].filter(Boolean);
  const metrics = el('div', { class: 'hdxmetrics' },
    clientBits.length ? hdxMetric(t('hdxClient'), clientBits[0], clientBits.slice(1).join(' · ')) : null,
    proto ? hdxMetric(t('hdxProtocol'), proto) : null,
    rtt != null ? hdxMetric(t('hdxRtt'), `${Math.round(rtt)} ms`) : null,
    q.bandwidthKbps != null ? hdxMetric(t('hdxBwFree'), fmtBps(q.bandwidthKbps * 1000)) : null,
    find(/^Output Session Bandwidth/i) != null ? hdxMetric(t('hdxBwUsed'), fmtBps(find(/^Output Session Bandwidth/i))) : null,
    find(/Output Session Line Speed/i) ? hdxMetric(t('hdxLine'), fmtBps(find(/Output Session Line Speed/i))) : null);

  const total = Math.max(1, hdxUse(live, /Session/i) || HDX_IDS.reduce((a, id) => a + (HDX_COUNTER[id] ? hdxUse(live, HDX_COUNTER[id]) : 0), 0));
  const tiles = v.channels.map((c) => {
    const use = HDX_COUNTER[c.id] && live ? hdxUse(live, HDX_COUNTER[c.id]) : null;
    const mode = c.state === 'blocked' ? t('hdxMode_off') : c.mode && c.state !== 'allowed' ? t(`hdxMode_${c.mode}`, { off: hdxOffText(c.off ?? []) }) : '';
    return el('div', { class: `hdxtile st-${c.state}` },
      el('h4', {}, el('span', { text: t(`hdxCh_${c.id}`) }), el('span', { class: `hdxchip ${c.state}`, text: `${HDX_GLYPH[c.state]} ${t(`hdxState_${c.state}`)}` })),
      el('p', { class: 'muted', text: [mode, c.state === 'unknown' ? t('hdxDefault') : '', c.state === 'configured' ? c.policies.filter((p) => p.value !== '<binary>').slice(0, 2).map((p) => `${p.name} = ${p.value}`).join(' · ') || t('hdxByPolicy') : ''].filter(Boolean).join(' · ') || ' ' }),
      use != null && use >= 1000 ? el('div', { class: 'hdxuse' }, el('div', { class: 'hdxbar', role: 'img', 'aria-label': fmtBps(use) }, el('i', { style: `width:${Math.min(100, Math.max(2, Math.round((use / Math.max(total, use)) * 100)))}%` })), el('small', { class: 'muted', text: fmtBps(use) })) : null,
      helpdesk && c.policies.length ? el('details', {}, el('summary', { text: t('hdxPolicies', { n: c.policies.length }) }),
        el('ul', { class: 'hdxpol' }, ...c.policies.map((p) => el('li', { text: `${p.name} = ${p.value}` })))) : null);
  });

  const order = { crit: 0, warn: 1, info: 2 };
  const hints = [...v.hints].sort((a, b) => order[a.level] - order[b.level]).map((h) => {
    const args = { ...(h.args ?? {}) };
    if (args.channel) args.channel = t(`hdxCh_${args.channel}`);
    if (args.mode) args.mode = t(`hdxMode_${args.mode}`, { off: hdxOffText((args.off ?? '').split(', ')) });
    return el('li', { class: `finding ${h.level}` }, el('span', { class: 'dot', 'aria-hidden': 'true', text: h.level === 'info' ? 'ℹ' : '▲' }), el('span', { text: t(`hdxHint_${h.id}`, args) }));
  });

  const extra = [];
  if (!live) extra.push(el('p', { class: 'muted', text: t('hdxNoLive') }));
  else {
    if (v.liveNote === 'nocounters') extra.push(el('p', { class: 'muted', text: t('hdxNoCounters') }));
    extra.push(el('h4', { text: t('hdxPrinters') }), live.printers.length
      ? el('ul', {}, ...live.printers.map((p) => el('li', { text: `${p.name}${p.driver ? ` · ${p.driver}` : ''}${p.default ? ` · ${t('hdxDefaultPrinter')}` : ''}` })))
      : el('p', { class: 'muted', text: t('hdxNone') }));
    const network = v.drives.filter((d) => d.kind !== 'client'), client = v.drives.filter((d) => d.kind === 'client');
    const driveState = v.channels.find((c) => c.id === 'drive')?.state;
    extra.push(el('h4', { text: t('hdxDrives') }), network.length ? hdxDriveList(network) : el('p', { class: 'muted', text: t('hdxNone') }),
      el('h4', { text: t('hdxClientDrives') }), client.length ? hdxDriveList(client) : el('p', { class: 'muted', text: t(driveState === 'blocked' ? 'hdxClientDrivesOff' : 'hdxClientDrivesUnknown') }));
    const kinds = ['gpu', 'audio', 'usb', 'citrix'];
    const citrix = new Set((live.devices ?? []).filter((d) => d.kind === 'citrix').map((d) => d.name));   // Citrix devices of the USB class are listed once
    const devices = kinds.map((k) => [k, (live.devices ?? []).filter((d) => d.kind === k && !(k === 'usb' && citrix.has(d.name)))]).filter(([, l]) => l.length);
    extra.push(el('h4', { text: t('hdxDevices') }), devices.length
      ? el('div', { class: 'hdxdev' }, ...devices.map(([k, l]) => el('div', {}, el('h5', { text: t(`hdxDev_${k}`) }),
        el('ul', {}, ...hdxDeviceLines(l)))))
      : el('p', { class: 'muted', text: t('hdxNone') }), el('p', { class: 'muted', text: (live.devices ?? []).some((d) => d.kind === 'withheld') ? t('hdxDevicesWithheld') : t('hdxDevicesNote') }));
    if (helpdesk && live.notes.length) extra.push(el('details', {}, el('summary', { text: t('hdxNotes') }), el('ul', { class: 'hdxpol' }, ...live.notes.map((n) => el('li', { text: n })))));
  }
  const series = (ctx.d?.series ?? []).filter((s) => /Rtt|Latency|Bandwidth|Frame|Fps|Thinwire|Audio|Clipboard|Drive|Printer|Usb|Graphic/i.test(s.name));
  const usesCounters = tiles.some((tile) => tile.querySelector('.hdxuse')) || find(/^Output Session Bandwidth/i) != null;
  out.replaceChildren(...[metrics, el('div', { class: 'hdxgrid' }, ...tiles), hints.length ? el('ul', { class: 'hints' }, ...hints) : null,
    ...extra, series.length ? el('h4', { text: t('hdxMonitor') }) : null, series.length ? buildCharts(series) : null,
    usesCounters ? el('p', { class: 'muted', text: t('hdxUnitNote') }) : null].filter(Boolean));   // replaceChildren would write "null" as text
}

function buildHdxSection(ctx) {
  const out = el('div'), btn = el('button', { type: 'button', text: t('hdxRead') });
  btn.addEventListener('click', async () => {
    const hd = state.view === 'hduser';
    if (hd && state.reasonRequired && !$('reason').value.trim()) { out.replaceChildren(el('p', { class: 'muted', text: t('hdReasonFirst') })); return; }
    btn.disabled = true;
    out.replaceChildren(el('p', { class: 'muted', text: t('profileScanning') }));
    try {
      const r = await fetch(hd ? `api/helpdesk/sessions/${encodeURIComponent(ctx.s.uid)}/hdx?sid=${encodeURIComponent(state.target.sid)}&reason=${encodeURIComponent($('reason').value.trim())}` : `api/sessions/${encodeURIComponent(ctx.s.uid)}/hdx`, { credentials: 'same-origin' });
      if (state.detailsCtx !== ctx) return;
      if (r.status === 429) { out.replaceChildren(el('p', { class: 'muted', text: t('rateLimited') })); return; }
      if (!r.ok) { out.replaceChildren(el('p', { class: 'muted', text: t(r.status === 503 ? 'profileUnavailable' : r.status === 403 ? 'noRight' : 'error') })); return; }
      renderHdx(ctx, await r.json(), out);
    } catch { out.replaceChildren(el('p', { class: 'muted', text: t('error') })); }
    finally { btn.disabled = false; }
  });
  return el('section', { class: 'group profile hdx' }, el('h3', { text: t('hdxTitle') }), el('p', { class: 'muted', text: t('hdxHint') }), btn, out);
}

function supportText(s, d, profile) {
  const q = s.quality;
  const lines = [
    `SSS ${new Date().toISOString()}`,
    state.view === 'hduser' && state.target ? `${t('colUser')}: ${state.target.name}` : $('user').textContent,
    `${t('colResource')}: ${s.resourceName} (${s.resourceType})`,
    `${t('colGroup')}: ${s.deliveryGroup}`, `${t('colMachine')}: ${s.machine}`,
    `${t('colState')}: ${s.state}`, `${t('colStarted')}: ${s.startTime}`, s.endTime ? `${t('colEnded')}: ${s.endTime}` : null,
    `${t('colClient')}: ${s.clientName ?? '–'} ${s.clientAddress ?? ''}`.trim(),
    `${t('qualityClient')}: ${q.frontend}${q.icaRttMs != null ? `, RTT ${q.icaRttMs} ms` : ''}${q.bandwidthKbps != null ? `, ${q.bandwidthKbps} kbit/s` : ''}`,
    `${t('qualityBackend')}: ${q.backend}${q.logonSeconds != null ? `, logon ${q.logonSeconds} s` : ''}`,
    `SessionKey: ${s.sessionKey}`,
  ];
  if (d) for (const g of d.groups) if (g.id !== 'technical') for (const i of g.items) lines.push(`${i.key}: ${fmtItem(i, g.id)}`);
  if (d?.waterfall) lines.push(`${t('waterfallTitle')}: ${d.waterfall.steps.map((x) => `${x.id} ${Math.round(x.durationMs)} ms${x.estimated ? '*' : ''}`).join(', ')}`);
  if (profile) for (const [k, v] of profileRows(profile)) lines.push(`${k}: ${v}`);
  return lines.filter(Boolean).join('\n');
}

// ---------- applications and processes of a session ----------
const PROC_RESULT = { killed: 'procKilled', closed: 'procKilled', protected: 'procProtected', 'not-owned': 'procGone', 'not-found': 'procGone' };

async function openProcesses(s) {
  if (state.view === 'hduser' && needReason() === null) { $('reason').focus(); return; }
  const dlg = $('procs');
  const ctx = state.procsCtx = { s, items: [] };
  $('procs-sub').textContent = `${s.resourceName} · ${s.machine}`;
  $('procs-msg').textContent = t('detailsLoading');
  $('procs-table').replaceChildren();
  if (!dlg.open) dlg.showModal();
  await loadProcesses(ctx);
}

const procsBase = (ctx) => state.view === 'hduser'
  ? `api/helpdesk/sessions/${encodeURIComponent(ctx.s.uid)}/processes`
  : `api/sessions/${encodeURIComponent(ctx.s.uid)}/processes`;

async function loadProcesses(ctx) {
  try {
    const url = state.view === 'hduser' ? `${procsBase(ctx)}?sid=${encodeURIComponent(state.target.sid)}&reason=${encodeURIComponent($('reason').value.trim())}` : procsBase(ctx);
    const r = await fetch(url, { credentials: 'same-origin' });
    if (state.procsCtx !== ctx) return;
    if (r.status === 403) { $('procs-msg').textContent = t('noRight'); return; }
    if (r.status === 404) { $('procs-msg').textContent = t('detailsNone'); return; }
    if (r.status === 429) { $('procs-msg').textContent = t('rateLimited'); return; }
    if (r.status === 503) { $('procs-msg').textContent = t('procUnavailable'); return; }
    if (!r.ok) throw new Error(String(r.status));
    ctx.items = (await r.json()).processes;
    renderProcesses(ctx);
  } catch {
    $('procs-msg').textContent = t('error');
  }
}

// Which processes are programs the user started (like the "Apps" of the task manager). The endpoint on the VDA runs in session 0 and sees
// no windows of other sessions, so this is a judgement from name and program path. It errs on the side of showing too much: a process
// is hidden only when it is a known Windows or Citrix system process or its program lives in the Windows, Citrix or FSLogix folders.
const APP_KNOWN = new Set(['explorer', 'notepad', 'mspaint', 'mstsc', 'wordpad', 'snippingtool', 'taskmgr', 'cmd', 'powershell', 'powershell_ise', 'regedit', 'mmc', 'charmap', 'osk', 'magnify']);
const SYS_NOISE = new Set(['svchost', 'conhost', 'sihost', 'taskhostw', 'taskhost', 'taskhostex', 'ctfmon', 'runtimebroker', 'searchui', 'searchapp', 'searchindexer', 'shellexperiencehost', 'startmenuexperiencehost',
  'smartscreen', 'dllhost', 'fontdrvhost', 'dwm', 'csrss', 'winlogon', 'wininit', 'services', 'lsass', 'lsm', 'smss', 'spoolsv', 'sipahost', 'vdaredirector', 'websocketagent', 'wfshell', 'ctxgfx', 'cmstart',
  'rdpclip', 'rdpinput', 'wudfhost', 'backgroundtaskhost', 'applicationframehost', 'textinputhost', 'registry', 'system', 'idle', 'audiodg', 'dashost', 'wmiprvse', 'msdtc', 'sppsvc', 'userinit', 'logonui',
  'unsecapp', 'wsmprovhost', 'msmpeng', 'tabtip', 'tabtip32', 'vmtoolsd', 'vmwaretray', 'vmwareuser', 'secure system', 'memory compression']);

function looksLikeApp(p) {
  if (p.window || p.isApp) return true;
  const name = p.name.toLowerCase(), path = (p.path ?? '').toLowerCase();
  if (APP_KNOWN.has(name) || name.includes('calc')) return true;   // the calculator has a different file name per Windows version
  if (SYS_NOISE.has(name) || /^(ctx|citrix)/.test(name)) return false;
  if (path) return !(/^[a-z]:\\windows\\/.test(path) || /\\(citrix|fslogix)\\/.test(path));
  return true;   // program path unknown and not a known system process: most likely something the user started
}

function renderProcesses(ctx) {
  const showAll = $('procs-all').checked;
  let rows;
  if (showAll) {
    rows = [...ctx.items].sort((a, b) => (looksLikeApp(b) ? 1 : 0) - (looksLikeApp(a) ? 1 : 0) || a.name.localeCompare(b.name));
  } else {
    // one row per program, like the task manager: the oldest process of a program is its main process (Chrome starts a dozen helpers)
    const groups = new Map();
    for (const p of ctx.items.filter(looksLikeApp).sort((a, b) => new Date(a.started ?? 0) - new Date(b.started ?? 0) || a.id - b.id)) {
      const key = `${p.name.toLowerCase()}|${(p.path ?? '').toLowerCase()}`;
      const g = groups.get(key);
      if (g) { g.more += 1; g.memoryMb += p.memoryMb; } else groups.set(key, { ...p, more: 0 });
    }
    rows = [...groups.values()].sort((a, b) => a.name.localeCompare(b.name));
  }
  $('procs-msg').textContent = rows.length ? '' : t(showAll ? 'procNone' : 'procNoApps');
  const head = el('tr', {}, ...['colProcess', 'colProgram', 'colPid', 'colStarted', 'colMemory', 'colAction'].map((k) => el('th', { scope: 'col', text: t(k) })));
  $('procs-table').replaceChildren(el('thead', {}, head), el('tbody', {}, ...rows.map((p) => {
    const kill = el('button', { type: 'button', class: 'danger-outline', text: t('procKill') });
    kill.addEventListener('click', () => endProcess(ctx, p));
    const name = el('td', { 'data-label': t('colProcess'), text: p.name });
    if (p.description) name.append(el('small', { class: 'block muted', text: p.description }));
    if (p.more) name.append(el('small', { class: 'block muted', text: t('procMore', { n: p.more }) }));
    return el('tr', {},
      name, el('td', { 'data-label': t('colProgram'), class: 'tpath', title: p.path ?? '', text: p.path ?? '' }),
      el('td', { 'data-label': t('colPid'), text: String(p.id) }), el('td', { 'data-label': t('colStarted'), text: fmtDate(p.started) }),
      el('td', { 'data-label': t('colMemory'), text: `${p.memoryMb} MB` }),
      el('td', { 'data-label': t('colAction') }, el('div', { class: 'rowactions' }, kill)));
  })));
}

async function endProcess(ctx, p) {
  if (!(await confirmDialog(t('procConfirmKill', { name: p.name }), 'procKill'))) return;
  $('procs-msg').textContent = '…';
  try {
    const hd = state.view === 'hduser';
    const r = await fetch(`${procsBase(ctx)}/${p.id}/end`, {
      method: 'POST', credentials: 'same-origin',
      headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' },
      body: JSON.stringify(hd ? { sid: state.target.sid, force: true, reason: $('reason').value.trim() } : { force: true }),
    });
    if (r.status === 429) { $('procs-msg').textContent = t('rateLimited'); return; }
    if (r.status === 503) { $('procs-msg').textContent = t('procUnavailable'); return; }
    if (!r.ok) throw new Error(String(r.status));
    const res = (await r.json()).result;
    await loadProcesses(ctx);
    if (state.procsCtx === ctx) $('procs-msg').textContent = t(PROC_RESULT[res] ?? 'error', { name: p.name });
  } catch {
    state.csrf = null;
    $('procs-msg').textContent = t('error');
  }
}

async function openDetails(s, tab = 'summary') {
  const dlg = $('details');
  const ctx = state.detailsCtx = { s, d: null };   // a slower, older response must not overwrite a newer dialog
  $('details-sub').textContent = `${s.resourceName} · ${s.machine}`;
  $('details-msg').textContent = t('detailsLoading');
  $('details-text').hidden = true;
  $('details-body').replaceChildren();
  if (!dlg.open) dlg.showModal();
  const url = state.view === 'hduser'
    ? `api/helpdesk/sessions/${encodeURIComponent(s.sessionKey)}/details?sid=${encodeURIComponent(state.target.sid)}`
    : `api/sessions/${encodeURIComponent(s.sessionKey)}/details`;
  try {
    const r = await fetch(url, { credentials: 'same-origin' });
    if (r.status === 404) { $('details-msg').textContent = t('detailsNone'); return; }
    if (r.status === 429) { $('details-msg').textContent = t('rateLimited'); return; }
    if (r.status === 503) { $('details-msg').textContent = t('unavailable'); return; }
    if (!r.ok) throw new Error(String(r.status));
    const d = await r.json();
    if (state.detailsCtx !== ctx) return;
    ctx.d = d;
    $('details-msg').textContent = d.unavailable.length
      ? t('detailsPartial', { parts: d.unavailable.map((p) => t(TABLE_TITLE[p] ?? p)).join(', ') }) : '';
    const live = canLive(ctx.s);
    ctx.quality = buildQuality(ctx.s, vdaSample(ctx.s));
    ctx.liveBox = live ? el('section', { class: 'vdalive', 'aria-live': 'off' }) : null;
    const defs = [
      { id: 'summary', label: t('tabSummary'), node: el('div', {}, el('div', { class: 'summary' }, ctx.quality, buildTopology(d, ctx.s)), buildStability(d), buildGroupLogon(ctx.s), buildWaterfall(d.waterfall)) },
      { id: 'charts', label: t('tabCharts'), node: el('div', {}, ...[ctx.liveBox, buildCharts(d.series, true)].filter(Boolean)) },
      { id: 'props', label: t('tabProps'), node: el('div', {}, el('div', { class: 'groups' }, ...d.groups.map(groupBox)), ...d.tables.map(detailTable)) },
      ...(state.processes && ctx.s.uid && ctx.s.state !== 'ended' && (state.view !== 'hduser' || state.caps.deep) ? [{ id: 'hdx', label: t('tabHdx'), node: buildHdxSection(ctx) }] : []),
      ...(state.profile && ctx.s.uid && ctx.s.state !== 'ended' && state.view === 'hduser' && state.caps.deep ? [{ id: 'policies', label: t('tabPolicies'), node: buildPolicySection(ctx) }] : []),
      ...(state.profile && ctx.s.uid && ctx.s.state !== 'ended' && (state.view !== 'hduser' || state.caps.deep) ? [{ id: 'profile', label: t('tabProfile'), node: buildProfileSection(ctx) }] : []),
    ];
    $('details-body').replaceChildren(...buildTabs(defs, tab));
    if (live) startLive(ctx);
  } catch {
    $('details-msg').textContent = t('error');
  }
}

// ---------- live values read on the VDA: for what the Citrix Monitor does not have ----------
const LIVE_KEEP = 240, LIVE_PAUSE_AFTER = 15 * 60000;
const canLive = (s) => state.liveSeconds > 0 && !!s.uid && s.state === 'active' && (state.view !== 'hduser' || !!state.caps.deep);
const vdaEntry = (uid) => state.vda.get(uid) ?? state.vda.set(uid, { samples: [], asked: 0, next: 0, state: null, pending: null }).get(uid);
// a reading is shown as the current value only while it is fresh
function vdaSample(s) {
  const e = state.vda.get(s.uid), last = e?.samples.at(-1);
  return s.state === 'active' && last && Date.now() - last.received < Math.max(3 * state.liveSeconds, 120) * 1000 ? last : null;
}
const rttHealth = (ms) => (!state.quality ? 'unknown' : ms >= state.quality.rttCritMs ? 'critical' : ms >= state.quality.rttWarnMs ? 'warning' : 'good');
const liveTime = (sample) => new Intl.DateTimeFormat(state.lang, { timeStyle: 'medium' }).format(new Date(sample.at));
const liveValues = (x) => [x.rttMs != null ? `${t('rtt')} ${x.rttMs} ms` : null, x.outputKbps != null ? `${t('liveOut')} ${fmtBps(x.outputKbps * 1000)}` : null,
  x.inputKbps != null ? `${t('liveIn')} ${fmtBps(x.inputKbps * 1000)}` : null, x.lineKbps != null ? `${t('liveLine')} ${fmtBps(x.lineKbps * 1000)}` : null].filter(Boolean).join(' · ');

// Asks the server for a reading unless the last question is younger than maxAge seconds; two callers share one request.
function readLive(s, maxAge = state.liveSeconds) {
  const e = vdaEntry(s.uid), hd = state.view === 'hduser';
  if (hd && state.reasonRequired && !$('reason').value.trim()) { e.state = 'reason'; return Promise.resolve(e); }
  if (e.pending) return e.pending;
  if (e.state !== 'reason' && Date.now() - e.asked < Math.max(maxAge, e.next) * 1000 - 1500) return Promise.resolve(e);
  e.asked = Date.now();
  const url = hd ? `api/helpdesk/sessions/${encodeURIComponent(s.uid)}/live?sid=${encodeURIComponent(state.target.sid)}&reason=${encodeURIComponent($('reason').value.trim())}` : `api/sessions/${encodeURIComponent(s.uid)}/live`;
  e.pending = (async () => {
    try {
      const r = await fetch(url, { credentials: 'same-origin' });
      if (!r.ok) { e.state = r.status === 429 ? 'busy' : r.status === 403 ? 'noRight' : 'unavailable'; e.next = 60; return e; }
      const v = await r.json();
      e.state = v.state; e.next = v.nextSeconds;
      if (v.sample && e.samples.at(-1)?.at !== v.sample.at) { e.samples.push({ ...v.sample, received: Date.now() }); if (e.samples.length > LIVE_KEEP) e.samples.shift(); }
    } catch { e.state = 'unavailable'; e.next = 60; }
    finally { e.pending = null; }
    return e;
  })();
  return e.pending;
}

// Session list: running sessions without a latency in the Monitor get one from their VDA, one after the other and at most once a minute.
async function fillFromVda() {
  if (state.filling || !state.data || (state.view !== 'mine' && state.view !== 'hduser')) return;
  state.filling = true;
  const data = state.data;
  try {
    for (const s of data.live.filter((x) => canLive(x) && x.quality?.icaRttMs == null).slice(0, 6)) {
      if (state.data !== data || document.hidden) break;
      const before = state.vda.get(s.uid)?.samples.at(-1)?.at;
      const e = await readLive(s, Math.max(60, state.liveSeconds));
      if (state.data === data && e.samples.at(-1)?.at !== before) render();
    }
  } finally { state.filling = false; }
}

function renderLive(ctx) {
  const e = vdaEntry(ctx.s.uid), sample = vdaSample(ctx.s);
  const fresh = buildQuality(ctx.s, sample);
  ctx.quality.replaceWith(fresh); ctx.quality = fresh;
  const points = (key) => e.samples.filter((x) => x[key] != null).map((x) => [Date.parse(x.at), x[key]]);
  const series = (name, unit, key) => ({ name, unit, points: points(key) });
  const Q = state.quality;
  const lines = Q ? [{ y: Q.rttWarnMs, cls: 'warn', label: `${t('healthWarning')} ${Q.rttWarnMs} ms` }, { y: Q.rttCritMs, cls: 'crit', label: `${t('healthCritical')} ${Q.rttCritMs} ms` }] : [];
  const figures = [[t('liveChartRtt'), [series(t('rtt'), 'ms', 'rttMs')], lines],
    [t('liveChartBandwidth'), [series(t('liveOut'), 'kbit/s', 'outputKbps'), series(t('liveIn'), 'kbit/s', 'inputKbps')], []],
    [t('liveChartLine'), [series(t('liveLine'), 'kbit/s', 'lineKbps')], []]]
    .map(([title, list, ref]) => { const with_ = list.filter((x) => x.points.length); return with_.length ? chart(title, with_, { lines: ref }) : null; }).filter(Boolean);
  const problem = e.state && e.state !== 'ok' ? el('p', { class: 'muted', text: t(`live_${e.state}`) }) : null;
  const paused = ctx.livePaused ? el('button', { type: 'button', text: t('liveResume') }) : null;
  paused?.addEventListener('click', () => startLive(ctx));
  ctx.liveBox.replaceChildren(...[el('h3', { text: t('liveTitleVda') }), el('p', { class: 'muted', text: t(ctx.livePaused ? 'livePaused' : 'liveIntro', { s: state.liveSeconds }) }), paused, problem,
    figures.length ? el('div', { class: 'charts' }, ...figures) : problem ? null : el('p', { class: 'muted', text: t('liveWaiting') }),
    el('h3', { text: t('liveFromMonitor') })].filter(Boolean));
}

// While the dialog shows the diagnosis or the curves, the session is measured; it pauses after a quarter of an hour so a forgotten page does not measure all day.
function startLive(ctx) {
  const until = Date.now() + LIVE_PAUSE_AFTER;
  clearTimeout(ctx.liveTimer);
  ctx.livePaused = false;
  const tick = async () => {
    if (state.detailsCtx !== ctx || !$('details').open) return;
    if (Date.now() > until) { ctx.livePaused = true; renderLive(ctx); return; }
    const looking = !document.hidden && (ctx.quality.offsetParent !== null || ctx.liveBox.offsetParent !== null);
    if (looking) {
      await readLive(ctx.s);
      if (state.detailsCtx !== ctx || !$('details').open) return;
      renderLive(ctx);
      render();
    }
    ctx.liveTimer = setTimeout(tick, looking ? state.liveSeconds * 1000 : 2000);
  };
  renderLive(ctx);
  tick();
}

async function copySupport() {
  const ctx = state.detailsCtx;
  if (!ctx) return;
  const text = supportText(ctx.s, ctx.d, ctx.profile);
  try {
    await navigator.clipboard.writeText(text);
    $('details-msg').textContent = t('copied');
  } catch {
    // no clipboard access (e.g. plain http): show the text for manual copying
    const ta = $('details-text');
    ta.value = text;
    ta.hidden = false;
    ta.select();
    $('details-msg').textContent = t('copyManual');
  }
}

function setExpert(on) {
  state.expert = on;
  store.set('sss.expert', on ? '1' : '0');
  $('expert').setAttribute('aria-pressed', String(on));
  buildHeads();
  render();
}

// ---------- helpdesk: remote support by session shadowing ----------
// SSS checks and audits the request; the starter on this PC (Register-SssShadow.ps1) opens mstsc /shadow for the link it gets back.
async function startShadow(s) {
  if (needReason() === null) { $('reason').focus(); return; }
  setStatus(t('shadowAsking'));
  try {
    const r = await fetch(`api/helpdesk/sessions/${encodeURIComponent(s.uid)}/shadow?sid=${encodeURIComponent(state.target.sid)}&reason=${encodeURIComponent($('reason').value.trim())}`, { method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': await csrf() } });
    if (r.status === 409) { const { problem } = await r.json(); setStatus(t(`shadow_${problem}`), true); return; }
    if (!r.ok) throw new Error(String(r.status));
    const { url, machine, sessionId } = await r.json();
    const a = el('a', { href: url }); document.body.append(a); a.click(); a.remove();
    setStatus(t('shadowStarted', { machine, id: sessionId }), false);
    // a visible link as a fallback: the browser may refuse a link opened without a click, and a click on it always counts
    $('status').append(' ', el('a', { href: url, text: t('shadowLink') }));
  } catch {
    state.csrf = null;
    setStatus(t('error'), true);
  }
}

// ---------- helpdesk: message to a session ----------
function openMessage(s) {
  if (needReason() === null) { $('reason').focus(); return; }
  state.msgTarget = s;
  $('message-target').textContent = `${state.target.name} · ${s.resourceName} (${s.machine})`;
  $('message-text').value = '';
  $('message').showModal();
}

async function sendMessage() {
  const s = state.msgTarget;
  const text = $('message-text').value.trim();
  if (!s || !text) return;
  setStatus(t('sendingMessage'));
  try {
    const r = await fetch('api/helpdesk/message', {
      method: 'POST', credentials: 'same-origin',
      headers: { 'X-CSRF-TOKEN': await csrf(), 'Content-Type': 'application/json' },
      body: JSON.stringify({ sid: state.target.sid, uids: [s.uid], text, reason: $('reason').value.trim() }),
    });
    if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
    if (!r.ok) throw new Error(String(r.status));
    const res = await r.json();
    setStatus(t('hdMessageSent', { n: res.loggedOff.length }));
  } catch {
    state.csrf = null;
    setStatus(t('error'), true);
  }
}

// ---------- API ----------
// The tables are rebuilt on every refresh: keep the keyboard focus on the same button afterwards.
function keepFocus(fn) {
  const a = document.activeElement, label = a?.getAttribute?.('aria-label'), table = a?.closest?.('table')?.id;
  fn();
  if (label && table && !a.isConnected) [...document.querySelectorAll(`#${table} button`)].find((b) => b.getAttribute('aria-label') === label)?.focus();
}

// While a log-off is on its way the row actions are locked, so a second click cannot repeat it.
function setStatus(msg, err = false) {
  document.body.classList.toggle('busy', msg === t('loggingOff'));
  const s = $('status');
  s.textContent = msg;
  s.className = err ? 'status err' : 'status';
}

// ---------- refresh ----------
// One behaviour for every refresh button: the button is busy while data is on its way, asks the server for fresh data instead of its cache, and says how old the view is.
function loaded() { state.loadedAt = Date.now(); showAge(); }
function showAge() {
  const s = state.loadedAt ? Math.max(0, Math.round((Date.now() - state.loadedAt) / 1000)) : null;
  const text = s == null ? '' : s < 5 ? t('ageNow') : s < 90 ? t('ageSeconds', { n: Math.round(s / 5) * 5 }) : t('ageMinutes', { n: Math.round(s / 60) });
  for (const a of document.querySelectorAll('.age')) if (a.textContent !== text) a.textContent = text;
}
async function refreshNow() {
  if (state.refreshing) return;
  state.refreshing = state.fresh = true;
  const buttons = [...document.querySelectorAll('.refreshbtn')];
  for (const b of buttons) { b.setAttribute('aria-busy', 'true'); b.textContent = t('refreshing'); }
  try { await load(); } finally {
    state.fresh = false;
    // a short pause: Citrix is not asked again and again by impatient clicking
    setTimeout(() => { state.refreshing = false; for (const b of buttons) { b.removeAttribute('aria-busy'); b.textContent = t('refresh'); } }, 700);
  }
}
const freshly = (url) => (state.fresh ? `${url}${url.includes('?') ? '&' : '?'}fresh=true` : url);
// Citrix needs a few seconds until a log-off shows up: look again soon instead of waiting for the next regular refresh.
function followUp() {
  const { view, target } = state;
  for (const s of state.follow ?? []) clearTimeout(s);
  state.follow = [3, 8, 16].map((s) => setTimeout(() => { if (state.view === view && state.target === target && !$('confirm').open) load(); }, s * 1000));
}

async function load() {
  const seq = state.loadSeq = (state.loadSeq ?? 0) + 1;   // a late answer must not replace what was asked for afterwards
  try {
    if (state.view === 'hdlist') { await loadHdList(); return; }
    if (state.view === 'sys') { await loadSys(); return; }
    if (state.view === 'audit') { await loadAudit(); return; }
    if (state.view === 'env') { await loadEnv(); return; }
    if (state.view === 'insights') { await loadInsights(); return; }
    if (state.view === 'map') { await loadMap(); return; }
    const url = state.view === 'hduser'
      ? `api/helpdesk/sessions?sid=${encodeURIComponent(state.target.sid)}&range=${encodeURIComponent(state.range)}`
      : `api/sessions?range=${encodeURIComponent(state.range)}`;
    const r = await fetch(url, { credentials: 'same-origin' });
    if (seq !== state.loadSeq) return;
    if (r.status === 503) { setStatus(t('unavailable'), true); return; }
    if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
    if (r.status === 403 && state.view === 'hduser') { state.helpdesk = false; showView('mine'); return; }
    if (!r.ok) throw new Error(String(r.status));
    const data = await r.json();
    if (seq !== state.loadSeq) return;
    state.data = data;
    loaded();
    render();
    fillFromVda();
    if (state.afterOpen && state.view === 'hduser') {
      const uid = state.afterOpen; state.afterOpen = null;
      const target = state.data.live.find((x) => x.uid === uid);
      if (target) openProcesses(target);
    }
    const w = state.data.warnings || [];
    if (w.includes('history-unavailable')) setStatus(t('warnHistory'), true);
    else if (w.includes('quality-unavailable')) setStatus(t('warnQuality'), true);
    else if ($('status').classList.contains('err')) setStatus('');
  } catch {
    if (seq === state.loadSeq) setStatus(t('error'), true);
  }
}

async function csrf() {
  if (state.csrf) return state.csrf;
  const r = await fetch('api/csrf', { credentials: 'same-origin' });
  state.csrf = (await r.json()).token;
  return state.csrf;
}

function confirmDialog(text, okKey = 'confirm') {
  const d = $('confirm');
  $('confirm-text').textContent = text;
  $('confirm-ok').textContent = t(okKey);
  return new Promise((resolve) => {
    d.addEventListener('close', () => resolve(d.returnValue === 'ok'), { once: true });
    d.returnValue = 'cancel';
    d.showModal();
  });
}

async function logoff(url, question) {
  if (!(await confirmDialog(question))) return;
  setStatus(t('loggingOff'));
  try {
    const r = await fetch(url, { method: 'POST', credentials: 'same-origin', headers: { 'X-CSRF-TOKEN': await csrf() } });
    if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
    if (!r.ok) throw new Error(String(r.status));
    const res = await r.json();
    followUp();
    setStatus(res.rejected.length ? t('partial', { n: res.loggedOff.length, m: res.rejected.length }) : t('done', { n: res.loggedOff.length }));
  } catch {
    state.csrf = null;
    setStatus(t('error'), true);
  }
  await load();
}

// ---------- init ----------
function applyTheme(v) {
  if (v === 'light' || v === 'dark') document.documentElement.dataset.theme = v;
  else delete document.documentElement.dataset.theme;
  $('theme').value = v;
  store.set('sss.theme', v);
}

async function init() {
  state.fallback = await loadDict('en');
  applyTheme(['light', 'dark', 'auto'].includes(QUERY.get('theme')) ? QUERY.get('theme') : (store.get('sss.theme') || 'auto'));
  $('theme').addEventListener('change', (e) => applyTheme(e.target.value));
  $('lang').addEventListener('change', (e) => setLang(e.target.value));
  $('range').addEventListener('change', (e) => { state.range = e.target.value; load(); });
  $('filter').addEventListener('input', (e) => { state.filter = e.target.value; render(); });
  for (const b of document.querySelectorAll('.refreshbtn')) b.addEventListener('click', refreshNow);
  setInterval(showAge, 5000);
  const showReports = page => {
    reportPage = page;
    loadReports().catch(() => setStatus(t('error'), true));
  };
  $('rep-prev').addEventListener('click', () => showReports(Math.max(1, reportPage - 1)));
  $('rep-next').addEventListener('click', () => showReports(reportPage + 1));
  $('rep-sort').addEventListener('change', () => showReports(1));
  $('rep-number').addEventListener('input', () => {
    clearTimeout(reportTimer);
    $('rep-number').value = $('rep-number').value.replace(/[^0-9a-f]/gi, '');
    reportTimer = setTimeout(() => showReports(1), 300);
  });
  $('report-open').addEventListener('click', openReport);
  $('report').addEventListener('close', () => { if ($('report').returnValue === 'ok') sendReport(); });
  $('logoff-disc').addEventListener('click', () => state.view === 'hduser'
    ? logoffHd('disconnected', [], t('confirmDisconnected'))
    : logoff('api/sessions/logoff-disconnected', t('confirmDisconnected')));
  $('logoff-all').addEventListener('click', () => state.view === 'hduser'
    ? logoffHd('all', [], t('confirmAll'))
    : logoff('api/sessions/logoff-all', t('confirmAll')));
  $('expert').addEventListener('click', () => setExpert(!state.expert));
  $('details-close').addEventListener('click', () => $('details').close());
  $('procs-close').addEventListener('click', () => $('procs').close());
  $('procs-reload').addEventListener('click', () => state.procsCtx && loadProcesses(state.procsCtx));
  $('procs-all').addEventListener('change', () => state.procsCtx && renderProcesses(state.procsCtx));
  $('details-copy').addEventListener('click', copySupport);
  $('tab-sys').addEventListener('click', () => showView('sys'));
  $('message').addEventListener('close', () => { if ($('message').returnValue === 'ok') sendMessage(); });
  state.expert = store.get('sss.expert') === '1';
  $('expert').setAttribute('aria-pressed', String(state.expert));
  $('tab-mine').addEventListener('click', () => showView('mine'));
  $('tab-hd').addEventListener('click', () => showView('hdlist'));
  $('tab-audit').addEventListener('click', () => showView('audit'));
  $('tab-env').addEventListener('click', () => showView('env'));
  $('tab-insights').addEventListener('click', () => showView('insights'));
  $('tab-map').addEventListener('click', () => showView('map'));
  for (const kind of ['faults', 'failures']) {
    const sel = $(`ins-${kind}-hours`);
    for (const h of [1, 3, 6, 12, 24]) sel.append(el('option', { value: String(h), text: t('insLastHours', { n: h }) }));
    sel.value = '24';
    sel.addEventListener('change', () => { recState[kind].hours = Number(sel.value); loadRecords(kind).catch(() => setStatus(t('error'), true)); });
  }
  $('ins-detail-close').addEventListener('click', () => $('ins-detail').close());
  $('machine-close').addEventListener('click', () => $('machine-dlg').close());
  $('ins-mq').addEventListener('input', renderMachines);
  $('ins-mprob').addEventListener('change', renderMachines);
  $('ins-mtoggle').addEventListener('click', () => {
    const on = $('ins-mtoggle').getAttribute('aria-expanded') !== 'true';
    $('ins-mtoggle').setAttribute('aria-expanded', String(on));
    $('ins-mtoggle').textContent = t(on ? 'insTilesHide' : 'insTilesShow');
    try { localStorage.setItem('sss.tiles', on ? '1' : '0'); } catch { /* no storage: the choice is not kept */ }
    renderMachines();
  });
  $('cfg').addEventListener('toggle', () => { if ($('cfg').open) loadCfg().catch(() => setStatus(t('error'), true)); });
  $('cfg-filter').addEventListener('input', renderCfg);
  $('cfg-changed').addEventListener('change', renderCfg);
  $('cfg-source').addEventListener('change', renderCfg);
  $('audit-form').addEventListener('submit', (e) => { e.preventDefault(); loadAudit().catch(() => setStatus(t('error'), true)); });
  $('a-verify').addEventListener('click', verifyAudit);
  $('target-back').addEventListener('click', () => showView('hdlist'));
  $('hd-search').addEventListener('submit', (e) => { e.preventDefault(); const q = $('hd-q').value.trim(); if (q.length >= 2) searchUsers(q); });
  $('hd-filter').addEventListener('input', (e) => { state.hdFilter = e.target.value; renderHd(); });

  await setLang(detectLang());

  let refreshSeconds = 30;
  try {
    const r = await fetch('api/me', { credentials: 'same-origin' });
    if (!r.ok) throw new Error(String(r.status));
    const me = await r.json();
    $('user').textContent = t('signedInAs', { name: me.name });
    $('demo').hidden = !me.demo;
    state.limits = { rttWarn: me.rttWarnMs ?? 80, loadWarn: me.loadWarn ?? 7000 };
    state.quality = me.quality ?? null;
    if (me.storeFrontUrl) { $('storefront').href = me.storeFrontUrl; $('storefront').hidden = false; }
    state.helpdesk = !!me.helpdesk;
    state.caps = me.caps ?? {};
    state.reasonRequired = !!me.reasonRequired;
    state.processes = !!me.processes;
    document.body.classList.toggle('cloud', !!me.cloud);
    $('cloud').hidden = !me.cloud;
    state.profile = !!me.profile;
    state.liveSeconds = me.liveSeconds ?? 0;
    state.shadow = !!me.shadow;
    state.reports = !!me.reports;
    state.mapPeriods = me.mapPeriods ?? ['live'];
    syncTabs();
    refreshSeconds = me.refreshSeconds || 30;
  } catch {
    setStatus(t('error'), true);
  }
  await load();
  // demo mode only (README screenshots): ?shot=details opens the expert view of the first session, ?shot=profile also reads its
  // profile, ?shot=processes opens its process list, ?shot=env the Environment tab, ?shot=insights the Insights tab
  const shot = QUERY.get('shot');
  if (!$('demo').hidden && state.data?.live[0] && ['details', 'profile', 'processes', 'charts', 'hdx'].includes(shot)) {
    setExpert(true);
    if (shot === 'charts') {   // a screenshot is taken within seconds: give the live curves some demo history
      const e = vdaEntry(state.data.live[0].uid);
      for (let i = 20; i > 0; i--) {
        const at = Date.now() - i * 15000, w = Math.sin(i / 3);
        e.samples.push({ at: new Date(at).toISOString(), received: at, rttMs: Math.round(46 + 14 * w), outputKbps: Math.round(3200 + 900 * w), inputKbps: Math.round(40 + 12 * w), lineKbps: 25000 });
      }
    }
    if (shot === 'processes') await openProcesses(state.data.live[0]);
    else { await openDetails(state.data.live[0], shot === 'profile' ? 'profile' : shot === 'charts' ? 'charts' : shot === 'hdx' ? 'hdx' : 'summary'); if (shot === 'profile') document.querySelector('.profile:not(.hdx) button')?.click(); if (shot === 'hdx') document.querySelector('.hdx button')?.click(); }
  }
  if (!$('demo').hidden && shot === 'parallel') document.querySelector('#overlap .ovactions button')?.click();   // opens the details of the parallel-session card
  if (!$('demo').hidden && shot === 'env' && state.caps.admin) { showView('env'); await loadEnv(); }
  if (!$('demo').hidden && shot === 'insights' && state.helpdesk) { showView('insights'); await loadInsights(); }
  if (!$('demo').hidden && shot === 'machine' && state.helpdesk) { showView('insights'); await loadInsights(); await openMachine('rds-02.demo.local'); }
  if (!$('demo').hidden && shot === 'map' && state.helpdesk) { showView('map'); await loadMap(); }
  state.timer = setInterval(() => { if (!document.hidden && !state.refreshing && !$('confirm').open && !$('report').open && !$('rep-finish').open && state.view !== 'audit' && state.view !== 'env') load(); }, refreshSeconds * 1000);
}

init();
