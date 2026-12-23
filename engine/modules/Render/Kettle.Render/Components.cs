using System.Numerics;

namespace Kettle.Render;

/// <summary>Unity's ReflectionProbeUsage (kept: Kettle has no reflection probes).</summary>
public enum ReflectionProbeUsage { Off, BlendProbes, BlendProbesAndSkybox, Simple }

/// <summary>What Unity's Rendering namespace calls a renderer's shadow setting.</summary>
public enum ShadowCastingMode { Off, On, TwoSided, ShadowsOnly }

/// <summary>
/// What draws something (Unity's Renderer): the base of <see cref="Shape"/>, <see cref="Model"/> and
/// <see cref="MeshRenderer"/>. Its materials and property block are live only (made by scripts, never saved). A
/// renderer draws with its first material's values, then its property block's, over its own colour.
/// </summary>
public abstract class Renderer : Behaviour, ILocalBounds
{
    /// <summary>Its materials (Unity's saved name): saved as asset paths, e.g. a converted LineRenderer's.</summary>
    [SerializeField] internal Material[] m_Materials = [];   // internal, not private: reflection on a derived type finds it
    bool ownCopies;
    internal MaterialPropertyBlock block;

    /// <summary>Within the transparent queue (and among sprites and particles), lower orders draw first, under
    /// higher ones; distance sorts within an order.</summary>
    public int sortingOrder;
    /// <summary>Kept for scripts: Kettle has one sorting layer.</summary>
    public int sortingLayerID;
    public string sortingLayerName = "Default";
    /// <summary>Kept for scripts: Kettle lights everything from the sky and ground colours, not probes.</summary>
    public LightProbeUsage lightProbeUsage = LightProbeUsage.BlendProbes;
    public ReflectionProbeUsage reflectionProbeUsage = ReflectionProbeUsage.BlendProbes;

    internal long visibleFrame = long.MinValue;
    /// <summary>Not the level its <see cref="LODGroup"/> draws for the camera now.</summary>
    internal bool lodHidden;
    /// <summary>A LODGroup's cross-fade: 0 none; f (0..1) the fading-out level, keeping that share of its pixels;
    /// -f the fading-in level, keeping the rest.</summary>
    internal float lodFade;
    /// <summary>Whether a camera drew it (inside its view, on a layer it sees) this frame or the last.</summary>
    public bool isVisible => visibleFrame >= Time.frameCount - 1;

    /// <summary>Kept out of the picture while true, though enabled.</summary>
    public bool forceRenderingOff { get; set; }
    public bool receiveShadows { get; set; } = true;
    public ShadowCastingMode shadowCastingMode
    {
        get => CastsShadows ? ShadowCastingMode.On : ShadowCastingMode.Off;
        set => CastsShadows = value != ShadowCastingMode.Off;
    }
    internal abstract bool CastsShadows { get; set; }

    public Material sharedMaterial
    {
        get => m_Materials.Length > 0 ? m_Materials[0] : null;
        set { if (m_Materials.Length == 0) m_Materials = new Material[1]; m_Materials[0] = value; ownCopies = false; }
    }

    public Material[] sharedMaterials { get => (Material[])m_Materials.Clone(); set { m_Materials = value == null ? [] : (Material[])value.Clone(); ownCopies = false; } }

    /// <summary>This renderer's own copy of its first material, made the first time it is read (as in Unity).</summary>
    public Material material
    {
        get { OwnCopies(); return m_Materials.Length > 0 ? m_Materials[0] : null; }
        set => sharedMaterial = value;
    }

    public Material[] materials { get { OwnCopies(); return (Material[])m_Materials.Clone(); } set => sharedMaterials = value; }

    void OwnCopies()
    {
        if (ownCopies) return;
        ownCopies = true;
        if (m_Materials.Length == 0) m_Materials = [new Material(Shader.Find("Lit"))];
        for (int i = 0; i < m_Materials.Length; i++) if (m_Materials[i] != null) m_Materials[i] = new Material(m_Materials[i]) { name = m_Materials[i].name + " (Instance)" };
    }

