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

    internal static void BeginContext(List<Camera> cameras) { try { beginContextRendering?.Invoke(default, cameras); } catch (Exception e) { Failed("beginContextRendering", e); } }
    internal static void EndContext(List<Camera> cameras) { try { endContextRendering?.Invoke(default, cameras); } catch (Exception e) { Failed("endContextRendering", e); } }
    internal static void BeginCamera(Camera camera) { try { beginCameraRendering?.Invoke(default, camera); } catch (Exception e) { Failed("beginCameraRendering", e); } }
    internal static void EndCamera(Camera camera) { try { endCameraRendering?.Invoke(default, camera); } catch (Exception e) { Failed("endCameraRendering", e); } }

    static void Failed(string what, Exception e) => Log.Error($"RenderPipelineManager.{what}: {e}");
}
