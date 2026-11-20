# db-scripts

Database setup for each environment (dev, stg, prod): mongosh scripts, run by someone with database access. The
switch-over steps around them are in `docs/rollout.md`.

| Script | What it does |
|---|---|
| `seed-root.js` | Sets up the root database: `AllowedApis` entries, health-ping rows, managed services, and the secret document `blocks-secret-os-net-react` (merged inside the database from the five old secret documents). |
| `seed-tenant-permissions.js` | Inserts the missing permission rows into every tenant's `Permissions` (insert only). |
| `retire-hosts.js`, `repoint-monitor-urls.js` | Point the stored configuration at the os host instead of the retired logic, localization, data and monitor hosts. See [host-retirement.md](host-retirement.md). |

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
| `healthChecksOff` | sets `HealthCheckEnabled=false` on the rows of these `ServiceName`s. **A later step**: only after the old services have stopped (`docs/rollout.md` step 7); leave it empty until then |
| `managedServices` | inserts each document unless one with the same `ServiceId` exists |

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
