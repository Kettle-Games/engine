using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.UI;

namespace Kettle.Shells;

// the shell's own rectangle, not Unity's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>Editing keys pressed this frame (the platform's TextInput.Keys, bit for bit).</summary>
[Flags]
public enum ShellKeys
{
    None = 0, Enter = 1, Escape = 2, Backspace = 4, Delete = 8, Tab = 16, Left = 32, Right = 64, Up = 128, Down = 256,
    Home = 512, End = 1024, Z = 2048, Y = 4096, S = 8192, A = 16384, Ctrl = 1 << 20, Shift = 1 << 21,
}

/// <summary>Keys the scene view reads while held (flying, Alt for orbit and zoom) or pressed (F frames).</summary>
[Flags]
public enum ViewKeys
{
    None = 0, W = 1, A = 2, S = 4, D = 8, Q = 16, E = 32, Shift = 64, Alt = 128, Ctrl = 256, F = 512, R = 1024,
    // the shell's own keys (tapped): panels H, I, P; Ctrl K search, Ctrl Shift N add, X local/world, T rect,
    // F2 pause, F3 step, F4 Editor | Game, C the console, Ctrl P play/stop, Ctrl L save play mode edits
    H = 1 << 11, I = 1 << 12, P = 1 << 13, K = 1 << 14, N = 1 << 15, X = 1 << 16, T = 1 << 17, F2 = 1 << 19, C = 1 << 20, L = 1 << 21,
    // [ and ]: the brush's size
    BracketLeft = 1 << 22, BracketRight = 1 << 23, F3 = 1 << 24, F4 = 1 << 25,
    // held: the brush wheel (EditorSpec 4.15, R7Wheel)
    Tab = 1 << 26,
}

/// <summary>The pointer and keyboard this frame, from the window or from a script. Positions are in points.</summary>
public struct ShellInput
{
    public Vector2 Pointer;
    /// <summary>The left button: pressed or released this frame, held now.</summary>
    public bool Pressed, Released, Held;
    public bool RightHeld, MiddleHeld;
    /// <summary>How far the pointer moved since the last frame, in points.</summary>
    public Vector2 Delta;
    public float Wheel;
    /// <summary>Seconds since the last frame (0: a sixtieth).</summary>
    public float Dt;
    /// <summary>View keys held now, and pressed this frame.</summary>
    public ViewKeys Down, Hit;
    /// <summary>Characters typed this frame (null when none).</summary>
    public string Typed;
    public ShellKeys Keys;
    /// <summary>Fingers on the screen now (0 with a mouse). The first finger is <see cref="Pointer"/> (with Pressed, Held
    /// and Released as the left button); with two or more, <see cref="Finger2"/> is the second. Two fingers pinch
    /// (the spread between them zooms) and pan (their middle carries the world).</summary>
    public int Fingers;
    public Vector2 Finger2;

    public readonly bool Key(ShellKeys k) => (Keys & k) == k;
    public readonly bool Is(ViewKeys k) => (Down & k) == k;
    public readonly bool Tapped(ViewKeys k) => (Hit & k) == k;
}

/// <summary>How a shell is driven. <see cref="Desktop"/>: a mouse and keyboard, with the scene view's desktop gestures
/// (right-drag looks, right + WASD flies, middle-drag pans, Alt + left orbits, Alt + right zooms, the wheel dollies,
/// F frames). <see cref="Touch"/>: fingers (one drags to orbit, two pinch to zoom and pan together, a tap picks).</summary>
public enum ShellInputStyle { Desktop, Touch }

/// <summary>The screen a shell is laid out for (points) and how it's driven: checks that run every shell lay out at
/// this size and try its own gestures. Any shell still works at any size; this is the one it's made for.</summary>
public readonly record struct ShellForm(int Width, int Height, ShellInputStyle Input)
{
    /// <summary>A desktop window, 1280 × 720, mouse and keyboard (the default).</summary>
    public static readonly ShellForm Desktop = new(1280, 720, ShellInputStyle.Desktop);
    /// <summary>A phone held upright, 390 × 844, by touch.</summary>
    public static readonly ShellForm Phone = new(390, 844, ShellInputStyle.Touch);
}

