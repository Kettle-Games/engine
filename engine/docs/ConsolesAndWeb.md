# Consoles and the web: can Kettle get there? (research, 2026-12-19)

The plan asks for a written answer before milestone 5. Short version: **consoles yes, by the same road FNA and
shipped NativeAOT games took; the web is possible, but not on SDL3 GPU, so it stays last (milestone 14).**

## Consoles (Xbox, PlayStation, Switch)

**What already works for others.**
- C# runs on consoles through NativeAOT, and has shipped there. FNA's console builds use NativeAOT; FNA lists Xbox
  and Switch as supported, with the Switch platform code in SDL and NativeAOT kept private under NDA, and PlayStation
  in progress (an SDL-playstation draft done, the graphics part next). [FNA on consoles][fna]
- A recent game reports shipping on Steam, Xbox and PS5 (February 2026) with NativeAOT. [Towerborne][tb]
- MonoGame decided to move its console path from BRUTE to NativeAOT. [MonoGame #8194][mg]
- The common blocker is runtime reflection and runtime code generation. [MonoGame console notes][mgdocs]

**What that means for Kettle.**
- Kettle's player is NativeAOT from milestone 1 and is checked in CI, so the runtime half is the same road.
- SDL3 is the platform layer on every console port FNA uses; SDL3 GPU runs on D3D12 (Xbox via the GDK). The
  PlayStation and Switch graphics back ends are private; they come with the console SDKs, not from NuGet.
- Our reflection use is narrow: finding behaviour types and binding their public fields. The player roots its own
  assembly so this works ahead of time today; a source generator should replace it before a console port, so
  nothing depends on trimming rules a console toolchain may treat differently.
- Shaders: DXIL for Xbox comes from the same DXC step; PlayStation and Switch need their own compilers inside the
  SDK. The cook step already takes a bytecode per target, so a console module adds one.

**Plan.** Consoles are private modules (as PLAN.md says): one folder per console, outside the public repository,
holding the SDL port, the shader compiler hook and the target profile. Nothing in the public engine changes for
them. Before starting one: a developer account with the platform holder (NDA), then the source-generated
registration above. No console work is scheduled before Bards ships on PC.

## Web

**Update (21 Dec):** SDL 3.6 brings a WebGPU back end to SDL GPU; see [Web.md](Web.md) for milestone 14's research and plan.

**What exists.**
- SDL3 GPU has no WebGPU (or WebGL) back end; the SDL team's direction is native D3D12, Vulkan and Metal, and no
  timeline for the browser was found. Community bindings (sdl3webgpu) pair SDL3 with WebGPU under Emscripten.
  [SDL forum][sdlweb] · [Emscripten WebGPU][emweb]
- .NET in the browser: Blazor-style WebAssembly works today; NativeAOT to WebAssembly (NativeAOT-LLVM) is
  experimental. WebGPU bindings for C# exist but are young (WebGPUSharp notes experimental NativeAOT-LLVM support;
  a Blazor-based WebGPU engine is alpha). [WebGPUSharp][wgs] · [WgpuSharp][wgpu]

**What that means for Kettle.** The renderer would need a second GPU back end (WebGPU), and shaders would need
WGSL (Slang or Tint can produce it from our HLSL-era sources). The render graph and the platform GPU layer are
already the seam where that back end plugs in, the same seam as the direct Vulkan/D3D12/Metal back ends of
milestone 15. The runtime and kernel would run as .NET WebAssembly.

**Plan.** Keep the web at milestone 14 and re-check then: if NativeAOT-LLVM or SDL gains WebGPU by then, the
cost drops a lot. Until then nothing in the engine may assume threads are free on the web: the job system keeps a
single-threaded mode.

[fna]: https://fna-xna.github.io/docs/appendix/Appendix-B:-FNA-on-Consoles
[tb]: https://sephnewman.substack.com/p/offlining-a-live-game-with-net-native
[mg]: https://www.github.com/MonoGame/MonoGame/issues/8194
[mgdocs]: https://docs.monogame.net/articles/getting_started/preparing_for_consoles.html
[sdlweb]: https://discourse.libsdl.org/t/can-sdl3-gpu-functions-shader-be-compiled-to-wasm/59691
[emweb]: https://emscripten.org/docs/porting/multimedia_and_graphics/WebGPU-support.html
[wgs]: https://www.nuget.org/packages/WebGPUSharp/
[wgpu]: https://www.nuget.org/packages/WgpuSharp
