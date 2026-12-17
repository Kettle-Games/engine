using System;
using SDL;

namespace Kettle.Render
{
    public struct SubMeshRange { public int IndexStart, IndexCount, BaseVertex; public Topology Topology; }

    /// <summary>A mesh on the GPU: interleaved <see cref="MeshVertex"/> buffer + 32-bit index buffer.
    /// Re-uploaded in place when its source changes (buffers grow, never shrink).</summary>
    public sealed class GpuMesh : IDisposable
    {
        public GpuBuffer Vertices, Indices;
        public int VertexCount, IndexCount;
        public SubMeshRange[] SubMeshes = Array.Empty<SubMeshRange>();
        public int SourceVersion = -1;
        public Vector3Bounds Bounds;

        public void Upload(GpuDevice dev, ReadOnlySpan<MeshVertex> verts, ReadOnlySpan<int> indices)
        {
            int vb = Math.Max(1, verts.Length) * MeshVertex.Size, ib = Math.Max(1, indices.Length) * 4;
            if (Vertices == null || Vertices.Size < vb) { Vertices?.Dispose(); Vertices = new GpuBuffer(dev, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_VERTEX, vb + vb / 4); }
            if (Indices == null || Indices.Size < ib) { Indices?.Dispose(); Indices = new GpuBuffer(dev, SDL_GPUBufferUsageFlags.SDL_GPU_BUFFERUSAGE_INDEX, ib + ib / 4); }
            if (verts.Length > 0) Vertices.Upload(verts);
            if (indices.Length > 0) Indices.Upload(indices);
            VertexCount = verts.Length; IndexCount = indices.Length;
        }

        public void Dispose() { Vertices?.Dispose(); Indices?.Dispose(); Vertices = Indices = null; }
    }

    public struct Vector3Bounds { public System.Numerics.Vector3 Min, Max; }
}