    public void SetPropertyBlock(MaterialPropertyBlock properties)
    {
        if (properties == null || properties.isEmpty) { block = null; return; }
        (block ??= new MaterialPropertyBlock()).CopyFrom(properties);
    }
    public void SetPropertyBlock(MaterialPropertyBlock properties, int materialIndex) => SetPropertyBlock(properties);
    public void GetPropertyBlock(MaterialPropertyBlock properties) => properties.CopyFrom(block);
    public void GetPropertyBlock(MaterialPropertyBlock properties, int materialIndex) => GetPropertyBlock(properties);
    public bool HasPropertyBlock() => block != null;

    /// <summary>The box around what it draws, in world space.</summary>
    public Bounds bounds
    {
        get
        {
            var local = localBounds;
            var m = transform.localToWorldMatrix;
            var b = new Bounds(Vector3.Transform(local.center, m), Vector3.Zero);
            var e = local.extents;
            for (int i = 0; i < 8; i++)
                b.Encapsulate(Vector3.Transform(local.center + new Vector3((i & 1) != 0 ? e.X : -e.X, (i & 2) != 0 ? e.Y : -e.Y, (i & 4) != 0 ? e.Z : -e.Z), m));
            return b;
        }
    }

    /// <summary>The box around what it draws, in its object's space.</summary>
    public Bounds localBounds
    {
        get => localBoundsSet ? localBoundsOverride : OwnBounds;
        set { localBoundsOverride = value; localBoundsSet = true; }
    }
    Bounds localBoundsOverride;
    bool localBoundsSet;
    /// <summary>Lets the bounds follow what's drawn again after <see cref="localBounds"/> was set.</summary>
    public void ResetLocalBounds() => localBoundsSet = false;

    /// <summary>Core's <see cref="ILocalBounds"/> (the kernel and editor box an object by it): <see cref="localBounds"/>,
    /// false while there is nothing to draw (no mesh, sprite or line yet; bounds set by a script count).</summary>
    public bool TryLocalBounds(out Bounds local)
    {
        local = localBounds;
        return localBoundsSet || local.center != Vector3.Zero || local.size != Vector3.Zero;
    }

    /// <summary>The box around what it draws, from its mesh or shape.</summary>
    private protected virtual Bounds OwnBounds => default;

    /// <summary>The values to draw sub-mesh <paramref name="index"/> with: material, then property block.</summary>
    internal void Inputs(int index, ref Color color, ref Color emissive, ref float metallic, ref float roughness)
    {
        var m = index < m_Materials.Length ? m_Materials[index] : m_Materials.Length > 0 ? m_Materials[^1] : null;
        m?.Apply(ref color, ref emissive, ref metallic, ref roughness);
        block?.Apply(ref color, ref emissive, ref metallic, ref roughness);
    }

    internal bool HasInputs => m_Materials.Length > 0 || block != null;

    /// <summary>Whether sub-mesh <paramref name="index"/>'s material is drawn see-through (its queue).</summary>
    internal Material MaterialAt(int index) => index < m_Materials.Length ? m_Materials[index] : m_Materials.Length > 0 ? m_Materials[^1] : null;

    internal bool TransparentAt(int index)
    {
        var m = index < m_Materials.Length ? m_Materials[index] : m_Materials.Length > 0 ? m_Materials[^1] : null;
        return m != null && m.Transparent;
    }
}

/// <summary>Draws the <see cref="MeshFilter"/>'s mesh on its object, one material per sub-mesh (Unity's MeshRenderer).</summary>
public sealed class MeshRenderer : Renderer, IDrawsMeshes
{
    MeshFilter filter;
    bool casts = true;
    internal override bool CastsShadows { get => casts; set => casts = value; }

    private protected override Bounds OwnBounds => Filter()?.sharedMesh?.bounds ?? default;

