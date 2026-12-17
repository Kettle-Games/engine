// Kettle's stand-in for URP's DeclareDepthTexture.hlsl: the camera depth texture (raw,
// reversed-Z device depth).
#ifndef KETTLE_URP_DECLARE_DEPTH_TEXTURE_INCLUDED
#define KETTLE_URP_DECLARE_DEPTH_TEXTURE_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D_X_FLOAT(_CameraDepthTexture);
SAMPLER(sampler_CameraDepthTexture);

float SampleSceneDepth(float2 uv)
{
    return SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_CameraDepthTexture, uv).r;
}

float LoadSceneDepth(uint2 pixel)
{
    return LOAD_TEXTURE2D_X(_CameraDepthTexture, pixel).r;
}

#endif
