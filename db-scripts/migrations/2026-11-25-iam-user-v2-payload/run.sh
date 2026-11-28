#!/usr/bin/env bash
# Runs iam-user-v2-payload.js for one environment.
#
#   ./run.sh <dev|stg|prod>                      dry run (writes nothing)
#   ./run.sh <dev|stg|prod> apply                write (asks for the database host; stg/prod ask you to type the name)
#   ./run.sh <dev|stg|prod> undo [apply]         put the old payloads back (dry run unless "apply" follows)
#   ./run.sh <dev|stg|prod> drop-backup [apply]  drop the IamUserPayloadMigration_backup copies (dry run unless "apply")
#
# Settings come from env/<env>.env (no secrets). The MAIN server's connection string (the one holding the root
# database) is read from ROOT_MONGO_URI if already exported, else from a hidden prompt; it is never written anywhere.
# Tenant databases are reached through their own connection strings in <ROOT_DB>.Tenants.
# Uses a local mongosh 2.x, else Docker (mongo:7). Output is also saved to output/<env>-<UTC stamp>[-mode].txt.
set -euo pipefail
cd "$(dirname "$0")"
SCRIPT=iam-user-v2-payload.js

usage() { sed -n '2,8p' "$(basename "$0")" | sed 's/^# \{0,1\}//'; exit 2; }
[ $# -ge 1 ] || usage
ENV_NAME=$1; shift
case "$ENV_NAME" in dev|stg|prod) ;; *) usage ;; esac

APPLY=; REVERSE=; DROP_BACKUP=; TAG=
case "${1:-}" in
  "") ;;
  apply) APPLY=true ;;
  undo) REVERSE=true; TAG=-undo; [ "${2:-}" = apply ] && APPLY=true ;;
  drop-backup) DROP_BACKUP=true; TAG=-drop-backup; [ "${2:-}" = apply ] && APPLY=true ;;
  *) usage ;;
esac

ENV_FILE=env/$ENV_NAME.env
[ -f "$ENV_FILE" ] || { echo "missing $ENV_FILE"; exit 1; }
grep -v '^#' "$ENV_FILE" | grep -q '<' && { echo "$ENV_FILE still has <placeholders>; fill them in first"; exit 1; }
set -a; . "./$ENV_FILE"; set +a

if [ -z "${ROOT_MONGO_URI:-}" ]; then read -rs -p "Main server connection string for $ENV_NAME (ROOT_MONGO_URI): " ROOT_MONGO_URI; echo; fi
export ROOT_MONGO_URI REVERSE DROP_BACKUP

if [ "$APPLY" = true ]; then
  read -r -p "Database host of that connection (EXPECTED_HOST): " EXPECTED_HOST
  if [ "$ENV_NAME" != dev ]; then
    read -r -p "This WRITES to $ENV_NAME. Type '$ENV_NAME' to go on: " CONFIRM
    [ "$CONFIRM" = "$ENV_NAME" ] || { echo "stopped"; exit 1; }
  fi
  export APPLY EXPECTED_HOST
fi

mkdir -p output
OUT=output/$ENV_NAME-$(date -u +%Y%m%dT%H%M%SZ)$TAG${APPLY:+-apply}.txt
echo "== $ENV_NAME / $SCRIPT / ${APPLY:+APPLY}${APPLY:-dry run}${TAG:+ /${TAG#-}} -> $OUT"

VARS=(ROOT_MONGO_URI ROOT_DB EXPECTED_DB EXPECTED_HOST APPLY REVERSE DROP_BACKUP ONLY_TENANTS SKIP_TENANTS SKIP_EXECUTIONS ASSIGN_ROLES_ADD VERBOSE)
set +e
if command -v mongosh >/dev/null 2>&1; then
  mongosh --nodb --quiet --file "$SCRIPT" | tee "$OUT"
else
  ARGS=(); for v in "${VARS[@]}"; do [ -n "${!v:-}" ] && ARGS+=(-e "$v"); done; export "${VARS[@]}" 2>/dev/null
  docker run --rm --network host -v "$PWD":/s:ro "${ARGS[@]}" mongo:7 mongosh --nodb --quiet --file "/s/$SCRIPT" | tee "$OUT"
fi
RC=${PIPESTATUS[0]}
exit "$RC"
