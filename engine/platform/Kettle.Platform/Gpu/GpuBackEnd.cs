using SDL;

namespace Kettle.Platform;

/// <summary>
/// The work behind the GPU classes, one per device: SDL3 GPU (<see cref="SdlGpu"/>, the default everywhere) or, for
/// the ultra tier, a direct back end in its own assembly. The public classes keep the API and the checks; the handles
/// they hold (<c>Native</c>) are the back end's own. The window stays SDL's whichever back end draws into it.
/// </summary>
internal abstract unsafe class GpuBackEnd
{
    public string Driver, Adapter;
    public ShaderBytecode Bytecode;

    // ---- the device ----
    public abstract void Claim(SDL_Window* window);
    public abstract bool SupportsFormat(GpuFormat format);
    public abstract bool SupportsOutput(SDL_Window* window, DisplayOutput output);
    public abstract bool SetOutput(SDL_Window* window, DisplayOutput output);
    public abstract void SetVSync(SDL_Window* window, bool on);
    public abstract void WaitIdle();
    /// <summary>Waits for the GPU and lets go of the window (before it is destroyed).</summary>
    public abstract void Release(SDL_Window* window);
    public abstract void Dispose();
    public abstract bool Alive { get; }

    // ---- resources (load time) ----
    public abstract void Create(GpuTexture t, bool sampled, bool target);
    /// <summary>Fills one level now and waits.</summary>
    public abstract void UploadNow(GpuTexture t, ReadOnlySpan<byte> pixels, int level);
    public abstract void Release(GpuTexture t);
    public abstract void Create(GpuBuffer b, BufferUsage usage, string name);
    public abstract void UploadNow(GpuBuffer b, ReadOnlySpan<byte> data);
    public abstract void Release(GpuBuffer b);
    public abstract nint CreateShader(byte[] code, ShaderStage stage, string entry, int samplers, int uniformBuffers, int storageBuffers);
    public abstract void ReleaseShader(nint shader);
    public abstract nint CreateSampler(bool linear, bool clamp, bool mirror, bool compare, int anisotropy);
    public abstract void ReleaseSampler(nint sampler);
    public abstract nint CreatePipeline(in PipelineDesc desc);
    public abstract void ReleasePipeline(nint pipeline);

    // ---- frames ----
    public abstract void BeginFrame();
    /// <summary>Copies <paramref name="present"/> to the window (if any) and submits; the fence when asked for one.</summary>
    public abstract nint EndFrame(SDL_Window* window, GpuTexture present, bool fence);
    public abstract void EndFrameAndRead(GpuTexture target, Span<byte> into);
    public abstract void SubmitAndWait();
    /// <summary>Ends a frame that threw: closes its pass if one is open, submits what was recorded without showing it,
    /// and leaves no command buffer behind. Does nothing if the frame was submitted already; never throws.</summary>
    public abstract void Abandon(bool inPass);
    /// <summary>Streams bytes into a buffer at <paramref name="offset"/>; <paramref name="whole"/> may cycle it.</summary>
    public abstract void Upload(GpuBuffer b, ReadOnlySpan<byte> data, int offset, bool whole);
    /// <summary>Pixels [x, x + w) of rows [y, y + rows), tightly packed in <paramref name="pixels"/>.</summary>
    public abstract void UploadRegion(GpuTexture t, ReadOnlySpan<byte> pixels, int x, int y, int w, int rows);
    public abstract void BeginPass(in ColorTarget color, in DepthTarget depth);
    public abstract void EndPass();

    // ---- in a pass ----
    public abstract void Bind(GpuPipeline p);
    public abstract void BindVertices(GpuBuffer b);
    public abstract void BindIndices(GpuBuffer b);
    public abstract void BindFragmentTexture(int slot, GpuTexture t, GpuSampler s);
    public abstract void BindVertexStorage(int slot, GpuBuffer b);
    public abstract void BindFragmentStorage(int slot, GpuBuffer b);
    public abstract void Uniforms(bool vertex, int slot, void* data, int size);
    public abstract void Scissor(int x, int y, int width, int height);
    public abstract void Viewport(int x, int y, int width, int height);
    public abstract void DrawIndexed(int indices, int instances, int firstIndex);
    public abstract void Draw(int vertices, int instances, int firstVertex);

    // ---- reading frames back (GpuReadback) ----
    public abstract nint CreateDownload(int bytes);
    public abstract void ReleaseDownload(nint buffer);
    /// <summary>Records a copy of <paramref name="source"/> into a download buffer in this frame.</summary>
    public abstract void CopyToDownload(GpuTexture source, nint buffer);
    /// <summary>Whether the fence has signalled (waiting for it with <paramref name="wait"/>).</summary>
    public abstract bool FenceDone(nint fence, bool wait);
    public abstract void ReleaseFence(nint fence);
    public abstract void ReadDownload(nint buffer, Span<byte> into);
}
