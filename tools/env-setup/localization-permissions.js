// Seeds the 30 blocks-localization::* permission rows (localization-permissions.seed.json, the old repo's
// server/seed/localization-permissions.upsert.json) into every enabled tenant's Permissions collection (design §10.3).
// The permission names keep the literal 'blocks-localization'; nothing is renamed.
//
// INSERT ONLY. A row that exists (found by _id, else by Resource + OrganizationId) is never touched: not its Roles, not
// an archived flag, not a description an admin edited. A missing row is inserted with the stored types Genesis reads:
// Type and PermissionSeverity as the enum ints (ResourceType Endpoint = 1; PermissionSeverity None 0, Critical 1, High 2,
// Medium 3, Low 4), CreatedDate and LastUpdatedDate as BSON dates. Idempotent: a second run inserts nothing.
//
// A tenant is worked on only when its connection string (Tenants.DbConnectionString) names a host of the root's server
// (ROOT_MONGO_URI). A tenant on another cluster, or with no connection string, is NOT written and fails the run (exit 1)
// unless its TenantId is listed in SKIP_TENANTS; run the script against that cluster instead. A tenant whose database has
// no Permissions collection is skipped (nothing is created). Each tenant is done in its own try/catch; the run ends
// with a summary of failed tenants and exits 1 if any failed.
//
//   ROOT_MONGO_URI=... ROOT_DB=... [APPLY=true EXPECTED_DB=<root db>] [TENANT_IDS=a,b] [SKIP_TENANTS=x,y] \
//     mongosh --nodb --quiet --file tools/env-setup/localization-permissions.js
//
// Dry run by default. Every row inserted is printed as one `CHANGE {json}` line (applied true or false) with the tenant,
// its database and the row's _id, for a reverse script. PERMISSIONS_FILE overrides the seed file.
'use strict';

const lib = require(__dirname + '/lib.js');

try {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  const db = new Mongo(process.env.ROOT_MONGO_URI).getDB(process.env.ROOT_DB);
  const session = lib.session(db.getName());
  lib.guardWrites(session);
  const seed = lib.loadPermissionRows().map((row) => ({ row, stored: lib.storedPermission(row) }));
  const skip = lib.list('SKIP_TENANTS');
  const tenants = db.getCollection('Tenants').find(lib.tenantFilter()).toArray();
  print('localization-permissions: root database ' + db.getName() + ', ' + tenants.length + ' tenants' + (session.apply ? '' : ' (dry run: set APPLY=true and EXPECTED_DB to write)'));

  const failed = [];
  let done = 0;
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
      if (!lib.onRootCluster(session.rootUri, tenant)) {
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
        if (session.apply) {
          permissions.insertOne(stored);
        }
        inserted++;
        print(lib.changeLine(session, { action: 'permission-row-inserted', tenantId: label, db: tenant.DBName, collection: 'Permissions', _id: row._id, Resource: row.Resource }));
      }
      print('tenant ' + label + ': ' + (session.apply ? 'inserted ' : 'would insert ') + inserted + ', already present ' + present);
      done++;
    } catch (error) {
      failed.push(label);
      print('tenant ' + label + ': failed: ' + String(error.message).split('\n')[0]);
    }
  }

  print('localization-permissions: ' + done + ' tenants done, ' + failed.length + ' failed');
  if (failed.length > 0) {
    print('failed tenants: ' + failed.join(', '));
    quit(1);
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
