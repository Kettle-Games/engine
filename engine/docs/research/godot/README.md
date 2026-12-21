# Godot, read from source: what Kettle can learn, and where Kettle can do better

Written 2026-12-21. Godot master, commit `1c20993` (2026-12-18), version 4.9-dev. Godot is MIT-licensed, so
Kettle can learn from its code and may borrow pieces of it, recorded in `THIRD_PARTY.md`. This is a source-level
study. The earlier "Modern game engines: a study for Kettle" (2026-12-18) surveyed nine engines from their
documentation; this one reads Godot's code, plus what Godot and Unity users actually complain about.

The detailed reports, with file and line references into Godot, are next to this file:

| Report | Covers |
|---|---|
| [core.md](core.md) | Object/ClassDB, signals, Node/SceneTree, scene files, resources, UIDs, import, settings, C# integration |
| [rendering.md](rendering.md) | RenderingServer, RenderingDevice and its graph, shader stutter, three renderers, lighting, GI, LOD, device loss |
| [systems.md](systems.md) | Jolt integration, character controller, audio, input, animation, navigation |
| [editor.md](editor.md) | Layout, inspector, undo, scene tree, import, command palette, viewports, running the game, click counts |
| [robustness.md](robustness.md) | Error handling, crash handlers, lifetime, threading, tests and CI, compatibility, platforms, releases |
| [pain-points.md](pain-points.md) | Godot's 2026 community poll (11,195 answers), most-upvoted issues and proposals, Unity complaints |

## The short answer

**Godot's size.** About 1.63 million lines of its own C++ (not counting bundled libraries). The biggest parts are
`modules` (353k lines), `scene` (331k), `editor` (322k), `servers` (184k) and `core` (172k). Kettle's native engine
in `engine/` is about 100k lines of C#, including its checks.

**Godot is good at** being small, fast to open and coherent. It has one reflection database that feeds the
inspector, serializer, docs and scripting, scenes stored as text, error messages that tell you the fix, a solid 3D
viewport, and now Jolt physics. Kettle must match all of this.

**Godot is weak exactly where Kettle is aimed.** In its own 2026 poll, the areas people are least happy with are
C# (36% "tolerable" or "unhappy", 45% among people who mainly write C#), asset import (22%), animation (20%) and 3D
(15%). 2D is close to solved (6%). Editor usability scores well (11%), so Kettle's editor has to be *clearly*
better, not just different.

**Much of Godot's complexity patches around two early choices:**
- **Saving packs the live tree and diffs it against defaults.** This is where its owner rule comes from: nodes made
  by code silently vanish on save. So do "editable children", the switch from paths to IDs that was added late, and
  scenes changing meaning when an engine default changes.
- **The game runs in a separate process.** This gives it a Remote tree that refreshes once a second, play edits that
  are thrown away, embedding done by reparenting an OS window, and C# reload in the editor only.

Kettle's design (commands first, the game always running, every edit written as made) removes both causes. That is
the real advantage, and it only pays off if the details below are done properly.

## What to learn from Godot (copy these)

### Data and objects
1. **Handles that can't dangle.** Godot's `ObjectID` and `RID` carry a generation, so a stale handle resolves to
   null instead of crashing. Kettle's commands, undo, agent queries and GPU resources should hold `(slot, generation)`
   handles, kept separate from the persistent IDs written to files.
2. **One reflection source for everything.** Godot's C# module already builds its property tables with Roslyn
   source generators. Kettle should do the same with *typed* hints (`Range(0, 1)`, `AssetRef<Material>`) instead of
   Godot's 46 hint kinds packed into strings. This is allocation-free, safe for NativeAOT, and readable by agents.
3. **Unknown types survive a round trip.** Godot's `MissingNode` and `MissingResource` keep the data of classes that
   can't load. With no Save step this is essential: a script that fails to compile must never lose its components'
   fields on the next write. Show them as "missing: FooController" in the inspector and restore them when the type
   compiles again.
4. **Format habits:**
   - Random, unordered IDs inside files, so merges don't collide (Godot's format v3).
   - A format version in every file and a clear refusal of files from a newer engine.
   - Ordered upgrade steps.
   - Writing the lowest format version that can hold the file.
5. **Pause by inheritance.** Godot gives each node a process mode (Inherit / Pausable / When paused / Always /
   Disabled) that children inherit. Pause menus work with no `timeScale = 0` tricks, and the editor overlay is simply
   "Always".
