> **Archive (21 Dec 2026).** This is the old engine's file (the code under `src/` on `main`). It is kept for its
> history and is not kept up to date. Everything current starts at the repository's `README.md`.

# Common brief for compat-area agents

You are building one area of the Kettle engine's Unity compat layer (C:\Projects\kettle-engine; a .NET 10
C# engine that runs the Unity game Bards from C:\Projects\bards unchanged). First read, in this repo:
`CLAUDE.md`, `PLAN.md`, `src/UnityCompat/README.md`, and skim `src/UnityCompat/Core/*.cs`,
`src/UnityCompat/Engine/*.cs` and `src/UnityCompat/Shared/SharedTypes.cs` (the object model, the
`OnEngineEnable/OnEngineDisable/OnEngineDestroy/EngineEnabled/CopyTo` hooks for built-in components,
`Kettle.Log.NotYet`, the player loop hooks in `Kettle.Compat.PlayerLoop`).

Rules
- NEVER modify anything in C:\Projects\bards. Never copy Unity's source code (UnityCsReference,
  package sources in Bards' Library/PackageCache): write it yourself from the public docs and from how
  Bards uses the API. NuGet packages only, permissive licences (MIT/BSD/zlib/Apache/PD); list any you
  add in THIRD_PARTY.md (create the section for your area).
- You work in your own git worktree. Touch ONLY your area's folders (named in your task). Don't edit
  Core/, Engine/, Shared/, Math/, other areas' folders, Kettle.sln, or other csproj files except where
  your task says. If another area's type lacks a member you need, add it as a `partial` in your own
  folder in a file named `<Type>.<YourArea>.cs` (all shared types are partial). If you truly need a
  core change, work around it and describe it in your report.
- "Only what Bards uses": grep Bards (`C:\Projects\bards\Assets\Scripts`, excluding `Editor` folders,
  and `C:\Projects\bards\Packages\com.kettle.inputicons\Scripts`) for every member of your types and
  provide exactly those (plus obvious siblings). Code that is under `#if UNITY_EDITOR` is not compiled.
- Nothing allocates per frame in hot paths (update loops, rendering, audio thread).
- The compile check: `dotnet build hosts/Bards/Game 2>&1 | grep -oE "error CS[0-9]+: [^[]*" | sort | uniq -c | sort -rn`
  compiles all of Bards; errors from OTHER areas will remain while they work in parallel — filter for
  your types/namespaces. Build `src/UnityCompat` on its own must always be 0 errors.

Phases
1. **Compile surface first.** Add every type/member of your area that Bards uses, real code where it is
   cheap, otherwise a stub that logs once (`Kettle.Log.NotYet("Type.Member")`) and returns a sensible
   default. As soon as none of the remaining Bards errors belong to your area, COMMIT with a message
   starting `phase 1:` — the lead merges your branch while you continue.
2. **Real behaviour**, by priority of what Bards' gameplay needs, committing after each working step.

Commit messages end with a blank line then `Co-Authored-By: Claude Opus 5.5 <noreply@anthropic.com>`.
Don't push. Final report: what works, what is stubbed, the public engine-facing API you created (so
the lead can wire it), any core changes you need, your branch name and last commit.
