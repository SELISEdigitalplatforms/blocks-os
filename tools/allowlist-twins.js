// Adds the /api/<area>/ twin of every old path to IdentityConfigurations.AllowedApis (design §10.3). Genesis compares
// allow-list paths exactly, and the Api's legacy rewrite hands it the new path, so each old path needs its twin; the old
// entries stay (rollback). Idempotent: a twin already there is not added again.
//
//   mongosh "<connection string>/<root database>" --quiet --file tools/allowlist-twins.js
//
// Settings (environment): SNAPSHOT_DIR = server/tests/Api.Tests/Parity/snapshot (the owner of a path is the area whose
// snapshot has it: os first, else the one other area). Exit 1 when the document is missing or a path has no single
// owner (those are listed; the other twins are still added). Prints paths and counts, nothing else.
'use strict';

const lib = require(__dirname + '/env-setup/lib.js');

try {
  const snapshot = lib.loadSnapshot();
  // Genesis reads the first document of the collection, so that is the one that matters.
  const collection = db.getCollection('IdentityConfigurations');
  const doc = collection.findOne({});
  if (!doc) {
    throw new Error("IdentityConfigurations has no document; the root database '" + db.getName() + "' is not set up (preflight lists what is missing)");
  }

  const allowed = Array.isArray(doc.AllowedApis) ? doc.AllowedApis : [];
  const { add, unresolved } = lib.allowListTwins(allowed, snapshot);
  if (add.length > 0) {
    collection.updateOne({ _id: doc._id }, { $addToSet: { AllowedApis: { $each: add } } });
  }

  print('allowlist-twins: ' + allowed.length + ' existing entries, added ' + add.length + ' twins');
  for (const path of add) {
    print('  + ' + path);
  }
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
