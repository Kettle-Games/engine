namespace Kettle.Checks;

/// <summary>Bards' Overworld stopped looks as it does at the first frame of Play (PLAN.md E1): the editor opened on the
/// converted Overworld, stopped (only engine components and Bards' [ExecuteAlways] scripts awake: its rigs, trees,
/// grass, sky and fog), pictured from two views, then played and pictured again a few frames in.</summary>
static class BardsStoppedChecks
{
    [Check("bards-stopped-look", Order = 64, Slow = true)]
    static void StoppedLooksLikePlay()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string dir = Paths.Scratch("bards-stopped");
        string script = Path.Combine(dir, "stopped.kcmd");
        // two views: the castle town, and the caravan and horse beside the spawn (the player isn't there until Play)
        File.WriteAllText(script, """
            shell level
            open scenes/Overworld.scene.json
            frames 2
            stop
            look at 40 45 -40 90 30 25
            frames 3
            shot town-stopped.png
            look at 158 41 -238 16 150 18
            frames 2
            shot spawn-stopped.png
            play
            look at 40 45 -40 90 30 25
            frames 3
            shot town-running.png
            look at 158 41 -238 16 150 18
            frames 2
            shot spawn-running.png
            """);
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", root, "--script", script, "--out", dir);
        Expect.Equal(0, code, "kettle --script stopped.kcmd\n" + text);
        Expect.That(text.Contains("stopped: ") && text.Contains("playing "), "it stopped and played:\n" + text);
        foreach (var view in new[] { "town", "spawn" })
        {
            var a = Texture2D.Decode(File.ReadAllBytes(Path.Combine(dir, view + "-stopped.png")), view);
            var b = Texture2D.Decode(File.ReadAllBytes(Path.Combine(dir, view + "-running.png")), view);
            Expect.Equal((a.width, a.height), (b.width, b.height), "the pictures' size");
            // the 3D view between the level shell's panels (1280×720: tools on the left, inspector on the right)
            var pa = a.GetPixels32(); var pb = b.GetPixels32();
            int x0 = a.width * 215 / 1280, x1 = a.width * 955 / 1280, y0 = a.height * 45 / 720, y1 = a.height * 655 / 720;
            int differ = 0, all = 0;
            double sum = 0;
            for (int y = y0; y < y1; y++)
                for (int x = x0; x < x1; x++)
                {
                    var p = pa[y * a.width + x]; var q = pb[y * a.width + x];
                    int d = Math.Max(Math.Abs(p.r - q.r), Math.Max(Math.Abs(p.g - q.g), Math.Abs(p.b - q.b)));
                    if (d > 16) differ++;
                    sum += d;
                    all++;
                }
            double share = (double)differ / all, mean = sum / all;
            // TAA's jitter alone moves thin grass and leaf edges from one frame to the next (about 1.3 % of the spawn
            // view, mean 1.1, stopped two frames apart); something missing (the caravan, the grass, the trees) is far more
            Expect.That(share < 0.04 && mean < 3, $"{view}: stopped looks as the first frames of Play do ({share:P2} of the view differs by more than 16, mean {mean:0.00})");
            Note.Add($"{view}: {share:P2} differs");
        }
        Note.Add("the Overworld stopped (rigs, trees, grass, sky from [ExecuteAlways] scripts) looks as it does a few frames into Play");
    }
}
