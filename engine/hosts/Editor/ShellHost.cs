using System.Numerics;
using Kettle;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Level;
using Kettle.Shells.Studio;
using Kettle.UI;

/// <summary>The editor's current shell (or none), its canvas and overlay. Switching throws the shell away and makes
/// the new one from the kernel: shells hold no game state, so nothing else changes.</summary>
sealed class ShellHost : IDisposable
{
    readonly Session s;
    UiOverlay overlay;
    UiCanvas canvas;
    readonly List<string> sentBefore = new();
    public IShell Current { get; private set; }
    /// <summary>Every shell's name (found: <see cref="ShellCatalog"/>), and "none".</summary>
    public static IEnumerable<string> Names => ShellCatalog.Names.Append("none");
    /// <summary>The UI scale in force (pixels per point).</summary>
    public float Scale { get; private set; } = 1;
    public UiCanvas Canvas => canvas;
    /// <summary>The project window's pictures (null without a renderer).</summary>
    public Thumbnails Thumbnails { get; private set; }

    public ShellHost(Session session, float scale = 1)
    {
        s = session;
        Scale = Math.Clamp(scale, 0.5f, 4);
    }

    int bakedTheme = -1;

    UiFont Bake(float scale)
    {
        bakedTheme = Theme.Version;
        return Theme.BakeFont(scale);
    }

    /// <summary>The user's own themes (skins): <c>themes/</c> beside editor.json. Their files are themes by name, listed
    /// in Studio's Theme menu, and the one in use is read again when it's saved.</summary>
    public static string UserThemes => Path.Combine(Path.GetDirectoryName(Path.GetFullPath(Kettle.Shells.EditorSettings.DefaultPath()))!, "themes");

    /// <summary>Uses a theme (a built-in name, a theme of the user's by name, or a .theme.json file): its font is baked
    /// on the next frame. <paramref name="orFrost"/>: one that no longer loads (a remembered choice) falls back to
    /// Frost with a warning instead of failing.</summary>
    public void UseTheme(string nameOrPath, bool orFrost = false)
    {
        if (!ThemeData.Folders.Contains(UserThemes)) ThemeData.Folders.Add(UserThemes);
        ThemeData t;
        try { t = ThemeData.Load(nameOrPath); }
        catch (Exception e) when (orFrost && e is FormatException or System.Text.Json.JsonException or IOException or InvalidOperationException)
        {
            Log.Warn($"theme \"{nameOrPath}\" doesn't load ({e.Message}); using Frost");
            t = ThemeData.Load("frost");
        }
        Theme.Use(t);
        watch.Watch(t);
        Log.Info($"theme {t.Name} ({t.Source})");
    }

    readonly ThemeWatch watch = new();

    /// <summary>A theme file edited while the editor runs is read again (call now and then, not every frame).
    /// A broken edit keeps the theme in force and says why.</summary>
    public void WatchTheme()
    {
        if (watch.Poll(out string error) is { } t) { Theme.Use(t); Log.Info("theme reloaded: " + watch.File); }
        else if (error != null) Log.Warn($"theme not reloaded: {error}");
    }

    /// <summary>Studio's New theme: a file in the user's themes from the one in use, used now; a toast says where.</summary>
    void NewTheme(StudioShell studio)
    {
        try
        {
            Directory.CreateDirectory(UserThemes);
            string name = "My theme";
            for (int n = 2; File.Exists(Path.Combine(UserThemes, name + ".theme.json")); n++) name = "My theme " + n;
            string file = Path.Combine(UserThemes, name + ".theme.json");
            File.WriteAllText(file, ThemeData.Starter(name, Theme.Current));
            UseTheme(file);
            if (Settings != null)
            {
                Settings.Theme = name;
                if (Settings.Path != null) Settings.Save();
            }
            studio.Toasts.Offer($"Made {name}: edit its file and the editor changes as you save", "Open file", () => OpenFile(file), Kettle.Kernel.Who.Kernel, Icon.Theme, bold: name, hold: 6);
            Log.Info("new theme: " + file);
        }
        catch (IOException e) { studio.Commands.LastRefusal("couldn't make a theme: " + e.Message); }
    }

