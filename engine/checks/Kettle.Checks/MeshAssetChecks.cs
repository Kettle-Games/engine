using System.Numerics;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>A Mesh field naming a .kmodel (ScatterField's LOD meshes): the script sees Unity's arrays (V from the
/// bottom, the tangent's sign back), the renderer draws the file's own data, turned once, not rebuilt from them.</summary>
static class MeshAssetChecks
{
    static MeshData Sample(int n)
    {
        var d = new MeshData("leafy");
        for (int i = 0; i < n; i++)
        {
            float t = i / (float)n;
            d.Vertices.Add(new Vertex(new Vector3(t, t * 2, -t), Vector3.UnitY, new Vector2(t, 0.25f)) { Tangent = new Vector4(1, 0, 0, 1) });
            d.Extras.Add(new VertexExtra { Color = new Vector4(t, 0.5f, 1 - t, 1), Uv1 = new Vector4(i, 0, 0, 0), Uv2 = new Vector4(0, i, 0, 0) });
        }
        for (int i = 0; i + 2 < n; i += 3) { d.Indices.Add((uint)i); d.Indices.Add((uint)i + 1); d.Indices.Add((uint)i + 2); }
        int half = d.Indices.Count / 6 * 3;
        d.SubMeshes.Add(new SubMesh { FirstIndex = 0, IndexCount = half, Material = 0 });
        d.SubMeshes.Add(new SubMesh { FirstIndex = half, IndexCount = d.Indices.Count - half, Material = 1 });
        return d;
    }

    [Check("render-mesh-asset", Order = 42)]
    static void MeshAssetField()
    {
        const int N = 30000;
        var model = new ModelData { Name = "leafy" };
        model.Meshes.Add(Sample(N));
        var bytes = ModelFormat.Write(model);
        var r = new Runtime { Deterministic = true, ReadFile = p => p.EndsWith(".asset") ? bytes : null };
        RenderModule.Register(r.Types);
        long at = GC.GetAllocatedBytesForCurrentThread();
        var mesh = (Mesh)r.Asset("Assets/Props/leafy LOD0.asset", typeof(Mesh));
        var data = mesh.Data;
        long made = GC.GetAllocatedBytesForCurrentThread() - at;
        var want = Sample(N);
        Expect.Equal(N, mesh.vertexCount, "the vertices");
        var uv = mesh.uv; var tan = mesh.tangents; var col = mesh.colors; var pos = mesh.vertices;
        var uv2 = mesh.uv2;
        for (int i = 0; i < N; i += 997)
        {
            var v = want.Vertices[i];
            Expect.That(pos[i] == v.Position && uv[i] == new Vector2(v.UV.X, 1 - v.UV.Y) && tan[i] == new Vector4(1, 0, 0, -1), $"vertex {i}: Unity's uv and tangent sign");
            Expect.That(Math.Abs(col[i].r - want.Extras[i].Color.X) < 1e-6f && uv2[i] == new Vector2(want.Extras[i].Uv1.X, want.Extras[i].Uv1.Y), $"vertex {i}: colour and UV channel 1");
        }
        Expect.Equal(2, mesh.subMeshCount, "two sub-meshes");
        Expect.That(mesh.GetTriangles(1).SequenceEqual(want.Indices.Skip(want.SubMeshes[1].FirstIndex).Select(i => (int)i)), "sub-mesh 1's triangles");
        // the renderer's data: as a script's mesh builds it (Unity's uv, the sign flipped back, extras, a range a sub-mesh)
        Expect.That(data.Vertices.Count == N && data.Extras.Count == N && data.SubMeshes.Count == 2 && data.SubMeshes[1].Material == 1, "the drawn data");
        Expect.That(data.Vertices[5].UV == uv[5] && data.Vertices[5].Tangent == tan[5], "drawn with the same uv and tangent the script sees");
        // a script changing it rebuilds the drawn data from the arrays, as any script mesh
        int version = data.Version;
        pos[0] = new Vector3(9, 9, 9); mesh.vertices = pos;
        Expect.That(mesh.Data.Version != version && mesh.Data.Vertices[0].Position == new Vector3(9, 9, 9), "changed by a script: drawn again");
        // one read and one set of arrays: the file's data isn't copied into a second MeshData (was ~5× the vertices)
        long perVertex = made / N;
        Expect.That(perVertex < 400, $"{perVertex} B a vertex to load (file read, arrays, drawn data)");
        // read ahead: a scene field names it, a worker reads and parses it, and the load takes the parsed model
        int mainReads = 0, thread = Environment.CurrentManagedThreadId;
        var ahead = new Runtime { Deterministic = true, ReadFile = p => { if (Environment.CurrentManagedThreadId == thread) mainReads++; return p.EndsWith(".asset") ? bytes : null; } };
        RenderModule.Register(ahead.Types);
        var saved = new SceneData { Name = "ahead" };
        var holder = new ObjectData { Id = ObjectId.New(), Name = "scatter" };
        var field = new ComponentData { Id = ObjectId.New(), Type = "Transform" };
        field.Fields.Add(new("lod", Value.Of("Assets/Props/leafy LOD1.asset")));
        holder.Components.Add(field);
        saved.Insert(holder, 0);
        ahead.ReadAhead(saved);
        var early = (Mesh)ahead.Asset("Assets/Props/leafy LOD1.asset", typeof(Mesh));
        Expect.That(early != null && early.vertexCount == N && early.Data.Vertices[5].UV == uv[5], "the mesh made from the model parsed ahead");
        Expect.Equal(0, mainReads, "read and parsed on a worker, not on the thread that loads it");

        // a material read ahead too, and the picture it names: both read on workers, the load takes them
        string tmp = Path.Combine(Path.GetTempPath(), $"kettle-mat-ahead-{Environment.ProcessId}.png");
        Kettle.Platform.GpuDevice.WritePng(tmp, [255, 0, 0, 255, 0, 0, 255, 255], 2, 1);
        byte[] png = File.ReadAllBytes(tmp), mat = MaterialFile.Write("Bark", "Universal Render Pipeline/Lit", 2000, [], [], [], [],
            [new("_BaseMap", "Assets/Props/bark.png")]);
        File.Delete(tmp);
        int matMainReads = 0, pictureReads = 0;
        var withMat = new Runtime
        {
            Deterministic = true,
            ReadFile = p =>
            {
                if (Environment.CurrentManagedThreadId == thread) Interlocked.Increment(ref matMainReads);
                if (p.EndsWith(".png")) Interlocked.Increment(ref pictureReads);
                return p.EndsWith(".mat") ? mat : p.EndsWith(".png") ? png : null;
            },
        };
        RenderModule.Register(withMat.Types);
        var matScene = new SceneData { Name = "mat" };
        var matHolder = new ObjectData { Id = ObjectId.New(), Name = "tree" };
        var matField = new ComponentData { Id = ObjectId.New(), Type = "Transform" };
        matField.Fields.Add(new("bark", Value.Of("Assets/Props/Bark.mat")));
        matHolder.Components.Add(matField);
        matScene.Insert(matHolder, 0);
        withMat.ReadAhead(matScene);
        var bark = withMat.Asset("Assets/Props/Bark.mat", typeof(Material)) as Material;
        Expect.That(bark?.GetTexture("_BaseMap") is Texture2D { width: 2, height: 1 }, "the material, with the picture it names");
        Expect.Equal(0, matMainReads, "the material and its picture read on workers, not on the thread that loads them");
        Expect.Equal(1, pictureReads, "the picture read once");
        Note.Add($"{N} vertices with colours and two UV channels: {made >> 10} KB to load ({perVertex} B a vertex); a material and its picture read ahead");
    }
}
