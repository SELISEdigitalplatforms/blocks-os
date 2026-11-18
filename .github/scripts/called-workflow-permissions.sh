#!/usr/bin/env bash
# Prints, read-only, the permissions blocks of every reusable workflow our CI workflows call, at the pinned ref, so
# .github/called-workflow-permissions.json can be checked or updated by hand when a pin changes.
# Needs gh with read access to the called repository: GH_TOKEN=$(gh auth token) .github/scripts/called-workflow-permissions.sh
set -euo pipefail
cd "$(dirname "$0")/../.."
grep -ho 'uses: [^ ]*/\.github/workflows/[^ ]*@[0-9a-f]*' .github/workflows/*.yml | sed 's/^uses: //' | sort -u |
while read -r ref; do
  repo=$(cut -d/ -f1-2 <<<"$ref")
  path=$(cut -d/ -f3- <<<"${ref%@*}")
  sha=${ref##*@}
  echo "== $ref"
  gh api "repos/$repo/contents/$path?ref=$sha" --jq .content | base64 -d |
    awk '/^  [A-Za-z0-9_-]+:$/ { job=$1 } /^    permissions:/ { p=1; print "  job " job; next } p && /^      [a-z-]+:/ { print "   " $0; next } { p=0 }'
done
