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
| `Kettle/Flat Lit` | stylised flat light: matte, faceted or smooth, the vertex shades, a wrapped sun, a tinted sunless side, wind sway (rigid meshes go through the foliage shader's flat mode) | `_BaseColor`, `_BaseMap`, `_Brightness`, `_Faceted`, `_VertexColor`, `_EmissionColor`, `_Wrap`, `_WindSway`, `_WindHeight` | `_ShadowTint`, `_SunParams`, `_Wind` |
| `Kettle/Flat Terrain` (a terrain's material template) | a terrain's colour map × `_Brightness`, flat-lit, smooth or faceted | `_Brightness`, `_Faceted`, `_Wrap` | `_TerrainShape` (x ≥ 0.5: smooth), `_GroundDetail` and the road globals below (moving out, see the note at the end) |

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

## Moving out
The terrain's road and paving detail (`_GroundDetail`, `_RoadMask`, `_RoadMaskInfo`, `_TerrainRect`, `_GroundTone`,
`_GroundSpeck`, `_RoadEdge`, `_RoadRuts`, `_Stone0`/`1`, `_StoneWear`, `_Moss`, `_RoadDirtColor`, `_RoadStoneColor`,
`_MossColor`, `_StoneTint`, `_JointColor`, `_StoneGap`) belongs to one game. So does Flat Lit's masonry (`_Masonry`,
`_MASONRY_ON`, `_Block*`, `_Mortar*`, `_Joint*`). Both move to that game's own custom shaders once Kettle has a
custom-shader API. Until then they work as listed.
