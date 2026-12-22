#!/usr/bin/env bash
# Bards on Kettle in one command (Linux and macOS; on Windows use try-bards.ps1): finds the Bards Unity project (only
# read, never changed) and hands it to `kettle try` with Bards' name and port, which converts it, builds the game for
# this machine, then plays it or opens it in the Studio editor.
#   ./try-bards.sh [<bards folder>] [--out <folder>] [--play | --studio | --build-only | --share | --join <link>] [--reuse]
# The converted project and the built game go in ~/.local/share/Kettle/bards (or --out), never in Bards or in this
# repository. See TryBards.md. Kettle's engine: KETTLE_ENGINE (its engine folder, holding Kettle.slnx), else the
# engine repository beside this one.
set -euo pipefail
here="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
fail() { printf 'error: %s\n' "$1" >&2; exit 1; }
engine=""
for c in "${KETTLE_ENGINE:-}" "$here/../engine/engine" "$here/../.."; do
  if [ -n "$c" ] && [ -f "$c/Kettle.slnx" ]; then engine="$(cd "$c" && pwd)"; break; fi
done
[ -n "$engine" ] || fail "couldn't find Kettle's engine (KETTLE_ENGINE, or $here/../engine/engine).
  Clone https://github.com/Kettle-Games/engine beside this folder, or set KETTLE_ENGINE to its engine folder."

command -v dotnet >/dev/null 2>&1 || fail "the .NET 10 SDK isn't installed (there's no 'dotnet' command).
  Install it from https://dotnet.microsoft.com/download/dotnet/10.0, then run this again."
dotnet --list-sdks 2>/dev/null | grep -Eq '^(1[0-9]|[2-9][0-9])\.' || fail "Kettle needs the .NET 10 SDK; this machine has: $(dotnet --list-sdks 2>/dev/null | tr '\n' ';' || true)
  Install it from https://dotnet.microsoft.com/download/dotnet/10.0, then run this again."
# sharing or joining a session opens the Studio editor only: no game is built, so no clang is needed
together=no
for a in "$@"; do case "$a" in --share|--join) together=yes ;; esac; done
if [ "$(uname)" = Linux ] && [ "$together" = no ]; then
  command -v clang >/dev/null 2>&1 || fail "building the game needs clang and zlib's headers (the game is compiled ahead of time).
  On Ubuntu or Debian: sudo apt-get install clang zlib1g-dev"
fi

# Bards: a folder given first, else KETTLE_BARDS, else a bards folder beside this repository
bards=""
if [ $# -gt 0 ] && [ "${1#-}" = "$1" ]; then bards="$1"; shift; fi
if [ -z "$bards" ]; then
  for c in "${KETTLE_BARDS:-}" "$here/../bards"; do
    if [ -n "$c" ] && [ -d "$c/Assets" ] && [ -d "$c/ProjectSettings" ]; then bards="$c"; break; fi
  done
  [ -n "$bards" ] || fail "couldn't find Bards. Looked in: ${KETTLE_BARDS:-(KETTLE_BARDS unset)}, $here/../bards
  Give its folder: ./try-bards.sh <folder>   (or set KETTLE_BARDS)"
fi

# Bards' port is this folder (port.json, its replacements)
port="$here"

echo "compiling the Kettle editor (a minute or two the first time)..."
KETTLE_TRY_COMMAND="$here/try-bards.sh" KETTLE_JOIN_COMMAND="$here/try-bards.sh" \
  exec dotnet run --project "$engine/hosts/Editor" -c Release -- try "$bards" --name Bards --port "$port" "$@"
