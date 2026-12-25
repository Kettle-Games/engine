# Third-party software (engine/)

Libraries come from NuGet only, under permissive licences, each pinned in `Directory.Packages.props`. A library is
added when the milestone that uses it starts, and its licence is re-checked then.

| Package | Version | Licence | Used for | Since |
|---|---|---|---|---|
| .NET 10 (runtime, NativeAOT, System.Text.Json) | 10.0 | MIT | everything | 1 |
| System.IO.Hashing (XxHash128) | 10.0.0 | MIT | content-hash cache keys | 1 |
| ppy.SDL3-CS (C# bindings) + SDL3 (native) | 2026.1217.0 | MIT (bindings), zlib (SDL3) | window, GPU device (Vulkan, D3D12, Metal), events | 4 |
| Vortice.Dxc (C# bindings) + DirectXShaderCompiler (native) | 3.9.0 | MIT (bindings), LLVM Release License / Apache-2.0 with LLVM exception (DXC) | compiling HLSL to SPIR-V and DXIL (pipeline and editor only; never in the player) | 4 |
| Vortice.SpirvCross + Vortice.SPIRV (C# bindings) + SPIRV-Cross (native) | 1.7.0 / 1.0.7 | MIT (bindings), Apache-2.0 (SPIRV-Cross) | translating SPIR-V to Metal Shading Language (pipeline and editor only; never in the player) | 10 |
| StbImageWriteSharp | 1.16.7 | public domain / MIT | writing PNG screenshots | 4 |
| StbImageSharp | 2.30.16 | public domain / MIT | reading PNG and JPEG images (model and texture import, pictures loaded at run time, golden-picture checks) | 4 |
| SharpGLTF.Core | 1.0.7 | MIT | reading glTF (.glb) models in the editor and build (the Render module's import part; never in the player) | 4 |
| AssimpNetter (C# bindings, the maintained fork of AssimpNet) + Assimp (native) | 6.0.5 | MIT (bindings), BSD-3-Clause (Assimp); both in the package's License.txt | reading FBX, OBJ, Collada and 3DS models in the Unity converter (editor and `kettle convert-unity` only; never in the player). Natives for win-x64, linux-x64 and osx-arm64 (and more) in the package. Pinned to 6.0.5: 6.0.6's Linux library needs glibc 2.43, newer than Ubuntu 24.04's | 13 |
| StbTrueTypeSharp | 1.26.13 | public domain / MIT | baking font atlases for the UI | 6 |
| Microsoft.CodeAnalysis.CSharp (Roslyn) | 5.0.0 | MIT | compiling a game's scripts in the editor, and the Unity converter's script inventory and rewriter (editor side only; never in the player) | 5 |
| JoltPhysicsSharp (C# bindings) + JoltPhysics.Native (joltc + Jolt Physics) | 2.30.0 / 1.4.0 | MIT (bindings, joltc, Jolt) | rigid bodies, colliders and queries (the Physics module) | 8 |
| LiteNetLib | 2.1.5 | MIT | UDP rooms for networked games: reliable-ordered and unreliable messages (the Net module; in the player) | 12b |
| Steamworks.NET | 2024.8.0 | MIT | C# bindings to Steam for the Net module's optional Steam transport (`modules/Net/Kettle.Net.Steam`; in the player). Ships no native code: Valve's `steam_api` library is under the Steamworks SDK agreement, not a permissive licence, so it is never in this repository; a game that uses Steam ships its own, and the player loads it only with `--steam` | 12b |
| Tracy-CSharp (native TracyClient only) + Tracy | 0.13.1 | MIT (package) / BSD-3-Clause (Tracy) | the profiler: zones, frame marks and plots, loaded only with `--profile` or `KETTLE_PROFILE=1` (Windows and Linux x64; the engine's own bindings in `platform/Kettle.Platform/Diagnostics/Profiler.cs`) | 4 |
| Vortice.Vulkan (C# bindings to the system's Vulkan loader) | 3.4.0 | MIT | the direct Vulkan back end for the ultra tier (`modules/Render/Kettle.Gpu.Vulkan`); trimmed out of the default player, in it only when built for ultra (`KettleGpuDirect`). Ships no native code. Linux CI also installs Khronos' validation layer from apt (`vulkan-validationlayers`, Apache-2.0) to check it; never shipped | 15 |
| Newtonsoft.Json | 13.0.3 | MIT | carried into a converted Unity game's plugins when it uses Unity's `com.unity.nuget.newtonsoft-json` package (the Unity converter; in that game's player) | 13 |
| BCnEncoder.Net + CommunityToolkit.HighPerformance + Microsoft.Bcl.Numerics | 2.3.0 / 8.4.0 / (its dependency) | MIT or Unlicense (BCnEncoder.Net), MIT (the others) | encoding BC7 and BC5 textures when cooking for desktop targets (the Render module's import part; build and editor only, never in the player) | render |

Copied from main (this repository, not third-party): `pipeline/Kettle.Pipeline/Shaders/DxcNative.cs` (DXC's
`wchar_t` workaround on Linux/macOS), the headless Vulkan path in `platform/Kettle.Platform/Gpu/GpuDevice.cs` (now in `SdlGpu.cs`), the Jolt
wrapper (`modules/Physics/Kettle.Physics/PhysicsWorld*.cs`, `Shapes.cs`) and the audio mixer (`modules/Audio/Kettle.Audio/Mixer.cs`).

Fonts: three are shipped, all **Apache-2.0** (Google; the licence copied with them as
`hosts/Editor/Fonts/Roboto-LICENSE.txt`), beside the editor as files (never in a game's player), the nearest
permissively licensed match to the look boards' Inter and JetBrains Mono (both OFL, which the rules don't allow):
**Roboto** 2.137 Regular and Bold (`Roboto-Regular.ttf`, `Roboto-Bold.ttf`; from the npm package roboto-fontface
0.10.0, its WOFF unpacked to TTF unchanged; sha256 4d9f13ae…6b837ebb and d2f8b604…28807c52) for the UI, and
**Roboto Mono** 2.000985 Regular (`RobotoMono-Regular.ttf`, from the npm package roboto-mono-webfont 2.0.986;
sha256 c7ab2d73…59c8bb2f) for values, paths and key caps. Each file's own name table says "Licensed under the Apache
License, Version 2.0". The Frost theme still asks for Inter first, so a machine with Inter installed shows it; the
Dark theme asks for Segoe UI first. A project font file comes later.

Capture (milestone 8b): no new packages. The loudness meter follows ITU-R BS.1770-4 / EBU R128. Its K-weighting filter
parameters (shelf and high-pass frequencies, gains and Qs, which give the standard's 48 kHz coefficients at any rate)
are the published constants also used by libebur128 (MIT); no code was copied. Video masters are YUV4MPEG2, written
by our own code. `kettle render --mp4` runs an ffmpeg the user installed (on PATH or `KETTLE_FFMPEG`) as a separate
program. ffmpeg is never shipped or linked.

Post-processing (milestone 4): no new packages, no code copied. Effect names and settings follow Unity's URP Volume
documentation. Algorithms written from their published descriptions: Narkowicz's ACES fit (public blog, as before);
the Khronos PBR Neutral tone mapper (from the Khronos specification text, Apache-2.0); Tanner Helland's black-body
colour fit for white balance (public blog); W3C soft light for split toning; the 13-tap downsample and tent upsample
bloom (Jimenez, SIGGRAPH 2014).

AMD FidelityFX Super Resolution 1 (milestone 4): EASU and RCAS in `modules/Render/Kettle.Render/Shaders/easu.hlsl`
and `rcas.hlsl` are ported from `ffx_fsr1.h` v1.20210629 (github.com/GPUOpen-Effects/FidelityFX-FSR), © 2021 Advanced
Micro Devices, MIT licence; the notice is kept at the top of both files. Only the 32-bit path, without AMD's
portability header.

A game's own plugins (managed DLLs it ships, such as Bards' MeltySynth, MIT) are copied by the converter as they are;
their licences are the game's to keep.

Check fixtures (not shipped): `checks/fixtures/gltf/SimpleSkin.gltf` from Khronos' glTF-Sample-Assets, © 2017
Marco Hutter, CC0 1.0; `checks/fixtures/gltf/CesiumMan.glb` from the same collection, © 2017 Cesium, CC-BY 4.0
(https://creativecommons.org/licenses/by/4.0/), with the Cesium logo (Cesium's mark) on its texture. Used unchanged,
only by the `skin-import` and `render-skinned` checks. `checks/fixtures/fbx/` (two props scenes, a skinned walker, a
texture) were made for Kettle by its `make.py` in Blender, CC0 1.0; used only by the `unity-fbx` check.

Compressed textures (render lane): the BC7 partition and anchor-index tables in
`modules/Render/Kettle.Render/TextureDecode.cs` are the BPTC specification's tables, dumped from BCnEncoder.Net 2.3.0
(MIT); the BC7, BC5 and ASTC decoders and the ASTC 4×4 encoder (`Kettle.Render.Import/TextureCompression.cs`) are our
own, written from Khronos' Data Format Specification. The checks compared Kettle's ASTC blocks with the
texture2ddecoder Python package (MIT) once, outside the repository; it is not a dependency.

Jolt natives for iOS and the browser (the `jolt` lane, `natives/jolt/`; a narrow exception to "NuGet only", because
JoltPhysics.Native ships no iOS or browser-wasm library): `natives/jolt/build-wasm.sh` and `build-ios.sh` build
**joltc** (github.com/amerkoleci/joltc, commit add2fad, © Amer Koleci and Contributors, MIT) with **Jolt Physics**
v5.7.0 (github.com/jrouwe/JoltPhysics, © 2021 Jorrit Rouwe, MIT), unmodified, the same sources as JoltPhysics.Native
1.4.0, and pack them as our own `Kettle.Jolt.Native.Browser` and `Kettle.Jolt.Native.iOS` packages (both carry the MIT
notices in `NOTICE.txt`). The wasm build uses **emscripten** 3.1.56 (MIT / University of Illinois-NCSA) through emsdk
(MIT); its libc++ headers (Apache-2.0 with LLVM exception) are compiled into the library, emscripten's own runtime
libraries are linked later by .NET's wasm workload, as for any .NET browser app. The iOS build uses Apple's Xcode
toolchain; nothing of Apple's is shipped beyond what any iOS app links. The probe's headless run uses Playwright
(Apache-2.0) and Chromium in CI only; never shipped.
