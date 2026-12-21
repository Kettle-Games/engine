using System;
using System.Collections.Generic;
using Kettle;

// Bards' DisplaySettings, rewritten for Kettle (a clean rewrite, not a port: the original drives URP's asset).
// The player's display preferences, chosen on the map screen's Settings tab and applied at once: window mode and
// resolution (Screen), vertical sync, a frame-rate limit (Application.targetFrameRate), the render scale and
// anti-aliasing (QualitySettings, which the player host hands to the renderer), and a field-of-view offset that
// ThirdPersonCamera adds to every framing. Kept in PlayerPrefs; Apply (GameMenu's bootstrap) re-applies the saved
// ones at startup, and a setting never chosen is left as the quality tier has it.
//
// What changed from the Unity version, and why:
// - No URP asset: render scale and anti-aliasing are QualitySettings.renderScale and .antiAliasing. Kettle's
//   anti-aliasing is temporal, so any sample count above 1 means "on" (the menu still offers 2x/4x/8x).
// - No editor restore on quitting: Kettle has no play mode, and these values never live in project assets.
// - Window mode and resolution are kept in PlayerPrefs too (Unity remembered them itself).
public static class DisplaySettings
{
    const string VSyncKey = "Bards.Display.VSync";
    const string FrameCapKey = "Bards.Display.FrameCap";
    const string QualityKey = "Bards.Display.Quality";
    const string RenderScaleKey = "Bards.Display.RenderScale";
    const string MsaaKey = "Bards.Display.Msaa";
    const string FovKey = "Bards.Display.FovOffset";
    const string ModeKey = "Bards.Display.Mode";
    const string WidthKey = "Bards.Display.Width";
    const string HeightKey = "Bards.Display.Height";

    // a resolution just asked for shows this long before Screen reports it (the window changes a frame later)
    const double RequestedShowSeconds = 1;

    // the window modes offered, in order: fullscreen, borderless, windowed
    public static readonly FullScreenMode[] Modes = { FullScreenMode.ExclusiveFullScreen, FullScreenMode.FullScreenWindow, FullScreenMode.Windowed };

    // raised after any display setting changed
    public static event Action Changed;

    static bool fovLoaded;
    static float fovOffset;
    static Vector2Int requested;
    static double requestedAt = -100;
    static readonly List<Vector2Int> resolutions = new List<Vector2Int>();

    // re-applies every saved display setting; called once at startup
    public static void Apply()
    {
        // a quality level saved by the Unity build is dropped, never applied (its levels were render pipelines)
        if (PlayerPrefs.HasKey(QualityKey)) { PlayerPrefs.DeleteKey(QualityKey); PlayerPrefs.Save(); }
        if (PlayerPrefs.HasKey(ModeKey)) Screen.fullScreenMode = Modes[Mathf.Clamp(PlayerPrefs.GetInt(ModeKey), 0, Modes.Length - 1)];
        if (PlayerPrefs.HasKey(WidthKey) && PlayerPrefs.HasKey(HeightKey))
            Screen.SetResolution(PlayerPrefs.GetInt(WidthKey), PlayerPrefs.GetInt(HeightKey), Screen.fullScreenMode);
        if (PlayerPrefs.HasKey(VSyncKey)) QualitySettings.vSyncCount = PlayerPrefs.GetInt(VSyncKey) == 1 ? 1 : 0;
        if (PlayerPrefs.HasKey(RenderScaleKey)) QualitySettings.renderScale = PlayerPrefs.GetFloat(RenderScaleKey);
        if (PlayerPrefs.HasKey(MsaaKey)) QualitySettings.antiAliasing = PlayerPrefs.GetInt(MsaaKey);
        if (PlayerPrefs.HasKey(FrameCapKey)) ApplyFrameCap(PlayerPrefs.GetInt(FrameCapKey));
    }

    // ---- Window ----

