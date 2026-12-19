using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 13: LineRenderer, as Bards draws its characters' limbs, the horse's legs and reins, and the
/// destination column.</summary>
static class UnityLineChecks
{
    const int W = 320, H = 180;

    static bool Red((byte r, byte g, byte b) c) => c.r > 60 && c.r > c.g * 2 && c.r > c.b * 2;
    static (byte r, byte g, byte b) Px(byte[] p, int x, int y) { int i = (y * W + x) * 4; return (p[i], p[i + 1], p[i + 2]); }

    /// <summary>How many rows of column <paramref name="x"/> are red.</summary>
    static int RedRows(byte[] p, int x)
    {
        int n = 0;
        for (int y = 0; y < H; y++) if (Red(Px(p, x, y))) n++;
        return n;
    }

    [Check("unity-lines", Order = 50)]
    static void Lines()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        rr.RenderAndRead(scene);
        int before = rr.Draws;
        var red = new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = Color.red };

        // a 4 m line, 0.5 m wide, across the sky, seen from 5 m with a 40° view: 0.5 m is about 25 pixels
        var o = scene.Spawn("Line");
        var line = o.AddComponent<LineRenderer>();
        line.sharedMaterial = red;
        line.positionCount = 2;
        line.SetPosition(0, new Vector3(-2, 30, 0));
        line.SetPosition(1, new Vector3(2, 30, 0));
        line.widthMultiplier = 0.5f;
        line.shadowCastingMode = ShadowCastingMode.Off;
        var eye = new Vector3(0, 30, -5);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 30, 0)), 40);
        var px = rr.RenderAndRead(scene);
        Expect.Equal(before + 1, rr.Draws, "a line is one draw");
        Expect.That(Red(Px(px, W / 2, H / 2)), $"the line crosses the middle, got {Px(px, W / 2, H / 2)}");
        int rows = RedRows(px, W / 2);
        Expect.That(rows >= 20 && rows <= 30, $"0.5 m at 5 m is {rows} pixels high, not about 25");
        Expect.That(!Red(Px(px, W / 2, 20)), "sky above the line");

        // a width curve: 1 → 0 along the line
        line.widthCurve = new AnimationCurve(new Keyframe(0, 1), new Keyframe(1, 0));
        line.widthMultiplier = 0.6f;
        px = rr.RenderAndRead(scene);
        int left = RedRows(px, W / 2 - 60), right = RedRows(px, W / 2 + 60);
        Expect.That(left > right * 2 && right > 0, $"tapered: {left} pixels near the start, {right} near the end");
        Expect.That(MathF.Abs(line.startWidth - 0.6f) < 1e-5f && line.endWidth == 0, $"startWidth {line.startWidth}, endWidth {line.endWidth}");
        line.startWidth = 0.5f; line.endWidth = 0.5f;

        // facing the view: from straight above, the same line is still a strip (it turned to face up)
        var above = new Vector3(0, 35, 0.01f);
        rr.SetCamera(above, RenderChecks.Look(above, new Vector3(0, 30, 0)), 40);
        px = rr.RenderAndRead(scene);
        int fromAbove = RedRows(px, W / 2);
        Expect.That(fromAbove >= 15, $"a View line faces a camera above it: {fromAbove} pixels across");
        // TransformZ: it lies across its object's Z, so from above it is edge-on and gone
        line.alignment = LineAlignment.TransformZ;
        px = rr.RenderAndRead(scene);
        int edgeOn = RedRows(px, W / 2);
        Expect.That(edgeOn <= 2, $"a TransformZ line is edge-on from above: {edgeOn} pixels across");
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 30, 0)), 40);
        px = rr.RenderAndRead(scene);
        Expect.That(Red(Px(px, W / 2, H / 2)), "a TransformZ line faces Z, seen from in front");
        line.alignment = LineAlignment.View;

        // points in the object's space: the object moved up by 1 m carries the line with it
        line.useWorldSpace = false;
        o.transform.position = new Vector3(0, 30, 0);
        line.SetPositions([new Vector3(-2, 0, 0), new Vector3(2, 0, 0)]);
        px = rr.RenderAndRead(scene);
        Expect.That(Red(Px(px, W / 2, H / 2)), "local points: at the object");
        o.transform.position = new Vector3(0, 31, 0);
        px = rr.RenderAndRead(scene);
        Expect.That(!Red(Px(px, W / 2, H / 2)) && RedRows(px, W / 2) > 15, "local points move with the object");

        // the point API
        line.positionCount = 5;
        Expect.Equal(5, line.positionCount, "positionCount");
        var got = new Vector3[5];
        Expect.Equal(5, line.GetPositions(got), "GetPositions");
        Expect.That(got[1] == new Vector3(2, 0, 0), "points kept when the count grows");
        line.SetPositions([Vector3.Zero]);   // fills only what it has
        Expect.Equal(5, line.positionCount, "SetPositions keeps the count");
        line.startColor = Color.green; line.endColor = Color.blue;
        Expect.That(line.startColor == Color.green && line.endColor == Color.blue, "start and end colours");

        // a moving limb: points change every frame, the camera moves, and nothing allocates
        line.useWorldSpace = true;
        line.positionCount = 12;
        line.startColor = line.endColor = Color.white;
        line.widthCurve = new AnimationCurve(new Keyframe(0, 0.2f), new Keyframe(0.5f, 0.6f), new Keyframe(1, 0.2f));
        line.widthMultiplier = 1;
        o.transform.position = Vector3.Zero;
        var pts = new Vector3[12];
        void Bend(int f)
        {
            for (int i = 0; i < pts.Length; i++) pts[i] = new Vector3(-2 + i * 4f / 11, 30 + 0.5f * MathF.Sin(i * 0.5f + f * 0.1f), 0);
            line.SetPositions(pts);
            var e = new Vector3(0.01f * f, 30, -5);
            rr.SetCamera(e, RenderChecks.Look(e, new Vector3(0, 30, 0)), 40);
        }
        for (int f = 0; f < 10; f++) { Bend(f); rr.Render(scene); }
        long bytes0 = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 10; f < 70; f++) { Bend(f); rr.Render(scene); }
        rr.Device.WaitIdle();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - bytes0;
        Expect.Equal(0L, bytes, "bytes allocated over 60 frames of a bending line");
        px = rr.RenderAndRead(scene);
        Expect.That(RedRows(px, W / 2) > 15, "the bent line still draws after streaming");
        GpuDevice.WritePng(Paths.Of("docs/status/m13-lines.png"), px, W, H);

        // a destroyed line lets go of its mesh
        scene.Destroy(o);
        r.Tick(1 / 60.0);
        rr.RenderAndRead(scene);
        Expect.Equal(before, rr.Draws, "nothing drawn once the line is gone");
        rr.UseSceneCamera();
        Note.Add($"0.5 m line {rows} px at 5 m; tapered {left}→{right} px; View and TransformZ; local points; 0 B over 60 bending frames");
    }
}
