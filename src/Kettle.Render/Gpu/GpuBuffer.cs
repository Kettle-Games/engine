using System;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    public unsafe sealed class GpuBuffer : IDisposable
    {
        public SDL_GPUBuffer* Handle;
        public readonly GpuDevice Device;
        public readonly int Size;

        public GpuBuffer(GpuDevice device, SDL_GPUBufferUsageFlags usage, int size)
        {
            Device = device; Size = Math.Max(4, size);
            var ci = new SDL_GPUBufferCreateInfo { usage = usage, size = (uint)Size };
            Handle = SDL_CreateGPUBuffer(device.Handle, &ci);
            if (Handle == null) throw new Exception("SDL_CreateGPUBuffer: " + SDL_GetError());
        }

        /// <summary>Uploads at load time (waits for the GPU). Per-frame data goes through <see cref="UploadRing"/>.</summary>
        public void Upload<T>(ReadOnlySpan<T> data, int byteOffset = 0) where T : unmanaged
        {
            uint size = (uint)(data.Length * sizeof(T));
            if (size == 0) return;
            var tci = new SDL_GPUTransferBufferCreateInfo { usage = SDL_GPUTransferBufferUsage.SDL_GPU_TRANSFERBUFFERUSAGE_UPLOAD, size = size };
            var tb = SDL_CreateGPUTransferBuffer(Device.Handle, &tci);
            void* p = (void*)SDL_MapGPUTransferBuffer(Device.Handle, tb, false);
            fixed (T* src = data) Buffer.MemoryCopy(src, p, size, size);
            SDL_UnmapGPUTransferBuffer(Device.Handle, tb);
            var self = Handle;
            Device.Immediate(copyPtr =>
            {
                var s = new SDL_GPUTransferBufferLocation { transfer_buffer = tb };
                var d = new SDL_GPUBufferRegion { buffer = self, offset = (uint)byteOffset, size = size };
                SDL_UploadToGPUBuffer((SDL_GPUCopyPass*)copyPtr, &s, &d, false);
            });
            SDL_ReleaseGPUTransferBuffer(Device.Handle, tb);
        }

        public void Dispose()
        {
            if (Handle != null) { SDL_ReleaseGPUBuffer(Device.Handle, Handle); Handle = null; }
        }
    }
}
