using System.Numerics;
using Kettle;
using Kettle.Shells;
using Kettle.Shells.Level;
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
    public static readonly string[] Names = { "level", "none" };

    public ShellHost(Session session)
    {
        s = session;
    }

    /// <summary>The canvas and overlay, made when the first shell needs them.</summary>
    void Ready()
    {
        if (canvas != null) return;
        var font = UiFont.LoadSystem();
        if (s.Renderer != null)
        {
            overlay = new UiOverlay(s.Device, s.Shaders, font);
            canvas = overlay.Canvas;
        }
        else
        {
            canvas = new UiCanvas(font);
            canvas.Begin(1280, 720);
        }
    }

    public void Switch(string name)
    {
        if (Current is LevelShell old) sentBefore.AddRange(old.Commands.Sent);
        Current?.Dispose();
        if (name != "none") Ready();
        Current = name switch
        {
            "level" => new LevelShell(s.Kernel),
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
    public IEnumerable<string> Sent => Current is LevelShell l ? sentBefore.Concat(l.Commands.Sent) : sentBefore;

    public void Frame(in ShellInput input) => Current?.Frame(input, canvas, s.Renderer);

    /// <summary>A click (press and release in one frame) at a screen point, then a quiet frame.</summary>
    public void Click(Vector2 at)
    {
        if (Current == null) throw new InvalidOperationException("no shell to click in (run `shell level` first)");
        Frame(new ShellInput { Pointer = at });
        Frame(new ShellInput { Pointer = at, Pressed = true, Released = true });
        Frame(new ShellInput { Pointer = at });
    }

    public Vector2 Locate(string label)
    {
        if (Current == null) throw new InvalidOperationException("no shell to click in (run `shell level` first)");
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
