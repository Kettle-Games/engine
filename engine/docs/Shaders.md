# Kettle's shaders

A material names its shader. Kettle draws the names below with its own shaders. Anything else draws with the lit shader
(Unity's URP/Standard names included), and Kettle logs `not yet:` once for a name it doesn't know.

A game with its own names maps them onto these in `shader-map.json`, in its project root. Its materials and scripts
then keep their names (`Kettle.Render.ShaderMap`, `Shader.Alias`):

```json
{"shaders": {"MyGame/Grass": "Kettle/Grass"}, "properties": {"_MyWind": "_Wind"}}
```

How this works:
- Properties are the material's values, read by name. Globals are set with `Shader.SetGlobal…` and read every frame.
- A property a material doesn't set takes the default in the code named beside it. Those defaults are the documented
  numbers: change them there and here together.
- Colours are sRGB on the material. Kettle makes them linear.

## Lit and flat
| Shader | What it draws | Properties | Globals |
|---|---|---|---|
| (any URP/Standard name), `Lit` | PBR: base colour and map, normal, metallic, smoothness, occlusion, emission | `_BaseColor`/`_Color`, `_BaseMap`/`_MainTex`, `_BumpMap`, `_Metallic`, `_Smoothness`, `_OcclusionMap`, `_EmissionColor`, … | the fog |
| `Kettle/Flat Lit` | stylised flat light: matte, faceted or smooth, the vertex shades, a wrapped sun, a tinted sunless side, wind sway (rigid meshes go through the foliage shader's flat mode); takes a surface detail | `_BaseColor`, `_BaseMap`, `_Brightness`, `_Faceted`, `_VertexColor`, `_EmissionColor`, `_Wrap`, `_WindSway`, `_WindHeight` | `_ShadowTint`, `_SunParams`, `_Wind` |
| `Kettle/Flat Terrain` (a terrain's material template) | a terrain's colour map × `_Brightness`, flat-lit, smooth or faceted; takes a surface detail | `_Brightness`, `_Faceted`, `_Wrap` | `_TerrainShape` (x ≥ 0.5: smooth) |

## Nature
| Shader | What it draws | Properties (SceneRenderer.*.cs) | Globals |
|---|---|---|---|
| `Kettle/Grass` | instanced grass tufts (Graphics.RenderMeshInstanced), with a mound, comb, swells, flutter, gust patches, bending round benders, thinning and fading with distance | `_GroundTex`, `_GroundRect`, `_RootShade`, `_TipShade`, `_TipTint`, `_Variation`, `_Wrap`, `_ShadeCurve`, `_BladeVariation`, `_Saturation`, `_Patch`, `_PatchTint`, `_PatchCoolTint`, `_Roundness`, `_Mound`, `_Comb`, `_TuftRadius`, `_Translucency`, `_WindScale`, `_Flutter`, `_PushAmount`, `_Fade`, `_Edge`, `_Thin`, `_GroundLook`, `_Wave`, `_LeanShade`, `_Sway` (Grass.cs) | `_Wind` (xy direction × strength, z gust phase, w gust size), `_GrassBenders` (xyz, w radius), `_GrassBenderCount` |
| `Kettle/Foliage` | leaf cards (keyword `_LEAVES`: a dab atlas cut out, swaying, pushed by benders' wakes) and bark (rigid but for the wind), in a lit pass and a shadow pass | `_BaseMap`, `_BaseColor`, `_Leaves`, `_LeafColor0`–`3`, `_LeafColorCount`, `_TreeVariety`, `_MarkColor`, `_MarkAmount`, `_Cutoff`, `_Billboard`, `_WindSway`, `_WindHeight`, `_Cull` (Foliage.cs) | `_Wind`, `_FoliagePush`, `_BenderWake`, `_GrassBenders`, `_GrassBenderMotion` |
| `Kettle/Water` | stylised water: body colour by depth, caustics, waves and glints, foam and rim at the shore, river flow along uv1, sky reflection | `_BodyColor`, `_BodyTint`, `_ShallowColor`, `_DeepColor`, `_TintDepth`, `_Murk`, `_Colour`, `_FoamColor`, `_Foam`, `_RimColor`, `_Rim`, `_Edge`, `_Waves`, `_WaveFar`, `_Glint`, `_GlintFar`, `_Sparkle`, `_SparkleMore`, `_Caustics`, `_Reflection`, `_Flow` (Water.cs) | the fog |

## Sky and air
| Shader | What it draws | Properties | Globals |
|---|---|---|---|
| `Kettle/Gradient Sky` (RenderSettings.skybox) | a gradient sky with sun, halo, clouds, moon and stars, under the atmosphere's haze | `_ZenithColor`, `_HorizonColor`, `_GroundColor`, `_SkyCurve`, `_GroundSharpness`, `_SunDirection`, `_SunColor`, `_SunSize`, `_SunHaloSize`, `_SunHaloStrength`, `_HorizonGlow`, `_Cloud*`, `_Exposure`, `_SkyVibrance`, `_SkyHaze`, `_Moon*`, `_Star*` (Sky.cs) | the atmosphere |
| (the atmosphere, every lit, flat, grass, foliage and water shader, and the sky: `Shaders/atmosphere.hlsli`) | capped distance fog in the colour of the sky behind, height fog, a sun halo | — | `_AtmosphereSun` (xyz to the sun, w horizon glow), `_AtmosphereSunColor` (rgb, a halo strength), `_AtmosphereHalo` (x degrees), `_HeightFog` (x density, y falloff, z ground y, w most hidden), `_AtmosphereSky` (x follow the sky, y curve, z vibrance, w haze), `_AtmosphereZenith` (rgb, a exposure), `_FogLimit` (x least visible). All zero: the scene's plain fog |
| `Kettle/Ground Fog` (one full-screen triangle, Graphics.RenderMesh) | ray-marched mist lying on the ground, lit, with wisps, over the opaque scene | `_FogHeightmap`, `_FogTerrainPos`, `_FogTerrainSize`, `_FogMistMap`, `_FogMistRect`, `_FogNoise`, `_FogNoiseSize`, `_FogSim`, `_FogSimWindow`, `_FogShape`, `_FogWisp`, `_FogAmounts`, `_FogColor`, `_FogLight`, `_FogLight2`, `_FogSoft`, `_FogExtent` (GroundFog.cs) | — |
| `Hidden/Kettle/Ground Fog Sim` (Graphics.Blit into two half-float render textures) | one step of the mist's small 2D fluid round the camera | `_SimWindow`, `_SimParams`, `_SimParams2`, `_SimParams3` (z: reset), `_SimWind`, `_Dist`, `_DistVel` | — |

## Lines and glows
| Shader | What it draws | Properties | Globals |
|---|---|---|---|
| `Kettle/Frosted Line` (a LineRenderer) | a wedge of frosted glass: an arc with round ends showing the blurred picture behind it, before the game's UI, no depth test | `_GlassArc` | `_FrostLook` (saturation, brightness, opacity, grain), `_FrostRim`, `_FrostShape`, `_FrostLine`, `_FrostUnder`; all zero: the defaults in GlassLines.cs |
| `Kettle/Overlay Line` | an unlit see-through line in its colour × `_Color`, over the scene | `_Color` | — |
| `Kettle/Additive Line` | an unlit additive line, its colour weighted by its alpha, both sides | `_Color` | — |
| `Kettle/Rim Glow` (a material appended past a renderer's sub-meshes) | the mesh drawn again as a soft additive wash and a rim brightening toward the silhouette | `_Color`, `_Power`, `_Intensity`, `_Base` | — |

## Surface details
A game can change the colour and normal of a surface inside `Kettle/Flat Lit` or `Kettle/Flat Terrain` with HLSL of its
own: a surface detail. Each is two files in its project, `shaders/details/NAME.hlsli` and `NAME.json`. Meadow's tiles
(`shaders/details/Tiles` in Meadow, Kettle-Games/engine-meadow) are the example. Bards' roads and masonry (`shaders/details` in Bards' port, Kettle-Games/bards-kettle) are
the fuller ones.

**The HLSL** defines one function, which Kettle calls where the surface's colour and normal are known and before
they're lit:

```hlsl
void Detail(inout DetailSurface s)
```

`DetailSurface` (`modules/Render/Kettle.Render/Shaders/surface.hlsli`) has these fields:
- **In and out:** `albedo` (linear), `normal` (world, unit) and `sun` (how much sun reaches the pixel; Flat Lit uses
  it).
- **In:**
  - `position`, `view` (toward the eye) and `light` (toward the sun);
  - `tangent` and `bitangent` along uv0 (from screen derivatives);
  - `uv` (uv0);
  - `splatUV` and `splatScale` (Flat Terrain: the layer's uv and tiling).

The detail reads its values as `DetailValue[0]` to `DetailValue[31]`, which are float4 at (b2, space3). Its textures
are `DetailMap0` to `3`, with samplers `DetailSampler0` to `3`. It can also use what lit.hlsli declares, such as
`CameraPosition`, `SunDirection`, `BaseColorMap` and `PI`.

**The JSON** says which shader the detail extends, what switches it on, and what fills its values and textures:

```json
{
  "extends": "Kettle/Flat Lit",
  "on": {"keyword": "_TILES_ON", "float": "_Tiles"},
  "defaults": {"_TileSize": [0.5, 0.5, 0, 0], "_GroutColor": [0.35, 0.33, 0.3, 1]},
  "values": [["_TileSize.xy", "_GroutWidth", "_TileVariation"], ["_GroutColor.rgb linear", 1]],
  "textures": [{"name": "_TileMask", "data": true}]
}
```

- **`on`:**
  - A material keyword, or a material float greater than 0.5, switches it on for that material.
  - `{"global": "_Name", "component": "x"}` switches it on for every surface on that shader while the global's
    component is greater than 0.
  - It is on only while every texture it names is set. The first detail that's on wins.
- **`values`:** one array per float4, each entry a number or a property.
  - A property takes an optional swizzle (`.x`…`.w` or `.r`…`.a`, up to four components; `.x` when none is given).
  - `linear` after a property turns its sRGB colour into linear.
  - A material's detail reads the material's properties, falling back to `defaults`. A global's detail reads globals.
    `global:` before a name reads the global in either.
- **`textures`:** up to four, in order. `"data": true` means linear data on a clamped sampler, otherwise it's a
  colour on the material's sampler.

**How it's built.** The pipeline cooks one variant of the extended program per detail: `foliage+NAME` or
`terrain+NAME`, with `KETTLE_DETAIL` defined and the detail in place of `kettle-detail.hlsli`. This happens in the
build (`content/shaders`) and in the editor (the content cache). A detail in this repository keeps its SPIR-V in
`shaders/details/spirv/` for Macs, which can't run DXC; `kettle shaders` writes it and the `shaders` check holds it.
The renderer reads the .json files from the project when it first draws a Flat Lit or Flat Terrain surface. It
resolves their ids once and gathers each draw's values without allocating.
