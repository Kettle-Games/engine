using System;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Kettle.Assets.Gltf;

// Checks the glTF reader on the generated test model (tools/ModelGen): the .glb as written, and the same model as a
// .gltf whose buffer is a base64 data URI and whose rotation channel is rewritten with a sparse accessor and normalised
// shorts. Prints one line per check and exits 1 on any failure.
// Usage: dotnet run --project tools/GltfCheck [-- path/to/kettle-arm.glb]
static class GltfCheck
{
    static int pass, fail;

    static void Check(string what, bool ok, string detail = "")
    {
        if (ok) pass++; else fail++;
        Console.WriteLine($"{(ok ? "ok  " : "FAIL")} {what}{(detail != "" ? "  (" + detail + ")" : "")}");
    }

    static bool Near(float a, float b, float eps = 1e-4f) => MathF.Abs(a - b) <= eps;
    static bool Near(Vector3 a, Vector3 b, float eps = 1e-4f) => Vector3.Distance(a, b) <= eps;

    static int Main(string[] args)
    {
        string path = args.Length > 0 ? args[0] : Path.Combine(FindRepo(), "tests", "models", "kettle-arm.glb");
        var bytes = File.ReadAllBytes(path);
        var m = GltfReader.Read(bytes, Path.GetDirectoryName(path), path);
        Glb(m);
        Gltf(bytes);
        Errors();
        Console.WriteLine($"GltfCheck: {pass} passed, {fail} failed");
        return fail == 0 ? 0 : 1;
    }

    static void Glb(GltfModel m)
    {
        Check("glb: 6 nodes, 2 meshes, 2 materials, 1 skin, 3 animations, 1 image",
            m.Nodes.Count == 6 && m.Meshes.Count == 2 && m.Materials.Count == 2 && m.Skins.Count == 1 && m.Animations.Count == 3 && m.Images.Count == 1,
            $"{m.Nodes.Count}/{m.Meshes.Count}/{m.Materials.Count}/{m.Skins.Count}/{m.Animations.Count}/{m.Images.Count}");
        Check("glb: no notes", m.Notes.Count == 0, string.Join("; ", m.Notes));
        Check("scene root is 'Kettle Arm'", m.SceneRoots.Length == 1 && m.Nodes[m.SceneRoots[0]].Name == "Kettle Arm");
        Check("parents from children", m.Nodes[3].Parent == 2 && m.Nodes[4].Parent == 3 && m.Nodes[2].Parent == 0 && m.Nodes[0].Parent == -1);
        Check("node translation", Near(m.Nodes[5].Translation, new Vector3(1.1f, 0.3f, 0.4f)));
        var arm = m.Meshes[0].Primitives[0];
        Check("arm: 136 vertices, 384 indices", arm.Positions.Length == 136 && arm.Indices.Length == 384, $"{arm.Positions.Length}, {arm.Indices.Length}");
        Check("arm: normals, uv, joints, weights per vertex", arm.Normals.Length == 136 && arm.UV0.Length == 136 && arm.Joints.Length == 544 && arm.Weights.Length == 544);
        bool weightsSum = true;
        for (int v = 0; v < 136; v++) weightsSum &= Near(arm.Weights[v * 4] + arm.Weights[v * 4 + 1] + arm.Weights[v * 4 + 2] + arm.Weights[v * 4 + 3], 1f);
        Check("arm: weights sum to 1", weightsSum);
        float top = 0; foreach (var p in arm.Positions) top = MathF.Max(top, p.Y);
        Check("arm: 2 m tall", Near(top, 2f));
        int maxIndex = 0; foreach (var i in arm.Indices) maxIndex = Math.Max(maxIndex, i);
        Check("arm: indices in range", maxIndex == 135);
        var skin = m.Skins[0];
        Check("skin: joints 2,3,4, root 2", skin.Joints.Length == 3 && skin.Joints[0] == 2 && skin.Joints[2] == 4 && skin.SkeletonRoot == 2);
        Check("skin: inverse bind of the elbow moves down 1 m", Near(skin.InverseBind[1].Translation, new Vector3(0, -1, 0)));
        var mat = m.Materials[1];
        Check("material: copper factors", Near(mat.BaseColor.X, 0.85f) && Near(mat.Metallic, 1f) && Near(mat.Roughness, 0.35f) && !mat.BaseColorTexture.Valid);
        Check("material: checker texture", m.Materials[0].BaseColorTexture.Texture == 0 && m.Textures[0].Image == 0 && Near(m.Materials[0].Metallic, 0f));
        var img = m.Images[0];
        Check("image: PNG bytes from a bufferView", img.Data != null && img.Data.Length > 8 && img.Data[1] == (byte)'P' && img.Data[2] == (byte)'N' && img.Data[3] == (byte)'G');
        var wave = m.Animations[0];
        Check("Wave: 2 channels, 2 s", wave.Name == "Wave" && wave.Channels.Count == 2 && Near(wave.Length, 2f));
        Check("Wave: linear rotation of the elbow", wave.Channels[0].Node == 3 && wave.Channels[0].Path == GltfPath.Rotation && wave.Channels[0].Interpolation == GltfInterpolation.Linear && wave.Channels[0].Values.Length == 12);
        var q = new Quaternion(wave.Channels[0].Values[4], wave.Channels[0].Values[5], wave.Channels[0].Values[6], wave.Channels[0].Values[7]);
        Check("Wave: 70° at 1 s", Near(2 * MathF.Acos(q.W) * 180 / MathF.PI, 70f, 0.01f));
        Check("Wave: step channel", wave.Channels[1].Interpolation == GltfInterpolation.Step && wave.Channels[1].Node == 2);
        var walk = m.Animations[1];
        Check("Walk: cubic spline translation, 3 values per key ×3", walk.Channels[0].Interpolation == GltfInterpolation.CubicSpline && walk.Channels[0].Values.Length == 18 && Near(walk.Channels[0].Values[11], 2f));
    }

