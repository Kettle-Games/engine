using System.Runtime.InteropServices;
using SDL;

namespace Kettle.Render
{
    /// <summary>The engine's one mesh vertex: matches the shader convention (TEXCOORD0-3 = uv0-3,
    /// TEXCOORD4 = position, 5 = normal, 6 = tangent, 7 = colour).</summary>
    [StructLayout(LayoutKind.Sequential)]
    public struct MeshVertex
    {
        public float Px, Py, Pz;
        public float Nx, Ny, Nz;
        public float Tx, Ty, Tz, Tw;
        public float R, G, B, A;
        public float U0, V0, U0z, U0w;
        public float U1, V1, U1z, U1w;
        public float U2, V2, U2z, U2w;
        public float U3, V3, U3z, U3w;
        public const int Size = 30 * 4;
    }

    public sealed class VertexLayout
    {
        public SDL_GPUVertexAttribute[] Attributes;
        public SDL_GPUVertexBufferDescription[] Buffers;

        static SDL_GPUVertexAttribute A(uint loc, uint slot, SDL_GPUVertexElementFormat f, uint off) => new SDL_GPUVertexAttribute { location = loc, buffer_slot = slot, format = f, offset = off };
        const SDL_GPUVertexElementFormat F2 = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT2;
        const SDL_GPUVertexElementFormat F3 = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT3;
        const SDL_GPUVertexElementFormat F4 = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT4;

        /// <summary>The standard mesh layout: uv0-3 each a float4 (Bards' foliage cards keep their corners in uv2, water its flow).</summary>
        public static readonly VertexLayout Mesh = new VertexLayout
        {
            Attributes = new[]
            {
                A(0, 0, F4, 56), A(1, 0, F4, 72), A(2, 0, F4, 88), A(3, 0, F4, 104),
                A(4, 0, F3, 0), A(5, 0, F3, 12), A(6, 0, F4, 24), A(7, 0, F4, 40),
            },
            Buffers = new[] { new SDL_GPUVertexBufferDescription { slot = 0, pitch = MeshVertex.Size, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX } },
        };

        /// <summary>Only the attributes a shader actually reads (D3D12 rejects attributes not in the input signature? no — extra ones are fine), plus an instance stream.</summary>
        public static VertexLayout MeshInstanced(int instanceStride, int firstLocation, int matrixRows)
        {
            var attrs = new SDL_GPUVertexAttribute[8 + matrixRows];
            System.Array.Copy(Mesh.Attributes, attrs, 8);
            for (int i = 0; i < matrixRows; i++) attrs[8 + i] = A((uint)(firstLocation + i), 1, F4, (uint)(i * 16));
            return new VertexLayout
            {
                Attributes = attrs,
                Buffers = new[]
                {
                    Mesh.Buffers[0],
                    new SDL_GPUVertexBufferDescription { slot = 1, pitch = (uint)instanceStride, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_INSTANCE },
                },
            };
        }
    }
}
