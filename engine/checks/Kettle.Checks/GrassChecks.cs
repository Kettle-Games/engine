using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' grass ("Bards/Grass", drawn by GrassField with Graphics.RenderMeshInstanced) and shaders Kettle
/// can't run.</summary>
static class GrassChecks
{
    const int W = 640, H = 360;

    /// <summary>A clump of blades fanning out, 1 m tall: uv.x each blade's random, uv.y how far up it the vertex is.</summary>
    internal static Mesh Tuft()
    {
        var rng = new Random(7);
        var vertices = new List<Vector3>(); var uvs = new List<Vector2>(); var normals = new List<Vector3>(); var triangles = new List<int>();
        for (int b = 0; b < 12; b++)
        {
            float ring = MathF.Sqrt((b + 0.5f) / 12), angle = b * 2.4f;
            var outward = new Vector3(MathF.Cos(angle), 0, MathF.Sin(angle));
            var side = Vector3.Cross(Vector3.UnitY, outward);
            float height = 1 - 0.4f * ring, lean = 0.5f * ring, width = 0.05f;
            var root = outward * 0.12f * ring;
            Vector3 At(float s) => root + outward * (height * lean * s * s) + Vector3.UnitY * (height * s);
            int start = vertices.Count;
            Vector3 a0 = At(0), a1 = At(0.55f), a2 = At(1);
            vertices.AddRange([a0 - side * width, a0 + side * width, a1 - side * width * 0.7f, a1 + side * width * 0.7f, a2]);
            float seed = rng.NextSingle();
            uvs.AddRange([new(seed, 0), new(seed, 0), new(seed, a1.Y), new(seed, a1.Y), new(seed, a2.Y)]);
            for (int k = 0; k < 5; k++) normals.Add(Vector3.UnitY);
            triangles.AddRange([start, start + 1, start + 2, start + 2, start + 1, start + 3, start + 2, start + 3, start + 4]);
        }
        var mesh = new Mesh { name = "tuft" };
        mesh.SetVertices(vertices); mesh.SetNormals(normals); mesh.SetUVs(0, uvs); mesh.SetTriangles(triangles, 0);
        return mesh;
    }

    /// <summary>Tufts over a patch of the valley, each its own height and rank (width ÷ height, 0.8..1.2).</summary>
    internal static Matrix4x4[] Field(int count, float x0, float x1, float z0, float z1)
    {
        var rng = new Random(3);
        var m = new Matrix4x4[count];
        for (int i = 0; i < count; i++)
        {
            float h = 0.35f + rng.NextSingle() * 0.2f, rank = 0.8f + rng.NextSingle() * 0.4f;
            m[i] = Matrix4x4.CreateScale(h * rank, h, h * rank) * Matrix4x4.CreateRotationY(rng.NextSingle() * 6.28f)
                * Matrix4x4.CreateTranslation(x0 + (x1 - x0) * rng.NextSingle(), 0, z0 + (z1 - z0) * rng.NextSingle());
        }
        return m;
    }

    static Texture2D Ground(Color a, Color b)
    {
        var t = new Texture2D(32, 32) { name = "ground colour" };
        for (int y = 0; y < 32; y++) for (int x = 0; x < 32; x++) t.SetPixel(x, y, Color.Lerp(a, b, (x + y) / 62f));
        t.Apply();
        return t;
    }

