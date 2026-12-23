# Engine session notes (milestone 13: Bards moving over)

New notes go here from 19 Dec (see [README.md](README.md)). Earlier ones are still in ../STATUS.md and
../QUESTIONS.md ("Bards port choices").

## Status

- **The reliability sweep (23 Dec, branch `reliability`, checks `reliability-*`).** The user's PC test crashed a lot: the
  cause seen was one exception in the Library's click, which ended the editor because nothing stood round a frame.
  What holds now, and what new code should lean on:
  - **A frame is steps** (`FrameGuard`, in both hosts' window loops): each is caught by itself, logged once with its
    stack, and the next runs. A shell that fails three frames running is made afresh; ten seconds without a picture
    saves, reports and closes. A headless run isn't guarded, so checks still fail loudly.
  - **Game code is contained in Core** (`Runtime.CallbackThrew`, `Call`): scripts, constructors, events, systems, static
    initialisers. Lists that callbacks can change are read afresh after each call (`LiveScene.Destroy`).
  - **The first process watches the editor** (`HotPatchLaunch`): a stack overflow or a native fault gets a report, with
    the log's end, and "Open again". A lost GPU (`GpuDeviceLostException`) saves and opens the project again by itself,
    three times at most.
  - **Logs and reports** are in the Kettle folder beside editor.json: `%APPDATA%\Kettle\logs` (the last 20 windowed
    runs) and `crash-*.txt`, with a small `.dmp` for native faults.
  - **Files** go through `Disk` in the kernel: held files are tried again for a second, then refused by name; what would
    be overwritten or can't be read is kept in `.kettle/kept/`. Numbers reach Jolt through `Sane`.
  - **Trying it:** `KETTLE_FAULT="5@60-90"` makes a window's step 5 (drawing) throw on those frames; `!` after it is a
    lost GPU, `#` ends the process. `Kettle.Checks --part 2/4` runs a quarter of the suite, so parts can run side by side
    (give each its own TEMP; the `bards-*` slow checks share a folder and stay in one).
  - **Nothing static belongs to one game:** two runtimes can be in one process (a thumbnail's, a check's), so a list that
    components join (`XrRig.origins`) is asked for its own runtime's. CI runs the whole suite in one process and caught it.
  - **Unloaded scripts:** a static that keeps a script's type or object keeps the whole assembly, one more at each full
    reload. Caches by type are `ConditionalWeakTable`s registered with `ScriptHandlers.Cache` (emptied when a patch adds
    a field, or copies miss it); a system that is some static's `Current` lets go in `RuntimeDone`. `KETTLE_LEAK_WHO=1`
    makes the check runner name the static that holds them. **Open:** after `bards-play` and `bards-overworld-alone` one
    context is still held, by nothing static (`main` had it before the sweep): next is `KETTLE_LEAK_PAUSE=1` and
    `dotnet-dump`'s `gcroot`.
  - **Not covered:** a script's endless loop still hangs the editor (nothing can stop it from inside); a collider that a
    script moves within its rigidbody's object stays where it was in the body.
- **When the outside world goes wrong (23 Dec, checks `reliability-*` in ReliabilityPipelineChecks.cs):** scripts that
  are locked, half-saved or gone keep the running code (`ScriptCompiler.Read` waits half a second); kept script builds
  and content-cache entries carry a hash (`.sum`), so damaged ones are made again; `Tools` runs child programs without
  a full pipe stopping both, and replaces read-only or locked output folders; the converter leaves one bad file behind
  (`UnityProject.Problems`, `UnityConverter.Attempt`) and names it in convert-report.md; `kettle try` marks a
  conversion under way (`.converting`), so `--reuse` never takes half of one; `launch/build.ps1` starts the last good
  build when a new one fails or a Kettle is open. `ScriptHost.Load(orNone: true)` opens a project whose scripts don't
  compile; the editor's window asks for it.
- **Component IDs in one lookup (20 Dec, net's ask through the Coordinator):** `SceneData.UsesComponentId(id)`
  replaces `Workspace.UsesComponentId`'s walk of every component (CreateObject asked once per ID: about 4 ms a create
  in 21k objects). The scene keeps component ID → object as objects are inserted and removed. `ObjectData.Components`
  is now a `ComponentList` (a Collection that tells its object's scene what comes and goes; `foreach` uses List's
  struct enumerator, so still 0 B; `RemoveAll` kept). A hit is checked against its object, so a stale entry never
  refuses an undo. A component's ID must be set before it joins a scene, as the reader and commands do. 0.9 µs an ask
  against 1.2 ms walking 21k objects (`component-ids`). live-sessions-scale: a frame with messages, 99th percentile
  2.1 ms → 0.12–0.15 ms.

- **The Play Offline load frame, looked at (20 Dec):** 1.6–1.7 s on this 4-core machine, 410 MB allocated on the
  main thread. Of that, Bards' own building is most: ItemInventory.Start 270–290 ms (Bards builds the item wheel's
  instrument models during loading on purpose, as its comment says), HorseRig.OnEnable about 200 ms, six BoarRig.OnEnable
  about 190 ms and CaravanRig.OnEnable about 105 ms. These build procedural bodies, and the horse's first raycast builds the physics world, as
  Unity does at load. The engine's parts: scene build 710–730 ms (read 82, saved fields 122, Awake 93, OnEnable 517,
  with the scripts' time inside), and render's prepare on that frame 300 ms with 197 MB (render's lane). Tried and
  dropped: keeping each Transform's world matrix between asks (compared against its local values and the parent's).
  It was correct over 20k random checks and twice as fast for ten levels in a loop, but in the built game the load was
  only ≈5% faster (within noise) and play frames were unchanged, because ahead-of-time code makes the matrices cheaply.
  A JIT trace overstates it (175 ms of HorseRig.OnEnable).
  Later (21 Dec): the player now reads the build's other scenes on workers once the first one is up
  (`hosts/Player/ScenesAhead.cs`; up to 64 MB of scene file, each parsed once and kept, since a player never edits
  them), with the prefabs they name and, within 32 MB of picture files, their pictures. "scene read" on the Play frame
  went 83 ms → 1.5 ms. Saved fields stay ≈120 ms: data assets (HorseProfile, Atmosphere and the other profiles), 71
  meshes and 89 materials made on first use, not pictures. A JIT trace with `DOTNET_TieredCompilation=0` matches the
  built game far better than the default one. The rest of the frame (≈900 ms) is Bards' own load-time building.
  Then the read-ahead was widened (`runtime/Kettle.Core/Live/AssetsAhead.cs`): every path a scene's fields name, in
  arrays and nested values too, and the paths its data assets name in turn. Data assets are parsed on workers (LoadData
  takes the parsed document), and modules add `Runtime.AssetPreparers` and `PreparedExtensions` for their own files;
  loaders take results with `TakePrepared(path)`. Saved fields: ≈120 → ≈55 ms in the built game.
  Re-measured (21 Dec, fresh build): saved fields read 83–200 ms run to run with the same 15 MB allocated, so the
  ≈55 ms was a quiet run, not a lasting number. This VM's load (workers decoding, the terrain build, GC) moves it.
  Under it: data assets ≈25 ms, meshes 10–35 ms (waiting for their workers), and reflection setting fields.
  Two zones now show a picture the read-ahead missed: `picture decoded` (on the frame) and `picture waited for`.
  Fixed on the way:
  - The read-ahead walk made a closure on every value it visited: 75 ms and 11.8 MB a scene, on the Play frame and
    on the workers. The workers' lambdas are now made only when a task starts, and "loaded as any type" is a set
    lookup, not a scan of the asset cache. The walk now takes about 6 ms.
  - `Runtime.Load` reads ahead itself, so the editor's open and Play, and a player's first scene, decode pictures on
    workers too. The editor's first open of the Overworld: saved fields 460–590 → 240 ms, and 255 → 99 MB on the
    main thread.
  The built game's Play frame: 155 → 144 MB on the main thread, and 1.33–1.51 → 1.22–1.29 s.

