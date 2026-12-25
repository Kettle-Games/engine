# Unity compatibility: where Kettle stands

Written 2026-12-22 by the unity lane. This is an **evaluation only**: nothing was converted or changed. The user wants
to decide how some features should work in Kettle before anything is built.

The page has three parts:

1. **What projects hit first:** a ranked list.
2. **Design questions:** where Kettle shouldn't just copy Unity, with options and a recommendation for each.
3. **The matrix:** every standard Unity feature, with its status in Kettle.

Every status comes from reading the code and the checks, not from a guess. For the parts that differ from Unity,
check.

**How a Unity game reaches Kettle today.** `kettle try <unity folder>` runs `convert-unity`, then builds and plays.
There are three ways a Unity feature gets over:

- **Converter:** `modules/Unity/Kettle.Unity.Import`. It reads scenes, prefabs and assets by Unity class ID. A class
  it doesn't know is skipped with a line in `convert-report.md`.
- **Rewrite:** `ScriptRewriter` and `rewrite-rules.json` (120 rules). They rewrite the game's C# to compile against
  Kettle. A Unity name Kettle doesn't have is a compile error.
- **Runtime:** Unity-named types in Kettle's own API, such as `Behaviour`, `Rigidbody`, `Animator` and `AudioSource`.

A feature only works when all three of those carry it. Most gaps below are one missing leg.

For each top gap, what developers want from it and how Kettle can improve on Unity's design while staying
compatible: [UnityCompatDesign.md](UnityCompatDesign.md).

## 1. What most Unity projects would hit first

Ranked by how many ordinary projects hit each one, and how hard it hits.

| # | Gap | Effect | Size |
|---|---|---|---|
| 1 | **FBX models** ~~aren't read~~ **read since 25 Dec** (meshes, skinned meshes, clips; see D9) | most 3D scenes came over nearly empty | XL |
| 2 | **Collision and trigger messages** (`OnCollisionEnter`, `OnTriggerEnter`, `Collision`) | scripts don't compile | L |
| 3 | **Animator** in scenes, `.controller`, `.anim` aren't converted | nothing animates | L |
| 4 | **Legacy Input**: `GetKey`, `KeyCode`, mouse, `Fire1`, `GetAxisRaw`, InputManager.asset | small games don't compile | M |
| 5 | **Buttons wired in the inspector** (UnityEvent persistent calls) | menus do nothing, silently | M |
| 6 | **Common names missing**: `Rigidbody.velocity`, `Ray`, `ScreenPointToRay`, `Time.timeScale =`, tags, `Invoke`, `SendMessage` | compile errors in most projects | S each |
| 7 | **Coroutine yields**: `WaitUntil`, `WaitForSecondsRealtime`, `WaitForEndOfFrame`, `WaitForFixedUpdate` | each waits one frame, silently | S |
| 8 | **CharacterController** | most FPS and third-person controllers are dead | L |
| 9 | **2D**: SpriteRenderer isn't converted, no sprite sheets, Physics2D or Tilemap | every 2D game is blocked | XL |
| 10 | **Material maps**: normal, occlusion, metallic, emission maps dropped; Unlit drawn lit; script materials untextured | games look flat and wrong | M |
| 11 | **ParticleSystem** in scenes isn't converted | effects vanish | L |
| 12 | **Unity's null** (`== null` after Destroy) and Destroy running at once instead of at frame end | silent logic bugs | M |
| 13 | **Audio**: OGG and MP3 aren't read, no AudioMixer | most sounds are missing | M |
| 14 | **Project settings**: tags, layer names, collision matrix, gravity, fixed step | `NameToLayer("Enemy")` returns -1 | S |
| 15 | **Cinemachine** | camera rigs are lost | L |
| 16 | **Baked lighting and sky**: lightmaps, probes, skybox, ambient | scenes look dark or flat | XL |

**Quick wins.** Each is about a day or less, and together they fix most compile errors in small projects:

- `Rigidbody.velocity`, `Time.timeScale` setter, `Ray`, `ScreenPointToRay`, `ScreenToWorldPoint`, `RaycastAll`,
  allocating `Overlap*`, `CapsuleCast`
- `Animator.SetInteger`, `StringToHash`, `GetCurrentAnimatorStateInfo`
- the missing yield types, `StartCoroutine(string)`, `[AddComponentMenu]`, `Application.platform`
- `LoadScene(int)` and `buildIndex`; `GetComponent<IInterface>()` (drop the `Behaviour` constraint)
- reading TagManager, DynamicsManager and TimeManager
- converting orthographic cameras and capsule direction (both are converter bugs)
- converting LODGroup and URP camera stacks (the runtime already has them)

**Silent failures.** These are worse than compile errors, because nothing says what was lost:

- A Unity message Kettle has no virtual for (`OnApplicationQuit`, `OnBecameVisible`, `OnCollisionEnter`, …) stays
  a plain method that is never called.
- An unknown yield waits one frame.
- Inspector-wired events are dropped.
- `== null` after Destroy stays false.

The first fix is to have `scripts-report.md` list each of these, before building any of the features.

## 2. Design questions

Each question (D1–D23) has 2–3 options, a recommendation (**Rec.**) and who builds it. "Yours" means it needs the user's
decision.

