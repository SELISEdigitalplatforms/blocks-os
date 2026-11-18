// Adds the api/<area>/ twin of every old path to IdentityConfigurations.AllowedApis (design §10.3). Genesis 4.6.4
// (OnboardingApiAccessMiddleware.IsOsAllowedApi) trims '/' from the request path and looks it up, ignoring case, in the
// stored entries as they are, so entries normally have no leading slash ('api/Project/Get'). The Api's legacy rewrite
// hands Genesis the new path, so each old path needs its twin. Rules:
//   - entries are read with or without a leading or trailing '/';
//   - a twin is written in the form of its source: 'api/X' gives 'api/<area>/X', '/api/X/' gives '/api/<area>/X/';
//   - every area whose snapshot has the path gets a twin (os, then data, logic, localization, monitor);
//   - a twin already present (compared without slashes and case) is not added again; old entries are kept (rollback);
//   - a path no snapshot endpoint has is listed as UNRESOLVED and the run exits 1 (the other twins are still added);
//   - IdentityConfigurations must hold exactly one document (Genesis reads the first); its _id is printed.
// Idempotent. Dry run by default.
//
//   ROOT_MONGO_URI=... ROOT_DB=... SNAPSHOT_DIR=server/tests/Api.Tests/Parity/snapshot \
//     [APPLY=true EXPECTED_DB=<root db>] mongosh --nodb --quiet --file tools/allowlist-twins.js
//
// Every change is printed as one `CHANGE {json}` line (applied true or false), for a reverse script.
'use strict';

const lib = require(__dirname + '/env-setup/lib.js');

try {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  const db = new Mongo(process.env.ROOT_MONGO_URI).getDB(process.env.ROOT_DB);
  const session = lib.session(db.getName());
  lib.guardWrites(session);
  const snapshot = lib.loadSnapshot();

  const identity = db.getCollection('IdentityConfigurations');
  const count = identity.countDocuments({});
  if (count !== 1) {
    throw new Error("IdentityConfigurations must hold exactly one document, found " + count + " (root database '" + db.getName() + "'); fix that first");
  }
  const doc = identity.findOne({});
  const docId = String(doc._id);
  print('allowlist-twins: IdentityConfigurations document ' + docId + ' in ' + db.getName() + (session.apply ? '' : ' (dry run: set APPLY=true and EXPECTED_DB to write)'));

  const allowed = Array.isArray(doc.AllowedApis) ? doc.AllowedApis : [];
  const { add, unresolved } = lib.allowListTwins(allowed, snapshot);
  if (add.length > 0 && session.apply) {
    db.getCollection('IdentityConfigurations').updateOne({ _id: doc._id }, { $addToSet: { AllowedApis: { $each: add.map((a) => a.twin) } } });
  }
  for (const item of add) {
    print(lib.changeLine(session, { action: 'allowlist-twin-added', collection: 'IdentityConfigurations', docId, twin: item.twin, area: item.area, source: item.source }));
  }
  print('allowlist-twins: ' + allowed.length + ' existing entries, ' + (session.apply ? 'added ' : 'would add ') + add.length + ' twins');

  for (const item of unresolved) {
    print('UNRESOLVED ' + item.path + ': ' + item.reason);
  }
  if (unresolved.length > 0) {
    quit(1);
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
