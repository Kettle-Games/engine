# Questions for the user

Decisions made while the user was away, each with the choice taken. Newest at the bottom.

- **XR and SDL3 GPU** (2026-12-17): SDL3 GPU (3.4+) creates OpenXR-capable devices itself
  (`SDL_PROP_GPU_DEVICE_CREATE_XR_*` device properties, `SDL_openxr.h`: SDL makes the XrInstance /
  session and XR swapchains for its D3D12/Vulkan device). The ppy.SDL3-CS binding exposes the
  device-creation properties; the session/swapchain functions may need a small P/Invoke of our own.
  So: **stay on SDL3 GPU**, no backend switch. Revisit at M10 if that path falls short.

- **World edit layer** (2026-12-17): the VR/editor world edits will be stored as a detail-edit layer
  (`Assets/World/Overworld.edits.json`: sculpt strokes, paint, placements) on top of the plan
  (`Overworld.json`). For Unity to show the same world, Bards' own `WorldCompiler` must later read and
  re-apply that layer — a Bards change for you to approve. Nothing is written into Bards today; the
  format and a sample live in the engine repo.

## Input: main-asset fileID of `.inputactions` (unverified)
Unity's fileID for an `.inputactions` file's main asset couldn't be confirmed (11400000 or a hash of `"<root>"`);
Bards' scenes reference only the per-action sub-assets, which are verified. Kettle returns the asset for any fileID
it doesn't recognise. Check if something ever references the whole asset.

## Networking
- **Online play without Unity Gaming Services** (2026-12-17): Bards' Create Room / Join Room go through
  Unity Services (sign-in, Multiplayer sessions over Relay). Kettle has no Unity backend, so the
  `Unity.Services.*` stand-ins host a **direct LAN/IP game** instead: Create Room starts the host on UDP 7777
  (or the next free port) and the room code packs this machine's LAN address (e.g. `0001PR` for
  192.168.1.182:7777; 6–10 characters, shown by Bards as usual). Join Room decodes it; typing `ip` or
  `ip:port` also works. Over the internet this needs port forwarding — no relay. Play Offline is untouched.
  Alternative later: a small relay of our own, or Steam's (Bards' Steam code is compiled out).

## Built-in mesh IDs 10200 / 10205 (2026-12-17)
Bards' prefabs reference built-in meshes `{fileID: 10200}` (31×: heads, eyes, bellies) and `{fileID: 10205}` (2×: the
torso) besides the usual primitives (10202 Cube … 10209 Plane). From how CharacterRig builds them they are the meshes
`Resources.GetBuiltinResource<Mesh>("Sphere.fbx")` and `("Capsule.fbx")` return. Kettle maps them to the editor's FBX
sphere and capsule (radius 1, twice the size of the primitives; see "Character proportions" below). Correct me if those
IDs mean something else.

## MSAA 4× (2026-12-17)
Bards' PC_RPAsset asks for MSAA 4×. SDL3 GPU can resolve multisampled colour but not depth, and it does not sample
multisampled textures, so `_CameraDepthTexture` (water, god rays, SSAO, depth of field, ground fog) would need a separate
non-MSAA depth prepass of every opaque — roughly 400 more draws a frame. Kettle renders without MSAA for now (the asset's
value is read and ignored). Options later: the depth prepass (costs CPU), or a post-process edge AA in the final pass.
**Update (second run):** done with the depth prepass — MSAA 4× is on as the asset says (~570 more draws, 2–4 ms on this
laptop); `--msaa 1` turns it off. Transparents draw at one sample over the resolved colour.

## M10 — XR (second run)
- **No headset here.** Everything was checked against Kettle's own mock runtime. The first real-headset run should be
  yours: Quest over Link with Meta's runtime (installed on this laptop) or SteamVR, `--xr`, Release build.
- **SDL bug worked around:** `SDL_DestroyGPUXRSwapchain` (SDL main, Dec 2026) treats its texture containers as textures
  and crashes; Kettle doesn't call it (destroying the session frees the swapchains). Worth reporting upstream.
- **90 Hz needs instanced stereo.** Two eyes cost ~21 ms (Release) because every object is drawn once per eye. SDL GPU
  has no multiview, so the plan is a two-layer render target with SV_RenderTargetArrayIndex from the vertex shader and
  per-eye matrices in the shader includes (Bards' shaders already go through Kettle's stand-in includes). Decided:
  build it after the UI and terrain milestones unless you want VR first.
- **Debug vs Release:** headless timings in STATUS are Debug unless they say Release; Release is 2–4× faster on the CPU.

## Native UI (docs/UI.md) — what I need from you
The test screen is ready to try: `dotnet run --project tools/UISheet -- all` writes `docs/status/ui-test-screen.png`
(and `ui-shapes.png`, `ui-text.png`); in the game, F3 shows a small panel drawn with it. Taste questions:
1. **Look:** glass strength, corner radii, text sizes and the Segoe UI / Yu Gothic fonts — keep, or does Bards want its
   own font (the TMP one is LiberationSans; a TTF of your choice drops in)?
2. **Focus feel:** hovering with the mouse moves focus (one highlight for mouse and pad) except while the pad or keyboard
   was used last. Right?
3. **Fixed sizes never shrink** (unlike CSS): "fixed" means fixed in game UI. Right?
4. **FreeType (hinting for small text) and msdfgen (sharper big text)?** Both permissive, both native binaries from
   NuGet; not added yet.
5. ~~**U6 and "M8 on the new renderer" need Bards changes.**~~ Done engine-side instead, without touching Bards: see
   "uGUI/TMP and the wheels through Kettle.UI" below.

## Terrain editor T1 — what I need from you
Try it: `dotnet run --project hosts/Bards -- --editor --scene Assets/Overworld.unity`, F1, then T. Paint on the ground;
Ctrl+S writes `edits/bards/Assets/World/Overworld.edits.json`; Ctrl+Z undoes strokes and layer changes.
Decided meanwhile (the safer option each time):
- Strokes apply **on top of the baked terrain** ("finish" stage). Landform-stage strokes that roads and rivers route
  around need Bards' generator re-running inside the engine (T3); the field is in the file already.
- **CPU brushes**, not GPU: a dab costs well under a millisecond at Bards' resolution, so the GPU path waits until a
  brush is too slow.
- Heights stay inside the terrain's height range (0..600 m), as Unity's TerrainData stores them normalised.
- Strokes on a lower layer are drawn live on top of the current ground; for smooth and flatten, the reloaded result can
  differ slightly from what you saw if a higher layer also touched the spot (raise and lower add, so they never differ).
Taste questions: brush feel (default radius 12 m, 0.3 m per dab, spacing a quarter radius), the default falloff, the
hotkeys, and whether the editor's one undo stack (strokes mixed with property edits) is what you want.

