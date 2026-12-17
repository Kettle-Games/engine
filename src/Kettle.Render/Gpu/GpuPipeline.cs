using System;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    public enum CullMode : byte { Off, Front, Back }
    public enum CompareFunc : byte { Never, Less, Equal, LessEqual, Greater, NotEqual, GreaterEqual, Always, Disabled }
    public enum BlendFactor : byte { Zero, One, SrcColor, OneMinusSrcColor, DstColor, OneMinusDstColor, SrcAlpha, OneMinusSrcAlpha, DstAlpha, OneMinusDstAlpha }
    public enum BlendOp : byte { Add, Subtract, ReverseSubtract, Min, Max }
    public enum StencilOp : byte { Keep, Zero, Replace, IncrementSaturate, DecrementSaturate, Invert, IncrementWrap, DecrementWrap }

    /// <summary>Fixed-function state of a draw (from a ShaderLab pass + material). Value type, used as a cache key.</summary>
    public struct RenderState : IEquatable<RenderState>
    {
        public CullMode Cull;
        public bool ZWrite;
        public CompareFunc ZTest;
        public bool Blend;
        public BlendFactor SrcColor, DstColor, SrcAlpha, DstAlpha;
        public BlendOp ColorOp, AlphaOp;
        public byte ColorMask;          // RGBA bits: R=8 G=4 B=2 A=1, 0 = none
        public float DepthBiasFactor, DepthBiasUnits;
        public bool AlphaToMask;
        // Stencil (only with a depth-stencil target that has stencil bits). The reference is set per draw.
        public bool Stencil;
        public CompareFunc StencilCompare;
        public StencilOp StencilPass;
        public byte StencilReadMask, StencilWriteMask;

        public static RenderState Opaque => new RenderState { Cull = CullMode.Back, ZWrite = true, ZTest = CompareFunc.LessEqual, ColorMask = 15, SrcColor = BlendFactor.One, SrcAlpha = BlendFactor.One };
        public static RenderState AlphaBlended => new RenderState { Cull = CullMode.Back, ZWrite = false, ZTest = CompareFunc.LessEqual, ColorMask = 15, Blend = true, SrcColor = BlendFactor.SrcAlpha, DstColor = BlendFactor.OneMinusSrcAlpha, SrcAlpha = BlendFactor.One, DstAlpha = BlendFactor.OneMinusSrcAlpha };

        public bool Equals(RenderState o) => Cull == o.Cull && ZWrite == o.ZWrite && ZTest == o.ZTest && Blend == o.Blend && SrcColor == o.SrcColor && DstColor == o.DstColor
            && SrcAlpha == o.SrcAlpha && DstAlpha == o.DstAlpha && ColorOp == o.ColorOp && AlphaOp == o.AlphaOp && ColorMask == o.ColorMask
            && DepthBiasFactor == o.DepthBiasFactor && DepthBiasUnits == o.DepthBiasUnits && AlphaToMask == o.AlphaToMask
            && Stencil == o.Stencil && StencilCompare == o.StencilCompare && StencilPass == o.StencilPass && StencilReadMask == o.StencilReadMask && StencilWriteMask == o.StencilWriteMask;
        public override bool Equals(object obj) => obj is RenderState o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(HashCode.Combine(Cull, ZWrite, ZTest, Blend, SrcColor, DstColor, SrcAlpha, DstAlpha), ColorOp, AlphaOp, ColorMask, DepthBiasFactor, DepthBiasUnits, HashCode.Combine(AlphaToMask, Stencil, StencilCompare, StencilPass, StencilReadMask, StencilWriteMask));
    }

    /// <summary>Render target formats a pipeline is built for.</summary>
    public struct TargetFormats : IEquatable<TargetFormats>
    {
        public SDL_GPUTextureFormat Color0, Color1;
        public int ColorCount;
        public SDL_GPUTextureFormat Depth;   // INVALID = none
        public SDL_GPUSampleCount Samples;
        public bool Equals(TargetFormats o) => Color0 == o.Color0 && Color1 == o.Color1 && ColorCount == o.ColorCount && Depth == o.Depth && Samples == o.Samples;
        public override bool Equals(object obj) => obj is TargetFormats o && Equals(o);
        public override int GetHashCode() => HashCode.Combine(Color0, Color1, ColorCount, Depth, Samples);
    }

    public enum Topology : byte { Triangles, Lines, LineStrip, TriangleStrip, Points }

    public unsafe sealed class GpuPipeline : IDisposable
    {
        public SDL_GPUGraphicsPipeline* Handle;
        readonly GpuDevice device;

        public GpuPipeline(GpuDevice device, GpuShader vs, GpuShader ps, in VertexLayout layout, in RenderState s, in TargetFormats targets, Topology topology = Topology.Triangles)
        {
            this.device = device;
            var attrs = stackalloc SDL_GPUVertexAttribute[layout.Attributes.Length];
            for (int i = 0; i < layout.Attributes.Length; i++) attrs[i] = layout.Attributes[i];
            var bufs = stackalloc SDL_GPUVertexBufferDescription[layout.Buffers.Length];
            for (int i = 0; i < layout.Buffers.Length; i++) bufs[i] = layout.Buffers[i];

            var blend = new SDL_GPUColorTargetBlendState
            {
                enable_blend = s.Blend,
                src_color_blendfactor = Factor(s.SrcColor), dst_color_blendfactor = Factor(s.DstColor), color_blend_op = Op(s.ColorOp),
                src_alpha_blendfactor = Factor(s.SrcAlpha), dst_alpha_blendfactor = Factor(s.DstAlpha), alpha_blend_op = Op(s.AlphaOp),
                enable_color_write_mask = true,
                color_write_mask = (SDL_GPUColorComponentFlags)(((s.ColorMask & 8) != 0 ? 1 : 0) | ((s.ColorMask & 4) != 0 ? 2 : 0) | ((s.ColorMask & 2) != 0 ? 4 : 0) | ((s.ColorMask & 1) != 0 ? 8 : 0)),
            };
            var colorDescs = stackalloc SDL_GPUColorTargetDescription[2];
            colorDescs[0] = new SDL_GPUColorTargetDescription { format = targets.Color0, blend_state = blend };
            colorDescs[1] = new SDL_GPUColorTargetDescription { format = targets.Color1, blend_state = blend };

            var ci = new SDL_GPUGraphicsPipelineCreateInfo
            {
                vertex_shader = vs.Handle, fragment_shader = ps.Handle,
                vertex_input_state = new SDL_GPUVertexInputState { vertex_attributes = attrs, num_vertex_attributes = (uint)layout.Attributes.Length, vertex_buffer_descriptions = bufs, num_vertex_buffers = (uint)layout.Buffers.Length },
                primitive_type = topology switch
                {
                    Topology.Lines => SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_LINELIST,
                    Topology.LineStrip => SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_LINESTRIP,
                    Topology.TriangleStrip => SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_TRIANGLESTRIP,
                    Topology.Points => SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_POINTLIST,
                    _ => SDL_GPUPrimitiveType.SDL_GPU_PRIMITIVETYPE_TRIANGLELIST,
                },
                rasterizer_state = new SDL_GPURasterizerState
                {
                    fill_mode = SDL_GPUFillMode.SDL_GPU_FILLMODE_FILL,
                    // Unity: clockwise front faces in a left-handed system; our projection keeps that winding.
                    cull_mode = s.Cull == CullMode.Back ? SDL_GPUCullMode.SDL_GPU_CULLMODE_BACK : s.Cull == CullMode.Front ? SDL_GPUCullMode.SDL_GPU_CULLMODE_FRONT : SDL_GPUCullMode.SDL_GPU_CULLMODE_NONE,
                    front_face = SDL_GPUFrontFace.SDL_GPU_FRONTFACE_CLOCKWISE,
                    enable_depth_bias = s.DepthBiasFactor != 0 || s.DepthBiasUnits != 0,
                    depth_bias_constant_factor = s.DepthBiasUnits, depth_bias_slope_factor = s.DepthBiasFactor,
                    enable_depth_clip = true,
                },
                multisample_state = new SDL_GPUMultisampleState { sample_count = targets.Samples, enable_alpha_to_coverage = s.AlphaToMask && targets.Samples != SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 },
                depth_stencil_state = new SDL_GPUDepthStencilState
                {
                    enable_depth_test = targets.Depth != SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID && s.ZTest != CompareFunc.Disabled,
                    enable_depth_write = targets.Depth != SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID && s.ZWrite,
                    compare_op = Compare(s.ZTest),
                    enable_stencil_test = s.Stencil && HasStencil(targets.Depth),
                    front_stencil_state = Stencil(s), back_stencil_state = Stencil(s),
                    compare_mask = s.StencilReadMask, write_mask = s.StencilWriteMask,
                },
                target_info = new SDL_GPUGraphicsPipelineTargetInfo
                {
                    color_target_descriptions = colorDescs, num_color_targets = (uint)targets.ColorCount,
                    depth_stencil_format = targets.Depth, has_depth_stencil_target = targets.Depth != SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID,
                },
            };
            Handle = SDL_CreateGPUGraphicsPipeline(device.Handle, &ci);
            if (Handle == null) throw new Exception("SDL_CreateGPUGraphicsPipeline: " + SDL_GetError());
        }

        public static bool HasStencil(SDL_GPUTextureFormat f) => f == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D24_UNORM_S8_UINT || f == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_D32_FLOAT_S8_UINT;

        static SDL_GPUStencilOpState Stencil(in RenderState s)
        {
            var op = s.StencilPass switch
            {
                StencilOp.Zero => SDL_GPUStencilOp.SDL_GPU_STENCILOP_ZERO,
                StencilOp.Replace => SDL_GPUStencilOp.SDL_GPU_STENCILOP_REPLACE,
                StencilOp.IncrementSaturate => SDL_GPUStencilOp.SDL_GPU_STENCILOP_INCREMENT_AND_CLAMP,
                StencilOp.DecrementSaturate => SDL_GPUStencilOp.SDL_GPU_STENCILOP_DECREMENT_AND_CLAMP,
                StencilOp.Invert => SDL_GPUStencilOp.SDL_GPU_STENCILOP_INVERT,
                StencilOp.IncrementWrap => SDL_GPUStencilOp.SDL_GPU_STENCILOP_INCREMENT_AND_WRAP,
                StencilOp.DecrementWrap => SDL_GPUStencilOp.SDL_GPU_STENCILOP_DECREMENT_AND_WRAP,
                _ => SDL_GPUStencilOp.SDL_GPU_STENCILOP_KEEP,
            };
            return new SDL_GPUStencilOpState
            {
                fail_op = SDL_GPUStencilOp.SDL_GPU_STENCILOP_KEEP, depth_fail_op = SDL_GPUStencilOp.SDL_GPU_STENCILOP_KEEP, pass_op = op,
                compare_op = s.StencilCompare == CompareFunc.Disabled ? SDL_GPUCompareOp.SDL_GPU_COMPAREOP_ALWAYS : Compare(s.StencilCompare),
            };
        }

        static SDL_GPUBlendFactor Factor(BlendFactor f) => f switch
        {
            BlendFactor.Zero => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ZERO,
            BlendFactor.One => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
            BlendFactor.SrcColor => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_SRC_COLOR,
            BlendFactor.OneMinusSrcColor => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_COLOR,
            BlendFactor.DstColor => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_DST_COLOR,
            BlendFactor.OneMinusDstColor => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_DST_COLOR,
            BlendFactor.SrcAlpha => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_SRC_ALPHA,
            BlendFactor.OneMinusSrcAlpha => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_SRC_ALPHA,
            BlendFactor.DstAlpha => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_DST_ALPHA,
            BlendFactor.OneMinusDstAlpha => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE_MINUS_DST_ALPHA,
            _ => SDL_GPUBlendFactor.SDL_GPU_BLENDFACTOR_ONE,
        };
        static SDL_GPUBlendOp Op(BlendOp o) => o switch
        {
            BlendOp.Subtract => SDL_GPUBlendOp.SDL_GPU_BLENDOP_SUBTRACT,
            BlendOp.ReverseSubtract => SDL_GPUBlendOp.SDL_GPU_BLENDOP_REVERSE_SUBTRACT,
            BlendOp.Min => SDL_GPUBlendOp.SDL_GPU_BLENDOP_MIN,
            BlendOp.Max => SDL_GPUBlendOp.SDL_GPU_BLENDOP_MAX,
            _ => SDL_GPUBlendOp.SDL_GPU_BLENDOP_ADD,
        };
        public static SDL_GPUCompareOp Compare(CompareFunc c) => c switch
        {
            CompareFunc.Never => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_NEVER,
            CompareFunc.Less => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS,
            CompareFunc.Equal => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_EQUAL,
            CompareFunc.LessEqual => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_LESS_OR_EQUAL,
            CompareFunc.Greater => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_GREATER,
            CompareFunc.NotEqual => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_NOT_EQUAL,
            CompareFunc.GreaterEqual => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_GREATER_OR_EQUAL,
            _ => SDL_GPUCompareOp.SDL_GPU_COMPAREOP_ALWAYS,
        };

        public void Dispose()
        {
            if (Handle != null) { SDL_ReleaseGPUGraphicsPipeline(device.Handle, Handle); Handle = null; }
        }
    }
}
