using System.Numerics;

namespace Kettle.Render;

/// <summary>
/// Where post-processing settings apply, as in Unity's Volume: global (everywhere) or a box round the object
/// (<see cref="size"/>, scaled by the transform), fading in over <see cref="blendDistance"/> outside it. The effects
/// are the components beside it (<see cref="Bloom"/>, <see cref="ColorAdjustments"/>, ...); each one present
/// overrides all of its settings. Volumes blend in order of <see cref="priority"/>, lowest first, by their weight.
/// </summary>
public sealed class Volume : Behaviour
{
    public bool isGlobal = true;
    public float priority;
    public float weight = 1;
    public float blendDistance;
    /// <summary>A local volume's box, centred on the object.</summary>
    public Vector3 size = new(10, 10, 10);
}

public enum TonemappingMode { None, Neutral, ACES }

/// <summary>HDR to the screen's range. With no volume, ACES.</summary>
public sealed class Tonemapping : Behaviour
{
    public TonemappingMode mode = TonemappingMode.ACES;
}

/// <summary>URP's colour adjustments: exposure in stops, contrast and saturation from -100 to 100, a colour filter
/// (sRGB, multiplied) and a hue shift in degrees.</summary>
public sealed class ColorAdjustments : Behaviour
{
    public float postExposure;
    public float contrast;
    public Color colorFilter = Color.white;
    public float hueShift;
    public float saturation;
}

/// <summary>Colour temperature and tint, each -100 to 100 (warmer and more magenta upwards).</summary>
public sealed class WhiteBalance : Behaviour
{
    public float temperature;
    public float tint;
}

/// <summary>Tints shadows and highlights (grey: none); balance (-100 to 100) moves where one becomes the other.</summary>
public sealed class SplitToning : Behaviour
{
    public Color shadows = new(0.5f, 0.5f, 0.5f);
    public Color highlights = new(0.5f, 0.5f, 0.5f);
    public float balance;
}

/// <summary>Light above <see cref="threshold"/> spreading round bright things.</summary>
public sealed class Bloom : Behaviour
{
    public float threshold = 0.9f;
    public float intensity;
    /// <summary>0 to 1: how far it spreads.</summary>
    public float scatter = 0.7f;
    public Color tint = Color.white;
}

/// <summary>Darkens (or tints) the picture's edges.</summary>
public sealed class Vignette : Behaviour
{
    public Color color = Color.black;
    public Vector2 center = new(0.5f, 0.5f);
    public float intensity;
    public float smoothness = 0.2f;
}

public enum DepthOfFieldMode { Off, Gaussian }

/// <summary>Blurs what is far away (Unity's Gaussian mode): sharp up to <see cref="gaussianStart"/>, fully blurred
/// from <see cref="gaussianEnd"/> (metres), by up to <see cref="gaussianMaxRadius"/> (0.5 to 1.5).</summary>
public sealed class DepthOfField : Behaviour
{
    public DepthOfFieldMode mode = DepthOfFieldMode.Off;
    public float gaussianStart = 10;
    public float gaussianEnd = 30;
    public float gaussianMaxRadius = 1;
}

public enum FogMode { Linear = 1, Exponential, ExponentialSquared }

/// <summary>Distance fog (Unity's RenderSettings fog, as a volume effect): linear between start and end, or
/// exponential by density. Colour is sRGB.</summary>
public sealed class Fog : Behaviour
{
    public FogMode mode = FogMode.Linear;
    public Color color = new(0.76f, 0.83f, 0.9f);
    public float start = 0;
    public float end = 300;
    public float density = 0.01f;
}

