using System;
using System.Globalization;
using System.IO;
using Kettle.Assets;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Importers
{
    /// <summary>
    /// Kettle-native terrains: a TerrainData document (class 156) a project can author and the editor can make, small
    /// enough to read and merge. The heights a terrain starts from are flat (<c>baseHeight</c>, 0..1 of size.y) or, when
    /// <c>heights</c> names a file beside the asset, a raw heightmap (16-bit little-endian, res × res, row = z: the
    /// common .r16/.raw export of terrain tools). Sculpting is stored as strokes in the project's terrain edits file
    /// (<see cref="TerrainEdits"/>), applied on top, so the asset itself doesn't change when the ground is sculpted.
    /// <code>
    /// { "$id": 15600000, "$type": "TerrainData", "m_Name": "Hills", "heightmapResolution": 257,
    ///   "size": {"x": 200, "y": 60, "z": 200}, "baseHeight": 0, "heights": "Hills.r16", "terrainLayers": ["guid:fileId"] }
    /// </code>
    /// Unity's own (binary) TerrainData is read by <see cref="TerrainImporter"/>.
    /// </summary>
    public static class TerrainAssets
    {
        public const long FileId = 15600000;

        internal static void Register() => AssetLoader.NativeAssetFactories[156] = (doc, r) => Read(doc, r);

        static Object Read(UnityYamlDocument doc, AssetLoader.AssetRequest r)
        {
            var b = doc.Root;
            if (b["m_Heightmap"] != null) { Log.NotYet($"Unity text-serialized TerrainData ({r.AssetPath}); binary and Kettle terrains load"); return null; }
            var td = new TerrainData { name = b.GetString("m_Name", Path.GetFileNameWithoutExtension(r.AssetPath)) };
            AssetLoader.Register(r.Guid, doc.FileId, td);
            int res = b.GetInt("heightmapResolution", 129);
            td.heightmapResolution = res;
            if (td.heightmapResolution != res) Log.Warn($"terrain {r.AssetPath}: resolution {res} isn't 2^n+1, using {td.heightmapResolution}");
            res = td.heightmapResolution;
            var s = b["size"];
            td.size = s == null ? new Vector3(200, 60, 200) : new Vector3(s.GetFloat("x", 200), s.GetFloat("y", 60), s.GetFloat("z", 200));

            var h = new float[res * res];
            string heights = b.GetString("heights");
            if (!string.IsNullOrEmpty(heights) && ReadRaw(Path.Combine(Path.GetDirectoryName(r.FullPath) ?? "", heights), res, h, r.AssetPath)) { }
            else
            {
                float baseHeight = Mathf.Clamp01(b.GetFloat("baseHeight", 0));
                if (baseHeight != 0) Array.Fill(h, baseHeight);
            }
            td.SetHeightsRaw(0, 0, res, res, h);

            var layers = b["terrainLayers"];
            if (layers != null && layers.IsSequence && layers.Count > 0)
            {
                var list = new System.Collections.Generic.List<TerrainLayer>();
                foreach (var n in layers.Children)
                {
                    var ref_ = ObjectRef.Parse(n);
                    if (ref_.IsNull) continue;
                    var l = (ref_.IsLocal ? AssetLoader.Load(r.Guid, ref_.FileId, typeof(TerrainLayer)) : AssetLoader.Load(ref_, typeof(TerrainLayer))) as TerrainLayer;
                    if (l != null) list.Add(l);
                }
                td.terrainLayers = list.ToArray();
            }
            return td;
        }

        static bool ReadRaw(string path, int res, float[] into, string assetPath)
        {
            if (!File.Exists(path)) { Log.Warn($"terrain {assetPath}: no heightmap {path}"); return false; }
            var bytes = File.ReadAllBytes(path);
            if (bytes.Length != res * res * 2) { Log.Warn($"terrain {assetPath}: {Path.GetFileName(path)} is {bytes.Length} bytes, expected {res}×{res}×2"); return false; }
            for (int i = 0; i < into.Length; i++) into[i] = (bytes[2 * i] | bytes[2 * i + 1] << 8) / 65535f;
            return true;
        }

        /// <summary>The document text of a new flat terrain.</summary>
        public static string Document(string name, int resolution, Vector3 size, float baseHeight = 0)
        {
            string F(float v) => v.ToString("0.###", CultureInfo.InvariantCulture);
            return "{\n  \"kettle\": \"asset\",\n  \"version\": 1,\n  \"objects\": [\n    {\n" +
                   $"      \"$id\": {FileId},\n      \"$type\": \"TerrainData\",\n      \"m_Name\": \"{name.Replace("\"", "")}\",\n" +
                   $"      \"heightmapResolution\": {resolution},\n" +
                   $"      \"size\": {{\"x\": {F(size.x)}, \"y\": {F(size.y)}, \"z\": {F(size.z)}}},\n" +
                   $"      \"baseHeight\": {F(baseHeight)}\n    }}\n  ]\n}}\n";
        }

        /// <summary>Writes a new flat terrain asset into the edit layer (Assets/Terrain/&lt;name&gt;.asset, numbered if taken)
        /// and loads it. Null (with the reason) when there is no edit layer.</summary>
        public static TerrainData CreateAsset(string name, int resolution, Vector3 size, float baseHeight, out string assetPath, out string error)
        {
            assetPath = null; error = null;
            var db = AssetLoader.Db;
            if (db?.EditRoot == null) { error = "no edit layer (run the editor on a project)"; return null; }
            string baseName = string.IsNullOrWhiteSpace(name) ? "Terrain" : name.Trim();
            string n = baseName;
            for (int i = 2; db.TryGetGuid("Assets/Terrain/" + n + ".asset", out _); i++) n = baseName + " " + i;
            assetPath = "Assets/Terrain/" + n + ".asset";
            string file = Path.Combine(db.EditRoot, assetPath);
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            LiveReload.OwnWrite(assetPath);
            File.WriteAllText(file, Document(n, resolution, size, baseHeight));
            string guid = Guid.NewGuid().ToString("N");
            File.WriteAllText(file + ".meta", $"fileFormatVersion: 2\nguid: {guid}\nNativeFormatImporter:\n  externalObjects: {{}}\n  mainObjectFileID: {FileId}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
            if (db.AddNew(file + ".meta") == null) { error = "couldn't index " + assetPath; return null; }
            var td = AssetLoader.Load(guid, FileId, typeof(TerrainData)) as TerrainData;
            if (td == null) error = "couldn't load " + assetPath;
            return td;
        }
    }
}
