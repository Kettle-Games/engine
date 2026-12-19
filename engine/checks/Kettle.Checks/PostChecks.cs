using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: post-processing volumes. Each effect is switched on alone against a picture with none, and
/// must change what it should and leave the rest; volumes blend by priority, weight and distance.</summary>
static class PostChecks
{
    static string Id(int n) => (0x506f737400000000L + n).ToString("x16");
    static string F(float f) => f.ToString(CultureInfo.InvariantCulture);

    /// <summary>A sunny valley: two rows of pillars running into the distance, a glowing block near the camera and a
    /// global volume with the look Bards sets (bloom, vignette, fog, far blur, a warm grade).</summary>
    internal static string Valley(bool volume, string extraVolumes = "")
    {
        int n = 1;
        var sb = new StringBuilder("{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Valley\", \"objects\": [\n");
        void Obj(string name, string transform, string components)
        {
            if (n > 1) sb.Append(",\n");
            sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"{name}\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\"{transform}}}");
            foreach (var c in components.Split('|', StringSplitOptions.RemoveEmptyEntries)) sb.Append($", {{\"$id\": \"{Id(n++)}\", {c}}}");
            sb.Append("]}");
        }
        Obj("Camera", ", \"localPosition\": [0, 1.7, -10], \"localRotation\": [3, 0, 0]", "\"$type\": \"Camera\", \"fov\": 60, \"far\": 400, \"background\": \"#9DC0E6\"");
        Obj("Sun", ", \"localRotation\": [40, 30, 0]", "\"$type\": \"Light\", \"kind\": \"directional\", \"color\": \"#FFF4E0\", \"intensity\": 2.2");
        Obj("Ground", ", \"localScale\": [400, 1, 400]", "\"$type\": \"Shape\", \"mesh\": \"plane\", \"color\": \"#6E8B4E\", \"roughness\": 0.9");
        for (int i = 0; i < 16; i++)
            foreach (int side in new[] { -1, 1 })
                Obj($"Pillar{i}{(side < 0 ? "L" : "R")}", $", \"localPosition\": [{F(side * 4.5f)}, 3, {F(i * 10)}], \"localScale\": [1, 3, 1]",
                    $"\"$type\": \"Shape\", \"mesh\": \"cylinder\", \"color\": \"{(i % 2 == 0 ? "#D8D0C0" : "#8A6A50")}\", \"roughness\": 0.5");
        Obj("Glow", ", \"localPosition\": [1.6, 0.6, -5], \"localScale\": [0.8, 1.2, 0.8]", "\"$type\": \"Shape\", \"mesh\": \"cube\", \"color\": \"#FFFFFF\", \"emissive\": \"#FFE8C0\"");
        Obj("Ball", ", \"localPosition\": [-1.8, 0.5, -4]", "\"$type\": \"Shape\", \"mesh\": \"sphere\", \"color\": \"#B03A2E\", \"roughness\": 0.3");
        if (volume)
            Obj("Look", "",
                "\"$type\": \"Volume\", \"isGlobal\": true" +
                "|\"$type\": \"Tonemapping\", \"mode\": \"aces\"" +
                "|\"$type\": \"Bloom\", \"threshold\": 0.9, \"intensity\": 1, \"scatter\": 0.7" +
                "|\"$type\": \"Vignette\", \"intensity\": 0.35, \"smoothness\": 0.4" +
                "|\"$type\": \"Fog\", \"mode\": \"linear\", \"color\": \"#C8D4E0\", \"start\": 15, \"end\": 170" +
                "|\"$type\": \"DepthOfField\", \"mode\": \"gaussian\", \"gaussianStart\": 25, \"gaussianEnd\": 90, \"gaussianMaxRadius\": 1" +
                "|\"$type\": \"ColorAdjustments\", \"postExposure\": 0.15, \"contrast\": 12, \"saturation\": 12" +
                "|\"$type\": \"WhiteBalance\", \"temperature\": 12" +
                "|\"$type\": \"SplitToning\", \"shadows\": \"#6A80A0\", \"highlights\": \"#E0C495\", \"balance\": 0");
        sb.Append(extraVolumes);
        sb.Append("\n]}");
        return sb.ToString();
    }

