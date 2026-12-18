using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Kettle.Shaders;

// ShaderCheck: parses every .shader under a Unity project's Assets and compiles every pass
// (Meta passes skipped) with the default keywords and with the keywords Kettle's renderer
// enables; --sweep also compiles each keyword of every group on top of those.
// --builtin: Kettle's own stand-ins for Unity's built-in/URP shaders (ShaderBuiltin/) instead, always
// swept, plus each pass with every material feature on; also checks the name/GUID/fileID lookups.
// --stereo: the instanced-stereo variants (XR) instead, with their vertex/fragment linkage checked.
// Usage: ShaderCheck [projectRoot] [--filter text] [--sweep] [--builtin] [--stereo] [--no-cache] [--keep-source] [--verbose] [--dump]
static class Program
{
    static readonly string[] RendererKeywords = { "_MAIN_LIGHT_SHADOWS_CASCADE", "_SHADOWS_SOFT", "FOG_LINEAR", "INSTANCING_ON" };

    static int Main(string[] args)
    {
        string root = Environment.GetEnvironmentVariable("KETTLE_BARDS") ?? @"C:\Projects\bards";
        string filter = null;
        bool noCache = false, keepSource = false, verbose = false, sweep = false, dump = false, builtin = false, stereo = false;
        for (int i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--filter": filter = args[++i]; break;
                case "--no-cache": noCache = true; break;
                case "--keep-source": keepSource = true; break;
                case "--verbose": verbose = true; break;
                case "--sweep": sweep = true; break;
                case "--dump": dump = true; break;
                case "--builtin": builtin = true; break;
                case "--stereo": stereo = true; break;
                default: root = args[i]; break;
            }
        }

