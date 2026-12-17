using System;
using System.Collections.Generic;
using System.IO;

namespace Kettle.Shaders
{
    /// <summary>Kettle's stand-ins for the shaders Unity ships (URP Lit / Unlit / Particles Unlit,
    /// Standard, Sprites/Default, UI/Default, Skybox/Procedural, the error shader): the
    /// <c>.shader</c> files in <see cref="Directory"/> (ShaderBuiltin/ next to the program), parsed
    /// once, found by Unity shader name, by the URP package's shader GUIDs, or by the fileIDs of
    /// Unity's built-in resources (<c>guid: 0000000000000000f000000000000000</c>).</summary>
    public static class BuiltinShaderLibrary
    {
        /// <summary>The GUID of Unity's built-in extra resources (Standard, Sprites/Default, Default-Material...).</summary>
        public const string BuiltinExtraGuid = "0000000000000000f000000000000000";
        public const string ErrorShaderName = "Hidden/InternalErrorShader";

        /// <summary>URP package shader GUIDs (from the package's .meta files) → our shader's name.</summary>
        static readonly Dictionary<string, string> guidToName = new(StringComparer.OrdinalIgnoreCase)
        {
            ["933532a4fcc9baf4fa0491de14d08ed7"] = "Universal Render Pipeline/Lit",
            ["650dd9526735d5b46b79224bc6e94025"] = "Universal Render Pipeline/Unlit",
            ["0406db5a14f94604a8c57ccfbc9f3b46"] = "Universal Render Pipeline/Particles/Unlit",
            ["13c02b14c4d048fa9653293d54f6e0e1"] = "Sprites/Default",              // URP 2D Sprite-Unlit-Default: drawn as Sprites/Default
            ["e6e9a19c3678ded42a3bc431ebef7dbd"] = ErrorShaderName,                // URP FallbackError
            ["5fd9a8feb75a4b5894c241777f519d4e"] = ErrorShaderName,                // URP MaterialError
        };

        /// <summary>Built-in extra resources: shader fileIDs → name.</summary>
        static readonly Dictionary<long, string> builtinShaders = new()
        {
            [46] = "Standard",
            [106] = "Skybox/Procedural",
            [10753] = "Sprites/Default",
            [10770] = "UI/Default",
        };

        /// <summary>Built-in extra resources: material fileIDs → the shader they use (their property
        /// values are the shader's defaults).</summary>
        static readonly Dictionary<long, string> builtinMaterials = new()
        {
            [10303] = "Standard",           // Default-Material
            [10304] = "Skybox/Procedural",  // Default-Skybox
            [10754] = "Sprites/Default",    // Sprites-Default
        };

        /// <summary>Other names Unity code may ask for that our shaders stand in for.</summary>
        static readonly Dictionary<string, string> aliases = new(StringComparer.Ordinal)
        {
            ["Universal Render Pipeline/2D/Sprite-Unlit-Default"] = "Sprites/Default",
            ["Hidden/Universal Render Pipeline/FallbackError"] = ErrorShaderName,
            ["Hidden/Universal Render Pipeline/MaterialError"] = ErrorShaderName,
        };

        static readonly object gate = new();
        static string directory;
        static Dictionary<string, ShaderAsset> byName;
        static List<string> names;

        /// <summary>Where the built-in .shader files are (default: ShaderBuiltin next to the program).
        /// Setting it drops what was loaded.</summary>
        public static string Directory
        {
            get { lock (gate) return directory ??= Path.Combine(AppContext.BaseDirectory, "ShaderBuiltin"); }
            set { lock (gate) { directory = value; byName = null; names = null; } }
        }

        /// <summary>The Unity names of the shaders provided (aliases not included).</summary>
        public static IEnumerable<string> Names { get { Load(); return names; } }

        /// <summary>A built-in shader by its Unity name (e.g. "Universal Render Pipeline/Lit"), or null.</summary>
        public static ShaderAsset Find(string shaderName)
        {
            if (shaderName == null) return null;
            var map = Load();
            if (map.TryGetValue(shaderName, out var s)) return s;
            if (aliases.TryGetValue(shaderName, out var alias) && map.TryGetValue(alias, out s)) return s;
            return null;
        }

        /// <summary>The magenta shader drawn in place of one that is missing or fails to compile.</summary>
        public static ShaderAsset ErrorShader => Find(ErrorShaderName);

        /// <summary>The stand-in for a package shader asset referenced by GUID (URP Lit, Unlit,
        /// Particles/Unlit...), or null when it isn't one of ours.</summary>
        public static ShaderAsset ForGuid(string guid)
            => guid != null && guidToName.TryGetValue(guid, out var n) ? Find(n) : null;

        /// <summary>A shader in Unity's built-in resources by fileID (m_Shader: {fileID: N, guid: 0000000000000000f000000000000000}), or null.</summary>
        public static ShaderAsset ForBuiltinShader(long fileId)
            => builtinShaders.TryGetValue(fileId, out var n) ? Find(n) : null;

        /// <summary>The shader of a built-in material by fileID (Default-Material 10303, Default-Skybox
        /// 10304, Sprites-Default 10754), or null.</summary>
        public static ShaderAsset ForBuiltinMaterial(long fileId)
            => builtinMaterials.TryGetValue(fileId, out var n) ? Find(n) : null;

        /// <summary>Any m_Shader reference: built-in resources by fileID, package shaders by GUID.</summary>
        public static ShaderAsset ForReference(string guid, long fileId)
            => string.Equals(guid, BuiltinExtraGuid, StringComparison.OrdinalIgnoreCase) ? ForBuiltinShader(fileId) : ForGuid(guid);

        static Dictionary<string, ShaderAsset> Load()
        {
            lock (gate)
            {
                if (byName != null) return byName;
                var map = new Dictionary<string, ShaderAsset>(StringComparer.Ordinal);
                var list = new List<string>();
                string dir = Directory;
                if (System.IO.Directory.Exists(dir))
                {
                    var files = System.IO.Directory.GetFiles(dir, "*.shader", SearchOption.AllDirectories);
                    Array.Sort(files, StringComparer.OrdinalIgnoreCase);
                    foreach (var file in files)
                    {
                        ShaderAsset shader;
                        try { shader = ShaderLab.ParseFile(file); }
                        catch (Exception e) { Log.Error($"built-in shader {Path.GetFileName(file)}: {e.Message}"); continue; }
                        if (string.IsNullOrEmpty(shader.Name) || map.ContainsKey(shader.Name)) continue;
                        map[shader.Name] = shader;
                        list.Add(shader.Name);
                    }
                }
                else Log.Error($"built-in shaders not found in {dir}");
                names = list;
                return byName = map;
            }
        }
    }
}
