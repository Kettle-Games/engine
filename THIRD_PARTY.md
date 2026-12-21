# Third-party software

Kettle uses these packages from NuGet, each with its native binaries. All are under permissive licences.

| Package | Version | Licence | Used for |
|---|---|---|---|
| ppy.SDL3-CS (SDL3) | 2026.1217.0 | MIT (bindings), zlib (SDL3) | window, input, GPU (D3D12) |
| Vortice.Dxc (DirectX Shader Compiler) | 3.9.0 | MIT (bindings), NCSA/MIT (DXC) | HLSL → DXIL |
| JoltPhysicsSharp (Jolt Physics) | 2.30.0 | MIT | physics (C# bindings) |
| JoltPhysics.Native (joltc + Jolt Physics) | 1.4.0 | MIT | physics (native library, pulled in by JoltPhysicsSharp) |
| Kettle.Jolt.Native.iOS / .Browser (joltc add2fad + Jolt Physics 5.7.0, built by us) | 1.4.0 | MIT | physics on iPhone and the browser; built from source in `engine/natives/jolt` (the one exception to NuGet-only, see engine/THIRD_PARTY.md) |
| LiteNetLib | 2.1.5 | MIT | UDP transport |
| Microsoft.CodeAnalysis.CSharp (Roslyn) | 4.14.0 | MIT | build-time only: the RPC source generator (`src/Kettle.Net/Generators`) |
| StbImageSharp | 2.30.16 | public domain / MIT | PNG/JPG/TGA decoding |
| StbImageWriteSharp | 1.16.7 | public domain / MIT | screenshots |
| MeltySynth | 2.4.1 | MIT | MIDI/SoundFont synthesis (Bards' music) |
| Newtonsoft.Json | 13.0.3 | MIT | JSON (Bards uses it) |
| ImGui.NET (Dear ImGui via cimgui) | 1.91.6.1 | MIT (ImGui.NET, cimgui, Dear ImGui) | the in-game editor's panels |
| OpenXR (the Khronos OpenXR loader, packaged by Axodox) | 1.1.47 | Apache-2.0 | M10: `openxr_loader.dll`, loaded by SDL for headsets. The engine's OpenXR structs (`src/Kettle.Render/Xr/OpenXr.cs`) are written from the layouts in the package's `openxr.h` (Apache-2.0) |
| Vortice.Direct3D12, Vortice.DXGI | 3.9.0 | MIT | the headset-less mock OpenXR runtime (`src/Kettle.XrMock`, checks only; not shipped) |
| StbTrueTypeSharp (stb_truetype) | 1.26.13 | MIT / public domain | UI: font outlines (the MSDF generator reads them), glyph rasterising; single-channel distance fields for the TextMesh Pro stand-in |
| HarfBuzzSharp (+ HarfBuzzSharp.NativeAssets.Win32, HarfBuzz) | 15.0.0.100 | MIT (bindings), Old MIT (HarfBuzz) | UI: text shaping (kerning, ligatures, scripts) |

## Code and formats learned from

- **glTF 2.0** (`src/Kettle.Core/Assets/Gltf`): read from the Khronos glTF 2.0 specification (CC-BY 4.0 text); no
  library code. Kettle.Animation's samplers follow the spec's interpolation formulas.
- **Unity binary SerializedFile layout** (`src/Kettle.Core/Serialization/Binary`): written from the public format
  descriptions in UnityPy (MIT) and AssetStudio (MIT). No code was copied; the common-strings table in
  `CommonStrings.cs` was rebuilt from that documented layout.
- **Unity API names and behaviour** (`src/UnityCompat`): reimplemented from Unity's public documentation and from
  how Bards uses them. No Unity source (UnityCsReference, URP, Core RP, NGO) is copied.
- **Multi-channel distance fields for UI text** (`src/Kettle.UI/Text/Msdf.cs`): written for Kettle from the method
  in Viktor Chlumský's master's thesis "Shape Decomposition for Multi-channel Distance Fields" (Czech Technical
  University, 2015): edge colouring at corners, per-channel pseudo-distance, median. No msdfgen source was read or
  copied; the fill sign, overlap handling and clash correction are Kettle's own.
- **URP stand-in includes** (`src/Kettle.Shaders/Include`): written for Kettle to the same function and variable names
  Bards' shaders call; not copied from URP.

### Networking (`src/Kettle.Net`, `src/UnityCompat/Net`)

- Transport: LiteNetLib (MIT), reliable-ordered and unreliable channels.
- `Unity.Netcode`, `Unity.Collections` fixed strings, `Unity.Services.*` and `Unity.Profiling`: API names and
  behaviour reimplemented from Unity's public documentation and from how Bards calls them. No Netcode for
  GameObjects, Collections or Services source was read or copied; the wire protocol is Kettle's own.
- RPCs: Roslyn source generator with C# interceptors (Microsoft.CodeAnalysis.CSharp, MIT, build-time only;
  nothing of it ships).

### Built-in shader stand-ins (`src/Kettle.Shaders/Builtin`)

- Written from Unity's documented property names (read from Bards' `.mat` files) and published shading maths;
  no Unity shader source was read. The environment-reflection term uses Brian Karis's published analytic
  approximation ("Physically Based Shading on Mobile", 2014): a formula, not code.

### Native UI (`src/Kettle.UI`: Draw/, Text/, Layout/, Focus/)

- Written for Kettle; no code copied. Shapes are standard signed-distance geometry (rounded box, pie / ring sector,
  capsule). The rounded-rectangle drop shadow integrates a Gaussian in closed form along one axis (erf) and
  numerically along the other — the technique Evan Wallace described in "Fast Rounded Rectangle Shadows"; written
  from the description. The `erf` is the Abramowitz–Stegun polynomial approximation.
- The backdrop blur is the "dual filter" (Kawase-style) downsample/upsample scheme from Marius Bjørge's SIGGRAPH 2015
  talk "Bandwidth-Efficient Rendering"; written from the published tap pattern.
- The layout's pass structure (fit sizes bottom-up, grow/shrink top-down, wrap text, then heights) follows the approach
  Clay (nicbarker/clay, zlib) describes; no Clay code was used. Flexbox semantics are from the CSS specification.
- Fonts on the test sheets come from the system (Segoe UI, Yu Gothic) or Bards' Liberation Sans; none are shipped.

### Format converter (`tools/Convert`, `src/Kettle.Core/Formats`)

- No packages added: JSON is System.Text.Json, and PNG uses the BCL's `ZLibStream` (both part of .NET).
- The Unity class-ID table and the reference `type` rules come from Unity's public "YAML class ID reference"
  and Force Text serialization docs, and from Bards' own files. No Unity source was read.
- **Content copied from Unity packages:** a converted project gets the Unity package data files it
  references, converted to Kettle JSON at their `Packages/<name>/...` path. For Bards these are 8 URP default
  materials (`Lit.mat`, `Sprite-Unlit-Default.mat`, ...), `DefaultVolumeProfile.asset` and
  `PostProcessData.asset`, about 50 KB of settings. They come under the package's licence (Unity Companion
  License), so they should be reviewed before the project is published. They could also be replaced by
  Kettle's own built-in defaults. The converter's report lists them.
