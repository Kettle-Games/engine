# Godot's editor, read from source: what Kettle should take and where Kettle can win

Source: Godot master at `1c20993` (2026-12-18), MIT. Paths are relative to the Godot root. Line counts are from `wc -l`.

## 0. Scale and shape

- `editor/` is **276k lines of C++**; `scene/gui` (the Control toolkit the editor is built from) is another 84k. The biggest files are `animation_track_editor.cpp` (10.1k), `editor_node.cpp` (10.0k), `node_3d_editor_viewport.cpp` (7.6k), `editor_inspector.cpp` (6.6k), `scene_tree_dock.cpp` (5.5k), `filesystem_dock.cpp` (5.0k).
- `EditorNode` is a god object. It owns menus, scene tabs, save/close/reload logic, layouts, plugins, the run bar hookup and 34 dialogs of its own. Across `editor/` there are **197 `ConfirmationDialog`/`AcceptDialog` instances or subclasses**. Godot's UX is modal: you confirm, name, choose a path and pick an option, one dialog at a time.
- The editor *is* a Godot game (it uses the same `scene/gui` Controls), so tool scripts and plugins run inside it. As a result `scene/` and `editor/` contain **248 `is_editor_hint()` branches**: engine code that behaves differently in the editor than in the game.

**What to learn.** Dogfooding works. Godot's editor is fast to start, small to download, themeable and portable because it is built on the engine's own UI. Kettle does the same and goes one step further: the editor runs inside *the running game*, not inside a second copy of the engine.

## 1. Layout: docks, main screens, bottom panel, layouts, theme, scaling

**How it works.**
- `editor/docks/editor_dock.h` defines **12 dock slots** (`DOCK_SLOT_LEFT_UL/BL/UR/BR`, the same four on the right, `BOTTOM`, `BOTTOM_L`, `BOTTOM_R`, `MAIN_SCREEN`). `EditorDockManager` (1.2k lines) handles moving docks between slots, floating them in OS windows (`WindowWrapper`) and saving the arrangement. Named layouts go through a modal "Save Layout..." dialog into `editor_layouts.cfg` (`editor_node.cpp:2925`).
- Main screens (`editor_main_screen.cpp`): **2D / 3D / Script / Game / AssetLib** tabs at the top. Only one is visible at a time. The script editor *replaces* the viewport.
- Bottom panel (`gui/editor_bottom_panel.cpp`, a `DockTabContainer`): Output, Debugger, Audio, Animation, Shader editor and others, all competing for one strip.
- Theme: built in code (`themes/theme_modern.cpp`, `theme_classic.cpp`, `editor_theme_manager.cpp`). It is driven by about a dozen settings (`settings/editor_settings.cpp:621-639`): style Modern/Classic, 9 colour presets, spacing presets, base/accent colour, contrast, corner radius 0-6, border size, icon saturation and relationship lines.
- Scaling: `interface/editor/appearance/display_scale` is flagged **`PROPERTY_USAGE_RESTART_IF_CHANGED`** (`editor_settings.cpp:494`), and so is single-window mode.

**Good.** Docks that float to a second monitor and remember where they were. A theme derived from two colours plus contrast, so presets stay coherent. "Spacing preset" as a single knob.

**Clumsy.** 12 slots plus main-screen tabs plus a bottom strip make three different window systems. The script editor and the 3D view are mutually exclusive, so the most common loop (change code, look at the result) costs a tab switch each way. Changing UI scale needs a restart. Layout save/load is a modal dialog. The theme is C++, not data: users can't edit it live, only pick enum values.

**Kettle, better.**
- Keep Kettle's two corners, run pill and tool pill instead of slots. Allow a panel to be torn off to a second window, which is the one thing Godot users love, but don't add a slot grid.
- UI scale and theme as **live data** (Frost.json), applied with no restart. This beats both Godot and Unity outright.
- Code never replaces the world: the script view floats as a panel or lives in the user's IDE, and the world stays visible.
- Workspaces are layouts that switch with one key, not a "Save Layout..." dialog.

## 2. Inspector

