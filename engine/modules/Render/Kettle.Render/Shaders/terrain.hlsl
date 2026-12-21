// "Kettle/Flat Terrain" with a game's surface detail (surface.hlsli): the layer's colour map in the flat lighting
// (lit.hlsli's flat mode), the detail changing its colour and normal. Without a detail the terrain draws through lit
// itself; this program is cooked once per detail that extends Flat Terrain. The vertex stage is lit's.
#define LIT_NO_PS
#include "lit.hlsli"
#include "surface.hlsli"

float4 PSMain(VSOut i) : SV_Target0
{
    float scale = max(Params.w, 1e-3);
    float2 splatUV = i.uv * scale;
    float3 albedo = BaseColor.rgb * BaseColorMap.Sample(BaseColorSampler, splatUV).rgb;
    float3 v = normalize(CameraPosition.xyz - i.world);
    float3 n = normalize(i.normal);
    float3 lit = i.world;
    if (Params2.x > 0) n = TerrainNormal(i.uv, Params2.z > 1.5, v, lit);   // a coarser chunk: the full-resolution ground's normal
    else if (Params2.z > 1.5)
    {
        float3 f = cross(ddx(i.world), ddy(i.world));
        float len = length(f);
        f = len > 1e-12 ? f / len : v;
        n = dot(f, v) < 0 ? -f : f;
    }
    DetailSurface s;
    s.albedo = albedo; s.normal = n; s.sun = 1;
    s.position = lit; s.view = v;
    s.light = SunDirection.w > 0 ? normalize(SunDirection.xyz) : float3(0, 1, 0);
    DetailFrame(i.world, i.uv, n, s.tangent, s.bitangent);
    s.uv = i.uv; s.splatUV = splatUV; s.splatScale = scale;
    SurfaceDetail(s);
    albedo = s.albedo; n = s.normal;
    return float4(Fogged(FlatShade(albedo, n, lit, v, i.position), i.world, 0), 1);
}
