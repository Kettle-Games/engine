using System;
using System.Collections.Generic;
using System.Text;

namespace Kettle.Shaders
{
    public enum ShaderStage { Vertex, Fragment }

    sealed class RewrittenTexture
    {
        public string Name;
        public int Slot;
        public bool Shadow, Dummy;
        /// <summary>Inline sampler name (point/linear/clamp/repeat...) used with it, or null.</summary>
        public string InlineSampler;
    }

    sealed class RewriteResult
    {
        public string Source;
        public string Entry;
        public List<RewrittenTexture> Textures = new();
        public List<string> UniformBuffers = new();
        public List<string> Notes = new();
        public List<string> Errors = new();
    }

    /// <summary>Makes preprocessed Unity-style HLSL obey SDL3 GPU's D3D12 binding rules:
    /// <list type="bullet">
    /// <item>loose file-scope uniforms are gathered into <c>cbuffer KettleGlobals</c>;</item>
    /// <item>every cbuffer gets <c>register(bN, space1|3)</c>;</item>
    /// <item>every texture gets <c>register(tN, space0|2)</c> and its own sampler at sN (comparison
    /// sampler for shadow maps); the shader's named samplers are rewritten to the paired one of the
    /// texture they sample, and CG <c>sampler2D</c>/<c>tex2D</c> become texture + paired sampler;</item>
    /// <item>vertex inputs POSITION/NORMAL/TANGENT/COLOR become TEXCOORD4..7 and the vertex entry is
    /// wrapped (<c>kettle_vertex</c>) to take the per-instance matrix at TEXCOORD8..11 under instancing.</item>
    /// </list>
    /// Slots follow declaration order. With <c>keep</c> (names that survived DXC's dead-code removal)
    /// only those get low slots, so the final numbering is contiguous.</summary>
    sealed class HlslRewriter
    {
        public const string SamplerSuffix = "_KSampler";
        public const string VertexWrapper = "kettle_vertex";
        public const string FragmentWrapper = "kettle_fragment";
        /// <summary>Instanced stereo: the flat varying that carries the eye from the vertex to the fragment wrapper.</summary>
        public const string StereoEyeSemantic = "KETTLE_STEREO_EYE";

        static readonly HashSet<string> TextureTypes = new() { "Texture1D", "Texture1DArray", "Texture2D", "Texture2DArray", "Texture3D", "TextureCube", "TextureCubeArray", "Texture2DMS", "Texture2DMSArray" };
        static readonly HashSet<string> SamplerTypes = new() { "SamplerState", "SamplerComparisonState", "sampler", "sampler_state" };
        static readonly Dictionary<string, string> CgSamplerTypes = new()
        {
            { "sampler2D", "Texture2D" }, { "sampler2D_float", "Texture2D" }, { "sampler2D_half", "Texture2D" },
            { "sampler3D", "Texture3D" }, { "samplerCUBE", "TextureCube" }, { "samplerCUBE_float", "TextureCube" }, { "samplerCUBE_half", "TextureCube" },
        };
        static readonly HashSet<string> OtherResourceTypes = new() { "Buffer", "StructuredBuffer", "ByteAddressBuffer", "RWBuffer", "RWStructuredBuffer", "RWByteAddressBuffer", "RWTexture2D", "RWTexture3D", "RWTexture2DArray", "AppendStructuredBuffer", "ConsumeStructuredBuffer", "ConstantBuffer" };
        static readonly HashSet<string> Modifiers = new() { "static", "const", "uniform", "extern", "volatile", "shared", "groupshared", "precise", "row_major", "column_major", "nointerpolation", "inline" };
        static readonly string[] CgSampleFunctions = { "tex2D", "tex2Dlod", "tex2Dbias", "tex2Dgrad", "tex2Dproj", "tex3D", "tex3Dlod", "texCUBE", "texCUBElod", "texCUBEbias" };

        sealed class TexDecl
        {
            public string Name, Type;
            public int Start, End, NameIdx;   // statement range (End = ';')
            public bool Cg, Shadow, Array;
            public string InlineSampler;
            public int Order;
        }

        sealed class SamplerDecl
        {
            public string Name;
            public int Start, End, NameIdx;
            public bool Comparison, Unresolved;
            public int Order, Uses;
        }

        sealed class CBufferDecl { public string Name; public int NameIdx, Position; public int RegStart = -1, RegEnd = -1; }
        sealed class GlobalGroup { public int Position; public string Name; public StringBuilder Decls = new(); }
        sealed class FunctionDecl { public string Name; public int Start, NameIdx, ParenOpen, ParenClose, BodyOpen; }

