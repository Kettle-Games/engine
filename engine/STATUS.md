# Kettle — status (engine/, branch next)

## Try it

Bards on Kettle, on Windows, from a fresh clone: install the .NET 10 SDK and Visual Studio's C++ build tools, then
from the repository's top folder run

```powershell
.\engine\ports\bards\try-bards.ps1
```

It finds Bards at `C:\Projects\bards` (or takes a folder), only reads it, converts it into
`%LOCALAPPDATA%\Kettle\bards`, builds the game and asks whether to play it or open it in the Studio editor.
Linux and macOS: `./engine/ports/bards/try-bards.sh`. The steps, what you should see and the known gaps:
[ports/bards/TryBards.md](ports/bards/TryBards.md).

**What to try first**
1. Run the command, press **p**, then **Play Offline**. You're in Swell by the caravan and the horse.
2. Walk with WASD and the mouse; **E** at the caravan, then take the lute from its Instruments tab; **M** opens the
   map.
3. Run it again with `-Studio -Reuse` (Linux: `--studio --reuse`): the editor opens on the menu. Click **Scenes ▾**
   at the top left and pick **Overworld**. It opens running.
4. The run pill at the top centre: **Pause · Stop/Play · Step** (F2, Ctrl+P, F3), and under them **Editor | Game**
   (F4). Play puts you in Game (the game's camera, only the pill showing); Editor brings the panels back while it
   runs.
5. While it runs, select something (the caravan, say) and move it: by default that's for this run only. **Save play
   mode edits** at the top of the inspector keeps that object's edits in the scene. At Stop a toast offers **Keep
   them** for the rest. Objects the game made (your bard) are tagged *spawned*, with "spawned at 00:00 by …" in the
   inspector; their edits are for the run only.
6. **Scenes ▾**: **+** opens Menu beside Overworld, **−** takes it out. **C** opens the console: `terrain raise
   "Overworld Terrain" at (112, -200) radius 26 strength 2.5` raises a hill by the spawn, and **Ctrl+Z** takes it
   back out.

Re-checked end to end on Linux on 21 Dec (current `next`), exactly as TryBards.md says: convert (102 s), build
(278 s, 762 files), play (menu, Play Offline into Swell, 0 problems), Studio by script on the converted Bards:
Scenes ▾ → Overworld, Stop and Play, Pause holds the frame and Step moves it by one, Editor | Game and F4, Save play
mode edits on (the scene changes) and off (the run only, offered at Stop, Keep it kept), the spawned bard selected
with its inspector, Menu opened beside it, an object moved to Menu and the move undone. On 20 Dec the same steps ran
on the editor before round 10.

| | |
|---|---|
| ![menu](docs/status/bards/try-menu.jpg) | ![Play Offline](docs/status/bards/try-play.jpg) |
| ![Save play mode edits, running](docs/status/bards/try-studio-save-edits.jpg) | ![the spawned bard's inspector](docs/status/bards/try-studio-spawned.jpg) |
| ![Stop offers what wasn't kept](docs/status/bards/try-studio-keep.jpg) | ![two scenes open](docs/status/bards/try-studio-scenes.jpg) |
| ![a hill raised in Studio](docs/status/bards/try-studio-brush.jpg) | ![the console](docs/status/bards/try-studio-console.jpg) |

**23 Dec, reliability sweep** (after the first PC test's crashes): an error in one frame no longer ends the editor or a
game, whatever ends the editor leaves a report and offers to open again, and 104 new `reliability-*` checks cover
each engine area going wrong. What holds and how to try it: [notes/engine.md](notes/engine.md).

How to check everything: `dotnet build engine/Kettle.slnx && dotnet run --project engine/checks/Kettle.Checks --no-build -- --slow`

From 19 Dec each lane writes its new notes in its own file in [notes/](notes/README.md): [engine](notes/engine.md),
[editor](notes/editor.md), [render](notes/render.md), [net](notes/net.md).

## Platforms: what runs today (audit, 21 Dec)

Meadow is the sample game (in CI). Bards is converted from the user's Unity project, which CI doesn't have, so a
Bards cell is only ✅ where it was built and run by hand. "Mixes" means audio is mixed and checked offline; a
real output device on that platform hasn't been listened to.

| Target | Builds | Starts | Renders | Physics | Audio | Bards |
|---|---|---|---|---|---|---|
| Linux (Vulkan) | ✅ | ✅ | ✅ | ✅ | ✅ mixes | ✅ converted, built and played here (bards-play, a 16-minute soak) |
| Steam Deck (Linux profile) | ✅ | ✅ headless | ✅ | ✅ | ✅ mixes | ✅ played by gamepad here; no real Deck tried |
| Windows (D3D12) | ✅ CI | ✅ CI | ✅ CI (all checks) | ✅ | mixes | `try-bards.ps1` exists; not run in CI |
| macOS (Metal) | ✅ CI, `.app` | ✅ CI | ✅ CI (meadow-metal.png) | ✅ (Jolt universal) | mixes | not built: no Mac here, no Bards in CI |
| iOS (Metal) | ✅ simulator, ad hoc | ✅ 60 frames | ❌ on CI's simulator (its GPU lacks what SDL's Metal needs) | ✅ on the simulator (our Kettle.Jolt.Native.iOS); device NativeAOT waits for Xcode 27 on CI (MT4162) | untested | not built |
| Android (Vulkan) | ✅ CI, arm64 + x64 | ✅ emulator | ✅ emulator | ✅ | untested (emulator has no audio) | not built: Google's SDK host isn't reachable here |
| Quest (Android, arm64) | ✅ CI, arm64 + OpenXR loader (quest-apk) | not tried on a headset | not tried | ✅ (same as Android) | untested | not built |
| Web | ❌ | ❌ | ❌ | ❌ | ❌ | ❌ |

Missing pieces, and whether NuGet has them:
- **Jolt for iOS**: not in JoltPhysics.Native, so we build joltc from the same sources and pack it ourselves
  (`natives/jolt`, Kettle.Jolt.Native.iOS 1.4.0). engine-apple.yml builds and packs it before the checks;
  hosts/PlayerIos references it from `natives/jolt/out/feed`, and Kettle.Physics points Mono's `joltc` at the app itself.
- **A picture on the iOS simulator**: not a package. The simulator's GPU doesn't meet SDL's Metal requirements; a
  real iPhone (needs a signing identity, `KETTLE_IOS_CODESIGN_KEY`) or a newer simulator should.
- **Quest as a headset** (25 Dec): a quest build fetches the Khronos OpenXR loader for Android (1.1.65, pinned by
  SHA-256, `natives/openxr`; the second exception to NuGet only) and carries it with Horizon OS's manifest entries:
  the VR launcher category, head tracking, OpenXR's permissions and broker queries. It opens in the headset, or in a
  flat window when no runtime answers. `quest-apk` (CI's android job) reads the built APK for all of it. Not yet run
  on a real Quest.
- **Web**: SDL has no browser-wasm package (ppy.SDL3-CS has none). Jolt for the browser is ours (`natives/jolt`, Kettle.Jolt.Native.Browser; Physics runs its jobs on one thread there). See docs/Web.md.
- **Bards on macOS, iOS, Android, Quest**: nothing known to be missing in Kettle; not built because the content and
  the toolchains aren't on one machine. A run on the user's Mac or with an Android SDK would settle it.

## Milestone 1 — Foundations ✅ (2026-12-19)

**Works**
- `engine/` has its own build (`Kettle.slnx`, `Directory.Build.props`, versions pinned in `Directory.Packages.props`),
  separate from the old engine's `src/`.
- Layers as projects: `platform/Kettle.Platform`, `runtime/Kettle.Core`, `kernel/Kettle.Kernel`,
  `pipeline/Kettle.Pipeline`, `hosts/Player` (`kettle-player`), `hosts/Editor` (`kettle`), `checks/Kettle.Checks`.
  Each has a `module.json` (name, layer, direct dependencies, checks, size budget).
- Build targets: 8 built-in profiles (windows, linux, steamdeck, macos, ios, android, quest, web) with graphics API,
  shader and texture formats, quality, resolution, packaging, defines and where each can be built. A project stores
  only its overrides (Meadow: steamdeck quality medium, 1280x800). No active target.
- `kettle build --project games/Meadow --target linux` (or `--all`): cooks content through a per-platform
  content-hash cache (XxHash128 of source + settings + cooker version) and publishes `kettle-player` with NativeAOT,
  the target's defines (`KETTLE_STEAMDECK` …) and the game's scripts compiled in; writes `build.json`.
- CI workflow in `ci/engine.yml` (Linux and Windows runners, all checks + target builds); waiting for the
  Coordinator to place it in `.github/workflows/`.
- Threading and ahead-of-time rules decided (PLAN §2).

**Checked** (7 checks, all pass on Linux):
- `layers`: every reference points down the layers; every manifest's `depends` matches its project references.
- `module-sizes`: each assembly within its manifest's budget.
- `project`, `targets`, `content-cache`: project file, profiles and overrides, unknown/not-ready/wrong-OS targets
  refused with a reason, cache keys and per-platform hits.
- `build-two-targets` (slow): Meadow built for linux and steamdeck from one project state; both players are
  ahead-of-time binaries (1.5 MB), report their own target and load the project from their content folder; a second
  build re-imports nothing; no kernel in the player build.
- `budgets` (slow): player 1.5 MB (budget 8 MB), start to exit 2 ms (budget 250 ms).

**Not yet**
- Frame-time and zero-allocation budgets join with the loop (milestone 3). Tracy joins with the loop too.
- The "API a target doesn't have" check needs platform APIs to exist first (milestone 4+).
- Windows and macOS targets build only on their own runners (NativeAOT doesn't cross OSes); not run here.

## Milestone 2 — Kernel and saved files ✅ (2026-12-19)

**Works**
- Data model in `runtime/Kettle.Core/Data`: `Value` (JSON-shaped, numbers keep their text), `ObjectId` (64-bit,
  16 hex), `SceneData`/`ObjectData`/`ComponentData` (several components per type, by index or name).
- Scene format v2 (`SceneFormat`): one block per object, one line per component (one field per line past 120
  columns), refs `{"$ref": id, "path": …}` repaired by path when the id is gone and refreshed on write; versioned
  upgrades step by step, v1 and newer versions refused with a reason. `games/Meadow/scenes/meadow.scene.json`.
- Kernel (`kernel/Kettle.Kernel`): commands with inverses (create, delete, rename, reparent, add/remove component,
  set/clear field, groups), history (undo, redo, checkpoints, back, revert-one with an overlap check), change feed,
  selection/hover/point (in the feed, not the timeline), queries, file commands (create, move, rename, duplicate,
  delete, label; IDs kept; delete reports users) over `kettle.assets.json`, command log `.kettle/session.log`
  (replayed after a crash), recording stream (commands, inputs, seeds), lines posted from other threads.
- Command language (`CommandText`, `kettle do help`): e.g. `set World/Oak.Collider["feet"].size (3, 1, 3)`,
  `create Rock in World with Shape mesh=sphere color=#808080`, `expect get Player.Walker.speed == 6`.
  Unknown lines go back to the host for its own directives.
- `kettle do --project games/Meadow "<line>" …` runs lines on a project and saves.

**Checked** (8 new checks, all 15 pass on Linux):
- `scene-format`: Meadow reads and writes back byte for byte; broken ref and parent repaired by path; stale paths
  refreshed; v1, newer versions and duplicate IDs refused.
- `commands`: 18 lines (every command kind) each apply, undo to the exact text, redo, and survive save + reopen.
- `refusals`: 14 bad lines change nothing; unknown lines are left to the host.
- `groups-and-timeline`: a group is one undo and one feed entry; a refused line cancels the whole group;
  checkpoint/back; revert keeps later changes and refuses when a later change touched the same thing; context
  isn't undoable; `expect`.
- `files`: IDs survive move, rename, delete + undo; scene asset paths follow a move; outside files indexed on open.
- `crash-recovery`: a killed session's edits (incl. a group and an undo) come back from the log and stay undoable.
- `recording`: a recorded session's commands replay to the same scene.
- `posted-lines`: lines posted from another thread apply in order on the main thread.

**Not yet**
- The live game following the feed (the live bridge) is milestone 3.
- Multi-scene editing exists in the workspace but the language edits the active scene only (`open <scene>` switches).
- File watching for outside changes while open: files are reconciled on open for now.

## Milestone 3 — The live scenes ✅ (2026-12-19)

**Works**
- `runtime/Kettle.Core/Live`: `Runtime` owns the live scenes and the loop (Start, FixedUpdate at a fixed step,
  Update, LateUpdate); `LiveScene` (entities, behaviours, spawn/destroy/reparent, live reads and writes, dump, diff
  against saved, seeded `random`); `Entity`; `Behaviour` with Unity's phase names plus `OnFieldChanged` and
  `OnReloaded`; `[Order]`, `[StartupOnly]`, `[LiveOnly]`; `Transform` with Unity's meanings (`localPosition`,
  `localRotation` as Euler degrees and `localScale` saved; `position`, `rotation`, `lossyScale` in world space); `Color`; `Time`; `Game` (Boot, OnSceneLoaded). Public fields are authorable (floats, ints, bools, strings,
  vectors, quaternions, colours, enums, object and component references). Types the runtime doesn't know stay live
  as data. A behaviour that throws is reported once and switched off.
- Live bridge (`kernel/LiveBridge`): every command's deltas go live at once; nothing live reaches the saved data.
- Playback commands: `pause`, `resume`, `step [n]`, `speed x`, `reset <obj>[.<Type>[.<field>]]`, `restart scene`,
  `restart game` (warns about statics the game changed), `bookmark`/`jump` (live moment back, with saved edits made
  since applied), `live <addr>`, `diff`, `frame`. In the feed, never in the undo timeline.
- Deterministic mode (fixed frame length, seeded per-scene random); sectioned background loading.
- `kettle-player --frames N [--deterministic] [--dump state.json]` runs the start scene with the game's scripts
  compiled in ahead of time (Meadow's `Walker` walks to the Oak and back).

**Checked** (7 new checks, all 22 pass on Linux):
- `live-and-saved`: a script's walk changes live only (save writes the same file); a command's change is saved and
  live follows at once (OnFieldChanged runs); create/add/rename/reparent/remove/delete/undo all go live; unknown
  types keep their fields; a spawned object is never saved and `diff` lists it.
- `phases`: Awake for all then OnEnable; Start, FixedUpdate, Update, LateUpdate; `[Order]` first; a thrower stops
  after one report while its neighbours run; enable/disable/destroy.
- `playback`: each playback command, incl. bookmark → jump with later edits applied.
- `deterministic`: 300 frames identical under two different real clocks.
- `sectioned-loading`: 3000 objects in 6 sections while frames keep running; same result as a direct load.
- `loop-allocations` (budget): 0 bytes allocated in 600 frames of 1000 behaviours.
- `frame-time` (budget in Core's `module.json`): ~0.1 ms a frame for 1000 behaviours (budget 1 ms).
- Player: 2.3 MB ahead of time; start to exit 3 ms.

**Not yet**
- Tracy (see QUESTIONS): zones arrive with the renderer.
- Bookmarks remember authorable fields; private fields come back as Awake/Start set them.

## Milestone 4 — Pictures ✅ (2026-12-19)

![Meadow on lavapipe](docs/status/m4-meadow.png)

**Works**
- Platform GPU layer (`platform/Kettle.Platform/Gpu`): SDL3 GPU device (Vulkan on Linux/Deck, D3D12 on Windows,
  Metal later), window or headless (offscreen + lavapipe in the cloud), textures, buffers with per-frame streaming,
  shaders, pipelines, samplers, render passes, read-back and PNG. SDL types stay inside the platform layer.
- Render module (`modules/Render`): `Shape` (built-in meshes: plane, cube, sphere, cylinder, capsule, cone; PBR
  metallic-roughness material), `Light` (directional, point), `Camera`. A render graph (passes declare reads and
  writes; unused passes culled; transient textures made at compile) with a forward pass into HDR and an ACES
  tonemap into sRGB. Lights are π-scaled as in Unity. Pipelines and meshes made at start; drawing allocates nothing.
- Shaders: HLSL (`modules/*/Shaders/*.hlsl`) compiled by DXC to SPIR-V and DXIL through the content cache;
  `kettle build` cooks them into `content/shaders` and the player only loads bytecode.
- `kettle-player --frames N --shot x.png [--size WxH]` renders headless; with no arguments it opens a window.

**Checked** (6 new checks, all 28 pass on Linux):
- `render-graph`, `meshes` (every triangle clockwise from outside, Unity sizes), `shaders` (both bytecodes, a
  broken shader refused).
- `render-meadow`: lavapipe picture matches `checks/golden/meadow.png` exactly (0 pixels off); sky and ground
  probes.
- `render-allocations`: 0 bytes over 60 rendered frames (~4 ms a frame at 640x360 on lavapipe).
- `build-two-targets` now also has the AOT player draw a screenshot from its cooked shaders.

**Sun shadows** (2026-12-19)

![Long sun shadows in the Meadow](docs/status/m4-shadows.png)

- Cascaded shadow maps: up to 4 cascades fitted to slices of the view (mostly logarithmic splits), each a tile of
  one Depth32F atlas drawn by a depth-only pass in the render graph. Cascades are bounding spheres snapped to whole
  texels, so edges don't shimmer as the camera turns. Comparison sampling with a 3×3 filter, slope-scaled depth bias
  plus a normal offset against acne, and a fade at the shadow distance. Casters outside a cascade's box are skipped.
- Settings on the renderer (what quality tiers will set): `ShadowCascades` (0–4), `ShadowResolution`,
  `ShadowDistance`, `ShadowFilter`, `ShadowStrength`. `Light.shadows` / `shadowStrength`, `Shape.castShadows`.
- The platform gained depth-only pipelines, depth bias, viewports and a shadow (comparison) sampler; the graph
  gained fixed-size textures and depth-only passes. Metal: separate HLSL textures and samplers now count when
  storage buffers are placed after them.
- `render-shadows` check: shadows only darken, cover 1–17% of the shot (no acne), open ground unchanged,
  `Light.shadows = false` gives the unshadowed picture; still 0 bytes a frame.

**Models, materials and textures** (2026-12-19)

![Bards' models and the checks' test model](docs/status/m4-models.png)

- `Model` component: a .glb by path, drawn with its own materials. It loads once, then draws without allocating.
  Vertices now carry UVs and tangents (the built-in shapes have them too).
- Materials are glTF's metallic-roughness: base colour, normal, metal-roughness, occlusion and emissive textures,
  and opaque, masked or blended surfaces, single- or double-sided. See-through draws are sorted far to near.
- `Kettle.Render.Import` (editor and build only) reads glTF with SharpGLTF. It mirrors X into Kettle's left-handed
  space, as Unity does, and makes flat normals and tangents where a file has none.
- Builds cook .glb into `.kmodel` (binary, loaded with a few copies) and images into KTX2 (RGBA8 with mips).
  Both keep the source path. Modules register cookers with the pipeline.
- `model-import`: a test .glb written by hand imports with the right materials, winding, flat normals and tangents.
  .kmodel and KTX2 round-trip exactly, and all nine of Bards' .glb models import.
- `render-models`: the picture above, with Bards' models read from a clone and never written. It checks the
  checker texture and the blue glass in a close-up, and that drawing allocates 0 bytes a frame.

**Clustered point and spot lights** (2026-12-19)

![196 point lights and 12 spot lamps on a night square](docs/status/m4-lights.png)

- Forward+: the view is cut into 16×9 screen tiles × 24 exponential depth slices. Each frame, every light's
  bounding sphere is listed in the clusters it touches (on the CPU, into arrays made once), and a surface loops over
  its own cluster's lights only. `SceneRenderer.ClusteredLights = false` shades every light everywhere, for comparing.
- Spot lights (`kind: spot`, Unity's `spotAngle` and `innerSpotAngle`, full angles in degrees) share the point
  lights' list: glTF's cone falloff, culled by the cone's bounding sphere. No spot shadows yet (Bards has no spots).
- `render-lights`: 196 point lights and 12 spots; the clustered picture matches every-light shading exactly (worst
  difference 0), with at most 47 lights in a cluster; 54 ms a frame against 254 ms on lavapipe at 960×540, and 0
  bytes a frame. A lone spot seen from above is full inside its inner angle (204), fading between the angles (90)
  and black outside (0).

**Post-processing volumes** (2026-12-19)

![Valley with Bards' look: bloom, vignette, fog, far blur and a warm grade](docs/status/m4-post.png)

- A `Volume` (global, or a box that fades in over `blendDistance`) with effect components beside it, named as in
  URP: `Tonemapping` (None, Neutral, ACES), `ColorAdjustments`, `WhiteBalance`, `SplitToning`, `Bloom`, `Vignette`,
  `DepthOfField` (Gaussian far blur) and `Fog` (linear, exp, exp²; Unity's RenderSettings fog as an effect). Volumes
  blend by priority and weight at the camera each frame, with no allocation.
- The graph gains bloom (prefilter, 6 halvings, tent upsampling with scatter) and depth of field (half-size circle
  of confusion, separable blur) only while a volume uses them; the composite pass replaces the old tonemap and adds
  a dither, which cleared the banding on the sky.
- `render-post` switches each effect on alone against none: bloom brightens round the glowing block, vignette darkens
  only the corners, fog covers the distance but not the near ground, the far blur softens only the distance,
  saturation −100 is grey, a warmer white balance raises red. Volumes blend (exposure 1 then 3 at half weight is 2;
  a local box is whole inside, half at half its blend distance). 41 ms a frame with everything on, 0 bytes.
- The Meadow golden picture was stored again (the dither changes every pixel a little).

**Quality tiers** (2026-12-19)

![The valley at low, medium (top), high and ultra (bottom)](docs/status/m4-tiers.png)

- `SceneRenderer.Quality`: low (1 shadow cascade, 1 tap, no bloom or blur), medium (2 cascades, 4 bloom levels, blur),
  high (4 cascades, 6 levels; the default) and ultra (2048² cascade tiles to 100 m, 5×5 filter, 7 levels). Setting
  it sets the knobs, which stay public for tuning; the frame's passes change on the next frame.
- The player takes the tier from its target (build.json `quality`: steamdeck, phones and Quest are medium) or
  `--quality`; `kettle render --quality` too.
- `render-quality`: each tier has its passes and draws with 0 bytes a frame (about 40 ms low, 70–90 ms the others
  at 960×540 on lavapipe, which is too noisy to rank them).

**Temporal antialiasing** (2026-12-19)

![Far pillars without (left) and with TAA (right), camera moving, three times bigger](docs/status/m4-taa.png)

- Each frame is drawn a fraction of a pixel off (8 Halton offsets); a `taa` pass blends it into a history kept
  between frames, found again by reprojecting this frame's depth through last frame's camera (nearest depth of the
  3×3, so edges carry their history), sampled with a Catmull-Rom filter and kept inside the colours round each pixel
  now (mean ± 1.25 deviations, within their range). Medium and up turn it on; `SceneRenderer.TemporalAntialiasing`.
- `render-taa`: against a 4×4 supersampled picture, the jagged edges come 37% closer standing still and 18% closer
  with the camera sliding; 0 bytes a frame.

**Render scale and FSR 1** (2026-12-19)

![Full size, stretched from 2/3 size, and FSR from 2/3 size](docs/status/m4-fsr.png)

- `SceneRenderer.RenderScale` (0.5 to 1) draws the scene, TAA, bloom, blur and the composite smaller; AMD FSR 1 brings
  the picture to the output (EASU, then RCAS sharpening and the dither), and the UI is drawn at full size after.
  EASU and RCAS are ported from AMD's MIT-licensed `ffx_fsr1.h` (see THIRD_PARTY). Low draws at 0.67, medium at
  0.77 (FSR's quality and ultra-quality presets); high and ultra at full size.
- `render-fsr`: at 643×362 for 960×540, FSR is closer to the full-size picture than stretching the same small
  picture (0.92 against 0.97 off on average) and as sharp (edges 114% of full size, stretching 76%); 52 ms a frame
  against 84 ms at full size on lavapipe; 0 bytes.

**Tracy** (2026-12-19)

- `Profiler` in the platform layer: zones (`static readonly Zone z = Profiler.Zone("name")`, then
  `using var _ = z.Begin();`), plots and frame marks, through Tracy's C API with the engine's own six bindings. The
  client comes from the Tracy-CSharp package (native only) and loads only with `kettle-player --profile` or
  `KETTLE_PROFILE=1` (the editor too); off, every zone is one branch. Shipped players leave the client out (it needs
  glibc 2.38, over SteamOS's budget, and listens on a port): build with `KETTLE_PROFILE_BUILD=1` to keep it.
- Zones: the game frame, FixedUpdate, Update, LateUpdate, systems, render prepare, every render-graph pass by name,
  the passes and present; plots for draws, point lights and shadow draws; a frame mark after each presented frame.
- `profiler`: 0 bytes a frame off and on, and the client listens for Tracy's viewer (port 8086). Use a Tracy
  viewer of the same version (0.13.x). No client for macOS, iOS or Android in the package yet.

**Skinned meshes** (render lane, 2026-12-19)

![CesiumMan walking: three moments of the walk, and the model in its own pose behind](docs/status/render/skinned-cesium.png)

![SimpleSkin at rest and bent by its Animator](docs/status/render/skinned-simple.png)

- GPU skinning, up to four bones a vertex. A skinned mesh keeps its vertex buffer and adds a storage buffer of bone
  indices (16-bit) and weights, read in the vertex shader by vertex index; each frame every skinned draw's bones
  (inverse bind × the bone's world) go into one palette, streamed with the frame's uploads. Skinned lit and shadow
  pipelines (`lit-skinned`, `shadow-skinned`, sharing `skin.hlsli`) are made at start with the others. Culling uses
  the bind-pose sphere carried by every bone, so a bent mesh is never culled wrongly. Nothing allocates a frame.
- `SkinnedMeshRenderer`, Unity's shape: `sharedMesh`, `bones`, `rootBone`, `BakeMesh`, plus `quality`,
  `updateWhenOffscreen` kept for scripts. Its own transform is ignored, as in Unity; whatever moves the bone objects
  (the Animator, a script) bends the mesh. Saved form: `model` (a .glb or .kmodel), `mesh` (the node's name, empty for
  the first skinned one), `rootBone`; bones are found by name under the root bone (or the object's topmost parent),
  since arrays of references aren't authorable. A bone that isn't there stays where the model has it.
- Unity's `Mesh` gained `boneWeights`, `bindposes` (row-vector order: the transpose of Unity's printout),
  `BoneWeight`, `GetBoneWeights`/`SetBoneWeights`; weights are normalized and bones past the bind poses dropped.
- glTF import reads `JOINTS_0`/`WEIGHTS_0`, skins (bones by node and by name, inverse binds) and node animations
  (translation, rotation, scale; step, linear, cubic), mirrored into Kettle's space like everything else, and .gltf
  files with embedded buffers. Unnamed nodes are named `node<index>`. `.kmodel` is version 2 (skins and animations);
  version 1 files still read. A `Model` with a skinned mesh draws it in the model's own pose.
- `skin-import`: Khronos' SimpleSkin (CC0) and CesiumMan (CC-BY 4.0) import with their bones, weights summing to 1,
  inverse binds and animation; bending the upper bone by hand moves the top row and leaves the bottom; .kmodel 2
  round-trips; a script mesh's weights reach the renderer. `render-skinned`: an Animator plays SimpleSkin's own clip
  and the strip bends (overlap with its rest pose 0.44); GPU skinning matches `BakeMesh` on the CPU exactly (shared
  pixels 1.000, for the model and for a code mesh); three CesiumMen walk with shadows against a golden picture;
  60 frames of animating and drawing allocate 0 B.

**HDR output** (render lane, 2026-12-19)

![SDR picture beside the HDR10 one shown two stops darker, so its highlights show](docs/status/render/hdr.png)

- HDR10 (BT.2020 + PQ) and scRGB (linear BT.709, 1.0 = 80 nits) swapchains through SDL3's swapchain compositions.
  `SceneRenderer.Hdr` is `Auto` (HDR10 when the window's display has HDR on, else scRGB if offered, else SDR),
  `Off`, `Hdr10` or `ScRgb`; the `KETTLE_HDR` environment variable (off / hdr10 / scrgb) overrides it. Paper white
  and peak come from the display (`PaperWhite`, `PeakBrightness`, `RefreshDisplay()` after a display change).
  Headless picks SDR on Auto. The SDR path is unchanged (same graph, same pictures).
- In HDR the post pass tone maps to the SDR curve's look and scales bright colours by how much more a shoulder to
  the screen's peak keeps than one to paper white: tones under the shoulder are SDR's exactly, highlights reach the
  peak, hues stay SDR's. The UI draws into its own sRGB layer and an encode pass composites it at paper white.
- `render-hdr`: Off presents 8-bit with no encode pass; HDR10 and scRGB decode to the same nits; tones under the
  shoulder match SDR at paper white (worst 1.6/255); highlights pass paper white and stay under peak; the UI sits on
  top; 30 HDR frames allocate 0 B; SDR is the same after HDR.

**Not yet**
- Texture compression (Basis/BC7/ASTC). Morph targets. Metal (milestone 10).
- The window path is written but can't be seen here (no display); it's the same renderer as the shots. HDR on a
  real HDR screen is unseen too (checks decode the HDR frames). FSR doesn't run in HDR (the encode stretches).

## Alongside: consoles and web research ✅ (2026-12-19)

Written answer in [docs/ConsolesAndWeb.md](docs/ConsolesAndWeb.md): consoles yes (NativeAOT + SDL3 ports under
NDA, as private modules); web later (needs a WebGPU back end; SDL3 GPU has none).
Updated 21 Dec for milestone 14 in [docs/Web.md](docs/Web.md): SDL 3.6 (in beta) adds WebGPU to SDL GPU, so Meadow in a
tab is a spike away (WGSL cook, a no-threads mode, SDL and Jolt built with Emscripten); a five-step plan.

## Milestone 5 — Meadow ✅ (2026-12-19)

![Meadow shaped by a script: start, mid-jump, end](docs/status/m5-meadow.png)

`kettle --headless --project games/Meadow --script checks/shape.kcmd` (the script is
[games/Meadow/checks/shape.kcmd](games/Meadow/checks/shape.kcmd)) builds onto the scene by commands while the game
runs (a Hero and a stone; later a taller oak, a lighter ground and a faster Hero), steers the Hero with scripted input
(walks right, walks forward and jumps 1.5 m), and writes the saved scene, three screenshots and three state dumps.
The left picture is the start, the middle is mid-jump, the right is the end with the edits.

**Works**
- `kettle` opens a project and runs it live: compiles the game's scripts in memory (Roslyn) into a collectible load
  context (ready for hot reload), starts the runtime under the kernel's live bridge, and renders. `--headless --script`
  runs at a fixed step and exits at the script's end; without `--headless` the game runs in a window (script first,
  then the keyboard).
- Scripts (`.kcmd`): every line is a command-language line, plus host lines `frames N`, `hold NAME [VALUE]`,
  `release NAME|all`, `press NAME`, `shot FILE`, `dump FILE`. Stops at the first refused line (exit 1).
- `Input` with Unity's names (`GetAxis`, `GetButton`, `GetButtonDown`, `GetButtonUp`; Horizontal, Vertical, Jump,
  Fire). Fed by the script runner or the keyboard (WASD/arrows, Space, Enter); allocation-free reads.
- `expect QUERY ~= VALUE`: numbers and vectors within 0.001.
- Meadow's `Hero` script: walk, turn to face, jump with gravity, land.
- LF line endings for every engine file on every OS (`engine/.gitattributes`); CI is green on Linux and Windows.

**Checked** (1 new check, all 29 pass on Linux):
- `meadow`: runs the real `kettle` program on a copy of Meadow; every output is written; the saved scene equals the
  script's command lines replayed on a fresh copy with no game running (ids aside), so it holds exactly the commands'
  edits; the Hero's and Walker's movement is in the dumps but not in the file; the saved file reads back unchanged and
  the live scene rebuilt from it differs from it nowhere; `kettle-player` reaches only runtime/platform/module
  projects and its AOT program names no kernel, shell, pipeline or compiler type.

**Not yet**
- Scripted input is the host's, not a kernel playback command, so the recorder doesn't capture it yet (milestone 8).
- The window editor can't be seen here (no display); it is the same loop as the headless one plus the keyboard.
- The Hero stands on a fixed ground height; physics comes with milestone 8.

## Milestone 6 — Level shell ✅ (2026-12-19)

![The level shell after scripted clicks: pines, a rock, a lamp and fences placed; Pine2 selected](docs/status/m6-level.png)

`kettle --headless --project games/Meadow --script checks/level.kcmd` opens the level shell and clicks through it:
places pines, a rock, a lamp and fences from the prefab palette, selects a pine, nudges and turns it from the
inspector, plays from a clicked cell, switches shells, erases and undoes, saves. `kettle --project games/Meadow`
(no `--headless`) opens the same shell in a window: left click uses the tool, right or middle drag pans, the wheel
zooms.

**Works**
- UI module (`modules/UI`): a font atlas baked from a system font (stb_truetype, two sizes), a canvas of fills,
  outlines, lines and text with clip rectangles (a steady canvas allocates nothing), and an overlay pass the renderer
  draws over the picture.
- Shells (`shells/Common`, `shells/Level`): the `IShell` contract, immediate-mode widgets, and a `CommandSender` that
  sends every change as a command line from the mouse and keeps the lines. The level shell: top-down orthographic
  view on a snapped grid (0.5, 1 or 2 m), tools (select and drag to move, place, erase, play here), a prefab palette
  from the project's prefab files, a small inspector (name, path, x/z nudges, quarter turns, components and saved
  fields, delete), pause/restart/undo/redo/save, a status line with the last answer.
- Kernel: `place FILE [in OBJ] [at (x, y, z)] [as NAME]` (a prefab's object and children with fresh IDs; a taken
  name gets a number), `play from (x, y, z)` (restart the scene, put the project's player there, run), and the
  `selection` query now answers with paths.
- Project file: `player` (what play-from-here puts down) and `prefabs` (the folder). Meadow has four prefabs: pine,
  rock, fence, lamp (with a point light).
- Platform: sampled textures uploaded from memory (R8 and RGBA), scissor, mouse state.
- Script lines `shell level|none`, `click LABEL`, `click cell X Z`, `click at X Y`, `snapshot FILE`; `frames N` is
  the plan's spelling of `wait N`.

**Checked** (2 new checks, all 31 pass on Linux):
- `ui-canvas`: batches and quad counts, glyph measuring, 0 bytes over 200 steady frames.
- `level-shell`: runs the real program on a copy of Meadow; the kernel state (timeline, selection, saved and live
  scene) is byte-identical before the shell switch, with no shell and with a new level shell; every timeline entry
  came from the mouse; the shell's command lines alone, replayed on a fresh copy, save the same scene; the picture
  shows the dark panels over a top-down view of the ground.

**Not yet**
- Prefab instances don't remember their prefab (editing the prefab doesn't update them): later, with overrides.
- No text fields: the inspector nudges by grid steps and quarter turns; typing values is the command bar's job until
  the Studio shell.
- The shell's own drawing formats a few strings each frame (labels with numbers); the runtime loop and renderer stay
  allocation-free.
- No shadows or outlines in the top-down view; markers are squares at saved positions (live movement isn't marked).


## Milestone 7: hot reload (2026-12-19)

**Works**
- `ScriptHost` (pipeline): compiles the project's scripts in memory into a collectible load context per generation;
  a reload that fails to compile keeps the running code and reports the errors.
- `Runtime.HotSwap(from, to)`: every live behaviour of a script type (and the game object) is replaced by one of
  the new type, with its fields copied by name, its place in the scene, enabled state, start state and order kept;
  references between swapped behaviours are remapped; types that are gone are destroyed; `OnReloaded` runs on the
  new behaviours. Old generations unload (the check waits for the collectible context to be collected).
- Editor: scripts saved while the window is open reload under the running game; script lines `reload` and
  `write FILE <<END … END` (inside the project only).
- Meadow `checks/reload.kcmd`: writes a new script, reloads, adds it to the oak, changes its speed twice (one
  version broken) and checks the oak's turn after each.

**Checked** (2 new checks, all 33 pass on Linux):
- `hot-reload`: three generations in process; fields carried, references remapped, a removed type destroyed, a
  broken generation refused, the old generation's context collected.
- `editor-reload`: the real `kettle` runs `checks/reload.kcmd` on a copy of Meadow.

**Also fixed**: the UI pipeline on D3D12 (vertex inputs must be `TEXCOORDn`), which failed milestone 6 on the Windows
runner; the UI overlay is now made only when a shell is used.

**Not yet**
- Statics start fresh after a reload; no state migration hooks beyond `OnReloaded`.
- Reloading in the shipped player (it has no compiler, by design).

## Milestone 8: physics, input, audio (2026-12-19)

![the hero on a rock, a ball on the ramp](docs/status/m8-physics.png)

**Works**
- Physics module (`modules/Physics`): Jolt behind `Collider` (box, sphere, upright capsule; size, centre, friction,
  bounciness, layer) and `Rigidbody` (mass, gravity, kinematic, drag, continuous; velocity, AddForce/AddTorque with
  Unity's force modes, sleeping). A system steps the world after FixedUpdate and writes dynamic bodies back to their
  transforms; queries with Unity's names: `Physics.Raycast`, `SphereCast`, `CheckSphere`, layer masks and the layer
  collision matrix. The wrapper is main's, trimmed. Steps and queries allocate nothing.
- Audio module (`modules/Audio`): `AudioSource` (clip by path, volume, pitch, loop, play on awake, 3D blend and
  distance; Play, PlayDelayed, PlayScheduled, PlayOneShot, Stop, Pause) and `AudioListener`; WAV clips (8–32-bit, float),
  a software mixer cleaned up from main's, SDL output, and offline rendering in step with the frames for headless
  runs and capture (`--wav` in the player, `wav FILE` in scripts).
- Input module (`modules/Input`): gamepads (SDL's standard layout) and the keyboard feed the standard names; input
  recordings (a small text file of changes) and exact replay; `--record-input`/`--replay-input` in the player.
- Runtime: modules plug into the loop with `IRuntimeSystem` (after each fixed step, at the end of the frame, when a
  command writes a field, when a scene leaves).
- Meadow: the ground and the rock prefab have colliders; the hero stands on whatever is under its feet, steps up
  onto rocks, falls off them, and plays a jump chirp and a landing thud. `checks/physics.kcmd` builds a ramp, a ball
  and a hero live, walks the hero onto a rock, jumps it off, and writes pictures, state and the sound.

**Checked** (8 new checks, all 40 pass on Linux):
- `physics-ball`: a ball dropped on a ramp rolls (spinning) down and rests on the ground, bit for bit the same twice;
  rays, sweeps and overlaps; a command moves a static collider; a disabled collider is gone; teleporting; restart
  rebuilds the bodies; 0 bytes over 200 frames.
- `meadow-physics`: the real `kettle` runs `physics.kcmd`: the hero stands on the rock at 1.525, the ball rests on the
  ground past the ramp, and the recorded sound has the jump starting on the jump's frame and the landing after it.
- `audio-order`, `audio-oneshot`, `audio-wav`, `audio-live`: onsets on the exact sample of the frame asked, in order;
  pitch, volume, loops, stop, 3D falloff; pause and step; WAV round trips; SDL's dummy driver pulls in real time.
- `input-replay`: a recorded run replays into a fresh game bit for bit through its text file; host input is ignored
  during replay; playback allocates nothing.
- The NativeAOT player ships `libjoltc.so` beside it and runs Meadow with physics and sound (2665 KB).

**Not yet**
- Trigger colliders and collision callbacks; mesh and terrain colliders; joints; a character controller.
- Audio buses, filters and stems (milestone 8b's capture wants stems).
- Rebinding input (names are fixed to the standard four plus any a game feeds).

## Milestone 6b: changes and merging (2026-12-19)

**Works**
- Source control in the kernel (`SourceControl`), running the `git` program (no libgit2). The `changes` commands are
  the Changes panel's back end:
  - `changes`: what changed since the last checkpoint, in plain words ("World/Oak: moved, Shape.color changed",
    "added World/Rock"), then other changed files.
  - `changes save ["message"]` (or `save checkpoint`): saves and commits, with a suggested message when none is given.
  - `changes get latest` and `changes share` (pull and push); `changes branch|branches|switch|merge NAME`.
    After a pull, switch or merge, the open scenes catch up through ordinary commands for the objects that changed:
    one undoable step per scene, and the live game follows like any other edit.
  - `changes history <object|object.Type.field|file>`: the checkpoints where it changed, and what it became.
  - `changes restore <object|file> from <checkpoint>`: one undoable edit.
  - `changes setup` registers the merge driver and writes `.gitattributes`/`.gitignore`.
- Kettle's merge driver (`kettle merge-driver`, registered in `.gitattributes` for scenes, prefabs and data files):
  - Objects and components are matched by ID, and each property merges on its own; a conflict happens only when the
    same property of the same object changed on both sides.
  - Deleted on one side and changed on the other is a conflict that keeps the changed object.
  - Other JSON merges by key, and arrays of `$id` objects by ID.
  - Conflicts are data: file, object, path, component, property, base, ours, theirs. `changes conflicts` lists them,
    and `changes resolve <address> ours|theirs` settles them as an undoable edit.
- `kettle new <folder>`: a new project (a camera and a sun), with `.gitattributes` putting images, models and sounds
  in LFS and scenes through the merge driver.
- The file index no longer picks up `.git/` (or `.svn`, `.hg`).

**Checked** (2 new checks, all 42 pass on Linux):
- `scene-merge`: two sides make ten edits, among them:
  - different objects, plus Oak's mesh on one side and its colour on the other (one line of the file, which a line
    merge would call a conflict);
  - a new object on each side, a rename, a delete, and the same change made on both sides.
  - Result: no conflicts, the same scene whichever side is "ours", and it lands in the open scene as one undoable step
    that matches the file byte for byte.
  - A colour changed both ways is one conflict, with base, ours and theirs; delete against change is one more.
  - JSON data merges by key and by `$id`.
- `changes-git`: a real repository, the real `kettle` as the merge driver.
  - A feature branch (mesh, position, new rock) and main (colour, rename) merge with no hand fixes; git commits the
    merge, and the open scene equals the file.
  - Then a rival colour gives one conflict, showing all three values: saving is refused until
    `changes resolve … theirs`, after which `changes save` finishes the merge.
  - Property, object and file history; restoring Oak and then the whole scene from the first checkpoint, each undone.
  - `kettle new` writes LFS rules, and the project loads.

**Not yet**
- The Changes panel itself (milestone 11) and pictures of what changed.
- Restore works on open scenes and prefabs only.
- No merge of moved-vs-moved sibling order beyond "ours, then theirs' new things".
- `share`/`get latest` aren't checked against a remote here (they are plain `git push`/`git pull`).

## Milestone 8b: capture (2026-12-19)

![a camera sweep over a replayed jump, rendered offline](docs/status/m8b-capture.png)

**Works**
- Capture module (`modules/Capture`).
  - **Offline render** of a recorded run: frame by frame at the fixed step, so any size, 1–8× supersampling
    (filtered in linear light), and a cinematic camera.
  - Sound is rendered in lockstep: exactly one frame of samples per picture.
  - Writes the masters: Y4M video, a float WAV and optional PNGs.
  - Writes a manifest: project, commit (marked when there are uncommitted changes), scene, recording (file, SHA-256,
    marks), seed and settings.
  - Checks every output for dropped frames, black frames, A/V sync (samples against pictures), EBU R128 loudness and
    peak. The results go into the manifest; `kettle render` exits 1 if a check fails.
- **Live capture**: async GPU readback (a ring of download buffers polled by fence) feeds a writer thread through
  buffers made at start. It allocates nothing a frame, and drops frames when behind (and counts them). In the window
  editor, F9 starts/stops a capture (into `build/captures/`) and F8 marks a moment.
- **Camera paths** (`kettle-camera 1` text): keys with position, Unity Euler rotation, field of view and focus,
  Catmull-Rom between them.
- **Shot lists** (`kettle-shots 1`): named frame ranges, which can start at a mark in the recording, each with its own
  camera and output.
- **Marks**: F8 while the player records input writes `mark FRAME LABEL` into the recording.
- `kettle render --replay … [--shots …] [--camera …] [--size WxH] [--supersample N] [--layers all|no-ui]
  [--pictures] [--mp4]`. Script lines: `capture start FILE`, `capture stop`, `render replay FILE …`,
  `render shotlist FILE replay FILE …`.
- `--mp4` encodes with an ffmpeg the user installed: H.264 + AAC, or MPEG-4 when there's no x264. ffmpeg runs as an
  outside tool; the engine never ships it.

**Checked** (3 new checks, all 45 pass on Linux):
- `capture-measures`:
  - the loudness filter reproduces BS.1770's published 48 kHz coefficients;
  - EBU Tech 3341's 1 kHz sines at −23 and −33 dBFS measure −23 and −33 LUFS within 0.1 LU, at 48 and 44.1 kHz;
  - Y4M levels and round trip, linear-light supersampling, camera paths, shot lists, recording marks.
- `capture-sync`:
  - a scene flashes white and clicks on frame 31; in the 2× supersampled render, picture 30 is the first bright one
    and the click starts at sample 24000, picture 30's first;
  - PNG masters and the manifest are written;
  - live capture at game pace writes 60/60 frames and allocates 0 bytes a frame.
- `capture-replay` (the real `kettle`):
  - a recording drives the Meadow hero (walk, a marked jump, walk back), and 120 frames render at 320x180 with 2×
    supersampling: every check passes, the jump and landing are heard, and it encodes to H.264/AAC where ffmpeg is
    installed;
  - the same replay renders bit-identical pictures a second time;
  - a shot list gives two outputs, one starting at the mark from an orbit camera;
  - a headless script captures live and then renders the replay.

**Not yet**
- Accumulated motion blur: recordings are frame-indexed, so sub-frame steps need recording time to scale first.
- Layers beyond all and no-ui (UI only, depth); 16-bit PNG/EXR masters; stems per audio bus.
- In-engine encoders (SVT-AV1, hardware H.264/HEVC/AV1, MP4/WebM muxers, FLAC/Opus): none has a NuGet package
  (see `QUESTIONS.md`).
- Photo mode, dolly and focus pulls in the view; focus is stored in camera paths but not drawn (no depth of field
  yet).
- Live capture in the player.

## Milestone 8c: live sessions (2026-12-19)

**Works**
- `kettle serve` holds the project and gives every edit the next number in one shared order. People join with their
  own copy and kernel:
  - an editor window or headless script: `kettle --join host:port --name ada`;
  - an agent or command line: `kettle do --join … --role agent --folders scenes`.
- Edits apply at once where they're made and go to the server. Edits that landed first are slipped in underneath the
  pending ones, so everyone ends in the server's order. The last write to a property wins. An edit that can't apply
  where it lands is refused with a message and taken back from its sender's copy.
- Undo and redo are per person. They take back only that person's latest edit, and are refused, saying who, when
  someone else has since changed the same thing.
- Roles: the first to join (or `--owner`) is the owner, then editors, viewers (no edits) and agents (edits only in
  the folders given).
- Soft locks while dragging or typing: others' edits to a locked object are refused.
- Presence: selection, camera and follow, sent with each `select`.
- People and their edit counts.
- Catching up after being offline: on reconnecting, a client gets the edits it missed and its offline edits are sent
  on top.
- Shells, scripts and the command bar all go through the session once joined (`Kernel.Through`). Saving saves your
  copy, and for owners and editors the shared one. Each person runs their own game: only saved data is shared.
- Script lines `sync` (wait until the server has handled what you sent) and `await N` (wait for edit N).

**Checked** (2 new checks, all 47 pass on Linux):
- `live-sessions` (in one process):
  - three people and two agents; five edits at once (different objects, two properties of one, one property twice),
    and the last write wins for everyone;
  - a viewer is refused, and an agent outside its folders is refused and rolled back;
  - per-person undo: a rename is taken back while the rock stays; an undo is refused because "bo changed the same
    thing since"; bo's undo puts back the colour from before his edit; redo;
  - a locked sun refuses bo's edit; a group is one edit; presence;
  - an agent goes offline, edits, returns and catches up;
  - everyone saves byte-identical files.
- `live-sessions-tcp` (the real programs): `kettle serve`, two headless editors and an agent over TCP, all at once.
  - Two of them set one property at the same moment; there are 11 edits and three per-person undos.
  - The server and all three copies save byte-identical scenes, and each undo removed only its owner's edit.

**Not yet**
- ~~Hard locks through LFS and file commands in a session~~: done by the net lane (checks live-sessions-files and
  live-sessions-lfs-locks; see [notes/net.md](notes/net.md)). `file lock|unlock PATH` takes a real `git lfs lock`,
  and edits to a path someone else holds are refused. Wrong invites are rate-limited per address
  (live-sessions-limit).
- The panels: who's here, their selections and cameras in the view, and following someone (milestone 11; the
  editor lane).
- ~~Encryption and sign-in~~: done in "Live sessions beyond one machine" below.
- ~~`checkpoint`/`back`/`revert` in a session~~: done by the net lane (live-sessions-files).

## Live sessions beyond one machine (8c's "not yet", 2026-12-19)

**Works**
- `kettle serve --listen <addr[:port]>` (or `--any`, or `--secure`): TLS through .NET's `SslStream` (no new library)
  and sign-in by invite. Plain loopback stays as before (names trusted) when no address is given.
  - The server makes a self-signed certificate on first use and keeps it, with the invites, in `.kettle/serve/`
    (git-ignored, owner-only file mode). The first secure run prints an owner's invite.
  - `kettle invite --role owner|editor|viewer|agent [--name n] [--folders a,b]` prints `kettle join <host> <token>`;
    `--list` and `--revoke <id>` manage them, also while the server runs. Only a hash of each secret is stored.
  - A token is `secret.pin`: the pin is part of the certificate's hash, so the client checks it reached the server the
    invite came from (no certificate authority needed). The role, and the name if the invite has one, come from the
    token; what the client claims is ignored. A person can only be resumed by the invite they joined with.
- `kettle join <host[:port]> <token> [--project <copy>] [editor options]` opens your copy joined to the session;
  `kettle do --join <host> --token <t>` for scripts and agents. A plain client to a TLS server fails at once with a hint.
- Reconnecting: both sides beat every 2 s and take 20 s of silence as a dropped link. A dropped client redials by itself
  (0.25 s, doubling to 5 s), the edits it missed come in, and edits made offline go out on top; undo waits for the
  link. A client coming back while the server still thinks its old link is open replaces that link.

**Checked**
- `live-sessions-tls` (real sockets on loopback, through a relay that records the bytes and can cut or freeze the link):
  an owner, an editor and a viewer join by invite, each claiming a different role than the token's and getting the
  token's; a wrong token and a revoked one are turned away; a token pinned to another certificate is refused by the
  client; plain TCP fails the handshake; no edit, name or token is readable in the ~24 KB on the wire; a viewer's edit
  is refused at home and, sent raw, by the server; two clients are cut off while the owner edits and one edits offline,
  both reconnect and catch up to identical scenes; a silent (frozen) link is noticed from the missing beats and
  replaced. Passed 6 runs in a row.
- By hand: `kettle serve --listen 0.0.0.0:7791`, `kettle invite`, `kettle do --join … --token`, and `kettle join`
  with a headless script, against wrong tokens, a wrong pin and a plain client.
- `bards-session` (Bards only, so not on CI): a live-editing session on Bards' converted Overworld over TLS. It runs
  `kettle serve --secure --stats`, two headless Studios (Ada and Bo) and an agent joining by invite, and a third
  Studio (Cy) joining late. See [notes/net.md](notes/net.md).
  - Ada's Stop stops everyone's game; her Play runs everyone's.
  - Save play mode edits starts off (the presser's preference). Ada switches the Old Oak on (Ctrl+L) and moves it:
    everyone sees it, running and in the base.
  - Bo sets the Day Cycle's start hour to 18 and places a flower: both are his run's alone. Stop's "Keep them" then
    shares them with everyone.
  - Bo picks the game's spawned bard from the hierarchy's *spawned* rows.
  - The agent places three rocks by command. It also makes three terrain edits with the new brushes: a mound, a
    paint layer and a stripe of it. Everyone's running terrain follows.
  - Ada's undo takes back her oak and nothing else. Her Pause holds everyone's game, and Step moves it one frame.
  - Ada opens the Menu scene beside the Overworld and moves a rock into it. Everyone's copy and the saved files
    follow.
  - Cy, joining while the game runs, gets the oak and its switch, the rocks and the terrain. Cy switches a rock on and
    scales it, which reaches everyone's base.
  - All five copies (server, Ada, Bo, Cy, the agent) end with byte-identical files, the terrain file included:
    12 edits, none refused.
  - About 110 s. ![](docs/status/bards/session-live-on.png) ![](docs/status/bards/session-live-off.png)
    ![](docs/status/bards/session-agent.png) ![](docs/status/bards/session-terrain.png)
    ![](docs/status/bards/session-late.png)
    ![](docs/status/bards/session-keep.png)
- `live-sessions-scale`: the server holding 21,000 objects, with two editors and an agent presenting every frame,
  dragging, setting fields and placing things for 10 s at 60 fps.
  - A quiet server frame takes 0.1 µs and allocates 0 B.
  - A frame with messages takes about 0.1 ms on average (at most a few ms).
  - Each person sends about 14 KB/s and receives about 45 KB/s.
  - A late joiner whose copy is as the session started is sent the ops since then: 47 KB in about 0.3 s.
  - One whose copy differs asks for everything: 7 MB in about 1 s.
- `kettle share` (also `try-bards.ps1 -Share` / `-Join <link>`): edit together from two machines in one command.
  - It mirrors the project into the session's own copy (`.kettle/share`), serves it over TLS on every address, opens your
    editor in it as the owner, and prints an invite link at this machine's network address.
  - An invite made in the session (Invite by name) names that address too, not the loopback the owner joined by.
  - On converted Bards: the first copy is 1,119 files in 0.4 s, and a second machine joins and syncs in 14 s.
  - `live-sessions-share` runs on Windows CI too: a second copy joins by the printed link, at the machine's network
    address. Run twice, the second time only what changed is copied.
  - How to, with the firewall prompts and what to expect: [ports/bards/TrySession.md](ports/bards/TrySession.md).
- Built Bards for two over 11.5 game minutes (`net-bards-soak`, Bards only): one hosts, one joins by the room code,
  both walk, ride, sing and open the caravan, map and journal. Memory stays flat (live heap +25 KB a game minute
  late in the run; the working set steady at about 0.5 GB) and so does bandwidth (2.0 KB/s one way, 0.7 KB/s the
  other, the same every cycle).
- Scenes opened beside, scenes closed, objects moved between scenes (and undone), and a run's per-object save-edits
  switches, across two peers with a viewer refused, including a peer that drops and comes back mid-run
  (`session-scenes-run`). Opening and closing stay with each person; moves and switches reach every copy.
- Connection trouble (checks `live-sessions-drop`, `live-sessions-sleep` and `live-sessions-host-restart`): a dropped
  link, a sleeping laptop and a host restart each reconnect and catch up by themselves, with no edit lost or made
  twice. The Studio shows what happened as a toast ("Lost the link…", "Back in the session: caught up with 3 edits; 1
  of yours sent", "The host restarted the session…").
  - A restarted host starts a new run of the session (its edits are numbered again). A joiner that comes back from
    the old run starts as a newcomer would.
  - Each person's last edit id is kept in `.kettle/serve/people.json`, so an edit the host took just before stopping
    isn't made twice. It survives a crash too: each edit's id is appended to `people.log`, flushed, before anyone
    hears of the edit (`live-sessions-host-killed`: a `kettle serve` killed outright mid-edit, then restarted).
- Bards' rooms through Steam's relay: a game started with `--steam`, or by Steam itself, sets Steam as every network
  manager's transport. Bards' Host Game then opens a Steam lobby holding a six-letter code, and Join Game finds it by
  that code. Without Steam it plays on with LAN codes and the log says why.
  - The SessionController replacement now goes through the manager's HostRoom, RoomCode and JoinRoom, and shows a
    Steam code when the lobby opens.
  - Checked against the stand-in Steam (`netcode-rooms`). The LAN path is unchanged (`net-bards-room`).
  - Real Steam with two accounts is the user's check: [ports/bards/TrySession.md](ports/bards/TrySession.md#play-through-steam).

**Not yet**
- The joiner needs their own copy of the project (git); the session shares saved scenes, not project files.
- No rate limit on wrong tokens beyond the 128-bit secret; no NAT traversal (forward a port, or use a tunnel/VPN).

## Milestone 9: ship to PC and Deck (2026-12-19)

**Works**
- `kettle build --target linux|steamdeck|windows [--pack]` makes a folder that runs on a clean machine:
  - the program is named after the game (`Meadow`, `Meadow.exe`), with its libraries and cooked content beside it;
  - debug symbols go beside the folder, in `<folder>.symbols`, kept for crash reports, not shipped;
  - `--pack` also makes `Meadow-linux.tar.gz` / `Meadow-windows.zip` holding one `Meadow` folder. Entries are sorted
    and dated, so the same build packs to the same bytes, and the tarball keeps the program's execute bit.
- The build reads every native file it ships (ELF needed libraries and glibc versions, PE imports) and fails when one
  needs a library that is neither in the folder nor part of a clean Windows 10+ or SteamOS. build.json records what
  the folder asks of the system. Today: Linux and Deck need glibc 2.34, libstdc++ and libgcc_s; Windows needs only
  system DLLs, with no Visual C++ runtime.
- The player never writes to its own folder. Its log goes to `player.log` in the per-user folder, the last run's to
  `player-prev.log`. Games get the same folder as `Application.persistentDataPath`: `%LOCALAPPDATA%\Meadow`, or
  `~/.local/share/Meadow`. A crash is logged there.
- Targets have a window setting: the Deck opens fullscreen at the screen's own size (1280x800); desktops open a
  1600x900 window. `--fullscreen` and `--windowed` override it; a project can set `targets.X.window`.
- Borderless fullscreen (22 Dec): F11 or Alt+Enter toggles it on the window's display, in players and in the editor.
  - Players keep the choice in prefs, under Unity's `Screenmanager Fullscreen mode` key, so the next run opens the same
    way. `--fullscreen` and `--windowed` still win, and `Screen.fullScreenMode` changes it live.
  - The editor keeps it in editor.json and also has it in Ctrl K (Fullscreen). It takes `--fullscreen` too.
  - Checked by `window-mode` (the keys, the device's mode, editor.json, Ctrl K) and `window-mode-editor` (F11 in a
    scripted editor run). Headless there's no window, so how it looks on one or more real monitors is for a PC test.
- Script and agent line: `build linux|all [pack] [to DIR]`.

**Checked** (2 new checks; all 49 pass on Linux):
- `binary-needs`: reads SDL3 and Jolt for Windows and Linux from their NuGet packages. Everything they need is the
  system's own, and `vcruntime140.dll`, `libvulkan.so.1` and the like aren't counted as system libraries.
- `ship-clean-folder` takes each archive `build-two-targets` packed and:
  - checks it packs to the same bytes twice;
  - unpacks it into a fresh folder with a space in its path, holding no symbols and no editor code, and makes it
    read-only;
  - runs it from another folder with a bare environment (no .NET, no KETTLE_*, PATH of the system only, a home of its
    own);
  - checks that it plays, draws, writes its log to the per-user folder (twice, so the previous log is kept), and
    leaves its own folder byte for byte unchanged;
  - checks glibc against the player's budget (2.34) and the Deck's window settings.
  On Linux: linux and steamdeck. On Windows CI: windows.
- Also tried by hand as an ordinary user (not root) from a read-only folder: it plays, and the folder can't be
  written.

![Meadow from a clean, read-only folder (steamdeck build)](docs/status/m9-clean-folder-steamdeck.png)

**Not yet**
- Fullscreen on a real Deck screen. The checks run headless, so the window flag is untested on a display.
- ~~A Steam depot upload script and a launch options file~~: done 20 Dec. `kettle.project.json` holds
  `"steam": {"appId", "depot", "libraries"}`, and the converter fills it from Bards' `BuildPipeline/Steam`. Builds carry
  the app id in build.json and Steam's library beside the program. `Builder.Build(..., steam: true)` lays them out in
  `steam/` for Steam's content builder, with app and depot scripts that only preview. Upload steps and launch options
  are in [docs/Steam.md](docs/Steam.md). Checked by `steam-content`.
- Signing the Windows program, and a macOS app bundle (milestone 10).

## Milestone 10: Apple (2026-12-19)

**Works**
- **macOS** (`--target macos`): Meadow as `Meadow.app`.
  - The program and its libraries (SDL, Jolt) are in Contents/MacOS; the game's files and build.json are in
    Contents/Resources.
  - It has an Info.plist (bundle id `games.kettle.meadow` by default), is ad-hoc signed on the build Mac, and its
    symbols (`.dSYM`) are kept beside the folder.
  - `--pack` makes a zip that keeps execute bits.
  - It draws through Metal.
- **Shaders on a Mac**: DXC has no Mac build, so the compiled SPIR-V of the engine's shaders is kept in the
  repository. SPIRV-Cross (Vortice.SpirvCross, MIT) turns it into MSL with SDL's binding layout. `kettle shaders`
  rewrites the kept SPIR-V on Linux or Windows, and the `shaders` check fails when it's stale.
- **iPhone and iPad** (`--target ios`):
  - `hosts/PlayerIos` is the same player program as a .NET for iOS app, compiled ahead of time. SDL runs it through
    UIKit, and the game's files sit at the bundle's top.
  - `kettle build --target ios --simulator` builds for the iOS simulator, signed ad hoc. A device build (`.ipa`)
    needs a signing identity (`KETTLE_IOS_CODESIGN_KEY`); `--all` leaves ios out without one.
  - The newest Xcode on the Mac is used (`KETTLE_XCODE` picks another).
- The player logs its launch arguments. On iOS they now come from the process (they hadn't reached Main).
- Git paths come from git itself (macOS's /var vs /private/var had broken the changes panel).
- Headless capture waits for the GPU instead of dropping frames (Metal's readback is slower than lavapipe's).

**Checked** (macOS CI job, Apple Paravirtual GPU; all checks pass):
- `render-meadow` and `render-allocations` on Metal: 0 bytes a frame, 3.1 ms a frame at 640x360.
- `ship-clean-folder` and `build-two-targets` with Meadow.app (2602 KB program).
- `binary-needs` reads the Mach-O libraries: SDL and Jolt ask macOS for 28 system libraries only.
- `ios-simulator` (new):
  - builds Meadow for the simulator and packs it;
  - checks the app holds Info.plist, build.json, the content and 6 MSL shaders;
  - installs it on a simulated iPhone 17 Pro (iOS 26.2) and plays 60 frames ahead of time from the app.
  On CI's virtual Mac the simulator's Metal is too small for SDL's GPU ("Device does not meet the hardware
  requirements for SDL_GPU Metal"), so the check runs Meadow without a picture there. It does read the picture back
  when the GPU allows it.
- The built Mac app draws `meadow-metal.png` (960x540) in a CI step. The picture is in the `meadow-macos` artifact
  of run 50466451472; this cloud machine can't download artifacts, so it isn't copied here yet.

**Not yet**
- Physics on an iPhone itself: the simulator runs Jolt (our package); the device's NativeAOT build waits for Xcode 27
  on CI (MT4162).
- A picture from an iPhone: it needs a Mac whose simulator has a full Metal GPU, or a device.
- Device builds and Mac notarizing need an Apple developer account and CI secrets.
- Game-written shaders on a Mac need the kept-SPIR-V route too (or Slang later).

## Milestone 11: Studio shell (2026-12-19)

**Works**
- `kettle --shell studio` (or the script line `shell studio`): the whole project in Unity-familiar panels.
  - Hierarchy: a tree with fold arrows, click to select, `+ Object`.
  - Scene view: a 3D view orbiting a pivot (right button, wheel to zoom), on a metre grid. Clicking picks the object
    under the pointer. The selection gets a box and a move gizmo with x, y and z handles plus a ground-plane
    handle. A whole drag is one `set …localPosition` command.
  - Inspector: rename, reparent, and every component's fields: numbers, toggles, vectors as three numbers, text,
    and references shown. You can also remove a component or add one by typing its type, and delete the object.
  - Project window: folders and files. A prefab places at the view's centre, a scene opens, a file deletes.
  - Console: the log, plus a command bar for any command line (sent as `bar`).
  - Changes and History tabs.
  - Keys: ctrl+z, ctrl+shift+z and ctrl+y, ctrl+s, delete.
- Shared by both shells (`shells/Common`):
  - Changes panel: what changed since the last checkpoint, in plain words; a suggested message and Save checkpoint;
    Get latest, Share; the branch; conflicts with mine/theirs buttons.
  - History panel: undo and redo, naming a checkpoint and going back to one, reverting an entry, the timeline (who
    did what; undone entries dimmed), the people in a shared session and their locks, and the selection's history
    across checkpoints.
  - Locks: in a shared session, dragging takes a soft lock (`lock`/`unlock` lines). Others see the object outlined
    with the holder's name, and their drags of it are refused.
- The level shell's right panel now has Inspector, Changes and History tabs.
- Text fields: click to edit with everything selected, type, Enter or a click elsewhere commits, Escape drops the
  edit. Typing comes from the window (SDL text input, turned on only in the editor).
- Script lines `type TEXT`, `key enter|ctrl+z|…`, `drag LABEL by DX DY`, `orbit by DX DY`.
- `kettle pictures --from REV [--to REV]` makes before-and-after pictures of every scene that changed: before.png,
  after.png, and compare.png side by side, with changed objects outlined (amber before, green after). It also
  writes a markdown summary in plain words.
- `ci/pr-pictures.sh` and a `pictures` job in `ci/engine.yml`: on a pull request that changes a game's scenes, one
  comment (updated on each push) says the changes in plain words and links to the run. The pictures are the run's
  `scene-pictures` artifact, and the job summary lists the scenes. No branch is made and CI only reads the code.
  The Coordinator places the job.

**Checked** (4 new checks; all 52 pass on Linux):
- `both-shells` is the proof that both shells edit the same game. `games/Meadow/checks/studio.kcmd` runs in the real
  editor:
  - the level shell places a rock;
  - the studio selects it in the hierarchy, drags its gizmo, renames it in the inspector, types its x and z, adds a
    Collider, places a pine from the project window, makes an object and renames it from the command bar, undoes
    that with ctrl+z, and names a checkpoint;
  - the level shell picks the moved rock on its grid and nudges it.
  Every timeline entry came from a shell. The 18 lines, replayed on a fresh copy, save the same scene. The Changes
  tab lists the changes (the copy is a git repository).
- `shell-locks`: in a shared session, ada's studio drag locks the oak. Bo's level shell sees the lock and its drag is
  refused, saying who holds it. On release there's one move command, the lock is gone and both copies match. Both
  History panels list the move.
- `scene-pictures`: two commits apart (oak moved, rock added), `kettle pictures` writes the plain words, the
  comment's link and three pictures. Before and after differ where things changed (2.7% of the picture). With
  nothing changed it says so.
- `level-shell` still passes with the new tabs.

![The studio shell: hierarchy, scene view with the move gizmo, inspector](docs/status/m11-studio.png)
![The Changes tab in the studio](docs/status/m11-studio-changes.png)
![The level shell's History tab after both shells edited](docs/status/m11-level-history.png)
![kettle pictures: before and after](docs/status/m11-pictures.png)

**Not yet**
- Rotate and scale gizmos; multi-select; dragging in the hierarchy to reparent (the inspector's parent field does it).
- The Changes panel has no picture button yet. The pictures come from `kettle pictures` and pull requests.
- Material and texture previews in the inspector wait for the importers.
- The PR picture job runs only when the Coordinator places it. It's untested against GitHub until then.

Also in this step: `Directory.Build.props` picks this machine's runtime by OS and architecture (osx-arm64 on the
new macOS runner, which had been building for linux-x64).

## Editor lane (branch `editor`, 2026-12-19)

The editor's own work, in the order the user asked for it. Folders: `shells/`, `hosts/Editor/`, `modules/UI/`.

**1. UI scale ✅**
- The UI lays out in points. `UiCanvas.Scale` is pixels per point; the canvas is the window's pixels over it, the
  overlay maps points to the target and scales clip rectangles to pixels. Every number the shells use (rows, pads,
  panel widths) is now a point, so a 150% or 200% display gets the same layout at 1.5× or 2× the pixels.
- Fonts are baked at `points × scale` pixels (the atlas grows past 512 when big sizes need it) and answer every metric
  in points. Glyphs start on whole pixels, so text stays sharp at fractional scales. A new scale re-bakes the font
  once (`ShellHost.SetScale`), never per frame.
- The scale: `--ui-scale auto|1.5|150%`, else `"uiScale"` in the user's `editor.json` (%APPDATA%\Kettle on Windows,
  ~/.config/Kettle on Linux, or the file `KETTLE_EDITOR_SETTINGS` names), else the display's
  (`SDL_GetWindowDisplayScale`). Display-scale, display and pixel-size changes are followed while the window is open
  (moving the window to another monitor re-bakes). Ctrl with +, - or 0 steps the scale by a quarter or goes back to
  the display's, and saves it in `editor.json`. Headless runs read only `--ui-scale`.
- The pointer is mapped from window coordinates to points (`× pixel density ÷ scale`), so it's right on Windows
  (window coordinates are pixels) and on macOS or Wayland (they're points), where it was off before.
- Platform: `GpuDevice.DisplayScale`, `PixelDensity` and `ScaleChanges`, read at window creation and on SDL's
  display-scale, display and pixel-size events (the one change outside the editor's folders).
- Check `ui-scale`: both shells at 1×, 1.5× and 2× on a 1280×720-point canvas: 19 widgets are in the same place in
  points (to a point), text is baked at 15 × scale px and measures the same in points, no text run is cut off or
  wider than its button in any tab, clips stay on the canvas; the settings file reads auto, 1.5 and 150%.

**2. Unity-style scene view controls ✅**
- One camera for both shells (`shells/Common/SceneCamera`), view state only:
  - right-drag looks around (the camera turns where it stands, ¼° a point); with W A S D, and Q E for down and up,
    held it flies (6 m/s, Shift ×3); the wheel while the right button is held sets the fly speed (×1.2 a notch);
  - middle-drag pans (the world stays under the pointer);
  - Alt + left-drag orbits the pivot; Alt + right-drag zooms (right or up is closer);
  - the wheel dollies towards the pivot; F frames the selection (eased over 0.15 s).
  The right and middle buttons are no longer merged (that was why nothing panned). A gesture starts only in the view,
  lasts until its button is let go, and while one runs the tools leave the left button alone.
- The level shell is a perspective scene view now, with its grid, markers and hover cell drawn in perspective; a
  **Top-down** switch in the view's corner brings back the straight-down orthographic grid (right- or middle-drag
  pans, the wheel zooms at the pointer). The studio shell has the same controls and switch.
- The window reads W A S D Q E F, Shift, Alt and Ctrl by scancode, so the controls are where the keys are on any
  layout. Script lines `look|pan|zoom|orbit by DX DY`, `fly KEYS FRAMES`, `wheel N [fly]`, `frame`.
- Check `scene-camera`, in both shells: look keeps the eye and turns 25° for 100 points; W for a second flies the fly
  speed forward, Shift three times that, Q down, W alone nothing; the wheel with the right button changes the speed
  only; a middle-drag keeps the pivot under the pointer; Alt + left-drag orbits at a fixed distance and sends no
  command; Alt + right-drag zooms by e^±0.5 for 100 points; a wheel notch dollies 13%; F centres the oak; top-down
  zooms at the pointer and pans with the right button; a plain click still picks.

**3. Themes as data, and Frost ✅**
- A theme is a file (`*.theme.json`): colours, type (font files tried in order, sizes in points), row, pad, gap,
  margin, panel and control radii, glass (how solid panels are), shadow and motion. A theme names a `base` and changes
  only what differs, so a user theme can be three lines. Built in: **Frost** (the default) and **Dark** (the solid
  docked look from before, pixel for pixel). Chosen with `--theme frost|dark|<file>`, `"theme"` in `editor.json`,
  or the script line `theme`. A theme file edited while the editor runs is read again (a broken edit keeps the theme
  in force and says why); a theme change re-bakes the font once.
- Frost follows docs/EditorLook.md: the game fills the window and the panels float over it 12 pt from the edge and
  from each other; a see-through dark tint (`#141A18` at 64%), 16 pt radius, a soft shadow and a faint highlight on
  the top edge, no hard borders; rounded 10 pt controls; white 13 pt text with a soft shadow; kettle copper `#E8894A`
  for what's selected or on, live green `#6BD39A`, amber for waiting. Inter is used when it's installed (it isn't
  bundled), else Segoe UI or DejaVu Sans.
- The canvas gained rounded fills with a one-pixel smoothed edge (and wide soft edges for shadows), filled quads, and
  text shadows; a steady Frost frame allocates nothing.
- Both shells stay on the small Kettle.UI module.
- Check `editor-themes`: Frost is the default with EditorLook's tokens (copper, live green, 13 pt, 16/10 pt radii,
  floating, glass, shadowed text, 4 pt grid); Dark is solid and docked; a user theme over Frost changes only what it
  names; a bad colour, an out-of-range glass and an unknown theme are refused with the reason; both shells in both
  themes lay out with nothing clipped (Frost's top bar floats, Dark's is docked); 200 Frost frames allocate 0 B.
  `ui-scale` now runs every scale in both themes. `level-shell` and `both-shells` check that the panels darken what's
  under them (solid or glass) instead of expecting a solid dark colour.

Level and studio in Frost at 1× and 2×, and in Dark:

![Level shell, Frost, 1x](docs/status/editor/level-frost-1x.png)
![Studio shell, Frost, 1x](docs/status/editor/studio-frost-1x.png)
![Level shell, Frost, 2x](docs/status/editor/level-frost-2x.png)
![Studio shell, Frost, 2x](docs/status/editor/studio-frost-2x.png)
![Level shell, Dark, 1x](docs/status/editor/level-dark-1x.png)
![Studio shell, Dark, 1x](docs/status/editor/studio-dark-1x.png)

**4. Only what's needed (focus mode).** docs/EditorLook.md's resting state: the world fills the window, and panels
come when the task calls for them.
- A small pill at the top centre holds the live dot (green Live, amber Paused), the shell's name, the play and edit
  buttons (Pause/Resume, Step, Restart, Undo, Redo, Save), a command field (lines go as the command bar's; a query's
  answer comes back as a toast) and the panel switches.
- Level: the tool rail stays on the left; its prefabs show only while Place is the tool. The inspector (with Changes
  and History) slides in from the right when something is selected and slides away when nothing is; the pill's
  Panel switch pins it.
- Studio: the hierarchy slides out when the pointer reaches the window's left edge (and stays while the pointer is
  over it), or pinned from the pill; the inspector slides in on a selection or a chosen file; the project window and
  console open from the pill's Project switch. Escape deselects.
- Every change, whoever made it (mouse, command field, script, agent, disk, peer), is a toast at the bottom in plain
  words ("Oak - position 2, 0, 2 -> 1, 0, 2"), with a dot in the source's colour and an Undo button while it's the
  change undo would take back; undos say "Undid: ...". Refused lines are amber toasts. They fade after 3.5 s. The
  text is written when the change happens, so drawing allocates nothing. Selecting isn't a change, so it's quiet.
- Slides take the theme's motion time (0.15 s), eased.
- The window opens in focus mode; scripts (and `--headless`) keep every panel, since the scripts written before
  this click panel widgets. `--panels focus|all`, `"panels"` in editor.json and the script line `panels` choose.
  Scripted frames now advance a fixed 1/60 s, so slides and toasts move in headless runs.
- A seam for the blur: glass fills (Frost's panels and toasts) mark their vertices with a texture coordinate below
  zero that carries their screen position. Today's shader reads the atlas's white corner there, so they draw as
  before; a shader that samples the render lane's blurred copy there gets frosted glass with no shell changes
  (UiCanvas's "backdrop seam").
- Check `editor-focus`: at rest only the pill and the rail; prefabs only while placing; the inspector slides in on a
  selection and away without one, and the Panel switch pins it; a set is told as object, field, old -> new, and the
  toast's Undo takes it back; selecting makes no toast; a refused line does; toasts fade; the studio's hierarchy at
  the left edge, its inspector on a selection, its project window from the pill, Escape deselects; a steady pill with
  a toast allocates 0 B.

![Level, focus, at rest](docs/status/editor/level-focus-rest.png)
![Level, focus, something selected and a change toast](docs/status/editor/level-focus-selected.png)
![Studio, focus, at rest](docs/status/editor/studio-focus-rest.png)
![Studio, focus, with the hierarchy, project window and inspector open](docs/status/editor/studio-focus-open.png)
![Studio, focus, Dark](docs/status/editor/studio-focus-dark.png)

**5. Gizmos: move, rotate, scale.** The studio's scene view has Unity's three handles.
- W, E and R pick move, rotate and scale (not while the right button is flying the camera), as do the Move, Rotate
  and Scale buttons in the view's corner.
- Rotate is three rings round the world axes; the back half of each is drawn fainter. Dragging a ring turns the
  selection the way the pointer goes round, with Ctrl snapping to 15 degrees, a readout in degrees, and only the ring
  in use shown during the turn. Scale is cubes on the object's own axes plus a middle cube for all three; a readout
  shows the new scale.
- Each drag is one command (`set ...localRotation` / `localScale`) on release, with the soft lock in a shared
  session, as move does. Turns under a turned parent are worked out about the world axis.
- Handles are 80 points long on screen at any distance (they used to shrink when the camera framed close).
- Handles fade in as the pointer comes near the selection and back to a faint trace as it leaves (EditorLook's way
  A), and they are full while dragging. The faint floor (18%) is a choice: see QUESTIONS.md.
- Script line `hover LABEL | at X Y` rests the pointer for 30 frames, so a `shot` shows hover states.
- Check `editor-gizmos`: the handles keep their screen size at 2.5× the distance; they fade with the pointer's
  distance; E, R, W and the view's Move button pick the tool, but W while flying doesn't. A ring dragged right turns y
  only, its front follows the pointer, it's one command, and undo restores it. Ctrl snaps to 15 degrees. Half the x
  handle's length out scales x by 1.5 and nothing else; the middle cube scales all three; `Gizmo.Turned` stays correct
  under a turned parent.
- The Kettle.Shell assembly budget is now 96 KB (it was 64): themes, the camera, focus mode and the gizmos are all
  editor-only code.

![Studio, rotate rings with the pointer near](docs/status/editor/studio-gizmo-rotate.png)
![Studio, scale handles](docs/status/editor/studio-gizmo-scale.png)

**6. Inspector cards.** The studio's inspector follows EditorLook's rules more closely.
- Each component is a card. Click its header to fold it to a one-line summary ("localPosition 0, 0, 0"), click again
  to open it. Transform starts open, as does any card with at most two saved fields.
- A card lists every field its type declares, in the code's order. Fields the file doesn't set show at the code's
  default (dimmer name); fields the file has but the type doesn't know still show. Transform always shows position,
  rotation and scale.
- A copper dot marks a value that differs from the code's default. Clicking it sends `clear`, which puts the default
  back (one undo).
- Hovering a field's name opens a small card beside the inspector with the field's [Tooltip], its default, and its
  last change from the kernel's history ("changed by script just now, was 4").
- A filter field keeps only the fields whose names match.
- Numbers with a [Range] get a bar under them showing where the value sits, with the default marked.
- Check `editor-inspector`: it registers a test behaviour (a tooltip, a range, three fields). Transform shows all
  three fields; declared fields show at their defaults with no dot; a changed value has a dot, and the dot clears it;
  an unregistered behaviour's fields still show; the hover card opens beside the inspector; folding and the filter
  work.

![Studio inspector: cards, changed dots, a field's hover card](docs/status/editor/studio-inspector-cards.png)
![Studio inspector: Transform folded to its summary](docs/status/editor/studio-inspector-folded.png)

**Not yet (editor)**
- Frost's panels don't blur the world under them: the renderer has no blur the overlay can sample (see
  QUESTIONS.md). The tint is a little stronger than the doc's .35 to keep text legible meanwhile, and it doesn't
  darken itself over bright scenes yet.
- The blur itself (the seam is in; the shader side waits for the render lane's blurred copy).
- Gizmos: only way A (hover fade) for now; B (W/E/R pin, Q hides) is half there through the keys, and C (Blender's
  G/R/S with no handles) isn't started. No ghost at the start point or panel fade while dragging yet. The level
  shell still turns with its 90-degree buttons.
- Inspector: no per-card on/off switch (components have no enabled flag in the data yet), no profile header or
  "used by N" (Bards' profiles aren't in yet), no drawn previews (curves, arcs, ramps), and sliders are a display,
  not a drag. The level shell keeps its small inspector.
  Later: the full command bar (search across values, objects and files), pinned panels remembered per workspace,
  Daylight and High Contrast themes.

## Milestone 12: Android and Quest (done on the emulator, 2026-12-19)

**Done** (proved on CI's emulator: `android-emulator` passed in 339 s, run 50504202454; a real phone and the
Quest headset aren't tried yet)
- `android` and `quest` targets are buildable. `hosts/PlayerAndroid` is the same player program as a .NET for
  Android app (Mono ahead-of-time compile), started by SDL's Java activity. The game's files go in the APK's assets
  and are copied out on the first start.
  - android carries arm64 and x64; quest carries arm64 and, since 25 Dec, opens in the headset (see the platform table).
  - APKs are signed with the debug key unless `KETTLE_ANDROID_KEYSTORE` names a real one.
- `android-emulator` check: builds the APK and checks its libraries, shaders and scenes. Then it boots a headless
  emulator (KVM), installs the APK, plays 60 frames with a picture, and reads the picture back. It falls back to no
  picture if the emulator's GPU can't run SDL's.
- CI `android` job (placed by the Coordinator): **green** since the check wakes the emulator and puts its lock
  screen away before playing (the activity had been paused and stopped before its first frame). The APK builds,
  installs, plays Meadow and draws a picture on the emulator.
- This machine can't fetch the Android SDK (Google's host isn't allowed), so the Android C# is compiled here against
  a stub SDK and everything past that is proved on CI.

## Milestone 12b: networking (first of its modules, 2026-12-19)

**Works**
- `modules/Net`: rooms over UDP (LiteNetLib, MIT; its transport, message buffers and room codes come from main). The
  host is the authority and a player owns what it steers.
  - `NetworkSession` hosts or joins. Each machine gets the project's `netPlayer` prefab as its own player, spawned
    by the host with the same IDs everywhere. When a player leaves, the host removes its objects.
  - `NetworkObject` makes an object networked. A scene's own networked objects keep their saved ID.
  - `NetworkTransform`: the owner (or the host) sends the pose; the others follow smoothly.
  - `NetworkBehaviour`: `IsOwner`, `IsServer`, `IsLocalPlayer`, `OwnerClientId`. It has `NetworkVariable<T>`
    fields the host writes and everyone sees, with `OnValueChanged`. `ServerRpc("Name")` runs a method on the host
    (owner only, unless the method is `[AnyoneMayCall]`); `ClientRpc("Name")` runs it everywhere.
  - Offline (no session), the same scripts act as host and owner of everything, so Meadow still plays alone.
- `kettle-player --host [PORT] [--players N] [--until-alone]` and `--join HOST:PORT`. A networked headless run goes
  at the game's pace.
- Meadow: `prefabs/hero.prefab.json` is a player (Hero, NetworkObject, NetworkTransform, NetPlayer). The hero only
  steers for its owner. NetPlayer counts jumps: an RPC to the host, a network variable back to everyone.

**Checked** (2 new checks; all pass on Linux):
- `net-meadow` (the milestone's proof, "two players join Meadow"): three built players as separate processes, a
  host and two players over UDP, each player driven by its own input file. Both join and see three heroes.
  - Player 1 walks right to (6, 1, -3) and player 2 forward to (4, 1, -0.33). The host saw each stop exactly
    there.
  - Player 1's jump and player 2's two jumps are counted by the host and heard on every machine.
- `net-messages`: a host and a player in one process over UDP. It covers joining with the room's objects, scene
  objects with the same ID everywhere, and moves both ways. A move of someone else's object is ignored and an RPC on
  it refused; `[AnyoneMayCall]` goes through with its argument. It also covers a ClientRpc on both machines, a player
  unable to write a variable, and leaving.
  - Moving costs 0 bytes a frame at a game's pace.
- The player is 3611 KB (was 2738 KB), within its budget.

**Not yet** (the rest of 12b)
- ~~Steam relay~~: see "Online play over Steam" below. Room codes in a menu are still to come.
- Prediction and lag compensation. Movement is owner-authoritative, which suits co-op, not competitive play.
- RPCs are called by name; a source generator for typed RPCs (main has one) can come later.
- Nothing of 12b's module list: animation, terrain, the game UI and XR are below.

## Online play over Steam (12b, 2026-12-19)

**Works**
- `modules/Net/Kettle.Net.Steam` (optional part of Net): `SteamTransport`, an `IPeerTransport` over Steam Networking
  Sockets, peer to peer through Steam's relay (virtual port 0), so nobody forwards ports or types an address.
  - Rooms have codes: the host opens a public Steam lobby holding a six-character code (Crockford base 32, as LAN codes
    are typed: case, O/0, I/L/1, U/V, spaces and dashes are forgiven) and its Steam id; a player looks the code up
    worldwide and connects to that Steam id. `--join` also takes a Steam id.
  - The connection key is the first message on a connection; the host drops one with the wrong key. Reliable and
    unreliable messages keep their kind. Received messages are read in place from Steam's buffers: 0 bytes a frame.
  - Behind a small `ISteamNetworking` seam: `SteamworksNetworking` is Steam (Steamworks.NET 2024.8.0, MIT, chosen over
    Facepunch.Steamworks, whose NuGet package is Windows-only, from 2021, and bundles Valve's DLL); `LoopbackSteam` is a
    stand-in Steam in one process (users, lobbies, connections, callbacks only from `RunCallbacks`) for checks.
- `kettle-player --host --steam` / `--join <code or Steam id> --steam`. Steam's library is loaded only then, and only if
  the game ships it: without it the player says "no Steam: Steam's library (steam_api) isn't beside the game".
- `NetworkSession.RoomCode`: the Steam room's code, or for UDP the LAN code of this machine's address and port (the
  player logs it when hosting); `kettle-player --room CODE` joins a LAN room by code.
- NativeAOT: Steamworks.NET reads callbacks with `Marshal.PtrToStructure(ptr, Type)`, which in an AOT build throws for
  structs whose marshalling the compiler didn't see (tested: the connection-status callback does). The binding roots
  the three structs it uses, and a test program confirmed the callback then reads. The player is 4.6 MB (budget 8 MB).

**Checked**
- `net-steam` (against `LoopbackSteam`): a host opens a room; two players find it by code (one typing it loosely) and
  join; a code nobody hosts and a wrong key are refused; moves both ways, an RPC and a variable; 0 bytes a frame while
  moving; a player leaving and the host leaving (the other player is told, the lobby closes).

**Needs a real Steam account to prove** (two machines or accounts, Steam running, the game's app id, its steam_api):
- that lobbies are created, carry their data and are found worldwide by code; that the relay connects two players
  behind NATs; the message layout read in place (offsets come from Steamworks.NET's struct, checked only at compile
  time); persona names; that `SteamAPI.Init` succeeds with the app id; Steam's own ping. The loopback stand-in follows
  Steam's documented behaviour, not Steam.

## Netcode on a bad network (12b, 2026-12-19)

**Works**
- `SimulatedTransport` wraps any transport with a `NetSimulation`: one-way delay, jitter and loss. A lost unreliable
  message is gone; a lost reliable one arrives a resend (one round trip) later, still in order. Pooled: 0 bytes a frame.
  `kettle-player --net-sim 150,5,10` (round trip ms, loss %, jitter ms; each end simulates half the trip).
- `NetworkTransform` interpolates. Poses carry the mover's clock. Followers keep the newest 16 in a ring and play
  `interpolationDelay` (0.1 s) behind the newest, a little faster or slower to hold that, jumping only after a stall,
  never past the newest. A late pose never overrides a newer one. `teleportDistance` (5 m) jumps instead of gliding.
  `smoothing: 0` still means "jump to each pose" and `interpolationDelay: 0` the old easing.
- At rest, the mover sends its last pose once more, reliably, so a lost final packet can't leave someone short of
  where a player stopped.
- Host leaving: each player gets `HostLeft` with the reason ("the host closed the room", or "stopped answering"). The
  room's spawned objects go (their OnNetworkDespawn runs), the scene's own stay, and the machine is its own host again,
  so the game carries on alone or returns to its menu. The player logs "…; playing on alone".
- `WaitJoined` waits for this machine's own player object too (on a lossy link it can come a resend after the welcome).

**Checked**
- `net-lossy` (in one process, real UDP): a host and three players, 150 ms round trip, 5% loss, 10 ms jitter. An RPC's
  round trip takes ~200 ms. Three players walk 4 m/s for a second while calling RPCs. On the host and on a player,
  the others glide (biggest step 0.080 m a frame against 0.067 m of walking) and never step back. Everyone sees each
  player exactly where it stopped. All 16 RPCs and every score arrive though ~13 of ~390 sends are lost. 16 bytes a
  frame for all four machines. When the host leaves, all three players are told, drop the gliders and keep the gate as
  its own host. Passed 5 runs in a row.
- `net-meadow-4` (slow; the Meadow player built ahead of time, as four processes, each with `--net-sim 150,5,10`):
  all join; each walks and jumps (1, 2, 3 times); the host and the first to leave see every hero exactly where it
  stopped, and every machine hears every jump. Passed 7 runs in a row.
- All 94 checks pass on Linux with lavapipe (`--slow`).

**Not yet**
- Host migration: when the host goes, the room ends (cleanly). See QUESTIONS.
- Prediction and lag compensation (movement stays owner-authoritative).

## Milestone 12b: animation (2026-12-19)

**Works**
- `modules/Animation`, carried over from main's Kettle.Animation (it had no Unity in it, so it came over whole):
  - clips with glTF-style tracks (step, linear, cubic spline), curves with wrap modes, easing, and a pool of tweens;
  - a state machine with float, bool and trigger parameters, crossfades, exit times, any-state transitions, 1D
    blend states, clip events and root motion;
  - two-bone IK, and poses to model and skinning matrices.
- New: the `Animator` component, Unity-style. The skeleton is its object and every object under it; their transforms
  when it wakes are the rest pose.
  - A script builds the states through `Controller`, then calls `SetFloat`, `SetBool`, `SetTrigger`, `Play` and
    `CrossFade`.
  - It runs after other scripts' Update, as in Unity. Clip events reach its `Event`.
  - `applyRootMotion` moves the object along its facing instead of playing the movement on the root bone.
- The player and editor register it, so game scripts can use it.

**Checked** (2 new checks; all pass on Linux):
- `animation-clips`: curves, easing, the three track kinds, tweens (delay, loop, cancel, adding during an update),
  the state machine (crossfade on a float, a trigger used up, exit time, events, 4 m of root motion in 2 s) and IK
  (the hand reaches its target, bones keep their length). 2000 frames of all of it allocate 0 bytes.
- `animation-animator`: a saved rig of three objects; the Arm object turns 45° half way through a clip, a clip
  event reaches the Animator's listeners, and a bool moves it to walk. Root motion moves the rig 2 m in a second and
  follows the rig's facing. 300 frames allocate 0 bytes.
- `net-meadow` is now steady: player b starts once player a has joined (numbers go by join order), and both players
  run with fixed frame times (`--deterministic`; they still go at the game's pace). It passed 10 times in a row.
- The player is 3632 KB (was 3611 KB).

**Not yet**
- ~~Skinned meshes~~: the renderer skins on the GPU now (see milestone 4, Skinned meshes); bones are objects the
  Animator moves. glTF animations import as plain keys (`ModelData.Animations`); turning them into clips is the
  converter's (`render-skinned` shows the mapping in a few lines).
- Clips come from code; a saved clip format and glTF import come with the converter (milestone 13).

## Milestone 12b: terrain (2026-12-19)

![terrain](docs/status/12b-terrain.png)

**Works**
- `modules/Terrain`: ground from a heightmap, saved as `*.terrain.json`. The file holds a size, a resolution, a base
  (flat, or a 16-bit raw heightmap beside the file), then layers of sculpt strokes.
  - Strokes are vector data, applied again on load. Each is one line of the file, so two people's strokes merge
    like text.
  - The sculpt maths (raise, lower, smooth, flatten, terrace, roughen, sharpen, relax, grab, clone, erode) come
    from main's Kettle.World.
- The `Terrain` component, Unity-style:
  - `data` names the file; `terrainData` can be set from code; there is `Terrain.activeTerrain`.
  - `SampleHeight` and `SampleNormal` work on the same triangles as the mesh and the collider.
  - It draws in two colours: ground, and rock where slopes are steeper than `steepAngle`.
  - It is solid: it adds a static Collider whose shape is a Jolt heightfield.
  - A sculpted stroke shows, and collides, from the next frame.
- Small hooks in other modules, which terrain is the first to use:
  - the renderer draws meshes made in code (`IDrawsMeshes`, `SceneRenderer.DrawMesh`), uploading again only when a
    mesh's version changes;
  - a Collider can take a shape made in code (`ICollisionShape`).
- The player and editor register the module.

**Checked** (2 new checks; all pass on Linux):
- `terrain-data`:
  - a raise stroke gives exactly the height it should, and flatten reaches its target;
  - smoothing lowers a spike, and a hidden layer's strokes don't apply;
  - the file reads back to the same text and the same heights, one line per stroke;
  - a raw base reads as metres, and the normals lean the right way;
  - sampling 10000 heights and normals allocates 0 bytes.
- `terrain-scene`: a hill in a live scene with physics and the renderer.
  - 40 rays land within 0.5 cm of the sampled height.
  - A ball dropped on the hill's side rolls to its foot without sinking in. Jolt dips it 16 cm for one step when it
    lands at 12 m/s; it rests 5 cm in.
  - A 3 m raise while it runs shows to rays the next frame.
  - The picture has green ground and rock sides; 30 frames with the terrain allocate 0 bytes.
- The player is 3680 KB (was 3632 KB).

**Not yet**
- One mesh per terrain, with no chunks, LODs or culling: fine up to about 257², too heavy for Bards' big terrains.
- The rock edge is jagged, because the colour changes per triangle. Blending needs vertex colours or splat
  textures; terrain paint strokes are kept in the file but not drawn yet.
- Holes, trees and grass scattering, and sculpting from the editor shells (kernel commands for strokes).
- Converting Bards' Unity terrains (milestone 13).

## Milestone 12b: game UI (2026-12-19)

![The game UI's menu over Meadow](docs/status/12b-gameui.png)

**Works**
- `modules/GameUI`: main's UI for a game's menus and HUD. It sits beside the editor's small `UI` module; see
  QUESTIONS.md.
  - The tree is declared in code each frame and kept by the engine: `ui.Begin`, `Label`, `Button`, `TextField`,
    `Image`, `End`.
  - Layout is flex-like: rows and columns, fit, fixed, grow and percent sizes, gaps, alignment, anchoring, wrapping
    and scrolling. It is skipped when nothing changed.
  - Styles come in code or JSON style sheets (with `extends`), with hover, focus and press styles and motion.
  - Focus moves with a pad, the keyboard and the pointer. Text fields have selection and a clipboard.
  - Text comes from any TrueType font, as distance fields, with fallback fonts and kerning.
- Drawing: main's one SDF shader (`gameui.hlsl`: rounded boxes, arcs, lines, shadows, glyphs, images, meshes, clips)
  on the engine's GPU API. Every shape is an instance read from a storage buffer; the menu above is one draw.
  - The platform gained what it needed: vertex storage buffers, instanced draws, premultiplied blending, mirrored
    samplers and row uploads into a texture within a frame (for new glyphs).
- Scripts use it through `GameUi.ui` in `Update`; the frame begins on first use and is laid out at the frame's end.
  The player draws it over the scene, and makes the overlay (font and shader) only once a script uses the UI.
  The mouse, arrows, the runtime's axes, Enter/Fire and Escape drive it.
- Style sheets use source-generated JSON, so they work in the AOT player.

**Checked** (3 new checks; all pass on Linux):
- `gameui-menu`: a centred menu panel with a title, three buttons and a text field.
  - Buttons stretch to the panel and stack with their gap; the title is measured from its font.
  - A pad's down and submit press Options; a mouse click presses Quit; typing, backspace and enter fill the field.
  - A style sheet with `extends`, colours, edges, enums and focus styles reads right.
  - 300 steady frames allocate 0 bytes and don't lay out again.
- `gameui-text`: shaping is cached, kerning applies (AV is narrower than A plus V), wrapping and ellipsis work.
- `gameui-picture`: the menu, declared through the runtime, drawn over Meadow by lavapipe (the picture above).
  Panel, focused and plain buttons and the title's glyphs are checked by pixel; one draw; 0 bytes a frame.

**Not yet**
- Glass has no blurred backdrop (it shows its tint over grey): the engine has no blur chain yet.
- Typing into a text field in the player (the editor's text input isn't turned on for games; it would raise the
  on-screen keyboard on a Deck or a phone).
- The editor compiles and runs games' UI code, but its viewport doesn't draw the game UI yet (the shells' overlay
  holds that slot).
- Shaping with HarfBuzz (see QUESTIONS.md).

## Milestone 12b: XR (2026-12-19)

![Both eyes of the mock headset: the pillar ahead, the right controller in blue, the left in red](docs/status/12b-xr.png)

**Works**
- `platform/Kettle.Platform/Xr`: main's OpenXR slice carried over (the API table, the session's state machine and
  frame loop, controllers through actions with bindings for four controller families, hand tracking).
  - SDL makes the GPU device for the runtime (`new GpuDevice(..., xr: request)`), the session and the swapchains.
    Each eye's picture is blitted into its swapchain image; nothing is allocated per frame.
- `modules/XR`: the `XrOrigin` component (Unity's XR Origin): its `Head`, `LeftHand` and `RightHand` children follow
  the headset. Both eyes are drawn by the ordinary renderer with asymmetric projections. Scripts read `Headset`
  (`isPresent`, `headPosition`, `rightHand.trigger`, `Haptic`). Controllers feed the runtime's input names: the left
  stick is Horizontal/Vertical, the right trigger Fire, A Jump.
- `kettle-player --xr` plays the game in a headset through the system's OpenXR runtime (`--frames N` leaves after
  N frames). CI's Linux job installs Monado for the check (mirrored in `ci/engine.yml`).

**Checked** (3 new checks; all pass on Linux):
- `xr-monado` (slow): the real path. Monado, the open-source OpenXR runtime, runs headless here with a simulated
  headset (`apt install monado-service libopenxr-loader1`; skipped without it). The built player plays Meadow in it
  with `--xr --frames 60`: SDL makes the device, session and swapchains on lavapipe, the session reaches FOCUSED,
  60 frames reach the headset, and the player leaves through STOPPING to EXITING.
- `xr-rig`: OpenXR's axes and rotations against the engine's; asymmetric eye projections land on their angles.
- `xr-session`: a whole session against a mock runtime written in C# for the check (no loader or DLL): the
  session walks to FOCUSED; the frame loop keeps OpenXR's order and every layer is well formed; head and hands
  move the origin's children; trigger, stick and A reach the input names and let go again; haptics reach the
  right hand; leaving walks to EXITING. Both eyes are read back from the swapchain images (the picture above).
  0 bytes a frame.

**Not yet**
- A physical headset: only Monado's simulated one here. Main ran SteamVR and a Quest on Windows; Direct3D 12 and
  Metal paths go through the same SDL calls but are untested from this machine.
- Quest as a standalone headset (Android's OpenXR loader in the APK), passthrough and mixed reality (main had both;
  they come back with the Quest build), hand-tracking gestures in the check.
- Each eye is its own render and submit (four command buffers a frame); one pass per eye in a shared frame is the
  speed-up.

## Milestone 13: Bards moves over — the scene and script converter (in progress, 2026-12-20)

### Bards plays on Kettle (2026-12-20)

Bards' core loop plays in the converted game through Bards' own input: keys and the mouse as the player reads them
(`bards-play`; the steps, the ranked list of what's left and the lanes' notes are in
[notes/engine.md](notes/engine.md)).

![The lute out and the note wheel up behind the caravan](docs/status/m13-bards-play-notes.png)
![The same spot after the day cycle ran through dusk](docs/status/m13-bards-play-dusk.png)
![Inside High Keep's walls at night, the lute on the bard's back](docs/status/m13-bards-play-town.png)
![The built player at High Keep's gate](docs/status/m13-bards-built-gate.png)

**Works**
- **Playing.** E at the caravan's door opens the caravan screen, and a click on an instrument equips it. Holding the
  left button raises it with the note wheel on the Instrument Overlay camera. Moving the mouse round plays its notes
  through Bards' SoundFont synth (35 notes in 4 s, heard in the offline mix). 3 picks a song and starts one of its
  loops, which plays on, and the Stop wedge ends it. Instruments in data assets now bring their world models (the
  screen was empty before).
- **Evening.** The day cycle runs from an hour before sunset into night: the sun turns orange, then the moon's blue
  light takes over, and the ambient goes from dusk violet to night blue.
- **The town.** W with the mouse steering the camera walks the bard through High Keep's gate into the castle town.
  There, Tab listens to The Old Bell's muse, which sings its phrase.
- **Riding** (from 19 Dec): E hitches the caravan to a horse, E mounts it, and W rides with the caravan in tow.
- **Trees.** The converter brings meshes' vertex colours and second and third UV sets, mesh assets named by script
  fields (ScatterField's trees), and materials' GPU-instancing flag. Bards' instanced trees and their leaves now
  draw. ![trees in the built game](docs/status/m13-bards-built-trees.png)
- **Fog.** `TerrainData.heightmapTexture` gives Unity's normalised float heights, so Bards' ground fog reads the
  terrain. The render lane draws it. ![ground fog in the built game](docs/status/m13-bards-built-fog.png)
- **Flat Lit.** Bards' own flat look, through "Bards/Flat Lit" (render lane, `render-flat-lit`):
  ![Flat Lit](docs/status/render/bards-flat-lit.png)
- **Masonry and ivy.** Models drawn with Bards' own shaders now name their materials, so the ruins and the castle
  get their stone blocks and joints, and the ivy draws as foliage (render lane's masonry, `bards-convert`):
  ![the ruins near Swell in the built game](docs/status/m13-bards-built-ruins.png)
- **Two players.** Two built players join by room code through Bards' own menu, and both bards are in the Overworld
  (net lane, `net-bards-room`): ![host](docs/status/net/bards-host.png) ![joiner](docs/status/net/bards-joiner.png)
  They share the ridden horse, the hitched caravan, day and night, songs, names and the journal; the host sends about
  15–20 KB/s per joiner. ![riding, seen by the joiner](docs/status/net/bards-ride-joiner.png)
  More: docs/status/net/bards-{ride,caravan,song}-{host,joiner}.png.
- **Cameras.** A camera's culling mask and clear flags are converted. The Instrument Overlay camera no longer draws
  the world a second time: that was the "sunk second horse" and the "squashed bard".
  ![the horse up close](docs/status/m13-bards-built-horse.png)
- **Faster scene open.** Scenes open about 4× faster: Bards' 21k-object Overworld opens in about 0.1 s in the kernel,
  and the editor's huge-scene check went from 1.1–2.5 s to 0.29 s.
- **Profiled.** The built player times every zone, system and script type in the process with `--stats
  "label@a-b"` and logs a table (ms a frame, worst, calls, bytes a frame). Over a fixed-seed playthrough (100–160
  warm frames each, Linux, software GPU):

  | where | game frame | allocated a frame | mostly |
  |---|---|---|---|
  | walking at spawn | 3.3 ms | 36 KB | horse hair 19 KB, hat 17 KB (meshes reshaped every frame) |
  | riding | 2.7 ms | 17 KB | hat |
  | among the crows | 1.7 ms | 17 KB | hat |
  | the castle town | 1.9 ms | 47 KB + 74 KB in render prepare | horse hair 31 KB, hat 17 KB |

  Re-measured after render's mesh fix (20 Dec): the castle town allocates about 180 B a frame on the main thread,
  and the hat and horse hair allocate nothing. The hat and outfit rebuild once after spawn, not every frame.

  Scripts no longer cost anything for the Unity phases they don't have: 3,561 Transforms and 2,600 colliders had
  each been called three times a frame, about 0.6 ms as timed. `Transform.Find("a/b")` no longer allocates. The
  reshaped meshes and render's bytes are with the render lane. The GPU's own time isn't measured here: the software
  renderer takes 0.7 s a frame. ![the castle town, profiled](docs/status/m13-bards-profile-town.png)
- **Loading the Overworld, timed** (20 Dec). `--stats` now also times each script type's Awake, OnEnable and Start,
  and a scene load's read, build (objects made, saved fields, Awake, OnEnable) and join. The frame Play Offline loads
  the Overworld takes about 1.3 s on Linux. Most of it is Bards' own: HorseRig, BoarRig and CaravanRig build their
  meshes in OnEnable (about 270, 195 and 110 ms), and ItemInventory.Start builds every instrument's model ahead of time
  (about 280 ms; Bards' comment says it does this "with the rest of the loading" in Unity too). The saved fields
  took about 175 ms, 100 of them decoding four big pictures (the world map, the ground, the grass and the road mask)
  one after another. A scene's pictures now decode on workers as it builds (`Runtime.ReadAhead`), which brings the
  saved fields down to about 120 ms. The scene file's read takes about 80 ms.
  The first raycast in the load (HorseRig finds the ground) builds the physics world: 167 mesh colliders and the
  terrain's heightfield. Their Jolt shapes are now made side by side on workers when many objects are built at once
  (`ICollisionShape.PrepareShape`). The load frame went from about 1.3 s to about 1.18 s on this 4-core machine. The world's first drawn frame then loaded all 149 models
  (about 0.5 s in render's gather). The player now reads and parses them on workers while the scene builds
  (`ModelPrefetch`, through the renderer's `ModelLoader`), so that frame only uploads them. Uploading them during the
  load, as Unity's LoadScene does, needs a preload call from render (asked). Since render's `SceneRenderer.Preload`
  landed, the player uploads them as each scene comes in (about 120 ms in the Overworld's load frame). Since render
  streams new meshes with the frame's uploads (7286c5a), the first shown frame after Play Offline takes 21–28 ms of CPU.
  The ≈1.9 s "present" stall that follows is **not** a first-frame cost: on lavapipe the Overworld costs about 0.65 s of
  GPU time a frame, and the headless player waits for the GPU every third frame, so 1.8–1.9 s shows on frames 32,
  35, 38… A hidden warm-up frame drawn before the first shown one (tried: drawn unculled and read back) only moved those
  waits along a frame and added 1.2 s to the load, so it was taken out. Shader pipelines are built on the CPU when
  they're made, which would show in that 21–28 ms.
- **0 stale fields.** The converter leaves out saved values that a script no longer declares (Unity ignores them
  too), and follows `[FormerlySerializedAs]`. bards-play reports 0 problems: no script throws, and no saved field
  is left with nowhere to go.

**Not yet** (from looking and listening; the runs log no `not yet:` line)
- The performance wheels draw as small rings instead of frosted arcs ("Bards/Glass Line"), muses don't glow
  (InspirationGlow and InspirationRing through `Resources.Load<Shader>`), and shaders Kettle doesn't have don't say
  so. All three are with the render lane.
- The map screen's picture (M) is upside down north to south, and it is in Unity too: Bards' world baker flips
  `World Map.png` once too often. Kettle shows it as Unity does; the one-line fix in Bards is in
  [notes/engine.md](notes/engine.md) (Questions), waiting for the user's say-so.
- Compared with Bards' WorldPreview pictures (20 Dec): the roads' flagstones and mossy edges at the spawn, the
  forest road and the castle road match. The water's colour and sparkle match too. The haze is Bards' own morning
  fog (render's notes, "The far mountains"). Two water oddities: the jagged white band at lake shores is fixed
  (render, ca8edf7); the streaks behind Howl Tarn are a 140 m cliff in Bards' own heights, drawn as Bards' shader
  draws it, and the tarn's water has none, stopped or playing.

![Bards' castle town, converted from Overworld.unity and drawn by Kettle](docs/status/m13-overworld.png)

![The whole Overworld from above, to set beside Bards' own map](docs/status/m13-overworld-map.png)

![Bards' main menu, converted from Menu.unity (its scripts not running yet)](docs/status/m13-bards-menu.png)

**Works**
- `kettle convert-unity --from <unity project> --out <folder> [--scene …]` reads a Unity project in place (never
  writes to it) and makes a Kettle project: the build's scenes as `scenes/*.scene.json`, meshes as `models/*.kmodel`,
  terrains as `terrains/*.terrain.json` with a 16-bit raw heightmap, `kettle.project.json` and `convert-report.md`
  (what was brought over, what was left behind and why, which game scripts are on objects).
- New editor-side module `modules/Unity/Kettle.Unity.Import` (layer module-kernel):
  - a reader for Unity's YAML (scenes, prefabs, materials, mesh assets) and for its binary serialized files through
    their type trees (terrain data);
  - a GUID index from the .meta files;
  - prefab instances expanded with their overrides, removed components and parents (nested prefabs too);
  - objects and transforms, with IDs from Unity's file IDs, so converting again changes only what changed;
  - built-in meshes as shapes (Unity's 10×10 plane and its quad made right), mesh assets as models with one material
    per sub-mesh (base colour and map, metallic, smoothness, emission, alpha clip; Bards' leaf colours averaged;
    vertex colours averaged per sub-mesh, as Kettle's vertices have none);
  - lights (directional, point, spot), cameras, box/sphere/capsule colliders, rigidbodies, the scene's fog as a
    global volume, terrains;
  - game scripts kept on their objects as data under their class name, with their fields (numbers, vectors,
    colours, lists, references to objects; assets by path), ready for when the scripts come over.
- The scripts: `convert-unity` rewrites the game's scripts for Kettle into `<out>/scripts/` and writes
  `scripts-report.md`: an inventory of the Unity APIs they use (which Kettle has, under the same name or a
  counterpart), what the rewrite did, and what still doesn't compile, grouped. The rewrite (Roslyn) follows
  [rewrite-rules.json](modules/Unity/Kettle.Unity.Import/rewrite-rules.json): 103 rules, each data with its own
  before/after snippet. Usings by name; then, pass by pass, only names the compiler can't bind against Kettle, matched
  on what it knows (`v.x` → `v.X` only where `v` is a vector), so a game's own names are never touched:
  `Vector3.up` → `Vector3.UnitY`, `.magnitude` → `.Length()`, `.normalized` → `Vector3.NormalizeSafe(v)`,
  `gameObject` → `entity`, `new GameObject(n)` → `scene.Spawn(n)`, `Debug.Log` → `Log.Info`, Unity's message methods
  (`void Update()`) → `protected override`. A few rules change calls that do bind but mean something else in Unity:
  `Vector3.Lerp` and `Quaternion.Slerp` get Unity's clamp, `Time.time` its float.
- Kettle filled the real gaps under Unity's names and meanings (written from Unity's documentation):
  - `Mathf` (all of it Bards uses, SmoothDamp and PerlinNoise included);
  - Unity's PascalCase vector and quaternion statics as C# 14 extension members on System.Numerics:
    `Quaternion.Euler`, `AngleAxis`, `LookRotation`, `FromToRotation`, `Angle`, `RotateTowards`, `Vector3.Angle`,
    `SignedAngle`, `ProjectOnPlane`, `MoveTowards`, `SmoothDamp`, `ClampMagnitude`, and `rotation * vector`;
  - `Transform`: `TransformPoint` and its kin, `SetParent`, a settable `parent`, `root`, `childCount`, `GetChild`,
    `Find`, `IsChildOf`, `LookAt`, `SetPositionAndRotation`;
  - `GetComponentInParent`/`InChildren`, `GetComponentsInChildren`/`InParent` (list and array forms);
  - `OnValidate` (before Awake and after each change to a saved field), `Time.unscaledTime`, `PlayerPrefs`
    (prefs.json in the per-user data folder, saved on a clean quit), `Rigidbody.linearVelocity` (Unity 6's name);
  - field attributes: `[SerializeField]` saves a private field, .NET's `[NonSerialized]` keeps a public one out,
    `[FormerlySerializedAs]` loads old names, and `[Range]`, `[Min]`, `[Tooltip]`, `[Header]`, `[Space]`,
    `[TextArea]`, `[HideInInspector]` describe fields for the inspector; class attributes `[ExecuteAlways]` (a no-op:
    Kettle has no play mode), `[DisallowMultipleComponent]`, `[RequireComponent]`; Unity's `[DefaultExecutionOrder]`
    becomes Kettle's `[Order]`;
  - Unity's small value types: `Color` (now mutable, like Unity's, with `Lerp`, `HSVToRGB`, `linear`/`gamma` and the
    named colours), `Color32`, `Rect`, `Bounds`, `Vector2Int`, `Vector3Int`.
  - meshes and materials made in code: `Mesh` (vertices, normals, UVs, colours, triangles per sub-mesh,
    `RecalculateNormals`/`Bounds`, `CombineMeshes`), `MeshFilter`, `MeshRenderer`, `Material` (`_BaseColor`/`_Color`,
    `_Metallic`, `_Smoothness`, `_EmissionColor` drive the lit shader; other values are kept), `Shader.Find`,
    `PropertyToID` and the `SetGlobal*` values, `MaterialPropertyBlock` and `SetPropertyBlock`. `Renderer` is now
    Unity's base component (of `Shape`, `Model` and `MeshRenderer`: `sharedMaterial`, `material` as an own copy,
    `bounds`, `forceRenderingOff`); the GPU class it named is now `SceneRenderer`. A mesh changed in code is
    rebuilt into the same lists and uploaded again only then. `HideFlags` are kept on objects, behaviours, meshes and
    materials. ![a script-made mesh](docs/status/m13-mesh.png)
  - `new GameObject(name, typeof(A), typeof(B))` → `scene.Spawn(name, typeof(A), typeof(B))`, and
    `AddComponent(Type)`.
  - layers, as in Unity: `entity.layer` (saved on the object as `"layer"`, carried over from Unity's `m_Layer`),
    `LayerMask` (Unity's built-in layer names, `NameToLayer`, `GetMask`; saved as a number), physics queries that
    leave out "Ignore Raycast" by default, `QueryTriggerInteraction`, and the NonAlloc queries Bards uses
    (`RaycastNonAlloc`, `SphereCastNonAlloc`, `BoxCastNonAlloc`, `OverlapSphereNonAlloc`, `OverlapBoxNonAlloc`);
    `Collider.bounds`. The physics layer moved from the collider to the object;
  - `DestroyImmediate` (as Destroy), `Destroy` of a mesh or material (nothing to do), `scene.IsValid()`, `Gizmos`
    (kept but not drawn), `[CreateAssetMenu]`.
  - Unity's UI, made in code as Bards makes its menus and HUD, drawn by the game UI over what it declares in code
    (the GameUI module): `RectTransform` (anchors, pivot, `anchoredPosition`, `sizeDelta`, `offsetMin`/`Max`,
    `rect`, `SetSizeWithCurrentAnchors`; adding one turns the object's Transform into it, as in Unity), `Canvas`
    (screen space, by `sortingOrder`), `CanvasScaler` (constant pixel size, or scaled with the screen against a
    reference resolution), `CanvasGroup` (alpha), `RectMask2D`, `Image` (a colour, or a sprite simple, nine-sliced,
    filled along an axis, with `preserveAspect`), `RawImage`, and TextMesh Pro's `TextMeshProUGUI` (size, colour,
    alignment, wrapping, ellipsis, bold, upper case, margins, auto-size, `GetPreferredValues`; rich-text tags taken
    out), drawn with Kettle's fonts. `Texture2D` (pixels set in code, uploaded after `Apply`) and `Sprite.Create`.
    `using UnityEngine.UI` and `using TMPro` become Kettle.GameUI. Drawing it allocates nothing.
    ![Unity's UI made in code over Meadow](docs/status/m13-ui.png)
  - smaller gaps: `Matrix4x4.TRS`, `Translate`, `Scale`, `Rotate`, `Perspective`, `MultiplyPoint3x4`,
    `MultiplyPoint`, `MultiplyVector`, `m.inverse`, `m.transpose`, `Matrix4x4.identity`; the converter swaps the
    operands of every matrix product (`a * b` → `b * a`, `m *= b` → `m = b * m`), because System.Numerics' matrices
    act on row vectors and Unity's on columns. `Vector3.Slerp`, `Rigidbody.position` and `rotation` (settable),
    `Screen.width`/`height`, `ScriptableObject` (with `CreateInstance`, its messages as overrides), `Resources.Load`
    (a host-set loader; none yet, so Bards' design assets fall back to their code defaults), `AnimationCurve`,
    `Keyframe`, `Gradient` and its keys, and Unity's static `Destroy` / `DestroyImmediate` (with a delay too), so
    static code and ScriptableObjects can call them.
  - the Input System, as Bards uses it (namespace `Kettle.InputSystem`; `using UnityEngine.InputSystem` and its
    sub-namespaces map there, written-out names too): `Keyboard.current` (by `Key` and by name), `Mouse.current`,
    `Gamepad.current`, their controls (`isPressed`, `wasPressedThisFrame`, `ReadValue`), `InputAction` with bindings,
    composites (2D vector / WASD, 1D axis, button with a modifier), overrides and display strings, phases and the
    started/performed/canceled callbacks, `InputActionMap`, `InputActionAsset` read from `.inputactions` files (the
    player loads the project's), `InputActionReference` (the converter turns Unity's reference into
    `"<asset>:<Map>/<Action>"` and copies the asset), `InputSystem.onEvent`/`onDeviceChange`/`AddDevice`. Each leaf
    control is an input slot named by its path (`<Gamepad>/leftStick/x`), so recordings, replays and checks drive
    it like any other input. Nothing allocates a frame.
  - `ProfilerMarker` (`Auto()`, `Begin`/`End`) as a Tracy zone; `Unity.Profiling` maps to Kettle.
  - code with no scene of its own (statics, ScriptableObjects), as Unity has it: `SceneManager` (the active scene,
    `SetActiveScene`, `LoadScene` by name at the start of the next frame, Single or Additive, through a reader the host
    sets; `sceneLoaded`, `sceneUnloaded`, `activeSceneChanged`), Unity's `Scene` is `LiveScene`,
    `[RuntimeInitializeOnLoadMethod]` in Unity's order (the player calls them before its first scene, AfterSceneLoad
    once it's in). In a static method `new GameObject` makes the object in the active scene and `Random` draws from
    its seeded numbers (a behaviour's own code keeps using its scene); `Random.insideUnitCircle`, `insideUnitSphere`,
    `onUnitSphere`, `rotationUniform`. `Camera.main` (the switched-on camera with the highest depth, the one drawn
    from), `allCameras`, `aspect`, `cameraType`, `WorldToScreenPoint`, `farClipPlane`/`nearClipPlane`/`fieldOfView`
    by rule, `GeometryUtility` (frustum planes from a camera or a Unity-style matrix, `TestPlanesAABB`), and sibling
    order (`SetAsFirstSibling`, `SetAsLastSibling`, `SetSiblingIndex`, `GetSiblingIndex`). The player draws the
    active scene.
  - Unity's UI takes input, as Bards' menus need: `EventSystem` (the selection, `SetSelectedGameObject`,
    `IsPointerOverGameObject`), each frame before Update turning the pointer and the pad into hovers, presses, clicks,
    drags and moves on what the canvases drew last frame (topmost raycast target; CanvasGroup `interactable` and
    `blocksRaycasts`; RectMask2D clips); `Selectable` (state tints from its `ColorBlock`, `interactable`,
    `Navigation` automatic/explicit/none with Unity's nearest-in-direction search, held-key repeat), `Button`
    (`onClick`), `Toggle` and `ToggleGroup`, `Slider` (dragged, stepped by left/right, its fill and handle moved);
    `InputSystemUIInputModule.AssignDefaultActions()` (Unity's default UI actions on Kettle's Input System) or the
    game UI's own input without one; `UnityEvent`/`UnityAction`. Layout: `HorizontalLayoutGroup`,
    `VerticalLayoutGroup` (padding, spacing, alignment, child control and force-expand, flexible sizes), `LayoutElement`,
    `ContentSizeFitter`, `RectOffset`, `TextAnchor`. `new GameObject(name) { … }` with an initializer is Kettle's
    `new Entity(name)`, made in the active scene. Nothing allocates a frame.
  - audio, as Bards' synths and voice chat use it: `OnAudioFilterRead(float[], int)` on any behaviour beside an
    `AudioSource` runs on the audio thread with Unity's buffer (interleaved stereo at the mixer's rate), skipped while switched off; with no clip,
    a playing source is a generator (SoundFontSynth's way); a filter that throws is switched off with one warning.
    `AudioSource.clip` is an `AudioClip` (a path still converts to one), `AudioClip.Create` / `SetData` / `GetData`,
    `loadState`, `rolloffMode` (linear and logarithmic), `mute`, `PlayClipAtPoint`, `AudioLowPassFilter` (a resonant
    two-pole low-pass), the static `AudioListener.volume`, and `AudioSettings` (`outputSampleRate`, `dspTime`,
    `GetDSPBufferSize`, `GetConfiguration`, `OnAudioConfigurationChanged`). Nothing allocates a frame.
  - `LineRenderer`, as Bards draws its characters' limbs, the horse's legs and reins and the destination column:
    points in world or object space, `widthCurve` × `widthMultiplier` along the length (`startWidth`/`endWidth`),
    `loop`, facing the camera (`LineAlignment.View`, built once the frame's view is known) or the object's Z, drawn
    lit with its material and property block, casting shadows or not. Its mesh is rebuilt only when the points, width
    or view change, and meshes made in code that change again are now streamed into their buffers with the frame
    (with room to grow) instead of new buffers and a wait: 0 bytes a frame for a line bending every frame.
    `TrailRenderer` exists as a type (Bards only tests for it).
  - smaller names Bards leans on: `RenderSettings` (per scene, as Unity keeps it: Trilight or Flat ambient colours
    light the picture, and its fog, once a script sets `fog`, decides over the fog volumes); `Override(value)` on
    volume settings (Kettle's are plain fields); `Resources.GetBuiltinResource<Mesh>` (Cube, Sphere, Capsule,
    Cylinder, Plane at 10 m, Quad facing -Z); textures on materials, property blocks and shader globals
    (`SetTexture`, `mainTexture`; kept, not yet sampled); `TerrainData.size`, `heightmapResolution`,
    `GetInterpolatedHeight`/`Normal`; `Terrain.activeTerrains`, `GetActiveTerrains`, `GetPosition`; `Application`'s
    `streamingAssetsPath` (the project's StreamingAssets), `targetFrameRate` (the player waits out the frame),
    `Quit`, `quitting`, `focusChanged`, `isEditor`; `Rigidbody.interpolation` (kept); and Unity's static searches
    (`FindFirstObjectByType`, `FindAnyObjectByType`, `FindObjectsByType`, `FindObjectOfType`) over the running game's
    scenes in scene order, from a behaviour or as `Object.Find…`.
  - `ParticleSystem` for Bards' smoke, sparks, dust and weather: Unity's modules as windows onto the system (`main`,
    `emission`, `shape`, `velocityOverLifetime`, `sizeOverLifetime`, `colorOverLifetime`, `rotationOverLifetime`,
    `noise`, `limitVelocityOverLifetime`), `MinMaxCurve` and `MinMaxGradient` (constant, two constants, curve,
    gradient), emission over time, shapes (sphere, hemisphere, cone, box, circle, edge), gravity, drag, value noise,
    local or world simulation, `Play`/`Pause`/`Stop`/`Clear`/`IsAlive`, and `Emit(count)` and `Emit(EmitParams,
    count)`. Random numbers come from the scene's seeded generator. Its `ParticleSystemRenderer` (added with it) draws
    the particles as squares facing the camera (or lying flat), with the material's main texture and colour, unlit and
    blended after the see-through surfaces, fogged, sorted by distance if asked. That is a new billboard pass in the
    renderer (`DrawBillboards`, open to other modules): one vertex buffer streamed each frame. 0 bytes a frame for a
    300-particle plume simulated and drawn.
  - Unity's `Object` as a base: `Kettle.Object` is under objects, behaviours, data made in code, textures, sprites,
    meshes, materials, shaders and terrain data. It carries `name` (a behaviour's renames its object), `hideFlags`,
    `GetInstanceID`, Unity's `if (thing)` (false once destroyed), and the statics: `Destroy`, `DestroyImmediate`,
    `DontDestroyOnLoad`, the searches, and `Instantiate`. The converter writes `UnityEngine.Object` as `Kettle.Object`.
  - `Instantiate` on a live object or behaviour: the object and its children made again (names, layers, switches),
    each behaviour's state copied as Unity's serialisation would (public and `[SerializeField]` fields; lists, arrays
    and `[Serializable]` classes copied, not shared; Kettle's own components also their public settable
    properties), references inside the tree pointing into the copy, then Awake and OnEnable for the lot. With a
    parent (local placement kept, or world with `instantiateInWorldSpace`), or at a position and rotation. On an
    asset: a material, mesh, texture or ScriptableObject of its own (the last gets Awake). A particle system's copy
    has its settings and no particles; a line's its points.
  - Prefabs in script fields (`public GameObject playerPrefab`): the converter writes each prefab a script's field
    names as a Kettle prefab (`prefabs/<its Unity path>.json`, prefabs it names in turn too) and the field as that
    path. Kettle builds the prefab once per runtime as a template object, in a scene of its own that never runs, draws
    or is searched (its fields set, nothing awake, as a Unity prefab asset), and `Instantiate` copies it into the
    active scene. A field typed as a behaviour gets the prefab root's. Bards: its player and flower prefabs.
  - Physics: trigger colliders (`isTrigger`, from Unity's too) are sensor bodies that nothing collides with, riding
    along with their object (beside its solid colliders on one rigidbody); queries see them when asked or by
    `Physics.queriesHitTriggers` (true, as in Unity). `Collider.ClosestPoint` (box, sphere, capsule) and
    `ClosestPointOnBounds`; `Rigidbody.constraints` (frozen axes), `detectCollisions`, `collisionDetectionMode`.
    No OnTriggerEnter/OnCollisionEnter: Bards uses none. Unity's typed colliders `BoxCollider`, `SphereCollider`
    (`radius`), `CapsuleCollider` (`radius`, `height`, `direction`) and `TerrainCollider` (what a terrain adds) are a
    `Collider` with its shape fixed; the converter writes Unity's as the matching type, so `case BoxCollider box:` works.
  - `MeshCollider`: the triangles of a mesh made in code (`sharedMesh = mesh`) or of a collision mesh file
    (`.kcol`: positions and indices, written by the converter once per Unity mesh a MeshCollider names), a static
    surface (rays pass through from behind, as in Unity), or with `convex` its hull (what a moving rigidbody gets).
    Bards' 167 scene mesh colliders (High Keep, Bellow Boardwalk and the other landmarks) come over; 151 are hit by a
    ray dropped on their middle (the other 16 may be open there, an arch or a ring; not looked into yet). A core
    `ITriangleSource` lets physics read Render's
    meshes without depending on it.
  - Coroutines: `StartCoroutine` (runs to the first `yield` at once), `yield return null`, `new WaitForSeconds(s)`
    (game time), another `Coroutine` or an `IEnumerator` (waits for it), `StopCoroutine` by handle or iterator,
    `StopAllCoroutines`. They resume after Update, end with their behaviour or when its object is switched off, keep
    running while it's disabled (as in Unity), and a throw ends only that coroutine. Nothing allocates per frame.
  - Time: `fixedTime`/`fixedTimeAsDouble` (and `time` reads it inside FixedUpdate), a settable `fixedDeltaTime` (the
    runtime's step), `realtimeSinceStartup`/`AsDouble`. `foreach (Transform child in transform)`, settable
    `forward`/`right`/`up`, `TryGetComponent`, `Matrix4x4.GetColumn`/`SetColumn`.
  - The script rewriter makes Unity's implicit vector conversions explicit where the compiler finds one missing
    (`v2 = v3` → `v3.AsVector2()`, `(Vector3)m.GetColumn(3)` → `.AsVector3()`, a Vector3 passed as a Vector4), and
    writes `new Vector3(x, y)` as `new Vector3(x, y, 0)` (Vector4 likewise).
  - The converter brings Unity's UI, audio and lines over: RectTransforms (anchors, pivot, size and the anchored
    position, which RectTransform now saves), Canvas, CanvasGroup, and the UI and TextMesh Pro package scripts, known
    by the class name Unity writes beside them (Image, Button, Toggle, Slider, CanvasScaler, GraphicRaycaster,
    RectMask2D, layout groups, TextMeshProUGUI and TextMeshPro with their text, size, style, alignment and wrapping,
    EventSystem and its input module); AudioSource (its settings, its 2D–3D blend, a WAV clip copied over) and
    AudioListener; LineRenderer (its points, loop, space, width and alignment). A component unticked in Unity is saved
    `"enabled": false`, and loads switched off. Lists and arrays of the field types Kettle saves are saved too
    (`List<string>`, `Vector3[]`, arrays of references), so scripts' list fields come over. `unity-convert-ui` converts a
    made-up menu and checks its layout, texts, buttons and picture; `bards-convert` draws Bards' main menu as converted
    (its title and three buttons, `docs/status/m13-bards-menu.png`). Not yet: sprites (an Image with one draws its
    colour), a Selectable's tint colours, layout padding, a line's colour, material and width curve, world-space
    canvases.
  - Game plugins: a project's `"plugins"` folder holds managed libraries its scripts use. The editor compiles against
    them and loads them beside the scripts; a player build references them. The converter copies a Unity game's own
    (managed DLLs under Assets, editor folders aside: Bards' MeltySynth) and Newtonsoft.Json when the game uses
    Unity's `com.unity.nuget.newtonsoft-json` package. `unity-convert` compiles a small plugin of its own and calls it
    from the yard's script.
- A game's port plan (`games/<Game>/port.json`, `PortPlan`): scripts dropped from the port and hand-written Kettle
  replacements that stand in for a game's script, or add an API from a package Kettle lacks. Kept in this repository,
  never in the game's. Bards' plan drops SoundGym (an IMGUI dev tool); its choices are in QUESTIONS.md ("Bards port
  choices").
- Unity's smaller core names, for Bards (`unity-core`): `Space` for turns and moves, Vector3's four-argument
  `RotateTowards`, `hierarchyCount`, a scene's `GetRootGameObjects`, `JsonUtility` (saved fields as Unity writes them),
  `ColorUtility`, `PropertyAttribute` (a game's own attributes derive from it), `ColorUsage`, `ContextMenu`. The
  window: `Screen.fullScreenMode`, `resolutions` and `SetResolution`, `Cursor.lockState`/`visible` (Locked is SDL's
  relative mouse mode, freed while the window is out of focus), `QualitySettings` (its levels are the renderer's tiers,
  `vSyncCount` the swapchain's present mode) and the clipboard (`GUIUtility.systemCopyBuffer`); the player applies
  them each frame, only when they change. Physics: `ComputePenetration` (one collider against another, each at a
  pose given) and `IgnoreCollision` (per collider pair, checked in Jolt's contact validation).
- The rest of Unity's UI that Bards' screens build (`unity-ui-scroll`, ![mesh and mask](docs/status/m13-ui-mesh-mask.png)):
  `ScrollRect` (the wheel over it, Clamped, scrollbars sized to the view and hidden while all fits), `Scrollbar`
  (dragged, stepped), `GridLayoutGroup`, `TMP_InputField` (typed while focused, with `onValidateInput`,
  `characterLimit`, Enter and Escape; the platform types only while a field has focus, which on a Steam Deck raises its
  keyboard), `MaskableGraphic` with `VertexHelper` (a script's own mesh, as the map trail), `Mask` (its rectangle, or
  a circle when its sprite is a disc), `BaseMeshEffect`, `CanvasRenderer`, `Canvas.willRenderCanvases`,
  `RectTransformUtility`, `TMP_Settings`. The converter brings scroll views, scrollbars, grids, masks and input
  fields over. Not yet: the caret and selection drawn, dragging a scroll view's content, mesh effects on images and
  text.
- Bards' button prompts: Kettle-Games/core's `InputFamilies` and `InputGlyphs` as replacements in the port plan
  (`games/Bards/replacements/`, now in git), on Kettle's input. The pad's make comes from SDL (`Gamepad.make`), and its
  face buttons are named for it ("Cross" on a PlayStation pad). Also: `GetBindingIndexForControl` (rebinding a
  composite part now works), `InputControl.valueType`, `InputActionReference.asset`, `IsFirstLayoutBasedOnSecond`,
  `TerrainData.bounds` and `terrainLayers`, `Microphone` (no devices yet), mixer groups (carried), `isStatic`, and
  `UnityEngine.X` and `TMPro.X` written in full in a file with no usings.
- For Bards (404 scripts, 94k lines; 45 editor scripts aside; SoundGym's 2 dropped): 7,490 rewrites; afterwards 354
  of 405 scripts compile clean against Kettle and 285 errors are left by hand (from 17,906 with the rewrite alone).
  Kettle has 823 of the 1,197 Unity names the scripts use, covering 88% of uses. What's left is mostly other lanes':
  Netcode and Unity Services (session bootstrap, a planned rewrite), render-pipeline hooks, render textures, sprites
  in the world, skinned meshes and volumes. The lists are in [docs/bards-unity-api.md](docs/bards-unity-api.md).
- Roslyn moved to 5.0.0, which reads C# 14 extension members.
- Netcode, closer to Unity's: `OnNetworkSpawn` (before Start) and `OnNetworkDespawn`, `IsSpawned`, `IsHost`, and
  network variables with read and write permissions (`new(0, NetworkVariableReadPermission.Everyone,
  NetworkVariableWritePermission.Owner)`): an owner-written one goes to the host, which checks the writer owns the
  object and passes it on; an owner-read one goes only to the owner. Unity.Collections' fixed strings
  (`FixedString32Bytes` … `FixedString4096Bytes`: UTF-8 in a struct of that size) work in network variables.
- Objects can be switched off, with Unity's meanings: `"active": false` is saved on the object (absent: on);
  `SetActive`, `activeSelf`, `activeInHierarchy`; a switched-off object's behaviours get no Awake until it is first
  switched on, OnEnable/OnDisable run down the hierarchy (reparenting too), they get no phases while off, and the
  renderer skips the subtree. The `active <obj> on|off` command saves it (undo, the live bridge, scene diffs and
  merges follow). The converter now keeps objects switched off in Unity, switched off, instead of leaving them out.
- Bards' two build scenes convert in about 3.5 s: 2,698 objects, 149 models, 1 terrain, 25 prefab instances, 119
  game scripts kept as data.
- Fixed on the way: a Model or Shape drawn by two renderers took the first renderer's mesh indices.

**Checked** (3 new checks):
- `unity-yaml`: the YAML subset (quoted and plain scalars over several lines, flow and block collections, stripped
  objects) and prefab override paths (`m_LocalPosition.x`, `list.Array.size`, `list.Array.data[2].name`).
- `unity-convert`: a made-up Unity project (a sun, a camera, a built-in plane and cube, a mesh asset with two
  sub-meshes and vertex colours, two prefab instances, one recoloured by an override, a script with fields, a
  switched-off object, fog) converts, the Unity files are unchanged, a second conversion gives the same file, and it
  loads and draws: ![made-up yard](docs/status/m13-yard.png)
- `unity-names`: Mathf, the vector and quaternion statics, Transform's helpers, the component lookups, the field
  attributes and PlayerPrefs, against Unity's documented results.
- `unity-rewrite`: every rule rewrites its own before into its after, and the result compiles against Kettle; a
  game's own lowercase `x` and its own `zero()` are left alone.
- `net-messages` now also covers the spawn and despawn callbacks, an owner-written variable (the host can't write it),
  and a fixed string sent in a variable.
- `unity-meshes`: a pyramid made in code with two sub-meshes and vertex colours (normals, bounds, base vertex, the
  average colour per sub-mesh, `CombineMeshes`), materials and shader globals by name and id, and drawn by a
  `MeshFilter` and `MeshRenderer` added by a script: one draw per sub-mesh, the material's red, a property block's
  green over it, `material` as an own copy, a changed mesh uploaded again, `forceRenderingOff`.
- `unity-audio`: a clip-less synth written as Bards writes one (rate read in Awake, Play in Start,
  `OnAudioFilterRead`) sounds at 1 kHz at its amplitude in the offline capture, 0 bytes over 100 frames; mute, a switched-off
  filter and the listener's volume; a clip made with `AudioClip.Create` and `SetData` plays at 440 Hz; linear rolloff gives half at
  the middle of min and max distance, logarithmic 1/6 at 6 m, linear silence past max; a 500 Hz low-pass takes an
  8 kHz tone to 0.001 and keeps 200 Hz; a throwing filter is switched off and the rest plays on; `PlayClipAtPoint`
  plays at its distance and its object goes when the clip ends.
- `unity-lines`: a 0.5 m line 5 m away is 24 pixels thick; a width curve tapers it; a View line still faces a
  camera straight above it, a TransformZ one is edge-on there; object-space points move with the object; the point
  API; a line bending every frame under a moving camera allocates nothing over 60 frames; a destroyed line draws
  nothing. ![a bending line](docs/status/m13-lines.png)
- `unity-odds`: RenderSettings fog paints the ground and goes again when switched off, a red ambient reddens it;
  `Override`; the built-in meshes' sizes and winding; textures kept through copies; TerrainData's Unity names;
  Application's; the static searches (first in scene order, switched-off objects left out unless asked).
- `unity-object`: objects, behaviours and assets share the base, its truth test, names and IDs; Bards' generic
  `DestroyBuilt<T>(ref T) where T : Object` on a behaviour and on data; Instantiate's copy of a crate with a lid, a
  switched-off child and a script (fields, a private one left at its default, a list and a [Serializable] class
  copied, references in and out of the tree, one Awake), placed under a parent or at a position; materials, meshes,
  textures, ScriptableObjects, particle systems and lines copied.
- `unity-prefabs`: a scene whose script holds a flower prefab in two fields (an object and a behaviour) and a
  missing one: the template is read once, lives outside the game's scenes, never wakes, keeps its inner references
  and saves back as its path; Start plants three copies, each awake once with its references into itself, found by
  the searches and drawn, the template not. `bards-convert` checks the flower prefab is written.
- `unity-particles`: 30 a second for a second is 30 particles, levelling off at 60 with 2 s lives; Stop lets them
  finish, Stop-and-clear and `maxParticles`; a 1 m particle 5 m away is 50 pixels; local space moves with its object,
  world space stays; gravity; size and colour over the particle's life; a soft texture; a smoke plume over the meadow
  allocates nothing over 60 frames; a destroyed system draws nothing. ![smoke](docs/status/m13-particles.png)
- `unity-coroutines`: a Composer-style reveal (waits 0.5 s to the frame, runs a nested iterator, waits for a sweep it
  started), stopping by handle, by iterator, all at once, by switching the object off and by destroying; a disabled
  behaviour's coroutines going on; a throwing one reported and ended; the fixed clock and a settable step; real
  time; `foreach` over a transform, setting `forward` and `up`, `TryGetComponent`, matrix columns.
- `unity-rewrite` covers the six vector conversions and the short vector constructors (111 rules).
- `physics-ball` now also covers the NonAlloc queries (each collider once), a collider's world bounds, and layers:
  Ignore Raycast left out by default, masks picking a layer, a script moving an object between layers; and
  triggers (hit by default, passed by Ignore and by queriesHitTriggers off, a ball falling through one, one beside a
  solid on a moving body), closest points, a frozen axis and a body with detectCollisions off; typed colliders (a SphereCollider's radius and a
  CapsuleCollider's height as rays find them, matched by type); mesh colliders (a deck made in code hit from above and
  passed from below, a ball resting on it, the changed mesh set again moving the surface; a convex tent from a
  collision file, solid from the side).
- `unity-convert`'s made-up yard has a convex MeshCollider on its pyramid: kept, its collision file the pyramid's.
  `bards-convert` loads the converted Overworld with physics and drops a ray on every mesh collider.
- `unity-ui`: a HUD built as Bards builds its own (`new GameObject(name, typeof(Canvas), typeof(CanvasScaler))`, then
  RectTransforms parented under it): the scale against a 1280×720 reference, each element's rectangle from its
  anchors and offsets, localPosition and anchoredPosition kept together, preferred text sizes, rich text, and the
  picture above checked by pixel (the panel, the round corner, the bar's fill, the faded group, both texts); 0 bytes
  a frame.
- `active-objects`: the lifecycle of switched-off objects against Unity's order (no Awake while off; OnDisable down
  the hierarchy; OnEnable, not a second Awake, when back on; reparenting under an off object), and the saved member.
  `commands` and `live-and-saved` cover the new command.
- `unity-convert` now also rewrites the made-up project's script, compiles it, loads it in a collectible load context,
  and the converted scene's saved script data runs as that behaviour: the crate turns 45° in a second.
- `bards-convert` (slow; skipped without a Bards clone: `KETTLE_BARDS`, `../bards` or `C:\Projects\bards`): converts
  Bards, leaves its working tree unchanged, props stand on the terrain (median gap 0.01 m), and draws the town and
  the whole world.

**Not yet** (counted in the report)
- Region colours: Bards' terrain shader colours the four regions; Kettle's terrain is grass and rock for now.
- Meshes inside FBX/glTF files, skinned meshes, the Menu scene's 3D slots (built by its scripts at run time); UI
  sprites, Netcode's components (NetworkObject, NetworkManager), TMP_InputField (91 things left behind in all).
- Package scripts Kettle has no counterpart for (Netcode's, URP's camera and light data, TMP_InputField): named by class in the report.
- Bards' own shaders (foliage wind, water, grass, ground fog, god rays) and its run-time builders (GrassField,
  ScatterField, RoadNetwork, GroundDetail): they are game scripts, which come over next.
- The scripts: 4,546 compiler errors are left after the rewrite (see above). The big ones are whole systems (UI,
  materials and shaders, input actions), which come as Kettle grows them, each with a rule where the names differ.

## Play and Stop: what runs while stopped (round 5's S3, runtime side, 2026-12-20)

- **Stopped is Unity's edit mode.** `Runtime.Stop()` turns `Runtime.Playing` off, and `Runtime.Play()` turns it
  back on. Both unload the scenes, and the caller builds them again. While stopped:
  - Engine components (renderers, cameras, lights, UI, colliders, terrain) are on.
  - Game scripts sleep unless they carry `[ExecuteAlways]` or `[ExecuteInEditMode]`. Those get Awake, OnEnable,
    Start, Update and LateUpdate, but no FixedUpdate.
  - There are no physics steps and no coroutines, game time stays at 0, and `Application.isPlaying` is false.
  - `[PlayOnly]` engine components wait for Play: Animator, AudioSource, ParticleSystem, the network objects and
    the XR origin.
  - Render callbacks fire as usual. Bards' rigs, trees, grass, sky and fog are `[ExecuteAlways]`, so the Overworld
    stopped looks as it does when playing; the player only arrives on Play.
  ![the Overworld stopped](docs/status/s3-bards-stopped.png)
- **OnValidate** runs only in the editor (`Runtime.Editing`): as each behaviour loads, then on each edit of its
  fields, sleeping scripts included. A built game never calls it, as in Unity.
- **Play and Stop in the kernel and editor** (`play`, `stop`; kernel `LiveRun.cs`, written by the editor lane) call
  `Runtime.Play()` and `Runtime.Stop()` and build the open scene again, so the editor's stopped state is this one.
  `LiveBridge.Running` reads `Runtime.Playing`.
- **Asset edits while running, Live edit off** (docs/EditorLook.md): `now file "path" ADDRESS value` changes the
  running game's loaded copy of a data asset (an atmosphere profile, say) and not the file or History. Stop and
  Play put back the value from before the first such edit. `file set` on that field (Live edit on) changes the file
  and the running copy, and the file's value becomes the one kept. `Runtime.ChangedForNow(path, field)` tells a
  shell which asset fields are changed for now. Refused while stopped. Checked by `now-file`.
- **Structure edits while running, Live edit off**: `now create|place|delete|rename|active|reparent|add|remove …`
  takes the same words as the plain command. Its objects are found in the running scene, so things made for now can
  be changed again by `#id`, as can their fields with `now #id.Type.field`. Only the running copy changes. Objects
  made for now count as the game's own (they show with Keep). `LiveBridge.NowStructure.Lines(live)` lists each change
  as the plain command that would make it in the scene, IDs included, for Stop's "Keep them" to replay. `create` and
  `place` take an optional `#id` for this. Made and deleted again for now leaves no line, and `keep #id` drops that
  object's lines. Stop or Restart builds a new running scene, so it's all gone. Refused while stopped. Checked by
  `now-structure` (eight kinds of change, gone at Stop, replayed as one undoable step).
  While it runs, an object made for now can be selected by `#id` (the Studio selects what it just placed), and
  `now this…` reaches it; a plain `this…` edit is refused, since the scene hasn't got it. Stop drops it from the
  selection.
- **Play starts the statics over** (Unity's domain reload; Bards' editor settings keep it on): `Runtime.FreshStatics`,
  set by the editor's session to `ScriptHost.Fresh`, loads the same compiled scripts into a new collectible context
  and hot-swaps the scene onto it before Boot, so nothing a stopped or earlier run left in a static carries into Play
  (Bards' offline spawner keeps its player in a static: before this, the second Play had no bard). Checked by
  `fresh-statics` (three Plays, one spawn each, every old context collected).
- **Queries for checks**: `memory` (bytes allocated so far, main thread and all, and GC counts), `memory zones` and
  `memory zones?` (each profiler zone's time and bytes since), `memory types` and `memory types?` (allocated types,
  sampled by the runtime's GC events), and `live file "path" ADDRESS` (an asset field as the running game has it).
- **No allocations a frame in the running Overworld** (the game's frame zone: 64 B in 600 frames, Bards' own
  `FindObjectsByType` every 5 s). Found and fixed on the way:
  - .NET's `List.Sort(IComparer)` wraps the comparer in a new delegate each call (Mono doesn't, so Bards keeps
    comparers to sort each frame for nothing). The converter sends those calls to `Kettle.Sorting.Sort`, which makes
    the delegate once per comparer (a "bound" member rule).
  - A `foreach` over a list seen as `IReadOnlyList<T>`/`IList<T>` boxes its enumerator (in Unity too). The converter
    wraps the list in `Kettle.Lists.Each(…)`, an indexed struct enumerator (40 loops in Bards).
  - `InputAction.controls`, `bindings` and `InputControl.allControls` are `ReadOnlyArray<T>` (a struct enumerator), as
    in Unity's Input System. `Terrain.activeTerrains` keeps one array until the terrains change.
  - `GetComponents`, `GetComponentsInChildren` and `GetComponentsInParent` into a list now clear it first, as Unity's
    do. They appended before, so a list refreshed twice a second (Bards' proximity volume) grew without end.
- **`bards-studio-run`** (slow; skipped without a converted Bards): the editor's Studio on the converted Overworld,
  headless, driven through its own widgets (Focus panels). Stopped and Play's first frames look the same; Play spawns
  the bard; Live edit on, the horse's back speed reaches its file and a tree's place the scene; Live edit off, the
  tree's place and the Day Cycle's start hour last until Stop, which puts them back, and "Keep them" keeps the tree
  as one undo step; with Live edit off a prefab placed from the Library lasts until Stop too (the editor lane's
  `now place`); the game's frame allocates nothing (64 B in 600 frames: Bards' own scan). Passes. Pictures:

  ![The Studio running at the spawn](docs/status/bards/studio-running.png)
  ![Stopped with the run's changes offered back](docs/status/bards/studio-stopped-offer.png)

- **Terrain meshes** count each side's triangles before building, so the flat and steep lists grow once to their
  size instead of doubling their way there (render's ask). The meshes are unchanged.
- **Checked:** `runtime-stopped`. By hand: the converted Overworld stopped and a few frames into Play, from the
  castle town and from the caravan by the spawn. The town differs in 0.05 % of pixels and the spawn in 1.9 %,
  which is about TAA's own jitter between two frames. The check `bards-stopped-look` makes the same comparison
  through the editor's `stop` and `play` (town 0.03 %, spawn 1.67 %).

## Terrain brushes: sculpt, paint, scatter and grass on Bards' Overworld (2026-12-20)

![Before: the Overworld south of the caravan](docs/status/bards/terrain-before.png)
![After five strokes: a hill, a dirt path, a mown clearing, trees erased, oaks scattered](docs/status/bards/terrain-after.png)
![The same strokes from above](docs/status/bards/terrain-after-above.png)

**Works**
- Brush commands in the kernel (`k.Terrain`, and `terrain …` as text). Each takes a centre, radius, strength and
  falloff:
  - raise, lower, smooth, flatten, set height, and main's terrace, roughen, sharpen, relax, grab, clone, erode;
  - paint a terrain layer (a named layer, a colour, or back to the original picture);
  - scatter and erase props in Bards' ScatterFields (trees, by kind);
  - paint and erase grass in a detail map (Bards' GrassField).
- One stroke is one History entry and one line in the `.terrain.json`, so strokes merge like text and sessions share
  them as file commands. Undo puts the file back byte for byte.
- A stroke shows dab by dab, stopped or running, at 0 B a dab (checked over 200 dabs and 30 drawn frames).
  The mesh is patched in place; grass and fog follow a new hill.
- With Live edit off while running, a stroke changes the running copy only and goes at Stop.
- Checks: `terrain-brush` (fast) and `bards-terrain-brush` (slow). On the Overworld the five strokes changed 11.6 %
  of the view, and after the undos it differs from before by 0.34 %.
- The API for the editor lane's brush UI is in [notes/engine.md](notes/engine.md).

- Scatter and erase show dab by dab. Props scattered while running get colliders. A ground picture that tiles is laid
  out over the terrain once when first painted. Erase takes props out of the list: Bards draws a scale of 0 at full
  size, so the first version's erase hid nothing in Bards.
  ![Two oaks, then erased](docs/status/bards/terrain-erase-before.png)
  ![](docs/status/bards/terrain-erase-after.png)

**Not yet**
- A scatter dab allocates (the game's list and Bards' chunk rebuild).
- Ground Fog draws a pale rim on steep sculpted slopes (render lane).
- Painting re-uploads the whole ground picture each dab (render: `Texture2D.ChangedRows` gives the rows).

## Bards coverage sweep: every scene and system in the built player (2026-12-20)

Driven in the built Linux player (`Bards --headless --deterministic`) with Bards' own input: the keys and clicks a
player uses, `--stand`/`--place` to reach a spot, and a picture at each step (`--snap file@frame`, new). Bards' build
settings have two scenes, Menu and Overworld. Pictures are in [docs/status/bards](docs/status/bards).

| system | state | two or more players | what was done, what was seen |
|---|---|---|---|
| Title screen (Menu scene) | works | works: Host Game opens a room and shows its code; Join Game takes it typed as read out | Play Offline, Host Game, Join Game. ![](docs/status/bards/title.jpg) |
| Overworld | works | works: every player's bard in it | Loads from Play Offline; Swell's zone title, compass, event feed. ![](docs/status/bards/overworld.jpg) |
| Settings (Esc) | works | works: online the Game page has the Room Code, Copy and Leave Room | Audio, Display, Controls, Interface, Debug and Game pages, arrows to move, Enter to go in. ![](docs/status/bards/settings.jpg) |
| Settings kept between runs | works | — (each player's own) | The outfit worn in one run is worn in the next (prefs.json). |
| Map (M) | works | works: the others' markers, named, where they are ![](docs/status/bards/mp-map-journal.png) | The world map with roads, Chorus, the player's marker and the hints. ![](docs/status/bards/map.jpg) |
| Journal (J) | works | works: the others' discoveries and crow incidents too (one picture with the map) | Places found and what happened there. As in Bards, it lasts for the session; it isn't saved. ![](docs/status/bards/journal.jpg) |
| Songs tab | works | works: a joiner plays Drunken Sailor's Lead Verse from the tab and the host sees their bard perform it; song, loop and start time arrive in the same frame, so both play it phase-locked on the shared music clock ![](docs/status/bards/mp-songs.png) | A song's loops; Enter plays one (STOP shows) and its lyrics come up; it's heard. ![](docs/status/bards/songs.jpg) |
| HUD off (F1) | works | — (each player's own) | ![](docs/status/bards/hud-off.jpg) |
| Caravan screen (E at the caravan) | partly | works: outfits chosen before joining show on both (net-bards-room); a joiner who changes to the Wanderer at the caravan shows in it on the host too ![](docs/status/bards/mp-outfit.png) | The bard walks to the step; the Instruments and Outfits tabs, equipping the lute and wearing the Jester work. The slot pictures are blank (render lane: `Camera.Render` draws a frame later and doesn't create the texture; sent). The camera's held shot is Bards' own: the bard on the mark 1.3 m out from the door step, 68 % across, the details panel over their shins (Bards' layout puts it there). The first pictures were taken before the bard reached the mark (a run without `--deterministic`). ![](docs/status/bards/caravan-instruments.jpg) ![](docs/status/bards/caravan-outfits.jpg) |
| Playing an instrument | works | works: both singing at once, every note heard on the other in 3–20 ms, poses on both ![](docs/status/bards/mp-song.png) | The left button raises the lute's note wheel; moving the mouse plays notes (quiet in this run's mix: peak 0.03). ![](docs/status/bards/note-wheel.jpg) |
| Muses (Tab) | works | works, per player: a joiner at The Old Bell hears its phrase on their own staff; the host's screen is unchanged ![](docs/status/bards/mp-muse.png) | At The Old Bell, Tab listens: its phrase on the staff. ![](docs/status/bards/muse.jpg) |
| Riding | works | works: the joiner rides; the host sees horse and rider on the same path about 1 s later ![](docs/status/bards/mp-ride.png) | Landing on the horse mounts it; W rides. The camera inside the caravan after mounting (seen once, with the bard teleported onto the horse) doesn't happen any more: rerun the same way, frames 302 to 400 keep it outside. Mounting by E, bards-play checks the camera stays out of the caravan every frame (it rides 4 m above the roof). ![](docs/status/bards/riding.jpg) ![](docs/status/bards/mounting-camera.jpg) |
| Water | works | works: both wade in Bellow; each feed has both "waded into Bellow" lines and the joiner's journal both "Wet Boots" entries ![](docs/status/bards/mp-wade.png) | Bards has no swimming: the bard wades, and the journal says "waded into Bellow". ![](docs/status/bards/wading.jpg) |
| Climbing | works | works: the joiner climbs High Keep's wall (46.3 to 52.8 m) and the host sees the same climb about 1 s later, then "lost their grip" in its feed ![](docs/status/bards/mp-climb.png) | Shift+W into High Keep's wall grabs on and climbs 6 m. ![](docs/status/bards/climbing.jpg) |
| Day and night | works | works: the same hour on every player, within 20 ms of clock | The Debug page's time slider to 18:39: dusk. ![](docs/status/bards/dusk.jpg) |
| Crows | works | works: the host's; one dives at the joiner again and again, the same dives on both ![](docs/status/bards/mp-crow.png) | Perched on their posts at Knell. ![](docs/status/bards/crow.jpg) |
| Wild boars | works | works: the host's; one charges the joiner, the same charge on both ![](docs/status/bards/mp-boar.png) | A boar in Bellow Woods charges the bard ("A wild boar charged"). ![](docs/status/bards/boar.jpg) |
| Back to Title and in again | works | works: online it's Game → Leave Room; Join Game again gets back in (as a new player) ![](docs/status/bards/mp-rejoin.png) | Game → Back to Title, then Play Offline. ![](docs/status/bards/back-to-title.jpg) |
| Two players | works | works: the caravan hitched and ridden is seen by the host ![](docs/status/bards/mp-caravan.png). Four players travelling together: the host sends 13.3 KB/s (4.4 to each), each joiner sends 1.1 and gets 4.4–5.2 KB/s ![](docs/status/bards/mp-four.png). The host leaving sends everyone to the title, "Disconnected from the room": Bards has no handover ![](docs/status/bards/mp-host-left.png) | Host and join by room code (net lane, `net-bards-room`); see the Two players line above. |
| Summoning songbirds (R), composing (L) | off in Bards | — | Bards' player prefab keeps the Songbirds and Composer objects switched off, so R and L do nothing in Unity either. bards-play now checks that they stay off. |
| Weather, interiors, NPC talk, quests, swimming | not in Bards | — | No such systems. The King, chime balloons and instrument tables have scripts but aren't placed in the build scenes. |

Found on the way: a headless player's frames run at wall-clock pace, so without `--deterministic` a scripted walk
covers a tenth of the ground. `--stand` and `--place` now find the body beside the controller, as Bards keeps it.
0 problems logged in any run.

## Long play: 16 game minutes of Bards in the built player (2026-12-20)

`bards-soak` (slow) plays the built Linux player for 10 rounds of the same loop: walk, sprint and jump; the caravan,
equip the lute; the note wheel; a song from the Songs tab, stopped; ride the horse; the map and journal. Every
1800 frames `--soak` takes a reading after a full collection: the live heap, working set, GC committed memory,
bytes allocated, and what each system holds (objects, behaviours, coroutines, assets, physics bodies, voices…).

| what | first reading → last |
|---|---|
| live heap | flat (−41 KB a minute over the last third; the limit is +100) |
| allocated | 1.6 MB a minute |
| working set | 462 → 465 MB |
| objects | 4596, steady (one step of 8 in the first round) |
| voices playing | 3–4 |

Found on the way: a headless player kept every mixed sample (23 MB a minute); now only with `--wav`. With a
renderer, opening the caravan screen at 1280×720 adds 4.8 GB of native memory that isn't freed (render lane, sent).

## Bards with a gamepad, as on a Steam Deck (2026-12-20)

The built player takes a scripted pad (`--pad "south@a-b"`, `--pad "ly=-1@a-b"`), read as a connected Steam Deck.
Played by pad alone, Bards works as in Unity: the d-pad gives the title's focus to Play Offline and A starts it; the
left stick walks, the right stick turns the camera; X opens the caravan, A equips, B goes back; the right trigger
raises the lute and the right stick plays its note wheel; Select opens the map, Start the settings, and the d-pad
moves through them. `bards-pad` (slow) checks the title, the walk, the caravan and the notes.

![](docs/status/bards/pad-title.jpg) ![](docs/status/bards/pad-map.jpg) ![](docs/status/bards/pad-settings.jpg)
![](docs/status/bards/pad-caravan.jpg) ![](docs/status/bards/pad-note-wheel.jpg)

Fixed on the way:
- **Button prompts stayed on the keyboard's for a pad player.** Kettle raised an input event for the mouse every
  frame, because a resting pointer's position isn't 0. Bards' InputMode switches its prompts on those events, so it
  went back to keyboard and mouse each frame. Now a device has an event only when one of its values changes, as in
  Unity (`unity-input-events`).
- **The prompts had no pictures** in this machine's conversions: Bards takes Kettle-Games/core's packages from git,
  and with no Unity package cache here the glyph table (a core package's data asset) and its Kenney pictures were
  left behind. `bards-convert` now uses a `core` clone beside Bards when there is one. On Windows, Unity's package
  cache has them.


## `kettle mcp`: an MCP server for agents (goal 5, net lane, 2026-12-21)

- **`kettle mcp [--project DIR] [--join HOST --token T] [--size WxH] [--shell …] [--no-render]`** is an MCP server on
  stdin/stdout over the editor's headless session.
  - Tools: `run` (command lines and script lines), `query` (read-only lines, refusing the rest), `objects`,
    `select`, `undo`, `screenshot` (PNG image content: the game's camera, or an editor view aimed with `look_at`,
    the panels left out unless `ui`), `feed`, `log`, `game` (play, stop, pause, resume, step, advance), `open`
    and `help`.
  - Every answer lists what changed, from the change feed and marked as the agent's. A refused line says which
    line it was and why.
- **The protocol is our own** (`hosts/Mcp/Kettle.Mcp`, about 300 lines, System.Text.Json): the official C# SDK is
  Apache-2.0 and pulls in Microsoft.Extensions.*.
- **Wiring:** the editor implements `IAgentHost` in `hosts/Editor/McpVerb.cs` over `Session` and `ScriptRunner`
  (`ScriptRunner.Who` runs the lines as Agent). Stdout carries only the protocol; what the engine prints goes to
  stderr, and what a call prints comes back in its answer.
- **Checks:**
  - `mcp-protocol`: every method and tool, against a stand-in engine.
  - `mcp-meadow` (slow): the real server on Meadow, driven as an agent would.
    - Places a pine, which shows in a screenshot (1124 pixels at 480x270).
    - Has a line refused with its reason and line number; nothing after it runs.
    - Undoes the pine: the picture is identical (0 pixels differ).
    - Places it again, moves the oak and saves: both are in the scene file.
    - Pauses, steps, and reads the feed and log.
    - Joins a `kettle serve`: the pine reaches the host's saved file.
    - Opens in about 5 s.
- **Attaching to the editor the user is in** (goal 7's entry): `kettle share` writes `.kettle/attach.json` once the
  owner's editor has joined, holding the loopback address and an agent invite. `kettle mcp --attach` joins that
  session as an agent on a mirrored copy (`.kettle/agent`). Check: `mcp-attach`, where a scripted user's editor
  receives and saves the tool's pine.
- **Docs:** `docs/Agents.md` covers run, look, change, check, undo and save, with the Claude Code set-up.
- **Goal 7, the rest:**
  - **The user's context.** The `context` tool reads, for each person in the session, their selection (paths and
    `#ids`), pointer point, camera, edited field, scene and mode. `screenshot view_of:"you"` shows what a person
    sees. Fix: selecting no longer wiped the camera from a person's presence (`SessionClient.PresentSelection`).
  - **Latency** (`agent-latency`, a fast check over loopback TLS with a serve loop): about 52 of 60 tool edits show
    on the person's next 60 Hz frame, and the worst takes 2 frames. Transport is about 1.6 ms median and 3.4 ms at
    the 95th percentile. Budget: median ≤ 1 frame, all but one edit ≤ 3 frames and none over 10, widened only by a loaded machine's measured TLS delay, 95th percentile under 8.3 ms. The serve loop now
    waits on `StreamWire.Arrived` instead of `Thread.Sleep(1)`, which takes about 15 ms on Windows.
  - **One undo for a burst.** The `group` tool (begin/end, labelled) makes a burst one step.
    - Locally it is the kernel's own group: one feed line and one undo.
    - In a session, the server's `squash` makes the person's edits since the start one op in their undo, and tells
      everyone. Other people's edits made mid-burst stay theirs. A burst that contains an undo or redo is refused.
    - Checks: `session-agent-group` (fast), with grouping added to `mcp-meadow` and `mcp-attach`.
    - Every copy's feed folds the burst into one line, the server's included (`ChangeFeed.Fold`, with a `Folded` event
      for shells that list changes).
    - `mcp-voice-and-person` (slow): `kettle mcp --attach` driven as a voice tool and a scripted person in
      `kettle share` edit the meadow at the same time, the Oak by both. Their 12 edits interleave, nothing is lost or
      crossed, each undo takes back its own, and the person's saved file has the rest.
- **A dropped editor loses nothing (goal 6):** `live-sessions-chaos` cuts links at random points in a busy
  three-person TLS session, with edits and undos made offline. Every object ends up there once, where its maker left
  it, and every copy matches the server's. It found and fixed two losses:
  - Edits made on a new link before its welcome made the server skip the older resends.
  - Undos sent into a link that had just died were lost. Undo and the other session commands are now numbered,
    kept and resent like edits, and undo waits while offline.
  - Gap for the editor lane: the Studio's "All" panels layout (the headless default) never shares presence. Only the
    focus layout and the Game view do, so `mcp-attach`'s person runs `panels focus`.

## One history with no seam (goal 6, net lane, 2026-12-21)

- The undo timeline is kept on disk (`.kettle/history.jsonl`, `HistoryStore`), so undo, redo, revert, checkpoints and
  `back` reach past closing the editor, a crash and reopening (`history-no-seam`). Entries read back keep their deltas,
  so the History panel lists them as before.
- A scene changed outside Kettle since the last save (a `git pull` in a terminal, another program) becomes one
  undoable step, "changed outside Kettle". Undoing it puts back the scene as Kettle saved it, and undo carries on past
  it.
- Past 6,000 lines the file is compacted to its newest 2,000 entries.
- **Automatic checkpoints** (`changes-auto`, slow). A project with `changes setup` checkpoints by itself. It does so
  60 s after the last edit (the editor's loop calls `Changes.Idle`, which allocates nothing while waiting), before
  get latest, switching branch, merging and restoring, and when the editor closes. Each commit is named
  "auto (why): what changed". A plain git checkout is never committed to unasked. `changes auto on|off|now` turns it
  on or off, or makes one now. Named checkpoints are unchanged.
- **The kill test** (`kill-editor`, `kill-session`, slow). A real headless editor runs 240 random edits (create,
  move, rename, reparent, delete, groups, undo, redo, terrain strokes, paint layers, the odd save) and is killed at a
  random line six times. Each reopening holds every edit it had answered, with the same undo history (labels, groups,
  redo), and the next editor carries on. 30 seeds pass. In a session, the joined editor and then `kettle serve` itself
  are killed at random, twice each: the reopened server holds every edit it had confirmed, and the editor rejoins and
  goes on.
  - What it found and fixed: a recovery came back from `session.log` as plain "recovered:" edits, so undo after a
    crash undid the wrong thing and terrain strokes lost their undo. Recovery now replays the history's own unsaved
    lines, so entries come back as they were. File edits (terrain, assets) are written ahead: the files they change
    are copied first, and an edit the kill cut short (one inside an unfinished group, too) is put back on the next
    open. A save is "saving" (flushed), then the scenes, then "saved", so a save cut short is not applied twice
    (`save-cut-short`). Terrain, asset-field and new files are written atomically. A rejoining editor's first edits
    were dropped as "resends" of the killed one; a new client program now numbers afresh. `terrain paint-layer` inside
    `begin`/`end` threw.
- **Power cuts** (`fsync-cost`). Each log and history line reaches the disk itself once edits pause for a quarter
  second, and within 5 s during a burst that never pauses. The flushes are batched on a background thread, so the
  edit never waits, and a burst of edits isn't slowed (`KETTLE_FSYNC=batched`, the default). On Windows a flush holds
  up appends to the same file until the disk answers: flushing on a 100 ms timer took `agent-latency`'s 95th
  percentile there from about 3 ms to 8–21 ms. A save flushes its scenes
  before renaming them in, and its history line before writing them. Flushing every line (`KETTLE_FSYNC=every`) costs
  about 0.3 ms an edit on the Linux runner, against 0.05 ms batched.
- **Assets edited outside Kettle** (`outside-assets`). A texture, sound or data file saved in another program is one
  undoable step, "textures/grass.png changed outside Kettle", and the game loads the new one. It's picked up while the
  editor runs (a file watcher, quiet for 0.25 s first, so a save by rename or in several writes counts once), when
  the project opens (changed while closed), and by the `outside` command. Undo puts back the version before: the last
  checkpoint's the first time, then copies Kettle keeps by content (`.kettle/history/files/`, pruned past 2 GB).
  Changes are told by the whole content, so a repaint of the middle of a picture is caught. Kettle's own file edits
  (terrain, `file set`, undo and redo) don't count. With no checkpoint and no kept copy the feed says so and the
  next change is undoable.
  - Sounds: the audio lets a changed WAV go on `Runtime.FileChanged`, and a source playing it loads it again at once
    (`audio-wav`). Pictures are read again into the same Texture2D, and the game UI uploads it again by its version.
  - Not yet: in a shared session (outside changes there are the server's to take); the renderer's own copies are the
    render lane's to let go.
- **Rewind to a time** (`rewind`). `rewind to 10 minutes ago` puts the world (the open scenes) back as it was then,
  and later edits to anything else stay: data files, terrain, other assets. `rewind World/Oak to 14:32` does the same
  for one object and its children only. An edit that moved the Oak and the Rock together has just the Oak's part
  taken back. `rewind data/tune.json to an hour ago` does it for one file. "When" can also be `#12` or a checkpoint's
  name. Each rewind is one undoable step by whoever made it, and it works across reopening (the history keeps each
  entry's reverse).

## Voice and AI tools on Windows (net lane, 2026-12-21)

- `kettle mcp --http 127.0.0.1:PORT`: MCP's Streamable HTTP on loopback, for tools that take only a URL. It needs a
  per-run bearer token, printed and kept in `.kettle/mcp-http.json`, and refuses web-page Origins and foreign Hosts
  (`mcp-protocol-http`, `mcp-http`).
- `kettle install-cli`: a `kettle` launcher on PATH (Windows: `%LOCALAPPDATA%\Kettle\bin\kettle.cmd`).
- `docs/Agents.md` has Windows snippets for Claude Code and Codex, stdio and HTTP.
- The MCP `instructions` tell a voice agent to read `context` first, group each request, act without asking and keep
  replies short.

## Merging without conflicts (goal 9, net lane, 2026-12-21)

- **Sibling order moved on both sides** (`Merge.Order3`, `scene-merge-order`): a reorder on one side is kept. Before
  this, our order won and their move was lost. Moves of different objects on both sides are both kept, and give the
  same order whichever side is ours. The same move on both sides is one move. One object moved to two places keeps
  ours and is an `(order)` conflict with each side's index; settling it with theirs moves it there
  (`Changes.Resolve`). "Moved" means outside the longest run each side keeps in the base's order, found as a longest
  increasing subsequence, which is n log n for scenes with thousands of roots. New or moved objects anchor on their
  nearest predecessor that our side left in place.
- **`share` / `get latest` against a real remote** (`changes-remote`, slow): a bare repository on the machine and two
  clones, no network. Concurrent edits to one object's different properties, a reorder and an addition merge both ways
  by object and leave the two clones' scene files identical. Sharing second is refused with "someone shared first:
  `changes get latest` …" instead of git's push text; sharing with a conflict or merge still open is refused too. A
  real conflict is settled with `changes resolve … theirs`, saved and shared. While a session is live, the owner's
  `changes get latest` reaches the other member at once, and an edit made in the session reaches the other clone
  through the owner's checkpoint and share.
- **Restore for files that aren't open** (`changes-restore-closed`, slow): `changes restore <file> from <checkpoint>`
  opens a closed scene or prefab beside the others and changes it in place, one undoable step that shows the fields
  that changed. Any other file (a sound, a script, a texture) comes back whole with its file ID; one deleted since comes
  back with the ID and labels it had, so references to it hold. Git LFS files are smudged, so a restored sound is the
  sound, not its pointer.
- **Pictures of what changed** (`changes-pictures`, slow). `changes pictures [since | incoming | conflicts]` draws a
  before and an after from one camera framing what changed, and the two side by side with each changed object
  outlined (amber before, green after). They go to `build/changes/KIND/SCENE/` as `before.png`, `after.png` and
  `compare.png`, and the answer has the changes in words too. There are three kinds:
  - `since`: the open scenes since the last checkpoint, unsaved edits included.
  - `incoming`: what getting the latest would bring. It fetches and compares with the shared branch, before you take
    anything in.
  - `conflicts`: MINE against THEIRS, with theirs taken for each conflict, framing the objects in conflict.

  The kernel says what to draw (`ChangePictures`, `ChangeView`), and the editor draws it the way `kettle pictures`
  does for pull requests (`IViews.ChangePictures`).

  ![a conflict, mine and theirs](docs/status/changes-conflict.png)
  ![incoming: the Oak moved and repainted](docs/status/changes-incoming.png)

  - Not yet: the Changes panel showing them. That's the editor lane's drawing; the data and the command are ready.

## MP4 clips with the platform's own encoder (goal 4, net lane, 2026-12-25)

- `--mp4` (and `capture clip … mp4`, `capture social … mp4`) now makes H.264 + AAC in MP4 without installing
  anything:
  - **Windows:** Media Foundation's sink writer.
  - **macOS and iOS:** VideoToolbox compresses the pictures, AudioToolbox the sound, and our own MP4 writer
    (`Mp4Writer`) puts them in the file.
  - **Android:** the NDK's MediaCodec and MediaMuxer. Written, but not yet run anywhere: capture isn't in the
    Android player.
  - **Linux:** ffmpeg if installed; otherwise the render says plainly that the masters are the result.
- All direct P/Invoke (COM through function tables on Windows), no new dependency or native build. Encoding reads the
  masters a picture at a time in the background renderer, never on the game's frame. A platform failure falls back to
  ffmpeg if there is one. The manifest names what encoded it (`encodedBy`).
- **Checks:**
  - `mp4-encode`: synthetic masters through the platform encoder. Our MP4 reader (`Mp4File`) probes the pictures,
    durations and AAC track. The platform's own decoder (Media Foundation's source reader, VideoToolbox's
    decompression session; ffmpeg on Linux) gives every picture back, and picture 30 must match its master, not a
    neighbour.
  - `mp4-writer`: ffmpeg's streams through our muxer, decoded by ffmpeg (Linux), for the file Apple's path writes.
  - `capture-replay` wants a real render's MP4 from the platform encoder.
- **macOS:** written; not yet run on CI (the dispatched engine-apple run was waiting for a runner).
- **Measured:** Windows CI: Media Foundation, 45 pictures, picture 30 within 0.32 of the master (mean luma), 49 KB
  for 1.5 s at 320x180.
- **Not yet:** clips are MP4 only when asked (`mp4`); the masters stay the default (a question for the Coordinator).

## Quick clips after a long session (goal 4, net lane, 2026-12-22)

- **The standby re-run** (`capture-clip-standby`, `capture-clip-standby-command`). A clip used to re-run the whole
  session before drawing its last seconds: about 45 s after 10 minutes of Bards, 4.5 min after an hour. A game can't
  be saved whole (private fields, physics, playing sounds), so the snapshot is a second kettle, `kettle follow`. Once a
  run has played 4 minutes, the editor starts it, and every 2 s sends it what the replay buffer gained (a few KB of
  text, nothing allocated between). It plays the same frames about 150 s behind, undrawn; the longest preset clip is
  140 s. `capture clip` hands it the clip, it checks the clip's run is the one it played, and it only runs and draws
  the last minutes.
  - Measured with a game that costs 2 ms a frame, after 10 minutes: 37 s from the standby against 85 s from the start.
    The standby's time stays about the same however long the session was; from the start it grows with it.
  - The clip is the same file either way, byte for byte, pictures and sound. Both checks compare it with a render from
    the start: one in pieces in-process, one through the editor and the separate process.
  - A clip that starts before where the standby is, or a run it didn't follow, renders from the start as before. The
    standby does this itself, so the clip comes even if the editor has closed. Play and Stop start a new run and end it.
  - `KETTLE_CLIP_STANDBY`: `off`, or `START,LAG` in seconds (default `240,150`).
- **A clip's sound starts where it was mixed.** After a long run, a clip's sound was placed by game time, which the
  float frame steps drift from: after 570 s it was one sample short and failed its sync check. It now starts at the
  samples counted before its first frame ran.

## Answers an agent can act on (goal 5, net lane, 2026-12-22)

- **`mcp-errors`** drives 80 wrong calls through a real `kettle mcp` on Meadow: the tools' arguments, kernel commands,
  queries, capture, changes and terrain. Each must be refused and name what would work. The answers are kept in
  `answers.md` beside the check, so the wording can be read as an agent sees it.
- **Three ways the server went wrong for an agent:**
  - A failed `open` (a folder with no project) left the server with nothing open, and the next call crashed it. Now
    the project that was open stays open, and the answer says so.
  - Any unexpected exception in a tool ended the server. Now it says the failure is Kettle's bug, not the agent's call,
    and the server stays up.
  - After a crash, the next `kettle mcp` printed "the last session crashed…" to stdout, ahead of the protocol, so the
    agent's connection broke on its first line. It goes to stderr now.
- **Mistakes that were taken silently, now refused:**
  - `set ….Shape.mesh blob` was saved, and the shape drew nothing. A string field can now name its words (`[Choices]`
    in Core, used on `Shape.mesh`); commands refuse any other, listing them and the nearest.
  - `add Oak Transform` gave the Oak a second Transform.
  - `game advance` with -3 frames ran 1 frame.
  - `history x` ignored the x.
  - `shot ../x.png` wrote outside the agent's folder. A full path still works.
- **Refusals that said nothing useful, now with what works:**
  - `look at 1 2` and screenshot's `look_at` answered "look by DX DY".
  - `count Lite` / `with Lite` / `add Oak Lite` named nothing. Near names now fall back to ones starting the same way.
  - `restore` suggested "restore".
  - `feed many` gave .NET's format error.
  - `live World/Nope` said only "isn't live".
  - `capture`, `capture frob` and `capture mark` gave a stale two-word usage; the kernel's full one answers now, and
    `capture mark` works from scripts and agents.
  - `changes` without git now says `git init`, then `changes setup`; `changes frob` lists the subcommands.
  - `terrain raise 1 2` now lists the scene's terrains (or says there are none).
  - An object that's nowhere near a match points to `children root` and `find`.
  - Also: `jump` with no bookmarks, `end` with no group, `set` with no value, and `speed`.
- **Windows hang found by the check.** Git, ffmpeg and the background clip render inherited the server's stdin. Under
  `kettle mcp`, that is the protocol pipe, with a read pending on it. On Windows that blocks the child from starting,
  so `changes` never answered. Each child now gets its own stdin.
- Not yet: `kettle do` with no game types (no renderer module) still takes a component type it doesn't know (`count
  Lite` is 0). The MCP server and the editor have the types.

## Robustness from the Godot study, part A (engine lane, 2026-12-22)

- **Leak report** (L21): `Leaks` (platform Diagnostics) counts native things alive: physics worlds, audio outputs,
  open command logs, and unloaded script contexts something still holds. A check fails when it ends with more alive
  than it began, the runner fails on anything alive at exit, and the player logs "leak report: …" as an error at
  exit. Its first run found real ones, now fixed: two session checks disposed kernels before their sessions (leaving
  wrote to a closed log, which opened it again), and terrain-scene never disposed its physics. GPU objects are the
  render lane's to hook.
- **A game's scripts can be collected when it's done**: a heap dump of a Bards check showed the unloaded scripts held
  by `Runtime.Current`, `Resources.Loader` and Bards' handlers on static events (`Application.focusChanged`, ...).
  `Runtime.Dispose` now unloads every scene and lets go of those; `ScriptHandlers` takes a script assembly's handlers
  out of the engine's static events (Application, SceneManager, Canvas, InputSystem, AudioSettings) when its runtime
  or script host is disposed (`leak-report`). The last holder, `Graphics.blitRuntime`, is the render lane's.
  `KETTLE_LEAK_PAUSE=1` makes the check runner wait at exit for `dotnet-dump`.
- Headless runs work on a copy only for a project inside the engine's own checkout (its games/); a game's own git
  repository is edited in place, as an agent's script means to (`both-shells` caught the first, wider rule).
- **A missing script keeps its fields** (A4, `missing-script-write`): a component with no type at all and a field its
  type no longer has stay byte for byte through edits elsewhere, save, play-mode edits kept, keep, reset, restart, a
  set on the missing component and its undo, remove and undo, stop, and reopening the project.

## Goal 1, fast iteration: the editor loop in budgets (engine lane, 2026-12-22)

- **Measured and budgeted** (`editor-loop`, Meadow, every push; `bards-editor-loop`, Bards' Overworld, slow). The editor
  logs its open time by step ("editor: first frame N ms after the process started (runtime start, project and
  scripts, renderer, shells, first frame)"); a script's `time LINE` runs the line and one frame and prints when the
  game's frame ran and when it was drawn. The checks write a new script, put it on an object, edit its Update, make an
  edit that doesn't compile, then Stop and Play, reading back which version runs after each step (1, 2, 2, 2). Budgets
  count the game's frame run, not its picture: on this software GPU a Bards frame can wait seconds for llvmpipe.
- **Script edits patch the running code** (.NET hot reload): an edit that changes only method bodies (statements,
  lambdas, coroutines, property and accessor bodies) is compiled by Roslyn as a delta of just those methods
  (`EmitDifference`) and applied to the running script assembly (`MetadataUpdater.ApplyUpdate`, which works in our
  collectible load context). Nothing is swapped: every object, field, static, subscription and coroutine stays as it
  was; new calls run the new code. A compile error in the edit keeps the running code. Play's fresh load of the
  scripts takes the same patches again. Anything structural (a member, type or file added or removed, a signature, a
  field initializer) takes the full reload, which now parses only the files that changed. **Added in place** too: a new
  script or type (registered at once, so it can be added to an object), and a new method that isn't virtual or a phase
  or message the runtime finds by name. Fields, removals and signature changes take the full reload. The runtime allows patches
  only in a process started with `DOTNET_MODIFIABLE_ASSEMBLIES=debug`, so opening a project starts the editor once
  more with it set (set it to anything else to skip).
- **Numbers** (this container: 4 cores, llvmpipe), before → now:

  | | Meadow | Bards Overworld | target |
  |---|---|---|---|
  | Open to first frame, scripts compiled before | 4.5–5.3 s → 1.3 s | 17–20 s → 6.3 s | 3 s |
  | Open, the first time (compiling the scripts) | 4.1–5.1 s | 17 s (compile ~12 s of it) | 3 s |
  | A method edited, to the new code running (with the 250 ms save wait) | 0.53 s → 0.30 s | 8–12 s → 0.36–0.67 s | 1 s |
  | A script added | 0.48 s → 0.41 s | 8.5–10 s → 0.95 s → 0.46 s (half the 0.95 s was the game's own second tick, warming up; the check now runs a few frames before the first edit) | 1 s |
  | A method added | 0.27 s | 8.5–10 s → 0.34–0.44 s | 1 s |
  | A field added (patched in place, its initializer's value given to every live object) | 0.33 s → 0.28 s | 8.5–10 s → 4.9 s → 0.34 s | 1 s |
  | A field removed or retyped (the full reload, carrying everything) | 0.32 s | 4.9–5.6 s | 1 s |
  | Play to first frame run | 0.00–0.01 s | 1.1–1.4 s | 0.5 s |

  Ceilings: Meadow open 8 s (both), edit 1 s, new script 1 s, Play 0.5 s; Bards open 30 s (both), edit 1.5 s (its
  frame in flight on llvmpipe comes first), full reload 16 s, Play 3 s. Bards' open from the cache is now its scene (2.8 s with the 21k-object Overworld built live),
  the renderer (1.1 s) and a first frame llvmpipe takes 2.4–4 s to draw.
- **Opening again doesn't compile**: the first build's image is kept in the project's `.kettle/cache/scripts`, keyed by
  a hash of every script, the engine assemblies, the compiler and the settings; the next open loads it. A worker then
  parses the sources and makes the baseline patches need, and practises one build nobody waits for, so the compiler
  is warm before the first edit (a script's `settle` waits for it, as a person takes a moment before editing).
- **Play on Bards** is 1.1–1.4 s, and about 1 s of it is Bards' own OnEnable work in unoptimised editor code (the
  horse's hair cloth settling 0.56 s, the instruments' voxel occlusion 0.35 s, the boar 0.17 s, the caravan 0.12 s;
  traced); the engine's part is the scripts' fresh load (0.13 s) and the physics shapes built at the first raycast
  (0.13 s). Editor scripts stay unoptimised: the runtime patches only debug code.
- **The state rule** (goal 1's third item; `reload-state`, every push). A body edit patches and keeps everything. A
  full reload (a field added, removed or retyped):
  - switches the old behaviours off (OnDisable) and the new ones on (OnEnable) around the swap, then OnReloaded;
  - carries every field by name, and rebuilds the game's own objects, structs, arrays, lists, dictionaries, sets,
    queues and tasks on the new code, shared references kept shared and cycles intact;
  - carries the statics (a readonly registry is refilled); Play still starts them over;
  - rebinds delegates to the same-named method: on the game's fields, on the engine's objects that hold the game's
    (a UnityEvent's listeners, a list of behaviours) and on the engine's static events; a coroutine stops;
  - converts a value whose type changed when it can (an int to a float, a list to an array); otherwise keeps it as
    data on its object, and gives it back when a later reload has the field again;
  - logs one line: "426 behaviours swapped; carried 210885 fields, 262 statics, 102 handlers" on Bards (it was 1220
    "not carried" notes and a CaravanRig exception). `KETTLE_RELOAD_VERBOSE=1` logs each value kept, restored or dropped.
  - Plugins (Bards' MeltySynth, Newtonsoft) now load once per editor, so their objects carry as they are.
  - Found on the way: the field lists kept for saving held `List<T>` of the old scripts' types, so a reload of
    scripts with such fields couldn't unload the old code. Fixed (and they're let go when a runtime closes).
  - Bards' full reload: 4.2 s compiling, 1.3 s swapping (0.45 s carrying fields, the rest mostly Bards' own
    OnDisable/OnEnable on 426 behaviours).
- **Added fields patch in place** (a class's instance or static field, with or without an initializer): the patch
  adds the field and updates the constructors; then every live behaviour, the Game and loaded assets of that type get
  the initializer's value (read from a fresh instance), the component's field list is rebuilt, and the runtime's
  reflection caches are cleared (its update handlers, as a hot reload agent runs them), so the inspector and `live`
  see the field at once (only the patch's changed types, as dotnet-watch passes them: 0–4 ms). A struct's field, a const, or a static with an initializer still takes the full reload.
- **Not yet:** a plugin's statics last across Play (Unity reloads plugins too); the
  renderer's 1–2.5 s of the open is the render lane's (llvmpipe pipelines).