6. **Small conveniences:**
   - Owner-scoped unique names (`%Door`).
   - Autoloads, as global services with an explicit order.
   - Per-platform setting overrides (`key.windows`).
   - Error messages that name the fix ("Consider using `add_child.call_deferred`").

### Runtime systems
7. **Jolt collision layers.** Godot packs 32 layers plus a mask per object into Jolt's fast object-layer filters
   (`modules/jolt_physics/spaces/jolt_layers.cpp`). Kettle's current scheme can't give one object its own mask. Port
   this nearly as-is and credit it in `THIRD_PARTY.md`.
8. **Physics plumbing:** bodies added in batches, a shape rebuilt at most once per step, and trigger enter/exit
   events collected during the step and delivered on the main thread afterwards (exits before enters).
9. **Shader stutter handling, Godot's best recent rendering work.**
   - Every pass's pipeline for a mesh is compiled in the background when its material is set.
   - If the exact pipeline isn't ready at draw time, Godot draws with a general fallback shader instead of waiting.
   - Pipelines compiled at draw time are counted and shown as a monitor.
   - Shader caches are keyed by a hash of their inputs.
10. **Automatic mesh LODs** generated at import (meshoptimizer, MIT) and picked by screen-space error. This is the
    best zero-effort feature in Godot's renderer.
11. **Material authoring:** the user writes only surface values (albedo, roughness, normal) and the engine generates
    the depth, shadow and motion passes, plus an optional per-material `light()` hook. That hook makes toon and rim
    lighting easy, which suits stylised games.
12. **Audio safety:** a short fade when a sound stops (no clicks), volume ramps within each block, and bus settings
    swapped in by pointer and freed on the main thread.
13. **Input details:** "just pressed" kept separately for frames and physics steps, circular stick deadzones that
    rescale, and merged mouse motion.
14. **Animation:** one mixing core under both the player and the graph, method and audio tracks, rich transition
    options, IK and look-at as modifiers with an `influence` weight, and a fluent `Tween` builder.

### Editor
15. **Godot's 3D viewport is its strongest editor area.** Copy:
    - instant G/R/S (Blender-style) with axis locks;
    - vertex snap;
    - a live preview while dragging a material onto a mesh;
    - drag to place at the hit point;
    - piloting a camera.
16. **Inspector:**
    - revert arrows on every property;
    - favourites;
    - copy/paste of whole sections;
    - numbers you scrub by dragging;
    - automatic undo names ("Set X").
17. **Undo merging:** repeated edits of the same thing merge (Godot uses 800 ms and the action name). Kettle should
    merge by (command, target, field) and close the group when the pointer is released.
18. **Familiar keys:** Ctrl+A add, Ctrl+Shift+A instance, Ctrl+D duplicate, F2 rename, "Save branch as prefab", and
    asset moves that fix up references.
19. **Theme from two colours plus contrast**, and docks that float to a second monitor.

### Stability
20. **Log and continue.** About 21,000 `ERR_FAIL_*` guards return safely and name the failed condition. In C# this
    means each component callback runs inside a guard: an exception is logged once with its stack, that component is
    disabled, and the game keeps running.
21. **Leak report at exit** (objects, GPU resources), which fails CI.
22. **Debug-only thread guards.** Godot has 479 in `scene/`, and each says which thread to use.
23. **CI contracts:**
    - fast static checks run first and gate everything else;
    - an API change must be documented;
    - the public API is diffed against the last release, and every accepted break needs a written reason;
    - the editor is opened headless on a test project.
24. **Old method signatures kept available** (79 `*.compat.inc` files), all removable with one build flag. In C#
    this is `[Obsolete]` plus PublicApiAnalyzers.

## Where Kettle can do better

These are ranked by how much they set Kettle apart, with the evidence from Godot's source or its users.

1. **Edit while playing, and keep it.** In Godot this takes about 10 steps: play, switch to the Remote tree, find the
   node, tweak it, remember the value, stop, switch back to Local, find it again and retype the value. Remote edits go
   to a history that is thrown away. In Kettle it's one step, because the hierarchy *is* the live game. Unity is no
   better than Godot here.
2. **C# hot reload in the running game.** Godot reloads C# only in the editor process; its code says "we can only
   reload assemblies in the editor" (`modules/mono/csharp_script.cpp:467`). It gives up unloading after 1 second
   ("Failed to unload assemblies"), and only some field types survive. Unity's domain reload freezes for 12–14 s per
   script change. Kettle should use two tiers:
   - .NET Hot Reload for edits inside method bodies, with no reload at all;
   - for structural edits, a swap of the game's code, with state carried by Kettle's own serializer and objects
     matched by persistent ID;
   - plus an "unload blocked by X" diagnostic that names the culprit.
