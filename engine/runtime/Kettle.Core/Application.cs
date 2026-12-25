namespace Kettle;

/// <summary>The running program as a game sees it (Unity-familiar names). <see cref="persistentDataPath"/> is the
/// per-user folder for saves, settings and the player's log: never the install folder, which may be read-only
/// (Program Files, a Steam library, a Flatpak).</summary>
public static class Application
{
    static string product = "Kettle", path;

    /// <summary>The game's name; the player sets it from the project.</summary>
    public static string productName
    {
        get => product;
        set { product = string.IsNullOrWhiteSpace(value) ? "Kettle" : value; path = null; }
    }

    /// <summary>Windows: %LOCALAPPDATA%\Name. macOS and iOS: ~/Library/Application Support/Name. Android and Quest:
    /// the app's private files/Name. Linux and SteamOS: $XDG_DATA_HOME/Name, else ~/.local/share/Name. Created when
    /// first asked for.</summary>
    public static string persistentDataPath
    {
        get
        {
            if (path != null) return path;
            string folder = UserFolder(product);
            Directory.CreateDirectory(folder);
            return path = folder;
        }
    }

    /// <summary>Files shipped beside the game to read as they are (Unity's StreamingAssets); the player sets it to the
    /// project's StreamingAssets folder.</summary>
    public static string streamingAssetsPath { get; set; } = Path.Combine(AppContext.BaseDirectory, "StreamingAssets");

    /// <summary>Frames a second the player aims for (-1: as fast as the display allows).</summary>
    public static int targetFrameRate { get; set; } = -1;

    /// <summary>Kettle has no Unity editor: false.</summary>
    public static bool isEditor => false;
    /// <summary>False while the editor is stopped (game scripts with [ExecuteAlways] still run then), true in a built
    /// game and while the editor plays.</summary>
    public static bool isPlaying => Runtime.Current?.Playing ?? true;

    /// <summary>Whether the game's window has the keyboard (the host keeps it current).</summary>
    public static bool isFocused { get; private set; } = true;
    public static event Action<bool> focusChanged;
    /// <summary>Raised once as the game closes, before scenes are unloaded.</summary>
    public static event Action quitting;

    static Application() => ScriptHandlers.Owner(a =>
    {
        focusChanged = ScriptHandlers.Without(focusChanged, a);
        quitting = ScriptHandlers.Without(quitting, a);
    });
    /// <summary>Set by <see cref="Quit"/>: the host ends its loop.</summary>
    public static bool QuitRequested { get; private set; }

    public static void Quit() => Quit(0);
    public static void Quit(int exitCode) { QuitRequested = true; ExitCode = exitCode; }
    public static int ExitCode { get; private set; }

    /// <summary>The host's word that the window gained or lost focus.</summary>
    public static void SetFocus(bool focused)
    {
        if (focused == isFocused) return;
        isFocused = focused;
        if (focusChanged is not { } told) return;
        foreach (var h in told.GetInvocationList())
            try { ((Action<bool>)h)(focused); } catch (Exception e) { Runtime.CallbackThrew(h.Target, "Application.focusChanged", e); }
    }

    /// <summary>The host's word that the game is closing (raises <see cref="quitting"/> once).</summary>
    public static void NotifyQuitting()
    {
        var q = quitting;
        quitting = null;
        if (q == null) return;
        foreach (var h in q.GetInvocationList())   // each on its own: one may be a game's own save
            try { ((Action)h)(); } catch (Exception e) { Runtime.CallbackThrew(h.Target, "Application.quitting", e); }
    }

    public static string UserFolder(string name)
    {
        string safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) || c is '/' or '\\' or ':' ? '-' : c));
        string Env(string v) => Environment.GetEnvironmentVariable(v) is { Length: > 0 } x ? x : null;
        string home = Env("HOME") ?? Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string root = OperatingSystem.IsWindows() ? Env("LOCALAPPDATA") ?? Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData)
            : OperatingSystem.IsMacOS() || OperatingSystem.IsIOS() ? Path.Combine(home, "Library", "Application Support")   // iOS: HOME is the app's container
            : OperatingSystem.IsAndroid() ? home   // Android: HOME is the app's private files folder
            : Env("XDG_DATA_HOME") ?? Path.Combine(home, ".local", "share");
        return Path.Combine(root, safe);
    }
}
