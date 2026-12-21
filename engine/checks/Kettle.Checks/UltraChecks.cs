using System.Text;
using Kettle.Platform;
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

    /// <summary>U1a: the direct Vulkan back end behind the same GPU classes, headless. A texture's pixels go up and come
    /// back unchanged, a pass clears a target, the asynchronous read-back takes frames, and a frame allocates nothing.
    /// Linux only (lavapipe on CI); elsewhere it needs a Vulkan 1.3 driver.</summary>
    [Check("gpu-vulkan-frames", Order = 42)]
    static void VulkanFrames()
    {
        if (!OperatingSystem.IsLinux()) throw new SkipCheck("Vulkan 1.3 headless: Linux for now");
        Kettle.Gpu.Vulkan.VulkanGpu.Register();
        string was = Environment.GetEnvironmentVariable("KETTLE_GPU_BACKEND"), debug = Environment.GetEnvironmentVariable("KETTLE_GPU_DEBUG");
        Environment.SetEnvironmentVariable("KETTLE_GPU_BACKEND", "vulkan");
        Environment.SetEnvironmentVariable("KETTLE_GPU_DEBUG", "1");   // under the validation layer where it's installed
        GpuDevice dev;
        try { dev = new GpuDevice(headless: true, 64, 32, "vulkan"); }
        finally { Environment.SetEnvironmentVariable("KETTLE_GPU_BACKEND", was); Environment.SetEnvironmentVariable("KETTLE_GPU_DEBUG", debug); }
        int said = Kettle.Gpu.Vulkan.VulkanGpu.ValidationMessages;
        using (dev)
        {
            Expect.Equal("vulkan", dev.BackEnd, "the back end");
            Expect.That(dev.SupportsFormat(GpuFormat.Rgba8), "samples RGBA8");

            // up and back: a gradient, unchanged
            var pixels = new byte[64 * 32 * 4];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i * 7);
            using var image = dev.CreateTexture(64, 32, GpuFormat.Rgba8, pixels, "gradient");
            dev.BeginFrame();
            var back = dev.EndFrameAndRead(image);
            Expect.That(back.AsSpan().SequenceEqual(pixels), "a texture's pixels come back unchanged");

            // a pass clears a target
            using var target = dev.CreateTarget(64, 32, GpuFormat.Rgba8, sampled: true, "target");
            var frame = dev.BeginFrame();
            frame.BeginPass(new ColorTarget { Texture = target, Clear = new System.Numerics.Vector4(1, 0.5f, 0, 1) }, default);
            frame.EndPass();
            var cleared = dev.EndFrameAndRead(target);
            Expect.Equal((255, 128, 0, 255), (cleared[0], cleared[1], cleared[2], cleared[3]), "the clear colour");
            Expect.Equal((255, 128, 0, 255), (cleared[^4], cleared[^3], cleared[^2], cleared[^1]), "the last pixel too");

            // buffers stream without complaint; the read-back takes frames as they finish
            using var buffer = dev.CreateBuffer(BufferUsage.Vertex, 256, "stream");
            buffer.UploadNow<float>(new float[64]);
            using var readback = new GpuReadback(dev, 64, 32);
            var into = new byte[readback.Bytes];
            var data = new float[64];
            void Frame(int n)
            {
                var f = dev.BeginFrame();
                data[0] = n;
                f.Upload<float>(buffer, data.AsSpan());
                f.BeginPass(new ColorTarget { Texture = target, Clear = new System.Numerics.Vector4(n % 2, 0, 0, 1) }, default);
                f.EndPass();
                dev.EndFrame(target, readback);
                readback.TryTake(into, out _);
            }
            for (int i = 0; i < 10; i++) Frame(i);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) Frame(i);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            while (readback.TryTake(into, out _, wait: true)) { }
            Expect.That(readback.Taken > 50, $"frames read back: {readback.Taken}");
            Expect.Equal(0L, bytes, "bytes allocated in 100 frames");
            dev.WaitIdle();
            Expect.Equal(0, Kettle.Gpu.Vulkan.VulkanGpu.ValidationMessages - said, $"validation: {Kettle.Gpu.Vulkan.VulkanGpu.LastValidationMessage}");
            Note.Add($"{dev.Adapter}: up/back, clears, {readback.Taken} frames read back, 0 B a frame; "
                + (Kettle.Gpu.Vulkan.VulkanGpu.Validating ? "validation layer clean" : "no validation layer here"));
        }
    }
}
