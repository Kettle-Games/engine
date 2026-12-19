// Billboards (particles): world-space quads built on the CPU facing the camera, each corner with its colour. Unlit:
// the texture times the colour, alpha-blended over the lit scene and fogged like it. Writes linear HDR.
// SDL3 GPU bindings: vertex uniforms at space1; fragment textures at space2, uniforms at space3.

struct VSIn
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float2 uv : TEXCOORD1;
    [[vk::location(2)]] float4 color : TEXCOORD2;
};

struct VSOut
{
    float4 position : SV_Position;
    float3 world : TEXCOORD0;
    float2 uv : TEXCOORD1;
    float4 color : TEXCOORD2;
};

cbuffer View : register(b0, space1)
{
    row_major float4x4 ViewProjection;
};

VSOut VSMain(VSIn i)
{
    VSOut o;
    o.position = mul(float4(i.position, 1), ViewProjection);
    o.world = i.position;
    o.uv = i.uv;
    o.color = i.color;
    return o;
}

#ifdef __spirv__
#define SDL_COMBINED [[vk::combinedImageSampler]]
#else
#define SDL_COMBINED
#endif

SDL_COMBINED Texture2D Picture : register(t0, space2);
SDL_COMBINED SamplerState PictureSampler : register(s0, space2);

cbuffer Fog : register(b0, space3)
{
    float4 CameraPosition;
    float4 FogColor;        // linear rgb, w how much (0: no fog)
    float4 FogParams;       // x mode (1 linear, 2 exp, 3 exp²), y start, z end, w density
};

float4 PSMain(VSOut i) : SV_Target
{
    float4 c = Picture.Sample(PictureSampler, i.uv) * i.color;
    if (FogColor.w > 0)
    {
        float dist = distance(i.world, CameraPosition.xyz);
        float f = FogParams.x < 1.5 ? saturate((dist - FogParams.y) / max(FogParams.z - FogParams.y, 1e-3))
                : FogParams.x < 2.5 ? 1 - exp(-FogParams.w * dist)
                : 1 - exp(-(FogParams.w * dist) * (FogParams.w * dist));
        c.rgb = lerp(c.rgb, FogColor.rgb, f * FogColor.w);
    }
    return c;
}
