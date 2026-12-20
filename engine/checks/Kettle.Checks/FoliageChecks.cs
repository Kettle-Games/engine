using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' foliage ("Bards/Foliage": ScatterField's trees, drawn with Graphics.RenderMeshInstanced): leaf
/// cards cut out of a dab atlas and turned to the view, bark, wind, vertex shades and the shadows they cast.</summary>
static class FoliageChecks
{
    const int W = 640, H = 360;

    /// <summary>A small tree as Bards' TreeGenerator lays one out: a trunk (sub-mesh 0, bark) and a crown of leaf
    /// cards (sub-mesh 1). Each card's corners sit edge-on to a camera looking along +z (in the YZ plane), so only
    /// turning them toward the view shows them face on; UV channel 1 is the card's centre (w 1), channel 2 its corner,
    /// the vertex colour its shade (alpha: how near the crown's edge).</summary>
    internal static Mesh Tree(bool colours = true)
    {
        var vertices = new List<Vector3>(); var normals = new List<Vector3>(); var uvs = new List<Vector2>();
        var centres = new List<Vector4>(); var corners = new List<Vector2>(); var shades = new List<Color>();
        var trunk = new List<int>(); var leaves = new List<int>();
        // the trunk: a square post 0.3 m across, 2.2 m up
        const float t = 0.15f, top = 2.2f;
        Vector3[] faces = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitZ, -Vector3.UnitZ];
        foreach (var n in faces)
        {
            var across = Vector3.Cross(Vector3.UnitY, n);
            int s = vertices.Count;
            Vector3 c = n * t;
            vertices.AddRange([c - across * t, c - across * t + Vector3.UnitY * top, c + across * t + Vector3.UnitY * top, c + across * t]);
            for (int k = 0; k < 4; k++) { normals.Add(n); centres.Add(default); corners.Add(default); shades.Add(new Color(0.8f, 0.8f, 0.8f, 1)); }
            uvs.AddRange([new(0, 0), new(0, 1), new(1, 1), new(1, 0)]);
            trunk.AddRange([s, s + 1, s + 2, s, s + 2, s + 3]);
        }
        // the crown: cards over a ball 1.2 m round, centred 3 m up
        var rng = new Random(11);
        var crown = new Vector3(0, 3, 0);
        for (int i = 0; i < 70; i++)
        {
            var dir = Vector3.Normalize(new Vector3(rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1, rng.NextSingle() * 2 - 1));
            float depth = 0.5f + 0.5f * rng.NextSingle();
            var centre = crown + dir * 1.2f * depth;
            const float half = 0.45f;
            int s = vertices.Count;
            Vector2[] cs = [new(-half, -half), new(-half, half), new(half, half), new(half, -half)];
            float shade = 0.7f + 0.3f * (dir.Y * 0.5f + 0.5f);
            foreach (var cn in cs)
            {
                vertices.Add(centre + new Vector3(0, cn.Y, cn.X));   // edge-on to a view along +z
                normals.Add(dir);
                centres.Add(new Vector4(centre, 1));
                corners.Add(cn);
                shades.Add(new Color(shade, shade, shade, depth));
            }
            uvs.AddRange([new(0, 0), new(0, 1), new(1, 1), new(1, 0)]);
            leaves.AddRange([s, s + 1, s + 2, s, s + 2, s + 3]);
        }
        var mesh = new Mesh { name = "tree" };
        mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetUVs(0, uvs);
        mesh.SetUVs(1, centres); mesh.SetUVs(2, corners);
        if (colours) mesh.SetColors(shades);
        mesh.subMeshCount = 2;
        mesh.SetTriangles(trunk, 0); mesh.SetTriangles(leaves, 1);
        mesh.RecalculateBounds();
        return mesh;
    }

    /// <summary>A leaf card's cut-out: a round dab (coverage in alpha), or the whole card.</summary>
    static Texture2D Dab(bool round)
    {
        var tex = new Texture2D(64, 64) { name = round ? "leaf dab" : "leaf card" };
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                float dx = (x + 0.5f) / 32 - 1, dy = (y + 0.5f) / 32 - 1;
                float a = round ? Math.Clamp((0.8f - MathF.Sqrt(dx * dx + dy * dy)) * 20 + 0.5f, 0, 1) : 1;
                tex.SetPixel(x, y, new Color(0.9f, 0.9f, 0.9f, a));
            }
        tex.Apply();
        return tex;
    }

    /// <summary>Trees standing in rows in front of the camera, each its own size and turn.</summary>
    static Matrix4x4[] Grove()
    {
        var rng = new Random(5);
        var list = new List<Matrix4x4>();
        for (int row = 0; row < 3; row++)
            for (int k = 0; k < 6; k++)
            {
                float s = 0.8f + 0.4f * rng.NextSingle();
                list.Add(Matrix4x4.CreateScale(s) * Matrix4x4.CreateTranslation(-7.5f + k * 3 + row * 1.2f, 0, 3 + row * 4));
            }
        return list.ToArray();
    }

    static int Changed(byte[] a, byte[] b, int threshold = 12)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= threshold) n++;
        return n;
    }

    /// <summary>Pixels that changed from the bare valley and are green (leaves) or brown (bark).</summary>
    static (int green, int brown, double luma) Kinds(byte[] px, byte[] bare)
    {
        int green = 0, brown = 0; double luma = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (Math.Abs(px[i] - bare[i]) + Math.Abs(px[i + 1] - bare[i + 1]) + Math.Abs(px[i + 2] - bare[i + 2]) < 12) continue;
            int r = px[i], g = px[i + 1], b = px[i + 2];
            if (g > r * 1.15 && g > b * 1.3) { green++; luma += g; }
            else if (r > g && g > b && r > b * 1.3) brown++;
        }
        return (green, brown, green == 0 ? 0 : luma / green);
    }

    [Check("render-foliage", Order = 42)]
    static void Foliage()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 2.2f, -9);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 2.2f, 6)), 55);
        var tree = Tree();
        var grove = Grove();
        var dab = Dab(true);

        var bark = new Material(Shader.Find("Bards/Foliage")) { name = "bark", enableInstancing = true };
        bark.SetColor("_BaseColor", new Color(0.45f, 0.3f, 0.2f));
        bark.SetFloat("_MarkAmount", 0);
        var leaves = new Material(Shader.Find("Bards/Foliage")) { name = "leaves", enableInstancing = true };
        leaves.SetFloat("_Leaves", 1); leaves.EnableKeyword("_LEAVES");
        leaves.SetTexture("_BaseMap", dab);
        leaves.SetColor("_LeafColor0", new Color(0.31f, 0.56f, 0.18f));
        leaves.SetFloat("_Cull", 0);
        leaves.SetFloat("_Flutter", 0);
        leaves.SetFloat("_Billboard", 1);
        leaves.SetFloat("_WindSway", 1); leaves.SetFloat("_WindHeight", 4);
        bark.SetFloat("_WindSway", 1); bark.SetFloat("_WindHeight", 4);
        Shader.SetGlobalVector("_BardsWind", Vector4.Zero);
        Shader.SetGlobalFloat("_GrassBenderCount", 0);

        byte[] Draw(Mesh mesh, bool shadows = true, Matrix4x4[] at = null)
        {
            r.Step();
            if (mesh != null)
            {
                var mode = shadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
                Graphics.RenderMeshInstanced(new RenderParams(bark) { shadowCastingMode = mode }, mesh, 0, at ?? grove);
                Graphics.RenderMeshInstanced(new RenderParams(leaves) { shadowCastingMode = mode }, mesh, 1, at ?? grove);
            }
            return rr.RenderAndRead(scene);
        }
        var bare = Draw(null);
        var px = Draw(tree);
        GpuDevice.WritePng(Paths.Of("docs/status/render/foliage.png"), px, W, H);
        Expect.That(rr.FoliageCopies == grove.Length * 2, $"copies drawn with the foliage shader: {rr.FoliageCopies}");
        var (green, brown, luma) = Kinds(px, bare);
        Expect.That(green > W * H / 20, $"green crowns: {green} pixels");
        Expect.That(brown > 400, $"brown trunks: {brown} pixels");

        // the cards turn to the view: edge-on in the mesh (one tree straight ahead), face on when drawn
        Matrix4x4[] ahead = [Matrix4x4.CreateTranslation(0, 0, 0)];
        int faceOn = Kinds(Draw(tree, at: ahead), bare).green;
        leaves.SetFloat("_Billboard", 0);
        var edgeOn = Kinds(Draw(tree, at: ahead), bare).green;
        leaves.SetFloat("_Billboard", 1);
        Expect.That(faceOn > edgeOn * 3, $"cards turned to the camera: {faceOn} leaf pixels against {edgeOn} edge-on");

        // cut out by the dab's alpha: round dabs cover less than whole cards
        leaves.SetTexture("_BaseMap", Dab(false));
        var wholePx = Draw(tree);
        var whole = Kinds(wholePx, bare).green;
        leaves.SetTexture("_BaseMap", dab);
        Expect.That(green < whole * 0.9, $"cut out by the atlas: {green} leaf pixels against {whole} for whole cards");

        // the vertex colours shade the leaves (the mesh's extras reach the shader)
        var plain = Kinds(Draw(Tree(colours: false)), bare);
        Expect.That(luma < plain.luma - 4, $"vertex shades darken the leaves: {luma:F0} against {plain.luma:F0} unshaded");

        // still air without flutter keeps still; a gust moves them
        var still1 = Draw(tree); var still2 = Draw(tree);
        Expect.That(still1.AsSpan().SequenceEqual(still2), "still air: the same picture frame to frame");
        Shader.SetGlobalVector("_BardsWind", new Vector4(0.3f, 0.1f, 0, 0.3f));
        var gust1 = Draw(tree);
        Shader.SetGlobalVector("_BardsWind", new Vector4(0.3f, 0.1f, 2.5f, 0.3f));
        var gust2 = Draw(tree);
        Shader.SetGlobalVector("_BardsWind", Vector4.Zero);
        int moved = Changed(gust1, gust2);
        Expect.That(moved > W * H / 100, $"a gust sways the trees: {moved} pixels change");

        // they cast shadows, cut out as the leaves are
        var unshadowed = Draw(tree, shadows: false);
        int Shade(byte[] p) { int n = 0; for (int i = 0; i < p.Length; i += 4) if (p[i] + p[i + 1] + p[i + 2] + 30 < unshadowed[i] + unshadowed[i + 1] + unshadowed[i + 2]) n++; return n; }
        int shade = Shade(px), wholeShade = Shade(wholePx);
        Expect.That(shade > 2000, $"the trees cast shadows: {shade} pixels darker");
        Expect.That(shade < wholeShade, $"the shadows are cut out as the leaves are: {shade} pixels against {wholeShade} for whole cards");

        // a MeshRenderer on the foliage shader draws the same way
        var one = scene.Spawn("Tree");
        one.transform.position = new Vector3(0, 0, -3);
        one.AddComponent<MeshFilter>().sharedMesh = tree;
        one.AddComponent<MeshRenderer>().sharedMaterials = [bark, leaves];
        Draw(null);
        Expect.That(rr.FoliageCopies == 2, $"a MeshRenderer's tree draws with the foliage shader: {rr.FoliageCopies} copies");
        one.SetActive(false);

        // nothing allocated a frame
        var into = new byte[W * H * 4];
        var rpBark = new RenderParams(bark) { shadowCastingMode = ShadowCastingMode.On };
        var rpLeaves = new RenderParams(leaves) { shadowCastingMode = ShadowCastingMode.On };
        for (int f = 0; f < 3; f++) { r.Step(); Graphics.RenderMeshInstanced(rpBark, tree, 0, grove); Graphics.RenderMeshInstanced(rpLeaves, tree, 1, grove); rr.RenderAndRead(scene, into); }
        long bytes = 0;
        for (int f = 0; f < 10; f++)
        {
            r.Step();
            long at = GC.GetAllocatedBytesForCurrentThread();
            Graphics.RenderMeshInstanced(rpBark, tree, 0, grove);
            Graphics.RenderMeshInstanced(rpLeaves, tree, 1, grove);
            rr.RenderAndRead(scene, into);
            bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.That(bytes <= 1024, $"10 frames of trees allocate {bytes} B");
        Note.Add($"{grove.Length} trees: {green} leaf px (one tree {faceOn} turned, {edgeOn} not, {whole} uncut), {brown} bark px, {shade} px of shadow ({wholeShade} uncut); a gust moves {moved} px; {bytes} B over 10 frames");
    }

    [Check("render-mesh-extras", Order = 42)]
    static void Extras()
    {
        // a mesh's colours and UV channels 1, 2 reach MeshData and survive a .kmodel
        var data = Tree().Data;
        Expect.That(data.HasExtras, $"extras for every vertex: {data.Extras.Count} of {data.Vertices.Count}");
        var card = data.Extras[^1];
        Expect.That(card.Uv1.W == 1 && MathF.Abs(card.Uv2.X) == 0.45f, $"a card's centre and corner: {card.Uv1}, {card.Uv2}");
        var model = new ModelData { Name = "tree" };
        model.Meshes.Add(data);
        model.Nodes.Add(new ModelNode { Name = "tree", Parent = -1, Mesh = 0, Local = Matrix4x4.Identity });
        var back = ModelFormat.Read(ModelFormat.Write(model), "tree").Meshes[0];
        Expect.That(back.Extras.Count == data.Extras.Count && back.Extras[^1].Equals(card), "the extras survive a .kmodel");
        Expect.That(!Tree().Data.Extras.SequenceEqual(new Mesh().Data.Extras) && new Mesh().Data.Extras.Count == 0, "a mesh without them has none");
    }
}
