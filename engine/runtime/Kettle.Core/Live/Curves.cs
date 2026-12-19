using System.Numerics;

namespace Kettle;

/// <summary>A key on an <see cref="AnimationCurve"/>: a value at a time, with the slopes the curve leaves and
/// enters it at (Unity's Keyframe; weights are kept but not used).</summary>
public struct Keyframe
{
    public float time;
    public float value;
    public float inTangent;
    public float outTangent;
    public float inWeight;
    public float outWeight;

    public Keyframe(float time, float value) : this(time, value, 0, 0) { }
    public Keyframe(float time, float value, float inTangent, float outTangent)
    {
        this.time = time;
        this.value = value;
        this.inTangent = inTangent;
        this.outTangent = outTangent;
        inWeight = outWeight = 1f / 3f;
    }
    public Keyframe(float time, float value, float inTangent, float outTangent, float inWeight, float outWeight)
        : this(time, value, inTangent, outTangent) { this.inWeight = inWeight; this.outWeight = outWeight; }
}

/// <summary>A value over time through keys, cubic Hermite between them (Unity's AnimationCurve). Before the first key
/// and after the last it holds their values.</summary>
public sealed class AnimationCurve
{
    readonly List<Keyframe> list = new();

    public AnimationCurve() { }
    public AnimationCurve(params Keyframe[] keys) { this.keys = keys; }

    /// <summary>A copy of the keys, in time order; setting it replaces them.</summary>
    public Keyframe[] keys
    {
        get => list.ToArray();
        set
        {
            list.Clear();
            if (value != null) list.AddRange(value);
            list.Sort((a, b) => a.time.CompareTo(b.time));
        }
    }
    public int length => list.Count;
    public Keyframe this[int index] => list[index];

    /// <summary>Adds a key in time order and returns its index (-1 if a key is already at that time).</summary>
    public int AddKey(Keyframe key)
    {
        int i = 0;
        while (i < list.Count && list[i].time < key.time) i++;
        if (i < list.Count && list[i].time == key.time) return -1;
        list.Insert(i, key);
        return i;
    }
    /// <summary>Adds a key with slopes that pass smoothly through its neighbours.</summary>
    public int AddKey(float time, float value)
    {
        int i = AddKey(new Keyframe(time, value));
        if (i >= 0) SmoothTangents(i, 0);
        return i;
    }
    public int MoveKey(int index, Keyframe key) { list.RemoveAt(index); return AddKey(key); }
    public void RemoveKey(int index) => list.RemoveAt(index);
    public void ClearKeys() => list.Clear();

    /// <summary>Sets the key's slopes to the one through its neighbours (weight 0: Catmull-Rom).</summary>
    public void SmoothTangents(int index, float weight)
    {
        var k = list[index];
        float slope = 0;
        if (index > 0 && index < list.Count - 1)
        {
            var a = list[index - 1];
            var b = list[index + 1];
            slope = b.time > a.time ? (b.value - a.value) / (b.time - a.time) : 0;
        }
        k.inTangent = k.outTangent = slope;
        list[index] = k;
    }

    public float Evaluate(float time)
    {
        int n = list.Count;
        if (n == 0) return 0;
        if (time <= list[0].time) return list[0].value;
        if (time >= list[n - 1].time) return list[n - 1].value;
        int i = 1;
        while (list[i].time < time) i++;
        var a = list[i - 1];
        var b = list[i];
        float dt = b.time - a.time;
        if (dt <= 0) return b.value;
        // a stepped key (an infinite slope) holds its value until the next
        if (float.IsInfinity(a.outTangent) || float.IsInfinity(b.inTangent)) return a.value;
        float t = (time - a.time) / dt, t2 = t * t, t3 = t2 * t;
        return (2 * t3 - 3 * t2 + 1) * a.value + (t3 - 2 * t2 + t) * dt * a.outTangent
             + (-2 * t3 + 3 * t2) * b.value + (t3 - t2) * dt * b.inTangent;
    }

    public static AnimationCurve Constant(float timeStart, float timeEnd, float value) =>
        new(new Keyframe(timeStart, value), new Keyframe(timeEnd, value));
    public static AnimationCurve Linear(float timeStart, float valueStart, float timeEnd, float valueEnd)
    {
        float s = timeEnd != timeStart ? (valueEnd - valueStart) / (timeEnd - timeStart) : 0;
        return new(new Keyframe(timeStart, valueStart, 0, s), new Keyframe(timeEnd, valueEnd, s, 0));
    }
    public static AnimationCurve EaseInOut(float timeStart, float valueStart, float timeEnd, float valueEnd) =>
        new(new Keyframe(timeStart, valueStart), new Keyframe(timeEnd, valueEnd));
}

public struct GradientColorKey
{
    public Color color;
    public float time;
    public GradientColorKey(Color color, float time) { this.color = color; this.time = time; }
}

public struct GradientAlphaKey
{
    public float alpha;
    public float time;
    public GradientAlphaKey(float alpha, float time) { this.alpha = alpha; this.time = time; }
}

public enum GradientMode { Blend, Fixed, PerceptualBlend }

/// <summary>A colour over 0..1 from colour keys and separate alpha keys (Unity's Gradient).</summary>
public sealed class Gradient
{
    GradientColorKey[] colors = { new(Color.white, 0), new(Color.white, 1) };
    GradientAlphaKey[] alphas = { new(1, 0), new(1, 1) };

    public GradientMode mode = GradientMode.Blend;

    public GradientColorKey[] colorKeys { get => (GradientColorKey[])colors.Clone(); set => colors = Sorted(value, k => k.time); }
    public GradientAlphaKey[] alphaKeys { get => (GradientAlphaKey[])alphas.Clone(); set => alphas = Sorted(value, k => k.time); }

    public void SetKeys(GradientColorKey[] colorKeys, GradientAlphaKey[] alphaKeys)
    {
        this.colorKeys = colorKeys;
        this.alphaKeys = alphaKeys;
    }

    public Color Evaluate(float time)
    {
        Vector4 c = colors.Length == 0 ? Vector4.One : Pick(colors, time, k => k.time, k => new Vector4(k.color.r, k.color.g, k.color.b, 1));
        float a = alphas.Length == 0 ? 1 : Pick(alphas, time, k => k.time, k => new Vector4(k.alpha)).X;
        return new Color(c.X, c.Y, c.Z, a);
    }

    Vector4 Pick<T>(T[] keys, float time, Func<T, float> at, Func<T, Vector4> value)
    {
        if (time <= at(keys[0])) return value(keys[0]);
        for (int i = 1; i < keys.Length; i++)
        {
            float t1 = at(keys[i]);
            if (time > t1) continue;
            if (mode == GradientMode.Fixed) return value(keys[i]);
            float t0 = at(keys[i - 1]);
            float f = t1 > t0 ? (time - t0) / (t1 - t0) : 1;
            return Vector4.Lerp(value(keys[i - 1]), value(keys[i]), f);
        }
        return value(keys[^1]);
    }

    static T[] Sorted<T>(T[] keys, Func<T, float> at)
    {
        var copy = keys == null ? Array.Empty<T>() : (T[])keys.Clone();
        Array.Sort(copy, (a, b) => at(a).CompareTo(at(b)));
        return copy;
    }
}
