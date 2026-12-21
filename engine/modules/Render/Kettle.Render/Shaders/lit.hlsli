// The lit surface: glTF's PBR metallic-roughness (GGX, Smith, Schlick) with a sun, point lights from a storage
// buffer, a sky/ground ambient and cascaded sun shadows. Writes linear HDR (fogged); post.hlsl turns it into the picture.
// SDL3 GPU bindings: vertex uniforms at space1; fragment textures then storage at space2, uniforms at space3.
// lit.hlsl draws rigid meshes; lit-skinned.hlsl defines SKINNED first and bends each vertex by its bones (skin.hlsli).

struct VSIn
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
    [[vk::location(2)]] float2 uv : TEXCOORD2;
    [[vk::location(3)]] float4 tangent : TEXCOORD3;
};

struct VSOut
{
    float4 position : SV_Position;
    float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
    float2 uv : TEXCOORD2;
    float4 tangent : TEXCOORD3;
#ifdef INSTANCED
    float4 tint : TEXCOORD4;
#endif
};

cbuffer Object : register(b0, space1)
{
    row_major float4x4 Model;
    row_major float4x4 ViewProjection;
    row_major float4x4 NormalMatrix;
};

#ifndef GRASS   // grass.hlsl has its own vertex and pixel shaders and material, and shares the rest
#ifdef SKINNED
#include "skin.hlsli"
VSOut VSMain(VSIn i, uint vertex : SV_VertexID)
#elif defined(INSTANCED)
#include "instance.hlsli"
VSOut VSMain(VSIn i, uint instance : SV_InstanceID)
#else
VSOut VSMain(VSIn i)
#endif
{
    VSOut o;
    float3 position = i.position, normal = i.normal, tangent = i.tangent.xyz;
#ifdef INSTANCED
    // each copy carries its own transform (its normals by the cofactors, which keep them right under any scale)
    Instance at = Instances[InstanceParams.x + instance];
    float3 world3 = InstancePoint(at, position);
    o.world = world3;
    o.position = mul(float4(world3, 1), ViewProjection);
    o.normal = InstanceNormal(at, normal);
    o.uv = i.uv;
    o.tangent = float4(InstanceVector(at, tangent), i.tangent.w);
    o.tint = at.tint;
#else
#ifdef SKINNED
    // into the model's space as the bones have it now (the bones' matrices carry no shear, so normals bend the same way)
    float4x4 skin = SkinMatrix(vertex);
    position = mul(float4(position, 1), skin).xyz;
    normal = mul(float4(normal, 0), skin).xyz;
    tangent = mul(float4(tangent, 0), skin).xyz;
#endif
    float4 world = mul(float4(position, 1), Model);
    o.world = world.xyz;
    o.position = mul(world, ViewProjection);
    o.normal = mul(float4(normal, 0), NormalMatrix).xyz;
    o.uv = i.uv;
    o.tangent = float4(mul(float4(tangent, 0), Model).xyz, i.tangent.w);
#endif
    return o;
}
#endif

struct PointLight
{
    float4 positionRange;   // xyz, range
    float4 color;           // rgb × intensity, w cone offset (1 for point lights)
    float4 spot;            // xyz the direction it points, w cone scale (0 for point lights)
};

// SDL's Vulkan back end binds each texture with its sampler (a combined image sampler at one binding)
#ifdef __spirv__
#define SDL_COMBINED [[vk::combinedImageSampler]]
#else
#define SDL_COMBINED
#endif

