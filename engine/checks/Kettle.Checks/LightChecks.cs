using System.Diagnostics;
using System.Globalization;
using System.Text;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 4: clustered point lights. The clustered picture must match shading every light at every pixel.</summary>
static class LightChecks
{
    static string Id(int n) => (0x4c69676874000000L + n).ToString("x16");

    /// <summary>A night square: dark ground, a few pillars and spheres, a grid of coloured point lights.</summary>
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
        }
        lights = 0;
        float spacing = 2.6f, x0 = -(side - 1) * spacing / 2;
        for (int z = 0; z < side; z++)
            for (int x = 0; x < side; x++)
            {
                // hues round the wheel
                float h = (x * 7 + z * 13) % 36 / 36f;
                float r = Math.Clamp(MathF.Abs(h * 6 - 3) - 1, 0, 1), g = Math.Clamp(2 - MathF.Abs(h * 6 - 2), 0, 1), b = Math.Clamp(2 - MathF.Abs(h * 6 - 4), 0, 1);
                string color = $"#{(int)(r * 255):X2}{(int)(g * 255):X2}{(int)(b * 255):X2}";
                sb.Append($",\n{{\"$id\": \"{Id(n++)}\", \"name\": \"Lamp{lights}\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": [{F(x0 + x * spacing)}, 0.7, {F(x0 + z * spacing)}]}}, ");
                sb.Append($"{{\"$type\": \"Light\", \"$id\": \"{Id(n++)}\", \"kind\": \"point\", \"color\": \"{color}\", \"intensity\": 2.2, \"range\": 4.5}}]}}");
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
        Expect.That(entries > 0 && entries < Renderer.MaxClusterEntries, $"cluster entries: {entries}");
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
        Note.Add($"{lights} lights, {entries} cluster entries, at most {fullest} in a cluster; {cl:F1} ms a frame clustered vs {every:F1} ms every light (lavapipe, 960x540); matches to within {worst}");
    }
}
