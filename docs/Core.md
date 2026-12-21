# The core of a game engine — what Kettle keeps, what it leaves out

Written 2026-12-18. Most Unity games, Bards included, are built from the same few simple parts.
Unity also ships two or three of most of them (old and new, 2D and 3D, three render pipelines,
three UI systems), plus services most games never touch. Kettle has **one of each part**, done
well.

**Kettle is for more than Bards.** The user means to make other games with it. So the core parts
below are general-purpose: built so any 3D game, and later 2D, could use them, with nothing
Bards-specific in them. Bards is the first game and the test bed. What only Bards needs (the
world generator, muses, the synth) stays in Bards' code, or in an optional module. The
*Unity-compat layer* still grows only from what Bards calls; the *engine* is designed for
games in general. When a new game needs something missing, we add it as a module (see "Ready
to add"), and that's part of owning the engine.

Counts below are from Bards' runtime scripts (`Assets/Scripts`, 449 files) on 2026-12-18.

## The core (fifteen parts)

| # | Part | What it is | Kettle has |
|---|------|------------|-----------|
| 1 | **Loop & time** | The frame: input → fixed steps → update → late update → render → audio. Time scale, pause, step, one shared clock (music and network time ride it). | `Kettle.Core` |
| 2 | **Objects** | Entity + components + a transform hierarchy, with lifecycle callbacks (`Awake` / `Start` / `Update` / `OnEnable` …) and an explicit execution order. It's Unity's model, kept because it's simple and familiar. No ECS. | `Kettle.Core` |
| 3 | **Scenes & prefabs** | A scene is a file of objects; a prefab is a reusable piece of one, nested, with per-instance overrides. Load, unload, additive. | `Kettle.Core` (Unity YAML now, Kettle text after M11) |
| 4 | **Assets & data** | One asset database: stable IDs, references between files, text formats, file watching and live reload, model import (glTF; FBX through a converter), textures, audio files. Tuning profiles and design tables (the ScriptableObject role) are first-class. | `Kettle.Core/Assets`, `Serialization` |
| 5 | **Rendering** | Cameras, meshes, materials and shaders, lights and shadows, instancing, skinned meshes, lines, particles, sky and fog, post-processing, render textures, a frame graph of passes. **One pipeline.** | `Kettle.Render`, `Kettle.Shaders` |
| 6 | **Physics** | Rigid bodies, colliders (box, sphere, capsule, mesh, heightfield), triggers, raycasts, sweeps and overlaps, contacts, layers. **One physics engine, 3D.** | `Kettle.Physics` (Jolt) |
| 7 | **Audio** | Sources, 3D falloff, a mixer, filters, sample-accurate scheduling, a DSP callback for synths. | `Kettle.Audio` |
| 8 | **Input** | Devices, then actions with bindings (keyboard, mouse, every gamepad family, VR controllers), rebinding, and the glyph to show for a binding. **One input system.** | `Kettle.Input` |
| 9 | **UI** | One system for game HUD, menus, world-space and VR panels, and the editor's own chrome eventually (`docs/UI.md`). | `Kettle.UI` |
| 10 | **Animation** | Skinned meshes, imported clips, blending, state machines, events, root motion, IK, curves and tweens, procedural posing. Core, because most games need it (Bards happens to pose everything in code). | `Kettle.Animation` (to build) |
| 11 | **Networking** | Ownership, replicated state (variables and lists), streams (RPCs) for voice and notes, server time, sessions and transport. | `Kettle.Net` |
| 12 | **World** | Heightfield terrain, the plan-driven world generator and its edit layers (`docs/TerrainEditor.md`), streaming later. | compat Terrain + T1–T6 |
| 13 | **Editor** | The game with tools on top: hierarchy, inspector, scene view and gizmos, the command layer, undo timeline, save, console, profiler, change feed (`docs/Goals.md`). Play and Stop like Unity, without its costs (`engine/PLAN.md` §4). | `Kettle.Editor` |
| 14 | **Diagnostics** | Logs, a profiler with markers, headless runs, screenshots, input record and replay, the query API. Kept agent-usable. | `Kettle.Core/Diagnostics` |
| 15 | **Platform & build** | Window, GPU device and audio device per platform, packaging (Windows / Steam first; Mac, iOS, Switch later), XR runtime (OpenXR). | SDL3 + `hosts/` |

Scripting isn't a separate part. It's C# against parts 1–2, with hot reload.

## What we leave out (Unity's bloat)

- **Duplicates:**
  - Built-in / URP / HDRP plus the SRP abstraction: one renderer.
  - uGUI / UI Toolkit / IMGUI: one UI (`OnGUI` in 4 files, dev tools only, runs on a thin shim).
  - Legacy Input Manager plus the Input System: one input.
  - PhysX plus Box2D plus DOTS physics: one physics engine.
  - Legacy particles plus VFX Graph: one particle system.
  - Mono plus IL2CPP: .NET (NativeAOT where needed).
- **Systems Bards doesn't use (0 files), left out until a game needs them** (some are in "Ready to
  add" below, built properly when they come):
  - Animator and Mecanim, Timeline, Cinemachine
  - NavMesh
  - Addressables and AssetBundles
  - UI Toolkit, VFX Graph
  - Lightmapping and baked GI
  - 2D physics and sprite tooling
  - DOTS and ECS
- **Thin replacements:**
  - `Resources.Load` (7 files) reads by name from the asset database.
  - Coroutines (3 files) are a small scheduler on the loop.
- **Services:** analytics, ads, cloud build, Unity Gaming Services. Bards' one use (Relay and
  sessions) gets a Steam or self-hosted equivalent behind the same calls.
