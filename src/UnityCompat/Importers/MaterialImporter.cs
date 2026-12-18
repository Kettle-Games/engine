using System;
using System.IO;
using Kettle.Assets;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Importers
{
    /// <summary>Material documents (class 21, in <c>.mat</c> files or embedded): shader reference, saved properties
    /// (textures with scale/offset, floats, ints, colours), keywords, render queue, disabled passes and tags.
    /// Properties a material doesn't save read as the shader's defaults (Material does that from Shader.Properties).</summary>
    public static class MaterialImporter
    {
        internal static void Register()
        {
            AssetLoader.NativeAssetFactories[21] = (doc, r) => Read(doc, r.Guid, r.AssetPath);
        }

        /// <summary>Builds a Material from a class-21 document. <paramref name="guid"/> resolves local references.</summary>
        public static Material Read(UnityYamlDocument doc, string guid, string assetPath) => Read(doc, guid, assetPath, null);

        /// <summary>With `into`: reads the document again into a material already in use (live reload).</summary>
        public static Material Read(UnityYamlDocument doc, string guid, string assetPath, Material into)
        {
            var b = doc.Root;
            var m = into ?? Material.CreateForLoading();
            m.name = b.GetString("m_Name", Path.GetFileNameWithoutExtension(assetPath ?? ""));
            if (into != null) { foreach (var k in new System.Collections.Generic.List<string>(m.Keywords)) m.DisableKeyword(k); }
            else if (guid != null) AssetLoader.Register(guid, doc.FileId, m);   // before resolving references (cycles)

            var sref = ObjectRef.Parse(b["m_Shader"]);
            Shader shader = null;
            if (!sref.IsNull)
            {
                shader = ShaderImporter.ForReference(sref.Guid, sref.FileId);
                if (shader == null) Log.NotYet($"material shader {AssetLoader.Db?.GetPath(sref.Guid) ?? sref.ToString()} ({assetPath})");
            }
            m.shader = shader ?? ShaderImporter.Error;

            // keywords: m_ValidKeywords + m_InvalidKeywords (Unity 2021.2+), m_ShaderKeywords (older: one space-separated string)
            AddKeywords(m, b["m_ValidKeywords"]);
            AddKeywords(m, b["m_InvalidKeywords"]);
            var legacy = b.GetString("m_ShaderKeywords", null);
            if (!string.IsNullOrEmpty(legacy)) foreach (var k in legacy.Split(' ', StringSplitOptions.RemoveEmptyEntries)) m.EnableKeyword(k);

            int queue = b.GetInt("m_CustomRenderQueue", -1);
            if (queue >= 0) m.renderQueue = queue;
            m.enableInstancing = b.GetInt("m_EnableInstancingVariants", 0) != 0;
            m.doubleSidedGI = b.GetInt("m_DoubleSidedGI", 0) != 0;
            m.globalIlluminationFlags = (MaterialGlobalIlluminationFlags)b.GetInt("m_LightmapFlags", 4);

            var passes = b["disabledShaderPasses"];
            if (passes != null && passes.IsSequence) for (int i = 0; i < passes.Count; i++) if (passes[i].IsScalar) m.SetShaderPassEnabled(passes[i].Value, false);
            var tags = b["stringTagMap"];
            if (tags != null && tags.IsMapping) for (int i = 0; i < tags.Count; i++) m.SetOverrideTag(tags.KeyAt(i), tags[i].Value);

            var saved = b["m_SavedProperties"];
            if (saved != null)
            {
                ForEachEntry(saved["m_TexEnvs"], (name, n) =>
                {
                    int id = Shader.PropertyToID(name);
                    var tr = ObjectRef.Parse(n["m_Texture"]);
                    if (!tr.IsNull)
                    {
                        var tex = (tr.IsLocal ? AssetLoader.Load(guid, tr.FileId, typeof(Texture)) : AssetLoader.Load(tr, typeof(Texture))) as Texture;
                        if (tex != null) m.SetTexture(id, tex);
                    }
                    var sc = n["m_Scale"]; var of = n["m_Offset"];
                    var st = new Vector4(sc?.GetFloat("x", 1) ?? 1, sc?.GetFloat("y", 1) ?? 1, of?.GetFloat("x", 0) ?? 0, of?.GetFloat("y", 0) ?? 0);
                    if (st != new Vector4(1, 1, 0, 0) || !tr.IsNull) m.Sheet.SetTextureST(id, st);
                });
                ForEachEntry(saved["m_Floats"], (name, n) => m.SetFloat(name, n.ToFloat(0)));
                ForEachEntry(saved["m_Ints"], (name, n) => m.SetInteger(name, n.ToInt(0)));
                ForEachEntry(saved["m_Colors"], (name, n) =>
                    m.SetColor(name, new Color(n.GetFloat("r", 0), n.GetFloat("g", 0), n.GetFloat("b", 0), n.GetFloat("a", 1))));
            }
            return m;
        }

        static void AddKeywords(Material m, YamlNode seq)
        {
            if (seq == null || !seq.IsSequence) return;
            for (int i = 0; i < seq.Count; i++) if (seq[i].IsScalar && !string.IsNullOrEmpty(seq[i].Value)) m.EnableKeyword(seq[i].Value);
        }

        /// <summary>Unity writes property lists as a sequence of one-key mappings (<c>- _Name: value</c>); very old files
        /// used <c>- first: {name: _Name} second: value</c>. Both are handled.</summary>
        static void ForEachEntry(YamlNode seq, Action<string, YamlNode> f)
        {
            if (seq == null) return;
            if (seq.IsMapping) { for (int i = 0; i < seq.Count; i++) f(seq.KeyAt(i), seq[i]); return; }
            if (!seq.IsSequence) return;
            for (int i = 0; i < seq.Count; i++)
            {
                var e = seq[i];
                if (e == null || !e.IsMapping || e.Count == 0) continue;
                if (e.Count == 2 && e.KeyAt(0) == "first" && e.KeyAt(1) == "second")
                {
                    var nm = e[0].IsMapping ? e[0].GetString("name", null) : e[0].Value;
                    if (nm != null) f(nm, e[1]);
                }
                else f(e.KeyAt(0), e[0]);
            }
        }

        /// <summary>A material for one of Unity's built-in materials (Default-Material, Default-Skybox, Sprites-Default):
        /// our stand-in shader with its defaults.</summary>
        internal static Material Builtin(Shader shader, string name)
        {
            var m = Material.CreateForLoading();
            m.shader = shader;
            m.name = name;
            m.hideFlags = HideFlags.NotEditable;
            return m;
        }
    }
}
