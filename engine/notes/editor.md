# Editor lane notes

The editor lane's status and questions from 19 Dec on (earlier ones are in STATUS.md's "Editor lane" section and
QUESTIONS.md). Folders: `shells/`, `hosts/Editor/`, `modules/UI/`.

## Status

**Round 56 (from the PC session; Bards from the start window):** two things the user hit opening Bards.
(1) A second click on the asset open in the library closed the editor: the click clears `LibraryAsset` while the tiles
draw, and `Library()` then drew the pane for it (`Files.Get(null)`: "Value cannot be null. (Parameter 'key')"). The pane
is skipped that frame; editor-shell clicks an open asset again. (2) Choosing a project closed the start window before
the project was read and its scripts compiled, so a first open had no window (49 s for Bards). `Session.Open` is now
`Session.Prepare` (the kernel and the compiled scripts, any thread) and `Session.Open(prepared)` (main thread): the start
window prepares on a worker, stays up with an Opening card, and stays with "Couldn't open NAME" when it fails. What's
left without a window is the scene, device and shell starting (under 4 s for Bards). An exception once the editor has
drawn a frame now leaves a crash file with its stack (`Cli.Run` logged only the message). Checks: editor-start-window,
editor-shell. Picture: docs/status/editor/start-window-opening.png.

