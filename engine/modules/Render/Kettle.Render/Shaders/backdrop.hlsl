// The backdrop under frosted UI: the finished picture shrunk to a quarter (each pixel the mean of a 4×4 block, from
// four bilinear taps), then blurred across and down with a 25-tap Gaussian (σ 4.125 texels, thirteen bilinear taps).
// Params.x: 0 shrink, 1 across, 2 down.

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Source : register(t0, space2);
SDL_COMBINED SamplerState SourceSampler : register(s0, space2);

cbuffer Backdrop : register(b0, space3)
{
    float4 Params;   // x mode, zw one source texel in uv
};

float3 S(float2 uv) { return Source.SampleLevel(SourceSampler, uv, 0).rgb; }

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float2 t = Params.zw;
    if (Params.x < 0.5)
        return float4((S(i.uv + t * float2(-1, -1)) + S(i.uv + t * float2(1, -1)) + S(i.uv + t * float2(-1, 1)) + S(i.uv + t * float2(1, 1))) * 0.25, 1);
    float2 d = Params.x < 1.5 ? float2(t.x, 0) : float2(0, t.y);
    // weights of a σ 4.125 Gaussian over -12..12, pairs merged into one bilinear tap each: the spread of Bards' own
    // frost blur (dual Kawase, 4 levels down and back up to the quarter at spread 1.2: σ ≈ 16.5 screen px)
    const float w0 = 0.09694, w1 = 0.18033, w2 = 0.13500, w3 = 0.08016, w4 = 0.03776, w5 = 0.01410, w6 = 0.00418;
    const float o1 = 1.47798, o2 = 3.44876, o3 = 5.41989, o4 = 7.39156, o5 = 9.36394, o6 = 11.33719;
    float3 c = S(i.uv) * w0;
    c += (S(i.uv + d * o1) + S(i.uv - d * o1)) * w1;
    c += (S(i.uv + d * o2) + S(i.uv - d * o2)) * w2;
    c += (S(i.uv + d * o3) + S(i.uv - d * o3)) * w3;
    c += (S(i.uv + d * o4) + S(i.uv - d * o4)) * w4;
    c += (S(i.uv + d * o5) + S(i.uv - d * o5)) * w5;
    c += (S(i.uv + d * o6) + S(i.uv - d * o6)) * w6;
    return float4(c / (w0 + 2 * (w1 + w2 + w3 + w4 + w5 + w6)), 1);
}
