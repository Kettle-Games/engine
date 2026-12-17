// Kettle's stand-in for the built-in pipeline's Standard shader: the Standard property names and
// keywords (_Color, _MainTex, _Glossiness, _Metallic, _MetallicGlossMap, _BumpMap, _EmissionColor...)
// drawn with the same lighting as our URP Lit (KettleLit.hlsl). Parallax and detail maps are not
// drawn (their properties are kept so materials keep their values).
Shader "Standard"
{
    Properties
    {
        _Color ("Colour", Color) = (1, 1, 1, 1)
        _MainTex ("Albedo", 2D) = "white" {}
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5

        _Glossiness ("Smoothness", Range(0, 1)) = 0.5
        _GlossMapScale ("Smoothness Scale", Range(0, 1)) = 1
        _SmoothnessTextureChannel ("Smoothness Source (0 = metallic map alpha, 1 = albedo alpha)", Float) = 0
        [Gamma] _Metallic ("Metallic", Range(0, 1)) = 0
        _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        [ToggleOff] _SpecularHighlights ("Specular Highlights", Float) = 1
        [ToggleOff] _GlossyReflections ("Glossy Reflections", Float) = 1

        _BumpScale ("Normal Scale", Float) = 1
        [Normal] _BumpMap ("Normal Map", 2D) = "bump" {}
        _Parallax ("Height Scale (unused)", Range(0.005, 0.08)) = 0.02
        _ParallaxMap ("Height Map (unused)", 2D) = "black" {}
        _OcclusionStrength ("Occlusion Strength", Range(0, 1)) = 1
        _OcclusionMap ("Occlusion", 2D) = "white" {}
        _EmissionColor ("Emission Colour", Color) = (0, 0, 0, 1)
        _EmissionMap ("Emission", 2D) = "white" {}

        _DetailMask ("Detail Mask (unused)", 2D) = "white" {}
        _DetailAlbedoMap ("Detail Albedo (unused)", 2D) = "grey" {}
        _DetailNormalMapScale ("Detail Normal Scale (unused)", Float) = 1
        [Normal] _DetailNormalMap ("Detail Normal (unused)", 2D) = "bump" {}
        [Enum(UV0,0,UV1,1)] _UVSec ("Detail UV Set (unused)", Float) = 0

        // Rendering mode (0 opaque, 1 cutout, 2 fade, 3 transparent): the editor sets the keywords and these
        [HideInInspector] _Mode ("Rendering Mode", Float) = 0
        [HideInInspector] _SrcBlend ("Src Blend", Float) = 1
        [HideInInspector] _DstBlend ("Dst Blend", Float) = 0
        [HideInInspector] _ZWrite ("Z Write", Float) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "PerformanceChecks" = "False" }
        LOD 300

        HLSLINCLUDE
        // Standard's blend keywords in our include's terms.
        #if defined(_ALPHABLEND_ON) || defined(_ALPHAPREMULTIPLY_ON)
            #define _SURFACE_TYPE_TRANSPARENT 1
        #endif
        #if defined(_GLOSSYREFLECTIONS_OFF)
            #define _ENVIRONMENTREFLECTIONS_OFF 1
        #endif

        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "KettleBuiltinCommon.hlsl"

        TEXTURE2D(_MainTex);            SAMPLER(sampler_MainTex);
        TEXTURE2D(_MetallicGlossMap);   SAMPLER(sampler_MetallicGlossMap);
        TEXTURE2D(_BumpMap);            SAMPLER(sampler_BumpMap);
        TEXTURE2D(_OcclusionMap);       SAMPLER(sampler_OcclusionMap);
        TEXTURE2D(_EmissionMap);        SAMPLER(sampler_EmissionMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _MainTex_ST;
            half4 _Color;
            half4 _EmissionColor;
            half _Cutoff;
            half _Glossiness;
            half _GlossMapScale;
            half _Metallic;
            half _BumpScale;
            half _OcclusionStrength;
        CBUFFER_END

        float2 KettleLitUV(float2 uv) { return TRANSFORM_TEX(uv, _MainTex); }
        half KettleLitAlpha(float2 uv)
        {
        #if defined(_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A)
            return _Color.a;
        #else
            return SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv).a * _Color.a;
        #endif
        }
        half KettleLitCutoff() { return _Cutoff; }

        KettleLitData KettleLitSurface(float2 uv)
        {
            KettleLitData s;
            half4 albedo = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, uv) * _Color;
            s.albedo = albedo.rgb;
            s.alpha = albedo.a;
        #if defined(_METALLICGLOSSMAP)
            half4 mg = SAMPLE_TEXTURE2D(_MetallicGlossMap, sampler_MetallicGlossMap, uv);
            s.metallic = mg.r;
            s.smoothness = mg.a * _GlossMapScale;
        #else
            s.metallic = _Metallic;
            s.smoothness = _Glossiness;
        #endif
        #if defined(_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A)
            s.smoothness = albedo.a * _GlossMapScale;
            s.alpha = _Color.a;
        #endif
            s.occlusion = LerpWhiteTo(SAMPLE_TEXTURE2D(_OcclusionMap, sampler_OcclusionMap, uv).g, _OcclusionStrength);
        #if defined(_EMISSION)
            s.emission = SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, uv).rgb * _EmissionColor.rgb;
        #else
            s.emission = 0;
        #endif
        #if defined(_NORMALMAP)
            s.normalTS = KettleUnpackNormal(SAMPLE_TEXTURE2D(_BumpMap, sampler_BumpMap, uv), _BumpScale);
        #else
            s.normalTS = half3(0, 0, 1);
        #endif
            return s;
        }
        ENDHLSL

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend]
            ZWrite [_ZWrite]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex KettleLitForwardVertex
            #pragma fragment KettleLitForwardFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local_fragment _ _ALPHATEST_ON _ALPHABLEND_ON _ALPHAPREMULTIPLY_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _METALLICGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_local_fragment _GLOSSYREFLECTIONS_OFF

            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            #include "KettleLit.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex KettleLitShadowVertex
            #pragma fragment KettleLitShadowFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma multi_compile_instancing

            #include "KettleLit.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex KettleLitDepthVertex
            #pragma fragment KettleLitDepthFragment
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_instancing

            #include "KettleLit.hlsl"
            ENDHLSL
        }
    }

    Fallback "Hidden/InternalErrorShader"
}
