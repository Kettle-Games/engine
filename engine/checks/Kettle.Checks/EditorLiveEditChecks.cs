using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>Running and Live edit in the editor (docs/EditorLook.md, fifth round; it replaced Start and Now): running,
/// the inspector shows the running game, what drives a value under it; Live edit on, edits reach the running game and
/// the scene (your move, not the game's); off, the running game only, and Stop offers to keep them; stopped, edits
/// change the scene; the game's spawned objects in the hierarchy with Keep.</summary>
static partial class EditorChecks
{
    static Vector3 V3(string json) { Expect.That(Value.ParseJson(json).TryVector3(out var v), json + " isn't a vector"); return v; }

    [Check("editor-live-edit", Order = 56)]
    static void LiveEditShell()
    {
        string dir = Paths.Scratch("editor-live-edit");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        var live = new LiveBridge(k, r);
        live.Start();
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus };
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) studio.Frame(rest, c, null); }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        bool Shown(string id) => studio.Find(id) != null;
        void Click(string id) { d.Click(At(id).Center); Run(30); }

        var player = k.Scene.FindPath("Player");
        var transform = player.GetComponent("Transform");
        var walker = player.GetComponent("Walker");
        r.Paused = true;   // running, paused: the checks step it
        k.Run("select Player", Who.Script);
        Run(30);
        Expect.That(studio.Running && studio.LiveEdit && Shown("live edit"), "running: the Live edit switch under the name, on by default");
        Expect.That(!Shown("inspector apply all") && !Shown("restart"), "no Apply, no Restart");

        // the game walks the player: the inspector shows where it is, and what drives it
        r.Step(30);
        Run(30);
        var pos = studio.NowFields.GetValueOrDefault((transform.Id, "localPosition"));
        Expect.That(pos is { ForNow: false } && pos.Driver == "Walker", $"Position: driven by the Walker, written under it ({pos?.Driver})");
        Expect.That(!studio.NowFields.ContainsKey((walker.Id, "speed")), "a value the game left alone isn't marked");
        Expect.Equal("[0, 0, 0]", transform.Get("localPosition")?.ToJson(), "the scene stays where it was");
        var walked = V3(k.Run("live Player.Transform.localPosition", Who.Check).Text);
        void Type(string field, string text)
        {
            Click(field);
            studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
            studio.Frame(rest with { Typed = text }, c, null);
            studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
            Run(30);
        }

        // Live edit on: an edit changes the running game and the scene, in History
        int undo = k.History.UndoStack.Count;
        Type("field Walker.speed", "9");
        Expect.Equal("9", k.Run("live Player.Walker.speed", Who.Check).Text, "Live edit: the running game changes");
        Expect.Equal("9", walker.Get("speed")?.ToJson(), "and the scene keeps it");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "in History");
        // a drag: the running player moves, and the scene keeps your move only (not the Walker's walk)
        var handle = At("move xz").Center;
        var startBox = studio.BoxOnScreen(player.Id) ?? throw new CheckFailed("no box for the player");
        Expect.That(!startBox.Contains(handle), $"running, the handles are on the running player ({handle}), not the scene's ({startBox})");
        var xEnd = At("move x").Center;
        d.Frame(rest with { Pointer = xEnd });
        d.Frame(rest with { Pointer = xEnd, Pressed = true, Held = true });
        for (int i = 1; i <= 10; i++) d.Frame(rest with { Pointer = xEnd + new Vector2(6 * i, 0), Held = true });
        d.Frame(rest with { Pointer = xEnd + new Vector2(60, 0), Released = true });
        Run(5);
        var dragged = V3(k.Run("live Player.Transform.localPosition", Who.Check).Text);
        var keptMove = V3(transform.Get("localPosition").ToJson());
        Expect.That(MathF.Abs(dragged.X) > 0.05f && MathF.Abs(dragged.Z - walked.Z) < 0.01f, $"the drag moved the running player along x ({dragged})");
        Expect.That(MathF.Abs(keptMove.X - dragged.X) < 0.02f && MathF.Abs(keptMove.Z) < 0.01f,
            $"the scene keeps the move from where it starts, not the walk ({keptMove})");

        // Live edit off: edits last until Stop, and Stop offers to keep them
        Click("live edit");
        Expect.That(!studio.LiveEdit, "Live edit off");
        undo = k.History.UndoStack.Count;
        Type("field Walker.speed", "3");
        Expect.Equal("3", k.Run("live Player.Walker.speed", Who.Check).Text, "off: the running game changes");
        Expect.Equal("9", walker.Get("speed")?.ToJson(), "the scene doesn't");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        studio.PlayStop();
        Run(5);
        Expect.That(!studio.Running && studio.Toasts.Latest == "1 change from this run wasn't kept" && Shown("toast action"),
            $"Stop: the toast offers to keep it (\"{studio.Toasts.Latest}\")");
        Expect.Equal("9", k.Run("live Player.Walker.speed", Who.Check).Text, "stopped: back as the scene has it");
        Click("toast action");
        Expect.Equal("3", walker.Get("speed")?.ToJson(), "Keep them: the run's change is in the scene");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "as one step");
        Expect.That(!Shown("live edit"), "stopped: no Live edit switch (edits change the scene)");
        Type("field Walker.speed", "5");
        Expect.Equal("5", walker.Get("speed")?.ToJson(), "stopped, an edit changes the scene");
        Expect.Equal("5", k.Run("live Player.Walker.speed", Who.Check).Text, "and the scene held at its start follows");
        studio.LiveEdit = true;
        studio.PlayStop();
        r.Paused = true;
        Run(5);

        // the game's spawned objects in the hierarchy, marked runtime, with Keep
        k.Run("add Camera Spawner", Who.Script);
        r.Step(1);
        k.Run("select none", Who.Script);
        studio.Frame(rest with { Down = ViewKeys.H, Hit = ViewKeys.H }, c, null);
        r.Step(15);
        Run(30);
        Expect.That(Shown("runtime Camera/Spark") && Shown("keep Camera/Spark"), "Camera/Spark is listed as runtime, with Keep");
        Click("keep Camera/Spark");
        Expect.That(k.Scene.FindPath("Camera/Spark") != null, "Keep makes it a scene object");
        r.Step(15);
        Run(30);
        Expect.That(!Shown("runtime Camera/Spark") && Shown("hierarchy Camera/Spark"), "listed with the scene's objects now");

        studio.Dispose();
        Note.Add("running: Live edit on reaches the running game and the scene (a drag keeps your move, not the walk); off lasts until Stop, whose toast keeps them; what drives a value (Walker); stopped edits the scene; spawned objects listed runtime with Keep");
    }
}
