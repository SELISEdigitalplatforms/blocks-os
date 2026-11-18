// Registers blocks-os-net-react for Genesis's health ping (design §10.3): root BlocksServicesHealthConfigurations gets a
// row copied from the blocks-os row (same os host /ping, same interval; a new ItemId when the source has one).
// Idempotent: an existing row is left as it is, so an interval an operator tuned stays. Dry run by default.
//
//   ROOT_MONGO_URI=... ROOT_DB=... [APPLY=true EXPECTED_DB=<root db>] \
//     mongosh --nodb --quiet --file tools/env-setup/health-ping-rows.js
//
// Settings (environment, besides ROOT_MONGO_URI, ROOT_DB, APPLY, EXPECTED_DB):
//   DISABLE_OLD_SERVICES=true  set HealthCheckEnabled=false on the old Api rows (blocks-os, blocks-data, blocks-logic,
//                              blocks-localization, blocks-monitor-api); rows are kept. Run it only AFTER the old pods
//                              have stopped (docs/rollout.md step 7). Each row switched off is named in a CHANGE line.
//   ENABLE_OLD_SERVICES=true   the reverse, for a rollback: set HealthCheckEnabled=true on those rows again.
// Every change is printed as one `CHANGE {json}` line (applied true or false). Exit 1 when the blocks-os row to copy
// from is missing or a setting is refused.
'use strict';

const lib = require(__dirname + '/lib.js');

try {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  const db = new Mongo(process.env.ROOT_MONGO_URI).getDB(process.env.ROOT_DB);
  const session = lib.session(db.getName());
  lib.guardWrites(session);
  const disable = (process.env.DISABLE_OLD_SERVICES || '').toLowerCase() === 'true';
  const enable = (process.env.ENABLE_OLD_SERVICES || '').toLowerCase() === 'true';
  if (disable && enable) {
    throw new Error('DISABLE_OLD_SERVICES and ENABLE_OLD_SERVICES cannot both be true');
  }
  const rows = db.getCollection('BlocksServicesHealthConfigurations');
  print('health-ping-rows: root database ' + db.getName() + (session.apply ? '' : ' (dry run: set APPLY=true and EXPECTED_DB to write)'));

  if (rows.findOne({ ServiceName: lib.NEW_SERVICE })) {
    print('health-ping-rows: row ' + lib.NEW_SERVICE + ' already exists, left as is');
  } else {
    const source = rows.findOne({ ServiceName: 'blocks-os' });
    if (!source) {
      throw new Error("no 'blocks-os' row in BlocksServicesHealthConfigurations to copy from; add it first (root database '" + db.getName() + "')");
    }
    const copy = Object.assign({}, source);
    delete copy._id;
    copy.ServiceName = lib.NEW_SERVICE;
    if ('ItemId' in copy) {
      copy.ItemId = lib.newItemId();
    }
    if (session.apply) {
      rows.insertOne(copy);
    }
    print(lib.changeLine(session, { action: 'health-row-inserted', ServiceName: lib.NEW_SERVICE, copiedFrom: 'blocks-os', ItemId: copy.ItemId }));
  }

  if (disable || enable) {
    const target = enable;
    const present = rows.find({ ServiceName: { $in: lib.OLD_HEALTH_SERVICES } }).toArray();
    const changing = present.filter((r) => r.HealthCheckEnabled !== target);
    for (const row of changing) {
      if (session.apply) {
        rows.updateOne({ _id: row._id }, { $set: { HealthCheckEnabled: target } });
      }
      print(lib.changeLine(session, { action: target ? 'health-row-enabled' : 'health-row-disabled', ServiceName: row.ServiceName }));
    }
    print('health-ping-rows: old rows found ' + present.length + ', ' + (session.apply ? '' : 'would be ') + (target ? 'switched on ' : 'switched off ') + changing.length);
    for (const name of lib.OLD_HEALTH_SERVICES.filter((n) => !present.some((r) => r.ServiceName === n))) {
      print('  note: no row for ' + name);
    }
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
