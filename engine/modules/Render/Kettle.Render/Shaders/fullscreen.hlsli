// Shared by the full-screen passes: a triangle from the vertex index (no vertex buffer), and SDL's binding helper.

#ifndef KETTLE_FULLSCREEN
#define KETTLE_FULLSCREEN

// SDL's Vulkan back end binds each texture with its sampler (a combined image sampler at one binding)
#ifndef SDL_COMBINED
#ifdef __spirv__
#define SDL_COMBINED [[vk::combinedImageSampler]]
#else
#define SDL_COMBINED
#endif
#endif

struct FullscreenOut
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
};

FullscreenOut Fullscreen(uint id)
{
    FullscreenOut o;
    float2 uv = float2((id << 1) & 2, id & 2);
    o.uv = uv;
    o.position = float4(uv * float2(2, -2) + float2(-1, 1), 0, 1);
    return o;
}

float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

#endif
