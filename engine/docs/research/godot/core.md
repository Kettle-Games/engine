# Godot core and data model: what Kettle should learn, copy, and do better

Source: Godot master at `1c20993` (2026-12-18), MIT. All paths are relative to the Godot root. Line numbers are from that commit.

## 1. Object, ClassDB, ObjectID, Variant

**How it works.** Every engine type derives from `Object` and registers itself with `ClassDB` through the `GDCLASS` macro (`core/object/object.h:194-220`, a stack of macro-generated virtual trampolines). Properties, methods, signals and enums are all registered at runtime, so the editor, scripting, serialization and GDExtension all read one reflection database. `ObjectID` is a 64-bit handle: a 24-bit slot, a 39-bit validator and a ref-counted bit (`object.h:872-920`, `object_id.h`). `ObjectDB::get_instance()` checks the validator, so a stale ID returns null and never a dangling pointer. Every value that crosses a boundary is a `Variant` (39 types including 10 packed-array types, `core/variant/variant.h:97-150`).

**Properties** are `PropertyInfo {type, name, class_name, hint, hint_string, usage}` (`core/object/property_info.h:128-135`). There are 46 `PROPERTY_HINT_*` values (`:40-87`) and 29 usage flags (`:91-125`). Range, enum, file filter and node type are all encoded in an untyped `hint_string` such as `"1,16,1,or_greater"` (`modules/mono/csharp_script.cpp:121`). The struct carries the comment *"If you are thinking about adding another member to this class, ask the maintainer (Juan) first"* (`property_info.h:136`). The list is built fresh into a `List<PropertyInfo>` every time it is asked for, by walking script, extension and class layers (`object.cpp:555-595`).

**Worth copying**
- **Generational handles with validation.** Kettle's command layer, undo timeline and agent query API will hold references to objects that can die. They should use `(slot, generation)` handles that resolve to null, never raw references or plain ints. Keep these runtime handles separate from the *persistent* IDs written to files.
- **One reflection database feeding everything** (inspector, serializer, commands, docs, agent queries). This is the main reason Godot's inspector "just works" for every type.
- **Usage flags that separate "stored" from "shown"** (`STORAGE` vs `EDITOR`), plus `READ_ONLY`, `RESTART_IF_CHANGED` and `NO_INSTANCE_STATE`. Kettle needs the same distinctions.

**Weak**
- The stringly typed `hint_string` and 46-entry hint enum. They aren't type-checked, they are parsed on every inspector rebuild, and they are hard to extend (hence the "ask Juan" comment).
- The property list is rebuilt and heap-allocated on every query.
- Variant marshalling at every script call.

**Kettle should** generate the property tables at compile time with a Roslyn source generator. Godot's C# module already does this: `ScriptPropertiesGenerator.cs` and `ScriptPropertyDefValGenerator.cs` in `modules/mono/editor/Godot.NET.Sdk/Godot.SourceGenerators/`. Emit strongly typed records (`RangeHint(min, max, step)`, `AssetRefHint<Material>`) from ordinary C# attributes. The result is allocation-free, NativeAOT-safe, typo-proof and readable by agents. Kettle has no native/managed boundary, so it needs no Variant. Its only "universal value" is the serializer's JSON tree.

## 2. Signals, Callable, notifications

`emit_signalp` (`object.cpp:1268-1400`) copies the slot list onto the stack (up to 5 slots, heap-allocated beyond that) so that callbacks can disconnect or free objects safely. It handles `CONNECT_DEFERRED`, `ONE_SHOT`, `REFERENCE_COUNTED` and `APPEND_SOURCE_OBJECT` (`object.h:356-363`). Connections flagged `CONNECT_PERSIST` are saved into the scene as `[connection ...]` entries, so wiring done in the editor is data. Runtime code is also full of editor special cases. One-shot persist connections are not disconnected when running in the editor (`object.cpp:1316-1320`). A failed call is silently ignored "if target is a non-tool script in editor" (`:1373-1381`). There is a "most likely object is not initialized yet, do not throw error" escape hatch (`:1383`). Notifications are integer codes dispatched through a `_notification(int)` switch; `node.h` alone defines 51.

