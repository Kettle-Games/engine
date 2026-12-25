using System.Numerics;
using System.Reflection;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The shells never end the editor: whatever is clicked, dragged, typed, deleted, undone or closed under
/// them, a frame draws without an exception, and after one that threw the next draws whole.</summary>
static class ReliabilityShellChecks
{
    // ---- the monkey: a seeded random user, on a small project with odd things in it ----

    /// <summary>The names, values and files nobody means to make and everybody ends up with.</summary>
    const string OddScene = """
        {
          "kettle": "scene", "version": 2, "name": "Odd",
          "objects": [
            {"$id": "0dd0000000000001", "name": "", "components": [{"$type": "Transform", "$id": "0dd0000000000101"}]},
            {"$id": "0dd0000000000002", "name": "\u202eעברית\u0007 \ud83d\ude00 a very long name that never seems to end, goes on past the panel and then some more", "components": [{"$type": "Transform", "$id": "0dd0000000000102", "localPosition": [1, 2]}]},
            {"$id": "0dd0000000000003", "name": "Gone script", "components": [{"$type": "Transform", "$id": "0dd0000000000103", "localRotation": ["a", null, 3]}, {"$type": "No.Such.Type", "$id": "0dd0000000000203", "speed": 3, "list": [1, 2, 3], "rows": [{"name": "a", "n": 1}, {"name": "b", "n": 2}], "nothing": null, "": 5}, {"$type": "Gone", "$id": "0dd0000000000303", "nothing": null}]},
            {"$id": "0dd0000000000004", "name": "Flat/Box", "components": [{"$type": "Transform", "$id": "0dd0000000000104", "localScale": [0, 0, 0]}, {"$type": "Collider", "$id": "0dd0000000000204", "shape": "Nonsense", "size": [-1, 0, 1e30]}]},
            {"$id": "0dd0000000000005", "name": "Far", "components": [{"$type": "Transform", "$id": "0dd0000000000105", "localPosition": [1e30, -1e30, 1e38]}, {"$type": "Shape", "$id": "0dd0000000000205", "mesh": "", "color": "not a colour"}]},
            {"$id": "0dd0000000000006", "name": "Field", "components": [{"$type": "Transform", "$id": "0dd0000000000106", "localPosition": [-32, 0, -32]}, {"$type": "Terrain", "$id": "0dd0000000000206", "data": "ground.terrain.json"}]}
          ]
        }
        """;

    internal static Kernel.Kernel OddProject(string name, bool noScene = false)
    {
        string dir = Paths.Scratch(name);
        KernelChecks.CopyMeadow(dir);
        if (noScene) File.WriteAllText(Path.Combine(dir, "kettle.project.json"), """{ "kettle": "project", "version": 2, "name": "Empty", "scenes": [], "prefabs": "prefabs" }""");
        File.WriteAllText(Path.Combine(dir, "scenes", "odd.scene.json"), OddScene);
        File.WriteAllText(Path.Combine(dir, "prefabs", "Noon.asset"), """{ "kettle": "asset", "type": "AtmosphereProfile", "fields": { "fogEnd": 900, "sunColor": "#FFE6BD", "rows": [{"name": "a", "n": 1}, {"name": "b", "n": 2}], "on": true, "empty": "", "none": null } }""");
        File.WriteAllText(Path.Combine(dir, "prefabs", "Broken.asset"), "{ \"kettle\": ");
        File.WriteAllText(Path.Combine(dir, "prefabs", "Half.prefab.json"), "{ \"kettle\": \"prefab\", \"version\": 2, \"objects\": [ {} ] }");
        File.WriteAllText(Path.Combine(dir, "prefabs", "Lone.mat.json"), "{ \"color\": \"\\ud800\", \"n\": 1e999 }");
        File.WriteAllBytes(Path.Combine(dir, "prefabs", "Zero.png"), Array.Empty<byte>());
        File.WriteAllText(Path.Combine(dir, ".hidden"), "");
        new Kettle.Terrain.TerrainData { Resolution = 33, Size = new Vector3(64, 16, 64) }.Save(Path.Combine(dir, "ground.terrain.json"));
        var k = Kernel.Kernel.Open(dir);
        var live = new LiveBridge(k, new Runtime { Deterministic = true });
        if (!noScene) live.Start();
        return k;
    }

    static Widgets Ui(IShell shell) => (Widgets)shell.GetType().GetField("ui", BindingFlags.NonPublic | BindingFlags.Instance).GetValue(shell);
    static readonly FieldInfo PlacedOf = typeof(Widgets).GetField("placed", BindingFlags.NonPublic | BindingFlags.Instance);

    static readonly string[] OddText = { "a", "-", "", " ", "1", "-0.5", "1,5", "NaN", "Infinity", "-Infinity", "1e999", "99999999999999999999", "\"", "\\", "[1, 2", "{}", "null", "\ud800", "😀", "שלום", "\u0007", "\0", "World/Oak", "Transform", "../..", "#", new string('w', 300) };