    static Entity Find(LiveScene scene, string name)
    {
        foreach (var e in scene.roots) if (e.name == name) return e;
        throw new InvalidOperationException("no " + name);
    }

    [Check("render-post", Order = 39)]
    static void Post()
    {
        const int W = 960, H = 540;
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(Valley(true), "valley"), "valley");
        var look = Find(scene, "Look");
        var effects = look.components.Where(c => c is not Transform and not Volume).ToList();
        Expect.Equal(8, effects.Count, "effects on the volume");

        var on = rr.RenderAndRead(scene);
        string graphOn = rr.Graph;
        Expect.That(graphOn.Contains("bloom-0") && graphOn.Contains("bloom-up-0") && graphOn.Contains("dof-coc") && graphOn.Contains("dof-down"), "bloom and depth of field passes in the frame:\n" + graphOn);
        Expect.Equal(TonemappingMode.ACES, rr.Post.Tonemapping, "tonemapping from the volume");
        Expect.That(MathF.Abs(rr.Post.BloomIntensity - 1) < 1e-5f && rr.Post.Fog == FogMode.Linear && rr.Post.DofOn, "settings from the volume");

        // every effect off: the plain picture, and the passes leave the frame
        foreach (var c in effects) c.enabled = false;
        var off = rr.RenderAndRead(scene);
        Expect.That(!rr.Graph.Contains("bloom") && !rr.Graph.Contains("dof"), "no bloom or blur passes when nothing uses them:\n" + rr.Graph);
        var stitched = new byte[on.Length];
        for (int y = 0; y < H; y++)
        {
            Array.Copy(off, y * W * 4, stitched, y * W * 4, W * 2);
            Array.Copy(on, y * W * 4 + W * 2, stitched, y * W * 4 + W * 2, W * 2);
        }
        GpuDevice.WritePng(Paths.Of("docs/status/m4-post.png"), on, W, H);

