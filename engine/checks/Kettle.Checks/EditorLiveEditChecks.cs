using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>Running and Live edit in the editor (docs/EditorLook.md, fifth round; it replaced Start and Now): running,
/// the inspector shows the running game, what drives a value under it; the Live switch in the session corner (Ctrl L);
/// on, edits reach the running game and
/// the scene (your move, not the game's); off, the running game only (assets too), and Stop offers to keep them; stopped, edits
/// change the scene; the game's spawned objects in the hierarchy with Keep.</summary>
static partial class EditorChecks
{
    static Vector3 V3(string json) { Expect.That(Value.ParseJson(json).TryVector3(out var v), json + " isn't a vector"); return v; }

    [Check("editor-live-edit", Order = 56)]
    static void LiveEditShell()
    {
        string dir = Paths.Scratch("editor-live-edit");
        KernelChecks.CopyMeadow(dir);
        string noon = Path.Combine(dir, "prefabs", "Noon.asset");
        File.WriteAllText(noon, "{ \"kettle\": \"asset\", \"type\": \"NowProfile\", \"fields\": { \"fogEnd\": 900 } }\n");
        string Fog() => Value.ParseJson(File.ReadAllText(noon)).Get("fields").Get("fogEnd").ToJson();
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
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
        var pauseAt = At("pause"); var stopAt = At("stop"); var liveAt = At("live edit"); var runAt = At("run");
        Expect.That(studio.Running && studio.LiveEdit && pauseAt.Right == stopAt.X && stopAt.Right == liveAt.X && runAt.Right == liveAt.Right
                    && !Shown("run menu") && !Shown("tooltip"),
            $"running: one run control, Pause | Stop with the time | Live edit (on by default), no menu ({pauseAt}, {stopAt}, {liveAt})");
        d.Frame(rest with { Pointer = liveAt.Center });
        d.Frame(rest with { Pointer = liveAt.Center });
        Expect.That(studio.Chrome.TipShown == "Live edit on · your changes are kept" && At("tooltip").Y > liveAt.Bottom,
            $"hovering Live edit says what it does and its key, under it (\"{studio.Chrome.TipShown}\")");
        d.Frame(rest with { Pointer = stopAt.Center });
        d.Frame(rest with { Pointer = stopAt.Center });
        Expect.Equal("Stop", studio.Chrome.TipShown, "hovering Stop: its tooltip (with Ctrl P on a key cap, not on the button)");
        Run(2);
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
        Expect.That(studio.Toasts.Latest?.Contains("speed") != true, $"and no toast says it: the game shows it ({studio.Toasts.Latest})");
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
        Expect.That(!studio.LiveEdit, "Live edit off: a click on the run control's last part");
        studio.Frame(rest with { Down = ViewKeys.Ctrl | ViewKeys.L, Hit = ViewKeys.L }, c, null);
        Run(5);
        Expect.That(studio.LiveEdit, "Ctrl L flips it back on");
        studio.Frame(rest with { Down = ViewKeys.Ctrl | ViewKeys.L, Hit = ViewKeys.L }, c, null);
        Run(5);
        Expect.That(!studio.LiveEdit, "and off again");
        Expect.That(studio.Toasts.Latest?.StartsWith("Live edit", StringComparison.Ordinal) != true, "no toast for flipping it (the pen and its tooltip say)");
        undo = k.History.UndoStack.Count;
        Type("field Walker.speed", "3");
        Expect.Equal("3", k.Run("live Player.Walker.speed", Who.Check).Text, "off: the running game changes");
        Expect.Equal("9", walker.Get("speed")?.ToJson(), "the scene doesn't");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        Expect.Equal("For this run only · Speed 9 → 3", studio.Toasts.Latest, "one quiet toast says the edit is for this run only");
        int toasts = studio.Toasts.Count;
        Type("field Walker.speed", "4");
        Expect.That(studio.Toasts.Latest == "For this run only · Speed 3 → 4" && studio.Toasts.Count <= toasts, $"the next edit updates the same toast ({studio.Toasts.Latest})");
        Click("toast action");
        Expect.Equal("4", walker.Get("speed")?.ToJson(), "its Keep keeps that change in the scene");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "as an undoable step");
        undo = k.History.UndoStack.Count;
        Type("field Walker.speed", "3");
        Expect.Equal("4", walker.Get("speed")?.ToJson(), "a later edit is for this run only again");
        // an asset too: Live off, the running game's copy only
        const string noonPath = "prefabs/Noon.asset";
        Expect.That(r.Asset<NowProfile>(noonPath) is { fogEnd: 900 }, "the running game has loaded the asset");
        studio.ShowFile(noonPath);
        studio.PinBottom = true;
        Run(30);
        Type("pane fogEnd", "600");
        Expect.That(r.Asset<NowProfile>(noonPath) is { fogEnd: 600 }, "Live off, an asset's field changes in the running game");
        Expect.Equal("900", Fog(), "and not in the file");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor in History");
        studio.PinBottom = false;
        Run(30);
        // and structure: made for this run only (engine's now create), listed with the rest at Stop
        Expect.That(studio.Commands.Send("create Lantern"), "Live off, create goes through: " + studio.Commands.LastAnswer);
        Expect.That(studio.Commands.LastForNow && k.Scene.FindPath("Lantern") == null && k.Live.Active.roots.Exists(e => e.name == "Lantern"),
            "as now create: the running game has the Lantern, the scene doesn't");
        Expect.That(studio.Toasts.Latest?.StartsWith("For this run only · ", StringComparison.Ordinal) == true, "and the quiet toast says so: " + studio.Toasts.Latest);
        Expect.Equal(undo, k.History.UndoStack.Count, "not in History");
        studio.PlayStop();
        Run(5);
        Expect.That(!studio.Running && studio.Toasts.Latest == "Stopped · 3 changes from this run weren't kept" && Shown("toast action"),
            $"Stop: the toast offers to keep them (\"{studio.Toasts.Latest}\")");
        Expect.Equal("4", k.Run("live Player.Walker.speed", Who.Check).Text, "stopped: back as the scene has it");
        Expect.That(r.Asset<NowProfile>(noonPath) is { fogEnd: 900 }, "and the asset as its file has it");
        Click("toast action");
        Expect.Equal("3", walker.Get("speed")?.ToJson(), "Keep them: the run's change is in the scene");
        Expect.Equal("600", Fog(), "and the asset's in its file");
        Expect.That(k.Scene.FindPath("Lantern") != null, "and the Lantern made for the run is in the scene");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "as one step");
        Expect.That(Shown("play") && Shown("live edit") && At("play").Right == At("live edit").X && !Shown("pause") && !Shown("stop"),
            "stopped: Play | Live edit (set it before you run; stopped, edits change the scene whatever it says)");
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
        Expect.That(Shown("runtime Camera/Spark"), "Camera/Spark is listed as runtime");
        // what the game spawned is the run's alone (per-object "save play mode edits"): the kernel refuses to keep it
        // (the editor's Keep on runtime rows is to go)
        if (Shown("keep Camera/Spark")) Click("keep Camera/Spark");
        Expect.That(k.Scene.FindPath("Camera/Spark") == null, "a spawned object can't be kept: it goes at Stop");
        r.Step(15);
        Run(30);
        Expect.That(Shown("runtime Camera/Spark"), "still listed as runtime");

        // F1 hides the editor while running; Stop brings it back (not the stopped scene's camera with only the pill)
        Expect.That(studio.Running, "still running");
        studio.Frame(rest with { Down = ViewKeys.F1, Hit = ViewKeys.F1 }, c, null);
        Run(2);
        Expect.That(studio.Playing, "F1: the editor hidden");
        studio.Frame(rest with { Down = ViewKeys.P | ViewKeys.Ctrl, Hit = ViewKeys.P }, c, null);
        Run(2);
        Expect.That(!studio.Running && !studio.Playing, "Ctrl P while hidden stops, and the editor comes back");

        studio.Dispose();
        Note.Add("running: Live edit on reaches the running game and the scene (a drag keeps your move, not the walk); off lasts until Stop, whose toast keeps them; what drives a value (Walker); stopped edits the scene; spawned objects listed runtime, never kept");
    }
}
