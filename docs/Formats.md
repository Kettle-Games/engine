# Kettle file formats

What `tools/Convert` writes when a project leaves Unity (PLAN.md, M11), and what `src/Kettle.Core/Formats`
reads back. Version 1.

The goal: files a person can read and diff, holding the same data as Unity's, so the engine's loaders keep
working unchanged. The readers rebuild exactly the in-memory model that the Unity readers produce:
`UnityYamlFile` / `UnityYamlDocument` / `YamlNode`, with the same type names, field names, field order,
values and file IDs. `tools/Convert --verify` checks this field by field against the original files. Over
Bards it finds 0 mismatches in 10,530 objects.

## What happens to each file

| Unity file | Kettle |
|---|---|
| `.unity`, `.prefab`, native `.asset` / `.mat` / `.physicMaterial` / `.terrainlayer` / ... (YAML) | the same path and name, content replaced by a Kettle JSON document (below) |
| TMP font asset (`.asset` with an embedded atlas texture) | Kettle JSON (glyph tables and face info as plain fields) plus the atlas as a PNG next to it |
| `.meta` files | one index, `kettle.assets.json`, at the project root (asset IDs and the import settings that matter) |
| `ProjectSettings/*.asset` the engine reads | one file, `kettle.project.json`, at the project root |
| `.inputactions`, `.shader`, `.hlsl`, `.cs`, `.json`, PNG, WAV, SF2, MIDI, FBX, ... | kept as they are |
| binary native assets (Bards' `TerrainData`) | kept as they are (the engine's binary reader still loads them) |
| `Library/`, `Temp/`, `Logs/`, `obj/`, `UserSettings/`, `Packages/manifest.json`, `packages-lock.json`, generated `.csproj` | listed for deletion |
| Unity package data the project uses (URP's default materials, default volume profile) | copied into the project at the same `Packages/<name>/...` path, converted |

**File names and extensions stay as they are.** A converted scene is still `Overworld.unity`. Code and data
find assets by path: `Resources.Load`, build scene lists, `AssetDatabase` paths in Bards' editor tools. Every
Kettle reader sniffs the content, not the extension: a Kettle file starts with `{` and its first member is
`"kettle"`. Unity files and Kettle files can therefore sit side by side, and a half-converted project still
loads. Renaming extensions (`.scene.json` etc.) can be a later, separate pass.

## Documents: scenes, prefabs, assets

```json
{
  "kettle": "scene",            // "scene" | "prefab" | "asset"
  "version": 1,
  "objects": [
    {
      "$id": 761348718,          // the object's file ID (Unity's &anchor)
      "$type": "Transform",      // the YAML type name
      "m_GameObject": "#761348716",
      "m_LocalRotation": {"x": 0, "y": 0, "z": 0, "w": 1},
      "m_Children": [],
      "m_Father": "#144493535"
    }
  ]
}
```

- `objects` keep Unity's document order. Fields keep their order and their Unity names.
- `$id` is the file ID. `$type` is the YAML type name. The class ID comes from that name (Unity's public
  "YAML class ID reference"). `$class` appears only when the ID differs or the name isn't in the table.
- `$stripped: true` marks Unity's stripped stand-ins for objects inside prefab instances.
- `$script` is informational only: the script's class name, written when Unity left
  `m_EditorClassIdentifier` empty. Readers ignore it.
- `$value` holds a document whose body is not a mapping (rare).
- Any key that starts with `$` belongs to the format. Unity field names never start with `$`.

### Values

- **Numbers** are written with Unity's exact text (`0.1`, `-88.90332`, `1e-05`). Readers must keep the text,
  not the parsed double. The Kettle reader does this, so `0.50` stays `0.50`.
- **Strings** are JSON strings. An empty Unity value is `""`.
- **Mappings and lists** are JSON objects and arrays. Anything that fits on 120 columns is written on one line.
- **References** are strings:

  | Unity | Kettle |
  |---|---|
  | `{fileID: 0}` | `null` |
  | `{fileID: 761348718}` (same file) | `"#761348718"` |
  | `{fileID: 11500000, guid: 08f34e8cc04144469ea9f5590b96dd0c, type: 3}` | `"08f34e8cc04144469ea9f5590b96dd0c:11500000"` |
  | the same, with a `type` other than the one derived below | `"08f34e8cc04144469ea9f5590b96dd0c:11500000:2"` |

  The derived `type` is 0 for Unity's built-in resource GUIDs, 2 when the GUID's file has a native-asset
  extension (`.asset`, `.mat`, `.controller`, ...), and 3 otherwise. A guid the index doesn't know is written
  with its type.
- **Escaping:** a string that would read as a reference (`#12`, `<32 hex>:<id>`) or that begins with `~`
  gets a `~` in front (`"~#12"`). Readers drop one leading `~`.

### Bookkeeping fields left out

These fields are left out when they hold their defaults:

| Field | Default |
|---|---|
| `m_ObjectHideFlags` | 0 |
| `m_CorrespondingSourceObject` | null |
| `m_PrefabInstance` | null |
| `m_PrefabAsset` | null |
| `m_GameObject` | null |
| `m_EditorHideFlags` | 0 |
| `m_EditorClassIdentifier` | `""` |

The reader puts them back with one fixed rule:

- If none of the four header fields (`m_ObjectHideFlags` and the three prefab fields) is present, all four go
  at the top, after a leading `serializedVersion` if there is one.
- If `m_Script` is present:
  - `m_GameObject` goes before `m_Enabled` (or else before `m_EditorHideFlags`, or else before `m_Script`).
  - `m_EditorHideFlags` goes before `m_Script`.
  - `m_EditorClassIdentifier` goes after `m_Name` (or else after `m_Script`).

The writer runs the same rule before leaving anything out. If the rule wouldn't rebuild the original exactly,
it writes every field and, where the rule would still add something, marks the object `"$verbatim": true`
(the reader then adds nothing). Bards has no such objects.

### Prefab overrides

A `PrefabInstance`'s `m_Modification.m_Modifications` list becomes an object keyed by target, then by field
path:

```json
"m_Modifications": {
  "ce96156e2b2d03e4ba1601de82ab490c:2143713812030664699": {
    "m_LocalPosition.x": -88.90332,
    "m_Materials[0]": "a1b2...:2100000",
    "m_Name": "Shrine (2)",
    "m_Clips.size()": 3,
    "label": {"$value": "x", "$ref": "#5"}
  }
}
```

- Paths are Unity's `propertyPath`, with `.Array.data[i]` written `[i]` and `.Array.size` written `.size()`.
  This shortening is only used when it maps back to the same Unity path.
- The value is a plain value when `objectReference` is null, and `null` when the value is also empty. It is
  the reference when `value` is empty. Both appear as `{"$value", "$ref"}` when both are set.
- Order is kept: targets in first-seen order, paths in list order. If a list can't be written this way
  (a target split into several runs, a duplicated path, extra keys), it stays a plain list of
  `{target, propertyPath, value, objectReference}` objects. Bards has no such lists: all 57 are written as
  paths.

### Texture sidecars (TMP font atlases)

A `Texture2D` embedded in an asset (TMP's atlas) keeps all its fields. Its pixel data (`image data` /
`_typelessdata`) moves into a PNG next to the asset:

```json
"_typelessdata": {"$png": "LiberationSans SDF.Atlas.png"}
```

- The PNG is named `<asset name>.<texture name without the asset name>.png`. If two names collide, the
  file ID is used instead.
- This only happens for single-mip, uncompressed formats that Unity stores bottom-up: Alpha8, R8, RGB24,
  RGBA32 and ARGB32. The rows are flipped to top-down, and ARGB is stored as RGBA. Alpha8 becomes a
  greyscale PNG.
- Any other texture keeps its hex string, so nothing is lost.
- For Bards' three TMP fonts this turns 2.7 MB of hex text into 608 KB, and the atlases can be viewed in
  any image viewer.

## Asset IDs: `kettle.assets.json`

```json
{
  "kettle": "assets",
  "version": 1,
  "assets": {
    "Assets/Bards.unity": {"id": "07ff3484842a27a4598220cbf87cd043"},
    "Assets/Deform": {"id": "c0424d57a6b851a419538e09162dd5ae", "folder": true},
    "Assets/Face/emoji.png": {"id": "57b3...", "importer": "TextureImporter", "settings": {"textureType": 8, "...": "..."}},
    "Packages/com.unity.ugui/Runtime/TMP/TextMeshProUGUI.cs": {"id": "f468...", "importer": "MonoImporter", "external": true, "settings": {"executionOrder": -100}}
  }
}
```

- `id` is the GUID from the asset's `.meta`. IDs never change, so every reference survives.
- `importer` is left out for `DefaultImporter`.
- `settings` holds the import settings the engine reads (see the table below).
- `external: true` marks files from Unity's package cache that the project references: scripts, shaders,
  textures and compute shaders that Kettle provides itself. Only their ID and settings are kept, and the
  file itself is not in the project. Package scripts keep their `executionOrder`, because it decides
  Unity's script execution order.
- One entry per line, sorted by path, so diffs show a single changed line per asset. Long settings are
  split over lines.

**Why one index and not sidecars:**
- The engine reads one file at startup instead of walking 2,400 `.meta` files. Bards' asset database loads
  in about 0.17 s instead of about 1.4 s.
- The tree no longer has a twin file for every asset and folder.
- Moving or renaming an asset is one line in a sorted file.

When `.meta` files still exist (before `--delete`, or for a Unity project opened as-is), they win:
`AssetDatabase` only adds index entries whose GUID and path it doesn't already know.

Import settings kept (everything else in a `.meta` is Unity-editor state that Kettle doesn't use; the
report counts what was dropped):

| Importer | Kept |
|---|---|
| TextureImporter | `textureType`, `textureShape`, `mipmaps.enableMipMap`, `mipmaps.sRGBTexture`, `maxTextureSize`, `nPOTScale`, `textureSettings.*` (filter, aniso, mip bias, wrap), `alphaIsTransparency`, `isReadable`, sprite fields (`spriteMode`, `spritePixelsToUnits`, `spritePivot`, `spriteBorder`, ...), `platformSettings[].{buildTarget, maxTextureSize, overridden}`, `spriteSheet.sprites[].{name, rect, alignment, pivot, border, internalID}`, `internalIDToNameTable`, `fileIDToRecycleName` |
| MonoImporter | `executionOrder` (when not 0) |
| NativeFormatImporter | `mainObjectFileID` |
| ModelImporter | `meshes.globalScale`, `meshes.useFileScale`, `meshes.isReadable`, `internalIDToNameTable`, `fileIDToRecycleName` |
| AudioImporter | `defaultSettings.loadType`, `defaultSettings.preloadAudioData`, `forceToMono`, `normalize`, `loadInBackground`, `ambisonic`, `3D` |
| ScriptedImporter | `script`, `importSettings`, `instantiationSettings` |
| TrueTypeFontImporter | `fontSize`, `fontNames`, `fontRenderingMode`, `characterSpacing`, `characterPadding` |
| ShaderImporter | `defaultTextures`, `nonModifiableTextures` |

Empty lists and maps are left out. The reader turns an entry back into the `.meta` text the engine already
understands: `fileFormatVersion: 2`, `guid`, `folderAsset: yes`, `<Importer>: {settings}`. So
`AssetDatabase.GetMeta` returns the same model as before.

## Project settings: `kettle.project.json`

```json
{
  "kettle": "project",
  "version": 1,
  "settings": {
    "TagManager": {"$id": 1, "$type": "TagManager", "serializedVersion": 3, "tags": [], "layers": ["Default", "..."]},
    "TimeManager": {"...": "..."},
    "DynamicsManager": {"...": "..."},
    "QualitySettings": {"...": "..."},
    "GraphicsSettings": {"...": "..."},
    "EditorBuildSettings": {"...": "..."},
    "ProjectSettings": {"...": "..."},
    "AudioManager": {"...": "..."}
  }
}
```

- Each section is the `ProjectSettings/<name>.asset` document, written like the objects above but with every
  field kept.
- `ProjectSettingsFile.Load(root, name)` returns the `ProjectSettings/<name>.asset` file if it exists, and
  otherwise the section from `kettle.project.json`.
- The sections are the ones the engine reads: layers and tags, the physics collision matrix and gravity, the
  fixed time step, quality and graphics (pipeline assets), build scenes, the player settings, and audio.

## Reading

- `KettleFiles.Load(path)` / `KettleFiles.Parse(bytes, path)` read either format, sniffed from the content.
- `KettleFiles.IsKettle(bytes)` tells the two apart.
- `KettleFiles.AssetPathOfGuid` should be set to the engine's `AssetDatabase.GetPath`. Without it, the reader
  writes `type: 3` wherever the type was left implicit.
- `DocumentReader` turns the JSON into Unity-style YAML text and parses it with the existing `UnityYaml`
  parser. The result is the same source-backed model, so the editor's YAML splicing still works on it.
- Reading Overworld.unity (8 MB of Kettle JSON, 7,876 objects) takes about 250 ms; parsing the 7 MB Unity
  YAML takes about 150 ms.
- `AssetIndex.Read` and `ProjectSettingsFile.Read` read the other two files.
