using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;

// Writes the test models the glTF import and animation checks use, from code (nothing downloaded):
//   kettle-arm.glb: a skinned three-bone arm (a checkered tube, 2 m tall) and a metal crate, with three clips:
//     "Wave"  elbow bends 0 → 70° → 0 over 2 s (LINEAR), the shoulder turns 0 → 45° at 1 s (STEP),
//     "Walk"  the shoulder (the skeleton's root) moves 2 m along +Z in 1 s (CUBICSPLINE): root motion,
//     "Idle"  a slight sway of the wrist; and an event-free loop for the state machine.
// Usage: dotnet run --project tools/ModelGen [-- out-folder]   (default tests/models)
static class ModelGen
{
    static int Main(string[] args)
    {
        string dir = args.Length > 0 ? args[0] : Path.Combine(FindRepo(), "tests", "models");
        Directory.CreateDirectory(dir);
        string path = Path.Combine(dir, "kettle-arm.glb");
        File.WriteAllBytes(path, Arm());
        Console.WriteLine($"ModelGen: wrote {path} ({new FileInfo(path).Length} bytes)");
        return 0;
    }

    static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Kettle.sln"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }

    // ------------------------------------------------------------------ the arm

    static byte[] Arm()
    {
        var g = new Glb();
        // a 64×64 checker with a stripe, so UV orientation shows
        var px = new byte[64 * 64 * 4];
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                bool c = ((x / 8) + (y / 8)) % 2 == 0;
                int i = (y * 64 + x) * 4;
                byte r = c ? (byte)235 : (byte)60, gg = c ? (byte)220 : (byte)110, b = c ? (byte)190 : (byte)170;
                if (y < 6) { r = 230; gg = 60; b = 40; }   // a red band along the image's top row
                px[i] = r; px[i + 1] = gg; px[i + 2] = b; px[i + 3] = 255;
            }
        var png = new MemoryStream();
        new StbImageWriteSharp.ImageWriter().WritePng(px, 64, 64, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, png);
        int imageView = g.View(png.ToArray());

        // the tube: 4 flat sides, rings every 12.5 cm from y = 0 to 2
        var pos = new List<Vector3>(); var nor = new List<Vector3>(); var uv = new List<Vector2>(); var jnt = new List<ushort>(); var wgt = new List<float>(); var idx = new List<ushort>();
        const float half = 0.14f; const int rings = 17;
        var corners = new[] { new Vector2(-half, -half), new Vector2(half, -half), new Vector2(half, half), new Vector2(-half, half) };
        for (int side = 0; side < 4; side++)
        {
            var a = corners[side]; var b = corners[(side + 1) % 4];
            var mid = (a + b) * 0.5f; var n = Vector3.Normalize(new Vector3(mid.X, 0, mid.Y));
            int baseV = pos.Count;
            for (int r = 0; r < rings; r++)
            {
                float y = r * 2f / (rings - 1);
                Weights(y, out int j0, out int j1, out float w0, out float w1);
                foreach (var (c, u) in new[] { (a, side / 4f), (b, (side + 1) / 4f) })
                {
                    pos.Add(new Vector3(c.X, y, c.Y)); nor.Add(n); uv.Add(new Vector2(u, 1 - y / 2f));
                    jnt.Add((ushort)j0); jnt.Add((ushort)j1); jnt.Add(0); jnt.Add(0);
                    wgt.Add(w0); wgt.Add(w1); wgt.Add(0); wgt.Add(0);
                }
            }
            for (int r = 0; r < rings - 1; r++)
            {
                int v0 = baseV + r * 2, v1 = v0 + 1, v2 = v0 + 2, v3 = v0 + 3;
                // counter-clockwise seen from outside
                idx.AddRange(new[] { (ushort)v0, (ushort)v1, (ushort)v3, (ushort)v0, (ushort)v3, (ushort)v2 });
            }
        }
        int armPos = g.Accessor(pos, true), armNor = g.Accessor(nor), armUv = g.Accessor(uv);
        int armJ = g.AccessorU16(jnt.ToArray(), "VEC4", false), armW = g.AccessorF(wgt.ToArray(), "VEC4"), armI = g.AccessorU16(idx.ToArray(), "SCALAR", true);

