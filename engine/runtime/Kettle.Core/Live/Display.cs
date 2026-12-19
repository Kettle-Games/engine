namespace Kettle;

// The window, the cursor, the clipboard and quality as a game sees them (Unity's names, written from its documentation).
// These only hold what the game asks for: the host reads them each frame and does it (a headless run ignores them).

/// <summary>How the window fills the display. Unity's order: exclusive fullscreen, borderless fullscreen, maximised, windowed.</summary>
public enum FullScreenMode { ExclusiveFullScreen, FullScreenWindow, MaximizedWindow, Windowed }

/// <summary>A size the display offers.</summary>
public record struct Resolution(int width, int height, int refreshRate = 60)
{
    public override readonly string ToString() => $"{width} x {height} @ {refreshRate}Hz";
}

/// <summary>The window's size in pixels and mode (Unity's Screen). The host sets the size each frame, applies a mode or
/// size the game asks for, and fills <see cref="resolutions"/> with the display's.</summary>
public static class Screen
{
    public static int width { get; set; } = 1280;
    public static int height { get; set; } = 720;
    public static float dpi { get; set; } = 96;

    /// <summary>The window's mode; setting it asks the host to change it.</summary>
    public static FullScreenMode fullScreenMode { get; set; } = FullScreenMode.Windowed;
    /// <summary>Whether the window fills the display (any fullscreen mode).</summary>
    public static bool fullScreen
    {
        get => fullScreenMode is FullScreenMode.ExclusiveFullScreen or FullScreenMode.FullScreenWindow;
        set { if (value != fullScreen) fullScreenMode = value ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed; }
    }

    /// <summary>The sizes the display offers, smallest first; the host sets them (one entry, the window's, until it does).</summary>
    public static Resolution[] resolutions
    {
        get => offered is { Length: > 0 } ? offered : [new Resolution(width, height)];
        set => offered = value;
    }
    static Resolution[] offered;
    /// <summary>The display's own size and rate.</summary>
    public static Resolution currentResolution { get; set; } = new(1920, 1080);

    /// <summary>The size the game last asked for (0 × 0 until it asks); the host resizes the window to it.</summary>
    public static Vector2Int requestedSize { get; private set; }
    /// <summary>Counts the game's size requests, so the host sees a second ask for the same size.</summary>
    public static int sizeRequests { get; private set; }

    public static void SetResolution(int width, int height, FullScreenMode mode)
    {
        requestedSize = new Vector2Int(width, height);
        sizeRequests++;
        fullScreenMode = mode;
    }
    public static void SetResolution(int width, int height, bool fullscreen) =>
        SetResolution(width, height, fullscreen ? FullScreenMode.FullScreenWindow : FullScreenMode.Windowed);
}

public enum CursorLockMode { None, Locked, Confined }

/// <summary>The mouse cursor (Unity's Cursor). Locked: hidden and held in place, the mouse reporting only movement
/// (relative mode), for a mouse-look camera. The host applies it while the window has focus.</summary>
public static class Cursor
{
    public static CursorLockMode lockState { get; set; }
    public static bool visible { get; set; } = true;
}

/// <summary>The system clipboard (Unity's GUIUtility.systemCopyBuffer); the host connects it. Without one it holds
/// the text in memory.</summary>
public static class GUIUtility
{
    /// <summary>Reads and writes the system clipboard; the host sets both.</summary>
    public static Func<string> ReadClipboard;
    public static Action<string> WriteClipboard;
    static string local = "";

    public static string systemCopyBuffer
    {
        get => ReadClipboard?.Invoke() ?? local;
        set { local = value ?? ""; WriteClipboard?.Invoke(local); }
    }
}

public enum ColorSpace { Uninitialized = -1, Gamma = 0, Linear = 1 }

/// <summary>Quality levels and frame pacing (Unity's QualitySettings). The levels are the renderer's tiers; the host
/// applies the chosen one and <see cref="vSyncCount"/>.</summary>
public static class QualitySettings
{
    /// <summary>The levels' names, lowest first (the renderer's tiers).</summary>
    public static string[] names { get; set; } = ["Low", "Medium", "High", "Ultra"];
    static int level = 2;

    public static int GetQualityLevel() => level;
    public static void SetQualityLevel(int index, bool applyExpensiveChanges = true)
    {
        index = Math.Clamp(index, 0, names.Length - 1);
        if (index != level) chosen = 0;   // a new level brings its own render scale and anti-aliasing
        level = index;
    }
    /// <summary>The level now (the same as <see cref="GetQualityLevel"/>).</summary>
    public static int qualityLevel { get => level; set => SetQualityLevel(value); }

    /// <summary>Multiplies every LODGroup's size on screen: above 1 keeps detailed levels further away.</summary>
    public static float lodBias { get; set; } = 1;
    /// <summary>The most detailed level LODGroups may draw (0: all).</summary>
    public static int maximumLODLevel { get; set; }

