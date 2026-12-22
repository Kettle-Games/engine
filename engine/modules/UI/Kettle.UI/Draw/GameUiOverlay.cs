#nullable disable
using System.Numerics;
using Kettle.Render;

namespace Kettle.GameUI
{
    /// <summary>Draws a <see cref="UiCanvas"/> over the renderer's picture with one shader (gameui.hlsl). Every shape is
    /// an instance of a quad read from a storage buffer; one draw per run of shapes sharing an image texture.
    /// Shapes, clips, styles and new glyph rows are streamed in <see cref="Upload"/>; nothing is allocated per frame
    /// once the buffers have grown to the canvas' size. Glass shows the renderer's blurred picture (<see cref="IBackdropOverlay"/>),
    /// asked for only while glass is on the canvas; without one it shows its tint over grey.</summary>
    public sealed class GameUiOverlay : IBackdropOverlay, IDisposable
    {
        readonly GpuDevice device;
        readonly GpuPipeline pipeline;
        readonly GpuSampler[] samplers = new GpuSampler[6];
        readonly GpuTexture white, grey;
        GpuBuffer shapeBuf, clipBuf, styleBuf;
        GpuTexture atlasTex;
        GpuTexture backdrop;
        GpuSampler backdropSampler;

        /// <summary>The canvas drawn each frame (null: nothing).</summary>
        public UiCanvas Canvas;
        /// <summary>The text engine whose glyph atlas the canvas' text reads (null: no text).</summary>
        public UiTextEngine Text;
        /// <summary>Drawn after this overlay (another layer: the editor's shells, a debug overlay).</summary>
        public IOverlay Next;

        /// <summary>Of the last frame: draws issued and shapes drawn.</summary>
        public int DrawCalls { get; private set; }
        public int Instances { get; private set; }

        /// <summary>Glass is on the canvas this frame: the renderer makes its blurred backdrop.</summary>
        public bool WantsBackdrop => Canvas is { FirstGlass: >= 0 };

        /// <summary>The renderer's blurred picture for this frame's glass (only until the frame's draw).</summary>
        public void SetBackdrop(GpuTexture blurred, GpuSampler sampler) { backdrop = blurred; backdropSampler = sampler; }

