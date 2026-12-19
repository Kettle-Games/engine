using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 13: meshes and materials made in code, with Unity's API, as Bards' scripts make its grass, capes
/// and trees.</summary>
static class UnityMeshChecks
{
    static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;

    /// <summary>A pyramid: four red sides (sub-mesh 0, vertex colours half red) and a base (sub-mesh 1).</summary>
    static Mesh Pyramid()
    {
        var m = new Mesh { name = "pyramid" };
        Vector3 top = new(0, 1, 0), a = new(-0.5f, 0, -0.5f), b = new(-0.5f, 0, 0.5f), c = new(0.5f, 0, 0.5f), d = new(0.5f, 0, -0.5f);
        var verts = new List<Vector3> { a, top, d, d, top, c, c, top, b, b, top, a, a, d, c, b };
        m.SetVertices(verts);
        var colours = new List<Color>();
        for (int i = 0; i < 12; i++) colours.Add(new Color(1, 0.5f, 0.5f));
        for (int i = 0; i < 4; i++) colours.Add(Color.white);
        m.SetColors(colours);
        m.subMeshCount = 2;
        m.SetTriangles(new[] { 0, 1, 2, 3, 4, 5, 6, 7, 8, 9, 10, 11 }, 0);
        m.SetTriangles(new List<int> { 0, 1, 2, 0, 2, 3 }, 1, true, 12);
        m.RecalculateNormals();
        return m;
    }

