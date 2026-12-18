using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using Kettle.Compat.Loading;
using Kettle.Shaders;
using UnityEngine;
using UnityEngine.Rendering;
using KShaderType = Kettle.Shaders.ShaderPropertyType;
using KTexDim = Kettle.Shaders.TextureDimension;
using UShaderType = UnityEngine.Rendering.ShaderPropertyType;
using UTexDim = UnityEngine.Rendering.TextureDimension;

namespace Kettle.Compat.Importers
{
    /// <summary><c>.shader</c> files → <see cref="Shader"/> (with <see cref="Shader.Asset"/> = the parsed <see cref="ShaderAsset"/>),
    /// one Shader per ShaderAsset whichever way it is reached (GUID, Shader.Find, built-in fileID). Shader.Find looks through
    /// the project's shaders (names scanned once) and then Kettle's built-in stand-ins.</summary>
    public static class ShaderImporter
    {
        static readonly Dictionary<ShaderAsset, Shader> byAsset = new Dictionary<ShaderAsset, Shader>();
        static readonly Dictionary<string, Shader> byPath = new Dictionary<string, Shader>(StringComparer.OrdinalIgnoreCase);
        static Dictionary<string, string> projectNames;   // shader name → asset path (project .shader files)
        static readonly object gate = new object();
        static readonly Regex nameRx = new Regex(@"^\s*Shader\s+""([^""]+)""", RegexOptions.Multiline | RegexOptions.Compiled);

        internal static void Register()
        {
            AssetLoader.Importers[".shader"] = r => Import(r.Guid, r.AssetPath, r.FullPath);
            ShaderLibrary.Resolver = Find;
        }

        /// <summary>The Shader for a parsed asset (created once).</summary>
        public static Shader For(ShaderAsset asset)
        {
            if (asset == null) return null;
            lock (gate)
            {
                if (byAsset.TryGetValue(asset, out var s)) return s;
                s = Build(asset);
                byAsset[asset] = s;
                ShaderLibrary.Register(s);
                return s;
            }
        }

        /// <summary>Kettle's magenta error shader.</summary>
        public static Shader Error => For(BuiltinShaderLibrary.ErrorShader);

        /// <summary>A shader referenced from a .mat / script field: project shader by GUID, URP package shader by GUID (our
        /// stand-in), or a built-in resource shader by fileID.</summary>
        public static Shader ForReference(string guid, long fileId)
        {
            if (string.IsNullOrEmpty(guid)) return null;
            if (string.Equals(guid, Kettle.Assets.BuiltinGuids.ExtraResources, StringComparison.OrdinalIgnoreCase)
                || string.Equals(guid, Kettle.Assets.BuiltinGuids.DefaultResources, StringComparison.OrdinalIgnoreCase))
                return For(BuiltinShaderLibrary.ForBuiltinShader(fileId));
            var standIn = BuiltinShaderLibrary.ForGuid(guid);
            if (standIn != null) return For(standIn);
            return AssetLoader.Load(guid, 4800000, typeof(Shader)) as Shader;
        }

        static Shader Import(string guid, string assetPath, string fullPath)
        {
            var standIn = BuiltinShaderLibrary.ForGuid(guid);
            if (standIn != null) return For(standIn);
            lock (gate) if (byPath.TryGetValue(fullPath, out var cached)) return cached;
            ShaderAsset asset;
            try { asset = ShaderLab.ParseFile(fullPath); }
            catch (Exception e) { Log.Warn($"shader {assetPath}: {e.Message}"); return Error; }
            if (string.IsNullOrEmpty(asset.Name)) asset.Name = Path.GetFileNameWithoutExtension(assetPath);
            var s = For(asset);
            lock (gate) byPath[fullPath] = s;
            return s;
        }

