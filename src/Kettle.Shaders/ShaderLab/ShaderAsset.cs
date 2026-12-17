using System.Collections.Generic;

namespace Kettle.Shaders
{
    /// <summary>A parsed ShaderLab <c>.shader</c> file.</summary>
    public sealed class ShaderAsset
    {
        public string Name;
        /// <summary>Absolute path of the .shader file (includes resolve against it).</summary>
        public string Path;
        public List<ShaderProperty> Properties = new();
        public List<SubShader> SubShaders = new();
        /// <summary>"Off" / null = none.</summary>
        public string Fallback;
        public string CustomEditor;
        /// <summary><c>Dependency "AddPassShader" = "Hidden/..."</c> and the like.</summary>
        public Dictionary<string, string> Dependencies = new();
        /// <summary>Things the parser skipped or does not support (e.g. <c>#pragma surface</c>).</summary>
        public List<string> Warnings = new();

        public ShaderProperty FindProperty(string name)
        {
            foreach (var p in Properties) if (p.Name == name) return p;
            return null;
        }

        /// <summary>The first pass named <paramref name="passName"/> (case-insensitive, as UsePass
        /// names it: "Shader/PASS" → FindPass("PASS")), or null.</summary>
        public ShaderPass FindPass(string passName)
        {
            foreach (var sub in SubShaders)
                foreach (var p in sub.Passes)
                    if (p.Name != null && string.Equals(p.Name, passName, System.StringComparison.OrdinalIgnoreCase)) return p;
            return null;
        }

        public override string ToString() => Name;
    }

    public enum ShaderPropertyType { Float, Range, Int, Color, Vector, Texture }
    public enum TextureDimension { Unknown, Tex2D, Tex3D, Cube, Tex2DArray, CubeArray, Any }

    public sealed class ShaderProperty
    {
        public string Name;
        public string Label;
        public ShaderPropertyType Type;
        /// <summary>For textures.</summary>
        public TextureDimension Dimension;
        /// <summary>Range(min, max).</summary>
        public float RangeMin, RangeMax;
        /// <summary>Float/Range/Int: x. Color/Vector: xyzw.</summary>
        public float[] DefaultVector = new float[4];
        /// <summary>Textures: "white", "black", "grey", "gray", "bump", "red", "" ...</summary>
        public string DefaultTexture;
        /// <summary>Attributes as written, without brackets: "HDR", "Toggle(_FOO)", "Enum(Off,0,On,1)", "NoScaleOffset"...</summary>
        public List<string> Attributes = new();

        public bool HasAttribute(string name)
        {
            foreach (var a in Attributes)
            {
                int paren = a.IndexOf('(');
                string n = paren < 0 ? a : a.Substring(0, paren);
                if (string.Equals(n.Trim(), name, System.StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        public override string ToString() => $"{Name} ({Type})";
    }

    public sealed class SubShader
    {
        public Dictionary<string, string> Tags = new();
        public int Lod;
        /// <summary>Render state written at SubShader level (every pass starts from it).</summary>
        public RenderState State = new();
        public List<ShaderPass> Passes = new();
    }

    public enum ProgramKind { Hlsl, Cg }

    /// <summary>A keyword set from one <c>#pragma multi_compile</c> / <c>shader_feature</c>.
    /// Alternatives: the keywords; "_" or "__" means "none" and is stored as "".</summary>
    public sealed class KeywordGroup
    {
        public List<string> Keywords = new();
        /// <summary>"vertex", "fragment" or null (both).</summary>
        public string Stage;
        public bool Local;
        /// <summary>shader_feature (material-chosen) rather than multi_compile.</summary>
        public bool IsFeature;
        public string Directive;

        public bool HasNone => Keywords.Contains("");
        public override string ToString() => Directive + " " + string.Join(" ", Keywords.ConvertAll(k => k.Length == 0 ? "_" : k));
    }

    public sealed class ShaderPass
    {
        public string Name;
        public Dictionary<string, string> Tags = new();
        public RenderState State = new();
        /// <summary><c>UsePass "Shader/PASS"</c>: the pass is a reference; nothing else is set.</summary>
        public string UsePass;
        /// <summary>GrabPass {} (not supported, kept so passes keep their indices).</summary>
        public bool IsGrabPass;

        public ProgramKind Kind;
        /// <summary>HLSLINCLUDE / CGINCLUDE blocks that apply to this pass, in order (each starts with a #line).</summary>
        public List<string> IncludeBlocks = new();
        /// <summary>The program text between HLSLPROGRAM and ENDHLSL (starts with a #line).</summary>
        public string ProgramSource;
        public string VertexEntry;
        public string FragmentEntry;
        public string Target;
        public List<KeywordGroup> KeywordGroups = new();
        /// <summary>Every other #pragma, as written after "#pragma ".</summary>
        public List<string> OtherPragmas = new();
        /// <summary>Why this pass cannot compile (e.g. surface shader), or null.</summary>
        public string Unsupported;

        public string LightMode => Tags.TryGetValue("LightMode", out var m) ? m : null;
        public bool HasProgram => ProgramSource != null && Unsupported == null;
        public override string ToString() => Name ?? LightMode ?? "(pass)";
    }
}
