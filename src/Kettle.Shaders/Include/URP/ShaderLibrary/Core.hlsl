// Kettle's stand-in for URP's ShaderLibrary/Core.hlsl: the types, texture macros, space
// transforms, screen/depth helpers and fog that Bards' shaders call. Written for Kettle from
// the documented behaviour of the URP API; only what Bards uses.
#ifndef KETTLE_URP_CORE_INCLUDED
#define KETTLE_URP_CORE_INCLUDED

#include "KettleInput.hlsl"

// ---- types and constants -------------------------------------------------------------------
#define real float
#define real2 float2
#define real3 float3
#define real4 float4
#define real2x2 float2x2
#define real3x3 float3x3
#define real4x4 float4x4

#define PI 3.14159265359
#define TWO_PI 6.28318530718
#define FOUR_PI 12.56637061436
#define INV_PI 0.31830988618
#define INV_TWO_PI 0.15915494309
#define HALF_PI 1.57079632679
#define FLT_EPS 5.960464478e-8
#define FLT_MIN 1.175494351e-38
#define FLT_MAX 3.402823466e+38
#define HALF_EPS 4.8828125e-4
#define HALF_MIN 6.103515625e-5
#define HALF_MAX 65504.0
#define REAL_MIN FLT_MIN
#define REAL_MAX FLT_MAX
#define REAL_EPS FLT_EPS

// ---- textures and samplers -------------------------------------------------------------------
// Every texture gets its own sampler slot from the binding rewrite, so the sampler named here
// only matters for its name (inline sampler states such as sampler_LinearClamp).
#define TEXTURE2D(name) Texture2D name
#define TEXTURE2D_FLOAT(name) Texture2D_float name
#define TEXTURE2D_HALF(name) Texture2D_half name
#define TEXTURE2D_ARRAY(name) Texture2DArray name
#define TEXTURE3D(name) Texture3D name
#define TEXTURECUBE(name) TextureCube name
#define TEXTURECUBE_ARRAY(name) TextureCubeArray name
#define TEXTURE2D_SHADOW(name) Texture2D name
#define TEXTURE2D_X(name) TEXTURE2D(name)
#define TEXTURE2D_X_FLOAT(name) TEXTURE2D_FLOAT(name)
#define TEXTURE2D_X_HALF(name) TEXTURE2D_HALF(name)
#define TEXTURE2D_X_UINT2(name) Texture2D<uint2> name
#define SAMPLER(name) SamplerState name
#define SAMPLER_CMP(name) SamplerComparisonState name
#define Texture2D_float Texture2D<float4>
#define Texture2D_half Texture2D<float4>

#define TEXTURE2D_PARAM(t, s) TEXTURE2D(t), SAMPLER(s)
#define TEXTURE2D_ARRAY_PARAM(t, s) TEXTURE2D_ARRAY(t), SAMPLER(s)
#define TEXTURE3D_PARAM(t, s) TEXTURE3D(t), SAMPLER(s)
#define TEXTURECUBE_PARAM(t, s) TEXTURECUBE(t), SAMPLER(s)
#define TEXTURE2D_SHADOW_PARAM(t, s) TEXTURE2D(t), SAMPLER_CMP(s)
#define TEXTURE2D_X_PARAM(t, s) TEXTURE2D_PARAM(t, s)
#define TEXTURE2D_ARGS(t, s) t, s
#define TEXTURE2D_ARRAY_ARGS(t, s) t, s
#define TEXTURE3D_ARGS(t, s) t, s
#define TEXTURECUBE_ARGS(t, s) t, s
#define TEXTURE2D_SHADOW_ARGS(t, s) t, s
#define TEXTURE2D_X_ARGS(t, s) t, s

