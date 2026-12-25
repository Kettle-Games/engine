# Kettle — the flagship goals

Written 2026-12-21 from the user's own words; more may come. These are Kettle's flagship features: what makes it
unique and a clear improvement over other engines. This file is the one source for them (it replaces
`docs/Vision.md`); the plan page shows a copy. `engine/PLAN.md` is the order of work, `engine/STATUS.md` what works.
When two designs are otherwise equal, pick the one that serves these better. Before a feature is called done,
compare it with how Godot and Unity do it (`engine/docs/research/godot/`), so "better than others" is checked. Each goal has a measurable proof, so
"done" is a check, not an opinion.

1. **Fast iteration.** Compile and start times get out of the way.
2. **Live collaboration** with real people and with agents, in the same session.
3. **Shells and skins.** The editor is one kernel with any number of interfaces over it, so AI can mould a new
   interface when one is needed.
4. **Easy video and audio capture**, made for content to share on social media.
5. **Easy for agents to run and manipulate.**
6. **One shared history, no saves.** How Kettle handles changes and saving: every edit by anyone is kept in one
   history that lasts, there is no Save step, and no work is ever lost, not even in a crash.
7. **Outside AI tools drive the game live, voice included.** Kettle builds no voice feature: tools that already
   listen and act all the time plug in as agents and edit the running game.
8. **One project, every platform.** No "active target"; one project builds for all of them.
9. **Merging without conflicts.** Plain-text data merged per property, so people rarely clash.
10. **Lean, fast, and yours.** Small, quick, no hidden overhead, no fees and no vendor risk.
11. **Better terrain and UI** than the clunky systems in other engines.

Status words: **have** (on `next`, with a check), **gap** (planned work), **blocked** (needs a decision).

## 1. Fast iteration

How: Play and Stop are instant and run in the editor's own window, edits made while running can be kept, data
reloads live, code hot-reloads under the running game, and the shipped player is compiled ahead of time so it starts at once.

