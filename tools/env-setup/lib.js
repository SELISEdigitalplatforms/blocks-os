'use strict';
// Shared by tools/allowlist-twins.js and tools/env-setup/*.js (mongosh scripts, run per environment).
// Scripts run as `mongosh --nodb --file <script>` and open the root database from the environment, so no connection
// string appears in a command line:
//   ROOT_MONGO_URI   connection string of the root database's server
//   ROOT_DB          name of the root database
//   APPLY=true       write (default: dry run; the script only prints what it would change)
//   EXPECTED_DB      must equal ROOT_DB for a write (a guard against the wrong environment); refused otherwise
//   EXPECTED_HOST    must be one of the hosts of ROOT_MONGO_URI (with or without the port); the same database name on
//                    another cluster (dev, stg, prod) is told apart by this
// Nothing here prints a secret value or a connection string.

const fs = require('fs');
const crypto = require('crypto');

const AREAS = ['os', 'data', 'logic', 'localization', 'monitor'];
const NEW_SERVICE = 'blocks-os-net-react';
const SECRET_KEY = 'blocks-secret-os-net-react';
const OLD_HEALTH_SERVICES = ['blocks-os', 'blocks-data', 'blocks-logic', 'blocks-localization', 'blocks-monitor-api'];

// Keys the secret document must hold (design §7.5; Localization and Data need these at startup). A key is found at the
// top level of the document, or under Areas:<Area>: when it differs per area. A section ('DataGateway:GraphQL') must
// be a non-empty object. Names only: the preflight never prints a value.
const REQUIRED_SECRET_KEYS = [
  'Salt',
  'RootTenantId',
  'AzureAIEndpoint',
  'AzureOpenAIEncryptedSecret',
  'AzureAIEncryptionKey',
  'FrontendRuntime:BLOCKS_PUBLIC_API_BASE_URL',
  'DataGateway:GraphQL',
  'DataGateway:Rest',
];

// Genesis Blocks.Genesis.Entities.Iam enums, stored as their int values (no string representation attribute).
const RESOURCE_TYPE = { None: 0, Endpoint: 1, FrontendAction: 2 };
const PERMISSION_SEVERITY = { None: 0, Critical: 1, High: 2, Medium: 3, Low: 4 };

/**
 * The run's settings from the environment, as a plain object: { name, apply, rootUri, expected }. `name` is the root
 * database the script opened (db.getName()). The module cannot open the database itself: database calls made from a
 * required module return promises in mongosh, so every script opens `new Mongo(process.env.ROOT_MONGO_URI)` and
 * `getDB(process.env.ROOT_DB)` itself, and only passes the name here.
 */
function session(name) {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  return {
    name,
    apply: process.env.APPLY === 'true',
    rootUri: process.env.ROOT_MONGO_URI,
    expected: process.env.EXPECTED_DB,
    expectedHost: process.env.EXPECTED_HOST,
  };
}

/**
 * Refuses a write aimed at the wrong database: EXPECTED_DB, when set, must equal the root database; with APPLY=true it
 * must be set. Call before any write, also in a dry run (so a wrong EXPECTED_DB is caught early).
 */
function guardWrites(session) {
  const name = session.name;
  if (session.expected !== undefined && session.expected !== '' && session.expected !== name) {
    throw new Error("EXPECTED_DB is '" + session.expected + "' but ROOT_DB is '" + name + "'; refusing to run (wrong environment?)");
  }
  if (session.apply && !session.expected) {
    throw new Error("APPLY=true needs EXPECTED_DB=" + name + ' (the root database you mean to change)');
  }
  const set = session.expectedHost !== undefined && session.expectedHost !== '';
  if (set && !hostMatches(hostsOf(session.rootUri), session.expectedHost)) {
    throw new Error("EXPECTED_HOST '" + session.expectedHost + "' is none of the hosts of ROOT_MONGO_URI; refusing to run (wrong cluster?)");
  }
  if (session.apply && !set) {
    throw new Error('APPLY=true needs EXPECTED_HOST=<a host of ROOT_MONGO_URI> (the cluster you mean to change)');
  }
}

function normaliseHost(host) {
  const h = host.trim().toLowerCase();
  return h.includes(':') ? h : h + ':27017';
}

/**
 * Exact match of EXPECTED_HOST against the hosts of a URI (hostsOf): lower case, and the port for non-SRV hosts only.
 * An SRV host has no port, so it is compared as is; a non-SRV host without a port means the default 27017.
 */
