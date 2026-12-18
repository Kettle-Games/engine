// Kettle's stand-in for URP's DeclareDepthTexture.hlsl: the camera depth texture (raw,
// reversed-Z device depth). Under instanced stereo it holds both eyes side by side; the UVs
// and pixels are per eye, as in the shader (see KETTLE_STEREO_SCREEN_UV / KETTLE_STEREO_PIXEL).
#ifndef KETTLE_URP_DECLARE_DEPTH_TEXTURE_INCLUDED
#define KETTLE_URP_DECLARE_DEPTH_TEXTURE_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D_X_FLOAT(_CameraDepthTexture);
SAMPLER(sampler_CameraDepthTexture);

float SampleSceneDepth(float2 uv)
{
    return SAMPLE_TEXTURE2D_X(_CameraDepthTexture, sampler_CameraDepthTexture, KETTLE_STEREO_SCREEN_UV(uv)).r;
}

float LoadSceneDepth(uint2 pixel)
{
    return LOAD_TEXTURE2D_X(_CameraDepthTexture, KETTLE_STEREO_PIXEL(pixel)).r;
}

#endif
