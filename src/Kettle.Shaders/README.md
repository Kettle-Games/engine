# Kettle.Shaders

Reads Unity `.shader` files (ShaderLab + HLSL/CG), compiles each pass variant with DXC to DXIL
(shader model 6.0, HLSL 2021) laid out for SDL3 GPU's D3D12 binding rules, and reflects what the
renderer has to bind. The URP / UnityCG headers Bards includes are replaced by our own,
written from scratch, in `Include/` (copied next to the program as `ShaderInclude/`).

## Public API (namespace `Kettle.Shaders`)

```csharp
ShaderAsset ShaderLab.ParseFile(string path);              // also ShaderLab.Parse(text, path)
// ShaderAsset: Name, Path, Properties, SubShaders, Fallback, CustomEditor, Dependencies,
//              Warnings, FindProperty(name), FindPass(name)
// SubShader:   Tags, Lod, State (RenderState), Passes
// ShaderPass:  Name, Tags, LightMode, State, UsePass, IsGrabPass, Kind (Hlsl/Cg), VertexEntry,
//              FragmentEntry, Target, KeywordGroups, OtherPragmas, Unsupported (reason or null),
//              HasProgram
// RenderState: Cull, ZWrite, ZTest, ZClip, Blend*, BlendOp*, ColorMask, Offset*, AlphaToMask,
//              Stencil; values may be "[_Property]" references:
//              subShader.State.Over(pass.State).Resolve(name => material float or null)
//              -> ResolvedRenderState (Unity enum values: CullMode, CompareFunction, BlendMode...)

using var compiler = new ShaderCompiler(new ShaderCompilerOptions {
    ProjectRoot = @"C:\Projects\bards",         // for #include "Assets/..."
    // IncludeDirectory = <exe dir>/ShaderInclude, CacheDirectory = <dir of Kettle.sln>/.cache/shaders,
    // UseCache = true, KeepSource = false (true writes the rewritten HLSL to <cache>/source)
});
List<string> ShaderCompiler.SelectKeywords(ShaderPass pass, ICollection<string> enabled, ShaderStage stage);
CompiledVariant compiler.Compile(ShaderAsset shader, ShaderPass pass, IEnumerable<string> enabledKeywords);
// throws ShaderCompileException { Shader, Pass, Stage, Errors } on failure. Thread-safe.

CompiledVariant: byte[] VertexDxil, FragmentDxil; StageReflection Vertex, Fragment;
                 string VsEntry, PsEntry; string[] Keywords; string Warnings; bool FromCache;
                 bool UsesInstanceStream; double CompileMilliseconds
StageReflection: List<UniformBufferInfo> UniformBuffers; List<TextureBinding> Textures;
                 List<VertexInputInfo> VertexInputs (vertex only); NumSamplers, NumUniformBuffers,
                 NumStorageTextures (0), NumStorageBuffers (0); FindBuffer(name), FindTexture(name); Summary()
UniformBufferInfo: Name, Slot, Size, Variables { Name, Offset, Size, Class, Type, Rows, Columns, Elements }
TextureBinding:  Name, Slot, Dimension, IsShadow, IsDummy, SamplerName, Filter, Wrap
VertexInputInfo: Location, Components, Used
```

Keyword choice: for each `multi_compile` / `shader_feature` group of the pass (stage-specific
groups only for their stage) the first alternative in `enabled` is defined, otherwise none.
`multi_compile_instancing` = `_ INSTANCING_ON`, `multi_compile_fog` = `_ FOG_LINEAR FOG_EXP FOG_EXP2`.
`SHADER_STAGE_VERTEX` / `SHADER_STAGE_FRAGMENT` are defined per stage. Surface shaders
(`#pragma surface`) come back as a pass with `Unsupported` set.

## Bindings (SDL3 GPU, D3D12)

| Stage    | Textures + samplers               | Uniform buffers       |
|----------|-----------------------------------|-----------------------|
| vertex   | `t[n]` + `s[n]`, space0           | `b[n]`, space1        |
| fragment | `t[n]` + `s[n]`, space2           | `b[n]`, space3        |

- Every texture gets its own sampler at the same slot number (`TextureBinding.Slot`); slots are
  contiguous from 0. A texture's sampler is the one the shader samples it with
  (`SamplerName`): `sampler_X` names follow texture X's import settings; inline names such as
  `sampler_point_clamp`, `my_linear_repeat_sampler` are reported as `Filter`/`Wrap` overrides.
- A sampler the shader uses without a known texture gets a slot of its own with `IsDummy = true`:
  bind any texture there (e.g. 1x1 white) with that sampler.