        readonly HlslTokens T;
        readonly ShaderStage stage;
        readonly string entry;
        readonly bool instancing, stereo;
        readonly ISet<string> keep;
        readonly RewriteResult result = new();
        readonly int texSpace, cbSpace;

        readonly Dictionary<string, (int open, int close)> structs = new();
        readonly List<FunctionDecl> functions = new();
        readonly Dictionary<string, TexDecl> textures = new();
        readonly Dictionary<string, SamplerDecl> samplers = new();
        readonly List<CBufferDecl> cbuffers = new();
        readonly List<GlobalGroup> groups = new();
        readonly HashSet<string> declaredSinceGroup = new();
        readonly HashSet<int> declarationNameTokens = new();
        int resourceOrder;

        HlslRewriter(string text, ShaderStage stage, string entry, bool instancing, bool stereo, ISet<string> keep)
        {
            T = new HlslTokens(text);
            this.stage = stage;
            this.entry = entry;
            this.instancing = instancing;
            this.stereo = stereo;
            this.keep = keep;
            texSpace = stage == ShaderStage.Vertex ? 0 : 2;
            cbSpace = stage == ShaderStage.Vertex ? 1 : 3;
        }

        public static RewriteResult Rewrite(string preprocessed, ShaderStage stage, string entry, bool instancing, ISet<string> keep = null, bool stereo = false)
        {
            var r = new HlslRewriter(preprocessed, stage, entry, instancing, stereo, keep);
            r.Run();
            return r.result;
        }

        void Run()
        {
            ParseFileScope();
            ResolveSamplers();
            RewriteCgSamplers();
            AssignTextureSlots();
            AssignBufferSlots();
            if (stage == ShaderStage.Vertex) WrapVertexEntry(); else FixFragmentEntry();
            result.Source = T.Emit() + wrapper;
        }

        // ---- file-scope parse -----------------------------------------------------------

        void ParseFileScope()
        {
            int i = 0;
            while (i < T.Count)
            {
                string w = T[i];
                if (w == ";") { i++; continue; }
                if (w == "struct") { i = ParseStruct(i); continue; }
                if (w == "cbuffer" || w == "tbuffer") { i = ParseCBuffer(i); continue; }
                if (w == "typedef")
                {
                    int e = i; while (e < T.Count && T[e] != ";") e++;
                    declaredSinceGroup.Add(T[e - 1]);
                    i = e + 1; continue;
                }
                i = ParseStatement(i);
            }
        }

        int ParseStruct(int i)
        {
            string name = T[i + 1];
            int open = i + 2;
            if (T[open] != "{") { while (open < T.Count && T[open] != "{" && T[open] != ";") open++; }
            if (T[open] == ";") return open + 1; // forward declaration
            int close = T.Match(open);
            structs[name] = (open, close);
            declaredSinceGroup.Add(name);
            int e = close + 1;
            while (e < T.Count && T[e] != ";") e++;
            return e + 1;
        }

        int ParseCBuffer(int i)
        {
            var cb = new CBufferDecl { Name = T[i + 1], NameIdx = i + 1, Position = i };
            int j = i + 2;
            if (T[j] == ":") { cb.RegStart = j; while (T[j] != "{") j++; cb.RegEnd = j - 1; }
            while (j < T.Count && T[j] != "{") j++;
            cbuffers.Add(cb);
            int close = T.Match(j);
            for (int k = j + 1; k < close; k++) if (T.IsIdent(k) && (T[k + 1] == ";" || T[k + 1] == "[" || T[k + 1] == ",")) declaredSinceGroup.Add(T[k]);
            int e = close + 1;
            if (T[e] == ";") e++;
            return e;
        }

        int ParseStatement(int s)
        {
            bool sawEq = false;
            int firstParen = -1;
            int j = s;
            while (j < T.Count)
            {
                string t = T[j];
                if (t == "[" ) { j = T.Match(j) + 1; continue; }
                if (t == "(")
                {
                    if (firstParen < 0 && !sawEq) firstParen = j;
                    j = T.Match(j) + 1; continue;
                }
                if (t == "=") sawEq = true;
                if (t == "{")
                {
                    if (sawEq) { j = T.Match(j) + 1; continue; }
                    int close = T.Match(j);
                    if (firstParen > s)
                    {
                        var f = new FunctionDecl { Name = T[firstParen - 1], Start = s, NameIdx = firstParen - 1, ParenOpen = firstParen, ParenClose = T.Match(firstParen), BodyOpen = j };
                        functions.Add(f);
                        declaredSinceGroup.Add(f.Name);
                    }
                    return close + 1;
                }
                if (t == ";")
                {
                    if (firstParen > s && !sawEq) declaredSinceGroup.Add(T[firstParen - 1]); // prototype
                    else Declaration(s, j);
                    return j + 1;
                }
                j++;
            }
            return j;
        }