    MeshFilter Filter()
    {
        if (filter == null || filter.isDestroyed || filter.entity != entity) filter = GetComponent<MeshFilter>();
        return filter;
    }

    void IDrawsMeshes.Draw(SceneRenderer renderer, in Matrix4x4 world)
    {
        var mesh = Filter()?.sharedMesh;
        if (mesh == null) return;
        var data = mesh.Data;
        var glow = SceneRenderer.GlowOf(this);   // Bards' muse glow, appended to its materials: drawn again over each sub-mesh
        for (int s = 0; s < data.SubMeshes.Count; s++)
        {
            if (glow != null) renderer.DrawGlow(data, s, world, glow);
            Color color = Color.white, emissive = Color.black;
            float metallic = 0, roughness = 0.5f;
            if (!SceneRenderer.IsGlow(MaterialAt(s))) Inputs(s, ref color, ref emissive, ref metallic, ref roughness);
            var tint = mesh.SubMeshColor(s);
            if (SceneRenderer.IsWater(MaterialAt(s))) { renderer.DrawWater(data, s, world, MaterialAt(s)); continue; }
            if (renderer.IsFoliageMaterial(MaterialAt(s))) { renderer.DrawFoliage(data, s, MaterialAt(s), new ReadOnlySpan<Matrix4x4>(in world), casts, default, color, tint); continue; }
            color = new Color(color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a * tint.a);
            renderer.DrawMesh(data, s, world, color, emissive, metallic, roughness, casts, TransparentAt(s));
        }
    }
}

/// <summary>A built-in mesh with a PBR metallic-roughness material (glTF's model). Colours are authored in sRGB.</summary>
public sealed class Shape : Renderer
{
    /// <summary>plane (1×1, facing up), cube (1), sphere (diameter 1), cylinder and capsule (height 2, radius 0.5),
    /// cone (height 1, radius 0.5). Centred on the object, as in Unity.</summary>
    [Choices("plane", "cube", "sphere", "cylinder", "capsule", "cone")] public string mesh = "cube";
    public Color color = Color.white;
    public float metallic = 0;
    public float roughness = 0.6f;
    public Color emissive = Color.black;
    /// <summary>Whether it darkens what is behind it from the sun.</summary>
    public bool castShadows = true;

    internal override bool CastsShadows { get => castShadows; set => castShadows = value; }
    private protected override Bounds OwnBounds => mesh switch
    {
        "plane" => new Bounds(Vector3.Zero, new Vector3(1, 0, 1)),
        "cylinder" or "capsule" => new Bounds(Vector3.Zero, new Vector3(1, 2, 1)),
        _ => new Bounds(Vector3.Zero, Vector3.One),
    };

    [LiveOnly] public int meshIndex = -1;   // resolved by the renderer when mesh changes
    internal string resolved;
    internal object resolvedBy;
}

/// <summary>A model file (glTF .glb, cooked to .kmodel in builds) drawn with its own materials, tinted by
/// <see cref="color"/>. The path is relative to the project (Unity's MeshFilter and MeshRenderer for a whole model).</summary>
public sealed class Model : Renderer
{
    public string model;
    public Color color = Color.white;
    public bool castShadows = true;
    internal override bool CastsShadows { get => castShadows; set => castShadows = value; }
    internal string resolved;
    internal object loaded, resolvedBy;
    internal int resolvedAt;   // the renderer's modelsForgotten when it resolved: a changed file's model is looked up again
    internal Bounds box;   // all its parts, in its own space: set by the renderer that loaded it
    /// <summary>The model's box once a renderer has drawn it, else none.</summary>
    private protected override Bounds OwnBounds => box;
}

public enum LightKind { Directional, Point, Spot }

