// Kettle's stand-in for Unity's UnityCG.cginc: the vertex structs and helpers the built-in
// pipeline's CG shaders use. Written for Kettle from the documented API; only what Bards uses.
#ifndef KETTLE_UNITY_CG_INCLUDED
#define KETTLE_UNITY_CG_INCLUDED

#include "HLSLSupport.cginc"
#include "UnityShaderVariables.cginc"

#define UNITY_PI 3.14159265359
#define UNITY_TWO_PI 6.28318530718
#define UNITY_HALF_PI 1.57079632679
#define UNITY_INV_PI 0.31830988618

struct appdata_base
{
    float4 vertex : POSITION;
    float3 normal : NORMAL;
    float4 texcoord : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct appdata_tan
{
    float4 vertex : POSITION;
    float4 tangent : TANGENT;
    float3 normal : NORMAL;
    float4 texcoord : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct appdata_full
{
    float4 vertex : POSITION;
    float4 tangent : TANGENT;
    float3 normal : NORMAL;
    float4 texcoord : TEXCOORD0;
    float4 texcoord1 : TEXCOORD1;
    float4 texcoord2 : TEXCOORD2;
    float4 texcoord3 : TEXCOORD3;
    fixed4 color : COLOR;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct appdata_img
{
    float4 vertex : POSITION;
    half2 texcoord : TEXCOORD0;
    UNITY_VERTEX_INPUT_INSTANCE_ID
};

struct v2f_img
{
    float4 pos : SV_POSITION;
    half2 uv : TEXCOORD0;
    UNITY_VERTEX_OUTPUT_STEREO
};

#define TRANSFORM_TEX(tex, name) ((tex.xy) * name##_ST.xy + name##_ST.zw)
#define UNITY_PROJ_COORD(a) a

inline float4 UnityObjectToClipPos(float3 pos) { return mul(UNITY_MATRIX_VP, mul(unity_ObjectToWorld, float4(pos, 1.0))); }
inline float4 UnityObjectToClipPos(float4 pos) { return UnityObjectToClipPos(pos.xyz); }
inline float4 UnityWorldToClipPos(float3 pos) { return mul(UNITY_MATRIX_VP, float4(pos, 1.0)); }
inline float4 UnityViewToClipPos(float3 pos) { return mul(UNITY_MATRIX_P, float4(pos, 1.0)); }
inline float3 UnityObjectToViewPos(float3 pos) { return mul(UNITY_MATRIX_V, mul(unity_ObjectToWorld, float4(pos, 1.0))).xyz; }
inline float3 UnityObjectToViewPos(float4 pos) { return UnityObjectToViewPos(pos.xyz); }
inline float3 UnityWorldToViewPos(float3 pos) { return mul(UNITY_MATRIX_V, float4(pos, 1.0)).xyz; }
inline float3 UnityObjectToWorldDir(float3 dir) { return normalize(mul((float3x3)unity_ObjectToWorld, dir)); }
inline float3 UnityWorldToObjectDir(float3 dir) { return normalize(mul((float3x3)unity_WorldToObject, dir)); }
inline float3 UnityObjectToWorldNormal(float3 norm) { return normalize(mul(norm, (float3x3)unity_WorldToObject)); }

// Toward the camera, not normalized.
inline float3 UnityWorldSpaceViewDir(float3 worldPos) { return _WorldSpaceCameraPos - worldPos; }
inline float3 WorldSpaceViewDir(float4 localPos) { return UnityWorldSpaceViewDir(mul(unity_ObjectToWorld, localPos).xyz); }
inline float3 ObjSpaceViewDir(float4 v) { return mul(unity_WorldToObject, float4(_WorldSpaceCameraPos, 1.0)).xyz - v.xyz; }

v2f_img vert_img(appdata_img v)
{
    v2f_img o;
    o.pos = UnityObjectToClipPos(v.vertex);
    o.uv = v.texcoord;
    return o;
}

// Homogeneous screen position: xy / w = screen UV with (0,0) at the top-left (Kettle's textures).
inline float4 ComputeScreenPos(float4 pos)
{
    float4 o = pos * 0.5;
    o.xy = float2(o.x, -o.y) + o.w;
    o.zw = pos.zw;
    return o;
}
inline float4 ComputeGrabScreenPos(float4 pos) { return ComputeScreenPos(pos); }

// Snap a clip-space position to the pixel grid.
inline float4 UnityPixelSnap(float4 pos)
{
    float2 hpc = _ScreenParams.xy * 0.5;
    float2 pixel = round((pos.xy / pos.w) * hpc);
    pos.xy = pixel / hpc * pos.w;
    return pos;
}

// Tangent-space normal from a normal map: BC5/DXT5nm (xy in ag or rg) or plain RGB.
inline fixed3 UnpackNormalmapRGorAG(fixed4 packednormal)
{
    packednormal.x *= packednormal.w;
    fixed3 n;
    n.xy = packednormal.xy * 2 - 1;
    n.z = sqrt(1 - saturate(dot(n.xy, n.xy)));
    return n;
}
inline fixed3 UnpackNormal(fixed4 packednormal) { return UnpackNormalmapRGorAG(packednormal); }

inline bool IsGammaSpace()
{
#ifdef UNITY_COLORSPACE_GAMMA
    return true;
#else
    return false;
#endif
}

inline float GammaToLinearSpaceExact(float c)
{
    return c <= 0.04045 ? c / 12.92 : (c < 1.0 ? pow((c + 0.055) / 1.055, 2.4) : pow(c, 2.2));
}
inline half3 GammaToLinearSpace(half3 c) { return c * (c * (c * 0.305306011h + 0.682171111h) + 0.012522878h); }
inline half3 LinearToGammaSpace(half3 c) { c = max(c, 0); return max(1.055h * pow(c, 0.416666667h) - 0.055h, 0); }
#ifndef KETTLE_URP_CORE_INCLUDED
inline half Luminance(half3 rgb) { return dot(rgb, half3(0.2126729, 0.7151522, 0.0721750)); }
#endif

// Built-in fog for CG shaders (Kettle: same factor and colour as URP's).
#if defined(FOG_LINEAR) || defined(FOG_EXP) || defined(FOG_EXP2)
    #define UNITY_FOG_COORDS(idx) float fogCoord : TEXCOORD##idx;
    #define UNITY_TRANSFER_FOG(o, outpos) o.fogCoord = (outpos).z
    #define UNITY_APPLY_FOG_COLOR(coord, col, fogCol) col.rgb = lerp((fogCol).rgb, (col).rgb, kettle_CgFogVisibility(coord))
    #define UNITY_APPLY_FOG(coord, col) UNITY_APPLY_FOG_COLOR(coord, col, unity_FogColor)
    float kettle_CgFogVisibility(float clipZ)
    {
        float z = UNITY_Z_0_FAR_FROM_CLIPSPACE(clipZ);
    #if defined(FOG_LINEAR)
        return saturate(z * unity_FogParams.z + unity_FogParams.w);
    #elif defined(FOG_EXP)
        return saturate(exp2(-unity_FogParams.y * z));
    #else
        float f = unity_FogParams.x * z;
        return saturate(exp2(-f * f));
    #endif
    }
#else
    #define UNITY_FOG_COORDS(idx)
    #define UNITY_TRANSFER_FOG(o, outpos)
    #define UNITY_APPLY_FOG_COLOR(coord, col, fogCol)
    #define UNITY_APPLY_FOG(coord, col)
#endif

// Shadow-caster passes of built-in CG shaders: depth only, no bias.
#define V2F_SHADOW_CASTER float4 pos : SV_POSITION
#define TRANSFER_SHADOW_CASTER(o) o.pos = UnityObjectToClipPos(v.vertex);
#define TRANSFER_SHADOW_CASTER_NORMALOFFSET(o) o.pos = UnityObjectToClipPos(v.vertex);
#define SHADOW_CASTER_FRAGMENT(i) return 0;

#endif