    static readonly string[] Outside =
    {
        "undo", "undo", "undo", "redo", "redo", "delete World/Oak", "delete World", "delete Sun", "delete Camera", "select World/Oak", "select World", "select Ground", "select Sun", "select Camera",
        "select World/Oak World/Ground Sun", "select none", "create \"\"", "create Thing", "create Thing in World with Shape", "rename World/Oak \"\"", "rename World/Oak \"a/b\"", "rename Thing \"\ud83d\ude00\"",
        "place prefabs/pine.prefab.json at (1, 0, 1)", "place prefabs/hero.prefab.json", "open scenes/odd.scene.json", "open scenes/meadow.scene.json", "close scenes/meadow.scene.json", "close scenes/odd.scene.json",
        "open scenes/odd.scene.json additive", "open scenes/meadow.scene.json additive", "play", "stop", "pause", "resume", "step", "set World/Oak.Transform.localPosition [1, 2, 3]", "delete Field", "remove World/Oak.Shape", "add World/Oak Light", "clear World/Oak.Transform.localPosition",
        "reparent World/Oak", "active World/Oak off", "file set prefabs/Noon.asset fields.fogEnd 100", "file delete prefabs/Noon.asset", "file move prefabs/pine.prefab.json prefabs/fir.prefab.json", "checkpoint \"one\"", "back \"one\"", "now set World/Oak.Transform.localPosition (5, 5, 5)",
    };

    static readonly (int w, int h)[] Sizes = { (1280, 720), (1280, 720), (1920, 1080), (800, 600), (640, 360), (300, 200), (120, 90), (1, 1), (0, 0), (3840, 400), (200, 1400) };

    /// <summary>What a monkey's run threw: each place once, with what led there.</summary>
    internal sealed class Found { public readonly Dictionary<string, string> Faults = new(); public volatile int Frames; public volatile string Now; }

    static void Fault(Found f, Exception e, int seed, int frame, string doing)
    {
        if (e is TargetInvocationException { InnerException: { } inner }) e = inner;
        string at = string.Join(" < ", (e.StackTrace ?? "").Split('\n').Where(l => l.Contains("Kettle.") && !l.Contains("Checks")).Take(3).Select(l => { l = l.Trim(); int i = l.LastIndexOf('\\'); int p = l.IndexOf('('); return l[3..Math.Max(3, p)] + (i > 0 ? " " + l[(i + 1)..] : ""); }));
        f.Faults.TryAdd(e.GetType().Name + " at " + at, $"seed {seed} frame {frame} ({doing}): {e.Message}\n{e.StackTrace}");
    }