public sealed class Light : Behaviour
{
    /// <summary>Kept for scripts: lights reach every layer.</summary>
    public int cullingMask = -1;
    public LightKind kind = LightKind.Point;
    public Color color = Color.white;
    public float intensity = 1;
    /// <summary>Point and spot lights: the distance where the light reaches zero.</summary>
    public float range = 10;
    /// <summary>Spot lights: the cone's full angle in degrees, where the light reaches zero.</summary>
    public float spotAngle = 30;
    /// <summary>Spot lights: the full angle in degrees inside which the light is at full strength.</summary>
    public float innerSpotAngle = 21.8f;
    /// <summary>The sun: whether it casts shadows, and how dark they are (0 to 1).</summary>
    [FormerlySerializedAs("shadows")] public bool castShadows = true;
    public float shadowStrength = 1;

    /// <summary>Unity's light kind; area lights (baked only in Unity) become point lights here.</summary>
    public LightType type
    {
        get => kind switch { LightKind.Directional => LightType.Directional, LightKind.Spot => LightType.Spot, _ => LightType.Point };
        set => kind = value switch { LightType.Directional => LightKind.Directional, LightType.Spot or LightType.Pyramid or LightType.Box => LightKind.Spot, _ => LightKind.Point };
    }

    /// <summary>Unity's shadow setting: Hard and Soft both cast (Kettle's filter softens every shadow alike).</summary>
    public LightShadows shadows
    {
        get => castShadows ? hardness : LightShadows.None;
        set { castShadows = value != LightShadows.None; if (castShadows) hardness = value; }
    }
    LightShadows hardness = LightShadows.Soft;
}

/// <summary>Unity's LightType (in Unity's order); Rectangle and Disc are Area and its disc form.</summary>
public enum LightType { Spot = 0, Directional = 1, Point = 2, Area = 3, Rectangle = 3, Disc = 4, Pyramid = 5, Box = 6, Tube = 7 }

/// <summary>Unity's LightShadows.</summary>
public enum LightShadows { None, Hard, Soft }

/// <summary>What a camera draws for (Unity's CameraType); Kettle's cameras are all Game cameras.</summary>
[Flags] public enum CameraType { Game = 1, SceneView = 2, Preview = 4, VR = 8, Reflection = 16 }

/// <summary>What a camera fills its picture with before drawing (Unity's CameraClearFlags). Kettle has no skybox
/// yet: Skybox and SolidColor both clear to <see cref="Camera.background"/>.</summary>
public enum CameraClearFlags { Skybox = 1, SolidColor = 2, Depth = 3, Nothing = 4 }

/// <summary>A view into the scene: left-handed, looking down its local +Z as Unity's do.</summary>
public sealed class Camera : Behaviour
{
    /// <summary>Vertical field of view in degrees.</summary>
    public float fov = 60;
    public float near = 0.1f;
    public float far = 1000;
    public Color background = new(0.56f, 0.72f, 0.91f);
    /// <summary>Lower depth draws first; the highest is the main camera.</summary>
    public int depth;
    /// <summary>The layers it sees: a renderer draws for it when its object's layer is in the mask.</summary>
    public int cullingMask = -1;
    /// <summary>Parallel projection, <see cref="orthographicSize"/> metres from the middle to the top.</summary>
    public bool orthographic;
    public float orthographicSize = 5;
    public CameraClearFlags clearFlags = CameraClearFlags.Skybox;
    /// <summary>Kept for scripts: Kettle draws in HDR and antialiases by its quality settings.</summary>
    public bool allowHDR = true, allowMSAA = true;
    /// <summary>Draws into this texture instead of the screen (live only: textures are made by scripts).</summary>
    [NonSerialized] public RenderTexture targetTexture;

    /// <summary>Cameras asked to draw into their target texture once (<see cref="Render"/>), switched on or not.</summary>
    internal static readonly List<Camera> requested = new();

    /// <summary>The renderer's way of drawing a camera into its target texture at once (set by the renderer drawing
    /// the screen; false when it can't now, inside its own frame).</summary>
    internal static Func<Camera, bool> drawNow;

