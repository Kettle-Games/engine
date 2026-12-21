using System.Diagnostics;
using System.IO.Compression;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Milestone 12's phone proof: Meadow built as an APK, installed on an Android emulator (x86_64, the APK
/// carries x64 beside arm64), run headless for 60 frames and its picture read back. Needs the .NET Android workload,
/// an Android SDK with the emulator, and hardware acceleration (KVM on Linux); CI's android job has them. The system
/// image is fetched once with sdkmanager when missing (KETTLE_ANDROID_IMAGE names another).</summary>
static class AndroidChecks
{
    const string DefaultImage = "system-images;android-34;google_apis;x86_64";

    [Check("android-emulator", Slow = true, Order = 14)]
    static void AndroidEmulator()
    {
        // CI's Windows and Mac runners have the Android SDK but no way to accelerate an emulator
        if (!OperatingSystem.IsLinux() && Environment.GetEnvironmentVariable("KETTLE_ANDROID_EMULATOR") != "1")
            throw new SkipCheck("runs on Linux with KVM (CI's android job); KETTLE_ANDROID_EMULATOR=1 tries it here");
        if (Builder.AndroidMissing() is { } missing) throw new SkipCheck(missing);
        string sdk = new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT") }
            .FirstOrDefault(d => !string.IsNullOrEmpty(d) && Directory.Exists(d)) ?? throw new SkipCheck("ANDROID_HOME isn't set");
        string exe = OperatingSystem.IsWindows() ? ".exe" : "";
        string adb = Path.Combine(sdk, "platform-tools", "adb" + exe);
        string emulator = Path.Combine(sdk, "emulator", "emulator" + exe);
        string tools = Directory.Exists(Path.Combine(sdk, "cmdline-tools", "latest", "bin")) ? Path.Combine(sdk, "cmdline-tools", "latest", "bin")
            : Directory.EnumerateDirectories(Path.Combine(sdk, "cmdline-tools")).Select(d => Path.Combine(d, "bin")).FirstOrDefault(Directory.Exists) ?? "";
        string bat = OperatingSystem.IsWindows() ? ".bat" : "";
        string sdkmanager = Path.Combine(tools, "sdkmanager" + bat), avdmanager = Path.Combine(tools, "avdmanager" + bat);
        if (!File.Exists(adb) || !File.Exists(sdkmanager)) throw new SkipCheck("the Android SDK has no adb or sdkmanager");
        if (OperatingSystem.IsLinux() && !CanOpen("/dev/kvm")) throw new SkipCheck("no KVM here (/dev/kvm): the emulator would crawl");

        // the game, built as an APK
        string root = Paths.Scratch("android");
        var meadow = Project.Load(Paths.Of("games/Meadow"));
        var r = Builder.Build(meadow, "android", Path.Combine(root, "android"), pack: true);
        Expect.That(r.Player != null && r.Player.EndsWith("Meadow.apk") && File.Exists(r.Player), "built " + r.Player);
        Expect.That(r.Archive != null && r.Archive.EndsWith("Meadow-android.apk"), "packed: " + r.Archive);
        using (var zip = ZipFile.OpenRead(r.Player))
        {
            var names = zip.Entries.Select(e => e.FullName).ToHashSet();
            foreach (string abi in new[] { "arm64-v8a", "x86_64" })
                foreach (string lib in new[] { "libSDL3.so", "libjoltc.so" })
                    Expect.That(names.Contains($"lib/{abi}/{lib}"), $"the APK carries {lib} for {abi}");
            Expect.That(names.Contains("assets/build.json") && names.Contains("assets/files.txt"), "the APK carries build.json and files.txt");
            Expect.That(names.Count(n => n.StartsWith("assets/content/shaders/") && n.EndsWith(".spv")) >= 6, "SPIR-V shaders cooked into the APK");
            Expect.That(names.Any(n => n.StartsWith("assets/content/") && n.EndsWith(".scene.json")), "the game's scenes in the APK");
        }
        string id = "games.kettle.meadow";

        // an emulator: one already running (a developer's), else a headless one on a fresh virtual device
        Process started = null;
        var said = new System.Collections.Concurrent.ConcurrentQueue<string>();
        string Said() => string.Join("\n", said.TakeLast(40));
        string serial = Devices(adb).FirstOrDefault(d => d.StartsWith("emulator-", StringComparison.Ordinal));
        try
        {
            if (serial == null)
            {
                string image = Environment.GetEnvironmentVariable("KETTLE_ANDROID_IMAGE") is { Length: > 0 } i ? i : DefaultImage;
                if (!Directory.Exists(Path.Combine(new[] { sdk }.Concat(image.Split(';')).ToArray())) || !File.Exists(emulator))
                {
                    // Google's download sometimes comes back broken ("unknown archive"): two more tries before failing
                    int got = -1; string gotText = "";
                    for (int attempt = 1; attempt <= 3 && got != 0; attempt++)
                    {
                        if (attempt > 1) { Note.Add($"sdkmanager try {attempt}"); Thread.Sleep(10_000); }
                        (got, gotText) = Sh(sdkmanager, 1200, "--install", image, "emulator", "platform-tools");
                    }
                    Expect.Equal(0, got, $"sdkmanager fetched {image} ({Free(sdk)} free)\n{Tail(gotText)}");
                }
                // one folder for the virtual device, which avdmanager writes and the emulator reads (left to themselves,
                // newer cmdline-tools and the emulator can look in different places)
                if (string.IsNullOrEmpty(Environment.GetEnvironmentVariable("ANDROID_AVD_HOME")))
                    Environment.SetEnvironmentVariable("ANDROID_AVD_HOME", Paths.Scratch("android-avd"));
                var (made, madeText) = Sh(avdmanager, 300, "create", "avd", "--force", "-n", "kettle", "-k", image, "-d", "pixel_6");
                Expect.Equal(0, made, "a virtual device\n" + madeText);
                var psi = new ProcessStartInfo(emulator) { RedirectStandardOutput = true, RedirectStandardError = true };
                foreach (var a in new[] { "-avd", "kettle", "-no-window", "-no-audio", "-no-boot-anim", "-no-snapshot", "-gpu", "swiftshader_indirect", "-port", "5584" })
                    psi.ArgumentList.Add(a);
                started = Process.Start(psi)!;
                started.OutputDataReceived += (_, e) => { if (e.Data != null) said.Enqueue(e.Data); };
                started.ErrorDataReceived += (_, e) => { if (e.Data != null) said.Enqueue(e.Data); };
                started.BeginOutputReadLine();
                started.BeginErrorReadLine();
                serial = "emulator-5584";
            }
            var boot = Stopwatch.StartNew();
            // poll rather than wait-for-device, so an emulator that quits is reported at once, with what it said
            while (boot.Elapsed.TotalSeconds < 600 && AppleChecks.Tool(adb, 30, "-s", serial, "get-state").output.Trim() != "device")
            {
                Expect.That(started == null || !started.HasExited, $"the emulator kept running (it quit with {(started?.HasExited == true ? started.ExitCode : 0)})\n{Said()}");
                Thread.Sleep(2000);
            }
            while (boot.Elapsed.TotalSeconds < 600 && Adb(adb, serial, "shell", "getprop", "sys.boot_completed").Trim() != "1")
            {
                Expect.That(started == null || !started.HasExited, $"the emulator kept running\n{Said()}");
                Thread.Sleep(2000);
            }
            Expect.Equal("1", Adb(adb, serial, "shell", "getprop", "sys.boot_completed").Trim(), $"the emulator booted in {boot.Elapsed.TotalSeconds:F0} s ({Free(sdk)} free)\n{Said()}");
            string device = $"{Adb(adb, serial, "shell", "getprop", "ro.product.model").Trim()} (Android {Adb(adb, serial, "shell", "getprop", "ro.build.version.release").Trim()})";

            var (installed, installText) = AppleChecks.Tool(adb, 600, "-s", serial, "install", "-r", "-g", r.Player);
            Expect.Equal(0, installed, $"installed on {device}\n{installText}");

            // a fresh emulator sleeps behind its lock screen, which pauses and stops the activity as it starts: wake it,
            // keep it awake and put the lock screen away
            Adb(adb, serial, "shell", "svc", "power", "stayon", "true");
            Adb(adb, serial, "shell", "input", "keyevent", "KEYCODE_WAKEUP");
            Adb(adb, serial, "shell", "wm", "dismiss-keyguard");
            Adb(adb, serial, "shell", "input", "keyevent", "82");
            Adb(adb, serial, "shell", "settings", "put", "system", "screen_off_timeout", "1800000");
            // boot_completed comes before a fresh emulator has settled: for a while after it, the system still applies
            // overlays and configuration (the navigation bar's, the launcher's), and each relaunches the activity in front
            // (onPause, onStop, onDestroy, onCreate), which SDL can't survive in one process. Wait for the home screen
            // to have the focus, then a little longer.
            var settle = Stopwatch.StartNew();
            while (settle.Elapsed.TotalSeconds < 120 && !Adb(adb, serial, "shell", "dumpsys", "window").Contains("mCurrentFocus=Window{", StringComparison.Ordinal))
                Thread.Sleep(2000);
            Thread.Sleep(10_000);

            string shot = $"/sdcard/Android/data/{id}/files/meadow.png";
            string output = Play(adb, serial, id, "--frames 60 --shot " + shot + " --size 640x360");
            // still relaunched under us (the system settling): once more, saying so
            string retried = "";
            if (!output.Contains("Meadow on android") && output.Contains("onDestroy()"))
            {
                retried = $"; launched twice (the first was relaunched by the system: {Relaunches(adb, serial)})";
                Thread.Sleep(10_000);
                output = Play(adb, serial, id, "--frames 60 --shot " + shot + " --size 640x360");
            }
            if (!output.Contains("Meadow on android")) output += "\nthe system's activity log:\n" + SystemLog(adb, serial);
            Expect.That(output.Contains("Meadow on android"), $"the player started on Android\n{output}");
            Expect.That(output.Contains("arguments: --frames 60"), $"the launch arguments reached the player\n{output}");
            Expect.That(output.Contains("Meadow loaded with"), $"it loaded the game from the APK\n{output}");
            string physics = output.Contains("not yet: physics") ? "; physics not yet" : "";
            if (output.Contains("no GPU device"))
            {
                string why = output.Split('\n').First(l => l.Contains("no GPU device")).Trim();
                output = Play(adb, serial, id, "--frames 60");
                Expect.That(output.Contains("60 frames in"), $"it played 60 frames without a GPU\n{output}");
                Note.Add($"Meadow played 60 frames on {device}; no picture: {why}{physics}{retried}");
                return;
            }
            string copy = Path.Combine(root, "meadow-android.png");
            if (File.Exists(copy)) File.Delete(copy);
            AppleChecks.Tool(adb, 120, "-s", serial, "pull", shot, copy);
            Expect.That(File.Exists(copy), $"it drew a picture\n{output}");
            var img = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(copy), StbImageSharp.ColorComponents.RedGreenBlue);
            (int R, int G, int B) Px(int x, int y) { int k = (y * img.Width + x) * 3; return (img.Data[k], img.Data[k + 1], img.Data[k + 2]); }
            var sky = Px(img.Width / 2, img.Height / 12);
            var ground = Px(img.Width / 2, img.Height * 11 / 12);
            Expect.That(sky.B > sky.R && sky.B > 100, $"sky at the top: {sky}");
            Expect.That(ground.G > ground.B && ground.G > 60, $"meadow at the bottom: {ground}");
            Note.Add($"Meadow on {device} through Vulkan: {img.Width}x{img.Height}, APK {new FileInfo(r.Player).Length / 1024} KB{physics}{retried}");
        }
        finally
        {
            if (started != null)
            {
                AppleChecks.Tool(adb, 60, "-s", serial!, "emu", "kill");
                if (!started.WaitForExit(30_000)) started.Kill(true);
                started.Dispose();
            }
        }
    }

    /// <summary>Starts the app with <paramref name="args"/> (one string extra) and waits up to 5 minutes for its log
    /// (stdout reaches logcat as DOTNET) to say it finished, failed or crashed; returns those log lines.</summary>
    static string Play(string adb, string serial, string id, string args)
    {
        Adb(adb, serial, "shell", "am", "force-stop", id);
        Adb(adb, serial, "logcat", "-c");
        var (code, text) = AppleChecks.Tool(adb, 120, "-s", serial, "shell", "am", "start", "-W", "-n", id + "/kettle.Player", "--es", "args", "'" + args + "'");
        Expect.That(code == 0 && !text.Contains("Error"), "launched\n" + text);
        var waited = Stopwatch.StartNew();
        string log = "";
        while (waited.Elapsed.TotalSeconds < 300)
        {
            log = Logcat(adb, serial);
            if (log.Contains(" frames in ") || log.Contains("error:") || log.Contains("crashed:") || log.Contains("FATAL EXCEPTION")) break;
            Thread.Sleep(1000);
        }
        Thread.Sleep(1000);
        log = Logcat(adb, serial);
        if (!log.Contains(" frames in ")) log += $"\n(after {waited.Elapsed.TotalSeconds:F0} s)";
        return log;
    }

    /// <summary>The activity manager's and window manager's lines (why an activity was paused, stopped or relaunched).</summary>
    static string SystemLog(string adb, string serial) =>
        string.Join("\n", Adb(adb, serial, "logcat", "-d", "-v", "brief", "ActivityTaskManager:I", "ActivityManager:I", "WindowManager:W", "*:S")
            .Split('\n').TakeLast(40));

    /// <summary>A one-line why from the system's log for the relaunch, if it said.</summary>
    static string Relaunches(string adb, string serial) =>
        SystemLog(adb, serial).Split('\n').LastOrDefault(l => l.Contains("onfig", StringComparison.Ordinal) || l.Contains("elaunch", StringComparison.Ordinal) || l.Contains("verlay", StringComparison.Ordinal))?.Trim() ?? "no reason logged";

    static string Logcat(string adb, string serial) =>
        Adb(adb, serial, "logcat", "-d", "-v", "raw", "DOTNET:V", "kettle:V", "SDL:V", "SDL/APP:V", "AndroidRuntime:E", "monodroid:W", "mono-rt:V", "*:S");

    static string Adb(string adb, string serial, params string[] args) => AppleChecks.Tool(adb, 120, new[] { "-s", serial }.Concat(args).ToArray()).output;

    static IEnumerable<string> Devices(string adb) =>
        AppleChecks.Tool(adb, 60, "devices").output.Split('\n').Skip(1).Select(l => l.Split('\t')).Where(p => p.Length == 2 && p[1].Trim() == "device").Select(p => p[0]);

    /// <summary>sdkmanager and avdmanager ask to accept licences and to name a custom hardware profile: answer yes / no.</summary>
    static (int, string) Sh(string tool, int seconds, params string[] args)
    {
        var psi = new ProcessStartInfo(tool) { RedirectStandardOutput = true, RedirectStandardError = true, RedirectStandardInput = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var o = p.StandardOutput.ReadToEndAsync();
        var e = p.StandardError.ReadToEndAsync();
        try { for (int i = 0; i < 20; i++) p.StandardInput.WriteLine(tool.Contains("avdmanager") ? "no" : "y"); p.StandardInput.Close(); }
        catch (IOException) { }
        if (!p.WaitForExit(seconds * 1000)) { p.Kill(true); return (-1, $"{tool}: no answer in {seconds} s\n{o.Result}{e.Result}"); }
        return (p.ExitCode, o.Result + e.Result);
    }

    static string Free(string path)
    {
        try { return $"{new DriveInfo(Path.GetFullPath(path)).AvailableFreeSpace / (1024.0 * 1024 * 1024):F1} GB"; }
        catch (Exception) { return "? GB"; }
    }

    static string Tail(string text) => string.Join("\n", text.Split('\n').TakeLast(30));

    static bool CanOpen(string path)
    {
        try { using var f = new FileStream(path, FileMode.Open, FileAccess.ReadWrite); return true; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }
}
