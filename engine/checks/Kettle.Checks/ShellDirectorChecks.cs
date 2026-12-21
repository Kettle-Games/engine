using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Director;

namespace Kettle.Checks;

/// <summary>shells/Director, a phone-sized remote made from the Template (docs/Shells.md): Play and Stop are command
/// lines, a finger drag orbits, camera spots are kept and gone back to, capture goes to the host's line (or is refused
/// by the kernel, and says so), the feed shows changes with who made them, and a frame at rest allocates nothing.
/// It also runs in scene-camera and editor-big-scene, and shell-contract reads it.</summary>
static partial class EditorChecks
{
    [Check("shell-director", Order = 57)]
    static void DirectorShellWorks()
    {
        using var rig = new Rig("shell-director");
        var k = rig.K;
        var font = Theme.BakeFont(1);
        var c = new Kettle.UI.UiCanvas(font, 1) { RecordOverflows = true };
        c.Begin(390, 844);   // a phone held upright
        var shell = new DirectorShell(k);
        var d = new Driver(shell, c);
        var rest = new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f };
        void Run(int n) { for (int i = 0; i < n; i++) d.Frame(rest); }
        Run(5);
        foreach (var label in new[] { k.Live?.Running == true ? "Stop" : "Play", "view mode", "closer", "further", "Spot 1", "Spot 2", "Spot 3", "Keep", "Record clip", "Screenshot" })
            Expect.That(shell.Find(label) is { } r && r.X >= 0 && r.Right <= 390 && r.Y >= 0 && r.Bottom <= 844, $"{label} is on the phone's screen");
        Expect.That(shell.Find("Save") == null, "no Save: Kettle has no Save step");
        try
        {
            foreach (var theme in ThemeData.BuiltIn)
            {
                Theme.Use(ThemeData.Load(theme));
                Run(2);
                Fits(c, "the director shell in " + theme);
            }
        }
        finally { Theme.Use(ThemeData.Load("frost")); }

        // the feed: a script's change shows, with who made it
        Expect.That(k.Run("set World/Oak.Transform.localPosition [4, 0, 2]", Who.Script).Ok, "a script moves Oak");
        Run(2);
        Expect.That(shell.Newest?.StartsWith("Script · Oak", StringComparison.Ordinal) == true, $"the feed shows it and who (\"{shell.Newest}\")");

        // one finger dragged across the view orbits; it sends nothing and selects nothing
        int sent = shell.Commands.Sent.Count;
        float yaw = shell.Camera.Yaw;
        d.Drag(-80, 0, 'l');
        Expect.That(Near(shell.Camera.Yaw, yaw + 20), $"a finger drag orbits (yaw {yaw} → {shell.Camera.Yaw})");
        Expect.Equal(sent, shell.Commands.Sent.Count, "orbiting sends nothing");

        // spots: Keep then Spot 3 keeps this view; Spot 1 goes back to the start; Spot 3 returns here
        float here = shell.Camera.Yaw;
        d.Click(shell.Find("Keep")!.Value.Center);
        d.Click(shell.Find("Spot 3")!.Value.Center);
        d.Click(shell.Find("Spot 1")!.Value.Center);
        Expect.That(Near(shell.Camera.Yaw, 30), $"Spot 1 is the start ({shell.Camera.Yaw})");
        d.Click(shell.Find("Spot 3")!.Value.Center);
        Expect.That(Near(shell.Camera.Yaw, here), $"Spot 3 is the view kept ({shell.Camera.Yaw}, kept {here})");
        Expect.Equal(sent, shell.Commands.Sent.Count, "spots are the shell's own: no commands");

        // capture without a host: the kernel has no capture command, so it's refused and the shell says so
        d.Click(shell.Find("Record clip")!.Value.Center);
        Expect.That(!shell.Recording && shell.CaptureText.StartsWith("Not offered", StringComparison.Ordinal), $"no view here: the kernel refuses capture ({shell.CaptureText})");
        // with a host's view: the kernel's capture and shot commands reach it, a clip starts and stops, a screenshot is taken
        var views = new FakeViews();
        var asked = views.Asked;
        k.Views = views;
        d.Click(shell.Find("Record clip")!.Value.Center);
        Expect.That(shell.Recording && shell.Find("Stop clip") != null, "Record clip starts a clip");
        d.Click(shell.Find("Screenshot")!.Value.Center);
        d.Click(shell.Find("Stop clip")!.Value.Center);
        Expect.That(!shell.Recording, "Stop clip stops it");
        Expect.That(asked.Count == 3 && asked[0].StartsWith("capture ", StringComparison.Ordinal) && asked[0].EndsWith("director-1.y4m", StringComparison.Ordinal)
                    && asked[1].StartsWith("shot ", StringComparison.Ordinal) && asked[1].EndsWith("director-1.png", StringComparison.Ordinal) && asked[2] == "stop",
            "the view was asked: " + string.Join(" | ", asked));
        k.Views = null;

        // Play and Stop are command lines
        if (k.Live?.Running == true) { d.Click(shell.Find("Stop")!.Value.Center); Run(2); Expect.That(shell.Commands.Sent[^1] == "stop" && k.Live?.Running != true, "Stop sends \"stop\""); }
        d.Click(shell.Find("Play")!.Value.Center);
        Run(2);
        Expect.That(shell.Commands.Sent.Contains("play") && k.Live?.Running == true, "Play sends \"play\" and the game runs");
        d.Click(shell.Find("Stop")!.Value.Center);
        Run(2);
        Expect.That(shell.Commands.Sent[^1] == "stop" && k.Live?.Running != true, "Stop sends \"stop\"");

