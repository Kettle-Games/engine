using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Template;

namespace Kettle.Checks;

/// <summary>shells/Template, the shell an agent copies (docs/Shells.md): its buttons are command lines (Play, Undo, Redo, Checkpoint: no Save), a click in the
/// view selects, the feed shows changes whoever made them, and a frame at rest allocates nothing. (It also runs in
/// scene-camera and editor-big-scene beside Level and Studio, and shell-contract reads it.)</summary>
static partial class EditorChecks
{
    [Check("shell-template", Order = 56)]
    static void TemplateShellWorks()
    {
        using var rig = new Rig("shell-template");
        var k = rig.K;
        var c = CanvasAt(1, out _);
        var shell = new TemplateShell(k);
        var d = new Driver(shell, c);
        var rest = new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f };
        void Run(int n) { for (int i = 0; i < n; i++) d.Frame(rest); }
        Run(5);
        foreach (var label in new[] { k.Live?.Running == true ? "Stop" : "Play", "Undo", "Redo", "Checkpoint" })
            Expect.That(shell.Find(label) != null, $"the pill has {label}");
        try
        {
            foreach (var theme in ThemeData.BuiltIn)
            {
                Theme.Use(ThemeData.Load(theme));
                Run(2);
                Fits(c, "the template shell in " + theme);
            }
        }
        finally { Theme.Use(ThemeData.Load("frost")); }
        Expect.Equal("Nothing selected", shell.SelectedText, "nothing selected at first");

        // the feed: a change made elsewhere (a script here; an agent or a peer the same) shows
        var oak = k.Scene.FindPath("World/Oak");
        Expect.That(k.Run("set World/Oak.Transform.localPosition [4, 0, 2]", Who.Script).Ok, "a script moves Oak");
        Run(2);
        Expect.That(shell.Newest?.StartsWith("Oak", StringComparison.Ordinal) == true, $"the feed shows it (\"{shell.Newest}\")");

        // a click on Oak in the view selects it, as a command line
        var at = shell.ScreenOf(new Vector3(4, 0, 2)) ?? throw new CheckFailed("Oak is off screen");
        d.Click(at);
        Run(2);
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == oak.Id, "a click selects Oak");
        Expect.That(shell.Commands.Sent.Contains("select World/Oak"), "as \"select World/Oak\": " + string.Join(" | ", shell.Commands.Sent));
        Expect.Equal("Oak", shell.SelectedText, "the selection's name");
        d.Tap(ViewKeys.None);   // let the pointer go
        d.Frame(rest with { Keys = ShellKeys.Escape });
        Run(2);
        Expect.That(k.Selection.Selected.Count == 0 && shell.Commands.Sent[^1] == "select none", "Escape lets it go");

        // Undo is "undo": the move goes back; the camera never sends anything
        int sent = shell.Commands.Sent.Count;
        d.Drag(60, 20, 'r');
        Expect.Equal(sent, shell.Commands.Sent.Count, "looking around sends nothing");
        d.Click(shell.Find("Undo")!.Value.Center);
        Run(2);
        Expect.That(shell.Commands.Sent[^1] == "undo" && Placement.LocalPosition(oak) != new Vector3(4, 0, 2), "Undo takes the move back");

        // Checkpoint names this point in the history (there's no Save: edits are kept as they're made)
        int points = k.History.Checkpoints.Count;
        d.Click(shell.Find("Checkpoint")!.Value.Center);
        Run(2);
        Expect.That(k.History.Checkpoints.Count == points + 1 && shell.Commands.Sent[^1] == $"checkpoint \"Checkpoint {points + 1}\"",
                    "Checkpoint names a point to come back to: " + shell.Commands.Sent[^1]);

        // at rest it allocates nothing
        Run(30);
        AllocProbe.Reset();
        long bytes = 0;
        for (int i = 0; i < 120; i++) { AllocProbe.Start(); d.Frame(rest); bytes += AllocProbe.Stop(); }
        Expect.Equal(0L, bytes, "a frame at rest allocates nothing; " + AllocProbe.Describe());
        shell.Dispose();
        Note.Add($"{shell.Commands.Sent.Count} commands sent: {string.Join(" | ", shell.Commands.Sent)}");
    }
}