SDL_COMBINED Texture2D<float> ShadowMap : register(t0, space2);          // the cascades' tiles, 2×2 when there are several
SDL_COMBINED SamplerComparisonState ShadowSampler : register(s0, space2);
// the material's textures (white, or a flat normal, when it has none)
SDL_COMBINED Texture2D BaseColorMap : register(t1, space2);
SDL_COMBINED SamplerState BaseColorSampler : register(s1, space2);
SDL_COMBINED Texture2D NormalMap : register(t2, space2);
SDL_COMBINED SamplerState NormalSampler : register(s2, space2);
SDL_COMBINED Texture2D MetalRoughMap : register(t3, space2);       // G roughness, B metallic (glTF)
SDL_COMBINED SamplerState MetalRoughSampler : register(s3, space2);
SDL_COMBINED Texture2D OcclusionMap : register(t4, space2);        // R
SDL_COMBINED SamplerState OcclusionSampler : register(s4, space2);
SDL_COMBINED Texture2D EmissiveMap : register(t5, space2);
SDL_COMBINED SamplerState EmissiveSampler : register(s5, space2);
StructuredBuffer<PointLight> Lights : register(t6, space2);
StructuredBuffer<uint2> Clusters : register(t7, space2);    // per cluster: first entry, count
StructuredBuffer<uint> ClusterLights : register(t8, space2); // light indices, cluster after cluster

cbuffer Frame : register(b0, space3)
{
    float4 CameraPosition;
    float4 SunDirection;    // towards the sun; w = 1 when there is one
    float4 SunColor;        // rgb × intensity
    float4 Sky;             // ambient from above
    float4 Ground;          // ambient from below
    uint4 Counts;           // x point lights, y 1: shade every light (no clusters)
    row_major float4x4 ShadowMatrix[4];   // world → (atlas u, v, depth) for each cascade
    float4 CascadeEnds;     // view distance where each cascade ends
    float4 CascadeTexel;    // world size of a shadow texel in each cascade (for the normal offset)
    float4 ShadowParams;    // x cascades (0: no shadows), y atlas texel size, z filter radius in texels, w strength
    float4 CameraForward;
    float4 ClusterGrid;     // tiles across, tiles down, depth slices
    float4 ClusterDepth;    // near, slices per log-depth, far
    float4 Screen;          // width, height, 1/width, 1/height
    float4 FogColor;        // linear rgb, w how much (0: no fog)
    float4 FogParams;       // x mode (1 linear, 2 exp, 3 exp²), y start, z end, w density
    // Bards' fog (atmosphere.hlsli), zero without its Atmosphere
    float4 AtmosphereSun, AtmosphereSunColor, AtmosphereHalo, HeightFog, AtmosphereSky, AtmosphereZenith, FogLimit;
    float4 Equator;         // Unity's Trilight ambient from the sides; w = 1 when set (else sky to ground)
};

// The ambient light from around a normal: Trilight's sky above, equator at the sides and ground below; else (no
// equator) the sky blended to the ground
float3 AmbientAt(float3 n)
{
    if (Equator.w <= 0) return lerp(Ground.rgb, Sky.rgb, n.y * 0.5 + 0.5);
    float up = saturate(n.y), down = saturate(-n.y);
    return Sky.rgb * up + Ground.rgb * down + Equator.rgb * (1 - up - down);
}

#include "atmosphere.hlsli"

// The fog over a lit surface at world: the scene's distance fog (capped as Bards caps it), faded to full toward a
// draw distance (drawFade x to y metres; 0, 0 none), then Bards' height fog, both in the colour of the sky behind.
float3 Fogged(float3 color, float3 world, float2 drawFade)
{
    if (FogColor.w <= 0) return color;
    float3 ray = world - CameraPosition.xyz;
    float dist = length(ray);
    float3 d = ray / max(dist, 1e-4);
    float f = FogParams.x < 1.5 ? saturate((dist - FogParams.y) / max(FogParams.z - FogParams.y, 1e-3))
            : FogParams.x < 2.5 ? 1 - exp(-FogParams.w * dist)
            : 1 - exp(-(FogParams.w * dist) * (FogParams.w * dist));
    f = FogCap(f * FogColor.w);
    if (drawFade.y > drawFade.x) f = max(f, smoothstep(drawFade.x, drawFade.y, dist));
    float3 fogColor = AtmosphereFogColor(d);
    color = lerp(color, fogColor, f);
    return lerp(color, fogColor, HeightFogAmount(d, dist));
}

