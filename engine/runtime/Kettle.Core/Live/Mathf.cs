namespace Kettle;

/// <summary>
/// Float maths under Unity's names and with their documented meanings (angles in degrees where Unity's are; Lerp
/// clamps its t; RoundToInt rounds halves to even, as Unity's does). Written from Unity's documentation.
/// </summary>
public static class Mathf
{
    public const float PI = MathF.PI;
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;
    public const float Infinity = float.PositiveInfinity;
    public const float NegativeInfinity = float.NegativeInfinity;
    /// <summary>The smallest float above zero (Unity's Epsilon, not machine epsilon).</summary>
    public const float Epsilon = float.Epsilon;

    public static float Abs(float f) => MathF.Abs(f);
    public static int Abs(int i) => Math.Abs(i);
    public static float Sign(float f) => f >= 0 ? 1f : -1f;   // Unity: 1 for zero
    public static float Sqrt(float f) => MathF.Sqrt(f);
    public static float Pow(float f, float p) => MathF.Pow(f, p);
    public static float Exp(float p) => MathF.Exp(p);
    public static float Log(float f) => MathF.Log(f);
    public static float Log(float f, float p) => MathF.Log(f) / MathF.Log(p);
    public static float Log10(float f) => MathF.Log10(f);
    public static float Sin(float f) => MathF.Sin(f);
    public static float Cos(float f) => MathF.Cos(f);
    public static float Tan(float f) => MathF.Tan(f);
    public static float Asin(float f) => MathF.Asin(f);
    public static float Acos(float f) => MathF.Acos(f);
    public static float Atan(float f) => MathF.Atan(f);
    public static float Atan2(float y, float x) => MathF.Atan2(y, x);

    public static float Floor(float f) => MathF.Floor(f);
    public static float Ceil(float f) => MathF.Ceiling(f);
    public static float Round(float f) => MathF.Round(f);
    public static int FloorToInt(float f) => (int)MathF.Floor(f);
    public static int CeilToInt(float f) => (int)MathF.Ceiling(f);
    public static int RoundToInt(float f) => (int)MathF.Round(f);

    public static float Min(float a, float b) => a < b ? a : b;
    public static int Min(int a, int b) => a < b ? a : b;
    public static float Min(params float[] values) { float m = values.Length > 0 ? values[0] : 0; for (int i = 1; i < values.Length; i++) if (values[i] < m) m = values[i]; return m; }
    public static int Min(params int[] values) { int m = values.Length > 0 ? values[0] : 0; for (int i = 1; i < values.Length; i++) if (values[i] < m) m = values[i]; return m; }
    public static float Max(float a, float b) => a > b ? a : b;
    public static int Max(int a, int b) => a > b ? a : b;
    public static float Max(params float[] values) { float m = values.Length > 0 ? values[0] : 0; for (int i = 1; i < values.Length; i++) if (values[i] > m) m = values[i]; return m; }
    public static int Max(params int[] values) { int m = values.Length > 0 ? values[0] : 0; for (int i = 1; i < values.Length; i++) if (values[i] > m) m = values[i]; return m; }

    public static float Clamp(float value, float min, float max) => value < min ? min : value > max ? max : value;
    public static int Clamp(int value, int min, int max) => value < min ? min : value > max ? max : value;
    public static float Clamp01(float value) => value < 0 ? 0 : value > 1 ? 1 : value;

    public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
    public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
    /// <summary>Where <paramref name="value"/> lies between a and b, clamped to 0–1 (0 when a equals b).</summary>
    public static float InverseLerp(float a, float b, float value) => a != b ? Clamp01((value - a) / (b - a)) : 0f;
    /// <summary>Lerp between two angles in degrees, the short way round.</summary>
    public static float LerpAngle(float a, float b, float t)
    {
        float delta = Repeat(b - a, 360);
        if (delta > 180) delta -= 360;
        return a + delta * Clamp01(t);
    }
    public static float SmoothStep(float from, float to, float t)
    {
        t = Clamp01(t);
        t = -2f * t * t * t + 3f * t * t;
        return to * t + from * (1f - t);
    }