    void Rebake()
    {
        var font = Bake(Scale);
        if (overlay != null) overlay.SetFont(font, Scale);
        else canvas.SetFont(font, Scale);
    }

    /// <summary>The canvas and overlay, made when the first shell needs them.</summary>
    void Ready()
    {
        if (canvas != null) return;
        var font = Bake(Scale);
        if (s.Renderer != null)
        {
            overlay = new UiOverlay(s.Device, s.Shaders, font);
            canvas = overlay.Canvas;
            Thumbnails = new Thumbnails(s.Project.Root, overlay, s.Device, s.Shaders, s.Renderer.ModelLoader,
                (bytes, name) => Kettle.Render.Import.GltfImport.Image(bytes, name), watch: !s.Runtime.Deterministic);
            canvas.Pictures = Thumbnails;
        }
        else
        {
            canvas = new UiCanvas(font, Scale);
            canvas.Begin((int)(1280 * Scale), (int)(720 * Scale));
        }
        Log.Info($"ui scale {Scale:0.##}");
    }

    /// <summary>A new UI scale (the display's changed, or the user's setting): the font is baked again for it, once.
    /// The same scale again does nothing, so the window loop can call this every frame.</summary>
    public void SetScale(float scale)
    {
        scale = Math.Clamp(scale, 0.5f, 4);
        if (MathF.Abs(scale - Scale) < 0.005f) return;
        Scale = scale;
        if (canvas == null) return;
        Rebake();
        Log.Info($"ui scale {scale:0.##}");
    }

    PanelMode panels = PanelMode.All;

    /// <summary>The user's editor settings (the tool pill is kept there); null: none kept.</summary>
    public EditorSettings Settings;
    /// <summary>The kettle menu's Quit (or Ctrl Q) was chosen: the window closes.</summary>
    public bool QuitAsked { get; private set; }
    /// <summary>The workspace whose tool pill is in use (workspaces come later; one for now).</summary>
    public const string Workspace = "default";

    /// <summary>Every panel up, or only what's needed; kept across shell switches.</summary>
    public PanelMode Panels
    {
        get => panels;
        set { panels = value; if (Current != null) Current.Panels = value; }
    }

    /// <summary>The last session's crash file, when it crashed (<see cref="CrashReport.Unseen"/> at launch): the first
    /// Studio shell offers it in a toast, once.</summary>
    public static string LastCrash;

    public void Switch(string name)
    {
        if (Current != null) sentBefore.AddRange(Current.Commands.Sent);
        Current?.Dispose();
        if (name != "none") Ready();
        Current = name switch
        {
            "none" => null,
            _ => ShellCatalog.Make(name, s.Kernel) ?? throw new ArgumentException($"no shell \"{name}\" (shells: {string.Join(", ", Names)})"),
        };
        if (Current != null) { Current.Panels = panels; Current.Commands.Host = RunHostLine; }
        if (Current is StudioShell shown)
        {
            // the kettle menu's Quit and Theme, and Invite's clipboard, reach the window through the host
            shown.Quit = () => QuitAsked = true;
            if (s.Device != null) shown.Clipboard = text => Kettle.Platform.GpuDevice.ClipboardText = text;
            shown.HighlightChosen += hex =>
            {
                if (Settings == null) return;
                Settings.Highlight = hex;
                if (Settings.Path == null) return;
                try { Settings.Save(); } catch (IOException e) { Log.Warn($"editor settings not saved: {e.Message}"); }
            };
            shown.PanelsChosen += solid =>
            {
                if (Settings == null) return;
                Settings.SolidPanels = solid;
                if (Settings.Path == null) return;
                try { Settings.Save(); } catch (IOException e) { Log.Warn($"editor settings not saved: {e.Message}"); }
            };
            if (Settings?.SaveEdits is { } saveEdits) shown.SaveEditsByDefault = saveEdits;
            shown.SaveEditsChosen += on =>
            {
                if (Settings == null) return;
                Settings.SaveEdits = on;
                if (Settings.Path == null) return;
                try { Settings.Save(); } catch (IOException e) { Log.Warn($"editor settings not saved: {e.Message}"); }
            };
            shown.NewThemeAsked += () => NewTheme(shown);
            shown.ThemeChosen += name =>
            {
                watch.Watch(Theme.Current);   // a theme file of the user's is watched too
                if (Settings == null) return;
                Settings.Theme = name;
                if (Settings.Path == null) return;
                try { Settings.Save(); } catch (IOException e) { Log.Warn($"editor settings not saved: {e.Message}"); }
            };
        }
        if (Current is StudioShell studio && Settings != null)
        {
            // the tool pill as the user left it, saved again when they change it
            if (Settings.Pills.TryGetValue(Workspace, out var pill)) studio.Tools.Load(pill);
            studio.Tools.Changed += () =>
            {
                Settings.Pills[Workspace] = studio.Tools.Save();
                if (Settings.Path == null) return;
                try { Settings.Save(); } catch (IOException e) { Log.Warn($"editor settings not saved: {e.Message}"); }
            };
        }
        if (s.Renderer != null)
        {
            s.Renderer.Overlay = Current == null ? null : overlay;
            if (Current == null) s.Renderer.UseSceneCamera();
        }
        Log.Info("shell: " + name);
    }

