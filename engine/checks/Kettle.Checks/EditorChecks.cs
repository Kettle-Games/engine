using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Level;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The editor lane: UI scale, the scene view's camera controls, themes. Both shells run in-process on a
/// copy of Meadow with a canvas and no GPU.</summary>
static partial class EditorChecks
{
    internal sealed class Rig : IDisposable
    {
        public readonly Kernel.Kernel K;
        public Rig(string name)
        {
            string dir = Paths.Scratch(name);
            KernelChecks.CopyMeadow(dir);
            K = Kernel.Kernel.Open(dir);
            new LiveBridge(K, new Runtime { Deterministic = true }).Start();
        }
        public void Dispose() => K.Dispose();
    }

    internal static readonly ShellInput Idle = new() { Pointer = new(-1, -1) };

    internal static UiCanvas CanvasAt(float scale, out UiFont font, ShellForm? form = null)
    {
        var f = form ?? ShellForm.Desktop;
        font = Theme.BakeFont(scale);
        var c = new UiCanvas(font, scale) { RecordOverflows = true };
        c.Begin((int)MathF.Round(f.Width * scale), (int)MathF.Round(f.Height * scale));
        return c;
    }

    /// <summary>A canvas the size the shell is made for (<see cref="IShell.Form"/>), at 1×.</summary>
    internal static UiCanvas CanvasFor(IShell shell) => CanvasAt(1, out _, shell.Form);

    [Check("ui-scale", Order = 52)]
    static void UiScale()
    {
        using var rig = new Rig("ui-scale");
        var k = rig.K;
        Expect.That(k.Run("select World/Oak", Who.Check).Ok, "select the oak");
        string[] levelLabels = { "Select", "Pine", "Undo", "Save", "tab Inspector", "tab History", "x +", "turn -", "grid 2", "Delete" };
        string[] studioLabels = { "Checkpoint", "Step", "new object", "hierarchy World/Oak", "tab Console", "inspector name", "inspector parent", "add component", "inspector delete" };
        try
        {
            foreach (var theme in ThemeData.BuiltIn) { Theme.Use(ThemeData.Load(theme)); Scales(k, levelLabels, studioLabels, theme); }
        }
        finally { Theme.Use(ThemeData.Load("frost")); }

        // the clip test itself: a label too wide for its button counts
        var probe = CanvasAt(1, out var probeFont);
        if (probeFont != null)
        {
            probe.TextIn(new Rect(0, 0, 20, 20), "Much too long", Color.white);
            Expect.Equal(1, probe.Overflows, "a label wider than its rectangle is counted as clipped");
        }

        // the settings file: auto, a number or a percentage
        Expect.Equal<float?>(null, EditorSettings.ParseScale("auto"), "auto follows the display");
        Expect.Equal<float?>(1.5f, EditorSettings.ParseScale("150%"), "150%");
        Expect.Equal<float?>(2f, EditorSettings.ParseScale("2"), "2");
        string file = Path.Combine(Paths.Scratch("ui-scale-settings"), "editor.json");
        var settings = EditorSettings.Load(file);
        settings.UiScale = 1.25f;
        SettingsFile.Save(settings);
        Expect.Equal<float?>(1.25f, EditorSettings.Load(file).UiScale, "a saved scale reads back");
        settings.SolidPanels = true;
        SettingsFile.Save(settings);
        Expect.Equal<bool?>(true, EditorSettings.Load(file).SolidPanels, "solid panels read back");
        settings.Highlight = "#0B7F6F";
        SettingsFile.Save(settings);
        Expect.Equal("#0B7F6F", EditorSettings.Load(file).Highlight, "the highlight reads back");
        Note.Add($"both shells in Frost and Dark at 1x, 1.5x and 2x: {levelLabels.Length + studioLabels.Length} widgets in the same place in points, nothing clipped");
    }

    static void Scales(Kernel.Kernel k, string[] levelLabels, string[] studioLabels, string theme)
    {
        Dictionary<string, Rect> levelAt1 = null, studioAt1 = null;
        float measureAt1 = 0;
        foreach (float scale in new[] { 1f, 1.5f, 2f })
        {
            var c = CanvasAt(scale, out var font);
            Expect.Equal(1280f, c.Width, $"{theme} {scale}x: the canvas is 1280 points wide");
            if (font != null)
            {
                Expect.Equal(Theme.TextNormal, font.Size(TextSize.Normal), $"{theme} {scale}x: text is {Theme.TextNormal} pt");
                Expect.That(MathF.Abs(font.Size(TextSize.Normal) * font.Scale - Theme.TextNormal * scale) < 0.01f, $"{theme} {scale}x: baked at {Theme.TextNormal * scale} px");
                // the same word is the same width in points (to a pixel), so its pixels grow with the scale
                float m = c.Measure("Hierarchy and Inspector");
                if (scale == 1) measureAt1 = m;
                else Expect.That(MathF.Abs(m - measureAt1) <= 2, $"{theme} {scale}x: a line measures {m} pt, {measureAt1} at 1x");
            }

            var level = new LevelShell(k);
            var levelRects = Layout(level, c, levelLabels, scale, () => { for (int t = 0; t < 3; t++) { level.RightTab = t; level.Frame(Idle, c, null); Fits(c, $"{theme} level {scale}x tab {t}"); } level.RightTab = 0; });
            var studio = new StudioShell(k);
            var studioRects = Layout(studio, c, studioLabels, scale, () => { for (int t = 0; t < 4; t++) { studio.BottomTab = t; studio.Frame(Idle, c, null); Fits(c, $"{theme} studio {scale}x tab {t}"); } studio.BottomTab = 0; });
            studio.Dispose();

            // laid out in points: every widget is where it was at 1x (to a point: text widths round to pixels); in pixels,
            // it is scale times as big
            if (scale == 1) { levelAt1 = levelRects; studioAt1 = studioRects; }
            else
            {
                Same(levelAt1, levelRects, $"{theme} level {scale}x");
                Same(studioAt1, studioRects, $"{theme} studio {scale}x");
            }
            // clips are in points, inside the canvas (the overlay scales them to pixels)
            foreach (var b in c.Batches)
                Expect.That(b.Clip.X >= -0.01f && b.Clip.Y >= -0.01f && b.Clip.Right <= c.Width + 0.01f && b.Clip.Bottom <= c.Height + 0.01f,
                    $"{theme} {scale}x: a clip {b.Clip} leaves the {c.Width}x{c.Height} pt canvas");
            Expect.Equal((int)MathF.Round(1280 * scale), c.PixelWidth, $"{theme} {scale}x: pixel width");
        }

    }

    static Dictionary<string, Rect> Layout(IShell shell, UiCanvas c, string[] labels, float scale, Action allTabs)
    {
        shell.Frame(Idle, c, null);
        shell.Frame(Idle, c, null);
        var rects = new Dictionary<string, Rect>();
        foreach (var l in labels)
            rects[l] = shell.Find(l) ?? throw new CheckFailed($"{shell.Name} {scale}x: no \"{l}\"");
        Fits(c, $"{shell.Name} {scale}x");
        allTabs();
        return rects;
    }

    internal static void Fits(UiCanvas c, string what)
    {
        if (c.Font == null) return;
        Expect.That(c.Overflows == 0, $"{what}: {c.Overflows} text runs don't fit, the first \"{c.FirstOverflow}\"");
    }

    static void Same(Dictionary<string, Rect> a, Dictionary<string, Rect> b, string what)
    {
        foreach (var (label, r) in a)
        {
            var o = b[label];
            Expect.That(MathF.Abs(r.X - o.X) <= 1 && MathF.Abs(r.Y - o.Y) <= 1 && MathF.Abs(r.W - o.W) <= 1 && MathF.Abs(r.H - o.H) <= 1,
                $"{what}: \"{label}\" moved in points: {r} at 1x, {o}");
        }
    }

    // ---- the scene view's camera ----

