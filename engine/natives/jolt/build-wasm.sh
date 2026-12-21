#!/usr/bin/env bash
# Builds joltc (and Jolt) as static libraries for browser-wasm with emscripten $EMSDK_VERSION.
# Needs: git, cmake, ninja (or make), python3. Fetches emsdk, joltc and Jolt from GitHub into $WORK.
# Output: $OUT/joltc.a (joltc and Jolt merged into one archive; named after the [LibraryImport("joltc")] module, which is how .NET wasm matches P/Invokes to a static library).
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
source "$HERE/versions.env"
WORK="${WORK:-$HERE/.work}"
OUT="${OUT:-$HERE/out/browser-wasm}"
mkdir -p "$WORK" "$OUT"

# emsdk, at exactly the version .NET's wasm workload uses
if [ ! -d "$WORK/emsdk" ]; then git clone -q --depth 1 https://github.com/emscripten-core/emsdk.git "$WORK/emsdk"; fi
"$WORK/emsdk/emsdk" install "$EMSDK_VERSION" >/dev/null
"$WORK/emsdk/emsdk" activate "$EMSDK_VERSION" >/dev/null
# shellcheck disable=SC1091
source "$WORK/emsdk/emsdk_env.sh" >/dev/null 2>&1
emcc --version | head -1

source "$HERE/fetch-sources.sh"

GEN=(); command -v ninja >/dev/null && GEN=(-G Ninja)
emcmake cmake -S "$WORK/joltc" -B "$WORK/build-wasm" "${GEN[@]}" \
  -DCMAKE_BUILD_TYPE=Distribution \
  -DJOLT_PHYSICS_ROOT="$WORK/JoltPhysics" \
  -DJPH_SAMPLES=OFF -DJPH_TESTS=OFF -DJPH_INSTALL=OFF \
  -DUSE_WASM_SIMD=ON \
  -DINTERPROCEDURAL_OPTIMIZATION=OFF \
  -DJPH_USE_DX12=OFF -DJPH_USE_VK=OFF -DJPH_USE_MTL=OFF >/dev/null
cmake --build "$WORK/build-wasm" --parallel

# one archive is simpler to ship: put Jolt's objects into joltc.a
JOLT_A="$(find "$WORK/build-wasm" -name 'libJolt.a' | head -1)"
JOLTC_A="$(find "$WORK/build-wasm" -name 'libjoltc.a' | head -1)"
MERGE="$WORK/merge-wasm"; rm -rf "$MERGE"; mkdir -p "$MERGE/a" "$MERGE/b"
(cd "$MERGE/a" && emar x "$JOLTC_A") && (cd "$MERGE/b" && emar x "$JOLT_A")
rm -f "$OUT/joltc.a"
emar rcs "$OUT/joltc.a" "$MERGE"/a/*.o "$MERGE"/b/*.o
echo "built $OUT/joltc.a ($(du -h "$OUT/joltc.a" | cut -f1))"
