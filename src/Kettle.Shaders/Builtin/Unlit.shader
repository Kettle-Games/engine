// Kettle's stand-in for URP's Unlit shader: base map x base colour, URP's surface options (opaque /
// transparent with alpha, premultiplied, additive or multiply blending, alpha clipping), fog.
Shader "Universal Render Pipeline/Unlit"
{
    Properties
    {
        [MainTexture] _BaseMap ("Texture", 2D) = "white" {}
        [MainColor] _BaseColor ("Colour", Color) = (1, 1, 1, 1)
        _Cutoff ("Alpha Cutoff", Range(0, 1)) = 0.5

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
        [HideInInspector] _AlphaToMask ("Alpha To Mask", Float) = 0
        [HideInInspector] _AddPrecomputedVelocity ("Precomputed Velocity", Float) = 0
        [HideInInspector] _XRMotionVectorsPass ("XR Motion Vectors", Float) = 1
        _QueueOffset ("Queue Offset", Float) = 0

        // Built-in pipeline names, kept for upgraded materials
        [HideInInspector] _MainTex ("Texture (legacy)", 2D) = "white" {}
        [HideInInspector] _Color ("Colour (legacy)", Color) = (0.5, 0.5, 0.5, 1)
        [HideInInspector] _SampleGI ("Sample GI (legacy)", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "IgnoreProjector" = "True"
        }
        LOD 100

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "KettleBuiltinCommon.hlsl"

        TEXTURE2D(_BaseMap);
        SAMPLER(sampler_BaseMap);

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor;
            half _Cutoff;
            half _Surface;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "Unlit"
            Blend [_SrcBlend] [_DstBlend], [_SrcBlendAlpha] [_DstBlendAlpha]
            ZWrite [_ZWrite]
            Cull [_Cull]
            AlphaToMask [_AlphaToMask]

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma shader_feature_local_fragment _SURFACE_TYPE_TRANSPARENT
            #pragma shader_feature_local_fragment _ALPHATEST_ON
            #pragma shader_feature_local_fragment _ _ALPHAPREMULTIPLY_ON _ALPHAMODULATE_ON
            #pragma multi_compile_fog
            #pragma multi_compile_instancing

            struct Attributes
            {
                float4 positionOS : POSITION;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                half fogFactor : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                output.fogFactor = (half)ComputeFogFactor(output.positionCS.z);
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv) * _BaseColor;
                half alpha = KettleAlphaClip(c.a, _Cutoff);
                half3 color = MixFog(c.rgb, input.fogFactor);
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
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            half frag(Varyings input) : SV_Target
            {
            #if defined(_ALPHATEST_ON)
                KettleAlphaClip(SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).a * _BaseColor.a, _Cutoff);
            #endif
                return input.positionCS.z;
            }
            ENDHLSL
        }
    }

    Fallback "Hidden/InternalErrorShader"
}
