// Bards' water ("Kettle/Water": lakes, ponds, the moat, the swamp, rivers), ported from Bards' own shader. Drawn in
// its own pass after the opaque scene, replacing what's under it: the bed is the opaque picture seen through the
// surface (bent by the waves), its position rebuilt from the depth. Beer–Lambert per channel toward the shallow
// colour, the deep colour scattering in, caustics on the bed, Schlick toward the Bards sky colour along the reflected
// ray, a broken foam band and a bright rim along every shore (metres from the waterline, from the depth and how fast it
// deepens on screen), streaks down rivers, a sheen, glints broadening into a long sun path, twinkling sparkle flecks,
// a soft edge into the ground, then Bards' fog. Rivers carry their waves downstream along the mesh's uv1 (world xz)
// in two phases, so they never stretch round bends. No depth attachment: the scene's depth is read, and what stands in
// front of the water keeps its pixels.
// SDL3 GPU bindings as lit.hlsl's (it shares lit.hlsli: the frame, the sun's shadow map at t0, the lights): the opaque
// picture at t1 and its depth at t2 (the material slots), the water's values at b1 space3; the vertex shader reads the
// mesh's uv1 from its extras (t0 space0) and whether it has them (b1 space1).
#define GRASS   // lit.hlsli without its own surface: the frame, the textures, the lights and the shadows
#include "lit.hlsli"

#define SceneColor BaseColorMap
#define SceneColorSampler BaseColorSampler
#define SceneDepth NormalMap
#define SceneDepthSampler NormalSampler

struct VertexExtra { float4 color; float4 uv1; float4 uv2; };
StructuredBuffer<VertexExtra> Extras : register(t0, space0);

cbuffer WaterVertex : register(b1, space1)
{
    uint4 VertexParams;     // x 1: the mesh has extras (uv1: the downstream direction)
};

cbuffer Water : register(b1, space3)
{
    float4 Depth;           // the projection's z terms: raw depth = x + y / eye; z the depth's smallest step near 1 (2^-24)
    float4 Deep;            // rgb deep colour leaned to the body's (linear), w murk per m
    float4 Shallow;         // rgb shallow colour leaned to the body's (linear), w tint depth (m)
    float4 Colour;          // x shallow glow; w time (s)
    float4 FoamColor;       // rgb (linear)
    float4 Foam;            // width m out, scale, drift, river amount
    float4 RimColor;        // rgb (linear)
    float4 Rim;             // width m out, strength, lap speed, lap size m
    float4 Edge;            // x softness (m); y waves fade (m); z glint path distance (m); w sky reflection
    float4 Waves;           // size m, speed, strength, refraction
    float4 Glint;           // strength, sharpness, threshold, shine
    float4 Sparkle;         // strength, cells per m, size, stretch
    float4 SparkleMore;     // twinkle per s, share lit, sun bias, fade m
    float4 Caustics;        // strength, scale m, speed, depth m
    float4 Flow;            // river flow m/s, phase seconds
    float4 Shade;           // rgb the shadow tint (already blended by its strength), w Bards' extra wrap
};

struct WaterOut
{
    float4 position : SV_Position;
    float3 world : TEXCOORD0;
    float2 flowDir : TEXCOORD1;
    float4 ribbon : TEXCOORD2;   // Kettle's river ribbon (River): across 0..1, its width (m), its edges' fade (m), 1; else 0
};

WaterOut VSMain(VSIn i, uint vertex : SV_VertexID)
{
    WaterOut o;
    float4 world = mul(float4(i.position, 1), Model);
    o.world = world.xyz;
    o.position = mul(world, ViewProjection);
    o.flowDir = VertexParams.x != 0 ? Extras[vertex].uv1.xy : float2(0, 0);
    o.ribbon = VertexParams.x != 0 ? Extras[vertex].uv2 : float4(0, 0, 0, 0);
    return o;
}

float WaterHash(float2 p)
{
    p = frac(p * float2(123.34, 456.21));
    p += dot(p, p + 45.32);
    return frac(p.x * p.y);
}

float2 WaterHash2(float2 p)
{
    float h = WaterHash(p);
    return float2(h, WaterHash(p + h * 17.13 + 3.7));
}

float WaterNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    return lerp(lerp(WaterHash(i), WaterHash(i + float2(1, 0)), f.x), lerp(WaterHash(i + float2(0, 1)), WaterHash(i + float2(1, 1)), f.x), f.y);
}

