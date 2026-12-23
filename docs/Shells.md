# Shells — the contract

A **shell** is an editor's interface: what you see and press. Kettle has three over one kernel: **Studio**
(Unity-familiar), **Level** (top-down, simple) and **Template** (the smallest whole shell, to copy). A fourth, **Start**,
is the start window the editor shows without a project (recent projects, Open folder, New project; the host hands it
the folder picker, `kettle new` and `kettle try`, and writes the list to prefs.json). This page says
what a shell may use and nothing else (goal 3, [Goals.md](Goals.md)), and how to start a new one.

Layers point one way: **shells → kernel → runtime**. The kernel owns the project: the saved scenes and files, undo,
the history, the shared session, the running game. A shell only sends commands and reads what the kernel says, so a
new shell can't break the game or the files, every edit made through it is undoable, shared and recorded like any
other, and switching shells mid-session changes nothing.

## What a shell may use

A shell implements `IShell` (`engine/shells/Common/Kettle.Shell/Shell.cs`). It is made with the kernel (`K`); each
frame it gets the input (`ShellInput`), a canvas to draw on (`UiCanvas`) and the view's renderer (`SceneRenderer`).

| | What | How |
|---|---|---|
| 1 | **Commands** — every change | `Commands.Send("set World/Oak.Transform.localPosition [4, 0, 2]")` (a `CommandSender`). The command language is the one agents and scripts use: `create`, `set`, `delete`, `select`, `undo`, `checkpoint`, `play`, `stop`, `now …` ([Agents.md](../engine/docs/Agents.md)). A refusal comes back as `LastAnswer` and the `Refused` event. There is no Save step: a change is kept as it's made (goal 6), and `checkpoint "name"` marks a point to come back to; don't give a shell a Save button. |
| 2 | **Queries** — reading the project | `k.Scene` (the open scene's objects as saved: `SceneData`, `ObjectData`, `ComponentData`, read-only), `k.Workspace` (files, open scenes), `k.Project` (the project's settings), `k.History` (the timeline, checkpoints), `k.Changes` (source control), `k.Live` (running, paused, the game's frame, run time, Save play mode edits; and the running game by id: `Exists`, `Name`, `Spawned`, `TryWorld`, `TryParentWorld`, `TryLocal`, `Has`, `HasComponent`, `TryRaw` (a plain field as four floats, no allocation), `Read`, `StartFields`, `DefaultOf`, `MovedBy`, `EditedForNow`, `ObjectsWith`, `SpawnedTop`, `SpawnedChildren`, `Parent`, `Path`, `ActiveSelf`, `FieldsOf` (a type's card fields: switch, tooltip, range), `CopyWith` (the scene's object with the game's values), `TryLocalBounds` (what an object draws, in its own space), `RunKey`, `LiveObjectSpawnedByName`), and any query line through `k.Run` (`get`, `find`, `uses` …). |
| 3 | **Selection** | `k.Selection` to read; `select …` / `select none` to change it (a command, so others see it). |
| 4 | **The feed** | `k.Feed.Changed` (and `Folded`): every change, whoever made it (the mouse, a script, an agent, a file on disk, a peer). `Toasts.Describe(k, entry)` says it in a line. In a shared session `k.Session.MadeBy(entry)` names the person (`"Mira"`; yours carry your own name); ask it after the change has applied (on your next frame), not inside `Changed`. |
| 5 | **The session** | `k.Session`: the people, where they look, who's editing what, invites, play controls. |
| 6 | **The viewport** | `renderer.SetView`, `SetCamera`, `UseSceneCamera`, `Width`, `Height`; the shells' camera (`SceneCamera`: look, fly, pan, orbit, frame, top-down), `GroundGrid`, `Picking`, `Placement`, `Gizmo`. |
| 7 | **UI widgets** | `Kettle.UI` (the canvas, `Rect`, text, pictures: `Picture` for a 128 px tile, `PictureWide` for a 512 × 288 image file) and the shells' toolkit in `shells/Common` (`Widgets`, `Theme`, `Icons`, `Toasts`, `FocusChrome`, `ChangesPanel`, `HistoryPanel`). |
| 8 | **Pictures** | Kernel commands like any other: `shot NAME.png` (under the project's `build/shots`), `capture start [NAME]` / `capture stop` / `capture mark LABEL` (under `build/captures`). They go to the host's view (`k.Views`): a host with none refuses them, and the shell should say so. In the editor a shot a shell sends is taken once that shell's frame is drawn, so the picture shows its UI whole. |
| 9 | **Values** | `Kettle.Core`'s plain values: `Color`, `ObjectId`, `Value`, `Euler`, `Bounds`, type information (`ComponentTypes`), `SceneFormat` (scene text, for copy and paste), `Log`. |

What it keeps of its own is only how it looks: the camera, the tool, what's open, scroll positions.

## What a shell may not use

- **Changing the kernel without a command**: `Kernel.Do`, `Undo`, `Checkpoint`, `Select`, groups and the rest. Send the
  command line instead; that's what makes it undoable, shared, recorded and replayable.
- **Writing scene data in place**: setters and `Set` / `Add` / `Remove` / `Insert` on `SceneData`, `ObjectData`,
  `ComponentData`. A shell may build its own copy (to show or to send as text) but never edits the project's.
- **The running game**: `Runtime`, `LiveScene`, `Entity`, `Behaviour`, `Transform`, the game's components. Live
  values come through the kernel (`k.Live`, `now …` lines).
- **The renderer beyond the viewport** (meshes, materials, draw calls), **the platform layer** (`Kettle.Platform`:
  the GPU, windows, files) and **any module** under the kernel (physics, audio, net …).
- **Files and objects behind the kernel's back**: `File.Write…`, `Directory.Create…`, reflection's `SetValue` and
  `Invoke`.

Nothing it draws allocates per frame: make text when something changes (the feed, the selection), not while drawing.

## The check

`shell-contract` (in the fast suite) reads every shell assembly's metadata, every type and member it references, and
fails on a reference past the kernel. Today's shells have known exceptions, listed with their reasons in
[`engine/shells/past-the-kernel.txt`](../engine/shells/past-the-kernel.txt). The check also fails on an entry nothing
uses any more, so the list only shrinks. It is empty now: no shell reaches past the kernel, and neither should a new
one. The last exceptions went this way:

- **Studio's Now view** (spawned objects, live fields, cameras, a renderer's box) reads `k.Live` by id (`LiveRead`,
  above; a renderer's box through Core's `ILocalBounds`).
