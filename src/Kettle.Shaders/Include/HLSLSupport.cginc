// Kettle's stand-in for Unity's HLSLSupport.cginc (included before every CGPROGRAM): the CG
// type names and declaration macros.
#ifndef KETTLE_HLSL_SUPPORT_INCLUDED
#define KETTLE_HLSL_SUPPORT_INCLUDED

#define fixed half
#define fixed2 half2
#define fixed3 half3
#define fixed4 half4
#define fixed2x2 half2x2
#define fixed3x3 half3x3
#define fixed4x4 half4x4

#ifndef CBUFFER_START
#define CBUFFER_START(name) cbuffer name {
#define CBUFFER_END };
#endif

// Separate texture + sampler declarations (the binding rewrite pairs each texture with its sampler).
#define UNITY_DECLARE_TEX2D(t) Texture2D t; SamplerState sampler##t
#define UNITY_DECLARE_TEX2D_NOSAMPLER(t) Texture2D t
#define UNITY_DECLARE_TEX2D_FLOAT(t) Texture2D<float4> t; SamplerState sampler##t
#define UNITY_DECLARE_TEXCUBE(t) TextureCube t; SamplerState sampler##t
#define UNITY_DECLARE_TEX3D(t) Texture3D t; SamplerState sampler##t
#define UNITY_SAMPLE_TEX2D(t, uv) t.Sample(sampler##t, uv)
#define UNITY_SAMPLE_TEX2D_LOD(t, uv, lod) t.SampleLevel(sampler##t, uv, lod)
#define UNITY_SAMPLE_TEX2D_SAMPLER(t, s, uv) t.Sample(sampler##s, uv)
#define UNITY_SAMPLE_TEXCUBE(t, dir) t.Sample(sampler##t, dir)
#define UNITY_SAMPLE_TEXCUBE_LOD(t, dir, lod) t.SampleLevel(sampler##t, dir, lod)
#define UNITY_SAMPLE_TEX3D(t, uvw) t.Sample(sampler##t, uvw)
#define UNITY_DECLARE_DEPTH_TEXTURE(t) sampler2D_float t
#define SAMPLE_DEPTH_TEXTURE(t, uv) (tex2D(t, uv).r)
#define SAMPLE_DEPTH_TEXTURE_PROJ(t, uv) (tex2Dproj(t, uv).r)
#define SAMPLE_DEPTH_TEXTURE_LOD(t, uv) (tex2Dlod(t, uv).r)

#endif
