# Terrain editor — design (first draft, for the user to try and redirect)

Written 2026-12-17 from research into what people dislike about Unity's terrain tools, and what
Unreal, World Machine / Gaea, Gaia / MapMagic and VR sculpting tools (Medium) do instead. The user
will try it and give detailed direction; treat everything here as a starting point.

## What's wrong with Unity's terrain (the research)

| Problem | What people hit | Source |
|---|---|---|
| **Destructive** | Every stroke is baked into the heightmap. No layers; to change an early decision you repaint. Lowering the resolution loses detail for good ("by design"). | Unity issue tracker (lost detail); Unreal's edit layers exist because of this |
| **Undo is broken on big terrains** | `Undo.RecordObject` copies whole height arrays: slow ("Won't Fix"), "action is too large, clearing undo buffer", undo silently failing on some tiles of multi-tile terrains | Unity issue tracker, forums |
| **Lag** | Scene view lags with large brushes and near the border between two tiles | Unity issue tracker |
| **Tiles and seams** | Neighbouring tiles seam after resampling; old terrains ignore neighbours when sculpting ("Won't Fix") | Unity issue tracker |
| **Height cap** | Each tile has a maximum height; mountains flatten at the top | Unity manual |
| **No roads or rivers** | No built-in way to flatten or carve along a spline; everyone buys Spline Stamper, Wayshaper or writes their own | Unity docs, Asset Store, forums |
| **Weak texturing** | Blending "okay, not great", slow with many layers; people replace it with MicroSplat | Asset Store reviews, tutorials |
| **Procedural and hand-made don't mix** | Generate in Gaia / MapMagic / World Machine, then hand-edit — and regenerating throws the hand edits away | Unity & Unreal forums |
| **Clunky tooling** | Tools split between built-in and an optional package; hotkeys inconsistent ("Won't Fix"); brush drifting off the cursor after undo; switching tools awkward | forums, issue tracker |
| **Its trees and grass bypass custom shaders** | (Bards already works around this with ScatterField and GrassField) | CLAUDE.md |
| **Heightfield only** | No overhangs or caves; Unity points at holes plus rock meshes | Unity manual |

## Principles for ours

1. **Nothing is destructive.** The terrain is *the plan* (`Overworld.json`, run by Bards' own
   generator) plus **ordered layers of strokes**. A stroke is vector data — tool, path samples,
   radius, strength, falloff, pressure — not pixels. Layers can be hidden, reordered, faded,
   renamed; any old stroke can be selected and changed or deleted. Regenerating the base never
   loses hand work. Strokes re-rasterise at any resolution, so resolution is never a one-way door.