function hostMatches(hosts, expectedHost) {
  const h = expectedHost.trim().toLowerCase();
  return hosts.includes(h) || hosts.includes(normaliseHost(h));
}

/** One change as a line a reverse script can read: CHANGE {"applied":true,"action":...,...}. */
function changeLine(session, record) {
  return 'CHANGE ' + JSON.stringify(Object.assign({ applied: session.apply }, record));
}

function snapshotDir() {
  return process.env.SNAPSHOT_DIR || (__dirname + '/../../server/tests/Api.Tests/Parity/snapshot');
}

/** Every endpoint of the parity snapshot: [{ area, method, template }]. */
function loadSnapshot(dir) {
  const folder = dir || snapshotDir();
  const all = [];
  for (const area of AREAS) {
    const file = folder + '/' + area + '.json';
    if (!fs.existsSync(file)) {
      throw new Error("endpoint snapshot '" + file + "' not found; set SNAPSHOT_DIR to server/tests/Api.Tests/Parity/snapshot");
    }
    for (const row of JSON.parse(fs.readFileSync(file, 'utf8'))) {
      all.push({ area: row.area || area, method: row.method, template: row.template });
    }
  }
  return all;
}

function segments(path) {
  return path.split('/').filter((s) => s.length > 0);
}

/** Whole-path match: literals without case, {parameters} anywhere match one segment, {**catchAll} the rest. */
function matchesExactly(pathSegments, templateSegments) {
  for (let i = 0; i < templateSegments.length; i++) {
    const t = templateSegments[i];
    if (t.startsWith('{*')) {
      return pathSegments.length >= i;
    }
    if (i >= pathSegments.length) {
      return false;
    }
    if (t.startsWith('{') || pathSegments[i].startsWith('{')) {
      continue;
    }
    if (t.toLowerCase() !== pathSegments[i].toLowerCase()) {
      return false;
    }
  }
  return pathSegments.length === templateSegments.length;
}

/**
 * Genesis (OnboardingApiAccessMiddleware.IsOsAllowedApi) trims '/' from the request path but not from the stored
 * entries, and compares ignoring case: 'api/os/X' matches the request '/api/os/X', '/api/os/X' never does. So an entry
 * counts as present only in its exact form, case-folded; a hand-added '/api/os/X' is not the twin 'api/os/X'.
 */
function normalise(entry) {
  return entry.toLowerCase();
}

/**
 * The twins of one allow-list entry, in the entry's own form (leading and trailing '/' kept: 'api/X' gives
 * 'api/<area>/X', '/api/X/' gives '/api/<area>/X/'): { kind: 'skip' } (not an old api path: already an
 * api/<area>/ path, or outside api), { kind: 'twins', twins: [{ area, twin }] } with one twin for every area whose
 * snapshot has the path, or { kind: 'unresolved', reason } when none does.
 */
function twinsOf(entry, snapshot) {
  if (typeof entry !== 'string' || entry.trim().length === 0) {
    return { kind: 'skip' };
  }
  const lead = entry.startsWith('/') ? '/' : '';
  const trail = entry.length > 1 && entry.endsWith('/') ? '/' : '';
  const core = entry.replace(/^\/+|\/+$/g, '');
  const parts = segments(core);
  if (parts.length < 2 || parts[0].toLowerCase() !== 'api') {
    return { kind: 'skip' };
  }

  const owners = [];
  for (const endpoint of snapshot) {
    const template = segments(endpoint.template);
    if (template[0] === 'api' && matchesExactly(parts, template) && !owners.includes(endpoint.area)) {
      owners.push(endpoint.area);
    }
  }
  if (owners.length === 0) {
    // Already in the new form (api/<area>/...) only when no OLD template matches: api/Monitor/* is an old path of logic
    // and monitor although 'Monitor' looks like an area.
    if (AREAS.includes(parts[1].toLowerCase())) {
      return { kind: 'skip' };
    }
    return { kind: 'unresolved', reason: 'no snapshot endpoint has this path' };
  }
  owners.sort((a, b) => AREAS.indexOf(a) - AREAS.indexOf(b));
  return { kind: 'twins', twins: owners.map((area) => ({ area, twin: lead + 'api/' + area + core.slice(3) + trail })) };
}

/**
 * For an AllowedApis array: { add: [{ twin, area, source }] twins not yet present (compared normalised), unresolved:
 * [{ path, reason }] }.
 */