        /// <summary>A file-scope declaration s..semi (semi = the ';').</summary>
        void Declaration(int s, int semi)
        {
            int k = s;
            bool isStatic = false, isConst = false, hasInit = false;
            while (k < semi && Modifiers.Contains(T[k]))
            {
                if (T[k] == "static" || T[k] == "groupshared") isStatic = true;
                if (T[k] == "const") isConst = true;
                k++;
            }
            for (int q = k; q < semi; q++) if (T[q] == "=") hasInit = true;
            int typeStart = k;
            string type = T[k++];
            if (T[k] == "<") k = MatchAngle(k) + 1;
            int typeEnd = k - 1;

            // declarators k..semi-1 split on top-level commas
            var decls = new List<(int start, int end)>();
            int d0 = k, depth = 0;
            for (int q = k; q < semi; q++)
            {
                string t = T[q];
                if (t == "(" || t == "[" || t == "{") depth++;
                else if (t == ")" || t == "]" || t == "}") depth--;
                else if (t == "," && depth == 0) { decls.Add((d0, q - 1)); d0 = q + 1; }
            }
            decls.Add((d0, semi - 1));

            if (isStatic)
            {
                foreach (var d in decls) declaredSinceGroup.Add(T[d.start]);
                return;
            }
            if (isConst && hasInit)
            {
                // A file-scope "const float X = 1;" is meant as a constant; HLSL would make it a uniform.
                T.InsertBefore(s, "static ");
                foreach (var d in decls) declaredSinceGroup.Add(T[d.start]);
                return;
            }

            bool isTexture = TextureTypes.Contains(type);
            bool isCg = CgSamplerTypes.ContainsKey(type);
            if (isTexture || isCg)
            {
                foreach (var d in decls)
                {
                    var td = new TexDecl
                    {
                        Name = T[d.start], NameIdx = d.start, Start = s, End = semi, Cg = isCg,
                        Type = isCg ? CgSamplerTypes[type] : T.Join(typeStart, typeEnd),
                        Array = T[d.start + 1] == "[", Order = resourceOrder++,
                    };
                    if (td.Array) { result.Notes.Add($"texture array '{td.Name}[]' is not supported; left unbound"); continue; }
                    textures[td.Name] = td;
                    declarationNameTokens.Add(d.start);
                }
                return;
            }
            if (SamplerTypes.Contains(type))
            {
                foreach (var d in decls)
                {
                    samplers[T[d.start]] = new SamplerDecl { Name = T[d.start], NameIdx = d.start, Start = s, End = semi, Comparison = type == "SamplerComparisonState", Order = resourceOrder++ };
                    declarationNameTokens.Add(d.start);
                }
                return;
            }
            if (OtherResourceTypes.Contains(type) || type.StartsWith("RW"))
            {
                result.Notes.Add($"resource '{type} {T[decls[0].start]}' is not supported by the binding rewrite");
                return;
            }

            // A loose uniform: into the globals cbuffer.
            var referenced = new List<string>();
            for (int q = typeStart; q <= typeEnd; q++) if (T.IsIdent(q)) referenced.Add(T[q]);
            var sb = new StringBuilder();
            for (int q = s; q < typeStart; q++)
                if (T[q] == "row_major" || T[q] == "column_major" || T[q] == "precise") sb.Append(T[q]).Append(' ');
            sb.Append(T.Join(typeStart, typeEnd)).Append(' ');
            for (int n = 0; n < decls.Count; n++)
            {
                var (ds, de) = decls[n];
                if (n > 0) sb.Append(", ");
                sb.Append(T[ds]);
                int q = ds + 1;
                while (q <= de && T[q] == "[")
                {
                    int close = T.Match(q);
                    for (int a = q + 1; a < close; a++) if (T.IsIdent(a)) referenced.Add(T[a]);
                    sb.Append(T.Join(q, close).Replace(" ", ""));
                    q = close + 1;
                }
                if (q <= de && T[q] == "=") result.Notes.Add($"initial value of uniform '{T[ds]}' ignored (the renderer sets it)");
            }
            sb.Append(';');

            bool split = groups.Count == 0;
            foreach (var id in referenced) if (declaredSinceGroup.Contains(id)) split = true;
            if (split)
            {
                groups.Add(new GlobalGroup { Position = s, Name = groups.Count == 0 ? "KettleGlobals" : "KettleGlobals" + groups.Count });
                declaredSinceGroup.Clear();
            }
            groups[groups.Count - 1].Decls.Append("    ").Append(sb).Append('\n');
            T.Delete(s, semi);
        }

