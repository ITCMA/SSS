'use strict';
// World map of the devices: live and over a period, and the last places of one user. The map outlines and a list of places are bundled (geo/world.json: Natural Earth,
// public domain; cities from GeoNames, CC BY 4.0); the position is found here in the browser from the country and city that Citrix reports or that belong to
// one of the own networks, so no address or name is sent to a map service.

const mapState = { geo: null, idx: null, data: null, places: [], unlocated: [], k: 1, tx: 0, ty: 0, query: '', hits: new Set(), ready: false, drag: null,
  period: 'live', seq: 0, sel: null, user: null, wantUser: null, fitted: false };
const MAP_W = 3600, MAP_TOP = 110, MAP_H = 1390; // 80 degrees north to 59 degrees south, in 0.1 degree units

const geoKey = (s) => (s ?? '').normalize('NFD').replace(/[̀-ͯ]/g, '').toLowerCase().replace(/[^a-z0-9]+/g, ' ').trim();
const COUNTRY_ALIAS = { 'united states': 'US', usa: 'US', 'united states of america': 'US', 'russian federation': 'RU', 'korea republic of': 'KR', 'south korea': 'KR',
  'czech republic': 'CZ', czechia: 'CZ', 'great britain': 'GB', uk: 'GB', 'united kingdom': 'GB', turkiye: 'TR', 'viet nam': 'VN', 'the netherlands': 'NL', 'ivory coast': 'CI' };

// Other spellings of cities that the bundled list writes differently.
const CITY_ALIAS = { munchen: 'munich', koln: 'cologne', wien: 'vienna', praha: 'prague', warszawa: 'warsaw', kobenhavn: 'copenhagen', roma: 'rome', milano: 'milan',
  bangalore: 'bengaluru', bombay: 'mumbai', calcutta: 'kolkata', peking: 'beijing', 'new delhi': 'delhi', 'frankfurt am main': 'frankfurt', nurnberg: 'nuremberg',
  hannover: 'hanover', 'ho chi minh city': 'ho chi minh', lisboa: 'lisbon', bruxelles: 'brussels', sevilla: 'seville', moskva: 'moscow' };

