using System;
using System.Numerics;

namespace Kettle.Render.Xr
{
    /// <summary>One controller as of this frame's predicted display time, in tracking space (engine/Unity handedness).</summary>
    public struct XrHand
    {
        public bool Active, GripValid, AimValid;
        public Vector3 GripPosition, AimPosition;
        public Quaternion GripRotation, AimRotation;
        public float Trigger, Squeeze;
        public Vector2 Stick;
        public bool Primary, PrimaryPressed, PrimaryReleased;
        /// <summary>The aim pose's forward (+z in Unity terms).</summary>
        public Vector3 AimForward => Vector3.Transform(Vector3.UnitZ, AimRotation);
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

        internal XrInput(XrApi api, ulong instance, ulong session)
        {
            this.api = api; this.session = session;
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
            if (r < 0) Log.Info($"XR: the runtime declined bindings for {profile} ({api.Describe(r)})");
        }

        /// <summary>Reads every action for the frame (after xrBeginFrame, at its predicted display time).</summary>
        internal void Update(ulong space, long time)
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
