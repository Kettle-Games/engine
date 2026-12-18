// Kettle's stand-in for URP's DeclareOpaqueTexture.hlsl: the colour of the opaque pass,
// copied before transparents draw (both eyes side by side under instanced stereo, as the depth texture).
#ifndef KETTLE_URP_DECLARE_OPAQUE_TEXTURE_INCLUDED
#define KETTLE_URP_DECLARE_OPAQUE_TEXTURE_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D_X(_CameraOpaqueTexture);
SAMPLER(sampler_CameraOpaqueTexture);

float3 SampleSceneColor(float2 uv)
{
    return SAMPLE_TEXTURE2D_X(_CameraOpaqueTexture, sampler_CameraOpaqueTexture, KETTLE_STEREO_SCREEN_UV(uv)).rgb;
}

float3 LoadSceneColor(uint2 pixel)
{
    return LOAD_TEXTURE2D_X(_CameraOpaqueTexture, KETTLE_STEREO_PIXEL(pixel)).rgb;
}

#endif
