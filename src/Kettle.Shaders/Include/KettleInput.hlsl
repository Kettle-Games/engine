// Kettle: the engine-wide uniforms (per camera, per draw), the matrix macros and instancing.
// Shared by our URP Core.hlsl and our UnityShaderVariables.cginc. The renderer fills these
// buffers by name (see src/Kettle.Shaders/README.md). Matrices are uploaded exactly as Unity's
// Matrix4x4 stores them (column after column); HLSL's default column-major packing then gives
// the same matrix, and mul(M, v) works as in Unity.
#ifndef KETTLE_INPUT_INCLUDED
#define KETTLE_INPUT_INCLUDED

#ifndef CBUFFER_START
#define CBUFFER_START(name) cbuffer name {
#define CBUFFER_END };
#endif

// ---- per camera (also per shadow cascade while drawing shadow casters) ------------------
cbuffer KettleFrame
{
    float4x4 unity_MatrixV;          // world -> view (camera space, -Z forward as Unity)
    float4x4 unity_MatrixInvV;
    float4x4 unity_MatrixP;          // view -> clip: GPU projection, reversed Z, D3D clip (no Y flip)
    float4x4 unity_MatrixInvP;
    float4x4 unity_MatrixVP;         // P * V
    float4x4 unity_MatrixInvVP;
    float3 _WorldSpaceCameraPos;     // camera position (world)
    float kettle_ViewportX;          // the viewport's left edge in the target (pixels): 0 except for a single-view draw
                                     // into the right half of an instanced-stereo target (see GetNormalizedScreenSpaceUV)
    float4 _ProjectionParams;        // x = -1 (Unity's flipped-into-texture value, see README), y = near, z = far, w = 1/far
    float4 _ScreenParams;            // x = width, y = height (target pixels), z = 1 + 1/width, w = 1 + 1/height
    float4 _ScaledScreenParams;      // same as _ScreenParams (no render scale)
    float4 _ZBufferParams;           // reversed Z: x = -1 + far/near, y = 1, z = x/far, w = 1/far
    float4 unity_OrthoParams;        // x = ortho width/2, y = ortho height/2, z = 0, w = 1 if orthographic else 0
    float4 _Time;                    // (t/20, t, 2t, 3t), t = seconds
    float4 _SinTime;                 // sin(t/8), sin(t/4), sin(t/2), sin(t)
    float4 _CosTime;                 // cos of the same
    float4 unity_DeltaTime;          // dt, 1/dt, smoothDt, 1/smoothDt
    float4 unity_FogColor;           // RenderSettings.fogColor (linear)
    float4 unity_FogParams;          // x = density/sqrt(ln 2), y = density/ln 2, z = -1/(end-start), w = end/(end-start)
    float4 _MainLightPosition;       // xyz = direction TOWARD the sun (unit), w = 0
    float4 _MainLightColor;          // rgb = colour * intensity (linear)
    float4 _AdditionalLightsCount;   // x = number of additional lights used (0..8)
    float4 _AdditionalLightsPosition[8];          // xyz = position (w = 1), or direction toward the light (w = 0)
    float4 _AdditionalLightsColor[8];             // rgb = colour * intensity
    float4 _AdditionalLightsAttenuation[8];       // x = 1/range^2, y = 0, z/w = spot: 1/(cos inner - cos outer), -cos outer * z (0,1 for point lights)
    float4 _AdditionalLightsSpotDir[8];           // xyz = spot direction (toward the light's back), w = 0
    float4 unity_SHAr, unity_SHAg, unity_SHAb;    // ambient spherical harmonics, L0+L1 (Unity's layout)
    float4 unity_SHBr, unity_SHBg, unity_SHBb;    // L2 part
    float4 unity_SHC;                             // L2 last coefficient (rgb)
    float4 _GlossyEnvironmentColor;               // reflections stand-in colour
    float4x4 _MainLightWorldToShadow[5];          // world -> shadow-map UV/depth per cascade (UV top-left origin, reversed-Z depth); [4] unused
    float4 _CascadeShadowSplitSpheres0;           // xyz = centre, per cascade
    float4 _CascadeShadowSplitSpheres1;
    float4 _CascadeShadowSplitSpheres2;
    float4 _CascadeShadowSplitSpheres3;
    float4 _CascadeShadowSplitSphereRadii;        // the four radii SQUARED
    float4 _MainLightShadowParams;                // x = strength, y = soft (1/0), z, w = unused
    float4 _MainLightShadowmapSize;               // 1/width, 1/height, width, height (the whole atlas)
    float4 _ShadowBias;                           // shadow casters: x = depth bias, y = normal bias (URP signs: negative = away from the light / inward)
#if defined(UNITY_STEREO_INSTANCING_ENABLED)
    // instanced stereo: the per-eye camera values ([0] left, [1] right); the plain ones above hold the left eye's
    float4x4 kettle_StereoMatrixV[2];
    float4x4 kettle_StereoMatrixInvV[2];
    float4x4 kettle_StereoMatrixP[2];
    float4x4 kettle_StereoMatrixInvP[2];
    float4x4 kettle_StereoMatrixVP[2];
    float4x4 kettle_StereoMatrixInvVP[2];
    float4 kettle_StereoWorldSpaceCameraPos[2];   // xyz
#endif
};