- **Studio's drawing in the view** (scatter instances under the brush, looking through a camera) uses the renderer's
  overlay (`LookOf`, `DrawInView`, `TryCameraView`).
- **The library's pictures** are made by the host's thumbnail stage (`Thumbnails`, `modules/UI/Kettle.UI.Pictures`);
  shells see only the pictures (`IPictureSource`).
- **The editor's preferences**: shells change `EditorSettings`, and the host writes `editor.json`
  (`EditorSettings.ToJson`, `hosts/Editor/EditorSettingsFile.cs`).

Shells also run in the shared checks beside each other: `scene-camera` (the camera's controls), `editor-big-scene`
(a frame's time and bytes in a big scene), and `shell-template` for the Template itself.

## Its form: the screen and the hands

A shell says what it's made for with `IShell.Form` (a `ShellForm`): a size in points and an input style. The default
is `ShellForm.Desktop` (1280 × 720, mouse and keyboard); `ShellForm.Phone` is 390 × 844 by touch; any other size is
`new ShellForm(w, h, style)`. It still works at any size; the shared checks lay it out at this one and try the
gestures of its style:

- **Desktop** (`scene-camera` checks them all): right-drag looks, right + W A S D (Q E) flies with Shift faster and
  the wheel setting the speed, middle-drag pans, Alt + left-drag orbits, Alt + right-drag zooms, the wheel dollies,
  **F** frames the selection, and a switch with the id `"view mode"` goes top-down and back. A left click picks.
- **Touch**: one finger orbits (or pans top-down), two fingers pinch to zoom and move together to pan (top-down, the
  ground under them stays under them), a tap picks, and the `"view mode"` switch is there too. Give `SceneCamera`
  `Style = ShellInputStyle.Touch` and it does the fingers; the mouse's gestures keep working beside them.

`ShellInput.Fingers` and `Finger2` carry a second finger (the first is the pointer). Scripts pinch with
`pinch A B [by DX DY]` (two fingers A points apart spread to B). In the window they come from the platform's `Touch`
(SDL's finger events).

## Starting a new shell

1. Copy `engine/shells/Template` to `engine/shells/<Name>`, and rename the folder `Kettle.Shell.<Name>`, the project
   and its `module.json`, the namespace (`Kettle.Shells.<Name>`) and the class (`<Name>Shell`).
2. That's all the registering there is: the editor and the checks reference every `shells/*/Kettle.Shell.*` project
   by a wildcard, and `ShellCatalog` finds each public `IShell` made from the kernel alone, named by its class
   without "Shell" in lower case (`DirectorShell` is `director`). `shell <name>` and `--shell <name>` take it, and the
   checks every shell must pass (`scene-camera`, `editor-big-scene`, `shell-contract`) include it, at the size and
   with the gestures its `Form` says. (Adding it to
   `engine/Kettle.slnx` is only for an IDE's project list.)
3. Run it: `kettle --project <game> --shell <name>`, or in a headless script (`shell <name>`, `frames 5`,
   `shot x.png`), and look at the picture.
4. Run the checks: `shell-contract` must pass with no line for it in `past-the-kernel.txt`, and give it a check of
   its own like `shell-template`.

The Template (`engine/shells/Template/Kettle.Shell.Template/TemplateShell.cs`, about 150 lines) shows each part once:
the camera and the ground grid; a pill of command buttons (Play or Stop, Undo, Redo, Checkpoint); a click that selects and
Escape that lets go; the top-down switch; the selection's name; the last few changes from the feed.

## Skins

How a shell looks (colours, glass, type, spacing, radii, motion) is a **skin**: a theme file, not code. Built in are
Frost (the default) and Solid dark (`engine/shells/Common/Kettle.Shell/Themes/*.theme.json`). A theme names its base
and changes only what differs, so a skin can be three lines:

```json
{ "kettle": "theme", "version": 1, "name": "Mine", "base": "frost", "colors": { "accent": "#C0392B" }, "radius": 4 }
```

- **Yours, by name.** Theme files in `themes/` beside `editor.json` (the user's Kettle folder) are themes by their file
  name: Studio's Theme menu lists them under the built-in ones, `--theme Mine` and a script's `theme Mine` use them,
  and the choice is remembered (one that no longer loads falls back to Frost with a warning).
- **New theme from this one** (Theme menu) writes `My theme.theme.json` there from the look in use, with a note of
  everything a theme can change, uses it, and offers to open the file.
- **Live.** Write the file in use and the editor changes within half a second, in the window, a headless script and
  `kettle mcp` alike, so an agent can edit a skin and look at it. An edit that doesn't load keeps the last good look
  and says why in the log.
- Every key: `colors` (`panel panelSolid panelEdge highlight shadow button buttonHover field tabStrip accent onAccent
  selection text dim good warn error agent textShadow grid axisX axisZ marker hover`, as `#RRGGBB` or `#RRGGBBAA`),
  `type` (`fonts`, `size`, `large`, `small`), and `row pad gap margin radius controlRadius shadowSize` (points),
  `glass` (0 clear to 1 solid) and `motion` (seconds).

A shell uses the theme's colours and sizes (`Theme.Panel`, `Theme.Text`, `Theme.Row` …), not its own, so every skin
applies to a new shell too. `editor-skins` checks a theme by name, the menu, New theme, live edits and broken ones.
