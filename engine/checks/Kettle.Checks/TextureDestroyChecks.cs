using System.Diagnostics;
using System.Numerics;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Object.Destroy on a script's Texture2D gives its GPU copy back: Bards makes and destroys pictures as it goes
/// (a particle's texture here), and a renderer that kept each one would grow without end.</summary>
static class TextureDestroyChecks
{
    const int W = 160, H = 90, Size = 1024, Rounds = 60;

    static long Resident() { using var p = Process.GetCurrentProcess(); p.Refresh(); return p.WorkingSet64; }

    [Check("render-texture-destroy", Order = 52)]
    static void DestroyedTextures()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        var o = scene.Spawn("Spark");
        o.transform.position = new Vector3(0, 30, 0);
        var ps = o.AddComponent<ParticleSystem>();
        var main = ps.main;
        main.startLifetime = 1000;
        main.startSpeed = 0;
        main.startSize = 2;
        var emission = ps.emission;
        emission.enabled = false;
        var psr = o.GetComponent<ParticleSystemRenderer>();
        var material = new Material(Shader.Find("Universal Render Pipeline/Particles/Unlit"));
        psr.sharedMaterial = material;
        ps.Emit(new ParticleSystem.EmitParams { startColor = new Color32(255, 255, 255, 255) }, 1);
        var eye = new Vector3(0, 30, -5);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 30, 0)), 40);
        rr.RenderAndRead(scene);
        int before = rr.ScriptTextureCopies;

        Texture2D Picture(Color c)
        {
            var t = new Texture2D(Size, Size) { name = "made" };
            var px = new Color32[Size * Size];
            Array.Fill(px, (Color32)c);
            t.SetPixels32(px);
            t.Apply();
            return t;
        }

        // one drawn, then destroyed: its copy goes, and it draws as nothing (not its old picture)
        var red = Picture(Color.red);
        material.mainTexture = red;
        var px = rr.RenderAndRead(scene);
        int k = (H / 2 * W + W / 2) * 4;
        Expect.That(px[k] > 150 && px[k + 1] < 60, $"drawn with its picture ({px[k]}, {px[k + 1]}, {px[k + 2]})");
        Expect.Equal(before + 1, rr.ScriptTextureCopies, "a GPU copy made");
        Object.Destroy(red);
        Expect.That(!red, "a destroyed texture reads false");
        px = rr.RenderAndRead(scene);
        Expect.Equal(before, rr.ScriptTextureCopies, "its GPU copy freed");
        Expect.That(red.gpu == null, "and its handle to it let go");
        Expect.That(!(px[k] > 150 && px[k + 1] < 60), $"it no longer draws its picture ({px[k]}, {px[k + 1]}, {px[k + 2]})");

        // many made and destroyed: what's resident stays put (4 MB each: 240 MB if kept)
        rr.RenderAndRead(scene);
        long start = Resident();
        for (int i = 0; i < Rounds; i++)
        {
            var t = Picture(i % 2 == 0 ? Color.green : Color.blue);
            material.mainTexture = t;
            rr.RenderAndRead(scene);
            Object.Destroy(t);
        }
        rr.RenderAndRead(scene);
        long grew = (Resident() - start) >> 20;
        Expect.Equal(before, rr.ScriptTextureCopies, "every destroyed texture's copy freed");
        Expect.That(grew < 120, $"{Rounds} {Size}² textures made and destroyed add {grew} MB resident");
        Note.Add($"a destroyed Texture2D's GPU copy freed the next frame; {Rounds} {Size}² made and destroyed: +{grew} MB");
    }
}
