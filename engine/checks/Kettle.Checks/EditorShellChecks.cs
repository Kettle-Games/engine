using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>The editor shell of docs/EditorLook.md "The shell (decided 2026-12-19)", in the studio's focus mode, laid
/// out against the mockups (1440 × 900 boards, here 1280 × 720) and driven as a person would.</summary>
static partial class EditorChecks
{
    [Check("editor-shell", Order = 55)]
    static void NewShell()
    {
        using var rig = new Rig("shell");
        var k = rig.K;
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus };
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames, ShellInput? input = null) { for (int i = 0; i < frames; i++) studio.Frame(input ?? rest, c, null); }
        void Key(ViewKeys keys) { studio.Frame(rest with { Down = keys, Hit = keys }, c, null); Run(30); }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        bool Shown(string id) => studio.Find(id) != null;
        void Click(string id) { d.Click(At(id).Center); Run(30); }
        float m = FocusChrome.Margin;

        // ---- at rest: the scene selector, the mode pill, the tool pill and three edge tabs; nothing else ----
        k.Run("select none", Who.Script);
        Run(30);
        Fits(c, "the shell at rest");
        var selector = At("scene selector");
        var search = At("search");
        var history = At("history");
        Expect.That(selector.X < search.X && search.X < history.X && MathF.Abs(selector.Y - m - FocusChrome.BarPad) < 1,
            $"top left: the scene's name, then search, then History ({selector}, {search}, {history})");
        var play = At("mode play"); var edit = At("mode edit"); var pause = At("mode pause"); var restart = At("mode restart");
        float pillMid = (play.X + restart.Right) / 2;
        Expect.That(MathF.Abs(pillMid - 640) < 8 && play.X < edit.X && edit.X < pause.X && pause.X < restart.X,
            $"top centre: Play | Edit, Pause, Restart (centred at {pillMid})");
        var select = At("tool select"); var more = At("tool more");
        Expect.That(MathF.Abs((select.X + more.Right) / 2 - 640) < 8 && more.Bottom <= 720 - m && more.Bottom > 720 - m - FocusChrome.Bar,
            "bottom centre: the tool pill");
        foreach (var id in new[] { "tool move", "tool rotate", "tool scale" }) Expect.That(Shown(id), $"the pill has {id}");
        Expect.That(!Shown("tool local") && !Shown("tool snap"), "Local/World and Snap only while something is selected");
        var left = At("tab hierarchy"); var right = At("tab inspector"); var bottom = At("tab project");
        Expect.That(left.X == 0 && MathF.Abs(left.Center.Y - 360) < 1 && right.Right == 1280 && MathF.Abs(right.Center.Y - 360) < 1
                    && bottom.Bottom == 720 && bottom.X == 24, $"the edge tabs: hierarchy left, inspector right, project bottom left ({left}, {right}, {bottom})");
        Expect.That(!Shown("Save") && !Shown("pill command") && !Shown("Hierarchy"), "no Save, no command field, no panel switches in the pills");

        // ---- a selection: the inspector slides in, its tab goes, Local/World and Snap join the tools ----
        k.Run("select World/Oak", Who.Script);
        Run(30);
        Expect.That(Shown("inspector delete") && !Shown("tab inspector") && Shown("tool local") && Shown("tool snap"),
            "a selection: the inspector, and the selection's tools");
        Expect.That(At("inspector away").Right <= 1280 - m, "the inspector's chevron back to the right edge");
        Click("inspector away");
        Expect.That(!Shown("inspector delete") && Shown("tab inspector"), "its chevron puts the inspector away for this selection");
        Key(ViewKeys.I);
        Expect.That(Shown("inspector delete"), "I brings it back");

        // the tools: Q select (no handles), W move; X local; the snap switch
        Key(ViewKeys.Q);
        Expect.That(studio.SelectOnly && !Shown("move x"), "Q: select, no handles");
        Click("tool move");
        Expect.That(!studio.SelectOnly && studio.Tool == GizmoTool.Move, "the pill's Move");
        Key(ViewKeys.E);
        Expect.That(studio.Tool == GizmoTool.Rotate, "E: rotate");
        Key(ViewKeys.W);
        k.Run("set World/Oak.Transform.localRotation (0, 90, 0)", Who.Script);
        Run(10, new ShellInput { Pointer = At("move xz").Center, Dt = 1 / 60f });
        var worldX = At("move x").Center;
        Key(ViewKeys.X);
        Expect.That(studio.LocalAxes, "X: local axes");
        Run(10, new ShellInput { Pointer = At("move xz").Center, Dt = 1 / 60f });
        Expect.That(Vector2.Distance(At("move x").Center, worldX) > 20, $"local: the x handle turns with the oak ({worldX} → {At("move x").Center})");
        Click("tool local");
        Expect.That(!studio.LocalAxes, "the pill's Local/World switches back to world");
        Click("tool snap");
        Expect.That(studio.Snap, "the pill's Snap");
        // a snapped drag along x lands on a quarter metre
        var before = Position(k);
        var from = At("move x").Center;
        d.Frame(new ShellInput { Pointer = from });
        d.Frame(new ShellInput { Pointer = from, Pressed = true, Held = true });
        for (int i = 1; i <= 8; i++) d.Frame(new ShellInput { Pointer = from + new Vector2(37 * i / 8f, 3), Held = true });
        d.Frame(new ShellInput { Pointer = from + new Vector2(37, 3), Released = true });
        var after = Position(k);
        float moved = Vector3.Distance(before, after);
        Expect.That(moved > 0.1f && MathF.Abs(moved / 0.25f - MathF.Round(moved / 0.25f)) < 1e-3f, $"a snapped move is whole quarter metres ({moved})");
        Click("tool snap");
        k.Run("set World/Oak.Transform.localRotation (0, 0, 0)", Who.Script);

        // ---- Tools in the pill (+): switches, dragging to reorder, Reset; kept in editor.json per workspace ----
        Click("tool more");
        Expect.That(studio.Showing == StudioShell.Menu.Tools && Shown("pill switch rect") && Shown("pill reset"), "+ opens Tools in the pill");
        Expect.That(At("pill switch select").Bottom < At("tool more").Y, "the menu sits above the pill");
        Click("pill switch rotate");
        Expect.That(!Shown("tool rotate") && Shown("tool scale"), "switching Rotate off takes it out of the pill");
        Click("pill switch frame");
        Expect.That(Shown("tool frame") && At("tool frame").X > At("tool scale").X, "switching Frame selection on adds it");
        // drag Scale's handle above Select
        var grab = At("pill handle scale").Center; var onto = At("pill handle select").Center - new Vector2(0, 8);
        d.Frame(new ShellInput { Pointer = grab });
        d.Frame(new ShellInput { Pointer = grab, Pressed = true, Held = true });
        for (int i = 1; i <= 6; i++) d.Frame(new ShellInput { Pointer = Vector2.Lerp(grab, onto, i / 6f), Held = true });
        d.Frame(new ShellInput { Pointer = onto, Released = true });
        Run(5);
        Expect.That(At("tool scale").X < At("tool select").X, "dragging Scale above Select puts it first in the pill");
        var saved = studio.Tools.Save();
        Expect.Equal("scale,select,move,-rotate,-rect,local,snap,frame,-measure", string.Join(",", saved), "the saved order");
        string settingsFile = Path.Combine(Paths.Scratch("shell-settings"), "editor.json");
        var settings = EditorSettings.Load(settingsFile);
        settings.Pills["default"] = saved;
        settings.Save();
        var again = new PillTools();
        again.Load(EditorSettings.Load(settingsFile).Pills["default"]);
        Expect.Equal(string.Join(",", saved), string.Join(",", again.Save()), "editor.json keeps the pill");
        Click("pill reset");
        Expect.That(Shown("tool rotate") && !Shown("tool frame") && At("tool select").X < At("tool scale").X, "Reset: the default pill");
        d.Click(new Vector2(200, 300));
        Run(5);
        Expect.That(studio.Showing == StudioShell.Menu.None, "a click in the world closes the menu");

        // ---- the panels from their tabs and keys; the project window along the bottom, the tool pill above it ----
        Click("tab hierarchy");
        Expect.That(Shown("hierarchy World") && !Shown("tab hierarchy") && Shown("hierarchy away"), "the hierarchy's tab opens it");
        var hier = At("hierarchy away");
        Expect.That(hier.Y > m + FocusChrome.Bar, "the hierarchy sits below the scene selector");
        Key(ViewKeys.P);
        Expect.That(Shown("tab Project") && Shown("project away") && !Shown("tab project"), "P opens the project window");
        Expect.That(At("tool more").Bottom < At("tab Project").Y, "the tool pill moves up above the project window");
        var projectTop = At("tab Project").Y;
        Expect.That(At("inspector delete").Bottom < projectTop && At("hierarchy World").Bottom < projectTop,
            "hierarchy and inspector stop above the project window");
        Click("project away");
        Key(ViewKeys.H);
        Expect.That(!Shown("tab Project") && !Shown("hierarchy World") && Shown("tab project") && Shown("tab hierarchy"), "P and H put them away again");

        // ---- adding: the hierarchy's + (Ctrl Shift N): Basic, then the project's prefabs; inside the selection ----
        Click("tab hierarchy");
        Click("new object");
        Expect.That(studio.Showing == StudioShell.Menu.Add && Shown("add Empty") && Shown("add Sound") && Shown("add all prefabs"),
            "the hierarchy's + opens the add menu: Basic and All prefabs…");
        Expect.That(At("add Empty").X > At("hierarchy away").Right, "beside the hierarchy");
        Click("add Cube");
        var cube = k.Selection.Selected.Count == 1 ? k.Scene.Get(k.Selection.Selected[0]) : null;
        Expect.That(cube != null && cube.Name == "Cube" && k.Scene.Get(cube.Parent).Name == "Oak" && cube.GetComponent("Shape")?.Get("mesh")?.AsString == "cube",
            "Cube goes inside the selection (the Oak), with a cube shape, and is selected");
        k.Run("select none", Who.Script);
        Key(ViewKeys.Ctrl | ViewKeys.Shift | ViewKeys.N);
        Expect.That(studio.Showing == StudioShell.Menu.Add, "Ctrl Shift N opens it too");
        studio.Frame(rest with { Typed = "fen" }, c, null);
        Run(2);
        Expect.That(!Shown("add Cube") && Shown("add prefabs/fence.prefab.json"), "the filter narrows it to the fence prefab");
        int count = k.Scene.Count;
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        Expect.That(k.Scene.Count > count && k.Selection.Selected.Count == 1 && k.Scene.Get(k.Selection.Selected[0]).Name.StartsWith("fence", StringComparison.OrdinalIgnoreCase)
                    && k.Scene.Get(k.Selection.Selected[0]).Parent.IsNone, "Enter places the fence at the top of the scene and selects it");
        k.Run("select World/Oak", Who.Script);
        Key(ViewKeys.H);

        // ---- the scene selector: the build list, other scenes, New scene… ----
        Click("scene selector");
        Expect.That(Shown("scenes meadow") && Shown("scenes new") && Shown("scenes filter"), "the scene list: meadow, New scene…, a filter");
        Click("scenes new");
        Expect.That(k.ActiveScene == "scenes/New scene.scene.json" && k.Scene.Count == 0, $"New scene… makes an empty scene and opens it ({k.ActiveScene})");
        Click("scene selector");
        Expect.That(Shown("scenes New scene") && Shown("scenes meadow"), "the new scene is listed under other scenes");
        Click("scenes meadow");
        Expect.That(k.ActiveScene == "scenes/meadow.scene.json", "picking meadow opens it again");

        // ---- search (Ctrl K): objects, assets, things to do ----
        Key(ViewKeys.Ctrl | ViewKeys.K);
        Expect.That(Shown("search field") && studio.Showing == StudioShell.Menu.Search, "Ctrl K opens the search");
        studio.Frame(rest with { Typed = "oak" }, c, null);
        Run(2);
        var found = studio.Chrome.Results;
        Expect.That(found.Count > 0 && found[0].Kind == FoundKind.Object && found[0].Label == "Oak", "typing finds the Oak among the objects");
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        Expect.That(k.Selection.Selected.Count == 1 && k.Scene.PathOf(k.Selection.Selected[0]) == "World/Oak" && studio.Showing == StudioShell.Menu.None,
            "Enter selects it and closes the search");
        Click("search");
        studio.Frame(rest with { Typed = "pause" }, c, null);
        Run(2);
        Expect.That(studio.Chrome.Results.Any(f => f.Kind == FoundKind.Do && f.Label.Contains("Pause")), "Do: Pause or resume");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(5);
        Expect.That(studio.Showing == StudioShell.Menu.None, "Escape closes it");
        Click("search");
        studio.Frame(rest with { Typed = "set World/Oak.Transform.localScale (2, 2, 2)" }, c, null);
        Run(2);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        var scaleValue = k.Scene.FindPath("World/Oak").GetComponent("Transform").Get("localScale");
        Expect.That(scaleValue != null && scaleValue.TryVector3(out var scale) && scale == new Vector3(2),
            $"words with a space run as a command (sent: {string.Join(" | ", studio.Commands.Sent.TakeLast(3))})");

        // ---- History from the clock: nothing to save; every change by whom, named versions, Restore ----
        k.Run("set World/Oak.Transform.localPosition (3, 0, 2)", Who.Script);
        Click("history");
        Expect.That(studio.Showing == StudioShell.Menu.History && Shown("name version") && Shown("restore"), "the clock opens History");
        Click("name version");
        studio.Frame(rest with { Typed = "Before the move" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(3);
        Expect.That(k.History.Checkpoints.ContainsKey("Before the move"), "Name this version pins a checkpoint");
        k.Run("set World/Oak.Transform.localPosition (5, 0, 2)", Who.Mouse);
        k.Run("set World/Oak.Transform.localScale (1, 3, 1)", Who.Agent);
        Run(3);
        var vrows = studio.Versions.Rows;
        Expect.That(vrows.Count >= 3 && vrows[0].Who1 == "Agent" && vrows[0].What.StartsWith("changed scale", StringComparison.Ordinal)
                    && vrows[1].Who1 == "You" && vrows[1].What == "moved Oak 2 m" && vrows[2].Kind == Versions.RowKind.Named && vrows[2].What == "Before the move",
            $"newest first, by whom, in plain words: {string.Join(" | ", vrows.Take(3).Select(r => $"{r.Who1} {r.What} ({r.Where})"))}");
        Expect.That(vrows[0].When == "just now", "timed: just now");
        Click(vrows[2].Id);
        Expect.That(studio.Versions.Chosen == vrows[2].Seq && studio.Versions.Since.Contains(k.Scene.FindPath("World/Oak").Id) && studio.Versions.StepsBack == 2,
            "choosing the named version shows what changed since (the Oak, two changes)");
        var oakThen = studio.Versions.Past?.FindPath("World/Oak")?.GetComponent("Transform").Get("localPosition");
        Expect.That(oakThen != null && oakThen.TryVector3(out var thenAt) && thenAt == new Vector3(3, 0, 2) && Position(k) == new Vector3(5, 0, 2),
            "the preview is the scene as it was (the Oak at 3, 0, 2), and the scene is untouched");
        int entriesBefore = k.History.Timeline.Count;
        Click("restore");
        Expect.That(Position(k) == new Vector3(3, 0, 2), $"Restore goes back to it ({Position(k)})");
        Expect.That(k.History.Timeline.Count == entriesBefore + 1 && k.History.Timeline[^1].Label == "restored to \"Before the move\"",
            $"as one new change: {k.History.Timeline[^1]}");
        Run(3);
        Expect.That(studio.Versions.Rows[0].Who1 == "You" && studio.Versions.Rows[0].What.StartsWith("restored to", StringComparison.Ordinal),
            $"History: \"You restored to …\" ({studio.Versions.Rows[0].Who1} {studio.Versions.Rows[0].What})");
        k.Run("undo", Who.Mouse);
        Expect.That(Position(k) == new Vector3(5, 0, 2), "one undo takes the restore back");
        k.Run("redo", Who.Mouse);
        Run(3);
        // earlier days fold into a row each
        studio.Versions.Now = () => DateTime.UtcNow.AddDays(1);
        Run(3);
        Expect.That(studio.Versions.Rows.Any(r => r.Kind == Versions.RowKind.Day && r.What.StartsWith("made ", StringComparison.Ordinal)),
            "yesterday's changes are one row");
        studio.Versions.Now = () => DateTime.UtcNow;
        d.Click(new Vector2(640, 600));
        Run(5);
        Expect.That(studio.Showing == StudioShell.Menu.None && studio.Versions.Chosen == 0, "a click in the world closes it");

        // ---- the mode pill: Pause (F2), Restart, Play and back (F1) ----
        bool paused = k.Live.Runtime.Paused;
        Click("mode pause");
        Expect.That(k.Live.Runtime.Paused != paused, "the pill's Pause");
        Key(ViewKeys.F2);
        Expect.That(k.Live.Runtime.Paused == paused, "F2 too");
        int sent = studio.Commands.Sent.Count;
        Click("mode restart");
        Expect.That(studio.Commands.Sent.Skip(sent).Contains("restart scene"), "Restart restarts the scene");
        Click("mode play");
        Expect.That(studio.Playing && !Shown("tab hierarchy") && !Shown("tool select") && !Shown("scene selector"), "Play: only the game");
        Run(30, new ShellInput { Pointer = new(640, 30), Dt = 1 / 60f });
        Expect.That(Shown("mode edit"), "the mode pill comes back while the pointer is at the top");
        Key(ViewKeys.F1);
        Expect.That(!studio.Playing && Shown("tab hierarchy"), "F1 goes back to Edit");

        // ---- a steady frame allocates nothing: at rest, and with a selection and the panels open ----
        k.Run("select none", Who.Script);
        Run(60);
        long bytes = Steady(studio, c, rest);
        Expect.Equal(0L, bytes, "the shell at rest allocates nothing a frame");
        k.Run("select World/Oak", Who.Script);
        Key(ViewKeys.H);
        Run(60);
        bytes = Steady(studio, c, rest);
        Expect.That(bytes < 512, $"with a selection and the hierarchy: {bytes} B a frame");
        studio.Dispose();
        Note.Add("the 2026-12-19 shell: scene selector, search, History, mode pill, tool pill, edge tabs, panels from their tabs; 0 B at rest");
    }

    static Vector3 Position(Kernel.Kernel k)
    {
        var id = k.Selection.Selected[0];
        k.Scene.Get(id).GetComponent("Transform").Get("localPosition").TryVector3(out var p);
        return p;
    }

    /// <summary>Bytes a frame, the least of three runs of 100 (the JIT's tiers settle in the first).</summary>
    static long Steady(IShell shell, UiCanvas c, ShellInput input)
    {
        long best = long.MaxValue;
        for (int run = 0; run < 3; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 100; i++) shell.Frame(input, c, null);
            best = Math.Min(best, (GC.GetAllocatedBytesForCurrentThread() - before) / 100);
        }
        return best;
    }
}
