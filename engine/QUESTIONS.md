# Kettle — questions and judgement calls

**Waiting on you** is the one list of what needs the user: decisions, things only they can do, and defaults they can
overturn. The Coordinator keeps it current and the plan page shows a copy. Lanes add anything for the user here, not
only in their notes. Below it, the judgement calls taken while working unattended, newest sections at the bottom.

## Waiting on you (kept current; last updated 23 Dec 2026)

**Decisions**
1. ~~Where Bards is authored~~ **Decided 23 Dec:** both, for now. Unity stays Bards' source; the converted project
   lives in the private Kettle-Games/bards-kettle and can be edited in Kettle too. Kettle keeps those edits as a layer
   reapplied after each reconversion, and flags conflicts with Unity changes (design: unity lane, docs/UnityCompat.md).
2. ~~MP4 without ffmpeg~~ **Decided 25 Dec (Coordinator, at your word):** each platform's own encoder: Media
   Foundation on Windows, VideoToolbox on macOS and iPhone, MediaCodec on Android. No new library and no native
   build of ours; H.264 licensing is the OS vendor's. Linux uses ffmpeg when it's installed, and otherwise says so.
3. **The web build:** build SDL for the browser ourselves, the same narrow exception as Jolt ([docs/Web.md](docs/Web.md)).
4. ~~Quest~~ **Decided 25 Dec:** yes, take the official OpenXR loader for Android (Khronos, Apache-2.0) from
   Google's Maven, a second narrow exception to NuGet-only, recorded in THIRD_PARTY.md. Goal: Quest builds that run
   on a headset.
5. **Bards' look:** are the missing god rays and SSAO, and the fog density, acceptable for now?
6. **Bards fixes to OK** (on a Bards branch, never its `main`): the upside-down map (one line); the boar's guarded box
   at Bellow Woods 1; a nameplate in the hat (optional).