async function mapGeo() {
  if (mapState.geo) return mapState.geo;
  const r = await fetch('geo/world.json', { credentials: 'same-origin' });
  if (!r.ok) throw new Error(String(r.status));
  const geo = await r.json();
  const byCountry = new Map(), byName = new Map(), places = new Map(), anyCity = new Map();
  for (const c of geo.countries) {
    for (const n of c.n) byName.set(geoKey(n), c);
    if (c.c && c.c !== '-99') { byCountry.set(c.c, c); byName.set(geoKey(c.c), c); }
    if (c.c3 && c.c3 !== '-99') byName.set(geoKey(c.c3), c);
  }
  for (const [name, ascii, cc, lat, lon, pop] of geo.places) {
    for (const n of new Set([geoKey(name), geoKey(ascii)])) {
      if (!n) continue;
      const key = `${cc}|${n}`, old = places.get(key);
      if (!old || old.pop < pop) places.set(key, { lat, lon, pop });
      const o2 = anyCity.get(n);
      if (!o2 || o2.pop < pop) anyCity.set(n, { lat, lon, pop });
    }
  }
  // "Kempten (Allgäu)" and "Limburg an der Lahn" are reported as "Kempten" and "Limburg": the short name stands for the largest of them, unless a city has exactly that name
  const short = new Map();
  for (const [name, ascii, cc, lat, lon, pop] of geo.places) for (const full of new Set([name, ascii])) {
    const n = geoKey(full.replace(/\s*[(/].*$/, '').replace(/ (am|an der|an|im|in der|ob der|vor der|bei|upon|on|sur|sous|del|de la) .*$/i, '')), key = `${cc}|${n}`;
    if (n && n !== geoKey(full) && !places.has(key) && !(short.get(key)?.pop > pop)) short.set(key, { lat, lon, pop });
  }
  for (const [key, p] of short) places.set(key, p);
  mapState.geo = geo;
  mapState.idx = { byCountry, byName, places, anyCity, u: geo.u };
  return geo;
}

// Where is this session? The city first (exact place from the bundled list), then the middle of the country, otherwise unknown.
function mapLocate(country, city) {
  const { byName, byCountry, places, anyCity, u } = mapState.idx;
  const ck = geoKey(country), cityKey = geoKey(city);
  const c = byName.get(ck) ?? (COUNTRY_ALIAS[ck] ? byCountry.get(COUNTRY_ALIAS[ck]) : null);
  let lat = null, lon = null, exact = false;
  if (cityKey) {
    const find = (k) => (c && c.c ? places.get(`${c.c}|${k}`) : null) ?? (!c ? anyCity.get(k) : null);
    const p = find(cityKey) ?? (CITY_ALIAS[cityKey] ? find(CITY_ALIAS[cityKey]) : null);
    if (p) { lat = p.lat; lon = p.lon; exact = true; }
  }
  if (lat == null && c) { lat = c.y; lon = c.x; }
  if (lat == null) return null;
  return { x: (lon + 180) * u, y: (90 - lat) * u, exact, country: c ? c.n[0] : country, land: c };
}

function mapBuild(data) {
  const groups = new Map(), unlocated = [];
  for (const p of data.points) {
    const loc = mapLocate(p.country, p.city);
    if (!loc) { unlocated.push(p); continue; }
    const city = (p.city ?? '').trim();
    // a known place is one dot however it is spelled; a city missing from the bundled list still gets its own dot (named after the city), not the country's
    const key = loc.exact ? `${Math.round(loc.x)}|${Math.round(loc.y)}` : `c|${loc.country}|${geoKey(city)}`;
    if (!groups.has(key)) groups.set(key, { key, land: loc.land, x: loc.x, y: loc.y, exact: loc.exact, country: loc.country, city, sessions: [] });
    groups.get(key).sessions.push(p);
  }
  // cities that are not in the list all sit in the middle of their country: spread them in a small ring so each keeps its own dot
  const shared = new Map();
  for (const g of groups.values()) if (!g.exact) { const k = `${Math.round(g.x)}|${Math.round(g.y)}`; (shared.get(k) ?? shared.set(k, []).get(k)).push(g); }
  for (const list of shared.values()) if (list.length > 1) list.forEach((g, i) => { const a = i * 2.39996, d = 16 * Math.sqrt(i); g.x += Math.cos(a) * d; g.y += Math.sin(a) * d; });
  mapState.places = [...groups.values()].sort((a, b) => b.sessions.length - a.sessions.length);
  mapState.placeOf = new Map(mapState.places.flatMap((pl) => pl.sessions.map((x) => [x, pl])));
  mapState.unlocated = unlocated;
  mapShade();
}

// Countries with devices are coloured, the more devices the stronger (in five steps).
function mapShade() {
  if (!mapEls.paths) return;
  const count = new Map();
  for (const pl of mapState.places) if (pl.land) count.set(pl.land, (count.get(pl.land) ?? 0) + pl.sessions.length);
  const max = Math.max(1, ...count.values());
  for (const [c, path] of mapEls.paths) {
    const n = count.get(c) ?? 0;
    path.setAttribute('class', `map-country${n ? ` l${Math.min(5, 1 + Math.floor((Math.sqrt(n) / Math.sqrt(max)) * 4.01))}` : ''}`);
  }
}

const mapEls = {};
function mapInit() {
  if (mapState.ready) return;
  mapState.ready = true;
  const svg = $('map-svg');
  mapEls.world = svgEl('g', { id: 'map-world' });
  mapEls.land = svgEl('g', { class: 'map-land' });
  mapEls.dots = svgEl('g', { class: 'map-dots' });
  mapEls.world.append(mapEls.land, mapEls.dots);
  svg.append(mapEls.world);
  mapEls.paths = new Map(mapState.geo.countries.map((c) => [c, svgEl('path', { d: c.d, class: 'map-country' })]));
  mapEls.land.append(...mapEls.paths.values());
  svg.addEventListener('wheel', (e) => { e.preventDefault(); cancelAnimationFrame(mapAnim); mapZoomAt(e.deltaY < 0 ? 1.4 : 1 / 1.4, e.clientX, e.clientY); }, { passive: false });
  svg.addEventListener('pointerdown', (e) => {
    if (e.target.closest?.('.map-dot')) return;
    cancelAnimationFrame(mapAnim);
    mapState.drag = { x: e.clientX, y: e.clientY, tx: mapState.tx, ty: mapState.ty };
    svg.setPointerCapture(e.pointerId);
  });
  svg.addEventListener('pointermove', (e) => {
    const d = mapState.drag;
    if (!d) return;
    const px = mapPx();
    mapState.tx = d.tx + (e.clientX - d.x) / px;
    mapState.ty = d.ty + (e.clientY - d.y) / px;
    mapApply(false);
  });
  const stop = () => { if (mapState.drag) { mapState.drag = null; mapDraw(); } };
  svg.addEventListener('pointerup', stop);
  svg.addEventListener('pointercancel', stop);
  svg.addEventListener('keydown', (e) => {
    if (e.key === 'Escape') { mapHome(); return; }
    if (e.target.closest?.('.map-dot')) return;
    const step = 80 / mapPx(), key = e.key;
    if (key === '+' || key === '=') { mapZoomAt(1.4); e.preventDefault(); return; }
    if (key === '-') { mapZoomAt(1 / 1.4); e.preventDefault(); return; }
    if (key === 'ArrowLeft') mapState.tx += step; else if (key === 'ArrowRight') mapState.tx -= step;
    else if (key === 'ArrowUp') mapState.ty += step; else if (key === 'ArrowDown') mapState.ty -= step; else return;
    e.preventDefault();
    mapApply(true);
  });
  $('map-zoom-in').addEventListener('click', () => mapZoomAt(1.6));
  $('map-zoom-out').addEventListener('click', () => mapZoomAt(1 / 1.6));
  $('map-reset').addEventListener('click', mapHome);
  $('map-q').addEventListener('input', () => { mapState.query = $('map-q').value.trim(); mapSearch(false); });
  $('map-search').addEventListener('submit', (e) => { e.preventDefault(); mapState.query = $('map-q').value.trim(); mapSearch(true); });
  window.addEventListener('resize', () => { if (!$('map').hidden) mapApply(true); });
}

// Screen pixels per map unit at zoom 1.
const mapPx = () => Math.max(0.05, $('map-svg').getBoundingClientRect().width / MAP_W);

// Zooms around a point of the screen (the middle of the map when none is given).
function mapZoomAt(f, cx, cy) {
  const r = $('map-svg').getBoundingClientRect(), px = r.width / MAP_W;
  const sx = ((cx ?? r.left + r.width / 2) - r.left) / px, sy = ((cy ?? r.top + r.height / 2) - r.top) / px + MAP_TOP;
  const k = Math.min(80, Math.max(1, mapState.k * f)), g = k / mapState.k;
  mapState.tx = sx - (sx - mapState.tx) * g;
  mapState.ty = sy - (sy - mapState.ty) * g;
  mapState.k = k;
  mapApply(true);
}

// Flies to the place in about a second, like a map service: the point in the middle of the screen glides to the place while the zoom goes out a little on a long
// trip and then in. A user action (click, search), so it is animated even when the system asks for less motion; any touch of the map stops it.
// Back to the whole world with nothing selected: the place box is closed and the search is cleared.
function mapHome() {
  mapSelect(null);
  mapUserClose();
  $('map-q').value = '';
  mapState.query = '';
  mapSearch(false);
  mapFocus({ x: MAP_W / 2, y: MAP_TOP + MAP_H / 2 }, 1);
}

// The part of the world where the devices are, once at the start: a company in one country should not see a single dot on a whole world.
function mapFit(places) {
  if (!places.length) return;
  const xs = places.map((p) => p.x), ys = places.map((p) => p.y), r = $('map-svg').getBoundingClientRect(), h = r.height / mapPx();
  const x0 = Math.min(...xs), x1 = Math.max(...xs), y0 = Math.min(...ys), y1 = Math.max(...ys);
  const k = Math.min(9, MAP_W / (x1 - x0 + 160), h / (y1 - y0 + 120));
  if (k > 1.25) mapFocus({ x: (x0 + x1) / 2, y: (y0 + y1) / 2 }, k);
}

let mapAnim = 0;
function mapFocus(place, k) {
  const r = $('map-svg').getBoundingClientRect(), px = r.width / MAP_W, h = r.height / px, kEnd = Math.min(80, Math.max(1, k));
  const from = { k: mapState.k }, c0x = (MAP_W / 2 - mapState.tx) / from.k, c0y = (MAP_TOP + h / 2 - mapState.ty) / from.k;
  const dist = Math.hypot(place.x - c0x, place.y - c0y), dip = Math.log(1 + Math.min(3, (dist / (MAP_W / Math.min(from.k, kEnd))) * 2));
  cancelAnimationFrame(mapAnim);
  const t0 = performance.now(), ms = 1000, ease = (x) => (x < 0.5 ? 4 * x ** 3 : 1 - (-2 * x + 2) ** 3 / 2);
  const step = (now) => {
    const f = Math.min(1, (now - t0) / ms), e = ease(f);
    const kk = Math.max(1, Math.exp(Math.log(from.k) + (Math.log(kEnd) - Math.log(from.k)) * e - dip * Math.sin(Math.PI * f)));
    mapState.k = kk;
    mapState.tx = MAP_W / 2 - (c0x + (place.x - c0x) * e) * kk;
    mapState.ty = MAP_TOP + h / 2 - (c0y + (place.y - c0y) * e) * kk;
    mapApply(true);
    if (f < 1) mapAnim = requestAnimationFrame(step);
  };
  mapAnim = requestAnimationFrame(step);
}

function mapApply(redraw) {
  const k = mapState.k, r = $('map-svg').getBoundingClientRect(), h = r.height / (r.width / MAP_W);
  mapState.tx = Math.min(0, Math.max(MAP_W - MAP_W * k, mapState.tx));
  mapState.ty = Math.min(MAP_TOP * (1 - k), Math.max(MAP_TOP + h - (MAP_TOP + MAP_H) * k, mapState.ty));
  mapEls.world.setAttribute('transform', `translate(${mapState.tx} ${mapState.ty}) scale(${k})`);
  if (redraw) mapDraw();
}

// One circle per place with the number of sessions; zoomed in far enough, every session is its own dot around the place.
function mapDraw() {
  if (!mapEls.dots) return;
  const k = mapState.k, px = mapPx() * k, rad = (n) => n / px; // n is in screen pixels
  const g = mapEls.dots, q = mapState.query, marks = mapState.user?.marks ?? [], names = [];
  g.replaceChildren();
  for (const place of mapState.places) {
    const n = place.sessions.length, hit = place.sessions.some((s) => mapState.hits.has(s));
    if (k >= 14 && n > 1) {
      const head = svgEl('text', { x: place.x, y: place.y - rad(8.5) * Math.sqrt(n + 1) - rad(12), 'font-size': rad(14), 'text-anchor': 'middle', class: 'map-label place' });
      head.textContent = `${place.city || place.country} (${n})`;
      g.append(head);
      place.sessions.forEach((s, i) => {
        const a = i * 2.39996, d = rad(8.5) * Math.sqrt(i + 1), x = place.x + Math.cos(a) * d, y = place.y + Math.sin(a) * d;
        const isHit = mapState.hits.has(s);
        g.append(mapDot(x, y, rad(4), '', place, s, isHit ? 'hit' : q ? 'dim' : ''));
        if (isHit) {
          const tx = svgEl('text', { x: x + rad(9), y: y + rad(4), class: 'map-label', 'font-size': rad(11) });
          tx.textContent = s.user || s.device || '';
          g.append(tx);
        }
      });
    } else {
      const r = rad(Math.min(9 + Math.sqrt(n) * 3.2, 26));
      g.append(mapDot(place.x, place.y, r, n > 1 ? String(n) : '', place, null, hit ? 'hit' : q || marks.length ? 'dim' : '', place.exact ? '' : 'approx'));
      // the name of the place once, however many sessions come out there (many devices behind one provider address are one place)
      if ((k >= 2.5 && !marks.length) || hit) {
        names.push({ x: place.x, y: place.y, r, text: place.city || place.country, size: 12, cls: 'map-label' });
      }
    }
  }
  // the last places of the chosen user: a ring with the name of the place, the latest one filled
  marks.forEach((m, i) => {
    g.append(svgEl('circle', { cx: m.x, cy: m.y, r: rad(i === 0 ? 13 : 10), class: `map-user${i === 0 ? ' latest' : ''}` }));
    names.push({ x: m.x, y: m.y, r: rad(i === 0 ? 13 : 10), text: m.label, size: 13, cls: 'map-label place' });
  });
  const dots = marks.length ? marks.map((m) => ({ x: m.x, y: m.y, r: rad(12) })) : mapState.places.map((p) => ({ x: p.x, y: p.y, r: rad(Math.min(9 + Math.sqrt(p.sessions.length) * 3.2, 26)) }));
  mapNames(g, names, k >= 14 ? [] : dots, rad);
}

// Writes the names below, above, right or left of their dots, wherever nothing is in the way; the places come largest first. A name without a free spot is left
// out, it is still in the box at the dot and appears when zooming in.
function mapNames(g, names, dots, rad) {
  const taken = dots.map((d) => ({ x0: d.x - d.r, x1: d.x + d.r, y0: d.y - d.r, y1: d.y + d.r }));
  for (const n of names) {
    const s = rad(n.size), w = n.text.length * s * 0.58, gap = n.r + rad(4);
    const spots = [[n.x, n.y + gap + s * 0.8, 'middle'], [n.x, n.y - gap - s * 0.1, 'middle'], [n.x + gap, n.y + s * 0.35, 'start'], [n.x - gap, n.y + s * 0.35, 'end']];
    for (const [x, y, anchor] of spots) {
      const left = anchor === 'middle' ? x - w / 2 : anchor === 'start' ? x : x - w, box = { x0: left, x1: left + w, y0: y - s * 0.85, y1: y + s * 0.2 };
      if (taken.some((b) => box.x0 < b.x1 && box.x1 > b.x0 && box.y0 < b.y1 && box.y1 > b.y0)) continue;
      taken.push(box);
      const tx = svgEl('text', { x, y, 'font-size': s, 'text-anchor': anchor, class: n.cls });
      tx.textContent = n.text;
      g.append(tx);
      break;
    }
  }
}

function mapDot(x, y, r, label, place, session, state, extra) {
  const a = svgEl('g', { class: `map-dot ${state} ${extra ?? ''}`.trim(), tabindex: '0', role: 'button' });
  const who = session ? session.user || session.device || '' : `${place.sessions.length} ${mapUnit()}`;
  a.setAttribute('aria-label', `${place.city || place.country}: ${who}`);
  if (!session) a.append(svgEl('circle', { cx: x, cy: y, r: r * 1.45, class: 'map-halo' }), mapState.period === 'live' ? svgEl('circle', { cx: x, cy: y, r, class: 'map-pulse' }) : '');
  a.append(svgEl('circle', { cx: x, cy: y, r, class: 'map-core' }));
  if (label) {
    const tx = svgEl('text', { x, y: y + r * 0.34, 'font-size': r * 0.95, 'text-anchor': 'middle' });
    tx.textContent = label;
    a.append(tx);
  }
  const open = () => {
    mapSelect(place, session);
    if (!session && place.sessions.length > 1 && mapState.k < 14) { mapTip(null); mapFocus(place, 40); }
  };
  a.addEventListener('click', open);
  a.addEventListener('keydown', (e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); open(); } });
  a.addEventListener('mouseenter', () => mapTip(a, place, session));
  a.addEventListener('focus', () => mapTip(a, place, session));
  a.addEventListener('mouseleave', () => mapTip(null));
  a.addEventListener('blur', () => mapTip(null));
  return a;
}

