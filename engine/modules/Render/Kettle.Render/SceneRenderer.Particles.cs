using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>One camera-facing square: a particle as the renderer draws it. Colour is sRGB, size the full width in
/// metres, rotation in radians.</summary>
public struct Billboard
{
    public Vector3 position;
    public float size, rotation;
    public Color color;
}

// Billboards (particles): every system's squares built facing the camera into one vertex buffer each frame, drawn
// unlit, textured and alpha-blended after the scene's see-through surfaces, systems far to near.
public sealed partial class SceneRenderer
{
    [StructLayout(LayoutKind.Sequential)]
    struct ParticleVertex
    {
        public Vector3 Position;
        public Vector2 UV;
        public Vector4 Color;   // linear
        public const int Stride = 36;
    }

    struct BillboardBatch
    {
        public int First, Count;
        public GpuTexture Texture;
        public float Distance;
        public bool Facing;   // horizontal billboards
        public int Order;     // the renderer's sorting order: lower draws first
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ParticleFog
    {
        public Vector4 CameraPosition, FogColor, FogParams;
    }

    GpuPipeline particlePipeline;
    GpuBuffer particleVertices, particleIndices;
    GpuTexture whiteTexture;
    int particleCapacity;   // quads the buffers hold
    ParticleVertex[] particleData = new ParticleVertex[4 * 256];
    int particleQuads;
    BillboardBatch[] batches = new BillboardBatch[16];
    int batchCount;
    Vector3 viewRight = Vector3.UnitX, viewUp = Vector3.UnitY, viewEye;
    Matrix4x4 particleViewProjection;
    readonly List<GpuTexture> madeTextures = new();
    readonly List<Texture2D> madeFor = new();   // the script textures they were made for (same order)
    int destroyedSeen = Texture2D.DestroyedCount;   // DestroyedCount when the caches were last swept

    /// <summary>Billboards drawn last frame (for checks).</summary>
    public int BillboardsDrawn { get; private set; }