        int MatchAngle(int open)
        {
            int depth = 0;
            for (int i = open; i < T.Count; i++)
            {
                if (T[i] == "<") depth++;
                else if (T[i] == ">" && --depth == 0) return i;
            }
            return open;
        }

        // ---- samplers ------------------------------------------------------------------

        void ResolveSamplers()
        {
            // Shadow maps: sampled with SampleCmp* anywhere.
            for (int i = 0; i + 2 < T.Count; i++)
                if (textures.TryGetValue(T[i], out var td) && T[i + 1] == "." && T[i + 2].StartsWith("SampleCmp", StringComparison.Ordinal)) td.Shadow = true;
            for (int i = 0; i + 2 < T.Count; i++)
                if (textures.TryGetValue(T[i], out var td) && T[i + 1] == "." && T[i + 2].StartsWith("GatherCmp", StringComparison.Ordinal)) td.Shadow = true;

            for (int i = 0; i < T.Count; i++)
            {
                if (!T.IsIdent(i) || !samplers.TryGetValue(T[i], out var sd)) continue;
                if (declarationNameTokens.Contains(i) || T[i - 1] == ".") continue;
                sd.Uses++;
                string tex = null;
                bool direct = false;
                if (T[i - 1] == "(" && T[i - 3] == "." && textures.ContainsKey(T[i - 4]) && !textures[T[i - 4]].Cg) { tex = T[i - 4]; direct = true; }
                else if (T[i - 1] == "," && textures.ContainsKey(T[i - 2]) && !textures[T[i - 2]].Cg && (T[i - 3] == "(" || T[i - 3] == ",")) { tex = T[i - 2]; direct = true; }
                else if (sd.Name.StartsWith("sampler", StringComparison.Ordinal) && textures.TryGetValue(sd.Name.Substring(7), out var own) && !own.Cg) tex = own.Name;

                if (tex == null) { sd.Unresolved = true; continue; }
                var t = textures[tex];
                T.Replace(i, tex + SamplerSuffix);
                if (direct && sd.Comparison) t.Shadow = true;
                bool ownSampler = sd.Name == "sampler" + tex;
                bool namesTexture = sd.Name.StartsWith("sampler", StringComparison.Ordinal) && textures.ContainsKey(sd.Name.Substring(7));
                if (!ownSampler && !namesTexture && t.InlineSampler == null && ParseInline(sd.Name, out _, out _)) t.InlineSampler = sd.Name;
            }

            foreach (var sd in samplers.Values)
            {
                if (sd.Unresolved) continue; // keeps its declaration and gets a slot of its own (a dummy texture is bound there)
                // Delete each sampler declaration statement once (it may declare several).
                bool all = true;
                foreach (var other in samplers.Values) if (other.Start == sd.Start && other.Unresolved) all = false;
                if (all) T.Delete(sd.Start, sd.End);
            }
        }

        /// <summary>Unity's inline sampler names: filter (point/linear/trilinear) and wrap (clamp/repeat/mirror/mirroronce).</summary>
        public static bool ParseInline(string name, out SamplerFilter filter, out SamplerWrap wrap)
        {
            string n = name.ToLowerInvariant();
            filter = n.Contains("trilinear") ? SamplerFilter.Trilinear : n.Contains("linear") ? SamplerFilter.Linear : n.Contains("point") ? SamplerFilter.Point : SamplerFilter.FromTexture;
            wrap = n.Contains("mirroronce") ? SamplerWrap.MirrorOnce : n.Contains("mirror") ? SamplerWrap.Mirror : n.Contains("clamp") ? SamplerWrap.Clamp : n.Contains("repeat") ? SamplerWrap.Repeat : SamplerWrap.FromTexture;
            return filter != SamplerFilter.FromTexture || wrap != SamplerWrap.FromTexture;
        }

