// HDR → the picture, in URP's order: depth of field, bloom, exposure, white balance, contrast, colour filter,
// split toning, hue shift, saturation, tonemapping, vignette, then a dither as it becomes 8-bit sRGB (the target
// encodes; the dither hides banding in slow gradients). For an HDR screen (VignetteShape.w > 0) the picture stays
// linear and 16-bit, with 1 = paper white and highlights up to the screen's peak; hdr-encode.hlsl encodes it.

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Hdr : register(t0, space2);
SDL_COMBINED SamplerState HdrSampler : register(s0, space2);
SDL_COMBINED Texture2D<float4> BloomTex : register(t1, space2);      // the bloom chain's top (black when off)
SDL_COMBINED SamplerState BloomSampler : register(s1, space2);
SDL_COMBINED Texture2D<float4> Blurred : register(t2, space2);       // depth of field: rgb × coc, coc (when on)
SDL_COMBINED SamplerState BlurredSampler : register(s2, space2);
SDL_COMBINED Texture2D<float> Depth : register(t3, space2);
SDL_COMBINED SamplerState DepthSampler : register(s3, space2);

cbuffer Post : register(b0, space3)
{
    float4 Grade;            // x exposure (linear), y contrast (1 neutral), z saturation (1 neutral), w hue shift (turns)
    float4 Filter;           // rgb colour filter × white balance, w tonemap (0 none, 1 neutral, 2 ACES)
    float4 SplitShadows;     // rgb (0.5 neutral), w balance (-1 to 1)
    float4 SplitHighlights;  // rgb, w split toning on
    float4 BloomTint;        // rgb tint × intensity, w bloom on
    float4 VignetteColor;    // rgb, w intensity
    float4 VignetteShape;    // xy centre, z smoothness, w HDR screen: its peak over paper white (0: SDR)
    float4 Dof;              // x on, y dither offset, z write sRGB-encoded values (for FSR), w the background's alpha (below 1: a camera's texture cleared see-through)
    float4 DofRange;         // x near clip, y far clip, z blur starts, w full blur (metres)
};

float3 Aces(float3 x)
{
    // Narkowicz's fit of the ACES film curve
    return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
}

float3 Neutral(float3 c)
{
    // Khronos PBR Neutral: keeps hues and base colours, compresses only near white
    const float start = 0.76, desaturation = 0.15;
    float x = min(c.r, min(c.g, c.b));
    float offset = x < 0.08 ? x - 6.25 * x * x : 0.04;
    c -= offset;
    float peak = max(c.r, max(c.g, c.b));
    if (peak < start) return c;
    float d = 1 - start;
    float newPeak = 1 - d * d / (peak + d - start);
    c *= newPeak / peak;
    float g = 1 - 1 / (desaturation * (peak - newPeak) + 1);
    return lerp(c, newPeak.xxx, g);
}

// A shoulder from 0.76 (where Khronos PBR Neutral's starts) that reaches a chosen top as m grows without end
float Shoulder(float m, float top)
{
    const float start = 0.76;
    if (m < start) return m;
    float d = top - start;
    return top - d * d / (m + d - start);
}

float3 SoftLight(float3 a, float3 b)
{
    // W3C soft light: b over a, 0.5 changes nothing
    float3 d = select(a <= 0.25, ((16 * a - 12) * a + 4) * a, sqrt(a));
    return select(b <= 0.5, a - (1 - 2 * b) * a * (1 - a), a + (2 * b - 1) * (d - a));
}

float3 RgbToHsv(float3 c)
{
    float4 k = float4(0, -1.0 / 3, 2.0 / 3, -1);
    float4 p = c.g < c.b ? float4(c.bg, k.wz) : float4(c.gb, k.xy);
    float4 q = c.r < p.x ? float4(p.xyw, c.r) : float4(c.r, p.yzx);
    float d = q.x - min(q.w, q.y);
    return float3(abs(q.z + (q.w - q.y) / (6 * d + 1e-6)), d / (q.x + 1e-6), q.x);
}

float3 HsvToRgb(float3 c)
{
    float3 p = abs(frac(c.xxx + float3(1, 2.0 / 3, 1.0 / 3)) * 6 - 3);
    return c.z * lerp(1, saturate(p - 1), c.y);
}