    [Check("unity-meshes", Order = 46)]
    static void Meshes()
    {
        // a quad facing up, wound clockwise seen from above as in Unity
        var quad = new Mesh
        {
            vertices = [new(0, 0, 0), new(0, 0, 1), new(1, 0, 1), new(1, 0, 0)],
            triangles = [0, 1, 2, 0, 2, 3],
        };
        Expect.That(Near(quad.bounds.center, new(0.5f, 0, 0.5f)) && Near(quad.bounds.size, new(1, 0, 1)), $"setting triangles fits the bounds: {quad.bounds}");
        quad.RecalculateNormals();
        Expect.That(quad.normals.All(n => Near(n, Vector3.UnitY)), "normals of a clockwise quad point up");
        var copy = quad.vertices; copy[0] = new(9, 9, 9);
        Expect.That(Near(quad.vertices[0], Vector3.Zero), "vertices hands out a copy");
        Expect.Equal(0, quad.Data.BadTriangles(), "what the renderer gets winds the way its normals point");

        var p = Pyramid();
        Expect.Equal(2, p.subMeshCount, "two sub-meshes");
        Expect.Equal(12u, p.GetIndexCount(0), "sides' indices");
        Expect.Equal("12,13,14,12,14,15", string.Join(",", p.GetTriangles(1)), "baseVertex is added");
        var data = p.Data;
        Expect.Equal(2, data.SubMeshes.Count, "two ranges for the renderer");
        Expect.Equal(0, data.BadTriangles(), "the pyramid's triangles face out");
        Expect.That(MathF.Abs(p.SubMeshColor(0).g - 0.5f) < 1e-4f && p.SubMeshColor(1) == Color.white, "each sub-mesh gets its vertices' average colour");
        int version = data.Version;
        _ = p.Data;
        Expect.Equal(version, p.Data.Version, "an unchanged mesh isn't rebuilt");

        var both = new Mesh();
        both.CombineMeshes([
            new CombineInstance { mesh = quad, transform = Matrix4x4.Identity },
            new CombineInstance { mesh = quad, transform = Matrix4x4.CreateTranslation(2, 0, 0) },
        ], mergeSubMeshes: true);
        Expect.That(both.vertexCount == 8 && both.subMeshCount == 1 && Near(both.bounds.max, new(3, 0, 1)), $"combined: {both.vertexCount} vertices, bounds {both.bounds}");
        both.Clear();
        Expect.That(both.vertexCount == 0 && both.triangles.Length == 0, "cleared");

        // materials and shaders by name and property id
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        Expect.That(ReferenceEquals(lit, Shader.Find("Universal Render Pipeline/Lit")) && lit.name == "Universal Render Pipeline/Lit", "Find gives one shader per name");
        int id = Shader.PropertyToID("_WindStrength");
        Expect.Equal(id, Shader.PropertyToID("_WindStrength"), "PropertyToID is stable");
        Shader.SetGlobalFloat(id, 0.75f);
        Shader.SetGlobalVector("_WindDirection", new Vector4(1, 0, 0, 0));
        Expect.That(Shader.GetGlobalFloat("_WindStrength") == 0.75f && Shader.GetGlobalVector(Shader.PropertyToID("_WindDirection")).X == 1, "globals by id and by name");
        var red = new Material(lit) { name = "red" };
        red.SetColor("_BaseColor", Color.red);
        red.SetFloat("_Smoothness", 0.2f);
        Expect.That(red.color == Color.red && red.HasProperty("_Smoothness") && !red.HasProperty("_Nope") && red.GetFloat("_Smoothness") == 0.2f, "material values");
        var copyOfRed = new Material(red);
        copyOfRed.color = Color.green;
        Expect.That(red.color == Color.red && copyOfRed.GetColor("_BaseColor") == Color.green, "new Material(other) copies");

        // drawn by a MeshFilter and MeshRenderer added by a script
        using var rr = RenderChecks.NewRenderer(320, 180);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        rr.RenderAndRead(scene);
        int before = rr.Draws;
        var gem = scene.Spawn("Gem");
        gem.transform.position = new Vector3(0, 30, 0);
        gem.transform.localScale = new Vector3(2, 2, 2);
        gem.AddComponent<MeshFilter>().mesh = p;
        var mr = gem.AddComponent<MeshRenderer>();
        mr.sharedMaterials = [red, new Material(lit) { color = new Color(0.2f, 0.2f, 0.9f) }];
        rr.SetCamera(new Vector3(0, 31, -5), RenderChecks.Look(new Vector3(0, 31, -5), new Vector3(0, 30.7f, 0)), 40);
        var px = rr.RenderAndRead(scene);
        Expect.Equal(before + 2, rr.Draws, "one draw per sub-mesh");
        var (cr, cg, cb) = Px(px, 320, 160, 100);
        Expect.That(cr > 80 && cr > cg * 2 && cr > cb * 2, $"the side facing the camera is red, got ({cr}, {cg}, {cb})");
        // for the picture: from low down at the side, to show two sides and the blue base
        var eye = new Vector3(3.2f, 29.2f, -3.6f);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 30.6f, 0)), 50);
        GpuDevice.WritePng(Paths.Of("docs/status/m13-mesh.png"), rr.RenderAndRead(scene), 320, 180);
        rr.SetCamera(new Vector3(0, 31, -5), RenderChecks.Look(new Vector3(0, 31, -5), new Vector3(0, 30.7f, 0)), 40);
        Expect.That(mr.bounds.size.Y > 1.9f && Near(mr.bounds.center, new(0, 31, 0)), $"world bounds {mr.bounds}");

        // a property block lays a colour over the material, and the shared material is untouched
        var block = new MaterialPropertyBlock();
        block.SetColor("_BaseColor", new Color(0.1f, 0.9f, 0.1f));
        mr.SetPropertyBlock(block);
        px = rr.RenderAndRead(scene);
        (cr, cg, cb) = Px(px, 320, 160, 100);
        Expect.That(cg > cr * 2 && cg > cb * 2, $"the property block turns it green, got ({cr}, {cg}, {cb})");
        Expect.That(red.color == Color.red, "the material keeps its colour");

        // renderer.material is the renderer's own copy
        mr.SetPropertyBlock(null);
        mr.material.color = Color.white;
        Expect.That(red.color == Color.red && mr.sharedMaterial != red && mr.sharedMaterial.color == Color.white, "material copies, as in Unity");

        // a changed mesh is uploaded again; forceRenderingOff hides it
        var moved = p.vertices;
        for (int i = 0; i < moved.Length; i++) moved[i] += new Vector3(0, 0, 50);
        p.vertices = moved;
        px = rr.RenderAndRead(scene);
        (cr, cg, cb) = Px(px, 320, 160, 100);
        Expect.That(!(cr > 80 && cr > cg * 2), $"moved away: no longer red there, got ({cr}, {cg}, {cb})");
        mr.forceRenderingOff = true;
        rr.RenderAndRead(scene);
        Expect.Equal(before, rr.Draws, "forceRenderingOff draws nothing");
        rr.UseSceneCamera();

        // new GameObject(name, typeof(...)) becomes this
        var made = scene.Spawn("Made", typeof(MeshFilter), typeof(MeshRenderer), typeof(Transform));
        Expect.That(made.GetComponent<MeshFilter>() != null && made.GetComponent<MeshRenderer>() != null && made.components.Count == 3, "Spawn with component types");
        Note.Add($"a script-made pyramid with 2 sub-meshes, materials and a property block: {before + 2} draws");
    }

    static (byte r, byte g, byte b) Px(byte[] p, int w, int x, int y) { int i = (y * w + x) * 4; return (p[i], p[i + 1], p[i + 2]); }
}