7. **Offer Jolt fixes upstream** to JoltPhysicsSharp (we haven't contacted anyone): first the one-line fix for its
   duplicated `JPH_ContactListener_SetProcs` import, which breaks every browser build; later our iOS and browser
   build jobs, so we could drop our own packages ([natives/jolt/README.md](natives/jolt/README.md)).

13. **Two Kettles on one project** (found 23 Dec): nothing stops it, and both write the same history. Should the second
    refuse to open, or open read-only? Until you say, both open, and a scene one would overwrite is kept in
    `.kettle/kept/`.
14. **Calls by name between players** (found 23 Dec): another player's machine can call any method of an object it owns
    whose arguments fit, not only those meant for it. Fine among friends; before strangers can join, methods should
    have to be marked. Marking them changes the games' scripts, so it waits for you.

**Only you can do**
8. **Try Bards on your PC:** started 23 Dec (it builds and plays on the RTX laptop after two fixes, bafe955). Your
   feedback lifts the lanes' hold; Ultra (milestone 15) waits for it.
9. **Unity reference shots:** night from the same camera as Kettle's, a radial wheel, fog, mountains, cliffs, set
   places, a sunset at a known hour.
10. **Second machine, Steam and devices:** a two-machine session ([ports/bards/TrySession.md](ports/bards/TrySession.md)), a Steam
   test with two accounts, a real headset (a Quest build now starts in VR: install the quest APK from CI's
   `meadow-android` artifact with `adb install Meadow.apk`, and say whether it opens in the headset). You have an iPhone and an Apple developer account: what's left is a
   signing key and provisioning profile from it, added as CI secrets, for builds that install on your iPhone.
11. ~~Two branches~~ **Decided 25 Dec (Coordinator, at your word):** `docs/Authorship.md` from `claude/dreamy-ride-9ngtos`
    is on main; `claude/jolly-wright-j7buel` (screenshots from the old engine, which is gone) isn't merged. Both
    branches can be deleted on GitHub.

**Defaults taken that you can overturn**
12. HDR output off by default. The editor follows your spec over the boards in four places (Play an equal third of
    the run pill; the camera list centred on its button; Terrain in the tool pill; Move the default tool). Go Mono
    (BSD) for monospace text. Bards' look numbers kept as Kettle's own documented defaults. The Bards port folder
    inside `engine/` (`engine/ports/bards`).

**Decided 21 Dec** (for the record): physics stays on Jolt, built ourselves for iPhone and the web as our own NuGet
package, with no Evergine. Kettle is a general engine; Bards-only code moves to its port folder. The net lane builds
the agent tools (`kettle mcp`) before the PC test.

## Judgement calls

Small decisions taken while working unattended: the safer, simpler option, written down so the user can overturn it.

From 19 Dec each lane writes its new notes in its own file in [notes/](notes/README.md): [engine](notes/engine.md),
[editor](notes/editor.md), [render](notes/render.md), [net](notes/net.md).

## Scene format version 2 (2026-12-19)
- Version 1 (root `docs/Formats.md`) is Unity-shaped (fileIDs, `m_` fields, one document per component). Version 2
  keeps its envelope (`kettle`, `version`, `objects`, `$`-keys) and makes it native: one block per object with its
  components inside, 16-hex string IDs (JSON numbers can't hold 64 bits exactly), references as
  `{"$ref": id, "path": …}`. Upgrading Unity-shaped version 1 content to version 2 is the converter's job
  (milestone 13); main's engine reading version 2 is main's lane.

## Kernel details (2026-12-19)
- The command log stores the *applied* command (an undo is logged as its inverse), so a crash replay rebuilds the
  data exactly; replayed steps become ordinary undoable entries labelled "recovered: …".
- File commands change the disk at once, so the kernel saves right after each (they never sit in the log).
- A refused edit inside `begin … end` cancels the whole group (all or nothing); a refused query doesn't.
- `kettle.project.json` isn't in the file index (it's the project, not an asset).

## Shaders: HLSL through DXC first (2026-12-19)
- The plan says Slang. Its only NuGet package today is `Slang.Sdk` 0.5.1, a small third-party wrapper. Safer for
  now: write shaders in HLSL and compile with DXC (`Vortice.Dxc`, already proven on Linux → SPIR-V); HLSL is close
  enough to Slang to move later. Tracy has MIT bindings (`Tracy-CSharp`) for milestone 3.

## Live scenes (2026-12-19)
- `Transform` uses Unity's meanings (decided by the user via the Coordinator, 2026-12-19): `localPosition`,
  `localRotation`, `localScale` are relative to the parent and are the saved fields and command addresses
  (`Oak.Transform.localPosition`); `position`, `rotation`, `lossyScale` are world space.
- `step` runs its frames at once (frame length = `FrameStep`, 1/60 s), so a script or check sees the result on the
  next line.
- Bookmarks remember each live object's authorable fields and the scene's random state; private fields are rebuilt
  by Awake/Start. Remembering private state needs a serializer per type; not worth it yet.
- Behaviour types are found by reflection; `kettle-player` roots its own assembly (where the game's scripts are
  compiled) so their fields survive ahead-of-time compilation. A source generator can replace this later.
- Tracy: wired in (milestone 4) with `Tracy-CSharp` 0.13.1's native client only. It is opt-in (`--profile`), not
  always on as PLAN §10 says: a loaded client listens on a network port, which a shipped game shouldn't do unasked.
  GPU zones (timestamp queries) need SDL3 GPU support that isn't there; CPU zones cover each pass's recording.

## Rendering basics (2026-12-19)
- Built-in meshes are 1 unit (plane 1×1, not Unity's 10×10) and centred on the object, like Unity's other
  primitives. Meadow's ground is scaled 40.
- The golden-picture check compares exactly only on lavapipe (the cloud and CI); on a real GPU it checks the
  probes and skips the byte comparison.
- Forward+ clustering waits until a scene has enough lights to need it; the light list and shader loop are shaped
  so clustering only changes which lights a pixel loops over.

## Consoles and the web (2026-12-19)
- Answer written in `docs/ConsolesAndWeb.md`. Consoles: no blocker found; NativeAOT on SDL3 is the road FNA and
  shipped games use. Needs, from the user: a developer account per platform holder (NDA), then private modules for
  the SDL ports and console shader compilers. No platform code until the user decides.
- Web: SDL3 GPU has no WebGPU back end, so the web needs a second GPU back end; kept at milestone 14.
- Before any console port, behaviour registration should move from reflection to a source generator (noted, not
  started).

## Meadow and scripts (2026-12-19)
- Scripted input (`hold`, `press`, …) is handled by the host, not the kernel: input isn't saved data and the plan
  puts input recording with the input module (milestone 8). The recorder will capture it then.
- The plan sketches `hold W 30` (a key for 30 frames). Scripts hold *named inputs* instead (`hold Horizontal 1`,
  then `frames 30`, then `release Horizontal`), because games read names, not keys; the same script then works for
  keyboard, gamepad and touch.
- `Input` lives in the runtime with a fixed set of up to 32 names, fed by hosts. The device layer of milestone 8
  feeds the same names, so game code written now keeps working.
- `kettle` without a subcommand opens the project (`--project`, default the current folder). `--headless` needs a
  script, which decides when to stop.
- The `meadow` check builds `kettle` in the checks' own configuration and runs it as a separate program, so it tests
  the real command line rather than an in-process copy.

## Level shell (2026-12-19)
- A prefab file is a scene file (`"kettle": "scene"`) with one root object, named `*.prefab.json`. Placing copies it
  with fresh IDs; the copy keeps no link to the file yet (no prefab overrides until a game needs them).
- Shell clicks are sent as `Who.Mouse`. Selecting is a command too (`select …`), because the selection is kernel state
  that every client reads.
- Picking on the grid uses *saved* positions (what the shell edits). Objects wider than 4 m (grounds) and
  directional lights aren't pickable; a prefab's parts are picked with their prefab.
- No font is bundled (font licences beyond MIT/BSD/zlib/Apache/public domain would need the user's OK); the UI uses
  a system font and draws no text if none is found.
- Panels are opaque: alpha-blended panels in linear space let too much of the scene through.


## Hot reload (2026-12-19)
- Each script generation compiles in memory into its own collectible load context. A swap carries instance fields
  across by name (public and private, base classes too); a field whose type changed, or that holds something from
  the old generation that has no new counterpart, keeps the new type's default.
- Statics are not carried over (a new generation starts with fresh statics); the static watch is re-armed.
- A behaviour whose type is gone is destroyed (OnDestroy from the old code), and a faulted behaviour gets another
  chance after a swap.
- A script that doesn't compile keeps the old generation running; the errors go to the feed.
- The window editor reloads a quarter second after the last `.cs` change under the scripts folder.

## Physics, input, audio (2026-12-19)
- One physics world per runtime (Unity's default physics scene), made when the first collider appears. Each object
  with colliders is one body; colliders on child objects of a Rigidbody are their own static bodies (Unity would make
  them part of the parent's body). No trigger colliders or collision callbacks yet: Meadow needs none.
- Static colliders follow commands that move them (and their parents); one a script moves needs a kinematic
  Rigidbody, as Unity advises. Moving a dynamic body's transform teleports it and keeps its velocity.
- Meadow's hero is not a physics body: it walks on whatever collider a ray finds under its feet (stepping up to
  0.6 m, falling off edges) and passes through walls. A character controller with collide-and-slide can come with a
  game that needs one.
- Sounds are generated files in `games/Meadow/sounds` (made by us; no licence question). Headless sessions render
  sound in step with the frames (800 samples a frame at 60 fps); windowed ones play through SDL and run silent with a
  warning when there's no audio device.
- Input recordings are text (`kettle-input 1`), changes only. The player takes `--record-input`/`--replay-input`;
  replay is exact in a deterministic runtime. Gamepads: SDL's standard layout, the first one connected.

## Changes and merging (2026-12-19)
- Two "checkpoint" words: the older `checkpoint NAME` is a mark in this session's undo timeline (for `back NAME`);
  `changes save` / `save checkpoint` is a git commit. Kept both; the panel can show them differently.
- Get latest, switch and merge refuse to start with unsaved checkpoint changes (save a checkpoint first), so a pull
  never has to merge with work that's only on disk. The reload that follows is undoable like any edit; undoing it
  leaves the scene different from the checkpoint, which `changes` then lists.
- A merge with conflicts writes ours into the file and keeps the list in `.git/kettle-conflicts.json`; resolving
  stages the file once its last conflict is settled. A file the driver can't merge (binary, or broken JSON) is one
  whole-file conflict, resolved with git for now.
- The merge driver doesn't refresh asset paths written in scenes; the next save in the editor does.
- `kettle new` writes a project in format version 2, with LFS for png/jpg/tga/psd/exr/hdr, gltf/glb/fbx/obj and
  wav/ogg/mp3/flac (see `SourceControl.Attributes`).

## Capture (2026-12-19)
- Encoders: the plan lists SVT-AV1, hardware H.264/HEVC/AV1 (NVENC/AMF/QSV/VideoToolbox), minimp4, libwebm, FLAC and
  Opus. None of them has a NuGet package with native binaries for our platforms. Per §13, nothing more was done about
  them. Instead:
  - the engine writes masters (Y4M video, float WAV, optional PNGs);
  - `--mp4` runs an ffmpeg the user installed as an outside tool, as the plan allows.
  - An encoder package (for example our own NuGet wrapping SVT-AV1 and minimp4) is the user's call.
- Y4M is uncompressed (about 80 MB a second at 720p60), so it suits short captures and masters only. Live capture
  writes Y4M too. A real encoder on the writer thread is the next step once one is chosen.
- Motion blur is left out for now: input recordings count frames, so sub-frame steps would replay input at the wrong
  time.
- The offline picture for frame N is drawn after frame N's update, matching the sound rendered in that frame's end.
  The sync check holds both to the same frame exactly.

## Live sessions (2026-12-19)
- The server is plain TCP on loopback by default, names trusted. Any other address (`--listen`, `--any`) or
  `--secure` means TLS and invites; there is no way to run plain TCP off loopback (safer; a tunnel still works).
  `--any` used to mean plain TCP on every address: it now means TLS with invites.
- Trust is the invite token itself: it pins the server's self-signed certificate (128 bits of its SHA-256) and holds a
  128-bit secret. No certificate authority, no accounts. Whoever has a token has its role until it's revoked; anyone
  already joined stays until they leave. Real accounts can come with the studio work.
- The certificate's private key and the invite hashes live in the served project's `.kettle/serve/` (git-ignored,
  mode 600). Deleting `server.pfx` makes every invite stale.
- `kettle join` doesn't fetch the project: the joiner works in their own clone and the session brings its scenes up to
  date. It warns when the project names differ.
- ~~Undo in a session is refused, rather than merged, when someone else has since changed the same thing.~~ Changed
  (20 Dec, to match the kernel's `undo mine`): it's put back over theirs all the same, and the undoer alone is told
  "<who> had changed it since". Redo of that undo is your edit again. `back` and `revert` are still refused over
  someone else's later edit.
- Locks are enforced by the server on what an edit touched (its deltas), not on what it names, so a parent's delete
  touching a locked child is refused too.
- The edit log lives in the server's memory for the session (catch-up uses it). After `kettle serve` restarts,
  clients rejoin with the saved files.

## Shipping (2026-12-19)
- The shipped program is named after the game (`Meadow`), not `kettle-player`. Characters a shell or file system
  trips on become `-`. The debug symbols keep their published names (`kettle-player.dbg`), because the program's debug
  link names that file.
- The glibc budget is 2.34, which is what the NativeAOT runtime and SDL3 already need. That runs on SteamOS 3, on
  Ubuntu 22.04 and later, and under Steam's default runtime for native games, which uses the host's glibc. It would
  not run inside the older Steam Linux Runtime "sniper" container (glibc 2.31). Lowering it means building on an
  older distribution, which can wait until a store asks for it.
- A clean Windows is taken as Windows 10 or later with its universal C runtime (`api-ms-win-crt-*`). The Visual C++
  redistributable is not assumed: a DLL that needs it fails the build.
- Libraries loaded later by name (Vulkan, X11, Wayland, ALSA or PulseAudio, D3D12) are the system's own and aren't
  checked at build time. The clean-folder run is what proves they load.

## Studio shell (2026-12-19)
- Pull-request pictures: a comment can't upload images. The default (the Coordinator's call) makes no new branch
  and gives CI no write access to the code: the pictures are the run's `scene-pictures` artifact, the job summary
  lists the changed scenes, and one comment says the changes in plain words and links to the run (permissions
  `contents: read`, `pull-requests: write`). Seeing a picture takes a download. The other way, pictures pushed to a
  `kettle-pictures` branch and shown inline in the comment, needs `contents: write` and that branch; the user can
  switch to it later.
- Picking in the 3D view uses a sphere per object, sized from its saved scale. Objects over 6 m across (grounds) and
  suns are picked in the hierarchy, so they don't swallow clicks meant for what stands on them.
- The UI font is ASCII only, so panels avoid other characters.
- The studio places a prefab at the view's centre, on the ground.

## Apple (2026-12-19)
- DXC has no macOS build on NuGet, so a Mac can't compile HLSL. Each engine shader's SPIR-V is kept in the
  repository (`Shaders/spirv/`, with its source key); a Mac turns it into MSL with SPIRV-Cross. After changing a
  shader, `kettle shaders` on Linux or Windows rewrites them, and the `shaders` check fails until they're committed.
  Game-written shaders on a Mac would need the same, or Slang (which has Mac builds) once shaders move to it.
- One MSL serves macOS and iOS (written for macOS); an iOS-specific translation can come if a shader needs it.
- Mac builds are ad-hoc signed on the build machine. Real signing and notarizing need an Apple developer account
  and CI secrets; until then a downloaded build needs right-click, Open the first time.
- The bundle identifier defaults to `games.kettle.<name>`; a project sets its own with `targets.macos.bundleId`.
- iOS builds use the newest Xcode on the Mac (`KETTLE_XCODE` picks another), and skip .NET for iOS's own Xcode
  version gate, because CI Macs trail it by a release (the runner has Xcode 26.3; .NET for iOS 27.3 asks for 27.3).
  `KETTLE_XCODE_STRICT=1` restores the gate. A store build should use the Xcode the SDK names.
- ~~Jolt has no iOS build on NuGet~~ Settled 21 Dec: we build joltc ourselves (natives/jolt) and the iOS player
  references our Kettle.Jolt.Native.iOS; the simulator check now expects physics.
- A device build needs a signing identity and provisioning profile (Apple developer account, CI secrets). Without
  one, `kettle build --all` on a Mac leaves ios out and says so; the simulator build needs none.

## Android and Quest (2026-12-19)

- The Android player uses Mono's full ahead-of-time compile, not NativeAOT: NativeAOT for Android is still
  experimental in .NET 10. The same Program.cs runs; SDL's Java activity (from the SDL NuGet package) starts it.
- The game's files travel in the APK's assets and are copied into the app's private folder on the first start (and
  after each new install), so the player reads plain files as on a desktop. Reading straight from the APK would save
  that copy and the disk space; it can come if start time or size asks for it.
- An android APK carries arm64 (phones, Quest) and x64 (Chromebooks, the emulator); quest carries arm64 only.
- APKs are signed with the Android SDK's debug key unless `KETTLE_ANDROID_KEYSTORE` (with `_PASS` and
  `KETTLE_ANDROID_KEY_ALIAS`) names a real one: fine for adb, not for a store. Store keys will be CI secrets.
- The quest target is, for now, the Android app running as a flat window in the headset. Stereo rendering and
  OpenXR come with XR in milestone 12b; until then "Meadow on a headset" means a window, not VR.
- This cloud machine can't fetch the Android SDK (Google's download host isn't allowed), so Android is built and run
  on CI only (the android job). The C# compiles here against a stub SDK folder.

## CI minutes (2026-12-19)

- GitHub stopped starting the engine's CI jobs: "recent account payments have failed or your spending limit needs to
  be increased". The macOS job costs the most (Mac minutes count ten times on a private repository). Until the
  limit is raised nothing new is proved on CI. The safer choice, if minutes stay tight: run the macos job only when
  Apple-related files change or by hand (`workflow_dispatch`). That's a workflow change for the Coordinator, not
  made yet.

## Networking (2026-12-19)

- Movement is owner-authoritative: a player moves its own character and the host passes the pose on (like Unity's
  "client network transform"). It's the simplest thing that feels good in co-op; the host can't stop a cheating
  player. Server-side movement with prediction is a later choice per game (`ownerAuthority: false` already makes the
  host the mover).
- RPCs are named methods called through `ServerRpc("Name", args)` and found by reflection, not generated code. That's
  fine for AOT because a game's scripts are kept whole in the player. Main's RPC source generator could give typed
  calls later.
- LiteNetLib allocates a new packet when its pool runs dry, i.e. when frames are stepped much faster than the
  network thread recycles. At a game's pace a moving player costs 0 bytes a frame (net-messages checks it).
- The Meadow network player is a separate prefab (`prefabs/hero.prefab.json`, project setting `netPlayer`). The
  scene's own Player (the walker) stays as it was.

## Steam (2026-12-19)

- **Steamworks.NET 2024.8.0 from NuGet** (MIT), not Facepunch.Steamworks (its NuGet package is Windows-only, from 2021,
  and carries Valve's steam_api64.dll). Main compiled Bards' own Steamworks.NET copy (2025.164.1) instead. If the Bards
  move does the same, Bards' copy and ours both define `Steamworks.*`: C# picks the game's own types (warning CS0436)
  and both call the same steam_api, so it builds and runs, but one copy is better. Options: drop ours from the player
  for that game, or have the converter leave Bards' copy out and use ours. Left for the engine lane and Coordinator.
- **Version:** our bindings are 2024.8.0; Bards ships the steam_api64 of 2025.164.1. Steam keeps old interface versions
  in newer libraries as a rule, but this pairing hasn't run against real Steam.
- **Rooms are public lobbies** found by code, as main did. Friends-only rooms, invites through the Steam overlay and a
  lobby browser can come when a menu needs them.
- **Room codes are random** (6 characters, about a billion), not derived from the lobby id, so they stay short; two rooms
  with one code would join the first Steam lists. A clash is unlikely enough at this scale.

## Netcode on a bad network (2026-12-19)

- **No host migration: a clean host-left path instead.** Migrating means a player taking over the host's state
  (variables, spawned objects, who owns what) and everyone reconnecting to it, which over Steam's relay also means a
  new lobby. That's a big piece for a co-op game whose rooms are short. When the host goes, players are told why, the
  room's objects go, and the game carries on alone (Unity's Netcode does the same: no migration).
- **Simulated latency is on the sending side only**, so a round trip gets it twice only when both ends simulate (as the
  player's `--net-sim` does). Reliable loss is modelled as a resend one round trip later, not LiteNetLib's real
  timers.
- **Interpolation is the default** for `NetworkTransform` (`interpolationDelay` 0.1 s), Unity's default too. A game
  that wants the old easing sets `interpolationDelay: 0`; `smoothing: 0` still snaps.
- **The pose message changed** (it carries the mover's time), so the netcode's connection key went from
  `kettle-net-1` to `kettle-net-2`: an older build is refused at connect instead of misreading poses.

## Animation, terrain and game UI (2026-12-19)

- The Animator's skeleton is its object and the objects under it, and it moves their transforms. There is no skinned
  mesh in the renderer yet, so it animates rigs of objects, not vertices. Skinning comes with imported meshes
  (milestone 13).
- Terrain is saved as a base plus sculpt strokes (`*.terrain.json`), not as a heightmap image. Strokes merge like
  text, and the resolution can change without losing work. A converted Unity terrain will become a raw 16-bit base
  file with no strokes.
- Terrain is one mesh per terrain for now (no chunks or LOD). That suits terrains up to about 257², not Bards' big
  ones. Chunking comes when a big terrain is converted.
- Main's UI is in a new module, **GameUI** (namespace `Kettle.GameUI`), beside the editor's small `UI` module. Both
  have a `UiCanvas` and a `UiFont`, and the editor shells stay on the small one. Moving the shells onto GameUI and
  merging the two can come later.
- GameUI shapes text with stb_truetype (one glyph per character, with the font's kerning), not HarfBuzz as main did.
  HarfBuzz would add a native library on six platforms. Ligatures and complex scripts (Arabic, Indic) wait for a game
  that needs them; English and Japanese work.
- GameUI's glass draws without its blurred backdrop: main blurred the target between passes, and the engine's renderer
  draws overlays in one pass over its output. A blur pass in the render graph can come with the first game that
  uses glass.
- Game scripts reach the UI through a static, `GameUi.ui` (the runtime last registered), as Unity games reach
  `Input`. One runtime per player makes that safe; the checks register their own.
- XR's OpenXR code lives in the platform layer (it calls SDL's GPU and OpenXR functions, which only the platform
  may); the XR module holds what a game sees (XR Origin, `Headset`, eye rendering). The mock runtime for checks is
  managed code behind the same API table, plus two hooks for the session and swapchain images, instead of main's
  jump-stub DLL and D3D12: it runs on every platform, but leaves SDL's own XR calls to a real headset.
- The scripts' entry point is `Headset`, not `XR`: a class named `XR` would clash with the `Kettle.XR` namespace in
  any script under `Kettle.*`.
- The platform's size budget went from 64 to 96 KB for the OpenXR code (it is 78 KB now). Splitting XR into its own
  platform assembly is the other way, if the budget should stay tight.
- Textures ship as KTX2 holding uncompressed RGBA8 with mips. There is no NuGet package for Basis Universal or
  KTX-Software (only an undocumented `libktx.NET` beta), so GPU-compressed textures (BC7 on desktop, ASTC on phones
  and Quest) wait. The KTX2 reader and writer are the engine's own, from the specification. Bards has few textures,
  so this costs memory but not much.
- A cooked file keeps its source path: in a build, `models/lute.glb` holds .kmodel bytes and `ui/icon.png` holds
  KTX2 bytes. References by path (scenes, Unity-style) keep working without a rename table. Loaders check the magic
  bytes.
- Standalone images are cooked as sRGB colour. Normal maps and masks need their import setting (Unity's
  `textureType`), which the Bards converter will pass on.
- Bards' models are read from a clone of Bards by the checks, never copied into this repository: their licences
  aren't written down in Bards. The checks' own test model is made in code.
- Two of Bards' models are FBX (`CP_Clarinet`, `CP_Horn`). Only glTF is imported. The converter (milestone 13) can
  convert them, or someone can export them to .glb once.
- The glTF importer lives in a new editor-side project, `Kettle.Render.Import` (layer `module-kernel`), because the
  pipeline may only reference the runtime. Modules give the pipeline their cookers through `Cookers.Register`, and
  the editor and checks register them at start.
- Skins, morph targets, animations, KHR_texture_transform and second UV sets in glTF aren't read yet. Alpha-masked
  surfaces cast solid shadows, and see-through ones cast none.
- Post-processing: a local volume is a box (`size`, scaled by its transform), not a collider. Vignette has no
  `rounded` option. White balance uses a black-body colour shift, not URP's exact LMS maths, so the same numbers look
  close but not identical. Fog is a volume effect (the converter will turn Bards' RenderSettings fog into one); it
  colours surfaces, not the sky, which keeps its camera colour.
- The composite's dither is still (the same every frame). A moving one is better once TAA can average it away.
- TAA reprojects by the camera's movement only: there are no per-object motion vectors yet, so a moving object
  relies on the colour clamp (it can look soft while it moves). Motion vectors come with skinned animation.
- FSR's RCAS sharpening defaults to 1 stop below the most, not AMD's 0.2: with 0.2 the upscaled picture came out
  half again as sharp as the full-size one (overshoot on soft, foggy scenes). `SceneRenderer.Sharpness` changes it.
- Milestone 13: converted Bards content isn't committed. `engine/games/Bards/` is ignored by git (its port, port.json and replacements/, is in `engine/ports/bards/`), and the checks
  convert into a scratch folder. Bards' licence isn't written down, and the engine repository may be public. Pictures
  of the converted Bards are in `docs/status` (m13-overworld*.png), as for other milestones; they can come out if
  Bards should stay private.
- Objects switched off in Unity are now kept, switched off (`"active": false` on the object in the scene file, a new
  object-level member; absent means on). A script's `SetActive` at run time is live only, as Unity's is; the `active
  <obj> on|off` command changes the saved state. The shells don't show or toggle it yet.
- The Overworld terrain is 2049² samples in Unity; the converter thins it to 1025² (every second sample) for now, so
  the mesh and the heightfield stay reasonable. Terrain LOD or chunking would allow the full size.
- Each converted model embeds its textures (as cooked models do). Bards' 149 Overworld models come to 77 MB, mostly
  repeated textures. Shared texture files are the fix.
- Trigger colliders are left out, not made solid: Kettle's physics has no triggers yet.
- Milestone 13 scripts: Unity's PascalCase vector and quaternion statics (`Quaternion.Euler`, `LookRotation`,
  `Vector3.Angle`, `rotation * vector`) are C# 14 extension members on System.Numerics in Kettle.Core
  (`VectorMath`), so they keep Unity's names. Lowercase ones (`Vector3.up`, `.x`, `.magnitude`) are rewritten to
  .NET's names instead, as agreed (no lowercase layer).
- `Application.isPlaying` is rewritten to `true`: Kettle has no play mode, so scripts always run. Code that Bards
  guards with `!Application.isPlaying` (editor-time previews) becomes dead code; it needs a look by hand.
- `OnValidate` is called before Awake and after each change to a saved field, in the editor and in the player alike
  (Unity calls it only in its editor). It's meant for clamping fields, so running it in the player should be harmless.
- `Time.time` stays a double in Kettle; the rewrite casts it to float where Unity code expects one.
- `[RequireComponent]` and `[DisallowMultipleComponent]` are read by nothing yet; the editor's "add component" should
  honour them.
- `Rigidbody.velocity` was renamed `linearVelocity` (Unity 6's name, which Bards uses).
- Netcode: `OnNetworkSpawn` runs before Start, offline too (a game without a session is its own host, as Kettle's
  Net module already treats it), so `IsSpawned` is true offline. Hosting or joining later doesn't call it again.
  Unity's attribute RPCs (`[Rpc(SendTo.NotMe)]`, 4 in Bards) aren't supported: Kettle's RPCs are named calls
  (`ServerRpc(nameof(M), args)`), because a direct method call can't be sent without rewriting the IL. The converter
  could rewrite those 4 calls; they're left by hand for now.

- `Color` became a mutable record struct (Unity code writes `c.a = 0.5f`). Kettle's own code only reads it, so nothing
  changed there. Unity's `Rect` is now `Kettle.Rect`; the shells keep their own `Kettle.UI.Rect` through a
  `using Rect = Kettle.UI.Rect;` alias, because a type in an enclosing namespace wins over a plain using.
- Kettle's GPU renderer class was renamed `Renderer` → `SceneRenderer`, so `Renderer` can mean what Unity developers
  know: the base component of everything that draws (Bards uses it about 45 times, as `GetComponentsInChildren<Renderer>()`
  and `renderer.sharedMaterial`). `Shape` and `Model` derive from it.
- Scripted meshes have no vertex colours on the GPU (Kettle's vertex has none): each sub-mesh is drawn with its
  vertices' average colour times its material's, as the converter does for imported meshes. Bards' grass, trees and
  capes are coloured by vertex, so they'll look flatter until the vertex gets a colour.
- `MeshFilter.mesh` is the same mesh as `sharedMesh` (Unity copies an asset mesh on first read; meshes here are all
  made in code). Objects converted from a Unity scene are `Shape`s or `Model`s, so `GetComponent<MeshFilter>()` on
  them gives null; Bards code that reads an imported mesh's bounds that way needs a look.
- `Material` keeps every value but draws with only the lit shader's: base colour, metallic, smoothness and emission.
  Textures (`SetTexture`, `mainTexture`), keywords and render queues are kept or ignored; Bards' custom shaders (wind,
  water, toon outlines) have no Kettle counterpart yet. `Shader.Find` gives a shader for any name (Unity gives null
  for one it doesn't know). Unity's `VertexAttribute` enum was left out: Kettle.Platform has one of that name, and
  the two would clash in code that uses both (2 uses in Bards, left by hand).
- Layers belong to the object (`entity.layer`, Unity's meaning) rather than the collider, as Kettle had them. Layer
  names are Unity's built-in ones only: the converter doesn't read a project's own names from
  `ProjectSettings/TagManager.asset` yet (Bards calls `LayerMask.NameToLayer` 3 times). There is no `layer` command
  yet; a layer is changed in the scene file or by a script.
- Physics queries now leave out layer 2 ("Ignore Raycast") by default, as Unity's do. Kettle has no trigger colliders
  yet, so `QueryTriggerInteraction` changes nothing. `Physics.ComputePenetration` and `IgnoreCollision` (3 uses in
  Bards) aren't there yet.
- `Gizmos` keep their colour and matrix and draw nothing: Kettle's editor doesn't call `OnDrawGizmos` yet.
- Unity's UI draws through the game UI's canvas, over what's declared in code. Not yet: pointer and pad input
  (`Button`, `EventSystem`, `GraphicRaycaster` is kept but does nothing), layout groups and `ContentSizeFitter`,
  world-space canvases and 3D `TextMeshPro`, rotation under a canvas, radial fills (drawn whole), tiled images (drawn
  stretched), italic, underline and rich-text styling (tags are taken out), TextMesh Pro font assets (Kettle's
  system sans is used for all text). Canvases in converted scenes aren't brought over yet; Bards makes all of its UI
  in code.
- The UI's colours blend in linear light, as the game UI's always have, so a 90%-opaque panel shows a little more of
  the scene than it would in Unity (which blends UI in gamma space by default).
- `Texture2D` keeps 8-bit RGBA whatever format is asked for, and its GPU copy is made by the game UI only (materials
  don't take textures yet).
- Unity's `Matrix4x4` is System.Numerics' `Matrix4x4` with Unity's helpers added, not a type of its own. The two
  store a transform transposed (Unity's act on column vectors), so Unity's `a * b` (b first) is `b * a` here: the
  converter swaps the operands of every product of two matrices once, nested ones too. Element access (`m.m03`,
  `m[r, c]`, `GetColumn`) isn't mapped (Bards doesn't use it); if it ever is, row and column swap as well.
- `Resources.Load` asks a loader the host sets; there is none yet, because the converter doesn't bring
  ScriptableObject `.asset` files over yet. Bards' design assets (`DesignAsset.Load`) fall back to their classes'
  defaults until it does. `AnimationCurve` ignores wrap modes and key weights (Bards makes its curves in code and
  uses neither).
- Unity names a sub-asset of an imported `.inputactions` file by a hash: an `InputActionReference`'s file ID is
  XxHash64 (seed 0) of `"Type:MonoBehaviour->" + actionId + "0"`. Worked out from Bards' 17 references, all of which
  it matches; a reference it doesn't match is left as a missing reference in the report.
- Bards uses three packages from Kettle-Games/core (`com.kettle.inputicons`, `.buildtools`, `.editor`) whose sources
  aren't in the Bards clone, so their names (`InputGlyphs`, `InputFamily`) stay as errors. Next step: read them from
  that repository, or a local packages folder, the same way as Bards' own scripts.
- The Input System's gamepad is one pad (the first connected); `Gamepad.all` and several local players aren't there
  (Bards doesn't use them). Interactions and processors in `.inputactions` (hold, tap, invert) are read but ignored.
- Static Unity-style code (`SceneManager`, `Camera.main`, a static `new GameObject`) reaches "the running game" through
  `Runtime.Current`: the runtime that last ran a frame or loaded a scene. Fine for one game per process (the player);
  an editor running several runtimes on one thread switches it as each one ticks. Camera `cullingMask` is kept but
  the renderer still draws every layer.
- Unity's UI input runs on what the canvases drew the frame before (as Unity raycasts last frame's layout), and state
  tints change at once (Unity fades them over `fadeDuration`). The GameUI module now depends on the Input module (for
  `InputSystemUIInputModule`), and its size budget went from 256 to 320 KB for the Unity UI layer; if that's too much,
  the Unity-named UI could become its own module.
- `new Entity(name)` is public now (Unity's `new GameObject`): it makes the object in the active scene. The converter
  still writes `scene.Spawn(name)` inside a behaviour so its objects stay in its own scene; it keeps
  `new GameObject(name) { … }` with an initializer as `new Entity(name) { … }`.
- Unity audio: `OnAudioFilterRead` is found on the source's object when its component list changes. One-shots don't go through the filters. `AudioSettings.Reset` keeps the
  mixer as it is (returns true) and `OnAudioConfigurationChanged` never fires; `AudioListener.pause` is kept but the
  sound pauses with the runtime. `Microphone` (Bards' voice chat) isn't done yet: it needs SDL3's recording device.
- `LineRenderer` colours: Kettle's meshes have no vertex colours yet, so a line is drawn in its gradient's colour
  halfway along (times its material); Bards' destination column fades to clear at the top in Unity and is evenly
  half-faded here. Caps and corners (`numCapVertices`, `numCornerVertices`) are square; `textureMode` is always
  Stretch. Vertex colours in the mesh format would fix the first (and Mesh.colors, which are averaged per sub-mesh).
- `Kettle.Object` is now the base of objects, behaviours and assets. Unity's `== null` on a destroyed object isn't
  copied (it would slow every comparison and hide real nulls); `if (thing)` and `!thing` are, and Bards' own
  `obj == null` checks after Destroy see the object until the field is cleared. `MaterialPropertyBlock` is an Object
  here (it shares its base with Material).
- `Instantiate` copies a live object or a prefab template (prefabs named in script fields are converted and read
  as templates). Prefabs named only by ScriptableObject assets or by `Resources.Load` aren't brought over yet; the
  report's object and left-behind counts now include the referenced prefabs' contents. Which assemblies count as Kettle's own
  (their components' public properties copied) comes from an assembly mark that runtime/ and modules/ set in their
  Directory.Build.props. Triggers are bodies for queries only: no OnTriggerEnter/Stay/Exit or OnCollision messages (Bards
  has none); a rigidbody with only trigger colliders doesn't fall (its body is the triggers' kinematic sensor).
- `RenderSettings.skybox` and `sun` are kept, not drawn: the sky is the camera's clear colour and the sun the first
  directional light. Ambient's equator colour isn't used (Kettle's ambient is sky and ground).
- `Application.isFocused` stays true: the player doesn't pass on window focus yet.
- Android CI: the activity had been paused and stopped before its first frame on the emulator; waking it and putting
  its lock screen away first fixed it (green).
- Particles are unlit squares (no Stretch, Mesh or Vertical modes yet: Stretch and Vertical draw as squares, Mesh
  as nothing different); `maxParticleSize` (a share of the screen) isn't applied; bursts, sub-emitters, collision,
  trails, texture-sheet animation and colouring by the shape's texture aren't there. Mesh and Box shells emit from
  the volume. Bards' smoke and weather should read; sparks that stretch will look round.
- Coroutines: only what Bards yields (null, `WaitForSeconds`, a `Coroutine`, an `IEnumerator`) is understood;
  anything else waits a frame, with a warning. A hot reload stops the coroutines of the behaviours it swaps (their
  iterators belong to the old code), with a warning; a game can start them again in `OnReloaded`. A coroutine waiting on
  a nested one resumes the frame after it ends.
- `MeshCollider` is in: physics reads a code mesh through a core `ITriangleSource` (Render's Mesh has it) and a
  converted one from a `.kcol` file of its own, so Physics still depends only on Kettle.Core (the converter references
  Physics to write the file). A non-convex mesh's `ClosestPoint` gives the point back (Unity can't answer it either);
  a convex one's is the nearest point of its bounds. A hollow mesh on a moving rigidbody becomes its hull.
- `Time.realtimeSinceStartup` is the real clock even in deterministic runs; Bards reads it for hitch timing and
  editor-only animation, which a replay doesn't need to match.
- Game plugins: the editor and `unity-convert` load them; a player build references the plugins folder, but no player
  with a plugin has been built yet, and NativeAOT's trimming of Newtonsoft.Json (which reflects) isn't rooted or checked.
  The safer guess: root the plugin assemblies whole when the first player needs them.
- Converted UI: RectTransform saves its anchored position as `m_AnchoredPosition` and TextMesh Pro its text as `m_text`
  (Unity's own serialized names: the properties `anchoredPosition` and `text` can't also be fields), a Selectable its
  switch as `m_Interactable`, a LineRenderer its points as `m_Positions`/`m_PositionCount`. A component's saved switch is
  the reserved field `"enabled"`. Sprites, tint colours (`ColorBlock`), layout padding (`RectOffset`) and a line's
  colour and width curve aren't saved field types yet; the simple option was to leave them at their defaults and count
  them in the report.

## Bards port choices

The user's guidance (relayed 2026-12-19): keep the human decisions (gameplay rules, feel, look, content, tuning
numbers, names players see), not the "how". The visuals, the character controller, the horse, the caravan and most
systems are the reference and port **faithfully**: the same numbers, timings, camera and look. Only dev tools,
scaffolding, duplicated code and code that works around Unity are rewritten **cleanly**. The plan lives in
`ports/bards/port.json`; replacements live in `ports/bards/replacements/`. Each choice is listed here to overrule.

- **SoundGym dropped** (`Assets/Scripts/SoundGym/`, 279 of the compiler errors): an IMGUI sound-testing tool for
  development. Kettle won't grow IMGUI for it. It can be rebuilt on GameUI if wanted.
- **Faithful, by default**: Player, Riding (horse, caravan), Climbing, Rig, Environment visuals, World generation,
  Music/Midi/Songs/Singing, Muses, Interaction, Items, Journal, the Tuning profiles' numbers, the Map and HUD.
- **Clean rewrite, planned** (not done yet): the settings screens (on Kettle's quality tiers), the menu's frosted
  glass (a GameUI blur backdrop), session bootstrap (SessionController, GameScenes, NetworkManager setup on Kettle sessions; per-object
  sync stays compat), voice chat (later, on a platform microphone; no voice until then), Core's Registry, the
  HitchRecorder and editor-only code.
- **IgnoreCollision** is checked per contact in Jolt's contact validation, which JoltPhysicsSharp calls into managed
  code; it is switched on from the first IgnoreCollision only (Bards' caravan, while hitched). If that shows up in a
  profile, a Jolt group filter per hitched set is the cheaper way.
- **QualitySettings' levels** are Kettle's four render tiers (Low, Medium, High, Ultra), not Bards' two Unity levels
  (Mobile, PC). Bards already drops a saved level at startup, so only the settings screen's names differ.
- `kettle convert-unity` (hosts/Editor, the editor lane's folder) doesn't take the port plan yet. Only `bards-convert`
  applies it. Wiring it in is a one-line `--port <dir>` option, routed through the Coordinator.
- Render lane, skinned meshes: a saved `SkinnedMeshRenderer` finds its bones **by name** under `rootBone` (or the
  object's topmost parent), because arrays of object references aren't authorable fields yet. Duplicate bone names
  under one root would take the first found. If the converter needs Unity's exact `m_Bones` order, either Core gains
  authorable reference arrays, or the converter writes the bone names into the .kmodel's `SkinData.JointNames` (what
  it does for glTF). `Mesh.bindposes` are row-vector (System.Numerics) matrices: the converter transposes Unity's.
  Bones' world matrices are read through `Transform.localToWorldMatrix` (walks the parents per bone); fine for Bards'
  few characters, worth a cached pass if crowds come.

- **UI, smaller choices** for Bards' screens: a `ScrollRect` scrolls by the wheel and its scrollbars, not by dragging
  its content (Bards' lists are short and read by mouse or pad); Elastic and Unrestricted clamp like Clamped. A
  `TMP_InputField` has no drawn caret or selection yet (typing, limits and Enter work). A `Mask` clips to its rect, or
  to a circle (a pill for non-square rects) when its sprite is a disc; other shapes clip to the rect. `BaseMeshEffect`
  applies to script-made meshes (`MaskableGraphic`) only, not to images and text. The Input System's scroll wheel is
  120 per notch, as Unity's, and the UI module divides it back to notches.
- **Bards-side fix, waiting for your say-so: the map screen's picture is upside down, in Unity too** (2026-12-20). The
  fix is to drop the `Flip` in `OpenWorldSetup.BuildWorldMap`, then run Generate Open World. Kettle shows the picture
  as Unity does and doesn't flip it itself. Details are in `notes/engine.md` (Questions).

## Render lane: HDR output (2026-12-19)
- Auto picks HDR only when the window's display reports HDR on (SDL_PROP_DISPLAY_HDR_ENABLED); scRGB is the fallback.
  If a game should stay SDR, set `renderer.Hdr = HdrMode.Off` or `KETTLE_HDR=off`.
- In HDR, FSR's upscale is skipped (the encode pass stretches the scaled picture) and live frame capture is skipped
  (one "not yet:" warning). XR renders to its own targets and should keep `Hdr = Off`.
- The platform layer gained a small hook: `DisplayOutput`, `GpuDevice.Output/SupportsOutput/SetOutput`,
  `DisplayHdrEnabled/DisplayPaperWhite/DisplayHeadroom`, and `EndFrameAndRead` sizes rows by the target's format.

## Editor lane (2026-12-19)
- UI scale: headless runs read only `--ui-scale` (not the user's editor.json), so checks come out the same on every
  machine. Ctrl with +, - or 0 changes the scale in the window and saves it.
- The mouse is in window coordinates; the editor maps it to points with `GpuDevice.PixelDensity`. Games reading
  `Mouse.Position` on macOS or scaled Wayland still get points, not the pixels its comment promises (the engine lane's
  call).
- Scene view: looking with the right button doesn't hide or capture the cursor (Unity does). It would need SDL's
  relative mouse mode from the platform; the cursor can leave the window mid-look for now.
- Q and E fly straight down and up (world up), not along the camera's tilted up. Alt + right-drag zooms in when
  dragged right or up. Both are guesses at Unity's feel; easy to flip.
- Frost wants the renderer's blur under its panels (EditorLook: "the renderer's own blur"). The overlay can't
  sample the picture it draws over. Smallest hook that would do it: the renderer keeps a quarter-size blurred copy of
  the finished picture when an overlay asks (`IOverlay.WantsBackdrop`) and passes it to `Draw`; the UI shader then
  samples it under panels. That's in modules/Render (the engine lane's), so Frost ships as a tint for now.
- Inter (and JetBrains Mono, which EditorLook names) are under the SIL Open Font License, which isn't on the
  permissive list in CLAUDE.md, so they aren't bundled: Frost uses Inter when it's installed, else the system font.
  Bundling them needs the user's OK.
- The `level-shell` and `both-shells` checks expected the panels to be a solid dark colour; they now check that the
  panel darkens what's under it, which holds for both themes.
- Focus mode is the window's default, but scripts and `--headless` runs keep every panel (`--panels all`): the
  Meadow and Bards `.kcmd` scripts (in games/, not the editor lane's) click panel widgets that focus mode hides. A
  script can say `panels focus`. Flip the default for scripts once they're updated, if wanted.
- The UI font is printable ASCII, so toasts say "Oak - position 2, 0, 2 -> 1, 0, 2" where EditorLook writes "·" and
  "→". Widening the atlas to a few symbols is easy if wanted.
- Blur seam (for the render lane): glass fills carry uv = -(1 + screen position / canvas size) (so -1..-2 across the
  canvas). The UI shader can sample the blurred copy at `-uv - 1` wherever uv < 0 and blend the tint over it; today
  it reads the atlas's white corner there, so nothing changes until then.
- Scripted shell frames with no time now advance a fixed 1/60 s (the headless step), so slides, toasts and the
  camera's framing ease move in headless runs; before, they stood still.
- Gizmo hover fade: handles fade to 18%, not to nothing, when the pointer is away from the selection, so a newcomer
  can see there's something to grab. Set the floor to 0 for a fully empty view (`Gizmo.Fade`'s floor).
- Rotate rings turn about the world axes (Unity's default "Global" handle); scale works on the object's own axes
  (as Unity always does). A Local/Global switch for rotate can come with the inspector work.
- The Kettle.Shell module budget is now 96 KB (was 64): it's editor-only and never ships in a game.
- **Input glyphs**: Kettle-Games/core's InputFamily, InputFamilies, InputGlyphs and InputGlyphsSO (Bards takes them
  from the com.kettle.inputicons package) are replacements in `ports/bards/replacements/InputIcons/`, on Kettle's
  input: the pad's make comes from SDL (`Gamepad.make`) instead of Unity layout names, and a pad's face buttons are
  named for its make ("Cross"). Quest is the family on Android. The glyph table (Resources/InputGlyphs.asset) and its
  sprites don't load yet: data assets and sprites are the converter's next piece, and until then prompts show the
  control's name on a chip, as Bards does for a control with no glyph.
- **Missing pieces that fall back**: `Microphone` has no devices (Bards' voice turns silent, as on a machine without
  one); `AudioSource.outputAudioMixerGroup` is carried, not heard (Kettle has one bus); `TerrainData.terrainLayers` is
  empty for converted terrains, so the world map has no picture until terrain layers and textures come over; a
  `RawImage` showing a render texture draws nothing until the render lane has them.
- Inspector "changed" dots compare against the code's field default (the behaviour's initialiser), not against a
  prefab or the last save. Built-in types the runtime doesn't register (or a game's scripts before they compile) show
  only their saved fields, each marked as set.
- Cards start open for Transform and for components with at most two saved fields; the rest start folded to their
  summary. Fold state is per component, for the session only (not saved per workspace yet).

## Asset IDs: one index or per-file IDs (decided 2026-12-21: keep the index)

From the Godot source study (`docs/research/godot/README.md`). Godot keeps IDs in each file plus `.uid` / `.import`
sidecars, so the question was whether to move off `kettle.assets.json`. The user left the call to the session, which
chose to keep the index:
- The `kettle` merge driver already merges it by entry.
- One file loads far faster than thousands of sidecars, and folders stay clean.

The gap it fixed instead: files moved or renamed outside the editor now keep their IDs, paired by content through a
local fingerprint cache, then by a unique name. Ambiguous cases get new IDs. Check: `files-moved-outside`.

## Quest's OpenXR loader (2026-12-25)

- The loader comes from Maven Central (repo1.maven.org), not Google's Maven (dl.google.com): Khronos publishes the same
  official artifact to both, and this session's network allows only the first. Pinned to 1.1.65 with its SHA-256.
- A Quest build opens in the headset (build.json's window "xr"). When no OpenXR runtime answers, it plays in a flat
  window instead of quitting; `--xr` still quits, as before, so the mock-runtime check sees failures.
- `com.oculus.supportedDevices` lists quest2, questpro, quest3 and quest3s: what the store needs to offer it. The first
  Quest isn't listed (Meta no longer accepts new apps for it).
