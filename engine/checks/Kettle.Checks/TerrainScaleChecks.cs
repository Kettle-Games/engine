using System.Diagnostics;
using System.Numerics;
using Kettle.Kernel;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>
/// A big terrain as the editor paints it (goal 11): an Overworld-sized ground (2400 m, 1025² samples, a 2048² painted
/// ground picture) drawn with Kettle/Flat Terrain, its frame time at rest, and what one brush dab sends to the GPU
/// (sculpt and paint) on top of a frame's own uploads. Run on a made-up ground of that size every push, and on Bards'
/// converted Overworld when it is here (bards-terrain-scale). Pictures in docs/status/render/terrain-scale*.png.
/// </summary>
static class TerrainScaleChecks
{
    const int W = 640, H = 360;

    internal record struct Numbers(double FrameMs, double LodMs, long FrameBytes, long RaiseBytes, long PaintBytes, int Draws, double LodOff, double NearLodOff, string Levels);

    [Check("terrain-scale", Order = 82)]
    static void Scale()
    {
        string dir = Paths.Scratch("terrain-scale");
        KernelChecks.CopyMeadow(dir);
        BigTerrain(dir);
        var n = Measure(dir, "terrains/big.terrain.json", "terrain-scale");
        Expect.That(n.RaiseBytes < 256 * 1024, $"a sculpt dab sends {n.RaiseBytes / 1024} KB");
        Expect.That(n.PaintBytes < 64 * 1024, $"a paint dab sends {n.PaintBytes / 1024} KB");
        Expect.That(n.LodOff < 0.08, $"far chunks at a coarser level (5 px off at most) change {n.LodOff:P2} of the picture");
        Expect.That(n.NearLodOff < 0.0025, $"lit as the full-resolution ground: the near half differs in {n.NearLodOff:P2} of its pixels");
        Expect.That(n.LodMs < n.FrameMs, $"and draw faster ({n.LodMs:F1} ms against {n.FrameMs:F1})");
    }

    /// <summary>terrains/big.terrain.json in <paramref name="dir"/> (a copy of Meadow): rolling hills and a ridge,
    /// 1025² samples over 2400 m, with a 2048² painted ground picture.</summary>
    static void BigTerrain(string dir)
    {
        // rolling hills and a ridge, 1025² samples over 2400 m, 500 m high at full value
        const int res = 1025;
        var raw = new byte[res * res * 2];
        for (int z = 0; z < res; z++)
            for (int x = 0; x < res; x++)
            {
                float u = x / (float)(res - 1), v = z / (float)(res - 1);
                float h = 0.08f + 0.05f * MathF.Sin(u * 17) * MathF.Cos(v * 13) + 0.03f * MathF.Sin(u * 61 + v * 47)
                    + 0.25f * MathF.Exp(-MathF.Pow((u - 0.6f) * 9, 2)) * (0.6f + 0.4f * MathF.Sin(v * 9));
                ushort s = (ushort)Math.Clamp(h * 65535, 0, 65535);
                raw[(z * res + x) * 2] = (byte)s; raw[(z * res + x) * 2 + 1] = (byte)(s >> 8);
            }
        Directory.CreateDirectory(Path.Combine(dir, "terrains"));
        File.WriteAllBytes(Path.Combine(dir, "terrains", "big.r16"), raw);
        var ground = new byte[2048 * 2048 * 4];
        for (int y = 0; y < 2048; y++)
            for (int x = 0; x < 2048; x++)
            {
                int i = (y * 2048 + x) * 4;
                float g = 0.5f + 0.25f * MathF.Sin(x * 0.031f) * MathF.Cos(y * 0.027f) + 0.25f * MathF.Sin((x + y) * 0.0041f);
                ground[i] = (byte)(70 + 60 * g); ground[i + 1] = (byte)(110 + 50 * g); ground[i + 2] = (byte)(50 + 30 * g); ground[i + 3] = 255;
            }
        Directory.CreateDirectory(Path.Combine(dir, "Assets"));
        GpuDevice.WritePng(Path.Combine(dir, "Assets", "ground.png"), ground, 2048, 2048);
        File.WriteAllText(Path.Combine(dir, "terrains", "big.terrain.json"), """
            {
              "kettle": "terrain",
              "version": 1,
              "size": [2400, 500, 2400],
              "resolution": 1025,
              "base": {"heights": "big.r16"},
              "paint": [{"name": "Ground", "diffuse": "Assets/ground.png", "tileSize": [2400, 2400], "tileOffset": [0, 0]}],
              "layers": []
            }
            """);
    }

