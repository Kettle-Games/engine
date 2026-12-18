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
        /// <summary>ColorCurves' Sat vs Sat curve sampled at 16 even steps over saturation 0..1 (0.5 = unchanged); null = off.</summary>
        public float[] SatCurve;
        public float WhiteBalanceTemp, WhiteBalanceTint;
        public Vector3 SplitShadows, SplitHighlights; public float SplitBalance; public bool SplitToningOn;
        public bool VignetteOn; public float VignetteIntensity, VignetteSmoothness; public Vector3 VignetteColor; public Vector2 VignetteCenter;
        public bool DofOn; public float DofStart, DofEnd, DofMaxRadius;   // Gaussian far depth of field (metres; radius ~ URP's 0.5..1.5)
        public static PostSettings Default => new PostSettings { TonemapNeutral = false, Saturation = 0, Contrast = 0, ColorFilter = Vector3.One, VignetteCenter = new Vector2(0.5f, 0.5f), BloomScatter = 0.7f, BloomTint = Vector3.One, BloomThreshold = 0.9f };
    }

    /// <summary>Fullscreen passes: bloom (down/up chain) and the final composite (exposure, white balance, colour
    /// adjustments, split toning, vibrance, tonemapping, vignette) from the HDR scene colour into the LDR target.</summary>
    public unsafe sealed class PostProcess : IDisposable
    {
        readonly GpuDevice dev;
        GpuShader vs, psPrefilter, psDown, psUp, psFinal, psCopy, psBlur, psDof;
        GpuPipeline blurPipe, dofPipe; GpuTexture dofA, dofB, dofOut;
        readonly Dictionary<SDL_GPUTextureFormat, (GpuPipeline down, GpuPipeline up, GpuPipeline pre)> bloomPipes = new();
        GpuPipeline upAdditive, copyPipe;
        readonly Dictionary<SDL_GPUTextureFormat, GpuPipeline> finalPipes = new();
        RenderState finalState; VertexLayout emptyLayout;
        SDL_GPUSampler* linearClamp;
        readonly List<GpuTexture> chain = new List<GpuTexture>();
        int chainW, chainH;
        const SDL_GPUTextureFormat BloomFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16B16A16_FLOAT;

        const string Common = @"
Texture2D _Src : register(t0, space2); SamplerState _SrcS : register(s0, space2);
Texture2D _Bloom : register(t1, space2); SamplerState _BloomS : register(s1, space2);
cbuffer P : register(b0, space3) { float4 _Texel; float4 _Params; float4 _Params2; float4 _Params3; float4 _Params4; float4 _Params5; float4 _Params6; float4 _Params7; float4 _WbR; float4 _WbG; float4 _WbB; float4 _SatCurve[4]; float4 _VignetteColor; float4 _ZB; };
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
Texture2D _Depth : register(t2, space2); SamplerState _DepthS : register(s2, space2);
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
// ARRI LogC (EI 800): the log encoding URP grades contrast in, pivoting on ACEScc's mid grey
float3 LinearToLogC(float3 x) { return select(x > 0.010591, 0.247190 * log10(5.555556 * x + 0.052272) + 0.385537, 5.367655 * x + 0.092809); }
float3 LogCToLinear(float3 x) { return select(x > 0.1496582, (pow(10.0, (x - 0.385537) / 0.247190) - 0.052272) / 5.555556, (x - 0.092809) / 5.367655); }
// Photoshop's soft light (split toning blends with it, in gamma space)
float3 SoftLight(float3 a, float3 b)
{
    float3 lo = 2.0 * a * b + a * a * (1.0 - 2.0 * b);
    float3 hi = sqrt(a) * (2.0 * b - 1.0) + 2.0 * a * (1.0 - b);
    return lerp(lo, hi, step(0.5, b));
}
float SatCurve(float s)
{
    float x = saturate(s) * 15.0; int k = min((int)x, 14); float f = x - k;
    float a = _SatCurve[k >> 2][k & 3], b = _SatCurve[(k + 1) >> 2][(k + 1) & 3];
    return lerp(a, b, f);
}
float4 ps(VOut i) : SV_Target {
    float3 c = _Src.Sample(_SrcS, i.uv).rgb;
    if (_Params.z > 0) c += _Bloom.Sample(_BloomS, i.uv).rgb * _Params.z * _Params7.rgb;
    if (_Params6.x > 0) {                                    // vignette, in the scene's light before grading (URP's uber pass)
        float2 d = abs(i.uv - _Params6.yz) * _Params6.x;      // not 'rounded': the screen's own proportions
        float v = pow(saturate(1 - dot(d, d)), _Params7.w * 5 + 0.01);
        c *= lerp(_VignetteColor.rgb, 1.0, v);
    }
    c *= exp2(_Params.w);                                    // post exposure
    c = float3(dot(_WbR.xyz, c), dot(_WbG.xyz, c), dot(_WbB.xyz, c));   // white balance (CAT02 LMS, from the CPU)
    c = LogCToLinear((LinearToLogC(max(c, 0)) - 0.4135884) * (1 + _Params2.z) + 0.4135884);   // contrast
    c = max(c * _Params3.rgb, 0);                            // colour filter
    if (_Params4.w > 0.5) {                                  // split toning, soft light in gamma 2.2
        float3 g = pow(c, 1.0 / 2.2);
        float t = saturate(Lum(saturate(g)) + _Params5.w);
        g = SoftLight(g, lerp(0.5, _Params4.rgb, 1 - t));
        g = SoftLight(g, lerp(0.5, _Params5.rgb, t));
        c = pow(max(g, 0), 2.2);
    }
    float satMult = 1 + _Params2.w;                          // saturation, times the sat-vs-sat curve (as one vibrance amount)
    if (_Params3.w > 0.5) {
        float mx = max(c.r, max(c.g, c.b)), mn = min(c.r, min(c.g, c.b));
        satMult *= SatCurve(mx > 1e-5 ? (mx - mn) / mx : 0) * 2;
    }
    float l = Lum(c);
    c = max(l + satMult * (c - l), 0);
    if (_Params6.w > 1.5) c = AcesFit(c * 0.6); else if (_Params6.w > 0.5) c = NeutralCurve(c); else c = saturate(c);
    float a = 1;
    if (_Params.y > 0.5) {                                   // mixed reality: the real world shows where nothing was drawn
        float d = _Depth.Load(int3(i.pos.xy, 0)).r;
        a = 1.0 / (_ZB.x * d + _ZB.y) < 0.9999 ? 1 : 0;      // Linear01Depth: 1 at the far plane (cleared, sky)
    }
    return float4(_Params.x > 0.5 ? LinearToSRGB(c) : c, a);
}";
        const string Copy = Common + @"float4 ps(VOut i) : SV_Target { return _Src.Sample(_SrcS, i.uv); }";
        // Separable 9-tap Gaussian at half resolution: _Texel.xy = one tap step (direction × spacing).
        const string Blur = Common + @"
float4 ps(VOut i) : SV_Target {
    static const float w[5] = { 0.2270270, 0.1945946, 0.1216216, 0.0540541, 0.0162162 };
    float3 c = _Src.Sample(_SrcS, i.uv).rgb * w[0];
    [unroll] for (int k = 1; k < 5; k++)
        c += (_Src.Sample(_SrcS, i.uv + _Texel.xy * k).rgb + _Src.Sample(_SrcS, i.uv - _Texel.xy * k).rgb) * w[k];
    return float4(c, 1);
}";
        // Far DoF composite: blend toward the blurred image by circle of confusion from linear eye depth.
        const string DofComposite = Common + @"
Texture2D _Depth : register(t2, space2); SamplerState _DepthS : register(s2, space2);
float4 ps(VOut i) : SV_Target {
    float3 sharp = _Src.Sample(_SrcS, i.uv).rgb;
    float3 blur = _Bloom.Sample(_BloomS, i.uv).rgb;
    float d = _Depth.Load(int3(i.pos.xy, 0)).r;
    float eye = 1.0 / (_Params.z * d + _Params.w);
    float coc = saturate((eye - _Params.x) / max(_Params.y - _Params.x, 1e-4));
    return float4(lerp(sharp, blur, coc), 1);
}";

        public PostProcess(GpuDevice dev)
        {
            this.dev = dev;
            vs = new GpuShader(dev, BuiltinShaders.Compile(BuiltinShaders.FullscreenVS, "vs", false, "fullscreen"), false, "vs", 0, 0);
            psPrefilter = new GpuShader(dev, BuiltinShaders.Compile(Prefilter, "ps", true, "bloom-prefilter"), true, "ps", 2, 1);
            psDown = new GpuShader(dev, BuiltinShaders.Compile(Down, "ps", true, "bloom-down"), true, "ps", 2, 1);
            psUp = new GpuShader(dev, BuiltinShaders.Compile(Up, "ps", true, "bloom-up"), true, "ps", 2, 1);
            psFinal = new GpuShader(dev, BuiltinShaders.Compile(Final, "ps", true, "post-final"), true, "ps", 3, 1);
            psCopy = new GpuShader(dev, BuiltinShaders.Compile(Copy, "ps", true, "copy"), true, "ps", 2, 1);
            psBlur = new GpuShader(dev, BuiltinShaders.Compile(Blur, "ps", true, "dof-blur"), true, "ps", 2, 1);
            psDof = new GpuShader(dev, BuiltinShaders.Compile(DofComposite, "ps", true, "dof-composite"), true, "ps", 3, 1);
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
            blurPipe = new GpuPipeline(dev, vs, psBlur, empty, noBlend, bloomT);
            dofPipe = new GpuPipeline(dev, vs, psDof, empty, noBlend, bloomT);
            copyPipe = new GpuPipeline(dev, vs, psCopy, empty, noBlend, bloomT);
            finalState = noBlend; emptyLayout = empty;
            FinalPipe(GpuDevice.BackbufferFormat);
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Params { public Vector4 Texel, P, P2, P3, P4, P5, P6, P7, WbR, WbG, WbB, C0, C1, C2, C3, VignetteColor, ZB; }

        // ---- white balance: the scene lit by a white point moved along the CIE daylight locus (temperature) and across
        // it (tint), adapted back to D65 in CAT02 LMS; one 3x3 for linear sRGB
        static readonly Matrix4x4 SrgbToXyz = new Matrix4x4(0.4124564f, 0.3575761f, 0.1804375f, 0, 0.2126729f, 0.7151522f, 0.0721750f, 0, 0.0193339f, 0.1191920f, 0.9503041f, 0, 0, 0, 0, 1);
        static readonly Matrix4x4 XyzToCat02 = new Matrix4x4(0.7328f, 0.4296f, -0.1624f, 0, -0.7036f, 1.6975f, 0.0061f, 0, 0.0030f, 0.0136f, 0.9834f, 0, 0, 0, 0, 1);
        static Vector3 Mul(in Matrix4x4 m, Vector3 v) => new Vector3(m.M11 * v.X + m.M12 * v.Y + m.M13 * v.Z, m.M21 * v.X + m.M22 * v.Y + m.M23 * v.Z, m.M31 * v.X + m.M32 * v.Y + m.M33 * v.Z);
        static Vector3 LmsOfWhite(float x, float y) => Mul(XyzToCat02, new Vector3(x / y, 1, (1 - x - y) / y));
        static Matrix4x4 WhiteBalanceMatrix(float temperature, float tint)
        {
            if (temperature == 0 && tint == 0) return Matrix4x4.Identity;
            float t1 = temperature / 65f, t2 = tint / 65f;
            float x = 0.31271f - t1 * (t1 < 0 ? 0.1f : 0.05f);
            float y = 2.87f * x - 3f * x * x - 0.27509507f + t2 * 0.05f;   // the CIE daylight locus, then across it
            var d65 = LmsOfWhite(0.31271f, 0.32902f);
            var w = LmsOfWhite(x, y);
            var scale = Matrix4x4.CreateScale(d65 / w);
            // v' = M v with M = toLms⁻¹ · scale · toLms (System.Numerics' product is the plain matrix product of the elements)
            var toLms = Matrix4x4.Multiply(XyzToCat02, SrgbToXyz);
            Matrix4x4.Invert(toLms, out var fromLms);
            return Matrix4x4.Multiply(fromLms, Matrix4x4.Multiply(scale, toLms));
        }


        void Pass(SDL_GPUCommandBuffer* cmd, GpuTexture dst, GpuPipeline pipe, GpuTexture src, GpuTexture src2, in Params p, bool load = false, GpuTexture src3 = null)
        {
            var ct = new SDL_GPUColorTargetInfo { texture = dst.Handle, load_op = load ? SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD : SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, pipe.Handle);
            var b = stackalloc SDL_GPUTextureSamplerBinding[3];
            b[0] = new SDL_GPUTextureSamplerBinding { texture = src.Handle, sampler = linearClamp };
            b[1] = new SDL_GPUTextureSamplerBinding { texture = (src2 ?? src).Handle, sampler = linearClamp };
            b[2] = new SDL_GPUTextureSamplerBinding { texture = (src3 ?? src).Handle, sampler = linearClamp };
            SDL_BindGPUFragmentSamplers(pass, 0, b, src3 != null ? 3u : 2u);
            var pp = p;
            SDL_PushGPUFragmentUniformData(cmd, 0, (IntPtr)(&pp), (uint)sizeof(Params));
            SDL_DrawGPUPrimitives(pass, 3, 1, 0, 0);
            SDL_EndGPURenderPass(pass);
        }

        GpuTexture RunDof(SDL_GPUCommandBuffer* cmd, GpuTexture hdr, in PostSettings s, GpuTexture depth, Vector4 zb)
        {
            int hw = Math.Max(1, hdr.Width / 2), hh = Math.Max(1, hdr.Height / 2);
            if (dofA == null || dofA.Width != hw || dofA.Height != hh)
            {
                dofA?.Dispose(); dofB?.Dispose(); dofOut?.Dispose();
                dofA = GpuTexture.CreateTarget(dev, hw, hh, BloomFormat, sampled: true);
                dofB = GpuTexture.CreateTarget(dev, hw, hh, BloomFormat, sampled: true);
                dofOut = GpuTexture.CreateTarget(dev, hdr.Width, hdr.Height, BloomFormat, sampled: true);
            }
            var p = new Params();
            Pass(cmd, dofA, copyPipe, hdr, null, p);
            // URP's Gaussian max radius (0.5..1.5) scaled to pixels at 1080p; 4 taps each side
            float radiusPx = Math.Clamp(s.DofMaxRadius, 0.5f, 1.5f) * 6f * (hh / 540f);
            float step = radiusPx / 4f;
            p.Texel = new Vector4(step / hw, 0, 0, 0); Pass(cmd, dofB, blurPipe, dofA, null, p);
            p.Texel = new Vector4(0, step / hh, 0, 0); Pass(cmd, dofA, blurPipe, dofB, null, p);
            p.Texel = new Vector4(1f / hdr.Width, 1f / hdr.Height, hdr.Width, hdr.Height);
            p.P = new Vector4(s.DofStart, s.DofEnd, zb.Z, zb.W);
            Pass(cmd, dofOut, dofPipe, hdr, dofA, p, src3: depth);
            return dofOut;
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
        public void Run(SDL_GPUCommandBuffer* cmd, GpuTexture hdr, GpuTexture ldrTarget, in PostSettings s, GpuTexture linearDepthSource = null, Vector4 zBufferParams = default, bool alphaFromDepth = false)
        {
            var depthIn = linearDepthSource;
            if (s.DofOn && linearDepthSource != null && s.DofEnd > 0) hdr = RunDof(cmd, hdr, s, linearDepthSource, zBufferParams);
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
                VignetteColor = new Vector4(s.VignetteColor, 1),
            };
            var wb = WhiteBalanceMatrix(s.WhiteBalanceTemp, s.WhiteBalanceTint);
            f.WbR = new Vector4(wb.M11, wb.M12, wb.M13, 0); f.WbG = new Vector4(wb.M21, wb.M22, wb.M23, 0); f.WbB = new Vector4(wb.M31, wb.M32, wb.M33, 0);
            if (s.SatCurve != null)
            {
                f.P3.W = 1;
                f.C0 = new Vector4(s.SatCurve[0], s.SatCurve[1], s.SatCurve[2], s.SatCurve[3]);
                f.C1 = new Vector4(s.SatCurve[4], s.SatCurve[5], s.SatCurve[6], s.SatCurve[7]);
                f.C2 = new Vector4(s.SatCurve[8], s.SatCurve[9], s.SatCurve[10], s.SatCurve[11]);
                f.C3 = new Vector4(s.SatCurve[12], s.SatCurve[13], s.SatCurve[14], s.SatCurve[15]);
            }
            else f.P3.W = 0;
            // UNORM targets get the sRGB encode here; *_SRGB and float targets take linear values
            f.P.X = IsUnormNonSrgb(ldrTarget.Format) ? 1 : 0;
            f.P.Y = alphaFromDepth && depthIn != null ? 1 : 0;
            f.ZB = zBufferParams;
            Pass(cmd, ldrTarget, FinalPipe(ldrTarget.Format), hdr, bloom, f, src3: depthIn ?? hdr);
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
            dofA?.Dispose(); dofB?.Dispose(); dofOut?.Dispose();
            if (linearClamp != null) SDL_ReleaseGPUSampler(dev.Handle, linearClamp);
        }
    }
}
