using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Milestone 13: ParticleSystem, as Bards uses it for smoke, sparks, dust and its weather: emission over
/// time, Emit with EmitParams, Stop and Clear, the over-lifetime modules, local and world space, and the billboard
/// pass that draws them.</summary>
static class UnityParticleChecks
{
    const int W = 320, H = 180;

    static bool Red((byte r, byte g, byte b) c) => c.r > 60 && c.r > c.g * 2 && c.r > c.b * 2;
    static bool Blue((byte r, byte g, byte b) c) => c.b > 60 && c.b > c.r * 2 && c.b > c.g * 1.3f;
    static (byte r, byte g, byte b) Px(byte[] p, int x, int y) { int i = (y * W + x) * 4; return (p[i], p[i + 1], p[i + 2]); }

    static int Rows(byte[] p, int x, Func<(byte, byte, byte), bool> test)
    {
        int n = 0;
        for (int y = 0; y < H; y++) if (test(Px(p, x, y))) n++;
        return n;
    }

    static void Run(Runtime r, double seconds) { for (int i = 0, n = (int)Math.Round(seconds * 60); i < n; i++) r.Tick(1 / 60.0); }

    [Check("unity-particles", Order = 52)]
    static void Particles()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        rr.RenderAndRead(scene);

        // ---- emission over time ----
        var o = scene.Spawn("Smoke");
        o.transform.position = new Vector3(0, 30, 0);
        var ps = o.AddComponent<ParticleSystem>();
        Expect.That(o.GetComponent<ParticleSystemRenderer>() != null, "a ParticleSystem brings its renderer");
        Expect.That(ps.isPlaying, "plays on awake");
        var main = ps.main;
        main.startLifetime = 2;
        main.startSpeed = 0;
        var emission = ps.emission;
        emission.rateOverTime = 30;
        Run(r, 1);
        Expect.That(ps.particleCount is >= 29 and <= 31, $"30 a second for 1 s: {ps.particleCount}");
        Run(r, 2);
        Expect.That(ps.particleCount is >= 58 and <= 61, $"2 s lives at 30 a second level off at 60: {ps.particleCount}");

        // Stop lets the living ones finish; Stop with clear empties it at once
        ps.Stop();
        Expect.That(!ps.isEmitting && ps.particleCount > 50, "stopped: no new ones, the old ones live on");
        Run(r, 2.1);
        Expect.Equal(0, ps.particleCount, "all gone 2 s after Stop");
        Expect.That(!ps.isPlaying && !ps.IsAlive(), "not playing once the last one dies");
        ps.Play();
        Run(r, 0.5);
        Expect.That(ps.particleCount > 10, "playing again");
        ps.Stop(true, ParticleSystemStopBehavior.StopEmittingAndClear);
        Expect.Equal(0, ps.particleCount, "StopEmittingAndClear");

        // maxParticles caps it
        main.maxParticles = 10;
        ps.Emit(50);
        Expect.Equal(10, ps.particleCount, "Emit stops at maxParticles");
        ps.Clear();
        main.maxParticles = 1000;