    public static float MoveTowards(float current, float target, float maxDelta) =>
        MathF.Abs(target - current) <= maxDelta ? target : current + MathF.Sign(target - current) * maxDelta;
    public static float MoveTowardsAngle(float current, float target, float maxDelta)
    {
        float delta = DeltaAngle(current, target);
        if (-maxDelta < delta && delta < maxDelta) return target;
        return MoveTowards(current, current + delta, maxDelta);
    }
    /// <summary>The shortest difference between two angles in degrees (−180 to 180).</summary>
    public static float DeltaAngle(float current, float target)
    {
        float delta = Repeat(target - current, 360f);
        if (delta > 180f) delta -= 360f;
        return delta;
    }
    /// <summary>t looped into 0 to length (never negative).</summary>
    public static float Repeat(float t, float length) => Clamp(t - MathF.Floor(t / length) * length, 0f, length);
    /// <summary>t bounced between 0 and length.</summary>
    public static float PingPong(float t, float length)
    {
        t = Repeat(t, length * 2f);
        return length - MathF.Abs(t - length);
    }
    /// <summary>Whether two floats are equal within a small relative tolerance.</summary>
    public static bool Approximately(float a, float b) =>
        MathF.Abs(b - a) < MathF.Max(1e-6f * MathF.Max(MathF.Abs(a), MathF.Abs(b)), float.Epsilon * 8);

    /// <summary>A critically damped spring towards <paramref name="target"/> (Game Programming Gems 4, 1.10), with
    /// the speed limited to <paramref name="maxSpeed"/>; <paramref name="currentVelocity"/> carries over between calls.</summary>
    public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
    {
        smoothTime = MathF.Max(0.0001f, smoothTime);
        float omega = 2f / smoothTime;
        float x = omega * deltaTime;
        float exp = 1f / (1f + x + 0.48f * x * x + 0.235f * x * x * x);
        float change = current - target;
        float originalTo = target;
        float maxChange = maxSpeed * smoothTime;
        change = Clamp(change, -maxChange, maxChange);
        target = current - change;
        float temp = (currentVelocity + omega * change) * deltaTime;
        currentVelocity = (currentVelocity - omega * temp) * exp;
        float output = target + (change + temp) * exp;
        // don't overshoot
        if (originalTo - current > 0f == output > originalTo)
        {
            output = originalTo;
            currentVelocity = (output - originalTo) / deltaTime;
        }
        return output;
    }
    public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed = Infinity) =>
        SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, Time.deltaTime);
    public static float SmoothDampAngle(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed, float deltaTime) =>
        SmoothDamp(current, current + DeltaAngle(current, target), ref currentVelocity, smoothTime, maxSpeed, deltaTime);
    public static float SmoothDampAngle(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed = Infinity) =>
        SmoothDampAngle(current, target, ref currentVelocity, smoothTime, maxSpeed, Time.deltaTime);

    public static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;
    public static int NextPowerOfTwo(int value) { if (value <= 1) return 1; value--; value |= value >> 1; value |= value >> 2; value |= value >> 4; value |= value >> 8; value |= value >> 16; return value + 1; }
    public static int ClosestPowerOfTwo(int value) { int next = NextPowerOfTwo(value), prev = next >> 1; return value - prev < next - value ? prev : next; }

    /// <summary>Smooth 2D noise in 0–1, the same for the same point (classic Perlin noise; Unity's exact values differ).</summary>
    public static float PerlinNoise(float x, float y)
    {
        int xi = (int)MathF.Floor(x) & 255, yi = (int)MathF.Floor(y) & 255;
        float xf = x - MathF.Floor(x), yf = y - MathF.Floor(y);
        float u = Fade(xf), v = Fade(yf);
        int aa = P(P(xi) + yi), ab = P(P(xi) + yi + 1), ba = P(P(xi + 1) + yi), bb = P(P(xi + 1) + yi + 1);
        float x1 = LerpUnclamped(Grad(aa, xf, yf), Grad(ba, xf - 1, yf), u);
        float x2 = LerpUnclamped(Grad(ab, xf, yf - 1), Grad(bb, xf - 1, yf - 1), u);
        return Clamp01((LerpUnclamped(x1, x2, v) + 1f) * 0.5f);
    }

    static float Fade(float t) => t * t * t * (t * (t * 6 - 15) + 10);
    static float Grad(int hash, float x, float y) => (hash & 3) switch { 0 => x + y, 1 => -x + y, 2 => x - y, _ => -x - y };
    // a fixed shuffle of 0–255 (made by a seeded generator, not copied from any table)
    static readonly byte[] perm = MakePerm();
    static byte[] MakePerm()
    {
        var p = new byte[256];
        for (int i = 0; i < 256; i++) p[i] = (byte)i;
        uint s = 0x9E3779B9u;
        for (int i = 255; i > 0; i--) { s ^= s << 13; s ^= s >> 17; s ^= s << 5; int j = (int)(s % (uint)(i + 1)); (p[i], p[j]) = (p[j], p[i]); }
        return p;
    }
    static int P(int i) => perm[i & 255];
}
