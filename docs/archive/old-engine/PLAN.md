> **Archive (21 Dec 2026).** This is the old engine's file (the code under `src/` on `main`). It is kept for its
> history and is not kept up to date. Everything current starts at the repository's `README.md`.

# Kettle Engine — the plan

**Goal:** a lightweight, open-source C# engine that runs Bards (`C:\Projects\bards`) **unchanged**, with
no play mode: the game is always running, the editor lives inside it, every edit is saved to the
project's files, and code changes apply without restarting. Running Bards unchanged is the way
in. Long term, Bards moves onto Kettle's own API and formats (see "The direction").

**Why, and what it's for:** [docs/Vision.md](../../Vision.md) (no play mode, edits stick, shaping the game live by
talking, at two speeds) and [docs/Core.md](../../Core.md) (the fifteen core parts of an engine, what we leave out of
Unity, and the rules that follow: Kettle is a general engine for the user's games, Bards is the first one). The
editor's look: [docs/EditorLook.md](../../EditorLook.md).

Written 2026-12-17, before a long unattended run. The user is out for ~8 hours and reads
`STATUS.md` when they get home. Work top to bottom. Never stop to wait for an answer (see
`CLAUDE.md` › Working unattended).

## What Bards needs (surveyed)

- 449 runtime C# files, 103k lines; 396 `using UnityEngine`. Also `Unity.Netcode` 50,
  `UnityEngine.UI` 34, `UnityEngine.InputSystem` 31, `TMPro` 31, `Unity.Collections` 21
  (FixedString*, NetworkList), `SceneManagement` 20, `Rendering` 19 + `Rendering.Universal` 8,
  Unity Services (Relay/Sessions/Auth) 1 file, Steamworks.NET 1.
- Feature use (rough counts): Terrain 68, NetworkVariable 66, AudioSource 45, ParticleSystem 38,
  LineRenderer 38 (the limbs and horse legs are line renderers!), RenderPipelineManager callbacks
  20, uGUI Mask / ContentSizeFitter / ScrollRect / layout groups, RenderTexture 9,
  OnAudioFilterRead 7 (the synths), PlayScheduled 6, MeshCollider 7, NetworkList 6,
  Graphics.RenderMeshInstanced 6 (props, grass, flowers), SkinnedMeshRenderer 5 (outfits),
  LODGroup 4, ComputePenetration 3, AudioLowPassFilter 3, one ScriptableRendererFeature.
- Content: 18 `.shader` + 9 `.hlsl` of our own (Flat Lit, Foliage, Water, Grass, fog, sky, god
  rays, glass…), 4 scenes, 20 prefabs, `Assets/Input Actions.inputactions`, ~all models
  generated in code. 45 editor scripts (Assets/**/Editor) — not compiled by the engine.
- Execution order matters (`[DefaultExecutionOrder]` 150, 155, 160, 165, 168, 170, 172, 207,
  208, 210, 215, 230, 232 …) and some work happens inside render callbacks
  (`beginContextRendering` / `endContextRendering`, `beginCameraRendering`).

## The key decisions

1. **Stay in C#** (.NET 10, NativeAOT-friendly: no Reflection.Emit at runtime).
2. **A Unity-shaped API layer** (`src/UnityCompat`): types in the namespaces Bards imports
   (`UnityEngine`, `UnityEngine.UI`, `TMPro`, `UnityEngine.InputSystem`, `Unity.Netcode`,
   `Unity.Collections`, `UnityEngine.Rendering(.Universal)`, `UnityEngine.SceneManagement`,
   `Unity.Profiling`), implemented over the engine. **Only what Bards calls** — the compiler finds
   it. So the whole game ports at once, untouched. The engine's own API underneath is ours and
   cleaner; the compat layer is a thin skin over it.
3. **Unity's file formats are read in place.** `.meta` GUIDs, `.unity` / `.prefab` / `.asset`
   YAML (Force Text), `.inputactions` JSON, TMP font assets, PNG textures. Bards' repo stays the
   source of truth and keeps opening in Unity too, so nothing is converted and nothing is at risk.
   The engine also **writes** that YAML (the in-game editor's saves), preserving key order and
   untouched text.
4. **Few, proven libraries** (all permissive, NuGet with native binaries; no manual downloads):
   SDL3 (window, input, gamepads, audio device, GPU: D3D12 / Vulkan / Metal), JoltPhysicsSharp
   (physics), DXC via Vortice.Dxc (HLSL → DXIL/SPIR-V; MSL later via SPIRV-Cross / SDL_shadercross),
   ImGui.NET or Hexa.NET.ImGui (the in-game editor), LiteNetLib (transport; Steam networking
   sockets later through the Steamworks.NET Bards already uses), StbImageSharp (images),
   Newtonsoft (already used by Bards). MeltySynth is already in Bards' source. Audio is SDL3's
   audio stream — no separate audio library. Pick the most maintained binding for each; record the
   choice and version in `STATUS.md`.
5. **Our own shader layer, not Unity's.** A small ShaderLab parser (passes, tags, render state,
   `#pragma`, properties) plus our own include files that provide the URP functions Bards' HLSL
   calls (`TransformObjectToHClip`, `GetMainLight`, shadow sampling, `ComputeFogFactor`, the
   `UNITY_*` macros, instancing). Bards' `.shader` / `.hlsl` files compile as they are.
6. **Play and Stop in the same window, no boot.** (Was "no play mode" until 2026-12-20.) One
   process: Play (Ctrl P) runs the scene from its base state, Stop returns to it; edits while
   running stay live until applied (docs/EditorLook.md). Editor | Game (F4) shows or hides the in-game editor: hierarchy, inspector, gizmos, free camera, pause / step / slow-mo, undo,
   save. Assets on disk are watched: a changed `.asset` / `.json` / `.shader` / `.png` reloads live
   (and fires `TuningProfile.Edited` the way the editor's OnValidate did). Code: .NET hot reload
   (`MetadataUpdateHandler`) for method-body edits; structural changes rebuild the game assembly
   and reload it in a collectible `AssemblyLoadContext`, restoring the scene from files and the
   player's position from a snapshot.
7. **Built for agents to verify.** `--headless` (no window, same renderer to an offscreen
   target), `--frames N`, `--shot path.png [--shot-at frame]`, `--camera x,y,z,yaw,pitch`,
   `--replay inputs.json` / `--record`, fixed timestep option, a log to `logs/latest.log`. Every
   milestone is checked by rendering and **looking** at the PNGs.

## The direction, checked from first principles (2026-12-18)

Question: starting from nothing, with no plan and nothing built, what is the best long-term shape? We compared
stock Godot, a Godot fork, Stride, staying on Unity and adding tools, and our own engine against the goals in
`docs/Vision.md` (the flagship goals: `docs/Goals.md`). **Our own engine still wins.** The things that make Kettle worth having are how the editor and
runtime work: no play mode, edits that stick, one command layer, agents driving the running game. No existing engine
offers them, and each one's design works against them. The commodity parts (GPU, window, input, audio device,
physics) are already libraries. Agents are cheap, and a small C# codebase is one they can hold in mind and check
headlessly. The user agreed, with these changes:

1. **The Unity-compat layer is a bridge with an end date, not the foundation.** It gets Bards running unchanged.
   Then Bards moves onto Kettle's own API and formats (M11, now planned rather than optional), and compat stays
   only as an importer for other Unity projects. New engine code never assumes Unity's meaning (fileIDs, the shape
   of URP's includes, NGO's API, Unity's lifecycle edge cases). It is designed for Kettle and adapted in compat.
   Kettle's own API stays *familiar* to Unity developers (components, Start/Update, Transform), because that is
   most of onboarding (see the costs in `docs/Vision.md`).
2. **Authored data and live state are separate.** The editor and every command edit the authored layer: what is in
   the files. The running game's live state is derived from it and can be thrown away. A script moving an object at
   run time never becomes a save. This is what makes "edits stick", the undo timeline, rewind and safe live edits
   simple. Compat games blur it, since Bards' scripts write the same objects the scene file describes. Kettle-native
   games get it by construction. Milestone A.
3. **The command and data model come first.** The editor UI, VR hands, scripts and agents are all clients of the
   command layer (M12.1). A feature isn't done until it is a command with a headless check.
4. **Libraries for the commodity parts, our own code for the rest.** This is unchanged: SDL3, Jolt, .NET. Our
   renderer stays small and suited to stylised games. Reconsider only if a game needs realism.
5. **Settle consoles early.** This is the one question that could reverse the whole choice. Milestone P.
6. **Feel before parity.** Prove that shaping the running world feels good on a native Kettle game before chasing
   every Unity feature.

**A — Authored and live.** Every serialized field knows whether its current value is authored (from a file) or live
(set at run time). Commands write the authored value and the live value follows. Run-time writes stay live and are
never saved. Save writes only authored values. "Reset to authored" works per field, per object and per scene. The
inspector shows both values when they differ. Check: a script moves an object and the user moves it with the gizmo.
Save writes only the gizmo move, and after a restart the file matches.

**P — Platform reach and field reliability.**
1. **P1 Consoles:** find out what Switch (and later the other consoles) needs for a NativeAOT .NET game on SDL3:
   SDK and partner access, what SDL3 offers under the console NDAs, the GPU path and the porting partners who would
   take a Kettle game. The result is a note in `QUESTIONS.md`: what's needed, from whom, and whether anything
   blocks it. No platform code until the user decides.
2. **P2 The long tail of bugs:** crash reports (a minidump and the log, kept locally and uploaded only once the user
   picks a service and players opt in), a GPU and driver report in every log, and a Steam playtest across NVIDIA,
   AMD, Intel and Steam Deck before release. Big engines have seen millions of machines. We have to go and look.

## Repository layout

```
kettle-engine/
  Kettle.sln
  src/Kettle.Core        loop, time, objects & components, execution order, scene graph, asset db,
                         Unity YAML read/write, file watching, hot reload host, logging
  src/Kettle.Render      SDL3 GPU renderer (see Rendering), meshes, textures, materials
  src/Kettle.Shaders     ShaderLab parser, our URP-compatible includes, DXC compile + cache
  src/Kettle.Physics     Jolt world, bodies, shapes, queries
  src/Kettle.Audio       SDL3 audio stream, mixer, 3D, scheduling, filters
  src/Kettle.Input       devices, the .inputactions model
  src/Kettle.UI          canvases, rect layout, SDF text (TMP atlases), masks, scroll, events
  src/Kettle.Net         transport, network objects/variables/lists/RPCs, server time
  src/Kettle.Editor      the in-game editor (ImGui)
  src/UnityCompat        the Unity-shaped API over all of the above
  hosts/Bards            Bards.Kettle.csproj: compiles C:\Projects\bards\Assets\Scripts\**\*.cs
                         (path from a property, Editor folders excluded) + Program.cs
  tools/                 screenshot compare, replay helpers
  docs/status/           milestone screenshots
```

## Milestones (each ends in a commit and a STATUS.md entry with screenshots)

**M0 — Skeleton (lead, first).** Solution and projects, package choices, SDL3 window + GPU clear +
a lit cube, `--headless --shot`, build script `build.ps1`, `STATUS.md` started.

**M1 — Bards compiles.** `hosts/Bards` compiles every runtime script against `UnityCompat`.
Fastest route: build, take the error list, add the missing types/members as real code where cheap,
else as stubs that log once ("not yet: X") — then fill them in by priority in later milestones.
Split the compat surface across parallel subagents by namespace group (math & core; rendering &
graphics; physics; audio; uGUI & TMP; input; netcode & collections & services). Goal: zero errors,
the game assembly loads.

**M2 — Bards runs offline.** Asset database over Bards' `.meta` files; load `Assets/Overworld.unity`
and `NetworkPlayer.prefab` (prefab instances, overrides, nested prefabs, `m_Script` → type by GUID
via the script `.meta`s); `Awake / OnEnable / Start / Update / FixedUpdate / LateUpdate / OnDisable /
OnDestroy`, `[DefaultExecutionOrder]`, `[ExecuteAlways]` ignored, coroutines, `Resources.Load` from
`Assets/**/Resources`, `RuntimeInitializeOnLoadMethod` (GameMenu bootstraps itself), the Offline
path (`OfflinePlayerSpawner` / `SessionController.PlayOffline`). The `Menu` scene too.

**M3 — Rendering parity, in this order.** Terrain (heightmap from TerrainData + Bards/Flat Terrain
with the baked ground map) → camera and `Atmosphere` (gradient sky, sun, fog, the Bards fog
globals) → cascaded shadows (4 cascades, 90 m, 4096) → Flat Lit (masonry, vertex colour) → props
(`Graphics.RenderMeshInstanced`, ScatterField's per-camera callbacks) and Bards/Foliage (alpha to
coverage, billboards, wind) → line renderers (the limbs!) and skinned meshes (outfits) → water
(depth + opaque textures) → grass → particles → HDR post (bloom, Neutral tonemap, grade, vibrance,
white balance, split toning, vignette, far DoF) → depth-normals prepass + SSAO → god rays, ground
fog, frosted glass (renderer-feature equivalents) → overlay camera (the wheels) → MSAA 4×.
Forward renderer, one pass per object per light kind; keep it simple and fast.

**M4 — Physics and the player.** Jolt: Rigidbody (dynamic, kinematic, interpolation, constraints,
continuous), Box / Capsule / Sphere / Mesh / Terrain colliders, triggers, layers and the collision
matrix from `ProjectSettings/TagManager.asset` + `DynamicsManager.asset`, raycasts, sweeps,
overlaps, `ComputePenetration`, `ClosestPoint`. The bard walks, jumps, steps up, climbs, rides.
Match Unity/PhysX behaviour where the game depends on it (frictionless box, contact offsets);
note every deliberate difference in STATUS.

**M5 — Audio and music.** SDL3 audio stream; `AudioSource` (2D/3D, linear rolloff, pitch, loop,
`PlayScheduled`, `AudioSettings.dspTime`), `OnAudioFilterRead` on sources and filters (the synths
render there), `AudioLowPassFilter`, `AudioListener.volume`, `AudioClip.Create` / `SetData`.
Microphone can stub for now. The note wheel plays; loops lock to the world beat.

**M6 — Live editing (no play mode).** File watching and live reload; the in-game editor
(hierarchy, inspector over serialized fields — `public` / `[SerializeField]`, showing Bards'
`[Wiring]` / `[Engineering]` / `[Placement]` roles — gizmos, free camera, pause/step, undo);
**Save** writes the changed values back into the `.unity` / `.prefab` / `.asset` YAML; hot reload of
code. Prove it: change `Player Movement.asset`'s jump height on disk while running → the jump
changes; change a value in the inspector → the file changes.

**M7 — Networking.** NGO-shaped `NetworkManager`, `NetworkObject`, `NetworkBehaviour`,
`NetworkVariable<T>` (read/write permissions), `NetworkList<T>`, `[Rpc]` (attribute-driven, with a
source generator or reflection at load), `NetworkTransform` / `ClientNetworkTransform`,
`ServerTime`, spawning by `PlayerSpawner`, over LiteNetLib. Host + client as two processes on
localhost; a room code for LAN/direct IP now; Steam relay later. Unity Services files compile
against stubs.

**M8 — UI.** Canvas (screen space overlay / camera / world), RectTransform layout, Image (sliced,
filled), RawImage, CanvasGroup, layout groups, ContentSizeFitter, Mask / RectMask2D, ScrollRect,
Button / EventSystem, TextMeshProUGUI with Bards' TMP font atlas (and its underlay shadow). The
HUD, wheels, map screen and caravan screen draw.

**M9 — Wrap-up for the user.** `STATUS.md`: how to run (one command), what works, screenshots,
what is stubbed or broken (with the `not yet:` log), deliberate differences from Unity, next steps.

Do the milestones roughly in order but don't block: M3–M8 can interleave once M2 runs. Prefer
getting the whole game up roughly over perfecting one system.

**M10 — XR (OpenXR, later).** Silk.NET.OpenXR (or SDL3's own OpenXR integration, see below); PC VR
first (SteamVR / Meta runtimes on Windows, D3D12 or Vulkan); stereo rendering through multiview /
single-pass instanced; the frame loop paced by `xrWaitFrame` / `BeginFrame` / `EndFrame` with the
predicted display time; OpenXR action sets mapped into the input-actions model (poses, controllers,
hand tracking via `XR_EXT_hand_tracking`); mixed reality via the environment blend mode and
`XR_FB_passthrough`, spatial anchors later; an XR quality preset (grass density, ground-fog steps,
god rays, DoF off, MSAA instead of post AA); the in-game editor drawn on a world-space panel with a
controller-ray pointer. Standalone Quest (Android, mobile Vulkan, .NET on Android) is a later step;
Apple Vision Pro has no OpenXR (separate, later).
Don't build it before M9, but keep the renderer ready: a camera renders N views (per-view view and
projection matrices, asymmetric projections from four FOV angles), the renderer can target
externally supplied swapchain images, nothing in the post chain assumes one view, and the frame
loop can be paced by an external caller.

**M10 goal, sharpened (2026-12-17):** put on a PC-tethered headset (Quest over Link / Air Link,
SteamVR headsets) and sculpt Bards' world live with hands and controllers — raise and carve terrain,
add trees and scatter, place landmarks and structures, draw paths/roads, mark areas of interest — all
saved to the project's files in the running game. Not standalone. Contents: OpenXR via SDL3 GPU;
stereo multiview; god scale (two-handed grab to move/turn/scale the world as a tabletop) and walk-in
scale; terrain brushes (raise, lower, smooth, flatten, ridge stamps, carve valleys/rivers); scatter
brushes (species sets from World Props); a landmark/structure palette; path drawing from a controller
trace (snapped and graded like the road router); zone painting; hand tracking and controllers;
undo/redo; wrist or floating panels; save; co-editing over the network later. Headset testing is
Windows only.
**Design rules that apply from M6 on:** (1) editor tools are input-agnostic commands (a ray or a 3D
pose + button state + the undo stack), so a tool runs from a mouse ray or a controller ray/hand pose;
(2) terrain is updatable in place — a brush edits a region of the heightfield and its collision in
milliseconds, and the derived bakes (ground colour, grass map, mist map, road mask, shore distances)
re-bake only the touched rectangle; (3) world edits are data in two layers: plan edits (regions,
sites, muses, road links) written back into `Overworld.json`, and detail edits (sculpt strokes, paint,
hand-placed props and paths) kept as stroke lists/placements in an edit layer beside the plan
(e.g. `Assets/World/Overworld.edits.json`), re-applied after every regeneration.

See `docs/TerrainEditor.md` for the terrain editor design: milestones T1–T5 sit with or after M6, T6 with M10.

See `docs/UI.md` for the native UI design (U1–U6). M8 stays the compatibility layer for Bards'
existing uGUI/TMP code; build M8 on the U1 shape renderer and U2 text when they exist, so both draw
the same way.

**E — The editor's look and feel (docs/EditorLook.md, decided 2026-12-18).** The game is always full screen; the
editor is a light layer of frosted glass on top, there only when needed. Mockups: boards 1–3 (Play, Edit at rest,
Edit with a selection) and 10–13 (selecting, moving, handles, adding a behaviour) at
https://claude.ai/artifact/5x2nh4gxnwGRsosq3wfjrS. The editor has its own neutral theme and widgets in
`Kettle.Editor` / `Kettle.UI`, never Bards' UI code or styles. Each step ends with headless screenshots compared with
the boards and an edit-script check.
- **E1 Running or stopped; Scene or Game** (revised 2026-12-20, round 10). The run pill at the top centre is
  Pause · Play · Step (Ctrl P; Pause F2, also before Play; Step F3; no Restart). Stopped, edits change the scene's
  base. Running, a scene object's inspector has **Save play mode edits** (Ctrl L; per object for the run, default in
  Preferences, off: changes last until Stop, whose toast offers *Keep them*; on: kept in the scene); spawned objects are
  tagged and always go at Stop; edits never toast. **Editor | Game** (F4) is the
  run pill's second row: Editor is a free fly camera with Unity's scene-view controls, picking, gizmos and panels, and the
  game gets no keyboard or mouse; Game is the game's camera and all input, and the rest of the editor hides (only
  the run pill and Editor | Game stay; a gamepad always drives the game). Play switches to Game, Stop to Editor. No full screen
  button (Game does it). Keys are small badges on the controls, shown only while Alt is held.