    static (double r, double g, double b, int n) Mean(byte[] px, byte[] bare)
    {
        double r = 0, g = 0, b = 0; int n = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            if (Math.Abs(px[i] - bare[i]) + Math.Abs(px[i + 1] - bare[i + 1]) + Math.Abs(px[i + 2] - bare[i + 2]) < 12) continue;
            r += px[i]; g += px[i + 1]; b += px[i + 2]; n++;
        }
        return n == 0 ? (0, 0, 0, 0) : (r / n, g / n, b / n, n);
    }

    [Check("render-grass", Order = 42)]
    static void Grass()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 1.4f, -6);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 0, 4)), 55);
        var tuft = Tuft();
        var field = Field(6000, -9, 9, -4, 14);

        var green = Ground(new Color(0.30f, 0.52f, 0.16f), new Color(0.42f, 0.55f, 0.2f));
        var material = new Material(Shader.Find("Bards/Grass")) { name = "grass", enableInstancing = true };
        material.SetTexture("_GroundTex", green);
        material.SetVector("_GroundRect", new Vector4(-20, -20, 1 / 40f, 1 / 40f));
        material.SetColor("_TipTint", new Color(1, 0.96f, 0.78f));
        var rp = new RenderParams(material) { shadowCastingMode = ShadowCastingMode.Off, receiveShadows = true };
        Shader.SetGlobalVector("_BardsWind", Vector4.Zero);

        byte[] Draw(Material mat)
        {
            r.Step();
            if (mat != null) Graphics.RenderMeshInstanced(new RenderParams(mat) { shadowCastingMode = ShadowCastingMode.Off }, tuft, 0, field);
            return rr.RenderAndRead(scene);
        }
        var bare = Draw(null);
        var px = Draw(material);
        GpuDevice.WritePng(Paths.Of("docs/status/render/grass.png"), px, W, H);
        Expect.That(rr.GrassTufts == field.Length, $"tufts drawn with the grass shader: {rr.GrassTufts}");
        var (gr, gg, gb, n) = Mean(px, bare);
        Expect.That(n > W * H / 8, $"the field shows: {n} pixels");
        Expect.That(gg > gr * 1.15 && gg > gb * 1.4 && gr + gg + gb < 600, $"green from the ground under it, not white: ({gr:F0}, {gg:F0}, {gb:F0})");

        // the colour comes from the ground's map: a dry, red-brown ground makes red-brown grass
        material.SetTexture("_GroundTex", Ground(new Color(0.55f, 0.32f, 0.15f), new Color(0.6f, 0.35f, 0.18f)));
        var dry = Mean(Draw(material), bare);
        Expect.That(dry.r > dry.g && dry.r > gr + 20, $"a brown ground browns it: ({dry.r:F0}, {dry.g:F0}, {dry.b:F0})");
        material.SetTexture("_GroundTex", green);

        // the wind (Bards' _BardsWind, from its Atmosphere) sways it; still air with no sway keeps it still
        material.SetVector("_Sway", Vector4.Zero);
        var still1 = Draw(material); var still2 = Draw(material);
        Expect.That(still1.AsSpan().SequenceEqual(still2), "still air: the same picture frame to frame");
        Shader.SetGlobalVector("_BardsWind", new Vector4(0.25f, 0.1f, 0, 0.3f));
        var gust1 = Draw(material);
        Shader.SetGlobalVector("_BardsWind", new Vector4(0.25f, 0.1f, 2.5f, 0.3f));
        var gust2 = Draw(material);
        int moved = 0;
        for (int i = 0; i < gust1.Length; i += 4) if (Math.Abs(gust1[i + 1] - gust2[i + 1]) > 8) moved++;
        Expect.That(moved > W * H / 100, $"a gust moves the blades: {moved} pixels change");
        GpuDevice.WritePng(Path.Combine(Paths.Scratch("grass"), "gust.png"), gust2, W, H);

        // a body pushes the grass apart (GrassBender's globals)
        Shader.SetGlobalVector("_BardsWind", Vector4.Zero);
        var benders = new Vector4[16]; benders[0] = new Vector4(0, 0, 2, 1.2f);
        Shader.SetGlobalVectorArray("_GrassBenders", benders);
        Shader.SetGlobalFloat("_GrassBenderCount", 1);
        var pushed = Draw(material);
        Shader.SetGlobalFloat("_GrassBenderCount", 0);
        int parted = 0;
        for (int i = 0; i < pushed.Length; i += 4) if (Math.Abs(pushed[i + 1] - still1[i + 1]) > 8) parted++;
        Expect.That(parted > 200, $"a bender parts the grass: {parted} pixels");

        // tufts thin out and shrink away with distance
        material.SetVector("_Fade", new Vector4(3, 9, 3, 1));
        material.SetVector("_Thin", new Vector4(6, 0.35f, 0.75f, 7));
        var thinPx = Draw(material);
        GpuDevice.WritePng(Path.Combine(Paths.Scratch("grass"), "thinned.png"), thinPx, W, H);
        int Far(byte[] p) { int c = 0; for (int i = 0; i < W * 185 * 4; i += 4) if (Math.Abs(p[i] - bare[i]) + Math.Abs(p[i + 1] - bare[i + 1]) + Math.Abs(p[i + 2] - bare[i + 2]) >= 12) c++; return c; }
        int farAll = Far(px), farThinned = Far(thinPx);
        Expect.That(farThinned < farAll / 4, $"thinned past 3 m, gone by 9 m: {farThinned} far pixels against {farAll}");
        material.SetVector("_Fade", new Vector4(25, 55, 20, 8));
        material.SetVector("_Thin", new Vector4(55, 0.35f, 0.75f, 70));

        // nothing allocated a frame
        var into = new byte[W * H * 4];
        for (int f = 0; f < 3; f++) { r.Step(); Graphics.RenderMeshInstanced(rp, tuft, 0, field); rr.RenderAndRead(scene, into); }
        long bytes = 0;
        for (int f = 0; f < 10; f++)
        {
            r.Step();
            long at = GC.GetAllocatedBytesForCurrentThread();
            Graphics.RenderMeshInstanced(rp, tuft, 0, field);
            rr.RenderAndRead(scene, into);
            bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.That(bytes <= 1024, $"10 frames of grass allocate {bytes} B");
        Note.Add($"{field.Length} tufts, ground-coloured ({gr:F0}, {gg:F0}, {gb:F0}); a gust moves {moved} px, a bender parts {parted} px; {bytes} B over 10 frames");
    }

    [Check("render-unknown-shader", Order = 42)]
    static void UnknownShader()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 1.6f, -6);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1, 0)), 50);
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        // a shader Kettle can't run, with a colour under its own name: drawn in that colour, not white
        var odd = new Material(Shader.Find("Bards/Not A Real Shader"));
        odd.SetColor("_TopColor", new Color(0.8f, 0.1f, 0.1f));
        int logged = 0;
        void Count(string level, string line) { if (line.Contains("not yet: shader \"Bards/Not A Real Shader\"")) logged++; }
        Log.Written += Count;
        try
        {
            for (int f = 0; f < 3; f++)
            {
                r.Step();
                Graphics.RenderMesh(new RenderParams(odd), cube, 0, Matrix4x4.CreateTranslation(0, 1, 0));
                var px = rr.RenderAndRead(scene);
                if (f < 2) continue;
                int i = (H / 2 * W + W / 2) * 4;
                Expect.That(px[i] > px[i + 1] * 2 && px[i] > px[i + 2] * 2, $"drawn in its own colour: ({px[i]}, {px[i + 1]}, {px[i + 2]})");
            }
            // none at all: a mid grey, not white
            var bare = new Material(Shader.Find("Bards/Not A Real Shader"));
            r.Step();
            Graphics.RenderMesh(new RenderParams(bare), cube, 0, Matrix4x4.CreateTranslation(0, 1, 0));
            var grey = rr.RenderAndRead(scene);
            int c = (H / 2 * W + W / 2) * 4;
            Expect.That(grey[c] < 200 && Math.Abs(grey[c] - grey[c + 2]) < 40, $"no colour: grey ({grey[c]}, {grey[c + 1]}, {grey[c + 2]})");
            // a colour the script sets wins
            bare.color = Color.blue;
            r.Step();
            Graphics.RenderMesh(new RenderParams(bare), cube, 0, Matrix4x4.CreateTranslation(0, 1, 0));
            var blue = rr.RenderAndRead(scene);
            Expect.That(blue[c + 2] > blue[c] * 2, $"its own colour once set: ({blue[c]}, {blue[c + 1]}, {blue[c + 2]})");
            // a full-screen effect Kettle can't run isn't drawn at all (drawn lit, it would cover the view)
            r.Step();
            var empty = rr.RenderAndRead(scene);
            var fog = new Material(Shader.Find("Bards/Ground Fog"));
            r.Step();
            Graphics.RenderMesh(new RenderParams(fog), cube, 0, Matrix4x4.CreateScale(20) * Matrix4x4.CreateTranslation(0, 1, 0));
            var withFog = rr.RenderAndRead(scene);
            Expect.That(withFog.AsSpan().SequenceEqual(empty), "Bards/Ground Fog isn't drawn");
        }
        finally { Log.Written -= Count; }
        Expect.Equal(1, logged, "\"not yet\" logged once for the shader");
        Note.Add("an unknown shader draws its first colour (else grey), logged once; Bards/Ground Fog isn't drawn");
    }
}
