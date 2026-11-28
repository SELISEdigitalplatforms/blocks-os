# db-scripts

Database setup for each environment (dev, stg, prod): mongosh scripts, run by someone with database access. The
switch-over steps around them are in `docs/rollout.md`.

| Script | What it does |
|---|---|
| `seed-root.js` | Sets up the root database: `AllowedApis` entries, health-ping rows, managed services, and the secret document `blocks-secret-os-net-react` (merged inside the database from the five old secret documents). |
| `seed-tenant-permissions.js` | Inserts the missing permission rows into every tenant's `Permissions` (insert only). |
| `audit/2026-11-24-unknown-policy-operators.js` | Read-only audit: lists data access policy rules (`DataAccessPolicys`, nested groups and `Reference.Filter` included) whose `Operator` is not one of the 15 legacy names, and validation rules (`DataValidations`: each rule's `When` and `TargetFilter` groups) with an operator outside those 15 (EXISTS_IN / NOT_EXISTS_IN included, never valid there). Run on every environment before rollout; expected output: none. Same `ROOT_MONGO_URI` / `ROOT_DB` settings as above (optional `TENANT_IDS`, `DBS`). |

| `migrations/2026-11-25-iam-user-v2-payload/` | A ready-to-run package (`run.sh`, `env/`, its own `README.md`), in the format of the prod migration packages. Writes the IAM User node's (`iamUser` v2) new `payload` from its old flat keys in `Workflows`, `WorkflowVersions` and the not-completed `WorkflowExecutions` of the root and every tenant database (each through its own connection string, disabled tenants included). Adds `payload` and keeps the old keys, so a migrated node runs on the old and the new build. Run it on each environment **before** the deploy that brings the payload-only node, and once more right after it. Assign Roles nodes in "add" mode are reported for review and not migrated (the new node always replaces roles). Dry run by default, backup and undo per database; the header of the script lists the full key mapping and the re-run rules. |

Only the scripts are in git. **Seed files and exports never are.**

## 1. Export

From the root database of the environment, export the documents you need from these collections only:

- `IdentityConfigurations` (for the `AllowedApis` paths)
- `BlocksServicesHealthConfigurations` (health-ping rows)
- `BlocksManagedServices` (managed services)

Never export `KeyValueStores`, `Secrets` or `Tenants`: they hold secrets and connection strings. The secret document is
built inside the database by `seed-root.js`, never from a file.

## 2. Prepare the seed files

Put them in `db-scripts/seed/` (ignored by git), one set per environment, for example `db-scripts/seed/stg-root.json`
and `db-scripts/seed/stg-tenant-permissions.json`. The data may differ between dev, stg and prod.

**Root seed** (`seed-root.js`). Every key is optional; `{}` sets up only the secret document. The file is read as
MongoDB Extended JSON, so `{"$date": ...}` and `{"$oid": ...}` from an export keep their types. Fake example:

```json
{
  "allowedApis": ["api/os/Example/Get", "api/data/Example/Save"],
  "healthRows": [
    {
      "ServiceName": "blocks-os-net-react",
      "ItemId": "00000000-0000-4000-8000-000000000001",
      "Endpoint": "https://os.example.test/ping",
      "HealthCheckEnabled": true,
      "PingIntervalSeconds": 60
    }
  ],
  "healthChecksOff": [],
  "managedServices": [
    { "ServiceId": "SB-EXAMPLE0001", "Name": "example-service", "TenantId": "example-tenant", "ServiceType": "Api" }
  ]
}
```

| Key | What the script does |
|---|---|
| `allowedApis` | `$addToSet` into `AllowedApis` of the one `IdentityConfigurations` document; refused unless there is exactly one |
| `healthRows` | inserts each row unless a row with the same `ServiceName` exists; an existing row is never changed |
| `healthChecksOff` | sets `HealthCheckEnabled=false` on the rows of these `ServiceName`s. **A later step**: only after the old services have stopped: the old Api pods at `docs/rollout.md` step 7, the nine old workers at step 4 (see "Worker health rows"); leave it empty until then |
| `managedServices` | inserts each document unless one with the same `ServiceId` exists |

**Worker health rows (two worker hosts).** The Genesis health ping reads `BlocksServicesHealthConfigurations` by
service name, so the two new workers need a row each: `blocks-os-net-react-worker` and `blocks-os-net-react-lmt-worker`.
Each row needs its own heartbeat monitor: the id at the end of `Endpoint` (`.../api/health/ping/<id>`) names one monitor
in the console, so a copied endpoint would make the new worker keep the old worker's monitor green. First create two
heartbeat monitors in that environment's console (one per new service name, settings as `blocks-data-worker`'s), then
make each row from that environment's `blocks-data-worker` row (same intervals) with the new `ServiceName`, a new
`ItemId` if the row has one, and **its own monitor's ping URL** as `Endpoint`. Never copy a row from another environment.
- **dev and stg** already ran `seed-root.js` (2026-11-22). Run it again with a seed file that holds only `healthRows`
  with the two new rows (and, at the switch, `healthChecksOff` with the nine old worker names: `blocks-os-worker`,
  `blocks-data-worker`, `blocks-localization-worker`, `blocks-logic-worker`, `blocks-logic-scheduler-worker`,
  `blocks-logic-mailboxsync`, `blocks-monitor-worker`, `blocks-lmt-managedservice-worker` and
  `blocks-os-lmt-cold-archive-restore-worker`; list only those that have a row in that environment's
  `BlocksServicesHealthConfigurations`). The script is additive, so everything else reports `already
  there`; the secret document reports the hand-set `FrontendRuntime:BLOCKS_ALLOWED_SERVICES` as drift. Never rerun with
  `REPLACE_SECRET_DOCUMENT=true`.
