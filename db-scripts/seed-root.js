// Sets up the root database of one environment (dev, stg or prod) for blocks-os-net-react. One run does all of it:
//
//   allowedApis       $addToSet into IdentityConfigurations.AllowedApis (the collection must hold exactly one document)
//   healthRows        inserts each row into BlocksServicesHealthConfigurations unless a row with its ServiceName exists;
//                     an existing row is never changed
//   healthChecksOff   sets HealthCheckEnabled=false on the rows of these ServiceNames (a later step: only after the old
//                     services have stopped)
//   managedServices   inserts each document into BlocksManagedServices unless one with its ServiceId exists
//   secret document   KeyValueStores { Key: "blocks-secret-os-net-react" }, merged inside the database from the five old
//                     secret documents (never from a file); see "Secret document" below
//
// The first four come from the seed file (SEED_FILE), which is prepared per environment and never kept in git:
//   { "allowedApis": ["api/os/..."], "healthRows": [{...}], "healthChecksOff": ["blocks-os"], "managedServices": [{...}] }
// Every key is optional; `{}` sets up only the secret document. The file is read as MongoDB Extended JSON, so an export's
// {"$date": ...} or {"$oid": ...} keeps its type.
//
// Settings (environment only; no connection string on a command line or in a file):
//   ROOT_MONGO_URI            connection string of the root database's server
//   ROOT_DB                   name of the root database
//   SEED_FILE                 path to the root seed JSON
//   APPLY=true                write (default: dry run, which only prints what it would change)
//   EXPECTED_DB               must equal ROOT_DB for a write; when set it is checked in a dry run too
//   EXPECTED_HOST             must be one of the hosts of ROOT_MONGO_URI (with or without the port) for a write; the same
//                             database name on another cluster is told apart by this
//   REPLACE_SECRET_DOCUMENT=true   replace an existing secret document with a fresh merge (keys left to a person, the
//                             "manual" ones, are kept)
//
//   mongosh --nodb --quiet --file db-scripts/seed-root.js
//
// Output: one line per item (would add, added, already there, refused, ...) and a totals line. Exit 0 when nothing was
// refused, 1 otherwise. A refused item does not stop the other items. No secret value and no connection string is ever
// printed: for the secret document only key names, statuses and areas.
//
// Secret document. The five old documents (blocks-secret-os, -data, -logic, -localization, -monitor) are each read as
// Genesis reads configuration: KeyValueStores { Key, Value } first, else Secrets { SecretKey, KeyPairs }; sub-documents
// and arrays flatten to Parent:Child and List:0, null stays null, everything else is its string form. They are merged
// key by key (key names compared ignoring case):
//   Single      in one document only: taken as is
//   Same        equal in every document that has it: taken once
//   TakenFrom   differing; RESOLUTIONS below names the area whose value is taken
//   PerArea     differing; kept per area under Areas:<Area>:<key> (only for keys in PER_AREA_READERS, and only when
//               every area holding the key is listed there)
//   Manual      left out; a person adds the agreed value to the new document by hand
//   Unresolved  differing with no usable resolution, or a key that holds a value in one place and sub-keys in another
//   MustMatch   Salt or RootTenantId differs between documents; no resolution is accepted
// Any Unresolved or MustMatch key: nothing is written for the secret document (the other items still run) and the run
// exits 1; decide the key in RESOLUTIONS and run again. The merged keys are stored as a nested document (a node whose
// children are 0..n-1 becomes an array), every value as a string (or null).
// When the secret document does not exist it is inserted. When it exists it is compared with a fresh merge and every key
// that is missing or differs is named ("drift"); nothing is changed and the run exits 1 unless REPLACE_SECRET_DOCUMENT=true.
'use strict';

const fs = require('fs');

