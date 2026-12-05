// Inserts permission rows (SEED_FILE, a JSON array of rows, prepared per environment and never kept in git) into every
// enabled tenant's Permissions collection.
//
// INSERT ONLY. A row that exists (found by _id, else by Resource + OrganizationId) is never touched: not its Roles, not
// an archived flag, not a description an admin edited. A missing row is inserted with the stored types Genesis reads:
// Type and PermissionSeverity as the enum ints (ResourceType None 0, Endpoint 1, FrontendAction 2; PermissionSeverity
// None 0, Critical 1, High 2, Medium 3, Low 4), CreatedDate and LastUpdatedDate as BSON dates. A second run inserts
// nothing.
//
// A tenant is worked on only when its connection string (Tenants.DbConnectionString) names a host of the root's server
// (ROOT_MONGO_URI). A tenant on another cluster, or with no connection string, is NOT written and fails the run (exit 1)
// unless its TenantId is listed in SKIP_TENANTS; run the script against that cluster instead. A tenant whose database has
// no Permissions collection is skipped (nothing is created). Each tenant is done in its own try/catch; the run ends with
// a summary of failed tenants and exits 1 if any failed.
//
// Settings (environment only; no connection string on a command line or in a file):
//   ROOT_MONGO_URI   connection string of the root database's server
//   ROOT_DB          name of the root database (its Tenants collection lists the tenants)
//   SEED_FILE        path to the permission rows (a JSON array)
//   APPLY=true       write (default: dry run, which only prints what it would insert)
//   EXPECTED_DB      must equal ROOT_DB for a write; when set it is checked in a dry run too
//   EXPECTED_HOST    must be one of the hosts of ROOT_MONGO_URI (with or without the port) for a write
//   TENANT_IDS       optional, comma separated: only these tenants
//   SKIP_TENANTS     optional, comma separated: tenants to leave out (for example ones on another cluster)
//
//   mongosh --nodb --quiet --file db-scripts/seed-tenant-permissions.js
//
// Output: one line per row (would add, added), one summary line per tenant, and a totals line. No connection string is
// printed.
'use strict';

const fs = require('fs');

// Genesis Blocks.Genesis.Entities.Iam enums, stored as their int values (no string representation attribute).
const RESOURCE_TYPE = { None: 0, Endpoint: 1, FrontendAction: 2 };
const PERMISSION_SEVERITY = { None: 0, Critical: 1, High: 2, Medium: 3, Low: 4 };

// ---- Settings and guards ----

function settings() {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  if (!process.env.SEED_FILE) {
    throw new Error('set SEED_FILE to the permission rows (a JSON array) of this environment');
  }
  return {
    name: process.env.ROOT_DB,
    apply: process.env.APPLY === 'true',
    rootUri: process.env.ROOT_MONGO_URI,
    expected: process.env.EXPECTED_DB,
    expectedHost: process.env.EXPECTED_HOST,
    seedFile: process.env.SEED_FILE,
  };
}

