using System;
using System.Runtime.CompilerServices;

namespace UnityEngine
{
    /// <summary>Hooks the math layer uses to reach into other parts of the compat layer without a hard dependency.</summary>
    public static class MathCompatHooks
    {
        /// <summary>Returns Time.deltaTime. The Time class sets this at startup.</summary>
        public static Func<float> DeltaTime = static () => 0.016666668f;
    }

    public static class Mathf
    {
        public const float PI = (float)Math.PI;
        public const float Infinity = float.PositiveInfinity;
        public const float NegativeInfinity = float.NegativeInfinity;
        public const float Deg2Rad = (float)(Math.PI * 2.0) / 360f;
        public const float Rad2Deg = 1f / Deg2Rad;
        public static readonly float Epsilon = float.Epsilon;

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Sin(float f) => MathF.Sin(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Cos(float f) => MathF.Cos(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Tan(float f) => MathF.Tan(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Asin(float f) => MathF.Asin(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Acos(float f) => MathF.Acos(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Atan(float f) => MathF.Atan(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Atan2(float y, float x) => MathF.Atan2(y, x);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Sqrt(float f) => MathF.Sqrt(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Abs(float f) => MathF.Abs(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int Abs(int v) => v < 0 ? -v : v;
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Pow(float f, float p) => MathF.Pow(f, p);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Exp(float power) => MathF.Exp(power);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Log(float f, float p) => MathF.Log(f) / MathF.Log(p);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Log(float f) => MathF.Log(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Log10(float f) => MathF.Log10(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Ceil(float f) => MathF.Ceiling(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Floor(float f) => MathF.Floor(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Round(float f) => MathF.Round(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int CeilToInt(float f) => (int)MathF.Ceiling(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int FloorToInt(float f) => (int)MathF.Floor(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int RoundToInt(float f) => (int)MathF.Round(f);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Sign(float f) => f >= 0f ? 1f : -1f;

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Min(float a, float b) => a < b ? a : b;
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Min(float a, float b, float c) => Min(Min(a, b), c);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Min(float a, float b, float c, float d) => Min(Min(a, b), Min(c, d));
        public static float Min(params float[] values)
        {
            int n = values.Length; if (n == 0) return 0f;
            float m = values[0]; for (int i = 1; i < n; i++) if (values[i] < m) m = values[i]; return m;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int Min(int a, int b) => a < b ? a : b;
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int Min(int a, int b, int c) => Min(Min(a, b), c);
        public static int Min(params int[] values)
        {
            int n = values.Length; if (n == 0) return 0;
            int m = values[0]; for (int i = 1; i < n; i++) if (values[i] < m) m = values[i]; return m;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Max(float a, float b) => a > b ? a : b;
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Max(float a, float b, float c) => Max(Max(a, b), c);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Max(float a, float b, float c, float d) => Max(Max(a, b), Max(c, d));
        public static float Max(params float[] values)
        {
            int n = values.Length; if (n == 0) return 0f;
            float m = values[0]; for (int i = 1; i < n; i++) if (values[i] > m) m = values[i]; return m;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int Max(int a, int b) => a > b ? a : b;
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static int Max(int a, int b, int c) => Max(Max(a, b), c);
        public static int Max(params int[] values)
        {
            int n = values.Length; if (n == 0) return 0;
            int m = values[0]; for (int i = 1; i < n; i++) if (values[i] > m) m = values[i]; return m;
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Clamp(float value, float min, float max)
        {
            if (value < min) value = min; else if (value > max) value = max; return value;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Clamp(int value, int min, int max)
        {
            if (value < min) value = min; else if (value > max) value = max; return value;
        }
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static float Clamp01(float value) => value < 0f ? 0f : (value > 1f ? 1f : value);

        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float Lerp(float a, float b, float t) => a + (b - a) * Clamp01(t);
        [MethodImpl(MethodImplOptions.AggressiveInlining)] public static float LerpUnclamped(float a, float b, float t) => a + (b - a) * t;
        public static float LerpAngle(float a, float b, float t)
        {
            float delta = Repeat(b - a, 360f);
            if (delta > 180f) delta -= 360f;
            return a + delta * Clamp01(t);
        }
        public static float MoveTowards(float current, float target, float maxDelta)
        {
            if (Abs(target - current) <= maxDelta) return target;
            return current + Sign(target - current) * maxDelta;
        }
        public static float MoveTowardsAngle(float current, float target, float maxDelta)
        {
            float deltaAngle = DeltaAngle(current, target);
            if (-maxDelta < deltaAngle && deltaAngle < maxDelta) return target;
            target = current + deltaAngle;
            return MoveTowards(current, target, maxDelta);
        }
        public static float SmoothStep(float from, float to, float t)
        {
            t = Clamp01(t);
            t = -2f * t * t * t + 3f * t * t;
            return to * t + from * (1f - t);
        }
        public static float Gamma(float value, float absmax, float gamma)
        {
            bool negative = value < 0f;
            float absval = Abs(value);
            if (absval > absmax) return negative ? -absval : absval;
            float result = Pow(absval / absmax, gamma) * absmax;
            return negative ? -result : result;
        }
        public static bool Approximately(float a, float b)
            => Abs(b - a) < Max(0.000001f * Max(Abs(a), Abs(b)), Epsilon * 8f);

        public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime)
            => SmoothDamp(current, target, ref currentVelocity, smoothTime, Infinity, MathCompatHooks.DeltaTime());
        public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed)
            => SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, MathCompatHooks.DeltaTime());
        public static float SmoothDamp(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            smoothTime = Max(0.0001f, smoothTime);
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
            if (originalTo - current > 0f == output > originalTo)
            {
                output = originalTo;
                currentVelocity = (output - originalTo) / deltaTime;
            }
            return output;
        }
        public static float SmoothDampAngle(float current, float target, ref float currentVelocity, float smoothTime)
            => SmoothDampAngle(current, target, ref currentVelocity, smoothTime, Infinity, MathCompatHooks.DeltaTime());
        public static float SmoothDampAngle(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed)
            => SmoothDampAngle(current, target, ref currentVelocity, smoothTime, maxSpeed, MathCompatHooks.DeltaTime());
        public static float SmoothDampAngle(float current, float target, ref float currentVelocity, float smoothTime, float maxSpeed, float deltaTime)
        {
            target = current + DeltaAngle(current, target);
            return SmoothDamp(current, target, ref currentVelocity, smoothTime, maxSpeed, deltaTime);
        }

        public static float Repeat(float t, float length) => Clamp(t - MathF.Floor(t / length) * length, 0f, length);
        public static float PingPong(float t, float length)
        {
            t = Repeat(t, length * 2f);
            return length - Abs(t - length);
        }
        public static float InverseLerp(float a, float b, float value)
            => a != b ? Clamp01((value - a) / (b - a)) : 0f;
        public static float DeltaAngle(float current, float target)
        {
            float delta = Repeat(target - current, 360f);
            if (delta > 180f) delta -= 360f;
            return delta;
        }

        public static bool IsPowerOfTwo(int value) => value > 0 && (value & (value - 1)) == 0;
        public static int NextPowerOfTwo(int value)
        {
            if (value <= 1) return 1;
            uint v = (uint)value - 1;
            v |= v >> 1; v |= v >> 2; v |= v >> 4; v |= v >> 8; v |= v >> 16;
            return (int)(v + 1);
        }
        public static int ClosestPowerOfTwo(int value)
        {
            int next = NextPowerOfTwo(value);
            int prev = next >> 1;
            if (prev <= 0) return next;
            return (value - prev) < (next - value) ? prev : next;
        }

        public static float GammaToLinearSpace(float value)
        {
            if (value <= 0.04045f) return value / 12.92f;
            if (value < 1f) return MathF.Pow((value + 0.055f) / 1.055f, 2.4f);
            return MathF.Pow(value, 2.4f);
        }
        public static float LinearToGammaSpace(float value)
        {
            if (value <= 0f) return 0f;
            if (value <= 0.0031308f) return 12.92f * value;
            if (value <= 1f) return 1.055f * MathF.Pow(value, 0.41666f) - 0.055f;
            return MathF.Pow(value, 0.41666f);
        }

        // ---- Perlin noise (classic gradient noise, 2D; returns ~0..1, exactly 0.5 on integer lattice points)
        static readonly byte[] s_Perm = BuildPerm();
        static byte[] BuildPerm()
        {
            var p = new byte[512];
            var b = new byte[256];
            for (int i = 0; i < 256; i++) b[i] = (byte)i;
            uint s = 0x9E3779B9u;
            for (int i = 255; i > 0; i--)
            {
                s = s * 1664525u + 1013904223u;
                int j = (int)((s >> 8) % (uint)(i + 1));
                byte t = b[i]; b[i] = b[j]; b[j] = t;
            }
            for (int i = 0; i < 512; i++) p[i] = b[i & 255];
            return p;
        }
        static float Fade(float t) => t * t * t * (t * (t * 6f - 15f) + 10f);
        static float Grad2(int hash, float x, float y)
        {
            switch (hash & 7)
            {
                case 0: return x + y;
                case 1: return -x + y;
                case 2: return x - y;
                case 3: return -x - y;
                case 4: return x;
                case 5: return -x;
                case 6: return y;
                default: return -y;
            }
        }
        public static float PerlinNoise(float x, float y)
        {
            float fx = MathF.Floor(x), fy = MathF.Floor(y);
            int xi = (int)fx & 255, yi = (int)fy & 255;
            x -= fx; y -= fy;
            float u = Fade(x), v = Fade(y);
            byte[] p = s_Perm;
            int a = p[xi] + yi, b = p[xi + 1] + yi;
            float n = Lerp2(v,
                Lerp2(u, Grad2(p[a], x, y), Grad2(p[b], x - 1f, y)),
                Lerp2(u, Grad2(p[a + 1], x, y - 1f), Grad2(p[b + 1], x - 1f, y - 1f)));
            return Clamp01((n + 1f) * 0.5f);
        }
        static float Lerp2(float t, float a, float b) => a + t * (b - a);
    }
}
