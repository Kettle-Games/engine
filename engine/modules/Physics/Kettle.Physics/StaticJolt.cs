using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Loader;

namespace Kettle.Physics;

/// <summary>On iOS, joltc is a static library linked into the app (Kettle.Jolt.Native.iOS). NativeAOT calls it directly
/// (DirectPInvoke); Mono, which a simulator build runs, can't bind "joltc" to a static library by itself, so it is sent
/// to the app's own executable. Checked at run time rather than by KETTLE_IOS, so it holds however the module was built.</summary>
static class StaticJolt
{
    [ModuleInitializer]
    internal static void Install()
    {
        if (!OperatingSystem.IsIOS()) return;
        AssemblyLoadContext.Default.ResolvingUnmanagedDll += (_, name) =>
            name == "joltc" ? NativeLibrary.GetMainProgramHandle() : IntPtr.Zero;
    }
}
