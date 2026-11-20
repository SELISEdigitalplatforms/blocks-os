// Replaces the retired hosts (logic, localization, data, monitor) with the os host in the root database's configuration,
// for one environment (dev, stg or prod). Re-runnable: a second run finds nothing to change.
//
//   KeyValueStores   { Key in SECRET_KEYS }          every string inside Value (flat "FrontendRuntime:X" keys and nested
//                                                    sub-documents alike)
//   Secrets          { SecretKey in SECRET_KEYS }    every string inside KeyPairs (the legacy collection; some services
//                                                    still read it)
//   LmtArchiveRestoreConfigurations                  NotificationConfig.NotificationUrl
//   OidcClientRegistrations, IdentityProviders       every *RedirectUris array: the os-host form of each old-host URI is
//                                                    ADDED; the old URI stays until the cleanup step
//   OIDCClientCredentials                            RedirectUri is a single value: reported only, never changed
//
// Heartbeat and alert URLs (any value containing "/health/ping", and the keys PingUrl / AlertServiceUrl) are left alone:
// repoint-monitor-urls.js handles them, because their paths change too.
//
// Only the host inside a URL is replaced ("//old-host" followed by end, ":", "/", "?", "#" or whitespace), so a value
// like "https://dev-logic.example.com/api/Notifier/X" keeps its path. A value that still names an old host afterwards
// (no scheme) is reported and left as it is.
//
// Settings (environment only; no connection string on a command line or in a file):
//   ROOT_MONGO_URI      connection string of the root database's server
//   ROOT_DB             name of the root database
//   HOST_MAP            old=new pairs, comma separated, e.g.
//                       dev-logic.blocksdevelopers.com=dev-os.blocksdevelopers.com,dev-data.blocksdevelopers.com=dev-os.blocksdevelopers.com
//   SECRET_KEYS         comma separated (default: the six app documents below)
//   APPLY=true          write (default: dry run, which only prints what it would change)
//   EXPECTED_DB         must equal ROOT_DB for a write (and for a restore)
//   EXPECTED_HOST       must be one of the hosts of ROOT_MONGO_URI (with or without the port) for a write
//   SKIP_HOST_CHECK=true   do not require each new host to answer GET /ping with JSON before writing (not recommended)
//   RESTORE_FROM        name of a backup collection written by an earlier APPLY run: puts every backed-up document back
//                       (dry run unless APPLY=true)
//
//   ./run.sh <env> retire   (or: mongosh --nodb --quiet --file retire-hosts.js)
//
// Before the first write the touched documents are copied whole to HostRetirement_backup_<UTC stamp> in ROOT_DB; the
// name is printed. Each field is changed only while it still holds the value read (compare-and-set).
// Output: one line per field (would change, changed, already ok, skipped, refused, ...) with the document key, field path
// and old -> new host only; values themselves are never printed. A totals line follows. Exit 0 when nothing was refused,
// 1 otherwise.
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

  function uriHosts(u) {
    const m = u.match(/^mongodb(?:\+srv)?:\/\/(?:[^@/]*@)?([^/?]+)/);
    return m ? m[1].split(',').flatMap((h) => [h, h.replace(/:\d+$/, '')]) : [];
  }
  if (apply) {
    if (env('EXPECTED_DB') !== dbName) fail('APPLY=true needs EXPECTED_DB equal to ROOT_DB');
    if (!uriHosts(uri).includes(env('EXPECTED_HOST'))) fail('APPLY=true needs EXPECTED_HOST to be a host of ROOT_MONGO_URI');
  } else if (env('EXPECTED_DB') && env('EXPECTED_DB') !== dbName) fail('EXPECTED_DB does not equal ROOT_DB');

  const db = Mongo(uri).getDB(dbName);
  const totals = {};
  const count = (k) => { totals[k] = (totals[k] || 0) + 1; };
  const line = (status, where, detail) => { count(status); print(`${status}: ${where}${detail ? ' ' + detail : ''}`); };

  // ---------------------------------------------------------------- restore
  if (restoreFrom) {
    if (!/^HostRetirement_backup_\d{8}T\d{6}Z$/.test(restoreFrom)) fail('RESTORE_FROM must be a HostRetirement_backup_<stamp> collection');
    if (!db.getCollectionNames().includes(restoreFrom)) fail(`${restoreFrom} does not exist in ${dbName}`);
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
  const esc = (s) => s.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
  const rules = pairs.map(([o, n]) => ({ o, n, re: new RegExp(`(?<=//)${esc(o)}(?=$|[:/?#\\s])`, 'gi'), any: new RegExp(esc(o), 'i') }));
  const swap = (v) => rules.reduce((s, r) => s.replace(r.re, r.n), v);
  const hostsIn = (v) => rules.filter((r) => r.any.test(v)).map((r) => r.o);
  const newHosts = [...new Set(rules.map((r) => r.n))];
  const secretKeys = env('SECRET_KEYS') ? env('SECRET_KEYS').split(',').map((s) => s.trim()).filter(Boolean) : DEFAULT_SECRET_KEYS;

  // ---------------------------------------------------------------- new hosts must answer
  if (env('SKIP_HOST_CHECK') !== 'true') {
    for (const h of newHosts) {
      let ok = false, why = '';
      try {
        const r = await fetch(`https://${h}/ping`);
        ok = r.ok && /json/i.test(r.headers.get('content-type') || '');
        why = `${r.status} ${r.headers.get('content-type') || ''}`;
      } catch (e) { why = e.message; }
      if (ok) line('host ok', h);
      else if (apply) fail(`new host ${h} does not answer GET /ping with JSON (${why})`);
      else line('host NOT ok (an apply would be refused)', h, `(${why})`);
    }
  }

  // ---------------------------------------------------------------- walk
  function* strings(node, path) {
    if (typeof node === 'string') { yield [path, node]; return; }
    if (node && typeof node === 'object' && !(node instanceof Date) && !(node._bsontype)) {
      for (const [k, v] of Object.entries(node)) yield* strings(v, path ? `${path}.${k}` : k);
    }
  }

  const stamp = new Date().toISOString().replace(/[-:]/g, '').replace(/\.\d+Z$/, 'Z');
  const backupName = `HostRetirement_backup_${stamp}`;
  const backedUp = new Set();
  function backup(coll, doc, label) {
    const id = `${coll}|${String(doc._id)}`;
    if (!apply || backedUp.has(id)) return;
    if (!backedUp.size) print(`backup: ${backupName}`);
    db[backupName].insertOne({ sourceCollection: coll, docId: doc._id, label, document: doc, backedUpAt: new Date() });
    backedUp.add(id);
  }

  // Replaces old hosts in every string under `root` of the matching documents.
  function replaceIn(coll, filter, root, labelOf) {
    const docs = db[coll].find(filter).toArray();
    for (const doc of docs) {
      const label = labelOf(doc);
      const now = new Date();
      for (const [path, v] of strings(root ? doc[root] : doc, root)) {
        if (!hostsIn(v).length) continue;
        const where = `${coll} ${label} ${path}`;
        const short = (h) => hostsIn(h).join(',') || newHosts.find((n) => h.includes(n)) || '?';
        if (MONITOR_KEY.test(path) || MONITOR_VALUE.test(v)) { line('skipped (monitor script)', where); continue; }
        const segs = path.split('.');
        if (segs.some((s) => s.startsWith('$') || s === '')) { line('refused (field name not addressable)', where); continue; }
        const nv = swap(v);
        if (nv === v) { line('left (old host is not inside a URL)', where); continue; }
        const leftover = hostsIn(nv).length ? ' (an old host stays outside a URL)' : '';
        if (!apply) { line('would change', where, `${short(v)} -> ${rules.find((r) => r.any.test(v)).n}${leftover}`); continue; }
        backup(coll, doc, label);
        const set = { [path]: nv };
        if ('LastUpdatedDate' in doc) set.LastUpdatedDate = now;
        const r = db[coll].updateOne({ _id: doc._id, [path]: v }, { $set: set });
        line(r.modifiedCount ? 'changed' : 'refused (value changed meanwhile)', where, `${short(v)} -> ${rules.find((x) => x.any.test(v)).n}${leftover}`);
      }
    }
    return docs.length;
  }

  // 1. KeyValueStores and Secrets
  for (const k of secretKeys) {
    const n1 = replaceIn('KeyValueStores', { Key: k }, 'Value', (d) => d.Key);
    const n2 = db.getCollectionNames().includes('Secrets') ? replaceIn('Secrets', { SecretKey: k }, 'KeyPairs', (d) => d.SecretKey) : 0;
    if (!n1 && !n2) line('missing', k, '(in neither KeyValueStores nor Secrets)');
  }

  // 2. LMT archive/restore notification URL
  if (db.getCollectionNames().includes('LmtArchiveRestoreConfigurations')) {
    replaceIn('LmtArchiveRestoreConfigurations', { 'NotificationConfig.NotificationUrl': { $type: 'string' } }, 'NotificationConfig', (d) => String(d._id));
  }

  // 3. OIDC redirect URIs: add the os-host form, keep the old one
  for (const coll of ['OidcClientRegistrations', 'IdentityProviders']) {
    if (!db.getCollectionNames().includes(coll)) continue;
    for (const doc of db[coll].find().toArray()) {
      const label = doc.ClientId || doc.Name || String(doc._id);
      for (const [field, arr] of Object.entries(doc)) {
        if (!/RedirectUris$/i.test(field) || !Array.isArray(arr)) continue;
        const add = [...new Set(arr.filter((u) => typeof u === 'string' && hostsIn(u).length).map(swap).filter((u) => !arr.includes(u)))];
        const where = `${coll} ${label} ${field}`;
        if (!add.length) { if (arr.some((u) => typeof u === 'string' && hostsIn(u).length)) line('already ok', where); continue; }
        if (!apply) { line('would add', where, `${add.length} os-host URI(s)`); continue; }
        backup(coll, doc, label);
        const set = 'LastUpdatedDate' in doc ? { $set: { LastUpdatedDate: new Date() } } : {};
        const r = db[coll].updateOne({ _id: doc._id }, { $addToSet: { [field]: { $each: add } }, ...set });
        line(r.modifiedCount ? 'added' : 'already ok', where, `${add.length} os-host URI(s)`);
      }
    }
  }

  // 4. Single-value redirect URIs: report only
  if (db.getCollectionNames().includes('OIDCClientCredentials')) {
    for (const doc of db.OIDCClientCredentials.find({ RedirectUri: { $type: 'string' } }).toArray()) {
      if (hostsIn(doc.RedirectUri).length) line('review by hand', `OIDCClientCredentials ${doc.ClientId || doc._id} RedirectUri`, `(${hostsIn(doc.RedirectUri).join(',')}; single value, not changed)`);
    }
  }

  print(`totals: ${JSON.stringify(totals)}${apply && backedUp.size ? ` backup=${backupName}` : ''}`);
  quit(Object.keys(totals).some((k) => k.startsWith('refused')) ? 1 : 0);
}

main().catch((e) => { print(`refused: ${(e && e.message) || e}`); quit(1); });
