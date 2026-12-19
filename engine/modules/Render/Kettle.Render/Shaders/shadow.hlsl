// Shadow casters: depth only, from the sun, one cascade's tile of the shadow atlas at a time.
// SDL3 GPU bindings: vertex uniforms at space1. The fragment stage writes nothing (depth comes from the rasterizer).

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

float4 VSMain(VSIn i) : SV_Position
{
    return mul(mul(float4(i.position, 1), Model), ViewProjection);
}

void PSMain() { }
