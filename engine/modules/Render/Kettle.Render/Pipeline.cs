namespace Kettle.Render;

/// <summary>What Unity hands its render pipeline callbacks to record commands into. Kettle's renderer draws on its
/// own, so this only says the frame is being drawn; scripts take it and pass it along.</summary>
public readonly struct ScriptableRenderContext
{
    /// <summary>Nothing to send: Kettle draws everything itself.</summary>
    public void Submit() { }
}

/// <summary>
/// Unity's per-frame and per-camera hooks into drawing. Each frame the renderer raises
/// <see cref="beginContextRendering"/> with the cameras it draws, then <see cref="beginCameraRendering"/> for each,
/// before it looks at the scene (so what a handler moves or sets shows this frame); after the frame's passes it
/// raises <see cref="endCameraRendering"/> for each camera and <see cref="endContextRendering"/>. Handlers run on the
/// main thread; one that throws is logged and the frame carries on.
/// </summary>
public static class RenderPipelineManager
{
    public static event Action<ScriptableRenderContext, List<Camera>> beginContextRendering;
    public static event Action<ScriptableRenderContext, List<Camera>> endContextRendering;
    public static event Action<ScriptableRenderContext, Camera> beginCameraRendering;
    public static event Action<ScriptableRenderContext, Camera> endCameraRendering;

    // a game's handlers go with its scripts (ScriptHandlers.Forget, when its runtime or script host is let go)
    static RenderPipelineManager() => ScriptHandlers.Owner(a =>
    {
        beginContextRendering = ScriptHandlers.Without(beginContextRendering, a);
        endContextRendering = ScriptHandlers.Without(endContextRendering, a);
        beginCameraRendering = ScriptHandlers.Without(beginCameraRendering, a);
        endCameraRendering = ScriptHandlers.Without(endCameraRendering, a);
    });

    internal static void BeginContext(List<Camera> cameras) { try { beginContextRendering?.Invoke(default, cameras); } catch (Exception e) { Failed("beginContextRendering", e); } }
    internal static void EndContext(List<Camera> cameras) { try { endContextRendering?.Invoke(default, cameras); } catch (Exception e) { Failed("endContextRendering", e); } }
    internal static void BeginCamera(Camera camera) { try { beginCameraRendering?.Invoke(default, camera); } catch (Exception e) { Failed("beginCameraRendering", e); } }
    internal static void EndCamera(Camera camera) { try { endCameraRendering?.Invoke(default, camera); } catch (Exception e) { Failed("endCameraRendering", e); } }

    static void Failed(string what, Exception e) => Log.Error($"RenderPipelineManager.{what}: {e}");
}

/// <summary>Unity's blend factors (UnityEngine.Rendering.BlendMode), for scripts that set a material's
/// <c>_SrcBlend</c>/<c>_DstBlend</c>. Kettle's lit shader blends by the material's queue instead: see
/// <see cref="RenderQueue"/>.</summary>
public enum BlendMode
{
    Zero = 0, One = 1, DstColor = 2, SrcColor = 3, OneMinusDstColor = 4, SrcAlpha = 5, OneMinusSrcColor = 6,
    DstAlpha = 7, OneMinusDstAlpha = 8, SrcAlphaSaturate = 9, OneMinusSrcAlpha = 10,
}

/// <summary>Unity's material queues. A material past <see cref="GeometryLast"/> is drawn see-through (its colour's
/// alpha blended over what is behind, sorted back to front, casting no shadow), as in Unity.</summary>
public enum RenderQueue { Background = 1000, Geometry = 2000, AlphaTest = 2450, GeometryLast = 2500, Transparent = 3000, Overlay = 4000 }
