using System.Numerics;
using Kettle.Platform;
using Kettle.Render;
using BlendMode = Kettle.Render.BlendMode;

namespace Kettle.Checks;

/// <summary>The render lane's Unity API for Bards: pipeline callbacks, Graphics.RenderMesh, property blocks, cameras,
/// render textures, lights, enums, renderers and volumes, each with Unity's names and meanings.</summary>
static class RenderApiChecks
{
    const int W = 320, H = 180;

    /// <summary>The valley (camera at (0, 1.7, -10) looking down +Z, a sun, grass) and a renderer for it.</summary>
    static (SceneRenderer rr, Runtime r, LiveScene scene) Valley()
    {
        var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        return (rr, r, scene);
    }

    static Entity Find(LiveScene scene, string name) => scene.Entities.First(e => e.name == name);

    static (int r, int g, int b) Px(byte[] p, int x, int y) { int i = (y * W + x) * 4; return (p[i], p[i + 1], p[i + 2]); }
    static bool Red((int r, int g, int b) c) => c.r > 90 && c.r > c.g * 2 && c.r > c.b * 2;
    static bool Blue((int r, int g, int b) c) => c.b > 90 && c.b > c.r * 2 && c.b > c.g * 1.5f;

    static Material Lit(Color c) => new(Shader.Find("Universal Render Pipeline/Lit")) { color = c };

    static readonly List<string> order = new();
    static Camera seen;
    static Entity moved;
    static void BeginContext(ScriptableRenderContext ctx, List<Camera> cameras) => order.Add($"begin context {cameras.Count}");
    static void BeginCamera(ScriptableRenderContext ctx, Camera c) { order.Add("begin camera"); seen = c; if (moved != null) moved.transform.position = new Vector3(0, 1.7f, -6); }
    static void EndCamera(ScriptableRenderContext ctx, Camera c) => order.Add("end camera");
    static void EndContext(ScriptableRenderContext ctx, List<Camera> cameras) => order.Add("end context");
    static void Throws(ScriptableRenderContext ctx, Camera c) => throw new InvalidOperationException("a broken handler");
    static int quiet;
    static void Quiet(ScriptableRenderContext ctx, Camera c) => quiet++;

