using System.Numerics;

namespace Kettle.Render;

/// <summary>
/// A <see cref="Mesh"/> field that names a .kmodel (the converter writes a Unity mesh asset a script's field names as
/// a one-mesh .kmodel at the asset's own path): loaded as a Mesh object, as Unity hands the script its mesh asset.
/// Positions, normals, tangents, UVs (back in Unity's bottom-left origin, as a script's own meshes have them), vertex
/// colours, UV channels 1 and 2 and the sub-meshes' triangles carry over.
/// </summary>
static class MeshAsset
{
    internal static object Load(Runtime r, string path, Type type)
    {
        if (!type.IsAssignableFrom(typeof(Mesh)) || type == typeof(object)) return null;
        if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".kmodel", StringComparison.OrdinalIgnoreCase)) return null;
        var bytes = r.ReadFile?.Invoke(path);
        if (bytes == null || !ModelFormat.Is(bytes)) return null;   // a data asset's document, or nothing there
        var model = ModelFormat.Read(bytes, Path.GetFileNameWithoutExtension(path));
        if (model.Meshes.Count == 0) throw new FormatException("a model with no mesh");
        return From(model.Meshes[0], Path.GetFileNameWithoutExtension(path));
    }

    /// <summary>A Mesh object with <paramref name="d"/>'s vertices and sub-meshes.</summary>
    internal static Mesh From(MeshData d, string name)
    {
        int n = d.Vertices.Count;
        var positions = new Vector3[n]; var normals = new Vector3[n]; var uvs = new Vector2[n]; var tangents = new Vector4[n];
        bool hasTangents = false;
        for (int i = 0; i < n; i++)
        {
            var v = d.Vertices[i];
            positions[i] = v.Position; normals[i] = v.Normal; uvs[i] = new Vector2(v.UV.X, 1 - v.UV.Y);
            tangents[i] = new Vector4(v.Tangent.X, v.Tangent.Y, v.Tangent.Z, -v.Tangent.W);   // V flipped back
            hasTangents |= v.Tangent != default;
        }
        var m = new Mesh { name = name };
        m.vertices = positions; m.normals = normals; m.uv = uvs;
        if (hasTangents) m.tangents = tangents;
        if (d.HasExtras)
        {
            var colours = new Color[n]; var uv1 = new List<Vector4>(n); var uv2 = new List<Vector4>(n);
            foreach (var e in d.Extras) { colours[uv1.Count] = new Color(e.Color.X, e.Color.Y, e.Color.Z, e.Color.W); uv1.Add(e.Uv1); uv2.Add(e.Uv2); }
            m.colors = colours; m.SetUVs(1, uv1); m.SetUVs(2, uv2);
        }
        int subs = Math.Max(1, d.SubMeshes.Count);
        m.subMeshCount = subs;
        for (int s = 0; s < subs; s++)
        {
            var sm = d.SubMeshes.Count > 0 ? d.SubMeshes[s] : new SubMesh { FirstIndex = 0, IndexCount = d.Indices.Count };
            var tris = new int[sm.IndexCount];
            for (int i = 0; i < tris.Length; i++) tris[i] = (int)d.Indices[sm.FirstIndex + i];
            m.SetTriangles(tris, s);
        }
        m.RecalculateBounds();
        return m;
    }
}
