// Bards' foliage and flat look, the colour pass (see foliage.hlsli for where the vertices go). Leaves: the tree's colour × the dab
// atlas × the vertex colour, cut out by the atlas's alpha (Bards uses alpha to coverage under MSAA; Kettle has no
// MSAA, so it is an alpha test, its edges smoothed by TAA), lit through from behind when looking toward the sun, most
// at the crown's edge (vertex alpha). Bark: its colour mixed toward the mark colour by the marks texture's red, × the
// vertex colour. Both lit as Bards lights them: sky and ground ambient, the sun wrapped round the terminator with its
// shadows, point lights, fog, and faded into the fog toward the draw distance.
// SDL3 GPU bindings as lit.hlsl's (it shares lit.hlsli), plus the instances and extras (foliage.hlsli) and the
// foliage's pixel values at b1 space3 (in place of the lit material).
#define GRASS   // lit.hlsli without its own surface: the frame, the textures, the lights and the shadows
#include "lit.hlsli"
#include "foliage.hlsli"

cbuffer FoliagePixel : register(b1, space3)
{
    float4 Bark;        // linear rgb: the bark colour (flat: the colour × brightness)
    float4 Mark;        // linear rgb: the bark-mark colour, w how much the marks show (flat: the emission, w faceted)
    float4 Look;        // x alpha cutoff, y translucency (flat: 1 vertex shades), z light wrap, w 1 leaves / 0 bark / 2 flat
    float4 DrawFade;    // fog to full from x to y metres (0, 0: none)
    float4 ShadowTint;  // flat: the sunless side's tint (Bards' _BardsShadowTint), a its strength
    // flat masonry (Bards' _Masonry): blocks laid out in uv0 read as metres
    float4 Block;       // x, y the block's size (along, course), z the joint's width, w the tone variation
    float4 MortarColor; // linear rgb, w 1 masonry on
    float4 BlockTint;   // linear rgb: what some blocks lean toward, w how far
    float4 BlockShape;  // x bevel, y depth (proud or back), z the joint's depth, w tilt
    float4 BlockFace;   // x chip, y grain, z normal strength, w parallax
    float4 BlockShade;  // x the joints' sun shadow, y the edges' shade
};

// Bards' masonry (Assets/Resources/BardsFlatLit.shader), reimplemented: stone courses in an irregular bond, each block
// its own tone, depth, tilt, rolled edges and hewn face, in recessed joints the sun's shadow falls into, with two steps
// of parallax; all of it fades to the flat average where a block is only a few pixels.
#define PARALLAX_PIXELS 14.0

float StoneHash(float a, float b) { return frac(sin(a * 127.1 + b * 311.7) * 43758.5453); }

struct Stone
{
    float row, col, px, py, hash, height, joint, roll;
    float2 slope;
};

Stone StoneAt(float2 uv, float aa)
{
    Stone o;
    float bw = max(Block.x, 0.01), bh = max(Block.y, 0.01);
    o.row = floor(uv.y / bh);
    float u = uv.x + StoneHash(o.row, 7.31) * bw;
    o.col = floor(u / bw);
    o.px = u - o.col * bw - bw * 0.5;
    o.py = uv.y - o.row * bh - bh * 0.5;
    float h1 = StoneHash(o.col, o.row);
    o.hash = h1;
    float hd = frac(h1 * 13.71 + 0.31), hc = frac(h1 * 91.13 + 0.57);
    float2 hxy = float2(frac(h1 * 31.17 + 0.73), frac(h1 * 57.31 + 0.11)) - 0.5;

    // a rounded box (its corners chipped block by block) inside its joint
    float2 halfSize = max(float2(bw, bh) * 0.5 - Block.z * 0.5, 1e-4);
    float r = min(BlockShape.x + BlockFace.x * hc, min(halfSize.x, halfSize.y));
    float2 p = float2(o.px, o.py);
    float2 q = abs(p) - (halfSize - r);
    float2 qo = max(q, 0.0);
    float ol = length(qo);
    float inside = r - ol - min(max(q.x, q.y), 0.0);
    float2 s = float2(p.x < 0.0 ? -1.0 : 1.0, p.y < 0.0 ? -1.0 : 1.0);
    float2 outward = ol > 1e-6 ? qo / ol * s : (q.x > q.y ? float2(s.x, 0.0) : float2(0.0, s.y));

    o.joint = 1.0 - smoothstep(-aa, aa, inside);
    float e = max(BlockShape.x * (0.6 + 0.8 * frac(h1 * 23.71 + 0.91)), 1e-4);   // worn or crisp, block by block
    float t = saturate(inside / e);
    o.roll = t;
    float2 faceSlope = hxy * 2.0 * BlockShape.w;
    float face = (hd - 0.5) * 2.0 * BlockShape.y + dot(faceSlope, p);
    float stoneH = face - BlockShape.z * (1.0 - t) * (1.0 - t);
    float2 stoneSlope = faceSlope - outward * (2.0 * BlockShape.z * (1.0 - t) / e);
    o.height = lerp(stoneH, -BlockShape.z, o.joint);
    o.slope = stoneSlope * (1.0 - o.joint);
    return o;
}

