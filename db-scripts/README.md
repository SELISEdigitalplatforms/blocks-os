# db-scripts

Database setup for each environment (dev, stg, prod): mongosh scripts run by someone with database access. The full
switch-over steps are in `docs/rollout.md`.

| Script | What it does |
|---|---|
| `preflight.js` | Read-only. Lists everything the environment is missing; prints `preflight clean` (exit 0) when nothing is. |
| `allowlist-twins.js` | Adds the `api/<area>/` twin of every old path to `IdentityConfigurations.AllowedApis` (old entries stay). |
| `health-ping-rows.js` | Adds the `blocks-os-net-react` health-ping row. `DISABLE_OLD_SERVICES=true` switches the old rows off (rollout step 7), `ENABLE_OLD_SERVICES=true` back on. |
| `localization-permissions.js` | Inserts the missing `blocks-localization::*` permission rows into every tenant (insert only). |
| `reverse.js` | The exact undo of an apply run, from the `CHANGE` lines it printed (`CHANGES_FILE=<file>`). |
| `lib.js` | Shared code of the scripts. |
| `localization-permissions.seed.json` | The 30 permission rows `localization-permissions.js` inserts and `preflight.js` checks. |

## Order

`preflight.js` → `allowlist-twins.js` → `health-ping-rows.js` → `localization-permissions.js`, then `preflight.js`
again (it must print `preflight clean`).

## How to run

Run from the repository root. The connection string comes from an environment variable only (a prompt or a secret
file), never from a command line, an argument or a file in the repository:

    read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI
    export ROOT_DB=<root database> SNAPSHOT_DIR=server/tests/Api.Tests/Parity/snapshot
    mkdir -p db-scripts/output
    mongosh --nodb --quiet --file db-scripts/preflight.js

- **Dry run first**, and read it. Every script is a dry run by default.
- **Apply** needs `APPLY=true`, `EXPECTED_DB=<root database>` and `EXPECTED_HOST=<a host of ROOT_MONGO_URI>`; a value
  that does not match is refused.
- **Keep the output** of each apply run: `reverse.js` reads its `CHANGE` lines to undo exactly that run. Write it to
  `db-scripts/output/` (ignored by git), for example:

      APPLY=true EXPECTED_DB=<root database> EXPECTED_HOST=<host> \
        mongosh --nodb --quiet --file db-scripts/allowlist-twins.js | tee db-scripts/output/<env>-allowlist-twins.txt

## Tests

`db-scripts/tests/DbScripts.Tests` runs each script with mongosh in a `mongo:8` Docker container:

    dotnet test db-scripts/tests/DbScripts.Tests
