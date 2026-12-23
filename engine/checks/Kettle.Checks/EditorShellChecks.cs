using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>The editor shell of docs/EditorLook.md "The shell (decided 2026-12-19, third round)", in the studio's focus
/// mode, laid out against the round-3 boards (1600 × 900, here 1280 × 720) and driven as a person would.</summary>
static partial class EditorChecks
{
    [Check("editor-shell", Order = 55, Errors = ["a lamp's light failed to load"])]
    static void NewShell()
    {
        using var rig = new Rig("shell");
        var k = rig.K;
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus, SaveEditsByDefault = true };   // it runs: its edits reach the scene
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(int frames, ShellInput? input = null) { for (int i = 0; i < frames; i++) studio.Frame(input ?? rest, c, null); }
        void Key(ViewKeys keys) { studio.Frame(rest with { Down = keys, Hit = keys }, c, null); Run(30); }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        bool Shown(string id) => studio.Find(id) != null;
        void Click(string id) { d.Click(At(id).Center); Run(30); }
        float m = FocusChrome.Margin;

        // ---- at rest: the two corners and the tool pill; nothing else ----
        k.Run("select none", Who.Script);
        Run(30);
        Fits(c, "the shell at rest");
        var kettle = At("kettle menu"); var selector = At("scene selector"); var scenePanel = At("scene panel");
        Expect.That(kettle.X < selector.X && selector.X < scenePanel.X && !Shown("search")
                    && kettle.X > m && scenePanel.Right < m + FocusChrome.Corner && selector.Bottom < m + FocusChrome.Head,
            $"the scene corner: Kettle, Scenes, its toggle; no search button ({kettle}, {selector}, {scenePanel})");
        var sessionPanel = At("session panel"); var faces = At("people"); var history = At("history"); var share = At("share");
        Expect.That(sessionPanel.X > 1280 - m - FocusChrome.Corner && sessionPanel.X < faces.X && faces.Right < history.X && history.Right < share.X
                    && share.Right <= 1280 - m && share.Bottom < m + FocusChrome.Head && !Shown("restart") && !Shown("run menu"),
            $"the people corner: its toggle, the people, History, Share; no Restart, no menu ({sessionPanel}, {faces}, {history}, {share})");
        Expect.That(Shown("invite") && At("invite").X > faces.X, "alone: the invite circle after your face");
        var library = At("library"); var select = At("tool select"); var more = At("tool more");
        Expect.That(MathF.Abs((library.X + more.Right) / 2 - 640) < 8 && library.X < select.X && more.Bottom <= 720 - m && more.Bottom > 720 - m - FocusChrome.Bar,
            "bottom centre: the tool pill, Library first");
        foreach (var id in new[] { "tool move", "tool rotate", "tool scale" }) Expect.That(Shown(id), $"the pill has {id}");
        Expect.That(!Shown("tool local") && !Shown("tool snap"), "Local/World and Snap only while something is selected");
        Expect.That(!Shown("mode play") && !Shown("tab hierarchy") && !Shown("tab inspector") && !Shown("tab project"), "no mode pill and no edge tabs");
        Expect.That(!Shown("Save") && !Shown("pill command") && !Shown("Hierarchy"), "no Save, no command field, no panel switches in the pills");

        // ---- a selection: the session corner grows into the inspector, Local/World and Snap join the tools ----
        k.Run("select World/Oak", Who.Script);
        Run(30);
        Expect.That(Shown("inspector name") && Shown("tool local") && Shown("tool snap"), "a selection: the inspector, and the selection's tools");
        Expect.That(At("add component button").X > 1280 - m - FocusChrome.Corner && At("add component button").Bottom > 680 && At("session panel").Y < m + 10,
            "the inspector runs down from the session corner, its toggle still at the top");
        // round 4: labels above values; two short fields share a line; a vector is three chips across the width
        // Rotation and Scale are three chips too, always (EditorSpec 4.6, R3Both)
        var rot = At("field Transform.localRotation.x"); var scl = At("field Transform.localScale.x");
        var px = At("field Transform.localPosition.x"); var pz = At("field Transform.localPosition.z");
        Expect.That(Shown("field Transform.localRotation.z") && Shown("field Transform.localScale.z") && rot.X == px.X && scl.X == px.X && scl.Y > rot.Bottom,
            $"Rotation and Scale as X Y Z chips under Position ({rot}, {scl})");
        Expect.That(pz.Right > 1280 - m - 20 && px.X < 1280 - m - FocusChrome.Corner + 40 && rot.Y > px.Bottom + 12,
            $"Position's three chips across the width, Rotation's label and value under them ({px}, {pz}, {rot})");
        Click("session panel");
        Expect.That(!Shown("inspector name") && Shown("stop"), "its toggle puts the inspector away for this selection; the corner stays");
        Key(ViewKeys.I);
        Expect.That(Shown("inspector name"), "I brings it back");

