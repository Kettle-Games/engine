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
        var pauseAt = At("pause"); var stopAt = At("stop"); var stepAt = At("step"); var runAt = At("run");
        Expect.That(studio.Running && !studio.GameView && !Shown("live edit") && MathF.Abs(stopAt.W - pauseAt.W) < 0.5f && MathF.Abs(stepAt.W - pauseAt.W) < 0.5f
                    && pauseAt.Right < stopAt.X && stopAt.Right < stepAt.X && runAt.Contains(stepAt.Center) && !Shown("tooltip"),
            $"running: the run pill, Pause | Stop with the time | Step, three equal thirds; no Live edit switch ({pauseAt}, {stopAt}, {stepAt})");
        d.Frame(rest with { Pointer = stopAt.Center });
        d.Frame(rest with { Pointer = stopAt.Center });
        Expect.That(studio.Chrome.TipShown == "Stop" && At("tooltip").Y > runAt.Bottom && At("tooltip").Y < runAt.Bottom + 12,
            $"hovering Stop: its tooltip just under the pill (\"{studio.Chrome.TipShown}\" at {At("tooltip")})");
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

        // Save play mode edits (off by default): on, an edit changes the running game and the scene, in History
        Expect.That(Shown("save edits") && !k.Live.SavesEdits(player.Id) && At("save edits").Bottom < At("inspector name").Y,
            "running: Save play mode edits above the name, off by default");
        Click("save edits");
        Expect.That(k.Live.SavesEdits(player.Id), "a click turns it on for the player");
        int undo = k.History.UndoStack.Count;
        Type("field Walker.speed", "9");
        Expect.Equal("9", k.Run("live Player.Walker.speed", Who.Check).Text, "saved: the running game changes");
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

        // Ctrl L flips it back: edits last until Stop, and Stop offers to keep them
        studio.Frame(rest with { Down = ViewKeys.Ctrl | ViewKeys.L, Hit = ViewKeys.L }, c, null);
        Run(5);
        Expect.That(!k.Live.SavesEdits(player.Id), "Ctrl L: the player's edits not saved");
        Expect.That(studio.Toasts.Latest?.StartsWith("Live edit", StringComparison.Ordinal) != true, "no toast for flipping it");
        undo = k.History.UndoStack.Count;
        Type("field Walker.speed", "3");
        Expect.Equal("3", k.Run("live Player.Walker.speed", Who.Check).Text, "off: the running game changes");
        Expect.Equal("9", walker.Get("speed")?.ToJson(), "the scene doesn't");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        Expect.That(studio.Toasts.Latest?.StartsWith("For this run only", StringComparison.Ordinal) != true, $"edits never toast ({studio.Toasts.Latest})");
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
        Expect.That(studio.Toasts.Latest?.StartsWith("For this run only", StringComparison.Ordinal) != true, "and no toast says so: " + studio.Toasts.Latest);
        Expect.Equal(undo, k.History.UndoStack.Count, "not in History");
        studio.PlayStop();
        Run(5);
        Expect.That(!studio.Running && !studio.GameView && studio.Toasts.Latest == "Stopped · 3 changes from this run weren't kept" && Shown("toast action"),
            $"Stop: the Editor, and the toast offers to keep them (\"{studio.Toasts.Latest}\")");
        Expect.Equal("9", k.Run("live Player.Walker.speed", Who.Check).Text, "stopped: back as the scene has it");
        Expect.That(r.Asset<NowProfile>(noonPath) is { fogEnd: 900 }, "and the asset as its file has it");
        Click("toast action");
        Expect.Equal("3", walker.Get("speed")?.ToJson(), "Keep them: the run's change is in the scene");
        Expect.That(!Shown("toast action") && studio.Toasts.Latest?.StartsWith("Stopped", StringComparison.Ordinal) != true,
            $"and Stop's toast goes once they're kept (\"{studio.Toasts.Latest}\")");
        Expect.Equal("600", Fog(), "and the asset's in its file");
        Expect.That(k.Scene.FindPath("Lantern") != null, "and the Lantern made for the run is in the scene");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "as one step");
        Expect.That(Shown("play") && Shown("pause") && Shown("step") && !Shown("stop") && !Shown("live edit"),
            "stopped: Pause | Play | Step (Pause works before Play too)");
        Type("field Walker.speed", "5");
        Expect.Equal("5", walker.Get("speed")?.ToJson(), "stopped, an edit changes the scene");
        Expect.Equal("5", k.Run("live Player.Walker.speed", Who.Check).Text, "and the scene held at its start follows");
        studio.PlayStop();
        r.Paused = true;
        Run(5);
        Expect.That(studio.GameView && !Shown("scene panel") && !Shown("tool select") && !Shown("session panel") && Shown("stop") && Shown("game"),
            "Play goes to Game: only the run pill");
        studio.Frame(rest with { Down = ViewKeys.F4, Hit = ViewKeys.F4 }, c, null);
        Run(5);
        Expect.That(!studio.GameView && Shown("scene panel") && studio.Running, "F4: the Editor again, still running");
        // the developer layout (scripts and headless runs) has the same Game view
        studio.Panels = PanelMode.All;
        studio.Frame(rest with { Down = ViewKeys.F4, Hit = ViewKeys.F4 }, c, null);
        Run(5);
        Expect.That(studio.GameView && Shown("game") && !Shown("tab Changes"), "F4 in the developer layout: Game, only the run pill");
        studio.Frame(rest with { Down = ViewKeys.F4, Hit = ViewKeys.F4 }, c, null);
        Run(5);
        Expect.That(!studio.GameView && Shown("tab Changes") && studio.Running, "and F4 again: its panels");
        studio.Panels = PanelMode.Focus;
        Run(2);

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
        // under its parent, after the parent's own children (R10RunEditor), one step in
        var camera = k.Scene.FindPath("Camera").Id;
        int own = 1;
        foreach (var o in k.Scene.DepthFirst()) if (!o.Id.Equals(camera) && k.Scene.PathOf(o.Id).StartsWith("Camera/", StringComparison.Ordinal)) own++;
        Expect.That(MathF.Abs(At("runtime Camera/Spark").Y - At("hierarchy Camera").Y - own * StudioShell.PanelRowH) < 1,
            $"a spawned row sits under its parent, after the parent's own {own - 1} children");
        // the filter finds spawned objects too
        Type("hierarchy search", "Spark");
        Expect.That(Shown("runtime Camera/Spark") && !Shown("hierarchy Camera"), "the filter finds what the game spawned");
        Type("hierarchy search", "");
        Expect.That(Shown("runtime Camera/Spark") && Shown("hierarchy Camera"), "and an empty filter shows the tree again");
        Click("runtime Camera/Spark");
        Expect.That(k.Selection.Selected.Count == 1 && !k.Scene.Contains(k.Selection.Selected[0]) && k.Live.Active.Find(k.Selection.Selected[0]) is { spawned: true },
            "a spawned row selects the running object");
        // what the game builds under an object (a horse's rig) counts in its box while running
        var spark = k.Live.Active.Find(k.Selection.Selected[0]);
        var cameraBox = studio.BoxOnScreen(camera);
        var line = spark.AddComponent<Kettle.Render.LineRenderer>();
        line.useWorldSpace = false;
        line.positionCount = 2;
        line.SetPosition(0, Vector3.Zero);
        line.SetPosition(1, new Vector3(0, 4, 0));
        Run(2);
        var builtBox = studio.BoxOnScreen(camera);
        Expect.That(cameraBox is { } cb0 && builtBox is { } bb && bb.H > cb0.H * 1.5f,
            $"a running object's box covers what the game spawned under it ({cameraBox} → {builtBox})");
        line.enabled = false;
        Run(5);
        Expect.That(Shown("inspector name") && Shown("field Transform.localPosition.x") && !Shown("save edits") && !Shown("remove Transform")
                    && Shown("field Transform.localRotation.x") && Shown("field Transform.localScale.z"),
            "the inspector shows the spawned object's live components, Rotation and Scale as X Y Z; no Save play mode edits box");
        k.Run("select none", Who.Script);
        Run(2);

        // Game hides the editor while running; Stop brings it back
        Expect.That(studio.Running, "still running");
        studio.Frame(rest with { Down = ViewKeys.F4, Hit = ViewKeys.F4 }, c, null);
        Run(2);
        Expect.That(studio.GameView, "F4: Game");
        studio.Frame(rest with { Down = ViewKeys.P | ViewKeys.Ctrl, Hit = ViewKeys.P }, c, null);
        Run(2);
        Expect.That(!studio.Running && !studio.GameView, "Ctrl P in Game stops, and the Editor comes back");

        studio.Dispose();
        Note.Add("running: Live edit on reaches the running game and the scene (a drag keeps your move, not the walk); off lasts until Stop, whose toast keeps them (no edit toasts); Play goes to Game, F4 and Stop back to the Editor; what drives a value (Walker); stopped edits the scene; spawned objects listed runtime, never kept");
    }
}
