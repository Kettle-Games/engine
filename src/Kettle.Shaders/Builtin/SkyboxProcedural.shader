// Kettle's stand-in for the built-in Skybox/Procedural shader: the same properties and sun-disc
// keywords, drawn with an approximate sky of our own: a scattering colour overhead fading into
// haze toward the horizon, sunlight reddened by its path through the air (so low suns turn the
// horizon warm), a
// forward-scattering glow around the sun, the ground colour below the horizon and a sun disc.
// The renderer draws it on a cube centred on the camera; depth is pinned just in front of the far
// plane (reversed Z), so it never covers geometry.
Shader "Skybox/Procedural"
{
    Properties
    {
        [KeywordEnum(None, Simple, High Quality)] _SunDisk ("Sun", Int) = 2
        _SunSize ("Sun Size", Range(0, 1)) = 0.04
        _SunSizeConvergence ("Sun Size Convergence", Range(1, 10)) = 5
        _AtmosphereThickness ("Atmosphere Thickness", Range(0, 5)) = 1.0
        _SkyTint ("Sky Tint", Color) = (0.5, 0.5, 0.5, 1)
        _GroundColor ("Ground", Color) = (0.369, 0.349, 0.341, 1)
        _Exposure ("Exposure", Range(0, 8)) = 1.3
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma target 2.0
            #pragma vertex vert
            #pragma fragment frag
            // No keyword (a material that never set one) draws the high-quality disc, as _SunDisk's default.
            #pragma multi_compile_local _ _SUNDISK_NONE _SUNDISK_SIMPLE _SUNDISK_HIGH_QUALITY

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _SkyTint;
                half4 _GroundColor;
                half _SunSize;
                half _SunSizeConvergence;
                half _AtmosphereThickness;
                half _Exposure;
            CBUFFER_END

            struct Attributes
            {
                float4 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 directionWS : TEXCOORD0;
            };

            Varyings vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS.xyz);
                // Reversed Z: just in front of the far plane (0), behind everything else.
                output.positionCS.z = output.positionCS.w * 1e-5;
                output.directionWS = TransformObjectToWorldDir(input.positionOS.xyz, false);
                return output;
            }

            // Per-unit-air-mass loss of sunlight (blue goes first) and the sky's scattering colour.
            static const float3 kExtinction = float3(0.05, 0.11, 0.25);
            static const float3 kScatter = float3(0.07, 0.19, 0.50);

            // Air the view ray crosses, relative to straight up (grows toward the horizon).
            float AirMass(float height) { return 1.0 / (max(height, 0.0) + 0.015); }

            half4 frag(Varyings input) : SV_Target
            {
                float3 dir = normalize(input.directionWS);
                float3 toSun = _MainLightPosition.xyz;
                toSun = dot(toSun, toSun) > 1e-6 ? normalize(toSun) : float3(0, 1, 0);
                float3 lightColor = _MainLightColor.rgb;
                if (dot(lightColor, lightColor) <= 1e-8) lightColor = float3(1, 1, 1);
                float thickness = _AtmosphereThickness;

                // The tint's hue (grey = neutral), steering the scattering colour.
                float3 tint = max(_SkyTint.rgb, 1e-3);
                tint /= max(dot(tint, float3(1.0, 1.0, 1.0) / 3.0), 1e-3);
                float3 scatter = kScatter * lerp(float3(1, 1, 1), tint, 0.75);

                // Sunlight after its path to here: warm and dim when the sun is low. The light that
                // scatters down from high up has crossed less air (the overhead sky stays blue at dusk).
                float sunHeight = toSun.y;
                float sunAirMass = 1.0 / (max(sunHeight, -0.05) + 0.12);
                float3 sunlight = lightColor * exp(-kExtinction * thickness * sunAirMass);
                float3 sunlightHigh = lightColor * exp(-kExtinction * thickness * sunAirMass * 0.35);
                float day = smoothstep(-0.15, 0.05, sunHeight);

                // Sky: the scattering colour overhead, fading into a haze of plain (possibly reddened)
                // sunlight as the view ray crosses more air toward the horizon.
                float viewHeight = dir.y;
                float3 overhead = scatter * thickness * sunlightHigh;
                float hazeAmount = 1.0 - exp(-thickness * 0.08 * max(AirMass(viewHeight) - 1.0, 0.0));
                float3 sky = lerp(overhead, sunlight * float3(0.78, 0.85, 0.92), hazeAmount) * day;

                // Forward scattering around the sun (Henyey-Greenstein, g = 0.76).
                float cosTheta = dot(dir, toSun);
                const float g = 0.76;
                float hg = (1.0 - g * g) / pow(max(1.0 + g * g - 2.0 * g * cosTheta, 1e-4), 1.5);
                float haze = 1.0 - exp(-0.35 * thickness * AirMass(viewHeight));
                sky += sunlight * (0.012 * hg * haze * day);

                // Ground below the horizon (lit by the sun and the sky), blended over a narrow band.
                float3 ground = _GroundColor.rgb * (sunlight * saturate(sunHeight + 0.1) + 0.15 * day);
                float below = smoothstep(0.0, -0.03, viewHeight);
                float3 color = lerp(sky, ground, below);

                // The sun disc, angular radius from _SunSize.
            #if !defined(_SUNDISK_NONE)
                float angle = sqrt(max(2.0 * (1.0 - cosTheta), 0.0));
                float radius = max(_SunSize * 0.5, 1e-4);
                #if defined(_SUNDISK_SIMPLE)
                    float disc = 1.0 - smoothstep(radius * 0.85, radius, angle);
                #else
                    // A soft rim; higher convergence = a harder edge.
                    float disc = pow(saturate(1.0 - angle / radius), 1.0 / max(_SunSizeConvergence, 1.0));
                #endif
                color += sunlight * (disc * 12.0 * (1.0 - below));
            #endif

                return half4((half3)(color * _Exposure), 1.0h);
            }
            ENDHLSL
        }
    }

    Fallback Off
}
