using System.Numerics;
using System.Runtime.InteropServices;

namespace Kettle.Render;

[StructLayout(LayoutKind.Sequential)]
public struct Vertex
{
    public Vector3 Position;
    public Vector3 Normal;
    public Vector2 UV;
    /// <summary>xyz along +U in the surface, w the bitangent's sign (glTF's convention); all 0: no normal map.</summary>
    public Vector4 Tangent;
    public Vertex(Vector3 p, Vector3 n) { Position = p; Normal = n; UV = default; Tangent = default; }
    public Vertex(Vector3 p, Vector3 n, Vector2 uv) { Position = p; Normal = n; UV = uv; Tangent = default; }
    public const int Stride = 48;
}

/// <summary>Which bones move a vertex and by how much (up to four; weights sum to 1): what the GPU reads for a
/// skinned mesh, beside its <see cref="Vertex"/>. Joints index the skin's bones (a <see cref="SkinData"/>'s or a
/// script mesh's bind poses).</summary>
[StructLayout(LayoutKind.Sequential)]
public struct SkinVertex
{
    public ushort Joint0, Joint1, Joint2, Joint3;
    public Vector4 Weights;
    public const int Stride = 24;
}

/// <summary>What a vertex carries besides <see cref="Vertex"/>, for the shaders that read it (Bards' foliage): its
/// colour (Unity's <c>Mesh.colors</c>, linear as given) and UV channels 1 and 2 (Unity's <c>uv2</c>, <c>uv3</c>; up
/// to four numbers each). Kept beside the vertices, one per vertex, as the skin is.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct VertexExtra
{
    public Vector4 Color, Uv1, Uv2;
    public const int Stride = 48;
}

/// <summary>A range of a mesh's indices drawn with one material (glTF's primitive, Unity's sub-mesh).</summary>
public struct SubMesh
{
    public int FirstIndex, IndexCount, Material;
}

/// <summary>Mesh data on the CPU. Triangles wind clockwise seen from outside (left-handed, Unity's way): for each
/// triangle (a, b, c), cross(b - a, c - a) points out of the surface.</summary>
public sealed class MeshData
{
    public readonly string Name;
    public readonly List<Vertex> Vertices = new();
    public readonly List<uint> Indices = new();
    /// <summary>Ranges drawn with their own material; empty means one range over every index with material 0.</summary>
    public readonly List<SubMesh> SubMeshes = new();
    /// <summary>For a skinned mesh: each vertex's bones and weights (one per vertex); empty for a rigid mesh.</summary>
    public readonly List<SkinVertex> Skin = new();
    /// <summary>For a skinned mesh made in code (Unity's <c>Mesh.bindposes</c>): each bone's matrix from the mesh's
    /// space into the bone's, row-vector (System.Numerics) order. Models keep theirs in <see cref="SkinData"/>.</summary>
    public readonly List<Matrix4x4> BindPoses = new();
    public bool IsSkinned => Skin.Count > 0 && Skin.Count == Vertices.Count;
    /// <summary>Each vertex's colour and UV channels 1 and 2 (one per vertex), or empty when the mesh has none.</summary>
    public readonly List<VertexExtra> Extras = new();
    public bool HasExtras => Extras.Count > 0 && Extras.Count == Vertices.Count;
    public MeshData(string name) { Name = name; }
    /// <summary>Bump after changing a mesh made in code, so the renderer uploads it again (all of it; see
    /// <see cref="MarkVertices"/> for a part).</summary>
    public int Version;

    /// <summary>Hands on a change to vertices <paramref name="first"/>..first+count-1 only (their positions, normals,
    /// extras or skin; the same number of vertices and the same indices): bumps <see cref="Version"/>, and a renderer
    /// that had the mesh before can upload just that span (<see cref="ChangedVertices"/>).</summary>
    public void MarkVertices(int first, int count)
    {
        if (count <= 0) return;
        if (markedAt != Version) { markedFrom = Version; lo = int.MaxValue; hi = -1; }   // bumped by hand since: a new run
        Version++;
        markedAt = Version;
        lo = Math.Min(lo, Math.Max(0, first));
        hi = Math.Max(hi, Math.Min(Vertices.Count, first + count) - 1);
    }

