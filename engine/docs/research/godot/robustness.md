# Godot: stability, robustness, portability — what Kettle should copy, avoid, and build

Source: Godot master (4.9-dev, `version.py`: `status = "dev"`), shallow clone, read 2026-12-21. Godot is ~1.63M lines
of C/C++ outside `thirdparty/`. All paths below are relative to the Godot root. Kettle context taken from
`origin/next` (`.github/workflows/engine.yml`, `engine/checks/Kettle.Checks/*` — 131 check files,
`engine/hosts/Player/Program.cs`, `docs/Formats.md`).

## 1. Error handling: "log and continue"

**How it works.** `core/error/error_macros.h` (877 lines) defines a family of guard macros: `ERR_FAIL_COND(_V)(_MSG)`,
`ERR_FAIL_NULL`, `ERR_FAIL_INDEX`, `ERR_CONTINUE`, `ERR_BREAK`, `ERR_PRINT_ONCE`, `WARN_DEPRECATED`, plus `_EDMSG`
variants that also pop a toast in the editor. Each prints function/file/line and the stringified condition
(`"Condition \"" _STR(m_cond) "\" is true."`) and returns a safe value. There are ~21,000 uses across
core/scene/servers/editor/modules/drivers/platform versus only 71 `CRASH_*` in core/scene/servers — the rule is
"a bad call from a game script must never take down the editor". `DEV_ASSERT` (562 uses) traps only in
`dev_build` and compiles out otherwise. Errors fan out through a lock-protected handler list
(`core/error/error_macros.cpp`: `add_error_handler`, `_global_lock`), so the editor's Output panel, the remote debugger
and loggers all receive them. `_err_print_error` attaches **script backtraces** (`ScriptServer::capture_script_backtraces`,
rendered in `core/io/logger.cpp:72`), so an engine-side error raised by a GDScript call shows the GDScript stack.

**Worth copying.** (a) Errors carry *the failed condition text and a fix hint* — e.g. the thread guard message tells
you to use `call_deferred()` (`scene/main/node.h:938`). (b) Rate-limited `_ONCE` variants for per-frame paths.
(c) One error sink with many listeners (console, editor, debugger, file). (d) The game-script stack attached to engine
errors.

**Weak/painful.** "Log and continue" hides bugs: a function silently returns `nullptr`/default and the failure surfaces
far away. CI itself tolerates it — `misc/scripts/check_ci_log.py` fails the build on ASan, crashes, `ObjectDB ... leaked`
and `Assertion failed`, but plain `ERROR:` lines only fail when `GODOT_CHECK_CI_LOG_ALL_ERRORS` is set; the project test
runs with `|| true` and grep (`.github/actions/godot-project-test/action.yml`). Tests silence errors with
`ERR_PRINT_OFF` (`tests/test_macros.h:76`). The CHANGELOG for 4.8 has 2,009 entries; 64 lines mention crashes.

