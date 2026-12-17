using System.Collections.Generic;

namespace UnityEngine
{
    /// <summary>Gizmo and Debug.DrawLine collection: the in-game editor draws them; nothing renders them otherwise.</summary>
    public static class Gizmos
    {
        public struct Line { public Vector3 a, b; public Color color; public float until; }
        internal static readonly List<Line> lines = new List<Line>();
        public static Color color { get; set; } = Color.white;
        public static Matrix4x4 matrix { get; set; } = Matrix4x4.identity;
        public static bool enabled { get; set; }

        internal static void DebugLine(Vector3 a, Vector3 b, Color c, float duration)
        {
            if (!enabled) return;
            lines.Add(new Line { a = a, b = b, color = c, until = Time.time + duration });
        }
        static void L(Vector3 a, Vector3 b) { if (enabled) lines.Add(new Line { a = matrix.MultiplyPoint(a), b = matrix.MultiplyPoint(b), color = color, until = 0 }); }
        public static void DrawLine(Vector3 from, Vector3 to) => L(from, to);
        public static void DrawRay(Vector3 from, Vector3 direction) => L(from, from + direction);
        public static void DrawRay(Ray r) => L(r.origin, r.origin + r.direction);
        public static void DrawWireCube(Vector3 center, Vector3 size)
        {
            if (!enabled) return;
            var h = size * 0.5f;
            for (int i = 0; i < 4; i++)
            {
                float sx = (i & 1) == 0 ? -1 : 1, sz = (i & 2) == 0 ? -1 : 1;
                L(center + new Vector3(sx * h.x, -h.y, sz * h.z), center + new Vector3(sx * h.x, h.y, sz * h.z));
                L(center + new Vector3(-h.x, sx * h.y, sz * h.z), center + new Vector3(h.x, sx * h.y, sz * h.z));
                L(center + new Vector3(sx * h.x, sz * h.y, -h.z), center + new Vector3(sx * h.x, sz * h.y, h.z));
            }
        }
        public static void DrawCube(Vector3 center, Vector3 size) => DrawWireCube(center, size);
        public static void DrawWireSphere(Vector3 center, float radius)
        {
            if (!enabled) return;
            const int n = 24;
            for (int i = 0; i < n; i++)
            {
                float a0 = i * Mathf.PI * 2 / n, a1 = (i + 1) * Mathf.PI * 2 / n;
                L(center + new Vector3(Mathf.Cos(a0), Mathf.Sin(a0), 0) * radius, center + new Vector3(Mathf.Cos(a1), Mathf.Sin(a1), 0) * radius);
                L(center + new Vector3(Mathf.Cos(a0), 0, Mathf.Sin(a0)) * radius, center + new Vector3(Mathf.Cos(a1), 0, Mathf.Sin(a1)) * radius);
                L(center + new Vector3(0, Mathf.Cos(a0), Mathf.Sin(a0)) * radius, center + new Vector3(0, Mathf.Cos(a1), Mathf.Sin(a1)) * radius);
            }
        }
        public static void DrawSphere(Vector3 center, float radius) => DrawWireSphere(center, radius);
        public static void DrawIcon(Vector3 center, string name) { }
        public static void DrawIcon(Vector3 center, string name, bool allowScaling) { }
        public static void DrawFrustum(Vector3 center, float fov, float maxRange, float minRange, float aspect) { }
        public static void DrawLineStrip(System.ReadOnlySpan<Vector3> points, bool looped) { for (int i = 0; i + 1 < points.Length; i++) L(points[i], points[i + 1]); if (looped && points.Length > 1) L(points[^1], points[0]); }
    }
}
