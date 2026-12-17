using System;

namespace UnityEngine
{
    public enum WrapMode
    {
        Once = 1,
        Loop = 2,
        PingPong = 4,
        Default = 0,
        ClampForever = 8,
        Clamp = 1
    }

    public enum WeightedMode
    {
        None = 0,
        In = 1,
        Out = 2,
        Both = 3
    }

    [Serializable]
    public struct Keyframe
    {
        float m_Time;
        float m_Value;
        float m_InTangent;
        float m_OutTangent;
        int m_WeightedMode;
        float m_InWeight;
        float m_OutWeight;

        public Keyframe(float time, float value)
        {
            m_Time = time; m_Value = value; m_InTangent = 0; m_OutTangent = 0;
            m_WeightedMode = 0; m_InWeight = 0; m_OutWeight = 0;
        }
        public Keyframe(float time, float value, float inTangent, float outTangent)
        {
            m_Time = time; m_Value = value; m_InTangent = inTangent; m_OutTangent = outTangent;
            m_WeightedMode = 0; m_InWeight = 0; m_OutWeight = 0;
        }
        public Keyframe(float time, float value, float inTangent, float outTangent, float inWeight, float outWeight)
        {
            m_Time = time; m_Value = value; m_InTangent = inTangent; m_OutTangent = outTangent;
            m_WeightedMode = (int)WeightedMode.Both; m_InWeight = inWeight; m_OutWeight = outWeight;
        }

        public float time { get => m_Time; set => m_Time = value; }
        public float value { get => m_Value; set => m_Value = value; }
        public float inTangent { get => m_InTangent; set => m_InTangent = value; }
        public float outTangent { get => m_OutTangent; set => m_OutTangent = value; }
        public float inWeight { get => m_InWeight; set => m_InWeight = value; }
        public float outWeight { get => m_OutWeight; set => m_OutWeight = value; }
        public WeightedMode weightedMode { get => (WeightedMode)m_WeightedMode; set => m_WeightedMode = (int)value; }
    }

    [Serializable]
    public class AnimationCurve
    {
        Keyframe[] m_Keys;
        int m_Count;
        WrapMode m_PreWrapMode = WrapMode.ClampForever;
        WrapMode m_PostWrapMode = WrapMode.ClampForever;

        public AnimationCurve() { m_Keys = new Keyframe[4]; m_Count = 0; }
        public AnimationCurve(params Keyframe[] keys)
        {
            m_Keys = new Keyframe[Math.Max(4, keys == null ? 0 : keys.Length)];
            if (keys != null)
            {
                Array.Copy(keys, m_Keys, keys.Length);
                m_Count = keys.Length;
                Array.Sort(m_Keys, 0, m_Count, KeyComparer.Instance);
            }
        }

        sealed class KeyComparer : System.Collections.Generic.IComparer<Keyframe>
        {
            public static readonly KeyComparer Instance = new KeyComparer();
            public int Compare(Keyframe a, Keyframe b) => a.time.CompareTo(b.time);
        }

        public Keyframe[] keys
        {
            get { var r = new Keyframe[m_Count]; Array.Copy(m_Keys, r, m_Count); return r; }
            set
            {
                int n = value == null ? 0 : value.Length;
                if (m_Keys.Length < n) m_Keys = new Keyframe[n];
                if (n > 0) Array.Copy(value, m_Keys, n);
                m_Count = n;
                Array.Sort(m_Keys, 0, m_Count, KeyComparer.Instance);
            }
        }

        public int length { get => m_Count; }
        public Keyframe this[int index] { get { if ((uint)index >= (uint)m_Count) throw new IndexOutOfRangeException(); return m_Keys[index]; } }

        public WrapMode preWrapMode { get => m_PreWrapMode; set => m_PreWrapMode = value; }
        public WrapMode postWrapMode { get => m_PostWrapMode; set => m_PostWrapMode = value; }

        public int AddKey(float time, float value) => AddKey(new Keyframe(time, value));
        public int AddKey(Keyframe key)
        {
            int idx = 0;
            while (idx < m_Count && m_Keys[idx].time < key.time) idx++;
            if (idx < m_Count && m_Keys[idx].time == key.time) return -1;
            if (m_Count == m_Keys.Length) Array.Resize(ref m_Keys, Math.Max(4, m_Count * 2));
            for (int i = m_Count; i > idx; i--) m_Keys[i] = m_Keys[i - 1];
            m_Keys[idx] = key;
            m_Count++;
            return idx;
        }

