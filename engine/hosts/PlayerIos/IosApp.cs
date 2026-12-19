using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using static SDL.SDL3;

/// <summary>
/// The iOS start: UIKit must own the main thread, so SDL runs the app (UIApplicationMain with its own delegate) and
/// calls back into <see cref="Player.Run"/> once the app has launched. SDL is an embedded framework, found by its
/// path in the bundle. Launch arguments (the simulator's <c>simctl launch … --frames 60</c>) reach the player as on
/// a desktop.
/// </summary>
static unsafe class IosApp
{
    static string[] arguments = Array.Empty<string>();

    public static int Run(string[] args)
    {
        // the launch arguments, as iOS hands them to the process (Main's may arrive empty under .NET for iOS)
        string[] given = Foundation.NSProcessInfo.ProcessInfo.Arguments;
        arguments = args.Length > 0 ? args : given.Length > 1 ? given.Skip(1).ToArray() : Environment.GetCommandLineArgs().Skip(1).ToArray();
        NativeLibrary.SetDllImportResolver(typeof(SDL.SDL3).Assembly, (name, assembly, path) =>
            name == "SDL3" && NativeLibrary.TryLoad("@rpath/SDL3.framework/SDL3", out var h) ? h : IntPtr.Zero);
        return SDL_RunApp(0, null, &Main, IntPtr.Zero);
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static int Main(int argc, byte** argv) => Player.Run(arguments);
}