        // ---- the inspector, round 3: name and switch, Transform as Position / Rotation / Scale, cards, + Add component ----
        var oakData = k.Scene.FindPath("World/Oak");
        Expect.That(!Shown("object active") && Shown("inspector name") && At("inspector name").Y < At("field Transform.localPosition.x").Y,
            "the header: the name, no switch by it (the hierarchy has Active), above Transform");
        Click("field Transform.localScale.y");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
        studio.Frame(rest with { Typed = "1.5" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        Expect.That(oakData.GetComponent("Transform").Get("localScale").TryVector3(out var sized) && sized.Y == 1.5f,
            $"a Scale chip sets its axis ({oakData.GetComponent("Transform").Get("localScale")?.ToJson()})");
        k.Run("undo", Who.Script);
        bool shapeOpen = Shown("field Shape.mesh");
        Click("card Shape");
        Expect.That(Shown("field Shape.mesh") != shapeOpen && Shown("enabled Shape"), "a card folds and opens from its title; its switch stays");
        if (!Shown("field Shape.mesh"))
        {
            // folded: its title and switch only, no line of values under it (fifth round)
            float under = At("card Collider").Y - At("card Shape").Bottom;
            Expect.That(under < 20, $"a folded card is its title alone ({under:0} px to what follows)");
        }
        Click("add component button");
        Expect.That(studio.Showing == StudioShell.Menu.None && Shown("add component"), "+ Add component opens its field");
        studio.Frame(rest with { Typed = "Light" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        Expect.That(oakData.GetComponent("Light") != null && Shown("add component button"), "typing a component adds it, and the button comes back");
        k.Run("undo", Who.Script);
        // nothing selected: the scene's own settings
        k.Run("select none", Who.Script);
        Key(ViewKeys.I);
        Expect.That(Shown("field Light.color") && Shown("field Light.intensity") && !Shown("field Light.range"),
            "with nothing selected the inspector shows the scene's settings: the sun's colour and strength");
        Key(ViewKeys.I);
        k.Run("select World/Oak", Who.Script);
        Run(30);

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
        Expect.That(studio.Showing == StudioShell.Menu.Tools && Shown("pill switch rect") && Shown("pill reset"), "▾ opens Tools in the pill");
        Expect.That(At("pill switch select").Bottom < At("tool more").Y, "the menu sits above the pill");
        Click("pill switch rotate");
        Expect.That(!Shown("tool rotate") && Shown("tool scale"), "switching Rotate off takes it out of the pill");
        Click("pill switch frame");
        Expect.That(Shown("tool frame") && At("tool frame").Y < At("tool scale").Y, "switching Frame selection on adds it (a View tool: the second row)");
        // drag Scale's handle above Select
        var grab = At("pill handle scale").Center; var onto = At("pill handle select").Center - new Vector2(0, 8);
        d.Frame(new ShellInput { Pointer = grab });
        d.Frame(new ShellInput { Pointer = grab, Pressed = true, Held = true });
        for (int i = 1; i <= 6; i++) d.Frame(new ShellInput { Pointer = Vector2.Lerp(grab, onto, i / 6f), Held = true });
        d.Frame(new ShellInput { Pointer = onto, Released = true });
        Run(5);
        Expect.That(At("tool scale").X < At("tool select").X, "dragging Scale above Select puts it first in the pill");
        var saved = studio.Tools.Save();
        Expect.Equal("scale,select,move,-rotate,-rect,local,snap,frame,-measure,-colliders,-navmesh,-wireframe,-gizmos,-speed,-fov,-game cost,terrain,-camera,console", string.Join(",", saved), "the saved order");
        string settingsFile = Path.Combine(Paths.Scratch("shell-settings"), "editor.json");
        var settings = EditorSettings.Load(settingsFile);
        settings.Pills["default"] = saved;
        SettingsFile.Save(settings);
        var again = new PillTools(StudioShell.GameTools);
        again.Load(EditorSettings.Load(settingsFile).Pills["default"]);
        Expect.Equal(string.Join(",", saved), string.Join(",", again.Save()), "editor.json keeps the pill");
        Click("pill reset");
        Expect.That(Shown("tool rotate") && !Shown("tool frame") && At("tool select").X < At("tool scale").X, "Reset: the default pill");
        d.Click(new Vector2(200, 300));
        Run(5);
        Expect.That(studio.Showing == StudioShell.Menu.None, "a click in the world closes the menu");

        // ---- H: the scene corner grows into the scene panel; P: the library over the middle ----
        Key(ViewKeys.H);
        Expect.That(Shown("hierarchy World") && At("hierarchy World").X < m + FocusChrome.Corner && At("hierarchy World").Y > m + FocusChrome.Head,
            "H grows the scene corner into the scene panel, the hierarchy under its header");
        Expect.That(At("kettle menu").Y < m + 10 && At("scene panel").Y < m + 10, "the corner's header stays where it was");
        Expect.That(Shown("new object") && Shown("scene meadow") && At("new object").Bottom < At("scene meadow").Y && At("scene meadow").Bottom <= At("hierarchy World").Y,
            "the scene panel: Hierarchy (with +), then the open scene's header, then its objects");
        Click("scene meadow");
        Expect.That(!Shown("hierarchy World"), "the header folds its scene");
        Click("scene meadow");
        Expect.That(Shown("hierarchy World"), "and opens it");
        // hover: the Active switch at the row's right end; an inactive row is dimmed, nothing else
        var oakRow = At("hierarchy World/Oak");
        d.Frame(rest with { Pointer = oakRow.Center }); d.Frame(rest with { Pointer = oakRow.Center });
        Expect.That(Shown("row active") && At("row active").Right <= oakRow.Right && At("row active").W == 24 && At("row active").H == 14, "hover: a 24 × 14 Active switch at the row's end");
        d.Click(At("row active").Center); Run(5);
        Expect.That(!k.Scene.FindPath("World/Oak").Active, "its switch turns the object off");
        d.Frame(rest with { Pointer = oakRow.Center }); d.Frame(rest with { Pointer = oakRow.Center });
        d.Click(At("row active").Center); Run(5);
        Expect.That(k.Scene.FindPath("World/Oak").Active, "and on");
        Expect.That(At("hierarchy World").H == 28 && At("hierarchy World/Oak").Y > At("hierarchy World").Y, "the tree in 28-point rows");
        Click("hierarchy World/Ground");
        Expect.That(k.Selection.Selected.Count == 1 && k.Scene.PathOf(k.Selection.Selected[0]) == "World/Ground", "a row selects");
        k.Run("select World/Oak", Who.Script);
        Run(5);
        Key(ViewKeys.P);
        Expect.That(Shown("library search") && At("library search").X > 1280 * 0.1f && At("library search").Y > m, "P opens the library over the middle");
        Expect.That(Shown("tool more") && Shown("hierarchy World") && Shown("inspector name"), "the corners and the tool pill stay");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(30);
        Expect.That(!Shown("library search") && k.Selection.Selected.Count == 1, "Esc closes the library (and keeps the selection)");
        Click("library");
        Expect.That(Shown("library search"), "the pill's Library opens it too");
        Click("library");
        Key(ViewKeys.H);
        Expect.That(!Shown("library search") && !Shown("hierarchy World") && Shown("scene panel"), "Library and H put them away again");

        // ---- the library: categories with counts, tiles most used first, an asset's pane, a prefab dragged into the world ----
        Expect.That(k.Run("place \"prefabs/pine.prefab.json\" in World at (6, 0, 6)", Who.Script).Ok, "a pine to count");
        k.Run("select none", Who.Script);
        Key(ViewKeys.P);
        foreach (var cat in new[] { "Everything", "Prefabs", "Models", "Materials", "Profiles", "Sounds and music", "Scripts", "Scenes" })
            Expect.That(Shown("library " + cat) && At("library " + cat).X < At("library search").X, $"the library lists {cat} on its left");
        Expect.That(Shown("library folder prefabs") && Shown("library folder sounds"), "and the project's folders");
        Expect.That(studio.LibraryCategory == 1 && Shown("library grid") && Shown("library list") && Shown("library new") && Shown("library import") && Shown("library close"),
            "Prefabs first; grid or list, New, Import and close at the top");
        string pine = "asset prefabs/pine.prefab.json", rock = "asset prefabs/rock.prefab.json", lamp = "asset prefabs/lamp.prefab.json";
        Expect.That(Shown(pine) && Shown(rock) && At(pine).Y <= At(rock).Y && (At(pine).Y < At(rock).Y || At(pine).X < At(rock).X)
                    && At(pine).W > 90 && At(pine).H > 100, "the prefabs as large tiles, the used pine first");
        Click("library Scripts");
        Expect.That(Shown("asset scripts/Hero.cs") && !Shown(pine), "a category shows its own");
        Click("library folder sounds");
        Expect.That(Shown("asset sounds/jump.wav") && !Shown("asset scripts/Hero.cs") && studio.LibraryCategory == -1, "a folder shows what's in it");
        Click("library Prefabs");
        Click("library search");
        studio.Frame(rest with { Typed = "ro" }, c, null);
        Run(5);
        Expect.That(Shown(rock) && !Shown(pine) && !Shown(lamp), "search narrows the tiles as you type");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(30);
        Expect.That(!Shown("library search"), "Esc in its search closes the library");
        Key(ViewKeys.P);
        Click(lamp);
        Expect.That(studio.LibraryAsset == "prefabs/lamp.prefab.json" && Shown("library pane action") && At("library pane action").X > At(lamp).Right,
            "clicking an asset opens its pane on the library's right");
        Click(pine);
        Expect.That(studio.LibraryAsset == "prefabs/pine.prefab.json" && Shown("uses Pine"), "the pane: what uses it, as chips");
        Click("uses Pine");
        Expect.That(k.Selection.Selected.Count == 1 && k.Scene.Get(k.Selection.Selected[0]).Name == "Pine", "a chip selects what uses it");
        Click("library list");
        Expect.That(studio.LibraryList && At(rock).H < 40 && At(rock).W > At("library search").W * 0.5f, "list: one row per asset");
        Click("library grid");
        Click(pine);
        Expect.That(studio.LibraryAsset == null && Shown("library search") && !Shown("uses Pine"), "clicking the open asset again closes its pane, not the editor");

        // an asset shown from elsewhere (an inspector's asset field) is scrolled to among them all, and marked
        Click("library Everything");
        Run(3);
        var hidden = k.Workspace.Files.All.Select(f => f.Path).Where(p => !p.StartsWith('.') && !Shown("asset " + p)).ToList();
        Expect.That(hidden.Count > 0, "Everything has more tiles than fit (" + k.Workspace.Files.All.Count() + " files)");
        string far = hidden[^1];
        studio.ShowFile(far);
        Run(3);
        Expect.That(studio.LibraryAsset == far && Shown("asset " + far),
            $"ShowFile scrolls the library to {far}'s tile");
        Click("library Prefabs");
        Click(pine);

        // drag the rock out: the library steps aside, the ghost follows, release places it where it's dropped
        int count0 = k.Scene.Count;
        var target = studio.ScreenOf(new Vector3(-3, 0, -3)) ?? throw new CheckFailed("(-3, 0, -3) isn't on screen");
        void DragTo(Vector2 from, Vector2 to, bool release, ShellKeys keys = default)
        {
            studio.Frame(rest with { Pointer = from }, c, null);
            studio.Frame(rest with { Pointer = from, Pressed = true, Held = true }, c, null);
            for (int i = 1; i <= 10; i++) studio.Frame(rest with { Pointer = Vector2.Lerp(from, to, i / 10f), Held = true }, c, null);
            if (keys != default) studio.Frame(rest with { Pointer = to, Held = true, Keys = keys }, c, null);
            if (release) { studio.Frame(rest with { Pointer = to, Released = true }, c, null); Run(30, rest with { Pointer = to }); }
        }
        DragTo(At(rock).Center, target, false);
        Expect.That(studio.Placing == "prefabs/rock.prefab.json" && !Shown("library search"), "dragging a prefab: the library steps aside while it's placed");
        studio.Frame(rest with { Pointer = target, Released = true }, c, null);
        Run(30, rest with { Pointer = target });
        var placed = k.Selection.Selected.Count == 1 ? k.Scene.Get(k.Selection.Selected[0]) : null;
        Expect.That(k.Scene.Count > count0 && placed != null && placed.Name.StartsWith("Rock") && studio.Placing == null && !studio.PinBottom,
            "release places it (and selects it), the library closed");
        var p = Placement.LocalPosition(placed);
        Expect.That(MathF.Abs(p.X + 3) < 0.3f && MathF.Abs(p.Z + 3) < 0.3f && MathF.Abs(p.Y) < 0.01f, $"where it was dropped: {p}");
        Key(ViewKeys.P);
        count0 = k.Scene.Count;
        DragTo(At(rock).Center, target, true, ShellKeys.Escape);
        Expect.That(studio.Placing == null && k.Scene.Count == count0 && Shown("library search"), "Esc while placing cancels, and the library comes back");
        Click("library close");
        Expect.That(!Shown("library search"), "its × closes it");
        k.Run("select World/Oak", Who.Script);
        Run(5);

        // ---- adding: the hierarchy's + (Ctrl Shift N): Basic, then the project's prefabs; inside the selection ----
        Key(ViewKeys.H);
        Click("new object");
        Expect.That(studio.Showing == StudioShell.Menu.Add && Shown("add Empty") && Shown("add Sound") && Shown("add all prefabs"),
            "the hierarchy's + opens the add menu: Basic and All prefabs…");
        Expect.That(At("add Empty").X > At("scene panel").Right, "beside the scene panel");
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

        // ---- the Scenes window: a row per scene, the open ones first (−), the others (+), then New scene ----
        Click("scene selector");
        Expect.That(Shown("scenes meadow") && Shown("scenes remove meadow") && Shown("scenes new") && !Shown("scenes filter"), "the Scenes window: meadow (open, −), New scene");
        Click("scenes new");
        Expect.That(k.ActiveScene == "scenes/New scene.scene.json" && k.Scene.Count == 0, $"New scene… makes an empty scene and opens it ({k.ActiveScene})");
        Click("scene selector");
        Expect.That(Shown("scenes New scene") && Shown("scenes meadow") && Shown("scenes add meadow") && At("scenes New scene").Y < At("scenes meadow").Y,
            "the new scene is open, listed first; meadow with +");
        Click("scenes add meadow");
        Expect.That(studio.OpenScenes.Count == 2 && studio.OpenScenes[1] == "scenes/meadow.scene.json" && k.ActiveScene == "scenes/New scene.scene.json" && Shown("scenes remove meadow"),
            "+ adds meadow alongside");
        // dragging a row from meadow onto the new scene's header moves it there (one undoable step)
        Click("scene selector");
        Key(ViewKeys.H);
        var meadowDoc = k.Workspace.Scenes["scenes/meadow.scene.json"].Data;
        int meadowCount = meadowDoc.Count;
        string firstRoot = meadowDoc.Get(meadowDoc.Roots[0]).Name;
        Expect.That(Shown("scene New scene") && Shown("scene meadow"), "the hierarchy has a header per open scene");
        var firstRow = new Vector2(At("scene meadow").Center.X, At("scene meadow").Bottom + 2 + StudioShell.PanelRowH / 2);
        DragTo(firstRow, At("scene New scene").Center, true);
        Expect.That(k.Scene.Count > 0 && k.Scene.Get(k.Scene.Roots[0]).Name == firstRoot && meadowDoc.Count < meadowCount,
            $"dragging meadow's {firstRoot} onto New scene's header moves it there ({k.Scene.Count} in New scene)");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.Z }, c, null);
        Run(5);
        Expect.That(k.Scene.Count == 0 && meadowDoc.Count == meadowCount && meadowDoc.Get(meadowDoc.Roots[0]).Name == firstRoot, "Ctrl Z puts it back");
        Key(ViewKeys.H);
        Click("scene selector");
        Click("scenes remove meadow");
        Expect.That(studio.OpenScenes.Count == 1 && Shown("scenes add meadow"), "− takes it out again");
        Click("scenes remove New scene");
        Expect.That(studio.OpenScenes.Count == 1, "the last open scene stays");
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
        Key(ViewKeys.Ctrl | ViewKeys.K);
        studio.Frame(rest with { Typed = "pause" }, c, null);
        Run(2);
        Expect.That(studio.Chrome.Results.Any(f => f.Kind == FoundKind.Do && f.Label.Contains("Pause")), "Do: Pause or resume");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(5);
        Expect.That(studio.Showing == StudioShell.Menu.None, "Escape closes it");
        Key(ViewKeys.Ctrl | ViewKeys.K);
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

        // ---- the run pill: Pause (F2), Play/Stop (Ctrl P), Step (F3); Editor | Game (F4) ----
        bool paused = k.Live.Runtime.Paused;
        Click("pause");
        Expect.That(k.Live.Runtime.Paused != paused, "the run pill's Pause");
        Key(ViewKeys.F2);
        Expect.That(k.Live.Runtime.Paused == paused, "F2 too");
        int sent = studio.Commands.Sent.Count;
        Key(ViewKeys.Ctrl | ViewKeys.R);
        Expect.That(!studio.Commands.Sent.Skip(sent).Contains("restart scene"), "no Restart: Ctrl R does nothing (Stop, then Play)");
        Key(ViewKeys.Ctrl | ViewKeys.P);
        Expect.That(studio.Commands.Sent.Skip(sent).Contains("stop") && !studio.Running && Shown("play") && Shown("pause") && Shown("step") && !Shown("stop"),
            "Ctrl P stops: Pause · Play · Step");
        Expect.That(!studio.GameView && Shown("scene panel"), "stopping goes to the Editor");
        // Pause before Play: the run starts paused
        Key(ViewKeys.F2);
        Expect.That(!studio.Running && k.Live.Runtime.Paused, "stopped, F2 arms the pause");
        Key(ViewKeys.F2);
        Expect.That(!k.Live.Runtime.Paused, "and F2 again lets it go");
        Click("play");
        Expect.That(studio.Running && Shown("stop") && Shown("pause") && studio.GameView && !Shown("scene panel") && !Shown("tool select") && !Shown("scene selector") && !Shown("session panel"),
            "Play runs it and goes to Game: the corners and the tool pill gone, the run pill alone");
        var pill = At("run");
        Expect.That(MathF.Abs(pill.W - FocusChrome.RunW) < 0.5f && MathF.Abs(pill.H - FocusChrome.RunH) < 0.5f && MathF.Abs(pill.Center.X - 640) < 1 && pill.Y == m,
            $"the run pill: 232 × 83, top centre ({pill})");
        Expect.That(At("pause").Right < At("stop").X && At("stop").Right < At("step").X && At("editor").Y > At("stop").Bottom && At("editor").Right < At("game").X,
            "Pause · Stop · Step over Editor | Game");
        Expect.That(!Shown("invite") && !Shown("people"), "no people in Game");
        // the keys only while Alt is held (0.4 s)
        Expect.That(!Shown("key badge"), "no key badges by themselves");
        // running with your edits: no toast says them (edits never toast); the rest of this check reads toasts' words
        studio.Toasts.Quiet = null;
        Key(ViewKeys.F4);
        Expect.That(!studio.GameView && studio.Running && Shown("scene panel") && Shown("stop"), "F4: the Editor, still running");
        Key(ViewKeys.F4);
        Expect.That(studio.GameView, "and Game again");
        Click("editor");
        Expect.That(!studio.GameView, "the pill's Editor too");
        // Step: running, it pauses and steps
        sent = studio.Commands.Sent.Count;
        Key(ViewKeys.F3);
        Expect.That(studio.Commands.Sent.Skip(sent).Contains("step"), "F3 steps a frame");

        // ---- several selected (round 4): "3 objects · 2 Lamp, 1 Oak", a chip each, only what they all have ----
        Expect.That(k.Run("place \"prefabs/lamp.prefab.json\" in World at (-4, 0, 4)", Who.Script).Ok && k.Run("place \"prefabs/lamp.prefab.json\" in World at (-6, 0, 4)", Who.Script).Ok, "two lamps");
        k.Run("select World/Lamp World/Lamp2 World/Oak", Who.Script);
        Run(30);
        Expect.That(Shown("only World/Lamp") && Shown("only World/Lamp2") && Shown("only World/Oak") && !Shown("inspector name"),
            "several selected: a chip per object in the inspector's header");
        Expect.That(Shown("field Transform.localPosition.y") && !Shown("card Shape") && Shown("select only Shape"),
            "only the components they all have; Shape (the Oak's alone) named at the bottom");
        var lampA = k.Scene.FindPath("World/Lamp").Id; var lampB = k.Scene.FindPath("World/Lamp2").Id; var oakId = k.Scene.FindPath("World/Oak").Id;
        int undoable = k.History.Timeline.Count;
        Click("field Transform.localPosition.y");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
        studio.Frame(rest with { Typed = "2" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(5);
        Vector3 PosOf(ObjectId o) { k.Scene.Get(o).GetComponent("Transform").Get("localPosition").TryVector3(out var v); return v; }
        Expect.That(PosOf(lampA) == new Vector3(-4, 2, 4) && PosOf(lampB) == new Vector3(-6, 2, 4) && PosOf(oakId) == new Vector3(3, 2, 2),
            $"typing Y sets it on all three, each keeping its own X and Z ({PosOf(lampA)}, {PosOf(lampB)}, {PosOf(oakId)})");
        Expect.Equal(undoable + 1, k.History.Timeline.Count, "as one step");
        k.Run("undo", Who.Mouse);
        Run(5);
        Expect.That(PosOf(lampA).Y == 0 && PosOf(lampB).Y == 0 && PosOf(oakId).Y == 0, "one undo puts all three back");
        Click("only World/Lamp2");
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == lampB, "a chip narrows the selection to it");
        k.Run("select World/Lamp World/Lamp2 World/Oak", Who.Script);
        Run(10);
        Click("select only Shape");
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == oakId, "\"select only those\" selects the ones that have it");
        // Shift-click adds to the selection in the hierarchy (and takes out again)
        Key(ViewKeys.H);
        studio.Frame(rest with { Pointer = At("hierarchy World/Lamp").Center }, c, null);
        studio.Frame(rest with { Pointer = At("hierarchy World/Lamp").Center, Pressed = true, Released = true, Down = ViewKeys.Shift }, c, null);
        Run(5);
        Expect.That(k.Selection.Selected.Count == 2 && k.Selection.Selected.Contains(lampA) && k.Selection.Selected.Contains(oakId), "Shift-click adds a row");
        studio.Frame(rest with { Pointer = At("hierarchy World/Lamp").Center, Pressed = true, Released = true, Down = ViewKeys.Shift }, c, null);
        Run(5);
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == oakId, "and again takes it out");
        Key(ViewKeys.H);

        // ---- the kettle menu (round 4): the project, its rows, Theme, Keyboard shortcuts, Quit ----
        k.Run("select none", Who.Script);
        Run(10);
        Click("kettle menu");
        Expect.That(studio.Showing == StudioShell.Menu.Kettle && Shown("kettle panel") && At("kettle panel").Y > At("kettle menu").Bottom,
            "the kettle opens the project's menu under the scene corner");
        string[] rows = { "kettle switch project", "kettle project settings", "kettle build", "kettle preferences", "kettle theme", "kettle shortcuts", "kettle help", "kettle quit" };
        for (int i = 1; i < rows.Length; i++)
            Expect.That(Shown(rows[i]) && At(rows[i]).Y >= At(rows[i - 1]).Y, $"{rows[i]} after {rows[i - 1]}");
        Expect.That(At("kettle panel").W == 280, "the menu is 280 wide (EditorSpec 4.13)");
        Expect.That(!Shown("theme frost"), "the themes are in Theme ›, not the menu");
        Click("kettle theme");
        string[] themeRows = { "theme frost", "theme dark", "highlight blue", "panels glass" };
        for (int i = 0; i < themeRows.Length; i++)
            Expect.That(Shown(themeRows[i]) && At(themeRows[i]).X > At("kettle panel").Right && (i == 0 || At(themeRows[i]).Y > At(themeRows[i - 1]).Y),
                $"Theme › opens beside it: {themeRows[i]}");
        Click("theme dark");
        Expect.That(Theme.Current.Source == "builtin:dark", "Theme: Solid dark takes at once");
        Click("theme frost");
        Expect.That(Theme.Current.Source == "builtin:frost", "and Frost back");
        Expect.That(c.BackdropQuads > 0, "Frost's panels are glass over the blurred scene");
        // the highlight: five colours, white on each at 4.5:1 or more; one click, kept across themes
        foreach (var (name, hex) in Theme.Highlights)
        {
            float ratio = Theme.ContrastWithWhite(ThemeData.ParseColor(hex, name));
            Expect.That(ratio >= 4.5f, $"{name} {hex}: white on it is {ratio:F2}:1");
            Expect.That(Shown("highlight " + name.ToLowerInvariant()), $"{name} is offered");
        }
        var teal = ThemeData.ParseColor("#0B7F6F", "teal");
        Click("highlight teal");
        Expect.That(Theme.Accent == teal && Theme.Selection.r == teal.r && Theme.Selection.a < 1, "Highlight: teal for the accent and the selection");
        Click("theme dark");
        Expect.That(Theme.Accent == teal, "kept across a theme change");
        Click("theme frost");
        Click("highlight blue");
        Expect.That(Theme.Accent == ThemeData.ParseColor("#2270E8", "blue"), "blue back");
        Theme.HighlightChosen = null;
        Click("panels solid");
        Expect.That(Theme.SolidPanels && !Theme.Current.Glassy && Theme.Panel.a == 1, "Panels: Solid draws the glass panels opaque");
        Run(2);
        Expect.Equal(0, c.BackdropQuads, "and asks for no blur");
        Click("panels glass");
        Expect.That(!Theme.SolidPanels && Theme.Current.Glassy, "Glass back");
        Click("kettle shortcuts");
        Expect.That(studio.ShortcutsOpen && studio.Showing == StudioShell.Menu.None && Shown("shortcuts"), "Keyboard shortcuts opens its window over the game");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(5);
        Expect.That(!studio.ShortcutsOpen && !Shown("shortcuts"), "Esc closes it");
        Click("kettle menu");
        Click("kettle preferences");
        bool wasDefault = studio.SaveEditsByDefault, toldHost = !wasDefault;
        studio.SaveEditsChosen += on => toldHost = on;
        Expect.That(studio.Showing == StudioShell.Menu.Preferences && Shown("preferences save edits"), "Preferences opens with Save play mode edits");
        Click("preferences save edits");
        Expect.That(studio.SaveEditsByDefault == !wasDefault && toldHost == !wasDefault, "its switch flips the default, and the host is told to keep it");
        Click("preferences save edits");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(5);
        bool quit = false;
        studio.Quit = () => quit = true;
        Click("kettle menu");
        Click("kettle quit");
        Expect.That(quit && studio.Showing == StudioShell.Menu.None, "Quit asks the host to close");
        quit = false;
        studio.Frame(rest with { Down = ViewKeys.Ctrl | ViewKeys.Q, Hit = ViewKeys.Q }, c, null);
        Expect.That(quit, "Ctrl Q too");
        studio.Quit = null;

        // ---- the console (round 4): the pill's button and count, one toast per error, the window ----
        Expect.That(Shown("tool console") && At("tool console").X > At("tool scale").X && At("tool console").X < At("tool more").X,
            "the console's button sits in the pill, before ▾");
        Expect.Equal(0, studio.ConsoleErrors, "no errors yet");
        const string fault = "Horse 2.HorseGait threw in Update: NullReferenceException: Object reference not set to an instance of an object.; switched off, the game keeps running";
        Log.Warn(fault);
        Log.Info("  at Meadow.HorseGait.Step() in /p/scripts/HorseGait.cs:line 88\n  at Meadow.HorseGait.Update() in /p/scripts/HorseGait.cs:line 41\n  at Kettle.LiveScene.Call(Behaviour b) in /e/LiveScene.cs:line 578");
        Run(5);
        Expect.Equal(1, studio.ConsoleErrors, "a script's fault counts on the console's button");
        Expect.That(Shown("console toast") && At("console toast").Bottom < At("tool console").Y, "and shows one toast above the pill");
        Expect.Equal("NullReferenceException in HorseGait.Update · line 88 · Horse 2", studio.ConsoleToast?.Summary, "the toast: the exception, where, the line, the object");
        Click("console toast close");
        Log.Warn(fault);
        Run(5);
        Expect.That(studio.ConsoleToast == null && studio.ConsoleErrors == 2, "a repeat counts but makes no new toast");
        Log.Error("a lamp's light failed to load");
        Log.Info("the meadow's wind changed");
        Key(ViewKeys.C);
        Expect.That(studio.ConsoleOpen && Shown("console") && studio.ConsoleErrors == 0, "C opens the console window, and the look clears the count");
        Click("console kind Errors");
        Expect.That(Shown("console line 0") && Shown("console line 1") && !Shown("console line 2"), "Errors: the fault (its repeat folded) and the error");
        Click("console line 0");
        var chosen = studio.ConsoleChosen;
        Expect.That(chosen?.Exception == "NullReferenceException" && chosen.File == "HorseGait.cs" && chosen.Line == 88 && chosen.First.Count == 2,
            "choosing it shows the fault: its exception, the game's file and line, 2 of them");
        Expect.That(Shown("console open") && Shown("console select") && Shown("console stack fold"), "with Open HorseGait.cs:88, Select Horse 2 and the engine's frames folded");
        Click("console group");
        Expect.That(!studio.GroupRepeats && Shown("console line 2"), "Group repeats off: the repeat is a line of its own");
        Click("console group");
        Click("console kind Errors");
        Expect.That(studio.ConsoleKind == -1 && Shown("console line 3"), "the kind again: everything");
        // Select names the object: here the oak
        Log.Warn("Oak.Walker threw in FixedUpdate: InvalidOperationException: no ground; switched off, the game keeps running");
        Run(5);
        studio.ConsoleChosen = null;
        studio.ConsoleKind = 0;
        Run(5);
        for (int i = 0; studio.ConsoleChosen == null && Shown("console line " + i); i++)
        {
            Click("console line " + i);
            if (studio.ConsoleChosen?.Object != "Oak") studio.ConsoleChosen = null;
        }
        Click("console select");
        Expect.That(k.Selection.Selected.Count == 1 && k.Selection.Selected[0] == oakId && !studio.ConsoleOpen, "Select Oak selects it and closes the window");
        studio.ConsoleKind = -1;
        // Pause on errors: the next fault pauses the running game
        bool pausedOnError = false;
        if (k.Live?.Runtime is { } runtime && k.Run("resume", Who.Script).Ok && !runtime.Paused)
        {
            studio.PauseOnErrors = true;
            Log.Warn("Oak.Spinner threw in Update: ArgumentException: too fast; switched off, the game keeps running");
            Run(3);
            pausedOnError = runtime.Paused;
            Expect.That(pausedOnError, "Pause on errors pauses the game on the next fault");
            studio.PauseOnErrors = false;
        }
        Key(ViewKeys.C);
        Run(30);
        long bytes0 = Steady(studio, c, rest);
        Expect.That(bytes0 < 512, $"the console window open: {bytes0} B a frame");
        Click("console clear");
        Expect.That(!Shown("console line 0") && studio.ConsoleErrors == 0, "Clear empties it");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null);
        Run(5);
        Expect.That(!studio.ConsoleOpen && !Shown("console"), "Esc closes it");
        k.Run("select none", Who.Script);
        if (!pausedOnError) Note.Add("Pause on errors not tried: no running game here");

