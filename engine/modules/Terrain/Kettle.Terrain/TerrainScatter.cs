using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

namespace Kettle.Terrain;

/// <summary>
/// Scatter and erase strokes over a game's prop fields: the component the project names as its prop field
/// (<see cref="ScatterSetting"/>, <c>"scatter"</c> in kettle.project.json), with a list of instances (a kind, a
/// position, a rotation, a scale), a list of kinds with a name, and a method that rebuilds it. Scatter adds instances
/// of a kind inside the brush; erase takes the ones under it out of the list (a field may draw a scale of 0 at 1, so
/// hiding by scale wouldn't). Placement is a pure function of the dab and of each prop's position, so a saved stroke
/// does the same again. The field's own list is the base: each time strokes change, it goes back to that and every
/// visible stroke is replayed, then the field rebuilds. A stroke being drawn changes the props dab by dab. While
/// running, a field that builds its colliders at Awake (the setting's <c>buildColliders</c>, under its
/// <c>colliders</c> entity) builds them again at the stroke's end.
/// </summary>
public sealed partial class TerrainSystem
{
    sealed class PropField
    {
        public LiveScene Scene;
        public Behaviour Behaviour;
        public IList List;
        public FieldInfo Kind, Position, Rotation, Scale;
        public MethodInfo Rebuild;
        public FieldInfo ColliderRoot;      // where the field keeps its colliders (null: it has none to rebuild)
        public MethodInfo BuildColliders;
        public readonly List<string> Kinds = new();
        public object[] Base;               // the list as the scene has it
        public float[] KindScale;
        public bool Changed;                // the list isn't Base any more
        public bool CollidersStale;         // changed since its colliders were built
    }

    readonly List<PropField> fields = new();

    /// <summary>Kettle's own prop field (<see cref="Kettle.Render.Props"/>), filled as a game's is.</summary>
    static readonly ScatterSetting KettleProps = new(nameof(Kettle.Render.Props));

    /// <summary>The project's prop-field component (from its kettle.project.json); null: scatter strokes place only
    /// into Kettle's own <see cref="Kettle.Render.Props"/>.</summary>
    public ScatterSetting PropFieldType { get; set; }

    void SceneLoadedHere(LiveScene s)
    {
        foreach (var root in s.roots) FindFields(s, root);
        Scatter(s);
    }

    /// <summary>Prop fields placed since their scene loaded are found too (their list as it is now is their base);
    /// destroyed ones are let go.</summary>
    void FindNewFields()
    {
        fields.RemoveAll(f => f.Behaviour.isDestroyed);
        foreach (var s in runtime.Scenes)
            foreach (var root in s.roots) FindFields(s, root);
    }

    void IRuntimeSystem.SceneUnloaded(LiveScene s) => fields.RemoveAll(f => f.Scene == s);

