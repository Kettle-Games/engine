// HDR → the picture: exposure and ACES (Narkowicz's fit), written to an sRGB target (the hardware encodes).
// A full-screen triangle from the vertex index; no vertex buffer.

struct VSOut
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

VSOut VSMain(uint id : SV_VertexID)
{
    VSOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv;
    o.position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
Texture2D<float4> Hdr : register(t0, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
SamplerState HdrSampler : register(s0, space2);

cbuffer Tonemap : register(b0, space3)
{
    float4 Settings;   // x exposure
};

float3 Aces(float3 x)
{
    return saturate((x * (2.51 * x + 0.03)) / (x * (2.43 * x + 0.59) + 0.14));
}

float4 PSMain(VSOut i) : SV_Target0
{
    float3 c = Hdr.Sample(HdrSampler, i.uv).rgb * Settings.x;
    return float4(Aces(c), 1);
}