#define SAMPLE_TEXTURE2D(t, s, uv) t.Sample(s, uv)
#define SAMPLE_TEXTURE2D_LOD(t, s, uv, lod) t.SampleLevel(s, uv, lod)
#define SAMPLE_TEXTURE2D_BIAS(t, s, uv, bias) t.SampleBias(s, uv, bias)
#define SAMPLE_TEXTURE2D_GRAD(t, s, uv, dx, dy) t.SampleGrad(s, uv, dx, dy)
#define SAMPLE_TEXTURE2D_ARRAY(t, s, uv, index) t.Sample(s, float3(uv, index))
#define SAMPLE_TEXTURE2D_ARRAY_LOD(t, s, uv, index, lod) t.SampleLevel(s, float3(uv, index), lod)
#define SAMPLE_TEXTURE3D(t, s, uvw) t.Sample(s, uvw)
#define SAMPLE_TEXTURE3D_LOD(t, s, uvw, lod) t.SampleLevel(s, uvw, lod)
#define SAMPLE_TEXTURECUBE(t, s, dir) t.Sample(s, dir)
#define SAMPLE_TEXTURECUBE_LOD(t, s, dir, lod) t.SampleLevel(s, dir, lod)
#define SAMPLE_TEXTURE2D_SHADOW(t, s, coord3) t.SampleCmpLevelZero(s, (coord3).xy, (coord3).z)
#define SAMPLE_DEPTH_TEXTURE(t, s, uv) SAMPLE_TEXTURE2D(t, s, uv).r
#define SAMPLE_DEPTH_TEXTURE_LOD(t, s, uv, lod) SAMPLE_TEXTURE2D_LOD(t, s, uv, lod).r
#define LOAD_TEXTURE2D(t, coord) t.Load(int3(coord, 0))
#define LOAD_TEXTURE2D_LOD(t, coord, lod) t.Load(int3(coord, lod))
#define GATHER_TEXTURE2D(t, s, uv) t.Gather(s, uv)
#define GATHER_RED_TEXTURE2D(t, s, uv) t.GatherRed(s, uv)
#define SAMPLE_TEXTURE2D_X(t, s, uv) SAMPLE_TEXTURE2D(t, s, uv)
#define SAMPLE_TEXTURE2D_X_LOD(t, s, uv, lod) SAMPLE_TEXTURE2D_LOD(t, s, uv, lod)
#define LOAD_TEXTURE2D_X(t, coord) LOAD_TEXTURE2D(t, coord)
#define LOAD_TEXTURE2D_X_LOD(t, coord, lod) LOAD_TEXTURE2D_LOD(t, coord, lod)

#define TRANSFORM_TEX(tex, name) ((tex.xy) * name##_ST.xy + name##_ST.zw)

// ---- small maths ------------------------------------------------------------------------------
float3 SafeNormalize(float3 v)
{
    float lenSq = max(FLT_MIN, dot(v, v));
    return v * rsqrt(lenSq);
}
float SafeDiv(float a, float b) { return b != 0 ? a / b : 0; }
float Sq(float x) { return x * x; }
float Max3(float a, float b, float c) { return max(max(a, b), c); }
float Min3(float a, float b, float c) { return min(min(a, b), c); }
float PositivePow(float base, float power) { return pow(max(abs(base), FLT_EPS), power); }
float2 PositivePow(float2 base, float2 power) { return pow(max(abs(base), FLT_EPS), power); }
float3 PositivePow(float3 base, float3 power) { return pow(max(abs(base), FLT_EPS), power); }
float4 PositivePow(float4 base, float4 power) { return pow(max(abs(base), FLT_EPS), power); }
half3 LerpWhiteTo(half3 b, half t) { return (1.0 - t) + b * t; }
half LerpWhiteTo(half b, half t) { return (1.0 - t) + b * t; }
float3 NormalizeNormalPerPixel(float3 normalWS) { return normalize(normalWS); }

