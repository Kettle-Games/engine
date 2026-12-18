# Kettle Engine — status

_Last updated: 2026-12-17 (second unattended run, in progress)._

## How to run
Bards on Kettle, in a window, from its own main menu (Play Offline / Host Game / Join Game):
```
dotnet run --project hosts/Bards
```
Controls are Bards' own: WASD, mouse, Space jump, Shift dash/climb, E interact/ride, hold the left mouse button
for the instrument wheel and the right one for the voice wheel, M map, J journal.

Useful options:
- `--scene Assets/Overworld.unity` starts in the world with the offline player.
- `--headless --frames 300 --shot docs/status/x.png` saves a screenshot; `--camera x,y,z,yaw,pitch` flies the view.
- `--replay tools/replays/<name>.json` plays recorded input; add `--fixed-dt 0.0166667` for exact repeats.
- `--edit-script tools/edits/<name>.json` runs editor commands and checks.
- `--stereo` renders two eye views side by side.
- `--editor` opens the in-game editor from the start (F1 toggles it any time; F2 hands mouse and keys back to the game).

Host and client on this machine (loopback only):
```
powershell -ExecutionPolicy Bypass -File tools/net-local.ps1
```

Engine samples:
```
./build.ps1
dotnet run --project hosts/Sandbox -- --headless --frames 10 --shot docs/status/sandbox-scene.png             # renderer + Bards shaders
dotnet run --project hosts/Sandbox -- --headless --terrain --frames 30 --shot docs/status/sandbox-terrain.png  # real Overworld heightmap
```