        /// <summary>Live reload: parses a project shader again into the Shader object already in use (materials pick it up
        /// through its version; variants recompile on demand, unchanged ones come from the cache). Null path: every
        /// project shader loaded (an include changed). Returns how many reloaded.</summary>
        public static int Reload(string assetPath)
        {
            var db = AssetLoader.Db;
            string project = null, current = null;
            if (assetPath != null && db != null && db.TryGetGuid(assetPath, out var g)) { project = db.GetProjectPath(g); current = db.GetFullPath(g); }
            var list = new List<KeyValuePair<string, Shader>>();
            lock (gate)
                foreach (var kv in byPath)
                    if (assetPath == null || string.Equals(kv.Key, project, StringComparison.OrdinalIgnoreCase) || string.Equals(kv.Key, current, StringComparison.OrdinalIgnoreCase)) list.Add(kv);
            int n = 0;
            foreach (var kv in list)
            {
                ShaderAsset asset;
                try { asset = ShaderLab.ParseFile(assetPath != null ? current ?? kv.Key : kv.Key); }
                catch (Exception e) { Log.Warn($"live reload: shader {kv.Key}: {e.Message} (kept the old one)"); continue; }
                var s = kv.Value;
                if (string.IsNullOrEmpty(asset.Name)) asset.Name = s.name;
                var fresh = Build(asset);
                lock (gate) byAsset[asset] = s;
                s.Asset = asset;
                s.Properties.Clear(); s.Properties.AddRange(fresh.Properties);
                s.PassNames.Clear(); s.PassNames.AddRange(fresh.PassNames);
                s.DeclaredKeywords.Clear(); s.DeclaredKeywords.AddRange(fresh.DeclaredKeywords);
                s.Tags.Clear(); foreach (var t in fresh.Tags) s.Tags[t.Key] = t.Value;
                s.renderQueue = fresh.renderQueue;
                s.PropertiesChanged();
                n++;
            }
            return n;
        }

        /// <summary>ShaderLibrary.Resolver: project shaders first (Bards/*, Hidden/Bards/*, TMP...), then built-in stand-ins.</summary>
        static Shader Find(string name)
        {
            var names = ProjectNames();
            if (names.TryGetValue(name, out var path) && AssetLoader.Db.TryGetGuid(path, out var guid))
            {
                var s = AssetLoader.Load(guid, 4800000, typeof(Shader)) as Shader;
                if (s != null) return s;
            }
            return For(BuiltinShaderLibrary.Find(name));
        }

        static Dictionary<string, string> ProjectNames()
        {
            lock (gate)
            {
                if (projectNames != null) return projectNames;
                var d = new Dictionary<string, string>(StringComparer.Ordinal);
                foreach (var p in AssetLoader.Db.AssetPaths)
                {
                    if (!p.EndsWith(".shader", StringComparison.OrdinalIgnoreCase)) continue;
                    if (!p.StartsWith("Assets/", StringComparison.OrdinalIgnoreCase)) continue;   // package shaders: only by GUID
                    try
                    {
                        var m = nameRx.Match(File.ReadAllText(AssetLoader.FullPathOf(p)));
                        if (m.Success && !d.ContainsKey(m.Groups[1].Value)) d[m.Groups[1].Value] = p;
                    }
                    catch (IOException) { }
                }
                return projectNames = d;
            }
        }

        /// <summary>The names of the project's own shaders (scanned once).</summary>
        public static IReadOnlyDictionary<string, string> ProjectShaderNames => ProjectNames();

