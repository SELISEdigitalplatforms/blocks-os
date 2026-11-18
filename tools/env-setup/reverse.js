// The exact undo of an apply run: reads the `CHANGE {json}` lines the other scripts printed (CHANGES_FILE, a file
// path; lines that do not start with `CHANGE ` are ignored, and so are records with applied=false) and undoes them,
// last change first:
//   allowlist-twin-added      removes that twin from the IdentityConfigurations document's AllowedApis
//   permission-row-inserted   deletes that row (by tenant database and _id) from the tenant's Permissions
//   health-row-inserted       deletes the row of that ServiceName (only blocks-os-net-react)
//   health-row-disabled       sets HealthCheckEnabled=true on that row (exactly the rows the run switched off)
//   health-row-enabled        sets HealthCheckEnabled=false on that row
// A row that was already off before the run is not in the file, so it stays off. A record this script does not know
// stops the run before anything is undone. Dry run by default; APPLY=true plus EXPECTED_DB and EXPECTED_HOST to write.
// This is the exact undo for `DISABLE_OLD_SERVICES`; `ENABLE_OLD_SERVICES` is the blunt "all five old rows on".
//
//   ROOT_MONGO_URI=... ROOT_DB=... CHANGES_FILE=changes.txt [APPLY=true EXPECTED_DB=<root db> EXPECTED_HOST=<host>] \
//     mongosh --nodb --quiet --file tools/env-setup/reverse.js
//
// Each undone change is printed as one `REVERSE {json}` line.
'use strict';

const fs = require('fs');
const lib = require(__dirname + '/lib.js');

const KNOWN = ['allowlist-twin-added', 'permission-row-inserted', 'health-row-inserted', 'health-row-disabled', 'health-row-enabled'];

try {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  const file = process.env.CHANGES_FILE;
  if (!file || !fs.existsSync(file)) {
    throw new Error('set CHANGES_FILE to the file holding the CHANGE lines of the run to undo');
  }
  const db = new Mongo(process.env.ROOT_MONGO_URI).getDB(process.env.ROOT_DB);
  const session = lib.session(db.getName());
  lib.guardWrites(session);

  const records = fs.readFileSync(file, 'utf8').split('\n')
    .filter((line) => line.startsWith('CHANGE '))
    .map((line) => JSON.parse(line.slice('CHANGE '.length)))
    .filter((record) => record.applied === true);
  const unknown = records.filter((r) => !KNOWN.includes(r.action));
  if (unknown.length > 0) {
    throw new Error('unknown records, nothing undone: ' + [...new Set(unknown.map((r) => r.action))].join(', '));
  }
  print('reverse: ' + records.length + ' applied changes in ' + file + ', root database ' + db.getName() + (session.apply ? '' : ' (dry run: set APPLY=true, EXPECTED_DB and EXPECTED_HOST to write)'));

  const out = (record) => print('REVERSE ' + JSON.stringify(Object.assign({ applied: session.apply }, record)));
  const health = db.getCollection('BlocksServicesHealthConfigurations');
  let failed = 0;
  for (const record of records.reverse()) {
    try {
      if (record.action === 'allowlist-twin-added') {
        const identity = db.getCollection('IdentityConfigurations');
        const doc = identity.find({}).toArray().find((d) => String(d._id) === record.docId);
        if (!doc) {
          throw new Error('IdentityConfigurations document ' + record.docId + ' not found');
        }
        if (session.apply) {
          identity.updateOne({ _id: doc._id }, { $pull: { AllowedApis: record.twin } });
        }
        out({ action: 'allowlist-twin-removed', docId: record.docId, twin: record.twin });
      } else if (record.action === 'permission-row-inserted') {
        if (session.apply) {
          db.getSiblingDB(record.db).getCollection('Permissions').deleteOne({ _id: record._id, Resource: record.Resource });
        }
        out({ action: 'permission-row-deleted', db: record.db, _id: record._id });
      } else if (record.action === 'health-row-inserted') {
        if (record.ServiceName !== lib.NEW_SERVICE) {
          throw new Error('refusing to delete the health row of ' + record.ServiceName);
        }
        if (session.apply) {
          health.deleteOne({ ServiceName: record.ServiceName });
        }
        out({ action: 'health-row-deleted', ServiceName: record.ServiceName });
      } else {
        const on = record.action === 'health-row-disabled';
        if (session.apply) {
          health.updateOne({ ServiceName: record.ServiceName }, { $set: { HealthCheckEnabled: on } });
        }
        out({ action: on ? 'health-row-enabled' : 'health-row-disabled', ServiceName: record.ServiceName });
      }
    } catch (error) {
      failed++;
      print('failed to undo ' + record.action + ': ' + String(error.message).split('\n')[0]);
    }
  }
  print('reverse: ' + (records.length - failed) + ' undone, ' + failed + ' failed');
  if (failed > 0) {
    quit(1);
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
