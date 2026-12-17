// Kettle's stand-in for URP's DeclareOpaqueTexture.hlsl: the colour of the opaque pass,
// copied before transparents draw.
#ifndef KETTLE_URP_DECLARE_OPAQUE_TEXTURE_INCLUDED
#define KETTLE_URP_DECLARE_OPAQUE_TEXTURE_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D_X(_CameraOpaqueTexture);
SAMPLER(sampler_CameraOpaqueTexture);

float3 SampleSceneColor(float2 uv)
{
    return SAMPLE_TEXTURE2D_X(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, uv).rgb;
}

float3 LoadSceneColor(uint2 pixel)
{
    return LOAD_TEXTURE2D_X(_CameraOpaqueTexture, pixel).rgb;
}

#endif
