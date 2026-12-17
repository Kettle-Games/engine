// Kettle prelude: included first in every pass. Stands in for the macros Unity's shader
// compiler predefines. Written for Kettle (D3D12 through SDL3 GPU, DXIL SM 6.0).
#ifndef KETTLE_PRELUDE_INCLUDED
#define KETTLE_PRELUDE_INCLUDED

#define KETTLE_ENGINE 1
#define SHADER_API_D3D11 1
#define SHADER_TARGET 50
#define UNITY_VERSION 600030
#define UNITY_COMPILER_DXC 1

// Depth is reversed (near plane = 1, far plane = 0). Clip-space +Y is the top of every target
// and textures store their top row first, so screen UV (0,0) is the top-left (no flips).
#define UNITY_REVERSED_Z 1
#define UNITY_NEAR_CLIP_VALUE (1.0)
#define UNITY_RAW_FAR_CLIP_VALUE (0.0)
#define UNITY_UV_STARTS_AT_TOP 1

// Flow-control attributes.
#define UNITY_BRANCH [branch]
#define UNITY_FLATTEN [flatten]
#define UNITY_UNROLL [unroll]
#define UNITY_UNROLLX(n) [unroll(n)]
#define UNITY_LOOP [loop]
#define UNITY_FASTOPT [fastopt]

#define UNITY_INITIALIZE_OUTPUT(type, name) name = (type)0;

// CG-style sampling. The binding rewrite turns sampler2D into a texture plus its own sampler and
// calls these with both (tex2D(t, uv) -> kettle_tex2D(t, t_KSampler, uv)).
float4 kettle_tex2D(Texture2D t, SamplerState s, float2 uv) { return t.Sample(s, uv); }
float4 kettle_tex2D(Texture2D t, SamplerState s, float2 uv, float2 dx, float2 dy) { return t.SampleGrad(s, uv, dx, dy); }
float4 kettle_tex2Dlod(Texture2D t, SamplerState s, float4 uv) { return t.SampleLevel(s, uv.xy, uv.w); }
float4 kettle_tex2Dbias(Texture2D t, SamplerState s, float4 uv) { return t.SampleBias(s, uv.xy, uv.w); }
float4 kettle_tex2Dgrad(Texture2D t, SamplerState s, float2 uv, float2 dx, float2 dy) { return t.SampleGrad(s, uv, dx, dy); }
float4 kettle_tex2Dproj(Texture2D t, SamplerState s, float4 uv) { return t.Sample(s, uv.xy / uv.w); }
float4 kettle_tex2Dproj(Texture2D t, SamplerState s, float3 uv) { return t.Sample(s, uv.xy / uv.z); }
float4 kettle_tex3D(Texture3D t, SamplerState s, float3 uv) { return t.Sample(s, uv); }
float4 kettle_tex3Dlod(Texture3D t, SamplerState s, float4 uv) { return t.SampleLevel(s, uv.xyz, uv.w); }
float4 kettle_texCUBE(TextureCube t, SamplerState s, float3 dir) { return t.Sample(s, dir); }
float4 kettle_texCUBElod(TextureCube t, SamplerState s, float4 dir) { return t.SampleLevel(s, dir.xyz, dir.w); }
float4 kettle_texCUBEbias(TextureCube t, SamplerState s, float4 dir) { return t.SampleBias(s, dir.xyz, dir.w); }

#endif
