using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Render
{
    /// <summary>Global shader property name ↔ id table (engine side).</summary>
    public static class PropertyIds
    {
        static readonly Dictionary<string, int> ids = new Dictionary<string, int>();
        static readonly List<string> names = new List<string>();
        public static int Get(string name)
        {
            lock (ids)
            {
                if (ids.TryGetValue(name, out int id)) return id;
                id = names.Count; names.Add(name); ids[name] = id;
                return id;
            }
        }
        public static string Name(int id) => names[id];
        public static int Count => names.Count;
    }

    /// <summary>A texture as the renderer sees it: GPU handle + sampling state.</summary>
    public sealed class TextureRef
    {
        public GpuTexture Texture;
        public SamplerKey Sampler;
        public int Version;
    }

    public enum FilterMode : byte { Point, Bilinear, Trilinear }
    public enum WrapMode : byte { Repeat, Clamp, Mirror, MirrorOnce }
    public struct SamplerKey : IEquatable<SamplerKey>
    {
        public FilterMode Filter;
        public WrapMode WrapU, WrapV, WrapW;
        public byte Aniso;
        public bool Compare;
        public bool Equals(SamplerKey o) => Filter == o.Filter && WrapU == o.WrapU && WrapV == o.WrapV && WrapW == o.WrapW && Aniso == o.Aniso && Compare == o.Compare;
        public override bool Equals(object obj) => obj is SamplerKey o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Filter, WrapU, WrapV, WrapW, Aniso, Compare);
        public static SamplerKey LinearRepeat => new SamplerKey { Filter = FilterMode.Bilinear };
        public static SamplerKey LinearClamp => new SamplerKey { Filter = FilterMode.Bilinear, WrapU = WrapMode.Clamp, WrapV = WrapMode.Clamp, WrapW = WrapMode.Clamp };
    }

    /// <summary>Named shader values (material, property block, globals, per-frame values).
    /// Floats are stored as Vector4 (x). Lookups by property id.</summary>
    public sealed class PropertySheet
    {
        public readonly Dictionary<int, Vector4> Vectors = new Dictionary<int, Vector4>();
        public readonly Dictionary<int, Matrix4x4> Matrices = new Dictionary<int, Matrix4x4>();
        public readonly Dictionary<int, TextureRef> Textures = new Dictionary<int, TextureRef>();
        public readonly Dictionary<int, Vector4[]> VectorArrays = new Dictionary<int, Vector4[]>();
        public readonly Dictionary<int, Matrix4x4[]> MatrixArrays = new Dictionary<int, Matrix4x4[]>();
        public readonly Dictionary<int, float[]> FloatArrays = new Dictionary<int, float[]>();
        public int Version;

        public void Clear() { Vectors.Clear(); Matrices.Clear(); Textures.Clear(); VectorArrays.Clear(); MatrixArrays.Clear(); FloatArrays.Clear(); Version++; }
        public void SetFloat(int id, float v) { Vectors[id] = new Vector4(v, 0, 0, 0); Version++; }
        public void SetVector(int id, Vector4 v) { Vectors[id] = v; Version++; }
        public void SetMatrix(int id, Matrix4x4 m) { Matrices[id] = m; Version++; }
        public void SetTexture(int id, TextureRef t) { Textures[id] = t; Version++; }
        public void SetFloat(string n, float v) => SetFloat(PropertyIds.Get(n), v);
        public void SetVector(string n, Vector4 v) => SetVector(PropertyIds.Get(n), v);
        public void SetMatrix(string n, Matrix4x4 m) => SetMatrix(PropertyIds.Get(n), m);
        public void SetTexture(string n, TextureRef t) => SetTexture(PropertyIds.Get(n), t);
    }
}