    /// <summary>Drives a Studio for <paramref name="frames"/> frames from one seed.</summary>
    internal static void Monkey(Found found, int seed, int frames, UiCanvas[] canvases)
    {
        var r = new Random(seed);
        using var k = OddProject("monkey-" + seed, noScene: seed % 6 == 5);
        var log = new List<string>();
        IShell shell = null;
        string[] names = ShellCatalog.Names.Where(n => n != "start").ToArray();
        void Fresh()
        {
            shell?.Dispose();
            // the Studio mostly, any other shell now and then
            shell = r.Next(5) == 0 ? ShellCatalog.Make(names[r.Next(names.Length)], k) : new StudioShell(k) { Panels = r.Next(8) == 0 ? PanelMode.All : PanelMode.Focus, SaveEditsByDefault = r.Next(2) == 0, PinLeft = r.Next(2) == 0, PinRight = r.Next(3) == 0 };
        }
        Fresh();
        var c = canvases[0];
        c.Begin(1280, 720);
        var at = new Vector2(400, 300);
        bool held = false, right = false, middle = false;
        ViewKeys hold = ViewKeys.None;
        string doing = "";
        int again = 0;
        var spots = new List<KeyValuePair<string, Rect>>();
        for (int i = 0; i < frames; i++)
        {
            found.Frames++;
            var input = new ShellInput { Dt = r.Next(50) == 0 ? 0 : r.Next(40) == 0 ? 2 : 1 / 60f };
            var was = at;
            int act = r.Next(100);
            if (act < 45)
            {
                // to somewhere named (most of them), or anywhere
                spots.Clear();
                foreach (var s in (Dictionary<string, Rect>)PlacedOf.GetValue(Ui(shell))) spots.Add(s);
                if (spots.Count > 0 && r.Next(5) > 0)
                {
                    var s = spots[r.Next(spots.Count)];
                    doing = s.Key;
                    at = new Vector2(s.Value.X + s.Value.W * r.NextSingle(), s.Value.Y + s.Value.H * r.NextSingle());
                }
                else { at = new Vector2(r.NextSingle() * (c.Width + 40) - 20, r.NextSingle() * (c.Height + 40) - 20); doing = "anywhere"; }
            }
            // a pointer is always near the window, wherever a handle of something at 1e30 is drawn
            at = new Vector2(float.IsFinite(at.X) ? Math.Clamp(at.X, -50, c.Width + 50) : 0, float.IsFinite(at.Y) ? Math.Clamp(at.Y, -50, c.Height + 50) : 0);
            if (again > 0) { again--; at = was; act = 0; }   // the same thing again: what the first click opened, chose or closed
            else if (r.Next(6) == 0) again = r.Next(1, 4);
            input.Pointer = at; input.Delta = at - was;
            if (act < 40 && !held) { input.Pressed = held = true; if (r.Next(3) > 0) { input.Released = true; held = false; } }
            else if (held && r.Next(3) == 0) { input.Released = true; held = false; }
            input.Held = held || input.Pressed;
            if (r.Next(30) == 0) right = !right;
            if (r.Next(60) == 0) middle = !middle;
            input.RightHeld = right; input.MiddleHeld = middle;
            if (r.Next(12) == 0) input.Wheel = r.Next(-5, 6);
            if (r.Next(15) == 0) hold = r.Next(2) == 0 ? ViewKeys.None : (ViewKeys)(1 << r.Next(27));
            input.Down = hold;
            if (r.Next(12) == 0) { input.Hit = (ViewKeys)(1 << r.Next(27)); input.Down |= input.Hit; }
            if (r.Next(12) == 0) input.Keys = (ShellKeys)(1 << r.Next(15)) | (r.Next(3) == 0 ? ShellKeys.Ctrl : 0) | (r.Next(4) == 0 ? ShellKeys.Shift : 0);
            if (r.Next(8) == 0) input.Typed = OddText[r.Next(OddText.Length)];
            if (r.Next(12) == 0) input.Keys |= ShellKeys.Enter;
            if (r.Next(60) == 0) { input.Fingers = 2; input.Finger2 = at + new Vector2(r.Next(200), 5); }
            if (r.Next(150) == 0) { var size = Sizes[r.Next(Sizes.Length)]; c = canvases[r.Next(canvases.Length)]; c.Begin(size.w, size.h); }
            if (r.Next(150) == 0) { c = canvases[0]; c.Begin(1280, 720); }
            if (r.Next(400) == 0) Fresh();
            if (shell is StudioShell studio && r.Next(60) == 0) Rearrange(studio, r);
            if (r.Next(25) == 0)
            {
                string line = Outside[r.Next(Outside.Length)];
                doing += " | " + line;
                try { k.Run(line, r.Next(3) == 0 ? Who.Agent : Who.Script); } catch (Exception e) { Fault(found, e, seed, i, "the kernel itself: " + line); }
            }
            if (r.Next(200) == 0) Log.Warn(OddText[r.Next(OddText.Length)]);
            found.Now = $"seed {seed} frame {i} on {c.PixelWidth} x {c.PixelHeight} ({shell.Name}; {doing}; hit {input.Hit}, keys {input.Keys})";
            try { shell.Frame(input, c, null); }
            catch (Exception e) { Fault(found, e, seed, i, doing); }
            if (r.Next(10) == 0 && k.Live is { Running: true, Paused: false })
                try { k.Live.Runtime.Tick(1 / 60f); } catch (Exception e) { Fault(found, e, seed, i, "the game itself"); }
        }
        try { shell.Dispose(); } catch (Exception e) { Fault(found, e, seed, frames, "disposing"); }
    }

    /// <summary>Opens or closes a window, so every one of them gets its share of clicks.</summary>
    static void Rearrange(StudioShell s, Random r)
    {
        switch (r.Next(14))
        {
            case 0: s.PinBottom = true; s.ConsoleOpen = false; break;
            case 1: s.ConsoleOpen = true; s.PinBottom = false; break;
            case 2: s.PinBottom = s.ConsoleOpen = false; break;
            case 3: s.Showing = StudioShell.Menu.None; break;
            case 4: s.Showing = (StudioShell.Menu)r.Next(10); break;
            case 5: s.OpenChanges(); break;
            case 6: s.PinLeft = !s.PinLeft; break;
            case 7: s.PinRight = !s.PinRight; break;
            case 8: s.Panels = s.Panels == PanelMode.All ? PanelMode.Focus : PanelMode.All; break;
            case 9: s.BottomTab = r.Next(4); break;
            case 10: s.LibraryList = !s.LibraryList; break;
            case 11: s.ShowColliders = !s.ShowColliders; break;
            case 12: s.UseBrush(new[] { "raise", "set-height", "paint", "scatter", "grass", "clone" }[r.Next(6)]); break;
            case 13: s.SelectOnly = s.LocalAxes = false; break;
        }
    }

    static UiCanvas[] Canvases() => new[] { EditorChecks.CanvasAt(1, out _), EditorChecks.CanvasAt(1.5f, out _), EditorChecks.CanvasAt(2, out _) };

