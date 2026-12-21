#!/usr/bin/env bash
# The iOS proof, end to end (a Mac with Xcode, the .NET iOS workload and a simulator): build the xcframework, pack
# Kettle.Jolt.Native.iOS, build the probe for the simulator with NativeAOT, run it on a simulated iPhone and compare
# with a reference run of the same program on this Mac with the official JoltPhysics.Native (and with the Linux x64
# run checked in as probe/expected-linux-x64.txt).
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; cd "$HERE"
[ -d out/ios/joltc.xcframework ] || ./build-ios.sh
rm -rf ~/.nuget/packages/kettle.jolt.native.ios out/feed/Kettle.Jolt.Native.iOS.*.nupkg
dotnet pack packages/Kettle.Jolt.Native.iOS -c Release -o out/feed --nologo -v quiet
dotnet run --project probe/Desktop -c Release --nologo -v quiet > out/osx.txt

build_probe() {   # $1 = nativeaot | mono
  rm -rf probe/Ios/bin probe/Ios/obj
  # NativeAOT, as the Kettle player on a device. The iOS SDK refuses `dotnet publish` for a simulator; _IsPublishing=true
  # is what publish sets and what the SDK keys NativeAOT on (Xamarin.Shared.Sdk.props: _UseNativeAot). A plain build
  # runs Mono, as the engine's own simulator check does.
  local extra=(); [ "$1" = nativeaot ] && extra=(-p:_IsPublishing=true)
  dotnet build probe/Ios -c Release -r iossimulator-arm64 --nologo -v quiet "${extra[@]}" -p:EnableCodeSigning=false -p:ValidateXcodeVersion=false || return 1
  APP="$(find probe/Ios/bin/Release -name 'JoltProbe.Ios.app' -type d | head -1)"
  # as engine/pipeline's Builder does: drop each binary's linker signature, sign it ad hoc, then the bundle
  # (re-signing only the bundle over the linker's signature gets the app killed at launch: "Code Signature Invalid")
  find "$APP" -type f -perm -u+x ! -name '*.dll' | while read -r f; do
    if file "$f" | grep -q Mach-O; then codesign --remove-signature "$f" 2>/dev/null || true; codesign --force --timestamp=none --sign - "$f"; fi
  done
  codesign --force --timestamp=none --sign - "$APP"
  echo "app ($1): $APP ($(du -sh "$APP" | cut -f1))"
}

# a simulated iPhone from the newest iOS runtime
UDID="$(xcrun simctl list devices available -j | python3 -c '
import json,sys
d=json.load(sys.stdin)["devices"]
for rt in sorted((k for k in d if "iOS" in k), reverse=True):
    p=[x for x in d[rt] if x["name"].startswith("iPhone")]
    if p: print(p[0]["udid"]); break')"
echo "simulator: $UDID"
xcrun simctl boot "$UDID" 2>/dev/null || true
xcrun simctl bootstatus "$UDID" -b >/dev/null
run_probe() {   # $1 = nativeaot | mono
  xcrun simctl install "$UDID" "$APP"
  xcrun simctl terminate "$UDID" games.kettle.joltprobe 2>/dev/null || true
  DATA="$(xcrun simctl get_app_container "$UDID" games.kettle.joltprobe data)"
  rm -f "$DATA/Documents/jolt-probe.txt"
  xcrun simctl launch "$UDID" games.kettle.joltprobe
  # the probe writes its lines into the app's Documents folder and exits; wait for its last line (up to 2 minutes)
  for _ in $(seq 1 60); do grep -q '^jolt-probe exit' "$DATA/Documents/jolt-probe.txt" 2>/dev/null && break; sleep 2; done
  cp "$DATA/Documents/jolt-probe.txt" "out/ios-simulator-$1.txt" 2>/dev/null || { echo "FAIL: the probe wrote nothing"; \
    xcrun simctl spawn "$UDID" log show --last 3m --predicate 'process == "JoltProbe.Ios"' 2>/dev/null | tail -40
    for f in ~/Library/Logs/DiagnosticReports/JoltProbe*; do [ -f "$f" ] && head -80 "$f"; done; return 1; }
}

status=0
for mode in nativeaot mono; do
  echo "=== iOS simulator, $mode ==="
  if build_probe "$mode" && run_probe "$mode"; then
    echo "--- iOS simulator, $mode (Kettle.Jolt.Native.iOS) ---"; cat "out/ios-simulator-$mode.txt"
    "$HERE/probe/compare.sh" out/osx.txt "out/ios-simulator-$mode.txt" || status=1
    "$HERE/probe/compare.sh" probe/expected-linux-x64.txt "out/ios-simulator-$mode.txt" || echo "(differs from Linux x64; the Mac reference is the one that must match)"
  else
    echo "FAIL: $mode"; status=1
  fi
done
echo "--- macOS (official JoltPhysics.Native) ---"; cat out/osx.txt
exit $status
