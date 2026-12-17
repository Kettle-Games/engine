// Kettle's stand-in for URP's Lighting.hlsl / RealtimeLights.hlsl: the main light (with its
// realtime shadow) and up to eight additional point/spot lights, unshadowed.
#ifndef KETTLE_URP_LIGHTING_INCLUDED
#define KETTLE_URP_LIGHTING_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"

struct Light
{
    half3 direction;            // toward the light
    half3 color;
    float distanceAttenuation;
    half shadowAttenuation;
    uint layerMask;
};

struct InputData
{
    float3 positionWS;
    float4 positionCS;
    float3 normalWS;
    half3 viewDirectionWS;
    float4 shadowCoord;
    half fogCoord;
    half3 vertexLighting;
    half3 bakedGI;
    float2 normalizedScreenSpaceUV;
    half4 shadowMask;
    half3x3 tangentToWorld;
};

Light GetMainLight()
{
    Light light;
    light.direction = (half3)_MainLightPosition.xyz;
    light.color = (half3)_MainLightColor.rgb;
    light.distanceAttenuation = 1.0;
    light.shadowAttenuation = 1.0;
    light.layerMask = 0xFFFFFFFFu;
    return light;
}

Light GetMainLight(float4 shadowCoord)
{
    Light light = GetMainLight();
    light.shadowAttenuation = MainLightRealtimeShadow(shadowCoord);
    return light;
}

Light GetMainLight(float4 shadowCoord, float3 positionWS, half4 shadowMask)
{
    return GetMainLight(shadowCoord);
}

Light GetMainLight(InputData inputData, half4 shadowMask, half4 aoFactor)
{
    return GetMainLight(inputData.shadowCoord);
}

// ---- additional lights ------------------------------------------------------------------------
int GetAdditionalLightsCount()
{
#if defined(_ADDITIONAL_LIGHTS) || defined(_ADDITIONAL_LIGHTS_VERTEX) || defined(_FORWARD_PLUS) || defined(_CLUSTER_LIGHT_LOOP)
    return (int)min(_AdditionalLightsCount.x, 8.0);
#else
    return 0;
#endif
}

// Inverse-square falloff faded smoothly to zero at the light's range.
float DistanceAttenuation(float distanceSqr, half2 distanceAttenuation)
{
    float lightAtten = rcp(max(distanceSqr, 1e-4));
    half factor = (half)(distanceSqr * distanceAttenuation.x);
    half smoothFactor = saturate(1.0h - factor * factor);
    return lightAtten * smoothFactor * smoothFactor;
}

// Spot cone: 0 outside the outer angle, 1 inside the inner, squared ramp between.
half AngleAttenuation(half3 spotDirection, half3 lightDirection, half2 spotAttenuation)
{
    half cd = dot(spotDirection, lightDirection);
    half a = saturate(cd * spotAttenuation.x + spotAttenuation.y);
    return a * a;
}

Light GetAdditionalPerObjectLight(int i, float3 positionWS)
{
    float4 position = _AdditionalLightsPosition[i];
    float3 toLight = position.xyz - positionWS * position.w;
    float distanceSqr = max(dot(toLight, toLight), 1e-4);
    half3 direction = (half3)(toLight * rsqrt(distanceSqr));
    float4 atten = _AdditionalLightsAttenuation[i];
    Light light;
    light.direction = direction;
    light.color = (half3)_AdditionalLightsColor[i].rgb;
    light.distanceAttenuation = DistanceAttenuation(distanceSqr, (half2)atten.xy) * AngleAttenuation((half3)_AdditionalLightsSpotDir[i].xyz, direction, (half2)atten.zw);
    light.shadowAttenuation = 1.0;
    light.layerMask = 0xFFFFFFFFu;
    return light;
}

Light GetAdditionalLight(uint i, float3 positionWS) { return GetAdditionalPerObjectLight((int)i, positionWS); }
Light GetAdditionalLight(uint i, float3 positionWS, half4 shadowMask) { return GetAdditionalPerObjectLight((int)i, positionWS); }
Light GetAdditionalLight(uint i, InputData inputData, half4 shadowMask, half4 aoFactor) { return GetAdditionalPerObjectLight((int)i, inputData.positionWS); }

// One loop over the additional lights (Kettle has no clustered lighting: the same loop either way).
#define LIGHT_LOOP_BEGIN(lightCount) for (uint lightIndex = 0u; lightIndex < (uint)(lightCount); ++lightIndex) {
#define LIGHT_LOOP_END }

#endif
