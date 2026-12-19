// Bards' sky ("Bards/Gradient Sky", RenderSettings.skybox, set by its Atmosphere), drawn behind everything when the
// camera clears to its skybox: a three-colour gradient (zenith, horizon, below), the sun's band and halo along the
// horizon, a vivid upper sky, stars and the moon at night, flat clouds overhead lit from the sun's side, the hard sun
// disc, and the world's height fog over it all, so the far haze and the sky behind it are one (bardsfog.hlsli).
// Kettle's take on Bards' sky shader. One full-screen triangle; each pixel's view direction from the inverse of the
// camera's view-projection. SDL3 GPU bindings: the sky's values at b0 space3.

#include "fullscreen.hlsli"

cbuffer Sky : register(b0, space3)
{
    row_major float4x4 InverseViewProjection;
    float4 CameraPosition;
    float4 FogColor;          // linear: the scene's fog colour (the horizon haze)
    float4 BardsFogSun, BardsFogSunColor, BardsFogHalo, BardsHeightFog, BardsFogSky, BardsFogZenith, BardsFogLimit;
    float4 ZenithColor, HorizonColor, GroundColor;   // linear
    float4 Shape;             // sky curve, ground sharpness, exposure, vibrance
    float4 SunDirection;      // toward the sun
    float4 SunColor;          // linear
    float4 SunShape;          // sun size (degrees), halo size (degrees), halo strength, horizon glow
    float4 CloudColor, CloudShadeColor;   // linear
    float4 Clouds;            // coverage, edge softness, scale, drift
    float4 MoonDirection;
    float4 MoonColor;         // linear
    float4 MoonShape;         // size (degrees), glow, sky haze, time (s)
    float4 Stars;             // intensity, density, chance, angle (radians)
    float4 StarAxis;
};

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

#include "bardsfog.hlsli"

float SkyHash(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float SkyNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(SkyHash(i), SkyHash(i + float2(1, 0)), u.x), lerp(SkyHash(i + float2(0, 1)), SkyHash(i + float2(1, 1)), u.x), u.y);
}

float CloudNoise(float2 p)
{
    return SkyNoise(p) * 0.6 + SkyNoise(p * 2.03 + 17.1) * 0.28 + SkyNoise(p * 4.11 + 41.7) * 0.12;
}

float3 Hash33(float3 p)
{
    p = frac(p * float3(0.1031, 0.1030, 0.0973));
    p += dot(p, p.yxz + 33.33);
    return frac((p.xxy + p.yxx) * p.zyx);
}

// v turned by angle about the unit axis k
float3 Turned(float3 v, float3 k, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return v * c + cross(k, v) * s + k * dot(k, v) * (1.0 - c);
}

// a fixed star field turning about the pole: at most one star a cell of a grid through the sky sphere
float3 StarField(float3 d)
{
    float3 p = Turned(d, normalize(StarAxis.xyz + float3(0, 1e-5, 0)), Stars.w) * Stars.y;
    float3 cell = floor(p);
    float3 h = Hash33(cell);
    if (h.x > Stars.z) return 0;
    float3 centre = normalize(cell + 0.25 + h * 0.5) * Stars.y;
    float r = 0.06 + 0.1 * h.y * h.y;
    float star = saturate(1.0 - length(p - centre) / r);
    star *= star;
    float twinkle = 0.75 + 0.25 * sin(MoonShape.w * (1.5 + h.z * 3.0) + h.y * 40.0);
    float3 tint = lerp(float3(0.75, 0.85, 1.0), float3(1.0, 0.9, 0.75), h.z);
    return tint * star * twinkle * (0.35 + 0.65 * h.y);
}

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float4 far = mul(float4(i.uv.x * 2 - 1, 1 - i.uv.y * 2, 1, 1), InverseViewProjection);
    float3 d = normalize(far.xyz / far.w - CameraPosition.xyz);
    float y = d.y;

    float3 sky = BardsSkyGradient(y, HorizonColor.rgb, ZenithColor.rgb, Shape.x);
    float3 below = lerp(HorizonColor.rgb, GroundColor.rgb, saturate(-y * Shape.y));
    float3 color = y >= 0 ? sky : below;

    float3 sunDir = normalize(SunDirection.xyz + float3(0, 1e-5, 0));
    float angle = acos(clamp(dot(d, sunDir), -1.0, 1.0)) * (180.0 / BardsPi);
    float halo = SunShape.y > 0 ? pow(saturate(1.0 - angle / SunShape.y), 3.0) : 0;
    color += BardsSunGlow(d, sunDir, SunColor.rgb, SunShape.w, SunShape.y, SunShape.z);
    float up = BardsSkyUp(y);
    color = BardsSkyVibrance(color, y, Shape.w);

    if (Stars.x > 0.001 && y > 0) color += StarField(d) * Stars.x * smoothstep(0.0, 0.25, y);

    float3 moonDir = normalize(MoonDirection.xyz + float3(0, 1e-5, 0));
    float moonAngle = acos(clamp(dot(d, moonDir), -1.0, 1.0)) * (180.0 / BardsPi);
    float moonAA = max(fwidth(moonAngle), 1e-4);
    float moonUp = saturate(moonDir.y * 20.0 + 0.5);
    float moonHalo = MoonShape.x > 0 ? pow(saturate(1.0 - moonAngle / (MoonShape.x * 10.0)), 3.0) : 0;
    color += MoonColor.rgb * moonHalo * MoonShape.y * moonUp;
    float moonDisc = MoonShape.x > 0 ? saturate((MoonShape.x - moonAngle) / moonAA + 0.5) : 0;
    float limb = 1.0 - 0.25 * pow(saturate(moonAngle / max(MoonShape.x, 1e-3)), 2.0);
    float3 moonSurface = MoonColor.rgb * 1.6 * limb * (0.85 + 0.15 * SkyNoise(d.xz * 900.0));

    // clouds: flat blobs on a plane overhead, faded toward the horizon, shaded on the side away from the sun
    float cloudMask = 0;
    if (Clouds.x > 0.001 && y > 0)
    {
        float2 uv = d.xz / (y + 0.12) * Clouds.z + MoonShape.w * Clouds.w * float2(1, 0.35);
        float n = CloudNoise(uv);
        float threshold = 1.0 - Clouds.x;
        float mask = smoothstep(threshold, threshold + Clouds.y, n);
        float lit = smoothstep(threshold, threshold + 0.25, CloudNoise(uv + sunDir.xz * 0.06));
        float3 cloud = lerp(CloudShadeColor.rgb, CloudColor.rgb, saturate(1.0 - lit * 0.6 + halo));
        cloudMask = mask * smoothstep(0.0, 0.18, y);
        color = lerp(color, cloud, cloudMask);
    }

    color = lerp(color, moonSurface, moonDisc * moonUp * saturate(y * 40.0 + 1.0) * (1.0 - cloudMask * 0.85));
    float aa = max(fwidth(angle), 1e-4);
    float disc = SunShape.x > 0 ? saturate((SunShape.x - angle) / aa + 0.5) : 0;
    color = lerp(color, SunColor.rgb * 4.0, disc * saturate(y * 40.0 + 1.0));

    // the world's height fog over the sky, only the sky haze of it on the upper sky
    float haze = BardsHeightFogAmount(d, 100000.0) * lerp(1.0, MoonShape.z, up);
    return float4(lerp(color * Shape.z, BardsHorizonFogColor(d), haze), 1);
}