### D1. Where Unity's oddities live

Unity has API that Kettle's own users shouldn't need: `SendMessage`, `Invoke("Name")`, `StartCoroutine("Name")`,
string tags, fake null.

| Option | What it means |
|---|---|
| a | Add them all to Kettle's runtime API |
| b | A **compat library** (`Kettle.Unity.Runtime`) that only converted games reference |
| c | The rewriter turns them into Kettle idioms at conversion |

**Rec.:** b + c. The rewriter handles what can be done mechanically (`Invoke("F", 2)` becomes a coroutine call;
`x == null` becomes `!x` on objects). The compat library holds what has to stay Unity-shaped. Kettle's own API stays
clean.

### D2. Unity's null and Destroy timing

| Option | What it means |
|---|---|
| a | Overload `==` on `Object`, as Unity does (slow, and a known Unity trap) |
| b | Rewrite `obj == null` to `!obj` wherever the compiler sees an Object type |
| c | Leave it as it is (silent bugs) |

**Rec.:** b. Separately, Destroy should take effect at the end of the frame, as in Unity. That is also safer, and
it's the engine lane's call.

### D3. Messages called by name

`SendMessage`, `BroadcastMessage`, animation events and UnityEvents wired in the inspector all call a method by name.

| Option | What it means |
|---|---|
| a | Reflection at run time (allocates; trimmed builds lose the methods) |
| b | The converter generates a dispatch table per game (name → delegate) |
| c | Turn them into interfaces |

**Rec.:** b. It allocates nothing, survives ahead-of-time builds, and works for events wired in the inspector too.

### D4. Collision and trigger events

| Option | What it means |
|---|---|
| a | Unity's messages, with a `Collision` object reused per call (Unity's "reuse collision callbacks") |
| b | A Kettle contact list that games read each step |
| c | Both: b underneath, a on top |

**Rec.:** c. Jolt's contact listener fills a per-step buffer, and the Unity messages are dispatched from it with
nothing allocated.

### D5. CharacterController

| Option | What it means |
|---|---|
| a | Jolt's CharacterVirtual, with Unity's names and behaviour on top |
| b | Kettle's own swept capsule |

**Rec.:** a. Match `Move`, `isGrounded`, `stepOffset`, `slopeLimit`, `skinWidth` and `OnControllerColliderHit`.

### D6. 2D physics

**Decided 25 Dec:** not yet (option c). No 2D physics until a 2D game needs it.

Unity uses Box2D for 2D. The standing decision "physics stays on Jolt" was made for 3D.

| Option | What it means |
|---|---|
| a | Box2D v3 through a C# port on NuGet (MIT): the same feel as Unity's 2D |
| b | Jolt with Z locked: one engine, but a different feel, and no edge or composite shapes |
| c | No 2D physics for now |

**Rec.:** a, as an optional module. It needs the user's OK because it adds a second physics engine.

### D7. Input

Unity has two input systems: the legacy Input Manager and the Input System package. Kettle already copies the
Input System.

| Option | What it means |
|---|---|
| a | One input core. Legacy `Input.*` becomes a facade over actions generated from InputManager.asset; `KeyCode` maps to the keyboard |
| b | Two separate facades |

**Rec.:** a. Add PlayerInput (L) after that.

### D8. Animation: Mecanim or something simpler

| Option | What it means |
|---|---|
| a | All of Mecanim: layers, masks, sub-state machines, 2D blend trees, humanoid muscle space |
| b | Import `.controller` into Kettle's own state machine: sub-machines flattened; layers, masks and 2D blend added; humanoid only as a bone-name map |
| c | Code-first: controllers become C# |

**Rec.:** b, stored as Kettle's own text files so they merge (goal 9). Humanoid retargeting comes later, and only if a
game needs it. `StateMachineBehaviour`, `OnAnimatorMove` and IK go in as virtuals.

### D9. Reading FBX

**Decided 25 Dec:** FBX is needed. Option a, AssimpNet in the converter only (the unity lane builds it).

| Option | What it means |
|---|---|
| a | AssimpNet (MIT over Assimp, which is BSD) on NuGet, used by the converter only |
| b | ufbx (MIT, C): the best FBX reader, but it's a native build like Jolt's |
| c | Ask users to export glTF |

**Rec.:** a, editor-side only. The model becomes Kettle's own model at conversion, so the player ships no FBX code.

**Progress (25 Dec, unity lane): built**, in `Kettle.Unity.Import/UnityFbx.cs`, checked by `unity-fbx` (picture:
`engine/docs/status/unity-fbx.png`).

- **Library:** AssimpNetter 6.0.5, the maintained fork of AssimpNet (the original's last release is a 2020 beta with
  no osx-arm64 library). The package carries win-x64, linux-x64 and osx-arm64 libraries and both licences. It's
  pinned at 6.0.5 because 6.0.6's Linux library needs a newer glibc than Ubuntu 24.04 has.
- **How it works:** each .fbx (and .obj, .dae, .3ds) is read as the prefab Unity makes of it, under Unity's own file
  IDs. So scenes and prefabs that place a model, override its parts or name its meshes convert as text prefabs do.
