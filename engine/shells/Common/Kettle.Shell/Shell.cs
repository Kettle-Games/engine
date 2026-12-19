using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.UI;

namespace Kettle.Shells;

/// <summary>The pointer this frame, from the window or from a script.</summary>
public struct ShellInput
{
    public Vector2 Pointer;
    public bool Pressed, Released, Held;
    public bool PanHeld;
    public Vector2 PanDelta;
    public float Wheel;
}

/// <summary>An editor shell: a way of looking at and editing the game. It holds no game state (only how it looks: the
/// view, the chosen tool), reads the kernel, and changes things only by sending the kernel command lines. Switching
/// shells is throwing one away and making another.</summary>
public interface IShell : IDisposable
{
    string Name { get; }
    /// <summary>Lays out, handles <paramref name="input"/> (sending commands), draws into the canvas and sets the
    /// renderer's view.</summary>
    void Frame(in ShellInput input, UiCanvas canvas, Renderer renderer);
    /// <summary>Where the widget with this label was last drawn (for scripted clicks), or null.</summary>
    Rect? Find(string label);
    /// <summary>The world point under a screen point in the shell's main view, if it has one.</summary>
    Vector3? WorldAt(Vector2 screen);
    /// <summary>The screen point of a world point in the main view, if it has one.</summary>
    Vector2? ScreenOf(Vector3 world);
}

/// <summary>Sends command lines for a shell (always as <see cref="Who.Mouse"/>) and keeps what it sent and what came
/// back, so a session's clicks can be replayed as plain commands.</summary>
public sealed class CommandSender
{
    readonly Kettle.Kernel.Kernel kernel;
    public readonly List<string> Sent = new();
    public string LastAnswer { get; private set; } = "";
    public bool LastOk { get; private set; } = true;

    public CommandSender(Kettle.Kernel.Kernel kernel) { this.kernel = kernel; }

    public bool Send(string line)
    {
        var a = kernel.Run(line, Who.Mouse);
        LastAnswer = a.Text;
        LastOk = a.Ok;
        if (a.Ok) Sent.Add(line);
        else Log.Warn($"shell: `{line}` refused: {a.Text}");
        return a.Ok;
    }
}
