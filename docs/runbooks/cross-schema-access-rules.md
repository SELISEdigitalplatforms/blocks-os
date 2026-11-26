# Runbook: cross-schema access rules (EXISTS_IN / NOT_EXISTS_IN)

Rollout of cross-schema access policy rules: Genesis 4.6.6 (new operators `EXISTS_IN` and `NOT_EXISTS_IN`), the Data
Gateway that saves them, and the console editor. Order of environments: dev, then stg, then prod. The steps run in order;
do not skip ahead.

There is no switch: every tenant can use these rules as soon as this build runs, on two kinds of policy:

| Policy on | May look into | Evaluated by |
|---|---|---|
| a **tenant schema** (Data Gateway) | a tenant schema or a verified system entity (`User`, `Role`) | this repo's gateway |
| a **system schema** (Identity and Access > Data Access) | system entities only | the platform services (blocks-iam, blocks-release, and this repo's services and sandbox) through Genesis `DataAccessResolver` |

Earlier builds read a setting `DataGateway:CrossSchemaAccessRules` (`Off` / `TenantSchemas` / `AllSchemas`). It was
removed on 2026-11-25; if an environment still sets it, it is ignored and can be deleted.

Because rules can be saved the moment this build serves the editor, everything that reads them must be ready **before**
it is deployed: steps 1 to 4 below, then step 5.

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
  point `DATA_GATEWAY_GOLDEN_DUMP` at a local copy). This build must not be deployed to prod until this is done.

## 3. Genesis 4.6.6 (done)

Genesis 4.6.6 is on NuGet (released 2026-11-25 from blocks-genesis-net #217 and #219). The Genesis release workflow
picks the next version itself, so the feature shipped as 4.6.6, not the 4.7.0 named during development. This repo
(`server` and `sandbox/src`), blocks-iam and blocks-release pin 4.6.6. This repo has since moved to 4.6.7 (2026-11-26:
"Not empty" from evaluation version 3, blocks-genesis-net #221); 4.6.6 stays the minimum for cross-schema rules.

## 4. Every platform service on Genesis 4.6.6 first

A policy on a system schema with a cross-schema rule is evaluated by the platform services through Genesis
`DataAccessResolver`; a service on an older Genesis can't read such a policy, and its calls on that schema fail. These rules
can be saved as soon as step 5 is deployed, so **before** step 5 (or in the same release, deployed first), all of these
must run Genesis 4.6.6 in that environment:

- `blocks-iam` and `blocks-release`: both carry their own Genesis pin (branch `feat/genesis-4.6.6`, PRs
  SELISEdigitalplatforms/blocks-iam#696 and SELISEdigitalplatforms/blocks-release#277). Their bump also brings the
  Genesis 4.6.x changes (iam was on 4.6.4, release on 4.6.3): review that delta before deploying.
- this repo's `sandbox/src`, which pins Genesis separately (`sandbox/src/Directory.Packages.props`), ships with step 5.

blocks-iam on an older Genesis is affected by tenant-schema rules too: `AccessGrantRepository.GetPolicyRoleSlugsAsync`
reads every policy of the tenant (`DataAccessPolicys`, tenant schemas included) on each role grant. Once one `EXISTS_IN` /
`NOT_EXISTS_IN` policy is saved, that read throws on every grant. The grant itself still succeeds (the check is warn-only
and the exception is caught), but the "role carries policy power" warning is no longer logged and a "policy read failed"
log appears for each grant.

## 5. Deploy this repo

Deploy the Api **and** the Worker (schema import runs in the Worker). Nothing needs to be configured.

Finish the rollout quickly, and don't let an admin save the first cross-schema rule while it is in progress: an old pod
does not know `EXISTS_IN`, and on an old pod one such rule breaks the whole packed snapshot (all schemas of the tenant),
not just its own schema. Once every pod (all replicas) runs the new build, this no longer applies.

## 6. Rollback

There is no switch to turn the rules off.

- Rules already saved keep being evaluated.
- To disable a saved rule, delete it in the editor, or delete it from `DataAccessPolicys`.
- Do not roll a pod back to a build without Genesis 4.6.6 while saved cross-schema rules exist (see step 5): delete them
  first, then roll back.

## 7. What admins see, and the indexes to add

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