// Rivers' streaks and sparkle grids run in a frame turned with the flow. Bards' shader takes it about the world's
// origin: where a river bends (its direction turning over the surface) the turn multiplies into coordinates hundreds of
// metres out, and the pattern is squeezed into long thin lines across the river. Here each is taken about the four
// nearest points of a 6 m grid (each with its own offset) and blended, so a bend only turns the pattern a little.
static const float RiverCell = 6.0;

void RiverCells(float2 p, out float2 base, out float4 weights)
{
    float2 g = p / RiverCell - 0.5;
    base = floor(g);
    float2 f = g - base;
    weights = float4((1.0 - f.x) * (1.0 - f.y), f.x * (1.0 - f.y), (1.0 - f.x) * f.y, f.x * f.y);
}

// p in the flow's frame (across, along) about grid point `corner`, scaled, plus that point's own offset
float2 RiverFrame(float2 p, float2 corner, float2 flowDir, float2 scale)
{
    float2 local = p - (corner + 0.5) * RiverCell;
    return float2(dot(local, float2(-flowDir.y, flowDir.x)), dot(local, flowDir)) * scale + WaterHash2(corner) * 61.0;
}

// a twinkling fleck: one a cell of grid g, at a hashed place in it, on now and then
float Fleck(float2 g, float t)
{
    float2 cell = floor(g), local = frac(g) - 0.5;
    float2 rnd = WaterHash2(cell);
    float2 off = local - (rnd - 0.5) * 0.6;
    float fleck = 1.0 - smoothstep(Sparkle.z * 0.5, Sparkle.z, length(off));
    return fleck * step(1.0 - SparkleMore.y, frac(rnd.x * 7.31 + t * SparkleMore.x * (0.5 + rnd.y)));
}

// value noise and its gradient: x value, yz d/dp
float3 WaterNoiseD(float2 p)
{
    float2 i = floor(p), f = frac(p);
    float2 u = f * f * (3.0 - 2.0 * f), du = 6.0 * f * (1.0 - f);
    float a = WaterHash(i), b = WaterHash(i + float2(1, 0)), c = WaterHash(i + float2(0, 1)), d = WaterHash(i + float2(1, 1));
    float k1 = b - a, k2 = c - a, k3 = a - b - c + d;
    return float3(a + k1 * u.x + k2 * u.y + k3 * u.x * u.y, du * float2(k1 + k3 * u.y, k2 + k3 * u.x));
}

// the surface's slope (dh/dx, dh/dz) at p, drifted by shift: three crossing swells and two noise octaves
float2 WaveSlope(float2 p, float t, float2 shift)
{
    float k = 6.2831853 / max(Waves.x, 0.1);
    float2 slope = 0;
    const float2 dirs[3] = { float2(0.8, 0.6), float2(-0.45, 0.89), float2(0.97, -0.24) };
    const float scales[3] = { 1.0, 1.7, 2.9 };
    const float amps[3] = { 1.0, 0.55, 0.3 };
    [unroll] for (int i = 0; i < 3; i++)
    {
        float kk = k * scales[i];
        float phase = dot(dirs[i], p - shift) * kk + t * Waves.y * (1.0 + i * 0.6) * kk * 0.5;
        slope += dirs[i] * cos(phase) * amps[i];
    }
    float2 q = (p - shift) * k * 1.3 + t * 0.2;
    slope += WaterNoiseD(q).yz * 0.3;
    slope += WaterNoiseD(q * 2.3 + 7.1).yz * 0.15;
    return slope * Waves.z;
}

// the scene's distance along the view at a screen position (the sky: very far)
float SceneEye(float2 uv)
{
    float raw = SceneDepth.SampleLevel(SceneDepthSampler, uv, 0).r;
    return Depth.y / min(raw - Depth.x, -1e-9);
}