        /// <summary>CG: a sampler2D passed as an argument brings its paired sampler along;
        /// tex2D(...) and friends call our helpers that take (texture, sampler, ...).</summary>
        void RewriteCgSamplers()
        {
            for (int i = 0; i < T.Count; i++)
            {
                if (!T.IsIdent(i)) continue;
                if (Array.IndexOf(CgSampleFunctions, T[i]) >= 0 && T[i + 1] == "(" && T[i - 1] != ".") { T.Replace(i, "kettle_" + T[i]); continue; }
                if (!textures.TryGetValue(T[i], out var td) || !td.Cg || declarationNameTokens.Contains(i) || T[i - 1] == ".") continue;
                if ((T[i - 1] == "(" || T[i - 1] == ",") && (T[i + 1] == "," || T[i + 1] == ")"))
                    T.InsertAfter(i, ", " + td.Name + SamplerSuffix);
            }
        }

        // ---- slots -----------------------------------------------------------------

        bool Kept(string name) => keep == null || keep.Contains(name);

        void AssignTextureSlots()
        {
            // Textures and unresolved samplers share the t/s numbering, in declaration order.
            var items = new List<(int order, TexDecl tex, SamplerDecl smp)>();
            foreach (var t in textures.Values) items.Add((t.Order, t, null));
            foreach (var s in samplers.Values) if (s.Unresolved) items.Add((s.Order, null, s));
            items.Sort((a, b) => a.order.CompareTo(b.order));

            int next = 0, spare = 64;
            var byStatement = new Dictionary<int, StringBuilder>();
            foreach (var (_, tex, smp) in items)
            {
                string name = tex?.Name ?? smp.Name;
                int slot = Kept(name) ? next++ : spare++;
                if (tex != null)
                {
                    string samplerType = tex.Shadow ? "SamplerComparisonState" : "SamplerState";
                    string decl = $"{tex.Type} {tex.Name} : register(t{slot}, space{texSpace}); {samplerType} {tex.Name}{SamplerSuffix} : register(s{slot}, space{texSpace}); ";
                    if (!byStatement.TryGetValue(tex.Start, out var sb)) byStatement[tex.Start] = sb = new StringBuilder();
                    sb.Append(decl);
                    if (Kept(name)) result.Textures.Add(new RewrittenTexture { Name = tex.Name, Slot = slot, Shadow = tex.Shadow, InlineSampler = tex.InlineSampler });
                }
                else
                {
                    T.InsertAfter(smp.NameIdx, $" : register(s{slot}, space{texSpace})");
                    if (Kept(name)) result.Textures.Add(new RewrittenTexture { Name = smp.Name, Slot = slot, Dummy = true, Shadow = smp.Comparison, InlineSampler = ParseInline(smp.Name, out _, out _) ? smp.Name : null });
                }
            }
            var done = new HashSet<int>();
            foreach (var t in textures.Values)
            {
                if (!done.Add(t.Start)) continue;
                T.Delete(t.Start, t.End);
                T.InsertBefore(t.Start, byStatement[t.Start].ToString());
            }
        }

        void AssignBufferSlots()
        {
            var items = new List<(int pos, CBufferDecl cb, GlobalGroup g)>();
            foreach (var c in cbuffers) items.Add((c.Position, c, null));
            foreach (var g in groups) items.Add((g.Position, null, g));
            items.Sort((a, b) => a.pos.CompareTo(b.pos));
            int next = 0, spare = 14;
            foreach (var (_, cb, g) in items)
            {
                string name = cb?.Name ?? g.Name;
                int slot = Kept(name) ? next++ : spare++;
                if (Kept(name)) result.UniformBuffers.Add(name);
                string reg = $" : register(b{slot}, space{cbSpace})";
                if (cb != null)
                {
                    if (cb.RegStart >= 0) T.Delete(cb.RegStart, cb.RegEnd);
                    T.InsertAfter(cb.NameIdx, reg);
                }
                else T.InsertBefore(g.Position, $"cbuffer {g.Name}{reg}\n{{\n{g.Decls}}};\n");
            }
        }

        // ---- entry points ---------------------------------------------------------------

        string wrapper = "";

        FunctionDecl FindFunction(string name) => functions.Find(f => f.Name == name);

        static string RemapSemantic(string sem, out bool unsupported)
        {
            unsupported = false;
            switch (sem.ToUpperInvariant())
            {
                case "POSITION": case "POSITION0": return "TEXCOORD4";
                case "NORMAL": case "NORMAL0": return "TEXCOORD5";
                case "TANGENT": case "TANGENT0": return "TEXCOORD6";
                case "COLOR": case "COLOR0": return "TEXCOORD7";
                case "TEXCOORD0": case "TEXCOORD1": case "TEXCOORD2": case "TEXCOORD3": return sem.ToUpperInvariant();
            }
            if (sem.StartsWith("SV_", StringComparison.OrdinalIgnoreCase)) return sem;
            unsupported = true;
            return sem;
        }