        static Shader Build(ShaderAsset a)
        {
            var s = new Shader(a.Name, a) { name = a.Name };
            foreach (var p in a.Properties)
            {
                var info = new ShaderPropertyInfo
                {
                    name = p.Name,
                    description = p.Label,
                    type = p.Type switch
                    {
                        KShaderType.Float => UShaderType.Float,
                        KShaderType.Range => UShaderType.Range,
                        KShaderType.Int => UShaderType.Int,
                        KShaderType.Color => UShaderType.Color,
                        KShaderType.Vector => UShaderType.Vector,
                        _ => UShaderType.Texture,
                    },
                    defaultValue = p.DefaultVector != null && p.DefaultVector.Length >= 4
                        ? new Vector4(p.DefaultVector[0], p.DefaultVector[1], p.DefaultVector[2], p.DefaultVector[3]) : default,
                    defaultTexture = p.DefaultTexture,
                    textureDimension = p.Type != KShaderType.Texture ? UTexDim.None : p.Dimension switch
                    {
                        KTexDim.Tex2D => UTexDim.Tex2D,
                        KTexDim.Tex3D => UTexDim.Tex3D,
                        KTexDim.Cube => UTexDim.Cube,
                        KTexDim.Tex2DArray => UTexDim.Tex2DArray,
                        KTexDim.CubeArray => UTexDim.CubeArray,
                        KTexDim.Any => UTexDim.Any,
                        _ => UTexDim.Unknown,
                    },
                    range = new Vector2(p.RangeMin, p.RangeMax),
                    attributes = p.Attributes.ToArray(),
                };
                var f = ShaderPropertyFlags.None;
                if (p.HasAttribute("HideInInspector")) f |= ShaderPropertyFlags.HideInInspector;
                if (p.HasAttribute("PerRendererData")) f |= ShaderPropertyFlags.PerRendererData;
                if (p.HasAttribute("NoScaleOffset")) f |= ShaderPropertyFlags.NoScaleOffset;
                if (p.HasAttribute("Normal")) f |= ShaderPropertyFlags.Normal;
                if (p.HasAttribute("HDR")) f |= ShaderPropertyFlags.HDR;
                if (p.HasAttribute("Gamma")) f |= ShaderPropertyFlags.Gamma;
                if (p.HasAttribute("MainTexture")) f |= ShaderPropertyFlags.MainTexture;
                if (p.HasAttribute("MainColor")) f |= ShaderPropertyFlags.MainColor;
                info.flags = f;
                s.Properties.Add(info);
            }
            if (a.SubShaders.Count > 0)
            {
                var sub = a.SubShaders[0];
                foreach (var kv in sub.Tags) s.Tags[kv.Key] = kv.Value;
                var kw = new HashSet<string>(StringComparer.Ordinal);
                foreach (var pass in sub.Passes)
                {
                    s.PassNames.Add(pass.Name ?? pass.UsePass ?? "");
                    foreach (var kv in pass.Tags) if (!s.Tags.ContainsKey(kv.Key)) s.Tags[kv.Key] = kv.Value;
                    foreach (var g in pass.KeywordGroups)
                        foreach (var k in g.Keywords)
                            if (k.Length > 0 && kw.Add(k)) s.DeclaredKeywords.Add(k);
                }
                s.renderQueue = sub.Tags.TryGetValue("Queue", out var q) ? ParseQueue(q) : (int)RenderQueue.Geometry;
                if (sub.Lod > 0) s.maximumLOD = sub.Lod;
            }
            s.isSupported = a.SubShaders.Count > 0;
            s.PropertiesChanged();
            return s;
        }

        /// <summary>"Geometry", "Transparent+1", "AlphaTest-10", "2450" → queue number.</summary>
        public static int ParseQueue(string q)
        {
            if (string.IsNullOrWhiteSpace(q)) return (int)RenderQueue.Geometry;
            q = q.Trim();
            if (int.TryParse(q, NumberStyles.Integer, CultureInfo.InvariantCulture, out int n)) return n;
            int sign = q.IndexOfAny(new[] { '+', '-' });
            string name = sign < 0 ? q : q.Substring(0, sign).Trim();
            int offset = 0;
            if (sign >= 0) int.TryParse(q.Substring(sign).Replace(" ", ""), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out offset);
            int b = name.ToLowerInvariant() switch
            {
                "background" => 1000,
                "geometry" => 2000,
                "alphatest" => 2450,
                "geometrylast" => 2500,
                "transparent" => 3000,
                "overlay" => 4000,
                _ => 2000,
            };
            return b + offset;
        }
    }
}
