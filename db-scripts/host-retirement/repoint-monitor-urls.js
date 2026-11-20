// Repoints the stored monitor, heartbeat and alert URLs from the retired hosts to the os host, for one environment.
// Re-runnable: a second run finds nothing to change.
//
//   MonitorConfigurations.Url                      uptime checks
//   BlocksServicesHealthConfigurations.Endpoint    heartbeat rows of the services
//   KeyValueStores.Value / Secrets.KeyPairs        of SECRET_KEYS: PingUrl, AlertServiceUrl and any value with "/health/ping"
//
// A URL is only switched to a candidate that really answers on the new host, because the paths moved as well as the
// hosts (the heartbeat is GET /api/Health/Ping/{id} in blocks-os-net-react, and any unknown path returns the console's
// HTML page with 200). Candidates, in order:
//   1. the same URL with the host swapped
//   2. for a path starting with /health/ping/: the same path under /api
// A candidate passes when GET returns 2xx and is not an HTML page. Exceptions:
//   - a heartbeat base (path ending in /health/ping, the id is appended by the caller) passes when a URL under it passed
//   - a page check (MonitorConfigurations with a path outside /api and not /ping, e.g. /app/<id>/health) passes on any
//     2xx, HTML included; it is reported as a page check
// A URL with no passing candidate is reported "needs review" and left as it is. Heartbeat paths (/health/ping/<id>) are
// probed with a dummy id, because a GET there records a heartbeat for that id.
//
// Uptime checks that watch a retired host itself (path "/" or "/ping" on an old host) would all become duplicate checks
// of the os host; they are switched off (IsActive=false), not repointed. RETIRED_CHECKS=repoint repoints them instead.
//
// Settings (environment only; no connection string on a command line or in a file):
//   ROOT_MONGO_URI, ROOT_DB, HOST_MAP, SECRET_KEYS, APPLY, EXPECTED_DB, EXPECTED_HOST, RESTORE_FROM: as in retire-hosts.js
//   RETIRED_CHECKS      off (default) | repoint
//
//   ./run.sh <env> monitor   (or: mongosh --nodb --quiet --file repoint-monitor-urls.js)
//
// Backup, compare-and-set, output and exit code as in retire-hosts.js (backup collection MonitorRepoint_backup_<stamp>).
// Values are not printed except monitor URLs, which carry no secret (ids are shortened).
'use strict';