- **Have:**
  - Hot reload: scripts compile in memory (Roslyn) and swap under running objects, keeping their fields. A compile
    error keeps the old code running (`hot-reload`, `editor-reload`).
  - Every edit (mouse, command, script, agent, peer) shows on the next frame and is saved; nothing to enter or exit.
  - Player start budget: start to exit in 250 ms or less, checked on every push (`foundations`).
  - Bards' Overworld opens in about 0.1 s in the kernel.
  - The editor loop is timed in CI (`editor-loop`, `bards-editor-loop`). On a 4-core software-GPU machine: Meadow
    opens in 4.5–5 s, a script change runs in 0.55 s, Play in 0.01 s; Bards opens in 19–20 s, a script change takes
    8–12 s (compiling 100k lines), Play 1.6 s. Targets: open under 3 s, script change under 1 s, Play under 0.5 s.
  - Edits inside methods (lambdas and coroutines too) are patched into the running code with .NET's own hot reload:
    nothing reloads, and every object, field, static and running coroutine is kept. A script change on Bards now
    runs in about 0.5 s (was 8–12 s), Meadow 0.45 s.
  - Compiled scripts are cached between opens, and the compiler is warmed in the background: Meadow opens in 1.2–1.4 s
    (was 4.8), Bards in 6–8 s (was 18).
  - New scripts, types, methods and fields are added in place too: a new Bards script in 0.46 s (was 9 s), a method in
    0.34–0.44 s, a field in 0.34 s (was about 5 s; live objects get its initial value).
  - A full reload keeps everything: every field (the game's own objects rebuilt, shared references kept), statics,
    event handlers rebound, OnDisable/OnEnable in Unity's order, one line saying what was carried. Bards: 426 behaviours
    swapped, 210,885 fields, 262 statics, 102 handlers carried, nothing dropped (`reload-state`).
- **Gap:**
  - Bards opens in 6–8 s on a second open (the cache took off 12 s; the rest is its 21k-object scene, the renderer and
    the first draw); Bards' Play (1.1–1.4 s, about 1 s of it Bards' own OnEnable: hair cloth, voxel AO; Kettle's part 0.26 s).
  - Removing or retyping a field still takes a full reload (5.2 s on Bards); running coroutines end on one.
    Most of it is compiling (3.7–4.2 s); that's next.
  - Hot reload of a whole Bards-sized project: compile only the changed files' assembly, keep a warm compiler.
  - The real numbers on the user's PC (the PC test).

## 2. Live collaboration with people and agents

How: `kettle serve` holds the project and orders every command; each person or agent runs their own game and shares
only saved data. Undo is per person. Agents join with a role limited to folders.

- **Have:**
  - Sessions with roles (owner, editor, viewer, agent), invites (`kettle invite` / `kettle join`), TLS, presence,
    soft locks, per-person undo, catch-up after going offline (`live-sessions`, `live-sessions-tcp`).
  - Two Studios and an agent editing Bards at once, the terrain included, ending byte-identical; 21,000 objects at
    scale; a 12-minute soak with flat memory.
  - Every change, whoever made it, is in one activity feed.
- **Gap:** a session across two real machines (needs the user's second machine); voice or chat between people is
  left to other tools for now.

## 3. Shells and skins, so AI can mould new interfaces

How: layers point one way (shells → kernel → runtime). A shell only issues commands and reads queries, so a new shell
can't break the game or the files, and switching shells mid-session changes nothing. A skin is the look (colours,
glass, fonts, layout) as data.

- **Have:**
  - Two shells over one kernel, Level (top-down, simple) and Studio (Unity-familiar), with a check that both edit
    the same game and that switching changes nothing.
  - The shell contract (`docs/Shells.md`) and a check that fails if a shell reaches past the kernel
    (`shell-contract`); every shell now keeps it with no exceptions (Studio's last 34 removed, 21 Dec).
  - A template shell (`shells/Template`, about 150 lines, 0 B a frame) an agent copies to start a new one.
  - Skins: themes are files by name, editable live by a user or an agent, in every host (`editor-skins`).
  - The proof: a fresh agent, using only `docs/Shells.md` and the template, built `shells/Director` (a phone shell:
    camera spots, capture, the change feed, Play and Stop; 0 B a frame, nothing past the kernel) in about 10 minutes
    on 21 Dec (`shell-director`).
- **Gap:**
  - What the proof found is fixed: a shell is one folder (found automatically), declares its form (desktop or touch,
    and its size), gets multi-touch (pinch, two-finger pan), can record clips and take shots, and its feed names
    people. Finger events come from the platform layer (engine's Touch).
  - Nothing known left; the next test is a second shell built by an agent for a new job.

## 4. Easy video and audio capture for social media

How: capture is part of the engine, not a screen recorder. Live capture costs nothing a frame; any recorded run can
be re-rendered offline, perfectly, at any size and framing, with sound in lockstep.

- **Have:** live capture (F9, 0 B a frame), marks (F8), offline render of a recorded run at any size with
  supersampling, camera paths and shot lists, every output checked for dropped or black frames, A/V sync and
  loudness (`capture-measures`, `capture-sync`, `capture-replay`). Capture as kernel commands (`shot`, `capture
  start|stop|mark`), so shells and agents use it too.
  - **Clip the last 30 s:** `capture clip`, from an always-on replay buffer (0 B a frame), re-run offline in full
    quality in the background (`capture-clip`).
  - **Social presets:** `capture social vertical|square|wide`, with the camera reframed to keep what was seen, not
    cropped, the UI on or off, length limits, and −14 LUFS loudness (`capture-social`).
  - Clips after long sessions save quickly: a standby process follows the game about 150 s behind, so a clip draws
    only its last minutes (after 10 minutes, 37 s instead of 85 s), byte-identical to a render from the start
    (`capture-clip-standby`).
  - **Share-ready MP4s without installing anything:** H.264 and AAC through the platform's own encoder: Media
    Foundation on Windows (on CI), VideoToolbox on macOS (written; its CI run is still to come). Each clip is probed
    and decoded back to compare with its master (`mp4-encode`). ffmpeg is used only on Linux. Android's MediaCodec
    path is written but not yet run, since capture isn't in the Android player.
- **Gap:**
  - **MP4 on Linux without ffmpeg:** Linux has no system encoder, so it still needs the user's ffmpeg (and says so).
  - Capture in the shipped player (players sharing their own clips), photo mode, stems per audio bus.

## 5. Easy for agents to run and manipulate

How: everything an editor can do is a command with a text form and a headless check. Agents run the engine without a
screen, read the world through queries, see it through screenshots, and drive input through recordings.

- **Have:** `--headless`, `--script` command files, `--shot` screenshots, `kettle do` against a running session, the
  query API, recorded and replayed input, deterministic mode, `kettle build`, agent roles in live sessions, every
  log readable as text, every module with headless checks. `kettle mcp`: any MCP tool (Claude and others) attaches
  to a running Kettle, headless or the editor you're in (`kettle share`), with commands, queries, screenshots, undo,
  input and grouping as tools (`mcp-protocol`, `mcp-meadow`, `mcp-attach`). The page for agents:
  `engine/docs/Agents.md`.
- **Gap:**
  - Agent-readable errors: every refused command says why and what would work (nine unhelpful refusals and four
    silent mistakes found while building `kettle mcp`, with the engine lane).

## 6. One shared history, no saves

This is one feature: how Kettle handles changes and saving.

How: like Figma, there is no Save step. Every edit is a command, so the history is simply the list of commands: who or
what made it (a person, an agent, a script, a peer), when, and what it changed. Each command goes to the log before
it applies and to its file soon after, so a crash or a killed process loses nothing. Undo, the change feed, named
versions and source control are views of that one history, not separate systems. Edits made while the game runs are
kept per object ("Save play mode edits"); a script moving something is never mistaken for an edit.

- **Have:**
  - No Save button or unsaved marker in the editor.
  - Every command logged before it applies; a killed session's edits come back from the log and stay undoable
    (`crash-recovery`, `open-scenes-recover`). Moving or renaming an open scene writes it first.
  - Undo and redo for every edit, whoever made it, with groups, named checkpoints, "back to a checkpoint" and
    reverting one old edit while keeping later ones (`commands`, `groups-and-timeline`); undo per person in a
    shared session.
  - History of any object, property or file across checkpoints, and restoring one as an undoable edit
    (`changes-git`); checkpoints are git commits underneath, made by the engine.
  - The History panel: the timeline, who did what, checkpoints, the selection's history.
  - Files moved or renamed outside the editor (git, the file manager, an agent) keep their IDs, so no reference
    breaks (`files-moved-outside`).
  - Hot reload keeps a removed type's fields as data and brings them back when the type returns.
  - Components whose script doesn't compile, and fields a script no longer has, stay byte for byte through edits,
    saves, undo, Stop and reopening (`missing-script-write`).
  - An editor that drops out of a shared session and reconnects loses nothing, offline edits and undos included: a
    seeded chaos test cuts links at random points (`live-sessions-chaos`, 0 losses in 200 runs).
  - One history with no seam: undo, redo, revert and checkpoints reach the first edit after reopening and after a crash;
    a scene changed outside Kettle (a `git pull`) becomes one undoable step and undo goes on past it
    (`history-no-seam`).
  - Checkpoints made automatically: a minute after the last edit, before get latest, switch, merge and restore, and on
    close, so nobody thinks about commits; named checkpoints stay (`changes-auto`).
  - Killing the editor or the session server at random points loses no confirmed edit and keeps the undo history
    (`kill-editor`, `kill-session`); the log is flushed to disk in the background for power cuts (`fsync-cost`).
  - Assets edited in another program (a texture saved in an image editor) become one undoable step, with the old
    version kept (`outside-assets`).
  - Rewind to a time ("ten minutes ago", "14:32", a checkpoint): the open scenes, one object and its children, or one
    file, keeping later unrelated edits, as one undoable step (`rewind`).
  - Textures, models, materials and sounds changed outside Kettle reload live in the running game
    (`render-outside-reload`).
- **Gap:** none known.

## 7. Outside AI tools drive the game live, voice included

How: Kettle doesn't listen, parse speech or ship a voice assistant (the user's call; a built-in one was tried and
removed on 2026-12-18). Voice and AI tools that already run all the time are better at that. Kettle gives them a way
in and lets them act as an agent: the same commands, queries, screenshots and undo as everyone else (goal 5), fast
enough to follow speech.

- **Have:**
  - Agents join a live session with a role limited to folders; every edit shows the next frame, in the feed, and is
    undoable; selection, hover and pointing are in the feed.
  - The entry: `kettle mcp`, attachable to the editor the user is in (goal 5).
  - Context for "this", "that one" and "over there": the `context` tool gives each person's selection, pointer,
    camera, edited field, scene and mode; `screenshot view_of:"you"` shows what they see.
  - Speed, held in CI (`agent-latency`): most edits show on the person's next 60 Hz frame, the worst within 2;
    budget median ≤ 1 frame, worst ≤ 3.
  - Grouping: the `group` tool makes a burst one undo step, locally and in a shared session (`session-agent-group`).
  - `hold` keeps input held across calls, so a tool can steer a character.
  - A grouped burst is one feed line in every copy of a session.
  - A scripted "voice tool" and a person edit the same scene at once through the entry; nothing is lost or crossed
    and each undoes their own (`mcp-voice-and-person`).
  - `kettle mcp --http` (loopback, per-run token) for tools that only take a URL; `kettle install-cli`; Windows
    setup snippets for Claude Code and Codex in `engine/docs/Agents.md` (picks in `engine/docs/research/voice-tools.md`).
- **Gap:** none known; the real test is the user's own voice tool on their PC.

## 8. One project, every platform

How: no "active target". `kettle build --target X` or `all`, from one project state, with each platform's settings
beside the others.

- **Have:** builds for Windows, Linux, Steam Deck, Mac, iPhone/iPad, Android and Quest (`build-two-targets`, the
  per-platform checks); the table of what runs today is in `engine/STATUS.md` ("Platforms: what runs today").
  Physics on iPhone: Jolt built ourselves (`engine/natives/jolt`, matching Linux to the bit) runs Meadow in the iPhone
  simulator (`ios-simulator`).
- **Gap:** a device build waits for Xcode 27 on CI; the simulator has no GPU for SDL's Metal back end. Later, the web
  (Jolt is built for it; SDL built for the browser); real devices (an iPhone, a headset) and Apple signing; consoles (research done, partner access needed).

## 9. Merging without conflicts

How: scenes, prefabs and data are plain text with stable IDs. Kettle's merge driver matches objects by ID and merges
each property on its own, so a conflict only happens when two people changed the same property of the same object,
and then it comes back as data with both values to pick from.

- **Have:** the merge driver, registered by `kettle new`; conflicts as data, resolved as undoable edits
  (`scene-merge`, `changes-git`); terrain strokes merge like text.
  - Children reordered on both sides merge as both meant (`scene-merge-order`).
  - `share` and `get latest` checked against a real remote with two clones, during a live session too
    (`changes-remote`).
  - Restore for files that aren't open, one undoable step, IDs kept, Git LFS files whole (`changes-restore-closed`).
  - Pictures of what changed: before and after, incoming changes, and conflicts side by side (mine | theirs) with the
    changed objects outlined (`changes pictures`, `changes-pictures`).
  - Those pictures in Studio: the History popover's "since the last checkpoint" row opens a Changes window
    (`editor-changes-pictures`).
- **Gap:** none known.

## 10. Lean, fast, and yours

How: our own small code for what makes Kettle Kettle, proven libraries for the commodity parts (SDL3, Jolt, .NET),
permissive licences only, and budgets that fail a push.

- **Have:** budgets on every push: player size (8 MB) and start (250 ms), each module's size, and zero allocations a
  frame in the loop, renderer and audio; no fees; no dependency on a single company's release schedule (physics stays
  on Jolt, built ourselves where its packages stop).
- **Gap:** crash reports and a GPU report in every log; a playtest across NVIDIA, AMD, Intel and Steam Deck; frame
  time budgets on real hardware (the PC test); open source when the user chooses.

## 11. Better terrain and UI

How: the systems that are clunky in other engines are rebuilt as data and commands (`docs/TerrainEditor.md`,
`docs/UI.md`).

- **Terrain have:** sculpt, paint, scatter and grass brushes on the running world, each stroke one undoable edit and
  one line in the file (so strokes merge), shown dab by dab at 0 B a dab (`terrain-brush`, `bards-terrain-brush`).
  The ground is drawn in 128-cell chunks that are culled out of view, far ones at coarser levels (skirted, within the
  terrain's heightmapPixelError, Unity's 5 px), and a dab sends only what it changed. On Bards' Overworld (2400 m,
  1025², software GPU) a frame at rest went from 316 to 29 ms (76 ms at every sample, pixel-identical to before), a
  sculpt dab from 1396 to 178 KB, a paint dab sends its own rectangle (1 KB, was 123 KB of whole rows), and a
  stroke's end rebuilds only the chunks it moved (62 ms, was 327) (`terrain-scale`, `bards-terrain-scale`).
  Strokes live in layers you can add, hide, re-weight, reorder, rename and delete, and each stroke can be changed or
  deleted later, all undoable commands (`terrain-layers`). The first generator lays a road along points: a smooth
  curve, graded level across with banks, painted, in its own layer, one undo (`terrain-road`, `bards-terrain-road`); it can draw into the game's own road
  mask, so Bards' roads come out with their ruts and pebbles, and it mows the grass. A river generator cuts a bed
  and banks and lays the game's own water, clearing grass and props (`terrain-river`). A woods generator scatters
  the game's own trees with natural spacing, undergrowth and forest floor, keeping off roads, rivers and slopes, drawn
  by GPU instancing at 0 B a frame (`terrain-woods`).
