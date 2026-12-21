using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' sky ("Kettle/Gradient Sky" as RenderSettings.skybox, drawn where nothing else is) and Bards' fog
/// (Atmosphere's globals: capped, coloured like the sky behind it, height fog).</summary>
static class SkyChecks
{
    const int W = 480, H = 270;

    static (int r, int g, int b) At(byte[] px, int x, int y) { int i = (y * W + x) * 4; return (px[i], px[i + 1], px[i + 2]); }

    static int Changed(byte[] a, byte[] b)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) n++;
        return n;
    }

    static void Globals(Vector4 limit, Vector4 heightFog, Vector4 sky)
    {
        Shader.SetGlobalVector("_FogLimit", limit);
        Shader.SetGlobalVector("_HeightFog", heightFog);
        Shader.SetGlobalVector("_AtmosphereSky", sky);
        Shader.SetGlobalVector("_AtmosphereZenith", new Vector4(0.30f, 0.50f, 0.80f, 1));
        Shader.SetGlobalVector("_AtmosphereSun", Vector4.Zero);
    }

    [Check("render-gradient-sky", Order = 42)]
    static void Sky()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 3, -20);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 4, 40)), 60);
        Globals(default, default, default);
        byte[] Draw() { r.Step(); return rr.RenderAndRead(scene); }
        var plain = Draw();
        Expect.That(!rr.SkyDrawn, "no sky without a skybox");

        // the sky: blue overhead, paler toward the horizon, in place of the background
        var lighting = SceneLighting.Of(scene);
        var skyMat = new Material(Shader.Find("Kettle/Gradient Sky")) { name = "sky" };
        skyMat.SetFloat("_CloudCoverage", 0);
        lighting.skybox = skyMat;
        var px = Draw();
        GpuDevice.WritePng(Paths.Of("docs/status/render/bards-sky.png"), px, W, H);
        Expect.That(rr.SkyDrawn, "the sky draws");
        var top = At(px, 4, 2);   // a corner, away from the sun's halo overhead
        var low = At(px, 4, H / 2 - 30);
        Expect.That(top.b > top.r + 20, $"blue overhead: {top}");
        Expect.That(low.r + low.g + low.b > top.r + top.g + top.b + 30, $"paler toward the horizon: {low} against {top}");
        int skyPx = Changed(plain, px);
        Expect.That(skyPx > W * H / 6, $"the sky replaces the background: {skyPx} px");
        // a camera that clears to a colour keeps it
        var camObj = scene.Spawn("Camera");
        var cam = camObj.AddComponent<Camera>();
        cam.clearFlags = CameraClearFlags.SolidColor;
        camObj.transform.position = eye;
        camObj.transform.LookAt(new Vector3(0, 4, 40));
        Draw();
        Expect.That(!rr.SkyDrawn, "a camera clearing to a solid colour draws no sky");
        cam.clearFlags = CameraClearFlags.Skybox;
        Draw();
        Expect.That(rr.SkyDrawn, "a camera clearing to its skybox draws the sky");
        camObj.SetActive(false);
        r.Step();

        // fog: uncapped, the far hills go the fog's colour; Bards' cap leaves them a trace of their own
        lighting.fog = true;
        lighting.fogMode = FogMode.Linear;
        lighting.fogStartDistance = 0; lighting.fogEndDistance = 25;
        lighting.fogColor = new Color(0.95f, 0.95f, 0.95f);
        lighting.skybox = null;
        var fogged = Draw();
        Globals(new Vector4(0.35f, 0, 0, 0), default, default);
        var capped = Draw();
        int keep = Changed(fogged, capped);
        Expect.That(keep > W * H / 10, $"fogMax leaves far ground visible: {keep} px differ");
        var far = At(fogged, W / 2, H / 2 + 8); var farCapped = At(capped, W / 2, H / 2 + 8);
        Expect.That(farCapped.r + farCapped.g + farCapped.b < far.r + far.g + far.b - 20, $"capped far ground darker than full fog: {farCapped} against {far}");

        // the fog takes the sky's colour above the horizon, and height fog fills the low ground
        Globals(new Vector4(0.35f, 0, 0, 0), default, new Vector4(1, 0.45f, 0, 0));
        var skyFog = Draw();
        Expect.That(Changed(capped, skyFog) > 100, $"sky-coloured fog: {Changed(capped, skyFog)} px differ");
        Globals(new Vector4(0.35f, 0, 0, 0), new Vector4(0.08f, 0.3f, 0, 0.9f), default);
        var low2 = Draw();
        int hazed = Changed(capped, low2);
        Expect.That(hazed > W * H / 10, $"height fog: {hazed} px differ");

        // unset globals: the fog as before
        Globals(default, default, default);
        var again = Draw();
        Expect.That(again.AsSpan().SequenceEqual(fogged), "zero globals: Kettle's fog unchanged");

        // nothing allocated a frame with the sky and Bards' fog on
        lighting.skybox = skyMat;
        Globals(new Vector4(0.35f, 0, 0, 0), new Vector4(0.08f, 0.3f, 0, 0.9f), new Vector4(1, 0.45f, 0, 0));
        var into = new byte[W * H * 4];
        for (int f = 0; f < 3; f++) { r.Step(); rr.RenderAndRead(scene, into); }
        long bytes = 0;
        for (int f = 0; f < 10; f++)
        {
            r.Step();
            long at = GC.GetAllocatedBytesForCurrentThread();
            rr.RenderAndRead(scene, into);
            bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        GpuDevice.WritePng(Paths.Of("docs/status/render/bards-fog.png"), into, W, H);
        Globals(default, default, default);
        Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");
        Note.Add($"sky {top} overhead, {low} low, {skyPx} px; fog capped: {keep} px keep their own light ({farCapped} vs {far}); height fog {hazed} px; {bytes} B over 10 frames");
    }
}
