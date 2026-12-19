using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Kettle.Render;

/// <summary>Unity's MotionVectorGenerationMode (kept: Kettle's TAA reprojects by depth alone).</summary>
public enum MotionVectorGenerationMode { Camera, Object, ForceNoMotion }

/// <summary>How <see cref="Graphics.RenderMesh"/> draws (Unity's RenderParams). The material's base colour,
/// metallic, smoothness and emission are drawn, then the property block's over them.</summary>
public struct RenderParams
{
    public Material material;
    public MaterialPropertyBlock matProps;
    /// <summary>Only this camera draws it (null: every camera).</summary>
    public Camera camera;
    /// <summary>The layer the cameras' culling masks see it on.</summary>
    public int layer;
    public uint renderingLayerMask;
    public ShadowCastingMode shadowCastingMode;
    public bool receiveShadows;
    public LightProbeUsage lightProbeUsage;
    public MotionVectorGenerationMode motionVectorMode;
    public int rendererPriority;
    /// <summary>Kept: Kettle culls by the mesh's own bounds.</summary>
    public Bounds worldBounds;

    public RenderParams(Material mat)
    {
        material = mat; matProps = null; camera = null; layer = 0; renderingLayerMask = 1;
        shadowCastingMode = ShadowCastingMode.Off; receiveShadows = false; lightProbeUsage = LightProbeUsage.Off;
        motionVectorMode = MotionVectorGenerationMode.Camera; rendererPriority = 0; worldBounds = default;
    }
}

/// <summary>
/// Unity's Graphics: meshes drawn for one frame without an object (grass, debris, instanced props). Calls made during
/// a frame are drawn by every render of that frame (each camera that may see them), then dropped when the next frame
/// starts. Instanced draws are drawn one by one (the renderer batches nothing yet); either way nothing allocates once
/// the queue has grown to the frame's size.
/// </summary>
public static class Graphics
{
    internal struct Command
    {
        public Mesh Mesh;
        public int SubMesh;
        public Matrix4x4 World;
        public Material Material;
        public MaterialPropertyBlock Properties;
        public Camera Camera;
        public int Layer;
        public bool Shadows;
    }

    static Command[] queue = new Command[64];
    static int count;
    static long frame = -1;
    static Runtime runtime;   // frames are counted per game

    internal static ReadOnlySpan<Command> Queued => frame == Time.frameCount && ReferenceEquals(runtime, Runtime.Current) ? queue.AsSpan(0, count) : default;

    /// <summary>Draws one sub-mesh this frame at <paramref name="objectToWorld"/>.</summary>
    public static void RenderMesh(in RenderParams rparams, Mesh mesh, int submeshIndex, Matrix4x4 objectToWorld, Matrix4x4? prevObjectToWorld = null)
    {
        if (mesh == null) return;
        Add(rparams, mesh, submeshIndex, objectToWorld);
    }

    /// <summary>Draws a sub-mesh once for each instance: <typeparamref name="T"/> is a Matrix4x4 or a struct whose
    /// first field is the instance's objectToWorld matrix, as in Unity.</summary>
    public static void RenderMeshInstanced<T>(in RenderParams rparams, Mesh mesh, int submeshIndex, T[] instanceData, int instanceCount = -1, int startInstance = 0) where T : unmanaged
        => RenderMeshInstanced(rparams, mesh, submeshIndex, (ReadOnlySpan<T>)instanceData, instanceCount, startInstance);

    public static void RenderMeshInstanced<T>(in RenderParams rparams, Mesh mesh, int submeshIndex, List<T> instanceData, int instanceCount = -1, int startInstance = 0) where T : unmanaged
        => RenderMeshInstanced(rparams, mesh, submeshIndex, (ReadOnlySpan<T>)CollectionsMarshal.AsSpan(instanceData), instanceCount, startInstance);

    static void RenderMeshInstanced<T>(in RenderParams rparams, Mesh mesh, int submeshIndex, ReadOnlySpan<T> instances, int instanceCount, int startInstance) where T : unmanaged
    {
        if (mesh == null || Unsafe.SizeOf<T>() < Unsafe.SizeOf<Matrix4x4>()) return;
        int start = Math.Clamp(startInstance, 0, instances.Length);
        int n = instanceCount < 0 ? instances.Length - start : Math.Min(instanceCount, instances.Length - start);
        for (int i = 0; i < n; i++)
        {
            ref readonly var item = ref instances[start + i];
            Add(rparams, mesh, submeshIndex, Unsafe.As<T, Matrix4x4>(ref Unsafe.AsRef(in item)));
        }
    }

    static void Add(in RenderParams p, Mesh mesh, int subMesh, in Matrix4x4 world)
    {
        if (frame != Time.frameCount || !ReferenceEquals(runtime, Runtime.Current)) { Array.Clear(queue, 0, count); count = 0; frame = Time.frameCount; runtime = Runtime.Current; }
        if (count == queue.Length) Array.Resize(ref queue, queue.Length * 2);
        queue[count++] = new Command
        {
            Mesh = mesh, SubMesh = subMesh, World = world, Material = p.material, Properties = p.matProps, Camera = p.camera,
            Layer = p.layer, Shadows = p.shadowCastingMode != ShadowCastingMode.Off,
        };
    }
}
