using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Kettle.Platform.Xr
{
    /// <summary>One controller as of this frame's predicted display time, in tracking space (engine/Unity handedness).
    /// With hand tracking and no active controller, the bare hand fills it: grip = the palm, aim = a ray from the
    /// shoulder through the knuckles, Trigger = pinch, Squeeze = grab (<see cref="FromHand"/>).</summary>
    public struct XrHand
    {
        public bool Active, GripValid, AimValid;
        /// <summary>The hand itself is tracked this frame (XR_EXT_hand_tracking): <see cref="XrInput.Joints"/> are valid.</summary>
        public bool Tracked;
        /// <summary>The controller values come from the tracked hand (no controller active in that hand).</summary>
        public bool FromHand;
        /// <summary>Tracked hands: thumb tip to index tip, 0 (apart) .. 1 (touching); fingers curled into a fist, 0 .. 1.</summary>
        public float Pinch, Grab;
        public Vector3 GripPosition, AimPosition;
        public Quaternion GripRotation, AimRotation;
        public float Trigger, Squeeze;
        public Vector2 Stick;
        public bool Primary, PrimaryPressed, PrimaryReleased;
        /// <summary>The aim pose's forward (+z in Unity terms).</summary>
        public Vector3 AimForward => Vector3.Transform(Vector3.UnitZ, AimRotation);
    }

    /// <summary>A tracked hand's 26 joints (XR_EXT_hand_tracking's default set, indexed by <see cref="XrHandJoint"/>) in
    /// tracking space, engine/Unity handedness: each joint's +Z runs along the bone toward the fingertip, +Y out of the
    /// back of the hand.</summary>
    public sealed class XrHandJoints
    {
        public readonly Vector3[] Position = new Vector3[XrConst.HandJointCount];
        public readonly Quaternion[] Rotation = new Quaternion[XrConst.HandJointCount];
        public readonly float[] Radius = new float[XrConst.HandJointCount];
        public Vector3 this[XrHandJoint j] => Position[(int)j];
    }

    /// <summary>
    /// Controllers through OpenXR actions: one action set ("kettle") with aim and grip poses, trigger, squeeze,
    /// thumbstick, a primary button and haptics, per hand (subaction paths /user/hand/left and /right), with suggested
    /// bindings for the Khronos simple controller, Oculus Touch, Valve Index and WMR controllers. Synced once a frame
    /// after xrWaitFrame/xrBeginFrame; nothing allocates per frame.
    /// </summary>
    public unsafe sealed class XrInput
    {
        public const int Left = 0, Right = 1;
        public readonly XrHand[] Hands = new XrHand[2];
        readonly XrApi api;
        readonly ulong session;
        ulong set, aimAct, gripAct, triggerAct, squeezeAct, stickAct, primaryAct, hapticAct;
        readonly ulong[] handPath = new ulong[2];
        readonly ulong[] aimSpace = new ulong[2], gripSpace = new ulong[2];
        public bool Ready { get; private set; }

        // hand tracking (XR_EXT_hand_tracking): one tracker per hand, a native buffer of 26 joint locations per hand
        public readonly XrHandJoints[] Joints = { new XrHandJoints(), new XrHandJoints() };
        readonly ulong[] tracker = new ulong[2];
        XrHandJointLocationEXT* jointBuf;
        public bool HandTracking => tracker[0] != 0 || tracker[1] != 0;
        public long JointsLocated { get; private set; }

        readonly Action<string> Log;

        internal XrInput(XrApi api, ulong instance, ulong session, bool handTracking, Action<string> log)
        {
            this.api = api; this.session = session; Log = log ?? (_ => { });
            if (handTracking) CreateHandTrackers();
            handPath[0] = api.Path("/user/hand/left"); handPath[1] = api.Path("/user/hand/right");

            var si = new XrActionSetCreateInfo { Type = XrType.ActionSetCreateInfo, Priority = 0 };
            XrApi.SetString(si.ActionSetName, 64, "kettle"); XrApi.SetString(si.LocalizedActionSetName, 128, "Kettle");
            ulong s; api.Check(api.CreateActionSet(instance, &si, &s), "xrCreateActionSet"); set = s;

            aimAct = Action("aim", "Aim", XrActionType.Pose);
            gripAct = Action("grip", "Grip", XrActionType.Pose);
            triggerAct = Action("trigger", "Trigger", XrActionType.Float);
            squeezeAct = Action("squeeze", "Squeeze", XrActionType.Float);
            stickAct = Action("thumbstick", "Thumbstick", XrActionType.Vector2f);
            primaryAct = Action("primary", "Primary button", XrActionType.Boolean);
            hapticAct = Action("haptic", "Haptics", XrActionType.Vibration);

            // a runtime may reject a profile it doesn't know; each is suggested on its own
            Suggest("/interaction_profiles/khr/simple_controller",
                (aimAct, "aim/pose"), (gripAct, "grip/pose"), (triggerAct, "select/click"), (primaryAct, "menu/click"), (hapticAct, "output/haptic"));
            Suggest("/interaction_profiles/oculus/touch_controller",
                (aimAct, "aim/pose"), (gripAct, "grip/pose"), (triggerAct, "trigger/value"), (squeezeAct, "squeeze/value"),
                (stickAct, "thumbstick"), (hapticAct, "output/haptic"), (primaryAct, "left:x/click"), (primaryAct, "right:a/click"));
            Suggest("/interaction_profiles/valve/index_controller",
                (aimAct, "aim/pose"), (gripAct, "grip/pose"), (triggerAct, "trigger/value"), (squeezeAct, "squeeze/value"),
                (stickAct, "thumbstick"), (primaryAct, "a/click"), (hapticAct, "output/haptic"));
            Suggest("/interaction_profiles/microsoft/motion_controller",
                (aimAct, "aim/pose"), (gripAct, "grip/pose"), (triggerAct, "trigger/value"), (squeezeAct, "squeeze/click"),
                (stickAct, "thumbstick"), (primaryAct, "menu/click"), (hapticAct, "output/haptic"));

            var ai = new XrSessionActionSetsAttachInfo { Type = XrType.SessionActionSetsAttachInfo, CountActionSets = 1, ActionSets = &s };
            api.Check(api.AttachSessionActionSets(session, &ai), "xrAttachSessionActionSets");

            for (int h = 0; h < 2; h++)
            {
                var ci = new XrActionSpaceCreateInfo { Type = XrType.ActionSpaceCreateInfo, Action = aimAct, SubactionPath = handPath[h], PoseInActionSpace = XrPosef.Identity };
                ulong sp; api.Check(api.CreateActionSpace(session, &ci, &sp), "xrCreateActionSpace aim"); aimSpace[h] = sp;
                ci.Action = gripAct;
                api.Check(api.CreateActionSpace(session, &ci, &sp), "xrCreateActionSpace grip"); gripSpace[h] = sp;
            }
            Ready = true;
        }

        ulong Action(string name, string label, XrActionType type)
        {
            var ci = new XrActionCreateInfo { Type = XrType.ActionCreateInfo, ActionType = type, CountSubactionPaths = 2 };
            XrApi.SetString(ci.ActionName, 64, name); XrApi.SetString(ci.LocalizedActionName, 128, label);
            ulong a;
            fixed (ulong* hp = handPath) { ci.SubactionPaths = hp; api.Check(api.CreateAction(set, &ci, &a), "xrCreateAction " + name); }
            return a;
        }

        void Suggest(string profile, params (ulong action, string input)[] binds)
        {
            int n = 0;
            var list = stackalloc XrActionSuggestedBinding[binds.Length * 2];
            foreach (var (action, input) in binds)
            {
                // "left:x/click" binds one hand only; anything else binds both
                string only = input.StartsWith("left:") ? "left" : input.StartsWith("right:") ? "right" : null;
                string path = only != null ? input.Substring(input.IndexOf(':') + 1) : input;
                foreach (var hand in new[] { "left", "right" })
                    if (only == null || only == hand) list[n++] = new XrActionSuggestedBinding { Action = action, Binding = api.Path($"/user/hand/{hand}/input/{path}".Replace("/input/output/", "/output/")) };
            }
            var sb = new XrInteractionProfileSuggestedBinding { Type = XrType.InteractionProfileSuggestedBinding, InteractionProfile = api.Path(profile), CountSuggestedBindings = (uint)n, SuggestedBindings = list };
            var r = api.SuggestInteractionProfileBindings(api.Instance, &sb);
            if (r < 0) Log($"XR: the runtime declined bindings for {profile} ({api.Describe(r)})");
        }

        void CreateHandTrackers()
        {
            jointBuf = (XrHandJointLocationEXT*)NativeMemory.AllocZeroed((nuint)(2 * XrConst.HandJointCount * sizeof(XrHandJointLocationEXT)));
            for (int h = 0; h < 2; h++)
            {
                var ci = new XrHandTrackerCreateInfoEXT { Type = XrType.HandTrackerCreateInfoEXT, Hand = h == Left ? XrConst.HandLeft : XrConst.HandRight, HandJointSet = XrConst.HandJointSetDefault };
                ulong t;
                var r = api.CreateHandTracker(session, &ci, &t);
                if (r < 0) { Log($"XR: xrCreateHandTrackerEXT ({(h == Left ? "left" : "right")}) {api.Describe(r)}"); continue; }
                tracker[h] = t;
            }
            if (HandTracking) Log("XR: hand trackers created (26 joints a hand)");
        }

        /// <summary>Destroys the hand trackers (before the session is destroyed).</summary>
        internal void DestroyHandTrackers()
        {
            for (int h = 0; h < 2; h++)
                if (tracker[h] != 0) { api.DestroyHandTracker(tracker[h]); tracker[h] = 0; Hands[h].Tracked = false; }
            if (jointBuf != null) { NativeMemory.Free(jointBuf); jointBuf = null; }
        }

        /// <summary>Reads every action for the frame (after xrBeginFrame, at its predicted display time), then the hands.</summary>
        internal void Update(ulong space, long time, in XrPosef head)
        {
            if (!Ready) return;
            var active = new XrActiveActionSet { ActionSet = set };
            var sync = new XrActionsSyncInfo { Type = XrType.ActionsSyncInfo, CountActiveActionSets = 1, ActiveActionSets = &active };
            var r = api.SyncActions(session, &sync);
            bool focused = r == XrResult.Success;
            for (int h = 0; h < 2; h++)
            {
                ref var hand = ref Hands[h];
                bool wasPrimary = hand.Primary;
                if (!focused) { bool keep = hand.Primary; hand = default; hand.PrimaryReleased = keep; continue; }
                var gi = new XrActionStateGetInfo { Type = XrType.ActionStateGetInfo, SubactionPath = handPath[h] };
                var fs = new XrActionStateFloat { Type = XrType.ActionStateFloat };
                gi.Action = triggerAct; hand.Trigger = api.GetActionStateFloat(session, &gi, &fs) >= 0 && fs.IsActive != 0 ? fs.CurrentState : 0;
                fs = new XrActionStateFloat { Type = XrType.ActionStateFloat };
                gi.Action = squeezeAct; hand.Squeeze = api.GetActionStateFloat(session, &gi, &fs) >= 0 && fs.IsActive != 0 ? fs.CurrentState : 0;
                var vs = new XrActionStateVector2f { Type = XrType.ActionStateVector2f };
                gi.Action = stickAct; hand.Stick = api.GetActionStateVector2f(session, &gi, &vs) >= 0 && vs.IsActive != 0 ? new Vector2(vs.CurrentState.X, vs.CurrentState.Y) : default;
                var bs = new XrActionStateBoolean { Type = XrType.ActionStateBoolean };
                gi.Action = primaryAct; hand.Primary = api.GetActionStateBoolean(session, &gi, &bs) >= 0 && bs.IsActive != 0 && bs.CurrentState != 0;
                hand.PrimaryPressed = hand.Primary && !wasPrimary; hand.PrimaryReleased = !hand.Primary && wasPrimary;
                var ps = new XrActionStatePose { Type = XrType.ActionStatePose };
                gi.Action = gripAct;
                hand.Active = api.GetActionStatePose(session, &gi, &ps) >= 0 && ps.IsActive != 0;
                hand.GripValid = Locate(gripSpace[h], space, time, out hand.GripPosition, out hand.GripRotation);
                hand.AimValid = Locate(aimSpace[h], space, time, out hand.AimPosition, out hand.AimRotation);
                hand.Active |= hand.AimValid;
            }
            for (int h = 0; h < 2; h++) UpdateHand(h, space, time, head, focused);
        }

        // ------------------------------------------------------------------ hands

        // pinch: thumb tip to index tip centre distance, metres (apart .. touching); a fist: a finger's chord from its
        // proximal joint to its tip over the bones' length (straight 1 .. curled)
        const float PinchOpen = 0.06f, PinchClosed = 0.015f, CurlStraight = 0.95f, CurlFist = 0.45f;

        void UpdateHand(int h, ulong space, long time, in XrPosef head, bool focused)
        {
            ref var hand = ref Hands[h];
            hand.Tracked = hand.FromHand = false; hand.Pinch = hand.Grab = 0;
            if (tracker[h] == 0 || !focused || time == 0) return;
            var buf = jointBuf + h * XrConst.HandJointCount;
            var li = new XrHandJointsLocateInfoEXT { Type = XrType.HandJointsLocateInfoEXT, BaseSpace = space, Time = time };
            var locs = new XrHandJointLocationsEXT { Type = XrType.HandJointLocationsEXT, JointCount = XrConst.HandJointCount, JointLocations = buf };
            if (api.LocateHandJoints(tracker[h], &li, &locs) < 0 || locs.IsActive == 0) return;
            const ulong valid = XrConst.SpaceLocationOrientationValid | XrConst.SpaceLocationPositionValid;
            var j = Joints[h];
            for (int i = 0; i < XrConst.HandJointCount; i++)
            {
                if ((buf[i].LocationFlags & valid) != valid) return;   // a partial hand: not tracked this frame
                j.Position[i] = XrMath.ToUnity(buf[i].Pose.Position);
                j.Rotation[i] = XrMath.ToUnity(buf[i].Pose.Orientation);
                j.Radius[i] = buf[i].Radius;
            }
            JointsLocated++;
            hand.Tracked = true;
            float d = Vector3.Distance(j[XrHandJoint.ThumbTip], j[XrHandJoint.IndexTip]);
            hand.Pinch = Math.Clamp((PinchOpen - d) / (PinchOpen - PinchClosed), 0, 1);
            hand.Grab = (Curl(j, XrHandJoint.MiddleProximal) + Curl(j, XrHandJoint.RingProximal) + Curl(j, XrHandJoint.LittleProximal)) / 3f;
            if (hand.Active) return;   // a controller in that hand wins

            // the bare hand drives the controller: grip at the palm, aim from the shoulder through the knuckles (steady
            // while the fingers pinch), Trigger from the pinch (not while making a fist), Squeeze from the fist
            hand.FromHand = true;
            hand.GripValid = hand.AimValid = true;
            hand.GripPosition = j[XrHandJoint.Palm]; hand.GripRotation = j.Rotation[(int)XrHandJoint.Palm];
            var origin = (j[XrHandJoint.IndexProximal] + j[XrHandJoint.ThumbProximal]) * 0.5f;
            var headPos = XrMath.ToUnity(head.Position);
            var headRot = XrMath.ToUnity(head.Orientation);
            var headFwd = Vector3.Transform(Vector3.UnitZ, headRot); headFwd.Y = 0;
            headFwd = headFwd.LengthSquared() > 1e-6f ? Vector3.Normalize(headFwd) : Vector3.UnitZ;
            var headRight = new Vector3(headFwd.Z, 0, -headFwd.X);
            var shoulder = headPos + headRight * (h == Left ? -0.17f : 0.17f) - Vector3.UnitY * 0.22f - headFwd * 0.05f;
            var dir = origin - shoulder;
            dir = dir.LengthSquared() > 1e-6f ? Vector3.Normalize(dir) : headFwd;
            var palmUp = Vector3.Transform(Vector3.UnitY, j.Rotation[(int)XrHandJoint.Palm]);
            hand.AimPosition = origin; hand.AimRotation = LookRotation(dir, palmUp);
            hand.Squeeze = Math.Clamp((hand.Grab - 0.2f) / 0.6f, 0, 1);
            // a fist brings the thumb over the index, and opening one passes through a pinch: after a fist the pinch
            // counts again only once the hand has opened
            if (hand.Squeeze > 0.6f) fistLatch[h] = true;
            else if (hand.Grab < 0.2f && hand.Pinch < 0.3f) fistLatch[h] = false;
            hand.Trigger = fistLatch[h] || hand.Grab > 0.35f ? 0 : Math.Clamp((hand.Pinch - 0.2f) / 0.75f, 0, 1);
            hand.Stick = default; hand.Primary = hand.PrimaryPressed = false;
            hand.Active = true;
            // log the gestures' edges (rare: not every frame)
            int g = hand.Squeeze > 0.6f ? 2 : hand.Trigger > 0.5f ? 1 : 0;
            if (g != gesture[h]) { Log($"XR: {(h == Left ? "left" : "right")} hand {(g == 2 ? "grabs" : g == 1 ? "pinches" : "opens")} (pinch {hand.Pinch:0.00}, grab {hand.Grab:0.00})"); gesture[h] = g; }
        }
        readonly int[] gesture = new int[2];
        readonly bool[] fistLatch = new bool[2];

        static float Curl(XrHandJoints j, XrHandJoint proximal)
        {
            int p = (int)proximal;
            float len = Vector3.Distance(j.Position[p], j.Position[p + 1]) + Vector3.Distance(j.Position[p + 1], j.Position[p + 2]) + Vector3.Distance(j.Position[p + 2], j.Position[p + 3]);
            if (len < 1e-4f) return 0;
            float ratio = Vector3.Distance(j.Position[p], j.Position[p + 3]) / len;
            return Math.Clamp((CurlStraight - ratio) / (CurlStraight - CurlFist), 0, 1);
        }

        /// <summary>A rotation whose +Z is <paramref name="forward"/> and +Y as near <paramref name="up"/> as it can be.</summary>
        static Quaternion LookRotation(Vector3 forward, Vector3 up)
        {
            var right = Vector3.Cross(up, forward);
            if (right.LengthSquared() < 1e-8f) right = Vector3.Cross(Vector3.UnitY, forward);
            if (right.LengthSquared() < 1e-8f) right = Vector3.UnitX;
            right = Vector3.Normalize(right);
            up = Vector3.Cross(forward, right);
            var m = new Matrix4x4(right.X, right.Y, right.Z, 0, up.X, up.Y, up.Z, 0, forward.X, forward.Y, forward.Z, 0, 0, 0, 0, 1);
            return Quaternion.Normalize(Quaternion.CreateFromRotationMatrix(m));
        }

        bool Locate(ulong sp, ulong baseSpace, long time, out Vector3 pos, out Quaternion rot)
        {
            var loc = new XrSpaceLocation { Type = XrType.SpaceLocation };
            pos = default; rot = Quaternion.Identity;
            if (api.LocateSpace(sp, baseSpace, time, &loc) < 0) return false;
            if ((loc.LocationFlags & (XrConst.SpaceLocationOrientationValid | XrConst.SpaceLocationPositionValid)) != (XrConst.SpaceLocationOrientationValid | XrConst.SpaceLocationPositionValid)) return false;
            pos = XrMath.ToUnity(loc.Pose.Position); rot = XrMath.ToUnity(loc.Pose.Orientation);
            return true;
        }

        /// <summary>A buzz on one hand (amplitude 0..1, seconds).</summary>
        public void Haptic(int hand, float amplitude, float seconds)
        {
            if (!Ready) return;
            var hi = new XrHapticActionInfo { Type = XrType.HapticActionInfo, Action = hapticAct, SubactionPath = handPath[hand] };
            var v = new XrHapticVibration { Type = XrType.HapticVibration, Duration = (long)(seconds * 1e9), Frequency = 0, Amplitude = Math.Clamp(amplitude, 0, 1) };
            api.ApplyHapticFeedback(session, &hi, &v);
        }
    }
}
