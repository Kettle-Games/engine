// Kettle's stand-in for URP's Shadows.hlsl: the main light's cascaded shadow map (up to four
// cascades in one atlas), hard or PCF-filtered, and the shadow caster bias.
#ifndef KETTLE_URP_SHADOWS_INCLUDED
#define KETTLE_URP_SHADOWS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

// Reversed-Z depth: the comparison sampler must pass when the receiver's depth >= the stored
// depth (GREATER_OR_EQUAL), i.e. the receiver is not behind the caster.
TEXTURE2D_SHADOW(_MainLightShadowmapTexture);
SAMPLER_CMP(sampler_LinearClampCompare);

#define MAX_SHADOW_CASCADES 4

// Which cascade's sphere holds the point (4 = none).
half ComputeCascadeIndex(float3 positionWS)
{
    float3 d0 = positionWS - _CascadeShadowSplitSpheres0.xyz;
    float3 d1 = positionWS - _CascadeShadowSplitSpheres1.xyz;
    float3 d2 = positionWS - _CascadeShadowSplitSpheres2.xyz;
    float3 d3 = positionWS - _CascadeShadowSplitSpheres3.xyz;
    float4 distSq = float4(dot(d0, d0), dot(d1, d1), dot(d2, d2), dot(d3, d3));
    float4 inside = float4(distSq < _CascadeShadowSplitSphereRadii);
    // The first sphere that holds it wins.
    inside.yzw = saturate(inside.yzw - inside.xyz);
    return (half)(4.0 - dot(inside, float4(4, 3, 2, 1)));
}

// Shadow-map coordinate: xy = atlas UV, z = reversed depth; w = 1 when past the last cascade.
float4 TransformWorldToShadowCoord(float3 positionWS)
{
#if defined(_MAIN_LIGHT_SHADOWS_CASCADE)
    half cascade = ComputeCascadeIndex(positionWS);
#else
    half cascade = 0;
#endif
    float4 coord = mul(_MainLightWorldToShadow[(uint)min(cascade, 3)], float4(positionWS, 1.0));
    return float4(coord.xyz / max(coord.w, 1e-6), cascade >= 4 ? 1.0 : 0.0);
}

float kettle_ShadowTap(float2 uv, float depth)
{
    return _MainLightShadowmapTexture.SampleCmpLevelZero(sampler_LinearClampCompare, uv, depth);
}

// 0 = in shadow, 1 = lit.
half MainLightRealtimeShadow(float4 shadowCoord)
{
#if !defined(_MAIN_LIGHT_SHADOWS) && !defined(_MAIN_LIGHT_SHADOWS_CASCADE)
    return 1.0h;
#else
    if (shadowCoord.w > 0.5 || shadowCoord.z <= 0.0 || shadowCoord.z >= 1.0) return 1.0h;
    float attenuation;
    float2 texel = _MainLightShadowmapSize.xy;
#if defined(_SHADOWS_SOFT) || defined(_SHADOWS_SOFT_LOW) || defined(_SHADOWS_SOFT_MEDIUM) || defined(_SHADOWS_SOFT_HIGH)
    if (_MainLightShadowParams.y > 0.0)
    {
    #if defined(_SHADOWS_SOFT_LOW)
        // 2x2 bilinear compare taps
        attenuation = 0.25 * (kettle_ShadowTap(shadowCoord.xy + texel * float2(-0.5, -0.5), shadowCoord.z)
                            + kettle_ShadowTap(shadowCoord.xy + texel * float2( 0.5, -0.5), shadowCoord.z)
                            + kettle_ShadowTap(shadowCoord.xy + texel * float2(-0.5,  0.5), shadowCoord.z)
                            + kettle_ShadowTap(shadowCoord.xy + texel * float2( 0.5,  0.5), shadowCoord.z));
    #elif defined(_SHADOWS_SOFT_HIGH)
        // 5x5 grid of bilinear compare taps
        attenuation = 0.0;
        [unroll] for (int y = -2; y <= 2; y++)
            [unroll] for (int x = -2; x <= 2; x++)
                attenuation += kettle_ShadowTap(shadowCoord.xy + texel * float2(x, y), shadowCoord.z);
        attenuation /= 25.0;
    #else
        // 3x3 grid of bilinear compare taps, tent-weighted
        attenuation = 0.0;
        float weight = 0.0;
        [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
            {
                float w = (2.0 - abs(x)) * (2.0 - abs(y));
                attenuation += w * kettle_ShadowTap(shadowCoord.xy + texel * float2(x, y), shadowCoord.z);
                weight += w;
            }
        attenuation /= weight;
    #endif
    }
    else
#endif
    {
        attenuation = kettle_ShadowTap(shadowCoord.xy, shadowCoord.z);
    }
    return (half)lerp(1.0, attenuation, _MainLightShadowParams.x);
#endif
}

half AdditionalLightRealtimeShadow(int lightIndex, float3 positionWS, half3 lightDirection) { return 1.0h; }

// Shadow casters: pushed along the light (depth bias) and in along the normal (normal bias),
// more where the surface turns away from the light.
float3 ApplyShadowBias(float3 positionWS, float3 normalWS, float3 lightDirection)
{
    float invNdotL = 1.0 - saturate(dot(lightDirection, normalWS));
    float scale = invNdotL * _ShadowBias.y;
    positionWS = lightDirection * _ShadowBias.xxx + positionWS;
    positionWS = normalWS * scale.xxx + positionWS;
    return positionWS;
}

#endif