    /// <summary>The same model as JSON + a data URI, with the Wave rotation re-encoded as normalised shorts through a sparse accessor.</summary>
    static void Gltf(byte[] glb)
    {
        int jl = BitConverter.ToInt32(glb, 12);
        var json = JsonNode.Parse(Encoding.UTF8.GetString(glb, 20, jl)).AsObject();
        int bl = BitConverter.ToInt32(glb, 20 + jl);
        var bin = new MemoryStream(); bin.Write(glb, 28 + jl, bl);
        // the Wave rotation output: zeros (3 keys × 4 shorts) in a view, with keys 1 and 2 replaced sparsely
        var waveOut = json["animations"][0]["samplers"][0]["output"].GetValue<int>();
        var orig = json["accessors"][waveOut];
        int view = orig["bufferView"].GetValue<int>();
        var vv = json["bufferViews"][view];
        int off = vv["byteOffset"].GetValue<int>();
        var src = new float[12];
        Buffer.BlockCopy(glb, 28 + jl + off, src, 0, 48);
        while (bin.Length % 4 != 0) bin.WriteByte(0);
        int zeroOff = (int)bin.Length; bin.Write(new byte[24]);
        int idxOff = (int)bin.Length; bin.Write(BitConverter.GetBytes((ushort)1)); bin.Write(BitConverter.GetBytes((ushort)2));
        int valOff = (int)bin.Length;
        for (int i = 4; i < 12; i++) bin.Write(BitConverter.GetBytes((short)MathF.Round(src[i] * 32767)));
        var views = json["bufferViews"].AsArray();
        int vz = views.Count; views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = zeroOff, ["byteLength"] = 24 });
        int vi = views.Count; views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = idxOff, ["byteLength"] = 4 });
        int vval = views.Count; views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = valOff, ["byteLength"] = 16 });
        var accs = json["accessors"].AsArray();
        int na = accs.Count;
        accs.Add(new JsonObject
        {
            ["bufferView"] = vz, ["componentType"] = 5122, ["normalized"] = true, ["count"] = 3, ["type"] = "VEC4",
            ["sparse"] = new JsonObject
            {
                ["count"] = 2,
                ["indices"] = new JsonObject { ["bufferView"] = vi, ["componentType"] = 5123 },
                ["values"] = new JsonObject { ["bufferView"] = vval },
            },
        });
        json["animations"][0]["samplers"][0]["output"] = na;
        // the arm as a triangle strip would need new data; instead check a fan by adding a one-quad primitive
        json["buffers"][0]["byteLength"] = bin.Length;
        json["buffers"][0]["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(bin.ToArray());
        var m = GltfReader.Read(Encoding.UTF8.GetBytes(json.ToJsonString()), null, "kettle-arm.gltf");
        Check("gltf: data-URI buffer reads the same mesh", m.Meshes[0].Primitives[0].Positions.Length == 136 && m.Images[0].Data?.Length > 8);
        var ch = m.Animations[0].Channels[0];
        Check("gltf: sparse key 0 stays zero", ch.Values[0] == 0 && ch.Values[3] == 0);
        var q = new Quaternion(ch.Values[4], ch.Values[5], ch.Values[6], ch.Values[7]);
        Check("gltf: sparse normalised-short key 1 is 70°", Near(2 * MathF.Acos(Math.Clamp(q.W, -1, 1)) * 180 / MathF.PI, 70f, 0.05f), $"{2 * MathF.Acos(q.W) * 180 / MathF.PI:0.000}°");
    }

    static void Errors()
    {
        bool threw = false;
        try { GltfReader.Read(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"1.0\"}}"), null); } catch (InvalidDataException) { threw = true; }
        Check("glTF 1.0 is refused", threw);
        var m = GltfReader.Read(Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"nodes\":[{\"name\":\"a\",\"matrix\":[1,0,0,0, 0,1,0,0, 0,0,1,0, 3,4,5,1]}]}"), null);
        Check("node matrix: translation from the last column", Near(m.Nodes[0].Translation, new Vector3(3, 4, 5)) && m.SceneRoots.Length == 1);
        var fan = GltfReader.Read(Encoding.UTF8.GetBytes(
            "{\"asset\":{\"version\":\"2.0\"},\"buffers\":[{\"byteLength\":48,\"uri\":\"data:application/octet-stream;base64," +
            Convert.ToBase64String(Floats(0, 0, 0, 1, 0, 0, 1, 1, 0, 0, 1, 0)) + "\"}],\"bufferViews\":[{\"buffer\":0,\"byteLength\":48}]," +
            "\"accessors\":[{\"bufferView\":0,\"componentType\":5126,\"count\":4,\"type\":\"VEC3\"}],\"meshes\":[{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"mode\":6}]},{\"primitives\":[{\"attributes\":{\"POSITION\":0},\"mode\":5}]}]}"), null);
        var f = fan.Meshes[0].Primitives[0].Indices; var s = fan.Meshes[1].Primitives[0].Indices;
        Check("triangle fan → list", f.Length == 6 && f[0] == 0 && f[1] == 1 && f[2] == 2 && f[3] == 0 && f[4] == 2 && f[5] == 3);
        Check("triangle strip → list keeps the winding", s.Length == 6 && s[0] == 0 && s[1] == 1 && s[2] == 2 && s[3] == 1 && s[4] == 3 && s[5] == 2);
    }

    static byte[] Floats(params float[] f) { var b = new byte[f.Length * 4]; Buffer.BlockCopy(f, 0, b, 0, b.Length); return b; }

    static string FindRepo()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Kettle.sln"))) return d.FullName;
        return Directory.GetCurrentDirectory();
    }
}