- **Terrain's meshes on the Play frame (20 Dec):** render saw the Terrain's first `Draw` take 216 ms and 151 MB, about
  120 ms and 130 MB of it the Terrain building its flat and steep meshes. The build now starts on a worker in
  `Terrain.Awake` and runs in four parallel passes (flat flags per triangle, which samples each mesh uses, vertices,
  indices), with each sample's normal worked out once and the lists sized exactly before filling. Anything that
  needs the meshes (`Draw`, a new `terrainData`, `OnDestroy`) waits for it first, in zone `terrain mesh wait`.
  The meshes are the same as before (739,616 flat and 485,156 steep vertices; the same checksum). Measured alone:
  about 115 ms and 134 MB before, 24–52 ms and 94 MB after. In the built player's Play frame (two runs,
  `--stats play@30-31`), `terrain mesh build` takes 106–113 ms on a worker while the scene finishes, and
  `terrain mesh wait` never shows, so `Draw` no longer waits. The frame's `render` went from 452 ms to about
  298 ms, and its main-thread bytes from 410 MB to 266 MB. What's left in `render other drawers (terrain)`
  (84–108 ms, 16.8 MB) is render uploading the meshes and the 2048² ground picture (render's lane, told).
  `terrain-data` now warms up its sampling loop before measuring it: it flaked about 1 run in 6 on JIT tier-up.

- **Bards by pad (20 Dec), `bards-pad`:**
  - The platform's `Gamepad.Hold/Tilt` hold a scripted pad, which reads as a connected one (make: Steam, so Bards
    shows Steam Deck art). The player's `--pad`, `--selected` (the UI's selection) and `--where` (the player's body)
    drive and read it.
  - Fixed: `InputSystem.onEvent` came for the mouse every frame (a resting pointer's position isn't 0), so Bards'
    InputMode never stayed on the pad and every prompt read as the keyboard's. Now a device has an event when a value
    changed, or for motion and scrolling when nonzero, as Unity's state events come. `EnumerateChangedControls` gives
    only changed controls.
  - The glyph table came over only with Kettle-Games/core's packages: `bards-convert` takes `../core` beside Bards.
  - Bards' caravan screen and settings keep their own pad focus (not the EventSystem's), so `--selected` reads
    "nothing" there. The check proves the caravan by the lute being heard: without it equipped, the trigger raises
    nothing (checked: peak 0).

- **Destroyed textures (21 Dec):** `Object.Destroy(texture2D)` now does something: the texture reads false (as
  Unity's), the game UI draws it as nothing, and the overlay frees its GPU copy at the next upload (it looks only when
  `Texture2D.DestroyedCount` moves, so nothing a frame otherwise). Before, copies stayed until the overlay was
  disposed. The renderer's own slot (`Texture2D.gpu`) is the render lane's to free on `destroyed`. Check: gameui-glass.
