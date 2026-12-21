// Ground fog ("Kettle/Ground Fog", drawn by Bards' GroundFog with Graphics.RenderMesh of one full-screen triangle):
// Kettle's take on Bards' ray-marched mist lying on the ground. Each pixel walks its view ray from the camera to what
// the depth buffer says it hits (or the fog's radius), sampling the fog at `steps` points packed toward the eye and
// jittered per pixel. At each point: the floor under it (the terrain's heights, plus water standing there from the
// mist map), how much fog lies there, thinning with height under a billowing top, broken into patches and wisps by
// drifting noise, thinned where something pushed it (the sim); lit by the sky ambient and the sun (in the sun's
// shadow) with a forward glow into it, darker toward the bottom, tinted toward the distance fog. Drawn after the
// opaque scene, premultiplied.
// SDL3 GPU bindings as lit.hlsl's (it shares lit.hlsli: the frame, the sun's shadow map at t0): the scene's depth,
// heights, mist map, noise and sim take the material slots t1..t5, and the fog's values b1 space3.
#define GRASS
#include "lit.hlsli"
#include "fullscreen.hlsli"

#define SceneDepth BaseColorMap
#define SceneDepthSampler BaseColorSampler
#define FogHeightmap NormalMap
#define FogHeightSampler NormalSampler
#define FogMistMap MetalRoughMap
#define FogMistSampler MetalRoughSampler
#define FogNoise OcclusionMap
#define FogNoiseSampler OcclusionSampler
#define FogSim EmissiveMap
#define FogSimSampler EmissiveSampler

cbuffer GroundFog : register(b1, space3)
{
    row_major float4x4 InverseViewProjection;   // the draw's (jittered) view-projection, inverted
    float4 TerrainPos;   // xyz the terrain's origin, w 1 with heights
    float4 TerrainSize;  // xyz its size, w the heights' resolution
    float4 MistRect;     // xy the map's south-west corner (world x, z), z 1 / its size, w metres per unit of G
    float4 SimWindow;    // xy the sim's centre, z its size, w 1 while it runs
    float4 Shape;        // height, density, height falloff, height variation
    float4 Wisp;         // 1 / billow size, 1 / wisp size, patchiness, churn
    float4 Amounts;      // everywhere, in misty places, wind (xz)
    float4 Colour;       // linear
    float4 Light;        // ambient, sun scatter, forward scatter, forward sharpness
    float4 Light2;       // horizon tint, bottom shade, shadow strength
    float4 Soft;         // y near clear, z near fade
    float4 Extent;       // radius, edge fade from, steps
    float4 Params;       // x noise texels a side, y time (s), z a pixel's angle (radians)
};

// Unity's terrain heights run 0..32766/65535 of the terrain's height
#define FOG_TERRAIN_MAX_HEIGHT (32766.0 / 65535.0)
#define FOG_MAX_STEPS 64

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

float GroundHeight(float2 xz)
{
    if (TerrainPos.w < 0.5) return TerrainPos.y;
    float res = max(TerrainSize.w, 2.0);
    float2 uv = (xz - TerrainPos.xz) / TerrainSize.xz;
    uv = uv * (res - 1.0) / res + 0.5 / res;
    float h = FogHeightmap.SampleLevel(FogHeightSampler, uv, 0).r;
    return TerrainPos.y + h * TerrainSize.y / FOG_TERRAIN_MAX_HEIGHT;
}

// the floor the fog lies on (the ground, or the water standing on it) and how much fog the place holds:
// x floor height, y mist, z solid ground
float3 Floor(float2 xz)
{
    float2 mapUV = (xz - MistRect.xy) * MistRect.z;
    float4 map = FogMistMap.SampleLevel(FogMistSampler, mapUV, 0);
    bool onMap = all(mapUV >= 0.0) && all(mapUV <= 1.0);
    float lift = onMap ? map.g * MistRect.w : 0.0;
    return float3(GroundHeight(xz) + lift, onMap ? map.r : 0.0, onMap ? 1.0 - map.b : 1.0);
}

