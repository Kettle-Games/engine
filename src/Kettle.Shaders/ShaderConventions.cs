namespace Kettle.Shaders
{
    /// <summary>The contract between compiled shaders and the renderer (see README.md).</summary>
    public static class ShaderConventions
    {
        // ---- vertex layout: one interleaved buffer in slot 0, SDL attribute location = TEXCOORD index
        public const int LocationUV0 = 0;       // float4
        public const int LocationUV1 = 1;       // float4
        public const int LocationUV2 = 2;       // float4
        public const int LocationUV3 = 3;       // float4
        public const int LocationPosition = 4;  // float3 (shader POSITION)
        public const int LocationNormal = 5;    // float3 (shader NORMAL)
        public const int LocationTangent = 6;   // float4 (shader TANGENT)
        public const int LocationColor = 7;     // float4 (shader COLOR)

        /// <summary>Per-instance stream (buffer slot 1, input rate instance) for INSTANCING_ON variants:
        /// locations 8..11 = object-to-world columns 0..3, i.e. a Unity Matrix4x4 copied as is
        /// (64 bytes per instance, m00 m10 m20 m30 m01 ...).</summary>
        public const int InstanceLocation0 = 8;
        public const int InstanceStride = 64;

        // ---- uniform buffers the includes declare (filled by name through reflection)
        /// <summary>Per camera (and per shadow cascade): matrices, time, screen, fog, main light, shadows, ambient SH.</summary>
        public const string FrameBuffer = "KettleFrame";
        /// <summary>Per draw: unity_ObjectToWorld, unity_WorldToObject, unity_WorldTransformParams, unity_LODFade, unity_RenderingLayer.</summary>
        public const string DrawBuffer = "UnityPerDraw";
        /// <summary>Per material: the shader's own CBUFFER_START(UnityPerMaterial).</summary>
        public const string MaterialBuffer = "UnityPerMaterial";
        /// <summary>Every loose uniform of the shader (material properties of CG shaders, Bards' globals).
        /// Fill each variable from the material if it has the property, else from the global values.
        /// Further groups (KettleGlobals1...) appear only when declaration order forces a split.</summary>
        public const string GlobalsBuffer = "KettleGlobals";

        /// <summary>The includes use reversed Z (UNITY_REVERSED_Z 1, near = 1, far = 0) and clip-space +Y
        /// up with textures stored top row first (UNITY_UV_STARTS_AT_TOP 1); no projection flip anywhere.</summary>
        public const bool ReversedZ = true;
    }
}
