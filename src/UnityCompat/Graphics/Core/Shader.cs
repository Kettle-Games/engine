using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace UnityEngine
{
    /// <summary>One property a shader declares (from its ShaderLab Properties block). The renderer's shader layer fills these.</summary>
    public struct ShaderPropertyInfo
    {
        public string name;
        public int id;
        public string description;
        public ShaderPropertyType type;
        public ShaderPropertyFlags flags;
        /// <summary>Default for Float/Range/Int (x), Color/Vector (xyzw).</summary>
        public Vector4 defaultValue;
        /// <summary>Texture default name: "white", "black", "gray", "bump", "red"... </summary>
        public string defaultTexture;
        public TextureDimension textureDimension;
        public Vector2 range;
        public string[] attributes;
    }

    public sealed partial class Shader : Object
    {
        /// <summary>The parsed ShaderLab (owned by the renderer's shader layer).</summary>
        public object Asset;
        /// <summary>The renderer's GPU-side cache for this shader.</summary>
        public object RendererData;
        /// <summary>Bumped when the shader is reloaded or its data changes.</summary>
        public int version;
        /// <summary>Declared properties (empty until the shader layer fills it).</summary>
        public readonly List<ShaderPropertyInfo> Properties = new List<ShaderPropertyInfo>();
        /// <summary>Pass names in order (for FindPassTagValue / passCount). Filled by the shader layer.</summary>
        public readonly List<string> PassNames = new List<string>();
        /// <summary>Keywords the shader declares (multi_compile / shader_feature), filled by the shader layer.</summary>
        public readonly List<string> DeclaredKeywords = new List<string>();
        /// <summary>SubShader/Pass tags (e.g. "RenderType"), filled by the shader layer; looked up by Material.GetTag.</summary>
        public readonly Dictionary<string, string> Tags = new Dictionary<string, string>(StringComparer.Ordinal);
        Dictionary<int, int> propertyIndex;

        public Shader() { }
        public Shader(string name, object asset = null) { this.name = name; Asset = asset; }

        public bool isSupported { get; set; } = true;
        public int renderQueue { get; set; } = (int)RenderQueue.Geometry;
        public int maximumLOD { get; set; } = int.MaxValue;
        public int passCount => Math.Max(1, PassNames.Count);
        public int subshaderCount => 1;
        public LocalKeywordSpace keywordSpace => new LocalKeywordSpace(this);

        /// <summary>Call after changing <see cref="Properties"/> (rebuilds the lookup and bumps the version).</summary>
        public void PropertiesChanged()
        {
            propertyIndex = null;
            version++;
        }

        public int FindPropertyIndex(string propertyName) => FindPropertyIndex(ShaderIds.Peek(propertyName));
        internal int FindPropertyIndex(int id)
        {
            if (id <= 0 || Properties.Count == 0) return -1;
            BuildIndex();
            return propertyIndex.TryGetValue(id, out int idx) ? idx : -1;
        }
        void BuildIndex()
        {
            if (propertyIndex == null)
            {
                var d = new Dictionary<int, int>(Properties.Count);
                for (int i = 0; i < Properties.Count; i++)
                {
                    var p = Properties[i];
                    if (p.id == 0) { p.id = ShaderIds.Get(p.name); Properties[i] = p; }
                    d[p.id] = i;
                }
                propertyIndex = d;
            }
        }
        internal bool HasProperty(int id) => FindPropertyIndex(id) >= 0;
        public int GetPropertyCount() => Properties.Count;
        public string GetPropertyName(int i) => Properties[i].name;
        public int GetPropertyNameId(int i) { BuildIndex(); return Properties[i].id; }
        public string GetPropertyDescription(int i) => Properties[i].description ?? Properties[i].name;
        public ShaderPropertyType GetPropertyType(int i) => Properties[i].type;
        public ShaderPropertyFlags GetPropertyFlags(int i) => Properties[i].flags;
        public float GetPropertyDefaultFloatValue(int i) => Properties[i].defaultValue.x;
        public Vector4 GetPropertyDefaultVectorValue(int i) => Properties[i].defaultValue;
        public int GetPropertyDefaultIntValue(int i) => (int)Properties[i].defaultValue.x;
        public Vector2 GetPropertyRangeLimits(int i) => Properties[i].range;
        public string GetPropertyTextureDefaultName(int i) => Properties[i].defaultTexture;
        public TextureDimension GetPropertyTextureDimension(int i) => Properties[i].textureDimension;
        public string[] GetPropertyAttributes(int i) => Properties[i].attributes ?? Array.Empty<string>();
        public int FindPassTagValue(int passIndex, ShaderTagId tagName) { Log.NotYet("Shader.FindPassTagValue"); return 0; }

        // ---- statics ----
        public static int PropertyToID(string name) => ShaderIds.Get(name);
        public static Shader Find(string name) => ShaderLibrary.Find(name);

        public static int globalMaximumLOD { get => GlobalShaderState.globalMaximumLOD; set => GlobalShaderState.globalMaximumLOD = value; }
        public static string globalRenderPipeline { get => GlobalShaderState.globalRenderPipeline; set => GlobalShaderState.globalRenderPipeline = value; }
        public static GlobalKeyword[] enabledGlobalKeywords
        {
            get { var l = new List<GlobalKeyword>(); foreach (var k in GlobalShaderState.Keywords) l.Add(new GlobalKeyword(k)); return l.ToArray(); }
        }

        static PropertySheet G => GlobalShaderState.Properties;
        public static void SetGlobalFloat(string name, float value) => G.SetFloat(ShaderIds.Get(name), value);
        public static void SetGlobalFloat(int id, float value) => G.SetFloat(id, value);
        public static void SetGlobalInt(string name, int value) => G.SetFloat(ShaderIds.Get(name), value);
        public static void SetGlobalInt(int id, int value) => G.SetFloat(id, value);
        public static void SetGlobalInteger(string name, int value) => G.SetInt(ShaderIds.Get(name), value);
        public static void SetGlobalInteger(int id, int value) => G.SetInt(id, value);
        public static void SetGlobalVector(string name, Vector4 value) => G.SetVector(ShaderIds.Get(name), value);
        public static void SetGlobalVector(int id, Vector4 value) => G.SetVector(id, value);
        public static void SetGlobalColor(string name, Color value) => G.SetColor(ShaderIds.Get(name), value);
        public static void SetGlobalColor(int id, Color value) => G.SetColor(id, value);
        public static void SetGlobalMatrix(string name, Matrix4x4 value) => G.SetMatrix(ShaderIds.Get(name), value);
        public static void SetGlobalMatrix(int id, Matrix4x4 value) => G.SetMatrix(id, value);
        public static void SetGlobalTexture(string name, Texture value) => G.SetTexture(ShaderIds.Get(name), value);
        public static void SetGlobalTexture(int id, Texture value) => G.SetTexture(id, value);
        public static void SetGlobalTexture(int id, RenderTexture value, RenderTextureSubElement element) => G.SetTexture(id, value);
        public static void SetGlobalFloatArray(string name, float[] values) => G.SetFloatArray(ShaderIds.Get(name), values);
        public static void SetGlobalFloatArray(int id, float[] values) => G.SetFloatArray(id, values);
        public static void SetGlobalFloatArray(string name, List<float> values) => G.SetFloatArray(ShaderIds.Get(name), values);
        public static void SetGlobalFloatArray(int id, List<float> values) => G.SetFloatArray(id, values);
        public static void SetGlobalVectorArray(string name, Vector4[] values) => G.SetVectorArray(ShaderIds.Get(name), values);
        public static void SetGlobalVectorArray(int id, Vector4[] values) => G.SetVectorArray(id, values);
        public static void SetGlobalVectorArray(string name, List<Vector4> values) => G.SetVectorArray(ShaderIds.Get(name), values);
        public static void SetGlobalVectorArray(int id, List<Vector4> values) => G.SetVectorArray(id, values);
        public static void SetGlobalMatrixArray(string name, Matrix4x4[] values) => G.SetMatrixArray(ShaderIds.Get(name), values);
        public static void SetGlobalMatrixArray(int id, Matrix4x4[] values) => G.SetMatrixArray(id, values);
        public static void SetGlobalMatrixArray(int id, List<Matrix4x4> values) => G.SetMatrixArray(id, values);
        public static void SetGlobalBuffer(string name, ComputeBuffer value) => G.SetBuffer(ShaderIds.Get(name), value);
        public static void SetGlobalBuffer(int id, ComputeBuffer value) => G.SetBuffer(id, value);
        public static void SetGlobalBuffer(int id, GraphicsBuffer value) => G.SetBuffer(id, value);

        public static float GetGlobalFloat(string name) => GetGlobalFloat(ShaderIds.Get(name));
        public static float GetGlobalFloat(int id) => G.TryGetFloat(id, out var v) ? v : 0f;
        public static int GetGlobalInt(string name) => (int)GetGlobalFloat(name);
        public static int GetGlobalInt(int id) => (int)GetGlobalFloat(id);
        public static int GetGlobalInteger(int id) => G.TryGetInt(id, out var v) ? v : 0;
        public static Vector4 GetGlobalVector(string name) => GetGlobalVector(ShaderIds.Get(name));
        public static Vector4 GetGlobalVector(int id) => G.TryGetVector(id, out var v) ? v : default;
        public static Color GetGlobalColor(string name) => GetGlobalColor(ShaderIds.Get(name));
        public static Color GetGlobalColor(int id) => G.TryGetColor(id, out var v) ? v : default;
        public static Matrix4x4 GetGlobalMatrix(string name) => GetGlobalMatrix(ShaderIds.Get(name));
        public static Matrix4x4 GetGlobalMatrix(int id) => G.TryGetMatrix(id, out var v) ? v : default;
        public static Texture GetGlobalTexture(string name) => GetGlobalTexture(ShaderIds.Get(name));
        public static Texture GetGlobalTexture(int id) => G.TryGetTexture(id, out var v) ? v : null;
        public static Vector4[] GetGlobalVectorArray(int id) => G.VectorArrays != null && G.VectorArrays.TryGetValue(id, out var v) ? v : null;
        public static float[] GetGlobalFloatArray(int id) => G.FloatArrays != null && G.FloatArrays.TryGetValue(id, out var v) ? v : null;

        public static void EnableKeyword(string keyword) => GlobalShaderState.EnableKeyword(keyword);
        public static void DisableKeyword(string keyword) => GlobalShaderState.DisableKeyword(keyword);
        public static bool IsKeywordEnabled(string keyword) => GlobalShaderState.IsKeywordEnabled(keyword);
        public static void EnableKeyword(in GlobalKeyword keyword) => GlobalShaderState.EnableKeyword(keyword.name);
        public static void DisableKeyword(in GlobalKeyword keyword) => GlobalShaderState.DisableKeyword(keyword.name);
        public static bool IsKeywordEnabled(in GlobalKeyword keyword) => GlobalShaderState.IsKeywordEnabled(keyword.name);
        public static void SetKeyword(in GlobalKeyword keyword, bool value) { if (value) EnableKeyword(keyword); else DisableKeyword(keyword); }
        public static void WarmupAllShaders() { }
    }

    public enum RenderTextureSubElement { Color = 0, Depth = 1, Stencil = 2, Default = 3 }
}

