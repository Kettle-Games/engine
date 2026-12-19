// GPU skinning, shared by lit-skinned.hlsl and shadow-skinned.hlsl. A skinned mesh keeps its ordinary vertices and
// a second list beside them, one entry per vertex (read by SV_VertexID: draws use no vertex offset): up to four
// bones and their weights. Every bone of every skinned draw this frame is one matrix in Bones (the mesh's space to
// where the bone has it now: inverse bind matrix × the bone's world); a draw's bones start at SkinParams.x.
// SDL3 GPU bindings: vertex storage buffers at space0 (t0, t1), the draw's skin uniforms at b1 space1.

struct SkinVertex
{
    uint2 joints;      // four 16-bit bone indices, two to a uint (low half first)
    float4 weights;    // summing to 1
};

struct Bone
{
    row_major float4x4 m;
};

StructuredBuffer<SkinVertex> SkinVertices : register(t0, space0);
StructuredBuffer<Bone> Bones : register(t1, space0);

cbuffer Skinning : register(b1, space1)
{
    uint4 SkinParams;      // x this draw's first bone in Bones
};

float4x4 SkinMatrix(uint vertex)
{
    SkinVertex s = SkinVertices[vertex];
    uint first = SkinParams.x;
    float4x4 m = Bones[first + (s.joints.x & 0xFFFF)].m * s.weights.x;
    m += Bones[first + (s.joints.x >> 16)].m * s.weights.y;
    m += Bones[first + (s.joints.y & 0xFFFF)].m * s.weights.z;
    m += Bones[first + (s.joints.y >> 16)].m * s.weights.w;
    return m;
}
