using System.Runtime.InteropServices;
using System.Text;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

/// <summary>
/// The default back end: SDL3 GPU (Vulkan on Linux and Steam Deck, Direct3D 12 on Windows, Metal on Apple). Headless
/// Linux without a display still gets Vulkan through SDL's offscreen video driver (lavapipe on a CPU-only machine).
/// </summary>
internal sealed unsafe class SdlGpu : GpuBackEnd
{
    internal SDL_GPUDevice* Device;
    SDL_GPUCommandBuffer* cmd;
    SDL_GPURenderPass* pass;
    SDL_GPUTransferBuffer* readBuffer;
    uint readSize;
    IntPtr d3d12;   // SDL's own device, borrowed to ask whether it was removed (0: not Direct3D 12)

    /// <param name="xr">Ask SDL to create the device for OpenXR (it creates the instance and picks the adapter the
    /// headset is on); the instance and system come back in it. Null: no XR.</param>
    public SdlGpu(string driver, Xr.XrDeviceRequest xr)
    {
        Bytecode = driver switch { "direct3d12" => ShaderBytecode.Dxil, "metal" => ShaderBytecode.Msl, _ => ShaderBytecode.Spirv };
        bool debug = Environment.GetEnvironmentVariable("KETTLE_GPU_DEBUG") == "1";
        var format = ShaderFormat(Bytecode);
        Device = xr == null ? SDL_CreateGPUDevice(format, debug, driver) : CreateForXr(format, debug, driver, xr);
        if (Device == null) throw new InvalidOperationException($"no GPU device ({driver}): {SDL_GetError()}");
        Driver = SDL_GetGPUDeviceDriver(Device);
        if (Driver == "direct3d12") d3d12 = D3D12Removal.Borrow();
        var props = SDL_GetGPUDeviceProperties(Device);
        string name = SDL_GetStringProperty(props, SDL_PROP_GPU_DEVICE_NAME_STRING, null);
        string version = SDL_GetStringProperty(props, SDL_PROP_GPU_DEVICE_DRIVER_VERSION_STRING, null);
        Adapter = name == null ? "unknown adapter" : version == null ? name : $"{name}, driver {version}";
    }

    static SDL_GPUShaderFormat ShaderFormat(ShaderBytecode b) => b switch
    {
        ShaderBytecode.Dxil => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL,
        ShaderBytecode.Msl => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL,
        _ => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV,
    };

