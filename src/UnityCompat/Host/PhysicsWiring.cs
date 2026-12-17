using System;
using System.Runtime.CompilerServices;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Feeds Mesh and TerrainData contents to the physics area (MeshCollider cooking, terrain heightfields).</summary>
    public static class PhysicsWiring
    {
        sealed class TerrainCopy { public float[,] Heights; public int Resolution; public int Version = int.MinValue; public RectInt Dirty; }
        static readonly ConditionalWeakTable<TerrainData, TerrainCopy> terrains = new ConditionalWeakTable<TerrainData, TerrainCopy>();

        public static void Init()
        {
            // .physicMaterial (class 134): its serialized fields carry Unity's names
            Loading.AssetLoader.NativeAssetFactories[134] = (doc, r) =>
            {
                var pm = new PhysicsMaterial { name = doc.Root.GetString("m_Name", System.IO.Path.GetFileNameWithoutExtension(r.AssetPath)) };
                Loading.YamlValues.ApplyMapping(pm, doc.Root, (x, t) => null);
                return pm;
            };
            PhysicsMeshSource.Get = m => (m.vertices, m.triangles, m.dataVersion);
            PhysicsTerrainSource.Get = data =>
            {
                var c = terrains.GetValue(data, _ => new TerrainCopy());
                int res = data.heightmapResolution;
                if (c.Heights == null || c.Resolution != res || c.Version != data.version) Full(data, c, res);
                return (res, data.size, c.Heights, c.Version, c.Dirty);
            };
            // The renderer consumes TerrainData.DirtyRegion once a frame and forwards it here.
            RenderBridge.TerrainHeightsChanged += (data, region) =>
            {
                if (!terrains.TryGetValue(data, out var c) || c.Heights == null || c.Resolution != data.heightmapResolution) return;
                var h = data.Heights; int res = c.Resolution;
                for (int z = Math.Max(0, region.yMin); z < Math.Min(res, region.yMax); z++)
                    for (int x = Math.Max(0, region.xMin); x < Math.Min(res, region.xMax); x++) c.Heights[z, x] = h[z * res + x];
                c.Version = data.version; c.Dirty = region;
                PhysicsTerrainSource.HeightsChanged(data, region);
            };
        }

        static void Full(TerrainData data, TerrainCopy c, int res)
        {
            if (c.Heights == null || c.Resolution != res) { c.Heights = new float[res, res]; c.Resolution = res; }
            var h = data.Heights;
            for (int z = 0; z < res; z++) for (int x = 0; x < res; x++) c.Heights[z, x] = h[z * res + x];
            c.Version = data.version; c.Dirty = default;
        }
    }
}
