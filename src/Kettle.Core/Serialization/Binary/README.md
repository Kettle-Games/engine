# Kettle.Serialization.Binary

Reads Unity **binary** serialized files (format 14..22; Bards' editor-saved terrain assets are
format 22, Unity 6000.3.19f1, little-endian, with TypeTrees). Written from the publicly documented
layout of the format (as described by open-source readers such as UnityPy and AssetStudio, both
MIT); no code was copied. `CommonStrings.cs` reproduces Unity's built-in TypeTree string table.

```csharp
using var f = SerializedFileReader.Open(path);           // header + metadata only
foreach (var o in f.Objects) ...                           // PathID, ClassID, TypeName, ByteStart, ByteSize
var td = f.ReadObject(f.FindFirst("TerrainData").Value.PathID);
short[] h = td["m_Heightmap"]["m_Heights"].AsInt16Array(); // one span copy
var (fileID, pathID) = td["m_SplatDatabase"]["m_AlphaTextures"][0].AsPPtr();
```

`BinaryNode` kinds: `Primitive` (`Value`, `AsInt/AsFloat/...`), `String`, `Struct` (`node["field"]`,
a missing field returns a node with `IsMissing`), `Array` (`node[i]`), `PrimitiveArray` / `Bytes`
(`Data`: `byte[]`, `short[]`, `float[]` …, `As<T>()` reinterprets same-size types). PPtrs are structs
with `m_FileID` (0 = this file, n = `Externals[n-1]`, whose `Guid` matches the `.meta` guid) and
`m_PathID` (the object's local ID). Fields with meta flag `0x4000` align the stream to 4 bytes.
`projects/bards/tools/BinaryAssetCheck` dumps the Bards terrain files and checks every object reads exactly its
`ByteSize`.

## TerrainData (class 156)

| Field | Meaning |
|---|---|
| `m_Heightmap.m_Resolution` | samples per side (2049 for the Overworld; 1025 for the two "New Terrain" assets) |
| `m_Heightmap.m_Scale` | `(size.x/(res-1), size.y, size.z/(res-1))` — Overworld `(1.171875, 500, 1.171875)` → size 2400 × 500 × 2400 |
| `m_Heightmap.m_Heights` | `vector<SInt16>`, `res*res`, row-major **row = z, column = x** (Unity's `heights[y, x]`) |
| `m_Heightmap.m_Holes` | `(res-1)^2` bytes, one per quad, same row = z layout; 0 = hole, 255 = solid (Overworld: 3585 holes) |
| `m_Heightmap.m_MinMaxPatchHeights`, `m_PrecomputedError`, `m_HolesLOD`, `m_Levels` | LOD quadtree data (normalised 0..1 min/max per patch); can be recomputed |
| `m_SplatDatabase.m_TerrainLayers` | PPtr<TerrainLayer>, external (Overworld: `Assets/World/Generated/Ground.terrainlayer`) |
| `m_SplatDatabase.m_AlphaTextures` | PPtr<Texture2D> in the same file (Overworld: "SplatAlpha 0", 16×16 RGBA32, all layer 0) |
| `m_SplatDatabase.m_AlphamapResolution`, `m_BaseMapResolution` | 16 and 1024 for the Overworld |
| `m_DetailDatabase` | detail patches/prototypes, tree prototypes and instances, waving grass — all empty in Bards (it scatters its own props) |

### Heights → world

```
worldY = terrain.position.y + heights[z * res + x] / 32766f * m_Scale.y
worldX = terrain.position.x + x * m_Scale.x,  worldZ = terrain.position.z + z * m_Scale.z
```

Verified against the data:

- **Divisor 32766** (not 32767/32768): `m_MinMaxPatchHeights × 32766` lands on integers (max error
  0.001) and equals the int16 min/max (2167, 32190); the other divisors are off by up to 0.5.
  `New Terrain` reaches exactly 32766 = its full height.
- **Row = z**: `Assets/World/Overworld.json` puts the mountain Howl north (bearing 0, +z) at
  410 m above a 40 m field and the canyon Calling east. Read as row = z, 70% of the way north is
  477 m and east is 118 m; transposed it would be the other way round. The centre (the castle at the
  world origin, field 40 + hub hill 6) samples 3014 → 46.0 m.
- `Assets/Overworld.unity` places the terrain at (-1200, 0, -1200) with this TerrainData (guid
  `9e7d4b79819068a4ea4777bd1dcf84c7`, fileID 15600000 = the TerrainData's pathID), and
  `OpenWorldSetup.cs` sets `size = (plan.size, plan.maxHeight, plan.size)` = (2400, 500, 2400) with
  `heightmapResolution` 2049 and normalised heights `h / maxHeight`, matching `m_Scale`.