/** Refuses a run aimed at the wrong database or cluster. Called before anything is read or written. */
function guardWrites(run) {
  if (run.expected !== undefined && run.expected !== '' && run.expected !== run.name) {
    throw new Error("EXPECTED_DB is '" + run.expected + "' but ROOT_DB is '" + run.name + "'; refusing to run (wrong environment?)");
  }
  if (run.apply && !run.expected) {
    throw new Error('APPLY=true needs EXPECTED_DB=' + run.name + ' (the root database you mean to change)');
  }
  const set = run.expectedHost !== undefined && run.expectedHost !== '';
  if (set && !hostMatches(hostsOf(run.rootUri), run.expectedHost)) {
    throw new Error("EXPECTED_HOST '" + run.expectedHost + "' is none of the hosts of ROOT_MONGO_URI; refusing to run (wrong cluster?)");
  }
  if (run.apply && !set) {
    throw new Error('APPLY=true needs EXPECTED_HOST=<a host of ROOT_MONGO_URI> (the cluster you mean to change)');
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

/** True when the tenant's connection string names a host of the root's server. A missing string counts as another cluster. */
function onRootCluster(rootUri, tenant) {
  if (typeof tenant.DbConnectionString === 'string' && tenant.DbConnectionString.startsWith('enc:')) {
    // Encrypted at rest (enc:v1:...); this script holds no key, so it cannot tell the cluster.
    throw new Error('connection string is encrypted (enc:); this script cannot read it, list the tenant in SKIP_TENANTS');
  }
  const root = hostsOf(rootUri);
  return hostsOf(tenant.DbConnectionString).some((h) => root.includes(h));
}

function list(name) {
  return (process.env[name] || '').split(',').map((s) => s.trim()).filter((s) => s.length > 0);
}

/** Tenants to work on: enabled ones, limited by TENANT_IDS when set. */
function tenantFilter() {
  const filter = { IsDisabled: { $ne: true } };
  const ids = list('TENANT_IDS');
  if (ids.length > 0) {
    filter.TenantId = { $in: ids };
  }
  return filter;
}

// ---- Seed rows ----

function loadRows(file) {
  if (!fs.existsSync(file)) {
    throw new Error("seed file '" + file + "' not found");
  }
  const rows = JSON.parse(fs.readFileSync(file, 'utf8'));
  if (!Array.isArray(rows)) {
    throw new Error("seed file '" + file + "' must hold a JSON array of permission rows");
  }
  return rows;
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
    throw new Error('seed row ' + row._id + " has an unknown Type '" + row.Type + "'");
  }
  if (!(row.PermissionSeverity in PERMISSION_SEVERITY)) {
    throw new Error('seed row ' + row._id + " has an unknown PermissionSeverity '" + row.PermissionSeverity + "'");
  }
  stored.Type = RESOURCE_TYPE[row.Type];
  stored.PermissionSeverity = PERMISSION_SEVERITY[row.PermissionSeverity];
  stored.CreatedDate = toDate(row.CreatedDate);
  stored.LastUpdatedDate = toDate(row.LastUpdatedDate);
  return stored;
}

// ---- Run ----

try {
  const run = settings();
  guardWrites(run);
  const seed = loadRows(run.seedFile).map((row) => ({ row, stored: storedPermission(row) }));
  const db = new Mongo(run.rootUri).getDB(run.name);
  const skip = list('SKIP_TENANTS');
  const tenants = db.getCollection('Tenants').find(tenantFilter()).toArray();
  print('seed-tenant-permissions: root database ' + run.name + ', ' + tenants.length + ' tenants, ' + seed.length + ' rows'
    + (run.apply ? '' : ' (dry run: set APPLY=true, EXPECTED_DB and EXPECTED_HOST to write)'));

  const failed = [];
  let done = 0;
  let insertedTotal = 0;
  let presentTotal = 0;
  for (const tenant of tenants) {
    const label = String(tenant.TenantId || tenant._id);
    try {
      if (skip.includes(label)) {
        print('tenant ' + label + ': skipped (listed in SKIP_TENANTS)');
        continue;
      }
      if (!tenant.DBName) {
        throw new Error('no DBName');
      }
      if (!onRootCluster(run.rootUri, tenant)) {
        throw new Error('database is on another cluster (or has no connection string); run this script against that cluster, or list the tenant in SKIP_TENANTS');
      }
      const tenantDb = db.getSiblingDB(tenant.DBName);
      if (!tenantDb.getCollectionNames().includes('Permissions')) {
        print('tenant ' + label + ': skipped, no Permissions collection in ' + tenant.DBName);
        continue;
      }

      const permissions = tenantDb.getCollection('Permissions');
      let inserted = 0;
      let present = 0;
      for (const { row, stored } of seed) {
        if (permissions.findOne({ _id: row._id }, { _id: 1 }) || permissions.findOne({ Resource: row.Resource, OrganizationId: row.OrganizationId }, { _id: 1 })) {
          present++;
          continue;
        }
        if (run.apply) {
          permissions.insertOne(stored);
        }
        inserted++;
        print('  ' + (run.apply ? 'added' : 'would add') + ' ' + label + ' ' + tenant.DBName + ': ' + row.Resource + ' (' + row._id + ')');
      }
      print('tenant ' + label + ': ' + (run.apply ? 'added ' : 'would add ') + inserted + ', already there ' + present);
      insertedTotal += inserted;
      presentTotal += present;
      done++;
    } catch (error) {
      failed.push(label);
      print('tenant ' + label + ': failed: ' + String(error.message).split('\n')[0]);
    }
  }

  print('seed-tenant-permissions: ' + done + ' tenants done, ' + failed.length + ' failed; ' + insertedTotal
    + (run.apply ? ' rows added, ' : ' rows would be added, ') + presentTotal + ' already there' + (run.apply ? '' : ' (dry run: nothing written)'));
  if (failed.length > 0) {
    print('failed tenants: ' + failed.join(', '));
    quit(1);
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