3. **One persistent history that records who made each change.** Godot's history lives in memory and dies when you
   close the scene. It has no author or names, can't undo file moves or renames, and changing an importer type wipes
   *all* of it (`editor/docks/import_dock.cpp:634`). An action across two scenes is an error by design. Kettle's
   history should survive restarts, record person, agent or script, cover file and import changes, and allow
   reverting one change on its own.
4. **No Save, and no data loss.** Godot has chains of per-scene "Save changes?" dialogs, saving when the window loses
   focus is off by default, and there is no autosave or crash journal. Kettle has no Save step. It also needs:
   - atomic writes (temp file, then rename);
   - a command journal written *before* each command applies, so a crash loses nothing and a session can be
     replayed;
   - disk changes from outside shown in History, not as a "Reload?" dialog.
5. **Overrides recorded as edits, not found by diffing.** Godot's save code calls its own logic "really convoluted"
   (`scene/resources/packed_scene.cpp:905`). Kettle's commands already know their target, so an override inside a
   prefab instance is written directly. On top of that:
   - stable IDs only, never paths;
   - override markers on each field, with revert and push-to-prefab;
   - no all-or-nothing "editable children" switch.
   Godot's top inheritance complaints (proposals #7649 and #317) and Unity's prefab-override complaints both land
   here.
6. **Authored versus spawned, shown.** Godot's invisible `owner` rule is its most-asked question ("my node vanished
   on save"). Kettle's hierarchy shows which objects live in a file and which were spawned at runtime (the "spawned"
   tag in `docs/EditorLook.md`), and editing a spawned object offers to keep it.
7. **Undo inverses generated, not hand-written.** Godot has 675 `create_action` sites and 1,756 hand-written undo
   calls, and a missed one is a bug. In Kettle, setting a field captures the old value, and create, delete and
   reparent snapshot the serialized subtree. No tool writes undo code.
8. **No "built-in versus external" resource trap.** In Godot, a material made inline is stored inside the scene and
   silently shared by duplicates; the cure is "Make Unique (Recursive)". In Kettle, every asset is a file from the
   start, sharing is shown ("used by 37 objects"), and one click makes a copy of its own.
9. **One search, backed by real commands.** Godot's command palette holds 76 of about 400 commands and runs them by
   faking a key press, so the result depends on focus. Nodes, files, properties and settings each have a different
   search. Kettle's Ctrl K should find commands, objects in every open scene, assets, properties ("fog density") and
   settings, all through the same commands agents use.
10. **No modal dialogs for undoable things.** Godot's editor has 188 confirm and accept dialogs, and asks before
    deleting even though delete can be undone. Kettle shows an Undo toast instead.
11. **Live theme and scale.** Godot needs a restart to change UI scale, and its theme is C++ code. Kettle's theme is
    data, applied live.
12. **New objects where you're looking.** Godot creates them at the parent's origin.
13. **One renderer.** Godot ships three (Forward+, Mobile, and a 40k-line GLES3 one), so users see "only available
    in Forward+" warnings. Kettle has one pipeline with quality tiers, and a rule that no tier changes how a material
    looks.
14. **Stutter as a test failure.** Add a "pipelines compiled late" counter and fail the headless check when it isn't
    zero. Godot only displays its count.
15. **Survive GPU device loss.** Godot crashes on Vulkan device loss after printing its breadcrumbs, and D3D12
    crash diagnostics (DRED) are still a TODO. Kettle should:
    - write a breadcrumb for each render pass;
    - try to recreate the device and re-upload assets;
    - fall back between D3D12 and Vulkan at startup and remember the choice.
16. **Occlusion and shadows with no tuning.** Godot's occlusion culling needs occluders placed and baked by hand, and
    its shadow atlas needs manual quadrant sizes. Kettle can use a GPU depth-pyramid test, and shadow sizes chosen
    automatically within a budget.
17. **A character controller with stairs.** Godot's `CharacterBody3D` can't step up stairs, and Jolt's
    `CharacterVirtual` sits compiled in but unused. Build on `CharacterVirtual`, keeping Godot's clear state API
    (`IsOnFloor`, `FloorNormal`, `PlatformVelocity`). Turn physics interpolation on by default and detect teleports
    automatically.
18. **Input that's finished:**
    - rebinding at runtime, saved, with conflict checks and button glyphs;
    - per-player devices;
    - hold, double-tap and chord interactions;
    - action maps that switch on and off;
    - typed action handles instead of strings.
    Godot has none of these built in.
