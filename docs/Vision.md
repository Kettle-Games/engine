# Kettle — why we're building it

Written 2026-12-18 from a conversation with the user. This is the "why"; `PLAN.md` is the "what
and in what order", `docs/Core.md` the parts list. When a design choice is unclear, choose the
option that serves the points below.

## What we get

1. **No play mode — the game is always running.** There is no enter / exit, and no state that
   resets under you. You stand in the world, change a value and see it happen. Nothing reloads
   unless you ask it to.
2. **Edits stick.** Every change made while the game runs is saved to the file it came from.
   Unity's "everything changed in play mode is lost" does not exist here. Undo covers every edit,
   whoever or whatever made it (mouse, VR hand, script, AI).
3. **Better versions of the clunky systems.** Terrain is non-destructive stroke layers that
   update instantly, and a game can teach it its own vocabulary (roads, rivers, woods, whatever
   it has) through generators, not just raw height (`docs/TerrainEditor.md`). UI is one system with flexbox layout, styles as data, SDF
   shapes, glass, gamepad focus and world/VR panels built in (`docs/UI.md`).
4. **An editor that feels good.** Modern, clean and intuitive, borrowing the best of Figma,
   Blender, VS Code, Godot and Unreal and keeping Unity's familiar layout where it's right. It is a
   tool: quiet, clear, obvious what to do next, functional. But it has a little personality of
   its own, and the user can customise how it looks and is laid out (`docs/EditorLook.md` when
   written; mockups in the conversation of 2026-12-18).
5. **No licence fees, no vendor risk.** There are no runtime fees, no surprise policy changes,
   and no waiting on someone else's release to fix a bug that blocks you. A broken engine part is
   fixed that day.
6. **Iteration speed is the design.** Data reloads live and code hot-reloads in place. The
   compile, domain reload, enter play mode loop is gone, and this is the root of points 1–2.
7. **The AI can see and drive the whole engine.** Headless runs, screenshots, recorded and
   replayed input, and editor actions as plain commands mean an agent can change something and
   check it itself. Every layer is readable code it can change, not a black box. Keep it that way:
   every new feature gets a headless check and a command form.
8. **A general engine, lean.** One of each part, made for any of the user's games: 3D now, 2D
   later, any genre. Less code, fewer settings, fewer surprises than Unity. Bards is the first
   game and the proving ground, never the definition: what only one game needs lives in that game
   or in an optional module (`docs/Core.md`).
9. **Performance you control.** No hidden engine overhead or garbage you can't remove. The
   profiler points at code we can change.
10. **VR as a way to work.** You sculpt and place in the running world with a headset on, writing
    straight into the world's data (M10, T6).
11. **Data you can diff and merge.** Plain text formats that Git, merges and AI tools read and
    write directly (M11).
12. **Open source, when the user chooses.** A portfolio piece, something others can contribute
    to, and a draw for hiring. Ship it under our own names (`Kettle.Compat`, never `UnityEngine`).

**The costs, so the picture stays honest:**
- We own every bug.
- Unity's asset store, documentation and hiring pool don't come with us.
- Mac, iOS and especially Switch builds are real work. Switch needs console SDK access.
- The editor has to earn its place against Unity's mature tools.

Most of this is cheap work for an agent. What isn't cheap is the user's judgement of feel.

## The direction: shaping the game while it runs, by talking

**The idea:** the game is always simulated and always running, and the user is inside it,
talking. An always-listening AI shapes the game at the speed of speech. There's no write a
prompt, send, wait and check. It responds to "the hills over there, rounder… a bit more… no,
back" as it's said. Tools like this are starting to appear, and Kettle is the right shape for it,
because the game never stops, edits are commands that apply live and save, everything is data,
and the AI can see the frame.

**Two speeds, both first-class:**
- **Live.** Words in (to an AI, which runs commands), small, instant, reversible edits out,
  while you play: tuning, placing, shaping, feel. Each change is visible within a moment in the
  activity feed and undoable ("undo that", "go back to before the hills").
- **Background.** Bigger jobs handed off to come back to later, like a new system, a whole
  region or a refactor. This is how the engine itself was built.

**What the engine needs for it (build these as general features; the AI is just one client):**
- **One command layer for every edit.** The mouse, VR hands, scripts and the AI all issue the
  same commands. Each one is named, undoable and saved. *(Already the rule. Keep it total.)*
- **A change feed.** A live, readable stream of what changed, by whom, in which file, with
  one-click (or one-word) revert. It's the shared truth between the user and every agent.
- **An undo timeline, not just a stack.** Named checkpoints, branching, and "rewind the world to
  ten minutes ago" while keeping later edits that were unrelated.
- **Selection and pointing as context.** What the user is looking at, pointing at or has
  selected (desktop or VR) is available to the AI, so "this", "that one" and "over there" resolve.
- **A query API.** The AI can ask the running world things ("what's within 20 m of the player?",
  "which zone is this?", "frame time by system") without a screenshot.
- **Safe live edits.** An edit that throws, or tanks the frame rate, is caught, reported and
  rolled back. The game keeps running.
- **A jobs panel.** Background agents' work in progress, their branches and what landed, with
  screenshots, next to the live view.
- **No language on the engine's side.** The engine doesn't parse sentences or listen to speech.
  An AI (or any agent) turns words into the same commands everyone uses, through the command
  layer, the inbox and the queries; words the command bar doesn't match go to the agents as an
  ask, as typed. (A built-in voice provider and a fixed sentence grammar were tried and removed,
  2026-12-18: the user's call.)
- **One activity feed.** Whatever made a change (the mouse, the command bar, an agent, a script,
  a file changed on disk, a peer) shows in the same feed, with its target outlined a moment.

None of this replaces the editor UI. The editor stays fully usable by hand, and the AI is another
way to drive the same commands.
