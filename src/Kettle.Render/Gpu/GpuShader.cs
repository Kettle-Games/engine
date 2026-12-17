using System;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    public unsafe sealed class GpuShader : IDisposable
    {
        public SDL_GPUShader* Handle;
        readonly GpuDevice device;
        public readonly int Samplers, UniformBuffers, StorageBuffers, StorageTextures;

        public GpuShader(GpuDevice device, byte[] dxil, bool fragment, string entry, int samplers, int uniformBuffers, int storageBuffers = 0, int storageTextures = 0)
        {
            this.device = device;
            Samplers = samplers; UniformBuffers = uniformBuffers; StorageBuffers = storageBuffers; StorageTextures = storageTextures;
            var entryBytes = System.Text.Encoding.UTF8.GetBytes(entry + "\0");
            fixed (byte* code = dxil)
            fixed (byte* e = entryBytes)
            {
                var ci = new SDL_GPUShaderCreateInfo
                {
                    code = code, code_size = (UIntPtr)dxil.Length, entrypoint = e,
                    format = SDL_GPUShaderFormat.SDL_GPU_SHADERFORMAT_DXIL,
                    stage = fragment ? SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_FRAGMENT : SDL_GPUShaderStage.SDL_GPU_SHADERSTAGE_VERTEX,
                    num_samplers = (uint)samplers, num_uniform_buffers = (uint)uniformBuffers,
                    num_storage_buffers = (uint)storageBuffers, num_storage_textures = (uint)storageTextures,
                };
                Handle = SDL_CreateGPUShader(device.Handle, &ci);
            }
            if (Handle == null) throw new Exception("SDL_CreateGPUShader: " + SDL_GetError());
        }

        public void Dispose()
        {
            if (Handle != null) { SDL_ReleaseGPUShader(device.Handle, Handle); Handle = null; }
        }
    }
}
