// Kettle's terrain shader, under the name Unity code asks for ("Universal Render Pipeline/Terrain/Lit"); written for
// Kettle, lit by KettleLit.hlsl. Up to four TerrainData layers blended by the splat control map (the renderer binds
// _Control, _SplatN, _SplatN_ST and _KettleTerrainLayers per terrain). A terrain with no layers still reads as ground:
// grass on the flats, rock on the slopes, with a little large-scale variation so it isn't one flat colour.
// Layer normal maps and mask maps aren't drawn yet (their properties are kept).
Shader "Universal Render Pipeline/Terrain/Lit"
{
    Properties
    {
        [HideInInspector] _Control ("Control (RGBA)", 2D) = "red" {}
        [HideInInspector] _Splat0 ("Layer 0", 2D) = "grey" {}
        [HideInInspector] _Splat1 ("Layer 1", 2D) = "grey" {}
        [HideInInspector] _Splat2 ("Layer 2", 2D) = "grey" {}
        [HideInInspector] _Splat3 ("Layer 3", 2D) = "grey" {}
        [HideInInspector] _Normal0 ("Normal 0 (unused)", 2D) = "bump" {}
        [HideInInspector] _Normal1 ("Normal 1 (unused)", 2D) = "bump" {}
        [HideInInspector] _Normal2 ("Normal 2 (unused)", 2D) = "bump" {}
        [HideInInspector] _Normal3 ("Normal 3 (unused)", 2D) = "bump" {}

        _GroundColor ("Ground colour (no layers)", Color) = (0.30, 0.42, 0.18, 1)
        _SlopeColor ("Slope colour (no layers)", Color) = (0.42, 0.38, 0.33, 1)
        _SlopeStart ("Slope start (1 - normal.y)", Range(0, 1)) = 0.22
        _SlopeEnd ("Slope end", Range(0, 1)) = 0.45
        _Variation ("Variation", Range(0, 1)) = 0.25
        _Smoothness ("Smoothness", Range(0, 1)) = 0.1
        [ToggleUI] _ReceiveShadows ("Receive Shadows", Float) = 1
    }

    SubShader
    {
        Tags
        {
            "RenderType" = "Opaque"
            "RenderPipeline" = "UniversalPipeline"
            "UniversalMaterialType" = "Lit"
            "TerrainCompatible" = "True"
        }
        LOD 300

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "KettleBuiltinCommon.hlsl"

        TEXTURE2D(_Control);    SAMPLER(sampler_Control);
        TEXTURE2D(_Splat0);     SAMPLER(sampler_Splat0);
        TEXTURE2D(_Splat1);
        TEXTURE2D(_Splat2);
        TEXTURE2D(_Splat3);

        CBUFFER_START(UnityPerMaterial)
            float4 _Control_TexelSize;
            float4 _Splat0_ST, _Splat1_ST, _Splat2_ST, _Splat3_ST;
            float4 _KettleTerrainLayers;   // x = layer count (0..4 drawn)
            half4 _GroundColor;
            half4 _SlopeColor;
            half _SlopeStart;
            half _SlopeEnd;
            half _Variation;
            half _Smoothness;
        CBUFFER_END

        float2 KettleLitUV(float2 uv) { return uv; }   // 0..1 across the terrain
        half KettleLitAlpha(float2 uv) { return 1.0h; }
        half KettleLitCutoff() { return 0.0h; }

        // smooth value noise, for the no-layer ground's variation
        float KettleTerrainHash(float2 p) { return frac(sin(dot(p, float2(127.1, 311.7))) * 43758.5453); }
        float KettleTerrainNoise(float2 p)
        {
            float2 i = floor(p), f = frac(p);
            f = f * f * (3.0 - 2.0 * f);
            float a = KettleTerrainHash(i), b = KettleTerrainHash(i + float2(1, 0));
            float c = KettleTerrainHash(i + float2(0, 1)), d = KettleTerrainHash(i + float2(1, 1));
            return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
        }

        KettleLitData KettleTerrainData(half3 albedo, half smoothness)
        {
            KettleLitData s;
            s.albedo = albedo;
            s.alpha = 1.0h;
            s.metallic = 0.0h;
            s.smoothness = smoothness;
            s.occlusion = 1.0h;
            s.emission = 0;
            s.normalTS = half3(0, 0, 1);
            return s;
        }

        KettleLitData KettleLitSurfaceWS(float2 uv, float3 positionWS, float3 normalWS)
        {
            int layers = (int)_KettleTerrainLayers.x;
            if (layers <= 0)
            {
                half slope = (half)(1.0 - saturate(normalWS.y));
                half rock = smoothstep(_SlopeStart, max(_SlopeEnd, _SlopeStart + 0.01h), slope);
                half3 albedo = lerp(_GroundColor.rgb, _SlopeColor.rgb, rock);
                float n = KettleTerrainNoise(positionWS.xz * 0.06) * 0.65 + KettleTerrainNoise(positionWS.xz * 0.31) * 0.35;
                albedo *= (half)(1.0 + (n - 0.5) * 2.0 * _Variation);
                return KettleTerrainData(albedo, _Smoothness);
            }
            // the control map's texels are centred on the heightmap's samples
            float2 res = max(_Control_TexelSize.zw, 1.0);
            float2 cuv = uv * (res - 1.0) / res + 0.5 / res;
            half4 w = SAMPLE_TEXTURE2D(_Control, sampler_Control, cuv);
            if (layers < 4) w.a = 0;
            if (layers < 3) w.b = 0;
            if (layers < 2) w.g = 0;
            if (layers < 2) w.r = 1;
            w /= max(dot(w, half4(1, 1, 1, 1)), 1e-3h);
            half4 c = SAMPLE_TEXTURE2D(_Splat0, sampler_Splat0, uv * _Splat0_ST.xy + _Splat0_ST.zw) * w.r;
            if (w.g > 0) c += SAMPLE_TEXTURE2D(_Splat1, sampler_Splat0, uv * _Splat1_ST.xy + _Splat1_ST.zw) * w.g;
            if (w.b > 0) c += SAMPLE_TEXTURE2D(_Splat2, sampler_Splat0, uv * _Splat2_ST.xy + _Splat2_ST.zw) * w.b;
            if (w.a > 0) c += SAMPLE_TEXTURE2D(_Splat3, sampler_Splat0, uv * _Splat3_ST.xy + _Splat3_ST.zw) * w.a;
            return KettleTerrainData(c.rgb, _Smoothness);
        }

        KettleLitData KettleLitSurface(float2 uv) { return KettleTerrainData(_GroundColor.rgb, _Smoothness); }
        ENDHLSL

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite On
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex KettleLitForwardVertex
            #pragma fragment KettleLitForwardFragment
            #define KETTLE_LIT_SURFACE_WS
            #pragma shader_feature_local _RECEIVE_SHADOWS_OFF
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fog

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
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex KettleLitShadowVertex
            #pragma fragment KettleLitShadowFragment
            #include "KettleLit.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R
            Cull Back

            HLSLPROGRAM
            #pragma target 3.0
            #pragma vertex KettleLitDepthVertex
            #pragma fragment KettleLitDepthFragment
            #include "KettleLit.hlsl"
            ENDHLSL
        }
    }

    Fallback "Hidden/InternalErrorShader"
}
