using System.Collections.Generic;
using System.Runtime.Loader;
using Kettle;
using Kettle.Render;

// Bards' GlassBackdropFeature, rewritten for Kettle. The original is a URP renderer feature: it blurs the frame for
// glass and, each frame it does, sets the look's shader globals (GlassBackdrop.ApplyGlobals). Kettle's renderer makes
// the blurred backdrop itself whenever glass is on screen, so only the globals are left to set: once a frame, before
// the frame is drawn, while something holds a claim on the backdrop (and "not ready" while nothing does, as the
// original says when it skips the blur).
public static class GlassBackdropFeature
{
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Install()
    {
        RenderPipelineManager.beginContextRendering -= Apply;
        RenderPipelineManager.beginContextRendering += Apply;
        // a hot reload unloads this code: the renderer's event mustn't keep it
        if (AssemblyLoadContext.GetLoadContext(typeof(GlassBackdropFeature).Assembly) is { IsCollectible: true } context)
            context.Unloading += _ => RenderPipelineManager.beginContextRendering -= Apply;
    }

    static void Apply(ScriptableRenderContext context, List<Camera> cameras)
    {
        if (!GlassBackdrop.Wanted) { Shader.SetGlobalFloat(GlassBackdrop.ReadyId, 0f); return; }
        GlassBackdrop.ApplyGlobals();
        Shader.SetGlobalFloat(GlassBackdrop.ReadyId, 1f);
    }
}
