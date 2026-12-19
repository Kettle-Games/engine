// Grass tufts for "Bards/Grass" (Bards' GrassField draws them with Graphics.RenderMeshInstanced): Kettle's take on
// Bards' own grass shader. Each tuft is an instance whose matrix carries its root, its height (the up column's
// length) and its rank (width ÷ height, 0.8..1.2); the tuft mesh's uv.x is the blade's own random, uv.y how far up
// the blade the vertex is. Coloured from the ground under the root (its colour map), darker at the root and lighter,
// tip-tinted at the top, every tuft and blade its own shade, the field broken into warm and cool patches; lit as
// the ground is, wrapped, its normal a field of soft mounds; the sun shines through the tips. Bent by a slowly
// turning comb, swells rolling over the field, Bards' wind (_BardsWind) with flutter and gust patches, and pushed
// apart round the GrassBenders' feet. Tufts thin out and shrink away with distance, the last fading into the
// ground's own colour. Two-sided, casts no shadow, takes the sun's.
// SDL3 GPU bindings as lit.hlsl's (it shares lit.hlsli), plus the instances (instance.hlsli) and the grass's values
// at b2 space1 (vertex) and b1 space3 (pixel, in place of the lit material).
#define GRASS
#include "lit.hlsli"
#include "instance.hlsli"

cbuffer GrassVertex : register(b2, space1)
{
    float4 Mound;       // 1/size, height, tuft roundness, roundness (the canopy's)
    float4 Comb;        // 1/size, strength, tuft reach, flutter
    float4 Fade;        // thin from, draw distance, ground blend from, edge noise (m)
    float4 Thin;        // thin to, far density, widen, fade from
    float4 Motion;      // edge 1/noise scale, wind scale, push amount, time (s)
    float4 Wind;        // Bards' _BardsWind: xy direction × strength, z gust phase, w gust size
    float4 Wave;        // 1/size, strength, sheen, speed (m/s)
    float4 Sway;        // amount, 2π/length, 2π·speed/length
    float4 Eye;         // camera position, w benders
    float4 GroundRect;  // x, z, 1/width, 1/depth
    float4 Shade;       // root shade, tip shade, shade curve, variation
    float4 TipTint;     // rgb (linear), w blade variation
    float4 Patch;       // 1/scale, variation, tint amount, lean shade
    float4 PatchTint;   // rgb (linear)
    float4 PatchCool;   // rgb (linear)
    float4 Benders[16]; // xyz feet, w push radius (m)
};

cbuffer GrassPixel : register(b1, space3)
{
    float4 Look;        // x wrap, y the ground's wrap, z the ground's brightness, w saturation
    float4 Look2;       // x translucency
};

struct GrassOut
{
    float4 position : SV_Position;
    float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float3 shade : TEXCOORD2;    // multiplies the ground's colour
    float2 groundUV : TEXCOORD3;
    float2 upFade : TEXCOORD4;   // up the blade 0..1, how far it has faded into the ground 0..1
};

