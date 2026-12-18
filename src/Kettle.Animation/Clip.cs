using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Animation
{
    /// <summary>How values between two keys are found.</summary>
    public enum Interpolation
    {
        /// <summary>Hold the earlier key's value until the next key.</summary>
        Step,
        /// <summary>Straight line (slerp for rotations).</summary>
        Linear,
        /// <summary>Cubic Hermite with per-key in and out tangents, as in glTF.</summary>
        CubicSpline,
    }

    /// <summary>Which part of a bone's transform a track animates.</summary>
    public enum TrackPath { Translation, Rotation, Scale }

    /// <summary>
    /// Keyframes for one part of one bone. <see cref="Values"/> holds 3 floats per value for translation and scale,
    /// 4 (x, y, z, w) for rotation. With <see cref="Interpolation.CubicSpline"/> each key stores three values in a
    /// row — in-tangent, value, out-tangent — exactly like glTF, so glTF sampler data can be used unchanged.
    /// </summary>
    public sealed class Track
    {
        public int Bone;
        public TrackPath Path;
        public Interpolation Interpolation = Interpolation.Linear;
        /// <summary>Key times in seconds, strictly increasing.</summary>
        public float[] Times;
        public float[] Values;

        public Track() { }
        public Track(int bone, TrackPath path, Interpolation interpolation, float[] times, float[] values)
        {
            Bone = bone; Path = path; Interpolation = interpolation; Times = times; Values = values;
        }
    }

    /// <summary>A named marker on a clip's timeline, raised by the state machine when playback crosses it.</summary>
    public struct ClipEvent
    {
        public float Time;
        public string Name;
        public ClipEvent(float time, string name) { Time = time; Name = name; }
    }

    /// <summary>
    /// An animation: tracks of keyframes for some bones, plus events. Sampling binary-searches the keys and never
    /// allocates.
    /// </summary>
    public sealed class Clip
    {
        public string Name;
        /// <summary>Whether playback wraps around at the end (used by the state machine and <see cref="WrapTime"/>).</summary>
        public bool Loop = true;
        public readonly List<Track> Tracks = new List<Track>();
        /// <summary>Events; keep them sorted by time so they are raised in order (<see cref="SortEvents"/>).</summary>
        public readonly List<ClipEvent> Events = new List<ClipEvent>();

        float _length;

        public Clip() { }
        public Clip(string name) { Name = name; }

        /// <summary>Length in seconds. Left at 0, it is the last key time over all tracks.</summary>
        public float Length
        {
            get
            {
                if (_length > 0f) return _length;
                float l = 0f;
                for (int i = 0; i < Tracks.Count; i++)
                {
                    var t = Tracks[i].Times;
                    if (t != null && t.Length > 0 && t[t.Length - 1] > l) l = t[t.Length - 1];
                }
                if (l > 0f) _length = l;
                return l;
            }
            set => _length = value;
        }

        /// <summary>Sorts <see cref="Events"/> by time (call after adding events out of order; allocates).</summary>
        public void SortEvents() => Events.Sort((a, b) => a.Time.CompareTo(b.Time));

        /// <summary>
        /// Maps a playback time to a time inside the clip: wraps for looping clips, clamps to [0, Length] otherwise.
        /// </summary>
        public float WrapTime(float time)
        {
            float len = Length;
            if (len <= 0f) return 0f;
            if (!Loop) return time < 0f ? 0f : time > len ? len : time;
            float t = time % len;
            return t < 0f ? t + len : t;
        }

        /// <summary>
        /// Writes the clip's values at <paramref name="time"/> (seconds, clamped to each track's keys — wrap looping
        /// time with <see cref="WrapTime"/> first) into <paramref name="into"/>. Bones without tracks keep what
        /// <paramref name="into"/> already has.
        /// </summary>
        public void Sample(float time, Pose into)
        {
            var local = into.Local;
            for (int i = 0; i < Tracks.Count; i++)
            {
                Track tr = Tracks[i];
                if ((uint)tr.Bone >= (uint)local.Length || tr.Times == null || tr.Times.Length == 0) continue;
                switch (tr.Path)
                {
                    case TrackPath.Translation: local[tr.Bone].T = SampleVector(tr, time); break;
                    case TrackPath.Scale: local[tr.Bone].S = SampleVector(tr, time); break;
                    case TrackPath.Rotation: local[tr.Bone].R = SampleRotation(tr, time); break;
                }
            }
        }

        /// <summary>
        /// The bone's animated translation at <paramref name="time"/>, or <paramref name="fallback"/> when the clip
        /// has no translation track for it.
        /// </summary>
        public Vector3 SampleTranslation(int bone, float time, Vector3 fallback)
        {
            for (int i = 0; i < Tracks.Count; i++)
            {
                Track tr = Tracks[i];
                if (tr.Bone == bone && tr.Path == TrackPath.Translation && tr.Times != null && tr.Times.Length > 0)
                    return SampleVector(tr, time);
            }
            return fallback;
        }

        /// <summary>Largest key index i with times[i] &lt;= t, given times[0] &lt; t &lt; times[^1].</summary>
        static int FindKey(float[] times, float t)
        {
            int lo = 0, hi = times.Length - 1;
            while (hi - lo > 1)
            {
                int mid = (lo + hi) >> 1;
                if (times[mid] <= t) lo = mid; else hi = mid;
            }
            return lo;
        }

        static Vector3 V3(float[] v, int o) => new Vector3(v[o], v[o + 1], v[o + 2]);
        static Quaternion Q4(float[] v, int o) => new Quaternion(v[o], v[o + 1], v[o + 2], v[o + 3]);

        static Vector3 SampleVector(Track tr, float t)
        {
            float[] times = tr.Times, v = tr.Values;
            int n = times.Length;
            bool cubic = tr.Interpolation == Interpolation.CubicSpline;
            int ks = cubic ? 9 : 3, vo = cubic ? 3 : 0;
            if (n == 1 || t <= times[0]) return V3(v, vo);
            if (t >= times[n - 1]) return V3(v, (n - 1) * ks + vo);
            int i = FindKey(times, t);
            float td = times[i + 1] - times[i];
            float s = td > 0f ? (t - times[i]) / td : 0f;
            switch (tr.Interpolation)
            {
                case Interpolation.Step: return V3(v, i * 3);
                case Interpolation.Linear: return Vector3.Lerp(V3(v, i * 3), V3(v, i * 3 + 3), s);
                default:
                    Hermite(s, td, out float h00, out float h10, out float h01, out float h11);
                    int k0 = i * 9, k1 = k0 + 9;
                    return h00 * V3(v, k0 + 3) + h10 * V3(v, k0 + 6) + h01 * V3(v, k1 + 3) + h11 * V3(v, k1);
            }
        }

        static Quaternion SampleRotation(Track tr, float t)
        {
            float[] times = tr.Times, v = tr.Values;
            int n = times.Length;
            bool cubic = tr.Interpolation == Interpolation.CubicSpline;
            int ks = cubic ? 12 : 4, vo = cubic ? 4 : 0;
            if (n == 1 || t <= times[0]) return Quaternion.Normalize(Q4(v, vo));
            if (t >= times[n - 1]) return Quaternion.Normalize(Q4(v, (n - 1) * ks + vo));
            int i = FindKey(times, t);
            float td = times[i + 1] - times[i];
            float s = td > 0f ? (t - times[i]) / td : 0f;
            switch (tr.Interpolation)
            {
                case Interpolation.Step: return Quaternion.Normalize(Q4(v, i * 4));
                case Interpolation.Linear: return Quaternion.Normalize(Quaternion.Slerp(Q4(v, i * 4), Q4(v, i * 4 + 4), s));
                default:
                    Hermite(s, td, out float h00, out float h10, out float h01, out float h11);
                    int k0 = i * 12, k1 = k0 + 12;
                    Quaternion q = Q4(v, k0 + 4) * h00 + Q4(v, k0 + 8) * h10 + Q4(v, k1 + 4) * h01 + Q4(v, k1) * h11;
                    return Quaternion.Normalize(q);
            }
        }

        /// <summary>Hermite basis at s, with the tangent terms already scaled by the key interval td.</summary>
        static void Hermite(float s, float td, out float h00, out float h10, out float h01, out float h11)
        {
            float s2 = s * s, s3 = s2 * s;
            h00 = 2f * s3 - 3f * s2 + 1f;
            h10 = (s3 - 2f * s2 + s) * td;
            h01 = -2f * s3 + 3f * s2;
            h11 = (s3 - s2) * td;
        }
    }
}
