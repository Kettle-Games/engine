# The web: Meadow in a browser tab (milestone 14 research, 2026-12-21)

The research for milestone 14, which waits on whether the web is ready. It updates the web half of
[ConsolesAndWeb.md](ConsolesAndWeb.md) (19 Dec).

**Short answer.** The web is now possible enough for a spike, and it wasn't two days ago on paper. SDL 3.6 adds a
WebGPU back end to SDL GPU, the API our renderer already uses. A 3.5.2 preview is out, and 3.6 is still in beta.
The rest is work on our side, none of it research:
- a WGSL shader cook;
- a no-threads mode for the engine's workers;
- Jolt and SDL built for Emscripten (neither NuGet package ships `browser-wasm`);
- assets packed for the browser;
- the content preloaded, since `ReadFile` is synchronous.

Bards in a tab stays out of reach for now (its size, its UDP networking and Steam). Meadow is the right target.

## What exists (December 2026)

| Piece | State | For us |
|---|---|---|
| WebGPU in browsers | Shipping in Chrome and Edge (desktop; Android 12+ since 121), Safari 26 (macOS, iOS, iPadOS, visionOS) and Firefox 141 on Windows (macOS ARM from 145). Firefox on Linux and Android, and Intel Macs, are still in progress. [web.dev][webgpu] | Enough for a demo. Not every player can run it yet. |
| SDL GPU on WebGPU | In SDL 3.6. The change notes list WebGPU support for the GPU API and `SDL_WGPU_CreateSurface`. It uses a new WGSL shader format. Under Emscripten it needs Asyncify: device creation fails without it. An open issue says the 3.6 render-pass additions (`BeginRenderPass2`) mostly break on WebGPU, which can't write from the vertex stage. [3.6 notes][sdl36] · [Asyncify][sdlasync] · [#17017][sdl17017] · [#10768][sdl10768] | Our renderer could stay on one API. Asyncify in a .NET build is the riskiest part. |
| .NET in the browser | Mono WebAssembly is supported, with optional AOT (the `wasm-tools` workload). Threads are opt-in and experimental (`WasmEnableThreads`, a separate runtime build, COOP/COEP headers, JS interop on the main thread only). [features.md][wasmfeat] · [#68162][wasmthreads] | Single-threaded Mono with AOT is the supported road today. |
| CoreCLR on WebAssembly | An opt-in preview in .NET 11 (`UseMonoRuntime=false`). Stable is expected in .NET 12, and threads and memory64 are being built on it, not on Mono. AOT and native relinking still need Mono in preview 5. [.NET 11 P5][net11p5] · [P4][net11p4] | The longer road. Don't start on it. |
| NativeAOT-LLVM | Still an experimental runtimelab branch, WebAssembly only, with 10.x host packs for Windows and Linux only. A few projects ship with it. [#3279][llvmpacks] | Smallest and fastest output, but not supported. Revisit if it graduates. |
| Jolt | JoltPhysics.js shows Jolt runs under Emscripten, single-threaded and multithreaded (SIMD on), from npm. [jolt-physics][joltjs] · [threads][jolttalk] | Use our own joltc built with Emscripten, with Jolt's single-threaded job system. |
| Audio | SDL3's Emscripten audio works through Web Audio, and is silent until the page gets a click or key. Emscripten has Wasm Audio Worklets, which need Wasm Workers. [SDL README][sdlem] · [worklets][emworklet] | Feed SDL's audio stream from the frame (see below). Worklets come with threads. |

## What it means for the engine

- **Shaders.** The web profile already says `Shaders = "wgsl"` (`pipeline/Kettle.Pipeline/Targets.cs`). The cook adds
  SPIR-V → WGSL with Tint (Dawn, Apache-2.0) or naga (wgpu, MIT/Apache-2.0), as a cook-time tool. This is the render
  lane's: any shader that writes storage from the vertex stage needs another path on WebGPU.
- **Threads.** Single-threaded Mono can't block on a task that hasn't run: `GetAwaiter().GetResult()` would never
  return. Today the engine blocks on workers in a few places:
  - the read-ahead (`TakePrepared`, `LoadPicture`);
  - `ScenesAhead.Load`;
  - the model prefetch;
  - Terrain's mesh build.

  One switch, `Runtime.Workers` (off on the web), runs that work inline instead. A desktop check runs Meadow with
  it off, so the mode stays working.
- **Main loop.** The browser owns the frame: SDL's app callbacks (`SDL_AppIterate`) or a `requestAnimationFrame`
  call into .NET run one `RunFrame` each. The player's `while` loop becomes "run one frame", which the desktop loop
  also calls.
- **Native libraries.** Neither ppy.SDL3-CS nor JoltPhysics.Native ships `browser-wasm` (checked in the restored
  packages). Both get built with Emscripten as static libraries and linked into `dotnet.native.wasm`
  (`NativeFileReference`). That breaks the NuGet-only rule. The fix is a small CI job of ours that builds them from
  source (SDL zlib, Jolt MIT), with the result recorded in THIRD_PARTY.md. **Needs the user's yes.**
- **Asyncify.** SDL's WebGPU device creation needs `-sASYNCIFY` linked into the same module as the .NET runtime. It
  costs size and speed, and whether Mono's native relink accepts it is unknown. This is the first thing the spike
  proves. If it fails, the fallback is a small WebGPU back end of our own in JS interop, behind the platform's GPU
  layer.
- **Assets.** `Runtime.ReadFile` is synchronous, so Meadow's content (a few MB) is fetched and put in Emscripten's
  in-memory file system before the game starts. Streaming comes later. Pictures go uncompressed RGBA8 first: BC and
  ASTC are optional WebGPU features, and Basis transcoding comes after.
- **Audio.** With no audio thread, the audio module mixes on the main thread once a frame, with a buffer of about
  100 ms. The page's first click starts it.
- **Networking.** LiteNetLib is UDP, which a browser can't send. The net lane would need a WebSocket or WebRTC
  transport. Meadow in a tab is single-player first.

## Plan: Meadow in a tab

1. **Spike** (once SDL 3.6 is out): a .NET 10 `browser-wasm` app with SDL 3.6 built by Emscripten, a WebGPU device
   through SDL GPU, and one triangle with a WGSL shader. This proves Asyncify, the native relink and the WGSL
   format through our bindings.
2. **Engine switches**, all checkable on desktop: `Runtime.Workers` off, one frame per call, and audio mixed on the
   frame.
3. **Cook**: WGSL shaders and RGBA8 pictures for the web profile, packed with the content for preloading.
4. **Jolt and SDL from source** in CI for `browser-wasm`, after the user's yes on the native-libraries point.
5. **Meadow** loads, walks and sounds in Chrome. A headless-Chrome check (Playwright) takes its picture and reads its
   log. The web target becomes Ready.

Re-check before step 1:
- SDL 3.6 is final and #17017 is closed;
- whether .NET 11's CoreCLR on WebAssembly can link native libraries yet;
- Firefox on Linux.

[webgpu]: https://web.dev/blog/webgpu-supported-major-browsers
[sdl36]: https://discourse.libsdl.org/t/sdl-added-change-notes-for-sdl-3-6-0/70493
[sdlasync]: https://discourse.libsdl.org/t/sdl-gpu-make-webgpu-device-creation-fail-if-asyncify-isnt-linked-add-asyncify-to-requirements-16853/70152
[sdl17017]: https://github.com/libsdl-org/SDL/issues/17017
[sdl10768]: https://github.com/libsdl-org/SDL/issues/10768
[wasmfeat]: https://github.com/dotnet/runtime/blob/main/src/mono/wasm/features.md
[wasmthreads]: https://github.com/dotnet/runtime/issues/68162
[net11p5]: https://github.com/dotnet/core/blob/main/release-notes/11.0/preview/preview5/runtime.md
[net11p4]: https://github.com/dotnet/core/blob/main/release-notes/11.0/preview/preview4/runtime.md
[llvmpacks]: https://github.com/dotnet/runtimelab/issues/3279
[joltjs]: https://npmjs.com/package/jolt-physics
[jolttalk]: https://github.com/jrouwe/JoltPhysics.js/discussions/110
[sdlem]: https://wiki.libsdl.org/SDL3/README-emscripten
[emworklet]: https://emscripten.org/docs/api_reference/wasm_audio_worklets.html