        // the crate: a 0.6 m cube
        var cp = new List<Vector3>(); var cn = new List<Vector3>(); var cu = new List<Vector2>(); var ci = new List<ushort>();
        for (int f = 0; f < 6; f++)
        {
            var n = f switch { 0 => Vector3.UnitX, 1 => -Vector3.UnitX, 2 => Vector3.UnitY, 3 => -Vector3.UnitY, 4 => Vector3.UnitZ, _ => -Vector3.UnitZ };
            var u = Math.Abs(n.Y) > 0.5f ? Vector3.UnitX : Vector3.Cross(Vector3.UnitY, n);
            var v = Vector3.Cross(n, u);
            int b0 = cp.Count;
            foreach (var (su, sv) in new[] { (-1f, -1f), (1f, -1f), (1f, 1f), (-1f, 1f) })
            { cp.Add((n + u * su + v * sv) * 0.3f); cn.Add(n); cu.Add(new Vector2((su + 1) / 2, (1 - sv) / 2)); }
            ci.AddRange(new[] { (ushort)b0, (ushort)(b0 + 1), (ushort)(b0 + 2), (ushort)b0, (ushort)(b0 + 2), (ushort)(b0 + 3) });
        }
        int crP = g.Accessor(cp, true), crN = g.Accessor(cn), crU = g.Accessor(cu), crI = g.AccessorU16(ci.ToArray(), "SCALAR", true);

