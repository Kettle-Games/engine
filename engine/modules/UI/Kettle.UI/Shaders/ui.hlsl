// The UI overlay: pixel-space quads with a colour and a coverage texture (the font atlas; a white block for solid
// fills). Colours arrive as sRGB values and are written linear to the sRGB target, so they come out as written.

struct VSIn
{
    [[vk::location(0)]] float2 position : TEXCOORD0;   // SDL's D3D12 back end names every input TEXCOORDn
    [[vk::location(1)]] float2 uv : TEXCOORD1;
    [[vk::location(2)]] float4 color : TEXCOORD2;
};

struct VSOut
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
};

cbuffer Screen : register(b0, space1)
{
    float4 Size;   // xy target size in pixels
};

VSOut VSMain(VSIn i)
{
    VSOut o;
    float2 ndc = i.position / Size.xy * float2(2, -2) + float2(-1, 1);
    o.position = float4(ndc, 0, 1);
    o.uv = i.uv;
    o.color = i.color;
    return o;
}

#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
Texture2D<float4> Atlas : register(t0, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
SamplerState AtlasSampler : register(s0, space2);

float3 ToLinear(float3 s)
{
    return select(s <= 0.04045, s / 12.92, pow((s + 0.055) / 1.055, 2.4));
}

float4 PSMain(VSOut i) : SV_Target0
{
    float coverage = Atlas.Sample(AtlasSampler, i.uv).r;
    return float4(ToLinear(i.color.rgb), i.color.a * coverage);
}