namespace UnityEngine.Rendering
{
    public readonly struct GlobalKeyword
    {
        public readonly string name;
        public GlobalKeyword(string name) { this.name = name; }
        public static GlobalKeyword Create(string name) => new GlobalKeyword(name);
        public override string ToString() => name;
    }

    public readonly struct LocalKeyword : IEquatable<LocalKeyword>
    {
        public readonly string name;
        public readonly bool isValid;
        public bool isOverridable => true;
        public bool isDynamic => false;
        public ShaderKeywordType type => ShaderKeywordType.UserDefined;
        public LocalKeyword(Shader shader, string name) { this.name = name; isValid = shader != null && !string.IsNullOrEmpty(name); }
        public LocalKeyword(ComputeShader shader, string name) { this.name = name; isValid = !string.IsNullOrEmpty(name); }
        public bool Equals(LocalKeyword o) => name == o.name;
        public override bool Equals(object o) => o is LocalKeyword k && Equals(k);
        public override int GetHashCode() => name?.GetHashCode() ?? 0;
        public static bool operator ==(LocalKeyword a, LocalKeyword b) => a.Equals(b);
        public static bool operator !=(LocalKeyword a, LocalKeyword b) => !a.Equals(b);
        public override string ToString() => name;
    }

    public enum ShaderKeywordType { None = 0, BuiltinDefault = 2, UserDefined = 16, Plugin = 32 }