// viewTS, lightTS: toward the eye and the sun in the uv's tangent space. Returns the albedo, with the relief's
// tangent-space normal and how much sun reaches the pixel.
float3 Masonry(float3 albedo, float2 uv, float3 viewTS, float3 lightTS, out float3 normalTS, out float sun)
{
    float bw = max(Block.x, 0.01), bh = max(Block.y, 0.01);
    float mpp = max(length(fwidth(uv)), 1e-6);
    float aa = max(mpp, 0.004);
    float pixels = min(bw, bh) / mpp;
    float detail = saturate((pixels - 2.5) / 5.0);
    float nearAmount = saturate((pixels - PARALLAX_PIXELS) / PARALLAX_PIXELS);

    [branch] if (nearAmount > 0.0 && BlockFace.w > 0.0)
    {
        float2 off = viewTS.xy * (BlockFace.w * nearAmount / max(viewTS.z, 0.35));
        float2 uv1 = uv + off * StoneAt(uv, aa).height;
        uv = uv + off * StoneAt(uv1, aa).height;
    }
    Stone c = StoneAt(uv, aa);

    float sunHere = 1.0;
    float lxy = length(lightTS.xy);
    [branch] if (nearAmount > 0.0 && BlockShade.x > 0.0 && lightTS.z > 0.05 && lxy > 1e-4 && BlockShape.z > 0.0)
    {
        float run = min(BlockShape.z * lxy / lightTS.z, max(BlockShape.x, Block.z) * 2.0);
        float2 towardSun = uv + lightTS.xy * (run / lxy);
        float ray = c.height + run * lightTS.z / lxy;
        float above = StoneAt(towardSun, aa).height - ray;
        sunHere = 1.0 - BlockShade.x * nearAmount * saturate(above / (BlockShape.z * 0.5));
    }

    float h2 = StoneHash(c.col + 17.3, c.row - 4.1);
    float tone = 1.0 + (c.hash - 0.5) * 2.0 * Block.w;
    float3 lean = lerp(float3(1, 1, 1), BlockTint.rgb, h2 * BlockTint.w);
    float occlusion = 1.0 - BlockShade.y * (1.0 - c.roll);
    float3 stone = albedo * tone * lean * occlusion;
    float3 nearColour = lerp(stone, MortarColor.rgb, c.joint);
    float3 farColour = lerp(albedo, MortarColor.rgb, saturate(Block.z / bh * 1.6));

    // the hewn face: a swell or two across the block (its own frequencies and phase), slope only
    float2 g = float2((1.2 + c.hash * 1.6) * PI / bw, (1.4 + frac(c.hash * 7.13) * 1.6) * PI / bh);
    float2 a = float2(c.px * g.x + c.hash * 6.2831, c.py * g.y + c.hash * 3.71);
    float2 sa = sin(a), ca = cos(a);
    float grain = BlockFace.y * (1.0 - c.joint);
    float2 slope = c.slope + grain * g * float2(ca.x * sa.y, sa.x * ca.y);
    float strength = BlockFace.z * detail;
    normalTS = normalize(float3(-slope * strength, 1.0));
    sun = lerp(1.0, sunHere, detail);
    return lerp(farColour, nearColour, detail);
}

struct FoliageOut
{
    float4 position : SV_Position;
    float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float2 uv : TEXCOORD2;
    float4 color : TEXCOORD3;
    nointerpolation float3 tree : TEXCOORD4;
};

