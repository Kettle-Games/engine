using System.Diagnostics;
using Kettle.Pipeline;
using Kettle.Pipeline.Shaders;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: pictures. The GPU checks run on whatever Vulkan the machine has; in the cloud that is
/// lavapipe (Mesa's CPU Vulkan), whose pictures are exact enough to compare with a stored one.</summary>
static class RenderChecks
{
    const int W = 640, H = 360;

    [Check("render-graph", Order = 30)]
    static void Graph()
    {
        var g = new RenderGraph(null);
        var hdr = g.Texture("hdr", GpuFormat.Rgba16F);
        var depth = g.Texture("depth", GpuFormat.Depth32F);
        var bloom = g.Texture("bloom", GpuFormat.Rgba16F);
        var output = g.Texture("output", GpuFormat.Rgba8Srgb);
        g.AddPass("forward").Writes(hdr).WritesDepth(depth).Execute(_ => { });
        g.AddPass("bloom").Reads(hdr).Writes(bloom).Execute(_ => { });   // nothing reads bloom: culled
        g.AddPass("tonemap").Reads(hdr).Writes(output).Execute(_ => { });
        g.Compile(output, W, H);
        Expect.Equal("forward: writes hdr depth depth\n(culled) bloom: reads hdr writes bloom\ntonemap: reads hdr writes output\n", g.Describe(), "plan");
        var bad = new RenderGraph(null);
        var a = bad.Texture("a", GpuFormat.Rgba16F);
        var o = bad.Texture("o", GpuFormat.Rgba8Srgb);
        bad.AddPass("uses-a").Reads(a).Writes(o).Execute(_ => { });
        Expect.Throws<InvalidOperationException>(() => bad.Compile(o, W, H), "a read with no writer", "before anything writes it");
        Note.Add("unused passes culled; reads need a writer");
    }

    [Check("meshes", Order = 31)]
    static void Meshes()
    {
        foreach (var m in MeshData.Builtins())
        {
            Expect.Equal(0, m.BadTriangles(), $"{m.Name}: triangles wound against their normals");
            Expect.That(m.Indices.Count % 3 == 0 && m.Indices.All(i => i < m.Vertices.Count), $"{m.Name}: indices");
            var min = m.Vertices.Aggregate(new System.Numerics.Vector3(float.MaxValue), (a, v) => System.Numerics.Vector3.Min(a, v.Position));
            var max = m.Vertices.Aggregate(new System.Numerics.Vector3(float.MinValue), (a, v) => System.Numerics.Vector3.Max(a, v.Position));
            var size = max - min;
            var expected = m.Name switch { "plane" => new System.Numerics.Vector3(1, 0, 1), "cylinder" or "capsule" => new System.Numerics.Vector3(1, 2, 1), _ => new System.Numerics.Vector3(1) };
            Expect.That(System.Numerics.Vector3.Distance(size, expected) < 1e-3f, $"{m.Name}: size {size}, expected {expected}");
        }
        Note.Add("6 built-in meshes, all clockwise from outside, Unity sizes");
    }

