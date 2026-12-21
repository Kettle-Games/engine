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

    VolumeProfile shared, own;
    bool instantiated;

    /// <summary>The effects it applies, as Unity's profile. Without one set, a profile over this object's own effect
    /// components (adding to it adds a component here). A profile set here (made in code, shared between volumes)
    /// applies after this object's own effects.</summary>
    public VolumeProfile sharedProfile
    {
        get => shared ?? (own ??= new VolumeProfile { owner = this, name = entity?.name + " Profile" });
        set { shared = value; instantiated = false; }
    }

    /// <summary>This volume's own copy of its profile, made the first time it's asked for (as in Unity).</summary>
    public VolumeProfile profile
    {
        get
        {
            if (shared != null && !instantiated) { shared = shared.Copy(); instantiated = true; }
            return sharedProfile;
        }
        set { shared = value; instantiated = value != null; }
    }

    public bool HasInstantiatedProfile() => instantiated;

    internal VolumeProfile Assigned => shared;
}

/// <summary>
/// The base of Unity's volume effects (<see cref="Bloom"/>, <see cref="Vignette"/>, ...): a component beside a
/// <see cref="Volume"/>, or kept in a <see cref="VolumeProfile"/>. Unity's per-setting override switches aren't
/// kept: an active effect overrides all of its settings.
/// </summary>
public abstract class VolumeComponent : Behaviour
{
    /// <summary>Whether it applies (its component's switch).</summary>
    public bool active { get => enabled; set => enabled = value; }
    public string displayName => GetType().Name;
    /// <summary>Kept for scripts: every setting overrides.</summary>
    public void SetAllOverridesTo(bool state) { }
}

/// <summary>Unity's VolumeProfile: a set of effects, one of each type. Made with
/// <see cref="ScriptableObject.CreateInstance{T}"/> (or got from a volume) and set as a volume's
/// <see cref="Volume.sharedProfile"/>.</summary>
public sealed class VolumeProfile : ScriptableObject
{
    readonly List<VolumeComponent> list = new();
    internal Volume owner;   // a profile over a volume's own components
    public bool isDirty;

    /// <summary>The effects, in the order they were added (a copy of the list, for a volume's own components).</summary>
    public List<VolumeComponent> components
    {
        get
        {
            if (owner == null) return list;
            var all = new List<VolumeComponent>();
            if (owner.entity != null) foreach (var c in owner.entity.components) if (c is VolumeComponent v && !v.isDestroyed) all.Add(v);
            return all;
        }
    }

    public T Add<T>(bool overrides = false) where T : VolumeComponent => (T)Add(typeof(T), overrides);

    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "volume components are component types, kept whole")]
    public VolumeComponent Add(Type type, bool overrides = false)
    {
        if (Has(type)) throw new InvalidOperationException($"the profile already has a {type.Name}");
        isDirty = true;
        if (owner != null) return (VolumeComponent)owner.entity.AddComponent(type);
        var c = (VolumeComponent)Activator.CreateInstance(type)!;
        list.Add(c);
        return c;
    }

    public bool Has<T>() where T : VolumeComponent => Has(typeof(T));
    public bool Has(Type type) => Find(type) != null;

    public bool TryGet<T>(out T component) where T : VolumeComponent { component = (T)Find(typeof(T)); return component != null; }
    public bool TryGet<T>(Type type, out T component) where T : VolumeComponent { component = Find(type) as T; return component != null; }

    public void Remove<T>() where T : VolumeComponent => Remove(typeof(T));
    public void Remove(Type type)
    {
        var c = Find(type);
        if (c == null) return;
        isDirty = true;
        if (owner != null) Behaviour.Destroy(c);
        else list.Remove(c);
    }

    VolumeComponent Find(Type type)
    {
        if (owner == null) { foreach (var c in list) if (c.GetType() == type) return c; return null; }
        if (owner.entity == null) return null;
        foreach (var c in owner.entity.components) if (c.GetType() == type && !c.isDestroyed) return (VolumeComponent)c;
        return null;
    }

    /// <summary>The detached effects, for the volume stack (no copy, no allocation).</summary>
    internal List<VolumeComponent> Effects => list;

    /// <summary>A copy with copies of every effect (what <see cref="Volume.profile"/> makes).</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2072", Justification = "volume components are component types, kept whole")]
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "volume components are component types, kept whole")]
    internal new VolumeProfile Copy()
    {
        var p = new VolumeProfile { name = name + " (Instance)" };
        foreach (var c in components)
        {
            var n = (VolumeComponent)Activator.CreateInstance(c.GetType())!;
            foreach (var f in c.GetType().GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Instance)) f.SetValue(n, f.GetValue(c));
            n.enabled = c.enabled;
            p.list.Add(n);
        }
        return p;
    }
}

/// <summary>
/// URP's TextureCurve: a curve over a fixed range (<c>bounds</c>), with a value for when it has no keys and an option
/// to wrap round (hue curves). Kept for scripts and evaluated on the CPU; Kettle has no colour-curves effect yet.
/// </summary>
public sealed class TextureCurve : IDisposable
{
    readonly AnimationCurve curve;
    readonly float zeroValue;
    readonly bool loop;
    readonly Vector2 range;

    public TextureCurve(AnimationCurve baseCurve, float zeroValue, bool loop, in Vector2 bounds) : this(baseCurve.keys, zeroValue, loop, bounds) { }
    public TextureCurve(Keyframe[] keys, float zeroValue, bool loop, in Vector2 bounds)
    {
        curve = new AnimationCurve(keys);
        this.zeroValue = zeroValue; this.loop = loop; range = bounds;
    }

