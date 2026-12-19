// Kettle's lit surface for the "Universal Render Pipeline/Lit" and "Standard" stand-ins: a metallic
// workflow with Lambert diffuse and GGX specular (height-correlated Smith visibility, Schlick
// Fresnel), the main light with its cascaded shadow, up to eight point/spot lights (per pixel or
// per vertex), spherical-harmonics ambient, a flat reflection colour (_GlossyEnvironmentColor)
// through an analytic environment-BRDF fit, emission and fog. Written for Kettle.
//
// The including shader provides, before this file:
//   float2        KettleLitUV(float2 uv0)          the base map's UV (tiling/offset applied)
//   half          KettleLitAlpha(float2 uv)        base alpha (texture alpha x colour alpha)
//   half          KettleLitCutoff()                alpha-test threshold
//   KettleLitData KettleLitSurface(float2 uv)      everything the lighting needs
// or, with KETTLE_LIT_SURFACE_WS defined, instead of the last:
//   KettleLitData KettleLitSurfaceWS(float2 uv, float3 positionWS, float3 normalWS)   (e.g. slope-aware terrain)
// and the passes use the entry points below:
//   UniversalForward: KettleLitForwardVertex / KettleLitForwardFragment
//   ShadowCaster:     KettleLitShadowVertex  / KettleLitShadowFragment
//   DepthOnly:        KettleLitDepthVertex   / KettleLitDepthFragment
//
// Keywords: _NORMALMAP, _ALPHATEST_ON, _SURFACE_TYPE_TRANSPARENT, _ALPHAPREMULTIPLY_ON,
// _ALPHAMODULATE_ON, _SPECULARHIGHLIGHTS_OFF, _ENVIRONMENTREFLECTIONS_OFF, _RECEIVE_SHADOWS_OFF and
// the renderer's _MAIN_LIGHT_SHADOWS(_CASCADE), _SHADOWS_SOFT*, _ADDITIONAL_LIGHTS(_VERTEX), FOG_*,
// INSTANCING_ON.
#ifndef KETTLE_LIT_INCLUDED
#define KETTLE_LIT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

// ---- the BRDF --------------------------------------------------------------------------------

struct KettleBRDF
{
    half3 diffuse;              // albedo share that scatters (metals have none)
    half3 f0;                   // reflectance at normal incidence
    half perceptualRoughness;   // 1 - smoothness
    float roughness2;           // GGX alpha squared
};

KettleBRDF KettleMakeBRDF(half3 albedo, half metallic, half smoothness, half alpha)
{
    KettleBRDF b;
    // Dielectrics reflect ~4% at normal incidence; metals tint the reflection with their albedo.
    b.f0 = lerp(half3(0.04h, 0.04h, 0.04h), albedo, metallic);
    b.diffuse = albedo * ((1.0h - metallic) * 0.96h);
#if defined(_SURFACE_TYPE_TRANSPARENT) && defined(_ALPHAPREMULTIPLY_ON)
    // Premultiplied transparency: the diffuse part fades with alpha, highlights stay (glass).
    b.diffuse *= alpha;
#endif
    b.perceptualRoughness = 1.0h - saturate(smoothness);
    float roughness = max((float)b.perceptualRoughness * (float)b.perceptualRoughness, 0.0078125);
    b.roughness2 = roughness * roughness;
    return b;
}