// sRGB <-> linear (the exact piecewise curve, and the usual cheap polynomial fits).
float3 SRGBToLinear(float3 c)
{
    float3 lo = c / 12.92;
    float3 hi = pow((c + 0.055) / 1.055, 2.4);
    return float3(c.r <= 0.04045 ? lo.r : hi.r, c.g <= 0.04045 ? lo.g : hi.g, c.b <= 0.04045 ? lo.b : hi.b);
}
float4 SRGBToLinear(float4 c) { return float4(SRGBToLinear(c.rgb), c.a); }
float3 LinearToSRGB(float3 c)
{
    float3 lo = c * 12.92;
    float3 hi = 1.055 * pow(max(c, 0.0), 1.0 / 2.4) - 0.055;
    return float3(c.r <= 0.0031308 ? lo.r : hi.r, c.g <= 0.0031308 ? lo.g : hi.g, c.b <= 0.0031308 ? lo.b : hi.b);
}
float4 LinearToSRGB(float4 c) { return float4(LinearToSRGB(c.rgb), c.a); }
half3 FastSRGBToLinear(half3 c) { return c * (c * (c * 0.305306011 + 0.682171111) + 0.012522878); }
half4 FastSRGBToLinear(half4 c) { return half4(FastSRGBToLinear(c.rgb), c.a); }
half3 FastLinearToSRGB(half3 c) { return saturate(1.055 * pow(max(c, 0.0), 0.416666667) - 0.055); }
half4 FastLinearToSRGB(half4 c) { return half4(FastLinearToSRGB(c.rgb), c.a); }
half Luminance(half3 linearRgb) { return dot(linearRgb, half3(0.2126729, 0.7151522, 0.0721750)); }

// ---- spaces -----------------------------------------------------------------------------------
float4x4 GetObjectToWorldMatrix() { return UNITY_MATRIX_M; }
float4x4 GetWorldToObjectMatrix() { return UNITY_MATRIX_I_M; }
float4x4 GetWorldToViewMatrix() { return UNITY_MATRIX_V; }
float4x4 GetViewToWorldMatrix() { return UNITY_MATRIX_I_V; }
float4x4 GetWorldToHClipMatrix() { return UNITY_MATRIX_VP; }
float4x4 GetViewToHClipMatrix() { return UNITY_MATRIX_P; }
float GetOddNegativeScale() { return unity_WorldTransformParams.w >= 0.0 ? 1.0 : -1.0; }

float3 TransformObjectToWorld(float3 positionOS) { return mul(GetObjectToWorldMatrix(), float4(positionOS, 1.0)).xyz; }
float3 TransformWorldToObject(float3 positionWS) { return mul(GetWorldToObjectMatrix(), float4(positionWS, 1.0)).xyz; }
float3 TransformWorldToView(float3 positionWS) { return mul(GetWorldToViewMatrix(), float4(positionWS, 1.0)).xyz; }
float3 TransformViewToWorld(float3 positionVS) { return mul(GetViewToWorldMatrix(), float4(positionVS, 1.0)).xyz; }
float4 TransformObjectToHClip(float3 positionOS) { return mul(GetWorldToHClipMatrix(), mul(GetObjectToWorldMatrix(), float4(positionOS, 1.0))); }
float4 TransformWorldToHClip(float3 positionWS) { return mul(GetWorldToHClipMatrix(), float4(positionWS, 1.0)); }
float4 TransformWViewToHClip(float3 positionVS) { return mul(GetViewToHClipMatrix(), float4(positionVS, 1.0)); }