**How it works.** `inspector/editor_inspector.cpp` (6.6k lines) builds `EditorProperty` widgets from `Object::get_property_list()`. Categories (one per class in the inheritance chain), groups and subgroups come from `PROPERTY_USAGE_CATEGORY/GROUP/SUBGROUP` (lines 113-127). Per-property affordances: revert arrow (`property_can_revert`, line 937/1032), keyframe key, checkable (theme overrides), deletable (metadata), pinned and **favourites** (line 1801). The context menu offers Copy/Paste Value, Copy Property Path, Revert, Open Documentation, and Copy/Paste *Section* and *Category* values (lines 2155, 2928-2946). Resources edit in a **nested sub-inspector** with 16 alternating background tints (`sub_inspector_color_level`, lines 972-991). The resource picker (`editor_resource_picker.cpp`, 1.9k lines) has a menu with New X…, Quick Load, Load, Edit, Clear, Make Unique, Make Unique (Recursive), Save, Save As, Show in FileSystem, Copy, Paste, Paste as Unique, Convert to… (lines 321-451). Multi-selection goes through a proxy `MultiNodeEdit` that shows the intersection of properties. Every edit is `create_action("Set %s", MERGE_ENDS)` (line 5760ff). Number fields (`gui/editor_spin_slider.cpp`) scrub on drag with mouse capture after 4 px.

**Good.** Revert-to-default arrows everywhere. Favourites. Copy/paste of whole sections. Scrubbable numbers. The "Set X" undo naming is automatic, so every inspector edit is undoable with no per-property code. Export annotations (`@export_group`, `@export_range`) let scripts shape their own inspector.

**Clumsy.**
- **Built-in versus external resources** is the single most confusing concept in the editor. A material created inline lives inside the `.tscn`. Duplicated nodes *share* it, so editing one edits all, and the cure is "Make Unique" or "Make Unique (Recursive)" or `resource_local_to_scene`. Users meet this as a bug.
- Nested sub-inspectors 4-5 levels deep (Mesh › Material › Texture › Import…) inside a narrow dock. 16 tint levels exist because people really go that deep.
- Each class in the chain gets a category header (Node3D › VisualInstance3D › GeometryInstance3D › MeshInstance3D). The property you want is ordered by inheritance, not by importance.
- The inspector is rebuilt wholesale (`update_tree()` is called from 15 sites), and properties refresh by polling (`docks/property_editor/auto_refresh_interval` = 0.2 s).

**Kettle, better.**
- **No "built-in versus external" choice.** Every asset is a file the moment it exists. Sharing is explicit and visible: "Used by 3 objects" chip, one click to make this one its own. Never silently shared.
- Order by importance, not by class tree. A component card shows its five most-used fields, with "more" for the rest, plus Figma-style "only what matters".
- Open nested assets in place as a **breadcrumb** (Bard › Body material › Albedo), not as tinted boxes inside boxes.
- Keep revert arrows, favourites, section copy/paste and drag-scrub. Godot proves they're loved.
- Every property row has a **"why is this value?"** state: default, overridden in this scene, overridden in play mode, changed by an agent.

## 3. Undo/redo and history

**How it works.** `core/object/undo_redo.cpp` (565 lines) records do/undo method and property ops per action. **Merge**: if the same action name is committed within **800 ms** (`undo_redo.cpp:95`), `MERGE_ENDS` keeps the first undo and last do, and `MERGE_ALL` concatenates. `editor_undo_redo_manager.cpp` keeps **one `UndoRedo` per open scene plus a GLOBAL history plus a REMOTE history** (`SpecialHistory`, `.h`). `get_history_id_for_object()` routes an action by its first object. An action touching two scenes trips `ERR_FAIL… "UndoRedo history mismatch"`. Dirty state is `saved_version` versus the current version. The History dock (`docks/history_dock.cpp`, 283 lines) lists actions with two filter checkboxes (Scene / Global) and lets you click to jump.

**Good.** Per-scene stacks mean Ctrl-Z in scene A never undoes scene B. The 800 ms name-based merge is a cheap, effective way to collapse slider drags. The History dock is a clickable list.

**Clumsy.**
- **History is in memory only.** Close the scene or the editor and it is gone.
- File operations aren't in it: move, rename and delete in the FileSystem dock are not undoable. Deletes go to the OS trash (`dependency_editor.cpp:832`). Replacing resources *clears* their history (`filesystem_dock.cpp:2102`), and changing an importer type clears **all** history (`import_dock.cpp:634`).
- Cross-scene actions are impossible by design.
- There is no author, no time-of-day label, no names, no checkpoints, and no "undo this one action but keep later ones".
- Edits made to the running game go to `REMOTE_HISTORY`, a third, throwaway stack.

**Kettle, better.** This is Kettle's biggest structural win and it is already in the design:
- **One persistent, attributed history.** Each entry records who (you, agent, script, peer, disk), what (command plus args) and which files.
- It survives restarts, has named versions, and supports **selective revert of one change**, conflict-checked against later edits to the same property.
- Asset moves, renames, deletes and import-setting changes are commands too, so they are undoable.
- Actions spanning several open scenes are first-class, because the hierarchy shows them all at once.
- Copy Godot's time-and-name merge rule, but merge by *(command, target, property)* and close the group on pointer-up rather than on a timer.

