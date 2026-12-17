using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat
{
    /// <summary>The one global shader property name ↔ id table (Shader.PropertyToID). Ids are dense, starting at 1.</summary>
    public static class ShaderIds
    {
        static readonly object gate = new object();
        static readonly Dictionary<string, int> ids = new Dictionary<string, int>(StringComparer.Ordinal);
        static readonly List<string> names = new List<string> { "" };

        public static int Get(string name)
        {
            if (name == null) return 0;
            lock (gate)
            {
                if (ids.TryGetValue(name, out int id)) return id;
                id = names.Count;
                names.Add(name);
                ids.Add(name, id);
                return id;
            }
        }

        /// <summary>The id of a name if it was ever registered, else 0 (no registration).</summary>
        public static int Peek(string name)
        {
            if (name == null) return 0;
            lock (gate) return ids.TryGetValue(name, out int id) ? id : 0;
        }

        public static string Name(int id)
        {
            lock (gate) return id > 0 && id < names.Count ? names[id] : null;
        }

        public static int Count { get { lock (gate) return names.Count; } }

        // Ids the compat layer itself uses.
        public static readonly int MainTex = Get("_MainTex");
        public static readonly int BaseMap = Get("_BaseMap");
        public static readonly int Color = Get("_Color");
        public static readonly int BaseColor = Get("_BaseColor");
    }

    /// <summary>A set of shader properties keyed by id: the storage of Material, MaterialPropertyBlock and the global state.
    /// Each typed map is created on first use. <see cref="version"/> bumps on every change.</summary>
    public sealed class PropertySheet
    {
        public Dictionary<int, float> Floats;
        public Dictionary<int, int> Ints;
        public Dictionary<int, Color> Colors;
        public Dictionary<int, Vector4> Vectors;
        public Dictionary<int, Matrix4x4> Matrices;
        public Dictionary<int, Texture> Textures;
        /// <summary>Texture scale (xy) and offset (zw) — Unity's `_Name_ST`.</summary>
        public Dictionary<int, Vector4> TextureST;
        public Dictionary<int, float[]> FloatArrays;
        public Dictionary<int, Vector4[]> VectorArrays;
        public Dictionary<int, Matrix4x4[]> MatrixArrays;
        public Dictionary<int, object> Buffers;
        public int version;

        static Dictionary<int, T> Map<T>(ref Dictionary<int, T> d) => d ??= new Dictionary<int, T>();

        public void SetFloat(int id, float v) { Map(ref Floats)[id] = v; version++; }
        public void SetInt(int id, int v) { Map(ref Ints)[id] = v; version++; }
        public void SetColor(int id, Color v) { Map(ref Colors)[id] = v; version++; }
        public void SetVector(int id, Vector4 v) { Map(ref Vectors)[id] = v; version++; }
        public void SetMatrix(int id, Matrix4x4 v) { Map(ref Matrices)[id] = v; version++; }
        public void SetTexture(int id, Texture v) { Map(ref Textures)[id] = v; version++; }
        public void SetTextureST(int id, Vector4 v) { Map(ref TextureST)[id] = v; version++; }
        public void SetFloatArray(int id, float[] v) { Map(ref FloatArrays)[id] = CopyInto(FloatArrays, id, v); version++; }
        public void SetVectorArray(int id, Vector4[] v) { Map(ref VectorArrays)[id] = CopyInto(VectorArrays, id, v); version++; }
        public void SetMatrixArray(int id, Matrix4x4[] v) { Map(ref MatrixArrays)[id] = CopyInto(MatrixArrays, id, v); version++; }
        public void SetBuffer(int id, object v) { Map(ref Buffers)[id] = v; version++; }

        // Unity copies arrays on set (and fixes the size on first set); reuse the old array when it fits.
        static T[] CopyInto<T>(Dictionary<int, T[]> d, int id, T[] v)
        {
            if (v == null) return null;
            if (d.TryGetValue(id, out var old) && old != null && old.Length == v.Length) { Array.Copy(v, old, v.Length); return old; }
            return (T[])v.Clone();
        }
        public void SetFloatArray(int id, List<float> v) => SetFloatArray(id, v?.ToArray());
        public void SetVectorArray(int id, List<Vector4> v) => SetVectorArray(id, v?.ToArray());
        public void SetMatrixArray(int id, List<Matrix4x4> v) => SetMatrixArray(id, v?.ToArray());

        public bool TryGetFloat(int id, out float v)
        {
            if (Floats != null && Floats.TryGetValue(id, out v)) return true;
            if (Ints != null && Ints.TryGetValue(id, out int i)) { v = i; return true; }
            v = 0; return false;
        }
        public bool TryGetInt(int id, out int v)
        {
            if (Ints != null && Ints.TryGetValue(id, out v)) return true;
            if (Floats != null && Floats.TryGetValue(id, out float f)) { v = (int)f; return true; }
            v = 0; return false;
        }
        public bool TryGetVector(int id, out Vector4 v)
        {
            if (Vectors != null && Vectors.TryGetValue(id, out v)) return true;
            if (Colors != null && Colors.TryGetValue(id, out var c)) { v = c; return true; }
            v = default; return false;
        }
        public bool TryGetColor(int id, out Color v)
        {
            if (Colors != null && Colors.TryGetValue(id, out v)) return true;
            if (Vectors != null && Vectors.TryGetValue(id, out var c)) { v = c; return true; }
            v = default; return false;
        }
        public bool TryGetMatrix(int id, out Matrix4x4 v) { if (Matrices != null && Matrices.TryGetValue(id, out v)) return true; v = default; return false; }
        public bool TryGetTexture(int id, out Texture v) { if (Textures != null && Textures.TryGetValue(id, out v)) return true; v = null; return false; }
        public bool TryGetTextureST(int id, out Vector4 v) { if (TextureST != null && TextureST.TryGetValue(id, out v)) return true; v = new Vector4(1, 1, 0, 0); return false; }

        public bool HasFloat(int id) => (Floats != null && Floats.ContainsKey(id)) || (Ints != null && Ints.ContainsKey(id));
        public bool HasInt(int id) => HasFloat(id);
        public bool HasVector(int id) => (Vectors != null && Vectors.ContainsKey(id)) || (Colors != null && Colors.ContainsKey(id));
        public bool HasColor(int id) => HasVector(id);
        public bool HasMatrix(int id) => Matrices != null && Matrices.ContainsKey(id);
        public bool HasTexture(int id) => Textures != null && Textures.ContainsKey(id);
        public bool HasBuffer(int id) => Buffers != null && Buffers.ContainsKey(id);
        public bool Has(int id) => HasFloat(id) || HasVector(id) || HasMatrix(id) || HasTexture(id)
            || (FloatArrays != null && FloatArrays.ContainsKey(id)) || (VectorArrays != null && VectorArrays.ContainsKey(id))
            || (MatrixArrays != null && MatrixArrays.ContainsKey(id)) || HasBuffer(id);

        public bool IsEmpty =>
            (Floats == null || Floats.Count == 0) && (Ints == null || Ints.Count == 0) && (Colors == null || Colors.Count == 0)
            && (Vectors == null || Vectors.Count == 0) && (Matrices == null || Matrices.Count == 0) && (Textures == null || Textures.Count == 0)
            && (TextureST == null || TextureST.Count == 0) && (FloatArrays == null || FloatArrays.Count == 0)
            && (VectorArrays == null || VectorArrays.Count == 0) && (MatrixArrays == null || MatrixArrays.Count == 0)
            && (Buffers == null || Buffers.Count == 0);

        public void Clear()
        {
            Floats?.Clear(); Ints?.Clear(); Colors?.Clear(); Vectors?.Clear(); Matrices?.Clear(); Textures?.Clear();
            TextureST?.Clear(); FloatArrays?.Clear(); VectorArrays?.Clear(); MatrixArrays?.Clear(); Buffers?.Clear();
            version++;
        }

        public void CopyFrom(PropertySheet o)
        {
            // arrays are copied into the ones already here when the sizes match (Graphics.Blit snapshots every frame)
            Floats?.Clear(); Ints?.Clear(); Colors?.Clear(); Vectors?.Clear(); Matrices?.Clear(); Textures?.Clear();
            TextureST?.Clear(); Buffers?.Clear();
            if (o == null) { FloatArrays?.Clear(); VectorArrays?.Clear(); MatrixArrays?.Clear(); version++; return; }
            Copy(o.Floats, ref Floats); Copy(o.Ints, ref Ints); Copy(o.Colors, ref Colors); Copy(o.Vectors, ref Vectors);
            Copy(o.Matrices, ref Matrices); Copy(o.Textures, ref Textures); Copy(o.TextureST, ref TextureST);
            CopyArrays(o.FloatArrays, ref FloatArrays); CopyArrays(o.VectorArrays, ref VectorArrays); CopyArrays(o.MatrixArrays, ref MatrixArrays);
            Copy(o.Buffers, ref Buffers);
            version++;
        }
        static void Copy<T>(Dictionary<int, T> src, ref Dictionary<int, T> dst)
        {
            if (src == null || src.Count == 0) return;
            dst ??= new Dictionary<int, T>(src.Count);
            foreach (var kv in src) dst[kv.Key] = kv.Value;
        }
        static readonly List<int> staleKeys = new List<int>();
        static void CopyArrays<T>(Dictionary<int, T[]> src, ref Dictionary<int, T[]> dst)
        {
            if (src == null || src.Count == 0) { dst?.Clear(); return; }
            dst ??= new Dictionary<int, T[]>(src.Count);
            if (dst.Count > 0)
            {
                staleKeys.Clear();
                foreach (var k in dst.Keys) if (!src.ContainsKey(k)) staleKeys.Add(k);
                foreach (var k in staleKeys) dst.Remove(k);
            }
            foreach (var kv in src)
            {
                var v = kv.Value;
                if (v != null && dst.TryGetValue(kv.Key, out var old) && old != null && old.Length == v.Length) Array.Copy(v, old, v.Length);
                else dst[kv.Key] = (T[])v?.Clone();
            }
        }

        public PropertySheet Clone() { var s = new PropertySheet(); s.CopyFrom(this); return s; }
    }

    /// <summary>Shader.SetGlobal* values and the global keyword set. The renderer reads it every frame
    /// (check <see cref="Version"/> to skip unchanged state).</summary>
    public static class GlobalShaderState
    {
        public static readonly PropertySheet Properties = new PropertySheet();
        public static readonly HashSet<string> Keywords = new HashSet<string>(StringComparer.Ordinal);
        static int keywordVersion;
        public static int Version => Properties.version + keywordVersion;
        public static int globalMaximumLOD = int.MaxValue;
        public static string globalRenderPipeline = "UniversalPipeline";

        public static void EnableKeyword(string k) { if (k != null && Keywords.Add(k)) keywordVersion++; }
        public static void DisableKeyword(string k) { if (k != null && Keywords.Remove(k)) keywordVersion++; }
        public static bool IsKeywordEnabled(string k) => k != null && Keywords.Contains(k);
    }

    /// <summary>Where shaders come from. The lead's shader layer sets <see cref="Resolver"/> (name → Shader, parsing the
    /// ShaderLab on demand); results are cached here so Shader.Find is a dictionary lookup after the first call.</summary>
    public static class ShaderLibrary
    {
        public static Func<string, Shader> Resolver;
        static readonly Dictionary<string, Shader> cache = new Dictionary<string, Shader>(StringComparer.Ordinal);
        static readonly HashSet<string> missing = new HashSet<string>(StringComparer.Ordinal);

        public static Shader Find(string name)
        {
            if (string.IsNullOrEmpty(name)) return null;
            lock (cache)
            {
                if (cache.TryGetValue(name, out var s) && s) return s;
                if (missing.Contains(name) && Resolver == null) return null;
            }
            Shader found = null;
            if (Resolver != null)
            {
                try { found = Resolver(name); }
                catch (Exception e) { Log.Exception(e, "Shader.Find(\"" + name + "\")"); }
            }
            lock (cache)
            {
                if (found != null) { cache[name] = found; missing.Remove(name); }
                else if (missing.Add(name)) Log.Warn("Shader.Find: no shader named \"" + name + "\"");
            }
            return found;
        }

        /// <summary>Registers a shader under its name (asset loading, hot reload). Replaces any earlier one.</summary>
        public static void Register(Shader shader)
        {
            if (shader == null || string.IsNullOrEmpty(shader.name)) return;
            lock (cache) { cache[shader.name] = shader; missing.Remove(shader.name); }
        }

        public static IReadOnlyCollection<Shader> Loaded { get { lock (cache) return new List<Shader>(cache.Values); } }

        /// <summary>Forget everything (shader hot reload re-resolves on the next Find).</summary>
        public static void Clear() { lock (cache) { cache.Clear(); missing.Clear(); } }
    }
}