function allowListTwins(allowed, snapshot) {
  const present = new Set(allowed.filter((e) => typeof e === 'string').map(normalise));
  const add = [];
  const unresolved = [];
  for (const entry of allowed) {
    const result = twinsOf(entry, snapshot);
    if (result.kind === 'unresolved') {
      unresolved.push({ path: entry, reason: result.reason });
    } else if (result.kind === 'twins') {
      for (const { area, twin } of result.twins) {
        if (!present.has(normalise(twin))) {
          present.add(normalise(twin));
          add.push({ twin, area, source: entry });
        }
      }
    }
  }
  return { add, unresolved };
}

function lookup(value, path) {
  let node = value;
  for (const part of path.split(':')) {
    if (node === null || typeof node !== 'object' || !(part in node)) {
      return undefined;
    }
    node = node[part];
  }
  return node;
}

function hasValue(node) {
  if (node === undefined || node === null) {
    return false;
  }
  if (typeof node === 'object' && !Array.isArray(node)) {
    return Object.keys(node).length > 0;
  }
  return !(typeof node === 'string' && node.length === 0);
}

/** Names of the required keys the secret document's Value lacks (top level or under Areas:<Area>:). */
function missingSecretKeys(value) {
  const areas = value && typeof value.Areas === 'object' && value.Areas !== null ? Object.values(value.Areas) : [];
  return REQUIRED_SECRET_KEYS.filter((key) => {
    if (hasValue(lookup(value || {}, key))) {
      return false;
    }
    return !areas.some((area) => hasValue(lookup(area, key)));
  });
}

/** Seed rows (localization permissions) from the JSON file next to this script, or PERMISSIONS_FILE. */
function loadPermissionRows() {
  const file = process.env.PERMISSIONS_FILE || (__dirname + '/localization-permissions.seed.json');
  if (!fs.existsSync(file)) {
    throw new Error("permissions seed file '" + file + "' not found; set PERMISSIONS_FILE");
  }
  return JSON.parse(fs.readFileSync(file, 'utf8'));
}

function toDate(text) {
  const date = new Date(String(text).replace(/([+-]\d{2})(\d{2})$/, '$1:$2'));
  if (Number.isNaN(date.getTime())) {
    throw new Error("'" + text + "' is not a date");
  }
  return date;
}

/** A seed row as stored: Type and PermissionSeverity as the Genesis enum ints, the dates as BSON dates. */
function storedPermission(row) {
  const stored = Object.assign({}, row);
  if (!(row.Type in RESOURCE_TYPE)) {
    throw new Error("seed row " + row._id + " has an unknown Type '" + row.Type + "'");
  }
  if (!(row.PermissionSeverity in PERMISSION_SEVERITY)) {
    throw new Error("seed row " + row._id + " has an unknown PermissionSeverity '" + row.PermissionSeverity + "'");
  }
  stored.Type = RESOURCE_TYPE[row.Type];
  stored.PermissionSeverity = PERMISSION_SEVERITY[row.PermissionSeverity];
  stored.CreatedDate = toDate(row.CreatedDate);
  stored.LastUpdatedDate = toDate(row.LastUpdatedDate);
  return stored;
}

/** Tenants to work on: enabled ones, limited by TENANT_IDS (comma separated) when set. */
function tenantFilter() {
  const filter = { IsDisabled: { $ne: true } };
  const ids = list('TENANT_IDS');
  if (ids.length > 0) {
    filter.TenantId = { $in: ids };
  }
  return filter;
}

function list(name) {
  return (process.env[name] || '').split(',').map((s) => s.trim()).filter((s) => s.length > 0);
}

/** Hosts (host:port, lower case) of a MongoDB connection string; never the credentials. */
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

/** True when the tenant's connection string names a host of the root's server. A missing string counts as another cluster. */
function onRootCluster(rootUri, tenant) {
  const root = hostsOf(rootUri);
  return hostsOf(tenant.DbConnectionString).some((h) => root.includes(h));
}

module.exports = {
  AREAS,
  NEW_SERVICE,
  SECRET_KEY,
  OLD_HEALTH_SERVICES,
  REQUIRED_SECRET_KEYS,
  session,
  guardWrites,
  changeLine,
  loadSnapshot,
  normalise,
  normaliseHost,
  twinsOf,
  allowListTwins,
  missingSecretKeys,
  loadPermissionRows,
  storedPermission,
  tenantFilter,
  list,
  hostsOf,
  onRootCluster,
  newItemId: () => crypto.randomUUID(),
};