        // at rest it allocates nothing (after 120 frames' warm-up: a first-use growth seen once in a full run, not
        // reproduced; the failure says which frames allocated and whether the feed changed)
        Run(120);
        AllocProbe.Reset();
        long bytes = 0;
        var which = new long[120];
        string newestBefore = shell.Newest;
        for (int i = 0; i < 120; i++) { AllocProbe.Start(); d.Frame(rest); bytes += which[i] = AllocProbe.Stop(); }
        Expect.Equal(0L, bytes, "a frame at rest allocates nothing; " + AllocProbe.Describe()
            + "; frames that did (frame:bytes) " + string.Join(" ", which.Select((b, i) => (b, i)).Where(x => x.b > 0).Select(x => $"{x.i}:{x.b}"))
            + $"; feed {(shell.Newest == newestBefore ? "unchanged" : $"changed: \"{newestBefore}\" → \"{shell.Newest}\"")}; theme {Theme.Current.Name}");
        shell.Dispose();
        Note.Add($"{shell.Commands.Sent.Count} commands sent: {string.Join(" | ", shell.Commands.Sent)}");
    }

    /// <summary>A view that keeps what it was asked (no picture).</summary>
    sealed class FakeViews : IViews
    {
        public readonly List<string> Asked = new();
        public string Shot(string path) { Asked.Add("shot " + path.Replace('\\', '/')); return path; }
        public string StartCapture(string path) { Asked.Add("capture " + path.Replace('\\', '/')); return path; }
        public string StopCapture() { Asked.Add("stop"); return "12 frames written"; }
        public string Mark(string label) { Asked.Add("mark " + label); return label; }
    }

    /// <summary>In the real editor, Director's Record clip, Stop clip and Screenshot run as the host's lines
    /// (the kernel's <c>capture</c> and <c>shot</c>, the editor's view): a clip and a PNG land in the project's build/captures
    /// and build/shots, the shot with the shell's UI whole (taken after its frame).</summary>
    [Check("editor-shell-capture", Slow = true, Order = 58)]
    static void EditorShellCapture()
    {
        string root = Paths.Scratch("editor-shell-capture");
        string project = Path.Combine(root, "Garden");
        var (nc, nt) = MeadowChecks.Kettle("new", project);
        Expect.Equal(0, nc, "kettle new\n" + nt);
        string script = Path.Combine(root, "capture.kcmd");
        File.WriteAllText(script, "shell director\nframes 3\nclick Record clip\nframes 20\nclick Stop clip\nclick Screenshot\nframes 2\n");
        var psi = new System.Diagnostics.ProcessStartInfo("dotnet") { RedirectStandardOutput = true, RedirectStandardError = true };
        foreach (var a in new[] { MeadowChecks.EditorPath(), "--project", project, "--headless", "--size", "390x844", "--script", script, "--out", Path.Combine(root, "out") })
            psi.ArgumentList.Add(a);
        psi.Environment["KETTLE_EDITOR_SETTINGS"] = Path.Combine(root, "home", "editor.json");
        using var p = System.Diagnostics.Process.Start(psi)!;
        var err = p.StandardError.ReadToEndAsync();
        string o = p.StandardOutput.ReadToEnd() + err.Result;
        p.WaitForExit();
        Expect.Equal(0, p.ExitCode, "the editor ran the script\n" + o);
        string captures = Path.Combine(project, "build", "captures");
        string clip = Path.Combine(captures, "director-1.y4m"), shot = Path.Combine(project, "build", "shots", "director-1.png");
        Expect.That(File.Exists(clip) && new FileInfo(clip).Length > 100_000, "Record clip wrote a clip\n" + o);
        Expect.That(File.Exists(shot) && new FileInfo(shot).Length > 10_000, "Screenshot wrote a picture\n" + o);
        Expect.That(!o.Contains("refused"), "nothing was refused\n" + o);
        Note.Add($"clip {new FileInfo(clip).Length / 1024} KB, shot {new FileInfo(shot).Length / 1024} KB");
    }

    /// <summary>In a shared session Director's feed names who made a change ("Mira · …"), not just "Peer", and your own
    /// are "You": the session's <see cref="SessionClient.MadeBy"/>, asked on the frame after the change.</summary>
    [Check("shell-director-names", Order = 58)]
    static void DirectorNames()
    {
        using var room = new SessionChecks.Room("shell-director-names");
        var me = room.Join("Andrew", Role.Editor);
        var mira = room.Join("Mira", Role.Editor);
        var shell = new DirectorShell(me.Kernel);
        var c = CanvasFor(shell);
        var rest = new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) { room.Settle(); shell.Frame(rest, c, null); } }
        Run(5);
        Expect.That(mira.Run("set World/Oak.Transform.localPosition [3, 0, 1]", Who.Mouse).Ok, "Mira moves Oak");
        Run(5);
        Expect.That(shell.Newest?.StartsWith("Mira · ", StringComparison.Ordinal) == true, $"Director names her (\"{shell.Newest}\")");
        Expect.That(me.Run("set World/Oak.Transform.localPosition [2, 0, 1]", Who.Mouse).Ok, "I move Oak");
        Run(5);
        Expect.That(shell.Newest?.StartsWith("You · ", StringComparison.Ordinal) == true, $"and mine are mine (\"{shell.Newest}\")");
        shell.Dispose();
        Note.Add("feed lines name the session's people: " + shell.Newest);
    }
}