19. **Animation with types and a live debugger.** Godot drives animation graphs with strings
    (`"parameters/x/conditions/y"`), and a broken graph fails silently. Kettle should use:
    - typed parameters, with C# predicates for transitions;
    - a live view of states and weights, with errors shown immediately;
    - inertialization as the default transition;
    - an explicit list of modifiers.
20. **Audio for music.**
    - Play a sound at an exact audio-clock time (Godot can't).
    - A global voice budget with priorities.
    - Music transitions on the next beat or bar, modelled on Godot's `AudioStreamInteractive`.
21. **Stricter checks than Godot's CI.** Godot fails CI on plain `ERROR:` lines only when a flag is set, and runs its
    project test with `|| true`. It has no golden-image tests and no editor tests. Kettle's headless checks should
    fail on any error log, crash or leak unless it is allow-listed, and compare screenshots against golden images.
    Kettle's screenshot and replay checks and its zero-allocation probe are already ahead of Godot.
22. **A crash report in shipped games.** On Linux, Godot compiles its crash handler out of release builds
    (`platform/linuxbsd/crash_handler_linuxbsd.cpp:42`). Kettle should keep a native crash net in release builds:
    write a crash file with version, GPU and recent log, keep symbols per release, and offer the report on the next
    launch.
23. **Editor data stays out of runtime objects.** Godot's runtime code has 270 `is_editor_hint()` branches and 509
    `TOOLS_ENABLED` blocks. Kettle's editor lives inside the game, so the risk is greater. Editor state (selection,
    notes, gizmos, where a value came from) belongs in side tables keyed by persistent ID, never in components.
24. **Hierarchy changes legal anywhere.** Godot errors with "Parent node is busy setting up children" when you add a
    child during setup. Kettle should queue the change and apply it at one fixed point in the frame.
25. **Agents as first-class users.** 18% of Godot users already use agentic coding tools and 5% a Godot MCP adapter.
    Godot's commands are keystrokes. Kettle's command layer serves agents, scripts and the editor alike.

## What Kettle can skip

- **A render server with a command queue.** Godot's separate render thread is still labelled "experimental" after
  4+ years (`main/main.cpp:3572`). Use direct objects, flat per-frame arrays, and jobs where needed.
- **Hand-written GPU backends and their render graph.** SDL3 GPU does this; that's roughly 25k lines Kettle doesn't
  write. Copy only Godot's debug switches (turn reordering off, force full barriers).
- **VoxelGI, SDFGI, visual shaders (about 26k lines), five tonemappers and an in-editor code editor.** Use sky
  ambient plus SSAO first, with lightmaps later if a game needs them. Offer SMAA as a non-smearing option next to
  TAA. Make the round trip with VS Code or Rider instant (LSP/DAP and jump-to-line) instead of building a code
  editor.
- **Thread groups in the scripting model.** Put parallelism in jobs (animation, culling, terrain).
- **A separate project manager window and downloaded export templates.** Open the last project, and make export one
  command through `dotnet publish`.

## Asset IDs: one index, kept (decided 2026-12-21)

Kettle keeps every asset's ID in one root file, `kettle.assets.json`. Godot uses per-file IDs and sidecars instead,
so the question was whether to follow it. The answer is no, because of what Kettle already has:
- The `kettle` merge driver merges the index by entry, so two people adding assets don't conflict.
- One file loads far faster than thousands of sidecars, and folders stay free of twin files.

The real gap was elsewhere. A file moved or renamed outside the editor (git, the file manager, an agent) got a new
ID, which broke every reference to it. Godot loses the link in this case too. Now `FileIndex.Load` pairs files that
went with files that appeared, and they keep their IDs:
- **By content first.** `.kettle/cache/files.json` (local, never committed) records each file's size and a
  fingerprint of its first and last 16 KB.
- **Then by a unique file name**, for a fresh clone with no cache.
- **Ambiguous cases get a new ID** rather than the wrong one.

A scene that uses a moved file is rewritten with the new path. Check: `files-moved-outside`.

## Must match before claiming parity

- **First impressions:** opens in seconds, a small download, no account.
- **Creating things:** text scenes, signals or events wired in the editor, drag-to-place, instant G/R/S and snapping.
- **Animation and 3D:** an animation player with tracks and blending, GPU particles, decent default lighting (sun,
  sky, shadows).
- **Shipping:** export to Windows, macOS, Linux, Android and the web (Godot's C# still can't export to the web, so
  Kettle can win there).
- **Small features users expect:** sub-second iteration, a profiler, a debugger, and localisation.
