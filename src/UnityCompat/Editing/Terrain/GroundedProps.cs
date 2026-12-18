using System;
using System.Collections.Generic;
using Kettle.World;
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
        public int Count => props.Count + scatter.Count;

        // Bards' ScatterField (trees, rocks, flowers drawn instanced from a list of structs): the instances on the ground,
        // reached by reflection (a game type) and rebuilt with the field's own Rebuild() — the documented way to change
        // instances from code. Its colliders are built once on Awake and stay where they were.
        sealed class Field
        {
            public MonoBehaviour Behaviour; public System.Collections.IList List; public System.Reflection.FieldInfo Position;
            public System.Reflection.MethodInfo Rebuild; public Transform T; public bool Dirty;
        }
        readonly struct ScatterRef { public readonly int Field, Index; public readonly float X, Z, BaseY, BaseGround; public ScatterRef(int f, int i, float x, float z, float y, float g) { Field = f; Index = i; X = x; Z = z; BaseY = y; BaseGround = g; } }
        readonly List<Field> fields = new List<Field>();
        readonly List<ScatterRef> scatter = new List<ScatterRef>();
        readonly Dictionary<int, List<int>> scatterBuckets = new Dictionary<int, List<int>>();

        public GroundedProps(TerrainSculptor sculptor, Terrain terrain, Func<float, float, float> baseHeight)
        {
            s = sculptor;
            origin = terrain.GetPosition();
            var size = sculptor.Data.size;
            this.baseHeight = baseHeight;
            foreach (var scene in SceneRegistry.Loaded)
                foreach (var root in scene.Roots)
                    if (root) Visit(root.transform, size, baseHeight, terrain.transform);
            FindScatter(size, baseHeight);
        }

        readonly Func<float, float, float> baseHeight;

        /// <summary>The scene's scatter fields were replaced (a regenerated world): read them again against the new base.</summary>
        public void ResetScatter()
        {
            fields.Clear(); scatter.Clear(); scatterBuckets.Clear();
            FindScatter(s.Data.size, baseHeight);
        }

        void FindScatter(Vector3 size, Func<float, float, float> baseHeight)
        {
            foreach (var mb in PlayerLoop.AllScripts)
            {
                if (mb == null || mb.GetType().Name != WorldSettings.Current.Scatter) continue;
                var t = mb.GetType();
                var lf = t.GetField("instances"); var rb = t.GetMethod("Rebuild", Type.EmptyTypes);
                if (lf == null || rb == null || !(lf.GetValue(mb) is System.Collections.IList list) || list.Count == 0) continue;
                var pf = list[0].GetType().GetField("position");
                if (pf == null || pf.FieldType != typeof(Vector3)) continue;
                int fi = fields.Count;
                var field = new Field { Behaviour = mb, List = list, Position = pf, Rebuild = rb, T = mb.transform };
                fields.Add(field);
                for (int i = 0; i < list.Count; i++)
                {
                    var local = (Vector3)pf.GetValue(list[i]);
                    var w = field.T.TransformPoint(local);
                    float lx = w.x - origin.x, lz = w.z - origin.z;
                    if (lx < 0 || lz < 0 || lx > size.x || lz > size.z) continue;
                    float g = baseHeight(lx, lz) + origin.y;
                    if (Math.Abs(w.y - g) > 0.75f) continue;
                    int k = Key(lx, lz);
                    if (!scatterBuckets.TryGetValue(k, out var l)) scatterBuckets[k] = l = new List<int>();
                    l.Add(scatter.Count);
                    scatter.Add(new ScatterRef(fi, i, lx, lz, w.y, g));
                }
            }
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

        /// <summary>A tracked object moved somewhere else (a plan edit moved its place): it now rides the ground there.
        /// <paramref name="ground"/> is the ground's height under its new position now. False when it isn't tracked.</summary>
        public bool Relocate(Transform t, float lx, float lz, float y, float ground)
        {
            for (int i = 0; i < props.Count; i++)
            {
                if (props[i].T != t) continue;
                var old = props[i];
                if (buckets.TryGetValue(Key(old.X, old.Z), out var ol)) ol.Remove(i);
                props[i] = new Prop(t, lx, lz, y, ground);
                int key = Key(lx, lz);
                if (!buckets.TryGetValue(key, out var l)) buckets[key] = l = new List<int>();
                l.Add(i);
                return true;
            }
            return false;
        }

        int Key(float lx, float lz) => (int)(lz / s.SampleSpacing) / Bucket * 4096 + (int)(lx / s.SampleSpacing) / Bucket;

        /// <summary>Moves the props inside a sample rectangle (or all of them) to the ground's new height.</summary>
        public void Follow(RectInt r, bool all)
        {
            if (all)
            {
                for (int i = 0; i < props.Count; i++) Move(props[i]);
                for (int i = 0; i < scatter.Count; i++) MoveScatter(scatter[i]);
            }
            else
            {
                int bx0 = r.xMin / Bucket, bx1 = (r.xMax - 1) / Bucket, bz0 = r.yMin / Bucket, bz1 = (r.yMax - 1) / Bucket;
                for (int bz = bz0; bz <= bz1; bz++)
                    for (int bx = bx0; bx <= bx1; bx++)
                    {
                        if (buckets.TryGetValue(bz * 4096 + bx, out var l))
                            for (int k = 0; k < l.Count; k++) Move(props[l[k]]);
                        if (scatterBuckets.TryGetValue(bz * 4096 + bx, out var sl))
                            for (int k = 0; k < sl.Count; k++) MoveScatter(scatter[sl[k]]);
                    }
            }
            if (!rebuildHooked && fields.Count > 0) { rebuildHooked = true; PlayerLoop.PreLateUpdate += RebuildDirty; }
        }

        bool rebuildHooked;
        /// <summary>Once a frame at most: fields whose instances moved rebuild their chunks.</summary>
        void RebuildDirty()
        {
            foreach (var f in fields)
                if (f.Dirty && f.Behaviour) { f.Dirty = false; try { f.Rebuild.Invoke(f.Behaviour, null); } catch (Exception e) { Log.Exception(e, "ScatterField.Rebuild"); } }
        }

        void MoveScatter(in ScatterRef r)
        {
            var f = fields[r.Field];
            if (r.Index >= f.List.Count) return;
            float y = r.BaseY + (s.HeightAt(r.X, r.Z) + origin.y - r.BaseGround);
            var boxed = f.List[r.Index];
            var local = (Vector3)f.Position.GetValue(boxed);
            var w = f.T.TransformPoint(local);
            if (Math.Abs(w.y - y) < 1e-4f) return;
            f.Position.SetValue(boxed, f.T.InverseTransformPoint(new Vector3(w.x, y, w.z)));
            f.List[r.Index] = boxed;
            f.Dirty = true;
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
