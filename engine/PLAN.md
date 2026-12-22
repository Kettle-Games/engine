# Kettle — the engine plan

**Summary**
- Kettle, built native-first in `engine/` on branch `next`; it replaces `main` when the user decides
  (`docs/ReplacingMain.md`). A general engine: Unity's names in the API and the Unity converter (`modules/Unity`) are a
  bridge for bringing projects in, and what only one game needs lives in its port (`ports/<game>`).
- Layers, arrows only pointing down: **shells** → **kernel** → **runtime** → **platform layer** → SDL3, .NET 10, Jolt.
- Two programs: `kettle-player` (runtime + platform, compiled ahead of time, ships) and `kettle` (the editor: all layers).
- Commands write **saved (authored)** data; the **live** game derives from it; scripts change live state only.
- Play and Stop, like Unity (decided 20 Dec, replacing "no play mode"): kernel commands with the runtime's stopped and
  running states, shared in sessions. Play is instant, edits made while running can be kept per object, and pause,
  step, slow motion, reset object, restart and bookmarks are kernel commands too.
- One project builds for every platform: `kettle build --target X` or build all, no "active target".
- Milestone 5 is **Meadow**: a tiny game shaped live by a command script, proved headlessly on Linux (lavapipe).
- Every module has the same shape (runtime / kernel / shell parts + `module.json` with checks and a size budget).
- Approved by the user on 2026-12-19 (relayed by the Coordinator). Reference: the user's plan page
  (claude.ai artifact QS4SbHHUYmTuQTpfu87Wde) and engine study (SNCbYRpKqFS3P4WVTgh5CC).

## 1. Goal

