using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using Kettle.Render;
using SDL;
using static SDL.SDL3;

namespace Kettle.UI
{
    /// <summary>Draws a <see cref="UiCanvas"/> onto any colour target with one shader. Instances go to one storage
    /// buffer per frame; a draw is issued per run of shapes sharing an image texture (shapes, text and glass share
    /// one draw otherwise). If the canvas has glass, the frame is split at the first glass shape: what was drawn so
    /// far (scene + UI below) is blurred once (dual filter, half resolution down to 1/16) and shown through every
    /// glass shape after it.
    /// Usage per frame: <c>canvas.Begin(w, h)</c> ... record ... <c>renderer.Render(cmd, target, canvas)</c>, outside
    /// any render or copy pass. Uploads go through the given <see cref="UploadRing"/>, which Render flushes.</summary>
    public sealed unsafe class UiRenderer : IDisposable
    {
        readonly GpuDevice gpu;
        readonly UploadRing uploads;
        readonly UiTextEngine text;
        readonly GpuShader vs, ps, blurVs, blurDown, blurUp;
        readonly Dictionary<SDL_GPUTextureFormat, GpuPipeline> pipelines = new Dictionary<SDL_GPUTextureFormat, GpuPipeline>();
        GpuPipeline blurDownPipe, blurUpPipe;
        readonly SDL_GPUSampler* linear;
        readonly IntPtr[] samplers = new IntPtr[6];   // per UiSampler, made on first use
        GpuBuffer shapeBuf, clipBuf, styleBuf;
        readonly GpuTexture white;
        GpuTexture atlasTex;
        // backdrop blur chain
        const int BlurLevels = 4;
        readonly GpuTexture[] down = new GpuTexture[BlurLevels], upTex = new GpuTexture[BlurLevels - 1];
        int blurW, blurH;
        // atlas uploads (sub-rectangles of rows)
        SDL_GPUTransferBuffer* atlasTransfer;
        uint atlasTransferSize;

        public const SDL_GPUTextureFormat BlurFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT;
        /// <summary>Statistics of the last Render.</summary>
        public int DrawCalls { get; private set; }
        public int RenderPasses { get; private set; }
        public int Instances { get; private set; }
        /// <summary>Of DrawCalls, how many were the backdrop blur's full-screen passes (0 without glass).</summary>
        public int BlurPasses { get; private set; }
        /// <summary>Spread of the backdrop blur (1 = default; larger = blurrier).</summary>
        public float BlurOffset = 1.5f;