    public readonly struct LocalKeywordSpace
    {
        readonly Shader shader;
        public LocalKeywordSpace(Shader shader) { this.shader = shader; }
        public int keywordCount => shader?.DeclaredKeywords.Count ?? 0;
        public string[] keywordNames => shader?.DeclaredKeywords.ToArray() ?? Array.Empty<string>();
        public LocalKeyword FindKeyword(string name) => new LocalKeyword(shader, name);
    }

    public struct ShaderKeyword
    {
        public readonly string name;
        public ShaderKeyword(string keywordName) { name = keywordName; }
        public ShaderKeyword(Shader shader, string keywordName) { name = keywordName; }
        public bool IsValid() => !string.IsNullOrEmpty(name);
        public string GetKeywordName() => name;
        public override string ToString() => name;
    }

    public readonly struct ShaderTagId : IEquatable<ShaderTagId>
    {
        public static readonly ShaderTagId none = default;
        public readonly string name;
        public ShaderTagId(string name) { this.name = name; }
        public bool Equals(ShaderTagId o) => name == o.name;
        public override bool Equals(object o) => o is ShaderTagId t && Equals(t);
        public override int GetHashCode() => name?.GetHashCode() ?? 0;
        public static bool operator ==(ShaderTagId a, ShaderTagId b) => a.Equals(b);
        public static bool operator !=(ShaderTagId a, ShaderTagId b) => !a.Equals(b);
        public static explicit operator ShaderTagId(string name) => new ShaderTagId(name);
        public static explicit operator string(ShaderTagId t) => t.name;
    }
}