The engine the 2026-12-18 direction describes (`docs/Goals.md`; the old engine's plan is in `docs/archive/old-engine/`): the command model first, saved
and live separate by construction, Play and Stop without Unity's costs, an API familiar to Unity developers but none of Unity's formats or
edge cases, libraries for the commodity parts, feel before parity, every platform reachable from day one.

**Meadow done (milestone 5)** = `kettle --headless --project ../engine-meadow --script checks/shape.kcmd` on Linux
builds the scene, plays scripted input (the character walks and jumps), runs scripted commands, and writes the saved
scene, screenshots and a state dump. The check passes when the saved file holds exactly the commands' edits and never
the character's movement, a reload rebuilds the same saved state, and `kettle-player` contains no kernel or shell code.

## 2. Folder layout

```
engine/
  Kettle.slnx  Directory.Build.props  Directory.Packages.props (every library version pinned)
  PLAN.md  STATUS.md  QUESTIONS.md  THIRD_PARTY.md
  platform/Kettle.Platform      the only code that knows the device: window, GPU device, files, threads,
                                 input devices, pause/resume. SDL3 types never leave it.
  runtime/Kettle.Core            loop & time, values, the scene format, objects & components, live scenes
                                 (owned by `Runtime`), jobs, the recorder hooks, diagnostics
  kernel/Kettle.Kernel           commands, history & timeline, change feed, queries, selection, file commands,
                                 playback commands, the command log and the recording stream
  modules/<Name>/                the standard module shape:
    module.json                  name, version, depends, checks, size budget
    Kettle.<Name>/               runtime part (ships)
    Kettle.<Name>.Kernel/        commands and queries it adds (optional)
    Kettle.<Name>.Shell/         panels and gizmos it offers shells (optional)
    (Render, Physics, Input, Audio, UI, Animation, Net, Terrain, Capture, XR …)
  shells/Level, shells/Studio    editor shells (hold no game state)
  pipeline/Kettle.Pipeline       import, cook (per platform, content-hash cache), script compile, targets, package
  hosts/Player                   kettle-player: runtime + platform, NativeAOT
  hosts/Editor                   kettle: everything, JIT (hot reload)
  ../engine-meadow               Meadow (its own repository): kettle.project.json, scenes/, scripts/, checks/*.kcmd
  checks/Kettle.Checks           the headless check runner (exit 0 = all pass), budgets included
  ci/engine.yml                  the CI workflow; the Coordinator places it in .github/workflows/
  docs/                          module pages (one short page per module), status screenshots
```

Checks enforce the arrows: shells → kernel → runtime → platform; the pipeline uses runtime data types only;
`kettle-player` references no kernel, shell or pipeline assembly.

**Threading (decided at N0):** game logic, phases and the kernel run on the main thread in a fixed order. Rendering
preparation, physics, audio mixing, loading and cooking run on worker threads through one job system. Clients on
other threads (inbox watcher, network, file watcher) post into a queue the main thread drains at the start of a frame.

**Ahead of time from day one:** `kettle-player` is published with NativeAOT in CI; no runtime code may need the JIT
(no `Reflection.Emit`, no runtime compiling). Hot reload and the script compiler live in the editor program only.

## 3. Core types

**Runtime (Kettle.Core):**
- `ObjectId`: random 64-bit, written as 16 hex digits. Never reused; merge-safe across branches.
- `Value`: JSON-shaped (null, bool, number with its exact text, string, array, object). Typed by the field it is
  bound to: `[x, y, z]` for a vector, `"#7DB35A"` for a colour, `{"$ref": id, "path": "World/Oak"}` for a reference.
- `SceneData` → `ObjectData` (id, name, parent ref, components in order) → `ComponentData` (id, type name, **only
  the authored fields**; a missing field uses the code default). Several components of one type are allowed: address
  the first as `Oak.Collider.size`, others as `Oak.Collider[1].size` or by name.
- `Runtime`: owns the **live scenes**. `LiveScene`: built from `SceneData`; objects can be created, destroyed,
  reparented and have fields set; runs the phases; answers live reads. It knows nothing about "authored".
- `Entity` (live object: id, name, parent/children, transform) and `Behaviour` (base of every component; public
  fields are authorable). `Transform`: position, rotation (authored as Euler degrees), scale.
- Deterministic mode (optional): fixed order, fixed step, seeded `Random` per scene.
- Scenes load in sections on worker threads, from the first scene milestone on.

**Kernel (Kettle.Kernel):**
- `Command`: create, delete, rename, reparent, add/remove component, set/clear field, group; file commands (create,
  rename, move, duplicate, delete); playback commands (below); build. `Apply` validates first, changes the saved data,
  emits `Delta`s and returns its **inverse**. A failed command changes nothing.
- `History`: entries (seq, who, label, forward, inverse); undo, redo, named checkpoints, back to a checkpoint, revert
  one entry while keeping later unrelated ones (refused, with the reason, if a later entry depends on it).
- `ChangeFeed`: every entry and its deltas, pushed to subscribers; the live bridge is one subscriber.
- `Who`: mouse, vr, script, agent, bar, disk, peer, check — on every entry.
- `LiveBridge`: deltas → live calls (live follows at once, then `OnFieldChanged(field)` runs). Reset to saved per
  field, object or scene. `Diff()` lists fields where live ≠ saved. Flags fields only read at startup.
- `Query`: by name/path/id, children, objects with a component, saved and live values, near a point; files by name,
  type and label; what uses what (the same graph decides what a build includes).
- `Selection`: selected, hovered, pointed-at, readable by every client.
- **Command log on disk** as you work: a killed editor reopens with nothing lost.
- **Recording**: one stream of inputs, commands and random seeds, for replays, bug repro, offline render and netcode.

**Rules:** commands write saved data and live follows; scripts write live only; save writes saved data only;
undo, redo and revert go through the feed. Shells hold no game state, so switching shells is one command and loses
nothing, and two shells can run at once.

## 4. Play and Stop, and playing while editing

Decided 2026-12-20 by the user's editor design, replacing the first plan's "no play mode": Unity's proven model, which
the user knows, with its order of execution. It's a runtime and kernel feature, not a shell one:
- **Runtime:** two states. Stopped, the scene is its saved base, built live so it can be seen, with engine components
  running and only `[ExecuteAlways]` scripts awake (Unity's edit mode). Play builds a fresh running copy and runs
  Boot, Awake, OnEnable, Start and the loop in Unity's order; Stop throws the copy away and rebuilds the base. A built
  game is always playing.
- **Kernel:** `play`, `stop`, `pause`, `step` and the rest are commands, so agents, scripts and every person in a
  session share them. "Save play mode edits" is per object: on, an edit made while running is a normal saved edit;
  off, it lasts until Stop, which offers to keep it. Edits made while stopped are saved at once, as always.
- **Shell:** only how it looks (the run pill, Editor | Game). A shell can hide it, for example by playing on open for
  an always-running feel.
- **Better than Unity:** Play is instant (no compile, domain reload or scene copy), a script's run-time changes are
  never mistaken for edits, edits made while running aren't lost unless you choose, and Stop never touches saved work.


Start-up sequence: **1 Boot** the game (`Game.Boot`) → **2 Load** the scene → **3 Awake, then Start** per object →
**4 the loop**. Kernel commands, each with a headless check:
- `pause`, `resume`, `step` (one frame), `speed 0.25` (slow motion).
- `reset Oak` — rerun that object's Awake/Start from saved data.
- `restart scene` — throw live state away, rebuild from the saved files, rerun Awake/Start; assets stay loaded.
- `restart game` — the same, plus `Boot`.
- `bookmark "boss"` / `jump "boss"` — save a live moment and come back to it with every later edit applied.
- Game-code rule: no game-wide state in statics. A restart that leaves statics changed is warned about.

## 5. Lifecycle (Unity's names, Kettle's own engine)

`Game` (optional, named in the project): `Boot(ctx)`, `OnSceneLoaded(scene)`, `OnReloaded()`.
`Behaviour` phases: `Awake`, `OnEnable`, `Start`, `FixedUpdate`, `Update`, `LateUpdate`, `OnDisable`, `OnDestroy`,
plus Kettle's `OnFieldChanged(field)` (a command changed a saved field) and `OnReloaded()` (code hot-reloaded, live
fields carried over). Order: `[Order(n)]`, then scene order. A behaviour that throws is reported once, switched off,
and the game keeps running.

## 6. File formats

**Scenes:** today's Kettle JSON scene format (root `docs/Formats.md`), upgraded once to version 2 with merge-friendly
rules, and shared by both engines:

```json
{
  "kettle": "scene",
  "version": 2,
  "name": "Meadow",
  "objects": [
    {"$id": "6f1c9a2be0d34a17", "name": "Ground", "components": [
      {"$type": "Transform", "$id": "a1…", "scale": [40, 1, 40]},
      {"$type": "Shape", "$id": "b2…", "kind": "plane", "color": "#7DB35A"}]},
    {"$id": "93a1d0e7b4c25f68", "name": "Crown", "parent": {"$ref": "0b2e47d1c9a8f356", "path": "Oak"}, "components": [
      {"$type": "Transform", "$id": "c3…", "position": [0, 2.2, 0]}]}
  ]
}
```

- One object per block, depth-first in sibling order. Stable string IDs. A reference stores the ID plus the last
  path, so either can repair the other. Lines over 120 columns are split one field per line.
- Every file carries `"version"`; readers upgrade old versions step by step, so nothing stops opening.
- `$`-keys belong to the format, as in version 1. A git merge driver for scenes comes later.
- `kettle.project.json`: name, start scene, scenes, scripts, game class, shells, modules, per-target overrides.
- Command scripts (`*.kcmd`), one command per line: `set Oak.Shape.color #3E8E41`, `create "Rock" in World`,
  `undo`, `pause`, `restart scene`, plus host directives that never enter history: `frames 60`, `hold W 30`,
  `shot a.png`, `dump a.txt`, `save`, `expect <query> <value>`.

## 7. Project files and the inspector

File commands and file queries are in the kernel at milestone 2 (a file keeps its ID through rename and move; delete
reports who still uses it). Each module registers editors for its file types in the same inspector as scene objects
(texture import settings and platform overrides, model meshes/materials/clips, materials with a live preview, audio
preview, data assets from their type). Scripts open in an external IDE. Each change is a command → background
re-import through the content-hash cache → live update. External changes (Photoshop, Blender, git pull) are watched
and re-imported the same way. The level shell gets a prefab palette and a small material/texture inspector; Studio
gets the full project window.

## 8. Rendering

One renderer, never separate pipelines. Quality tiers (low, medium, high, ultra) chosen from device capability flags,
overridable per platform. A render graph describes the frame: each feature is a pass declaring reads and writes;
tiers add or swap passes. Forward+ (clustered lights) by default; one PBR metallic-roughness material matching glTF;
post-processing in URP's order set by blended volumes; TAA and AMD FSR built in (DLSS, XeSS only as optional
modules). SDL3 GPU is the portable baseline; the GPU layer leaves room for direct back ends with ray tracing, bindless and
mesh shaders (milestone 15, designed 21 Dec in `notes/render.md`: Vulkan through Vortice.Vulkan first, then D3D12,
then Metal; paused until the user's PC test). No shader
stutter: background compile with a fallback, pipelines gathered and warmed at build and load. HDR output. Lighting
by tier: baked lightmaps and probes → runtime probes → ray-traced GI, from the same scenes. Shaders are written in
HLSL and compiled by DXC to SPIR-V and DXIL; SPIRV-Cross turns the SPIR-V into MSL for Metal (Slang's only NuGet
package was too young; revisit later). A game can add its own surface details to Kettle's shaders, and its shader
names map onto Kettle's (`docs/Shaders.md`). Textures cook to KTX2: BC7/BC5 on desktop, ASTC on mobile (Basis
Universal has no NuGet package).