    internal sealed class Driver
    {
        readonly IShell shell; readonly UiCanvas c;
        public Driver(IShell shell, UiCanvas c) { this.shell = shell; this.c = c; Frame(Idle); }
        public void Frame(ShellInput i) => shell.Frame(i, c, null);
        public Vector2 Mid => shell.ViewRect.Center;
        /// <summary>A drag from the view's middle by (dx, dy) with a button and keys held, in 10 steps.</summary>
        public void Drag(float dx, float dy, char button, ViewKeys hold = ViewKeys.None)
        {
            var from = Mid; var to = from + new Vector2(dx, dy);
            bool l = button == 'l', r = button == 'r', m = button == 'm';
            Frame(new ShellInput { Pointer = from, Down = hold });
            Frame(new ShellInput { Pointer = from, Pressed = l, Held = l, RightHeld = r, MiddleHeld = m, Down = hold });
            var last = from;
            for (int i = 1; i <= 10; i++)
            {
                var p = Vector2.Lerp(from, to, i / 10f);
                Frame(new ShellInput { Pointer = p, Held = l, RightHeld = r, MiddleHeld = m, Delta = p - last, Down = hold });
                last = p;
            }
            Frame(new ShellInput { Pointer = to, Released = l, Down = hold });
            Frame(new ShellInput { Pointer = to });
        }
        /// <summary>Two fingers on the view's middle, <paramref name="spread"/> apart side by side, moving to
        /// <paramref name="spreadTo"/> apart with their middle carried by <paramref name="move"/>, in 10 steps.</summary>
        public void TwoFingers(float spread, float spreadTo, Vector2 move)
        {
            var mid = Mid;
            ShellInput At(Vector2 m, float sp, bool pressed = false) =>
                new() { Pointer = m - new Vector2(sp / 2, 0), Finger2 = m + new Vector2(sp / 2, 0), Fingers = 2, Held = true, Pressed = pressed };
            Frame(new ShellInput { Pointer = mid - new Vector2(spread / 2, 0), Fingers = 1, Held = true, Pressed = true });
            Frame(At(mid, spread));
            for (int i = 1; i <= 10; i++) Frame(At(mid + move * (i / 10f), spread + (spreadTo - spread) * i / 10f));
            var end = mid + move;
            Frame(new ShellInput { Pointer = end - new Vector2(spreadTo / 2, 0), Fingers = 1, Held = true });
            Frame(new ShellInput { Pointer = end - new Vector2(spreadTo / 2, 0), Released = true });
            Frame(new ShellInput { Pointer = end });
        }
        public void Hold(ViewKeys keys, int frames, bool right = true)
        {
            for (int i = 0; i < frames; i++) Frame(new ShellInput { Pointer = Mid, RightHeld = right, Down = keys, Dt = 1 / 60f });
            Frame(new ShellInput { Pointer = Mid });
        }
        public void Wheel(float n, bool right = false) => Frame(new ShellInput { Pointer = Mid, RightHeld = right, Wheel = n });
        public void Tap(ViewKeys k) { Frame(new ShellInput { Pointer = new(-1, -1), Down = k, Hit = k }); for (int i = 0; i < 20; i++) Frame(new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f }); }
        public void Click(Vector2 at) { Frame(new ShellInput { Pointer = at }); Frame(new ShellInput { Pointer = at, Pressed = true, Released = true }); Frame(new ShellInput { Pointer = at }); }
    }

    static bool Near(Vector3 a, Vector3 b, float e = 1e-3f) => Vector3.Distance(a, b) < e;
    static bool Near(float a, float b, float e = 1e-3f) => MathF.Abs(a - b) < e;

    [Check("scene-camera", Order = 53)]
    static void CameraControls()
    {
        using var rig = new Rig("scene-camera");
        var k = rig.K;
        var touched = new List<string>();
        foreach (var shell in ShellCatalog.Each(k))   // every shell there is, at the size it's made for, with its own gestures
        {
            string n = shell.Name;
            var d = new Driver(shell, CanvasFor(shell));
            var cam = shell.Camera;
            if (cam == null) continue;   // a shell without a view (the start window)
            int sent = shell.Commands.Sent.Count;
            if (shell.Form.Input == ShellInputStyle.Touch) { TouchCamera(k, shell, d); touched.Add(n); continue; }

            // right-drag: look. The camera turns where it stands (a quarter degree a point)
            var eye = cam.Eye; float yaw = cam.Yaw, pitch = cam.Pitch;
            d.Drag(100, 40, 'r');
            Expect.That(Near(cam.Eye, eye, 1e-2f), $"{n}: looking keeps the eye where it is ({eye} → {cam.Eye})");
            Expect.That(Near(cam.Yaw, yaw - 25) && Near(cam.Pitch, pitch + 10), $"{n}: look 100, 40 points turns 25° right and 10° down (yaw {yaw} → {cam.Yaw}, pitch {pitch} → {cam.Pitch})");

            // right + W for a second flies forward at the fly speed; Shift is three times faster; Q goes down
            eye = cam.Eye; var forward = cam.Forward; float speed = cam.FlySpeed;
            d.Hold(ViewKeys.W, 60);
            Expect.That(Near(cam.Eye, eye + forward * speed, 0.02f), $"{n}: W for a second flies {speed} m forward ({eye} → {cam.Eye})");
            eye = cam.Eye;
            d.Hold(ViewKeys.W | ViewKeys.Shift, 30);
            Expect.That(Near(cam.Eye, eye + forward * speed * 1.5f, 0.02f), $"{n}: Shift+W for half a second flies {speed * 1.5f} m");
            eye = cam.Eye;
            d.Hold(ViewKeys.Q, 60);
            Expect.That(Near(cam.Eye, eye - Vector3.UnitY * speed, 0.02f), $"{n}: Q flies down");
            // the wheel with the right button held changes the fly speed, not the distance
            float dist = cam.Distance;
            d.Wheel(2, right: true);
            Expect.That(Near(cam.FlySpeed, speed * 1.44f) && Near(cam.Distance, dist), $"{n}: the wheel while flying sets the speed ({speed} → {cam.FlySpeed})");
            // W without the right button does nothing (it's a key, not flying)
            eye = cam.Eye;
            d.Hold(ViewKeys.W, 30, right: false);
            Expect.That(Near(cam.Eye, eye), $"{n}: W alone doesn't fly");

            // middle-drag: pan. The pivot slides in the view's plane and stays under the pointer
            var pivot = cam.Pivot; var from = d.Mid;
            Expect.That(cam.ScreenOf(pivot) is { } ps && Vector2.Distance(ps, from) < 0.5f, $"{n}: the pivot is at the view's middle");
            d.Drag(120, -60, 'm');
            Expect.That(cam.ScreenOf(pivot) is { } moved && Vector2.Distance(moved, from + new Vector2(120, -60)) < 0.5f,
                $"{n}: panning 120, -60 carries the world with the pointer (pivot now at {cam.ScreenOf(pivot)})");
            Expect.That(Near(cam.Yaw, yaw - 25) && Near(cam.Distance, dist), $"{n}: panning doesn't turn or zoom");

            // Alt + left-drag: orbit the pivot. Nothing is picked or selected
            pivot = cam.Pivot; yaw = cam.Yaw; pitch = cam.Pitch;
            d.Drag(-80, -20, 'l', ViewKeys.Alt);
            Expect.That(Near(cam.Pivot, pivot) && Near(cam.Distance, dist), $"{n}: orbiting keeps the pivot and distance");
            Expect.That(Near(cam.Yaw, yaw + 20) && Near(cam.Pitch, pitch - 5), $"{n}: orbit -80, -20 points turns 20° left and 5° up");
            Expect.That(Near(Vector3.Distance(cam.Eye, cam.Pivot), dist, 1e-2f), $"{n}: the eye stays {dist} m from the pivot");
            Expect.Equal(sent, shell.Commands.Sent.Count, $"{n}: Alt+left-drag sent no command (no pick, no select)");

            // Alt + right-drag: zoom (right or up is closer)
            d.Drag(100, 0, 'r', ViewKeys.Alt);
            Expect.That(Near(cam.Distance, dist * MathF.Exp(-0.5f), 1e-2f) && Near(cam.Pivot, pivot), $"{n}: Alt+right-drag 100 points zooms in to {dist * MathF.Exp(-0.5f)} m, got {cam.Distance}");
            dist = cam.Distance;
            d.Drag(0, 100, 'r', ViewKeys.Alt);
            Expect.That(Near(cam.Distance, dist * MathF.Exp(0.5f), 1e-2f), $"{n}: dragging down zooms out");
            dist = cam.Distance;

            // the wheel: dolly towards the pivot
            d.Wheel(1);
            Expect.That(Near(cam.Distance, dist * 0.87f, 1e-3f) && Near(cam.Pivot, pivot), $"{n}: a wheel notch dollies 13% closer");

            // F frames the selection (eased over 0.15 s)
            Expect.That(k.Run("select World/Oak", Who.Check).Ok, "select the oak");
            var oak = Placement.World(k.Scene, k.Scene.FindPath("World/Oak").Id).Translation;
            d.Tap(ViewKeys.F);
            Expect.That(Vector3.Distance(cam.Pivot, oak) < 2, $"{n}: F frames the oak at {oak}: pivot {cam.Pivot}");
            Expect.That(cam.ScreenOf(cam.Pivot) is { } fs && Vector2.Distance(fs, d.Mid) < 0.5f, $"{n}: framed in the view's middle");
            Expect.That(cam.Distance > 1 && cam.Distance < 30, $"{n}: framed close: {cam.Distance} m");
            k.Run("select none", Who.Check);
            sent = shell.Commands.Sent.Count;

            // top-down: the view's switch. Right- or middle-drag pans, the wheel zooms at the pointer
            d.Click(shell.Find("view mode")!.Value.Center);
            Expect.That(cam.TopDown, $"{n}: the view's switch goes top-down");
            var at = d.Mid + new Vector2(60, 30);
            var under = cam.Ground(at).Value;
            d.Frame(new ShellInput { Pointer = at, Wheel = 2 });
            Expect.That(cam.ScreenOf(under) is { } still && Vector2.Distance(still, at) < 0.5f, $"{n}: zooming top-down keeps the ground under the pointer");
            under = cam.Ground(d.Mid).Value;
            d.Drag(50, 40, 'r');
            Expect.That(cam.ScreenOf(under) is { } dragged && Vector2.Distance(dragged, d.Mid + new Vector2(50, 40)) < 0.5f, $"{n}: right-drag pans top-down");
            d.Click(shell.Find("view mode")!.Value.Center);
            Expect.That(!cam.TopDown, $"{n}: and back to perspective");
            Expect.Equal(sent, shell.Commands.Sent.Count, $"{n}: the camera sent no commands");

            // a plain left click on an object still selects it (the camera leaves the left button alone)
            var oakAt = cam.ScreenOf(oak).Value;
            d.Click(oakAt);
            Expect.That(k.Selection.Selected.Count == 1 && k.Scene.PathOf(k.Selection.Selected[0]).StartsWith("World/Oak"), $"{n}: a click picks the oak");
            k.Run("select none", Who.Check);
            shell.Dispose();
        }
        Note.Add("desktop shells: look, fly (W/Shift/Q, wheel speed), pan, Alt orbit, Alt zoom, dolly, F frame and top-down; "
                 + $"touch shells ({string.Join(", ", touched)}): one-finger orbit, pinch, two-finger pan, top-down pinch, tap");
    }

    /// <summary>A touch shell's camera: one finger orbits, two pinch (zoom) and pan; top-down, a pinch keeps the
    /// ground under the fingers; a tap picks. None of it sends a command, but the tap's select.</summary>
    static void TouchCamera(Kernel.Kernel k, IShell shell, Driver d)
    {
        string n = shell.Name;
        var cam = shell.Camera;
        int sent = shell.Commands.Sent.Count;

        // one finger: orbit the pivot (no Alt)
        var pivot = cam.Pivot; float yaw = cam.Yaw, pitch = cam.Pitch, dist = cam.Distance;
        d.Drag(-80, -20, 'l');
        Expect.That(Near(cam.Pivot, pivot) && Near(cam.Distance, dist), $"{n}: a one-finger drag keeps the pivot and distance");
        Expect.That(Near(cam.Yaw, yaw + 20) && Near(cam.Pitch, pitch - 5), $"{n}: one finger -80, -20 points orbits 20° left and 5° up ({yaw} → {cam.Yaw}, {pitch} → {cam.Pitch})");

        // two fingers spread to twice as far apart: twice as close; the pivot stays (they didn't move)
        yaw = cam.Yaw;
        d.TwoFingers(80, 160, Vector2.Zero);
        Expect.That(Near(cam.Distance, dist / 2, 1e-2f) && Near(cam.Pivot, pivot, 1e-2f), $"{n}: a pinch out to twice the spread comes twice as close ({dist} → {cam.Distance})");
        Expect.That(Near(cam.Yaw, yaw), $"{n}: a pinch doesn't orbit (the first finger alone stays still)");
        dist = cam.Distance;

        // two fingers moved together: the world under them follows
        var from = d.Mid;
        d.TwoFingers(100, 100, new Vector2(60, -40));
        Expect.That(cam.ScreenOf(pivot) is { } moved && Vector2.Distance(moved, from + new Vector2(60, -40)) < 0.5f && Near(cam.Distance, dist, 1e-2f),
            $"{n}: two fingers moved 60, -40 carry the world with them (pivot now at {cam.ScreenOf(pivot)})");

        // top-down: a pinch zooms, keeping the ground under the fingers' middle under it
        d.Click(shell.Find("view mode")!.Value.Center);
        Expect.That(cam.TopDown, $"{n}: the view's switch goes top-down");
        float zoom = cam.Zoom2D;
        var under = cam.Ground(d.Mid).Value;
        d.TwoFingers(60, 120, new Vector2(30, 20));
        Expect.That(Near(cam.Zoom2D, zoom * 2, 1e-2f), $"{n}: top-down, a pinch out doubles the zoom ({zoom} → {cam.Zoom2D})");
        Expect.That(cam.ScreenOf(under) is { } still && Vector2.Distance(still, d.Mid + new Vector2(30, 20)) < 0.5f, $"{n}: the ground under the fingers stays under them");
        d.Click(shell.Find("view mode")!.Value.Center);
        Expect.That(!cam.TopDown, $"{n}: and back to perspective");
        Expect.Equal(sent, shell.Commands.Sent.Count, $"{n}: the camera sent no commands");

        // a tap picks the oak
        var oak = Placement.World(k.Scene, k.Scene.FindPath("World/Oak").Id).Translation;
        cam.Pivot = oak; cam.Distance = 12;
        d.Frame(Idle);
        d.Click(cam.ScreenOf(oak).Value);
        Expect.That(k.Selection.Selected.Count == 1 && k.Scene.PathOf(k.Selection.Selected[0]).StartsWith("World/Oak"), $"{n}: a tap picks the oak");
        k.Run("select none", Who.Check);
        shell.Dispose();
    }

    // ---- themes ----

    [Check("editor-themes", Order = 54)]
    static void Themes()
    {
        // Frost is the default and carries docs/EditorLook.md's tokens; Dark is the solid look from before
        var frost = ThemeData.Load("frost");
        Expect.Equal("Frost", frost.Name, "the default theme");
        Expect.Equal("Frost", Theme.Current.Name, "Frost is in force unless something else is chosen");
        Expect.Equal(ThemeData.ParseColor("#2270E8", "accent"), frost.Accent, "Frost's accent is the one highlight, an accessible blue");
        Expect.Equal(ThemeData.ParseColor("#6BD39A", "good"), frost.Good, "live green");
        Expect.That(frost.TextNormal == 12 && frost.TextLarge == 14 && frost.TextSmall == 11 && frost.Radius == 16 && frost.ControlRadius == 10, "12 pt type (14 titles, 11 labels: EditorSpec §1), 16 pt panels, 10 pt controls");
        Expect.That(frost.Margin > 0 && frost.Glass < 1 && frost.Glass > 0 && frost.TextShadow.a > 0 && frost.Highlight.a > 0,
            "Frost's panels float (a margin), are see-through glass, light their top edge, and its text has a shadow");
        Expect.That(frost.Row % 2 == 0 && frost.Gap % 4 == 0 && frost.Margin % 4 == 0, "spacing on the 4 pt grid");
        var dark = ThemeData.Load("dark");
        Expect.That(dark.Margin == 0 && dark.Radius == 0 && dark.Glass == 1 && dark.TextNormal == 13, "Dark is solid, square and docked, at 13 pt (em)");

        // a user's theme: three lines on top of Frost; bad values are refused with the reason
        string dir = Paths.Scratch("themes");
        string mine = Path.Combine(dir, "mine.theme.json");
        File.WriteAllText(mine, """{ "kettle": "theme", "version": 1, "name": "Mine", "base": "frost", "colors": { "accent": "#6AA8FF" }, "glass": 0.9 }""");
        var t = ThemeData.Load(mine);
        Expect.That(t.Name == "Mine" && t.Accent == ThemeData.ParseColor("#6AA8FF", "a") && t.Glass == 0.9f && t.Radius == 16, "a user theme changes only what it names");
        File.WriteAllText(mine, """{ "kettle": "theme", "version": 1, "colors": { "accent": "copper" } }""");
        Expect.Throws<FormatException>(() => ThemeData.Load(mine), "a colour that isn't one", "isn't a colour");
        File.WriteAllText(mine, """{ "kettle": "theme", "version": 1, "glass": 3 }""");
        Expect.Throws<FormatException>(() => ThemeData.Load(mine), "glass out of range", "outside");
        Expect.Throws<FileNotFoundException>(() => ThemeData.Load("no-such-theme"), "an unknown theme", "frost");

        // Frost's drawing (rounded glass, shadows, shadowed text) allocates nothing in a steady frame
        var canvas = CanvasAt(2, out _);
        canvas.TextShadow = frost.TextShadow;
        void Draw()
        {
            canvas.Begin(2560, 1440);
            Theme.DrawPanel(canvas, new Rect(12, 12, 300, 500));
            Theme.DrawControl(canvas, new Rect(24, 40, 120, 26), frost.Button);
            canvas.Text(30, 44, "Frosted", frost.Text);
        }
        for (int i = 0; i < 10; i++) Draw();
        // the JIT tiering up mid-run can allocate on this thread, so a real per-frame allocation is one that shows
        // in every one of three runs
        long least = long.MaxValue;
        for (int run = 0; run < 3 && least > 0; run++)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 200; i++) Draw();
            least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - before);
        }
        Expect.Equal(0L, least, "a steady Frost panel allocates nothing");

        // both shells in both themes: Frost's panels float clear of the window's edge, Dark's are docked to it
        using var rig = new Rig("themes-shells");
        try
        {
            foreach (var name in ThemeData.BuiltIn)
            {
                Theme.Use(ThemeData.Load(name));
                var c = CanvasAt(1, out _);
                foreach (var shell in new IShell[] { new LevelShell(rig.K), new StudioShell(rig.K) })
                {
                    shell.Frame(Idle, c, null);
                    shell.Frame(Idle, c, null);
                    Fits(c, $"{name} {shell.Name}");
                    var save = shell.Find(shell is StudioShell ? "Checkpoint" : "Save")!.Value;
                    float m = Theme.Margin;
                    Expect.That(name == "frost" ? save.Y >= m && shell.ViewRect.X > 190 + m : save.Y < 12, $"{name} {shell.Name}: the top bar {(m > 0 ? "floats" : "is docked")} (Save at {save})");
                    if (shell is StudioShell)
                        Expect.That(shell.Find("Restart") == null && shell.Find("Stop") != null && shell.Find("From start") != null,
                            $"{name}: the studio's top bar has Stop and From start, and no Restart (Stop, then Play)");
                    shell.Dispose();
                }
            }
        }
        finally { Theme.Use(ThemeData.Load("frost")); }
        Note.Add("Frost (default) and Dark built in; a user theme overrides only what it names; bad values refused");
    }

    // ---- only what's needed (focus mode) ----

    [Check("editor-focus", Order = 55)]
    static void FocusMode()
    {
        using var rig = new Rig("focus");
        var k = rig.K;
        var c = CanvasAt(1, out _);
        var step = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
        void Run(IShell shell, int frames, ShellInput? input = null) { for (int i = 0; i < frames; i++) shell.Frame(input ?? step, c, null); }
        Vector3 Position() { k.Scene.FindPath("World/Oak").GetComponent("Transform").Get("localPosition").TryVector3(out var p); return p; }

        // the level shell at rest: the pill and the tool rail, nothing else; the view is the whole window
        var level = new LevelShell(k) { Panels = PanelMode.Focus };
        k.Run("select none", Who.Script);
        Run(level, 30);
        Fits(c, "level at rest");
        Expect.That(level.Find("Save") is { } save && level.Find("Undo") != null && level.Find("pill panel") != null && save.Y < 60,
            "the resting pill has the live controls (Undo, Save) and the panel switch, at the top");
        Expect.That(level.Find("Select") != null && level.Find("Place") != null, "the tool rail stays");
        Expect.That(level.Find("tab Inspector") == null, "no inspector while nothing is selected");
        Expect.That(level.Find("Pine") == null, "prefabs show only while placing");
        Expect.That(level.ViewRect is { X: 0, Y: 0 } v && v.W == c.Width && v.H == c.Height, "the world fills the window");
        new Driver(level, c).Click(level.Find("Place")!.Value.Center);
        Run(level, 2);
        Expect.That(level.Find("Pine") != null, "choosing Place shows the prefabs beside the tools");
        new Driver(level, c).Click(level.Find("Select")!.Value.Center);
        Run(level, 2);
        Expect.That(level.Find("Pine") == null, "and they go with it");

        // selecting slides the inspector in from the right; deselecting slides it away
        k.Run("select World/Oak", Who.Script);
        Run(level, 3);
        float midway = level.Find("tab Inspector")?.X ?? float.MaxValue;
        Run(level, 30);
        var tab = level.Find("tab Inspector");
        Expect.That(tab is { } t && t.X < midway && t.Right <= c.Width, $"the inspector slides in on a selection ({midway} → {tab?.X})");
        k.Run("select none", Who.Script);
        Run(level, 30);
        Expect.That(level.Find("tab Inspector") == null, "and slides away when nothing is selected");
        new Driver(level, c).Click(level.Find("pill panel")!.Value.Center);
        Run(level, 30);
        Expect.That(level.Find("tab Inspector") != null, "the pill's Panel switch pins it");
        new Driver(level, c).Click(level.Find("pill panel")!.Value.Center);
        Run(level, 30);

        // a change, whoever made it, is a toast in plain words, with Undo while it's the change undo takes back
        var was = Position();
        k.Run("set World/Oak.Transform.localPosition (5, 0, 7)", Who.Script);
        Expect.That(level.Toasts.Latest is { } text && text.StartsWith("Oak · position X ", StringComparison.Ordinal) && text.EndsWith("Z 2 → 7", StringComparison.Ordinal),
            $"a set is told as object, field, old → new, only the axes that changed (\"{level.Toasts.Latest}\")");
        Run(level, 10);
        Expect.That(level.Find("toast undo") is { } undo && undo.Y > c.Height / 2, "the toast sits at the bottom with an Undo button");
        new Driver(level, c).Click(level.Find("toast undo")!.Value.Center);
        Expect.That(Near(Position(), was), "the toast's Undo takes the change back");
        Expect.That(level.Toasts.Latest?.StartsWith("Undid: Oak · position", StringComparison.Ordinal) == true, $"and says so (\"{level.Toasts.Latest}\")");
        k.Run("set Player.Walker.speed 6", Who.Script);
        Expect.Equal("Player · speed 4 → 6", level.Toasts.Latest, "a script's field in plain words");
        k.Run("undo", Who.Script);
        k.Run("select World/Oak", Who.Script);
        Expect.Equal(4, level.Toasts.Count, "selecting isn't a change, so it isn't a toast");
        level.Commands.Send("set World/Nope.Transform.localPosition (1, 2, 3)");
        Expect.That(level.Toasts.Count == 5 && level.Toasts.Latest.Contains("Nope"), "a refused line shows as a toast too");
        Run(level, (int)(Toasts.Life * 60) + 10);
        Expect.Equal(0, level.Toasts.Count, "toasts fade after a few seconds");
        level.Dispose();

        // the studio shell: the corners grow into their panels; the inspector on a selection (editor-shell has more)
        var studio = new StudioShell(k) { Panels = PanelMode.Focus };
        k.Run("select none", Who.Script);
        Run(studio, 30);
        Fits(c, "studio at rest");
        Expect.That(studio.Find("pause") != null && studio.Find("restart") == null && studio.Find("stop") != null && studio.Find("Save") == null,
            "the studio's session corner while running has Pause and Stop (no Restart), and nothing to save");
        Expect.That(studio.Find("hierarchy World") == null && studio.Find("inspector name") == null && studio.Find("library search") == null,
            "at rest: no hierarchy, inspector or library");
        new Driver(studio, c).Click(studio.Find("scene panel")!.Value.Center);
        Run(studio, 30);
        Expect.That(studio.Find("hierarchy World") is { } h && h.X >= 0, "the scene corner's toggle grows it into the scene panel");
        new Driver(studio, c).Click(studio.Find("scene panel")!.Value.Center);
        Run(studio, 30);
        Expect.That(studio.Find("hierarchy World") == null, "and back to its one line");
        k.Run("select World/Oak", Who.Script);
        Run(studio, 30);
        Expect.That(studio.Find("inspector name") is { } del && del.Right <= c.Width, "the session corner grows into the inspector on a selection");
        new Driver(studio, c).Click(studio.Find("library")!.Value.Center);
        Run(studio, 30);
        Expect.That(studio.Find("library search") is { } pt && pt.Bottom <= c.Height, "Library opens the project over the game");
        studio.Frame(new ShellInput { Pointer = new(640, 400), Keys = ShellKeys.Escape, Dt = 1 / 60f }, c, null);
        Run(studio, 30);
        Expect.That(studio.Find("library search") == null && k.Selection.Selected.Count == 1, "Escape closes the library first");
        // Escape deselects (and the inspector goes)
        studio.Frame(new ShellInput { Pointer = new(640, 400), Keys = ShellKeys.Escape, Dt = 1 / 60f }, c, null);
        Run(studio, 30);
        Expect.That(k.Selection.Selected.Count == 0 && studio.Find("inspector name") == null, "Escape deselects and the inspector slides away");
        studio.Dispose();

        // the pill and the toasts allocate nothing in a steady frame (a toast up, with its Undo)
        var sender = new CommandSender(k);
        using var chrome = new FocusChrome(k, sender);
        var ui = new Widgets();
        sender.Send("set World/Oak.Transform.localPosition (4, 0, 4)");
        ReadOnlySpan<string> buttons = new[] { "Pause", "Undo", "Redo", "Save" };
        string[] switches = { "Hierarchy", "Inspector" };
        void Chrome(ReadOnlySpan<string> b)
        {
            c.Begin(1280, 720);
            ui.Begin(c, new ShellInput { Pointer = new(640, 400) });
            chrome.Pill(ui, c.Width, "studio", b, switches, 1, out _);
            chrome.Toasts.Step(0.005f);
            chrome.Toasts.Draw(ui, c.Width / 2, c.Height - 12);
            ui.End();
        }
        for (int i = 0; i < 10; i++) Chrome(buttons);
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) Chrome(buttons);
        Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "a steady pill with a toast allocates nothing");
        Expect.That(ui.Find("toast undo") != null, "(the toast was up, with its Undo)");
        Note.Add("focus: corners and pills at rest, the corners growing into their panels, the library, toasts with Undo, 0 B steady");
    }

    // ---- gizmos: move, rotate, scale ----

    [Check("editor-gizmos", Order = 56)]
    static void Gizmos()
    {
        using var rig = new Rig("gizmos");
        var k = rig.K;
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { SaveEditsByDefault = true };   // the rig runs: its edits reach the scene
        var oak = k.Scene.FindPath("World/Oak")!.Id;
        void F(ShellInput i) { if (i.Dt == 0) i.Dt = 1 / 60f; studio.Frame(i, c, null); }
        void Frames(int n, Vector2 at) { for (int i = 0; i < n; i++) F(new ShellInput { Pointer = at }); }
        Vector3 Euler() { var t = k.Scene.Get(oak).GetComponent("Transform"); var v = Vector3.Zero; t?.Get("localRotation")?.TryVector3(out v); return v; }
        Vector3 Scale() { var t = k.Scene.Get(oak).GetComponent("Transform"); var v = Vector3.One; if (t?.Get("localScale") is { } sv) sv.TryVector3(out v); return v; }
        int Sets() => studio.Commands.Sent.Count(l => l.StartsWith("set ", StringComparison.Ordinal));
        void Drag(Vector2 from, Vector2 by, ViewKeys hold = ViewKeys.None)
        {
            F(new ShellInput { Pointer = from });
            F(new ShellInput { Pointer = from, Pressed = true, Held = true, Down = hold });
            for (int i = 1; i <= 8; i++) F(new ShellInput { Pointer = from + by * (i / 8f), Held = true, Down = hold });
            F(new ShellInput { Pointer = from + by, Released = true, Down = hold });
        }
        Vector2 Handle(string id) => (studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" handle")).Center;

        k.Run("select World/Oak", Who.Script);
        var mid = studio.ViewRect.Center;
        Frames(5, mid);
        var origin = Placement.World(k.Scene, oak).Translation;
        var o = studio.ScreenOf(origin)!.Value;

        // the handles are the same size on screen however far the camera is
        float near = Vector2.Distance(Handle("move x"), o);
        studio.Camera.Distance *= 2.5f;
        Frames(3, mid);
        o = studio.ScreenOf(origin)!.Value;
        float far = Vector2.Distance(Handle("move x"), o);
        Expect.That(MathF.Abs(near - far) < 8 && near > 40, $"handles keep their size on screen ({near:0} pt near, {far:0} pt far)");

        // they fade in as the pointer comes near the selection and out as it leaves
        Frames(40, new Vector2(c.Width - 340, 80));
        float faded = studio.HandleFade;
        Frames(40, o + new Vector2(20, 10));
        Expect.That(faded < 0.5f && studio.HandleFade > 0.9f, $"handles fade with the pointer's distance ({faded:0.00} far, {studio.HandleFade:0.00} near)");

        // W, E, R pick the tool (Unity's keys); not while the right button flies the camera
        F(new ShellInput { Pointer = o, Down = ViewKeys.E, Hit = ViewKeys.E });
        Expect.Equal(GizmoTool.Rotate, studio.Tool, "E: rotate");
        F(new ShellInput { Pointer = o, Down = ViewKeys.R, Hit = ViewKeys.R });
        Expect.Equal(GizmoTool.Scale, studio.Tool, "R: scale");
        F(new ShellInput { Pointer = o, RightHeld = true, Down = ViewKeys.W, Hit = ViewKeys.W });
        F(new ShellInput { Pointer = o });
        Expect.Equal(GizmoTool.Scale, studio.Tool, "W while flying is flying");
        new Driver(studio, c).Click(Handle("gizmo move"));
        Expect.Equal(GizmoTool.Move, studio.Tool, "the view's Move button");
        F(new ShellInput { Pointer = o, Down = ViewKeys.E, Hit = ViewKeys.E });
        Frames(3, o);

        // rotate: drag the front of the y ring to the right; the oak turns so its front follows, in one command
        var before = Euler();
        int sets = Sets();
        var grab = Handle("rotate y");
        var eye = studio.Camera.Eye;
        var toEye = Vector3.Normalize(new Vector3(eye.X - origin.X, 0, eye.Z - origin.Z));
        var front = origin + toEye * studio.HandleLength;
        Drag(grab, new Vector2(60, 0));
        var after = Euler();
        Expect.Equal(sets + 1, Sets(), "one set for the whole turn");
        Expect.That(MathF.Abs(after.X - before.X) < 0.01f && MathF.Abs(after.Z - before.Z) < 0.01f && MathF.Abs(Gizmo.Wrap((after.Y - before.Y) * MathF.PI / 180)) > 0.1f,
            $"the y ring turns about y only ({before} -> {after})");
        float turned = (after.Y - before.Y) * MathF.PI / 180;
        var moved = origin + Vector3.Transform(front - origin, Quaternion.CreateFromAxisAngle(Vector3.UnitY, turned));
        Expect.That(studio.ScreenOf(moved)!.Value.X > studio.ScreenOf(front)!.Value.X + 5, "the ring's front goes the way it was dragged");
        k.Run("undo", Who.Script);
        Expect.That(Near(Euler(), before), "undo puts the turn back");

        // Ctrl snaps the turn to 15 degrees
        Frames(3, o);
        Drag(Handle("rotate y"), new Vector2(47, 0), ViewKeys.Ctrl);
        float snapped = Euler().Y - before.Y;
        Expect.That(MathF.Abs(snapped) > 1 && MathF.Abs(snapped / 15 - MathF.Round(snapped / 15)) < 0.01f, $"Ctrl snaps to 15 degrees ({snapped})");
        k.Run("undo", Who.Script);

        // scale: half the handle's length out along x makes it 1.5 times as wide; the middle scales every axis
        F(new ShellInput { Pointer = o, Down = ViewKeys.R, Hit = ViewKeys.R });
        Frames(3, o);
        var s0 = Scale();
        var hx = Handle("scale x");
        Drag(hx, (hx - studio.ScreenOf(origin)!.Value) * 0.5f);
        var s1 = Scale();
        Expect.That(MathF.Abs(s1.X / s0.X - 1.5f) < 0.06f && Near(s1.Y, s0.Y) && Near(s1.Z, s0.Z), $"the x handle scales x only ({s0} -> {s1})");
        Drag(Handle("scale all"), new Vector2(30, -30));
        var s2 = Scale();
        Expect.That(MathF.Abs(s2.Y / s1.Y - 1.5f) < 0.01f && MathF.Abs(s2.X / s1.X - 1.5f) < 0.01f, $"the middle scales every axis ({s1} -> {s2})");
        k.Run("undo", Who.Script);
        k.Run("undo", Who.Script);
        Expect.That(Near(Scale(), s0), "undo puts the scale back");

        // Turned keeps a child's turn about the world axis under a turned parent
        var parent = Matrix4x4.CreateFromYawPitchRoll(MathF.PI / 2, 0, 0);
        var e = Gizmo.Turned(Vector3.Zero, parent, Vector3.UnitY, 30);
        Expect.That(Near(e, new Vector3(0, 30, 0), 0.02f), $"a world-y turn under a parent turned about y is a local-y turn ({e})");
        studio.Dispose();
        Note.Add("move/rotate/scale on W/E/R, 80 pt handles at any distance, hover fade, one command per drag, Ctrl snaps 15 deg");
    }

    // ---- the inspector's cards ----

    /// <summary>A behaviour the inspector check registers: two fields with code defaults, a tooltip and a range.</summary>
    public sealed class Lamp : Behaviour
    {
        [Tooltip("how bright, 0 to 10")][Range(0, 10)] public float brightness = 3;
        public bool lit = true;
        public float flicker;
    }

    [Check("editor-inspector", Order = 57)]
    static void InspectorCards()
    {
        using var rig = new Rig("inspector");
        var k = rig.K;
        k.Live.Runtime.Types.Register<Lamp>();
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k);
        var d = new Driver(studio, c);
        void Idle(int n = 2) { for (int i = 0; i < n; i++) d.Frame(new ShellInput { Pointer = new(-1, -1) }); }
        k.Run("add Player Lamp", Who.Script);
        k.Run("set Player.Lamp.brightness 7", Who.Script);
        var lamp = k.Scene.FindPath("Player")!.GetComponent("Lamp")!;
        k.Run("select Player", Who.Script);
        Idle();

        // Transform always shows position, rotation and scale, set or not
        Expect.That(studio.Find("field Transform.localRotation.x") != null && studio.Find("field Transform.localScale.y") != null,
            "Transform shows rotation and scale though the file sets only position");
        Expect.That(studio.Find("reset Transform.localPosition") == null, "a position at the default has no dot");
        // a behaviour's card has every field its code declares; a value off the code's default has a copper dot
        Expect.That(studio.Find("field Lamp.brightness") != null && studio.Find("reset Lamp.brightness") != null, "brightness 7 (code default 3) is marked changed");
        Expect.That(studio.Find("field Lamp.lit") != null && studio.Find("field Lamp.flicker") != null && studio.Find("reset Lamp.lit") == null,
            "fields the file doesn't set show at their code defaults, unmarked");
        // a field the type doesn't know (or a type the runtime doesn't) still shows, from the file
        Expect.That(studio.Find("field Walker.speed") != null, "an unregistered behaviour's saved fields still show");

        // the card's switch: off saves "enabled": false; on again takes the key away (a missing key is on)
        Expect.That(studio.Find("enabled Transform") == null && studio.Find("enabled Lamp") != null, "every card but Transform has an on/off switch");
        d.Click(studio.Find("enabled Lamp")!.Value.Center);
        Expect.That(lamp.Get("enabled") is { Kind: ValueKind.Bool, AsBool: false }, "switching Lamp off saves enabled: false");
        Idle();
        Expect.That(studio.Find("field Lamp.brightness") != null && studio.Find("field Lamp.enabled") == null, "the switch doesn't fold the card, and enabled isn't a field row");
        d.Click(studio.Find("enabled Lamp")!.Value.Center);
        Expect.That(lamp.Get("enabled") == null, "switching it on again clears the key");
        Idle();

        // the dot puts the default back (a clear: the file no longer sets it)
        d.Click(studio.Find("reset Lamp.brightness")!.Value.Center);
        Expect.That(lamp.Get("brightness") == null, "clicking the dot clears brightness to the code's default");
        Idle();
        Expect.That(studio.Find("reset Lamp.brightness") == null && studio.Find("field Lamp.brightness") != null, "and the dot goes; brightness still shows, at 3");
        k.Run("undo", Who.Script);
        Idle();

        // hovering a field's name shows its card (tooltip, default, last change)
        var bright = studio.Find("field Lamp.brightness")!.Value;
        d.Frame(new ShellInput { Pointer = new(bright.X - 80, bright.Center.Y) });
        d.Frame(new ShellInput { Pointer = new(bright.X - 80, bright.Center.Y) });
        Expect.That(studio.Find("field card") is { } card && card.Right <= bright.X, "hovering a field's name opens its card beside the inspector");

        // cards fold to a one-line summary
        d.Click(studio.Find("card Transform")!.Value.Center);
        Idle();
        Expect.That(studio.Find("field Transform.localPosition.x") == null && studio.Find("card Transform") != null, "a folded card hides its fields");
        Fits(c, "folded inspector");
        d.Click(studio.Find("card Transform")!.Value.Center);
        Idle();
        Expect.That(studio.Find("field Transform.localPosition.x") != null, "and opens again");

        // the filter keeps only the fields whose names match
        d.Click(studio.Find("inspector filter")!.Value.Center);
        d.Frame(new ShellInput { Pointer = new(-1, -1), Typed = "bri" });
        d.Frame(new ShellInput { Pointer = new(-1, -1), Keys = ShellKeys.Enter });
        Idle();
        Expect.That(studio.Find("field Lamp.brightness") != null && studio.Find("field Lamp.lit") == null && studio.Find("field Transform.localPosition.x") == null,
            "filtering \"bri\" leaves Lamp's brightness alone");
        studio.Dispose();

        // a Shape card: its own fields, not the engine's Renderer settings (sorting layers, probes) unless the file sets them
        Kettle.Render.RenderModule.Register(k.Live.Runtime.Types);
        k.Run("set World/Oak.Shape.sortingOrder 3", Who.Script);
        studio = new StudioShell(k);
        d = new Driver(studio, c);
        k.Run("select World/Oak", Who.Script);
        Idle();
        if (studio.Find("field Shape.mesh") == null) { d.Click(studio.Find("card Shape")!.Value.Center); Idle(); }   // three saved fields: folded
        Expect.That(studio.Find("field Shape.metallic") != null && studio.Find("field Shape.sortingOrder") != null && studio.Find("field Shape.sortingLayerName") == null,
            "Shape shows its own fields and a saved base setting, not the unsaved ones");
        studio.Dispose();

        // the level shell's inspector writes values plainly: no quotes, vectors as x, y, z
        Expect.Equal("cylinder", Lines.Plain(Value.Of("cylinder")), "text without quotes");
        Expect.Equal("1, 4, 1", Lines.Plain(Value.Of(new Vector3(1, 4, 1))), "a vector");
        Expect.Equal("on", Lines.Plain(Value.True), "a switch");
        Expect.Equal("this project|isn't in a|git|repository", string.Join("|", Lines.Wrap("this project isn't in a git repository", 12)), "a long message wraps at spaces");
        Note.Add("Transform's three fields always; every declared field with defaults; copper dots reset; hover card; folding; filter");
    }

    // ---- a scene the size of a real game ----

    /// <summary>Writes scenes/big.scene.json into a project: about 3,000 objects (30 areas of 10 blocks of 9 props,
    /// three deep under World), each prop with a Shape, a Collider and a script-like component, spread over 300 m.</summary>
    public static int WriteBigScene(string project, int areas = 30, int blocks = 10, int props = 9, string file = "big.scene.json")
    {
        var sb = new System.Text.StringBuilder();
        sb.Append("{\n  \"kettle\": \"scene\",\n  \"version\": 2,\n  \"name\": \"Big\",\n  \"objects\": [\n");
        long next = 1;
        string Id() => (0x4269670000000000L + next++).ToString("x16");
        int count = 0;
        void Obj(string id, string name, string parent, string parentPath, string comps)
        {
            if (count++ > 0) sb.Append(",\n");
            sb.Append($"    {{\"$id\": \"{id}\", \"name\": \"{name}\"");
            if (parent != null) sb.Append($", \"parent\": {{\"$ref\": \"{parent}\", \"path\": \"{parentPath}\"}}");
            sb.Append($", \"components\": [{comps}]}}");
        }
        string T(float x, float z) => $"{{\"$type\": \"Transform\", \"$id\": \"{Id()}\", \"localPosition\": [{x}, 0, {z}]}}";
        Obj(Id(), "Sun", null, null, $"{{\"$type\": \"Transform\", \"$id\": \"{Id()}\", \"localRotation\": [50, -30, 0]}}, {{\"$type\": \"Light\", \"$id\": \"{Id()}\", \"kind\": \"directional\"}}");
        string world = Id();
        Obj(world, "World", null, null, T(0, 0));
        int rowOfAreas = Math.Max(6, (int)MathF.Ceiling(MathF.Sqrt(areas))), rowOfBlocks = Math.Max(5, (int)MathF.Ceiling(MathF.Sqrt(blocks)));
        int rowOfProps = Math.Max(3, (int)MathF.Ceiling(MathF.Sqrt(props)));
        for (int a = 0; a < areas; a++)
        {
            string area = Id(), areaPath = $"World/Area {a}";
            Obj(area, $"Area {a}", world, "World", T(a % rowOfAreas * 50 - 150, a / rowOfAreas * 50 - 125));
            for (int b = 0; b < blocks; b++)
            {
                string block = Id(), blockPath = $"{areaPath}/Block {b}";
                Obj(block, $"Block {b}", area, areaPath, T(b % rowOfBlocks * 9 - 18, b / rowOfBlocks * 9 - 4));
                for (int p = 0; p < props; p++)
                    Obj(Id(), $"Prop {p}", block, blockPath,
                        T(p % rowOfProps * 2.5f - 2.5f, p / rowOfProps * 2.5f - 2.5f)
                        + $", {{\"$type\": \"Shape\", \"$id\": \"{Id()}\", \"mesh\": \"{(p % 2 == 0 ? "cylinder" : "cube")}\", \"color\": \"#6B8A4B\"}}"
                        + $", {{\"$type\": \"Collider\", \"$id\": \"{Id()}\", \"size\": [1, 2, 1]}}"
                        + $", {{\"$type\": \"Sway\", \"$id\": \"{Id()}\", \"speed\": {p * 0.25f}, \"amount\": 0.1, \"tag\": \"tree\"}}");
            }
        }
        sb.Append("\n  ]\n}\n");
        File.WriteAllText(Path.Combine(project, "scenes", file), sb.ToString());
        return count;
    }

    [Check("editor-big-scene", Order = 58)]
    static void BigScene()
    {
        string dir = Paths.Scratch("big-scene");
        KernelChecks.CopyMeadow(dir);
        int objects = WriteBigScene(dir);
        using var k = Kernel.Kernel.Open(dir);
        new LiveBridge(k, new Runtime { Deterministic = true }).Start();
        var open = k.Run("open scenes/big.scene.json", Who.Script);
        Expect.That(open.Ok, "the big scene opens: " + open.Text);
        Expect.That(k.Scene.Count >= 3000, $"{k.Scene.Count} objects");
        var c = CanvasAt(1, out _);
        var prop = k.Scene.FindPath("World/Area 17/Block 4/Prop 5")!.Id;

        // the studio's hierarchy: folded at the start, the selection revealed, a search across every object
        var studio = new StudioShell(k);
        var d = new Driver(studio, c);
        void Idle(int n = 2) { for (int i = 0; i < n; i++) d.Frame(new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f }); }
        k.Run("select none", Who.Script);
        Idle();
        Expect.That(studio.HierarchyRows <= 5, $"a big scene's hierarchy starts folded ({studio.HierarchyRows} rows)");
        k.Run("select \"World/Area 17/Block 4/Prop 5\"", Who.Script);
        Idle(3);
        Expect.That(studio.Find("hierarchy World/Area 17/Block 4/Prop 5") is { } row && row.Y >= 0 && row.Bottom <= c.Height,
            "selecting a deep object opens its parents and scrolls its row into view");
        d.Click(studio.Find("hierarchy search")!.Value.Center);
        d.Frame(new ShellInput { Pointer = new(-1, -1), Typed = "Prop 5" });
        d.Frame(new ShellInput { Pointer = new(-1, -1), Keys = ShellKeys.Enter });
        Idle();
        Expect.Equal(300, studio.HierarchyRows, "searching \"Prop 5\" finds the 300 of them");
        var found = studio.Find("hierarchy World/Area 0/Block 0/Prop 5") ?? throw new CheckFailed("the first found row isn't drawn");
        d.Click(found.Center);
        Expect.Equal("World/Area 0/Block 0/Prop 5", k.Scene.PathOf(k.Selection.Selected[0]), "clicking a found row selects it");

        // picking in the view among thousands
        k.Run("select none", Who.Script);
        studio.Camera.FrameObjects(k.Scene, new[] { prop });
        Idle(30);
        var at = studio.ScreenOf(Placement.World(k.Scene, prop).Translation)!.Value;
        string Picked() => k.Selection.Selected.Count > 0 ? k.Scene.PathOf(k.Selection.Selected[0]) : "nothing";
        d.Click(at);
        Expect.Equal("World/Area 17", Picked(), "a click on the prop picks its area first (the unit under World)");
        d.Click(at);
        d.Click(at);
        Expect.That(k.Selection.Selected.Count == 1 && k.Scene.PathOf(k.Selection.Selected[0]) == "World/Area 17/Block 4/Prop 5",
            $"two more clicks there reach the prop ({(k.Selection.Selected.Count > 0 ? k.Scene.PathOf(k.Selection.Selected[0]) : "nothing")})");
        studio.Dispose();

        // each shell, both panel modes: the shell's own frame (layout, picking under the pointer, drawing into the
        // canvas) stays within budget, idle and with a prop selected
        var report = ShellBudget(k, c, prop, 8);
        Console.WriteLine("      " + string.Join("; ", report));
        Note.Add($"{k.Scene.Count} objects: hierarchy folded, reveal, search, pick; every shell and mode under 8 ms and 4 KB a frame");
    }

    /// <summary>Each shell in both panel modes, idle and with <paramref name="prop"/> selected: the shell's own frame
    /// (layout, picking under the pointer, drawing into the canvas) under <paramref name="budgetMs"/> and 4 KB.</summary>
    internal static List<string> ShellBudget(Kernel.Kernel k, UiCanvas desktop, ObjectId prop, double budgetMs)
    {
        var report = new List<string>();
        foreach (var shell in ShellCatalog.Each(k).ToArray())   // every shell there is, all made before any runs: Studio starts looking at
                                                                // what's selected when it's made (a busier view)
        foreach (var mode in new[] { PanelMode.All, PanelMode.Focus })
        {
            var c = shell.Form == ShellForm.Desktop ? desktop : CanvasFor(shell);   // the size it's made for
            shell.Panels = mode;
            var input = new ShellInput { Pointer = shell.ViewRect.Center + new Vector2(30, 20), Dt = 1 / 60f };
            foreach (bool selected in new[] { false, true })
            {
                k.Run(selected ? $"select {Lines.Ref(k.Scene, prop)}" : "select none", Who.Script);
                // the pointer moving over the view, as a hand on the mouse does (so hovering picks every frame)
                ShellInput At(int i) => input with { Pointer = input.Pointer + new Vector2(i % 12 * 3, i % 5 * 4) };
                for (int i = 0; i < 120; i++) shell.Frame(At(i), c, null);   // past the JIT's first tier
                long before = GC.GetAllocatedBytesForCurrentThread();
                var sw = System.Diagnostics.Stopwatch.StartNew();
                for (int i = 0; i < 60; i++) shell.Frame(At(i), c, null);
                double ms = sw.Elapsed.TotalMilliseconds / 60;
                long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 60;
                string what = $"{shell.Name} {mode.ToString().ToLowerInvariant()}{(selected ? " selected" : "")}";
                report.Add($"{what} {ms:0.00} ms {bytes} B");
                Expect.That(ms < budgetMs, $"{what}: {ms:0.00} ms a frame with {k.Scene.Count} objects (budget {budgetMs})");
                Expect.That(bytes < 4096, $"{what}: {bytes} B a frame (budget 4 KB)");
            }
            shell.Dispose();
        }
        return report;
    }

    // ---- a scene the size of a converted game's world ----

    [Check("editor-huge-scene", Order = 65)]
    static void HugeScene()
    {
        string dir = Paths.Scratch("huge-scene");
        KernelChecks.CopyMeadow(dir);
        int objects = WriteBigScene(dir, areas: 40, blocks: 25, props: 20, file: "huge.scene.json");
        var numbers = new List<string>();
        var sw = System.Diagnostics.Stopwatch.StartNew();
        using var k = Kernel.Kernel.Open(dir);
        var open = k.Run("open scenes/huge.scene.json", Who.Script);
        Expect.That(open.Ok, "the huge scene opens: " + open.Text);
        numbers.Add($"open {sw.ElapsedMilliseconds} ms");
        sw.Restart();
        var runtime = new Runtime { Deterministic = true };
        new LiveBridge(k, runtime).Start();
        numbers.Add($"live load {sw.ElapsedMilliseconds} ms");
        Expect.That(k.Scene.Count >= 20000, $"{k.Scene.Count} objects");
        for (int i = 0; i < 30; i++) runtime.Tick(0);
        sw.Restart();
        for (int i = 0; i < 60; i++) runtime.Tick(0);
        numbers.Add($"game tick {sw.Elapsed.TotalMilliseconds / 60:0.00} ms");

        var c = CanvasAt(1, out _);
        var prop = k.Scene.FindPath("World/Area 33/Block 21/Prop 17")!.Id;
        var studio = new StudioShell(k);
        var d = new Driver(studio, c);
        void Idle(int n = 2) { for (int i = 0; i < n; i++) d.Frame(new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f }); }
        k.Run("select none", Who.Script);
        Idle();
        Expect.That(studio.HierarchyRows <= 5, $"the hierarchy starts folded ({studio.HierarchyRows} rows)");
        k.Run("select \"World/Area 2/Block 3/Prop 4\"", Who.Script);   // the first reveal pays for the JIT
        Idle(2);
        sw.Restart();
        k.Run($"select {Lines.Ref(k.Scene, prop)}", Who.Script);
        Idle(1);
        numbers.Add($"reveal {sw.Elapsed.TotalMilliseconds:0.0} ms");
        Idle(2);
        Expect.That(studio.Find("hierarchy World/Area 33/Block 21/Prop 17") is { } row && row.Y >= 0 && row.Bottom <= c.Height, "the selection's row is revealed");
        d.Click(studio.Find("hierarchy search")!.Value.Center);
        d.Frame(new ShellInput { Pointer = new(-1, -1), Typed = "Prop 5" });
        sw.Restart();
        d.Frame(new ShellInput { Pointer = new(-1, -1), Keys = ShellKeys.Enter });
        numbers.Add($"search {sw.Elapsed.TotalMilliseconds:0.0} ms");
        Idle();
        Expect.Equal(1000, studio.HierarchyRows, "searching \"Prop 5\" finds the 1000 of them");
        d.Click(studio.Find("hierarchy search")!.Value.Center);
        d.Frame(new ShellInput { Pointer = new(-1, -1), Keys = ShellKeys.Backspace });
        d.Frame(new ShellInput { Pointer = new(-1, -1), Keys = ShellKeys.Enter });

        // a click in the view among twenty thousand
        k.Run("select none", Who.Script);
        studio.Camera.FrameObjects(k.Scene, new[] { prop });
        Idle(30);
        var at = studio.ScreenOf(Placement.World(k.Scene, prop).Translation)!.Value;
        d.Click(at);   // the first pick pays for the JIT
        k.Run("select none", Who.Script);
        Idle();
        d.Frame(new ShellInput { Pointer = at });
        int rebuilds = studio.PickRebuilds, gcs = GC.CollectionCount(0);
        sw.Restart();
        d.Frame(new ShellInput { Pointer = at, Pressed = true, Released = true });
        numbers.Add($"click pick {sw.Elapsed.TotalMilliseconds:0.0} ms{(GC.CollectionCount(0) > gcs ? " (with a GC)" : "")}");
        Expect.Equal(rebuilds, studio.PickRebuilds, "selecting doesn't remake the pick list");
        Expect.Equal("World/Area 33", k.Selection.Selected.Count > 0 ? k.Scene.PathOf(k.Selection.Selected[0]) : "nothing", "a click picks the prop's area");
        // an edit (one move, as a drag ends) and the studio's frame after it
        Answer moved = default;
        double editMs = 0, afterMs = 0;
        for (int i = 0; i < 4; i++)
        {
            sw.Restart();
            moved = k.Run($"set {Lines.Ref(k.Scene, prop)}.Transform.localPosition ({i}, 0, 1)", Who.Mouse);
            editMs = sw.Elapsed.TotalMilliseconds;
            sw.Restart();
            d.Frame(new ShellInput { Pointer = at, Dt = 1 / 60f });   // the pointer over the view: hovering picks
            afterMs = sw.Elapsed.TotalMilliseconds;
        }
        numbers.Add($"edit {editMs:0.0} ms, the frame after {afterMs:0.0} ms");
        Expect.That(moved.Ok, "a move: " + moved.Text);
        Expect.That(editMs + afterMs < 16, $"an edit and the frame after it fit in a 60 Hz frame ({editMs:0.0} + {afterMs:0.0} ms)");
        studio.Dispose();

        numbers.AddRange(ShellBudget(k, c, prop, 8));

        // Studio made while the prop is selected starts its camera on it: a dense spot (hundreds of props in view)
        k.Run($"select {Lines.Ref(k.Scene, prop)}", Who.Script);
        using (var near = new StudioShell(k) { Panels = PanelMode.Focus })
        {
            var input = new ShellInput { Pointer = near.ViewRect.Center + new Vector2(30, 20), Dt = 1 / 60f };
            ShellInput At(int i) => input with { Pointer = input.Pointer + new Vector2(i % 12 * 3, i % 5 * 4) };
            for (int i = 0; i < 120; i++) near.Frame(At(i), c, null);
            long before = GC.GetAllocatedBytesForCurrentThread();
            sw.Restart();
            for (int i = 0; i < 60; i++) near.Frame(At(i), c, null);
            double ms = sw.Elapsed.TotalMilliseconds / 60;
            long bytes = (GC.GetAllocatedBytesForCurrentThread() - before) / 60;
            numbers.Add($"studio focus on a dense spot {ms:0.00} ms {bytes} B");
            Expect.That(ms < 8, $"studio focus on a dense spot: {ms:0.00} ms a frame (budget 8)");
        }
        Console.WriteLine("      " + string.Join("; ", numbers));
        Note.Add($"{k.Scene.Count} objects: " + string.Join("; ", numbers.Take(8)) + "; " + numbers[^1]);
    }

    // ---- what a click in the view selects (both shells, Unity's rule) ----

    [Check("editor-picking", Order = 60)]
    static void Picks()
    {
        using var rig = new Rig("picking");
        var k = rig.K;
        // a cart under the World section, a wheel on it and a hub in the wheel, all at one spot
        foreach (var line in new[]
        {
            "create Cart in World", "set World/Cart.Transform.localPosition (-3, 0.5, 3)",
            "create Wheel in World/Cart with Shape mesh=cylinder", "create Hub in World/Cart/Wheel with Shape mesh=sphere",
        })
            Expect.That(k.Run(line, Who.Check).Ok, line);
        var scene = k.Scene;
        ObjectId Id(string path) => scene.FindPath(path)!.Id;
        ObjectId cart = Id("World/Cart"), wheel = Id("World/Cart/Wheel"), hub = Id("World/Cart/Wheel/Hub"), oak = Id("World/Oak"), player = Id("Player");

        // the rule on its own: the unit under a section, deeper on each click, back out after the hit; Alt deepest
        Expect.That(Picking.IsSection(scene.Get(Id("World"))) && !Picking.IsSection(scene.Get(player)), "World only groups; Player isn't a section");
        Expect.Equal(cart, Picking.Choose(scene, hub, Array.Empty<ObjectId>()), "first click: the cart");
        Expect.Equal(wheel, Picking.Choose(scene, hub, new[] { cart }), "again: the wheel");
        Expect.Equal(hub, Picking.Choose(scene, hub, new[] { wheel }), "again: the hub");
        Expect.Equal(cart, Picking.Choose(scene, hub, new[] { hub }), "again: back out to the cart");
        Expect.Equal(cart, Picking.Choose(scene, hub, new[] { oak }), "with something else selected: the cart");
        Expect.Equal(hub, Picking.Choose(scene, hub, Array.Empty<ObjectId>(), deepest: true), "Alt: the hub itself");
        Expect.Equal(player, Picking.Choose(scene, player, Array.Empty<ObjectId>()), "a root that draws is its own unit");
        // a placed prefab's root (marked "prefab") is the unit wherever it sits
        var data = new SceneData();
        var section = new ObjectData { Id = ObjectId.New(), Name = "Town" };
        section.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Transform" });
        var street = new ObjectData { Id = ObjectId.New(), Name = "Street", Parent = section.Id };
        street.Components.Add(new ComponentData { Id = ObjectId.New(), Type = "Transform" });
        var house = new ObjectData { Id = ObjectId.New(), Name = "House", Parent = street.Id };
        house.Extra.Add(new("prefab", Value.Of("prefabs/house.prefab.json")));
        var door = new ObjectData { Id = ObjectId.New(), Name = "Door", Parent = house.Id };
        foreach (var o in new[] { section, street, house, door }) data.Insert(o, -1);
        Expect.Equal(house.Id, Picking.Choose(data, door.Id, Array.Empty<ObjectId>()), "a prefab instance's root, not the street under the section");
        Expect.Equal(door.Id, Picking.Choose(data, door.Id, new[] { house.Id }), "then its part");

        // in both views: click, click, click, click; Alt-click
        foreach (var shell in new IShell[] { new LevelShell(k), new StudioShell(k) })
        {
            string n = shell.Name;
            var c = CanvasAt(1, out _);
            var d = new Driver(shell, c);
            k.Run("select none", Who.Check);
            var at = shell.ScreenOf(new Vector3(-3, 0.5f, 3))!.Value;
            ObjectId Sel() => k.Selection.Selected.Count == 1 ? k.Selection.Selected[0] : ObjectId.None;
            d.Click(at);
            Expect.Equal(cart, Sel(), $"{n}: a click selects the cart");
            d.Click(at);
            Expect.Equal(wheel, Sel(), $"{n}: clicking again goes into the wheel (got {(Sel().IsNone ? "none" : scene.PathOf(Sel()))})");
            d.Click(at);
            Expect.Equal(hub, Sel(), $"{n}: and the hub");
            d.Click(at);
            Expect.Equal(cart, Sel(), $"{n}: and back out to the cart");
            k.Run("select none", Who.Check);
            d.Frame(new ShellInput { Pointer = at, Down = ViewKeys.Alt });
            d.Frame(new ShellInput { Pointer = at, Pressed = true, Released = true, Down = ViewKeys.Alt });
            d.Frame(new ShellInput { Pointer = at });
            Expect.Equal(hub, Sel(), $"{n}: Alt-click picks the hub directly");
            // the oak, a single object under World, is still one click
            k.Run("select none", Who.Check);
            var oakAt = Kettle.Shells.Level.LevelShell.SavedWorld(scene, oak);
            d.Click(shell.ScreenOf(shell is LevelShell ? oakAt with { Y = 0 } : oakAt)!.Value);   // the level shell picks on the ground
            Expect.Equal(oak, Sel(), $"{n}: one click picks the oak");
            shell.Dispose();
        }
        Note.Add("unit first (prefab root, or the object under a section), deeper on each click, Alt deepest, both shells");
    }

    // ---- the project window's pictures ----

    [Check("editor-thumbnails", Order = 59)]
    static void Thumbs()
    {
        using var rr = RenderChecks.NewRenderer(320, 180);
        string dir = Paths.Scratch("thumbnails");
        KernelChecks.CopyMeadow(dir);
        // one of each kind beside Meadow's prefabs: a red material, a purple cube model, a red-and-blue texture
        File.WriteAllText(Path.Combine(dir, "red.mat.json"), """{ "color": "#D02828", "roughness": 0.5 }""");
        var cube = Kettle.Render.MeshData.Cube();
        if (cube.SubMeshes.Count == 0) cube.SubMeshes.Add(new Kettle.Render.SubMesh { FirstIndex = 0, IndexCount = cube.Indices.Count, Material = 0 });
        var model = new Kettle.Render.ModelData { Name = "box" };
        model.Meshes.Add(cube);
        model.Materials.Add(new Kettle.Render.MaterialData { BaseColor = new Vector4(0.45f, 0.15f, 0.75f, 1), Metallic = 0, Roughness = 0.6f });
        model.Nodes.Add(new Kettle.Render.ModelNode { Name = "box", Parent = -1, Local = Matrix4x4.CreateScale(2, 1, 1), Mesh = 0 });
        File.WriteAllBytes(Path.Combine(dir, "box.glb"), Kettle.Render.ModelFormat.Write(model));
        var tex = new byte[64 * 32 * 4];
        for (int i = 0; i < 64 * 32; i++) { bool left = i % 64 < 32; tex[i * 4] = (byte)(left ? 220 : 20); tex[i * 4 + 2] = (byte)(left ? 20 : 220); tex[i * 4 + 3] = 255; }
        Kettle.Platform.GpuDevice.WritePng(Path.Combine(dir, "halves.png"), tex, 64, 32);
        string[] paths = { "prefabs/pine.prefab.json", "red.mat.json", "box.glb", "halves.png" };

        var overlay = new UiOverlay(rr.Device, rr.Shaders, null);
        Thumbnails Make() => new(dir, overlay, rr.Device, rr.Shaders, Kettle.Render.Import.RenderCookers.EditorLoader(dir),
            (b, n) => Kettle.Render.Import.GltfImport.Image(b, n), watch: false);
        byte[] Cached(string path)
        {
            var f = Directory.EnumerateFiles(Path.Combine(dir, ".kettle", "cache", "thumbs"), "*.png", SearchOption.AllDirectories)
                .OrderByDescending(File.GetLastWriteTimeUtc).First();
            return StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(f), StbImageSharp.ColorComponents.RedGreenBlueAlpha).Data;
        }
        (int r, int g, int b, int a) At(byte[] px, int x, int y) { int i = (y * Thumbnails.Size + x) * 4; return (px[i], px[i + 1], px[i + 2], px[i + 3]); }

        // first sight: nothing yet, each made once (one a frame), then shown from its tile
        using (var t = Make())
        {
            foreach (var p in paths) Expect.That(!t.TryGet(p, out _), $"{p}: no picture before it is made");
            Expect.That(!t.TryGet("scenes/meadow.scene.json", out _) && t.Pending == paths.Length, "a scene has no picture; the four wait");
            var pics = new Dictionary<string, byte[]>();
            foreach (var p in paths) { t.Pump(); pics[p] = Cached(p); }
            Expect.Equal(paths.Length, t.Rendered, $"each made once ({t.LastProblem})");
            int[] tiles = paths.Select(p => t.TryGet(p, out int s) ? s : -1).ToArray();
            Expect.That(tiles.All(s => s >= 0) && tiles.Distinct().Count() == tiles.Length, "each in a tile of its own: " + string.Join(", ", tiles));

            // what each shows: the material's red and the model's purple in the middle, the pine's green, the
            // texture's halves (fitted: the bands above and below are the backdrop)
            var red = At(pics["red.mat.json"], 64, 64);
            Expect.That(red.r > 2 * red.g && red.r > 2 * red.b, $"the material's sphere is red in the middle: {red}");
            var purple = At(pics["box.glb"], 64, 64);
            Expect.That(purple.b > purple.g && purple.r > purple.g, $"the model is purple in the middle: {purple}");
            int green = 0;
            var pine = pics["prefabs/pine.prefab.json"];
            for (int y = 0; y < 128; y += 4) for (int x = 0; x < 128; x += 4) { var q = At(pine, x, y); if (q.g > q.r + 20 && q.g > q.b + 10) green++; }
            Expect.That(green > 40, $"the pine's crown is green ({green} samples)");
            var bg = At(pine, 2, 2);
            Expect.That(Math.Abs(bg.r - bg.b) < 30 && bg.r < 110, $"behind it, the grey backdrop: {bg}");
            var halves = pics["halves.png"];
            var l = At(halves, 20, 64); var rgt = At(halves, 108, 64); var top = At(halves, 64, 8);
            Expect.That(l.r > 180 && l.b < 60 && rgt.b > 180 && rgt.r < 60 && Math.Abs(top.r - bg.r) < 12 && Math.Abs(top.b - bg.b) < 12, $"the texture fitted: left {l}, right {rgt}, above {top} (the drawn backdrop {bg})");

            // shown again: nothing allocated
            for (int i = 0; i < 10; i++) foreach (var p in paths) t.TryGet(p, out _);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 1000; i++) { t.Pump(); foreach (var p in paths) t.TryGet(p, out _); }
            Expect.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before, "a made picture costs nothing to show");

            // drawn by the overlay over the scene: the material's tile appears where the canvas put it
            var runtime = new Runtime { Deterministic = true };
            Kettle.Render.RenderModule.Register(runtime.Types);
            var empty = runtime.Load(new SceneData { Name = "empty" }, "empty");
            overlay.Canvas.Pictures = t;
            overlay.Canvas.Begin(320, 180);
            Expect.That(overlay.Canvas.Picture(new Rect(100, 50, 80, 80), "red.mat.json", Color.white), "the canvas draws a made picture");
            Expect.That(!overlay.Canvas.Picture(new Rect(0, 0, 8, 8), "sounds/jump.wav", Color.white), "and nothing for a sound");
            rr.Overlay = overlay;
            var shot = rr.RenderAndRead(empty);
            rr.Overlay = null;
            int o = (90 * 320 + 140) * 4;
            Expect.That(shot[o] > 2 * shot[o + 1] && shot[o] > 2 * shot[o + 2], $"the picture is on screen in colour ({shot[o]}, {shot[o + 1]}, {shot[o + 2]})");
            int sky = (20 * 320 + 20) * 4;
            Expect.That(shot[sky + 2] > shot[sky], "and the scene around it");

            // the material changes: only it is made again, and a file touched with the same bytes isn't
            File.WriteAllText(Path.Combine(dir, "red.mat.json"), """{ "color": "#2850D0" }""");
            t.Changed("red.mat.json");
            t.Changed("box.glb");
            t.Finish();
            Expect.Equal(paths.Length + 1, t.Rendered, $"only the changed file is made again ({t.FromDisk} from disk, {t.LastProblem})");
            var blue = At(Cached("red.mat.json"), 64, 64);
            Expect.That(blue.b > 2 * blue.r, $"and shows its new colour: {blue}");

            // drawn again: the new tile and an older one are both on screen (a tile's update keeps the others)
            overlay.Canvas.Begin(320, 180);
            overlay.Canvas.Picture(new Rect(100, 50, 80, 80), "red.mat.json", Color.white);
            overlay.Canvas.Picture(new Rect(200, 50, 80, 80), "halves.png", Color.white);
            rr.Overlay = overlay;
            shot = rr.RenderAndRead(empty);
            rr.Overlay = null;
            int h = (90 * 320 + 210) * 4;
            Expect.That(shot[o + 2] > 2 * shot[o] && shot[h] > 150 && shot[h + 2] < 80,
                $"after a change both tiles show: the material ({shot[o]}, {shot[o + 1]}, {shot[o + 2]}), the texture ({shot[h]}, {shot[h + 1]}, {shot[h + 2]})");
            runtime.Unload(empty);
        }

        // the next session: every picture read back from the cache by its content's hash, none drawn
        using (var t = Make())
        {
            foreach (var p in paths) t.TryGet(p, out _);
            t.Finish();
            Expect.That(t.Rendered == 0 && t.FromDisk == paths.Length, $"from the disk cache: {t.FromDisk} read, {t.Rendered} drawn");
            Expect.That(paths.All(p => t.TryGet(p, out _)), "all shown");

            // the studio's project window shows them as tiles, and a tile picks its file
            using var k = Kernel.Kernel.Open(dir);
            new LiveBridge(k, new Runtime { Deterministic = true }).Start();
            var studio = new StudioShell(k);
            overlay.Canvas.Pictures = t;
            overlay.Canvas.Begin(1280, 720);
            var d = new Driver(studio, overlay.Canvas);
            d.Click(studio.Find("folder prefabs")!.Value.Center);
            d.Frame(Idle);
            var tile = studio.Find("file prefabs/pine.prefab.json");
            Expect.That(tile is { W: > 60 }, $"pine's tile is drawn ({tile})");
            d.Click(tile!.Value.Center);
            Expect.That(studio.Find("project place") != null, "clicking the tile picks the prefab (its Place button shows)");
            studio.Dispose();
        }
        overlay.Dispose();
        Note.Add("prefabs, materials, models and textures drawn once off-screen, kept by content hash, shown from an atlas tile");
    }

    // ---- Frost's glass: the blurred scene behind the panels ----

    [Check("editor-frost-blur", Order = 60)]
    static void FrostBlur()
    {
        const int W = 320, H = 180;
        using var rr = RenderChecks.NewRenderer(W, H);
        var runtime = new Runtime { Deterministic = true };
        Kettle.Render.RenderModule.Register(runtime.Types);
        var scene = runtime.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        var sharp = rr.RenderAndRead(scene);

        // a glass panel over the left half: half grey, half whatever is behind it
        using var overlay = new UiOverlay(rr.Device, rr.Shaders, null);
        var tint = new Color(0.5f, 0.5f, 0.5f, 0.5f);
        void Draw() { overlay.Canvas.Begin(W, H); overlay.Canvas.RoundFill(new Rect(0, 0, W / 2, H), 0, tint, backdrop: true); }
        Draw();
        Expect.That(overlay.WantsBackdrop, "glass on the canvas asks the renderer for its blur");
        rr.Overlay = overlay;
        byte[] glass = null;
        for (int i = 0; i < 3; i++) { Draw(); glass = rr.RenderAndRead(scene); }   // the graph is rebuilt with the blur on the first
        Expect.That(rr.Backdrop != null, "the renderer made the blur");

        // the panel's column is the scene, smoothed and halved toward grey: the sharpest step down it is far gentler
        int Step(byte[] px, int x) { int m = 0; for (int y = 1; y < H; y++) for (int ch = 0; ch < 3; ch++) m = Math.Max(m, Math.Abs(px[(y * W + x) * 4 + ch] - px[((y - 1) * W + x) * 4 + ch])); return m; }
        int x0 = W / 4;
        int before = Step(sharp, x0), after = Step(glass, x0);
        Expect.That(before > 20 && after * 4 < before, $"under glass the scene is blurred: its sharpest step {before} became {after}");
        // the panel isn't a plain grey fill: what is behind shows through (the sky's blue at the top, the ground's green below)
        var top = (glass[(4 * W + x0) * 4], glass[(4 * W + x0) * 4 + 2]); var low = (glass[((H - 6) * W + x0) * 4], glass[((H - 6) * W + x0) * 4 + 1]);
        Expect.That(top.Item2 > top.Item1 + 10 && low.Item2 > low.Item1, $"the scene shows through the glass (top r,b {top}; bottom r,g {low})");
        // beside the panel the scene is untouched
        int same = (H / 2 * W + 3 * W / 4) * 4;
        Expect.That(Math.Abs(glass[same] - sharp[same]) <= 2 && Math.Abs(glass[same + 1] - sharp[same + 1]) <= 2, "outside the glass, the scene as it was");

        // without glass the renderer drops its blur passes again
        overlay.Canvas.Begin(W, H);
        overlay.Canvas.Fill(new Rect(0, 0, 10, 10), tint);
        rr.RenderAndRead(scene);
        Expect.That(!overlay.WantsBackdrop && rr.Backdrop == null, "no glass: no blur");
        rr.Overlay = null;
        runtime.Unload(scene);
        Note.Add($"Frost panels show the scene blurred (sharpest step {before} -> {after})");
    }

    // ---- glass you can always read: the tint rises with the light behind it ----

    [Check("editor-glass-readable", Order = 60)]
    static void GlassReadable()
    {
        const int W = 160, H = 90;
        using var rr = RenderChecks.NewRenderer(W, H);
        var runtime = new Runtime { Deterministic = true };
        Kettle.Render.RenderModule.Register(runtime.Types);
        using var overlay = new UiOverlay(rr.Device, rr.Shaders, null);
        var panel = ThemeData.Load("frost").PanelFill;
        static float Lin(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
        static float Luma(byte[] px, int i) => 0.2126f * Lin(px[i] / 255f) + 0.7152f * Lin(px[i + 1] / 255f) + 0.0722f * Lin(px[i + 2] / 255f);
        static float Contrast(float l) => 1.05f / (l + 0.05f);   // white text on it

        // (plain picture, the same under Frost's glass): the brightest and darkest the glass is, over a scene
        (byte[] plain, byte[] glass) Under(SceneData data, string name)
        {
            var scene = runtime.Load(data, name);
            rr.Overlay = null;
            var plain = rr.RenderAndRead(scene);
            rr.Overlay = overlay;
            byte[] glass = null;
            for (int i = 0; i < 3; i++)   // the graph is rebuilt with the blur on the first
            {
                overlay.Canvas.Begin(W, H);
                overlay.Canvas.RoundFill(new Rect(0, 0, W, H), 0, panel, backdrop: true);
                glass = rr.RenderAndRead(scene);
            }
            rr.Overlay = null;
            runtime.Unload(scene);
            return (plain, glass);
        }
        static float Worst(byte[] px) { float m = 0; for (int i = 0; i < px.Length; i += 4) m = MathF.Max(m, Luma(px, i)); return m; }
        static SceneData Blank(string colour) => SceneFormat.Read($$"""
            { "kettle": "scene", "version": 2, "name": "Blank", "objects": [
              {"$id": "0000000000000001", "name": "Camera", "components": [
                {"$type": "Transform", "$id": "0000000000000002"},
                {"$type": "Camera", "$id": "0000000000000003", "clearFlags": "SolidColor", "background": "{{colour}}"} ]} ] }
            """);

        // Meadow: sky, grass and trees
        var (meadow, meadowGlass) = Under(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        float overMeadow = Worst(meadowGlass);
        Expect.That(Contrast(overMeadow) >= 4.5f, $"white text reads anywhere over Meadow under the glass ({Contrast(overMeadow):F1}:1 at worst)");

        // the brightest scene there is (snow, cloud, a lit wall): the tint rises as far as it must, and no further
        var (white, whiteGlass) = Under(Blank("#FFFFFF"), "white");
        float behind = Luma(white, (H / 2 * W + W / 2) * 4), overWhite = Worst(whiteGlass);
        Expect.That(behind > 0.6f, $"the white scene is bright ({behind:F2})");
        // EditorSpec §2: over a bright scene the tint rises to .74 and the blur is dimmed ×.8; the scene still shows
        // through (the glass is lighter than the panel's own colour)
        float panelLin = 0.2126f * Lin(panel.r) + 0.7152f * Lin(panel.g) + 0.0722f * Lin(panel.b);
        Expect.That(Contrast(overWhite) >= 4.5f && overWhite > panelLin * 1.5f, $"over white, white text still reads ({Contrast(overWhite):F1}:1), and the scene still shows through");

        // a dark scene keeps the light tint: the glass is the plain mix, no darker
        var (black, blackGlass) = Under(Blank("#202830"), "dark");
        int mid = (H / 2 * W + W / 2) * 4;
        // the boards' mix: the blur saturated ×1.4, then the tint laid over it in sRGB (as CSS blends)
        float tint = MathF.Round(panel.a * 63) / 63;
        float sr = black[mid] / 255f, sg = black[mid + 1] / 255f, sb = black[mid + 2] / 255f, sl = 0.2126f * sr + 0.7152f * sg + 0.0722f * sb;
        float Mixed(float s, float pc) => Lin(Math.Clamp(sl + (s - sl) * 1.4f, 0, 1) * (1 - tint) + pc * tint);
        float mix = 0.2126f * Mixed(sr, panel.r) + 0.7152f * Mixed(sg, panel.g) + 0.0722f * Mixed(sb, panel.b), got = Luma(blackGlass, mid);
        Expect.That(MathF.Abs(got - mix) < 0.01f, $"over a dark scene the glass keeps its own tint, mixed as the boards mix it ({got:F3}, expected {mix:F3})");
        overlay.Canvas.Begin(W, H);
        Note.Add($"Frost's glass follows the light behind it: white text {Contrast(overMeadow):F1}:1 at worst over Meadow, {Contrast(overWhite):F1}:1 over white");
    }

    // ---- the editor host reads assets as the player does ----

    [Check("editor-assets", Slow = true, Order = 62)]
    static void EditorAssets()
    {
        // a data asset found through Resources.Load by a script, in the editor program (the player already reads them)
        string dir = Paths.Scratch("editor-assets");
        KernelChecks.CopyMeadow(dir);
        File.WriteAllText(Path.Combine(dir, "scripts", "Probe.cs"), """
            using Kettle;
            public class Tuning : ScriptableObject { public float speed; }
            public class Probe : Behaviour
            {
                protected override void Start()
                {
                    var t = Resources.Load<Tuning>("Tuning");
                    Log.Info("probe: tuning " + (t == null ? "missing" : t.speed.ToString(System.Globalization.CultureInfo.InvariantCulture)));
                }
            }
            """);
        Directory.CreateDirectory(Path.Combine(dir, "data"));
        File.WriteAllText(Path.Combine(dir, "resources.json"), """{ "kettle": "resources", "names": { "Tuning": "data/tuning.asset.json" } }""");
        File.WriteAllText(Path.Combine(dir, "data", "tuning.asset.json"), """{ "kettle": "asset", "version": 1, "type": "Tuning", "fields": { "speed": 7.5 } }""");
        File.WriteAllText(Path.Combine(dir, "probe.kcmd"), "create Probe with Probe\nframes 3\n");
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", dir, "--script", "probe.kcmd", "--no-render");
        Expect.Equal(0, code, "kettle --script probe.kcmd\n" + text);
        Expect.That(text.Contains("probe: tuning 7.5"), "Resources.Load finds the data asset in the editor:\n" + text);
        Note.Add("the editor reads project files for assets and Resources.Load");
    }

    // ---- kettle convert-unity --port and --packages ----

    [Check("convert-unity-packages", Order = 63)]
    static void ConvertPackages()
    {
        // a git-sourced package Unity's cache doesn't hold, found in a folder given as --packages would give it
        string root = Paths.Scratch("packages-unity"), pkgs = Paths.Scratch("packages-dirs"), other = Paths.Scratch("packages-other");
        UnityChecks.MakeProject(root);
        Directory.CreateDirectory(Path.Combine(root, "Packages"));
        File.WriteAllText(Path.Combine(root, "Packages", "manifest.json"), """{ "dependencies": { "com.example.tool": "https://example.invalid/tool.git", "com.unity.ugui": "1.0.0" } }""");
        string pkg = Path.Combine(pkgs, "com.example.tool");
        Directory.CreateDirectory(Path.Combine(pkg, "Runtime"));
        File.WriteAllText(Path.Combine(pkg, "package.json"), """{ "name": "com.example.tool" }""");
        File.WriteAllText(Path.Combine(pkg, "Runtime", "Tool.cs"), "public class Tool {}\n");
        File.WriteAllText(Path.Combine(pkg, "Runtime", "Tool.cs.meta"), "fileFormatVersion: 2\nguid: 0123456789abcdef0123456789abcdef\n");
        const string guid = "0123456789abcdef0123456789abcdef";
        Expect.Equal(null, new Kettle.Unity.Import.UnityProject(root).PathOf(guid), "without the folder, the package isn't found");
        var project = new Kettle.Unity.Import.UnityProject(root, new[] { other, pkgs });
        Expect.Equal("Packages/com.example.tool/Runtime/Tool.cs", project.PathOf(guid), "found in the second folder named");
        Note.Add("--packages folders searched for git-sourced packages");
    }

    [Check("convert-unity-port", Slow = true, Order = 48)]
    static void ConvertWithPort()
    {
        // the yard (one script, Spinner) and a port plan beside it: Spinner replaced by a hand-written one, plus a new file
        string root = Paths.Scratch("port-unity"), outDir = Paths.Scratch("port-out"), port = Paths.Scratch("port-plan");
        UnityChecks.MakeProject(root);
        Directory.CreateDirectory(Path.Combine(port, "replacements"));
        File.WriteAllText(Path.Combine(port, "port.json"), """{ "replacements": "replacements" }""");
        File.WriteAllText(Path.Combine(port, "replacements", "Spinner.cs"),
            "using Kettle;\npublic class Spinner : Behaviour { public float speed; public Vector3 axis; public Color tint; public Entity target; public string[] tags; // ported by hand\n}\n");
        File.WriteAllText(Path.Combine(port, "replacements", "Extra.cs"), "public static class Extra { public const int Answer = 42; }\n");
        var (code, text) = MeadowChecks.Kettle("convert-unity", "--from", root, "--out", outDir, "--name", "Yard", "--port", port,
            "--packages", Paths.Scratch("port-packages-a") + ";" + Paths.Scratch("port-packages-b"));   // takes the option (the yard needs none)
        Expect.Equal(0, code, "kettle convert-unity --port\n" + text);
        Expect.That(text.Contains("1 replaced, 1 added by the port plan"), "the plan was applied:\n" + text);
        var scripts = Directory.GetFiles(Path.Combine(outDir, "scripts"), "*.cs", SearchOption.AllDirectories);
        Expect.That(scripts.Any(f => File.ReadAllText(f).Contains("// ported by hand")), "the hand-written Spinner stands in for the game's");
        Expect.That(scripts.Any(f => File.ReadAllText(f).Contains("Answer = 42")), "a replacement that matches no script is added");
        Note.Add("--port: 1 replaced, 1 added");
    }
}

/// <summary>What the editor host does with its preferences (hosts/Editor/EditorSettingsFile.cs), for checks that save them.</summary>
static class SettingsFile
{
    public static void Save(Kettle.Shells.EditorSettings s)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(s.Path))!);
        File.WriteAllText(s.Path, s.ToJson(File.Exists(s.Path) ? File.ReadAllText(s.Path) : null));
    }
}