// ---- Secret merge rules (key names and choices only, never values) ----
// RESOLUTIONS: a key, or a key prefix ('FrontendRuntime' covers 'FrontendRuntime:*'; the longest prefix wins), mapped to
// an area ('os', 'data', 'logic', 'localization', 'monitor': take that area's value), 'per-area' or 'manual'.
const RESOLUTIONS = {
  // One console now, served from the os host (RuntimeConfigRewriter writes the FrontendRuntime section into its
  // runtime-config.js): the os console's values are the ones that match its host (OIDC client and GitHub OAuth app
  // registered for the os host, API base and app URL). Applies only to FrontendRuntime keys whose values differ.
  FrontendRuntime: 'os',
  // Read only by os's managed-service code (Identifier ServiceManagement), which provisions LMT.
  AZURE_CLIENT_SECRET_LMT: 'os',
  // Read only by localization's NotificationService (the import/export notification receiver).
  BlocksAppNotificationReceiver: 'localization',
  // Differ between os and logic in prod. Read only by the Identifier services, which in the merged hosts read os's view
  // (WorkerComposition.SharedServiceOwners); prod's os value is the one that matches the prod environment.
  KbtclIdentifier: 'os',
  // Differs between os and logic in prod (the list's third entry); no code reads it. os's list holds every logic entry.
  BlockedCustomDeploymentDomain: 'os',
};
// PER_AREA_READERS: the keys 'per-area' may be used for, and the areas whose code reads them through its own area view.
// DownloadFilesControllerUrl is deliberately not here: it is read from the root configuration.
const PER_AREA_READERS = {
  ChatGptTemperature: ['data', 'localization'],
  AiCompletionUrl: ['data', 'localization'],
};

const AREAS = ['os', 'data', 'logic', 'localization', 'monitor'];
const SOURCES = [
  ['os', 'blocks-secret-os'],
  ['data', 'blocks-secret-data'],
  ['logic', 'blocks-secret-logic'],
  ['localization', 'blocks-secret-localization'],
  ['monitor', 'blocks-secret-monitor'],
];
const SECRET_KEY = 'blocks-secret-os-net-react';
const MUST_MATCH = ['Salt', 'RootTenantId'];
const WRITER = 'seed-root';
const SEED_KEYS = ['allowedApis', 'healthRows', 'healthChecksOff', 'managedServices'];
const MAX_INT32 = 2147483647;

/** An error whose message is our own text (key names, file names), safe to print. */
class OwnError extends Error {}

// ---- Settings and guards ----

function settings() {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new OwnError('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  if (!process.env.SEED_FILE) {
    throw new OwnError('set SEED_FILE to the root seed JSON of this environment ({} sets up only the secret document)');
  }
  return {
    name: process.env.ROOT_DB,
    apply: process.env.APPLY === 'true',
    replace: process.env.REPLACE_SECRET_DOCUMENT === 'true',
    rootUri: process.env.ROOT_MONGO_URI,
    expected: process.env.EXPECTED_DB,
    expectedHost: process.env.EXPECTED_HOST,
    seedFile: process.env.SEED_FILE,
  };
}

/** Refuses a run aimed at the wrong database or cluster. Called before anything is read or written. */
function guardWrites(run) {
  if (run.expected !== undefined && run.expected !== '' && run.expected !== run.name) {
    throw new OwnError("EXPECTED_DB is '" + run.expected + "' but ROOT_DB is '" + run.name + "'; refusing to run (wrong environment?)");
  }
  if (run.apply && !run.expected) {
    throw new OwnError('APPLY=true needs EXPECTED_DB=' + run.name + ' (the root database you mean to change)');
  }
  const set = run.expectedHost !== undefined && run.expectedHost !== '';
  if (set && !hostMatches(hostsOf(run.rootUri), run.expectedHost)) {
    throw new OwnError("EXPECTED_HOST '" + run.expectedHost + "' is none of the hosts of ROOT_MONGO_URI; refusing to run (wrong cluster?)");
  }
  if (run.apply && !set) {
    throw new OwnError('APPLY=true needs EXPECTED_HOST=<a host of ROOT_MONGO_URI> (the cluster you mean to change)');
  }
}

