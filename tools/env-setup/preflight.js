// Read-only check of one environment before switch-over (design §10.3): lists every missing item, then exits 1; exits 0
// with "preflight clean" when nothing is missing. It writes nothing and prints no secret value or connection string.
// Run it again just before step 3 of docs/rollout.md.
//
//   ROOT_MONGO_URI=... ROOT_DB=... SNAPSHOT_DIR=server/tests/Api.Tests/Parity/snapshot [SKIP_TENANTS=x,y] [TENANT_IDS=a,b] \
//     mongosh --nodb --quiet --file tools/env-setup/preflight.js
//
// Checks, in the root database:
//   secret-document                  KeyValueStores entry blocks-secret-os-net-react (and secret-key: required key names in it)
//   health-ping-row                  BlocksServicesHealthConfigurations row blocks-os-net-react
//   actions                          KeyValueStores entry 'actions' (must already exist)
//   lmt-archive-restore-configuration  LmtArchiveRestoreConfigurations has a document (Api startup fails without it)
//   allowlist-twins                  IdentityConfigurations holds exactly one document and every old api path in its
//                                    AllowedApis has the twin for each owning area (compared without '/' and case, as Genesis)
//   localization-permissions         every enabled tenant has the 30 seed rows; a tenant on another cluster, or with no
//                                    connection string, is missing unless listed in SKIP_TENANTS
// Reported, not checked (INFO line):
//   heartbeat-grace                  the number of active heartbeat monitors (MonitorConfigurations, IsActive true,
//                                    MonitorConfigurationType 1 = InboundPing) and their shortest GracePeriodInSeconds:
//                                    rollout 3c and rollback step 2 must finish within it (docs/rollout.md)
// Not checked here: that the secret document equals a fresh merge (`SecretsMerge check`), the OIDC redirect URI, the
// in-cluster callers, UserRateLimitPerSecond, LMT registration: see docs/rollout.md.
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
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  const db = new Mongo(process.env.ROOT_MONGO_URI).getDB(process.env.ROOT_DB);
  const session = lib.session(db.getName());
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

  const identityCount = db.getCollection('IdentityConfigurations').countDocuments({});
  if (identityCount !== 1) {
    report('allowlist-twins', 'IdentityConfigurations must hold exactly one document, found ' + identityCount + '; there is no single allow-list to add twins to');
  } else {
    const identity = db.getCollection('IdentityConfigurations').findOne({});
    const allowed = Array.isArray(identity.AllowedApis) ? identity.AllowedApis : [];
    const { add, unresolved } = lib.allowListTwins(allowed, lib.loadSnapshot());
    if (add.length > 0) {
      report('allowlist-twins', add.length + " old paths lack a twin: '" + listed(add.map((a) => a.twin)) + "'; run allowlist-twins.js");
    }
    if (unresolved.length > 0) {
      report('allowlist-twins', 'no snapshot endpoint has: ' + listed(unresolved.map((u) => u.path)) + ' (decide by hand)');
    }
  }

  const heartbeats = db.getCollection('MonitorConfigurations').aggregate([
    { $match: { IsActive: true, MonitorConfigurationType: { $in: [1, 'InboundPing'] } } },
    { $group: { _id: null, count: { $sum: 1 }, shortestGrace: { $min: '$GracePeriodInSeconds' } } },
  ]).toArray();
  if (heartbeats.length === 0) {
    print('INFO heartbeat-grace: no active heartbeat monitor; the monitor switch (rollout 3c, rollback step 2) has no time bound');
  } else {
    print('INFO heartbeat-grace: ' + heartbeats[0].count + ' active heartbeat monitors; the shortest grace period is '
      + heartbeats[0].shortestGrace + ' s: finish rollout 3c (and rollback step 2) within it, or use the checkers-first order');
  }

  const seed = lib.loadPermissionRows();
  const skip = lib.list('SKIP_TENANTS');
  for (const tenant of db.getCollection('Tenants').find(lib.tenantFilter()).toArray()) {
    const label = String(tenant.TenantId || tenant._id);
    if (skip.includes(label)) {
      print('NOTE tenant ' + label + ' skipped (listed in SKIP_TENANTS)');
      continue;
    }
    if (!tenant.DBName || !lib.onRootCluster(session.rootUri, tenant)) {
      report('localization-permissions', 'tenant ' + label + ' is on another cluster (or has no connection string); run localization-permissions.js against that cluster and check there, or list it in SKIP_TENANTS');
      continue;
    }
    try {
      const tenantDb = db.getSiblingDB(tenant.DBName);
      if (!tenantDb.getCollectionNames().includes('Permissions')) {
        report('localization-permissions', 'tenant ' + label + ' has no Permissions collection in ' + tenant.DBName + ', so nothing can be seeded for it; fix the tenant, or list it in SKIP_TENANTS');
        continue;
      }
      const permissions = tenantDb.getCollection('Permissions');
      const absent = seed.filter((row) => !permissions.findOne({ $or: [{ _id: row._id }, { Resource: row.Resource, OrganizationId: row.OrganizationId }] }, { _id: 1 }));
      if (absent.length > 0) {
        report('localization-permissions', 'tenant ' + label + ' lacks ' + absent.length + ' of ' + seed.length + ' blocks-localization rows; run env-setup/localization-permissions.js');
      }
    } catch (error) {
      report('localization-permissions', 'tenant ' + label + ' could not be checked: ' + String(error.message).split('\n')[0]);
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
