// Read-only check of one environment before switch-over (design §10.3): lists every missing item, then exits 1; exits 0
// with "preflight clean" when nothing is missing. It writes nothing and prints no secret value (key names only).
//
//   mongosh "<connection string>/<root database>" --quiet --file tools/env-setup/preflight.js
//
// Checks, in the root database (the one in the connection string):
//   secret-document                  KeyValueStores entry blocks-secret-os-net-react (and secret-key: required keys in it)
//   health-ping-row                  BlocksServicesHealthConfigurations row blocks-os-net-react
//   actions                          KeyValueStores entry 'actions' (must already exist)
//   lmt-archive-restore-configuration  LmtArchiveRestoreConfigurations has a document (Api startup fails without it)
//   allowlist-twins                  every old path in IdentityConfigurations.AllowedApis has its /api/<area>/ twin
//   localization-permissions         every enabled tenant with a Permissions collection has the 30 seed rows
// Not checked here: that the secret document equals a fresh merge (`SecretsMerge check`), the OIDC callback, the
// in-cluster callers, UserRateLimitPerSecond: see docs/rollout.md.
//
// Settings (environment): SNAPSHOT_DIR, TENANT_IDS, PERMISSIONS_FILE (as for the scripts that fix these).
'use strict';

const lib = require(__dirname + '/lib.js');

const LIST_LIMIT = 20;
const missing = [];

function report(code, message) {
  missing.push(code);
  print('MISSING ' + code + ': ' + message);
}

function listed(items) {
  const shown = items.slice(0, LIST_LIMIT).join(', ');
  return items.length > LIST_LIMIT ? shown + ', ... (' + (items.length - LIST_LIMIT) + ' more)' : shown;
}

try {
  const root = db.getName();
  const keyValues = db.getCollection('KeyValueStores');

  const secret = keyValues.findOne({ Key: lib.SECRET_KEY });
  if (!secret) {
    report('secret-document', "KeyValueStores has no entry with Key '" + lib.SECRET_KEY + "' (root database '" + root + "'); write it with SecretsMerge write");
  } else {
    const lacking = lib.missingSecretKeys(secret.Value);
    if (lacking.length > 0) {
      report('secret-key', "the secret document '" + lib.SECRET_KEY + "' lacks: " + lacking.join(', '));
    }
  }

  if (!db.getCollection('BlocksServicesHealthConfigurations').findOne({ ServiceName: lib.NEW_SERVICE })) {
    report('health-ping-row', "BlocksServicesHealthConfigurations has no row with ServiceName '" + lib.NEW_SERVICE + "'; run env-setup/health-ping-rows.js");
  }

  if (!keyValues.findOne({ Key: 'actions' })) {
    report('actions', "KeyValueStores has no entry with Key 'actions'; it must already exist");
  }

  if (!db.getCollection('LmtArchiveRestoreConfigurations').findOne({})) {
    report('lmt-archive-restore-configuration', 'LmtArchiveRestoreConfigurations has no document; Api startup fails without it');
  }

  const identity = db.getCollection('IdentityConfigurations').findOne({});
  if (!identity) {
    report('allowlist-twins', 'IdentityConfigurations has no document, so there is no allow-list to add twins to');
  } else {
    const allowed = Array.isArray(identity.AllowedApis) ? identity.AllowedApis : [];
    const { add, unresolved } = lib.allowListTwins(allowed, lib.loadSnapshot());
    if (add.length > 0) {
      report('allowlist-twins', add.length + ' old paths lack their /api/<area>/ twin: ' + listed(add) + '; run allowlist-twins.js');
    }
    if (unresolved.length > 0) {
      report('allowlist-twins', 'no single owner area for: ' + listed(unresolved.map((u) => u.path)) + ' (decide by hand)');
    }
  }

  const seed = lib.loadPermissionRows();
  for (const tenant of db.getCollection('Tenants').find(lib.tenantFilter()).toArray()) {
    const label = tenant.TenantId || tenant._id;
    const tenantDb = tenant.DBName ? db.getSiblingDB(tenant.DBName) : null;
    if (tenantDb === null || !tenantDb.getCollectionNames().includes('Permissions')) {
      print('WARN tenant ' + label + ' has no Permissions collection on this server; localization permissions cannot be seeded for it here');
      continue;
    }
    const permissions = tenantDb.getCollection('Permissions');
    const absent = seed.filter((row) => !permissions.findOne({ $or: [{ _id: row._id }, { Resource: row.Resource, OrganizationId: row.OrganizationId }] }, { _id: 1 }));
    if (absent.length > 0) {
      report('localization-permissions', 'tenant ' + label + ' lacks ' + absent.length + ' of ' + seed.length + ' blocks-localization rows; run env-setup/localization-permissions.js');
    }
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}

if (missing.length === 0) {
  print('preflight clean');
} else {
  print('preflight: ' + missing.length + ' missing');
  quit(1);
}
