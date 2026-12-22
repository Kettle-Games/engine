# How the work runs: taking over

For any person or agent joining Kettle or Bards' port, read this page before you change anything. It covers who works
on what, how changes reach `main`, what the user has already decided, and where things stand. The rules for agents are
in [CLAUDE.md](../CLAUDE.md); every other document is listed in [README.md](../README.md).

## 1. Get the right branch

**Kettle is `main`** (since 22 Dec 2026; it was developed on `next`, which was merged into `main` and removed). The
old engine was removed the same day (it stays in the git history). Kettle is under `engine/`; the shared documents
are under `docs/`.

```
git clone https://github.com/Kettle-Games/engine.git
```

## 2. Read in this order

1. [docs/Goals.md](Goals.md): the 11 flagship goals. Each has what Kettle has today (**Have**) and what's missing
   (**Gap**). This is the best one-page answer to "where are we".
2. [engine/QUESTIONS.md](../engine/QUESTIONS.md), top section **Waiting on you**: decisions and tasks only the user
   can do. Don't decide these yourself.
3. [engine/PLAN.md](../engine/PLAN.md): the layers, formats and milestones, and which lane owns each item.
4. [engine/STATUS.md](../engine/STATUS.md): what works today, with pictures, and what runs on each platform.
5. The lane's working log in `engine/notes/` (engine, editor, render, net): its detailed history.
6. For Bards: README.md and TryBards.md in Kettle-Games/bards-kettle (Bards' port, private), cloned beside this
   repository.

## 3. What the user has decided

These are standing decisions. Follow them, and don't reopen them unless the user asks.

- **Name:** the engine is "Kettle" or "the Kettle engine", never "Kettle Next".
- **Kettle is a general game engine, not a Bards engine.** Bards is its first game. Say "Bards running on Kettle". No
  Bards names or Bards-only behaviour goes in `engine/` (runtime, kernel, platform, modules, hosts, pipeline). A
  game's look and logic come through neutral engine features, converter mappings or the game's own folder
  (Bards' port, Kettle-Games/bards-kettle).
- **Porting Bards:** its code isn't precious and its design is still changing. Keep the human decisions (gameplay,
  feel, look, content, tuning), and port the visuals, character controller, horse and caravan faithfully, so they
  look and feel the same. Rewrite messy or Unity-quirk code cleanly, and drop dead or dev-only code.
  `C:\Projects\bards` is read-only: never change it. Bards fixes the user approves go on a Bards branch, never its
  `main`.
- **No Save step** (like Figma): every edit is kept as it's made, with one shared history and checkpoints. Never add
  a Save button, an unsaved marker or "Save" wording.
- **Editor look:** the final design is [docs/EditorSpec.md](EditorSpec.md) and [docs/EditorLook.md](EditorLook.md)
  (built at 9c21eb9). No descriptions, subtitles, hint lines or footers in the UI unless truly needed: bare labels.
- **Play and Stop** work like Unity's. Edits made while running are kept per object ("Save play mode edits").
- **Voice:** Kettle builds no voice feature. Voice and AI tools plug in from outside as agents (`kettle mcp`, goal 7).
- **Physics stays on Jolt** (JoltPhysicsSharp), not Evergine and not a pure-C# engine. For iPhone and the browser we
  build Jolt ourselves (`engine/natives/jolt`), a narrow, approved exception to "NuGet packages only". iPhone is
  wanted now; the web can come later.
- **Ultra (milestone 15, the direct Vulkan back end) is on hold** until the user has tried Bards on their own PC.
- **Libraries:** NuGet only, with permissive licences only (MIT, BSD, zlib, Apache, public domain), each listed in
  [engine/THIRD_PARTY.md](../engine/THIRD_PARTY.md). Don't copy Unity's source.
- **Nothing allocates per frame** in the core loop, renderer or audio thread. The checks measure this.
- **CI:** the repository is public, so GitHub's standard runners are free. Never add paid (larger) runners. If a
  billing error appears, stop and tell the user.
- **The user's call only:** contacting other projects (for example offering our Jolt fix
  upstream), anything involving Steam credentials or uploads, and the items under "Waiting on you".