        public UiRenderer(GpuDevice gpu, UploadRing uploads, UiTextEngine text)
        {
            this.gpu = gpu; this.uploads = uploads; this.text = text;
            string src = ReadResource("Ui.hlsl"), blur = ReadResource("UiBlur.hlsl");
            vs = new GpuShader(gpu, BuiltinShaders.Compile(src, "vs", false, "ui"), false, "vs", 0, 1, storageBuffers: 1);
            ps = new GpuShader(gpu, BuiltinShaders.Compile(src, "ps", true, "ui"), true, "ps", 3, 1, storageBuffers: 3);
            blurVs = new GpuShader(gpu, BuiltinShaders.Compile(blur, "vs", false, "uiblur"), false, "vs", 0, 0);
            blurDown = new GpuShader(gpu, BuiltinShaders.Compile(blur, "down", true, "uiblur"), true, "down", 1, 1);
            blurUp = new GpuShader(gpu, BuiltinShaders.Compile(blur, "up", true, "uiblur"), true, "up", 1, 1);
            var sci = new SDL_GPUSamplerCreateInfo
            {
                min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
                address_mode_u = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_v = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_w = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                max_lod = 1000,   // a mipmapped image drawn small reads its smaller mips (sprites, uGUI images)
            };
            linear = SDL_CreateGPUSampler(gpu.Handle, &sci);
            white = GpuTexture.Create(gpu, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, 1, 1, 1, 1, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
            white.Upload(new byte[] { 255, 255, 255, 255 });
            EnsureBuffers(4096, 256, 8);
        }

        static string ReadResource(string name)
        {
            var asm = typeof(UiRenderer).Assembly;
            foreach (var n in asm.GetManifestResourceNames())
                if (n.EndsWith(name, StringComparison.Ordinal))
                    using (var r = new StreamReader(asm.GetManifestResourceStream(n))) return r.ReadToEnd();
            throw new FileNotFoundException("embedded shader " + name);
        }

        GpuPipeline Pipeline(SDL_GPUTextureFormat format)
        {
            if (pipelines.TryGetValue(format, out var p)) return p;
            var state = new RenderState
            {
                Cull = CullMode.Off, ZTest = CompareFunc.Disabled, ColorMask = 15, Blend = true,
                SrcColor = BlendFactor.One, DstColor = BlendFactor.OneMinusSrcAlpha, SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.OneMinusSrcAlpha,
            };
            var targets = new TargetFormats { Color0 = format, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            var empty = new VertexLayout { Attributes = Array.Empty<SDL_GPUVertexAttribute>(), Buffers = Array.Empty<SDL_GPUVertexBufferDescription>() };
            p = new GpuPipeline(gpu, vs, ps, empty, state, targets);
            pipelines[format] = p;
            return p;
        }

        void EnsureBuffers(int shapes, int clips, int styles)
        {
            if (styleBuf == null || styleBuf.Size < styles * UiSdfStyle.Size)
            {
                styleBuf?.Dispose();
                int n = Math.Max(styles, (styleBuf?.Size ?? 0) / UiSdfStyle.Size * 2);
                styleBuf = new GpuBuffer(gpu, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, n * UiSdfStyle.Size);
            }
            if (shapeBuf == null || shapeBuf.Size < shapes * ShapeData.Size)
            {
                shapeBuf?.Dispose();
                int n = Math.Max(shapes, (shapeBuf?.Size ?? 0) / ShapeData.Size * 2);
                shapeBuf = new GpuBuffer(gpu, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, n * ShapeData.Size);
            }
            if (clipBuf == null || clipBuf.Size < clips * ClipData.Size)
            {
                clipBuf?.Dispose();
                int n = Math.Max(clips, (clipBuf?.Size ?? 0) / ClipData.Size * 2);
                clipBuf = new GpuBuffer(gpu, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ, n * ClipData.Size);
            }
        }

        void EnsureBlur(int w, int h)
        {
            if (blurW == w && blurH == h && down[0] != null) return;
            gpu.WaitIdle();
            foreach (var t in down) t?.Dispose();
            foreach (var t in upTex) t?.Dispose();
            blurW = w; blurH = h;
            for (int i = 0; i < BlurLevels; i++)
                down[i] = GpuTexture.CreateTarget(gpu, Math.Max(1, w >> (i + 1)), Math.Max(1, h >> (i + 1)), BlurFormat, sampled: true, name: "UiBlurDown");
            for (int i = 0; i < BlurLevels - 1; i++)
                upTex[i] = GpuTexture.CreateTarget(gpu, Math.Max(1, w >> (i + 1)), Math.Max(1, h >> (i + 1)), BlurFormat, sampled: true, name: "UiBlurUp");
            if (blurDownPipe == null)
            {
                var state = new RenderState { Cull = CullMode.Off, ZTest = CompareFunc.Disabled, ColorMask = 15, SrcColor = BlendFactor.One, SrcAlpha = BlendFactor.One };
                var targets = new TargetFormats { Color0 = BlurFormat, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
                var empty = new VertexLayout { Attributes = Array.Empty<SDL_GPUVertexAttribute>(), Buffers = Array.Empty<SDL_GPUVertexBufferDescription>() };
                blurDownPipe = new GpuPipeline(gpu, blurVs, blurDown, empty, state, targets);
                blurUpPipe = new GpuPipeline(gpu, blurVs, blurUp, empty, state, targets);
            }
        }

        /// <summary>The blurred backdrop of the last frame that had glass (half resolution, linear RGBA16F).</summary>
        public GpuTexture Backdrop => upTex[0];

        /// <summary>Draws the canvas onto target (any colour format; for glass it must also be sampleable). The canvas
        /// is stretched over the whole target. <paramref name="clear"/> clears first (offscreen panels).</summary>
        public void Render(SDL_GPUCommandBuffer* cmd, GpuTexture target, UiCanvas canvas, bool clear = false, UiColor clearColor = default)
        {
            DrawCalls = 0; RenderPasses = 0; BlurPasses = 0; Instances = canvas.Count;
            if (canvas.Count == 0 && !clear) return;
            Upload(cmd, canvas);

            var proj = Ortho(canvas.Width > 0 ? canvas.Width : target.Width, canvas.Height > 0 ? canvas.Height : target.Height);
            int split = canvas.FirstGlass >= 0 ? canvas.FirstGlass : canvas.Count;
            var pass = BeginPass(cmd, target, clear, clearColor);
            DrawRange(cmd, pass, target, canvas, 0, split, ref proj, false);
            SDL_EndGPURenderPass(pass);
            if (split < canvas.Count)
            {
                BlurBackdrop(cmd, target);
                pass = BeginPass(cmd, target, false, default);
                DrawRange(cmd, pass, target, canvas, split, canvas.Count, ref proj, true);
                SDL_EndGPURenderPass(pass);
            }
        }

        /// <summary>Uploads the canvas' shapes, clips and styles (and any new glyphs) for <see cref="RenderRange"/>. Outside
        /// any render or copy pass; once per frame per canvas (the buffers are shared by every range drawn after it).</summary>
        public void Upload(SDL_GPUCommandBuffer* cmd, UiCanvas canvas)
        {
            EnsureBuffers(canvas.Count, Math.Max(1, canvas.ClipCount), Math.Max(1, canvas.SdfStyleCount));
            if (canvas.Count > 0) uploads.Upload<ShapeData>(shapeBuf, new ReadOnlySpan<ShapeData>(canvas.Shapes, 0, canvas.Count));
            if (canvas.ClipCount > 0) uploads.Upload<ClipData>(clipBuf, new ReadOnlySpan<ClipData>(canvas.Clips, 0, canvas.ClipCount));
            if (canvas.SdfStyleCount > 0) uploads.Upload<UiSdfStyle>(styleBuf, new ReadOnlySpan<UiSdfStyle>(canvas.SdfStyles, 0, canvas.SdfStyleCount));
            uploads.Flush(cmd);
            UploadAtlas(cmd);
        }

        /// <summary>Draws shapes [from, to) of a canvas already <see cref="Upload"/>ed this frame onto target, which may
        /// have been drawn on in between (other renderers' draws interleave with ranges). Glass in the range splits it
        /// at its first glass shape: the target as it is then is blurred for every glass shape after it in the range.
        /// <paramref name="viewProj"/>: canvas to clip space (null = the canvas stretched over the target).</summary>
        public void RenderRange(SDL_GPUCommandBuffer* cmd, GpuTexture target, UiCanvas canvas, int from, int to, Matrix4x4? viewProj = null)
        {
            DrawCalls = 0; RenderPasses = 0; BlurPasses = 0; Instances = Math.Max(0, to - from);
            if (to <= from) return;
            var proj = viewProj ?? Ortho(canvas.Width > 0 ? canvas.Width : target.Width, canvas.Height > 0 ? canvas.Height : target.Height);
            int split = to;
            for (int i = from; i < to; i++) if ((canvas.Shapes[i].Kind & 255u) == ShapeKind.Glass) { split = i; break; }
            var pass = BeginPass(cmd, target, false, default);
            DrawRange(cmd, pass, target, canvas, from, split, ref proj, false);
            SDL_EndGPURenderPass(pass);
            if (split < to)
            {
                BlurBackdrop(cmd, target);
                pass = BeginPass(cmd, target, false, default);
                DrawRange(cmd, pass, target, canvas, split, to, ref proj, true);
                SDL_EndGPURenderPass(pass);
            }
        }

        SDL_GPURenderPass* BeginPass(SDL_GPUCommandBuffer* cmd, GpuTexture target, bool clear, UiColor clearColor)
        {
            var cv = clearColor.ToVector();
            var ct = new SDL_GPUColorTargetInfo
            {
                texture = target.Handle,
                load_op = clear ? SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR : SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD,
                store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
                clear_color = new SDL_FColor { r = ToLinear(cv.X) * cv.W, g = ToLinear(cv.Y) * cv.W, b = ToLinear(cv.Z) * cv.W, a = cv.W },
            };
            RenderPasses++;
            return SDL_BeginGPURenderPass(cmd, &ct, 1, null);
        }

        static float ToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);

        static Matrix4x4 Ortho(float w, float h) => new Matrix4x4(
            2f / w, 0, 0, 0,
            0, -2f / h, 0, 0,
            0, 0, 1, 0,
            -1, 1, 0, 1);

        struct VertexUniforms { public Matrix4x4 ViewProj; public uint Base, P0, P1, P2; }
        struct PixelUniforms { public Vector2 TargetSize, AtlasSize; }

        void DrawRange(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, GpuTexture target, UiCanvas canvas, int from, int to, ref Matrix4x4 proj, bool withBackdrop)
        {
            if (to <= from) return;
            SDL_BindGPUGraphicsPipeline(pass, Pipeline(target.Format).Handle);
            var vp = new SDL_GPUViewport { x = 0, y = 0, w = target.Width, h = target.Height, min_depth = 0, max_depth = 1 };
            SDL_SetGPUViewport(pass, &vp);
            var sb = shapeBuf.Handle;
            SDL_BindGPUVertexStorageBuffers(pass, 0, &sb, 1);
            var fsb = stackalloc SDL_GPUBuffer*[3] { shapeBuf.Handle, clipBuf.Handle, styleBuf.Handle };
            SDL_BindGPUFragmentStorageBuffers(pass, 0, fsb, 3);
            var atlas = text?.Atlas.Texture ?? white;
            var samplers = stackalloc SDL_GPUTextureSamplerBinding[3];
            samplers[0] = new SDL_GPUTextureSamplerBinding { texture = atlas.Handle, sampler = linear };
            samplers[1] = new SDL_GPUTextureSamplerBinding { texture = withBackdrop ? upTex[0].Handle : white.Handle, sampler = linear };
            samplers[2] = new SDL_GPUTextureSamplerBinding { texture = white.Handle, sampler = linear };
            SDL_BindGPUFragmentSamplers(pass, 0, samplers, 3);
            var pu = new PixelUniforms { TargetSize = new Vector2(target.Width, target.Height), AtlasSize = new Vector2(atlas.Width, atlas.Height) };
            SDL_PushGPUFragmentUniformData(cmd, 0, (nint)(&pu), (uint)sizeof(PixelUniforms));

            var textures = canvas.Textures;
            var smp = canvas.Samplers;
            GpuTexture bound = null;
            UiSampler boundSmp = UiSampler.LinearClamp;
            int runStart = from;
            for (int i = from; i < to; i++)
            {
                // an image shape needs its texture; other shapes don't care, so they join whatever run they're in
                var t = textures[i];
                if (t == null || (t == bound && smp[i] == boundSmp)) continue;
                if (bound == null) { bound = t; boundSmp = smp[i]; BindImage(pass, t, boundSmp); continue; }
                Draw(cmd, pass, ref proj, runStart, i);
                runStart = i; bound = t; boundSmp = smp[i]; BindImage(pass, t, boundSmp);
            }
            Draw(cmd, pass, ref proj, runStart, to);
        }

        void Draw(SDL_GPUCommandBuffer* cmd, SDL_GPURenderPass* pass, ref Matrix4x4 proj, int from, int to)
        {
            if (to <= from) return;
            var u = new VertexUniforms { ViewProj = proj, Base = (uint)from };
            SDL_PushGPUVertexUniformData(cmd, 0, (nint)(&u), (uint)sizeof(VertexUniforms));
            SDL_DrawGPUPrimitives(pass, 6, (uint)(to - from), 0, 0);
            DrawCalls++;
        }

        void BindImage(SDL_GPURenderPass* pass, GpuTexture t, UiSampler s)
        {
            var b = new SDL_GPUTextureSamplerBinding { texture = (t ?? white).Handle, sampler = Sampler(s) };
            SDL_BindGPUFragmentSamplers(pass, 2, &b, 1);
        }

        SDL_GPUSampler* Sampler(UiSampler s)
        {
            if (s == UiSampler.LinearClamp) return linear;
            ref var p = ref samplers[(int)s];
            if (p == IntPtr.Zero)
            {
                bool point = s >= UiSampler.PointClamp;
                int wrap = (int)s % 3;
                var mode = wrap == 1 ? SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_REPEAT
                    : wrap == 2 ? SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_MIRRORED_REPEAT : SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE;
                var f = point ? SDL_GPUFilter.SDL_GPU_FILTER_NEAREST : SDL_GPUFilter.SDL_GPU_FILTER_LINEAR;
                var sci = new SDL_GPUSamplerCreateInfo
                {
                    min_filter = f, mag_filter = f,
                    mipmap_mode = point ? SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_NEAREST : SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
                    address_mode_u = mode, address_mode_v = mode, address_mode_w = mode,
                    max_lod = 1000,
                };
                p = (IntPtr)SDL_CreateGPUSampler(gpu.Handle, &sci);
            }
            return (SDL_GPUSampler*)p;
        }

        struct BlurUniforms { public Vector2 Texel; public float Offset, Pad; }

        /// <summary>Blurs a sampleable texture (the backbuffer as it is now) with the backdrop chain and returns the result
        /// (half resolution, RGBA16F, values as the source holds them). Valid until the next blur. The editor's frost.</summary>
        public GpuTexture BlurOf(SDL_GPUCommandBuffer* cmd, GpuTexture source) { BlurBackdrop(cmd, source); return upTex[0]; }

        void BlurBackdrop(SDL_GPUCommandBuffer* cmd, GpuTexture target)
        {
            EnsureBlur(target.Width, target.Height);
            var src = target;
            for (int i = 0; i < BlurLevels; i++) { BlurPass(cmd, blurDownPipe, src, down[i]); src = down[i]; }
            for (int i = BlurLevels - 2; i >= 0; i--) { BlurPass(cmd, blurUpPipe, src, upTex[i]); src = upTex[i]; }
        }

        void BlurPass(SDL_GPUCommandBuffer* cmd, GpuPipeline pipe, GpuTexture src, GpuTexture dst)
        {
            var ct = new SDL_GPUColorTargetInfo { texture = dst.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            RenderPasses++;
            SDL_BindGPUGraphicsPipeline(pass, pipe.Handle);
            var b = new SDL_GPUTextureSamplerBinding { texture = src.Handle, sampler = linear };
            SDL_BindGPUFragmentSamplers(pass, 0, &b, 1);
            var u = new BlurUniforms { Texel = new Vector2(1f / src.Width, 1f / src.Height), Offset = BlurOffset };
            SDL_PushGPUFragmentUniformData(cmd, 0, (nint)(&u), (uint)sizeof(BlurUniforms));
            SDL_DrawGPUPrimitives(pass, 3, 1, 0, 0);
            DrawCalls++; BlurPasses++;
            SDL_EndGPURenderPass(pass);
        }

        void UploadAtlas(SDL_GPUCommandBuffer* cmd)
        {
            if (text == null) return;
            var a = text.Atlas;
            if (atlasTex == null || atlasTex.Width != a.Size)
            {
                atlasTex?.Dispose();
                atlasTex = GpuTexture.Create(gpu, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM, a.Size, a.Size, 1, 1, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);
                a.Texture = atlasTex;
                a.MarkAllDirty();
            }
            if (a.DirtyY1 <= a.DirtyY0) return;
            int y0 = a.DirtyY0, rows = a.DirtyY1 - a.DirtyY0;
            uint size = (uint)(rows * a.Size * 4);
            if (atlasTransfer == null || atlasTransferSize < size)
            {
                if (atlasTransfer != null) SDL_ReleaseGPUTransferBuffer(gpu.Handle, atlasTransfer);
                atlasTransferSize = Math.Max(size, (uint)(a.Size * 4 * 64));
                var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = atlasTransferSize };
                atlasTransfer = SDL_CreateGPUTransferBuffer(gpu.Handle, &tci);
            }
            byte* p = (byte*)SDL_MapGPUTransferBuffer(gpu.Handle, atlasTransfer, true);
            new ReadOnlySpan<byte>(a.Pixels, y0 * a.Size * 4, (int)size).CopyTo(new Span<byte>(p, (int)size));
            SDL_UnmapGPUTransferBuffer(gpu.Handle, atlasTransfer);
            var copy = SDL_BeginGPUCopyPass(cmd);
            var srcInfo = new SDL_GPUTextureTransferInfo { transfer_buffer = atlasTransfer, offset = 0, pixels_per_row = (uint)a.Size, rows_per_layer = (uint)rows };
            var dst = new SDL_GPUTextureRegion { texture = atlasTex.Handle, x = 0, y = (uint)y0, w = (uint)a.Size, h = (uint)rows, d = 1 };
            SDL_UploadToGPUTexture(copy, &srcInfo, &dst, false);
            SDL_EndGPUCopyPass(copy);
            a.DirtyY0 = a.Size; a.DirtyY1 = 0;
        }

        public void Dispose()
        {
            gpu.WaitIdle();
            foreach (var p in pipelines.Values) p.Dispose();
            blurDownPipe?.Dispose(); blurUpPipe?.Dispose();
            vs.Dispose(); ps.Dispose(); blurVs.Dispose(); blurDown.Dispose(); blurUp.Dispose();
            shapeBuf?.Dispose(); clipBuf?.Dispose(); styleBuf?.Dispose(); white.Dispose(); atlasTex?.Dispose();
            foreach (var t in down) t?.Dispose();
            foreach (var t in upTex) t?.Dispose();
            if (atlasTransfer != null) SDL_ReleaseGPUTransferBuffer(gpu.Handle, atlasTransfer);
            if (linear != null) SDL_ReleaseGPUSampler(gpu.Handle, linear);
            for (int i = 0; i < samplers.Length; i++) if (samplers[i] != IntPtr.Zero) SDL_ReleaseGPUSampler(gpu.Handle, (SDL_GPUSampler*)samplers[i]);
        }
    }
}
