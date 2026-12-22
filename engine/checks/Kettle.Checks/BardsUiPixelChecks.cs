using Kettle.Pipeline;
using StbImageSharp;

namespace Kettle.Checks;

/// <summary>Bards' UI must look the same while the UI systems merge (docs/UI.md, goal 11): the built player
/// (deterministic, no network) draws the title, the HUD, the map (M), the journal (J) and the settings (Esc), and each
/// picture is compared with the one recorded before the merge began, pixel for pixel (a channel may be off by 2: the
/// software GPU's rounding in the world behind, seen run to run). The first run (or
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

        string baseline = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-ui-pixels-baseline");
        bool record = Environment.GetEnvironmentVariable("KETTLE_UI_BASELINE") == "record" || !Directory.Exists(baseline);
        if (record)
        {
            Directory.CreateDirectory(baseline);
            foreach (var (name, _) in Screens) File.Copy(Path.Combine(dir, name + ".png"), Path.Combine(baseline, name + ".png"), true);
            Note.Add($"recorded {Screens.Length} screens as the baseline ({baseline})");
            return;
        }
        var said = new List<string>();
        int worst = 0;
        foreach (var (name, _) in Screens)
        {
            string now = Path.Combine(dir, name + ".png"), then = Path.Combine(baseline, name + ".png");
            Expect.That(File.Exists(now), $"{name} drawn\n" + Tail(run.Text));
            if (!File.Exists(then)) { said.Add(name + ": no baseline"); continue; }
            int diff = Differ(then, now, Path.Combine(dir, name + "-diff.png"));
            worst = Math.Max(worst, diff);
            said.Add($"{name} {diff}");
        }
        Expect.That(worst == 0, $"Bards' UI changed (differing pixels: {string.Join(", ", said)}; diffs in {dir})");
        Note.Add($"title, HUD, map, journal and settings: 0 pixels differ from the baseline ({string.Join(", ", said)})");
    }

    /// <summary>Pixels that differ between two pictures by more than 2 in a channel; a picture of where, in red, if any do.</summary>
    static int Differ(string a, string b, string diffPath)
    {
        var x = ImageResult.FromMemory(File.ReadAllBytes(a), ColorComponents.RedGreenBlueAlpha);
        var y = ImageResult.FromMemory(File.ReadAllBytes(b), ColorComponents.RedGreenBlueAlpha);
        if (x.Width != y.Width || x.Height != y.Height) return x.Width * x.Height;
        int n = 0;
        var d = new byte[x.Data.Length];
        for (int i = 0; i < x.Data.Length; i += 4)
        {
            // ±2 a channel is the software GPU's rounding in the 3D world behind the UI (seen run to run); a UI change is more
            bool same = Math.Abs(x.Data[i] - y.Data[i]) <= 2 && Math.Abs(x.Data[i + 1] - y.Data[i + 1]) <= 2 && Math.Abs(x.Data[i + 2] - y.Data[i + 2]) <= 2;
            if (!same) n++;
            d[i] = same ? (byte)(y.Data[i] / 3) : (byte)255; d[i + 1] = same ? (byte)(y.Data[i + 1] / 3) : (byte)0;
            d[i + 2] = same ? (byte)(y.Data[i + 2] / 3) : (byte)0; d[i + 3] = 255;
        }
        if (n > 0) Kettle.Platform.GpuDevice.WritePng(diffPath, d, x.Width, x.Height);
        return n;
    }

    static string Tail(string text) => string.Join('\n', text.Split('\n').TakeLast(25));
}