#ifndef GRASS
cbuffer Material : register(b1, space3)
{
    float4 BaseColor;       // linear, a alpha
    float4 Emissive;        // linear
    float4 Params;          // x metallic, y roughness, z alpha cutoff (0: none), w normal scale
    float4 Params2;         // x occlusion strength, y LOD cross-fade (0 none), z Bards' flat look (1 smooth, 2 faceted), w its wrap
    // flat look: Params.xy and Emissive.w hold the sunless side's ambient tint (rgb); no metal, no specular
};
#endif

static const float PI = 3.14159265;

float3 Brdf(float3 n, float3 v, float3 l, float3 albedo, float metallic, float roughness)
{
    float3 h = normalize(v + l);
    float nl = saturate(dot(n, l));
    float nv = max(dot(n, v), 1e-4);
    float nh = saturate(dot(n, h));
    float vh = saturate(dot(v, h));
    float a = roughness * roughness;
    float a2 = a * a;
    float d = a2 / (PI * pow(nh * nh * (a2 - 1) + 1, 2));
    float k = (roughness + 1) * (roughness + 1) / 8;
    float g = (nv / (nv * (1 - k) + k)) * (nl / (nl * (1 - k) + k));
    float3 f0 = lerp(float3(0.04, 0.04, 0.04), albedo, metallic);
    float3 f = f0 + (1 - f0) * pow(1 - vh, 5);
    float3 specular = d * g * f / max(4 * nv * nl, 1e-4);
    float3 diffuse = (1 - f) * (1 - metallic) * albedo / PI;
    return (diffuse + specular) * nl;
}

// 1 lit, 0 in shadow. The cascade is picked by view distance; the last one fades out towards its end.
// r: the filter's radius in texels (0: one tap, for many samples along a ray)
float SunShadowFiltered(float3 world, float3 n, float3 l, int r)
{
    uint count = (uint)ShadowParams.x;
    if (count == 0) return 1;
    float depth = dot(world - CameraPosition.xyz, CameraForward.xyz);
    uint c = 0;
    [unroll] for (uint k = 0; k < 3; k++) if (k + 1 < count && depth > CascadeEnds[k]) c = k + 1;
    float end = CascadeEnds[count - 1];
    if (depth > end) return 1;
    // push the point off the surface along its normal, more where the light grazes it
    float nl = saturate(dot(n, l));
    float3 p = world + n * CascadeTexel[c] * (1.5 + 2 * (1 - nl));
    float3 s = mul(float4(p, 1), ShadowMatrix[c]).xyz;
    // this cascade's tile of the atlas
    float tile = count > 1 ? 0.5 : 1;
    float2 lo = float2(c % 2, c / 2) * tile;
    float texel = ShadowParams.y;
    // past the cascade's tile (or its depth range) nothing was drawn: count it as lit, and fade
    // in over a few texels at the edge so the filter never reads the neighbouring tile
    float2 local = (s.xy - lo) / tile;
    float edge = min(min(local.x, 1 - local.x), min(local.y, 1 - local.y)) * tile / texel - (r + 2);
    float inside = saturate(edge / 8) * saturate(s.z * 64) * saturate((1 - s.z) * 64);
    if (inside <= 0) return 1;
    float2 uv = clamp(s.xy, lo + texel * (r + 2), lo + tile - texel * (r + 2));
    float sum = 0, taps = 0;
    for (int y = -r; y <= r; y++)
        for (int x = -r; x <= r; x++)
        {
            sum += ShadowMap.SampleCmpLevelZero(ShadowSampler, uv + float2(x, y) * texel, s.z);
            taps += 1;
        }
    float lit = lerp(1, sum / taps, inside);
    float fade = saturate((end - depth) / (end * 0.1));
    return lerp(1, lerp(1, lit, ShadowParams.w), fade);
}

