# Kettle — the flagship goals

Written 2026-12-21 from the user's own words (five goals, then seven more the same day; more may come). These are
what make Kettle unique and a clear improvement over other engines. `docs/Vision.md` is the
longer "why"; `PLAN.md` and `engine/PLAN.md` the order of work. When two designs are otherwise equal, pick the one
that serves these better. Each goal has a measurable proof, so "done" is a check, not an opinion.

1. **Fast iteration.** Compile and start times get out of the way.
2. **Live collaboration** with real people and with agents, in the same session.
3. **Shells and skins.** The editor is one kernel with any number of interfaces over it, so AI can mould a new
   interface when one is needed.
4. **Easy video and audio capture**, made for content to share on social media.
5. **Easy for agents to run and manipulate.**
6. **One lasting history.** Every edit by anyone, kept in one history that survives closing, restarts and machines.
7. **No saving, and no lost work.** There is no Save step, and nothing is ever lost, not even in a crash.
8. **Outside AI tools drive the game live, voice included.** Kettle builds no voice feature: tools that already
   listen and act all the time plug in as agents and edit the running game.
9. **One project, every platform.** No "active target"; one project builds for all of them.
10. **Merging without conflicts.** Plain-text data merged per property, so people rarely clash.
11. **Lean, fast, and yours.** Small, quick, no hidden overhead, no fees and no vendor risk.
12. **Better terrain and UI** than the clunky systems in other engines.

Status words: **have** (on `next`, with a check), **gap** (planned work), **blocked** (needs a decision).

## 1. Fast iteration

How: no play mode (the game is always running, Play/Stop is instant), edits apply live and stick, data reloads
live, code hot-reloads under the running game, and the shipped player is compiled ahead of time so it starts at once.

- **Have:**
  - Hot reload: scripts compile in memory (Roslyn) and swap under running objects, keeping their fields. A compile
    error keeps the old code running (`hot-reload`, `editor-reload`).
  - Every edit (mouse, command, script, agent, peer) shows on the next frame and is saved; nothing to enter or exit.
  - Player start budget: start to exit in 250 ms or less, checked on every push (`foundations`).
  - Bards' Overworld opens in about 0.1 s in the kernel and about 1 s in the editor.
- **Gap:**
  - Measure and budget the editor loop, not just the player: editor open to first frame, script save to new code
    running, Play to first frame, for Meadow and for Bards. Targets to start with: script change running in under
    1 s, editor open under 3 s, Play under 0.5 s. Each becomes a CI budget like the player's.
  - Hot reload of a whole Bards-sized project: compile only the changed files' assembly, keep a warm compiler.
  - State that survives a reload beyond fields (statics start fresh today).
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

- **Have:** two shells over one kernel, Level (top-down, simple) and Studio (Unity-familiar), with a check that both
  edit the same game and that switching changes nothing; the editor look as data (`docs/EditorLook.md`).
- **Gap:**
  - A written shell contract (`docs/Shells.md`): what a shell may use (commands, queries, selection, the feed, the
    viewport, UI widgets) and nothing else.
  - A minimal template shell (`shells/Template`) an agent copies to start a new one.
  - A check that fails if a shell reaches past the kernel.
  - The proof: an agent builds a new small shell from the template in one session (for example a phone "director"
    shell: camera, capture and the change feed), and it passes the same checks.
  - Skins: themes as files a user or agent can edit live, beyond today's preferences.

## 4. Easy video and audio capture for social media

How: capture is part of the engine, not a screen recorder. Live capture costs nothing a frame; any recorded run can
be re-rendered offline, perfectly, at any size and framing, with sound in lockstep.

- **Have:** live capture (F9, 0 B a frame), marks (F8), offline render of a recorded run at any size with
  supersampling, camera paths and shot lists, every output checked for dropped or black frames, A/V sync and
  loudness (`capture-measures`, `capture-sync`, `capture-replay`).
- **Gap:**
  - **Clip the last 30 s:** an always-on replay buffer of the input recording, so a great moment can be saved after
    it happens and rendered offline in full quality.
  - **Social presets:** one command for vertical 9:16, square and 16:9, with the camera reframed (not cropped
    blindly), the UI on or off, a length limit, and loudness for streaming platforms (about −14 LUFS).
  - **Share-ready MP4 without installing anything:** today `--mp4` needs the user's own ffmpeg. **Blocked** on a
    decision: no encoder has a NuGet package (open question: our own NuGet build of an encoder, or the platform's
    own encoder APIs, Media Foundation on Windows and VideoToolbox on Mac).
  - Capture in the shipped player (players sharing their own clips), photo mode, stems per audio bus.

## 5. Easy for agents to run and manipulate

How: everything an editor can do is a command with a text form and a headless check. Agents run the engine without a
screen, read the world through queries, see it through screenshots, and drive input through recordings.

- **Have:** `--headless`, `--script` command files, `--shot` screenshots, `kettle do` against a running session, the
  query API, recorded and replayed input, deterministic mode, `kettle build`, agent roles in live sessions, every
  log readable as text, every module with headless checks.
- **Gap:**
  - An MCP server (`kettle mcp`), so any agent (Claude and others) attaches to a running Kettle with the commands,
    queries and screenshots as tools, with no glue.
  - One short page for agents (`docs/Agents.md`): how to run, look, change, check and undo.
  - Agent-readable errors: every refused command says why and what would work.

## 6. One lasting history

How: every edit is a command, so the history is just the list of commands: who or what made it (a person, an agent,
a script, a peer), when, and what it changed. Undo, the change feed, named checkpoints and source control are views of
that one history, not separate systems.

