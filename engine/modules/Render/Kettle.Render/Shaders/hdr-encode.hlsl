// The last pass for an HDR screen: the picture (linear, 1 = paper white, render-sized, stretched when smaller) with
// the UI over it (its own layer, premultiplied, drawn at paper white), encoded for the swapchain:
//   HDR10: BT.709 → BT.2020 primaries, nits / 10000, the PQ curve (SMPTE ST 2084), for a 10-bit target;
//   scRGB: linear BT.709 where 1.0 is 80 nits, for a 16-bit float target.

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Picture : register(t0, space2);
SDL_COMBINED SamplerState PictureSampler : register(s0, space2);
SDL_COMBINED Texture2D<float4> Ui : register(t1, space2);
SDL_COMBINED SamplerState UiSampler : register(s1, space2);

cbuffer Encode : register(b0, space3)
{
    float4 Params;   // x 1 HDR10, 2 scRGB; y paper white in nits
};

float3 Pq(float3 l)   // l: nits / 10000
{
    const float m1 = 2610.0 / 16384, m2 = 2523.0 / 4096 * 128, c1 = 3424.0 / 4096, c2 = 2413.0 / 4096 * 32, c3 = 2392.0 / 4096 * 32;
    float3 p = pow(saturate(l), m1);
    return pow((c1 + c2 * p) / (1 + c3 * p), m2);
}

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float3 c = max(Picture.Sample(PictureSampler, i.uv).rgb, 0);
    float4 ui = Ui.Sample(UiSampler, i.uv);
    c = c * (1 - ui.a) + ui.rgb;
    float nits = Params.y;
    if (Params.x < 1.5)
    {
        // BT.709 → BT.2020 (ITU-R BT.2087)
        const float3x3 to2020 = float3x3(
            0.6274040, 0.3292820, 0.0433136,
            0.0690970, 0.9195400, 0.0113612,
            0.0163916, 0.0880132, 0.8955950);
        return float4(Pq(mul(to2020, c) * nits / 10000), 1);
    }
    return float4(c * nits / 80, 1);
}