- **E2 The theme file and tokens.** Measurements, tokens, states and icons for every piece: `docs/EditorSpec.md` (target screens in `docs/editor-look/boards/`, SVG icons in `docs/editor-look/icons/`). One theme data file (colours, radii, spacing, type, glass strength, motion), live
  reloaded; Frost (default), Solid Dark, Daylight, High Contrast. Frost panels are the game blurred by the renderer
  under a light tint that darkens over bright scenes; no hard borders; one highlight (blue, a theme value) for selected/active/yours,
  otherwise neutral (monochrome switches, no live green); amber and red for warnings only. The current panels move onto it. This step gets most of the look.
- **E3 Show only what's needed.** (Third round of the shell, 2026-12-19:
  https://claude.ai/artifact/Ug9ywm8X6wtJhYnFur7kpR, docs/EditorLook.md "The shell".) Two anchored corners and,
  since round 8, the run pill at the top centre (round 10: Pause · Play · Step over Editor | Game): the scene corner at the top left (Scenes ▾: go to, + add, − remove scenes) grows down into
  the hierarchy, one list of every open scene with drag between them (H); the people corner at the top right (people, History, Share) grows down
  into the inspector (I, or on selection). No edge tabs and no text under the corners. A slim tool pill at the
  bottom: Library (P), Select, Move, Rotate, Scale, then a ▾ for *Tools in the pill*. The project is the **library**,
  an overlay: browse, click an asset to edit it in place (profiles, materials, other data), drag it into the world
  to place it. One highlight colour, blue, white text on it, a theme value. Nothing to save (every change is kept as
  it's made). A tool's options show only while it's in use; each change is a toast that fades, with the full
  History on demand.
- **E3b The gaps (fourth round, 2026-12-19; docs/EditorLook.md).** (Start and Now were replaced on 2026-12-20 by one *Live edit*
  switch while running; what drives a value is written under it; folded components show no preview.) Runtime-spawned objects are grey *runtime* rows with Keep. The console: a button with an error count in the tool pill, one toast per new error, a
  console overlay with stack traces. Inspector: labels above values, fixed 256 px, two short fields a line, *Open
  large* for big data; several selected with — for differing values; Position/Rotation/Scale and "component". The
  kettle menu (project, settings, build, preferences, theme). The tool pill grows a second row past 520 px; a View
  group. Glass tint from the light behind each panel, *Measure without the editor*, solid panels as a theme.
- **E4 Selecting and moving.** Click selects: an outline, a name tag, a pivot dot with a ring on the ground that drags
  the thing along what it stands on. Shift-click adds, a drag box selects many, Esc deselects. Handles show one of
  three ways, a setting: fade in near the cursor (default), W/E/R pinned (Unity), or G/R/S modal with X/Y/Z locks
  (Blender). While dragging, panels fade back, a ghost stays at the old spot and a readout shows the offset; Ctrl
  snaps, Alt-drag leaves a copy.
- **E5 Behaviour cards and Add behaviour.** The inspector lists components as cards: a one-line summary when folded,
  an on/off switch, the profile it reads and how many share it, a link to its script; Transform is one compact card;
  links ("pulls Caravan 0") below. Add behaviour: a search grouped Engine / This game, plus "New behaviour…", which
  writes a C# file from a template and adds it live through hot reload.
- **E6 The command bar** (Ctrl K): values, objects, actions and assets, grouped; takes asks once M12 has a provider. ✅ (2026-12-18; asks go to a folder agents watch, see STATUS)
- **E7 The inspector's rules:** profile header, changed-from-default dots, default marks on sliders, value history,
  filter, drawn previews (curve, arc, colour ramp). ✅ (2026-12-18; footfalls drawn by the Bards host through `EditorApp.ValuePreviews`)
- **E8 Then:** the change feed and timeline (shared with M12), floating and docking panels with per-project
  workspaces, live mode's overlays, and the editor moved from ImGui onto Kettle.UI. ✅ panels, workspaces and live
  mode (2026-12-18; the feed and timeline came with M12). The move onto Kettle.UI is its own piece: 🔨 its first slice
  (2026-12-18) moved the chrome — the top pill, the command bar and its results, the tool pill, toasts, the status
  line and live mode's caption — onto Kettle.UI (Kettle.UI gained a text field for it); Play needs no ImGui now. The
  panels, menus and tooltips are still ImGui and move next. Scenes (a dropdown beside Play/Edit, `scene` / `new-scene`
  commands, the hierarchy rooted at the scene) ✅ 2026-12-18. Still to plan: a project window (browse and change
  assets, Unity's Project window in Kettle's look); the hierarchy's Assets tab is the start of it.

**M12 — Live editing by agents (docs/Vision.md, "What the engine needs").** General features; an AI is one
client among the mouse, VR hands and scripts. Each gets a headless check (an edit script or a replay).
1. **The command layer made total.** Every edit is a named, undoable, saved command with a who (mouse, VR, script,
   agent, command bar, disk, peer); nothing edits state around it.
2. **The change feed.** A live stream of what changed, by whom, in which file, each with a revert.
3. **The undo timeline with checkpoints.** Named checkpoints, going back to one, and reverting one change while
   keeping later unrelated ones.
4. **Selection and pointing as context.** What is selected, hovered, looked at or pointed at (desktop or VR), readable
   by any client, so "this" and "over there" resolve.
5. **The query API.** Ask the running world things (objects near a point, which zone, a component's values, frame
   time by system) without a screenshot.
6. **Safe live edits with rollback.** An edit that throws, or drops the frame rate past a limit, is reported and
   rolled back; the game keeps running.
7. **The jobs panel.** Background agents' work in progress, their branches and what landed, with screenshots.
8. ~~Pluggable voice input~~ — built, then removed with the sentence grammar (2026-12-18, the user's call): the engine
   doesn't parse language. In its place, **one activity feed for every source** (the mouse, the command bar, an
   agent or the inbox, a script, a file changed on disk or by git, a hot reload, a peer): who, what, when, revert, a
   click that selects and frames, toasts at rest, filters by source, the target outlined a moment. ✅ check:
   `activity-feed` (a mouse drag, an inbox file and a file changed on disk all land in the feed).

**M13 — Animation (`Kettle.Animation`, core).** Skinned meshes driven by clips; blending, a state machine with
transitions and parameters, events, root motion, simple two-bone IK, curves and tweens. Bards poses its characters in
code, so the checks use a model the engine imports (M14) or one generated by a test tool; headless shots of poses at
set times.

**M14 — Model import: glTF (core).** `.gltf` / `.glb`: meshes, PBR materials onto the engine's lit shader, textures,
node hierarchies as prefabs, skins and animations into M13. FBX stays a converter step. A headless check imports a
model and renders it.

**G — Projects first-class (2026-12-18, the user: Kettle should make other games too).** Order: G1, S1–S3, G2–G4, S4.
1. **G1 Projects and one `kettle` executable.** A project is a folder with `kettle.project.json`: name, version, start
   scene, scene list, the game's assembly (or script folders), plug-ins, settings, target platforms; a project can be
   Unity-compatible ("compat": { "unity": { "root": … } }: its assets are a Unity folder read in place). `kettle run`,
   `kettle edit`, `kettle build <folder>` (hosts/Kettle, the generic host in src/Kettle.Host). Bards is
   `projects/bards`: its game build, and its glue (editor workspaces, world plan tools, VR quality) as the plug-in
   `Bards.Plugin`. hosts/Bards stays as a thin development host (the same host with Bards compiled in) so `dotnet run`,
   `dotnet watch` and the checks keep working.
2. **G2 `kettle new <folder>`:** a scene with a camera, a light and ground, a scripts folder with one example
   behaviour, default settings (input map, quality, theme), README notes; it opens in the editor and runs at once;
   scripts hot-reload. New projects use Kettle's own formats and API; compat is an option a project turns on. ✅ (default settings 2026-12-18)
3. **G3 The editor's project switcher:** *Open project…*, *New project…* and recent projects in the menu and Ctrl K;
   the scene dropdown lists that project's scenes.
4. **G4 A second game from scratch** in a folder outside both repositories (a different kind of game, its own
   scripts, settings, data, generated art and UI, nothing from Bards), built with `kettle build` into a clean-folder
   exe and screenshotted. Every gap it hits is an engine fix, not a special case.
Also: the terrain tools move out of the compat layer into a `Kettle.World` module fed by the project; the Sandbox
defaults to its own neutral shaders; a check fails if `src/Kettle.*` or the `kettle` executable mention a path under
the Bards folder. ✅ all three (2026-12-18): `src/Kettle.World` holds the edit data, the edit file and the height maths with no
Unity types; the project names its world files and behaviours ("world" in kettle.project.json); the Sandbox uses
Kettle's shaders unless `--project` names Bards; `tools/check-paths.ps1`.

**S — Shipping on Steam (2026-12-18, the user's top priority).**
1. **S1 A standalone Windows build:** `tools/build-game.ps1` / `kettle build` / File > Build / `build` in Ctrl K: the
   engine self-contained (win-x64, ReadyToRun), the game in Release without DEVELOPMENT_BUILD, every asset packed
   under Content (never reading the project at run time), shaders compiled ahead of time, no edit layer or editor
   unless asked, logs and crash files in AppData, the version from the project, `--version` or a file. Checked from a
   fresh folder with the project and the engine blocked.
2. **S2 Steam:** Steamworks on in release builds (app 5582170), steam_appid.txt only in development, persona names;
   then Host/Join over Steam's relay (lobbies behind the same room codes, LAN codes as the fallback).
3. **S3 Upload:** `tools/steam-upload.ps1` writes the app build and depot scripts from Bards'
   `BuildPipeline/Steam/steam.config.json` and runs steamcmd on the S1 folder to a beta branch (default "kettle",
   never "default"), reusing steamcmd's cached login; a dry run (Preview) until the user runs it.
4. **S4 Look parity with Unity** at matched cameras and times (golden afternoon, noon, dusk at the castle, the swamp,
   the bard close up, the map screen), every visible difference listed and fixed in order of impact.

**M11 — Leaving Unity: the format converter (planned since 2026-12-18; compat is a bridge, see "The direction").**
It runs once Kettle runs Bards at parity (S4) and the Kettle editor covers the work Unity did, on a Bards branch and
with the user's say-so (never Bards' `main`). Until then both engines run off the same Unity-format files. Then one tool run
(`tools/Convert`, idempotent, dry-run by default, writes a report) moves the project to Kettle's
own formats, keeping every asset ID so references survive:
- **Keep as they are:** `.inputactions` (already plain JSON), `.shader` / `.hlsl`, the plan JSON,
  sound-font recipes, PNG / WAV / SF2 / MIDI files.
- **Keep the IDs, simplify the storage:** `.meta` GUIDs stay the asset IDs (sidecars or one index
  file, decide then); import settings that still matter move into Kettle's own sidecar.
- **Convert:** `.asset` ScriptableObjects → clean Kettle data files (same values, type name and
  references by ID; no hide flags or `fileID` noise); `.unity` scenes and `.prefab`s → Kettle scene
  and prefab files (overrides as readable field paths); `ProjectSettings` that the engine reads
  (layers, tags, the physics collision matrix, time step, quality) → one Kettle project settings file;
  TMP font assets → Kettle font files (atlas + metrics).
- **Delete** (listed in the report, removed only on the user's say-so): `Library`, `Packages`,
  `UserSettings`, `ProjectSettings` after conversion, `.meta` files if IDs move to an index.
- The Unity readers stay in the engine as **importers**, so any other Unity project can come over
  the same way. Round-trip test: convert, load, render the same screenshots as before converting.
- **Code**, as a separate later step: one automated, compiler-checked pass renames the compat
  layer's namespaces (`UnityEngine` etc. → the engine's own) in game code; APIs are reshaped
  file by file afterwards. Before the engine is published as open source, the compat layer ships
  under a neutral name (e.g. `Kettle.Compat`), never as a library named `UnityEngine`.