    [UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "a game script's own fields, read by name in the editor")]
    [UnconditionalSuppressMessage("Trimming", "IL2065", Justification = "a game script's own fields, read by name in the editor")]
    [UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "a game script's own fields, read by name in the editor")]
    void FindFields(LiveScene s, Entity e)
    {
        foreach (var c in e.components)
        {
            if (c is not Behaviour b || b.isDestroyed || Known(b)) continue;
            var t = b.GetType();
            // the game's own prop field, or Kettle's (Props: a game without one of its own)
            var set = t == typeof(Kettle.Render.Props) ? KettleProps : PropFieldType;
            if (set == null || t.Name != set.Type && t.FullName != set.Type) continue;
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
            if (t.GetField(set.Instances, Any)?.GetValue(b) is not IList list || t.GetField(set.Kinds, Any)?.GetValue(b) is not IList kinds) continue;
            var lt = list.GetType();
            var it = lt.IsGenericType ? lt.GetGenericArguments()[0] : lt.GetElementType();
            var rebuild = t.GetMethod(set.Rebuild, Any, Type.EmptyTypes);
            if (it == null || rebuild == null || list.IsFixedSize) continue;
            var f = new PropField
            {
                Scene = s, Behaviour = b, List = list, Rebuild = rebuild,
                Kind = it.GetField(set.Kind, Any), Position = it.GetField(set.Position, Any), Rotation = it.GetField(set.Rotation, Any), Scale = it.GetField(set.Scale, Any),
                ColliderRoot = set.Colliders == null ? null : t.GetField(set.Colliders, Any),
                BuildColliders = set.BuildColliders == null ? null : t.GetMethod(set.BuildColliders, Any, Type.EmptyTypes),
            };
            if (f.ColliderRoot == null || f.BuildColliders == null || !typeof(Entity).IsAssignableFrom(f.ColliderRoot.FieldType)) { f.ColliderRoot = null; f.BuildColliders = null; }
            if (f.Kind?.FieldType != typeof(int) || f.Position?.FieldType != typeof(Vector3) || f.Rotation?.FieldType != typeof(Quaternion) || f.Scale?.FieldType != typeof(float)) continue;
#pragma warning disable IL2075
            foreach (var k in kinds) f.Kinds.Add(k?.GetType().GetField(set.KindName, Any)?.GetValue(k) as string ?? "");
#pragma warning restore IL2075
            f.Base = new object[list.Count];
            var sum = new float[f.Kinds.Count]; var count = new int[f.Kinds.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var inst = f.Base[i] = list[i];
                float scale = (float)f.Scale.GetValue(inst);
                int kind = (int)f.Kind.GetValue(inst);
                if ((uint)kind < (uint)sum.Length) { sum[kind] += scale > 0 ? scale : 1; count[kind]++; }
            }
            f.KindScale = new float[f.Kinds.Count];
            for (int k = 0; k < sum.Length; k++) f.KindScale[k] = count[k] > 0 ? sum[k] / count[k] : 1;
            fields.Add(f);
        }
        foreach (var child in e.children) FindFields(s, child);
    }

    bool Known(Behaviour b)
    {
        foreach (var f in fields) if (f.Behaviour == b) return true;
        return false;
    }

    /// <summary>The prop kinds the scatter brush can place (every field's, in the loaded scenes).</summary>
    public IEnumerable<string> PropKinds => fields.SelectMany(f => f.Kinds).Where(k => k.Length > 0).Distinct();

    /// <summary>Every prop field (of one scene, or all) back to its own list, then every loaded terrain's visible scatter
    /// and erase strokes replayed over it, and the field rebuilt; while running, a changed field's colliders too.</summary>
    void Scatter(LiveScene only = null)
    {
        if (only == null) FindNewFields();
        for (int at = 0; at < fields.Count; at++)   // (rebuilding runs the game's code, which may load or destroy)
        {
            var f = fields[at];
            if (only != null && f.Scene != only) continue;
            bool any = Reset(f);
            foreach (var (_, d) in loaded)
            {
                if (d == null) continue;
                var corner = Corner(d);
                if (corner == null) continue;
                foreach (var l in d.Layers)
                {
                    if (!l.Visible || l.Opacity <= 0) continue;
                    foreach (var s in l.Strokes)
                    {
                        if (s.Tool is not (TerrainTool.Scatter or TerrainTool.Erase)) continue;
                        if (!Takes(f, s)) continue;
                        for (int i = 0; i < s.Dabs.Count; i++) any |= Dab(f, d, corner.Value, s, s.Dabs[i], i, l.Opacity);
                    }
                }
            }
            if (any) { Call(f, f.Rebuild); f.CollidersStale = true; }
            if (f.CollidersStale && runtime.Playing) Colliders(f);
        }
        // a kind no field has: its field may be one made in the same edit (the woods generator's), in the scene next frame
        if (only == null)
            foreach (var (_, d) in loaded)
                if (d != null)
                    foreach (var l in d.Layers)
                        foreach (var s in l.Strokes)
                            if (l.Visible && s.Tool == TerrainTool.Scatter && !string.IsNullOrEmpty(s.Kind) && !fields.Exists(g => g.Kinds.Contains(s.Kind))) fieldsMissed = true;
    }

    /// <summary>One dab of the stroke being drawn, over every prop field (the stroke's end replays them all in order).</summary>
    void ScatterDab(TerrainData d, TerrainStroke s, TerrainDab dab, int index, float opacity)
    {
        if (opacity <= 0 || Corner(d) is not { } corner) return;
        for (int at = 0; at < fields.Count; at++)
            if (fields[at] is var f && Takes(f, s) && Dab(f, d, corner, s, dab, index, opacity)) { Call(f, f.Rebuild); f.CollidersStale = true; }
    }

    /// <summary>Whether a stroke places into a field: a stroke placing props one by one (radius 0) only into the first
    /// loaded field with its kind (two fields with the kind would draw each prop twice); others into every field.</summary>
    bool Takes(PropField f, TerrainStroke s)
    {
        if (s.Tool != TerrainTool.Scatter || s.Radius > 0) return true;
        foreach (var g in fields) if (g.Kinds.Contains(s.Kind)) return g == f;
        return false;
    }

    bool fieldsMissed;

    void IRuntimeSystem.FrameStart(float dt)
    {
        if (!fieldsMissed) return;
        fieldsMissed = false;
        int had = fields.Count;
        FindNewFields();
        if (fields.Count != had) Scatter();
    }

    void IRuntimeSystem.FieldWritten(Behaviour b, string field)
    {
        // a field given kinds (the woods generator's, to a Props it had): its names read again, its strokes replayed
        foreach (var f in fields)
        {
            if (f.Behaviour != b) continue;
            var set = b is Kettle.Render.Props ? KettleProps : PropFieldType;
            if (field != set.Kinds) return;
            const BindingFlags Any = BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
#pragma warning disable IL2075
            if (b.GetType().GetField(set.Kinds, Any)?.GetValue(b) is not IList kinds) return;
            f.Kinds.Clear();
            foreach (var k in kinds) f.Kinds.Add(k?.GetType().GetField(set.KindName, Any)?.GetValue(k) as string ?? "");
#pragma warning restore IL2075
            if (f.KindScale.Length < f.Kinds.Count)
            {
                int was = f.KindScale.Length;
                Array.Resize(ref f.KindScale, f.Kinds.Count);
                for (int i = was; i < f.KindScale.Length; i++) f.KindScale[i] = 1;
            }
            Scatter(f.Scene);
            return;
        }
    }

    /// <summary>The field's colliders built again (play only, as the field builds them at Awake).</summary>
    void Colliders(PropField f)
    {
        f.CollidersStale = false;
        if (f.ColliderRoot == null || f.Behaviour.isDestroyed) return;
        if (f.ColliderRoot.GetValue(f.Behaviour) is Entity old) Object.Destroy(old);
        f.ColliderRoot.SetValue(f.Behaviour, null);
        Call(f, f.BuildColliders);
    }

    /// <summary>Calls a method of the game's own prop field; one that throws switches that field off, no more.</summary>
    static void Call(PropField f, MethodInfo method)
    {
        try { method.Invoke(f.Behaviour, null); }
        catch (TargetInvocationException e) { Runtime.CallbackThrew(f.Behaviour, method.Name, e.InnerException ?? e); }
    }

    /// <summary>Where a terrain's corner is in the world: the first enabled terrain showing it.</summary>
    static Vector3? Corner(TerrainData d)
    {
        foreach (var t in Terrain.activeTerrains) if (t.terrainData == d) return t.GetPosition();
        return null;
    }

    static bool Reset(PropField f)
    {
        if (!f.Changed) return false;
        f.List.Clear();
        foreach (var inst in f.Base) f.List.Add(inst);
        f.Changed = false;
        return true;
    }

    static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u + (a << 6) + (a >> 2));
        h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13; h *= 0xC2B2AE35u; h ^= h >> 16;
        return h;
    }

    static float U(uint h) => (h & 0xFFFFFF) / 16777216f;

    /// <summary>A prop's own number for the dice: its position's bits, so it is the same however the list moved.</summary>
    static uint Id(Vector3 p) => Hash(BitConverter.SingleToUInt32Bits(p.X), BitConverter.SingleToUInt32Bits(p.Z) ^ BitConverter.SingleToUInt32Bits(p.Y) * 31u);

    /// <summary>One dab over one field; whether it changed the list.</summary>
    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "a game script's instance type, made in the editor")]
    static bool Dab(PropField f, TerrainData d, Vector3 corner, TerrainStroke s, TerrainDab dab, int index, float opacity)
    {
        float r = Math.Max(0.5f, s.Radius);
        float amount = Math.Clamp(s.Strength * Math.Clamp(dab.P, 0, 1) * Math.Clamp(opacity, 0, 1), 0, 1);
        if (amount <= 0) return false;
        float hard = Math.Clamp(s.Hardness, 0, 1);
        uint seed = Hash(BitConverter.SingleToUInt32Bits(dab.X), BitConverter.SingleToUInt32Bits(dab.Z) ^ (uint)index * 0x27D4EB2Du);
        var t = f.Behaviour.transform;
        int only = string.IsNullOrEmpty(s.Kind) ? -1 : f.Kinds.IndexOf(s.Kind);
        bool changed = false;
        if (s.Tool == TerrainTool.Erase)
        {
            if (only < 0 && !string.IsNullOrEmpty(s.Kind)) return false;
            for (int i = f.List.Count - 1; i >= 0; i--)
            {
                var inst = f.List[i];
                if (only >= 0 && (int)f.Kind.GetValue(inst) != only) continue;
                var local = (Vector3)f.Position.GetValue(inst);
                var w = t.TransformPoint(local) - corner;
                float dx = w.X - dab.X, dz = w.Z - dab.Z;
                if (dx * dx + dz * dz > r * r) continue;
                float k = HeightRaster.Falloff(MathF.Sqrt(dx * dx + dz * dz) / r, hard) * amount;
                if (k <= 0 || U(Hash(seed, Id(local))) >= k) continue;
                f.List.RemoveAt(i);
                changed = true;
            }
            f.Changed |= changed;
            return changed;
        }
        if (only < 0) return false;   // a kind this field hasn't
        if (s.Radius <= 0)
        {
            // one prop at the dab, its size the dab's pressure (times the kind's usual): the woods generator's trees. A
            // faded layer keeps that share of them.
            if (dab.X < 0 || dab.Z < 0 || dab.X > d.Size.X || dab.Z > d.Size.Z || U(Hash(seed, 7)) >= Math.Clamp(opacity, 0, 1)) return false;
            var at = corner + new Vector3(dab.X, d.Height(dab.X, dab.Z), dab.Z);
            var one = Activator.CreateInstance(f.Position.DeclaringType);
            f.Kind.SetValue(one, only);
            f.Position.SetValue(one, t.InverseTransformPoint(at));
            f.Rotation.SetValue(one, Quaternion.CreateFromAxisAngle(Vector3.UnitY, U(Hash(seed, 4)) * MathF.Tau));
            f.Scale.SetValue(one, f.KindScale[only] * Math.Max(0.05f, dab.P));
            f.List.Add(one);
            f.Changed = true;
            return true;
        }
        int n = (int)MathF.Round(s.Density / 100f * MathF.PI * r * r * amount);
        for (int c = 0; c < n; c++)
        {
            uint h = Hash(seed, (uint)c * 4 + 1);
            float a = U(h) * MathF.Tau, dist = MathF.Sqrt(U(Hash(h, 2))) * r;
            if (U(Hash(h, 3)) >= HeightRaster.Falloff(dist / r, hard)) continue;   // thinner towards a soft edge
            float x = dab.X + MathF.Cos(a) * dist, z = dab.Z + MathF.Sin(a) * dist;
            if (x < 0 || z < 0 || x > d.Size.X || z > d.Size.Z) continue;
            var world = corner + new Vector3(x, d.Height(x, z), z);
            var inst = Activator.CreateInstance(f.Position.DeclaringType);
            f.Kind.SetValue(inst, only);
            f.Position.SetValue(inst, t.InverseTransformPoint(world));
            f.Rotation.SetValue(inst, Quaternion.CreateFromAxisAngle(Vector3.UnitY, U(Hash(h, 4)) * MathF.Tau));
            f.Scale.SetValue(inst, f.KindScale[only] * (0.85f + 0.3f * U(Hash(h, 5))));
            f.List.Add(inst);
            changed = true;
        }
        f.Changed |= changed;
        return changed;
    }
}
