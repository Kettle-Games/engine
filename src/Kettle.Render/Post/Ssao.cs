using System;
using System.Numerics;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Render
{
    /// <summary>What URP's SSAO renderer feature asks for (Bards: intensity 0.25, radius 0.5 m, half resolution, falloff 100 m).</summary>
    public struct SsaoSettings
    {
        public bool Enabled;
        public float Intensity, Radius, Falloff, DirectStrength;
        public bool Downsample;
        public int Samples;
    }

    /// <summary>Screen-space ambient occlusion from the depth buffer, applied over the opaque colour (like URP's
    /// "after opaque" mode): normals from depth, an Alchemy-style hemisphere estimator (McGuire et al. 2011) at half
    /// resolution, a depth-aware separable blur, then a multiply onto the HDR colour.</summary>
    public unsafe sealed class Ssao : IDisposable
    {
        readonly GpuDevice dev;
        readonly GpuShader vs, psAo, psBlur, psApply;
        readonly GpuPipeline aoPipe, blurPipe, applyPipe;
        readonly SDL_GPUSampler* pointClamp, linearClamp;
        GpuTexture aoA, aoB;
        const SDL_GPUTextureFormat AoFormat = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_R16G16_FLOAT;   // r = ao, g = linear depth (for the blur)

        [StructLayout(LayoutKind.Sequential)]
        struct Params { public Vector4 Texel, Proj, ZBuffer, P, P2; }

        const string Common = @"
cbuffer P : register(b0, space3) { float4 _Texel; float4 _Proj; float4 _ZBuffer; float4 _P; float4 _P2; };
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
float Eye(float d) { return 1.0 / (_ZBuffer.z * d + _ZBuffer.w); }
// instanced stereo (_P2.z = 1): the images hold both eyes side by side; each half is worked as its own image.
// Local: the UV within the pixel's eye (and which eye); Tex: a UV within that eye -> the texture's UV, clamped to the
// eye's half as a clamp-to-edge sampler would clamp at an image's edges (_P2.w = half a texel of one eye).
static float kSide;
float2 Local(float2 uv) { if (_P2.z > 0) { kSide = uv.x >= 0.5 ? 1 : 0; uv.x = uv.x * 2 - kSide; } return uv; }
float2 Tex(float2 l) { return _P2.z > 0 ? float2((clamp(l.x, _P2.w, 1 - _P2.w) + kSide) * 0.5, l.y) : l; }
";
        // _Texel: full-res depth texel (xy) and size (zw), of one eye in stereo; _Proj: 1/P00, 1/P11, P00, P11;
        // _P: radius, intensity, falloff distance, sample count; _P2.xy: AO target size, z: stereo, w: see Tex
        const string Ao = Common + @"
Texture2D _Depth : register(t0, space2); SamplerState _DepthS : register(s0, space2);
float RawAt(float2 uv) { return _Depth.SampleLevel(_DepthS, Tex(uv), 0).r; }
float3 PosAt(float2 uv, float eye) { return float3((uv.x * 2 - 1) * _Proj.x, (1 - uv.y * 2) * _Proj.y, 1) * eye; }
float3 PosUV(float2 uv) { return PosAt(uv, Eye(RawAt(uv))); }
float4 ps(VOut i) : SV_Target {
    float2 uv = Local(i.uv);
    float2 px = i.pos.xy - float2(kSide * _P2.x * 0.5, 0);   // the pixel within its eye (the noise pattern per eye)
    float raw = RawAt(uv);
    if (raw <= 1e-7) return float4(1, 60000, 0, 1);
    float eye = Eye(raw);
    float3 p = PosAt(uv, eye);
    // normal from the closer neighbour on each axis (no smearing across silhouettes)
    float2 t = _Texel.xy;
    float3 r = PosUV(uv + float2(t.x, 0)) - p, l = p - PosUV(uv - float2(t.x, 0));
    float3 u = PosUV(uv - float2(0, t.y)) - p, d = p - PosUV(uv + float2(0, t.y));
    float3 dx = abs(r.z) < abs(l.z) ? r : l, dy = abs(u.z) < abs(d.z) ? u : d;
    float3 n = normalize(cross(dy, dx));
    if (dot(n, p) > 0) n = -n;
    float noise = frac(52.9829189 * frac(dot(px, float2(0.06711056, 0.00583715))));
    int count = (int)_P.w;
    float radius = _P.x, acc = 0;
    [loop] for (int k = 0; k < count; k++)
    {
        // spherical Fibonacci directions, rotated per pixel, into the normal's hemisphere
        float fk = (k + 0.5) / count;
        float phi = 6.2831853 * frac(k * 0.618034 + noise);
        float z = 1 - 2 * fk, s = sqrt(saturate(1 - z * z));
        float3 dir = float3(cos(phi) * s, sin(phi) * s, z);
        if (dot(dir, n) < 0) dir = -dir;
        float len = lerp(0.15, 1.0, frac(fk + noise * 0.37));
        float3 q = p + dir * (radius * len * len);
        float2 quv = float2(q.x / (q.z * _Proj.x) * 0.5 + 0.5, 0.5 - q.y / (q.z * _Proj.y) * 0.5);
        if (any(quv < 0) || any(quv > 1)) continue;
        float3 v = PosUV(quv) - p;
        acc += max(dot(v, n) - 0.002 * eye, 0) / (dot(v, v) + 0.0001) * step(dot(v, v), radius * radius * 4);
    }
    float occl = acc * radius / max(count, 1);
    float fade = saturate(1 - eye / max(_P.z, 1e-3));
    float ao = 1 - saturate(occl * _P.y * 2 * fade);
    return float4(ao, eye, 0, 1);
}";
        // depth-aware 5-tap blur along _Texel.xy (one AO texel)
        const string Blur = Common + @"
Texture2D _Ao : register(t0, space2); SamplerState _AoS : register(s0, space2);
float4 ps(VOut i) : SV_Target {
    float2 uv = Local(i.uv);
    float2 c = _Ao.SampleLevel(_AoS, Tex(uv), 0).rg;
    float sum = c.r * 2, w = 2;
    [unroll] for (int k = -2; k <= 2; k++)
    {
        if (k == 0) continue;
        float2 s = _Ao.SampleLevel(_AoS, Tex(uv + _Texel.xy * k), 0).rg;
        float ww = exp(-abs(s.g - c.g) / max(c.g * 0.05, 0.01)) * (k == 1 || k == -1 ? 1.0 : 0.5);
        sum += s.r * ww; w += ww;
    }
    return float4(sum / w, c.g, 0, 1);
}";
        // multiply onto the colour (blend DstColor × Zero)
        const string Apply = Common + @"
Texture2D _Ao : register(t0, space2); SamplerState _AoS : register(s0, space2);
float4 ps(VOut i) : SV_Target { float a = _Ao.SampleLevel(_AoS, Tex(Local(i.uv)), 0).r; return float4(a, a, a, 1); }";

        public Ssao(GpuDevice dev, SDL_GPUTextureFormat colorFormat)
        {
            this.dev = dev;
            vs = new GpuShader(dev, BuiltinShaders.Compile(BuiltinShaders.FullscreenVS, "vs", false, "fullscreen"), false, "vs", 0, 0);
            psAo = new GpuShader(dev, BuiltinShaders.Compile(Ao, "ps", true, "ssao"), true, "ps", 1, 1);
            psBlur = new GpuShader(dev, BuiltinShaders.Compile(Blur, "ps", true, "ssao-blur"), true, "ps", 1, 1);
            psApply = new GpuShader(dev, BuiltinShaders.Compile(Apply, "ps", true, "ssao-apply"), true, "ps", 1, 1);
            var empty = new VertexLayout { Attributes = Array.Empty<SDL_GPUVertexAttribute>(), Buffers = Array.Empty<SDL_GPUVertexBufferDescription>() };
            var plain = new RenderState { Cull = CullMode.Off, ZTest = CompareFunc.Disabled, ColorMask = 15, SrcColor = BlendFactor.One, SrcAlpha = BlendFactor.One };
            var mul = plain; mul.Blend = true; mul.SrcColor = BlendFactor.DstColor; mul.DstColor = BlendFactor.Zero; mul.SrcAlpha = BlendFactor.Zero; mul.DstAlpha = BlendFactor.One; mul.ColorMask = 14;
            var aoT = new TargetFormats { Color0 = AoFormat, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 };
            aoPipe = new GpuPipeline(dev, vs, psAo, empty, plain, aoT);
            blurPipe = new GpuPipeline(dev, vs, psBlur, empty, plain, aoT);
            applyPipe = new GpuPipeline(dev, vs, psApply, empty, mul, new TargetFormats { Color0 = colorFormat, ColorCount = 1, Depth = SDL_GPUTextureFormat.SDL_GPU_TEXTUREFORMAT_INVALID, Samples = SDL_GPUSampleCount.SDL_GPU_SAMPLECOUNT_1 });
            pointClamp = Sampler(SDL_GPUFilter.SDL_GPU_FILTER_NEAREST);
            linearClamp = Sampler(SDL_GPUFilter.SDL_GPU_FILTER_LINEAR);
        }

        SDL_GPUSampler* Sampler(SDL_GPUFilter f)
        {
            var sci = new SDL_GPUSamplerCreateInfo
            {
                min_filter = f, mag_filter = f, mipmap_mode = SDL_GPUSamplerMipmapMode.SDL_GPU_SAMPLERMIPMAPMODE_NEAREST,
                address_mode_u = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_v = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
                address_mode_w = SDL_GPUSamplerAddressMode.SDL_GPU_SAMPLERADDRESSMODE_CLAMP_TO_EDGE,
            };
            return SDL_CreateGPUSampler(dev.Handle, &sci);
        }

        /// <summary>Computes AO from `depth` (the camera's depth buffer, reversed Z) and multiplies it onto `color`.
        /// `projection` is the camera's GL projection; zBufferParams are Unity's _ZBufferParams for it.
        /// `stereo`: depth and colour hold two eyes side by side (instanced stereo); each half is its own image.</summary>
        public void Run(SDL_GPUCommandBuffer* cmd, GpuTexture depth, GpuTexture color, Matrix4x4 projection, Vector4 zBufferParams, in SsaoSettings s, bool stereo = false)
        {
            int div = s.Downsample ? 2 : 1;
            int w = Math.Max(1, color.Width / div), h = Math.Max(1, color.Height / div);
            if (aoA == null || aoA.Width != w || aoA.Height != h)
            {
                aoA?.Dispose(); aoB?.Dispose();
                aoA = GpuTexture.CreateTarget(dev, w, h, AoFormat, sampled: true, name: "SSAO A");
                aoB = GpuTexture.CreateTarget(dev, w, h, AoFormat, sampled: true, name: "SSAO B");
            }
            float p00 = projection.M11, p11 = projection.M22;
            int eyes = stereo ? 2 : 1;
            int dw = depth.Width / eyes, aw = w / eyes;   // one eye's widths
            var p = new Params
            {
                Texel = new Vector4(1f / dw, 1f / depth.Height, dw, depth.Height),
                Proj = new Vector4(1f / p00, 1f / p11, p00, p11),
                ZBuffer = zBufferParams,
                P = new Vector4(Math.Max(0.01f, s.Radius), s.Intensity, s.Falloff, Math.Clamp(s.Samples, 2, 16)),
                P2 = new Vector4(w, h, stereo ? 1 : 0, 0.5f / dw),
            };
            Pass(cmd, aoA, aoPipe, depth, pointClamp, p);
            p.P2.W = 0.5f / aw;
            p.Texel = new Vector4(1f / aw, 0, 0, 0); Pass(cmd, aoB, blurPipe, aoA, pointClamp, p);
            p.Texel = new Vector4(0, 1f / h, 0, 0); Pass(cmd, aoA, blurPipe, aoB, pointClamp, p);
            Pass(cmd, color, applyPipe, aoA, linearClamp, p, load: true);
        }

        void Pass(SDL_GPUCommandBuffer* cmd, GpuTexture dst, GpuPipeline pipe, GpuTexture src, SDL_GPUSampler* sampler, in Params p, bool load = false)
        {
            var ct = new SDL_GPUColorTargetInfo { texture = dst.Handle, load_op = load ? SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD : SDL_GPULoadOp.SDL_GPU_LOADOP_DONT_CARE, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE };
            var pass = SDL_BeginGPURenderPass(cmd, &ct, 1, null);
            SDL_BindGPUGraphicsPipeline(pass, pipe.Handle);
            var b = new SDL_GPUTextureSamplerBinding { texture = src.Handle, sampler = sampler };
            SDL_BindGPUFragmentSamplers(pass, 0, &b, 1);
            var pp = p;
            SDL_PushGPUFragmentUniformData(cmd, 0, (IntPtr)(&pp), (uint)sizeof(Params));
            SDL_DrawGPUPrimitives(pass, 3, 1, 0, 0);
            SDL_EndGPURenderPass(pass);
        }

        public void Dispose()
        {
            aoA?.Dispose(); aoB?.Dispose();
            aoPipe.Dispose(); blurPipe.Dispose(); applyPipe.Dispose();
            vs.Dispose(); psAo.Dispose(); psBlur.Dispose(); psApply.Dispose();
            SDL_ReleaseGPUSampler(dev.Handle, pointClamp); SDL_ReleaseGPUSampler(dev.Handle, linearClamp);
        }
    }
}
