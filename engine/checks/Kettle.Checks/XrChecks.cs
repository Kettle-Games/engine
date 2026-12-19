using System.Diagnostics;
using System.Numerics;
using Kettle.Platform;
using Kettle.Platform.Xr;
using Kettle.Render;
using Kettle.XR;

namespace Kettle.Checks;

/// <summary>Milestone 12b's XR: the maths between OpenXR's space and the engine's (xr-rig), and a whole session
/// against a mock runtime: state changes, the frame loop, both eyes drawn into the swapchains, the head and hands
/// on an XR Origin, controllers as input names, haptics, and leaving (xr-session).</summary>
static class XrChecks
{
    static bool Near(Vector3 a, Vector3 b, float tol = 1e-4f) => Vector3.Distance(a, b) <= tol;

    [Check("xr-rig", Order = 84)]
    static void Rig()
    {
        // OpenXR is right-handed with -Z forward; the engine is Unity's left-handed +Z forward: Z flips
        var p = XrMath.ToUnity(new XrVector3f { X = 1, Y = 2, Z = -3 });
        Expect.That(Near(p, new Vector3(1, 2, 3)), $"a point ahead in OpenXR is ahead in the engine ({p})");
        var yaw = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.6f);   // OpenXR: turn left (counter-clockwise seen from above)
        var q = XrMath.ToUnity(new XrQuaternionf { X = yaw.X, Y = yaw.Y, Z = yaw.Z, W = yaw.W });
        var fwd = Vector3.Transform(Vector3.UnitZ, q);
        Expect.That(fwd.X < -0.5f, $"a head turned left in OpenXR looks left in the engine (forward {fwd})");
        var back = XrMath.FromUnity(q);
        Expect.That(MathF.Abs(back.X - yaw.X) + MathF.Abs(back.Y - yaw.Y) + MathF.Abs(back.Z - yaw.Z) + MathF.Abs(back.W - yaw.W) < 1e-6f, "rotations convert back");