- **prod** has not run it yet: its first seed file includes the two rows (and `healthChecksOff` is added at the switch).
- `healthChecksOff` goes in only after the old worker pods are down (rollout step 4); a row switched off while its pod
  still runs hides a real outage. A rollback switches them back on (`docs/rollout.md`).

The secret document needs no seed. It is merged from `blocks-secret-os`, `-data`, `-logic`, `-localization` and
`-monitor` (in `KeyValueStores`, else `Secrets`) with the rules at the top of `seed-root.js` (`RESOLUTIONS`,
`PER_AREA_READERS`; key names only). If it does not exist, it is inserted. If it exists, the run names every key that
drifted from a fresh merge and changes nothing; `REPLACE_SECRET_DOCUMENT=true` replaces it (keys left to a person are
kept). A key that differs between the old documents with no rule, or a differing `Salt` or `RootTenantId`, stops the
secret document (nothing written for it, exit 1): decide it in `RESOLUTIONS` and run again. No value is ever printed.

**Tenant permissions seed** (`seed-tenant-permissions.js`): a JSON array of permission rows, `Type` and
`PermissionSeverity` as names (`"Endpoint"`, `"Medium"`), dates as text. A row that exists in a tenant (same `_id`, or
same `Resource` and `OrganizationId`) is left as it is. Tenants on another cluster fail the run unless listed in
`SKIP_TENANTS`; `TENANT_IDS` limits the run to some tenants.

## 3. Dry run, then apply

Run from the repository root. The connection string comes from a prompt (or a secret file), never from a command line
or a file in the repository:

    read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI
    export ROOT_DB=<root database>
    mkdir -p db-scripts/output

    # dry run: prints what it would change, writes nothing
    SEED_FILE=db-scripts/seed/<env>-root.json mongosh --nodb --quiet --file db-scripts/seed-root.js

    # apply: needs EXPECTED_DB and EXPECTED_HOST matching the connection, else refused
    APPLY=true EXPECTED_DB=<root database> EXPECTED_HOST=<a host of ROOT_MONGO_URI> \
      SEED_FILE=db-scripts/seed/<env>-root.json \
      mongosh --nodb --quiet --file db-scripts/seed-root.js | tee db-scripts/output/<env>-seed-root.txt

    # the same for the tenants
    SEED_FILE=db-scripts/seed/<env>-tenant-permissions.json mongosh --nodb --quiet --file db-scripts/seed-tenant-permissions.js

Each item is one line (`would add`, `added`, `already there`, `refused`, ...), then a totals line. Exit 0 when nothing
was refused, 1 otherwise. Run again: everything is `already there`. Keep the apply output in `db-scripts/output/`
(ignored by git); it names every row and entry added or switched off, which is what you remove by hand to undo.

## Tests

`db-scripts/tests/DbScripts.Tests` runs both scripts with mongosh in a `mongo:8` Docker container, with fake seed files
(`Fixtures/`):

    dotnet test db-scripts/tests/DbScripts.Tests
