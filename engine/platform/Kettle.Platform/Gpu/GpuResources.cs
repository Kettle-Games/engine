using System.Text;
using SDL;
using static SDL.SDL3;

namespace Kettle.Platform;

public sealed unsafe class GpuTexture : IDisposable
{
    internal SDL_GPUTexture* Handle;
    internal SDL_GPUTransferBuffer* Transfer;   // made on the first in-frame upload (GpuFrame.UploadRows)
    readonly GpuDevice device;
    public readonly int Width, Height;
    public readonly GpuFormat Format;
    public readonly string Name;
    public readonly int Levels;

    internal GpuTexture(GpuDevice device, int width, int height, GpuFormat format, bool sampled, string name, bool target = true, int levels = 1)
    {
        this.device = device; Width = Math.Max(1, width); Height = Math.Max(1, height); Format = format; Name = name; Levels = Math.Max(1, levels);
        SDL_GPUTextureUsageFlags usage = 0;
        if (target) usage = format == GpuFormat.Depth32F ? SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET : SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET;
        if (sampled) usage |= SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
        var ci = new SDL_GPUTextureCreateInfo
        {
            type = SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, format = GpuDevice.Native(format), usage = usage,
            width = (uint)Width, height = (uint)Height, layer_count_or_depth = 1, num_levels = (uint)Levels,
            sample_count = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1,
        };
        Handle = SDL_CreateGPUTexture(device.Handle, &ci);
        if (Handle == null) throw new InvalidOperationException($"texture {name}: {SDL_GetError()}");
    }

    public static int BytesPerPixel(GpuFormat f) => f switch { GpuFormat.R8 => 1, GpuFormat.Rgba16F => 8, _ => 4 };

    /// <summary>Block-compressed formats store 4×4 texels in 16 bytes.</summary>
    public static bool IsCompressed(GpuFormat f) => f >= GpuFormat.Bc7Srgb;

    /// <summary>Bytes in one w×h level of <paramref name="f"/> (whole blocks for compressed formats).</summary>
    public static int LevelSize(GpuFormat f, int w, int h) => IsCompressed(f) ? (w + 3) / 4 * ((h + 3) / 4) * 16 : w * h * BytesPerPixel(f);

    /// <summary>Fills the whole texture now and waits (load time).</summary>
    internal void UploadNow(ReadOnlySpan<byte> pixels, int level = 0)
    {
        int lw = Math.Max(1, Width >> level), lh = Math.Max(1, Height >> level);
        uint size = (uint)LevelSize(Format, lw, lh);
        if (pixels.Length < size) throw new ArgumentException($"texture {Name}: {pixels.Length} bytes for {size}");
        var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = size };
        var transfer = SDL_CreateGPUTransferBuffer(device.Handle, &tci);
        void* p = GpuDevice.Map(device.Handle, transfer, false);
        fixed (byte* src = pixels) System.Buffer.MemoryCopy(src, p, size, size);
        SDL_UnmapGPUTransferBuffer(device.Handle, transfer);
        var cmd = SDL_AcquireGPUCommandBuffer(device.Handle);
        var copy = SDL_BeginGPUCopyPass(cmd);
        var from = new SDL_GPUTextureTransferInfo { transfer_buffer = transfer, offset = 0, pixels_per_row = IsCompressed(Format) ? 0u : (uint)lw, rows_per_layer = IsCompressed(Format) ? 0u : (uint)lh };   // 0: tightly packed (block rows)
        var to = new SDL_GPUTextureRegion { texture = Handle, mip_level = (uint)level, w = (uint)lw, h = (uint)lh, d = 1 };
        SDL_UploadToGPUTexture(copy, &from, &to, false);
        SDL_EndGPUCopyPass(copy);
        var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        SDL_WaitForGPUFences(device.Handle, true, &fence, 1);
        SDL_ReleaseGPUFence(device.Handle, fence);
        SDL_ReleaseGPUTransferBuffer(device.Handle, transfer);
    }

    internal SDL_GPUTransferBuffer* RowTransfer()
    {
        if (Transfer == null)
        {
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = (uint)(Width * Height * BytesPerPixel(Format)) };
            Transfer = SDL_CreateGPUTransferBuffer(device.Handle, &tci);
            if (Transfer == null) throw new InvalidOperationException($"texture {Name}: {SDL_GetError()}");
        }
        return Transfer;
    }

    /// <summary>Handed back to the device (disposed): checks that a cache frees what it made.</summary>
    public bool Released => Handle == null;

    public void Dispose()
    {
        if (device.Handle != null)
        {
            if (Handle != null) SDL_ReleaseGPUTexture(device.Handle, Handle);
            if (Transfer != null) SDL_ReleaseGPUTransferBuffer(device.Handle, Transfer);
        }
        Handle = null; Transfer = null;
    }
}

