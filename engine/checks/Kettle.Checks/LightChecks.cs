using System.Diagnostics;
using System.Globalization;
using System.Text;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: clustered point and spot lights. The clustered picture must match shading every light at every pixel.</summary>
static class LightChecks
{
    static string Id(int n) => (0x4c69676874000000L + n).ToString("x16");

    /// <summary>A night square: dark ground, a ring of pillars and spheres with a spot lamp over each, and a grid of
    /// coloured point lights.</summary>
    internal static string NightScene(int side, out int lights)
    {
        static string F(float f) => f.ToString(CultureInfo.InvariantCulture);
        int n = 1;
        var sb = new StringBuilder("{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Night\", \"objects\": [\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Camera\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": [0, 9, -24], \"localRotation\": [24, 0, 0]}}, ");
        sb.Append($"{{\"$type\": \"Camera\", \"$id\": \"{Id(n++)}\", \"fov\": 55, \"background\": \"#0B0E18\"}}]}},\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Ground\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localScale\": [80, 1, 80]}}, ");
        sb.Append($"{{\"$type\": \"Shape\", \"$id\": \"{Id(n++)}\", \"mesh\": \"plane\", \"color\": \"#B8B4AA\", \"roughness\": 0.7}}]}}");
        for (int i = 0; i < 12; i++)
        {
            float a = i * MathF.Tau / 12;
            string mesh = i % 2 == 0 ? "cylinder" : "sphere";
            float y = mesh == "cylinder" ? 1 : 0.5f;
            sb.Append($",\n{{\"$id\": \"{Id(n++)}\", \"name\": \"Thing{i}\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": [{F(MathF.Sin(a) * 8)}, {F(y)}, {F(MathF.Cos(a) * 8)}]}}, ");
            sb.Append($"{{\"$type\": \"Shape\", \"$id\": \"{Id(n++)}\", \"mesh\": \"{mesh}\", \"color\": \"#E8E4DC\", \"metallic\": {(i % 3 == 0 ? 1 : 0)}, \"roughness\": 0.35}}]}}");
            // a warm spot hung above it, pointing down
            sb.Append($",\n{{\"$id\": \"{Id(n++)}\", \"name\": \"Spot{i}\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": [{F(MathF.Sin(a) * 8)}, 5, {F(MathF.Cos(a) * 8)}], \"localRotation\": [90, 0, 0]}}, ");
            sb.Append($"{{\"$type\": \"Light\", \"$id\": \"{Id(n++)}\", \"kind\": \"spot\", \"color\": \"#FFE2B0\", \"intensity\": 14, \"range\": 8, \"spotAngle\": 50, \"innerSpotAngle\": 30}}]}}");
        }
        lights = 12;
        float spacing = 2.6f, x0 = -(side - 1) * spacing / 2;
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                // hues round the wheel
                float h = (x * 7 + z * 13) % 36 / 36f;
                float r = Math.Clamp(MathF.Abs(h * 6 - 3) - 1, 0, 1), g = Math.Clamp(2 - MathF.Abs(h * 6 - 2), 0, 1), b = Math.Clamp(2 - MathF.Abs(h * 6 - 4), 0, 1);
                string color = $"#{(int)(r * 255):X2}{(int)(g * 255):X2}{(int)(b * 255):X2}";
                sb.Append($",\n{{\"$id\": \"{Id(n++)}\", \"name\": \"Lamp{lights}\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": [{F(x0 + x * spacing)}, 0.7, {F(x0 + z * spacing)}]}}, ");
                sb.Append($"{{\"$type\": \"Light\", \"$id\": \"{Id(n++)}\", \"kind\": \"point\", \"color\": \"{color}\", \"intensity\": 0.9, \"range\": 4.5}}]}}");
                lights++;
            }
        sb.Append("\n]}");
        return sb.ToString();
    }

    [Check("render-lights", Order = 38)]
    static void Clustered()
    {
        using var rr = RenderChecks.NewRenderer(960, 540);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(NightScene(14, out int lights), "night"), "night");

        var clustered = rr.RenderAndRead(scene);
        Expect.Equal(lights, rr.PointLights, "point lights gathered");
        int entries = rr.ClusterEntries, fullest = rr.ClusterMaxLights;
        Expect.That(entries > 0 && entries < SceneRenderer.MaxClusterEntries, $"cluster entries: {entries}");
        Expect.That(fullest < lights / 4, $"the fullest cluster has {fullest} of {lights} lights (clustering culls)");
        GpuDevice.WritePng(Paths.Of("docs/status/m4-lights.png"), clustered, 960, 540);

        rr.ClusteredLights = false;
        var all = rr.RenderAndRead(scene);
        rr.ClusteredLights = true;
        int off = 0, worst = 0;
        for (int i = 0; i < all.Length; i += 4)
        {
            int d = Math.Max(Math.Abs(all[i] - clustered[i]), Math.Max(Math.Abs(all[i + 1] - clustered[i + 1]), Math.Abs(all[i + 2] - clustered[i + 2])));
            worst = Math.Max(worst, d);
            if (d > 2) off++;
        }
        Expect.Equal(0, off, $"pixels differing from every-light shading by more than 2 (worst {worst})");
        // lit: plenty of bright colour on a dark night
        int bright = 0;
        for (int i = 0; i < clustered.Length; i += 4) if (Math.Max(clustered[i], Math.Max(clustered[i + 1], clustered[i + 2])) > 120) bright++;
        Expect.That(bright > clustered.Length / 4 / 10, $"lit pixels: {bright}");

        double Time(bool clusters)
        {
            rr.ClusteredLights = clusters;
            for (int i = 0; i < 3; i++) rr.Render(scene);
            rr.Device.WaitIdle();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < 10; i++) rr.Render(scene);
            rr.Device.WaitIdle();
            return sw.Elapsed.TotalMilliseconds / 10;
        }
        double every = Time(false), cl = Time(true);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) rr.Render(scene);
        rr.Device.WaitIdle();
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "bytes allocated over 20 frames with clustering");
        var (inside, edge, outside) = Cone();
        Note.Add($"spot cone: {inside} inside, {edge} at the edge, {outside} outside");
        Note.Add($"{lights} lights (12 spots), {entries} cluster entries, at most {fullest} in a cluster; {cl:F1} ms a frame clustered vs {every:F1} ms every light (lavapipe, 960x540); matches to within {worst}");
    }

    /// <summary>One spot straight down onto a grey floor, seen from above: full inside the inner angle, falling off to
    /// nothing at the outer angle, dark beyond.</summary>
    static (int inside, int edge, int outside) Cone()
    {
        const int W = 256, H = 256;
        string json = "{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Cone\", \"objects\": [\n" +
            $"{{\"$id\": \"{Id(900)}\", \"name\": \"Camera\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(901)}\", \"localPosition\": [0, 10, 0], \"localRotation\": [90, 0, 0]}}, " +
            $"{{\"$type\": \"Camera\", \"$id\": \"{Id(902)}\", \"fov\": 60, \"background\": \"#000000\"}}]}},\n" +
            $"{{\"$id\": \"{Id(903)}\", \"name\": \"Floor\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(904)}\", \"localScale\": [40, 1, 40]}}, " +
            $"{{\"$type\": \"Shape\", \"$id\": \"{Id(905)}\", \"mesh\": \"plane\", \"color\": \"#B0B0B0\", \"roughness\": 1}}]}},\n" +
            // 4 m up, a 60° cone (inner 40°): full out to 4·tan 20° = 1.46 m, nothing past 4·tan 30° = 2.31 m
            $"{{\"$id\": \"{Id(906)}\", \"name\": \"Spot\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(907)}\", \"localPosition\": [0, 4, 0], \"localRotation\": [90, 0, 0]}}, " +
            $"{{\"$type\": \"Light\", \"$id\": \"{Id(908)}\", \"kind\": \"spot\", \"intensity\": 20, \"range\": 12, \"spotAngle\": 60, \"innerSpotAngle\": 40}}]}}\n]}}";
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(json, "cone"), "cone");
        var px = rr.RenderAndRead(scene);
        Expect.Equal(1, rr.PointLights, "the spot is gathered with the point lights");
        GpuDevice.WritePng(Path.Combine(Paths.Scratch("render-lights-cone"), "cone.png"), px, W, H);
        // the floor 10 m below a 60° view spans ±5.77 m over the picture: metres to pixels
        float perMetre = W / 2 / (10 * MathF.Tan(MathF.PI / 6));
        int At(float metres) { int x = W / 2 + (int)(metres * perMetre), i = (H / 2 * W + x) * 4; return Math.Max(px[i], Math.Max(px[i + 1], px[i + 2])); }
        int inside = At(0.5f), edge = At(1.9f), outside = At(2.8f);
        Expect.That(inside > 100, $"lit inside the inner angle: {inside}");
        Expect.That(edge > 3 && edge < inside * 0.8f, $"fading between the angles: {edge} (inside {inside})");
        Expect.That(outside <= 2, $"dark outside the outer angle: {outside}");
        return (inside, edge, outside);
    }
}