- `IsShadow`: bind a **comparison sampler, compare op GREATER_OR_EQUAL** (reversed Z), linear filter,
  clamp. The shadow map is `_MainLightShadowmapTexture`.
- Uniform buffers (at most 4 per stage; numbered contiguously, only the used ones are present):
  - `KettleFrame` — per camera/frame (names below).
  - `UnityPerDraw` — per object; absent when `INSTANCING_ON` (matrices come from the instance stream).
  - `UnityPerMaterial` — the shader's own `CBUFFER_START(UnityPerMaterial)`; layout from reflection.
  - `KettleGlobals` — every loose global uniform of the shader (Bards' `_Bards*` globals,
    `_LightDirection`, TMP's material floats...), in declaration order; fill by variable name from
    material values then `Shader.SetGlobal*` values. Rarely split as `KettleGlobals1`.
- Variable offsets/sizes come from reflection; HLSL packing (16-byte rows, float3 + float packs).

## Vertex layout

Shader semantics are remapped so the vertex buffer locations are fixed:

| Location | Content        | Format  |
|----------|----------------|---------|
| 0..3     | uv0..uv3       | float4  |
| 4        | POSITION       | float3  |
| 5        | NORMAL         | float3  |
| 6        | TANGENT        | float4  |
| 7        | COLOR          | float4  |
| 8..11    | instance stream (slot 1, per-instance, stride 64): `unity_ObjectToWorld` columns 0..3 | float4 each |

`VertexInputs` lists the locations the variant declares (`Used` = read). The instance stream is
present only when `INSTANCING_ON` was selected (`UsesInstanceStream`); `unity_WorldToObject` is
computed in the shader from it (affine inverse). Copy `Matrix4x4` storage (column-major) straight
in: 4 float4 per instance = the 4 columns. Entry points: `VsEntry` is always `kettle_vertex`
(a wrapper doing the remap), `PsEntry` the shader's fragment function.

**Instanced stereo variant** (`ShaderCompiler.Compile(..., stereo: true)`, defines
`UNITY_STEREO_INSTANCING_ENABLED`): one draw renders both eyes into a double-wide target (left eye
in the left half). Draw with twice the instances; the eye is `SV_InstanceID & 1` (Unity's convention), and
since the instance stream still steps once per instance it must hold each instance twice in a row
(a0 a0 a1 a1 ...; single-view passes read the same buffer with stride 128). `kettle_vertex` sets `kettle_StereoEye`, runs the
shader's vertex function (which sees `unity_MatrixV/P/VP...` and `_WorldSpaceCameraPos` of its eye,
from the `kettle_Stereo*[2]` arrays in KettleFrame), moves clip x into the eye's half
(`x/2 -/+ w/2`) and clips at the middle with `SV_ClipDistance0`. The eye goes to the pixel shader as
a flat `KETTLE_STEREO_EYE` varying, first in both signatures so it lands in the same register (the
compiler checks the linkage by reflection). `PsEntry` is then `kettle_fragment`, which sets the eye
and moves `SV_Position` back into the eye's own pixels. Shaders see one eye throughout; only
`_CameraDepthTexture`/`_CameraOpaqueTexture` hold both eyes, read through `SampleSceneDepth` etc.
(`KETTLE_STEREO_SCREEN_UV`, `KETTLE_STEREO_PIXEL`). A shader that reads `SV_InstanceID` itself has no
stereo variant (compile error), and the renderer draws it once per eye.

## Matrices and conventions

- Matrices are uploaded as `System.Numerics`/Unity `Matrix4x4` **column-major storage**, untransposed
  (Unity's `m00, m10, m20, m30, m01...`); the HLSL uses default column_major packing, `mul(M, v)`.
- D3D-native, no Y flips anywhere: clip-space +Y is up, textures are stored top row first,
  `UNITY_UV_STARTS_AT_TOP 1`, screen UVs (`ComputeScreenPos`, `GetNormalizedScreenSpaceUV`) have a
  top-left origin, `_ProjectionParams.x = -1`.
- **Reversed Z**: `UNITY_REVERSED_Z 1`, near = 1, far = 0. `unity_MatrixP` must be a reversed-Z
  D3D projection; clear depth to 0; the renderer swaps ShaderLab ZTest Less/LEqual ↔ Greater/GEqual.
- Blit (`Core/Runtime/Utilities/Blit.hlsl`): full-screen triangle from `SV_VertexID` (draw 3
  vertices, no buffer); `texcoord = uv * _BlitScaleBias.xy + _BlitScaleBias.zw` (top-left origin;
  set (1,1,0,0)). `_BlitTexture` + `sampler_LinearClamp`, `_BlitMipLevel`.
  `vert_img` (UnityCG) takes position + uv0 from a quad mesh.

## Globals in `KettleFrame`

`unity_MatrixV, unity_MatrixInvV, unity_MatrixP, unity_MatrixInvP, unity_MatrixVP, unity_MatrixInvVP`,
`_WorldSpaceCameraPos` (float3), `_ProjectionParams` (-1, near, far, 1/far), `_ScreenParams`
(w, h, 1+1/w, 1+1/h), `_ScaledScreenParams` (same), `_ZBufferParams` (reversed Z:
x = far/near - 1, y = 1, z = x/far, w = 1/far), `unity_OrthoParams`, `_Time` (t/20, t, 2t, 3t),
`_SinTime`, `_CosTime`, `unity_DeltaTime`, `unity_FogColor`, `unity_FogParams`
(density/sqrt(ln2), density/ln2, -1/(end-start), end/(end-start)), `_MainLightPosition` (direction
toward the sun, w = 0), `_MainLightColor`, `_AdditionalLightsCount` (x, max 8),
`_AdditionalLightsPosition/Color/Attenuation/SpotDir[8]` (URP meanings), `unity_SHAr..unity_SHC`,
`_GlossyEnvironmentColor`, `_MainLightWorldToShadow[5]` (world → shadow-atlas UV (top-left) and
reversed-Z depth, per cascade), `_CascadeShadowSplitSpheres0..3` (xyz centre),
`_CascadeShadowSplitSphereRadii` (radii **squared**), `_MainLightShadowParams` (x = strength,
y = soft), `_MainLightShadowmapSize` (1/w, 1/h, w, h), `_ShadowBias` (x depth, y normal; URP signs).

`UnityPerDraw`: `unity_ObjectToWorld, unity_WorldToObject, unity_LODFade, unity_WorldTransformParams`
(w = -1 if mirrored), `unity_RenderingLayer`.

Renderer keywords the includes understand: `_MAIN_LIGHT_SHADOWS`, `_MAIN_LIGHT_SHADOWS_CASCADE`,
`_SHADOWS_SOFT` (+ `_LOW/_MEDIUM/_HIGH`), `_ADDITIONAL_LIGHTS(_VERTEX)`, `FOG_LINEAR/EXP/EXP2`,
`INSTANCING_ON`. Textures they declare: `_MainLightShadowmapTexture`, `_CameraDepthTexture`,
`_CameraOpaqueTexture`, `_BlitTexture`.

## Built-in shaders (`Builtin/`, copied next to the program as `ShaderBuiltin/`)

Our own stand-ins for the shaders Unity ships, with Unity's names, property names and material
keywords (no Unity source used): `Universal Render Pipeline/Lit`, `Standard` (same lighting, Standard's
property names), `Universal Render Pipeline/Unlit`, `Universal Render Pipeline/Particles/Unlit`,
`Sprites/Default`, `UI/Default`, `Skybox/Procedural`, `Hidden/InternalErrorShader`. Lit lighting is
`Builtin/KettleLit.hlsl` (GGX + Lambert, main light + cascades, additional lights, SH ambient, fog).

```csharp
ShaderAsset BuiltinShaderLibrary.Find("Universal Render Pipeline/Lit");   // by Unity name (+ a few aliases)
ShaderAsset BuiltinShaderLibrary.ForGuid(guid);                         // URP package shader GUIDs
ShaderAsset BuiltinShaderLibrary.ForBuiltinShader(fileId);              // guid 0000000000000000f000000000000000
ShaderAsset BuiltinShaderLibrary.ForBuiltinMaterial(fileId);            // Default-Material, Default-Skybox, Sprites-Default
ShaderAsset BuiltinShaderLibrary.ForReference(guid, fileId);            // any m_Shader reference
ShaderAsset BuiltinShaderLibrary.ErrorShader; IEnumerable<string> Names; string Directory;
```

`dotnet run --project projects/bards/tools/ShaderCheck -- --builtin` compiles every pass of them (swept, plus all
material features on) and checks the lookups; `tools/BuiltinShaderPreview` renders them.

## Cache

`<engine root>/.cache/shaders/<sha256>.bin`, keyed by compiler version, profile, entry points and
the preprocessed source of both stages (so any include change invalidates). `projects/bards/tools/ShaderCheck`
compiles every pass of every Bards shader: `dotnet run --project projects/bards/tools/ShaderCheck [-- --sweep]`.
