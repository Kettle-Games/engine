using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Shaders;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    /// <summary>A compiled pass variant on the GPU with precomputed uniform fill plans.</summary>
    public sealed unsafe class ProgramVariant : IDisposable
    {
        public CompiledVariant Compiled;
        public ShaderAsset Shader;
        public ShaderPass Pass;
        public GpuShader Vs, Ps;
        public StagePlan VsPlan, PsPlan;
        public bool Instanced;
        /// <summary>The instanced-stereo variant: draw it with twice the instances (eye = SV_InstanceID &amp; 1).</summary>
        public bool Stereo;

        public void Dispose() { Vs?.Dispose(); Ps?.Dispose(); }
    }

    public enum ValueSource : byte { Property, ObjectToWorld, WorldToObject, WorldTransformParams, LodFade, RenderingLayer, Zero }

    public struct VarPlan
    {
        public int PropertyId;
        public ValueSource Source;
        public int Offset, Size, Elements, Rows, Columns;
        public UniformClass Class;
        public UniformType Type;
        public float[] Default;      // from the shader's Properties block
    }

    public sealed class BufferPlan
    {
        public int Slot, Size;
        public VarPlan[] Vars;
        public string Name;

        // The renderer's cache of this buffer's filled bytes for one (material, block, frame, globals) state: a draw with
        // the same state copies it and rewrites only the per-draw values (object matrices, LOD fade, rendering layer).
        internal byte[] Image;
        internal PropertySheet ImgMat, ImgBlock;
        internal int ImgMatV, ImgBlockV, ImgFrameV, ImgGlobalV;
        int[] perDrawVars;
        /// <summary>Indices of the variables whose value is per draw rather than from a property sheet.</summary>
        internal int[] PerDrawVars
        {
            get
            {
                if (perDrawVars != null) return perDrawVars;
                var l = new List<int>();
                for (int i = 0; i < Vars.Length; i++) if (Vars[i].Source != ValueSource.Property) l.Add(i);
                return perDrawVars = l.ToArray();
            }
        }
    }

    public sealed class TexturePlan
    {
        public int Slot, PropertyId;
        public bool IsShadow, IsDummy;
        public TextureDimension Dimension;
        public string DefaultName;   // white / black / grey / bump
        public SamplerFilter Filter;
        public SamplerWrap Wrap;
    }

    public sealed class StagePlan
    {
        public BufferPlan[] Buffers;
        public TexturePlan[] Textures;
        public int NumSamplers;
    }

    public static class UniformPlanner
    {
        public static StagePlan Build(StageReflection r, ShaderAsset shader)
        {
            var sp = new StagePlan();
            var bufs = new List<BufferPlan>();
            foreach (var b in r.UniformBuffers)
            {
                var vars = new List<VarPlan>();
                foreach (var v in b.Variables)
                {
                    var vp = new VarPlan
                    {
                        PropertyId = PropertyIds.Get(v.Name), Offset = v.Offset, Size = v.Size, Elements = v.Elements,
                        Rows = v.Rows, Columns = v.Columns, Class = v.Class, Type = v.Type,
                        Source = v.Name switch
                        {
                            "unity_ObjectToWorld" => ValueSource.ObjectToWorld,
                            "unity_WorldToObject" => ValueSource.WorldToObject,
                            "unity_WorldTransformParams" => ValueSource.WorldTransformParams,
                            "unity_LODFade" => ValueSource.LodFade,
                            "unity_RenderingLayer" => ValueSource.RenderingLayer,
                            _ => ValueSource.Property,
                        },
                    };
                    var prop = shader?.FindProperty(v.Name);
                    if (prop != null && prop.Type != ShaderPropertyType.Texture) vp.Default = prop.DefaultVector;
                    else if (v.Name.EndsWith("_ST")) vp.Default = new float[] { 1, 1, 0, 0 };
                    vars.Add(vp);
                }
                bufs.Add(new BufferPlan { Slot = b.Slot, Size = b.Size, Vars = vars.ToArray(), Name = b.Name });
            }
            sp.Buffers = bufs.ToArray();
            var texs = new List<TexturePlan>();
            foreach (var t in r.Textures)
            {
                var prop = shader?.FindProperty(t.Name);
                texs.Add(new TexturePlan
                {
                    Slot = t.Slot, PropertyId = PropertyIds.Get(t.Name ?? ""), IsShadow = t.IsShadow, IsDummy = t.IsDummy, Dimension = t.Dimension,
                    DefaultName = prop?.DefaultTexture ?? "white", Filter = t.Filter, Wrap = t.Wrap,
                });
            }
            sp.Textures = texs.ToArray();
            sp.NumSamplers = r.NumSamplers;
            return sp;
        }
    }

    /// <summary>Looks values up for a draw: per-draw specials, property block, material, frame, globals (in that order).</summary>
    public unsafe struct UniformContext
    {
        public PropertySheet Block, Material, Frame, Global;
        public Matrix4x4 World, WorldInverse;
        public float LodFade;
        public uint RenderingLayer;
        public Matrix4x4[] MatrixOverride;  // unused slot for future per-view arrays

        bool TryVector(int id, out Vector4 v)
        {
            if (Block != null && Block.Vectors.TryGetValue(id, out v)) return true;
            if (Material != null && Material.Vectors.TryGetValue(id, out v)) return true;
            if (Frame != null && Frame.Vectors.TryGetValue(id, out v)) return true;
            if (Global != null && Global.Vectors.TryGetValue(id, out v)) return true;
            v = default; return false;
        }
        bool TryMatrix(int id, out Matrix4x4 m)
        {
            if (Block != null && Block.Matrices.TryGetValue(id, out m)) return true;
            if (Material != null && Material.Matrices.TryGetValue(id, out m)) return true;
            if (Frame != null && Frame.Matrices.TryGetValue(id, out m)) return true;
            if (Global != null && Global.Matrices.TryGetValue(id, out m)) return true;
            m = default; return false;
        }
        bool TryArray<T>(int id, Func<PropertySheet, Dictionary<int, T[]>> pick, out T[] a)
        {
            // no params array / closure: this runs for every array uniform of every draw
            if (Block != null && pick(Block).TryGetValue(id, out a)) return true;
            if (Material != null && pick(Material).TryGetValue(id, out a)) return true;
            if (Frame != null && pick(Frame).TryGetValue(id, out a)) return true;
            if (Global != null && pick(Global).TryGetValue(id, out a)) return true;
            a = null; return false;
        }

        /// <summary>Writes only the per-draw variables (over an image <see cref="Fill"/> made for the same sheets).</summary>
        public void FillPerDraw(BufferPlan plan, byte* dst)
        {
            var idx = plan.PerDrawVars;
            for (int i = 0; i < idx.Length; i++)
            {
                ref readonly var v = ref plan.Vars[idx[i]];
                byte* p = dst + v.Offset;
                switch (v.Source)
                {
                    case ValueSource.ObjectToWorld: WriteMatrix(p, World, v); break;
                    case ValueSource.WorldToObject: WriteMatrix(p, WorldInverse, v); break;
                    case ValueSource.WorldTransformParams: WriteVector(p, new Vector4(0, 0, 0, World.GetDeterminant() < 0 ? -1 : 1), v); break;
                    case ValueSource.LodFade: WriteVector(p, new Vector4(LodFade, 0, 0, 0), v); break;
                    case ValueSource.RenderingLayer: WriteVector(p, new Vector4(BitConverter.Int32BitsToSingle((int)RenderingLayer), 0, 0, 0), v); break;
                    case ValueSource.Zero: new Span<byte>(p, v.Size).Clear(); break;
                }
            }
        }

        public void Fill(BufferPlan plan, byte* dst)
        {
            new Span<byte>(dst, plan.Size).Clear();
            foreach (ref readonly var v in plan.Vars.AsSpan())
            {
                byte* p = dst + v.Offset;
                switch (v.Source)
                {
                    case ValueSource.ObjectToWorld: WriteMatrix(p, World, v); continue;
                    case ValueSource.WorldToObject: WriteMatrix(p, WorldInverse, v); continue;
                    case ValueSource.WorldTransformParams: WriteVector(p, new Vector4(0, 0, 0, World.GetDeterminant() < 0 ? -1 : 1), v); continue;
                    case ValueSource.LodFade: WriteVector(p, new Vector4(LodFade, 0, 0, 0), v); continue;
                    case ValueSource.RenderingLayer: WriteVector(p, new Vector4(BitConverter.Int32BitsToSingle((int)RenderingLayer), 0, 0, 0), v); continue;
                }
                bool isMatrix = v.Class == UniformClass.MatrixColumns || v.Class == UniformClass.MatrixRows;
                if (v.Elements > 0)
                {
                    int stride = isMatrix ? 64 : 16;
                    if (isMatrix && TryArray(v.PropertyId, s => s.MatrixArrays, out var ma))
                        for (int i = 0; i < v.Elements && i < ma.Length && (i + 1) * stride <= v.Size + stride; i++) WriteMatrix(p + i * stride, ma[i], v);
                    else if (TryArray(v.PropertyId, s => s.VectorArrays, out var va))
                        for (int i = 0; i < v.Elements && i < va.Length; i++) WriteVector(p + i * stride, va[i], v, 16);
                    else if (TryArray(v.PropertyId, s => s.FloatArrays, out var fa))
                        for (int i = 0; i < v.Elements && i < fa.Length; i++) WriteVector(p + i * stride, new Vector4(fa[i], 0, 0, 0), v, 4);
                    continue;
                }
                if (isMatrix)
                {
                    if (TryMatrix(v.PropertyId, out var m)) WriteMatrix(p, m, v);
                    else if (v.Rows == 4 && v.Columns == 4) WriteMatrix(p, Matrix4x4.Identity, v);
                    continue;
                }
                if (TryVector(v.PropertyId, out var vec)) WriteVector(p, vec, v);
                else if (v.Default != null) WriteVector(p, new Vector4(v.Default[0], v.Default.Length > 1 ? v.Default[1] : 0, v.Default.Length > 2 ? v.Default[2] : 0, v.Default.Length > 3 ? v.Default[3] : 0), v);
            }
        }

        static void WriteVector(byte* p, Vector4 v, in VarPlan plan, int maxBytes = 16)
        {
            int n = Math.Min(Math.Min(plan.Elements > 0 ? maxBytes : plan.Size, 16), 16) / 4;
            if (n <= 0) return;
            float* f = (float*)p;
            if (plan.Type == UniformType.Int || plan.Type == UniformType.UInt || plan.Type == UniformType.Bool)
            {
                int* ip = (int*)p;
                if (n > 0) ip[0] = (int)v.X; if (n > 1) ip[1] = (int)v.Y; if (n > 2) ip[2] = (int)v.Z; if (n > 3) ip[3] = (int)v.W;
                return;
            }
            if (n > 0) f[0] = v.X; if (n > 1) f[1] = v.Y; if (n > 2) f[2] = v.Z; if (n > 3) f[3] = v.W;
        }

        static void WriteMatrix(byte* p, in Matrix4x4 m, in VarPlan plan)
        {
            // HLSL column_major (default): memory columns == Unity columns == our bytes. row_major: transpose.
            var src = plan.Class == UniformClass.MatrixRows ? Matrix4x4.Transpose(m) : m;
            int bytes = Math.Min(plan.Elements > 0 ? 64 : plan.Size, 64);
            if (plan.Rows == 4 && plan.Columns == 4) { Buffer.MemoryCopy(&src, p, bytes, bytes); return; }
            // float3x3 etc.: each column padded to 16 bytes
            float* s = (float*)&src, d = (float*)p;
            int cols = plan.Class == UniformClass.MatrixRows ? plan.Rows : plan.Columns, rows = plan.Class == UniformClass.MatrixRows ? plan.Columns : plan.Rows;
            for (int c = 0; c < cols; c++)
                for (int r = 0; r < rows; r++)
                    if (c * 16 + r * 4 + 4 <= bytes) d[c * 4 + r] = s[c * 4 + r];
        }

        public TextureRef FindTexture(int id)
        {
            if (Block != null && Block.Textures.TryGetValue(id, out var t) && t?.Texture != null) return t;
            if (Material != null && Material.Textures.TryGetValue(id, out t) && t?.Texture != null) return t;
            if (Frame != null && Frame.Textures.TryGetValue(id, out t) && t?.Texture != null) return t;
            if (Global != null && Global.Textures.TryGetValue(id, out t) && t?.Texture != null) return t;
            return null;
        }
    }
}
