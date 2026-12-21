# Jolt natives for the browser and iOS

JoltPhysicsSharp's official native package (JoltPhysics.Native) ships joltc for Windows, Linux, macOS and Android,
but not for iOS or browser-wasm. This folder builds joltc for those two from the **same sources**, packs each as our
own NuGet package, and proves them with a small probe program whose output must match the official desktop build.

| What | Where |
|---|---|
| Versions (joltc commit, Jolt tag, emscripten, package version) | `versions.env`, one place |
| Build joltc for browser-wasm (Linux or Mac) | `build-wasm.sh` → `out/browser-wasm/joltc.a` |
| Build joltc for iOS device + simulator (Mac with Xcode) | `build-ios.sh` → `out/ios/joltc.xcframework` |
| Packages | `packages/Kettle.Jolt.Native.Browser`, `packages/Kettle.Jolt.Native.iOS` (version 1.4.0, like JoltPhysics.Native) |
| The probe: a sphere dropped on a box, 60 steps, height printed with its bits | `probe/FallingSphere.cs`, run by `probe/Desktop`, `probe/Browser`, `probe/Ios` |
| End-to-end proofs | `ci-browser.sh` (Linux), `ci-ios.sh` (Mac); CI: `.github/workflows/jolt.yml` |

## Pinned versions

- **JoltPhysicsSharp 2.30.0 / JoltPhysics.Native 1.4.0**, the engine's versions.
- **joltc `add2fad`** (amerkoleci/joltc). joltc has no tags and JoltPhysicsSharp doesn't record which commit its
  natives came from. Native 1.4.0 was committed on 2026-11-29; `add2fad` (2026-11-27) is the last joltc commit before that.
  Checked: our wasm archive defines exactly the same 1351 `JPH_*` functions as the official `libjoltc.so` (an `nm`
  diff; the quick re-check when versions change), and the probe's results match it to the bit.
- **Jolt Physics v5.7.0**, the version that joltc commit fetches.
- **emscripten 3.1.56**, the version .NET 10's wasm workload links with (`Microsoft.NET.Runtime.Emscripten.3.1.56.*`).
  .NET ships its own build of 3.1.56 (a different commit from emsdk's 3.1.56). The version number is what must
  match, and the package's targets check it at build time. **.NET 11 moves to emscripten 6.0.2**, so the browser
  package has to be rebuilt for each .NET major version.

## Using the packages

Reference them beside JoltPhysicsSharp. They come from a local feed (`out/feed`, see `nuget.config`) until we publish
them somewhere:

```xml
<PackageReference Include="JoltPhysicsSharp" />
<PackageReference Include="Kettle.Jolt.Native.Browser" />   <!-- browser-wasm apps; needs the wasm-tools workload -->
<PackageReference Include="Kettle.Jolt.Native.iOS" />       <!-- net10.0-ios apps -->
```

- **Browser.** The package adds `joltc.a` as a `NativeFileReference` and turns on `WasmBuildNative`, so the app's
  `dotnet.native.wasm` is relinked with Jolt in it (4.2 MB instead of ~2.9 MB uncompressed). The archive is named
  `joltc.a`, not `libjoltc.a`, because .NET wasm matches a P/Invoke's library name (`joltc`) to the archive's file
  name. Single-threaded: create `JobSystemThreadPool` with `numThreads = 0` (jobs run on the calling thread). .NET 10's
  browser threads are still experimental. SIMD (`-msimd128`) is on, like .NET's own default.
- **iOS.** The package adds `joltc.xcframework` as a static `NativeReference` (force-loaded) and `DirectPInvoke` for
  `joltc`, so NativeAOT (the Kettle player's mode) calls Jolt directly. Only NativeAOT is proven. A Mono (interpreter)
  build on iOS would also need `DllImport("__Internal")`, which JoltPhysicsSharp doesn't use.

## Workarounds in the packages (each a candidate fix upstream)

1. **JoltPhysicsSharp declares `JPH_ContactListener_SetProcs` twice**, returning `void` and `nint` (the
   double-precision overload; joltc's function returns `void`). Desktop .NET never notices. The wasm build writes a C
   prototype per P/Invoke, and clang refuses the pair ("conflicting types"), so **no browser app using
   JoltPhysicsSharp 2.30.0 can link at all** without a fix. The browser package's targets delete the `nint` prototype
   from the generated `pinvoke-table.h`. That overload is only called with double precision, which we don't ship.
   Upstream fix: one line (make the overload return `void`).
2. The emscripten check accepts .NET's raw version string (`emcc (...) 3.1.56 (<commit>)`) by its version number.

## Results

See `probe/expected-linux-x64.txt` for the reference run (official package, Linux x64).

- **Browser (Chromium, headless), ours vs official Linux x64:** all 60 heights identical to the bit
  (`hash=ce99841b`). The sphere falls from 2.0 and rests at 0.4860388.
- **iOS simulator (NativeAOT), ours vs official macOS (arm64) and Linux x64:** see the `jolt` workflow's `ios` job
  (artifact `jolt-ios`, files `osx.txt` and `ios-simulator.txt`).

## Rebuilding for a new Jolt / JoltPhysicsSharp release

1. Find the joltc commit behind the new JoltPhysics.Native: the last joltc commit before JoltPhysicsSharp's
   "update native libs" commit, and the Jolt tag it fetches (`CMakeLists.txt`, `GIT_TAG`). Put both in `versions.env`,
   and bump the package versions (both csproj files and `Directory.Packages.props`) to the new JoltPhysics.Native version.
2. For a new .NET major version, set `EMSDK_VERSION` to its emscripten (dotnet/emsdk `eng/Versions.props`) and update
   the `emscripten-3.1.56` folder name in the browser package.
3. Push to `jolt`: the workflow rebuilds both (its caches are keyed on `versions.env` and the build scripts), runs
   both probes and uploads the packages (`out/feed`) as artifacts. If JoltPhysicsSharp has fixed the duplicate
   P/Invoke, delete that target from the browser package.

Costs, measured: wasm build ~45 s on 4 cores. The browser job is ~4 min end to end on a free Linux runner (most of
it is installing the workload and Chromium). The iOS xcframework builds in ~1 min on a free macOS runner; the iOS job
is about 5–10 min (iOS workload install, NativeAOT, simulator boot).