- **Have:**
  - Undo and redo for every edit, whoever made it, with groups, named checkpoints, "back to a checkpoint" and
    reverting one old edit while keeping later ones (refused if a later edit touched the same thing)
    (`commands`, `groups-and-timeline`).
  - Undo per person in a shared session.
  - History of any object, property or file across checkpoints, and restoring one from an earlier checkpoint as an
    undoable edit (`changes-git`); checkpoints are git commits underneath, made by the engine.
  - The History panel: the timeline, who did what, checkpoints and the selection's history.
- **Gap:**
  - Make the timeline last: today undo reaches back through the current session (and a crash), and checkpoints
    reach further. The goal is one history with no seam: undo and "show me this object a week ago" work the same
    after closing the editor, a restart, a pull from a teammate or on another machine.
  - Checkpoints made automatically (on idle, on close, before risky commands), so no one needs to think about
    commits; named checkpoints stay for the moments people want to mark.
  - Rewind the world to a time ("ten minutes ago") while keeping later, unrelated edits.
  - A check that closes and reopens a project several times and still undoes the first edit.

## 7. No saving, and no lost work

How: like Figma, there is no Save step. Every edit is written as it's made: to the command log at once, and to its
file soon after. A crash or a killed process loses nothing, because the log replays on the next open. Play mode edits
are kept when the object's "Save play mode edits" is on.

- **Have:**
  - No Save button or unsaved marker in the editor.
  - Every command goes to the log before it applies; a killed session's edits come back from the log and stay
    undoable (`crash-recovery`, `open-scenes-recover`).
  - File moves and renames write the scene first, so nothing is lost on the way (21 Dec).
  - Edits made while the game runs are kept per object; a script moving something is never mistaken for an edit.
- **Gap:**
  - A check that kills the editor at random points during a long scripted session (sculpting, moving, renaming,
    joining a session) and loses nothing, on Windows as well as Linux.
  - Power loss: the log written safely to disk (flushed) on every platform.
  - Shared sessions: an editor that drops off and reconnects loses nothing (partly done: catching up after going
    offline).
  - The same promise for assets edited outside Kettle (a texture saved in another program is picked up, and its
    old version is in the history).

## 8. Outside AI tools drive the game live, voice included

How: Kettle doesn't listen, parse speech or ship a voice assistant (the user's call; a built-in one was tried and
removed on 2026-12-18). Voice and AI tools that already run all the time are better at that. Kettle gives them a way
in and lets them act as an agent: the same commands, queries, screenshots and undo as everyone else (goal 5), fast
enough to follow speech.

- **Have:** agents join a live session with a role limited to folders; every edit shows the next frame, in the feed,
  and is undoable; selection, hover and pointing are in the feed.
- **Gap:**
  - The entry: `kettle mcp` (goal 5, in progress), attachable to the running editor the user is in, not only to a
    headless copy.
  - Context for "this", "that one" and "over there": the user's selection, what they point at and the camera, as
    queries the tool can read at any moment.
  - Speed: a command from an attached tool applied and visible within one frame; a budget in CI.
  - Grouping: a tool's burst of edits ("rounder… a bit more… no, back") is one undo and one feed entry when it asks.
  - A check where a scripted "voice tool" process drives the editor through the entry while a person edits.

## 9. One project, every platform

How: no "active target". `kettle build --target X` or `all`, from one project state, with each platform's settings
beside the others.

- **Have:** builds for Windows, Linux, Steam Deck, Mac, iPhone/iPad, Android and Quest (`build-two-targets`, the
  per-platform checks); the table of what runs today is in `engine/STATUS.md` ("Platforms: what runs today").
- **Gap:** the web (Jolt built ourselves for wasm, SDL built for the browser); Jolt for iPhone (same build); real
  devices (an iPhone, a headset) and Apple signing; consoles (research done, partner access needed).

## 10. Merging without conflicts

How: scenes, prefabs and data are plain text with stable IDs. Kettle's merge driver matches objects by ID and merges
each property on its own, so a conflict only happens when two people changed the same property of the same object,
and then it comes back as data with both values to pick from.

- **Have:** the merge driver, registered by `kettle new`; conflicts as data, resolved as undoable edits
  (`scene-merge`, `changes-git`); terrain strokes merge like text.
- **Gap:** sibling order moved on both sides; restore for files that aren't open; `share`/`get latest` checked
  against a real remote; pictures of what changed in the Changes panel.

## 11. Lean, fast, and yours

How: our own small code for what makes Kettle Kettle, proven libraries for the commodity parts (SDL3, Jolt, .NET),
permissive licences only, and budgets that fail a push.

- **Have:** budgets on every push: player size (8 MB) and start (250 ms), each module's size, and zero allocations a
  frame in the loop, renderer and audio; no fees; no dependency on a single company's release schedule (physics stays
  on Jolt, built ourselves where its packages stop).
- **Gap:** crash reports and a GPU report in every log; a playtest across NVIDIA, AMD, Intel and Steam Deck; frame
  time budgets on real hardware (the PC test); open source when the user chooses.

## 12. Better terrain and UI

How: the systems that are clunky in other engines are rebuilt as data and commands (`docs/TerrainEditor.md`,
`docs/UI.md`).

- **Terrain have:** sculpt, paint, scatter and grass brushes on the running world, each stroke one undoable edit and
  one line in the file (so strokes merge), shown dab by dab at 0 B a dab (`terrain-brush`, `bards-terrain-brush`).
- **Terrain gap:** strokes as non-destructive layers you can reorder, hide and edit later; generators a game teaches
  its own vocabulary (roads, rivers, woods); chunks, LODs and culling for big terrains; painting without re-uploading
  the whole picture.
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
6. The lasting history and the kill test (goals 6 and 7). Engine lane, with editor for the History panel.
7. Goal 8's entry, context and speed follow `kettle mcp` (net lane).
8. Terrain layers and generators, and one UI system (goal 12), after the Bards port settles.
