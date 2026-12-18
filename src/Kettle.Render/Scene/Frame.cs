using System;
using System.Collections.Generic;
using System.Numerics;
using Kettle.Shaders;

namespace Kettle.Render
{
    // Matrix convention in Kettle.Render: System.Numerics.Matrix4x4 holding Unity's Matrix4x4 bytes (column-major,
    // column vectors) — i.e. the same transform in Numerics' row-vector convention. So Unity A*B == Numerics B*A,
    // Vector3.Transform(p, M) == Unity M.MultiplyPoint(p), and the bytes upload to HLSL unchanged for mul(M, v).

    /// <summary>Engine-side material: a shader, its properties, keywords and pass switches.</summary>
    public sealed class MaterialData
    {
        public ShaderAsset Shader;
        public readonly PropertySheet Props = new PropertySheet();
        public readonly HashSet<string> Keywords = new HashSet<string>();
        public readonly HashSet<string> DisabledPasses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        public int RenderQueue = 2000;
        public int Version = -1;
        /// <summary>Bump when <see cref="Keywords"/> changes (program variants are looked up by keyword set, not by every property change).</summary>
        public int KeywordsVersion;
        public string Name;
        static int s_nextSortId;
        /// <summary>Groups draws of one material together inside a distance band (fewer state changes).</summary>
        public readonly int SortId = System.Threading.Interlocked.Increment(ref s_nextSortId) & 0xFFF;
        internal string keywordKey;
        internal int keywordKeyVersion = -2;
        public override string ToString() => Name ?? Shader?.Name;
    }

    public struct DrawItem
    {
        public GpuMesh Mesh;
        public int SubMesh;
        public MaterialData Material;
        public PropertySheet Block;           // MaterialPropertyBlock (may be null)
        public Matrix4x4 World;               // Unity localToWorld (see convention above)
        public Matrix4x4 WorldInverse;
        public Vector3 BoundsMin, BoundsMax;  // world AABB
        public bool CastShadows, ReceiveShadows, ShadowsOnly;
        public int Layer;
        public uint RenderingLayerMask;
        public int SortingOrder;
        // Instancing (Graphics.RenderMeshInstanced): matrices already in a GPU buffer
        public GpuBuffer InstanceBuffer;
        public int InstanceOffset, InstanceCount;
        /// <summary>The instance buffer holds every instance twice in a row (once per eye: instanced stereo reads instance
        /// SV_InstanceID, its eye SV_InstanceID &amp; 1); a draw for one view steps over the copies.</summary>
        public bool InstancesPerEye;
        public float LodFade;
        // Overlay draws only: scissor rectangle in target pixels (x, y from the top-left, w, h); w <= 0 = none
        public Vector4 Scissor;
        // Overlay draws only: stencil test/write (uGUI masks) and colour writes off (a mask's own graphic)
        public bool Stencil, NoColor;
        public CompareFunc StencilCompare;
        public StencilOp StencilPass;
        public byte StencilRef, StencilReadMask, StencilWriteMask;
    }

    public enum ClearMode : byte { Skybox, Color, DepthOnly, Nothing }

    /// <summary>One view to render: matrices in Unity's conventions (view looks down -Z, GL-style projection).</summary>
    public sealed class ViewSetup
    {
        public Matrix4x4 View, Projection;       // Unity worldToCamera / projectionMatrix (GL)
        public Vector3 Position, Forward;
        public float Near = 0.3f, Far = 1000f, FieldOfView = 60f;
        public bool Orthographic;
        public int CullingMask = -1;
        public ClearMode Clear = ClearMode.Skybox;
        public Vector4 ClearColor;
        public MaterialData Skybox;
        public int Width, Height;
        public bool Overlay;                     // URP overlay camera (renders on top, clears depth)
        public bool ReuseShadows;                // use the shadow map an earlier view of the same Render call drew (stereo eyes)
        public bool PostProcessing = true;
        public PostSettings Post = PostSettings.Default;
        public bool AlphaFromDepth;              // mixed reality: alpha 0 where nothing was drawn (the far plane), 1 elsewhere
        public object Tag;                       // the Unity Camera (for callbacks)
        public GpuTexture Target;                // null = the device backbuffer; else a colour render texture
    }

    /// <summary>A point or spot light (URP additional light).</summary>
    public struct PunctualLight
    {
        public Vector3 Position, Forward;
        public Vector4 Color;                    // linear colour × intensity
        public float Range;
        public bool Spot;
        public float SpotAngle, InnerSpotAngle;  // full cone angles, degrees
    }

    /// <summary>Main directional light, fog and ambient for a frame.</summary>
    public sealed class LightingSetup
    {
        public bool HasMainLight;
        public Vector3 MainLightDirection = new Vector3(0, -1, 0);   // direction the light travels
        public Vector4 MainLightColor = Vector4.One;
        public bool MainLightShadows = true;
        public float ShadowStrength = 1, ShadowDistance = 90, ShadowBias = 1, ShadowNormalBias = 1;
        public int ShadowCascades = 4, ShadowResolution = 4096;
        public Vector3 CascadeSplits = new Vector3(0.067f, 0.2f, 0.467f);
        public bool FogOn; public int FogMode = 3; public Vector4 FogColor; public float FogDensity, FogStart, FogEnd;
        public Vector4 AmbientSky = new Vector4(0.5f, 0.5f, 0.5f, 1), AmbientEquator = new Vector4(0.4f, 0.4f, 0.4f, 1), AmbientGround = new Vector4(0.3f, 0.3f, 0.3f, 1);
        public float AmbientIntensity = 1;
        public readonly List<PunctualLight> AdditionalLights = new List<PunctualLight>(16);
    }
}
