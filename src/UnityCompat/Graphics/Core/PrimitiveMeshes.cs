using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>Unity's built-in primitive meshes with Unity's dimensions and UV layout: Cube 1×1×1, Sphere ⌀1,
    /// Capsule height 2 / radius 0.5, Cylinder height 2 / radius 0.5, Plane 10×10 (XZ, 10×10 quads), Quad 1×1 (XY, facing −Z).
    /// Clockwise front faces seen from outside (Unity's winding). Built once and shared (don't modify them).</summary>
    public static class PrimitiveMeshes
    {
        static readonly Mesh[] cache = new Mesh[6];
        static Mesh fbxSphere, fbxCapsule;

        /// <summary>The meshes <c>Resources.GetBuiltinResource&lt;Mesh&gt;("Sphere.fbx")</c> and <c>("Capsule.fbx")</c> return in
        /// the editor (built-in fileIDs 10200 and 10205): twice the primitives' size, a sphere of radius 1 and a capsule of
        /// radius 1 and height 4. Bards' CharacterRig builds heads, hands, eyes and the torso from them and sizes its parts
        /// for that (its own preview tool says so). Cube.fbx and Cylinder.fbx are the primitives' own meshes.</summary>
        public static Mesh FbxSphere => fbxSphere ??= Doubled(Get(PrimitiveType.Sphere), "Sphere");
        public static Mesh FbxCapsule => fbxCapsule ??= Doubled(Get(PrimitiveType.Capsule), "Capsule");

        static Mesh Doubled(Mesh src, string name)
        {
            var p = src.vertices;
            for (int i = 0; i < p.Length; i++) p[i] *= 2f;
            var m = new Mesh(false) { name = name, hideFlags = HideFlags.HideAndDontSave };
            m.vertices = p;
            m.normals = src.normals;
            m.uv = src.uv;
            m.triangles = src.triangles;
            m.RecalculateTangents();
            m.RecalculateBounds();
            return m;
        }

        public static Mesh Get(PrimitiveType type)
        {
            int i = (int)type;
            if (cache[i] != null) return cache[i];
            var m = type switch
            {
                PrimitiveType.Cube => Cube(),
                PrimitiveType.Sphere => Sphere(),
                PrimitiveType.Capsule => Capsule(),
                PrimitiveType.Cylinder => Cylinder(),
                PrimitiveType.Plane => Plane(),
                _ => Quad(),
            };
            m.name = type.ToString();
            m.hideFlags = HideFlags.HideAndDontSave;
            return cache[i] = m;
        }

        sealed class Builder
        {
            public readonly List<Vector3> P = new List<Vector3>();
            public readonly List<Vector3> N = new List<Vector3>();
            public readonly List<Vector2> UV = new List<Vector2>();
            public readonly List<int> T = new List<int>();
            public int V(Vector3 p, Vector3 n, Vector2 uv) { P.Add(p); N.Add(n); UV.Add(uv); return P.Count - 1; }
            /// <summary>Adds a triangle, flipping it if needed so it is clockwise seen from where its normals point.</summary>
            public void Tri(int a, int b, int c)
            {
                var fn = Vector3.Cross(P[b] - P[a], P[c] - P[a]);
                var avg = N[a] + N[b] + N[c];
                if (Vector3.Dot(fn, avg) < 0) { T.Add(a); T.Add(c); T.Add(b); }
                else { T.Add(a); T.Add(b); T.Add(c); }
            }
            public void QuadTris(int a, int b, int c, int d) { Tri(a, b, c); Tri(a, c, d); }
            public Mesh Build()
            {
                var m = new Mesh(false);
                m.SetVertices(P);
                m.SetNormals(N);
                m.SetUVs(0, UV);
                m.SetTriangles(T, 0);
                m.RecalculateTangents();
                m.RecalculateBounds();
                return m;
            }
        }

        static Mesh Cube()
        {
            var b = new Builder();
            void Face(Vector3 n, Vector3 u, Vector3 v)
            {
                // u: texture right, v: texture up, as seen from outside
                var c = n * 0.5f;
                int i0 = b.V(c - u * 0.5f - v * 0.5f, n, new Vector2(0, 0));
                int i1 = b.V(c + u * 0.5f - v * 0.5f, n, new Vector2(1, 0));
                int i2 = b.V(c + u * 0.5f + v * 0.5f, n, new Vector2(1, 1));
                int i3 = b.V(c - u * 0.5f + v * 0.5f, n, new Vector2(0, 1));
                b.QuadTris(i0, i1, i2, i3);
            }
            Face(Vector3.forward, Vector3.left, Vector3.up);
            Face(Vector3.back, Vector3.right, Vector3.up);
            Face(Vector3.up, Vector3.right, Vector3.forward);
            Face(Vector3.down, Vector3.right, Vector3.back);
            Face(Vector3.left, Vector3.back, Vector3.up);
            Face(Vector3.right, Vector3.forward, Vector3.up);
            return b.Build();
        }

        static Mesh Sphere()
        {
            const int lon = 24, lat = 16;
            var b = new Builder();
            for (int y = 0; y <= lat; y++)
            {
                float v = (float)y / lat;
                float theta = v * Mathf.PI;               // 0 at the bottom pole
                float ry = -Mathf.Cos(theta), rr = Mathf.Sin(theta);
                for (int x = 0; x <= lon; x++)
                {
                    float u = (float)x / lon;
                    float phi = u * Mathf.PI * 2f;
                    var n = new Vector3(-Mathf.Cos(phi) * rr, ry, -Mathf.Sin(phi) * rr);
                    b.V(n * 0.5f, n.normalized, new Vector2(u, v));
                }
            }
            for (int y = 0; y < lat; y++)
                for (int x = 0; x < lon; x++)
                {
                    int a = y * (lon + 1) + x, c = a + lon + 1;
                    if (y > 0) b.Tri(a, a + 1, c + 1);
                    if (y < lat - 1) b.Tri(a, c + 1, c);
                }
            return b.Build();
        }

        static Mesh Capsule()
        {
            const int lon = 24, capRings = 8;
            const float r = 0.5f, half = 0.5f;   // cylinder part from y=-0.5 to 0.5, total height 2
            var b = new Builder();
            var rings = new List<(float y, float rr, float ny, float nr)>();
            for (int i = 0; i <= capRings; i++)
            {
                float a = -Mathf.PI / 2 + (Mathf.PI / 2) * i / capRings;
                rings.Add((-half + Mathf.Sin(a) * r, Mathf.Cos(a) * r, Mathf.Sin(a), Mathf.Cos(a)));
            }
            for (int i = 0; i <= capRings; i++)
            {
                float a = (Mathf.PI / 2) * i / capRings;
                rings.Add((half + Mathf.Sin(a) * r, Mathf.Cos(a) * r, Mathf.Sin(a), Mathf.Cos(a)));
            }
            int cols = lon + 1;
            foreach (var ring in rings)
                for (int x = 0; x <= lon; x++)
                {
                    float u = (float)x / lon, phi = u * Mathf.PI * 2f;
                    float cx = -Mathf.Cos(phi), cz = -Mathf.Sin(phi);
                    var n = new Vector3(cx * ring.nr, ring.ny, cz * ring.nr);
                    b.V(new Vector3(cx * ring.rr, ring.y, cz * ring.rr), n.normalized, new Vector2(u, (ring.y + 1f) / 2f));
                }
            for (int y = 0; y < rings.Count - 1; y++)
                for (int x = 0; x < lon; x++)
                {
                    int a = y * cols + x, c = a + cols;
                    if (y > 0) b.Tri(a, a + 1, c + 1);
                    if (y < rings.Count - 2) b.Tri(a, c + 1, c);
                }
            return b.Build();
        }

        static Mesh Cylinder()
        {
            const int seg = 20;
            const float r = 0.5f;
            var b = new Builder();
            for (int y = 0; y <= 1; y++)
                for (int x = 0; x <= seg; x++)
                {
                    float u = (float)x / seg, phi = u * Mathf.PI * 2f;
                    var n = new Vector3(Mathf.Cos(phi), 0, Mathf.Sin(phi));
                    b.V(new Vector3(n.x * r, y == 0 ? -1f : 1f, n.z * r), n, new Vector2(u, y));
                }
            for (int x = 0; x < seg; x++) b.QuadTris(x, x + 1, x + seg + 2, x + seg + 1);
            foreach (float cy in new[] { 1f, -1f })
            {
                var n = new Vector3(0, cy, 0);
                int center = b.V(new Vector3(0, cy, 0), n, new Vector2(0.5f, 0.5f));
                int first = b.P.Count;
                for (int x = 0; x <= seg; x++)
                {
                    float phi = (float)x / seg * Mathf.PI * 2f;
                    float cx = Mathf.Cos(phi), cz = Mathf.Sin(phi);
                    b.V(new Vector3(cx * r, cy, cz * r), n, new Vector2(cx * 0.5f + 0.5f, cz * 0.5f + 0.5f));
                }
                for (int x = 0; x < seg; x++) b.Tri(center, first + x, first + x + 1);
            }
            return b.Build();
        }

        static Mesh Plane()
        {
            const int n = 10;
            var b = new Builder();
            for (int z = 0; z <= n; z++)
                for (int x = 0; x <= n; x++)
                    b.V(new Vector3(5f - x, 0, 5f - z), Vector3.up, new Vector2((float)x / n, (float)z / n));
            for (int z = 0; z < n; z++)
                for (int x = 0; x < n; x++)
                {
                    int a = z * (n + 1) + x;
                    b.QuadTris(a, a + 1, a + n + 2, a + n + 1);
                }
            return b.Build();
        }

        static Mesh Quad()
        {
            var b = new Builder();
            var nrm = Vector3.back;
            int i0 = b.V(new Vector3(-0.5f, -0.5f, 0), nrm, new Vector2(0, 0));
            int i1 = b.V(new Vector3(0.5f, -0.5f, 0), nrm, new Vector2(1, 0));
            int i2 = b.V(new Vector3(-0.5f, 0.5f, 0), nrm, new Vector2(0, 1));
            int i3 = b.V(new Vector3(0.5f, 0.5f, 0), nrm, new Vector2(1, 1));
            b.QuadTris(i0, i2, i3, i1);
            return b.Build();
        }
    }
}