        void WrapVertexEntry()
        {
            var f = FindFunction(entry);
            if (f == null) { result.Errors.Add($"vertex entry point '{entry}' not found"); result.Entry = entry; return; }

            var paramTexts = new List<string>();
            var names = new List<string>();
            var remapped = new HashSet<string>();
            var outs = new List<(string name, string sem, List<string> types)>();
            bool readsInstanceId = false;
            foreach (var (ps, pe) in SplitParams(f.ParenOpen, f.ParenClose))
            {
                bool isOut = false;
                int colon = -1;
                for (int q = ps; q <= pe; q++)
                {
                    if (T[q] == "out" || T[q] == "inout") isOut = T[q] == "out";
                    if (T[q] == ":" && colon < 0) colon = q;
                }
                int nameIdx = colon > 0 ? colon - 1 : pe;
                while (T[nameIdx] == "]") nameIdx = MatchBack(nameIdx) - 1;
                names.Add(T[nameIdx]);
                string text;
                if (colon > 0 && !isOut)
                {
                    string sem = RemapSemantic(T[colon + 1], out bool bad);
                    if (bad) result.Errors.Add($"vertex input semantic '{T[colon + 1]}' is not in Kettle's vertex layout");
                    if (sem.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)) readsInstanceId = true;
                    text = T.Join(ps, colon) + " " + sem;
                }
                else text = T.Join(ps, pe);
                paramTexts.Add(text);
                if (isOut)
                {
                    var types = new List<string>();
                    for (int q = ps; q < nameIdx; q++) if (T.IsIdent(q)) types.Add(T[q]);
                    outs.Add((T[nameIdx], colon > 0 ? T[colon + 1] : null, types));
                }

                // A struct taken as input: remap its members' semantics in place.
                for (int q = ps; q < nameIdx; q++)
                    if (!isOut && structs.TryGetValue(T[q], out var body) && remapped.Add(T[q]))
                        for (int m = body.open + 1; m < body.close; m++)
                            if (T[m] == ":" && T.IsIdent(m + 1) && (T[m + 2] == ";" || T[m + 2] == "["))
                            {
                                string sem = RemapSemantic(T[m + 1], out bool bad);
                                if (bad) result.Errors.Add($"vertex input semantic '{T[m + 1]}' ({T[q]}.{T[m - 1]}) is not in Kettle's vertex layout");
                                else if (sem != T[m + 1]) T.Replace(m + 1, sem);
                                if (sem.Equals("SV_InstanceID", StringComparison.OrdinalIgnoreCase)) readsInstanceId = true;
                            }
            }

            int ret0 = f.Start;
            while (T[ret0] == "[") ret0 = T.Match(ret0) + 1;
            var retType = new StringBuilder();
            for (int q = ret0; q < f.NameIdx; q++) if (T[q] != "inline" && T[q] != "static") retType.Append(T[q]).Append(' ');
            string retSem = T[f.ParenClose + 1] == ":" ? " : " + T.Join(f.ParenClose + 2, f.BodyOpen - 1) : "";

            bool inst = instancing && HasIdent("kettle_SetupInstanceMatrix");
            if (inst)
                for (int c = 0; c < 4; c++) paramTexts.Add($"float4 kettle_instance{c} : TEXCOORD{ShaderConventions.InstanceLocation0 + c}");
            if (stereo) { WrapVertexStereo(paramTexts, names, outs, retType.ToString().Trim(), retSem, inst, readsInstanceId); return; }
            var sb = new StringBuilder();
            sb.Append("\n// Kettle: vertex entry wrapper (vertex layout remap, instance stream)\n");
            sb.Append(retType).Append(VertexWrapper).Append('(').Append(string.Join(", ", paramTexts)).Append(')').Append(retSem).Append("\n{\n");
            if (inst) sb.Append("    kettle_SetupInstanceMatrix(kettle_instance0, kettle_instance1, kettle_instance2, kettle_instance3);\n");
            sb.Append("    ").Append(retType.ToString().Trim() == "void" ? "" : "return ").Append(entry).Append('(').Append(string.Join(", ", names)).Append(");\n}\n");
            wrapper = sb.ToString();
            result.Entry = VertexWrapper;
        }

