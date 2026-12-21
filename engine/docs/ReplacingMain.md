# Replacing `main` with Kettle (`next`): what you'd gain, lose and risk

For your decision on milestone 13 ("Bards plays on this engine; `next` becomes `main`"). Written 20 Dec 2026 from
both branches as they are on GitHub. `main` was only read. Sizes are rough: **small** is under a day of one lane's
work, **medium** is a few days, **large** is a week or more.

Some short names used below:
- **Today's engine** is what `main` holds: `src/`, `hosts/Bards`, the Unity compatibility layer.
- **Kettle** is `engine/` on `next`.

| | Today's engine (`main`) | Kettle (`next`) |
|---|---|---|
| How Bards gets in | Compiles Bards' own scripts and reads its Unity files in place, through a Unity compatibility layer (188 files) | A converter turns Bards into a Kettle project (about 1 minute; 7,566 script rewrites, 405 of 405 scripts compile). The game runs on Kettle's own API |
| Where it was checked | Windows, D3D12, the RTX 4070 laptop (about 14 ms a frame in the Overworld); later Linux/Vulkan from the cloud | Linux with a software GPU (lavapipe); Windows, macOS and Android on CI's virtual machines. **Never on a real GPU** |
| Checks | 29 headless end-to-end runs, scripts in `tools/` | 206 checks (178 fast, 28 slow or needing hardware). The fast suite passes on Linux; CI on Windows and macOS |

## 1. What `main` gives Bards that Kettle doesn't yet

Ranked by how much it would matter to you, the biggest first.

1. **A real GPU has never run Kettle. Size: unknown until tried.** Everything in Kettle's STATUS was seen through
   software renderers (lavapipe, WARP). Today's engine has run Bards on your laptop's RTX 4070 through D3D12. Kettle
   draws through the same SDL GPU, so it should work. Still, nobody has seen its frame time, its driver behaviour or
   its D3D12 path on real hardware. A ground-fog fault that appeared only on D3D12 was fixed on 20 Dec
   (notes/render.md). `try-bards.ps1` exists for exactly this test.

2. **Authoring Bards' world. Size: large.** Today's engine has the terrain editor T1–T6:
   - sculpt brushes, layers of strokes, paint, slope/height overlays and contours, and the scatter brush;
   - Bards' World plan in `hosts/Bards/World`: regeneration, plan handles, roads, structures, zones and water levels;
   - sculpting and placing in VR.

   In Kettle:
   - The terrain module has main's sculpt maths and its stroke files, but no brushes in the editor yet. STATUS lists
     "sculpting from the editor shells" as not yet.
   - Bards' own terrain comes over as Unity's baked heightmap and painted map. It draws and collides, but nothing
     can sculpt or paint it in Kettle.
   - What the Studio does have: one scattered tree can be picked, moved and scaled, as a change to ScatterField's
     list.

   If you shape Bards' world in Unity and reconvert, this doesn't block you. If you meant to stop opening Unity,
   it does.

3. **Unity stays Bards' home on `main`, automatically. Size: a decision, not code.** Today's engine runs Bards'
   current scripts and files each time, so a change made in Unity shows up on the next run. Kettle converts one way.
   - Reconverting is one command and leaves Bards untouched. So Unity can stay the source for now and Kettle reads
     it, as `try-bards` does.
   - The day you edit the converted project in Kettle instead, Unity and Kettle diverge.
   - The converted Bards is kept out of this public repository (it's Bards' content). Where it lives then is yours to
     decide (§4).

4. **Some of Bards' look. Size: medium.**
   - Today's engine compiles Bards' own ShaderLab shaders (all 59 passes) with stand-ins for URP's includes, and has
     URP's god rays (a renderer feature Bards uses), SSAO and URP's full grade order. It was matched against two of
     your Unity sunset screenshots: ![Unity left, today's engine right](../../docs/status/sunset-match.png)
   - Kettle hand-ports Bards' shaders: Flat Lit, Flat Terrain with the roads' ground detail, water, foliage and ground
     fog. It has bloom, depth of field, TAA and FSR 1. It has **no god rays and no SSAO**.
   - Neither branch has been compared with Unity shot for shot. Kettle's parity pass compared it with Bards'
     WorldPreview (`status/render/parity-*.png`). Fog density is the one thing render says needs a Unity shot.
   - Today's engine, god rays off and on: ![god rays](../../docs/status/god-rays-compare.png)
   - Kettle, the built world: ![the ruins near Swell](status/m13-bards-built-ruins.png)

5. **VR editing. Size: large; small if you don't edit in VR.**
   - Today's engine has a wrist panel, a tool wheel, placing, sculpting and passthrough in a headset.
   - Kettle plays in a headset (OpenXR, the `XrOrigin` component, checked with a mock runtime) but edits nothing
     there.
   - Neither has been tried on a real headset.

6. **What's left in Kettle's Bards table. Size: small to medium each.** From STATUS's coverage sweep:
   - The caravan screen's slot pictures are blank (render's `Camera.Render`).
   - Just after mounting, the camera passes inside the caravan, whose walls draw from inside.
   - 3D sounds may be up to 3 dB louder than Unity's (needs an ear test against Unity).

   Everything else in the table works, offline and with two to four players:
   - menus, settings and the map;
   - the journal and the songs;
   - playing instruments and the muses;
   - riding, wading and climbing;
   - day and night, crows and boars.

   ![the Overworld](status/bards/overworld.jpg) ![playing](status/bards/note-wheel.jpg)