- **Brought over:**
  - static meshes, with each material as a sub-mesh;
  - skinned meshes (bones, weights, bind poses) as Kettle's SkinnedMeshRenderer, bound to the scene's bones;
  - clips, cut by frame range from their take as the meta says, written to `animations/…kmodel`;
  - MeshColliders on FBX meshes.
- **From the .meta:** the scale (`globalScale`, `useFileScale`, or the last scale Unity worked out), material remaps,
  the legacy material search, which clips, and whether to import animation.
- **Axes:** a Z-up file lands as a Y-up one does.
- **Checked on a real character:** NaughtyCharacter's Ellen, locally, not committed.
- **Not yet:**
  - clip events and loop flags;
  - playing the clips (that needs the Animator and `.controller` conversion, D8);
  - blend shapes, and cameras and lights inside FBX;
  - .tif textures, which Ellen's materials use (StbImage can't read them);
  - file IDs: deeper objects in newer metas with no ID table (Unity 2019.3 on) use a best guess of Unity's hashed
    IDs. The root's and the meshes' IDs follow Unity's form.

### D10. Materials and shaders

| Option | What it means |
|---|---|
| a | Copy Unity's shaders (not allowed by their licences anyway) |
| b | Map Standard, URP Lit, Simple Lit, Unlit and Particles onto Kettle's material models with every map; add an unlit model |
| c | Translate ShaderLab and ShaderGraph |

**Rec.:** b. Custom shaders keep going through `shader-map.json`, with a named "not yet". Later, ShaderGraph's
common nodes could translate into Kettle's surface hooks (L), with the render lane.

### D11. Baked lighting

| Option | What it means |
|---|---|
| a | Import Unity's lightmaps (EXR) and probes as they are |
| b | Kettle bakes its own from the converted scene |
| c | Runtime GI only |

**Rec.:** a first, because it keeps the game's look. b is the render lane's long-term work.

### D12. Post-processing

Kettle already has blended volumes. **Rec.:** convert both URP VolumeProfiles and Post Processing v2 profiles onto
them, keeping one volume system. Add the missing effects (motion blur, grain, chromatic aberration) with the render
lane.

### D13. UI

One UI system is already decided ([UI.md](UI.md)), with uGUI as a thin layer over it.

| Option for UI Toolkit | What it means |
|---|---|
| a | Read UXML and USS into Kettle's `Ui` tree (it is already flexbox with style sheets) |
| b | Skip UI Toolkit |

**Rec.:** a, later. It maps more cleanly than uGUI does. Before that, add the pointer handler interfaces
(`IPointerClickHandler` …), legacy `Text`, Dropdown, TMP rich text and per-text fonts.

### D14. Cameras and cutscenes (Cinemachine, Timeline)

| Option | What it means |
|---|---|
| a | Copy Cinemachine and Playables |
| b | A small Kettle camera rig (priority, blend, follow, look-at, orbit) that Cinemachine 2 and 3 convert onto; later a Kettle sequencer for Timeline's common tracks |
| c | Leave both to each port |

**Rec.:** b. Cinemachine is very common; Timeline less so.

### D15. Navigation