// ---- per draw ----------------------------------------------------------------------------
cbuffer UnityPerDraw
{
    float4x4 unity_ObjectToWorld;
    float4x4 unity_WorldToObject;
    float4 unity_LODFade;              // x = fade 0..1
    float4 unity_WorldTransformParams; // w = -1 when the transform mirrors (odd negative scale), else 1
    float4 unity_RenderingLayer;       // x = rendering layer mask (as uint bits)
};

// The inverse of an affine matrix (rotation/scale/translation; last row 0 0 0 1).
float4x4 kettle_InverseAffine(float4x4 m)
{
    float3 c0 = m._m00_m10_m20, c1 = m._m01_m11_m21, c2 = m._m02_m12_m22;
    float3 r0 = cross(c1, c2), r1 = cross(c2, c0), r2 = cross(c0, c1);
    float invDet = 1.0 / dot(c0, r0);
    float3x3 inv = float3x3(r0, r1, r2) * invDet;
    float3 t = -mul(inv, m._m03_m13_m23);
    return float4x4(float4(inv[0], t.x), float4(inv[1], t.y), float4(inv[2], t.z), float4(0, 0, 0, 1));
}

// ---- instancing --------------------------------------------------------------------------
// INSTANCING_ON: the vertex shader takes the object-to-world matrix from the per-instance stream
// (TEXCOORD8..11 = its columns); the entry wrapper calls kettle_SetupInstanceMatrix first.
#if defined(INSTANCING_ON) && defined(SHADER_STAGE_VERTEX)
static float4x4 kettle_InstanceObjectToWorld;
static float4x4 kettle_InstanceWorldToObject;
void kettle_SetupInstanceMatrix(float4 c0, float4 c1, float4 c2, float4 c3)
{
    kettle_InstanceObjectToWorld = transpose(float4x4(c0, c1, c2, c3));
    kettle_InstanceWorldToObject = kettle_InverseAffine(kettle_InstanceObjectToWorld);
}
#define unity_ObjectToWorld kettle_InstanceObjectToWorld
#define unity_WorldToObject kettle_InstanceWorldToObject
#endif

#define UNITY_VERTEX_INPUT_INSTANCE_ID
#define UNITY_VERTEX_OUTPUT_STEREO
#define UNITY_SETUP_INSTANCE_ID(input)
#define UNITY_TRANSFER_INSTANCE_ID(input, output)
#define UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output)
#define UNITY_TRANSFER_VERTEX_OUTPUT_STEREO(input, output)
#define UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input)
#define UNITY_INSTANCING_BUFFER_START(name) cbuffer UnityInstancing_##name {
#define UNITY_INSTANCING_BUFFER_END(name) };
#define UNITY_DEFINE_INSTANCED_PROP(type, name) type name;
#define UNITY_ACCESS_INSTANCED_PROP(buffer, name) name
#define UNITY_GET_INSTANCE_ID(input) 0
#define UNITY_ACCESS_DOTS_INSTANCED_PROP_WITH_DEFAULT(type, name) name

