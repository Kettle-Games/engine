# Kettle — rules for agents

Kettle is a lightweight, open-source C# game engine (.NET 10, SDL3, Jolt) for any kind of game. **Bards** (a Unity
project at `C:\Projects\bards` on the user's PC) is the first game being brought over. Kettle is not a Bards engine.

**Taking over? Read [docs/Working.md](docs/Working.md) first.** It covers what to read, the user's standing decisions, the lanes, and the workflow. [README.md](README.md) lists every document.

## Rules

- **Work on `main`** (or your lane's branch, merged into `main` by the Coordinator). Kettle is under `engine/`,
  the shared documents under `docs/`.
- **Never modify `C:\Projects\bards`.** Kettle reads Bards' scripts and assets in place. If something can't be
  solved in Kettle, write it under "Waiting on you" in `engine/QUESTIONS.md`.
- **No Bards-specific code or names in the engine** (runtime, kernel, platform, modules, hosts, pipeline). Bards-only
  parts live in Bards' port, its own repository Kettle-Games/bards-kettle (beside the engine: `../bards-kettle`).
- **Games live in their own repositories**, never in this one: Meadow is Kettle-Games/engine-meadow (`../engine-meadow`, pinned for
  CI in `engine/checks/meadow.ref`), Bards' port is Kettle-Games/bards-kettle. Only small fixtures under
  `engine/checks/fixtures`.
- **Porting Bards:** keep its look, feel and tuning (visuals, character controller, horse, caravan faithfully).
  Rewrite its messy code cleanly rather than growing Unity compatibility for one-off quirks.
- **Don't copy Unity's source** (UnityCsReference, URP/Core shader includes, NGO): their licences forbid it.
  Reimplement from documentation and from how Bards uses the API.
- **Nothing allocates per frame** in the core loop, renderer or audio thread.
- **Dependencies:** NuGet only, permissive licences only, each listed in `engine/THIRD_PARTY.md`. The one approved
  exception is our own Jolt build for iPhone and the browser (`engine/natives/jolt`).
- **No Save step anywhere** and no hint or description text in the editor's UI (see docs/EditorLook.md).
- **Commit after each checked step and push** to your lane's branch: cloud sessions lose unpushed work. One writer
  per branch. Don't create other remotes or repositories.
- **Public repository:** never commit secrets, Bards' files or converted Bards output.
- **CI:** standard GitHub runners only, never paid ones. Stop and tell the user on a billing error.

## Verifying (you can't play the game, so look at it)

- Build and run the checks: `dotnet build engine/Kettle.slnx`, then
  `dotnet run --project engine/checks/Kettle.Checks --no-build` (add `-- --slow` or check names as needed).
- Run headless with screenshots (`kettle --headless --script x.kcmd`, `shot` lines; see `engine/docs/Agents.md`),
  commit the pictures to `engine/docs/status/` and read them. Check `logs/latest.log` for exceptions and `not yet:`
  lines.
- A task is done when your branch's CI (`engine.yml`) is green on Linux, Windows and Android.
- Don't drive the user's desktop or the Unity editor.

## Working unattended

- Stuck on a decision → pick the safer, simpler option, note it in `engine/QUESTIONS.md`, carry on.
- Blocked on one task → move to another and come back.
- Keep `engine/STATUS.md` and your lane's notes in `engine/notes/` current.
- Use subagents for independent pieces in different folders, and check their work before committing it.