float ToSrgb(float x) { return x <= 0.0031308 ? x * 12.92 : 1.055 * pow(x, 1 / 2.4) - 0.055; }
float ToLinear(float x) { return x <= 0.04045 ? x / 12.92 : pow((x + 0.055) / 1.055, 2.4); }

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float4 scene = Hdr.Sample(HdrSampler, i.uv);
    float3 c = scene.rgb;
    // a camera's texture cleared see-through: opaque where anything wrote depth, the clear's alpha elsewhere
    // (from the depth, not the scene's alpha, which TAA and MSAA resolves don't keep)
    float alpha = Dof.w < 1 && Depth.SampleLevel(DepthSampler, i.uv, 0) >= 1 ? Dof.w : 1;
    if (Dof.x > 0)
    {
        // far blur: the blurred picture was weighted by each pixel's circle of confusion, so what is in focus never
        // spreads into it; this pixel's own circle decides how much of it to take, so nothing spreads onto what is
        float4 b = Blurred.Sample(BlurredSampler, i.uv);
        float d = Depth.SampleLevel(DepthSampler, i.uv, 0);
        float z = DofRange.x * DofRange.y / (DofRange.y - d * (DofRange.y - DofRange.x));
        float coc = saturate((z - DofRange.z) / max(DofRange.w - DofRange.z, 1e-3));
        if (b.a > 1e-3) c = lerp(c, b.rgb / b.a, coc);
    }
    if (BloomTint.w > 0) c += BloomTex.Sample(BloomSampler, i.uv).rgb * BloomTint.rgb;

    c *= Grade.x;
    // contrast in log space round middle grey, so it pivots where the eye expects
    if (Grade.y != 1)
    {
        const float grey = log2(0.18);
        c = exp2((log2(max(c, 1e-6)) - grey) * Grade.y + grey);
    }
    c *= Filter.rgb;
    c = max(c, 0);
    if (SplitHighlights.w > 0)
    {
        // in a perceptual space, as an artist sees it
        float3 g = pow(c, 1 / 2.2);
        float t = saturate(Luma(saturate(g)) + SplitShadows.w);
        g = SoftLight(g, lerp(0.5, SplitShadows.rgb, 1 - t));
        g = SoftLight(g, lerp(0.5, SplitHighlights.rgb, t));
        c = pow(max(g, 0), 2.2);
    }
    if (Grade.w != 0)
    {
        float3 hsv = RgbToHsv(c);
        hsv.x = frac(hsv.x + Grade.w);
        c = HsvToRgb(hsv);
    }
    float l = Luma(c);
    c = max(l + (c - l) * Grade.z, 0);

    float top = VignetteShape.w;
    if (top > 0)
    {
        // HDR: the SDR curve's picture, brightened where it is bright by how much more a shoulder to the screen's
        // peak keeps than one to paper white (1 below the shoulder, so dark and mid tones are SDR's exactly; hues
        // and saturation stay SDR's, as every channel is scaled alike)
        float m = max(c.r, max(c.g, c.b));
        if (Filter.w > 0.5)
        {
            float3 sdr = Filter.w > 1.5 ? Aces(c) : Neutral(c);
            c = saturate(sdr) * (Shoulder(m, top) / max(Shoulder(m, 1), 1e-4));
        }
        else c = min(max(c, 0), top);
    }
    else
    {
        if (Filter.w > 1.5) c = Aces(c);
        else if (Filter.w > 0.5) c = Neutral(c);
        c = saturate(c);
    }

    if (VignetteColor.w > 0)
    {
        float2 d = abs(i.uv - VignetteShape.xy) * VignetteColor.w;
        float v = pow(saturate(1 - dot(d, d)), VignetteShape.z * 5 + 1e-3);
        c *= lerp(VignetteColor.rgb, 1, v);
    }

    if (top > 0) return float4(c, alpha);   // 16-bit linear: no banding to hide

    // triangular noise of one 8-bit step, in sRGB
    float2 p = i.position.xy + Dof.y * float2(47.0, 17.0);
    float n1 = frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453);
    float n2 = frac(sin(dot(p, float2(39.3468, 11.1353))) * 24634.6345);
    float3 s = float3(ToSrgb(c.r), ToSrgb(c.g), ToSrgb(c.b)) + (n1 + n2 - 1) / 255.0;
    s = saturate(s);
    // upscaling next: FSR reads sRGB-encoded values from a plain 8-bit target (and dithers itself)
    if (Dof.z > 0) return float4(saturate(float3(ToSrgb(c.r), ToSrgb(c.g), ToSrgb(c.b))), alpha);
    return float4(ToLinear(s.r), ToLinear(s.g), ToLinear(s.b), alpha);
}