    /// <summary>Draws this camera into its <see cref="targetTexture"/> once, even while switched off (a preview), as
    /// the scene stands now: during the call, as in Unity, so a script can pose a subject, draw it and put it away.
    /// Called while a frame is being drawn (a render callback), the picture is made with the next frame's instead.</summary>
    public void Render()
    {
        if (targetTexture == null) { Log.Warn($"{name}: Camera.Render without a target texture draws nothing"); return; }
        if (drawNow is { } now && now(this)) return;
        lock (requested) if (!requested.Contains(this)) requested.Add(this);
    }

    /// <summary>What it draws for: Game, or SceneView for the editor's view (the renderer's own camera there). Only game
    /// cameras are among <see cref="allCameras"/> and can be <see cref="main"/>, as in Unity.</summary>
    public CameraType cameraType
    {
        get => type;
        set { type = value; if (value != CameraType.Game) on.Remove(this); else if (isActiveAndEnabled && !on.Contains(this)) on.Add(this); }
    }
    CameraType type = CameraType.Game;
    /// <summary>Width over height of what it draws to: its target texture, else the screen.</summary>
    public float aspect => targetTexture is { height: > 0 } t ? (float)t.width / t.height : Screen.height > 0 ? (float)Screen.width / Screen.height : 16f / 9f;
    /// <summary>Its picture's size in pixels.</summary>
    public int pixelWidth => targetTexture?.width ?? Screen.width;
    public int pixelHeight => targetTexture?.height ?? Screen.height;

    UniversalAdditionalCameraData data;
    /// <summary>URP's settings on the same object (null: a base camera with no stack).</summary>
    internal UniversalAdditionalCameraData Data
    {
        get
        {
            if (data == null || data.isDestroyed || data.entity != entity) data = GetComponent<UniversalAdditionalCameraData>();
            return data;
        }
    }
    internal bool IsOverlay => Data is { renderType: CameraRenderType.Overlay };

    /// <summary>View to clip space for a picture <paramref name="aspect"/> wide (left-handed, depth 0 to 1).</summary>
    internal Matrix4x4 Projection(float aspect) => Projection(aspect, 0);

    /// <summary>As above, reframed from the shape the game framed it for (<paramref name="framedAspect"/>, 0 for none)
    /// to this one, keeping the area it sees: a tall picture sees higher and lower and less to the sides, a wide one
    /// the other way, both centred where the camera looks (a social preset's vertical or square cut).</summary>
    internal Matrix4x4 Projection(float aspect, float framedAspect)
    {
        if (!(framedAspect > 0) || aspect <= 0 || MathF.Abs(framedAspect - aspect) < 1e-4f)   // as framed: the camera's own lens
            return orthographic
                ? Matrix4x4.CreateOrthographicLeftHanded(2 * orthographicSize * aspect, 2 * orthographicSize, near, far)
                : Perspective(fov * MathF.PI / 180, aspect, near, far);
        float k = MathF.Sqrt(framedAspect / aspect);
        if (orthographic) return Matrix4x4.CreateOrthographicLeftHanded(2 * orthographicSize * k * aspect, 2 * orthographicSize * k, near, far);
        float tan = MathF.Tan(fov * MathF.PI / 360) * k;
        return Perspective(2 * MathF.Min(MathF.Atan(tan), 1.5f), aspect, near, far);
    }

    /// <summary>A lens as it was set, or the nearest one that can be drawn with: .NET's own throws for a field of view
    /// outside 0 to 180 degrees, a near plane at or behind the eye, or a far one before the near (a 0 typed into the
    /// inspector on the way to another number).</summary>
    internal static Matrix4x4 Perspective(float fov, float aspect, float near, float far)
    {
        if (!(near > 0) || !float.IsFinite(near)) near = 0.01f;
        if (!(far > near)) far = near + MathF.Max(0.01f, near * 0.01f);
        fov = !(fov > 0) ? 1e-3f : fov >= MathF.PI ? 179 * MathF.PI / 180 : fov;
        return Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(fov, aspect, near, far);
    }