/** Hosts (host:port, lower case) of a MongoDB connection string; never the credentials. SRV hosts have no port. */
function hostsOf(uri) {
  if (typeof uri !== 'string') {
    return [];
  }
  const srv = uri.startsWith('mongodb+srv://');
  let rest = uri.replace(/^mongodb(\+srv)?:\/\//, '');
  rest = rest.split(/[/?]/)[0];
  rest = rest.slice(rest.lastIndexOf('@') + 1);
  return rest.split(',').filter((h) => h.length > 0).map((h) => {
    const host = h.toLowerCase();
    return srv || host.includes(':') ? host : host + ':27017';
  });
}

/** Exact match, lower case; a non-SRV host without a port means the default 27017. */
function hostMatches(hosts, expectedHost) {
  const h = expectedHost.trim().toLowerCase();
  return hosts.includes(h) || hosts.includes(h.includes(':') ? h : h + ':27017');
}

// ---- Output ----

const totals = { changed: 0, present: 0, refused: 0 };

function line(status, part, item) {
  print(status.padEnd(16) + ' ' + part + (item === undefined ? '' : ': ' + item));
}

function changed(run, doneStatus, wouldStatus, part, item) {
  totals.changed++;
  line(run.apply ? doneStatus : wouldStatus, part, item);
}

function present(part, item) {
  totals.present++;
  line('already there', part, item);
}

function refused(part, reason) {
  totals.refused++;
  line('refused', part, reason);
}

/** Our own messages as they are; anything else by its type and code only (a driver message can quote data). */
function describe(error) {
  if (error instanceof OwnError) {
    return error.message;
  }
  return (error && error.name ? error.name : 'Error') + (error && error.codeName ? ' (' + error.codeName + ')' : '');
}

// ---- Seed file ----

function loadSeed(file) {
  if (!fs.existsSync(file)) {
    throw new OwnError("seed file '" + file + "' not found");
  }
  let seed;
  try {
    seed = EJSON.parse(fs.readFileSync(file, 'utf8'), { relaxed: false });
  } catch (error) {
    throw new OwnError("seed file '" + file + "' is not valid JSON");
  }
  if (seed === null || typeof seed !== 'object' || Array.isArray(seed)) {
    throw new OwnError("seed file '" + file + "' must hold a JSON object");
  }
  for (const key of Object.keys(seed)) {
    if (!SEED_KEYS.includes(key)) {
      throw new OwnError("seed file '" + file + "' has an unknown key '" + key + "'; expected: " + SEED_KEYS.join(', '));
    }
    if (!Array.isArray(seed[key])) {
      throw new OwnError("seed file '" + file + "': '" + key + "' must be a list");
    }
  }
  return seed;
}

// ---- allowedApis, healthRows, healthChecksOff, managedServices ----

function seedAllowedApis(db, run, paths) {
  const part = 'allowedApis';
  if (paths.length === 0) {
    return;
  }
  const identity = db.getCollection('IdentityConfigurations');
  const count = identity.countDocuments({});
  if (count !== 1) {
    refused(part, 'IdentityConfigurations must hold exactly one document, found ' + count + '; nothing added');
    return;
  }
  const doc = identity.findOne({});
  const allowed = Array.isArray(doc.AllowedApis) ? doc.AllowedApis : [];
  const add = [];
  for (const path of paths) {
    if (typeof path !== 'string' || path.trim().length === 0) {
      refused(part, 'an entry is not a non-empty text: ' + JSON.stringify(path));
    } else if (allowed.includes(path) || add.includes(path)) {
      present(part, path);
    } else {
      add.push(path);
    }
  }
  if (add.length > 0 && run.apply) {
    identity.updateOne({ _id: doc._id }, { $addToSet: { AllowedApis: { $each: add } } });
  }
  for (const path of add) {
    changed(run, 'added', 'would add', part, path);
  }
}

function seedHealthRows(db, run, rows) {
  const part = 'healthRows';
  const collection = db.getCollection('BlocksServicesHealthConfigurations');
  for (const row of rows) {
    const name = row && row.ServiceName;
    if (typeof name !== 'string' || name.length === 0) {
      refused(part, 'a row has no ServiceName');
      continue;
    }
    try {
      if (collection.findOne({ ServiceName: name }, { _id: 1 })) {
        present(part, name);
        continue;
      }
      if (run.apply) {
        collection.insertOne(row);
      }
      changed(run, 'added', 'would add', part, name);
    } catch (error) {
      refused(part, name + ': ' + describe(error));
    }
  }
}

function seedHealthChecksOff(db, run, names) {
  const part = 'healthChecksOff';
  const collection = db.getCollection('BlocksServicesHealthConfigurations');
  for (const name of names) {
    if (typeof name !== 'string' || name.length === 0) {
      refused(part, 'an entry is not a ServiceName: ' + JSON.stringify(name));
      continue;
    }
    try {
      const rows = collection.countDocuments({ ServiceName: name });
      if (rows === 0) {
        refused(part, name + ': no row with this ServiceName');
        continue;
      }
      const on = collection.countDocuments({ ServiceName: name, HealthCheckEnabled: { $ne: false } });
      if (on === 0) {
        present(part, name + ' (already off)');
        continue;
      }
      if (run.apply) {
        collection.updateMany({ ServiceName: name, HealthCheckEnabled: { $ne: false } }, { $set: { HealthCheckEnabled: false } });
      }
      changed(run, 'switched off', 'would switch off', part, name);
    } catch (error) {
      refused(part, name + ': ' + describe(error));
    }
  }
}

function seedManagedServices(db, run, services) {
  const part = 'managedServices';
  const collection = db.getCollection('BlocksManagedServices');
  for (const service of services) {
    const id = service && service.ServiceId;
    if (typeof id !== 'string' || id.length === 0) {
      refused(part, 'a document has no ServiceId');
      continue;
    }
    try {
      if (collection.findOne({ ServiceId: id }, { _id: 1 })) {
        present(part, id);
        continue;
      }
      if (run.apply) {
        collection.insertOne(service);
      }
      changed(run, 'added', 'would add', part, id);
    } catch (error) {
      refused(part, id + ': ' + describe(error));
    }
  }
}

// ---- Secret document: reading ----

/** Ordinal, case-insensitive key comparison (.NET OrdinalIgnoreCase). */
function fold(key) {
  return key.toUpperCase();
}

function compareKeys(a, b) {
  const x = fold(a);
  const y = fold(b);
  return x < y ? -1 : x > y ? 1 : 0;
}

/** A map with case-insensitive keys: a key keeps the spelling it was first added with, a later set replaces the value. */
class KeyMap {
  constructor() {
    this.entries = new Map();
  }

  set(key, value) {
    const folded = fold(key);
    const entry = this.entries.get(folded);
    if (entry) {
      entry.value = value;
    } else {
      this.entries.set(folded, { key, value });
    }
  }

  has(key) {
    return this.entries.has(fold(key));
  }

  get(key) {
    const entry = this.entries.get(fold(key));
    return entry ? entry.value : undefined;
  }

  keys() {
    return [...this.entries.values()].map((e) => e.key);
  }

  get size() {
    return this.entries.size;
  }
}

function bsonType(value) {
  if (value === null || value === undefined) {
    return 'Null';
  }
  if (Array.isArray(value)) {
    return 'Array';
  }
  if (value instanceof Date) {
    return 'DateTime';
  }
  if (typeof value === 'string') {
    return 'String';
  }
  if (typeof value === 'boolean') {
    return 'Boolean';
  }
  if (typeof value === 'number') {
    return 'Double';
  }
  if (typeof value === 'object' && value._bsontype) {
    return value._bsontype;
  }
  if (typeof value === 'object') {
    return 'Document';
  }
  return typeof value;
}

/**
 * A double as the .NET driver writes it (BsonDouble.ToString(), .NET "G17"): 17 significant digits without trailing
 * zeros; fixed-point when the decimal exponent is above -5 and below 17, else d.dddE+XX.
 */
function doubleText(n) {
  if (Number.isNaN(n)) {
    return 'NaN';
  }
  if (!Number.isFinite(n)) {
    return n > 0 ? 'Infinity' : '-Infinity';
  }
  if (Object.is(n, -0)) {
    return '-0';
  }
  if (n === 0) {
    return '0';
  }
  const [mantissa, exponentText] = n.toExponential(16).split('e');
  const exponent = Number(exponentText);
  const digits = mantissa.replace('-', '').replace('.', '').replace(/0+$/, '');
  const sign = n < 0 ? '-' : '';
  if (exponent > -5 && exponent < 17) {
    if (exponent < 0) {
      return sign + '0.' + '0'.repeat(-exponent - 1) + digits;
    }
    const whole = digits.slice(0, exponent + 1).padEnd(exponent + 1, '0');
    const fraction = digits.slice(exponent + 1);
    return sign + whole + (fraction.length > 0 ? '.' + fraction : '');
  }
  const head = digits[0] + (digits.length > 1 ? '.' + digits.slice(1) : '');
  return sign + head + 'E' + (exponent < 0 ? '-' : '+') + String(Math.abs(exponent)).padStart(2, '0');
}

/** A date as the .NET driver writes it: yyyy-MM-ddTHH:mm:ss, the fraction without trailing zeros, Z. */
function dateText(date) {
  const year = date.getUTCFullYear();
  if (Number.isNaN(date.getTime()) || year < 1 || year > 9999) {
    return String(date.getTime());
  }
  const iso = date.toISOString();
  const [whole, fraction] = iso.slice(0, -1).split('.');
  const trimmed = (fraction || '').replace(/0+$/, '');
  return whole + (trimmed.length > 0 ? '.' + trimmed : '') + 'Z';
}

/** The string form of a scalar BSON value (what the .NET driver's BsonValue.ToString() gives). */
function scalarText(value, where) {
  switch (bsonType(value)) {
    case 'String':
      return value;
    case 'Boolean':
      return value ? 'true' : 'false';
    case 'Int32':
      return String(value.value);
    case 'Double':
      return doubleText(typeof value === 'number' ? value : value.value);
    case 'Long':
    case 'Decimal128':
      return value.toString();
    case 'ObjectId':
      return value.toHexString();
    case 'DateTime':
      return dateText(value);
    default:
      throw new OwnError("'" + where + "' holds a " + bsonType(value) + ' value, which the merge does not read; change it by hand first');
  }
}

/** Flattens a document to Parent:Child and List:0 keys; null stays null, everything else its string form. */
function flatten(document, source) {
  const data = new KeyMap();
  const add = (key, value) => {
    const type = bsonType(value);
    if (type === 'Document') {
      for (const name of Object.keys(value)) {
        add(key + ':' + name, value[name]);
      }
    } else if (type === 'Array') {
      for (let i = 0; i < value.length; i++) {
        add(key + ':' + i, value[i]);
      }
    } else if (type === 'Null') {
      data.set(key, null);
    } else {
      data.set(key, scalarText(value, source + ' ' + key));
    }
  };
  for (const name of Object.keys(document)) {
    add(name, document[name]);
  }
  return data;
}

const RAW = { promoteValues: false };

/** The Value of a KeyValueStores document, or null when there is none (or it is null). */
function keyValueValue(db, key) {
  const document = db.getCollection('KeyValueStores').findOne({ Key: key }, {}, RAW);
  if (!document || !('Value' in document) || document.Value === null || document.Value === undefined) {
    return null;
  }
  if (bsonType(document.Value) !== 'Document') {
    throw new OwnError("'" + key + "' in KeyValueStores must hold a document Value, found " + bsonType(document.Value));
  }
  return document.Value;
}

function secretsValue(db, key) {
  const document = db.getCollection('Secrets').findOne({ SecretKey: key }, {}, RAW);
  if (!document) {
    return null;
  }
  return bsonType(document.KeyPairs) === 'Document' ? document.KeyPairs : {};
}

/** One old document, flattened: KeyValueStores first, else Secrets, never both. */
function readSource(db, key) {
  const value = keyValueValue(db, key) || secretsValue(db, key);
  if (value === null) {
    throw new OwnError("No configuration document '" + key + "' in KeyValueStores or Secrets.");
  }
  return flatten(value, key);
}

// ---- Secret document: merging ----

function normalizeArea(area, what) {
  const trimmed = typeof area === 'string' ? area.trim().toLowerCase() : '';
  if (!AREAS.includes(trimmed)) {
    throw new OwnError("'" + area + "' (" + what + ') is not an area; expected one of: ' + AREAS.join(', '));
  }
  return trimmed;
}

function sectionName(area) {
  return area[0].toUpperCase() + area.slice(1);
}

function loadRules(resolutions, readers) {
  const entries = new KeyMap();
  for (const key of Object.keys(resolutions)) {
    const choice = typeof resolutions[key] === 'string' ? resolutions[key] : '';
    if (choice.toLowerCase() === 'per-area') {
      entries.set(key, { kind: 'PerArea' });
    } else if (choice.toLowerCase() === 'manual') {
      entries.set(key, { kind: 'Manual' });
    } else if (AREAS.includes(choice.trim().toLowerCase())) {
      entries.set(key, { kind: 'Area', area: choice.trim().toLowerCase() });
    } else {
      throw new OwnError("Resolution for '" + key + "' must be an area (" + AREAS.join(', ') + "), 'per-area' or 'manual'.");
    }
  }
  const readerMap = new KeyMap();
  for (const key of Object.keys(readers)) {
    const value = readers[key];
    const list = typeof value === 'string' ? [value] : Array.isArray(value) ? value : null;
    if (list === null) {
      throw new OwnError("PER_AREA_READERS: '" + key + "' must be an area name or a list of them.");
    }
    readerMap.set(key, list.map((a) => normalizeArea(a, key)));
  }
  return { entries, readers: readerMap };
}

/** The entry for a key, or the longest entry that is a ':'-prefix of it. */
function byPrefix(map, key) {
  for (let path = key; ;) {
    if (map.has(path)) {
      return map.get(path);
    }
    const cut = path.lastIndexOf(':');
    if (cut < 0) {
      return undefined;
    }
    path = path.slice(0, cut);
  }
}

function findResolution(rules, key) {
  return byPrefix(rules.entries, key);
}

function allowsPerArea(rules, key, holdingAreas) {
  const readers = byPrefix(rules.readers, key);
  return readers !== undefined && holdingAreas.every((a) => readers.includes(a));
}

function isMustMatch(key) {
  return MUST_MATCH.some((m) => fold(key) === fold(m) || fold(key).startsWith(fold(m) + ':'));
}

/** Merges the flattened documents ([[area, KeyMap]] in area order): { document: KeyMap, report: [...], ok }. */
function merge(byArea, rules) {
  const seen = new KeyMap();
  for (const [, values] of byArea) {
    for (const key of values.keys()) {
      if (!seen.has(key)) {
        seen.set(key, true);
      }
    }
  }
  const keys = seen.keys().sort(compareKeys);
  const document = new KeyMap();
  let report = [];

  for (const key of keys) {
    const holders = byArea.filter(([, values]) => values.has(key)).map(([area, values]) => ({ area, value: values.get(key) }));
    const areas = holders.map((h) => h.area);
    const equal = new Set(holders.map((h) => h.value)).size === 1;

    if (isMustMatch(key) && !equal) {
      report.push({ key, status: 'MustMatch', areas });
      continue;
    }

    const resolution = findResolution(rules, key);
    if (resolution && resolution.kind === 'Manual') {
      report.push({ key, status: 'Manual', areas });
    } else if (holders.length === 1) {
      document.set(key, holders[0].value);
      report.push({ key, status: 'Single', areas });
    } else if (equal) {
      document.set(key, holders[0].value);
      report.push({ key, status: 'Same', areas });
    } else if (resolution && resolution.kind === 'Area' && areas.includes(resolution.area)) {
      document.set(key, holders.find((h) => h.area === resolution.area).value);
      report.push({ key, status: 'TakenFrom', areas });
    } else if (resolution && resolution.kind === 'PerArea' && allowsPerArea(rules, key, areas)) {
      for (const holder of holders) {
        document.set('Areas:' + sectionName(holder.area) + ':' + key, holder.value);
      }
      report.push({ key, status: 'PerArea', areas });
    } else {
      report.push({ key, status: 'Unresolved', areas });
    }
  }

  // A key that holds a value and also has sub-keys cannot be one document.
  const stored = document.keys();
  const conflicts = new KeyMap();
  for (const k of stored) {
    if (stored.some((o) => fold(o).startsWith(fold(k) + ':'))) {
      conflicts.set(k, true);
    }
  }
  report = report.map((r) => (conflicts.has(r.key) ? { key: r.key, status: 'Unresolved', areas: r.areas } : r));

  const ok = report.every((r) => r.status !== 'Unresolved' && r.status !== 'MustMatch');
  return { document: ok ? document : new KeyMap(), report, ok };
}

// ---- Secret document: writing ----

function isIndex(key) {
  return /^\d+$/.test(key) && Number(key) <= MAX_INT32 && String(Number(key)) === key;
}

function newNode() {
  return { children: new KeyMap(), leaf: false, value: null };
}

/** Builds the nested document from flat keys; a node whose children are 0..n-1 becomes an array. */
function unflatten(flat) {
  const root = newNode();
  for (const key of flat.keys().sort(compareKeys)) {
    let node = root;
    for (const segment of key.split(':')) {
      if (node.leaf) {
        throw new OwnError("'" + key + "' cannot be stored: a parent key already holds a value.");
      }
      if (!node.children.has(segment)) {
        node.children.set(segment, newNode());
      }
      node = node.children.get(segment);
    }
    if (node.leaf || node.children.size > 0) {
      throw new OwnError("'" + key + "' cannot be stored: it holds both a value and sub-keys.");
    }
    node.leaf = true;
    node.value = flat.get(key);
  }
  return toDocument(root);
}

function toDocument(node) {
  const document = {};
  for (const name of node.children.keys()) {
    document[name] = toValue(node.children.get(name));
  }
  return document;
}

function toValue(node) {
  if (node.leaf) {
    return node.value === null ? null : String(node.value);
  }
  const names = node.children.keys();
  const isArray = names.length > 0 && names.every(isIndex)
    && names.map(Number).sort((a, b) => a - b).every((n, i) => n === i);
  if (!isArray) {
    return toDocument(node);
  }
  const array = [];
  for (let i = 0; i < names.length; i++) {
    array.push(toValue(node.children.get(String(i))));
  }
  return array;
}

function readExisting(db) {
  const value = keyValueValue(db, SECRET_KEY);
  return value === null ? null : flatten(value, SECRET_KEY);
}

function insertSecret(db, value) {
  const now = new Date();
  db.getCollection('KeyValueStores').insertOne({
    _id: new ObjectId().toHexString(),
    CreatedDate: now,
    LastUpdatedDate: now,
    CreatedBy: WRITER,
    LastUpdatedBy: WRITER,
    OrganizationId: 'default',
    Tags: [],
    Key: SECRET_KEY,
    Value: value,
  });
}

/** Upsert by Key, as Genesis's key-value store writes: an existing entry keeps its id and creation date. */
function replaceSecret(db, value) {
  const now = new Date();
  db.getCollection('KeyValueStores').updateOne(
    { Key: SECRET_KEY },
    {
      $setOnInsert: { _id: new ObjectId().toHexString(), CreatedDate: now, CreatedBy: WRITER, OrganizationId: 'default', Tags: [] },
      $set: { Value: value, LastUpdatedDate: now, LastUpdatedBy: WRITER },
    },
    { upsert: true },
  );
}

function printReport(result) {
  for (const r of result.report) {
    print('  key ' + r.status.padEnd(10) + ' ' + r.key + '  [' + r.areas.join(', ') + ']');
  }
  const counts = {};
  for (const r of result.report) {
    counts[r.status] = (counts[r.status] || 0) + 1;
  }
  print('  merge ' + (result.ok ? 'ok' : 'NOT ok') + ': ' + Object.keys(counts).map((s) => s + ' ' + counts[s]).join(', '));
}

/** Names the keys of the stored document that are missing or differ from a fresh merge; returns how many. */
function reportDrift(result, stored, rules) {
  let problems = 0;
  for (const key of result.document.keys().sort(compareKeys)) {
    if (!stored.has(key)) {
      print('  missing    ' + key);
      problems++;
    } else if (stored.get(key) !== result.document.get(key)) {
      print('  drift      ' + key);
      problems++;
    }
  }
  const manual = result.report.filter((r) => r.status === 'Manual');
  for (const r of manual) {
    if (!stored.has(r.key)) {
      print('  missing    ' + r.key + '  [manual: add the agreed value]');
      problems++;
    }
  }
  const expected = new KeyMap();
  for (const key of result.document.keys()) {
    expected.set(key, true);
  }
  for (const r of manual) {
    expected.set(r.key, true);
  }
  for (const key of stored.keys().sort(compareKeys)) {
    const resolution = findResolution(rules, key);
    if (!expected.has(key) && !(resolution && resolution.kind === 'Manual')) {
      print('  extra      ' + key + '  [not from the old documents; not counted]');
    }
  }
  return problems;
}

function seedSecret(db, run, rules) {
  const part = 'secret document';
  const existing = readExisting(db);

  const byArea = [];
  let missingSource = null;
  for (const [area, key] of SOURCES) {
    try {
      byArea.push([area, readSource(db, key)]);
    } catch (error) {
      missingSource = describe(error);
      break;
    }
  }
  if (missingSource !== null) {
    if (existing && !run.replace) {
      present(part, SECRET_KEY + ' (drift not checked: ' + missingSource + ')');
    } else {
      refused(part, missingSource + ' Nothing written.');
    }
    return;
  }

  const result = merge(byArea, rules);
  printReport(result);
  if (!result.ok) {
    refused(part, 'unresolved or must-match keys above; nothing written. Decide them in RESOLUTIONS in this script.');
    return;
  }

  if (existing && !run.replace) {
    const problems = reportDrift(result, existing, rules);
    if (problems === 0) {
      present(part, SECRET_KEY + ' (matches a fresh merge)');
    } else {
      refused(part, SECRET_KEY + ' exists and ' + problems + ' key(s) drifted or are missing; nothing changed (REPLACE_SECRET_DOCUMENT=true replaces it)');
    }
    return;
  }

  const document = new KeyMap();
  for (const key of result.document.keys()) {
    document.set(key, result.document.get(key));
  }
  if (existing) {
    // Keys left to a person ("manual") were added by hand; replacing must not drop them.
    for (const key of existing.keys()) {
      const resolution = findResolution(rules, key);
      if (resolution && resolution.kind === 'Manual') {
        document.set(key, existing.get(key));
        print('  kept       ' + key + '  [manual]');
      }
    }
  }
  const value = unflatten(document);
  for (const r of result.report.filter((x) => x.status === 'Manual' && !document.has(x.key))) {
    print('  note       ' + r.key + '  [manual: add the agreed value by hand]');
  }
  if (existing) {
    if (run.apply) {
      replaceSecret(db, value);
    }
    changed(run, 'replaced', 'would replace', part, SECRET_KEY + ' (' + document.size + ' keys)');
  } else {
    if (run.apply) {
      insertSecret(db, value);
    }
    changed(run, 'added', 'would add', part, SECRET_KEY + ' (' + document.size + ' keys)');
  }
}

// ---- Run ----

function step(part, action) {
  try {
    action();
  } catch (error) {
    refused(part, describe(error));
  }
}

function main() {
  let run;
  let db;
  let seed;
  let rules;
  try {
    run = settings();
    guardWrites(run);
    rules = loadRules(RESOLUTIONS, PER_AREA_READERS);
    seed = loadSeed(run.seedFile);
    db = new Mongo(run.rootUri).getDB(run.name);
  } catch (error) {
    print('ERROR: ' + describe(error));
    quit(1);
    return;
  }

  print('seed-root: root database ' + run.name + (run.apply ? '' : ' (dry run: set APPLY=true, EXPECTED_DB and EXPECTED_HOST to write)'));
  step('allowedApis', () => seedAllowedApis(db, run, seed.allowedApis || []));
  step('healthRows', () => seedHealthRows(db, run, seed.healthRows || []));
  step('managedServices', () => seedManagedServices(db, run, seed.managedServices || []));
  step('secret document', () => seedSecret(db, run, rules));
  step('healthChecksOff', () => seedHealthChecksOff(db, run, seed.healthChecksOff || []));

  print('seed-root: ' + totals.changed + (run.apply ? ' changed, ' : ' would change, ') + totals.present + ' already there, '
    + totals.refused + ' refused' + (run.apply ? '' : ' (dry run: nothing written)'));
  if (totals.refused > 0) {
    quit(1);
  }
}

main();