float SunShadow(float3 world, float3 n, float3 l) { return SunShadowFiltered(world, n, l, (int)ShadowParams.z); }

float3 PointLightAt(uint li, float3 world, float3 n, float3 v, float3 albedo, float metallic, float roughness)
{
    PointLight p = Lights[li];
    float3 to = p.positionRange.xyz - world;
    float dist = length(to);
    float fall = saturate(1 - pow(dist / max(p.positionRange.w, 1e-3), 4));
    fall = fall * fall / (dist * dist + 1);
    float3 l = to / max(dist, 1e-4);
    float cone = saturate(dot(p.spot.xyz, -l) * p.spot.w + p.color.w);
    fall *= cone * cone;
    return Brdf(n, v, l, albedo, metallic, roughness) * p.color.rgb * fall * PI;
}

#ifndef GRASS
// Bards' flat lighting of one point: the sky and ground ambient (tinted by Params x, y and Emissive.w on the sunless
// side), the sun wrapped round the terminator by Params2.w in its shadows, point lights, emission (before fog)
float3 FlatShade(float3 albedoF, float3 n, float3 world, float3 v, float4 position)
{
    float3 colorF = albedoF * AmbientAt(n) * float3(Params.x, Params.y, Emissive.w);
    if (SunDirection.w > 0)
    {
        float3 l = normalize(SunDirection.xyz);
        float diffuse = saturate((dot(n, l) + Params2.w) / (1 + Params2.w));
        colorF += albedoF * SunColor.rgb * diffuse * SunShadow(world, n, l);
    }
    if (Counts.y != 0)
    {
        for (uint lf = 0; lf < Counts.x; lf++) colorF += PointLightAt(lf, world, n, v, albedoF, 0, 1);
    }
    else if (Counts.x > 0)
    {
        uint tx = min((uint)(position.x * ClusterGrid.x * Screen.z), (uint)ClusterGrid.x - 1);
        uint ty = min((uint)(position.y * ClusterGrid.y * Screen.w), (uint)ClusterGrid.y - 1);
        float depth = max(dot(world - CameraPosition.xyz, CameraForward.xyz), ClusterDepth.x);
        uint tz = min((uint)(log(depth / ClusterDepth.x) * ClusterDepth.y), (uint)ClusterGrid.z - 1);
        uint2 range = Clusters[(tz * (uint)ClusterGrid.y + ty) * (uint)ClusterGrid.x + tx];
        for (uint k = 0; k < range.y; k++) colorF += PointLightAt(ClusterLights[range.x + k], world, n, v, albedoF, 0, 1);
    }
    return colorF + Emissive.rgb;
}

