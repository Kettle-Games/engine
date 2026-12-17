// Kettle's built-in shader stand-ins: helpers shared by every one of them (surface type and alpha,
// normal maps, the shadow-caster position). Written for Kettle; included after the URP Core
// stand-in. Keywords understood here (material keywords as Unity's materials set them):
//   _ALPHATEST_ON              clip(alpha - cutoff)
//   _SURFACE_TYPE_TRANSPARENT  keep the alpha (otherwise the output alpha is 1)
//   _ALPHAPREMULTIPLY_ON       premultiply the colour by alpha (Blend One OneMinusSrcAlpha)
//   _ALPHAMODULATE_ON          multiply blending: fade the colour toward white by (1 - alpha)
#ifndef KETTLE_BUILTIN_COMMON_INCLUDED
#define KETTLE_BUILTIN_COMMON_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

// Clip against the cutoff when alpha testing; returns the alpha unchanged.
half KettleAlphaClip(half alpha, half cutoff)
{
#if defined(_ALPHATEST_ON)
    clip(alpha - cutoff);
#endif
    return alpha;
}

// Unlit colour under the material's blend mode: premultiplied (Blend One OneMinusSrcAlpha) or
// multiply (Blend DstColor Zero: faded toward white where transparent).
half3 KettleApplyBlendMode(half3 color, half alpha)
{
#if defined(_SURFACE_TYPE_TRANSPARENT)
    #if defined(_ALPHAPREMULTIPLY_ON)
        color *= alpha;
    #elif defined(_ALPHAMODULATE_ON)
        color = lerp(half3(1, 1, 1), color, alpha);
    #endif
#endif
    return color;
}

// The colour a surface writes, by surface type: opaque surfaces write alpha 1.
half4 KettleSurfaceOutput(half3 color, half alpha)
{
#if defined(_SURFACE_TYPE_TRANSPARENT)
    return half4(color, alpha);
#else
    return half4(color, 1.0h);
#endif
}

// What a lit shader's material gives the lighting (filled by the shader's KettleLitSurface).
struct KettleLitData
{
    half3 albedo;
    half alpha;
    half metallic;
    half smoothness;
    half occlusion;
    half3 emission;
    half3 normalTS;     // tangent space; (0, 0, 1) without a normal map
};

// A tangent-space normal from a normal map texel: works for RGB maps and for the two-channel
// layouts (x in alpha with red = 1, or x in red with alpha = 1), then scaled in xy.
half3 KettleUnpackNormal(half4 packed, half scale)
{
    half2 xy = half2(packed.r * packed.a, packed.g) * 2.0h - 1.0h;
    xy *= scale;
    half z = sqrt(max(1.0h - saturate(dot(xy, xy)), 1e-4h));
    return half3(xy, z);
}

#endif
