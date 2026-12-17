// Kettle's stand-in for the SRP Core Blit.hlsl: a full-screen triangle from SV_VertexID (draw
// 3 vertices, no vertex buffer) and the source texture _BlitTexture.
#ifndef KETTLE_CORE_BLIT_INCLUDED
#define KETTLE_CORE_BLIT_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

TEXTURE2D_X(_BlitTexture);
SAMPLER(sampler_LinearClamp);
SAMPLER(sampler_PointClamp);
SAMPLER(sampler_LinearRepeat);
SAMPLER(sampler_PointRepeat);
float4 _BlitScaleBias;   // uv = texcoord * xy + zw; (1, 1, 0, 0) for a plain copy
float _BlitMipLevel;

struct Attributes
{
    uint vertexID : SV_VertexID;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct Varyings
{
    float4 positionCS : SV_POSITION;
    float2 texcoord : TEXCOORD0;
    UNITY_VERTEX_OUTPUT_STEREO
};

// Vertices 0, 1, 2 cover the screen: (-1,-1), (3,-1), (-1,3) in clip space. The texcoord has
// (0,0) at the top-left, as the textures are stored.
Varyings Vert(Attributes input)
{
    Varyings output;
    float2 uv = float2((input.vertexID << 1) & 2, input.vertexID & 2);
    output.positionCS = float4(uv * 2.0 - 1.0, UNITY_RAW_FAR_CLIP_VALUE, 1.0);
    output.texcoord = float2(uv.x, 1.0 - uv.y) * _BlitScaleBias.xy + _BlitScaleBias.zw;
    return output;
}

#endif
