// Kettle's stand-in for URP's Lit shader: the same name, property names and material keywords (so
// .mat files and runtime materials work unchanged), our own lighting (KettleLit.hlsl): metallic
// workflow, GGX + Lambert, main light + cascaded shadows, point/spot lights, SH ambient, fog.
// Specular workflow, parallax, detail maps and clear coat are not drawn (their properties are kept
// so materials keep their values).
Shader "Universal Render Pipeline/Lit"
{
    Properties
    {
        [HideInInspector] _WorkflowMode ("Workflow Mode (1 = metallic; specular is drawn as metallic)", Float) = 1
        [MainTexture] _BaseMap ("Albedo", 2D) = "white" {}
        [MainColor] _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5

        _Smoothness ("Smoothness", Range(0, 1)) = 0.5
        _SmoothnessTextureChannel ("Smoothness Source (0 = metallic map alpha, 1 = albedo alpha)", Float) = 0
        _Metallic ("Metallic", Range(0, 1)) = 0
        _MetallicGlossMap ("Metallic (R) Smoothness (A)", 2D) = "white" {}
        _SpecColor ("Specular (unused)", Color) = (0.2, 0.2, 0.2, 1)
        _SpecGlossMap ("Specular Map (unused)", 2D) = "white" {}
        [ToggleOff] _SpecularHighlights ("Specular Highlights", Float) = 1
        [ToggleOff] _EnvironmentReflections ("Environment Reflections", Float) = 1

        _BumpScale ("Normal Scale", Float) = 1
        _BumpMap ("Normal Map", 2D) = "bump" {}
        _Parallax ("Height Scale (unused)", Range(0.005, 0.08)) = 0.005
        _ParallaxMap ("Height Map (unused)", 2D) = "black" {}
        _OcclusionStrength ("Occlusion Strength", Range(0, 1)) = 1
        _OcclusionMap ("Occlusion", 2D) = "white" {}
        [HDR] _EmissionColor ("Emission Colour", Color) = (0, 0, 0, 1)
        _EmissionMap ("Emission", 2D) = "white" {}

        _DetailMask ("Detail Mask (unused)", 2D) = "white" {}
        _DetailAlbedoMapScale ("Detail Albedo Scale (unused)", Range(0, 2)) = 1
        _DetailAlbedoMap ("Detail Albedo (unused)", 2D) = "linearGrey" {}
        _DetailNormalMapScale ("Detail Normal Scale (unused)", Range(0, 2)) = 1
        _DetailNormalMap ("Detail Normal (unused)", 2D) = "bump" {}
        _ClearCoatMask ("Clear Coat Mask (unused)", Float) = 0
        _ClearCoatSmoothness ("Clear Coat Smoothness (unused)", Float) = 0

        // Surface options (the material editor turns these into keywords and the blend factors below)
        _Surface ("Surface (0 = opaque, 1 = transparent)", Float) = 0
        _Blend ("Blend (0 alpha, 1 premultiply, 2 additive, 3 multiply)", Float) = 0
        _Cull ("Cull", Float) = 2
        [ToggleUI] _AlphaClip ("Alpha Clipping", Float) = 0
        [HideInInspector] _BlendOp ("Blend Op", Float) = 0
        [HideInInspector] _SrcBlend ("Src Blend", Float) = 1
        [HideInInspector] _DstBlend ("Dst Blend", Float) = 0
        [HideInInspector] _SrcBlendAlpha ("Src Blend Alpha", Float) = 1
        [HideInInspector] _DstBlendAlpha ("Dst Blend Alpha", Float) = 0
        [HideInInspector] _ZWrite ("Z Write", Float) = 1
        [HideInInspector] _BlendModePreserveSpecular ("Preserve Specular", Float) = 1
        [HideInInspector] _AlphaToMask ("Alpha To Mask", Float) = 0
        [HideInInspector] _AddPrecomputedVelocity ("Precomputed Velocity", Float) = 0
        [HideInInspector] _XRMotionVectorsPass ("XR Motion Vectors", Float) = 1
        [ToggleUI] _ReceiveShadows ("Receive Shadows", Float) = 1
        _QueueOffset ("Queue Offset", Float) = 0

        // Built-in pipeline names, kept for materials upgraded from Standard
        [HideInInspector] _MainTex ("Albedo (legacy)", 2D) = "white" {}
        [HideInInspector] _Color ("Colour (legacy)", Color) = (1, 1, 1, 1)
        [HideInInspector] _GlossMapScale ("Smoothness (legacy)", Float) = 0
        [HideInInspector] _Glossiness ("Smoothness (legacy)", Float) = 0
        [HideInInspector] _GlossyReflections ("Environment Reflections (legacy)", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "IgnoreProjector" = "True"
        }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "KettleBuiltinCommon.hlsl"

        TEXTURE2D(_BaseMap);            SAMPLER(sampler_BaseMap);
        TEXTURE2D(_MetallicGlossMap);   SAMPLER(sampler_MetallicGlossMap);
        TEXTURE2D(_BumpMap);            SAMPLER(sampler_BumpMap);
        TEXTURE2D(_OcclusionMap);       SAMPLER(sampler_OcclusionMap);
        TEXTURE2D(_EmissionMap);        SAMPLER(sampler_EmissionMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half4 _SpecColor;
            half4 _EmissionColor;
            half _Cutoff;
            half _Smoothness;
            half _Metallic;
            half _BumpScale;
            half _OcclusionStrength;
            half _Surface;
        CBUFFER_END

        float2 KettleLitUV(float2 uv) { return TRANSFORM_TEX(uv, _BaseMap); }
        half KettleLitAlpha(float2 uv)
        {
        #if defined(_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A)
            return _BaseColor.a;   // the albedo's alpha is smoothness
        #else
            return SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv).a * _BaseColor.a;
        #endif
        }
        half KettleLitCutoff() { return _Cutoff; }

        KettleLitData KettleLitSurface(float2 uv)
        {
            KettleLitData s;
            half4 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uv) * _BaseColor;
            s.albedo = albedo.rgb;
            s.alpha = albedo.a;
        #if defined(_METALLICSPECGLOSSMAP)
            half4 mg = SAMPLE_TEXTURE2D(_MetallicGlossMap, sampler_MetallicGlossMap, uv);
            s.metallic = mg.r;
            s.smoothness = mg.a * _Smoothness;
        #else
            s.metallic = _Metallic;
            s.smoothness = _Smoothness;
        #endif
        #if defined(_SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A)
            s.smoothness = albedo.a * _Smoothness;
            s.alpha = _BaseColor.a;
        #endif
        #if defined(_OCCLUSIONMAP)
            s.occlusion = LerpWhiteTo(SAMPLE_TEXTURE2D(_OcclusionMap, sampler_OcclusionMap, uv).g, _OcclusionStrength);
        #else
            s.occlusion = 1.0h;
        #endif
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
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex KettleLitForwardVertex
            #pragma fragment KettleLitForwardFragment

            #pragma shader_feature_local _NORMALMAP
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _ALPHAPREMULTIPLY_ON _ALPHAMODULATE_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma shader_feature_local_fragment _METALLICSPECGLOSSMAP
            #pragma shader_feature_local_fragment _SMOOTHNESS_TEXTURE_ALBEDO_CHANNEL_A
            #pragma shader_feature_local_fragment _OCCLUSIONMAP
            #pragma shader_feature_local_fragment _SPECULARHIGHLIGHTS_OFF
            #pragma shader_feature_local_fragment _ENVIRONMENTREFLECTIONS_OFF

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
            Cull [_Cull]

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
            Cull [_Cull]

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
