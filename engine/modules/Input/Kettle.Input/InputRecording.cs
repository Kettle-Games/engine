using System.Globalization;
using System.Text;

namespace Kettle;

/// <summary>
/// Every frame's input, recorded or played back. Attach it with <see cref="Record"/> or <see cref="Play"/>; the
/// runtime calls it at the start of each frame. A recording keeps only changes, and is a small text file:
/// <code>
/// kettle-input 1
/// names Horizontal Vertical Jump Fire
/// 12 Horizontal=1
/// 30 Jump=down
/// 31 Jump=up Horizontal=0
/// </code>
/// Frames count from the first recorded one. Played back in a deterministic runtime, the game sees exactly the same
/// input, so it does the same. Recording allocates only when its buffer grows; playback allocates nothing.
/// </summary>
public sealed class InputRecording : Input.IFeed
{
    public struct Change { public int Frame; public int Slot; public float Axis; public bool Down; }

    readonly List<string> names = new();
    Change[] changes = new Change[256];
    int count;
    // state as of the last frame seen, per recording slot
    float[] axes = new float[32];
    bool[] downs = new bool[32];
    int[] runtimeSlot = new int[32];   // recording slot → Input slot
    long first = -1;
    int cursor;
    bool playing;

    public int Changes => count;
    /// <summary>The frame of the last recorded change (or mark).</summary>
    public int LastFrame => Math.Max(count == 0 ? 0 : changes[count - 1].Frame, marks.Count == 0 ? 0 : marks.Values.Max());
    public int Frames { get; private set; }
    public bool Playing => playing;
    /// <summary>Playback reached the end of the recording (input stays as it last was).</summary>
    public bool Finished => playing && cursor >= count && first >= 0;
    public IReadOnlyList<string> Names => names;

    readonly Dictionary<string, int> marks = new(StringComparer.Ordinal);
    /// <summary>Named frames (the Mark key while recording): shot lists start shots at them.</summary>
    public IReadOnlyDictionary<string, int> Marks => marks;

    /// <summary>Marks the current recorded frame with a label (a later mark of the same label wins). Returns it.</summary>
    public string Mark(string label = null)
    {
        label ??= "mark" + (marks.Count + 1).ToString(CultureInfo.InvariantCulture);
        if (label.Length == 0 || label.Any(char.IsWhiteSpace)) throw new ArgumentException("a mark is one word");
        marks[label] = Math.Max(0, Frames - 1);
        return label;
    }

    /// <summary>Starts recording what hosts feed from the next frame on.</summary>
    public static InputRecording Record()
    {
        var r = new InputRecording();
        Input.Feed = r;
        return r;
    }

    /// <summary>Plays this recording from the next frame on, in place of hosts' input.</summary>
    public void Play()
    {
        playing = true; cursor = 0; first = -1;
        Array.Clear(axes); Array.Clear(downs);
        for (int i = 0; i < names.Count; i++) runtimeSlot[i] = Input.SlotOf(names[i]);
        Input.Clear();
        Input.Feed = this;
    }

    /// <summary>Detaches (recording stops; playback stops and input is let go).</summary>
    public void Stop()
    {
        if (Input.Feed == this) Input.Feed = null;
        if (playing) Input.Clear();
    }

    public void BeforeFrame(long frame)
    {
        if (first < 0) first = frame;
        int f = (int)(frame - first);
        Frames = f + 1;
        if (playing) { PlayFrame(f); return; }
        int n = Input.NameCount;
        while (names.Count < n)
        {
            if (names.Count == axes.Length) Grow();
            runtimeSlot[names.Count] = names.Count;
            names.Add(Input.NameAt(names.Count));
        }
        for (int i = 0; i < n; i++)
        {
            Input.Fed(i, out float a, out bool d);
            if (a == axes[i] && d == downs[i]) continue;
            axes[i] = a; downs[i] = d;
            if (count == changes.Length) Array.Resize(ref changes, count * 2);
            changes[count++] = new Change { Frame = f, Slot = i, Axis = a, Down = d };
        }
    }