    // the cameras switched on, in every running scene (for Camera.main and allCameras)
    static readonly List<Camera> on = new();
    protected override void OnEnable() { if (type == CameraType.Game && !on.Contains(this)) on.Add(this); }
    protected override void OnDisable() => on.Remove(this);

    /// <summary>The switched-on camera with the highest depth in the running game's scenes (what the renderer
    /// draws from); null if there's none.</summary>
    public static Camera main
    {
        get
        {
            Camera best = null;
            var r = Runtime.Current;
            for (int i = on.Count - 1; i >= 0; i--)
            {
                var c = on[i];
                if (c.entity == null || !c.scene.IsValid()) { on.RemoveAt(i); continue; }
                if (r != null && c.scene.runtime != r) continue;
                if (best == null || c.depth >= best.depth) best = c;
            }
            return best;
        }
    }
    public static int allCamerasCount { get { int n = 0; var r = Runtime.Current; foreach (var c in on) if (r == null || c.scene.runtime == r) n++; return n; } }
    public static Camera[] allCameras { get { var r = Runtime.Current; return on.Where(c => r == null || c.scene.runtime == r).ToArray(); } }
    public static int GetAllCameras(Camera[] into)
    {
        int n = 0; var r = Runtime.Current;
        foreach (var c in on) if ((r == null || c.scene.runtime == r) && n < into.Length) into[n++] = c;
        return n;
    }

    /// <summary>World to view space (the inverse of the camera's place, scale left out).</summary>
    public Matrix4x4 worldToCameraMatrix
    {
        get
        {
            Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(transform.rotation) * Matrix4x4.CreateTranslation(transform.position), out var v);
            return v;
        }
    }
    /// <summary>View to clip space, as Kettle draws it (left-handed, depth 0 to 1).</summary>
    public Matrix4x4 projectionMatrix => Projection(aspect);

    /// <summary>A world point on the screen in pixels from the bottom left, and its distance in front of the camera
    /// in z (negative behind it), as Unity's.</summary>
    public Vector3 WorldToScreenPoint(Vector3 world)
    {
        var view = Vector3.Transform(world, worldToCameraMatrix);
        var clip = Vector4.Transform(new Vector4(view, 1), projectionMatrix);
        float w = MathF.Abs(clip.W) < 1e-6f ? 1e-6f : clip.W;
        return new Vector3((clip.X / w * 0.5f + 0.5f) * Screen.width, (clip.Y / w * 0.5f + 0.5f) * Screen.height, view.Z);
    }
    /// <summary>A world point in 0–1 across the view from the bottom left, z its distance in front.</summary>
    public Vector3 WorldToViewportPoint(Vector3 world)
    {
        var p = WorldToScreenPoint(world);
        return new Vector3(Screen.width > 0 ? p.X / Screen.width : 0, Screen.height > 0 ? p.Y / Screen.height : 0, p.Z);
    }
}

/// <summary>Unity's GeometryUtility: a view's six frustum planes (left, right, bottom, top, near, far; normals
/// inward) and whether a box touches them.</summary>
public static class GeometryUtility
{
    public static Plane[] CalculateFrustumPlanes(Camera camera) { var p = new Plane[6]; CalculateFrustumPlanes(camera, p); return p; }
    public static void CalculateFrustumPlanes(Camera camera, Plane[] planes) => Planes(camera.worldToCameraMatrix * camera.projectionMatrix, planes, glDepth: false);
    /// <summary>From a world-to-clip matrix made with Unity's helpers (Matrix4x4.Perspective: depth −1 to 1).</summary>
    public static Plane[] CalculateFrustumPlanes(Matrix4x4 worldToProjection) { var p = new Plane[6]; CalculateFrustumPlanes(worldToProjection, p); return p; }
    public static void CalculateFrustumPlanes(Matrix4x4 worldToProjection, Plane[] planes) => Planes(worldToProjection, planes, glDepth: true);
    internal static void CalculateFrustumPlanes(in Matrix4x4 worldToProjection, Plane[] planes, bool glDepth) => Planes(worldToProjection, planes, glDepth);

