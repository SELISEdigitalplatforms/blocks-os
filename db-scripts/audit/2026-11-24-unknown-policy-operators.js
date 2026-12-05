// Audit: finds data access policy rules, and validation rule conditions, whose Operator is not one of the 15 legacy
// names (EQUAL .. REGEX, all that Genesis knew before 4.6.6).
//
// Purpose. Genesis 4.6.6 adds EXISTS_IN and NOT_EXISTS_IN and rejects an Operator it does not know. A stored rule with an
// unknown name (typo, retired operator, a number instead of a name) would stop working at the upgrade. This script lists
// every such rule so it can be fixed before rollout.
//
// Validation rules (DataValidations) take only the 15 names, in 4.6.6 too: a condition ("only when", When) or a
// reference filter (TargetFilter) with EXISTS_IN, NOT_EXISTS_IN or any other operator makes every write to that schema
// fail on 4.6.6 and breaks loading the schema on older Genesis. Every save path refuses them from 4.6.6; this script
// reports any already stored, before and after the upgrade.
//
// Known names: EQUAL, NOT_EQUAL, GREATER_THAN, GREATER_THAN_OR_EQUAL, LESS_THAN, LESS_THAN_OR_EQUAL, CONTAIN, NOT_CONTAIN,
// IN, NOT_IN, START_WITH, END_WITH, IS_NULL, IS_NOT_NULL, REGEX.
//
// RUN ON EVERY ENVIRONMENT (dev, stg, prod) BEFORE ROLLOUT, i.e. BEFORE Genesis 4.6.6 is deployed. EXPECTED OUTPUT: NO
// JSON LINES, only the totals line ("... 0 unknown operators (0 in validation rules), 0 failed ..."). Exit 1 if any unknown operator is found or a
// tenant failed, else 0.
//
// EXISTS_IN and NOT_EXISTS_IN are NOT in the 15 names above (they are new in 4.6.6), so this script reports them. Before the
// upgrade none exist, so none are reported; if they are reported in a policy, someone saved cross-schema rules already
// (run the audit before the upgrade, not after). In a validation rule they are always wrong: fix or remove that rule.
//
// READ ONLY: nothing is written.
//
// What it walks: in each tenant database, every document of DataAccessPolicys: RuleGroup.Rules and, recursively,
// RuleGroup.NestedGroups (to depth 10), and the same for any rule's Reference.Filter group (a lookup rule's own filter);
// and every document of DataValidations: each rule of Validations, its When and TargetFilter groups the same way.
// A group nested deeper than 10 is reported as a "too deep" line (it is not checked past that depth).
//
// Settings (environment only; no connection string on a command line or in a file), the same as seed-tenant-permissions.js:
//   ROOT_MONGO_URI   connection string of the root database's server
//   ROOT_DB          name of the root database (its Tenants collection lists the tenants)
//   TENANT_IDS       optional, comma separated: only these tenants
//   DBS              optional, comma separated database names: audit exactly these databases instead of the Tenants list
//   (a tenant on another cluster is reported as failed; run the script against that cluster instead)
//
//   mongosh --nodb --quiet --file db-scripts/audit/2026-11-24-unknown-policy-operators.js
//
// Output: one JSON line per unknown rule: {"db":...,"policyId":...,"policyName":...,"schemaName":...,"operator":...}
// for a policy, {"db":...,"collection":"DataValidations","validationId":...,"schemaId":...,"fieldName":...,"rule":<index>,
// "group":"When"|"TargetFilter","operator":...} for a validation rule, followed by a totals line. No connection string
// is printed.
'use strict';

const KNOWN_OPERATORS = new Set([
  'EQUAL', 'NOT_EQUAL', 'GREATER_THAN', 'GREATER_THAN_OR_EQUAL', 'LESS_THAN', 'LESS_THAN_OR_EQUAL',
  'CONTAIN', 'NOT_CONTAIN', 'IN', 'NOT_IN', 'START_WITH', 'END_WITH', 'IS_NULL', 'IS_NOT_NULL', 'REGEX',
]);
const MAX_DEPTH = 10;
const COLLECTION = 'DataAccessPolicys';
const VALIDATIONS = 'DataValidations';

function list(name) {
  return (process.env[name] || '').split(',').map((s) => s.trim()).filter((s) => s.length > 0);
}

/** Hosts (host:port, lower case) of a MongoDB connection string; never the credentials. */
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

function onRootCluster(rootUri, tenant) {
  if (typeof tenant.DbConnectionString === 'string' && tenant.DbConnectionString.startsWith('enc:')) {
    // Encrypted at rest (enc:v1:...); this script holds no key, so it cannot tell the cluster.
    throw new Error('connection string is encrypted (enc:); this script cannot read it, leave the tenant out with TENANT_IDS');
  }
  const root = hostsOf(rootUri);
  return hostsOf(tenant.DbConnectionString).some((h) => root.includes(h));
}