    void PlayFrame(int f)
    {
        while (cursor < count && changes[cursor].Frame <= f)
        {
            ref var c = ref changes[cursor++];
            axes[c.Slot] = c.Axis; downs[c.Slot] = c.Down;
        }
        for (int i = 0; i < names.Count; i++) Input.Set(runtimeSlot[i], axes[i], downs[i]);
    }

    void Grow()
    {
        Array.Resize(ref axes, axes.Length * 2); Array.Resize(ref downs, downs.Length * 2); Array.Resize(ref runtimeSlot, runtimeSlot.Length * 2);
    }

    // ---- the file ----

    public string ToText()
    {
        var sb = new StringBuilder("kettle-input 1\nnames");
        foreach (var n in names) sb.Append(' ').Append(n);
        sb.Append('\n');
        for (int i = 0; i < count;)
        {
            int f = changes[i].Frame;
            sb.Append(f.ToString(CultureInfo.InvariantCulture));
            for (; i < count && changes[i].Frame == f; i++)
            {
                var c = changes[i];
                sb.Append(' ').Append(names[c.Slot]).Append('=');
                // an axis value, or down/up for a button change with no axis
                if (c.Axis != 0 || !IsButtonChange(i)) sb.Append(c.Axis.ToString("R", CultureInfo.InvariantCulture)).Append(c.Down ? ",down" : "");
                else sb.Append(c.Down ? "down" : "up");
            }
            sb.Append('\n');
        }
        foreach (var (label, frame) in marks.OrderBy(m => m.Value)) sb.Append("mark ").Append(frame.ToString(CultureInfo.InvariantCulture)).Append(' ').Append(label).Append('\n');
        return sb.ToString();
    }

    bool IsButtonChange(int i)
    {
        // the previous state of this slot: was the axis also 0? then only the button changed
        for (int j = i - 1; j >= 0; j--) if (changes[j].Slot == changes[i].Slot) return changes[j].Axis == 0;
        return true;
    }

    public void Save(string path) => File.WriteAllText(path, ToText());

    public static InputRecording Load(string path) => Parse(File.ReadAllText(path), path);

    public static InputRecording Parse(string text, string where = "input")
    {
        var r = new InputRecording();
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length < 2 || lines[0].Trim() != "kettle-input 1" || !lines[1].StartsWith("names", StringComparison.Ordinal))
            throw new FormatException($"{where}: not a kettle-input 1 file");
        foreach (var n in lines[1].Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1)) { if (r.names.Count == r.axes.Length) r.Grow(); r.names.Add(n); }
        var state = new (float axis, bool down)[r.names.Count];
        for (int li = 2; li < lines.Length; li++)
        {
            var parts = lines[li].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts[0] == "mark")
            {
                if (parts.Length != 3 || !int.TryParse(parts[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int mf)) throw new FormatException($"{where}:{li + 1}: expected `mark FRAME LABEL`");
                r.marks[parts[2]] = mf;
                continue;
            }
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int f)) throw new FormatException($"{where}:{li + 1}: \"{parts[0]}\" isn't a frame");
            for (int k = 1; k < parts.Length; k++)
            {
                int eq = parts[k].IndexOf('=');
                int slot = eq < 0 ? -1 : r.names.IndexOf(parts[k][..eq]);
                if (slot < 0) throw new FormatException($"{where}:{li + 1}: \"{parts[k]}\" isn't name=value for a listed name");
                string v = parts[k][(eq + 1)..];
                var (axis, down) = state[slot];
                if (v == "down") down = true;
                else if (v == "up") down = false;
                else
                {
                    var bits = v.Split(',');
                    axis = float.Parse(bits[0], CultureInfo.InvariantCulture);
                    down = bits.Length > 1 && bits[1] == "down";
                }
                state[slot] = (axis, down);
                if (r.count == r.changes.Length) Array.Resize(ref r.changes, r.count * 2);
                r.changes[r.count++] = new Change { Frame = f, Slot = slot, Axis = axis, Down = down };
            }
        }
        return r;
    }
}
