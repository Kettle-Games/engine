// The backdrop under frosted UI: the finished picture shrunk to a quarter (each pixel the mean of a 4×4 block, from
// four bilinear taps), then blurred across and down with a 13-tap Gaussian (σ 3 texels, seven bilinear taps).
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
    // weights of a σ 3 Gaussian over -6..6, pairs merged into one bilinear tap each
    const float w0 = 0.13702, w1 = 0.23934, w2 = 0.13944, w3 = 0.05271;
    const float o1 = 1.45843, o2 = 3.40398, o3 = 5.35181;
    float3 c = S(i.uv) * w0;
    c += (S(i.uv + d * o1) + S(i.uv - d * o1)) * w1;
    c += (S(i.uv + d * o2) + S(i.uv - d * o2)) * w2;
    c += (S(i.uv + d * o3) + S(i.uv - d * o3)) * w3;
    return float4(c / (w0 + 2 * (w1 + w2 + w3)), 1);
}
