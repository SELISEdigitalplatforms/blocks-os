# Runbook: cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN)

Rollout of cross-schema access policy rules: Genesis 4.7.0 (new operators `EXISTS_IN` and `NOT_EXISTS_IN`), the Data
Gateway that saves them, and the console editor. Order of environments: dev, then stg, then prod. The steps run in order;
do not skip ahead.

The switch is `DataGateway:CrossSchemaAccessRules` with three values:

| Value | Saving rules and the editor |
|---|---|
| `Off` (default) | stopped |
| `TenantSchemas` | allowed for a rule whose target is a schema of the same tenant |
| `AllSchemas` | allowed for any target schema |

It must be set on **both** the Api host and the Worker host of this repo (schema import runs in the Worker).

## 1. Before anything: audit the stored operators

Genesis 4.7.0 rejects an `Operator` it does not know. A stored rule with an unknown name (typo, retired operator, a number
instead of a name) would stop working at the upgrade. Run the read-only audit on **every environment (dev, stg, prod)
before any pod runs Genesis 4.7.0** (`EXISTS_IN` and `NOT_EXISTS_IN` are not among the 15 legacy names, so the audit also
reports them; before the upgrade none exist, so none show up).

    read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI
    export ROOT_DB=<root database>
    mongosh --nodb --quiet --file db-scripts/audit/2026-11-24-unknown-policy-operators.js
    echo "exit $?"

Optional: `TENANT_IDS=a,b` limits it to those tenants; `DBS=db1,db2` audits exactly those databases. A tenant on another
cluster is reported as failed: run the script against that cluster too.

- **Expected:** no JSON lines, only the totals line (`... 0 unknown operators, 0 failed ...`), exit 0.
- **If not empty:** each JSON line names the database, policy id, policy name, schema and the bad operator (or a group
  nested past depth 10). Fix or delete that rule (in the policy editor, or by an update on `DataAccessPolicys`) and run
  the audit again until it is clean. Do not continue while it reports anything. A `failed` tenant must be audited from its
  own cluster.
- If `EXISTS_IN` lines appear, cross-schema rules were already saved somewhere; find out where before going on.

## 2. Owner checks still outstanding

- **Almora fingerprint before/after proof.** Run `ClsDumpGoldenTests` (an xUnit `[Fact]`) with
  `DATA_GATEWAY_GOLDEN_OUT` set, against the Almora dump in `db-scripts/almora/dg`, once before and once after the Genesis
  change. All 51 fingerprints must be identical. **Not run yet: the dump was not available.** The rollout must not pass
  step 4 in prod until this is done.

## 3. Release Genesis 4.7.0

Publish Genesis 4.7.0. The branches of this repo that reference it pin it afterwards (until then it restores only from a
local feed, so no CI build of those branches can pass). Merge only after the package is on the feed.

## 4. Deploy this repo with the switch `Off`

Deploy with `DataGateway:CrossSchemaAccessRules=Off` (the default; leave it unset or set it explicitly) on the Api **and**
the Worker. Nothing changes for users: saving cross-schema rules and the editor stay off.

## 5. Every pod of this repo on the new build: set `TenantSchemas`

Wait until **every** pod (Api and Worker, all replicas) runs the new build, then set
`DataGateway:CrossSchemaAccessRules=TenantSchemas` on the Api and the Worker.

Why: an old pod does not know `EXISTS_IN`. On an old pod one such rule breaks the whole packed snapshot (all schemas of
the tenant), not just its own schema.

## 6. `blocks-iam` and `blocks-release` on Genesis 4.7.0: set `AllSchemas`

Both repos carry their own Genesis pin (branch `feat/genesis-4.7.0`, commit `chore: Genesis 4.7.0`). They read the same
policies, so they must be deployed with 4.7.0 before a rule may target a schema of another service. Their bump also
brings the Genesis 4.6.x changes (iam was on 4.6.4, release on 4.6.3): review that delta before deploying. After both are
deployed everywhere, set `DataGateway:CrossSchemaAccessRules=AllSchemas` on the Api and the Worker.

## 7. Rollback

Set `DataGateway:CrossSchemaAccessRules=Off` on the Api and the Worker.

- Saving cross-schema rules and the editor stop.
- Rules already saved **keep being evaluated** (evaluation is not behind the switch), so they still work.
- To disable a saved rule, delete it in the editor (set the switch back to `TenantSchemas` or `AllSchemas` first if the
  editor is needed), or delete it from `DataAccessPolicys`.
- Do not roll a pod back to a build without Genesis 4.7.0 while saved cross-schema rules exist (see step 5).

## 8. What admins see, and the indexes to add

In the policy editor a rule can use the operator `EXISTS_IN` / `NOT_EXISTS_IN` (shown in the rule's plain-language summary): the record passes if a record of the
target schema exists (or not) where the target field equals this record's field, narrowed by an optional filter on the
target schema. The editor does not check indexes; that is up to whoever adds the rule.

A rule runs one lookup per checked record, so add indexes on the **target collection**: the WHERE (filter) fields and
the target field. Example: policy on `Employee`, "an employee is visible only if its department is active":
`Employee.DepartmentId` EXISTS_IN `Department.ItemId` where `Department.IsActive = true`. Index on `Department`:
`{ IsActive: 1, ItemId: 1 }` (filter field first, then the target field; `ItemId` is normally indexed already, so
at least `{ IsActive: 1 }`). Add the indexes before enabling the rule on a large collection.

    db.Department.createIndex({ IsActive: 1, ItemId: 1 }, { background: true })
