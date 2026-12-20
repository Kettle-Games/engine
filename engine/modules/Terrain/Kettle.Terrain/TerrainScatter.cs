using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Numerics;
using System.Reflection;

namespace Kettle.Terrain;

/// <summary>
/// Scatter and erase strokes over a game's prop fields: any component with a list <c>instances</c> of
/// (<c>kind</c>, <c>position</c>, <c>rotation</c>, <c>scale</c>), a list <c>kinds</c> of things with a <c>name</c>, and a
/// <c>Rebuild()</c> (Bards' ScatterField). As main's terrain tools did: scatter adds instances of a kind inside the brush,
/// erase hides the ones under it (scale 0, so the list keeps its order); placement is a pure function of the dab, so a
/// saved stroke places the same props again. The field's own list is the base: each time strokes change, it goes back to
/// that and every visible stroke is replayed, then the field rebuilds. Colliders the field made at Awake don't follow.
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
        public readonly List<string> Kinds = new();
        public int BaseCount;
        public float[] BaseScale, KindScale;
    }

    readonly List<PropField> fields = new();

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
    void FindFields(LiveScene s, Entity e)
    {
        foreach (var c in e.components)
        {
            if (c is not Behaviour b || b.isDestroyed || Known(b)) continue;
            var t = b.GetType();
            if (t.GetField("instances")?.GetValue(b) is not IList list || t.GetField("kinds")?.GetValue(b) is not IList kinds) continue;
            var lt = list.GetType();
            var it = lt.IsGenericType ? lt.GetGenericArguments()[0] : lt.GetElementType();
            var rebuild = t.GetMethod("Rebuild", Type.EmptyTypes);
            if (it == null || rebuild == null || list.IsFixedSize) continue;
            var f = new PropField
            {
                Scene = s, Behaviour = b, List = list, Rebuild = rebuild,
                Kind = it.GetField("kind"), Position = it.GetField("position"), Rotation = it.GetField("rotation"), Scale = it.GetField("scale"),
            };
            if (f.Kind?.FieldType != typeof(int) || f.Position?.FieldType != typeof(Vector3) || f.Rotation?.FieldType != typeof(Quaternion) || f.Scale?.FieldType != typeof(float)) continue;
#pragma warning disable IL2075
            foreach (var k in kinds) f.Kinds.Add(k?.GetType().GetField("name")?.GetValue(k) as string ?? "");
#pragma warning restore IL2075
            f.BaseCount = list.Count;
            f.BaseScale = new float[list.Count];
            var sum = new float[f.Kinds.Count]; var count = new int[f.Kinds.Count];
            for (int i = 0; i < list.Count; i++)
            {
                var inst = list[i];
                f.BaseScale[i] = (float)f.Scale.GetValue(inst);
                int kind = (int)f.Kind.GetValue(inst);
                if ((uint)kind < (uint)sum.Length) { sum[kind] += f.BaseScale[i]; count[kind]++; }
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
    /// and erase strokes replayed over it, and the field rebuilt.</summary>
    void Scatter(LiveScene only = null)
    {
        if (only == null) FindNewFields();
        foreach (var f in fields)
        {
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
                        for (int i = 0; i < s.Dabs.Count; i++) Dab(f, d, corner.Value, s, s.Dabs[i], i, l.Opacity);
                        any = true;
                    }
                }
            }
            if (any) f.Rebuild.Invoke(f.Behaviour, null);
        }
    }

    /// <summary>Where a terrain's corner is in the world: the first enabled terrain showing it.</summary>
    static Vector3? Corner(TerrainData d)
    {
        foreach (var t in Terrain.activeTerrains) if (t.terrainData == d) return t.GetPosition();
        return null;
    }

    static bool Reset(PropField f)
    {
        bool changed = f.List.Count != f.BaseCount;
        while (f.List.Count > f.BaseCount) f.List.RemoveAt(f.List.Count - 1);
        for (int i = 0; i < f.BaseCount; i++)
        {
            var inst = f.List[i];
            if ((float)f.Scale.GetValue(inst) == f.BaseScale[i]) continue;
            f.Scale.SetValue(inst, f.BaseScale[i]);
            f.List[i] = inst;
            changed = true;
        }
        return changed;
    }

    static uint Hash(uint a, uint b)
    {
        uint h = a * 0x9E3779B1u ^ (b + 0x7F4A7C15u + (a << 6) + (a >> 2));
        h ^= h >> 16; h *= 0x85EBCA6Bu; h ^= h >> 13; h *= 0xC2B2AE35u; h ^= h >> 16;
        return h;
    }

    static float U(uint h) => (h & 0xFFFFFF) / 16777216f;

    [UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "a game script's instance type, made in the editor")]
    static void Dab(PropField f, TerrainData d, Vector3 corner, TerrainStroke s, TerrainDab dab, int index, float opacity)
    {
        float r = Math.Max(0.5f, s.Radius);
        float amount = Math.Clamp(s.Strength * Math.Clamp(dab.P, 0, 1) * Math.Clamp(opacity, 0, 1), 0, 1);
        if (amount <= 0) return;
        float hard = Math.Clamp(s.Hardness, 0, 1);
        uint seed = Hash(BitConverter.SingleToUInt32Bits(dab.X), BitConverter.SingleToUInt32Bits(dab.Z) ^ (uint)index * 0x27D4EB2Du);
        var t = f.Behaviour.transform;
        int only = string.IsNullOrEmpty(s.Kind) ? -1 : f.Kinds.IndexOf(s.Kind);
        if (s.Tool == TerrainTool.Erase)
        {
            if (only < 0 && !string.IsNullOrEmpty(s.Kind)) return;
            for (int i = 0; i < f.List.Count; i++)
            {
                var inst = f.List[i];
                if (only >= 0 && (int)f.Kind.GetValue(inst) != only) continue;
                if ((float)f.Scale.GetValue(inst) == 0) continue;
                var w = t.TransformPoint((Vector3)f.Position.GetValue(inst)) - corner;
                float dx = w.X - dab.X, dz = w.Z - dab.Z;
                float k = HeightRaster.Falloff(MathF.Sqrt(dx * dx + dz * dz) / r, hard) * amount;
                if (k <= 0 || U(Hash(seed, (uint)i)) >= k) continue;
                f.Scale.SetValue(inst, 0f);
                f.List[i] = inst;
            }
            return;
        }
        if (only < 0) return;   // a kind this field hasn't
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
        }
    }
}