        // ---- the tool pill's second row (round 4): the View group, past the pill's width ----
        Run(5);
        Click("tool more");
        foreach (var view in new[] { "colliders", "navmesh", "wireframe", "gizmos", "speed", "fov" })
        {
            Expect.That(!Shown("tool " + view), $"{view} is off in the pill by default");
            Click("pill switch " + view);
        }
        Click("tool more");
        Expect.That(studio.Showing == StudioShell.Menu.None, "the menu closes");
        Expect.That(At("tool colliders").Y < At("tool move").Y - 20 && At("tool fov").Y == At("tool colliders").Y,
            "past its width the View tools go to a second row, above the first");
        Expect.That(At("tool more").Right - At("library").X <= FocusChrome.PillMaxW, $"the pill stays within {FocusChrome.PillMaxW} pt");
        Click("tool colliders");
        Expect.That(studio.ShowColliders, "Colliders draws every collider");
        float speed0 = studio.Camera.FlySpeed;
        Click("tool speed");
        Expect.That(studio.Camera.FlySpeed > speed0, $"Camera speed: the next step up ({speed0} → {studio.Camera.FlySpeed})");
        Click("tool fov");
        Expect.Equal(70f, studio.Camera.Fov, "Field of view: the next step up from 50°");
        Click("tool gizmos");
        Expect.That(studio.HideGizmos, "Gizmos hides the editor's marks in the world");
        long pillBytes = Steady(studio, c, rest);
        Expect.That(pillBytes < 512, $"two rows and the colliders drawn: {pillBytes} B a frame");
        Click("tool gizmos");
        Click("tool colliders");
        studio.Camera.Fov = SceneCamera.DefaultFov;
        studio.Camera.FlySpeed = speed0;
        Click("tool more");
        Click("pill reset");
        Click("tool more");
        Expect.That(!Shown("tool colliders") && At("tool move").Y > At("library").Y - 5, "Reset: one row again");