namespace UnityEngine
{
    /// <summary>Compute shaders aren't supported; the type exists for signatures.</summary>
    public sealed class ComputeShader : Object
    {
        public int FindKernel(string name) { Kettle.Log.NotYet("ComputeShader"); return 0; }
        public bool HasKernel(string name) => false;
        public void SetFloat(string name, float v) { }
        public void SetInt(string name, int v) { }
        public void SetVector(string name, Vector4 v) { }
        public void SetBuffer(int kernel, string name, ComputeBuffer b) { }
        public void SetTexture(int kernel, string name, Texture t) { }
        public void Dispatch(int kernel, int x, int y, int z) { Kettle.Log.NotYet("ComputeShader.Dispatch"); }
    }

    public enum ComputeBufferType { Default = 0, Raw = 1, Append = 2, Counter = 4, Constant = 8, Structured = 16, IndirectArguments = 256 }

    /// <summary>CPU-side structured buffer: data kept for the renderer to upload (`version` bumps on SetData).</summary>
    public class ComputeBuffer : IDisposable
    {
        public readonly int count, stride;
        public readonly ComputeBufferType type;
        public byte[] Data;
        public int version;
        public object RendererData;
        public string name { get; set; }
        public ComputeBuffer(int count, int stride) : this(count, stride, ComputeBufferType.Default) { }
        public ComputeBuffer(int count, int stride, ComputeBufferType type) { this.count = count; this.stride = stride; this.type = type; Data = new byte[count * stride]; }
        public bool IsValid() => Data != null;
        public void Release() { Data = null; RendererData = null; }
        public void Dispose() => Release();
        public void SetData(Array data)
        {
            if (Data == null || data == null) return;
            int bytes = Math.Min(Data.Length, System.Runtime.InteropServices.Marshal.SizeOf(data.GetType().GetElementType()) * data.Length);
            Buffer.BlockCopy(data, 0, Data, 0, bytes);
            version++;
        }
        public void SetData<T>(T[] data) where T : struct => SetData((Array)data);
        public void SetData<T>(List<T> data) where T : struct => SetData((Array)data.ToArray());
    }

    public class GraphicsBuffer : IDisposable
    {
        [Flags] public enum Target { Vertex = 1, Index = 2, CopySource = 4, CopyDestination = 8, Structured = 16, Raw = 32, Append = 64, Counter = 128, IndirectArguments = 256, Constant = 512 }
        public readonly Target target;
        public readonly int count, stride;
        public byte[] Data;
        public int version;
        public object RendererData;
        public string name { get; set; }
        public GraphicsBuffer(Target target, int count, int stride) { this.target = target; this.count = count; this.stride = stride; Data = new byte[count * stride]; }
        public bool IsValid() => Data != null;
        public void Release() { Data = null; RendererData = null; }
        public void Dispose() => Release();
        public void SetData(Array data)
        {
            if (Data == null || data == null) return;
            int bytes = Math.Min(Data.Length, System.Runtime.InteropServices.Marshal.SizeOf(data.GetType().GetElementType()) * data.Length);
            Buffer.BlockCopy(data, 0, Data, 0, bytes);
            version++;
        }
        public void SetData<T>(T[] data) where T : struct => SetData((Array)data);
        public void SetData<T>(List<T> data) where T : struct => SetData((Array)data.ToArray());
    }
}
