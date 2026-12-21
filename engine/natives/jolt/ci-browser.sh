#!/usr/bin/env bash
# The browser proof, end to end (Linux): build joltc for wasm, pack Kettle.Jolt.Native.Browser into out/feed, publish
# the probe for browser-wasm against it, run it in headless Chromium and compare with the Linux x64 reference run.
# Needs: .NET 10 SDK with the wasm-tools workload, cmake, ninja, node with Playwright's Chromium.
set -euo pipefail
HERE="$(cd "$(dirname "$0")" && pwd)"; cd "$HERE"
[ -f out/browser-wasm/joltc.a ] || ./build-wasm.sh
rm -rf ~/.nuget/packages/kettle.jolt.native.browser out/feed/Kettle.Jolt.Native.Browser.*.nupkg
dotnet pack packages/Kettle.Jolt.Native.Browser -c Release -o out/feed --nologo -v quiet
dotnet run --project probe/Desktop -c Release --nologo -v quiet > out/linux-x64.txt
dotnet publish probe/Browser -c Release --nologo -v quiet
node probe/run-browser.mjs probe/Browser/bin/Release/net10.0/publish/wwwroot > out/browser-wasm.txt
exec "$HERE/probe/compare.sh" out/linux-x64.txt out/browser-wasm.txt
