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
    /// Bare hands (XR_EXT_hand_tracking): <c>"hand": true</c> makes that hand a tracked hand from that key on (it holds
    /// like a button) and its controller inactive; "pos"/"yaw"/"pitch" are then the palm's (fingers forward, palm down),
    /// "pinch" 0..1 brings the thumb and index tips together and "grab" 0..1 curls the fingers into a fist.
    /// <see cref="Joints"/> builds a plausible 26-joint hand from that.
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
            public bool Hand;
            public float Pinch, Grab;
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
                    if (k.TryGetProperty("hand", out var hd)) key.Hand = hd.GetBoolean();
                    if (k.TryGetProperty("pinch", out var pn)) key.Pinch = pn.GetSingle();
                    if (k.TryGetProperty("grab", out var gr)) key.Grab = gr.GetSingle();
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
                    Hand = a.Hand, Pinch = a.Pinch + (b.Pinch - a.Pinch) * t, Grab = a.Grab + (b.Grab - a.Grab) * t,
                };
            }
            return l[^1];
        }

        public static Quaternion Rotation(in Key k) => Quaternion.CreateFromYawPitchRoll(k.Yaw * MathF.PI / 180f, k.Pitch * MathF.PI / 180f, 0);

        /// <summary>Whether the hand is a scripted bare hand at this frame.</summary>
        public static bool IsHand(int hand, long frame) => Has(hand) && At(hand, frame).Hand;

        // ---- a synthetic hand. Right hand, palm-local (Unity axes: x right, y up = back of the hand, z = toward the
        // fingers), metres; the left hand mirrors x. Index, middle, ring, little: knuckle x, knuckle z, bone lengths
        // (proximal, intermediate, distal).
        static readonly float[] knuckleX = { -0.024f, 0f, 0.02f, 0.037f };
        static readonly float[] knuckleZ = { 0.045f, 0.048f, 0.044f, 0.036f };
        static readonly float[,] bone = { { 0.040f, 0.025f, 0.022f }, { 0.045f, 0.028f, 0.024f }, { 0.042f, 0.026f, 0.023f }, { 0.032f, 0.020f, 0.020f } };
        static readonly float[] flex = { 80f, 100f, 70f };   // a fist's bend at each finger joint, degrees
        static readonly Vector3[] local = new Vector3[26];
        static readonly float[] radius = new float[26];

        /// <summary>The 26 joints (XrHandJointEXT order) of a scripted hand in tracking space, Unity axes: positions,
        /// rotations (+z along the bone toward the tip, +y out of the back of the hand) and radii.</summary>
        public static void Joints(int hand, in Key k, Span<Vector3> pos, Span<Quaternion> rot, Span<float> rad)
        {
            float pinch = Math.Clamp(k.Pinch, 0, 1), grab = Math.Clamp(k.Grab, 0, 1);
            local[0] = Vector3.Zero; radius[0] = 0.02f;                       // palm (middle of the middle metacarpal)
            local[1] = new Vector3(0, 0, -0.045f); radius[1] = 0.02f;         // wrist
            // fingers: each a chain bending toward the palm by its curl
            for (int f = 0; f < 4; f++)
            {
                int b = 6 + f * 5;
                float curl = f == 0 ? Math.Max(grab, pinch * 0.6f) : Math.Max(grab, pinch * 0.15f);
                local[b] = new Vector3(knuckleX[f] * 0.45f, 0, -0.035f);    // metacarpal (its base)
                var p = new Vector3(knuckleX[f], 0, knuckleZ[f]);
                local[b + 1] = p;                                                // proximal (the knuckle)
                float a = 0;
                for (int i = 0; i < 3; i++)
                {
                    a += curl * flex[i] * MathF.PI / 180f;
                    p += new Vector3(0, -MathF.Sin(a), MathF.Cos(a)) * bone[f, i];
                    local[b + 2 + i] = p;                                        // intermediate, distal, tip
                }
                for (int i = 0; i < 5; i++) radius[b + i] = i == 4 ? 0.007f : 0.009f;
            }
            // thumb: metacarpal from the heel of the hand, pointing out and forward; its tip goes to the index tip by
            // the pinch, over the curled fingers by the grab
            local[2] = new Vector3(-0.02f, -0.015f, -0.03f);
            local[3] = local[2] + Vector3.Normalize(new Vector3(-0.55f, -0.25f, 0.8f)) * 0.04f;
            var openTip = local[3] + Vector3.Normalize(new Vector3(-0.25f, -0.2f, 1f)) * 0.06f;
            var pinchTip = local[10] + new Vector3(-0.011f, 0, 0);
            var fistTip = new Vector3(-0.005f, -0.04f, 0.055f);
            var tip = Vector3.Lerp(openTip, pinchTip, pinch);
            tip = Vector3.Lerp(tip, fistTip, grab);
            var mid = Vector3.Lerp(local[3], tip, 0.55f) + new Vector3(-0.008f, 0, 0);   // the thumb's knuckle bows outward
            local[4] = mid; local[5] = tip;
            radius[2] = radius[3] = radius[4] = 0.011f; radius[5] = 0.008f;

            var hr = Rotation(k);
            var up = Vector3.UnitY;
            for (int i = 0; i < 26; i++)
            {
                var l = local[i];
                if (hand == 0) l.X = -l.X;
                pos[i] = k.Pos + Vector3.Transform(l, hr);
                rad[i] = radius[i];
            }
            // orientations from the bones: +z toward the next joint (a tip keeps its bone's), +y the back of the hand
            var palmRot = hr;
            rot[0] = rot[1] = palmRot;
            for (int i = 2; i < 26; i++)
            {
                bool isTip = i == 5 || (i >= 10 && (i - 10) % 5 == 0);
                var d = isTip ? pos[i] - pos[i - 1] : pos[i + 1] - pos[i];
                rot[i] = Look(Vector3.Normalize(d), Vector3.Transform(up, hr));
            }
        }

        static Quaternion Look(Vector3 forward, Vector3 up)
        {
            var right = Vector3.Cross(up, forward);
            if (right.LengthSquared() < 1e-8f) right = Vector3.UnitX;
            right = Vector3.Normalize(right);
            up = Vector3.Cross(forward, right);
            var m = new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, forward.X, forward.Y, forward.Z, 0, 0, 0, 0, 1);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        }
    }
}
