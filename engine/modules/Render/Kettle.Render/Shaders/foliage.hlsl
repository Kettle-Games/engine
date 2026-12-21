// Bards' foliage and flat look, the colour pass (see foliage.hlsli for where the vertices go). Leaves: the tree's colour × the dab
// atlas × the vertex colour, cut out by the atlas's alpha (Bards uses alpha to coverage under MSAA; Kettle has no
// MSAA, so it is an alpha test, its edges smoothed by TAA), lit through from behind when looking toward the sun, most
// at the crown's edge (vertex alpha). Bark: its colour mixed toward the mark colour by the marks texture's red, × the
// vertex colour. Both lit as Bards lights them: sky and ground ambient, the sun wrapped round the terminator with its
// shadows, point lights, fog, and faded into the fog toward the draw distance.
// SDL3 GPU bindings as lit.hlsl's (it shares lit.hlsli), plus the instances and extras (foliage.hlsli) and the
// foliage's pixel values at b1 space3 (in place of the lit material). Flat Lit takes a game's surface detail
// (surface.hlsli): its values at b2 space3.
#define GRASS   // lit.hlsli without its own surface: the frame, the textures, the lights and the shadows
#include "lit.hlsli"
#include "foliage.hlsli"
#include "surface.hlsli"

cbuffer FoliagePixel : register(b1, space3)
{
    float4 Bark;        // linear rgb: the bark colour (flat: the colour × brightness)
    float4 Mark;        // linear rgb: the bark-mark colour, w how much the marks show (flat: the emission, w faceted)
    float4 Look;        // x alpha cutoff, y translucency (flat: 1 vertex shades), z light wrap, w 1 leaves / 0 bark / 2 flat
    float4 DrawFade;    // fog to full from x to y metres (0, 0: none)
    float4 ShadowTint;  // flat: the sunless side's tint (Bards' _ShadowTint), a its strength
};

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
#ifdef KETTLE_DETAIL
    float3 detailT, detailB;
    DetailFrame(i.world, i.uv, n, detailT, detailB);   // derivatives outside the branch (they need every pixel of the quad)
#endif
    if (flat)
    {
#ifdef KETTLE_DETAIL
        // a game's surface detail (surface.hlsli)
        DetailSurface s;
        s.albedo = albedo; s.normal = n; s.sun = 1;
        s.position = i.world; s.view = v;
        s.light = SunDirection.w > 0 ? normalize(SunDirection.xyz) : float3(0, 1, 0);
        s.tangent = detailT; s.bitangent = detailB;
        s.uv = i.uv; s.splatUV = i.uv; s.splatScale = 1;
        SurfaceDetail(s);
        albedo = s.albedo; n = s.normal; sun = s.sun;
#endif
        if (Look.y > 0.5) albedo *= i.color.rgb;
    }
    float3 ambient = AmbientAt(n);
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
