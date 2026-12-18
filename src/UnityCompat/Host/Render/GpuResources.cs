using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Kettle.Shaders;
using SDL;
using UnityEngine;
using N = System.Numerics;
using RSheet = Kettle.Render.PropertySheet;
using RIds = Kettle.Render.PropertyIds;
using TextureRef = Kettle.Render.TextureRef;
using SamplerKey = Kettle.Render.SamplerKey;
using RFilter = Kettle.Render.FilterMode;
using RWrap = Kettle.Render.WrapMode;
using GpuMesh = Kettle.Render.GpuMesh;
using GpuTexture = Kettle.Render.GpuTexture;
using GpuDevice = Kettle.Render.GpuDevice;
using MeshVertex = Kettle.Render.MeshVertex;
using SubMeshRange = Kettle.Render.SubMeshRange;
using Topology = Kettle.Render.Topology;
using MaterialData = Kettle.Render.MaterialData;
using UploadRing = Kettle.Render.UploadRing;

namespace Kettle.Compat
{
    /// <summary>The GPU side of the compat objects: Mesh → GpuMesh, Texture → TextureRef, Material → MaterialData,
    /// property sheets → renderer sheets. Each object keeps its GPU data in its RendererData field and is converted
    /// again only when its version changes. Colours are converted to linear here (Bards is a linear-space project).</summary>
    public sealed class GpuResources
    {
        readonly GpuDevice dev;
        readonly UploadRing ring;
        readonly TextureRef white;
        public ShaderAsset ErrorShader;

        public GpuResources(GpuDevice dev, UploadRing ring, TextureRef white)
        {
            this.dev = dev; this.ring = ring; this.white = white;
            try { ErrorShader = BuiltinShaderLibrary.ErrorShader; } catch (Exception e) { Log.Exception(e, "error shader"); }
        }

        // ---------------- property ids: compat id → renderer id ----------------
        int[] idMap = new int[1024];
        public int MapId(int compatId)
        {
            if (compatId <= 0) return -1;
            if (compatId >= idMap.Length) Array.Resize(ref idMap, Math.Max(compatId + 1, idMap.Length * 2));
            int r = idMap[compatId];
            if (r == 0) { var name = ShaderIds.Name(compatId); if (name == null) return -1; r = idMap[compatId] = RIds.Get(name) + 1; }
            return r - 1;
        }
        readonly Dictionary<int, int> texelSizeIds = new Dictionary<int, int>();
        int TexelSizeId(int renderId)
        {
            if (!texelSizeIds.TryGetValue(renderId, out var id)) texelSizeIds[renderId] = id = RIds.Get(RIds.Name(renderId) + "_TexelSize");
            return id;
        }
        readonly Dictionary<int, int> stIds = new Dictionary<int, int>();
        int StId(int renderId)
        {
            if (!stIds.TryGetValue(renderId, out var id)) stIds[renderId] = id = RIds.Get(RIds.Name(renderId) + "_ST");
            return id;
        }

        public static N.Vector4 V(Vector4 v) => new N.Vector4(v.x, v.y, v.z, v.w);
        public static N.Vector4 Lin(Color c) { var l = c.linear; return new N.Vector4(l.r, l.g, l.b, l.a); }
        public static N.Vector3 V3(Vector3 v) => new N.Vector3(v.x, v.y, v.z);
        /// <summary>Unity Matrix4x4 → the renderer's Numerics form (same bytes: Numerics row i = Unity column i).</summary>
        public static N.Matrix4x4 M(in Matrix4x4 m) => new N.Matrix4x4(
            m.m00, m.m10, m.m20, m.m30,
            m.m01, m.m11, m.m21, m.m31,
            m.m02, m.m12, m.m22, m.m32,
            m.m03, m.m13, m.m23, m.m33);

