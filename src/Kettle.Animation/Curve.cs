using System;

namespace Kettle.Animation
{
    /// <summary>What a curve does outside its first and last key.</summary>
    public enum WrapMode
    {
        /// <summary>Hold the end value.</summary>
        Clamp,
        /// <summary>Repeat from the start.</summary>
        Loop,
        /// <summary>Play back and forth.</summary>
        PingPong,
    }

    /// <summary>
    /// A float over time made of keys joined by cubic Hermite segments (each key has an in and out slope).
    /// </summary>
    public sealed class Curve
    {
        public struct Key
        {
            public float Time, Value, InTangent, OutTangent;
            public Key(float time, float value, float inTangent = 0f, float outTangent = 0f)
            { Time = time; Value = value; InTangent = inTangent; OutTangent = outTangent; }
        }

        /// <summary>Keys sorted by time.</summary>
        public Key[] Keys;
        public WrapMode PreWrap, PostWrap;

        public Curve() { Keys = Array.Empty<Key>(); }
        public Curve(params Key[] keys) { Keys = keys ?? Array.Empty<Key>(); }

        /// <summary>The curve's value at time <paramref name="t"/>.</summary>
        public float Evaluate(float t)
        {
            Key[] k = Keys;
            int n = k.Length;
            if (n == 0) return 0f;
            if (n == 1) return k[0].Value;
            float start = k[0].Time, end = k[n - 1].Time, span = end - start;
            if (t < start) t = Wrap(t, start, span, PreWrap);
            else if (t > end) t = Wrap(t, start, span, PostWrap);
            if (t <= start) return k[0].Value;
            if (t >= end) return k[n - 1].Value;

            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (k[mid].Time <= t) lo = mid; else hi = mid;
            }
            ref Key a = ref k[lo];
            ref Key b = ref k[hi];
            float dt = b.Time - a.Time;
            if (dt <= 0f) return b.Value;
            if (float.IsInfinity(a.OutTangent) || float.IsInfinity(b.InTangent)) return a.Value; // stepped key
            float s = (t - a.Time) / dt, s2 = s * s, s3 = s2 * s;
            return (2f * s3 - 3f * s2 + 1f) * a.Value
                 + (s3 - 2f * s2 + s) * dt * a.OutTangent
                 + (-2f * s3 + 3f * s2) * b.Value
                 + (s3 - s2) * dt * b.InTangent;
        }

        static float Wrap(float t, float start, float span, WrapMode mode)
        {
            if (span <= 0f || mode == WrapMode.Clamp) return t;
            float x = t - start;
            if (mode == WrapMode.Loop)
            {
                x %= span;
                if (x < 0f) x += span;
                return start + x;
            }
            float p = 2f * span;
            x %= p;
            if (x < 0f) x += p;
            return start + (x > span ? p - x : x);
        }

        /// <summary>A straight line from (t0, v0) to (t1, v1).</summary>
        public static Curve Linear(float t0, float v0, float t1, float v1)
        {
            float slope = t1 != t0 ? (v1 - v0) / (t1 - t0) : 0f;
            return new Curve(new Key(t0, v0, slope, slope), new Key(t1, v1, slope, slope));
        }

        /// <summary>From (t0, v0) to (t1, v1) starting and ending flat (smoothstep).</summary>
        public static Curve EaseInOut(float t0, float v0, float t1, float v1)
            => new Curve(new Key(t0, v0), new Key(t1, v1));

        /// <summary>The same value at all times.</summary>
        public static Curve Constant(float t0, float t1, float value)
            => new Curve(new Key(t0, value), new Key(t1, value));
    }
}