        public GameUiOverlay(GpuDevice device, Func<string, ShaderStage, byte[]> shaders, UiTextEngine text = null, UiCanvas canvas = null)
        {
            this.device = device; Text = text; Canvas = canvas;
            using (var vs = device.CreateShader(shaders("gameui", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1, storageBuffers: 1))
            using (var ps = device.CreateShader(shaders("gameui", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 3, uniformBuffers: 1, storageBuffers: 3))
                pipeline = device.CreatePipeline(new PipelineDesc
                {
                    Name = "gameui", Vertex = vs, Fragment = ps,
                    Color = GpuFormat.Rgba8Srgb, Blend = Kettle.Platform.BlendMode.Premultiplied, Cull = CullMode.None,
                });
            white = device.CreateTexture(1, 1, GpuFormat.Rgba8, stackalloc byte[] { 255, 255, 255, 255 }, "gameui white");
            grey = device.CreateTexture(1, 1, GpuFormat.Rgba8, stackalloc byte[] { 46, 46, 46, 255 }, "gameui glass backdrop");
            Grow(1024, 64, 8);
        }

        void Grow(int shapes, int clips, int styles)
        {
            static GpuBuffer Make(GpuDevice d, GpuBuffer had, int count, int stride, string name)
            {
                if (had != null && had.Size >= count * stride) return had;
                int n = Math.Max(count, (had?.Size ?? 0) / stride * 2);
                if (had != null) { d.WaitIdle(); had.Dispose(); }
                return d.CreateBuffer(BufferUsage.Storage, n * stride, name);
            }
            shapeBuf = Make(device, shapeBuf, shapes, ShapeData.Size, "gameui shapes");
            clipBuf = Make(device, clipBuf, clips, ClipData.Size, "gameui clips");
            styleBuf = Make(device, styleBuf, styles, UiSdfStyle.Size, "gameui sdf styles");
        }

        public void Upload(GpuFrame frame)
        {
            FreeDestroyed();
            var c = Canvas;
            if (c != null && c.Count > 0)
            {
                Grow(c.Count, Math.Max(1, c.ClipCount), Math.Max(1, c.SdfStyleCount));
                frame.Upload<ShapeData>(shapeBuf, new ReadOnlySpan<ShapeData>(c.Shapes, 0, c.Count));
                if (c.ClipCount > 0) frame.Upload<ClipData>(clipBuf, new ReadOnlySpan<ClipData>(c.Clips, 0, c.ClipCount));
                if (c.SdfStyleCount > 0) frame.Upload<UiSdfStyle>(styleBuf, new ReadOnlySpan<UiSdfStyle>(c.SdfStyles, 0, c.SdfStyleCount));
                UploadAtlas(frame);
            }
            Next?.Upload(frame);
        }

        void UploadAtlas(GpuFrame frame)
        {
            if (Text == null) return;
            var a = Text.Atlas;
            if (atlasTex == null || atlasTex.Width != a.Size)
            {
                if (atlasTex != null) { device.WaitIdle(); atlasTex.Dispose(); }
                atlasTex = device.CreateTexture(a.Size, a.Size, GpuFormat.Rgba8, a.Pixels, "gameui glyphs");
                a.Texture = atlasTex;
                a.DirtyY0 = a.Size; a.DirtyY1 = 0;
                return;
            }
            if (a.DirtyY1 <= a.DirtyY0) return;
            int y0 = a.DirtyY0, rows = a.DirtyY1 - a.DirtyY0;
            frame.UploadRows(atlasTex, new ReadOnlySpan<byte>(a.Pixels, y0 * a.Size * 4, rows * a.Size * 4), y0, rows);
            a.DirtyY0 = a.Size; a.DirtyY1 = 0;
        }

        struct VertexUniforms { public Matrix4x4 ViewProj; public uint Base, P0, P1, P2; }
        struct PixelUniforms { public Vector2 TargetSize, AtlasSize; public Vector4 GlassUnder; }

        static Matrix4x4 Ortho(float w, float h) => new(
            2f / w, 0, 0, 0,
            0, -2f / h, 0, 0,
            0, 0, 1, 0,
            -1, 1, 0, 1);

        public void Draw(GpuPass pass, int width, int height)
        {
            DrawCalls = 0; Instances = 0;
            var c = Canvas;
            if (c != null && c.Count > 0)
            {
                Instances = c.Count;
                var atlas = atlasTex ?? white;
                pass.Bind(pipeline);
                pass.BindVertexStorage(0, shapeBuf);
                pass.BindFragmentStorage(0, shapeBuf);
                pass.BindFragmentStorage(1, clipBuf);
                pass.BindFragmentStorage(2, styleBuf);
                pass.BindFragmentTexture(0, atlas, Sampler(UiSampler.LinearClamp));
                if (backdrop != null) pass.BindFragmentTexture(1, backdrop, backdropSampler);
                else pass.BindFragmentTexture(1, grey, Sampler(UiSampler.LinearClamp));
                pass.BindFragmentTexture(2, white, Sampler(UiSampler.LinearClamp));
                pass.FragmentUniforms(0, new PixelUniforms { TargetSize = new Vector2(width, height), AtlasSize = new Vector2(atlas.Width, atlas.Height), GlassUnder = c.GlassUnderlay });
                var proj = Ortho(c.Width > 0 ? c.Width : width, c.Height > 0 ? c.Height : height);

                // an image shape needs its texture; other shapes don't care, so they join whatever run they're in
                var textures = c.Textures;
                var smp = c.Samplers;
                GpuTexture bound = null;
                var boundSmp = UiSampler.LinearClamp;
                int runStart = 0;
                for (int i = 0; i < c.Count; i++)
                {
                    var t = textures[i];
                    if (t == null || (t == bound && smp[i] == boundSmp)) continue;
                    if (bound != null) { Run(pass, proj, runStart, i); runStart = i; }
                    bound = t; boundSmp = smp[i];
                    pass.BindFragmentTexture(2, t, Sampler(boundSmp));
                }
                Run(pass, proj, runStart, c.Count);
            }
            backdrop = null;   // the renderer's for this frame only
            Next?.Draw(pass, width, height);
        }

        void Run(GpuPass pass, in Matrix4x4 proj, int from, int to)
        {
            if (to <= from) return;
            pass.VertexUniforms(0, new VertexUniforms { ViewProj = proj, Base = (uint)from });
            pass.DrawInstanced(6, to - from);
            DrawCalls++;
        }

        GpuSampler Sampler(UiSampler s)
        {
            ref var p = ref samplers[(int)s];
            if (p == null)
            {
                bool point = s >= UiSampler.PointClamp;
                int wrap = (int)s % 3;   // 0 clamp, 1 repeat, 2 mirror
                p = device.CreateSampler(linear: !point, clamp: wrap == 0, mirror: wrap == 2);
            }
            return p;
        }

        // the overlay's own GPU copies of textures (not Texture2D.gpu: that slot is the renderer's, whose copy may be in
        // another format, and freed when the renderer is)
        readonly Dictionary<Texture2D, (GpuTexture tex, int version)> made = new();

        /// <summary>A Texture2D's GPU texture: made the first time, and again after its <see cref="Texture2D.Apply"/>.
        /// Rows are flipped (Unity's row 0 is the bottom) and the values read as sRGB.</summary>
        public GpuTexture Resolve(Texture2D t)
        {
            if (t == null || t.destroyed) return null;
            if (made.TryGetValue(t, out var had))
            {
                if (had.version == t.version) return had.tex;
                device.WaitIdle();
                had.tex.Dispose();
            }
            int w = t.width, h = t.height, row = w * 4;
            var flipped = new byte[row * h];
            var src = t.Pixels;
            for (int y = 0; y < h; y++) src.Slice(y * row, row).CopyTo(flipped.AsSpan((h - 1 - y) * row, row));
            var tex = device.CreateTexture(w, h, GpuFormat.Rgba8Srgb, flipped, string.IsNullOrEmpty(t.name) ? "Texture2D" : t.name);
            made[t] = (tex, t.version);
            return tex;
        }

        /// <summary>How many textures the overlay holds GPU copies of.</summary>
        public int TextureCopies => made.Count;

        int destroyedSeen;
        readonly List<Texture2D> freeing = new();

        /// <summary>Frees the copies of textures the game destroyed: looked for only when one was (nothing a frame
        /// otherwise).</summary>
        void FreeDestroyed()
        {
            int n = Texture2D.DestroyedCount;
            if (n == destroyedSeen) return;
            destroyedSeen = n;
            foreach (var t in made.Keys) if (t.destroyed) freeing.Add(t);
            if (freeing.Count == 0) return;
            device.WaitIdle();   // the last frame may still read them
            foreach (var t in freeing) { made[t].tex.Dispose(); made.Remove(t); }
            freeing.Clear();
        }

        public void Dispose()
        {
            device.WaitIdle();
            foreach (var (tex, _) in made.Values) tex.Dispose();
            made.Clear();
            pipeline.Dispose();
            foreach (var s in samplers) s?.Dispose();
            white.Dispose(); grey.Dispose(); atlasTex?.Dispose();
            shapeBuf?.Dispose(); clipBuf?.Dispose(); styleBuf?.Dispose();
            if (Text != null && Text.Atlas.Texture == atlasTex) Text.Atlas.Texture = null;
        }
    }
}