        /// <summary>Copies a compat sheet into a renderer sheet (cleared first). colorsLinear: Unity converts material,
        /// property-block and global colours to linear in a linear-space project.</summary>
        public void Convert(PropertySheet src, RSheet dst)
        {
            dst.Clear();
            if (src == null) return;
            if (src.Floats != null) foreach (var kv in src.Floats) { int id = MapId(kv.Key); if (id >= 0) dst.Vectors[id] = new N.Vector4(kv.Value, 0, 0, 0); }
            if (src.Ints != null) foreach (var kv in src.Ints) { int id = MapId(kv.Key); if (id >= 0) dst.Vectors[id] = new N.Vector4(kv.Value, 0, 0, 0); }
            if (src.Colors != null) foreach (var kv in src.Colors) { int id = MapId(kv.Key); if (id >= 0) dst.Vectors[id] = Lin(kv.Value); }
            if (src.Vectors != null) foreach (var kv in src.Vectors) { int id = MapId(kv.Key); if (id >= 0) dst.Vectors[id] = V(kv.Value); }
            if (src.Matrices != null) foreach (var kv in src.Matrices) { int id = MapId(kv.Key); if (id >= 0) dst.Matrices[id] = M(kv.Value); }
            if (src.TextureST != null) foreach (var kv in src.TextureST) { int id = MapId(kv.Key); if (id >= 0) dst.Vectors[StId(id)] = V(kv.Value); }
            if (src.Textures != null)
                foreach (var kv in src.Textures)
                {
                    int id = MapId(kv.Key); if (id < 0) continue;
                    var t = kv.Value;
                    var tr = t ? Texture(t) : null;
                    if (tr != null)
                    {
                        dst.Textures[id] = tr;
                        dst.Vectors[TexelSizeId(id)] = new N.Vector4(1f / Math.Max(1, t.width), 1f / Math.Max(1, t.height), t.width, t.height);
                    }
                }
            if (src.FloatArrays != null) foreach (var kv in src.FloatArrays) { int id = MapId(kv.Key); if (id >= 0 && kv.Value != null) dst.FloatArrays[id] = kv.Value; }
            if (src.VectorArrays != null)
                foreach (var kv in src.VectorArrays)
                {
                    int id = MapId(kv.Key); if (id < 0 || kv.Value == null) continue;
                    dst.VectorArrays[id] = System.Runtime.CompilerServices.Unsafe.As<N.Vector4[]>(kv.Value);   // same layout; the compat sheet owns this array (it copies on Set), so sharing it costs no allocation
                }
            if (src.MatrixArrays != null)
                foreach (var kv in src.MatrixArrays)
                {
                    int id = MapId(kv.Key); if (id < 0 || kv.Value == null) continue;
                    dst.MatrixArrays[id] = System.Runtime.CompilerServices.Unsafe.As<N.Matrix4x4[]>(kv.Value);   // Numerics matrices hold Unity's bytes (see M), so this is the same data
                }
            dst.Version++;
        }
        /// <summary>A copy (conversion only runs when the source sheet's version changes).</summary>

        // ---------------- materials ----------------
        sealed class MatState { public MaterialData Data = new MaterialData(); public int Version = int.MinValue; public Shader Shader; }

        public MaterialData Material(Material m)
        {
            if (!m) return null;
            var st = m.RendererData as MatState;
            if (st == null) m.RendererData = st = new MatState();
            int v = m.version;
            if (st.Version == v) return st.Data;
            st.Version = v;
            var d = st.Data;
            var sh = m.shader;
            d.Shader = sh?.Asset as ShaderAsset ?? ErrorShader;
            d.Name = m.name;
            d.RenderQueue = m.renderQueue;
            Convert(m.Sheet, d.Props);
            if (!d.Keywords.SetEquals(m.Keywords)) { d.Keywords.Clear(); foreach (var k in m.Keywords) d.Keywords.Add(k); d.KeywordsVersion++; }
            d.DisabledPasses.Clear(); foreach (var k in m.DisabledPasses) d.DisabledPasses.Add(k);
            d.Version++;
            return d;
        }