## 9. Build targets (no active target)

Kettle ships default profiles for windows, linux, steamdeck, macos, ios, android, quest and web (consoles come from
private NDA target modules, never in the public repo). A profile sets the graphics API, texture formats, quality tier
and packaging. The project stores only the overrides it sets, on the same asset or setting next to the default.
`kettle build --target X` or `kettle build --all`; the kernel's `build` command lets any shell or agent start one.
The cook cache is per platform, keyed by content hash (source + settings + cooker version) and shared with CI.
Platform code uses per-target defines (`KETTLE_IOS` …); a check fails a build that uses an API its target lacks.
CI builds every ready target on each push (Linux runners: linux, steamdeck, android, quest, web; Windows: windows;
macOS: macos, ios). Signing keys are CI secrets. Previewing a device in the editor is an optional later feature.

## 10. Budgets (checked in CI from N0)

Player binary size (and each module's own size budget in `module.json`), startup time, frame time on Meadow, and
**zero allocations per frame** in the loop, renderer and audio. Going over fails a push like a broken test. Tracy
(BSD) is the always-on profiler.

## 11. Capture (milestone 8b)

Live capture (async GPU readback → a writer thread; no per-frame allocation). Offline render
by replaying a recording frame by frame with a fixed step: any resolution and tier, supersampling, accumulated motion
blur, audio rendered in lockstep (optional stems per bus), optional layers (no UI, UI only, depth). A cinematic camera
(paths, focus, dolly, photo mode) with camera paths and shot lists as versioned text files; a Mark key during play.
Kernel commands: capture start/stop, render replay, render shotlist; each output has a manifest (commit, scene,
recording, seed, settings). Every render is checked for dropped or black frames, EBU R128 loudness and A/V sync.
Outputs today: Y4M video, float WAV and PNG masters; MP4 through a user-installed ffmpeg, run as an outside tool.
Planned: share-ready MP4 and WebM with no install (the encoder is the user's decision: our own NuGet build or each
platform's encoder), 16-bit PNG/EXR masters, stems per bus, social presets and a replay buffer (`docs/Goals.md`, goal
4). No FFmpeg inside the engine.

## 12. Milestones, each with its headless check

Each ends in a commit, a push to `next` and a `STATUS.md` entry.

| # | What | Proof |
|---|---|---|
| 1 | **Foundations:** layout, module shape and manifests, threading and AOT rules, target profiles and `kettle build --target`, budgets, CI file | builds on Linux; `kettle-player` publishes with NativeAOT; one project builds for two targets; dependency-arrow check |
| 2 | **Kernel and saved files:** values, scene format v2 (read, write, upgrade), commands + inverses, history, feed, queries, selection, file commands, command log, recording stream, command language | every command applies, undoes, redoes and survives save + reload; a failed command changes nothing; a killed session replays its log |
| 3 | **The live scenes:** Runtime, entities, behaviours, Unity-named phases, the loop, live bridge, reset/restart/bookmarks, pause/step/speed, deterministic mode, sectioned loading | a script's movement is never saved and a command's is; each playback command's check |
| 4 | **Pictures:** platform GPU device (Vulkan/D3D12), render graph, Forward+ basics, PBR material, shader cook, screenshots | a lavapipe screenshot matches expected pixels |
| 5 | **Meadow** + both programs | the check in §1 |
| 6 | **Level shell:** palette, top-down snapped grid, Play from here, prefab palette, small inspector | scripted clicks reach the kernel only as commands; switching shells mid-session changes nothing |
| 7 | **Hot reload** (editor only): Roslyn compile, swap under running objects | behaviour changes, state survives, old load context collected; a compile error keeps old code |
| 8 | **Physics, input, audio** as standard modules | a ball rolls; the character stands on a rock; sound plays in order |
| 6b | **Changes and merging** (§16), right after 8 | two branches editing different objects, and different properties of one object, merge with no hand fixes; a real conflict comes back with both values |
| 8b | **Capture** (§11) | a replay renders to video with all render checks passing |
| 8c | **Live sessions** (§17) | two editors and an agent edit Meadow at once with no screen, all end with byte-identical saved files, and each one's undo removes only its own edits |
| 9 | **Ship to PC and Deck** | Meadow runs from a clean folder (Windows, Linux) |
| 10 | **Apple:** Metal, macOS, iPhone/iPad | Meadow on a Mac and an iPhone |
| 11 | **Studio shell** (Unity-familiar, full project window), with the Changes panel, before-and-after pictures of scene changes, history and locks in both shells, and a CI check that posts those pictures on pull requests | both shells edit the same game |
| 12 | **Android and Quest** | Meadow on a phone and a headset |
| 12b | **Networking** (rooms, synced objects, RPCs, Steam relay), **full UI, animation, terrain, XR** as modules carried over from main | each module's checks pass; two players join Meadow |
| 13 | **Bards moves over** (converter for scenes and scripts) | Bards plays on this engine; then `next` replaces `main` when the user decides |
| 13b | **A general engine** (21 Dec): Bards-only code moves to `ports/bards` (shader names, roads and masonry, scatter, the try tool) | the `engine-names-no-game` check passes; Bards looks the same |
| — | **The user's PC test** | Bards played on the user's Windows PC; gates milestone 15 |
| 14 | **Web** (`docs/Web.md`: needs SDL and Jolt built for the browser ourselves) | Meadow in a browser tab |
| 15 | **Ultra tier:** direct back ends, ray tracing (designed; paused until the PC test) | ultra-tier screenshots on capable hardware |
| 16 | **The flagship goals' gaps**, in the order at the end of `docs/Goals.md` (agent tools first, already started) | each goal's checks |
| — | **Alongside:** consoles and web research | a written answer before milestone 5 |

## 13. Libraries (from the engine study; each licence re-checked when added to `THIRD_PARTY.md`)

The engine study's list, kept as options. What is actually used, with licences, is `THIRD_PARTY.md`.

System.Text.Json (source-generated) and MemoryPack; zstd; XxHash128; SDL3, later Vortice and SharpMetal; Slang;
SharpGLTF; ufbx; meshoptimizer; KTX-Software and Basis Universal; Jolt; Box2D v3; DotRecast; Steam Audio; HarfBuzz
and FreeType; AccessKit; LiteNetLib; Steamworks.NET; Tracy; Sentry native; AMD FSR; capture encoders (§11). Added
only when the milestone that uses one starts. NuGet only; where a library has no NuGet package it is noted in
`QUESTIONS.md` before anything else is done about it.

## 14. Copied from main vs written fresh

**Copied and cleaned:** the SDL3 GPU device and the Vulkan path (`src/Kettle.Render/Gpu/GpuDevice.cs`,
`src/Kettle.Shaders/Compiler/DxcNative.cs`, `Spirv.cs`, as merged into main from `main-kgnoj1`), the Jolt wrapper
(`src/Kettle.Physics`), input recording (`src/Kettle.Input`), UI text and shapes (`src/Kettle.UI`), and the ideas and
naming of the command, undo, feed and query code in `src/UnityCompat/Editing`, minus Unity types. Networking, UI,
animation, terrain and XR come over at 12b.
**Written fresh:** values, the scene format v2, commands with inverses, live scenes and phases, the live bridge,
hosts, the pipeline and build targets.

## 15. Running and checking on Linux in the cloud

.NET 10 SDK and Mesa lavapipe are installed here; SDL3, DXC and Jolt ship Linux natives on NuGet; clang is present
for NativeAOT. GPU checks use SDL's offscreen video driver and lavapipe with throttled frames in flight. Every kernel
and runtime check is pixel-free (state dumps, feed logs, saved files) and runs in seconds; pixel checks run when
Vulkan is present and are skipped with a note when it isn't.

## 16. Changes and merging (milestone 6b)

- A source control interface in the kernel; underneath, the `git` program runs as a separate process. No libgit2 (GPL
  with a linking exception isn't on the allowed licence list).
- Kernel commands for the Changes panel: a list of changes in plain words from the command log; save checkpoint (a
  commit with a suggested message); get latest / share (pull and push, reloading only the objects that changed);
  branch and merge; history of any object, file or property; restore an object or file from an earlier checkpoint as
  an undoable command.
- A Kettle merge driver for scenes, prefabs and data files, registered through `.gitattributes`: objects matched by
  ID, each property merged separately, a conflict only when the same property of the same object changed on both
  sides. Conflicts come back as data the inspector can show side by side.
- `kettle new` writes a `.gitattributes` with LFS for image, model and sound types.

## 17. Live sessions (milestone 8c)

- `kettle serve` holds the project and gives each command the next number in one shared order. Editors apply their
  own edits at once and reapply them on top when another edit landed first. The last write to a property wins; edits
  that can't apply are refused with a message.
- Presence (selection, camera, follow), a change feed, soft locks while dragging or typing, hard locks through LFS,
  undo per person, roles (owner, editor, viewer, an agent limited to given folders), catching up from the command log
  after being offline. Only saved data is shared; each person runs their own game.

## 18. Backlog (from the Godot source study, `docs/research/godot/README.md`, 21 Dec)

Numbers are the study's: L = "What to learn", B = "Where Kettle can do better". Each item has an owner lane.

**Part A: robustness, now (engine lane).**
- A1. **Done for errors and crashes** (22 Dec): checks fail on any error log line or crash in the check process unless
  the check allow-lists it (`[Check(Errors = [...])]`, `ExpectLog.Error`). **Leak report done** (L21): `Leaks` in
  platform Diagnostics counts native things alive (physics worlds, audio outputs, open command logs; GPU objects are
  render's to hook) and unloaded script contexts still held; a check fails when it ends with more alive than it began,
  the runner fails on anything alive at exit, and the player logs "leak report: …" as an error at exit.
- A2. **Done**: warnings as errors in engine/ (a player built with a game's scripts keeps them as warnings).
- A3. An exception guard on every component callback: logged once with its stack, that component disabled, the game
  keeps running (L20). The editor host writes a crash file (version, GPU, recent log) and offers it next launch (B22).
  **Done**: phases, coroutines, Boot, UnityEvent listeners and systems are guarded and log errors; `CrashReport` in
  editor and player (the Studio toast is the editor lane's).
- A4. A component whose script doesn't compile keeps its saved fields through every write, shown as missing, and
  comes back when the type compiles (L3; goal 6's one silent data-loss path). **Done**: a gone type's behaviours are
  kept as data in hot reload and revived with their values when it returns; check `missing-script-write` keeps a
  typeless component and a field its type lacks byte for byte through edits, save, keep, reset, restart, set, remove
  and undo, stop and reopening (the inspector's "missing" label is the editor lane's).
- A5. Zero pipelines compiled at draw time: render counts them, a headless check fails when the count isn't zero (B14).

**Engine lane** (kernel, runtime, physics, input, audio, animation, player, pipeline):
- Physics: Jolt collision layers with a per-object mask, after Godot's `jolt_layers.cpp` (L7, credited in
  THIRD_PARTY.md); bodies added in batches, a shape rebuilt at most once a step, trigger exits then enters delivered on
  the main thread after the step (L8); a character controller on Jolt's CharacterVirtual that climbs stairs, with
  IsOnFloor/FloorNormal/PlatformVelocity, interpolation on by default and teleports detected (B17).
- Input: "just pressed" kept per frame and per physics step, circular rescaled stick deadzones, merged mouse motion
  (L13); runtime rebinding saved with conflict checks and glyphs, per-player devices, hold/double-tap/chord,
  switchable action maps, typed action handles (B18).
- Audio: **done**: a short fade when a sound stops, pauses or restarts, and in when it resumes mid-clip (4 ms,
  check audio-fades); volume ramps within a block (were in already); bus settings swapped by pointer and freed on the
  main thread (L12); play at an exact audio-clock time, a global voice budget with priorities, music transitions on
  the next beat or bar (B20).
- Animation: one mixing core under player and graph, method and audio tracks, IK and look-at as weighted modifiers, a
  Tween builder (L14); typed parameters and C# transition predicates, a live state view, inertialization (B19).
- Kernel and runtime: handles with a generation for commands, undo, queries and GPU resources (L1); source-generated
  reflection with typed hints (L2); format habits: random IDs, a version in every file, ordered upgrades, the lowest
  version that holds the file (L4); pause by inheritance (L5); owner-scoped unique names, autoloads, per-platform
  setting overrides, errors that name the fix (L6); hierarchy changes queued and applied at one point in the frame
  (B24); editor state in side tables keyed by persistent ID (B23); history that survives restarts, records who, and
  covers file moves and imports (B3); atomic writes and a journal written before each command applies (B4).
- Hot reload in the running game, two tiers: method-body edits through .NET Hot Reload, structural edits by a swap
  with state carried by Kettle's serializer, and an "unload blocked by X" diagnostic (B2).
- Stability: a leak report at exit that fails CI (L21), debug-only thread guards (L22), CI contracts (fast static
  checks first, the public API diffed against the last release, the editor opened headless) and `[Obsolete]` shims
  (L23, L24), a native crash net in shipped players (B22).
- Pipeline: automatic mesh LODs at import with meshoptimizer (L10; render picks them by screen-space error).

**Render lane:** background pipeline compiles when a material is set, a fallback shader instead of a wait, the
late-compile counter for A5 (L9, B14); LOD selection by screen-space error (L10); surface-only materials with a
`light()` hook (L11); one pipeline whose tiers never change a material's look (B13); device-loss breadcrumbs,
recreation and a D3D12/Vulkan fallback (B15); a depth-pyramid occlusion test and shadow sizes by budget (B16); golden
image comparisons (B21).

**Editor lane:** the viewport's instant G/R/S with axis locks, vertex snap, live material preview, drag to place,
camera piloting (L15); inspector revert arrows, favourites, section copy/paste, scrubbable numbers, automatic undo
names (L16); undo merging by command, target and field, closed on pointer release (L17); familiar keys and "save
branch as prefab" (L18); a theme from two colours and contrast, applied live, and floating docks (L19, B11); overrides
shown per field with revert and push-to-prefab (B5); authored versus spawned shown, with keep (B6); shared assets
shown with "make a copy" (B8); one Ctrl K search over commands, objects, assets, properties and settings (B9); undo
toasts instead of modal dialogs (B10); new objects where the camera looks (B12).

**Net lane:** agents as first-class users through `kettle mcp` (B25).
