# Retiring the old hosts (logic, localization, data, monitor)

blocks-os-net-react serves what the old logic, localization, data and monitor services served, from the os host. Two
mongosh scripts point the stored configuration at the os host. Run them per environment (dev, stg, prod), first as a dry
run, then with `APPLY=true`. Both are safe to run again: a second run finds nothing to change.

| Script | What it changes |
|---|---|
| `retire-hosts.js` | Old host → os host in `KeyValueStores` (`Value`) and the legacy `Secrets` (`KeyPairs`) of the six app documents (`blocks-secret-{os-net-react,release,utilities,agents,studio,iam}`), and `LmtArchiveRestoreConfigurations.NotificationConfig.NotificationUrl`. **Adds** the os-host form of every old-host URI to `*RedirectUris` in `OidcClientRegistrations` and `IdentityProviders` (the old URIs stay until the cleanup). Reports `OIDCClientCredentials.RedirectUri` for a person to decide. Leaves heartbeat/alert URLs to the next script. |
| `repoint-monitor-urls.js` | `MonitorConfigurations.Url`, `BlocksServicesHealthConfigurations.Endpoint`, and `PingUrl` / `AlertServiceUrl` / `…/health/ping…` values in the same six documents. Switches a URL only to a form that answers on the os host (`/health/ping/<id>` becomes `/api/health/ping/<id>` when only that answers). Uptime checks of a retired host itself (`/` or `/ping` on an old host) are switched off (`IsActive=false`). |

Only the host inside a URL changes; paths and query strings stay. Values are never printed (monitor URLs are printed
with ids shortened).

## Before you start

- The os host of the environment is deployed and answers `GET https://<os host>/ping` (the scripts check this).
- You are on the VPN and have `mongosh` 2.x (or Docker with `mongo:7`).

## Layout

    host-retirement/
      env/dev.env, env/stg.env, env/prod.env   non-secret settings per environment (ROOT_DB, EXPECTED_DB, HOST_MAP)
      run.sh                                   runs a script for one environment
      retire-hosts.js, repoint-monitor-urls.js
      output/                                  run logs (not in git)

The env files never hold a secret: the connection string and the database host are typed at run.sh's prompts.
`stg.env` and `prod.env` hold `<placeholders>` until their host names are filled in; run.sh refuses while one is left.

## Run

    ./run.sh dev retire                 # 1. dry run: prints what it would change, writes nothing
    ./run.sh dev monitor
    ./run.sh dev retire apply           # 2. apply: asks for the database host (EXPECTED_HOST)
    ./run.sh dev monitor apply          #    on stg/prod it also asks you to type the environment name
    # 3. restart or redeploy the apps whose documents changed (they read their configuration at start-up)

run.sh asks for the connection string (hidden) unless `ROOT_MONGO_URI` is already exported, uses a local `mongosh` 2.x
or else Docker (`mongo:7`), and saves the output to `output/<env>-<script>-<stamp>.txt`. Keep that file: it names every
changed field and the backup collection.

Optional settings, exported before run.sh: `SECRET_KEYS` (comma separated, replaces the six default documents),
`SKIP_HOST_CHECK=true` (retire; skip the os-host check, not recommended), `RETIRED_CHECKS=repoint` (monitor; repoint
the retired-host uptime checks instead of switching them off).

Without run.sh: export `ROOT_MONGO_URI`, the env file's settings, and for a write `APPLY=true` and `EXPECTED_HOST`, then
`mongosh --nodb --quiet --file retire-hosts.js`.

## Output

One line per field: `would change`, `changed`, `would add`, `added`, `would switch off`, `switched off`, `already ok`,
`skipped (monitor script)`, `needs review (left as it is)`, `review by hand`, `refused (...)`, then a `totals:` line.
Exit 0 when nothing was refused, 1 otherwise. A field is changed only while it still holds the value that was read.

## Undo

Every apply copies the documents it touches, whole, to a backup collection in `ROOT_DB` before writing, and prints its
name (`backup: HostRetirement_backup_<UTC stamp>` or `MonitorRepoint_backup_<UTC stamp>`). To put them back:

    ./run.sh dev retire restore HostRetirement_backup_<stamp>          # dry run
    ./run.sh dev retire restore HostRetirement_backup_<stamp> apply
    ./run.sh dev monitor restore MonitorRepoint_backup_<stamp> apply

Restart the apps again afterwards.
