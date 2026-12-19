using System.Runtime.InteropServices;

namespace Kettle.Platform;

/// <summary>The platform layer is the only code that knows which device it runs on. Everything above asks here.</summary>
public static class PlatformInfo
{
    /// <summary>The build target this program was compiled for (from the target's define), or the OS family when
    /// run unpackaged from the editor.</summary>
    public static string Target =>
#if KETTLE_STEAMDECK
        "steamdeck";
#elif KETTLE_LINUX
        "linux";
#elif KETTLE_WINDOWS
        "windows";
#elif KETTLE_MACOS
        "macos";
#elif KETTLE_IOS
        "ios";
#elif KETTLE_QUEST
        "quest";
#elif KETTLE_ANDROID
        "android";
#else
        OperatingSystem.IsWindows() ? "windows" : OperatingSystem.IsMacOS() ? "macos" : "linux";
#endif

    /// <summary>A phone, tablet or headset: the window is the whole screen, and the system owns it (no window modes,
    /// sizes or mouse capture).</summary>
    public static bool IsMobile => Target is "android" or "ios" or "quest";

    public static string Describe() =>
        $"{Target} ({RuntimeInformation.OSDescription.Trim()}, {RuntimeInformation.ProcessArchitecture}, " +
        $"{(RuntimeFeature.IsDynamicCodeSupported ? "JIT" : "ahead of time")})";
}

static class RuntimeFeature
{
    public static bool IsDynamicCodeSupported => System.Runtime.CompilerServices.RuntimeFeature.IsDynamicCodeSupported;
}