## 4. Scene tree, filesystem, import, quick open, command palette, shortcuts

**How it works.**
- `scene_tree_dock.cpp` (5.5k lines) offers about 40 tool options (`scene_tree_dock.h`). Shortcuts are at lines 5249-5280: Ctrl+A Add Child Node, Ctrl+Shift+A Instantiate Child Scene, Ctrl+D Duplicate, F2 Rename, plus Reparent, Make Root, Save Branch as Scene, Toggle Editable Children, Unique Name (%).
- Delete asks for confirmation ("Delete node X and its children?", line 1215ff), even though it is undoable.
- The Local/Remote tree toggle sits at the top of the dock.
- `CreateDialog` is a modal type picker with search, favourites and recents. New nodes are created at the parent's origin: `_do_create` (3175ff) doesn't use the camera.
- `filesystem_dock.cpp` (5k lines): tree or split view, favourites, drag to move with dependency fix-up and UID files (`.uid`, lines 1674-1798), and a conflict dialog when overwriting.
- **Import dock** (`import_dock.cpp`): changing options marks the button "Reimport (*)". You must press it, and selecting another file *discards* your pending changes (tooltip, line 754).
- **Quick Open** (`gui/editor_quick_open_dialog.cpp`): fuzzy, grid/list, instant preview.
- **Command palette** (`settings/editor_command_palette.cpp`, 376 lines): fuzzy over commands with last-used ordering. It **only holds commands that were registered as shortcuts** (76 `ED_SHORTCUT_AND_COMMAND` versus 400 plain `ED_SHORTCUT`). It executes by **synthesising a keyboard event into the editor viewport** (`register_shortcuts_as_command`, line 268), so a command's behaviour depends on focus. It does not find nodes, files, properties or settings; those are separate dialogs.

**Good.** Ctrl+A / Ctrl+Shift+A muscle memory, unique-name `%Node` access, "Save Branch as Scene" (extract prefab), the type picker's favourites/recents, dependency-aware moves, and Quick Open's instant preview.

**Clumsy.** Confirm-on-delete despite undo. The import dock's hidden "pending, not applied" state. Three separate searches (palette, Quick Open, inspector filter) plus scene tree filter. The palette is a thin shortcut replayer, not a command layer.

**Kettle, better.**
- **Ctrl K is the one search**: commands, objects in every open scene, assets, properties ("fog density"), settings. Every command is real (named, with args, callable by scripts and agents) and does not depend on focus.
- No confirmations for anything undoable. Show an "Undo" toast instead.
- Import settings apply live as you change them, like any other property: no Reimport button and no lost pending state.
- New objects appear **where you're looking** (raycast at screen centre or cursor), not at 0,0,0.

## 5. 2D/3D viewports

**How it works.** `node_3d_editor_plugin.cpp` (4.5k) plus `node_3d_editor_viewport.cpp` (7.6k) and **50 gizmo files** in `scene/3d/gizmos/`. There are 76 `spatial_editor/*` shortcuts: Q/W/E/R tools, local space, **Blender-style instant G/R/S** (`instant_translate/rotate/scale`) with axis/plane locks (`lock_transform_x…xy`), **vertex snap** (line 2069ff), snap to floor, trackball, ruler/measure, numeric transform dialog, freelook, FOV hotkeys, Numpad views, cinematic preview, camera preview / **pilot** a camera, display modes (wireframe, overdraw, lighting, unshaded) and half resolution. Navigation follows schemes in `scene/debugger/view_3d_controller.*` (Godot/Maya/Modo). Snap values per T/R/S. **Drag-and-drop** into the viewport: meshes, scenes and audio are created at the drop point (`_perform_drop_data`, 6093), and **dragging a material over a mesh previews it live per surface** before you drop (`_apply_preview_material`, 5779).

**Good.** This is Godot's strongest editor area. Instant G/R/S, vertex snap, live material-drop preview and camera piloting are all worth copying.

**Clumsy.** The toolbar and View menu are dense (76 shortcuts, most hidden behind menus). Gizmos and navigation are editor-only, so you can't use them while the game is running in the same view.

**Kettle, better.** Copy G/R/S with on-screen key hints (already planned via Blender modal tools), vertex snap, material drop preview and camera pilot. They work in Editor *and* Game modes on the live world.

