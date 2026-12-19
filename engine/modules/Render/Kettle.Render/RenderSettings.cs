using System.Runtime.CompilerServices;

namespace Kettle.Render;

/// <summary>Where a scene's ambient light comes from (Unity's AmbientMode).</summary>
public enum AmbientMode { Skybox = 0, Trilight = 1, Flat = 3, Custom = 4 }

/// <summary>A scene's lighting settings set by scripts (what Unity keeps per scene as RenderSettings).</summary>
public sealed class SceneLighting
{
    public Light sun;
    public Material skybox;
    public AmbientMode ambientMode = AmbientMode.Skybox;
    public Color ambientSkyColor = new(0.21f, 0.23f, 0.26f), ambientEquatorColor = new(0.11f, 0.13f, 0.13f), ambientGroundColor = new(0.05f, 0.04f, 0.04f);
    public float ambientIntensity = 1;
    /// <summary>Null until a script sets it: then it decides over the scene's fog volumes.</summary>
    public bool? fog;
    public FogMode fogMode = FogMode.ExponentialSquared;
    public Color fogColor = new(0.5f, 0.5f, 0.5f);
    public float fogDensity = 0.01f, fogStartDistance = 0, fogEndDistance = 300;

    static readonly ConditionalWeakTable<LiveScene, SceneLighting> scenes = new();

    /// <summary>The settings of <paramref name="scene"/> (made on first use).</summary>
    public static SceneLighting Of(LiveScene scene) => scenes.GetValue(scene, _ => new SceneLighting());

    /// <summary>The settings if a script has set any, else null (no allocation).</summary>
    internal static SceneLighting Find(LiveScene scene) => scenes.TryGetValue(scene, out var l) ? l : null;
}

/// <summary>Unity's RenderSettings: the active scene's ambient light and fog. The renderer uses the ambient colours
/// (Trilight's sky and ground, or Flat's one colour) and, once a script has set <see cref="fog"/>, this fog over the
/// fog volumes'. <see cref="skybox"/> and <see cref="sun"/> are kept: the sky is the camera's clear colour and the sun
/// is the first directional light.</summary>
public static class RenderSettings
{
    static SceneLighting S => SceneLighting.Of(SceneManager.GetActiveScene() ?? throw new InvalidOperationException("RenderSettings: no scene is loaded"));

    public static Light sun { get => S.sun; set => S.sun = value; }
    public static Material skybox { get => S.skybox; set => S.skybox = value; }
    public static AmbientMode ambientMode { get => S.ambientMode; set => S.ambientMode = value; }
    public static Color ambientSkyColor { get => S.ambientSkyColor; set => S.ambientSkyColor = value; }
    public static Color ambientEquatorColor { get => S.ambientEquatorColor; set => S.ambientEquatorColor = value; }
    public static Color ambientGroundColor { get => S.ambientGroundColor; set => S.ambientGroundColor = value; }
    /// <summary>Flat ambient: the one colour (Unity's alias of ambientSkyColor).</summary>
    public static Color ambientLight { get => S.ambientSkyColor; set => S.ambientSkyColor = value; }
    public static float ambientIntensity { get => S.ambientIntensity; set => S.ambientIntensity = value; }
    public static bool fog { get => S.fog ?? false; set => S.fog = value; }
    public static FogMode fogMode { get => S.fogMode; set => S.fogMode = value; }
    public static Color fogColor { get => S.fogColor; set => S.fogColor = value; }
    public static float fogDensity { get => S.fogDensity; set => S.fogDensity = value; }
    public static float fogStartDistance { get => S.fogStartDistance; set => S.fogStartDistance = value; }
    public static float fogEndDistance { get => S.fogEndDistance; set => S.fogEndDistance = value; }
}
