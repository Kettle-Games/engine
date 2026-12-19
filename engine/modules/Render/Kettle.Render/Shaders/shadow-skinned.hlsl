// Skinned shadow casters: shadow.hlsl's depth-only pass with each vertex bent by its bones first (skin.hlsli).
// SDL3 GPU bindings: vertex storage at space0, uniforms at space1.

#include "skin.hlsli"

struct VSIn
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
};

cbuffer Object : register(b0, space1)
{
    row_major float4x4 Model;
    row_major float4x4 ViewProjection;   // the cascade's light view-projection
    row_major float4x4 NormalMatrix;
};

float4 VSMain(VSIn i, uint vertex : SV_VertexID) : SV_Position
{
    float4 p = mul(float4(i.position, 1), SkinMatrix(vertex));
    return mul(mul(float4(p.xyz, 1), Model), ViewProjection);
}

void PSMain() { }
