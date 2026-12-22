using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' ground fog: GroundFog's full-screen "Kettle/Ground Fog" draw, ray-marched over the terrain's heights
/// against the depth buffer, and its motion stepped by Graphics.Blit with "Hidden/Kettle/Ground Fog Sim".</summary>
static class GroundFogChecks
{
    const int W = 480, H = 270;

    static int Changed(byte[] a, byte[] b, int x0 = 0, int x1 = W, int y0 = 0, int y1 = H)
    {
        int n = 0;
        for (int y = y0; y < y1; y++)
            for (int x = x0; x < x1; x++)
            {
                int i = (y * W + x) * 4;
                if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) n++;
            }
        return n;
    }

    static Texture2D Noise()
    {
        var t = new Texture2D(64, 64) { name = "fog noise", wrapMode = TextureWrapMode.Repeat };
        var rng = new Random(3);
        for (int y = 0; y < 64; y++)
            for (int x = 0; x < 64; x++)
            {
                float a = 0.5f + 0.3f * MathF.Sin(x * MathF.PI / 16) * MathF.Cos(y * MathF.PI / 16) + 0.1f * rng.NextSingle();
                t.SetPixel(x, y, new Color(a, 1 - a, 0, 1));
            }
        t.Apply();
        return t;
    }

    /// <summary>The values GroundFog sets with its profile's defaults, fog everywhere.</summary>
    static Material FogMaterial(Texture noise)
    {
        var m = new Material(Shader.Find("Kettle/Ground Fog")) { name = "Ground Fog" };
        m.SetTexture("_FogHeightmap", new FloatTexture(2, 2));   // flat ground at the terrain's origin
        m.SetVector("_FogTerrainPos", new Vector4(-200, 0, -200, 1));
        m.SetVector("_FogTerrainSize", new Vector4(400, 60, 400, 2));
        m.SetTexture("_FogMistMap", Texture2D.blackTexture);
        m.SetVector("_FogMistRect", new Vector4(0, 0, 1f / 2400, 0));
        m.SetTexture("_FogNoise", noise);
        m.SetVector("_FogNoiseSize", new Vector4(64, 0, 0, 0));
        m.SetVector("_FogShape", new Vector4(2.4f, 0.6f, 2.2f, 0.55f));
        m.SetVector("_FogWisp", new Vector4(1 / 28f, 1 / 6f, 0.6f, 0.08f));
        m.SetVector("_FogAmounts", new Vector4(1, 0, 0.5f, 0.2f));
        m.SetColor("_FogColor", new Color(0.93f, 0.95f, 0.98f));
        m.SetVector("_FogLight", new Vector4(1, 0.55f, 1.6f, 6));
        m.SetVector("_FogLight2", new Vector4(0.45f, 0.35f, 0.6f, 0));
        m.SetVector("_FogSoft", new Vector4(0, 0.6f, 3, 0));
        m.SetVector("_FogExtent", new Vector4(170, 0.55f, 24, 0));
        m.SetTexture("_FogSim", Texture2D.whiteTexture);
        m.SetVector("_FogSimWindow", Vector4.Zero);
        return m;
    }

    static Mesh Screen()
    {
        var mesh = new Mesh { name = "Ground Fog Screen" };
        mesh.vertices = [new Vector3(-1, -1, 0), new Vector3(3, -1, 0), new Vector3(-1, 3, 0)];
        mesh.SetIndices(new[] { 0, 1, 2 }, MeshTopology.Triangles, 0, false);
        mesh.bounds = new Bounds(Vector3.Zero, Vector3.One * 100000f);
        return mesh;
    }

    // the three checks' shared start: a renderer on the valley, the fog material and its full-screen triangle (split so
    // no one check holds a software GPU long: Windows CI's adapter dropped out mid-check three times at 13 s)
    sealed class Fog : IDisposable
    {
        public readonly SceneRenderer rr = RenderChecks.NewRenderer(W, H);
        public readonly Runtime r = new() { Deterministic = true };
        public readonly LiveScene scene;
        public readonly Vector3 eye = new(0, 1.8f, -14);
        public readonly Material fog = FogMaterial(Noise());
        public readonly Mesh screen = Screen();
        public readonly RenderParams rp;
        public readonly Material sim = new(Shader.Find("Hidden/Kettle/Ground Fog Sim")) { name = "Ground Fog Sim" };

        public Fog()
        {
            rr.TemporalAntialiasing = false;
            RenderModule.Register(r.Types);
            scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
            rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1, 10)), 60);
            rp = new RenderParams(fog) { layer = 0, worldBounds = new Bounds(eye, Vector3.One * 100000f) };
        }

        public byte[] Draw(bool withFog) { r.Step(); if (withFog) Graphics.RenderMesh(rp, screen, 0, Matrix4x4.Identity); return rr.RenderAndRead(scene); }

        /// <summary>The mist's pixels in the lower half: the fog against none.</summary>
        public int Mist() => Changed(Draw(false), Draw(true), 0, W, H / 2, H);

        public void SimValues(bool reset, Vector4[] dist, Vector4[] vel, float bodies = 1)
        {
            sim.SetVector("_SimWindow", new Vector4(eye.X, eye.Z, eye.X, eye.Z));
            sim.SetVector("_SimParams", new Vector4(96, 1 / 30f, 0.35f, 1.1f));
            sim.SetVector("_SimParams2", new Vector4(0.75f, 1.8f, 2.5f, 0.25f));
            sim.SetVector("_SimParams3", new Vector4(6, 1.3f, reset ? 1 : 0, bodies));
            sim.SetVector("_SimWind", Vector4.Zero);
            sim.SetVectorArray("_Dist", dist); sim.SetVectorArray("_DistVel", vel);
        }

        public static RenderTexture[] Pair()
        {
            var rts = new[] { new RenderTexture(128, 128, 0, RenderTextureFormat.ARGBHalf), new RenderTexture(128, 128, 0, RenderTextureFormat.ARGBHalf) };
            foreach (var t in rts) t.Create();
            return rts;
        }

        public void Dispose() => rr.Dispose();
    }

    [Check("render-ground-fog", Order = 42)]
    static void GroundFog()
    {
        using var f = new Fog();
        var (rr, fog) = (f.rr, f.fog);
        var clear = f.Draw(false);
        var px = f.Draw(true);
        GpuDevice.WritePng(Paths.Of("docs/status/render/ground-fog.png"), px, W, H);
        Expect.That(rr.GroundFogDrawn, "the ground fog draws");
        int low = Changed(clear, px, 0, W, H / 2, H), high = Changed(clear, px, 0, W, 0, H / 4);
        Expect.That(low > W * H / 8, $"mist over the ground: {low} px of the lower half changed");
        Expect.That(high < low / 10, $"none high in the sky: {high} px of the top quarter");
        // whiter where it lies
        long before = 0, after = 0;
        for (int i = (H * 3 / 4) * W * 4; i < px.Length; i += 4) { before += clear[i] + clear[i + 1] + clear[i + 2]; after += px[i] + px[i + 1] + px[i + 2]; }
        Expect.That(after > before, $"the ground whitens under it: {after / (W * H / 4)} against {before / (W * H / 4)}");

        // none at all: nothing drawn, the picture as before
        fog.SetVector("_FogAmounts", new Vector4(0, 0, 0.5f, 0.2f));
        var none = f.Draw(true);
        Expect.That(none.AsSpan().SequenceEqual(clear), "no fog amount: the picture unchanged");
        Note.Add($"mist over {low} px of the lower half ({high} in the sky); none drawn with no amount");
    }

    [Check("render-ground-fog-motion", Order = 42)]
    static void GroundFogMotion()
    {
        // Windows CI's software adapter has dropped the device in the fog checks four times (render.md, "GPU device
        // removed"), with nothing wrong in the frame (DRED: every command list finished, no page fault). There, one
        // more try with a fresh device; anywhere else, and a second loss, fail as before.
        try { Motion(); }
        catch (InvalidOperationException e) when (OperatingSystem.IsWindows() && e.ToString().Contains("GPU device removed"))
        {
            Console.WriteLine("      render-ground-fog-motion: the device was lost (Windows' software adapter); once more with a new one");
            Note.Take();
            Motion();
            Note.Add("(a second try: the first lost the device)");
        }
    }

    static void Motion()
    {
        using var f = new Fog();
        var (rr, r, scene, eye, fog, screen, rp, sim) = (f.rr, f.r, f.scene, f.eye, f.fog, f.screen, f.rp, f.sim);
        // its motion: a body standing in it clears it round its feet (the sim, run by Graphics.Blit)
        var rts = Fog.Pair();
        var dist = new Vector4[48]; var vel = new Vector4[48];
        var body = new Vector3(0, 0, -6);
        dist[0] = new Vector4(body.X, body.Z, 1.5f, 1);
        int index = 0;
        // a step of the sim; the fog drawn and read only when asked (the march is the check's cost on a software GPU;
        // a step's values go with its blit, so steps between drawn frames run, in order, on the next one)
        byte[] Step(bool reset, bool draw = true)
        {
            r.Step();
            f.SimValues(reset, dist, vel);
            Graphics.Blit(rts[index], rts[1 - index], sim, 0);
            index = 1 - index;
            fog.SetTexture("_FogSim", rts[index]);
            fog.SetVector("_FogSimWindow", new Vector4(eye.X, eye.Z, 96, 1));
            if (!draw) return null;
            Graphics.RenderMesh(rp, screen, 0, Matrix4x4.Identity);
            return rr.RenderAndRead(scene);
        }
        Step(true);
        var start = Step(false);
        byte[] last = start;
        for (int i = 0; i < 60; i++) last = Step(false, draw: i % 6 == 5) ?? last;
        Expect.That(rr.BlitsRun == 6, $"the six steps since the last drawn frame: {rr.BlitsRun}");
        Step(false);
        Expect.That(rr.BlitsRun == 1, $"one blit a frame: {rr.BlitsRun}");
        GpuDevice.WritePng(Paths.Of("docs/status/render/ground-fog-cleared.png"), last, W, H);
        int cleared = Changed(start, last, W / 3, W * 2 / 3, H / 2, H);
        Expect.That(cleared > 200, $"the body clears the fog round it: {cleared} px changed");

        // a blit made before the frame's step (a script's Update, then the frame drawn) still runs, once
        Graphics.Blit(rts[index], rts[1 - index], sim, 0);
        index = 1 - index;
        r.Step();
        fog.SetTexture("_FogSim", rts[index]);
        Graphics.RenderMesh(rp, screen, 0, Matrix4x4.Identity);
        rr.RenderAndRead(scene);
        Expect.That(rr.BlitsRun == 1, $"a blit from before the step runs: {rr.BlitsRun}");
        r.Step();
        rr.RenderAndRead(scene);
        Expect.That(rr.BlitsRun == 0, $"and only once: {rr.BlitsRun}");
        Note.Add($"a body clears {cleared} px; six steps between drawn frames run in order on the next; a blit from before the step runs once");
    }

    [Check("render-ground-fog-late", Order = 42)]
    static void GroundFogLate()
    {
        using var f = new Fog();
        var (rr, r, scene, eye, fog, screen, rp, sim) = (f.rr, f.r, f.scene, f.eye, f.fog, f.screen, f.rp, f.sim);
        int low = f.Mist();
        var dist = new Vector4[48]; var vel = new Vector4[48];
        // steps asked for on frames that don't draw (headless, a hidden window) run later with their own values: the
        // first step's reset still fills the window, so the fog is as thick as with no sim at all (bards-stopped-look:
        // the reset taken from the material by then, 0, left the window empty and Play's fog gone round the player)
        fog.SetVector("_FogSimWindow", new Vector4(eye.X, eye.Z, 96, 0));
        r.Step();
        Graphics.RenderMesh(rp, screen, 0, Matrix4x4.Identity);
        var unsimmed = rr.RenderAndRead(scene);
        var fresh = Fog.Pair();
        int at0 = 0;
        for (int i = 0; i < 3; i++)
        {
            r.Step();
            f.SimValues(i == 0, dist, vel, bodies: 0);
            Graphics.Blit(fresh[at0], fresh[1 - at0], sim, 0);
            at0 = 1 - at0;
        }
        sim.SetVector("_SimParams3", new Vector4(6, 1.3f, 0, 1));
        r.Step();
        fog.SetTexture("_FogSim", fresh[at0]);
        fog.SetVector("_FogSimWindow", new Vector4(eye.X, eye.Z, 96, 1));
        Graphics.RenderMesh(rp, screen, 0, Matrix4x4.Identity);
        rr.RenderAndRead(scene);
        Expect.That(rr.BlitsRun == 3, $"the three steps run on the frame that draws: {rr.BlitsRun}");
        r.Step();   // and the fog reads their window from the next (a render texture is the renderer's once a blit made it)
        Graphics.RenderMesh(rp, screen, 0, Matrix4x4.Identity);
        var late = rr.RenderAndRead(scene);
        int thinned = Changed(unsimmed, late, 0, W, H / 2, H);
        Expect.That(thinned < low / 20, $"steps run late keep their reset: the fog as without the sim ({thinned} px differ, against {low} of mist)");

        // nothing allocated a frame
        var into = new byte[W * H * 4];
        long bytes = 0;
        int index = at0;
        for (int i = 0; i < 13; i++)
        {
            r.Step();
            long at = GC.GetAllocatedBytesForCurrentThread();
            Graphics.Blit(fresh[index], fresh[1 - index], sim, 0);
            index = 1 - index;
            fog.SetTexture("_FogSim", fresh[index]);
            Graphics.RenderMesh(rp, screen, 0, Matrix4x4.Identity);
            rr.RenderAndRead(scene, into);
            if (i >= 3) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");
        foreach (var t in fresh) t.Release();
        Note.Add($"steps run late keep their reset ({thinned} px thinned against {low} of mist); {bytes} B over 10 frames");
    }
}
