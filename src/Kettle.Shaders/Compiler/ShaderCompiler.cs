using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace Kettle.Shaders
{
    public sealed class ShaderCompilerOptions
    {
        /// <summary>Kettle's include files (default: "ShaderInclude" next to the running program).</summary>
        public string IncludeDirectory;
        /// <summary>The Unity project ("Assets/..." includes resolve here). Null: found from the shader's path.</summary>
        public string ProjectRoot;
        /// <summary>Compiled variants are cached here. Null: "&lt;engine root&gt;/.cache/shaders" when the
        /// engine root (the folder with Kettle.sln) is found above the program, else no cache.</summary>
        public string CacheDirectory;
        public bool UseCache = true;
        /// <summary>Keep the final HLSL of every stage under the cache folder (…/source) for debugging.</summary>
        public bool KeepSource;
    }

    public sealed class ShaderCompileException : Exception
    {
        public readonly string Shader, Pass, Stage, Errors;
        public ShaderCompileException(string shader, string pass, string stage, string errors)
            : base($"{shader} / {pass} ({stage}): {errors}")
        {
            Shader = shader; Pass = pass; Stage = stage; Errors = errors;
        }
    }

    /// <summary>Compiles ShaderLab passes to DXIL for SDL3 GPU's D3D12 backend: picks the keyword
    /// variant, preprocesses with Kettle's includes, rewrites bindings (see <see cref="HlslRewriter"/>),
    /// compiles with DXC (SM 6.0, HLSL 2021, -O3), reflects, caches. Thread-safe (one DXC per thread).</summary>
    public sealed class ShaderCompiler : IDisposable
    {
        const string Version = "kettle-shaders-7"; // bump to invalidate the cache (also when HlslRewriter changes: its output isn't in the key)
        const string Profile = "6_0";
        static readonly System.Text.RegularExpressions.Regex LineDirective = new(@"^\s*#line[^\n]*", System.Text.RegularExpressions.RegexOptions.Multiline | System.Text.RegularExpressions.RegexOptions.Compiled);

        readonly ShaderCompilerOptions options;
        readonly string includeDir;
        readonly string cacheDir;
        readonly ThreadLocal<DxcSession> dxc = new(() => new DxcSession(), trackAllValues: true);

        public ShaderCompiler(ShaderCompilerOptions options = null)
        {
            this.options = options ?? new ShaderCompilerOptions();
            includeDir = Path.GetFullPath(this.options.IncludeDirectory ?? Path.Combine(AppContext.BaseDirectory, "ShaderInclude"));
            if (!File.Exists(Path.Combine(includeDir, "KettlePrelude.hlsl")))
                throw new DirectoryNotFoundException("Kettle shader includes not found in " + includeDir);
            cacheDir = this.options.CacheDirectory;
            if (cacheDir == null && this.options.UseCache)
            {
                string root = FindEngineRoot();
                if (root != null) cacheDir = Path.Combine(root, ".cache", "shaders");
            }
            if (!this.options.UseCache) cacheDir = null;
            if (Environment.GetEnvironmentVariable("KETTLE_SHADER_SOURCE") == "1") this.options.KeepSource = true;
        }

        public string IncludeDirectory => includeDir;
        public string CacheDirectory => cacheDir;

        static string FindEngineRoot()
        {
            for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, "Kettle.sln"))) return d.FullName;
            return null;
        }

        // ---- keywords -------------------------------------------------------------------

        /// <summary>The keywords defined for one stage: per group (of that stage), the first
        /// alternative in <paramref name="enabled"/>, else "none" if the group has it, else its first.</summary>
        public static List<string> SelectKeywords(ShaderPass pass, ICollection<string> enabled, ShaderStage stage)
        {
            var list = new List<string>();
            string stageName = stage == ShaderStage.Vertex ? "vertex" : "fragment";
            foreach (var g in pass.KeywordGroups)
            {
                if (g.Stage != null && g.Stage != stageName) continue;
                string pick = null;
                foreach (var k in g.Keywords) if (k.Length > 0 && enabled.Contains(k)) { pick = k; break; }
                if (pick == null) pick = g.HasNone ? "" : g.Keywords[0];
                if (pick.Length > 0 && !list.Contains(pick)) list.Add(pick);
            }
            list.Sort(StringComparer.Ordinal);
            return list;
        }

        // ---- compile --------------------------------------------------------------------

        /// <summary>Compile <paramref name="pass"/> with the given enabled keywords (global + material;
        /// keywords the pass doesn't declare are ignored). Throws <see cref="ShaderCompileException"/>.
        /// <paramref name="stereo"/>: the instanced-stereo variant (both eyes in one draw, see KettleInput.hlsl):
        /// UNITY_STEREO_INSTANCING_ENABLED is defined in both stages and both entry points are wrapped.</summary>
        public CompiledVariant Compile(ShaderAsset shader, ShaderPass pass, IEnumerable<string> enabledKeywords, bool stereo = false)
        {
            if (pass.UsePass != null) throw new ShaderCompileException(shader.Name, pass.ToString(), "-", "UsePass must be resolved to the referenced pass first");
            if (!pass.HasProgram) throw new ShaderCompileException(shader.Name, pass.ToString(), "-", pass.Unsupported ?? "pass has no program");
            if (pass.VertexEntry == null || pass.FragmentEntry == null) throw new ShaderCompileException(shader.Name, pass.ToString(), "-", "missing #pragma vertex / fragment");

            var sw = Stopwatch.StartNew();
            var enabled = new HashSet<string>(enabledKeywords ?? Array.Empty<string>());
            var vsKeywords = SelectKeywords(pass, enabled, ShaderStage.Vertex);
            var psKeywords = SelectKeywords(pass, enabled, ShaderStage.Fragment);
            string projectRoot = options.ProjectRoot ?? FindProjectRoot(shader.Path);
            string source = BuildSource(pass);
            var session = dxc.Value;

            string vsText = Preprocess(session, shader, pass, source, vsKeywords, ShaderStage.Vertex, projectRoot, stereo);
            string psText = Preprocess(session, shader, pass, source, psKeywords, ShaderStage.Fragment, projectRoot, stereo);
            bool instancing = vsKeywords.Contains("INSTANCING_ON");

            // Cache key: everything that decides the output.
            // (#line paths differ between programs' output folders; they don't change the DXIL.)
            string key = Hash(Version + "\0" + Profile + "\0" + ShaderTarget.Current + "\0" + pass.VertexEntry + "\0" + pass.FragmentEntry + "\0" + instancing + "\0" + (stereo ? "stereo\0" : "")
                + LineDirective.Replace(vsText, "") + "\0" + LineDirective.Replace(psText, ""));
            var allKeywords = new SortedSet<string>(vsKeywords, StringComparer.Ordinal);
            allKeywords.UnionWith(psKeywords);
            string cacheFile = cacheDir != null ? Path.Combine(cacheDir, key + ".bin") : null;
            if (cacheFile != null && File.Exists(cacheFile))
            {
                try
                {
                    using var r = new BinaryReader(File.OpenRead(cacheFile));
                    if (r.ReadString() == Version)
                    {
                        var cached = CompiledVariant.Read(r);
                        cached.FromCache = true;
                        cached.CompileMilliseconds = sw.Elapsed.TotalMilliseconds;
                        return cached;
                    }
                }
                catch (Exception) { /* a broken cache entry: recompile */ }
            }

            var warnings = new StringBuilder();
            var variant = new CompiledVariant { Keywords = new List<string>(allKeywords).ToArray() };
            CompileStage(session, shader, pass, vsText, ShaderStage.Vertex, pass.VertexEntry, instancing, stereo, variant, warnings, key);
            CompileStage(session, shader, pass, psText, ShaderStage.Fragment, pass.FragmentEntry, instancing, stereo, variant, warnings, key);
            if (stereo) CheckLinkage(shader, pass, variant);
            if (ShaderTarget.Current == ShaderBytecode.Spirv)
            {
                // Vulkan links the stages by location: the fragment inputs move to where the vertex shader wrote them.
                var vsIo = Spirv.ReadIo(variant.VertexDxil);
                variant.VertexDxil = Spirv.Link(variant.VertexDxil, vertex: true);
                variant.FragmentDxil = Spirv.Link(variant.FragmentDxil, vertex: false, vsIo.Outputs);
            }
            variant.Warnings = warnings.ToString();
            variant.CompileMilliseconds = sw.Elapsed.TotalMilliseconds;

            if (cacheFile != null)
            {
                try
                {
                    Directory.CreateDirectory(cacheDir);
                    string tmp = cacheFile + "." + Environment.CurrentManagedThreadId + ".tmp";
                    using (var w = new BinaryWriter(File.Create(tmp)))
                    {
                        w.Write(Version);
                        variant.Write(w);
                    }
                    File.Move(tmp, cacheFile, overwrite: true);
                }
                catch (IOException) { /* another process wrote it first */ }
                catch (UnauthorizedAccessException) { /* a read-only install: compiled again next time */ }
            }
            return variant;
        }

        void CompileStage(DxcSession session, ShaderAsset shader, ShaderPass pass, string text, ShaderStage stage, string entry, bool instancing, bool stereo,
            CompiledVariant variant, StringBuilder warnings, string key)
        {
            string stageName = stage == ShaderStage.Vertex ? "vertex" : "fragment";
            string profile = (stage == ShaderStage.Vertex ? "vs_" : "ps_") + Profile;
            HashSet<string> keep = null;
            for (int attempt = 0; ; attempt++)
            {
                var rw = HlslRewriter.Rewrite(text, stage, entry, instancing, keep, stereo);
                if (rw.Errors.Count > 0) throw new ShaderCompileException(shader.Name, pass.ToString(), stageName, string.Join("\n", rw.Errors));
                if (options.KeepSource && cacheDir != null)
                {
                    string dir = Path.Combine(cacheDir, "source");
                    Directory.CreateDirectory(dir);
                    File.WriteAllText(Path.Combine(dir, key + "." + stageName + ".hlsl"), rw.Source);
                }
                if (!session.Compile(rw.Source, shader.Path, rw.Entry, profile, out var dxil, out var reflBlob, out string errors))
                    throw new ShaderCompileException(shader.Name, pass.ToString(), stageName, Trim(errors));

                var refl = new StageReflection();
                var problems = new List<string>();
                session.Reflect(reflBlob, refl, stage == ShaderStage.Vertex, problems);
                if (refl.OtherResources.Count > 0) problems.Add("unsupported resources: " + string.Join(", ", refl.OtherResources));
                if (refl.NumUniformBuffers > 4) problems.Add($"{refl.NumUniformBuffers} uniform buffers (SDL allows 4 per stage): {string.Join(", ", refl.UniformBuffers.ConvertAll(b => b.Name))}");
                if (problems.Count > 0) throw new ShaderCompileException(shader.Name, pass.ToString(), stageName, string.Join("\n", problems));

                // Slots must be contiguous: when DXC dropped something unused, number again with only what's left.
                var used = new HashSet<string>();
                foreach (var b in refl.UniformBuffers) used.Add(b.Name);
                foreach (var t in refl.Textures) used.Add(t.Name);
                foreach (var s in rw.Textures) if (s.Dummy && refl.SamplerSlots.Contains(s.Slot)) used.Add(s.Name);
                if (attempt == 0 && Gappy(refl, rw)) { keep = used; continue; }

                foreach (var t in rw.Textures)
                {
                    var bound = refl.Textures.Find(x => x.Slot == t.Slot);
                    if (bound == null)
                    {
                        if (!t.Dummy || !refl.SamplerSlots.Contains(t.Slot)) continue;
                        bound = new TextureBinding { Name = t.Name, Slot = t.Slot, Dimension = TextureDimension.Tex2D, IsDummy = true };
                        refl.Textures.Add(bound);
                        warnings.Append(stageName).Append($": sampler '{t.Name}' is not used with a known texture; slot {t.Slot} needs a dummy texture\n");
                    }
                    bound.IsShadow = t.Shadow;
                    if (t.InlineSampler != null && HlslRewriter.ParseInline(t.InlineSampler, out var f, out var w))
                    {
                        bound.SamplerName = t.InlineSampler; bound.Filter = f; bound.Wrap = w;
                    }
                }
                refl.Textures.Sort((a, b) => a.Slot.CompareTo(b.Slot));
                refl.UniformBuffers.Sort((a, b) => a.Slot.CompareTo(b.Slot));
                foreach (var n in rw.Notes) warnings.Append(stageName).Append(": ").Append(n).Append('\n');
                string w2 = Trim(errors);
                if (w2.Length > 0) warnings.Append(stageName).Append(": ").Append(w2).Append('\n');

                if (ShaderTarget.Current == ShaderBytecode.Spirv)
                {
                    // DXIL above gave the reflection (same registers); the device takes SPIR-V of the same source.
                    if (!session.CompileSpirv(rw.Source, shader.Path, rw.Entry, profile, out var spv, out string spvErrors))
                        throw new ShaderCompileException(shader.Name, pass.ToString(), stageName + " (SPIR-V)", Trim(spvErrors));
                    if (options.KeepSource && cacheDir != null)
                        File.WriteAllBytes(Path.Combine(cacheDir, "source", key + "." + stageName + ".spv"), spv);
                    dxil = spv;
                }
                if (stage == ShaderStage.Vertex) { variant.VertexDxil = dxil; variant.Vertex = refl; variant.VsEntry = rw.Entry; }
                else { variant.FragmentDxil = dxil; variant.Fragment = refl; variant.PsEntry = rw.Entry; }
                return;
            }
        }

        /// <summary>The stereo wrappers append the eye to the shader's own varyings; D3D12 links the stages by register, so
        /// every fragment input that comes from the vertex shader (the eye included) must sit where the vertex shader
        /// wrote it. A variant that doesn't is refused (the renderer then draws that shader once per eye).</summary>
        static void CheckLinkage(ShaderAsset shader, ShaderPass pass, CompiledVariant v)
        {
            foreach (var input in v.Fragment.Varyings)
            {
                var output = v.Vertex.Varyings.Find(o => string.Equals(o.Semantic, input.Semantic, StringComparison.OrdinalIgnoreCase) && o.Index == input.Index);
                if (output == null)
                {
                    // values the rasterizer makes (SV_IsFrontFace, SV_SampleIndex, SV_PrimitiveID...) aren't linked
                    if (input.SystemValue != 0 && input.SystemValue != 1) continue;
                    throw new ShaderCompileException(shader.Name, pass.ToString(), "stereo", $"fragment input {input} has no vertex output");
                }
                if (output.Register != input.Register || (input.Mask & ~output.Mask) != 0)
                    throw new ShaderCompileException(shader.Name, pass.ToString(), "stereo", $"fragment input {input} doesn't line up with vertex output {output}");
            }
        }

        static bool Gappy(StageReflection refl, RewriteResult rw)
        {
            int texCount = 0, maxTex = -1;
            foreach (var t in refl.Textures) { texCount++; maxTex = Math.Max(maxTex, t.Slot); }
            foreach (var s in refl.SamplerSlots) if (!refl.Textures.Exists(t => t.Slot == s)) { texCount++; maxTex = Math.Max(maxTex, s); }
            int maxCb = -1;
            foreach (var b in refl.UniformBuffers) maxCb = Math.Max(maxCb, b.Slot);
            return maxTex + 1 != texCount || maxCb + 1 != refl.UniformBuffers.Count;
        }

        static string Trim(string s) => (s ?? "").Trim();

        // ---- source ---------------------------------------------------------------------

        /// <summary>Prelude + include blocks + program, with Unity-only directives neutralised.</summary>
        static string BuildSource(ShaderPass pass)
        {
            var sb = new StringBuilder();
            sb.Append("#include \"KettlePrelude.hlsl\"\n");
            if (pass.Kind == ProgramKind.Cg) sb.Append("#include \"HLSLSupport.cginc\"\n#include \"UnityShaderVariables.cginc\"\n");
            foreach (var block in pass.IncludeBlocks) sb.Append(CleanProgram(block)).Append('\n');
            sb.Append(CleanProgram(pass.ProgramSource)).Append('\n');
            return sb.ToString();
        }

        static string CleanProgram(string code)
        {
            var lines = code.Split('\n');
            for (int i = 0; i < lines.Length; i++)
            {
                string t = lines[i].TrimStart();
                if (!t.StartsWith("#")) continue;
                string d = t.Substring(1).TrimStart();
                if (d.StartsWith("pragma")) lines[i] = ""; // Unity pragmas are read by the parser
                else if (d.StartsWith("include_with_pragmas")) lines[i] = "#include" + d.Substring("include_with_pragmas".Length);
            }
            return string.Join("\n", lines);
        }

        string Preprocess(DxcSession session, ShaderAsset shader, ShaderPass pass, string source, List<string> keywords, ShaderStage stage, string projectRoot, bool stereo)
        {
            var defines = new List<string>();
            foreach (var k in keywords) defines.Add(k + "=1");
            if (stereo) defines.Add("UNITY_STEREO_INSTANCING_ENABLED=1");
            defines.Add(stage == ShaderStage.Vertex ? "SHADER_STAGE_VERTEX=1" : "SHADER_STAGE_FRAGMENT=1");
            string text = session.Preprocess(source, shader.Path, defines.ToArray(), req => ResolveInclude(req, projectRoot), out string errors);
            if (text == null) throw new ShaderCompileException(shader.Name, pass.ToString(), stage == ShaderStage.Vertex ? "vertex" : "fragment", Trim(errors));
            return CleanLineDirectives(text, projectRoot);
        }

        /// <summary>DXC names an included file by the path it asked for (the request joined to the
        /// includer's folder); point #line at the real file so errors name it.</summary>
        string CleanLineDirectives(string text, string projectRoot)
        {
            var sb = new StringBuilder(text.Length);
            int pos = 0;
            while (true)
            {
                int at = text.IndexOf("#line ", pos, StringComparison.Ordinal);
                if (at < 0) break;
                int q0 = text.IndexOf('"', at), eol = text.IndexOf('\n', at);
                if (eol < 0) eol = text.Length;
                int q1 = q0 >= 0 ? text.IndexOf('"', q0 + 1) : -1;
                if (q0 < 0 || q1 < 0 || q1 > eol) { sb.Append(text, pos, eol - pos); pos = eol; continue; }
                sb.Append(text, pos, q0 + 1 - pos);
                sb.Append(RealPath(text.Substring(q0 + 1, q1 - q0 - 1), projectRoot));
                pos = q1;
            }
            sb.Append(text, pos, text.Length - pos);
            return sb.ToString();
        }

        string RealPath(string requested, string projectRoot)
        {
            string r = requested.Replace('\\', '/');
            int at;
            string p = null;
            if ((at = r.IndexOf(UrpPrefix, StringComparison.OrdinalIgnoreCase)) >= 0) p = Path.Combine(includeDir, "URP", r.Substring(at + UrpPrefix.Length));
            else if ((at = r.IndexOf(CorePrefix, StringComparison.OrdinalIgnoreCase)) >= 0) p = Path.Combine(includeDir, "Core", r.Substring(at + CorePrefix.Length));
            else if (projectRoot != null && (at = r.LastIndexOf("Assets/", StringComparison.Ordinal)) >= 0) p = Path.Combine(projectRoot, r.Substring(at));
            if (p != null && !File.Exists(p)) p = Path.Combine(includeDir, Path.GetFileName(p));
            if (p == null && !File.Exists(r) && File.Exists(Path.Combine(includeDir, Path.GetFileName(r)))) p = Path.Combine(includeDir, Path.GetFileName(r));
            return p == null ? r : Path.GetFullPath(p).Replace('\\', '/');
        }

        // ---- includes --------------------------------------------------------------------

        const string UrpPrefix = "Packages/com.unity.render-pipelines.universal/";
        const string CorePrefix = "Packages/com.unity.render-pipelines.core/";

        /// <summary>Maps an include request (DXC passes it joined to the including file's folder) to a file:
        /// Unity's URP/Core package files → ours; "Assets/..." → the project; Unity's built-in .cginc
        /// names and our own files → the include folder.</summary>
        (string path, string text)? ResolveInclude(string requested, string projectRoot)
        {
            string r = requested.Replace('\\', '/');
            int at;
            if ((at = r.IndexOf(UrpPrefix, StringComparison.OrdinalIgnoreCase)) >= 0) return Ours(Path.Combine(includeDir, "URP", r.Substring(at + UrpPrefix.Length)), requested);
            if ((at = r.IndexOf(CorePrefix, StringComparison.OrdinalIgnoreCase)) >= 0) return Ours(Path.Combine(includeDir, "Core", r.Substring(at + CorePrefix.Length)), requested);
            if (projectRoot != null && (at = r.LastIndexOf("Assets/", StringComparison.Ordinal)) >= 0)
            {
                string p = Path.Combine(projectRoot, r.Substring(at));
                if (File.Exists(AssetFiles.Use(p))) return (p, File.ReadAllText(p));
            }
            if (Path.IsPathRooted(r) && File.Exists(r)) return (r, File.ReadAllText(AssetFiles.Use(r)));
            string name = Path.Combine(includeDir, Path.GetFileName(r));
            if (File.Exists(name)) return (name, File.ReadAllText(name));
            return null;
        }

        (string, string)? Ours(string path, string requested)
        {
            path = Path.GetFullPath(path);
            if (!File.Exists(path)) path = Path.Combine(includeDir, Path.GetFileName(path)); // our own helper files
            if (!File.Exists(path)) return null; // DXC reports "file not found": Kettle has no stand-in for it yet
            return (path, File.ReadAllText(path));
        }

        static string FindProjectRoot(string shaderPath)
        {
            if (shaderPath == null) return null;
            for (var d = new DirectoryInfo(Path.GetDirectoryName(Path.GetFullPath(shaderPath))); d != null; d = d.Parent)
                if (d.Name == "Assets") return d.Parent?.FullName;
            return null;
        }

        static string Hash(string s)
        {
            var bytes = SHA256.HashData(Encoding.UTF8.GetBytes(s));
            return Convert.ToHexString(bytes, 0, 16).ToLowerInvariant();
        }

        public void Dispose()
        {
            foreach (var d in dxc.Values) d.Dispose();
            dxc.Dispose();
        }
    }
}