2. **Instant.** Brushes run on the GPU and touch only the tiles under them; collision for the
   touched area rebuilds asynchronously; the maps derived from the ground (ground colour, grass,
   mist, road mask, shore distances) re-bake only the touched rectangle. Target: a stroke step in
   under 4 ms on the whole 2400 m world (≈ 2049² samples at Bards' 1.17 m).
3. **Undo is free.** Undo pops a stroke; redo pushes it back. Unlimited, persistent across
   restarts (the stroke list *is* the history).
4. **One terrain, no tiles to manage.** Tiles exist only inside the engine; seams can't happen;
   heights are floats with no cap.
5. **Say what you mean, let the generator do the work.** Besides raw brushes, *semantic* tools
   edit the plan: drag the canyon's handle (its bearing and distance change in the JSON), place a
   lake (a basin Bards' `CarveBasins` shapes with shelf, banks and level), draw a river (Bards'
   river tracer and channel carver), draw a road (routed and graded by Bards' own road router).
6. **Live, then settled.** A brush shows instantly on the current ground. In the background the
   generator re-runs what depends on it (roads re-route over a sculpted hill, rivers re-carve, props
   re-scatter) and the settled result swaps in when ready.
7. **Same tools, any input.** Every tool takes a ray or a 3D pose plus pressure and buttons, so the
   desktop (mouse, pen pressure via SDL3's pen API) and VR (controllers, hands) share all of it.
8. **Text files only in git.** Strokes and placements in `Overworld.edits.json` (diffable,
   mergeable); generated pixels are never committed.

## Where strokes apply in Bards' pipeline

Bards' `WorldGenerator` runs: field + roll noise → early shapes → **roads routed** → roads graded
→ late shapes (moat) → placements → pads → paint → cave holes → scatter. Each edit layer has a
**stage**:
- **Landform** (after the early shapes, before roads): sculpted hills and valleys — roads route
  over them and rivers trace through them. The default for sculpting.
- **Finish** (after everything): small touch-ups that must not move roads.
- **Paint** and **Scatter** layers apply at their own steps.

## Tools

**Sculpt:** raise / lower (pressure = strength), smooth (detail-keeping), flatten (to the height
picked at stroke start, or to a plane through three points), terrace, roughen (noise at a chosen
scale), sharpen / pinch ridges, relax, **grab** (take a patch of ground and pull it — Medium's
move tool for terrain), clone (copy a patch elsewhere), erode (hydraulic and thermal, local, on
the GPU).

**Stamps** from Bards' own region shapes: mountain, ridge, mesa / butte, crater, knoll, ravine,
gorge — dropped, scaled, turned and still editable as a stamp afterwards.

**Lines** (drawn as a path, editable as a spline afterwards): road (graded with Bards' cut-and-fill
rules and `maxGrade`, red where too steep), river (carved channel with banks and bars), trail,
ridge line, cliff line, wall.

**Plan handles:** each region, site, muse, lake and spawn shows a handle; drag it and the plan's
JSON updates; resize ellipse regions; edit a place's knobs in a panel.

**Paint:** ground layers (Grass, Meadow, Dirt, Mud, Mossy Stone…) as strokes; grass and flora
follow automatically through the re-bake.

**Scatter:** a brush with a species set from World Props (density, scale range, respects slope
and water); either a *rule area* (regenerable, procedural) or *pinned* instances; erase brush.

**Views:** brush preview as a decal with a ghost of the result before you let go; overlays for
slope, height bands, contours, water level, road grades; Bards' WorldPreview warnings
(embankments, steep pads, rivers too close to roads) live in the editor.

**Switching tools:** one tool wheel — Bards' own radial menus — on the desktop and in VR, with
the same hotkeys everywhere.

## VR (M10)

- **Scale:** grab the world with both hands to move, turn and scale it — a tabletop for big
  strokes, full size to stand in it.
- **Direct sculpting:** with hands or controllers, push into the ground to lower it, pull up to
  raise it; brush size on the thumbstick; pressure from the trigger's travel; haptics on contact.
- **Ray sculpting** for things out of reach; tool wheel on the off hand; panels on the wrist.
- **Drawing lines** by tracing them in the air above the ground.

## Later

Co-editing over the network (strokes are small data); climb-tier reachability overlay (the
planned `climb.tiers`); overhangs and caves as mesh or SDF pieces sitting on the heightfield (the
heightfield itself stays a heightfield).

## Where the code lives

`src/Kettle.World` (no Unity types, no other engine module): the stroke data (`TerrainStroke`, layers, the edit file),
`TerrainEditJson` (the file: camelCase JSON, a stroke's dabs on one line as `[x, z, pressure]`, plus `dx, dz` for a
Grab pull) and `HeightRaster` (every height tool's maths over a plain grid of heights, used by the live terrain, the
brush ghost and a world regenerator). A project tells the tools its files in `kettle.project.json`:

```json
"world": {
  "edits": "Assets/World/Overworld.edits.json",
  "palette": "Assets/World/Overworld.json"
}
```

(`edits` defaults to `Assets/Terrain.edits.json`; without `palette` the paint tool has three plain colours.) What else
a game keeps on its ground is plugged in by the game, not named here: scatter (trees, rocks, grass) as an `IScatterSet`
in `ScatterSets.Providers`, and masks that paint should clear (a road mask, say) as `TerrainSculptor.PaintLinks`. The
binding to the compatibility layer's `Terrain` (the sculptor, the brush, overlays, scatter and props riding the ground)
stays in `src/UnityCompat/Editing/Terrain`.

### Terrains a project owns

Any `Terrain` with a `TerrainData` can be sculpted: Unity's binary TerrainData (`TerrainImporter`), one a game builds
in code, or a **Kettle terrain asset** (`TerrainAssets`): a small TerrainData document a project authors or the editor
makes with `new-terrain <name> [size] [height] [resolution] [at <point>]` (the command bar, agents, edit scripts). It
writes `Assets/Terrain/<name>.asset` and an object with Terrain and TerrainCollider centred on the point:

```json
{ "$id": 15600000, "$type": "TerrainData", "m_Name": "Hills", "heightmapResolution": 257,
  "size": {"x": 200, "y": 60, "z": 200}, "baseHeight": 0, "heights": "Hills.r16",
  "terrainLayers": ["guid:fileId", "guid:fileId"], "alphamaps": "Hills.splat.png" }
```

The asset holds where the ground starts (flat at `baseHeight`, or a 16-bit raw heightmap named by `heights`, row = z)
and, optionally, its layers (TerrainLayer assets, `.terrainlayer` documents or Unity's) with a splat image
(`alphamaps`: square RGBA = layers 0..3, seen from above with +z up), the formats terrain tools export. The sculpting is
strokes in the edits file, applied on top, so sculpting never rewrites the asset. A terrain without a material draws
with Kettle's terrain shader (`Universal Render Pipeline/Terrain/Lit`, `src/Kettle.Shaders/Builtin/TerrainLit.shader`):
up to four layers blended by the splat map, or with no layers grass on the flats and rock on the slopes. Layer normal
maps, more than four layers and a brush that paints layers are not yet. Checks: `tools/check-engine.ps1 -Only terrain-new` and `-Only terrain-layers` (no game
needed) and, for Bards' generated world, `projects/bards/tools/check-world.ps1` (WORLD OK).

## Milestones

- **T1** Stroke layer format + GPU heightfield with partial updates; raise / lower / smooth /
  flatten on the desktop; undo/redo; save and reload `Overworld.edits.json`.
- **T2** Partial re-bake of ground colour, grass, mist and collision; brush ghost preview; overlays.
- **T3** Background regeneration (roads, rivers, scatter re-run and swap in).
- **T4** Plan handles (drag regions, sites, muses; edit knobs) writing `Overworld.json`.
- **T5** Lines (road, river, trail, ridge, cliff), stamps, paint and scatter brushes.
- **T6** VR: scaling the world, direct and ray sculpting, tool wheel, haptics.

## For the user to try first

Raise a hill and walk up it; draw a road over it and watch it grade; move the canyon by its handle;
undo all of it. Then say what feels wrong: brush feel, sizes, speed, what's missing.

Sources: Unity issue tracker (undo, lag, seams, lost detail, hotkeys), Unity manual (height cap,
holes), Unity forums, Asset Store pages (MicroSplat, Spline Stamper, Wayshaper, Gaia), Epic's
Landscape Edit Layers docs, Unreal forums on World Machine / Gaea, Meta's "Medium Under The Hood:
the Move Tool".
