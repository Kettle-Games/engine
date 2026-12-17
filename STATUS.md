# Kettle Engine — status

_Last updated: 2026-12-17 (first unattended run, in progress)._

## How to run
```
./build.ps1
dotnet run --project hosts/Sandbox -- --headless --frames 10 --shot docs/status/sandbox-scene.png             # renderer + Bards shaders
dotnet run --project hosts/Sandbox -- --headless --terrain --frames 30 --shot docs/status/sandbox-terrain.png  # real Overworld heightmap
```
(The Bards host comes online at M2; this section will then hold the one command.)

## Milestones
| | State |
|---|---|
| M0 Skeleton | ✅ SDL3 GPU (D3D12) device, offscreen backbuffer, window/headless, PNG screenshots, lit cube |
| M1 Bards compiles | 🔨 compat core done (object model, lifecycle, player loop, coroutines, scenes, Instantiate, math); areas being filled in parallel |
| M2 Bards runs offline | 🔨 YAML reader + asset database ✅ (2713 files round-trip), scene/prefab loader ✅, binary TerrainData reader ✅; importers waiting on the graphics compat area |
| M3 Renderer | 🔨 scene renderer ✅: all 59 Bards/TMP shader passes compile (ShaderLab parser, DXC, URP stand-in includes); forward + cascaded shadows + skybox + depth/opaque copies + transparents + post; terrain mesher (chunk LODs, skirts, holes, dirty regions) |
| M4–M8 | ⏳ |

Renderer with Bards' own Flat Lit and Gradient Sky shaders, cascaded shadows:

![sandbox scene](docs/status/sandbox-scene.png)

Bards' Overworld heightmap (read from the binary `Overworld Terrain.asset`) through the Flat Terrain shader, untextured
and without Bards' atmosphere globals yet:

![sandbox terrain](docs/status/sandbox-terrain.png)

## Packages (all NuGet, permissive)
| Purpose | Package | Version | Licence |
|---|---|---|---|
| Window, input, audio device, GPU (D3D12; Vulkan/Metal later) | ppy.SDL3-CS | 2026.1217.0 | zlib (SDL) / MIT (binding) |
| HLSL → DXIL | Vortice.Dxc (+ Vortice.Dxc.Native) | 3.9.0 | MIT (DXC: NCSA/MIT) |
| Physics | JoltPhysicsSharp | 2.30.0 | MIT |
| Transport | LiteNetLib | 2.1.5 | MIT |
| Images | StbImageSharp / StbImageWriteSharp | 2.30.16 / 1.16.7 | Public domain |
| Bards' deps | MeltySynth 2.4.1, Newtonsoft.Json 13.0.3 | | MIT |

## Decisions
- **Graphics:** SDL3 GPU on D3D12 (DXIL). Its OpenXR integration (`SDL_PROP_GPU_DEVICE_CREATE_XR_*`)
  keeps the XR path (M10) open without a backend switch. Everything renders into an offscreen
  backbuffer that is blitted to the window (or saved to PNG when headless).
- **Bards compiles as `Assembly-CSharp`** (`hosts/Bards/Game`) straight from `C:\Projects\bards\Assets\Scripts`
  (Editor folders excluded) plus `com.kettle.inputicons`, C# 9, defines `UNITY_STANDALONE(_WIN)`,
  `DEVELOPMENT_BUILD`, `DISABLESTEAMWORKS` (Steam later).
- **No play mode:** `Application.isPlaying` is always true and `isEditor` false; `OnValidate` is not
  called at load (as in a Unity build) — the in-game inspector will call it on edits.