// A terrain chunk drawn coarser than its heights (Params2.x > 0: the x step in metres, -Params.z the z step): the
// full-resolution ground's normal under this pixel, so only the silhouette shows the coarser mesh. EmissiveMap holds a
// texel a sample (x across, z down the rows): the smooth normal's x and z, then the world height in two halves (hi,
// rest). The uv runs across the whole terrain (v = 1 at z = 0), so it finds the finest cell and triangle under the
// pixel: smooth, the triangle's three sample normals blended as the finest mesh's vertices are; faceted, its own face. world comes back at the fine ground's height, so shadows and lights are
// looked up on it (a coarse chord sits under a ridge and would shadow itself).
float3 TerrainNormal(float2 uv, bool faceted, float3 v, inout float3 world)
{
    uint w, h;
    EmissiveMap.GetDimensions(w, h);
    float cells = (float)w - 1;
    float fx = clamp(uv.x * cells, 0, cells - 1e-3), fz = clamp((1 - uv.y) * cells, 0, cells - 1e-3);
    int ix = (int)fx, iz = (int)fz;
    float u = fx - ix, t = fz - iz;
    bool a = t >= u;   // A (x,z)(x,z+1)(x+1,z+1), else B (x,z)(x+1,z+1)(x+1,z)
    int2 p0 = int2(ix, iz), p1 = a ? int2(ix, iz + 1) : int2(ix + 1, iz + 1), p2 = a ? int2(ix + 1, iz + 1) : int2(ix + 1, iz);
    float4 s0 = EmissiveMap.Load(int3(p0, 0)), s1 = EmissiveMap.Load(int3(p1, 0)), s2 = EmissiveMap.Load(int3(p2, 0));
    float3 w3 = a ? float3(1 - t, t - u, u) : float3(1 - u, t, u - t);
    world.y = (s0.z + s0.w) * w3.x + (s1.z + s1.w) * w3.y + (s2.z + s2.w) * w3.z;
    if (faceted)
    {
        float2 step = float2(Params2.x, -Params.z);
        float3 q0 = float3(p0.x * step.x, s0.z + s0.w, p0.y * step.y), q1 = float3(p1.x * step.x, s1.z + s1.w, p1.y * step.y);
        float3 q2 = float3(p2.x * step.x, s2.z + s2.w, p2.y * step.y);
        float3 f = cross(q1 - q0, q2 - q0);
        float len = length(f);
        f = len > 1e-12 ? f / len : float3(0, 1, 0);
        return f.y < 0 ? -f : f;   // a ground's face looks up, even one the coarse silhouette shows from behind
    }
    float3 n0 = float3(s0.x, sqrt(saturate(1 - s0.x * s0.x - s0.y * s0.y)), s0.y);
    float3 n1 = float3(s1.x, sqrt(saturate(1 - s1.x * s1.x - s1.y * s1.y)), s1.y);
    float3 n2 = float3(s2.x, sqrt(saturate(1 - s2.x * s2.x - s2.y * s2.y)), s2.y);
    float3 n = normalize(n0 * w3.x + n1 * w3.y + n2 * w3.z);
    // a coarse silhouette can show a pixel whose fine surface faces away (the far side of a ridge): turn it edge-on
    float d = dot(n, v);
    return d < 0 ? normalize(n - v * (d * 1.01)) : n;
}
#endif

