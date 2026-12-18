using System;
using System.Collections.Generic;
using System.Numerics;
using Kettle.Render;
using SDL;
using static SDL.SDL3;

namespace Kettle.Editor
{
    /// <summary>
    /// The selection outline (docs/EditorLook.md, "Selecting and moving"): the selected meshes are drawn flat into a
    /// screen-sized mask, then one pass over the object's screen rectangle draws a crisp line where the mask ends and a
    /// soft glow beyond it, over the frame. The same call with other matrices and a fainter colour draws the ghost left at
    /// the old spot while dragging. Buffers and targets are reused; nothing is allocated per frame.
    /// </summary>
    public sealed unsafe class Outline : IDisposable
    {
        const string MaskShader = @"
cbuffer U : register(b0, space1) { float4x4 mvp; };
float4 vs(float3 p : TEXCOORD0) : SV_Position { float4 c = mul(mvp, float4(p, 1)); c.z = c.w * 0.5; return c; }
float4 ps() : SV_Target { return 1; }";

        const string CompositeShader = @"
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VOut vs(uint id : SV_VertexID)
{
    VOut o; float2 p = float2((id << 1) & 2, id & 2);
    o.pos = float4(p * float2(2, -2) + float2(-1, 1), 0, 1); o.uv = p; return o;
}
Texture2D mask : register(t0, space2); SamplerState smp : register(s0, space2);
cbuffer P : register(b0, space3) { float4 color; float2 texel; float width; float glow; float fill; float3 pad; };
float4 ps(VOut i) : SV_Target
{
    float inside = mask.SampleLevel(smp, i.uv, 0).r;
    if (inside > 0.5) return float4(color.rgb, color.a * fill);
    // the distance to the nearest masked pixel, searched outwards in rings of 16 directions
    float reach = width + glow, best = 1e4;
    [loop] for (float r = 1; r <= reach; r += 1)
    {
        [unroll] for (int k = 0; k < 16; k++)
        {
            float a = k * 0.392699;
            if (mask.SampleLevel(smp, i.uv + float2(cos(a), sin(a)) * r * texel, 0).r > 0.5) { best = r; break; }
        }
        if (best < 1e3) break;
    }
    if (best > reach) return 0;
    float edge = saturate(width + 0.5 - best);
    float g = saturate(1 - (best - width) / max(glow, 1)); g *= g * 0.45;
    return float4(color.rgb, color.a * max(edge, g));
}";

        public struct Item { public GpuMesh Mesh; public UnityEngine.Matrix4x4 World; }

        readonly GpuDevice gpu;
        readonly UploadRing ring;
        readonly GpuShader maskVs, maskPs, compVs, compPs;
        readonly GpuPipeline maskPipe, compPipe;
        readonly SDL_GPUSampler* point;
        GpuTexture mask;

