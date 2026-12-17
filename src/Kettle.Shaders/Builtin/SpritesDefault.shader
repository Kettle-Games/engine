// Kettle's stand-in for the built-in Sprites/Default shader: texture x _Color x the renderer's
// colour x vertex colour, premultiplied in the shader and blended One / OneMinusSrcAlpha, both
// sides, no depth write. _Flip (SpriteRenderer flipX/Y), pixel snapping and the external alpha
// texture (ETC1) are supported.
Shader "Sprites/Default"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)
        [MaterialToggle] PixelSnap ("Pixel snap", Float) = 0
        [HideInInspector] _RendererColor ("RendererColor", Color) = (1, 1, 1, 1)
        [HideInInspector] _Flip ("Flip", Vector) = (1, 1, 1, 1)
        [PerRendererData] _AlphaTex ("External Alpha", 2D) = "white" {}
        [PerRendererData] _EnableExternalAlpha ("Enable External Alpha", Float) = 0
    }

    SubShader
    {
        Tags
        {
            "Queue" = "Transparent"
            "IgnoreProjector" = "True"
            "RenderType" = "Transparent"
            "PreviewType" = "Plane"
            "CanUseSpriteAtlas" = "True"
        }

        Cull Off
        Lighting Off
        ZWrite Off
        Blend One OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ PIXELSNAP_ON
            #pragma multi_compile _ ETC1_EXTERNAL_ALPHA
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);    SAMPLER(sampler_MainTex);
            TEXTURE2D(_AlphaTex);   SAMPLER(sampler_AlphaTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _Color;
                half4 _RendererColor;   // SpriteRenderer.color (per renderer)
                float4 _Flip;           // xy = -1 to flip that axis (per renderer)
                half _EnableExternalAlpha;
            CBUFFER_END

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
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                float3 positionOS = float3(input.positionOS.xy * _Flip.xy, input.positionOS.z);
                output.positionCS = TransformObjectToHClip(positionOS);
            #if defined(PIXELSNAP_ON)
                // Snap the vertex to the target's pixel grid.
                float2 halfSize = _ScreenParams.xy * 0.5;
                output.positionCS.xy = round(output.positionCS.xy / output.positionCS.w * halfSize) / halfSize * output.positionCS.w;
            #endif
                output.uv = input.uv;
                output.color = input.color * _Color * _RendererColor;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 c = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv);
            #if defined(ETC1_EXTERNAL_ALPHA)
                half external = SAMPLE_TEXTURE2D(_AlphaTex, sampler_AlphaTex, input.uv).r;
                c.a = lerp(c.a, external, _EnableExternalAlpha);
            #endif
                c *= input.color;
                c.rgb *= c.a;
                return c;
            }
            ENDHLSL
        }
    }
}
