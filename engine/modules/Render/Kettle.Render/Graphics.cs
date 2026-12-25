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
        public int First, Count;   // its matrices in Worlds (and tints in Tints when HasTints)
        public bool HasTints;
        public Material Material;
        public MaterialPropertyBlock Properties;
        public Camera Camera;
        public int Layer;
        public bool Shadows;
        public Vector4 DrawFade;   // the block's _DrawFade when the call was made (ScatterField changes it between calls)
    }

    static Command[] queue = new Command[64];
    static int count;
    static Matrix4x4[] worlds = new Matrix4x4[256];
    static Vector4[] tints = new Vector4[256];
    static int worldCount;
    static readonly int BaseColorId = Shader.PropertyToID("_BaseColor"), ColorId = Shader.PropertyToID("_Color"),
        DrawFadeId = Shader.PropertyToID("_DrawFade");
    static long frame = -1;
    static Runtime runtime;   // frames are counted per game

    internal static ReadOnlySpan<Command> Queued => frame == Time.frameCount && ReferenceEquals(runtime, Runtime.Current) ? queue.AsSpan(0, count) : default;
    internal static ReadOnlySpan<Matrix4x4> Worlds(in Command c) => worlds.AsSpan(c.First, c.Count);
    internal static ReadOnlySpan<Vector4> Tints(in Command c) => c.HasTints ? tints.AsSpan(c.First, c.Count) : default;

    /// <summary>Draws one sub-mesh this frame at <paramref name="objectToWorld"/>.</summary>
    public static void RenderMesh(in RenderParams rparams, Mesh mesh, int submeshIndex, Matrix4x4 objectToWorld, Matrix4x4? prevObjectToWorld = null)
    {
        if (mesh == null) return;
        ref var c = ref Add(rparams, mesh, submeshIndex, 1);
        worlds[c.First] = objectToWorld;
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
        if (n <= 0) return;
        ref var c = ref Add(rparams, mesh, submeshIndex, n);
        for (int i = 0; i < n; i++)
        {
            ref readonly var item = ref instances[start + i];
            worlds[c.First + i] = Unsafe.As<T, Matrix4x4>(ref Unsafe.AsRef(in item));
        }
        // a per-instance colour array in the property block (Unity's instanced _BaseColor / _Color): taken now, as
        // Unity takes it, since the block may be changed for the next call
        var p = rparams.matProps;
        if (p != null && (p.arrays.TryGetValue(BaseColorId, out var a) || p.arrays.TryGetValue(ColorId, out a)) && a is Vector4[] colours)
        {
            c.HasTints = true;
            for (int i = 0; i < n; i++) tints[c.First + i] = start + i < colours.Length ? colours[start + i] : Vector4.One;
        }
    }

    // ---- Blit: a material Kettle can run into a render texture (Bards' ground fog's motion); others not yet ----

    internal struct BlitCommand
    {
        public Texture Source;
        public RenderTexture Dest;
        public Material Material;
        public SceneRenderer.SimUniforms Values;   // the material's values when it was asked for (a reset, that step's dt)
    }

    static BlitCommand[] blitQueue = new BlitCommand[4];
    static int blitCount;
    // the game's scripts let go (its runtime disposed): its queued blits, and their materials, go too
    static Graphics() => ScriptHandlers.Owner(_ =>
    {
        BlitsRan(); blitRuntime.SetTarget(null);
        Array.Clear(queue); count = 0; worldCount = 0; frame = -1; runtime = null;   // and its queued draws: their cameras, materials
    });
    static readonly WeakReference<Runtime> blitRuntime = new(null);   // weak: a finished game's runtime (its scenes, its scripts) isn't kept by a blit

    /// <summary>The blits asked for since the screen's renderer last ran them, in order: it runs them before it draws
    /// (scripts blit in Update, which may come before or after a frame's drawing).</summary>
    internal static ReadOnlySpan<BlitCommand> Blits
    {
        get
        {
            if (BlitRuntimeIsCurrent()) return blitQueue.AsSpan(0, blitCount);
            if (blitCount > 0) BlitsRan();   // a runtime that's gone: its materials and textures let go
            return default;
        }
    }

    static bool BlitRuntimeIsCurrent() => blitRuntime.TryGetTarget(out var r) && r != null && ReferenceEquals(r, Runtime.Current);

    /// <summary>The blits waiting for the screen's renderer (for checks and tools).</summary>
    public static int BlitsQueued => Blits.Length;

    internal static void BlitsRan() { Array.Clear(blitQueue, 0, blitCount); blitCount = 0; }

    /// <summary>The shaders a blit can run in Kettle.</summary>
    internal static bool RunsBlit(Material m) => m?.shader?.name == SceneRenderer.GroundFogSimShader;

    static bool blitWarned;
    static void BlitNotYet()
    {
        if (blitWarned) return;
        blitWarned = true;
        Log.Info("not yet: Graphics.Blit (Unity shaders can't run here; the destination keeps what its camera drew)");
    }

    public static void Blit(Texture source, RenderTexture dest) => BlitNotYet();
    public static void Blit(Texture source, RenderTexture dest, Material mat, int pass = -1)
    {
        if (dest == null || !RunsBlit(mat)) { BlitNotYet(); return; }
        if (!BlitRuntimeIsCurrent()) { BlitsRan(); blitRuntime.SetTarget(Runtime.Current); }
        // nothing drawing them (no screen, or a long load): the latest only, up to a few frames' worth; a reset in a
        // step let go is kept by the next (the fog's first step fills its window, which nothing else does)
        if (blitCount == 64)
        {
            bool reset = SceneRenderer.SimResets(blitQueue[0].Values);
            Array.Copy(blitQueue, 1, blitQueue, 0, blitCount - 1);
            blitCount--;
            if (reset) SceneRenderer.SimReset(ref blitQueue[0].Values);
        }
        if (blitCount == blitQueue.Length) Array.Resize(ref blitQueue, blitCount * 2);
        ref var b = ref blitQueue[blitCount++];
        b.Source = source; b.Dest = dest; b.Material = mat;
        // its values now: the step may run frames later (headless, or a frame that didn't draw), when the script has
        // moved on (Bards' fog sets its reset for the first step only)
        SceneRenderer.SimValues(mat, ref b.Values);
    }
    public static void Blit(Texture source, Material mat, int pass = -1) => BlitNotYet();
    public static void Blit(Texture source, RenderTexture dest, Vector2 scale, Vector2 offset) => BlitNotYet();

    static ref Command Add(in RenderParams p, Mesh mesh, int subMesh, int instances)
    {
        if (frame != Time.frameCount || !ReferenceEquals(runtime, Runtime.Current)) { Array.Clear(queue, 0, count); count = 0; worldCount = 0; frame = Time.frameCount; runtime = Runtime.Current; }
        if (count == queue.Length) Array.Resize(ref queue, queue.Length * 2);
        if (worldCount + instances > worlds.Length)
        {
            int size = Math.Max(worlds.Length * 2, worldCount + instances);
            Array.Resize(ref worlds, size); Array.Resize(ref tints, size);
        }
        ref var c = ref queue[count++];
        c = new Command
        {
            Mesh = mesh, SubMesh = subMesh, First = worldCount, Count = instances, Material = p.material, Properties = p.matProps,
            Camera = p.camera, Layer = p.layer, Shadows = p.shadowCastingMode != ShadowCastingMode.Off,
        };
        if (p.matProps != null && p.matProps.values.TryGetValue(DrawFadeId, out var fade)) c.DrawFade = fade;
        worldCount += instances;
        return ref c;
    }
}

