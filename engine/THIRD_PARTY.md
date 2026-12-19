# Third-party software (engine/)

Libraries come from NuGet only, under permissive licences, each pinned in `Directory.Packages.props`. A library is
added when the milestone that uses it starts, and its licence is re-checked then.

| Package | Version | Licence | Used for | Since |
|---|---|---|---|---|
| .NET 10 (runtime, NativeAOT, System.Text.Json) | 10.0 | MIT | everything | 1 |
| System.IO.Hashing (XxHash128) | 10.0.0 | MIT | content-hash cache keys | 1 |
| ppy.SDL3-CS (C# bindings) + SDL3 (native) | 2026.1217.0 | MIT (bindings), zlib (SDL3) | window, GPU device (Vulkan, D3D12, Metal), events | 4 |
| Vortice.Dxc (C# bindings) + DirectXShaderCompiler (native) | 3.9.0 | MIT (bindings), LLVM Release License / Apache-2.0 with LLVM exception (DXC) | compiling HLSL to SPIR-V and DXIL (pipeline and editor only; never in the player) | 4 |
| StbImageWriteSharp | 1.16.7 | public domain / MIT | writing PNG screenshots | 4 |
| StbImageSharp | 2.30.16 | public domain / MIT | reading PNGs (golden-picture checks) | 4 |
| StbTrueTypeSharp | 1.26.13 | public domain / MIT | baking font atlases for the UI | 6 |
| Microsoft.CodeAnalysis.CSharp (Roslyn) | 4.14.0 | MIT | compiling a game's scripts in the editor (pipeline and editor only; never in the player) | 5 |
| JoltPhysicsSharp (C# bindings) + JoltPhysics.Native (joltc + Jolt Physics) | 2.30.0 / 1.4.0 | MIT (bindings, joltc, Jolt) | rigid bodies, colliders and queries (the Physics module) | 8 |

Copied from main (this repository, not third-party): `pipeline/Kettle.Pipeline/Shaders/DxcNative.cs` (DXC's
`wchar_t` workaround on Linux/macOS), the headless Vulkan path in `platform/Kettle.Platform/Gpu/GpuDevice.cs`, the Jolt
wrapper (`modules/Physics/Kettle.Physics/PhysicsWorld*.cs`, `Shapes.cs`) and the audio mixer (`modules/Audio/Kettle.Audio/Mixer.cs`).

Fonts: none are shipped. The UI reads a system font (Segoe UI on Windows, DejaVu Sans / Liberation Sans / Noto Sans
on Linux, Arial on macOS); a project font file comes later.
