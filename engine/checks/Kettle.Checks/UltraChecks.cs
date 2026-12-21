using System.Text;
using Kettle.Pipeline;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 15, U0: what the GPU can do beyond SDL3 GPU, and the ultra tier's choice. On lavapipe (Mesa 25)
/// the device has ray queries and mesh shaders; the SDL3 GPU back end can't reach them, so ultra is its settings without
/// ray-traced passes, said once.</summary>
static class UltraChecks
{
    [Check("render-ultra-caps", Order = 41)]
    static void Capabilities()
    {
        using var rr = RenderChecks.NewRenderer(64, 36);
        var caps = Kettle.Gpu.Vulkan.GpuCapabilities.Of(rr.Device);
        Expect.That(ReferenceEquals(caps, Kettle.Gpu.Vulkan.GpuCapabilities.Of(rr.Device)), "asked once, then kept");
        Expect.Equal("sdl", caps.BackEnd, "the back end");
        Expect.That(!caps.BackEndHas, "SDL3 GPU can't reach ray queries");
        bool lavapipe = rr.Device.Driver == "vulkan" && rr.Device.Adapter.Contains("llvmpipe", StringComparison.OrdinalIgnoreCase);
        if (lavapipe) Expect.That(caps.RayQuery && caps.MeshShaders && caps.Bindless, $"lavapipe has the ultra features: {caps}");

        int told = 0;
        void Count(string level, string line) { if (line.StartsWith("ultra:", StringComparison.Ordinal)) told++; }
        Log.Written += Count;
        try
        {
            rr.Quality = RenderQuality.Ultra;
            rr.Quality = RenderQuality.High;
            rr.Quality = RenderQuality.Ultra;
        }
        finally { Log.Written -= Count; }
        Expect.Equal(1, told, "the ultra tier says once what it can do");
        Expect.That(!rr.RayTracing, "no ray-traced passes on SDL3 GPU");
        Expect.Equal(2048, rr.ShadowResolution, "the ultra settings still apply");
        Note.Add($"{rr.Device.Driver}: {caps}");
    }

    /// <summary>The direct GPU back ends stay out of the default player: the trimmer drops Kettle.Gpu.Vulkan unless the
    /// player is built for them (KettleGpuDirect: an ultra target, or KETTLE_GPU_DIRECT=1). Found by the probe's call
    /// names, which only its code holds.</summary>
    [Check("gpu-direct-trimmed", Slow = true, Order = 12)]
    static void DirectTrimmed()
    {
        if (Targets.HostOs != "linux") throw new SkipCheck("built on Linux");
        var meadow = Project.Load(Paths.Of("games/Meadow"));
        static bool Holds(string file, string text)
        {
            var bytes = File.ReadAllBytes(file);
            return bytes.AsSpan().IndexOf(Encoding.ASCII.GetBytes(text)) >= 0
                || bytes.AsSpan().IndexOf(Encoding.Unicode.GetBytes(text)) >= 0;
        }
        const string Marker = "vkCreateInstance";   // a call name only the probe holds (a literal, UTF-16 in the binary)
        var plain = Builder.Build(meadow, "linux", Paths.Scratch("gpu-direct-off"));
        long plainKb = new FileInfo(plain.Player).Length / 1024;
        Expect.That(!Holds(plain.Player, Marker), "the default player has no direct GPU back end");
        string was = Environment.GetEnvironmentVariable("KETTLE_GPU_DIRECT");
        Environment.SetEnvironmentVariable("KETTLE_GPU_DIRECT", "1");
        Builder.Result direct;
        try { direct = Builder.Build(meadow, "linux", Paths.Scratch("gpu-direct-on")); }
        finally { Environment.SetEnvironmentVariable("KETTLE_GPU_DIRECT", was); }
        long directKb = new FileInfo(direct.Player).Length / 1024;
        Expect.That(Holds(direct.Player, Marker), "a player built for the direct back ends has them");
        Note.Add($"default player {plainKb} KB without them; {directKb} KB with them");
    }
}
