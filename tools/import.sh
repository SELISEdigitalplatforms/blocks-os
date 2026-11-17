#!/usr/bin/env bash
# Copy the tracked files of `dev` from the five source clones into import/<repo>/ and record the commit in docs/import.md.
# Usage: tools/import.sh <dir-holding-the-five-clones>
# Refuses to run unless every clone is on `dev`, clean, and at the cut-off commit below.
set -euo pipefail

declare -A CUTOFF=(
  [blocks-os]=2405f4c1937b66d4a1f96fb0b535409179fe7210
  [blocks-data]=cc09fab2764ff1cd733397b109c3ae7d4f1dc6f6
  [blocks-logic]=cc53d9383b0b22305a28b43682108d302b7cdde2
  [blocks-localization]=4e776e76315901fd3b03511d31324fb755fcf1ff
  [blocks-monitor]=a01fd4f6352cdc36d8a2c82563cbcbd522d03714
)
REPOS=(blocks-os blocks-data blocks-logic blocks-localization blocks-monitor)

# NOTE: imported .gitignore files still ignore a few tracked files (launchSettings.json, .vscode, *.user);
# after running, use `git add -f import/` so they are committed as in the source.
# Generated or local-only paths that are never imported (even if a clone tracks them).
EXCLUDE_RE='(^|/)(\.git|node_modules|bin|obj|test-results|TestResults|\.superpowers|\.worktrees)/|\.csproj\.lscache$'
# Secret-like files: skipped and reported, never copied. Committed *.example templates are fine.
SECRET_RE='(^|/)\.env(\.[^/]*)?$|\.(pfx|p12|pem|key|jks|snk)$|(^|/)appsettings\.[^/]*\.local\.json$|(^|/)id_rsa[^/]*$'
EXAMPLE_RE='\.example$'

src_dir=${1:?usage: tools/import.sh <dir-holding-the-five-clones>}
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
today=$(date +%F)

# 1. Check all clones first, so nothing is copied from a bad state.
for r in "${REPOS[@]}"; do
  c="$src_dir/$r"
  [[ -d "$c/.git" ]] || { echo "error: $c is not a git clone" >&2; exit 1; }
  branch=$(git -C "$c" rev-parse --abbrev-ref HEAD)
  [[ "$branch" == dev ]] || { echo "error: $r is on '$branch', expected dev" >&2; exit 1; }
  [[ -z "$(git -C "$c" status --porcelain --untracked-files=no)" ]] || { echo "error: $r has local changes" >&2; exit 1; }
  sha=$(git -C "$c" rev-parse HEAD)
  [[ "$sha" == "${CUTOFF[$r]}" ]] || { echo "error: $r is at $sha, expected cut-off ${CUTOFF[$r]}" >&2; exit 1; }
  [[ ! -e "$root/import/$r" ]] || { echo "error: import/$r already exists" >&2; exit 1; }
done

# 2. Copy and record.
mkdir -p "$root/docs"
if [[ ! -f "$root/docs/import.md" ]]; then
  printf '# Import record\n\nThe five source repos were copied (tracked files of `dev`) into `import/<repo>/` by `tools/import.sh`.\nLater hotfixes are hand-ported and logged in `docs/hotfix-log.md`.\n\n| repo | sha | date | who |\n|---|---|---|---|\n' > "$root/docs/import.md"
fi
who=$(git -C "$root" config user.email || echo unknown)

for r in "${REPOS[@]}"; do
  c="$src_dir/$r"
  list=$(mktemp)
  git -C "$c" ls-files | grep -vE "$EXCLUDE_RE" > "$list.all" || true
  grep -vE "$SECRET_RE" "$list.all" > "$list" || true
  skipped=$(grep -E "$SECRET_RE" "$list.all" | grep -vE "$EXAMPLE_RE" || true)
  # keep committed *.example templates that the secret filter matched
  grep -E "$SECRET_RE" "$list.all" | grep -E "$EXAMPLE_RE" >> "$list" || true
  if [[ -n "$skipped" ]]; then
    echo "skipped secret-like files in $r:"
    echo "$skipped" | sed 's/^/  /'
  fi
  mkdir -p "$root/import/$r"
  rsync -a --files-from="$list" "$c/" "$root/import/$r/"
  rm -f "$list" "$list.all"
  echo "| $r | ${CUTOFF[$r]} | $today | $who |" >> "$root/docs/import.md"
  echo "imported $r at ${CUTOFF[$r]}"
done