/// <summary>Every post-processing setting after blending the volumes at the camera. Defaults change nothing but
/// tonemap with ACES.</summary>
public struct PostSettings
{
    public TonemappingMode Tonemapping;
    public float PostExposure, Contrast, HueShift, Saturation;
    public Vector3 ColorFilter;              // linear
    public float Temperature, Tint;
    public Vector3 SplitShadows, SplitHighlights;   // sRGB, 0.5 neutral
    public float SplitBalance;
    public float BloomThreshold, BloomIntensity, BloomScatter;
    public Vector3 BloomTint;                // linear
    public Vector3 VignetteColor;            // linear
    public Vector2 VignetteCenter;
    public float VignetteIntensity, VignetteSmoothness;
    public DepthOfFieldMode DepthOfField;
    public float DofStart, DofEnd, DofRadius;
    public FogMode Fog;                      // 0: none
    public Vector3 FogColor;                 // linear
    public float FogStart, FogEnd, FogDensity, FogAmount;

    public static PostSettings Default => new()
    {
        Tonemapping = TonemappingMode.ACES, ColorFilter = Vector3.One,
        SplitShadows = new(0.5f), SplitHighlights = new(0.5f),
        BloomThreshold = 0.9f, BloomScatter = 0.7f, BloomTint = Vector3.One,
        VignetteCenter = new(0.5f, 0.5f), VignetteSmoothness = 0.2f,
        DofStart = 10, DofEnd = 30, DofRadius = 1,
        FogEnd = 300, FogDensity = 0.01f, FogColor = new(0.55f, 0.66f, 0.78f),
    };

    /// <summary>Whether bloom, depth of field and split toning do anything (their passes or shader work).</summary>
    public readonly bool BloomOn => BloomIntensity > 1e-4f;
    public readonly bool DofOn => DepthOfField == Kettle.Render.DepthOfFieldMode.Gaussian && DofRadius > 1e-3f;
    public readonly bool SplitOn => Vector3.DistanceSquared(SplitShadows, new(0.5f)) + Vector3.DistanceSquared(SplitHighlights, new(0.5f)) > 1e-6f;
}

/// <summary>Blends volumes into <see cref="PostSettings"/> for one camera position. No allocation.</summary>
public static class VolumeStack
{
    /// <summary>How much a volume counts at <paramref name="eye"/>: its weight inside its box (or anywhere, if
    /// global), fading to 0 at blendDistance outside.</summary>
    public static float Influence(Volume v, in Matrix4x4 world, Vector3 eye)
    {
        float w = Math.Clamp(v.weight, 0, 1);
        if (v.isGlobal) return w;
        // the eye in the box's own space, measured in world units
        if (!Matrix4x4.Invert(world, out var inv)) return 0;
        var local = Vector3.Transform(eye, inv);
        var scale = new Vector3(new Vector3(world.M11, world.M12, world.M13).Length(), new Vector3(world.M21, world.M22, world.M23).Length(), new Vector3(world.M31, world.M32, world.M33).Length());
        var outside = Vector3.Max(Vector3.Abs(local) - v.size * 0.5f, Vector3.Zero) * scale;
        float d = outside.Length();
        if (d <= 0) return w;
        if (v.blendDistance <= 0 || d >= v.blendDistance) return 0;
        return w * (1 - d / v.blendDistance);
    }

    /// <summary>Blends <paramref name="count"/> volumes (and their objects' world matrices) at <paramref name="eye"/>,
    /// lowest priority first. Sorts the arrays in place.</summary>
    public static PostSettings Blend(Volume[] volumes, Matrix4x4[] worlds, int count, Vector3 eye)
    {
        // insertion sort: a handful of volumes, stable, no allocation
        for (int i = 1; i < count; i++)
        {
            var v = volumes[i]; var m = worlds[i];
            int j = i - 1;
            while (j >= 0 && volumes[j].priority > v.priority) { volumes[j + 1] = volumes[j]; worlds[j + 1] = worlds[j]; j--; }
            volumes[j + 1] = v; worlds[j + 1] = m;
        }
        var s = PostSettings.Default;
        for (int i = 0; i < count; i++) Apply(ref s, volumes[i], Influence(volumes[i], worlds[i], eye));
        return s;
    }