// The information box at a dot (same look as the one in the day chart on Insights): the place, how many sessions, and who is there.
function mapTip(dot, place, session) {
  let tip = mapEls.tip;
  if (!tip) { tip = mapEls.tip = el('div', { class: 'daytip maptip', role: 'status', hidden: '' }); $('map-svg').parentElement.append(tip); }
  if (!dot) { tip.hidden = true; return; }
  const list = session ? [session] : place.sessions, where = [place.city, place.country].filter(Boolean).join(', ') || t('mapUnknown');
  const rows = list.slice(0, 8).map((s) => el('div', { text: `${s.user || '–'} · ${s.device || ''}${session ? ` · ${(s.machine ?? '').split('.')[0]} · ${s.group ?? ''}` : ''}` }));
  tip.replaceChildren(el('strong', { text: where }), el('div', { class: 'muted', text: place.exact || place.city === '' ? `${list.length} ${mapUnit()}` : `${list.length} ${mapUnit()} · ${t('mapApprox')}` }), ...rows,
    list.length > 8 ? el('div', { class: 'muted', text: `+${list.length - 8}` }) : '', !session && list.length > 1 ? el('div', { class: 'muted', text: t('mapClickZoom') }) : '');
  tip.hidden = false;
  const host = tip.parentElement.getBoundingClientRect(), r = dot.getBoundingClientRect();
  tip.style.left = `${Math.min(host.width - tip.offsetWidth - 4, Math.max(4, r.left - host.left + r.width / 2 - tip.offsetWidth / 2))}px`;
  const above = r.top - host.top - tip.offsetHeight - 8;
  tip.style.top = `${above >= 4 ? above : r.bottom - host.top + 8}px`;
}

