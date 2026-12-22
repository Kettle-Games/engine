using System.Globalization;
using System.Text;

namespace Kettle.Capture;

/// <summary>
/// A re-run kept near a live game, so a clip after a long session starts from there instead of from the start (goal 4).
/// A game's state can't be saved whole (private fields, physics, playing sounds), so the snapshot is a second runtime
/// that plays the same frames: the live <see cref="ReplayBuffer"/> sends what it gains
/// (<see cref="ReplayBuffer.WriteSince"/>) and this takes it (<see cref="Take"/>), feeds it to the game as input and
/// runs the frames (<see cref="Advance"/>) up to where it's told, staying behind the live game by the longest clip.
/// When a clip is asked for, <see cref="Matches"/> checks that what it played is the clip's run so far, and the render
/// runs on from <see cref="Ran"/> (<see cref="RenderSettings.RanFrames"/>).
/// </summary>
public sealed class ClipFollower : Input.IFeed
{
    readonly List<string> names = new();
    readonly List<int> slots = new();
    readonly List<InputRecording.Change> changes = new();
    readonly List<float> seconds = new(), speeds = new();
    float[] axes = new float[32];
    bool[] downs = new bool[32];
    long first = -1;
    int cursor;

    /// <summary>Frames run so far.</summary>
    public int Ran { get; private set; }
    /// <summary>Frames whose steps have come (it can run this far).</summary>
    public int Known => seconds.Count;

    /// <summary>Feeds the game from the next frame on.</summary>
    public ClipFollower Play()
    {
        Input.Clear();
        Input.Feed = this;
        return this;
    }

    /// <summary>One line the live buffer wrote: names, a frame's input changes ("in F name=axis[,down] …") or steps
    /// ("steps FROM seconds speed …", frames in order).</summary>
    public void Take(string line)
    {
        var parts = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length == 0) return;
        switch (parts[0])
        {
            case "names":
                for (int i = names.Count + 1; i < parts.Length; i++)
                {
                    names.Add(parts[i]);
                    slots.Add(Input.SlotOf(parts[i]));
                    if (names.Count > axes.Length) { Array.Resize(ref axes, axes.Length * 2); Array.Resize(ref downs, downs.Length * 2); }
                }
                break;
            case "in":
            {
                int f = int.Parse(parts[1], CultureInfo.InvariantCulture);
                for (int k = 2; k < parts.Length; k++)
                {
                    int eq = parts[k].IndexOf('=');
                    int slot = eq < 0 ? -1 : names.IndexOf(parts[k][..eq]);
                    if (slot < 0) throw new FormatException($"\"{parts[k]}\" isn't name=value for a name sent");
                    var bits = parts[k][(eq + 1)..].Split(',');
                    changes.Add(new InputRecording.Change { Frame = f, Slot = slot, Axis = float.Parse(bits[0], CultureInfo.InvariantCulture), Down = bits.Length > 1 && bits[1] == "down" });
                }
                break;
            }
            case "steps":
            {
                int from = int.Parse(parts[1], CultureInfo.InvariantCulture);
                if (from != seconds.Count) throw new FormatException($"steps from frame {from}; {seconds.Count} came before");
                for (int k = 2; k + 1 < parts.Length; k += 2)
                {
                    seconds.Add(float.Parse(parts[k], CultureInfo.InvariantCulture));
                    speeds.Add(float.Parse(parts[k + 1], CultureInfo.InvariantCulture));
                }
                break;
            }
            default: throw new FormatException($"\"{parts[0]}\": names, in or steps");
        }
    }

    /// <summary>Runs the game's frames, each at its own step and speed, up to <paramref name="to"/> (or as far as the
    /// steps have come), at most <paramref name="most"/> of them. Returns how many ran.</summary>
    public int Advance(Runtime runtime, int to, int most = int.MaxValue)
    {
        int n = 0;
        to = Math.Min(to, seconds.Count);
        bool deterministic = runtime.Deterministic;
        float speed = runtime.Speed;
        runtime.Deterministic = false;   // its own steps, as an offline render with steps runs them
        try
        {
            while (Ran < to && n < most)
            {
                runtime.Speed = speeds[Ran];
                runtime.Tick(seconds[Ran]);
                Ran++; n++;
            }
        }
        finally { runtime.Deterministic = deterministic; runtime.Speed = speed; }
        return n;
    }

    public void BeforeFrame(long frame)
    {
        if (first < 0) first = frame;
        int f = (int)(frame - first);
        while (cursor < changes.Count && changes[cursor].Frame <= f)
        {
            var c = changes[cursor++];
            axes[c.Slot] = c.Axis; downs[c.Slot] = c.Down;
        }
        for (int i = 0; i < names.Count; i++) Input.Set(slots[i], axes[i], downs[i]);
    }

    /// <summary>The steps that came, as a clip's (<see cref="RenderSettings.Steps"/>).</summary>
    public FrameSteps Steps() => new([.. seconds], [.. speeds]);

    /// <summary>Why the clip's run (its input file's text and its steps) isn't the one this played, or null when it
    /// is: the same steps for every frame that came, and the same input.</summary>
    public string Matches(string inputText, FrameSteps steps)
    {
        if (steps.Frames < Known) return $"the clip has {steps.Frames} frames; {Known} came here";
        for (int f = 0; f < Known; f++)
            if (steps.Seconds[f] != seconds[f] || steps.Speed[f] != speeds[f]) return $"frame {f}'s step differs";
        var mine = new StringBuilder("kettle-input 1\nnames");
        foreach (var n in names) mine.Append(' ').Append(n);
        mine.Append('\n');
        for (int i = 0; i < changes.Count;)
        {
            int f = changes[i].Frame;
            mine.Append(f.ToString(CultureInfo.InvariantCulture));
            for (; i < changes.Count && changes[i].Frame == f; i++)
            {
                var c = changes[i];
                mine.Append(' ').Append(names[c.Slot]).Append('=').Append(c.Axis.ToString("R", CultureInfo.InvariantCulture)).Append(c.Down ? ",down" : "");
            }
            mine.Append('\n');
        }
        return mine.ToString() == inputText.Replace("\r", "") ? null : "the input differs";
    }
}
