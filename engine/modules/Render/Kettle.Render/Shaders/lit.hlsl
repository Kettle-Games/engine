// The lit surface: glTF's PBR metallic-roughness (GGX, Smith, Schlick) with a sun, point lights from a storage
// buffer and a sky/ground ambient. Writes linear HDR; tonemap.hlsl turns it into the picture.
// SDL3 GPU bindings: vertex uniforms at space1; fragment storage at space2, uniforms at space3.

struct VSIn
{
    [[vk::location(0)]] float3 position : TEXCOORD0;
    [[vk::location(1)]] float3 normal : TEXCOORD1;
};

struct VSOut
{
    float4 position : SV_Position;
    float3 world : TEXCOORD0;
    float3 normal : TEXCOORD1;
};

cbuffer Object : register(b0, space1)
{
    row_major float4x4 Model;
    row_major float4x4 ViewProjection;
    row_major float4x4 NormalMatrix;
};

VSOut VSMain(VSIn i)
{
    VSOut o;
    float4 world = mul(float4(i.position, 1), Model);
    o.world = world.xyz;
    o.position = mul(world, ViewProjection);
    o.normal = mul(float4(i.normal, 0), NormalMatrix).xyz;
    return o;
}

struct PointLight
{
    float4 positionRange;   // xyz, range
    float4 color;           // rgb × intensity
};

StructuredBuffer<PointLight> Lights : register(t0, space2);

cbuffer Frame : register(b0, space3)
{
    float4 CameraPosition;
    float4 SunDirection;    // towards the sun; w = 1 when there is one
    float4 SunColor;        // rgb × intensity
    float4 Sky;             // ambient from above
    float4 Ground;          // ambient from below
    uint4 Counts;           // x = point lights
};

cbuffer Material : register(b1, space3)
{
    float4 BaseColor;       // linear
    float4 Emissive;        // linear
    float4 Params;          // x metallic, y roughness
};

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

float4 PSMain(VSOut i) : SV_Target0
{
    float3 n = normalize(i.normal);
    float3 v = normalize(CameraPosition.xyz - i.world);
    float3 albedo = BaseColor.rgb;
    float metallic = Params.x;
    float roughness = clamp(Params.y, 0.04, 1);

    float3 color = 0;
    // lights are "π-scaled" as in Unity and glTF viewers: intensity 1 on white at normal incidence gives white
    if (SunDirection.w > 0) color += Brdf(n, v, normalize(SunDirection.xyz), albedo, metallic, roughness) * SunColor.rgb * PI;
    for (uint li = 0; li < Counts.x; li++)
    {
        PointLight p = Lights[li];
        float3 to = p.positionRange.xyz - i.world;
        float dist = length(to);
        float fall = saturate(1 - pow(dist / max(p.positionRange.w, 1e-3), 4));
        fall = fall * fall / (dist * dist + 1);
        color += Brdf(n, v, to / max(dist, 1e-4), albedo, metallic, roughness) * p.color.rgb * fall * PI;
    }
    float3 ambient = lerp(Ground.rgb, Sky.rgb, n.y * 0.5 + 0.5);
    color += ambient * albedo * (1 - metallic * 0.5);
    color += Emissive.rgb;
    return float4(color, 1);
}
