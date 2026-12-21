# Kettle Engine — conventions

A lightweight open-source C# engine (.NET 10, SDL3, Jolt) whose first game is **Bards**
(`C:\Projects\bards`, a Unity project). Start at `README.md`, the index of every document: `docs/Goals.md` for the goals, `engine/PLAN.md`
for the plan and milestones; `engine/STATUS.md` is where progress is recorded.

## Rules

- **Never modify `C:\Projects\bards`.** The engine reads Bards' scripts and assets in place. If
  something truly can't be solved in the engine, write it in `engine/QUESTIONS.md` instead. (Later, with
  the user's say-so, Bards changes go on a branch, never its `main`.)
- **Don't copy Unity's source** (UnityCsReference, URP/Core shader includes, NGO): their licences
  don't allow it. Reimplement the API names and behaviour from documentation and from how Bards
  uses them. Public docs, the Unity manual and open-source projects with permissive licences are
  fine to learn from; record any borrowed code's licence in `THIRD_PARTY.md`.
- **Only what Bards uses.** The compat layer grows from compiler errors and runtime needs, not
  from completeness. Engine code underneath stays small, fast and ours.
- **Nothing allocates per frame** in the core loop, renderer or audio thread.
- Dependencies from NuGet only (with their native binaries); permissive licences only (MIT, BSD,
  zlib, Apache, public domain). List each in `THIRD_PARTY.md`.
- Commit after each checked step and **push it to your own lane's branch** on `Kettle-Games/engine`
  (cloud sessions lose unpushed work). One writer per branch; the Coordinator session assigns lanes.
  Only the main lane writes `main`. Don't create other remotes or GitHub repositories.

## Verifying (you can't play the game, so look at it)

- `dotnet run --project hosts/Bards -- --headless --frames 300 --shot docs/status/x.png` and read
  the PNG. Use `--camera` to frame what you changed; compare with
  `C:\Projects\bards\Tools\WorldPreview\Previews` and `C:\Projects\bards\Assets\World\Overworld Map.png`
  where they apply. Check `logs/latest.log` for exceptions and `not yet:` lines.
- Don't drive the user's desktop or the Unity editor.

## Working unattended

The user is away. Don't stop to ask:
- Stuck on a decision → pick the safer, simpler option, note it in `engine/QUESTIONS.md`, carry on.
- Blocked on one milestone → move to another and come back.
- Keep `engine/STATUS.md` current after every milestone (what works, screenshots, what's stubbed).
- Use subagents for independent pieces (they must touch different folders); check their work
  before committing it.
- Out of things to do before the user is back → polish the roughest visible part, then re-check
  everything end to end.
