using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Bards' radial wheels: a LineRenderer on "Bards/Glass Line" is a wedge of frosted glass, an arc with round ends
/// (its property block's or material's <c>_GlassArc</c>: centre angle, half aperture, radius, half thickness, in the
/// segment's own space) showing the blurred picture behind it with Bards' frost (<c>_BardsGlassLook</c>,
/// <c>_BardsGlassRim</c>, <c>_BardsGlassShape</c>, <c>_BardsGlassLine</c>, <c>_BardsGlassUnder</c>; UiStyle.frost's
/// defaults while the game hasn't set them), tinted by the line's colour. Drawn over the finished picture before the
/// game UI, in front of everything, as Bards' shader draws them (Transparent+100, ZTest Always). The renderer keeps
/// its blurred backdrop while any are drawn.
/// </summary>
public sealed partial class SceneRenderer
{
    internal const string GlassLineShader = "Bards/Glass Line", OverlayLineShader = "Bards/Overlay Line";

    [StructLayout(LayoutKind.Sequential)] struct GlassVertexUniforms { public Matrix4x4 ArcToClip; public Vector4 Extent; }
    [StructLayout(LayoutKind.Sequential)] struct GlassPixelUniforms { public Vector4 Arc, Tint, Look, Rim, Shape, Line, Under, Params; }

    struct GlassLine { public Matrix4x4 ArcToWorld, ViewProjection; public Vector4 Arc, Tint; public int Order; }

    GlassLine[] glassLines = new GlassLine[16];
    int glassLineCount;
    bool glassWanted;               // drawn last frame: keep the backdrop
    GpuPipeline glassSrgb, glassUnorm;
    GpuFormat overlayFormat = GpuFormat.Rgba8Srgb;

    /// <summary>Glass wedges drawn last frame.</summary>
    public int GlassLinesDrawn { get; private set; }

    static readonly int GlassArcId = Shader.PropertyToID("_GlassArc"), GlassLookId = Shader.PropertyToID("_BardsGlassLook"),
        GlassRimId = Shader.PropertyToID("_BardsGlassRim"), GlassShapeId = Shader.PropertyToID("_BardsGlassShape"),
        GlassLineId = Shader.PropertyToID("_BardsGlassLine"), GlassUnderId = Shader.PropertyToID("_BardsGlassUnder");

    internal static bool IsGlassLine(Material m) => m?.shader?.name == GlassLineShader;

    /// <summary>A wedge of glass in the space <paramref name="arcToWorld"/> maps from (the segment's object).</summary>
    internal void DrawGlassLine(in Matrix4x4 arcToWorld, Vector4 arc, Color tint, int order)
    {
        if (glassLineCount == glassLines.Length) Array.Resize(ref glassLines, glassLineCount * 2);
        glassLines[glassLineCount++] = new GlassLine { ArcToWorld = arcToWorld, Arc = arc, Tint = new Vector4(Linear(tint), tint.a), Order = order };
    }

    GpuPipeline GlassPipeline(GpuFormat format)
    {
        bool srgb = format != GpuFormat.Rgba8;
        ref var p = ref srgb ? ref glassSrgb : ref glassUnorm;
        if (p != null) return p;
        using var vs = Device.CreateShader(Shaders("glassline", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1);
        using var ps = Device.CreateShader(Shaders("glassline", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1);
        p = Device.CreatePipeline(new PipelineDesc { Name = "glass line", Vertex = vs, Fragment = ps, Color = srgb ? GpuFormat.Rgba8Srgb : GpuFormat.Rgba8, Blend = Platform.BlendMode.Alpha });
        return p;
    }

    /// <summary>In the overlay pass, before the game UI: last gathered wedges, in their sorting order.</summary>
    void DrawGlassLines(GpuPass pass)
    {
        GlassLinesDrawn = glassLineCount;
        glassWanted = glassLineCount > 0;
        if (glassLineCount == 0) return;
        // a few wedges: an insertion sort by order keeps it allocation-free
        for (int i = 1; i < glassLineCount; i++)
        {
            var x = glassLines[i]; int j = i - 1;
            while (j >= 0 && glassLines[j].Order > x.Order) { glassLines[j + 1] = glassLines[j]; j--; }
            glassLines[j + 1] = x;
        }
        var look = Shader.GetGlobalVector(GlassLookId);
        bool set = look != Vector4.Zero;   // UiStyle.frost's defaults until the game sets its own
        var px = new GlassPixelUniforms
        {
            Look = set ? look : new Vector4(1.1f, 1.15f, 0.012f, 0.72f),
            Rim = set ? Shader.GetGlobalVector(GlassRimId) : new Vector4(0, 0, MathF.Cos(125 * MathF.PI / 180), MathF.Sin(125 * MathF.PI / 180)),
            Shape = set ? Shader.GetGlobalVector(GlassShapeId) : new Vector4(0, 3, 0.012f, 18),
            Line = set ? Shader.GetGlobalVector(GlassLineId) : new Vector4(0.35f, 0, 0, 0),
            Under = Shader.GetGlobalVector(GlassUnderId),
            Params = new Vector4(backdrop.Valid ? 1 : 0, overlayFormat == GpuFormat.Rgba8 ? 1 : 0, 1f / Math.Max(1, Width), 1f / Math.Max(1, Height)),
        };
        pass.Bind(GlassPipeline(overlayFormat));
        pass.BindFragmentTexture(0, backdrop.Valid ? graph.Get(backdrop) : whiteTexture, linear);
        for (int i = 0; i < glassLineCount; i++)
        {
            ref readonly var g = ref glassLines[i];
            float extent = MathF.Abs(g.Arc.Z) + MathF.Abs(g.Arc.W) * 1.5f + 1e-3f;
            pass.VertexUniforms(0, new GlassVertexUniforms { ArcToClip = g.ArcToWorld * g.ViewProjection, Extent = new Vector4(extent, 0, 0, 0) });
            px.Arc = g.Arc;
            px.Tint = g.Tint;
            pass.FragmentUniforms(0, px);
            pass.Draw(6);
        }
        glassLineCount = 0;
    }

    void DisposeGlassLines() { glassSrgb?.Dispose(); glassUnorm?.Dispose(); }
}