    [Check("reliability-monkey", Order = 90)]
    static void MonkeyCheck()
    {
        // KETTLE_MONKEY="from count frames": more seeds than the check's few
        var asked = (Environment.GetEnvironmentVariable("KETTLE_MONKEY") ?? "1 4 700").Split(' ').Select(int.Parse).ToArray();
        var found = new Found();
        var canvases = Canvases();
        // on a thread of its own, so a frame that never ends fails the check instead of hanging the suite
        Exception broke = null;
        var run = new Thread(() =>
        {
            try { for (int s = 0; s < asked[1]; s++) Monkey(found, asked[0] + s, asked[2], canvases); }
            catch (Exception e) { broke = e; }
        }) { IsBackground = true };
        run.Start();
        for (int at = -1; !run.Join(60000); at = found.Frames)
            Expect.That(found.Frames != at, "a frame never ended: " + found.Now);
        Theme.Use(ThemeData.Load("frost"));
        if (broke != null) throw broke;
        Note.Add($"{found.Frames} frames, {asked[1]} seeds");
        Expect.That(found.Faults.Count == 0, $"{found.Faults.Count} faults:\n" + string.Join("\n\n", found.Faults.Select(f => f.Key + "\n  " + f.Value)));
    }

    // ---- each fault the monkey (or a reading) found, on its own ----

    static void Frames(IShell shell, UiCanvas c, int n = 3, Vector2? at = null)
    {
        for (int i = 0; i < n; i++) shell.Frame(new ShellInput { Pointer = at ?? new(-1, -1), Dt = 1 / 30f }, c, null);
    }

    static void Click(IShell shell, UiCanvas c, Vector2 at)
    {
        shell.Frame(new ShellInput { Pointer = at, Dt = 1 / 30f }, c, null);
        shell.Frame(new ShellInput { Pointer = at, Dt = 1 / 30f, Pressed = true, Held = true }, c, null);
        shell.Frame(new ShellInput { Pointer = at, Dt = 1 / 30f, Released = true }, c, null);
    }

