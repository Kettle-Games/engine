# Kettle — status (engine/, branch next)

How to check everything: `dotnet build engine/Kettle.slnx && dotnet run --project engine/checks/Kettle.Checks --no-build -- --slow`

## Milestone 1 — Foundations ✅ (2026-12-19)

**Works**
- `engine/` has its own build (`Kettle.slnx`, `Directory.Build.props`, versions pinned in `Directory.Packages.props`),
  separate from the old engine's `src/`.
- Layers as projects: `platform/Kettle.Platform`, `runtime/Kettle.Core`, `kernel/Kettle.Kernel`,
  `pipeline/Kettle.Pipeline`, `hosts/Player` (`kettle-player`), `hosts/Editor` (`kettle`), `checks/Kettle.Checks`.
  Each has a `module.json` (name, layer, direct dependencies, checks, size budget).
- Build targets: 8 built-in profiles (windows, linux, steamdeck, macos, ios, android, quest, web) with graphics API,
  shader and texture formats, quality, resolution, packaging, defines and where each can be built. A project stores
  only its overrides (Meadow: steamdeck quality medium, 1280x800). No active target.
- `kettle build --project games/Meadow --target linux` (or `--all`): cooks content through a per-platform
  content-hash cache (XxHash128 of source + settings + cooker version) and publishes `kettle-player` with NativeAOT,
  the target's defines (`KETTLE_STEAMDECK` …) and the game's scripts compiled in; writes `build.json`.
- CI workflow in `ci/engine.yml` (Linux and Windows runners, all checks + target builds); waiting for the
  Coordinator to place it in `.github/workflows/`.
- Threading and ahead-of-time rules decided (PLAN §2).

**Checked** (7 checks, all pass on Linux):
- `layers`: every reference points down the layers; every manifest's `depends` matches its project references.
- `module-sizes`: each assembly within its manifest's budget.
- `project`, `targets`, `content-cache`: project file, profiles and overrides, unknown/not-ready/wrong-OS targets
  refused with a reason, cache keys and per-platform hits.
- `build-two-targets` (slow): Meadow built for linux and steamdeck from one project state; both players are
  ahead-of-time binaries (1.5 MB), report their own target and load the project from their content folder; a second
  build re-imports nothing; no kernel in the player build.
- `budgets` (slow): player 1.5 MB (budget 8 MB), start to exit 2 ms (budget 250 ms).

**Not yet**
- Frame-time and zero-allocation budgets join with the loop (milestone 3). Tracy joins with the loop too.
- The "API a target doesn't have" check needs platform APIs to exist first (milestone 4+).
- Windows and macOS targets build only on their own runners (NativeAOT doesn't cross OSes); not run here.