## Terrain editor T2–T5 — where it stops and what I need from you (2026-12-17)
Done in the engine: props, ScatterField trees and flowers ride sculpted ground; overlays (slope, height bands,
contours); a Paint tool on Bards' baked colour map (it also clears the road mask, so painting over a stone road takes the
cobbles away); a Scatter / Erase brush over ScatterField. All are strokes in `Overworld.edits.json`, replayed exactly.
**Blocked on a decision in Bards** (I can't do these without changing Bards, which the rules forbid):
- **T3 background regeneration** and **landform-stage strokes.** `WorldGenerator.Generate(plan)` compiles in the engine
  and could run on a background thread, but its stages (early shapes → water → roads → late shapes → …) are one call,
  so sculpted hills can't be put in before roads route over them. The smallest Bards change: an optional hook, e.g.
  `public static Action<WorldResult, string> AfterStage` called with "early" / "late", or a `ShapeSpec` op that reads a
  height-delta grid. The engine would then add the landform layers there and swap the result in. Second part: Bards'
  `OpenWorldSetup` (editor-only, AssetDatabase) is what turns a `WorldResult` into the terrain, ground map, scatter
  and grass. The engine needs a runtime version of that step, either moved to runtime code in Bards or rewritten in the
  engine from what `WorldResult` holds. Which do you prefer?
- **T4 plan handles** (dragging regions, sites and muses, writing `Overworld.json`): useless until T3 can regenerate.
  When it can, handles would write a copy under `edits/bards/` like every other edit.
- **T5 lines (road, river, trail, ridge, cliff) and stamps:** roads need the generator's grading and router (T3).
  Ridge and cliff lines and stamps could be engine strokes on the finish stage if you want them before T3. Do you?
Taste questions: the overlay colours and thresholds (15° / 30° / 45°), whether paint should also thin the grass (it
reads the colour map, so it follows the hue but not density), and whether scattered trees should avoid roads (they
don't now).


## Character proportions (fixed in the engine) and the nameplate height (Bards)

The bard's head was drawn at half size and floated above the torso: `Resources.GetBuiltinResource<Mesh>("Sphere.fbx")` /
`("Capsule.fbx")` (built-in fileIDs 10200 / 10205) are the editor's FBX meshes, radius 1 (twice the primitives), and the
engine handed out the 0.5-radius primitives. Fixed in the engine (`PrimitiveMeshes.FbxSphere/FbxCapsule`); the rig, hat
and outfits now match Bards' own ShapePreview renders. Compare: `docs/status/character-proportions.png`.

One thing on Bards' side, not changed: `PlayerNameplate` puts the name at head joint + `rig.HeadRadius` (the tuning
value 0.1125) + `headGap` 0.25, but the drawn head reaches 0.1 + 0.225 above the joint and the hat sits above that, so
the name is half inside the hat (Unity draws it the same way). Using `rig.HeadSurfaceRadius` plus the hat's height there
would lift it clear, if you want that.

## Terrain T3: regenerating the world in the engine (judgement calls, 2026-12-18)

- **Generate is mirrored, not called.** `WorldGenerator.Generate` is a single call with no hook between the early shapes and the water. So `hosts/Bards/World/WorldRegen.cs` repeats its stage sequence and calls the private stages through delegates. I left Bards untouched. If Bards changes Generate, the engine logs a warning (it checks Generate's IL size, 1272 bytes today). The clean fix is a hook on the Bards side (`WorldGenerator.Generate(plan, Action<WorldResult> afterEarlyShapes)`), which would need your OK for a Bards branch.
- **What is rebuilt live:** heights, ground colour, road mask, grass, mist, the players' map, the Props scatter list, the river ribbons and their WaterBody points, and the RoadNetwork. **What is not:** landmarks (they stay where they were baked), lake meshes, zones, ground fog volumes, and prop kinds the baked world didn't have (building their meshes is editor code; a log line names them). Saving the regenerated maps to PNGs is also left out, because the edit layer keeps strokes, not bakes.
- **New layers are landform by default** (roads re-route over them). A finish layer still sits on top of everything; it's chosen per layer.
- **Debounce:** 0.6 s after the last landform change. A newer change cancels a running regeneration.
- **8–14 s a run** on this machine. I didn't try to make the generator incremental; that would mean changing Bards.

## Hand tracking and MSDF text (judgement calls, 2026-12-18)

- **Hand aim** is a ray from an estimated shoulder through the knuckles (Quest/HoloLens style), not the palm direction, so it stays steady while pinching. The shoulder sits 17 cm to the side, 22 cm down and 5 cm back from the head, and turns with the head's yaw only.
- **Pinch → trigger** starts at 0.2 pinch and is full at 0.95. A fist latches it off until the hand opens, because opening a fist passes through a near-pinch. Fist → squeeze over 0.2–0.8. A controller in the hand always wins. A hand with any invalid joint counts as untracked for that frame. All the thresholds will want tuning on a real headset.
- **MSDF atlas** is one RGBA8 texture: 16 MB on each of CPU and GPU at 2048², up from 4. A separate R8 atlas for raster text would save about 12 MB each side, at the cost of a second binding.
- **Outlines** take their outer edge from the true distance, so outline corners are rounded rather than mitred, which avoids spikes.
- **Japanese glyph generation** costs about 0.66 ms each on the main thread the first time a glyph is drawn. Moving it to a worker would remove hitches on pages of new text. Debug builds are 3–4× slower (Kettle.UI isn't optimised in Debug).

## Matching the Unity sunset (judgement calls, 2026-12-18)
Your two Unity screenshots, next to Kettle at about the same hour: [sunset-match.png](docs/status/sunset-match.png).
The shots carry no time of day, so I matched the hour by eye (about 17.8 h and 18.15 h). Two real bugs were behind most
of the difference: foliage cards (tree canopies, thistle and wildflower blooms) read their corners from uv0 instead of
uv2, so they were drawn about 4× too big and off their stems; and the colour grade was a loose approximation. The grade
now follows URP's documented order and colour science. These parts are my reading of the docs, worth a look:
- **White balance:** URP's temperature/tint parameters (value/65 along the CIE daylight locus, CAT02 cone space).
- **Split toning:** Photoshop soft light in gamma 2.2. The shadow and highlight colours go in un-linearised, so the
  neutral 0.5 grey stays neutral.
- **Vibrance:** Bards' ColorCurves sat-vs-sat curve, sampled to 16 points, × 2 on HSV saturation of the linear colour.
- **Contrast:** in ARRI LogC around its mid grey.
- **Ambient:** the trilight is treated as an environment blending linearly in height (equator→sky, equator→ground),
  projected to SH up to L2 and cosine-convolved, the way an ambient probe is. Up-facing surfaces get a little less
  ambient than before (about 2% darker grass).
- Still different: Unity's sunlit grass tips are a touch brighter and higher in contrast at the lowest sun, and its
  shadows keep a little more blue. I couldn't separate that from the hour and place not quite matching. A Unity shot
  with a known hour and camera (DayNightCycle's hour, the camera position and heading) would settle it.

## Terrain T4: plan handles (judgement calls, 2026-12-18)
- **Positions:** a dragged place keeps the plan's own convention, a bearing (0.1°) and a distance (0.5 m) from the castle,
  or from its `near` anchor. Shore-placed flower fields have no bearing, so they show a fixed handle.
- **Editing the text:** the plan is edited as text, so your comments and column alignment survive. A key that isn't
  there yet is added at the end of its entry. Renaming (`name`) is read-only in the window, since other places refer to
  places by name.
- **What follows a move:** landmarks (including crows and boars placed relative to a site), lakes, music zones and the
  spawn. A moved or re-knobbed landmark is rebuilt by Bards' LandmarkBuilder into its existing parts (materials kept).
  A part the old build didn't have (e.g. a village given more houses than it had) is logged and appears after Generate
  Open World in Unity, because making new materials is editor code. Places added to or removed from the plan likewise
  need Unity's Generate Open World for their objects. The ground, roads, rivers, props and maps follow in Kettle.
- **The castle (hub) has no handle:** it is the origin everything else is measured from.

## Terrain T5: shapes and lines (judgement calls, 2026-12-18)
- **Where they live:** a file of their own beside the plan (`Overworld.features.json` in the edit layer), not new
  sections in Overworld.json, so Bards' plan stays exactly what WorldCompiler reads. They're added to the laid-out plan
  (after `WorldCompiler.Layout`), so Bards' generator rasterises, routes and carves them with its own rules.
- **Stamps add to the ground** (op "add") rather than set it, so a mountain dropped on a slope keeps the slope under it.
  Their starting sizes are mine (mountain r 220 m / 160 m, mesa r 55 m / 32 m with 7 m terraces, crater r 60 m / 14 m
  deep with a 9 m rim, ...). All are knobs.
- **Rivers follow Bards' rule that water runs downhill:** a drawn river starts in the water nearest its first point and
  ends in a lower water within 150 m of its last point, else runs on downhill as a stream. Drawn the wrong way between
  two waters, it is reversed. A river that can't run (no lower water) is dropped with Bards' own warning in the log.
- **Cliffs** raise the ground on the right of the drawn direction (a step `edge` m wide, reaching `reach` m out and
  fading). Bards has no one-sided shape, so this one is the engine's.
- **Walls** are Bards' ruined walls in ~14 m pieces along the line, materials borrowed from the walls Generate Open World
  built. They're rebuilt every regeneration under `Generated World/Kettle Features`, not saved into the scene.

## Terrain tools: the rest of the brushes (judgement calls, 2026-12-18)
- **Strength means two things**: metres per dab for raise, lower and roughen; a 0..1 blend for the others (as before).
- **Grab** stores each pull (dx, dz) in its dabs, so a replay pulls exactly the same way. Held still, it does nothing
  (no airbrush build-up).
- **Clone** keeps the source's offset from the stroke's start, like an image editor's clone brush. With no source set
  (Alt+click), it copies from 2.5 radii east.
- **Erode** is my own small droplet erosion (pick-up and deposit over a 5-sample disc) plus a thermal slump past
  ~38°, applied per dab inside the brush. It isn't Unity's or a GPU erosion: CPU, local, deterministic. If you want
  longer rivers of erosion, say so (a wider pass after the stroke is the next step).
- **The tool wheel opens on Tab** in terrain mode (hold, aim, let go), since Bards' radial menus belong to the game,
  not the editor.
- **Checks report what is true of Bards' own world too**: e.g. "Road Howl: 162 m steeper than its 12% (up to 52%)", the
  climb to the tarn (Bards' router lets a road pass maxGrade where an embankment would be worse). And "Ruin Ashford Ruins:
  water under it". They aren't caused by the engine; they're there for you to judge.

## Inspector: lists and object references (judgement calls)

- **"+" copies the last item** (Unity's behaviour), and every add/remove is one undo step that saves the whole list
  (simpler and safer than splicing single items into YAML).
- **The picker shows the scene, loaded assets and unloaded project files** (by extension; ScriptableObjects by their
  m_Script). Mesh sub-assets inside .fbx files aren't listed until loaded. A reference to an object inside a prefab
  instance, or into another scene, isn't saved (Unity can't do the second either); the log says so.
- **Components can override what you set**: e.g. Atmosphere fills an empty `sun` itself, so setting it to None doesn't stick.

## Code hot reload (judgement calls)

- **`dotnet watch` instead of our own assembly reloading.** PLAN.md said structural changes would rebuild the game
  assembly into a collectible AssemblyLoadContext. The host refers to Bards' types directly (the world plan, the
  generator), so unloading the assembly would mean splitting the host. Instead, `dotnet watch` applies whatever .NET
  can apply in place, restarts on anything else, and the game comes back where you were. That covers the same ground
  with much less code. Say if you want the in-process reload.
- **The snapshot holds the scene and the player's position and heading only.** Editor state, time of day, the
  horse and so on start fresh. It's only used if it's under two minutes old.

## uGUI/TMP and the wheels through Kettle.UI (judgement calls, 2026-12-18)
- **How uGUI reaches Kettle.UI:** each screen-space canvas's batches become Kettle.UI instances in draw order. A uGUI
  quad whose two triangles form a parallelogram (positions, uv and colours) is one instance; any other triangle is one
  instance of its own. So sliced, filled, tiled and radial-filled images, RawImage uv rects and TMP glyphs all keep
  exactly the geometry Bards' scripts build. Raycasting is untouched (it never depended on drawing).
- **TMP text** is drawn from Bards' own TMP atlas with the font material's face, outline, underlay, weight and scale
  ratios, using TextMeshPro's documented formulas. The ramp is scaled like TMP's vertex shader does: sqrt(2) times the
  screen pixels per atlas texel for upright text. Without that factor, text came out visibly softer than the old path.
  Materials with UNDERLAY_INNER, BEVEL or GLOW, and the Surface/SSD shaders, keep the old path (Bards uses none).
- **Image textures are sampled as they are:** sRGB textures decode in hardware and UNORM ones are taken as linear data,
  as the old path did. Kettle.UI's own `Image()` decodes sRGB-in-UNORM by default, so that is a separate mesh mode.
  Image samplers now read mips (max LOD was 0): the map's badges and cursor were aliased without them.
- **Masks:** RectMask2D becomes an anti-aliased rect clip, its softness a faded edge. A uGUI Mask becomes a clip when
  its graphic is a rectangle (no sprite, or an opaque one) or a circle. A circle means a disc sprite on a square rect:
  the sprite's alpha is sampled once on a 24x24 grid, opaque inside 0.9 R and clear outside 1.1 R. Bards' map Mask is
  one of these, so the map's text is now cut by an anti-aliased circle. A Mask of any other shape keeps the stencil
  path for its whole outermost mask subtree, still drawn in place in the order. Masks are not rotated anywhere in Bards;
  a rotated one falls back.
- **The map circle** (Bards/UI Map Circle) is a soft circular clip from `_BardsMapCircle`, the same falloff as Bards'
  shader: (R - r) / soft + 0.5.
- **GlassPanel** (Bards/UI Glass) becomes Kettle.UI glass, with saturation, brightness, grain, opacity, refraction and
  refraction width from UiStyle.frost's globals. Kettle.UI blurs what is on screen at that point: the world plus the UI
  already drawn under the pane. So `_BardsGlassUnder` (GlassUnderlay's colour, which Bards adds by hand because its
  grab is the world alone) is not added a second time. The rim light is not drawn; UiStyle.frost has it at 0.
- **Anything unrecognised keeps the old path in place:** another material on a canvas, a stencil without a known mask.
  The renderer interleaves Kettle.UI ranges with scene-renderer runs, and logs each such material once
  (`UI: '<material>' (<shader>) has no Kettle.UI equivalent`). Bards' current screens log none.
- **World-space canvases and 3D text (nameplates) stay on the old path.** They draw inside the camera's transparent
  pass, depth-tested against the scene, before post. Kettle.UI has no depth test and draws on the final image, so
  moving them means a depth-tested Kettle.UI pipeline inside the scene renderer. The scene renderer is being changed
  for XR stereo right now, so that move is left for after.
- **Wheels (U6), engine-side rather than on a Bards branch:** while the overlay camera's draws are collected, a
  LineRenderer with Bards/Overlay Line or Bards/Glass Line, flat in its own plane (TransformZ, local space), with
  constant width and colour, and whose plane faces the camera squarely (local space reaches the screen as a
  similarity), becomes one Kettle.UI shape:
  - a glass wedge becomes a glass arc stroke from its `_GlassArc`;
  - the glass cursor becomes an arc of aperture 0, a dot;
  - points on a circle become an arc stroke with round caps (or a ring sector when numCapVertices is 0);
  - two points become a round-capped line (the plain cursor dot).
  These shapes sort with the overlay camera's other draws by the same queue/distance key. A tilted wheel or another
  renderer draws as before. No Bards change was needed, so Bards in Unity is untouched. Only the frosted wheels were
  seen in the headless replays; the plain (non-frosted) wheel path is written to the same rules but unchecked on screen.
- **Switch:** the new path is the default. `--ui legacy` or `KETTLE_UI=legacy` draws all uGUI/TMP and the wheels the
  old way.
- **Crash fixes found on the way (already committed):** RenderToTarget didn't rebind its pipeline after a pass break
  (glass feature blits). OverlayStencil disposed SSAO's target when it resized the overlay stencil. Both crashed as
  soon as glass or a uGUI mask was on screen.

## Live reload (judgement calls)

- **Scenes don't reload by themselves** when their file changes: that would throw away the running game. The log
  says so, and File > Reload scene does it (refused while there are unsaved edits).
- **Texture reload replaces the pixels in place.** Sprites cut from a texture keep their old rectangles if the image
  changes size. It isn't checked on screen yet; the material and shader reloads are.

## Adding and removing objects and components (judgement calls)

- **Delete hides until Save.** A deleted object is deactivated and hidden from the hierarchy, so undo brings it back exactly as it was (scripts keep their state). Save removes it from the file. An undo after that Save writes it back as a new object (new fileIDs), which is what Unity does too.
- **Inside prefab instances: refused for now.** Adding a child or component to an object that came from a prefab, or deleting one of its inner objects, needs Unity's `m_AddedGameObjects` / `m_RemovedComponents` overrides. Deleting or duplicating a whole prefab instance (its root) works. Tell me if you need the inner ones.
- **Duplicating a prefab instance root** writes the copy as plain objects, not as a second PrefabInstance (it unpacks it). Simpler and safe; it loses the link to the prefab. Worth changing if you duplicate prefabs in the editor a lot.
- **What Add component offers**: Bards' MonoBehaviours that have their own `.cs` file (Unity needs the script GUID) and the engine components the inspector can edit (Light, Camera, MeshFilter/Renderer, the colliders, Rigidbody, AudioSource). Others aren't listed because Save couldn't write them.
- **New objects are written with Unity's defaults** for the keys the engine doesn't model (layer, tag, static flags 0, `m_ConstrainProportionsScale: 0`). Unity reads such files and fills in anything else.

## Structures, music zones, plane flatten, water overlay, push/pull (judgement calls)

- **"Landmark/structure palette" = Bards' own LandmarkBuilder types** that stand alone: tower, hut, ruin, ruined house, ruined tower, arch, stone circle, rubble, sign. Castles, bridges, villages and the muse props (cairn, well, bell frame) are left out: they need a site, a road or a muse around them. Placed ones are features in `Overworld.features.json` (kind, point, yaw, pad) and go through Bards' generator as landmark specs, so the pad flattens and scatter clears.
- **Structures placed in VR face the viewer** (the ray's heading turned round). Easy to flip if the fronts read the other way.
- **"Zone painting" = music zones.** A loop (drawn, or traced in VR) is fitted with an ellipse (centre of the points, axes of their spread, reaching the farthest point), because Bards' MusicZone is a circle or ellipse. It takes the key, mode, meter, kind and muse tags of the zone it sits in; the `key` (0-11 = C..B) and `mode` (MusicTheory's order) knobs override, -1 = inherit. Priority 30 puts it above the plan's regions. They are made in the scene after each regeneration and not added to the generator's zone list (so muses and crows don't move because of them). Painting zones of ground colour was already Paint.
- **Flatten to a plane**: Alt+click three points (Alt+click is Clone's source too, so it only means this with Flatten picked); a fourth Alt+click starts a new plane; "Level" goes back to flat. In VR this isn't offered yet: picking three points with a ray felt like it needs its own UI.
- **Water level overlay** shows the surface of the nearest water within 60 m of a lake's edge or 40 m of a river's bank; further out it shows nothing.
- **Push/pull** applies only in direct contact (the controller at the ground) with Raise or Lower picked; other tools sculpt with the trigger as before. The pull speed (0.6 m/s = full) is a guess to tune on a headset.
- **Rule-area scatter vs pinned**: the scatter brush's strokes are hashed from the dab, so they behave as pinned instances that replay the same; a regenerable "rule area" wasn't built separately.
- **Lines as splines**: lines stay polylines with draggable points (Bards' road router and river code smooth them anyway).

## XR instanced stereo (judgement calls, 2026-12-18)
- **Side by side, not a two-layer array.** SDL3's D3D12 backend makes one RTV/DSV per array slice and picks the slice
  per render pass, so a draw can't choose its layer with `SV_RenderTargetArrayIndex` (whether the GPU reports
  `VPAndRTArrayIndexFromAnyShaderFeedingRasterizer` doesn't matter). Both eyes instead go into one double-wide target:
  the vertex wrapper squeezes each eye's clip x into its half and `SV_ClipDistance0` clips at the middle, so each half
  gets exactly the per-eye path's pixels. A layered target would need SDL to grow multi-slice RTVs (or a raw D3D12 path).
- **Eye = `SV_InstanceID & 1`** (Unity's convention), so GPU-instanced data is uploaded twice interleaved (a0 a0 a1
  a1 ...) and single-view passes (shadows, per-eye fallback) read the same buffer with a 128-byte stride.
- **Measured on a hot laptop:** the frame times swing 2× between 300-frame windows, so I ran instanced and per-eye
  alternately three times each and compared medians; the draw counts and image diffs are exact.
- **Shaders see one eye.** The fragment wrapper moves `SV_Position` back by one eye width for the right eye, so
  `_ScreenParams`, `GetNormalizedScreenSpaceUV` and pixel coordinates are per eye. Only the camera depth/opaque
  textures are double-wide; `SampleSceneDepth/Color` and `LoadSceneDepth/Color` map into them.
- **What isn't instanced:** shadows are drawn once (fitted to the left eye, as before); light culling, sorting and the
  additional-light list come from the left eye / the midpoint of the eyes; culling keeps what either eye sees.
  Renderer features and post run per eye after each half is copied into the eye's own targets, as before. SSAO runs
  once on the wide image, each half as its own image.
- **The fallback:** a shader without a stereo variant (one that reads `SV_InstanceID` itself, or whose eye varying
  won't link) is drawn once per eye inside the same pass (warned once in the log), with that eye's camera, its own
  copies of the camera depth/opaque textures and `kettle_ViewportX` taken off `SV_Position` by
  `GetNormalizedScreenSpaceUV`/`LoadSceneDepth`. Drawing everything that way (`KETTLE_STEREO_FORCE_PER_EYE=1`) matches
  the per-eye path in the left eye; in the right eye a shader that divides `SV_Position` by `_ScaledScreenParams`
  itself (Bards' ground fog does) reads its screen textures one eye width off. Nothing in the Overworld needs the
  fallback today (0 items), so I left it there.
- **Switch:** `--xr-stereo per-eye` or `KETTLE_XR_STEREO=per-eye` puts back the old path (also used when two eyes
  would be wider than 16384). `KETTLE_STEREO_FORCE_PER_EYE=1|opaque|transparent` keeps the wide target but draws those
  items per eye (debugging); `KETTLE_NO_SSAO=1` turns SSAO off (debugging). The shader cache version was bumped (rewriter output changed).

## XR quality preset and mixed reality (judgement calls, 2026-12-18)

- **The preset is on by default in a headset**, off with `--xr-quality off`. Engine side: DoF off and 4× MSAA (the engine has no FXAA/SMAA, so "MSAA instead of post AA" is just forcing MSAA). Bards side (from the host, `hosts/Bards/World/XrQuality.cs`): ground-fog steps halved, clamped to 8..12; grass draw distance, thinning, fade, LOD distances and far density ×0.7; god rays zeroed (`_BardsGodRays`) each XR frame. The numbers are guesses for 90 Hz on a mid-range PC; tune them once you've tried a headset. Copies of the tuning assets are swapped in so the editor can never save the XR values.
- **Mixed reality = alpha from depth.** Pixels at the far plane (sky or nothing) get alpha 0, everything drawn gets 1; no soft edges. The fog is kept, so distant terrain fades to the fog colour and then cuts to the room. A tabletop world (god scale) looks best. If you'd rather MR hide the fog, or use a stencil of "real" objects, say so.
- **ALPHA_BLEND is preferred over XR_FB_passthrough** when a runtime offers both (it's the core-spec path). Quest over Link offers only passthrough, which is used there.
- **The toggle is the wrist panel's "Room" button**, plus `--xr-passthrough` at start. Nothing in the desktop editor.

## CLAUDE.md's "Only what Bards uses" rule (for you to change, 2026-12-18)

The lead session relayed that Kettle is a general engine and asked for CLAUDE.md's rule to change to match
docs/Core.md. CLAUDE.md is your instruction file, so I left it as it is and work by Core.md's split meanwhile. A
wording you could paste in place of the "Only what Bards uses" bullet:

> - **The compat layer grows only from what Bards uses** (compiler errors and runtime needs, not completeness). **The
>   engine is designed for games in general** (`docs/Core.md`): nothing in `src/Kettle.*` names Bards, and what only
>   one game needs lives in that game or an optional module. Engine code stays small, fast and ours.

## Editor look: E1–E2 (judgement calls, 2026-12-18)

- **Fonts are the system's, not Inter / JetBrains Mono.** Neither is on NuGet and I may not download, so the themes ask
  for Segoe UI Variable / Segoe UI (text), Segoe UI Bold (titles), Cascadia Mono / Consolas (numbers) and Segoe Fluent
  Icons (icons). If you drop Inter and JetBrains Mono `.ttf` files somewhere, put their paths first in a theme's `fonts`.
- **The frost tint is stronger than the mockups' `.42`** (`.65`): the mockups blend in sRGB like CSS, Kettle blends in
  linear light, where the same alpha reads much lighter. Saturation boost 1.25 rather than 1.4 for the same reason.
- **Themes live in `src/Kettle.Editor/Themes`** and are copied beside the binaries; the source copy is used when it is
  there, so editing a shipped theme shows live. `KETTLE_EDITOR_THEMES` points elsewhere.
- **Edit mode hides the game's HUD** (compass, banners) while the free camera is on; "Edit with the game camera" keeps it.

## Editor look: E3–E4 (judgement calls, 2026-12-18)

- **The menu bar is gone**; what had no place on screen (File, Edit, Game: pause / step / speed / game input, View:
  handles, theme, UI inspector, the game's own entries) is under the top pill's ⋯.
- **The command bar** already finds the editor's commands and objects by name (Enter runs the first, arrows pick);
  the full command layer, voice and agents are M12.
- **Alt + left-drag**: on a handle, the ring or the pivot dot it moves a copy (EditorLook); anywhere else it orbits
  (Unity). Both from the mockups' controls; say if you want one of them on another key.
- **Handles default to A (near the cursor)**, and the setting isn't remembered between runs yet.
- **The outline is drawn over everything** (not hidden behind what stands in front), as Unity's is.
- **Ground drag keeps the height** the object started at (it slides on its own level, not onto the terrain);
  snapping to the ground is a later option.

## Editor look: E5 (judgement calls, 2026-12-18)

- **Cards start folded** (a one-line summary each); a card you open stays open while the object lives.
- **New behaviour goes into the edit layer** (`edits/bards/Assets/Scripts/Kettle New/Name.cs` plus a .meta with a
  fresh GUID), because Bards' folder is never written. `hosts/Bards/Game/Assembly-CSharp.csproj` compiles that folder
  too. A new class can't be loaded into a running .NET process without a rebuild, so it arrives with the next
  rebuild under `projects/bards/tools/watch.ps1` (the session resumes where it was); it isn't added to the selection automatically
  yet. Moving a finished script into Bards is your call (on a branch).
- **The new-behaviour template** turns its object at 45°/s with one tooltip'd field, so it visibly does something.
- **"Open script" opens the .cs with Windows' default app** for that file type.

## M13 animation and M14 glTF (judgement calls, 2026-12-18)

- **Our own glTF reader, not SharpGLTF.** The format is small and well specified, the reader is ~450 lines with no
  dependency, and it hands animation data over in the layout Kettle.Animation samples directly. Say if you'd rather
  have the package.
- **Mirrored in X.** glTF is right-handed with the model facing +Z; the scene is left-handed. Mirroring X (rather than Z)
  keeps a model's front as the scene's forward, so root motion moves it the way it faces. Triangles are rewound and
  tangents' handedness flipped to match.
- **Materials map onto URP Lit** (the engine's lit shader) so imported models light like Bards' own; glTF's packed
  metal/roughness and occlusion maps are repacked into URP's channels at import time (a CPU pass per texture).
- **The test model is made by code** (`tools/ModelGen`); nothing was downloaded. A fully metallic surface looks flat
  without reflection probes (the copper crate), the same as Bards' own metals.
- **`ModelAnimator` is a plain component**, not Unity's Animator: Bards never uses Animator, so the compat layer gets no
  Animator/AnimationClip API until a game needs it. Each clip is a state; `Play(name)` crossfades (0.25 s).
- **Imported models aren't saved** into the scene yet (they show "made at run time"); importing from the editor's UI
  comes with the command bar (E6).
- Library details the subagent chose, all checked by AnimCheck: the first state added is the default; transitions to
  the state already playing are ignored; any-state transitions are the only ones that interrupt a fade; during a
  crossfade events fire from both states and root motion is weighted; TwoBoneIK ignores non-uniform scale.

## M12 live editing by voice and agents (judgement calls, 2026-12-18)

- **Commands are text lines** (`set Horse Rigidbody.m_Mass 300`), the same for every client, so an agent, a script, voice
  and the command bar share one path and one log. Objects by name are the first match (exact, then case-insensitive,
  then prefix); say if you'd rather have stable ids in the protocol.
- **Agents talk through an inbox folder** (`--inbox`, `KETTLE_INBOX`) rather than a socket: no port, nothing listening on
  the network, easy to inspect. A local socket can come later if latency matters.
- **Revert one change** is allowed when no later edit touched the same value; otherwise it is refused with who changed
  it. Custom steps (terrain strokes, structure) revert by running their own undo, which assumes later steps don't
  depend on them.
- **Safe edits** watch 30 frames; the default limit is 2× the frame time before the edit plus 4 ms, and any exception
  logged in that time counts. Errors from unrelated game code in that window would also roll an edit back.
- **Voice**: no speech recogniser ships (no paid keys, nothing downloaded); a scripted stub proves the path. A local
  recogniser (e.g. whisper.cpp, MIT) would plug into `IVoiceProvider`. Push-to-talk is V while in Edit (not typing).
  The sentence grammar is small and fixed; a language model can stand behind the same `Intents.ToCommand` later.
- **Jobs** are JSON files agents keep up to date, read once a second; the panel shows up to three screenshots per job.
- Who's colours: people in the text colour, agents blue, voice/typed green, scripts dim, VR amber, safety red.

## Editor look: E6 command bar (judgement calls, 2026-12-18)

- **Asks go to a folder, not to a model.** The engine names no AI (the Kettle-is-general rule). `Asks.IProvider` is the seam; the built-in provider writes `{id}.ask.json` to `<edit layer>/.asks` (or KETTLE_ASKS) and reads `{id}.answer.txt`. An agent answers there and makes its changes through the command inbox, so they're attributed to it. A provider that calls a model directly (with your key) would plug in here; say if you want one.
- **Voice falls back to asking only when the asks folder exists** (an agent made it, or an ask was typed), so with no agent a sentence that isn't understood still says so instead of waiting for an answer that won't come.
- **"jump height 2.4" with two profiles that have Jump Height** offers both; the first (alphabetical by load order, the Horse profile here) is picked on Enter. Adding the owner's name ("player movement jump height 1.8") picks that one. The selection's values get a bonus.
- **Fuzzy matching prefers word-start acronyms** ("hrs" → Hind R Sock before Horse), as VS Code does; a prefix ("hors") wins outright.
- **Play mode's bar** is the bar alone; running an Objects, Values or Assets pick switches to Edit (they need the inspector). Do picks and asks stay in Play.
- The inspector filter (E7's "Filter with /") came early because Values picks use it; it moved the asset inspector's fields down 32 px, and `tools/replays/editor-inspector.json` was re-aimed again. Pixel replays break whenever the layout moves; edit-script commands (`editor` keys `command`, `command-enter`, `filter`) are the sturdier checks.

## Editor look: E7 inspector rules (judgement calls, 2026-12-18)

- **"The default" is the class's own field initialiser**, not the value saved in the asset. The editor makes one instance of each type (never registered, no Awake) and reads its fields. A type it can't make that way just has no dots or marks. The value *when loaded* is shown in the history instead.
- **Two dots**: copper = changed now and the change stands (not undone or put back); grey = differs from the default. Many Bards profiles are tuned away from their code defaults, so grey dots are common; say if they're noise and they can go behind a setting.
- **Footfalls are Bards' idea**, so the engine doesn't know them: `EditorApp.ValuePreviews` lets a host draw any value, and `hosts/Bards/World/FootfallPreview.cs` draws HorseProfile's `…Footfalls` Vector4s (LF, RF, LH, RH).
- Curve and gradient previews are written but unseen in Bards (it serializes none); they'll show for a game that does.
- The profile header moved the asset inspector again: `tools/replays/editor-inspector.json` re-aimed a third time (its Jump Height drag is at y 681 in the menu scene, where the profile has no users).

## Editor look: E8 panels, workspaces and live mode (judgement calls, 2026-12-18)

- **Docking is ours, not ImGui's.** ImGui.NET's package is the non-docking branch, so panels dock into two columns (left and right) that share their height, or float. No tabs, no splitting a panel inside another; say if you want either.
- **Bards' workspaces are a guess**: World (first: everything, terrain and the plan), Tune (values: no terrain tools), UI (the UI inspector kept open), Audio (for now the inspector and hierarchy; there's no audio panel yet), Perf (the new Frame panel kept open). They're four lines in `hosts/Bards/World/BardsEditor.cs`.
- **A workspace decides what's offered, not what's allowed**: a panel a script or the `show` command opens still shows.
- **Switching workspace closes summoned panels** that aren't kept open there (pinned), so each workspace starts tidy. The inspector and terrain panels aren't pinnable: they follow the selection and the terrain tool.
- **Only what you moved or pinned is saved** (`<edits>/.kettle/workspaces.json`), so a host can change its defaults later.
- **"That one" means the thing**: voice and agents' pointing now resolves to the nearest object up the hierarchy with a game script (the Horse, not `Horse/Horse Visual/Body/Torso/Body`). A mouse click still picks the mesh, as before.
- **Live mode is on while you talk** (push-to-talk held, or always listening) and for five seconds after an answer. In Edit the caption replaces the voice toasts; in Play they stay toasts.
- Not done: the editor on Kettle.UI (step 9, needs Kettle.UI's widgets to cover the inspector), gamepad focus across panels, the kettle mark's steam (there's no kettle mark in the corner yet).

## Editor look: step 9, the editor on Kettle.UI — first slice (judgement calls, 2026-12-18)

- **Chrome first, panels later.** The resting chrome (pills, command bar, toasts, captions) moved; the panels (inspector, hierarchy, history, jobs, terrain, frame, UI inspector, World plan) are still ImGui. Moving them needs Kettle.UI equivalents of the inspector's controls (drag numbers, sliders, colour pickers, tree views, popups), which is the next slice. Menus and tooltips opened from the chrome are ImGui popups until then.
- **Two UI systems in one frame.** The chrome is drawn after the frost and before ImGui, so panels and popups sit above it. A panel over the chrome takes the pointer (ImGui's hover from the last frame); the chrome under the pointer keeps it from the scene and the panels.
- **The chrome reads ImGui's pointer** (display pixels, the VR ray included) rather than InputHub directly, so both systems agree on where the pointer is. Once the panels move, the chrome feeds Kettle.UI from InputHub alone.
- **Ctrl K in Play still lets the game see the K press** on the frame the bar opens (as in E6); Bards binds nothing to K that showed up. The key that closes the bar is held from the game until it is let go.
- **The pixel replays didn't need re-aiming:** the pill keeps its old place and sizes.

## Editor: scenes (judgement calls, 2026-12-18)

- **Unsaved changes are saved before a scene switch.** They live in memory until saved, so "nothing is lost" needed a save into the edit layer (never Bards) first. A toast says how many files. The other choice was to ask each time; saving is safer and the edit layer is undoable by file.
- **"Camera kept" means kept per scene.** The editor camera stays where it was for the scene you come back to. A scene seen for the first time opens where its own camera looks, else framed on its contents. Keeping the exact same position across scenes showed empty space (Sound Gym sits at the origin, Overworld 150 m away).
- **Hosting goes through Netcode:** when this instance is the host the switch uses the session's scene manager so networked objects despawn and respawn; a client is refused ("only the host can change the scene").
- **New scenes go to `Assets/<name>.unity` in the edit layer** with a camera, a sun and a ground (the built-in plane with its own soft-green Standard material beside it). A folder for them (`Assets/Scenes`) may suit Bards better; say if so.
- **Undo across a scene switch:** the undo stack keeps entries for objects of the scene that was unloaded; undoing one of those does nothing (the object is gone). Clearing the stack on a switch is the alternative.
- **Ctrl K "open scene over"** is understood both as the sentence (top) and as *Open scene Overworld*; both open Overworld.

## Editor: polish after the user's look (judgement calls, 2026-12-18)

- **Frost cards have no fill;** behaviours are separated by a hairline. Other themes (Solid Dark, Daylight, High Contrast) keep filled cards, since a clear card is a theme choice (`card` alpha 0).
- **Axis colours** only mark the x/y/z letter now (#F28B82, #81C995, #8AB4F8); the numbers are the panel's text colour in the UI font (the mono font read as code).
- **Radii:** outer radius = inner radius + the padding between them, for the pills and the results list. The ImGui panels keep 16 outside and about 7 on controls; they will follow the same rule when they move onto Kettle.UI.
- **Time of day:** 8 h is very misty and 20.5 h to 0.5 h very blue and dark. Those come from Bards' DayNightCycle settings as Kettle reads them; a Unity shot at those hours from the same place (the hour, camera position and heading) would tell whether they match.

## Activity feed, voice removed (judgement calls, 2026-12-18)

- **Removed whole:** the voice provider, push-to-talk/always-listening, the mic, the sentence grammar and live mode's caption and pointer ring. The game's own voice chat (VoiceCapture) is separate and stays.
- **Unmatched Ctrl K text becomes an ask as typed** (to the agents' folder); nothing on our side tries to understand it.
- **Colours by source:** you white, the command bar copper, agents blue, files amber, peers green, scripts dim, rollbacks red. A change by you toasts without a "who" prefix; anyone else's toast names them.
- **"git" vs "disk":** a file change is credited to git when the project's repository moved (HEAD, ORIG_HEAD or FETCH_HEAD written) in the last 20 s; otherwise disk.
- **Peers:** `EditCommands.Record("peer", "peer:<name>", ...)` is the hook; nothing calls it yet, because networked edits don't exist yet (Netcode syncs game state, not editor edits).
- **History is called Activity now;** saved workspaces and hosts that say "History" still work.

## Projects and `kettle` (G1, judgement calls, 2026-12-18)

- **Bards' project file lives in the engine repo** (`projects/bards/kettle.project.json`), because Bards' repo can't be changed; it points at `C:/Projects/bards` as its Unity folder. If Bards should carry its own project file, that's one small file on a branch of Bards (your call).
- **hosts/Bards stays** as a thin development host (the generic host with Bards compiled in): CLAUDE.md's check command and `projects/bards/tools/watch.ps1` (dotnet watch, hot reload) use it. `kettle run projects/bards` does the same by building Bards' code first and loading it.
- **The plug-in references Bards' game assembly** (the world plan types live in Bards' scripts).
- **Hot reload under `kettle run`:** decided in G2: `kettle edit` on a project with script folders runs it under `dotnet watch` (a generated host project in `.kettle/host` referencing the engine and the scripts, like hosts/Bards), so saved scripts apply to the running game; `kettle run` and builds load the built assembly. It needs the .NET SDK, which building scripts needs anyway.

## Builds (S1, judgement calls, 2026-12-18)

- **What's packed:** a Unity-compatible project's Assets, ProjectSettings and Packages without source code (.cs, .asmdef; a script's .meta stays, it's the script's id), plus from Unity's package cache (1.6 GB) only every .meta and the files a 200-frame run of each build scene opened (traced with `--record-assets`). Something a package provides that's only opened later in play would be missing; the log would name the file.
- **The clean-folder check** puts the build's files into a fresh folder (hard links on the same drive, so it costs no space), blocks the Unity folder, the project folder and the engine checkout with `KETTLE_BLOCKED_PATHS` (every asset path the engine opens passes `AssetFiles.Use`, which refuses blocked ones loudly) and runs with no dotnet on the PATH. C:\Projects\bards is never renamed.
- **Shaders ahead of time:** the build runs each scene once from the build folder, filling `ShaderCache`; DXC still ships, so a variant that wasn't seen compiles on the player's machine.
- **The program is `kettle.exe` renamed after the game** (Bards.exe), beside `kettle.project.json` (the shipped layout). Logs and crash files go to `%LOCALAPPDATA%/<game>/logs`.
- **No trimming:** the engine and the compat layer use reflection throughout; ReadyToRun only.
- **Disk space:** C: had about 1 GB free during this work. A Bards build is about 0.5 GB; the build deletes its previous folder first.

## Steam (S2, judgement calls, 2026-12-18)

- **Steamworks.NET comes from Bards, not NuGet.** Bards uses Steamworks.NET 2025.164.1 (MIT) from its package cache, the version matching its steam_api64.dll. The NuGet packages are repackagings by others at other versions. So the game build compiles Bards' copy of the wrapper (as Unity does), and a release build carries Bards' own steam_api64.dll. The engine itself has no Steam dependency.
- **steam_api64.dll's licence:** Valve's redistributable under the Steamworks SDK agreement, not a permissive licence, so CLAUDE.md's rule doesn't cover it. It's Bards' dependency (its Unity build already ships it) and is copied from Bards' package cache into the build, never into this repo. Say if you'd rather it came from somewhere else.
- **Steam only with --steam in development.** Development runs and the automated checks don't load steam_api64 unless asked, so they never sign into your Steam client (or show you as playing). `--steam` sets the app id from the project (5582170) the way a steam_appid.txt would. Release builds always have Steam; launched outside Steam (no app id) they quietly fall back to local names and LAN rooms. No steam_appid.txt is ever written.
- **Room codes over Steam:** a room is a public Steam lobby with data `code` (six characters, the LAN alphabet), `host` (the host's Steam id) and `kettle`=1; joining searches lobbies worldwide for the code, then connects peer to peer through Steam's relay to the host's Steam id (Steam Networking Sockets, virtual port 0). A typed address (with "." or ":") is always LAN; a code Steam doesn't know is tried as a LAN code. **Untested against real Steam:** it needs two machines (or accounts) running Steam with the app. The LAN path is unchanged and still checked.
- **Persona names** come through Bards' own SteamAccount once Steam initialises (a release build launched from Steam); not tested here for the same reason.

## Uploading to Steam and CI (S3, 2026-12-18)

- **The one command** (after installing steamcmd to C:\steamcmd and logging in once with `C:\steamcmd\steamcmd.exe +login <account> +quit`):
  `powershell -ExecutionPolicy Bypass -File tools/steam-upload.ps1 -User <account> -Project projects/bards` is the dry run (Preview); add `-Upload` to upload to the "kettle" beta branch (`-Branch name` for another; "default" and "public" are refused). The branch has to exist in Steamworks first (SteamPipe > Builds > beta branches). The dry run hasn't run here: steamcmd isn't installed on this machine and needs your login.
- **Proposed CI change (not made; Bards' repo is yours):** a second job in `.github/workflows/build-pc.yml` beside the Unity one, on a Windows runner:
  1. check out Bards and the Kettle engine side by side (the engine repo isn't on GitHub yet, so this waits for you to publish it);
  2. Unity's package cache doesn't exist on a fresh runner, so the job either restores Steamworks.NET (the git package Bards' manifest names) into `Library/PackageCache`, or the game builds without Steam;
  3. `dotnet run --project kettle-engine/hosts/Kettle -- build kettle-engine/projects/bards --version ${{ version }}` with `KettleUnityRoot` pointing at the checkout (the project file's root would become a relative path or an argument);
  4. upload with the existing Kettle-Games/ci Steam step to a separate branch (e.g. "kettle"), never the one the Unity build sets live.

## New projects (G2, 2026-12-18)

- **Gameplay API: Kettle's component API keeps Unity's names** (`MonoBehaviour`, `Transform`, `Time`...). There is no second, `Kettle.*`-named gameplay API: writing one would duplicate the compat layer and split the engine in two. New projects get Kettle's own *formats* (Kettle JSON scenes and materials, `kettle.assets.json` instead of .meta files, `kettle.project.json`) and use the one API. Whether you want different names (e.g. `Kettle.Behaviour`) is your call; it would be a thin alias layer.
- **Scene files keep the `.unity` extension** (docs/Formats.md: readers sniff content, renaming extensions is a later pass). A new project's `Assets/Scenes/Main.unity` is a Kettle JSON document.
- **The editor saves into a new project's own files** (`"edits": "."`), not an overlay; a Kettle file is written back as Kettle JSON (before this, a save turned it into YAML). Bards keeps its separate edit layer.
- **Still Unity-style for editor-made assets:** "New scene…" in the editor writes a YAML scene with .meta files; in a Kettle project it should write Kettle JSON and add to `kettle.assets.json`. Next, with G3.
- **Found on the way (engine bugs, fixed):** a light's shadow settings (`m_Shadows`) were never read from scene files (Bards' sun got its shadows from scripts), and projects without a render-pipeline asset used a tiny shadow bias (acne). Bards' Overworld is pixel-identical after both.
- **Switching projects starts a new editor process** (G3) rather than unloading one game's code and assets in place: .NET can't unload the default load context, and a fresh process is what a game's statics expect. The old editor saves unsaved changes, then closes. Not tried here: the native folder picker (it opens a window on your desktop); the commands behind it are checked.

## The second game (G4, 2026-12-18)

- **Coin Rush** is in `C:\Projects\kettle-sample` (outside both repositories, as asked; not a git repository: yours to init or move). A ball rolls around an arena of pillars collecting coins against the clock; the HUD is Kettle's UI with glass panels; left alone it plays a demo. Its own scripts, a rules asset, five materials, primitives only, nothing from Bards.
- **Engine gaps it hit, all fixed in the engine:** `GameObject.CreatePrimitive` was a stub (now the built-in mesh, Default-Material and the right collider); a script added during another script's Update got its Update before its Start (Unity never does that: coins spawned mid-round sat at the origin); text with letter spacing wrapped one letter early; `UnityEngine.Vector2` didn't convert to `System.Numerics.Vector2`, which Kettle's UI takes; a Kettle project's shipped build had no content folder (`"content"` in the shipped project file, and `kettle.assets.json` packed).
- **Not there yet:** trigger messages (OnTriggerEnter: the game measures distances). (Default project settings, an input map, quality and theme, came after: see STATUS, G2.)

## Look parity with Unity (S4, 2026-12-18): Unity captures needed

There are no recent Unity captures at matched cameras and times (Tools/WorldPreview/Previews are generated ground and water previews), and I don't drive Unity, so the side-by-side waits for these. In Unity, Play the Overworld, then for each shot set the hour (the map screen's time-of-day setting, or `DayNightCycle.SetHour`) and pause the cycle; 1600×900 or larger, the game's own camera, no editor overlays:

1. **Golden afternoon in the field with the player:** at the spawn, hour 17.5, the default follow camera (Kettle's: the top of `docs/status/look/kettle-field-sheet.png`).
2. **Noon, same place:** hour 12 (the middle of the sheet).
3. **Dusk at the castle:** hour 19.5, from the road outside Chorus's gate looking at the walls.
4. **The swamp:** Bellow (Toad Swamp), hour 15, standing at its edge looking in.
5. **A close-up of the bard:** hour 16, the camera about 2 m from the player's face (the character material, the outline, the face).
6. **The map screen** at any hour.

Put them anywhere (e.g. `C:\Projects\bards\Captures\` or send them) and say the hour of each. Kettle's side of 1, 2 and dusk at the spawn is in `docs/status/look/` (`kettle-field-sheet.png`). What already shows without Unity: noon is washed out, grey-green and hazy (low contrast, strong distance haze), matching your note; golden afternoon reads well; a faint ring pattern shows on the grass at noon (bottom right). Fixes wait for the references, so they move toward Unity's look and not away from it.

## A Kettle-native start flow and lifecycle? (2026-12-18)

Today every project, Coin Rush included, boots and runs through Unity's model: the project's `startScene`, static
`[RuntimeInitializeOnLoadMethod]` methods, plug-ins' `Install`, and `MonoBehaviour` with Awake / OnEnable / Start /
Update / LateUpdate / FixedUpdate in Unity's order (the order is written up in the session's answer and in
`src/UnityCompat/Engine/PlayerLoop.cs`). The open choice: add a Kettle-native layer beside it (a `"game"` entry class
with `OnBoot` / `OnSceneLoaded` in place of static attributes; behaviours with the same phases under Kettle's own names),
or keep Unity's model as the one way. Unity's names keep working for Bards either way. Nothing is built until you say;
the default stays Unity's model.

## A `restart` command? (2026-12-18)

The game always runs in the editor and never restarts on Play/Edit, so testing a game's start flow again (Bards' menu
into the Overworld) means quitting and running `kettle edit` again. Proposed: `restart` in Ctrl K and the ⋯ menu, which
saves unsaved edits and starts a fresh process on the start scene (as the project switcher hands over), the only way
statics in game code reset too. Not built until you say.

## Linux / Vulkan backend (judgement calls, 2026-12-18, cloud session)

Made so a cloud session (Linux, no GPU) can run and look at the engine while you travel; it is also the Linux and Steam Deck path.
- **SPIR-V from the same HLSL, no new dependency.** DXC (already here) emits SPIR-V; the alternative, SDL_shadercross, isn't on
  NuGet. DXIL is still compiled for its reflection, so the binding code didn't change; a Vulkan run compiles each variant twice.
- **Stage linking by patching the module** rather than writing `[[vk::location]]` into the HLSL: DXC tags each input and output
  with its semantic (`-fspv-reflect`); vertex inputs TEXCOORDn get location n (SDL's attribute locations) and fragment inputs the
  vertex shader's location for the same semantic; the tags are stripped.
- **Vortice is bypassed for Compile off Windows only** (`DxcNative`); Windows keeps the proven Vortice path.
- **D3D cbuffer packing** (`-fvk-use-dx-layout`) keeps the reflected offsets valid; validation flags it only where a vector
  straddles 16 bytes (fixed in the UI shader). Bards' own cbuffers raised nothing in the runs here.
- **XR stays D3D12.** OpenXR on Vulkan through SDL needs its Vulkan device properties; left for when a Linux headset matters.
- **Headless frames in flight: 3.** Without it lavapipe crashed after ~66 frames (descriptor pools of queued frames exhausted
  the process's memory maps). Windowed runs are unchanged (the swapchain paces them).
- **`--editor` opens Edit at start again** (it had stopped: the flag set a field the editor didn't read), after the first frame
  so the free camera starts where the game camera looks.
- **Bards' package move:** Bards' main now takes `com.kettle.inputicons` from Kettle-Games/core as a git package, so
  `Packages/com.kettle.inputicons` is gone; the game project now also looks in `Library/PackageCache` (where Unity puts it on
  your PC) and `KETTLE_CORE`. Nothing in Bards changed.

## Authored and live (judgement calls, 2026-12-18, cloud session)

- A field's authored value, when nobody edited it, is read from its file. For prefab instances (the value may come from the prefab or an override) and for fields that hold object references, it counts as unknown: `reset` leaves them alone and `authored` says so.
- `reset` sets live values only. It is not an undoable edit and marks nothing dirty, because the authored data does not change.
- The inspector mark and a reset menu item belong in `src/Kettle.Editor`. They wait for the PC session, which has uncommitted editor work there.

## P1 Consoles: what a Switch port needs (research, 2026-12-18, cloud session; for the user to decide)

From public sources only (web search; the details sit behind NDAs and need checking once there is access):

- **Access comes first.** Everything below needs a Nintendo Developer Program registration and a signed NDA for Switch / Switch 2 (and the same with Sony and Microsoft later). Nothing can be built or tested before that.
- **SDL3 is there.** SDL's wiki lists Switch and Switch 2 as supported, through a separate NDA-only fork under zlib, free to NDA'd developers; the README says to contact Ryan C. Gordon (icculus) for access. PS4/PS5 forks exist on the same terms. Xbox goes through Microsoft's GDK (D3D12, public SDL code, private GDKX libraries). Commercial games ship on these ports.
- **.NET via NativeAOT is a proven path.** FNA's Switch builds run on NativeAOT, with SDL holding the platform code; MonoGame's foundation voted to move its console ports to NativeAOT and join that effort. An undated studio post (Viridian Software) claims the first NativeAOT game to pass Switch certification. FNA's console notes and consulting are under NDA. Porting houses that take C#/SDL games exist (FNA's docs name contacts); a partner is the usual route for a small team.
- **What it means for Kettle** (from our own code, checkable now):
  - **NativeAOT.** Kettle has never been built with `PublishAot`. The host loads the game assembly by name (`KettleHost.Load`, `AssemblyLoadContext`), and the compat layer creates components by `Activator.CreateInstance` and reads fields by reflection. NativeAOT allows reflection on types it keeps but no loading at run time, so a console build must compile the game in and keep its component types (trimming roots or a generated registry). Hot reload and the editor stay PC-only.
  - **Shaders.** We compile HLSL with DXC at run time and cache it. Consoles take SDL GPU's "private" shader format (`SDL_PROP_GPU_DEVICE_CREATE_SHADERS_PRIVATE_BOOLEAN` exists in our binding), made by the platform's own tools. Console builds need every variant compiled ahead of time; the cache key already has a target (`ShaderTarget`), so a third target is the natural place.
  - **Native libraries.** Jolt (JoltPhysicsSharp), HarfBuzz, cimgui (ImGui.NET, editor only) and SDL need console builds of their C/C++ code, statically linked. Jolt and HarfBuzz are portable C++; the platform SDK compiles them under NDA. LiteNetLib (managed UDP) would give way to the platform's networking for online play; OpenXR and D3D12/Vortice don't ship on Switch.
- **Nothing blocks it in principle.** The open question is who does it: us with the NDA and devkits, or a porting partner.
- **Proposed next step, no platform code:** make the shipped game build under NativeAOT on PC and Linux (`kettle build --aot`), shaders precompiled and the game linked in. That is most of the console work and a faster start on PC anyway. Waiting for your go-ahead, as PLAN says.

## Game-agnostic engine: what is left (2026-12-18, cloud session)

You asked for an engine designed game-first-agnostic, with nothing shaped by how Bards was built. Done is in STATUS (Game-agnostic engine). Left, and why:
- **In `src/Kettle.Editor` (waiting for the PC merge, which has editor work in flight):** the terrain panel's "saved to Overworld.edits.json" text (should name `WorldSettings.Current.Edits`); the new-script hint pointing at `tools/watch.ps1`, which is Bards' watch loop (moved to `projects/bards/tools`). A generic `kettle run --watch` would replace it.
- **No MIDI or synth code is in the engine.** Bards' synth (MeltySynth) lives only in its own game project. Audio has a generic PCM voice and mixer.
- **Terrain layer stages** "landform" / "finish" stay: a generic idea (strokes a world generator builds on vs on top of the result), and renaming them would break existing edit files.
- **Rendering approximations** first made for Bards, now documented as not yet: overlay cameras draw without a depth buffer (fine for flat HUD overlays, not for 3D view models); ColorCurves sat-vs-sat as one vibrance amount (not the full curve); global volumes only.
- **Engine tests:** now `tests/engine-project` (a `kettle new` project plus a ScriptableObject-tuned Mover, a crate, a spawn point and a point light) and 26 edit scripts in `tests/engine/edits`, run by `tools/check-engine.ps1` (no Bards needed). `debug-hud` stayed with Bards (it flips Bards' own `GameDebugSettings`). Not yet ported: the terrain scripts (the engine can't yet create a Kettle-native terrain, so they still need Bards' Overworld; a native terrain asset is the milestone that frees them), UI, and networking. `editor-workspaces` was dropped because workspaces are per project. The Bards-scene scripts (terrain, plan features, VR placing) moved to `projects/bards/tests/edits`.
- **Kettle terrains (2026-12-19):** `new-terrain` makes a flat terrain asset plus object; sculpting, save and reload work without any game. Judgement calls: the asset stores only the starting ground (flat or a 16-bit raw heightmap) and the strokes stay in the edits file, so sculpting never rewrites a big binary; a terrain with no material draws with Kettle's own terrain shader under URP's name (four layers by splat map; with no layers, grass and rock by slope, colours are material properties). A terrain asset can name a 16-bit raw heightmap and an RGBA splat image beside it (what terrain tools export). **Not yet:** a brush that paints layers into the splat map (the paint tool paints the colour map a game's material reads), layer normal maps, more than four layers.
- **Networking in a Kettle project (2026-12-19):** works end to end (tools/check-net-engine.ps1). Judgement calls: engine-provided scripts get an id hashed from their type name when the project doesn't have Unity's package .cs (a Kettle project), so scenes saved by Kettle name `NetworkManager` etc. by that id, which Unity wouldn't recognise (Unity projects keep the package GUIDs); a prefab without a GlobalObjectIdHash gets one from its asset id. **Not yet:** connection approval callbacks (every client is approved and gets the PlayerPrefab). **Answered (coordinator, 2026-12-19): yes, an object stays authored in the scene it was added to; DontDestroyOnLoad is live state.** Done: `Structure.AuthoredScene` (the file an object was loaded from or added in) replaces the live scene for refusals and saving, and nested values with ushort/sbyte/ulong/char fields now save (NetworkConfig, UnityTransport.ConnectionData); check `net-manager-live` adds a NetworkManager live, saves, reloads it with its transport and player prefab.
- **Duplicate copies live values, not authored ones** (seen building the test scene: a duplicated spinning cube kept its current rotation). Unity copies the live object too, so I left it; if you'd rather duplicates start from the authored state, it's a small change in EditCommands.
- **Smaller:** UISheet's sample text is Bards-themed; the converter's guard always protects `C:\Projects\bards` (a safety net, kept); the net check needs Bards to run on the PC (about an hour of frames per process on this CPU renderer).
