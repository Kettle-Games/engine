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
  (material, property block, camera, layer, shadows): drawn by every render of that game frame, then dropped. Instances
  are drawn one by one (no GPU instancing yet). `render-graphics`.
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
- `Graphics.RenderMeshInstanced` draws each instance as its own draw; per-parameter override flags of volume effects
  aren't kept (an active effect overrides all its settings); `TextureCurve` has no colour-curves effect behind it.