// The devices of one place as a list below the map. The choice is kept when the data is refreshed.
const mapWho = (s) => `${s.user}|${s.device}`;
function mapSelect(place, only) {
  mapState.sel = place ? { key: place.key, only: only ? mapWho(only) : null } : null;
  if (place) mapShowPlace(place, only); else $('map-place').hidden = true;
}
function mapShowPlace(place, only) {
  const box = $('map-place'), list = only ? [only] : place.sessions;
  box.hidden = false;
  const close = el('button', { type: 'button', class: 'mapclose', text: '×', title: t('close'), 'aria-label': t('close') });
  close.addEventListener('click', () => mapSelect(null));
  const zoom = el('button', { type: 'button', text: t('mapZoomHere') });
  zoom.addEventListener('click', () => mapFocus(place, 40));
  box.replaceChildren(close, el('h3', { text: `${place.city ? `${place.city}, ` : ''}${place.country} (${list.length})` }),
    place.exact ? '' : el('p', { class: 'muted', text: t(place.city ? 'mapApproxCity' : 'mapApproxNone') }), zoom, mapTable(list));
}

const mapUnit = () => t(mapState.period === 'live' ? 'mapSessions' : 'mapDevices');
const mapPlaceText = (s) => [s.city, s.country].filter(Boolean).join(', ') + (s.network && s.network !== s.city ? `${s.city || s.country ? ' · ' : ''}${s.network}` : '');
function mapTable(list) {
  const live = mapState.period === 'live', history = (state.mapPeriods?.length ?? 1) > 1;
  const tbl = el('table', { class: 'smalltable' }), head = el('tr');
  for (const k of ['mapUser', 'mapDevice', 'mapPlace', 'mapWay', 'mapMachine', 'mapGroup', live ? 'mapSince' : 'mapLast', '']) head.append(el('th', { scope: 'col', text: k ? t(k) : '' }));
  tbl.append(el('thead', {}, head));
  const button = (key, who, fn) => { const b = el('button', { type: 'button', text: t(key), 'aria-label': `${t(key)}: ${who}` }); b.addEventListener('click', fn); return b; };
  tbl.append(el('tbody', {}, ...list.map((s) => {
    const pl = mapState.placeOf?.get(s), who = s.user || s.device || '';
    return el('tr', {}, cell(t('mapUser'), s.user || '–'), cell(t('mapDevice'), s.device || ''), cell(t('mapPlace'), mapPlaceText(s) || '–'), cell(t('mapWay'), wayText(s.way)),
      cell(t('mapMachine'), s.machine ? s.machine.split('.')[0] : ''), cell(t('mapGroup'), s.group || ''), cell(t(live ? 'mapSince' : 'mapLast'), s.at ? fmtTime(s.at) : ''),
      el('td', { class: 'rowbtns' }, pl ? button('mapShowOnMap', who, () => { $('map-svg').scrollIntoView({ behavior: 'smooth', block: 'center' }); mapFocus(pl, 40); mapSelect(pl, null); }) : '',
        s.sid && history ? button('mapUserPlaces', who, () => mapShowUser({ sid: s.sid, name: s.user }, true)) : '',
        s.sid ? button('insOpenUser', who, () => openUser(s.sid, s.user)) : ''));
  })));
  return el('div', { class: 'table-wrap' }, tbl);
}

