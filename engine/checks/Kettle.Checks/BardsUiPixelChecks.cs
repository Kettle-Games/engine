using Kettle.Pipeline;
using StbImageSharp;

namespace Kettle.Checks;

/// <summary>Bards' UI must look the same while the UI systems merge (docs/UI.md, goal 11): the built player
/// (deterministic, no network) draws the title, the HUD, the map (M), the journal (J) and the settings (Esc), and each
/// picture is compared with the one recorded before the merge began, pixel for pixel (a channel may be off by 2, and a
/// pixel may match one beside it: the world behind the UI comes out a fraction of a pixel apart run to run). The first run (or
/// KETTLE_UI_BASELINE=record) records them, in the checks' cache: Bards' pictures never go in the repository.</summary>
static class BardsUiPixelChecks
{
    static readonly (string name, int frame)[] Screens =
    [
        ("title", 70), ("hud", 450), ("map", 540), ("journal", 660), ("settings", 780),
    ];

    [Check("bards-ui-pixels", Order = 53, Slow = true)]
    static void Pixels()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string output = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-build", Targets.HostOs);   // shared with bards-pad
        string exe = Builder.Build(Kettle.Project.Load(root), Targets.HostOs, output).Player;
        Expect.That(File.Exists(exe), "Bards built: " + exe);

        string dir = Paths.Scratch("bards-ui-pixels");
        string first = Draw(exe, dir);
        string baseline = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-ui-pixels-baseline");
        bool record = Environment.GetEnvironmentVariable("KETTLE_UI_BASELINE") == "record" || !Directory.Exists(baseline);
        if (record)
        {
            Directory.CreateDirectory(baseline);
            foreach (var (name, _) in Screens) File.Copy(Path.Combine(dir, name + ".png"), Path.Combine(baseline, name + ".png"), true);
            Note.Add($"recorded {Screens.Length} screens as the baseline ({baseline})");
            return;
        }
        var (worst, said) = Compare(dir, baseline, first);
        string again = "";
        if (worst > 0)
        {
            // a second run decides (the world behind the UI isn't always drawn alike)
            string firstSaid = string.Join(", ", said);
            string log = Draw(exe, dir);
            (worst, said) = Compare(dir, baseline, log);
            again = $"; a first run differed ({firstSaid}), the second didn't";
        }
        Expect.That(worst == 0, $"Bards' UI changed (differing pixels: {string.Join(", ", said)}; diffs in {dir})");
        Note.Add($"title, HUD, map, journal and settings: 0 pixels differ from the baseline ({string.Join(", ", said)}){again}");
    }

    static (int worst, List<string> said) Compare(string dir, string baseline, string log)
    {
        var said = new List<string>();
        int worst = 0;
        foreach (var (name, _) in Screens)
        {
            string now = Path.Combine(dir, name + ".png"), then = Path.Combine(baseline, name + ".png");
            Expect.That(File.Exists(now), $"{name} drawn\n" + Tail(log));
            if (!File.Exists(then)) { said.Add(name + ": no baseline"); continue; }
            int diff = Differ(then, now, Path.Combine(dir, name + "-diff.png"));
            worst = Math.Max(worst, diff);
            said.Add($"{name} {diff}");
        }
        return (worst, said);
    }

    /// <summary>One run of the built player drawing the screens into <paramref name="dir"/>; its log.</summary>
    static string Draw(string exe, string dir)
    {
        var session = new List<string>
        {
            "--headless", "--deterministic", "--shot-only", "--player", "PlayerController", "--frames", "800",
            // the title, then the d-pad's focus on Play Offline and A
            "--pad", "down@80-83", "--pad", "south@120-123",
            // in the world: M opens the map and closes it, J the journal, Esc the settings
            "--hold", "m@480-483", "--hold", "m@560-563", "--hold", "j@600-603", "--hold", "j@680-683", "--hold", "esc@720-723",
        };
        foreach (var (name, frame) in Screens) { session.Add("--snap"); session.Add($"{Path.Combine(dir, name)}.png@{frame}"); }
        using var run = NetChecks.Start(exe, dir, "ui", null, session.ToArray());
        Expect.That(run.Wait(900), "the run finished\n" + Tail(run.Text));
        Expect.Equal(0, run.Code, "exit code\n" + Tail(run.Text));

        return run.Text;
    }

    /// <summary>Pixels of the new picture that match nothing within one pixel of them in the baseline (±2 a channel); a
    /// picture of where, in red, if any do.</summary>
    static int Differ(string a, string b, string diffPath)
    {
        var x = ImageResult.FromMemory(File.ReadAllBytes(a), ColorComponents.RedGreenBlueAlpha);
        var y = ImageResult.FromMemory(File.ReadAllBytes(b), ColorComponents.RedGreenBlueAlpha);
        if (x.Width != y.Width || x.Height != y.Height) return x.Width * x.Height;
        int n = 0, w = x.Width, h = x.Height;
        var d = new byte[x.Data.Length];
        byte[] xa = x.Data, yc = y.Data;
        // a pixel differs if nothing within one pixel of it in the baseline is the same (±2 a channel): the world behind
        // the UI comes out a fraction of a pixel apart from run to run (thin lines along grass blades and a horse), while
        // a change to the UI (a colour, a shape, text) changes whole areas
        bool Near(int i, int j) => Math.Abs(xa[j] - yc[i]) <= 2 && Math.Abs(xa[j + 1] - yc[i + 1]) <= 2 && Math.Abs(xa[j + 2] - yc[i + 2]) <= 2;
        for (int py = 0; py < h; py++)
            for (int px = 0; px < w; px++)
            {
                int i = (py * w + px) * 4;
                bool same = Near(i, i);
                for (int dy = -1; dy <= 1 && !same; dy++)
                    for (int dx = -1; dx <= 1 && !same; dx++)
                    {
                        int qx = px + dx, qy = py + dy;
                        if ((uint)qx < (uint)w && (uint)qy < (uint)h) same = Near(i, (qy * w + qx) * 4);
                    }
                if (!same) n++;
                d[i] = same ? (byte)(yc[i] / 3) : (byte)255; d[i + 1] = same ? (byte)(yc[i + 1] / 3) : (byte)0;
                d[i + 2] = same ? (byte)(yc[i + 2] / 3) : (byte)0; d[i + 3] = 255;
            }
        if (n > 0) Kettle.Platform.GpuDevice.WritePng(diffPath, d, x.Width, x.Height);
        return n;
    }

    static string Tail(string text) => string.Join('\n', text.Split('\n').TakeLast(25));
}
