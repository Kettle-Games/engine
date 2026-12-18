using System;
using System.Collections.Generic;
using Kettle.World;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// The scatter brush (T5) over the scene's scatter sets (<see cref="IScatterSet"/>, from <see cref="ScatterSets"/>):
    /// Scatter strokes add instances of one kind inside the brush, Erase strokes hide the instances under it (scale 0, so
    /// the set keeps its order and everything indexing it stays valid). Placement is a pure function of the dab (hashed
    /// positions, yaws and scales), so a saved stroke replays the same props. Undo, redo and layer changes rebuild each
    /// set from its first instances plus every visible scatter stroke. A set redraws (Apply) at most once a frame.
    /// </summary>
    public sealed class TerrainScatter
    {
        sealed class Field
        {
            public IScatterSet Set;
            public List<string> Kinds = new List<string>();
            public int BaseCount; public float[] BaseScale; public float[] KindScale;
            public bool Dirty;
        }

        readonly TerrainSculptor s;
        readonly List<Field> fields = new List<Field>();
        bool hooked;
        /// <summary>The kinds the brush can place, across the scene's sets.</summary>
        public static readonly List<string> Kinds = new List<string>();

        public TerrainScatter(TerrainSculptor sculptor)
        {
            s = sculptor;
            foreach (var set in ScatterSets.Find())
            {
                var f = new Field { Set = set };
                foreach (var k in set.Kinds) f.Kinds.Add(k ?? "");
                int n = set.Count;
                f.BaseCount = n;
                f.BaseScale = new float[n];
                var sum = new float[f.Kinds.Count]; var cnt = new int[f.Kinds.Count];
                for (int i = 0; i < n; i++)
                {
                    f.BaseScale[i] = set.ScaleOf(i);
                    int k = set.KindOf(i);
                    if ((uint)k < (uint)sum.Length) { sum[k] += f.BaseScale[i]; cnt[k]++; }
                }
                f.KindScale = new float[f.Kinds.Count];
                for (int k = 0; k < sum.Length; k++) f.KindScale[k] = cnt[k] > 0 ? sum[k] / cnt[k] : 1f;
                fields.Add(f);
                foreach (var name in f.Kinds) if (name.Length > 0 && !Kinds.Contains(name)) Kinds.Add(name);
            }
            if (fields.Count > 0) Log.Info($"terrain edits: scatter brush over {fields.Count} set(s), {Kinds.Count} kind(s)");
        }

        public bool Any => fields.Count > 0;

        /// <summary>Back to the generated instances (their current heights kept), before replaying the strokes.</summary>
        public void Reset()
        {
            foreach (var f in fields)
            {
                if (!f.Set.Alive) continue;
                if (f.Set.Count > f.BaseCount) f.Set.Truncate(f.BaseCount);
                for (int i = 0; i < f.BaseCount && i < f.Set.Count; i++)
                    if (f.Set.ScaleOf(i) != f.BaseScale[i]) f.Set.SetScale(i, f.BaseScale[i]);
                MarkDirty(f);
            }
        }

        static uint Hash(uint a, uint b)
        {
            uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u + (a << 6) + (a >> 2));
            h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13; h *= 0xC2B2AE35u; h ^= h >> 16;
            return h;
        }
        static float U(uint h) => (h & 0xFFFFFF) / 16777216f;

        public void Dab(TerrainStroke st, TerrainDab d, float opacity)
        {
            if (fields.Count == 0 || opacity <= 0) return;
            var origin = s.Terrain ? s.Terrain.GetPosition() : Vector3.zero;
            float r = Math.Max(0.5f, st.Radius);
            if (st.Tool == TerrainTool.Erase)
            {
                // hide what stands inside the brush (of the stroke's kind, or any)
                foreach (var f in fields)
                {
                    int only = string.IsNullOrEmpty(st.Kind) ? -1 : f.Kinds.IndexOf(st.Kind);
                    if (!string.IsNullOrEmpty(st.Kind) && only < 0) continue;
                    if (!f.Set.Alive) continue;
                    for (int i = 0, n = f.Set.Count; i < n; i++)
                    {
                        if (only >= 0 && f.Set.KindOf(i) != only) continue;
                        if (f.Set.ScaleOf(i) == 0f) continue;
                        var w = f.Set.PositionOf(i);
                        float dx = w.x - origin.x - d.X, dz = w.z - origin.z - d.Z;
                        if (dx * dx + dz * dz > r * r) continue;
                        f.Set.SetScale(i, 0f);
                        MarkDirty(f);
                    }
                }
                return;
            }
            // Scatter: instances per 100 m² at full strength, spread over the dabs (spacing a quarter radius ≈ 4 dabs a disc)
            Field into = null; int kind = -1;
            foreach (var f in fields) { if (!f.Set.Alive) continue; kind = f.Kinds.IndexOf(st.Kind ?? ""); if (kind >= 0) { into = f; break; } }
            if (into == null) return;
            float area = MathF.PI * r * r;
            float want = Math.Max(0, st.Density) * area / 100f * Math.Clamp(st.Strength, 0, 1) * Math.Clamp(d.P, 0, 1) * Math.Clamp(opacity, 0, 1) * 0.25f;
            uint seed = Hash(BitConverter.SingleToUInt32Bits(d.X), BitConverter.SingleToUInt32Bits(d.Z));
            int count = (int)want + (U(Hash(seed, 99)) < want - (int)want ? 1 : 0);
            for (int i = 0; i < count; i++)
            {
                uint h = Hash(seed, (uint)i * 4 + 1);
                // uniform in the disc, denser toward the middle with a soft brush
                float rad = r * MathF.Sqrt(U(h)) * (1f - 0.5f * (1f - Math.Clamp(st.Hardness, 0, 1)) * U(Hash(h, 7)));
                float ang = U(Hash(h, 2)) * MathF.PI * 2f;
                float lx = d.X + MathF.Cos(ang) * rad, lz = d.Z + MathF.Sin(ang) * rad;
                if (lx < 0 || lz < 0 || lx > s.Data.size.x || lz > s.Data.size.z) continue;
                float y = s.HeightAt(lx, lz);
                // not on cliffs
                float e = s.SampleSpacing;
                float gx = (s.HeightAt(lx + e, lz) - s.HeightAt(lx - e, lz)) / (2 * e), gz = (s.HeightAt(lx, lz + e) - s.HeightAt(lx, lz - e)) / (2 * e);
                if (gx * gx + gz * gz > 1f) continue;   // steeper than 45°
                var world = new Vector3(origin.x + lx, origin.y + y, origin.z + lz);
                into.Set.Add(kind, world, Quaternion.Euler(0f, U(Hash(h, 3)) * 360f, 0f), into.KindScale[kind] * (0.8f + 0.4f * U(Hash(h, 4))));
                MarkDirty(into);
            }
        }

        void MarkDirty(Field f)
        {
            f.Dirty = true;
            if (!hooked) { hooked = true; PlayerLoop.PreLateUpdate += Flush; }
        }

        void Flush()
        {
            foreach (var f in fields)
                if (f.Dirty && f.Set.Alive) { f.Dirty = false; try { f.Set.Apply(); } catch (Exception e) { Log.Exception(e, "scatter set"); } }
        }
    }
}