**Copy:** snapshot-then-invoke emission, deferred and one-shot semantics, and **serializable wiring made in the editor** (Unity's `UnityEvent` role).
**Do better:** use plain C# events and virtual methods (`Start`, `Update`, `OnEnable`) in code, with no int notifications and no string method names. For wiring stored in a file, reference target objects by persistent ID and methods by name, check both when the file loads, and report a broken link in the UI instead of swallowing it.

## 3. Node, SceneTree, processing

**Model.** `Node::Data` (`scene/main/node.h:199-260`) is heavy. Every node carries `scene_file_path`, `instance_state`, `inherited_state`, `editor_description`, an accessibility RID, multiplayer authority, `rpc_config`, owner and owned lists, a children `HashMap<StringName,Node*>` plus a cache, groups, and thread-group data. Editor and network concerns live in every runtime node.

**Frame order** (`scene_tree.cpp:689-790`): FTI update, `process_frame` signal, `MessageQueue::flush()` (commented *"small little hack"*, `:716`, `:723`), transform flush, `_process`, another flush, timers, tweens, the delete queue and idle callbacks. Then comes a `TOOLS_ENABLED` block that reloads the default environment from project settings *inside the runtime frame* (`:742-781`), and a `// ToDo: Possibly needs another flush_transform_notifications` (`:783`). Nodes are processed by `process_priority`, then by tree order (`node.h:191`, `Node::is_greater_than` at `node.cpp:2200`). `_process_group` copies the node vector every frame so that removals during iteration are safe (`scene_tree.cpp:1217`).

**Pause.** `ProcessMode` is one of INHERIT, PAUSABLE, WHEN_PAUSED, ALWAYS or DISABLED and is inherited down the tree (`node.cpp:911-941`). It is simple and covers pause menus without Unity's `timeScale = 0` hacks. A newer `suspended` flag (`scene_tree.h:148`) lets the editor freeze an embedded game.

**Thread groups.** `PROCESS_THREAD_GROUP_SUB_THREAD` runs whole subtrees on the `WorkerThreadPool` (`scene_tree.cpp:1260-1375`). It is guarded by `ERR_THREAD_GUARD` macros (`node.h:938-941`) and `call_deferred_thread_group`. It is clever, but it is opt-in, hard to reason about, and adds guards to every node method.

**Tree mutation.** Changing the tree during `_ready` or while children are being set up fails with *"Parent node is busy setting up children, `add_child()` failed. Consider using `add_child.call_deferred(child)`"* (`node.cpp:1725`; the same appears at `:532`, `:1744`, `:1754`). `_ready` runs bottom-up, children first (`node.cpp:323-339`).

**Unique names.** `%Name` is scoped to the owner through `owned_unique_nodes` (`node.cpp:1965`, `:2263-2281`). This is a good ergonomic fix for brittle `get_node("A/B/C")` paths.

**Copy**
- Inherited process and pause modes. Kettle should have a per-object `Pause: Inherit | Pausable | WhenPaused | Always | Disabled`. The editor overlay is then simply "Always", and the game is "Pausable".
- A documented, fixed phase order, with a single deferred-call flush point.
- Error messages that name the fix (Godot's are consistently good).
- Owner-scoped unique names, as a lookup helper (`Find("%Door")`).

**Do better**
- **Make hierarchy changes always legal.** Never error on add, remove or reparent during callbacks. Queue them at a well-defined point (Unity users expect `Instantiate`/`Destroy` to work anywhere), and use versioned or "dirty-swap" lists instead of copying arrays every frame. The rule is that nothing allocates per frame.
- **Keep editor data out of the runtime object.** Godot's runtime `scene/` and `core/` code has **270 `is_editor_hint()` branches and 509 `#ifdef TOOLS_ENABLED` blocks**. Kettle's editor lives inside the game, so this leak is an even bigger risk. Editor-only state (selection, descriptions, gizmo state, provenance) belongs in side tables keyed by persistent ID and owned by `Kettle.Editor`. It never goes into `GameObject` or components.
- Skip thread groups. Parallelism belongs in a job system for heavy work such as animation, culling and terrain, not in the scripting model.

## 4. Scenes: PackedScene and .tscn/.tres

**Storage model** (`scene/resources/packed_scene.h:40-100`). A `SceneState` holds deduplicated `names[]` and `variants[]` tables, plus `nodes[]` of `{parent, owner, type, name, instance, index, properties[{name_idx, value_idx}], groups}`, `connections[]` and `editable_instances[]`. Bit tricks such as `FLAG_ID_IS_PATH = 1<<30` and `NAME_INDEX_BITS = 18` (`:54-131`) pack several meanings into each int.

**How a save works.** `_parse_node` (`packed_scene.cpp:876`) walks the *live tree* and decides what to write. Its own comment says *"given the complexity of this process, an attempt will be made to properly document it. if you fail to understand something, please ask!"*, and a little further down: *"really convoluted condition"* (`:904`). A node is saved only if its `owner` is the scene root, or it lies inside an editable instance (`:883`). **A node added by code without `set_owner` silently disappears on save.** This is one of Godot's most-asked questions. A property is written only if it differs from the default (`:1064-1078`). The default is found through a "states stack" of instanced and inherited scenes, then a **throwaway instance of the class** (`class_db.cpp:1880`). The consequence is that changing a class default in the engine silently changes every saved scene. Godot works around this with a "never change defaults" culture and compat code (`packed_scene.cpp:1638`).

**Overrides and inheritance.** An instanced sub-scene is written as one `[node ... instance=ExtResource("3")]` line followed by override lines. An inherited scene has `instance=` on its root. "Editable children" is a list of paths written as `[editable path="..."]` (`resource_format_text.cpp:2094`), and it exposes the whole subtree for override.

**Identity was retrofitted.** Nodes were historically identified only by path, so renaming or moving a node in a base scene broke overrides in derived scenes. Master now gives each node a random `unique_id` (`packed_scene.cpp:1183-1206`; *"Clashes will always happen with instantiated scenes, so it is normal to expect them to be resolved"*). It also writes **both** `parent="A/B"` and `parent_id_path=[..]` (`resource_format_text.cpp:199-220`, `:1958-1991`): two sources of truth, kept for compatibility.

**File format.** It is an INI-like tag format: `[gd_scene format=4 uid="uid://…"]`, `[ext_resource type path uid id="1_ab3cd"]`, `[sub_resource id="Mesh_x7k2p"]`, `[node]`, `[connection]`, `[editable]`. Format history: v2 renamed math types, **v3 moved to random string IDs** for ext/sub resources (so two people adding resources don't collide in merges), and v4 added base64 byte arrays and Vector4 arrays (`resource_format_text.h:43-48`). The saver writes **the lowest version that can represent the file** (`FORMAT_VERSION_COMPAT = 3` unless v4 features are present, `resource_format_text.cpp:1680-1688`, `:1754`). That is a neat trick for older readers. When an ext_resource's UID is invalid, loading **falls back to the path** with a warning (`:489-492`). Unknown classes load as `MissingNode`/`MissingResource` (`scene/main/missing_node.h`, `core/io/missing_resource.h`), which record their properties and write them back unchanged.

**Copy**
- **Stable per-object IDs from day one.** Kettle already has `$id`, from Unity's fileID. Keep it the *only* identity; never key overrides by path.
- **Random, unordered IDs for merge-friendliness** (v3's lesson), and deterministic ID seeding for importers (`resource_format_text.cpp:1704`).
- **Writing the lowest format version that can represent the file**, plus a hard error for files from a newer engine (`:1123`, `:1296`).
- **Missing-type preservation is critical for Kettle.** In a no-save, write-on-every-edit world, a script that fails to compile must never cause its components' fields to be dropped on the next write. Unknown components must round-trip byte-for-byte, show in the inspector as "missing: FooController (fields kept)", and come back when the type compiles again.
- UID-then-path fallback when resolving references.

**Do better**
- **Record overrides as edits, not by diffing the live tree.** Godot's "pack the whole tree and diff against defaults" is where the convoluted owner, editable-instance and default logic comes from. In Kettle, a command already knows its target file, object and field. When the target lies inside a prefab instance, write `{target: <prefabInstanceId>/<innerId>, field, value}` straight into the override list. Saving is then never a whole-tree transform.
- **Make the difference between authored and runtime-spawned objects explicit and visible.** Godot's `owner` is this concept, and its invisibility causes the "my node vanished" bug. In an always-running editor it matters even more. Every object in Kettle's hierarchy should show whether it lives in a file or was spawned at runtime. Editing a runtime object should offer "keep in scene" or "apply to prefab" instead of silently not saving.
- **Defaults.** Omit default values only with a recorded schema or defaults version per component and a migration hook, or simply write every serialized field (what Kettle's Unity-derived format does now). Readable diffs are worth a few extra lines; silent meaning changes are not.
- Replace "editable children" with per-field override markers in the inspector (bold, with a revert dot, like Unity) and an "unpack" command. Keep the semantics, but drop the all-or-nothing subtree toggle.

## 5. Resources, loader, UIDs, import

**UIDs.** These are 63-bit random IDs written as `uid://` plus base-34 text (`core/io/resource_uid.cpp:45-130`). They live inside text resources, inside `.import` files for imported assets, and since 4.4 in a `.uid` **sidecar file per script or shader** (`resource_loader.cpp:123`, `editor_file_system.cpp:942`, `:1384`, `:2534`). They are cached in `.godot/uid_cache.bin` (`resource_uid.cpp:47`). So identity sits in three different places depending on the file type, plus a cache that has to be rebuilt by a "Project initialization" first scan (`editor_file_system.cpp:314`).

**Import.** Each source file gets a `.import` INI file with `[remap] importer, type, uid, path, dest_files`, `[deps]` and `[params]` (written by hand "as order matters", `editor_file_system.cpp:2722-2790`). The output goes to `.godot/imported/`, and an `.md5` file per asset handles change detection (`:697-742`). The design is sound: per-file sidecars merge well, the import cache is disposable, and parameters live in VCS. But first-open import times on big projects are a well-known pain, and reimport blocks the editor.

**Loading.** `ResourceLoader` has five cache modes (`resource_loader.h:53-57`) and a threaded request/poll/get API (`:249-251`). The implementation is a tangle of manual `thread_load_mutex.lock()/unlock()` calls (`resource_loader.cpp:381-646`), comments on races (*"There's a race between multiple threads…"*, `:370-373`) and *"more than one load in flight for the same path because of deadlock prevention"* (`:586`), and a **1 ms sleep spin loop** waiting for the cache (`:575-579`). Resources are shared by reference, so editing one material edits every user. `local_to_scene` duplicates per instance (`core/io/resource.h:88`, `:158`).

**Kettle should**
- Put identity **inside** every text asset (the header holds its GUID), and use a sidecar only for binary or foreign files (PNG, FBX, WAV). **Warning about the current plan:** `Formats.md` puts every `.meta` into one root `kettle.assets.json`. That is a guaranteed merge-conflict hotspot and the opposite of what Godot moved to. Prefer per-file identity plus a *derived, uncommitted* index cache that can be rebuilt by scanning, the way Godot treats `uid_cache.bin`.
- Keep a disposable import cache keyed by a content hash of (source, params, importer version), and import in the background **while the game keeps running**: show a placeholder and swap it in when ready. Never block the frame.
- Make loading `Task`-based, with an explicit main-thread "integrate" stage. Have one in-flight load per asset ID, use no sleep spins, and do cycle detection by ID.
- Make shared-versus-instanced explicit in the UI. When an edit hits a shared asset, the inspector should say "edits Material X (used by 37 objects)" and offer "make unique". This is a UX win over both engines.

## 6. Project settings, input map, autoloads, plugins

- **Project settings.** One INI-style `project.godot` with `config_version=5` and in-place migration (`project_settings.cpp:979-999`, `:630`). There are 648 `GLOBAL_DEF` call sites. **Feature-tag overrides** (`key.windows=…`, `key.mobile=…`, `:337-341`, `:400-425`) and `override.cfg` give platform and local variants. Godot stores only non-default values. *Copy* the feature overrides and the version-plus-migration. *Do better* with a typed settings schema produced by the same source generator, and search-first settings UI.
- **Input map.** Actions are stored in `project.godot` as `Object(InputEventKey, …every property…)`, because `VariantWriter` writes **every** storage property of an embedded object (`core/variant/variant_parser.cpp:2032-2046`). The diffs are unreadable. Kettle should write `"jump": ["Key:Space", "Pad:South"]`.
- **Autoloads.** Scripts or scenes listed in settings are instantiated under root before the main scene, in a fixed order (`main/main.cpp:4554-4620`). This is the right concept for global services. Kettle should copy it as "persistent services" with explicit ordering and visibility in the hierarchy.
- **Editor plugins** are `EditorPlugin : Node` with about 54 virtuals (`editor/plugins/editor_plugin.h`), enabled per project. Kettle's command layer is a better extension point: a tool *is* a set of commands plus panels.

## 7. Undo and live editing (comparison point)

Godot's undo is hand-written per feature: **675 `create_action` sites and 1,756 `add_undo_method/property` calls** across editor and modules. There are per-scene histories plus `GLOBAL_HISTORY` and `REMOTE_HISTORY` (`editor/editor_undo_redo_manager.h:44-47`) and merge modes (`core/object/undo_redo.h:41-44`). Every feature author must remember the inverse, and bugs follow when one is missed. Godot's "live edit" of a running game is `LiveEditor` (`scene/debugger/scene_debugger.h:141-180`). It replays editor edits into the game process **by NodePath** to every instance of the scene (`scene_debugger.cpp:962-1000`). Edits made in the remote inspector are **not saved**.

**Kettle's design already beats this.** To make it robust:
- Derive inverses automatically. A set-field command captures the old value, and structural commands (create, delete, reparent) snapshot the serialized subtree. No tool writes undo by hand.
- Target objects by persistent ID, never by path.
- Keep Godot's one real advantage of a separate process, crash isolation, by journaling: every command is appended to a log before it applies, so a crash loses nothing and the session can be replayed or bisected.

## 8. GDExtension and C# (modules/mono)

- **GDExtension** is a C ABI described by a 9,327-line `gdextension_interface.json`, with method-hash compat tables (`gdextension_special_compat_hashes.cpp`). Core carries **79 `.compat.inc` files and 385 `bind_compatibility_method` calls**: the tax of a stable binary API. GDExtension hot reload refuses parent-type changes (*"Restart Godot for this change to take effect"*, `core/extension/gdextension.cpp:476-479`). The lesson for Kettle is to keep the public API small, because every exposed signature is a compat promise.
- **C# binding.** Each `GodotObject` is a managed wrapper around a native pointer tied by GC handles (`modules/mono/glue/GodotSharp/GodotSharp/Core/GodotObject.base.cs:13-90`). 10.6k lines of Roslyn generators and the bindings generator produce the method, property, signal and serialization bridges, and classes must be `partial` (`ClassPartialModifierAnalyzer.cs`). Kettle being pure C# removes this whole layer, which is its biggest structural advantage.
- **Hot reload limits** (`csharp_script.cpp:461-690`; `GodotPlugins/Main.cs:234-285`):
  - Assembly reload happens **only in the editor process**. *"We disable collectible assemblies in the game player… we can only reload assemblies in the editor"* (`csharp_script.cpp:467-471`). So **no C# hot reload in a running game at all.**
  - *"There is no soft reloading… It's always hard reloading"* (`:475`).
  - Unload polls `GC.Collect` and gives up after 1 s: *"Failed to unload assemblies. Possible causes: Strong GC handles, running threads"* (`Main.cs:254-276`). Godot users hit this frequently when a library caches types (JSON serializers, for example).
  - State survives only for fields of **Variant-compatible types**. Read-only properties are dropped (`ScriptSerializationGenerator.cs:126`: *"TODO: We should still restore read-only properties after reloading assembly"*). Delegates are serialized best-effort (`csharp_script.cpp:513-525`).

**Kettle should** use a two-tier hot reload, both tiers inside the running game:
1. **.NET Hot Reload** (`MetadataUpdater` / `[MetadataUpdateHandler]`) for method-body edits. State is fully kept and nothing reloads. This covers most iteration.
2. **Collectible ALC swap** for "rude" structural edits. State is carried through *Kettle's own scene serializer* (every serialized field, not a Variant subset), and object identity is kept by persistent ID.

Ban strong cross-ALC references by design: engine-side type caches are keyed per ALC and cleared on unload, and no static event subscriptions point from engine to game code. Ship an "unload blocked by: X" diagnostic that walks the remaining roots, instead of Godot's "possible causes" guess.

## Bottom line

Godot's data model is coherent: one reflection DB, scenes as data, signals as data, and good actionable errors. But it was built around "pack the live tree on save" and "the game runs in another process", and much of its complexity is patching around those choices: owner rules, default diffing, path-to-ID retrofit, LiveEditor path replay, editor-only hot reload. Kettle's command-first, always-running, write-on-edit design removes those roots. It wins only if Kettle has persistent IDs everywhere, edits that record overrides directly, missing-type round-tripping, automatic undo inverses, per-file identity, and a hot reload that really keeps game state.
