using System;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    public unsafe sealed class GpuTexture : IDisposable
    {
        public SDL_GPUTexture* Handle;
        public readonly GpuDevice Device;
        public readonly int Width, Height, Depth, Levels;
        public readonly SDL_GPUTextureFormat Format;
        public readonly SDL_GPUTextureType Type;
        public readonly SDL_GPUSampleCount Samples;

        GpuTexture(GpuDevice device, SDL_GPUTextureCreateInfo ci)
        {
            Device = device;
            Width = (int)ci.width; Height = (int)ci.height; Depth = (int)ci.layer_count_or_depth; Levels = (int)ci.num_levels;
            Format = ci.format; Type = ci.type; Samples = ci.sample_count;
            Handle = SDL_CreateGPUTexture(device.Handle, &ci);
            if (Handle == null) throw new Exception("SDL_CreateGPUTexture: " + SDL_GetError());
        }

        public static GpuTexture Create(GpuDevice device, SDL_GPUTextureType type, SDL_GPUTextureFormat format, int width, int height, int depthOrLayers, int levels, SDL_GPUTextureUsageFlags usage, SDL_GPUSampleCount samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1)
        {
            var ci = new SDL_GPUTextureCreateInfo
            {
                type = type, format = format, usage = usage,
                width = (uint)Math.Max(1, width), height = (uint)Math.Max(1, height),
                layer_count_or_depth = (uint)Math.Max(1, depthOrLayers), num_levels = (uint)Math.Max(1, levels), sample_count = samples,
            };
            return new GpuTexture(device, ci);
        }

        public static GpuTexture CreateTarget(GpuDevice device, int width, int height, SDL_GPUTextureFormat format, bool sampled, string name = null, SDL_GPUSampleCount samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1)
        {
            bool depth = format == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT || format == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D24_UNORM
                || format == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D16_UNORM || format == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT_S8_UINT
                || format == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D24_UNORM_S8_UINT;
            var usage = depth ? SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_DEPTH_STENCIL_TARGET : SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_COLOR_TARGET;
            if (sampled && samples == SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1) usage |= SDL_GPUTextureUsageFlags.SDL_GPU_TEXTUREUSAGE_SAMPLER;
            return Create(device, SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_2D, format, width, height, 1, 1, usage, samples);
        }

        /// <summary>Uploads RGBA8 (or any tightly packed) pixel data to mip 0 of layer/slice 'layer'.</summary>
        public void Upload(ReadOnlySpan<byte> data, int mip = 0, int layer = 0)
        {
            int w = Math.Max(1, Width >> mip), h = Math.Max(1, Height >> mip);
            uint size = (uint)data.Length;
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = size };
            var tb = SDL_CreateGPUTransferBuffer(Device.Handle, &tci);
            byte* p = (byte*)SDL_MapGPUTransferBuffer(Device.Handle, tb, false);
            data.CopyTo(new Span<byte>(p, data.Length));
            SDL_UnmapGPUTransferBuffer(Device.Handle, tb);
            var self = Handle;
            bool is3D = Type == SDL_GPUTextureType.SDL_GPU_TEXTURETYPE_3D;
            Device.Immediate(copyPtr =>
            {
                var src = new SDL_GPUTextureTransferInfo { transfer_buffer = tb };
                var dst = new SDL_GPUTextureRegion { texture = self, mip_level = (uint)mip, layer = is3D ? 0 : (uint)layer, w = (uint)w, h = (uint)h, d = is3D ? (uint)Math.Max(1, Depth >> mip) : 1 };
                SDL_UploadToGPUTexture((SDL_GPUCopyPass*)copyPtr, &src, &dst, false);
            });
            SDL_ReleaseGPUTransferBuffer(Device.Handle, tb);
        }

        public void GenerateMips()
        {
            if (Levels <= 1) return;
            var cmd = SDL_AcquireGPUCommandBuffer(Device.Handle);
            SDL_GenerateMipmapsForGPUTexture(cmd, Handle);
            SDL_SubmitGPUCommandBuffer(cmd);
        }

        public void Dispose()
        {
            if (Handle != null) { SDL_ReleaseGPUTexture(Device.Handle, Handle); Handle = null; }
        }
    }
}