float3 TransformObjectToWorldDir(float3 dirOS, bool doNormalize = true)
{
    float3 d = mul((float3x3)GetObjectToWorldMatrix(), dirOS);
    return doNormalize ? SafeNormalize(d) : d;
}
float3 TransformWorldToObjectDir(float3 dirWS, bool doNormalize = true)
{
    float3 d = mul((float3x3)GetWorldToObjectMatrix(), dirWS);
    return doNormalize ? SafeNormalize(d) : d;
}
float3 TransformWorldToViewDir(float3 dirWS, bool doNormalize = false)
{
    float3 d = mul((float3x3)GetWorldToViewMatrix(), dirWS);
    return doNormalize ? SafeNormalize(d) : d;
}
float3 TransformViewToWorldDir(float3 dirVS, bool doNormalize = false)
{
    float3 d = mul((float3x3)GetViewToWorldMatrix(), dirVS);
    return doNormalize ? SafeNormalize(d) : d;
}
// Normals go through the inverse transpose (handles non-uniform scale).
float3 TransformObjectToWorldNormal(float3 normalOS, bool doNormalize = true)
{
    float3 n = mul(normalOS, (float3x3)GetWorldToObjectMatrix());
    return doNormalize ? SafeNormalize(n) : n;
}
float3 TransformWorldToObjectNormal(float3 normalWS, bool doNormalize = true)
{
    float3 n = mul(normalWS, (float3x3)GetObjectToWorldMatrix());
    return doNormalize ? SafeNormalize(n) : n;
}
float3 TransformWorldToViewNormal(float3 normalWS, bool doNormalize = false)
{
    float3 n = mul(normalWS, (float3x3)GetViewToWorldMatrix());
    return doNormalize ? SafeNormalize(n) : n;
}
float3x3 CreateTangentToWorld(float3 normal, float3 tangent, float flipSign)
{
    float sgn = flipSign * GetOddNegativeScale();
    float3 bitangent = cross(normal, tangent) * sgn;
    return float3x3(tangent, bitangent, normal);
}
float3 TransformTangentToWorld(float3 dirTS, float3x3 tangentToWorld) { return mul(dirTS, tangentToWorld); }
float3 TransformWorldToTangent(float3 dirWS, float3x3 tangentToWorld) { return mul(tangentToWorld, dirWS); }

// ---- camera -------------------------------------------------------------------------------------
bool IsPerspectiveProjection() { return unity_OrthoParams.w == 0; }
float3 GetCameraPositionWS() { return _WorldSpaceCameraPos; }
float3 GetViewForwardDir() { return -UNITY_MATRIX_V[2].xyz; }
// Toward the camera (not normalized); orthographic: the same everywhere.
float3 GetWorldSpaceViewDir(float3 positionWS)
{
    return IsPerspectiveProjection() ? GetCameraPositionWS() - positionWS : -GetViewForwardDir();
}
half3 GetWorldSpaceNormalizeViewDir(float3 positionWS) { return (half3)SafeNormalize(GetWorldSpaceViewDir(positionWS)); }

struct VertexPositionInputs
{
    float3 positionWS;
    float3 positionVS;
    float4 positionCS;
    float4 positionNDC;
};

struct VertexNormalInputs
{
    float3 tangentWS;
    float3 bitangentWS;
    float3 normalWS;
};

// Homogeneous screen position: xy / w is the screen UV (0,0 = top-left), as the textures are stored.
float4 ComputeScreenPos(float4 positionCS)
{
    float4 o = positionCS * 0.5;
    o.xy = float2(o.x, -o.y) + o.w;
    o.zw = positionCS.zw;
    return o;
}

VertexPositionInputs GetVertexPositionInputs(float3 positionOS)
{
    VertexPositionInputs v;
    v.positionWS = TransformObjectToWorld(positionOS);
    v.positionVS = TransformWorldToView(v.positionWS);
    v.positionCS = TransformWorldToHClip(v.positionWS);
    v.positionNDC = ComputeScreenPos(v.positionCS);
    return v;
}

VertexNormalInputs GetVertexNormalInputs(float3 normalOS)
{
    VertexNormalInputs n;
    n.tangentWS = float3(1, 0, 0);
    n.bitangentWS = float3(0, 1, 0);
    n.normalWS = TransformObjectToWorldNormal(normalOS);
    return n;
}

VertexNormalInputs GetVertexNormalInputs(float3 normalOS, float4 tangentOS)
{
    VertexNormalInputs n;
    n.normalWS = TransformObjectToWorldNormal(normalOS);
    n.tangentWS = TransformObjectToWorldDir(tangentOS.xyz);
    n.bitangentWS = cross(n.normalWS, n.tangentWS) * (tangentOS.w * GetOddNegativeScale());
    return n;
}