    static SDL_GPUDevice* CreateForXr(SDL_GPUShaderFormat format, bool debug, string driver, Xr.XrDeviceRequest xr)
    {
        var props = SDL_CreateProperties();
        var outs = (ulong*)NativeMemory.AllocZeroed(2 * sizeof(ulong));
        try
        {
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_DEBUGMODE_BOOLEAN, debug);
            SDL_SetStringProperty(props, SDL_PROP_GPU_DEVICE_CREATE_NAME_STRING, driver);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_SPIRV_BOOLEAN, format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_DXIL_BOOLEAN, format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL);
            SDL_SetBooleanProperty(props, SDL_PROP_GPU_DEVICE_CREATE_SHADERS_MSL_BOOLEAN, format == SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL);
            Xr.XrSession.SetDeviceProperties(props, outs, xr);
            var device = SDL_CreateGPUDeviceWithProperties(props);
            xr.Instance = outs[0]; xr.SystemId = outs[1];
            return device;
        }
        finally { NativeMemory.Free(outs); SDL_DestroyProperties(props); }
    }

    // ---- the device ----

    public override bool Alive => Device != null;

    public override void Claim(SDL_Window* window)
    {
        if (!SDL_ClaimWindowForGPUDevice(Device, window)) throw new InvalidOperationException("SDL_ClaimWindowForGPUDevice: " + SDL_GetError());
        SDL_SetGPUSwapchainParameters(Device, window, SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC);
    }

    public override bool SupportsFormat(GpuFormat format) => Device != null && SDL_GPUTextureSupportsFormat(Device, Native(format),
        SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER);

    static SDL_GPUSwapchainComposition Composition(DisplayOutput o) => o switch
    {
        DisplayOutput.Hdr10 => SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_HDR10_ST2084,
        DisplayOutput.ScRgb => SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_HDR_EXTENDED_LINEAR,
        _ => SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR,
    };

    public override bool SupportsOutput(SDL_Window* window, DisplayOutput o) => SDL_WindowSupportsGPUSwapchainComposition(Device, window, Composition(o));

    public override bool SetOutput(SDL_Window* window, DisplayOutput o)
    {
        SDL_WaitForGPUIdle(Device);
        return SDL_SetGPUSwapchainParameters(Device, window, Composition(o), SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC);
    }

    public override void SetVSync(SDL_Window* window, bool on)
    {
        var mode = on ? SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC
            : SDL_WindowSupportsGPUPresentMode(Device, window, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_IMMEDIATE) ? SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_IMMEDIATE
            : SDL_WindowSupportsGPUPresentMode(Device, window, SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_MAILBOX) ? SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_MAILBOX
            : SDL_GPUPresentMode.SDL_GPU_PRESENTMODE_VSYNC;
        SDL_SetGPUSwapchainParameters(Device, window, SDL_GPUSwapchainComposition.SDL_GPU_SWAPCHAINCOMPOSITION_SDR, mode);
    }

    public override void WaitIdle() => SDL_WaitForGPUIdle(Device);

    public override void Release(SDL_Window* window)
    {
        SDL_WaitForGPUIdle(Device);
        if (readBuffer != null) { SDL_ReleaseGPUTransferBuffer(Device, readBuffer); readBuffer = null; readSize = 0; }
        if (window != null) SDL_ReleaseWindowFromGPUDevice(Device, window);
    }

    public override void Dispose()
    {
        d3d12 = 0;
        if (Device != null) SDL_DestroyGPUDevice(Device);
        Device = null;
    }

    /// <summary>Maps a transfer buffer. A lost device (D3D12's "device removed", a GPU reset) maps nothing: that
    /// throws, naming it, instead of an access violation in the copy that follows.</summary>
    void* Map(SDL_GPUTransferBuffer* buffer, bool cycle)
    {
        void* p = (void*)SDL_MapGPUTransferBuffer(Device, buffer, cycle);
        if (p == null) throw Removed("a transfer buffer couldn't be mapped");
        return p;
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static InvalidOperationException Removed(string what) => new($"GPU device removed: {what} ({SDL_GetError()})");

    /// <summary>Before recording: SDL would write uniforms through a null pointer on a removed device.</summary>
    void CheckRemoved()
    {
        int why = D3D12Removal.Reason(d3d12);
        if (why != 0) ThrowRemoved(why);
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static void ThrowRemoved(int why) => throw new InvalidOperationException($"GPU device removed: {D3D12Removal.Name(why)} (the graphics driver was updated, reset or crashed, or the GPU was switched off)");

    void Wait(SDL_GPUFence* fence)
    {
        if (fence == null) throw Removed("the work couldn't be submitted");   // waiting for no fence reads a null pointer
        SDL_WaitForGPUFences(Device, true, &fence, 1);
        SDL_ReleaseGPUFence(Device, fence);
    }

    SDL_GPUTransferBuffer* CreateTransfer(SDL_GPUTransferBufferUsage usage, uint size)
    {
        var tci = new SDL_GPUTransferBufferCreateInfo { usage = usage, size = size };
        return SDL_CreateGPUTransferBuffer(Device, &tci);
    }

    /// <summary>A command buffer of its own, for work outside a frame (load time).</summary>
    SDL_GPUCommandBuffer* Acquire()
    {
        var c = SDL_AcquireGPUCommandBuffer(Device);
        if (c == null) throw Removed("no command buffer");
        return c;
    }

    static SDL_GPUTexture* Tex(GpuTexture t) => (SDL_GPUTexture*)t.Native;
    static SDL_GPUBuffer* Buf(GpuBuffer b) => (SDL_GPUBuffer*)b.Native;

    // ---- resources ----

    public override void Create(GpuTexture t, bool sampled, bool target)
    {
        SDL_GPUTextureUsageFlags usage = 0;
        if (target) usage = t.Format == GpuFormat.Depth32F ? SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET : SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET;
        if (sampled) usage |= SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
        var ci = new SDL_GPUTextureCreateInfo
        {
            type = SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, format = Native(t.Format), usage = usage,
            width = (uint)t.Width, height = (uint)t.Height, layer_count_or_depth = 1, num_levels = (uint)t.Levels,
            sample_count = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1,
        };
        t.Native = (nint)SDL_CreateGPUTexture(Device, &ci);
        if (t.Native == 0) throw new InvalidOperationException($"texture {t.Name}: {SDL_GetError()}");
    }

    public override void UploadNow(GpuTexture t, ReadOnlySpan<byte> pixels, int level)
    {
        int lw = Math.Max(1, t.Width >> level), lh = Math.Max(1, t.Height >> level);
        uint size = (uint)GpuTexture.LevelSize(t.Format, lw, lh);
        var transfer = CreateTransfer(SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size);
        if (transfer == null) throw Removed($"no transfer buffer for texture {t.Name}");
        try
        {
            void* p = Map(transfer, false);
            fixed (byte* src = pixels) System.Buffer.MemoryCopy(src, p, size, size);
            SDL_UnmapGPUTransferBuffer(Device, transfer);
            var c = Acquire();
            var copy = SDL_BeginGPUCopyPass(c);
            bool blocks = GpuTexture.IsCompressed(t.Format);
            var from = new SDL_GPUTextureTransferInfo { transfer_buffer = transfer, offset = 0, pixels_per_row = blocks ? 0u : (uint)lw, rows_per_layer = blocks ? 0u : (uint)lh };   // 0: tightly packed (block rows)
            var to = new SDL_GPUTextureRegion { texture = Tex(t), mip_level = (uint)level, w = (uint)lw, h = (uint)lh, d = 1 };
            SDL_UploadToGPUTexture(copy, &from, &to, false);
            SDL_EndGPUCopyPass(copy);
            Wait(SDL_SubmitGPUCommandBufferAndAcquireFence(c));
        }
        finally { SDL_ReleaseGPUTransferBuffer(Device, transfer); }
    }

    public override void Release(GpuTexture t)
    {
        if (Device == null) return;
        if (t.Native != 0) SDL_ReleaseGPUTexture(Device, Tex(t));
        if (t.Transfer != 0) SDL_ReleaseGPUTransferBuffer(Device, (SDL_GPUTransferBuffer*)t.Transfer);
    }

    public override void Create(GpuBuffer b, BufferUsage usage, string name)
    {
        SDL_GPUBufferUsageFlags u = 0;
        if ((usage & BufferUsage.Vertex) != 0) u |= SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX;
        if ((usage & BufferUsage.Index) != 0) u |= SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_INDEX;
        if ((usage & BufferUsage.Storage) != 0) u |= SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ;
        var ci = new SDL_GPUBufferCreateInfo { usage = u, size = (uint)b.Size };
        b.Native = (nint)SDL_CreateGPUBuffer(Device, &ci);
        if (b.Native == 0) throw new InvalidOperationException($"buffer {name}: {SDL_GetError()}");
        b.Transfer = (nint)CreateTransfer(SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, (uint)b.Size);
        if (b.Transfer != 0) return;
        var why = Removed($"no transfer buffer for buffer {name}");
        SDL_ReleaseGPUBuffer(Device, Buf(b));
        b.Native = 0;
        throw why;
    }

    public override void UploadNow(GpuBuffer b, ReadOnlySpan<byte> data)
    {
        var c = Acquire();
        try { Copy(c, b, data, 0, true); }
        catch { SDL_SubmitGPUCommandBuffer(c); throw; }
        Wait(SDL_SubmitGPUCommandBufferAndAcquireFence(c));
    }

    public override void Release(GpuBuffer b)
    {
        if (Device == null) return;
        if (b.Native != 0) SDL_ReleaseGPUBuffer(Device, Buf(b));
        if (b.Transfer != 0) SDL_ReleaseGPUTransferBuffer(Device, (SDL_GPUTransferBuffer*)b.Transfer);
    }

    public override nint CreateShader(byte[] code, ShaderStage stage, string entry, int samplers, int uniformBuffers, int storageBuffers)
    {
        var entryBytes = Encoding.UTF8.GetBytes(entry + "\0");
        SDL_GPUShader* shader;
        fixed (byte* c = code)
        fixed (byte* e = entryBytes)
        {
            var ci = new SDL_GPUShaderCreateInfo
            {
                code = c, code_size = (nuint)code.Length, entrypoint = e, format = ShaderFormat(Bytecode),
                stage = stage == ShaderStage.Vertex ? SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_VERTEX : SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_FRAGMENT,
                num_samplers = (uint)samplers, num_uniform_buffers = (uint)uniformBuffers, num_storage_buffers = (uint)storageBuffers,
            };
            shader = SDL_CreateGPUShader(Device, &ci);
        }
        if (shader == null) throw new InvalidOperationException($"shader {entry}: {SDL_GetError()}");
        return (nint)shader;
    }

    public override void ReleaseShader(nint shader) { if (Device != null) SDL_ReleaseGPUShader(Device, (SDL_GPUShader*)shader); }

    public override nint CreateSampler(bool linear, bool clamp, bool mirror, bool compare, int anisotropy)
    {
        var filter = linear ? SDL_GPUFilter.SDL_GPU_FILTER_LINEAR : SDL_GPUFilter.SDL_GPU_FILTER_NEAREST;
        var mode = clamp ? SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE
            : mirror ? SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_MIRRORED_REPEAT : SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_REPEAT;
        var ci = new SDL_GPUSamplerCreateInfo
        {
            min_filter = filter, mag_filter = filter, mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
            address_mode_u = mode, address_mode_v = mode, address_mode_w = mode,
            enable_anisotropy = anisotropy > 1, max_anisotropy = anisotropy > 1 ? anisotropy : 1,
            max_lod = 1000,
            // shadow maps: the sample is lit (1) where the reference depth is nearer than the stored one
            enable_compare = compare, compare_op = compare ? SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS_OR_EQUAL : SDL_GPUCompareOp.SDL_GPU_COMPAREOP_INVALID,
        };
        var sampler = SDL_CreateGPUSampler(Device, &ci);
        if (sampler == null) throw new InvalidOperationException("sampler: " + SDL_GetError());
        return (nint)sampler;
    }

    public override void ReleaseSampler(nint sampler) { if (Device != null) SDL_ReleaseGPUSampler(Device, (SDL_GPUSampler*)sampler); }

    static SDL_GPUColorTargetBlendState Blend(SDL_GPUBlendFactor src, SDL_GPUBlendFactor dst, SDL_GPUBlendFactor dstAlpha) => new()
    {
        enable_blend = true,
        src_color_blendfactor = src, dst_color_blendfactor = dst, color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
        src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, dst_alpha_blendfactor = dstAlpha, alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
    };

    public override nint CreatePipeline(in PipelineDesc d)
    {
        int n = d.Attributes?.Length ?? 0;
        var attrs = stackalloc SDL_GPUVertexAttribute[Math.Max(1, n)];
        for (int i = 0; i < n; i++)
        {
            var a = d.Attributes[i];
            attrs[i] = new SDL_GPUVertexAttribute
            {
                location = (uint)a.Location, buffer_slot = 0, offset = (uint)a.Offset,
                format = a.Format switch
                {
                    VertexFormat.Float2 => SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2,
                    VertexFormat.Float3 => SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT3,
                    _ => SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT4,
                },
            };
        }
        var buf = new SDL_GPUVertexBufferDescription { slot = 0, pitch = (uint)d.Stride, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX };
        const SDL_GPUBlendFactor one = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, oneMinusSrcAlpha = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA;
        var blend = d.Blend switch
        {
            BlendMode.Alpha => Blend(SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_SRC_ALPHA, oneMinusSrcAlpha, oneMinusSrcAlpha),
            BlendMode.Premultiplied => Blend(one, oneMinusSrcAlpha, oneMinusSrcAlpha),
            BlendMode.Additive => Blend(one, one, one),
            _ => default,
        };
        var color = new SDL_GPUColorTargetDescription { format = Native(d.Color), blend_state = blend };
        var ci = new SDL_GPUGraphicsPipelineCreateInfo
        {
            vertex_shader = (SDL_GPUShader*)d.Vertex.Native, fragment_shader = (SDL_GPUShader*)d.Fragment.Native,
            vertex_input_state = new SDL_GPUVertexInputState
            {
                vertex_attributes = attrs, num_vertex_attributes = (uint)n,
                vertex_buffer_descriptions = n > 0 ? &buf : null, num_vertex_buffers = n > 0 ? 1u : 0u,
            },
            primitive_type = SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_TRIANGLELIST,
            rasterizer_state = new SDL_GPURasterizerState
            {
                fill_mode = SDL_GPUFillMode.SDL_GPU_FILLMODE_FILL,
                cull_mode = d.Cull switch { CullMode.Back => SDL_GPUCullMode.SDL_GPU_CULLMODE_BACK, CullMode.Front => SDL_GPUCullMode.SDL_GPU_CULLMODE_FRONT, _ => SDL_GPUCullMode.SDL_GPU_CULLMODE_NONE },
                // left-handed, Unity's way: clockwise triangles face the camera
                front_face = SDL_GPUFrontFace.SDL_GPU_FRONTFACE_CLOCKWISE,
                enable_depth_clip = true,
                enable_depth_bias = d.DepthBias != 0 || d.SlopeBias != 0,
                depth_bias_constant_factor = d.DepthBias, depth_bias_slope_factor = d.SlopeBias,
            },
            multisample_state = new SDL_GPUMultisampleState { sample_count = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 },
            depth_stencil_state = new SDL_GPUDepthStencilState
            {
                enable_depth_test = d.HasDepth && d.DepthTest != DepthTest.Off,
                enable_depth_write = d.HasDepth && d.DepthWrite,
                compare_op = d.DepthTest switch
                {
                    DepthTest.Less => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS,
                    DepthTest.LessEqual => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS_OR_EQUAL,
                    _ => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_ALWAYS,
                },
            },
            target_info = new SDL_GPUGraphicsPipelineTargetInfo
            {
                color_target_descriptions = d.DepthOnly ? null : &color, num_color_targets = d.DepthOnly ? 0u : 1u,
                depth_stencil_format = d.HasDepth ? SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT : SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID,
                has_depth_stencil_target = d.HasDepth,
            },
        };
        var pipeline = SDL_CreateGPUGraphicsPipeline(Device, &ci);
        if (pipeline == null) throw new InvalidOperationException($"pipeline {d.Name}: {SDL_GetError()}");
        return (nint)pipeline;
    }

    public override void ReleasePipeline(nint pipeline) { if (Device != null) SDL_ReleaseGPUGraphicsPipeline(Device, (SDL_GPUGraphicsPipeline*)pipeline); }

    // ---- frames ----

    public override void BeginFrame()
    {
        CheckRemoved();
        cmd = SDL_AcquireGPUCommandBuffer(Device);
        if (cmd == null) throw new InvalidOperationException("SDL_AcquireGPUCommandBuffer: " + SDL_GetError());
    }

    public override nint EndFrame(SDL_Window* window, GpuTexture present, bool fence)
    {
        if (window != null && present != null)
        {
            SDL_GPUTexture* swap;
            uint sw, sh;
            if (SDL_WaitAndAcquireGPUSwapchainTexture(cmd, window, &swap, &sw, &sh) && swap != null)
            {
                var blit = new SDL_GPUBlitInfo();
                blit.source.texture = Tex(present); blit.source.w = (uint)present.Width; blit.source.h = (uint)present.Height;
                blit.destination.texture = swap; blit.destination.w = sw; blit.destination.h = sh;
                blit.load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE;
                blit.filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR;
                SDL_BlitGPUTexture(cmd, &blit);
            }
        }
        nint f = 0;
        if (fence) f = (nint)SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        else SDL_SubmitGPUCommandBuffer(cmd);
        cmd = null; pass = null;
        return f;
    }

    public override void EndFrameAndRead(GpuTexture target, Span<byte> into)
    {
        uint size = (uint)(target.Width * target.Height * GpuTexture.BytesPerPixel(target.Format));
        if (readSize != size)
        {
            if (readBuffer != null) SDL_ReleaseGPUTransferBuffer(Device, readBuffer);
            readBuffer = CreateTransfer(SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD, size);
            readSize = readBuffer == null ? 0 : size;
            if (readBuffer == null) throw Removed("no read-back buffer");
        }
        var tb = readBuffer;
        var copy = SDL_BeginGPUCopyPass(cmd);
        var src = new SDL_GPUTextureRegion { texture = Tex(target), w = (uint)target.Width, h = (uint)target.Height, d = 1 };
        var dst = new SDL_GPUTextureTransferInfo { transfer_buffer = tb };
        SDL_DownloadFromGPUTexture(copy, &src, &dst);
        SDL_EndGPUCopyPass(copy);
        var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        cmd = null; pass = null;   // submitted, whatever comes next
        Wait(fence);
        byte* p = (byte*)Map(tb, false);
        new ReadOnlySpan<byte>(p, (int)size).CopyTo(into);
        SDL_UnmapGPUTransferBuffer(Device, tb);
    }

    public override void SubmitAndWait()
    {
        var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        cmd = null;
        Wait(fence);
        BeginFrame();
    }

    public override void Abandon(bool inPass)
    {
        if (cmd == null) return;
        if (inPass && pass != null) SDL_EndGPURenderPass(pass);
        SDL_SubmitGPUCommandBuffer(cmd);
        cmd = null; pass = null;
    }

    void Copy(SDL_GPUCommandBuffer* c, GpuBuffer b, ReadOnlySpan<byte> data, int offset, bool whole)
    {
        uint size = (uint)data.Length;
        var transfer = (SDL_GPUTransferBuffer*)b.Transfer;
        void* p = Map(transfer, true);
        fixed (byte* src = data) System.Buffer.MemoryCopy(src, p, size, size);
        SDL_UnmapGPUTransferBuffer(Device, transfer);
        var copy = SDL_BeginGPUCopyPass(c);
        var s = new SDL_GPUTransferBufferLocation { transfer_buffer = transfer };
        var d = new SDL_GPUBufferRegion { buffer = Buf(b), offset = (uint)offset, size = size };
        SDL_UploadToGPUBuffer(copy, &s, &d, whole);
        SDL_EndGPUCopyPass(copy);
    }

    public override void Upload(GpuBuffer b, ReadOnlySpan<byte> data, int offset, bool whole) => Copy(cmd, b, data, offset, whole);

    public override void UploadRegion(GpuTexture t, ReadOnlySpan<byte> pixels, int x, int y, int w, int rows)
    {
        uint size = (uint)(rows * w * GpuTexture.BytesPerPixel(t.Format));
        if (t.Transfer == 0)
        {
            t.Transfer = (nint)CreateTransfer(SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, (uint)(t.Width * t.Height * GpuTexture.BytesPerPixel(t.Format)));
            if (t.Transfer == 0) throw new InvalidOperationException($"texture {t.Name}: {SDL_GetError()}");
        }
        var transfer = (SDL_GPUTransferBuffer*)t.Transfer;
        void* p = Map(transfer, true);
        fixed (byte* src = pixels) System.Buffer.MemoryCopy(src, p, size, size);
        SDL_UnmapGPUTransferBuffer(Device, transfer);
        var copy = SDL_BeginGPUCopyPass(cmd);
        var from = new SDL_GPUTextureTransferInfo { transfer_buffer = transfer, offset = 0, pixels_per_row = (uint)w, rows_per_layer = (uint)rows };
        var to = new SDL_GPUTextureRegion { texture = Tex(t), x = (uint)x, y = (uint)y, w = (uint)w, h = (uint)rows, d = 1 };
        // cycling hands back a fresh texture when this one is still in use, holding only what is uploaded now: only
        // a whole upload may cycle, or a partial one would lose every other pixel (a glyph atlas's earlier letters)
        SDL_UploadToGPUTexture(copy, &from, &to, x == 0 && y == 0 && w == t.Width && rows == t.Height);
        SDL_EndGPUCopyPass(copy);
    }

    public override void BeginPass(in ColorTarget color, in DepthTarget depth)
    {
        CheckRemoved();
        var c = new SDL_GPUColorTargetInfo
        {
            texture = color.Texture != null ? Tex(color.Texture) : null,
            load_op = color.Load ? SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD : SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR,
            store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
            clear_color = new SDL_FColor { r = color.Clear.X, g = color.Clear.Y, b = color.Clear.Z, a = color.Clear.W },
        };
        int colors = color.Texture != null ? 1 : 0;   // none: depth only
        if (depth.Texture != null)
        {
            var d = new SDL_GPUDepthStencilTargetInfo
            {
                texture = Tex(depth.Texture),
                load_op = depth.Load ? SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD : SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR,
                store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE,
                clear_depth = depth.Clear,
                stencil_load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, stencil_store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_DONT_CARE,
            };
            pass = SDL_BeginGPURenderPass(cmd, colors > 0 ? &c : null, (uint)colors, &d);
        }
        else pass = SDL_BeginGPURenderPass(cmd, &c, 1, null);
        if (pass == null) throw new InvalidOperationException("SDL_BeginGPURenderPass: " + SDL_GetError());
    }

    public override void EndPass()
    {
        SDL_EndGPURenderPass(pass);
        pass = null;
    }

    // ---- in a pass ----

    public override void Bind(GpuPipeline p) => SDL_BindGPUGraphicsPipeline(pass, (SDL_GPUGraphicsPipeline*)p.Native);

    public override void BindVertices(GpuBuffer b)
    {
        var binding = new SDL_GPUBufferBinding { buffer = Buf(b), offset = 0 };
        SDL_BindGPUVertexBuffers(pass, 0, &binding, 1);
    }

    public override void BindIndices(GpuBuffer b)
    {
        var binding = new SDL_GPUBufferBinding { buffer = Buf(b), offset = 0 };
        SDL_BindGPUIndexBuffer(pass, &binding, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_32BIT);
    }

    public override void BindFragmentTexture(int slot, GpuTexture t, GpuSampler s)
    {
        var binding = new SDL_GPUTextureSamplerBinding { texture = Tex(t), sampler = (SDL_GPUSampler*)s.Native };
        SDL_BindGPUFragmentSamplers(pass, (uint)slot, &binding, 1);
    }

    public override void BindVertexStorage(int slot, GpuBuffer b)
    {
        var h = Buf(b);
        SDL_BindGPUVertexStorageBuffers(pass, (uint)slot, &h, 1);
    }

    public override void BindFragmentStorage(int slot, GpuBuffer b)
    {
        var h = Buf(b);
        SDL_BindGPUFragmentStorageBuffers(pass, (uint)slot, &h, 1);
    }

    public override void Uniforms(bool vertex, int slot, void* data, int size)
    {
        if (vertex) SDL_PushGPUVertexUniformData(cmd, (uint)slot, (nint)data, (uint)size);
        else SDL_PushGPUFragmentUniformData(cmd, (uint)slot, (nint)data, (uint)size);
    }

    public override void Scissor(int x, int y, int width, int height)
    {
        var r = new SDL_Rect { x = x, y = y, w = width, h = height };
        SDL_SetGPUScissor(pass, &r);
    }

    public override void Viewport(int x, int y, int width, int height)
    {
        var v = new SDL_GPUViewport { x = x, y = y, w = width, h = height, min_depth = 0, max_depth = 1 };
        SDL_SetGPUViewport(pass, &v);
    }

    public override void DrawIndexed(int indices, int instances, int firstIndex) => SDL_DrawGPUIndexedPrimitives(pass, (uint)indices, (uint)instances, (uint)firstIndex, 0, 0);
    public override void Draw(int vertices, int instances, int firstVertex) => SDL_DrawGPUPrimitives(pass, (uint)vertices, (uint)instances, (uint)firstVertex, 0);

    // ---- reading frames back ----

    public override nint CreateDownload(int bytes)
    {
        var tb = CreateTransfer(SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_DOWNLOAD, (uint)bytes);
        if (tb == null) throw new InvalidOperationException("SDL_CreateGPUTransferBuffer: " + SDL_GetError());
        return (nint)tb;
    }

    public override void ReleaseDownload(nint buffer) => SDL_ReleaseGPUTransferBuffer(Device, (SDL_GPUTransferBuffer*)buffer);

    public override void CopyToDownload(GpuTexture source, nint buffer)
    {
        var copy = SDL_BeginGPUCopyPass(cmd);
        var src = new SDL_GPUTextureRegion { texture = Tex(source), w = (uint)source.Width, h = (uint)source.Height, d = 1 };
        var dst = new SDL_GPUTextureTransferInfo { transfer_buffer = (SDL_GPUTransferBuffer*)buffer };
        SDL_DownloadFromGPUTexture(copy, &src, &dst);
        SDL_EndGPUCopyPass(copy);
    }

    public override bool FenceDone(nint fence, bool wait)
    {
        var f = (SDL_GPUFence*)fence;
        if (wait) { SDL_WaitForGPUFences(Device, true, &f, 1); return true; }
        return SDL_QueryGPUFence(Device, f);
    }

    public override void ReleaseFence(nint fence) => SDL_ReleaseGPUFence(Device, (SDL_GPUFence*)fence);

    public override void ReadDownload(nint buffer, Span<byte> into)
    {
        var tb = (SDL_GPUTransferBuffer*)buffer;
        byte* p = (byte*)Map(tb, false);
        new ReadOnlySpan<byte>(p, into.Length).CopyTo(into);
        SDL_UnmapGPUTransferBuffer(Device, tb);
    }

    internal static SDL_GPUTextureFormat Native(GpuFormat f) => f switch
    {
        GpuFormat.Rgba8Srgb => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM_SRGB,
        GpuFormat.Rgba8 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM,
        GpuFormat.Rgba16F => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT,
        GpuFormat.Depth32F => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT,
        GpuFormat.R8 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8_UNORM,
        GpuFormat.Bc7Srgb => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC7_RGBA_UNORM_SRGB,
        GpuFormat.Bc7 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC7_RGBA_UNORM,
        GpuFormat.Bc5 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_BC5_RG_UNORM,
        GpuFormat.Astc4x4Srgb => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_ASTC_4x4_UNORM_SRGB,
        GpuFormat.Astc4x4 => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_ASTC_4x4_UNORM,
        _ => SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID,
    };
}
