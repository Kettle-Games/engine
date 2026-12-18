# Kettle Next — the plan (draft for the user's review)

**Summary**
- A native-first Kettle in `next/`, no Unity compat. Three layers + a content pipeline; arrows only point down.
- **Runtime** ships in every game and knows nothing of the editor. **Kernel** (no UI) owns commands, authored/live
  split, undo timeline, selection, feed, queries. **Shells** (panels/tools, swappable) only send commands.
- Two hosts: `kettle-player` (runtime only, ships) and `kettle` (editor host: kernel + shells, development).
- Authored data is text with stable IDs and is the only thing saved; live state is derived and disposable.
- First milestone "done": **Meadow**, a tiny stylised game with a character you control, shaped live by a command
  script, proved headlessly on Linux: script in → saved scene, screenshots and state dumps out.
- Checks run in the cloud on Mesa lavapipe (software Vulkan, already working here); pixel-free checks run everywhere.
- No code until this plan is approved. Questions at the end.

## 1. Goal and what "done" means first

Build the engine the 2026-12-18 direction describes (root `PLAN.md` › "The direction…", `docs/Vision.md`): the
command model first, authored and live separate by construction, no play mode, familiar-not-compatible API, libraries
for commodity parts, feel before parity.

**Milestone 1 is done when** `kettle --headless --project next/games/Meadow --script checks/shape.kcmd` on Linux:
- builds Meadow (ground, trees, rocks, pond, flowers, a character, a follow camera, sun and fog);
- runs scripted input (the character walks and jumps) and scripted commands (move a tree, recolour, add a rock,
  undo one, reset a field);
- writes the saved scene, PNG screenshots and a state dump;
- and the check passes: the saved file holds exactly the commands' edits, never the character's movement; reloading
  the file rebuilds the same authored state; the runtime host (`kettle-player`) references no kernel or shell code.

## 2. Layers, modules and folders

```
next/
  Kettle.Next.slnx  Directory.Build.props  PLAN.md STATUS.md QUESTIONS.md THIRD_PARTY.md
  src/
    runtime (ships)
      Kettle.Core        loop & time, ObjectId/Value, scene data + text format, entities, behaviours,
                         transforms, the live world, type registry, diagnostics (log, state dump)
      Kettle.Render      SDL3 GPU device (Vulkan / D3D12), meshes, the stylised forward renderer, screenshots
      Kettle.Input       devices → actions; recorded/scripted input
      Kettle.Physics     Jolt (N7)
      Kettle.Scripting   load the game assembly; swap code under running objects (collectible ALC)
      (later) Kettle.Audio, Kettle.UI, Kettle.Animation, Kettle.Net, Kettle.World, Kettle.Jobs
    kernel (editor only, no UI)
      Kettle.Kernel      commands + inverses, history/timeline, change feed, queries, selection & pointing,
                         the authored/live bridge (live follows, reset, diff), the command language
    shells (editor only, swappable)
      Kettle.Shell.Meadow  the first, deliberately small shell (N5)
      Kettle.Shell.Studio  the Unity-familiar layout (N10)
    pipeline (build/editor time)
      Kettle.Pipeline    import (glTF, PNG, audio), cook (HLSL → SPIR-V / DXIL / later MSL; textures later),
                         compile game scripts (Roslyn), package
    hosts
      Kettle.Player      `kettle-player`: runtime + cooked content. No kernel, shells or pipeline.
      Kettle.Editor      `kettle`: runtime + kernel + shells + pipeline; windowed or `--headless`
  games/Meadow/        kettle.project, scenes/*.kscene, scripts/*.cs, checks/*.kcmd
  checks/Kettle.Checks the headless check runner (exit 0 = all pass)
  docs/status/         milestone screenshots and dumps
```

Dependency rule (a check enforces it): shells → kernel → runtime → SDL3/.NET/Jolt. The pipeline depends on runtime
data types only. `Kettle.Player` may reference runtime modules only.

## 3. Core types

**Runtime data (Kettle.Core)** — what a scene *is*, readable by the shipped game:
- `ObjectId`: random 64-bit, written as 16 hex digits; never reused, merge-safe across branches.
- `Value`: none, bool, number, text, vec2/3/4, colour, object ref, list. Numbers keep the shortest round-trip text.
- `SceneData` → `ObjectData` (id, name, parent, children, components) → `ComponentData` (type name + **only the
  authored fields**; an unwritten field uses the code default).