- **Editor machinery:** domain reload, play mode, asset import pipeline caches, the Package
  Manager's sprawl, `.meta` files (after M11), and serialization quirks (no dictionaries,
  `SerializeReference`). The editor is the running game, and assets are text files read
  directly.

## Ready to add: what other games commonly need

Not built until a game asks for one, but the core leaves room for each: a clear seam, nothing to
undo. In rough order of how often games need them:

| Module | What | Fits onto |
|---|---|---|
| **Save & load** | Versioned save files, slots, cloud saves (Steam), autosave | Objects + Assets (same serializer as scenes) |
| **Navigation** | Navmesh bake from colliders, pathfinding, steering and avoidance | Physics + World |
| **Localization** | String tables, plural rules, fonts per language, right-to-left text, a pseudo-locale for testing | UI text |
| **2D** | Sprites, atlases, tilemaps, 2D physics (Box2D), pixel-perfect camera | Rendering + Physics |
| **World streaming** | Load and unload by distance, big worlds, origin shifting | Scenes + World |
| **Gameplay kit** | Timers, tweens, state machines, events, a dialogue runner, cameras (a Cinemachine-like rig) | Objects |
| **VFX** | GPU particles, decals, trails, a node or data-driven effect authoring | Rendering |
| **Audio authoring** | Banks, events, randomised containers, music layers and transitions, snapshots | Audio |
| **Accessibility** | Text scale, colour-blind modes, subtitles, remapping, screen-reader hooks for menus | UI + Input |
| **Platform services** | Achievements, leaderboards, rich presence, workshop/mods, crash reports | Platform |
| **Console & mobile** | Switch, iOS, Android back ends; touch input; suspend and resume | Platform + Input |

## Rules this gives us

- **One of each.** Before adding a second way to do something, improve the first.
- **A part earns its place.** Something a game will use, with a headless check. No speculative
  subsystems, but design each core part for games in general, not Bards' corner of it.
- **Engine and game stay apart.** Nothing in `src/Kettle.*` names Bards. Game code and its
  editor tools live with the game; a second game should only need a new host.
- **Every part is live-editable and command-driven** (`docs/Goals.md`): its state is readable
  through the query API, its edits go through the command layer and save to files.
- **Small enough to read.** One agent should be able to hold any single part in its head. Split
  a part before it outgrows that.