        // ---------------- property blocks ----------------
        sealed class BlockState { public RSheet Sheet = new RSheet(); public int Version = int.MinValue; public long LastFrame; }
        readonly Dictionary<MaterialPropertyBlock, BlockState> blocks = new Dictionary<MaterialPropertyBlock, BlockState>(ReferenceEqualityComparer.Instance);
        long frame;

        public RSheet Block(MaterialPropertyBlock b)
        {
            if (b == null || b.isEmpty) return null;
            if (!blocks.TryGetValue(b, out var st)) blocks[b] = st = new BlockState();
            st.LastFrame = frame;
            if (st.Version != b.version) { st.Version = b.version; Convert(b.Sheet, st.Sheet); }
            return st.Sheet;
        }

        readonly List<MaterialPropertyBlock> stale = new List<MaterialPropertyBlock>();
        readonly List<Texture> liveTextures = new List<Texture>(256);

        /// <summary>Once a frame, before drawing: re-uploads textures whose contents changed, forgets old blocks.</summary>
        public void BeginFrame()
        {
            frame++;
            for (int i = 0; i < liveTextures.Count; i++)
            {
                var t = liveTextures[i];
                if (t == null || t.RendererData == null) { liveTextures.RemoveAt(i--); continue; }
                if (((TexState)t.RendererData).Version != t.version) Texture(t);
            }
            if ((frame & 255) == 0)
            {
                stale.Clear();
                foreach (var kv in blocks) if (frame - kv.Value.LastFrame > 600) stale.Add(kv.Key);
                foreach (var b in stale) blocks.Remove(b);
            }
        }

        // ---------------- textures ----------------
        sealed class TexState { public TextureRef Ref = new TextureRef(); public int Version = int.MinValue, SamplerVersion = int.MinValue; public int W, H; public SDL_GPUTextureFormat Format; public bool Target; }

        public TextureRef Texture(Texture t)
        {
            if (!t) return null;
            var st = t.RendererData as TexState;
            if (st == null) { t.RendererData = st = new TexState(); liveTextures.Add(t); }
            if (st.SamplerVersion != t.samplerVersion || st.Ref.Sampler.Equals(default(SamplerKey)) && st.SamplerVersion == int.MinValue)
            {
                st.SamplerVersion = t.samplerVersion;
                st.Ref.Sampler = Sampler(t);
            }
            if (st.Version == t.version && st.Ref.Texture != null) return st.Ref;
            st.Version = t.version;
            try
            {
                if (t is Texture2D t2) Upload2D(t2, st);
                else if (t is RenderTexture rt) EnsureTarget(rt, st);
                else { Log.NotYet("texture type " + t.GetType().Name); st.Ref.Texture = white.Texture; }
            }
            catch (Exception e) { Log.Exception(e, "texture upload " + t.name); st.Ref.Texture = white.Texture; }
            st.Ref.Version++;
            return st.Ref;
        }

        /// <summary>The colour target of a render texture (cameras render into it).</summary>
        public GpuTexture RenderTarget(RenderTexture rt) { var r = Texture(rt); return r?.Texture; }

        static SamplerKey Sampler(Texture t)
        {
            var k = new SamplerKey
            {
                Filter = t.filterMode == FilterMode.Point ? RFilter.Point : t.filterMode == FilterMode.Trilinear ? RFilter.Trilinear : RFilter.Bilinear,
                WrapU = Wrap(t.wrapModeU), WrapV = Wrap(t.wrapModeV), WrapW = Wrap(t.wrapModeV),
                Aniso = (byte)Math.Clamp(t.anisoLevel, 0, 16),
            };
            return k;
        }
        static RWrap Wrap(TextureWrapMode m) => m switch
        {
            TextureWrapMode.Clamp => RWrap.Clamp, TextureWrapMode.Mirror => RWrap.Mirror, TextureWrapMode.MirrorOnce => RWrap.MirrorOnce, _ => RWrap.Repeat,
        };

