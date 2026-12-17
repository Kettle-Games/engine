using System;

namespace UnityEngine
{
    /// <summary>UnityEngine.Random: Xorshift128, deterministic after InitState.</summary>
    public static class Random
    {
        [Serializable]
        public struct State
        {
            public int s0, s1, s2, s3;
        }

        static uint s_0, s_1, s_2, s_3;

        static Random()
        {
            InitState((int)(DateTime.UtcNow.Ticks & 0x7FFFFFFF) ^ Environment.TickCount);
        }

        public static void InitState(int seed)
        {
            s_0 = (uint)seed;
            s_1 = s_0 * 1812433253u + 1u;
            s_2 = s_1 * 1812433253u + 1u;
            s_3 = s_2 * 1812433253u + 1u;
        }

        public static State state
        {
            get { return new State { s0 = (int)s_0, s1 = (int)s_1, s2 = (int)s_2, s3 = (int)s_3 }; }
            set { s_0 = (uint)value.s0; s_1 = (uint)value.s1; s_2 = (uint)value.s2; s_3 = (uint)value.s3; }
        }

        static uint Next()
        {
            uint t = s_0 ^ (s_0 << 11);
            s_0 = s_1; s_1 = s_2; s_2 = s_3;
            s_3 = (s_3 ^ (s_3 >> 19)) ^ (t ^ (t >> 8));
            return s_3;
        }

        /// <summary>Random float in [0, 1] inclusive.</summary>
        public static float value { get => (Next() & 0x7FFFFFu) * (1f / 8388607f); }

        public static float Range(float minInclusive, float maxInclusive)
            => minInclusive + value * (maxInclusive - minInclusive);

        /// <summary>Random int in [minInclusive, maxExclusive).</summary>
        public static int Range(int minInclusive, int maxExclusive)
        {
            long span = (long)maxExclusive - minInclusive;
            if (span <= 0) return minInclusive;
            return (int)(minInclusive + (long)(Next() % (ulong)span));
        }

        public static Vector3 insideUnitSphere
        {
            get
            {
                while (true)
                {
                    Vector3 v = new Vector3(value * 2f - 1f, value * 2f - 1f, value * 2f - 1f);
                    if (v.sqrMagnitude <= 1f) return v;
                }
            }
        }
        public static Vector2 insideUnitCircle
        {
            get
            {
                while (true)
                {
                    Vector2 v = new Vector2(value * 2f - 1f, value * 2f - 1f);
                    if (v.sqrMagnitude <= 1f) return v;
                }
            }
        }
        public static Vector3 onUnitSphere
        {
            get
            {
                while (true)
                {
                    Vector3 v = new Vector3(value * 2f - 1f, value * 2f - 1f, value * 2f - 1f);
                    float sq = v.sqrMagnitude;
                    if (sq <= 1f && sq > 1e-6f) return v / MathF.Sqrt(sq);
                }
            }
        }

        public static Quaternion rotation { get => rotationUniform; }
        public static Quaternion rotationUniform
        {
            get
            {
                float u1 = value, u2 = value, u3 = value;
                float a = MathF.Sqrt(1f - u1), b = MathF.Sqrt(u1);
                float t2 = 2f * MathF.PI * u2, t3 = 2f * MathF.PI * u3;
                return new Quaternion(a * MathF.Sin(t2), a * MathF.Cos(t2), b * MathF.Sin(t3), b * MathF.Cos(t3));
            }
        }

        public static Color ColorHSV() => ColorHSV(0f, 1f, 0f, 1f, 0f, 1f, 1f, 1f);
        public static Color ColorHSV(float hueMin, float hueMax) => ColorHSV(hueMin, hueMax, 0f, 1f, 0f, 1f, 1f, 1f);
        public static Color ColorHSV(float hueMin, float hueMax, float saturationMin, float saturationMax)
            => ColorHSV(hueMin, hueMax, saturationMin, saturationMax, 0f, 1f, 1f, 1f);
        public static Color ColorHSV(float hueMin, float hueMax, float saturationMin, float saturationMax, float valueMin, float valueMax)
            => ColorHSV(hueMin, hueMax, saturationMin, saturationMax, valueMin, valueMax, 1f, 1f);
        public static Color ColorHSV(float hueMin, float hueMax, float saturationMin, float saturationMax, float valueMin, float valueMax, float alphaMin, float alphaMax)
        {
            float h = Mathf.Lerp(hueMin, hueMax, value);
            float s = Mathf.Lerp(saturationMin, saturationMax, value);
            float v = Mathf.Lerp(valueMin, valueMax, value);
            Color c = Color.HSVToRGB(h, s, v, true);
            c.a = Mathf.Lerp(alphaMin, alphaMax, value);
            return c;
        }
    }
}