// The last places of one user: as a list and as marked places on the map.
function mapUserClose() { mapState.user = null; $('map-user').hidden = true; mapDraw(); }
async function mapShowUser(user, move) {
  const mine = mapState.user = { ...user, marks: [] };
  const d = await userPlaces(user.sid).catch(() => null);
  if (mapState.user !== mine || state.view !== 'map') return;
  const box = $('map-user'), places = d?.places ?? [], seen = new Set();
  for (const p of places) {
    const loc = mapLocate(p.country, p.city), key = loc && `${Math.round(loc.x)}|${Math.round(loc.y)}`;
    if (loc && !seen.has(key)) { seen.add(key); mine.marks.push({ x: loc.x, y: loc.y, label: p.city || p.country }); }
  }
  const close = el('button', { type: 'button', class: 'mapclose', text: '×', title: t('close'), 'aria-label': t('close') });
  close.addEventListener('click', mapUserClose);
  const open = el('button', { type: 'button', text: t('insOpenUser') });
  open.addEventListener('click', () => openUser(user.sid, user.name));
  box.hidden = false;
  box.replaceChildren(close, el('h3', { text: t('plTitleOf', { name: user.name, days: d?.days ?? 30 }) }), places.length ? placeList(d) : el('p', { class: 'muted', text: t(!d || d.failed ? 'plFailed' : 'plNone') }),
    places.length && !mine.marks.length ? el('p', { class: 'muted', text: t('plNoPlace') }) : '', open);
  mapDraw();
  if (move) { if (mine.marks.length === 1) mapFocus(mine.marks[0], 6); else mapFit(mine.marks); box.scrollIntoView({ behavior: 'smooth', block: 'nearest' }); }
}

