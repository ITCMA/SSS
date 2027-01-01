// Run from any directory with Node 22+. All fixtures and lookups are local.
const fs = require('node:fs'), vm = require('node:vm'), path = require('node:path');
const assert = require('node:assert/strict');
const root = path.resolve(__dirname, '../../src/Sss.Web/wwwroot');
const ctx = vm.createContext({ t: key => key, TextEncoder, DecompressionStream, Blob, Uint8Array, URL });
for (const name of ['worldmap.js', 'offline.js']) vm.runInContext(fs.readFileSync(path.join(root, name), 'utf8'), ctx);
const geo = JSON.parse(fs.readFileSync(path.join(root, 'geo/world.json')));
assert.ok(geo.places.length > 200000);
geo.places.push(['Twin Test', '', 'DE', 50, 1], ['Twin Test', '', 'DE', 51, 1]);
ctx.mapIndex(geo);
for (const [city, quality] of [['Twin Test', 'geoAmbiguous'], ['No Such City XYZ', 'geoMissing'], ['', 'geoCountry']]) {
  const p = { city, country: 'DE' };
  assert.equal(ctx.mapLocate(p), null);
  assert.equal(p.quality, quality);
}
const berlin = ctx.mapLocate({ city: 'Berlin', country: 'Germany' });
assert.ok(berlin && Math.abs(berlin.x - 1934) < 1);
const p = { latitude: 0, longitude: 0, source: 'network', city: 'Twin Test', country: 'DE' };
assert.equal(ctx.mapLocate(p).x, 1800);
assert.equal(p.quality, 'geoSite');
const points = [1, 2].map(x => ({ x, y: 1, sessions: [{}] }));
assert.equal(ctx.mapClusters(points, 1).length, 1);
assert.equal(ctx.mapClusters(points, 80).length, 2);
assert.equal(points[0].x, 1);
const patch = JSON.parse(ctx.configPatch(new Map([['Environment:OfflineGeoIp', true], ['RefreshSeconds', 60]])));
assert.deepEqual(patch, { Sss: { Environment: { OfflineGeoIp: true }, RefreshSeconds: 60 } });
(async () => {
  await assert.rejects(ctx.unpackCity(new Blob(['invalid'])));
  const bytes = Buffer.concat([Buffer.from([171,205,239]), Buffer.from('MaxMind.com')]);
  const input = new Blob([require('node:zlib').gzipSync(bytes)]);
  input.name = 'fixture.mmdb.gz';
  assert.equal((await ctx.unpackCity(input)).size, bytes.length);
  console.log('Offline map, clustering, draft export and gzip checks passed.');
})().catch(err => { console.error(err); process.exitCode = 1; });

// Exercise adding, editing and removing a list entry through the schema widget.
ctx.t = key => key;
ctx.el = (tag, props, ...children) => ({ tag, ...props, children, setAttribute() {},
  append(...items) { this.children.push(...items); },
  replaceChildren(...items) { this.children = items; },
  addEventListener(event, callback) { this[event] = callback; } });
for (const [schema, text, expected] of [
  [{ type: 'string' }, 'test', 'test'],
  [{ type: 'string', enum: ['Office', 'Home'] }, 'Home', 'Home']
]) {
  let result;
  const widget = ctx.editControl('field', schema, '', v => { result = v; });
  if (schema.enum) assert.equal(widget.tag, 'select');
  widget.value = text;
  widget.input();
  assert.equal(result, expected);
}
let result;
const list = ctx.editControl('field', { type: 'array', items: { type: 'string' } },
  ['first'], value => { result = value; });
list.children.at(-1).onclick();
assert.equal(typeof result, 'symbol');
const [added, removeAdded] = list.children[1].children;
added.value = 'second';
added.input();
assert.equal(JSON.stringify(result), '["first","second"]');
removeAdded.onclick();
assert.equal(JSON.stringify(result), '["first"]');
list.children[0].children[1].onclick();
assert.equal(JSON.stringify(result), '[]');
