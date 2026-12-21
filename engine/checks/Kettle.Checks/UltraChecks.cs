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
        var caps = rr.Device.Capabilities;
        Expect.That(ReferenceEquals(caps, rr.Device.Capabilities), "asked once, then kept");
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
}
