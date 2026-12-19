// GPU instancing, shared by lit-instanced.hlsl and shadow-instanced.hlsl (Graphics.RenderMeshInstanced: grass,
// flowers, props). Every instanced draw's copies this frame are entries in Instances: the first three columns of the
// copy's object-to-world matrix (row vectors, so world = float4(p, 1) · M) and a tint for the base colour. A draw's
// copies start at InstanceParams.x; SV_InstanceID counts from 0 within the draw.
// SDL3 GPU bindings: vertex storage at space0 (t0), the draw's instance uniforms at b1 space1.

struct Instance
{
    float4 c0, c1, c2;   // M's columns 0..2: (M11, M21, M31, M41) ...
    float4 tint;         // linear, multiplies the base colour
};

StructuredBuffer<Instance> Instances : register(t0, space0);

cbuffer Instancing : register(b1, space1)
{
    uint4 InstanceParams;   // x this draw's first copy in Instances
};

float3 InstancePoint(Instance m, float3 p) { float4 h = float4(p, 1); return float3(dot(h, m.c0), dot(h, m.c1), dot(h, m.c2)); }
float3 InstanceVector(Instance m, float3 v) { return float3(dot(v, m.c0.xyz), dot(v, m.c1.xyz), dot(v, m.c2.xyz)); }

// the normal by the cofactors of M's 3×3 (its rows a0..a2): the inverse transpose up to scale, sign kept for mirrors
float3 InstanceNormal(Instance m, float3 n)
{
    float3 a0 = float3(m.c0.x, m.c1.x, m.c2.x), a1 = float3(m.c0.y, m.c1.y, m.c2.y), a2 = float3(m.c0.z, m.c1.z, m.c2.z);
    float3 r = n.x * cross(a1, a2) + n.y * cross(a2, a0) + n.z * cross(a0, a1);
    return dot(a0, cross(a1, a2)) < 0 ? -r : r;
}