    /// <summary>Folds one volume's effects into <paramref name="s"/> by <paramref name="w"/> (0 to 1).</summary>
    public static void Apply(ref PostSettings s, Volume v, float w)
    {
        if (w <= 0) return;
        var cs = v.entity.components;
        for (int i = 0; i < cs.Count; i++)
        {
            var c = cs[i];
            if (c.isDestroyed || !c.enabled) continue;
            switch (c)
            {
                case Tonemapping t: s.Tonemapping = t.mode; break;
                case ColorAdjustments a:
                    s.PostExposure = L(s.PostExposure, a.postExposure, w);
                    s.Contrast = L(s.Contrast, a.contrast, w);
                    s.HueShift = L(s.HueShift, a.hueShift, w);
                    s.Saturation = L(s.Saturation, a.saturation, w);
                    s.ColorFilter = Vector3.Lerp(s.ColorFilter, Linear(a.colorFilter), w);
                    break;
                case WhiteBalance b:
                    s.Temperature = L(s.Temperature, b.temperature, w);
                    s.Tint = L(s.Tint, b.tint, w);
                    break;
                case SplitToning st:
                    s.SplitShadows = Vector3.Lerp(s.SplitShadows, new Vector3(st.shadows.r, st.shadows.g, st.shadows.b), w);
                    s.SplitHighlights = Vector3.Lerp(s.SplitHighlights, new Vector3(st.highlights.r, st.highlights.g, st.highlights.b), w);
                    s.SplitBalance = L(s.SplitBalance, st.balance, w);
                    break;
                case Bloom b:
                    s.BloomThreshold = L(s.BloomThreshold, b.threshold, w);
                    s.BloomIntensity = L(s.BloomIntensity, b.intensity, w);
                    s.BloomScatter = L(s.BloomScatter, b.scatter, w);
                    s.BloomTint = Vector3.Lerp(s.BloomTint, Linear(b.tint), w);
                    break;
                case Vignette vg:
                    s.VignetteColor = Vector3.Lerp(s.VignetteColor, Linear(vg.color), w);
                    s.VignetteCenter = Vector2.Lerp(s.VignetteCenter, vg.center, w);
                    s.VignetteIntensity = L(s.VignetteIntensity, vg.intensity, w);
                    s.VignetteSmoothness = L(s.VignetteSmoothness, vg.smoothness, w);
                    break;
                case DepthOfField d:
                    s.DepthOfField = d.mode;
                    s.DofStart = L(s.DofStart, d.gaussianStart, w);
                    s.DofEnd = L(s.DofEnd, d.gaussianEnd, w);
                    s.DofRadius = L(s.DofRadius, d.gaussianMaxRadius, w);
                    break;
                case Fog f:
                    // fog fades in from none: its own colour and distances, more of it as the weight grows
                    if (s.FogAmount <= 0) { s.FogColor = Linear(f.color); s.FogStart = f.start; s.FogEnd = f.end; s.FogDensity = f.density; }
                    else
                    {
                        s.FogColor = Vector3.Lerp(s.FogColor, Linear(f.color), w);
                        s.FogStart = L(s.FogStart, f.start, w); s.FogEnd = L(s.FogEnd, f.end, w); s.FogDensity = L(s.FogDensity, f.density, w);
                    }
                    s.FogAmount = L(s.FogAmount, 1, w);
                    s.Fog = f.mode;
                    break;
            }
        }
    }

    static float L(float a, float b, float t) => a + (b - a) * t;
    internal static Vector3 Linear(Color c) => new(ToLinear(c.r), ToLinear(c.g), ToLinear(c.b));
    static float ToLinear(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
}

/// <summary>Unity's volume parameters are objects with <c>Override(value)</c>; Kettle's volume settings are plain
/// fields, so <c>tonemapping.mode.Override(x)</c> sets the field.</summary>
public static class VolumeParameterOverride
{
    public static void Override<T>(this ref T parameter, T value) where T : struct => parameter = value;
}