        public void RemoveKey(int index)
        {
            if ((uint)index >= (uint)m_Count) throw new IndexOutOfRangeException("Index out of bounds");
            for (int i = index; i < m_Count - 1; i++) m_Keys[i] = m_Keys[i + 1];
            m_Count--;
        }

        public int MoveKey(int index, Keyframe key)
        {
            if ((uint)index >= (uint)m_Count) throw new IndexOutOfRangeException("Index out of bounds");
            RemoveKey(index);
            int idx = AddKey(key);
            if (idx < 0) { AddKey(new Keyframe(key.time + 1e-4f, key.value, key.inTangent, key.outTangent)); idx = 0; }
            return idx;
        }

        public void SmoothTangents(int index, float weight)
        {
            if ((uint)index >= (uint)m_Count) return;
            float slope;
            if (m_Count == 1) slope = 0f;
            else if (index == 0) slope = Slope(0, 1);
            else if (index == m_Count - 1) slope = Slope(m_Count - 2, m_Count - 1);
            else
            {
                // Catmull-Rom style: slope between neighbours
                float dt = m_Keys[index + 1].time - m_Keys[index - 1].time;
                slope = dt > 0f ? (m_Keys[index + 1].value - m_Keys[index - 1].value) / dt : 0f;
            }
            m_Keys[index].inTangent = slope * (1f - weight);
            m_Keys[index].outTangent = slope * (1f - weight);
        }
        float Slope(int a, int b)
        {
            float dt = m_Keys[b].time - m_Keys[a].time;
            return dt > 0f ? (m_Keys[b].value - m_Keys[a].value) / dt : 0f;
        }

        public float Evaluate(float time)
        {
            int n = m_Count;
            if (n == 0) return 0f;
            if (n == 1) return m_Keys[0].value;
            float t0 = m_Keys[0].time, t1 = m_Keys[n - 1].time;
            float duration = t1 - t0;
            if (time < t0) time = Wrap(time, t0, t1, duration, m_PreWrapMode, true);
            else if (time > t1) time = Wrap(time, t0, t1, duration, m_PostWrapMode, false);

            if (time <= t0) return m_Keys[0].value;
            if (time >= t1) return m_Keys[n - 1].value;

            // binary search for the segment
            int lo = 0, hi = n - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (m_Keys[mid].time <= time) lo = mid; else hi = mid;
            }
            return Hermite(ref m_Keys[lo], ref m_Keys[hi], time);
        }

        static float Wrap(float time, float t0, float t1, float duration, WrapMode mode, bool pre)
        {
            switch (mode)
            {
                case WrapMode.Loop:
                    if (duration <= 0f) return t0;
                    return t0 + Mathf.Repeat(time - t0, duration);
                case WrapMode.PingPong:
                    if (duration <= 0f) return t0;
                    return t0 + Mathf.PingPong(time - t0, duration);
                default:
                    return pre ? t0 : t1;
            }
        }

        static float Hermite(ref Keyframe a, ref Keyframe b, float time)
        {
            float dt = b.time - a.time;
            if (dt <= 0f) return b.value;
            float m0 = a.outTangent, m1 = b.inTangent;
            if (float.IsInfinity(m0) || float.IsInfinity(m1)) return a.value; // stepped
            float t = (time - a.time) / dt;
            float t2 = t * t, t3 = t2 * t;
            float h00 = 2f * t3 - 3f * t2 + 1f;
            float h10 = t3 - 2f * t2 + t;
            float h01 = -2f * t3 + 3f * t2;
            float h11 = t3 - t2;
            return h00 * a.value + h10 * dt * m0 + h01 * b.value + h11 * dt * m1;
        }

