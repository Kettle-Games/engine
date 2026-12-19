namespace Kettle.Render;

/// <summary>A built-in mesh with a PBR metallic-roughness material (glTF's model). Colours are authored in sRGB.</summary>
public sealed class Shape : Behaviour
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

    [LiveOnly] public int meshIndex = -1;   // resolved by the renderer when mesh changes
    internal string resolved;
    internal object resolvedBy;
}

/// <summary>A model file (glTF .glb, cooked to .kmodel in builds) drawn with its own materials, tinted by
/// <see cref="color"/>. The path is relative to the project (Unity's MeshFilter and MeshRenderer for a whole model).</summary>
public sealed class Model : Behaviour
{
    public string model;
    public Color color = Color.white;
    public bool castShadows = true;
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