        static bool IsSvPosition(string sem) => sem != null && sem.Equals("SV_POSITION", StringComparison.OrdinalIgnoreCase);
        // a vertex output written as POSITION is the clip position too (DXC takes the old name)
        static bool IsClipPosition(string sem) => IsSvPosition(sem) || (sem != null && (sem.Equals("POSITION", StringComparison.OrdinalIgnoreCase) || sem.Equals("POSITION0", StringComparison.OrdinalIgnoreCase)));

        /// <summary>The member of struct <paramref name="type"/> written as SV_POSITION, or null.</summary>
        string PositionMember(string type)
        {
            if (!structs.TryGetValue(type, out var body)) return null;
            for (int m = body.open + 1; m < body.close; m++)
                if (T[m] == ":" && IsClipPosition(T[m + 1]) && T.IsIdent(m - 1)) return T[m - 1];
            return null;
        }

        /// <summary>Instanced stereo (see KettleInput.hlsl): the wrapper takes SV_InstanceID, sets the eye (instance &amp; 1)
        /// before the shader's vertex function runs, then moves its clip position into the eye's half of the double-wide
        /// target, clips at the middle (SV_ClipDistance0) and passes the eye on as a flat varying for the fragment
        /// wrapper. Outputs go through out parameters, the eye first (so it packs into the first register in both stages,
        /// whatever the fragment shader leaves out), then the shader's own, then the clip distance.</summary>
        void WrapVertexStereo(List<string> paramTexts, List<string> names, List<(string name, string sem, List<string> types)> outs,
            string ret, string retSem, bool inst, bool readsInstanceId)
        {
            result.Entry = VertexWrapper;
            if (readsInstanceId) { result.Errors.Add("stereo: the vertex shader reads SV_InstanceID itself"); return; }
            if (!HasIdent("kettle_StereoEye")) { result.Errors.Add("stereo: the shader doesn't include Kettle's KettleInput.hlsl"); return; }
            bool returns = ret != "void";
            string pos = null;
            if (returns)
            {
                string sem = retSem.Trim().TrimStart(':').Trim();
                pos = IsClipPosition(sem) ? "kettle_out" : PositionMember(ret) is string m ? "kettle_out." + m : null;
            }
            else
                foreach (var o in outs)
                {
                    if (IsClipPosition(o.sem)) pos = o.name;
                    else foreach (var t in o.types) if (PositionMember(t) is string m) { pos = o.name + "." + m; break; }
                    if (pos != null) break;
                }
            if (pos == null) { result.Errors.Add("stereo: no SV_POSITION output found"); return; }

            var all = new List<string> { $"out nointerpolation uint kettle_eyeOut : {StereoEyeSemantic}" };
            all.AddRange(paramTexts);
            all.Add("uint kettle_instanceID : SV_InstanceID");
            if (returns) all.Add($"out {ret} kettle_out{retSem}");
            all.Add("out float kettle_clip : SV_ClipDistance0");
            var sb = new StringBuilder();
            sb.Append("\n// Kettle: vertex entry wrapper (vertex layout remap, instance stream, instanced stereo)\n");
            sb.Append("void ").Append(VertexWrapper).Append('(').Append(string.Join(", ", all)).Append(")\n{\n");
            sb.Append("    kettle_StereoEye = kettle_instanceID & 1u;\n");
            if (inst) sb.Append("    kettle_SetupInstanceMatrix(kettle_instance0, kettle_instance1, kettle_instance2, kettle_instance3);\n");
            sb.Append("    ").Append(returns ? "kettle_out = " : "").Append(entry).Append('(').Append(string.Join(", ", names)).Append(");\n");
            sb.Append("    float4 kettle_p = ").Append(pos).Append(";\n");
            sb.Append("    kettle_clip = kettle_StereoEye == 0u ? kettle_p.w - kettle_p.x : kettle_p.w + kettle_p.x;\n");
            sb.Append("    ").Append(pos).Append(".x = kettle_p.x * 0.5 + (kettle_StereoEye == 0u ? -0.5 : 0.5) * kettle_p.w;\n");
            sb.Append("    kettle_eyeOut = kettle_StereoEye;\n}\n");
            wrapper = sb.ToString();
        }

        void FixFragmentEntry()
        {
            result.Entry = entry;
            var f = FindFunction(entry);
            if (f == null) { result.Errors.Add($"fragment entry point '{entry}' not found"); return; }
            if (T[f.ParenClose + 1] == ":" && (T[f.ParenClose + 2].Equals("COLOR", StringComparison.OrdinalIgnoreCase) || T[f.ParenClose + 2].Equals("COLOR0", StringComparison.OrdinalIgnoreCase)))
                T.Replace(f.ParenClose + 2, "SV_Target");
            if (stereo) WrapFragmentStereo(f);
        }

