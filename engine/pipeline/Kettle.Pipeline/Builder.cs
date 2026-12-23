using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Kettle.Pipeline;

/// <summary>Builds a project for one target: cooks its content into the target's formats (through the content cache)
/// and publishes <c>kettle-player</c> for the target's runtime, ahead of time, with the game's scripts compiled in.</summary>
public static class Builder
{
    public const string CookerVersion = "copy-1";

    public sealed class Result
    {
        public TargetProfile Target;
        public string Output;
        /// <summary>Steam's library shipped beside the program (its file name), and the content builder's folder the
        /// build was laid out in (with <c>steam</c>).</summary>
        public string SteamLibrary, SteamContent;
        /// <summary>The shipped program (named after the game) and, beside the output, its debug symbols.</summary>
        public string Player, Symbols;
        /// <summary>The .tar.gz (Linux) or .zip (Windows) of the output, when packed.</summary>
        public string Archive;
        /// <summary>What the folder asks of the system: libraries, and the newest glibc (Linux).</summary>
        public SortedSet<string> SystemLibraries = new();
        public Version Glibc;
        public int Files, CacheHits, CacheMisses;
        /// <summary>The game's list and array types kept for ahead-of-time code, and those no file can name (a private
        /// nested type's list: made by reflection, it fails in the player).</summary>
        public int KeptTypes, UnkeptTypes;
        public bool Aot;
        public TimeSpan Time;
    }

