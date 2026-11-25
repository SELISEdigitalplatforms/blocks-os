# Runbook: cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN)

Rollout of cross-schema access policy rules: Genesis 4.6.6 (new operators `EXISTS_IN` and `NOT_EXISTS_IN`), the Data
Gateway that saves them, and the console editor. Order of environments: dev, then stg, then prod. The steps run in order;
do not skip ahead.

The switch is `DataGateway:CrossSchemaAccessRules` with three values. It decides by **where the policy lives** (the
schema the rule set is on), not by what the rule looks into:

| Value | Saving rules and the editor |
|---|---|
| `Off` (default) | stopped everywhere |
| `TenantSchemas` | allowed on policies of **tenant schemas**. Such a rule may look into a tenant schema or a verified system entity (`User`, `Role`); this repo's gateway evaluates it. |
| `AllSchemas` | also allowed on policies of **system schemas** (Identity and Access > Data Access). Those may look into system entities only, and are evaluated by the platform services (blocks-iam, blocks-release, and this repo's services and sandbox) through Genesis `DataAccessResolver`. |

Exactly one name is read (any case); anything else, a list such as `TenantSchemas,AllSchemas` included, is `Off`.

It must be set on **both** the Api host and the Worker host of this repo (schema import runs in the Worker).

## 1. Before anything: audit the stored operators

Genesis 4.6.6 rejects an `Operator` it does not know. A stored rule with an unknown name (typo, retired operator, a number
instead of a name) would stop working at the upgrade. Run the read-only audit on **every environment (dev, stg, prod)
before any pod runs Genesis 4.6.6** (`EXISTS_IN` and `NOT_EXISTS_IN` are not among the 15 legacy names, so the audit also
reports them; before the upgrade none exist, so none show up).

The audit also scans **validation rules** (`DataValidations`: each rule's "only when" condition `When` and reference
filter `TargetFilter`, nested groups included). Those take only the 15 legacy operators, in 4.6.6 too: one with
`EXISTS_IN`, `NOT_EXISTS_IN` or any other operator makes every write to its schema fail on 4.6.6 and breaks loading the
schema on older Genesis. From 4.6.6 every validation save path (validation API, Identity and Access rules page single
and bulk, schema import) refuses them, so the audit is also worth re-running after the upgrade.

    read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI
    export ROOT_DB=<root database>
    mongosh --nodb --quiet --file db-scripts/audit/2026-11-24-unknown-policy-operators.js
    echo "exit $?"

Optional: `TENANT_IDS=a,b` limits it to those tenants; `DBS=db1,db2` audits exactly those databases. A tenant on another
cluster is reported as failed: run the script against that cluster too.

- **Expected:** no JSON lines, only the totals line (`... 0 unknown operators (0 in validation rules), 0 failed ...`),
  exit 0.
- **If not empty:** each JSON line names the database, policy id, policy name, schema and the bad operator (or a group
  nested past depth 10); a validation line has `"collection":"DataValidations"` with the validation id, schema id, field
  name, rule index and group (`When` or `TargetFilter`). Fix or delete that rule (in the editor, or by an update on
  `DataAccessPolicys` / `DataValidations`) and run the audit again until it is clean. Do not continue while it reports
  anything. A `failed` tenant must be audited from its own cluster.
- If `EXISTS_IN` lines appear, cross-schema rules were already saved somewhere; find out where before going on.

## 2. Owner checks still outstanding

- **Almora fingerprint before/after proof.** Run `ClsDumpGoldenTests` (an xUnit `[Fact]`) with
  `DATA_GATEWAY_GOLDEN_OUT` set, against the Almora dump in `db-scripts/almora/dg`, once before and once after the Genesis
  change. All 51 fingerprints must be identical. **Not run yet: the dump was not available.** The dump is a tenant export
  with customer data: `db-scripts/almora/` is git-ignored, so it is never in the repo and the owner must obtain it (or
  point `DATA_GATEWAY_GOLDEN_DUMP` at a local copy). The rollout must not pass step 4 in prod until this is done.

## 3. Genesis 4.6.6 (done)

Genesis 4.6.6 is on NuGet (released 2026-11-25 from blocks-genesis-net #217 and #219). The Genesis release workflow
picks the next version itself, so the feature shipped as 4.6.6, not the 4.7.0 named during development. This repo
(`server` and `sandbox/src`), blocks-iam and blocks-release pin 4.6.6.

## 4. Deploy this repo with the switch `Off`

Deploy with `DataGateway:CrossSchemaAccessRules=Off` (the default; leave it unset or set it explicitly) on the Api **and**
the Worker. Nothing changes for users: saving cross-schema rules and the editor stay off.

## 5. Every pod of this repo on the new build: set `TenantSchemas`

Wait until **every** pod (Api and Worker, all replicas) runs the new build, then set
`DataGateway:CrossSchemaAccessRules=TenantSchemas` on the Api and the Worker.

Why: an old pod does not know `EXISTS_IN`. On an old pod one such rule breaks the whole packed snapshot (all schemas of
the tenant), not just its own schema.

Expect this in **blocks-iam** while it still runs Genesis 4.6.4: `AccessGrantRepository.GetPolicyRoleSlugsAsync` reads
every policy of the tenant (`DataAccessPolicys`, tenant schemas included) on each role grant. Once one `EXISTS_IN` /
`NOT_EXISTS_IN` policy is saved, that read throws on every grant. The grant itself still succeeds (the check is warn-only
and the exception is caught), but the "role carries policy power" warning is no longer logged and a "policy read failed"
log appears for each grant, until blocks-iam runs Genesis 4.6.6 (step 6). Upgrade blocks-iam soon after this step to end it.

## 6. Every platform service on Genesis 4.6.6: set `AllSchemas`

`AllSchemas` allows cross-schema rules on **system-schema policies**, which the platform services evaluate through
Genesis `DataAccessResolver`; a service on an older Genesis can't read such a policy and its calls on that schema fail.
So before `AllSchemas`, all of these must run Genesis 4.6.6 everywhere:

- this repo's `server` (steps 4 and 5) **and** `sandbox/src`, which pins Genesis separately (`sandbox/src/Directory.Packages.props`);
- `blocks-iam` and `blocks-release`: both carry their own Genesis pin (branch `feat/genesis-4.6.6`). Their bump also
  brings the Genesis 4.6.x changes (iam was on 4.6.4, release on 4.6.3): review that delta before deploying.

After all of them are deployed everywhere, set `DataGateway:CrossSchemaAccessRules=AllSchemas` on the Api and the Worker.

## 7. Rollback

Set `DataGateway:CrossSchemaAccessRules=Off` on the Api and the Worker.

- Saving cross-schema rules and the editor stop.
- Rules already saved **keep being evaluated** (evaluation is not behind the switch), so they still work.
- To disable a saved rule, delete it in the editor (set the switch back to `TenantSchemas` or `AllSchemas` first if the
  editor is needed), or delete it from `DataAccessPolicys`.
- Do not roll a pod back to a build without Genesis 4.6.6 while saved cross-schema rules exist (see step 5).

## 8. What admins see, and the indexes to add

In the policy editor a rule can use the operator `EXISTS_IN` / `NOT_EXISTS_IN` (shown in the rule's plain-language summary): the record passes if a record of the
target schema exists (or not) where the target field equals this record's field, narrowed by an optional filter on the
target schema. The editor does not check indexes; that is up to whoever adds the rule.

A rule runs **one lookup per request per distinct lookup** (target collection, field and WHERE filter with the caller's
values), not one per record: two root fields or rule sets with the same lookup in one request share it. Each lookup may
collect at most 5,000 values (more and the rule never matches). Add indexes on the **target collection**: the WHERE
(filter) fields, then the target field, under the names they are stored by. Example: policy on `Employee`, "an employee
is visible only if its department is active": `Employee.DepartmentId` EXISTS_IN `Department.ItemId` where
`Department.IsActive = true`.

- The target field `ItemId` is stored as `_id`, so the index is `{ IsActive: 1, _id: 1 }` (`_id` is always indexed on
  its own, so at least `{ IsActive: 1 }`). Any other field is indexed under its own name.
- The collection is the target schema's `CollectionName`, not its schema name: see the schema's details in the Data
  Gateway, or `db.SchemaDefinitions.findOne({ SchemaName: "Department", IsDeleted: false }, { CollectionName: 1 })` in the
  tenant's database (a system entity too, e.g. `User` is stored in `Users`).

Add the indexes before enabling the rule on a large collection:

    db.getCollection("<CollectionName of Department>").createIndex({ IsActive: 1, _id: 1 })