    [Check("render-callbacks", Order = 41, Errors = ["a broken handler"])]
    static void Callbacks()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var cam = Find(scene, "Camera").GetComponent<Camera>();
        // a red cube parked out of sight; the camera callback brings it in front of the camera before the frame
        moved = scene.Spawn("Moved");
        moved.transform.position = new Vector3(0, -50, 0);
        moved.AddComponent<Shape>().color = Color.red;
        RenderPipelineManager.beginContextRendering += BeginContext;
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        RenderPipelineManager.endCameraRendering += EndCamera;
        RenderPipelineManager.endContextRendering += EndContext;
        try
        {
            var px = rr.RenderAndRead(scene);
            Expect.Equal("begin context 1, begin camera, end camera, end context", string.Join(", ", order), "callback order");
            Expect.That(ReferenceEquals(seen, cam), "beginCameraRendering gets the camera being drawn");
            Expect.That(Red(Px(px, W / 2, H / 2)), $"what the callback moved shows the same frame: {Px(px, W / 2, H / 2)}");
        }
        finally
        {
            RenderPipelineManager.beginContextRendering -= BeginContext;
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            RenderPipelineManager.endCameraRendering -= EndCamera;
            RenderPipelineManager.endContextRendering -= EndContext;
            moved = null;
        }
        // a handler that throws is logged and the frame goes on
        int errors = Log.Errors;
        RenderPipelineManager.beginCameraRendering += Throws;
        try { rr.RenderAndRead(scene); }
        finally { RenderPipelineManager.beginCameraRendering -= Throws; }
        Expect.Equal(errors + 1, Log.Errors, "the throwing handler is logged");
        // no camera: the context callbacks still run, with no cameras
        order.Clear();
        RenderPipelineManager.beginContextRendering += BeginContext;
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        cam.enabled = false;
        try { rr.RenderAndRead(scene); }
        finally { RenderPipelineManager.beginContextRendering -= BeginContext; RenderPipelineManager.beginCameraRendering -= BeginCamera; cam.enabled = true; }
        Expect.Equal("begin context 0", string.Join(", ", order), "without a camera");
        // with a handler on, frames still allocate nothing
        RenderPipelineManager.beginCameraRendering += Quiet;
        var into = new byte[W * H * 4];
        rr.RenderAndRead(scene, into);
        AllocProbe.Reset();
        var perFrame = new long[20];
        long bytes = 0;
        for (int i = 0; i < 20; i++) { AllocProbe.Start(); rr.RenderAndRead(scene, into); bytes += perFrame[i] = AllocProbe.Stop(); }
        RenderPipelineManager.beginCameraRendering -= Quiet;
        Expect.That(quiet == 21 && bytes <= 480, $"20 frames with a handler: {quiet} calls, {bytes} B (by frame: {string.Join(" ", perFrame)}; {AllocProbe.Describe()})");
        Note.Add($"begin/end context and camera in order, around each frame; {bytes} B over 20 frames");
    }

    struct Instance { public Matrix4x4 objectToWorld; public uint tag; }

    [Check("render-graphics", Order = 41)]
    static void GraphicsDraws()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        int baseline = Count(rr.RenderAndRead(scene));
        int before = rr.Draws;

        // one mesh, this frame, at a matrix
        var red = new RenderParams(Lit(Color.red));
        Graphics.RenderMesh(red, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        var px = rr.RenderAndRead(scene);
        Expect.That(Red(Px(px, W / 2, H / 2)) && rr.Draws == before + 1, $"RenderMesh draws a red cube: {Px(px, W / 2, H / 2)}, {rr.Draws - before} draws");
        Expect.That(Count(rr.RenderAndRead(scene)) > baseline, "a second render of the same frame draws it again (every camera that frame)");
        // a property block over the material
        var props = new MaterialPropertyBlock();
        props.SetColor("_BaseColor", Color.blue);
        Graphics.RenderMesh(new RenderParams(Lit(Color.red)) { matProps = props }, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        // the next frame: last frame's calls are gone
        r.Step();
        px = rr.RenderAndRead(scene);
        Expect.That(rr.Draws == before && !Red(Px(px, W / 2, H / 2)), $"the next frame starts empty: {rr.Draws - before} draws");

        // instanced: a row of five, from matrices and from structs with the matrix first
        var row = new Matrix4x4[7];
        for (int i = 0; i < row.Length; i++) row[i] = Matrix4x4.CreateScale(0.5f) * Matrix4x4.CreateTranslation(-1.5f + i * 0.75f - 0.75f, 1.2f, -6);
        Graphics.RenderMeshInstanced(red, cube, 0, row, 5, 1);
        px = rr.RenderAndRead(scene);
        Expect.That(rr.Draws == before + 1 && rr.Instances == 5, $"instanceCount 5 from startInstance 1: {rr.Instances} copies in {rr.Draws - before} instanced draw");
        int reds = 0;
        for (int x = 0; x < W; x++) if (Red(Px(px, x, (int)(H * 0.62f)))) reds++;
        var structs = new Instance[3];
        for (int i = 0; i < 3; i++) structs[i] = new Instance { objectToWorld = Matrix4x4.CreateTranslation(-2 + i * 2, 2.6f, -4), tag = (uint)i };
        var blue = new RenderParams(Lit(Color.blue)) { shadowCastingMode = ShadowCastingMode.On };
        Graphics.RenderMeshInstanced(blue, cube, 0, structs);
        px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/render/graphics-rendermesh.png"), px, W, H);
        Expect.That(rr.Draws == before + 2 && rr.Instances == 8, $"and three from structs: {rr.Instances} copies in {rr.Draws - before} draws");
        Expect.That(Blue(Px(px, W / 2, (int)(H * 0.3f))), $"the struct instances are blue: {Px(px, W / 2, (int)(H * 0.3f))}");

        // only for a named camera, and only on layers the camera sees
        var other = scene.Spawn("Other").AddComponent<Camera>();
        other.enabled = false;
        r.Step();
        Graphics.RenderMesh(new RenderParams(Lit(Color.red)) { camera = other }, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        Graphics.RenderMesh(new RenderParams(Lit(Color.red)) { layer = 5 }, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        var main = Find(scene, "Camera").GetComponent<Camera>();
        main.cullingMask = ~(1 << 5);
        rr.RenderAndRead(scene);
        Expect.Equal(before, rr.Draws, "another camera's draw and a hidden layer's draw aren't drawn");
        main.cullingMask = -1;
        rr.RenderAndRead(scene);
        Expect.Equal(before + 1, rr.Draws, "the layer shows once the mask has it");

        // no allocation, frame after frame, once the queue has grown
        var into = new byte[W * H * 4];
        long bytes = 0;
        for (int f = 0; f < 25; f++)
        {
            r.Step();   // the game's frame isn't what's measured
            long at = GC.GetAllocatedBytesForCurrentThread();
            Graphics.RenderMeshInstanced(red, cube, 0, row);
            rr.RenderAndRead(scene, into);
            if (f >= 5) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.That(bytes <= 1024, $"20 frames of instanced draws allocate {bytes} B");
        Note.Add($"RenderMesh, RenderMeshInstanced (matrices and structs, count and start), per-camera and per-layer; {reds} px of the red row; {bytes} B over 20 frames");
    }

    [Check("render-instancing", Order = 41)]
    static void Instancing()
    {
        const int Wi = 640, Hi = 360, Side = 64;
        using var rr = RenderChecks.NewRenderer(Wi, Hi);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        // a field of blades: leaning, turned and sized at random, each its own green
        var rng = new Random(11);
        var blades = new Matrix4x4[Side * Side];
        var greens = new Vector4[blades.Length];
        for (int i = 0; i < blades.Length; i++)
        {
            float x = -4 + 8f * (i % Side) / Side + rng.NextSingle() * 0.1f, z = -6 + 8f * (i / Side) / Side + rng.NextSingle() * 0.1f;
            float h = 0.25f + rng.NextSingle() * 0.35f;
            blades[i] = Matrix4x4.CreateScale(0.04f, h, 0.025f) * Matrix4x4.CreateTranslation(0, h / 2, 0) * Matrix4x4.CreateRotationZ((rng.NextSingle() - 0.5f) * 0.5f)
                * Matrix4x4.CreateRotationY(rng.NextSingle() * 6.28f) * Matrix4x4.CreateTranslation(x, 0, z);
            greens[i] = new Vector4(0.15f + rng.NextSingle() * 0.25f, 0.45f + rng.NextSingle() * 0.4f, 0.05f + rng.NextSingle() * 0.1f, 1);
        }
        var props = new MaterialPropertyBlock();
        props.SetVectorArray("_BaseColor", greens);
        var grass = new RenderParams(Lit(Color.white)) { matProps = props, shadowCastingMode = ShadowCastingMode.On };

        double Frame(bool instanced, out byte[] px, out int draws, out int shadowDraws)
        {
            rr.Instancing = instanced;
            for (int f = 0; f < 3; f++) { r.Step(); Graphics.RenderMeshInstanced(grass, cube, 0, blades); rr.Render(scene); }
            rr.Device.WaitIdle();
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int f = 0; f < 10; f++) { r.Step(); Graphics.RenderMeshInstanced(grass, cube, 0, blades); rr.Render(scene); }
            rr.Device.WaitIdle();
            double ms = sw.Elapsed.TotalMilliseconds / 10;
            r.Step(); Graphics.RenderMeshInstanced(grass, cube, 0, blades);
            px = rr.RenderAndRead(scene);
            draws = rr.Draws; shadowDraws = rr.ShadowDraws;
            return ms;
        }
        double one = Frame(false, out var single, out int singleDraws, out int singleShadows);
        double inst = Frame(true, out var batched, out int batchedDraws, out int batchedShadows);
        GpuDevice.WritePng(Paths.Of("docs/status/render/instancing.png"), batched, Wi, Hi);
        Expect.That(rr.Instances == blades.Length && rr.InstancedDraws == blades.Length / SceneRenderer.InstanceGroup,
            $"{rr.Instances} copies in {rr.InstancedDraws} instanced draws");
        Expect.That(batchedDraws < singleDraws - blades.Length + 32, $"draws: {batchedDraws} instanced against {singleDraws} one by one");

        // the same picture: positions, normals (cofactors against the inverse transpose), tints and shadows
        double sum = 0; int far = 0, green = 0;
        for (int i = 0; i < batched.Length; i += 4)
        {
            int d = Math.Max(Math.Abs(batched[i] - single[i]), Math.Max(Math.Abs(batched[i + 1] - single[i + 1]), Math.Abs(batched[i + 2] - single[i + 2])));
            sum += d; if (d > 16) far++;
            if (batched[i + 1] > batched[i] + 20 && batched[i + 1] > batched[i + 2] + 40) green++;
        }
        double mean = sum / (Wi * Hi);
        Expect.That(mean < 0.5 && far < Wi * Hi / 500, $"instanced against one by one: {mean:F2}/255 mean, {far} pixels more than 16 off");
        Expect.That(green > Wi * Hi / 20, $"the field shows: {green} green pixels");

        // nothing allocated a frame once grown
        var into = new byte[Wi * Hi * 4];
        long bytes = 0;
        for (int f = 0; f < 25; f++)
        {
            r.Step();
            long at = GC.GetAllocatedBytesForCurrentThread();
            Graphics.RenderMeshInstanced(grass, cube, 0, blades);
            rr.RenderAndRead(scene, into);
            if (f >= 5) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.Equal(0L, bytes, "bytes allocated over 20 frames of 4096 instanced blades");
        Note.Add($"{blades.Length} blades: {batchedDraws} draws ({batchedShadows} shadow) and {inst:F1} ms a frame instanced, {singleDraws} draws ({singleShadows} shadow) and {one:F1} ms one by one (lavapipe, {Wi}x{Hi}); {mean:F2}/255 apart; 0 B");
    }


    [Check("unity-lods", Order = 41)]
    static void Lods()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var tree = scene.Spawn("Tree");
        tree.transform.position = new Vector3(0, 1.2f, -5);
        var levels = new[] { ("Near", Color.red, -1.2f), ("Mid", Color.blue, 0f), ("Far", Color.green, 1.2f) };
        var renderers = new Renderer[3];
        for (int i = 0; i < 3; i++)
        {
            var e = scene.Spawn(levels[i].Item1);
            e.transform.SetParent(tree.transform, false);
            e.transform.localPosition = new Vector3(levels[i].Item3, 0, 0);
            var s = e.AddComponent<Shape>();
            s.color = levels[i].Item2;
            renderers[i] = s;
        }
        var group = tree.AddComponent<LODGroup>();
        group.SetLODs(new[] { new LOD(0.3f, new[] { renderers[0] }), new LOD(0.1f, new[] { renderers[1] }), new LOD(0.02f, new[] { renderers[2] }) });
        group.RecalculateBounds();
        Expect.That(Math.Abs(group.size - 3.4f) < 0.01f && group.localReferencePoint.Length() < 0.01f, $"RecalculateBounds: size {group.size}, centre {group.localReferencePoint}");
        Expect.That(group.lodCount == 3 && group.GetLODs()[1].renderers[0] == renderers[1] && group.GetLODs()[2].screenRelativeTransitionHeight == 0.02f, "GetLODs gives back what SetLODs took");
        group.size = 1;

        tree.SetActive(false);
        var empty = rr.RenderAndRead(scene);
        tree.SetActive(true);
        (int red, int blue, int green) Seen()
        {
            r.Step();
            var px = rr.RenderAndRead(scene);
            int rd = 0, bl = 0, gr = 0;
            for (int y = 0; y < H; y++)
                for (int x = 0; x < W; x++)
                {
                    var c = Px(px, x, y);
                    if (c == Px(empty, x, y)) continue;
                    if (Red(c)) rd++; else if (Blue(c)) bl++; else if (Green(c)) gr++;
                }
            return (rd, bl, gr);
        }
        string Show((int red, int blue, int green) c) => $"red {c.red}, blue {c.blue}, green {c.green}";
        var at = new List<string>();
        void Expecting(float z, int level, string why)
        {
            tree.transform.position = new Vector3(0, 1.2f, z);
            var c = Seen();
            bool ok = level switch
            {
                0 => c.red > 0 && c.blue == 0 && c.green == 0,
                1 => c.blue > 0 && c.red == 0 && c.green == 0,
                2 => c.green > 0 && c.red == 0 && c.blue == 0,
                _ => c.red == 0 && c.blue == 0 && c.green == 0,
            };
            Expect.That(ok, $"{why} (z {z}): want level {level}, see {Show(c)}");
            at.Add($"{Vector3.Distance(new Vector3(0, 1.2f, z), new Vector3(0, 1.7f, -10)):F0} m → {(level < 0 ? "none" : "LOD" + level)}");
        }
        Expecting(-8, 0, "close: the detailed level");
        Expecting(-5, 1, "further: the middle level");
        Expecting(15, 2, "far: the last level");
        Expecting(80, -1, "past the last level: nothing");
        group.ForceLOD(0);
        Expecting(15, 0, "ForceLOD(0) draws the detailed level far away");
        group.ForceLOD(-1);
        QualitySettings.lodBias = 4;
        try { Expecting(-5, 0, "lodBias 4 keeps detail further away"); }
        finally { QualitySettings.lodBias = 1; }
        QualitySettings.maximumLODLevel = 1;
        try { Expecting(-8, 1, "maximumLODLevel 1 skips the detailed level"); }
        finally { QualitySettings.maximumLODLevel = 0; }
        group.enabled = false;
        tree.transform.position = new Vector3(0, 1.2f, -5);
        var all = Seen();
        Expect.That(all.red > 0 && all.blue > 0 && all.green > 0, $"a group switched off draws every level: {Show(all)}");
        group.enabled = true;

        // cross-fading: in a level's fade zone it and the next draw complementary dithered pixels
        group.fadeMode = LODFadeMode.CrossFade;
        var faded = group.GetLODs();
        for (int i = 0; i < faded.Length; i++) faded[i].fadeTransitionWidth = 0.5f;
        group.SetLODs(faded);
        float crossZ = float.NaN; (int red, int blue, int green) cross = default;
        var full0 = (0, 0, 0); var full1 = (0, 0, 0);
        for (float z = -9; z <= -4; z += 0.25f)
        {
            tree.transform.position = new Vector3(0, 1.2f, z);
            var c = Seen();
            // the most even mix of the two
            if (c.red > 20 && c.blue > 20 && c.green == 0 && Math.Min(c.red, c.blue) > Math.Min(cross.red, cross.blue)) { crossZ = z; cross = c; }
        }
        Expect.That(!float.IsNaN(crossZ), "somewhere between the first two levels both show, dithered");
        tree.transform.position = new Vector3(0, 1.2f, crossZ);
        group.fadeMode = LODFadeMode.None;
        var single = Seen();
        Expect.That(single.red == 0 || single.blue == 0, $"without CrossFade one level at a time there: {Show(single)}");
        // the same place, each level on its own: the fade keeps a share of each, not the whole of both
        group.fadeMode = LODFadeMode.CrossFade;
        group.ForceLOD(0); full0 = (Seen().red, 0, 0);
        group.ForceLOD(1); full1 = (0, Seen().blue, 0);
        group.ForceLOD(-1);
        double shares = (double)cross.red / full0.Item1 + (double)cross.blue / full1.Item2;
        Expect.That(cross.red < full0.Item1 * 0.9 && cross.blue < full1.Item2 * 0.9 && Math.Abs(shares - 1) < 0.1,
            $"complementary shares: red {cross.red} of {full0.Item1}, blue {cross.blue} of {full1.Item2} (sum {shares:F2})");
        GpuDevice.WritePng(Paths.Of("docs/status/render/lod-crossfade.png"), rr.RenderAndRead(scene), W, H);
        // past the last level it dithers away to nothing
        bool thinning = false;
        int lastGreen = int.MaxValue;
        for (float z = 20; z <= 80; z += 4)
        {
            tree.transform.position = new Vector3(0, 1.2f, z);
            var c = Seen();
            if (c.green > 0 && c.green < lastGreen * 0.8 && lastGreen != int.MaxValue) thinning = true;
            lastGreen = c.green;
        }
        Expect.That(thinning, "the last level thins out before it goes");
        Note.Add($"cross-fade at {Vector3.Distance(new Vector3(0, 1.2f, crossZ), new Vector3(0, 1.7f, -10)):F1} m: {Show(cross)}");

        // moving between levels allocates nothing
        var into = new byte[W * H * 4];
        long bytes = 0;
        for (int f = 0; f < 25; f++)
        {
            r.Step();
            tree.transform.position = new Vector3(0, 1.2f, f % 2 == 0 ? -8 : 15);
            long before = GC.GetAllocatedBytesForCurrentThread();
            rr.RenderAndRead(scene, into);
            if (f >= 5) bytes += GC.GetAllocatedBytesForCurrentThread() - before;
        }
        Expect.Equal(0L, bytes, "bytes allocated over 20 frames switching levels");
        group.fadeMode = LODFadeMode.None;
        tree.transform.position = new Vector3(0, 1.2f, -5);
        r.Step();
        GpuDevice.WritePng(Paths.Of("docs/status/render/lods.png"), rr.RenderAndRead(scene), W, H);
        Note.Add($"LODGroup: {string.Join(", ", at)}; ForceLOD, lodBias, maximumLODLevel, off draws all; 0 B over 20 frames");
    }

    [Check("render-gpu-timings", Order = 41)]
    static void GpuTimings()
    {
        const int Wt = 960, Ht = 540;
        using var rr = RenderChecks.NewRenderer(Wt, Ht);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(true), "valley"), "valley");
        var plain = new byte[Wt * Ht * 4];
        var timed = new byte[Wt * Ht * 4];
        // the same frames with and without timing: splitting the frame mustn't change the picture
        for (int f = 0; f < 4; f++) rr.Render(scene);
        rr.RenderAndRead(scene, plain);
        rr.GpuTimings = true;
        var times = new List<(string pass, double ms)>();
        var sums = new Dictionary<string, double>();
        rr.Device.WaitIdle();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        const int Frames = 8;
        for (int f = 0; f < Frames; f++)
        {
            rr.Render(scene);
            rr.GpuPassTimes(times);
            foreach (var (pass, ms) in times) sums[pass] = sums.GetValueOrDefault(pass) + ms;
        }
        rr.Device.WaitIdle();
        double frameMs = sw.Elapsed.TotalMilliseconds / Frames;
        rr.GpuTimings = false;
        for (int f = 0; f < 3; f++) rr.Render(scene);
        rr.RenderAndRead(scene, plain);
        rr.GpuTimings = true;
        for (int f = 0; f < 3; f++) rr.Render(scene);
        rr.RenderAndRead(scene, timed);
        int off = 0;
        for (int i = 0; i < plain.Length; i++) if (Math.Abs(plain[i] - timed[i]) > 1) off++;
        Expect.Equal(0, off, "bytes different with GPU timing on");

        var passes = rr.Graph.Split('\n', StringSplitOptions.RemoveEmptyEntries).Where(l => !l.StartsWith("(culled)")).Select(l => l[..l.IndexOf(':')]).ToList();
        Expect.That(passes.All(sums.ContainsKey), $"every kept pass timed: {string.Join(", ", passes.Where(p => !sums.ContainsKey(p)))} missing");
        Expect.That(sums.Values.All(v => v >= 0) && sums.Where(kv => kv.Key != "uploads").Sum(kv => kv.Value) > 0, "times are measured");
        double total = sums.Values.Sum() / Frames;
        Expect.That(total <= frameMs * 1.05 + 1, $"the passes' GPU time ({total:F1} ms) fits in the frame's ({frameMs:F1} ms)");

        // measuring allocates nothing a frame
        long bytes = 0;
        for (int f = 0; f < 25; f++)
        {
            long at = GC.GetAllocatedBytesForCurrentThread();
            rr.Render(scene);
            rr.GpuPassTimes(times);
            if (f >= 5) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.Equal(0L, bytes, "bytes allocated over 20 timed frames");
        var top = sums.OrderByDescending(kv => kv.Value).Take(6).Select(kv => $"{kv.Key} {kv.Value / Frames:F1}");
        Note.Add($"GPU ms a pass at {Wt}x{Ht} on lavapipe: {string.Join(", ", top)} (of {total:F1} ms; frame {frameMs:F1} ms timed); same picture; 0 B");
    }

    [Check("unity-render-odds", Order = 41)]
    static void Odds()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        // what Bards' SlotPreviews, GroundFog, Atmosphere and BardOutfit name
        var cam = Find(scene, "Camera").GetComponent<Camera>();
        var data = cam.GetUniversalAdditionalCameraData();
        data.requiresDepthTexture = true; data.requiresColorTexture = false;
        data.antialiasing = AntialiasingMode.SubpixelMorphologicalAntiAliasing;
        var sun = scene.Entities.Select(e => e.GetComponent<Light>()).First(l => l != null);
        Expect.Equal(-1, sun.cullingMask, "Light.cullingMask: every layer");
        Expect.That(SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf), "SystemInfo.SupportsRenderTextureFormat");
        var m = new Mesh();
        m.vertices = new[] { new Vector3(0, 0, 0), new Vector3(1, 0, 0), new Vector3(1, 1, 0), new Vector3(0, 1, 0) };
        m.SetIndices(new[] { 0, 1, 2, 3 }, MeshTopology.Quads, 0);
        Expect.That(m.GetTriangles(0).SequenceEqual(new[] { 0, 1, 2, 0, 2, 3 }) && m.GetTopology(0) == MeshTopology.Quads, "SetIndices: a quad becomes two triangles");
        m.SetIndices(new[] { 0, 1 }, MeshTopology.Lines, 0);
        Expect.That(m.GetIndexCount(0) == 0 && m.GetTopology(0) == MeshTopology.Lines, "lines are kept as their topology (not drawn yet)");
        var profile = ScriptableObject.CreateInstance<VolumeProfile>();
        var curves = AddEffect<ColorCurves>(profile);
        var dof = AddEffect<DepthOfField>(profile);
        dof.highQualitySampling = true;
        Expect.That(curves.master.value.Evaluate(0.25f) is > 0.24f and < 0.26f && profile.Has<ColorCurves>(), "ColorCurves: identity master curve, added through a generic without new()");
        var shape = scene.Spawn("Bounded").AddComponent<Shape>();
        shape.localBounds = new Bounds(Vector3.Zero, new Vector3(4));
        Expect.Equal(new Vector3(4), shape.localBounds.size, "localBounds can be set (BardOutfit)");
        shape.ResetLocalBounds();
        Expect.Equal(Vector3.One, shape.localBounds.size, "and follows the mesh again once reset");
        Expect.That(((ILocalBounds)shape).TryLocalBounds(out var boxed) && boxed.size == Vector3.One, "a renderer is Core's ILocalBounds: its box");
        var bare = scene.Spawn("Bare").AddComponent<MeshRenderer>();
        Expect.That(!((ILocalBounds)bare).TryLocalBounds(out var none), "and nothing (no mesh yet) is no box");
        // a material a script's field names by path (RadialMenu.segmentMaterial): a Kettle material document
        var files = new Dictionary<string, byte[]>
        {
            ["Assets/Body.mat"] = MaterialFile.Write("Body", "Universal Render Pipeline/Lit", 3000, new[] { "_EMISSION" },
                new Dictionary<string, Color> { ["_BaseColor"] = new Color(0.8f, 0.2f, 0.1f, 1) }, new Dictionary<string, float> { ["_Metallic"] = 0.3f },
                null, new Dictionary<string, string> { ["_BaseMap"] = "Assets/pic.png" }),
            ["Assets/pic.png"] = GltfFixture.Checker(8, 2, (0, 0, 0), (255, 255, 255)),
            ["Assets/Unity.mat"] = "%YAML 1.1\n--- !u!21 &2100000\nMaterial:\n"u8.ToArray(),
        };
        r.ReadFile = p => files.GetValueOrDefault(p);
        var mat = r.Asset<Material>("Assets/Body.mat");
        Expect.That(mat != null && mat.name == "Body" && mat.color.r is > 0.79f and < 0.81f && mat.GetFloat("_Metallic") is > 0.29f and < 0.31f
            && mat.renderQueue == 3000 && mat.IsKeywordEnabled("_EMISSION") && mat.mainTexture is Texture2D { width: 8 }, "a .mat path loads as a Material, its picture too");
        Expect.That(ReferenceEquals(mat, r.Asset<Material>("Assets/Body.mat")), "once per runtime");
        Expect.That(FieldBinding.Supported(typeof(Material)) && FieldBinding.Supported(typeof(Material[])), "Material fields are saved as asset paths");
        // a renderer's materials are saved by Unity's name (a converted LineRenderer's "Overlay Line")
        var field = typeof(LineRenderer).GetField("m_Materials", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic);
        Expect.That(field?.FieldType == typeof(Material[]), "Renderer.m_Materials, found from LineRenderer by reflection");
        var saved = r.Load(SceneFormat.Read("""{"kettle": "scene", "version": 2, "name": "lines", "objects": [{"$id": "4c696e6530000001", "name": "Line", "components": [{"$type": "Transform", "$id": "4c696e6531000001"}, {"$type": "LineRenderer", "$id": "4c696e6531000002", "m_Materials": ["Assets/Body.mat"]}]}]}""", "lines"), "lines");
        var line = saved.roots[0].GetComponent<LineRenderer>();
        Expect.That(line != null && ReferenceEquals(line.sharedMaterial, mat) && line.sharedMaterials.Length == 1, $"a saved m_Materials loads its materials: {line?.sharedMaterial?.name}");
        int warned = Log.Warnings;
        Expect.That(r.Asset<Material>("Assets/Unity.mat") == null && Log.Warnings > warned, "an unconverted Unity .mat warns and gives null");
        Graphics.Blit(Texture2D.whiteTexture, new RenderTexture(4, 4, 0));
        rr.RenderAndRead(scene);
        Note.Add("camera data flags, Light.cullingMask, SupportsRenderTextureFormat, SetIndices/MeshTopology, ColorCurves, highQualitySampling, Add<T> without new(), localBounds setter, Blit (not yet), .mat assets, Renderer.m_Materials");
    }

    static T AddEffect<T>(VolumeProfile p) where T : VolumeComponent => p.Add<T>();

    static int Count(byte[] px) { int n = 0; for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (Red(Px(px, x, y))) n++; return n; }

    [Check("unity-property-blocks", Order = 41)]
    static void PropertyBlocks()
    {
        var block = new MaterialPropertyBlock();
        Expect.That(block.isEmpty, "a new block is empty");
        var m = Matrix4x4.CreateTranslation(1, 2, 3);
        block.SetMatrix("_Wind", m);
        Expect.That(block.GetMatrix("_Wind") == m && block.HasMatrix("_Wind") && block.GetMatrix("_None") == Matrix4x4.Identity, "matrices (identity when unset)");
        block.SetColor("_Tint", Color.red);
        block.SetFloat("_Amount", 0.5f);
        Expect.That(block.HasColor("_Tint") && block.HasFloat("_Amount") && !block.HasColor("_Missing") && block.HasProperty("_Wind"), "Has… per name");
        var v = new[] { new Vector4(1, 0, 0, 0), new Vector4(0, 2, 0, 0) };
        block.SetVectorArray("_Points", v);
        v[0] = default;
        var got = block.GetVectorArray("_Points");
        Expect.That(got.Length == 2 && got[0].X == 1 && got[1].Y == 2, "SetVectorArray copies");
        var list = new List<Vector4>();
        block.GetVectorArray("_Points", list);
        Expect.That(list.Count == 2 && block.GetVectorArray("_Nope") == null, "into a list; null when unset");
        block.SetFloatArray("_Weights", new List<float> { 1, 2, 3 });
        block.SetMatrixArray("_Bones", new[] { m, Matrix4x4.Identity });
        Expect.That(block.GetFloatArray("_Weights")[2] == 3 && block.GetMatrixArray("_Bones")[0] == m, "float and matrix arrays");

        var copy = new MaterialPropertyBlock();
        block.CopyTo(copy);
        Expect.That(copy.GetMatrix("_Wind") == m && copy.GetVectorArray("_Points").Length == 2, "CopyTo takes matrices and arrays");
        block.Clear();
        Expect.That(block.isEmpty && !block.HasMatrix("_Wind"), "Clear");

        var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        mat.SetVectorArray("_Points", new[] { new Vector4(5, 0, 0, 0) });
        mat.SetMatrix("_M", m);
        var mat2 = new Material(mat);
        Expect.That(mat2.GetVectorArray("_Points")[0].X == 5 && mat2.GetMatrix("_M") == m && mat.HasColor("_BaseColor"), "materials hold them too, and copy them");

        // a renderer's block keeps them
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var mr = scene.Spawn("M").AddComponent<MeshRenderer>();
        mr.SetPropertyBlock(copy);
        var back = new MaterialPropertyBlock();
        mr.GetPropertyBlock(back);
        Expect.That(back.GetMatrix("_Wind") == m && back.GetFloatArray("_Weights").Length == 3, "SetPropertyBlock/GetPropertyBlock round trip");
        Note.Add("matrices, float/vector/matrix arrays, Has… on blocks and materials");
    }

    static Entity Cube(LiveScene scene, string name, Vector3 at, Color c, int layer = 0, float size = 1)
    {
        var e = scene.Spawn(name);
        e.transform.position = at;
        e.transform.localScale = new Vector3(size);
        e.layer = layer;
        e.AddComponent<Shape>().color = c;
        return e;
    }

    static int Count(byte[] px, Func<(int r, int g, int b), bool> what, int w = W, int h = H)
    {
        int n = 0;
        for (int i = 0; i < w * h; i++) if (what((px[i * 4], px[i * 4 + 1], px[i * 4 + 2]))) n++;
        return n;
    }
    static bool Green((int r, int g, int b) c) => c.g > 90 && c.g > c.r * 2 && c.g > c.b * 1.5f;

    static int begun;
    static void CountBegin(ScriptableRenderContext ctx, Camera c) => begun++;

    [Check("render-cameras", Order = 41)]
    static void Cameras()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var main = Find(scene, "Camera").GetComponent<Camera>();

        // orthographic: size doesn't change with distance
        var near = Cube(scene, "Near", new Vector3(0, 1.7f, -6), Color.red);
        var far = Cube(scene, "Far", new Vector3(0, 1.7f, 0), Color.red);
        Find(scene, "Ball").SetActive(false);   // the valley's red ball
        far.SetActive(false);
        int perspNear = Count(rr.RenderAndRead(scene), Red);
        near.SetActive(false); far.SetActive(true);
        int perspFar = Count(rr.RenderAndRead(scene), Red);
        main.orthographic = true; main.orthographicSize = 3;
        int orthoFar = Count(rr.RenderAndRead(scene), Red);
        near.SetActive(true); far.SetActive(false);
        int orthoNear = Count(rr.RenderAndRead(scene), Red);
        Expect.That(perspNear > perspFar * 4, $"perspective: near {perspNear} px, far {perspFar} px");
        Expect.That(Math.Abs(orthoNear - orthoFar) <= orthoNear / 10 && orthoNear > 100, $"orthographic: near {orthoNear} px, far {orthoFar} px");
        Expect.That(main.projectionMatrix.M44 == 1 && main.projectionMatrix.M34 == 0, "projectionMatrix is parallel");
        main.orthographic = false;

        // culling mask: a layer left out isn't drawn
        near.layer = 8;
        main.cullingMask = ~(1 << 8);
        Expect.Equal(0, Count(rr.RenderAndRead(scene), Red), "a layer outside the culling mask");
        main.cullingMask = -1;
        Expect.That(Count(rr.RenderAndRead(scene), Red) > 100, "back once the mask has it");
        near.layer = 0;

        // an overlay camera stacked on the main one draws its layer on top, though it is farther
        var green = Cube(scene, "Green", new Vector3(0, 1.7f, 4), Color.green, layer: 9, size: 2);
        main.cullingMask = ~(1 << 9);
        var overlayObject = scene.Spawn("Overlay");
        overlayObject.transform.position = main.transform.position;
        overlayObject.transform.rotation = main.transform.rotation;
        var overlay = overlayObject.AddComponent<Camera>();
        overlay.cullingMask = 1 << 9;
        overlay.depth = 5;   // higher, but an overlay never draws the screen itself
        overlay.GetUniversalAdditionalCameraData().renderType = CameraRenderType.Overlay;
        var px = rr.RenderAndRead(scene);
        Expect.That(Red(Px(px, W / 2, H / 2)) && Count(px, Green) == 0, $"an overlay outside any stack isn't drawn: {Px(px, W / 2, H / 2)}");
        main.GetUniversalAdditionalCameraData().cameraStack.Add(overlay);
        px = rr.RenderAndRead(scene);
        Expect.That(Green(Px(px, W / 2, H / 2)), $"stacked, its layer draws over the nearer red cube: {Px(px, W / 2, H / 2)}");

        // a camera with a target texture draws there, not to the screen
        var blue = Cube(scene, "Blue", new Vector3(0, 1.7f, -16), Color.blue);
        var mirrorObject = scene.Spawn("Mirror");
        mirrorObject.transform.position = new Vector3(0, 1.7f, -10.5f);
        mirrorObject.transform.rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI);
        var mirror = mirrorObject.AddComponent<Camera>();
        mirror.depth = 10;
        var rt = new RenderTexture(160, 90, 24, RenderTextureFormat.ARGB32) { name = "mirror" };
        mirror.targetTexture = rt;
        Expect.That(MathF.Abs(mirror.aspect - 160f / 90) < 1e-4f && mirror.pixelWidth == 160, "aspect and size from the texture");
        RenderPipelineManager.beginCameraRendering += CountBegin;
        try { px = rr.RenderAndRead(scene); }
        finally { RenderPipelineManager.beginCameraRendering -= CountBegin; }
        Expect.That(Green(Px(px, W / 2, H / 2)) && Count(px, Blue) == 0, "the screen still comes from the main camera, with its overlay");
        Expect.That(rt.IsCreated() && rt.updateCount == 1 && rt.gpuTexture is { Width: 160, Height: 90 }, $"the texture is made and drawn once ({rt.updateCount})");
        var tex = rr.Read(rt);
        Expect.That(Blue((tex[(45 * 160 + 80) * 4], tex[(45 * 160 + 80) * 4 + 1], tex[(45 * 160 + 80) * 4 + 2])), "the texture shows what its camera sees");
        Expect.Equal(3, begun, "beginCameraRendering for the main camera, its overlay and the texture's camera");
        GpuDevice.WritePng(Paths.Of("docs/status/render/cameras.png"), px, W, H);
        GpuDevice.WritePng(Paths.Of("docs/status/render/cameras-texture.png"), tex, 160, 90);

        rt.Release();
        rr.RenderAndRead(scene);
        Expect.That(rt.IsCreated() && rr.TextureOf(rt) != null && rt.updateCount == 2, "released, it is made again when drawn to");
        // a switched-off camera draws into its texture once when asked (Camera.Render: SlotPreviews' previews)
        mirror.enabled = false;
        rr.RenderAndRead(scene);
        int was = rt.updateCount;
        mirror.Render();
        int asked = rt.updateCount;
        rr.RenderAndRead(scene);
        Expect.That(was == 2 && asked == 3 && rt.updateCount == 3, $"Camera.Render draws a switched-off camera once, during the call: {was} → {asked} → {rt.updateCount}");
        // as SlotPreviews does: a fresh texture, the subject posed, drawn, then the texture taken off and the subject
        // put away at once; the picture was made during the call
        var slot = new RenderTexture(64, 64, 24, RenderTextureFormat.ARGB32) { name = "slot" };
        mirror.targetTexture = slot;
        blue.SetActive(true);
        mirror.Render();
        mirror.targetTexture = null;
        blue.SetActive(false);
        Expect.That(slot.IsCreated() && slot.updateCount == 1, $"Camera.Render makes the texture: {slot.IsCreated()}, {slot.updateCount}");
        var shot = rr.Read(slot);
        Expect.That(Blue((shot[(32 * 64 + 32) * 4], shot[(32 * 64 + 32) * 4 + 1], shot[(32 * 64 + 32) * 4 + 2])), "it shows the subject as it stood during the call");
        blue.SetActive(true);
        slot.Release();
        rr.RenderAndRead(scene);
        mirror.targetTexture = rt;
        mirror.enabled = true;

        // all of it, frame after frame, without allocating
        var into = new byte[W * H * 4];
        rr.RenderAndRead(scene, into);
        var perFrame = new long[20];   // which frame allocated (an intermittent 8064 B once on Mac CI)
        long bytes = 0;
        AllocProbe.Reset();
        for (int i = 0; i < 20; i++)
        {
            AllocProbe.Start();
            rr.RenderAndRead(scene, into);
            bytes += perFrame[i] = AllocProbe.Stop();
        }
        Expect.That(bytes <= 960, $"20 frames with an overlay and a texture camera allocate {bytes} B (by frame: {string.Join(" ", perFrame)}; {AllocProbe.Describe()})");
        Note.Add($"orthographic {orthoNear}/{orthoFar} px near/far (perspective {perspNear}/{perspFar}); layers; an overlay stack; a camera into a 160×90 texture; {bytes} B over 20 frames");
    }

    [Check("unity-lights", Order = 41)]
    static void Lights()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var sun = Find(scene, "Sun").GetComponent<Light>();
        Expect.That(sun.type == LightType.Directional && sun.shadows == LightShadows.Soft, $"the valley's sun: {sun.type}, {sun.shadows}");
        var lamp = scene.Spawn("Lamp").AddComponent<Light>();
        lamp.type = LightType.Spot;
        Expect.That(lamp.kind == LightKind.Spot && lamp.type == LightType.Spot, "type Spot is a spot light");
        lamp.type = LightType.Point;
        Expect.Equal(LightKind.Point, lamp.kind, "Point");
        lamp.type = LightType.Area;
        Expect.Equal(LightType.Point, lamp.type, "an area light lights as a point light");
        lamp.enabled = false;

        var shadowed = rr.RenderAndRead(scene);
        sun.shadows = LightShadows.None;
        var flat = rr.RenderAndRead(scene);
        Expect.That(!sun.castShadows && !shadowed.AsSpan().SequenceEqual(flat), "shadows None turns the sun's shadows off");
        sun.shadows = LightShadows.Hard;
        Expect.That(sun.castShadows && sun.shadows == LightShadows.Hard && rr.RenderAndRead(scene).AsSpan().SequenceEqual(shadowed), "Hard casts them again");

        // scenes saved with the old field name still load
        var old = PostChecks.Valley(false).Replace("\"kind\": \"directional\",", "\"kind\": \"directional\", \"shadows\": false,");
        Expect.That(old.Contains("\"shadows\": false"), "the old field is in the scene");
        var oldScene = r.Load(SceneFormat.Read(old, "old"), "old");
        Expect.That(!Find(oldScene, "Sun").GetComponent<Light>().castShadows, "\"shadows\": false still reads");
        Note.Add("Light.type (LightType), Light.shadows (LightShadows) over Kettle's kind and castShadows");
    }

    [Check("unity-render-enums", Order = 41)]
    static void RenderEnums()
    {
        Expect.That((int)BlendMode.SrcAlpha == 5 && (int)BlendMode.OneMinusSrcAlpha == 10 && (int)BlendMode.One == 1, "BlendMode's numbers are Unity's");
        Expect.That((int)RenderQueue.Transparent == 3000 && (int)RenderQueue.AlphaTest == 2450 && (int)RenderQueue.Geometry == 2000, "RenderQueue's numbers are Unity's");
        var lit = Shader.Find("Universal Render Pipeline/Lit");
        Expect.That(lit.isSupported && Shader.PropertyToID("_SrcBlend") == Shader.PropertyToID("_SrcBlend"), "Shader.isSupported, PropertyToID");

        // a material in the transparent queue blends: a half see-through red cube over a blue one
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        Cube(scene, "Back", new Vector3(0, 1.7f, -4), Color.blue, size: 1.5f);
        var glass = Lit(new Color(1, 0, 0, 0.5f));
        glass.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
        glass.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
        var front = scene.Spawn("Front");
        front.transform.position = new Vector3(0, 1.7f, -6);
        front.AddComponent<MeshFilter>().sharedMesh = cube;
        front.AddComponent<MeshRenderer>().sharedMaterial = glass;
        var opaque = Px(rr.RenderAndRead(scene), W / 2, H / 2);
        glass.renderQueue = (int)RenderQueue.Transparent;
        var px = rr.RenderAndRead(scene);
        var seeThrough = Px(px, W / 2, H / 2);
        GpuDevice.WritePng(Paths.Of("docs/status/render/transparent-queue.png"), px, W, H);
        Expect.That(Red(opaque), $"in the geometry queue it is opaque red: {opaque}");
        Expect.That(seeThrough.r > 50 && seeThrough.b > 50, $"in the transparent queue the blue shows through: {seeThrough}");
        // RenderMesh honours the queue too
        front.SetActive(false);
        Graphics.RenderMesh(new RenderParams(glass), cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        var queued = Px(rr.RenderAndRead(scene), W / 2, H / 2);
        Expect.That(queued.r > 50 && queued.b > 50, $"and through RenderMesh: {queued}");
        Note.Add($"BlendMode, RenderQueue; the transparent queue blends: {opaque} → {seeThrough}");
    }

    [Check("unity-renderers", Order = 41)]
    static void Renderers()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        Find(scene, "Ball").SetActive(false);
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        MeshRenderer Glass(string name, Vector3 at, Color c)
        {
            var e = scene.Spawn(name);
            e.transform.position = at;
            e.AddComponent<MeshFilter>().sharedMesh = cube;
            var m = Lit(c);
            m.renderQueue = (int)RenderQueue.Transparent;
            var mr = e.AddComponent<MeshRenderer>();
            mr.sharedMaterial = m;
            return mr;
        }
        // see-through: nearer draws over farther, unless a sorting order says otherwise
        var far = Glass("FarGlass", new Vector3(0, 1.7f, -5), new Color(1, 0, 0, 0.8f));
        var near = Glass("NearGlass", new Vector3(0, 1.7f, -6.5f), new Color(0, 0, 1, 0.8f));
        var byDistance = Px(rr.RenderAndRead(scene), W / 2, H / 2);
        far.sortingOrder = 1;
        var byOrder = Px(rr.RenderAndRead(scene), W / 2, H / 2);
        Expect.That(byDistance.b > byDistance.r && byOrder.r > byOrder.b, $"by distance the near blue is on top {byDistance}; sortingOrder 1 puts the far red on top {byOrder}");
        Expect.That(far.isVisible && near.isVisible, "both are visible");
        far.entity.SetActive(false); near.entity.SetActive(false);

        // visibility: behind the camera, or on a layer it doesn't see, isn't visible
        var behind = Glass("Behind", new Vector3(0, 1.7f, -20), Color.red);
        var hidden = Glass("Hidden", new Vector3(0, 1.7f, -5), Color.red);
        hidden.entity.layer = 7;
        Find(scene, "Camera").GetComponent<Camera>().cullingMask = ~(1 << 7);
        r.Step(2);
        rr.RenderAndRead(scene);
        Expect.That(!behind.isVisible && !hidden.isVisible, $"behind the camera {behind.isVisible}, hidden layer {hidden.isVisible}");
        Expect.That(Find(scene, "Ground").GetComponent<Shape>().isVisible, "the ground is visible");
        behind.entity.SetActive(false); hidden.entity.SetActive(false);

        // sprites: a 2×1 unit picture, red on the left half and green on the right, facing the camera
        var tex = new Texture2D(8, 4) { name = "halves" };
        for (int y = 0; y < 4; y++) for (int x = 0; x < 8; x++) tex.SetPixel(x, y, x < 4 ? Color.red : Color.green);
        tex.Apply();
        var sprite = Sprite.Create(tex, new Rect(0, 0, 8, 4), new Vector2(0.5f, 0.5f), 4);
        var se = scene.Spawn("Sprite");
        se.transform.position = new Vector3(0, 1.7f, -7);
        var sr = se.AddComponent<SpriteRenderer>();
        sr.sprite = sprite;
        var px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/render/sprite.png"), px, W, H);
        var left = Px(px, W / 2 - 25, H / 2); var right = Px(px, W / 2 + 25, H / 2);
        Expect.That(Red(left) && Green(right), $"red on the left, green on the right: {left} {right}");
        Expect.That(MathF.Abs(sr.bounds.size.X - 2) < 1e-4f && MathF.Abs(sr.bounds.size.Y - 1) < 1e-4f, $"2×1 units: {sr.bounds}");
        sr.flipX = true;
        px = rr.RenderAndRead(scene);
        Expect.That(Green(Px(px, W / 2 - 25, H / 2)) && Red(Px(px, W / 2 + 25, H / 2)), "flipX mirrors it");
        sr.flipX = false;
        sr.color = new Color(1, 1, 1, 0.5f);
        var faded = Px(rr.RenderAndRead(scene), W / 2 - 25, H / 2);
        Expect.That(faded.g > 60 && faded.r > faded.g, $"a half see-through colour shows the scene through it: {faded}");
        sr.color = Color.white;
        // a second sprite in front, ordered under the first
        var front = scene.Spawn("Front");
        front.transform.position = new Vector3(0, 1.7f, -8);
        var fr = front.AddComponent<SpriteRenderer>();
        fr.sprite = Sprite.Create(Texture2D.whiteTexture, new Rect(0, 0, Texture2D.whiteTexture.width, Texture2D.whiteTexture.height), new Vector2(0.5f, 0.5f), Texture2D.whiteTexture.width);
        fr.color = Color.blue;
        var onTop = Px(rr.RenderAndRead(scene), W / 2 - 25, H / 2);
        fr.sortingOrder = -1;
        var under = Px(rr.RenderAndRead(scene), W / 2 - 25, H / 2);
        Expect.That(Blue(onTop) && Red(under), $"the nearer blue sprite is on top {onTop}, under at order -1 {under}");
        Expect.That(sr.isVisible && sr.lightProbeUsage == LightProbeUsage.BlendProbes, "sprites are visible; lightProbeUsage is kept");
        long before = GC.GetAllocatedBytesForCurrentThread();
        var into = new byte[W * H * 4];
        rr.RenderAndRead(scene, into);
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) rr.RenderAndRead(scene, into);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.That(bytes <= 480, $"20 frames of sprites and sorting allocate {bytes} B");
        Note.Add($"sortingOrder over distance for see-through meshes and sprites; isVisible; SpriteRenderer (flip, tint); {bytes} B over 20 frames");
    }

    [Check("unity-volumes", Order = 41)]
    static void Volumes()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var looks = r.Load(SceneFormat.Read(PostChecks.Valley(true), "looks"), "looks");
        var look = Find(looks, "Look").GetComponent<Volume>();
        var own = look.sharedProfile;
        Expect.That(own.TryGet<Bloom>(out var bloom) && ReferenceEquals(bloom, look.GetComponent<Bloom>()) && own.Has<Fog>(), "a volume's profile is its object's effects");
        Expect.Equal(8, own.components.Count, "its components");
        Expect.That(bloom is VolumeComponent && bloom.active, "effects are VolumeComponents");
        rr.RenderAndRead(looks);
        float before = rr.Post.BloomIntensity;
        bloom.active = false;
        rr.RenderAndRead(looks);
        Expect.That(before > 0 && rr.Post.BloomIntensity == 0, $"active switches an effect: bloom {before} → {rr.Post.BloomIntensity}");
        bloom.active = true;

        // a profile made in code, set on a volume
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "plain"), "plain");
        var plain = rr.RenderAndRead(scene);
        var asset = ScriptableObject.CreateInstance<VolumeProfile>();
        asset.Add<ColorAdjustments>(true).postExposure = 1;
        Expect.That(asset.Has<ColorAdjustments>() && !asset.Has<Bloom>(), "Add and Has");
        bool threw = false;
        try { asset.Add<ColorAdjustments>(); } catch (InvalidOperationException) { threw = true; }
        Expect.That(threw, "one effect of a type");
        var volume = scene.Spawn("Grade").AddComponent<Volume>();
        volume.sharedProfile = asset;
        var graded = rr.RenderAndRead(scene);
        Expect.That(rr.Post.PostExposure == 1 && Mean(graded) > Mean(plain) * 1.1f, $"the profile's exposure: {rr.Post.PostExposure}, mean {Mean(plain):F0} → {Mean(graded):F0}");
        // profile: the volume's own copy, leaving the shared one alone
        Expect.That(!volume.HasInstantiatedProfile(), "not copied yet");
        volume.profile.TryGet<ColorAdjustments>(out var mine);
        mine.postExposure = 0.5f;
        rr.RenderAndRead(scene);
        Expect.That(volume.HasInstantiatedProfile() && asset.TryGet<ColorAdjustments>(out var theirs) && theirs.postExposure == 1 && rr.Post.PostExposure == 0.5f, "profile copies; the shared profile keeps its value");
        volume.profile.Remove<ColorAdjustments>();
        rr.RenderAndRead(scene);
        Expect.Equal(0f, rr.Post.PostExposure, "removed");
        // adding to an object's own profile adds a component
        var other = scene.Spawn("Other").AddComponent<Volume>();
        other.sharedProfile.Add<Vignette>().intensity = 0.4f;
        Expect.That(other.GetComponent<Vignette>() is { intensity: 0.4f }, "Add on an object's profile adds the component");
        rr.RenderAndRead(scene);
        Expect.That(MathF.Abs(rr.Post.VignetteIntensity - 0.4f) < 1e-5f, "and it applies");

        // TextureCurve
        var curve = new TextureCurve(new[] { new Keyframe(0, 0), new Keyframe(1, 1) }, 0.5f, true, new Vector2(0, 1));
        Expect.That(MathF.Abs(curve.Evaluate(0.25f) - curve.Evaluate(1.25f)) < 1e-5f && curve.length == 2, "a looping curve wraps round its bounds");
        var empty = new TextureCurve(Array.Empty<Keyframe>(), 0.5f, false, new Vector2(0, 1));
        Expect.Equal(0.5f, empty.Evaluate(0.3f), "no keys: the zero value");
        var param = new TextureCurveParameter(empty);
        param.Override(curve);
        Expect.That(param.overrideState && param.value == curve, "TextureCurveParameter.Override");
        Note.Add($"Volume.sharedProfile/profile, VolumeProfile Add/Has/TryGet/Remove, VolumeComponent.active; TextureCurve");
    }

    static float Mean(byte[] px) { double t = 0; for (int i = 0; i < px.Length; i += 4) t += px[i] + px[i + 1] + px[i + 2]; return (float)(t / (px.Length / 4 * 3)); }

    /// <summary>A UI stand-in that wants frosted glass: draws nothing, keeps what it was handed.</summary>
    sealed class Glass : IBackdropOverlay
    {
        public bool WantsBackdrop { get; set; } = true;
        public GpuTexture Given;
        public int Calls;
        public void SetBackdrop(GpuTexture blurred, GpuSampler sampler) { Given = blurred; Calls++; }
        public void Upload(GpuFrame frame) { }
        public void Draw(GpuPass pass, int width, int height) { }
    }

    static Vector3[] Halves(byte[] raw)
    {
        var h = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, Half>(raw);
        var v = new Vector3[h.Length / 4];
        for (int i = 0; i < v.Length; i++) v[i] = new Vector3((float)h[i * 4], (float)h[i * 4 + 1], (float)h[i * 4 + 2]);
        return v;
    }
    static float Lin(byte b) { float s = b / 255f; return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f); }
    static byte Srgb(float l) { l = Math.Clamp(l, 0, 1); return (byte)MathF.Round((l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f) * 255); }

    [Check("render-backdrop", Order = 41)]
    static void Backdrop()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var plain = rr.RenderAndRead(scene);
        Expect.That(rr.Backdrop == null && !rr.Graph.Contains("backdrop"), "no blur without an overlay that wants it");
        var glass = new Glass();
        rr.Overlay = glass;
        var px = rr.RenderAndRead(scene);
        Expect.That(px.AsSpan().SequenceEqual(plain), "the picture itself is unchanged");
        var b = rr.Backdrop;
        Expect.That(b != null && b.Width == W / 4 && b.Height == H / 4 && ReferenceEquals(glass.Given, b) && glass.Calls == 1, $"a quarter-size blurred copy handed to the overlay: {b?.Width}×{b?.Height}");
        Expect.That(rr.Graph.Contains("backdrop-small") && rr.Graph.Contains("backdrop-across"), "its passes are in the frame");
        rr.Device.BeginFrame();
        var blur = Halves(rr.Device.EndFrameAndRead(b));
        int bw = b.Width, bh = b.Height;

        // against the picture: the same light on average, region by region, and smoother
        var lin = new Vector3[W * H];
        for (int i = 0; i < lin.Length; i++) lin[i] = new Vector3(Lin(px[i * 4]), Lin(px[i * 4 + 1]), Lin(px[i * 4 + 2]));
        Vector3 Mean(Func<int, int, Vector3> at, int x0, int y0, int x1, int y1) { var t = Vector3.Zero; for (int y = y0; y < y1; y++) for (int x = x0; x < x1; x++) t += at(x, y); return t / ((x1 - x0) * (y1 - y0)); }
        float worst = 0;
        for (int ry = 0; ry < 3; ry++)
            for (int rx = 0; rx < 4; rx++)
            {
                var a = Mean((x, y) => lin[y * W + x], rx * W / 4 + 8, ry * H / 3 + 8, (rx + 1) * W / 4 - 8, (ry + 1) * H / 3 - 8);
                var c = Mean((x, y) => blur[y * bw + x], (rx * W / 4 + 8) / 4, (ry * H / 3 + 8) / 4, ((rx + 1) * W / 4 - 8) / 4, ((ry + 1) * H / 3 - 8) / 4);
                worst = MathF.Max(worst, Vector3.Distance(a, c) / MathF.Max(0.05f, a.Length()));
            }
        Expect.That(worst < 0.15f, $"region means match the picture's (worst {worst:P0} off)");
        float Edges(Func<int, int, Vector3> at, int w, int h) { float t = 0; for (int y = 0; y < h; y++) for (int x = 1; x < w; x++) t += Vector3.Distance(at(x, y), at(x - 1, y)); return t / (h * (w - 1)); }
        float sharp = Edges((x, y) => lin[(y * 4) * W + x * 4], bw, bh), soft = Edges((x, y) => blur[y * bw + x], bw, bh);
        Expect.That(soft < sharp * 0.6f, $"blurred: neighbours differ {soft:F4} against {sharp:F4} for the picture at the same size");

        // the picture beside the backdrop (blown up), for the status page
        var view = new byte[W * 2 * H * 4];
        for (int y = 0; y < H; y++)
            for (int x = 0; x < W; x++)
            {
                int o = (y * W * 2 + x) * 4, i = (y * W + x) * 4, o2 = o + W * 4;
                var c = blur[Math.Min(bh - 1, y / 4) * bw + Math.Min(bw - 1, x / 4)];
                view[o] = px[i]; view[o + 1] = px[i + 1]; view[o + 2] = px[i + 2]; view[o + 3] = 255;
                view[o2] = Srgb(c.X); view[o2 + 1] = Srgb(c.Y); view[o2 + 2] = Srgb(c.Z); view[o2 + 3] = 255;
            }
        GpuDevice.WritePng(Paths.Of("docs/status/render/backdrop.png"), view, W * 2, H);

        // no allocation; in HDR too; and it goes when the overlay stops wanting it
        var into = new byte[W * H * 4];
        rr.RenderAndRead(scene, into);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) rr.RenderAndRead(scene, into);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.That(bytes <= 480 && glass.Calls == 22, $"20 frames with the backdrop: {bytes} B, {glass.Calls} hand-overs");
        rr.Hdr = HdrMode.Hdr10;
        rr.RenderAndRead(scene);
        Expect.That(rr.Backdrop is { Width: W / 4 } && rr.Graph.Contains("backdrop") && rr.Graph.Contains("hdr-encode"), "in HDR the backdrop blurs the picture before encoding");
        rr.Hdr = HdrMode.Off;
        glass.WantsBackdrop = false;
        rr.RenderAndRead(scene);
        Expect.That(rr.Backdrop == null && !rr.Graph.Contains("backdrop"), "gone when not wanted");
        Note.Add($"quarter-size σ4.1 blur (Bards' frost spread) of the finished picture for frosted UI; regions within {worst:P0}; neighbours {sharp:F3} → {soft:F3}; {bytes} B over 20 frames");
    }
}
