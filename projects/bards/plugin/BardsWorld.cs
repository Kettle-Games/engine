using System.Collections.Generic;
using System.Reflection;
using Kettle.Compat.Editing;
using UnityEngine;

namespace Bards.Host
{
    /// <summary>Bards' world as the engine's terrain tools see it: its ScatterFields are scatter sets (the scatter brush
    /// and props riding sculpted ground), and painting the ground clears roads from GroundDetail's road mask (red = signed
    /// distance to a road's edge, 255 = far outside).</summary>
    static class BardsWorld
    {
        public static void Install()
        {
            ScatterSets.Providers.Add(Fields);
            TerrainSculptor.PaintLinks.Add(RoadMasks);
        }

        static IEnumerable<IScatterSet> Fields()
        {
            foreach (var f in Object.FindObjectsByType<ScatterField>(FindObjectsSortMode.None)) yield return new FieldSet(f);
        }

        static readonly FieldInfo RoadMaskField = typeof(GroundDetail).GetField("roadMask", BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public);

        static IEnumerable<TerrainSculptor.PaintLink> RoadMasks(TerrainSculptor s)
        {
            foreach (var g in Object.FindObjectsByType<GroundDetail>(FindObjectsSortMode.None))
                if (RoadMaskField?.GetValue(g) is Texture2D mask) { yield return new TerrainSculptor.PaintLink(mask, 0, 255); yield break; }
        }

        sealed class FieldSet : IScatterSet
        {
            readonly ScatterField f;
            readonly List<string> kinds = new List<string>();
            public FieldSet(ScatterField field) { f = field; foreach (var k in f.kinds) kinds.Add(k?.name ?? ""); }

            public bool Alive => f;
            public IReadOnlyList<string> Kinds => kinds;
            public int Count => f.instances.Count;
            public int KindOf(int i) => f.instances[i].kind;
            public Vector3 PositionOf(int i) => f.transform.TransformPoint(f.instances[i].position);
            public void SetPosition(int i, Vector3 world) { var x = f.instances[i]; x.position = f.transform.InverseTransformPoint(world); f.instances[i] = x; }
            public float ScaleOf(int i) => f.instances[i].scale;
            public void SetScale(int i, float scale) { var x = f.instances[i]; x.scale = scale; f.instances[i] = x; }
            public void Add(int kind, Vector3 world, Quaternion rotation, float scale) =>
                f.instances.Add(new ScatterField.Instance { kind = kind, position = f.transform.InverseTransformPoint(world), rotation = rotation, scale = scale });
            public void Truncate(int count) { if (count < f.instances.Count) f.instances.RemoveRange(count, f.instances.Count - count); }
            public void Apply() => f.Rebuild();
        }
    }
}