- **A spawned object for the inspector (21 Dec, kernel side, R10Spawned):** `LiveBridge.LiveObject(id)` gives a
  running object of the active scene as an `ObjectData` (name, parent, children, components with ids, every
  authorable field's value now; live-only fields left out), or null when nothing runs or it's gone. Call it every
  frame: the record is kept and reused (0 B a call), and read again only when the id, the scene or `NowEdits` change,
  or the game moved on and `LiveObjectEvery` (0.25 s) passed; `LiveObjectVersion` says when. Underneath,
  `LiveScene.ReadObject(id, into)` refills a caller's record (lists over 256 items keep their first read). Edits to it
  are `now #id.Type.field value` (`EditVerb` says so); `set` is refused. For the subtitle ("at 01:52 by Bard"):
  `LiveObjectSpawnedAt` (play seconds, -1 if not spawned) and `LiveObjectSpawnedBy` (the script whose code made it,
  null if unknown), from `Entity.spawnedAt`/`spawnedBy`: the runtime notes the script running each phase and coroutine
  step. Check: spawned-inspect.
- **Open scenes and moving between them (21 Dec, kernel side, for the hierarchy's one list of all open scenes):**
  the kernel keeps the set: `Workspace.OpenScenes` (in opening order), `OpenVersion` (moves on every change) and
  `Kernel.ActiveScene` (where plain commands edit). `open "path"` opens and makes active; `open "path" additive` opens
  beside; `close "path"` (never the active one; a changed project is saved first, as there's no Save step); `scenes`
  lists them, the active one marked. Open/close are Context entries in the feed, not undoable, and per person in a
  session. `move <obj> to scene "path" [under <obj>] [at i]` moves an object and its children with every ID kept: one
  Group (delete there, create here), one undo step, both files changed; `#id` is found in any open scene. In a session
  it's an edit like any other (every copy opens the scene it names; viewers can't). References from the scene it left
  break, as Unity's cross-scene ones do. Checks: open-scenes, session-open-scenes.
- **Save play mode edits, per object (21 Dec, kernel side; it replaces the single Live edit):** while running,
  each scene object has its own setting for the run (`LiveBridge.SavesEdits(id)`, `EditVerb(id)` gives `set` or `now`,
  `SetSavesEdits(id, on, who)`, or `save edits <obj> on|off`). Every object starts each run from
  `SaveEditsByDefault` (the preference, off unless the host sets it), taken at Play. Stopped, everything is `set`.
  Objects the scene doesn't have (spawned by the game, or made for the run) are always `now` and can't be switched on;
  `keep #id` now refuses what the game spawned (what you made for now can still be kept). Stop's offer comes from
  `LiveBridge.UnkeptLines()`: structure lines, then fields by `#id`, then data assets' fields. In a session the
  settings are the session's: Play carries the presser's preference, each switch goes through the server, late
  joiners get them, Stop clears them. Checks: save-edits, session-save-edits. The kernel's `set` still always reaches
  the scene: the shells pick the verb per object.
- **The run pill's Pause and Step (20 Dec, design round 8, kernel side):**
  - Pause pressed while stopped holds the next run: Play takes the run's first frame (Awake, Start, one Update, one
    frame of game time) and holds there, paused. Meanwhile the stopped scene keeps going. `LiveBridge.StartsPaused`
    says so; Resume while stopped lets go.
  - Step (`step [n]`, F3) is exactly n frames, pausing first if the game runs, so it holds after them. Stopped, it is
    a stopped frame, as before.
  - Choice: Stop lets go of the pause (Unity keeps its Pause button down across runs). Simpler to read on the pill;
    easy to change in `Runtime.Stop` if the editor wants Unity's way.
  - Sessions: Pause, Resume and Step go through `SessionClient.Pause/Resume/Step` and every member's game follows
    (before, a session's pause only changed the session's state). Stopped, the session's Pause is Pause before Play;
    Step is refused while stopped. A late joiner's game opens paused if the session is, at its own frame.
  - Checks: `pause-before-play` (kernel) and `session-play-stop` (four members).

- **Long play (20 Dec), `bards-soak`:** the built player runs 10 rounds of a 100 s loop (walk, sprint, jump, the
  caravan and lute, a note-wheel tune, a song from the Songs tab, ride the horse, map and journal), 16 game minutes,
  and reads memory and counts every 1800 frames (`--soak N`: a full GC, then the live heap, working set, GC committed,
  bytes allocated, and `Runtime.Census`, where each system adds its own counts). Over the last third the live heap
  must not climb more than 100 KB a minute and no count may keep climbing. Last run: heap −41 KB a minute,
  1.6 MB allocated a minute, working set 462 → 465 MB, 4596 objects, 3 voices playing. 20 minutes the same way: the
  heap flat at 325.4–325.5 MB; the working set follows GC committed memory (about +0.85 MB a minute, GC keeping
  pages, not a leak).
  - No renderer in the check: with one the managed heap climbs about 1 MB every 30 s, trims 17 MB once and levels
    at about 315 MB (a render cache that trims itself; told render).
  - Found: a headless player kept every mixed sample for `--wav` (23 MB a minute). Now only with `--wav`.
  - Found, render's lane (sent): opening the caravan screen at 1280×720 adds 4.8 GB of native memory that is never
    freed (1317 → 6142 MB; 1284 → 1331 MB without it). Its slot pictures draw `Camera.Render` into 192² targets, but
    the cost follows the screen size (+0.2 GB at 640×360), so something screen-sized is made per camera target.

- **The Play frame's main-thread bytes (20 Dec):** 266 MB → 242 MB in the built player (`--stats play@30-31`, two
  runs). The parts and what was cut:
  - `scene read` 41 → 29 MB. The Overworld file is 3.7 MB, 2.6 MB of it one field (ScatterField.instances, 17,736
    trees and rocks of `{kind, position, rotation, scale}`). The JSON reader made a string for every number to keep
    its text. Now a number keeps its text only when that isn't the shortest form that reads back the same ("0.50",
    "1e3"), and those are still shared by text. Objects in a list with the same member names share one names array.
    Bards' scenes and the player prefab write back byte for byte.
  - `scene saved fields` 42 → 31 MB. Converting the instances list was 15.4 MB ahead of time (8 MB under the JIT):
    each element built its name string (`instances[123]`), asked `IsAsset` (a closure each time) and `IsSerializable`
    (an attribute test that allocates ahead of time). Now names are made only for a message, `IsAsset` is a loop, and
    `IsSerializable` is asked once per type (dropped with the type's assembly on hot reload). 5.4 MB in a bench.
    The rest is loading assets the fields name: about 20 MB is the scatter kinds' 35 LOD meshes and materials
    (render's `MeshAsset`/`MaterialFile`).
  - `Terrain.Awake` 10.6 → 8.5 MB: the raw heightmap is read in 16 KB pieces on the stack instead of as one 2 MB array.
  - Left as Bards' own: ScatterField.Awake (31 MB, builds its chunk batches), the rigs' OnEnable, ItemInventory.Start.
    Render's 53 MB on that frame (gather 32, callbacks 21) is render's lane.

- **First frames after Play (20 Dec, measured for render's note):** built Bards, lavapipe, `--stats` frame by frame
  from 30 to 44. Frame 30 (the load) takes 1.6 s; frame 31, the first shown, 26 ms. Then every third frame waits
  1.8–1.9 s in `render present`, and the others take 14 ms. Frames 200–230 average 655 ms. So the 1.9 s is lavapipe drawing the
  Overworld (≈0.65 s a frame), which the headless loop (`SDL_WaitForGPUIdle` every 3 frames) shows all at once. It isn't
  a shader warm-up. A hidden frame before the first shown one (culling off, read back) moved the waits to frames 33,
  36… and made the load 2.9 s, so it was dropped. On real GPUs this needs no host change; how fast a frame of the
  Overworld really is on D3D12 can only be measured on the PC.

- **Terrain brushes, for the editor lane's brush UI** (20 Dec, the Coordinator's task: world authoring):
  - Kernel: `k.Terrain` (a `TerrainBrush`). `Find("Terrain")` takes an object path or #id with a Terrain component,
    or a `*.terrain.json` file, and gives a `Target(Path, Corner, Name)`.
    - `Begin(target, new TerrainStroke { Tool, Radius, Strength, Hardness, Target, Paint, Color, Kind, Density },
      who, into: "Layer", forNowOnly: false)`, then `Dab(worldX, worldZ, pressure)` per frame (0 B; the stroke
      shows at once), then `End(label)`, which returns the History entry. `Cancel()` throws the stroke away.
    - Tools: Raise, Lower, Smooth, Flatten (a NaN Target takes the height under the first dab), Set (Target is the
      height), Paint (`Paint` = a paint layer's name, or `Color` = "#rrggbb"; the first layer's name, Bards' "Ground", paints back to
      the original picture), Scatter (`Kind` = a ScatterField kind's name, `Density` = props per 100 m²), Erase
      (`Kind` optional), Detail (`Kind` = a detail map's name, Target 0..1, 0 mows), and the T1–T6 ones
      (Terrace, Roughen, Sharpen, Relax, Grab, Clone, Erode).
    - Falloff in the UI is `1 - Hardness`.
    - Live edit off while running: `forNowOnly: true`, or `now terrain …`. It shows on the running copy only and
      goes at Stop/Play. Stopped or running with Live edit on, the stroke is saved.
  - One stroke is one History entry and one line in the file's layer (`file-terrain-stroke`). A paint layer or a
    detail map is one `file-terrain-entry`. Both are file commands, so sessions share them as they do any file
    edit; undo and redo take the line out and put it back.
  - Text commands (the console and scripts):
    - `terrain raise Terrain at (x, z) [(x, z)…] radius 8 strength 1 falloff 0.5`, or
      `along (x, z) (x, z) every 2` for a path.
    - Options: `pressure`, `height` (flatten, set), `layer "Dirt"` or `color #8c6a48` (paint), `kind "oak"` and
      `density 4` (scatter, erase), `map "Grass"` and `density 0..1` (detail), `in "Edit layer"`.
    - For a dragged stroke: `terrain begin <tool> Terrain …`, then `terrain dab (x, z) [pressure]`, then
      `terrain end` (or `terrain cancel`).
    - `terrain paint-layer Terrain "Dirt" color #rrggbb | picture "path" [tile m]`;
      `terrain detail-map Terrain "Grass" "Assets/…/Grass.png" [channel r|g|b|a]`; `terrain strokes Terrain`.
  - Runtime: `ITerrainEditing` (Kettle.Core.Live), implemented by the Terrain module's system. The kernel calls
    it; a UI shouldn't need to.
  - Scatter and erase change the props dab by dab. Erase takes props out of the field's list, because Bards draws a
    scale of 0 at full size. Running, a field that builds its colliders at Awake (Bards' `BuildColliders()` under
    `colliderRoot`) builds them again at the stroke's end.
  - A ground picture that tiles is laid out over the whole terrain once, the first time it is painted
    (`TerrainData.PaintedGround`, at the tile's own detail, up to 2048² or 16 MB). The terrain then draws that.
  - Not yet:
    - Grass re-reads its map at the stroke's end (Bards' GrassField rebuilds on OnValidate).
    - A scatter dab allocates: the game's field list grows, and Bards' Rebuild makes its chunks again at the next
      draw. Sculpt and paint dabs stay at 0 B.
    - For render: a paint dab re-uploads the whole picture today. `Texture2D.ChangedRows(since, out y0, out y1)` gives
      the rows to send. A sculpt dab streams the whole vertex buffer.
  - Checks: `terrain-brush` (fast, Meadow with a 64 m terrain) and `bards-terrain-brush` (slow, the Overworld).

- **Glass globals, Resources shaders, terrain layers** (20 Dec, the Coordinator's queue):
  - resources.json names each Resources .shader by the name it declares, as "shader:Bards/Inspiration Glow" (17 in
    Bards). Resources.Load<Shader> needs a loader in the Render module (Shader.Find on the rest): asked of render.
  - GlassBackdropFeature is a replacement now, not dropped: before each drawn frame, while glass holds a claim, it
    calls GlassBackdrop.ApplyGlobals (Bards' look for the glass shaders) and sets _BardsGlassReady. It unsubscribes
    when a hot reload unloads it. bards-play checks the globals with the note wheel up.
  - A converted terrain's layers come over as the terrain file's `"paint"` list (picture path, tileSize,
    tileOffset); `terrainData.terrainLayers` loads the pictures when first asked for. Bards: Ground.png at 2400 m,
    which its world map also shows. The binary asset reader now reads a file's externals table, so a PPtr into
    another asset carries its GUID (the terrain data's layer did not resolve before).

- **Profiling the built game** (20 Dec):
  - `Profiler.StartStats()` times every zone in the process with the bytes the main thread allocated in it, with no
    Tracy viewer and nothing allocated a frame (`profiler-stats`). The player's `--stats "label@a-b"` logs the table
    for frames a to b; `--player Type` finds the local player offline, for `--place`. Systems' frame start, fixed
    step and frame end are zones, and so is each script type's phase ("script T.Update", kept apart from a
    ProfilerMarker the script names "T.Update" itself).
  - A scene no longer calls the FixedUpdate, Update or LateUpdate a script type doesn't override (read once per type
    by reflection; the component types keep their non-public methods' metadata for it, 29 KB in the built Bards).
    The Overworld spent about 0.6 ms a frame (as timed) calling those on 3,561 Transforms and 2,639 colliders.
  - `Transform.Find` walks a path without splitting it: CharacterRig found its body's parts every frame, at 192 B.
  - Over budget, with the render lane: ScriptMesh copies the array on `vertices =` and makes a new one in
    `RecalculateNormals` (hat 17 KB, horse hair 19–31 KB a frame), and render prepare allocates 2–74 KB a frame
    (74 KB in the town). Left in Bards' own scripts, under 100 B a frame: PlayerController.FixedUpdate 32,
    Atmosphere.Update 48, CompassBar.LateUpdate 48.
  - Re-measured on next at 4d8e49e (20 Dec, after render's mesh fix): the built player in the castle town (`--player
    PlayerController --place "High Keep+0,2,-30@60" --look "30,64,-50>0,50,0"`, windows of 30–45 frames from 130 to
    235) allocates 174–192 B a frame on the main thread, and the hat and horse hair allocate nothing. Render prepare's
    74 KB doesn't come back. Without `--player` the player isn't found offline ("place: no local player"), so it
    stays at spawn.
  - BardHat.Rebuild and BardOutfit.Wear don't run every frame. Each runs once a window: the hat at spawn (OnEnable),
    then the outfit when its background bake finishes, which puts the hat on again (`SetOutfit` queues a rebuild).
    That is Bards' own design and matches Unity. A table's "B/frame" is the window's total over its frames, so one
    500 KB rebuild in 60 frames reads as 9 KB a frame; "calls/frame" shows 0.0.
  - OnValidate: Kettle used to call it before Awake in the player too, which Unity never does. Fixed with the stopped
    state (20 Dec, see "Play and Stop" in STATUS): only the editor calls it now, as things load and on each edit.

- **Masonry, GPU loss, audio-order** (20 Dec):
  - The converter names a model's materials (`m_Materials`) when one is "Bards/Flat Lit" or "Bards/Foliage": 169 of the
    Overworld's 173 models, so the ruins and castle get masonry and the ivy draws as foliage. Picture:
    docs/status/m13-bards-built-ruins.png.
  - A transfer buffer that won't map (a lost device) throws "GPU device removed" (GpuDevice.Map), so it isn't read
    through a null pointer. The Windows CI job turns on the D3D12 debug layer (KETTLE_GPU_DEBUG) where the runner
    has Graphics Tools.
  - Mac audio-order (5–6.5 KB in 200 frames, 2 of 7 runs): no cause found yet. It doesn't happen on Linux: not with
    the suite's order, not with GC storms in the window (400 collections, gen2 included, segments GC too), and not
    with tiering or OSR forced. No input hooks are left from earlier checks. The check now says where the bytes
    went: the frames, and the split between start of frame, scripts, audio and after, with the collection count.

- **Bards' core loop plays through its own input** (`bards-play`, 20 Dec). After the walk and the climb:
  - E at the caravan's back door opens the caravan screen; a click on Lute equips it, BACK closes it;
  - holding the left button raises the lute and the note wheel on the Instrument Overlay camera; the mouse swept
    round crosses 35 wedges, and the notes sound (RMS 0.023, silent before; a WAV is kept beside the check);
  - 3 with the wheel up picks Drunken Sailor, the mouse starts a loop, and it plays on once the button is let go;
  - the day cycle from an hour before sunset at an hour a second: night falls, the sun goes from orange to the
    moon's blue, the ambient from dusk violet to night blue;
  - the Stop wedge stops the song (no E target while a loop plays, as in Bards), then the horse and caravan;
  - off the horse, W with the mouse steering the camera walks the bard through High Keep's gate into the castle
    town; Tab listens to The Old Bell's muse, who sings.
  - With a GPU it keeps pictures: docs/status/m13-bards-play-notes.png, -dusk.png and -town.png.
  - Platform: `Mouse.Hold`, `Mouse.Move` and `Mouse.ReleaseHeld` for scripted runs, like the keyboard's.
- **Instruments were missing from the caravan screen.** A data asset's GameObject field (InstrumentDefinition's
  `worldModel`) loaded as nothing, and the prefabs those fields name were never written. Now the runtime builds a
  prefab named by a data asset as a template, and the converter writes prefabs and data assets until neither asks
  for more. The screen now lists 9 instruments. Checked in `unity-assets`.

### What a player would still see or hear (ranked, 20 Dec, second pass)

The first pass's items (the performance wheels, the muses' glow, silent missing shaders, the caravan's Instruments
tab) are fixed or with render. The second pass looked at four areas in the built player (map and journal by their
keys, every menu tab, a host and a joiner side by side) and measured bards-play's recorded notes:

1. **Sound and music mix: nothing found.** The synth's source is 2D at volume 1 with no mixer group, as Bards sets
   it, so its level is MeltySynth's own (peaks at −21 dBFS in bards-notes.wav). No clicks at block edges (the
   largest second difference is a normal attack). Panning of 3D sources matches Unity's manual where it says
   anything: at Spatial Blend 1 "all channels [are] down-mixed to mono and attenuated according to distance and
   direction", and a Spread of 0 puts every channel at one place, as Kettle does. The manual doesn't give the pan
   law: Kettle keeps a centred source at full level; if Unity's is 3 dB lower there, 3D sources (muses,
   songbirds) are that much louder here. Left as it is until someone can compare by ear in Unity (safer than a
   guessed change).
2. **UI text: nothing found** (then). TextMeshPro text draws as MSDF (sharp at every size) and logs no `not yet:`
   line. Since 21 Dec it is also in Bards' own font, with TMP's bold and italic (below).
3. **Map screen: as Bards draws it**: the tabs, the parchment, roads, river, places, the player's marker, the hints.
4. **Journal: as Bards draws it.** The zone banner ("Swell / G major, 4/4") shows faintly through the menu's dark
   backdrop for its last seconds: Bards' own order (the banner's canvas sorts at 50, under the menu), the same in
   Unity.
5. **World Space canvases now draw** (gameui-world-canvas): the only one in Bards is the old remote-player face on
   the Face layer, which Bards' main camera leaves out, so it stays hidden, as in Unity. Before, Kettle skipped
   World Space canvases altogether and would have drawn none a camera does see.

Not problems, checked against Bards: the Overworld is silent until someone plays (it has no ambient sources);
"Username arrived in Swell" is Bards' offline name; the town is dark at night (no NightLights are placed in the
Overworld); `DayNightCycle.SetSpeed` straight after `SetHour` keeps the old hour (Bards reads the hour back on its
next frame; the check steps a frame between).

### Against Unity's own pictures (21 Dec, render's comparison)

Render compared Kettle with shots from Unity (docs/status/render/unity-vs-kettle-*.png). Side by side now:
docs/status/unity-vs-kettle-ui.png.

- **Fixed in GameUI:**
  - A RectTransform's z turn now turns its images and its children's places. Bards' list bullets are 45° squares
    (diamonds in Unity, squares here before). This also fixes CaptureDots' lines and the compass's turned marker.
  - TMP Italic draws as TMP does, a shear of the font's italicStyle (35: 0.35 of the height above the baseline).
  - Text is in Bards' own font. TMP Settings' default font (Liberation Sans, OFL, its licence beside it) comes over
    with the settings TMP synthesises bold with. Bold is the regular face thickened (boldStyle: 0.03 em each side,
    matched by eye to Unity's journal title) and spaced (boldSpacing, 7 hundredths of an em a letter), as TMP draws
    it, not a bold font. Before, Kettle drew the system's sans (DejaVu on Linux, wider), so "Q" and "M" key chips
    measured wider than Bards' disc limit and became plates. Now they're discs, as in Unity. Small dark regular text
    (the journal's "First noted…" chip) still looks a little lighter than Unity's distance-field text.
  - Mouse key captions read "Delta" and "Scroll", not the control names.
- **Not bugs, the harness:**
  - The HUD camera close to the caravan with the player out of view comes from render's `--stand Caravan:-z:1.6`:
    1.6 m behind the caravan's middle is inside it. Bards' camera then eases toward it for about 10 s. With no
    stand, the player is framed as in Unity.
  - "Swell / G major, 4/4" shows for 3.5 s and fades over 0.8 s after a zone change. Render's shot came later.
  - "Night falls." is raised only on a day-to-night change. Unity's run started in the morning (its journal says
    so) and Kettle's at 23:00.
  - The zone title and the "Open caravan" prompt under an open menu: Bards' own order. Their canvases sort at 50
    and 5, the map and journal at 90 with a 0.82 backdrop, and nothing hides them. Unity's journal shot shows the
    same title under the backdrop (docs/status/unity-vs-kettle-ui-title.png). The backdrop's dimming matches when
    the light does (render's golden panes: 42/30/10 Unity, 45/32/9 Kettle); Kettle's own shots were at midday.
- **Left:** the map disc's thin light rim. Bards clips the map's content with its own UI shader ("Bards/UI Map
  Circle", a global circle). Kettle's UI doesn't run custom UI shaders, so the round Mask clips instead. That Mask is
  made a few units bigger than the circle (for Unity's hard stencil), and the unshaded band past the edge shade shows
  as a light line about 2 px wide. Fixing it needs GameUI to take a clip from a UI material (see Questions).

- **Stale saved values are left out.** A value an older version of a script saved, which the script no longer
  declares, is left out by the converter (Unity ignores it too) and listed in the report under "saved value":
  CrowGuard's 12 timings (now in CrowGuardProfile), DayNightCycle.debugKeys, ScreenBorderUI.edges,
  TwoBoneIK.previewInEditMode and some old tuning fields. A value saved under a `[FormerlySerializedAs]` name comes
  over under the field's name. Kept as it is when the script's base classes can't all be seen. bards-play: 0 problems.
- **Data assets and pictures come over** (`unity-assets`). A field that names a ScriptableObject `.asset`, a
  picture or a sprite now loads it. So do `Resources.Load` and Bards' design assets: UI Style, UI Text, HUD Layout,
  World Settings, Songbirds, Performance and so on. In the converted project:
  - a data asset is a Kettle asset document at its Unity path (`{"kettle": "asset", "type", "fields"}`);
  - a picture is copied to its own path (other formats become PNG), with `<picture>.sprite.json` holding its
    sprite's pixels per unit, pivot and border;
  - `resources.json` names what Resources folders hold.

  The runtime loads each asset once (`Runtime.Asset`, `ReadFile` set by the host), with the fields of the
  `[Serializable]` classes nested in it. A behaviour's fields can now be such classes, pictures, sprites and data
  assets. Unity's 0/1 flags and numbered enums read as bool and enum. Images and RawImages bring their sprite or
  texture over. Packages that Bards takes from git are found in Unity's package cache, or in the folders
  `KETTLE_UNITY_PACKAGES` names (`/home/user/core` gives the input glyphs' Kenney sprites). For Bards: 140 data assets,
  10 pictures named in fields, and 18 Resources entries; with the core packages, 242 pictures.

- Smaller Bards names: Unity's `m[i]` on a Matrix4x4 (a new rewrite kind, `indexer`, to `m.Element(i)`), `Debug.Log` in
  a class with its own `Log` method (written `Kettle.Log`), and `SystemInfo` (the GPU API from the player). Bards:
  356 of 405 scripts clean, 283 errors left.

- **Bards' display settings on Kettle** (replacement `games/Bards/replacements/Menu/DisplaySettings.cs`, a clean
  rewrite). The Settings tab's window mode, resolution, vertical sync, frame cap and field of view work as before.
  Render scale and anti-aliasing now go to `QualitySettings.renderScale` and `.antiAliasing`, which the player hands
  to the renderer. A quality level sets both; what the game sets after is kept until the level changes. The player
  now sets the quality level before the game starts, so the game sees it. Window mode and size are saved in
  PlayerPrefs (Unity kept them itself). The editor-only restore on quitting is gone: no play mode. Bards: 357 of 405
  scripts clean, 278 errors left.
- Fixed strings have `CopyFromTruncated` (Bards' journal, songs and trail sync use it), and
  `using UnityEngine.Rendering.Universal` becomes `Kettle.Render`. Bards: 358 of 405 scripts clean, 270 errors left.

- **Frosted glass in the game UI** (`gameui-glass`, picture `docs/status/m13-glass.png`). A graphic with
  `Graphic.frost` set is drawn as a glass pane. It shows the renderer's blurred picture of the scene, under
  `Canvas.frostUnderlay` (a screen's dark backdrop), tinted by the graphic's colour. The overlay asks the renderer for
  the backdrop only while glass is on the canvas. Bards' GlassPanel is a clean-rewrite replacement that sets it from
  UiStyle.frost; GlassBackdropFeature (URP's blur) is dropped by the port plan.
- A RawImage shows a camera's RenderTexture. The game UI keeps its own GPU copies of textures and leaves
  `Texture2D.gpu` to the renderer, as the render lane asked.
- DontDestroyOnLoad: kept objects move (as whole trees, at the next point between phases) into a scene called
  "DontDestroyOnLoad" that Single loads leave alone; it isn't counted by sceneCount or GetSceneAt and isn't the active
  scene. `SceneManager.MoveGameObjectToScene` moves a root to another loaded scene. Objects made before any scene
  loads land there too. Only the active scene is drawn, so a kept renderer isn't shown (none of Bards' kept objects
  draws).
- Rewrite rules: a new `generic` kind (a type argument, `$T` in the template). `GetComponent<NetworkManager>()` in a
  behaviour becomes `NetworkManager.Singleton`; `networkManager.GetComponent<T>()` finds the scene's one T.
- Bards' SessionController is a clean-rewrite replacement on Kettle.Net: no Unity Services or Relay; a room code is
  the host's LAN address and port (RoomCode). Joining counts as connected once the host's room arrives.
- A converted project names its rewritten scripts (`"scripts": "scripts"`), so a build compiles them in. Before
  this, a built Bards ran its scenes with none of its scripts.
- Ahead of time, a built player kept a registered behaviour's own saved private fields but not its base classes', so
  TMP text and Selectable's interactable read as missing. GameUI now keeps them (DynamicDependency), and the
  trim-kept-fields check lists any Kettle base class that would need the same.
- A built player keeps the game's list and array types for ahead-of-time code: the build reads the scripts' fields
  with Roslyn and compiles a generated `KettleAotKeep` file in with them (pipeline `AotKeep`; Linux, iOS and Android
  players). Without it, a built Bards crashed loading its first data asset (`List<Song>` had no constructor). Lists
  of a private nested type can't be named from outside, so they aren't kept (Bards has 60); the build log counts them.
- The converter's script check now compiles with the player's implicit usings (one list, `Project.ScriptUsings`), so
  it counts what the player build sees. A bare `Object` (UnityEngine's) is ambiguous there with System's; a rule
  makes it `Kettle.Object`.
- Saved fields are read as their scripts declare them (the converter indexes every script's field declarations,
  syntax only): Unity's hex-packed primitive arrays (`wheelNotes: 2400…`, and "" for an empty one) become lists,
  nested [Serializable] objects included. LayerMasks saved with a serializedVersion become numbers. A Quaternion field
  takes Unity's four numbers as well as Kettle's Euler degrees. Netcode's inspector-only field isn't brought over.
- A built game's pictures are KTX2; Core now reads one kept as RGBA8 (the `built-pictures` check). A compressed one
  (BC7 or ASTC) has no CPU pixels: the render lane's cooker needs to keep script-loaded pictures RGBA8 (asked).
- `AddComponent` honours `[RequireComponent]` as Unity's does: what a behaviour needs is added first. GameUI's
  graphics, canvases, masks, layouts and scroll views require a RectTransform, so `new GameObject` then
  `AddComponent<Image>()` has a RectTransform at once. Bards' GameMenu threw in Awake without it.
- A script that throws logs its innermost stack frames under the problem (the problem's text stays one line).
- `bards-play` (slow): bards-convert's output played with its own scripts, as the player runs it; the menu, 120 frames.
  Its problems go to play-problems.txt in that folder. Now: 0 scripts throw; what's left is fields with nowhere to
  go (Netcode's NetworkTransform settings, editor-only ones, Material fields).
  It then presses Play Offline: the session controller loads the Overworld (3606 objects), 120 more frames, 0 scripts
  throw. The Overworld's only problems left: Graphics.Blit (render lane), DayNightCycle's editor-only debugKeys, and
  no microphone (headless).
- TextMesh Pro's world text keeps its MeshRenderer (the converter writes it; TextMeshPro requires one), so scripts that
  hide a nameplate through `GetComponent<Renderer>()` find it.
- Fields a script declares as `string` keep their scalars as text (ComposerTuning's count-in words `1, 2, Ready, Go`).
- The converter copies Assets/StreamingAssets (Bards' 25 sound fonts and 27 MIDI files, 142 MB) into the project's
  StreamingAssets, skipping unchanged files; builds ship that folder uncooked.
- A .mat a script's field names (43 in Bards: RadialMenu's segments, the generated foliage) is written at its own path
  as the render lane's Kettle material document: shader name (from the .shader file, or "Shader Graphs/…"), queue,
  keywords, colours, floats, textures with their tiling.
- The built (ahead-of-time) Bards plays into the Overworld: `./Bards --frames 150 --click "Play Offline@30" --shot x.png`
  (the player's new `--click "Label"[@frame]` presses the button whose text reads Label). The player, the horse, the
  castle and the compass draw; 147 problems, none a script throwing (docs/status/m13-bards-built-overworld.png).
  The white blades over the meadow are GrassField's `Graphics.RenderMeshInstanced` with Bards' own "Bards/Grass"
  shader, which Kettle draws as plain lit white (render lane, asked).
- bards-play then holds W for two seconds (`Kettle.Platform.Keyboard.Hold`, read as the keyboard by both input
  layers): the bard walks 6.6 m over the terrain at its 3.5 m/s pace. Two physics fixes got it there:
  - Unity's compound bodies: a Rigidbody takes the colliders of the objects under it (down to any with a body of
    their own), placed where they sit; `attachedRigidbody` finds it. Bards' player keeps its body on "Player View"
    and its box on a child.
  - The converter keeps a Rigidbody's damping (Unity 6's names and the old ones), frozen axes (the player's frozen
    turning), interpolation and continuous sweep.
- The built game walks too: `./Bards --deterministic --frames 300 --click "Play Offline@30" --hold "w@150-270"`
  (the player's new `--hold "key@from-to"`) takes the bard 7 m, the camera follows and the game's arrival notice
  shows (docs/status/m13-bards-built-walk.png). Without --deterministic a headless run ticks by the wall clock, so
  fast frames add up to little game time.
- LODGroup conversion: skipped. Bards' scenes and prefabs have none; only its editor script OpenWorldProps reads
  them, and the port drops that. Add it when a project needs it.
- The profiler check runs last. Tracy's client opens port 8086 without close-on-exec, so an MSBuild node started
  by a later check kept the port and failed the next run. loop-allocations warms up for 300 frames, not 30.
- STATUS.md 8c: hard LFS locks, file commands and checkpoint/back/revert in a session are marked done (net lane).
- Prefab instance roots name their prefab, `"prefab": "<path>"` at the top level, so the editor's picking selects an
  instance as one unit. The kernel's `place` writes it (check place-prefab-key), and so does the converter for each
  expanded Unity prefab instance, nested ones included (unity-convert asserts it; 39 roots in Bards' scenes).
- Platform: `GpuFrame.UploadRows` cycles the texture only on a whole upload. A partial upload to a texture the GPU
  was still using lost every other row, as GameUI's glyph atlas could (random missing letters). New check:
  gpu-partial-uploads, two partial uploads in consecutive frames, read back. It fails without the fix.
- Player on Android, iOS and Quest: window requests (mode, size, vsync, cursor, mouse capture) only change what the
  game sees, not SDL's window (`PlatformInfo.IsMobile`). Asking SDL could make Android recreate or finish the
  activity, which was the "it drew a picture" failure. Not run here: it needs the Android CI run.
- A saved value for a field that a game script doesn't have at all (Bards' CrowGuard fields that moved to
  CrowGuardProfile, and fields the port dropped) is now one line per script, not one per object. Unity ignores these
  values too. Engine types and fields that exist but can't be set keep the old "no public field" warning.
  bards-play: 119 → 15 problems, all of that kind. 0 saved fields have nowhere to go, now that the net lane has the
  NetworkTransform fields.
- Climbing, by recorded input in bards-play. The bard stands before the nearest wall that faces the camera (a
  3.6 m Ruin Wall) and holds Shift (Dash, which is also Climb) and W for 3 s. Bards' ClimbController grabs on and
  climbs 2.7 m. That's its sphere-sweep climbing on Kettle's physics queries, unchanged.
- Riding and the caravan, by recorded input in bards-play. The bard stands at the nearest caravan's coupler and
  presses E (hitching starts), then at the horse's hitch and presses E (the caravan snaps behind it). Then E beside
  the horse mounts it, and W for 3 s walks it 4.7 m. The caravan trails 4.45 m and keeps its 4.7 m reach behind the
  hitch. All of it is Bards' own Horse, HorseController, HorseRider, Caravan and CaravanHitcher code, unchanged.
  One physics fix: a collider switched off on a child of a body now leaves the body. Bards' hitch point turns its
  trigger off after hitching, and the interactor still picked it over the horse.
- bards-play unloads its scenes at the end, so Bards' scripts take their render and scene hooks off the static events.
  Before this, the checks after it (unity-lines, terrain-scene, gameui-picture and others) ran Bards' callbacks and
  failed on allocations and an extra draw.
- Bards' trees and plants draw in the built game (docs/status/m13-bards-built-trees.png): birches and oaks on the
  render lane's Bards/Foliage shader, with leaf cards, bark and shadows. Three converter pieces made it:
  - Unity meshes keep their vertex colours and UV channels 1 and 2 per vertex (MeshData.Extras, up to four numbers
    each, as Unity has them) besides the per-sub-mesh average colour the lit shader takes.
  - A mesh asset a script's `Mesh` field names (ScatterField's LODs, 71 in Bards) is written as a one-mesh .kmodel at
    its own path, and the Render module loads it as a Mesh object (Unity's UVs, colours, channels 1 and 2,
    sub-meshes). Check: unity-convert (a Spinner's `Mesh shape` field) and bards-convert.
  - Converted .mats keep "GPU instancing" (`enableInstancing`): ScatterField skips every kind whose material lacks it.
- Opening a scene is about 4× faster. Scene files are read from UTF-8 straight into Values with Utf8JsonReader (no
  JsonDocument, no LINQ). Equal short strings and numbers become one Value, and names one string. The reader no
  longer formats an "objects[i]" location string for every object and component: they're made only for an error.
  The path index for repairs is built only when an ID needs repairing. editor-huge-scene (21,042 objects): open
  1.1–2.5 s → about 0.3 s (Debug build). SceneFormat.Read in Release: 0.7–1.2 s → 0.09–0.26 s. Bards' Overworld
  (2,686 objects, 17,736 scattered instances in one field) opens in about 0.1 s.
- TerrainData.heightmapTexture: the heights as one of render's FloatTextures, normalised as Unity's (metres ÷ size.y
  × 32766/65535), one per terrain, refreshed when the heights change. Bards' GroundFog lies on it; its mistMap already
  loaded as a Texture2D. bards-play asserts both; unity-odds checks the values. With render's fog passes, the built
  Overworld's ground fog lies in the meadow (docs/status/m13-bards-built-fog.png).
- Cameras keep their culling mask and clear flags. Bards' Instrument Overlay camera draws only "Instrument UI" and
  clears nothing; before, it drew the world again from the player's view on top. That double draw was the "second
  horse sunk in the ground", the "squashed bard" and the grass floating over the horse in
  docs/status/m13-bards-built-horse.png (re-shot). Found by the render lane.
- The player's `--look "x,y,z>x,y,z"` takes the `--shot` from a chosen eye toward a point.
  docs/status/m13-bards-built-horse.png is a horse up close in the built game, beside the caravan.
- The built Overworld after the render lane's Bards/Grass shader: green, tufted meadow
  (docs/status/m13-bards-built-overworld.png). bards-play problems: 147 → 119. The rest are 5 NGO NetworkTransform
  fields (sent to the net lane), stale saved fields (CrowGuard's, which moved to CrowGuardProfile, and
  ScreenBorderUI.edges), dropped dev-only fields and Graphics.Blit.
- Ahead-of-time keeping reads only saved fields (public or [SerializeField]): Bards' build keeps 90 list and array
  types and leaves none out. The rewriter makes private nested [Serializable] types and enums internal (13 in Bards)
  so the keep file can name lists of them. Headless, the built Overworld steps 150 frames in about a second.
- Converted LineRenderers name their materials (Bards' "Overlay Line") in `m_Materials` once Kettle's Renderer saves
  that field (render lane, asked); until then the report lists them.
- CapsuleCollider.direction: capsules lie along X or Z as Unity's do (Bards' horse), for bodies, queries, bounds and
  closest points.
- Bards after the latest merges: 404 of 404 scripts compile clean, with the player's usings.
- Bards after the net lane's batch: 398 of 404 scripts clean, 16 errors left, all render or net names: MusicClock's
  `ServerTime`, PlayerController's `NetworkConfig`, SlotPreviews' studio camera, GroundFog's Blit and SetIndices,
  three Atmosphere members, and BardOutfit setting a skinned mesh's bounds.

### Jolt for iOS and the web: Evergine's bindings (spike, 21 Dec)

The Physics module was moved from JoltPhysicsSharp 2.30.0 (natives: JoltPhysics.Native 1.4.0) to
Evergine.Bindings.JoltPhysics 2026.12.13.42 (MIT), on a local branch. The patch is kept as `notes/jolt-evergine.patch`
(apply with `git am`); `next` still runs JoltPhysicsSharp until the user decides. The new package has natives for
iOS (device and simulator, linked statically) and the web, which JoltPhysics.Native lacks.

- **What changed**: a small wrapper, `Jolt.cs` (Shape, BodyID, BodyInterface over the raw P/Invoke). The rest of
  the module keeps its shape. Collector callbacks can't stop a query early, so Closest and Any filter in C#; the
  results are the same. The bindings hand out one shared wrapper for a system's body interface and narrow-phase
  query, so these are asked for at each use (keeping them crashed the second world in physics-ball).
- **Checks on Linux, new backend**: the fast suite passes (205, 0 failed). Also passing: bards-play, bards-soak,
  bards-pad, bards-overworld-alone, net-bards-room, net-bards-soak (12 min), physics-ball, physics-kinematic-switch,
  meadow-physics, deterministic, terrain-scene, net-follower-physics and binary-needs (the Windows DLL needs no C++
  runtime).
- **The same ride on both backends** (bards-play traced every step, 886 steps): horse at most 0.005 mm apart,
  caravan at most 0.004 mm, turns under 0.002°, and the same end positions bit for bit. The bard while walking and
  climbing is at most 1.0 mm apart (rms 0.3 mm). The same backend run twice differs by 0.18 mm in the first 200
  steps, and not at all for the horse and caravan.
- **Allocation**: physics-ball and terrain-scene stay at 0 B a frame. bards-soak: 1.4 MB a game minute (old: 1.6),
  working set 537 → 540 MB (old: 514 → 518).
- **Speed** (2,000 static boxes and 300 balls, three runs): a step takes 0.58–0.66 ms (old: 0.69–0.77). A raycast
  takes 1.2 µs (old: 1.9) and a sphere cast 1.2–1.6 µs (old: 1.9–2.2). CheckSphere is slower, 1.05–1.36 µs (old:
  0.9), because it can't stop at the first hit.
- **Size**: the Linux native grows from 2.1 to 3.7 MB (3.1 stripped). Windows shrinks from 3.5 to 1.8 MB. The Android
  natives ship with debug info (31 MB for arm64, 27 MB for x64; the x64 one strips to 3.6 MB). An APK grows by that
  much unless the build strips them. The managed DLL is 166 KB (old: 465 KB).
- **Lost**: Intel Macs (no osx-x64). Kettle's macos target is already arm64 only, so only an editor on an Intel Mac
  would lose physics.
- **Small differences**: collide queries can't choose "collide with every edge" (Jolt's default is active edges
  only), which ComputePenetration and overlaps used. No check or the ride shows a difference from it.
- **Jolt versions**: neither package names the Jolt release it builds. Both build from a Jolt git checkout
  (amerkoleci/joltc at 61c9435; EvergineTeam/JoltPhysicsC, pinned by a submodule that can't be read from here).
- **Not yet tried**: the iOS simulator and the APK (CI only); the web.

### De-Bards audit: everything but Render (21 Dec, read-only)

Kettle is a general engine; Bards is its first game. Searched runtime/, kernel/, platform/ (not Gpu), modules/ (not
Render), hosts/ and pipeline/ for Bards' names and for behaviour only Bards needs. About 60 mentions are doc comments
that cite Bards as the example that found a case ("17k scatter instances in Bards' Overworld"); they stay, reworded
to neutral wording as files are touched. What is real code:

| Where | What | Kind | Plan |
|---|---|---|---|
| modules/Terrain Terrain.cs:74,141 | the material template named `Bards/Flat Terrain` draws the terrain with its first layer's picture | general, Bards name | **done**: match render's neutral `Kettle/Flat Terrain`; Bards' name reaches it through the shader map |
| modules/Unity UnityConverter.cs:317,333 | `Bards/Water`, `Bards/Flat Lit`, `Bards/Foliage` keep their material's colours (not the model's baked ones) | general, Bards names | **done** (UnityConverter.Port): the converter resolves shader names through the port's shader map first, then tests the neutral `Kettle/…` names |
| modules/Unity UnityMaterial.cs:86-93 | `_BodyColor` as a main colour; `_Leaves`/`_LeafColor0-3` averaged | general (a foliage material's leaf colours), Bards property names | **done, nothing to alias**: `_BodyColor` and `_LeafColor0-3` turned out to be Kettle/Water's and Kettle/Foliage's own property names (docs/Shaders.md), so only comments changed |
| modules/Terrain TerrainScatter.cs:64-74 | scatter brushes find a component by its shape: fields `instances`, `kinds`, `colliderRoot`, methods `Rebuild`, `BuildColliders` (Bards' ScatterField) | game-specific shape | **done** (Project.Scatter, port.json "project"): a project setting `"scatter": {"type", "instances", "kinds", "rebuild", "colliders"}` in kettle.project.json (Project + kernel), set by the port's manifest; the same manifest can carry per-type hierarchy icons; editor switches the Studio over after |
| hosts/Editor TryBards.cs, Program.cs `kettle bards` | finds a Bards clone (KETTLE_BARDS, C:\Projects\bards, ../bards), converts with games/Bards, builds, plays or opens Studio | game-specific | a general `kettle port <unity folder> --port <port folder> [--play/--studio/--build-only]`; the clone's usual places go in the port's port.json (`"source": [...]`); try-bards.sh/.ps1 move into the port |
| games/Bards/ (port.json, replacements/) | the port: folders to drop, hand-written replacements | game-specific | **done** (engine/ports/bards): moves to ports/bards/ with render's shader-map.json; the converter copies shader-map.json to the converted project's root, and the port's shaders/ (render's surface details) into its shaders/; the player and the Bards check loaders call `ShaderMap.Load(root)` before scripts and scenes load (editor's Session too) |

Not Bards-only, so staying as they are: RoomCode (6-character codes for LAN addresses on the default port 7777, the
Unity Netcode default), NetworkManager's offline play, the player's `--player <Type>`, `.mid` as audio in the file
index, the Steam Deck pad, Kettle.Sorting (the converter sends allocation-free sorts there), Liberation Sans as the
system fallback font.

The converter is game-agnostic apart from the two shader-name rows above: it converts any Unity project; the port
folder is optional (`--port`), its rewrite rules are Unity API rules, and nothing names Bards' paths.

Folder: the plan names repo-root `ports/bards/`. This lane's standing rule from the user is to edit nothing outside
engine/, so until that's cleared the safer choice is `engine/ports/bards/` (outside every engine module, beside
games/); moving it to the root later is one `git mv`.

## Questions

- The map's light rim (above): GameUI could take a circle clip from a Graphic's material through a hook that the
  game registers per shader name (a Bards replacement for "Bards/UI Map Circle" reading `_BardsMapCircle`). Not done
  yet: it adds a game-specific shader hook to the UI for a 2 px line.

(21 Dec: dropped four answered since: the editor now sets ReadFile and Resources.Loader; Steam's relay is
under NetworkManager; the rewriter makes private nested types internal for ahead-of-time lists; render loads `.mat`
through `Runtime.AssetLoaders`.)

- Web (milestone 14, docs/Web.md): neither ppy.SDL3-CS nor JoltPhysics.Native ships `browser-wasm`, so a web build
  needs SDL and joltc built with Emscripten in our own CI, outside the NuGet-only rule. Safer default until the user
  says yes: no web build, research and desktop-checkable switches only. (21 Dec: Jolt's half is on NuGet after all:
  Evergine.Bindings.JoltPhysics, MIT, ships `browser-wasm`. SDL's half still isn't.)
- **Quest as a headset** (platform audit, 21 Dec): the Android OpenXR loader (`libopenxr_loader.so`) isn't on NuGet;
  NuGet's OpenXR.Loader is Win32/UWP only. Khronos publishes the Android loader on Maven Central (Apache-2.0).
  Taking it from Maven (or building it in our CI) is outside the NuGet-only rule. Safer default until the user says
  yes: the quest target stays a flat window; the XR module and its mock keep being checked on desktop.
- **iOS picture on CI** (same audit): the CI simulator's GPU fails SDL's Metal requirements, so iOS is checked
  without a picture. A real iPhone needs a signing identity (`KETTLE_IOS_CODESIGN_KEY`) as a CI secret, which only
  the user can add. Nothing to build ourselves.
- A sprite that is one of a sheet's (Unity's Multiple sprite mode) isn't brought over: only whole-picture sprites.
  Bards' only sheet is TextMesh Pro's emoji.
- Data assets' own sub-objects (objects inside the same `.asset`) aren't brought over: their fields read null. Bards'
  design assets have none.
- Anti-aliasing: Kettle's is temporal, so Bards' 2×/4×/8× choices all mean "on". The menu's labels are unchanged
  (the menu is ported as is). A render scale above 1 (Bards offers 125% and 150%) draws at 100%: the renderer takes
  0.5 to 1.
- Bards' glass wedges on the radial menus (BardsGlassLine, drawn by an overlay camera in the world) aren't frosted
  yet: they're 3D meshes, not UI.
- **Bards' map picture is upside down, in Unity too** (found 20 Dec, comparing with WorldPreview). The M screen shows
  the mountain's light contour bands south of the spawn, with the Babble (which runs north to the tarn) heading
  south from the moat, where the meadow and then the swamp are.
  - `OpenWorldSetup` bakes both pictures with `EncodePng(Flip(rgb))`, which writes south as the PNG's top row.
  - `BakeGround` builds its rows south first, so after the flip `Ground.png` has north at the top. Unity reads a PNG's
    top row as the texture's top (v = 1), so the terrain is right, and the roads painted on it meet the real roads.
  - `RenderPlayerMap` builds its rows north first, so after the same flip `World Map.png` has south at the top.
    MapScreen's `uvRect` puts v = 1 at the north, so the picture shows north–south flipped, roads and rivers
    included (they're baked into it). Only the badges and the player's marker come from data, so they sit on the wrong
    ground. The castle stays put because it is at the centre.
  - Kettle reads the PNG and the `uvRect` as Unity does (the terrain and RawImage agree), so it is faithful to that.
  - The fix is in Bards: in `BuildWorldMap`, drop the `Flip` (one line), then run Generate Open World. Not changed
    here (Bards is read-only). Kettle could flip that one picture on conversion, but that would only hide a Bards bug.
    It needs the user's say-so for a branch.

- **Play and Stop, the runtime side** (20 Dec, round 5's S3; the kernel and editor side is the editor lane's):
  - `Runtime.Playing`. Stopped, a game script is awake only with [ExecuteAlways] or [ExecuteInEditMode]. That's
    decided per type in `ComponentType.RunsStopped`. Engine components are the types a module registers with
    `Register<T>()`, and they run unless [PlayOnly].
  - Choices made here (safer, simpler; Unity does about the same):
    - Stopped: no coroutines, no FixedUpdate, and Time.time stays at 0.
    - Systems get FrameStart and FrameEnd but no FixedStep.
    - `DestroyLater` waits for game time, so nothing a stopped script asks to destroy later goes.
    - Play starts the scripts' statics over, as Unity's domain reload does (Bards keeps the reload on):
      `Runtime.FreshStatics`, which the editor points at `ScriptHost.Fresh`, loads the same compiled scripts into a
      new load context and swaps the scene onto it before Boot. A host with no ScriptHost (the player) has nothing
      left over to reset.
  - Asset edits for now (`now file`, Live edit off) live in the runtime, not the kernel: it keeps each field's value
    from before and puts it back in Stop and Play, so whichever lane calls them gets it. Refused while stopped
    (there's no running copy apart from the base then). Only flat data assets: a prefab file's field has no loaded
    copy to change.
- **Moving the start scene's file** (21 Dec): `file move` doesn't rewrite `kettle.project.json` (`start`, `scenes`),
  so the project then names a file that's gone. Safer, simpler choice for now: `Kernel.Open` falls back to the first
  listed scene still on disk (else none) with a warning, instead of throwing. Rewriting the project file on a move
  is the better end state, once the project file is a kernel document with its own undo.
