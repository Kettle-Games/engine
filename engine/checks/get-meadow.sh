#!/usr/bin/env bash
# Meadow, the engine's test game (Kettle-Games/engine-meadow), beside the engine's repository at the commit
# engine/checks/meadow.ref names: what CI runs before the checks. Locally, clone it beside the engine
# (C:\Projects\engine-meadow, as Get Kettle.cmd does) or set KETTLE_MEADOW. On CI it also sets MEADOW for the build steps.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
repo="$(cd "$here/../.." && pwd)"
native() { if command -v cygpath >/dev/null 2>&1; then cygpath -w "$1"; else printf '%s' "$1"; fi; }
dir="$(cd "$repo/.." && pwd)/engine-meadow"
ref="$(tr -d ' \r\n' < "$here/meadow.ref")"
if [ ! -d "$dir/.git" ]; then
  git init -q "$dir"
  git -C "$dir" remote add origin https://github.com/Kettle-Games/engine-meadow.git
fi
for i in 1 2 3 4; do
  if git -C "$dir" fetch -q --depth 1 origin "$ref"; then break; fi
  [ "$i" = 4 ] && { echo "couldn't fetch Meadow at $ref" >&2; exit 1; }
  sleep $((i * 5))
done
git -C "$dir" checkout -q --detach FETCH_HEAD
echo "Meadow at $ref in $dir"
if [ -n "${GITHUB_ENV:-}" ]; then echo "MEADOW=$(native "$dir")" >> "$GITHUB_ENV"; fi