- One component of each type per object (address: `Object.Type.field`). *(Question 1.)*

**Runtime live (Kettle.Core)**:
- `Entity`: id, name, parent/children, live transform (position, rotation quaternion, scale, cached matrix).
- `Behaviour`: base for every component; public fields are its authorable fields.
- `LiveWorld`: builds entities from `SceneData`; can set a field, create/destroy/reparent live; runs the phases;
  answers live reads. It has no idea what "authored" means.

**Kernel (Kettle.Kernel)**:
- `Command`: `create`, `delete`, `rename`, `reparent`, `add`/`remove` component, `set`/`clear` field, `group`.
  `Apply` validates first, changes the authored `SceneData`, emits `Delta`s and returns its **inverse**. A failed
  command changes nothing.
- `Delta`: one fine-grained change (kind, object, component, field, old, new).
- `History`: entries (seq, who, label, forward, inverse); undo, redo, named checkpoints, back-to-checkpoint, revert
  one entry while keeping later unrelated ones (refused, with the reason, if a later entry depends on it).
- `ChangeFeed`: every entry and its deltas, pushed to subscribers. The live bridge is one subscriber.
- `Who`: mouse, vr, script, agent, bar, disk, peer, check — on every entry.
- `LiveBridge`: the authored/live split. Deltas → live calls (live follows). Reset to authored per field / object /
  scene (scene = throw the live world away and rebuild). `Diff()` lists fields where live ≠ authored.
- `Query`: find by name/path/id, children, objects with a component, authored and live values, near a point.
- `Selection`: selected, hovered, pointed-at; readable by every client so "this" and "there" resolve.

**Rules:** commands write authored, live follows at once (and `Changed(field)` runs). Scripts write live only.
Save writes authored only. Undo/redo/revert are history operations that go through the feed like everything else.

## 4. File formats

One line-based text syntax for all Kettle files: `#` comments, one value per line, indentation for nesting, no
brackets to balance. A field change is a one-line diff.

```
kettle scene 1
name "Meadow"

object 6f1c9a2be0d34a17 "Ground"
  Transform
    scale = (40, 1, 40)
  Shape
    kind = plane
    color = #7DB35A

object 93a1d0e7b4c25f68 "Crown" in 0b2e47d1c9a8f356
  Transform
    position = (0, 2.2, 0)
```

- Objects depth-first in sibling order; `in <id>` names the parent by ID (renames never break links).
- Values: `1.5`, `true`, `"text"`, `(x, y, z)`, `#RRGGBB[AA]`, `@<id>`, bare words, `[a, b]`.
- Rotation is authored as Euler degrees `(x, y, z)`: readable and diffable.
- `kettle.project` uses the same syntax (name, start scene, scripts folder, game class).
- **Command scripts** (`.kcmd`), one command per line, used by checks, the command bar and agents:
  `set Oak.Transform.position (5, 0, -3)` · `create "Rock" in World with Shape kind=sphere` · `undo` ·
  `checkpoint "before hills"`. Host directives (never in history): `frames 60`, `hold W 30`, `shot a.png`,
  `dump a.txt`, `save`, `reset Oak`, `reload`, `expect …`.

## 5. Lifecycle and start flow (Kettle's own)

Answers the open question in root `QUESTIONS.md`. A project may name a **game class** (subclass of `Game`):
`Boot(ctx)` once before the start scene (replaces static init attributes), `SceneLoaded(scene)` after each live
build, `Reloaded()` after a code reload.