7. **The in-game editor over the running game. Size: small.**
   - Today's engine: F1 opens an ImGui editor inside the game. It has:
     - the hierarchy, the inspector (Bards' W/E/P role badges) and handles;
     - click-to-pick by triangle;
     - pause, step, undo and save into an edit layer.
   - Kettle's Studio is a separate editor program and does all of that too. It adds:
     - Live edit on and off;
     - Play and Stop with "Keep them";
     - the Library, History and Changes;
     - several people at once.

   Missing from it: Bards' role badges, a UI (RectTransform) inspector, and the terrain panel (item 2).

8. **Steam for Bards. Size: small.**
   - Today's engine ships `steam_api64.dll` with Bards and has an upload script that already names Bards' app and
     depot.
   - Kettle has the Steam transport (rooms through Steam's relay). Builds carry Bards' app id, which the converter
     reads from Bards' build pipeline, and ship Steam's library. `--steam` lays a build out for Steam's content
     builder (docs/Steam.md). It needs a real Steam account to prove and upload.

9. **`main`'s last 15 commits, which `next` doesn't have.** From 18 Dec:
   - the Vulkan backend;
   - authored-vs-live saving;
   - menus on Kettle.UI;
   - GPU adapter logging;
   - the consoles research note.

   Kettle has its own version of each idea (Vulkan through SDL on Linux, authored and live kept apart by design,
   adapter logging in `GpuDevice`). None needs porting. They matter only for history (§3).

## 2. What Kettle has that `main` lacks

- **No Unity layer at run time.** The game runs on Kettle's own small API, which has Unity's names where Bards uses
  them. Nothing of Unity's source is copied or imitated past the names. The converter's rules and their
  before/after examples are in `modules/Unity/.../rewrite-rules.json`, checked by `unity-rewrite`.
- **Platforms.** Each makes a folder or package that runs on a clean machine:
  - Windows, Linux and the Steam Deck;
  - macOS (Metal, `.app`);
  - iOS (simulator proof), Android and Quest (APK on CI's emulator).

  Today's engine packages builds for Windows only (it also runs on Linux, unpackaged).
- **Speed and memory.**
  - The running Overworld's game frame allocates nothing per frame. The only exception is Bards' own scan, 64 B every
    5 s (`bards-studio-run`). Today's engine allocates about 330 B a frame.
  - The 21k-object Overworld opens in about 0.1 s in the kernel.
  - Textures are cooked to BC7/ASTC for each target.
- **Editing, built on the kernel.** Every edit is a named command with a who.
  - History and undo; crash recovery from the log.
  - Saved and running data kept apart, with Live edit on or off.
  - Play and Stop restart statics as Unity's domain reload does.
  - Hot reload through a collectible load context.
  - Changes saved line by line, so two people's edits merge like text, and Git LFS rules.
  - Live sessions over TCP/TLS with roles (owner, editor, viewer, agent) and invites.
- **Two editors (shells) on that kernel.** The Studio and the Level shell, with the Library, History, Changes,
  measuring, scatter picking and several-at-once.
  ![Studio stopped, offering the run's changes back](status/bards/studio-stopped-offer.png)
- **Netcode written for Bards' needs.**
  - Room codes and the Steam relay.
  - Measured on a bad network.
  - Four players: about 4.4 KB/s to each.
  - Bards' host and joiners share the horse, the caravan, songs, the journal, crows and boars.
- **Capture and replay** (8b): recordings of commands, inputs and seeds, and `--deterministic` runs.
- **Checks.** 206 checks: the converter, Bards' play, Studio, net, render and platforms. Fast ones run on every
  change; slow ones run with a Bards clone. Today's engine relies on scripted runs read by eye.

## 3. What happens to `main`'s history and branches

How the branches stand now:
- **`next` is built on `main`.** It contains `main`'s history up to 18 Dec 14:49 (commit `ec903fb`). It also still
  holds today's engine's folders (`src/`, `hosts/`, `tools/`…) beside `engine/`.
- **`main` has 15 commits since then that `next` lacks.**
- **`next` is 646 commits long.**
- **Other branches:**
  - The lanes `editor`, `render` and `net` are fully merged into `next`.
  - `main-kgnoj1` has 14 commits in neither `main` nor `next`: engine checks without a game, Kettle terrains and
    networking in a Kettle project.
  - `main-pthzun` and `claude/quirky-cerf-*` are merged.
  - `claude/dazzling-fermi-*` holds the editor-design rounds (EditorLook, PLAN). Its last 4 design commits aren't on
    `next`.
  - `claude/dreamy-ride-*` and `claude/jolly-wright-*` hold a few screenshot and doc commits.

**A. Merge, keeping `main`'s history (recommended).** Steps:
1. Tag `main` (`main-before-kettle`).
2. Merge `main` into `next`, taking `next`'s side wherever the two touch the same file (`git merge -s ours`). The 15
   commits stay in history but change no file.
3. Fast-forward `main` to the result. No force-push is needed.
4. Remove today's engine's folders in one plain commit, so `main` holds only Kettle and the history keeps the rest.

Risks:
- **One mistake in the "ours" merge.** Done carelessly, it could take `main`'s versions of the root `STATUS.md`,
  `CLAUDE.md` and `PLAN.md`. That's easy to see in the diff and easy to undo.
- **Old paths keep working.** Links into `src/` from old notes stop working once the folders go, but their history
  remains.

**B. Replace.** Point `main` at `next` with a force-push, leaving the 15 commits only on a tag.

Risks:
- It rewrites a published branch. Every clone and session that has `main` must reset; anything based on `main`'s tip
  (`main-kgnoj1`) no longer fits on it.
- If the tag is forgotten, the commits remain only in reflogs and GitHub's own records.
- Nothing is gained over A.

**C. Keep `main` as legacy.**
1. Rename today's `main` to `legacy` (or `unity-compat`) and keep it runnable.
2. Make a new `main` from `next`, as in A.

Risks:
- Two engines to keep honest. Anything fixed in one is easily forgotten in the other.
- Bards' Unity-compat path keeps drifting from Bards' scripts unless someone runs it.
- It's worth it only if you want today's engine as a fallback while Kettle meets a real GPU.

A cheap version of C: do A, but keep the old folders for a while and delete them later.

Whichever you pick:
- **GitHub settings.** The default branch stays `main`. Branch protection and CI must run Kettle's workflow
  (`.github` exists only on `next`). The CI budget note applies: run the Linux suite locally first.
- **The lanes.** Lanes then branch from and merge into `main` instead of `next`. The Coordinator's lane rules change
  one word.
- **`main-kgnoj1`.** Its 14 commits would stay unmerged by design. Kettle has its own terrain and networking.

## 4. Before you say yes

- [ ] **Play it on your PC.** Run `.\engine\ports\bards\try-bards.ps1` on the RTX laptop and play for a while. Look for:
  - a window, and a steady frame time (today's engine: about 14 ms);
  - how the mouse and the camera feel;
  - the sound.

  `%LOCALAPPDATA%\Bards\player.log` says why if it fails.
- [ ] **Look at it beside Unity.** Same places, same hours: the spawn at 10:00, the castle town at dusk, the lake.
  Decide whether missing god rays and SSAO, and the fog density, are acceptable for now or block the switch.
- [ ] **Decide where Bards is authored after the switch.**
  - Either Unity stays the source and Kettle reconverts, which is fine today.
  - Or the converted project becomes Bards' home: in Bards' own private repository, on a branch, never its `main`.
    Then the world tools (§1.2) are needed before you'd stop opening Unity.
- [ ] **Two machines.**
  - A host on the PC and a joiner on another machine or the Deck, by room code.
  - If Steam matters now, the Steam relay with a real account.
- [ ] **Checks green.** The fast suite on Linux, Windows and macOS CI. The slow Bards checks on a machine with Bards:
  - `bards-convert`, `bards-play`;
  - `bards-studio-run`, `net-bards-room`.
- [ ] **Choose A, B or C above**, and have `main` tagged before anything moves.
