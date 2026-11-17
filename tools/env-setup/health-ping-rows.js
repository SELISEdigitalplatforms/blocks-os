// Registers blocks-os-net-react for Genesis's health ping (design §10.3): root BlocksServicesHealthConfigurations gets a
// row copied from the blocks-os row (same os host /ping, same interval). Idempotent: an existing row is left as it is,
// so an interval an operator tuned stays.
//
//   mongosh "<connection string>/<root database>" --quiet --file tools/env-setup/health-ping-rows.js
//
// Settings (environment):
//   DISABLE_OLD_SERVICES=true   also set HealthCheckEnabled=false on the old Api rows (blocks-os, blocks-data,
//                               blocks-logic, blocks-localization, blocks-monitor-api); rows are kept, not deleted. Run
//                               this once the old services are shut down.
// Exit 1 when the blocks-os row to copy from is missing.
'use strict';

const lib = require(__dirname + '/lib.js');

try {
  const rows = db.getCollection('BlocksServicesHealthConfigurations');

  const existing = rows.findOne({ ServiceName: lib.NEW_SERVICE });
  if (existing) {
    print('health-ping-rows: row ' + lib.NEW_SERVICE + ' already exists, left as is');
  } else {
    const source = rows.findOne({ ServiceName: 'blocks-os' });
    if (!source) {
      throw new Error("no 'blocks-os' row in BlocksServicesHealthConfigurations to copy from; add it first (root database '" + db.getName() + "')");
    }
    const copy = Object.assign({}, source);
    delete copy._id;
    copy.ServiceName = lib.NEW_SERVICE;
    rows.insertOne(copy);
    print('health-ping-rows: added row ' + lib.NEW_SERVICE + ' (copied from blocks-os)');
  }

  if ((process.env.DISABLE_OLD_SERVICES || '').toLowerCase() === 'true') {
    const found = rows.find({ ServiceName: { $in: lib.OLD_HEALTH_SERVICES } }).toArray().map((r) => r.ServiceName);
    const result = rows.updateMany({ ServiceName: { $in: lib.OLD_HEALTH_SERVICES }, HealthCheckEnabled: { $ne: false } }, { $set: { HealthCheckEnabled: false } });
    print('health-ping-rows: old rows found ' + found.length + ', switched off ' + result.modifiedCount);
    for (const name of lib.OLD_HEALTH_SERVICES.filter((n) => !found.includes(n))) {
      print('  note: no row for ' + name);
    }
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
