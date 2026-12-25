using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using Kettle.Mcp;
using Kettle.Pipeline;
using Kettle.Pipeline.Shaders;
using Kettle.Platform;
using Kettle.Unity.Import;

namespace Kettle.Checks;

/// <summary>The outside world going wrong under the scripts, the caches, the converter and the MCP server: files locked,
/// half-written, damaged or gone. The editor says so and keeps what it had; it never ends.</summary>
static class ReliabilityPipelineChecks
{
    static readonly string[] Refs = new[] { typeof(Behaviour).Assembly, typeof(PlatformInfo).Assembly }.Select(a => a.Location).ToArray();

    const string Code = """
        using Kettle;
        public sealed class Walker : Behaviour { public int step = 1; public int count; protected override void Update() => count += step; }
        """;

    const string World = """
        { "kettle": "scene", "version": 2, "name": "Reliable", "objects": [
          {"$id": "7400000000000001", "name": "A", "components": [
            {"$type": "Transform", "$id": "7400000010000001"}, {"$type": "Walker", "$id": "7400000010000002", "step": 3}]}
        ] }
        """;

    static (Runtime runtime, LiveScene scene) Start(Assembly asm)
    {
        var runtime = new Runtime { Deterministic = true };
        if (asm != null) runtime.Types.Register(asm);
        runtime.Boot(null);
        var scene = runtime.Load(SceneFormat.Read(World), "reliable.scene.json");
        runtime.Step(2);
        return (runtime, scene);
    }

    static object Get(LiveScene scene, string field)
    {
        var b = scene.Find("A").components.FirstOrDefault(c => c.GetType().Name == "Walker");
        Expect.That(b != null, "the object's script is still running (not kept as data)");
        return b.GetType().GetField(field)!.GetValue(b);
    }

    // ---- scripts ----

