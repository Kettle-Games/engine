using System.Text.Json;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Checks;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>Milestone 6: the UI canvas and the level shell driven by scripted clicks in the real program.</summary>
static class ShellChecks
{
    [Check("ui-canvas", Order = 50)]
    static void Canvas()
    {
        var font = UiFont.LoadSystem(sprites: Kettle.Shells.Icons.Sprites);
        var c = new UiCanvas(font);
        void Draw()
        {
            c.Begin(800, 600);
            c.Fill(new Rect(0, 0, 100, 40), Color.white);
            c.Outline(new Rect(10, 10, 50, 50), Color.black, 2);
            c.Clip(new Rect(100, 100, 200, 200));
            c.Line(new(0, 0), new(300, 300), Color.white, 2);
            c.Text(110, 110, "Place a Pine", Color.white);
            c.NoClip();
        }
        Draw();
        Expect.Equal(3, c.Batches.Length, "three clip runs (whole, clipped, whole)");
        int quads = 1 + 4 + 1 + (font != null ? "PlaceaPine".Length : 0);
        Expect.Equal(quads, c.Quads, "one quad per fill, four per outline, one per line, one per visible glyph");
        if (font != null)
        {
            Expect.That(c.Measure("Pine") > 15 && c.Measure("Pine") < 60, "Pine measures like a word: " + c.Measure("Pine"));
            Expect.That(c.Measure("WWW") > c.Measure("iii"), "widths follow the glyphs");
        }
        for (int i = 0; i < 10; i++) Draw();
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) Draw();
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        Expect.Equal(0L, bytes, "a steady canvas allocates nothing");
        Note.Add(font != null ? $"font {Path.GetFileName(font.Path)}" : "no system font: text skipped");
    }

    [Check("level-shell", Slow = true, Order = 51)]
    static void Level()
    {
        string dir = Paths.Scratch("level");
        KernelChecks.CopyMeadow(dir);
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", dir, "--script", "checks/level.kcmd", "--size", "1280x720");
        Expect.Equal(0, code, "kettle --headless --script checks/level.kcmd\n" + text);
        string outDir = Path.Combine(dir, "build", "script", "level");

        // switching shells changes nothing
        string before = File.ReadAllText(Path.Combine(outDir, "before-switch.json"));
        Expect.Equal(before, File.ReadAllText(Path.Combine(outDir, "no-shell.json")), "dropping the shell changed the kernel or the game");
        Expect.Equal(before, File.ReadAllText(Path.Combine(outDir, "after-switch.json")), "a new level shell changed the kernel or the game");

        // every change in the timeline came from the mouse, i.e. through the shell's command lines
        using var doc = JsonDocument.Parse(before);
        var entries = doc.RootElement.GetProperty("history").EnumerateArray().Select(e => e.GetString()).ToList();
        Expect.That(entries.Count >= 9, $"the clicks made {entries.Count} timeline entries");
        foreach (var e in entries) Expect.That(e.Contains(" mouse:"), "a change that didn't come from a click: " + e);

        // the shell's command lines alone, replayed on a fresh copy, make the same saved scene
        string[] sent = File.ReadAllLines(Path.Combine(outDir, "shell-commands.kcmd"));
        Expect.That(sent.Any(l => l.StartsWith("place ")) && sent.Any(l => l.StartsWith("play from")) && sent.Contains("undo"), "the clicks placed, played from here and undid");
        string replayDir = Paths.Scratch("level-replay");
        KernelChecks.CopyMeadow(replayDir);
        using (var k = Kernel.Kernel.Open(replayDir))
        {
            var live = new LiveBridge(k, new Runtime { Deterministic = true });
            live.Start();
            foreach (var line in sent)
            {
                var a = k.Run(line, Who.Check);
                Expect.That(a.Ok, $"replay `{line}`: {a.Text}");
            }
            k.Save();
        }
        const string scene = "scenes/meadow.scene.json";
        Expect.Equal(Ids(File.ReadAllText(Path.Combine(replayDir, scene))), Ids(File.ReadAllText(Path.Combine(dir, scene))),
            "the clicks' saved scene = their command lines replayed");

        // the pictures: the panels are drawn over a top-down view of the ground
        var img = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(Path.Combine(outDir, "2-placed.png")), StbImageSharp.ColorComponents.RedGreenBlue);
        (int r, int g, int b) Px(int x, int y) { int i = (y * img.Width + x) * 3; return (img.Data[i], img.Data[i + 1], img.Data[i + 2]); }
        var panel = Px(100, 600);
        var ground = Px(900, 600);
        Expect.That(ground.g > ground.r && ground.g > ground.b && ground.g > 120, $"the view shows the ground, got {ground}");
        // the palette is a panel over the picture: solid and dark (Dark), or a dark glass tint over the world (Frost)
        static float Luma((int r, int g, int b) p) => 0.2126f * p.r + 0.7152f * p.g + 0.0722f * p.b;
        Expect.That(Luma(panel) < Luma(ground) * 0.75f, $"the palette panel darkens what's under it, got {panel} against the ground's {ground}");
        Note.Add($"{sent.Length} command lines from clicks, {entries.Count} timeline entries, all from the mouse; shell switch changed nothing");
    }

    static string Ids(string text)
    {
        var map = new Dictionary<string, int>();
        return System.Text.RegularExpressions.Regex.Replace(text, "\"[0-9a-f]{16}\"", m => map.TryGetValue(m.Value, out int i) ? $"\"id{i}\"" : $"\"id{map[m.Value] = map.Count}\"");
    }
}