    string shotAsked;

    /// <summary>A shell's host line (<see cref="CommandSender.Host"/>): <c>shot FILE</c> is taken after this frame's shell
    /// draws (so it shows the UI too); <c>capture start FILE</c> / <c>capture stop</c> start and stop a clip of the game,
    /// as F9 does. FILE is under the project; a path out of it is refused.</summary>
    Answer RunHostLine(string line)
    {
        if (s.Renderer == null) return new Answer(false, "no screen here: run with a renderer to take pictures");
        var w = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        try
        {
            if (w.Length == 2 && w[0] == "shot")
            {
                if (s.Live.Active == null) return new Answer(false, "no scene is running");
                shotAsked = UnderProject(w[1]);
                return new Answer(true, "Screenshot → " + Path.GetRelativePath(s.Project.Root, shotAsked));
            }
            if (w.Length == 3 && w[0] == "capture" && w[1] == "start")
            {
                string path = UnderProject(w[2]);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                s.StartCapture(path);
                return new Answer(true, "Recording → " + Path.GetRelativePath(s.Project.Root, path));
            }
            if (w.Length == 2 && w[0] == "capture" && w[1] == "stop")
                return new Answer(true, s.StopCapture().Replace(Path.GetFullPath(s.Project.Root).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, ""));
        }
        catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException or UnauthorizedAccessException)
        { return new Answer(false, e.Message); }
        return new Answer(false, "the editor runs `shot FILE`, `capture start FILE` and `capture stop`, not: " + line);
    }

    string UnderProject(string file)
    {
        string root = Path.GetFullPath(s.Project.Root);
        string path = Path.GetFullPath(Path.Combine(root, file));
        if (!path.StartsWith(root.TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new ArgumentException("pictures go under the project: " + file);
        return path;
    }

    /// <summary>The screenshot a shell asked for, after its frame.</summary>
    void TakeShot()
    {
        string path = shotAsked;
        shotAsked = null;
        var scene = s.Live.Active;
        if (scene == null || s.Renderer == null) return;
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            Kettle.Platform.GpuDevice.WritePng(path, s.Renderer.RenderAndRead(scene), s.Device.Width, s.Device.Height);
            Log.Info("shell screenshot → " + path);
        }
        catch (IOException e) { Log.Warn($"screenshot not written: {e.Message}"); }
    }

    /// <summary>The last session's crash report in a toast (its own method: the closure is made only here, not every frame).</summary>
    static void OfferCrash(StudioShell studio)
    {
        string crash = LastCrash;
        LastCrash = null;
        studio.Toasts.Offer("The last session crashed · its report is saved", "Open report", () => OpenFile(crash),
                            Kettle.Kernel.Who.Kernel, Icon.Error, bold: "crashed", hold: 8);
        Log.Info("offered the last session's crash report: " + crash);
    }

    /// <summary>Opens a file with the system's own viewer (the crash report).</summary>
    static void OpenFile(string path)
    {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) { UseShellExecute = true })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or InvalidOperationException or IOException)
        { Log.Warn($"couldn't open {path}: {e.Message}"); }
    }

    /// <summary>Every command line the shells sent this session, in order.</summary>
    public IEnumerable<string> Sent => Current != null ? sentBefore.Concat(Current.Commands.Sent) : sentBefore;

    /// <summary>Keys held down through every frame until let go ("keys down alt" … "keys up"): Alt for the key badges.</summary>
    public ViewKeys Holding;

    public void Frame(in ShellInput input)
    {
        if (Current == null) return;
        if (LastCrash != null && Current is StudioShell studio) OfferCrash(studio);   // the first frame a Studio shell draws, once
        if (bakedTheme != Theme.Version) Rebake();   // the theme changed: once, not per frame
        // a scripted frame with no time is one fixed step (headless runs tick at 60 Hz), so slides and toasts move
        var step = input;
        if (step.Dt <= 0) step.Dt = 1 / 60f;
        step.Down |= Holding;
        Thumbnails?.Pump();
        Current.Frame(step, canvas, s.Renderer);
        if (shotAsked != null) TakeShot();
    }

    /// <summary>A click (press and release in one frame) at a screen point, then a quiet frame.</summary>
    public void Click(Vector2 at)
    {
        Resting = new(-1, -1);
        if (Current == null) throw new InvalidOperationException("no shell to click in (run `shell level` or `shell studio` first)");
        Frame(new ShellInput { Pointer = at });
        Frame(new ShellInput { Pointer = at, Pressed = true, Released = true });
        Frame(new ShellInput { Pointer = at });
    }

    /// <summary>Typing: the text arrives in one frame, as the window would give it.</summary>
    public void Type(string text)
    {
        if (Current == null) throw new InvalidOperationException("no shell to type in");
        Frame(new ShellInput { Pointer = new(-1, -1), Typed = text });
    }

    /// <summary>Editing keys pressed in one frame (enter, escape, backspace, tab, delete, ctrl+z …).</summary>
    public void Key(ShellKeys keys)
    {
        if (Current == null) throw new InvalidOperationException("no shell to press keys in");
        Frame(new ShellInput { Pointer = new(-1, -1), Keys = keys });
    }

    public enum Button { Left, Right, Middle }

    /// <summary>A drag: press <paramref name="button"/> at <paramref name="from"/>, move in steps, release at
    /// <paramref name="to"/>, with <paramref name="hold"/> keys held throughout (Alt for orbit and zoom).</summary>
    public void Drag(Vector2 from, Vector2 to, Button button = Button.Left, ViewKeys hold = ViewKeys.None, int steps = 8, bool release = true)
    {
        Resting = new(-1, -1);
        if (Current == null) throw new InvalidOperationException("no shell to drag in");
        bool left = button == Button.Left, right = button == Button.Right, middle = button == Button.Middle;
        Frame(new ShellInput { Pointer = from, Down = hold });
        Frame(new ShellInput { Pointer = from, Pressed = left, Held = left, RightHeld = right, MiddleHeld = middle, Down = hold });
        var last = from;
        for (int i = 1; i <= steps; i++)
        {
            var p = Vector2.Lerp(from, to, i / (float)steps);
            Frame(new ShellInput { Pointer = p, Held = left, RightHeld = right, MiddleHeld = middle, Delta = p - last, Down = hold });
            last = p;
        }
        if (!release) { Resting = to; return; }
        Frame(new ShellInput { Pointer = to, Released = left, Down = hold });
        Frame(new ShellInput { Pointer = to });
    }

    /// <summary>Two fingers on the view's middle, <paramref name="spread"/> points apart side by side, spread to
    /// <paramref name="spreadTo"/> while their middle moves by <paramref name="move"/>, then lifted (a pinch).</summary>
    public void TwoFingers(float spread, float spreadTo, Vector2 move, int steps = 10)
    {
        var mid = ViewCentre();
        static ShellInput At(Vector2 m, float sp) =>
            new() { Pointer = m - new Vector2(sp / 2, 0), Finger2 = m + new Vector2(sp / 2, 0), Fingers = 2, Held = true };
        Frame(new ShellInput { Pointer = mid - new Vector2(spread / 2, 0), Fingers = 1, Held = true, Pressed = true });
        Frame(At(mid, spread));
        for (int i = 1; i <= steps; i++) Frame(At(mid + move * (i / (float)steps), spread + (spreadTo - spread) * i / steps));
        var end = mid + move - new Vector2(spreadTo / 2, 0);
        Frame(new ShellInput { Pointer = end, Fingers = 1, Held = true });
        Frame(new ShellInput { Pointer = end, Released = true });
        Frame(new ShellInput { Pointer = mid + move });
    }

    /// <summary>Lets go of a drag left held ("drag … held"): the button comes up where it rests.</summary>
    public void Drop()
    {
        if (Current == null) throw new InvalidOperationException("no shell to drop in");
        var at = Resting;
        Frame(new ShellInput { Pointer = at, Released = true });
        Frame(new ShellInput { Pointer = at });
    }

    /// <summary>Flying: the right button held at the view's middle with <paramref name="keys"/> held for
    /// <paramref name="frames"/> frames (a sixtieth of a second each).</summary>
    public void Fly(ViewKeys keys, int frames)
    {
        var at = ViewCentre();
        Frame(new ShellInput { Pointer = at });
        for (int i = 0; i < frames; i++) Frame(new ShellInput { Pointer = at, RightHeld = true, Down = keys, Dt = 1 / 60f });
        Frame(new ShellInput { Pointer = at });
    }

    /// <summary>The wheel turned <paramref name="notches"/> over the view's middle (with the right button: fly speed).</summary>
    public void Wheel(float notches, bool rightHeld = false) => Wheel(notches, ViewCentre(), rightHeld);

    /// <summary>The wheel turned with the pointer at <paramref name="at"/> (a panel scrolls under it).</summary>
    public void Wheel(float notches, System.Numerics.Vector2 at, bool rightHeld = false)
    {
        Frame(new ShellInput { Pointer = at, RightHeld = rightHeld });
        Frame(new ShellInput { Pointer = at, RightHeld = rightHeld, Wheel = notches });
        Frame(new ShellInput { Pointer = at });
    }

    /// <summary>View keys pressed for one frame (F frames the selection), then frames for the move to finish.</summary>
    public void Tap(ViewKeys keys, int frames = 20)
    {
        var at = new Vector2(-1, -1);
        Frame(new ShellInput { Pointer = at, Down = keys, Hit = keys });
        for (int i = 0; i < frames; i++) Frame(new ShellInput { Pointer = at, Dt = 1 / 60f });
    }

    /// <summary>Where the pointer rests for a screenshot: set by <see cref="Hover"/>, off screen after anything else.</summary>
    public Vector2 Resting { get; private set; } = new(-1, -1);

    /// <summary>The pointer resting at a screen point for some frames (handles fade in near the selection).</summary>
    public void Hover(Vector2 at, int frames = 30)
    {
        Resting = at;
        for (int i = 0; i < frames; i++) Frame(new ShellInput { Pointer = at, Dt = 1 / 60f });
    }

    public Vector2 ViewCentre()
    {
        if (Current == null) throw new InvalidOperationException("no shell");
        Frame(new ShellInput { Pointer = new(-1, -1) });
        return Current.ViewRect.Center;
    }

    public Vector2 Locate(string label)
    {
        if (Current == null) throw new InvalidOperationException("no shell to click in (run `shell level` or `shell studio` first)");
        Frame(new ShellInput { Pointer = new(-1, -1) });
        return (Current.Find(label) ?? throw new ArgumentException($"no \"{label}\" in the {Current.Name} shell")).Center;
    }

    public void Dispose()
    {
        Current?.Dispose();
        if (s.Renderer != null) s.Renderer.Overlay = null;
        Thumbnails?.Dispose();
        overlay?.Dispose();
    }
}