/// <summary>A GPU buffer. <see cref="GpuFrame.Upload{T}"/> streams into it each frame through its own transfer buffer
/// (cycled, so the GPU can still read last frame's copy).</summary>
public sealed unsafe class GpuBuffer : IDisposable
{
    internal SDL_GPUBuffer* Handle;
    internal SDL_GPUTransferBuffer* Transfer;
    readonly GpuDevice device;
    public readonly int Size;

    internal GpuBuffer(GpuDevice device, BufferUsage usage, int size, string name)
    {
        this.device = device; Size = Math.Max(16, size);
        SDL_GPUBufferUsageFlags u = 0;
        if ((usage & BufferUsage.Vertex) != 0) u |= SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX;
        if ((usage & BufferUsage.Index) != 0) u |= SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_INDEX;
        if ((usage & BufferUsage.Storage) != 0) u |= SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_GRAPHICS_STORAGE_READ;
        var ci = new SDL_GPUBufferCreateInfo { usage = u, size = (uint)Size };
        Handle = SDL_CreateGPUBuffer(device.Handle, &ci);
        if (Handle == null) throw new InvalidOperationException($"buffer {name}: {SDL_GetError()}");
        var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = (uint)Size };
        Transfer = SDL_CreateGPUTransferBuffer(device.Handle, &tci);
    }

    /// <summary>Uploads now and waits (load time: meshes).</summary>
    public void UploadNow<T>(ReadOnlySpan<T> data) where T : unmanaged
    {
        var cmd = SDL_AcquireGPUCommandBuffer(device.Handle);
        GpuFrame.Copy(device, cmd, this, data);
        var fence = SDL_SubmitGPUCommandBufferAndAcquireFence(cmd);
        SDL_WaitForGPUFences(device.Handle, true, &fence, 1);
        SDL_ReleaseGPUFence(device.Handle, fence);
    }

    public void Dispose()
    {
        if (device.Handle != null)
        {
            if (Handle != null) SDL_ReleaseGPUBuffer(device.Handle, Handle);
            if (Transfer != null) SDL_ReleaseGPUTransferBuffer(device.Handle, Transfer);
        }
        Handle = null; Transfer = null;
    }
}

public sealed unsafe class GpuShader : IDisposable
{
    internal SDL_GPUShader* Handle;
    readonly GpuDevice device;

    internal GpuShader(GpuDevice device, byte[] code, ShaderStage stage, string entry, int samplers, int uniformBuffers, int storageBuffers)
    {
        this.device = device;
        var entryBytes = Encoding.UTF8.GetBytes(entry + "\0");
        fixed (byte* c = code)
        fixed (byte* e = entryBytes)
        {
            var ci = new SDL_GPUShaderCreateInfo
            {
                code = c, code_size = (nuint)code.Length, entrypoint = e,
                format = device.Bytecode switch
                {
                    ShaderBytecode.Dxil => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL,
                    ShaderBytecode.Msl => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_MSL,
                    _ => SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_SPIRV,
                },
                stage = stage == ShaderStage.Vertex ? SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_VERTEX : SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_FRAGMENT,
                num_samplers = (uint)samplers, num_uniform_buffers = (uint)uniformBuffers, num_storage_buffers = (uint)storageBuffers,
            };
            Handle = SDL_CreateGPUShader(device.Handle, &ci);
        }
        if (Handle == null) throw new InvalidOperationException($"shader {entry}: {SDL_GetError()}");
    }