// ---- screen and depth --------------------------------------------------------------------------
// From SV_Position (pixels, top-left origin) to 0..1 screen UV (of the viewport: kettle_ViewportX is its left edge).
float2 GetNormalizedScreenSpaceUV(float2 positionCS) { return float2(positionCS.x - kettle_ViewportX, positionCS.y) / _ScaledScreenParams.xy; }
float2 GetNormalizedScreenSpaceUV(float4 positionCS) { return GetNormalizedScreenSpaceUV(positionCS.xy); }

// Clip-space position of a screen UV (top-left origin) and a raw depth.
float4 ComputeClipSpacePosition(float2 positionNDC, float deviceDepth)
{
    float4 positionCS = float4(positionNDC * 2.0 - 1.0, deviceDepth, 1.0);
    positionCS.y = -positionCS.y;
    return positionCS;
}

float3 ComputeWorldSpacePosition(float2 positionNDC, float deviceDepth, float4x4 invViewProjMatrix)
{
    float4 h = mul(invViewProjMatrix, ComputeClipSpacePosition(positionNDC, deviceDepth));
    return h.xyz / h.w;
}

float3 ComputeViewSpacePosition(float2 positionNDC, float deviceDepth, float4x4 invProjMatrix)
{
    float4 h = mul(invProjMatrix, ComputeClipSpacePosition(positionNDC, deviceDepth));
    float3 v = h.xyz / h.w;
    v.z = -v.z;
    return v;
}

// Raw depth-buffer value -> eye depth (metres) or 0..1 between camera and far plane.
float LinearEyeDepth(float depth, float4 zBufferParam) { return 1.0 / (zBufferParam.z * depth + zBufferParam.w); }
float Linear01Depth(float depth, float4 zBufferParam) { return 1.0 / (zBufferParam.x * depth + zBufferParam.y); }
float LinearEyeDepth(float3 positionWS, float4x4 viewMatrix) { return -mul(viewMatrix, float4(positionWS, 1.0)).z; }

// ---- fog ------------------------------------------------------------------------------------------
// The factor is computed per vertex from clip-space z and turned into visibility per pixel.
float ComputeFogFactorZ0ToFar(float z)
{
#if defined(FOG_LINEAR)
    return saturate(z * unity_FogParams.z + unity_FogParams.w);
#elif defined(FOG_EXP)
    return unity_FogParams.y * z;
#elif defined(FOG_EXP2)
    return unity_FogParams.x * z;
#else
    return 0.0;
#endif
}

float ComputeFogFactor(float zPositionCS)
{
    return ComputeFogFactorZ0ToFar(UNITY_Z_0_FAR_FROM_CLIPSPACE(zPositionCS));
}

// How much of the surface stays visible (1 = no fog).
half ComputeFogIntensity(half fogFactor)
{
    half intensity = 1.0;
#if defined(FOG_LINEAR)
    intensity = fogFactor;
#elif defined(FOG_EXP)
    intensity = saturate(exp2(-fogFactor));
#elif defined(FOG_EXP2)
    intensity = saturate(exp2(-fogFactor * fogFactor));
#endif
    return intensity;
}

half3 MixFogColor(half3 color, half3 fogColor, half fogFactor)
{
#if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
    color = lerp(fogColor, color, ComputeFogIntensity(fogFactor));
#endif
    return color;
}

half3 MixFog(half3 color, half fogFactor) { return MixFogColor(color, (half3)unity_FogColor.rgb, fogFactor); }

// ---- ambient --------------------------------------------------------------------------------------
// Ambient light from the order-2 spherical harmonics in unity_SH* (Unity's packing: the L0 and
// L1 terms in SHA*, the five L2 terms in SHB* and SHC).
half3 SampleSH(half3 normalWS)
{
    float4 n = float4(normalWS, 1.0);
    float3 l01 = float3(dot(unity_SHAr, n), dot(unity_SHAg, n), dot(unity_SHAb, n));
    float4 q = n.xyzz * n.yzzx;
    float3 l2 = float3(dot(unity_SHBr, q), dot(unity_SHBg, q), dot(unity_SHBb, q));
    l2 += unity_SHC.rgb * (n.x * n.x - n.y * n.y);
    return (half3)max(0.0, l01 + l2);
}

#endif
