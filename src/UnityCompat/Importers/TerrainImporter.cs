using System;
using System.IO;
using Kettle.Assets;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using Kettle.Serialization.Binary;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Importers
{
    /// <summary>Binary-serialized TerrainData (Bards' generated terrain assets): heightmap (int16 / 32766, row = z), size
    /// (from m_Scale), holes (0 = hole), terrain layers and the splat alpha maps; and TerrainLayer YAML documents.</summary>
    public static class TerrainImporter
    {
        const float HeightDivisor = 32766f;

        internal static void Register()
        {
            var previous = AssetLoader.BinaryAssetReader;
            AssetLoader.BinaryAssetReader = r => ReadBinary(r) ?? previous?.Invoke(r);
            AssetLoader.NativeAssetFactories[1953259897] = (doc, r) => ReadLayer(doc, r.Guid);
        }

        static Object ReadBinary(AssetLoader.AssetRequest r)
        {
            if (!SerializedFileReader.IsSerializedFile(r.FullPath)) return null;
            using var f = SerializedFileReader.Open(r.FullPath);
            ObjectInfo? info = null;
            if (r.FileId != 0 && f.TryGetObject(r.FileId, out var byId)) info = byId;
            else info = f.FindFirst("TerrainData");
            if (info == null) return null;
            if (info.Value.ClassID != 156) { Log.NotYet($"binary asset class {info.Value.TypeName} ({r.AssetPath})"); return null; }
            return ReadTerrainData(f, info.Value.PathID, r.Guid, r.AssetPath);
        }

        /// <summary>Reads one TerrainData object of an open binary file.</summary>
        public static TerrainData ReadTerrainData(SerializedFileReader f, long pathId, string guid, string assetPath)
        {
            var node = f.ReadObject(pathId);
            var td = new TerrainData { name = node["m_Name"].IsMissing ? Path.GetFileNameWithoutExtension(assetPath) : node["m_Name"].AsString() };
            if (guid != null) AssetLoader.Register(guid, pathId, td);

            var hm = node["m_Heightmap"];
            int res = hm["m_Resolution"].AsInt();
            var (sx, sy, sz) = hm["m_Scale"].AsVector3();
            td.heightmapResolution = res;
            if (td.heightmapResolution != res) Log.Warn($"TerrainData {td.name}: resolution {res} is not 2^n+1");
            td.size = new Vector3(sx * (res - 1), sy, sz * (res - 1));

            short[] raw = hm["m_Heights"].AsInt16Array();
            var h = new float[raw.Length];
            for (int i = 0; i < raw.Length; i++) h[i] = raw[i] / HeightDivisor;
            td.SetHeightsRaw(0, 0, res, res, h);

            var holesNode = hm["m_Holes"];
            if (!holesNode.IsMissing && holesNode.Count == (res - 1) * (res - 1))
            {
                byte[] hb = holesNode.AsByteArray();
                bool any = false;
                foreach (var v in hb) if (v == 0) { any = true; break; }
                if (any)
                {
                    int q = res - 1;
                    var surface = new bool[q, q];
                    for (int z = 0; z < q; z++) for (int x = 0; x < q; x++) surface[z, x] = hb[z * q + x] != 0;
                    td.SetHoles(0, 0, surface);
                }
            }

            var splat = node["m_SplatDatabase"];
            if (!splat.IsMissing)
            {
                var layersNode = splat["m_TerrainLayers"];
                var layers = new TerrainLayer[layersNode.IsMissing ? 0 : layersNode.Count];
                for (int i = 0; i < layers.Length; i++) layers[i] = Resolve(f, layersNode[i], guid, typeof(TerrainLayer)) as TerrainLayer;
                td.terrainLayers = Array.FindAll(layers, l => l != null);
                td.baseMapResolution = splat["m_BaseMapResolution"].IsMissing ? 1024 : splat["m_BaseMapResolution"].AsInt();
                int ares = splat["m_AlphamapResolution"].IsMissing ? 16 : splat["m_AlphamapResolution"].AsInt();
                td.alphamapResolution = ares;
                var alphas = splat["m_AlphaTextures"];
                if (!alphas.IsMissing && td.alphamapLayers > 1) ReadAlphamaps(f, td, alphas, ares);
            }
            return td;
        }

        /// <summary>The splat maps: RGBA32 textures in the same file, 4 layers each.</summary>
        static void ReadAlphamaps(SerializedFileReader f, TerrainData td, BinaryNode alphas, int ares)
        {
            int n = td.alphamapLayers;
            var map = new float[ares, ares, n];
            for (int t = 0; t < alphas.Count; t++)
            {
                var (fileId, pathId) = alphas[t].AsPPtr();
                if (fileId != 0 || !f.TryGetObject(pathId, out _)) continue;
                var tex = f.ReadObject(pathId);
                int w = tex["m_Width"].AsInt(), hgt = tex["m_Height"].AsInt(), fmt = tex["m_TextureFormat"].AsInt();
                if (fmt != 4 || w != ares || hgt != ares) { Log.NotYet($"splat alpha format {fmt} {w}x{hgt}"); continue; }
                byte[] px = tex["image data"].AsByteArray();
                for (int y = 0; y < ares; y++)
                    for (int x = 0; x < ares; x++)
                        for (int c = 0; c < 4; c++)
                        {
                            int layer = t * 4 + c;
                            if (layer >= n) break;
                            map[y, x, layer] = px[(y * ares + x) * 4 + c] / 255f;
                        }
            }
            td.SetAlphamaps(0, 0, map);
        }

        static Object Resolve(SerializedFileReader f, BinaryNode pptr, string selfGuid, Type expected)
        {
            var (fileId, pathId) = pptr.AsPPtr();
            if (pathId == 0) return null;
            if (fileId == 0) return selfGuid != null ? AssetLoader.Load(selfGuid, pathId, expected) : null;
            if (fileId - 1 >= f.Externals.Count) return null;
            return AssetLoader.Load(f.Externals[fileId - 1].Guid, pathId, expected);
        }

        /// <summary>TerrainLayer (class 1953259897).</summary>
        public static TerrainLayer ReadLayer(UnityYamlDocument doc, string guid)
        {
            var b = doc.Root;
            var l = new TerrainLayer { name = b.GetString("m_Name", "") };
            Texture2D Tex(string key)
            {
                var r = ObjectRef.Parse(b[key]);
                if (r.IsNull) return null;
                return (r.IsLocal ? AssetLoader.Load(guid, r.FileId, typeof(Texture2D)) : AssetLoader.Load(r, typeof(Texture2D))) as Texture2D;
            }
            l.diffuseTexture = Tex("m_DiffuseTexture");
            l.normalMapTexture = Tex("m_NormalMapTexture");
            l.maskMapTexture = Tex("m_MaskMapTexture");
            l.tileSize = V2(b["m_TileSize"], new Vector2(15, 15));
            l.tileOffset = V2(b["m_TileOffset"], Vector2.zero);
            var sp = b["m_Specular"];
            if (sp != null) l.specular = new Color(sp.GetFloat("r"), sp.GetFloat("g"), sp.GetFloat("b"), sp.GetFloat("a"));
            l.metallic = b.GetFloat("m_Metallic", 0);
            l.smoothness = b.GetFloat("m_Smoothness", 0);
            l.normalScale = b.GetFloat("m_NormalScale", 1);
            l.diffuseRemapMin = V4(b["m_DiffuseRemapMin"], Vector4.zero);
            l.diffuseRemapMax = V4(b["m_DiffuseRemapMax"], Vector4.one);
            l.maskMapRemapMin = V4(b["m_MaskMapRemapMin"], Vector4.zero);
            l.maskMapRemapMax = V4(b["m_MaskMapRemapMax"], Vector4.one);
            return l;
        }

        static Vector2 V2(YamlNode n, Vector2 d) => n == null ? d : new Vector2(n.GetFloat("x", d.x), n.GetFloat("y", d.y));
        static Vector4 V4(YamlNode n, Vector4 d) => n == null ? d : new Vector4(n.GetFloat("x", d.x), n.GetFloat("y", d.y), n.GetFloat("z", d.z), n.GetFloat("w", d.w));
    }
}