// Live filter: every letter typed narrows the dots (highlighted), and both lists below the map. The lists open while a search is active.
const mapMatches = (s, q) => [s.user, s.device, s.machine, s.group, s.city, s.country, s.network].some((v) => geoKey(v).includes(q));
function mapSearch(go) {
  const q = geoKey(mapState.query), res = $('map-results');
  mapState.hits = new Set();
  res.replaceChildren();
  if (q) {
    for (const s of [...mapState.places.flatMap((pl) => pl.sessions), ...mapState.unlocated]) if (mapMatches(s, q)) mapState.hits.add(s);
    res.append(el('p', { class: 'muted', text: mapState.hits.size ? t('mapFound', { n: mapState.hits.size }) : t('mapNoneFound') }));
    const first = [...mapState.hits].map((s) => mapState.placeOf.get(s)).find(Boolean);
    if (go && first) { mapFocus(first, mapState.hits.size === 1 ? 18 : 6); mapSelect(first, null); }
  }
  mapLists();
  mapDraw();
}

// The two lists under the map, closed by default: sessions with a known location and sessions without a usable one.
function mapLists() {
  const q = geoKey(mapState.query), open = (mapState.open ??= { located: false, unlocated: false });
  const make = (kind, all, key, hint) => {
    const host = $(`map-${kind}`), list = q ? all.filter((s) => mapMatches(s, q)) : all;
    host.hidden = all.length === 0;
    if (all.length === 0) { host.replaceChildren(); return; }
    const d = el('details', {}, el('summary', { text: t(key, { n: list.length }) }), hint ? el('p', { class: 'muted', text: hint }) : '', list.length ? mapTable(list.slice(0, 300)) : el('p', { class: 'muted', text: t('mapNoneFound') }));
    d.open = q ? true : open[kind];
    d.addEventListener('toggle', () => { if (!mapState.query) open[kind] = d.open; });
    host.replaceChildren(d);
  };
  make('located', mapState.places.flatMap((pl) => pl.sessions), 'mapLocated', '');
  make('unlocated', mapState.unlocated, 'mapUnlocated', t('mapUnlocatedHint'));
}