## 6. Running the game

**How it works.**
- `run/editor_run.cpp` starts **a second OS process** with `--remote-debug`, `--editor-pid`, breakpoints and debug flags (lines 51-159).
- Before every run, `try_autosave()` saves scenes when `run/auto_save/save_before_running` is true (the default; `editor_node.cpp:2694`, `editor_run_bar.cpp:350`).
- The **Game** main screen (`run/game_view_plugin.cpp`, 2.1k lines; `embedded_process.cpp`) reparents the game's OS window into the editor. It is unavailable in 7 situations listed in source (`game_view_plugin.cpp:1002-1032`): unsupported OS, display server, minimized, maximized or fullscreen start, single-window mode, headless.
- From the editor you get Suspend (F9), Next Frame (F10), time scale presets 1/16×-16× and runtime node picking. The camera override lets you fly the game camera with editor controls.
- The **Remote** scene tree is polled (`remote_scene_tree_refresh_interval` 1.0 s, remote inspector 0.2 s, `editor_settings.cpp:1201`).
- Remote property edits go to the throwaway `REMOTE_HISTORY` and are lost at stop. The only way to keep runtime state is "Save Branch as Scene…" (`editor_debugger_tree.cpp:191`).
- Conversely, **live edit** (`scene/debugger/scene_debugger.h:96-111`, `_msg_live_*`) mirrors edits made to the *local* scene into the running game: create, remove, reparent, set property.
- C#: assemblies hot-reload in the editor on focus or a 0.5 s timer (`HotReloadAssemblyWatcher.cs`), but not inside the running game process.

**Good.** Live edit of the source scene pushing into the running game is the right idea. Suspend, next frame and time-scale controls are good. Runtime click-to-select in the game is good.

**Clumsy (core pain).** Two processes means two worlds. The node you see in the game isn't the node in the editor. You flip between Local and Remote trees, and the Remote tree is a polled, one-second-stale copy. Tweaks to the running game evaporate. Embedding is window-reparenting with a page of exceptions.

**Click count: "tweak something while playing and keep it".**
1. F5, which saves and launches the process.
2. Click Remote.
3. Wait up to 1 s for the tree.
4. Find the node.
5. Tweak the value until it feels right.
6. Remember or copy the value.
7. Stop.
8. Click Local.
9. Find the node again.
10. Paste or retype.

That is **about 10 steps and a memory exercise**. Unity is the same or worse (copy component, exit play, paste values).

**Kettle, better.**
- One process. The run pill and per-object **"Save play mode edits"** make it 1-2 steps: change it, and it's kept (or tick the toggle first).
- The hierarchy *is* the live tree: no Local/Remote, no polling.
- Pause/Step and time scale live in the run pill.
- When a Kettle edit can't apply cleanly to running state, say so on the row. Don't silently diverge like Godot's live edit can.

## 7. Script editor, debugger, profilers

`script/script_editor_plugin.cpp` (4.8k lines) is a full code editor main screen with find-in-files and built-in docs (`doc/editor_help.cpp`, 5.6k). External editors are configured by `text_editor/external/exec_path` with `{project} {file} {line} {col}` flags (`editor_settings.cpp:892`), plus a C# IDE enum (`GodotTools/ExternalEditorId.cs`). The debugger (`editor/debugger/`) adds the profiler, visual profiler, monitors, an expression evaluator and a Debug Adapter Protocol server.

**Take:** DAP and LSP so VS Code and Rider work, `{file}:{line}` jump-to-source from every error, and in-game monitors. **Skip:** an in-editor code IDE. C# users live in Rider or VS Code, so make the round trip instant (hot reload into the *running* game, which Godot can't do for C#).

## 8. Plugins, tool scripts, project manager, export, Asset Library

- **EditorPlugin** (`plugins/editor_plugin.h`, 25 virtuals) supports add_dock, add_control_to_bottom_panel/container, tool menu items, inspector/import/export plugins, custom types and autoloads. Plugins are enabled per project in Project Settings.
- **`@tool` scripts** run game code in the editor process. A crash there takes the editor down, hence **Recovery Mode** (`main.cpp:1571`, `project_list.cpp:884` lock file), which only disables tool scripts and plugins. It does not restore unsaved work.
- **Project manager** is a separate window and process before the editor. **Export** needs per-platform presets plus downloaded templates, managed from separate dialogs (`export/project_export.cpp`, `export_template_manager.cpp`). **AssetLib** is a main-screen tab browsing a web catalogue, with an installer dialog.