## Milestones
| | State |
|---|---|
| M0 Skeleton | ✅ SDL3 GPU (D3D12) device, offscreen backbuffer, window/headless, PNG screenshots, lit cube |
| M1 Bards compiles | ✅ all 407 Bards scripts compile against the compat layer (core, graphics, UI/TMP, physics on Jolt, audio, input, netcode over LiteNetLib) |
| M2 Bards runs offline | ✅ Menu and Overworld load (scene + prefabs + importers for shaders, materials, textures, meshes, terrain, RenderSettings) and run with the offline player through the render bridge; HUD and menus draw |
| M3 Renderer | 🔨 scene renderer ✅: all 59 Bards/TMP shader passes compile (ShaderLab parser, DXC, URP stand-in includes); forward + cascaded shadows + skybox + depth/opaque copies + transparents + post; terrain mesher (chunk LODs, skirts, holes, dirty regions); stand-ins for Unity's built-in shaders (URP Lit/Unlit/Particles, Standard, Sprites, UI, procedural sky, error); the project's URP asset (PC_RPAsset) and its renderer features load and run: Bards' frosted-glass blur, Bards' god rays (URP Full Screen Pass) and SSAO (the engine's own). **MSAA 4×** as Bards' URP asset asks: opaques draw multisampled and resolve, a one-sample depth prepass feeds `_CameraDepthTexture`, SSAO and the transparents' depth test; foliage gets real alpha-to-coverage ([msaa-compare.png](docs/status/msaa-compare.png): left `--msaa 1`, right 4×; about 2–4 ms more a frame, within the laptop's thermal noise). Camera viewport rects: Bards never sets one (every camera is full screen), so they're left out. Not yet: terrain add pass (>4 layers) |
| M4 Physics and player | 🔨 Jolt world with Bards' colliders and terrain; the bard walks and jumps from a replayed keyboard script (`--replay tools/replays/walk-forward.json`). Riding works: `--replay tools/replays/ride-horse.json` walks to the horse, mounts with E and rides up the path with the riding prompts shown ([riding.png](docs/status/riding.png); `--edit-script tools/edits/ride-check.json` logs the mounted horse). Climbing works: `--fixed-dt 0.0166667 --replay tools/replays/climb-sign.json --edit-script tools/edits/climb-check.json` holds Dash into the caravan beside the spawn, grabs on (ClimbState Climbing at f270), climbs with W, pulls up (PullingUp at f390), peaking 4.2 m higher. Replays only repeat exactly with `--fixed-dt`. Step-up not yet checked on its own |
| M5 Audio | 🔨 SDL3 audio, AudioSource/filters/OnAudioFilterRead in place (AudioCheck passes); AudioSource fields load from scenes. In the game: the bard's SoundFontSynth (Bards' own synth on OnAudioFilterRead) plays notes — `KETTLE_AUDIO_WAV=out.wav … --edit-script tools/edits/play-notes.json` captures them (MIDI 69 measures 440 Hz). The voice wheel (hold the right mouse button) sings through all 8 wedges: `KETTLE_AUDIO_WAV=out.wav … --fixed-dt 0.0166667 --replay tools/replays/play-wheel.json` circles the mouse and records a run of sung notes ([voice-wheel.png](docs/status/voice-wheel.png)). This needed Unity's packed-hex form of number arrays (`notes: 3c0000003e…`), which also fills the drum pads' pitches. An equipped instrument plays too: `--replay tools/replays/play-guitar.json --edit-script tools/edits/equip-guitar.json` gives the bard the Classical Guitar, holds the left mouse button and records about 2.5 s of guitar notes ([guitar-wheel.png](docs/status/guitar-wheel.png)). The microphone records through SDL3 in a window (Bards' VoiceCapture opens the default device); headless, `KETTLE_MIC_WAV=file.wav` plays a WAV file as the microphone (a 220 Hz tone gives VoiceCapture level 1 on its Microphone source). Not yet: music loops against the world beat |
| M6 Live editing | ✅ **The in-game editor (F1, or `--editor`)** draws over the running game with Dear ImGui (ImGui.NET) through SDL GPU: a hierarchy of the loaded scenes (search, prefab instances in blue, unsaved objects in amber, right-click to (de)activate or frame), a list of loaded assets (tuning profiles, tables), an inspector over serialized fields (Header, Tooltip, Range sliders, Min, TextArea, enums and flags, vectors, colours, nested classes, lists, object references you can click through; Bards' `[Wiring]` / `[Engineering]` / `[Placement]` roles as W/E/P badges), move / rotate / scale handles (W/E/R, Ctrl snaps), click-to-select by mesh triangles, a free camera (hold the right button: WASD/QE, Shift, wheel = speed; F frames the selection), pause / step / speed, undo / redo (Ctrl+Z/Y) and Save (Ctrl+S). While the editor is open the mouse belongs to it and the keys to the game (F2 gives both back to the game). Saving: assets and scene objects save into the edit layer `edits/bards/` (never into Bards); objects inside prefab instances save as `m_Modifications`. Proof: `--fixed-dt 0.0166667 --replay tools/replays/editor-inspector.json --edit-script tools/edits/editor-inspector.json` drags Jump Height in the inspector (1.5 → 3.89) and Ctrl+S writes only that line ([editor-asset.png](docs/status/editor-asset.png)); `…/editor-drag.json` drags Player Spawn's red arrow, undoes, redoes and saves one changed line of `Overworld.unity`, then a click on the bard's hat selects the Crown ([editor-pick.png](docs/status/editor-pick.png)). The edit layer + live reload from before still work (`tools/edits/jump-height.json`: changing the asset on disk mid-run changes the next jump). Closed, the editor costs nothing (309 B/frame as before); open, about 4.5 KB/frame. Not yet: Unity's own components (Light, Camera, Renderer…) are shown read-only; adding/removing components or objects; list sizes; assigning object references; live reload of scenes, textures and shaders; code hot reload |
| M7 Networking | 🔨 Bards runs as a host and two clients, each its own headless process on this machine (loopback only): `powershell -ExecutionPolicy Bypass -File tools/net-local.ps1` (`-Clients N`; client 2 joins with the host's room code). All three players spawn on all three sides with the right owners; NetworkVariables, RPCs and transforms flow between every pair (clients through the host); each joiner's synchronized variable state equals the host's snapshot (`[net-vars]` digests); 14/14 log checks, no errors. Leaving and rejoining: `tools/net-rejoin.ps1`: a client presses Bards' Leave (`--net-leave-at N`) and joins again from the Menu (`--net-rejoin-at M`, new client id); a killed client is timed out by the host (about 15 s); a late joiner gets the current spawned objects and variable values; leavers' players and owned objects despawn on every side; 12/12 checks. NetCheck passes (`dotnet run --project tools/NetCheck`: 37 + 24; `-- --multi`: host + 3 peers, rejoin, kill, late join, host going away, room codes: 34 + 22 + 11). LAN room codes: Create Room shows a code of the LAN address (6 characters for 192.168.x.y on the default port); typed codes tolerate spaces, case and O/I. Logs: `logs/net/<host\|clientN>/latest.log` (`--log-dir`). Screenshots: [net-host.png](docs/status/net-host.png), [net-client2.png](docs/status/net-client2.png), [net-rejoin-client3.png](docs/status/net-rejoin-client3.png). Not yet: voice, the menu buttons clicked (sessions are started by reflection), Bards' host leaving under connected clients, LAN play across machines, the Steam relay |
| M8 UI | 🔨 uGUI + TMP compat: Canvas/RectTransform layout, Image, TMP SDF text with Bards' font, layout groups, buttons/EventSystem; screen-space canvases drawn after post with rect clipping; world-space canvases and 3D text (nameplates) in the camera's transparent pass; the map and journal screens and the radial wheels (URP overlay camera) draw; uGUI Mask stencils work on screen-space canvases (not yet on world-space ones). **Dynamic fallback characters:** a character missing from a static TMP atlas is rasterised from a dynamic fallback's source font (stb_truetype, TMP's own distance encoding measured off the atlas: 0.5 + d / 2·_GradientScale) into the atlas's free rectangles, so it draws in the same mesh. ○ (U+25CB) in the voice debug HUD now shows ([tmp-dynamic-glyph.png](docs/status/tmp-dynamic-glyph.png); `tests/edit-scripts/debug-hud.json` turns Bards' debug mode on in memory). Long-term plan: native UI in `docs/UI.md` |
| UI (docs/UI.md) | 🔨 **U1–U4 done, U5 half done** (`src/Kettle.UI`, `tools/UISheet`). U1: one SDF shape shader (rounded rects, circles, rings, arcs and wedges, lines, borders, gradients, soft shadows, anti-aliased nested clips with faded edges), batched into a draw per texture run ([ui-shapes.png](docs/status/ui-shapes.png)). U2: TTF/OTF text through HarfBuzz with a Segoe UI → Yu Gothic fallback chain, exact-size raster below 30 px and above it **multi-channel distance fields** (MTSDF from Kettle's own generator, written from Chlumský's method): sharp corners at any size, with true distance in alpha for outlines, shadows and glow; Release generation takes 0.25 ms per Latin glyph and 0.66 ms per Japanese one ([ui-msdf.png](docs/status/ui-msdf.png)), outline/shadow/glow, wrapping (with Japanese line-break rules), rich text with inline icons, ellipsis ([ui-text.png](docs/status/ui-text.png)). U3: an immediate-style tree with stable IDs, flexbox layout plus anchors (layout skipped when nothing changed), styles as JSON data with live reload, tween and spring transitions. U4: spatial focus, scopes and modals, mouse/keyboard/pads, several pointers, click vs drag, scrolling. U5: frosted glass as a style; offscreen canvases for world-space panels; **the layer runs over the game** (`NativeUi.Draw`), first screen the performance HUD (F3, [perf-hud.png](docs/status/perf-hud.png)). The test screen from docs/UI.md: [ui-test-screen.png](docs/status/ui-test-screen.png), 0 bytes per steady frame; `dotnet run --project tools/UISheet -- checks` runs 29 behaviour checks. **VR panels**: a UI tree drawn into a RenderTexture shown on a world quad, a controller ray as its pointer — the first is the sculpting panel on the left wrist (tool, radius, strength, undo, redo, save), checked with the mock: the scripted right hand pressed Lower ([xr-panel.png](docs/status/xr-panel.png)). **UI inspector** (editor → View → UI inspector): the native UI trees running in the game (screen overlay, VR wrist panel), each node's kind, rect and text; Pick outlines the node under the mouse and selects it on click; the style's fields edit live (sizes, edges, corners, colours, enums, text style) and save field by field into the style sheet file they came from, keeping `extends` and the other entries ([ui-inspector.png](docs/status/ui-inspector.png); `tests/edit-scripts/ui-inspector.json`). Not yet: U6 (porting Bards' wheels and map circle needs changes in Bards — see QUESTIONS) |
| Terrain editor (docs/TerrainEditor.md) | 🔨 **T1 done.** Strokes are vector data (tool, radius, strength, hardness, dabs at millimetre precision) in ordered layers, saved to `edits/bards/Assets/World/Overworld.edits.json` (never into Bards) and replayed on load on top of the baked terrain — reload reproduces the live result bit for bit (height checksums match). Raise, lower, smooth (detail-keeping box blur via a summed-area table), flatten (to the height under the stroke's start). A dab touches only the samples under it; the renderer re-meshes those chunks and physics rebuilds those tiles (the player rode a sculpted hill up 19.8 m, [terrain-t1-hill.png](docs/status/terrain-t1-hill.png)). Layers: show/hide, opacity, add, delete, reorder; all of it, and every stroke, undoes through the editor's one undo stack. In the editor: T or View → Terrain sculpting, a brush ring draped on the ground, LMB paints, Shift inverts, Ctrl smooths, [ ] radius ([terrain-t1-editor.png](docs/status/terrain-t1-editor.png)). The brush (`TerrainBrush`) takes rays and pressure, so VR and scripts drive it the same way; edit scripts have `sculpt` and `terrain-layer`. **T6 (VR)**: see M10 — ray and direct sculpting with trigger pressure, world grab and scale, haptics. Brushes are airbrushes (they keep building while held, 15 dabs/s, recorded as dabs so replay stays exact), and during a stroke the ray aims at the plane through the stroke's start so a rising hill doesn't run at the viewer. **T2 (part)**: objects standing on the ground ride it — the topmost transforms within 0.75 m of the unedited ground with no Rigidbody (76 on the Overworld: signs, rocks, landmark props), and Bards' ScatterField instances (17,544 trees, rocks, flowers: moved in the running game's list and rebuilt with the field's own `Rebuild()`, at most once a frame) move with the height under them as dabs land ([terrain-t2-trees.png](docs/status/terrain-t2-trees.png): before/after, the tree and flowers ride the new hill); collision and the grass (which reads the heightmap) already follow. **T2 overlays**: slope bands (flat / walkable / steep / cliff), 10 m height bands and contour lines (any step, a heavier one every fifth, anti-aliased at two texels per sample) on a patch draped around the brush, rebuilt only when the brush wanders, the heights change or the mode changes (editor checkboxes, VR follows the ray, edit scripts `terrain-overlay`; [terrain-t2-overlay.png](docs/status/terrain-t2-overlay.png): slope + 2 m contours over the new hill). **T5 (paint, first cut)**: a Paint tool in the same stroke system (editor swatches from Overworld.json's palette, read only; VR tool cycle and wrist panel; edit scripts `"tool": "paint", "paint": "Meadow"`): dabs recolour Bards' baked ground map (Generated/Ground.png in memory) and push the road mask to "no road" under them, so painting over a stone road takes the cobbles away; one upload a frame, undo/redo/layer visibility exact (repaint from the unpainted maps), replay after reload pixel-identical ([terrain-t5-paint.png](docs/status/terrain-t5-paint.png): a Meadow disc over the road on a new hill, a Canyon Sand path across it). **T5 scatter brush**: Scatter places instances of any of the ScatterField's 25 kinds (birch, oak, boulder, wildflowers…) inside the brush at a density, hashed from the dab so a saved stroke replays the same trees; Erase hides instances (any kind or one) under it; undo/redo rebuild the field from the generated list plus the visible strokes ([terrain-t5-scatter.png](docs/status/terrain-t5-scatter.png): a birch grove scattered north of the spawn, identical after reload). **T3 (background regeneration)**: layers now have a stage, and new layers default to **landform**. When a landform stroke ends, or is undone, or a landform layer is shown, hidden, faded, moved or deleted, Bards' own generator runs again on a worker thread (`hosts/Bards/World/WorldRegen.cs`) with those strokes put in right after its early shapes. Lakes, rivers and roads therefore route and grade over the sculpted ground. It then bakes the ground colour, road mask, grass, mist and players' map at the scene textures' sizes, and on the main thread swaps them in along with the prop list, river ribbons, road network and settled heights. Finish-stage strokes, paint and scatter are replayed on top. With no strokes the regenerated world matches the baked one exactly: all four maps differ by 0 and the cobbles are unchanged. A 23 m hill across the north road made the road re-route west around it and opened a new pond ([terrain-regen.png](docs/status/terrain-regen.png), before | after). A run takes 8–14 s to generate, 1.4–6 s to bake and 0.3–0.9 s to swap; the editor keeps running meanwhile, and a newer change cancels an older run. Edit-script command: `terrain-regen`. (A regenerated world differs from the one Bards baked in 1,319 height samples, by up to 1.4 m, all near the Thrum cave mouths: the baked terrain looks a generator version older; every map matches.) **T4 (plan handles)**: View → World plan lists every region, site, muse, flower field and the spawn of Overworld.json, and draws their handles on the ground (regions with their outline). Drag a handle and its bearing and distance are rewritten, measured from the castle or from the place it is `near`; pick a place and its knobs (numbers, pairs, flags, words) are edited in the window. The plan text is changed in place, comments and alignment kept (`JsoncText`): a diff shows just the numbers. Each change is one undo step and regenerates the world. When the new world swaps in, the landmarks, muses, crows, flower fields, lakes, music zones and the spawn move to their new places at the same height over the new ground (they keep riding later sculpting there). Landmarks are rebuilt by Bards' own LandmarkBuilder (ivy included) when they move or their knobs change: West Watchtower at height 24 instead of 14 ([terrain-t4-knobs.png](docs/status/terrain-t4-knobs.png)). Ctrl+S saves the plan into the edit layer (`edits/bards/Assets/World/Overworld.json`), and on the next start the edited plan regenerates the world. Checked by a scripted mouse drag (`--replay tools/replays/plan-drag.json --edit-script tests/edit-scripts/plan-drag.json`: Canyon Wall dragged 230 m, regenerated, moved and rebuilt, [terrain-t4-plan.png](docs/status/terrain-t4-plan.png)) and `tests/edit-scripts/plan-move.json` (edit-script commands `plan-window`, `plan-move`, `plan-set`, `plan-save`, `plan-report`). **T5 (shapes and lines)**: the World plan window's *Shapes and lines* section places stamps (mountain, ridge, mesa, crater, knoll, ravine, gorge) at the view's centre and draws lines on the ground (click points, right-click or Enter to finish): road, trail, river, ridge line, cliff, wall. Each is drawn in the scene with its outline, its points drag, its knobs (radius, height, width, yaw, grade…) edit in the window, Delete removes it, and every change is one undo step and regenerates. They are saved to `edits/bards/Assets/World/Overworld.features.json` and go into Bards' own generator, unchanged: stamps and ridge lines as its shapes, roads and trails as road requests (its router and grading), rivers as river requests through the drawn points, from the water nearest the first point into a lower water near the last (or downhill as a stream), walls as its ruined-wall landmarks built by LandmarkBuilder with ivy. Cliffs are the engine's own step along the line. [terrain-t5-shapes.png](docs/status/terrain-t5-shapes.png): the editor with handles, a wall by the swamp, hillshades of the generated ground (`feature-shade`) with every stamp and line, the river from the moat into Pond 3, and a road drawn by mouse (`--replay tools/replays/features-draw.json`). Edit-script commands: `feature-add`, `feature-set`, `feature-move`, `feature-delete`, `feature-save`, `feature-report`, `feature-shade` (`tests/edit-scripts/features.json`). Not yet: ScatterField's colliders (built once on Awake) stay put, new instances don't ride later sculpting, painting roads *in* (the mask only clears), grass density and mist from paint, the brush ghost, new places (a site added in the plan is laid out, but its meshes need Generate Open World in Unity); brushes run on the CPU (a dab is well under a millisecond at 1.17 m spacing); heights stay inside the terrain's 0..600 m range |
| M10 XR | 🔨 **OpenXR through SDL3 GPU works end to end against a headset-less runtime.** `--xr` asks the system's OpenXR runtime (the Khronos loader ships from NuGet; this laptop has Meta's runtime but no headset connected, so it falls back to the screen with a warning). SDL creates the instance and system with the D3D12 device (XR_KHR_D3D12_enable), the session and one swapchain per eye. The engine runs the session's states (READY → begin, STOPPING → end, EXITING → quit) and the frame loop: `xrWaitFrame`/`xrBeginFrame` pace `GpuDevice.BeginFrame`, the eyes are located at the predicted display time, rendered (full post chain and URP features, one shadow map) into eye targets, copied into acquired swapchain images on the frame's command buffer, released after submit, and ended with a projection layer. Shutdown goes the spec's way (request exit, empty frames until STOPPING). The screen camera is the rig (its position and heading; the head adds pitch and roll); the window mirrors both eyes with the HUD. **Checked without a headset** by `--xr-mock`: an OpenXR runtime written in C# (`src/Kettle.XrMock`) that SDL loads as the loader through a jump-stub DLL generated at run time. It creates real D3D12 swapchain textures on the game's device, scripts the head pose (`KETTLE_XR_MOCK_HEAD=yaw,pitch`), checks call order (650 frames, 0 validation errors) and reads back what was submitted: [xr-mock-eyes.png](docs/status/xr-mock-eyes.png) is what the headset would show (2×960×1000), [xr-mock-head.png](docs/status/xr-mock-head.png) the head turned 40° right and 15° down, [xr-mirror.png](docs/status/xr-mirror.png) the desktop mirror. Release build: 21 ms a frame for both eyes at first (CPU-bound, ~1,900 draws per eye at a headset's FOV), ~16 ms after the per-draw work was cut (see Performance), 0 GCs. **Controllers** (`XrInput`): one action set with aim and grip poses, trigger, squeeze, thumbstick, a primary button and haptics per hand, bound for the Khronos simple controller, Touch, Index and WMR; the mock answers them from a keyframe script (`KETTLE_XR_MOCK_HANDS=file.json`). **World in your hands** (`VrTools`): squeeze one hand and pull to move the world, both to move, turn and scale it (god scale: hands together = tabletop; the clip planes follow the scale). **VR sculpting (T6)**: X toggles it (or `--vr-sculpt`); the right trigger sculpts where the controller points, its travel the pressure, or right under the controller when it touches the ground; stick up/down the radius, a flick the tool; haptics while sculpting; a ray and the brush ring drawn in both eyes. Checked with the mock: a scripted sweep raised a ridge (41 dabs, 158 haptic pulses, 0 validation errors), then both hands scaled the world 3× ([xr-sculpt.png](docs/status/xr-sculpt.png)). **Tool wheel on the off hand**: push the left stick and a wheel of the seven brush tools opens at the left controller (native UI wedges on a quad), the wedge under the stick lit with a haptic tick; let go to pick ([xr-wheel.png](docs/status/xr-wheel.png), `tests/xr-hands-wheel.json`: the scripted stick picks Paint). **The editor in VR**: with a session running, the editor draws onto a floating screen an arm's length in front of the head (1.4 m, in the rig's space so it stays with you when you move or scale the world; the wrist panel's Editor button opens it and recentres it); the right controller's ray is its mouse (trigger clicks, stick scrolls), the space between windows is see-through and the ray goes on into the world there, where the trigger selects what it hits. The desktop mirror shows the same editor. Checked with the mock: the scripted ray clicked Horse in the hierarchy (inspector shows it, [xr-editor.png](docs/status/xr-editor.png)), then picked the player's sleeve through the gap (`tests/xr-hands-editor.json`). **Hand tracking** (XR_EXT_hand_tracking, requested only when the runtime offers it and used only when the system supports it): 26 joints per hand each frame, with pinch and fist read from them. A bare hand with no controller acts as one: palm = grip, a shoulder-through-knuckles ray = aim, pinch = trigger, fist = squeeze. So sculpting, world grab and scale, the wrist panel and the editor all work without controllers, and the hands are drawn as bone lines. Checked with the mock's synthetic hands (`tests/xr-hands-tracked.json`): a pinch raised the ridge (41 dabs) and two fists scaled the world 3× ([xr-hands-pinch.png](docs/status/xr-hands-pinch.png), [xr-hands-grab.png](docs/status/xr-hands-grab.png)), with 0 validation errors. A runtime without the extension (`KETTLE_XR_MOCK_NO_HAND_TRACKING=1`) runs the controller tests unchanged. **Instanced stereo** (default for `--xr`; `--xr-stereo per-eye` puts back one eye after the other): every scene object is one draw for both eyes with twice the instances (eye = `SV_InstanceID & 1`, GPU-instanced data uploaded twice interleaved), into a double-wide target (left | right) rather than a two-layer array, because SDL GPU binds one array layer per render pass; the stereo shader variant (`UNITY_STEREO_INSTANCING_ENABLED`, all 197 Bards and 98 built-in variants compile) reads its eye's matrices, squeezes clip x into its half and clips at the middle (`SV_ClipDistance`), so each half has exactly the per-eye pixels. Shadows once, SSAO once on the wide image (each half as its own), then the halves are copied to the eye targets and features and post run per eye as before. A shader without a stereo variant is drawn once per eye in the same pass (logged). Checked with the mock (Overworld, 2×960×1000, 4× MSAA): [xr-instanced-stereo.png](docs/status/xr-instanced-stereo.png) matches the per-eye path to mean 0.003/255 (the only pixels off by more than 8 are 33 on the hat feather, which also moves between two per-eye runs); scene draws 3,340 → 1,781 for both eyes (1,765 of them both eyes at once), 512 shadow draws either way; renderer CPU for the scene passes ~2.8× less (median 10.7 vs 30.3 ms over 12 alternating 300-frame windows on a hot laptop), frame time median 24.5 vs 50.6 ms, best 11.1 ms vs 21.7 ms; 0 GCs, no new per-frame allocation, 0 validation errors. 90 Hz is in reach but not held on this laptop. Not yet: a real headset |
| M11 Converter | ✅ **Built; dry run by default** (`tools/Convert`, formats in [docs/Formats.md](docs/Formats.md)). Scenes, prefabs and assets become JSON (refs by ID, Unity bookkeeping left out, prefab overrides as field paths, TMP atlases as PNGs), the .meta files one sorted `kettle.assets.json`, ProjectSettings one `kettle.project.json`; file names and extensions stay, so a half-converted project still loads. Dry run over Bards (7–11 s): 508 files to convert, 623 kept, 52,242 to delete (listed only, mostly Library/), 0 problems; round-trip verify 0 mismatches over 10,572 objects. A guard refuses to write into `C:\Projects\bards`, a junction into it or a clone of it. The engine reads either format (wiring applied): a converted copy (`C:\Projects\bards-convert-test`, no .meta files, no Library/) runs the Overworld with the same warnings as the original and 0.002% of pixels different ([m11-converted.png](docs/status/m11-converted.png)); its asset database starts in 0.17 s instead of ~1 s. Run: `dotnet run --project tools/Convert -c Release -- C:\Projects\bards --verify --report report.md` (dry run), `-- <copy> --apply --verify` on a copy only. Not yet: binary TerrainData stays Unity binary, Shader Graph and FBX stay as they are, the editor still saves Unity YAML, namespace renames (later step) |

Host (left) and client (right) on one machine: each sees both bards, and the client's feed says it joined the band:

![host and client](docs/status/net-compare.png)

Bards' main menu (Menu.unity) on Kettle:

![menu](docs/status/menu.png)

Bards' Overworld on Kettle (frame 300, offline player, the game's own camera, HUD):

![overworld ui](docs/status/overworld-ui.png)

The bard after a replayed walk forward and a jump (`--replay tools/replays/walk-forward.json`), with Bards' ground fog
(its `Graphics.Blit` simulation runs on the GPU):

![overworld walk](docs/status/overworld-walk.png)

A pond (Bards/Water with depth and opaque textures, foam) and the sky over Swell (`--camera 781,65,570,0,18` and `--camera 150,50,-250,30,-15`):

![overworld pond](docs/status/overworld-pond.png)

The singing wheel (right mouse held, `--replay tools/replays/hold-voice.json`) and the map screen (`open-map.json`):

![wheel](docs/status/wheel-voice.png)
![map](docs/status/map-screen.png)
![journal](docs/status/journal-screen.png)
![overworld sky](docs/status/overworld-sky.png)

Renderer features: god rays off/on looking toward the morning sun (`--camera 150,50,-250,135,-10`), and SSAO off/on
around the bard:

![god rays](docs/status/god-rays-compare.png)
![ssao](docs/status/ssao-compare.png)

Close-up at the start (`overworld-player.png`) and a fly-over with `--camera 0,260,-700,0,22` (the game's fog is tuned for the player camera, so it's hazy from up high):

![overworld player](docs/status/overworld-player.png)
![overworld overview](docs/status/overworld-overview.png)

Renderer with Bards' own Flat Lit and Gradient Sky shaders, cascaded shadows:

![sandbox scene](docs/status/sandbox-scene.png)

Bards' Overworld heightmap (read from the binary `Overworld Terrain.asset`) through the Flat Terrain shader, untextured
and without Bards' atmosphere globals yet:

![sandbox terrain](docs/status/sandbox-terrain.png)

Golden hour against the user's Unity screenshots (Unity left; Kettle right at about the same hour). Meshes now carry
uv2/uv3, which Bards' foliage cards need (before, tree canopies and blooms were drawn about 4× too big):

![sunset match](docs/status/sunset-match.png)

Debug switches for chasing a wrong draw: `KETTLE_FIND_NEAR=x,y,z,r[,frame]` logs every renderer and instanced draw near a
point (with mesh UV and card data), `KETTLE_SKIP_MATERIAL=name` drops immediate draws by material name,
`KETTLE_NO_INSTANCING=1`, `KETTLE_NO_STATE_SKIP=1` (push and bind everything every draw), `KETTLE_POSE_VIEW_ONLY=1`
(the old `--camera` that moves only the view matrix).

Post chain (bloom, Neutral tonemap, vignette, Gaussian far depth of field from the depth buffer):

![sandbox post](docs/status/sandbox-post.png)

Our stand-ins for Unity's built-in shaders (URP Lit opaque/transparent/metal, Unlit, Particles, Sprites, UI, error magenta, procedural sky):

![built-in shaders](docs/status/builtin-shaders.png)

## Known gaps and next steps
`logs/latest.log` lists what the engine skipped as `not yet:` lines. After a menu → Play Offline run, these are:
- Nothing but serialized fields: the last runtime one, TMP glyph U+25CB, is now drawn from the dynamic fallback.
- **About 135 serialized fields of Unity's own components:** TMP, Camera, Light and URP camera/light data. These
  are features Bards leaves at their defaults (checked for the TMP ones: horizontal scale, right-to-left,
  gradients, sprite assets, sorting order). Keys that Bards' own data still holds for fields its scripts no longer
  have are logged as `load: … skipped`, as Unity skips them too.

Stubbed or approximate:
- **Unity Services:** Create Room / Join Room run over our own LAN room codes; the Steam relay comes later.
- **Rendering approximations:** listed under "Approximations" below.
- **Not checked:** world-space UI masks (no Bards screen uses one so far), music loops against the world beat.

Next, in order of value:
1. **A play session in the window.** Everything here was checked headless from scripted input; someone should play
   it with a mouse and look for what feels off (camera feel, input latency, audio mix).
2. **Terrain brushes** from `docs/TerrainEditor.md` in the editor.
3. **M10 on a headset.** Plug a Quest in over Link (or start SteamVR) and run `dotnet run -c Release --project hosts/Bards -- --xr --scene Assets/Overworld.unity` (instanced stereo is on; compare with `--xr-stereo per-eye`).

## Performance
`logs/latest.log` prints a `frames:` line every 300 frames. Overworld at 1600×900 on the RTX 4070 Laptop (headless):
about 14 ms a frame (20 ms when the laptop is hot: the same build measured both), ~590 draws, **~330 bytes allocated per frame in all** (~50 in rendering, from the URP feature
callbacks; ~160 in Bards' Atmosphere, CompassBar and PlayerController), no gen-0 collections in 300 frames.
`KETTLE_ALLOC_PROFILE=1` logs the allocations per script message and engine hook every 300 frames.
Renderer CPU (`KETTLE_RENDER_TIMING=1`, Release, Overworld, 600 frames): recording all passes went 27.6 → 12.6 ms when
uniform buffers were filled once per state and only per-draw values patched (binds skipped when unchanged), then
6.8 → 5.5 ms with opaques sorted by distance band then material and a one-entry pipeline pick cache. Stereo with the
mock runtime: 43.6 → 16 ms a frame after the first step; instanced stereo then halves the scene draws (3,340 → 1,781)
and cuts the scene-pass recording ~2.8× (see M10); best window 11.1 ms, the 90 Hz budget.

## Approximations to check against Unity reference shots
Nobody can run Unity during this work, so these are written from the documented behaviour, not matched pixel for pixel:
- **Post:** the grade follows URP's documented order: bloom, vignette, post exposure, white balance (CAT02, URP's
  temperature/tint mapping), contrast in LogC, colour filter, split toning (soft light in gamma 2.2), saturation ×
  the sat-vs-sat curve (Bards' vibrance), Neutral tonemap. Checked against two Unity sunset screenshots:
  [sunset-match.png](docs/status/sunset-match.png) (Unity left, Kettle right). Also: bloom (threshold knee, 6-level chain, scatter),
  Gaussian DoF (half-res 9-tap separable blur; URP's max radius 0.5–1.5 mapped to ~3–9 px at 1080p).
- **Lighting:** ambient trilight → an L2 spherical-harmonics probe (cosine-convolved) (no reflection probes); additional lights picked per camera
  (8 nearest), not per object; no additional-light shadows.
- **Shadows:** 4 cascades in a 2×2 atlas with bounding-sphere fitting and texel snapping; URP bias scaled by the
  soft-shadow kernel (2.5).
- **Fog:** Unity's `unity_FogParams` packing; Bards' own sky-matched fog comes from its shaders.
- **Terrain:** only the first 4 layers draw (no add pass yet); splat control maps rebuilt from the alphamaps on change.
- **Built-in meshes 10200/10205** are taken to be Sphere.fbx / Capsule.fbx (see QUESTIONS.md).
- **Camera stacks:** overlay cameras draw after their base camera's post-processing, without a depth buffer (fine for
  Bards' wheels, which use ZTest Always).
- **Renderer features:** passes before post-processing (god rays, injected at BeforeRenderingPostProcessing) run on
  the HDR colour after transparents; passes after it (the glass blur) on the final colour. Passes at earlier injection
  points also run after transparents.
- **SSAO:** our own depth-only AO (normals from depth, Alchemy-style estimator, half resolution, depth-aware blur),
  multiplied over the opaques like URP's "After Opaque" mode for both direct and indirect light; Bards' intensity 0.25,
  radius 0.5 m and falloff 100 m are used, but the darkness scale is ours.
- **Graphics.Blit** draws a quad with the material's pass into the target; blits keep a render texture's row 0 at v = 0
  (no flip between blits). Blit to the screen and GPU CopyTexture into a Texture2D are not done.

## Packages (all NuGet, permissive)
| Purpose | Package | Version | Licence |
|---|---|---|---|
| Window, input, audio device, GPU (D3D12; Vulkan/Metal later) | ppy.SDL3-CS | 2026.1217.0 | zlib (SDL) / MIT (binding) |
| HLSL → DXIL | Vortice.Dxc (+ Vortice.Dxc.Native) | 3.9.0 | MIT (DXC: NCSA/MIT) |
| Physics | JoltPhysicsSharp | 2.30.0 | MIT |
| Transport | LiteNetLib | 2.1.5 | MIT |
| Images | StbImageSharp / StbImageWriteSharp | 2.30.16 / 1.16.7 | Public domain |
| Bards' deps | MeltySynth 2.4.1, Newtonsoft.Json 13.0.3 | | MIT |

## Decisions
- **Graphics:** SDL3 GPU on D3D12 (DXIL). Its OpenXR integration (`SDL_PROP_GPU_DEVICE_CREATE_XR_*`)
  keeps the XR path (M10) open without a backend switch. Everything renders into an offscreen
  backbuffer that is blitted to the window (or saved to PNG when headless).
- **Bards compiles as `Assembly-CSharp`** (`hosts/Bards/Game`) straight from `C:\Projects\bards\Assets\Scripts`
  (Editor folders excluded) plus `com.kettle.inputicons`, C# 9, defines `UNITY_STANDALONE(_WIN)`,
  `DEVELOPMENT_BUILD`, `DISABLESTEAMWORKS` (Steam later).
- **No play mode:** `Application.isPlaying` is always true and `isEditor` false; `OnValidate` is not
  called at load (as in a Unity build) — the in-game inspector will call it on edits.
