using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Draws wholly outside the camera's view (behind it, off to the side, past the far plane) are left out of
/// the frame, the picture unchanged: instanced groups of a field all round the camera, and ordinary renderers.</summary>
static class CullingChecks
{
    const int W = 480, H = 270;

    [Check("render-culling", Order = 42)]
    static void Culling()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 1.6f, 0);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1, 10)), 60);
        // a field of props in every direction, out to 400 m (well past what a 60° view sees)
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        var rng = new Random(5);
        var props = new Matrix4x4[8192];
        for (int i = 0; i < props.Length; i++)
        {
            float a = rng.NextSingle() * MathF.Tau, d = 3 + MathF.Pow(rng.NextSingle(), 2) * 400;
            props[i] = Matrix4x4.CreateScale(0.4f) * Matrix4x4.CreateTranslation(MathF.Cos(a) * d, 0.2f, MathF.Sin(a) * d);
        }
        // in 40 m chunks, as a scatter's chunks submit them: each group of copies is a patch of ground
        static long Chunk(in Matrix4x4 m) => (long)MathF.Floor(m.M41 / 40) * 100000 + (long)MathF.Floor(m.M43 / 40);
        Array.Sort(props, (x, y) => Chunk(x).CompareTo(Chunk(y)));
        var rp = new RenderParams(new Material(Shader.Find("Universal Render Pipeline/Lit")) { color = new Color(0.8f, 0.5f, 0.2f) });
        var chunks = new List<(int start, int count)>();
        for (int i = 0; i < props.Length;)
        {
            int j = i;
            while (j < props.Length && Chunk(props[j]) == Chunk(props[i])) j++;
            chunks.Add((i, j - i));
            i = j;
        }
        void Submit() { foreach (var (start, count) in chunks) Graphics.RenderMeshInstanced(rp, cube, 0, props, count, start); }

        byte[] Frame(bool cull)
        {
            rr.FrustumCulling = cull;
            r.Step();
            Submit();
            return rr.RenderAndRead(scene);
        }
        var all = Frame(false);
        int allCulled = rr.CulledDraws, draws = rr.Draws;
        var culled = Frame(true);
        int left = rr.CulledDraws;
        GpuDevice.WritePng(Paths.Of("docs/status/render/culling.png"), culled, W, H);
        Expect.Equal(0, allCulled, "culling off leaves nothing out");
        Expect.That(left > draws / 3, $"draws outside the view left out: {left} of {draws}");
        Expect.That(all.AsSpan().SequenceEqual(culled), "the same picture with and without culling");

        // shadows still come from casters outside the view: the sun's cascades don't use the camera's culling
        var casterObject = scene.Spawn("Behind");
        casterObject.transform.position = new Vector3(0, 3, -2);
        var caster = casterObject.AddComponent<Shape>();
        caster.mesh = "cube";
        rr.FrustumCulling = false; r.Step(); var withOff = rr.RenderAndRead(scene);
        rr.FrustumCulling = true; r.Step(); var withOn = rr.RenderAndRead(scene);
        Expect.That(withOff.AsSpan().SequenceEqual(withOn), "a caster behind the camera shades the same with culling on");

        // nothing allocated a frame
        var into = new byte[W * H * 4];
        for (int f = 0; f < 3; f++) { r.Step(); Submit(); rr.RenderAndRead(scene, into); }
        long bytes = 0;
        for (int f = 0; f < 10; f++)
        {
            r.Step();
            long at = GC.GetAllocatedBytesForCurrentThread();
            Submit();
            rr.RenderAndRead(scene, into);
            bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.That(bytes <= 1024, $"10 frames allocate {bytes} B");
        Note.Add($"{left} of {draws} draws outside the view left out, the picture unchanged; off-screen casters still cast; {bytes} B over 10 frames");
    }
}
