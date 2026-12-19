using System.Numerics;
using Kettle;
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
    public static readonly string[] Names = { "level", "studio", "none" };
    /// <summary>The UI scale in force (pixels per point).</summary>
    public float Scale { get; private set; } = 1;
    public UiCanvas Canvas => canvas;

    public ShellHost(Session session, float scale = 1)
    {
        s = session;
        Scale = Math.Clamp(scale, 0.5f, 4);
    }

    UiFont Bake(float scale) => UiFont.LoadSystem(Theme.TextNormal, Theme.TextLarge, scale);

    /// <summary>The canvas and overlay, made when the first shell needs them.</summary>
    void Ready()
    {
        if (canvas != null) return;
        var font = Bake(Scale);
        if (s.Renderer != null)
        {
            overlay = new UiOverlay(s.Device, s.Shaders, font);
            canvas = overlay.Canvas;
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
        var font = Bake(scale);
        if (overlay != null) overlay.SetFont(font, scale);
        else canvas.SetFont(font, scale);
        Log.Info($"ui scale {scale:0.##}");
    }

    public void Switch(string name)
    {
        if (Current != null) sentBefore.AddRange(Current.Commands.Sent);
        Current?.Dispose();
        if (name != "none") Ready();
        Current = name switch
        {
            "level" => new LevelShell(s.Kernel),
            "studio" => new StudioShell(s.Kernel),
            "none" => null,
            _ => throw new ArgumentException($"no shell \"{name}\" (shells: {string.Join(", ", Names)})"),
        };
        if (s.Renderer != null)
        {
            s.Renderer.Overlay = Current == null ? null : overlay;
            if (Current == null) s.Renderer.UseSceneCamera();
        }
        Log.Info("shell: " + name);
    }

    /// <summary>Every command line the shells sent this session, in order.</summary>
    public IEnumerable<string> Sent => Current != null ? sentBefore.Concat(Current.Commands.Sent) : sentBefore;

    public void Frame(in ShellInput input) => Current?.Frame(input, canvas, s.Renderer);

    /// <summary>A click (press and release in one frame) at a screen point, then a quiet frame.</summary>
    public void Click(Vector2 at)
    {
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

    /// <summary>A drag with the left button: press at <paramref name="from"/>, move in steps, release at
    /// <paramref name="to"/>; or, with <paramref name="orbit"/>, the right button (the views' camera).</summary>
    public void Drag(Vector2 from, Vector2 to, bool orbit = false, int steps = 8)
    {
        if (Current == null) throw new InvalidOperationException("no shell to drag in");
        Frame(new ShellInput { Pointer = from });
        if (!orbit) Frame(new ShellInput { Pointer = from, Pressed = true, Held = true });
        var last = from;
        for (int i = 1; i <= steps; i++)
        {
            var p = Vector2.Lerp(from, to, i / (float)steps);
            Frame(new ShellInput { Pointer = p, Held = !orbit, PanHeld = orbit, PanDelta = p - last });
            last = p;
        }
        Frame(new ShellInput { Pointer = to, Released = !orbit });
        Frame(new ShellInput { Pointer = to });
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
        overlay?.Dispose();
    }
}