    /// <summary>A terrain builds its meshes on a worker from Awake; strokes drawn while it builds (an editor script
    /// shaping a terrain just made) show in every chunk once drawn, none left at the heights from before them.</summary>
    [Check("terrain-build-race", Order = 82)]
    static void BuildRace()
    {
        string dir = Paths.Scratch("terrain-build-race");
        KernelChecks.CopyMeadow(dir);
        BigTerrain(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        TerrainModule.Register(r, dir);
        var bridge = new LiveBridge(k, r);
        var live = bridge.Start();
        var a = k.Run("create Ground with Transform localPosition=(-1200, 0, -1200) Terrain data=\"terrains/big.terrain.json\" collide=false", Who.Check);
        Expect.That(a.Ok, "the terrain: " + a.Text);
        r.Step();   // its Awake: the meshes start building on a worker
        // at once, while they build, as a script's strokes go in: hills all over it, straight into its heights
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        var d = terrain.terrainData;   // (the data, not the meshes: it doesn't wait for the build)
        for (int i = 0; i < 6; i++)
        {
            var hill = new TerrainStroke { Tool = TerrainTool.Raise, Radius = 260, Strength = 40, Hardness = 0 };
            hill.Dabs.Add(new TerrainDab { X = 300 + i * 360, Z = i % 2 == 0 ? 700 : 1700, P = 1 });
            d.AddStroke(hill, "Land");
            Thread.Sleep(25);   // spread over the build (some 150-350 ms here): chunks built before a hill and after it
        }
        using var rr = RenderChecks.NewRenderer(64, 36);
        for (int i = 0; i < 3; i++) { r.Step(); rr.Render(bridge.Active); }
        float worst = 0; int worstChunk = -1, off = 0;
        for (int c = 0; c < terrain.ChunkCount; c++)
        {
            bool bad = false;
            foreach (bool steep in new[] { false, true })
                foreach (var v in terrain.ChunkMesh(c, steep).Vertices)
                {
                    float e = MathF.Abs(v.Position.Y - d.Height(v.Position.X, v.Position.Z));
                    if (e > 0.01f) bad = true;
                    if (e > worst) { worst = e; worstChunk = c; }
                }
            if (bad) off++;
        }
        Expect.That(off == 0, $"{off} of {terrain.ChunkCount} chunks drawn off the heights (by {worst:F2} m at most, chunk {worstChunk})");
        Note.Add($"strokes drawn as a terrain builds: every chunk on the heights ({worst:F3} m at most)");
    }

    [Check("bards-terrain-scale", Order = 67, Slow = true)]
    static void Bards()
    {
        string converted = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output
        string file = Path.Combine(converted, "terrains", "overworld-terrain.terrain.json");
        if (!File.Exists(file)) throw new SkipCheck("no converted Bards (run bards-convert first)");
        // only the terrain and its ground picture: nothing of Bards' is copied into the repository
        string dir = Paths.Scratch("bards-terrain-scale");
        KernelChecks.CopyMeadow(dir);
        Directory.CreateDirectory(Path.Combine(dir, "terrains"));
        foreach (var f in Directory.GetFiles(Path.Combine(converted, "terrains"))) File.Copy(f, Path.Combine(dir, "terrains", Path.GetFileName(f)), true);
        string pictures = Path.Combine(dir, "Assets", "World", "Generated");
        Directory.CreateDirectory(pictures);
        File.Copy(Path.Combine(converted, "Assets", "World", "Generated", "Ground.png"), Path.Combine(pictures, "Ground.png"), true);
        var n = Measure(dir, "terrains/overworld-terrain.terrain.json", "bards-terrain-scale");
        Expect.That(n.RaiseBytes < 256 * 1024, $"a sculpt dab sends {n.RaiseBytes / 1024} KB");
        Expect.That(n.PaintBytes < 64 * 1024, $"a paint dab sends {n.PaintBytes / 1024} KB");
        Expect.That(n.LodOff < 0.08, $"far chunks at a coarser level (5 px off at most) change {n.LodOff:P2} of the picture");
        Expect.That(n.NearLodOff < 0.01, $"lit as the full-resolution ground: the near half differs in {n.NearLodOff:P2} of its pixels");
        Expect.That(n.LodMs < n.FrameMs, $"and draw faster ({n.LodMs:F1} ms against {n.FrameMs:F1})");
    }

    /// <summary>Where two pictures differ, white on black (any channel off by more than 2).</summary>
    static byte[] DiffPicture(byte[] a, byte[] b)
    {
        var o = new byte[a.Length];
        for (int i = 0; i < a.Length; i += 4)
        {
            bool off = Math.Abs(a[i] - b[i]) > 2 || Math.Abs(a[i + 1] - b[i + 1]) > 2 || Math.Abs(a[i + 2] - b[i + 2]) > 2;
            o[i] = o[i + 1] = o[i + 2] = off ? (byte)255 : (byte)0; o[i + 3] = 255;
        }
        return o;
    }

    /// <summary>How long this machine takes to send <paramref name="bytes"/> to the GPU in a new vertex buffer (made,
    /// filled and waited for, as a rebuilt chunk's meshes may need new ones): the best of five.</summary>
    static double SendMs(GpuDevice device, int bytes)
    {
        var data = new byte[bytes];
        for (int i = 0; i < data.Length; i++) data[i] = (byte)i;
        double best = double.MaxValue;
        for (int i = 0; i < 5; i++)
        {
            var watch = Stopwatch.StartNew();
            using var buffer = device.CreateBuffer(BufferUsage.Vertex, bytes, "send speed");
            buffer.UploadNow<byte>(data);
            device.WaitIdle();
            best = Math.Min(best, watch.Elapsed.TotalMilliseconds);
        }
        return best;
    }

    /// <summary>The terrain at <paramref name="terrainFile"/> in the project at <paramref name="dir"/>, its corner at
    /// (-1200, 0, -1200): a shot and frame time at rest, then the bytes a dab of each brush sends.</summary>
    internal static Numbers Measure(string dir, string terrainFile, string shot)
    {
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        TerrainModule.Register(r, dir);
        var bridge = new LiveBridge(k, r);
        var live = bridge.Start();
        var a = k.Run($"create Ground with Transform localPosition=(-1200, 0, -1200) Terrain data=\"{terrainFile}\" collide=false", Who.Check);
        Expect.That(a.Ok, "the terrain: " + a.Text);
        a = k.Run("create Sun with Transform localRotation=(40, 30, 0) Light kind=Directional intensity=1.2", Who.Check);
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        Expect.That(terrain?.terrainData?.Heights != null, "the terrain loads");
        terrain.materialTemplate = new Material(Shader.Find("Kettle/Flat Terrain")) { name = "ground" };

        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var eye = new Vector3(60, 420, -760);   // high over the south of the world, looking north across it
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(120, 40, -120)), 60);
        const int frames = 20;
        // at rest, every chunk at every sample (heightmapPixelError 0), then far ones coarser (Unity's default 5 px):
        // a shot, the frame's time and its own uploads
        (byte[] px, double ms, long bytes, int draws) AtRest(float pixelError, string name)
        {
            terrain.heightmapPixelError = pixelError;
            for (int i = 0; i < 4; i++) { r.Step(); rr.Render(bridge.Active); }
            rr.Device.WaitIdle();
            var shot = rr.RenderAndRead(bridge.Active);
            GpuDevice.WritePng(Paths.Of($"docs/status/render/{name}.png"), shot, W, H);
            long b0 = GpuDevice.BytesUploaded;
            var watch = Stopwatch.StartNew();
            for (int i = 0; i < frames; i++) { r.Step(); rr.Render(bridge.Active); rr.Device.WaitIdle(); }
            return (shot, watch.Elapsed.TotalMilliseconds / frames, (GpuDevice.BytesUploaded - b0) / frames, rr.Draws - rr.CulledDraws);
        }
        var (px, ms, frameBytes, draws) = AtRest(0, shot);
        var (lodPx, lodMs, _, _) = AtRest(5, shot + "-lod");
        var counts = new int[4];
        for (int i = 0; i < terrain.ChunkCount; i++) counts[terrain.ChunkLevel(i)]++;
        string levels = $"{counts[0]}/{counts[1]}/{counts[2]}/{counts[3]} chunks at levels 0-3";
        // coarser chunks light their pixels from the full-resolution ground: away from outlines the picture is the
        // same, so the near half (ground everywhere, few outlines) barely differs. Its pixels are matched within two
        // of where they were, since a coarser mesh moves the ground a pixel or two (Unity's error is in pixels); a
        // shade from the coarse faces (a sawtooth across the ground) moves no closer
        int off = 0, nearOff = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            int d = Math.Abs(px[i] - lodPx[i]) + Math.Abs(px[i + 1] - lodPx[i + 1]) + Math.Abs(px[i + 2] - lodPx[i + 2]);
            if (d > 24) off++;
            int x = i / 4 % W, y = i / 4 / W;
            if (y < H / 2 || d <= 12) continue;
            int best = d;
            for (int dy = -2; dy <= 2 && best > 12; dy++)
                for (int dx = -2; dx <= 2 && best > 12; dx++)
                {
                    int xx = x + dx, yy = y + dy;
                    if (xx < 0 || yy < 0 || xx >= W || yy >= H) continue;
                    int j = (yy * W + xx) * 4;
                    best = Math.Min(best, Math.Abs(px[j] - lodPx[i]) + Math.Abs(px[j + 1] - lodPx[i + 1]) + Math.Abs(px[j + 2] - lodPx[i + 2]));
                }
            if (best > 12) nearOff++;
        }
        double lodOff = off / (double)(W * H), nearLodOff = nearOff / (W * H / 2.0);
        GpuDevice.WritePng(Paths.Of($"docs/status/render/{shot}-lod-diff.png"), DiffPicture(px, lodPx), W, H);

        // a dab a frame, beyond the frame's own: a hill raised (Bards' brush, 26 m), then a 2.5 m path painted
        var brush = k.Terrain;
        var target = brush.Find("Ground");
        // the slowest frame while a stroke's end settles but one (a runtime's one-off stall: a method compiled again
        // faster, a pool thread started; 44 ms seen once here, beside frames of 2-9 ms); a frame while stroking
        double worst = 0, slowest = 0, stroking = 0;
        int settleFrames = 0, worstAt = 0;
        long slowestBytes = 0, mostBytes = 0;   // sent to the GPU in the slowest settle frame, and in any
        long Dabs(TerrainStroke s, Vector2 from, Vector2 step)
        {
            brush.Begin(target, s, Who.Check);
            for (int i = 0; i < 3; i++) { brush.Dab(from.X + i * step.X, from.Y + i * step.Y); r.Step(); rr.Render(bridge.Active); }
            rr.Device.WaitIdle();
            long at = GpuDevice.BytesUploaded;
            var dabbing = Stopwatch.StartNew();
            for (int i = 3; i < 3 + frames; i++) { brush.Dab(from.X + i * step.X, from.Y + i * step.Y); r.Step(); rr.Render(bridge.Active); }
            rr.Device.WaitIdle();
            stroking = Math.Max(stroking, dabbing.Elapsed.TotalMilliseconds / frames);
            long each = (GpuDevice.BytesUploaded - at) / frames - frameBytes;
            // the stroke ends (undone here): its chunks build again a few levels a frame, each frame timed
            brush.Cancel();
            int n = 0;
            do
            {
                long sent = GpuDevice.BytesUploaded;
                var one = Stopwatch.StartNew();
                r.Step(); rr.Render(bridge.Active); rr.Device.WaitIdle();
                double ms1 = one.Elapsed.TotalMilliseconds;
                sent = GpuDevice.BytesUploaded - sent;
                mostBytes = Math.Max(mostBytes, sent);
                if (ms1 > slowest) { worst = slowest; slowest = ms1; worstAt = n; slowestBytes = sent; }
                else worst = Math.Max(worst, ms1);
                n++;
            } while (terrain.Settling && n < 200);
            Expect.That(!terrain.Settling, $"the stroke's end settles ({n} frames)");
            settleFrames = Math.Max(settleFrames, n);
            for (int i = 0; i < 2; i++) { r.Step(); rr.Render(bridge.Active); }
            return Math.Max(0, each);
        }
        // once untimed first: the first stroke's end runs code for the first time (compiled then; 40 ms on a Mac runner)
        Dabs(new TerrainStroke { Tool = TerrainTool.Raise, Radius = 26, Strength = 0.01f, Hardness = 0.9f }, new Vector2(-100, 40), new Vector2(1.5f, 0.5f));
        worst = 0; slowest = 0; stroking = 0; settleFrames = 0; slowestBytes = mostBytes = 0;
        long raise = Dabs(new TerrainStroke { Tool = TerrainTool.Raise, Radius = 26, Strength = 0.01f, Hardness = 0.9f }, new Vector2(100, 0), new Vector2(1.5f, 0.5f));
        a = k.Run("terrain paint-layer Ground \"Dirt\" color #8C6A48", Who.Check);
        Expect.That(a.Ok, "a paint layer: " + a.Text);
        long paint = Dabs(new TerrainStroke { Tool = TerrainTool.Paint, Paint = "Dirt", Radius = 2.5f, Strength = 0.9f, Hardness = 0.4f }, new Vector2(70, -35), new Vector2(1.2f, 0.9f));
        rr.Device.WaitIdle();
        // a stroke kept (a flattened field mid-view, whose chunks stay coarse): the coarser chunks' ground sends only its
        // changed rows, and lights as one made whole would (made whole here by lifting the terrain a millimetre)
        terrain.heightmapPixelError = 5;
        brush.Begin(target, new TerrainStroke { Tool = TerrainTool.Flatten, Target = float.NaN, Radius = 120, Strength = 1, Hardness = 0.8f }, Who.Check);
        for (int i = 0; i < 40; i++) { brush.Dab(90 + i % 10 * 8, -150 + i % 10 * 6); r.Step(); rr.Render(bridge.Active); }
        brush.End();
        r.Step(); rr.Render(bridge.Active);   // the frame that starts its rebuild
        for (int i = 0; i < 200 && terrain.Settling; i++) { r.Step(); rr.Render(bridge.Active); }
        Expect.That(!terrain.Settling, "the kept stroke settles");
        for (int i = 0; i < 3; i++) { r.Step(); rr.Render(bridge.Active); }
        rr.Device.WaitIdle();
        var kept = rr.RenderAndRead(bridge.Active);
        Expect.That(k.Run("set Ground.Transform.localPosition (-1200, 0.001, -1200)", Who.Check).Ok, "the terrain lifted");
        for (int i = 0; i < 3; i++) { r.Step(); rr.Render(bridge.Active); }
        rr.Device.WaitIdle();
        var whole = rr.RenderAndRead(bridge.Active);
        int rowsOff = 0, moved = 0;
        for (int i = 0; i < kept.Length; i += 4)
        {
            if (Math.Abs(kept[i] - whole[i]) + Math.Abs(kept[i + 1] - whole[i + 1]) + Math.Abs(kept[i + 2] - whole[i + 2]) > 6) rowsOff++;
            if (Math.Abs(kept[i] - lodPx[i]) + Math.Abs(kept[i + 1] - lodPx[i + 1]) + Math.Abs(kept[i + 2] - lodPx[i + 2]) > 12) moved++;
        }
        if (rowsOff >= W * H / 2000) GpuDevice.WritePng(Path.Combine(Paths.Scratch(shot + "-kept"), "diff.png"), DiffPicture(kept, whole), W, H);
        Expect.That(moved > 500, $"the kept stroke shows ({moved} pixels changed)");
        Expect.That(rowsOff < W * H / 2000, $"the ground's changed rows light as a whole ground would ({rowsOff} pixels differ)");
        // a stroke's end rebuilds only the chunks it moved, spread over frames: no frame much slower than a stroke's own
        // (this machine's frame, whatever its GPU), and settled in a few
        // Allowed on top: sending what a settle frame sends (a chunk's meshes, which it can't send less of), at this
        // machine's own speed of sending, measured here. A Mac runner's paravirtual GPU takes ~25 ms for 1.2 MB beside
        // 4 ms stroking frames (next 94ebd0b); a desktop GPU or lavapipe a millisecond or two.
        double sendMs = SendMs(rr.Device, (int)Math.Max(mostBytes, 64 * 1024));
        Expect.That(worst < stroking * 2 + 15 + sendMs * 1.5, $"the slowest frame but one as a stroke's end settles takes {worst:F0} ms (the slowest {slowest:F0} ms, frame {worstAt} of {settleFrames}, sending {slowestBytes / 1024} KB; a frame while stroking {stroking:F0} ms; {mostBytes / 1024} KB sent in a settle frame at most, {sendMs:F1} ms to send here)");
        // and what a settle frame sends is bounded: about one chunk's meshes at every sample (1.2 MB), not three (the cores)
        // nor a whole ground picture (16 MB, a paint stroke undone): uploads are what made the Mac runner's settle frames slow
        Expect.That(mostBytes < 1600 * 1024, $"a settle frame sends {mostBytes / 1024} KB at most (about a chunk's meshes)");
        string said = $"{terrainFile}: {ms:F1} ms a frame at rest ({draws} draws, {frameBytes / 1024} KB a frame), {lodMs:F1} ms with far chunks coarser ({levels}, {lodOff:P2} of the picture changed, {nearLodOff:P2} of its near half beyond a 2 px shift); a sculpt dab sends {raise / 1024} KB, a paint dab {paint / 1024} KB; a stroke's end settles over {settleFrames} frames, the slowest but one {worst:F0} ms (the slowest {slowest:F0} ms; stroking {stroking:F0} ms; {mostBytes / 1024} KB a settle frame at most, {sendMs:F1} ms to send here), a kept one's ground off a whole one's in {rowsOff} pixels";
        Note.Add(said);
        return new Numbers(ms, lodMs, frameBytes, raise, paint, draws, lodOff, nearLodOff, levels);
    }
}