    static void Planes(Matrix4x4 m, Plane[] planes, bool glDepth)
    {
        // row-vector matrices: clip = (p, 1) * m, so a clip coordinate is p against a column of m
        var c1 = new Vector4(m.M11, m.M21, m.M31, m.M41);
        var c2 = new Vector4(m.M12, m.M22, m.M32, m.M42);
        var c3 = new Vector4(m.M13, m.M23, m.M33, m.M43);
        var c4 = new Vector4(m.M14, m.M24, m.M34, m.M44);
        planes[0] = Make(c4 + c1); planes[1] = Make(c4 - c1);
        planes[2] = Make(c4 + c2); planes[3] = Make(c4 - c2);
        planes[4] = Make(glDepth ? c4 + c3 : c3); planes[5] = Make(c4 - c3);
    }

    static Plane Make(Vector4 v)
    {
        float l = new Vector3(v.X, v.Y, v.Z).Length();
        return l > 0 ? new Plane(v.X / l, v.Y / l, v.Z / l, v.W / l) : new Plane(0, 0, 0, v.W);
    }

    /// <summary>True if the box is inside the planes or crosses them (it may still be just outside a corner).</summary>
    public static bool TestPlanesAABB(Plane[] planes, Bounds bounds)
    {
        var e = bounds.extents;
        foreach (var p in planes)
        {
            float r = e.X * MathF.Abs(p.Normal.X) + e.Y * MathF.Abs(p.Normal.Y) + e.Z * MathF.Abs(p.Normal.Z);
            if (Vector3.Dot(p.Normal, bounds.center) + p.D + r < 0) return false;
        }
        return true;
    }
}

/// <summary>Registers the module's components with a runtime.</summary>
public static class RenderModule
{
    // a base class's saved private fields are kept ahead of time only if named here (trim-kept-fields)
    [System.Diagnostics.CodeAnalysis.DynamicDependency(System.Diagnostics.CodeAnalysis.DynamicallyAccessedMemberTypes.NonPublicFields, typeof(Renderer))]
    /// <summary>A Resources shader the converter names by the name it declares ("shader:Kettle/Rim Glow"):
    /// Resources.Load&lt;Shader&gt;("InspirationGlow").</summary>
    static object LoadShader(Runtime r, string path, Type type)
        => type == typeof(Shader) && path.StartsWith("shader:", StringComparison.Ordinal) ? Shader.Find(path[7..]) : null;

