using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Objects standing on a terrain (T2): found once when the terrain is first edited — the topmost transforms whose
    /// pivot is within 0.75 m of the unedited ground and that nothing physical drives (no Rigidbody
    /// in them) — and moved up and down with the ground under them as strokes land, so trees, rocks
    /// and signs ride a sculpted hill instead of being buried by it. Characters and physics bodies settle on their own.
    /// </summary>
    sealed class GroundedProps
    {
        const int Bucket = 32;   // heightmap samples per bucket side
        readonly struct Prop { public readonly Transform T; public readonly float X, Z, BaseY, BaseGround; public Prop(Transform t, float x, float z, float y, float g) { T = t; X = x; Z = z; BaseY = y; BaseGround = g; } }
        readonly List<Prop> props = new List<Prop>();
        readonly Dictionary<int, List<int>> buckets = new Dictionary<int, List<int>>();
        readonly TerrainSculptor s;
        readonly Vector3 origin;
        public int Count => props.Count;

        public GroundedProps(TerrainSculptor sculptor, Terrain terrain, Func<float, float, float> baseHeight)
        {
            s = sculptor;
            origin = terrain.GetPosition();
            var size = sculptor.Data.size;
            foreach (var scene in SceneRegistry.Loaded)
                foreach (var root in scene.Roots)
                    if (root) Visit(root.transform, size, baseHeight, terrain.transform);
        }

        void Visit(Transform t, Vector3 size, Func<float, float, float> baseHeight, Transform terrainT)
        {
            if (t == terrainT || !t.gameObject.activeInHierarchy) return;
            if (t.GetComponent<Rigidbody>()) return;
            var p = t.position;
            float lx = p.x - origin.x, lz = p.z - origin.z;
            if (lx >= 0 && lz >= 0 && lx <= size.x && lz <= size.z)
            {
                float g = baseHeight(lx, lz) + origin.y;
                if (Math.Abs(p.y - g) < 0.75f && !t.GetComponentInChildren<Rigidbody>())
                {
                    int i = props.Count;
                    props.Add(new Prop(t, lx, lz, p.y, g));
                    int key = Key(lx, lz);
                    if (!buckets.TryGetValue(key, out var l)) buckets[key] = l = new List<int>();
                    l.Add(i);
                    return;   // its children ride with it
                }
            }
            for (int c = 0; c < t.childCount; c++) Visit(t.GetChild(c), size, baseHeight, terrainT);
        }

        int Key(float lx, float lz) => (int)(lz / s.SampleSpacing) / Bucket * 4096 + (int)(lx / s.SampleSpacing) / Bucket;

        /// <summary>Moves the props inside a sample rectangle (or all of them) to the ground's new height.</summary>
        public void Follow(RectInt r, bool all)
        {
            if (all) { for (int i = 0; i < props.Count; i++) Move(props[i]); return; }
            int bx0 = r.xMin / Bucket, bx1 = (r.xMax - 1) / Bucket, bz0 = r.yMin / Bucket, bz1 = (r.yMax - 1) / Bucket;
            for (int bz = bz0; bz <= bz1; bz++)
                for (int bx = bx0; bx <= bx1; bx++)
                    if (buckets.TryGetValue(bz * 4096 + bx, out var l))
                        for (int k = 0; k < l.Count; k++) Move(props[l[k]]);
        }

        void Move(in Prop p)
        {
            if (!p.T) return;
            float g = s.HeightAt(p.X, p.Z) + origin.y;
            var pos = p.T.position;
            float y = p.BaseY + (g - p.BaseGround);
            if (Math.Abs(pos.y - y) > 1e-4f) p.T.position = new Vector3(pos.x, y, pos.z);
        }
    }
}
