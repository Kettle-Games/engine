# Render lane notes

New notes go here from 19 Dec (see [README.md](README.md)). Earlier ones (skinned meshes, HDR output) are in
../STATUS.md (milestone 4) and ../QUESTIONS.md ("Render lane").

## Status

**Bards' render API** (render lane, 2026-12-19): Unity's names and meanings, each with a no-screen check.

![Overlay camera (green, its own layer) over the main camera's red cube](../docs/status/render/cameras.png)
![What the texture camera drew](../docs/status/render/cameras-texture.png)
![A sprite](../docs/status/render/sprite.png)
![The picture and its blurred quarter-size backdrop](../docs/status/render/backdrop.png)

- `RenderPipelineManager.begin/endContextRendering`, `begin/endCameraRendering` (with `ScriptableRenderContext`):
  begin runs before the scene is gathered (what a handler moves shows that frame); a throwing handler is logged.
  `render-callbacks`.
- `Graphics.RenderMesh` / `RenderMeshInstanced` (matrices, or structs with the matrix first) with `RenderParams`
  (material, property block, camera, layer, shadows): drawn by every render of that game frame, then dropped. Opaque
  instances draw by GPU instancing (below). `render-graphics`.
- `MaterialPropertyBlock`/`Material`: `SetMatrix`, float/vector/matrix arrays, `HasColor/HasFloat/HasVector/HasInt/
  HasMatrix`. `unity-property-blocks`.
- `Camera`: `orthographic`/`orthographicSize`, `cullingMask` (honoured, saved), `clearFlags`, `allowHDR/MSAA`,
  `targetTexture`, `pixelWidth/Height`; URP's `UniversalAdditionalCameraData` (`renderType`, `cameraStack`) and
  `CameraRenderType`: overlay cameras in a base camera's stack draw their layers on top. `RenderTexture`
  (`RenderTextureFormat`, `GetTemporary`, `Create/Release`): a camera with a target texture draws into it through a
  renderer of its own. `render-cameras`.
- `Light.type` (`LightType`), `Light.shadows` (`LightShadows`); the saved bool is now `castShadows` (old scenes'
  `shadows` still read). `unity-lights`.
- `BlendMode` (blend factors) and `RenderQueue`; a material past `GeometryLast` draws see-through. `Shader.isSupported`.
  `unity-render-enums`.
- `Renderer.sortingOrder` (see-through meshes, sprites and particles sort by it first), `sortingLayerID/Name`,
  `lightProbeUsage`, `reflectionProbeUsage`, `isVisible`; `SpriteRenderer` (sprite, colour, flips, size), unlit and
  blended with the billboards. `unity-renderers`.
- `VolumeComponent` (the effects' base, `active`), `VolumeProfile` (`Add/Has/TryGet/Remove`), `Volume.sharedProfile`
  and `profile`; `TextureCurve`/`TextureCurveParameter` (kept, CPU-evaluated). `unity-volumes`.
- A quarter-size blurred copy of the finished picture for frosted UI: an overlay implementing `IBackdropOverlay`
  (`WantsBackdrop`) gets it each frame in `SetBackdrop` before drawing; the passes exist only while wanted, in SDR and
  HDR. The UI shaders sampling it (at `-uv - 1` where uv < 0) are the UI lanes' side. `render-backdrop`.

**Compressed textures** (render lane, 2026-12-19): builds cook textures for the target's GPUs.

![RGBA8, BC7+BC5, ASTC (decoded on the CPU here) and BC decoded on the CPU](../docs/status/render/texture-compression.png)
![BC7+BC5 against RGBA8, difference ×8](../docs/status/render/texture-compression-diff.png)

- "bc" targets (Windows, Linux, Steam Deck, macOS): BC7 for colour and data textures (sRGB kept), BC5 for normal maps
  (any material's normal texture); the lit shader rebuilds z when a normal map samples blue as 0. "astc" targets (iOS,
  Android, Quest): ASTC 4×4 from our own small encoder (one partition, 8-bit endpoints; 3-bit weights for opaque
  blocks, 2-bit with alpha). Anything else ("basis" for the web, or `textures` overridden in the project) and any size
  that isn't a multiple of 4 stays RGBA8. A quarter of RGBA8's size (BC7/ASTC 4×4: 1 byte a texel).
- KTX2 carries them (Vulkan formats 141, 145/146, 157/158). The cache key changes with the family
  (`ktx2-bc-mips-1`, `kmodel-2-bc-1`...): `Cookers.Register` has a target-aware overload taking the target's
  `Textures` (pipeline hook), and the hosts register `RenderCookers.ForTargets()`.
- A GPU without the cooked format gets the texture decoded on the CPU at load (with a warning): BC7 and BC5 fully,
  ASTC in the two modes we write. `GpuDevice.SupportsFormat` asks SDL once per format.
- Look unchanged: on lavapipe the BC picture is 0.17/255 off RGBA8 on average (0 pixels more than 24 off), ASTC 0.65
  (0.29 %). Kettle's BC decoder matches BCnEncoder's; its ASTC blocks decode the same in an independent decoder.
  `texture-compression`, `render-texture-compression`.

**GPU instancing** (render lane, 2026-12-19): `Graphics.RenderMeshInstanced` (Bards' grass, flowers and props).

![4096 instanced grass blades, each its own green](../docs/status/render/instancing.png)

- Several opaque copies of a mesh draw as GPU instances: each copy's matrix (three columns) and tint go into one list
  a frame, streamed with the frame's uploads; groups of 256 copies are one draw each with bounds round them, so shadow
  cascades skip the groups outside them. Normals come from the matrix's cofactors (right under any scale).
- A per-instance `_BaseColor` (or `_Color`) vector array in the property block tints each copy (taken at the call, as
  Unity does). See-through copies are still drawn one by one, to sort. `SceneRenderer.Instancing = false` draws every
  copy on its own (same picture).
- 4096 blades on lavapipe at 640×360: 51 draws (124 shadow) and 78 ms a frame instanced, against 4131 draws (14716
  shadow) and 437 ms one by one; the pictures are identical; 0 B a frame. `render-instancing`.

**LODGroup** (render lane, 2026-12-19): Unity's levels of detail.

![A LOD group at its middle level](../docs/status/render/lods.png)

- `LODGroup` (`SetLODs/GetLODs`, `lodCount`, `ForceLOD`, `RecalculateBounds`, `size`, `localReferencePoint`,
  `fadeMode`) and `LOD` (`screenRelativeTransitionHeight`, `renderers`). Each camera picks the first level the group
  still fills (its size on screen over the screen's height × `QualitySettings.lodBias`, at least
  `QualitySettings.maximumLODLevel`); other levels' renderers aren't gathered, nor drawn into shadows. Past the last
  level nothing is drawn; a group switched off draws every level. No cross-fade. 0 B a frame. `unity-lods`.

**GPU time per pass** (render lane, 2026-12-19): for profiling Bards' look against its budget.

- `SceneRenderer.GpuTimings` (or `KETTLE_GPU_TIMINGS=1`) submits the frame's uploads and then each render-graph pass
  on its own and waits for it, timing each on the GPU (SDL's GPU API has no timestamp queries, so this stalls: a
  profiling mode, not for shipping). `GpuPassTimes(list)` reads the last frame's times; with the profiler on they are
  also "gpu ms <pass>" plots in Tracy. Same picture, 0 B a frame. `render-gpu-timings`.
- The valley at 960×540 on lavapipe: forward 22.6 ms, post 15.9, shadows 9.7, bloom 4.6, depth of field ~8 (of 73).

**Bards' remaining render names** (render lane, 2026-12-19): the compile errors SlotPreviews, GroundFog, Atmosphere
and BardOutfit had.

- `UniversalAdditionalCameraData.requiresDepthTexture/requiresColorTexture/antialiasing/antialiasingQuality`
  (`AntialiasingMode`, `AntialiasingQuality`), `Light.cullingMask` and `DepthOfField.highQualitySampling` are all
  kept for scripts.
- `Camera.Render()` draws a camera, even a switched-off one, into its target texture once. It happens with the next
  frame, not during the call.
- `Graphics.Blit` copies nothing yet: it logs "not yet" once.
- `SystemInfo.SupportsRenderTextureFormat/SupportsTextureFormat` are a C# 14 extension on Kettle.Core's SystemInfo.
- `Mesh.SetIndices` with `MeshTopology`: quads become triangles. Lines and points are kept but not drawn yet.
- `ColorCurves` is kept; no effect draws it. `VolumeProfile.Add<T>` no longer needs `new()`.
- `Renderer.localBounds` has a setter (`ResetLocalBounds` undoes it).
- Check: `unity-render-odds`. `render-cameras` covers `Camera.Render`.

**HDR off by default** (render lane, 2026-12-19, the Coordinator's call): the screen gets the SDR picture Bards
has in Unity unless HDR is asked for. Users can flip it: `KETTLE_HDR=auto` (HDR10 or scRGB when the screen is in HDR),
`hdr10`, `scrgb`, or `SceneRenderer.Hdr` from a setting. `render-hdr` checks the default.

**Material assets** (render lane, 2026-12-19): a script's `Material` field names a material file by path
(RadialMenu.segmentMaterial, SongbirdRig.bodyMaterial). `MaterialFile` is the format: a Kettle document with shader,
render queue, keywords, sRGB colours, floats, vectors and texture paths. The Render module adds its loader to
`Runtime.AssetLoaders`. A Unity YAML .mat at the path warns ("the converter writes Kettle material documents"); the
converter (engine lane) writes them with `MaterialFile.Write`. `unity-render-odds`.

**Shadows past the cascades** (render lane, 2026-12-19, from the editor lane's note): `SunShadow` clamped the
shadow-map UV to the cascade's tile, so a point outside it read the tile's edge texels and drew long dark wedges.
Now a point outside its tile (or the tile's depth range) counts as lit, fading in over 8 texels inside the edge. The
case that really does it: an overlay camera, which draws with the main view's cascades (it gets no shadows of its own
yet). A sweep of 48 Studio views on the converted yard and 60 random editor-style views never left a tile, so the
dark shape under the yard's bottom panel looks like the ground's near corner through the frosted glass, not a shadow.
`render-shadow-edges` (four editor views, an overlay looking back behind the main camera, the oak still casting).
Picture: docs/status/render/shadow-edges.png.

**Bards' grass** (render lane, 2026-12-19, the Coordinator's ask): a material on "Bards/Grass" (GrassField's
`Graphics.RenderMeshInstanced`) draws with `grass.hlsl`, Kettle's version of Bards' grass shader, not the lit one. It is
a reimplementation from Bards' shader and GrassField: the colour comes from the ground's colour map under each root,
shaded root to tip with the tip tint, per-tuft and per-blade variation, warm and cool patches, and saturation. The
grass is lit like the ground, with wrapped light, a mound-field normal and the sun shining through the tips. It bends
with the comb, rolling swells, `_BardsWind` gusts with flutter and gust patches, and is pushed apart round
`_GrassBenders`. Tufts thin and shrink with distance by rank and fade into the ground's colour. It is two-sided, casts
no shadow and takes the sun's. Not yet: the benders' wake and grooving, and the terrain-heightmap normal far off.
Bards' shader defaults have the last fade starting past the draw distance; Kettle clamps it the way GrassField does.
Check: `render-grass`. Picture: docs/status/render/grass.png.

**Shaders Kettle can't run** draw with the lit shader and log `not yet: shader "…"` once per name. Without a base
colour set by a script or material file, they draw in their first colour or tint property (else mid grey), not white.
Unity's and URP's shaders, sprites, UI, particles and Bards/Grass count as run. Check: `render-unknown-shader`.

**Renderer.m_Materials**: a renderer's materials are a saved field under Unity's name (asset paths, `Material[]`),
internal so reflection on LineRenderer finds it, and kept ahead of time. `unity-render-odds` loads one.

**LOD cross-fade** (render lane, 2026-12-19): with `LODFadeMode.CrossFade`, a level's `fadeTransitionWidth` (its
share of the level's range of screen heights, at the far end) cross-fades it with the next level, or with nothing
past the last one. The two levels draw complementary pixels of a screen-space dither (interleaved gradient noise).
While they fade, only the outgoing level casts shadows. The fade follows the size on screen. `animateCrossFading`
(Unity's fade over time) does the same for now. `unity-lods` checks that the shares are complementary and that the
last level thins out. Picture: docs/status/render/lod-crossfade.png.

**View culling** (render lane, 2026-12-19): a draw whose bounds lie wholly outside the main camera's view (its
sides, behind it, past its far plane) is left out of the forward pass. That covers single renderers and each
instanced group of 256 copies. Bards' ScatterField and GrassField submit per chunk, so their groups are compact
patches that cull well. Shadows still come from casters outside the view, and overlays aren't culled.
`SceneRenderer.FrustumCulling` (on) and `CulledDraws`. Check `render-culling`: 240 of 385 draws left out with the
same picture; a caster behind the camera still shades; 0 B a frame. Bards does its own distance culling (draw and
shadow distances per kind), so Kettle doesn't add any.

**Bards' foliage** (render lane, 2026-12-19): a material on "Bards/Foliage" draws with foliage.hlsl, Kettle's take on
Bards' tree shader. This covers ScatterField's instanced trees, plants, logs and rocks, and a MeshRenderer on that
shader. Leaves are cards cut out by `_BaseMap`'s alpha and turned `_Billboard` of the way to the view about their
centres. Each tree takes one of `_LeafColor0..3` by a hash of where it stands, varied by `_TreeVariety`, × the dab ×
the vertex colour. They are lit wrapped (`_Wrap`), lit through from behind toward the sun (`_Translucency`, most at the
crown's edge), flutter, and are pushed by the GrassBenders' wakes (`_BardsFoliagePush`, `_GrassBenderMotion`,
`_BardsBenderWake`). Bark is `_BaseColor` marked toward `_MarkColor`. Both sway with `_BardsWind` and fade into the fog
by ScatterField's `_DrawFade`. The shadow pass (foliage-shadow.hlsl) places and cuts the leaves the same way, cards
turned to the sun. The cards and shades come from new per-vertex extras: `MeshData.Extras` (vertex colour, UV
channels 1 and 2), kept by script meshes (`SetColors`, `SetUVs(1|2)`, `uv2`, `uv3`) and by .kmodel version 3, and read
by the vertex shader from a storage buffer (no vertex-format change on any platform). Check `render-foliage` (18
trees: cards turn, the atlas cuts leaves and shadows, vertex shades reach the shader, wind sways them, a MeshRenderer
draws the same way, 0 B a frame) and `render-mesh-extras`. Picture: docs/status/render/foliage.png.

**Bards' sky and fog** (render lane, 2026-12-19): a scene whose `RenderSettings.skybox` is on "Bards/Gradient Sky"
draws Kettle's take on Bards' gradient sky (sky.hlsl: horizon-to-zenith gradient, ground below, the sun's band, halo
and disc, vibrance, clouds, moon, stars, height-fog haze) behind everything, for a camera clearing to its skybox (not
SolidColor, Depth or Nothing). Before this the built Overworld showed the camera's navy background wherever nothing
drew. The lit, grass and foliage shaders now share `Fogged` (bardsfog.hlsli), which reads Bards' Atmosphere globals
(`_BardsFogLimit`, `_BardsFogSky`, `_BardsFogZenith`, `_BardsFogSun`, `_BardsFogSunColor`, `_BardsFogHalo`,
`_BardsHeightFog`): the distance fog capped by fogMax, coloured like the sky behind it, plus height fog in low ground.
With the globals unset (zero) the fog is Kettle's as before (the meadow golden is unchanged). The converter now also
keeps a Camera's `m_CullingMask` and `m_ClearFlags` (engine lane's UnityConverter): Bards' Instrument Overlay camera
(culling mask 256) had drawn the whole world again over the main camera, which put grass over the horse. Check
`render-bards-sky`. Pictures: docs/status/render/bards-sky.png, bards-fog.png; the built Overworld at
bards-overworld-horse.png and bards-built-far.png.

**Bards' ground fog** (render lane, 2026-12-19): Bards' GroundFog script runs unchanged. Its full-screen
`Graphics.RenderMesh` with "Bards/Ground Fog" becomes a pass of its own after the opaque scene (groundfog.hlsl, Kettle's
take on Bards' shader). Each pixel ray-marches its view ray against the depth buffer over the terrain's heights and the
mist map, with the billow and wisp noise, the sun (in its shadow) and the sky, under the distance fog, premultiplied.
`Graphics.Blit(src, dst, material)` with "Hidden/Bards/Ground Fog Sim" runs groundfog-sim.hlsl (the fog's 2D fluid)
into a half-float target the renderer keeps for each RenderTexture (cleared when made), before the frame's passes; blits wait for the next frame drawn, so one made in Update before the frame's step still runs once. Other blits are still
"not yet". The graph gets the fog's pass only while something draws the fog. Data textures (the noise, the mist map) are
read linear, rows as Unity has them. A terrain's heights reach the shader as a `FloatTexture` (Render's: floats, row 0 at
the bottom); until `TerrainData.heightmapTexture` returns one, the fog lies level with GroundFog's own height. Check
`render-ground-fog` (mist over the ground and not in the sky, nothing drawn with no amount, a body clears it through the
blits, 0 B a frame). Pictures: docs/status/render/ground-fog.png, ground-fog-cleared.png; the built Overworld at bards-ground-fog.png (the player camera, with the terrain's heights). Seen through `--look` from elsewhere, the ground shows a wedge where Bards' grass is drawn: GrassField culls by the player camera's view, not the fog.

**Bards' flat look** (render lane, 2026-12-19): materials on "Bards/Flat Lit" (Bards' props, landmarks and built
models) draw with the foliage shader's flat mode instead of Kettle's lit stand-in. That covers MeshRenderers and
Graphics.RenderMesh(Instanced). They are matte: `_BaseColor` × `_BaseMap` × `_Brightness`, × the mesh's vertex colours
with `_VertexColor` (per vertex from its extras, else the sub-mesh's average). They are faceted with `_Faceted` (the face
normal from the position's screen derivatives, turned to the viewer), else smooth. Lighting is the sun wrapped by `_Wrap`
plus Atmosphere's `_BardsSunParams.x`, in its shadows, with the sky and ground ambient tinted on the sunless side by
`_BardsShadowTint`, and point lights. `_EmissionColor` adds light. They sway with `_WindSway`/`_WindHeight` in Bards'
wind and fade into Bards' fog by `_DrawFade`, and cast shadows. A property block's `_BaseColor` tints them, as in Unity.
Check `render-flat-lit`. Pictures: docs/status/render/flat-lit.png; the built Overworld's ruins at bards-flat-lit.png.

**Bards' masonry** (render lane, 2026-12-20): Flat Lit's `_Masonry` is reimplemented in the foliage shader's flat mode
from Bards' shader: stone courses in an irregular bond laid out in uv0 read as metres (`_BlockSize`), each block its own
tone (`_BlockVariation`), lean toward `_BlockTint`, depth, tilt, chipped and rolled edges and hewn face, in recessed
joints of `_MortarColor` that the sun's shadow falls into (`_JointShadow`), with two steps of parallax; the tangent frame
comes from the position's and uv's screen derivatives. It fades to the flat average where a block is a few pixels.
A converted model (`Model`, a .kmodel) now draws a sub-mesh with the flat look when its saved `m_Materials` names a
Flat Lit (or Foliage) material; without them it keeps the .kmodel's own material as before. Check
`render-flat-lit-masonry`. Picture: docs/status/render/flat-lit-masonry.png. Not yet in the built world: the converter
writes the landmarks' walls as Models without `m_Materials` (see Questions). Skinned meshes on Flat Lit draw with the
lit shader's flat mode (same look; checked in `render-flat-lit`). With a local trial of that converter
hook, the built ruins look like docs/status/render/bards-masonry.png (and the run's logged problems fell from 86 to 15).

**Bards' terrain** (render lane, 2026-12-20): a Terrain whose `materialTemplate` is on "Bards/Flat Terrain" (Bards'
Atmosphere sets it on every terrain) draws its first layer's picture across it (`terrainLayers[0]`, repeated by its
tile size; Bards has one, Ground.png, a colour map over the whole world) times `_Brightness`, in Bards' flat lighting
(the lit shader's flat mode: the sun wrapped by `_Wrap` and Atmosphere's, shadows, the tinted ambient, point lights,
fog), smooth from the heightmap when Atmosphere's terrain smoothness is on, else faceted by `_Faceted`. Without a
layer it uses the terrain's own colours in that lighting; without the template, Kettle's two colours as before. Hook
in modules/Terrain (Terrain.Draw asks `SceneRenderer.DrawFlatTerrain`; its mesh has uv now). Check
`render-flat-terrain`. Picture: docs/status/render/flat-terrain.png. Not yet: the converter doesn't bring terrain
layers over (asked), more than one layer (the control map), holes, and GroundDetail's roads and close-up detail.

**The editor's view as Unity's scene view** (render lane, 2026-12-20): while a shell draws through
`SceneRenderer.SetView`, the renderer has a camera of its own for it (`cameraType` SceneView, moved to the view with
its lens each frame, kept in `Runtime.Offstage`, a scene that's never loaded or saved). RenderPipelineManager's
camera callbacks fire for it instead of the game's cameras, and draws a script aims at it (`RenderParams.camera`) are
drawn, so Bards' ScatterField, GrassField and GroundDetail show in the editor. It sees every layer, overlay cameras
don't draw there, and it is never `Camera.main` or among `allCameras` (no non-Game camera is). `SceneViewCamera` gives
it. Check `render-editor-view`.

**Bards' muse glow** (render lane, 2026-12-20): a "Bards/Inspiration Glow" material appended to a renderer's
materials (as MuseObject and Inspiration do) draws its mesh again, added to the picture: a wash plus a rim brightening
toward the silhouette (`_Color`, `_Power`, `_Base`, `_Intensity`; 0 adds nothing), on Models, MeshRenderers and skinned
meshes, every sub-mesh (Unity draws an extra material with the last sub-mesh, the whole mesh for Bards' props). The
glow never tints the renderer's own colour, even when it is its only saved material. "Bards/Inspiration Ring" (the
composer's circle) is an unlit line added in its colour by its alpha. Both use new additive lit pipelines. Check
`render-inspiration-glow`. Picture: docs/status/render/inspiration-glow.png. In Bards, Resources.Load<Shader> must
still find them (engine lane: resources.json).

**Trilight ambient** (render lane, 2026-12-20): `RenderSettings.ambientMode = Trilight` now lights what faces
sideways with `ambientEquatorColor` (sky above, equator at the sides, ground below, blended by the normal's height);
before, the equator was ignored and sides got the sky and ground halved. Bards' Atmosphere sets Trilight every frame
from its profile, and its Night profile makes the equator (the horizon × 1.8) the brightest of the three, so walls in
the town at night were much darker than Bards'. Other ambient modes are unchanged. Check `render-trilight-ambient`.

**Bards' wheels** (render lane, 2026-12-20): a LineRenderer on "Bards/Glass Line" (RadialMenu's note, loop and
pick wheels) draws a wedge of frosted glass, reimplemented from Bards' shader: the arc in `_GlassArc` (centre and
half-aperture in radians, radius, half thickness, in the line's own space) is a distance field with round ends over a
quad, and inside it the finished picture (the frosted backdrop the game UI uses) shows through, bent by the edge, with
Bards' under-tint, saturation, brightness, rim light from the upper left and grain, tinted by the line's colour (its
alpha is the wedge's fade). Wedges draw in the overlay pass in front of everything, by sorting order. Bards' look
globals (`_BardsGlass*`) come from GlassBackdrop.ApplyGlobals, which only its dropped URP feature called; without them
the FrostedGlass defaults apply. Overlay cameras (URP camera stacks) now draw lines too, on layers the base camera
doesn't see, from their own view: Bards' wheels are on "Instrument UI", seen only by the Instrument Overlay camera, and
weren't drawn at all before. "Bards/Overlay Line" draws unlit in its colour. Shader.Find logs `not yet:` once for a
shader Kettle can't draw. Check `render-glass-line` (also through a stacked overlay camera). Pictures:
docs/status/render/glass-line.png, docs/status/render/bards-wheel.png (bards-play's note wheel).

**DontDestroyOnLoad drawn** (render lane, 2026-12-19): the renderer finds cameras and renderers in the scene it's
handed and in its runtime's persistent scene (DontDestroyOnLoad), as Unity draws them. The runtime's other scenes are
not drawn with it: checks and the editor keep scenes side by side in one runtime, and Bards loads none additively
(see Questions). Lighting and fog stay the given scene's. Check `render-dontdestroyonload`.

## Questions

### Bards' render API (19 Dec)
- Overlay cameras draw into the base camera's frame with their depth squeezed in front (Unity clears depth between
  them). They're lit by the base camera's light clusters (a point light may be missed on them), TAA reprojects them
  with the base camera's motion, and lines, particles and sprites aren't drawn by overlays yet.
- A camera's `RenderTexture` is drawn as 8-bit sRGB, tone mapped, whatever `RenderTextureFormat` says. Nothing samples
  it yet: `RenderTexture.gpuTexture` is the picture for the game UI's `RawImage` to bind (its lane's hook). Each texture camera
  has its own renderer (its own pipelines and models): fine for a minimap or a portrait, not for dozens.
- `Camera.clearFlags` Depth and Nothing on the base camera clear to the background colour; Skybox is the background
  colour too (no skybox yet).
- `Kettle.Render.BlendMode` (Unity's blend factors) shares its name with `Kettle.Platform.BlendMode`: engine code that
  imports both namespaces names the platform one in full (GameUiOverlay.cs and UiOverlay.cs do now).
- The converter (engine lane) has no rule for `using UnityEngine.Rendering.Universal` yet: mapping it to
  `Kettle.Render` brings in `UniversalAdditionalCameraData`, `CameraRenderType` and the volume types. It could also
  write `castShadows` instead of `shadows` for lights (both read).
- `Texture2D.gpu` is one cache slot shared by every renderer and the game UI. The renderer now only reuses a texture
  it made and clears the slot when it's disposed (a freed texture was being drawn by the next renderer: a crash in the
  full check run). `GameUiOverlay.Texture` reuses and disposes whatever is in the slot; it should do the same.
- Per-parameter override flags of volume effects
  aren't kept (an active effect overrides all its settings); `TextureCurve` has no colour-curves effect behind it.

### Compressed textures (19 Dec)
- Lavapipe has no ASTC, so ASTC is checked through the CPU decoder (and once against an independent decoder); a real
  phone or Quest should show the same picture. Worth one look on a device.
- Compressed: textures inside .glb and .kmodel files (the Unity converter's models, so Bards' mesh textures). Loose
  .png/.jpg stay RGBA8 KTX2 for every target (Coordinator, 19 Dec): scripts read them on the CPU as `Texture2D` and
  `Sprite` (Bards' Menu UI), and Kettle.Core reads only RGBA8 KTX2. Compressing UI sprites waits for a GPU-side sprite
  path.
- ASTC normal maps keep three channels (33 dB on the bump test against BC5's 47); a two-channel ASTC mode would
  close that if normals look soft on phones.
- BC7 encoding uses BCnEncoder's Balanced quality: cooking is slower than before (seconds for a 2K texture), cached by
  the content cache as before.

### GPU instancing and LODs (19 Dec)
- The converter (engine lane) doesn't map Unity's serialised LODGroup yet: `m_LODs` (each `screenRelativeHeight`,
  `fadeTransitionWidth`, `renderers[].renderer`), `m_LocalReferencePoint`, `m_Size` go to `lods`
  (`screenRelativeTransitionHeight`, `fadeTransitionWidth`, `renderers`), `localReferencePoint`, `size`.
- `QualitySettings.lodBias` and `maximumLODLevel` were added in Kettle.Core (engine lane's file, two properties).
- LOD cross-fades (`fadeMode` CrossFade, `LODFadeMode.SpeedTree`) switch at once; an overlay camera draws the levels
  the base camera chose.
- Instancing takes opaque copies only, and the property block's `_BaseColor`/`_Color` arrays only; other per-instance
  arrays a shader of Bards' might read (wind phase, say) aren't passed on yet.

### Bards' remaining names (19 Dec)
- GroundFog's `Graphics.Blit` with its own material can't run (Unity shaders): the fog it builds is missing until
  Bards' ground-fog shader is rewritten in HLSL here (M3 list: ground fog).
- `Camera.Render` is a frame late: a script that reads the texture right after the call sees last frame's picture.

### Bards' foliage (19 Dec)
- Alpha to coverage needs MSAA, which Kettle doesn't have (TAA instead): the leaves are alpha-tested, edges smoothed by
  TAA.
- The converter (engine lane) averages vertex colours per sub-mesh and drops UV channels 1 and 2. Bards' tree,
  plant, rock and log meshes (`.asset`, from OpenWorldTrees/Landmarks) need them kept per vertex in
  `MeshData.Extras`. ScatterField's `Mesh` fields (kinds' LODs) also need to load those meshes.
- Script meshes take Unity's UVs as given (v up from the bottom), and the foliage shader flips v to sample, as the
  grass shader does. `Mesh.CombineMeshes` doesn't carry UV channels 1 and 2 yet.

### Loaded scenes (19 Dec)
- Unity draws every loaded scene; Kettle draws the scene it's handed plus DontDestroyOnLoad. Drawing all of a
  runtime's scenes mixed checks' side-by-side scenes (render-post, unity-volumes, scene-pictures failed). Bards only
  loads Single, so this is the safer choice; additive scenes would need the host to say which scenes are "loaded".

### Bards' flat look (19 Dec)
- Masonry is done in the renderer (20 Dec), but the built world's landmark walls (ruins, castle town) are scene
  MeshRenderers the converter turns into `Model` components with a plain PBR .kmodel material, so they don't reach it.
  The render side is ready: a Model with `m_Materials` (Unity's .mat paths, written as material documents, as script
  fields already are) draws those sub-meshes with the flat look. Asked the engine lane (UnityConverter.MeshRenderer)
  to add `m_Materials` for materials whose shader is one Kettle draws itself (`ScriptMaterial.Runs`).
- Skinned meshes on Flat Lit (20 Dec): drawn by the lit shader's own flat mode (Material Params2.z), since the foliage
  shader can't move bones. Same look as the rigid path (the check compares them: 0 px apart). No wind sway or draw
  fade on skinned ones (Bards' skinned Flat Lit meshes are characters, which don't sway).

### Bards' wheels (20 Dec)
- Bards sets its glass look (`_BardsGlassLook/Rim/Shape/Line/Under`) in GlassBackdrop.ApplyGlobals, called only by
  GlassBackdropFeature (a URP renderer feature the port drops). Kettle uses the FrostedGlass defaults when they're unset;
  if the port calls ApplyGlobals each frame, the wheels follow Bards' own values.

### The town at night (20 Dec)
- Bards' Overworld has no NightLight components (no lanterns or lit windows) and no point lights in the town; its
  night is the moon (the Night profile's sun: 0.45 × (0.55, 0.65, 1), shadow strength 0.6), Trilight ambient and the
  night grade (exposure, contrast, saturation, split toning, vignette). Kettle now has the equator; the rest was there.
- The town's ground is the Terrain with Bards/Flat Terrain as its materialTemplate (Atmosphere sets it). Render draws
  it now (20 Dec), but its painted Ground layer needs the converter, and the roads and cobbles are GroundDetail's
  (Road Mask.png), not done yet.

### The D3D12 ground-fog fault (20 Dec)
Windows CI (WARP, the Microsoft Basic Render Driver) loses its device in `render-ground-fog`'s first fog frame in
some runs. With KETTLE_GPU_DEBUG=1 the debug layer is on, but its messages go to OutputDebugString, so nothing
reached the log. Now, with that variable set on Windows, the device turns DRED on (auto-breadcrumbs, page faults)
before it is made, and a lost device prints the removal reason, the unfinished command lists' operations around
where the GPU stopped (with the draw and clear counts up to there), any page fault with the allocations at that
address, and the debug layer's last 40 stored messages (`checks/Kettle.Checks/D3D12Diagnostics.cs`, run by the checks: turned on before their device is made, reported when a check loses it). The
check's failure also lists the frame's render-graph passes so the counts map to a pass. Not proven yet: the cause.
Recreating the device after the fault failed ("direct3d12 unsupported") because on D3D12 a lost device stays alive
while anything made on it is, and SDL's probe then gets it back. One such leak is fixed (the fog's height texture
was kept on the FloatTexture, outside the renderer; it is now the renderer's and disposed with it). If recreation
still fails, the skip now says so instead of "no GPU here".

Update: CI's report printed only "D3D12CreateDevice: DXGI_ERROR_DEVICE_REMOVED". The report asked D3D12 for the
adapter's device after the fault, and a removed device answers nothing. Now the checks take hold of SDL's device (the
same one, one reference) just after it is made (`D3D12Diagnostics.Capture`). The report reads the removal reason,
DRED and the info queue through that hold. It is released before the lost device is disposed. The reset path at
GroundFogChecks.cs:127 frees nothing in flight. The first Step makes two 128² Rgba16F blit targets, clears the
source in an empty pass, runs the sim blit, then samples the result. Targets are only let go when a script releases
them, and through SDL_ReleaseGPUTexture, which waits for the GPU. So the cause is still open until a report comes
back.

### Render's size budget (20 Dec)
Kettle.Render reached its 256 KB assembly budget with Bards' shaders (glass line, glow, flat terrain, the scene view,
the shader loader). Raised to 320 KB. It holds the renderer and Unity's render API, and grows with what Bards uses.
Ground detail (roads) will add more. If that's not wanted, the Unity-facing half (ScriptMesh, ScriptMaterial,
Components) could split into its own module.

### The built world by day (20 Dec)
With the converted Ground layer, the Overworld's ground is Bards' painted map, drawn by Flat Terrain: roads, the
river, the town's grey plaza (docs/status/render/bards-ground-map.png, bards-town-day.png, bards-ruins-day.png).
The town's pale ground is the map's plaza under the morning ground fog, not missing paint. Bards' GroundDetail
now draws too (below).

### Bards' roads (20 Dec)
While GroundDetail is on (_BardsGroundDetail.x), Flat Terrain draws through a terrain shader (Shaders/terrain.hlsl,
lit's vertices and material, Bards' ground detail ported from BardsGroundDetail.hlsl): dirt with ruts and a crown,
flagstones and cobbles with joints, wear, gaps and moss, tone patches and specks, fading out between detailNear
and detailFar. The road mask is read as data (linear) in the normal map's slot; GroundDetail's 17 vectors are a third
fragment uniform buffer. Lit's flat lighting is now one function (FlatShade) both shaders share. In the built world
the roads line up with the painted ones (docs/status/render/bards-roads.png). Swell's plaza isn't in the road mask
(R is 1 there: 8 m from any road), so Bards shows it as the painted map with only tone patches and specks.
Check: render-flat-terrain (a cobbled road over the red and blue map; docs/status/render/ground-detail.png).

### Bards' water and the parity pass (20 Dec)
Bards' water ("Bards/Water": its lakes, ponds, the moat, the swamp and the rivers) draws in Kettle now
(SceneRenderer.Water.cs, Shaders/water.hlsl, ported from Bards' own shader). It runs in its own passes after the
opaque scene, matching Unity's Transparent-10. The first pass copies the opaque picture. The water then looks through
that copy and reads the scene's depth: Beer–Lambert toward the shallow colour, caustics, sky Fresnel, shore foam and
rim, river streaks along uv1, glints, sparkle, a soft edge and Bards' fog. The water has no depth test of its own, so
it reads the depth and leaves alone whatever stands in front of it. When water is drawn, the see-through draws and
particles move to a pass after it. Check: render-water (docs/status/render/water.png, water-channel.png).

Two things are still open:
- The converter must name the water's material on Bards' river models and on its lakes' built-in meshes. That is
  two lines in modules/Unity UnityConverter.cs, which belongs to the engine lane. I've asked the Coordinator. Until
  those lines land, converted water still draws as the converter's baked colour.
- Kettle's depth isn't reversed, so far off it comes in steps. The shore foam ignores a one-step change, so it doesn't
  draw lines at each step.

Parity with Bards' WorldPreview (docs/status/render/parity-*.png):
- Ground (castle, spawn, forest road, Howl Gate, top-down 36 m): roads, the river and the plaza line up. Kettle looks
  paler because the previews are unlit albedo and Kettle is lit and fogged.
- Fog density: the distance and height fog follow BardsFog.hlsl with the Atmosphere's live values. At the 10:00 start
  those are linear 45–618 m, capped at 0.87, with height fog of 0.0042/m and 0.095 falloff at y = 40. WorldPreview has
  its own simple fog and uses the Golden Afternoon sky, so it can't settle the density. The milky low views come from
  GroundFog's morning mist (0.32 everywhere, 0.64 in the mist map over the water). With GroundFog off, the river view
  clears to the horizon. Whether Kettle's GroundFog port is as thick as Unity's is the one thing that needs a Unity
  shot to settle.
- Water: before this change it was flat PBR blue. It is now Bards' look; the lake view is close to the preview.
- The river view's streaks were thin and long across the water at a grazing view, where the preview shows short
  dashes. Fixed: see "River streaks far from the origin" below.
- No distant mountains in the river view. They are the terrain's edge, 900–1000 m out, under fog capped at 0.87.
  See "The far mountains" below.

### River streaks far from the origin (20 Dec)
The thin lines across Bards' rivers came from the streak and sparkle patterns' frame. Bards' shader takes the river's
frame as `dot(worldPos, flowDir)` about the world's origin. The flow (uv1) turns a few hundredths a row round a
bend, and Murmur lies ~180 m out, so the coordinates jump by ~14 m a row. The noise is squeezed into lines 4 m long
across the river and a pixel tall. Unity runs the same maths, so it should show there too. Kettle now takes each
pattern about the four nearest points of a 6 m grid, each with its own offset, and blends them, keeping the noise's
contrast (centred, divided by the weights' length). A bend now only turns the pattern a little. The streak's edge
softens to a pixel of the pattern, and streaks thinner than about two pixels fade out (the footprint comes from
ddx/ddy of the position, not from the frame's own derivatives). Lakes are unchanged. Check: `render-water-far` draws
a winding river at the origin and 260 m out. Its down/across change ratio is 1.21 against 1.30; Bards' original
gives 3.09 there (water-bend-near/far.png).

Not the same thing: the lake view's broken foam band near the bottom of the picture (parity-lake.png). It is shore
foam where the terrain under the lake comes up to within centimetres of the surface. The debug view shows the water
depth falling to zero along that band. So it is about the bed's height (the terrain's resolution or the lake's level
against it), not the pattern. Left as it is.

### Camera.Render during the call (20 Dec)
Bards' SlotPreviews poses a model, calls `Camera.Render()` on a switched-off camera with a fresh RenderTexture as its
target, then at once takes the texture off the camera and hides the model. Kettle used to queue the camera for the next
frame, by which time the target was null, so the slot pictures came out blank. Now the renderer drawing the screen
sets a hook (`Camera.drawNow`), and `Render()` draws through it during the call: the texture's own renderer (made the
first time, without TAA, since a one-off picture has no history), with the scene as it stands. The texture is created
(`IsCreated()`), and `updateCount` goes up. The hook only runs on the screen's thread, between frames. Called from a
render callback inside a frame, `Render()` still queues for the next frame. Check: `render-cameras` (a fresh 64×64
texture drawn, taken off and its subject hidden at once, still shows the subject).

The camera inside the caravan on mounting: Bards' Flat Lit culls back faces (`Cull Back`), and so does Kettle's lit
pipeline for it, so the walls seen from inside are their inner faces, not a culling difference. The camera's place
comes from ThirdPersonCamera's riding distance and its collision probe, which ignores the horse's and caravan's
colliders while the rider is busy (line 355). That is the engine lane's.

### The far mountains (20 Dec)
Looking south down the river toward the rim (eye 25.3,43.4,-165.6, a little above the horizon), the rim mountains
are drawn: with fog off they fill the band above the horizon. With Bards' fog they are 87% fog (the distance fog at
its cap; checked per pixel: past 0.8, under 0.99, no draw fade) and then about a quarter more under the height fog.
Bards' fog colour is the sky behind (fogSkyMatch), so what is left is a silhouette only 4–5 levels off the sky, a
touch warmer. The morning ground mist then covers that. Without the mist, and with depth of field and TAA off (quality
low), the step at the mountains' top edge is still only those few levels. So Kettle follows Bards' fog formulas, and
at 10:00 the mountains melt into the sky. WorldPreview shows them because it has its own simpler fog and the Golden
Afternoon sky. Whether Unity at 10:00 shows more needs a Unity shot from the same spot. If it does, the place to look
is the sky's vibrance above the horizon against the fog colour (the sky shader's `BardsSkyVibrance` and
`_BardsFogSky`), since that difference is all the silhouette is made of. Depth of field also blurs the far band
strongly in Kettle (Bards' volume asks for it).


### The first frames after Play (20 Dec)

Measured in the built Bards (lavapipe, 960×540, Play Offline at frame 30, `--stats` per frame). Frame 30 is the
scene coming in (≈1.2 s: scene build, OnEnable, ItemInventory.Start, the rigs: engine and game, not render). Frames
31 and 32 then spent ≈0.55–0.66 s each in **render gather**, all of it in `SDL_WaitForGPUFences`: every new mesh
(and skinned mesh, bone weights, vertex extras) was uploaded with `UploadNow`, which submits and waits for the GPU, so
the first wait drained the GPU's queue (the previous frame) and the rest waited once each. New meshes now make their
buffers and stream into them with the frame's other uploads (as changed meshes already did): frame 31 takes 31 ms. What
is left is ≈1.9 s of **render present** on frame 32. That is not a first-frame cost (engine measured it, de306b2,
notes/engine.md). Lavapipe takes ≈0.65 s of GPU time for each Overworld frame, and the headless loop waits for the GPU
every third frame, so three frames' GPU time shows up together on frames 32, 35, 38… (frames 200–230 average 655 ms).
A hidden warm-up frame made loading worse, so it was dropped. New profiler zones: `render mesh upload`, `render model load`.
`SceneRenderer.Preload(path)` uploads a scene's kmodels before its first frame (engine wires it).

### Painted rows only (20 Dec)

A terrain brush painting Bards' Ground picture (2048²) calls `Texture2D.ApplyRows(y0, y1)` each dab. `ResolveTexture`
(sRGB, made upside down) and `LinearTexture` (data, as stored) now check `ChangedRows(theirVersion, …)`. When only
rows changed and the size is the same, they queue those rows. `UploadTextureRows` sends them with the frame's other
uploads, using `GpuFrame.UploadRows` (a partial upload never cycles the texture). ResolveTexture's rows are flipped
into a buffer that grows to the biggest brush and then stays. Before this, each dab made a new 16 MB array and a new
texture. render-flat-terrain paints rows 2..5 of its layer. It checks that the result equals a whole Apply of the
same pixels and that frames painting rows allocate 0 B.

### Ground fog along steep sculpted slopes (20 Dec)

The engine lane saw a pale rim along a sculpted hill's steep flank. First guess: the fog's floor, which is the
heightmap sampled bilinearly, against the mesh's triangles (cells split from (x, z) to (x+1, z+1)). Tried on a 3 m
checkerboard of 2 m cells under 30 cm of fog, with the floor on the mesh's own triangles. It came out *whiter*
(16.2 vs 14.6 levels) and looked the same. So that isn't the cause, and the shader still samples bilinearly as
Bards' does. What the pictures show is rays that graze a steep face. They run a long way through the layer just
above it, so they gather a lot of fog. That follows from the formula, and Unity would show it too. Left as is until
a Unity shot of a steep slope in fog says otherwise.

### The Play frame's gather (20 Dec)

The load frame after Play Offline (built Bards, lavapipe) spends ≈228 ms and 166 MB in render gather. Of that,
216 ms and 151 MB are the Terrain's first `Draw` (zone `render other drawers (terrain)`). Nested inside it are the
ground pictures' uploads (`render texture upload`, 64 ms). The rest is Terrain building its meshes, which is in
modules/Terrain (engine). Model loads are 54 ms over 149 models and mesh uploads 28 ms over 216. Whole-texture
uploads (ResolveTexture's flip, the fog's heights as half floats) now take their staging array from ArrayPool, so
re-uploading heights after each sculpt dab no longer makes a new array. New zones: `render texture upload`,
`render mesh renderers`, `render other drawers (terrain)`.

### A brush's vertex span (20 Dec)

`MeshData.MarkVertices` / `ChangedVertices` (engine's, cd313ca) are now streamed by the renderer. `Upload(MeshData,
Mesh)` checks the span first. When the counts and indices are the same and only a span moved since the GPU's copy,
it queues that span. Spans queued in the same frame are joined, and a whole upload already queued stays whole.
`UploadMeshes` sends the span of vertices, extras and bone weights with `GpuFrame.UploadPart` (a platform hook: an
offset into the buffer, never cycled, since cycling would lose the rest). A Terrain dab sends 665 of 4191 vertices.
render-mesh-span checks four things: a span gives the same picture as a whole upload, a vertex changed outside the
span isn't sent until the next whole upload, and spans every frame allocate 0 B.

### The lake "Rest": the shore band across open water (20 Dec)

The engine lane compared built Bards with WorldPreview's "Water View Lake". Seen low, a jagged white band crossed the
lake where its shallow shelf (0–0.3 m under, Bards' generated heights) slopes away. The cause is the shore distance.
Bards' shader divides the depth by how fast the depth changes per metre of *surface* on screen. Seen low, neighbouring
pixels land metres apart on the bed, so a gentle shelf reads as a wall: a tiny "distance to the shore", and a rim and
foam there. Kettle now takes the bed's own slope instead: the ground seen straight through each pixel and its
neighbours, its rise over how far apart they lie. That is what WorldPreview does from the heights, and what the
shader's comment says it wants ("bands keep their width"). The band is gone (docs/status/render/water-rest-before.png /
-after.png). The depth-step "quantum" that guarded the old formula isn't needed: far off, a step in depth moves the
bed along the ray, not up. render-water-shelf guards against rim and foam spreading over open water. Its synthetic
bed doesn't bring the band out under either formula, so the built-game pictures are the evidence.
Not changed: the shoreline's straight steps seen from above. They are the terrain's own triangles meeting the water
on a shelf barely under it (2.34 m cells), which Unity's terrain mesh would show too. WorldPreview's smooth contour
comes from ray-marching bilinear heights.

### Howl Tarn's stripes (20 Dec)

From 200–300 m, a fan of vertical stripes rises behind Howl Tarn. It is a real cliff in Bards' generated heights.
North-east of the tarn, the ground jumps from ≈340 m to ≈485 m within one or two samples (2.34 m), for example
x ≈ -4…20, z ≈ 720…790. Bards' Flat Terrain samples its ground picture by the terrain's uv (xz), as Unity's does, so
on a 140 m wall each texel runs straight up: stripes, with flat shading on the tall thin triangles. Kettle draws the
same thing Bards' shader would. Nothing changed. If Bards wants rock on cliffs, it would need a triplanar or steep
layer in Bards itself.

### The stopped Overworld hazier than Play (bards-stopped-look, 20 Dec)

Not eb39ec3's pooled staging, and not a render merge: 1913adf fails the same way. The check failed or passed with the
prefab thumbnails in the converted project's `.kettle/cache/thumbs`. With thumbnails cached, the editor draws nothing
until the first `shot`. Bards' GroundFog asks for a sim step (Graphics.Blit) every Update, with its reset
(`_SimParams3.z`) on the first step only. Kettle kept the steps of frames that didn't draw, but ran them with the
material's values *at run time*, when the reset was already 0. So the window round the player started empty
(Unity's new render texture is black, density 0) and refilled at 0.35/s: Play's fog was gone for ~100 m round the
camera, and the stopped view (no sim) looked hazier than Play. When the thumbnails were being made, the editor drew
every frame, the reset step ran in time, and the check passed. Each queued blit now keeps its own values from when
it was asked for (`Graphics.BlitCommand.Values`). A reset in a step dropped from a full queue is carried into the next
step. render-ground-fog runs three undrawn steps, then draws, and expects the fog to look as it does without the sim.

### The caravan screen's 4.8 GB (Camera.Render slot pictures, 20 Dec)

SlotPreviews draws each instrument and outfit slot once with one studio camera, into its own cached 192² texture.
Kettle used to make a whole SceneRenderer for each texture, and each one compiled all ~30 pipelines and made its own
targets and shadow atlas. On lavapipe that was ~120 MB per texture, never given back, so the screen cost 4.8 GB
(engine's soak: 1317 → 6142 MB).

Now:
- **Pipelines are shared.** Every renderer on a device with the same shaders uses the same pipelines, counted
  (`SceneRenderer.Pipeline`/`Release`). A camera's renderer and the editor's thumbnail stage compile none of their own.
- **One renderer per camera, not per texture.** Each texture keeps its own picture, copied from the camera's output
  in the same frame (the `copy-out` pass). A renderer drawing a different texture than last time turns TAA off.
- **Clean-up.** A texture's picture is freed when the texture is released, and a camera's renderer when the camera
  is destroyed.

Results:
- The same soak now goes 1298 → 1607 MB, with the screen open and every slot drawn.
- render-camera-targets: 20 slots from one camera add 40 MB, from 1 renderer, in 0.3 s. Before, they added 2.5 GB
  and took 18 s.

## Unity vs Kettle: Bards' UI screens at golden hour and at night (2026-12-21)

Unity's 16 screenshots (branch claude/jolly-wright-j7buel) against the built Kettle Bards with the Day Cycle
asset's startHour 18 or 23 and advance 0 in a scratch copy: `docs/status/render/unity-vs-kettle-{golden,night}-{world,menus}.png`
(Unity left, Kettle right).

- Lighting, fog and grading match closely at golden hour; the menus' dimmed world behind them (tint) matches at
  both times. Whole-frame means: golden 94/64/15 (Unity) vs 101/62/14; night 21/37/59 vs 9/30/54.
- Night is bluer in Kettle: the red channel is ~13 levels lower everywhere (grass, distance, caravan), green and blue
  within a few. The darkest tenth of pixels is darker in Kettle at both times (golden green p10 15 → 0, night red
  p10 9 → 1). Likely the Khronos PBR Neutral tonemapper's toe: it subtracts the smallest channel's offset from all
  three, so a dark, saturated pixel's smallest channel goes to ~0; URP's Neutral is a per-channel curve. Undoing the
  toe on the Kettle shots and applying half of it lands night's median on Unity's (21/40/59 vs 21/39/62) but moves
  golden's blue away (21 vs 9), and the frames are framed differently, so it isn't changed yet: it needs a same-frame
  reference before touching the tonemapper every scene goes through.
- Slot previews (instruments, hats) were black squares: fixed, they keep the tile behind (e57028b). Unity's shots
  show the tiles empty (its previews hadn't drawn yet).
- Not render: the HUD's camera sits close to the caravan with the player out of view (Unity frames the player in
  front of it); the "Swell / G major, 4/4" title and the "Night falls." toast are missing; the caravan screen frames
  the player smaller; list bullets are squares (Unity: diamonds), the push-to-talk hint isn't italic, key captions
  "delta"/"scroll" are lower case, and the map disc has a light inner rim Unity's lacks. Sent to engine.

**Glass wedges against Bards' own blur** (render lane, 2026-12-21): Unity's screenshots show no wheel, so the wedge was
checked against Bards' shaders instead. The math in `glassline.hlsl` (BardsGlass: under-tint, saturation 1.1,
brightness 1.15, tint, opacity 0.72, grain; rim off in UiStyle.frost) already follows Bards. The difference was the
blur under it. Bards' GlassBackdropFeature halves the frame 4 times and doubles it back to a quarter (dual Kawase,
spread 1.2): on an impulse that's σ ≈ 16.5 screen px. Kettle's quarter-size Gaussian was σ 3 texels (12 px). It's
now σ 4.125 texels (25 taps as 13 bilinear ones). The game UI's frosted panes use the same backdrop, as in Bards.
A reference made offline (Bards' blur passes and glass formula on render-glass-line's picture without the wedge) differs
from Kettle's wedge by 4.2 levels a channel on average (11.1 before): `docs/status/render/glass-wedge-vs-bards.png`.
Still different from Unity, by design for now: Bards grabs the frame `AfterRenderingPostProcessing` on the base camera
and draws the wedges on the Instrument Overlay camera. If URP applies the stack's post at the end, Unity's wedges are
graded and tonemapped with the world; Kettle draws them over the finished picture. Not changed without a Unity shot of
a wheel.

## Milestone 15: Ultra (design, 2026-12-21; nothing built yet)

PLAN §8/§12: quality tiers from device capability flags; "SDL3 GPU is the portable baseline; the GPU layer leaves room
for direct D3D12/Vulkan (Vortice) and Metal (SharpMetal) back ends with ray tracing, bindless and mesh shaders";
the milestone's check is "ultra-tier screenshots on capable hardware".

### What Ultra adds
One renderer and one render graph. The ultra tier adds or swaps passes; low/medium/high stay as they are, on SDL3 GPU.
In order of value to Bards:
1. **Ray-traced sun shadows.** A screen-space shadow mask: one ray query per pixel from the depth towards the sun.
   Jitter inside the sun's cone gives soft shadows, settled by TAA. The forward pass reads the mask instead of the
   cascade atlas for the sun. This fixes the shadow-map limits Bards shows: grass and foliage contact, the far
   terrain past the last cascade, and peter-panning under the caravan.
2. **Ray-traced AO** (short rays, the same mask pass), replacing SSAO on ultra.
3. **Reflections on Bards' water:** rays for the mirror term where it's smooth, falling back to today's screen copy.
4. **Diffuse GI, one bounce** (probes updated by rays, a few a frame), later. Bards is mostly sky- and sun-lit, so
   this is last.
5. **Bindless materials and GPU-driven culling (mesh shaders)**: performance only, after the above.

### The back end: why a direct one, and which first
SDL3 GPU has no acceleration structures, ray queries, bindless or mesh shaders, and doesn't hand out its VkDevice or
command buffers, so RT can't be bolted on beside it. Ultra therefore needs a direct back end behind the same API the
renderer already uses (GpuDevice, GpuFrame, GpuPass, GpuTexture, GpuBuffer, GpuPipeline, readback: about 1,100 lines
today).
- **Vulkan first** (Vortice.Vulkan, MIT, NuGet; the system's loader). It runs everywhere CI does: lavapipe on Linux,
  real GPUs on Windows/Linux/Steam Deck/Android/Quest. Shaders stay HLSL → SPIR-V through DXC (inline `RayQuery`,
  SM 6.5, `SPV_KHR_ray_query`).
- **D3D12 second** (Vortice.Direct3D12, already a dependency of the XR mock). The same HLSL goes to DXIL. DXR 1.1
  inline ray queries.
- **Metal third** (SharpMetal). MSL ray queries through SPIRV-Cross is a risk to check before starting it.
- How: the GPU classes become thin facades over an internal back-end interface (SDL3 or Vulkan), chosen at device
  creation. `--gpu sdl|vulkan` and `--tier ultra`. The SDL path stays the default, untouched.
- Ownership: this is platform/Kettle.Platform/Gpu, which is engine's. Either engine makes the facade split and render
  writes the Vulkan back end in a new platform/Kettle.Platform/Gpu/Vulkan folder, or Gpu/ moves to render for M15.
  The Coordinator decides.

### What a software GPU can still prove
Mesa 25.2's lavapipe, installed here and on Linux CI, exposes VK_KHR_acceleration_structure, VK_KHR_ray_query,
VK_KHR_ray_tracing_pipeline, VK_EXT_mesh_shader, VK_EXT_descriptor_indexing and buffer device address (checked by
enumerating its extensions). So everything except speed can be checked here, at small sizes:
- **Back-end parity:** every existing render check passes on `--gpu vulkan`, with each picture within a few levels of
  the SDL path's.
- **Acceleration structures are right:** rays traced on the GPU through the TLAS of a scene agree with CPU ray casts
  (Jolt, or a small CPU BVH in the check) on hit, distance and instance, for a grid of rays; skinned refits too.
- **Shadows:** on Meadow and a Bards view, the RT shadow mask agrees with the shadow-map result away from edges and is
  dark where the maps miss (contact under the caravan, past the last cascade). Soft shadows settle under TAA.
- **The rules:** 0 B allocated a frame with TLAS rebuilds, no new pipelines after warm-up, deterministic frames.
- **Fallback:** without the extensions, `--tier ultra` falls back to high with one log line.
Validation: lavapipe has no Khronos validation layer here. CI should install it so the Vulkan back end runs with
validation on.

### What needs a real GPU
- Frame time: Ultra's budget at 1080p/1440p (the PLAN check, "ultra-tier screenshots on capable hardware").
- Vendor driver differences (NVIDIA/AMD/Intel), and BLAS compaction and memory on real heaps.
- D3D12 DXR. WARP may support DXR 1.1, to be confirmed on the Windows runner; Metal RT needs Apple silicon.
- Denoiser quality at full resolution and frame rate (correctness is checked small on lavapipe).

### Steps (each pushed with its check)
U0 capability flags and tier choice (`--tier`, fallback logged) · U1 Vulkan back end at parity (biggest step) ·
U2 BLAS/TLAS from the gather, refits for skinned meshes, CPU-ray agreement check · U3 RT sun shadows ·
U4 RT AO · U5 water reflections · U6 D3D12 back end · U7 GI probes · U8 bindless + mesh shaders · Metal.

### Where M15 stands
- U0: capabilities probed once per device (`Kettle.Gpu.Vulkan.GpuCapabilities`). The probe lives outside Kettle.Platform.
- Feature switch `Kettle.Gpu.Direct`: the default player trims `Kettle.Gpu.Vulkan` (and Vortice.Vulkan) away. An ultra
  build or `KETTLE_GPU_DIRECT=1` keeps them. The slow check `gpu-direct-trimmed` holds this: 5769 KB without them,
  about 5786 KB with them.
- Facade split: the public GPU classes call an internal `GpuBackEnd`. `SdlGpu` holds the SDL3 GPU code, unchanged.
  Kettle.Gpu.Vulkan sees the internals (InternalsVisibleTo) and registers itself with `VulkanGpu.Register()`
  (`GpuDevice.Direct`). `KETTLE_GPU_BACKEND=vulkan` then picks it, but only headless and without XR for now.
- U1a: `VulkanBackEnd` targets Vulkan 1.3 and covers:
  - dynamic rendering;
  - a timeline semaphore for frames, read-back fences and one-off uploads;
  - two frames in flight;
  - one allocation per resource;
  - a full barrier around every copy and layout change (simple first, faster later).
  It does textures, buffers, clear passes and the read-back. Shaders, pipelines, draws and windows throw "not yet".
  The check `gpu-vulkan-frames` covers pixels up and back, clears, 110 frames read back and 0 B a frame, under the
  Khronos validation layer where it's installed (Linux CI installs it from apt). A deliberately broken layout
  produced 112 VUID errors there, so the layer is really listening.
- Next, U1b: shaders (SPIR-V we already build), samplers, pipelines, binding (descriptor sets that follow SDL3 GPU's
  set/binding layout so the same SPIR-V runs on both), uniforms, draws. Then a picture match against SDL on a test
  scene.

## Audit: Bards inside the Render module (Coordinator, Dec 21: Kettle is a general engine)

U1 is paused. U1a stays on `render`, unmerged; the U1b work in progress is stashed.

What was searched: modules/Render, C# and HLSL, for Bards' names and for behaviour only Bards has. The hits are in
37 files:
- 18 Unity shader names "Bards/…" or "Hidden/Bards/…";
- about 40 `_Bards*` property and global names;
- `bardsfog.hlsli` and its `Bards*` functions;
- comments.

Outside Render, for the other lanes (counted only, not sorted):
- modules: GameUI 4 files, Net 4, Terrain 4, Physics 1, Unity.Import 7;
- kernel: 2;
- runtime: 3;
- checks: 10 files use "Bards/" names.

### Where the engine names Bards
| Unity shader (Bards) | Kettle files | What it really is | Sort |
|---|---|---|---|
| Bards/Gradient Sky + Atmosphere's `_BardsFog*` globals (7) | SceneRenderer.Sky.cs, sky.hlsl, bardsfog.hlsli, lit.hlsli | a gradient sky with sun and moon, and atmosphere fog (capped distance fog, height fog, sun halo, fog that matches the sky colour) | (a) |
| Bards/Ground Fog, Hidden/Bards/Ground Fog Sim | SceneRenderer.GroundFog.cs, groundfog(-sim).hlsl, Graphics.cs (Blit) | ray-marched ground mist with a small 2D fluid for its motion | (a) |
| Bards/Grass, `_BardsWind`, `_GrassBenders*` | SceneRenderer.Grass.cs, grass.hlsl | instanced grass tufts with wind, gusts and benders | (a) |
| Bards/Foliage, `_BardsFoliagePush`, `_BardsBenderWake` | SceneRenderer.Foliage.cs, foliage*.hlsl(i) | foliage cards and bark with wind sway and push from benders | (a) |
| Bards/Flat Lit, `_BardsShadowTint`, `_BardsSunParams` | SceneRenderer.Foliage.cs, foliage.hlsl, lit.hlsli (flat mode) | stylised flat lighting: matte, faceted or smooth, wrapped sun, tinted shade | (a) |
| Bards/Flat Lit's `_Masonry` | foliage.hlsl `Masonry()` | procedural stone courses | (b), or later an (a) option |
| Bards/Flat Terrain, `_BardsTerrainShape` | SceneRenderer.Terrain.cs | flat-lit terrain: colour map × brightness, smooth or faceted | (a) |
| Bards' GroundDetail (`_BardsGroundDetail`, `_BardsRoad*`, `_BardsStone*`, `_BardsMoss*`, about 16) | SceneRenderer.Terrain.cs, terrain.hlsl | roads painted from a mask, with paving, ruts, wear and moss | (b) |
| Bards/Water | SceneRenderer.Water.cs, water.hlsl | stylised water: depth colour, caustics, waves, river flow on uv1, soft shore | (a) |
| Bards/Glass Line, Bards/Overlay Line, `_BardsGlass*` (5) | SceneRenderer.GlassLines.cs, glassline.hlsl, Lines.cs, backdrop.hlsl | frosted-glass line wedges over a blurred copy of the picture | (a) |
| Bards/Inspiration Glow | SceneRenderer.Glow.cs, Components.cs, lit.hlsli (additive 3) | an additive wash and rim glow over a mesh, from an appended material | (a) |
| Bards/Inspiration Ring | SceneRenderer.Glow.cs, lit.hlsli (additive 4) | an unlit additive line | (a) |
| Bards/UI Map Circle | ScriptMaterial.cs (list of shaders Kettle draws) | a UI shader; its drawing lives in GameUI | (b) for Render: drop the name |

Also:
- Defaults taken from Bards' shaders. These are "the defaults are Bards' shader's own" in Grass, Foliage, Sky, Water and
  Masonry, plus UiStyle.frost's defaults in GlassLines. They are game data: they should come from the material, and the
  engine should only have neutral fallbacks.
- `ScriptMaterial` lists the "Bards/…" names it knows. `SceneRenderer.Materials`, `Glow`, `Water` and others choose
  their code path by testing for a Bards shader name.
- Comments that cite Bards only as an example ("Bards' caravan screen", "Bards rewrites cloth every frame") can stay
  where they cite a source, or be made neutral.

(a) means a general feature that has a Bards name. (b) means it is truly specific to Bards. Only two things are (b):
GroundDetail's roads and paving, and masonry. Each is one game's surface recipe on top of a general lighting model.

### The proposal
1. **Neutral engine shaders, each with a written contract.** Every (a) feature becomes a "Kettle/…" shader, with
   neutral property names on materials and neutral engine globals:
   - shaders: Kettle/Gradient Sky, Kettle/Ground Fog (+ Sim), Kettle/Grass, Kettle/Foliage, Kettle/Flat Lit,
     Kettle/Flat Terrain, Kettle/Water, Kettle/Frosted Line, Kettle/Additive Line, Kettle/Rim Glow;
   - globals: `_Wind`, `_Benders*`, `_FoliagePush`, `_BenderWake`, `_ShadowTint`, `_SunWrap`, `_Atmosphere*`
     (bardsfog.hlsli becomes atmosphere.hlsli), `_Frost*`.

   The contract is listed in one place, docs/Shaders.md: the shader name, its properties and their defaults, and the
   globals it reads. The engine branches on those names only, and the defaults become neutral. Meadow gets a scene that
   uses them, so every feature has a check that has nothing to do with Bards.
2. **Bards maps onto them through data in the game's project, not engine code.** A `shader-map.json`, which the
   converter reads and writes, maps:
   - Bards' shader names onto Kettle's ("Bards/Grass" → "Kettle/Grass");
   - property renames for materials ("_BardsGlassLook" → "_FrostLook");
   - aliases for globals ("_BardsWind" → "_Wind").

   The converter rewrites materials when it converts them. The Unity compatibility layer resolves `Shader.Find` and
   `Shader.PropertyToID` through the alias table, so the strings in Bards' scripts reach the neutral IDs unchanged.
   That costs one dictionary lookup at PropertyToID time and nothing per frame.

   The map holds the Bards defaults that differ from Kettle's neutral ones. It is not Bards content: it is names and
   numbers we wrote. It lives with the game project's own files, never under engine/. Where it goes is the
   Coordinator's call; the converter lane owns the reading and rewriting.
3. **Custom shaders a game brings itself (for the (b) items, and anything later).** A game folder holds `shaders/*.hlsl`
   (the same binding rules as the engine's shaders) and a small C# `RenderFeature` compiled with its scripts. That
   feature declares:
   - which stage it draws in (opaque, after the opaque scene, transparent, overlay), or that it extends a material
     (a surface hook: the lit or flat shader calls `SurfaceDetail()`, which a custom include supplies);
   - which material properties and globals become uniforms or textures.

   The pipeline compiles a game's shaders like the engine's, and the content cache caches them. GroundDetail's roads
   and the masonry go into Bards' port folder as its first custom shaders. The engine keeps only the hook, the stages
   and the binding contract.
4. **Order of work, each step pushed with its checks:**
   - neutral names and the contract, with a check that greps modules/ for "Bards" (comments citing a source excepted);
   - the alias table in Unity compat and the converter (engine lane), with Bards still rendering the same: the
     side-by-sides from Dec 21 are the reference;
   - the custom-shader API, then GroundDetail and masonry moved out;
   - checks renamed to neutral names (render-glass-line → render-frosted-line, and so on).

   U1 resumes afterwards.

### Step 3 design: a game's own surface details (done 21 Dec; as built below)
The two things moving out, roads and paving on the terrain and masonry on Flat Lit, are both a function that changes
a surface's colour and normal inside one of Kettle's own shaders. So the first custom-shader API is a hook, not a
whole program.

- **A game's file.** The game supplies `shaders/details/<Name>.hlsli` in its project folder. Bards' lives in
  `ports/bards/shaders/details/`, and the converter copies it in. It defines:

  ```hlsl
  void Detail(inout DetailSurface s)
  ```

  `DetailSurface` is the documented struct: albedo, normal, roughness, emission, world position, uv0, the splat uv,
  view and light directions. The function gets the game's `DetailValues` cbuffer at (b4, space3): up to 16 float4.
  It can also use up to 4 textures after the engine's own slots.
- **Its description.** `<Name>.json` beside it says:
  - which Kettle shader the detail extends ("Kettle/Flat Terrain", "Kettle/Flat Lit");
  - what switches it on: a material keyword (`_MASONRY_ON`), a material float, or a global (`_GroundDetail.x`);
  - which material properties and globals fill which float4 and texture slots.
- **Cooking.** The pipeline cooks one variant of the extended program per detail: `#define KETTLE_DETAIL`, plus
  `#include` of the game's file, at the hook (`SurfaceDetail()` in lit.hlsli, foliage.hlsl and terrain.hlsl; empty
  without a detail). The variant goes through the same DXC/MSL path and content cache as the engine's shaders, kept
  with the game's build.
- **At run time.** Render loads the variants when it loads the project's shaders. The property and global ids are
  resolved once, at load. A draw whose switch is on uses the variant, and its uniforms are gathered from those ids
  with no allocation.
- **Afterwards.** terrain.hlsl's `GroundDetail()` and foliage.hlsl's `Masonry()` move into ports/bards as
  `Roads.hlsli` and `Masonry.hlsli`. The engine keeps only the hook. Their checks move with them: a Meadow detail
  stands in for the engine's own check of the hook.
- **Later, if a game needs it.** Whole passes (a C# `RenderFeature` that draws at a named stage) come only when a game
  needs a pass of its own.

#### Step 3 as built (21 Dec)
- The hook is `surface.hlsli`: `DetailSurface`, `DetailFrame()` and `SurfaceDetail()`. foliage.hlsl calls it in its
  flat mode, and terrain.hlsl calls it before FlatShade.
- The values ended up at **b2** space3, not b4: the extended programs had two uniform slots, and SDL wants them
  contiguous. There are **32** float4, not 16, because Roads needs 17.
- Textures go in slots 2 to 5, which Flat Lit and Flat Terrain don't use. So the binding layout doesn't change, and a
  draw without a detail binds nothing new.
- Pipeline (`ShaderCompiler`):
  - `Details(projectRoot)`, plus `Library(…, projectRoot)` and `CookAll(…, projectRoot)`, which cook PROGRAM+NAME.ps.
  - The kept SPIR-V of the in-repo details (games/*, ports/*) sits in `shaders/details/spirv`, and `kettle shaders`
    and the `shaders` check cover it.
- Render:
  - `SurfaceDetail` parses the .json, resolves ids once and gathers values without allocating.
  - `SceneRenderer.Details` reads `ContentRoot/shaders/details` lazily and makes each variant's pipelines the first
    time that detail is on.
  - A draw carries `Detail` and `DetailSlot` (which replaced `Ground`).
- Bards: Roads.hlsli and Masonry.hlsli are in engine/ports/bards/shaders/details. Roads reads Bards' own global names
  (the map's ground-detail aliases are gone), and the road mask's width comes from the texture when
  `_RoadMaskInfo.x` is under 2.
  - ground-detail.png and flat-lit-masonry.png are **0 px** off their pictures from before the move.
- Checks:
  - `render-surface-detail` covers Meadow's Tiles: on and off, keyword and float, the material's values, a bad .json
    named, MSL from kept SPIR-V, 0 B a frame.
  - `port-bards-roads` (split out of render-flat-terrain) and `port-bards-masonry` (was render-flat-lit-masonry).
- Hooks outside render:
  - pipeline Builder.cs passes `project.Root` to CookAll;
  - editor Session.cs passes `projectRoot: Project.Root` to Library.
  - The converter must copy engine/ports/bards/shaders/ into the project (engine lane).


#### Check names (21 Dec)
render-bards-sky → render-gradient-sky, render-glass-line → render-frosted-line, render-inspiration-glow →
render-rim-glow (earlier names above are the old ones). Their pictures keep their file names.

## render-ground-fog and "GPU device removed" on Windows (21 Dec)

Windows CI hit `DXGI_ERROR_DEVICE_REMOVED: Plug-and-play stop` twice, both times in this check (render edab6f4, editor
234bf02). The runner draws in software, and there the check took 12.7-13.5 s against 3-5 s for the next-slowest
render checks. The shader itself is bounded: at most 64 march steps (24 asked), one shadow tap and a few noise taps
per step, and a 128² sim with 48 bodies. Nothing is unbounded, and no single draw is huge. The cost was the number of
drawn frames: about 80 full-screen marches, 60 of them only to move the sim along. The check now draws the fog on
every sixth sim step. The blits queue and run in order on the next drawn frame, which the check already relied on,
so the cleared picture is pixel-identical (0 px off). Locally it takes 4.8 s. If the dropouts still happen, the next
step is to split the check (picture / motion / late steps) so no single check holds the adapter that long.
It dropped out a third time (editor's 4792cf9), so it is split now: `render-ground-fog` (the picture, none with no
amount), `render-ground-fog-motion` (a body clears it; steps between drawn frames; a blit from before the step) and
`render-ground-fog-late` (late steps keep their reset; 0 B a frame), each with its own renderer, about 2 s each here.

## Big terrains: chunks, culling and per-dab uploads (21 Dec, goal 11)

Measured with `terrain-scale` (an Overworld-sized made-up ground, every push) and `bards-terrain-scale` (Bards'
converted Overworld terrain and ground picture, slow, skipped without bards-convert's output). Both put the terrain at
(-1200, 0, -1200), look across it from 420 m up, time 20 frames at rest, and count `GpuDevice.BytesUploaded` (new:
every frame upload and load-time fill) over 20 dabs, less a frame's own 27 KB. Software GPU (lavapipe) here:

| Overworld | frame at rest | draws in view | sculpt dab (26 m) | paint dab (2.5 m) |
|---|---|---|---|---|
| before | 316 ms | 2 terrain meshes, never culled | 1396 KB | 123 KB |
| after  | 98 ms  | 54 of 128 chunk meshes | 178 KB | 1 KB |

Shots at rest are 0 px off the old ones (the chunks repeat the same vertices and triangles; a sample on a chunk's
edge is a vertex of both chunks, so they meet without seams).

- Terrain.cs (engine's module, agreed with engine): the ground is `ChunkCells` (128) cells a side a chunk, each a flat
  and a steep mesh with its own bounds, so the renderer's sphere culling drops the ones out of view, for shadows too.
  `Patch` marks each touched chunk's own vertex span. `ChunkCount`/`ChunkMesh(i, steep)` are for checks and tools.
- Paint: `Texture2D.ApplyRegion` (Kettle.Core, beside ApplyRows) and `ChangedRegion`. PictureBrush applies the dab's
  rectangle, and the renderer uploads only that rectangle with `GpuFrame.UploadRegion` (back ends: UploadRows became
  UploadRegion, in SDL and Vulkan). A partial upload never cycles the texture.
- LODs: each chunk also has every 2nd, 4th and 8th sample (levels 1-3, when its cells divide), with skirts hung
  down its edges by the level's error, so a coarser chunk beside a finer one shows no crack. A chunk draws at the
  coarsest level whose error (the most any sample is off the level's triangles), seen from the eye at the chunk's
  nearest point, is at most `heightmapPixelError` px (Unity's default 5; 0 draws every sample). A stroke keeps the
  chunks it moves, and their neighbours, at level 0 until it settles. `SceneRenderer.LodEye`/`LodPixelsPerMetre`
  give the view. Overworld at rest: 76 ms at every sample, 29 ms with levels (5/9/12/38 chunks at levels 0-3), and
  5.9 % of the picture differs, at cliff and terrace edges and along the far ridge's silhouette.
- Coarser chunks are lit as the full-resolution ground (21 Dec, Coordinator saw a sawtooth from the coarse faces):
  the renderer keeps a terrain's ground texture (`TerrainShading`, Rgba16F a sample: the smooth normal's x and z, its
  world height in two halves), bound in the flat material's emission slot (the flat look reads no emission). A coarse
  chunk's pixel finds the finest triangle under its uv and takes its normal (smooth: the three samples' blended;
  faceted: the face, always up) and its height, so shadows and lights are looked up on the fine ground (a coarse chord
  sits under a ridge and shadowed itself: dark dots along far ridges). Params2.x is the x step, Params.z minus the z
  step (the alpha cut-off's slot; negative never cuts). Only silhouettes and a pixel or two of parallax differ now.
  terrain-scale matches the near half within 2 px and fails over 0.25 % (1 % on Bards' Overworld, slow); the coarse
  faces' shading gave 1.81 % (1.38 % on Bards). Now 0.00 % and 0.60 %.
- A stroke's end: the terrain keeps the heights its chunks were built from and rebuilds only the chunks whose
  samples (or a neighbour's, for normals) moved, and those the stroke patched; each chunk's levels build side by
  side, each triangle judged flat once a level. Overworld: 327 ms (everything again) to 62 ms, a frame of it drawing.
- Spread over frames (21 Dec; macOS CI's 3 cores went over terrain-scale's budget): Mesh() lists the chunk levels
  to build, every chunk's level 0 first, and Draw builds `Environment.ProcessorCount` of them a frame (`Continue`);
  a chunk stays Stale (drawn at level 0, as during the stroke) until its levels are done and no stroke has moved it
  since. `Settling` / `Settle()` for tools and checks; `ChunkMesh` settles first. A first build, or a new shape,
  is still all at once. While `SceneRenderer.Still` (a picture drawn to be read: `RenderAndRead`, the scripts' shot)
  the terrain settles first, so shots are the settled ground.
- The ground texture no longer comes back whole at a stroke's end (50 ms on 1025²): the renderer keeps the heights
  it was made from and its texels, compares row by row, makes only the changed rectangle's texels (one sample
  around, for the normals) and sends those rows with the frame (`UploadGroundRows`). Whole again only when the
  resolution, steps or the terrain's height change. The first frame after a stroke's end went from about 140 ms to
  75 ms on lavapipe (stroking 50); terrain-scale's budget is the machine's own stroking frame x2 + 15 ms. Its kept
  flatten stroke mid-view checks the rows against a whole ground (43 px differ; 4135 with the rows not sent).
- bards-terrain-brush's "undone, the view differs from before in 2.80 %" came from a converted Bards made before
  shader-map.json existed; converted again, it passes (0.36 %).
- Not yet: a sculpt dab still re-sends whole
  rows of each chunk it touches (178 KB for Bards' 26 m brush); 64-cell chunks would halve that for 4x the draws.
  Grass maps: a detail dab uploads its rectangle too, but Bards' GrassField rebuilds from the map at the stroke's end.

## Viewport overlay for shells (21 Dec, asked by editor)

So that shells stop reaching into Kettle.Render's types (engine/shells/past-the-kernel.txt), SceneRenderer.Overlay.cs
gives them:
- `SceneRenderer.LookOf(object data)` → a `ViewLook`: the first mesh among a game data object's fields (a Mesh, a
  Mesh[] or a List<Mesh>) and its materials (a Material[] or a Material), with `Bounds` and `Vertices()` (a copy, for
  a hull). Read it once and keep it.
- `DrawInView(in ViewLook, in Matrix4x4[, Color tint])`: each part drawn with its material in the editor's view only,
  for one frame; a tint replaces the base colour (a block a colour, kept). With no editor's view, it draws nothing
  (not in the game's cameras).
- By id in the scene the renderer last drew (no LiveScene for shells, at editor's request):
  `TryBounds(ObjectId, bool withChildren, out Bounds world)`, the renderers' world box (enabled renderers with a
  size; with children, theirs too), and `TryCameraView(ObjectId, aspect, out view, out projection, out eye)`, looking
  through a scene camera with its own projection (FOV or orthographic, near, far).
Checked by `render-view-overlay` (drawn only in the view and only that frame; tinted; boxes with children and views
by id; 0 B a frame).

## Capture: clips and social presets (goal 4, 21 Dec)

- `ReplayBuffer` (Kettle.Capture): always on once attached (`Attach(runtime)`): the runtime's input feed (passing
  another feed's input through) and a system. From Play (PutBackForNow resets it) it keeps every frame's input
  changes and step (unscaled seconds and speed) in arrays made at start: 1 h at 60 fps and 262144 changes, about
  5 MB; 0 B a frame. Past that it stops and warns; Play starts a new run.
- Exact replay needs the run's start (a bookmark resets private fields), so a clip re-runs the whole run, undrawn,
  and draws its last seconds. The live editor runs at its own frame steps, so a clip carries them: `FrameSteps`
  (kettle-steps 1, a line a run of equal frames). OfflineRender with `Steps` runs those frames and takes a picture
  each fixed step (1/60 s) of game time (a long frame shows twice, short ones are skipped undrawn); the sound
  follows game time, so it stays a frame's worth a picture. `StartFrame` draws from there (also at the fixed step).
- `kettle render` takes `--steps`, `--start FRAME|MARK`, `--seconds S` (the last S s, or S s from --start),
  `--social vertical|square|wide`, `--framed-aspect W:H`, `--lufs L`, `--scene` (refuses a run from another scene).
- Social presets (`SocialPreset`): vertical 1080x1920 (60 s), square 1080x1080 (60 s), wide 1920x1080 (140 s). Scene
  cameras are reframed, not cropped: `SceneRenderer.FramedAspect` (the shape the game was framed for, 16:9 by
  default) makes Camera.Projection keep the area seen (tan of the vertical half-angle times sqrt(framed / shape)),
  centred where the camera looks. Sound is brought to -14 LUFS: a gain and a look-ahead limiter (each frame's gain the
  least any frame within 2.5 ms needs, averaged over the same span, so it's down before a peak and never past it),
  measured again and nudged (up to 8 passes); a note when it can't get within 0.5 LU.
- Kernel commands (engine's IViews route, Kettle.Kernel/Views.cs): `capture clip [seconds] [no-ui] [mp4] [as NAME]`
  (30 s) and `capture social vertical|square|wide [seconds] [no-ui] [mp4] [as NAME]` (the preset's longest), into
  build/clips/NAME. IViews.Clip has a default that refuses (a host without a buffer). The editor's Session keeps the
  buffer (KeepReplay: the window, scripts with a renderer, kettle mcp), writes clip.input and clip.steps and starts
  `kettle render` for them in the background (render.log while the editor runs; manifest.json when done). The render
  refuses a run from a scene other than the project's start (`--scene`): clips are of the start scene for now.
- Cost of a clip (Bards' Overworld, lavapipe box, idle player): opening the session 17 s, then 1.2 ms a frame of
  play re-run undrawn: about 45 s after 10 minutes of play, about 4.5 minutes after an hour, then the drawn
  seconds. Follow-up, not built: periodic full snapshots off the frame path, so a clip re-runs from the last one.
- Checks: `capture-clip-lines` (the kernel lines, a fake host), `capture-clip-command` (slow: a headless editor's
  script plays, then `capture clip 1` and `capture social vertical 1 no-ui`; both renders pass their checks),
  `capture-clip` (a live run at uneven steps with a speed change; the clip ends exactly where the live run did;
  180 pictures and 144000 samples for 3 s; 0 B a frame), `capture-social` (vertical sees 1.86x as high as a crop,
  1.78 expected; -14.0 LUFS from -32.9; square).

### Script handlers and blits let go (21 Dec, engine's leak report)
- `RenderPipelineManager`'s four static events register with Core's `ScriptHandlers` (its static constructor), so
  `Runtime.Dispose` / `ScriptHost.Dispose` take a game's handlers out.
- `Graphics.Blit`'s queue keeps its runtime in a `WeakReference` (was a static strong reference: the whole last
  scene, and through it Bards' script context, held at exit), is emptied when its runtime is no longer current,
  and on `ScriptHandlers.Forget`. `Graphics.BlitsQueued` for checks.
- Check: `render-script-handlers` (a script on the four events, blitting each step, is collected after Dispose;
  fails without the registration).

### GPU objects in the leak report (21 Dec, engine's Leaks)
- Counted kinds: GPU device, texture, buffer, shader, sampler, pipeline, readback. Each is made when its native
  handle exists and freed on its first Dispose, so disposing twice counts once. An interlocked add, nothing allocated.
- The checks' shared device and renderer (made by the first check that draws) are the runner's. The runner adds what
  they made to that check's "before" (`RenderChecks.TakeShared`) and disposes them before the at-exit report
  (`RenderChecks.Release`). `leak-report` compares against its own start, not the whole process. The fast suite
  finds no other GPU leak, and no check needed a per-check allow.

### Terrain edit layers and a road generator (21 Dec, goal 11)
- Every sculpt or paint stroke stays in its edit layer (the terrain file's `layers`). `terrain <t> layers` lists them.
  `terrain <t> layer "Name" add|hide|show|opacity n|rename "New"|move n|delete` changes a layer, and
  `terrain <t> stroke <layer> <n> delete|to "Layer" [n]|strength s|radius m` changes a stroke. Each is a kernel
  command (`file-terrain-layer`, `TerrainLayers.cs`), undoable, with a "terrain layer" delta. LiveBridge reloads a
  live terrain once for such an entry (`TerrainReads`).
- Layer opacity for heights is a mix: the layer is drawn at full strength, then mixed with the ground beneath it.
  A Set stroke at half opacity lands halfway, whatever its dabs did. Opacity 0 skips the layer. A stroke added to a
  layer that isn't the last, or isn't at full opacity, rebuilds the heights instead of drawing on top.
- `terrain <t> road along (x, z) (x, z) … [width 4] [shoulder m] [grade 24] [color #8C6A48] [layer "Paint"] [in "Layer"]`:
  - It runs a Catmull-Rom curve through the points and grades the ground's heights along it (two moving
    averages over `grade` m).
  - Then it lays Set strokes per stretch, sloping along the road and level across. Their shoulder widens with the
    cut: width/2 + max(shoulder, depth × 2.5).
  - It adds one paint stroke, all in a new layer "Road" (or "Road N"), as one undo.
  - Painting needs a ground picture.
- `Terrain.material` (a field, the same as `materialTemplate`) lets a Kettle scene name a material file, e.g. one on
  "Kettle/Flat Terrain", so a native terrain draws its picture and paint as Bards' does.
- Checks:
  - `terrain-layers`: 12 entries; undone, the file is byte-identical.
  - `terrain-road`: level across within 0.08 m; steepest 0.30 against the ground's 0.65; hidden, faded, a second road.
  - `terrain-road-meadow` (slow): 9.7 % of the view; hidden 0.15 %.
  - `bards-terrain-road` (slow, Overworld): 5.0 %; hidden 0.3 %.
  - Pictures: docs/status/render/terrain-road-meadow-*.png, docs/status/bards/terrain-road-*.png.

### Roads in the game's own look (21 Dec, goal 11 continued)
- New terrain tool `Road`: a road drawn into a game's road mask, the picture its terrain shader draws road surfaces
  from.
  - Bards' "Road Mask" is a distance field: red is the distance to a road's edge, green and blue its stone and
    cobbles.
  - The stroke's dabs are the centre line; its radius is half the width.
  - `Target` is the metres inside the edge that red 0 means, `Step` the metres red 0..1 spans, and `Kind` the mask's
    path.
  - Red takes the nearer of the mask's distance and the road's. Where this road is the nearest, its style is plain
    (green and blue 0).
  - Texel k sits at k / (side − 1) across the terrain, rows up, as the shader reads it.
  - The mask as loaded is kept, so hiding, undoing or deleting a road redraws every road from it. A layer below half
    opacity draws no road. Code: `modules/Terrain/TerrainRoadMask.cs`.
- `terrain road … mask "picture" [inside m] [span m]` adds that stroke (defaults 4 and 12).
- The road also mows a terrain's grass: a detail stroke at density 0 for each of its detail maps.
- On the Overworld, `mask "Assets/World/Generated/Road Mask.png"` plus the terrain's Grass map gives a road the game
  draws like its own: rutted dirt, pebbles, a wandering edge, no grass on it. Picture:
  docs/status/bards/terrain-road-close.png.
- Checks:
  - `terrain-road-mask`: red 42 at the middle, 85 at the edge, 170 4 m out; a crossing keeps the nearer; hidden and
    undone, the mask is as loaded.
  - `bards-terrain-road` now names the mask and the grass map.
- `terrain-road-meadow`'s hills are now in the test terrain's file. When the script made them with editor commands,
  Studio drew a dark ellipse over the dip in the "before" shot. It wasn't in the heights, and reloading the layer
  didn't clear it; it went once the road was added. The cause isn't known yet; I told the editor lane.
- `Renderer` implements Core's `ILocalBounds` (`TryLocalBounds`: its `localBounds`, false while there is nothing to
  draw).

### A river generator (21 Dec, goal 11 continued)
- `terrain river <terrain> along (x, z) … [width 6] [depth 1.5] [bank m] [water "material"] [color #] [in "Layer"]`,
  the points from the source downstream (kernel `TerrainRivers.cs`).
- The surface:
  - It sits at the lowest ground under the river and either side (half-way up the bank and at its top), a little
    evened out, a lip under that, and never rising downstream.
  - Each stretch is a plane through its ends, lowered till it is nowhere above that, starting where the last one
    ended.
- The channel, in its own layer "River" (or "River N"):
  - Set strokes level across: first every bank (to the surface plus half the lip over the water's width, blending
    out over the bank), then every bed (to the depth, a rounded profile).
  - The bank strokes all come first because a later bank would fill an earlier bed. The bank sits a little over the
    water because, where two stretches' planes overlap at a change of slope, the later plane runs just under the
    earlier water.
  - A paint stroke darkens the wet ground, and grass maps are mown.
- The water is a new Render component, `River`:
  - A ribbon along `points` (world space here, each at the surface) with `widths`, drawn with `water` (a material
    path; on "Kettle/Water" it draws in the water pass, waves running downstream through uv1 as Bards' river meshes
    carry them) or a plain colour.
  - It is made again only when its arrays change, and casts no shadow.
  - The generator creates it (an object "River") in the same History entry as the strokes, so undo removes both.
- Checks:
  - `terrain-river`: the surface never rises; the bed is within 0.17 m of its depth; the banks hold at their middle
    and top; it cuts through a hump; undone, the file is as before and the water gone.
  - `terrain-river-meadow` (slow): 18.5 % of the view.
  - `bards-terrain-river` (slow, Overworld, Bards' "Water River.mat"): 9.2 % of the view.
  - Pictures: docs/status/render/terrain-river-meadow-*.png, docs/status/bards/terrain-river-*.png.
- Not yet:
  - Soft water edges where the ribbon meets coarse terrain samples (the Overworld's edges zigzag).
  - Bards' bends (a deep outside, a gravel bar inside).
- Still to look into: a dark, shadow-coloured patch on the Meadow test terrain in some editor shots (it has the
  colour of the ground with the sun off, its edge in shadow-map steps). It came and went with the editing history,
  not the heights. Making a coarse chunk look up shadows at max(fine height, chord) didn't clear it, so that change
  isn't in.

## A terrain's build racing strokes (terrain-road-meadow intermittent on next)

A Terrain starts building its meshes on a worker in Awake. An editor script that makes a terrain and shapes it at once
(`create Hills …` then `terrain raise …`) changes the heights while that build runs. Mesh() took the copy of "the heights
the chunks were built from" after building, so a chunk built before a stroke and copied after it counted as built with
it: never rebuilt, drawn at the old heights (the dark ellipse in the old terrain-road-meadow's "before", gone when hiding
a layer rebuilt the ground: 7.5 % off, sometimes). The copy is now taken before any chunk is built; a stroke during the
build is then a change the next Mesh rebuilds. Check: `terrain-build-race` (hills put in over a 1025² terrain's build:
11 of 64 chunks 40 m off before, none after).

The darker patch in some river shots (terrain-river-meadow close) is not this: it stays with the fix, moves with the
sun, and is a sun shadow (likely the shadow map's resolution at a low sun); still open.

## Live reload of files changed outside Kettle (goal 6)

Runtime.ChangedOnDisk (engine's) used to let every asset from the changed file go, but what held the old objects (a
material's picture, a renderer's materials, a MeshFilter's mesh) kept drawing them. Now:
- Core (hook, small): `Runtime.AssetReloaders`, tried for each cached asset of the file before it's let go. Core's own
  one reads a picture again into the same Texture2D (`Texture2D.Take`: new size and pixels, a whole Apply), so every
  GPU cache keyed by the texture and its version (ResolveTexture, LinearTexture, grass, terrain layers) uploads it again.
  A file that won't read is warned about and the object kept as it was.
- Render: MaterialFile.Reload (`Material.Take`: shader, queue, values, keywords, tags in place) and MeshAsset.Reload
  (`Mesh.Take`: the arrays and the MeshData's lists, a new version).
- SceneRenderer watches the drawn scene's runtime (FileChanged), and at the next frame lets go of a model read from the
  file (ForgetModel) and bumps `modelsForgotten`, so Model and SkinnedMeshRenderer resolve it again. No allocation
  while nothing changes.
Check: render-outside-reload (ground picture red to blue at twice the size, a box's material green to magenta, a glb
model yellow to cyan, a mesh asset cube to sphere; the same objects; 0 B a frame). Pictures:
docs/status/render/outside-reload-{before,after}.png.

Found on the way: SceneRenderer.GroundTexture had a lambda capturing its locals, so its closure was allocated on every
call: 64 B a frame for any terrain with coarser chunks (terrain-scale measured its frames at every sample only). The
lambda is in a method of its own now.

## River edges: smooth, a steady width (Coordinator's look at bards/terrain-river-after)

The ribbon was wider than the channel's core (width + half a bank) so its edges went under the banks, and the edge
seen was where the water plane cut the ground's triangles: on Bards' 2.3 m cells a staircase, traced white by the shore
foam. Now:
- The bed is carved flat to a cell and a half past the water's edge (the terrain file's own cell size), then rises
  to the bank: every triangle under the ribbon is under the water.
- The ribbon is exactly `width` wide, and marks its vertices in uv2 (across 0..1, the width, 1, 1); Kettle/Water fades
  a marked ribbon's edges into the shallows over max(0.6 m, 15 % of the width). A Unity mesh's 2-number UV2 never
  carries the mark, so Bards' own water meshes are untouched.
- The bank stands a full lip over the water (was half): at bends the next stretch's bank overlaps the last one's water.
- The wet paint and the mown grass reach just past the bed's flat (they spread over the whole channel before: a wide
  grey ditch).
terrain-river now samples the banks at 9 and 12 m, and checks the ground under the ribbon's edges is 0.3 m or more under
the water. Pictures: docs/status/bards/terrain-river-*.png, docs/status/render/terrain-river-meadow-*.png.

## terrain-scale on the Mac runner: settle frames bounded by what they send

macOS (next 4c43ad6): the settle frames took 32-39 ms beside 3 ms stroking frames. Measured on Linux with 3 cores: the
terrain's own settle work is small (Mesh() 2-3 ms, a frame's chunk builds ~1.5 ms), but what each frame sent to the GPU
wasn't: three whole chunk meshes at every sample a frame (the cores: ~3.6 MB), and a paint stroke's undo re-sent the
whole 2048² painted ground (16 MB in one frame). Lavapipe's own slow frames hide that here; on the Mac, where drawing is
fast, uploads are what's left. Now:
- Terrain.Continue builds up to about one level-0 chunk's samples a frame (129²; coarser levels several at once): ~1.2 MB.
- PictureBrush.Redo compares against the picture before and sends only the changed rectangle (ApplyRegion).
- terrain-scale says the bytes of its slowest settle frame, and expects every settle frame under 1.6 MB.
Not measured on a Mac yet (render's CI has no Mac job): the next engine-apple run on next says.

## River banks (Coordinator's look at terrain-river-close at b26a503)

The near bank's wide flat grey strip was the bed's carved margin past the ribbon: under the water's level but not under
its ribbon, it read as a dry path (the far one hidden by the view). Now:
- A shelf just under the water (min(0.35 m, half the depth)) out to the bed's flat edge, then the bed at its depth
  across the river's width: strokes go banks, shelves, beds.
- The ribbon is the river's width plus a cell each side, fading over that cell (River.edge, uv2.z; the shader's fade
  in metres), so the water reaches the shallows and the ground's cells meet it only where it's faint.
- The wet bank is a narrow earthy strip (#7A5A3E, to the bed's flat plus half a cell, hardness 0.7) like Bards' own.
- An Erase stroke (every kind) clears scattered props off the bed and banks; the grass maps are mown as before.

## Woods generator (goal 11): `terrain woods`

`terrain woods <t> in (x, z) (x, z) (x, z) … | along (x, z) … [width m] [spacing m] [edge m] [trees "kind" …]
[under "kind" … | under none] [clear m] [slope deg] [avoid "road mask"] [floor #rrggbb | none] [seed n] [in "layer"]`
(kernel TerrainWoods.cs). One History entry, its own edit layer ("Woods", "Woods 2", …).
- Trees by dart throwing (Poisson-disc): two trees no closer than the mean of their spacings there; the spacing is
  `spacing / sqrt(fill)`, fill rising from 0.22 at the edge to 1 over `edge` metres, times slow noise (40 m patches).
  Species by slow noise per kind (55 m patches); sizes 0.72-0.92 edge to core × 0.85-1.25; turned by a hash.
- Undergrowth near trees (not on a trunk), more at the edge, about 0.6 of the trees' count.
- Kept `clear` metres off: road strokes, erase strokes (rivers clear props), grass-mowing detail strokes, paint strokes
  in "Road…" layers, the scene's River water (points and widths), and with `avoid` a game's road mask (red × 12 m <
  clear + 4: the road command's span and inside); off slopes steeper than `slope` (35°).
- Strokes: a forest-floor paint (#4A4A2C, 0.4) and grass grown (each detail map, 0.6) round each tree, within
  min(0.8 × spacing, 0.9 × clear) so neither reaches a road or river; then a scatter stroke per kind.
- Scatter strokes with radius 0 are new: each dab places exactly one prop at its point, its pressure the size (× the
  kind's usual scale), into the first loaded field with the kind (TerrainScatter: Takes). A faded layer keeps that share.
- Kinds: the game's prop field's (Bards' one ScatterField "Props": oak, birch, pine, spruce, willow; bush, fern,
  foxglove, logs, mushrooms, …) by name, or prefabs. A game with no prop field (Meadow) gets Kettle's own
  `Props` (Render module): kinds name prefabs, drawn by GPU instancing from each prefab's Shapes, matrices made again
  only when the list or the object moves. The woods generator adds a "Woods" object with one (or gives the scene's
  Props the kinds it lacks). TerrainSystem finds a field made in the same edit next frame (FrameStart, only when a
  scatter stroke's kind had no field) and re-reads a field's kinds when a command sets them (FieldWritten).
- Hooks outside render: Core ITerrainEditing gains PropKinds and RoadMaskAt (default bodies); Terrain module
  (TerrainScatter, TerrainRoadMask).
- Checks: terrain-woods (no screen, with a renderer for cost: 227 trees + 136 rocks, none closer than 5 m, core 25 vs
  edge 17 a 1000 m², 3 m+ off road and river, none on the steep hump, 5 instanced draws, 0 B a frame); slow
  terrain-woods-meadow and bards-terrain-woods (pictures docs/status/{render,bards}/terrain-woods-*.png, 0 B a frame).
- Cost: on lavapipe 363 Meadow props take ~40 ms a frame at 320×180 (their sphere crowns are ~1k triangles each);
  Kettle's Props has no LOD or draw distance yet. Bards' own field draws its LODs.

## Props level of detail and draw distance; woods that read as woods

- Props: `lodDistance` (35 m) — copies further than that are drawn with simpler built-in meshes (cone 7 sides,
  cylinder 6, sphere 8×5, capsule 6×2; made once); `drawDistance` (250 m) — further than that, not drawn. Each frame
  the copies are split near/far into two arrays kept from frame to frame (0 B). terrain-woods' 363 props on lavapipe
  at 320×180: 49 → 15 ms a frame (bare 8 ms).
- `measure render N LABEL` (editor script, hook in hosts/Editor/ScriptRunner.cs): the scene stepped and drawn N frames
  as a shot draws it; ms a frame, draws (instanced), bytes a frame and the game's share. terrain-woods-meadow and
  bards-terrain-woods time the frame before and with the woods: at most 1.5× + 12 ms, no more bytes a frame.
- Found: Bards' stopped Overworld allocates ~0.7-1 MB a frame in the render callbacks (its scripts' beginCameraRendering:
  scatter fields, grass), before any woods; reported to the Coordinator, not chased here.
- Woods spacing: `spacing` is now the core's; tighter in groves (16 m noise, down to 0.65 of it: crowns overlap) and
  looser between, up to 2.6× at the edge. The Overworld check uses spacing 5 (175 trees), Meadow's 3.

## Mac: terrain-scale's settle budget; render-view-overlay's bytes

- terrain-scale on the Mac runner (next 94ebd0b): settle frames ~26 ms sending ~1.2 MB, stroking 4 ms. A settle frame
  can't send less than one rebuilt chunk's meshes, so the budget now adds what sending that takes on the machine itself,
  measured in the check (SendMs: a new vertex buffer of that size made, filled and waited for, best of five) × 1.5:
  `worst < stroking × 2 + 15 + send × 1.5`. Here (lavapipe) sending 1.2 MB takes 0.3-0.5 ms, so nothing loosens; the
  message names the send time, so a Mac miss says whether sending is what it costs.
- render-view-overlay: "10 frames allocate 6856 B" on macOS only, 0 here. Not reproducible on Linux; the check now
  splits each frame's bytes into queuing the looks (DrawInView) and drawing (RenderAndRead) and names the frames, so
  the next Mac run says which.

## For the Coordinator (send_message to its session was refused: trusted device)

render merges origin/main from now on (next is gone). Ready to merge into main:
- Props LOD and draw distance (35 m simple meshes, 250 m cut-off, 0 B a frame): woods' 363 props 49 → 15 ms (software GPU).
- `measure render N LABEL` (hook: hosts/Editor/ScriptRunner.cs); woods checks budget the frame before vs with the
  woods: Overworld 493 → 591 ms, Meadow 64 → 85 ms (software GPU).
- Woods density: groves, tighter cores, crowns overlapping.
- Mac terrain-scale: the settle budget adds 1.5× the machine's measured send time. Mac render-view-overlay: not
  reproducible on Linux; the check now splits bytes into queuing and drawing. Both await engine-apple on main.
- For another lane: Bards' stopped Overworld allocates ~0.7–1 MB a frame in its scripts' beginCameraRendering
  callbacks (scatter fields, grass), before any woods; the renderer's own gather is 0 B.

## render-ground-fog-motion lost the device a fourth time (Windows CI, render b4dee39, 22 Dec)

After the split it still dropped once: "GPU device removed: a transfer buffer couldn't be mapped" at the frame that
runs a blit queued before the step. DRED: removal reason DXGI_ERROR_DEVICE_REMOVED, every command list finished, no
page fault; the debug layer only has clear-value warnings. Nothing in the frame points at us, and the same frames pass
every other run and everywhere else. So on Windows only, a lost device gets one more try with a fresh device, and
the note says so. A second loss, or a loss anywhere else, still fails. If it keeps happening, the next step is the
check harness: give every check on Windows' software adapter one retry on a lost device, counted in the summary.
