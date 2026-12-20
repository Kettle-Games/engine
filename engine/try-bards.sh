#!/usr/bin/env bash
# Bards on Kettle in one command (Linux and macOS; on Windows use try-bards.ps1): converts the Bards Unity project
# (only read, never changed), builds the game for this machine, then plays it or opens it in the Studio editor.
#   ./engine/try-bards.sh [<bards folder>] [--out <folder>] [--play | --studio | --build-only | --share | --join <link>] [--reuse]
# The converted project and the built game go in ~/.local/share/Kettle/bards (or --out), never in Bards or in this
# repository. See engine/docs/TryBards.md.
set -euo pipefail
engine="$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)"
fail() { printf 'error: %s\n' "$1" >&2; exit 1; }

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

echo "compiling the Kettle editor (a minute or two the first time)..."
KETTLE_BARDS_COMMAND=./engine/try-bards.sh exec dotnet run --project "$engine/hosts/Editor" -c Release -- bards "$@"
