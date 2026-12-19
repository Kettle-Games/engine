using System;
using System.Collections.Generic;
using System.Numerics;
using JoltPhysicsSharp;

namespace Kettle.Physics
{
    /// <summary>Shape builders. Sizes are final (scale already applied); degenerate sizes are clamped.</summary>
    public static class Shapes
    {
        public const float MinSize = 0.0005f;
        /// <summary>Convex radius used for boxes and hulls: small, so edges stay nearly sharp.</summary>
        public const float ConvexRadius = 0.01f;

        public static Shape Box(Vector3 half)
        {
            half = Vector3.Max(Vector3.Abs(half), new Vector3(MinSize));
            float r = Math.Min(ConvexRadius, 0.5f * Math.Min(half.X, Math.Min(half.Y, half.Z)));
            return new BoxShape(in half, r);
        }

        public static Shape Sphere(float radius) => new SphereShape(Math.Max(MinSize, Math.Abs(radius)));

        /// <summary>A capsule along Y: halfHeight is half the straight part.</summary>
        public static Shape CapsuleY(float halfHeight, float radius)
        {
            radius = Math.Max(MinSize, Math.Abs(radius));
            if (halfHeight <= 1e-5f) return Sphere(radius);
            return new CapsuleShape(halfHeight, radius);
        }

        /// <summary>A heightfield of count × count samples (row = z), <paramref name="cell"/> metres apart (y: a height
        /// scale), starting at <paramref name="offset"/>. Jolt wants an even count: pad with <see cref="NoCollision"/>.</summary>
        public static Shape HeightField(float[] samples, int count, Vector3 offset, Vector3 cell)
        {
            using var s = new HeightFieldShapeSettings(samples.AsSpan(0, count * count), in offset, in cell, (uint)count);
            return s.Create();
        }

        /// <summary>Jolt's "no collision here" height (holes and padding).</summary>
        public const float NoCollision = float.MaxValue;

        /// <summary>Offsets/rotates a shape inside its body (no-op for identity).</summary>
        public static Shape Place(Shape shape, Vector3 position, Quaternion rotation)
        {
            if (position == Vector3.Zero && rotation == Quaternion.Identity) return shape;
            return new RotatedTranslatedShape(in position, in rotation, shape);
        }

        public static Shape MutableCompound(IReadOnlyList<(Shape shape, Vector3 position, Quaternion rotation)> parts)
        {
            using var s = new MutableCompoundShapeSettings();
            for (int i = 0; i < parts.Count; i++)
            {
                var p = parts[i].position; var q = parts[i].rotation;
                s.AddShape(in p, in q, parts[i].shape, (uint)i);
            }
            return s.Create();
        }

        /// <summary>How many low bits of a SubShapeID a compound with n children uses for the child index.</summary>
        public static int CompoundBits(int n) => n <= 1 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(n - 1));
    }

    /// <summary>Shapes for queries (casts/overlaps), cached by size so steady-state queries don't allocate.</summary>
    public static class QueryShapes
    {
        static readonly Dictionary<Vector3, Shape> boxes = new Dictionary<Vector3, Shape>();
        static readonly Dictionary<float, Shape> spheres = new Dictionary<float, Shape>();
        static readonly Dictionary<(float, float), Shape> capsules = new Dictionary<(float, float), Shape>();
        const int Limit = 512;

        public static Shape Box(Vector3 half)
        {
            if (boxes.TryGetValue(half, out var s)) return s;
            if (boxes.Count >= Limit) Clear(boxes);
            return boxes[half] = Shapes.Box(half);
        }
        public static Shape Sphere(float r)
        {
            if (spheres.TryGetValue(r, out var s)) return s;
            if (spheres.Count >= Limit) Clear(spheres);
            return spheres[r] = Shapes.Sphere(r);
        }
        public static Shape CapsuleY(float halfHeight, float r)
        {
            var k = (halfHeight, r);
            if (capsules.TryGetValue(k, out var s)) return s;
            if (capsules.Count >= Limit) Clear(capsules);
            return capsules[k] = Shapes.CapsuleY(halfHeight, r);
        }
        static void Clear<T>(Dictionary<T, Shape> d)
        {
            foreach (var s in d.Values) s.Dispose();
            d.Clear();
        }
    }
}