**Round 55 (the start window, like Unity Hub):** `kettle` with no arguments, or a window without `--project`, opens the
start window: the projects opened before, newest first (a picture of each as it last looked, the name, the folder,
when), Open folder, New project, and a project taken off the list. The list is in the user's prefs.json
(%LOCALAPPDATA%\Kettle\prefs.json, ~/.local/share/Kettle/prefs.json elsewhere, KETTLE_PREFS for checks), beside what
else is in it; the editor puts a project at the top whenever it opens one in a window, and saves its picture
(.kettle/start.png) three seconds in. Open folder with a Unity project offers Convert: `kettle try FOLDER
--convert-only` (new: converts without building the player, so no C++ tools) in a process of its own, with the
engine's port when one names that folder; its last line shows as it goes, and the project opens when it's done. The
chosen project opens in Studio. The start window is its own shell (shells/Start, one shell per assembly) standing on
an empty project of its own (%LOCALAPPDATA%\Kettle\start, never saved); shells don't write files, so the host writes
the list (RecentProjectsFile) and hands the shell the folder picker (SDL's, GpuDevice.ChooseFolder), `kettle new` and
`kettle try`. A script's `open-folder PATH` stands in for the picker. Checks: editor-start-window; scene-camera skips a
shell without a view. Pictures: docs/status/editor/start-window*.png. Not yet: the launchers (Kettle.cmd), with split.
Note: a game whose product name is "Kettle" would keep its PlayerPrefs in the same prefs.json.

**Round 54 (F4 in the developer layout):** engine found `hotkey f4` did nothing in a headless script. Scripts and
headless runs use the developer layout (PanelMode.All), which had no F4 and ignored the run pill's Game. It now shows
the focus layout's Game view (only the game and the run pill), and F4 brings its panels back; editor-live-edit checks
both ways.

**Round 53 (one UI, U7; the editor's fonts):** the plan is in docs/UI.md. `bards-ui-pixels` (slow, local; needs Bards
beside the engine and bards-convert's output) draws Bards' title, HUD, map, journal and settings in the built player
and compares them with a baseline recorded before the merge, in the checks' cache (never in the repository); the
world behind the UI comes out a fraction of a pixel apart run to run, so a pixel counts only if nothing within one
pixel of it matches, and a failing run is drawn again. U7: GameUI's Draw, Text, Layout, Focus and gameui.hlsl moved
into the UI module (namespace Kettle.GameUI kept until U8); 0 pixels differ. Fonts (the user: "the fonts don't match
the designs"; Inter and JetBrains Mono are OFL, so the nearest Apache-2.0 faces): Roboto Regular and Bold for the UI,
Roboto Mono for values, shipped beside the editor in place of Go Mono; Frost asks for Inter, then Roboto. Not yet:
the spec's 600 weight (one bold tier, Bold), and the scene name at 13 (drawn at 12).

**Round 52 (the Changes window's frame):** it starts under the run pill (12 + 83 + 12), so Editor | Game stays clear,
and is as tall as its pictures (`ChangesPanel.PicturesHeight`: each scene's title, its pair at up to 512 wide, its
first changes), at most down to the tool pill; no empty half. Shot updated.

**Round 51 (History's words):** a field set for the first time (an object just added keeps its defaults until then)
read "changed scale nothing → 2, 2, 2" in the History popover; it reads "set scale to 2, 2, 2" now, like the toasts.
`editor-changes-pictures` checks it.

**Round 50 (the change pictures in the real Studio; no Save):** the Round 48 shot was Studio's developer layout
(`panels all`, what the host picks for --script and --headless runs), not the Focus layout people use (R10 boards).
In Focus the pictures now live where EditorSpec already shows history: the History popover (the clock in the people
corner) has a row, "N changes since the last checkpoint" (or the conflicts), with **Pictures**, which opens a
**Changes** window over the middle (the console's frame): Since the last checkpoint · Incoming · Conflicts, each
changed scene's BEFORE and AFTER side by side, its changes in words; Esc closes it. Ctrl K → Show changes opens it too.
The pictures are sharp now: the UI atlas has 4 wide slots (512 × 288) under its 128 px tiles (1024 × 1600),
Thumbnails reads the image files into them (cover-cropped, averaged; re-read when the file changes) and
`UiCanvas.PictureWide` draws them. The developer layout's **Save** is now **Checkpoint** (names this version) and the
inspector's "Click an object…" hint is gone. Checks: `editor-changes-pictures` adds the Focus path,
`ui-wide-picture-crop`. Shots: docs/status/editor/history-changes-row.png, changes-pictures.png. The framing (the
change a few pixels wide) is net's ChangePictures; the rule proposed to net: the focus objects' bounds before and
after, +25%, the same camera for both.

**Round 49 (Studio frame allocations):** after a command sent from the shell, Studio's frame allocated about 190 B more
for as long as its answer stayed in the top bar: the shortened answer text was made again every frame. It is now
kept until the answer or the room for it changes (232 B a frame either way, in-process, no renderer). The History tab
no longer makes its button labels or sorts the checkpoints every frame (560 → 384 B). Still left, measured by tab:
Project 232, Console 456, Changes 232, History 384 B a frame.

**Round 48 (the Changes panel's pictures, goal 9):** the Changes tab has a **Pictures** button: what changed since
the last checkpoint (or the conflicts, mine and theirs, when there are some). It asks the kernel which scenes changed
(net's `ChangePictures`), sends `changes pictures KIND` so the host draws them after the frame, and shows each scene's
title, BEFORE and AFTER side by side (16:9, cropped from the atlas tile: `UiCanvas.PictureCropped`) and its first
changes in words; × closes them. Refresh, with pictures open, shows **incoming** (the one place git fetch runs, as
net suggested). Wide panels give the pictures the right half. The panel's own texts are now made when the list
or width changes, not every frame. Check `editor-changes-pictures` (git; no renderer: the words and the flow, 40 B a
frame for showing them); screenshot docs/status/editor/changes-pictures.png (headless editor with a renderer).
Seen: the tiles are 128 px, so the pictures are soft; and a Studio frame allocates ~350 B more after a command sent
from the shell than before one (outside the panel; not chased yet).

**Round 47 (Studio focus on a dense spot):** the ~13 ms a frame seen in round 37 (a Studio made while a prop of the
huge scene is selected starts its camera there) no longer happens: 1.39 ms and 0 B a frame with the pointer moving
over hundreds of props. editor-huge-scene now measures that case on its own (budget 8 ms), so it can't come back
unseen. (Run alongside, engine's slow bards-editor-loop said "a script added: 1693 ms … ceiling 1500" here once.)

**Round 46 (past the kernel: 0 left):** Kettle.Shell's 23 went. The thumbnail stage (Thumbnails.cs) moved out of the
shells' toolkit into its own module, modules/UI/Kettle.UI.Pictures (layer module: Core, Platform, Render, UI; 32 KB
budget; its own copy of the four picture kinds, since a module can't see the kernel's FileIndex), made by the host and
the checks; shells see only IPictureSource, and the backdrop grey is UiOverlay.PictureBackdrop. EditorSettings.Save
became ToJson(existing); the host writes editor.json (hosts/Editor/EditorSettingsFile.cs, atomically), checks with
SettingsFile. past-the-kernel.txt is empty; shell-contract: 0 known exceptions in all five shell assemblies.

**Round 45 (Studio past the kernel: 5 → 0):** engine's Core `ILocalBounds` (Renderer implements it, render 2c679f3)
lets LiveRead give `TryLocalBounds(id, enabledOnly, out center, out size)`; with `RunKey` (a run's identity, for
"is this a new run") and `LiveObjectSpawnedByName`, Studio no longer touches LiveScene, Entity, Object, Behaviour or
Render.Renderer. shell-contract: Kettle.Shell.Studio 0; the 23 left are Kettle.Shell's (thumbnails, preferences), next.
live-read covers TryLocalBounds with a stand-in; editor-live-edit, editor-spawned and editor-picking pass.

**Round 44 (automatic checkpoints in History):** net's automatic checkpoints (git commits "auto (why): …", goal 6)
show in the History panel's "<object> in checkpoints" list dimmed, while named ones stay in full text
(`HistoryPanel.IsAuto`). The new check history-auto-rows makes a named and an automatic checkpoint in a git copy of
Meadow and tells them apart (4 s; skips without git). The timeline's rows are History entries, not commits, so
nothing there changes; older rows restored from history.jsonl draw like any other.

**Round 43 (past the kernel, Studio 8 → 5):** LiveRead grows `SpawnedTop` (what the game spawned outside the scene,
top ones only, 0 B), `SpawnedChildren`, `Parent`, `Path`, `ActiveSelf`, `FieldsOf` (a type's card fields: switch,
tooltip, range; no FieldBinding) and `CopyWith` (the scene's object with given values: the inspector's running copy).
Studio's hierarchy rows, the spawned-children walk for a running object's box, the cards' field list and the inspector's
running copy use them; past-the-kernel.txt drops FieldBinding, ObjectData::set_Active and ComponentData::Set. Left in
Studio: a renderer's own box (LiveScene → Entity → Renderer.localBounds), which needs a renderer's local bounds by id;
asked engine and render where that should live (the kernel can't see Kettle.Render). live-read covers the new members
(0 B over 1000 rounds); editor-spawned, spawned-inspect and shell-contract pass.

**Round 42 (the ~8 KB allocation flake):** engine saw ~8 KB once each in shell-director, ui-canvas and shell-template
over 3 full runs (0 JIT, 0 GC, passes alone). Not reproduced here in 8 full runs. ui-canvas only draws into a canvas
(no kernel, theme watch or feed), so it's below our code; a runtime pause from another thread
(GetTotalAllocatedBytes(precise)) doesn't move the count (tried in a small program), so that isn't it either.
`SteadyAlloc.Frames(n, frame)` (AllocProbe.cs): if a pass allocates, the frames run again and only a second pass
that allocates fails; the one-off is printed with its frames. The three checks use it; any other "nothing
allocates" check can.

**Round 41 (LiveRead):** `kernel/Kettle.Kernel/LiveRead.cs` (partial LiveBridge, engine OK'd): the running game by
id — Exists, Name, Spawned, TryWorld / TryParentWorld / TryLocal, Has (type or base, or a data component's name),
HasComponent, ObjectsWith, TryRaw (plain fields as a Vector4, 0 B), Read, StartFields (fields + code defaults),
DefaultOf, SameAsHeld, FromEngine, MovedBy (reflection cached per type), EditedForNow, FieldObject (for LookOf).
Studio's Now view, handles, drag start, cards' defaults, camera menu and scatter looks use it: Transform,
DataComponent and Render.Camera are off past-the-kernel.txt (34 → 31). Check `live-read` (0 B over 1000 rounds).
Found: `ComponentType.Field` boxes its enumerator (40 B a call; LiveRead indexes instead; told engine).
bards-studio-frame "running, horse selected" 95 → 34 B a frame. Still direct: hierarchy's spawned rows, a spawned
object's drawn box (children's renderers), the cards' FieldBinding list, the Keep copy.

**Round 40:** `shot` / `capture` are kernel commands now (engine's `k.Views`, Session implements it): Director sends
them as plain lines; `CommandSender.Host` and ShellHost's host lines are gone. A shot sent during a shell's frame is
held (`Session.InShellFrame`) and taken after it, so the shell's UI is whole. shell-director uses a fake `IViews`.
The flaky 7856 B at rest (engine's full run once, not reproduced here in 2 full runs and 6 loaded ones): 120 frames of
warm-up and a failure message naming the frames that allocated, whether the feed changed and the theme.

**Round 39 (past the kernel: the renderer's overlay):** Studio draws the scatter item's drag ghost with
`SceneRenderer.DrawInView`, reads a kind's look with `LookOf` (bounds and hull from `ViewLook`), and looks through a
scene camera with `TryCameraView`. Graphics, RenderParams, Material and Mesh are off past-the-kernel.txt (38 → 34).
Renderer and Camera stay: `RendererBox` needs a renderer's oriented local box, also in checks with no SceneRenderer
(`TryBounds` is a world box of the last drawn scene), and the camera menu lists cameras the game spawned.

**Round 38 (the Director's gaps, 2–6):**
- **Form** (2, 4): `IShell.Form` (a `ShellForm`: size in points and `ShellInputStyle` Desktop | Touch; default
  Desktop 1280 × 720, `ShellForm.Phone` 390 × 844 touch). scene-camera and editor-big-scene lay each shell out at its
  size (`CanvasFor(shell)`) and try its style's gestures: desktop shells the Unity set, touch shells one-finger orbit,
  pinch, two-finger pan, top-down pinch and a tap. Director is Phone. Shells.md "Its form" lists both sets.
- **Multi-touch** (3): `ShellInput.Fingers` / `Finger2`; `SceneCamera.Style = Touch` orbits with one finger, and any
  shell's camera pinches (spread zooms, middle pans; top-down keeps the ground under the fingers). Script verb
  `pinch A B [by DX DY]`. The window needs platform finger events: asked engine (`Kettle.Platform.Touch`).
  Picture: docs/status/editor/director-pinch.png.
- **Host lines** (5): `CommandSender.Host` runs `shot FILE` / `capture start FILE` / `capture stop` (the editor sets
  it on every shell; paths under the project; the shot is taken after the shell's frame so it shows the UI). Director's
  own `HostLine` is gone. Check `editor-shell-capture` (slow: runs the editor, Record clip / Stop clip / Screenshot
  write a .y4m and a .png). Shells.md row 8.
- **Names** (6): Director's feed asks `k.Session.MadeBy(entry)` on the next frame ("Mira · …"). Inside
  `Feed.Changed` it's still null (SessionClient records `by` after ApplyShared publishes); told net. Check
  `shell-director-names`.

**Round 37 (the Director's gaps, 1: a shell is one folder):**
- `ShellCatalog` (shells/Common) finds every shell: each `Kettle.Shell.*.dll` beside the program, each public
  `IShell` with a `(Kernel)` constructor, named by its class without "Shell". The editor and the checks reference
  `shells/*/Kettle.Shell.*/Kettle.Shell.*.csproj` by a wildcard; the editor's module.json says `"shells"`
  (the `layers` check expands both). ShellHost's names, `shell NAME`'s error and `--shell` come from it;
  `scene-camera` and `editor-big-scene` take `ShellCatalog.Each(k)`; `shell-contract` checks the catalog finds one
  per shell assembly. Shells.md's "Starting a new shell" is now: copy, rename, run.
- Seen on the way (not fixed): in `editor-huge-scene`, a Studio made while something is selected starts its camera
  on the selection, and focus mode then takes ~13 ms a frame there (0.75 ms looking at the origin). The check
  makes every shell first, as before; the cost near a dense spot is worth a look (hover picking?).

**Round 36 (no Save in the Template; the list shrinks):**
- The Template's pill is Play, Undo, Redo, **Checkpoint** (`checkpoint "Checkpoint N"`): Kettle has no Save step
  (goal 6) and agents copy the Template. docs/Shells.md says so under Commands; `shell-template` checks Checkpoint.
- `LiveBridge.Frame` (kernel, small; engine told) beside its `Paused`: every shell reads both from the kernel now,
  so Level reaches nothing past the kernel. Then `LiveBridge.Types` and `KeptCount`/`KeptName(i)` (the
  game's kept objects): Studio no longer touches `Runtime` either. past-the-kernel.txt: 38 (Level 0, Studio 15).

**Round 35 (goal 3: skins, themes as files edited live):**
- Theme files in `themes/` beside editor.json are themes by name (`ThemeData.Folders`, `Available()`): Studio's
  Theme menu lists them under Frost and Solid dark; `--theme`, a script's `theme` and the remembered choice take the
  name (a remembered one gone falls back to Frost with a warning).
- New theme from this one (Theme menu): the shell asks (`NewThemeAsked`; a shell writes no files), the host writes
  `My theme.theme.json` (`ThemeData.Starter`: base, name, highlight, radius, a note of every key), uses it, and a toast
  offers Open file.
- Live: `ThemeWatch` (shells/Common) reads the theme file in use again when saved, now in headless scripts (every 30
  frames) and `kettle mcp` (each frame it renders) as well as the window; a broken edit keeps the look and logs why.
- `editor-skins` (fast). Pictures: `docs/status/editor/skin-mine.png` (a three-line skin), `skin-new.png` (the menu
  and the toast). docs/Shells.md "Skins" says it all.

**Round 34 (goal 3: the shell contract, its check, the template shell):**
- `docs/Shells.md`: what a shell may use (commands, queries, selection, the feed, the session, the viewport, the UI
  widgets, plain values) and nothing else; today's exceptions in short; how to start a new shell; skins as themes.
  Linked from the README's index.
- `shell-contract` (fast): reads each shell assembly's metadata (every type and member referenced) and fails on one
  past the kernel (kernel writes that skip the command line, scene data written in place, the running game, the
  renderer beyond the viewport, the platform, modules, file writes, reflection's SetValue/Invoke) unless
  `shells/past-the-kernel.txt` lists it with a reason; an entry nothing uses fails too, so the list only shrinks.
  40 entries today (Studio 16, toolkit 23, Level 1: Paused), Template none. Tried: a `Runtime.Paused` read put
  in the Template fails it.
- `shells/Template` (`TemplateShell`, ~150 lines, `shell template`): camera and grid, a pill of commands
  (Play/Stop, Undo, Redo, Save), click to select (nearest object, then its unit), Escape, Top-down, the
  selection's name, the last six changes from the feed; 0 B a frame. `shell-template` checks it; it also runs in
  `scene-camera` and `editor-big-scene` beside Level and Studio. `docs/status/editor/template-shell.png`.

**Round 33 (the last session's crash, offered in Studio):**
- The editor finds the last session's crash file at launch (`CrashReport.Unseen`, the folder beside editor.json);
  the first frame a Studio shell draws shows "The last session crashed · its report is saved" with Open report (the
  system's own viewer), held 8 s before it fades (`Toasts.Offer(..., hold:)`). Once per launch; the file is marked
  shown, so the next launch says nothing. `editor-crash-toast` (Slow) runs the editor twice to check it.
  `docs/status/editor/crash-toast.png`.
- The docked layout (every panel) now draws toasts too, over the view above the bottom panel: it drew none before.
- `bards-studio-frame` caught a 24 B a frame closure from the first try (a lambda in `ShellHost.Frame` hoists its
  closure to the method's start); the offer is its own method now.

**Round 32 (the game's shader names in the Studio; presence from the docked layout):**
- The docked layout (every panel: a headless script's default) shares presence each frame, as the focus layout
  does: camera, pointer, selection. Net's report; editor-presence checks the camera reaching the other person.
- Session.Open loads the project's shader-map.json (`Kettle.Render.ShaderMap.Load`) right after the project,
  before the kernel opens scenes or any script loads, as the player does. Bards (freshly converted, 49 names): its
  materials now draw with their Kettle shaders in the Studio instead of the lit fallback. The ground's paths, the
  fog, the trees' colours and the moat's water now match the player's (docs/status/bards/overworld.jpg). Without
  the map on top, with it below: docs/status/editor/shader-map-town.jpg and shader-map-spawn.jpg.

**Round 31 (Kettle is general: the Bards-only parts of the editor's code move to ports/bards):**
- `kettle bards` is now `kettle try <unity folder> [--name <n>] [--port <dir>] [--out …] [--play | --studio |
  --build-only | --share | --join <link>] [--reuse]`, for any Unity project (hosts/Editor/TryUnity.cs).
  - It needs the folder given; nothing about where Bards lives is in the engine any more.
  - `--name` defaults to the folder's name and gives the default output folder (local app data, Kettle/<name>).
  - `--port` is passed to convert-unity. A port's port.json `name` and `source` (engine's) are used when no name
    or folder is given, so `kettle try --port ports/bards` alone works.
  - A folder made by the old `kettle bards` (its `.kettle-bards` marker) is still recognised as one it may empty.
- Bards' defaults live only in ports/bards/:
  - try-bards.sh and try-bards.ps1: they find Bards (the folder given, else KETTLE_BARDS, C:\Projects\bards, or a
    bards folder beside the repository) and call `kettle try` with `--name Bards` and `--port ports/bards`
    (engine's port folder);
  - TryBards.md and TrySession.md (moved from docs/);
  - checks/TryBardsScriptChecks.cs (`try-bards-script`). The checks project compiles `ports/*/checks/**`.
- The general check is `try-unity` (was `try-bards`), plus a missing port and a missing `--name` value.
- `KETTLE_BARDS_COMMAND` is split in two: `KETTLE_JOIN_COMMAND` (what `kettle share` prints for the joiner) and
  `KETTLE_TRY_COMMAND` (the "next time" line). The port's scripts set both.
- The Studio's scattered items follow `k.Project.Scatter` (kettle.project.json "scatter", from the port's
  port.json): the type and the instances, kinds, name, kind, position, rotation and scale fields. Without it, no items
  are picked and the brush has no props. Nothing is matched by shape any more.
- Hierarchy icons: built in only for Kettle's and Unity's types. A game's types get theirs from `k.Project.Icons`
  ("icons": {"MusicZone": "music"}), using the editor's icon names. I've asked engine to add Bards' to port.json.
- Audio capture: a Session keeps the game's sound only for a headless script with a `wav` line, or for
  `kettle render`. Before, every deterministic Studio session grew a capture buffer for as long as it ran: the
  11–17 KB a frame of Single[] engine traced to AudioSystem.Grow.
- Running inspector: fields that read as their own type (float, int, bool, vectors, quaternion, colour) go through
  FieldBinding.TryRead. An unchanged one makes no Value. The running horse dropped from 297 to 95 B a frame.

**Round 30 (performance pass on the converted Bards Overworld, 1600×900, Focus panels):**
- Measured with the script's new `measure N LABEL` (the editor's UI frame timed and its bytes counted apart from
  the game's tick; frames that allocated are listed with their bytes). Pinned by the slow check
  `bards-studio-frame`: 0 B a frame in every state but the running horse's inspector, and under 2.5 ms.

  | State | Before (ms / B a frame) | After |
  |---|---|---|
  | Running, Editor view, nothing selected | 0.16 / 0 (32 B each second) | 0.19 / 0 |
  | Running, horse selected | 0.77 / 3,092 | 0.57 / 297 |
  | Running, hierarchy open (2,686 rows + spawned) | 0.28 / 6,302 | 0.29 / 0 |
  | Running, hierarchy filtered | 0.24 / 24 | 0.28 / 0 |
  | Running, Game view | 0.06 / 0 (32 B each second) | 0.06 / 0 |
  | Idle (stopped) | 0.11 / 0 | 0.13 / 0 |
  | Idle, horse selected | 0.44 / 0 | 0.49 / 0 |
  | Idle, hierarchy open | 0.20 / 1,717 | 0.22 / 0 |
  | Brush resting on the terrain | 3.7 / 0 | 0.43 / 0 |

- Fixes:
  - The hierarchy's spawned rows were remade every few frames (paths, texts, a sort). Now an order-free hash of
    the spawned set is taken every 15 game frames without allocating. Rows, paths and texts are remade only when
    that set changes.
  - `Reveal` searched the rows with a lambda: a closure on every call. It's a loop now.
  - The running inspector's "now" values (4 Hz):
    - the start values are cached per component;
    - the fields are read into a spare dictionary, and the two are swapped only if something differs;
    - unchanged fields keep their old record.
    - What's left (297 B a frame on average) is the reflection read of a moving object's fields: `FieldBinding.Get`
      boxes. Zeroing it needs typed getters in the kernel; I've left that to the engine lane.
  - The run pill's clock ("02:14") made a string each second, and formatting into a span still allocated from
    16 s on. It's written into a char buffer by hand now.
  - Brush ring: its ~290 drops onto the terrain a frame are kept while the brush rests. They're remade when the
    point, size or softness changes, while a stroke draws, or on an undo. 3.2 ms → 0.43 ms.
- Filter typing: the keystroke's frame is 0.2–1.3 ms ("Ne" vs "Horse"), with 0 B. The rows are filtered in the
  frame the text arrives.
- Inspector/selection rebuild:
  - The first selection in a process costs 33–74 ms and ~1.6 MB once: first-time code paths and caches, on any
    object (the Caravan first, then the horse cost 6 ms).
  - After that, selecting the running horse costs 2–6 ms in its first frame, ~12 KB.
  - Opening the hierarchy costs 0.36 ms.
- Not mine: the game's tick sometimes allocates `Single[]` (11–17 KB a frame averaged over long runs on the
  Overworld). Reported to the Coordinator.

**Round 29 (two hierarchy bugs from net's two-Studio Bards test; the horse's box):**
- **Spawned objects in the filter and under their parent.**
  - The hierarchy's filter now finds what the game spawned. Before, a filter with any text hid every spawned row,
    so typing "NetworkPlayer" found nothing.
  - Without a filter, a spawned object now sits under its parent, after the parent's own children, one level in
    (R10RunEditor: Arrow and Hit Spark under Player). Spawned objects with no parent come after the scene's roots.
    A parent whose only children are spawned now gets a twisty.
  - The rows are part of the tree (`TreeRow.Spawn`). The tree is rebuilt only when the set of spawned objects
    changes.
  - `editor-live-edit` checks both: where Camera/Spark sits, and that a filter of "Spark" finds it.
- **A joiner ends with only the scene the others are in.**
  - The welcome opens every scene the session holds, so in Bards a joiner had the Menu beside the Overworld.
  - `Session.Join` now waits up to 1.5 s for the others' presence. It goes to the scene of whoever is playing
    (anyone else's if nobody is), the same way picking a scene does: open it, close the rest.
  - New check `live-sessions-join-scene` (slow): kettle serve, Ada's headless Studio in a second scene, then Bo joins.
    Bo ends with only that scene open; before the fix he had both.
  - Presence is shared only from the focus panels. Headless Studios in docked panels send none, so the check gives
    Ada `panels focus`.
- **The horse's selection box while running.** What the game built under an object now counts in its box,
  recursively: the Horse's spawned "Horse Visual" rig, about 40 parts. While the game runs, selecting the Horse
  outlines the whole horse.
  - The unit cube that stands in for "nothing drawn" is left out when built parts exist.
  - Parts drawn smaller than 5 cm are skipped. These are lines with all their points at one place: the reins before
    their first LateUpdate sat at the world's origin and stretched the box across the screen.
  - Disabled renderers are skipped too.
  - `editor-live-edit` checks that a line added under the spawned Spark grows the Camera's box.
  - Side-by-side: `docs/status/editor/pass/HorseRunningBox.jpg`.

**Round 28, step 4 (board pass, continued):**
- **Error toast (R4Error)** now follows spec 4.10:
  - an error icon in a 22 × 22 danger tile (radius 7); clicking the tile closes the toast, since the old × is gone;
  - the text reads "**NullReferenceException** in `HorseGait.Update` · line 88 · Horse 2", with the exception in
    bold and where it happened in mono;
  - Open and Pause on errors are 26 high, radius 8, 11 px, white .14;
  - the toast is 38 high, radius 14.
  - The script runner has a new verb, `log info|warn|error TEXT`, so a script can raise a game's fault. R4Error is
    shot this way for the first time.
- **The brush ring (R7Sculpt):**
  - the ring is 2.5 px, over a softer, wider dark edge;
  - the dashes are 2 px and have an edge of their own;
  - the centre dot is 6 px.
  - R7Sculpt is now shot with the pointer on the ground, so the ring is in it.
- **Checked against the step 1 list:** these items were already right, so nothing changed for them:
  - the camera list has a fill on its current row and 30-high rows;
  - the "spawned" tag cuts names with an ellipsis;
  - Alt badges and tip key caps are mono;
  - the inspector and hierarchy show no scrollbars at rest.
- Left as it is: the horse's selection box. The converted Horse's renderer covers only its body; the rest is on the
  spawned "Horse Visual". The box is right for what the Horse object itself draws.

**Round 28, step 3 (board pass, continued):**
- **The brush wheel (R7Wheel)** is new. While a brush is on, hold Tab to get a 360 px glass disc at the pointer:
  - the twelve brushes go round it clockwise from the top in the board's order, with the current one in controlOn
    and the one under the pointer in the accent;
  - the dark centre names the brush under the pointer, with its hint;
  - "let go of Tab to pick" sits under the disc.
  - Let go of Tab over a brush to pick it. Strokes and the brush ring are off while the wheel is open.
  - The brush ring's key chips gain "Tab brushes". `ViewKeys.Tab` is new (SDL scancode 43). The `editor-terrain-brush`
    check now covers this.
- **12/600 labels are bold:** the Editor and Game choices, the pill's words (Library, Local, Terrain), Save play mode
  edits, tags, toasts' counts and person names. We have no 600 weight, so the bold face is the nearest.
- **Library under the run pill:** the run pill is now drawn over the library, as in R3Library. On windows narrow
  enough that the pill would cover the library's head buttons (grid, list, New, Import, close), the library now
  starts below the pill. Its bottom stays where it was.
- **R10StartPaused** is shot with the pointer on Pause, so its tip ("Starts paused · Step to advance a frame", F2)
  shows.
- I reshot every side-by-side in `docs/status/editor/pass/` after these changes.

**Round 28, step 2 (board pass, continued):**
- **Nothing selected (R3NothingSelected):** the scene's settings are now label/value rows. Each has its label (88
  wide), then a 26-high chip. A colour gets a 14 × 14 swatch inside its chip. The subtitle and the footer wrap
  (`UiCanvas.TextWrap`).
- **Console (R4Console):**
  - each entry has a 20 × 20 icon tile (danger for errors, white .22 for warnings, .12 for the rest);
  - then its text, then where it came from (`Script.cs:line`, the object, or the source);
  - the repeat chip, and the time in mono, 52 wide;
  - the switches come after their labels;
  - Clear has no icon, and the placeholder reads "Filter messages…";
  - the title is bold.
  - The command line under the list stays. It isn't on the board, but checks and people use it.
- **Library (R3Library):**
  - 84 px pictures in tiles with rounded corners (radius 14); 6 columns, 4 with the pane;
  - the "Library" title and the category name are bold.
  - A prefab with nothing to draw no longer gets an empty grey picture: it shows its kind's coloured tile, as on the
    board. Thumbnails are now version thumb-2, so old cached pictures are remade.

**Round 28, step 1 (board pass on the converted Bards Overworld):** I shot every board's state on the Overworld and put
it side by side with its board, the board above and ours below, in `docs/status/editor/pass/*.jpg`. The R10RunTest,
R10RunEdit, R5StopToast, R3*, R4Solid and R7* pictures are after the fixes below; the rest are from before them.

Fixed in this step, most visible first:
- **Glass and control fills were about twice too light.** The UI target is sRGB, so the GPU blends in linear light,
  while the boards blend sRGB values the way CSS does. `ui.hlsl` now does two things:
  - Glass lays its tint in sRGB, with the blur saturated ×1.4. The tint's alpha goes from .50 to .74 over a bright
    scene, where the blur is also dimmed ×.8 (spec §2).
  - A see-through fill's alpha is remapped so it matches the sRGB blend over a Frost panel. Chips, Share, choices and
    hover fills now measure like the board's.
- **Solid panels** use `panelSolid` #1E2422 (Frost theme), not the glass tint made opaque.
- **The world's gizmo and labels no longer draw over the run pill.** The run pill is now drawn after the scene overlay.
- **Selection in the world** (4.8):
  - selected: a 2 px rounded (r10) accent outline with a soft glow, and an accent tag 6 px under it (19 high, 700);
  - hovered: a dashed white outline with a plain label.
- **Transform's Rotation and Scale are always X/Y/Z chips**, as the spec and R3Both show. Before, a Y-only rotation or a
  uniform scale was folded into a single field.
- **Fewer changed-dots.** Transform fields and fields with no known default no longer get the dot. Other fields still
  get it when they differ from the code default.
- **Twisties** are small filled triangles (▸ ▾), not chevrons: hierarchy, scene headers and component headers.
- **Tool pill:**
  - no divider before ▾, which is now 24 wide;
  - the pill sits 16 from the bottom (it was 12).
- **Someone else's field** (4.7): radius 9, a 1.5 px ring over a 20 % fill, and their tab at the top left (12 high).
  `UiCanvas.RoundOutline` is new.
- **Stop's toast:**
  - "**3 changes**" is drawn 700;
  - the strong button's text is 700;
  - a toast lasts 4 s.
- **Brushes:** the brush title is 14/700, and the slider value chips use the mono face.

Still different, most visible first (next steps):
1. **Kettle menu (R4Menu)** is the old design. The board has a project tile with name and asset count, keys at the
   right, rules between groups, a Theme › submenu (250 wide, with the theme list and highlight swatches), and is 280 wide.
2. **Tools in the pill (R4Tools)** is one column 378 wide. The board has two columns 520 wide, `bottom: 112`, small-caps
   groups, and Reset in the footer.
3. **Nothing selected (R3NothingSelected):** our scene settings use the field layout. The board has label/value rows
   (label 88), colour swatches, and wrapped text.
4. **Console (R4Console):**
   - entries have no 20×20 icon tiles and no where column;
   - there is no right pane (exception, buttons, stack);
   - we have an extra command line.
5. **Library tiles** are 70 px and square. The board's are 84 px, radius 14, 6 columns, with coloured thumbnails. The
   scrim behind the library is weak.
6. **Pause before Play (R10StartPaused):** there is no tooltip "Starts paused · Step to advance a frame · F2".
7. **Several selected (R4Multi):**
   - the chips are accent where the board's are grey;
   - the "on only some" list's links overlap the text.
8. **People popover:**
   - "Follow…" is clipped at the right;
   - the buttons are too wide;
   - "You" and "Copy invite link" are not 600/700.
9. **Text weights:**
   - 600 is missing on row and choice labels, Library, and Save play mode edits (we only have 400 or 700);
   - the Library, Console and Prefabs titles are not bold.
10. **Not built yet:**
    - the brush wheel (R7Wheel, hold Tab);
    - the error toast's 22×22 danger tile (R4Error, not shot: a script can't raise a game error yet);
    - R4BrightAdaptive was not shot on its own; the adaptive tint is in.
11. **Small:**
    - inspector and hierarchy scrollbars show;
    - the "spawned" tag cuts names with no ellipsis;
    - the camera list's current row has no fill and rows are 32 high (spec 30);
    - Alt key badges are not mono;
    - the tooltip key cap is not mono 700;
    - the selection box is the renderer's bounds, which on the converted horse covers only part of it.

Where the spec and the boards disagree:
- **Play's width:** the boards draw Play about 86 wide; the spec says three equal thirds (72), which is what we draw.
- **The camera list:** the spec centres it on its button; the board draws it about 65 px right.
- **Terrain in the pill:** it's in the pill per 4.15; the R10 boards were drawn without it.
- **Default tool:** the boards show Select; ours starts on Move.

**Round 27, step 3j (module-sizes):** the module-sizes check failed: Kettle.UI was 215 KB, over its 128 KB budget,
because Go Mono was embedded in it. Go Mono now ships beside the editor as a file, `hosts/Editor/Fonts/GoMono.ttf`, and
`Theme.GoMono()` reads it. I tried embedding it in Kettle.Shell first, but that went over Kettle.Shell's 192 KB budget.
`UiFont` bakes the bold and mono faces only when asked (`LoadSystem(editorFaces: true, mono)`, which only the editor's
Theme does). Without them, Bold, LargeBold and Mono reuse the regular faces with no second bake, so a game's player
atlas is as before. Fast suite: 204 passed, 0 failed.

**Round 27, step 3i (engine's Bards re-check):**
- **Stop's toast:** after Keep it or Keep them, the toast goes away. A toast whose button was used now expires, and
  `Toasts.Latest` skips expired toasts. The editor-live-edit check covers this.
- **Following the game:** when the running game changes scene (Menu → Overworld), the editor opens that scene and
  closes the others, as picking a scene does (`hosts/Editor/Session.cs`). Before, plain `open` kept Menu open beside it.
  editor-converted-project now runs `scenes` after the game loads the yard and expects the yard alone.

**Round 27, step 3h:**
- **New check `editor-spawned`:** a checks-only Bow on Meadow's Oak spawns an Arrow that Arrow Flight moves. The check
  covers the tag, the dashed box following the arrow, "spawned at … by Oak" and Position driven by Arrow Flight. The
  shipped Meadow is unchanged; the Bow and Arrow Flight scripts are in the checks assembly.
- **The inspector opens by itself** when a spawned object is selected. Before, it only showed if already pinned.
- **Edit toasts:** only someone else's edits toast now (a peer's or an agent's), following EditorSpec 4.10's "Edits
  never toast". Script and disk edits no longer do; that was the "Oak · added a component" toast. Undo still says what
  it undid.
- **Mono font:** the mono face is now Go Mono (BSD-3-Clause), embedded in Kettle.UI, so it's the same on every machine.
  The system mono lookup is gone. It's listed in THIRD_PARTY.md, with its licence beside the font. Roboto Mono, which
  the Coordinator suggested, is now OFL in google/fonts, which isn't on our list.
- The picture `docs/status/editor/r10-spawned-arrow.png` was taken again: no toast, Go Mono values.

**Round 27, step 3g:** fixed the dashed box of a spawned object, which was drawn at the scene's idea of its place
(the origin for an id the scene doesn't have). It now follows the running game's own transform. Added the script verb
`live read every S`: a headless script's frames take no real time, so 0 lets a picture show a value moving. Picture:
`docs/status/editor/r10-spawned-arrow.png`. To make it I added a Bow script to a scratch copy of Meadow (not in the
repo); it spawns an Arrow cube with an Arrow Flight script that moves it. The picture shows the tag, the dashed box in
flight, "spawned at 00:00 by Oak", and the gear line "Arrow Flight" under Position.

**Round 27, step 3f:** `UiFont` now bakes three more faces: `TextSize.Bold` and `LargeBold`, from the UI font's own bold
file beside it (segoeui → seguisb/segoeuib, X.ttf → X-Bold.ttf, X-Regular → X-SemiBold/-Bold), and `TextSize.Mono` at the
small size (Consolas, DejaVu Sans Mono, Liberation Mono or Menlo). A face that isn't found falls back to the regular one.
The double-drawn bold is gone. These now use the bold face: the "Scenes" name, section titles, scene headers, the
selected hierarchy row, component titles, the inspector's title and the terrain titles. Numbers and vector chips use
mono. Picture: `docs/status/editor/r10-weights-mono.png` (board above).

**Round 27, step 3e (the Coordinator's review):**
- **Spawned inspector:** Rotation and Scale show X Y Z. The subtitle reads "Prefab · spawned at 01:52 by Bard", from
  engine's `LiveObjectSpawnedAt` and `LiveObjectSpawnedBy` (0399c0a).
- **What drives a field:** a Transform field that the game changes between two reads, and that no person set with
  `now`, gets the gear line naming what drives it, and keeps it while the object stays selected.
- **In the view:** a spawned object that draws nothing it can be boxed by (a particle effect) still gets a small
  dashed box and its tag, at its place.
- **Hierarchy:** spawned rows show their own name only, so it fits beside the tag.
- **Preferences:** the hint lines are gone.
- **both-shells fix (6baa9a3):** the `save edits default on|off` script verb.

Picture: `docs/status/editor/r10-spawned-xyz.png`. I haven't seen the gear line in a picture: no spawned object in
this Overworld view moves while selected.

**Round 27, step 3d:** each vector field is now three single chips, as in EditorSpec 4.6. The axis letter is drawn
inside the chip in its spec colour (#F08A8A, #9BD98A, #8AB8F5) with the number after it; it used to sit on a coloured
badge beside its own field. `Ui.TextField` gained a `lead` (room before the text) for this. Rows no longer light up
under a dragged row. Picture: `docs/status/editor/r10-axis-chips.png` (board left). Not done yet: monospace numbers in
the chips. UiFont has one face, a system font (Segoe UI, DejaVu Sans); the mono values need a second face in the
atlas, which would be the system Consolas or DejaVu Sans Mono, so no new dependency.

**Round 27, step 3c:** Kettle menu › Preferences now opens a small panel, 300 wide and under the kettle like its menu.
It has one setting, Save play mode edits: the switch sets the default each run starts with, and the host saves it as
`savePlayModeEdits`. The spec has no board for a Preferences window, so I kept it minimal (noted here, not in
QUESTIONS). Picture: `docs/status/editor/r10-preferences.png`.

**Round 27, step 3b:** selecting a spawned object while the game runs opens an inspector for it (R10Spawned), built
on engine's `LiveBridge.LiveObject` (c5e44fc). It shows the object's live components and reads them again as the game
moves. The subtitle is "Prefab · spawned", or just "spawned". There's no Save play mode edits box and no Keep. Fields
send `now`. Each component's switch sends `now … enabled`, and there's no remove ×. The name can't be renamed. Still
missing from the subtitle: the time it spawned and who spawned it (the kernel doesn't record them yet). Picture:
`docs/status/editor/r10-spawned-inspector.png` (board above, ours below).

**Round 27, step 3a:** the hierarchy uses the kernel's open scenes (2feb302). + sends `open "p" additive`; − sends
`close "p"`, and if the scene is active it first makes another one active; picking a scene sends `open "p"` and closes
the rest. Every open scene shows its whole tree, and the other scenes' rows fold on their own. A row dragged onto another
scene's row or header sends `move #id to scene "p" [under #id] [at i]`, which undoes in one step. While it drags, the row
dims to .45, a dark chip follows the pointer and a 2 px accent line shows where it will land. A drop inside the same
scene does nothing yet. The check covers the move and its Ctrl Z. Picture: `docs/status/editor/r10-scenes-drag.png`
(board left, ours right).

**Round 27, step 2f:** nothing beside the inspector's title now (the × is gone too; the Delete key still deletes). The
drag-companion filter is gone, since engine's d519fc8 doesn't record a `now` on an object that saves its edits.

**Round 27, step 2e: the tool pill's camera (EditorSpec 4.9, R10Cameras).** Picture: `docs/status/editor/r10-cameras.png`
(board, ours, then looking through Bards' Main Camera in the Editor view).
- An optional tool (off by default; *Tools in the pill* › Always › Camera). It shows camera 17 + chevron 11 between
  dividers before Console.
- Its list (200 wide, centred on it, bottom 62): Free camera, a rule, then the scene's cameras and the running game's
  own, with a check on the current one. Picking one looks through it (the running copy's place and lens). Free camera,
  or moving the view, goes back to flying.

**Round 27, step 2d: spawned objects selectable.** A spawned row selects the running object (`select #id`). In the
world it gets a dashed accent outline with the tag "Name · spawned", from its renderer's box (EditorSpec 4.8). The
inspector doesn't open for a spawned selection yet (R10Spawned: name and "spawned at … by …" only, no toggle).

**Round 27, step 2c: the Scenes window and the hierarchy as one list (EditorSpec 4.1).** Picture:
`docs/status/editor/r10-scenes.png` (R10ScenePick board, ours; R10Scenes board, ours with Menu added, ours with the hover switch).
- **Scenes window** (`FocusChrome.SceneMenu`), 230 wide at left 52, top 56. A row per scene, the open ones first: soft
  fill and − for open scenes, + for the others. Then a rule and New scene. A name goes to its scene alone; + adds it
  alongside; − takes it out, but never the last one.
- **The open scenes are the shell's** (`StudioShell.OpenScenes`, active one included) until the kernel holds a set.
  + loads the scene's doc (`Workspace.Open`) without making it active. Another open scene lists its top objects; a
  click on one makes that scene the active one (where edits go) and selects it.
- **Hierarchy**: the "Hierarchy" header (+), the filter, then a header row per open scene (▾, name, count; a click
  folds it), its objects indented a level, the game's spawned objects after them with a "spawned" tag (no Keep, no
  grey), then *Kept between scenes*. Inactive objects at .45. Under the pointer: a 24 × 14 Active switch at the row's
  end (`active <obj> on|off`).
- Not yet: drag between scenes (needs a kernel move-to-scene); deeper rows of non-active scenes; the dashed outline
  for spawned objects in the world.

**Round 27, step 2b: Save play mode edits per object (engine's 8ea764e), quiet switches.** Picture:
`docs/status/editor/r10-inspector-save-edits.png` (R10RunTest board, ours off, R10RunEdit board, ours on with its tooltip).
- The inspector, running, for an object the scene has: *Save play mode edits* above the name (34 high, radius 11; .08 off,
  accent on; a 24 × 14 switch; tooltip "Save play mode edits · Ctrl L"). Ctrl L flips it for the selection
  (`save edits #id on|off`, so sessions share it). Spawned objects get nothing.
- Every edit picks its verb per object (`LiveBridge.SavesEdits`); data assets, terrain strokes and what you make or delete
  follow the run's start (`RunSavesEditsByDefault`). Stop's offer comes from `LiveBridge.UnkeptLines()`, less the run-only
  halves of drags on objects that saved their edits.
- The default is `StudioShell.SaveEditsByDefault` (editor.json `savePlayModeEdits`, off; the old `liveEdit` is dropped).
  The Preferences window doesn't exist yet, so there is no UI for the default.
- No switch by the inspector's title (the hierarchy's Active switch comes with the hierarchy step).
- Switches are 24 × 14 everywhere, monochrome: track .34 on / .12 off, knob white / .5.
- Checks that run a game and edit it (editor-shell, editor-gizmos, editor-bards-pass, terrain) set `SaveEditsByDefault = true`.

**Round 27 (EditorSpec at 9c21eb9), step 2a: the top of the screen.** Pictures: `docs/status/editor/r10-stopped*.png`,
`r10-keys*.png`, `r10-run-game*.png` (board above, ours below).
- **Run pill** (4.2), top centre, 232 × 83: Pause · Play/Stop · Step as three equal thirds (Stop is an 11 × 11 square, radius
  2.5, and the run's time), a rule, then the choice Editor | Game. Tooltips under it (top 101).
- **Game view** replaces F1's "editor hidden": F4 or the pill's Game; Play goes to Game, Stop back to the Editor; in Game only
  the run pill shows. `StudioShell.Playing` is now `GameView`. F1 is gone; `ViewKeys.F3`/`F4` added (scancodes 60, 61).
- **Pause before Play** (engine's 5b12d43): F2/Pause send `pause`/`resume` stopped too (sessions: `SessionClient.Pause/Resume`);
  **Step** (F3): stopped, arms the pause and plays (the run holds on its first frame); running, `step`.
- **Scene corner**: Kettle ▾ · Scenes ▾ · panel toggle (no search button; Ctrl K stays, no History here).
- **People corner** (4.3b): inspector toggle · people · History · Share. History opens under it at its right edge (top 62);
  Share opens People and sharing.
- **Keys** (4.3): badges on each control's bottom-right, only while Alt is held 0.4 s (`FocusChrome.ShowKeys`, `Key(rect, key)`);
  a choice shows its key on the option it switches to. Scripts: `keys down alt` … `keys up`.
- **Fills**: `FocusChrome.ControlOn` (.2) for choices and pressed toggles.
- **Edits never toast** (4.10): own Do entries are quiet always; the "For this run only" toasts are gone; Stop's toast stays.
  The Live edit switch is gone from the UI; Ctrl L still flips it until the inspector's *Save play mode edits* (engine's API).
- **Tool pill**: View tools take the second row whenever added (4.9); badges P, Q W E R, X, Ctrl, C.
- Toasts sit at the tool pill's top − 16 (bottom 72).
- Next: Scenes window and the hierarchy as one list of open scenes; inspector (no title switch, 24 × 14 switches, Save play
  mode edits); camera tool; spawned outline.

**Round 26: R5/R6 board comparisons: the type's size, value chips, toasts.**
- Root cause of "our type looks smaller than the boards": `UiFont` baked with `stbtt_ScaleForPixelHeight`, so a size meant ascent to descent (1.16 em in DejaVu, 1.21 in Inter). The spec and the boards mean CSS font-size, the em. All our text was 14–17 % small.
  - The bake now converts the em to stb's height.
  - Frost is now the spec's 12 / 14 / 11 (rows, inspector title, labels), with a new theme key `type.small`.
  - Dark moved from 15 / 22 to 13 / 19, so it looks as before.
  - Measured against R6Running: a field label's cap height is 8 px, as on the board; rows are 9 px, as on the board.
- Value chips draw at 11 (Small), per the spec: `TextField` takes a size. "-234.827" no longer clips.
- Toasts (§4.10, R5StopToast):
  - Each toast's kind has its icon: Stop's toast the stop square, For this run only the crossed pen.
  - The toast is 36 high.
  - Its own action (Keep, Keep them) is the strong button: near-white, dark 11 text, 26 high, radius 8.
- Still different from the boards:
  - No bold face (titles and the toast's key words are 700 on the boards).
  - No mono face for numbers.
  - Vector chips use coloured boxes, where the spec puts a coloured letter inside the chip.
  - Transform shows yaw + uniform scale on one row where the board has three XYZ rows (an earlier choice).
  - The runtime list's names clip earlier at the larger size.
- Not a bug: Bards' converted project opens running, so ctrl+p in a script stops it.
- Pictures: docs/status/editor/r6-running-1600.png, r5-stop-toast-1600.png.

**Round 25: editor-icons on Windows.**
- next was red on Windows only: 6672 B in one frame (frame 36 of 100), with no JIT, exceptions or gen-0 collections on the thread. Linux doesn't reproduce it, even with call counting, PGO and on-stack replacement forced.
- Drawing icons is lookups and quads, with no cache that grows. So this reads as a one-off inside the runtime.
- The check now measures a second 100 frames when the first allocates, and fails only if that window allocates too. A per-frame allocation still fails it. A one-off is written in the note.
- Round 7's Paint, Grass and More fixes are held (stashed) until the user has seen those boards. Rounds 5 and 6 are next.

**Round 24: board comparisons (1600 × 900, `--size 1600x900`), round 7 first.**
- R7Scatter and R7Sculpt:
  - The brush row starts at the pill's left, under Library; it was centred.
  - Scatter shows Size and Density, with no Strength or Falloff.
  - The chosen prop tile has a 2 px accent ring.
  - The ring's label names the brush's own choice: "Scatter · oak · 40 m", "Paint · Mud · 8 m". Other brushes keep
    "Raise · 8 m · 0.50".
  - Picture: docs/status/editor/terrain-scatter.png.
- R6Stopped against the rest state: the layout matches (corners, pill, Terrain after Scale).
- What's left is the type. The boards' Inter at 600–700 reads heavier than DejaVu Sans, which is all this Linux box
  has. Spec §1 says to match weight, not face, and the UI font has no bold yet. Section titles get a
  half-pixel double draw for now.
- Board items not built yet: Scatter's Scale range, mixing several props, the placement rules, and prop thumbnails.

**Round 23: round 7's first not-yets; engine's try-bards findings.**
- The ring has its soft white wash inside: .22 out to the hardness, fading to nothing at the edge, smoothstep.
  It's 4 rings × 32 quads, each corner dropped onto the ground, with a new gradient `UiCanvas.FillQuad` (a colour
  per corner). Still 0 B a frame.
- Set height: Alt-click picks the height under the pointer, as Pick does. Alt stays the camera's for drags; the
  Alt-click pick went through AltPick.
- *Strokes go into* has its +, which adds "New layer" (then "New layer 2"…) as the brush's layer. The file has the
  layer from its first stroke.
- Stop while the editor is hidden (F1) brings the editor back. This covers Ctrl P, and someone in the session
  stopping too. Engine's try-bards had been left looking through the stopped Overworld's camera: fog and the pill.
  Checked in editor-live-edit.
- Engine's other finding (stroke toasts "… · Terrain stroke: set to 3 fields") was fixed in round 22.
- editor-terrain-brush adds + New layer (the next stroke lands in it) and Alt-click.
- Still not yet:
  - the Tab wheel;
  - the eye to hide a layer (no kernel verb for a layer's Visible yet);
  - the overlays;
  - prop thumbnails;
  - Scatter's scale range, several props at once, and its rules;
  - Grass's "Cut to";
  - Clone's source.

**Round 22: the Coordinator's queue after the brushes.**
- editor-icons' "drawing icons allocates nothing" runs a frame at a time in `AllocProbe` (render's). A failure now
  names the frames that allocated and what else ran (JIT, exceptions, GCs), for the Mac's 1792 B.
- Terrain strokes read "Terrain · Raise" in toasts and History, not the terrain file's name and "set to 3 fields".
  Set → "Set height", Detail → "Grass". Paint and detail edits read "Terrain · ground layers" and "Terrain · grass
  maps". A run of strokes by the same hand updates one toast, and with Live edit on while running there's none
  (Quiet). editor-terrain-brush checks the words.
- In a shared session, the feed shows a file edit once (net's bards-session: Bo's one Day Cycle edit showed 10 → 18,
  18 → 10, 10 → 18). `Toasts.SessionEcho` skips the session client's bookkeeping, which is the edit taken back while
  it waits for its place ("(waits) …") and pending edits taken off and put back under another's ("(under) …",
  "(over) …"). It also skips this person's own edit coming back in its place ("Bo: …"). Another person's edit still
  toasts. New check `editor-feed-session`.
- `kettle build --steam` was dropped from this lane (engine did it, 4ecda2c).

**Round 21: terrain brushes (EditorSpec 4.15, look round 7; on engine's `k.Terrain`, 9fb4ca4).**
- Terrain is one tool in the pill (T), after Scale past a rule, shown only while the scene has a terrain (a game tool,
  on by default; Rect gave up T). While it's the tool, the brushes fill the pill's second row under it: Raise,
  Lower, Smooth, Flatten, Set height, ▾, then Paint, Scatter, Grass. Local/World and Snap hide.
- ▾ opens More sculpt brushes: Terrace, Roughen, Sharpen, Relax, Grab, Clone, Erode, in two columns. The one picked
  takes the last sculpt slot.
- The inspector shows the brush:
  - the title, and "Terrain brush · builds the ground up";
  - Place · Erase (Scatter) or Grow · Mow (Grass);
  - Size and Strength sliders, white, with value chips;
  - the Falloff curve (smoothstep), which you drag;
  - Set height's height with Pick (click the ground);
  - Paint's ground layers as swatches;
  - Scatter's density and the props from the scene's prop fields;
  - Grass's maps;
  - *Strokes go into*: the file's edit layers with stroke counts. Each brush has its own layer (Landform,
    Finish, Paint, Scatter, Grass), and you click a row to choose another;
  - Show: Slope, Height, Contours (a "not yet" toast).
- The ring is white over a dark edge, with the falloff's start dashed inside and a centre dot; each point is dropped
  onto the terrain. A glass label sits right of the ring ("Raise · 8 m · 0.50"), with the brush's keys as small
  glass chips in a row under it. All of this is drawn with the gizmos, under the panels.
- A drag is one stroke: `k.Terrain.Begin` into the brush's layer, then a dab every quarter radius, then `End`, which
  makes one History entry. With Live edit off while running, the stroke goes to the running game only.
  - Shift inverts (Raise and Lower, Place and Erase, Grow and Mow), and Ctrl smooths.
  - [ and ] resize (new `ViewKeys.BracketLeft/Right`, scancodes 47 and 48 in the editor host).
  - Esc throws the stroke away, then puts the brush down. Q, W, E, R, Move or T put it down too.
  - The camera still flies while a brush is in use.
- 17 icons from the round (raise … check) are copied into the shell's icons; editor-icons passes again.
- The Studio module's budget goes from 224 to 256 KB (240 KB with the brushes).
- Check `editor-terrain-brush` (a 64 m terrain on Meadow). It covers:
  - no Terrain in the pill without a terrain;
  - Terrain after Scale, and the brush row under it;
  - the inspector's Size;
  - a drag raising the ground live, with one entry, one file line and the Landform layer;
  - **0 B over 10 frames of the whole shell frame while stroking** (the ring, the label and the inspector included);
  - ] and the Size slider;
  - Live edit off, which reaches the running game only;
  - More → Terrace taking the slot;
  - Paint's swatches and a paint stroke;
  - Scatter's modes and props;
  - Pick;
  - Move putting the brush down, and T taking it up again.
- Pictures: docs/status/editor/terrain-brush.png, terrain-more.png and terrain-paint.png (the Overworld).
- Not yet:
  - the wash inside the ring;
  - Alt-click to pick (Alt is the camera's);
  - the Tab wheel (R7Wheel);
  - + New layer, and the eye to hide a layer;
  - the overlays;
  - Scatter's scale range, several props at once, and its placement rules;
  - Grass's "Cut to";
  - prop thumbnails (an icon for now) and picture swatches (a ground green);
  - Clone's source (it copies from 2 radii to the left);
  - pressure.

**Round 20: engine's bards-studio-run findings; the Coordinator's toast notes (studio-stopped-offer).**
- Running with Live edit on, your own edits (mouse, shell, command bar) get no toast (`Toasts.Quiet`); the game
  shows them. Others' changes, undo and Stop's offer still toast. Edits in a row by the same hand update one toast;
  at most two show.
- Toasts and History rows: "·" and "→" (no ASCII "-" and "->"); a vector says only the axes that changed, as the
  inspector rounds them: "The Old Oak · position X 148.49 → 99". The UI font bakes curly quotes (the library's
  "0 matching “Horse”" no longer draws "?"). Stop clears the run's "For this run only" toast.
- A library drop lands on the terrain: `SceneCamera.Surface` (static; the editor host sets `TerrainGround.Hit`,
  which marches the pointer's ray over `Terrain.activeTerrains`). The Flower now lands at y 40.2, not 0;
  bards-studio-run checks y > 5. The same ground serves presence pointers.
- The library counts converted `.kmodel` as models, `.mat` as materials and `.mid` as sounds (kernel
  `FileIndex.TypeOf`; told engine).
- The docked (non-Focus) layout has a "Live edit: on/off" button in its top bar. Still Focus only: the asset pane.
- Not found yet: the ~1.5 B a frame on the editor's main thread outside the game frame (engine's item 5).
- Checks: editor-live-edit (no toast with Live on); toast wording in editor-focus, editor-shell, editor-bards-pass,
  shell-locks (editor-shell and editor-bards-pass read toasts' words while running, so they set Quiet = null).

**Round 19: structure edits for this run only; framing by renderer bounds; hierarchy icons; remote cursors.**
- Running with Live edit off, the shell's structure edits (create, place, delete, rename, active, reparent, add,
  remove) go as engine's `now …` (CommandSender.ForNow): the running game only, a quiet "For this run only · …"
  toast (no Keep: Stop's toast offers them with the rest), not in History. Stop's count and Keep them include
  `NowStructure.Lines` first. editor-live-edit: a Lantern made for the run, kept at Stop. The command bar's lines
  go as typed.
- The selection box and F size an object by the running game's `Renderer.localBounds` (SceneCamera.BoxOf) when it
  has them, else by scale as before. Model (most converted Bards objects, the Ruin Wall too) has no bounds yet:
  asked render for Model.OwnBounds; the shell picks it up with no change.
- Hierarchy type icons per §4: directional light → sun, Atmosphere/Fog/Volume/DayNightCycle → sky, AudioSource and
  MusicZone → music, particles → effect, WaterBody → water. The hierarchy filter leads with a search glass
  (TextField's icon).
- Other people's pointers are cursor-remote.svg in their colour with its white edge.
- People and sharing (Coordinator's nits on r17-people): its buttons are as wide as their words, from the left;
  the secondary ones on the theme's button fill; Copy invite link's dark words drawn with weight (dark on white
  blends thin in linear light). Your row says your name with "(you)", or "You" alone when you have no name. The
  panel is there; over the black test grid its glass reads as black. r17-people.png retaken.
- Run-only field edits are remembered by #id (a rename for now can't lose them); none kept for objects deleted
  for now (engine's NowStructure.Deletes).

**Round 18: the SVG icon set (EditorSpec §5).** (`docs/status/editor/icons.png`: each at 24, 16 and 12 pt)
- `Icon` now has one entry per file in docs/editor-look/icons (65: `camera-speed.svg` is `Icon.CameraSpeed`). The
  SVGs are embedded in Kettle.Shell (`shells/Common/Kettle.Shell/Icons/`, copies; editor-icons checks they match).
- `Kettle.UI.UiVectorImage` reads them (path M L H V C S Q T A Z, circle, rect with rx; fill, stroke,
  stroke-width, stroke-dasharray, viewBox), flattens to 0.1 units and bakes 4×4-supersampled coverage (round caps
  and joins as distance to segments; nonzero fills; dashes). `UiFont` bakes them beside its glyphs at 9–20 and 24 pt
  times the UI scale (atlas 1024 at 1x, 2048 at 2x), with the stroke rule clamp(1.3 × 24 / size, 1.8, 2.6);
  `UiCanvas.Sprite` draws one as a tinted quad on whole pixels (the nearest baked size). The remote cursor's white
  edge is a second layer drawn over it. Drawing allocates nothing (checked).
- The line-drawn shapes are gone. Old names went to the nearest file: Cube → Object, Layers → Scene, Clock/Pin →
  History, Globe → SpaceLocalWorld, Frame → FieldOfView, Rect → Scale and Measure → Snap (no file for those two
  tools: guesses), Project → Library. The Kettle menu uses switch-project, build, keyboard, help, quit; the Live
  switch uses live-edit / live-edit-off (no more hand-cut slash). Stop in the run control is a filled square, as on
  the R6 boards (stop.svg's outline reads as a ring at 9 pt).
- Kettle.Shell's size budget went from 160 to 192 KB: the 65 SVGs are 18 KB of it.

**Round 17 (E1c): People and sharing; shared Play/Stop; the session's restart gone; Frost's secondary text.**
(`docs/status/editor/r17-people.png`)
- The avatars always open People and sharing (EditorSpec 4.4; alone too; the dashed + still copies the link): 300
  wide, a row a person (avatar, name over where they are and what they're doing, Editing/Playing at the right;
  clicking someone follows them, goes to their scene or watches an agent), a rule, then Copy invite link (strong),
  Invite by name and Follow….
- Invite by name: a name field; Enter asks the session for a link made for that name (`RequestInvite`, owner only)
  and copies it when it comes ("Link for Bo copied: send it to them"), or toasts the session's refusal. Outside a
  shared session it says not yet. Follow…: the one other person in this scene, else "Click someone above".
- In a shared session Play and Stop go through `SessionClient.PlayGame/StopGame` (net); every member's client runs
  them, and the others' toasts say "Mira stopped Overworld". Check editor-session-play (it replaced
  editor-session-restart). The shell no longer handles the session's restart or back (told net they can go).
- Stop now puts `now file` asset values back (engine wired LiveBridge to Runtime.Play/Stop); editor-live-edit
  asserts it again.
- Frost: `dim` (secondary text) raised to #FFFFFFE0 per EditorSpec §1 (accent and danger already matched).

**Round 16 (round 6 as revised in f1d739a, E1a+E1b): one run control with Live edit on it; keys never on buttons.**
(`docs/status/editor/r16-running.png`, `r16-live-tip.png`, `r16-live-off.png`, `r16-hidden.png`, `r16-stopped.png`)
- The session corner: the inspector toggle, the people, and one blue run control split by thin lines. Stopped:
  Play | Live edit. Running: Pause (Play while paused) | Stop with the run time | Live edit. Live edit is a pen
  (on) or a crossed pen (off, at .8); click or Ctrl L toggles it; saved per person, on by default. No ▾ menu (cut
  the same hour it was built), no switch toasts.
- Keys are never printed on buttons: hovering a run part, the inspector toggle or the avatars shows a tooltip
  under it with the name and a key cap (`FocusChrome.Tip`, drawn last by `DrawTip`).
- Editor hidden: a small pill with the same run control and Editor (eye); F2, Ctrl P, Ctrl L, F1 float under
  each part on their own small glass. No avatars.
- Live edit off: each edit while running toasts "For this run only · Speed 9 → 3 · Keep" (edits in a row update
  the one toast, `Toasts.OfferOnce`); Keep keeps that change. Stop: "Stopped · N changes from this run weren't kept ·
  Keep them". Live edit on: no toast.
- Pause on errors stays in the console and on the error toast (it already was).
- Assets (R5): with Live off while running, a data asset's field typed in the library pane (or its Open large) is
  sent as engine's `now file "path" ADDRESS value`; the pane shows the run's value; Stop's toast counts it and
  "Keep them" sends `file set`. Live on keeps `file set` (the file and the running copy). A prefab's fields in the
  pane still use `file set` either way (`now file` reaches data assets only). Until engine wires LiveBridge.Stop to
  Runtime.Stop, a `now file` value stays in the running copy after Stop (asked of engine).
- Not yet with Live off: hierarchy edits (create, delete, reparent), placing from the library and add/remove
  component still change the scene; they'd need live-only structure edits in the kernel.

**Round 15: no Restart anywhere in the editor.** The docked "All panels" top bar is Stop (Play when stopped),
Pause, Step, From start, Undo, Redo, Save; stopped, it has Play, From start, Undo, Redo, Save. Back to before
and "undo right after a restart" are gone from the shell; a peer's restart in a shared session (net's, until
they delete it) is only a toast now. The shortcuts list says Ctrl P plays or stops and F1 shows or hides the
editor. Check: editor-themes asserts the docked bar.

**Round 14 (fifth round, simplified): one Live edit switch, no Apply, no Restart.**
- One "Live edit" switch under the object's name, shown only while running; editor-wide, saved per person
  in the editor settings (`liveEdit`), on by default. On: your edits while running are `set` (they reach the
  base and, through LiveBridge.Follow, the running game; History records them). Off: they are `now` (the
  running game only) and last until Stop.
- Only your own edits are kept, never what the game did: a typed axis keeps the base's other axes; a drag sets
  the base moved/turned/scaled by your gesture only (not where the game walked it), then the running value.
- Stop with Live edit off: the toast "N changes from this run weren't kept · Keep them" (one begin/end, so one
  undo). The shell tracks which addresses were yours (NowEdits isn't per person).
- All Apply UI is gone (per-value Apply, Apply N, the changes bar). The gear line under a driven value stays;
  folded components show the title and switch only.
- Restart is removed: no button, no Ctrl R, no "Back to before"; Stop then Play does the same. (The docked
  "All panels" top bar, used by scripts, still has Restart and From start: legacy.)
- Fix: windows drawn over the panels (the library, Open large) no longer let clicks through to the inspector
  under them (`Widgets.Covered`); a remove in Open large was toggling the Live edit switch beneath it.
- Checks: editor-live-edit (was editor-start-now), editor-shell, editor-focus, editor-presence, run-and-stop.
- Not yet: assets edited while running following the switch (needs a live-only file edit in the kernel).

**Round 13 (redesign step S3): running or stopped, and the editor shown or hidden, as two switches.**
(`docs/status/editor/r13-stopped.png`, `r13-running.png`, `r13-running-hidden.png`)
- Kernel (new file kernel/Kettle.Kernel/LiveRun.cs, told to engine): `LiveBridge.Running`, `RunSeconds`, `Play` (the
  open scene rebuilt from its base, running), `Stop` (rebuilt from its base and held: Awake and OnEnable have run,
  nothing ticks), `HoldAtStart`. Commands `play` (alone; `play from` as before) and `stop`; `resume` does nothing while
  stopped. A kernel on its own runs from the start (checks, agents, the player), and so does the editor run by a script or headless (scripts written before expect it); the editor in a window opens stopped.
- Studio: Ctrl P plays or stops; F1 hides or shows the editor, running or not (showing it doesn't pause); F2 and
  Ctrl R only while running. Option A in the session corner: stopped, a blue Play alone; running, a blue Stop with
  the run's time (■ 00:02), Restart and Pause before it. The editor hidden: one pill with the time (or Paused /
  Stopped), Pause F2, Restart Ctrl R, Stop Ctrl P, Editor F1.
- On the Overworld: stopped is the scene as it starts (no player yet, Atmosphere's fog not started; trees, grass and
  the caravan draw); Play spawns the offline player and starts the day; Stop puts it all back.
- Not yet: edits while running still change the base (S2/S4, next: they go live-only with Apply); Play and Stop
  aren't shared through the session yet (net); Stop's toast for changes not applied (S5).
- Checks: run-and-stop (kernel: held, nothing ticks, base edits reach it, Play from the base, run time without pauses,
  Stop back to the start, live-only changes gone), editor-shell (Ctrl P, the corner both ways, F1 while running, the
  pill), editor-focus, editor-presence (the corner while running or stopped).

**Round 12 (fifth-round redesign, step S1): folded components show only their title and switch.**
(`docs/status/editor/r12-folded-title-only.png`) The design reversal of 2026-12-20 (docs/EditorLook.md "Apply live
values"; PLAN E1, E3b) replaces Start/Now with Play/Stop and Apply; the plan sent to the Coordinator is S1 folded
cards → S2 strip Start/Now (StartGhost, now/keep rows) → S3 running/stopped in the kernel, Ctrl P / F1 / F2 / Ctrl R
and option A in the session corner → S4 Apply per value, Apply N, N changes with Revert / Apply all → S5 the run's
change list and Stop's toast (with net) → S6 what drives a value (gear line) → S7 assets live until applied.
- S1: the folded card's line of values ("kinds 25 items · instances 17736 items") is gone, in Focus and in the
  docked inspector; its builder and cache with it.
- Parked: F on the Ruin Wall comes in very close (Frame and the selection box size an object by its scale alone;
  the fix is the running game's Renderer.localBounds).
- Check: editor-shell (a folded card is its title alone: under 20 px to the next card).

**Round 11: the library scrolls to the asset it shows.** Round 5's list, item 11 (the rest of it): a click on an
asset field's picture showed the asset's pane, but in "Everything" (hundreds of files in Bards) its tile was usually
off screen, so a designer couldn't see where it lived. Now the library clears its search, and scrolls once to put that
tile in the middle of the view (outlined as chosen); scrolling afterwards is free again.
- Found on the way: with a file shown, the file inspector made its strings every frame (and searched the whole index
  with a lambda): made once per file now. The shell at rest allocates nothing again.
- Check: editor-shell (a file whose tile is off screen in Everything, shown from elsewhere, is on screen; the steady
  frame after it allocates nothing).

**Round 10: a picked tree's box hugs it.** (`docs/status/editor/r10-tree-box-hugs.png`; before: `r9-tree-dragging.png`)
- The Coordinator saw the box round birch 609 reach from the top of the view to the tool pill. Its LOD0 bounds are
  right (4.6 × 9.3 × 4.8 m, × 1.29), but a box's corners near the camera project far wider than the tree. Now the box
  is the screen extent of the mesh's outermost points along 26 directions (found once per kind from its vertices),
  turned, scaled and dragged with the tree: 235 × 485 px where it was ~380 × 590. With no vertices, the bounds box
  as before.
- The kinds' looks are cached per component, not per object (two fields on one object no longer share).
- Check: editor-bards-pass (a spindle-shaped mesh in 4 m bounds: its box is under 0.3 as wide as tall).

**Round 9: a picked tree in the inspector, picked by its look, and followed while dragged.**
(`docs/status/editor/r9-tree-crown-picked.png`, `r9-tree-dragging.png`, `r9-tree-released.png`) The Coordinator's three asks on Round 8.
- The inspector shows the picked tree, not its field's object: "birch 609", "in Props · a placed item of its Scatter
  Field", a Show Props button (lets the tree go), and a Placed item card: its kind, position (x y z), rotation as
  degrees (saved as the item's quaternion) and scale, each typed in as one `set …instances[609].position|rotation|scale`.
  The card's strings are made once per pick and per change, not per frame. × closes it the same as Show Props.
- A tree is picked by its look: its kind's mesh bounds in the running game (trunk and crown, the first LOD of the
  kind's Mesh[]), turned and scaled with the tree; then its first collider, then 1 × 2 × 1 m. A click on a crown far
  from the trunk now picks the tree.
- During a drag the tree follows the pointer: the editor draws the kind's meshes and materials at the dragged place,
  turn and size in the scene view (Graphics.RenderMesh with the scene-view camera, render's new path), one call per
  submesh, nothing allocated. The tree itself stays where it was until release, then one SetItem moves it (one
  undo). A true per-instance override inside ScatterField would need the game's code to know about the editor, which
  Kettle doesn't change; the ghost gives the same picture (in the dragging shot both show: the tree at its old place
  and the dragged one at the handle).
- F with a tree picked frames that tree, not the whole field (17,736 trees: it framed the sky).
- Script verb `drop`: lets go of a `drag … held` (a shot can show a drag under way, then its release).
- Checks: editor-bards-pass (the inspector shows the tree; a rotation typed in degrees saved as a quaternion; scale
  typed; Show Oak lets go; a click 5.5 m up on a crown picks a tree whose live mesh bounds reach 6 m).

**Round 8: a scattered tree picked and moved.** (`docs/status/editor/r8-scatter-tree-picked.png`,
`r8-scatter-tree-moved.png`, `r8-scatter-tree-scaled.png`) Ranked item 3 of the Bards pass, the rest of it.
- A click on one of ScatterField's trees (an item of its `instances` list, not an object) picks that tree: its box
  and "Props · oak 1489" in the view, its field's object selected (the card has the list). The handles move, turn
  and scale that one tree; a click elsewhere or another selection lets it go. Any component whose `instances` is a
  list of items with a `position` works the same; an item's box is its kind's first collider (Unity Bounds), else
  1 × 2 × 1 m. An object nearer than the tree wins.
- Each drag is one `set "Generated World/Props".ScatterField.instances[1489].position (…)`: a new kernel command,
  `SetItem` (kernel/Kettle.Kernel/SetItem.cs, CommandTextItem.cs): the command, its log line and its undo carry the
  item alone (not the 17,736-item list, ~2 MB as JSON); its delta is the field's (old and new list, the other items
  shared), so the live game (ScatterField's OnValidate rebuilds), History, toasts and the session see an ordinary
  field change ("Props · Instances: row 1489 · Position … → …").
- The Start/Now mark no longer says "the game moved it" on Props: a list over 256 items isn't read back from the game
  four times a second (that made 17,736 values each time), and a list compared with the game's copy compares as
  floats and only over the members the game can read back (Unity Bounds it can't).
- A folded card's line says a list by its size and a field in words ("kinds 25 items · instances 17736 items",
  "is kinematic on"), not JSON.
- Not yet: a tree doesn't follow the pointer during a drag (it moves on release); picking tests the tree's collider
  box, so a click on the crown far from the trunk misses.
- Checks: set-item (an item, a member, undo/redo, its log form, refusals), editor-bards-pass (a tree picked, dragged
  alone, its toast, undo).

**Round 7: Play on the Overworld.** (`docs/status/editor/r7-bards-play.png`, `r7-bards-edit-after-play.png`)
- With net bf053bc, Play from the studio on the re-converted Overworld spawns Bards' offline player and the third-person
  camera follows it. Before the fix here, seven of the player's scripts threw at start (ThirdPersonCamera, PlayerController,
  PlayerInventory, MapScreen …): the editor didn't load the project's Unity `.inputactions` as the player host does, and
  its StreamingAssets pointed into the editor's own folder (no SoundFonts). FIXED in the editor's session: both as the
  player does. Now the only warning on Play is "no microphone".
- F1 back to editing shows the player where it stood. The scatter trees, grass and ground detail now show in the editor
  view as soon as the Overworld opens: the live game has a camera again (the offline player's), and its
  beginCameraRendering builds them. Ranked item 3 is so half-solved: they show, but stay unpickable data (a tree is an
  item of ScatterField's `instances`), and a scene with no game camera would still show none.
- Check: editor-converted-project (the editor loads the project's .inputactions).

**Round 6: an asset's lists open large; the session's undo note.** (`docs/status/editor/r6-asset-list-pane.png`,
`r6-asset-list-large.png`, `r6-asset-list-history.png`)
- In the library's pane for a `.asset`, a list or nested class (the Day Cycle's hour looks, `keys`) shows its size and
  Open large. The window is the inspector's (a table for rows: Hour, Look), each commit one `file set` of the whole
  list, so one undo; the window follows the file after undo. Esc goes back to the asset's pane.
- An asset named in a row shows by its name ("Dawn"), and a name typed there finds the project's file of the same
  kind ("Dawn" → Assets/Settings/Atmosphere/Dawn.asset). Toasts and History say "Day Cycle · Keys: row 1 · Look
  Night → Dawn" (History rows of a file set said the command line before; long rows now stop short of their time).
- A shared session's note after your undo over someone's later change ("… · bo had changed it since", net b7bb648)
  is said in the same toast as the local one: the host passes the session's messages to the shown studio.
- Checks: editor-bards-pass (the hour looks: open large, an hour, a look by name, the toast, undo, Esc),
  editor-shell (the session's note).

**Round 5: Bards in the studio.** A scripted editor pass over the converted Bards (Kettle-Games/bards cloned read-only
to `../bards`, converted by `bards-convert` to a scratch folder, nothing of it committed): open the Overworld; select
and move a ruin wall, the caravan and the horse; inspect CrowGuard, DayNightCycle, HorseGait, Atmosphere and its hour
looks; edit Atmosphere on Now and on an hour look and watch the fog and sky; History, undo mine, Restart. There is no
castle-town scene in Bards (only Overworld and Menu; High Keep is a landmark inside the Overworld), so that part ran
on the Overworld. Pictures: `docs/status/editor/r5-bards-*.png` (before/after for the open and the inspector).

What was wrong, ranked for a designer working on Bards (most in the way first):
1. **Opening the Overworld showed nothing.** The view stayed at the origin, far from the game (the world is
   ~40 m up and the caravan ~250 m out). FIXED: a scene opened the first time is looked at where its game starts (its
   camera, else a `*SpawnPoint`/`*Spawner`); each scene's view is kept and given back when it is opened again
   (`StudioStartView`). (`r5-bards-open-before.png` → `r5-bards-open-after.png`)
2. **The editor's ground grid at height 0 drew over everything.** FIXED: a scene with a Terrain has its own ground;
   no grid.
3. **Scatter trees, grass and ground detail are invisible in the editor view**, so a ScatterField tree can't be
   selected or moved. Bards draws them from `RenderPipelineManager.beginCameraRendering`, which the editor's view
   never fires (there is no SceneView camera). NOT FIXED: render lane (the editor view should raise the event with
   a camera of type SceneView). Then a tree is an item of the field's `instances` list, not an object: picking and
   moving one needs a sub-object pick (editor lane, after the render fix).
4. **Hour looks didn't reach the game.** Atmosphere's fog and sky come from the Day Cycle's hour looks (Misty
   Morning, Noon... a `.asset` each), and the library showed only "File" for them. FIXED: the library pane lists an
   asset's fields (scrolling), `set` takes `fields.NAME` on a `.asset` (FileSet), and LiveBridge hands the change to
   the running game (`Runtime.SetAssetField`, every loaded copy): a horizon colour on Noon turns the fog at once,
   undo puts it back. (`r5-bards-profile-pane.png`, `r5-bards-hour-look-live.png`)
5. **Switches Unity saved as 0/1 were number fields**, and the Now mark said "now true" / "the game moved it" for
   values that were the same. FIXED: a bool field shows and sets a switch whatever the file holds; 0/1 equals
   false/true for Now.
6. **Asset fields showed truncated raw paths with an empty picture; a click did nothing; a null showed "null".**
   FIXED: the asset's name, its file icon, a click shows it in the library; a typed name finds the project's file
   ("land" → sounds/land.wav); empty shows "None". (`r5-bards-inspector-before.png` → `-after.png`)
7. **Opening a scene kept the Menu's DontDestroyOnLoad objects** (the Network Manager) in the running game.
   FIXED: opening a scene unloads every runtime scene.
8. **Toasts and History said "nothing ->" and raw field names** ("fogGroundHeight", "Noon.asset"). FIXED: "set to"
   for a field the file hadn't set, names in words, assets without their extension.
9. **"Playing · F1 to edit" stayed after F1.** FIXED (an expired toast that isn't the oldest can still show until
   the older ones age out).
10. **Playing the Overworld directly gives no player**: Bards' OfflinePlayerSpawner stands down because
    `NetworkManager.Singleton` is never null. NOT FIXED: net lane.
11. Smaller, not fixed: the hour looks (the Day Cycle's `keys`) are read-only in the library pane (Open large for an
    asset's lists is next); Frame on the Ruin Wall comes in very close; the Rigidbody card's summary uses raw names
    ("isKinematic on"); the hierarchy shows "spawned while running" objects at edit time (boar visuals...); ~150
    "new file ... added to the index" lines at every start (generated materials missing from kettle.assets.json:
    converter); the library doesn't scroll to or mark the asset it shows.

Slow: nothing a designer would feel. The Overworld (2686 objects) opens in about a second; the editor runs at
~8.3 ms a frame on it (llvmpipe, headless, 300 frames in 2.5 s). Moving, inspecting and History were immediate.
Check: `editor-bards-pass` (a made-up far scene with a Terrain and a spawn point: the view, the grid, the view per
scene; a 0/1 switch; an asset by name; the toast words), `file-set` (`fields.fogEnd` on an hour look, undo, a
refusal). Kernel/runtime additions (told the engine session): `FileSet` dotted addresses into nested objects,
`LiveBridge` asset-field hand-off, `runtime/Kettle.Core/Live/AssetEdits.cs`.

**Round 4: Open large.** (`docs/status/editor/r4-open-large-card.png`, `r4-open-large-list.png`, `r4-open-large-table.png`)
- A field that needs room (a list that isn't a vector, a nested class) shows a summary in its card ("5 items",
  "3 fields") and an Open large button. It opens in the library's wide window in the middle of the screen: a row
  for each item with its own field (a vector typed as "x, y, z", a number, a word, else JSON), an x on each row and
  Add (a copy of the last item) under them. A list of a nested class's rows is a table, a column for each member;
  a nested class is a row for each member. Esc or the close button shuts it (and the library).
- Every commit is one `set` of the whole value (`now` while editing the running game; one `begin`/`end` group with
  several selected), so each change is one undo step and Ctrl Z takes it back. The window follows the inspector's
  model, so another person's or the agent's change shows at once.
- Check: editor-shell (rows, edit, remove, Add, Ctrl Z, a table's cell, Esc; under 512 B a frame while open).
- Follow-up: on/off members are the cards' monochrome switch, number columns narrow fields (120 pt), and toasts and
  History say a list's change in words ("Oak · Stops: Well · Wait 2.5 → 3", "added Mill", "removed row 2") instead of
  JSON (`ListWords`).
- Not yet: a curve's own editor, an object reference picked by dragging into a row, reordering rows by dragging,
  and a list of references or of vectors shown with axis chips.

**Round 4: the highlight colour.** (`docs/status/editor/r4-highlight-menu.png`, `r4-highlight-teal.png`)
- Kettle menu > Theme > Highlight: blue #2270E8 (Frost's own), violet #7C4DEB, pink #D03A70, teal #0B7F6F, rust
  #B4541F; white on each is 4.6:1 or more (`Theme.Highlights`, `Theme.ContrastWithWhite`). The choice replaces the
  theme's accent and selection tint everywhere (Play, the active tool, selection, your avatar), is kept across theme
  changes and is saved in editor.json as `"highlight"`.
- People colours were already the doc's: others pink, teal, then rust, slate, plum, olive (each 4.5:1 or more);
  agents violet. Two of the highlights are also people colours, as the doc lists them; picking one makes you look
  like that person's colour. Noted, not changed.
- Checks: `editor-shell` (each highlight's contrast, teal taking, kept across themes) and `ui-scale` (read back).

**Round 4: Measure without the editor.** (`docs/status/editor/r4-measuring.png`, `r4-measure.png`)
- View group > Measure without the editor (tool "game cost", off in the pill by default), or Ctrl K "Measure
  without the editor". The studio draws nothing for about a second (6 frames to settle, then 60 measured; no glass,
  so the renderer drops its blur too), then a toast: "The game alone: 4.1 ms a frame · with the editor 5.3 ms (the
  editor 1.2 ms)". Frame time is the wall-clock gap between frames, compared with the 60 frames before. Esc stops it.
  Allocation-free (a ring of floats).
- The numbers only mean something in the window: headless script frames skip the GPU unless they take a shot,
  so the screenshot's numbers are not a measurement.
- Check: a block in `editor-shell` (nothing drawn, 0 B a frame, the editor back, the toast).
- Not yet: a Perf workspace to hold it (workspaces aren't built).

**`file set`: the library pane edits assets.** (`docs/status/editor/r4-file-set.png`)
- Kernel (`kernel/Kettle.Kernel/FileSet.cs`): `file set <path> <Obj/Path.Component.field> <value>` for a prefab,
  `file set <path> <key> <value>` for a flat JSON asset (material, profile, data), and `file clear …`. One step in
  History (undo, redo, `undo mine`), shared in sessions as op `file-set`; the file is rewritten in Kettle's format.
  The delta is a file delta keyed on the path, carrying the field and old/new values, so the toast reads
  "lamp.prefab.json - intensity 2 -> 3".
- Studio: the library pane's values are fields; Enter sends `file set`. The "not yet" notes are gone.
- Checks: `file-set` (prefab field, clear, refusals, a material's key) and a block in `editor-shell` (typing in the
  pane, the toast, Ctrl Z).
- Not yet: a running game doesn't pick up a changed prefab or profile until it is placed or restarted.

**Round 4 fixes (the Coordinator's list).**
- Shared sessions: Restart and Back to before go through the session (`SessionClient.Restart` /
  `BackToBeforeRestart`), so nobody's world forks. The studio follows `PlayChanged`: on "restart" its world keeps
  what it was and restarts, and the toast offers Back to before ("Mira restarted meadow …"); on "back" it returns.
  Toast buttons now run a callback (`Toasts.Offer(text, label, Action)`). Check `editor-session-restart`.
- A group's selection box covers all its parts (a pine's trunk and crown, not the empty root's cube at its base):
  `ScreenBox` unions the children. `docs/status/editor/r4-group-box.png`; a block in `editor-shell`.
- On Now the handles sit on the running object, and a drag sends `now` (move, rotate, scale), counted as a change
  for now. `docs/status/editor/r4-now-handles.png`; a block in `editor-start-now`.

**Fix: `undo mine` in replays.** CI's `both-shells` replays recorded shell lines as a script, and `undo mine` found
nothing "yours". Now `undo mine` means the asker's own party: the person at this machine for any of their inputs,
else the same source (`Kernel.SameParty`). Lesson: run the suite with `--slow` before pushing, as CI does.

**Round 4, step 10: solid panels as a theme choice.** (`docs/status/editor/r4-panels-menu.png`, `r4-panels-solid.png`)
- Kettle menu > Theme > Panels: Glass · Solid (shown for a theme with glass). Solid draws the theme's panels
  opaque and asks the renderer for no blur (`Theme.SolidPanels`, `ThemeData.Glassy`); it is kept across theme
  changes and saved in editor.json as `"panelLook": "solid"`. Toasts follow it too, and Dark's square toasts no
  longer ask for the blur.
- Checks: `editor-shell` (Solid: opaque, no backdrop quads; Glass back) and `ui-scale` (the setting reads back).

**Round 4, step 9: Restart with Back to before.** (`docs/status/editor/r4-restart.png`, `r4-back-to-before.png`)
- Kernel: `restart scene|game` first remembers the running world as a bookmark does (`LiveBridge.KeepBefore`,
  `kernel/Kettle.Kernel/LiveRestart.cs`); `back to before` returns to it with the saved edits made since applied
  on top, and uses it up. Only the latest restart is kept. `Jump`'s body became `JumpTo(Bookmark)` and
  `SetBookmark`'s snapshot `Remember()` so both share it.
- Studio: Restart (the session corner, Ctrl R, the kettle menu, the classic bar) shows "Restarted meadow (it was
  at frame 90)" with a **Back to before** button (toasts can now carry a button of their own: `Toasts.Offer`).
  Restart is in the undo list too: Ctrl Z right after a restart, before any change of yours, is Back to before.
- Not yet: a restart by someone else in a shared session doesn't reach your toasts; after `restart game` that
  switches scene, going back restores only scenes that are still loaded.
- Checks: `restart-back-to-before` (kernel) and a block in `editor-start-now` (the toast's button and Ctrl Z).

**Round 4, step 8: undo your own changes.** (`docs/status/editor/r4-undo-mine.png`)
- Kernel: `undo mine` / `redo mine` (`kernel/Kettle.Kernel/UndoMine.cs`; `Kernel` is now `partial`). Yours is
  what the person at this machine made (`Kernel.Yours`: mouse, command bar, VR, shell); an agent's, a script's, a
  peer's or the disk's are not. On top it is a plain undo; under others' later changes it is taken back alone (a
  revert entry, skipped when looking for yours next) and theirs stay. If one of them changed the same thing,
  yours is put back all the same and the answer ends "· the agent had changed it since"; `redo mine` puts back
  what was there (theirs). A new change of yours ends redo.
- Studio: Ctrl Z / Ctrl Shift Z / Ctrl Y, the kettle menu's Undo yours / Redo yours, the classic top bar and the
  History panel use them. The toast reads "Undid: Oak - metallic nothing -> 0.7", then "The agent had changed it
  since · Ctrl Shift Z puts theirs back". In a shared session `undo mine` is the session's per-person undo.
- Script lines for screenshots: `as agent LINE`, `as me LINE`, and `undo mine` / `redo mine` through the studio
  (with its toasts).
- Checks: `undo-mine` (kernel) and a block in `editor-shell` (Ctrl Z past the agent's change, the toast, Ctrl
  Shift Z).

**Round 4, step 7: glass you can always read.** (`docs/status/editor/r4-glass-meadow.png`, `r4-glass-bright.png`)
- Frost's panels sit at a .5 tint (was .64), and the tint rises with the light behind each pixel: `ui.hlsl`'s
  `Readable` lifts the mix of panel and blurred scene to luminance 0.14 or lower, so white text keeps 5:1 over
  anything (5.3:1 at worst over Meadow and over pure white), capped at .9 so the scene still shows. A light panel
  (dark words) keeps its mix at 0.26 or over; a mid-grey tint isn't touched. Over a dark scene the panel keeps
  its own tint exactly.
- Simplification: it adapts per pixel from the quarter-res blur rather than per panel, and there is no 0.25 s
  easing: the blur is wide and smooth, so the tint changes gently across a panel, and it follows the scene as fast
  as the scene changes. Per-panel easing would need the shader to know the panel and keep state; not yet.
- Check `editor-glass-readable`: Frost's tint over Meadow, a white scene (4.5:1 to 7:1: it rises as far as it
  must and no further) and a dark one (the plain mix).

**Round 4, step 6: the tool pill's second row.** (`docs/status/editor/r4-pill-second-row.png`, `r4-pill-tools.png`)
- The pill has a maximum width of 520 pt (`FocusChrome.PillMaxW`). Past it, the tools after Transform's (View, From
  this game) go to a second row above the first. The pill grows taller, not wider; toasts sit above it whatever its
  height.
- **The View group** is off by default and added from Tools in the pill:
  - Colliders draws every collider in the world in green: boxes, spheres as three rings, capsules as rings and sides.
  - Gizmos shows or hides the editor's marks in the world (the ground grid for now).
  - Camera speed shows "6 m/s" and steps 1, 3, 6, 12, 24, 48.
  - Field of view shows "50°" and steps 35, 50, 70, 90. `SceneCamera.Fov` is now per camera, not a constant.
  - Navmesh and Wireframe say "not yet": there's no navmesh, and the renderer has no wireframe mode.
- Tools in the pill fits its rows above the pill: 34 pt each, down to 26 when there are many.
- Check: the `editor-shell` second-row block switches the View group on, then checks that it goes to a second row
  within 520 pt, then Colliders, Camera speed, Field of view and Gizmos. It also checks under 512 B a frame with the
  colliders drawn, and that Reset gives one row again.
- Not yet: the game's own gizmos (`OnDrawGizmos`); the runtime's Gizmos calls are still no-ops.

**Round 4, step 5: Start and Now.** (`docs/status/editor/r4-start-now.png`, `r4-for-now.png`)
- **Kernel addition** (its own file, `kernel/Kettle.Kernel/LiveNow.cs`, plus two `case` lines in `CommandText.Run`, its
  help, and `LiveBridge` made partial):
  - `now <obj>.<Type>.<field> <value>` writes the running game only. It's a Playback entry, not History. It's counted
    in `LiveBridge.NowEdits` and gone at Restart (a new live scene).
  - `keep <obj>.<Type>.<field>` makes the running value the Start. `keep <obj>` keeps every value the game moved, as one
    step. `keep #id` makes a spawned object a scene object with its values now.
  - Check: `start-and-now`.
- **The inspector.** It marks each value the game has taken over with a gear, what drives it and "now 6.8, 0, 2" in the
  field's label row.
  - The driver is Physics with a rigidbody, the Animator with one, else the object's first script that runs each frame
    ("Trot"). A script's own field names that script.
  - When Start and Now differ, a Start | Now switch shows under the header.
  - On Now the fields show the running values, and an edit is sent as `now` (Reset on a field sends `reset`).
  - A value changed for now gets a dashed outline and "for now 0.8". The bar counts them ("1 change for now") with
    *Keep as start*.
- **In the world.** The selection's Start is a ghost: the box filled in the highlight, labelled "start", with the
  handles on it as before. A dotted line runs to the running object, outlined dashed and labelled "now".
- **Objects the game spawned** are listed in the scene panel under "SPAWNED WHILE RUNNING": grey, tagged *runtime*,
  with *Keep* (`keep #id`).
- What the game moved is refreshed four times a second while the game runs, or when it's stepped, not per frame.
- Check: `editor-start-now` covers no switch while equal, the Walker-driven position, Now editing the running game
  only, the count, Keep as start as one step, and a spawned spark listed runtime then kept.
- Not yet / simplified:
  - On Now the move handles stay on the Start ghost; the spec moves them to the live object.
  - The ghost is the selection's box, not a silhouette.
  - Now changes aren't in the activity feed: they're Playback entries in the kernel's feed.
  - Selecting a runtime row does nothing yet. Keep is on the row only, not in the inspector.
- The Studio shell's assembly budget went from 160 KB to 224 KB. Round 4's library, console and Start and Now
  brought it to 168 KB, and the round's rest is still to come.

**Round 4, step 4: the console.** (`docs/status/editor/r4-console.png`, `r4-console-toast.png`)
- **In the tool pill.** A console button (C) sits before ▾, with a red count of errors since the last look.
  - It's in Tools in the pill under a new group, ALWAYS, so it can be switched off, but it's on by default.
- **The error toast.** A script's fault while running shows one toast above the pill: "NullReferenceException in
  HorseGait.Update · line 7 · Oak", with Open and Pause on errors.
  - The fault is parsed from the runtime's "… threw in …" line and the stack line after it.
  - A repeat of the same error counts on the button but makes no new toast.
- **The window** is an overlay like the library, and Esc closes it. It has:
  - On the left, kinds (Everything, Errors, Warnings, Messages, Changes) and sources (This game, Engine, Agents,
    People), each with a count.
  - At the top, search, Pause on errors, Group repeats ("2×") and Clear.
  - In the middle, the lines (newest at the bottom), with the command field under them.
  - On the right, the chosen line: the message in full and the stack with the game's frames first and the engine's
    folded. Then *Open HorseGait.cs:7*, *Select Oak* (selects the object by name and closes the window) and *Ask the
    agent*.
- **Where lines come from.**
  - Changes come from the kernel's feed: an agent's land under Agents, a person's or a kcmd script's under People.
  - Script faults and the compiler's warnings on the game's scripts are This game; the rest is Engine.
  - A fault is logged as a warning (the game keeps running) but shown as an error.
- Pause on errors pauses a running game on the next fault. Opening the window clears the count. `!console` now opens
  the window.
- 0 allocations a frame at rest. The window open costs under 512 B a frame: ids, counts and fitted text are made when
  they change.
- Not yet:
  - Open (there's no code editor) and Ask the agent both say "not yet".
  - Errors in the activity feed.
  - Lines logged before the shell starts aren't in the window.
- Check: the `editor-shell` console block covers the button's place, the count, the toast and its summary, repeats,
  C, the Errors filter, choosing a line, Group repeats, Select, Pause on errors, the steady frame, Clear and Esc.

**Round 4, step 3: the kettle menu.** (`docs/status/editor/r4-kettle-menu.png`, `r4-shortcuts.png`)
- The kettle button opens a menu under it. At the top are the project's name and its size (files and bytes, counted
  when the menu opens).
- Rows: Switch project…, Project settings, Build and publish… and Preferences, then the Theme chips (Frost or
  Solid dark, applied at once and saved to `editor.json` by the host), Keyboard shortcuts, Help and docs, and Quit with
  its Ctrl Q chip.
- Keyboard shortcuts opens a window that lists the editor's keys. Esc or its close button shuts it, and the view
  takes no keys while it is open.
- Quit and Ctrl Q ask the host to stop its loop. Invite's link now goes to the real clipboard.
- Not yet: Switch project, Project settings, Build and publish, Preferences and Help each say "not yet".
- Check: the `editor-shell` kettle-menu block covers the row order, both themes, the shortcuts window with Esc, and
  Quit with Ctrl Q.

**Round 4, steps 1 and 2: labels above values; several selected.**
- **Labels above values.** Each field is a small label with its value across the inspector's width under it.
  - Two short fields (a number, a switch, a short word, Rotation and Scale as one number) share a line, each half the
    width.
  - A vector is three chips, each with its X/Y/Z letter in the axis colour.
  - A long field name gets the whole line (no more cutting at 16 characters).
  - The changed dot sits before the label. Someone else editing lights the whole block, with their name on a tab at
    its top right.
  - The scene's own settings (nothing selected) use the same layout.
  - *Open large* for long lists and nested classes isn't done yet: the inspector shows them inline as before.
- **Several selected:**
  - The hierarchy's rows are all blue, and every selected object is outlined in the world. The handles stay on the
    first.
  - The inspector's header says "3 objects", then "2 Lamp, 1 Oak", then a chip per object. A chip narrows the
    selection to that object.
  - It shows only the components they all have.
  - A value that differs shows —. Per axis for vectors, so a shared Y shows while X and Z show —.
  - Typing a value sets it on all of them as one undo step (`begin … end`). A vector's single axis keeps each
    object's other two. Rotation's Y and a uniform Scale work the same way.
  - The card switch turns the component on or off on all of them. There's no remove while several are selected.
  - Components on only some are listed under "ON ONLY SOME" ("Shape · on 1 of 3") with *select only those*.
  - Shift-click in the world or the hierarchy adds an object to the selection, or takes it out.
- **Checks:** editor-shell covers the half-width pairs and the vector chips; and for several selected, the chips,
  common components only, one step for all three, one undo, narrowing, *select only those*, and Shift-click.
- **Screenshots:** docs/status/editor/r4-labels-above.png and r4-several-selected.png.

**Round 3, step 5: presence on the new layout, through the session's own presence.**
- **Your presence goes out through `SessionClient.Present`'s own members:** pointer, editing, scene, mode
  (play/edit) and doing. "camera" now holds only the view (pivot, yaw, pitch, distance).
- **Others' presence** is read from those members. An older editor's, with everything inside "camera", is still
  read. An agent may name the component it edits by its type ("Transform"); the shell finds it on the object.
- **An agent's area** comes from Present's `area`: object IDs, or a box `{min, max}` in the world. The area is
  dashed round them in its colour, with its bar ("Agent · scattering flowers 62% · Stop"). With no area it
  falls back to what the agent has selected.
- **Stop** in an agent's bar sends `stop` for owners: the agent is sent away and its invite revoked. For others
  it says "not yet".
- **History names people** by the session's `MadeBy` when it knows them, then by the label as before.
- **Invite (an owner with no link yet)** asks the session for one (`RequestInvite`). The link is copied when it
  comes, and People.Link follows the session's newest invite link.
- **Four faces sit slightly smaller** in the session corner, so there's still a gap before Pause.
- **Checks:** editor-presence covers Present's own members, editing by type, mode, a box area, an ID area, and
  Stop.
- **Screenshot:** docs/status/editor/r3-together.png (Mira, Tomás and an agent with the scene panel and the
  inspector open).

**Round 3, step 4: the library.**
- **P (or the pill's Library)** opens a large window over the middle of the game, with the game dimmed behind it.
  Esc or its × closes it.
- **The top row** has search ("Search everything in Meadow...", narrowing as you type), grid or list, New and Import.
  New and Import say "not yet".
- **The left column** lists the categories with counts: Everything, Prefabs, Models, Materials, Profiles (the
  project's .json data), Sounds and music, Scripts, Scenes. Under them are the project's top folders.
- **The middle** shows the assets as tiles with their picture (prefabs, models, materials and textures) or a
  coloured tile with the kind's icon. Under each: its name and how often it's used, most used first.
  - A prefab counts as used by the objects in the open scene named after it (Pine, Pine2 …).
  - Other kinds show their kind. Counting their uses means reading every scene, which is too slow to do for each
    tile.
- **Clicking an asset** opens its pane on the right:
  - Its name, its kind and where it lives.
  - For a prefab: "Used by N in meadow" with chips that select those objects, and a Place button.
  - Its fields, read from the file. They're read-only for now (see Questions).
  - A scene's pane has Open.
- **Dragging a prefab's tile** into the world places it:
  - The library steps aside.
  - A bar at the top says "Placing Rock from the library · release to drop [Esc] cancels".
  - The tile follows the pointer, with a dashed ring on the ground and a readout of where it lands ("Rock · 1.5, 0,
    0.3").
  - Release sends `place "…" in World at (…)` and selects the new object. Esc brings the library back.
- **The console, Changes and History** (from search) still open in the old tabbed panel in the same place. Round 4
  moves the console into the tool pill.
- **The editor's `drag … held`** keeps the button down, so a shot can show a drag under way.
- **Checks:** editor-shell covers the categories, folders, search, the pane and its chips, list view, drag to place,
  Esc while placing, and 0 B a frame with the library and a pane open.
- **Screenshots:** docs/status/editor/r3-library.png, r3-library-edit.png and r3-placing.png.

**Round 3, steps 2 and 3: the scene panel and the inspector; with round 4's quick corrections.**
- **The scene panel** (H) has these sections:
  - **Scenes** with + (New scene). It lists the build's scenes and the others open in the workspace, each with its
    object count when it's loaded. Unloaded scenes show no count; reading a 20k-object file only to count it isn't
    worth it.
  - **Hierarchy** with + (the add menu), a "Filter..." field, and the tree in 28-point rows. Rows have ▸/▾ and an
    icon for what the object is (light, camera, sound, shape, a folder for a bare group). The selected row is
    blue.
  - **Kept between scenes** at the bottom, read from the running game's DontDestroyOnLoad scene. It shows only when
    that scene has something in it.
- **The inspector** (I, or a selection) is laid out as follows:
  - The header has the name (click it to rename), × (delete) and the object's switch (`active … on|off`). Under the
    name: "Bard.prefab · scene › parent".
  - Transform shows Position (three numbers), Rotation and Scale. Rotation and Scale are a single number while they
    can be (a turn about Y only; a uniform scale).
  - Each other component is a card: ▸/▾, its name in words ("Player Movement"), and a monochrome switch. × appears
    when the pointer is over the header. A folded card shows its one-line summary.
  - Fields have their names in words, a blue dot when changed, and monochrome switches for true/false fields.
  - **+ Add component** is at the bottom.
- **Someone editing a value:** the whole row is lit in their colour, with their name on a small tab at its top left.
- **Nothing selected:** the scene's name and "Nothing selected · the scene's own settings". It shows what holds them
  in the scene: the sun (the first directional Light: colour, intensity), a Sky, the Fog component (colour, start,
  end, density) and the music (a looping AudioSource: clip, volume). Under them: "Click something in the world, or
  press Ctrl K". Gravity isn't scene data here, so it isn't shown.
- **Round 4's doc (next 0a3bef5) changed a few round-3 decisions, now followed:**
  - The highlight is #2270E8.
  - People are pink #D03A70, teal #0B7F6F and more, each 4.5:1 with white; agents are violet #7C4DEB.
  - Errors are #D93A3F.
  - **F1** is the Play/Edit key again (the ~ binding is gone), and the Edit chip in Play reads F1.
  - The familiar names are back: Rotation, Scale, Add component.
- Still label-beside-value: round 4's "labels above values" and the rest of round 4 come after round 3's library and
  presence steps, unless told otherwise.
- Checks: `editor-shell` now also drives the round-3 inspector: the switch, Scale as one number, folding, Add
  component, and the scene's settings with nothing selected. Screenshots: docs/status/editor/r3-scene-panel.png,
  r3-inspector.png and r3-nothing-selected.png (the r3-* shots were retaken in the new colours).

**Round 3 of the shell, step 1: the corners, the tool pill and Play's pill (no green).**
- **Two anchored corners replace the mode pill and the edge tabs.** Both are 256 wide, 12 from the edges, with a
  48-high header.
  - The scene corner (top left) holds the Kettle menu, the scene's name ▾ (the scene list), search, History and its
    toggle. H or the toggle grows it down into the scene panel, with the hierarchy and its + inside.
  - The session corner (top right) holds its toggle, the faces (you in blue, and a dashed invite circle while you're
    alone), Pause, Restart and a blue Play. I, the toggle or a selection grows it into the inspector.
- **The tool pill:** Library (P) first, then Select, Move, Rotate and Scale, with the active tool in blue. Local/World
  and Snap appear with a selection. ▾ opens *Tools in the pill*.
- **Library** for now is the old project window, centred over the game with the game dimmed behind it; Esc closes it.
  The round-3 tiles and editing come in a later step.
- **Play:** F1 toggles it (step 1 briefly used the key left of 1; round 4 went back to F1). In Play only the session
  corner stays, as one compact pill: faces, ▶ Playing, Pause [F2], Restart [Ctrl R] and a white Edit [F1]. The pill
  is always shown; it no longer slides in at the top.
- **No green.** The frost accent is the one highlight (#0D99FF then; #2270E8 since round 4). It's used for you, Play, the active tool, the
  selection and the library button. Switches are monochrome (on: a near-white track with a dark knob; off: a faint
  outlined track). Peer toasts, checkpoints and "OK" answers are white. Avatars and name tags have white text.
- **The UI font has a third size, `TextSize.Small`** (normal × 0.77, 10 pt in Frost). Avatar initials and key chips
  use it.
- New icons: Kettle, PanelLeft, PanelRight, Library, Grid and List.
- The checks `editor-shell`, `editor-focus` and `editor-presence` were rewritten for the corners. Screenshots:
  docs/status/editor/r3-rest.png, r3-both.png, r3-library.png, r3-play.png and r3-together.png.
- Next: the scene panel (Scenes with counts, "Kept between scenes"), the inspector's round-3 cards, the library
  overlay, then presence on the new layout.

**History: Restore as one change, and the past in the preview.**
- **The kernel now has `restore #seq` and `restore "name"`** (kernel/Kettle.Kernel/Restore.cs, `TimeTravel`). Each
  makes the open scene what it was just after that entry. It's one new undoable entry, labelled `restored to "name"`
  or `restored to #12 (14:02, …)`, built with `SceneDiff.Apply`.
  - In a session it's an ordinary edit by whoever restored. Others' edits in between are taken back too, and their
    undo is untouched. Check `restore-live` covers this with two peers.
  - `TimeTravel.ViewAt(k, seq)` gives a copy of the scene at #seq. It takes back the later entries in the workspace
    for a moment, then puts them back; nothing reaches the feed, the game or the history.
  - Every `Entry` now keeps `Reverse`, the command that takes back its own effect, captured when it applied. This is
    unlike `Inverse`, which undo and redo recapture.
  - A later change that touched files stops a restore (refused, with why).
  - Check `restore` covers views and restores to a checkpoint, to #seq, past a restore, and undo and redo.
- **History's Restore** sends `restore`, and History shows "You restored to …". It no longer sends undos or `back`.
- **Choosing a row** shows the past: the copper outlines of what changed, plus a dashed ghost where each object was,
  with a line to where it is now.

**The new editor shell, step 4: presence.**
- **Shown only when someone else is here.** It reads the kernel's session (`SessionClient.People` and `.Presence`).
  Checks and screenshot scripts can also add people by hand: the kcmd verb is `person NAME [agent] [select …] [at x y z]
  [doing "…"] [editing PATH.Component.field] [progress n]`.
- **The people pill (top right):** up to four avatars and the count, then Invite. Clicking the avatars opens *In this
  session*:
  - Each person has a mode chip (Edit or Play) and a line saying where they are and what they're doing.
  - Each row's button is Follow (same scene), Go to (another scene) or Watch (an agent).
  - The footer has the link line and Copy link. Invite links aren't built yet: Invite shows "not yet" until a host
    sets `People.Link`.
- **In the world:**
  - Each person's selection is outlined in their colour, with a tag such as "Horse · Mira". Yours reads "Oak · you"
    when others are here.
  - Each person's pointer shows as an arrow with "Mira · moving".
  - An agent's area (whatever it has selected) is dashed blue, with a bar "Agent · scattering flowers 62%" and Stop.
    Stop shows "not yet".
- **In the panels:**
  - Hierarchy rows show the avatar of whoever else has that object selected.
  - The inspector rings a value someone is editing in their colour, with their name and a pencil, and puts their
    avatar on the component's header.
- **Follow:**
  - Your camera takes theirs.
  - "Following Mira's view · Stop Esc" shows under the mode pill, and the screen's edge turns their colour.
  - Esc, Stop or moving your own camera ends it.
- **Their changes:**
  - A note at the bottom left: "Mira moved Oak 5 m" with Put back (`revert #n`).
  - History names peers ("Mira moved Oak…"), using the "name: " their entries carry.
- **Your presence goes out** at most ten times a second, and only when something changed. It carries your
  selection, camera, pointer, what you're doing ("moving", "rotating", "editing"), the field you're editing, Play or
  Edit, and the scene.
- Kettle.Shell's size budget went from 128 to 160 KB for the new shell (it was 137 KB).
- Check `editor-presence` runs a real three-person session (MemoryWire, one an agent) and drives all of the above.
- Screenshots: [together](../docs/status/editor/shell-together.png), [people](../docs/status/editor/shell-people.png),
  [follow](../docs/status/editor/shell-follow.png).

![Together](../docs/status/editor/shell-together.png)

**The new editor shell, step 3: History, with nothing to save.**
- The clock beside search opens *History · scene*, newest first under TODAY, YESTERDAY or a date.
  - Each row says who did it and what: "You moved Oak 2 m", "You changed color #6B4A2B → #D98A4E" with "Oak › Shape"
    under it, "Agent added Rock", and when ("just now", "6 min", "18:02"). Rows come from the kernel's own history
    timeline; undone and reverted steps drop out.
  - People are You (copper), Agent (blue), Someone (a peer, until the net lane's names arrive) and A file (changes
    read from disk). Each has an avatar.
  - Earlier days fold into one row: "You and 1 other made 86 changes".
- **Name this version** becomes a field; Enter sends `checkpoint "name"`. A named version shows as a band ("named by
  you · 20 min").
- **Choosing a row** outlines in copper what has changed since then, and the foot says "Restore takes back N
  changes". **Restore** sends `back "name"` for a named version, otherwise that many `undo`s. A click elsewhere
  closes History and the preview.
- Check `editor-shell` names a version, moves and scales the Oak as you and as the agent, reads the rows, chooses
  the version, restores the Oak to (3, 0, 2), and folds yesterday into a day row.
- The UI font now has › as well.

![History](../docs/status/editor/shell-history.png)

**The new editor shell, step 2: Tools in the pill, and adding objects.**
- **The tool pill's +** opens *Tools in the pill* above it.
  - Groups: Transform (Select, Move, Rotate, Scale, Rect), With a selection (Local/World, Snap), View (Frame
    selection, Measure) and From this game. A host adds its own tools there with `PillTools(gameTools)`; the
    studio's `GameTool` event fires when one is chosen. Meadow has none.
  - Each tool has its key and a switch. Drag the dotted handle to reorder within a group. Reset restores the default.
  - The choice is kept in editor.json, under `"pill": {"default": [...]}`, as ids in order with "-" before one that's
    off. There is one workspace ("default") until workspaces exist.
  - Rect and Measure aren't built yet: choosing either shows "not yet" and logs a `not yet:` line. Frame selection
    frames the selection.
- **The hierarchy's +** (also Ctrl Shift N) opens the add menu beside the hierarchy.
  - It starts with a filter and says where the object goes ("Adds inside Oak, in front of the camera").
  - Basic: Empty, Cube, Sphere, Plane, Light, Camera, Sound. These are Shape, Light, Camera and AudioSource
    components.
  - From this project: the three prefabs used most in the scene (an object named like the prefab counts as a use),
    then *All N prefabs…*, which opens the project window at their folder.
  - The new object goes inside the selection, where the view's centre meets the ground (or 6 m ahead), and is
    selected. Up, Down and Enter work as in search.
- A press that closes a menu does nothing else, so it no longer deselects. A focused empty field shows its hint.
- Screenshots: [tools](../docs/status/editor/shell-tools.png), [add](../docs/status/editor/shell-add.png).

**The new editor shell, step 1 (docs/EditorLook.md "The shell (decided 2026-12-19)").** The studio's focus mode now
has the mockups' resting layout. Check `editor-shell` lays it out at 1280 × 720 against the boards and drives it.

![At rest](../docs/status/editor/shell-rest.png)

- **Top left:** the scene selector (the open scene's name and ▾) with search and History.
  - The scene list has a filter, then the build list, then the project's other scenes, then *New scene…*. New scene
    writes an empty `scenes/New scene.scene.json` with `file create` and opens it.
  - Search (Ctrl K) is the command bar's new home. Results come in three groups: objects in this scene (Enter
    selects and frames), assets (scenes open, other files show in the project window) and Do (pause, restart, from
    start, undo, the panels, top-down…). Words with a space run as a command. Up and Down move the pick.
  - History opens the existing History panel for now; the no-saving redesign (named versions, preview, Restore) is
    a later step.
- **Top centre:** the mode pill: Play | Edit, Pause (F2), Restart (Ctrl R, restarts the scene). Play shows only the
  game through its own camera. The mode pill slides back while the pointer is at the top, and F1 returns to Edit.
- **Bottom centre:** the tool pill: Select (Q, picking without handles), Move (W), Rotate (E), Scale (R) and +.
  Local/World (X) and Snap join it while something is selected.
  - Local turns the handles to the selection's own axes.
  - Snap moves in quarter metres, turns in 15° and scales in tenths, as Ctrl held does.
  - The + menu (Tools in the pill) is a later step.
- **Edges:** the panels' tabs (Hierarchy left, Inspector right, Project bottom left), each with an icon, its name
  turned on its side and a chevron pointing in. H, I and P toggle them. An open panel has a chevron in its header
  back to its edge, and its tab goes away.
  - The inspector still slides in on a selection; its chevron puts it away until the next selection.
  - The project window docks along the bottom; the hierarchy and inspector stop above it and the tool pill moves up
    to sit above it.
- **Hints** at the bottom right: "right-drag look · WASD fly · F frame", "F1 back to play".
- Gone from focus mode: the Live dot, the command field, Save, Undo/Redo and the panel switches in the pill.
- **New pieces underneath:**
  - Icons drawn as strokes (`Icons.cs`, ours).
  - Turned text (`UiCanvas.TextTurned`).
  - The UI font now bakes Latin-1 and … → ← — • as well as ASCII. "·" used to draw as "?".
  - `Widgets.Focus`/`Draft` (search as you type; a field focused by a click doesn't commit on that same press).
  - Panels with their own radius.
  - New view keys: H I P K N X T F1 F2. The window reads them by scancode; `hotkey ctrl+k` in a script taps them.
- **Allocations:** a steady frame at rest is 0 B. It used to be 32 B: the pick list's `TrueForAll(id => …)` made a
  closure on every call, in both shells. That is now a loop.
- **Size:** Kettle.Shell grew to 107 KB, so its budget went from 96 to 128 KB.
- The level shell still has the old top pill; the new shell is the studio's (the editor's) for now.

Screenshots: [selected](../docs/status/editor/shell-selected.png), [panels](../docs/status/editor/shell-panels.png),
[scenes](../docs/status/editor/shell-scenes.png), [search](../docs/status/editor/shell-search.png),
[play](../docs/status/editor/shell-play.png).

**Component on/off switch.** Every inspector card but Transform has a switch before its name (Unity's tick).
Switching it off sends `set <obj>.<Comp>.enabled false`; switching it on sends `clear <obj>.<Comp>.enabled`, since a
missing key means on, so the file stays clean. An off component's name is dimmed, and its folded summary starts with
"off". `enabled` is never shown as a field row. The `editor-inspector` check covers it.

**A scene the size of a real game.** Check `editor-big-scene` writes a 3,032-object scene (30 areas × 10 blocks
× 9 props, three deep, each prop with a Shape, a Collider and a script-like component) and opens it in both shells.
- Studio hierarchy:
  - It keeps a flat list of the open rows, rebuilt only when the scene, the fold state or the search changes. Only
    the rows on screen are drawn, so thousands of rows cost what a screenful does.
  - Scenes over 300 objects start folded, as Unity's does; smaller ones start open as before.
  - Selecting an object (in the view, by command, or from another client) opens its parents and scrolls its row into
    view.
  - A search field finds objects by name across the whole scene, showing each one's parent path on the right.
- Picking: every object's world place and size is worked out once per change to the scene, not every frame. The hover
  pick over 3,000 objects went from about 10 ms to under 0.1 ms. Lock outlines now come from the session's lock list,
  so the shell no longer asks every object.
- Inspector: its model (addresses, widget ids, formatted values, summaries) is built when the selection or the scene
  changes, and a frame only draws it. The studio frame went from 46 KB a frame to under 0.5 KB with all panels, and
  0–0.1 KB in focus mode.
- Project window and level shell: their file, prefab and pick lists are cached the same way.
- Measured at 3,032 objects (the shell's own frame: layout, hover pick, drawing into the canvas): level 0.25–0.41 ms
  and 0.2–2.6 KB a frame; studio 0.26–0.71 ms and 0–0.4 KB a frame. The check's budget is 8 ms and 4 KB per frame for
  every shell and panel mode, idle and with a selection. The check also covers the hierarchy starting folded, the
  selection being revealed, searching for "Prop 5" (300 found, click one to select it) and picking a prop in the view.

**Thumbnails in the project window.** The studio's project window shows a folder's files as tiles, and each
model, material, texture and prefab has a picture. The level shell's prefab buttons show the same pictures.
- Each picture is made once, off-screen. A 128-pixel renderer of its own draws a private stage scene: a sun, a grey
  backdrop and the asset at a three-quarter view, framed to its bounds. It runs in its own runtime, so no game code
  or script sees it; a prefab keeps only its Transform, Shape and Model components. A material is drawn on a sphere,
  using its color, metallic, roughness or smoothness, and emissive keys. A texture is the image fitted into the
  square. One picture is made a frame, when it is first asked for.
- Pictures are cached on disk in `.kettle/cache/thumbs/` under a hash of the file's bytes (plus a version), so the
  next session reads them back and draws nothing. Editing a file makes its picture again; a file touched with the
  same bytes doesn't. The window watches the project folder for changes.
- They are drawn from a colour atlas in the UI overlay (8×8 tiles of 128 px, the least recently shown tile reused).
  `ui.hlsl` samples it for any quad whose u is 2 or more; everything else draws as before. The SPIR-V was re-cooked
  with `kettle shaders`. Showing a made picture allocates nothing.
- Shots: `docs/status/editor/studio-thumbnails.png`, `docs/status/editor/level-thumbnails.png`.
- Check `editor-thumbnails` covers it: one of each kind is made once and shows the right colours. The overlay draws a
  tile in colour over the scene. Only a changed file is made again. The next session reads all four from the cache.
  A project tile picks its file.

**Frost's blurred glass.** The UI overlay implements the render lane's `IBackdropOverlay`. While the canvas has
glass on it (Frost's panels), the renderer blurs the picture, and `ui.hlsl` draws each panel as that blur with the
panel's colour laid over it by the panel's alpha. The rounded edges still fade out against the sharp scene. A theme
without glass (Dark) asks for no blur, so the blur passes cost nothing there. The panel's alpha travels in the
glass quads' u coordinate (64 steps), since the vertex colour's alpha is also the edge fade. Without a blur (no
renderer), glass is the plain fill it was. Shot: `docs/status/editor/studio-frost-blur.png`. Check
`editor-frost-blur`: under glass the sharpest step down a column of Meadow goes from 126 to 4, the sky and the
ground still show through, the scene beside the panel is unchanged, and the blur passes go when the glass does.

**What a click selects (both shells, Unity's rule).** The view finds the deepest object under the pointer. A click
selects the outermost unit holding it: a placed prefab's root (an object carrying `"prefab"`), else the object right
under a scene section (a root that only groups, like World), else the root itself. Clicking again where the selection
already holds the hit goes one level deeper, and after the hit it goes back out to the unit. Alt-click (press and let
go without moving; Alt-drag still orbits) picks the deepest object directly. The level shell now picks at any depth;
its grid still marks only units. In the level shell, pressing on the selected unit still drags it, and the step
deeper happens only on a click without a drag. In the studio, a click on the move gizmo's middle square counts as a
click on the object. The studio's hover box shows the unit. Erase removes the unit. Check `editor-picking`;
`editor-big-scene` now clicks three times to reach a prop.

**Polish.** In the studio inspector, the "add component" label no longer overlaps the last field. Its field shows a
hint ("a type, such as Light or Collider"). Cards leave out the settings a component inherits from an engine base class
(a Shape's sorting layers and light probes) unless the file sets them. A game script's own base classes still show.
The level shell's inspector writes values plainly ("cylinder", "1, 4, 1", "on" rather than raw JSON). It builds those
lines once per change instead of every frame. `editor-inspector` covers both.

The History panel in both shells now uses plain words, the same as the toasts ("Oak - position 2, 0, 2 -> 1, 0, 3",
"Undid: …", "Checkpoint: …"). A change from someone else or from an agent starts with "peer:" or "agent:", so it
survives the cut in a narrow panel. The rows are built when the timeline moves, not every frame. An empty timeline
says what will appear there. Empty fields show a dim hint: the checkpoint name and message, the console's command bar
("help lists them") and the focus pill. The studio inspector with nothing selected says how to select something.
Check `shell-locks` reads both shells' rows.

The Changes panel wraps a long message (such as "this project isn't in a git repository (or git isn't installed)")
instead of cutting it off (`Lines.Wrap`, built once per message and width). The studio's gizmo handles rest at 40%
strength rather than 18% when the pointer is far away, so they can be seen on the green ground before you reach for them.

**Smaller requests.** The editor host now sets `runtime.ReadFile` and `Resources.Loader` as the player does (check
`editor-assets`). `kettle convert-unity --packages <dir>[;<dir>]` names folders that hold git-sourced packages
(check `convert-unity-packages`).

**A converted Unity project in the studio (M13).** Check `editor-converted-project` builds a small Unity-shaped game:
the yard of `unity-scene`, plus a Menu scene listed first in the build. The menu's script has a scene name, a
`[Range]` number, a Sprite field, a Material field and a private `[SerializeField]`; there is also a lamp prefab
instance. The check runs `kettle convert-unity` on it and opens the result.
- The studio opens at the start scene. When a project has more than one scene, they appear as tabs above the
  hierarchy, and clicking one opens it.
- The converted script's fields appear on its card. A text field that names a project file (a sprite, a material, a
  prefab) shows that file's picture; clicking the picture shows the file in the Project window.
- The editor host now sets `runtime.FindScene` as the player does, so `SceneManager.LoadScene("Yard")` works in the
  editor.
- `Session.FollowGame` keeps the editor and the game on the same scene. When the game loads another of the project's
  scenes, the editor opens that scene, so the hierarchy, inspector and view follow it. When the editor opens a scene,
  that scene is loaded live in place of the game's.
- **From start** on the studio's top bar plays the game from the project's start scene (the menu), as the built game
  starts.
- Pictures: `docs/status/editor/studio-converted-menu.png` (the menu's script card, with the sprite shown in the
  project) and `studio-converted-yard.png` (after the menu loaded the yard).

**Big scenes.** Check `editor-huge-scene` generates 21,042 objects (40 areas × 25 blocks × 20 props, each prop with a
Shape, a Collider and a script). Numbers on this container (Debug build, llvmpipe, a busy machine):

| | |
|---|---|
| kernel opens the scene | ~0.16 s (was 1.1–2.5 s; the engine's faster scene reader, 51758d1) |
| live load | 90–220 ms |
| game tick, no scripts registered | 3.3–3.8 ms |
| revealing a deep selection in the hierarchy | ~1 ms |
| hierarchy search "Prop 5" (1000 rows) | ~9 ms, once |
| a click in the view (pick) | 0.4 ms, was 18 ms |
| an edit, then a frame with the pointer over the view | 0.1 + 0.7 ms, was 0.1 + 49 ms |
| shell frame, both shells, both panel modes, pointer moving, idle or selected | 0.25–0.7 ms, 0–1.7 KB |

Picking used to cost this much because selecting adds a timeline entry, and the pick lists (studio and level) were
remade from the whole scene on every entry. `Lines.Changes` now tells real edits from selection and hovering. A move
(the end of a drag) updates only the moved object and what it carries. The studio's pick list is now in runs of 32 in
hierarchy order, each with a bounding box, so a pick tests only the runs under the pointer. The check makes sure that
selecting doesn't remake the list. `editor-big-scene` (3,000 objects) shares the per-frame budget part (8 ms, 4 KB),
with the pointer now moving.

## Questions

- Undo when editing together: the doc's toast says "Tomás had changed it since · Undo that too?". Read here as:
  yours is put back over theirs and Ctrl Shift Z puts theirs back (there is nothing of theirs left to undo once
  yours is put back). In a shared session the server still refuses an undo when someone changed the same thing
  since (SessionServer.UndoRedo); making it put yours back there too is a server change, not done yet.
- ~~Editing an asset's fields in the library needs a kernel command.~~ Done: `file set` (see Status).

- **Presence rides in "camera".** The server rebuilds presence messages with only selection, camera and follow.
  So the shell puts the pointer, doing, editing, playing, scene and progress inside the "camera" object, which the
  server passes on unread. Net lane: either bless that, or give presence its own members. An agent's area is its
  selection for now.
- **Put back in a session needs the session's edit number.** Local history entries don't keep it. The note uses
  `SessionClient.Seq` at the moment the change arrives, which is right unless two edits land in the same frame.
  Kernel or net lane: could `Entry` keep the session seq for shared entries? Put back is also refused unless you're
  the edit's author or the owner, as the server rules.
- **History preview draws ghosts, not the past scene itself.** The viewport shows the running game, so the preview
  draws dashed ghosts where things were (from `TimeTravel.ViewAt`). It doesn't render the past scene.
- **Named versions in a session.** A checkpoint made in a shared session lives on the server; the client has no
  timeline entry for it, so History shows no named row there yet. Net lane.
- **New shell, Restart.** The session corner's Restart (Ctrl R) restarts the open scene, as the old Restart did. *Play
  from the start* (the first scene in the build) is in search's Do list. Should Restart mean the whole game instead?
- **The Kettle menu** (the kettle ▾ in the scene corner) has no contents in EditorLook yet; it says "not yet". It
  could hold the project, settings, the theme and quit.
- **Material fields in scripts.** The runtime doesn't take a `Material` field: "no public field look (saved value kept,
  not used)". The converter writes the field as `"Assets/Materials/Gold.mat"`, but doesn't bring the .mat over as a
  file. Engine lane: should a material field load the converted material, as Sprite fields do?
- **Fog after LoadScene.** The yard shows its fog when it's the start scene. It doesn't seem to show when the menu
  loads it by name. Not checked closely; engine/render.
- **Shadow streaks outside the cascades.** Where a shadow cascade doesn't reach (here, the part of the window under the
  docked panels), `SunShadow` in lit.hlsli clamps the shadow-map UV and draws long dark wedges. They show through the
  frosted bottom panel on the converted yard. Returning "lit" when `s.xy` falls outside the tile would fix it. Render
  lane's file, so I left it.
- ~~Opening a 21k-object scene takes 1–2.5 s~~ Fixed on next (51758d1): about 0.16 s here. Bards' Overworld is 2.7k
  objects and opens in about 0.1 s.
- The editor follows the game's LoadScene by opening that scene in the kernel. It doesn't follow additive loads,
  because only the active scene is followed. Unity shows every loaded scene in its hierarchy. Fine for Bards' menu →
  level flow; revisit if Bards loads scenes additively.

- Switching a component back on clears the key rather than saving `"enabled": true`, so the file goes back to
  exactly what it was. If the converter or a game needs an explicit `true`, it's a one-word change.
- The level shell shows and picks only roots and their children (it was made for Meadow's flat layout). Bards'
  deeper overworld objects can be picked in the studio. Should the level shell pick at any depth (the nearest
  object on the grid), or stay at prefab level?
- Studio hierarchy fold state and search are per session; neither is saved yet.
- Thumbnails: `GpuFrame.UploadRows` uploads with `cycle: true`. When the texture is still in use, SDL gives a fresh
  texture that holds only the rows just uploaded, so a partial upload loses the rest. The pictures atlas works around
  this by uploading the whole atlas (4 MB) when a tile changes, at most once a frame and only while pictures are being
  made. GameUI's glyph atlas uses partial uploads too, so it may lose glyphs the same way. A platform fix: cycle only
  when the whole texture is uploaded.
- Thumbnails: a prefab's picture is keyed on its own bytes only. If a model it uses changes, the picture isn't made
  again until the prefab changes or the cache is cleared.
- Thumbnails: metallic materials come out dark (black with a highlight), because the renderer has no environment
  reflections yet. Should the stage get a reflection probe once the renderer has one?
- Material files (`.mat.json`) have no format yet; nothing in the engine reads them. The picture reads `color` (or
  `baseColor`, `_Color`), `metallic`, `roughness` (or `smoothness`) and `emissive`. Change it once the format is settled.
- Picking: nothing in the data marks a placed prefab's root yet. `place` copies the prefab and the Unity converter
  expands instances, so neither keeps the link. `Picking` already treats an object with a top-level `"prefab": "<path>"`
  key as an instance root. If the kernel's `place` and the converter wrote that key, picking would follow Unity
  exactly, and later prefab overrides could use it. Until then the unit is the object under a section.
