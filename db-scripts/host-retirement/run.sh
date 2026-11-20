#!/usr/bin/env bash
# Runs one of the host-retirement scripts for one environment.
#
#   ./run.sh <dev|stg|prod> <retire|monitor>                    dry run (writes nothing)
#   ./run.sh <dev|stg|prod> <retire|monitor> apply              write (asks for the database host; stg/prod ask you to
#                                                               type the environment name)
#   ./run.sh <dev|stg|prod> <retire|monitor> restore <backup>   dry run of a restore; add "apply" after <backup> to write
#
# Settings come from env/<env>.env (no secrets). The connection string is read from ROOT_MONGO_URI if already exported,
# else from a hidden prompt; it is never written anywhere. Uses a local mongosh 2.x, else Docker (mongo:7).
# Output is also saved to output/<env>-<script>-<UTC stamp>.txt (keep it: it names every changed field and the backup).
set -euo pipefail
cd "$(dirname "$0")"

usage() { sed -n '2,9p' "$0" | sed 's/^# \{0,1\}//'; exit 2; }
[ $# -ge 2 ] || usage
ENV_NAME=$1; WHICH=$2; shift 2
case "$ENV_NAME" in dev|stg|prod) ;; *) usage ;; esac
case "$WHICH" in retire) SCRIPT=retire-hosts.js ;; monitor) SCRIPT=repoint-monitor-urls.js ;; *) usage ;; esac

APPLY=; RESTORE_FROM=
if [ "${1:-}" = restore ]; then RESTORE_FROM=${2:?restore needs a backup collection name}; [ "${3:-}" = apply ] && APPLY=true
elif [ "${1:-}" = apply ]; then APPLY=true
elif [ -n "${1:-}" ]; then usage; fi

ENV_FILE=env/$ENV_NAME.env
[ -f "$ENV_FILE" ] || { echo "missing $ENV_FILE"; exit 1; }
grep -q '<' "$ENV_FILE" && { echo "$ENV_FILE still has <placeholders>; fill them in first"; exit 1; }
set -a; . "./$ENV_FILE"; set +a

if [ -z "${ROOT_MONGO_URI:-}" ]; then read -rs -p "ROOT_MONGO_URI for $ENV_NAME: " ROOT_MONGO_URI; echo; fi
export ROOT_MONGO_URI RESTORE_FROM

if [ "$APPLY" = true ]; then
  read -r -p "Database host of that connection (EXPECTED_HOST): " EXPECTED_HOST
  if [ "$ENV_NAME" != dev ]; then
    read -r -p "This WRITES to $ENV_NAME. Type '$ENV_NAME' to go on: " CONFIRM
    [ "$CONFIRM" = "$ENV_NAME" ] || { echo "stopped"; exit 1; }
  fi
  export APPLY EXPECTED_HOST
fi

mkdir -p output
OUT=output/$ENV_NAME-${SCRIPT%.js}-$(date -u +%Y%m%dT%H%M%SZ)${APPLY:+-apply}.txt
MODE="dry run"; [ "$APPLY" = true ] && MODE=APPLY
echo "== $ENV_NAME / $SCRIPT / $MODE${RESTORE_FROM:+ / restore $RESTORE_FROM} -> $OUT"

VARS=(ROOT_MONGO_URI ROOT_DB EXPECTED_DB HOST_MAP APPLY EXPECTED_HOST RESTORE_FROM SECRET_KEYS SKIP_HOST_CHECK RETIRED_CHECKS)
set +e
if command -v mongosh >/dev/null 2>&1; then
  mongosh --nodb --quiet --file "$SCRIPT" | tee "$OUT"
else
  ARGS=(); for v in "${VARS[@]}"; do [ -n "${!v:-}" ] && ARGS+=(-e "$v"); done; export "${VARS[@]}" 2>/dev/null
  docker run --rm --network host -v "$PWD":/s:ro "${ARGS[@]}" mongo:7 mongosh --nodb --quiet --file "/s/$SCRIPT" | tee "$OUT"
fi
RC=${PIPESTATUS[0]}
exit "$RC"
