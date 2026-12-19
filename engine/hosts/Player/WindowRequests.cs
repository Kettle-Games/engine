using Kettle;
using Kettle.Platform;
using Kettle.Render;


/// <summary>Applies what the game asked of its window (Cursor, Screen, QualitySettings, the clipboard) once a frame,
/// only when it changed, and tells the game about focus and the display. No allocation after the first frame.</summary>
sealed class WindowRequests
{
    readonly GpuDevice device;
    readonly SceneRenderer renderer;
    CursorLockMode lockState;
    bool visible = true, focused = true;
    FullScreenMode mode;
    int sizeRequests, vSync = 1, quality, antiAliasing;
    float renderScale;

    public WindowRequests(GpuDevice device, SceneRenderer renderer, bool fullscreen)
    {
        this.device = device;
        this.renderer = renderer;
        SystemInfo.graphicsDeviceName = device.Driver ?? "none";
        var modes = device.DisplayModes(out var desktop);
        var offered = new Resolution[modes.Length];
        // smallest first, as Unity lists them
        for (int i = 0; i < modes.Length; i++) offered[modes.Length - 1 - i] = new Resolution(modes[i].Width, modes[i].Height, modes[i].Hz);
        Screen.resolutions = offered;
        Screen.currentResolution = new Resolution(desktop.Width, desktop.Height, desktop.Hz);
        Screen.fullScreenMode = mode = fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
        sizeRequests = Screen.sizeRequests;
        QualitySettings.SetQualityLevel(quality = (int)renderer.Quality);
        TakeTier();
        GUIUtility.ReadClipboard = () => GpuDevice.ClipboardText;
        GUIUtility.WriteClipboard = text => GpuDevice.ClipboardText = text;
        Apply();
    }

    public void Apply()
    {
        bool nowFocused = device.Focused;
        if (nowFocused != focused) { focused = nowFocused; Application.SetFocus(focused); }

        // the cursor: held only while the window has focus, so alt-tab frees it
        var wantLock = focused ? Cursor.lockState : CursorLockMode.None;
        bool wantVisible = !focused || Cursor.visible;
        if (wantLock != lockState) { lockState = wantLock; device.CaptureMouse(lockState == CursorLockMode.Locked); }
        if (wantVisible != visible) { visible = wantVisible; device.ShowCursor(visible); }

        if (Screen.fullScreenMode != mode)
        {
            mode = Screen.fullScreenMode;
            device.SetWindowMode(mode switch
            {
                FullScreenMode.ExclusiveFullScreen => GpuDevice.WindowMode.ExclusiveFullscreen,
                FullScreenMode.FullScreenWindow => GpuDevice.WindowMode.BorderlessFullscreen,
                FullScreenMode.MaximizedWindow => GpuDevice.WindowMode.Maximized,
                _ => GpuDevice.WindowMode.Windowed,
            });
        }
        if (Screen.sizeRequests != sizeRequests)
        {
            sizeRequests = Screen.sizeRequests;
            device.SetWindowSize(Screen.requestedSize.x, Screen.requestedSize.y);
        }
        if (QualitySettings.vSyncCount != vSync) { vSync = QualitySettings.vSyncCount; device.SetVSync(vSync > 0); }
        int level = QualitySettings.GetQualityLevel();
        if (level != quality) { quality = level; renderer.Quality = (RenderQuality)Math.Clamp(level, 0, (int)RenderQuality.Ultra); TakeTier(); }
        if (QualitySettings.renderScale != renderScale) renderer.RenderScale = renderScale = QualitySettings.renderScale;
        if (QualitySettings.antiAliasing != antiAliasing)
        {
            antiAliasing = QualitySettings.antiAliasing;
            renderer.TemporalAntialiasing = antiAliasing > 1;
        }
    }

    /// <summary>A tier sets its own render scale and anti-aliasing, unless the game chose them: the game sees them, and may change them after.</summary>
    void TakeTier()
    {
        QualitySettings.LevelDefaults(renderer.RenderScale, renderer.TemporalAntialiasing ? 2 : 0);
        renderScale = -1;   // Apply hands the values on, the game's or the tier's
        antiAliasing = -1;
    }
}
