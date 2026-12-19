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
