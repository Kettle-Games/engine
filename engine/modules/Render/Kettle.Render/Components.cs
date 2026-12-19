using System.Numerics;

namespace Kettle.Render;

/// <summary>What Unity's Rendering namespace calls a renderer's shadow setting.</summary>
public enum ShadowCastingMode { Off, On, TwoSided, ShadowsOnly }

/// <summary>
/// What draws something (Unity's Renderer): the base of <see cref="Shape"/>, <see cref="Model"/> and
/// <see cref="MeshRenderer"/>. Its materials and property block are live only (made by scripts, never saved). A
/// renderer draws with its first material's values, then its property block's, over its own colour.
/// </summary>
public abstract class Renderer : Behaviour
{
    Material[] shared = [];
    bool ownCopies;
    internal MaterialPropertyBlock block;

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
        get => shared.Length > 0 ? shared[0] : null;
        set { if (shared.Length == 0) shared = new Material[1]; shared[0] = value; ownCopies = false; }
    }

    public Material[] sharedMaterials { get => (Material[])shared.Clone(); set { shared = value == null ? [] : (Material[])value.Clone(); ownCopies = false; } }

    /// <summary>This renderer's own copy of its first material, made the first time it is read (as in Unity).</summary>
    public Material material
    {
        get { OwnCopies(); return shared.Length > 0 ? shared[0] : null; }
        set => sharedMaterial = value;
    }

    public Material[] materials { get { OwnCopies(); return (Material[])shared.Clone(); } set => sharedMaterials = value; }

    void OwnCopies()
    {
        if (ownCopies) return;
        ownCopies = true;
        if (shared.Length == 0) shared = [new Material(Shader.Find("Lit"))];
        for (int i = 0; i < shared.Length; i++) if (shared[i] != null) shared[i] = new Material(shared[i]) { name = shared[i].name + " (Instance)" };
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
    public virtual Bounds localBounds => default;

    /// <summary>The values to draw sub-mesh <paramref name="index"/> with: material, then property block.</summary>
    internal void Inputs(int index, ref Color color, ref Color emissive, ref float metallic, ref float roughness)
    {
        var m = index < shared.Length ? shared[index] : shared.Length > 0 ? shared[^1] : null;
        m?.Apply(ref color, ref emissive, ref metallic, ref roughness);
        block?.Apply(ref color, ref emissive, ref metallic, ref roughness);
    }

    internal bool HasInputs => shared.Length > 0 || block != null;
}

/// <summary>Draws the <see cref="MeshFilter"/>'s mesh on its object, one material per sub-mesh (Unity's MeshRenderer).</summary>
public sealed class MeshRenderer : Renderer, IDrawsMeshes
{
    MeshFilter filter;
    bool casts = true;
    internal override bool CastsShadows { get => casts; set => casts = value; }

    public override Bounds localBounds => Filter()?.sharedMesh?.bounds ?? default;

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
        for (int s = 0; s < data.SubMeshes.Count; s++)
        {
            Color color = Color.white, emissive = Color.black;
            float metallic = 0, roughness = 0.5f;
            Inputs(s, ref color, ref emissive, ref metallic, ref roughness);
            var tint = mesh.SubMeshColor(s);
            color = new Color(color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a * tint.a);
            renderer.DrawMesh(data, s, world, color, emissive, metallic, roughness, casts);
        }
    }
}

/// <summary>A built-in mesh with a PBR metallic-roughness material (glTF's model). Colours are authored in sRGB.</summary>
public sealed class Shape : Renderer
{
    /// <summary>plane (1×1, facing up), cube (1), sphere (diameter 1), cylinder and capsule (height 2, radius 0.5),
    /// cone (height 1, radius 0.5). Centred on the object, as in Unity.</summary>
    public string mesh = "cube";
    public Color color = Color.white;
    public float metallic = 0;
    public float roughness = 0.6f;
    public Color emissive = Color.black;
    /// <summary>Whether it darkens what is behind it from the sun.</summary>
    public bool castShadows = true;

    internal override bool CastsShadows { get => castShadows; set => castShadows = value; }
    public override Bounds localBounds => mesh switch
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
}

public enum LightKind { Directional, Point, Spot }

public sealed class Light : Behaviour
{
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
    public bool shadows = true;
    public float shadowStrength = 1;
}

public sealed class Camera : Behaviour
{
    /// <summary>Vertical field of view in degrees.</summary>
    public float fov = 60;
    public float near = 0.1f;
    public float far = 1000;
    public Color background = new(0.56f, 0.72f, 0.91f);
    /// <summary>Lower depth draws first; the highest is the main camera.</summary>
    public int depth;
}

/// <summary>Registers the module's components with a runtime.</summary>
public static class RenderModule
{
    public static void Register(ComponentTypes types)
    {
        types.Register<Shape>();
        types.Register<MeshFilter>();
        types.Register<MeshRenderer>();
        types.Register<Model>();
        types.Register<Light>();
        types.Register<Camera>();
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
}
