using System.Globalization;
using System.Numerics;
using Kettle.Render;

namespace Kettle.Unity.Import;

/// <summary>
/// A Unity Mesh object (class 43, text-serialized) into Kettle's <see cref="MeshData"/>. Unity and Kettle share the
/// left-handed space and clockwise front faces, so positions and triangles carry over; V is flipped (Unity's UV origin
/// is the bottom-left, Kettle's the top-left as in glTF). Kettle's lit vertex has no colour, so each sub-mesh's
/// average vertex colour is returned for its material to take (Bards' shaders multiply albedo by it); the colours and
/// UV channels 1 and 2 are also kept per vertex, as Unity has them (<see cref="MeshData.Extras"/>, up to four numbers
/// each, not flipped), for the shaders that read them (Bards' foliage: a card's centre and corner).
/// </summary>
public static class UnityMesh
{
    public sealed class Result
    {
        public MeshData Mesh;
        /// <summary>Per sub-mesh: the average vertex colour (white where the mesh has none).</summary>
        public Vector4[] SubMeshColor;
        public Vector3 BoundsMin, BoundsMax;
    }

    // Unity's vertex channels, in m_Channels order
    const int Position = 0, Normal = 1, Tangent = 2, Color = 3, UV0 = 4, UV1 = 5, UV2 = 6;

    public static Result Read(UnityObject mesh, out string problem)
    {
        problem = null;
        var b = mesh.Body;
        string name = b["m_Name"]?.Text ?? "mesh";
        if ((b["m_MeshCompression"]?.Int() ?? 0) != 0) { problem = "compressed mesh"; return null; }
        var vd = b["m_VertexData"];
        int count = vd?["m_VertexCount"]?.Int() ?? 0;
        if (vd == null || count == 0) { problem = "no vertex data"; return null; }
        byte[] data = Hex(vd["_typelessdata"]?.Text);
        var channels = vd["m_Channels"];
        int nch = channels?.Count ?? 0;
        var ch = new (int stream, int offset, int format, int dim)[Math.Max(nch, 14)];
        for (int i = 0; i < nch; i++)
        {
            var c = channels[i];
            ch[i] = (c["stream"].Int(), c["offset"].Int(), c["format"].Int(), c["dimension"].Int() & 0xF);
        }
        // streams one after another, each 16-byte aligned; a stream's stride is where its last channel ends
        var stride = new int[4];
        for (int i = 0; i < nch; i++)
            if (ch[i].dim > 0 && ch[i].stream < 4) stride[ch[i].stream] = Math.Max(stride[ch[i].stream], ch[i].offset + FormatSize(ch[i].format) * ch[i].dim);
        var start = new int[4];
        int at = 0;
        for (int s = 0; s < 4; s++) { start[s] = at; at += stride[s] * count; at = (at + 15) & ~15; }

        float Get(int channel, int v, int component)
        {
            var c = ch[channel];
            int o = start[c.stream] + v * stride[c.stream] + c.offset + component * FormatSize(c.format);
            if (o + FormatSize(c.format) > data.Length) return 0;
            return c.format switch
            {
                0 => BitConverter.ToSingle(data, o),
                1 => (float)BitConverter.ToHalf(data, o),
                2 => data[o] / 255f,
                3 => Math.Max((sbyte)data[o] / 127f, -1),
                4 => BitConverter.ToUInt16(data, o) / 65535f,
                5 => Math.Max(BitConverter.ToInt16(data, o) / 32767f, -1),
                6 => data[o],
                7 => (sbyte)data[o],
                8 => BitConverter.ToUInt16(data, o),
                9 => BitConverter.ToInt16(data, o),
                10 => BitConverter.ToUInt32(data, o),
                11 => BitConverter.ToInt32(data, o),
                _ => 0,
            };
        }
        bool Has(int channel) => channel < nch && ch[channel].dim > 0;
        if (!Has(Position)) { problem = "no positions"; return null; }

        var m = new MeshData(name);
        var colors = Has(Color) ? new Vector4[count] : null;
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        for (int v = 0; v < count; v++)
        {
            var p = new Vector3(Get(Position, v, 0), Get(Position, v, 1), Get(Position, v, 2));
            min = Vector3.Min(min, p); max = Vector3.Max(max, p);
            var n = Has(Normal) ? new Vector3(Get(Normal, v, 0), Get(Normal, v, 1), Get(Normal, v, 2)) : default;
            var uv = Has(UV0) ? new Vector2(Get(UV0, v, 0), 1 - Get(UV0, v, 1)) : default;
            var vert = new Vertex(p, n, uv);
            if (Has(Tangent) && ch[Tangent].dim == 4)
                vert.Tangent = new Vector4(Get(Tangent, v, 0), Get(Tangent, v, 1), Get(Tangent, v, 2), -Get(Tangent, v, 3));   // V flipped: the bitangent turns round
            m.Vertices.Add(vert);
            if (colors != null) colors[v] = new Vector4(Get(Color, v, 0), Get(Color, v, 1), Get(Color, v, 2), ch[Color].dim == 4 ? Get(Color, v, 3) : 1);
        }
        Vector4 Four(int channel, int v)
        {
            if (!Has(channel)) return default;
            int dim = ch[channel].dim;
            return new Vector4(Get(channel, v, 0), dim > 1 ? Get(channel, v, 1) : 0, dim > 2 ? Get(channel, v, 2) : 0, dim > 3 ? Get(channel, v, 3) : 0);
        }
        if (colors != null || Has(UV1) || Has(UV2))
            for (int v = 0; v < count; v++)
                m.Extras.Add(new VertexExtra { Color = colors?[v] ?? Vector4.One, Uv1 = Four(UV1, v), Uv2 = Four(UV2, v) });

        byte[] ib = Hex(b["m_IndexBuffer"]?.Text);
        bool wide = (b["m_IndexFormat"]?.Int() ?? 0) == 1;
        int isize = wide ? 4 : 2;
        uint Index(int i) => i * isize + isize > ib.Length ? 0 : wide ? BitConverter.ToUInt32(ib, i * isize) : BitConverter.ToUInt16(ib, i * isize);
        var subs = b["m_SubMeshes"];
        int nsub = subs?.Count ?? 0;
        var result = new Result { Mesh = m, SubMeshColor = new Vector4[Math.Max(nsub, 1)], BoundsMin = min, BoundsMax = max };
        for (int s = 0; s < nsub; s++)
        {
            var sm = subs[s];
            int first = sm["firstByte"].Int() / isize, n = sm["indexCount"].Int(), baseVertex = sm["baseVertex"].Int();
            int topology = sm["topology"]?.Int() ?? 0;
            int from = m.Indices.Count;
            var sum = Vector4.Zero; int summed = 0;
            if (topology == 0)
            {
                for (int i = 0; i + 2 < n; i += 3)
                    for (int k = 0; k < 3; k++)
                    {
                        uint ix = (uint)(Index(first + i + k) + baseVertex);
                        if (ix >= count) ix = 0;
                        m.Indices.Add(ix);
                        if (colors != null) { sum += colors[ix]; summed++; }
                    }
            }
            else if (topology == 2)   // quads: two triangles each
            {
                for (int i = 0; i + 3 < n; i += 4)
                    foreach (int k in stackalloc[] { 0, 1, 2, 0, 2, 3 })
                    {
                        uint ix = (uint)(Index(first + i + k) + baseVertex);
                        if (ix >= count) ix = 0;
                        m.Indices.Add(ix);
                        if (colors != null) { sum += colors[ix]; summed++; }
                    }
            }
            m.SubMeshes.Add(new SubMesh { FirstIndex = from, IndexCount = m.Indices.Count - from, Material = s });
            result.SubMeshColor[s] = summed > 0 ? sum / summed : Vector4.One;
        }
        if (nsub == 0) result.SubMeshColor[0] = Vector4.One;
        if (!Has(Normal)) SmoothNormals(m);
        return result;
    }

