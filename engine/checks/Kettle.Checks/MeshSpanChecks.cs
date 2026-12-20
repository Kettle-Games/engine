using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>A mesh whose vertices a brush moved (MeshData.MarkVertices) streams only that span to the GPU: the same
/// picture as uploading it whole, and vertices outside the span (changed without being marked) stay as they were.</summary>
static class MeshSpanChecks
{
    const int W = 320, H = 180;

    [Check("render-mesh-span", Order = 41)]
    static void MeshSpan()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var eye = new Vector3(0, 1.8f, -14);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 1, 10)), 60);

        var mesh = new Mesh { name = "span" };
        mesh.vertices = [new Vector3(-0.5f, 0, -0.5f), new Vector3(-0.5f, 0, 0.5f), new Vector3(0.5f, 0, 0.5f), new Vector3(0.5f, 0, -0.5f)];
        mesh.normals = [Vector3.UnitY, Vector3.UnitY, Vector3.UnitY, Vector3.UnitY];
        mesh.SetIndices(new[] { 0, 1, 2, 0, 2, 3 }, MeshTopology.Triangles, 0, false);
        var data = mesh.Data;
        var material = new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "span", color = new Color(0.9f, 0.2f, 0.2f) };
        var rp = new RenderParams(material) { layer = 0, worldBounds = new Bounds(Vector3.Zero, Vector3.One * 1000f) };
        var world = Matrix4x4.CreateScale(6) * Matrix4x4.CreateTranslation(0, 0.3f, -8);
        var into = new byte[W * H * 4];
        byte[] Draw() { r.Step(); Graphics.RenderMesh(rp, mesh, 0, world); return rr.RenderAndRead(scene); }
        void Lift(int i, float y) { var v = CollectionsMarshal.AsSpan(data.Vertices); v[i].Position.Y = y; }

        var flat = Draw();
        // the far edge (vertices 1, 2) lifted, marked: just that span goes
        Lift(1, 0.4f); Lift(2, 0.4f);
        data.MarkVertices(1, 2);
        var lifted = Draw();
        Expect.That(Changed(flat, lifted) > 300, $"the lifted edge is drawn: {Changed(flat, lifted)} px");
        data.Version++;   // the whole mesh again: the same picture
        Expect.Equal(0, Changed(lifted, Draw()), "the span streamed = the whole mesh uploaded");

        // vertex 3 moved without being marked (only 1 marked again): the GPU keeps it where it was, so only the span went
        int v = data.Version;
        Lift(3, 0.4f);
        data.MarkVertices(1, 1);
        Expect.That(data.ChangedVertices(v, out _, out _), "a span after the whole upload");
        var partial = Draw();
        Expect.Equal(0, Changed(lifted, partial), "a vertex outside the span isn't sent");
        data.Version++;
        var whole = Draw();
        Expect.That(Changed(lifted, whole) > 100, $"and goes with the next whole upload: {Changed(lifted, whole)} px");

        // spans each frame allocate nothing
        long bytes = 0;
        for (int f = 0; f < 13; f++)
        {
            Lift(1, 0.4f + 0.02f * f);
            data.MarkVertices(1, 1);
            r.Step();
            long at = GC.GetAllocatedBytesForCurrentThread();
            Graphics.RenderMesh(rp, mesh, 0, world);
            rr.RenderAndRead(scene, into);
            if (f >= 3) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.That(bytes <= 1024, $"10 frames streaming a span allocate {bytes} B");
        Note.Add($"a lifted edge {Changed(flat, lifted)} px, the same as a whole upload; an unmarked vertex stays until the next whole one; {bytes} B over 10 frames");
    }

    static int Changed(byte[] a, byte[] b)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i += 4)
            if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) >= 12) n++;
        return n;
    }
}
