using System;
using System.Collections.Generic;
using System.Numerics;
using Kettle.Shaders;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    /// <summary>Forward renderer: main-light cascaded shadows → opaques (+ skybox) → depth/opaque copies → transparents
    /// → post → LDR target. Callers fill <see cref="Draws"/> and the views every frame.</summary>
    public unsafe sealed class SceneRenderer : IDisposable
    {
        public readonly GpuDevice Dev;
        public readonly UploadRing Uploads;
        public readonly ShaderCompiler Compiler;
        public readonly PropertySheet Globals = new PropertySheet();
        public readonly PropertySheet FrameProps = new PropertySheet();
        public readonly HashSet<string> GlobalKeywords = new HashSet<string>(StringComparer.Ordinal);
        public readonly List<DrawItem> Draws = new List<DrawItem>(4096);
        public LightingSetup Lighting = new LightingSetup();
        public float Time, DeltaTime = 1 / 60f;
        public Action<ViewSetup, bool> ViewCallback;   // (camera, begin) for RenderPipelineManager events
        /// <summary>(camera, colour, after post): the camera's colour before post-processing (HDR) and after it (the target),
        /// for render-pipeline passes (renderer features). Draw into it with <see cref="RenderToTarget"/>.</summary>
        public Action<ViewSetup, GpuTexture, bool> ColorStage;
        /// <summary>Ambient occlusion for the next view rendered (URP's SSAO renderer feature).</summary>
        public SsaoSettings SsaoSettings;
        Ssao ssao;
        static readonly int ZBufferParamsId = PropertyIds.Get("_ZBufferParams");
        public int DrawCallsLastFrame, ShadowDrawsLastFrame;
        /// <summary>Instanced stereo, last frame: draws that drew both eyes at once, and items that had to go once per eye.</summary>
        public int StereoDrawsLastFrame, PerEyeItemsLastFrame;

        readonly Dictionary<(ShaderAsset, int, string, string, bool, bool), ProgramVariant> programs = new();
        readonly Dictionary<(ProgramVariant, RenderState, TargetFormats, Topology, int), GpuPipeline> pipelines = new();
        readonly Dictionary<(MaterialData, ShaderPass), StateCache> states = new();
        readonly Dictionary<SamplerKey, IntPtr> samplers = new();
        readonly HashSet<string> failed = new HashSet<string>();
        readonly PostProcess post;
        GpuTexture hdr, depth, depthCopy, opaqueCopy, shadowMap;
        sealed class TargetSet { public GpuTexture Hdr, Depth, DepthCopy, OpaqueCopy, MsaaColor, MsaaDepth; public TextureRef DepthRef, OpaqueRef; public long LastUsed; }
        /// <summary>Samples per pixel for the opaque pass (1 or 4; URP's MSAA). With 4, opaques draw multisampled and resolve;
        /// a depth prepass at one sample gives _CameraDepthTexture and SSAO their depth, and transparents draw over the
        /// resolved colour against it.</summary>
        public int Msaa = 1;

        // KETTLE_RENDER_TIMING=1: CPU time per phase (recording commands), summed over views and logged every 300 frames
        static readonly bool timing = Environment.GetEnvironmentVariable("KETTLE_RENDER_TIMING") == "1";
        static readonly string[] phaseNames = { "shadows", "prepass", "opaques", "ssao+copies", "transparents", "post" };
        readonly long[] phaseTicks = new long[6], phaseBytes = new long[6];
        int timingFrames;
        long phaseStart, phaseAlloc;
        void Phase(int i)
        {
            if (!timing) return;
            long now = System.Diagnostics.Stopwatch.GetTimestamp(), a = GC.GetAllocatedBytesForCurrentThread();
            if (i >= 0) { phaseTicks[i] += now - phaseStart; phaseBytes[i] += a - phaseAlloc; }
            phaseStart = now; phaseAlloc = a;
        }
        void TimingFrameEnd()
        {
            if (!timing || ++timingFrames < 300) return;
            var sb = new System.Text.StringBuilder("render timing (CPU ms per frame):");
            for (int i = 0; i < phaseTicks.Length; i++) { sb.Append($" {phaseNames[i]} {phaseTicks[i] * 1000.0 / System.Diagnostics.Stopwatch.Frequency / timingFrames:0.00} ({phaseBytes[i] / timingFrames} B)"); phaseTicks[i] = 0; phaseBytes[i] = 0; }
            Log.Info(sb.ToString());
            timingFrames = 0;
        }
        GpuTexture msaaColor, msaaDepth;
        readonly Dictionary<(int, int), TargetSet> targetSets = new();
        readonly Vector4[] addPos = new Vector4[8], addCol = new Vector4[8], addAtt = new Vector4[8], addDir = new Vector4[8];
        readonly float[] addDist = new float[8];
        readonly GpuTexture white, black, grey, bump, red;
        readonly TextureRef whiteRef, blackRef, greyRef, bumpRef, redRef;
        TextureRef shadowRef, depthRef, opaqueRef;
        readonly byte[] uniformScratch = new byte[65536];
        long[] sortKeys = new long[4096];
        int[] sortItems = new int[4096];
        int orderCount;
        ViewSetup currentView;
        readonly Matrix4x4[] shadowMatrices = new Matrix4x4[5];
        readonly Vector4[] spheres = new Vector4[4];
        readonly float[] splits = new float[5];
        string globalKeywordKey = "";

        sealed class StateCache
        {
            public int Version = int.MinValue; public RenderState State;
            // the properties the state read ([_SrcBlend] etc.) and their values, so a material whose other properties
            // change every frame doesn't re-resolve (and allocate) its render state
            public readonly List<string> Names = new List<string>(4); public readonly List<float?> Values = new List<float?>(4);
            public Func<string, float?> Lookup;
            public MaterialData Material; public ShaderAsset Shader;
        }

        public const SDL_GPUTextureFormat HdrFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT;
        public const SDL_GPUTextureFormat ShadowFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT;

        public SceneRenderer(GpuDevice dev, ShaderCompiler compiler)
        {
            Dev = dev;
            Compiler = compiler;
            Uploads = new UploadRing(dev);
            post = new PostProcess(dev);
            white = SolidTexture(255, 255, 255, 255); black = SolidTexture(0, 0, 0, 0); grey = SolidTexture(128, 128, 128, 255); bump = SolidTexture(128, 128, 255, 255); red = SolidTexture(255, 0, 0, 0);
            whiteRef = new TextureRef { Texture = white, Sampler = SamplerKey.LinearRepeat };
            blackRef = new TextureRef { Texture = black, Sampler = SamplerKey.LinearRepeat };
            greyRef = new TextureRef { Texture = grey, Sampler = SamplerKey.LinearRepeat };
            bumpRef = new TextureRef { Texture = bump, Sampler = SamplerKey.LinearRepeat };
            redRef = new TextureRef { Texture = red, Sampler = SamplerKey.LinearRepeat };
            EnsureShadowMap(16);
        }

        public TextureRef WhiteTexture => whiteRef;

        GpuTexture SolidTexture(byte r, byte g, byte b, byte a)
        {
            var t = GpuTexture.Create(Dev, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, 4, 4, 1, 1, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            var px = new byte[64];
            for (int i = 0; i < 16; i++) { px[i * 4] = r; px[i * 4 + 1] = g; px[i * 4 + 2] = b; px[i * 4 + 3] = a; }
            t.Upload(px);
            return t;
        }

        void EnsureTargets(int w, int h)
        {
            if (!targetSets.TryGetValue((w, h), out var t))
            {
                // drop sets unused for a while (window resizes)
                if (targetSets.Count >= 4)
                {
                    foreach (var kv in targetSets)
                        if (kv.Value.LastUsed < Dev.FrameIndex - 120) { DisposeSet(kv.Value); targetSets.Remove(kv.Key); break; }
                }
                t = new TargetSet
                {
                    Hdr = GpuTexture.CreateTarget(Dev, w, h, HdrFormat, sampled: true, name: "SceneColor"),
                    Depth = GpuTexture.Create(Dev, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, GpuDevice.DepthFormat, w, h, 1, 1,
                        SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER),
                    DepthCopy = GpuTexture.Create(Dev, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32_FLOAT, w, h, 1, 1,
                        SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET),
                    OpaqueCopy = GpuTexture.CreateTarget(Dev, w, h, HdrFormat, sampled: true, name: "OpaqueCopy"),
                };
                t.DepthRef = new TextureRef { Texture = t.DepthCopy, Sampler = new SamplerKey { Filter = FilterMode.Point, WrapU = WrapMode.Clamp, WrapV = WrapMode.Clamp, WrapW = WrapMode.Clamp } };
                t.OpaqueRef = new TextureRef { Texture = t.OpaqueCopy, Sampler = SamplerKey.LinearClamp };
                targetSets[(w, h)] = t;
            }
            t.LastUsed = Dev.FrameIndex;
            if (Msaa > 1 && t.MsaaColor == null)
            {
                t.MsaaColor = GpuTexture.CreateTarget(Dev, w, h, HdrFormat, sampled: false, name: "SceneColorMsaa", samples: SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_4);
                t.MsaaDepth = GpuTexture.CreateTarget(Dev, w, h, GpuDevice.DepthFormat, sampled: false, name: "SceneDepthMsaa", samples: SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_4);
            }
            msaaColor = t.MsaaColor; msaaDepth = t.MsaaDepth;
            hdr = t.Hdr; depth = t.Depth; depthCopy = t.DepthCopy; opaqueCopy = t.OpaqueCopy; depthRef = t.DepthRef; opaqueRef = t.OpaqueRef;
        }

        static void DisposeSet(TargetSet t) { t.Hdr.Dispose(); t.Depth.Dispose(); t.DepthCopy.Dispose(); t.OpaqueCopy.Dispose(); t.MsaaColor?.Dispose(); t.MsaaDepth?.Dispose(); }

        void EnsureShadowMap(int size)
        {
            if (shadowMap != null && shadowMap.Width == size) return;
            shadowMap?.Dispose();
            shadowMap = GpuTexture.Create(Dev, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, ShadowFormat, size, size, 1, 1,
                SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            shadowRef = new TextureRef { Texture = shadowMap, Sampler = new SamplerKey { Filter = FilterMode.Bilinear, WrapU = WrapMode.Clamp, WrapV = WrapMode.Clamp, WrapW = WrapMode.Clamp, Compare = true } };
            if (size <= 16)
            {
                // clear the dummy map to "lit" (reversed Z: 0 = far, compare GEQUAL → receiver depth >= 0 passes)
                var cmd = SDL_AcquireGPUCommandBuffer(Dev.Handle);
                var dsi = new SDL_GPUDepthStencilTargetInfo { texture = shadowMap.Handle, clear_depth = 0, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
                SDL_EndGPURenderPass(SDL_BeginGPURenderPass(cmd, null, 0, &dsi));
                SDL_SubmitGPUCommandBuffer(cmd);
            }
        }

        public SDL_GPUSampler* Sampler(SamplerKey k)
        {
            if (samplers.TryGetValue(k, out var s)) return (SDL_GPUSampler*)s;
            static SDL_GPUSamplerAddressMode A(WrapMode w) => w switch
            {
                WrapMode.Clamp => SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                WrapMode.Mirror or WrapMode.MirrorOnce => SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_MIRRORED_REPEAT,
                _ => SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_REPEAT,
            };
            bool point = k.Filter == FilterMode.Point;
            var ci = new SDL_GPUSamplerCreateInfo
            {
                min_filter = point ? SDL_GPUFilter.SDL_GPU_FILTER_NEAREST : SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                mag_filter = point ? SDL_GPUFilter.SDL_GPU_FILTER_NEAREST : SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                mipmap_mode = k.Filter == FilterMode.Trilinear ? SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR : SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_NEAREST,
                address_mode_u = A(k.WrapU), address_mode_v = A(k.WrapV), address_mode_w = A(k.WrapW),
                max_lod = 1000,
                enable_anisotropy = k.Aniso > 1, max_anisotropy = Math.Max((byte)1, k.Aniso),
                enable_compare = k.Compare,
                compare_op = SDL_GPUCompareOp.SDL_GPU_COMPAREOP_GREATER_OR_EQUAL,   // reversed Z
            };
            var p = SDL_CreateGPUSampler(Dev.Handle, &ci);
            samplers[k] = (IntPtr)p;
            return p;
        }

        // ---------------- programs & pipelines ----------------

        static string KeywordKey(MaterialData m)
        {
            if (m.keywordKeyVersion == m.KeywordsVersion && m.keywordKey != null) return m.keywordKey;
            var all = new List<string>(m.Keywords);
            all.Sort(StringComparer.Ordinal);
            m.keywordKey = string.Join(" ", all);
            m.keywordKeyVersion = m.KeywordsVersion;
            return m.keywordKey;
        }

        public void GlobalKeywordsChanged()
        {
            var l = new List<string>(GlobalKeywords); l.Sort(StringComparer.Ordinal);
            globalKeywordKey = string.Join(" ", l);
        }

        /// <param name="stereo">The instanced-stereo variant (both eyes in one draw); null when the shader has none (it is then
        /// drawn once per eye).</param>
        public ProgramVariant GetProgram(ShaderAsset shader, int passIndex, ShaderPass pass, MaterialData mat, bool instanced, bool stereo = false)
        {
            string mk = mat != null ? KeywordKey(mat) : "";
            var key = (shader, passIndex, mk, globalKeywordKey, instanced, stereo);
            if (programs.TryGetValue(key, out var pv)) return pv;
            var kws = new HashSet<string>(GlobalKeywords);
            if (mat != null) kws.UnionWith(mat.Keywords);
            if (instanced) kws.Add("INSTANCING_ON");
            pv = null;
            string id = $"{shader.Name}/{pass}";
            try
            {
                var cv = Compiler.Compile(shader, pass, kws, stereo);
                pv = new ProgramVariant
                {
                    Compiled = cv, Shader = shader, Pass = pass, Instanced = instanced && cv.UsesInstanceStream, Stereo = stereo,
                    Vs = new GpuShader(Dev, cv.VertexDxil, false, cv.VsEntry, cv.Vertex.NumSamplers, cv.Vertex.NumUniformBuffers),
                    Ps = new GpuShader(Dev, cv.FragmentDxil, true, cv.PsEntry, cv.Fragment.NumSamplers, cv.Fragment.NumUniformBuffers),
                    VsPlan = UniformPlanner.Build(cv.Vertex, shader),
                    PsPlan = UniformPlanner.Build(cv.Fragment, shader),
                };
            }
            catch (Exception e)
            {
                if (stereo) { if (failed.Add(id + " stereo")) Log.Warn($"shader {id}: no instanced-stereo variant, drawn once per eye: {e.Message}"); }
                else if (failed.Add(id)) Log.Error($"shader {id}: {e.Message}");
            }
            programs[key] = pv;
            return pv;
        }

        /// <param name="instanceStride">Bytes from one instance's matrix to the next: 64, or 128 when the buffer holds every
        /// instance twice (once per eye, for instanced stereo) and this draw wants each instance once.</param>
        GpuPipeline GetPipeline(ProgramVariant pv, in RenderState rs, in TargetFormats tf, Topology topo, int instanceStride)
        {
            if (!pv.Instanced) instanceStride = 0;
            var key = (pv, rs, tf, topo, instanceStride);
            if (pipelines.TryGetValue(key, out var p)) return p;
            try
            {
                var layout = pv.Instanced ? VertexLayout.MeshInstanced(instanceStride, ShaderConventions.InstanceLocation0, 4) : VertexLayout.Mesh;
                p = new GpuPipeline(Dev, pv.Vs, pv.Ps, layout, rs, tf, topo);
            }
            catch (Exception e) { Log.Error($"pipeline {pv.Shader.Name}/{pv.Pass}: {e.Message}"); p = null; }
            pipelines[key] = p;
            return p;
        }

        public static RenderState Convert(ResolvedRenderState r)
        {
            return new RenderState
            {
                Cull = r.Cull == Shaders.CullMode.Off ? CullMode.Off : r.Cull == Shaders.CullMode.Front ? CullMode.Front : CullMode.Back,
                ZWrite = r.ZWrite,
                ZTest = ReverseZ(r.ZTest),
                Blend = r.BlendEnabled,
                SrcColor = Blend(r.SrcRgb), DstColor = Blend(r.DstRgb), SrcAlpha = Blend(r.SrcAlpha), DstAlpha = Blend(r.DstAlpha),
                ColorOp = Op(r.OpRgb), AlphaOp = Op(r.OpAlpha),
                ColorMask = (byte)r.ColorMask,
                AlphaToMask = r.AlphaToMask,
                // Unity's Offset: negative = towards the camera; reversed Z flips the sign.
                DepthBiasFactor = -r.OffsetFactor, DepthBiasUnits = -r.OffsetUnits,
            };
        }
        static CompareFunc ReverseZ(CompareFunction f) => f switch
        {
            CompareFunction.Less => CompareFunc.Greater,
            CompareFunction.LessEqual => CompareFunc.GreaterEqual,
            CompareFunction.Greater => CompareFunc.Less,
            CompareFunction.GreaterEqual => CompareFunc.LessEqual,
            CompareFunction.Equal => CompareFunc.Equal,
            CompareFunction.NotEqual => CompareFunc.NotEqual,
            CompareFunction.Never => CompareFunc.Never,
            CompareFunction.Disabled => CompareFunc.Disabled,
            _ => CompareFunc.Always,
        };
        static BlendFactor Blend(BlendMode m) => m switch
        {
            BlendMode.Zero => BlendFactor.Zero, BlendMode.One => BlendFactor.One, BlendMode.DstColor => BlendFactor.DstColor, BlendMode.SrcColor => BlendFactor.SrcColor,
            BlendMode.OneMinusDstColor => BlendFactor.OneMinusDstColor, BlendMode.SrcAlpha => BlendFactor.SrcAlpha, BlendMode.OneMinusSrcColor => BlendFactor.OneMinusSrcColor,
            BlendMode.DstAlpha => BlendFactor.DstAlpha, BlendMode.OneMinusDstAlpha => BlendFactor.OneMinusDstAlpha, BlendMode.OneMinusSrcAlpha => BlendFactor.OneMinusSrcAlpha,
            _ => BlendFactor.One,
        };
        static BlendOp Op(Shaders.BlendOp o) => o switch
        {
            Shaders.BlendOp.Subtract => BlendOp.Subtract, Shaders.BlendOp.ReverseSubtract => BlendOp.ReverseSubtract, Shaders.BlendOp.Min => BlendOp.Min, Shaders.BlendOp.Max => BlendOp.Max, _ => BlendOp.Add,
        };

        Func<string, float?> MakeLookup(StateCache cc) => name =>
        {
            float? v = LookupStateProperty(cc.Material, name);
            cc.Names.Add(name); cc.Values.Add(v);
            return v;
        };

        RenderState StateFor(MaterialData m, SubShader sub, ShaderPass p)
        {
            if (!states.TryGetValue((m, p), out var c))
            {
                c = new StateCache { Material = m };
                c.Lookup = MakeLookup(c);   // in a helper: a lambda here makes Release builds allocate its closure on every call
                states[(m, p)] = c;
            }
            if (c.Version != m.Version)
            {
                bool same = c.Version != int.MinValue && c.Shader == m.Shader;
                for (int i = 0; same && i < c.Names.Count; i++) if (LookupStateProperty(m, c.Names[i]) != c.Values[i]) same = false;
                if (!same)
                {
                    c.Names.Clear(); c.Values.Clear(); c.Shader = m.Shader;
                    var resolved = sub.State.Over(p.State).Resolve(c.Lookup);
                    c.State = Convert(resolved);
                }
                c.Version = m.Version;
            }
            return c.State;
        }

        float? LookupStateProperty(MaterialData m, string name)
        {
            int id = PropertyIds.Get(name);
            if (m.Props.Vectors.TryGetValue(id, out var v)) return v.X;
            if (Globals.Vectors.TryGetValue(id, out v)) return v.X;
            var sp = m.Shader.FindProperty(name);
            return sp != null ? sp.DefaultVector[0] : (float?)null;
        }

        // ---------------- pass selection ----------------

        public enum PassKind { Forward, ShadowCaster, DepthOnly }
        static bool Matches(ShaderPass p, PassKind kind)
        {
            string lm = p.LightMode;
            switch (kind)
            {
                case PassKind.ShadowCaster: return lm == "ShadowCaster";
                case PassKind.DepthOnly: return lm == "DepthOnly";
                default: return lm == null || lm == "UniversalForward" || lm == "SRPDefaultUnlit" || lm == "UniversalForwardOnly" || lm == "Always" || lm == "ForwardBase";
            }
        }

        // ---------------- frame ----------------

        /// <summary>Renders the views in order into the device backbuffer.</summary>
        /// <param name="clearUnusedBackbuffer">Clear the backbuffer when no view drew to it (pass false when the caller renders
        /// cameras one call at a time and handles that itself).</param>
        public void Render(IReadOnlyList<ViewSetup> views, bool clearUnusedBackbuffer = true)
        {
            var cmd = Dev.Cmd;
            Uploads.Flush(cmd);
            DrawCallsLastFrame = 0; ShadowDrawsLastFrame = 0; StereoDrawsLastFrame = 0; PerEyeItemsLastFrame = 0;
            shadowsDrawn = false;
            bool any = false;
            for (int i = 0; i < views.Count; i++)
            {
                var v = views[i];
                if (v.Overlay) continue;
                var target = v.Target ?? Dev.Backbuffer;
                EnsureTargets(target.Width, target.Height);
                ViewCallback?.Invoke(v, true);
                RenderView(cmd, v);
                ViewCallback?.Invoke(v, false);
                ColorStage?.Invoke(v, hdr, false);
                Phase(-1);
                post.Run(cmd, hdr, target, v.PostProcessing ? v.Post : PostSettings.Default, depthCopy, FrameProps.Vectors[ZBufferParamsId], v.AlphaFromDepth);
                Phase(5);
                ColorStage?.Invoke(v, target, true);
                if (v.Target == null) any = true;
            }
            TimingFrameEnd();
            if (!any && clearUnusedBackbuffer)
            {
                var ct = new SDL_GPUColorTargetInfo { texture = Dev.Backbuffer.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
                SDL_EndGPURenderPass(SDL_BeginGPURenderPass(cmd, &ct, 1, null));
            }
            Draws.Clear();
        }

        // ---------------- instanced stereo ----------------

        bool stereoPass;                 // the scene passes of a RenderStereo: draws are instanced for both eyes
        // debugging: under RenderStereo, draw every item once per eye (the fallback path) instead
        // (1 = all, "opaque" / "transparent" = only those queues)
        static readonly string forcePerEyeMode = Environment.GetEnvironmentVariable("KETTLE_STEREO_FORCE_PER_EYE");
        static bool ForcePerEye(in DrawItem d) => forcePerEyeMode != null && (forcePerEyeMode == "1"
            || (forcePerEyeMode == "opaque") == (d.Material.RenderQueue <= 2500));
        int stereoEyeWidth, stereoHeight;
        bool stereoTransparents;         // the transparents of a RenderStereo (the per-eye camera texture copies exist)
        ViewSetup stereoRight;           // non-null while RenderView draws both eyes (the left is the view itself)
        Frustum stereoRightFrustum;
        readonly Matrix4x4[] stV = new Matrix4x4[2], stInvV = new Matrix4x4[2], stP = new Matrix4x4[2], stInvP = new Matrix4x4[2],
            stVP = new Matrix4x4[2], stInvVP = new Matrix4x4[2], stGl = new Matrix4x4[2], stInvGl = new Matrix4x4[2];
        readonly Vector4[] stCam = new Vector4[2];
        static readonly int StVId = PropertyIds.Get("kettle_StereoMatrixV"), StInvVId = PropertyIds.Get("kettle_StereoMatrixInvV"),
            StPId = PropertyIds.Get("kettle_StereoMatrixP"), StInvPId = PropertyIds.Get("kettle_StereoMatrixInvP"),
            StVPId = PropertyIds.Get("kettle_StereoMatrixVP"), StInvVPId = PropertyIds.Get("kettle_StereoMatrixInvVP"),
            StCamId = PropertyIds.Get("kettle_StereoWorldSpaceCameraPos"), ViewportXId = PropertyIds.Get("kettle_ViewportX"),
            CameraDepthId = PropertyIds.Get("_CameraDepthTexture"), CameraOpaqueId = PropertyIds.Get("_CameraOpaqueTexture");

        /// <summary>
        /// Renders two eyes (same size, each with its own <see cref="ViewSetup.Target"/>) with instanced stereo: the shadow map
        /// once, then every scene pass once for both eyes into a double-wide target (left half | right half), each object
        /// one draw with twice the instances (eye = SV_InstanceID &amp; 1; the stereo shader variants read that eye's
        /// matrices and move it into its half, clipped at the middle). SSAO and the depth/opaque copies run on the
        /// double-wide images. Then each eye's half is copied out to a per-eye image and the renderer features and the
        /// post chain run per eye into its target, as <see cref="Render"/> does.
        /// SDL GPU binds one layer of an array texture per render pass (one view per layer), so a two-layer target written
        /// through SV_RenderTargetArrayIndex can't be set up through it; side by side gives the same pixels (each eye's
        /// pixel grid is the per-eye one, shifted).
        /// </summary>
        public void RenderStereo(ViewSetup left, ViewSetup right)
        {
            var cmd = Dev.Cmd;
            Uploads.Flush(cmd);
            DrawCallsLastFrame = 0; ShadowDrawsLastFrame = 0; StereoDrawsLastFrame = 0; PerEyeItemsLastFrame = 0;
            shadowsDrawn = false;
            int w = left.Target.Width, h = left.Target.Height;
            stereoEyeWidth = w; stereoHeight = h;
            EnsureTargets(2 * w, h);
            var wideHdr = hdr; var wideDepthCopy = depthCopy; var wideOpaque = opaqueCopy;
            EnsureEyeCopies(w, h);
            ViewCallback?.Invoke(left, true);
            ViewCallback?.Invoke(right, true);
            stereoRight = right;
            try { RenderView(cmd, left); }
            finally { stereoRight = null; stereoPass = false; }

            // each eye's half → the per-eye images, then features and post per eye
            EnsureTargets(w, h);
            for (int e = 0; e < 2; e++)
            {
                var v = e == 0 ? left : right;
                var copy = SDL_BeginGPUCopyPass(cmd);
                CopyHalf(copy, wideHdr, hdr, e, w, h);
                CopyHalf(copy, wideDepthCopy, depthCopy, e, w, h);
                CopyHalf(copy, wideOpaque, opaqueCopy, e, w, h);
                SDL_EndGPUCopyPass(copy);
                currentView = v;
                var gp = GpuProjection(v.Projection);
                SetFrameConstants(v, gp, v.View * gp);
                FrameProps.SetTexture(CameraDepthId, depthRef);
                FrameProps.SetTexture(CameraOpaqueId, opaqueRef);
                ViewCallback?.Invoke(v, false);
                ColorStage?.Invoke(v, hdr, false);
                Phase(-1);
                post.Run(cmd, hdr, v.Target, v.PostProcessing ? v.Post : PostSettings.Default, depthCopy, FrameProps.Vectors[ZBufferParamsId], v.AlphaFromDepth);
                Phase(5);
                ColorStage?.Invoke(v, v.Target, true);
            }
            TimingFrameEnd();
            Draws.Clear();
        }

        // Per-eye copies of the camera depth and opaque textures, made before the transparents of a RenderStereo: a
        // transparent drawn once per eye (no stereo variant) reads its eye's own, as in a per-eye render.
        readonly GpuTexture[] eyeDepthCopy = new GpuTexture[2], eyeOpaqueCopy = new GpuTexture[2];
        readonly TextureRef[] eyeDepthRef = new TextureRef[2], eyeOpaqueRef = new TextureRef[2];

        void EnsureEyeCopies(int w, int h)
        {
            if (eyeDepthCopy[0] != null && eyeDepthCopy[0].Width == w && eyeDepthCopy[0].Height == h) return;
            for (int e = 0; e < 2; e++)
            {
                eyeDepthCopy[e]?.Dispose(); eyeOpaqueCopy[e]?.Dispose();
                eyeDepthCopy[e] = GpuTexture.Create(Dev, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32_FLOAT, w, h, 1, 1,
                    SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER | SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET);
                eyeOpaqueCopy[e] = GpuTexture.CreateTarget(Dev, w, h, HdrFormat, sampled: true, name: "OpaqueCopyEye");
                eyeDepthRef[e] = new TextureRef { Texture = eyeDepthCopy[e], Sampler = new SamplerKey { Filter = FilterMode.Point, WrapU = WrapMode.Clamp, WrapV = WrapMode.Clamp, WrapW = WrapMode.Clamp } };
                eyeOpaqueRef[e] = new TextureRef { Texture = eyeOpaqueCopy[e], Sampler = SamplerKey.LinearClamp };
            }
        }

        static void CopyHalf(SDL_GPUCopyPass* copy, GpuTexture wide, GpuTexture eye, int e, int w, int h)
        {
            var src = new SDL_GPUTextureLocation { texture = wide.Handle, x = (uint)(e * w) };
            var dst = new SDL_GPUTextureLocation { texture = eye.Handle };
            SDL_CopyGPUTextureToTexture(copy, &src, &dst, (uint)w, (uint)h, 1, false);
        }

        /// <summary>Both eyes' camera values for the stereo variants (arrays indexed by the eye), kept for
        /// <see cref="SetEyeCamera"/>. The plain values stay the left eye's.</summary>
        void SetStereoConstants(ViewSetup left, ViewSetup right)
        {
            for (int e = 0; e < 2; e++)
            {
                var v = e == 0 ? left : right;
                var gp = GpuProjection(v.Projection);
                stV[e] = v.View; Matrix4x4.Invert(v.View, out stInvV[e]);
                stP[e] = gp; Matrix4x4.Invert(gp, out stInvP[e]);
                stVP[e] = v.View * gp; Matrix4x4.Invert(stVP[e], out stInvVP[e]);
                stGl[e] = v.Projection; stInvGl[e] = Inv(v.Projection);
                stCam[e] = new Vector4(v.Position, 1);
            }
            var F = FrameProps;
            F.MatrixArrays[StVId] = stV; F.MatrixArrays[StInvVId] = stInvV; F.MatrixArrays[StPId] = stP; F.MatrixArrays[StInvPId] = stInvP;
            F.MatrixArrays[StVPId] = stVP; F.MatrixArrays[StInvVPId] = stInvVP; F.VectorArrays[StCamId] = stCam;
            F.Version++;
        }

        void SetScreenSize(int w, int h)
        {
            FrameProps.SetVector("_ScreenParams", new Vector4(w, h, 1 + 1f / w, 1 + 1f / h));
            FrameProps.SetVector("_ScaledScreenParams", new Vector4(w, h, 1 + 1f / w, 1 + 1f / h));
        }

        /// <summary>The plain (single-view) camera values of one eye, for a draw that goes once per eye.</summary>
        void SetEyeCamera(int e)
        {
            var F = FrameProps;
            F.SetMatrix("unity_MatrixV", stV[e]); F.SetMatrix("unity_MatrixInvV", stInvV[e]);
            F.SetMatrix("unity_MatrixP", stP[e]); F.SetMatrix("unity_MatrixInvP", stInvP[e]);
            F.SetMatrix("unity_MatrixVP", stVP[e]); F.SetMatrix("unity_MatrixInvVP", stInvVP[e]);
            F.SetMatrix("glstate_matrix_projection", stP[e]);
            F.SetMatrix("unity_CameraProjection", stGl[e]); F.SetMatrix("unity_CameraInvProjection", stInvGl[e]);
            F.SetMatrix("unity_WorldToCamera", stV[e]); F.SetMatrix("unity_CameraToWorld", stInvV[e]);
            F.SetVector("_WorldSpaceCameraPos", stCam[e]);
        }

        readonly ViewSetup overlayView = new ViewSetup { Clear = ClearMode.Nothing, PostProcessing = false };

        /// <summary>Screen-space overlay (UI canvases): draws `items` in order onto the target (default: the backbuffer)
        /// after post-processing, with no depth buffer. `projection` is a GL projection (e.g. ortho(0, w, 0, h)); the view
        /// is identity. Scissor rectangles clip per item.</summary>
        public void RenderOverlay(List<DrawItem> items, Matrix4x4 projection, GpuTexture target = null)
        {
            if (items.Count == 0) return;
            var cmd = Dev.Cmd;
            Uploads.Flush(cmd);
            target ??= Dev.Backbuffer;
            var v = overlayView;
            v.View = Matrix4x4.Identity; v.Projection = projection; v.Width = target.Width; v.Height = target.Height;
            v.Position = Vector3.Zero; v.Forward = new Vector3(0, 0, 1); v.Near = -1000; v.Far = 1000; v.Orthographic = true;
            var gpuProj = GpuProjection(projection);
            currentView = v;
            SetFrameConstants(v, gpuProj, gpuProj);
            bool stencil = false;
            for (int i = 0; i < items.Count && !stencil; i++) stencil = items[i].Stencil;
            var tf = new TargetFormats { Color0 = target.Format, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            var ct = new SDL_GPUColorTargetInfo { texture = target.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            SDL_GPURenderPass* pass;
            if (stencil)
            {
                var st = OverlayStencil(target.Width, target.Height);
                tf.Depth = st.Format;
                var dsi = new SDL_GPUDepthStencilTargetInfo
                {
                    texture = st.Handle, clear_depth = 0, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE,
                    stencil_load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, stencil_store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE, clear_stencil = 0,
                };
                pass = SDL_BeginGPURenderPass(cmd, &ct, 1, &dsi);
            }
            else pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            overlayNoDepth = true;
            SetViewport(pass, target.Width, target.Height);
            var full = new SDL_Rect { x = 0, y = 0, w = target.Width, h = target.Height };
            bool scissored = false;
            drawSerial++;
            for (int i = 0; i < items.Count; i++)
            {
                var d = items[i];
                if (d.Mesh == null || d.Material?.Shader == null) continue;
                if (d.Scissor.Z > 0)
                {
                    var r = new SDL_Rect { x = (int)d.Scissor.X, y = (int)d.Scissor.Y, w = Math.Max(0, (int)d.Scissor.Z), h = Math.Max(0, (int)d.Scissor.W) };
                    SDL_SetGPUScissor(pass, &r); scissored = true;
                }
                else if (scissored) { SDL_SetGPUScissor(pass, &full); scissored = false; }
                DrawItemPasses(cmd, pass, d, PassKind.Forward, tf);
            }
            overlayNoDepth = false;
            SDL_EndGPURenderPass(pass);
        }

        bool overlayNoDepth;
        GpuTexture overlayStencil;
        GpuTexture OverlayStencil(int w, int h)
        {
            if (overlayStencil != null && overlayStencil.Width == w && overlayStencil.Height == h) return overlayStencil;
            overlayStencil?.Dispose();
            var fmt = SDL_GPUTextureSupportsFormat(Dev.Handle, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D24_UNORM_S8_UINT, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET)
                ? SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D24_UNORM_S8_UINT : SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT_S8_UINT;
            overlayStencil = GpuTexture.Create(Dev, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, fmt, w, h, 1, 1, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET);
            return overlayStencil;
        }

        readonly ViewSetup blitView = new ViewSetup { Clear = ClearMode.Nothing, PostProcessing = false };

        /// <summary>Draws one item into `target` (a render texture) with the given pass index (-1 = every pass), no depth,
        /// view identity and `projection` (GL). Used for Graphics.Blit: a full-target quad with the material's pass.</summary>
        /// <summary>Draws one item into `target` (LOAD, no depth). With `camera`, the frame constants are that camera's
        /// (a full-screen pass that reconstructs world positions or projects the sun); otherwise identity view and `projection`.</summary>
        public void RenderToTarget(in DrawItem d, int passIndex, Matrix4x4 projection, GpuTexture target, ViewSetup camera = null)
        {
            if (target == null || d.Mesh == null || d.Material?.Shader == null) return;
            var shader = d.Material.Shader;
            if (shader.SubShaders.Count == 0) return;
            var cmd = Dev.Cmd;
            Uploads.Flush(cmd);
            if (camera != null)
            {
                currentView = camera;
                var camProj = GpuProjection(camera.Projection);
                SetFrameConstants(camera, camProj, camera.View * camProj);
            }
            else
            {
                var v = blitView;
                v.View = Matrix4x4.Identity; v.Projection = projection; v.Width = target.Width; v.Height = target.Height;
                v.Position = Vector3.Zero; v.Forward = new Vector3(0, 0, 1); v.Near = -1; v.Far = 1; v.Orthographic = true;
                var gpuProj = GpuProjection(projection);
                currentView = v;
                SetFrameConstants(v, gpuProj, gpuProj);
            }
            var tf = new TargetFormats { Color0 = target.Format, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            var ct = new SDL_GPUColorTargetInfo { texture = target.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            drawSerial++;   // a new pass binds nothing: don't skip the pipeline/buffer binds of the last RenderToTarget
            SetViewport(pass, target.Width, target.Height);
            drawSerial++;   // a new render pass: nothing is bound in it yet (the same blit may have drawn in the last one)
            var sub = shader.SubShaders[0];
            for (int pi = 0; pi < sub.Passes.Count; pi++)
            {
                if (passIndex >= 0 && pi != passIndex) continue;
                var p = sub.Passes[pi];
                if (!p.HasProgram) continue;
                DrawWithPass(cmd, pass, d, sub, pi, p, tf, false);
            }
            SDL_EndGPURenderPass(pass);
        }

        static readonly bool noSsao = Environment.GetEnvironmentVariable("KETTLE_NO_SSAO") == "1";   // debugging
        bool shadowsDrawn;   // this Render call has drawn the shadow map (for ViewSetup.ReuseShadows)

        void RenderView(SDL_GPUCommandBuffer* cmd, ViewSetup v)
        {
            currentView = v;
            var gpuProj = GpuProjection(v.Projection);
            var viewProj = v.View * gpuProj;   // Numerics order: view then projection
            SetFrameConstants(v, gpuProj, viewProj);
            if (stereoRight != null)
            {
                SetStereoConstants(v, stereoRight);
                stereoRightFrustum = Frustum.FromViewProjection(stVP[1]);
            }

            Phase(-1);
            // 1. shadows
            bool shadows = Lighting.HasMainLight && Lighting.MainLightShadows && Lighting.ShadowStrength > 0;
            if (shadows) { if (!(v.ReuseShadows && shadowsDrawn)) RenderShadows(cmd, v); shadowsDrawn = true; }
            else FrameProps.SetVector("_MainLightShadowParams", Vector4.Zero);
            FrameProps.SetTexture("_MainLightShadowmapTexture", shadowRef);
            stereoPass = stereoRight != null;   // the scene passes below draw both eyes at once

            Phase(0);
            // 2. opaques + skybox
            var frustum = Frustum.FromViewProjection(viewProj);
            bool msaa = Msaa > 1 && msaaColor != null;
            var tf = new TargetFormats { Color0 = HdrFormat, ColorCount = 1, Depth = GpuDevice.DepthFormat, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            var clear = v.ClearColor;
            var ct = new SDL_GPUColorTargetInfo
            {
                texture = hdr.Handle, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
                load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR,
                clear_color = new SDL_FColor { r = clear.X, g = clear.Y, b = clear.Z, a = 1 },
            };
            var dt = new SDL_GPUDepthStencilTargetInfo { texture = depth.Handle, clear_depth = 0, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, stencil_load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, stencil_store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE };
            BuildOrder(v, frustum, opaque: true);
            SDL_GPURenderPass* pass;
            if (msaa)
            {
                // depth prepass at one sample (the depth texture, SSAO and the transparents' depth test use it)
                var ptf = new TargetFormats { ColorCount = 0, Depth = GpuDevice.DepthFormat, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
                pass = SDL_BeginGPURenderPass(cmd, null, 0, &dt);
                SetViewport(pass, hdr.Width, hdr.Height);
                DrawList(cmd, pass, PassKind.DepthOnly, ptf);
                SDL_EndGPURenderPass(pass);
                Phase(1);
                // opaques multisampled, resolved into the scene colour
                var mtf = tf; mtf.Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_4;
                var mct = ct;
                mct.texture = msaaColor.Handle; mct.resolve_texture = hdr.Handle; mct.store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_RESOLVE;
                var mdt = dt; mdt.texture = msaaDepth.Handle; mdt.store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE;
                pass = SDL_BeginGPURenderPass(cmd, &mct, 1, &mdt);
                SetViewport(pass, hdr.Width, hdr.Height);
                DrawList(cmd, pass, PassKind.Forward, mtf);
                if (v.Clear == ClearMode.Skybox && v.Skybox?.Shader != null) DrawSkybox(cmd, pass, v, mtf);
                SDL_EndGPURenderPass(pass);
            }
            else
            {
                pass = SDL_BeginGPURenderPass(cmd, &ct, 1, &dt);
                SetViewport(pass, hdr.Width, hdr.Height);
                DrawList(cmd, pass, PassKind.Forward, tf);
                if (v.Clear == ClearMode.Skybox && v.Skybox?.Shader != null) DrawSkybox(cmd, pass, v, tf);
                SDL_EndGPURenderPass(pass);
            }

            Phase(2);
            // 3. SSAO over the opaques (URP's after-opaque mode), then copies for _CameraDepthTexture / _CameraOpaqueTexture
            if (SsaoSettings.Enabled && SsaoSettings.Intensity > 0 && !v.Orthographic && !noSsao)
            {
                ssao ??= new Ssao(Dev, HdrFormat);
                ssao.Run(cmd, depth, hdr, v.Projection, FrameProps.Vectors[ZBufferParamsId], SsaoSettings, stereo: stereoRight != null);
            }
            CopyTextures(cmd);
            FrameProps.SetTexture("_CameraDepthTexture", depthRef);
            FrameProps.SetTexture("_CameraOpaqueTexture", opaqueRef);
            if (stereoRight != null)
            {
                // each eye's own camera textures, for transparents drawn once per eye (see DrawPerEye)
                var copy = SDL_BeginGPUCopyPass(cmd);
                for (int e = 0; e < 2; e++)
                {
                    CopyHalf(copy, depthCopy, eyeDepthCopy[e], e, stereoEyeWidth, stereoHeight);
                    CopyHalf(copy, opaqueCopy, eyeOpaqueCopy[e], e, stereoEyeWidth, stereoHeight);
                }
                SDL_EndGPUCopyPass(copy);
            }

            Phase(3);
            // 4. transparents
            BuildOrder(v, frustum, opaque: false);
            if (orderCount > 0)
            {
                ct.load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD;
                dt.load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD;
                pass = SDL_BeginGPURenderPass(cmd, &ct, 1, &dt);
                SetViewport(pass, hdr.Width, hdr.Height);
                stereoTransparents = stereoPass;
                DrawList(cmd, pass, PassKind.Forward, tf);
                stereoTransparents = false;
                SDL_EndGPURenderPass(pass);
            }
            stereoPass = false;
            Phase(4);
        }

        static void SetViewport(SDL_GPURenderPass* pass, int w, int h)
        {
            var vp = new SDL_GPUViewport { x = 0, y = 0, w = w, h = h, min_depth = 0, max_depth = 1 };
            SDL_SetGPUViewport(pass, &vp);
        }

        /// <summary>Unity GL projection → D3D clip with reversed Z (near 1, far 0).</summary>
        public static Matrix4x4 GpuProjection(Matrix4x4 gl)
        {
            // Unity row2' = 0.5*row3 - 0.5*row2; in our layout Unity row r is Numerics column r.
            var m = gl;
            m.M13 = 0.5f * gl.M14 - 0.5f * gl.M13;
            m.M23 = 0.5f * gl.M24 - 0.5f * gl.M23;
            m.M33 = 0.5f * gl.M34 - 0.5f * gl.M33;
            m.M43 = 0.5f * gl.M44 - 0.5f * gl.M43;
            return m;
        }

        void SetFrameConstants(ViewSetup v, Matrix4x4 gpuProj, Matrix4x4 viewProj)
        {
            var F = FrameProps;
            Matrix4x4.Invert(v.View, out var invView);
            Matrix4x4.Invert(gpuProj, out var invProj);
            Matrix4x4.Invert(viewProj, out var invVP);
            F.SetMatrix("unity_MatrixV", v.View); F.SetMatrix("unity_MatrixInvV", invView);
            F.SetMatrix("unity_MatrixP", gpuProj); F.SetMatrix("unity_MatrixInvP", invProj);
            F.SetMatrix("unity_MatrixVP", viewProj); F.SetMatrix("unity_MatrixInvVP", invVP);
            F.SetMatrix("glstate_matrix_projection", gpuProj);
            F.SetMatrix("unity_CameraProjection", v.Projection); F.SetMatrix("unity_CameraInvProjection", Inv(v.Projection));
            F.SetMatrix("unity_WorldToCamera", v.View); F.SetMatrix("unity_CameraToWorld", invView);
            F.SetVector("_WorldSpaceCameraPos", new Vector4(v.Position, 1));
            float n = v.Near, f = v.Far;
            F.SetVector("_ProjectionParams", new Vector4(-1, n, f, 1 / f));
            int w = v.Width > 0 ? v.Width : hdr.Width, h = v.Height > 0 ? v.Height : hdr.Height;
            SetScreenSize(w, h);
            float zx = -1 + f / n;   // reversed Z
            F.SetVector("_ZBufferParams", new Vector4(zx, 1, zx / f, 1 / f));
            F.SetVector("unity_OrthoParams", new Vector4(0, 0, 0, v.Orthographic ? 1 : 0));
            float t = Time;
            F.SetVector("_Time", new Vector4(t / 20, t, t * 2, t * 3));
            F.SetVector("_SinTime", new Vector4(MathF.Sin(t / 8), MathF.Sin(t / 4), MathF.Sin(t / 2), MathF.Sin(t)));
            F.SetVector("_CosTime", new Vector4(MathF.Cos(t / 8), MathF.Cos(t / 4), MathF.Cos(t / 2), MathF.Cos(t)));
            float dts = Math.Max(1e-5f, DeltaTime);
            F.SetVector("unity_DeltaTime", new Vector4(dts, 1 / dts, dts, 1 / dts));
            var L = Lighting;
            F.SetVector("_MainLightPosition", L.HasMainLight ? new Vector4(-Vector3.Normalize(L.MainLightDirection), 0) : new Vector4(0, 1, 0, 0));
            F.SetVector("_MainLightColor", L.HasMainLight ? L.MainLightColor : Vector4.Zero);
            // fog: unity_FogParams = (density/sqrt(ln2), density/ln2, -1/(end-start), end/(end-start))
            var fogP = Vector4.Zero;
            if (L.FogOn)
            {
                float range = Math.Max(1e-4f, L.FogEnd - L.FogStart);
                fogP = new Vector4(L.FogDensity / MathF.Sqrt(MathF.Log(2)), L.FogDensity / MathF.Log(2), -1 / range, L.FogEnd / range);
            }
            F.SetVector("unity_FogParams", fogP);
            F.SetVector("unity_FogColor", L.FogColor);
            // Ambient probe from the trilight gradient, as an environment that blends linearly in the normal's height
            // (equator → sky above, equator → ground below): projected onto zonal harmonics up to L2 (c0, c1·y,
            // c2·P2(y)), convolved with the cosine lobe (1, 2/3, 1/4) into irradiance, and packed Unity's way: the y²
            // term is rewritten as (1 − z² − (x² − y²)) / 2 for the SHB z² slot and SHC.
            var sky = L.AmbientSky * L.AmbientIntensity; var eq = L.AmbientEquator * L.AmbientIntensity; var gr = L.AmbientGround * L.AmbientIntensity;
            var c0 = (sky + eq * 2 + gr) * 0.25f;
            var c1 = (sky - gr) * 0.5f;
            var c2 = (sky + gr - eq * 2) * (5f / 16f);
            var lin = c1 * (2f / 3f);
            var k = c2 * (3f / 8f);                       // y² coefficient of the convolved L2 term
            var amb = c0 - c2 * (1f / 8f) + k * 0.5f;     // its constant part, plus y²'s
            F.SetVector("unity_SHAr", new Vector4(0, lin.X, 0, amb.X));
            F.SetVector("unity_SHAg", new Vector4(0, lin.Y, 0, amb.Y));
            F.SetVector("unity_SHAb", new Vector4(0, lin.Z, 0, amb.Z));
            F.SetVector("unity_SHBr", new Vector4(0, 0, -k.X * 0.5f, 0)); F.SetVector("unity_SHBg", new Vector4(0, 0, -k.Y * 0.5f, 0)); F.SetVector("unity_SHBb", new Vector4(0, 0, -k.Z * 0.5f, 0));
            F.SetVector("unity_SHC", new Vector4(-k.X * 0.5f, -k.Y * 0.5f, -k.Z * 0.5f, 0));
            amb = c0;                                     // the probe's average, for _GlossyEnvironmentColor
            F.SetVector("_GlossyEnvironmentColor", amb);
            F.SetVector("unity_AmbientSky", L.AmbientSky); F.SetVector("unity_AmbientEquator", L.AmbientEquator); F.SetVector("unity_AmbientGround", L.AmbientGround);
            SetAdditionalLights(v.Position);
        }

        /// <summary>The 8 punctual lights nearest the camera (relative to their range), URP's per-object list made per-camera.</summary>
        void SetAdditionalLights(Vector3 cam)
        {
            var list = Lighting.AdditionalLights;
            int n = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var l = list[i];
                float score = Vector3.Distance(l.Position, cam) - l.Range;
                int slot;
                if (n < 8) slot = n++;
                else
                {
                    slot = -1; float worst = score;
                    for (int k = 0; k < 8; k++) if (addDist[k] > worst) { worst = addDist[k]; slot = k; }
                    if (slot < 0) continue;
                }
                addDist[slot] = score;
                addPos[slot] = new Vector4(l.Position, 1);
                addCol[slot] = l.Color;
                float r2 = Math.Max(1e-4f, l.Range * l.Range);
                float z = 0, w = 1;
                if (l.Spot)
                {
                    float cosOuter = MathF.Cos(l.SpotAngle * 0.5f * MathF.PI / 180);
                    float cosInner = MathF.Cos(Math.Max(0, Math.Min(l.InnerSpotAngle, l.SpotAngle - 0.1f)) * 0.5f * MathF.PI / 180);
                    z = 1 / Math.Max(1e-4f, cosInner - cosOuter); w = -cosOuter * z;
                }
                addAtt[slot] = new Vector4(1 / r2, 0, z, w);
                addDir[slot] = new Vector4(-l.Forward, 0);
            }
            var F = FrameProps;
            F.SetVector("_AdditionalLightsCount", new Vector4(n, 0, 0, 0));
            F.VectorArrays[PropertyIds.Get("_AdditionalLightsPosition")] = addPos;
            F.VectorArrays[PropertyIds.Get("_AdditionalLightsColor")] = addCol;
            F.VectorArrays[PropertyIds.Get("_AdditionalLightsAttenuation")] = addAtt;
            F.VectorArrays[PropertyIds.Get("_AdditionalLightsSpotDir")] = addDir;
        }
        static Matrix4x4 Inv(Matrix4x4 m) { Matrix4x4.Invert(m, out var r); return r; }

        // ---------------- draw lists ----------------

        /// <summary>Objects whose bounding sphere covers fewer pixels than this across are not drawn (0 = off). The XR
        /// quality preset turns it on: at headset resolution most of the world's draws are small props far away.</summary>
        public float MinPixels;
        float pixelsPerRadian;

        void BuildOrder(ViewSetup v, in Frustum fr, bool opaque)
        {
            orderCount = 0;
            pixelsPerRadian = v.Height / Math.Max(1e-3f, v.FieldOfView * MathF.PI / 180f);
            var cam = v.Position;
            var right = stereoRight;   // stereo: drawn when either eye sees it, sorted from between the eyes
            if (right != null) cam = (cam + right.Position) * 0.5f;
            int n = Draws.Count;
            if (sortKeys.Length < n) { sortKeys = new long[n * 2]; sortItems = new int[n * 2]; }
            for (int i = 0; i < n; i++)
            {
                var d = Draws[i];
                if (d.ShadowsOnly || d.Material?.Shader == null || d.Mesh == null) continue;
                if ((v.CullingMask & (1 << d.Layer)) == 0) continue;
                int q = d.Material.RenderQueue;
                if ((q <= 2500) != opaque) continue;
                if (d.InstanceCount == 0 && !fr.Intersects(d.BoundsMin, d.BoundsMax) && (right == null || !stereoRightFrustum.Intersects(d.BoundsMin, d.BoundsMax))) continue;
                var c = (d.BoundsMin + d.BoundsMax) * 0.5f;
                float distance = Vector3.Distance(c, cam);
                // small-object culling: skip what covers fewer than MinPixels on screen (0 = off)
                if (MinPixels > 0 && d.InstanceCount == 0 && !v.Orthographic)
                {
                    float radius = (d.BoundsMax - d.BoundsMin).Length() * 0.5f;
                    if (radius * pixelsPerRadian < MinPixels * Math.Max(distance - radius, 0.01f)) continue;
                }
                long key;
                if (opaque)
                {
                    // queue, then a coarse distance band (log2 metres: front to back still roughly holds), then material
                    // (consecutive draws share state), then distance
                    long band = Math.Clamp((int)MathF.Log2(distance + 1f), 0, 15);
                    long fine = (long)Math.Min(distance * 64f, (1 << 28) - 1);
                    key = ((long)q << 44) | (band << 40) | ((long)d.Material.SortId << 28) | fine;
                }
                else
                {
                    // queue, then sorting order, then back to front
                    uint dist = uint.MaxValue - (uint)Math.Min(distance * 64f, uint.MaxValue / 2);
                    key = ((long)q << 44) | ((long)((d.SortingOrder + 2048) & 0xFFF) << 32) | dist;
                }
                sortKeys[orderCount] = key;
                sortItems[orderCount] = i;
                orderCount++;
            }
            Array.Sort(sortKeys, sortItems, 0, orderCount);
        }

        void DrawList(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, PassKind kind, in TargetFormats tf)
        {
            drawSerial++;
            for (int k = 0; k < orderCount; k++)
            {
                var d = Draws[sortItems[k]];
                DrawItemPasses(cmd, pass, d, kind, tf);
            }
        }

        void DrawItemPasses(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, in DrawItem d, PassKind kind, in TargetFormats tf)
        {
            var shader = d.Material.Shader;
            if (shader.SubShaders.Count == 0) return;
            var sub = shader.SubShaders[0];
            bool drew = false;
            for (int pi = 0; pi < sub.Passes.Count; pi++)
            {
                var p = sub.Passes[pi];
                if (!p.HasProgram || !Matches(p, kind)) continue;
                if (p.LightMode != null && d.Material.DisabledPasses.Count > 0 && d.Material.DisabledPasses.Contains(p.LightMode)) continue;
                DrawWithPass(cmd, pass, d, sub, pi, p, tf, kind == PassKind.ShadowCaster);
                drew = true;
            }
            // a depth prepass needs every opaque: a shader without a DepthOnly pass draws its forward pass, colour off
            if (!drew && kind == PassKind.DepthOnly)
                for (int pi = 0; pi < sub.Passes.Count; pi++)
                {
                    var p = sub.Passes[pi];
                    if (!p.HasProgram || !Matches(p, PassKind.Forward)) continue;
                    DrawWithPass(cmd, pass, d, sub, pi, p, tf, true);
                    break;
                }
        }

        public void DrawWithPass(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, in DrawItem d, SubShader sub, int pi, ShaderPass p, in TargetFormats tf, bool shadow)
        {
            bool instanced = d.InstanceCount > 0;
            var subs = d.Mesh.SubMeshes;
            var sm = subs.Length > 0 ? subs[Math.Min(d.SubMesh, subs.Length - 1)] : new SubMeshRange { IndexCount = d.Mesh.IndexCount };
            if (sm.IndexCount == 0) return;
            // instanced stereo: one draw for both eyes when the item's instances (if any) are there once per eye
            bool stereo = stereoPass;
            if (stereo && ((instanced && !d.InstancesPerEye) || ForcePerEye(d))) { DrawPerEye(cmd, pass, d, sub, pi, p, tf, shadow); return; }
            int stride = d.InstancesPerEye && !stereo ? 2 * ShaderConventions.InstanceStride : ShaderConventions.InstanceStride;
            ProgramVariant pv; GpuPipeline pipe;
            var m = d.Material;
            // the program and pipeline of the previous draw, when nothing that picks them has changed (one entry: the
            // opaque sort groups draws by material)
            if (!noSkip && lastPick.Serial == drawSerial && lastPick.Material == m && lastPick.Version == m.Version && lastPick.KeywordsVersion == m.KeywordsVersion
                && lastPick.Pass == p && lastPick.Instanced == instanced && lastPick.Shadow == shadow && lastPick.NoDepth == overlayNoDepth
                && lastPick.NoColor == d.NoColor && !d.Stencil && !lastPick.Stencil && lastPick.Topology == sm.Topology && lastPick.Formats.Equals(tf)
                && lastPick.Stereo == stereo && lastPick.Stride == stride && (object)lastPick.GlobalKeywords == globalKeywordKey)
            {
                pv = lastPick.Program; pipe = lastPick.Pipeline;
            }
            else
            {
                pv = GetProgram(m.Shader, pi, p, m, instanced, stereo);
                if (pv == null && stereo) { DrawPerEye(cmd, pass, d, sub, pi, p, tf, shadow); return; }
                if (pv == null) return;
                var rs = StateFor(m, sub, p);
                if (shadow) rs.ColorMask = 0;
                if (overlayNoDepth) { rs.ZTest = CompareFunc.Disabled; rs.ZWrite = false; }
                if (d.NoColor) rs.ColorMask = 0;
                if (d.Stencil)
                {
                    rs.Stencil = true; rs.StencilCompare = d.StencilCompare; rs.StencilPass = d.StencilPass;
                    rs.StencilReadMask = d.StencilReadMask; rs.StencilWriteMask = d.StencilWriteMask;
                }
                pipe = GetPipeline(pv, rs, tf, sm.Topology, stride);
                lastPick = new PickCache
                {
                    Serial = drawSerial, Material = m, Version = m.Version, KeywordsVersion = m.KeywordsVersion, Pass = p, Instanced = instanced,
                    Shadow = shadow, NoDepth = overlayNoDepth, NoColor = d.NoColor, Stencil = d.Stencil, Topology = sm.Topology, Formats = tf,
                    Stereo = stereo, Stride = stride, GlobalKeywords = globalKeywordKey, Program = pv, Pipeline = pipe,
                };
            }
            if (pipe == null) return;
            if ((IntPtr)pipe.Handle != lastPipe || lastPipeSerial != drawSerial) { SDL_BindGPUGraphicsPipeline(pass, pipe.Handle); lastPipe = (IntPtr)pipe.Handle; lastPipeSerial = drawSerial; }
            if (d.Stencil) SDL_SetGPUStencilReference(pass, d.StencilRef);

            var ctx = new UniformContext { Block = d.Block, Material = d.Material.Props, Frame = FrameProps, Global = Globals, World = d.World, WorldInverse = d.WorldInverse, LodFade = d.LodFade, RenderingLayer = d.RenderingLayerMask };
            Push(cmd, pass, pv.VsPlan, ref ctx, vertex: true);
            Push(cmd, pass, pv.PsPlan, ref ctx, vertex: false);

            bool withInstances = pv.Instanced && d.InstanceBuffer != null;
            if (noSkip || lastMeshSerial != drawSerial || lastMesh != d.Mesh || lastWithInstances != withInstances || (withInstances && (lastInstances != d.InstanceBuffer || lastInstanceOffset != d.InstanceOffset)))
            {
                var vb = stackalloc SDL_GPUBufferBinding[2];
                vb[0] = new SDL_GPUBufferBinding { buffer = d.Mesh.Vertices.Handle };
                uint nvb = 1;
                if (withInstances) { vb[1] = new SDL_GPUBufferBinding { buffer = d.InstanceBuffer.Handle, offset = (uint)d.InstanceOffset }; nvb = 2; }
                SDL_BindGPUVertexBuffers(pass, 0, vb, nvb);
                if (lastMeshSerial != drawSerial || lastMesh != d.Mesh)
                {
                    var ib = new SDL_GPUBufferBinding { buffer = d.Mesh.Indices.Handle };
                    SDL_BindGPUIndexBuffer(pass, &ib, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_32BIT);
                }
                lastMesh = d.Mesh; lastWithInstances = withInstances; lastInstances = d.InstanceBuffer; lastInstanceOffset = d.InstanceOffset; lastMeshSerial = drawSerial;
            }
            uint instances = (uint)(instanced ? d.InstanceCount : 1);
            if (stereo) instances *= 2;   // eye = SV_InstanceID & 1 (per-eye instance data is duplicated in a row)
            SDL_DrawGPUIndexedPrimitives(pass, (uint)sm.IndexCount, instances, (uint)sm.IndexStart, sm.BaseVertex, 0);
            if (shadow) ShadowDrawsLastFrame++; else DrawCallsLastFrame++;
            if (stereo) StereoDrawsLastFrame++;
        }

        /// <summary>Instanced stereo, for an item that can't draw both eyes at once (its shader has no stereo variant, or its
        /// instances are there once only): the ordinary variant, once into each half of the double-wide target with
        /// that eye's camera values.</summary>
        void DrawPerEye(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, in DrawItem d, SubShader sub, int pi, ShaderPass p, in TargetFormats tf, bool shadow)
        {
            stereoPass = false;
            PerEyeItemsLastFrame++;
            // A single-view shader sees its eye's camera, its eye's own camera textures (transparents: copied out of the
            // wide ones) and kettle_ViewportX, which GetNormalizedScreenSpaceUV and LoadSceneDepth/Color take off
            // SV_Position (the right eye's pixels are one eye width on), so screen UVs are per eye as in a per-eye render,
            // whether from those or from ComputeScreenPos (per viewport). Only a shader dividing SV_Position by the screen
            // size itself gets the right eye's UVs one eye width off.
            bool eyeTextures = stereoTransparents;
            for (int e = 0; e < 2; e++)
            {
                var vp = new SDL_GPUViewport { x = e * stereoEyeWidth, y = 0, w = stereoEyeWidth, h = stereoHeight, min_depth = 0, max_depth = 1 };
                SDL_SetGPUViewport(pass, &vp);
                SetEyeCamera(e);
                FrameProps.SetFloat(ViewportXId, e * stereoEyeWidth);
                if (eyeTextures) { FrameProps.SetTexture(CameraDepthId, eyeDepthRef[e]); FrameProps.SetTexture(CameraOpaqueId, eyeOpaqueRef[e]); }
                DrawWithPass(cmd, pass, d, sub, pi, p, tf, shadow);
            }
            SetEyeCamera(0);
            FrameProps.SetFloat(ViewportXId, 0);
            if (eyeTextures) { FrameProps.SetTexture(CameraDepthId, depthRef); FrameProps.SetTexture(CameraOpaqueId, opaqueRef); }
            SetViewport(pass, 2 * stereoEyeWidth, stereoHeight);
            stereoPass = true;
        }

        // Redundant-state skipping (all reset by drawSerial, which moves at the start of every scene draw loop, so nothing
        // pushed or bound by another pass — post, SSAO, UI — is ever assumed): within one loop the property sheets don't
        // change, so a buffer filled from the same (material, block, frame, globals) holds the same bytes.
        int drawSerial;
        static readonly bool noSkip = Environment.GetEnvironmentVariable("KETTLE_NO_STATE_SKIP") == "1";   // debugging: push and bind everything every draw
        struct PickCache
        {
            public int Serial, Version, KeywordsVersion; public MaterialData Material; public ShaderPass Pass;
            public bool Instanced, Shadow, NoDepth, NoColor, Stencil, Stereo; public int Stride; public Topology Topology; public TargetFormats Formats;
            public string GlobalKeywords; public ProgramVariant Program; public GpuPipeline Pipeline;
        }
        PickCache lastPick;
        IntPtr lastPipe; int lastPipeSerial = -1;
        GpuMesh lastMesh; GpuBuffer lastInstances; int lastInstanceOffset; bool lastWithInstances; int lastMeshSerial = -1;
        struct Pushed { public BufferPlan Plan; public PropertySheet Mat, Block; public int MatV, BlockV, FrameV, GlobalV, Serial; }
        readonly Pushed[] pushedVs = new Pushed[16], pushedPs = new Pushed[16];
        struct Bound { public StagePlan Plan; public PropertySheet Mat, Block; public int MatV, BlockV, FrameV, GlobalV, Serial; }
        Bound boundVs, boundPs;

        void Push(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, StagePlan plan, ref UniformContext ctx, bool vertex)
        {
            int mv = ctx.Material?.Version ?? 0, bv = ctx.Block?.Version ?? 0, fv = ctx.Frame?.Version ?? 0, gv = ctx.Global?.Version ?? 0;
            var pushed = vertex ? pushedVs : pushedPs;
            fixed (byte* scratch = uniformScratch)
            {
                foreach (var b in plan.Buffers)
                {
                    if (b.Size > uniformScratch.Length) continue;
                    bool perDraw = b.PerDrawVars.Length > 0;
                    if (!perDraw && !noSkip && (uint)b.Slot < (uint)pushed.Length)
                    {
                        ref var k = ref pushed[b.Slot];
                        if (k.Serial == drawSerial && k.Plan == b && k.Mat == ctx.Material && k.MatV == mv && k.Block == ctx.Block && k.BlockV == bv && k.FrameV == fv && k.GlobalV == gv) continue;
                    }
                    if (noSkip || b.Image == null || b.ImgMat != ctx.Material || b.ImgMatV != mv || b.ImgBlock != ctx.Block || b.ImgBlockV != bv || b.ImgFrameV != fv || b.ImgGlobalV != gv)
                    {
                        b.Image ??= new byte[b.Size];
                        fixed (byte* img = b.Image) ctx.Fill(b, img);
                        b.ImgMat = ctx.Material; b.ImgMatV = mv; b.ImgBlock = ctx.Block; b.ImgBlockV = bv; b.ImgFrameV = fv; b.ImgGlobalV = gv;
                    }
                    fixed (byte* img = b.Image) Buffer.MemoryCopy(img, scratch, b.Size, b.Size);
                    if (perDraw) ctx.FillPerDraw(b, scratch);
                    if (vertex) SDL_PushGPUVertexUniformData(cmd, (uint)b.Slot, (IntPtr)scratch, (uint)b.Size);
                    else SDL_PushGPUFragmentUniformData(cmd, (uint)b.Slot, (IntPtr)scratch, (uint)b.Size);
                    if ((uint)b.Slot < (uint)pushed.Length)
                        pushed[b.Slot] = perDraw ? default : new Pushed { Plan = b, Mat = ctx.Material, Block = ctx.Block, MatV = mv, BlockV = bv, FrameV = fv, GlobalV = gv, Serial = drawSerial };
                }
            }
            ref var bound = ref (vertex ? ref boundVs : ref boundPs);
            if (!noSkip && bound.Serial == drawSerial && bound.Plan == plan && bound.Mat == ctx.Material && bound.MatV == mv && bound.Block == ctx.Block && bound.BlockV == bv && bound.FrameV == fv && bound.GlobalV == gv) return;
            bound = new Bound { Plan = plan, Mat = ctx.Material, Block = ctx.Block, MatV = mv, BlockV = bv, FrameV = fv, GlobalV = gv, Serial = drawSerial };
            if (plan.NumSamplers == 0) return;
            var binds = stackalloc SDL_GPUTextureSamplerBinding[plan.NumSamplers];
            var defSampler = Sampler(SamplerKey.LinearRepeat);
            for (int i = 0; i < plan.NumSamplers; i++) binds[i] = new SDL_GPUTextureSamplerBinding { texture = white.Handle, sampler = defSampler };
            foreach (var t in plan.Textures)
            {
                if (t.Slot >= plan.NumSamplers) continue;
                TextureRef tr = t.IsDummy ? null : ctx.FindTexture(t.PropertyId);
                if (t.IsShadow) tr = shadowRef;
                if (tr == null || tr.Texture == null)
                    tr = t.DefaultName switch { "black" => blackRef, "grey" or "gray" => greyRef, "bump" => bumpRef, "red" => redRef, _ => whiteRef };
                var sk = tr.Sampler;
                if (t.Filter != SamplerFilter.FromTexture) sk.Filter = t.Filter == SamplerFilter.Point ? FilterMode.Point : t.Filter == SamplerFilter.Trilinear ? FilterMode.Trilinear : FilterMode.Bilinear;
                if (t.Wrap != SamplerWrap.FromTexture) sk.WrapU = sk.WrapV = sk.WrapW = t.Wrap == SamplerWrap.Clamp ? WrapMode.Clamp : t.Wrap == SamplerWrap.Mirror ? WrapMode.Mirror : WrapMode.Repeat;
                sk.Compare = t.IsShadow;
                binds[t.Slot] = new SDL_GPUTextureSamplerBinding { texture = tr.Texture.Handle, sampler = Sampler(sk) };
            }
            if (vertex) SDL_BindGPUVertexSamplers(pass, 0, binds, (uint)plan.NumSamplers);
            else SDL_BindGPUFragmentSamplers(pass, 0, binds, (uint)plan.NumSamplers);
        }

        // ---------------- skybox ----------------
        GpuMesh skyMesh;
        void DrawSkybox(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, ViewSetup v, in TargetFormats tf)
        {
            var sky = v.Skybox;
            if (skyMesh == null)
            {
                skyMesh = new GpuMesh();
                var verts = new MeshVertex[8]; var idx = new int[36];
                for (int i = 0; i < 8; i++) verts[i] = new MeshVertex { Px = (i & 1) != 0 ? 1 : -1, Py = (i & 2) != 0 ? 1 : -1, Pz = (i & 4) != 0 ? 1 : -1, R = 1, G = 1, B = 1, A = 1 };
                int[] faces = { 0, 2, 3, 1, 4, 5, 7, 6, 0, 1, 5, 4, 2, 6, 7, 3, 0, 4, 6, 2, 1, 3, 7, 5 };
                for (int f = 0; f < 6; f++) { int a = faces[f * 4], b = faces[f * 4 + 1], c = faces[f * 4 + 2], e = faces[f * 4 + 3]; int o = f * 6; idx[o] = a; idx[o + 1] = b; idx[o + 2] = c; idx[o + 3] = a; idx[o + 4] = c; idx[o + 5] = e; }
                skyMesh.Upload(Dev, verts, idx);
                skyMesh.SubMeshes = new[] { new SubMeshRange { IndexCount = 36 } };
            }
            float s = v.Far * 0.5f;
            var world = Matrix4x4.CreateScale(s) * Matrix4x4.CreateTranslation(v.Position);
            var d = new DrawItem { Mesh = skyMesh, Material = sky, World = world, WorldInverse = Inv(world) };
            var sub = sky.Shader.SubShaders.Count > 0 ? sky.Shader.SubShaders[0] : null;
            if (sub == null) return;
            for (int pi = 0; pi < sub.Passes.Count; pi++)
            {
                var p = sub.Passes[pi];
                if (p.HasProgram) { DrawWithPass(cmd, pass, d, sub, pi, p, tf, false); break; }
            }
        }

        // ---------------- copies ----------------
        GpuShader copyVs, copyDepthPs, copyColorPs;
        GpuPipeline copyDepthPipe, copyColorPipe;
        void CopyTextures(SDL_GPUCommandBuffer* cmd)
        {
            if (copyDepthPipe == null)
            {
                const string src = @"Texture2D _Src : register(t0, space2); SamplerState _S : register(s0, space2);
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
float4 psd(VOut i) : SV_Target { return _Src.Load(int3(i.pos.xy, 0)).rrrr; }
float4 psc(VOut i) : SV_Target { return _Src.Load(int3(i.pos.xy, 0)); }";
                copyVs = new GpuShader(Dev, BuiltinShaders.Compile(BuiltinShaders.FullscreenVS, "vs", false, "fullscreen"), false, "vs", 0, 0);
                copyDepthPs = new GpuShader(Dev, BuiltinShaders.Compile(src, "psd", true, "copydepth"), true, "psd", 1, 0);
                copyColorPs = new GpuShader(Dev, BuiltinShaders.Compile(src, "psc", true, "copycolor"), true, "psc", 1, 0);
                var empty = new VertexLayout { Attributes = Array.Empty<SDL_GPUVertexAttribute>(), Buffers = Array.Empty<SDL_GPUVertexBufferDescription>() };
                var st = new RenderState { Cull = CullMode.Off, ZTest = CompareFunc.Disabled, ColorMask = 15, SrcColor = BlendFactor.One, SrcAlpha = BlendFactor.One };
                copyDepthPipe = new GpuPipeline(Dev, copyVs, copyDepthPs, empty, st, new TargetFormats { Color0 = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R32_FLOAT, ColorCount = 1, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 });
                copyColorPipe = new GpuPipeline(Dev, copyVs, copyColorPs, empty, st, new TargetFormats { Color0 = HdrFormat, ColorCount = 1, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 });
            }
            Blit(cmd, depth, depthCopy, copyDepthPipe);
            Blit(cmd, hdr, opaqueCopy, copyColorPipe);
        }
        void Blit(SDL_GPUCommandBuffer* cmd, GpuTexture src, GpuTexture dst, GpuPipeline pipe)
        {
            var ct = new SDL_GPUColorTargetInfo { texture = dst.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, pipe.Handle);
            var b = new SDL_GPUTextureSamplerBinding { texture = src.Handle, sampler = Sampler(new SamplerKey { Filter = FilterMode.Point, WrapU = WrapMode.Clamp, WrapV = WrapMode.Clamp, WrapW = WrapMode.Clamp }) };
            SDL_BindGPUFragmentSamplers(pass, 0, &b, 1);
            SDL_DrawGPUPrimitives(pass, 3, 1, 0, 0);
            SDL_EndGPURenderPass(pass);
        }

        // ---------------- shadows ----------------
        void RenderShadows(SDL_GPUCommandBuffer* cmd, ViewSetup v)
        {
            var L = Lighting;
            int res = L.ShadowResolution;
            EnsureShadowMap(res);
            int cascades = Math.Clamp(L.ShadowCascades, 1, 4);
            int tile = cascades == 1 ? res : res / 2;
            splits[0] = v.Near;
            float dist = Math.Min(L.ShadowDistance, v.Far);
            for (int c = 0; c < cascades; c++)
            {
                float fr = c == 0 ? L.CascadeSplits.X : c == 1 ? L.CascadeSplits.Y : c == 2 ? L.CascadeSplits.Z : 1;
                splits[c + 1] = c == cascades - 1 ? dist : dist * fr;
            }

            var lightDir = Vector3.Normalize(L.MainLightDirection);
            var up = MathF.Abs(lightDir.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY;
            var lv = Matrix4x4.CreateLookAtLeftHanded(Vector3.Zero, lightDir, up);
            Matrix4x4.Invert(lv, out var lvInv);
            var dsi = new SDL_GPUDepthStencilTargetInfo { texture = shadowMap.Handle, clear_depth = 0, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, stencil_load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, stencil_store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE };
            var pass = SDL_BeginGPURenderPass(cmd, null, 0, &dsi);
            var tf = new TargetFormats { ColorCount = 0, Depth = ShadowFormat, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            float tanHalf = MathF.Tan(v.FieldOfView * MathF.PI / 360f);
            // the view's own aspect (under instanced stereo the scene target holds two eyes side by side)
            float aspect = v.Width > 0 && v.Height > 0 ? (float)v.Width / v.Height : (float)hdr.Width / hdr.Height;
            const float back = 500f;
            for (int c = 0; c < cascades; c++)
            {
                // bounding sphere of the frustum slice (stable: radius doesn't change with rotation)
                float n = splits[c], f = splits[c + 1];
                float k = MathF.Sqrt(1 + aspect * aspect) * tanHalf;
                float zc = Math.Min(f, 0.5f * (n + f) * (1 + k * k));
                float rad = MathF.Sqrt((f - zc) * (f - zc) + f * f * k * k);
                var center = v.Position + v.Forward * zc;
                // snap to shadow texels in light space
                float texel = 2 * rad / tile;
                var lc = Vector3.Transform(center, lv);
                lc.X = MathF.Floor(lc.X / texel) * texel; lc.Y = MathF.Floor(lc.Y / texel) * texel;
                center = Vector3.Transform(lc, lvInv);
                var view = Matrix4x4.CreateLookAtLeftHanded(center - lightDir * back, center, up);
                // ortho box: z = 0.1 (near the light) → depth 1, z = back+rad → depth 0 (reversed Z)
                var proj = Matrix4x4.CreateOrthographicOffCenterLeftHanded(-rad, rad, -rad, rad, back + rad, 0.1f);
                var vp = view * proj;
                spheres[c] = new Vector4(center, rad * rad);
                int tx = cascades == 1 ? 0 : (c % 2) * tile, ty = cascades == 1 ? 0 : (c / 2) * tile;
                var viewport = new SDL_GPUViewport { x = tx, y = ty, w = tile, h = tile, min_depth = 0, max_depth = 1 };
                SDL_SetGPUViewport(pass, &viewport);
                // world → shadow texture coords: clip xy [-1,1] → tile uv (y down), z unchanged
                float sx = (float)tile / res, ox = (float)tx / res, oy = (float)ty / res;
                var toTex = new Matrix4x4(0.5f * sx, 0, 0, 0, 0, -0.5f * sx, 0, 0, 0, 0, 1, 0, 0.5f * sx + ox, 0.5f * sx + oy, 0, 1);
                shadowMatrices[c] = vp * toTex;

                FrameProps.SetMatrix("unity_MatrixVP", vp);
                FrameProps.SetMatrix("unity_MatrixV", view);
                FrameProps.SetMatrix("unity_MatrixP", proj);
                FrameProps.SetVector("_LightDirection", new Vector4(-lightDir, 0));
                FrameProps.SetVector("_LightPosition", new Vector4(center - lightDir * back, 1));
                // URP: bias in shadow texels, widened by the soft-shadow kernel radius (2.5)
                FrameProps.SetVector("_ShadowBias", new Vector4(-L.ShadowBias * texel * 2.5f, -L.ShadowNormalBias * texel * 1.4142f * 2.5f, 0, 0));
                var fr2 = Frustum.FromViewProjection(vp);
                drawSerial++;
                for (int i = 0; i < Draws.Count; i++)
                {
                    var d = Draws[i];
                    if (!d.CastShadows || d.Material?.Shader == null || d.Mesh == null) continue;
                    if (d.InstanceCount == 0 && !fr2.IntersectsXY(d.BoundsMin, d.BoundsMax)) continue;
                    DrawItemPasses(cmd, pass, d, PassKind.ShadowCaster, tf);
                }
            }
            SDL_EndGPURenderPass(pass);
            for (int c = cascades; c < 4; c++) { shadowMatrices[c] = shadowMatrices[cascades - 1]; spheres[c] = spheres[cascades - 1]; }
            shadowMatrices[4] = new Matrix4x4();   // beyond the last cascade: zero → no shadow
            FrameProps.MatrixArrays[PropertyIds.Get("_MainLightWorldToShadow")] = shadowMatrices;
            FrameProps.SetVector("_CascadeShadowSplitSpheres0", spheres[0]);
            FrameProps.SetVector("_CascadeShadowSplitSpheres1", spheres[1]);
            FrameProps.SetVector("_CascadeShadowSplitSpheres2", spheres[2]);
            FrameProps.SetVector("_CascadeShadowSplitSpheres3", spheres[3]);
            FrameProps.SetVector("_CascadeShadowSplitSphereRadii", new Vector4(spheres[0].W, spheres[1].W, spheres[2].W, spheres[3].W));
            FrameProps.SetVector("_MainLightShadowParams", new Vector4(L.ShadowStrength, 1 /*soft*/, 0, 0));
            FrameProps.SetVector("_MainLightShadowmapSize", new Vector4(1f / res, 1f / res, res, res));
            float o = 0.5f / res;
            FrameProps.SetVector("_MainLightShadowOffset0", new Vector4(-o, -o, o, -o));
            FrameProps.SetVector("_MainLightShadowOffset1", new Vector4(-o, o, o, o));
            // restore camera matrices
            var gp = GpuProjection(v.Projection);
            SetFrameConstants(v, gp, v.View * gp);
        }

        public void Dispose()
        {
            Dev.WaitIdle();
            overlayStencil?.Dispose();
            foreach (var p in pipelines.Values) p?.Dispose();
            foreach (var p in programs.Values) p?.Dispose();
            foreach (var s in samplers.Values) SDL_ReleaseGPUSampler(Dev.Handle, (SDL_GPUSampler*)s);
            copyDepthPipe?.Dispose(); copyColorPipe?.Dispose(); copyVs?.Dispose(); copyDepthPs?.Dispose(); copyColorPs?.Dispose();
            skyMesh?.Dispose();
            post.Dispose(); Uploads.Dispose();
            foreach (var t in targetSets.Values) DisposeSet(t);
            shadowMap?.Dispose();
            for (int e = 0; e < 2; e++) { eyeDepthCopy[e]?.Dispose(); eyeOpaqueCopy[e]?.Dispose(); }
            white.Dispose(); black.Dispose(); grey.Dispose(); bump.Dispose(); red.Dispose();
        }
    }

    /// <summary>Frustum planes for AABB culling, from a D3D-style view-projection (Numerics row-vector convention).</summary>
    public struct Frustum
    {
        public Vector4 P0, P1, P2, P3, P4, P5;
        public static Frustum FromViewProjection(Matrix4x4 m)
        {
            // clip = v * M. Planes: x >= -w, x <= w, y >= -w, y <= w, z >= 0, z <= w
            var c1 = new Vector4(m.M11, m.M21, m.M31, m.M41);
            var c2 = new Vector4(m.M12, m.M22, m.M32, m.M42);
            var c3 = new Vector4(m.M13, m.M23, m.M33, m.M43);
            var c4 = new Vector4(m.M14, m.M24, m.M34, m.M44);
            return new Frustum { P0 = c4 + c1, P1 = c4 - c1, P2 = c4 + c2, P3 = c4 - c2, P4 = c3, P5 = c4 - c3 };
        }
        static bool Outside(Vector4 p, Vector3 mn, Vector3 mx)
        {
            var v = new Vector3(p.X >= 0 ? mx.X : mn.X, p.Y >= 0 ? mx.Y : mn.Y, p.Z >= 0 ? mx.Z : mn.Z);
            return p.X * v.X + p.Y * v.Y + p.Z * v.Z + p.W < 0;
        }
        public bool Intersects(Vector3 mn, Vector3 mx) => !(Outside(P0, mn, mx) || Outside(P1, mn, mx) || Outside(P2, mn, mx) || Outside(P3, mn, mx) || Outside(P4, mn, mx) || Outside(P5, mn, mx));
        /// <summary>Side planes only: shadow casters outside the light box's depth range still cast.</summary>
        public bool IntersectsXY(Vector3 mn, Vector3 mx) => !(Outside(P0, mn, mx) || Outside(P1, mn, mx) || Outside(P2, mn, mx) || Outside(P3, mn, mx));
    }
}