// ---- instanced stereo (XR) ------------------------------------------------------------------
// UNITY_STEREO_INSTANCING_ENABLED (defined by the compiler for the renderer's stereo variants, the
// name Unity uses for its single-pass instanced keyword): one draw renders both eyes. The draw's
// instance count is doubled and the eye is SV_InstanceID & 1 (so instance k of a GPU-instanced draw
// is SV_InstanceID >> 1, its data duplicated per eye). The entry wrappers the binding rewrite adds
// set kettle_StereoEye before the shader's own functions run (vertex: from SV_InstanceID; fragment:
// from a flat varying the vertex wrapper writes), so everything below reads the eye's camera.
// Both eyes share one double-wide target (left | right): the vertex wrapper moves each eye into its
// half after the shader's vertex function (clip x' = x/2 -/+ w/2) and clips at the middle with
// SV_ClipDistance0, and the fragment wrapper moves SV_Position back by one eye width for the right
// eye, so the shader itself sees ordinary per-eye clip space, pixels and screen UVs. Only the camera
// textures (_CameraDepthTexture, _CameraOpaqueTexture) hold both eyes: KETTLE_STEREO_SCREEN_UV and
// KETTLE_STEREO_PIXEL take a per-eye UV or pixel to theirs.
#if defined(UNITY_STEREO_INSTANCING_ENABLED)
static uint kettle_StereoEye;
#define unity_StereoEyeIndex kettle_StereoEye
#define UNITY_STEREO_EYE_INDEX kettle_StereoEye
#define unity_MatrixV kettle_StereoMatrixV[kettle_StereoEye]
#define unity_MatrixInvV kettle_StereoMatrixInvV[kettle_StereoEye]
#define unity_MatrixP kettle_StereoMatrixP[kettle_StereoEye]
#define unity_MatrixInvP kettle_StereoMatrixInvP[kettle_StereoEye]
#define unity_MatrixVP kettle_StereoMatrixVP[kettle_StereoEye]
#define unity_MatrixInvVP kettle_StereoMatrixInvVP[kettle_StereoEye]
#define _WorldSpaceCameraPos (kettle_StereoWorldSpaceCameraPos[kettle_StereoEye].xyz)
// a per-eye screen UV (0..1 across one eye) → the UV in the double-wide camera textures, clamped to
// the eye's half like a clamp-to-edge sampler would at the eye's edges
#define KETTLE_STEREO_SCREEN_UV(uv) float2((clamp((uv).x, 0.5 / _ScreenParams.x, 1.0 - 0.5 / _ScreenParams.x) + kettle_StereoEye) * 0.5, (uv).y)
#define KETTLE_STEREO_PIXEL(p) ((p) + uint2(kettle_StereoEye * (uint)_ScreenParams.x, 0))
#else
#define UNITY_STEREO_EYE_INDEX 0
#define unity_StereoEyeIndex 0
#define KETTLE_STEREO_SCREEN_UV(uv) (uv)
#define KETTLE_STEREO_PIXEL(p) ((p) - uint2((uint)kettle_ViewportX, 0))
#endif

// ---- matrices ----------------------------------------------------------------------------
#define UNITY_MATRIX_M unity_ObjectToWorld
#define UNITY_MATRIX_I_M unity_WorldToObject
#define UNITY_MATRIX_V unity_MatrixV
#define UNITY_MATRIX_I_V unity_MatrixInvV
#define UNITY_MATRIX_P unity_MatrixP
#define UNITY_MATRIX_I_P unity_MatrixInvP
#define UNITY_MATRIX_VP unity_MatrixVP
#define UNITY_MATRIX_I_VP unity_MatrixInvVP
#define UNITY_MATRIX_MV mul(UNITY_MATRIX_V, UNITY_MATRIX_M)
#define UNITY_MATRIX_T_MV transpose(UNITY_MATRIX_MV)
#define UNITY_MATRIX_IT_MV transpose(mul(UNITY_MATRIX_I_M, UNITY_MATRIX_I_V))
#define UNITY_MATRIX_MVP mul(UNITY_MATRIX_VP, UNITY_MATRIX_M)
#define glstate_matrix_projection unity_MatrixP
#define unity_CameraProjection unity_MatrixP
#define unity_CameraInvProjection unity_MatrixInvP

// Distance from the near plane, 0..far, from a clip-space z (reversed Z, perspective).
#define UNITY_Z_0_FAR_FROM_CLIPSPACE(coord) max(((1.0 - (coord) / _ProjectionParams.y) * _ProjectionParams.z), 0)

#endif