        int lookupFailures = builtin ? CheckLookups() : 0;
        if (builtin) sweep = true;
        var files = (builtin ? Directory.GetFiles(BuiltinShaderLibrary.Directory, "*.shader", SearchOption.AllDirectories)
                             : Directory.GetFiles(Path.Combine(root, "Assets"), "*.shader", SearchOption.AllDirectories))
            .Where(f => filter == null || f.Contains(filter, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => f, StringComparer.OrdinalIgnoreCase).ToList();

        using var compiler = new ShaderCompiler(new ShaderCompilerOptions { ProjectRoot = root, UseCache = !noCache, KeepSource = keepSource });
        Console.WriteLine($"includes: {compiler.IncludeDirectory}");
        Console.WriteLine($"cache:    {compiler.CacheDirectory ?? "(off)"}");

        var jobs = new List<(string file, ShaderAsset shader, ShaderPass pass, string label, string[] keywords)>();
        var parseFailures = new List<string>();
        var skipped = new List<string>();
        foreach (var file in files)
        {
            ShaderAsset shader;
            try { shader = ShaderLab.ParseFile(file); }
            catch (Exception e) { parseFailures.Add($"{Path.GetFileName(file)}: {e.Message}"); continue; }
            foreach (var w in shader.Warnings) Console.WriteLine($"  note {shader.Name}: {w}");
            if (dump) Dump(shader);
            for (int s = 0; s < shader.SubShaders.Count; s++)
            {
                var sub = shader.SubShaders[s];
                for (int p = 0; p < sub.Passes.Count; p++)
                {
                    var pass = sub.Passes[p];
                    string label = $"{shader.Name} [sub {s} pass {p} \"{pass}\"]";
                    if (pass.UsePass != null) { skipped.Add($"{label}: UsePass \"{pass.UsePass}\""); continue; }
                    if (pass.LightMode == "Meta") { skipped.Add($"{label}: Meta pass"); continue; }
                    if (!pass.HasProgram) { skipped.Add($"{label}: {pass.Unsupported ?? "no program"}"); continue; }
                    // Distinct variants only (by the keywords the pass actually picks).
                    var seen = new HashSet<string>();
                    void Add(string[] enabled)
                    {
                        string picked = string.Join(" ", ShaderCompiler.SelectKeywords(pass, enabled, ShaderStage.Vertex)
                            .Union(ShaderCompiler.SelectKeywords(pass, enabled, ShaderStage.Fragment)).OrderBy(k => k, StringComparer.Ordinal));
                        if (seen.Add(picked)) jobs.Add((file, shader, pass, label, enabled));
                    }
                    Add(Array.Empty<string>());
                    Add(RendererKeywords);
                    if (sweep)
                        foreach (var g in pass.KeywordGroups)
                            foreach (var k in g.Keywords)
                                if (k.Length > 0) Add(RendererKeywords.Where(r => !g.Keywords.Contains(r)).Append(k).ToArray());
                    // Built-in shaders: every material feature on at once (the first keyword of each shader_feature).
                    if (builtin)
                        Add(RendererKeywords.Concat(pass.KeywordGroups.Where(g => g.IsFeature).Select(g => g.Keywords.First(k => k.Length > 0))).ToArray());
                }
            }
        }

        var results = new string[jobs.Count];
        var ok = new bool[jobs.Count];
        var total = Stopwatch.StartNew();
        Parallel.For(0, jobs.Count, new ParallelOptions { MaxDegreeOfParallelism = Environment.ProcessorCount }, i =>
        {
            var (file, shader, pass, label, keywords) = jobs[i];
            var sb = new StringBuilder();
            try
            {
                var v = compiler.Compile(shader, pass, keywords, stereo);
                ok[i] = true;
                sb.Append($"OK   {label} {{{string.Join(" ", v.Keywords)}}} {v.CompileMilliseconds:0} ms{(v.FromCache ? " (cache)" : "")}\n");
                sb.Append($"       VS: {v.Vertex.Summary()}\n");
                sb.Append($"       PS: {v.Fragment.Summary()}\n");
                if (verbose)
                    foreach (var (stageName, st) in new[] { ("VS", v.Vertex), ("PS", v.Fragment) })
                        foreach (var b in st.UniformBuffers)
                            sb.Append($"       {stageName} b{b.Slot} {b.Name}: {string.Join(", ", b.Variables.Select(x => x.ToString()))}\n");
                if (verbose && !string.IsNullOrWhiteSpace(v.Warnings))
                    foreach (var line in v.Warnings.Split('\n', StringSplitOptions.RemoveEmptyEntries)) sb.Append($"       ! {line}\n");
            }
            catch (Exception e)
            {
                string msg = e is ShaderCompileException ce ? $"({ce.Stage}) {ce.Errors}" : e.ToString();
                var lines = msg.Split('\n');
                sb.Append($"FAIL {label} {{{string.Join(" ", keywords)}}}\n");
                foreach (var line in lines.Take(verbose ? 200 : 12)) sb.Append($"       {line.TrimEnd()}\n");
            }
            results[i] = sb.ToString();
        });

        foreach (var r in results) Console.Write(r);
        foreach (var s in skipped) Console.WriteLine($"SKIP {s}");
        foreach (var f in parseFailures) Console.WriteLine($"PARSE FAIL {f}");
        int passed = ok.Count(x => x), failed = ok.Length - passed;
        Console.WriteLine($"\n{files.Count} shaders, {jobs.Count} compiles: {passed} ok, {failed} failed, {skipped.Count} passes skipped, {parseFailures.Count} parse failures; {total.Elapsed.TotalSeconds:0.0} s");
        return failed + parseFailures.Count + lookupFailures == 0 ? 0 : 1;
    }