// One light's contribution. Diffuse is albedo x radiance x N.L (no 1/pi, as Unity's lights are
// specified), so the specular lobe is scaled by pi to stay in the same units.
half3 KettleDirectLight(KettleBRDF b, float3 N, float3 V, Light light)
{
    float3 L = light.direction;
    float NoL = saturate(dot(N, L));
    half3 radiance = light.color * (half)(light.distanceAttenuation * light.shadowAttenuation * NoL);
    half3 brdf = b.diffuse;
#if !defined(_SPECULARHIGHLIGHTS_OFF)
    float3 H = SafeNormalize(L + V);
    float NoH = saturate(dot(N, H));
    float LoH = saturate(dot(L, H));
    float NoV = max(dot(N, V), 1e-4);
    float a2 = b.roughness2;
    float d = NoH * NoH * (a2 - 1.0) + 1.0;
    float D = a2 / (PI * d * d);
    float smithV = NoL * sqrt(NoV * NoV * (1.0 - a2) + a2);
    float smithL = NoV * sqrt(NoL * NoL * (1.0 - a2) + a2);
    float vis = 0.5 / max(smithV + smithL, 1e-5);
    float fc = pow(1.0 - LoH, 5.0);
    float3 F = (float3)b.f0 * (1.0 - fc) + fc;
    brdf += (half3)min(D * vis * F * PI, 64.0);
#endif
    return brdf * radiance;
}

// Ambient: SH irradiance for the diffuse part and the flat reflection colour for the specular,
// weighted by a split-sum environment-BRDF fit (Karis, "Physically Based Shading on Mobile", 2014).
half3 KettleAmbient(KettleBRDF b, float3 N, float3 V, half occlusion)
{
    half3 ambient = SampleSH((half3)N) * b.diffuse;
#if !defined(_ENVIRONMENTREFLECTIONS_OFF)
    float NoV = saturate(dot(N, V));
    float4 r = b.perceptualRoughness * float4(-1.0, -0.0275, -0.572, 0.022) + float4(1.0, 0.0425, 1.04, -0.04);
    float a004 = min(r.x * r.x, exp2(-9.28 * NoV)) * r.x + r.y;
    float2 ab = float2(-1.04, 1.04) * a004 + r.zw;
    ambient += (half3)(_GlossyEnvironmentColor.rgb * ((float3)b.f0 * ab.x + ab.y));
#endif
    return ambient * occlusion;
}

// ---- UniversalForward -------------------------------------------------------------------------

struct KettleLitAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float4 tangentOS : TANGENT;
    float2 uv : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct KettleLitVaryings
{
    float4 positionCS : SV_POSITION;
    float2 uv : TEXCOORD0;
    float3 positionWS : TEXCOORD1;
    float3 normalWS : TEXCOORD2;
#if defined(_NORMALMAP)
    float4 tangentWS : TEXCOORD3;       // w = bitangent sign (with mirroring)
#endif
    half4 fogAndVertexLight : TEXCOORD4; // x = fog factor, yzw = per-vertex additional lights
};

