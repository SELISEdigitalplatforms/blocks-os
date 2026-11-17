'use strict';
// Shared by tools/allowlist-twins.js and tools/env-setup/*.js (mongosh scripts, run per environment).
// Nothing here writes to the database or prints; scripts do that. Nothing here handles secret values.

const fs = require('fs');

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
 * The twin of one allow-list entry: { kind: 'skip' } (not an old /api path: already an /api/<area>/ path, or outside
 * /api), { kind: 'twin', twin } or { kind: 'unresolved', reason }. The area is the snapshot owner, os first (it is
 * os's allow-list), else the one other area; none or several is unresolved.
 */
function twinOf(entry, snapshot) {
  if (typeof entry !== 'string') {
    return { kind: 'skip' };
  }
  const parts = segments(entry);
  if (!entry.startsWith('/') || parts.length < 2 || parts[0].toLowerCase() !== 'api') {
    return { kind: 'skip' };
  }
  if (AREAS.includes(parts[1].toLowerCase())) {
    return { kind: 'skip' };
  }

  const owners = [];
  for (const endpoint of snapshot) {
    const template = segments(endpoint.template);
    if (template[0] === 'api' && matchesExactly(parts, template) && !owners.includes(endpoint.area)) {
      owners.push(endpoint.area);
    }
  }

  let area = null;
  if (owners.includes('os')) {
    area = 'os';
  } else if (owners.length === 1) {
    area = owners[0];
  }
  if (area === null) {
    return {
      kind: 'unresolved',
      reason: owners.length === 0 ? 'no snapshot endpoint has this path' : 'several areas have this path (' + owners.join(', ') + ') and os does not',
    };
  }
  return { kind: 'twin', twin: '/api/' + area + entry.slice(entry.toLowerCase().indexOf('/api') + 4) };
}

/** { add: [twins not yet in the list], unresolved: [{ path, reason }] } for an AllowedApis array. */
function allowListTwins(allowed, snapshot) {
  const present = new Set(allowed.filter((e) => typeof e === 'string'));
  const add = [];
  const unresolved = [];
  for (const entry of allowed) {
    const result = twinOf(entry, snapshot);
    if (result.kind === 'twin' && !present.has(result.twin) && !add.includes(result.twin)) {
      add.push(result.twin);
    } else if (result.kind === 'unresolved') {
      unresolved.push({ path: entry, reason: result.reason });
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

/** Tenant ids to work on: TENANT_IDS (comma separated) or null for all enabled tenants. */
function tenantFilter() {
  const ids = (process.env.TENANT_IDS || '').split(',').map((s) => s.trim()).filter((s) => s.length > 0);
  const filter = { IsDisabled: { $ne: true } };
  if (ids.length > 0) {
    filter.TenantId = { $in: ids };
  }
  return filter;
}

module.exports = {
  AREAS,
  NEW_SERVICE,
  SECRET_KEY,
  OLD_HEALTH_SERVICES,
  REQUIRED_SECRET_KEYS,
  loadSnapshot,
  twinOf,
  allowListTwins,
  missingSecretKeys,
  loadPermissionRows,
  tenantFilter,
};