    public int length => curve.length;
    public Keyframe this[int index] => curve[index];

    public float Evaluate(float time)
    {
        if (curve.length == 0) return zeroValue;
        if (loop && range.Y > range.X)
        {
            float span = range.Y - range.X;
            time = range.X + ((time - range.X) % span + span) % span;
        }
        return curve.Evaluate(time);
    }

    public int AddKey(float time, float value) => curve.AddKey(time, value);
    public int MoveKey(int index, in Keyframe key) => curve.MoveKey(index, key);
    public void RemoveKey(int index) => curve.RemoveKey(index);
    public void SmoothTangents(int index, float weight) => curve.SmoothTangents(index, weight);
    public void SetDirty() { }
    public void Release() { }
    public void Dispose() { }
}

/// <summary>URP's parameter holding a <see cref="TextureCurve"/>.</summary>
public sealed class TextureCurveParameter
{
    public TextureCurve value;
    public bool overrideState;
    public TextureCurveParameter(TextureCurve value, bool overrideState = false) { this.value = value; this.overrideState = overrideState; }
    public void Override(TextureCurve x) { value = x; overrideState = true; }
}

/// <summary>URP's colour curves (kept for scripts: no effect draws them yet). Master and channel curves start as the
/// identity line, the hue and saturation curves flat.</summary>
public sealed class ColorCurves : VolumeComponent
{
    static TextureCurve Line(float zero) => new(new[] { new Keyframe(0, 0, 1, 1), new Keyframe(1, 1, 1, 1) }, zero, false, new Vector2(0, 1));
    static TextureCurve Flat(float zero, bool loop) => new(Array.Empty<Keyframe>(), zero, loop, new Vector2(0, 1));
    public TextureCurveParameter master = new(Line(0)), red = new(Line(0)), green = new(Line(0)), blue = new(Line(0));
    public TextureCurveParameter hueVsHue = new(Flat(0.5f, true)), hueVsSat = new(Flat(0.5f, true)), satVsSat = new(Flat(0.5f, false)), lumVsSat = new(Flat(0.5f, false));
}

public enum TonemappingMode { None, Neutral, ACES }

/// <summary>HDR to the screen's range. With no volume, ACES.</summary>
public sealed class Tonemapping : VolumeComponent
{
    public TonemappingMode mode = TonemappingMode.ACES;
}

/// <summary>URP's colour adjustments: exposure in stops, contrast and saturation from -100 to 100, a colour filter
/// (sRGB, multiplied) and a hue shift in degrees.</summary>
public sealed class ColorAdjustments : VolumeComponent
{
    public float postExposure;
    public float contrast;
    public Color colorFilter = Color.white;
    public float hueShift;
    public float saturation;
}

/// <summary>Colour temperature and tint, each -100 to 100 (warmer and more magenta upwards).</summary>
public sealed class WhiteBalance : VolumeComponent
{
    public float temperature;
    public float tint;
}

/// <summary>Tints shadows and highlights (grey: none); balance (-100 to 100) moves where one becomes the other.</summary>
public sealed class SplitToning : VolumeComponent
{
    public Color shadows = new(0.5f, 0.5f, 0.5f);
    public Color highlights = new(0.5f, 0.5f, 0.5f);
    public float balance;
}

/// <summary>Light above <see cref="threshold"/> spreading round bright things.</summary>
public sealed class Bloom : VolumeComponent
{
    public float threshold = 0.9f;
    public float intensity;
    /// <summary>0 to 1: how far it spreads.</summary>
    public float scatter = 0.7f;
    public Color tint = Color.white;
}

/// <summary>Darkens (or tints) the picture's edges.</summary>
public sealed class Vignette : VolumeComponent
{
    public Color color = Color.black;
    public Vector2 center = new(0.5f, 0.5f);
    public float intensity;
    public float smoothness = 0.2f;
}

public enum DepthOfFieldMode { Off, Gaussian }

/// <summary>Blurs what is far away (Unity's Gaussian mode): sharp up to <see cref="gaussianStart"/>, fully blurred
/// from <see cref="gaussianEnd"/> (metres), by up to <see cref="gaussianMaxRadius"/> (0.5 to 1.5).</summary>
public sealed class DepthOfField : VolumeComponent
{
    public DepthOfFieldMode mode = DepthOfFieldMode.Off;
    public float gaussianStart = 10;
    public float gaussianEnd = 30;
    public float gaussianMaxRadius = 1;
    /// <summary>Kept for scripts: Kettle's blur has one quality.</summary>
    public bool highQualitySampling;
}

public enum FogMode { Linear = 1, Exponential, ExponentialSquared }

/// <summary>Distance fog (Unity's RenderSettings fog, as a volume effect): linear between start and end, or
/// exponential by density. Colour is sRGB.</summary>
public sealed class Fog : VolumeComponent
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
        for (int i = 0; i < cs.Count; i++) Apply(ref s, cs[i], w);
        // a profile set in code applies after the object's own effects
        if (v.Assigned is { } p) { var list = p.Effects; for (int i = 0; i < list.Count; i++) Apply(ref s, list[i], w); }
    }

    static void Apply(ref PostSettings s, Behaviour c, float w)
    {
        {
            if (c.isDestroyed || !c.enabled) return;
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
