using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>The render lane's Unity API for Bards: pipeline callbacks, Graphics.RenderMesh, property blocks, cameras,
/// render textures, lights, enums, renderers and volumes, each with Unity's names and meanings.</summary>
static class RenderApiChecks
{
    const int W = 320, H = 180;

    /// <summary>The valley (camera at (0, 1.7, -10) looking down +Z, a sun, grass) and a renderer for it.</summary>
    static (SceneRenderer rr, Runtime r, LiveScene scene) Valley()
    {
        var rr = RenderChecks.NewRenderer(W, H);
        rr.TemporalAntialiasing = false;
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        return (rr, r, scene);
    }

    static Entity Find(LiveScene scene, string name) => scene.Entities.First(e => e.name == name);

    static (int r, int g, int b) Px(byte[] p, int x, int y) { int i = (y * W + x) * 4; return (p[i], p[i + 1], p[i + 2]); }
    static bool Red((int r, int g, int b) c) => c.r > 90 && c.r > c.g * 2 && c.r > c.b * 2;
    static bool Blue((int r, int g, int b) c) => c.b > 90 && c.b > c.r * 2 && c.b > c.g * 1.5f;

    static Material Lit(Color c) => new(Shader.Find("Universal Render Pipeline/Lit")) { color = c };

    static readonly List<string> order = new();
    static Camera seen;
    static Entity moved;
    static void BeginContext(ScriptableRenderContext ctx, List<Camera> cameras) => order.Add($"begin context {cameras.Count}");
    static void BeginCamera(ScriptableRenderContext ctx, Camera c) { order.Add("begin camera"); seen = c; if (moved != null) moved.transform.position = new Vector3(0, 1.7f, -6); }
    static void EndCamera(ScriptableRenderContext ctx, Camera c) => order.Add("end camera");
    static void EndContext(ScriptableRenderContext ctx, List<Camera> cameras) => order.Add("end context");
    static void Throws(ScriptableRenderContext ctx, Camera c) => throw new InvalidOperationException("a broken handler");
    static int quiet;
    static void Quiet(ScriptableRenderContext ctx, Camera c) => quiet++;