        unsafe void Upload2D(Texture2D t, TexState st)
        {
            int w = Math.Max(1, t.width), h = Math.Max(1, t.height);
            bool hdr = t.PixelsHDR != null;
            var fmt = hdr ? SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32G32B32A32_FLOAT
                : t.isDataSRGB ? SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB : SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM;
            bool mips = t.mipChainRequested && !hdr && (w > 1 || h > 1);
            int levels = mips ? 1 + (int)Math.Floor(Math.Log2(Math.Max(w, h))) : 1;
            if (st.Ref.Texture == null || st.W != w || st.H != h || st.Format != fmt || st.Ref.Texture.Levels != levels || st.Target)
            {
                if (st.Ref.Texture != null && st.Ref.Texture != white.Texture) st.Ref.Texture.Dispose();
                var usage = SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
                if (mips) usage |= SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET;
                st.Ref.Texture = GpuTexture.Create(dev, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, fmt, w, h, 1, levels, usage);
                st.W = w; st.H = h; st.Format = fmt; st.Target = false;
            }
            // Unity rows are bottom-first and Unity's uv (0,0) is the bottom-left: uploading row 0 first keeps v=0 on that row.
            if (hdr)
            {
                var px = t.PixelsHDR;
                if (px.Length < w * h) return;
                st.Ref.Texture.Upload(MemoryMarshal.AsBytes(new ReadOnlySpan<Color>(px, 0, w * h)));
            }
            else
            {
                var px = t.Pixels32;
                if (px == null || px.Length < w * h) { st.Ref.Texture.Upload(new byte[w * h * 4]); return; }
                st.Ref.Texture.Upload(MemoryMarshal.AsBytes(new ReadOnlySpan<Color32>(px, 0, w * h)));
            }
            if (mips) st.Ref.Texture.GenerateMips();
        }

        void EnsureTarget(RenderTexture rt, TexState st)
        {
            int w = Math.Max(1, rt.width), h = Math.Max(1, rt.height);
            var fmt = TargetFormat(rt);
            if (st.Ref.Texture != null && st.W == w && st.H == h && st.Format == fmt && st.Target) return;
            if (st.Ref.Texture != null && st.Ref.Texture != white.Texture) st.Ref.Texture.Dispose();
            st.Ref.Texture = GpuTexture.CreateTarget(dev, w, h, fmt, sampled: true, name: rt.name);
            st.W = w; st.H = h; st.Format = fmt; st.Target = true;
        }

        static SDL_GPUTextureFormat TargetFormat(RenderTexture rt)
        {
            switch (rt.format)
            {
                case RenderTextureFormat.ARGBHalf: case RenderTextureFormat.DefaultHDR: case RenderTextureFormat.RGB111110Float:
                    return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT;
                case RenderTextureFormat.ARGBFloat: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32G32B32A32_FLOAT;
                case RenderTextureFormat.RFloat: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32_FLOAT;
                case RenderTextureFormat.RHalf: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16_FLOAT;
                case RenderTextureFormat.RGHalf: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16_FLOAT;
                case RenderTextureFormat.RGFloat: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32G32_FLOAT;
                case RenderTextureFormat.R8: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8_UNORM;
                case RenderTextureFormat.RG16: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8_UNORM;
                case RenderTextureFormat.R16: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16_UNORM;
                case RenderTextureFormat.Depth: case RenderTextureFormat.Shadowmap: return SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT;
                default: return rt.sRGB ? SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB : SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM;
            }
        }

        public void Release(Texture t)
        {
            if (t?.RendererData is TexState st && st.Ref.Texture != null && st.Ref.Texture != white.Texture) { st.Ref.Texture.Dispose(); st.Ref.Texture = null; }
            if (t != null) t.RendererData = null;
        }