    void CreateParticles()
    {
        using var vs = Device.CreateShader(Shaders("particles", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain", uniformBuffers: 1);
        using var ps = Device.CreateShader(Shaders("particles", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1, uniformBuffers: 1);
        particlePipeline = Pipeline(new PipelineDesc
        {
            Name = "particles", Vertex = vs, Fragment = ps,
            Attributes = new[] { new VertexAttribute(0, VertexFormat.Float3, 0), new VertexAttribute(1, VertexFormat.Float2, 12), new VertexAttribute(2, VertexFormat.Float4, 20) },
            Stride = ParticleVertex.Stride, Color = GpuFormat.Rgba16F,
            HasDepth = true, DepthTest = DepthTest.LessEqual, DepthWrite = false, Cull = CullMode.None, Blend = Platform.BlendMode.Alpha,
        });
        whiteTexture = Device.CreateTexture(1, 1, GpuFormat.Rgba8Srgb, new byte[] { 255, 255, 255, 255 }, "white");
    }

    /// <summary>Draws <paramref name="items"/> this frame as squares facing the camera (or lying flat, facing up),
    /// with <paramref name="texture"/> (white if null) times each one's colour. Call from <see cref="IFacesView.Draw"/>.
    /// Allocates only when the frame holds more billboards than ever before.</summary>
    public void DrawBillboards(ReadOnlySpan<Billboard> items, Texture2D texture, bool horizontal = false, int sortingOrder = 0)
    {
        if (items.Length == 0) return;
        int need = (particleQuads + items.Length) * 4;
        if (need > particleData.Length) Array.Resize(ref particleData, Math.Max(need, particleData.Length * 2));
        if (batchCount == batches.Length) Array.Resize(ref batches, batches.Length * 2);
        var right = horizontal ? Vector3.UnitX : viewRight;
        var up = horizontal ? Vector3.UnitZ : viewUp;
        var centre = Vector3.Zero;
        int v = particleQuads * 4;
        foreach (ref readonly var b in items)
        {
            float h = b.size * 0.5f, c = MathF.Cos(b.rotation) * h, s = MathF.Sin(b.rotation) * h;
            var rx = right * c + up * s;    // the square's half axes, turned
            var ry = up * c - right * s;
            var col = new Vector4(Linear(b.color), b.color.a);
            particleData[v++] = new ParticleVertex { Position = b.position - rx - ry, UV = new(0, 1), Color = col };
            particleData[v++] = new ParticleVertex { Position = b.position + rx - ry, UV = new(1, 1), Color = col };
            particleData[v++] = new ParticleVertex { Position = b.position + rx + ry, UV = new(1, 0), Color = col };
            particleData[v++] = new ParticleVertex { Position = b.position - rx + ry, UV = new(0, 0), Color = col };
            centre += b.position;
        }
        centre /= items.Length;
        batches[batchCount++] = new BillboardBatch
        {
            First = particleQuads, Count = items.Length, Texture = ResolveTexture(texture), Distance = Vector3.DistanceSquared(centre, viewEye), Facing = horizontal,
            Order = sortingOrder,
        };
        particleQuads += items.Length;
    }

    /// <summary>Draws one textured quad this frame, unlit and alpha-blended with the billboards (a sprite): its centre
    /// and half axes in the world, the texture's region (0–1, v down) and an sRGB colour. It is sorted far to near by
    /// <paramref name="sortFrom"/> (its centre if null): quads given the same point keep the order they were drawn in
    /// (a world-space canvas's graphics). Call from <see cref="IFacesView.Draw"/>.</summary>
    public void DrawQuad(Vector3 centre, Vector3 halfRight, Vector3 halfUp, Vector2 uvMin, Vector2 uvMax, Color color, Texture2D texture, int sortingOrder, Vector3? sortFrom = null)
    {
        int need = (particleQuads + 1) * 4;
        if (need > particleData.Length) Array.Resize(ref particleData, Math.Max(need, particleData.Length * 2));
        if (batchCount == batches.Length) Array.Resize(ref batches, batches.Length * 2);
        var col = new Vector4(Linear(color), color.a);
        int v = particleQuads * 4;
        particleData[v++] = new ParticleVertex { Position = centre - halfRight - halfUp, UV = new(uvMin.X, uvMax.Y), Color = col };
        particleData[v++] = new ParticleVertex { Position = centre + halfRight - halfUp, UV = new(uvMax.X, uvMax.Y), Color = col };
        particleData[v++] = new ParticleVertex { Position = centre + halfRight + halfUp, UV = new(uvMax.X, uvMin.Y), Color = col };
        particleData[v++] = new ParticleVertex { Position = centre - halfRight + halfUp, UV = new(uvMin.X, uvMin.Y), Color = col };
        batches[batchCount++] = new BillboardBatch
        {
            First = particleQuads, Count = 1, Texture = ResolveTexture(texture), Distance = Vector3.DistanceSquared(sortFrom ?? centre, viewEye), Order = sortingOrder,
        };
        particleQuads++;
    }

    /// <summary>A script's Texture2D on the GPU: made the first time, and again after its Apply. Rows are flipped
    /// (Unity's row 0 is the bottom) and read as sRGB, as the game UI does.</summary>
    GpuTexture ResolveTexture(Texture2D t)
    {
        if (t == null || t.destroyed) return whiteTexture;   // destroyed: as Unity's missing texture, never uploaded again
        // only a texture this renderer made (another renderer, or the UI, may have cached its own there)
        if (t.gpu is GpuTexture g && t.gpuVersion == t.version && madeTextures.Contains(g)) return g;
        // only some rows changed (a brush painting it): just those go, with the frame's uploads
        if (t.gpu is GpuTexture had && had.Width == t.width && had.Height == t.height && t.ChangedRegion(t.gpuVersion, out int x0, out int y0, out int x1, out int y1)
            && madeTextures.Contains(had))
        {
            rowUploads.Add((had, t, x0, y0, x1, y1, true));
            t.gpuVersion = t.version;
            return had;
        }
        using var _ = textureZone.Begin();
        int was = t.gpu is GpuTexture old ? madeTextures.IndexOf(old) : -1;
        int w = t.width, h = t.height, row = w * 4;
        var flipped = System.Buffers.ArrayPool<byte>.Shared.Rent(row * h);   // not a new 16 MB array for Bards' ground
        var src = t.Pixels;
        for (int y = 0; y < h; y++) src.Slice(y * row, row).CopyTo(flipped.AsSpan((h - 1 - y) * row, row));
        GpuTexture tex;
        try { tex = Device.CreateTexture(w, h, GpuFormat.Rgba8Srgb, flipped.AsSpan(0, row * h), string.IsNullOrEmpty(t.name) ? "Texture2D" : t.name); }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(flipped); }
        if (was >= 0)   // what this frame gathered with it draws it once more
        {
            grassGrounds.Remove(madeTextures[was]);
            Retire(madeTextures[was]); madeTextures.RemoveAt(was); madeFor.RemoveAt(was);
        }
        madeTextures.Add(tex); madeFor.Add(t);
        t.gpu = tex; t.gpuVersion = t.version;
        return tex;
    }

    /// <summary>Frees this renderer's GPU copies of destroyed Texture2Ds (Object.Destroy). Looked for only when
    /// <see cref="Texture2D.DestroyedCount"/> has moved, so a frame normally costs one read.</summary>
    void SweepDestroyedTextures()
    {
        int n = Texture2D.DestroyedCount;
        if (n == destroyedSeen) return;
        destroyedSeen = n;
        for (int i = madeFor.Count - 1; i >= 0; i--)
        {
            var t = madeFor[i];
            if (!t.destroyed) continue;
            var tex = madeTextures[i];
            grassGrounds.Remove(tex);   // the material made round it goes too
            if (ReferenceEquals(t.gpu, tex)) { t.gpu = null; t.gpuVersion = -1; }
            Retire(tex);
            madeTextures.RemoveAt(i); madeFor.RemoveAt(i);
        }
        foreach (var (t, had) in linearTextures)
            if (t.destroyed) { Retire(had.tex); linearTextures.Remove(t); }   // removing while enumerating is allowed
    }

    void BeginBillboards(in Matrix4x4 view, in Matrix4x4 drawViewProjection, Vector3 eye)
    {
        particleQuads = 0; batchCount = 0;
        // the camera's right and up in the world: the view matrix's first two columns
        viewRight = Vector3.Normalize(new Vector3(view.M11, view.M21, view.M31));
        viewUp = Vector3.Normalize(new Vector3(view.M12, view.M22, view.M32));
        viewEye = eye;
        particleViewProjection = drawViewProjection;
    }

    void UploadParticles(GpuFrame frame)
    {
        BillboardsDrawn = particleQuads;
        if (particleQuads == 0) return;
        if (particleQuads > particleCapacity)
        {
            particleCapacity = 0;   // until both are made and filled
            int capacity = Math.Max(256, particleQuads * 3 / 2);
            Replace(ref particleVertices, BufferUsage.Vertex, capacity * 4 * ParticleVertex.Stride, "particles");
            Replace(ref particleIndices, BufferUsage.Index, capacity * 6 * 4, "particle quads");
            var idx = new uint[capacity * 6];
            for (int q = 0, i = 0; q < capacity; q++, i += 6)
            {
                uint b = (uint)q * 4;
                idx[i] = b; idx[i + 1] = b + 1; idx[i + 2] = b + 2; idx[i + 3] = b; idx[i + 4] = b + 2; idx[i + 5] = b + 3;
            }
            particleIndices.UploadNow<uint>(idx);
            particleCapacity = capacity;
        }
        frame.Upload<ParticleVertex>(particleVertices, particleData.AsSpan(0, particleQuads * 4));
        // by sorting order, then far to near (few systems: insertion sort)
        for (int i = 1; i < batchCount; i++)
        {
            var b = batches[i];
            int j = i - 1;
            while (j >= 0 && (batches[j].Order > b.Order || batches[j].Order == b.Order && batches[j].Distance < b.Distance)) { batches[j + 1] = batches[j]; j--; }
            batches[j + 1] = b;
        }
    }

    void DrawParticles(GpuPass pass)
    {
        if (particleQuads == 0) return;
        pass.Bind(particlePipeline);
        pass.VertexUniforms(0, particleViewProjection);
        pass.FragmentUniforms(0, new ParticleFog { CameraPosition = frameData.CameraPosition, FogColor = frameData.FogColor, FogParams = frameData.FogParams });
        pass.BindVertices(particleVertices);
        pass.BindIndices(particleIndices);
        GpuTexture bound = null;
        for (int i = 0; i < batchCount; i++)
        {
            ref var b = ref batches[i];
            if (!ReferenceEquals(b.Texture, bound)) { pass.BindFragmentTexture(0, b.Texture, linear); bound = b.Texture; }
            pass.DrawIndexed(b.Count * 6, b.First * 6);
        }
    }

    void DisposeParticles()
    {
        Release(particlePipeline);
        particleVertices?.Dispose(); particleIndices?.Dispose();
        whiteTexture?.Dispose();
        // let go of the script textures' handles to what is freed here, so nothing else draws with them
        for (int i = 0; i < madeTextures.Count; i++)
        {
            if (ReferenceEquals(madeFor[i].gpu, madeTextures[i])) { madeFor[i].gpu = null; madeFor[i].gpuVersion = -1; }
            madeTextures[i].Dispose();
        }
        madeTextures.Clear(); madeFor.Clear();
    }
}