        // inverse binds: joints at y = 0, 1, 2
        var ib = new List<float>();
        for (int j = 0; j < 3; j++) ib.AddRange(new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, -j, 0, 1 });
        int ibA = g.AccessorF(ib.ToArray(), "MAT4");

        // clips
        float D = MathF.PI / 180f;
        Quaternion Z(float deg) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, deg * D);
        Quaternion Y(float deg) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, deg * D);
        Quaternion X(float deg) => Quaternion.CreateFromAxisAngle(Vector3.UnitX, deg * D);
        int waveT = g.AccessorF(new float[] { 0, 1, 2 }, "SCALAR", minmax: true);
        int waveR = g.AccessorF(Q(Z(0), Z(70), Z(0)), "VEC4");
        int stepT = g.AccessorF(new float[] { 0, 1 }, "SCALAR", minmax: true);
        int stepR = g.AccessorF(Q(Y(0), Y(45)), "VEC4");
        int walkT = g.AccessorF(new float[] { 0, 1 }, "SCALAR", minmax: true);
        // cubic spline: in-tangent, value, out-tangent per key (tangents in m/s)
        int walkV = g.AccessorF(new float[] { 0, 0, 2, 0, 0, 0, 0, 0, 2, 0, 0, 2, 0, 0, 2, 0, 0, 0 }, "VEC3");
        int idleT = g.AccessorF(new float[] { 0, 1, 2 }, "SCALAR", minmax: true);
        int idleR = g.AccessorF(Q(X(-8), X(8), X(-8)), "VEC4");

        var json = new StringBuilder();
        json.Append("{\"asset\":{\"version\":\"2.0\",\"generator\":\"Kettle ModelGen\"},\"scene\":0,\"scenes\":[{\"nodes\":[0]}],");
        json.Append("\"nodes\":[");
        json.Append("{\"name\":\"Kettle Arm\",\"children\":[1,2,5]},");
        json.Append("{\"name\":\"Arm\",\"mesh\":0,\"skin\":0},");
        json.Append("{\"name\":\"Shoulder\",\"children\":[3]},");
        json.Append("{\"name\":\"Elbow\",\"translation\":[0,1,0],\"children\":[4]},");
        json.Append("{\"name\":\"Wrist\",\"translation\":[0,1,0]},");
        json.Append("{\"name\":\"Crate\",\"mesh\":1,\"translation\":[1.1,0.3,0.4]}],");
        json.Append($"\"meshes\":[{{\"name\":\"Arm\",\"primitives\":[{{\"attributes\":{{\"POSITION\":{armPos},\"NORMAL\":{armNor},\"TEXCOORD_0\":{armUv},\"JOINTS_0\":{armJ},\"WEIGHTS_0\":{armW}}},\"indices\":{armI},\"material\":0}}]}},");
        json.Append($"{{\"name\":\"Crate\",\"primitives\":[{{\"attributes\":{{\"POSITION\":{crP},\"NORMAL\":{crN},\"TEXCOORD_0\":{crU}}},\"indices\":{crI},\"material\":1}}]}}],");
        json.Append($"\"skins\":[{{\"name\":\"Arm\",\"joints\":[2,3,4],\"inverseBindMatrices\":{ibA},\"skeleton\":2}}],");
        json.Append("\"materials\":[{\"name\":\"Checker\",\"pbrMetallicRoughness\":{\"baseColorTexture\":{\"index\":0},\"metallicFactor\":0,\"roughnessFactor\":0.55}},");
        json.Append("{\"name\":\"Copper\",\"pbrMetallicRoughness\":{\"baseColorFactor\":[0.85,0.42,0.2,1],\"metallicFactor\":1,\"roughnessFactor\":0.35}}],");
        json.Append("\"samplers\":[{\"magFilter\":9729,\"minFilter\":9987,\"wrapS\":10497,\"wrapT\":10497}],");
        json.Append("\"textures\":[{\"source\":0,\"sampler\":0}],");
        json.Append($"\"images\":[{{\"name\":\"checker\",\"mimeType\":\"image/png\",\"bufferView\":{imageView}}}],");
        json.Append("\"animations\":[");
        json.Append($"{{\"name\":\"Wave\",\"samplers\":[{{\"input\":{waveT},\"output\":{waveR},\"interpolation\":\"LINEAR\"}},{{\"input\":{stepT},\"output\":{stepR},\"interpolation\":\"STEP\"}}],\"channels\":[{{\"sampler\":0,\"target\":{{\"node\":3,\"path\":\"rotation\"}}}},{{\"sampler\":1,\"target\":{{\"node\":2,\"path\":\"rotation\"}}}}]}},");
        json.Append($"{{\"name\":\"Walk\",\"samplers\":[{{\"input\":{walkT},\"output\":{walkV},\"interpolation\":\"CUBICSPLINE\"}}],\"channels\":[{{\"sampler\":0,\"target\":{{\"node\":2,\"path\":\"translation\"}}}}]}},");
        json.Append($"{{\"name\":\"Idle\",\"samplers\":[{{\"input\":{idleT},\"output\":{idleR},\"interpolation\":\"LINEAR\"}}],\"channels\":[{{\"sampler\":0,\"target\":{{\"node\":4,\"path\":\"rotation\"}}}}]}}],");
        g.WriteBuffers(json);
        json.Append('}');
        return g.Pack(json.ToString());
    }

    /// <summary>Two joints and weights for a height on the arm: the elbow bends smoothly over ±0.3 m, the wrist over its last 0.4 m.</summary>
    static void Weights(float y, out int j0, out int j1, out float w0, out float w1)
    {
        if (y < 1.5f)
        {
            float t = Math.Clamp((y - 0.7f) / 0.6f, 0f, 1f); t = t * t * (3 - 2 * t);
            j0 = 0; j1 = 1; w0 = 1 - t; w1 = t;
        }
        else
        {
            float t = Math.Clamp((y - 1.6f) / 0.4f, 0f, 1f);
            j0 = 1; j1 = 2; w0 = 1 - t; w1 = t;
        }
    }

    static float[] Q(params Quaternion[] q)
    {
        var f = new float[q.Length * 4];
        for (int i = 0; i < q.Length; i++) { f[i * 4] = q[i].X; f[i * 4 + 1] = q[i].Y; f[i * 4 + 2] = q[i].Z; f[i * 4 + 3] = q[i].W; }
        return f;
    }

    // ------------------------------------------------------------------ a tiny glb writer

    sealed class Glb
    {
        readonly MemoryStream bin = new MemoryStream();
        readonly List<string> views = new List<string>(), accessors = new List<string>();

        public int View(byte[] data, int target = 0)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            long off = bin.Length;
            bin.Write(data);
            views.Add($"{{\"buffer\":0,\"byteOffset\":{off},\"byteLength\":{data.Length}{(target != 0 ? $",\"target\":{target}" : "")}}}");
            return views.Count - 1;
        }

        static string F(float f) => f.ToString("R", CultureInfo.InvariantCulture);

        public int AccessorF(float[] f, string type, bool minmax = false)
        {
            var b = new byte[f.Length * 4]; Buffer.BlockCopy(f, 0, b, 0, b.Length);
            int v = View(b);
            int comps = type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, _ => 16 };
            string mm = "";
            if (minmax)
            {
                var mn = new float[comps]; var mx = new float[comps];
                for (int c = 0; c < comps; c++) { mn[c] = float.MaxValue; mx[c] = float.MinValue; }
                for (int i = 0; i < f.Length; i++) { mn[i % comps] = Math.Min(mn[i % comps], f[i]); mx[i % comps] = Math.Max(mx[i % comps], f[i]); }
                mm = $",\"min\":[{string.Join(",", Array.ConvertAll(mn, F))}],\"max\":[{string.Join(",", Array.ConvertAll(mx, F))}]";
            }
            accessors.Add($"{{\"bufferView\":{v},\"componentType\":5126,\"count\":{f.Length / comps},\"type\":\"{type}\"{mm}}}");
            return accessors.Count - 1;
        }

        public int Accessor(List<Vector3> v3, bool minmax = false)
        {
            var f = new float[v3.Count * 3];
            for (int i = 0; i < v3.Count; i++) { f[i * 3] = v3[i].X; f[i * 3 + 1] = v3[i].Y; f[i * 3 + 2] = v3[i].Z; }
            return AccessorF(f, "VEC3", minmax);
        }

        public int Accessor(List<Vector2> v2)
        {
            var f = new float[v2.Count * 2];
            for (int i = 0; i < v2.Count; i++) { f[i * 2] = v2[i].X; f[i * 2 + 1] = v2[i].Y; }
            return AccessorF(f, "VEC2");
        }

        public int AccessorU16(ushort[] u, string type, bool indices)
        {
            var b = new byte[u.Length * 2]; Buffer.BlockCopy(u, 0, b, 0, b.Length);
            int v = View(b, indices ? 34963 : 0);
            int comps = type == "VEC4" ? 4 : 1;
            accessors.Add($"{{\"bufferView\":{v},\"componentType\":5123,\"count\":{u.Length / comps},\"type\":\"{type}\"}}");
            return accessors.Count - 1;
        }

        public void WriteBuffers(StringBuilder json)
        {
            while (bin.Length % 4 != 0) bin.WriteByte(0);
            json.Append($"\"buffers\":[{{\"byteLength\":{bin.Length}}}],");
            json.Append($"\"bufferViews\":[{string.Join(",", views)}],");
            json.Append($"\"accessors\":[{string.Join(",", accessors)}]");
        }

        public byte[] Pack(string json)
        {
            var j = Encoding.UTF8.GetBytes(json);
            int jl = (j.Length + 3) & ~3;
            var b = bin.ToArray();
            var o = new MemoryStream();
            var w = new BinaryWriter(o);
            w.Write(0x46546C67u); w.Write(2u); w.Write((uint)(12 + 8 + jl + 8 + b.Length));
            w.Write((uint)jl); w.Write(0x4E4F534Au); w.Write(j); for (int i = j.Length; i < jl; i++) w.Write((byte)' ');
            w.Write((uint)b.Length); w.Write(0x004E4942u); w.Write(b);
            return o.ToArray();
        }
    }
}
