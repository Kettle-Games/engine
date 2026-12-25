# Unity's top gaps: what people want, and how Kettle does better

Written 2026-12-25 by the unity lane. It answers the user's question: for each top gap in
[UnityCompat.md](UnityCompat.md), what do developers want from the feature, and how can Kettle stay compatible with
Unity and familiar to its users while improving the design?

It covers eight gaps: model import, animation, collision events, the character controller, input, event wiring,
everyday object lifetime, and 2D. For each there is what people want, what hurts, what other engines do, and a design.

**How this was researched.** Web searches of Unity Discussions, the issue tracker, Reddit, Godot proposals and
forums, Unreal docs, Asset Store listings and library pages, plus Kettle's own Godot study
(`engine/docs/research/godot/`). Unity's forum pages couldn't be opened from this session, so quotes from them come
from search excerpts. Every claim has its link below.

## The rules every design follows

| # | Rule | Why |
|---|---|---|
| 1 | **A converted game keeps Unity's behaviour.** Anything that behaves differently is new API, or opt-in through a setting the converter writes as Unity's value | Games are tuned against Unity's quirks (Bards' character, timing) |
| 2 | **Never silent.** Every "why didn't it fire / play / draw" has an answer, in the editor and as a query for agents (`kettle … why`) | The most common forum thread in every area is "why doesn't X fire" |
| 3 | **Typed over strings.** Unity's strings still work, but a source generator makes typed names, and a wrong name is a compile error or a logged line | Magic strings are a top complaint for animation, events, input, tags and SendMessage |
| 4 | **Text that merges per property**, with live edits while playing | Goals 1, 6 and 9 |
| 5 | **One core, Unity's names as facades** | Unity's split systems (two inputs, two UIs, Animator vs Playables) are a pain point in themselves |
| 6 | **Nothing allocates per frame.** Pooled event objects, preallocated buffers | Unity's own GC pain (Collision objects, UnityEvent, fake null) |

## Summary

| Gap | The pain people name most | Kettle's main improvement |
|---|---|---|
| Model import | wrong scale and axes; slow reimport; extracting materials | correct units by default; a sidecar of overrides only; materials mapped by slot name; a content-hashed cache |
| Animation | spaghetti graphs; magic strings; can't see why a transition didn't fire | play from code and graph through one mixer; typed names; a transition explainer |
| Collision events | no exit on disable; GC per hit; "why didn't it fire" | exit on disable (opt-in); pooled contacts; `Physics.Explain` |
| CharacterController | `isGrounded` flickers; no platforms, stairs or pushing | built on Jolt's CharacterVirtual: steady ground; stairs, platforms and pushing as opt-in |
| Input | two systems; PlayerInput confusion; rebinding and glyphs left to you; local multiplayer | one input core; rebinding, glyphs and players built in; replay for agents |
| Event wiring | breaks silently on rename; invisible to tools; slow | generated dispatch; rename-safe; "called by" on the receiver; an event trace |
| Object lifetime | fake null breaks `?.`; one tag; pause by `timeScale = 0`; async outlives objects | `obj.Alive()?.`; labels; `Game.paused` with pause modes; owner-bound async |
| 2D | RuleTile setup; six sorting rules; pixel-perfect checklist | terrains for autotiling; one sort key with an explainer; a pixel-art preset; live Tiled and LDtk |

---

## 1. Model import (FBX)

The user decided on 25 Dec: build FBX import in the converter with AssimpNet (D9). Work is under way on `unity`.

**What people want**
- Drop the file in and it's right: scale, up axis and materials with nothing to set. Ten years of
  "Blender → Unity is ×100 / rotated −90°" threads [1][2].
