# Godot and Unity pain points, and Kettle's opportunities

Research date: 2026-12-21. Sources:
- **GitHub search API**: most-upvoted issues in `godotengine/godot-proposals` (feature requests) and `godotengine/godot` (bugs). Counts are thumbs-up reactions.
- **Godot Community Poll 2026 CSV**: 11,195 responses, analysed directly from the raw file. The file is `storage/data/GodotCommunityPoll2026.csv` in `godotengine/godot-website`, downloaded via raw.githubusercontent.com.
- **Web search result snippets** from Unity Discussions, the Godot forum, Reddit mirrors and blogs.

**Could not reach:** WebFetch could not resolve godotengine.org or dev.to, so I could not read the Godot priorities page, the poll result articles or the dev.to postmortem in full. The GitHub API refused `godotengine/godot-website` contents, though raw file access worked. I did not open Reddit or Unity Discussions pages directly. Quotes from those sources come from search snippets, so treat them as anecdotal.

---

## 1. Hard data: where Godot users are unhappy (2026 poll)

Who answered:
- 54.4% used Unity before Godot.
- 77.7% mainly write GDScript and 15.2% C#.
- 63.2% use only the built-in code editor.
- 42.5% do 3D regularly and 46.9% do 2D regularly.

The question asked how satisfied people are with the pace of development in each area. The table counts "Tolerable" plus "Unhappy" as a share of people who gave an opinion ("I don't know" excluded).

| Area | Tolerable + Unhappy | Unhappy alone |
|---|---|---|
| **C#** | **36.2%** (n=4455) | 12.7% |
| Networking | 31.3% | 8.8% |
| Asset Store | 27.4% | 6.2% |
| **Asset import** | **22.2%** (n=8950) | 3.7% |
| Demos | 20.5% | 4.2% |
| **Animation** | **20.4%** | 3.9% |
| XR | 20.1% | 5.0% |
| Mobile | 18.8% | 4.1% |
| Audio | 16.7% | 3.0% |
| GDScript | 15.2% | 4.4% |
| **3D features** | **14.9%** | 3.1% |
| Rendering | 14.4% | 3.3% |
| Physics | 13.9% | 2.7% |
| Performance | 13.4% | 2.6% |
| Editor usability | 11.4% | 2.3% |
| 2D features | **5.6%** | 1.3% |

Among the 1,705 people whose main language is C#, 44.9% rate C# Tolerable or Unhappy, and 18.5% are Unhappy.

**Takeaways:**
- Godot's 2D is close to solved.
- C#, import, animation and 3D are its weak flank.
- Kettle's planned stack (C#, 3D, Jolt) sits exactly on that flank.
- Editor usability is rated well. Godot's editor is "good enough" for its fans, so Kettle has to be clearly better, not just different.
- 17.9% already use agentic coding (Claude Code, Codex) with Godot, and 4.9% use a Godot MCP adapter. The demand for an AI-drivable command layer is real and early.

---

## 2. Godot pain points, ranked by theme