    /// <summary>Which vertices changed since the renderer's copy at <paramref name="since"/> (a <see cref="Version"/>),
    /// as Texture2D.ChangedRows: false when the whole mesh must go again (a Version bumped by hand since, or the copy
    /// is older than the marks). The span is a superset: every span marked since the last whole change.</summary>
    public bool ChangedVertices(int since, out int first, out int count)
    {
        first = lo; count = hi - lo + 1;
        return markedAt == Version && since >= markedFrom && since <= Version && hi >= lo;
    }
    int markedFrom = -1, markedAt = -1, lo = int.MaxValue, hi = -1;

    void Tri(int a, int b, int c) { Indices.Add((uint)a); Indices.Add((uint)b); Indices.Add((uint)c); }

    /// <summary>A quad with outward normal n: corners p0..p3 going clockwise seen from outside, UVs (0,1) (0,0) (1,0) (1,1).</summary>
    void Quad(Vector3 p0, Vector3 p1, Vector3 p2, Vector3 p3, Vector3 n)
    {
        int i = Vertices.Count;
        Vertices.Add(new(p0, n, new(0, 1))); Vertices.Add(new(p1, n, new(0, 0))); Vertices.Add(new(p2, n, new(1, 0))); Vertices.Add(new(p3, n, new(1, 1)));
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
                m.Vertices.Add(new(dir * r + new Vector3(0, y, 0), normal, new((float)i / segments, 1 - (float)j / rings)));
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
            m.Vertices.Add(new(new Vector3(0, y, 0), normal, new(0.5f, 0.5f)));
            for (int i = 0; i <= segments; i++)
            {
                float a = MathF.Tau * i / segments;
                m.Vertices.Add(new(new Vector3(MathF.Sin(a) * r, y, MathF.Cos(a) * r), normal, new(0.5f + MathF.Sin(a) * 0.5f, 0.5f - MathF.Cos(a) * 0.5f)));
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

    /// <summary>Tangents from UVs (per-triangle, summed at shared vertices, made orthogonal to the normal), for
    /// meshes that come without them.</summary>
    public void ComputeTangents()
    {
        int n = Vertices.Count;
        var tan = new Vector3[n]; var bit = new Vector3[n];
        for (int t = 0; t + 2 < Indices.Count; t += 3)
        {
            int i0 = (int)Indices[t], i1 = (int)Indices[t + 1], i2 = (int)Indices[t + 2];
            var a = Vertices[i0]; var b = Vertices[i1]; var c = Vertices[i2];
            var e1 = b.Position - a.Position; var e2 = c.Position - a.Position;
            var d1 = b.UV - a.UV; var d2 = c.UV - a.UV;
            float det = d1.X * d2.Y - d2.X * d1.Y;
            if (MathF.Abs(det) < 1e-12f) continue;
            float r = 1 / det;
            var sdir = (e1 * d2.Y - e2 * d1.Y) * r;
            var tdir = (e2 * d1.X - e1 * d2.X) * r;
            tan[i0] += sdir; tan[i1] += sdir; tan[i2] += sdir;
            bit[i0] += tdir; bit[i1] += tdir; bit[i2] += tdir;
        }
        var span = CollectionsMarshal.AsSpan(Vertices);
        for (int i = 0; i < n; i++)
        {
            var nn = span[i].Normal;
            var t = tan[i] - nn * Vector3.Dot(nn, tan[i]);
            if (t.LengthSquared() < 1e-12f)
            {
                // no UV direction here: any vector across the surface will do
                t = MathF.Abs(nn.Y) < 0.99f ? Vector3.Cross(Vector3.UnitY, nn) : Vector3.Cross(nn, Vector3.UnitX);
                if (t.LengthSquared() < 1e-12f) { span[i].Tangent = new Vector4(1, 0, 0, 1); continue; }
            }
            t = Vector3.Normalize(t);
            float w = Vector3.Dot(Vector3.Cross(nn, t), bit[i]) < 0 ? -1 : 1;
            span[i].Tangent = new Vector4(t, w);
        }
    }

    public static IEnumerable<MeshData> Builtins()
    {
        foreach (var m in new[] { Plane(), Cube(), Sphere(), Cylinder(), Capsule(), Cone() })
        {
            m.ComputeTangents();
            yield return m;
        }
    }
}
