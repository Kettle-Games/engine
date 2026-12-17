// Kettle's stand-in for uGUI's default shader (UI/Default): texture (+ _TextureSampleAdd, which
// uGUI sets to (1,1,1,0) for alpha-only font textures) x vertex colour x _Color; RectMask2D clipping
// (UNITY_UI_CLIP_RECT: _ClipRect in canvas space, softened by _UIMaskSoftnessX/Y), alpha-clip for
// stencil masks (UNITY_UI_ALPHACLIP), the Mask component's stencil properties, premultiplied
// alpha blending, both sides, no depth write, ZTest from unity_GUIZTestMode.
Shader "UI/Default"
{
    Properties
    {
        [PerRendererData] _MainTex ("Sprite Texture", 2D) = "white" {}
        _Color ("Tint", Color) = (1, 1, 1, 1)

        _StencilComp ("Stencil Comparison", Float) = 8
        _Stencil ("Stencil ID", Float) = 0
        _StencilOp ("Stencil Operation", Float) = 0
        _StencilWriteMask ("Stencil Write Mask", Float) = 255
        _StencilReadMask ("Stencil Read Mask", Float) = 255

        _ColorMask ("Color Mask", Float) = 15

        [Toggle(UNITY_UI_ALPHACLIP)] _UseUIAlphaClip ("Use Alpha Clip", Float) = 0

        [HideInInspector] _ClipRect ("Clip Rect", Vector) = (-32767, -32767, 32767, 32767)
        [HideInInspector] _UIMaskSoftnessX ("Mask Softness X", Float) = 0
        [HideInInspector] _UIMaskSoftnessY ("Mask Softness Y", Float) = 0
        [HideInInspector] _TextureSampleAdd ("Texture Sample Add", Vector) = (0, 0, 0, 0)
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

        Stencil
        {
            Ref [_Stencil]
            Comp [_StencilComp]
            Pass [_StencilOp]
            ReadMask [_StencilReadMask]
            WriteMask [_StencilWriteMask]
        }

        Cull Off
        Lighting Off
        ZWrite Off
        ZTest [unity_GUIZTestMode]
        Blend One OneMinusSrcAlpha
        ColorMask [_ColorMask]

        Pass
        {
            Name "Default"

            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_local _ UNITY_UI_CLIP_RECT
            #pragma multi_compile_local _ UNITY_UI_ALPHACLIP

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            CBUFFER_START(UnityPerMaterial)
                float4 _MainTex_ST;
                half4 _Color;
                half4 _TextureSampleAdd;
                float4 _ClipRect;           // xy = min corner, zw = max corner (canvas / object space)
                float _UIMaskSoftnessX;
                float _UIMaskSoftnessY;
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
                float2 positionOS : TEXCOORD1;
            };

            Varyings vert(Attributes input)
            {
                Varyings output = (Varyings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                output.positionOS = input.positionOS.xy;
                output.uv = TRANSFORM_TEX(input.uv, _MainTex);
                output.color = input.color * _Color;
                return output;
            }

            half4 frag(Varyings input) : SV_Target
            {
                half4 c = (SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, input.uv) + _TextureSampleAdd) * input.color;
            #if defined(UNITY_UI_CLIP_RECT)
                // Distance inside the rect on each axis; a soft edge of the mask's softness (else a
                // one-pixel antialiased edge).
                float2 inside = min(input.positionOS - _ClipRect.xy, _ClipRect.zw - input.positionOS);
                float2 aa = max(fwidth(input.positionOS), 1e-5);
                float2 soft = float2(_UIMaskSoftnessX, _UIMaskSoftnessY);
                float2 m = lerp(saturate(inside / aa + 0.5), saturate(inside / max(soft, 1e-5)), step(1e-5, soft));
                c.a *= (half)(m.x * m.y);
            #endif
            #if defined(UNITY_UI_ALPHACLIP)
                clip(c.a - 0.001);
            #endif
                c.rgb *= c.a;
                return c;
            }
            ENDHLSL
        }
    }
}