| Option | What it means |
|---|---|
| a | DotRecast (MIT, a C# port of Recast and Detour, on NuGet): bake in Kettle from the converted geometry |
| b | Read Unity's baked NavMesh (binary) |
| c | Skip it |

**Rec.:** a. Agent settings come from NavMeshSurface and the navigation settings. `NavMeshAgent` keeps Unity's names.

### D16. Prefabs and variants

Today prefab instances are flattened into the scene, and the link to the prefab is lost.

| Option | What it means |
|---|---|
| a | Keep flattening |
| b | Kettle prefab files with overrides per property (fits goal 9's merging); a variant is a prefab whose base is another prefab |

**Rec.:** b, designed with the engine and editor lanes. It is the biggest structural question here.

### D17. Tags and layers

| Option | What it means |
|---|---|
| a | One string tag per object, as in Unity |
| b | Kettle **labels** (several per object), where Unity's `tag` reads and writes the first |

**Rec.:** b. Layer names, the collision matrix and tags come from TagManager and DynamicsManager into
`kettle.project.json`.

### D18. Audio

**Rec.:**

- OGG through NVorbis (MIT) and MP3 through NLayer (MIT), decoded at conversion or at load.
- AudioMixer groups become Kettle buses with volume and effects; snapshots become bus presets.

### D19. Terrain

Kettle has its own terrain, with layers, woods and grass. **Rec.:** convert Unity's splat maps, trees and details
into Kettle's own layers, props and grass rather than copying `TerrainData`. Add the Unity-named setters
(`SetHeights`, `SetAlphamaps`) as a facade.

### D20. 2D tiles and sprites

| Option | What it means |
|---|---|
| a | A Kettle Tilemap (chunked meshes); RuleTiles resolved at conversion |
| b | Bake tilemaps into sprite batches (no editing afterwards) |

**Rec.:** a, with the render lane. Add sorting layers, sprite sheets, point filtering and sprite animation curves
alongside.

### D21. async and Awaitable

**Rec.:** a main-thread `SynchronizationContext` pumped once a frame, plus an `Awaitable` facade. Today `await`
continues on the thread pool. Size M, engine lane.

### D22. What not to carry

| Feature | Rec. |
|---|---|
| IMGUI (`OnGUI`) | Skip; the report names it. Maybe a minimal label-and-button version later, for debug screens |
| Addressables | Skip; convert to Resources-style paths |
| UnityEditor in game code | Leave to the port; the report lists each use |
| Area lights, occlusion culling, static batching | Skip; they don't change how a game plays |

### D23. Editing in both Unity and Kettle (Bards first)

For now the user edits Bards in both editors. Unity stays the source. The converted project
(`Kettle-Games/bards-kettle`) gets edited in Kettle too. Converting from Unity again must not lose Kettle's edits.

**What already makes this possible:**

| Part | Where |
|---|---|
| Stable IDs: each object's ID is a hash of its Unity scene GUID and file ID | `Conv/UnityConverter.cs` `Id()` |
| A three-way merge of scenes, prefabs and JSON by object and component ID, one property at a time | `kernel/Kettle.Kernel/Merge.cs` (goal 9) |
| A `kettle` git merge driver, conflicts in the Changes panel | `kettle merge-driver`, `changes-*` checks |
| Kettle edits are kernel commands with history | goal 6 |

**The options:**

| Option | How | For | Against |
|---|---|---|---|
| **A. Replay** | Kettle's edits are kept as kernel commands keyed by stable IDs, and replayed onto each new conversion | uses the history as it is | commands depend on what came before them; the list only grows; hard to see what's kept |
| **B. Vendor branch** | bards-kettle keeps a `unity` branch of pure conversions. A reconversion commits there, then is merged into `main` with Kettle's merge | the parts exist; plain git; every change reviewable | needs the last pure conversion kept (the branch) |
| **C. Overlay files** | the converted scene is never edited; Kettle writes its edits to a separate overrides file per scene | clean split | every scene becomes two files; the editor and kernel must write to the overlay; doesn't fit the one-file format |

**Rec.: B.** It is how vendor branches already work in git, and Kettle has the merge.

**How B works:**

1. `kettle try --update` (or a new `kettle reconvert`) converts into the `unity` branch. It records the Unity commit
   and the converter's version, and commits.
2. That commit is merged into `main`.
   - Scenes, prefabs and JSON merge property by property through the `kettle` driver.
   - A property only Unity changed is taken. One only Kettle changed is kept. Both changed: a conflict.
3. Conflicts keep Kettle's value until the person picks, and they show in the Changes panel and a report. The
   person is asked when:
   - both sides changed the same value;
   - Unity deleted an object Kettle edited;
   - Kettle deleted an object Unity changed;
   - a Kettle-added child's Unity parent is gone.
4. A converter upgrade also shows up as changes on the Unity side. Only values Kettle also edited become questions,
   which is right.

**Scripts:**

| Case | What happens |
|---|---|
| Edited in Unity only | The rewrite is deterministic, so the new output replaces the old (git's text merge) |
| Edited in both | Git's line merge of the rewritten files; overlaps are ordinary git conflicts |
| Kettle takes a script over for good | It moves into the port's `replacements/`; the Unity copy is ignored from then on |
| Scripts only Kettle has | Live in a folder the converter never writes |

**Who owns what** (one rule per file or object):

| Owner | Meaning |
|---|---|
| Unity | The converter writes it; Kettle edits merge on top |
| Kettle-only | Never written by the converter (new objects, scripts and files) |
| Adopted | Was Unity's; the converter stops writing it (`drop`/`replacements` in port.json, or a per-object flag) |

**What can't round-trip:**

- Kettle's edits never go back into Unity. Bards' Unity project is read-only.
- Kettle-only features have no Unity form: terrain brushes and layers, props, Kettle shaders and details, labels.
- Converted binaries (models, pictures, audio) merge as whole files. Kettle edits to them become conflicts, unless
  the file is adopted.
- Values the converter only approximates (averaged vertex colours, a capsule made upright) can be edited in Kettle.
  Unity's change to the source then comes back as a conflict.
- IDs change when Unity re-creates an object rather than editing it:
  - moving it to another scene;
  - unpacking and re-making a prefab;
  - restructuring a prefab, which renumbers instance file IDs.

  Kettle's edits on such an object become "object deleted" conflicts. Merge's path matching could offer to carry
  them over.

**Needed before this is safe:**

- A check that converting the same Unity commit twice gives byte-identical files (`unity-reconvert-stable`).
- A check that edits a converted scene in Kettle, changes the Unity source, reconverts, and expects:
  - the Kettle edit kept;
  - Unity's other change taken;
  - one conflict where both sides changed the same value.

  Fixture: a small hand-made Unity project in the checks, as `unity-convert` uses today.
- The unity lane (converter, `--update`) and the net lane (merge, Changes panel). Size: M–L.

## 3. The matrix

Status is **works**, **partial** or **missing**. Size to close: **S** is hours, **M** a day, **L** days, **XL** a
week or more.

Path abbreviations:

- `Live/` = `engine/runtime/Kettle.Core/Live`
- `Conv/` = `engine/modules/Unity/Kettle.Unity.Import`
- `Phys/` = `modules/Physics/Kettle.Physics`
- `Anim/` = `modules/Animation/Kettle.Animation`
- `Snd/` = `modules/Audio/Kettle.Audio`
- `UGUI/` = `modules/GameUI/Kettle.GameUI/Unity`
- `Rend/` = `modules/Render/Kettle.Render`
- `Terr/` = `modules/Terrain/Kettle.Terrain`
- `ISys/` = `modules/Input/Kettle.Input/Unity`

Checks are the names in `engine/checks` (`[Check("…")]`).

### Scripting lifecycle and messages

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Awake … OnDestroy, in Unity's order | works | `Live/Behaviour.cs`, `LiveScene.cs` | phases, active-objects | – |
| OnValidate | works | `Live/Behaviour.cs` | runtime-stopped | – |
| `enabled` | works | `Live/Behaviour.cs`; converter | phases | – |
| [DefaultExecutionOrder] | works | rule → `[Order]` | phases | – |
| Script order in `.cs.meta` | missing | – | – | S |
| [ExecuteAlways] | works | `Live/PlayState.cs` | runtime-stopped | – |
| OnApplicationQuit/Pause/Focus | partial | `Application.cs` events; not dispatched | – | S |
| Reset | missing | – | – | S |
| OnBecameVisible/Invisible | missing | – | – | M |
| OnDrawGizmos, Gizmos | partial | `Live/Gizmos.cs` (draws nothing) | – | M |
| OnGUI (IMGUI) | missing | – | – | XL |
| SendMessage, BroadcastMessage | missing | – | – | M |
| Invoke, InvokeRepeating, CancelInvoke | missing | – | – | S |

### Coroutines and async

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| StartCoroutine(IEnumerator), Stop*, nesting | works | `Live/Coroutines.cs` | unity-coroutines | – |
| `yield return null`, WaitForSeconds | works | same | unity-coroutines | – |
| StartCoroutine(string) | missing | – | – | S |
| WaitForSecondsRealtime | missing (waits 1 frame) | – | – | S |
| WaitForEndOfFrame, WaitForFixedUpdate | missing (waits 1 frame) | – | – | S |
| WaitUntil, WaitWhile, CustomYieldInstruction | missing | – | – | S |
| async/await on the main thread, Awaitable | missing | – | – | M |

### GameObject, Transform, components

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| GameObject → `Entity` (rewritten) | works | rules | unity-rewrite | – |
| `new GameObject`, AddComponent | works | `Live/Entity.cs` | unity-scenes | – |
| GetComponent(s), InChildren, InParent | partial | `Live/Entity.cs` (no interfaces, no `Type`; includeInactive ignored) | unity-names | S |
| [RequireComponent] | works | `Live/Entity.cs` | unity-ui | – |
| SetActive, activeSelf, activeInHierarchy | works | `Live/Entity.cs` | active-objects | – |
| Layers | partial | built-in names only | physics-ball | S |
| Tags, CompareTag, FindWithTag | missing | converter drops `m_TagString` | – | M |
| GameObject.Find (static) | partial | `LiveScene.Find` only | – | S |
| Instantiate (all overloads) | works | `Live/Object.cs`, `Cloning.cs` | unity-object, unity-prefabs | – |
| Destroy, DestroyImmediate | partial | `Live/Object.cs` (immediate, not at frame end) | unity-object | M |
| DontDestroyOnLoad | works | `Live/Persistent.cs` | unity-scenes | – |
| Transform: hierarchy, spaces, LookAt, Rotate, Translate | works | `Live/Behaviour.cs` | transform-spaces | – |
| RotateAround, DetachChildren, hasChanged | missing | – | – | S |

### Prefabs

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Instances with overrides, removed parts | works (flattened) | `Conv/UnityPrefabs.cs` | unity-yaml, unity-convert | – |
| Nested prefabs | works | same | bards-convert | S (own check) |
| Variants | partial (unchecked) | same | – | S |
| Prefab from a script field → Instantiate | works | `Live/Prefabs.cs` | unity-prefabs | – |
| FBX model placed as a prefab | works | `Conv/UnityFbx.cs` | unity-fbx | – |
| Prefab via Resources.Load | missing | – | – | S |
| Kettle prefab files with links kept | missing | – | – | L (D16) |

### Scenes and SceneManager

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| LoadScene(name), Single and Additive | works | `Live/SceneManager.cs` | unity-scenes | – |
| sceneLoaded, active scene, GetSceneAt … | works | same | unity-scenes | – |
| [RuntimeInitializeOnLoadMethod] | works | same | unity-scenes | – |
| LoadScene(int), buildIndex | missing | – | – | S |
| LoadSceneAsync, AsyncOperation | missing | – | – | M |
| UnloadSceneAsync | partial (returns nothing) | same | unity-scenes | S |

### ScriptableObject and Resources

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| ScriptableObject, CreateInstance | works | `Live/ScriptableObject.cs` | unity-assets | – |
| `.asset` data converted | works | `Conv/UnityConverterAssets.cs` | unity-assets | – |
| Resources.Load | partial (data, pictures, sprites, shaders) | `Live/Assets.cs` | unity-assets | S |
| Resources.LoadAll, LoadAsync | missing | – | – | S |
| Addressables | missing | – | – | XL |

### Time

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| time, deltaTime, unscaled*, fixed*, frameCount | works | `Live/Behaviour.cs` | unity-coroutines | – |
| `Time.timeScale = x` | partial (setter is internal) | same | – | S |
| smoothDeltaTime, maximumDeltaTime | missing | – | – | S |
| TimeManager.asset (fixed step) | missing | – | – | S |

### Input

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| GetAxis, GetButton | partial (4 names; "Fire" not "Fire1") | `Live/Input.cs` | input-replay | M |
| GetKey*, KeyCode | missing | – | – | M |
| mousePosition, GetMouseButton*, scroll | missing | – | – | S |
| Touches | missing | – | – | M |
| InputManager.asset | missing | – | – | M |
| Input System devices, InputAction | works | `ISys/` | unity-input | – |
| `.inputactions`, InputActionReference | works | `ISys/Actions.cs`; converter | unity-input | – |
| PlayerInput component | missing | – | – | L |
| Generated wrapper classes | partial | `ISys/Actions.cs` | – | S |

### PlayerPrefs, Application, Screen, Cursor

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| PlayerPrefs | works | `PlayerPrefs.cs` | unity-names | – |
| Application: Quit, targetFrameRate, paths, isPlaying | works | `Application.cs` | unity-odds | – |
| Application: platform, version, dataPath | missing | – | – | S |
| Screen, Cursor, QualitySettings | works | `Live/Display.cs` | unity-core | – |
| safeArea, orientation | missing | – | – | S |

### Serialization

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Public, [SerializeField], [NonSerialized] | works | `Live/ComponentTypes.cs` | unity-names | – |
| [FormerlySerializedAs] | works | converter + runtime | unity-convert | – |
| [Serializable] classes, lists, arrays | works | `Conv/UnityConverterFields.cs` | unity-assets | – |
| [SerializeReference] | missing | – | – | L |
| UnityEvent from code | works | `Live/Events.cs` | guard | – |
| UnityEvent wired in the inspector | missing | `m_PersistentCalls` ignored | – | M |
| Unity's null after Destroy | partial (`if (obj)` only) | `Live/Object.cs` | unity-object | M |
| JsonUtility | works | `Live/JsonUtility.cs` | unity-core | – |

### Editor attributes and editor code

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| [Tooltip], [Range], [Min], [HideInInspector] | works | `Live/ComponentTypes.cs` | unity-names | – |
| [Header], [Space], [TextArea] | partial (inspector ignores) | `Live/FieldAttributes.cs` | – | S |
| [ContextMenu], [CreateAssetMenu], [DisallowMultiple…] | partial (compile only) | same | – | S |
| [AddComponentMenu] | missing (compile error) | – | – | S |
| `#if UNITY_EDITOR`, Editor folders | works (left out) | `Conv/ScriptRewriter.cs` | bards-convert | – |
| UnityEditor outside `#if` | missing | – | – | M |

### Physics 3D (Jolt)

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Rigidbody: mass, gravity, kinematic, constraints, continuous | works | `Phys/Components.cs`; converter | physics-ball | – |
| `velocity` (older name) | missing | only `linearVelocity` | – | S |
| `linearDamping` (Unity 6 name) | missing | only `drag` | – | S |
| AddForce, AddTorque | partial (no AtPosition, Relative, Explosion) | same | physics-ball | S |
| MovePosition on dynamic bodies | partial (teleports) | same | – | S |
| Interpolation | partial (kept, not used) | same | – | M |
| Box, Sphere colliders | works | same; converter | physics-ball | – |
| Capsule | partial (converter forces upright) | converter | physics-ball | S |
| MeshCollider | works (`.asset` and FBX meshes) | converter | bards-convert | – |
| Terrain collider | works | `Terr/Terrain.cs` | terrain-scene | – |
| Physics materials | missing (all 0.6 friction) | – | – | M |
| Triggers as volumes | works | `Phys/PhysicsSystem.cs` | physics-ball | – |
| OnTrigger*, OnCollision*, Collision | missing | – | – | L |
| Joints | missing | – | – | XL |
| CharacterController | missing | – | – | L |
| Raycast, SphereCast, CheckSphere, NonAlloc queries | works | `Phys/Components.cs` | physics-ball | – |
| Ray, RaycastAll, CapsuleCast, allocating Overlap* | missing | – | – | S |
| IgnoreCollision | works | `Phys/Penetration.cs` | unity-core | – |
| Collision matrix, gravity from DynamicsManager | partial (runtime only) | – | – | S |

### Physics 2D

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Rigidbody2D, all 2D colliders | missing | – | – | XL (D6) |
| OnCollisionEnter2D, OnTriggerEnter2D | missing | – | – | L |
| Physics2D queries, effectors, 2D joints | missing | – | – | L |

### Navigation

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| NavMesh data, NavMeshSurface | missing | – | – | XL (D15) |
| NavMeshAgent, NavMeshObstacle | missing | – | – | XL |
| SamplePosition, CalculatePath | missing | – | – | M |

### Terrain

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Heights | works | converter; `Terr/TerrainData.cs` | terrain-data, bards-convert | – |
| SampleHeight, heightmapTexture | works | `Terr/Terrain.cs` | terrain-scene | – |
| Splat maps, several layers drawn | missing | only layer 0 drawn | – | L |
| TerrainLayer maps (normal, mask) | partial | converter | terrain-layers | M |
| Trees, details from Unity | missing (Kettle's own exist) | `Terr/TerrainScatter.cs` | terrain-woods | L |
| SetHeights, SetAlphamaps | missing (Kettle's brush API exists) | `Terr/TerrainEdits.cs` | terrain-brush | M |

### Animation

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Animator runtime: states, transitions, float/bool/trigger, 1D blend | works | `Anim/Animator.cs`, `StateMachine.cs` | animation-animator | – |
| Animator in scenes (class 95) | missing | converter skips | – | M |
| `.controller` reader | missing | – | – | L |
| `.anim` reader, non-transform curves | missing | – | – | L |
| Clips from FBX | partial (written as .kmodel clips; not played yet, no events) | `Conv/UnityFbx.cs` | unity-fbx | M (D8) |
| Clips from glTF | partial (not wired to Animator) | `Rend/Import/GltfImport.cs` | skin-import | S |
| SetInteger, StringToHash, GetCurrentAnimatorStateInfo | missing | – | – | S |
| Play, CrossFade | partial (no layer or hash) | `Anim/Animator.cs` | animation-animator | S |
| Layers, masks, sub-machines, 2D blend | missing | – | – | L |
| Animation events calling methods | partial (name only) | `Anim/Clip.cs` | animation-animator | M |
| Root motion | partial (translation only) | `Anim/Animator.cs` | animation-animator | M |
| OnAnimatorMove, IK, StateMachineBehaviour | missing | `Anim/TwoBoneIK.cs` solver only | – | M |
| Humanoid retargeting | missing | – | – | XL |
| Legacy Animation, override controllers | missing | – | – | M |
| SkinnedMeshRenderer runtime | works | `Rend/Skinning.cs` | render-skinned | – |
| SkinnedMeshRenderer converted | works (FBX meshes; a text `.asset` mesh's skin isn't read) | converter | unity-fbx | S |
| Blend shapes | missing | – | – | L |

### Audio

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| AudioSource: play, one-shot, loop, volume, pitch | works | `Snd/Components.cs`; converter | audio-*, unity-audio | – |
| 3D rolloff, AudioListener | works | `Snd/Mixer.cs` | unity-audio | – |
| spatialBlend curve, spread, doppler | partial | – | unity-convert-ui | S |
| OnAudioFilterRead, low-pass | works | `Snd/Components.cs` | unity-audio | – |
| Reverb, echo, other filters | missing | – | – | M |
| WAV | works | `Snd/AudioClip.cs` | audio-wav | – |
| OGG, MP3 | missing | – | – | M |
| AudioMixer, snapshots, groups | missing | – | – | L |

### Rendering: materials and meshes

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Base colour and map (Standard, URP Lit) | works | `Conv/UnityMaterial.cs` | unity-convert | – |
| Metallic and smoothness values | partial (no maps) | same | – | S |
| Normal, occlusion, emission maps | partial (renderer has them; converter drops) | same | model-import | S |
| Specular workflow, detail maps | missing | – | – | M |
| Cutout | works | same | – | – |
| Transparent | partial (URP yes; Standard `_Mode` no) | same | unity-render-odds | S |
| Unlit shaders | partial (drawn lit) | `Rend/ScriptMaterial.cs` | – | M |
| Custom shaders, ShaderGraph | partial (named, `shader-map.json`) | `Rend/ShaderMap.cs` | shaders | XL |
| Textures on script materials | partial (not drawn on meshes) | `Rend/Components.cs` | – | M |
| MaterialPropertyBlock | partial (scalars only) | `Rend/ScriptMaterial.cs` | unity-property-blocks | S |
| Texture wrap and filter | missing | – | – | S |
| Text `.asset` meshes, sub-meshes | works | `Conv/UnityMesh.cs` | unity-meshes | – |
| FBX, OBJ, Collada, 3DS | works (converter, through Assimp) | `Conv/UnityFbx.cs` | unity-fbx | – |
| .blend | missing (needs Blender) | – | – | M |
| glTF | works | `Rend/Import/GltfImport.cs` | model-import | – |
| Mesh API (procedural) | works | `Rend/ScriptMesh.cs` | unity-meshes | – |

### Rendering: lights, sky, post-processing

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Directional, point, spot | works | `Rend/SceneRenderer.Lights.cs`; converter | unity-lights | – |
| Sun shadows, cascades | works | `Rend/SceneRenderer.cs` | render-shadows | – |
| Point and spot shadows | missing | – | – | L |
| Intensity units, colour temperature | partial | converter | – | S |
| Area lights | missing | – | – | L |
| Lightmaps, light probes, reflection probes | missing | – | – | XL (D11) |
| Ambient (colour, gradient) | partial (not converted) | `Rend/RenderSettings.cs` | render-trilight-ambient | S |
| Skybox (6-sided, cubemap, procedural) | missing | – | – | M |
| Fog | works | converter → volume | unity-convert | – |
| URP Volume and profile | partial (runtime yes; not converted) | `Rend/Volumes.cs` | unity-volumes | M |
| Bloom, tonemap, colour, vignette | works (runtime) | `Rend/SceneRenderer.Post.cs` | render-post | – |
| Depth of field | partial (Gaussian) | same | render-post | M |
| Motion blur, grain, chromatic aberration | missing | – | – | M |
| Post Processing v2 | missing | – | – | L |

### Rendering: cameras, LOD, batching

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Perspective, FOV, clips, depth, culling mask | works | `Rend/Components.cs`; converter | render-cameras | – |
| Orthographic | partial (converter drops it) | converter | render-cameras | S |
| Viewport rect (split screen) | missing | – | – | M |
| Skybox clear | partial (colour) | – | render-cameras | S |
| URP stacking | partial (not converted) | `Rend/Cameras.cs` | render-cameras | S |
| RenderTexture from script | works | `Rend/Cameras.cs` | render-camera-targets | – |
| RenderTexture assets, Graphics.Blit | missing | – | – | M |
| Camera.main, WorldToScreenPoint | works | `Rend/Components.cs` | unity-scenes | – |
| ScreenPointToRay, ScreenToWorldPoint | missing | – | – | S |
| LODGroup | partial (runtime yes; not converted) | `Rend/Lod.cs` | unity-lods | S |
| GPU instancing | partial (explicit calls only) | `Rend/SceneRenderer.Instancing.cs` | render-instancing | M |
| Occlusion culling, static batching | missing | – | – | L |

### 2D

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Single sprites (PPU, pivot, border) | works | `Conv/UnityConverterAssets.cs` | unity-assets | – |
| Sprite sheets (Multiple) | missing | – | – | M |
| SpriteRenderer runtime | works | `Rend/Sprites.cs` | unity-renderers | – |
| SpriteRenderer converted (class 212) | missing | – | – | S |
| Sorting layers, SortingGroup | missing | – | – | M |
| Sliced and tiled sprites | partial (stretched) | `Rend/Sprites.cs` | – | M |
| Sprite atlas, pixel-perfect camera | missing | – | – | M |
| Tilemap, Grid, tiles, RuleTile | missing | – | – | XL (D20) |
| 2D lights | missing | – | – | L |
| Sprite animation (Animator) | missing | – | – | M |

### Particles, trails, lines

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| ParticleSystem runtime: main, emission, shape, over-lifetime | works | `Rend/Particles.cs` | unity-particles | – |
| ParticleSystem converted (198/199) | missing | – | – | L |
| Bursts, sub-emitters, collision | missing | – | – | M–L |
| Texture sheet animation | missing | – | – | M |
| Stretched and mesh particles | missing | – | – | M |
| LineRenderer | partial (converter keeps first width only) | `Rend/Lines.cs` | unity-lines | S |
| TrailRenderer | missing (draws nothing) | `Rend/Lines.cs` | – | M |

### UI (uGUI, TextMeshPro, UI Toolkit)

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| Canvas overlay, CanvasScaler, RectTransform | works | `UGUI/Canvas.cs`; converter | unity-ui, bards-ui-pixels | – |
| Canvas screen-space camera | partial (drawn as overlay) | same | – | M |
| Canvas world space | partial (drawn; converter says not) | `UGUI/CanvasWorld.cs` | gameui-world-canvas | S |
| Image simple and sliced, RawImage | works | `UGUI/Graphics.cs` | unity-ui | – |
| Image filled (radial) | partial | same | unity-ui | S |
| Button, Toggle, Slider, ScrollRect, TMP_InputField | works | `UGUI/Selectables.cs` | unity-ui-input, unity-ui-scroll | – |
| Dropdown, legacy InputField, legacy Text | missing | – | – | M |
| Layout groups, ContentSizeFitter | partial (padding dropped) | `UGUI/LayoutGroups.cs` | unity-ui-scroll | S |
| Mask, RectMask2D, CanvasGroup | works | `UGUI/Canvas.cs` | unity-ui-scroll | – |
| onClick wired in the inspector | missing | – | – | M (D3) |
| IPointerClickHandler and the other handlers | missing | – | – | M |
| EventSystem, input modules | works | `UGUI/EventSystem.cs` | unity-ui-input | – |
| TMP text | works | `UGUI/Text.cs` | gameui-text | – |
| TMP rich text | missing (tags stripped) | same | – | M |
| TMP per-text fonts and materials | partial (project default font) | converter | unity-convert-ui | M |
| UI Toolkit | missing | – | – | XL (D13) |

### Timeline and Cinemachine

| Feature | Status | Where | Checked by | Size |
|---|---|---|---|---|
| PlayableDirector, Timeline assets | missing | – | – | XL |
| Playables API | missing | – | – | XL |
| Cinemachine 2 and 3 | missing | – | – | L (D14) |

## Next

- **Building waits on the user's answers to the D questions.** D6, D9, D16 and D23 come first; D1–D4 shape most of the
  rest.
- **No sample corpus yet.** Possible MIT-licensed projects to test against, all unread and unconverted:
  NaughtyCharacter (third-person, Animator), unity2d-prototype (2D, URP, TextMeshPro), 2D-Platformer-Unity (Tilemap,
  Cinemachine), FPSKit (Unity 6, URP), wi-unity-game (an FPS with many prefabs), RedRunner (2D; its scenes are
  binary).