        string scratch = Paths.Scratch("post");
        GpuDevice.WritePng(Path.Combine(scratch, "before-after.png"), stitched, W, H);
        byte[] Only<T>() where T : Behaviour
        {
            foreach (var c in effects) c.enabled = c is T;
            var picture = rr.RenderAndRead(scene);
            GpuDevice.WritePng(Path.Combine(scratch, typeof(T).Name + ".png"), picture, W, H);
            return picture;
        }
        double Mean(byte[] p, int x0, int y0, int x1, int y1, int channel = -1)
        {
            double sum = 0; int count = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    int i = (y * W + x) * 4;
                    sum += channel >= 0 ? p[i + channel] : 0.2126 * p[i] + 0.7152 * p[i + 1] + 0.0722 * p[i + 2];
                    count++;
                }
            return sum / count;
        }
        // where the horizon is: the band just under it holds the far pillars and ground
        int horizon = H / 2 - (int)(H / 2 * MathF.Tan(3 * MathF.PI / 180) / MathF.Tan(30 * MathF.PI / 180));
        var notes = new List<string>();

        // bloom: light spreads round the glowing block, the sky stays put
        var bloom = Only<Bloom>();
        double glowOff = Mean(off, 0, horizon, W, H), glowOn = Mean(bloom, 0, horizon, W, H);
        Expect.That(glowOn > glowOff + 1, $"bloom brightens: {glowOff:F1} → {glowOn:F1}");
        notes.Add($"bloom +{glowOn - glowOff:F1}");

        // vignette: corners darker, the middle the same
        var vig = Only<Vignette>();
        double cornerOff = Mean(off, 0, 0, W / 10, H / 10), cornerOn = Mean(vig, 0, 0, W / 10, H / 10);
        double midOff = Mean(off, W * 9 / 20, H * 9 / 20, W * 11 / 20, H * 11 / 20), midOn = Mean(vig, W * 9 / 20, H * 9 / 20, W * 11 / 20, H * 11 / 20);
        Expect.That(cornerOn < cornerOff * 0.85, $"vignette darkens the corners: {cornerOff:F1} → {cornerOn:F1}");
        Expect.That(Math.Abs(midOn - midOff) < 2, $"vignette leaves the middle: {midOff:F1} → {midOn:F1}");
        notes.Add($"vignette corners {cornerOff:F0}→{cornerOn:F0}");

        // fog: the far ground goes towards the fog's colour, the near ground hardly changes
        var fog = Only<Fog>();
        double FogDistance(byte[] p, int y0, int y1)
        {
            double d = 0; int count = 0;
            for (int y = y0; y < y1; y++)
                for (int x = W / 4; x < W * 3 / 4; x++)
                {
                    int i = (y * W + x) * 4;
                    d += Math.Abs(p[i] - 0xC8) + Math.Abs(p[i + 1] - 0xD4) + Math.Abs(p[i + 2] - 0xE0);
                    count++;
                }
            return d / count;
        }
        double farOff = FogDistance(off, horizon + 2, horizon + 12), farOn = FogDistance(fog, horizon + 2, horizon + 12);
        double nearOff = FogDistance(off, H - 20, H), nearOn = FogDistance(fog, H - 20, H);
        Expect.That(farOn < farOff * 0.6, $"fog covers the distance: {farOff:F0} → {farOn:F0} from its colour");
        Expect.That(Math.Abs(nearOn - nearOff) < 4, $"fog spares the near ground: {nearOff:F0} → {nearOn:F0}");
        notes.Add($"fog far {farOff:F0}→{farOn:F0}");

        // depth of field: the far pillars lose their edges, the near ground keeps them
        var dof = Only<DepthOfField>();
        double Edges(byte[] p, int y0, int y1)
        {
            double e = 0;
            for (int y = y0; y < y1; y++)
                for (int x = 1; x < W; x++)
                {
                    int i = (y * W + x) * 4;
                    e += Math.Abs(p[i] - p[i - 4]) + Math.Abs(p[i + 1] - p[i - 3]) + Math.Abs(p[i + 2] - p[i - 2]);
                }
            return e;
        }
        double edgeOff = Edges(off, horizon - 30, horizon + 4), edgeOn = Edges(dof, horizon - 30, horizon + 4);
        Expect.That(edgeOn < edgeOff * 0.8, $"far blur softens the distance: edges {edgeOff:F0} → {edgeOn:F0}");
        double nearDiff = 0;
        for (int i = (H - 60) * W * 4; i < on.Length; i++) nearDiff += Math.Abs(dof[i] - off[i]);
        nearDiff /= 60 * W * 4;
        Expect.That(nearDiff < 1.5, $"far blur leaves the near ground: mean change {nearDiff:F2}");
        notes.Add($"blur edges {edgeOff / 1000:F0}k→{edgeOn / 1000:F0}k");

        // grading: no saturation is grey; warmth raises red over blue
        var adjust = effects.OfType<ColorAdjustments>().First();
        float savedSaturation = adjust.saturation;
        adjust.saturation = -100;
        var grey = Only<ColorAdjustments>();
        int coloured = 0;
        for (int i = 0; i < grey.Length; i += 4) if (Math.Max(Math.Abs(grey[i] - grey[i + 1]), Math.Abs(grey[i + 1] - grey[i + 2])) > 3) coloured++;
        Expect.Equal(0, coloured, "saturation -100 leaves no colour");
        adjust.saturation = savedSaturation;
        var warm = Only<WhiteBalance>();
        double rbOff = Mean(off, 0, 0, W, H, 0) - Mean(off, 0, 0, W, H, 2), rbOn = Mean(warm, 0, 0, W, H, 0) - Mean(warm, 0, 0, W, H, 2);
        Expect.That(rbOn > rbOff + 3, $"a warmer white balance: red - blue {rbOff:F1} → {rbOn:F1}");
        var tm = effects.OfType<Tonemapping>().First();
        tm.mode = TonemappingMode.Neutral;
        var neutral = Only<Tonemapping>();
        tm.mode = TonemappingMode.ACES;
        Expect.That(Math.Abs(Mean(neutral, 0, 0, W, H) - Mean(off, 0, 0, W, H)) > 1, "neutral tonemapping differs from ACES");

        // volumes blend: priority, weight, and a local box fading over its blend distance
        foreach (var c in effects) c.enabled = true;
        var mix = r.Load(SceneFormat.Read(Valley(false, ",\n" + string.Join(",\n",
            VolumeObject("A", 0, 1, true, "", "\"$type\": \"ColorAdjustments\", \"postExposure\": 1|\"$type\": \"Bloom\", \"intensity\": 0.5"),
            VolumeObject("B", 1, 0.5f, true, "", "\"$type\": \"ColorAdjustments\", \"postExposure\": 3"),
            VolumeObject("C", 2, 1, false, ", \"localPosition\": [20, 0, -10]", "\"$type\": \"Vignette\", \"intensity\": 0.8", ", \"size\": [4, 4, 4], \"blendDistance\": 4"))), "mix"), "mix");
        float VignetteAt(float x)
        {
            rr.SetCamera(new Vector3(x, 1.7f, -10), Quaternion.Identity, 60);
            rr.Render(mix);
            return rr.Post.VignetteIntensity;
        }
        rr.SetCamera(new Vector3(0, 1.7f, -10), Quaternion.Identity, 60);
        rr.Render(mix);
        Expect.That(MathF.Abs(rr.Post.PostExposure - 2) < 1e-4f, $"exposure 1 then 3 at half weight: {rr.Post.PostExposure}");
        Expect.That(MathF.Abs(rr.Post.BloomIntensity - 0.5f) < 1e-4f, $"bloom kept from the lower volume: {rr.Post.BloomIntensity}");
        Expect.That(MathF.Abs(VignetteAt(20) - 0.8f) < 1e-4f && MathF.Abs(VignetteAt(24) - 0.4f) < 1e-3f && VignetteAt(30) == 0,
            "a local volume: whole inside, half at half its blend distance, none beyond");
        rr.UseSceneCamera();

        // everything on: no allocation a frame
        for (int i = 0; i < 3; i++) rr.Render(scene);
        rr.Device.WaitIdle();
        var sw = Stopwatch.StartNew();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) rr.Render(scene);
        rr.Device.WaitIdle();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        double ms = sw.Elapsed.TotalMilliseconds / 20;
        Expect.Equal(0L, bytes, "bytes allocated over 20 frames with every effect");
        Note.Add($"{string.Join(", ", notes)}; grey at saturation -100; volumes blend; {ms:F1} ms a frame with everything at {W}x{H}, 0 B");
    }

    static string VolumeObject(string name, float priority, float weight, bool global, string transform, string effects, string volumeFields = "")
    {
        int n = 0x7000 + name[0] * 16;
        var sb = new StringBuilder($"{{\"$id\": \"{Id(n++)}\", \"name\": \"{name}\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\"{transform}}}");
        sb.Append($", {{\"$id\": \"{Id(n++)}\", \"$type\": \"Volume\", \"isGlobal\": {(global ? "true" : "false")}, \"priority\": {F(priority)}, \"weight\": {F(weight)}{volumeFields}}}");
        foreach (var c in effects.Split('|')) sb.Append($", {{\"$id\": \"{Id(n++)}\", {c}}}");
        return sb.Append("]}").ToString();
    }
}
