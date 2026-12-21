// No UIApplication: the probe runs its 60 steps and exits. The lines go to stdout and to Documents/jolt-probe.txt in
// the app's data container, which ci-ios.sh reads back (simctl's console capture is unreliable without a terminal).
using System;
using System.IO;
using System.Text;

var log = new StringBuilder();
void Print(string line) { Console.WriteLine(line); log.AppendLine(line); }
// Mono (a plain simulator build) can't bind [LibraryImport("joltc")] to a static library by itself: point it at the app's
// own executable, where joltc is linked. NativeAOT never asks (DirectPInvoke). In Kettle this belongs in Kettle.Physics.
System.Runtime.Loader.AssemblyLoadContext.Default.ResolvingUnmanagedDll += (assembly, name) =>
    name == "joltc" ? System.Runtime.InteropServices.NativeLibrary.GetMainProgramHandle() : IntPtr.Zero;

// one call into Apple's API keeps Microsoft.iOS in the trimmed app (the SDK's registrar step needs it)
Print($"bundle {Foundation.NSBundle.MainBundle.BundleIdentifier}");
int code = Kettle.JoltProbe.FallingSphere.Run(Print);
Print($"jolt-probe exit {code}");
string docs = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
Directory.CreateDirectory(docs);
File.WriteAllText(Path.Combine(docs, "jolt-probe.txt"), log.ToString());
return code;
