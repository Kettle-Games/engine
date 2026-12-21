using System.Diagnostics;
using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>One camera drawing into many small render textures (Bards' caravan screen: SlotPreviews draws each slot
/// with one studio camera into its own cached 192² texture via Camera.Render) keeps a picture per texture, but needs
/// one renderer, not one each: a renderer each was ~120 MB of pipelines and targets on lavapipe (4.8 GB for the
/// screen, never given back).</summary>
static class CameraTargetChecks
{
    const int W = 1280, H = 720, Slots = 20, S = 192;

    static long Resident() { using var p = Process.GetCurrentProcess(); p.Refresh(); return p.WorkingSet64; }

    static Entity Cube(LiveScene scene, string name, Vector3 at, Color c)
    {
        var e = scene.Spawn(name);
        e.transform.position = at;
        e.transform.localScale = new Vector3(2);
        e.AddComponent<Shape>().color = c;
        return e;
    }

    [Check("render-camera-targets", Order = 42)]
    static void ManyTargets()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        var red = Cube(scene, "Red", new Vector3(-30, 1.7f, 40), Color.red);
        var blue = Cube(scene, "Blue", new Vector3(30, 1.7f, 40), Color.blue);
        r.Step();
        rr.RenderAndRead(scene);
        var studio = scene.Spawn("Studio");
        var cam = studio.AddComponent<Camera>();
        cam.enabled = false;
        cam.clearFlags = CameraClearFlags.SolidColor;   // as SlotPreviews: a see-through background
        cam.background = new Color(0, 0, 0, 0);
        cam.cullingMask = 1 << 9;   // the subjects only
        red.layer = 9; blue.layer = 9;
        int made = SceneRenderer.PipelinesMade;
        long before = Resident();
        var sw = Stopwatch.StartNew();
        var slots = new List<RenderTexture>();
        for (int i = 0; i < Slots; i++)
        {
            // as SlotPreviews: a cached texture a slot, the subject framed, drawn once during the call
            var t = new RenderTexture(S, S, 24, RenderTextureFormat.ARGB32) { name = "slot " + i, antiAliasing = 4 };
            slots.Add(t);
            var subject = i % 2 == 0 ? red : blue;
            studio.transform.position = subject.transform.position + new Vector3(0, 0, -5);
            studio.transform.rotation = Quaternion.Identity;
            cam.targetTexture = t;
            cam.Render();
            cam.targetTexture = null;
        }
        double ms = sw.Elapsed.TotalMilliseconds;
        r.Step();
        rr.RenderAndRead(scene);
        long grew = (Resident() - before) >> 20;
        Expect.Equal(1, rr.TextureRenderers, "one renderer for the studio camera, not one a texture");
        Expect.Equal(Slots, rr.TexturePictures, "a picture a texture");
        Expect.That(SceneRenderer.PipelinesMade <= made + 1, $"the camera's renderer shares the screen's pipelines ({made} → {SceneRenderer.PipelinesMade})");
        // each slot kept its own picture: red, blue, red, … at its centre
        for (int i = 0; i < Slots; i++)
        {
            var px = rr.Read(slots[i]);
            int k = (S / 2 * S + S / 2) * 4;
            bool isRed = px[k] > 90 && px[k] > px[k + 2] * 2, isBlue = px[k + 2] > 90 && px[k + 2] > px[k] * 2;
            if (i < 2) GpuDevice.WritePng(Paths.Of($"docs/status/render/camera-slot-{i}.png"), px, S, S);
            Expect.That(i % 2 == 0 ? isRed : isBlue, $"slot {i} shows its own subject ({px[k]}, {px[k + 1]}, {px[k + 2]})");
            Expect.That(px[k + 3] == 255 && px[3] == 0, $"slot {i}: the subject opaque ({px[k + 3]}), the cleared background see-through ({px[3]})");
        }
        Expect.That(grew < 200, $"{Slots} slot pictures add {grew} MB resident (a renderer each: ~2.5 GB)");

        // a slot let go gives its picture back; the camera gone, its renderer goes too
        slots[0].Release();
        rr.RenderAndRead(scene);
        Expect.Equal(Slots - 1, rr.TexturePictures, "a released texture's picture let go");
        scene.Destroy(studio);
        r.Step();
        rr.RenderAndRead(scene);
        Expect.Equal(0, rr.TextureRenderers, "the camera destroyed, its renderer let go");
        Note.Add($"{Slots} 192² slots from one camera: 1 renderer, {grew} MB resident, {ms:0} ms");
    }
}