// Beside the map: how the devices come in, and the places with the most devices.
function mapSide(points) {
  const inside = (p) => (p.network && p.kind !== 'home' && p.kind !== 'vpn' ? 'own' : p.kind === 'home' || p.kind === 'vpn' ? 'vpn' : p.way === 'gateway' ? 'gateway' : p.way === 'direct' ? 'direct' : 'unknown');
  const total = points.length || 1, ways = ['own', 'gateway', 'vpn', 'direct', 'unknown'].map((k) => [k, points.filter((p) => inside(p) === k).length]).filter((w) => w[1] > 0);
  const row = (name, n, max, click, hint) => {
    const svg = svgEl('svg', { viewBox: '0 0 100 6', preserveAspectRatio: 'none', class: 'sidebar', 'aria-hidden': 'true' });
    svg.append(svgEl('rect', { class: 'trk', x: 0, y: 0, width: 100, height: 6 }), svgEl('rect', { class: 'val', x: 0, y: 0, width: Math.max(1.5, (n / max) * 100), height: 6 }));
    const kids = [el('span', { class: 'sn', text: name }), el('span', { class: 'sv', text: `${n} · ${Math.round((n / total) * 100)} %` }), svg], box = el(click ? 'button' : 'div', { class: 'siderow', ...(click ? { type: 'button' } : {}), ...(hint ? { title: hint } : {}) }, ...kids);
    if (click) box.addEventListener('click', click);
    return box;
  };
  const max = mapState.places[0]?.sessions.length ?? 1;
  $('map-side').replaceChildren(el('h3', { text: t('mapWays') }), ...(ways.length ? ways.map(([k, n]) => row(t(`mapWay_${k}`), n, total, null, t(`mapWayTip_${k}`))) : [el('p', { class: 'muted', text: '–' })]),
    ...(mapState.places.length ? [el('h3', { text: t('mapTop') }), ...mapState.places.slice(0, Math.max(3, 7 - ways.length)).map((pl) => row(pl.city || pl.country, pl.sessions.length, max, () => { mapFocus(pl, 9); mapSelect(pl, null); }))] : []));
}

