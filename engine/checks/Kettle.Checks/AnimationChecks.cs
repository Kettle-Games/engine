using System.Numerics;
using Kettle.Animation;

namespace Kettle.Checks;

/// <summary>Milestone 12b's animation module: curves, easing, clips, tweens, the state machine and IK on their own
/// (animation-clips), then the Animator playing a state machine on a rig of objects in a live scene
/// (animation-animator). Both measure that playing allocates nothing.</summary>
static class AnimationChecks
{
    static bool Near(float a, float b, float e = 1e-3f) => MathF.Abs(a - b) < e;
    static bool Near(Vector3 a, Vector3 b, float e = 1e-3f) => Vector3.Distance(a, b) < e;
    static float AngleY(Quaternion q) => 2f * MathF.Atan2(q.Y, q.W) * 180f / MathF.PI;

    static Clip Move(string name, float seconds, Vector3 from, Vector3 to, int bone = 1, bool loop = true)
    {
        var c = new Clip(name) { Loop = loop };
        c.Tracks.Add(new Track(bone, TrackPath.Translation, Interpolation.Linear, new[] { 0f, seconds },
            new[] { from.X, from.Y, from.Z, to.X, to.Y, to.Z }));
        return c;
    }

    static Clip Turn(string name, float seconds, float degrees, int bone)
    {
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitY, degrees * MathF.PI / 180f);
        var c = new Clip(name);
        c.Tracks.Add(new Track(bone, TrackPath.Rotation, Interpolation.Linear, new[] { 0f, seconds },
            new[] { 0f, 0f, 0f, 1f, q.X, q.Y, q.Z, q.W }));
        return c;
    }

    [Check("animation-clips", Order = 77)]
    static void Clips()
    {
        // curves and easing
        Expect.That(Near(Curve.Linear(0, 0, 2, 10).Evaluate(1), 5), "a straight curve is halfway at half time");
        Expect.That(Near(Curve.EaseInOut(0, 0, 1, 1).Evaluate(0.5f), 0.5f), "an ease-in-out curve is halfway at half time");
        Expect.That(Near(Curve.EaseInOut(0, 0, 1, 1).Evaluate(0.25f), 0.15625f), "an ease-in-out curve starts slow (smoothstep)");
        var pp = Curve.Linear(0, 0, 1, 1); pp.PostWrap = WrapMode.PingPong;
        Expect.That(Near(pp.Evaluate(1.25f), 0.75f), "ping-pong comes back after the end");
        foreach (EaseKind k in Enum.GetValues<EaseKind>())
            Expect.That(Ease.Apply(k, 0) == 0 && Ease.Apply(k, 1) == 1, $"{k} goes from 0 to 1");
        Expect.That(Ease.Apply(EaseKind.OutBack, 0.6f) > 1f, "OutBack overshoots");

        // clips: linear, step and cubic tracks; rotation slerps
        var pose = new Pose(2);
        var lin = Move("lin", 1, Vector3.Zero, new Vector3(2, 0, 0));
        lin.Sample(0.5f, pose);
        Expect.That(Near(pose.Local[1].T, new Vector3(1, 0, 0)), $"linear halfway, got {pose.Local[1].T}");
        lin.Tracks[0].Interpolation = Interpolation.Step;
        lin.Sample(0.5f, pose);
        Expect.That(Near(pose.Local[1].T, Vector3.Zero), "step holds the first key");
        var cubic = new Clip("cubic");
        cubic.Tracks.Add(new Track(1, TrackPath.Translation, Interpolation.CubicSpline, new[] { 0f, 1f },
            new[] { 0f, 0, 0, 0, 0, 0, 0, 0, 0, /* key 2: in, value, out */ 0, 0, 0, 4, 0, 0, 0, 0, 0 }));
        cubic.Sample(0.5f, pose);
        Expect.That(Near(pose.Local[1].T, new Vector3(2, 0, 0)), $"flat cubic spline halfway, got {pose.Local[1].T}");
        Turn("turn", 1, 90, 1).Sample(0.5f, pose);
        Expect.That(Near(AngleY(pose.Local[1].R), 45), $"rotation slerps to 45°, got {AngleY(pose.Local[1].R)}");
        Expect.That(Near(lin.WrapTime(2.25f), 0.25f) && Near(Move("once", 1, Vector3.Zero, Vector3.One, loop: false).WrapTime(3), 1),
            "looping time wraps, one-shot time clamps");

        // tweens
        var tweens = new Tweens(2);
        float a = -1, b = -1, c = -1;
        int ta = tweens.Add(0, 10, 1, EaseKind.Linear, v => a = v);
        tweens.Add(0, 1, 0.5f, EaseKind.Linear, v => b = v, loop: true);
        int tc = tweens.Add(5, 6, 1, EaseKind.Linear, v => c = v, delay: 0.6f);   // grows the pool past 2
        for (int i = 0; i < 5; i++) tweens.Update(0.1f);
        Expect.That(Near(a, 5) && c == -1, $"a tween is halfway after half its time and a delayed one hasn't started (a={a}, c={c})");
        for (int i = 0; i < 7; i++) tweens.Update(0.1f);
        Expect.That(a == 10 && tweens.Active == 2, $"a finished tween applies its end value and leaves (a={a}, active={tweens.Active})");
        Expect.That(Near(b, 0.4f), $"a looping tween restarts (b={b})");
        Expect.That(tweens.Cancel(tc) && !tweens.Cancel(tc) && !tweens.Cancel(ta), "cancel stops a running tween only");
        int added = 0;
        tweens.Add(0, 1, 1, EaseKind.Linear, _ => { if (added++ == 0) tweens.Add(0, 1, 1, EaseKind.Linear, _ => added += 100); });
        tweens.Update(0.1f);
        Expect.Equal(1, added, "a tween added during an update starts on the next one");
        tweens.Clear();

        // the state machine: idle ⇄ walk on a float, wave on a trigger from any state, events, root motion
        var skeleton = new Skeleton(new[] { "Root", "Hips" }, new[] { -1, 0 },
            new[] { Kettle.Animation.BoneTransform.Identity, new Kettle.Animation.BoneTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One) }, null);
        var idle = Move("idle", 1, new Vector3(0, 1, 0), new Vector3(0, 1, 0));
        idle.Events.Add(new ClipEvent(0.5f, "breathe"));
        var walk = Move("walk", 1, new Vector3(0, 1, 0), new Vector3(0, 1, 2));
        var wave = Turn("wave", 0.5f, 90, 1); wave.Loop = false;
        var sm = new StateMachine(skeleton);
        sm.AddFloat("speed");
        sm.AddTrigger("wave");
        sm.AddState("idle", idle);
        sm.AddState("walk", walk);
        sm.AddState("wave", wave);
        sm.AddTransition("idle", "walk", 0.25f, null, Condition.Greater("speed", 0.5f));
        sm.AddTransition("walk", "idle", 0.25f, null, Condition.Less("speed", 0.5f));
        sm.AddTransition("wave", "idle", 0, 1f);
        sm.AddAnyTransition("wave", 0, null, Condition.Trigger("wave"));
        int breaths = 0;
        sm.Event += n => { if (n == "breathe") breaths++; };
        var outPose = new Pose(2);
        for (int i = 0; i < 6; i++) sm.Update(0.1f, outPose);
        Expect.That(sm.CurrentState == "idle" && breaths == 1, $"starts idle and raises its event once ({sm.CurrentState}, {breaths})");
        sm.SetFloat("speed", 1);
        sm.Update(0.1f, outPose);
        Expect.That(sm.CurrentState == "walk" && sm.IsInTransition, "speed > 0.5 crossfades to walk");
        for (int i = 0; i < 3; i++) sm.Update(0.1f, outPose);
        Expect.That(!sm.IsInTransition, "the crossfade ends after 0.25 s");
        sm.RootBone = 1; sm.RootMotion = true;
        var moved = Vector3.Zero;
        for (int i = 0; i < 20; i++) { sm.Update(0.1f, outPose); moved += sm.RootDelta; }
        Expect.That(Near(moved, new Vector3(0, 0, 4), 1e-2f), $"two seconds of walk is 4 m of root motion, got {moved}");
        Expect.That(Near(outPose.Local[1].T, new Vector3(0, 1, 0)), $"root motion keeps the hips in place, got {outPose.Local[1].T}");
        sm.RootMotion = false;
        sm.SetFloat("speed", 0);
        sm.SetTrigger("wave");
        sm.Update(0.1f, outPose);
        Expect.That(sm.CurrentState == "wave" && !sm.GetBool("wave"), "a trigger fires the any-state wave and is used up");
        for (int i = 0; i < 6; i++) sm.Update(0.1f, outPose);
        Expect.Equal("idle", sm.CurrentState, "wave plays once, then idle (exit time 1)");

        // two-bone IK: an arm along X reaches a point above its elbow
        var arm = new Skeleton(new[] { "Upper", "Lower", "Hand" }, new[] { -1, 0, 1 }, new[]
        {
            Kettle.Animation.BoneTransform.Identity,
            new Kettle.Animation.BoneTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One),
            new Kettle.Animation.BoneTransform(new Vector3(1, 0, 0), Quaternion.Identity, Vector3.One),
        }, null);
        var armPose = new Pose(3); armPose.SetBind(arm);
        var model = new Matrix4x4[3];
        armPose.ToModel(arm, model);
        var target = new Vector3(1, 1, 0);
        TwoBoneIK.Solve(arm, armPose, model, 0, 1, 2, target, new Vector3(1, 0, -1), 1);
        Expect.That(Near(model[2].Translation, target, 1e-3f), $"the hand reaches the target, got {model[2].Translation}");
        Expect.That(Near(Vector3.Distance(model[0].Translation, model[1].Translation), 1), "bones keep their length");

        // nothing allocates once set up
        sm.SetFloat("speed", 0);
        tweens.Add(0, 1, 0.3f, EaseKind.OutBounce, _ => { }, loop: true);
        var curve = Curve.EaseInOut(0, 0, 1, 1);
        float sink = 0;
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 2000; i++)
        {
            if (i % 200 == 0) sm.SetFloat("speed", sm.GetFloat("speed") > 0.5f ? 0 : 1);
            if (i % 500 == 0) sm.SetTrigger("wave");
            sm.Update(1 / 60f, outPose);
            tweens.Update(1 / 60f);
            sink += curve.Evaluate(i * 0.001f);
            armPose.ToModel(arm, model);
            TwoBoneIK.Solve(arm, armPose, model, 0, 1, 2, target, Vector3.UnitZ, 0.5f);
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, "bytes allocated over 2000 frames of state machine, tweens, curves and IK");
        Note.Add($"animation: curves, easing, clips, tweens, state machine and IK right; 2000 frames allocate {bytes} B");
    }

    const string Rig = """
    {"kettle": "scene", "version": 2, "name": "rig", "objects": [
      {"$id": "616e696d00000001", "name": "Rig", "components": [
        {"$type": "Transform", "$id": "616e696d01000001"},
        {"$type": "Animator", "$id": "616e696d01000002"}
      ]},
      {"$id": "616e696d00000002", "name": "Hips", "parent": {"$ref": "616e696d00000001"}, "components": [
        {"$type": "Transform", "$id": "616e696d01000003", "localPosition": [0, 1, 0]}
      ]},
      {"$id": "616e696d00000003", "name": "Arm", "parent": {"$ref": "616e696d00000002"}, "components": [
        {"$type": "Transform", "$id": "616e696d01000004", "localPosition": [0.5, 0.5, 0]}
      ]}
    ]}
    """;

    [Check("animation-animator", Order = 78)]
    static void AnimatorRig()
    {
        var r = new Runtime { Deterministic = true };
        AnimationModule.Register(r);
        var rigObject = r.Load(SceneFormat.Read(Rig, "rig"), "rig").Find("Rig");
        var animator = rigObject.GetComponent<Kettle.Animation.Animator>();
        Expect.That(animator != null, "the Animator is built from the saved scene");
        Expect.Equal(3, animator.Skeleton.Count, "the skeleton is the rig and the objects under it");
        int hips = animator.Bone("Hips"), arm = animator.Bone("Arm");
        Expect.That(hips == 1 && arm == 2, $"bones in hierarchy order (Hips {hips}, Arm {arm})");

        var sm = animator.Controller;
        sm.AddBool("walking");
        var idle = Turn("idle", 1, 90, arm);
        var walk = Move("walk", 1, new Vector3(0, 1, 0), new Vector3(0, 1, 2), hips);
        sm.AddState("idle", idle);
        sm.AddState("walk", walk);
        sm.AddTransition("idle", "walk", 0, null, Condition.IsTrue("walking"));
        int events = 0;
        idle.Events.Add(new ClipEvent(0.25f, "lift"));
        animator.Event += n => { if (n == "lift") events++; };

        r.Step(30);   // half a second at 60 fps
        var armT = animator.BoneObject(arm);
        Expect.That(Near(AngleY(armT.localRotation), 45, 0.5f), $"the Arm object turns with the clip, got {AngleY(armT.localRotation)}°");
        Expect.That(Near(armT.localPosition, new Vector3(0.5f, 0.5f, 0)), "bones a clip doesn't move keep their rest pose");
        Expect.Equal(1, events, "the clip event reaches the Animator's listeners");

        animator.applyRootMotion = true;
        animator.SetBool("walking", true);
        r.Step(60);
        var rigPos = rigObject.transform.position;
        Expect.That(animator.CurrentState == "walk", "a script's bool moves the Animator to walk");
        Expect.That(Near(rigPos, new Vector3(0, 0, 2), 0.05f), $"a second of root motion moves the rig 2 m, got {rigPos}");
        Expect.That(Near(animator.BoneObject(hips).localPosition, new Vector3(0, 1, 0)), "the hips stay put under the moving rig");

        rigObject.transform.localRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var start = rigObject.transform.position;
        r.Step(30);
        var d = rigObject.transform.position - start;
        Expect.That(Near(d, new Vector3(1, 0, 0), 0.05f), $"root motion follows the rig's facing, got {d}");

        for (int i = 0; i < 300; i++)   // once unmeasured, so first calls (and the JIT) are out of the way
        {
            if (i % 60 == 0) animator.SetBool("walking", !animator.GetBool("walking"));
            r.Step();
        }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 300; i++)
        {
            if (i % 60 == 0) animator.SetBool("walking", !animator.GetBool("walking"));
            r.Step();
        }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.That(bytes <= 300 * 16, $"300 frames of the Animator allocated {bytes} B");
        Note.Add($"animator: rig of 3 objects plays clips, events and root motion; 300 frames allocate {bytes} B");
    }
}