/// <summary>An editor shell: a way of looking at and editing the game. It holds no game state (only how it looks: the
/// view, the chosen tool), reads the kernel, and changes things only by sending the kernel command lines. Switching
/// shells is throwing one away and making another.</summary>
public interface IShell : IDisposable
{
    string Name { get; }
    /// <summary>Lays out, handles <paramref name="input"/> (sending commands), draws into the canvas and sets the
    /// renderer's view.</summary>
    void Frame(in ShellInput input, UiCanvas canvas, SceneRenderer renderer);
    /// <summary>Where the widget with this label was last drawn (for scripted clicks), or null.</summary>
    Rect? Find(string label);
    /// <summary>The world point under a screen point in the shell's main view, if it has one.</summary>
    Vector3? WorldAt(Vector2 screen);
    /// <summary>The screen point of a world point in the main view, if it has one.</summary>
    Vector2? ScreenOf(Vector3 world);
    /// <summary>The main view's rectangle (points), as last laid out.</summary>
    Rect ViewRect { get; }
    /// <summary>The main view's camera, if it has one.</summary>
    SceneCamera Camera { get; }
    /// <summary>The lines this shell sent the kernel.</summary>
    CommandSender Commands { get; }
    /// <summary>Every panel up (<see cref="PanelMode.All"/>), or only what's needed (<see cref="PanelMode.Focus"/>).</summary>
    PanelMode Panels { get; set; }
    /// <summary>The screen it's made for and how it's driven (<see cref="ShellForm.Desktop"/> unless it says).</summary>
    ShellForm Form => ShellForm.Desktop;
}

/// <summary>Sends command lines for a shell (as <see cref="Who.Mouse"/>, or the command bar's) and keeps what it sent and what came
/// back, so a session's clicks can be replayed as plain commands.</summary>
public sealed class CommandSender
{
    readonly Kettle.Kernel.Kernel kernel;
    public readonly List<string> Sent = new();
    public string LastAnswer { get; private set; } = "";
    public bool LastOk { get; private set; } = true;

    public CommandSender(Kettle.Kernel.Kernel kernel) { this.kernel = kernel; }

    public bool Send(string line) => Send(line, Who.Mouse);

    /// <summary>Shows a refusal the shell decided on itself (nothing was sent).</summary>
    public void LastRefusal(string why) { LastAnswer = why; LastOk = false; Refused?.Invoke(why); }

    /// <summary>Raised with the reason whenever a line is refused (or the shell refuses something itself): focus mode
    /// shows it as an amber toast.</summary>
    public event Action<string> Refused;

    /// <summary>The host's own lines, which aren't kernel commands: <c>shot FILE</c> and <c>capture start FILE</c> /
    /// <c>capture stop</c> (a PNG of the window, a clip of the game). The editor sets this; null (a check, a host with no
    /// screen) sends them to the kernel like any line, which refuses them. FILE is relative to the project.</summary>
    public Func<string, Answer> Host;

    /// <summary>True for a line <see cref="Host"/> runs: <c>shot …</c> or <c>capture …</c>.</summary>
    public static bool IsHostLine(string line) =>
        line.StartsWith("shot ", StringComparison.Ordinal) || line.StartsWith("capture ", StringComparison.Ordinal);

    /// <summary>When it answers true (running with Live edit off), structure edits (create, place, delete, rename,
    /// active, reparent, add, remove) go as <c>now …</c>: the running game only.</summary>
    public Func<bool> ForNow;
    static readonly string[] StructureVerbs = { "create ", "place ", "delete ", "rename ", "active ", "reparent ", "add ", "remove " };

    /// <summary>Raised with the kernel's answer when a structure edit went as <c>now …</c>.</summary>
    public event Action<string> SentForNow;

    /// <summary>True when the last line sent went as <c>now …</c>.</summary>
    public bool LastForNow { get; private set; }

    /// <summary>A line typed into the shell's command bar goes as <see cref="Who.Bar"/>.</summary>
    public bool Send(string line, Who who)
    {
        LastForNow = false;
        if (Host != null && IsHostLine(line))
        {
            var h = Host(line);
            LastAnswer = h.Text;
            LastOk = h.Ok;
            if (h.Ok) Sent.Add(line);
            else { Log.Warn($"shell: `{line}` refused: {h.Text}"); Refused?.Invoke(h.Text); }
            return h.Ok;
        }
        if (ForNow != null && who != Who.Bar && ForNow())
            foreach (var v in StructureVerbs)
                if (line.StartsWith(v, StringComparison.Ordinal)) { line = "now " + line; LastForNow = true; break; }
        var a = kernel.Run(line, who);
        LastAnswer = a.Text;
        LastOk = a.Ok;
        if (a.Ok) { Sent.Add(line); if (LastForNow) SentForNow?.Invoke(a.Text); }
        else { Log.Warn($"shell: `{line}` refused: {a.Text}"); Refused?.Invoke(a.Text); }
        return a.Ok;
    }
}