    /// <summary>0: frames as fast as they come; 1 or more: wait for the display (vertical sync).</summary>
    public static int vSyncCount { get; set; } = 1;
    /// <summary>Kettle renders in linear space.</summary>
    public static ColorSpace activeColorSpace => ColorSpace.Linear;
    /// <summary>0 or 1: no anti-aliasing; 2 or more: on. Kettle's is temporal, so the count is not a sample count.
    /// The quality level sets it; a value set after is kept until the level changes.</summary>
    public static int antiAliasing { get => aa; set { aa = value; chosen |= 2; } }
    /// <summary>The size the scene is drawn at against the window's (1 = native; below 1 is upscaled). The quality
    /// level sets it; a value set after is kept until the level changes. The renderer takes 0.5 to 1.</summary>
    public static float renderScale { get => scale; set { scale = value; chosen |= 1; } }

    static int aa = 2, chosen;
    static float scale = 1;

    /// <summary>For the host: the level's own render scale and anti-aliasing, for each the game hasn't set since the
    /// level last changed.</summary>
    public static void LevelDefaults(float renderScale, int antiAliasing)
    {
        if ((chosen & 1) == 0) scale = renderScale;
        if ((chosen & 2) == 0) aa = antiAliasing;
    }
}

/// <summary>Colours to and from HTML strings ("#RRGGBB", "#RRGGBBAA", "#RGB", or a few names), as Unity's ColorUtility.</summary>
public static class ColorUtility
{
    public static string ToHtmlStringRGB(Color c) => $"{B(c.r):X2}{B(c.g):X2}{B(c.b):X2}";
    public static string ToHtmlStringRGBA(Color c) => $"{B(c.r):X2}{B(c.g):X2}{B(c.b):X2}{B(c.a):X2}";
    static int B(float v) => (int)MathF.Round(Math.Clamp(v, 0f, 1f) * 255f);

    public static bool TryParseHtmlString(string html, out Color color)
    {
        color = new Color(0, 0, 0, 1);
        if (string.IsNullOrEmpty(html)) return false;
        if (html[0] != '#')
        {
            switch (html.ToLowerInvariant())
            {
                case "red": color = new Color(1, 0, 0); return true;
                case "cyan": color = new Color(0, 1, 1); return true;
                case "blue": color = new Color(0, 0, 1); return true;
                case "darkblue": color = new Color(0, 0, 160 / 255f); return true;
                case "lightblue": color = new Color(173 / 255f, 216 / 255f, 230 / 255f); return true;
                case "purple": color = new Color(128 / 255f, 0, 128 / 255f); return true;
                case "yellow": color = new Color(1, 1, 0); return true;
                case "lime": color = new Color(0, 1, 0); return true;
                case "fuchsia" or "magenta": color = new Color(1, 0, 1); return true;
                case "white": color = new Color(1, 1, 1); return true;
                case "silver": color = new Color(192 / 255f, 192 / 255f, 192 / 255f); return true;
                case "grey" or "gray": color = new Color(128 / 255f, 128 / 255f, 128 / 255f); return true;
                case "black": color = new Color(0, 0, 0); return true;
                case "orange": color = new Color(1, 165 / 255f, 0); return true;
                case "brown": color = new Color(165 / 255f, 42 / 255f, 42 / 255f); return true;
                case "maroon": color = new Color(128 / 255f, 0, 0); return true;
                case "green": color = new Color(0, 128 / 255f, 0); return true;
                case "olive": color = new Color(128 / 255f, 128 / 255f, 0); return true;
                case "navy": color = new Color(0, 0, 128 / 255f); return true;
                case "teal": color = new Color(0, 128 / 255f, 128 / 255f); return true;
                case "aqua": color = new Color(0, 1, 1); return true;
                default: return false;
            }
        }
        var hex = html.AsSpan(1);
        foreach (char ch in hex) if (!Uri.IsHexDigit(ch)) return false;
        float H(ReadOnlySpan<char> s) => Convert.ToInt32(s.ToString(), 16) / (s.Length == 1 ? 15f : 255f);
        switch (hex.Length)
        {
            case 3: color = new Color(H(hex[..1]), H(hex[1..2]), H(hex[2..3])); return true;
            case 4: color = new Color(H(hex[..1]), H(hex[1..2]), H(hex[2..3]), H(hex[3..4])); return true;
            case 6: color = new Color(H(hex[..2]), H(hex[2..4]), H(hex[4..6])); return true;
            case 8: color = new Color(H(hex[..2]), H(hex[2..4]), H(hex[4..6]), H(hex[6..8])); return true;
            default: return false;
        }
    }
}

/// <summary>The machine the game runs on (Unity's SystemInfo). The host fills in the graphics device; the rest comes
/// from .NET. A class with no instances rather than a static one, so modules can add their own (render formats).</summary>
public sealed class SystemInfo
{
    SystemInfo() { }

    /// <summary>The GPU API in use ("vulkan", "metal", "direct3d12"), or "none" headless.</summary>
    public static string graphicsDeviceName { get; set; } = "none";
    public static string graphicsDeviceVersion => graphicsDeviceName;
    public static string operatingSystem => System.Runtime.InteropServices.RuntimeInformation.OSDescription;
    public static string deviceModel => System.Runtime.InteropServices.RuntimeInformation.OSArchitecture.ToString();
    public static string deviceName => Environment.MachineName;
    public static string deviceUniqueIdentifier => "";
    public static int processorCount => Environment.ProcessorCount;
    /// <summary>Megabytes, as Unity gives it.</summary>
    public static int systemMemorySize => (int)(GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (1024 * 1024));
    public static bool supportsComputeShaders => graphicsDeviceName != "none";
    public static bool supportsInstancing => true;
}
