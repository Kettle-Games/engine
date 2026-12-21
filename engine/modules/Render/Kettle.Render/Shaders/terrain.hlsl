// Bards' terrain with its ground detail ("Kettle/Flat Terrain" while Bards' GroundDetail is on): the layer's colour
// map in Bards' flat lighting (lit.hlsli's flat mode), with the roads painted near the camera from the road mask's
// distance field: dirt with a wandering edge, ruts and a crown; flagstones and cobbles (a jittered cell pattern) with
// joints, wear, gaps the verge takes back and moss; then tone patches and specks everywhere. Ported from Bards'
// BardsGroundDetail.hlsl; the vertex stage is lit's.
#define LIT_NO_PS
#include "lit.hlsli"

#define RoadMask NormalMap
#define RoadMaskSampler NormalSampler

cbuffer GroundDetail : register(b2, space3)
{
    float4 RoadMaskInfo;   // x texels a side, y metres inside the edge at R = 0, z metres R spans, w metres a texel
    float4 TerrainRect;    // xy the terrain's origin (world xz), zw 1 / its size
    float4 Detail;         // x on, y full detail inside (m), z none past (m), w fine specks gone by (m)
    float4 Tone;           // x 1 / patch size, y amount, z 1 / mottle size, w amount
    float4 Speck;          // x 1 / speck cell, y density on bare earth, z amount, w share on grass
    float4 RoadEdge;       // x edge wander (m), y 1 / its scale, z softness (m), w the paint's blend width (m)
    float4 RoadRuts;       // x inset from the edge (m), y width (m), z shade, w crown shade
    float4 Stone0;         // x flagstone size, y cobble size (m), z joint width (share of size), w irregularity
    float4 Stone1;         // x tone, y tint amount, z bevel, w bevel width (share of size)
    float4 StoneWear;      // x loss from (m inside the edge), y none past (m outside), z breakup, w 1 / breakup scale
    float4 Moss;           // x amount, y 1 / patch scale, z in joints, w creeping in from the edge (m)
    float4 DirtColor;      // rgb (linear), a extra pebbles on dirt roads
    float4 StoneColor;     // rgb, a how far the verge reaches in where stones are gone (m)
    float4 MossColor;      // rgb, a moss patch softness
    float4 StoneTint;      // rgb, a dome
    float4 JointColor;     // rgb, a gap shade
    float4 StoneGap;       // x the gap's lean toward the verge, y joint softness, z corner rounding, w joint contrast
};

float GDHash(float2 p)
{
    float3 p3 = frac(p.xyx * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

float2 GDHash2(float2 p)
{
    float3 p3 = frac(p.xyx * float3(0.1031, 0.1030, 0.0973));
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.xx + p3.yz) * p3.zy);
}

