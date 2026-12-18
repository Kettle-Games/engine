using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text.Json;

namespace Kettle.XrMock
{
    /// <summary>
    /// Scripted controllers for the mock runtime (<c>KETTLE_XR_MOCK_HANDS=file.json</c>): keyframes per hand by frame
    /// (counted in xrWaitFrame), linearly interpolated; buttons hold the earlier key's value.
    /// <code>{ "right": [ { "f": 0, "pos": [0.25, -0.35, 0.3], "yaw": 0, "pitch": -35, "trigger": 0 },
    ///                    { "f": 120, "trigger": 1, "pos": [0.25, -0.35, 0.3] } ], "left": [ ... ] }</code>
    /// Positions are tracking space in metres (Unity convention: x right, y up, z forward); yaw/pitch in degrees
    /// (pitch positive = down). The mock answers actions by their names: aim, grip (both the hand's pose), trigger,
    /// squeeze, thumbstick ("stick": [x, y]) and primary.
    /// </summary>
    static class MockHands
    {
        public struct Key
        {
            public long F;
            public Vector3 Pos;
            public float Yaw, Pitch, Trigger, Squeeze;
            public Vector2 Stick;
            public bool Primary;
        }
        static readonly List<Key>[] keys = { new List<Key>(), new List<Key>() };
        public static bool Any => keys[0].Count + keys[1].Count > 0;

        public static void Load(string path)
        {
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            for (int h = 0; h < 2; h++)
            {
                if (!doc.RootElement.TryGetProperty(h == 0 ? "left" : "right", out var arr)) continue;
                Key prev = new Key { Pos = new Vector3(h == 0 ? -0.25f : 0.25f, -0.35f, 0.3f) };
                foreach (var k in arr.EnumerateArray())
                {
                    var key = prev;
                    key.F = k.GetProperty("f").GetInt64();
                    if (k.TryGetProperty("pos", out var p)) key.Pos = new Vector3(p[0].GetSingle(), p[1].GetSingle(), p[2].GetSingle());
                    if (k.TryGetProperty("yaw", out var y)) key.Yaw = y.GetSingle();
                    if (k.TryGetProperty("pitch", out var pi)) key.Pitch = pi.GetSingle();
                    if (k.TryGetProperty("trigger", out var t)) key.Trigger = t.GetSingle();
                    if (k.TryGetProperty("squeeze", out var s)) key.Squeeze = s.GetSingle();
                    if (k.TryGetProperty("stick", out var st)) key.Stick = new Vector2(st[0].GetSingle(), st[1].GetSingle());
                    if (k.TryGetProperty("primary", out var pr)) key.Primary = pr.GetBoolean();
                    keys[h].Add(key);
                    prev = key;
                }
                keys[h].Sort((a, b) => a.F.CompareTo(b.F));
            }
        }

        public static bool Has(int hand) => keys[hand].Count > 0;

        public static Key At(int hand, long frame)
        {
            var l = keys[hand];
            if (l.Count == 0) return default;
            if (frame <= l[0].F) return l[0];
            for (int i = 1; i < l.Count; i++)
            {
                if (frame > l[i].F) continue;
                var a = l[i - 1]; var b = l[i];
                float t = (frame - a.F) / (float)Math.Max(1, b.F - a.F);
                return new Key
                {
                    F = frame, Pos = Vector3.Lerp(a.Pos, b.Pos, t), Yaw = a.Yaw + (b.Yaw - a.Yaw) * t, Pitch = a.Pitch + (b.Pitch - a.Pitch) * t,
                    Trigger = a.Trigger + (b.Trigger - a.Trigger) * t, Squeeze = a.Squeeze + (b.Squeeze - a.Squeeze) * t,
                    Stick = Vector2.Lerp(a.Stick, b.Stick, t), Primary = a.Primary,
                };
            }
            return l[^1];
        }

        public static Quaternion Rotation(in Key k) => Quaternion.CreateFromYawPitchRoll(k.Yaw * MathF.PI / 180f, k.Pitch * MathF.PI / 180f, 0);
    }
}
