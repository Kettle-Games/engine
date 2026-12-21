using System.Diagnostics;
using System.Text.Json;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Milestone 10's iPhone proof, on a Mac: Meadow built for the iOS simulator, installed on a simulated
/// iPhone, run headless for 60 frames and its picture read back.</summary>
static class AppleChecks
{
    [Check("ios-simulator", Slow = true, Order = 13)]
    static void IosSimulator()
    {
        if (!OperatingSystem.IsMacOS()) throw new SkipCheck("needs a Mac with Xcode");
        // the first simctl call of a fresh machine starts CoreSimulator, which can take minutes
        var (code, list) = Tool("xcrun", 600, "simctl", "list", "devices", "available", "-j");
        if (code != 0) throw new SkipCheck("no iOS simulator (xcrun simctl): " + list.Trim());
        var (wl, workloads) = Tool("dotnet", 120, "workload", "list");
        if (wl != 0 || !workloads.Split('\n').Any(l => l.TrimStart().StartsWith("ios ", StringComparison.Ordinal)))
            throw new SkipCheck("the .NET iOS workload isn't installed (dotnet workload install ios)");

        // a simulated iPhone, from the newest iOS runtime the Mac has
        string udid = null, device = null;
        using (var doc = JsonDocument.Parse(list))
            foreach (var rt in doc.RootElement.GetProperty("devices").EnumerateObject().Where(r => r.Name.Contains("iOS")).OrderByDescending(r => r.Name, StringComparer.Ordinal))
            {
                var phone = rt.Value.EnumerateArray().FirstOrDefault(d => d.GetProperty("name").GetString()!.StartsWith("iPhone", StringComparison.Ordinal));
                if (phone.ValueKind != JsonValueKind.Object) continue;
                udid = phone.GetProperty("udid").GetString();
                device = $"{phone.GetProperty("name").GetString()} ({rt.Name[(rt.Name.LastIndexOf('.') + 1)..]})";
                break;
            }
        if (udid == null) throw new SkipCheck("no simulated iPhone available");

        // .NET for iOS wants a given Xcode, which may not be the Mac's default: use the newest installed
        var xcodes = Directory.EnumerateDirectories("/Applications", "Xcode*.app")
            .Select(x => (path: x, version: Version.TryParse(PlistString(Path.Combine(x, "Contents", "version.plist"), "CFBundleShortVersionString") ?? "", out var v) ? v : new Version(0, 0)))
            .OrderByDescending(x => x.version).ToList();
        string xcodeList = string.Join(", ", xcodes.Select(x => $"{Path.GetFileName(x.path)} {x.version}"));
        if (Environment.GetEnvironmentVariable("KETTLE_XCODE") is not { Length: > 0 } && xcodes.Count > 0)
            Environment.SetEnvironmentVariable("KETTLE_XCODE", xcodes[0].path);

        var meadow = Project.Load(Paths.Of("games/Meadow"));
        string root = Paths.Scratch("ios");
        Builder.Result r;
        try { r = Builder.Build(meadow, "ios", Path.Combine(root, "ios"), pack: true, simulator: true); }
        catch (InvalidOperationException e) when (e.Message.Contains("requires Xcode"))
        { throw new InvalidOperationException($"{e.Message}\nXcodes on this Mac: {xcodeList}"); }
        string app = Path.GetDirectoryName(r.Player)!;
        Expect.Equal("Meadow.app", Path.GetFileName(app), "the app is named after the game");
        Expect.That(File.Exists(Path.Combine(app, "Info.plist")) && Directory.Exists(Path.Combine(app, "content")) && File.Exists(Path.Combine(app, "build.json")),
            "the app holds Info.plist, build.json and the game's content");
        Expect.That(Directory.EnumerateFiles(Path.Combine(app, "content", "shaders"), "*.msl").Count() >= 6, "Metal shaders cooked into the app");
        Expect.That(r.Archive != null && r.Archive.EndsWith("Meadow-ios-simulator.zip"), "packed: " + r.Archive);
        string id = PlistString(Path.Combine(app, "Info.plist"), "CFBundleIdentifier") ?? "games.kettle.meadow";

        Tool("xcrun", 300, "simctl", "boot", udid);   // fails harmlessly when already booted
        var (booted, bootText) = Tool("xcrun", 600, "simctl", "bootstatus", udid, "-b");
        Expect.Equal(0, booted, "the simulator boots\n" + bootText);
        try
        {
            var (installed, installText) = Tool("xcrun", 300, "simctl", "install", udid, app);
            Expect.Equal(0, installed, "installed on " + device + "\n" + installText);
            // the simulator can register a fresh install a moment after install returns: ask again for up to 30 s
            var (cc, container) = Tool("xcrun", 60, "simctl", "get_app_container", udid, id, "data");
            for (int tries = 1; cc != 0 && tries < 10; tries++)
            {
                Thread.Sleep(3000);
                (cc, container) = Tool("xcrun", 60, "simctl", "get_app_container", udid, id, "data");
            }
            Expect.Equal(0, cc, "the app's data folder\n" + container);
            string shot = Path.Combine(container.Trim(), "Documents", "meadow.png");
            Directory.CreateDirectory(Path.GetDirectoryName(shot)!);
            // simctl hands back as soon as the app starts; the player's log and picture land in its container
            string log = Path.Combine(container.Trim(), "Library", "Application Support", "Meadow", "player.log");
            string output = Play(udid, id, log, "--frames", "60", "--shot", shot, "--size", "640x360");
            Expect.That(output.Contains("Meadow on ios"), $"the player started on iOS (its log: {log})\n{output}");
            Expect.That(output.Contains("arguments: --frames 60"), $"the launch arguments reached the player\n{output}");
            Expect.That(output.Contains("Meadow loaded with"), $"it loaded the game from the app\n{output}");
            // with natives/jolt's iOS package in its feed (CI packs it first) the player must simulate; without it, a note
            bool jolt = File.Exists(Path.Combine(Paths.Engine, "natives", "jolt", "out", "feed", "Kettle.Jolt.Native.iOS.1.4.0.nupkg"));
            if (jolt) Expect.That(!output.Contains("not yet: physics"), $"physics runs on iOS (Kettle.Jolt.Native.iOS is in the feed)\n{output}");
            string physics = jolt ? "; physics on Jolt" : "; physics waits for natives/jolt's iOS package (not in out/feed)";
            if (output.Contains("no GPU device"))
            {
                // SDL's Metal back end asks for GPU features a simulator on a virtual Mac (CI) doesn't have; on a Mac's
                // own simulator or a phone it has them. The game still plays: run it without a picture.
                string why = output.Split('\n').First(l => l.Contains("no GPU device")).Trim();
                output = Play(udid, id, log, "--frames", "60");
                Expect.That(output.Contains("60 frames in"), $"it played 60 frames without a GPU\n{output}");
                Note.Add($"Meadow played 60 frames on {device}; no picture: {why}{physics}");
                return;
            }
            Expect.That(File.Exists(shot), $"it drew a picture\n{output}");
            string copy = Path.Combine(root, "meadow-ios-simulator.png");
            File.Copy(shot, copy, true);
            var img = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(copy), StbImageSharp.ColorComponents.RedGreenBlue);
            (int R, int G, int B) Px(int x, int y) { int i = (y * img.Width + x) * 3; return (img.Data[i], img.Data[i + 1], img.Data[i + 2]); }
            var sky = Px(img.Width / 2, img.Height / 12);
            var ground = Px(img.Width / 2, img.Height * 11 / 12);
            Expect.That(sky.B > sky.R && sky.B > 100, $"sky at the top: {sky}");
            Expect.That(ground.G > ground.B && ground.G > 60, $"meadow at the bottom: {ground}");
            Note.Add($"Meadow on {device} through Metal: {img.Width}x{img.Height}, {new FileInfo(r.Archive).Length / 1024} KB zipped{physics}");
        }
        finally { Tool("xcrun", 120, "simctl", "shutdown", udid); }
    }

    /// <summary>Launches the installed player with <paramref name="args"/> and waits (up to 5 minutes) for its log to
    /// say it finished, failed or crashed; returns the log, with the simulator's view added when it didn't finish.</summary>
    static string Play(string udid, string id, string log, params string[] args)
    {
        if (File.Exists(log)) File.Delete(log);
        var (ran, launched) = Tool("xcrun", 300, new[] { "simctl", "launch", "--terminate-running-process", udid, id }.Concat(args).ToArray());
        Expect.Equal(0, ran, "launched\n" + launched);
        var launchedAt = DateTime.UtcNow.AddSeconds(-30);
        var waited = Stopwatch.StartNew();
        string output = "";
        while (waited.Elapsed.TotalSeconds < 300)
        {
            output = File.Exists(log) ? ReadShared(log) : "";
            if (output.Contains(" frames in ") || output.Contains("error:") || output.Contains("crashed:") || Crashed(launchedAt)) break;
            Thread.Sleep(1000);
        }
        Thread.Sleep(1000);   // the last lines (the picture is written before "frames in")
        if (File.Exists(log)) output = ReadShared(log);
        if (!output.Contains(" frames in ") && !output.Contains("no GPU device")) output += $"\n(after {waited.Elapsed.TotalSeconds:F0} s)\n" + Diagnose(udid);
        return output;
    }

    /// <summary>What the simulator saw of the player: its system log lines and its newest crash report.</summary>
    static string Diagnose(string udid)
    {
        var (_, lines) = Tool("xcrun", 120, "simctl", "spawn", udid, "log", "show", "--style", "compact", "--last", "15m",
            "--predicate", "process == \"kettle-player\" OR eventMessage CONTAINS \"kettle-player\"");
        var tail = lines.Split('\n').Where(l => l.Length > 0).TakeLast(80);
        string reports = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "DiagnosticReports");
        string crash = Directory.Exists(reports)
            ? Directory.EnumerateFiles(reports, "kettle-player*").OrderByDescending(File.GetLastWriteTimeUtc).FirstOrDefault() : null;
        string report = crash == null ? "no crash report" : crash + ":\n" + string.Join("\n", File.ReadLines(crash).Take(120));
        return "simulator log:\n" + string.Join("\n", tail) + "\n" + report;
    }

    static string Reports => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "Logs", "DiagnosticReports");

    static bool Crashed(DateTime since) => Directory.Exists(Reports) && Directory.EnumerateFiles(Reports, "kettle-player*").Any(f => File.GetLastWriteTimeUtc(f) > since);

    static string ReadShared(string path)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return new StreamReader(f).ReadToEnd();
    }

    static string PlistString(string plist, string key)
    {
        var (code, text) = Tool("/usr/libexec/PlistBuddy", 30, "-c", "Print :" + key, plist);
        return code == 0 ? text.Trim() : null;
    }

    internal static (int code, string output) Tool(string exe, int seconds, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        Process p;
        try { p = Process.Start(psi)!; }
        catch (System.ComponentModel.Win32Exception e) { return (-1, e.Message); }
        using (p)
        {
            var err = p.StandardError.ReadToEndAsync();
            var o = p.StandardOutput.ReadToEndAsync();
            if (!p.WaitForExit(seconds * 1000)) { p.Kill(true); return (-1, $"{exe} {string.Join(' ', args)}: no answer in {seconds} s\n{o.Result}{err.Result}"); }
            return (p.ExitCode, o.Result + err.Result);
        }
    }
}
