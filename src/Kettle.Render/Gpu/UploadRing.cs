using System;
using System.Collections.Generic;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    /// <summary>Per-frame uploads (dynamic meshes, instance data) through one mapped transfer buffer, flushed in a
    /// single copy pass at the start of the frame's rendering. The transfer buffer is cycled each frame, so the
    /// GPU can still read last frame's copy. Grows (never shrinks) when a frame needs more. No per-frame allocation.</summary>
    public unsafe sealed class UploadRing : IDisposable
    {
        struct BufferCopy { public SDL_GPUBuffer* Dst; public uint DstOffset, SrcOffset, Size; }
        struct TextureCopy { public SDL_GPUTexture* Dst; public uint SrcOffset, X, Y, W, H, Layer, Mip; }

        readonly GpuDevice device;
        SDL_GPUTransferBuffer* transfer;
        byte* mapped;
        uint capacity, used;
        readonly List<BufferCopy> bufferCopies = new List<BufferCopy>(256);
        readonly List<TextureCopy> textureCopies = new List<TextureCopy>(16);
        uint nextCapacity;

        public UploadRing(GpuDevice device, uint initialBytes = 8 << 20)
        {
            this.device = device;
            nextCapacity = initialBytes;
        }

        void EnsureMapped()
        {
            if (mapped != null) return;
            if (transfer == null || capacity < nextCapacity)
            {
                if (transfer != null) SDL_ReleaseGPUTransferBuffer(device.Handle, transfer);
                capacity = nextCapacity;
                var ci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = capacity };
                transfer = SDL_CreateGPUTransferBuffer(device.Handle, &ci);
            }
            mapped = (byte*)SDL_MapGPUTransferBuffer(device.Handle, transfer, true);
            used = 0;
        }

        /// <summary>Reserves space and returns a pointer to write into; the data lands in dst at dstOffset when flushed.</summary>
        public byte* Reserve(GpuBuffer dst, int dstOffset, int size)
        {
            EnsureMapped();
            uint aligned = (used + 15u) & ~15u;
            if (aligned + size > capacity)
            {
                // Out of room this frame: flush what we have synchronously isn't possible mid-frame cheaply; grow next frame
                // and fall back to a direct upload for this one.
                nextCapacity = Math.Max(capacity * 2, (uint)(aligned + size) * 2);
                return null;
            }
            bufferCopies.Add(new BufferCopy { Dst = dst.Handle, DstOffset = (uint)dstOffset, SrcOffset = aligned, Size = (uint)size });
            used = aligned + (uint)size;
            return mapped + aligned;
        }

        public void Upload<T>(GpuBuffer dst, ReadOnlySpan<T> data, int dstOffset = 0) where T : unmanaged
        {
            int size = data.Length * sizeof(T);
            if (size == 0) return;
            byte* p = Reserve(dst, dstOffset, size);
            if (p == null) { dst.Upload(data, dstOffset); return; }
            fixed (T* s = data) Buffer.MemoryCopy(s, p, size, size);
        }

        /// <summary>Uploads every element twice in a row (a0 a0 a1 a1 ...): per-instance data for instanced stereo, where
        /// instance SV_InstanceID draws eye SV_InstanceID &amp; 1.</summary>
        public void UploadTwice<T>(GpuBuffer dst, ReadOnlySpan<T> data, int dstOffset = 0) where T : unmanaged
        {
            int size = data.Length * sizeof(T) * 2;
            if (size == 0) return;
            byte* p = Reserve(dst, dstOffset, size);
            if (p == null)
            {
                // out of room this frame (the ring grows for the next): straight to the buffer, through a scratch copy
                var tmp = new T[data.Length * 2];
                for (int i = 0; i < data.Length; i++) tmp[2 * i] = tmp[2 * i + 1] = data[i];
                dst.Upload<T>(tmp, dstOffset);
                return;
            }
            var d = (T*)p;
            for (int i = 0; i < data.Length; i++) d[2 * i] = d[2 * i + 1] = data[i];
        }

        public void UploadTexture(GpuTexture dst, ReadOnlySpan<byte> data, int mip = 0, int layer = 0)
        {
            EnsureMapped();
            uint aligned = (used + 511u) & ~511u;
            if (aligned + data.Length > capacity) { nextCapacity = Math.Max(capacity * 2, (uint)(aligned + data.Length) * 2); dst.Upload(data, mip, layer); return; }
            data.CopyTo(new Span<byte>(mapped + aligned, data.Length));
            textureCopies.Add(new TextureCopy { Dst = dst.Handle, SrcOffset = aligned, W = (uint)Math.Max(1, dst.Width >> mip), H = (uint)Math.Max(1, dst.Height >> mip), Layer = (uint)layer, Mip = (uint)mip });
            used = aligned + (uint)data.Length;
        }

        /// <summary>Records all pending copies into a copy pass on cmd. Call before the frame's render passes.</summary>
        public void Flush(SDL_GPUCommandBuffer* cmd)
        {
            if (mapped == null) return;
            SDL_UnmapGPUTransferBuffer(device.Handle, transfer);
            mapped = null;
            if (bufferCopies.Count == 0 && textureCopies.Count == 0) return;
            var copy = SDL_BeginGPUCopyPass(cmd);
            foreach (var c in bufferCopies)
            {
                var src = new SDL_GPUTransferBufferLocation { transfer_buffer = transfer, offset = c.SrcOffset };
                var dst = new SDL_GPUBufferRegion { buffer = c.Dst, offset = c.DstOffset, size = c.Size };
                SDL_UploadToGPUBuffer(copy, &src, &dst, false);
            }
            foreach (var c in textureCopies)
            {
                var src = new SDL_GPUTextureTransferInfo { transfer_buffer = transfer, offset = c.SrcOffset };
                var dst = new SDL_GPUTextureRegion { texture = c.Dst, mip_level = c.Mip, layer = c.Layer, w = c.W, h = c.H, d = 1 };
                SDL_UploadToGPUTexture(copy, &src, &dst, false);
            }
            SDL_EndGPUCopyPass(copy);
            bufferCopies.Clear();
            textureCopies.Clear();
        }

        public void Dispose()
        {
            if (mapped != null) SDL_UnmapGPUTransferBuffer(device.Handle, transfer);
            if (transfer != null) SDL_ReleaseGPUTransferBuffer(device.Handle, transfer);
            transfer = null;
        }
    }
}
