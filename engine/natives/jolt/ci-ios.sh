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

# like engine/pipeline's PublishIos: a simulator app is a Release build, signed ad hoc afterwards
dotnet build probe/Ios -c Release -r iossimulator-arm64 --nologo -v quiet -p:EnableCodeSigning=false -p:ValidateXcodeVersion=false
APP="$(find probe/Ios/bin/Release -name 'JoltProbe.Ios.app' -type d | head -1)"
codesign --force --sign - "$APP"
echo "app: $APP ($(du -sh "$APP" | cut -f1))"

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
xcrun simctl install "$UDID" "$APP"
# --console-pty connects the app's stdout here; the probe exits by itself after 60 steps
xcrun simctl launch --console-pty --terminate-running-process "$UDID" games.kettle.joltprobe | tr -d '\r' > out/ios-simulator.txt || true
cat out/ios-simulator.txt
"$HERE/probe/compare.sh" out/osx.txt out/ios-simulator.txt
"$HERE/probe/compare.sh" probe/expected-linux-x64.txt out/ios-simulator.txt || echo "(differs from Linux x64: see above; the Mac reference is the one that must match)"