float GrassHash(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float GrassNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = GrassHash(i), b = GrassHash(i + float2(1, 0)), c = GrassHash(i + float2(0, 1)), d = GrassHash(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// the noise's gradient (in noise units): the mound field's slope
float2 GrassNoiseSlope(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f), du = 6.0 * f * (1.0 - f);
    float a = GrassHash(i), b = GrassHash(i + float2(1, 0)), c = GrassHash(i + float2(0, 1)), d = GrassHash(i + float2(1, 1));
    float k = a - b - c + d;
    return float2(du.x * ((b - a) + k * u.y), du.y * ((c - a) + k * u.x));
}

GrassOut VSMain(VSIn i, uint instance : SV_InstanceID)
{
    Instance at = Instances[InstanceParams.x + instance];
    float3 root = float3(at.c0.w, at.c1.w, at.c2.w);
    float3 upAxis = float3(at.c0.y, at.c1.y, at.c2.y);
    float height = length(upAxis);
    float width = length(float3(at.c0.x, at.c1.x, at.c2.x));
    float rank = saturate((width / max(height, 1e-4) - 0.8) / 0.4);
    float3 p = InstancePoint(at, i.position);
    float up = i.uv.y;

    // mounds: taller on the tops of a soft field, shorter in its hollows
    float mound = 1.0 + Mound.y * (GrassNoise(root.xz * Mound.x) * 2.0 - 1.0);
    p = root + (p - root) * mound;
    height *= mound;
    float2 out2 = (p.xz - root.xz) / max(width * Comb.z, 1e-3);

    // thinning: each tuft shrinks away at its own distance (its rank), the edge pulled in by noise
    float dist = length(root - Eye.xyz);
    float edge = GrassNoise(root.xz * Motion.x) * 0.7 + GrassNoise(root.xz * Motion.x * 2.7 + 5.0) * 0.3;
    float d = dist + edge * Fade.w;
    float density = lerp(1.0, Thin.y, smoothstep(Fade.x, Thin.x, d));
    float keep = density * (1.0 - smoothstep(Thin.w, Fade.y, d));
    float shrink = saturate((keep * 1.15 - rank) / 0.15);
    float widen = pow(max(density, 0.05), -Thin.z);
    float ground = smoothstep(Fade.z, Fade.y, d);
    p = root + (p - root) * shrink;
    p.xz = root.xz + (p.xz - root.xz) * widen;
    float2 canopy = GrassNoiseSlope(p.xz * Mound.x);

    float2 offset = 0, shaped = 0;
    float lean = height * up * up * shrink;   // metres the tip can move
    // comb: a lean that turns slowly across the field, so neighbours run together like brush strokes
    float combAngle = GrassNoise(root.xz * Comb.x + 73.0) * 12.566371;
    float2 comb = float2(cos(combAngle), sin(combAngle)) * (Comb.y * lean);
    offset += comb; shaped += comb;
    float time = Motion.w;
    float strength = length(Wind.xy);
    float2 windDir = strength > 1e-5 ? Wind.xy / strength : float2(0.8, 0.6);
    // swells rolling over the field
    float swell = dot(root.xz, windDir) * Sway.y - time * Sway.z + GrassNoise(root.xz * 0.06) * 4.0;
    float2 swayed = windDir * (Sway.x * lean * (0.5 + 0.5 * sin(swell)));
    offset += swayed; shaped += swayed;
    float wave = 0;
    if (strength > 1e-5)
    {
        float along = dot(root.xz, windDir) * Wind.w;
        float seed = GrassHash(root.xz) * 6.2831853;
        float gust = 0.55 + 0.45 * sin(Wind.z - along);
        float swing = 0.3 * sin(Wind.z * 2.3 - along * 1.7 + seed);
        float flutter = Comb.w * sin(Wind.z * 7.3 + i.uv.x * 37.0 + seed);
        offset += windDir * (strength * Motion.y * lean * (gust + swing + flutter));
        shaped += windDir * (strength * Motion.y * lean * gust);
        // gust patches carried downwind, pressing the grass over
        float2 wp = (root.xz - windDir * (time * Wave.w)) * Wave.x;
        float n = GrassNoise(wp) * 0.65 + GrassNoise(wp * 2.1 + 31.0) * 0.35;
        wave = smoothstep(0.4, 0.8, n);
        float2 press = windDir * (strength * Motion.y * lean * wave * Wave.y);
        offset += press; shaped += press;
    }
    // bodies: pushed away from each bender's feet
    int count = (int)Eye.w;
    for (int b = 0; b < 16; b++)
    {
        if (b >= count) break;
        float4 bender = Benders[b];
        float2 away = root.xz - bender.xz;
        float bd = length(away);
        if (bd < bender.w && abs(root.y - bender.y) < 1.5)
        {
            float f = 1.0 - bd / bender.w;
            float2 push = away / max(bd, 1e-3) * (f * f * Motion.z * lean);
            offset += push; shaped += push;
        }
    }
    // bending keeps the blade's length: what leans over comes down
    float drop = min(dot(offset, offset) / (2.0 * max(height * up, 0.02)), height * up * 0.9);
    p += float3(offset.x, -drop, offset.y);

    GrassOut o;
    o.world = p;
    o.position = mul(float4(p, 1), ViewProjection);
    o.groundUV = (root.xz - GroundRect.xy) * GroundRect.zw;
    // the colour, as a factor of the ground's
    float shadeUp = lerp(Shade.x, Shade.y, pow(up, Shade.z));
    float3 tint = lerp(float3(1, 1, 1), TipTint.rgb, up);
    float vary = (1.0 + (GrassHash(root.xz * 1.7 + 11.0) - 0.5) * 2.0 * Shade.w) * (1.0 + (i.uv.x - 0.5) * 2.0 * TipTint.w);
    float2 pp = root.xz * Patch.x;
    float patchShade = GrassNoise(pp) * 0.65 + GrassNoise(pp * 2.3 + 17.0) * 0.35;
    float tintNoise = GrassNoise(pp * 0.7 + 41.0);
    float3 k = shadeUp * tint * vary * (1.0 + (patchShade - 0.5) * 2.0 * Patch.y) * (1.0 + wave * Wave.z * up);
    k = lerp(k, k * PatchTint.rgb * 1.3, smoothstep(0.45, 0.85, tintNoise) * Patch.z);
    k = lerp(k, k * PatchCool.rgb * 1.15, smoothstep(0.55, 0.15, tintNoise) * Patch.z);
    o.shade = k;
    // the canopy's normal: the mound field's slope and a little of the tuft's dome, tipped the way it leans
    float2 tilt = (-canopy * Mound.w + out2 * Mound.z) * (0.3 + 0.7 * up) + shaped / max(height, 0.05) * (Patch.w * up);
    float3 domed = normalize(float3(tilt.x, 1, tilt.y));
    o.normal = normalize(lerp(domed, normalize(upAxis), ground));
    o.upFade = float2(saturate(up), ground);
    return o;
}

float4 PSMain(GrassOut i) : SV_Target0
{
    float up = i.upFade.x, fade = i.upFade.y;
    // the colour map is stored top row first (Unity's row 0 is the bottom)
    float3 ground = BaseColorMap.SampleLevel(BaseColorSampler, float2(i.groundUV.x, 1 - i.groundUV.y), 2).rgb;
    float3 albedo = ground * i.shade;
    float luma = dot(albedo, float3(0.2126, 0.7152, 0.0722));
    albedo = max(lerp(luma.xxx, albedo, Look.w), 0);
    albedo = lerp(albedo, ground * Look.z, fade);

    float3 n = normalize(i.normal);
    float3 v = normalize(CameraPosition.xyz - i.world);
    float3 ambient = lerp(Ground.rgb, Sky.rgb, n.y * 0.5 + 0.5);
    float3 color = albedo * ambient;
    if (SunDirection.w > 0)
    {
        float3 l = normalize(SunDirection.xyz);
        float shadow = SunShadow(i.world, n, l);
        // wrapped: lit as the ground is, the light reaching round the mounds
        float w = lerp(Look.x, Look.y, fade);
        float diffuse = saturate((dot(n, l) + w) / (1 + w));
        color += albedo * SunColor.rgb * diffuse * shadow;
        // the sun through the blades, looking toward it; most at the tips, less in shadow
        float through = pow(saturate(dot(-v, l)), 3.0);
        color += albedo * SunColor.rgb * (through * Look2.x * up * (1 - fade) * lerp(0.25, 1.0, shadow));
    }
    if (Counts.y != 0)
    {
        for (uint li = 0; li < Counts.x; li++) color += PointLightAt(li, i.world, n, v, albedo, 0, 1);
    }
    else if (Counts.x > 0)
    {
        uint tx = min((uint)(i.position.x * ClusterGrid.x * Screen.z), (uint)ClusterGrid.x - 1);
        uint ty = min((uint)(i.position.y * ClusterGrid.y * Screen.w), (uint)ClusterGrid.y - 1);
        float depth = max(dot(i.world - CameraPosition.xyz, CameraForward.xyz), ClusterDepth.x);
        uint tz = min((uint)(log(depth / ClusterDepth.x) * ClusterDepth.y), (uint)ClusterGrid.z - 1);
        uint2 range = Clusters[(tz * (uint)ClusterGrid.y + ty) * (uint)ClusterGrid.x + tx];
        for (uint k = 0; k < range.y; k++) color += PointLightAt(ClusterLights[range.x + k], i.world, n, v, albedo, 0, 1);
    }
    if (FogColor.w > 0)
    {
        float dist = distance(i.world, CameraPosition.xyz);
        float f = FogParams.x < 1.5 ? saturate((dist - FogParams.y) / max(FogParams.z - FogParams.y, 1e-3))
                : FogParams.x < 2.5 ? 1 - exp(-FogParams.w * dist)
                : 1 - exp(-(FogParams.w * dist) * (FogParams.w * dist));
        color = lerp(color, FogColor.rgb, f * FogColor.w);
    }
    return float4(color, 1);
}