        public Outline(GpuDevice gpu, UploadRing ring)
        {
            this.gpu = gpu; this.ring = ring;
            maskVs = new GpuShader(gpu, BuiltinShaders.Compile(MaskShader, "vs", false, "editor-outline-mask"), false, "vs", 0, 1);
            maskPs = new GpuShader(gpu, BuiltinShaders.Compile(MaskShader, "ps", true, "editor-outline-mask"), true, "ps", 0, 0);
            compVs = new GpuShader(gpu, BuiltinShaders.Compile(CompositeShader, "vs", false, "editor-outline"), false, "vs", 0, 0);
            compPs = new GpuShader(gpu, BuiltinShaders.Compile(CompositeShader, "ps", true, "editor-outline"), true, "ps", 1, 1);
            var layout = new VertexLayout
            {
                Attributes = new[] { new SDL_GPUVertexAttribute { location = 0, buffer_slot = 0, format = SDL_GPUVertexElementFormat.SDL_GPU_VERTEXELEMENTFORMAT_FLOAT3, offset = 0 } },
                Buffers = new[] { new SDL_GPUVertexBufferDescription { slot = 0, pitch = (uint)MeshVertex.Size, input_rate = SDL_GPUVertexInputRate.SDL_GPU_VERTEXINPUTRATE_VERTEX } },
            };
            var maskState = new RenderState { Cull = CullMode.Off, ZTest = CompareFunc.Disabled, ColorMask = 15, SrcColor = BlendFactor.One, SrcAlpha = BlendFactor.One };
            var maskTargets = new TargetFormats { Color0 = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8_UNORM, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            maskPipe = new GpuPipeline(gpu, maskVs, maskPs, layout, maskState, maskTargets);
            var empty = new VertexLayout { Attributes = Array.Empty<SDL_GPUVertexAttribute>(), Buffers = Array.Empty<SDL_GPUVertexBufferDescription>() };
            var compState = RenderState.AlphaBlended; compState.Cull = CullMode.Off; compState.ZTest = CompareFunc.Disabled;
            var compTargets = new TargetFormats { Color0 = GpuDevice.BackbufferFormat, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            compPipe = new GpuPipeline(gpu, compVs, compPs, empty, compState, compTargets);
            var sci = new SDL_GPUSamplerCreateInfo
            {
                min_filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_NEAREST,
                address_mode_u = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_v = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_w = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
            };
            point = SDL_CreateGPUSampler(gpu.Handle, &sci);
        }

        struct CompParams { public Vector4 Color; public Vector2 Texel; public float Width, Glow, Fill, P0, P1, P2; }

        /// <summary>Outlines `items` on the target. `rect` is the screen area to touch (x0, y0, x1, y1 in pixels, already
        /// grown by the line and glow); `color` is linear RGBA; `fill` tints the inside (0 = none).</summary>
        public void Draw(GpuTexture target, List<Item> items, UnityEngine.Matrix4x4 viewProj, Vector4 color, float width, float glow, Vector4 rect, float fill = 0)
        {
            if (items.Count == 0) return;
            int x0 = Math.Clamp((int)rect.X, 0, target.Width), y0 = Math.Clamp((int)rect.Y, 0, target.Height);
            int x1 = Math.Clamp((int)MathF.Ceiling(rect.Z), 0, target.Width), y1 = Math.Clamp((int)MathF.Ceiling(rect.W), 0, target.Height);
            if (x1 <= x0 || y1 <= y0) return;
            if (mask == null || mask.Width != target.Width || mask.Height != target.Height)
            {
                if (mask != null) { gpu.WaitIdle(); mask.Dispose(); }
                mask = GpuTexture.CreateTarget(gpu, target.Width, target.Height, SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8_UNORM, sampled: true, name: "EditorOutlineMask");
            }
            ring.Flush(gpu.Cmd);
            var cmd = gpu.Cmd;
            // 1. the mask
            var ct = new SDL_GPUColorTargetInfo { texture = mask.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, clear_color = default };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, maskPipe.Handle);
            var vp = new SDL_GPUViewport { x = 0, y = 0, w = mask.Width, h = mask.Height, min_depth = 0, max_depth = 1 };
            SDL_SetGPUViewport(pass, &vp);
            float* m = stackalloc float[16];
            for (int i = 0; i < items.Count; i++)
            {
                var it = items[i];
                if (it.Mesh?.Vertices == null || it.Mesh.Indices == null) continue;
                var mvp = viewProj * it.World;
                for (int c = 0; c < 4; c++) for (int r = 0; r < 4; r++) m[c * 4 + r] = mvp[r, c];   // column-major, as HLSL reads it
                SDL_PushGPUVertexUniformData(cmd, 0, (nint)m, 64);
                var vb = new SDL_GPUBufferBinding { buffer = it.Mesh.Vertices.Handle, offset = 0 };
                SDL_BindGPUVertexBuffers(pass, 0, &vb, 1);
                var ib = new SDL_GPUBufferBinding { buffer = it.Mesh.Indices.Handle, offset = 0 };
                SDL_BindGPUIndexBuffer(pass, &ib, SDL_GPUIndexElementSize.SDL_GPU_INDEXELEMENTSIZE_32BIT);
                var subs = it.Mesh.SubMeshes;
                if (subs.Length == 0) SDL_DrawGPUIndexedPrimitives(pass, (uint)it.Mesh.IndexCount, 1, 0, 0, 0);
                for (int s = 0; s < subs.Length; s++)
                    if (subs[s].Topology == Topology.Triangles && subs[s].IndexCount > 0)
                        SDL_DrawGPUIndexedPrimitives(pass, (uint)subs[s].IndexCount, 1, (uint)subs[s].IndexStart, subs[s].BaseVertex, 0);
            }
            SDL_EndGPURenderPass(pass);
            // 2. the line and glow over the frame, only inside the object's rectangle
            var ct2 = new SDL_GPUColorTargetInfo { texture = target.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            pass = SDL_BeginGPURenderPass(cmd, &ct2, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, compPipe.Handle);
            var vp2 = new SDL_GPUViewport { x = 0, y = 0, w = target.Width, h = target.Height, min_depth = 0, max_depth = 1 };
            SDL_SetGPUViewport(pass, &vp2);
            var sr = new SDL_Rect { x = x0, y = y0, w = x1 - x0, h = y1 - y0 };
            SDL_SetGPUScissor(pass, &sr);
            var tsb = new SDL_GPUTextureSamplerBinding { texture = mask.Handle, sampler = point };
            SDL_BindGPUFragmentSamplers(pass, 0, &tsb, 1);
            var p = new CompParams { Color = color, Texel = new Vector2(1f / mask.Width, 1f / mask.Height), Width = width, Glow = glow, Fill = fill };
            SDL_PushGPUFragmentUniformData(cmd, 0, (nint)(&p), (uint)sizeof(CompParams));
            SDL_DrawGPUPrimitives(pass, 3, 1, 0, 0);
            SDL_EndGPURenderPass(pass);
        }

        public void Dispose()
        {
            mask?.Dispose();
            if (point != null) SDL_ReleaseGPUSampler(gpu.Handle, point);
            maskPipe.Dispose(); compPipe.Dispose();
            maskVs.Dispose(); maskPs.Dispose(); compVs.Dispose(); compPs.Dispose();
        }
    }
}
