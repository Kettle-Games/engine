// Bards' foliage, the shadow pass: placed as the colour pass places it (foliage.hlsli: wind, flutter, push), its
// leaf cards turned toward the sun so a card's shadow is as full as the card, cut out by the dab atlas's alpha.
// SDL3 GPU bindings: vertex storage at space0, uniforms at space1; the atlas at t0 space2, the cut-out at b0 space3.

#include "foliage.hlsli"

struct VSIn
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(2)]] float2 uv : TEXCOORD2;
};

cbuffer Object : register(b0, space1)
{
    row_major float4x4 Model;
    row_major float4x4 ViewProjection;   // the cascade's light view-projection
    row_major float4x4 NormalMatrix;
};

#ifdef __spirv__
#define SDL_COMBINED [[vk::combinedImageSampler]]
#else
#define SDL_COMBINED
#endif
SDL_COMBINED Texture2D BaseMap : register(t0, space2);
SDL_COMBINED SamplerState BaseSampler : register(s0, space2);

cbuffer FoliageShadow : register(b0, space3)
{
    float4 Bark, Mark;
    float4 Look;        // x alpha cutoff, w 1 leaves / 0 bark / 2 flat
    float4 DrawFade, ShadowTint;
};

struct ShadowOut
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

ShadowOut VSMain(VSIn i, uint vertex : SV_VertexID, uint instance : SV_InstanceID)
{
    Instance at = Instances[InstanceParams.x + instance];
    ShadowOut o;
    o.position = mul(float4(FoliageWorld(at, i.position, ExtraAt(vertex)), 1), ViewProjection);
    o.uv = i.uv;
    return o;
}

void PSMain(ShadowOut i)
{
    if (abs(Look.w - 1) < 0.5) clip(BaseMap.Sample(BaseSampler, float2(i.uv.x, 1 - i.uv.y)).a - Look.x);
}
