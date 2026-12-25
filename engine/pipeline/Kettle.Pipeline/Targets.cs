namespace Kettle.Pipeline;

/// <summary>One build target's settings. Kettle ships a default for each platform; a project stores only the
/// overrides it sets (kettle.project.json "targets"). There is no "active" target.</summary>
public sealed record TargetProfile
{
    public string Name { get; init; }
    /// <summary>.NET runtime identifier the player is published for.</summary>
    public string Rid { get; init; }
    public string Graphics { get; init; }          // vulkan, d3d12, metal, webgpu
    public string Shaders { get; init; }           // spirv, dxil, msl, wgsl
    public string Textures { get; init; }          // bc, astc, basis
    public string Quality { get; init; }           // low, medium, high, ultra
    public string Resolution { get; init; }        // default window/screen size
    /// <summary>How the player opens: windowed, fullscreen (borderless, at the display's size) or xr (in a headset
    /// through OpenXR, a flat window when no runtime answers).</summary>
    public string Window { get; init; } = "windowed";
    public string Packaging { get; init; }         // folder, app, ipa, apk, web
    /// <summary>Apple and Android's app identifier (reverse-DNS); empty means one made from the game's name.</summary>
    public string BundleId { get; init; } = "";
    /// <summary>The Steam depot this target's builds go into, when not the project's own <c>steam.depot</c>.</summary>
    public string SteamDepot { get; init; }
    /// <summary>Compile-time defines for game and engine code (the platform layer reads them).</summary>
    public string[] Defines { get; init; }
    /// <summary>OS families that can build this target (Apple requires a Mac; NativeAOT does not cross OSes).</summary>
    public string[] BuildOn { get; init; }
    /// <summary>Whether the engine can build it yet (false: the profile exists, its milestone hasn't come).</summary>
    public bool Ready { get; init; }

    /// <summary>The settings a project may override, by name.</summary>
    public static readonly string[] Overridable = { "quality", "resolution", "window", "textures", "packaging", "bundleId", "steamDepot" };
}

public static class Targets
{
    public static readonly IReadOnlyList<TargetProfile> Defaults = new[]
    {
        new TargetProfile { Name = "windows", Rid = "win-x64", Graphics = "d3d12", Shaders = "dxil", Textures = "bc", Quality = "high", Resolution = "1600x900", Packaging = "folder", Defines = new[] { "KETTLE_WINDOWS", "KETTLE_DESKTOP" }, BuildOn = new[] { "windows" }, Ready = true },
        new TargetProfile { Name = "linux", Rid = "linux-x64", Graphics = "vulkan", Shaders = "spirv", Textures = "bc", Quality = "high", Resolution = "1600x900", Packaging = "folder", Defines = new[] { "KETTLE_LINUX", "KETTLE_DESKTOP" }, BuildOn = new[] { "linux" }, Ready = true },
        new TargetProfile { Name = "steamdeck", Rid = "linux-x64", Graphics = "vulkan", Shaders = "spirv", Textures = "bc", Quality = "medium", Resolution = "1280x800", Window = "fullscreen", Packaging = "folder", Defines = new[] { "KETTLE_LINUX", "KETTLE_STEAMDECK", "KETTLE_DESKTOP" }, BuildOn = new[] { "linux" }, Ready = true },
        new TargetProfile { Name = "macos", Rid = "osx-arm64", Graphics = "metal", Shaders = "msl", Textures = "bc", Quality = "high", Resolution = "1600x900", Packaging = "app", Defines = new[] { "KETTLE_MACOS", "KETTLE_DESKTOP" }, BuildOn = new[] { "macos" }, Ready = true },
        new TargetProfile { Name = "ios", Window = "fullscreen", Rid = "ios-arm64", Graphics = "metal", Shaders = "msl", Textures = "astc", Quality = "medium", Resolution = "native", Packaging = "ipa", Defines = new[] { "KETTLE_IOS", "KETTLE_MOBILE" }, BuildOn = new[] { "macos" }, Ready = true },
        new TargetProfile { Name = "android", Window = "fullscreen", Rid = "android-arm64", Graphics = "vulkan", Shaders = "spirv", Textures = "astc", Quality = "medium", Resolution = "native", Packaging = "apk", Defines = new[] { "KETTLE_ANDROID", "KETTLE_MOBILE" }, BuildOn = new[] { "linux", "windows", "macos" }, Ready = true },
        new TargetProfile { Name = "quest", Window = "xr", Rid = "android-arm64", Graphics = "vulkan", Shaders = "spirv", Textures = "astc", Quality = "medium", Resolution = "native", Packaging = "apk", Defines = new[] { "KETTLE_ANDROID", "KETTLE_QUEST", "KETTLE_XR", "KETTLE_MOBILE" }, BuildOn = new[] { "linux", "windows", "macos" }, Ready = true },
        new TargetProfile { Name = "web", Rid = "browser-wasm", Graphics = "webgpu", Shaders = "wgsl", Textures = "basis", Quality = "low", Resolution = "1280x720", Packaging = "web", Defines = new[] { "KETTLE_WEB" }, BuildOn = new[] { "linux", "windows", "macos" }, Ready = false },
    };

    public static TargetProfile Default(string name)
    {
        foreach (var t in Defaults) if (t.Name == name) return t;
        throw new ArgumentException($"no target \"{name}\" (known: {string.Join(", ", Defaults.Select(d => d.Name))}; consoles come from target modules)");
    }

    /// <summary>The default for <paramref name="name"/> with the project's overrides applied.</summary>
    public static TargetProfile Resolve(string name, Project project)
    {
        var t = Default(name);
        if (project == null || !project.TargetOverrides.TryGetValue(name, out var o)) return t;
        foreach (var key in o.Keys)
            if (Array.IndexOf(TargetProfile.Overridable, key) < 0)
                throw new FormatException($"{project.Name}: targets.{name}.{key} can't be overridden (allowed: {string.Join(", ", TargetProfile.Overridable)})");
        return t with
        {
            Quality = o.GetValueOrDefault("quality", t.Quality),
            Resolution = o.GetValueOrDefault("resolution", t.Resolution),
            Window = o.GetValueOrDefault("window", t.Window),
            Textures = o.GetValueOrDefault("textures", t.Textures),
            Packaging = o.GetValueOrDefault("packaging", t.Packaging),
            BundleId = o.GetValueOrDefault("bundleId", t.BundleId),
            SteamDepot = o.GetValueOrDefault("steamDepot", t.SteamDepot),
        };
    }

    public static string HostOs => OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
}
