using System;
using System.Collections.Generic;

namespace Kettle.Shaders
{
    /// <summary>Reads the Unity #pragmas of a pass (its include blocks and its program).</summary>
    static class Pragmas
    {
        public static void Read(ShaderPass pass, ShaderAsset shader)
        {
            foreach (var block in pass.IncludeBlocks) ReadText(block, pass, shader);
            ReadText(pass.ProgramSource, pass, shader);
        }

        static void ReadText(string text, ShaderPass pass, ShaderAsset shader)
        {
            foreach (var raw in text.Split('\n'))
            {
                string line = raw.Trim();
                if (!line.StartsWith("#")) continue;
                line = line.Substring(1).TrimStart();
                if (!line.StartsWith("pragma ") && !line.StartsWith("pragma\t")) continue;
                line = line.Substring(6).Trim();
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) line = line.Substring(0, comment).Trim();
                var parts = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;
                Apply(parts, line, pass, shader);
            }
        }

        static void Apply(string[] parts, string line, ShaderPass pass, ShaderAsset shader)
        {
            string d = parts[0];
            switch (d)
            {
                case "vertex": pass.VertexEntry = Arg(parts, 1); return;
                case "fragment": pass.FragmentEntry = Arg(parts, 1); return;
                case "target": pass.Target = Arg(parts, 1); return;
                case "surface":
                    pass.Unsupported = "surface shader (#pragma surface)";
                    shader.Warnings.Add($"{pass}: #pragma surface is not supported");
                    return;
                case "multi_compile_instancing":
                    Add(pass, new KeywordGroup { Directive = d, Keywords = { "", "INSTANCING_ON" } });
                    return;
                case "multi_compile_fog":
                    Add(pass, new KeywordGroup { Directive = d, Keywords = { "", "FOG_LINEAR", "FOG_EXP", "FOG_EXP2" } });
                    return;
                case "multi_compile_shadowcaster":
                    Add(pass, new KeywordGroup { Directive = d, Keywords = { "SHADOWS_DEPTH", "SHADOWS_CUBE" } });
                    return;
                case "multi_compile_particles":
                    Add(pass, new KeywordGroup { Directive = d, Keywords = { "", "SOFTPARTICLES_ON" } });
                    return;
            }

            // multi_compile / shader_feature / dynamic_branch [_local] [_vertex|_fragment|...]
            string rest = d;
            bool feature;
            if (rest.StartsWith("multi_compile")) { feature = false; rest = rest.Substring("multi_compile".Length); }
            else if (rest.StartsWith("shader_feature")) { feature = true; rest = rest.Substring("shader_feature".Length); }
            else if (rest.StartsWith("dynamic_branch")) { feature = false; rest = rest.Substring("dynamic_branch".Length); }
            else { pass.OtherPragmas.Add(line); return; }

            bool local = false;
            if (rest.StartsWith("_local")) { local = true; rest = rest.Substring("_local".Length); }
            string stage = null;
            if (rest == "_vertex") stage = "vertex";
            else if (rest == "_fragment") stage = "fragment";
            else if (rest.Length > 0)
            {
                if (rest is "_hull" or "_domain" or "_geometry" or "_raytracing") return; // stages we never compile
                // multi_compile_fwdbase and the other built-in-pipeline shortcuts: nothing in URP.
                shader.Warnings.Add($"{pass}: ignored #pragma {d}");
                return;
            }

            var group = new KeywordGroup { Directive = d, Stage = stage, Local = local, IsFeature = feature };
            for (int i = 1; i < parts.Length; i++)
            {
                string k = parts[i];
                bool none = k.Trim('_').Length == 0; // "_", "__", "___"
                string kw = none ? "" : k;
                if (!group.Keywords.Contains(kw)) group.Keywords.Add(kw);
            }
            if (group.Keywords.Count == 0) return;
            // A single-keyword shader_feature has an implicit "off" variant.
            if (feature && group.Keywords.Count == 1 && group.Keywords[0].Length > 0) group.Keywords.Insert(0, "");
            Add(pass, group);
        }

        static void Add(ShaderPass pass, KeywordGroup g) => pass.KeywordGroups.Add(g);

        static string Arg(string[] parts, int i) => i < parts.Length ? parts[i] : null;
    }
}