### G1. C# is a second-class citizen (highest dissatisfaction)
- **Web export:** C# projects still cannot export to web. Issue [#70796](https://github.com/godotengine/godot/issues/70796) has 89 upvotes and is open. The official docs say Godot 4 C# projects "cannot be exported to the web platform". Even Android C# support was a top issue: [#68153](https://github.com/godotengine/godot/issues/68153), 221 upvotes.
- **Assembly reload:** reload is fragile. [#78513](https://github.com/godotengine/godot/issues/78513) "Failed to unload assemblies" has 83 upvotes and is open.
- **Hot reload and allocation:** C# hot reloading is proposal [#7746](https://github.com/godotengine/godot-proposals/issues/7746) (101 upvotes). A zero-allocation C# API is proposal [#7842](https://github.com/godotengine/godot-proposals/issues/7842) (342 upvotes). Users report stutters from C# GC in [#105750](https://github.com/godotengine/godot/issues/105750).
- **Editor plumbing:**
  - Creating a signal in the editor writes C# methods *outside the class*: [#18721](https://github.com/godotengine/godot/issues/18721), 48 upvotes.
  - Signal `+=` connections leak when the receiver is freed: [#70414](https://github.com/godotengine/godot/issues/70414).
  - You cannot reference a script by class name: [#15661](https://github.com/godotengine/godot/issues/15661).
  - Custom C# Resources don't appear in the "New Resource" menu: [#27470](https://github.com/godotengine/godot/issues/27470).
- **Missing language features:**
  - Exporting struct fields: proposal [#438](https://github.com/godotengine/godot-proposals/issues/438), 144 upvotes.
  - Strongly typed PackedScenes: [#782](https://github.com/godotengine/godot-proposals/issues/782), 122.
  - C# doc comments in the class reference: [#8269](https://github.com/godotengine/godot-proposals/issues/8269), 188.
  - A unit-testing story: [#432](https://github.com/godotengine/godot-proposals/issues/432).
- **Tooling quality:** a [forum user](https://forum.godotengine.org/t/vscode-c-hot-reloading/116954) found script hot reload "works with GDScript" but not C#. Another commenter called debugger and LSP setup "a pain … very flaky".

**Kettle opportunity:** be the engine where C# is the *only* language and therefore first-class.
- Hot reload of game code in the running game. Kettle has no separate player process, and could use collectible AssemblyLoadContexts or reload in place.
- Typed scene and prefab references, generated so that `scene.Instantiate<Player>()` is checked at compile time.
- Allocation-free engine APIs, matching Kettle's no-per-frame-allocation rule.
- Signals or events that unhook themselves when the owner dies.
- XML doc comments surfaced in the inspector as tooltips.
- An `xunit` story that works out of the box.
- Web is a stretch goal. Godot cannot do it today, so even a later WASM target would be a differentiator.

### G2. Static typing and language ergonomics (GDScript)
The most-upvoted Godot proposals of all time are type-system gaps:
- Nullable types: [#162](https://github.com/godotengine/godot-proposals/issues/162), 894.
- Structs: [#7329](https://github.com/godotengine/godot-proposals/issues/7329), 719.
- Typed dictionaries: [#56](https://github.com/godotengine/godot-proposals/issues/56), 648.
- Interfaces: [#4872](https://github.com/godotengine/godot-proposals/issues/4872), 602.
- Traits ([#6416](https://github.com/godotengine/godot-proposals/issues/6416), 420); union types (420); generics ([#1207](https://github.com/godotengine/godot-proposals/issues/1207)); namespaces; overloading.

**Kettle opportunity:** C# already has all of these. Users are asking for a real language with the iteration speed of a scripting language. Kettle's pitch is "C# with GDScript-speed iteration", so iteration speed (G5) is the part to win.

### G3. Scene and prefab inheritance is confusing
- "Apply changes to base scene" when disabling Editable Children: [#7649](https://github.com/godotengine/godot-proposals/issues/7649), 176.
- Usability of Editable Children: [#3248](https://github.com/godotengine/godot-proposals/issues/3248), 120.
- Duplicating a node gives "a mix of both" instance and copy: [#317](https://github.com/godotengine/godot-proposals/issues/317), 115.
- `Resource.duplicate(true)` doesn't deep-copy: [#74918](https://github.com/godotengine/godot/issues/74918), 114.
- Node unique IDs change on every reimport of an inherited GLB: [#117605](https://github.com/godotengine/godot/issues/117605).

**Kettle opportunity:** make the override model *visible and reversible*:
- Every overridden property is marked inline.
- One click reverts it or pushes it to the base.
- Duplicate offers an explicit choice: "linked instance" or "unique copy".
- Shared-versus-unique resources are shown as a chip in the inspector.

The no-save, command-layer design helps here. "Push override to base" is just a command with undo.

### G4. Editor workflow and code-editor gaps
- Embedding the game window in the editor: [#7213](https://github.com/godotengine/godot-proposals/issues/7213), 526, shipped in 4.4. In-editor live preview of the running scene: [#1864](https://github.com/godotengine/godot-proposals/issues/1864), 169. Consolidating the Run bar: [#14491](https://github.com/godotengine/godot-proposals/issues/14491), 125.
- Multiple monitors: [#28](https://github.com/godotengine/godot-proposals/issues/28), 305. Split script editor: [#414](https://github.com/godotengine/godot-proposals/issues/414). Inspector tabs: [#12270](https://github.com/godotengine/godot-proposals/issues/12270), 153.
- Rename-symbol refactoring: [#899](https://github.com/godotengine/godot-proposals/issues/899), 475. "Renaming anything should rename references": [#3163](https://github.com/godotengine/godot/issues/3163). Code formatter: [#3630](https://github.com/godotengine/godot-proposals/issues/3630).
- Global plugins and add-ons across projects: [#831](https://github.com/godotengine/godot-proposals/issues/831), 374.
- Collision layer and mask presets: [#14322](https://github.com/godotengine/godot-proposals/issues/14322), 176.
- Godot 4 menus are slower than 3.x: [#71795](https://github.com/godotengine/godot/issues/71795).
- Floats in the inspector are rounded to 3 decimals: [#18251](https://github.com/godotengine/godot/issues/18251).
- Undo is unreliable in places:
  - "Undo/Redo symmetry easily breaks when making edits from inspector": [#97376](https://github.com/godotengine/godot/issues/97376).
  - Undo shortcuts don't work reliably: [#54274](https://github.com/godotengine/godot/issues/54274).
  - Undo is not scoped to the current scene: [#6797](https://github.com/godotengine/godot/issues/6797).
- Until 4.7 dev, 3D snapping was grid-only. Vertex snapping landed only in 4.7 dev 3.

**Kettle opportunity:**
- The running game *is* the editor, so #7213 and #1864 (about 700 combined upvotes for "let me see and edit the live game") are Kettle's native state.
- Make undo the backbone. Every edit is a command, so undo can be global, inspectable as a history list, and correct by construction.
- Ship collision-layer presets, vertex and surface snapping, multi-monitor floating panels, and rename-refactors through Roslyn from day one.
- Do *not* lean on a built-in code editor. Integrate with VS Code and Rider instead: only 15% of Godot users write C#, but those who do almost all use an external IDE.

### G5. Import pipeline (22% dissatisfied)
- The `.godot/` cache grows forever: [#17733](https://github.com/godotengine/godot/issues/17733).
- The "Use External" material workflow is broken: [#64853](https://github.com/godotengine/godot/issues/64853).
- Reimport strips materials: [#79779](https://github.com/godotengine/godot/issues/79779).
- Instanced sub-scenes in glTF were lost in 4.0: [#56312](https://github.com/godotengine/godot/issues/56312).
- Users want to import a model *as a mesh* rather than a scene: [#7494](https://github.com/godotengine/godot-proposals/issues/7494).
- The 3D import workflow needed a redesign: [#1823](https://github.com/godotengine/godot-proposals/issues/1823).
- Editor doesn't reload changed resources: [#30302](https://github.com/godotengine/godot/issues/30302).

**Kettle opportunity:**
- Import is a pure function of (source file + settings), cached by content hash. It is never order-dependent and is safe to delete.
- Watch source files and hot-swap in the live game. Edit in Blender, save, and see it in place.
- Material and mesh extraction is one visible toggle with a preview, not a hidden sub-dialog.

### G6. 3D maturity
- Default 3D lighting and environment: [#348](https://github.com/godotengine/godot-proposals/issues/348), 266.
- Terrain: [#6121](https://github.com/godotengine/godot-proposals/issues/6121), 183, and [#445](https://github.com/godotengine/godot-proposals/issues/445), 147.
- A TileMap3D to replace GridMap: [#3518](https://github.com/godotengine/godot-proposals/issues/3518), 228.
- Jolt as the default physics: [#7308](https://github.com/godotengine/godot-proposals/issues/7308), 311, now done.
- Texture and mesh streaming, and motion blur.
- Many CharacterBody3Ds are slow: [#93184](https://github.com/godotengine/godot/issues/93184).
- Postmortems:
  - [Cosmic Trinity Games](https://dev.to/cosmictrinitygames/why-we-switched-from-godot-to-unity-5-hard-lessons-from-an-indie-studio-1ke4) left over "many small annoyances", baked lighting, terrain and mobile export.
  - An [r/gamedev postmortem](https://redlib.hackliberty.org/r/gamedev/comments/1kdozd9/my_first_steam_release_after_55_years_of_gamedev/mqdacxo) called 2D solid and 3D "unstable".
  - [r/Unity3D](https://reddit.birdcat.cafe/r/Unity3D/comments/1k6l34a/people_who_moved_from_godot_to_unity_for_3d) users cite dynamic shadows.

**Kettle opportunity:**
- Good-looking defaults: a sky, a sun and tonemapping in a new scene.
- Robust shadows before fancy features.
- Jolt from day one, which is already decided.
- A terrain tool, which Bards needs anyway.
- A grid and modular-kit placement tool.
- Don't chase feature count. Make the 3D basics stable.

### G7. Animation (20% dissatisfied)
- No easy way to retarget a track path: [#4847](https://github.com/godotengine/godot-proposals/issues/4847).
- Users want to scale keyframes ([#3532](https://github.com/godotengine/godot-proposals/issues/3532)) and copy and paste in AnimationTree ([#8146](https://github.com/godotengine/godot-proposals/issues/8146)).
- A whole new animation editor has been proposed: [#3950](https://github.com/godotengine/godot-proposals/issues/3950).
- Tween transition parameters: [#7802](https://github.com/godotengine/godot-proposals/issues/7802), 137.

**Kettle opportunity:** a dope sheet that edits the *live* character, with retargetable paths by name, box-select and scale, and copy and paste everywhere.

### G8. Chronic stability classes
- Open crash bugs cluster around:
  - X11 threading: [#75308](https://github.com/godotengine/godot/issues/75308).
  - Circular PackedScene references: [#24146](https://github.com/godotengine/godot/issues/24146).
  - C# GC handles on scene change: [#83762](https://github.com/godotengine/godot/issues/83762).
  - Crash on file rename: [#82652](https://github.com/godotengine/godot/issues/82652).
  - Vulkan device-lost errors: [#71929](https://github.com/godotengine/godot/issues/71929).
- GDExtension could not be hot-reloaded in the editor: [#66231](https://github.com/godotengine/godot/issues/66231), 159.
- Loading a resource can run scripts:
  - "Load resources without running scripts": [#4925](https://github.com/godotengine/godot-proposals/issues/4925).
  - `str_to_var` can execute arbitrary code: [#80562](https://github.com/godotengine/godot/issues/80562).
- Godot had about 13.5k open issues at the time of research.

**Kettle opportunity:**
- Data files are pure data and never execute code.
- File rename and move is a tracked command that updates references.
- Detect cycles at import.
- Catch, log and keep running when game code throws. Never take the editor down with the game.

---

## 3. Unity pain points, ranked by theme

### U1. Iteration speed: domain reload and enter-play-mode
- A [Unity Discussions thread](https://discussions.unity.com/t/why-is-domain-reload-sooo-slow-and-will-this-ever-be-fixed/798176) is titled "Why is Domain Reload sooo slow". It reports 12–14 s freezes per script change against about 2 s of actual compilation, and minutes on large projects.
- [Play mode entry](https://discussions.unity.com/t/extremely-slow-entering-play-mode-in-the-latest-unity-2022-3-22-f1/942755) regressed in 2022.3, with reports of about 100 s.
- Unity's [own docs](https://docs.unity3d.com/Manual/ConfigurableEnterPlayMode.html) now recommend turning domain reload off. That forces users to reset static state by hand.
- A creator who built the same game in both engines measured Unity script compile at 15.4 s against Godot's 0.31 s ([Creative Bloq](https://creativebloq.com/3d/video-game-design/unity-or-godot-this-dev-made-the-same-game-twice-to-test-them-both)).

**Kettle opportunity:** this is the single biggest UX win available.
- No play-mode transition at all: the editor lives in the running game.
- Code reload in under a second, with explicit and predictable state rules (`[KeepOnReload]`, or reset-by-default).
- Publish a "time from save to seeing it" metric and keep it under one second.

### U2. Prefab workflow
- Nested prefabs (2018.3) removed the simple Apply button ([thread](https://forum.unity.com/threads/nested-prefab-annoyance.625297/)).
- Overrides live only on the outermost prefab, and applying one can clear outer overrides ([thread](https://forum.unity.com/threads/could-someone-clarify-how-prefab-overrides-work-with-nesting.598273/)).
- Prefab Mode isolation adds clicks; see the critique threads on [page 2](https://discussions.unity.com/t/improved-prefabs-workflow-critique/716001?page=2) and [page 3](https://discussions.unity.com/t/improved-prefabs-workflow-critique/716001?page=3).
- Visualising nested override values is hard ([thread](https://forum.unity.com/threads/visualizing-nested-prefab-override-values-correctly.1105387/)).

**Kettle opportunity:** the same fix as G3.
- Edit prefabs in context, with no separate mode.
- Each override's origin is shown and can be pushed to any level of the chain.

### U3. Two (three) UI systems, none finished
- uGUI, UI Toolkit and IMGUI coexist. Unity's [comparison page](https://docs.unity.com/en-us/engine/current/manual/uitoolkits/ui-system-compare) recommends uGUI for runtime even now.
- In UI Toolkit you "can't directly assign references to a control in the Editor" and "all callbacks must be set up at runtime via scripting" ([migration guide](https://docs.unity3d.com/Manual/UIE-Transitioning-From-UGUI.html)).
- In the Godot proposals, the Control node system is also a sore spot:
  - Set the origin of Controls: [#129](https://github.com/godotengine/godot-proposals/issues/129), 167.
  - Max size: [#1802](https://github.com/godotengine/godot-proposals/issues/1802), 143.
  - Unify Control and Container: [#14222](https://github.com/godotengine/godot-proposals/issues/14222).
  - UI scaling presentation: [#2841](https://github.com/godotengine/godot-proposals/issues/2841).
  - Best-fit font size: [#7750](https://github.com/godotengine/godot-proposals/issues/7750).

**Kettle opportunity:**
- **One** UI system, used for both the editor and the game, so the editor's own polish dogfoods it.
- Flex-style layout, auto-size and min/max, and pivots on every element.
- Events bindable in the inspector *and* in code.
- Designed live on top of the running game.

### U4. Stability, bloat and half-finished features
- Forum threads:
  - "[Concerns Regarding Stability and Quality of Unity 6](https://discussions.unity.com/t/concerns-regarding-stability-and-quality-of-unity-6/1589122)".
  - "[Unity is a Crash Engine, not a Game Engine](https://discussions.unity.com/t/unity-is-a-crash-engine-not-a-game-engine/1690247)".
  - "[Unity has developed the habit of cancelling running systems and replacing them with unfinished ones](https://discussions.unity.com/t/unity-has-developed-the-habit-of-cancelling-running-systems-and-replacing-them-with-unfinished-ones/875136)".
- The editor freezes on Ctrl+S with no changes ([rant thread](https://discussions.unity.com/t/definitely-a-rant-and-shoutout-been-here-for-four-years-and-unity-somehow-gotten-worse/891596)).
- Crash reports get canned "[unable to reproduce](https://discussions.unity.com/t/unfortunately-we-are-not-able-to-reproduce-it-are-you-still-experiencing-this-problem/796302)" replies.
- Unwanted packages in new projects and package churn ([Package Timewasting Manager](https://discussions.unity.com/t/package-timewasting-manager/1543072)).
- Split render pipelines: Built-in, URP and HDRP.

**Kettle opportunity:**
- One pipeline and one input system: no "which one?" decisions.
- No package manager for core features.
- Stability over breadth: never ship a second system beside an unfinished first.
- Crash-proof editing: the no-Save design means a journal or autosave of every command, so a crash loses nothing.

### U5. Import and Library times
- Opening a fresh clone reimports everything, and Library folders reach [hundreds of GB](https://discussions.unity.com/t/library-folder-exploding-causing-crash/1718765.md).
- Unity 6 import is reportedly about 3x slower than 2022.3 ([thread](https://discussions.unity.com/t/unity-6-asset-import-copying-files-extremely-slow/1576780)).
- Some projects ["import for a couple of minutes on each start"](https://discussions.unity.com/t/why-is-unity-importing-assets-for-a-couple-of-minutes-on-each-start/828637).

**Kettle opportunity:**
- Lazy, on-demand import. The project opens immediately, and assets import when first seen, in the background.
- A content-addressed cache that can be shared and is bounded in size.

### U6. Animation (Mecanim)
- Animator graphs sprawl into transition spaghetti, and sub-state machines don't help ([thread](https://discussions.unity.com/t/how-complex-should-mecanim-state-machines-be/57862)).
- A sub-state machine's "Any State" node is global, not local ([thread](https://discussions.unity.com/t/how-does-one-work-around-the-lack-of-a-local-sub-state-machine-any-state-node/603172)).
- Neither code nor graph fully controls transitions ([Q2 2024 status](https://discussions.unity.com/t/animation-status-update-q2-2024/944758?page=2)).

**Kettle opportunity:**
- Code-first animation states, such as a `Play("Run", blend: 0.15f)` style.
- An optional graph *view* that is generated from and debugs the code, rather than a second source of truth.
- Live state highlighting in the running game.

---

## 4. What users love about Godot (Kettle must match)

- **Tiny, instant, no account.** Users say "you can download and install Godot faster than it takes to start up Unity". The editor opens in seconds, with no hub, licence or login ([forum](https://forum.godotengine.org/t/favorite-things-about-godot-coming-from-other-engines/132971)). *Kettle target: cold start to an editable scene in under 2 s, and a single download.*
- **Scenes are nodes, and nesting is uniform.** A level, a prefab and a UI widget are all "a scene", which makes them composable and simple ([Godot docs](https://docs.godotengine.org/en/3.3/getting_started/editor/unity_to_godot.html)).
- **Signals.** One Unity developer calls them "vastly superior to Unity's multiple ways of handling events", with one mechanism wired in the editor or in code ([Kodeco](https://www.kodeco.com/42418371-getting-started-with-godot-for-unity-developers?page=2)).
- **Iteration speed.** GDScript compiles in about 0.3 s, and script hot reload works in the running game.
- **Text scene files** that diff and merge in git.
- **Open and trustworthy.** "Image of Godot" and "Pace of development" are the highest-rated areas in the poll.
- **2D is excellent.** Only 5.6% are dissatisfied.
- **Built-in everything.** 63% never leave the built-in script editor.

## 5. Highest-leverage bets for Kettle (summary)

1. **Zero-wait iteration:** no play-mode switch, and sub-second C# reload in the live game. This beats Unity's U1 and Godot's G1.
2. **Override model you can see:** inline override markers, push or revert at any level, and explicit instance-versus-copy. This beats G3 and U2.
3. **Every edit is a command:** global, reliable undo; no data loss on crash; scriptable by AI agents (18% of Godot users already use agentic tools).
4. **One of each:** one UI system (also used for the editor), one render path, one input system.
5. **First-class C#:** typed scene references, auto-unhooking events, doc-comment tooltips, an allocation-free API and a testing story.
6. **Import that never blocks:** content-hashed, lazy, with live hot-swap from DCC tools.
7. **3D basics that look good by default:** sun and sky, solid shadows, Jolt, terrain, snapping.
8. **Match Godot's lightness:** fast start, small download, text scene files, a signals-equivalent and no account.