    /// <summary>The engine folder (the one holding Kettle.slnx): KETTLE_ENGINE, else up from this program.</summary>
    public static string EngineRoot()
    {
        string env = Environment.GetEnvironmentVariable("KETTLE_ENGINE");
        if (!string.IsNullOrEmpty(env)) return Path.GetFullPath(env);
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "Kettle.slnx"))) return d.FullName;
        throw new InvalidOperationException("can't find the engine folder (Kettle.slnx); set KETTLE_ENGINE");
    }

    /// <summary>Folders of a project that are never content.</summary>
    static readonly string[] NotContent = { "build", ".kettle", "checks", "bin", "obj", ".git", ".github" };

    /// <summary>A file at the project's root that is the repository's, not the game's (a game kept in its own git
    /// repository has these beside its content).</summary>
    static bool RepositoryFile(string rel) => rel is ".gitignore" or ".gitattributes" or ".gitmodules";

    /// <summary>The program's file name: the project's name with characters a file system or shell trips on replaced.</summary>
    public static string ProgramName(string project)
    {
        var sb = new StringBuilder();
        foreach (char c in project ?? "")
        {
            char k = char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '-';
            if (k != '-' || sb.Length == 0 || sb[^1] != '-') sb.Append(k);
        }
        string name = sb.ToString().Trim('-', '.');
        return name.Length == 0 ? "kettle-player" : name;
    }

    /// <param name="simulator">ios only: build for the iOS simulator on this Mac instead of a device.</param>
    /// <param name="steam">also lay the build out for Steam's content builder (<see cref="Steam.Lay"/>).</param>
    public static Result Build(Project project, string targetName, string output, bool publishPlayer = true, bool pack = false, bool simulator = false, bool steam = false)
    {
        var sw = Stopwatch.StartNew();
        var target = Targets.Resolve(targetName, project);
        if (!target.Ready) throw new InvalidOperationException($"target {target.Name}: not buildable yet (its milestone hasn't come)");
        if (Array.IndexOf(target.BuildOn, Targets.HostOs) < 0)
            throw new InvalidOperationException($"target {target.Name}: builds on {string.Join(" or ", target.BuildOn)} (this is {Targets.HostOs}); CI has a runner for it");
        output = Path.GetFullPath(output).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
        if (Directory.Exists(output)) Directory.Delete(output, true);
        string symbols = output + ".symbols";
        if (Directory.Exists(symbols)) Directory.Delete(symbols, true);
        // a Mac app is a bundle: the program and its libraries in Contents/MacOS, the game's files in Contents/Resources
        bool app = target.Packaging == "app";
        // an iOS app is made by the iOS SDK from a staging folder: the game's files go in at the bundle's top
        bool ios = target.Packaging == "ipa";
        if (simulator && !ios) throw new ArgumentException($"target {target.Name}: --simulator is for ios");
        if (steam) Steam.CanLay(project, target);   // before the long part: no app id, or no depot, fails now
        // an Android app is made by the Android SDK too: the game's files go in its assets, listed in files.txt
        bool apk = target.Packaging == "apk";
        string bundle = app ? Path.Combine(output, ProgramName(project.Name) + ".app") : null;
        string home = app ? Path.Combine(bundle, "Contents", "MacOS") : output;
        string resources = app ? Path.Combine(bundle, "Contents", "Resources") : ios || apk ? output + ".bundle" : output;
        if ((ios || apk) && Directory.Exists(resources)) Directory.Delete(resources, true);
        string content = Path.Combine(resources, "content");
        Directory.CreateDirectory(content);
        Directory.CreateDirectory(home);

        var result = new Result { Target = target, Output = output };
        var cache = new ContentCache(Path.Combine(project.Root, ".kettle", "cache"));
        var manifest = new StringBuilder();
        string scripts = project.Scripts == null ? null : project.PathOf(project.Scripts);
        string plugins = project.PluginFiles().Count > 0 ? project.PathOf(project.Plugins) : null;
        string keep = null;
        if (publishPlayer && scripts != null && Directory.Exists(scripts))
        {
            // the game's list and array types, kept for ahead-of-time code (see AotKeep)
            keep = Path.Combine(project.Root, ".kettle", "build", target.Name, "aot-keep.g.cs");
            int kept = AotKeep.Write(scripts, target.Defines, project.PluginFiles(), keep, out int unreachable);
            result.KeptTypes = kept; result.UnkeptTypes = unreachable;
            Log.Info($"ahead of time: {kept} list and array type(s) of the game's kept{(unreachable > 0 ? $", {unreachable} not (private nested types: lists of them can't be made from a file)" : "")}");
        }
        foreach (string file in Directory.EnumerateFiles(project.Root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string rel = Path.GetRelativePath(project.Root, file).Replace('\\', '/');
            string top = rel.Split('/')[0];
            if (Array.IndexOf(NotContent, top) >= 0 || RepositoryFile(rel)) continue;
            if (scripts != null && file.StartsWith(scripts + Path.DirectorySeparatorChar, StringComparison.Ordinal)) continue; // compiled in, not shipped
            if (project.SteamLibraries.Values.Any(l => l.Replace('\\', '/') == rel)) continue;   // beside the program, not content
            byte[] src = File.ReadAllBytes(file);
            string settings = Cookers.Settings(rel, target);
            string key = ContentCache.Key(src, settings, CookerVersion);
            string cooked = cache.GetOrCook(target.Name, key, () => Cookers.Cook(rel, src, target));
            string dst = Path.Combine(content, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(dst)!);
            File.Copy(cooked, dst, overwrite: true);
            manifest.Append("    {\"path\": ").Append(JsonSerializer.Serialize(rel)).Append(", \"hash\": \"").Append(key).Append("\"},\n");
            result.Files++;
        }
        // the engine's shaders, compiled for the target's GPU (the player never compiles a shader)
        var bytecode = target.Shaders switch { "spirv" => Kettle.Platform.ShaderBytecode.Spirv, "dxil" => Kettle.Platform.ShaderBytecode.Dxil, "msl" => Kettle.Platform.ShaderBytecode.Msl, _ => (Kettle.Platform.ShaderBytecode?)null };
        if (bytecode is { } bc)
        {
            int n = Shaders.ShaderCompiler.CookAll(EngineRoot(), bc, cache, Path.Combine(content, "shaders"), project.Root);
            foreach (var f in Directory.EnumerateFiles(Path.Combine(content, "shaders")).Order(StringComparer.Ordinal))
                manifest.Append("    {\"path\": ").Append(JsonSerializer.Serialize("shaders/" + Path.GetFileName(f))).Append(", \"hash\": \"engine\"},\n");
            result.Files += n;
        }
        result.CacheHits = cache.Hits; result.CacheMisses = cache.Misses;

        if (ios || apk)
        {
            // the bundled build.json carries what the player reads (window, resolution); the full one sits beside the app.
            // On Android it also tells one build from the next (the app copies its files out again when it changes).
            File.WriteAllText(Path.Combine(resources, "build.json"),
                $"{{\n  \"kettle\": \"build\",\n  \"version\": 1,\n  \"project\": {JsonSerializer.Serialize(project.Name)},\n  \"target\": \"{target.Name}\",\n" +
                $"  \"resolution\": \"{target.Resolution}\",\n  \"window\": \"{target.Window}\",\n  \"made\": \"{DateTime.UtcNow:O}\"\n}}\n");
        }
        if (apk)
        {
            File.WriteAllText(Path.Combine(resources, "files.txt"), string.Join("\n",
                Directory.EnumerateFiles(content, "*", SearchOption.AllDirectories)
                    .Select(f => Path.GetRelativePath(resources, f).Replace('\\', '/')).Order(StringComparer.Ordinal)) + "\n");
            if (publishPlayer)
            {
                result.Aot = true;
                result.Player = PublishAndroid(target, scripts, keep, plugins, resources, output, project);
                result.Symbols = null;
            }
            Directory.Delete(resources, true);
            resources = output;
        }
        else if (ios)
        {
            if (publishPlayer)
            {
                result.Aot = true;
                string made = PublishIos(target, scripts, keep, plugins, resources, output, project, simulator);
                string named = Path.Combine(output, ProgramName(project.Name) + ".app");
                if (made != named) Directory.Move(made, named);
                result.Player = Path.Combine(named, BundleExecutable(named) ?? "kettle-player");
                if (!File.Exists(result.Player))
                    throw new InvalidOperationException($"the iOS app has no {Path.GetFileName(result.Player)}: {named} holds " +
                        string.Join(", ", Directory.EnumerateFileSystemEntries(named).Select(Path.GetFileName).Order(StringComparer.Ordinal)));
                Directory.CreateDirectory(symbols);
                foreach (string d in Directory.EnumerateDirectories(output, "*.dSYM").ToList()) Directory.Move(d, Path.Combine(symbols, Path.GetFileName(d)));
                result.Symbols = symbols;
                var (problems, system, _) = Binaries.CheckFolder(named, windows: false);
                if (problems.Count > 0) throw new InvalidOperationException($"target {target.Name}: the app wouldn't run on a device:\n  " + string.Join("\n  ", problems));
                result.SystemLibraries = system;
            }
            Directory.Delete(resources, true);
            resources = output;
        }
        else if (publishPlayer)
        {
            result.Aot = true;
            Publish(target, scripts, keep, plugins, home);
            SteamLibrary(project, target, home, result, steam);
            bool windows = target.Rid.StartsWith("win", StringComparison.Ordinal);
            string ext = windows ? ".exe" : "";
            string published = Path.Combine(home, "kettle-player" + ext);
            if (!File.Exists(published)) throw new InvalidOperationException("publish made no " + published);
            string exe = Path.Combine(home, ProgramName(project.Name) + ext);
            if (exe != published) File.Move(published, exe, overwrite: true);
            result.Player = exe;
            // debug symbols don't ship: they go beside the folder, kept for reading crash reports
            Directory.CreateDirectory(symbols);
            foreach (string f in Directory.EnumerateFiles(home).Where(f => f.EndsWith(".pdb", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".dbg", StringComparison.Ordinal)).ToList())
                File.Move(f, Path.Combine(symbols, Path.GetFileName(f)), overwrite: true); // the program's debug link names kettle-player.dbg
            foreach (string d in Directory.EnumerateDirectories(home, "*.dSYM").ToList())
                Directory.Move(d, Path.Combine(symbols, Path.GetFileName(d))); // macOS keeps symbols in a folder
            result.Symbols = symbols;
            if (app) MacBundle(bundle, ProgramName(project.Name), target, project);
            var (problems, system, glibc) = Binaries.CheckFolder(output, windows);
            if (problems.Count > 0) throw new InvalidOperationException($"target {target.Name}: the folder wouldn't run on a clean machine:\n  " + string.Join("\n  ", problems));
            result.SystemLibraries = system;
            result.Glibc = glibc;
        }

        string files = manifest.Length > 2 ? manifest.ToString(0, manifest.Length - 2) + "\n" : "";
        File.WriteAllText(Path.Combine(resources, "build.json"),
            "{\n  \"kettle\": \"build\",\n  \"version\": 1,\n" +
            $"  \"project\": {JsonSerializer.Serialize(project.Name)},\n  \"target\": \"{target.Name}\",\n  \"engine\": \"{KettleInfo.Version}\",\n" +
            $"  \"graphics\": \"{target.Graphics}\", \"shaders\": \"{target.Shaders}\", \"textures\": \"{target.Textures}\", \"quality\": \"{target.Quality}\", \"resolution\": \"{target.Resolution}\",\n" +
            $"  \"window\": \"{target.Window}\",\n" +
            (project.SteamAppId != null && Steam.Ships(target) ? $"  \"steamAppId\": \"{project.SteamAppId}\",\n" : "") +
            (result.Player != null ? $"  \"player\": {JsonSerializer.Serialize(Path.GetRelativePath(output, result.Player).Replace('\\', '/'))},\n" : "") +
            (result.Aot ? $"  \"system\": [{string.Join(", ", result.SystemLibraries.Select(l => "\"" + l + "\""))}]," + (result.Glibc != null ? $" \"glibc\": \"{result.Glibc}\"," : "") + "\n" : "") +
            $"  \"aot\": {(result.Aot ? "true" : "false")},\n  \"files\": [\n{files}  ]\n}}\n");
        // an APK is already one signed archive: it ships as it is, beside the folder like other targets' archives
        if (pack && apk && result.Player != null)
        {
            result.Archive = Path.Combine(Path.GetDirectoryName(output)!, $"{ProgramName(project.Name)}-{target.Name}.apk");
            File.Copy(result.Player, result.Archive, true);
        }
        else if (pack) result.Archive = Pack(output, ProgramName(project.Name), target, simulator);
        if (steam) result.SteamContent = Steam.Lay(project, target, output);
        result.Time = sw.Elapsed;
        return result;
    }

    /// <summary>Steam's library for the target's runtime, beside the program (when the project names one).</summary>
    static void SteamLibrary(Project project, TargetProfile target, string home, Result result, bool forSteam)
    {
        if (project.SteamAppId == null || !Steam.Ships(target)) return;
        if (!project.SteamLibraries.TryGetValue(target.Rid, out var rel))
        {
            // a warning only when laying out for Steam: an everyday build (try-bards, say) can't act on it
            string line = $"steam: no Steam library for {target.Rid} in the project (steam.libraries.{target.Rid}): the game runs without Steam";
            if (forSteam) Log.Warn(line); else Log.Info(line);
            return;
        }
        string from = project.PathOf(rel);
        if (!File.Exists(from)) throw new FileNotFoundException($"steam.libraries.{target.Rid} names {rel}, which isn't there", from);
        File.Copy(from, Path.Combine(home, Path.GetFileName(from)), overwrite: true);
        result.SteamLibrary = Path.GetFileName(from);
    }

    /// <summary>A build folder's build.json: at its top, or in the app bundle's Resources (macOS).</summary>
    public static string BuildJsonOf(string output)
    {
        string top = Path.Combine(output, "build.json");
        if (File.Exists(top) || !Directory.Exists(output)) return top;
        return Directory.EnumerateDirectories(output, "*.app").Select(a => Path.Combine(a, "Contents", "Resources", "build.json")).FirstOrDefault(File.Exists) ?? top;
    }

    /// <summary>The program a build folder holds (build.json's "player", relative to the folder), or null.</summary>
    public static string PlayerOf(string output)
    {
        string json = BuildJsonOf(output);
        if (!File.Exists(json)) return null;
        using var doc = JsonDocument.Parse(File.ReadAllText(json));
        if (!doc.RootElement.TryGetProperty("player", out var p)) return null;
        string player = Path.Combine(output, p.GetString()!);
        return File.Exists(player) ? player : null;
    }

    /// <summary>Info.plist for a Mac app, and an ad-hoc signature when built on a Mac (Apple silicon runs nothing
    /// unsigned; a real signature and notarizing come from CI secrets).</summary>
    static void MacBundle(string bundle, string name, TargetProfile target, Project project)
    {
        string id = !string.IsNullOrEmpty(target.BundleId) ? target.BundleId
            : "games.kettle." + new string(name.Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray()).ToLowerInvariant();
        static string X(string v) => System.Security.SecurityElement.Escape(v);
        File.WriteAllText(Path.Combine(bundle, "Contents", "Info.plist"), $$"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
              <key>CFBundleExecutable</key><string>{{X(name)}}</string>
              <key>CFBundleIdentifier</key><string>{{X(id)}}</string>
              <key>CFBundleName</key><string>{{X(project.Name)}}</string>
              <key>CFBundleDisplayName</key><string>{{X(project.Name)}}</string>
              <key>CFBundlePackageType</key><string>APPL</string>
              <key>CFBundleShortVersionString</key><string>1.0</string>
              <key>CFBundleVersion</key><string>1</string>
              <key>CFBundleInfoDictionaryVersion</key><string>6.0</string>
              <key>LSApplicationCategoryType</key><string>public.app-category.games</string>
              <key>NSHighResolutionCapable</key><true/>
            </dict>
            </plist>

            """);
        if (OperatingSystem.IsMacOS()) AdHocSign(bundle);
    }

    /// <summary>Signs an app ad hoc (no identity, no timestamp): enough for this Mac and for the simulator. Every
    /// native file is signed on its own first (--deep skips libraries loose in the bundle), then each framework, then
    /// the app; the system kills a program at the first page whose hash doesn't match.</summary>
    static void AdHocSign(string bundle)
    {
        var native = Directory.EnumerateFiles(bundle, "*", SearchOption.AllDirectories)
            .Where(f => !f.EndsWith(".dll", StringComparison.OrdinalIgnoreCase) && new FileInfo(f).LinkTarget == null && Binaries.IsNative(f))
            .OrderByDescending(f => f.Count(c => c == '/')).ToList();
        // a library's old signature goes first: codesign won't replace one whose signing time and secure timestamp
        // disagree ("timestamps differ by 182 seconds - check your system clock", on a Mono library from the iOS SDK)
        foreach (var f in native) { Codesign(f, "--remove-signature"); Sign(f); }
        foreach (var fw in Directory.EnumerateDirectories(bundle, "*.framework", SearchOption.AllDirectories).OrderByDescending(d => d.Count(c => c == '/')))
            Sign(fw);
        Sign(bundle);

        static void Sign(string path)
        {
            var (code, err) = Codesign(path, "--force", "--timestamp=none", "--sign", "-");
            if (code != 0) throw new InvalidOperationException($"codesign {path} failed: {err}");
        }

        static (int, string) Codesign(string path, params string[] args)
        {
            var psi = new ProcessStartInfo("codesign") { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in args) psi.ArgumentList.Add(a);
            psi.ArgumentList.Add(path);
            using var p = Process.Start(psi)!;
            string err = p.StandardError.ReadToEnd();
            p.WaitForExit();
            return (p.ExitCode, err);
        }
    }

    /// <summary>One archive of the output folder, beside it, holding a single folder named after the game: a .zip for
    /// Windows, a .tar.gz elsewhere (it keeps the program's execute bit). Entries are sorted and dated 2000-01-01, so
    /// the same folder packs to the same bytes.</summary>
    public static string Pack(string output, string name, TargetProfile target, bool simulator = false)
    {
        string parent = Path.GetDirectoryName(output)!;
        bool ipa = target.Packaging == "ipa";
        bool app = target.Packaging == "app" || ipa;
        bool zip = app || target.Rid.StartsWith("win", StringComparison.Ordinal);
        // a device build is an .ipa (the app in Payload/); a simulator build, the app zipped
        string ext = ipa && !simulator ? ".ipa" : zip ? ".zip" : ".tar.gz";
        string archive = Path.Combine(parent, $"{name}-{target.Name}{(simulator ? "-simulator" : "")}{ext}");
        if (File.Exists(archive)) File.Delete(archive);
        var when = new DateTimeOffset(2000, 1, 1, 0, 0, 0, TimeSpan.Zero);
        // a Mac app is the archive's one entry itself (Name.app); other folders go in one named after the game
        string prefix = ipa && !simulator ? "Payload/" : app ? "" : name + "/";
        string program = ipa ? $"{prefix}{name}.app/kettle-player" : app ? $"{name}.app/Contents/MacOS/{name}" : name + "/" + name;
        var files = Directory.EnumerateFiles(output, "*", SearchOption.AllDirectories)
            .Where(f => !(app && Path.GetDirectoryName(f) == output))   // an app's archive holds the app alone
            .Select(f => (path: f, rel: prefix + Path.GetRelativePath(output, f).Replace('\\', '/'))).OrderBy(f => f.rel, StringComparer.Ordinal).ToList();
        using var stream = File.Create(archive);
        if (zip)
        {
            using var z = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var (path, rel) in files)
            {
                var e = z.CreateEntry(rel, CompressionLevel.Optimal);
                e.LastWriteTime = when;
                // Unix permissions in the high half of the external attributes (Archive Utility and unzip read them)
                if (app) e.ExternalAttributes = (rel == program || IsMachO(path) ? 0b1_000_111_101_101 : 0b1_000_110_100_100) << 16;
                using var to = e.Open();
                using var from = File.OpenRead(path);
                from.CopyTo(to);
            }
        }
        else
        {
            using var gz = new GZipStream(stream, CompressionLevel.Optimal);
            using var tar = new TarWriter(gz, TarEntryFormat.Ustar, leaveOpen: false);
            var dirs = new SortedSet<string>(StringComparer.Ordinal);
            foreach (var (_, rel) in files)
                for (int i = rel.IndexOf('/'); i >= 0; i = rel.IndexOf('/', i + 1)) dirs.Add(rel[..(i + 1)]);
            foreach (string d in dirs)
                tar.WriteEntry(new UstarTarEntry(TarEntryType.Directory, d) { Mode = (UnixFileMode)0b111_101_101, ModificationTime = when });
            foreach (var (path, rel) in files)
            {
                bool exec = rel == program;
                using var from = File.OpenRead(path);
                tar.WriteEntry(new UstarTarEntry(TarEntryType.RegularFile, rel)
                {
                    Mode = exec ? (UnixFileMode)0b111_101_101 : (UnixFileMode)0b110_100_100,
                    ModificationTime = when,
                    DataStream = from,
                });
            }
        }
        return archive;
    }

    /// <summary>Publishes the iOS player (hosts/PlayerIos) with the staged files bundled in (for the simulator, builds
    /// it: the SDK publishes for devices only); returns the .app made.
    /// Needs a Mac with Xcode and the .NET iOS workload. A device build is signed with the identity the iOS SDK
    /// finds (KETTLE_IOS_CODESIGN_KEY names one); the simulator needs none.</summary>
    static string PublishIos(TargetProfile target, string scripts, string keep, string plugins, string staged, string output, Project project, bool simulator)
    {
        string engine = EngineRoot();
        string csproj = Path.Combine(engine, "hosts", "PlayerIos", "Kettle.Player.Ios.csproj");
        string rid = simulator ? "iossimulator-arm64" : target.Rid;
        string artifacts = Path.Combine(engine, ".artifacts", "targets", target.Name + (simulator ? "-simulator" : ""));
        string id = !string.IsNullOrEmpty(target.BundleId) ? target.BundleId
            : "games.kettle." + new string(ProgramName(project.Name).Where(c => char.IsAsciiLetterOrDigit(c) || c == '-').ToArray()).ToLowerInvariant();
        var args = new List<string>
        {
            // the iOS SDK publishes for devices only: a simulator app is a Release build
            simulator ? "build" : "publish", csproj, "-c", "Release", "-r", rid, "--nologo", "-v", "quiet",
            "-p:KettleDefines=" + string.Join("%3B", target.Defines), "-p:KettleBundle=" + staged,
            "-p:KettleGameName=" + project.Name, "-p:KettleBundleId=" + id, "--artifacts-path", artifacts,
        };
        if (!simulator) args.AddRange(new[] { "-o", output });   // a device build's .ipa; the .app stays in the build folder
        // a simulator app is signed ad hoc below, without a trip to Apple's timestamp server (CI clocks drift)
        if (simulator) args.Add("-p:EnableCodeSigning=false");
        if (Environment.GetEnvironmentVariable("KETTLE_IOS_CODESIGN_KEY") is { Length: > 0 } key) args.Add("-p:CodesignKey=" + key);
        if (scripts != null && Directory.Exists(scripts)) args.Add("-p:KettleGameScripts=" + scripts);
        if (keep != null) args.Add("-p:KettleGameKeep=" + keep);
        if (plugins != null) args.Add("-p:KettleGamePlugins=" + plugins);
        // a build to profile keeps Tracy's client (shipped builds leave it out)
        if (Environment.GetEnvironmentVariable("KETTLE_PROFILE_BUILD") == "1") args.Add("-p:KettleProfile=true");
        // the direct GPU back ends (ultra tier) only in a player built for them
        if (target.Quality == "ultra" || Environment.GetEnvironmentVariable("KETTLE_GPU_DIRECT") == "1") args.Add("-p:KettleGpuDirect=true");
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        // each .NET iOS release needs a given Xcode: KETTLE_XCODE names one (an Xcode_N.app) when the Mac's default differs
        if (Environment.GetEnvironmentVariable("KETTLE_XCODE") is { Length: > 0 } xcode)
        {
            psi.Environment["MD_APPLE_SDK_ROOT"] = xcode;
            psi.Environment["DEVELOPER_DIR"] = Path.Combine(xcode, "Contents", "Developer");
        }
        // CI Macs lag behind the newest .NET for iOS by an Xcode release: build with the Xcode there is and say so
        // (KETTLE_XCODE_STRICT=1 keeps the SDK's own refusal)
        if (Environment.GetEnvironmentVariable("KETTLE_XCODE_STRICT") != "1") psi.ArgumentList.Add("-p:ValidateXcodeVersion=false");
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"publishing the iOS player ({rid}) failed:\n{stdout}\n{err.Result}");
        // the SDK leaves the .app in its own build folder (and, for a device, an .ipa in the output)
        // the app with its program in it, newest first (the SDK may also leave a resources-only bundle on the way)
        var apps = Directory.EnumerateDirectories(artifacts, "*.app", SearchOption.AllDirectories)
            .Where(a => !a.Contains(".dSYM")).OrderByDescending(Directory.GetLastWriteTimeUtc).ToList();
        string made = apps.FirstOrDefault(a => BundleExecutable(a) is { } exe && File.Exists(Path.Combine(a, exe)))
            ?? throw new InvalidOperationException($"publishing the iOS player made no .app with its program in it; found: " +
                string.Join("; ", apps.Select(a => a + " (" + string.Join(", ", Directory.EnumerateFileSystemEntries(a).Select(Path.GetFileName)) + ")")));
        if (Path.GetDirectoryName(made) != output)
        {
            string copy = Path.Combine(output, Path.GetFileName(made));
            CopyFolder(made, copy);
            made = copy;
        }
        foreach (var ipa in Directory.EnumerateFiles(output, "*.ipa").ToList()) File.Delete(ipa); // Pack makes the shipped one
        if (simulator) AdHocSign(made);
        return made;
    }

    /// <summary>Why this machine can't build an Android app (no .NET Android workload, or no Android SDK), or null when
    /// it can. The SDK is ANDROID_HOME, ANDROID_SDK_ROOT or the usual per-user place.</summary>
    public static string AndroidMissing()
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        string sdk = new[] { Environment.GetEnvironmentVariable("ANDROID_HOME"), Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
                Path.Combine(home, "Android", "Sdk"), Path.Combine(home, "Library", "Android", "sdk"), Path.Combine(home, "AppData", "Local", "Android", "Sdk") }
            .FirstOrDefault(d => !string.IsNullOrEmpty(d) && Directory.Exists(Path.Combine(d, "platforms")));
        if (sdk == null) return "no Android SDK (ANDROID_HOME)";
        var psi = new ProcessStartInfo("dotnet", "workload list") { RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi)!;
        string list = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return list.Split('\n').Any(l => l.TrimStart().StartsWith("android ", StringComparison.Ordinal)) ? null : "no .NET Android workload (dotnet workload install android)";
    }

    /// <summary>Publishes the Android player (hosts/PlayerAndroid) with the staged files in its assets; returns the
    /// APK, put in the output as Name.apk. Needs the .NET Android workload and an Android SDK (ANDROID_HOME, or the one
    /// the workload finds). Signed with KETTLE_ANDROID_KEYSTORE (and _PASS, _ALIAS) when given, else with the SDK's
    /// debug key: enough to install it with adb, not for a store.</summary>
    static string PublishAndroid(TargetProfile target, string scripts, string keep, string plugins, string staged, string output, Project project)
    {
        string engine = EngineRoot();
        string csproj = Path.Combine(engine, "hosts", "PlayerAndroid", "Kettle.Player.Android.csproj");
        string artifacts = Path.Combine(engine, ".artifacts", "targets", target.Name);
        string publish = Path.Combine(artifacts, "out");
        if (Directory.Exists(publish)) Directory.Delete(publish, true);
        string id = !string.IsNullOrEmpty(target.BundleId) ? target.BundleId
            : "games.kettle." + new string(ProgramName(project.Name).Where(c => char.IsAsciiLetterOrDigit(c)).ToArray()).ToLowerInvariant();
        // a Quest is arm64 only; a phone build also carries x64 (Chromebooks, the emulator)
        var args = new List<string>
        {
            "publish", csproj, "-c", "Release", "--nologo", "-v", "quiet", "-o", publish,
            "-p:KettleDefines=" + string.Join("%3B", target.Defines), "-p:KettleBundle=" + staged, "-p:KettleArm64Only=" + (target.Name == "quest" ? "true" : "false"),
            "-p:KettleGameName=" + project.Name, "-p:KettleBundleId=" + id, "--artifacts-path", artifacts,
        };
        if (scripts != null && Directory.Exists(scripts)) args.Add("-p:KettleGameScripts=" + scripts);
        if (keep != null) args.Add("-p:KettleGameKeep=" + keep);
        if (plugins != null) args.Add("-p:KettleGamePlugins=" + plugins);
        if (Environment.GetEnvironmentVariable("ANDROID_HOME") is { Length: > 0 } sdk) args.Add("-p:AndroidSdkDirectory=" + sdk);
        if (Environment.GetEnvironmentVariable("KETTLE_ANDROID_KEYSTORE") is { Length: > 0 } store)
        {
            args.Add("-p:AndroidKeyStore=true");
            args.Add("-p:AndroidSigningKeyStore=" + store);
            args.Add("-p:AndroidSigningKeyAlias=" + (Environment.GetEnvironmentVariable("KETTLE_ANDROID_KEY_ALIAS") ?? "kettle"));
            args.Add("-p:AndroidSigningStorePass=env:KETTLE_ANDROID_KEYSTORE_PASS");
            args.Add("-p:AndroidSigningKeyPass=env:KETTLE_ANDROID_KEYSTORE_PASS");
        }
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string stdout = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0)
        {
            // the errors, not the warnings around them (the whole output when no line says error)
            string all = stdout + "\n" + err.Result;
            var errors = all.Split('\n').Where(l => l.Contains("error", StringComparison.OrdinalIgnoreCase)).Distinct().ToList();
            throw new InvalidOperationException("publishing the Android player failed:\n" + (errors.Count > 0 ? string.Join("\n", errors) : all));
        }
        string made = Directory.EnumerateFiles(publish, "*-Signed.apk").FirstOrDefault()
            ?? throw new InvalidOperationException("publishing the Android player made no signed .apk; found: " +
                string.Join(", ", Directory.EnumerateFiles(publish).Select(Path.GetFileName)));
        string apk = Path.Combine(output, ProgramName(project.Name) + ".apk");
        File.Copy(made, apk, true);
        return apk;
    }

    /// <summary>An Apple bundle's CFBundleExecutable (its Info.plist may be binary: PlistBuddy reads both).</summary>
    static string BundleExecutable(string app)
    {
        string plist = Path.Combine(app, "Info.plist");
        if (!File.Exists(plist) || !File.Exists("/usr/libexec/PlistBuddy")) return null;
        var psi = new ProcessStartInfo("/usr/libexec/PlistBuddy") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { "-c", "Print :CFBundleExecutable", plist }) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi)!;
        string o = p.StandardOutput.ReadToEnd().Trim();
        p.WaitForExit();
        return p.ExitCode == 0 && o.Length > 0 ? o : null;
    }

    static void CopyFolder(string from, string to)
    {
        // symlinks inside frameworks are kept as links
        Directory.CreateDirectory(to);
        foreach (var d in Directory.EnumerateDirectories(from))
        {
            var info = new DirectoryInfo(d);
            string dst = Path.Combine(to, info.Name);
            if (info.LinkTarget != null) Directory.CreateSymbolicLink(dst, info.LinkTarget);
            else CopyFolder(d, dst);
        }
        foreach (var f in Directory.EnumerateFiles(from))
        {
            var info = new FileInfo(f);
            string dst = Path.Combine(to, info.Name);
            if (info.LinkTarget != null) File.CreateSymbolicLink(dst, info.LinkTarget);
            else File.Copy(f, dst, true);
        }
    }

    static bool IsMachO(string path) => Binaries.IsNative(path) && !path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase);

    /// <summary>NativeAOT finds Microsoft's linker through vswhere.exe on the PATH, which Visual Studio's installer doesn't
    /// add (a fresh Visual Studio 2026 failed with "'vswhere.exe' is not recognized"): put its folder on the PATH.</summary>
    static void WithVsWhere(ProcessStartInfo psi)
    {
        if (!OperatingSystem.IsWindows()) return;
        string installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer");
        if (!File.Exists(Path.Combine(installer, "vswhere.exe"))) return;
        string path = psi.Environment.TryGetValue("PATH", out var p) ? p ?? "" : Environment.GetEnvironmentVariable("PATH") ?? "";
        if (!path.Contains(installer, StringComparison.OrdinalIgnoreCase)) psi.Environment["PATH"] = path + Path.PathSeparator + installer;
    }

    static void Publish(TargetProfile target, string scripts, string keep, string plugins, string output)
    {
        string engine = EngineRoot();
        string csproj = Path.Combine(engine, "hosts", "Player", "Kettle.Player.csproj");
        var args = new List<string>
        {
            "publish", csproj, "-c", "Release", "-r", target.Rid, "-o", output, "--nologo", "-v", "quiet",
            "-p:PublishAot=true", "-p:SelfContained=true", "-p:KettleDefines=" + string.Join("%3B", target.Defines),
            // per-target build folders, so two targets on one runtime never share compiled defines
            "--artifacts-path", Path.Combine(engine, ".artifacts", "targets", target.Name),
        };
        if (scripts != null && Directory.Exists(scripts)) args.Add("-p:KettleGameScripts=" + scripts);
        if (keep != null) args.Add("-p:KettleGameKeep=" + keep);
        if (plugins != null) args.Add("-p:KettleGamePlugins=" + plugins);
        // a build to profile keeps Tracy's client (shipped builds leave it out)
        if (Environment.GetEnvironmentVariable("KETTLE_PROFILE_BUILD") == "1") args.Add("-p:KettleProfile=true");
        // the direct GPU back ends (ultra tier) only in a player built for them
        if (target.Quality == "ultra" || Environment.GetEnvironmentVariable("KETTLE_GPU_DIRECT") == "1") args.Add("-p:KettleGpuDirect=true");
        var psi = new ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in args) psi.ArgumentList.Add(a);
        WithVsWhere(psi);
        using var p = Process.Start(psi)!;
        string stdout = p.StandardOutput.ReadToEnd(), stderr = p.StandardError.ReadToEnd();
        p.WaitForExit();
        if (p.ExitCode != 0) throw new InvalidOperationException($"publishing kettle-player for {target.Name} failed:\n{stdout}\n{stderr}");
    }
}

/// <summary>Per-file converters, by extension. A file no cooker claims is copied as it is. Modules bring their own
/// (the Render module's turn .glb into .kmodel and images into KTX2); the editor and checks register them, since the
/// pipeline can't reference modules. A cooked file keeps its source path, so references by path still work.</summary>
public static class Cookers
{
    sealed record Cooker(Func<string, string> Settings, Func<string, byte[], string, byte[]> Cook);
    static readonly Dictionary<string, Cooker> byExtension = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="settings">Changes whenever the cooker's output would: it is part of the content cache's key.</param>
    public static void Register(string extension, string settings, Func<string, byte[], byte[]> cook)
    {
        lock (byExtension) byExtension[extension] = new Cooker(_ => settings, (path, src, _) => cook(path, src));
    }

    /// <summary>A cooker whose output depends on the target's texture family (<see cref="TargetProfile.Textures"/>:
    /// compressed formats differ by GPU); the family is null when there's no target.</summary>
    public static void Register(string extension, Func<string, string> settings, Func<string, byte[], string, byte[]> cook)
    {
        lock (byExtension) byExtension[extension] = new Cooker(settings, cook);
    }

    /// <summary>No cooker for files under a top <c>StreamingAssets</c> folder: the game reads those itself, byte for byte.</summary>
    static Cooker Find(string path)
    {
        if (path.Replace('\\', '/').StartsWith("StreamingAssets/", StringComparison.Ordinal)) return null;
        lock (byExtension) return byExtension.GetValueOrDefault(Path.GetExtension(path));
    }

    public static string Settings(string relativePath, TargetProfile target) => Find(relativePath)?.Settings(target?.Textures) ?? "copy";

    public static byte[] Cook(string relativePath, byte[] source, TargetProfile target)
    {
        var c = Find(relativePath);
        if (c == null) return source;
        try { return c.Cook(relativePath, source, target?.Textures); }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            throw new InvalidOperationException($"cooking {relativePath}: {e.Message}", e);
        }
    }
}
