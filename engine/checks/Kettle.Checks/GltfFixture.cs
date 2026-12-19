using System.Numerics;
using System.Text;
using System.Text.Json;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Writes small .glb files for the model checks, by hand from the glTF 2.0 spec (so the importer is tested
/// against a writer that isn't the library it reads with). Meshes go in as Kettle meshes and are turned back into
/// glTF's right-handed space (X mirrored, triangles turned round).</summary>
static class GltfFixture
{
    public sealed class Part
    {
        public string Name;
        public MeshData Mesh;
        public int Material;
        public Vector3 Position;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Scale = Vector3.One;
        public bool WithNormals = true;
    }

    /// <summary>A checkerboard PNG (two colours, <paramref name="cells"/>×<paramref name="cells"/> squares).</summary>
    public static byte[] Checker(int size, int cells, (byte r, byte g, byte b) a, (byte r, byte g, byte b) b)
    {
        var px = new byte[size * size * 4];
        for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                bool odd = ((x * cells / size) + (y * cells / size)) % 2 == 1;
                var c = odd ? b : a;
                int i = (y * size + x) * 4;
                px[i] = c.r; px[i + 1] = c.g; px[i + 2] = c.b; px[i + 3] = 255;
            }
        using var ms = new MemoryStream();
        new StbImageWriteSharp.ImageWriter().WritePng(px, size, size, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, ms);
        return ms.ToArray();
    }

    /// <param name="materials">glTF material objects, as JSON (texture indices refer to <paramref name="images"/>).</param>
    public static byte[] Write(IList<Part> parts, IList<string> materials, IList<byte[]> images)
    {
        var bin = new MemoryStream();
        var views = new List<string>();
        var accessors = new List<string>();
        int View(byte[] data, int? target)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            long at = bin.Length;
            bin.Write(data);
            views.Add($"{{\"buffer\":0,\"byteOffset\":{at},\"byteLength\":{data.Length}{(target != null ? $",\"target\":{target}" : "")}}}");
            return views.Count - 1;
        }
        int Accessor(byte[] data, int componentType, int count, string type, string extra = "", int? target = 34962)
        {
            int v = View(data, target);
            accessors.Add($"{{\"bufferView\":{v},\"componentType\":{componentType},\"count\":{count},\"type\":\"{type}\"{extra}}}");
            return accessors.Count - 1;
        }
        static byte[] Floats(IEnumerable<float> f) { var l = f.ToArray(); var b = new byte[l.Length * 4]; Buffer.BlockCopy(l, 0, b, 0, b.Length); return b; }
        static string F(float f) => f.ToString("R", System.Globalization.CultureInfo.InvariantCulture);

        var meshJson = new List<string>();
        var nodeJson = new List<string>();
        foreach (var p in parts)
        {
            var verts = p.Mesh.Vertices;
            var pos = verts.Select(v => new Vector3(-v.Position.X, v.Position.Y, v.Position.Z)).ToList();
            var min = pos.Aggregate(new Vector3(float.MaxValue), Vector3.Min);
            var max = pos.Aggregate(new Vector3(float.MinValue), Vector3.Max);
            int a0 = Accessor(Floats(pos.SelectMany(v => new[] { v.X, v.Y, v.Z })), 5126, pos.Count, "VEC3",
                $",\"min\":[{F(min.X)},{F(min.Y)},{F(min.Z)}],\"max\":[{F(max.X)},{F(max.Y)},{F(max.Z)}]");
            var attrs = new StringBuilder($"\"POSITION\":{a0}");
            if (p.WithNormals)
            {
                int a1 = Accessor(Floats(verts.SelectMany(v => new[] { -v.Normal.X, v.Normal.Y, v.Normal.Z })), 5126, verts.Count, "VEC3");
                attrs.Append($",\"NORMAL\":{a1}");
            }
            int a2 = Accessor(Floats(verts.SelectMany(v => new[] { v.UV.X, v.UV.Y })), 5126, verts.Count, "VEC2");
            attrs.Append($",\"TEXCOORD_0\":{a2}");
            var idx = new List<uint>();
            for (int t = 0; t + 2 < p.Mesh.Indices.Count; t += 3) { idx.Add(p.Mesh.Indices[t]); idx.Add(p.Mesh.Indices[t + 2]); idx.Add(p.Mesh.Indices[t + 1]); }
            var ib = new byte[idx.Count * 4]; Buffer.BlockCopy(idx.ToArray(), 0, ib, 0, ib.Length);
            int a3 = Accessor(ib, 5125, idx.Count, "SCALAR", target: 34963);
            meshJson.Add($"{{\"name\":\"{p.Name}\",\"primitives\":[{{\"attributes\":{{{attrs}}},\"indices\":{a3},\"material\":{p.Material}}}]}}");
            // mirrored: translation x negated, rotation (x, -y, -z, w)
            nodeJson.Add($"{{\"name\":\"{p.Name}\",\"mesh\":{meshJson.Count - 1},\"translation\":[{F(-p.Position.X)},{F(p.Position.Y)},{F(p.Position.Z)}]," +
                         $"\"rotation\":[{F(p.Rotation.X)},{F(-p.Rotation.Y)},{F(-p.Rotation.Z)},{F(p.Rotation.W)}],\"scale\":[{F(p.Scale.X)},{F(p.Scale.Y)},{F(p.Scale.Z)}]}}");
        }
        var imageJson = new List<string>();
        foreach (var img in images) imageJson.Add($"{{\"bufferView\":{View(img, null)},\"mimeType\":\"image/png\"}}");
        while (bin.Length % 4 != 0) bin.WriteByte(0);

        string json = "{\"asset\":{\"version\":\"2.0\",\"generator\":\"Kettle checks\"},\"scene\":0," +
            $"\"scenes\":[{{\"nodes\":[{string.Join(",", Enumerable.Range(0, nodeJson.Count))}]}}]," +
            $"\"nodes\":[{string.Join(",", nodeJson)}],\"meshes\":[{string.Join(",", meshJson)}]," +
            $"\"materials\":[{string.Join(",", materials)}]," +
            (images.Count > 0 ? $"\"textures\":[{string.Join(",", Enumerable.Range(0, images.Count).Select(i => $"{{\"source\":{i}}}"))}],\"images\":[{string.Join(",", imageJson)}]," : "") +
            $"\"buffers\":[{{\"byteLength\":{bin.Length}}}],\"bufferViews\":[{string.Join(",", views)}],\"accessors\":[{string.Join(",", accessors)}]}}";
        using (JsonDocument.Parse(json)) { }   // well-formed
        var jb = Encoding.UTF8.GetBytes(json);
        int jsonLen = (jb.Length + 3) / 4 * 4;
        var glb = new MemoryStream();
        var w = new BinaryWriter(glb);
        w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + jsonLen + 8 + bin.Length));
        w.Write((uint)jsonLen); w.Write(0x4E4F534Au); w.Write(jb); for (int i = jb.Length; i < jsonLen; i++) w.Write((byte)' ');
        w.Write((uint)bin.Length); w.Write(0x004E4942u); w.Write(bin.ToArray());
        w.Flush();
        return glb.ToArray();
    }

    /// <summary>The checks' test model: a checkered box, a flat-shaded cone (no normals in the file: the importer
    /// makes them) and a see-through blue pane in front, double-sided.</summary>
    public static byte[] TestModel()
    {
        var box = MeshData.Cube();
        var cone = MeshData.Cone();
        var pane = MeshData.Plane();
        var parts = new List<Part>
        {
            new() { Name = "Box", Mesh = box, Material = 0, Position = new(0, 0.5f, 0), Rotation = Quaternion.CreateFromYawPitchRoll(0.6f, 0, 0) },
            new() { Name = "Spire", Mesh = cone, Material = 1, Position = new(1.3f, 0.5f, 0.2f), WithNormals = false },
            new() { Name = "Pane", Mesh = pane, Material = 2, Position = new(0.4f, 0.6f, -0.9f), Rotation = Quaternion.CreateFromYawPitchRoll(0, -MathF.PI / 2, 0), Scale = new(1.6f, 1, 1.0f) },
        };
        var materials = new[]
        {
            "{\"name\":\"Checker\",\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0},\"metallicFactor\":0,\"roughnessFactor\":0.6}}",
            "{\"name\":\"Brass\",\"pbrMetallicRoughness\":{\"baseColorFactor\":[0.9,0.65,0.25,1],\"metallicFactor\":1,\"roughnessFactor\":0.35}}",
            "{\"name\":\"Glass\",\"alphaMode\":\"BLEND\",\"doubleSided\":true,\"pbrMetallicRoughness\":{\"baseColorFactor\":[0.2,0.45,1,0.45],\"metallicFactor\":0,\"roughnessFactor\":0.1}}",
        };
        return Write(parts, materials, new[] { Checker(64, 4, (230, 60, 50), (250, 240, 220)) });
    }
}