    // The built-in library's lookups: every name Bards asks for, the package GUIDs and the built-in fileIDs.
    static int CheckLookups()
    {
        int bad = 0;
        Console.WriteLine($"built-in: {BuiltinShaderLibrary.Directory}");
        Console.WriteLine($"  shaders: {string.Join(", ", BuiltinShaderLibrary.Names)}");
        void Expect(string what, ShaderAsset s, string name)
        {
            bool ok = s != null && s.Name == name;
            if (!ok) bad++;
            Console.WriteLine($"  {(ok ? "ok  " : "FAIL")} {what} -> {s?.Name ?? "(none)"}");
        }
        foreach (var n in new[] { "Universal Render Pipeline/Lit", "Standard", "Sprites/Default", "Universal Render Pipeline/Particles/Unlit",
                     "Universal Render Pipeline/Unlit", "Skybox/Procedural", "UI/Default", "Hidden/InternalErrorShader" })
            Expect($"Find(\"{n}\")", BuiltinShaderLibrary.Find(n), n);
        Expect("ForGuid(URP Lit)", BuiltinShaderLibrary.ForGuid("933532a4fcc9baf4fa0491de14d08ed7"), "Universal Render Pipeline/Lit");
        Expect("ForGuid(URP Unlit)", BuiltinShaderLibrary.ForGuid("650dd9526735d5b46b79224bc6e94025"), "Universal Render Pipeline/Unlit");
        Expect("ForGuid(URP Particles/Unlit)", BuiltinShaderLibrary.ForGuid("0406db5a14f94604a8c57ccfbc9f3b46"), "Universal Render Pipeline/Particles/Unlit");
        Expect("ForReference(builtin 106)", BuiltinShaderLibrary.ForReference(BuiltinShaderLibrary.BuiltinExtraGuid, 106), "Skybox/Procedural");
        Expect("ForBuiltinShader(46)", BuiltinShaderLibrary.ForBuiltinShader(46), "Standard");
        Expect("ForBuiltinShader(10753)", BuiltinShaderLibrary.ForBuiltinShader(10753), "Sprites/Default");
        Expect("ForBuiltinShader(10770)", BuiltinShaderLibrary.ForBuiltinShader(10770), "UI/Default");
        Expect("ForBuiltinMaterial(10303)", BuiltinShaderLibrary.ForBuiltinMaterial(10303), "Standard");
        Expect("ForBuiltinMaterial(10304)", BuiltinShaderLibrary.ForBuiltinMaterial(10304), "Skybox/Procedural");
        Expect("ForBuiltinMaterial(10754)", BuiltinShaderLibrary.ForBuiltinMaterial(10754), "Sprites/Default");
        return bad;
    }

    static void Dump(ShaderAsset shader)
    {
        Console.WriteLine($"Shader \"{shader.Name}\" fallback={shader.Fallback ?? "-"} editor={shader.CustomEditor ?? "-"}");
        foreach (var p in shader.Properties)
            Console.WriteLine($"  prop {p.Name} \"{p.Label}\" {p.Type}{(p.Type == ShaderPropertyType.Texture ? " " + p.Dimension + " = " + p.DefaultTexture : " = (" + string.Join(", ", p.DefaultVector) + ")")}" +
                $"{(p.Type == ShaderPropertyType.Range ? $" range {p.RangeMin}..{p.RangeMax}" : "")} {string.Join(" ", p.Attributes.Select(a => "[" + a + "]"))}");
        foreach (var sub in shader.SubShaders)
        {
            Console.WriteLine($"  SubShader LOD {sub.Lod} tags {{{string.Join(", ", sub.Tags.Select(t => t.Key + "=" + t.Value))}}}");
            foreach (var pass in sub.Passes)
            {
                Console.WriteLine($"    Pass \"{pass.Name}\" tags {{{string.Join(", ", pass.Tags.Select(t => t.Key + "=" + t.Value))}}} {pass.Kind} vs={pass.VertexEntry} ps={pass.FragmentEntry} target={pass.Target} {pass.Unsupported}");
                var st = pass.State;
                Console.WriteLine($"      Cull {st.Cull} ZWrite {st.ZWrite} ZTest {st.ZTest} Blend {st.BlendSrcRgb} {st.BlendDstRgb}{(st.BlendSrcAlpha != null ? ", " + st.BlendSrcAlpha + " " + st.BlendDstAlpha : "")} BlendOp {st.BlendOpRgb} ColorMask {st.ColorMask} Offset {st.OffsetFactor},{st.OffsetUnits} AlphaToMask {st.AlphaToMask}" +
                    (st.Stencil != null ? $" Stencil(Ref {st.Stencil.Ref} Comp {st.Stencil.Comp} Pass {st.Stencil.Pass} Read {st.Stencil.ReadMask} Write {st.Stencil.WriteMask})" : ""));
                foreach (var g in pass.KeywordGroups) Console.WriteLine($"      {g}{(g.Stage != null ? " (" + g.Stage + ")" : "")}{(g.Local ? " local" : "")}");
                foreach (var o in pass.OtherPragmas) Console.WriteLine($"      #pragma {o}");
            }
        }
    }
}