    [Check("reliability-script-locked", Order = 60)]
    static void ScriptLocked()
    {
        string dir = Paths.Scratch("reliability-script-locked"), file = Path.Combine(dir, "Walker.cs");
        File.WriteAllText(file, Code);
        using var host = new ScriptHost(dir, "LockedCheck", Refs);
        var (runtime, scene) = Start(host.Load());
        using var done = runtime;

        // an IDE holding the file for a moment while it saves: the reload waits it out
        File.WriteAllText(file, Code.Replace("count += step", "count += step * 10"));
        var held = new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
        var free = Task.Run(() => { Thread.Sleep(150); held.Dispose(); });
        Expect.That(host.Reload(runtime) != null, "a file locked for 150 ms is read once it's free: " + string.Join("; ", host.Errors));
        free.Wait();
        runtime.Step(1);
        Expect.Equal(36, (int)Get(scene, "count"), "the new code runs, the old count kept");

        // held for good (a backup program, a stuck editor): the running code stays, and the message names the file
        using (new FileStream(file, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            Expect.That(host.Reload(runtime) == null, "a file that can't be read changes nothing");
            Expect.That(host.Errors.Any(e => e.Contains("Walker.cs")), "the error names it: " + string.Join("; ", host.Errors));
        }
        runtime.Step(1);
        Expect.Equal(66, (int)Get(scene, "count"), "the old code keeps running");
        Expect.That(host.Reload(runtime) != null, "and it reloads once the file is free");
    }

    // every engine cache of what reflection says about a script's types is filled: copying, JsonUtility, audio, the network
    const string Cached = """
        using Kettle; using Kettle.Audio; using Kettle.Net;
        public sealed class Walker : NetworkBehaviour
        {
            public int step = 1; public int count;
            void OnAudioFilterRead(float[] data, int channels) { }
            protected override void Update() => count += step;
        }
        """;

    [MethodImpl(MethodImplOptions.NoInlining)]
    static WeakReference FillCaches(string dir, IEnumerable<string> refs)
    {
        using var host = new ScriptHost(dir, "LetGoCheck", refs);
        Use(host);
        host.Dispose();
        return host.Previous;
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    static void Use(ScriptHost host)
    {
        var (runtime, scene) = Start(host.Load());
        using var done = runtime;
        var a = scene.Find("A");
        var walker = a.components.First(c => c.GetType().Name == "Walker");
        Kettle.Object.Instantiate(a);
        Expect.That(JsonUtility.ToJson(walker).Contains("step"), "written as JSON");
        const BindingFlags any = BindingFlags.Static | BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public;
        typeof(Kettle.Net.NetworkBehaviour).Assembly.GetType("Kettle.Net.RpcTable")!.GetMethod("Of", any)!.Invoke(null, [walker.GetType()]);
        var source = a.AddComponent<Kettle.Audio.AudioSource>();
        Expect.That(typeof(Kettle.Audio.AudioSource).GetMethod("Filters", any)!.Invoke(source, null) != null, "its audio filter is found");
    }

    [Check("reliability-script-let-go", Order = 60)]
    static void ScriptLetGo()
    {
        // the engine keeps nothing of scripts that are done: each reload would hold another copy of the game's code
        string dir = Paths.Scratch("reliability-script-let-go");
        File.WriteAllText(Path.Combine(dir, "Walker.cs"), Cached);
        var refs = Refs.Append(typeof(Kettle.Audio.AudioSource).Assembly.Location).Append(typeof(Kettle.Net.NetworkBehaviour).Assembly.Location);
        var context = FillCaches(dir, refs);
        for (int i = 0; i < 10 && context.IsAlive; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); }
        if (context.IsAlive) throw new CheckFailed("the scripts are still held:\n" + WhoHolds.Report());
    }

    [Check("reliability-script-field-added", Order = 60)]
    static void FieldAdded() => ReliabilityModuleChecks.InChild("reliability-script-field-added", () =>
    {
        // a field patched into a running script is copied and written like the ones it had
        string dir = Paths.Scratch("reliability-script-field-added"), file = Path.Combine(dir, "Walker.cs");
        File.WriteAllText(file, Code);
        using var host = new ScriptHost(dir, "AddedCheck", Refs);
        var (runtime, scene) = Start(host.Load());
        using var done = runtime;
        var a = scene.Find("A");
        Kettle.Object.Instantiate(a);
        JsonUtility.ToJson(a.components.First(c => c.GetType().Name == "Walker"));
        File.WriteAllText(file, Code.Replace("public int count;", "public int count; public int extra = 1;"));
        Expect.That(host.Reload(runtime) != null, "it reloads: " + string.Join("; ", host.Errors));
        Expect.Equal(1, host.Patches, "by a patch");
        var walker = a.components.First(c => c.GetType().Name == "Walker");
        var extra = walker.GetType().GetField("extra")!;
        extra.SetValue(walker, 42);
        var copy = Kettle.Object.Instantiate(a).components.First(c => c.GetType().Name == "Walker");
        Expect.Equal(42, (int)extra.GetValue(copy)!, "a copy has the new field's value");
        Expect.That(JsonUtility.ToJson(walker).Contains("extra"), "and JSON has it");
    }, patches: true);

    [Check("reliability-script-folder-gone", Order = 60)]
    static void FolderGone()
    {
        string dir = Paths.Scratch("reliability-script-folder-gone"), scripts = Path.Combine(dir, "scripts"), away = Path.Combine(dir, "away");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "Walker.cs"), Code);
        using var host = new ScriptHost(scripts, "GoneCheck", Refs);
        var (runtime, scene) = Start(host.Load());
        using var done = runtime;
        Directory.Move(scripts, away);   // a branch switched, a drive unplugged, a sync program moving it
        Expect.That(host.Reload(runtime) == null, "no scripts folder: nothing is swapped");
        Expect.That(host.Errors.Any(e => e.Contains("scripts")), "it says the folder is gone");
        runtime.Step(1);
        Expect.Equal(9, (int)Get(scene, "count"), "the running code stays");
        Directory.Move(away, scripts);
        Expect.That(host.Reload(runtime) != null, "the folder back: it reloads");
        Expect.Equal(9, (int)Get(scene, "count"), "with its values");
    }

    [Check("reliability-script-half-saved", Order = 60)]
    static void HalfSaved()
    {
        string dir = Paths.Scratch("reliability-script-half-saved"), file = Path.Combine(dir, "Walker.cs");
        File.WriteAllText(file, Code);
        using var host = new ScriptHost(dir, "HalfCheck", Refs);
        var (runtime, scene) = Start(host.Load());
        using var done = runtime;
        // an editor that empties the file and then writes it: caught between the two
        File.WriteAllText(file, "");
        var save = Task.Run(() => { Thread.Sleep(80); File.WriteAllText(file, Code.Replace("step = 1", "step = 2")); });
        var report = host.Reload(runtime);
        save.Wait();
        Expect.That(report is { Kept: 0 }, $"the scripts weren't dropped for a file emptied a moment: {report}");
        Expect.Equal(6, (int)Get(scene, "count"), "its values are kept");
    }

    [Check("reliability-script-cache-damaged", Order = 60)]
    static void CacheDamaged()
    {
        string dir = Paths.Scratch("reliability-script-cache-damaged"), scripts = Path.Combine(dir, "scripts"), cache = Path.Combine(dir, "cache");
        Directory.CreateDirectory(scripts);
        File.WriteAllText(Path.Combine(scripts, "Walker.cs"), Code);
        void Open(string why, bool cached)
        {
            using var host = new ScriptHost(scripts, "CacheCheck", Refs, cache: cache);
            Expect.That(host.Load()?.GetType("Walker") != null, why + ": the scripts load");
            Expect.Equal(cached, host.FromCache, why + ": from the cache");
            host.Settle();
        }
        Open("the first open", false);
        Open("the second", true);
        string dll = Directory.GetFiles(cache, "*.dll").Single();
        byte[] good = File.ReadAllBytes(dll);
        File.WriteAllBytes(dll, good[..(good.Length / 2)]);
        Open("half a file", false);
        Open("made again", true);
        File.WriteAllBytes(dll, new byte[good.Length]);   // a power cut: the length is there, the bytes aren't
        Open("a file of zeros", false);
        var bad = (byte[])good.Clone();
        for (int i = 600; i < bad.Length; i += 7) bad[i] ^= 0x5a;
        File.WriteAllBytes(dll, bad);
        Open("a damaged file", false);

        // the folder can't be written: compiled each time, and said
        string blocked = Path.Combine(dir, "blocked");
        File.WriteAllText(blocked, "a file where the folder should be");
        using var none = new ScriptHost(scripts, "CacheCheck", Refs, cache: blocked);
        Expect.That(none.Load() != null && !none.FromCache, "no cache folder: compiled");
    }

    [Check("reliability-script-broken-at-open", Order = 60)]
    static void BrokenAtOpen()
    {
        string dir = Paths.Scratch("reliability-script-broken-at-open"), file = Path.Combine(dir, "Walker.cs");
        File.WriteAllText(file, Code.Replace("count += step", "count += stepp"));
        using (var strict = new ScriptHost(dir, "BrokenCheck", Refs))
            Expect.Throws<InvalidOperationException>(() => strict.Load(), "a script or a render still refuses them", "Walker.cs");
        ExpectLog.Error("doesn't compile");
        using var host = new ScriptHost(dir, "BrokenCheck", Refs);
        var asm = host.Load(orNone: true);
        Expect.That(asm == null && host.Errors.Count > 0, "the editor opens without them, the errors known");
        var (runtime, scene) = Start(asm);
        using var done = runtime;
        Expect.That(host.Reload(runtime) == null, "still broken: still nothing");
        Expect.That(host.Fresh(runtime) == null, "Play before they compile has nothing to load afresh");
        File.WriteAllText(file, Code);
        Expect.That(host.Reload(runtime) is { Revived: 1 }, "fixed: the scripts come in and the object's runs");
        runtime.Step(2);
        Expect.Equal(3, (int)Get(scene, "step"), "with its saved value");
    }

    // ---- the content cache and shaders ----

    [Check("reliability-content-cache")]
    static void ContentCacheFaults()
    {
        string root = Paths.Scratch("reliability-content-cache");
        byte[] cooked = Enumerable.Range(0, 4096).Select(i => (byte)(i * 7)).ToArray();
        string key = ContentCache.Key(cooked, "check", "1");
        int cooks = 0;
        byte[] Cook() { Interlocked.Increment(ref cooks); return cooked; }
        byte[] Get(ContentCache c, string k) => File.ReadAllBytes(c.GetOrCook("any", k, Cook));
        var cache = new ContentCache(root);
        string path = cache.GetOrCook("any", key, Cook);
        foreach (var (what, bytes) in new (string, byte[])[] { ("empty", []), ("half", cooked[..2048]), ("zeros", new byte[4096]) })
        {
            File.WriteAllBytes(path, bytes);
            int before = cooks;
            Expect.That(Get(new ContentCache(root), key).AsSpan().SequenceEqual(cooked), $"a damaged entry ({what}) is made again, not used");
            Expect.Equal(before + 1, cooks, $"{what}: cooked once more");
            Expect.That(Get(new ContentCache(root), key).AsSpan().SequenceEqual(cooked) && cooks == before + 1, $"{what}: and then read back");
        }
        // many at once on one key (two editors, a build and an editor)
        string shared = ContentCache.Key(cooked, "shared", "1");
        Parallel.For(0, 64, new ParallelOptions { MaxDegreeOfParallelism = 16 }, _ =>
            Expect.That(Get(new ContentCache(root), shared).AsSpan().SequenceEqual(cooked), "each reads the whole file"));
        Expect.That(!Directory.EnumerateFiles(root, "*.tmp*", SearchOption.AllDirectories).Any(), "no half-written file is left");
        // a cache that can't be written (read-only, full, blocked): the content is still there to use
        string blocked = Path.Combine(root, "blocked");
        File.WriteAllText(blocked, "a file where the folder should be");
        Expect.That(Get(new ContentCache(blocked), key).AsSpan().SequenceEqual(cooked), "an unwritable cache still gives what was cooked");
    }

    [Check("reliability-shader-detail-broken")]
    static void DetailBroken()
    {
        string root = Paths.Scratch("reliability-shader-detail"), dir = Path.Combine(root, "shaders", "details");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "Half.hlsli"), "// nothing");
        File.WriteAllText(Path.Combine(dir, "Half.json"), "{ \"extends\": ");
        File.WriteAllText(Path.Combine(dir, "Odd.hlsli"), "// nothing");
        File.WriteAllText(Path.Combine(dir, "Odd.json"), "{ \"extends\": 3 }");
        File.WriteAllText(Path.Combine(dir, "Alone.hlsli"), "// nothing");
        var cache = new ContentCache(Path.Combine(root, "cache"));
        ExpectLog.Error("surface detail");
        var shaders = ShaderCompiler.Library(Paths.Engine, ShaderBytecode.Spirv, cache, keptSpirv: true, projectRoot: root);
        Expect.That(shaders("copy", ShaderStage.Fragment).Length > 0, "the editor's own shaders are there whatever a game's detail says");
        Expect.Throws<FileNotFoundException>(() => shaders("foliage+Half", ShaderStage.Fragment), "the broken detail is simply absent");
        File.Delete(Path.Combine(dir, "Alone.hlsli"));
        Expect.Throws<FormatException>(() => ShaderCompiler.Details(root), "a build refuses it, naming the file", "surface detail");
    }

    // ---- child processes ----

    [Check("reliability-tool-output")]
    static void ToolOutput()
    {
        // a program that fills stderr before it says anything on stdout: reading one pipe to its end first never returns
        var psi = OperatingSystem.IsWindows()
            ? new ProcessStartInfo("cmd.exe", "/d /c \"(for /L %i in (1,1,4000) do @echo a line of warnings long enough to fill the pipe 1>&2) & echo done & exit /b 3\"")
            : new ProcessStartInfo("/bin/sh", "-c \"i=0; while [ $i -lt 4000 ]; do echo a line of warnings long enough to fill the pipe 1>&2; i=$((i+1)); done; echo done; exit 3\"");
        var run = Task.Run(() => Tools.Run(psi));
        Expect.That(run.Wait(30_000), "it ends");
        Expect.Equal(3, run.Result.Code, "its exit code");
        Expect.Equal("done", run.Result.Output.Trim(), "its output");
        Expect.That(run.Result.Error.Length > 100_000, "and all it said on stderr");
        Expect.Throws<InvalidOperationException>(() => Tools.Run(new ProcessStartInfo("kettle-no-such-program")), "a program that isn't installed is named", "kettle-no-such-program");
    }

    // ---- the Unity converter ----

    static string Hex(int n) => n.ToString("x32");

    /// <summary>A small Unity project with everything wrong with it that a real one has had: scenes gone, damaged and of
    /// one name, damaged prefabs and assets, a script mid-edit, read-only files, odd names.</summary>
    static string OddProject(string root)
    {
        int guid = 1;
        void Put(string rel, string text, string meta = null, bool withMeta = true)
        {
            string at = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            File.WriteAllText(at, text);
            if (withMeta) File.WriteAllText(at + ".meta", meta ?? $"fileFormatVersion: 2\nguid: {Hex(guid++)}\n");
        }
        const string Head = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";
        string Scene(string name, string more = "") => Head + $$"""
            --- !u!1 &100
            GameObject:
              m_Name: {{name}}
              m_Component:
              - component: {fileID: 101}
              - component: {fileID: 102}
              - component: {fileID: 103}
            --- !u!4 &101
            Transform:
              m_GameObject: {fileID: 100}
              m_LocalPosition: {x: .nan, y: 2, z: Infinity}
              m_Father: {fileID: 0}
            --- !u!120 &102
            LineRenderer:
              m_GameObject: {fileID: 100}
              m_Parameters:
                colorGradient:
                  key0: {q: 1}
                  m_NumColorKeys: 1
            --- !u!65 &103
            BoxCollider:
              m_GameObject: {fileID: 100}
              m_Size: {x: 1, y: 2, z: 3}

            """.Replace("\r\n", "\n") + more;
        Put("Assets/Scenes/Main.unity", Scene("Lantern"));
        Put("Assets/Other/Main.unity", Scene("Second"));
        Put("Assets/Scenes/Merging.unity", Scene("Merging").Replace("  m_Size:", "<<<<<<< HEAD\n  m_Size:"));
        Put("ProjectSettings/EditorBuildSettings.asset", Head + "--- !u!1045 &1\nEditorBuildSettings:\n  m_Scenes:\n" +
            string.Concat(new[] { "Assets/Scenes/Gone.unity", "Assets/Scenes/Main.unity", "Assets/Scenes/Merging.unity", "Assets/Other/Main.unity" }.Select(p => $"  - enabled: 1\n    path: {p}\n")), withMeta: false);
        Put("Assets/Resources/Endless.asset", Head + "--- !u!114 &11400000\nMonoBehaviour:\n  m_Name: Endless\n  list: [a}\n");
        Put("Assets/Resources/Cut.asset", Head + "--- !u!114 &114\nMonoBehaviour:\n  m_Name: Cut\n  half");
        Put("Assets/Resources/Empty.asset", "");
        var binary = new byte[200];   // a binary asset cut short: its header is right and what follows is nonsense
        binary[11] = 22; for (int i = 48; i < binary.Length; i++) binary[i] = 0x7f;
        Put("Assets/Resources/Binary.asset", "");
        File.WriteAllBytes(Path.Combine(root, "Assets/Resources/Binary.asset"), binary);
        Put("Assets/Resources/Bad Sprite's #1.png", "not a picture", "guid: " + Hex(900) + "\nTextureImporter:\n  spritePivot: {q: 1}\n");
        Put("Assets/Resources/torn.tga", "nor this");
        Put("Assets/StreamingAssets/tune.txt", "la");
        Put("Assets/Scripts/Mid Edit.cs", "using UnityEngine;\npublic class MidEdit : MonoBehaviour\n{\n    void Update() { transform. ; transform?. ; }\n}\n");
        File.WriteAllText(Path.Combine(root, "Assets/Orphan.meta"), "guid");
        foreach (var f in new[] { "Assets/Resources/Bad Sprite's #1.png", "Assets/StreamingAssets/tune.txt" })
            File.SetAttributes(Path.Combine(root, f), FileAttributes.ReadOnly);   // as a version control system leaves them
        return root;
    }

    static void LetGo(string folder)   // so the next run can empty this check's folder
    {
        if (!Directory.Exists(folder)) return;
        foreach (var f in Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories)) File.SetAttributes(f, FileAttributes.Normal);
    }

    [Check("reliability-unity-odd-project", Order = 46)]
    static void OddUnityProject()
    {
        LetGo(Path.Combine(Path.GetTempPath(), "kettle-checks", "reliability-unity-odd-project"));
        string scratch = Paths.Scratch("reliability-unity-odd-project");
        string unity = OddProject(Path.Combine(scratch, "My Game, 100% #1 é")), outDir = Path.Combine(scratch, "out");
        try
        {
            string kettle = MeadowChecks.EditorPath();
            (int code, string output) Convert()
            {
                var run = Task.Run(() => MeadowChecks.Run("dotnet", kettle, "convert-unity", "--from", unity, "--out", outDir, "--name", "Odd \"quoted\" \\ game"));
                Expect.That(run.Wait(120_000), "the conversion ends (a damaged list was read for ever)");
                return run.Result;
            }
            var (code, output) = Convert();
            Expect.Equal(0, code, "one bad file doesn't stop the conversion\n" + output);
            var project = Project.Load(outDir);
            Expect.Equal("Odd \"quoted\" \\ game", project.Name, "the name survives as it is");
            Expect.Equal(2, project.Scenes.Count, "both readable scenes came over, neither over the other");
            var main = SceneFormat.Load(project.PathOf(project.Scenes[0]));
            var lantern = main.Objects.Single(o => o.Name == "Lantern");
            Expect.That(lantern.Components.Any(c => c.Type == "BoxCollider") && !lantern.Components.Any(c => c.Type == "LineRenderer"), "the broken component is left out, the one after it is there");
            string report = File.ReadAllText(Path.Combine(outDir, "convert-report.md"));
            foreach (var said in new[] { "Gone.unity", "Merging.unity", "Endless.asset", "Cut.asset", "Binary.asset", "LineRenderer", "torn.tga" })
                Expect.That(report.Contains(said), $"the report names {said}\n{report}");
            Expect.That(File.Exists(Path.Combine(outDir, "scripts", "Scripts", "Mid Edit.cs")), "the script left mid-edit came over");
            // again over the first, read-only sources and all
            (code, output) = Convert();
            Expect.Equal(0, code, "a second conversion replaces the first\n" + output);
            Tools.DeleteFolder(outDir);
            Expect.That(!Directory.Exists(outDir), "and it can be deleted");
        }
        finally { LetGo(scratch); }
    }

    /// <summary>Each kind of damage in a project of its own, so one can't hide another.</summary>
    [Check("reliability-unity-damaged-files")]
    static void DamagedFiles()
    {
        string scratch = Paths.Scratch("reliability-unity-damaged-files");
        const string Head = "%YAML 1.1\n", Mono = "--- !u!114 &11400000\nMonoBehaviour:\n";
        var binary = new byte[200];
        binary[11] = 22;
        for (int i = 48; i < binary.Length; i++) binary[i] = 0x7f;
        byte[] T(string s) => Encoding.UTF8.GetBytes(s);
        var failures = new List<string>();
        int n = 0;
        void Try(string what, string rel, byte[] bytes)
        {
            string root = Path.Combine(scratch, "p" + n++), at = Path.Combine(root, rel);
            void Put(string p, byte[] b, int guid) { Directory.CreateDirectory(Path.GetDirectoryName(p)!); File.WriteAllBytes(p, b); File.WriteAllText(p + ".meta", "guid: " + Hex(guid) + "\n"); }
            Put(Path.Combine(root, "Assets", "Main.unity"), T(Head + "--- !u!104 &2\nRenderSettings:\n  m_Fog: 0\n"), 1);
            Put(at, bytes, 2);
            var run = Task.Run(() =>
            {
                var conv = new UnityConverter(new UnityProject(root), Path.Combine(root, "out"));
                conv.ConvertScene("Assets/Main.unity", out var written);
                conv.WriteProject("game", [written]);
                ScriptInventory.Read(root);
            });
            try { if (!run.Wait(20_000)) failures.Add(what + ": never ends"); }
            catch (AggregateException e) { failures.Add($"{what}: {e.InnerException.GetType().Name}: {e.InnerException.Message}"); }
        }
        Try("an asset cut short", "Assets/Resources/A.asset", T(Head + Mono + "  m_Name: Cut\n  half"));
        Try("an asset with a nonsense header", "Assets/Resources/A.asset", T(Head + "--- !u!x &y\nMonoBehaviour:\n"));
        Try("an unresolved merge", "Assets/Resources/A.asset", T(Head + Mono + "  <<<<<<< HEAD\n"));
        Try("a binary asset cut short", "Assets/Resources/A.asset", binary);
        Try("a picture that isn't one", "Assets/Resources/A.tga", T("not a picture"));
        Try("a script left mid-edit", "Assets/A.cs", T("class A { void B() { c. ; d?. ; } }"));
        Try("a Steam config of another shape", "BuildPipeline/Steam/steam.config.json", T("{\"appId\": [1]}"));
        Try("a list closed wrongly", "Assets/Resources/A.asset", T(Head + Mono + "  list: [a}\n"));   // last: reading it never ended
        Expect.That(failures.Count == 0, "each is left out and the rest converted:\n  " + string.Join("\n  ", failures));
        Note.Add($"{n} kinds of damage");
    }

    [Check("reliability-unity-no-build-scenes")]
    static void NoBuildScenes()
    {
        string root = Path.Combine(Paths.Scratch("reliability-unity-no-build-scenes"), "game");
        foreach (var name in new[] { "B", "A" })
        {
            string at = Path.Combine(root, "Assets", name + ".unity");
            Directory.CreateDirectory(Path.GetDirectoryName(at)!);
            File.WriteAllText(at, "%YAML 1.1\n--- !u!104 &2\nRenderSettings:\n  m_Fog: 0\n");
            File.WriteAllText(at + ".meta", $"guid: {Hex(name[0])}\n");
        }
        var locked = Path.Combine(root, "Assets", "Locked.asset.meta");
        File.WriteAllText(locked, "guid: " + Hex(77) + "\n");
        using var hold = new FileStream(locked, FileMode.Open, FileAccess.ReadWrite, FileShare.None);   // another program has it
        var project = new UnityProject(root);
        Expect.Equal("Assets/A.unity,Assets/B.unity", string.Join(",", project.BuildScenes()), "a project with no scenes in its build settings brings every scene");
        Expect.That(project.Problems.Keys.Any(k => k.EndsWith("Locked.asset.meta")), "the file that couldn't be read is named");
    }

    [Check("reliability-try-interrupted", Order = 46)]
    static void TryInterrupted()
    {
        string scratch = Paths.Scratch("reliability-try-interrupted"), outDir = Path.Combine(scratch, "out");
        string unity = OddProject(Path.Combine(scratch, "game"));
        try
        {
            string[] args = ["try", unity, "--out", outDir, "--convert-only"];
            var (code, output) = MeadowChecks.Kettle(args);
            Expect.Equal(0, code, "converted\n" + output);
            string file = Path.Combine(outDir, "project", "scripts", "Scripts", "Mid Edit.cs");
            // stopped partway: the marker is still there and the scripts aren't
            File.WriteAllText(Path.Combine(outDir, ".converting"), "");
            Directory.Delete(Path.Combine(outDir, "project", "scripts"), true);
            (code, output) = MeadowChecks.Kettle([.. args, "--reuse"]);
            Expect.That(code == 0 && File.Exists(file), "half a conversion isn't reused: it is made again\n" + output);
            Expect.That(!File.Exists(Path.Combine(outDir, ".converting")), "and this one finished");
            (code, output) = MeadowChecks.Kettle([.. args, "--reuse"]);
            Expect.That(code == 0 && output.Contains("reusing the converted project"), "a whole one is\n" + output);
        }
        finally { LetGo(scratch); }
    }

    // ---- the MCP server ----

    static McpServer Server(Func<string> answer = null) => new([new Tool("say", "says", McpServer.Schema(), _ => ToolResult.Ok(answer?.Invoke() ?? "hello"))], "kettle", "test", "");

    [Check("reliability-mcp-odd-messages", Order = 95)]
    static void OddMessages()
    {
        var server = Server();
        foreach (var line in new[]
        {
            "", "{", "[]", "null", "3", "\"x\"", "{\"id\":1,\"id\":2,\"method\":\"ping\"}", "{\"id\":1,\"method\":3}", "{\"id\":1,\"method\":null}", "{\"id\":{},\"method\":\"tools/call\",\"params\":[]}",
            "{\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"say\",\"name\":\"say\"}}", "{\"id\":1,\"method\":\"tools/call\",\"params\":{\"name\":\"say\",\"arguments\":{\"a\":1,\"a\":2}}}",
            "{\"id\":1,\"method\":\"initialize\",\"params\":{\"protocolVersion\":7}}", new string('[', 5000), "{\"id\":1,\"method\":\"\\ud800\"}",
        })
        {
            string reply;
            try { reply = server.Handle(line); }
            catch (Exception e) { throw new CheckFailed($"{line[..Math.Min(60, line.Length)]} ended the server: {e.GetType().Name}: {e.Message}"); }
            if (reply != null) System.Text.Json.JsonDocument.Parse(reply).Dispose();
        }
        // the agent went away while it was being answered
        server.Serve(new MemoryStream(Encoding.UTF8.GetBytes("{\"id\":1,\"method\":\"ping\"}\n{\"id\":2,\"method\":\"ping\"}\n")), new GoneStream());
    }

    sealed class GoneStream : MemoryStream
    {
        public override void Write(byte[] buffer, int offset, int count) => throw new IOException("the pipe is being closed");
        public override void Write(ReadOnlySpan<byte> buffer) => throw new IOException("the pipe is being closed");
    }

    [Check("reliability-mcp-http-odd-requests", Order = 95)]
    static void OddRequests()
    {
        var server = Server();
        using var stop = new CancellationTokenSource();
        using var ready = new ManualResetEventSlim();
        int port = 0;
        var serving = new Thread(() => server.ServeHttp(IPAddress.Loopback, 0, "token", stop.Token, p => { port = p; ready.Set(); })) { IsBackground = true };
        serving.Start();
        Expect.That(ready.Wait(10_000), "it listens");
        string Ask(string request, bool leave = false)
        {
            using var c = new TcpClient();
            c.Connect(IPAddress.Loopback, port);
            c.ReceiveTimeout = 10_000;
            var s = c.GetStream();
            s.Write(Encoding.UTF8.GetBytes(request));
            if (leave) { c.LingerState = new LingerOption(true, 0); return ""; }   // hung up without waiting
            return new StreamReader(s).ReadToEnd();
        }
        string Post(string host, string body) => $"POST /mcp HTTP/1.1\r\nHost: {host}\r\nAuthorization: Bearer token\r\nConnection: close\r\nContent-Length: {Encoding.UTF8.GetByteCount(body)}\r\n\r\n{body}";
        const string Ping = "{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"ping\"}";
        foreach (var host in new[] { "[::1", "[", "]", "", ":", "[]:80" })
            Expect.That(Ask(Post(host, Ping)).StartsWith("HTTP/1.1 403"), $"Host \"{host}\" is refused, not a crash");
        Expect.That(Ask(Post("localhost", "{\"id\":1,\"id\":2,\"method\":\"ping\"}")).StartsWith("HTTP/1.1 200"), "a key given twice is answered with an error");
        foreach (var odd in new[] { "GET", "\r\n", "POST /mcp HTTP/1.1\r\nContent-Length: 50\r\n\r\nshort", Post("localhost", Ping) })
            for (int i = 0; i < 5; i++) Ask(odd, leave: true);
        Expect.That(Ask(Post("localhost", Ping)).Contains("\"result\""), "and it still serves");
        stop.Cancel();
        Expect.That(serving.Join(10_000), "and stops when asked");
    }

    [Check("reliability-mcp-port-taken", Order = 95)]
    static void PortTaken()
    {
        var other = new TcpListener(IPAddress.Loopback, 0);
        other.Start();
        try
        {
            int port = ((IPEndPoint)other.LocalEndpoint).Port;
            var (code, output) = MeadowChecks.Kettle("mcp", "--no-render", "--project", Copy("reliability-mcp-port-taken"), "--http", $"127.0.0.1:{port}");
            Expect.That(code == 1 && output.Contains("another program has it") && !output.Contains("Unhandled"), $"a port in use is said plainly (exit {code})\n{output}");
        }
        finally { other.Stop(); }
    }

    // a new project of the check's own
    static string Copy(string name)
    {
        string at = Path.Combine(Paths.Scratch(name), "Garden");
        var (code, output) = MeadowChecks.Kettle("new", at);
        Expect.Equal(0, code, "kettle new\n" + output);
        return at;
    }

    // ---- the clip standby ----

    [Check("reliability-clip-standby", Slow = true, Order = 40)]
    static void Standby()
    {
        string project = Copy("reliability-clip-standby");
        string scripts = Path.Combine(project, "scripts"), kcmd = Path.Combine(project, "..", "s.kcmd");
        Directory.CreateDirectory(scripts);
        string good = Path.Combine(scripts, "Fine.cs");
        File.WriteAllText(good, "public sealed class Fine : Kettle.Behaviour { }");
        // the script on disk stops compiling while the game runs: each standby would end as it opens the project (the
        // pictures are there to take time: without them the run is over before the first standby is)
        File.WriteAllText(kcmd, "play\nwrite scripts/Fine.cs <<END\npublic sealed class Fine : Oops { }\nEND\n" + string.Concat(Enumerable.Repeat("frames 125\nshot s.png\n", 100)));
        var psi = new ProcessStartInfo("dotnet");
        foreach (var a in new[] { MeadowChecks.EditorPath(), "--project", project, "--headless", "--script", kcmd }) psi.ArgumentList.Add(a);
        psi.Environment["KETTLE_CLIP_STANDBY"] = "2,1.5";
        psi.Environment["DOTNET_MODIFIABLE_ASSEMBLIES"] = "debug";
        var ran = Tools.Run(psi);
        int started = ran.Output.Split("clip standby: following").Length - 1;
        Expect.That(started >= 2, $"the first ended and another was tried: {started}\n{ran.Output}");
        Expect.That(started == 2, $"a standby that ends by itself is started twice, not for ever: {started}\n{ran.Output}");
    }
}