        /// <summary>Instanced stereo: a fragment wrapper that takes the eye (the flat varying the vertex wrapper writes) as its
        /// first input, sets kettle_StereoEye, moves SV_Position back into the eye's own pixels (the right eye draws one
        /// eye width on, in the double-wide target) and calls the shader's fragment function.</summary>
        void WrapFragmentStereo(FunctionDecl f)
        {
            if (!HasIdent("kettle_StereoEye")) { result.Errors.Add("stereo: the shader doesn't include Kettle's KettleInput.hlsl"); return; }
            var texts = new List<string> { $"nointerpolation uint kettle_eyeIn : {StereoEyeSemantic}" };
            var names = new List<string>();
            var positions = new List<string>();
            foreach (var (ps, pe) in SplitParams(f.ParenOpen, f.ParenClose))
            {
                int colon = -1;
                bool isOut = false;
                for (int q = ps; q <= pe; q++)
                {
                    if (T[q] == "out" || T[q] == "inout") isOut = true;
                    if (T[q] == ":" && colon < 0) colon = q;
                }
                int nameIdx = colon > 0 ? colon - 1 : pe;
                while (T[nameIdx] == "]") nameIdx = MatchBack(nameIdx) - 1;
                names.Add(T[nameIdx]);
                texts.Add(T.Join(ps, pe));
                if (isOut) continue;
                if (colon > 0 && (IsSvPosition(T[colon + 1]) || T[colon + 1].Equals("VPOS", StringComparison.OrdinalIgnoreCase))) positions.Add(T[nameIdx]);
                else for (int q = ps; q < nameIdx; q++) if (T.IsIdent(q) && PositionMember(T[q]) is string m) { positions.Add(T[nameIdx] + "." + m); break; }
            }
            int ret0 = f.Start;
            while (T[ret0] == "[") ret0 = T.Match(ret0) + 1;
            var retType = new StringBuilder();
            for (int q = ret0; q < f.NameIdx; q++) if (T[q] != "inline" && T[q] != "static") retType.Append(T[q]).Append(' ');
            string ret = retType.ToString().Trim();
            string retSem = T[f.ParenClose + 1] == ":" ? " : " + T.Join(f.ParenClose + 2, f.BodyOpen - 1) : "";
            // (FixFragmentEntry's COLOR → SV_Target edit isn't visible to Join, which reads the original tokens)
            if (retSem.Equals(" : COLOR", StringComparison.OrdinalIgnoreCase) || retSem.Equals(" : COLOR0", StringComparison.OrdinalIgnoreCase)) retSem = " : SV_Target";
            var sb = new StringBuilder();
            sb.Append("\n// Kettle: fragment entry wrapper (instanced stereo: the eye)\n");
            sb.Append(ret).Append(' ').Append(FragmentWrapper).Append('(').Append(string.Join(", ", texts)).Append(')').Append(retSem).Append("\n{\n");
            sb.Append("    kettle_StereoEye = kettle_eyeIn;\n");
            foreach (var pos in positions) sb.Append("    ").Append(pos).Append(".x -= kettle_StereoEye * _ScreenParams.x;\n");
            sb.Append("    ").Append(ret == "void" ? "" : "return ").Append(entry).Append('(').Append(string.Join(", ", names)).Append(");\n}\n");
            wrapper = sb.ToString();
            result.Entry = FragmentWrapper;
        }

        List<(int, int)> SplitParams(int open, int close)
        {
            var list = new List<(int, int)>();
            if (close == open + 1 || (close == open + 2 && T[open + 1] == "void")) return list;
            int start = open + 1, depth = 0;
            for (int q = open + 1; q < close; q++)
            {
                string t = T[q];
                if (t == "(" || t == "[" || t == "<") depth++;
                else if (t == ")" || t == "]" || t == ">") depth--;
                else if (t == "," && depth == 0) { list.Add((start, q - 1)); start = q + 1; }
            }
            list.Add((start, close - 1));
            return list;
        }

        int MatchBack(int close)
        {
            int depth = 0;
            for (int i = close; i >= 0; i--)
            {
                if (T[i] == "]") depth++;
                else if (T[i] == "[" && --depth == 0) return i;
            }
            return 0;
        }

        bool HasIdent(string name)
        {
            for (int i = 0; i < T.Count; i++) if (T[i] == name) return true;
            return false;
        }
    }
}