KettleLitVaryings KettleLitForwardVertex(KettleLitAttributes input)
{
    KettleLitVaryings output = (KettleLitVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    VertexPositionInputs pos = GetVertexPositionInputs(input.positionOS.xyz);
    output.positionCS = pos.positionCS;
    output.positionWS = pos.positionWS;
    output.uv = KettleLitUV(input.uv);
#if defined(_NORMALMAP)
    VertexNormalInputs nrm = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    output.tangentWS = float4(nrm.tangentWS, input.tangentOS.w * GetOddNegativeScale());
#else
    VertexNormalInputs nrm = GetVertexNormalInputs(input.normalOS);
#endif
    output.normalWS = nrm.normalWS;
    half3 vertexLight = 0;
#if defined(_ADDITIONAL_LIGHTS_VERTEX)
    int count = GetAdditionalLightsCount();
    for (int i = 0; i < count; i++)
    {
        Light light = GetAdditionalLight((uint)i, pos.positionWS);
        vertexLight += light.color * (half)(light.distanceAttenuation * saturate(dot(nrm.normalWS, (float3)light.direction)));
    }
#endif
    output.fogAndVertexLight = half4((half)ComputeFogFactor(pos.positionCS.z), vertexLight);
    return output;
}

half4 KettleLitForwardFragment(KettleLitVaryings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
#if defined(KETTLE_LIT_SURFACE_WS)
    KettleLitData s = KettleLitSurfaceWS(input.uv, input.positionWS, normalize(input.normalWS));
#else
    KettleLitData s = KettleLitSurface(input.uv);
#endif
    half alpha = KettleAlphaClip(s.alpha, KettleLitCutoff());

    float3 N = normalize(input.normalWS);
#if defined(_NORMALMAP)
    float3 T = normalize(input.tangentWS.xyz);
    float3 B = cross(N, T) * input.tangentWS.w;
    N = normalize(T * s.normalTS.x + B * s.normalTS.y + N * s.normalTS.z);
#endif
    float3 V = GetWorldSpaceNormalizeViewDir(input.positionWS);
    KettleBRDF brdf = KettleMakeBRDF(s.albedo, s.metallic, s.smoothness, alpha);

#if defined(_RECEIVE_SHADOWS_OFF)
    float4 shadowCoord = float4(0, 0, 0, 1);   // w = 1: outside every cascade, unshadowed
#else
    float4 shadowCoord = TransformWorldToShadowCoord(input.positionWS);
#endif
    half3 color = KettleAmbient(brdf, N, V, s.occlusion);
    color += KettleDirectLight(brdf, N, V, GetMainLight(shadowCoord));
#if defined(_ADDITIONAL_LIGHTS)
    int count = GetAdditionalLightsCount();
    for (int i = 0; i < count; i++)
        color += KettleDirectLight(brdf, N, V, GetAdditionalLight((uint)i, input.positionWS));
#endif
#if defined(_ADDITIONAL_LIGHTS_VERTEX)
    color += input.fogAndVertexLight.yzw * brdf.diffuse;
#endif
    color += s.emission;
    color = MixFog(color, input.fogAndVertexLight.x);
#if defined(_SURFACE_TYPE_TRANSPARENT) && defined(_ALPHAMODULATE_ON)
    color = lerp(half3(1, 1, 1), color, alpha);
#endif
    return KettleSurfaceOutput(color, alpha);
}

// ---- ShadowCaster and DepthOnly ---------------------------------------------------------------

// The direction toward the light whose shadow map is being drawn (set per shadow cascade).
float3 _LightDirection;

struct KettleLitDepthAttributes
{
    float4 positionOS : POSITION;
    float3 normalOS : NORMAL;
    float2 uv : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct KettleLitDepthVaryings
{
    float4 positionCS : SV_POSITION;
#if defined(_ALPHATEST_ON)
    float2 uv : TEXCOORD0;
#endif
};

KettleLitDepthVaryings KettleLitShadowVertex(KettleLitDepthAttributes input)
{
    KettleLitDepthVaryings output = (KettleLitDepthVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    float3 normalWS = TransformObjectToWorldNormal(input.normalOS);
    // Pushed away from the light by the cascade's bias; casters nearer than the light's near plane
    // are pinned to it (reversed Z: z <= w) so they still shadow.
    float4 positionCS = TransformWorldToHClip(ApplyShadowBias(positionWS, normalWS, _LightDirection));
    positionCS.z = min(positionCS.z, positionCS.w * UNITY_NEAR_CLIP_VALUE);
    output.positionCS = positionCS;
#if defined(_ALPHATEST_ON)
    output.uv = KettleLitUV(input.uv);
#endif
    return output;
}

half4 KettleLitShadowFragment(KettleLitDepthVaryings input) : SV_Target
{
#if defined(_ALPHATEST_ON)
    KettleAlphaClip(KettleLitAlpha(input.uv), KettleLitCutoff());
#endif
    return 0;
}

KettleLitDepthVaryings KettleLitDepthVertex(KettleLitDepthAttributes input)
{
    KettleLitDepthVaryings output = (KettleLitDepthVaryings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
#if defined(_ALPHATEST_ON)
    output.uv = KettleLitUV(input.uv);
#endif
    return output;
}

half KettleLitDepthFragment(KettleLitDepthVaryings input) : SV_Target
{
#if defined(_ALPHATEST_ON)
    KettleAlphaClip(KettleLitAlpha(input.uv), KettleLitCutoff());
#endif
    return input.positionCS.z;
}

#endif