- **The repository is public:** never commit secrets, anything from `C:\Projects\bards`, or converted Bards output.
  Screenshots are fine.

## 4. Lanes: who owns what

Work is split into lanes. Each lane is one writer on one branch and owns certain folders. A Coordinator assigns the
work, merges lanes into `main` and keeps the documents current.

| Lane | Branch | Owns |
|---|---|---|
| Engine | pushes `main` directly | `engine/kernel`, `engine/runtime`, `engine/platform`, `engine/pipeline`, `engine/hosts/Player*`, `engine/checks` (the harness), Bards' port (Kettle-Games/bards-kettle), the other modules (Terrain, Physics, Audio, Input, Animation, Capture, Unity, XR, GameUI), `engine/natives` |
| Editor | `editor` | `engine/shells`, `engine/hosts/Editor`, `engine/modules/UI` |
| Render | `render` | `engine/modules/Render` (the renderer and shaders); terrain drawing, brushes and generators, through hooks in `engine/modules/Terrain` and the kernel |
| Net | `net` | `engine/modules/Net`, `kettle serve`, `kettle mcp`, live sessions, history and changes (`engine/kernel`'s history files by agreement) |
| Unity compatibility | `unity` | `engine/modules/Unity` (the converter and Unity-named API), the Unity sample corpus and its checks; runtime gaps it finds, by agreement with engine |
| Games split (short-lived) | `split` | moving Meadow and Bards' port out to their own repositories |

If you need a small change in another lane's folder, make it and name it in your report (a "hook outside my
folders"). For anything bigger, ask that lane.

The current task of each lane is the **Now** column on the user's plan page (the Coordinator's copy of these files)
and the top of each lane's notes. When a lane finishes a task, the Coordinator gives it the next gap from
[docs/Goals.md](Goals.md).

## 5. The workflow

1. **Work on your lane's branch.** Merge `main` into it often. Commit after each checked step and push: cloud
   sessions lose unpushed work.
2. **Check locally first:** `dotnet build engine/Kettle.slnx`, then
   `dotnet run --project engine/checks/Kettle.Checks --no-build` (the fast suite). Add `-- --slow` for the slow
   suite, or give check names to run only those. Run slow suites only when the task is about them.
3. **Look at what you changed.** You can't play the game, so use headless runs with screenshots
   (`kettle --headless --script x.kcmd`, with `shot` lines; see [engine/docs/Agents.md](../engine/docs/Agents.md)).
   Commit the pictures to `engine/docs/status/` and read them. Check `logs/latest.log` for exceptions and `not yet:`
   lines.
4. **Wait for CI to pass:** `engine.yml` runs on Linux, Windows and Android for every push to `main` and the lane
   branches, and `engine-apple.yml` runs macOS and the iPhone simulator on `main`. A task is done when your branch
   is green, Windows included.
5. **Report once per task** to the Coordinator: the commit, what it does, the checks, the pictures and any hooks
   outside your folders. Message other lanes directly for small needs.
6. **The Coordinator merges** green lane branches into `main` with merge commits, never by force. A failure on `main`
   goes to the lane that owns the code. A flaky check gets one retry at most, then a real fix (find the cause; don't
   just wait longer).
7. **Keep the documents current:** STATUS.md after each milestone, your lane notes as you go, and anything for the
   user under "Waiting on you". The Coordinator updates Goals.md's Have and Gap lines.
8. **Stuck on a decision:** pick the safer, simpler option, note it in QUESTIONS.md and carry on. Blocked on one
   thing: move to another and come back.

## 6. What isn't in the repository

- **The plan page** (claude.ai): a copy of the goals, the lanes, "Waiting on you" and the documents, for the user's
  phone. The files here are the source; if the two differ, the files win.
- **The lanes' chat sessions:** their decisions and findings are written into `engine/notes/` and STATUS.md, so
  nothing you need lives only in a chat.
- **Bards itself:** the Unity project at `C:\Projects\bards` on the user's PC. CI has no copy, so Bards checks run
  where Bards is present (`try-bards`, the `bards-*` slow checks).