    [Check("shaders", Order = 32)]
    static void Shaders()
    {
        var sources = ShaderCompiler.Sources(Paths.Engine);
        Expect.That(sources.ContainsKey("lit") && sources.ContainsKey("post"), "engine shaders found");
        // SDL's Vulkan back end binds textures as combined image samplers: every fragment texture and sampler says so
        foreach (var (name, path) in sources)
        {
            var lines = File.ReadAllLines(path);
            for (int li = 0; li < lines.Length; li++)
            {
                string line = lines[li];
                bool marked = lines.Skip(Math.Max(0, li - 3)).Take(Math.Min(li, 3)).Any(l => l.Contains("combinedImageSampler"));
                if (!marked && System.Text.RegularExpressions.Regex.IsMatch(line, @"^\s*(Texture2D|SamplerState|SamplerComparisonState)\b.*space2"))
                    Expect.That(false, $"{name}.hlsl: \"{line.Trim()}\" needs SDL_COMBINED ([[vk::combinedImageSampler]])");
            }
        }
        int n = 0;
        if (ShaderCompiler.DxcRuns)
        {
            foreach (var (name, path) in sources)
                foreach (var target in new[] { ShaderBytecode.Spirv, ShaderBytecode.Dxil })
                    foreach (var stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
                    {
                        var b = ShaderCompiler.Compile(File.ReadAllText(path), path, stage, target);
                        Expect.That(b.Length > 100, $"{name} {stage} {target}: {b.Length} bytes");
                        if (target == ShaderBytecode.Spirv) Expect.Equal(0x07230203u, BitConverter.ToUInt32(b, 0), $"{name}: SPIR-V magic");
                        else Expect.Equal("DXBC", System.Text.Encoding.ASCII.GetString(b, 0, 4), $"{name}: DXIL container");
                        n++;
                    }
            // the games' and ports' surface details (their repositories beside the engine's), each a variant of the program it extends
            foreach (var project in ShaderCompiler.KeptDetailProjects(Paths.Engine))
                foreach (var d in ShaderCompiler.Details(project).Values)
                    foreach (var target in new[] { ShaderBytecode.Spirv, ShaderBytecode.Dxil })
                    {
                        byte[] b = null;
                        try { b = ShaderCompiler.Compile(File.ReadAllText(sources[d.Program]), sources[d.Program], ShaderStage.Fragment, target, detail: File.ReadAllText(d.Path)); }
                        catch (FormatException e) { Expect.That(false, $"{d.Variant} {target}: {e.Message}"); }
                        Expect.That(b.Length > 100, $"{d.Variant} {target}: {b.Length} bytes");
                        n++;
                    }
            Expect.Throws<FormatException>(() => ShaderCompiler.Compile("float4 PSMain() : SV_Target0 { return nope; }", "bad.hlsl", ShaderStage.Fragment, ShaderBytecode.Spirv), "a broken shader is refused", "nope");
            var stale = ShaderCompiler.StaleKept(Paths.Engine);
            Expect.That(stale.Count == 0, $"kept SPIR-V out of date (run `kettle shaders` and commit): {string.Join(", ", stale)}");
        }
        else Note.Add("DXC doesn't run here: the kept SPIR-V is used");

        // Metal: every shader through the same library a Mac uses, its resources where SDL looks for them
        var cache = new Kettle.Pipeline.ContentCache(Paths.Scratch("shader-cache"));
        var msl = ShaderCompiler.Library(Paths.Engine, ShaderBytecode.Msl, cache, keptSpirv: true);
        foreach (var name in sources.Keys)
            foreach (var stage in new[] { ShaderStage.Vertex, ShaderStage.Fragment })
            {
                string text = System.Text.Encoding.UTF8.GetString(msl(name, stage));
                string entry = stage == ShaderStage.Vertex ? "vertex " : "fragment ";
                Expect.That(text.Contains("#include <metal_stdlib>") && text.Contains(entry) && text.Contains(stage == ShaderStage.Vertex ? "VSMain(" : "PSMain("),
                    $"{name} {stage}: MSL with its entry point");
                n++;
            }
        string Fragment(string name) => System.Text.Encoding.UTF8.GetString(msl(name, ShaderStage.Fragment));
        string Vertex(string name) => System.Text.Encoding.UTF8.GetString(msl(name, ShaderStage.Vertex));
        // lit: Frame and Material are fragment uniform buffers 0 and 1; the lights' storage buffer comes after them
        string lit = Fragment("lit");
        Expect.That(lit.Contains("[[buffer(0)]]") && lit.Contains("[[buffer(1)]]") && lit.Contains("[[buffer(2)]]"), "lit: uniforms at buffers 0 and 1, lights at 2");
        Expect.That(Vertex("lit").Contains("[[buffer(0)]]") && Vertex("lit").Contains("[[stage_in]]"), "lit vertex: Object at buffer 0, vertices through stage_in");
        string post = Fragment("post");
        Expect.That(post.Contains("[[texture(3)]]") && post.Contains("[[sampler(3)]]") && post.Contains("[[buffer(0)]]"), "post: textures and samplers 0 to 3, uniforms at buffer 0");
        Note.Add($"{n} programs compiled (SPIR-V, DXIL, MSL)");
    }

    // ---- on the GPU ----

    static GpuDevice device;
    static SceneRenderer renderer;
    static string noGpu;

    /// <summary>The checks' one GPU device (made once; skips the check when there's no GPU).</summary>
    internal static GpuDevice Device { get { Gpu(); return device; } }

    /// <summary>Another renderer on the checks' device, at its own size (dispose it after). With
    /// <paramref name="project"/> (a folder, as Paths.Meadow; a relative one is under the engine), that project's content and surface
    /// details.</summary>
    internal static SceneRenderer NewRenderer(int width, int height, string project = null)
    {
        Gpu();
        var cache = new ContentCache(Path.Combine(Paths.Engine, ".artifacts", "shader-cache"));
        string root = project != null ? Paths.Of(project) : null;
        var r = new SceneRenderer(device, ShaderCompiler.Library(Paths.Engine, device.Bytecode, cache, projectRoot: root), width, height);
        if (root != null) r.ContentRoot = root;
        return r;
    }

    /// <summary>After a check threw (not a failed expectation): the device may be lost (D3D12 removes it on a GPU
    /// fault, and every later pipeline fails), so the checks' device is let go and made afresh for the next check.
    /// One fault then fails one check, not every GPU check after it.</summary>
    internal static void AfterFault(Exception e)
    {
        if (device == null) return;
        if (D3D12Diagnostics.Report() is string report) Console.WriteLine(report);   // KETTLE_GPU_DEBUG on Windows
        D3D12Diagnostics.Forget();
        Console.WriteLine($"      (the GPU device is made afresh after {e.GetType().Name})");
        try { renderer?.Dispose(); } catch (Exception) { }
        try { device.Dispose(); } catch (Exception) { }
        renderer = null; device = null;
        afterFault = true;
    }

    /// <summary>Set once a device was let go after a fault: a device that then can't be made is named as such (on
    /// D3D12 the lost device lingers while anything made on it is still alive, and SDL then finds no usable driver).</summary>
    static bool afterFault;

    static SceneRenderer Gpu()
    {
        if (renderer != null) return renderer;
        if (noGpu != null) throw new SkipCheck(noGpu);
        if (Environment.GetEnvironmentVariable("KETTLE_GPU_DEBUG") == "1" && GpuDevice.ChooseDriver() == "direct3d12")
            D3D12Diagnostics.Enable();   // DRED, so a lost device can say where it stopped
        var before = Leaks.Counts();
        try { device = new GpuDevice(headless: true, W, H, "checks"); D3D12Diagnostics.Capture(); }
        catch (InvalidOperationException e)
        {
            noGpu = (afterFault ? "no new GPU device after the last one was lost (something made on it still alive?): " : "no GPU here: ") + e.Message;
            throw new SkipCheck(noGpu);
        }
        var cache = new ContentCache(Path.Combine(Paths.Engine, ".artifacts", "shader-cache"));
        renderer = new SceneRenderer(device, ShaderCompiler.Library(Paths.Engine, device.Bytecode, cache), W, H);
        var after = Leaks.Counts();
        for (int i = 0; i < after.Length; i++) after[i] -= i < before.Length ? before[i] : 0;
        sharedMade = after;
        return renderer;
    }

    static long[] sharedMade;

    /// <summary>What the checks' shared device and renderer added to the leak counts, if the check just run made them
    /// (the runner doesn't count them against it), else null. Taken once.</summary>
    internal static long[] TakeShared() { var s = sharedMade; sharedMade = null; return s; }

    /// <summary>The shared renderer and device let go (the runner's end, before the leak report).</summary>
    internal static void Release()
    {
        try { renderer?.Dispose(); } catch (Exception) { }
        try { device?.Dispose(); } catch (Exception) { }
        renderer = null; device = null; sharedMade = null;
    }

    static LiveScene Meadow(out Runtime r)
    {
        r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        return r.Load(SceneFormat.Load(Paths.InMeadow("scenes/meadow.scene.json")), "meadow");
    }

    static (byte r, byte g, byte b) Px(byte[] p, int x, int y) { int i = (y * W + x) * 4; return (p[i], p[i + 1], p[i + 2]); }

    [Check("render-meadow", Order = 33)]
    static void Meadow()
    {
        var rr = Gpu();
        var scene = Meadow(out _);
        var px = rr.RenderAndRead(scene);
        string shot = Paths.Of("docs/status/m4-meadow.png");
        GpuDevice.WritePng(shot, px, W, H);
        Expect.Equal(3, rr.Draws, "shapes drawn (ground, oak, player)");
        var sky = Px(px, W / 2, 4);
        Expect.That(sky.b > sky.r && sky.b > 120, $"sky at the top is blue, got {sky}");
        var ground = Px(px, W / 2, H - 6);
        Expect.That(ground.g > ground.r && ground.g > ground.b, $"ground at the bottom is green, got {ground}");

        // against the stored picture: lavapipe is deterministic, so differences mean the renderer changed
        string golden = Paths.Of("checks/golden/meadow.png");
        if (!File.Exists(golden))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(golden)!);
            File.Copy(shot, golden);
            Note.Add("stored a new golden picture");
            return;
        }
        if (!rr.Device.Adapter.Contains("llvmpipe")) { Note.Add($"on {rr.Device.Adapter}: golden comparison is for lavapipe only"); return; }
        var img = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(golden), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        Expect.That(img.Width == W && img.Height == H, "golden size");
        int differ = 0; long total = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            int d = Math.Max(Math.Abs(px[i] - img.Data[i]), Math.Max(Math.Abs(px[i + 1] - img.Data[i + 1]), Math.Abs(px[i + 2] - img.Data[i + 2])));
            total += d;
            if (d > 8) differ++;
        }
        double mean = (double)total / (W * H);
        Expect.That(differ <= W * H / 500 && mean < 1.0, $"picture differs from {golden}: {differ} pixels off by more than 8, mean {mean:F2} (see {shot})");
        Note.Add($"matches the golden picture ({differ} pixels off, mean {mean:F2}); {rr.Device.Adapter}");
    }

    /// <summary>A rotation that looks from <paramref name="eye"/> at <paramref name="target"/> (Unity's LookRotation).</summary>
    internal static System.Numerics.Quaternion Look(System.Numerics.Vector3 eye, System.Numerics.Vector3 target)
    {
        var view = System.Numerics.Matrix4x4.CreateLookAtLeftHanded(eye, target, System.Numerics.Vector3.UnitY);
        System.Numerics.Matrix4x4.Invert(view, out var world);
        world.Translation = default;
        return System.Numerics.Quaternion.Normalize(System.Numerics.Quaternion.CreateFromRotationMatrix(world));
    }

    [Check("render-shadows", Order = 35)]
    static void Shadows()
    {
        using var rr = NewRenderer(W, H);
        var scene = Meadow(out _);
        scene.Find("Sun").transform.localEulerAngles = new System.Numerics.Vector3(20, -60, 0);   // late afternoon: long shadows
        var eye = new System.Numerics.Vector3(-2.5f, 2.6f, -4.5f);
        rr.SetCamera(eye, Look(eye, new System.Numerics.Vector3(0, 0.3f, 2.5f)), 55);
        var lit = rr.RenderAndRead(scene);
        Expect.Equal(4, rr.ShadowCascades, "cascades by default");
        int casters = rr.ShadowDraws;
        Expect.That(casters >= 3, $"casters drawn into the atlas: {casters}");
        GpuDevice.WritePng(Paths.Of("docs/status/m4-shadows.png"), lit, W, H);

        rr.ShadowCascades = 0;
        var flat = rr.RenderAndRead(scene);
        Expect.Equal(0, rr.ShadowDraws, "no casters with shadows off");
        GpuDevice.WritePng(Path.Combine(Paths.Scratch("shadows"), "off.png"), flat, W, H);
        rr.ShadowCascades = 4;

        // shadows only ever darken, and only some of the picture: acne would darken much of the lit ground
        int darker = 0, lighter = 0;
        for (int i = 0; i < lit.Length; i += 4)
        {
            int d = (lit[i] + lit[i + 1] + lit[i + 2]) - (flat[i] + flat[i + 1] + flat[i + 2]);
            if (d < -24) darker++;
            else if (d > 6) lighter++;
        }
        int total = W * H;
        Expect.Equal(0, lighter, "pixels made lighter by shadows");
        Expect.That(darker > total / 100, $"shadowed pixels: {darker} of {total}");
        Expect.That(darker < total / 6, $"too much in shadow (acne?): {darker} of {total}");
        // open ground near the camera is in sun: the same with and without shadows
        var a = Px(lit, W / 2, H - 4); var b = Px(flat, W / 2, H - 4);
        Expect.That(Math.Abs(a.g - b.g) <= 2, $"open ground unchanged: {a} vs {b}");

        // a sun that casts none
        var sun = scene.Find("Sun").GetComponent<Light>();
        sun.shadows = LightShadows.None;
        var off = rr.RenderAndRead(scene);
        Expect.That(off.AsSpan().SequenceEqual(flat), "Light.shadows = None matches shadows off");
        sun.shadows = LightShadows.Soft;
        Note.Add($"{darker * 100.0 / total:F1}% of the picture in shadow, {casters} caster draws over 4 cascades");
    }

    [Check("render-allocations", Order = 34)]
    static void Allocations()
    {
        var rr = Gpu();
        var scene = Meadow(out var r);
        for (int i = 0; i < 10; i++) { r.Tick(1 / 60.0); rr.Render(scene); }
        int frames = int.Parse(Environment.GetEnvironmentVariable("KETTLE_RENDER_FRAMES") ?? "60");
        var sw = Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < frames; i++) { r.Tick(1 / 60.0); rr.Render(scene); }
        rr.Device.WaitIdle();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        double ms = sw.Elapsed.TotalMilliseconds / frames;
        Expect.Equal(0L, bytes, $"bytes allocated rendering {frames} frames");
        Note.Add($"0 bytes over {frames} frames; {ms:F1} ms a frame at {W}x{H} on {rr.Device.Driver}");
    }
}
