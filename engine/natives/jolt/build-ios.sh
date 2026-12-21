#!/usr/bin/env bash
# Builds joltc (and Jolt) as static libraries for iOS devices (arm64) and the iOS simulator (arm64), on a Mac with
# Xcode, and wraps them in one xcframework. Output: $OUT/joltc.xcframework (each slice holds libjoltc.a, joltc and Jolt
# merged). The simulator slice is arm64 only: Apple-silicon Macs, which is every GitHub macOS runner.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"
source "$HERE/versions.env"
WORK="${WORK:-$HERE/.work}"
OUT="${OUT:-$HERE/out/ios}"
IOS_MIN="${IOS_MIN:-15.0}"   # the same as hosts/PlayerIos (SupportedOSPlatformVersion)
mkdir -p "$WORK" "$OUT"
source "$HERE/fetch-sources.sh"

# JPH_SHARED_LIBRARY_BUILD only gives joltc's JPH_* functions default visibility (joltc.h): NativeAOT links them
# directly either way, but a Mono build finds them with dlsym on the app itself, which needs them visible.
build() {   # $1 = slice name, $2 = sysroot (iphoneos / iphonesimulator)
  local dir="$WORK/build-$1"
  cmake -S "$WORK/joltc" -B "$dir" -G Ninja \
    -DCMAKE_SYSTEM_NAME=iOS -DCMAKE_OSX_SYSROOT="$2" -DCMAKE_OSX_ARCHITECTURES=arm64 \
    -DCMAKE_OSX_DEPLOYMENT_TARGET="$IOS_MIN" \
    -DCMAKE_BUILD_TYPE=Distribution \
    -DCMAKE_C_FLAGS=-DJPH_SHARED_LIBRARY_BUILD=1 -DCMAKE_CXX_FLAGS=-DJPH_SHARED_LIBRARY_BUILD=1 \
    -DJOLT_PHYSICS_ROOT="$WORK/JoltPhysics" \
    -DJPH_SAMPLES=OFF -DJPH_TESTS=OFF -DJPH_INSTALL=OFF \
    -DINTERPROCEDURAL_OPTIMIZATION=OFF \
    -DJPH_USE_DX12=OFF -DJPH_USE_VK=OFF -DJPH_USE_MTL=OFF >/dev/null
  cmake --build "$dir" --parallel
  mkdir -p "$WORK/lib-$1"
  libtool -static -o "$WORK/lib-$1/libjoltc.a" "$(find "$dir" -name libjoltc.a | head -1)" "$(find "$dir" -name libJolt.a | head -1)"
  cp "$WORK/joltc/include/joltc.h" "$WORK/lib-$1/" 2>/dev/null || true
}
build ios-arm64 iphoneos
build iossimulator-arm64 iphonesimulator

rm -rf "$OUT/joltc.xcframework"
xcodebuild -create-xcframework \
  -library "$WORK/lib-ios-arm64/libjoltc.a" \
  -library "$WORK/lib-iossimulator-arm64/libjoltc.a" \
  -output "$OUT/joltc.xcframework"
# a clang response file naming every joltc function as a linker root (-u): Mono finds them with dlsym on the app at run
# time, so nothing at link time refers to them and the app's dead-stripping would drop them
nm -gU "$WORK/lib-ios-arm64/libjoltc.a" 2>/dev/null | awk '$2 == "T" && $3 ~ /^_JPH_/ { print "-Wl,-u," $3 }' | sort -u > "$OUT/joltc-keep.rsp"
echo "$(wc -l < "$OUT/joltc-keep.rsp") joltc functions kept"
du -sh "$OUT/joltc.xcframework"
