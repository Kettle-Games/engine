// The surface-detail hook (docs/Shaders.md, "Surface details"): a game's shaders/details/<Name>.hlsli changes a
// surface's colour and normal inside one of Kettle's shaders ("Kettle/Flat Lit", "Kettle/Flat Terrain"). The pipeline
// cooks one variant of the shader per detail with KETTLE_DETAIL defined and the game's file in place of
// "kettle-detail.hlsli"; without a detail, SurfaceDetail() does nothing. Include it after lit.hlsli.
#ifndef KETTLE_SURFACE
#define KETTLE_SURFACE

struct DetailSurface
{
    float3 albedo;      // in and out: linear colour
    float3 normal;      // in and out: world space, unit length
    float sun;          // in and out: how much of the sun reaches the pixel (1; Flat Lit honours it)
    float3 position;    // world space
    float3 view;        // toward the eye, unit length
    float3 light;       // toward the sun, unit length (straight up when there's no sun)
    float3 tangent;     // world space, along uv0's u (zero where the uv doesn't vary)
    float3 bitangent;   // world space, along uv0's v
    float2 uv;          // the mesh's uv0
    float2 splatUV;     // Flat Terrain: the layer's uv (uv0 × its tiling); otherwise uv0
    float splatScale;   // Flat Terrain: the layer's tiling; otherwise 1
};

#ifdef KETTLE_DETAIL
// the detail's values (its .json says what fills them) and up to four textures, in slots the extended shaders
// leave free
cbuffer DetailValues : register(b2, space3)
{
    float4 DetailValue[32];   // SurfaceDetail.MaxValues
};
#define DetailMap0 NormalMap
#define DetailSampler0 NormalSampler
#define DetailMap1 MetalRoughMap
#define DetailSampler1 MetalRoughSampler
#define DetailMap2 OcclusionMap
#define DetailSampler2 OcclusionSampler
#define DetailMap3 EmissiveMap
#define DetailSampler3 EmissiveSampler
#include "kettle-detail.hlsli"
#endif

// The tangent frame of uv0 from screen derivatives (no mesh tangents). Call it in uniform control flow.
void DetailFrame(float3 world, float2 uv, float3 n, out float3 t, out float3 b)
{
    float3 dp1 = ddx(world), dp2 = ddy(world);
    float2 duv1 = ddx(uv), duv2 = ddy(uv);
    float3 dp2perp = cross(dp2, n), dp1perp = cross(n, dp1);
    t = dp2perp * duv1.x + dp1perp * duv2.x;
    b = dp2perp * duv1.y + dp1perp * duv2.y;
    t = dot(t, t) > 1e-20 ? normalize(t) : 0;
    b = dot(b, b) > 1e-20 ? normalize(b) : 0;
}

void SurfaceDetail(inout DetailSurface s)
{
#ifdef KETTLE_DETAIL
    Detail(s);
#endif
}

#endif