**Kettle, better.** Since everything is a command, a plugin is "commands plus panels plus inspector drawers" against the same API agents use. Use one extension API, not EditorPlugin plus tool scripts plus `is_editor_hint()` sprinkled everywhere. Make export one command with sane default presets and no template download (.NET publish). Skip the separate project manager: open last project, with a projects list in the Kettle menu.

## 9. Unsaved changes, scene tabs, crash behaviour

- A per-scene dirty flag comes from undo versions (`editor_node.cpp:408`, `is_scene_unsaved` 2761). Built-in resources and plugins can also report `get_unsaved_status()`.
- Closing, reloading or quitting runs a chain of "Save changes to X?" dialogs with Save / Don't Save / Cancel, *per scene*, then a separate one for global resources ("Save & Quit", "Save & Reload", lines 3792-3971). The unsaved text includes "last action and time" (`_get_unsaved_scene_dialog_text`, 3484).
- `save_on_focus_loss` exists but defaults to **false** (`editor_settings.cpp:558`). There is no periodic autosave and no crash journal. "Autosave" means only save-before-run. A crash loses everything since the last Ctrl+S.
- Scene tabs (`scene/editor_scene_tabs.cpp`) show hover thumbnails. Exactly one scene is edited and visible at a time.

**Kettle, better.** This is already the design: no Save, every edit written as made, history persisted. That removes this whole section of Godot (dozens of dialog branches in `editor_node.cpp`). Make sure of three things:
1. Writes are atomic (temp file plus rename) and journalled, so a crash mid-write can't corrupt a scene.
2. External edits on disk show in History as "changed on disk" rather than a "Reload?" dialog.
3. Several scenes are visible and editable at once, which Godot's tabs can't do.

## 10. Click counts: Godot today versus Kettle target

| Task | Godot (from source) | Kettle target |
|---|---|---|
| **Add a node** (a visible box) | Ctrl+A → type "MeshInstance3D" → Enter (modal) → Inspector Mesh ▾ → New BoxMesh. **5 actions**, placed at parent origin. | Library or Ctrl K "box" → Enter (or drag): **2**, placed where you look. |
| **Assign a new script** | Select → Attach Script (button or RMB) → dialog: language, inherits, template, built-in, path → Create → editor jumps to Script screen. **3 clicks plus a modal with 5 fields plus a context switch.** | Inspector "+ Behaviour" → type a name → Enter. File created next to the scene, opens in the IDE, world stays visible: **3, no modal**. |
| **Assign an existing script** | Drag `.gd` from FileSystem onto node: **1 drag** (good). | Same: drag from Library onto object or into inspector. |
| **Set a material** | Drag `.tres` onto mesh in viewport with live preview: **1 drag** (good). Via inspector: Surface Material Override › [0] ▾ › Quick Load › search › pick: **5-6**. New material ▾ New StandardMaterial3D creates a *built-in* one shared on duplicate. | Drag with preview (copy Godot), or a material chip in the inspector → Library picker filtered to materials: **2**. A new material is a file, never secretly shared. |
| **Instance a scene/prefab** | Drag `.tscn` into viewport (raycast drop): **1** (good). Or Ctrl+Shift+A → pick: **2**. | Same 1-2. |
| **Edit while playing and keep it** | **About 10 steps**, Local/Remote flip, 1 s stale tree, value retyped (§6). | **1** (it's kept), or 2 with the play-mode toggle. |
| **Undo yesterday's change** | Impossible: history dies with the session. | History → find the entry (filter by person or agent) → Revert: **2-3**. |
| **Rename or move an asset, then undo** | Not undoable. | Ctrl Z. |

## 11. Opinionated summary: where Kettle wins, where it must match

**Must match (Godot is good here):** instant G/R/S with axis locks, vertex snap, material-drop preview, drag-to-instance at the hit point, revert arrows, favourites, section copy/paste, scrubbable numbers, Ctrl+A/Ctrl+D/F2 muscle memory, unique-name access, extract branch to scene/prefab, dependency-safe asset moves, fuzzy Quick Open with preview, suspend/next frame/time scale, runtime click-to-select, floating docks for a second monitor, a theme from two colours.

**Clear wins available:**
1. One process, so no Local/Remote split and no lost play edits.
2. Persistent, attributed, selective history, including file operations.
3. No Save, so the dialog chains disappear.
4. One Ctrl K over everything, backed by real commands, not replayed keystrokes.
5. No built-in/external resource trap.
6. No restart for scale or theme.
7. Multi-scene editing in one list.
8. No modal dialogs for anything undoable.

Measure each win with the click table above, as a headless test per task.
