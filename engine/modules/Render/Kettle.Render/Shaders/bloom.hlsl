// Bloom, one pass of the chain each draw (Params.w): 0 keeps what is above the threshold (soft knee) at half size,
// 1 shrinks by half with a 13-tap filter, 2 grows back with a 3×3 tent, mixed with the level above by scatter.

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Source : register(t0, space2);
SDL_COMBINED SamplerState SourceSampler : register(s0, space2);
SDL_COMBINED Texture2D<float4> Above : register(t1, space2);         // upsampling: this level's own downsample
SDL_COMBINED SamplerState AboveSampler : register(s1, space2);

cbuffer Bloom : register(b0, space3)
{
    float4 Params;   // x threshold, y knee, z scatter, w mode
    float4 Texel;    // xy one source texel in uv
};

float3 S(float2 uv) { return Source.SampleLevel(SourceSampler, uv, 0).rgb; }

float3 Down(float2 uv)
{
    float2 t = Texel.xy;
    float3 a = S(uv + t * float2(-2, -2)), b = S(uv + t * float2(0, -2)), c = S(uv + t * float2(2, -2));
    float3 d = S(uv + t * float2(-1, -1)), e = S(uv + t * float2(1, -1));
    float3 f = S(uv + t * float2(-2, 0)), g = S(uv), h = S(uv + t * float2(2, 0));
    float3 j = S(uv + t * float2(-1, 1)), k = S(uv + t * float2(1, 1));
    float3 l = S(uv + t * float2(-2, 2)), m = S(uv + t * float2(0, 2)), n = S(uv + t * float2(2, 2));
    return (d + e + j + k) * 0.125 + (a + c + l + n) * 0.03125 + (b + f + h + m) * 0.0625 + g * 0.125;
}

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float mode = Params.w;
    if (mode < 0.5)
    {
        float3 c = Down(i.uv);
        c = min(c, 64);   // one hot pixel shouldn't flood the screen
        float bright = max(c.r, max(c.g, c.b));
        float soft = clamp(bright - Params.x + Params.y, 0, 2 * Params.y);
        soft = soft * soft / (4 * Params.y + 1e-4);
        float keep = max(soft, bright - Params.x) / max(bright, 1e-4);
        return float4(c * keep, 1);
    }
    if (mode < 1.5) return float4(Down(i.uv), 1);
    float2 t = Texel.xy;
    float3 up = S(i.uv) * 4
        + (S(i.uv + float2(t.x, 0)) + S(i.uv - float2(t.x, 0)) + S(i.uv + float2(0, t.y)) + S(i.uv - float2(0, t.y))) * 2
        + S(i.uv + t) + S(i.uv - t) + S(i.uv + float2(t.x, -t.y)) + S(i.uv + float2(-t.x, t.y));
    up /= 16;
    float3 here = Above.SampleLevel(AboveSampler, i.uv, 0).rgb;
    return float4(lerp(here, up, Params.z), 1);
}