    static int FormatSize(int format) => format switch { 0 or 10 or 11 => 4, 1 or 4 or 5 or 8 or 9 => 2, _ => 1 };

    static void SmoothNormals(MeshData m)
    {
        var n = new Vector3[m.Vertices.Count];
        for (int i = 0; i + 2 < m.Indices.Count; i += 3)
        {
            int a = (int)m.Indices[i], b = (int)m.Indices[i + 1], c = (int)m.Indices[i + 2];
            var face = Vector3.Cross(m.Vertices[b].Position - m.Vertices[a].Position, m.Vertices[c].Position - m.Vertices[a].Position);
            n[a] += face; n[b] += face; n[c] += face;
        }
        for (int i = 0; i < n.Length; i++)
        {
            var v = m.Vertices[i];
            v.Normal = n[i].LengthSquared() > 0 ? Vector3.Normalize(n[i]) : Vector3.UnitY;
            m.Vertices[i] = v;
        }
    }

    public static byte[] Hex(string s)
    {
        if (string.IsNullOrEmpty(s)) return Array.Empty<byte>();
        s = s.Trim();
        var bytes = new byte[s.Length / 2];
        for (int i = 0; i < bytes.Length; i++)
            bytes[i] = byte.Parse(s.AsSpan(i * 2, 2), NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture);
        return bytes;
    }
}