Behaviour phases, in order (Unity's nearest in brackets):

| Phase | When |
|---|---|
| `Setup()` | built from data (Awake) |
| `Begin()` | before its first tick (Start) |
| `Step(dt)` | fixed 60 Hz (FixedUpdate) |
| `Tick(dt)` | each frame (Update) |
| `AfterTick(dt)` | after all ticks (LateUpdate) |
| `Changed(field)` | a command changed an authored field (OnValidate, but live) |
| `Reloaded()` | code hot-reloaded, live fields carried over |
| `Teardown()` | removed or scene reset (OnDestroy) |

Order: `[Order(n)]` on the class, then scene order. A behaviour that throws is reported once, switched off, and the
game keeps running. *(Question 3: these names.)*

## 6. Milestones, each with its headless check

Each ends in a commit, a push to `next` and a `next/STATUS.md` entry.

| # | What | Headless check |
|---|---|---|
| N0 | Skeleton: solution, props, check runner, docs | solution builds; runner exits 0 |
| N1 | Runtime data + text format; kernel commands, inverses, history, feed, queries, command language | every command applies, undoes, redoes, round-trips through the file; failed commands change nothing (pixel-free) |
| N2 | Live world, phases, loop, live bridge (live follows, reset, diff), `Game` entry | milestone A: a script moves one object, a command moves another; save holds only the command; reload matches |
| N3 | Render on Vulkan/D3D12; pipeline cooks shaders; screenshots | lavapipe shot of a test scene, pixels sampled at known spots |
| N4 | **Meadow** + both hosts | the milestone-1 check in §1 |
| N5 | First small shell (Meadow's: a palette, place/move, the feed strip) on copied Kettle.UI | an edit script drives the shell's tools; only commands reach the kernel |
| N6 | Hot reload: Roslyn compile in the editor host, swap under running objects | edit a script, reload, behaviour changes, state survives, old ALC collected; a compile error keeps old code |
| N7 | Timeline: checkpoints, revert one, safe edits with rollback | multi-source scripted session |
| N8 | Physics (Jolt): bodies, colliders, character, raycast queries | a ball rolls down a slope; the character stands on a rock |
| N9 | Agents: inbox/outbox folders over the command language, selection as context | an inbox session round-trip |
| N10 | Studio shell (Unity-familiar layout, root `docs/EditorLook.md`) | edit-script driven screenshots |
| N11 | Pipeline: glTF/PNG import, package Linux + Windows player builds | a packaged player runs Meadow from a clean folder |
| N12 | Jobs & memory system | job graph + no-alloc frame checks |
| P1 | Consoles research (note only, no code) | — |

## 7. Copied from main vs written fresh

**Copied (adapted, Unity types removed):**
- `src/Kettle.Render/Gpu/GpuDevice.cs` + the Vulkan parts and throttled headless submit from `origin/main-kgnoj1`.
- `src/Kettle.Shaders/Compiler/DxcNative.cs`, the SPIR-V args and `Spirv.Link` from `Spirv.cs` (main-kgnoj1).
- Kernel logic from `src/UnityCompat/Editing` (`EditCommands.cs`, `Commands.cs`, `WorldQuery.cs`, `SafeEdits.cs`,
  `EditContext.cs`): the undo/feed/query ideas and naming, re-typed against Kettle data.
- `src/Kettle.Physics` (Jolt wrapper), `src/Kettle.Input` (recording), `src/Kettle.UI` (SDF text, shapes) at N5–N8.

**Written fresh:** the data model and text format, commands with inverses, the live world and phases, the live
bridge, Next's own small shaders (no ShaderLab parser, no DXIL reflection), hosts, the pipeline's script compile.

## 8. Running and checking on Linux in the cloud

- .NET 10 SDK (Ubuntu package) and Mesa lavapipe are installed and work here; SDL3, DXC and Jolt ship Linux natives
  in their NuGet packages (restore checked).
- GPU checks use SDL's offscreen video driver + lavapipe; frames in flight are throttled (as on main-kgnoj1).
- Every kernel and runtime check is pixel-free (state dumps, feed logs, saved files) and runs in seconds anywhere;
  pixel checks add screenshots when Vulkan is present and are skipped with a note when it isn't.

## 9. Open questions for the user

1. **One component of each type per object?** Simpler addressing (`Oak.Shape.color`) and cleaner files; a second
   light goes on a child. (Default: yes.)
2. **Own text format vs JSON** for scenes? Own syntax diffs and merges better and reads like the hierarchy; JSON is
   universal. (Default: own syntax, with a JSON export for tools.)
3. **Phase names**: Kettle's own (`Setup/Begin/Tick/Step/AfterTick/Teardown`) or Unity's (`Awake/Start/Update…`)?
   (Default: Kettle's own, with the Unity mapping in the docs.)
4. Shell before hot reload (N5 then N6), or hot reload first? (Default: as listed.)
5. Should the shipped player also hot-reload (modding), or only the editor host? (Default: editor host only.)
