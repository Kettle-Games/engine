using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>Start and Now in the editor (docs/EditorLook.md round 4): the inspector marks what the game took over, the
/// Start | Now switch edits the running game only, Keep as start, and the game's spawned objects in the hierarchy with
/// Keep.</summary>
static partial class EditorChecks
{
    static Vector3 V3(string json) { Expect.That(Value.ParseJson(json).TryVector3(out var v), json + " isn't a vector"); return v; }

    [Check("editor-start-now", Order = 56)]
    static void StartAndNowShell()
    {
        string dir = Paths.Scratch("editor-start-now");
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
        r.Paused = true;
        k.Run("select Player", Who.Script);
        Run(30);
        Expect.That(Shown("inspector name") && !Shown("inspector start"), "Start and Now the same: no switch");

        // the game walks the player: its position is marked, driven by the Walker, with where it is now
        r.Step(30);
        Run(30);
        Expect.That(Shown("inspector start") && Shown("inspector now"), "Start and Now differ: the Start | Now switch");
        var pos = studio.NowFields.GetValueOrDefault((transform.Id, "localPosition"));
        Expect.That(pos is { ForNow: false } && pos.Driver == "Walker" && pos.Text.StartsWith("now 0, 0, 2", StringComparison.Ordinal),
            $"Position: taken over by the Walker, \"now …\" ({pos?.Driver}, {pos?.Text})");
        Expect.That(!studio.NowFields.ContainsKey((walker.Id, "speed")), "a value the game left alone isn't marked");
        Expect.Equal("[0, 0, 0]", transform.Get("localPosition")?.ToJson(), "the Start stays where it was");

        // Now: the fields show the running values, and an edit goes to the running game only
        int undo = k.History.UndoStack.Count;
        Click("inspector now");
        Expect.That(studio.EditNow, "Now is on");
        // the handles sit on the running object, not its Start; a drag moves it for now
        var handle = At("move xz").Center;
        var startBox = studio.BoxOnScreen(player.Id) ?? throw new CheckFailed("no box for the player");
        Expect.That(!startBox.Contains(handle), $"on Now the handles are on the running player ({handle}), not the Start ({startBox})");
        var xEnd = At("move x").Center;
        d.Frame(rest with { Pointer = xEnd });
        d.Frame(rest with { Pointer = xEnd, Pressed = true, Held = true });
        for (int i = 1; i <= 10; i++) d.Frame(rest with { Pointer = xEnd + new Vector2(6 * i, 0), Held = true });
        d.Frame(rest with { Pointer = xEnd + new Vector2(60, 0), Released = true });
        Run(5);
        var dragged = V3(k.Run("live Player.Transform.localPosition", Who.Check).Text);
        Expect.That(MathF.Abs(dragged.X) > 0.05f && MathF.Abs(dragged.Z - 2) < 0.01f, $"the drag moved the running player along x ({dragged})");
        Expect.Equal("[0, 0, 0]", transform.Get("localPosition")?.ToJson(), "not its Start");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        Click("field Walker.speed");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
        studio.Frame(rest with { Typed = "9" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(30);
        Expect.Equal("9", k.Run("live Player.Walker.speed", Who.Check).Text, "on Now an edit changes the running game");
        Expect.Equal("4", walker.Get("speed")?.ToJson(), "not the Start");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        Expect.That(studio.ForNowCount == 2 && studio.NowFields[(walker.Id, "speed")].ForNow, $"it's counted as a change for now (with the drag: {studio.ForNowCount})");
        Click("inspector start");
        Expect.That(!studio.EditNow && Shown("inspector keep"), "back on Start: Keep as start offered");
        Click("inspector keep");
        Expect.Equal("9", walker.Get("speed")?.ToJson(), "Keep as start: the running values are the Start");
        Expect.That(Vector3.Distance(transform.Get("localPosition").TryVector3(out var kept) ? kept : default, dragged) < 0.02f,
            $"the walked and dragged position too ({kept}, {dragged})");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "as one step");
        Run(30);
        Expect.That(!Shown("inspector start"), "and now they're the same again");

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

        // Restart can be undone: the toast has Back to before, and Ctrl Z right after a restart is the same
        r.Step(20);
        string Where() => k.Run("live Player.Transform.localPosition", Who.Check).Text;
        string ran = Where();
        Click("restart");
        Expect.That(Where() != ran && studio.Toasts.Latest?.StartsWith("Restarted ", StringComparison.Ordinal) == true && Shown("toast action"),
            $"restart: back at the Start, and the toast offers Back to before (\"{studio.Toasts.Latest}\")");
        Click("toast action");
        Expect.Equal(ran, Where(), "Back to before: the run as it was");
        Expect.That(studio.Toasts.Latest?.StartsWith("Back to before the restart", StringComparison.Ordinal) == true, $"and says so (\"{studio.Toasts.Latest}\")");
        Click("restart");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.Z }, c, null); Run(5);
        Expect.Equal(ran, Where(), "Ctrl Z right after a restart goes back to before it");
        studio.Dispose();
        Note.Add("the inspector marks what the game took over (Walker, now 0, 0, 2); Now edits the running game only, counted; Keep as start; spawned objects listed runtime with Keep; Restart's Back to before (toast and Ctrl Z)");
    }
}
