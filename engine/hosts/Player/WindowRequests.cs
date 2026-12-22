using Kettle;
using Kettle.Platform;
using Kettle.Render;


/// <summary>Applies what the game asked of its window (Cursor, Screen, QualitySettings, the clipboard) once a frame,
/// only when it changed, and tells the game about focus and the display. No allocation after the first frame. On a
/// phone, tablet or headset the window is the screen: modes, sizes, vsync and the mouse are the system's, so only what
/// the game sees changes (asking SDL there can make Android recreate or finish the activity).</summary>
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
        bool mobile = PlatformInfo.IsMobile;
        if (wantLock != lockState) { lockState = wantLock; if (!mobile) device.CaptureMouse(lockState == CursorLockMode.Locked); }
        if (wantVisible != visible) { visible = wantVisible; if (!mobile) device.ShowCursor(visible); }

        // F11 or Alt+Enter: borderless fullscreen on the window's display, or back to a window
        if (Keyboard.FullscreenPressed() && !mobile)
            Screen.fullScreenMode = Screen.fullScreenMode is FullScreenMode.Windowed or FullScreenMode.MaximizedWindow
                ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed;
        if (Screen.fullScreenMode != mode)
        {
            mode = Screen.fullScreenMode;
            if (!mobile) Remember(mode);
            if (!mobile) device.SetWindowMode(mode switch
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
            if (!mobile) device.SetWindowSize(Screen.requestedSize.x, Screen.requestedSize.y);
        }
        if (QualitySettings.vSyncCount != vSync) { vSync = QualitySettings.vSyncCount; if (!mobile) device.SetVSync(vSync > 0); }
        int level = QualitySettings.GetQualityLevel();
        if (level != quality) { quality = level; renderer.Quality = (RenderQuality)Math.Clamp(level, 0, (int)RenderQuality.Ultra); TakeTier(); }
        if (QualitySettings.renderScale != renderScale) renderer.RenderScale = renderScale = QualitySettings.renderScale;
        if (QualitySettings.antiAliasing != antiAliasing)
        {
            antiAliasing = QualitySettings.antiAliasing;
            renderer.TemporalAntialiasing = antiAliasing > 1;
        }
    }

    /// <summary>The window's mode is kept for the next run under Unity's own prefs key (its values are FullScreenMode's).</summary>
    public const string ModePref = "Screenmanager Fullscreen mode";

    /// <summary>Whether the last run ended fullscreen (null: never changed).</summary>
    public static bool? Remembered() => PlayerPrefs.HasKey(ModePref)
        ? PlayerPrefs.GetInt(ModePref) is (int)FullScreenMode.ExclusiveFullScreen or (int)FullScreenMode.FullScreenWindow : null;

    static void Remember(FullScreenMode mode)
    {
        PlayerPrefs.SetInt(ModePref, (int)mode);
        PlayerPrefs.Save();
    }

    /// <summary>A tier sets its own render scale and anti-aliasing, unless the game chose them: the game sees them, and may change them after.</summary>
    void TakeTier()
    {
        QualitySettings.LevelDefaults(renderer.RenderScale, renderer.TemporalAntialiasing ? 2 : 0);
        renderScale = -1;   // Apply hands the values on, the game's or the tier's
        antiAliasing = -1;
    }
}