// Bards' flat shading of the water's colours (BardsShade, facing up): the ambient tinted on the sunless side, the sun
// wrapped round the terminator, in its shadow, and the point lights
float3 WaterShade(float3 albedo, float3 world, float4 position, float wrap, float sunLit)
{
    const float3 n = float3(0, 1, 0);
    float3 light = AmbientAt(n) * Shade.rgb;
    if (SunDirection.w > 0)
    {
        float w = saturate(wrap + Shade.w);
        light += SunColor.rgb * saturate((normalize(SunDirection.xyz).y + w) / (1 + w)) * sunLit;
    }
    float3 colour = albedo * light;
    float3 v = normalize(CameraPosition.xyz - world);
    if (Counts.y != 0)
    {
        for (uint lf = 0; lf < Counts.x; lf++) colour += PointLightAt(lf, world, n, v, albedo, 0, 1);
    }
    else if (Counts.x > 0)
    {
        uint tx = min((uint)(position.x * ClusterGrid.x * Screen.z), (uint)ClusterGrid.x - 1);
        uint ty = min((uint)(position.y * ClusterGrid.y * Screen.w), (uint)ClusterGrid.y - 1);
        float depth = max(dot(world - CameraPosition.xyz, CameraForward.xyz), ClusterDepth.x);
        uint tz = min((uint)(log(depth / ClusterDepth.x) * ClusterDepth.y), (uint)ClusterGrid.z - 1);
        uint2 range = Clusters[(tz * (uint)ClusterGrid.y + ty) * (uint)ClusterGrid.x + tx];
        for (uint k = 0; k < range.y; k++) colour += PointLightAt(ClusterLights[range.x + k], world, n, v, albedo, 0, 1);
    }
    return colour;
}