float GDNoise(float2 p)
{
    float2 i = floor(p), f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float a = GDHash(i), b = GDHash(i + float2(1, 0));
    float c = GDHash(i + float2(0, 1)), d = GDHash(i + float2(1, 1));
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// the mask's texel k sits at k / (res - 1) across the terrain (rows as Unity's: v = 0 to the south)
float2 RoadMaskUV(float2 xz)
{
    float2 t = (xz - TerrainRect.xy) * TerrainRect.zw;
    return (t * (RoadMaskInfo.x - 1.0) + 0.5) / RoadMaskInfo.x;
}

float3 RoadMaskAt(float2 uv)
{
    float3 m = RoadMask.SampleLevel(RoadMaskSampler, uv, 0).rgb;
    m.r = m.r * RoadMaskInfo.z - RoadMaskInfo.y;   // metres to the edge, negative on the road
    return m;
}

void GroundDetail(inout float3 albedoInOut, inout float3 normalWS, float3 positionWS, float2 splatUV, float splatScale)
{
    // derivatives first, in uniform control flow
    float2 splatDx = ddx(splatUV), splatDy = ddy(splatUV);
    float footprint = max(length(fwidth(positionWS.xz)) * 0.5, 1e-4);

    if (Detail.x <= 0.0) return;
    float dist = distance(positionWS, CameraPosition.xyz);
    float fade = 1.0 - smoothstep(Detail.y, Detail.z, dist);
    if (fade <= 0.0) return;
    float fine = 1.0 - smoothstep(Detail.w * 0.5, Detail.w, dist);

    float2 xz = positionWS.xz;
    float3 baked = albedoInOut;
    float3 col = baked;
    float2 tilt = 0;
    float bare = 0;

    float2 uv = RoadMaskUV(xz);
    float3 m = RoadMaskAt(uv);
    float d = m.r, stone = m.g, cobble = m.b;
    float blend = RoadEdge.w;
    float reach = blend + RoadEdge.x + StoneWear.y + 0.5;

    [branch] if (d < reach)
    {
        // the verge: the colour map just outside the painted road's blend, along the distance field's gradient
        float texel = 1.0 / RoadMaskInfo.x;
        float2 g = float2(RoadMaskAt(uv + float2(texel, 0)).r - d, RoadMaskAt(uv + float2(0, texel)).r - d);
        float gl = length(g);
        float2 dir = gl > 1e-5 ? g / gl : float2(0, 0);
        float2 offset = dir * max(0.0, blend + 0.3 - d);
        // the mesh's v runs north to south (v down), Unity's south to north: the offset's z turns over
        float2 splatOffset = float2(offset.x, -offset.y) * TerrainRect.zw * splatScale;
        float3 verge = BaseColorMap.SampleGrad(BaseColorSampler, splatUV + splatOffset, splatDx, splatDy).rgb * BaseColor.rgb;

        float wander = (GDNoise(xz * RoadEdge.y) * 0.7 + GDNoise(xz * RoadEdge.y * 3.1 + 7.3) * 0.3 - 0.5) * 2.0 * RoadEdge.x;
        float soft = max(RoadEdge.z, footprint);
        float onRoad = 1.0 - smoothstep(-soft, soft, d + wander + StoneColor.a * stone);
        float rutD = abs(d + RoadRuts.x + wander * 0.3);
        float rut = (1.0 - smoothstep(RoadRuts.y * 0.5, RoadRuts.y, rutD)) * (1.0 - stone);
        float crown = smoothstep(-RoadRuts.x, -RoadRuts.x - RoadRuts.y * 2.0, d) * (1.0 - stone);
        float3 dirt = DirtColor.rgb * lerp(1.0, RoadRuts.z, rut) * lerp(1.0, RoadRuts.w, crown);
        dirt = lerp(dirt, lerp(dirt * JointColor.a, verge, StoneGap.x), stone);
        col = lerp(verge, dirt, onRoad);
        bare = onRoad * DirtColor.a;

        [branch] if (stone > 0.002)
        {
            float size = cobble > 0.5 ? Stone0.y : Stone0.x;
            float2 p = xz / size;
            float2 ip = floor(p), fp = frac(p);
            float d1 = 8.0, d2 = 8.0;
            float2 r1 = 0, r2 = 0, c1 = 0;
            [unroll] for (int y = -1; y <= 1; y++)
            [unroll] for (int x = -1; x <= 1; x++)
            {
                float2 cell = ip + float2(x, y);
                float2 rr = float2(x, y) + 0.5 + (GDHash2(cell) - 0.5) * Stone0.w - fp;
                float dd = dot(rr, rr);
                if (dd < d1) { d2 = d1; r2 = r1; d1 = dd; r1 = rr; c1 = cell; }
                else if (dd < d2) { d2 = dd; r2 = rr; }
            }
            float2 across = normalize(r2 - r1 + 1e-6);
            float edge = dot(0.5 * (r1 + r2), across) * size;
            float kRound = StoneGap.z * size;
            [branch] if (kRound > 0.0)
            {
                float rounded = 8.0;
                [unroll] for (int yy = -1; yy <= 1; yy++)
                [unroll] for (int xx = -1; xx <= 1; xx++)
                {
                    float2 cell = ip + float2(xx, yy);
                    float2 rr = float2(xx, yy) + 0.5 + (GDHash2(cell) - 0.5) * Stone0.w - fp;
                    float2 dv = rr - r1;
                    float dl = dot(dv, dv);
                    if (dl < 1e-6) continue;
                    float dj = dot(0.5 * (r1 + rr), dv * rsqrt(dl)) * size;
                    float hm = max(kRound - abs(rounded - dj), 0.0) / kRound;
                    rounded = min(rounded, dj) - hm * hm * kRound * 0.25;
                }
                edge = rounded;
            }
            float2 centre = (p + r1) * size;

            float3 mc = RoadMaskAt(RoadMaskUV(centre));
            float keep = mc.g * smoothstep(StoneWear.y, -StoneWear.x, mc.r);
            keep *= 1.0 - StoneWear.z * smoothstep(0.5, 0.75, GDNoise(centre * StoneWear.w));
            float present = step(GDHash(c1 + 19.19), keep);
            float jw = Stone0.z * size * lerp(1.8, 1.0, saturate(keep * 2.0));
            float js = max(footprint, StoneGap.y * size);
            float inStone = smoothstep(max(0.0, jw - js), jw + js, edge) * present;

            float h2 = GDHash(c1 + 41.7), h3 = GDHash(c1 + 73.1);
            float3 face = StoneColor.rgb * (1.0 + (h2 - 0.5) * 2.0 * Stone1.x);
            face = lerp(face, StoneTint.rgb, h3 * Stone1.y);

            float mn = GDNoise(xz * Moss.y) * 0.65 + GDNoise(xz * Moss.y * 3.7 + 11.3) * 0.35;
            float edgeMoss = Moss.w > 0.0 ? saturate(1.0 + d / Moss.w) : 0.0;
            float rim = 1.0 - smoothstep(jw, jw + size * Stone1.w, edge);
            float mossT = mn + edgeMoss * 0.45 + rim * 0.25 * Moss.z;
            float ms = MossColor.a;
            float moss = smoothstep(1.0 - Moss.x - ms, 1.0 - Moss.x + ms, mossT);
            float3 mossCol = MossColor.rgb * (0.8 + 0.4 * GDNoise(xz * Moss.y * 8.0 + 2.1));
            face = lerp(face, mossCol, moss);
            float3 joint = lerp(JointColor.rgb, mossCol, Moss.z * smoothstep(0.3, 0.7, mn + edgeMoss * 0.3));
            joint = lerp(face, joint, StoneGap.w);

            col = lerp(col, joint, present * (1.0 - inStone));
            col = lerp(col, face, inStone);
            tilt += inStone * (across * rim * Stone1.z - r1 * StoneTint.a);
        }
    }

    float tone = (GDNoise(xz * Tone.x) - 0.5) * 2.0 * Tone.y + (GDNoise(xz * Tone.z + 3.1) - 0.5) * 2.0 * Tone.w;
    col *= 1.0 + tone;

    float earth = saturate((col.r - col.g) / max(col.r, 1e-3) * 3.0);
    float2 sp = xz * Speck.x;
    float2 sc = floor(sp);
    float2 sh = GDHash2(sc + 5.3);
    float density = Speck.y * lerp(Speck.w, 1.0, earth) * (1.0 + bare);
    float radius = 0.16 + 0.14 * sh.x;
    float sAA = footprint * Speck.x;
    float speck = step(GDHash(sc + 9.1), density) * (1.0 - smoothstep(radius - sAA, radius + sAA, length(frac(sp) - (0.3 + 0.4 * sh))));
    speck *= fine * saturate(1.0 - sAA * 2.0);
    col *= 1.0 + speck * (sh.y > 0.45 ? 1.0 : -0.7) * Speck.z;

    albedoInOut = lerp(baked, col, fade);
    normalWS = normalize(normalWS + float3(tilt.x, 0, tilt.y) * fade);
}

float4 PSMain(VSOut i) : SV_Target0
{
    float scale = max(Params.w, 1e-3);
    float2 splatUV = i.uv * scale;
    float3 albedo = BaseColor.rgb * BaseColorMap.Sample(BaseColorSampler, splatUV).rgb;
    float3 v = normalize(CameraPosition.xyz - i.world);
    float3 n = normalize(i.normal);
    if (Params2.z > 1.5)
    {
        float3 f = cross(ddx(i.world), ddy(i.world));
        float len = length(f);
        f = len > 1e-12 ? f / len : v;
        n = dot(f, v) < 0 ? -f : f;
    }
    GroundDetail(albedo, n, i.world, splatUV, scale);
    return float4(Fogged(FlatShade(albedo, n, i.world, v, i.position), i.world, 0), 1);
}