    public static void Register(ComponentTypes types)
    {
        Resources.BuiltinLoader ??= Builtin;
        lock (Runtime.AssetLoaders)
        {
            if (!Runtime.AssetLoaders.Contains(MaterialFile.Load)) Runtime.AssetLoaders.Add(MaterialFile.Load);
            if (!Runtime.AssetLoaders.Contains(MeshAsset.Load)) Runtime.AssetLoaders.Add(MeshAsset.Load);
            if (!Runtime.AssetLoaders.Contains(LoadShader)) Runtime.AssetLoaders.Add(LoadShader);
        }
        lock (Runtime.AssetReloaders)
        {
            // a material or mesh asset changed outside Kettle: read again into the same object
            if (!Runtime.AssetReloaders.Contains(MaterialFile.Reload)) Runtime.AssetReloaders.Add(MaterialFile.Reload);
            if (!Runtime.AssetReloaders.Contains(MeshAsset.Reload)) Runtime.AssetReloaders.Add(MeshAsset.Reload);
        }
        lock (Runtime.AssetPreparers)
        {
            if (!Runtime.AssetPreparers.Contains(MeshAsset.Prepare)) Runtime.AssetPreparers.Add(MeshAsset.Prepare);
            if (!Runtime.AssetPreparers.Contains(MaterialFile.Prepare)) Runtime.AssetPreparers.Add(MaterialFile.Prepare);
            Runtime.PreparedExtensions.Add(".kmodel");
            Runtime.PreparedExtensions.Add(".mat");
        }
        lock (Runtime.AssetTypes)
        {
            if (!Runtime.AssetTypes.Contains(typeof(Material))) Runtime.AssetTypes.Add(typeof(Material));   // fields of type Material name a path
            if (!Runtime.AssetTypes.Contains(typeof(Mesh))) Runtime.AssetTypes.Add(typeof(Mesh));   // and of type Mesh (a converted mesh asset)
        }
        types.Register<Shape>();
        types.Register<MeshFilter>();
        types.Register<MeshRenderer>();
        types.Register<River>();
        types.Register<Props>();
        types.Register<LineRenderer>();
        types.Register<TrailRenderer>();
        types.Register<ParticleSystem>();
        types.Register<ParticleSystemRenderer>();
        types.Register<Model>();
        types.Register<SkinnedMeshRenderer>();
        types.Register<SpriteRenderer>();
        types.Register<LODGroup>();
        types.Register<ColorCurves>();
        types.Register<Light>();
        types.Register<Camera>();
        types.Register<UniversalAdditionalCameraData>();
        types.Register<Volume>();
        types.Register<Tonemapping>();
        types.Register<ColorAdjustments>();
        types.Register<WhiteBalance>();
        types.Register<SplitToning>();
        types.Register<Bloom>();
        types.Register<Vignette>();
        types.Register<DepthOfField>();
        types.Register<Fog>();
    }

    static readonly Dictionary<string, Mesh> builtins = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Unity's built-in primitive meshes (Cube, Sphere, Capsule, Cylinder, Plane, Quad .fbx), at Unity's
    /// sizes; each name gives the same mesh every time.</summary>
    static object Builtin(string path, Type type)
    {
        if (!type.IsAssignableFrom(typeof(Mesh))) return null;
        lock (builtins)
        {
            if (builtins.TryGetValue(path, out var m)) return m;
            MeshData d = Path.GetFileNameWithoutExtension(path).ToLowerInvariant() switch
            {
                "cube" => MeshData.Cube(),
                "sphere" or "new-sphere" => MeshData.Sphere(),
                "capsule" or "new-capsule" => MeshData.Capsule(),
                "cylinder" or "new-cylinder" => MeshData.Cylinder(),
                "plane" or "new-plane" => MeshData.Plane(),
                "quad" => null,
                _ => null,
            };
            m = new Mesh { name = Path.GetFileNameWithoutExtension(path) };
            if (d != null)
            {
                float scale = m.name.Contains("plane", StringComparison.OrdinalIgnoreCase) ? 10 : 1;   // Unity's plane is 10 m
                m.vertices = d.Vertices.Select(v => v.Position * scale).ToArray();
                m.normals = d.Vertices.Select(v => v.Normal).ToArray();
                m.uv = d.Vertices.Select(v => v.UV).ToArray();
                m.triangles = d.Indices.Select(i => (int)i).ToArray();
            }
            else if (m.name.Equals("quad", StringComparison.OrdinalIgnoreCase))
            {
                // 1 m in the XY plane, facing -Z (towards a camera looking down +Z)
                m.vertices = [new(-0.5f, -0.5f, 0), new(0.5f, -0.5f, 0), new(-0.5f, 0.5f, 0), new(0.5f, 0.5f, 0)];
                m.normals = [-Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ, -Vector3.UnitZ];
                m.uv = [new(0, 0), new(1, 0), new(0, 1), new(1, 1)];
                m.triangles = [0, 3, 1, 3, 0, 2];
            }
            else { Log.Warn($"not yet: built-in resource {path}"); return null; }
            builtins[path] = m;
            return m;
        }
    }
}