        // an asymmetric eye: the frustum's edges land on the field of view's angles
        var fov = new XrFovf { AngleLeft = -0.9f, AngleRight = 0.7f, AngleUp = 0.8f, AngleDown = -0.75f };
        var proj = XrSession.Projection(fov, 0.05f, 100);
        Vector3 Clip(Vector3 v) { var c = Vector4.Transform(new Vector4(v, 1), proj); return new Vector3(c.X, c.Y, c.Z) / c.W; }
        var left = Clip(new Vector3(MathF.Tan(-0.9f) * 10, 0, 10)); var right = Clip(new Vector3(MathF.Tan(0.7f) * 10, 0, 10));
        var up = Clip(new Vector3(0, MathF.Tan(0.8f) * 10, 10)); var far = Clip(new Vector3(0, 0, 100)); var near = Clip(new Vector3(0, 0, 0.05f));
        Expect.That(MathF.Abs(left.X + 1) < 1e-4f && MathF.Abs(right.X - 1) < 1e-4f && MathF.Abs(up.Y - 1) < 1e-4f, $"the frustum's edges are the eye's angles ({left.X:F4}, {right.X:F4}, {up.Y:F4})");
        Expect.That(MathF.Abs(near.Z) < 1e-4f && MathF.Abs(far.Z - 1) < 1e-4f, "depth runs 0 at near to 1 at far, as the renderer's");
        Note.Add("OpenXR ↔ engine axes and rotations; asymmetric eye projections");
    }

    const string Scene = """
    {
      "kettle": "scene", "version": 2, "name": "XrRoom",
      "objects": [
        {"$id": "5852000000000001", "name": "Sun", "components": [
          {"$type": "Transform", "$id": "5852000100000001", "localRotation": [50, -30, 0]},
          {"$type": "Light", "$id": "5852000100000002", "kind": "directional", "color": "#FFF4E0", "intensity": 1.2}]},
        {"$id": "5852000000000002", "name": "Ground", "components": [
          {"$type": "Transform", "$id": "5852000100000003", "localScale": [40, 1, 40]},
          {"$type": "Shape", "$id": "5852000100000004", "mesh": "plane", "color": "#7DB35A"}]},
        {"$id": "5852000000000003", "name": "Pillar", "components": [
          {"$type": "Transform", "$id": "5852000100000005", "localPosition": [0, 1, 3], "localScale": [0.6, 2, 0.6]},
          {"$type": "Shape", "$id": "5852000100000006", "mesh": "cube", "color": "#C8A060"}]},
        {"$id": "5852000000000004", "name": "XR Origin", "components": [
          {"$type": "Transform", "$id": "5852000100000007", "localPosition": [0, 0, -2]},
          {"$type": "XrOrigin", "$id": "5852000100000008"}]},
        {"$id": "5852000000000005", "name": "Head", "parent": {"$ref": "5852000000000004"}, "components": [
          {"$type": "Transform", "$id": "5852000100000009"}]},
        {"$id": "5852000000000006", "name": "LeftHand", "parent": {"$ref": "5852000000000004"}, "components": [
          {"$type": "Transform", "$id": "585200010000000a"},
          {"$type": "Shape", "$id": "585200010000000b", "mesh": "cube", "color": "#E04040"}]},
        {"$id": "5852000000000007", "name": "RightHand", "parent": {"$ref": "5852000000000004"}, "components": [
          {"$type": "Transform", "$id": "585200010000000c", "localScale": [0.08, 0.08, 0.08]},
          {"$type": "Shape", "$id": "585200010000000d", "mesh": "cube", "color": "#3060F0"}]}
      ]
    }
    """;

    [Check("xr-session", Order = 85)]
    static void Session()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var rig = XrModule.Register(r);
        var scene = r.Load(SceneFormat.Read(Scene, "xr-room"), "xr-room");
        scene.Find("XR Origin/LeftHand").transform.localScale = new Vector3(0.08f);

        SceneRenderer rr;
        try { rr = RenderChecks.NewRenderer(XrMock.EyeSize, XrMock.EyeSize); }
        catch (SkipCheck e) { throw new SkipCheck(e.Message); }
        XrMock.Reset();
        var log = new List<string>();
        using (rr)
        {
            var session = XrSession.Create(rr.Device, XrMock.Api(), XrMock.SystemId, XrMock.Hooks(rr.Device), log.Add);
            try
            {
                rig.Session = session;
                Expect.Equal(XrMock.EyeSize, session.EyeWidth, "eye width from the runtime");
                Expect.Equal("Kettle mock runtime", session.RuntimeName, "the runtime's name");
                Expect.That(session.Input != null && session.Input.Ready, "controller actions are set up");
                Expect.That(XrMock.Suggested == 4, $"bindings suggested for four controller profiles ({XrMock.Suggested})");

                void Frame() { rig.BeforeFrame(); r.Step(); rig.RenderEyes(rr, scene); }
                for (int i = 0; i < 20; i++) Frame();
                Expect.That(session.Running && session.State == XrSessionState.Focused, $"the session reaches FOCUSED (it is {session.State})");
                Expect.That(XrMock.Errors == 0, "the frame loop follows OpenXR's order: " + XrMock.FirstError);
                Expect.That(XrMock.SubmittedFrames >= 17 && XrMock.SubmittedFrames == session.FramesSubmitted, $"frames with both eyes reach the runtime ({XrMock.SubmittedFrames} of {XrMock.Ends})");
                Expect.Equal(XrMock.Waits, XrMock.Ends, "every waited frame is ended");

                // the head and hands follow the tracking, inside the origin
                var head = scene.Find("XR Origin/Head").transform; var rightHand = scene.Find("XR Origin/RightHand").transform;
                Expect.That(Near(head.position, new Vector3(0, 1.6f, -2)), $"the Head object is the headset, inside the origin ({head.position})");
                Expect.That(Near(Headset.headPosition, new Vector3(0, 1.6f, -2)), "Headset.headPosition says the same");
                Expect.That(Near(rightHand.position, new Vector3(0.12f, 1.45f, -1.65f)), $"the right hand follows its controller ({rightHand.position})");
                Expect.That(Headset.rightHand.active && MathF.Abs(Headset.rightHand.trigger - 0.8f) < 1e-5f, "Headset.rightHand reads the trigger");
                Expect.That(Input.GetButton(Input.Fire), "the right trigger fires");
                Expect.That(MathF.Abs(Input.GetAxis(Input.Vertical) - 0.9f) < 1e-5f, $"the left stick moves (Vertical {Input.GetAxis(Input.Vertical)})");
                XrMock.RightTrigger = 0; Frame();
                Expect.That(!Input.GetButton(Input.Fire), "letting go of the trigger lets go of Fire");
                XrMock.RightPrimary = true; Frame();
                Expect.That(Input.GetButtonDown(Input.Jump) && Headset.rightHand.primaryDown, "the A button jumps");
                XrMock.RightPrimary = false; Frame();
                Headset.Haptic(1, 0.5f, 0.1f);
                Expect.That(XrMock.HapticHand == 1 && XrMock.HapticAmplitude == 0.5f, "haptics reach the right controller");

                // turn the head a little to the left: the head object turns with it
                var turn = Quaternion.CreateFromAxisAngle(Vector3.UnitY, 0.3f);
                XrMock.Head.Orientation = new XrQuaternionf { X = turn.X, Y = turn.Y, Z = turn.Z, W = turn.W };
                Frame();
                var look = Vector3.Transform(Vector3.UnitZ, head.rotation);
                Expect.That(look.X < -0.2f, $"the Head object looks where the headset does ({look})");
                XrMock.Head.Orientation = XrQuaternionf.Identity;
                Frame();

                // what each eye saw: sky above, ground below, the pillar ahead, the right hand in the right eye
                var device = rr.Device;
                device.BeginFrame(); var leftPx = device.EndFrameAndRead(session.LastImage(0));
                device.BeginFrame(); var rightPx = device.EndFrameAndRead(session.LastImage(1));
                int n = XrMock.EyeSize;
                var both = new byte[n * 2 * n * 4];
                for (int y = 0; y < n; y++)
                {
                    Array.Copy(leftPx, y * n * 4, both, y * n * 8, n * 4);
                    Array.Copy(rightPx, y * n * 4, both, y * n * 8 + n * 4, n * 4);
                }
                GpuDevice.WritePng(Paths.Of("docs/status/12b-xr.png"), both, n * 2, n);
                (int r, int g, int b) Px(byte[] px, int x, int y) { int i = (y * n + x) * 4; return (px[i], px[i + 1], px[i + 2]); }
                var sky = Px(leftPx, n / 2, 8); var ground = Px(leftPx, n / 2, n - 8);
                Expect.That(sky.b > sky.r && sky.b > 150, $"sky at the top of the left eye ({sky})");
                Expect.That(ground.g > ground.r && ground.g > ground.b, $"ground at the bottom ({ground})");
                int blueL = 0, blueR = 0, diff = 0;
                for (int i = 0; i < leftPx.Length; i += 4)
                {
                    if (leftPx[i + 2] > 150 && leftPx[i] < 90 && leftPx[i + 1] < 120) blueL++;
                    if (rightPx[i + 2] > 150 && rightPx[i] < 90 && rightPx[i + 1] < 120) blueR++;
                    diff += Math.Abs(leftPx[i] - rightPx[i]);
                }
                Expect.That(blueR > 200, $"the right controller is in view ({blueR} blue pixels right, {blueL} left)");
                Expect.That(blueR != blueL && diff > 0, "the two eyes see from different places");

                // steady frames allocate nothing (rig, runtime, two eyes, the mock)
                for (int i = 0; i < 5; i++) Frame();
                long b0 = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 30; i++) Frame();
                rr.Device.WaitIdle();
                long bytes = GC.GetAllocatedBytesForCurrentThread() - b0;
                Expect.Equal(0L, bytes, "bytes allocated over 30 XR frames");

                // leaving: request exit, the runtime walks to STOPPING, the session ends, then EXITING
                session.RequestExit();
                for (int i = 0; i < 20 && !session.ExitRequested; i++) Frame();
                Expect.That(XrMock.SessionEnded && session.ExitRequested && session.State == XrSessionState.Exiting, $"the session ends when asked ({session.State})");
                Expect.That(XrMock.Errors == 0, "still in order: " + XrMock.FirstError);
                Note.Add($"mock session: {XrMock.EventsSent} state changes, {XrMock.SubmittedFrames} stereo frames, {XrMock.EmptyFrames} empty; head, hands, trigger, stick, A, haptics; {blueR} px of controller in the right eye; 0 B a frame");
            }
            finally
            {
                rig.Session = null;
                session.Dispose();
                Expect.That(XrMock.SessionDestroyed, "the session is destroyed");
                XrMock.DisposeImages();
            }
        }
    }

    /// <summary>The real path, when Monado (the open-source OpenXR runtime) is installed: its service runs headless
    /// with a simulated headset, and the built player plays Meadow in it through SDL's OpenXR support, then leaves.</summary>
    [Check("xr-monado", Slow = true, Order = 86)]
    static void Monado()
    {
        if (!OperatingSystem.IsLinux()) throw new SkipCheck("Monado's headless service is a Linux check");
        string service = new[] { "/usr/bin/monado-service", "/usr/local/bin/monado-service" }.FirstOrDefault(File.Exists);
        if (service == null) throw new SkipCheck("no Monado here (apt install monado-service libopenxr-loader1)");
        string exe = FoundationChecks.BuiltPlayer();
        if (exe == null) throw new SkipCheck("needs build-two-targets first");
        string dir = Paths.Scratch("xr-monado");
        string runtimeDir = Path.Combine(dir, "run");
        Directory.CreateDirectory(runtimeDir);
        File.SetUnixFileMode(runtimeDir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        void Env(ProcessStartInfo psi)
        {
            psi.Environment["XDG_RUNTIME_DIR"] = runtimeDir;   // its socket, away from any real session
            psi.Environment["XRT_COMPOSITOR_NULL"] = "1";      // no display: a compositor that shows nothing
            psi.Environment["SIMULATED_ENABLE"] = "1";         // a simulated headset
            psi.Environment["XDG_DATA_HOME"] = Path.Combine(dir, "user-data");
        }
        // the service wants a stdin it can poll (it quits on a line from it)
        var sp = new ProcessStartInfo(service) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        Env(sp);
        var serviceLog = new System.Text.StringBuilder();
        using var monado = Process.Start(sp)!;
        monado.OutputDataReceived += (_, e) => { lock (serviceLog) serviceLog.AppendLine(e.Data); };
        monado.ErrorDataReceived += (_, e) => { lock (serviceLog) serviceLog.AppendLine(e.Data); };
        monado.BeginOutputReadLine(); monado.BeginErrorReadLine();
        try
        {
            var sw = Stopwatch.StartNew();
            while (!File.Exists(Path.Combine(runtimeDir, "monado_comp_ipc")) && sw.Elapsed.TotalSeconds < 20 && !monado.HasExited) Thread.Sleep(50);
            if (monado.HasExited) throw new SkipCheck("Monado's service didn't start here: " + Last(serviceLog, 3));

            var pp = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "--xr", "--frames", "60" }) pp.ArgumentList.Add(a);
            Env(pp);
            var log = new System.Text.StringBuilder();
            using var player = Process.Start(pp)!;
            player.OutputDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
            player.ErrorDataReceived += (_, e) => { lock (log) log.AppendLine(e.Data); };
            player.BeginOutputReadLine(); player.BeginErrorReadLine();
            if (!player.WaitForExit(120_000)) { player.Kill(); Expect.That(false, "the player left the headset within two minutes\n" + log); }
            player.WaitForExit();
            string text; lock (log) text = log.ToString();
            Expect.Equal(0, player.ExitCode, "the player's exit code\n" + text);
            Expect.That(text.Contains("session created"), "SDL made the session and swapchains on Monado\n" + text);
            Expect.That(text.Contains("→ focused"), "the session reached FOCUSED\n" + text);
            var m = System.Text.RegularExpressions.Regex.Match(text, @"XR: (\d+) frames in the headset");
            Expect.That(m.Success && int.Parse(m.Groups[1].Value) >= 60, "60 frames went to the headset\n" + text);
            Expect.That(text.Contains("→ exiting"), "asking to leave walks the session to EXITING\n" + text);
            var line = text.Split('\n').FirstOrDefault(l => l.Contains("session created"))?.Trim();
            Note.Add($"Monado {line?.Replace("XR: ", "")}; {m.Groups[1].Value} frames; left cleanly");
        }
        finally
        {
            try { monado.StandardInput.WriteLine(); monado.StandardInput.Close(); } catch (IOException) { }
            if (!monado.WaitForExit(5000)) monado.Kill();
        }
    }

    static string Last(System.Text.StringBuilder sb, int lines)
    {
        string[] all; lock (sb) all = sb.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return string.Join(" | ", all.Skip(Math.Max(0, all.Length - lines)));
    }
}