float4 PSMain(WaterOut i) : SV_Target0
{
    float t = Colour.w;
    float3 positionWS = i.world;
    float3 toCamera = CameraPosition.xyz - positionWS;
    float viewDist = length(toCamera);
    float3 viewDir = toCamera / max(viewDist, 1e-4);
    float2 screenUV = i.position.xy * Screen.zw;
    float surfaceEye = max(dot(positionWS - CameraPosition.xyz, CameraForward.xyz), 1e-4);

    // what stands in front of the water keeps its pixel (there is no depth test: the depth is read here)
    float straightEye = SceneEye(screenUV);
    bool hidden = straightEye < surfaceEye - (0.02 + surfaceEye * 1e-3);   // dropped at the end (derivatives below)

    bool river = dot(i.flowDir, i.flowDir) > 0.25;
    float2 flowDir = river ? normalize(i.flowDir) : float2(0.6, 0.8);
    float2 across = float2(-flowDir.y, flowDir.x);
    float far = saturate(viewDist / max(Edge.y, 1.0));

    // waves; rivers: two phases of downstream travel, each restarting while the other is strongest
    float2 slope, drift;
    if (river)
    {
        float cycle = max(Flow.y, 0.1);
        float ph0 = frac(t / cycle), ph1 = frac(t / cycle + 0.5);
        float2 s0 = WaveSlope(positionWS.xz, t, flowDir * (ph0 * cycle * Flow.x));
        float2 s1 = WaveSlope(positionWS.xz + 3.7, t, flowDir * (ph1 * cycle * Flow.x));
        slope = lerp(s0, s1, abs(ph0 * 2.0 - 1.0));
        drift = flowDir * (t * Flow.x);
    }
    else
    {
        drift = float2(0.13, 0.07) * (t * Waves.y);
        slope = WaveSlope(positionWS.xz, t, drift);
    }
    slope *= 1.0 - far * 0.75;   // far water calms
    float3 normalWS = normalize(float3(-slope.x, 1.0, -slope.y));

    // the bed through the surface, bent by the waves (not where that lands on something in front)
    float2 bent = screenUV + slope * Waves.w / max(surfaceEye * 0.1, 1.0);
    float bedEye = SceneEye(bent);
    if (bedEye < surfaceEye) { bent = screenUV; bedEye = straightEye; }
    float3 ray = -viewDir;
    float3 bedWS = positionWS + ray * ((bedEye - surfaceEye) / surfaceEye) * viewDist;
    float thickness = max(bedEye - surfaceEye, 0.0) / surfaceEye * viewDist;   // the path through the water
    float depth = max(positionWS.y - bedWS.y, 0.0);                             // straight down
    float edgeDepth = max(straightEye - surfaceEye, 0.0) / surfaceEye * viewDist * saturate(viewDir.y + 0.05);
    float3 bed = SceneColor.SampleLevel(SceneColorSampler, bent, 0).rgb;
    float3 under = SceneColor.SampleLevel(SceneColorSampler, screenUV, 0).rgb;

    float3 sunDir = SunDirection.w > 0 ? normalize(SunDirection.xyz) : float3(0, 1, 0);
    float3 sunColor = SunDirection.w > 0 ? SunColor.rgb : float3(0, 0, 0);
    float shadow = SunDirection.w > 0 ? SunShadow(positionWS, float3(0, 1, 0), sunDir) : 1;
    float lit = shadow * saturate(sunDir.y * 4.0);

    // caustics: two drifting noise ridges crossing on the bed, brightest just under the surface
    float2 cp = bedWS.xz / max(Caustics.y, 0.1);
    float c1 = WaterNoise(cp + float2(t, -t * 0.7) * Caustics.z);
    float c2 = WaterNoise(cp * 1.37 + float2(-t * 0.8, t * 0.6) * Caustics.z + 5.3);
    float caustic = pow(saturate(1.0 - abs(c1 - c2) * 3.0), 4.0);
    caustic *= Caustics.x * saturate(1.0 - depth / max(Caustics.w, 0.01)) * saturate(depth * 4.0);
    bed *= 1.0 + caustic * lit * sunColor;

    // Beer–Lambert per channel along the path, the deep colour scattering in
    float3 absorb = -log(max(Shallow.rgb, 0.02)) / max(Shallow.w, 0.01);
    float3 transmit = exp(-absorb * thickness);
    float scatter = 1.0 - exp(-thickness * Deep.w);
    float3 litDeep = WaterShade(Deep.rgb, positionWS, i.position, 0.6, shadow);
    float3 glow = Shallow.rgb * sunColor * (Colour.x * lit) * (1.0 - scatter) * saturate(thickness * 2.0);
    float3 color = bed * transmit * (1.0 - scatter) + litDeep * scatter + glow;

    // the sky along the reflected ray (Schlick, water's 2 %)
    float3 r = reflect(-viewDir, normalWS);
    r.y = abs(r.y);
    float fresnel = 0.02 + 0.98 * pow(1.0 - saturate(dot(normalWS, viewDir)), 5.0);
    color = lerp(color, AtmosphereFogColor(normalize(r)) * (0.6 + 0.4 * shadow), fresnel * Edge.w);

    // metres out from the waterline: the depth over how fast it deepens here on screen. Kettle's depth is not
    // reversed, so far off it comes in steps (eye² × the smallest step ÷ near): a step between two pixels is not
    // the bed rising, so that much of the change is ignored (else every step would draw a line of shore foam)
    float2 dpx = ddx(positionWS.xz), dpy = ddy(positionWS.xz);
    // How steep the bed is, from the ground seen straight through this pixel and its neighbours (its rise over how far
    // apart they lie), as Bards' WorldPreview works it out from the heights. Not the change in depth per metre of
    // *surface*: seen low, neighbouring pixels land metres apart on the bed, so a gentle shelf read as a wall and drew
    // a jagged rim across open water where it dropped away.
    float3 bedStraight = positionWS + ray * ((straightEye - surfaceEye) / surfaceEye) * viewDist;
    float2 bx = float2(length(ddx(bedStraight.xz)), abs(ddx(bedStraight.y))), by = float2(length(ddy(bedStraight.xz)), abs(ddy(bedStraight.y)));
    float deepening = max(bx.y / max(bx.x, 1e-3), by.y / max(by.x, 1e-3));
    float shoreDist = max(positionWS.y - bedStraight.y, 0.0) / clamp(deepening, 0.04, 3.0);

    // foam: a broken band along every shore; rivers also stream it downstream
    float edge = 1.0 - saturate(shoreDist / max(Foam.x, 0.01));
    float2 fp = (positionWS.xz - drift) * Foam.y + t * Foam.z;
    float n = WaterNoise(fp) * 0.6 + WaterNoise(fp * 2.7 + 13.0) * 0.4;
    float foam = smoothstep(n - 0.05, n + 0.05, edge * 1.15 - 0.1 * sin(t * 1.3 + n * 6.0));
    // river streaks: ~0.6 m across, ~4 m along, in the frame turned with the flow (RiverFrame). Seen low, the edge
    // softens to a pixel's worth of the pattern and the streaks fade out where they'd be under about two pixels
    float spPixel = max(max(abs(dot(dpx, across)), abs(dot(dpy, across))) * 1.6, max(abs(dot(dpx, flowDir)), abs(dot(dpy, flowDir))) * 0.25);
    float4 cellW; float2 cellBase;
    RiverCells(positionWS.xz, cellBase, cellW);
    if (river)
    {
        float sum = 0.0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float2 corner = cellBase + float2(k & 1, k >> 1);
            float2 sp = RiverFrame(positionWS.xz, corner, flowDir, float2(1.6, 0.25)) + float2(0.0, -t * Flow.x * 0.25);
            sum += cellW[k] * (WaterNoise(sp) * 0.7 + WaterNoise(sp * 3.1 + 7.0) * 0.3 - 0.5);
        }
        float v = 0.5 + sum * rsqrt(max(dot(cellW, cellW), 1e-4));   // blended, the noise's contrast kept
        float soft = 0.03 + spPixel * 0.6;
        float streak = smoothstep(0.75 - soft, 0.75 + soft, v);
        streak *= 1.0 - smoothstep(0.2, 0.5, spPixel);
        foam = max(foam, streak * Foam.w);
    }
    // the pale rim right at the waterline, lapping in and out
    float lap = Rim.x * (1.0 + 0.6 * sin(t * Rim.z * 6.2831853 + dot(positionWS.xz, float2(0.7, 0.4)) / max(Rim.w, 0.05) + n * 3.0));
    float rim = (1.0 - smoothstep(lap * 0.6, lap, shoreDist)) * Rim.y;
    float3 foamLit = WaterShade(FoamColor.rgb, positionWS, i.position, 0.8, shadow);
    float3 rimLit = WaterShade(RimColor.rgb, positionWS, i.position, 0.8, shadow);
    color = lerp(color, foamLit, foam * (1.0 - far));
    color = lerp(color, rimLit, saturate(rim) * (1.0 - far));

    // the sun: a soft sheen; glints, tight close up and broadening with distance into a long broken path
    float3 h = normalize(sunDir + viewDir);
    float nh = saturate(dot(normalWS, h));
    float sharp = lerp(Glint.y, Glint.y * 0.06, saturate(viewDist / max(Edge.z, 1.0)));
    float shine = pow(nh, 60.0) * Glint.w;
    float breakup = WaterNoise(positionWS.xz * 0.35 - drift * 0.5);
    float glint = smoothstep(Glint.z, Glint.z + 0.05, pow(nh, sharp) * (0.6 + 0.8 * breakup)) * Glint.x;

    // sparkle flecks: a point per cell of a grid stretched along the flow, twinkling; most only in the sun's path
    float stretch = river ? max(Sparkle.w, 1.0) : 1.0;
    float flecks = 0.0;
    if (river)
        [unroll] for (int k = 0; k < 4; k++)
            flecks += cellW[k] * Fleck(RiverFrame(positionWS.xz - drift, cellBase + float2(k & 1, k >> 1), flowDir, float2(1.0, 1.0 / stretch) * Sparkle.y), t);
    else
        flecks = Fleck(float2(dot(positionWS.xz - drift, across), dot(positionWS.xz - drift, flowDir)) * Sparkle.y, t);
    float inPath = lerp(1.0, saturate(pow(nh, 30.0) * 4.0), SparkleMore.z);
    float sparkle = flecks * inPath * Sparkle.x * saturate(1.0 - viewDist / max(SparkleMore.w, 1.0));

    float3 sunLight = sunColor * lit * (1.0 - foam);
    color += sunLight * (shine + glint) + sunLight * sparkle;

    // the soft edge: right at the waterline the water thins to nothing over the ground
    color = lerp(under, color, saturate(edgeDepth / max(Edge.x, 0.001)));
    // a river ribbon's own edges (River's uv2; a mesh's 2-number UVs never carry its mark): fading into the shallows
    // over its fade (a cell of the ground), a smooth line along its curve rather than where the plane cuts the cells
    if (i.ribbon.z > 0.5 && i.ribbon.w > 0.5)
    {
        float fromEdge = min(i.ribbon.x, 1.0 - i.ribbon.x) * i.ribbon.y;   // metres in from the nearer edge
        color = lerp(under, color, smoothstep(0.0, i.ribbon.z, fromEdge));
    }
    if (hidden) discard;
    return float4(Fogged(color, positionWS, 0), 1);
}