- Save in Blender and see it in the engine at once: Godot's `.blend` import is praised for this [3].
- Projects that open fast and never reimport everything [4]. Godot's own users rate asset import their most-disliked
  area (22% dissatisfied, Kettle's Godot study).
- Materials that survive a reimport without an "extract" step [5].

**What hurts**
- **Scale and axes:** Unity's fix ("Bake Axis Conversion") only came in 2020 [6].
- **Reimport time:** Unity 6 imports are about three times slower than 2022.3 [4]; an FBX with animations went from 5
  to 16 s [7]; Library folders reach hundreds of GB.
- **Extracted materials are cut off** from their source, and remaps get stuck on "None" [5][8].
- **Humanoid:** feet slide and finger detail is lost in muscle space [9].
- **Importer changes break references.** Godot moving to ufbx broke instanced-scene edits because node trees
  changed [10]. The lesson for Kettle: keep names and nesting stable.

**What others do:** Godot is glTF-first, reads FBX with ufbx and `.blend` through Blender. Unreal's Interchange is a
pipeline you can script [11]. Blender itself moved its FBX importer to ufbx.

**Library:** the research ranks ufbx highest for FBX quality [10][12], but it has no NuGet package. The original
AssimpNet is stale: its last release is a 2020 beta, and it has no Apple-silicon build. The maintained fork
**AssimpNetter** has the same API and MIT licence, Assimp 6, and every desktop native, so it is the one used.
Assimp is known to be weaker on FBX animation [13], so the checks test clips on real exporter output. If they fail,
ufbx is the fallback; it needs a native build, so that would be the user's call.

**Design**

| Unity | Kettle | Fixes |
|---|---|---|
| FBX SDK in the editor; Library cache | **The converter reads FBX** and writes Kettle's own `.kmodel`. The player ships no FBX code. Import is a pure function of (bytes + settings) → a cache keyed by content hash, safe to delete and shareable | reimport time; Library bloat |
| A `.meta` of about 100 YAML lines | **A sidecar holding only overrides**, one per line (`scale = 0.01`, `clip Run = 12..40`). The converter writes them from the ModelImporter settings | merges per property; diffs show only real changes |
| Bake Axis Conversion, Use File Scale | **Units and up axis right by default** for new imports. Converted imports keep Unity's result exactly | the ×100 and −90° threads |
| Extract materials, then remap | **Material slots by name:** point a slot at a Kettle material in the sidecar; a reimport never touches it | extraction and stuck remaps |
| Reimport on window focus | **Watch the file and hot-swap it** in the running game | goal 1 |
| Import Activity window | **`kettle import why <file>`**: settings, hash and what changed | goal 5 |
| Humanoid muscle space | **Generic by default.** Humanoid is a bone-name map, detected for Mixamo, Unity and Unreal names; retargeting on rotations, with foot IK | foot slide, lost fingers |

**Keep the same on purpose:** node names, child order and Unity's file IDs for sub-objects, so prefab overrides and
references in converted scenes resolve. Clip splitting by frame range, loop flags and "Take" names. A model placed in
a scene acts as a prefab.

## 2. Animation (Animator)

**What people want**
- **Play a clip from code in one line**, with a fade, without building states. This is why Animancer sells (about
  1,050 favourites) [14]. Unity's own roadmap now promises it [15].
- **A graph for designers** too, layered and nested.
- **To know why a transition didn't fire** [16].
- **State enter and exit hooks** (Godot users miss them).

**What hurts**
- **Spaghetti graphs.** "Any State" is global even inside sub-machines [17].
- **Transition settings are confusing.** Exit time gates conditions; Any State jumps the queue and ignores
  interruption settings [18][19].
- **Magic strings.** Scripts and controllers depend on each other "but never give any clear indication" [20].
- **Events by method name through SendMessage.** "Has no receiver" errors; a trailing space broke one [21].
- **Playables** are "not easily usable" as an animation system [22].

**What others do:** Godot's AnimationTree nests state machines in blend trees, with "travel". Unreal pairs
state machines with Chooser tables and Motion Matching [23]. Indie Unity developers mix Mecanim with Animancer or
`CrossFade` from code.

**Design**

| Unity | Kettle | Fixes |
|---|---|---|
| A controller asset required; Playables for code | **One mixer, two ways in:** the graph, *and* `animator.Play(clip, fade: 0.15f)` returning a handle (weight, speed, time). Both feed the same layers and masks | Animancer's main win, without a second API |
| `.controller` YAML that conflicts | **A text controller format**, one property per line, edited live while playing. The converter writes it from `.controller` | goals 1 and 9 |
| `StringToHash`, magic strings | Strings and hashes still work. **A source generator** makes typed names (`PlayerAnim.Speed`, `PlayerAnim.States.Run`); an unknown name is logged once | typos; hidden coupling |
| Record and replay to debug | **A transition explainer:** a preallocated per-frame trace of why each transition did or didn't fire, shown on the graph and through `kettle anim why <object>` | the biggest debugging gap |
| Global Any State, implicit priority | **"From any state" scoped to a group**, with a visible order. New transitions default to no exit time. Converted transitions keep their settings | Any State abuse |
| SendMessage events | **Events bind to a typed method:** `animator.On("Footstep", handler)`, checked when the clip loads. Events can sit on a state, not only in a clip | "has no receiver" |
| Humanoid muscle space | A bone-name role map, rotation retargeting, foot IK on. `OnAnimatorIK`, `OnAnimatorMove` and `StateMachineBehaviour` keep their names | foot slide |

**Keep the same on purpose:** the Animator API names. Unity's exit-time rule, interruption order and trigger
consumption for converted controllers. Layers, masks, 1D and 2D blend trees, and sub-machines (stored as groups).

## 3. Collision and trigger events

**What people want**
- **Exit events they can trust.** The top trigger complaint [24].
- **No garbage per hit:** Unity made `reuseCollisionCallbacks` the default because of it [25].
- **One event model**, in code or the editor. Godot's signals are praised for this [26].
- **Events as data** for systems and tests, as in Bevy and Rapier [27].

**What hurts**
- **3D sends no OnTriggerExit** when an overlapping collider is disabled or destroyed. Unity calls it by design and
  tells you to keep your own list [24]. Unity's 2D physics has a switch for it (`callbacksOnDisable`); 3D doesn't [28].
- **Rigidbody rules:** a static trigger never sees a static collider; in 2D, kinematic-vs-static sends nothing [29].
- **Methods called by name fail silently:** a typo, or the wrong parameter type.
- **The layer matrix** is the first item on every "not firing" checklist.
- **Others have it worse:** Godot needs contact monitoring turned on [30]; Unreal needs flags on both sides [31].

**Lesson:** a flag you must turn on is the biggest cause of "why didn't it fire". Unity's rule, where writing the
method turns events on, is the easiest to discover. Kettle keeps it, and makes it typed and free.

**Design** (Jolt's contact listener writes into a preallocated buffer; Enter, Stay and Exit come from comparing each
step with the last, in a fixed order)

| Unity | Kettle | Fixes |
|---|---|---|
| `Collision` allocated unless reuse is on | **One pooled `Collision`**, valid during the call. `GetContacts(Span<ContactPoint>)` allocates nothing | GC |
| Methods by name; typos silent | The same names as **virtuals on `Behaviour`**, plus an analyzer for wrong signatures. Dispatch goes only to types that define them, so Stay costs nothing elsewhere | silent typos; Stay cost |
| No exit on disable or destroy (3D) | **`Physics.callbacksOnDisable`**, Unity's 2D name. On for new projects; the converter writes false for 3D | the top trigger pain, opt-in |
| Static triggers can't see static colliders | Unity's rule by default; opt-in `triggerSeesStatic` for level volumes | level design |
| Forum checklists | **`Physics.Explain(a, b)`**: layer matrix, no Rigidbody, both static, disabled, no method defined, not overlapping. Also a panel, a contact overlay and an agent command | the biggest support cost |
| Events only per object | Also **`Physics.ContactEvents`**: a span of struct events per step, for systems and agents | batch code; tests |

**Keep the same on purpose:** names, signatures, fields, `isTrigger`, the layer matrix, and when events run (after
the physics step, once per step). Pair state survives a hot reload, so a reload doesn't fire Enter again.

## 4. CharacterController

**What people want:** a `Move` that just works; slopes, stairs and moving platforms without code; pushing crates and
being pushed; many characters cheaply. Kinematic Character Controller is popular for exactly the platform and slope
handling [32]. Godot users ask for stair stepping [33]. Unreal's controller is used for its moving base [34].

**What hurts**
- **`isGrounded` flickers.** It reflects only the last `Move`, and calling `Move` twice breaks it [35].
- **No moving platforms:** people parent the player to the platform.
- **No pushing** unless scripted in `OnControllerColliderHit` [36].
- **Leaves the ground** walking downhill.
- **Capsule only, Y-up only.**

**Design** (Jolt's `CharacterVirtual`, which JoltPhysicsSharp already wraps: stairs, stick-to-floor, ground velocity,
pushing, any shape and up direction)

| Unity | Kettle | Fixes |
|---|---|---|
| `isGrounded` from the last Move | The same property from Jolt's ground state, with a skin tolerance, so it stays true standing still. Adds `groundNormal`, `groundCollider`, `groundVelocity` | flicker |
| `stepOffset` unreliable | `stepOffset` drives stair walking. New `snapToGround`: 0 when converted, about 0.3 m when new | stairs, downhill |
| No platforms | `rideMovingObjects`, carrying the platform's velocity on jump-off. Off when converted, on when new | KCC's and Unreal's main draw |
| No pushing | `pushStrength` and being pushed by bodies. 0 when converted (those games push in script) | "feels alive" |
| Capsule, Y-up | Extra `up` direction (planets, walls) and box or cylinder shapes | free in Jolt |
| Opaque | A play-mode overlay (ground, contacts, state) and `Explain(controller)` | rule 2 |

**Keep the same on purpose:** `Move` returns `CollisionFlags`; `SimpleMove` applies gravity; `slopeLimit`,
`skinWidth`, `center`, `radius`, `height`. The controller fires triggers but never `OnCollisionEnter`. It has no
gravity of its own. Bards' controller is tuned against Unity's, so the extras stay off for converted games.

## 5. Input

**What people want**
- **`KeyCode` simplicity.** Many go back to legacy input within hours [37].
- **Rebinding of every control, by action:** it is one of the four most-complained-about accessibility issues, and
  Xbox's guideline 107 asks for it [38][39].
- **Prompts that show the right device's buttons:** Valve's "full support" for the Steam Deck requires them [40].
- **Players as the unit** (Rewired's pitch, with no allocation) [41].
- **Contexts:** a "vehicle" map on top of "on foot" (Unreal's Enhanced Input) [42].

**What hurts**
- **Too many ways to read input:** PlayerInput and the generated class don't mix, and the rebind sample doesn't work
  with the generated class [43].
- **Local multiplayer:** Unity says it can't split one keyboard between two players, and project-wide actions don't
  cover it [44].
- **UI input module mix-ups** throw or process input twice [45].
- **Steam Deck:** lost pads, a dead D-pad, swapped glyphs [46].
- **Legacy:** string axes and no way to rebind while playing.

**Design**

| Unity | Kettle | Fixes |
|---|---|---|
| Two systems and a setting to pick one | **One input core.** `Input.GetKey/GetAxis/KeyCode`, `InputAction`, `PlayerInput` and the UI all read the same actions and devices. InputManager.asset becomes actions | no choice to make; legacy games get pads and rebinding |
| Rebinding as sample code | **Built in:** Unity's rebind API; overrides saved per player as a small file; conflict checks; per-action hold-becomes-toggle; an optional stock rebind screen | accessibility |
| Prompts: write your own | **Glyphs built in:** a glyph for an action, per player, for the device last used; `<action=Jump>` in UI text; Steam's own glyphs under Steam Input | Deck |
| PlayerInput, its manager, the generated class | **Players first:** each player owns devices; join, hotplug, reconnect, a split keyboard. PlayerInput becomes a thin layer with Unity's API | local multiplayer |
| A generated wrapper committed to the repository | **A source generator** at build time, the same class shape, nothing committed | stale wrappers; conflicts |
| Maps enabled by hand | The same, plus an optional **context stack** with priority | map juggling |
| No replay | **Replay at device and action level;** `kettle do input press Jump` | goal 5; input tests |

**Keep the same on purpose:** `KeyCode` names; `GetAxis` smoothing vs `GetAxisRaw`; the default axis names
("Fire1"); the `.inputactions` format and control paths; phases, interactions and processors; PlayerInput's
notification modes.

## 6. Event wiring (UnityEvent, handlers, SendMessage)

**What people want:** designers wiring behaviour without code [47]; one way to do events (Godot's signals are
"vastly superior" [26]); seeing connections where they live; rename and find-usages that reach scenes (Rider's top
Unity feature [48]); gamepad-safe buttons.

**What hurts**
- **Rename a method and the button silently does nothing**, with no error [49]. Godot has the same flaw.
- **Invisible to code tools:** Rider must mark every public method "used" [48].
- **Fragile:** swapping the target breaks the call [50].
- **Slow and allocating:** about 7× a C# event in an old benchmark [51].
- **SendMessage:** string names; it searches every component [52].

**Design**

| Unity | Kettle | Fixes |
|---|---|---|
| Kettle ignores `m_PersistentCalls` today | **The converter carries the calls over:** target, method, argument, call state. Persistent calls run first, as in Unity | gap 5: menus that do nothing |
| One YAML blob per event | **One property per call** in the scene text (`onClick[0] = <id>/Menu.Play()`) | merging |
| Reflection, garbage | **A generated dispatch table** (D3): one direct call per wired method. SendMessage and animation events share it. A removed method is a compile error | speed; AOT; silent breakage |
| `<Missing>` after a rename | **Rename-safe:** renames in Kettle rewrite the wiring as one undoable command; outside renames are found by `[FormerlyNamed]`, or reported loudly | silent failure |
| Visible on the sender only | **Visible both ways:** the receiver's inspector lists "called by"; `kettle query callers <Method>` | find usages |
| Hard to debug | **An event trace:** the last N invokes; the editor flashes the wire and can pause on it | "why didn't my button work" |
| Pointer handlers; fragile pad focus | `IPointer*Handler` and the rest with Unity's bubbling, on Kettle.UI's focus system. `onClick` never fires just because navigation came back | gamepad focus bugs |

**Keep the same on purpose:** the UnityEvent API, the inspector row (object, method, one argument), `Button.onClick`,
the handler interface names, SendMessage's options.

## 7. Everyday object lifetime

**What people want**
- **A clear destroyed check that works with `?.`.** Unity's own blog said it would pick a `destroyed` property if it
  started again [53].
- **async that fits the frame:** UniTask has 11.3k stars for allocation-free async, cancellation and leak
  tracking [54][55].
- **Several tags, hierarchical and typo-proof:** six paid multi-tag assets exist [56]; Unreal's Gameplay Tags are
  the model [57].
- **A pause that leaves the UI running:** Godot's `paused` with per-node modes [58].

**What hurts**
- **`?.` and `??` skip the destroyed check:** Microsoft's analyzer and Rider both warn [59].
- **Calls by method name** are slow and break on rename [52].
- **Coroutines:** stop on deactivate but not on disable; fail silently on inactive objects; return no value.
- **async continues after the object is gone;** cancelling prints exceptions [60].
- **`timeScale = 0` as pause** freezes WaitForSeconds and forces UI onto unscaled time [61].
- **In Kettle today,** the game's timeScale and the editor's play speed are one variable.

**Design**

| Unity | Kettle | Fixes |
|---|---|---|
| Fake null; `?.` silently wrong | `if (obj)` and `== null` keep Unity's results (the converter rewrites `== null` to `!obj`). **Add `obj.destroyed` and `obj.Alive()`,** so `enemy.Alive()?.Hit()` works, plus an analyzer with a one-click fix | the property Unity wished it had |
| Destroy at frame end | The same timing (Kettle destroys at once today: fix it). `destroyed` turns true at the call | Unity parity |
| `Invoke("F")`, `SendMessage`, `StartCoroutine("F")` | In the compat library, each name looked up once into a cached delegate. The rewriter turns literal names into typed calls: `Invoke(F, 2f)` | rename safety |
| One string tag | **Labels:** several per object, hierarchical (`Enemy.Flying`), registered in the project with generated names; `tag` reads and writes the first; `CompareTag` checks only that one | paid multi-tag assets |
| Missing yields; silent failures | Every Unity yield, plus yielding a Task or Awaitable. A warning instead of silence | silent logic bugs |
| async on the thread pool (Kettle today) | **A main-thread context** and Unity's `Awaitable` names. **Better: awaits know their owner;** when it dies, the continuation is dropped quietly. Pooled, no allocation, and a live list of each object's tasks for the editor and agents | why people use UniTask |
| Pause = `timeScale = 0` | timeScale stays exactly Unity's. **Add `Game.paused` and a per-object `pauseMode`** (Inherit, Pausable, WhenPaused, Always); UI defaults to Always. The game's scale and the editor's play speed become separate | pause menus without hacks |

**Keep the same on purpose:** Destroy timing, the null results, the coroutine stop rules, `WaitForSeconds` scaled by
timeScale. New behaviour comes through new API only.

## 8. 2D

The user decided (D6): no 2D physics yet. The rest of 2D is still open.

**What people want**
- **Autotiling that's quick to set up.** One developer "switched to Godot purely because of Godot's friendly
  auto-tile" [62].
- **Native 2D:** Godot users are the least unhappy with 2D of any area (5.6%, Kettle's Godot study).
- **Real level editors:** LDtk and Tiled, for auto-layers and typed entities [63].
- **Tight movement:** most platformers write a raycast controller [64].

**What hurts**
- **RuleTile:** slow to set up; placing tiles from code needs a manual refresh; rules break across tilemaps; a paid
  "Better Rule Tiles" asset exists [65].
- **Sorting has six layers of rules,** and the sort axis is project-wide [66].
- **Pixel-perfect needs a checklist,** and it's jitter or blur [67].
- **Sprite atlases** show blank sprites under late binding [68].
- **2D bones are slow** [69].

**Design**

| Unity | Kettle | Fixes |
|---|---|---|
| `Tilemap`, `SetTile`, cell coordinates | The same API. Chunked meshes. **Stored as text per chunk,** a row a line, so it merges | Tilemap merge pain |
| RuleTile | **Terrains first-class** (blob and corner/side matching). Painting stores terrain intent; tiles are derived, so `SetTile` from code refreshes neighbours. Converted RuleTiles become terrains, or run through Kettle's own rule evaluator | the most-cited 2D pain |
| Six sorting rules | Unity's names kept; **one visible sort key** with per-layer Y-sort; "why is A over B?" in the inspector and as a query | hidden rules |
| Pixel Perfect Camera checklist | **A pixel-art preset:** import settings, and a camera that renders low-res and upscales by whole numbers, following the pixel grid with a sub-pixel offset | jitter vs blur |
| Sprite Editor, atlases | Slices as text rectangles; atlases packed automatically at import; Aseprite import | atlas bugs |
| Third-party Tiled and LDtk importers | **Built-in Tiled and LDtk import, watched live:** save in LDtk and the running game updates | only Kettle offers this |
| Floaty Rigidbody2D | After 2D physics is decided: a kinematic `CharacterController2D` with move-and-slide, one-way platforms and coyote time | hand-written controllers |

**Keep the same on purpose:** PPU, Y up, sprites in the XY plane; SpriteRenderer fields; sorting layer names;
`sortingOrder`; SortingGroup; the Tilemap API and Grid layouts. A converted project's sort axis becomes the same
order, so nothing reorders.

---

## Questions for the user

| # | Question | Suggestion |
|---|---|---|
| Q1 | FBX: if Assimp mangles real animation files, may the converter use ufbx (a native build, like Jolt's)? | Yes, as a fallback only |
| Q2 | Should converted games get the improved defaults (exit on disable, steady `isGrounded`, platform riding)? | No; opt-in per project, so converted games feel the same |
| Q3 | Should owner-bound awaits be the default for `async` methods on a Behaviour? | Yes for new code; converted code opts in |
| Q4 | Ship a stock rebind and prompt screen, or only the API? | Ship one in Kettle.UI, replaceable |
| Q5 | Tiled and LDtk files: the source of truth (read-only in Kettle), or converted once? | Source of truth, watched live |
| Q6 | Humanoid: is a bone-name map enough, or must muscle-space clips convert? | Map first; muscle space only if a game needs it |

## Sources

1. https://discussions.unity.com/t/imported-models-from-blender-2-77-are-scaled-x100-in-unity-5-3/167005
2. https://discussions.unity.com/t/wrong-rotation-position-scale-when-exporting-fbx-from-blender/175140
3. https://docs.godotengine.org/en/4.6/tutorials/assets_pipeline/importing_3d_scenes/available_formats.html
4. https://discussions.unity.com/t/unity-6-asset-import-copying-files-extremely-slow/1576780
5. https://docs.unity3d.com/es/current/Manual/FBXImporter-Materials.html
6. https://discussions.unity.com/t/bake-axis-conversion-import-setting/792937
7. https://issuetracker.unity3d.com/issues/performance-regression-importing-an-fbx-model-is-noticeably-slower-when-the-model-contains-animations
8. https://issuetracker.unity3d.com/issues/after-deleting-extracted-material-in-the-assets-import-settings-remapped-materials-is-shown-as-none-material
9. https://discussions.unity.com/t/animation-mismatch-after-setting-rig-to-humanoid/1549784
10. https://godotengine.org/article/introducing-the-improved-ufbx-importer-in-godot-4-3/
11. https://dev.epicgames.com/documentation/unreal-engine/interchange-framework-in-unreal-engine
12. https://aras-p.info/blog/2025/05/08/Blender-FBX-importer-via-ufbx/
13. https://bitbucket.org/Starnick/assimpnet/issues/52/latest-beta-version-loads-animation
14. https://kybernetik.com.au/animancer/docs/introduction/mecanim-vs-animancer
15. https://discussions.unity.com/t/animation-status-update-q1-2025-gdc-roadmap/1614718
16. https://discussions.unity.com/t/debugging-animation-transitions-especially-interruption-failures/673502
17. https://discussions.unity.com/t/how-does-one-work-around-the-lack-of-a-local-sub-state-machine-any-state-node/603172
18. https://docs.unity3d.com/Manual/class-Transition.html
19. https://discussions.unity.com/t/case-893600-any-state-transitions-to-sub-state-machines-ignore-interruption-source/664860
20. https://kybernetik.com.au/animancer/docs/introduction/mecanim-vs-animancer/why
21. https://issuetracker.unity3d.com/issues/error-about-animation-event-not-having-a-receiver-when-the-events-function-field-is-ended-with-a-space
22. https://discussions.unity.com/t/playables-api-performance-concerns/856921
23. https://dev.epicgames.com/documentation/unreal-engine/motion-matching-in-unreal-engine
24. https://docs.unity.com/en-us/engine/6000.3/manual/physics-section/physics-overview/collision-section/collider-interactions/ontrigger
25. https://docs.unity3d.com/ScriptReference/Physics-reuseCollisionCallbacks.html
26. https://www.kodeco.com/42418371-getting-started-with-godot-for-unity-developers?page=2
27. https://rapier.rs/docs/user_guides/bevy_plugin/collider_active_events/
28. https://docs.unity3d.com/ScriptReference/Physics2D-callbacksOnDisable.html
29. https://issuetracker.unity3d.com/issues/rigidbody2d-with-kinematic-rigidbody-will-not-cause-ontriggerenter2d
30. https://docs.godotengine.org/en/latest/classes/class_rigidbody3d.html
31. https://forums.unrealengine.com/t/hit-events-dont-fire-unless-at-least-one-of-the-two-actors-components-have-simulate-physics-enabled/411799
32. https://discussions.unity.com/t/released-kinematic-character-controller/678434
33. https://github.com/godotengine/godot-proposals/issues/2751
34. https://dev.epicgames.com/documentation/en-us/unreal-engine/understanding-networked-movement-in-the-character-movement-component-for-unreal-engine
35. https://discussions.unity.com/t/charactercontroller-isgrounded-is-broken/827807
36. https://docs.unity3d.com/ScriptReference/CharacterController.OnControllerColliderHit.html
37. https://discussions.unity.com/t/should-i-just-go-with-the-old-input-system/1610139
38. https://gameaccessibilityguidelines.com/allow-controls-to-be-remapped-reconfigured
39. https://learn.microsoft.com/en-us/gaming/accessibility/xbox-accessibility-guidelines/107
40. https://partner.steamgames.com/doc/features/steam_controller/getting_started_for_devs
41. https://assetstore.unity.com/packages/tools/utilities/rewired-21676
42. https://dev.epicgames.com/documentation/en-us/unreal-engine/enhanced-input-in-unreal-engine
43. https://discussions.unity.com/t/input-system-generate-c-code-what-its-good-for/814524
44. https://discussions.unity.com/t/how-to-implement-local-multiplayer-with-inputsystem/1612186
45. https://docs.unity3d.com/Packages/com.unity.inputsystem@1.6/manual/UISupport.html
46. https://discussions.unity.com/t/dpad-not-working-on-steamdeck-using-new-input-system/1588185
47. https://docs.unity3d.com/Manual/UnityEvents.html
48. https://www.jetbrains.com/help/rider/Features_Unity.html
49. https://coddy.tech/learn/unity/building_real_games/wiring_in_the_inspector
50. https://issuetracker.unity3d.com/issues/unityevents-break-when-a-different-object-is-assigned
51. https://www.jacksondunstan.com/articles/3335
52. https://github.com/JetBrains/resharper-unity/wiki/Avoid-using-string-based-Method-Invocation
53. https://unity.com/en/blog/engine-platform/custom-operator-should-we-keep-it
54. https://github.com/Cysharp/UniTask
55. https://discussions.unity.com/t/is-unitask-still-needed/1622120
56. https://assetstore-fallback.unity.com/packages/tools/utilities/labeler-multiple-tags-for-gameobjects-245807
57. https://dev.epicgames.com/documentation/en-us/unreal-engine/using-gameplay-tags-in-unreal-engine
58. https://docs.godotengine.org/en/stable/tutorials/scripting/pausing_games.html
59. https://www.jetbrains.com/help/rider/Unity.NoNullPropagation.html
60. https://issuetracker.unity3d.com/issues/taskcanceledexception-is-thrown-when-canceling-a-cancellationtokensource-in-ondestroy
61. https://blog.unity.com/technology/custom-coroutines
62. https://itch.io/post/7231761
63. https://itch.io/post/623458
64. https://discussions.unity.com/t/physics-or-no-physics-for-2d-platformer/936816
65. https://discussions.unity.com/t/alternative-to-rule-tiles/870902
66. https://docs.unity3d.com/Manual/2DSorting.html
67. https://docs.unity3d.com/Manual/urp/2d-pixelperfect.html
68. https://docs.unity3d.com/2022.3/Documentation/Manual/LateBinding.html
69. https://discussions.unity.com/t/poor-performance-of-deformationmanager-lateupdate-with-many-skinned-sprites/945467
