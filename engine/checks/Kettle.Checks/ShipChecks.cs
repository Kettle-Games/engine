using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Milestone 9: a built game runs from a clean folder. The archive build-two-targets packed is unpacked into
/// a fresh folder (with a space in its path), made read-only, and run from elsewhere with a bare environment: no
/// .NET, no engine, no project, a home folder of its own. It must play, draw, keep its log in the per-user folder,
/// leave its own folder untouched, and ask the system only for what a clean Windows or a Steam Deck has.</summary>
static class ShipChecks
{
    [Check("binary-needs", Order = 12)]
    static void BinaryNeeds()
    {
        // the native libraries Kettle ships, read from their NuGet packages (every OS's copy is in each package)
        string nuget = Environment.GetEnvironmentVariable("NUGET_PACKAGES") is { Length: > 0 } n ? n
            : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), ".nuget", "packages");
        string Find(string package, string rid, string file)
        {
            string dir = Path.Combine(nuget, package);
            if (!Directory.Exists(dir)) throw new SkipCheck("no NuGet cache at " + nuget);
            return Directory.EnumerateFiles(dir, file, SearchOption.AllDirectories)
                .Where(f => f.Replace('\\', '/').Contains($"/runtimes/{rid}/native/")).OrderDescending(StringComparer.Ordinal).FirstOrDefault()
                ?? throw new SkipCheck($"{package} has no {rid}/{file}");
        }
        var sdlWin = Binaries.Read(Find("ppy.sdl3-cs", "win-x64", "SDL3.dll"));
        Expect.That(sdlWin.Libraries.Contains("KERNEL32.dll") && sdlWin.Libraries.Contains("HID.DLL"), "SDL3.dll imports: " + string.Join(", ", sdlWin.Libraries));
        var joltWin = Binaries.Read(Find("joltphysics.native", "win-x64", "joltc.dll"));
        foreach (var lib in sdlWin.Libraries.Concat(joltWin.Libraries))
            Expect.That(Binaries.IsSystem(lib, windows: true), $"{lib} (needed by SDL3.dll or joltc.dll) is part of Windows");
        var sdlLinux = Binaries.Read(Find("ppy.sdl3-cs", "linux-x64", "libSDL3.so"));
        var joltLinux = Binaries.Read(Find("joltphysics.native", "linux-x64", "libjoltc.so"));
        Expect.That(joltLinux.Libraries.Contains("libstdc++.so.6"), "libjoltc.so needs: " + string.Join(", ", joltLinux.Libraries));
        Expect.That(sdlLinux.Glibc != null && joltLinux.Glibc != null, "glibc versions read");
        foreach (var lib in sdlLinux.Libraries.Concat(joltLinux.Libraries))
            Expect.That(Binaries.IsSystem(lib, windows: false), $"{lib} (needed by libSDL3.so or libjoltc.so) is part of Linux");
        // macOS: system libraries by path, everything else beside the program
        var sdlMac = Binaries.Read(Find("ppy.sdl3-cs", "osx-arm64", "libSDL3.dylib"));
        var joltMac = Binaries.Read(Find("joltphysics.native", "osx", "libjoltc.dylib"));
        Expect.That(sdlMac.Libraries.Any(l => l.Contains("Metal.framework")), "libSDL3.dylib links Metal: " + string.Join(", ", sdlMac.Libraries));
        foreach (var lib in sdlMac.Libraries.Concat(joltMac.Libraries).Where(l => !l.StartsWith('@')))
            Expect.That(Binaries.IsSystem(lib, windows: false), $"{lib} (needed by libSDL3.dylib or libjoltc.dylib) is part of macOS");
        Expect.That(!Binaries.IsSystem("@rpath/libSDL3.dylib", false) && !Binaries.IsSystem("/opt/homebrew/lib/libfoo.dylib", false), "an @rpath or Homebrew library isn't the system's");
        // what a clean machine lacks
        foreach (var lib in new[] { "vcruntime140.dll", "MSVCP140.dll", "VCRUNTIME140_1.dll", "libSDL3.so", "libvulkan.so.1" })
            Expect.That(!Binaries.IsSystem(lib, lib.EndsWith(".dll")), lib + " isn't counted as the system's");
        Expect.That(Binaries.IsSystem("ncrypt.dll", true), "ncrypt.dll (.NET's cryptography) is part of Windows");
        // a game's managed plugin (Bards' Newtonsoft.Json, MeltySynth) imports mscoree.dll: IL, not a native need
        string plugin = typeof(Binaries).Assembly.Location;
        Expect.That(Binaries.Read(plugin).Managed && !sdlWin.Managed, "a .NET assembly is told from native code");
        string folder = Paths.Scratch("ship-managed-plugin");
        File.Copy(plugin, Path.Combine(folder, "Plugin.dll"), overwrite: true);
        var (managedProblems, _, _) = Binaries.CheckFolder(folder, windows: true);
        Expect.That(managedProblems.Count == 0, "a managed plugin in a Windows folder: " + string.Join("; ", managedProblems));
        Expect.Equal("Meadow", Builder.ProgramName("Meadow"), "program name");
        Expect.Equal("My-Game-2", Builder.ProgramName("My Game: 2"), "program name");
        Expect.Equal("kettle-player", Builder.ProgramName("???"), "program name");
        Note.Add($"SDL3 needs glibc {sdlLinux.Glibc}, Jolt {joltLinux.Glibc}; Windows: {sdlWin.Libraries.Count + joltWin.Libraries.Count} system DLLs, no C++ runtime; macOS: {sdlMac.Libraries.Count + joltMac.Libraries.Count} system libraries");
    }

    [Check("ship-clean-folder", Slow = true, Order = 12)]
    static void ShipCleanFolder()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "build");
        var archives = Directory.Exists(root)
            ? Directory.EnumerateFiles(root, "Meadow-*").Where(f => f.EndsWith(".zip") || f.EndsWith(".tar.gz")).Order(StringComparer.Ordinal).ToList()
            : new List<string>();
        if (archives.Count == 0) throw new SkipCheck("needs build-two-targets first");
        using var budget = JsonDocument.Parse(File.ReadAllText(Paths.Of("hosts/Player/module.json")));
        var maxGlibc = Version.Parse(budget.RootElement.GetProperty("budget").GetProperty("glibc").GetString()!);
        bool windows = OperatingSystem.IsWindows();
        foreach (string archive in archives)
        {
            string target = Path.GetFileName(archive)["Meadow-".Length..].Replace(".tar.gz", "").Replace(".zip", "");
            // the same folder packs to the same bytes
            string before = Hash(archive);
            Builder.Pack(Path.Combine(root, target), "Meadow", Targets.Default(target));
            Expect.Equal(before, Hash(archive), target + ": packing twice gives the same archive");

            string clean = Paths.Scratch("clean folder " + target);
            if (archive.EndsWith(".zip")) ZipFile.ExtractToDirectory(archive, clean);
            else
            {
                using var file = File.OpenRead(archive);
                using var gz = new GZipStream(file, CompressionMode.Decompress);
                TarFile.ExtractToDirectory(gz, clean, overwriteFiles: false);
            }
            bool app = Targets.Default(target).Packaging == "app";
            Expect.Equal(app ? "Meadow.app" : "Meadow", string.Join(",", Directory.GetFileSystemEntries(clean).Select(Path.GetFileName)), target + ": the archive holds one folder named after the game");
            string game = Path.Combine(clean, app ? "Meadow.app" : "Meadow");
            string unpacked = app ? clean : game;   // what the build's own folder held
            string exe = Builder.PlayerOf(unpacked);
            Expect.That(exe != null && File.Exists(exe), $"{target}: the program build.json names is in the archive");
            if (app)
            {
                Expect.That(File.Exists(Path.Combine(game, "Contents", "Info.plist")) && Directory.Exists(Path.Combine(game, "Contents", "Resources", "content")),
                    target + ": a Mac app: Info.plist, the game in Contents/Resources");
                Expect.Equal(Path.Combine(game, "Contents", "MacOS", "Meadow"), exe, target + ": the program in Contents/MacOS");
            }
            if (!windows) Expect.That((File.GetUnixFileMode(exe) & UnixFileMode.UserExecute) != 0, target + ": the program keeps its execute bit");
            var shipped = Directory.EnumerateFiles(game, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(game, f).Replace('\\', '/')).ToList();
            static bool Symbols(string f) => f.EndsWith(".pdb") || f.EndsWith(".dbg") || f.Contains(".dSYM/");
            Expect.That(!shipped.Any(Symbols), target + ": no debug symbols ship: " + string.Join(", ", shipped.Where(Symbols)));
            Expect.That(!shipped.Any(f => f.Contains("Kettle.Kernel") || f.Contains("Kettle.Pipeline")), target + ": no editor code ships");
            Expect.That(Directory.Exists(Path.Combine(root, target + ".symbols")), target + ": symbols kept beside the build");

            using var build = JsonDocument.Parse(File.ReadAllText(Builder.BuildJsonOf(unpacked)));
            var b = build.RootElement;
            if (b.TryGetProperty("glibc", out var g))
                Expect.That(Version.Parse(g.GetString()!) <= maxGlibc, $"{target}: needs glibc {g.GetString()}, over its {maxGlibc} budget (SteamOS, Ubuntu 22.04)");
            var system = b.GetProperty("system").EnumerateArray().Select(x => x.GetString()!).ToList();
            foreach (var lib in system) Expect.That(Binaries.IsSystem(lib, windows), $"{target}: asks the system for {lib}");
            if (target == "steamdeck")
            {
                Expect.Equal("fullscreen", b.GetProperty("window").GetString(), "steamdeck window");
                Expect.Equal("1280x800", b.GetProperty("resolution").GetString(), "steamdeck resolution");
            }

            // a read-only install, run from another folder with a bare environment and a home of its own
            string home = Paths.Scratch("clean home " + target);
            var files = Snapshot(game);
            SetReadOnly(game, true);
            try
            {
                string shot = Path.Combine(home, "shot.png");
                var (code, text) = RunBare(exe, home, "--frames", "30", "--shot", shot, "--size", "320x180");
                bool gpu = !text.Contains("no GPU device");
                if (gpu) Expect.That(code == 0 && File.Exists(shot), $"{target}: plays and draws from a clean folder (exit {code})\n{text}");
                else
                {
                    Note.Add(target + ": no GPU here, ran without a picture");
                    (code, text) = RunBare(exe, home, "--frames", "30");
                    Expect.Equal(0, code, $"{target}: plays from a clean folder\n{text}");
                }
                Expect.That(text.Contains("Meadow on "), $"{target}: loaded the game from its content folder\n{text}");
                string data = windows ? Path.Combine(home, "AppData", "Local", "Meadow")
                    : OperatingSystem.IsMacOS() ? Path.Combine(home, "Library", "Application Support", "Meadow") : Path.Combine(home, ".local", "share", "Meadow");
                string log = Path.Combine(data, "player.log");
                Expect.That(File.Exists(log) && File.ReadAllText(log).Contains("startup:"), $"{target}: the log is in the per-user folder ({log})");
                var (code2, text2) = RunBare(exe, home, "--frames", "1");
                Expect.Equal(0, code2, $"{target}: second run\n{text2}");
                Expect.That(File.Exists(Path.Combine(data, "player-prev.log")), target + ": the last run's log is kept");
                Expect.That(Snapshot(game).SequenceEqual(files), target + ": the game's folder is unchanged after playing");
                if (gpu) Note.Add($"{target}: {new FileInfo(archive).Length / 1024} KB archive, {shipped.Count} files, plays read-only from \"{Path.GetFileName(clean)}\"; asks the system for {string.Join(", ", system)}{(b.TryGetProperty("glibc", out var gv) ? " (glibc " + gv.GetString() + ")" : "")}");
            }
            finally { SetReadOnly(game, false); }
        }
    }

    /// <summary>Runs the program as a player's machine would: from their home folder, with nothing of the developer's
    /// environment (no .NET, no KETTLE_* settings, no SDK on the path).</summary>
    static (int code, string output) RunBare(string exe, string home, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, WorkingDirectory = home, UseShellExecute = false };
        foreach (var a in args) psi.ArgumentList.Add(a);
        var keep = new Dictionary<string, string>();
        foreach (var key in psi.Environment.Keys.ToList())
        {
            // graphics driver settings are the machine's, not the developer's
            if (key.StartsWith("VK_") || key.StartsWith("MESA_") || key.StartsWith("LIBGL_") || key is "SystemRoot" or "windir" or "SystemDrive" or "NUMBER_OF_PROCESSORS" or "PROCESSOR_ARCHITECTURE")
                keep[key] = psi.Environment[key];
        }
        psi.Environment.Clear();
        foreach (var (k, v) in keep) psi.Environment[k] = v;
        if (OperatingSystem.IsWindows())
        {
            string sys = keep.GetValueOrDefault("SystemRoot") ?? @"C:\Windows";
            psi.Environment["PATH"] = Path.Combine(sys, "System32") + ";" + sys;
            psi.Environment["USERPROFILE"] = home;
            psi.Environment["LOCALAPPDATA"] = Path.Combine(home, "AppData", "Local");
            psi.Environment["APPDATA"] = Path.Combine(home, "AppData", "Roaming");
            psi.Environment["TEMP"] = psi.Environment["TMP"] = home;
        }
        else
        {
            psi.Environment["PATH"] = "/usr/bin:/bin";
            psi.Environment["HOME"] = home;
        }
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string o = p.StandardOutput.ReadToEnd();
        if (!p.WaitForExit(120_000)) { p.Kill(true); throw new TimeoutException(exe + " didn't finish"); }
        return (p.ExitCode, o + err.Result);
    }

    static List<string> Snapshot(string folder) => Directory.EnumerateFileSystemEntries(folder, "*", SearchOption.AllDirectories)
        .Order(StringComparer.Ordinal).Select(f => Path.GetRelativePath(folder, f) + " " + (File.Exists(f) ? Hash(f) : "dir")).ToList();

    static string Hash(string file) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(file)));

    /// <summary>Linux: no write bit anywhere in the folder. Windows: every file read-only (folders there can't be).</summary>
    static void SetReadOnly(string folder, bool on)
    {
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories))
        {
            if (OperatingSystem.IsWindows()) File.SetAttributes(f, on ? File.GetAttributes(f) | FileAttributes.ReadOnly : File.GetAttributes(f) & ~FileAttributes.ReadOnly);
            else File.SetUnixFileMode(f, on ? File.GetUnixFileMode(f) & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite) : File.GetUnixFileMode(f) | UnixFileMode.UserWrite);
        }
        if (OperatingSystem.IsWindows()) return;
        var dirs = Directory.EnumerateDirectories(folder, "*", SearchOption.AllDirectories).Prepend(folder).ToList();
        if (on) dirs.Reverse();
        foreach (var d in dirs)
            File.SetUnixFileMode(d, on ? File.GetUnixFileMode(d) & ~(UnixFileMode.UserWrite | UnixFileMode.GroupWrite | UnixFileMode.OtherWrite) : File.GetUnixFileMode(d) | UnixFileMode.UserWrite);
    }
}
