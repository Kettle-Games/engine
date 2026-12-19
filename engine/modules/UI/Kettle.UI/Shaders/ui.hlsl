// The UI overlay: pixel-space quads with a colour and a coverage texture (the font atlas; a white block for solid
// fills). Colours arrive as sRGB values and are written linear to the sRGB target, so they come out as written.
// Pictures (the editor's thumbnails) are colour: a quad whose u is 2 or more samples the pictures atlas at uv - 2,
// tinted by its colour.
// Glass (a Frost panel) has u of -1 or less: the backdrop seam. u = -(1 + x / width) - 2q, v = -(1 + y / height),
// where q (0..63) is the panel's own alpha in 64ths and x, y where the point is on the canvas. With the renderer's
// blurred picture bound (Size.z = 1), the panel is that blur at its point with the tint laid over it by q/63, and its
// colour's alpha (q/63 inside, fading to 0 at the rounded edges) gives how much of the panel covers the pixel.
// Without it, a plain fill: the atlas sampler clamps to its white corner.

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
    float backdrop : TEXCOORD1;
};

cbuffer Screen : register(b0, space1)
{
    float4 Size;   // xy target size in pixels; z 1 when the blurred backdrop is bound
};

VSOut VSMain(VSIn i)
{
    VSOut o;
    float2 ndc = i.position / Size.xy * float2(2, -2) + float2(-1, 1);
    o.position = float4(ndc, 0, 1);
    o.uv = i.uv;
    o.color = i.color;
    o.backdrop = Size.z;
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
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
Texture2D<float4> Pictures : register(t1, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
SamplerState PicturesSampler : register(s1, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
Texture2D<float4> Backdrop : register(t2, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
SamplerState BackdropSampler : register(s2, space2);

float3 ToLinear(float3 s)
{
    return select(s <= 0.04045, s / 12.92, pow((s + 0.055) / 1.055, 2.4));
}

float4 PSMain(VSOut i) : SV_Target0
{
    if (i.uv.x >= 2)
    {
        float4 p = Pictures.SampleLevel(PicturesSampler, i.uv - float2(2, 0), 0);   // an sRGB texture: already linear
        return float4(p.rgb * ToLinear(i.color.rgb), p.a * i.color.a);
    }
    if (i.uv.x <= -1 && i.backdrop > 0.5)
    {
        float t = -i.uv.x - 1;
        float q = floor(t * 0.5);
        float2 at = float2(t - 2 * q, -i.uv.y - 1);
        float tint = q / 63;
        float3 behind = Backdrop.SampleLevel(BackdropSampler, at, 0).rgb;   // linear already
        float cover = tint > 0 ? saturate(i.color.a / tint) : step(0.001, i.color.a);
        return float4(lerp(behind, ToLinear(i.color.rgb), tint), cover);
    }
    float coverage = Atlas.Sample(AtlasSampler, i.uv).r;
    return float4(ToLinear(i.color.rgb), i.color.a * coverage);
}
