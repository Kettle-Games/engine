using System;
using System.Numerics;
using Kettle.Animation;

// Headless checks for Kettle.Animation: sampling, blending, skinning matrices, the state machine, events, root
// motion, two-bone IK, curves, easing, tweens and per-frame allocation. One line per check; exit code 1 on failure.
static class P
{
    static int passed, failed;

    static void Ok(bool c, string what)
    {
        if (c) passed++; else failed++;
        Console.WriteLine((c ? "ok   " : "FAIL ") + what);
    }

    static bool Near(float a, float b, float e = 1e-4f) => MathF.Abs(a - b) <= e;
    static bool Near(Vector3 a, Vector3 b, float e = 1e-4f) => Vector3.Distance(a, b) <= e;
    static bool Near(Quaternion a, Quaternion b, float e = 1e-4f) => 1f - MathF.Abs(Quaternion.Dot(Quaternion.Normalize(a), Quaternion.Normalize(b))) <= e;
    static bool Near(in Matrix4x4 a, in Matrix4x4 b, float e = 1e-4f)
    {
        for (int r = 0; r < 4; r++) for (int c = 0; c < 4; c++) if (!Near(a[r, c], b[r, c], e)) return false;
        return true;
    }
    static bool Near(Pose a, Pose b, float e = 1e-4f)
    {
        for (int i = 0; i < a.Local.Length; i++)
            if (!Near(a.Local[i].T, b.Local[i].T, e) || !Near(a.Local[i].R, b.Local[i].R, e) || !Near(a.Local[i].S, b.Local[i].S, e)) return false;
        return true;
    }
    static float AngleDeg(Quaternion q) => 2f * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Normalize(q).W), 0f, 1f)) * 180f / MathF.PI;
    static Quaternion RotZ(float deg) => Quaternion.CreateFromAxisAngle(Vector3.UnitZ, deg * MathF.PI / 180f);
    static Quaternion RotY(float deg) => Quaternion.CreateFromAxisAngle(Vector3.UnitY, deg * MathF.PI / 180f);
    static string F(Vector3 v) => $"({v.X:0.####}, {v.Y:0.####}, {v.Z:0.####})";

    /// <summary>shoulder -> elbow -> wrist along +Y, 1 m apart.</summary>
    static Skeleton Arm() => new Skeleton(
        new[] { "shoulder", "elbow", "wrist" },
        new[] { -1, 0, 1 },
        new[]
        {
            BoneTransform.Identity,
            new BoneTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One),
            new BoneTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One),
        },
        null);

    static float[] V(params Vector3[] vs)
    {
        var r = new float[vs.Length * 3];
        for (int i = 0; i < vs.Length; i++) { r[i * 3] = vs[i].X; r[i * 3 + 1] = vs[i].Y; r[i * 3 + 2] = vs[i].Z; }
        return r;
    }
    static float[] Q(params Quaternion[] qs)
    {
        var r = new float[qs.Length * 4];
        for (int i = 0; i < qs.Length; i++) { r[i * 4] = qs[i].X; r[i * 4 + 1] = qs[i].Y; r[i * 4 + 2] = qs[i].Z; r[i * 4 + 3] = qs[i].W; }
        return r;
    }

    /// <summary>A 1 s clip that holds the wrist at a fixed local translation.</summary>
    static Clip Hold(string name, Vector3 wrist, float length = 1f, bool loop = true)
    {
        var c = new Clip(name) { Loop = loop };
        c.Tracks.Add(new Track(2, TrackPath.Translation, Interpolation.Linear, new[] { 0f, length }, V(wrist, wrist)));
        return c;
    }

    static int Main()
    {
        Skeleton arm = Arm();
        Sampling(arm);
        Blending(arm);
        Skinning(arm);
        States(arm);
        Events(arm);
        RootMotion(arm);
        IK(arm);
        Curves();
        TweenChecks();
        Allocation(arm);
        Console.WriteLine($"AnimCheck: {passed} passed, {failed} failed");
        return failed > 0 ? 1 : 0;
    }

    // 1 ------------------------------------------------------------------------------------------------
    static void Sampling(Skeleton arm)
    {
        var p = new Pose(arm.Count);
        Vector3 a = new(0, 0, 0), b = new(1, 2, 3), c = new(3, 2, 1);
        var lin = new Clip("lin");
        lin.Tracks.Add(new Track(0, TrackPath.Translation, Interpolation.Linear, new[] { 0f, 1f, 2f }, V(a, b, c)));
        Ok(Near(lin.Length, 2f), "clip length computed from tracks = 2");
        float[] ts = { 0f, 1f, 2f, 0.5f, 1.5f, -1f, 5f };
        Vector3[] want = { a, b, c, new(0.5f, 1f, 1.5f), new(2f, 2f, 2f), a, c };
        for (int i = 0; i < ts.Length; i++) { lin.Sample(ts[i], p); Ok(Near(p.Local[0].T, want[i]), $"linear T at {ts[i]} = {F(p.Local[0].T)}"); }

        var step = new Clip("step");
        step.Tracks.Add(new Track(0, TrackPath.Translation, Interpolation.Step, new[] { 0f, 1f, 2f }, V(a, b, c)));
        float[] st = { 0f, 0.5f, 1f, 1.99f, 2f };
        Vector3[] sw = { a, a, b, b, c };
        for (int i = 0; i < st.Length; i++) { step.Sample(st[i], p); Ok(Near(p.Local[0].T, sw[i]), $"step T at {st[i]} = {F(p.Local[0].T)}"); }

        var rot = new Clip("rot");
        rot.Tracks.Add(new Track(1, TrackPath.Rotation, Interpolation.Linear, new[] { 0f, 1f }, Q(Quaternion.Identity, RotZ(90))));
        rot.Sample(0f, p); Ok(Near(p.Local[1].R, Quaternion.Identity), "linear R at key 0");
        rot.Sample(1f, p); Ok(Near(p.Local[1].R, RotZ(90)), "linear R at key 1");
        rot.Sample(0.5f, p); Ok(Near(p.Local[1].R, RotZ(45)), $"linear R midpoint is slerp 45 deg ({AngleDeg(p.Local[1].R):0.###})");
        var neg = new Clip("neg");
        neg.Tracks.Add(new Track(1, TrackPath.Rotation, Interpolation.Linear, new[] { 0f, 1f }, Q(Quaternion.Identity, -RotZ(90))));
        neg.Sample(0.5f, p); Ok(Near(p.Local[1].R, RotZ(45)), "linear R takes the shortest path with a negated key");
        var stepR = new Clip("stepR");
        stepR.Tracks.Add(new Track(1, TrackPath.Rotation, Interpolation.Step, new[] { 0f, 1f }, Q(Quaternion.Identity, RotZ(90))));
        stepR.Sample(0.9f, p); Ok(Near(p.Local[1].R, Quaternion.Identity), "step R holds the first key");

        // CubicSpline, glTF layout per key: in-tangent, value, out-tangent.
        var cub = new Clip("cubic");
        cub.Tracks.Add(new Track(0, TrackPath.Translation, Interpolation.CubicSpline, new[] { 0f, 2f },
            V(new(0, 0, 0), new(0, 0, 0), new(3, 0, 0),      // key 0: in, value, out
              new(-1, 0, 0), new(1, 0, 0), new(0, 0, 0))));   // key 1: in, value, out
        cub.Sample(0f, p); Ok(Near(p.Local[0].T, Vector3.Zero), "cubic T at key 0");
        cub.Sample(2f, p); Ok(Near(p.Local[0].T, new Vector3(1, 0, 0)), "cubic T at key 1");
        // s=0.5, td=2: 0.5*0 + 0.125*2*3 + 0.5*1 + (-0.125)*2*(-1) = 1.5
        cub.Sample(1f, p); Ok(Near(p.Local[0].X(), 1.5f), $"cubic T midpoint with tangents = 1.5 ({p.Local[0].T.X:0.####})");
        var cubR = new Clip("cubicR");
        cubR.Tracks.Add(new Track(1, TrackPath.Rotation, Interpolation.CubicSpline, new[] { 0f, 1f },
            Q(default, Quaternion.Identity, default, default, RotZ(90), default)));
        cubR.Sample(0.5f, p); Ok(Near(p.Local[1].R, RotZ(45)), "cubic R midpoint with zero tangents = 45 deg");
        cubR.Sample(1f, p); Ok(Near(p.Local[1].R, RotZ(90)), "cubic R at key 1");

        var untouched = new Pose(arm.Count); untouched.SetBind(arm);
        lin.Sample(0.5f, untouched);
        Ok(Near(untouched.Local[1].T, new Vector3(0, 1, 0)) && Near(untouched.Local[2].T, new Vector3(0, 1, 0)), "bones without tracks keep their values");
        Ok(Near(new Clip { Loop = true, Length = 2f }.WrapTime(5f), 1f) && Near(new Clip { Loop = false, Length = 2f }.WrapTime(5f), 2f), "WrapTime loops / clamps");
    }

    static float X(this BoneTransform b) => b.T.X;

    // 2 ------------------------------------------------------------------------------------------------
    static void Blending(Skeleton arm)
    {
        var a = new Pose(arm.Count); a.SetBind(arm);
        var b = new Pose(arm.Count); b.SetBind(arm);
        b.Local[0] = new BoneTransform(new Vector3(2, 4, 6), RotY(90), new Vector3(3, 3, 3));
        var o = new Pose(arm.Count);
        Pose.Blend(a, b, 0f, o); Ok(Near(o, a), "Blend w=0 is a");
        Pose.Blend(a, b, 1f, o); Ok(Near(o, b), "Blend w=1 is b");
        Pose.Blend(a, b, 0.5f, o);
        Ok(Near(o.Local[0].T, new Vector3(1, 2, 3)) && Near(o.Local[0].S, new Vector3(2, 2, 2)), "Blend w=0.5 halves T and S");
        Ok(Near(o.Local[0].R, RotY(45)), $"Blend w=0.5 slerps R to 45 deg ({AngleDeg(o.Local[0].R):0.###})");
        var bt = BoneTransform.Lerp(new BoneTransform(Vector3.Zero, RotY(10), Vector3.One), new BoneTransform(Vector3.Zero, -RotY(30), Vector3.One), 0.5f);
        Ok(Near(bt.R, RotY(20)), "BoneTransform.Lerp uses the shortest arc");
    }

    // 3 ------------------------------------------------------------------------------------------------
    static void Skinning(Skeleton arm)
    {
        var p = new Pose(arm.Count); p.SetBind(arm);
        var model = new Matrix4x4[arm.Count];
        var skin = new Matrix4x4[arm.Count];
        p.ToSkin(arm, model, skin);
        Ok(Near(model[2].Translation, new Vector3(0, 2, 0)), "bind model: wrist at (0,2,0)");
        bool ident = true;
        for (int i = 0; i < arm.Count; i++) ident &= Near(skin[i], Matrix4x4.Identity);
        Ok(ident, "bind pose gives identity skin matrices");
        Ok(arm.Find("elbow") == 1 && arm.Find("nope") == -1, "Skeleton.Find");

        p.Local[0].R = RotZ(90);
        p.ToSkin(arm, model, skin);
        Ok(Near(model[2].Translation, new Vector3(-2, 0, 0)), $"shoulder +90 Z moves wrist to (-2,0,0): {F(model[2].Translation)}");
        Ok(Near(Vector3.Transform(new Vector3(0, 2, 0), skin[2]), new Vector3(-2, 0, 0)), "skin matrix moves a wrist vertex with the bone");
        Ok(Near(Vector3.Transform(new Vector3(0.1f, 1.5f, 0), skin[1]), new Vector3(-1.5f, 0.1f, 0)), "skin matrix moves a forearm vertex with the elbow");

        bool threw = false;
        try { new Skeleton(new[] { "a", "b" }, new[] { 1, -1 }, new[] { BoneTransform.Identity, BoneTransform.Identity }, null); }
        catch (ArgumentException) { threw = true; }
        Ok(threw, "Skeleton throws when a parent comes after its child");
    }

    // 4 ------------------------------------------------------------------------------------------------
    static Vector3 Wrist(Pose p) => p.Local[2].T;

    static void States(Skeleton arm)
    {
        Vector3 idleW = new(0, 1, 0), walkW = new(1, 1, 0), runW = new(3, 1, 0), jumpW = new(0, 5, 0), hitW = new(0, -5, 0);
        Clip idle = Hold("idle", idleW), walk = Hold("walk", walkW), run = Hold("run", runW);
        Clip jump = Hold("jump", jumpW, 0.5f, false), hit = Hold("hit", hitW, 0.5f, false);
        // walk also turns the elbow so the blend check covers rotations too
        walk.Tracks.Add(new Track(1, TrackPath.Rotation, Interpolation.Linear, new[] { 0f, 1f }, Q(RotZ(60), RotZ(60))));

        var sm = new StateMachine(arm);
        sm.AddFloat("speed");
        sm.AddTrigger("jump");
        sm.AddTrigger("hit");
        sm.AddState("Idle", idle);
        sm.AddState("Walk", walk);
        sm.AddState("Jump", jump);
        sm.AddState("Hit", hit);
        sm.AddTransition("Idle", "Walk", 0.25f, null, Condition.Greater("speed", 0.1f));
        sm.AddTransition("Walk", "Idle", 0.25f, null, Condition.Less("speed", 0.1f));
        sm.AddTransition("Idle", "Jump", 0f, null, Condition.Trigger("jump"));
        sm.AddTransition("Jump", "Idle", 0f, 1f);
        sm.AddTransition("Hit", "Idle", 0.1f, 1f);
        sm.AddAnyTransition("Hit", 0f, null, Condition.Trigger("hit"));
        sm.SetDefault("Idle");

        var o = new Pose(arm.Count);
        sm.Update(0.1f, o);
        Ok(sm.CurrentState == "Idle" && Near(Wrist(o), idleW), "starts in the default state Idle");
        Ok(Near(o.Local[0].T, Vector3.Zero) && Near(o.Local[1].T, new Vector3(0, 1, 0)), "bones no clip touches stay at bind");

        sm.SetFloat("speed", 1f);
        sm.Update(0.1f, o);
        Ok(sm.CurrentState == "Walk" && sm.IsInTransition && Near(Wrist(o), idleW), "speed > 0.1 starts the Idle->Walk fade");
        sm.Update(0.125f, o);
        var pi = new Pose(arm.Count); pi.SetBind(arm); idle.Sample(0f, pi);
        var pw = new Pose(arm.Count); pw.SetBind(arm); walk.Sample(0f, pw);
        var half = new Pose(arm.Count); Pose.Blend(pi, pw, 0.5f, half);
        Ok(Near(o, half), $"halfway through the 0.25 s fade the pose is the 50/50 blend (wrist {F(Wrist(o))})");
        Ok(Near(o.Local[1].R, RotZ(30)), "  ...including the elbow rotation (30 deg)");
        sm.Update(0.125f, o);
        Ok(!sm.IsInTransition && Near(o, pw), "fade complete: pose is Walk");

        sm.SetFloat("speed", 0f);
        sm.Update(0.1f, o); sm.Update(0.3f, o);
        Ok(sm.CurrentState == "Idle" && !sm.IsInTransition && Near(Wrist(o), idleW), "speed back to 0 fades to Idle");

        sm.SetTrigger("jump");
        Ok(sm.GetBool("jump"), "trigger is set");
        sm.Update(0.01f, o);
        Ok(sm.CurrentState == "Jump" && Near(Wrist(o), jumpW), "trigger fires Idle->Jump (cut)");
        Ok(!sm.GetBool("jump"), "trigger consumed by the transition");
        sm.Update(0.2f, o);
        Ok(sm.CurrentState == "Jump" && Near(sm.NormalizedTime, 0.4f), $"still in Jump before exit time (n={sm.NormalizedTime:0.###})");
        sm.Update(0.2f, o);
        Ok(sm.CurrentState == "Jump", "still in Jump at n=0.8");
        sm.Update(0.15f, o);
        Ok(sm.CurrentState == "Idle", "exit time 1.0 returns Jump->Idle");
        int jumps = 0;
        for (int i = 0; i < 20; i++) { sm.Update(0.1f, o); if (sm.CurrentState == "Jump") jumps++; }
        Ok(jumps == 0, "a consumed trigger does not fire again");

        sm.SetFloat("speed", 1f);
        sm.Update(0.1f, o); sm.Update(0.3f, o);
        Ok(sm.CurrentState == "Walk", "back in Walk");
        sm.SetTrigger("hit");
        sm.Update(0.05f, o);
        Ok(sm.CurrentState == "Hit" && Near(Wrist(o), hitW) && !sm.GetBool("hit"), "any-state trigger cuts Walk->Hit");
        sm.SetFloat("speed", 0f);
        sm.Update(0.5f, o);
        Ok(sm.CurrentState == "Idle" && sm.IsInTransition, "Hit exits to Idle at its exit time");

        // A fade interrupted by an any-state transition must not pop.
        var sm2 = new StateMachine(arm);
        sm2.AddFloat("speed"); sm2.AddTrigger("hit");
        sm2.AddState("Idle", idle); sm2.AddState("Walk", walk); sm2.AddState("Hit", hit);
        sm2.AddTransition("Idle", "Walk", 0.5f, null, Condition.Greater("speed", 0.1f));
        sm2.AddAnyTransition("Hit", 0.5f, null, Condition.Trigger("hit"));
        sm2.Update(0.1f, o); sm2.SetFloat("speed", 1f); sm2.Update(0.1f, o); sm2.Update(0.25f, o);
        Vector3 before = Wrist(o);
        sm2.SetTrigger("hit"); sm2.Update(0f, o);
        Ok(sm2.CurrentState == "Hit" && Near(Wrist(o), before), $"interrupting a fade starts from the frozen blend {F(before)}");

        // 1D blend state.
        var sm3 = new StateMachine(arm);
        sm3.AddFloat("speed");
        sm3.AddBlendState("Move", "speed", (1f, walk), (0f, idle), (3f, run));
        (float v, Vector3 w)[] cases = { (2f, new(2, 1, 0)), (0.5f, new(0.5f, 1, 0)), (5f, runW), (-1f, idleW), (1f, walkW) };
        foreach (var (v, w) in cases)
        {
            sm3.SetFloat("speed", v);
            sm3.Update(0.1f, o);
            Ok(sm3.CurrentState == "Move" && Near(Wrist(o), w), $"blend state at speed {v}: wrist {F(Wrist(o))} = {F(w)}");
        }
    }

    // 5 ------------------------------------------------------------------------------------------------
    static void Events(Skeleton arm)
    {
        Clip steps = Hold("steps", new Vector3(0, 1, 0));
        steps.Events.Add(new ClipEvent(0.75f, "b"));
        steps.Events.Add(new ClipEvent(0.25f, "a"));
        steps.Events.Add(new ClipEvent(0f, "z"));
        int a = 0, b = 0, z = 0;
        string order = "";
        Action<string> count = n => { if (n == "a") a++; else if (n == "b") b++; else if (n == "z") z++; if (order.Length < 12) order += n; };

        var sm = new StateMachine(arm);
        sm.AddState("Walk", steps);
        sm.Event += count;
        var o = new Pose(arm.Count);
        for (int i = 0; i < 29; i++) sm.Update(0.1f, o);
        Ok(a == 3 && b == 3 && z == 3, $"29 x 0.1 s over a 1 s loop: a={a} b={b} z={z} (want 3 each)");
        Ok(order.StartsWith("zabzab"), $"events raised in time order ({order})");

        a = b = z = 0;
        var big = new StateMachine(arm);
        big.AddState("Walk", steps);
        big.Event += count;
        big.Update(2.6f, o);
        Ok(a == 3 && b == 2 && z == 3, $"one 2.6 s step: a={a} b={b} z={z} (want 3, 2, 3)");
        big.Update(1.0f, o);
        Ok(a == 4 && b == 3 && z == 4, $"then a 1.0 s step: a={a} b={b} z={z} (want 4, 3, 4)");

        var once = Hold("once", new Vector3(0, 1, 0), 1f, false);
        once.Events.Add(new ClipEvent(0.5f, "a"));
        a = 0;
        var sm1 = new StateMachine(arm);
        sm1.AddState("Once", once);
        sm1.Event += count;
        for (int i = 0; i < 10; i++) sm1.Update(0.3f, o);
        Ok(a == 1, $"non-looping clip raises its event once (a={a})");
    }

    // 6 ------------------------------------------------------------------------------------------------
    static void RootMotion(Skeleton arm)
    {
        var move = new Clip("move");
        move.Tracks.Add(new Track(0, TrackPath.Translation, Interpolation.Linear, new[] { 0f, 1f }, V(new(1, 0, 0), new(1, 0, 2))));
        var sm = new StateMachine(arm) { RootBone = 0, RootMotion = true };
        sm.AddState("Move", move);
        var o = new Pose(arm.Count);
        float[] steps = { 0.3f, 0.07f, 0.5f, 0.13f, 0.9f, 0.6f };
        Vector3 total = Vector3.Zero;
        bool rootStill = true;
        foreach (float dt in steps)
        {
            sm.Update(dt, o);
            total += sm.RootDelta;
            rootStill &= Near(o.Local[0].T, new Vector3(1, 0, 0));
        }
        Ok(Near(total, new Vector3(0, 0, 5), 1e-3f), $"2.5 s of a 2 m/s looping clip gives 5 m of RootDelta: {F(total)}");
        Ok(rootStill, "output root translation stays at its t=0 value");
        sm.RootMotion = false;
        sm.Update(0.25f, o);
        Ok(sm.RootDelta == Vector3.Zero && !Near(o.Local[0].T, new Vector3(1, 0, 0)), "root motion off: pose moves, no delta");
    }

    // 7 ------------------------------------------------------------------------------------------------
    static void IK(Skeleton arm)
    {
        var p = new Pose(arm.Count);
        var model = new Matrix4x4[arm.Count];
        foreach (float side in new[] { 1f, -1f })
        {
            p.SetBind(arm); p.ToModel(arm, model);
            Vector3 target = new(1, 1, 0), pole = new(0, 1, 2 * side);
            TwoBoneIK.Solve(arm, p, model, 0, 1, 2, target, pole, 1f);
            Vector3 e = model[1].Translation, w = model[2].Translation;
            Ok(Vector3.Distance(w, target) < 1e-3f, $"IK reaches a reachable target (pole z {side:+0;-0}): wrist {F(w)}, error {Vector3.Distance(w, target) * 1000:0.###} mm");
            Ok(Near(e.Length(), 1f, 1e-3f) && Near(Vector3.Distance(e, w), 1f, 1e-3f), "  ...bone lengths kept");
            Ok(e.Z * side > 0.3f, $"  ...elbow bends toward the pole: {F(e)}");
            var check = new Matrix4x4[arm.Count]; p.ToModel(arm, check);
            Ok(Near(check[2].Translation, w), "  ...model matrices match the changed pose");
        }

        p.SetBind(arm); p.ToModel(arm, model);
        TwoBoneIK.Solve(arm, p, model, 0, 1, 2, new Vector3(3, 0, 0), new Vector3(0, 0, 1), 1f);
        Ok(Near(model[1].Translation, new Vector3(1, 0, 0), 1e-3f) && Near(model[2].Translation, new Vector3(2, 0, 0), 1e-3f),
            $"unreachable target: arm straight toward it (elbow {F(model[1].Translation)}, wrist {F(model[2].Translation)})");

        // Under a turned, moved parent (chest) the result must be the same in model space.
        var body = new Skeleton(
            new[] { "chest", "shoulder", "elbow", "wrist" }, new[] { -1, 0, 1, 2 },
            new[]
            {
                new BoneTransform(new Vector3(0.5f, 2, 0), Quaternion.CreateFromAxisAngle(Vector3.UnitX, 0.5f), Vector3.One),
                new BoneTransform(new Vector3(0.2f, 0, 0), RotZ(-20), Vector3.One),
                new BoneTransform(new Vector3(0, 1, 0), RotZ(15), Vector3.One),
                new BoneTransform(new Vector3(0, 1, 0), Quaternion.Identity, Vector3.One),
            }, null);
        var bp = new Pose(body.Count); bp.SetBind(body);
        var bm = new Matrix4x4[body.Count]; bp.ToModel(body, bm);
        Vector3 t2 = bm[1].Translation + new Vector3(0.8f, -0.9f, 0.6f);
        TwoBoneIK.Solve(body, bp, bm, 1, 2, 3, t2, bm[1].Translation + new Vector3(0, 0, -3), 1f);
        Ok(Vector3.Distance(bm[3].Translation, t2) < 1e-3f, $"IK under a rotated parent reaches the target (error {Vector3.Distance(bm[3].Translation, t2) * 1000:0.###} mm)");

        p.SetBind(arm); p.ToModel(arm, model);
        TwoBoneIK.Solve(arm, p, model, 0, 1, 2, new Vector3(1, 1, 0), new Vector3(0, 1, 2), 0f);
        Ok(Near(model[2].Translation, new Vector3(0, 2, 0)), "weight 0 leaves the pose alone");
    }

    // 8 ------------------------------------------------------------------------------------------------
    static void Curves()
    {
        var lin = Curve.Linear(0, 0, 2, 4);
        Ok(Near(lin.Evaluate(1), 2) && Near(lin.Evaluate(0.5f), 1) && Near(lin.Evaluate(-1), 0) && Near(lin.Evaluate(3), 4), "linear curve (and clamp)");
        var herm = new Curve(new Curve.Key(0, 0, 0, 1), new Curve.Key(1, 1, -1, 0));
        Ok(Near(herm.Evaluate(0.5f), 0.75f) && Near(herm.Evaluate(0), 0) && Near(herm.Evaluate(1), 1), $"hermite with tangents: f(0.5) = {herm.Evaluate(0.5f):0.####} (want 0.75)");
        var ease = Curve.EaseInOut(0, 0, 1, 1);
        Ok(Near(ease.Evaluate(0.5f), 0.5f) && Near(ease.Evaluate(0.25f), 0.15625f), "EaseInOut is smoothstep");
        var three = new Curve(new Curve.Key(0, 0), new Curve.Key(1, 2), new Curve.Key(3, 1));
        Ok(Near(three.Evaluate(1), 2) && Near(three.Evaluate(2), 1.5f), "three keys: exact at key, flat-tangent midpoint");
        var loop = Curve.Linear(0, 0, 1, 1); loop.PreWrap = loop.PostWrap = WrapMode.Loop;
        Ok(Near(loop.Evaluate(1.25f), 0.25f) && Near(loop.Evaluate(-0.25f), 0.75f) && Near(loop.Evaluate(7.5f), 0.5f), "loop wrap before and after");
        var pp = Curve.Linear(0, 0, 1, 1); pp.PreWrap = pp.PostWrap = WrapMode.PingPong;
        Ok(Near(pp.Evaluate(1.25f), 0.75f) && Near(pp.Evaluate(-0.25f), 0.25f) && Near(pp.Evaluate(2.25f), 0.25f), "ping-pong wrap before and after");

        foreach (EaseKind k in Enum.GetValues<EaseKind>())
        {
            bool ends = Near(Ease.Apply(k, 0), 0) && Near(Ease.Apply(k, 1), 1);
            bool mono = true;
            float prev = 0, max = 0;
            for (int i = 1; i <= 200; i++)
            {
                float v = Ease.Apply(k, i / 200f);
                if (v < prev - 1e-6f) mono = false;
                prev = v; max = MathF.Max(max, v);
            }
            bool shouldBeMono = k != EaseKind.OutBack && k != EaseKind.OutElastic && k != EaseKind.OutBounce;
            string shape = shouldBeMono ? (mono ? "monotonic" : "NOT monotonic") : (k == EaseKind.OutBounce ? "bounces" : max > 1f ? $"overshoots to {max:0.###}" : "does not overshoot");
            bool shapeOk = shouldBeMono ? mono : (k == EaseKind.OutBounce ? !mono && max <= 1f + 1e-6f : max > 1f);
            Ok(ends && shapeOk, $"Ease {k}: 0->0, 1->1, {shape}");
        }
        Ok(Near(Ease.Apply(EaseKind.InQuad, 0.5f), 0.25f) && Near(Ease.Apply(EaseKind.OutQuad, 0.5f), 0.75f) && Near(Ease.Apply(EaseKind.InOutCubic, 0.5f), 0.5f)
           && Near(Ease.Apply(EaseKind.InOutQuad, 0.25f), 0.125f) && Near(Ease.Apply(EaseKind.OutCubic, 0.5f), 0.875f), "ease midpoints");
    }

    // 9 ------------------------------------------------------------------------------------------------
    static void TweenChecks()
    {
        var tw = new Tweens(2);
        float x = -1;
        tw.Add(0, 10, 1, EaseKind.Linear, v => x = v);
        tw.Update(0.5f);
        Ok(Near(x, 5), $"tween at 0.5 s = 5 ({x})");
        tw.Update(0.6f);
        Ok(Near(x, 10) && tw.Active == 0, "tween finishes on its end value and frees its slot");

        float d = -1;
        tw.Add(0, 1, 1, EaseKind.Linear, v => d = v, delay: 0.5f);
        tw.Update(0.25f);
        Ok(d == -1, "nothing applied during the delay");
        tw.Update(0.5f);
        Ok(Near(d, 0.25f), $"after the delay the value runs from the start ({d})");

        float l = -1;
        int lid = tw.Add(0, 1, 1, EaseKind.Linear, v => l = v, loop: true);
        tw.Update(1.25f);
        Ok(Near(l, 0.25f) && Near(d, 1f) && tw.Active == 1, $"looping tween wraps ({l}); the delayed one finished ({d})");
        tw.Update(2.5f);
        Ok(Near(l, 0.75f), $"looping tween wraps over several loops ({l})");
        Ok(tw.Cancel(lid) && !tw.Cancel(lid), "cancel stops a tween once");
        tw.Update(0.1f);
        Ok(Near(l, 0.75f), "a cancelled tween is not applied again");

        var many = new Tweens(4);
        float sum = 0;
        Action<float> add = v => sum += v;
        for (int i = 0; i < 100; i++) many.Add(0, 1, 1, EaseKind.InOutQuad, add);
        many.Update(2f);
        Ok(Near(sum, 100) && many.Active == 0, "pool grows past its capacity; all 100 tweens ran");

        var eased = new Tweens();
        float e = 0;
        eased.Add(0, 1, 1, EaseKind.InQuad, v => e = v);
        eased.Update(0.5f);
        Ok(Near(e, 0.25f), "tween applies its ease");
    }

    // 10 -----------------------------------------------------------------------------------------------
    static int sink;
    static void Allocation(Skeleton arm)
    {
        Clip idle = Hold("idle", new Vector3(0, 1, 0)), walk = Hold("walk", new Vector3(1, 1, 0)), run = Hold("run", new Vector3(2, 1, 0));
        walk.Tracks.Add(new Track(0, TrackPath.Translation, Interpolation.Linear, new[] { 0f, 1f }, V(new(0, 0, 0), new(0, 0, 2))));
        walk.Tracks.Add(new Track(1, TrackPath.Rotation, Interpolation.CubicSpline, new[] { 0f, 1f },
            Q(default, Quaternion.Identity, default, default, RotZ(40), default)));
        walk.Events.Add(new ClipEvent(0.5f, "step"));
        var sm = new StateMachine(arm) { RootBone = 0, RootMotion = true };
        sm.AddFloat("speed"); sm.AddTrigger("hit");
        sm.AddState("Idle", idle);
        sm.AddBlendState("Move", "speed", (0.5f, walk), (2f, run));
        sm.AddState("Hit", Hold("hit", new Vector3(0, -1, 0), 0.3f, false));
        sm.AddTransition("Idle", "Move", 0.2f, null, Condition.Greater("speed", 0.1f));
        sm.AddTransition("Move", "Idle", 0.2f, null, Condition.Less("speed", 0.1f));
        sm.AddTransition("Hit", "Idle", 0.1f, 1f);
        sm.AddAnyTransition("Hit", 0.1f, null, Condition.Trigger("hit"));
        sm.Event += n => sink++;

        var o = new Pose(arm.Count);
        var model = new Matrix4x4[arm.Count];
        var skin = new Matrix4x4[arm.Count];
        var tw = new Tweens(8);
        float tv = 0;
        Action<float> apply = v => tv = v;
        tw.Add(0, 1, 0.7f, EaseKind.OutElastic, apply, loop: true);

        void Frame(int i)
        {
            if (i % 50 == 0) sm.SetFloat("speed", (i / 50) % 3 * 0.9f);
            if (i % 170 == 0) sm.SetTrigger("hit");
            sm.Update(1f / 60f, o);
            walk.Sample((i % 60) / 60f, o);
            o.ToSkin(arm, model, skin);
            TwoBoneIK.Solve(arm, o, model, 0, 1, 2, new Vector3(0.7f, 1.1f, 0.3f), new Vector3(0, 1, 2), 0.8f);
            if (i % 100 == 0) tw.Cancel(tw.Add(0, 1, 1, EaseKind.OutBounce, apply));
            tw.Update(1f / 60f);
        }

        for (int i = 0; i < 2000; i++) Frame(i);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 10000; i++) Frame(i);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Ok(bytes == 0, $"10 000 frames of StateMachine.Update + Clip.Sample + ToModel/ToSkin + TwoBoneIK.Solve + Tweens.Update allocate {bytes} bytes");
        Ok(sink > 0, $"  ...and the loop really ran (events raised: {sink}, tween {tv:0.##})");
    }
}
