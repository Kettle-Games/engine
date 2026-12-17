// Kettle's stand-in for URP's Particles/Unlit shader: base map x base colour x the particle's vertex
// colour (multiply colour mode), emission, URP's surface options (opaque / transparent with alpha,
// premultiplied, additive or multiply blending, alpha clipping) and fog. Soft particles, camera
// fading, distortion, flipbook blending and the other colour modes are not drawn (their properties
// are kept so materials keep their values).
Shader "Universal Render Pipeline/Particles/Unlit"
{
    Properties
    {
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Base Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5
        _BumpMap ("Normal Map (unused)", 2D) = "bump" {}
        [HDR] _EmissionColor ("Emission Colour", Color) = (0, 0, 0, 1)
        _EmissionMap ("Emission", 2D) = "white" {}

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
        [HideInInspector] _ColorMode ("Colour Mode (0 = multiply; others drawn as multiply)", Float) = 0
        [HideInInspector] _BaseColorAddSubDiff ("Add/Sub/Diff (unused)", Vector) = (0, 0, 0, 0)

        [ToggleOff] _FlipbookBlending ("Flipbook Blending (unused)", Float) = 0
        [HideInInspector] _FlipbookMode ("Flipbook Mode (unused)", Float) = 0
        [ToggleUI] _SoftParticlesEnabled ("Soft Particles (unused)", Float) = 0
        _SoftParticlesNearFadeDistance ("Soft Near (unused)", Float) = 0
        _SoftParticlesFarFadeDistance ("Soft Far (unused)", Float) = 1
        [HideInInspector] _SoftParticleFadeParams ("Soft Params (unused)", Vector) = (0, 0, 0, 0)
        [ToggleUI] _CameraFadingEnabled ("Camera Fading (unused)", Float) = 0
        _CameraNearFadeDistance ("Camera Near Fade (unused)", Float) = 1
        _CameraFarFadeDistance ("Camera Far Fade (unused)", Float) = 2
        [HideInInspector] _CameraFadeParams ("Camera Fade Params (unused)", Vector) = (0, 0, 0, 0)
        [ToggleUI] _DistortionEnabled ("Distortion (unused)", Float) = 0
        _DistortionStrength ("Distortion Strength (unused)", Float) = 1
        _DistortionBlend ("Distortion Blend (unused)", Float) = 0.5
        [HideInInspector] _DistortionStrengthScaled ("Distortion Scaled (unused)", Float) = 0.1
        _QueueOffset ("Queue Offset", Float) = 0

        // Built-in pipeline names, kept for upgraded materials
        [HideInInspector] _MainTex ("Albedo (legacy)", 2D) = "white" {}
        [HideInInspector] _Color ("Colour (legacy)", Color) = (1, 1, 1, 1)
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
            "PreviewType" = "Plane"
            "PerformanceChecks" = "False"
        }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "KettleBuiltinCommon.hlsl"

        TEXTURE2D(_BaseMap);        SAMPLER(sampler_BaseMap);
        TEXTURE2D(_EmissionMap);    SAMPLER(sampler_EmissionMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half4 _EmissionColor;
            half _Cutoff;
            half _Surface;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            BlendOp [_BlendOp]
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _ALPHAPREMULTIPLY_ON _ALPHAMODULATE_ON
            #pragma shader_feature_local_fragment _EMISSION
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half4 color : COLOR;
                half fogFactor : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.color = input.color;
                output.fogFactor = (half)ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor * input.color;
                half alpha = KettleAlphaClip(c.a, _Cutoff);
                half3 color = c.rgb;
            #if defined(_EMISSION)
                color += SAMPLE_TEXTURE2D(_EmissionMap, sampler_EmissionMap, input.uv).rgb * _EmissionColor.rgb;
            #endif
                color = MixFog(color, input.fogFactor);
                return KettleSurfaceOutput(KettleApplyBlendMode(color, alpha), alpha);
            }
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
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local _ALPHATEST_ON
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half alpha : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.alpha = input.color.a;
                return output;
            }

            half frag(Varyings input) : SV_Target
            {
            #if defined(_ALPHATEST_ON)
                KettleAlphaClip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a * _BaseColor.a * input.alpha, _Cutoff);
            #endif
                return input.positionCS.z;
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/InternalErrorShader"
}