    public void Dispose()
    {
        if (Handle != null && device.Handle != null) SDL_ReleaseGPUShader(device.Handle, Handle);
        Handle = null;
    }
}

public sealed unsafe class GpuSampler : IDisposable
{
    internal SDL_GPUSampler* Handle;
    readonly GpuDevice device;

    internal GpuSampler(GpuDevice device, bool linear, bool clamp, bool mirror, bool compare = false, int anisotropy = 0)
    {
        this.device = device;
        var filter = linear ? SDL_GPUFilter.SDL_GPU_FILTER_LINEAR : SDL_GPUFilter.SDL_GPU_FILTER_NEAREST;
        var mode = clamp ? SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE
            : mirror ? SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_MIRRORED_REPEAT : SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_REPEAT;
        var ci = new SDL_GPUSamplerCreateInfo
        {
            min_filter = filter, mag_filter = filter, mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
            address_mode_u = mode, address_mode_v = mode, address_mode_w = mode,
            // shadow maps: the sample is lit (1) where the reference depth is nearer than the stored one
            enable_anisotropy = anisotropy > 1, max_anisotropy = anisotropy > 1 ? anisotropy : 1,
            max_lod = 1000,
            enable_compare = compare, compare_op = compare ? SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS_OR_EQUAL : SDL_GPUCompareOp.SDL_GPU_COMPAREOP_INVALID,
        };
        Handle = SDL_CreateGPUSampler(device.Handle, &ci);
        if (Handle == null) throw new InvalidOperationException("sampler: " + SDL_GetError());
    }

    public void Dispose()
    {
        if (Handle != null && device.Handle != null) SDL_ReleaseGPUSampler(device.Handle, Handle);
        Handle = null;
    }
}

public sealed unsafe class GpuPipeline : IDisposable
{
    internal SDL_GPUGraphicsPipeline* Handle;
    readonly GpuDevice device;
    public readonly string Name;

    internal GpuPipeline(GpuDevice device, in PipelineDesc d)
    {
        this.device = device; Name = d.Name;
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
        var blend = d.Blend switch
        {
            BlendMode.Alpha => new SDL_GPUColorTargetBlendState
            {
                enable_blend = true,
                src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_SRC_ALPHA, dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
                color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
                alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
            },
            BlendMode.Premultiplied => new SDL_GPUColorTargetBlendState
            {
                enable_blend = true,
                src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
                color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
                alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
            },
            BlendMode.Additive => new SDL_GPUColorTargetBlendState
            {
                enable_blend = true,
                src_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, dst_color_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
                color_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
                src_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE, dst_alpha_blendfactor = SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
                alpha_blend_op = SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
            },
            _ => default,
        };
        var color = new SDL_GPUColorTargetDescription { format = GpuDevice.Native(d.Color), blend_state = blend };
        var ci = new SDL_GPUGraphicsPipelineCreateInfo
        {
            vertex_shader = d.Vertex.Handle, fragment_shader = d.Fragment.Handle,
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
        Handle = SDL_CreateGPUGraphicsPipeline(device.Handle, &ci);
        if (Handle == null) throw new InvalidOperationException($"pipeline {d.Name}: {SDL_GetError()}");
    }

    public void Dispose()
    {
        if (Handle != null && device.Handle != null) SDL_ReleaseGPUGraphicsPipeline(device.Handle, Handle);
        Handle = null;
    }
}
