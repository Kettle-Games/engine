using System.IO.Compression;
using System.Text;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>A Quest build starts in the headset: the APK carries the Khronos OpenXR loader (arm64, fetched at a pinned
/// version and checksum, natives/openxr) and the manifest entries Horizon OS needs (the VR launcher category, head
/// tracking, OpenXR's permissions and broker queries), and its build.json opens in XR. Reads an APK CI built
/// (KETTLE_QUEST_APK) or builds Meadow for quest; needs the .NET Android workload and an Android SDK. Whether it runs in
/// a headset waits for the user's Quest; the mock-runtime check covers the XR loop itself.</summary>
static class QuestChecks
{
    [Check("quest-apk", Slow = true, Order = 14)]
    static void QuestApk()
    {
        string apk = Environment.GetEnvironmentVariable("KETTLE_QUEST_APK");
        if (string.IsNullOrEmpty(apk))
        {
            if (Builder.AndroidMissing() is { } missing) throw new SkipCheck(missing);
            var r = Builder.Build(Project.Load(Paths.Of("games/Meadow")), "quest", Path.Combine(Paths.Scratch("quest"), "quest"));
            apk = r.Player;
        }
        Expect.That(apk != null && File.Exists(apk), "a quest APK: " + apk);
        using var zip = ZipFile.OpenRead(apk);
        var names = zip.Entries.Select(e => e.FullName).ToHashSet();
        foreach (string lib in new[] { "libopenxr_loader.so", "libSDL3.so", "libjoltc.so" })
            Expect.That(names.Contains("lib/arm64-v8a/" + lib), $"the APK carries {lib} for arm64");
        Expect.That(!names.Any(n => n.StartsWith("lib/x86_64/", StringComparison.Ordinal)), "a Quest APK is arm64 only");
        Expect.That(zip.GetEntry("lib/arm64-v8a/libopenxr_loader.so")!.Length > 500_000, "the loader isn't empty");

        // the manifest is Android's binary XML: its strings are in a pool, as UTF-16 or UTF-8
        byte[] manifest;
        using (var s = zip.GetEntry("AndroidManifest.xml")!.Open()) { var m = new MemoryStream(); s.CopyTo(m); manifest = m.ToArray(); }
        bool Has(string text) => Contains(manifest, Encoding.Unicode.GetBytes(text)) || Contains(manifest, Encoding.UTF8.GetBytes(text));
        foreach (string entry in new[]
        {
            "com.oculus.intent.category.VR", "org.khronos.openxr.intent.category.IMMERSIVE_HMD", "android.intent.category.LAUNCHER",
            "android.hardware.vr.headtracking", "org.khronos.openxr.permission.OPENXR", "org.khronos.openxr.runtime_broker",
            "org.khronos.openxr.OpenXRRuntimeService", "com.oculus.supportedDevices", "android.hardware.vulkan.version",
        })
            Expect.That(Has(entry), "the manifest has " + entry);

        // the game's files travel in assets/ (a Windows build's zip may write its folders with backslashes)
        var buildJson = zip.Entries.FirstOrDefault(e => e.FullName.Replace('\\', '/').Equals("assets/build.json", StringComparison.OrdinalIgnoreCase));
        Expect.That(buildJson != null, $"the APK carries assets/build.json ({zip.Entries.Count} entries; under assets: "
            + string.Join(", ", zip.Entries.Select(e => e.FullName).Where(n => n.StartsWith("assets", StringComparison.OrdinalIgnoreCase)).Take(8)) + ")");
        string build;
        using (var s = new StreamReader(buildJson!.Open())) build = s.ReadToEnd();
        Expect.That(build.Contains("\"window\": \"xr\""), "build.json opens in XR:\n" + build);
    }

    static bool Contains(byte[] hay, byte[] needle) => hay.AsSpan().IndexOf(needle) >= 0;
}
