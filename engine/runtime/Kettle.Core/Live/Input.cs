using Kettle.Platform;

namespace Kettle;

/// <summary>Named axes and buttons, read by game code with Unity's names (<c>Input.GetAxis("Horizontal")</c>,
/// <c>Input.GetButtonDown("Jump")</c>). Hosts feed it: the player from the keyboard, the editor's script runner from
/// <c>hold</c>/<c>press</c> lines. The device layer (milestone 8) will feed the same names. Reading allocates nothing.</summary>
public static class Input
{
    const int Max = 512;
    static readonly string[] names = new string[Max];
    static readonly float[] axis = new float[Max];
    static readonly bool[] held = new bool[Max], tapped = new bool[Max];   // fed between frames
    static readonly bool[] now = new bool[Max], before = new bool[Max];    // this frame and the one before
    static int count;

    /// <summary>The standard names every game can rely on.</summary>
    public const string Horizontal = "Horizontal", Vertical = "Vertical", Jump = "Jump", Fire = "Fire";

    static Input() { Slot(Horizontal); Slot(Vertical); Slot(Jump); Slot(Fire); }

    static int Find(string name)
    {
        for (int i = 0; i < count; i++) if (string.Equals(names[i], name, StringComparison.Ordinal)) return i;
        return -1;
    }

    static int Slot(string name)
    {
        int i = Find(name);
        if (i >= 0) return i;
        if (count == Max) throw new InvalidOperationException($"more than {Max} input names");
        names[count] = name;
        return count++;
    }

    /// <summary>-1..1 for an axis; 1 or 0 for a button.</summary>
    public static float GetAxis(string name)
    {
        int i = Find(name);
        if (i < 0) return 0;
        return axis[i] != 0 ? axis[i] : now[i] ? 1 : 0;
    }

    public static bool GetButton(string name) { int i = Find(name); return i >= 0 && now[i]; }

    /// <summary>True on the one frame the button went down.</summary>
    public static bool GetButtonDown(string name) { int i = Find(name); return i >= 0 && now[i] && !before[i]; }

    /// <summary>True on the one frame the button came up.</summary>
    public static bool GetButtonUp(string name) { int i = Find(name); return i >= 0 && before[i] && !now[i]; }

    // ---- by slot (the Input System's controls read these; nothing allocates) ----

    /// <summary>The value fed to a slot: its axis (unclamped for a value fed with <see cref="SetValue"/>), else 1 while
    /// its button is down.</summary>
    public static float ValueAt(int slot) => axis[slot] != 0 ? axis[slot] : now[slot] ? 1 : 0;
    public static bool HeldAt(int slot) => now[slot];
    public static bool PressedAt(int slot) => now[slot] && !before[slot];
    public static bool ReleasedAt(int slot) => before[slot] && !now[slot];

    /// <summary>Called at the start of each frame once the slots have their new values (the Input System updates its
    /// actions here, before any phase runs).</summary>
    public static Action FrameStarted;

    // ---- feeding (hosts) ----

    /// <summary>Holds a value without clamping it (mouse movement in pixels, scroll). Takes effect from the next frame.</summary>
    public static void SetValue(string name, float value) => axis[Slot(name)] = value;

    /// <summary>Holds an axis at a value (0 lets go). Takes effect from the next frame.</summary>
    public static void SetAxis(string name, float value) => axis[Slot(name)] = Math.Clamp(value, -1f, 1f);

    /// <summary>Holds or releases a button. Takes effect from the next frame.</summary>
    public static void SetButton(string name, bool down) => held[Slot(name)] = down;

    /// <summary>Presses a button for exactly one frame (the next one), then lets go.</summary>
    public static void Tap(string name) => tapped[Slot(name)] = true;

    /// <summary>The default keyboard mapping for a window: WASD or arrows move, Space jumps, Enter fires. Hosts call it
    /// once a frame after pumping the window's events.</summary>
    public static void ReadKeyboard()
    {
        SetAxis(Horizontal, Keyboard.Axis(Keyboard.Key.A, Keyboard.Key.D, Keyboard.Key.Left, Keyboard.Key.Right));
        SetAxis(Vertical, Keyboard.Axis(Keyboard.Key.S, Keyboard.Key.W, Keyboard.Key.Down, Keyboard.Key.Up));
        SetButton(Jump, Keyboard.Down(Keyboard.Key.Space));
        SetButton(Fire, Keyboard.Down(Keyboard.Key.Enter));
    }

    /// <summary>Everything let go (a restart, or a new script).</summary>
    public static void Clear()
    {
        Array.Clear(axis); Array.Clear(held); Array.Clear(tapped); Array.Clear(now); Array.Clear(before);
    }

    // ---- recording and replay (the Input module's recorder uses these) ----

    /// <summary>Sees, and may replace, what was fed for a frame just before the frame reads it.</summary>
    public interface IFeed { void BeforeFrame(long frame); }

    /// <summary>The recorder or player of input, if one is attached.</summary>
    public static IFeed Feed;

    public static int NameCount => count;
    public static string NameAt(int slot) => names[slot];
    public static int SlotOf(string name) => Slot(name);

    /// <summary>What was fed for the coming frame: the axis held and whether the button is down (held or tapped).</summary>
    public static void Fed(int slot, out float axisValue, out bool down) { axisValue = axis[slot]; down = held[slot] || tapped[slot]; }

    /// <summary>Replaces what was fed for the coming frame (replay).</summary>
    public static void Set(int slot, float axisValue, bool down) { axis[slot] = axisValue; held[slot] = down; tapped[slot] = false; }

    /// <summary>Called by the runtime at the start of each frame, before any phase runs.</summary>
    internal static void NewFrame(long frame)
    {
        Feed?.BeforeFrame(frame);
        for (int i = 0; i < count; i++)
        {
            before[i] = now[i];
            now[i] = held[i] || tapped[i];
            tapped[i] = false;
        }
        FrameStarted?.Invoke();
    }
}