/** Calls found(operator) for each unknown rule in the group; tooDeep() for a group past MAX_DEPTH. depth 1 = the root group. */
function walkGroup(group, depth, found, tooDeep) {
  if (!group || typeof group !== 'object') {
    return;
  }
  if (depth > MAX_DEPTH) {
    tooDeep();
    return;
  }
  for (const rule of Array.isArray(group.Rules) ? group.Rules : []) {
    if (!rule || typeof rule !== 'object') {
      continue;
    }
    if (typeof rule.Operator !== 'string' || !KNOWN_OPERATORS.has(rule.Operator)) {
      found(rule.Operator);
    }
    // A lookup rule's own filter group starts a new walk of its own.
    if (rule.Reference && rule.Reference.Filter) {
      walkGroup(rule.Reference.Filter, 1, found, tooDeep);
    }
  }
  for (const nested of Array.isArray(group.NestedGroups) ? group.NestedGroups : []) {
    walkGroup(nested, depth + 1, found, tooDeep);
  }
}

function auditDatabase(database, name, counts) {
  const collections = database.getCollectionNames();
  if (collections.includes(VALIDATIONS)) {
    auditValidations(database, name, counts);
  } else {
    print('db ' + name + ': no ' + VALIDATIONS + ' collection, skipped');
  }
  if (!collections.includes(COLLECTION)) {
    print('db ' + name + ': no ' + COLLECTION + ' collection, skipped');
    return;
  }
  const cursor = database.getCollection(COLLECTION).find({}, { ItemId: 1, PolicyName: 1, SchemaName: 1, RuleGroup: 1 });
  for (const policy of cursor) {
    counts.policies++;
    const base = {
      db: name,
      policyId: String(policy.ItemId !== undefined ? policy.ItemId : policy._id),
      policyName: policy.PolicyName,
      schemaName: policy.SchemaName,
    };
    walkGroup(
      policy.RuleGroup, 1,
      (operator) => {
        counts.unknown++;
        print(JSON.stringify(Object.assign({}, base, { operator: operator === undefined ? null : operator })));
      },
      () => {
        counts.unknown++;
        print(JSON.stringify(Object.assign({}, base, { operator: 'too deep: group nested past depth ' + MAX_DEPTH })));
      });
  }
}

/** Validation rules' When and TargetFilter groups: the same 15 names, at any depth. */
function auditValidations(database, name, counts) {
  const cursor = database.getCollection(VALIDATIONS).find({}, { ItemId: 1, SchemaId: 1, FieldName: 1, Validations: 1 });
  for (const validation of cursor) {
    counts.validations++;
    const rules = Array.isArray(validation.Validations) ? validation.Validations : [];
    rules.forEach((rule, index) => {
      if (!rule || typeof rule !== 'object') {
        return;
      }
      for (const group of ['When', 'TargetFilter']) {
        const base = {
          db: name,
          collection: VALIDATIONS,
          validationId: String(validation.ItemId !== undefined ? validation.ItemId : validation._id),
          schemaId: validation.SchemaId,
          fieldName: validation.FieldName,
          rule: index,
          group,
        };
        walkGroup(
          rule[group], 1,
          (operator) => {
            counts.unknown++;
            counts.unknownValidations++;
            print(JSON.stringify(Object.assign({}, base, { operator: operator === undefined ? null : operator })));
          },
          () => {
            counts.unknown++;
            counts.unknownValidations++;
            print(JSON.stringify(Object.assign({}, base, { operator: 'too deep: group nested past depth ' + MAX_DEPTH })));
          });
      }
    });
  }
}

// ---- Run ----

try {
  if (!process.env.ROOT_MONGO_URI || !process.env.ROOT_DB) {
    throw new Error('set ROOT_MONGO_URI and ROOT_DB in the environment (run as: mongosh --nodb --file <script>)');
  }
  const rootUri = process.env.ROOT_MONGO_URI;
  const root = new Mongo(rootUri).getDB(process.env.ROOT_DB);
  const counts = { policies: 0, validations: 0, unknown: 0, unknownValidations: 0 };
  const failed = [];
  const only = list('DBS');
  let audited = 0;

  if (only.length > 0) {
    for (const name of only) {
      try {
        auditDatabase(root.getSiblingDB(name), name, counts);
        audited++;
      } catch (error) {
        failed.push(name);
        print('db ' + name + ': failed: ' + String(error.message).split('\n')[0]);
      }
    }
  } else {
    const filter = { IsDisabled: { $ne: true } };
    const ids = list('TENANT_IDS');
    if (ids.length > 0) {
      filter.TenantId = { $in: ids };
    }
    for (const tenant of root.getCollection('Tenants').find(filter).toArray()) {
      const label = String(tenant.TenantId || tenant._id);
      try {
        if (!tenant.DBName) {
          throw new Error('no DBName');
        }
        if (!onRootCluster(rootUri, tenant)) {
          throw new Error('database is on another cluster (or has no connection string); run this script against that cluster');
        }
        auditDatabase(root.getSiblingDB(tenant.DBName), tenant.DBName, counts);
        audited++;
      } catch (error) {
        failed.push(label);
        print('tenant ' + label + ': failed: ' + String(error.message).split('\n')[0]);
      }
    }
  }

  print('unknown-policy-operators: ' + audited + ' databases audited, ' + counts.policies + ' policies, '
    + counts.validations + ' validations, ' + counts.unknown + ' unknown operators (' + counts.unknownValidations
    + ' in validation rules), ' + failed.length + ' failed (read only: nothing written)');
  if (failed.length > 0) {
    print('failed: ' + failed.join(', '));
  }
  if (failed.length > 0 || counts.unknown > 0) {
    quit(1);
  }
} catch (error) {
  print('ERROR: ' + error.message);
  quit(1);
}