- **Terrain gap:** level of detail and draw distance for scattered props; more generators a game teaches.
- **UI have:** flexbox layout, styles as data, SDF shapes, glass with a real blurred backdrop, gamepad focus, world
  and VR panels; the editor itself is built with it.
- **UI gap:** one UI system for the editor and games (today two modules: the editor's `UI` and the games' `GameUI`),
  live editing of a game's UI in the editor, typing in the player, text shaping for every language.

## Order

These follow the current work (taking Bards-specific code out of the engine, then the user's PC test):

1. The agent pieces (MCP server, `docs/Agents.md`): small, and they speed up all other work. Engine lane.
2. The editor-loop budgets in CI (goal 1). Engine lane, with editor for the Studio's numbers.
3. The shell contract, template and agent-built shell (goal 3). Editor lane.
4. Replay buffer and social presets (goal 4). Render lane, after the encoder decision for MP4.
5. Two-machine session (goal 2), once the user has the machines.
6. The seamless history and the kill test (goal 6). Engine lane, with editor for the History panel.
7. Goal 7's entry, context and speed follow `kettle mcp` (net lane).
8. Terrain layers and generators, and one UI system (goal 11), after the Bards port settles.

## Also true of Kettle

Not flagship goals, but rules every design keeps (from the 2026-12-18 vision, now folded in here):

- **A general engine.** One of each part, for any of the user's games: 3D now, 2D later, any genre. Bards is the
  first game and the proving ground, never the definition: what only one game needs lives in that game's port
  folder (`engine/ports/<game>`) or an optional module, and a check fails if a game's name appears in engine code.
- **Familiar to Unity developers.** Components, Start/Update, Transform and prefabs, so the first week is mostly
  recognition. The Unity converter is a bridge for bringing projects in, not the foundation.
- **Saved and live are separate.** Commands change the saved data; the running game is derived from it and can be
  thrown away. This is what makes edits stick, undo and safe live edits simple.
- **Play and Stop like Unity, without its costs.** The model the user knows, with Unity's order of execution: Play
  is instant (goal 1), edits made while running can be kept per object (goal 6), and Stop never loses saved work.
  It's part of the runtime and kernel, shared in sessions and usable by agents; shells only choose how it looks
  (`engine/PLAN.md` §4). It replaces the first plan's "no play mode".
- **VR as a way to work.** Sculpt and place in the running world with a headset on, writing straight into the data.
- **An editor that feels good.** Modern, clean, quiet and obvious, with a little personality; the user's design is in
  `docs/EditorSpec.md` and `docs/EditorLook.md`.
- **Open source when the user chooses**, under Kettle's own names.

## Why our own engine

Checked from first principles on 2026-12-18 against staying on Unity and adding tools, stock Godot, a Godot fork and
Stride. The goals above are about how the editor and runtime work, which no existing engine offers and each one's
design works against (Unity's play mode and domain reloads, Godot's separate game process). The commodity parts
(windows, GPU, input, audio, physics) are already libraries: SDL3, Jolt, .NET. Agents are cheap, and a small C#
codebase is one they can hold in mind and check headlessly. So we own the core and use libraries for the rest.

**The costs, so the picture stays honest:**
- **We own every bug, and we see fewer machines.** Everyday bugs in our small code are cheap: agents trace them and a
  fix ships that day. The expensive kind is the long tail on hardware we don't own. Defences: libraries that have
  seen that tail, crash reports and a GPU report in every log, a playtest across vendors before release (goal 10).
- **Onboarding.** No tutorials, forum threads or hires who know Kettle, and AI models haven't learnt it from the web.
  Defences: the Unity-familiar API, small readable code, docs in the repository, and an editor that carries most of
  the learning for artists and designers.
- **Consoles.** They need SDK access, a path for .NET NativeAOT and porting partners who don't know Kettle yet. This
  is the one cost that could reverse the choice, so it was researched first (`engine/docs/ConsolesAndWeb.md`).
- **The editor has to earn its place** against Unity's mature tools.
