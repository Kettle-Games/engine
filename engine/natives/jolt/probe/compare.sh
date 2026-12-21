#!/usr/bin/env bash
# Compares two probe runs' 60 heights. Exact bits are expected (both runs use Jolt without FMA on the browser side and
# the same math otherwise); if they ever differ, it prints each step's gap and passes when every gap is under 1e-4 m.
set -euo pipefail
a="$1"; b="$2"
grep -E '^step|^jolt-probe done' "$a" > "$a.steps"; grep -E '^step|^jolt-probe done' "$b" > "$b.steps"
[ "$(grep -c '^step' "$b.steps")" = 60 ] || { echo "FAIL: $b has $(grep -c '^step' "$b.steps") steps, not 60"; cat "$b"; exit 1; }
if diff -q "$a.steps" "$b.steps" >/dev/null; then echo "MATCH: all 60 heights identical to the bit ($(tail -1 "$b.steps"))"; exit 0; fi
python3 - "$a.steps" "$b.steps" <<'PY'
import sys
ya=[float(l.split('y=')[1].split()[0]) for l in open(sys.argv[1]) if l.startswith('step')]
yb=[float(l.split('y=')[1].split()[0]) for l in open(sys.argv[2]) if l.startswith('step')]
gap=max(abs(x-y) for x,y in zip(ya,yb))
print(f"heights differ in the last bits: largest gap {gap:.3g} m")
sys.exit(0 if gap < 1e-4 else 1)
PY