FoliageOut VSMain(VSIn i, uint vertex : SV_VertexID, uint instance : SV_InstanceID)
{
    Instance at = Instances[InstanceParams.x + instance];
    VertexExtra e = ExtraAt(vertex);
    FoliageOut o;
    o.world = FoliageWorld(at, i.position, e);
    o.position = mul(float4(o.world, 1), ViewProjection);
    o.normal = InstanceNormal(at, i.normal);
    o.uv = i.uv;
    o.color = e.color;
    o.tree = TreeColour(at);
    return o;
}

float4 PSMain(FoliageOut i) : SV_Target0
{
    // Unity's UVs: v up from the bottom; Kettle's textures are stored top row first
    float4 tex = BaseColorMap.Sample(BaseColorSampler, float2(i.uv.x, 1 - i.uv.y));
    bool flat = Look.w > 1.5;
    bool leaves = !flat && Look.w > 0.5;
    float3 albedo;
    if (flat) albedo = tex.rgb * Bark.rgb;
    else if (leaves)
    {
        clip(tex.a - Look.x);
        albedo = i.tree * tex.rgb * i.color.rgb;
    }
    else albedo = lerp(Bark.rgb, Mark.rgb, tex.r * Mark.w) * i.color.rgb;

    float3 v = normalize(CameraPosition.xyz - i.world);
    float3 n = dot(i.normal, i.normal) > 1e-8 ? normalize(i.normal) : (flat ? v : float3(0, 1, 0));
    if (flat && Mark.w > 0.5)
    {
        // faceted: the true face under the pixel, from the position's screen derivatives, turned to the viewer
        float3 f = cross(ddx(i.world), ddy(i.world));
        float len = length(f);
        f = len > 1e-12 ? f / len : v;
        n = dot(f, v) < 0 ? -f : f;
    }
    float sun = 1;
    // derivatives taken outside the branch (they need every pixel of the quad)
    float3 dp1 = ddx(i.world), dp2 = ddy(i.world);
    float2 duv1 = ddx(i.uv), duv2 = ddy(i.uv);
    if (flat)
    {
        [branch] if (MortarColor.w > 0.5)
        {
            // the relief in the uv's own frame, from the derivatives (no mesh tangents)
            float3 dp2perp = cross(dp2, n), dp1perp = cross(n, dp1);
            float3 t = dp2perp * duv1.x + dp1perp * duv2.x, b = dp2perp * duv1.y + dp1perp * duv2.y;
            t = dot(t, t) > 1e-20 ? normalize(t) : 0;
            b = dot(b, b) > 1e-20 ? normalize(b) : 0;
            float3 l = SunDirection.w > 0 ? normalize(SunDirection.xyz) : float3(0, 1, 0);
            float3 normalTS;
            albedo = Masonry(albedo, i.uv, float3(dot(v, t), dot(v, b), dot(v, n)), float3(dot(l, t), dot(l, b), dot(l, n)), normalTS, sun);
            n = normalize(t * normalTS.x + b * normalTS.y + n * normalTS.z);
        }
        if (Look.y > 0.5) albedo *= i.color.rgb;
    }
    float3 ambient = lerp(Ground.rgb, Sky.rgb, n.y * 0.5 + 0.5);
    if (flat) ambient *= lerp(1, ShadowTint.rgb, saturate(ShadowTint.a));
    float3 color = albedo * ambient;
    if (SunDirection.w > 0)
    {
        float3 l = normalize(SunDirection.xyz);
        float shadow = SunShadow(i.world, n, l);
        float diffuse = saturate((dot(n, l) + Look.z) / (1 + Look.z));
        color += albedo * SunColor.rgb * diffuse * shadow * sun;
        if (leaves)
        {
            // the sun through the leaves, looking toward it; most at the crown's edge, dimmer in shadow
            float through = pow(saturate(dot(-v, l)), 4.0);
            float edge = lerp(0.35, 1.0, i.color.a);
            color += albedo * SunColor.rgb * (through * Look.y * edge * lerp(0.3, 1.0, shadow));
        }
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
    if (flat) color += Mark.rgb;
    return float4(Fogged(color, i.world, DrawFade.xy), 1);
}
