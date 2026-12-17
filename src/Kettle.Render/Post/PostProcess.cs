using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    /// <summary>Post-processing settings for one view (filled from Unity's Volume stack by the bridge).</summary>
    public struct PostSettings
    {
        public bool BloomOn; public float BloomThreshold, BloomIntensity, BloomScatter; public Vector3 BloomTint;
        public bool TonemapNeutral, TonemapAces;
        public float PostExposure, Contrast, Saturation, HueShift; public Vector3 ColorFilter;
        public float Vibrance;
        public float WhiteBalanceTemp, WhiteBalanceTint;
        public Vector3 SplitShadows, SplitHighlights; public float SplitBalance; public bool SplitToningOn;
        public bool VignetteOn; public float VignetteIntensity, VignetteSmoothness; public Vector3 VignetteColor; public Vector2 VignetteCenter;
        public static PostSettings Default => new PostSettings { TonemapNeutral = false, Saturation = 0, Contrast = 0, ColorFilter = Vector3.One, VignetteCenter = new Vector2(0.5f, 0.5f), BloomScatter = 0.7f, BloomTint = Vector3.One, BloomThreshold = 0.9f };
    }

    /// <summary>Fullscreen passes: bloom (down/up chain) and the final composite (exposure, white balance, colour
    /// adjustments, split toning, vibrance, tonemapping, vignette) from the HDR scene colour into the LDR target.</summary>
    public unsafe sealed class PostProcess : IDisposable
    {
        readonly GpuDevice dev;
        GpuShader vs, psPrefilter, psDown, psUp, psFinal, psCopy;
        readonly Dictionary<SDL_GPUTextureFormat, (GpuPipeline down, GpuPipeline up, GpuPipeline pre)> bloomPipes = new();
        GpuPipeline upAdditive;
        readonly Dictionary<SDL_GPUTextureFormat, GpuPipeline> finalPipes = new();
        RenderState finalState; VertexLayout emptyLayout;
        SDL_GPUSampler* linearClamp;
        readonly List<GpuTexture> chain = new List<GpuTexture>();
        int chainW, chainH;
        const SDL_GPUTextureFormat BloomFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT;

        const string Common = @"
Texture2D _Src : register(t0, space2); SamplerState _SrcS : register(s0, space2);
Texture2D _Bloom : register(t1, space2); SamplerState _BloomS : register(s1, space2);
cbuffer P : register(b0, space3) { float4 _Texel; float4 _Params; float4 _Params2; float4 _Params3; float4 _Params4; float4 _Params5; float4 _Params6; float4 _Params7; };
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
float Lum(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }
";
        const string Prefilter = Common + @"
float4 ps(VOut i) : SV_Target {
    float3 c = _Src.Sample(_SrcS, i.uv).rgb;
    c = min(c, 64.0);
    float br = max(c.r, max(c.g, c.b));
    float knee = _Params.x * 0.5;
    float soft = clamp(br - _Params.x + knee, 0, 2 * knee); soft = soft * soft / (4 * knee + 1e-4);
    float contrib = max(soft, br - _Params.x) / max(br, 1e-4);
    return float4(c * contrib, 1);
}";
        const string Down = Common + @"
float4 ps(VOut i) : SV_Target {
    float2 t = _Texel.xy;
    float3 a = _Src.Sample(_SrcS, i.uv + t * float2(-1, -1)).rgb;
    float3 b = _Src.Sample(_SrcS, i.uv + t * float2( 1, -1)).rgb;
    float3 c = _Src.Sample(_SrcS, i.uv + t * float2(-1,  1)).rgb;
    float3 d = _Src.Sample(_SrcS, i.uv + t * float2( 1,  1)).rgb;
    float3 e = _Src.Sample(_SrcS, i.uv).rgb;
    return float4((a + b + c + d) * 0.125 + e * 0.5, 1);
}";
        const string Up = Common + @"
float4 ps(VOut i) : SV_Target {
    float2 t = _Texel.xy;
    float3 s = _Src.Sample(_SrcS, i.uv + t * float2(-1, -1)).rgb + _Src.Sample(_SrcS, i.uv + t * float2(1, -1)).rgb
             + _Src.Sample(_SrcS, i.uv + t * float2(-1, 1)).rgb + _Src.Sample(_SrcS, i.uv + t * float2(1, 1)).rgb;
    return float4(s * 0.25 * _Params.y, 1);
}";
        const string Final = Common + @"
float3 NeutralCurve(float3 x)
{
    // A soft-shoulder filmic curve with a linear toe (neutral hue); white point ~ 10.
    const float a = 0.2, b = 0.29, c = 0.24, d = 0.272, e = 0.02, f = 0.3, w = 5.3;
    float3 r = ((x * (a * x + c * b) + d * e) / (x * (a * x + b) + d * f)) - e / f;
    float wn = ((w * (a * w + c * b) + d * e) / (w * (a * w + b) + d * f)) - e / f;
    return saturate(r / wn);
}
float3 AcesFit(float3 x) { return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14)); }
float3 LinearToSRGB(float3 c) { return select(c <= 0.0031308, c * 12.92, 1.055 * pow(abs(c), 1.0 / 2.4) - 0.055); }
float3 WhiteBalance(float3 c, float temp, float tint)
{
    // Small LMS-space shift (approximation of Unity's white balance).
    float3x3 toLMS = float3x3(0.390405, 0.549941, 0.00892632, 0.0708416, 0.963172, 0.00135775, 0.0231082, 0.128021, 0.936245);
    float3x3 fromLMS = float3x3(2.85847, -1.62879, -0.0248910, -0.210182, 1.15820, 0.000324281, -0.0418120, -0.118169, 1.06867);
    float t1 = temp / 65.0, t2 = tint / 65.0;
    float3 w = float3(1 + t1 * 0.1 - t2 * 0.02, 1 + t2 * 0.05, 1 - t1 * 0.1 - t2 * 0.02);
    return mul(fromLMS, mul(toLMS, c) * w);
}
float4 ps(VOut i) : SV_Target {
    float3 c = _Src.Sample(_SrcS, i.uv).rgb;
    if (_Params.z > 0) c += _Bloom.Sample(_BloomS, i.uv).rgb * _Params.z * _Params7.rgb;
    c *= exp2(_Params.w);                                   // post exposure
    c = WhiteBalance(c, _Params2.x, _Params2.y);
    c *= _Params3.rgb;                                       // colour filter
    // contrast around mid grey in log space
    float3 lc = log2(max(c, 1e-5)); lc = (lc - log2(0.18)) * (1 + _Params2.z) + log2(0.18); c = exp2(lc);
    float l = Lum(c);
    c = lerp(l.xxx, c, 1 + _Params2.w);                      // saturation
    if (_Params4.w > 0.5) {                                  // split toning
        float t = saturate(Lum(saturate(c)) + _Params5.w);
        float3 sh = lerp(0.5, _Params4.rgb, 1 - t), hi = lerp(0.5, _Params5.rgb, t);
        c = c * lerp(1, 2 * sh, 1 - t) * lerp(1, 2 * hi, t);
    }
    if (_Params3.w != 0) {                                   // vibrance: boost low-saturation colours more
        float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b));
        float sat = (mx - mn) / max(mx, 1e-4);
        c = lerp(Lum(c).xxx, c, 1 + _Params3.w * (1 - sat));
    }
    c = max(c, 0);
    if (_Params6.w > 1.5) c = AcesFit(c * 0.6); else if (_Params6.w > 0.5) c = NeutralCurve(c); else c = saturate(c);
    if (_Params6.x > 0) {                                    // vignette
        float2 d = (i.uv - _Params6.yz) * float2(_Texel.w / _Texel.z, 1);
        float v = pow(saturate(1 - dot(d, d) * _Params6.x), _Params7.w * 5 + 0.01);
        c *= v;
    }
    return float4(_Params.x > 0.5 ? LinearToSRGB(c) : c, 1);
}";
        const string Copy = Common + @"float4 ps(VOut i) : SV_Target { return _Src.Sample(_SrcS, i.uv); }";

        public PostProcess(GpuDevice dev)
        {
            this.dev = dev;
            vs = new GpuShader(dev, BuiltinShaders.Compile(BuiltinShaders.FullscreenVS, "vs", false, "fullscreen"), false, "vs", 0, 0);
            psPrefilter = new GpuShader(dev, BuiltinShaders.Compile(Prefilter, "ps", true, "bloom-prefilter"), true, "ps", 2, 1);
            psDown = new GpuShader(dev, BuiltinShaders.Compile(Down, "ps", true, "bloom-down"), true, "ps", 2, 1);
            psUp = new GpuShader(dev, BuiltinShaders.Compile(Up, "ps", true, "bloom-up"), true, "ps", 2, 1);
            psFinal = new GpuShader(dev, BuiltinShaders.Compile(Final, "ps", true, "post-final"), true, "ps", 2, 1);
            psCopy = new GpuShader(dev, BuiltinShaders.Compile(Copy, "ps", true, "copy"), true, "ps", 2, 1);
            var sci = new SDL_GPUSamplerCreateInfo
            {
                min_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR, mag_filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_LINEAR,
                address_mode_u = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_v = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_w = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
            };
            linearClamp = SDL_CreateGPUSampler(dev.Handle, &sci);
            var empty = new VertexLayout { Attributes = Array.Empty<SDL_GPUVertexAttribute>(), Buffers = Array.Empty<SDL_GPUVertexBufferDescription>() };
            var noBlend = new RenderState { Cull = CullMode.Off, ZTest = CompareFunc.Disabled, ColorMask = 15, SrcColor = BlendFactor.One, SrcAlpha = BlendFactor.One };
            var add = noBlend; add.Blend = true; add.SrcColor = BlendFactor.One; add.DstColor = BlendFactor.One; add.SrcAlpha = BlendFactor.Zero; add.DstAlpha = BlendFactor.One;
            var bloomT = new TargetFormats { Color0 = BloomFormat, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            bloomPipes[BloomFormat] = (new GpuPipeline(dev, vs, psDown, empty, noBlend, bloomT), new GpuPipeline(dev, vs, psUp, empty, noBlend, bloomT), new GpuPipeline(dev, vs, psPrefilter, empty, noBlend, bloomT));
            upAdditive = new GpuPipeline(dev, vs, psUp, empty, add, bloomT);
            finalState = noBlend; emptyLayout = empty;
            FinalPipe(GpuDevice.BackbufferFormat);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Params { public Vector4 Texel, P, P2, P3, P4, P5, P6, P7; }

        void Pass(SDL_GPUCommandBuffer* cmd, GpuTexture dst, GpuPipeline pipe, GpuTexture src, GpuTexture src2, in Params p, bool load = false)
        {
            var ct = new SDL_GPUColorTargetInfo { texture = dst.Handle, load_op = load ? SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD : SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, pipe.Handle);
            var b = stackalloc SDL_GPUTextureSamplerBinding[2];
            b[0] = new SDL_GPUTextureSamplerBinding { texture = src.Handle, sampler = linearClamp };
            b[1] = new SDL_GPUTextureSamplerBinding { texture = (src2 ?? src).Handle, sampler = linearClamp };
            SDL_BindGPUFragmentSamplers(pass, 0, b, 2);
            var pp = p;
            SDL_PushGPUFragmentUniformData(cmd, 0, (IntPtr)(&pp), (uint)sizeof(Params));
            SDL_DrawGPUPrimitives(pass, 3, 1, 0, 0);
            SDL_EndGPURenderPass(pass);
        }

        void EnsureChain(int w, int h)
        {
            if (chainW == w && chainH == h && chain.Count > 0) return;
            foreach (var t in chain) t.Dispose();
            chain.Clear();
            int cw = Math.Max(1, w / 2), ch = Math.Max(1, h / 2);
            for (int i = 0; i < 6 && cw >= 4 && ch >= 4; i++)
            {
                chain.Add(GpuTexture.CreateTarget(dev, cw, ch, BloomFormat, sampled: true));
                cw /= 2; ch /= 2;
            }
            chainW = w; chainH = h;
        }

        /// <summary>HDR scene colour → LDR target (sRGB-encoded into an UNORM texture).</summary>
        public void Run(SDL_GPUCommandBuffer* cmd, GpuTexture hdr, GpuTexture ldrTarget, in PostSettings s)
        {
            GpuTexture bloom = null;
            if (s.BloomOn && s.BloomIntensity > 0)
            {
                EnsureChain(hdr.Width, hdr.Height);
                var pipes = bloomPipes[BloomFormat];
                var p = new Params { P = new Vector4(s.BloomThreshold, 1, 0, 0) };
                p.Texel = new Vector4(1f / hdr.Width, 1f / hdr.Height, hdr.Width, hdr.Height);
                Pass(cmd, chain[0], pipes.pre, hdr, null, p);
                for (int i = 1; i < chain.Count; i++)
                {
                    p.Texel = new Vector4(1f / chain[i - 1].Width, 1f / chain[i - 1].Height, 0, 0);
                    Pass(cmd, chain[i], pipes.down, chain[i - 1], null, p);
                }
                float scatter = Math.Clamp(s.BloomScatter, 0, 1);
                for (int i = chain.Count - 1; i > 0; i--)
                {
                    p.Texel = new Vector4(0.5f / chain[i].Width, 0.5f / chain[i].Height, 0, 0);
                    p.P = new Vector4(0, scatter, 0, 0);
                    Pass(cmd, chain[i - 1], upAdditive, chain[i], null, p, load: true);
                }
                bloom = chain[0];
            }
            var f = new Params
            {
                Texel = new Vector4(1f / hdr.Width, 1f / hdr.Height, hdr.Width, hdr.Height),
                P = new Vector4(0, 0, bloom != null ? s.BloomIntensity : 0, s.PostExposure),
                P2 = new Vector4(s.WhiteBalanceTemp, s.WhiteBalanceTint, s.Contrast / 100f, s.Saturation / 100f),
                P3 = new Vector4(s.ColorFilter, s.Vibrance),
                P4 = new Vector4(s.SplitShadows, s.SplitToningOn ? 1 : 0),
                P5 = new Vector4(s.SplitHighlights, s.SplitBalance / 100f),
                P6 = new Vector4(s.VignetteOn ? s.VignetteIntensity * 3 : 0, s.VignetteCenter.X, s.VignetteCenter.Y, s.TonemapAces ? 2 : s.TonemapNeutral ? 1 : 0),
                P7 = new Vector4(s.BloomTint, s.VignetteSmoothness),
            };
            // UNORM targets get the sRGB encode here; *_SRGB and float targets take linear values
            f.P.X = IsUnormNonSrgb(ldrTarget.Format) ? 1 : 0;
            Pass(cmd, ldrTarget, FinalPipe(ldrTarget.Format), hdr, bloom, f);
        }

        GpuPipeline FinalPipe(SDL_GPUTextureFormat fmt)
        {
            if (finalPipes.TryGetValue(fmt, out var p)) return p;
            p = new GpuPipeline(dev, vs, psFinal, emptyLayout, finalState, new TargetFormats { Color0 = fmt, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 });
            finalPipes[fmt] = p;
            return p;
        }

        static bool IsUnormNonSrgb(SDL_GPUTextureFormat f) =>
            f == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R8G8B8A8_UNORM || f == SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_B8G8R8A8_UNORM;

        public void Dispose()
        {
            foreach (var t in chain) t.Dispose();
            foreach (var p in finalPipes.Values) p.Dispose();
            if (linearClamp != null) SDL_ReleaseGPUSampler(dev.Handle, linearClamp);
        }
    }
}