    static void Click(IShell shell, UiCanvas c, string id) => Click(shell, c, (shell.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen")).Center);

    /// <summary>Every window of the Studio, opened from scratch.</summary>
    static readonly (string name, Action<StudioShell, Kernel.Kernel> open)[] Windows =
    {
        ("panels", (s, k) => { s.PinLeft = s.PinRight = true; k.Run("select World/Oak", Who.Check); }),
        ("scene settings", (s, k) => { s.PinRight = true; k.Run("select none", Who.Check); }),
        ("many selected", (s, k) => { s.PinRight = true; k.Run("select World/Oak Sun Camera", Who.Check); }),
        ("gone script", (s, k) => { s.PinLeft = s.PinRight = true; k.Run("open scenes/odd.scene.json", Who.Check); k.Run("select \"Gone script\"", Who.Check); }),
        ("library", (s, k) => s.PinBottom = true),
        ("library asset", (s, k) => { s.PinBottom = true; s.LibraryAsset = "prefabs/Noon.asset"; }),
        ("library prefab", (s, k) => { s.PinBottom = true; s.LibraryAsset = "prefabs/pine.prefab.json"; s.LibraryList = true; }),
        ("console", (s, k) => { s.ConsoleOpen = true; Log.Warn("Oak.Walker threw in Update: NullReferenceException: Object reference; switched off, the game keeps running"); Log.Info("  at Meadow.Walker.Update() in /p/Walker.cs:line 8\n  at Kettle.LiveScene.Call(Behaviour b) in /e/LiveScene.cs:line 578"); Log.Warn("a line"); }),
        ("changes", (s, k) => s.OpenChanges()),
        ("kettle menu", (s, k) => s.Showing = StudioShell.Menu.Kettle),
        ("scenes menu", (s, k) => s.Showing = StudioShell.Menu.Scenes),
        ("search", (s, k) => s.Showing = StudioShell.Menu.Search),
        ("history", (s, k) => { k.Run("rename World/Oak Elm", Who.Mouse); k.Run("rename World/Elm Oak", Who.Mouse); s.Showing = StudioShell.Menu.History; }),
        ("tools menu", (s, k) => s.Showing = StudioShell.Menu.Tools),
        ("add menu", (s, k) => { s.PinLeft = true; s.Showing = StudioShell.Menu.Add; }),
        ("people menu", (s, k) => s.Showing = StudioShell.Menu.People),
        ("camera menu", (s, k) => s.Showing = StudioShell.Menu.Camera),
        ("preferences", (s, k) => s.Showing = StudioShell.Menu.Preferences),
        ("developer project", (s, k) => { s.Panels = PanelMode.All; s.BottomTab = 0; k.Run("select World/Oak", Who.Check); }),
        ("developer console", (s, k) => { s.Panels = PanelMode.All; s.BottomTab = 1; }),
        ("developer changes", (s, k) => { s.Panels = PanelMode.All; s.BottomTab = 2; }),
        ("developer history", (s, k) => { s.Panels = PanelMode.All; s.BottomTab = 3; }),
    };

    [Check("reliability-click-twice", Order = 90, Slow = true)]
    static void ClickTwice()
    {
        // what a frame decided before a click (the open asset, the chosen line, the menu showing) is gone after it: every
        // widget of every window clicked three times running
        var found = new Found();
        var c = EditorChecks.CanvasAt(1, out _);
        int clicked = 0;
        try
        {
            foreach (var (name, open) in Windows)
            {
                using var k = OddProject("click-twice");
                var ids = new List<string>();
                using (var first = new StudioShell(k) { Panels = PanelMode.Focus })
                {
                    open(first, k);
                    Frames(first, c, 12);
                    ids.AddRange(((Dictionary<string, Rect>)PlacedOf.GetValue(Ui(first))).Keys);
                }
                foreach (var id in ids)
                {
                    if (id is "play" or "stop" or "step") continue;
                    using var s = new StudioShell(k) { Panels = PanelMode.Focus };
                    try
                    {
                        k.Run("open scenes/meadow.scene.json", Who.Check);
                        open(s, k);
                        Frames(s, c, 8);
                        if (s.Find(id) is not { } r) continue;
                        clicked++;
                        for (int i = 0; i < 3; i++) Click(s, c, r.Center);
                        Frames(s, c);
                    }
                    catch (Exception e) { Fault(found, e, 0, 0, name + ": " + id); }
                }
            }
        }
        finally { Theme.Use(ThemeData.Load("frost")); }
        Note.Add($"{clicked} widgets");
        Expect.That(found.Faults.Count == 0, $"{found.Faults.Count} faults:\n" + string.Join("\n\n", found.Faults.Select(f => f.Key + "\n  " + f.Value)));
    }

    [Check("reliability-console-line-twice", Order = 90)]
    static void ConsoleLineTwice()
    {
        using var k = OddProject("console-line-twice");
        using var s = new StudioShell(k) { Panels = PanelMode.Focus, ConsoleOpen = true };
        var c = EditorChecks.CanvasAt(1, out _);
        Log.Warn("one line");
        Frames(s, c);
        var row = ((Dictionary<string, Rect>)PlacedOf.GetValue(Ui(s))).First(p => p.Key.StartsWith("console line", StringComparison.Ordinal)).Value;
        var line = new Vector2(row.X + 60, row.Center.Y);   // left of the pane it opens
        Click(s, c, line);
        Expect.That(s.ConsoleChosen != null, "a click chooses the line");
        Click(s, c, line);
        Expect.That(s.ConsoleChosen == null, "a second click lets go of it");
    }

    [Check("reliability-no-scene", Order = 90)]
    static void NoScene()
    {
        // a project with no scene open: every window of every shell draws
        using var k = OddProject("no-scene", noScene: true);
        Expect.That(k.ActiveScene == null, "no scene is open");
        var c = EditorChecks.CanvasAt(1, out _);
        var found = new Found();
        foreach (var (name, open) in Windows)
        {
            if (name == "gone script") continue;   // it opens one
            using var s = new StudioShell(k) { Panels = PanelMode.Focus };
            open(s, k);
            try { Frames(s, c, 12); Frames(s, c, 3, new Vector2(1200, 300)); }
            catch (Exception e) { Fault(found, e, 0, 0, name); }
        }
        foreach (var other in ShellCatalog.Names.Where(n => n != "start"))
            using (var s = ShellCatalog.Make(other, k))
                try { Frames(s, c, 5); Click(s, c, s.ViewRect.Center); s.Frame(new ShellInput { Hit = ViewKeys.F, Down = ViewKeys.F }, c, null); }
                catch (Exception e) { Fault(found, e, 0, 0, other); }
        Expect.That(found.Faults.Count == 0, $"{found.Faults.Count} faults:\n" + string.Join("\n\n", found.Faults.Select(f => f.Key + "\n  " + f.Value)));
    }

    [Check("reliability-tiny-window", Order = 90)]
    static void TinyWindow()
    {
        // a window dragged down to nothing (or opened in a corner), the pointer over each button for its tooltip
        using var k = OddProject("tiny-window");
        var c = EditorChecks.CanvasAt(1, out _);
        var found = new Found();
        Log.Info("");   // an empty line in the console
        foreach (var (w, h) in new[] { (0, 0), (1, 1), (60, 40), (150, 120), (300, 200), (360, 380), (1280, 90) })
            foreach (var (name, open) in Windows)
            {
                using var s = new StudioShell(k) { Panels = PanelMode.Focus };
                k.Run("open scenes/meadow.scene.json", Who.Check);
                open(s, k);
                Log.Info("");
                c.Begin(w, h);
                try
                {
                    Frames(s, c, 8);
                    foreach (var r in ((Dictionary<string, Rect>)PlacedOf.GetValue(Ui(s))).Values.ToArray()) Frames(s, c, 1, r.Center);
                }
                catch (Exception e) { Fault(found, e, 0, 0, $"{name} at {w} x {h}"); }
            }
        c.Begin(1280, 720);
        Expect.That(found.Faults.Count == 0, $"{found.Faults.Count} faults:\n" + string.Join("\n\n", found.Faults.Select(f => f.Key + "\n  " + f.Value)));
    }

    [Check("reliability-far-away", Order = 90)]
    static void FarAway()
    {
        // framing an object a slip of the keyboard put at 1e30: the grid's lines are counted, not summed for ever
        using var k = OddProject("far-away");
        k.Run("open scenes/odd.scene.json", Who.Check);
        k.Run("select Far", Who.Check);
        var c = EditorChecks.CanvasAt(1, out _);
        foreach (var name in ShellCatalog.Names.Where(n => n != "start"))
        {
            Exception broke = null;
            var run = new Thread(() =>
            {
                try
                {
                    using var s = ShellCatalog.Make(name, k);
                    Frames(s, c);
                    foreach (bool top in new[] { false, true })
                    {
                        if (s.Camera != null) s.Camera.TopDown = top;
                        s.Frame(new ShellInput { Pointer = new(-1, -1), Hit = ViewKeys.F, Down = ViewKeys.F, Dt = 1 / 30f }, c, null);
                        Frames(s, c, 20);
                    }
                }
                catch (Exception e) { broke = e; }
            }) { IsBackground = true };
            run.Start();
            Expect.That(run.Join(60000), $"{name}: a frame ends");
            if (broke != null) throw new CheckFailed($"{name}: {broke}");
        }
    }

    [Check("reliability-terrain-gone", Order = 90)]
    static void TerrainGone()
    {
        // the brush in hand: its wheel in a small window, then its terrain deleted, by someone else, under it
        using var k = OddProject("terrain-gone");
        k.Run("open scenes/odd.scene.json", Who.Check);
        var c = EditorChecks.CanvasAt(1, out _);
        using var s = new StudioShell(k) { Panels = PanelMode.Focus };
        Frames(s, c);
        s.UseBrush("set-height");
        Expect.Equal("set-height", s.Brush, "the brush is in hand");
        var tab = new ShellInput { Pointer = new(100, 60), Down = ViewKeys.Tab, Dt = 1 / 30f };
        c.Begin(300, 200);
        for (int i = 0; i < 3; i++) s.Frame(tab, c, null);
        Expect.That(s.BrushWheelOpen, "the wheel is open");
        c.Begin(1280, 720);
        Frames(s, c);
        s.UseBrush("set-height");
        s.Camera.Pivot = Vector3.Zero;
        var at = new Vector2(500, 420);
        Frames(s, c, 3, at);
        Click(s, c, "brush pick");
        Frames(s, c, 3, at);
        Expect.That(k.Run("delete Field", Who.Agent).Ok, "the terrain is deleted");
        s.Frame(new ShellInput { Pointer = at, Dt = 1 / 30f, Pressed = true, Held = true }, c, null);
        Frames(s, c, 3, at);
        Expect.Equal(null, s.Brush, "the brush went with its terrain");
        Click(s, c, at);
        Expect.That(!k.Terrain.Drawing, "no stroke is left open");
    }

    [Check("reliability-typed-text", Order = 90)]
    static void TypedText()
    {
        // what's typed or pasted reaches the kernel as that text: a Windows path, a tab, half an emoji
        string[] typed = { @"C:\Users\me", @"a\q", "tab\there", "\u0007", "\ud800", "end\\", "\u2028" };
        using var k = OddProject("typed-text");
        k.Run("create Note", Who.Check);
        foreach (var t in typed)
        {
            Expect.That(k.Run("checkpoint " + Lines.Quote(t), Who.Check).Ok, $"a version can be called {System.Text.Json.JsonSerializer.Serialize(t)}");
            Expect.That(k.History.Checkpoints.ContainsKey(t == "\ud800" ? "\ufffd" : t), "by that name");
        }
        // half a list typed into a field that holds one is refused, not thrown
        k.Run("open scenes/odd.scene.json", Who.Check);
        k.Run("select \"Gone script\"", Who.Check);
        var c = EditorChecks.CanvasAt(1, out _);
        int refused = 0;
        foreach (var t in new[] { "[1, 2", "{\"a\"", "\"\\q\"", "\\", "," })
            {
                using var s = new StudioShell(k) { Panels = PanelMode.Focus };
                Frames(s, c, 20);
                if (s.Find("field Gone.nothing") == null) Click(s, c, "card Gone");
                Frames(s, c);
                var at = (s.Find("field Gone.nothing") ?? throw new CheckFailed("the field")).Center;
                Click(s, c, at);
                s.Frame(new ShellInput { Pointer = at, Dt = 1 / 30f, Typed = t, Keys = ShellKeys.Enter }, c, null);
                if (s.Commands.LastAnswer.EndsWith("isn't JSON", StringComparison.Ordinal)) refused++;
                Frames(s, c);
            }
        using (var s = new StudioShell(k) { Panels = PanelMode.Focus, PinBottom = true, LibraryAsset = "prefabs/Noon.asset" })
        {
            Frames(s, c, 20);
            var at = (s.Find("pane fogEnd") ?? throw new CheckFailed("the asset's field")).Center;
            Click(s, c, at);
            s.Frame(new ShellInput { Pointer = at, Dt = 1 / 30f, Typed = "[1, 2", Keys = ShellKeys.Enter }, c, null);
            if (s.Commands.LastAnswer.EndsWith("isn't JSON", StringComparison.Ordinal)) refused++;
        }
        Expect.Equal(4, refused, "half a list, an object or a text is refused as such");
    }

    [Check("reliability-camera-too-wide", Order = 90)]
    static void CameraTooWide()
    {
        // framing things further across than a float holds leaves the camera where it was, and the next framing works
        var cam = new SceneCamera { Distance = 18 };
        var view = new Rect(0, 0, 1280, 720);
        void Run() { for (int i = 0; i < 20; i++) cam.Update(new ShellInput { Pointer = new(-1, -1), Dt = 1 / 30f }, view, 1280, 720, false, false); }
        cam.Frame(new Vector3(1e30f), float.PositiveInfinity);
        Run();
        cam.Frame(Vector3.Zero, 3e38f);
        Run();
        cam.Frame(new Vector3(float.NaN), 1);
        Run();
        Expect.Equal(18f, cam.Distance, "still where it was");
        cam.Frame(Vector3.One, 1);
        Run();
        Expect.That(cam.Pivot == Vector3.One && cam.ScreenOf(Vector3.One) is { } s && Vector2.Distance(s, view.Center) < 1, "and frames the next thing");
    }

    [Check("reliability-half-emoji", Order = 90)]
    static void HalfEmoji()
    {
        // Backspace after an emoji takes all of it: half of one can't be written to any file
        using var k = OddProject("half-emoji");
        k.Run("select World/Oak", Who.Check);
        var c = EditorChecks.CanvasAt(1, out _);
        using var s = new StudioShell(k) { Panels = PanelMode.Focus, SaveEditsByDefault = true };
        Frames(s, c, 20);
        var at = (s.Find("inspector name") ?? throw new CheckFailed("the name's field")).Center;
        Click(s, c, at);
        var rest = new ShellInput { Pointer = at, Dt = 1 / 30f };
        s.Frame(rest with { Typed = "Oak\ud83d\ude00\ud83d\ude00\ud800" }, c, null);
        s.Frame(rest with { Keys = ShellKeys.Backspace }, c, null);
        s.Frame(rest with { Keys = ShellKeys.Backspace }, c, null);
        Expect.Equal("Oak\ud83d\ude00", Ui(s).Draft, "a whole one is left");
        s.Frame(rest with { Keys = ShellKeys.Enter }, c, null);
        Expect.That(k.NameOf(k.Selection.Selected[0]) == "Oak\ud83d\ude00", $"and it is the name ({k.NameOf(k.Selection.Selected[0])}; {s.Commands.LastAnswer})");
    }

    [Check("reliability-bad-files", Order = 90)]
    static void BadFiles()
    {
        // a file half written, or written by something else, opened in the library: "Can't read it", not a throw
        string[] texts =
        {
            "", "null", "[]", "[1, 2", "5", "{}", "{\"name\": 5}", "{\"name\": \"\\ud800\"}", "{\"color\": \"\\ud800\", \"n\": 1e999}", "{\"fields\": 3}", "{\"type\": \"\\ud800\", \"fields\": {\"a\": [1, 2, {\"b\": null}]}}",
            "{\"kettle\": \"prefab\", \"version\": 2, \"objects\": [{}]}", "{\"kettle\": \"prefab\", \"version\": 2, \"objects\": 7}", "{\"kettle\": \"prefab\", \"version\": 2, \"objects\": [5, null]}",
            "{\"kettle\": \"prefab\", \"version\": \"x\", \"objects\": []}", "{\"kettle\": \"prefab\", \"version\": 2, \"objects\": [{\"$id\": \"zz\", \"name\": 4, \"components\": {}}]}",
            "{\"kettle\": \"prefab\", \"version\": 2, \"objects\": [{\"$id\": \"0dd0000000000001\", \"name\": \"a\", \"components\": [{\"$type\": 5}, 3]}, {\"$id\": \"0dd0000000000001\", \"name\": \"b\", \"parent\": \"0dd0000000000009\"}]}",
        };
        var found = new Found();
        var c = EditorChecks.CanvasAt(1, out _);
        string dir = Paths.Scratch("bad-files");
        KernelChecks.CopyMeadow(dir);
        string[] ends = { ".prefab.json", ".mat.json", ".asset" };
        for (int i = 0; i < texts.Length; i++) foreach (var end in ends) File.WriteAllText(Path.Combine(dir, "prefabs", $"bad{i}{end}"), texts[i]);
        using var k = Kernel.Kernel.Open(dir);
        using var s = new StudioShell(k) { Panels = PanelMode.Focus, PinBottom = true };
        try { Frames(s, c, 20); } catch (Exception e) { Fault(found, e, 0, 0, "the tiles"); }
        for (int i = 0; i < texts.Length; i++)
            foreach (var end in ends)
                try { s.PinBottom = true; s.LibraryAsset = $"prefabs/bad{i}{end}"; Frames(s, c, 4); }
                catch (Exception e) { Fault(found, e, 0, i, end + " " + texts[i]); }
        Expect.That(found.Faults.Count == 0, $"{found.Faults.Count} faults:\n" + string.Join("\n\n", found.Faults.Select(f => f.Key + "\n  " + f.Value)));
    }

    // ---- after a frame that threw ----

    /// <summary>A picture source that throws when told to: from the middle of the library's clipped, scrolled tiles.</summary>
    sealed class Bomb : IPictureSource, IPictureAtlas
    {
        public bool Armed;
        void Tick() { if (Armed) { Armed = false; throw new InvalidOperationException("injected"); } }
        public bool TryGet(string key, out int slot) { Tick(); slot = -1; return false; }
        public bool TryGetWide(string key, out int slot) { Tick(); slot = -1; return false; }
        public int PictureSlots => 1;
        public int WideSlots => 1;
        public Rect PictureUv(int slot) => default;
        public Rect WidePictureUv(int slot) => default;
        public void SetPicture(int slot, ReadOnlySpan<byte> px) { }
        public void SetWidePicture(int slot, ReadOnlySpan<byte> px) { }
    }

    static byte[] Drawn(UiCanvas c)
    {
        var v = System.Runtime.InteropServices.MemoryMarshal.AsBytes(c.Vertices).ToArray();
        var b = new List<byte>(v);
        foreach (var batch in c.Batches) b.AddRange(System.Text.Encoding.ASCII.GetBytes($"{batch.First} {batch.Count} {batch.Clip}\n"));
        return b.ToArray();
    }

    [Check("reliability-after-a-throw", Order = 90)]
    static void AfterAThrow()
    {
        using var k = OddProject("after-a-throw");
        var c = EditorChecks.CanvasAt(1, out _);
        var bomb = new Bomb();
        c.Pictures = bomb; c.PictureAtlas = bomb;
        var rest = new ShellInput { Pointer = new(-1, -1), Dt = 1 / 30f };
        void Throws(StudioShell s, in ShellInput i, string what)
        {
            try { s.Frame(i, c, null); } catch (InvalidOperationException e) when (e.Message == "injected") { return; }
            throw new CheckFailed(what + ": the frame was meant to throw");
        }

        // the picture after is the picture before, whatever was open on the canvas and in the widgets
        foreach (var (name, open) in Windows.Where(w => w.name.StartsWith("library", StringComparison.Ordinal)))
        {
            using var s = new StudioShell(k) { Panels = PanelMode.Focus };
            open(s, k);
            Frames(s, c, 400);
            var before = Drawn(c);
            bomb.Armed = true;
            Throws(s, rest, name);
            s.Frame(rest, c, null);
            Expect.That(before.AsSpan().SequenceEqual(Drawn(c)), $"{name}: the frame after draws what the one before did");
        }

        // the frame a click, a drag or a typed word ended in threw: nothing is left held
        using (var s = new StudioShell(k) { Panels = PanelMode.Focus, SaveEditsByDefault = true, PinLeft = true })
        {
            k.Run("select World/Oak", Who.Check);
            Frames(s, c, 30);
            s.Camera.FrameObjects(k.Scene, k.Selection.Selected, instant: true);
            Frames(s, c, 3);
            // a gizmo drag whose release was lost
            var x = (s.Find("move x") ?? throw new CheckFailed("the oak's handles are on screen")).Center;
            s.Frame(rest with { Pointer = x }, c, null);
            s.Frame(rest with { Pointer = x, Pressed = true, Held = true }, c, null);
            s.Frame(rest with { Pointer = x + new Vector2(30, 0), Held = true }, c, null);
            Expect.Equal("dragging", s.DragState, "the handle is held");
            s.Versions.CheckpointLine = () => throw new InvalidOperationException("injected");
            s.Showing = StudioShell.Menu.History;
            Throws(s, rest with { Pointer = x + new Vector2(30, 0), Released = true }, "the release");
            s.Versions.CheckpointLine = () => null;
            s.Showing = StudioShell.Menu.None;
            int sent = s.Commands.Sent.Count;
            Frames(s, c, 3, x + new Vector2(90, 40));
            Expect.Equal("", s.DragState, "the handle was let go");
            Expect.That(!s.Commands.Sent.Skip(sent).Any(l => l.StartsWith("set ", StringComparison.Ordinal) || l.StartsWith("now ", StringComparison.Ordinal)), "and nothing moves by itself");
            // a hierarchy row let go of while its panel was away
            var row = (s.Find("hierarchy Sun") ?? throw new CheckFailed("the sun's row")).Center;
            s.Frame(rest with { Pointer = row, Pressed = true, Held = true }, c, null);
            for (int i = 0; i < 3; i++) s.Frame(rest with { Pointer = row + new Vector2(0, 10 * i), Held = true }, c, null);
            Expect.Equal("row", s.DragState, "the row follows the pointer");
            s.PinLeft = false;
            for (int i = 0; i < 30; i++) s.Frame(rest with { Pointer = row, Held = true }, c, null);
            s.Frame(rest with { Pointer = row, Released = true }, c, null);
            Frames(s, c, 2, new Vector2(600, 300));
            Expect.Equal("", s.DragState, "and is let go with the button");
        }
    }
}