        // ---------------- meshes ----------------
        MeshVertex[] vscratch = new MeshVertex[1024];
        SubMeshRange[] noSubmeshes = Array.Empty<SubMeshRange>();

        public GpuMesh Mesh(Mesh m)
        {
            if (!m) return null;
            var g = m.RendererData as GpuMesh;
            if (g == null) m.RendererData = g = new GpuMesh();
            if (g.SourceVersion == m.version) return g;
            g.SourceVersion = m.version;
            int n = m.vertexCount;
            if (vscratch.Length < n) vscratch = new MeshVertex[Math.Max(n, vscratch.Length * 2)];
            var pos = m.Positions; var nor = m.Normals; var tan = m.Tangents; var col = m.Colors; var uv0 = m.UV(0); var uv1 = m.UV(1); var uv2 = m.UV(2); var uv3 = m.UV(3);
            for (int i = 0; i < n; i++)
            {
                ref var v = ref vscratch[i];
                var p = pos[i]; v.Px = p.x; v.Py = p.y; v.Pz = p.z;
                if (!nor.IsEmpty) { var q = nor[i]; v.Nx = q.x; v.Ny = q.y; v.Nz = q.z; } else { v.Nx = 0; v.Ny = 1; v.Nz = 0; }
                if (!tan.IsEmpty) { var q = tan[i]; v.Tx = q.x; v.Ty = q.y; v.Tz = q.z; v.Tw = q.w; } else { v.Tx = 1; v.Ty = 0; v.Tz = 0; v.Tw = 1; }
                if (!col.IsEmpty) { var c = col[i]; v.R = c.r; v.G = c.g; v.B = c.b; v.A = c.a; } else { v.R = v.G = v.B = v.A = 1; }
                if (!uv0.IsEmpty) { var u = uv0[i]; v.U0 = u.x; v.V0 = u.y; v.U0z = u.z; v.U0w = u.w; } else { v.U0 = v.V0 = v.U0z = v.U0w = 0; }
                if (!uv1.IsEmpty) { var u = uv1[i]; v.U1 = u.x; v.V1 = u.y; v.U1z = u.z; v.U1w = u.w; } else { v.U1 = v.V1 = v.U1z = v.U1w = 0; }
                if (!uv2.IsEmpty) { var u = uv2[i]; v.U2 = u.x; v.V2 = u.y; v.U2z = u.z; v.U2w = u.w; } else { v.U2 = v.V2 = v.U2z = v.U2w = 0; }
                if (!uv3.IsEmpty) { var u = uv3[i]; v.U3 = u.x; v.V3 = u.y; v.U3z = u.z; v.U3w = u.w; } else { v.U3 = v.V3 = v.U3z = v.U3w = 0; }
            }
            g.Upload(dev, ring, new ReadOnlySpan<MeshVertex>(vscratch, 0, n), m.Indices);
            int sc = m.subMeshCount;
            if (g.SubMeshes.Length != sc) g.SubMeshes = new SubMeshRange[sc];
            for (int i = 0; i < sc; i++)
            {
                var s = m.SubMesh(i);
                g.SubMeshes[i] = new SubMeshRange { IndexStart = s.indexStart, IndexCount = s.indexCount, BaseVertex = s.baseVertex, Topology = Topo(s.topology) };
            }
            var b = m.bounds;
            g.Bounds = new Kettle.Render.Vector3Bounds { Min = V3(b.min), Max = V3(b.max) };
            return g;
        }

        static Topology Topo(MeshTopology t) => t switch
        {
            MeshTopology.Lines => Topology.Lines, MeshTopology.LineStrip => Topology.LineStrip, MeshTopology.Points => Topology.Points, _ => Topology.Triangles,
        };

        public void Release(Mesh m)
        {
            if (m?.RendererData is GpuMesh g) g.Dispose();
            if (m != null) m.RendererData = null;
        }
    }
}
