using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace UnityEngine
{
    [Flags] public enum MaterialGlobalIlluminationFlags { None = 0, RealtimeEmissive = 1, BakedEmissive = 2, EmissiveIsBlack = 4, AnyEmissive = 3 }

    /// <summary>A shader plus property values and keywords. Values are kept by property id in <see cref="Sheet"/>;
    /// unset properties read as the shader's defaults. <see cref="version"/> bumps on every change.</summary>
    public partial class Material : Object
    {
        Shader shaderRef;
        int customRenderQueue = -1;
        int keywordsVersion, ownVersion;
        public readonly PropertySheet Sheet = new PropertySheet();
        public readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal);
        /// <summary>Passes switched off with SetShaderPassEnabled (by LightMode tag / pass name, case-insensitive).</summary>
        public readonly HashSet<string> DisabledPasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        /// <summary>SetOverrideTag values.</summary>
        public readonly Dictionary<string, string> OverrideTags = new Dictionary<string, string>(StringComparer.Ordinal);
        /// <summary>The renderer's GPU-side cache for this material.</summary>
        public object RendererData;

        /// <summary>Changes whenever a property, keyword, pass switch, queue or the shader changes.</summary>
        public int version => Sheet.version + keywordsVersion + ownVersion + (shaderRef != null ? shaderRef.version : 0);

        public Material(Shader shader)
        {
            ObjectRegistry.Register(this);
            if (shader == null) Debug.LogError("Material: shader is null");
            shaderRef = shader;
            name = shader != null ? shader.name : "";
        }
        public Material(Material source)
        {
            ObjectRegistry.Register(this);
            if (source == null) return;
            shaderRef = source.shaderRef;
            name = source.name;
            CopyPropertiesFromMaterial(source);
            hideFlags = source.hideFlags;
        }
        /// <summary>For asset loading (the .mat reader); assign the shader later.</summary>
        internal Material() { ObjectRegistry.Register(this); }
        public static Material CreateForLoading() => new Material();

        internal override Object CloneAsset()
        {
            var m = new Material(this);
            return m;
        }

        public Shader shader
        {
            get => shaderRef;
            set { if (shaderRef == value) return; shaderRef = value; ownVersion++; }
        }

        public int renderQueue
        {
            get => customRenderQueue >= 0 ? customRenderQueue : shaderRef != null ? shaderRef.renderQueue : (int)RenderQueue.Geometry;
            set { customRenderQueue = value; ownVersion++; }
        }
        /// <summary>-1 when the material uses the shader's queue.</summary>
        public int rawRenderQueue => customRenderQueue;

        MaterialGlobalIlluminationFlags giFlags = MaterialGlobalIlluminationFlags.EmissiveIsBlack;
        bool instancing, doubleSided;
        public MaterialGlobalIlluminationFlags globalIlluminationFlags { get => giFlags; set { giFlags = value; ownVersion++; } }
        public bool enableInstancing { get => instancing; set { instancing = value; ownVersion++; } }
        public bool doubleSidedGI { get => doubleSided; set { doubleSided = value; ownVersion++; } }
        public int passCount => shaderRef?.passCount ?? 0;
        public Material parent { get; set; }
        public bool isVariant => false;

        // ---- shorthand properties ----
        public Color color
        {
            get => GetColor(MainColorId());
            set => SetColor(MainColorId(), value);
        }
        public Texture mainTexture
        {
            get => GetTexture(MainTexId());
            set => SetTexture(MainTexId(), value);
        }
        public Vector2 mainTextureScale { get => GetTextureScale(MainTexId()); set => SetTextureScale(MainTexId(), value); }
        public Vector2 mainTextureOffset { get => GetTextureOffset(MainTexId()); set => SetTextureOffset(MainTexId(), value); }

        int MainColorId()
        {
            var s = shaderRef;
            if (s != null)
            {
                foreach (var p in s.Properties) if ((p.flags & ShaderPropertyFlags.MainColor) != 0) return ShaderIds.Get(p.name);
                if (s.HasProperty(ShaderIds.BaseColor) && !s.HasProperty(ShaderIds.Color)) return ShaderIds.BaseColor;
            }
            return ShaderIds.Color;
        }
        int MainTexId()
        {
            var s = shaderRef;
            if (s != null)
            {
                foreach (var p in s.Properties) if ((p.flags & ShaderPropertyFlags.MainTexture) != 0) return ShaderIds.Get(p.name);
                if (s.HasProperty(ShaderIds.BaseMap) && !s.HasProperty(ShaderIds.MainTex)) return ShaderIds.BaseMap;
            }
            return ShaderIds.MainTex;
        }

        // ---- property queries ----
        public bool HasProperty(string name) => HasProperty(ShaderIds.Get(name));
        public bool HasProperty(int id) => (shaderRef != null && shaderRef.HasProperty(id)) || Sheet.Has(id);
        public bool HasFloat(string name) => HasProperty(name);
        public bool HasFloat(int id) => HasProperty(id);
        public bool HasInt(string name) => HasProperty(name);
        public bool HasInt(int id) => HasProperty(id);
        public bool HasInteger(int id) => HasProperty(id);
        public bool HasInteger(string name) => HasProperty(name);
        public bool HasColor(string name) => HasProperty(name);
        public bool HasColor(int id) => HasProperty(id);
        public bool HasVector(string name) => HasProperty(name);
        public bool HasVector(int id) => HasProperty(id);
        public bool HasTexture(string name) => HasProperty(name);
        public bool HasTexture(int id) => HasProperty(id);
        public bool HasMatrix(string name) => HasProperty(name);
        public bool HasMatrix(int id) => HasProperty(id);
        public bool HasBuffer(int id) => Sheet.HasBuffer(id);

        bool TryDefault(int id, out ShaderPropertyInfo info)
        {
            int i = shaderRef != null ? shaderRef.FindPropertyIndex(id) : -1;
            if (i < 0) { info = default; return false; }
            info = shaderRef.Properties[i];
            return true;
        }

        // ---- setters ----
        public void SetFloat(string name, float value) => Sheet.SetFloat(ShaderIds.Get(name), value);
        public void SetFloat(int id, float value) => Sheet.SetFloat(id, value);
        /// <summary>Unity's SetInt is the legacy float setter.</summary>
        public void SetInt(string name, int value) => Sheet.SetFloat(ShaderIds.Get(name), value);
        public void SetInt(int id, int value) => Sheet.SetFloat(id, value);
        public void SetInteger(string name, int value) => Sheet.SetInt(ShaderIds.Get(name), value);
        public void SetInteger(int id, int value) => Sheet.SetInt(id, value);
        public void SetColor(string name, Color value) => Sheet.SetColor(ShaderIds.Get(name), value);
        public void SetColor(int id, Color value) => Sheet.SetColor(id, value);
        public void SetVector(string name, Vector4 value) => Sheet.SetVector(ShaderIds.Get(name), value);
        public void SetVector(int id, Vector4 value) => Sheet.SetVector(id, value);
        public void SetMatrix(string name, Matrix4x4 value) => Sheet.SetMatrix(ShaderIds.Get(name), value);
        public void SetMatrix(int id, Matrix4x4 value) => Sheet.SetMatrix(id, value);
        public void SetTexture(string name, Texture value) => Sheet.SetTexture(ShaderIds.Get(name), value);
        public void SetTexture(int id, Texture value) => Sheet.SetTexture(id, value);
        public void SetTexture(string name, RenderTexture value, RenderTextureSubElement element) => Sheet.SetTexture(ShaderIds.Get(name), value);
        public void SetTexture(int id, RenderTexture value, RenderTextureSubElement element) => Sheet.SetTexture(id, value);
        public void SetFloatArray(string name, float[] values) => Sheet.SetFloatArray(ShaderIds.Get(name), values);
        public void SetFloatArray(int id, float[] values) => Sheet.SetFloatArray(id, values);
        public void SetFloatArray(string name, List<float> values) => Sheet.SetFloatArray(ShaderIds.Get(name), values);
        public void SetFloatArray(int id, List<float> values) => Sheet.SetFloatArray(id, values);
        public void SetVectorArray(string name, Vector4[] values) => Sheet.SetVectorArray(ShaderIds.Get(name), values);
        public void SetVectorArray(int id, Vector4[] values) => Sheet.SetVectorArray(id, values);
        public void SetVectorArray(string name, List<Vector4> values) => Sheet.SetVectorArray(ShaderIds.Get(name), values);
        public void SetVectorArray(int id, List<Vector4> values) => Sheet.SetVectorArray(id, values);
        public void SetColorArray(string name, Color[] values) => SetColorArray(ShaderIds.Get(name), values);
        public void SetColorArray(int id, Color[] values)
        {
            if (values == null) return;
            var v = new Vector4[values.Length];
            for (int i = 0; i < v.Length; i++) v[i] = values[i];
            Sheet.SetVectorArray(id, v);
        }
        public void SetMatrixArray(string name, Matrix4x4[] values) => Sheet.SetMatrixArray(ShaderIds.Get(name), values);
        public void SetMatrixArray(int id, Matrix4x4[] values) => Sheet.SetMatrixArray(id, values);
        public void SetBuffer(string name, ComputeBuffer value) => Sheet.SetBuffer(ShaderIds.Get(name), value);
        public void SetBuffer(int id, ComputeBuffer value) => Sheet.SetBuffer(id, value);
        public void SetBuffer(int id, GraphicsBuffer value) => Sheet.SetBuffer(id, value);
        public void SetTextureScale(string name, Vector2 v) => SetTextureScale(ShaderIds.Get(name), v);
        public void SetTextureScale(int id, Vector2 v) { var st = GetST(id); st.x = v.x; st.y = v.y; Sheet.SetTextureST(id, st); }
        public void SetTextureOffset(string name, Vector2 v) => SetTextureOffset(ShaderIds.Get(name), v);
        public void SetTextureOffset(int id, Vector2 v) { var st = GetST(id); st.z = v.x; st.w = v.y; Sheet.SetTextureST(id, st); }
        Vector4 GetST(int id) { Sheet.TryGetTextureST(id, out var st); return st; }

        // ---- getters (fall back to the shader's defaults) ----
        public float GetFloat(string name) => GetFloat(ShaderIds.Get(name));
        public float GetFloat(int id) => Sheet.TryGetFloat(id, out var v) ? v : TryDefault(id, out var d) ? d.defaultValue.x : 0f;
        public int GetInt(string name) => (int)GetFloat(name);
        public int GetInt(int id) => (int)GetFloat(id);
        public int GetInteger(string name) => GetInteger(ShaderIds.Get(name));
        public int GetInteger(int id) => Sheet.TryGetInt(id, out var v) ? v : TryDefault(id, out var d) ? (int)d.defaultValue.x : 0;
        public Color GetColor(string name) => GetColor(ShaderIds.Get(name));
        public Color GetColor(int id) => Sheet.TryGetColor(id, out var v) ? v : TryDefault(id, out var d) ? (Color)d.defaultValue : default;
        public Vector4 GetVector(string name) => GetVector(ShaderIds.Get(name));
        public Vector4 GetVector(int id) => Sheet.TryGetVector(id, out var v) ? v : TryDefault(id, out var d) ? d.defaultValue : default;
        public Matrix4x4 GetMatrix(string name) => GetMatrix(ShaderIds.Get(name));
        public Matrix4x4 GetMatrix(int id) => Sheet.TryGetMatrix(id, out var v) ? v : Matrix4x4.identity;
        public Texture GetTexture(string name) => GetTexture(ShaderIds.Get(name));
        public Texture GetTexture(int id) => Sheet.TryGetTexture(id, out var v) ? v : null;
        public Vector2 GetTextureScale(string name) => GetTextureScale(ShaderIds.Get(name));
        public Vector2 GetTextureScale(int id) { var st = GetST(id); return new Vector2(st.x, st.y); }
        public Vector2 GetTextureOffset(string name) => GetTextureOffset(ShaderIds.Get(name));
        public Vector2 GetTextureOffset(int id) { var st = GetST(id); return new Vector2(st.z, st.w); }
        public float[] GetFloatArray(string name) => GetFloatArray(ShaderIds.Get(name));
        public float[] GetFloatArray(int id) => Sheet.FloatArrays != null && Sheet.FloatArrays.TryGetValue(id, out var v) ? v : null;
        public Vector4[] GetVectorArray(string name) => GetVectorArray(ShaderIds.Get(name));
        public Vector4[] GetVectorArray(int id) => Sheet.VectorArrays != null && Sheet.VectorArrays.TryGetValue(id, out var v) ? v : null;
        public Matrix4x4[] GetMatrixArray(int id) => Sheet.MatrixArrays != null && Sheet.MatrixArrays.TryGetValue(id, out var v) ? v : null;
        public string[] GetTexturePropertyNames()
        {
            var l = new List<string>();
            if (shaderRef != null) foreach (var p in shaderRef.Properties) if (p.type == ShaderPropertyType.Texture) l.Add(p.name);
            if (Sheet.Textures != null) foreach (var id in Sheet.Textures.Keys) { var n = ShaderIds.Name(id); if (!l.Contains(n)) l.Add(n); }
            return l.ToArray();
        }
        public int[] GetTexturePropertyNameIDs()
        {
            var n = GetTexturePropertyNames();
            var r = new int[n.Length];
            for (int i = 0; i < n.Length; i++) r[i] = ShaderIds.Get(n[i]);
            return r;
        }
        public string[] GetPropertyNames(MaterialPropertyType type)
        {
            var l = new List<string>();
            if (shaderRef != null)
                foreach (var p in shaderRef.Properties)
                {
                    var t = p.type switch
                    {
                        ShaderPropertyType.Texture => MaterialPropertyType.Texture,
                        ShaderPropertyType.Color or ShaderPropertyType.Vector => MaterialPropertyType.Vector,
                        ShaderPropertyType.Int => MaterialPropertyType.Int,
                        _ => MaterialPropertyType.Float,
                    };
                    if (t == type) l.Add(p.name);
                }
            return l.ToArray();
        }

        // ---- keywords ----
        public string[] shaderKeywords
        {
            get { var a = new string[Keywords.Count]; Keywords.CopyTo(a); return a; }
            set
            {
                Keywords.Clear();
                if (value != null) foreach (var k in value) if (!string.IsNullOrEmpty(k)) Keywords.Add(k);
                keywordsVersion++;
            }
        }
        public LocalKeyword[] enabledKeywords
        {
            get { var l = new List<LocalKeyword>(); foreach (var k in Keywords) l.Add(new LocalKeyword(shaderRef, k)); return l.ToArray(); }
            set { Keywords.Clear(); if (value != null) foreach (var k in value) Keywords.Add(k.name); keywordsVersion++; }
        }
        public void EnableKeyword(string keyword) { if (!string.IsNullOrEmpty(keyword) && Keywords.Add(keyword)) keywordsVersion++; }
        public void DisableKeyword(string keyword) { if (keyword != null && Keywords.Remove(keyword)) keywordsVersion++; }
        public bool IsKeywordEnabled(string keyword) => keyword != null && Keywords.Contains(keyword);
        public void EnableKeyword(in LocalKeyword keyword) => EnableKeyword(keyword.name);
        public void DisableKeyword(in LocalKeyword keyword) => DisableKeyword(keyword.name);
        public bool IsKeywordEnabled(in LocalKeyword keyword) => IsKeywordEnabled(keyword.name);
        public void SetKeyword(in LocalKeyword keyword, bool value) { if (value) EnableKeyword(keyword.name); else DisableKeyword(keyword.name); }

        // ---- passes, tags ----
        public void SetShaderPassEnabled(string passName, bool enabled)
        {
            if (passName == null) return;
            bool changed = enabled ? DisabledPasses.Remove(passName) : DisabledPasses.Add(passName);
            if (changed) ownVersion++;
        }
        public bool GetShaderPassEnabled(string passName) => passName == null || !DisabledPasses.Contains(passName);
        public string GetPassName(int pass) => shaderRef != null && pass >= 0 && pass < shaderRef.PassNames.Count ? shaderRef.PassNames[pass] : "";
        public int FindPass(string passName)
        {
            if (shaderRef == null) return -1;
            for (int i = 0; i < shaderRef.PassNames.Count; i++) if (string.Equals(shaderRef.PassNames[i], passName, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }
        public void SetOverrideTag(string tag, string value)
        {
            if (tag == null) return;
            if (string.IsNullOrEmpty(value)) OverrideTags.Remove(tag); else OverrideTags[tag] = value;
            ownVersion++;
        }
        public string GetTag(string tag, bool searchFallbacks) => GetTag(tag, searchFallbacks, "");
        public string GetTag(string tag, bool searchFallbacks, string defaultValue)
        {
            if (tag != null && OverrideTags.TryGetValue(tag, out var v)) return v;
            if (tag != null && shaderRef != null && shaderRef.Tags.TryGetValue(tag, out v)) return v;
            return defaultValue;
        }
        public bool SetPass(int pass) { Log.NotYet("Material.SetPass"); return false; }

        // ---- copying ----
        public void CopyPropertiesFromMaterial(Material mat)
        {
            if (mat == null) return;
            Sheet.CopyFrom(mat.Sheet);
            Keywords.Clear();
            foreach (var k in mat.Keywords) Keywords.Add(k);
            DisabledPasses.Clear();
            foreach (var p in mat.DisabledPasses) DisabledPasses.Add(p);
            OverrideTags.Clear();
            foreach (var kv in mat.OverrideTags) OverrideTags[kv.Key] = kv.Value;
            customRenderQueue = mat.customRenderQueue;
            giFlags = mat.giFlags; instancing = mat.instancing; doubleSided = mat.doubleSided;
            keywordsVersion++; ownVersion++;
        }
        public void CopyMatchingPropertiesFromMaterial(Material mat) => CopyPropertiesFromMaterial(mat);
        public void Lerp(Material start, Material end, float t)
        {
            if (start == null || end == null) return;
            if (start.Sheet.Floats != null) foreach (var kv in start.Sheet.Floats) SetFloat(kv.Key, Mathf.Lerp(kv.Value, end.GetFloat(kv.Key), t));
            if (start.Sheet.Colors != null) foreach (var kv in start.Sheet.Colors) SetColor(kv.Key, Color.Lerp(kv.Value, end.GetColor(kv.Key), t));
            if (start.Sheet.Vectors != null) foreach (var kv in start.Sheet.Vectors) SetVector(kv.Key, Vector4.Lerp(kv.Value, end.GetVector(kv.Key), t));
        }
        public int ComputeCRC() => version;
    }

    public enum MaterialPropertyType { Float = 0, Int = 1, Vector = 2, Matrix = 3, Texture = 4, ConstantBuffer = 5, ComputeBuffer = 6 }

    /// <summary>Per-renderer / per-draw property overrides. Same storage as Material.</summary>
    public sealed class MaterialPropertyBlock
    {
        public readonly PropertySheet Sheet = new PropertySheet();
        public int version => Sheet.version;
        public bool isEmpty => Sheet.IsEmpty;
        public void Clear() => Sheet.Clear();
        public void CopyFrom(MaterialPropertyBlock other) => Sheet.CopyFrom(other?.Sheet);

        public void SetFloat(string name, float value) => Sheet.SetFloat(ShaderIds.Get(name), value);
        public void SetFloat(int id, float value) => Sheet.SetFloat(id, value);
        public void SetInt(string name, int value) => Sheet.SetFloat(ShaderIds.Get(name), value);
        public void SetInt(int id, int value) => Sheet.SetFloat(id, value);
        public void SetInteger(string name, int value) => Sheet.SetInt(ShaderIds.Get(name), value);
        public void SetInteger(int id, int value) => Sheet.SetInt(id, value);
        public void SetColor(string name, Color value) => Sheet.SetColor(ShaderIds.Get(name), value);
        public void SetColor(int id, Color value) => Sheet.SetColor(id, value);
        public void SetVector(string name, Vector4 value) => Sheet.SetVector(ShaderIds.Get(name), value);
        public void SetVector(int id, Vector4 value) => Sheet.SetVector(id, value);
        public void SetMatrix(string name, Matrix4x4 value) => Sheet.SetMatrix(ShaderIds.Get(name), value);
        public void SetMatrix(int id, Matrix4x4 value) => Sheet.SetMatrix(id, value);
        public void SetTexture(string name, Texture value) => Sheet.SetTexture(ShaderIds.Get(name), value);
        public void SetTexture(int id, Texture value) => Sheet.SetTexture(id, value);
        public void SetTexture(int id, RenderTexture value, RenderTextureSubElement element) => Sheet.SetTexture(id, value);
        public void SetBuffer(string name, ComputeBuffer value) => Sheet.SetBuffer(ShaderIds.Get(name), value);
        public void SetBuffer(int id, ComputeBuffer value) => Sheet.SetBuffer(id, value);
        public void SetBuffer(int id, GraphicsBuffer value) => Sheet.SetBuffer(id, value);
        public void SetFloatArray(string name, float[] values) => Sheet.SetFloatArray(ShaderIds.Get(name), values);
        public void SetFloatArray(int id, float[] values) => Sheet.SetFloatArray(id, values);
        public void SetFloatArray(string name, List<float> values) => Sheet.SetFloatArray(ShaderIds.Get(name), values);
        public void SetFloatArray(int id, List<float> values) => Sheet.SetFloatArray(id, values);
        public void SetVectorArray(string name, Vector4[] values) => Sheet.SetVectorArray(ShaderIds.Get(name), values);
        public void SetVectorArray(int id, Vector4[] values) => Sheet.SetVectorArray(id, values);
        public void SetVectorArray(string name, List<Vector4> values) => Sheet.SetVectorArray(ShaderIds.Get(name), values);
        public void SetVectorArray(int id, List<Vector4> values) => Sheet.SetVectorArray(id, values);
        public void SetMatrixArray(string name, Matrix4x4[] values) => Sheet.SetMatrixArray(ShaderIds.Get(name), values);
        public void SetMatrixArray(int id, Matrix4x4[] values) => Sheet.SetMatrixArray(id, values);
        public void SetMatrixArray(int id, List<Matrix4x4> values) => Sheet.SetMatrixArray(id, values);

        public float GetFloat(string name) => GetFloat(ShaderIds.Get(name));
        public float GetFloat(int id) => Sheet.TryGetFloat(id, out var v) ? v : 0f;
        public int GetInt(string name) => (int)GetFloat(name);
        public int GetInt(int id) => (int)GetFloat(id);
        public int GetInteger(int id) => Sheet.TryGetInt(id, out var v) ? v : 0;
        public Color GetColor(string name) => GetColor(ShaderIds.Get(name));
        public Color GetColor(int id) => Sheet.TryGetColor(id, out var v) ? v : default;
        public Vector4 GetVector(string name) => GetVector(ShaderIds.Get(name));
        public Vector4 GetVector(int id) => Sheet.TryGetVector(id, out var v) ? v : default;
        public Matrix4x4 GetMatrix(string name) => GetMatrix(ShaderIds.Get(name));
        public Matrix4x4 GetMatrix(int id) => Sheet.TryGetMatrix(id, out var v) ? v : default;
        public Texture GetTexture(string name) => GetTexture(ShaderIds.Get(name));
        public Texture GetTexture(int id) => Sheet.TryGetTexture(id, out var v) ? v : null;
        public float[] GetFloatArray(int id) => Sheet.FloatArrays != null && Sheet.FloatArrays.TryGetValue(id, out var v) ? v : null;
        public Vector4[] GetVectorArray(int id) => Sheet.VectorArrays != null && Sheet.VectorArrays.TryGetValue(id, out var v) ? v : null;
        public Matrix4x4[] GetMatrixArray(int id) => Sheet.MatrixArrays != null && Sheet.MatrixArrays.TryGetValue(id, out var v) ? v : null;

        public bool HasProperty(string name) => Sheet.Has(ShaderIds.Get(name));
        public bool HasProperty(int id) => Sheet.Has(id);
        public bool HasFloat(string name) => Sheet.HasFloat(ShaderIds.Get(name));
        public bool HasFloat(int id) => Sheet.HasFloat(id);
        public bool HasInt(int id) => Sheet.HasInt(id);
        public bool HasInteger(int id) => Sheet.HasInt(id);
        public bool HasColor(string name) => Sheet.HasColor(ShaderIds.Get(name));
        public bool HasColor(int id) => Sheet.HasColor(id);
        public bool HasVector(string name) => Sheet.HasVector(ShaderIds.Get(name));
        public bool HasVector(int id) => Sheet.HasVector(id);
        public bool HasMatrix(int id) => Sheet.HasMatrix(id);
        public bool HasTexture(string name) => Sheet.HasTexture(ShaderIds.Get(name));
        public bool HasTexture(int id) => Sheet.HasTexture(id);
        public bool HasBuffer(int id) => Sheet.HasBuffer(id);
    }
}