**For Kettle (C#).** .NET exceptions already carry a full managed stack, so we don't need macros — but we need the
*policy*. Recommend: exceptions inside a component callback (`Update`, `OnEnable`…) are caught at the loop boundary per
component, logged once per (type, site) with the stack, and the component is disabled (Unity behaviour, and what users
expect), never the process killed. Engine internals throw (fail fast) on programmer errors; public API validates args
and logs with a fix hint. **Unlike Godot, headless checks should fail on any `Error` log by default**, with an explicit
allow-list per check. Kettle already logs `not yet:` lines — keep those a distinct, countable category.

## 2. Crash handling

**How it works.** Per-platform handlers: `platform/linuxbsd/crash_handler_linuxbsd.cpp` (signals SIGSEGV/SIGFPE/SIGILL,
`backtrace()`, symbolisation via `addr2line`/`llvm-addr2line`, even parsing `.gnu_debuglink` from the ELF to find split
symbols), `platform/windows/crash_handler_windows_seh.cpp` (SEH + `SymInitialize`/dbghelp), `platform/macos/crash_handler_macos.mm`.
Before dumping, it sends `MainLoop::NOTIFICATION_CRASH` so the game can react, and prints the **engine version and
commit hash** "so that people are reminded to include the version in backtrace reports". `--disable-crash-handler` exists.

**Weak.** The handler is compiled out of release templates on Linux (`#ifndef DEBUG_ENABLED #undef CRASH_HANDLER_ENABLED`),
so shipped games crash silently; no minidump upload, no crash-report UX. Players' bug reports are thus poor.

**For Kettle.** .NET gives `AppDomain.UnhandledException` (Kettle's Player only logs it, `Program.cs:35`),
`TaskScheduler.UnobservedTaskException`, and stack traces for free — but **NativeAOT hard crashes in native code
(SDL, Jolt, GPU driver) bypass all of that**. Build: (1) a crash file written to the user log folder with version, commit,
platform, GPU/driver, last 200 log lines and the managed stack; (2) a native safety net (a tiny SDL/OS signal/SEH hook,
or `DOTNET_DbgEnableMiniDump`/createdump for JIT builds); (3) always ship it in release; (4) "the game crashed last time —
open the log?" on next start. Keep `.pdb`/`.dbg` symbols per release as build artifacts (Godot's `.debugsymbols` export
option, `editor/export/editor_export_platform_pc.cpp:100`).

## 3. Memory and lifetime

**How it works.** Objects are addressed by `ObjectID`s that include a **validator** in a slot table
(`core/object/object.h`, `ObjectDB::ObjectSlot` with `validator`, `get_instance` checks it), so stale IDs return
`nullptr` instead of dangling. Server resources use `RID`s with the same validator scheme (`core/templates/rid_owner.h:157`).
At exit Godot reports leaks of three kinds: `ObjectDB::cleanup` ("N ObjectDB instances were leaked at exit", with the
hint about `remove_child` without `free`), `RID allocations of type X were leaked` (`rid_owner.h:430`), and
"resources still in use at exit" (`core/io/resource.cpp:819`). CI treats ObjectDB leaks as failure (`check_ci_log.py`, exit 54).

**Worth copying.** Generation-checked handles for everything the native side owns (Jolt bodies, GPU buffers, audio
voices) and a leak report at shutdown that names the type and the likely cause.

**Weak.** Manual `memdelete` + `Ref` refcounting + `queue_free` is a famous source of user confusion (orphaned nodes,
cycles in `RefCounted`); Godot needs `--verbose` to see what leaked.

**For Kettle.** GC removes most of this, but not native resources or "destroyed but still referenced" game objects.
Build: `Handle<T>{index, generation}` for native-backed objects; a `Destroyed` state where access logs a clear error
(Unity's fake-null, but explicit); at shutdown, a count of live native handles by type and of `IDisposable` not disposed
— and fail the check if non-zero. Kettle's `AllocProbe.cs` (zero per-frame allocation) is already ahead of Godot,
which has no allocation regression test.

## 4. Threading

**How it works.** `core/os/mutex.h` (`MutexImpl`/`MutexLock`, `BinaryMutex`), `rw_lock.h`, `safe_refcount.h`,
`core/object/worker_thread_pool.h` (task/group tasks, low-priority pool). Rendering runs behind a command queue
(`servers/rendering/rendering_server_default.h`: `CommandQueueMT command_queue`, `FUNCRID*` macros that allocate the RID
on the caller and push the init). Scene nodes are single-threaded by default with opt-in "thread groups"; 479 calls of
`ERR_THREAD_GUARD`/`ERR_MAIN_THREAD_GUARD` in `scene/` reject cross-thread access with a message (`node.h:938-941`), and
compile to nothing in release.

**Worth copying.** Cheap debug-only thread-ownership guards on the object model. CI runs a **ThreadSanitizer** build
(`.github/workflows/linux_builds.yml:80`) with suppression files (`misc/error_suppressions/tsan.txt`).

**For Kettle.** Add `[Conditional("KETTLE_CHECKS")] AssertMainThread()` to scene/transform/component mutators and to
render/audio submission. .NET has no TSan; instead: a stress check that runs physics/audio/asset loading on workers with
random delays, and Roslyn analyzers banning `lock` on `this`, `async void`, etc.

## 5. Tests and CI

**What exists.** doctest unit tests in `tests/` (187 files, 1,263 `TEST_CASE`s: 892 core, 356 scene — mostly GUI
controls, 14 servers) plus 76 in 12 of 62 modules; run with `godot --headless --test`. Helpers: `display_server_mock`,
`signal_watcher`, `SEND_GUI_*` input macros. CI (`.github/workflows/runner.yml`): stage 1 static checks only
(`static_checks.yml` via prek/pre-commit: clang-format, clangd-tidy, ruff, mypy, codespell, header guards, copyright,
include validation, XML doc validation, dotnet-format); stage 2 platform builds only if sources changed; `concurrency:
cancel-in-progress`. The Linux matrix (`linux_builds.yml`) has ASan+UBSan (GCC and clang), TSan, release, debug and a
"minimal, everything disabled" template; it then runs: unit tests; `--doctool` and fails if the API docs diff
(forces every new API to be documented); GDExtension API JSON validation; **loading methods from older releases'
API** (`godot-compat-test`, reftags `4.5-stable,4.4-stable`); open the editor headless/Vulkan/GLES3 on a regression
project and run it 40 frames, grepping the log; test export; test the 3→4 converter. Custom cache actions
(`godot-cache-restore/save`) keep SCons caches per matrix row.

**Weak.** Unit coverage of rendering, physics, editor and import is thin (servers: 14 test cases; editor: none); the
"regression project" is a separate repo pinned at `4.0.zip`; there are no image/golden comparisons in CI; most
regressions are caught by users in betas.

**For Kettle.** Kettle's screenshot + input-replay checks are the strongest thing to keep — Godot doesn't have them.
Add: (1) a fast "static" stage (`dotnet format --verify-no-changes`, analyzers with `TreatWarningsAsErrors` for engine
projects — currently `false`/unset in `Directory.Build.props`) that gates the slow jobs; (2) path filters so docs-only
pushes skip builds; (3) golden-image comparisons with a tolerance (perceptual diff) instead of only reading PNGs;
(4) a public-API snapshot check (see §6); (5) a "minimal" build (all optional modules off) to keep seams real;
(6) NuGet + build caching; (7) run checks under `DOTNET_gcServer`/`GCStress`-lite and with trimming/AOT warnings as
errors so NativeAOT breakage is caught on Linux, not on a console.

## 6. Compatibility

**How it works.** Godot treats compatibility as a CI-enforced contract:
- **Binary/API**: `extension_api.json` is dumped and diffed against the last stable
  (`misc/scripts/validate_extension_api.sh`); every accepted break needs a justification file per PR in
  `misc/extension_api_validation/<from>_<to>/GH-xxxxx.txt` (19 for 4.5→4.6).
- **Compat methods**: when a signature changes, the old one stays as a hidden binding in a `*.compat.inc`
  (79 files), e.g. `scene/main/node.compat.inc` binds `_set_name_bind_compat_76560` via
  `ClassDB::bind_compatibility_method`; extensions resolve methods by name + hash, with legacy-hash remaps in
  `core/extension/gdextension_special_compat_hashes.cpp`. All of it sits behind `DISABLE_DEPRECATED` (386 files), so a
  build can drop it.
- **Data**: `project.godot` has `config_version` and refuses newer ones with a clear message
  (`core/config/project_settings.cpp:999`); `.tscn` has `format=` with a compat writer
  (`resource_format_text.cpp:1754`). `editor/project_upgrade/` holds the 3→4 converter (2,951 lines + 1,863-line
  renames map) and a "load and re-save everything" `ProjectUpgradeTool`, so diffs from a version bump land in one commit.

**Weak.** Major versions still broke everything (3→4 converter is regex/rename based and partial); properties silently
dropped on load are only warnings; compat code is per-method, manual and ever-growing.

**For Kettle.** .NET gives `[Obsolete("use X", error: false)]`, type forwarding, and **Microsoft.CodeAnalysis.PublicApiAnalyzers**
(`PublicAPI.Shipped.txt`/`Unshipped.txt`) — the direct equivalent of `extension_api.json` diffing, for free. For data:
every Kettle file already has `"version": 1` (`docs/Formats.md`); add (a) refuse-newer with a message, (b) an ordered list
of pure `Upgrade_N_to_N+1(JsonNode)` steps with a check per step fed by a frozen sample file, (c) never silently drop
unknown fields — keep them round-trippable and log once, (d) a "re-save all" command. Because Kettle's editor has no Save
step, upgrades must be atomic and versioned in the timeline.

## 7. Platform layer and export

**How it works.** `platform/<name>/` per OS (android, ios, linuxbsd, macos, visionos, web, windows), each with `detect.py`
(build flags), `os_*.cpp`, `display_server_*.cpp` and an `export/` plugin. `DisplayServer` (`servers/display/display_server.h`,
316 virtuals) separates windows/input/IME/clipboard/dialogs from `OS` (files, processes, time); a headless display server
makes servers and CI possible. On Linux, system libraries are **dlopen'd through generated wrappers**
(`platform/linuxbsd/*-so_wrap.c`, from hpvb/dynload-wrapper) so one binary runs with X11 or Wayland, with or without
speech-dispatcher/fontconfig. Export = prebuilt "export templates" (the engine runtime per platform/arch, debug and
release) + a packed `.pck`, optionally embedded (`binary_format/embed_pck`); templates are versioned by
`GODOT_VERSION_FULL_CONFIG` and refuse to install on mismatch (`editor/export/export_template_manager.cpp:204,293`).
Code signing, macOS notarisation, `lipo`/`macho` handling are reimplemented in `editor/export/`. Consoles are not in the
repo (NDA SDKs); third parties (W4 Games, Pineapple Works, Lone Wolf) maintain closed ports.

**Worth copying.** The OS vs display split, a headless backend, version-locked runtime templates, export that works offline
and validates its configuration before building (`has_valid_export_configuration`).

**For Kettle.** SDL3 already is our DisplayServer and handles dlopen of X11/Wayland/Pulse/PipeWire — don't rebuild that.
NativeAOT means we cannot ship "one prebuilt template + data pack" as easily; Kettle's `build --target` pipeline is the
right model, but: pin the exact .NET SDK (`global.json`), stamp runtime and data with the same version and refuse
mismatches, and keep a JIT "player" for quick iteration. Plan consoles as Godot does: keep a clean platform interface so
an NDA port lives in a private repo.

## 8. Release process

`version.py` holds major/minor/patch and `status` (`dev`); for alpha/beta/rc the status is overridden by an env var at
build time, not committed (`methods.py:157-160`). Releases go dev snapshots → betas → RCs → stable → maintenance
`x.y.z` on a branch; `CHANGELOG.md` is generated (interactive changelog) with "Breaking changes" (label `breaks compat`)
and a migration guide per release. `misc/` holds packaging (`dist/`), sanitizer suppressions, API-validation records,
`make_tarball.sh`, `purge_cache.py`, and IDE helpers (`godot.natvis`, GDB pretty printers).

**For Kettle.** Adopt a single `Version` source + commit stamp, a `breaks-compat` label that a script turns into the
changelog's breaking section, and a short beta period where Bards (and Meadow) on the new build must pass all checks.

## 9. Prioritised stability checklist for Kettle

**P0 — do now (cheap, high value)**
1. Exception boundary per component callback: log once with stack, disable component, continue. Unhandled
   exceptions on any thread → crash file (version, commit, OS, GPU, recent log) + non-zero exit.
2. Headless checks fail on any `Error` log, crash, or leak line unless allow-listed (stricter than Godot's
   `check_ci_log.py`).
3. Every file format: `version` field, refuse-newer message, ordered upgrade steps, golden sample per version.
4. Treat warnings as errors in `engine/` projects; enable nullable in new code; NativeAOT/trim analyzers on.
5. Static stage first in CI (`dotnet format --verify-no-changes`, analyzers) with path filters; cancel superseded runs
   (Kettle already does).

**P1 — next milestone**
6. Generation-checked handles for native resources; shutdown leak report by type; fail checks on leaks.
7. `AssertMainThread` guards (conditional) on object model, renderer, audio submission.
8. PublicApiAnalyzers snapshot of `Kettle.*` public API; `[Obsolete]` with a message for one release before removal;
   a justification file per break (Godot's `extension_api_validation`).
9. Golden-image comparison with tolerance for screenshot checks; keep the PNGs as CI artifacts.
10. Native crash net (signal/SEH or createdump) in release builds; ship symbols as artifacts per release.

**P2 — before public users**
11. Version-locked runtime + data stamp; pinned `global.json`; export validation before build.
12. A "minimal build" CI row (optional modules off) and a stress check for worker-thread systems.
13. Release channels (dev/beta/rc/stable) via env-stamped status; generated changelog with breaking-changes section
    and migration notes; "re-save all assets" upgrade command.
14. Crash-report UX on next launch; optional opt-in upload later.
