using System;

namespace Kettle.Animation
{
    /// <summary>Easing shapes for tweens. All go from 0 at t=0 to 1 at t=1.</summary>
    public enum EaseKind
    {
        Linear,
        InQuad, OutQuad, InOutQuad,
        InCubic, OutCubic, InOutCubic,
        /// <summary>Overshoots past 1, then settles.</summary>
        OutBack,
        /// <summary>Springs past 1 a few times, then settles.</summary>
        OutElastic,
        /// <summary>Bounces against 1 like a dropped ball.</summary>
        OutBounce,
        /// <summary>3t² − 2t³.</summary>
        SmoothStep,
    }

    /// <summary>Easing functions (standard formulas).</summary>
    public static class Ease
    {
        /// <summary>Eases <paramref name="t"/> (clamped to 0..1).</summary>
        public static float Apply(EaseKind kind, float t)
        {
            if (t <= 0f) return 0f;
            if (t >= 1f) return 1f;
            float u;
            switch (kind)
            {
                case EaseKind.InQuad: return t * t;
                case EaseKind.OutQuad: u = 1f - t; return 1f - u * u;
                case EaseKind.InOutQuad: if (t < 0.5f) return 2f * t * t; u = 2f - 2f * t; return 1f - u * u * 0.5f;
                case EaseKind.InCubic: return t * t * t;
                case EaseKind.OutCubic: u = 1f - t; return 1f - u * u * u;
                case EaseKind.InOutCubic: if (t < 0.5f) return 4f * t * t * t; u = 2f - 2f * t; return 1f - u * u * u * 0.5f;
                case EaseKind.OutBack:
                {
                    const float c1 = 1.70158f, c3 = c1 + 1f;
                    u = t - 1f;
                    return 1f + c3 * u * u * u + c1 * u * u;
                }
                case EaseKind.OutElastic:
                    return MathF.Pow(2f, -10f * t) * MathF.Sin((t * 10f - 0.75f) * (2f * MathF.PI / 3f)) + 1f;
                case EaseKind.OutBounce: return Bounce(t);
                case EaseKind.SmoothStep: return t * t * (3f - 2f * t);
                default: return t;
            }
        }

        static float Bounce(float t)
        {
            const float n = 7.5625f, d = 2.75f;
            if (t < 1f / d) return n * t * t;
            if (t < 2f / d) { t -= 1.5f / d; return n * t * t + 0.75f; }
            if (t < 2.5f / d) { t -= 2.25f / d; return n * t * t + 0.9375f; }
            t -= 2.625f / d;
            return n * t * t + 0.984375f;
        }
    }
}