// the fog's shape at one point: billows and wisps drifting on the wind, the top rising and dipping with the billows,
// thinner going up, broken into patches
float FogProfile(float2 xz, float above, float lodBillow, float lodWisp, float2 wind, float churn, float2 roll, out float h)
{
    above = max(above, 0.0);
    float billow = FogNoise.SampleLevel(FogNoiseSampler, (xz - wind) * Wisp.x + float2(churn * 0.11, 0.0), lodBillow).r;
    float wisp = FogNoise.SampleLevel(FogNoiseSampler, (xz - wind * 1.4) * Wisp.y + roll + above * 0.05, lodWisp).g;
    float shape = billow * 0.7 + wisp * 0.3;
    float top = max(Shape.x * (1.0 + Shape.w * (shape * 2.0 - 1.0)), 0.05);
    h = above / top;
    float vertical = exp(-h * Shape.z) * (1.0 - smoothstep(0.65, 1.0, h));
    float patch = lerp(1.0, smoothstep(0.2, 0.8, shape) * 1.5, Wisp.z);
    return vertical * patch;
}

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float rawDepth = SceneDepth.SampleLevel(SceneDepthSampler, i.uv, 0).r;
    float4 s = mul(float4(i.uv.x * 2 - 1, 1 - i.uv.y * 2, rawDepth, 1), InverseViewProjection);
    float3 surface = s.xyz / s.w;
    float3 eye = CameraPosition.xyz;
    float3 toSurface = surface - eye;
    float surfaceDist = length(toSurface);
    float3 view = toSurface / max(surfaceDist, 1e-4);

    float radius = Extent.x;
    float nearClear = Soft.y;
    float end = min(surfaceDist, radius);
    if (end <= nearClear) discard;

    float topMax = Shape.x * (1.0 + Shape.w);
    float t = Params.y;
    float2 wind = Amounts.zw * t;
    float churn = Wisp.w * t;
    float2 roll = float2(sin(churn * 1.7), cos(churn * 1.3)) * 0.35;

    // per-pixel jitter of where the samples fall (interleaved gradient noise): steps become a fine grain
    float jitter = frac(52.9829189 * frac(dot(i.position.xy, float2(0.06711056, 0.00583715))));

    int steps = (int)clamp(Extent.z, 4.0, (float)FOG_MAX_STEPS);
    float span = end - nearClear;
    float pixelAngle = Params.z;
    float texelsBillow = Params.x * Wisp.x;
    float texelsWisp = Params.x * Wisp.y;

    // light that doesn't change along the ray
    float3 sunDir = SunDirection.w > 0 ? normalize(SunDirection.xyz) : float3(0, 1, 0);
    float3 sunColor = SunDirection.w > 0 ? SunColor.rgb : 0;
    float forward = pow(saturate(dot(view, sunDir)), Light.w) * Light.z;
    float3 sky = Sky.rgb * Light.x;
    float3 sunLight = sunColor * (Light.y + forward);
    float3 albedo = lerp(Colour.rgb, FogColor.w > 0 ? FogColor.rgb : Colour.rgb, Light2.x);

    float transmittance = 1.0;
    float3 scattered = 0.0;
    float weightedDist = 0.0;
    float prev = 0.0;

    [loop] for (int k = 0; k < FOG_MAX_STEPS; k++)
    {
        if (k >= steps || transmittance < 0.01) break;
        // samples packed toward the eye (quadratic), jittered within each step
        float a = (k + jitter) / steps;
        float b = (k + 1.0) / steps;
        float d = nearClear + span * a * a;
        float dt = span * b * b - prev;
        prev = span * b * b;

        float3 p = eye + view * d;
        float3 fl = Floor(p.xz);
        float above = p.y - fl.x;
        if (above <= 0.0 || above > topMax) continue;

        float amount = max(Amounts.x, fl.y * Amounts.y) * saturate(fl.z);
        if (amount <= 0.001) continue;

        // noise blurred to what one step and one pixel span here
        float blur = max(dt * 0.5, d * pixelAngle);
        float h;
        float profile = FogProfile(p.xz, above, log2(max(blur * texelsBillow, 1.0)), log2(max(blur * texelsWisp, 1.0)), wind, churn, roll, h);
        if (profile <= 0.0) continue;

        // pushed aside (the sim), inside its window
        float pushed = 1.0;
        if (SimWindow.w > 0.5)
        {
            float2 off = abs(p.xz - SimWindow.xy);
            float inside = 1.0 - smoothstep(SimWindow.z * 0.38, SimWindow.z * 0.48, max(off.x, off.y));
            float sim = FogSim.SampleLevel(FogSimSampler, p.xz / SimWindow.z, 0).b;
            pushed = lerp(1.0, sim, inside);
        }

        // clear near the camera, fading out toward the fog's edge
        float nearIn = saturate((d - nearClear) / max(Soft.z, 0.01));
        float fromEye = length(p.xz - eye.xz);
        float edge = 1.0 - smoothstep(radius * Extent.y, radius, fromEye);

        float density = Shape.y * amount * profile * pushed * nearIn * edge;
        float stepAlpha = 1.0 - exp(-density * dt);
        if (stepAlpha <= 1e-4) continue;

        float shadow = lerp(1.0, SunShadowFiltered(p, sunDir, sunDir, 0)   /* one tap a step: the march's jitter softens it */, Light2.z);
        float shade = lerp(1.0 - Light2.y, 1.0, saturate(h));
        float3 light = (sky + sunLight * shadow) * shade;

        float w = transmittance * stepAlpha;
        scattered += albedo * light * w;
        weightedDist += d * w;
        transmittance *= 1.0 - stepAlpha;
    }

    float alpha = 1.0 - transmittance;
    if (alpha <= 0.002) discard;
    // the distance fog over it, at the fog's own (weighted) distance
    float3 mid = eye + view * (weightedDist / alpha);
    float3 color = Fogged(scattered / alpha, mid, 0);
    return float4(color * alpha, alpha);
}
