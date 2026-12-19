// Instanced shadow casters: shadow.hlsl's depth-only pass with each copy placed by its own matrix (instance.hlsli).
// SDL3 GPU bindings: vertex storage at space0, uniforms at space1.

#include "instance.hlsli"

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

float4 VSMain(VSIn i, uint instance : SV_InstanceID) : SV_Position
{
    return mul(float4(InstancePoint(Instances[InstanceParams.x + instance], i.position), 1), ViewProjection);
}

void PSMain() { }
