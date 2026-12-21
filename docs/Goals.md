# Kettle — the five starting goals

Written 2026-12-21 from the user's own words. These are what make Kettle worth building. `docs/Vision.md` is the
longer "why"; `PLAN.md` and `engine/PLAN.md` the order of work. When two designs are otherwise equal, pick the one
that serves these better. Each goal has a measurable proof, so "done" is a check, not an opinion.

1. **Fast iteration.** Compile and start times get out of the way.
2. **Live collaboration** with real people and with agents, in the same session.
3. **Shells and skins.** The editor is one kernel with any number of interfaces over it, so AI can mould a new
   interface when one is needed.
4. **Easy video and audio capture**, made for content to share on social media.
5. **Easy for agents to run and manipulate.**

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

## Order

These follow the current work (taking Bards-specific code out of the engine, then the user's PC test):

1. The agent pieces (MCP server, `docs/Agents.md`): small, and they speed up all other work. Engine lane.
2. The editor-loop budgets in CI (goal 1). Engine lane, with editor for the Studio's numbers.
3. The shell contract, template and agent-built shell (goal 3). Editor lane.
4. Replay buffer and social presets (goal 4). Render lane, after the encoder decision for MP4.
5. Two-machine session (goal 2), once the user has the machines.