// Why (part of) the map is empty, in plain words; how to enter the offices is folded and only for administrators.
function mapWhy(d) {
  const box = $('map-why'), none = d.points.length > 0 && mapState.places.length === 0, some = mapState.unlocated.length, admin = !!state.caps.admin;
  box.hidden = d.points.length === 0 || some === 0;
  if (box.hidden) return;
  const longer = none && ['live', '1h', '12h', '24h'].includes(d.period) && (state.mapPeriods?.length ?? 1) > 1;
  const tips = [d.citrixFields === false ? 'mapWhyNoFields' : 'mapWhyEmpty', longer ? 'mapWhyLonger' : null, !admin && !d.networks ? 'mapWhyNetworks' : null].filter(Boolean);
  box.classList.toggle('strong', none);
  box.replaceChildren(el('strong', { text: t(none ? 'mapWhyNone' : 'mapWhySome', { n: some, m: d.points.length }) }), ...tips.map((k) => el('p', { text: t(k) })), admin ? mapSetup(d.unnamed ?? []) : '');
}
function mapSetup(nets) {
  const sample = JSON.stringify({ Environment: { Locations: [{ Name: t('mapSetupName'), Networks: [nets[0]?.network ?? '10.20.0.0/16'], Country: 'Germany', City: 'Berlin', Kind: 'Office' }] } }, null, 2).split('\n').slice(1, -1).map((l) => l.slice(2)).join('\n');
  return keepOpen(el('details', {}, el('summary', { text: t('mapSetup') }), el('ol', {},
    el('li', {}, t(nets.length ? 'mapSetup1' : 'mapSetup1None'), nets.length ? el('ul', {}, ...nets.map((n) => el('li', { text: t('mapSetupNet', { net: n.network, n: n.devices }) }))) : ''),
    el('li', {}, t('mapSetup2'), el('pre', { text: sample })), el('li', { text: t('mapSetup3') }))), 'map-setup');
}

function mapPeriods() {
  const box = $('map-periods');
  box.replaceChildren(...(state.mapPeriods ?? ['live']).map((p) => {
    const b = el('button', { type: 'button', text: t(`mapPeriod_${p}`), 'aria-pressed': String(p === mapState.period) });
    b.addEventListener('click', () => {
      if (mapState.period === p) return;
      mapState.period = p;
      for (const x of box.children) x.setAttribute('aria-pressed', String(x === b));
      $('map-svg').parentElement.setAttribute('aria-busy', 'true');
      $('map-facts').textContent = t('refreshing');
      load();
    });
    return b;
  }));
  box.hidden = box.children.length < 2;
}

function mapRender() {
  const d = mapState.data, nameless = d.points.filter((x) => !x.user).length, users = new Set(d.points.map((p) => p.user).filter(Boolean)).size, live = d.period === 'live';
  const fact = (n, key) => el('span', {}, el('strong', { text: String(n) }), ` ${t(key)}`);
  $('map-facts').replaceChildren(fact(d.points.length, live ? 'mapFactLive' : 'mapFactDevices'), fact(users, 'mapFactUsers'), fact(mapState.places.length, 'mapFactPlaces'),
    d.truncated ? el('span', { class: 'missing', text: `▲ ${t('mapTruncated')}` }) : '',
    live && nameless ? el('span', { class: 'muted', text: t('mapNoName', { n: nameless, a: d.noUserId ?? 0, b: d.unresolved ?? 0 }) }) : '');
  mapPeriods();
  mapSide(d.points);
  mapWhy(d);
  mapSearch(false);
}

async function loadMap() {
  const seq = ++mapState.seq, period = mapState.period;
  const r = await fetch(freshly(`api/helpdesk/insights/map?period=${encodeURIComponent(period)}`), { credentials: 'same-origin' });
  if (seq !== mapState.seq) return;   // another period was chosen meanwhile
  $('map-svg').parentElement.removeAttribute('aria-busy');
  if (r.status === 403) { showView('mine'); return; }
  if (r.status === 429) { setStatus(t('rateLimited'), true); return; }
  if (r.status === 503) { setStatus(t('unavailable'), true); return; }
  if (!r.ok) throw new Error(String(r.status));
  const data = await r.json();
  await mapGeo();
  if (seq !== mapState.seq) return;
  mapState.data = data;
  loaded();
  mapInit();
  mapBuild(data);
  mapRender();
  mapApply(true);
  // what was chosen before the refresh stays chosen
  const sel = mapState.sel, place = sel && mapState.places.find((p) => p.key === sel.key);
  if (place) mapShowPlace(place, sel.only ? place.sessions.find((s) => mapWho(s) === sel.only) : null); else if (sel) mapSelect(null);
  const want = mapState.wantUser;
  mapState.wantUser = null;
  if (want) { mapState.fitted = true; await mapShowUser(want, true); }
  else if (!mapState.fitted && mapState.places.length) { mapState.fitted = true; mapFit(mapState.places); }
}
