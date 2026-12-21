using System.Runtime.CompilerServices;

namespace Kettle.Render;

/// <summary>How much the renderer does: a target's profile picks one (build.json "quality"), and a player can be
/// started with <c>--quality</c>. Tiers change settings and add or drop passes; the shaders are the same.</summary>
public enum RenderQuality { Low, Medium, High, Ultra }

public sealed partial class SceneRenderer
{
    RenderQuality quality = RenderQuality.High;

    /// <summary>The tier. Setting it sets the shadow, bloom and blur settings below (change them after to tune);
    /// the frame's passes change on the next frame.</summary>
    public RenderQuality Quality
    {
        get => quality;
        set { quality = value; ApplyQuality(value); }
    }

    void ApplyQuality(RenderQuality q)
    {
        switch (q)
        {
            case RenderQuality.Low:
                // phones and the web: one shadow cascade, one tap, no bloom, blur or TAA, drawn at 2/3 size
                ShadowCascades = 1; ShadowResolution = 1024; ShadowDistance = 35; ShadowFilter = 0;
                BloomLevels = 0; AllowDepthOfField = false; TemporalAntialiasing = false;
                RenderScale = 0.67f;   // FSR's quality preset
                break;
            case RenderQuality.Medium:
                // handhelds, Quest and newer phones
                ShadowCascades = 2; ShadowResolution = 1024; ShadowDistance = 50; ShadowFilter = 1;
                BloomLevels = 4; AllowDepthOfField = true; TemporalAntialiasing = true;
                RenderScale = 0.77f;   // FSR's ultra quality preset
                break;
            case RenderQuality.High:
                ShadowCascades = 4; ShadowResolution = 1024; ShadowDistance = 60; ShadowFilter = 1;
                BloomLevels = 6; AllowDepthOfField = true; TemporalAntialiasing = true;
                RenderScale = 1;
                break;
            default:
                ShadowCascades = 4; ShadowResolution = 2048; ShadowDistance = 100; ShadowFilter = 2;
                BloomLevels = 7; AllowDepthOfField = true; TemporalAntialiasing = true;
                RenderScale = 1;
                if (!toldUltra)
                {
                    toldUltra = true;
                    Log.Info(GpuDirect.IsSupported ? TellUltra() : "ultra: its settings without ray-traced passes (this player is built without the direct GPU back ends)");
                }
                break;
        }
    }

    bool toldUltra;

    [MethodImpl(MethodImplOptions.NoInlining)]
    string TellUltra()
    {
        var caps = Kettle.Gpu.Vulkan.GpuCapabilities.Of(Device);
        return caps is { RayQuery: true, BackEndHas: true } ? $"ultra: ray-traced passes on ({caps})"
            : $"ultra: its settings without ray-traced passes: {(caps.RayQuery ? "the GPU has ray queries but this back end can't reach them" : "no ray queries")} ({caps})";
    }

    /// <summary>The ultra tier's ray-traced passes can run: a player built with the direct back ends, the GPU has ray
    /// queries and the device's back end reaches them (never on SDL3 GPU; milestone 15's direct back ends).</summary>
    public bool RayTracing => quality == RenderQuality.Ultra && GpuDirect.IsSupported && DirectRayTracing();

    [MethodImpl(MethodImplOptions.NoInlining)]
    bool DirectRayTracing() => Kettle.Gpu.Vulkan.GpuCapabilities.Of(Device) is { RayQuery: true, BackEndHas: true };

    /// <summary>"low", "medium", "high" or "ultra" (any case).</summary>
    public static bool TryParseQuality(string s, out RenderQuality q) => Enum.TryParse(s, ignoreCase: true, out q) && Enum.IsDefined(q);
}

/// <summary>Whether the direct GPU back ends (Kettle.Gpu.Vulkan, milestone 15) are in this build. On by default (the
/// editor, checks); the player is published without them unless it's built for them (KettleGpuDirect: a target at
/// ultra quality, or KETTLE_GPU_DIRECT=1), and the trimmer then drops every call into them.</summary>
static class GpuDirect
{
    [System.Diagnostics.CodeAnalysis.FeatureSwitchDefinition("Kettle.Gpu.Direct")]
    internal static bool IsSupported => !AppContext.TryGetSwitch("Kettle.Gpu.Direct", out bool on) || on;
}
