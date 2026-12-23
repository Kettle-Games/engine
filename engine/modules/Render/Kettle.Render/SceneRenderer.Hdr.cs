using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>What the renderer sends to the screen: <see cref="Auto"/> (HDR10, else scRGB, when the window is on a
/// screen the system has in HDR; SDR otherwise), or one of them by choice.</summary>
public enum HdrMode { Auto, Off, Hdr10, ScRgb }

// HDR output. On an HDR screen the composite keeps the picture linear and 16-bit (1 = paper white, highlights up to
// the screen's peak), the UI draws into a layer of its own (its pipelines stay 8-bit sRGB), and a last pass puts the UI
// over the picture and encodes both for the swapchain (HDR10's PQ in BT.2020, or scRGB). The SDR path is untouched:
// same passes, same pixels. Upscaling in HDR stretches the picture in the encode pass (no FSR yet).
public sealed partial class SceneRenderer
{
    HdrMode hdrMode = HdrFromEnvironment();
    DisplayOutput builtOutput = DisplayOutput.Sdr;
    GpuPipeline postHdrPipeline, encodePipeline;
    RenderGraph.Handle picture = RenderGraph.Handle.None, uiLayer = RenderGraph.Handle.None, hdrOutput = RenderGraph.Handle.None, result;
    float paperWhite = 200, peak = 1000;
    bool warnedCapture;

    /// <summary>HDR output: <see cref="HdrMode.Off"/> unless <c>KETTLE_HDR</c> (auto, hdr10, scrgb, off) or a setting asks for it.
    /// A choice the window can't show falls back to SDR with a warning; with no window (headless) a chosen encoding is
    /// still made, for checks and offline pictures, into <see cref="HdrOutput"/>.</summary>
    public HdrMode Hdr { get => hdrMode; set { hdrMode = value; ChooseOutput(); } }

    /// <summary>The encoding the picture is made in now.</summary>
    public DisplayOutput ActiveOutput { get; private set; } = DisplayOutput.Sdr;

    /// <summary>Paper white in nits: how bright SDR white (and the UI) is on an HDR screen. 0: the system's setting
    /// (200 when it doesn't say).</summary>
    public float PaperWhite;
    /// <summary>The screen's brightest, in nits. 0: what the system reports (1000 when it doesn't say).</summary>
    public float PeakBrightness;

    /// <summary>The picture presented in HDR (Rgba16F: PQ values for HDR10, linear scRGB); null in SDR.</summary>
    public GpuTexture HdrOutput { get; private set; }

    /// <summary>The texture presented this frame: <see cref="HdrOutput"/> in HDR, otherwise <see cref="Output"/>.</summary>
    public GpuTexture Presented => ActiveOutput != DisplayOutput.Sdr && HdrOutput != null ? HdrOutput : Output;

    [StructLayout(LayoutKind.Sequential)] struct EncodeData { public Vector4 Params; }

    static HdrMode HdrFromEnvironment() => Environment.GetEnvironmentVariable("KETTLE_HDR")?.Trim().ToLowerInvariant() switch
    {
        "off" or "0" or "sdr" => HdrMode.Off,
        "hdr10" or "pq" => HdrMode.Hdr10,
        "scrgb" => HdrMode.ScRgb,
        "auto" or "on" or "1" => HdrMode.Auto,
        _ => HdrMode.Off,   // the default: the SDR picture Bards has in Unity (HDR is opt-in)
    };

    void CreateHdrPipelines()
    {
        var d = Device;
        using (var vs = d.CreateShader(Shaders("post", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("post", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 4, uniformBuffers: 1))
            postHdrPipeline = Pipeline(new PipelineDesc { Name = "post-hdr", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
        using (var vs = d.CreateShader(Shaders("hdr-encode", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
        using (var ps = d.CreateShader(Shaders("hdr-encode", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 2, uniformBuffers: 1))
            encodePipeline = Pipeline(new PipelineDesc { Name = "hdr-encode", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F });
    }

    /// <summary>Looks at the window's screen again (call when the window moved to another screen or the system's HDR
    /// setting changed); the next frame follows.</summary>
    public void RefreshDisplay() => ChooseOutput();

    void ChooseOutput()
    {
        if (makingTextureRenderer || forTexture) { ActiveOutput = DisplayOutput.Sdr; return; }   // a camera's texture: never the window's
        var want = DisplayOutput.Sdr;
        if (hdrMode == HdrMode.Hdr10) want = DisplayOutput.Hdr10;
        else if (hdrMode == HdrMode.ScRgb) want = DisplayOutput.ScRgb;
        else if (hdrMode == HdrMode.Auto && !Device.Headless && Device.DisplayHdrEnabled)
            want = Device.SupportsOutput(DisplayOutput.Hdr10) ? DisplayOutput.Hdr10 : Device.SupportsOutput(DisplayOutput.ScRgb) ? DisplayOutput.ScRgb : DisplayOutput.Sdr;
        if (!Device.Headless && !Device.SetOutput(want))
        {
            Log.Warn($"HDR: the window can't show {want}; drawing SDR");
            want = DisplayOutput.Sdr;
            Device.SetOutput(want);
        }
        ActiveOutput = want;
        float white = Device.DisplayPaperWhite, headroom = Device.DisplayHeadroom;
        paperWhite = PaperWhite > 0 ? PaperWhite : white > 0 ? white : 200;
        peak = PeakBrightness > 0 ? PeakBrightness : headroom > 1 && white > 0 ? headroom * white : 1000;
        if (want != DisplayOutput.Sdr) Log.Info($"HDR output: {want}, paper white {paperWhite:F0} nits, peak {peak:F0} nits");
    }

    /// <summary>The HDR graph's tail: the composite into a 16-bit picture, the UI into its own layer, and the encode
    /// pass into <see cref="HdrOutput"/>. Returns what the composite writes.</summary>
    RenderGraph.Handle AddHdrPasses()
    {
        if (HdrOutput == null || HdrOutput.Width != Width || HdrOutput.Height != Height)
        {
            var made = Device.CreateTarget(Width, Height, GpuFormat.Rgba16F, sampled: true, name: "hdr-output");
            HdrOutput?.Dispose();
            HdrOutput = made;
        }
        picture = graph.Scaled("picture", GpuFormat.Rgba16F);
        uiLayer = graph.Texture("ui", GpuFormat.Rgba8Srgb);
        hdrOutput = graph.Import("hdr-output", HdrOutput);
        var blurred = AddBackdropPasses(picture);
        overlayFormat = GpuFormat.Rgba8Srgb;
        var overlay = graph.AddPass("overlay").Writes(uiLayer).Execute(DrawOverlay);   // cleared to transparent
        if (blurred.Valid) overlay.Reads(blurred);
        graph.AddPass("hdr-encode").Reads(picture).Reads(uiLayer).Writes(hdrOutput).Execute(DrawEncode);
        return picture;
    }

    void DrawEncode(GpuPass pass)
    {
        pass.Bind(encodePipeline);
        pass.BindFragmentTexture(0, graph.Get(picture), linear);
        pass.BindFragmentTexture(1, graph.Get(uiLayer), pointSampler);
        pass.FragmentUniforms(0, new EncodeData { Params = new Vector4(builtOutput == DisplayOutput.Hdr10 ? 1 : 2, paperWhite, 0, 0) });
        pass.Draw(3);
    }

    /// <summary>The composite's peak over paper white (0 in SDR).</summary>
    float HdrTop => builtOutput == DisplayOutput.Sdr ? 0 : MathF.Max(1, peak / paperWhite);

    /// <summary>Live capture reads the SDR picture; in HDR there is none yet, so capture is skipped (once warned).</summary>
    GpuReadback CaptureIn(GpuReadback readback)
    {
        if (readback == null || builtOutput == DisplayOutput.Sdr) return readback;
        if (!warnedCapture) { warnedCapture = true; Log.Warn("not yet: live capture while drawing HDR (set Hdr = Off to capture)"); }
        return null;
    }

    void DisposeHdr()
    {
        Release(postHdrPipeline); Release(encodePipeline);
        HdrOutput?.Dispose(); HdrOutput = null;
    }
}
