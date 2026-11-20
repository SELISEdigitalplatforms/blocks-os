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

## Run

The connection string comes from a prompt, never from a command line or a file:

    read -rs -p "ROOT_MONGO_URI: " ROOT_MONGO_URI && export ROOT_MONGO_URI
    export ROOT_DB=BlocksRootDb
    # one old=new pair per retired host; stg/prod use their own host names
    export HOST_MAP="dev-logic.blocksdevelopers.com=dev-os.blocksdevelopers.com,dev-localization.blocksdevelopers.com=dev-os.blocksdevelopers.com,dev-data.blocksdevelopers.com=dev-os.blocksdevelopers.com,dev-monitor.blocksdevelopers.com=dev-os.blocksdevelopers.com"

    # 1. dry run: prints what it would change, writes nothing
    mongosh --nodb --quiet --file retire-hosts.js
    mongosh --nodb --quiet --file repoint-monitor-urls.js

    # 2. apply: needs EXPECTED_DB and EXPECTED_HOST matching the connection, else refused
    APPLY=true EXPECTED_DB=BlocksRootDb EXPECTED_HOST=<a host of ROOT_MONGO_URI> \
      mongosh --nodb --quiet --file retire-hosts.js | tee retire-hosts-<env>.txt
    APPLY=true EXPECTED_DB=BlocksRootDb EXPECTED_HOST=<a host of ROOT_MONGO_URI> \
      mongosh --nodb --quiet --file repoint-monitor-urls.js | tee repoint-monitor-<env>.txt

    # 3. restart or redeploy the apps whose documents changed (they read their configuration at start-up)

With Docker instead of a local mongosh, from the folder holding the scripts:

    docker run --rm -it --network host -v "$PWD":/s:ro -e ROOT_MONGO_URI -e ROOT_DB -e HOST_MAP \
      -e APPLY -e EXPECTED_DB -e EXPECTED_HOST mongo:7 mongosh --nodb --quiet --file /s/retire-hosts.js

Other settings: `SECRET_KEYS` (comma separated, replaces the six default documents), `SKIP_HOST_CHECK=true`
(retire-hosts.js; skip the os-host check, not recommended), `RETIRED_CHECKS=repoint` (repoint-monitor-urls.js; repoint
the retired-host uptime checks instead of switching them off).

## Output

One line per field: `would change`, `changed`, `would add`, `added`, `would switch off`, `switched off`, `already ok`,
`skipped (monitor script)`, `needs review (left as it is)`, `review by hand`, `refused (...)`, then a `totals:` line.
Exit 0 when nothing was refused, 1 otherwise. A field is changed only while it still holds the value that was read.

## Undo

Every apply copies the documents it touches, whole, to a backup collection in `ROOT_DB` before writing, and prints its
name (`backup: HostRetirement_backup_<UTC stamp>` or `MonitorRepoint_backup_<UTC stamp>`). To put them back:

    RESTORE_FROM=HostRetirement_backup_<stamp> mongosh --nodb --quiet --file retire-hosts.js            # dry run
    APPLY=true EXPECTED_DB=BlocksRootDb EXPECTED_HOST=<host> RESTORE_FROM=HostRetirement_backup_<stamp> \
      mongosh --nodb --quiet --file retire-hosts.js

(`repoint-monitor-urls.js` the same with its `MonitorRepoint_backup_<stamp>`.) Restart the apps again afterwards.