// mongosh only allows await inside an async function in a --file script.
async function main() {

  const DEFAULT_SECRET_KEYS = ['os-net-react', 'release', 'utilities', 'agents', 'studio', 'iam'].map((k) => `blocks-secret-${k}`);
  const MONITOR_KEY = /(^|[.:])(PingUrl|AlertServiceUrl)$/;
  const MONITOR_VALUE = /\/health\/ping/i;

  const env = (k) => (process.env[k] || '').trim();
  const fail = (m) => { print(`refused: ${m}`); quit(1); };

  const uri = env('ROOT_MONGO_URI') || fail('ROOT_MONGO_URI is not set');
  const dbName = env('ROOT_DB') || fail('ROOT_DB is not set');
  const apply = env('APPLY') === 'true';
  const restoreFrom = env('RESTORE_FROM');
  const retiredChecks = env('RETIRED_CHECKS') || 'off';
  if (!['off', 'repoint'].includes(retiredChecks)) fail('RETIRED_CHECKS must be off or repoint');

  function uriHosts(u) {
    const m = u.match(/^mongodb(?:\+srv)?:\/\/(?:[^@/]*@)?([^/?]+)/);
    return m ? m[1].split(',').flatMap((h) => [h, h.replace(/:\d+$/, '')]) : [];
  }
  if (apply) {
    if (env('EXPECTED_DB') !== dbName) fail('APPLY=true needs EXPECTED_DB equal to ROOT_DB');
    if (!uriHosts(uri).includes(env('EXPECTED_HOST'))) fail('APPLY=true needs EXPECTED_HOST to be a host of ROOT_MONGO_URI');
  } else if (env('EXPECTED_DB') && env('EXPECTED_DB') !== dbName) fail('EXPECTED_DB does not equal ROOT_DB');

  const db = Mongo(uri).getDB(dbName);
  const has = (c) => db.getCollectionNames().includes(c);
  const totals = {};
  const line = (status, where, detail) => { totals[status] = (totals[status] || 0) + 1; print(`${status}: ${where}${detail ? ' ' + detail : ''}`); };

  // ---------------------------------------------------------------- restore
  if (restoreFrom) {
    if (!/^MonitorRepoint_backup_\d{8}T\d{6}Z$/.test(restoreFrom)) fail('RESTORE_FROM must be a MonitorRepoint_backup_<stamp> collection');
    if (!has(restoreFrom)) fail(`${restoreFrom} does not exist in ${dbName}`);
    for (const b of db[restoreFrom].find().toArray()) {
      const where = `${b.sourceCollection} ${b.label}`;
      if (!apply) { line('would restore', where); continue; }
      const r = db[b.sourceCollection].replaceOne({ _id: b.docId }, b.document);
      line(r.matchedCount ? 'restored' : 'refused (document gone)', where);
    }
    print(`totals: ${JSON.stringify(totals)}`);
    quit(totals['refused (document gone)'] ? 1 : 0);
  }

  // ---------------------------------------------------------------- host map
  const pairs = env('HOST_MAP').split(',').map((s) => s.trim()).filter(Boolean).map((p) => p.split('=').map((x) => x.trim().toLowerCase()));
  if (!pairs.length) fail('HOST_MAP is not set');
  for (const p of pairs) if (p.length !== 2 || !/^[a-z0-9.-]+$/.test(p[0]) || !/^[a-z0-9.-]+$/.test(p[1]) || p[0] === p[1]) fail(`bad HOST_MAP entry "${p.join('=')}"`);
  const oldHost = (u) => { try { const h = new URL(u).hostname.toLowerCase(); return pairs.find((p) => p[0] === h); } catch { return undefined; } };
  const secretKeys = env('SECRET_KEYS') ? env('SECRET_KEYS').split(',').map((s) => s.trim()).filter(Boolean) : DEFAULT_SECRET_KEYS;
  const shortUrl = (u) => u.replace(/([0-9a-f]{8})-[0-9a-f-]{27}/gi, '$1…').replace(/\?.*$/, '?…');

  // ---------------------------------------------------------------- probing
  const probed = new Map();
  async function probe(u) {
    if (probed.has(u)) return probed.get(u);
    let res;
    try {
      const r = await fetch(u, { redirect: 'manual' });
      const ct = r.headers.get('content-type') || '';
      res = { status: r.status, ok: r.status >= 200 && r.status < 300, html: /text\/html/i.test(ct) };
    } catch (e) { res = { status: 0, ok: false, html: false, err: e.message }; }
    probed.set(u, res);
    return res;
  }
  function candidates(u, map) {
    const url = new URL(u);
    url.hostname = map[1];
    const out = [url.toString()];
    if (/^\/health\/ping\//i.test(url.pathname)) { const a = new URL(url); a.pathname = `/api${url.pathname}`; out.push(a.toString()); }
    return out;
  }
  const isBase = (u) => /\/health\/ping\/?$/i.test(new URL(u).pathname);
  const isRetiredSelfCheck = (u) => ['/', '/ping'].includes(new URL(u).pathname.replace(/\/+$/, '') || '/');
  const isPageCheck = (u) => { const p = new URL(u).pathname; return !/^\/api\//i.test(p) && p !== '/ping'; };

  // Gathers every URL to repoint first, so heartbeat bases can be judged by the URLs under them.
  const items = [];
  function* strings(node, path) {
    if (typeof node === 'string') { yield [path, node]; return; }
    if (node && typeof node === 'object' && !(node instanceof Date) && !node._bsontype) for (const [k, v] of Object.entries(node)) yield* strings(v, path ? `${path}.${k}` : k);
  }
  if (has('MonitorConfigurations')) for (const d of db.MonitorConfigurations.find({ Url: { $type: 'string' } }).toArray()) {
    const m = oldHost(d.Url); if (m) items.push({ coll: 'MonitorConfigurations', doc: d, path: 'Url', value: d.Url, map: m, label: `${d.Name || ''} ${d._id}`.trim(), uptime: true });
  }
  if (has('BlocksServicesHealthConfigurations')) for (const d of db.BlocksServicesHealthConfigurations.find({ Endpoint: { $type: 'string' } }).toArray()) {
    const m = oldHost(d.Endpoint); if (m) items.push({ coll: 'BlocksServicesHealthConfigurations', doc: d, path: 'Endpoint', value: d.Endpoint, map: m, label: d.ServiceName || String(d._id) });
  }
  for (const k of secretKeys) for (const [coll, field, root] of [['KeyValueStores', 'Key', 'Value'], ['Secrets', 'SecretKey', 'KeyPairs']]) {
    if (!has(coll)) continue;
    for (const d of db[coll].find({ [field]: k }).toArray()) for (const [path, v] of strings(d[root], root)) {
      if (!(MONITOR_KEY.test(path) || MONITOR_VALUE.test(v))) continue;
      const m = oldHost(v); if (m) items.push({ coll, doc: d, path, value: v, map: m, label: k });
    }
  }

  // Probe concrete URLs first, then judge bases.
  for (const it of items) {
    if (it.uptime && isRetiredSelfCheck(it.value) && retiredChecks === 'off') { it.action = 'off'; continue; }
    if (isBase(it.value)) { it.action = 'base'; continue; }
    const page = it.uptime && isPageCheck(it.value);
    for (const c of candidates(it.value, it.map)) {
      // A GET on a heartbeat URL IS a heartbeat: probe with a dummy id so no real job is marked alive.
      const r = await probe(c.replace(/(\/health\/ping\/)[^/?#]+/i, '$100000000-0000-0000-0000-000000000000'));
      if (r.ok && (page || !r.html)) { it.action = 'set'; it.next = c; it.page = page; break; }
      it.why = r.err || `${r.status}${r.html ? ' html' : ''}`;
    }
    if (!it.action) it.action = 'review';
  }
  for (const it of items.filter((x) => x.action === 'base')) {
    const c = candidates(it.value, it.map).map((x) => x.replace(/\/+$/, ''));
    const hit = c.find((b) => [...probed.entries()].some(([u, r]) => r.ok && !r.html && u.toLowerCase().startsWith(`${b.toLowerCase()}/`)));
    if (hit) { it.action = 'set'; it.next = hit; } else { it.action = 'review'; it.why = 'no URL under this base answered'; }
  }

  // ---------------------------------------------------------------- write
  const stamp = new Date().toISOString().replace(/[-:]/g, '').replace(/\.\d+Z$/, 'Z');
  const backupName = `MonitorRepoint_backup_${stamp}`;
  const backedUp = new Set();
  function backup(it) {
    const id = `${it.coll}|${String(it.doc._id)}`;
    if (backedUp.has(id)) return;
    if (!backedUp.size) print(`backup: ${backupName}`);
    db[backupName].insertOne({ sourceCollection: it.coll, docId: it.doc._id, label: it.label, document: it.doc, backedUpAt: new Date() });
    backedUp.add(id);
  }
  for (const it of items) {
    const where = `${it.coll} ${it.label} ${it.path}`;
    const stampSet = 'LastUpdatedDate' in it.doc ? { LastUpdatedDate: new Date() } : {};
    if (it.action === 'review') { line('needs review (left as it is)', where, `${shortUrl(it.value)} (${it.why})`); continue; }
    if (it.action === 'off') {
      if (it.doc.IsActive === false) { line('already off', where, shortUrl(it.value)); continue; }
      if (!apply) { line('would switch off (checks a retired host)', where, shortUrl(it.value)); continue; }
      backup(it);
      const r = db[it.coll].updateOne({ _id: it.doc._id, Url: it.value }, { $set: { IsActive: false, ...stampSet } });
      line(r.modifiedCount ? 'switched off' : 'refused (value changed meanwhile)', where, shortUrl(it.value));
      continue;
    }
    const detail = `${shortUrl(it.value)} -> ${shortUrl(it.next)}${it.page ? ' (page check)' : ''}`;
    if (!apply) { line('would change', where, detail); continue; }
    backup(it);
    const r = db[it.coll].updateOne({ _id: it.doc._id, [it.path]: it.value }, { $set: { [it.path]: it.next, ...stampSet } });
    line(r.modifiedCount ? 'changed' : 'refused (value changed meanwhile)', where, detail);
  }
  if (!items.length) line('nothing to do', dbName);

  print(`totals: ${JSON.stringify(totals)}${backedUp.size ? ` backup=${backupName}` : ''}`);
  quit(Object.keys(totals).some((k) => k.startsWith('refused')) ? 1 : 0);
}

main().catch((e) => { print(`refused: ${(e && e.message) || e}`); quit(1); });