#if !defined(GRASS) && !defined(LIT_NO_PS)   // terrain.hlsl: lit's vertices and material, its own pixels
float4 PSMain(VSOut i, bool front : SV_IsFrontFace) : SV_Target0
{
    if (Params2.z > 2.5)
    {
        // Bards' additive passes (the additive pipelines): 4, an unlit line in its colour weighted by its alpha
        // ("Kettle/Additive Line"); 3, "Kettle/Rim Glow": a wash and a rim brightening toward the silhouette
        // (Params x rim power, y wash, z intensity)
        if (Params2.z > 3.5) return float4(BaseColor.rgb * BaseColor.a, 0);
        float facing = saturate(dot(normalize(i.normal), normalize(CameraPosition.xyz - i.world)));
        return float4(BaseColor.rgb * ((pow(1 - facing, Params.x) + Params.y) * Params.z), 0);
    }
    // the flat look's uv scale (Params.w; a terrain's layer repeated across it), else the normal map's scale
    float2 uv = Params2.z > 0.5 && Params.w > 0 ? i.uv * Params.w : i.uv;
    float4 base = BaseColor * BaseColorMap.Sample(BaseColorSampler, uv);
#ifdef INSTANCED
    base *= i.tint;
#endif
    if (Params.z > 0 && base.a < Params.z) discard;
    // LOD cross-fade: the two levels keep complementary pixels of a screen-space dither (Params2.y: f keeps
    // those under f, -f those at or over it)
    if (Params2.y != 0)
    {
        float dither = frac(52.9829189 * frac(dot(i.position.xy, float2(0.06711056, 0.00583715))));
        if (Params2.y > 0 ? dither >= Params2.y : dither < -Params2.y) discard;
    }
    float3 n = normalize(i.normal);
    // a back face of a double-sided surface is lit from its own side
    float3 v = normalize(CameraPosition.xyz - i.world);
    if (!front) n = -n;
    if (Params2.z > 0.5)
    {
        // Bards' flat look (a skinned mesh on "Kettle/Flat Lit"; rigid ones draw through the foliage shader's flat mode):
        // matte, faceted from the position's screen derivatives, the sun wrapped round the terminator in its shadows,
        // the sky and ground ambient tinted on the sunless side, point lights, emission, fog
        float3 lit = i.world;
        if (Params2.x > 0) n = TerrainNormal(i.uv, Params2.z > 1.5, v, lit);   // a coarser terrain chunk
        else if (Params2.z > 1.5)
        {
            float3 f = cross(ddx(i.world), ddy(i.world));
            float len = length(f);
            f = len > 1e-12 ? f / len : v;
            n = dot(f, v) < 0 ? -f : f;
        }
        return float4(Fogged(FlatShade(base.rgb, n, lit, v, i.position), i.world, 0), base.a);
    }
    float tlen = dot(i.tangent.xyz, i.tangent.xyz);
    if (tlen > 1e-8 && Params.w != 0)
    {
        float3 t = normalize(i.tangent.xyz - n * dot(n, i.tangent.xyz));
        float3 b = cross(n, t) * (i.tangent.w < 0 ? -1.0 : 1.0);
        float3 ns = NormalMap.Sample(NormalSampler, i.uv).xyz;
        float3 m = ns * 2 - 1;
        // two-channel normal maps (BC5) sample blue as 0: rebuild z from x and y
        if (ns.z == 0) m.z = sqrt(saturate(1 - dot(m.xy, m.xy)));
        m.xy *= Params.w;
        n = normalize(t * m.x + b * m.y + n * max(m.z, 1e-3));
    }
    float4 mr = MetalRoughMap.Sample(MetalRoughSampler, i.uv);
    float3 albedo = base.rgb;
    float metallic = Params.x * mr.b;
    float roughness = clamp(Params.y * mr.g, 0.04, 1);
    float occlusion = lerp(1, OcclusionMap.Sample(OcclusionSampler, i.uv).r, Params2.x);

    float3 color = 0;
    // lights are "π-scaled" as in Unity and glTF viewers: intensity 1 on white at normal incidence gives white
    if (SunDirection.w > 0)
    {
        float3 l = normalize(SunDirection.xyz);
        color += Brdf(n, v, l, albedo, metallic, roughness) * SunColor.rgb * PI * SunShadow(i.world, n, l);
    }
    if (Counts.y != 0)
    {
        for (uint li = 0; li < Counts.x; li++) color += PointLightAt(li, i.world, n, v, albedo, metallic, roughness);
    }
    else if (Counts.x > 0)
    {
        // this pixel's cluster: its tile on screen and its slice of depth
        uint tx = min((uint)(i.position.x * ClusterGrid.x * Screen.z), (uint)ClusterGrid.x - 1);
        uint ty = min((uint)(i.position.y * ClusterGrid.y * Screen.w), (uint)ClusterGrid.y - 1);
        float depth = max(dot(i.world - CameraPosition.xyz, CameraForward.xyz), ClusterDepth.x);
        uint tz = min((uint)(log(depth / ClusterDepth.x) * ClusterDepth.y), (uint)ClusterGrid.z - 1);
        uint2 range = Clusters[(tz * (uint)ClusterGrid.y + ty) * (uint)ClusterGrid.x + tx];
        for (uint k = 0; k < range.y; k++) color += PointLightAt(ClusterLights[range.x + k], i.world, n, v, albedo, metallic, roughness);
    }
    float3 ambient = AmbientAt(n);
    color += ambient * albedo * (1 - metallic * 0.5) * occlusion;
    color += Emissive.rgb * EmissiveMap.Sample(EmissiveSampler, i.uv).rgb;
    color = Fogged(color, i.world, 0);
    return float4(color, base.a);
}
#endif