    [Check("render-callbacks", Order = 41)]
    static void Callbacks()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var cam = Find(scene, "Camera").GetComponent<Camera>();
        // a red cube parked out of sight; the camera callback brings it in front of the camera before the frame
        moved = scene.Spawn("Moved");
        moved.transform.position = new Vector3(0, -50, 0);
        moved.AddComponent<Shape>().color = Color.red;
        RenderPipelineManager.beginContextRendering += BeginContext;
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        RenderPipelineManager.endCameraRendering += EndCamera;
        RenderPipelineManager.endContextRendering += EndContext;
        try
        {
            var px = rr.RenderAndRead(scene);
            Expect.Equal("begin context 1, begin camera, end camera, end context", string.Join(", ", order), "callback order");
            Expect.That(ReferenceEquals(seen, cam), "beginCameraRendering gets the camera being drawn");
            Expect.That(Red(Px(px, W / 2, H / 2)), $"what the callback moved shows the same frame: {Px(px, W / 2, H / 2)}");
        }
        finally
        {
            RenderPipelineManager.beginContextRendering -= BeginContext;
            RenderPipelineManager.beginCameraRendering -= BeginCamera;
            RenderPipelineManager.endCameraRendering -= EndCamera;
            RenderPipelineManager.endContextRendering -= EndContext;
            moved = null;
        }
        // a handler that throws is logged and the frame goes on
        int errors = Log.Errors;
        RenderPipelineManager.beginCameraRendering += Throws;
        try { rr.RenderAndRead(scene); }
        finally { RenderPipelineManager.beginCameraRendering -= Throws; }
        Expect.Equal(errors + 1, Log.Errors, "the throwing handler is logged");
        // no camera: the context callbacks still run, with no cameras
        order.Clear();
        RenderPipelineManager.beginContextRendering += BeginContext;
        RenderPipelineManager.beginCameraRendering += BeginCamera;
        cam.enabled = false;
        try { rr.RenderAndRead(scene); }
        finally { RenderPipelineManager.beginContextRendering -= BeginContext; RenderPipelineManager.beginCameraRendering -= BeginCamera; cam.enabled = true; }
        Expect.Equal("begin context 0", string.Join(", ", order), "without a camera");
        // with a handler on, frames still allocate nothing
        RenderPipelineManager.beginCameraRendering += Quiet;
        var into = new byte[W * H * 4];
        rr.RenderAndRead(scene, into);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) rr.RenderAndRead(scene, into);
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        RenderPipelineManager.beginCameraRendering -= Quiet;
        Expect.That(quiet == 21 && bytes <= 480, $"20 frames with a handler: {quiet} calls, {bytes} B");
        Note.Add($"begin/end context and camera in order, around each frame; {bytes} B over 20 frames");
    }

    struct Instance { public Matrix4x4 objectToWorld; public uint tag; }

    [Check("render-graphics", Order = 41)]
    static void GraphicsDraws()
    {
        var (rr, r, scene) = Valley();
        using var _ = rr;
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx") ?? throw new CheckFailed("no built-in cube");
        int baseline = Count(rr.RenderAndRead(scene));
        int before = rr.Draws;

        // one mesh, this frame, at a matrix
        var red = new RenderParams(Lit(Color.red));
        Graphics.RenderMesh(red, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        var px = rr.RenderAndRead(scene);
        Expect.That(Red(Px(px, W / 2, H / 2)) && rr.Draws == before + 1, $"RenderMesh draws a red cube: {Px(px, W / 2, H / 2)}, {rr.Draws - before} draws");
        Expect.That(Count(rr.RenderAndRead(scene)) > baseline, "a second render of the same frame draws it again (every camera that frame)");
        // a property block over the material
        var props = new MaterialPropertyBlock();
        props.SetColor("_BaseColor", Color.blue);
        Graphics.RenderMesh(new RenderParams(Lit(Color.red)) { matProps = props }, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        // the next frame: last frame's calls are gone
        r.Step();
        px = rr.RenderAndRead(scene);
        Expect.That(rr.Draws == before && !Red(Px(px, W / 2, H / 2)), $"the next frame starts empty: {rr.Draws - before} draws");

        // instanced: a row of five, from matrices and from structs with the matrix first
        var row = new Matrix4x4[7];
        for (int i = 0; i < row.Length; i++) row[i] = Matrix4x4.CreateScale(0.5f) * Matrix4x4.CreateTranslation(-1.5f + i * 0.75f - 0.75f, 1.2f, -6);
        Graphics.RenderMeshInstanced(red, cube, 0, row, 5, 1);
        px = rr.RenderAndRead(scene);
        Expect.Equal(before + 5, rr.Draws, "instanceCount 5 from startInstance 1");
        int reds = 0;
        for (int x = 0; x < W; x++) if (Red(Px(px, x, (int)(H * 0.62f)))) reds++;
        var structs = new Instance[3];
        for (int i = 0; i < 3; i++) structs[i] = new Instance { objectToWorld = Matrix4x4.CreateTranslation(-2 + i * 2, 2.6f, -4), tag = (uint)i };
        var blue = new RenderParams(Lit(Color.blue)) { shadowCastingMode = ShadowCastingMode.On };
        Graphics.RenderMeshInstanced(blue, cube, 0, structs);
        px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/render/graphics-rendermesh.png"), px, W, H);
        Expect.Equal(before + 8, rr.Draws, "and three from structs");
        Expect.That(Blue(Px(px, W / 2, (int)(H * 0.3f))), $"the struct instances are blue: {Px(px, W / 2, (int)(H * 0.3f))}");

        // only for a named camera, and only on layers the camera sees
        var other = scene.Spawn("Other").AddComponent<Camera>();
        other.enabled = false;
        r.Step();
        Graphics.RenderMesh(new RenderParams(Lit(Color.red)) { camera = other }, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        Graphics.RenderMesh(new RenderParams(Lit(Color.red)) { layer = 5 }, cube, 0, Matrix4x4.CreateTranslation(0, 1.7f, -6));
        var main = Find(scene, "Camera").GetComponent<Camera>();
        main.cullingMask = ~(1 << 5);
        rr.RenderAndRead(scene);
        Expect.Equal(before, rr.Draws, "another camera's draw and a hidden layer's draw aren't drawn");
        main.cullingMask = -1;
        rr.RenderAndRead(scene);
        Expect.Equal(before + 1, rr.Draws, "the layer shows once the mask has it");

        // no allocation, frame after frame, once the queue has grown
        var into = new byte[W * H * 4];
        long bytes = 0;
        for (int f = 0; f < 25; f++)
        {
            r.Step();   // the game's frame isn't what's measured
            long at = GC.GetAllocatedBytesForCurrentThread();
            Graphics.RenderMeshInstanced(red, cube, 0, row);
            rr.RenderAndRead(scene, into);
            if (f >= 5) bytes += GC.GetAllocatedBytesForCurrentThread() - at;
        }
        Expect.That(bytes <= 1024, $"20 frames of instanced draws allocate {bytes} B");
        Note.Add($"RenderMesh, RenderMeshInstanced (matrices and structs, count and start), per-camera and per-layer; {reds} px of the red row; {bytes} B over 20 frames");
    }

    static int Count(byte[] px) { int n = 0; for (int y = 0; y < H; y++) for (int x = 0; x < W; x++) if (Red(Px(px, x, y))) n++; return n; }

    [Check("unity-property-blocks", Order = 41)]
    static void PropertyBlocks()
    {
        var block = new MaterialPropertyBlock();
        Expect.That(block.isEmpty, "a new block is empty");
        var m = Matrix4x4.CreateTranslation(1, 2, 3);
        block.SetMatrix("_Wind", m);
        Expect.That(block.GetMatrix("_Wind") == m && block.HasMatrix("_Wind") && block.GetMatrix("_None") == Matrix4x4.Identity, "matrices (identity when unset)");
        block.SetColor("_Tint", Color.red);
        block.SetFloat("_Amount", 0.5f);
        Expect.That(block.HasColor("_Tint") && block.HasFloat("_Amount") && !block.HasColor("_Missing") && block.HasProperty("_Wind"), "Has… per name");
        var v = new[] { new Vector4(1, 0, 0, 0), new Vector4(0, 2, 0, 0) };
        block.SetVectorArray("_Points", v);
        v[0] = default;
        var got = block.GetVectorArray("_Points");
        Expect.That(got.Length == 2 && got[0].X == 1 && got[1].Y == 2, "SetVectorArray copies");
        var list = new List<Vector4>();
        block.GetVectorArray("_Points", list);
        Expect.That(list.Count == 2 && block.GetVectorArray("_Nope") == null, "into a list; null when unset");
        block.SetFloatArray("_Weights", new List<float> { 1, 2, 3 });
        block.SetMatrixArray("_Bones", new[] { m, Matrix4x4.Identity });
        Expect.That(block.GetFloatArray("_Weights")[2] == 3 && block.GetMatrixArray("_Bones")[0] == m, "float and matrix arrays");

        var copy = new MaterialPropertyBlock();
        block.CopyTo(copy);
        Expect.That(copy.GetMatrix("_Wind") == m && copy.GetVectorArray("_Points").Length == 2, "CopyTo takes matrices and arrays");
        block.Clear();
        Expect.That(block.isEmpty && !block.HasMatrix("_Wind"), "Clear");

        var mat = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        mat.SetVectorArray("_Points", new[] { new Vector4(5, 0, 0, 0) });
        mat.SetMatrix("_M", m);
        var mat2 = new Material(mat);
        Expect.That(mat2.GetVectorArray("_Points")[0].X == 5 && mat2.GetMatrix("_M") == m && mat.HasColor("_BaseColor"), "materials hold them too, and copy them");

        // a renderer's block keeps them
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var mr = scene.Spawn("M").AddComponent<MeshRenderer>();
        mr.SetPropertyBlock(copy);
        var back = new MaterialPropertyBlock();
        mr.GetPropertyBlock(back);
        Expect.That(back.GetMatrix("_Wind") == m && back.GetFloatArray("_Weights").Length == 3, "SetPropertyBlock/GetPropertyBlock round trip");
        Note.Add("matrices, float/vector/matrix arrays, Has… on blocks and materials");
    }
}
