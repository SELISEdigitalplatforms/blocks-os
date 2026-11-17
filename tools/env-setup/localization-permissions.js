// Seeds the 30 blocks-localization::* permission rows (localization-permissions.seed.json, the old repo's
// server/seed/localization-permissions.upsert.json) into every enabled tenant's Permissions collection (design §10.3).
// The permission names keep the literal 'blocks-localization'; nothing is renamed. Idempotent:
//   - a row is found by _id, else by Resource + OrganizationId; only a missing row is inserted;
//   - a row found has its descriptive fields (Name, Type, Description, Resource, ResourceGroup, IsBuiltIn, IsArchived,
//     PermissionSeverity, DependentPermissions, OrganizationId) put back to the seed's values when they differ;
//   - Roles, Tags, OrganizationIds and the dates are never touched on a row that exists, so assigned roles stay.
// A tenant whose database has no Permissions collection is skipped (nothing is created for it).
//
//   mongosh "<connection string>/<root database>" --quiet --file tools/env-setup/localization-permissions.js
//
// Settings (environment): TENANT_IDS (comma separated; default all enabled tenants), PERMISSIONS_FILE (default the seed
// file next to this script). The tenant databases are read from the Tenants collection (DBName) on the same server.
'use strict';

const lib = require(__dirname + '/lib.js');

const DESCRIPTIVE = ['Name', 'Type', 'Description', 'Resource', 'ResourceGroup', 'IsBuiltIn', 'IsArchived', 'PermissionSeverity', 'DependentPermissions', 'OrganizationId'];

function same(a, b) {
  return JSON.stringify(a === undefined ? null : a) === JSON.stringify(b === undefined ? null : b);
}

try {
  const seed = lib.loadPermissionRows();
  const tenants = db.getCollection('Tenants').find(lib.tenantFilter()).toArray();
  if (tenants.length === 0) {
    print('localization-permissions: no matching enabled tenants');
  }

  for (const tenant of tenants) {
    const label = tenant.TenantId || tenant._id;
    if (!tenant.DBName) {
      print('tenant ' + label + ': skipped, no DBName');
      continue;
    }
    const tenantDb = db.getSiblingDB(tenant.DBName);
    if (!tenantDb.getCollectionNames().includes('Permissions')) {
      print('tenant ' + label + ': skipped, no Permissions collection in ' + tenant.DBName);
      continue;
    }

    const permissions = tenantDb.getCollection('Permissions');
    let inserted = 0;
    let updated = 0;
    let unchanged = 0;
    for (const row of seed) {
      const existing = permissions.findOne({ _id: row._id }) || permissions.findOne({ Resource: row.Resource, OrganizationId: row.OrganizationId });
      if (!existing) {
        permissions.insertOne(row);
        inserted++;
        continue;
      }
      const changes = {};
      for (const field of DESCRIPTIVE) {
        if (!same(existing[field], row[field])) {
          changes[field] = row[field];
        }
      }
      if (Object.keys(changes).length > 0) {
        permissions.updateOne({ _id: existing._id }, { $set: changes });
        updated++;
      } else {
        unchanged++;
      }
    }
    print('tenant ' + label + ': inserted ' + inserted + ', updated ' + updated + ', unchanged ' + unchanged);
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
