using System.Numerics;
using System.Runtime.InteropServices;

namespace Kettle.Render;

[StructLayout(LayoutKind.Sequential)]
public struct Vertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vertex(Vector3 p, Vector3 n) { Position = p; Normal = n; }
    public const int Stride = 24;
}

/// <summary>Mesh data on the CPU. Triangles wind clockwise seen from outside (left-handed, Unity's way): for each
/// triangle (a, b, c), cross(b - a, c - a) points out of the surface.</summary>
public sealed class MeshData
{
    public readonly string Name;
    public readonly List<Vertex> Vertices = new();
    public readonly List<uint> Indices = new();
    public MeshData(string name) { Name = name; }
    /// <summary>Bump after changing a mesh made in code, so the renderer uploads it again.</summary>
    public int Version;

    void Tri(int a, int b, int c) { Indices.Add((uint)a); Indices.Add((uint)b); Indices.Add((uint)c); }

    /// <summary>A quad with outward normal n: corners p0..p3 going clockwise seen from outside.</summary>
    void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 n)
    {
        int i = Vertices.Count;
        Vertices.Add(new(p0, n)); Vertices.Add(new(p1, n)); Vertices.Add(new(p2, n)); Vertices.Add(new(p3, n));
        Tri(i, i + 1, i + 2); Tri(i, i + 2, i + 3);
    }

    public static MeshData Plane()
    {
        var m = new MeshData("plane");
        m.Quad(new(-0.5f, 0, -0.5f), new(-0.5f, 0, 0.5f), new(0.5f, 0, 0.5f), new(0.5f, 0, -0.5f), Vector3.UnitY);
        return m;
    }

    public static MeshData Cube()
    {
        var m = new MeshData("cube");
        Vector3[] n = { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
        foreach (var normal in n)
        {
            // two axes across the face; order them so the winding is clockwise from outside
            var u = MathF.Abs(normal.Y) > 0.5f ? Vector3.UnitX : Vector3.UnitY;
            var v = Vector3.Cross(normal, u);
            var c = normal * 0.5f;
            m.Quad(c - u * 0.5f - v * 0.5f, c + u * 0.5f - v * 0.5f, c + u * 0.5f + v * 0.5f, c - u * 0.5f + v * 0.5f, normal);
            m.FixWinding(m.Indices.Count - 6);
        }
        return m;
    }

    /// <summary>A surface of revolution around Y: radius(t) and height(t) for t in [0, 1] from bottom to top, plus caps.</summary>
    static MeshData Lathe(string name, int segments, int rings, Func<float, (float r, float y, float ny)> profile, bool capBottom, bool capTop)
    {
        var m = new MeshData(name);
        for (int j = 0; j <= rings; j++)
        {
            var (r, y, ny) = profile((float)j / rings);
            for (int i = 0; i <= segments; i++)
            {
                float a = MathF.Tau * i / segments;
                var dir = new Vector3(MathF.Sin(a), 0, MathF.Cos(a));
                var normal = Vector3.Normalize(dir * MathF.Sqrt(MathF.Max(0, 1 - ny * ny)) + new Vector3(0, ny, 0));
                m.Vertices.Add(new(dir * r + new Vector3(0, y, 0), normal));
            }
        }
        int row = segments + 1;
        for (int j = 0; j < rings; j++)
            for (int i = 0; i < segments; i++)
            {
                int a = j * row + i, b = a + 1, c = a + row, d = c + 1;
                m.Tri(a, c, b); m.Tri(b, c, d);
                m.FixWinding(m.Indices.Count - 6);
            }
        void Cap(float y, float r, bool top)
        {
            if (r <= 1e-5f) return;
            var normal = top ? Vector3.UnitY : -Vector3.UnitY;
            int centre = m.Vertices.Count;
            m.Vertices.Add(new(new Vector3(0, y, 0), normal));
            for (int i = 0; i <= segments; i++)
            {
                float a = MathF.Tau * i / segments;
                m.Vertices.Add(new(new Vector3(MathF.Sin(a) * r, y, MathF.Cos(a) * r), normal));
            }
            for (int i = 0; i < segments; i++) { m.Tri(centre, centre + 1 + i, centre + 2 + i); m.FixWinding(m.Indices.Count - 3); }
        }
        if (capBottom) { var (r, y, _) = profile(0); Cap(y, r, false); }
        if (capTop) { var (r, y, _) = profile(1); Cap(y, r, true); }
        return m;
    }

    public static MeshData Sphere(int segments = 32, int rings = 16) => Lathe("sphere", segments, rings, t =>
    {
        float phi = MathF.PI * (t - 0.5f);
        return (0.5f * MathF.Cos(phi), 0.5f * MathF.Sin(phi), MathF.Sin(phi));
    }, false, false);

    public static MeshData Cylinder(int segments = 32) => Lathe("cylinder", segments, 1, t => (0.5f, -1 + 2 * t, 0), true, true);

    public static MeshData Cone(int segments = 32)
    {
        float slope = MathF.Sin(MathF.Atan2(0.5f, 1));   // the side's normal leans up by the half-angle
        return Lathe("cone", segments, 1, t => (0.5f * (1 - t), -0.5f + t, slope), true, false);
    }

    public static MeshData Capsule(int segments = 32, int rings = 16) => Lathe("capsule", segments, rings * 2 + 1, t =>
    {
        // bottom hemisphere, a straight band, top hemisphere; total height 2, radius 0.5
        int n = rings * 2 + 1;
        int j = (int)MathF.Round(t * n);
        if (j <= rings) { float phi = MathF.PI * 0.5f * ((float)j / rings - 1); return (0.5f * MathF.Cos(phi), -0.5f + 0.5f * MathF.Sin(phi), MathF.Sin(phi)); }
        j -= rings + 1;
        float p = MathF.PI * 0.5f * ((float)j / rings);
        return (0.5f * MathF.Cos(p), 0.5f + 0.5f * MathF.Sin(p), MathF.Sin(p));
    }, false, false);

    /// <summary>Swaps the last triangles' order where it disagrees with their normals (keeps the rule above true
    /// without hand-checking every generator).</summary>
    void FixWinding(int firstIndex)
    {
        for (int t = firstIndex; t + 2 < Indices.Count; t += 3)
        {
            var a = Vertices[(int)Indices[t]]; var b = Vertices[(int)Indices[t + 1]]; var c = Vertices[(int)Indices[t + 2]];
            var face = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (Vector3.Dot(face, a.Normal + b.Normal + c.Normal) < 0) (Indices[t + 1], Indices[t + 2]) = (Indices[t + 2], Indices[t + 1]);
        }
    }

    /// <summary>Triangles whose winding disagrees with their normals (0 for a good mesh).</summary>
    public int BadTriangles()
    {
        int bad = 0;
        for (int t = 0; t + 2 < Indices.Count; t += 3)
        {
            var a = Vertices[(int)Indices[t]]; var b = Vertices[(int)Indices[t + 1]]; var c = Vertices[(int)Indices[t + 2]];
            var face = Vector3.Cross(b.Position - a.Position, c.Position - a.Position);
            if (face.LengthSquared() < 1e-12f) continue;
            if (Vector3.Dot(face, a.Normal + b.Normal + c.Normal) <= 0) bad++;
        }
        return bad;
    }

    public static IEnumerable<MeshData> Builtins() => new[] { Plane(), Cube(), Sphere(), Cylinder(), Capsule(), Cone() };
}