    // index into Modes of the window's mode now (a maximised window counts as windowed)
    public static int ModeIndex
    {
        get
        {
            int i = Array.IndexOf(Modes, Screen.fullScreenMode);
            return i >= 0 ? i : Modes.Length - 1;
        }
        set
        {
            int i = Mathf.Clamp(value, 0, Modes.Length - 1);
            Screen.fullScreenMode = Modes[i];
            Save(ModeKey, i);
        }
    }

    // every size the display offers (Screen.resolutions without their refresh rates), smallest first
    public static IReadOnlyList<Vector2Int> Resolutions
    {
        get
        {
            var all = Screen.resolutions;
            if (resolutions.Count == 0 || resolutions.Count > all.Length)
            {
                resolutions.Clear();
                foreach (var r in all)
                {
                    var size = new Vector2Int(r.width, r.height);
                    if (!resolutions.Contains(size)) resolutions.Add(size);
                }
                resolutions.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            }
            return resolutions;
        }
    }

    // the window's size now (the one just asked for, for a moment, until Screen catches up)
    public static Vector2Int Resolution
    {
        get => Time.unscaledTime - requestedAt < RequestedShowSeconds ? requested : new Vector2Int(Screen.width, Screen.height);
        set
        {
            requested = value;
            requestedAt = Time.unscaledTime;
            Screen.SetResolution(value.x, value.y, Screen.fullScreenMode);
            PlayerPrefs.SetInt(WidthKey, value.x);
            Save(HeightKey, value.y);
        }
    }

    // index of the offered size nearest the window's now
    public static int ResolutionIndex
    {
        get
        {
            var list = Resolutions;
            var now = Resolution;
            int best = -1;
            long bestD = long.MaxValue;
            for (int i = 0; i < list.Count; i++)
            {
                long dx = list[i].x - now.x, dy = list[i].y - now.y;
                long d = dx * dx + dy * dy;
                if (d < bestD) { bestD = d; best = i; }
            }
            return best;
        }
    }

    // ---- Frames ----

    public static bool VSync
    {
        get => QualitySettings.vSyncCount > 0;
        set
        {
            QualitySettings.vSyncCount = value ? 1 : 0;
            Save(VSyncKey, value ? 1 : 0);
        }
    }

    // frames per second the game is held to; 0 = unlimited
    public static int FrameRateCap
    {
        get => PlayerPrefs.GetInt(FrameCapKey, Application.targetFrameRate > 0 ? Application.targetFrameRate : 0);
        set
        {
            int cap = Mathf.Max(0, value);
            ApplyFrameCap(cap);
            Save(FrameCapKey, cap);
        }
    }

    static void ApplyFrameCap(int cap) => Application.targetFrameRate = cap > 0 ? cap : -1;

    // ---- Quality ----

    // the renderer always takes a render scale and anti-aliasing (the Unity build had none without URP)
    public static bool HasPipeline => true;

    // the render scale (1 = native)
    public static float RenderScale
    {
        get => QualitySettings.renderScale;
        set
        {
            QualitySettings.renderScale = value;
            PlayerPrefs.SetFloat(RenderScaleKey, value);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }
    }

    // anti-aliasing: 1 = off, more = on (temporal; the count only labels the choice)
    public static int Msaa
    {
        get => Mathf.Max(1, QualitySettings.antiAliasing);
        set
        {
            QualitySettings.antiAliasing = value;
            Save(MsaaKey, value);
        }
    }

    // ---- Camera ----

    // degrees added to every framing's field of view (0 = as authored)
    public static float FieldOfViewOffset
    {
        get
        {
            if (!fovLoaded) { fovLoaded = true; fovOffset = PlayerPrefs.GetFloat(FovKey, 0f); }
            return fovOffset;
        }
        set
        {
            fovLoaded = true;
            fovOffset = value;
            PlayerPrefs.SetFloat(FovKey, value);
            PlayerPrefs.Save();
            Changed?.Invoke();
        }
    }

    static void Save(string key, int value)
    {
        PlayerPrefs.SetInt(key, value);
        PlayerPrefs.Save();
        Changed?.Invoke();
    }
}