        public static AnimationCurve Constant(float timeStart, float timeEnd, float value)
            => new AnimationCurve(new Keyframe(timeStart, value, 0f, 0f), new Keyframe(timeEnd, value, 0f, 0f));
        public static AnimationCurve Linear(float timeStart, float valueStart, float timeEnd, float valueEnd)
        {
            float tangent = (timeEnd - timeStart) != 0f ? (valueEnd - valueStart) / (timeEnd - timeStart) : 0f;
            return new AnimationCurve(new Keyframe(timeStart, valueStart, 0f, tangent), new Keyframe(timeEnd, valueEnd, tangent, 0f));
        }
        public static AnimationCurve EaseInOut(float timeStart, float valueStart, float timeEnd, float valueEnd)
            => new AnimationCurve(new Keyframe(timeStart, valueStart, 0f, 0f), new Keyframe(timeEnd, valueEnd, 0f, 0f));
    }

    public enum GradientMode
    {
        Blend = 0,
        Fixed = 1,
        PerceptualBlend = 2
    }

    [Serializable]
    public struct GradientColorKey
    {
        public Color color;
        public float time;
        public GradientColorKey(Color col, float time) { color = col; this.time = time; }
    }

    [Serializable]
    public struct GradientAlphaKey
    {
        public float alpha;
        public float time;
        public GradientAlphaKey(float alpha, float time) { this.alpha = alpha; this.time = time; }
    }

    [Serializable]
    public class Gradient
    {
        GradientColorKey[] m_Color;
        GradientAlphaKey[] m_Alpha;
        int m_NumColor, m_NumAlpha;
        GradientMode m_Mode = GradientMode.Blend;

        public Gradient()
        {
            m_Color = new GradientColorKey[8];
            m_Alpha = new GradientAlphaKey[8];
            m_Color[0] = new GradientColorKey(Color.white, 0f);
            m_Color[1] = new GradientColorKey(Color.white, 1f);
            m_Alpha[0] = new GradientAlphaKey(1f, 0f);
            m_Alpha[1] = new GradientAlphaKey(1f, 1f);
            m_NumColor = 2; m_NumAlpha = 2;
        }

        public GradientMode mode { get => m_Mode; set => m_Mode = value; }

        public GradientColorKey[] colorKeys
        {
            get { var r = new GradientColorKey[m_NumColor]; Array.Copy(m_Color, r, m_NumColor); return r; }
            set { SetKeys(value, alphaKeys); }
        }
        public GradientAlphaKey[] alphaKeys
        {
            get { var r = new GradientAlphaKey[m_NumAlpha]; Array.Copy(m_Alpha, r, m_NumAlpha); return r; }
            set { SetKeys(colorKeys, value); }
        }

        public void SetKeys(GradientColorKey[] colorKeys, GradientAlphaKey[] alphaKeys)
        {
            int nc = colorKeys == null ? 0 : Math.Min(colorKeys.Length, 8);
            int na = alphaKeys == null ? 0 : Math.Min(alphaKeys.Length, 8);
            for (int i = 0; i < nc; i++) m_Color[i] = colorKeys[i];
            for (int i = 0; i < na; i++) m_Alpha[i] = alphaKeys[i];
            m_NumColor = nc; m_NumAlpha = na;
            // insertion sort (stable, no allocation)
            for (int i = 1; i < nc; i++)
            {
                var k = m_Color[i]; int j = i - 1;
                while (j >= 0 && m_Color[j].time > k.time) { m_Color[j + 1] = m_Color[j]; j--; }
                m_Color[j + 1] = k;
            }
            for (int i = 1; i < na; i++)
            {
                var k = m_Alpha[i]; int j = i - 1;
                while (j >= 0 && m_Alpha[j].time > k.time) { m_Alpha[j + 1] = m_Alpha[j]; j--; }
                m_Alpha[j + 1] = k;
            }
        }

        public Color Evaluate(float time)
        {
            time = Mathf.Clamp01(time);
            Color c = EvalColor(time);
            c.a = EvalAlpha(time);
            return c;
        }

        Color EvalColor(float time)
        {
            int n = m_NumColor;
            if (n == 0) return Color.white;
            if (time <= m_Color[0].time) return m_Color[0].color;
            if (time >= m_Color[n - 1].time) return m_Color[n - 1].color;
            for (int i = 1; i < n; i++)
            {
                if (time <= m_Color[i].time)
                {
                    var a = m_Color[i - 1]; var b = m_Color[i];
                    if (m_Mode == GradientMode.Fixed) return b.color;
                    float span = b.time - a.time;
                    float t = span > 0f ? (time - a.time) / span : 1f;
                    return Color.LerpUnclamped(a.color, b.color, t);
                }
            }
            return m_Color[n - 1].color;
        }

        float EvalAlpha(float time)
        {
            int n = m_NumAlpha;
            if (n == 0) return 1f;
            if (time <= m_Alpha[0].time) return m_Alpha[0].alpha;
            if (time >= m_Alpha[n - 1].time) return m_Alpha[n - 1].alpha;
            for (int i = 1; i < n; i++)
            {
                if (time <= m_Alpha[i].time)
                {
                    var a = m_Alpha[i - 1]; var b = m_Alpha[i];
                    if (m_Mode == GradientMode.Fixed) return b.alpha;
                    float span = b.time - a.time;
                    float t = span > 0f ? (time - a.time) / span : 1f;
                    return a.alpha + (b.alpha - a.alpha) * t;
                }
            }
            return m_Alpha[n - 1].alpha;
        }
    }
}
