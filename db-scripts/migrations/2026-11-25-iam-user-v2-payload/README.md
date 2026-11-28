# 6 · IAM User node: write the new `payload` from the old keys

The IAM User workflow node (`iamUser` v2) used to save one parameter per field (`organizationId`, `email`, `roles`,
`sendActivationMail`, ...). The new build saves only `payload`: IAM's own request as JSON template text, and it
**ignores the old keys**. A node that has no `payload` yet sends an empty request after the deploy, and every item
fails at IAM. This script writes each node's `payload` from its old keys, exactly as the new editor would.

**Nothing is removed.** The old keys stay and `payload` is added next to them. The old build ignores `payload`, the new
one ignores the old keys, so a migrated node runs the same on both, and rolling back the deploy needs no data change.

## When

1. **Before** the deploy that brings the payload-only IAM User node: dry run, then apply.
2. **Right after** that deploy: apply once more. It catches nodes someone edited in the old editor in between; nodes
   already saved by the new editor are left alone.

## What it changes

In the root database and **every tenant database** listed in `<ROOT_DB>.Tenants` (disabled tenants included):

| Collection | Nodes | Why |
|---|---|---|
| `Workflows` | `Nodes` | the draft in the editor |
| `WorkflowVersions` | `Snapshot.Nodes` | every version; the published one is what production runs |
| `WorkflowExecutions` | `WorkflowSnapshot.Nodes`, runs not `Completed` only | a waiting run, or a failed run resumed later, runs from its snapshot |

Only nodes with `Type: "iamUser"` and `Version: "v2"`, and in them only `Parameters.payload` and
`Parameters.payloadMigratedHash` (a 16-hex hash of the payload it wrote, which tells later runs apart from the new
editor's saves). Each write only lands if the node still holds what was read (compare-and-set).

Each tenant database is opened through the tenant's **own** `DbConnectionString`, so tenants on another server than
the main one are done too (on dev most tenants are on `10.10.64.12`, the root on `10.10.64.9`). You give only the
**main** server's connection string. The output prints one `connection <host>: <n> database(s)` line per server.

The full key mapping per operation is in the header of `iam-user-v2-payload.js`.

## Quick start on the VM

    cd 6-iam-user-v2-payload && chmod +x run.sh

    # 1. dry run: one line per IAM User node, writes nothing
    ./run.sh dev

    # 2. write
    ./run.sh dev apply        # asks for the connection string, then its host (e.g. 10.10.64.9) as a safety check

    # 3. check: the totals line must show  would-migrate 0, would-refresh 0, conflict 0  and  0 failed
    ./run.sh dev

Then the same for `stg` (asks you to type `stg` before writing) and `prod` (fill in `env/prod.env` first).

- The output is also saved to `output/<env>-<time>[-apply].txt`. Keep it.
- Exit code 0: no database failed and no write conflicted.

## Read the output before the deploy

Each line is JSON: `{db, collection, docId, workflowId, workflowName, nodeId, nodeName, operation, action, warnings?,
readers?}`. Parameter values are never printed.

| `action` | Meaning | To do |
|---|---|---|
| `would-migrate` / `migrated` | no `payload` yet: written | – |
| `would-refresh` / `refreshed` | edited in the old editor since the last run: rewritten | – |
| `up-to-date` | nothing to do | – |
| `edited` | saved by the new editor: left as it is | – |
| **`review`** | **Assign Roles** in "add" mode (the old default): **not written** | see below |
| `skipped` | not v2, no node id, or an unknown operation: fails on either build | look at the node |
| `conflict` | the node changed while the script ran | run again |

- **Assign Roles ("add" mode).** The old node *added* the selected roles to the user's roles; the new node always
  *replaces* them. Migrating such a node would remove every role not in its list, so it is left without `payload` and
  fails loudly at IAM after the deploy instead. Fix each one by hand in the new editor, or, once you have checked that
  replacing is fine for all of them, run with `ASSIGN_ROLES_ADD=replace`.
- **`warnings`**: a value the old node already could not use (e.g. `"yes"` as a switch). It is written the way the
  editor writes it, and IAM refuses it as before.
- **`readers`**: the nodes that read this node's output. The output shape changed too (Get Users now returns one item
  with the users in `data`; mutations return IAM's response). Check those nodes' expressions; the script cannot.

## Size and time

The search for IAM User nodes cannot use an index, so every document of the three collections is read (only the node
list is fetched, never a run's outputs). `WorkflowExecutions` is the biggest; `SKIP_EXECUTIONS=true` leaves it out
(only runs that were waiting at the deploy, or failed ones resumed later, would then still fail). Progress is printed
every 250 databases.

## If a database fails

A tenant server can time out now and then. The script tries each database twice. Whatever still fails is printed as
`FAILED: <tenant> ...`, followed by a ready-made line:

    ONLY_TENANTS=<id>,<id> ./run.sh dev apply

Running the whole command again works as well: nodes that are done are `up-to-date`. Stopping (Ctrl-C) at any point is
safe for the same reason.

## Backup and undo

Before a node is written, its old `payload` and hash (or that it had none) are saved in
`IamUserPayloadMigration_backup` **in that same database**, one entry per node (a re-run keeps the first saved value).

    ./run.sh dev undo            # dry run
    ./run.sh dev undo apply      # puts the old values back (removes payload where there was none)

Undo only touches a node whose `payload` is still the one this script wrote; a node saved since (for example in the
new editor) is left alone and reported as `changed-since`. **Do not undo after the deploy** unless you also roll the
deploy back: the new build needs `payload`. When everything looks good (say after a week), remove the backups:

    ./run.sh dev drop-backup         # dry run
    ./run.sh dev drop-backup apply

## Settings

Export before `./run.sh` (all optional):

| Setting | Default | Meaning |
|---|---|---|
| `ONLY_TENANTS` | all | comma-separated TenantIds: only these tenant databases (the root database is then left out unless listed) |
| `SKIP_TENANTS` | – | comma-separated TenantIds to leave out |
| `SKIP_EXECUTIONS` | – | `true`: leave `WorkflowExecutions` out |
| `ASSIGN_ROLES_ADD` | `skip` | `replace`: migrate Assign Roles nodes in "add" mode as replace |
| `VERBOSE` | – | `true`: a line for every database, also those with nothing to do |
| `ROOT_MONGO_URI` | prompt | the main connection string, if you prefer exporting it over the prompt |

The env files hold no secret: the connection string and the host are typed at the prompts. No connection string is
ever printed; per server only its host is shown.

## Tested

`dotnet test db-scripts/tests/DbScripts.Tests` (`IamUserV2PayloadTests`), on a throwaway MongoDB: the exact payload
text, all three collections, a completed run left alone, tenants reached through their own connection string, a
disabled tenant, the dry run writing nothing, re-runs (`up-to-date`, `refresh`, `edited`), Assign Roles `review` and
`ASSIGN_ROLES_ADD=replace`, undo (exact restore, a node edited since left alone), `drop-backup`, an unreachable tenant
reported with its `ONLY_TENANTS` line, and the write guards.

## Layout

    env/dev.env, env/stg.env, env/prod.env   non-secret settings (ROOT_DB, EXPECTED_DB)
    iam-user-v2-payload.js                   the script
    run.sh                                   runs it for one environment
    output/                                  run logs (created on the first run)