        // ---- drawing: one red particle by EmitParams, in front of a camera 5 m away ----
        emission.enabled = false;
        var eye = new Vector3(0, 30, -5);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 30, 0)), 40);
        main.startLifetime = 1000;
        var at = new ParticleSystem.EmitParams { position = Vector3.Zero, startColor = new Color32(255, 0, 0, 255), startSize = 1, velocity = Vector3.Zero };
        ps.Emit(at, 1);
        Run(r, 1 / 60.0);
        var px = rr.RenderAndRead(scene);
        Expect.Equal(1, rr.BillboardsDrawn, "one particle drawn");
        Expect.That(Red(Px(px, W / 2, H / 2)), $"a red particle in the middle, got {Px(px, W / 2, H / 2)}");
        int rows = Rows(px, W / 2, c => Red(c));
        Expect.That(rows is >= 44 and <= 54, $"1 m at 5 m with 40° is about 49 pixels: {rows}");

        // local space: it moves with its object; world space: it stays where it was made
        o.transform.position = new Vector3(3, 30, 0);
        px = rr.RenderAndRead(scene);
        Expect.That(!Red(Px(px, W / 2, H / 2)), "a local-space particle moves with its object");
        ps.Clear();
        o.transform.position = new Vector3(0, 30, 0);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        at.position = new Vector3(0, 30, 0);
        ps.Emit(at, 1);
        o.transform.position = new Vector3(3, 30, 0);
        px = rr.RenderAndRead(scene);
        Expect.That(Red(Px(px, W / 2, H / 2)), "a world-space particle stays put when its object moves");

        // gravity: a world particle falls 4.9 m in a second
        ps.Clear();
        main.gravityModifier = 1;
        at.position = new Vector3(0, 30, 0);
        ps.Emit(at, 1);
        Run(r, 1);
        px = rr.RenderAndRead(scene);
        Expect.That(!Red(Px(px, W / 2, H / 2)), "it fell out of the middle");
        main.gravityModifier = 0;

        // size and colour over the particle's life: half way, half the size and half way from red to blue
        ps.Clear();
        main.simulationSpace = ParticleSystemSimulationSpace.Local;
        o.transform.position = new Vector3(0, 30, 0);
        at.position = Vector3.Zero;
        at.startLifetime = 2;
        at.startColor = new Color32(255, 255, 255, 255);
        ps.Emit(at, 1);
        var size = ps.sizeOverLifetime;
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1, new AnimationCurve(new Keyframe(0, 1), new Keyframe(1, 0)));
        var colour = ps.colorOverLifetime;
        colour.enabled = true;
        var g = new Gradient();
        g.SetKeys([new GradientColorKey(Color.red, 0), new GradientColorKey(Color.blue, 1)], [new GradientAlphaKey(1, 0), new GradientAlphaKey(1, 1)]);
        colour.color = g;
        Run(r, 1.5);
        px = rr.RenderAndRead(scene);
        int late = Rows(px, W / 2, c => Blue(c));
        Expect.That(late is >= 8 and <= 16, $"three quarters through, a quarter of the size (about 12 px): {late}");
        Expect.That(Rows(px, W / 2, c => Red(c)) == 0, "and blue by then");
        size.enabled = false; colour.enabled = false;

        // a texture: a soft dot leaves the corners of the square clear
        ps.Clear();
        var dot = new Texture2D(16, 16);
        for (int y = 0; y < 16; y++)
            for (int x = 0; x < 16; x++)
            {
                float d = MathF.Sqrt((x - 7.5f) * (x - 7.5f) + (y - 7.5f) * (y - 7.5f)) / 8;
                dot.SetPixel(x, y, new Color(1, 1, 1, Math.Clamp(1 - d, 0, 1)));
            }
        dot.Apply();
        var psr = o.GetComponent<ParticleSystemRenderer>();
        psr.sharedMaterial = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit")) { mainTexture = dot };
        at.startLifetime = 1000;
        at.startColor = new Color32(255, 0, 0, 255);
        ps.Emit(at, 1);
        px = rr.RenderAndRead(scene);
        Expect.That(Red(Px(px, W / 2, H / 2)), "a textured particle: solid in the middle");
        Expect.That(!Red(Px(px, W / 2 - 22, H / 2 - 22)), "and clear in its corners");

        // ---- a plume of smoke over the meadow, with nothing allocated a frame ----
        ps.Clear();
        o.transform.position = new Vector3(-2, 0.2f, 2);
        main.startLifetime = new ParticleSystem.MinMaxCurve(2.5f, 3.5f);
        main.startSpeed = new ParticleSystem.MinMaxCurve(1.2f, 2f);
        main.startSize = new ParticleSystem.MinMaxCurve(0.5f, 0.9f);
        main.startColor = new Color(0.85f, 0.85f, 0.88f, 0.6f);
        main.simulationSpace = ParticleSystemSimulationSpace.World;
        main.maxParticles = 300;
        emission.enabled = true;
        emission.rateOverTime = 40;
        var shape = ps.shape;
        shape.shapeType = ParticleSystemShapeType.Cone;
        shape.angle = 12;
        shape.radius = 0.3f;
        shape.rotation = new Vector3(-90, 0, 0);   // the cone's +Z turned up
        size.enabled = true;
        size.size = new ParticleSystem.MinMaxCurve(1, new AnimationCurve(new Keyframe(0, 0.6f), new Keyframe(1, 2.2f)));
        var smoke = new Gradient();
        smoke.SetKeys([new GradientColorKey(Color.white, 0), new GradientColorKey(new Color(0.6f, 0.6f, 0.65f), 1)],
                      [new GradientAlphaKey(0, 0), new GradientAlphaKey(1, 0.15f), new GradientAlphaKey(0, 1)]);
        colour.color = smoke;
        colour.enabled = true;
        var noise = ps.noise;
        noise.enabled = true;
        noise.strength = 0.4f;
        psr.sortMode = ParticleSystemSortMode.Distance;
        ps.Play();
        Run(r, 4);
        Expect.That(ps.particleCount is > 100 and <= 300, $"a steady plume: {ps.particleCount}");
        // the cone points up: the particles rose
        var view = new Vector3(0, 3, -9);
        rr.SetCamera(view, RenderChecks.Look(view, new Vector3(-2, 2.5f, 2)), 50);
        for (int f = 0; f < 10; f++) { r.Tick(1 / 60.0); rr.Render(scene); }
        long bytes0 = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 0; f < 60; f++) { r.Tick(1 / 60.0); rr.Render(scene); }
        rr.Device.WaitIdle();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - bytes0;
        Expect.Equal(0L, bytes, "bytes allocated over 60 frames of smoke, simulated and drawn");
        px = rr.RenderAndRead(scene);
        Expect.Equal(ps.particleCount, rr.BillboardsDrawn, "every particle drawn");
        GpuDevice.WritePng(Paths.Of("docs/status/m13-particles.png"), px, W, H);

        // a destroyed system draws nothing
        scene.Destroy(o);
        r.Tick(1 / 60.0);
        rr.RenderAndRead(scene);
        Expect.Equal(0, rr.BillboardsDrawn, "nothing drawn once the system is gone");
        rr.UseSceneCamera();
        Note.Add($"30/s for 1 s; Stop, Clear, maxParticles; 1 m particle {rows} px at 5 m; local/world; gravity; size+colour over life; texture; plume 0 B over 60 frames");
    }
}