        // ---- Measure without the editor: it hides for about a second, then a toast compares the frame times ----
        Run(70);   // frames with the editor, to compare
        studio.MeasureWithoutEditor();
        Run(3);
        Expect.That(studio.Measuring && !Shown("tool more") && c.BackdropQuads == 0, "while measuring nothing of the editor is drawn (no glass, no blur)");
        long before0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 20; i++) studio.Frame(rest, c, null);
        long measureBytes = (GC.GetAllocatedBytesForCurrentThread() - before0) / 20;
        Expect.That(measureBytes == 0 && studio.Measuring, $"measuring allocates nothing: {measureBytes} B a frame");
        Run(80);
        Expect.That(!studio.Measuring && studio.GameAloneMs > 0 && studio.WithEditorMs > 0 && Shown("tool more"), $"then the editor is back ({studio.GameAloneMs} ms alone, {studio.WithEditorMs} ms with it)");
        Expect.That(studio.Toasts.Latest?.StartsWith("The game alone: ", StringComparison.Ordinal) == true, $"and a toast says how long a frame takes (\"{studio.Toasts.Latest}\")");

        // ---- a group's box covers all of it: a pine's trunk and crown, not the empty root's cube at its base ----
        k.Run("place prefabs/pine.prefab.json at (2, 0, 4) as BoxPine", Who.Script);
        Run(5);
        var pineBox = studio.BoxOnScreen(k.Scene.FindPath("BoxPine").Id);
        var crownBox = studio.BoxOnScreen(k.Scene.FindPath("BoxPine/Crown").Id);
        var trunkBox = studio.BoxOnScreen(k.Scene.FindPath("BoxPine/Trunk").Id);
        Expect.That(pineBox is { } pb && crownBox is { } cb && trunkBox is { } tb && pb.Y <= cb.Y + 0.5f && pb.Bottom >= tb.Bottom - 0.5f && pb.H > tb.H * 2,
            $"the pine's box covers its crown and trunk ({pineBox}; crown {crownBox}, trunk {trunkBox})");
        k.Run("delete BoxPine", Who.Script);
        Run(5);

        // ---- Ctrl Z undoes your own changes only; the agent's stay, and a toast says when it had changed yours ----
        string metal0 = k.Run("get World/Oak.Shape.metallic", Who.Check).Text, rough0 = k.Run("get World/Oak.Shape.roughness", Who.Check).Text;
        k.Run("set World/Oak.Shape.roughness 0.2", Who.Mouse);
        k.Run("set World/Oak.Shape.metallic 0.5", Who.Agent);
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.Z }, c, null); Run(5);
        Expect.Equal(rough0, k.Run("get World/Oak.Shape.roughness", Who.Check).Text, "Ctrl Z took back your change");
        Expect.Equal("0.5", k.Run("get World/Oak.Shape.metallic", Who.Check).Text, "not the agent's later one");
        Expect.That(studio.Toasts.Latest?.StartsWith("Undid: Oak · roughness", StringComparison.Ordinal) == true, $"the toast says what was undone (\"{studio.Toasts.Latest}\")");
        k.Run("set World/Oak.Shape.metallic 0.7", Who.Mouse);
        k.Run("set World/Oak.Shape.metallic 0.9", Who.Agent);
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.Z }, c, null); Run(5);
        Expect.Equal("0.5", k.Run("get World/Oak.Shape.metallic", Who.Check).Text, "yours is put back over the agent's later change");
        Expect.That(studio.Toasts.Latest?.StartsWith("The agent had changed it since", StringComparison.Ordinal) == true, $"and a toast says the agent had changed it (\"{studio.Toasts.Latest}\")");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.Shift | ShellKeys.Z }, c, null); Run(5);
        Expect.Equal("0.9", k.Run("get World/Oak.Shape.metallic", Who.Check).Text, "Ctrl Shift Z puts theirs back");
        studio.Heard("undo set Oak.Shape.color · bo had changed it since");   // the shared session's note
        Expect.Equal("Bo had changed it since · Ctrl Shift Z puts theirs back", studio.Toasts.Latest, "a shared session's undo-mine note is said as the local one");
        k.Run(metal0 == "(default)" ? "clear World/Oak.Shape.metallic" : "set World/Oak.Shape.metallic " + metal0, Who.Check);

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
        Key(ViewKeys.P);
        Click("asset prefabs/lamp.prefab.json");
        Run(60);
        bytes = Steady(studio, c, rest);
        Expect.That(bytes < 512, $"with the library and an asset's pane open: {bytes} B a frame");
        // the pane edits an asset's fields with `file set`, through History
        string lampFile = k.Workspace.Abs("prefabs/lamp.prefab.json");
        Click("pane Lamp/Post.Shape.metallic");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
        studio.Frame(rest with { Typed = "0.2" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(10);
        string Metal() => SceneFormat.Load(lampFile).FindPath("Lamp/Post").Components.First(x => x.Type == "Shape").Get("metallic")?.ToJson();
        Expect.Equal("0.2", Metal(), "the pane's field changed the prefab file");
        Expect.That(studio.Toasts.Latest?.Contains("metallic 0.6 → 0.2") == true, $"and the toast says so (\"{studio.Toasts.Latest}\")");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.Z }, c, null); Run(10);
        Expect.Equal("0.6", Metal(), "Ctrl Z puts it back");

        // ---- Open large: a list gets a summary and Open large, and opens in the library's wide window ----
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null); Run(30);
        k.Run("select World/Oak", Who.Script);
        k.Run("set World/Oak.Shape.waypoints [[0,0,0],[1,0,2],[3,0,1],[4,1,0]]", Who.Script);
        k.Run("set World/Oak.Shape.stops [{\"name\":\"gate\",\"wait\":1,\"sing\":true},{\"name\":\"well\",\"wait\":2,\"sing\":false}]", Who.Script);
        Run(10);
        if (!Shown("open large Shape.waypoints")) Click("card Shape");
        Expect.That(Shown("open large Shape.waypoints") && Shown("open large Shape.stops"), "a list's card line has Open large");
        Click("open large Shape.waypoints");
        Expect.Equal("World/Oak.Shape.waypoints", studio.LargeAddress?.Replace(k.Scene.FindPath("World/Oak").Id.ToString(), "World/Oak"), "it opens the field");
        Expect.That(studio.PinBottom && Shown("large 3") && Shown("large add") && Shown("large remove 0") && At("large 0").W > 500,
            "in the library's wide window, a row for each item");
        string Waypoints() => k.Run("get World/Oak.Shape.waypoints", Who.Check).Text.Replace(" ", "");
        Click("large 1");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
        studio.Frame(rest with { Typed = "5, 0, 5" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(10);
        Expect.Equal("[[0,0,0],[5,0,5],[3,0,1],[4,1,0]]", Waypoints(), "a row's field sets its item (a vector as x, y, z)");
        Click("large remove 0");
        Expect.That(k.Live == null || k.Live.SaveEditsChoices.Count == 0, "a click on the library's window doesn't reach the inspector's Save play mode edits under it");
        Expect.Equal("[[5,0,5],[3,0,1],[4,1,0]]", Waypoints(), "a row's x removes it");
        Expect.Equal("Oak · Waypoints: removed row 0", studio.Toasts.Latest, "the toast says it in words");
        Click("large add");
        Expect.Equal("[[5,0,5],[3,0,1],[4,1,0],[4,1,0]]", Waypoints(), "Add puts a copy of the last at the end");
        Expect.Equal("Oak · Waypoints: added row 3", studio.Toasts.Latest, "and the toast says so");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.Z }, c, null); Run(10);
        Expect.Equal("[[5,0,5],[3,0,1],[4,1,0]]", Waypoints(), "each change is one undo");
        bytes = Steady(studio, c, rest);
        Expect.That(bytes < 512, $"with a field open large: {bytes} B a frame");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null); Run(30);
        Expect.That(studio.LargeAddress == null && !studio.PinBottom, "Esc closes it");
        // a list of a nested class's rows is a table, a column for each member
        Click("open large Shape.stops");
        Expect.That(Shown("large 0.name") && Shown("large 1.wait") && At("large 0.wait").X > At("large 0.name").Right, "a list of rows is a table");
        Click("large 1.wait");
        studio.Frame(rest with { Keys = ShellKeys.Ctrl | ShellKeys.A }, c, null);
        studio.Frame(rest with { Typed = "7" }, c, null);
        studio.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Run(10);
        string Stops() => k.Run("get World/Oak.Shape.stops", Who.Check).Text.Replace(" ", "");
        Expect.Equal("[{\"name\":\"gate\",\"wait\":1,\"sing\":true},{\"name\":\"well\",\"wait\":7,\"sing\":false}]", Stops(), "a cell sets its member");
        Expect.Equal("Oak · Stops: well · Wait 2 → 7", studio.Toasts.Latest, "the toast names the row and the member");
        Expect.That(At("large 0.sing").W < 40 && At("large 0.wait").W <= 120 && At("large 0.name").W > 200, "on/off is a switch, a number a narrow field");
        Click("large 0.sing");
        Expect.Equal("[{\"name\":\"gate\",\"wait\":1,\"sing\":false},{\"name\":\"well\",\"wait\":7,\"sing\":false}]", Stops(), "the switch sets it");
        Expect.Equal("Oak · Stops: gate · Sing on → off", studio.Toasts.Latest, "in words");
        studio.Frame(rest with { Keys = ShellKeys.Escape }, c, null); Run(30);
        k.Run("clear World/Oak.Shape.waypoints", Who.Check);
        k.Run("clear World/Oak.Shape.stops", Who.Check);
        studio.Dispose();
        Note.Add("the 2026-12-19 shell, round 3: the scene and session corners growing into their panels, the tool pill with Library, Play's compact pill, the library (categories, tiles, an asset's pane, drag to place); round 4's labels above values, several selected, the kettle menu, the console, the pill's second row and Ctrl Z for your own changes, Open large; 0 B at rest");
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
