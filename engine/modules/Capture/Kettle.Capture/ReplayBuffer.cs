using System.Globalization;
using System.Text;

namespace Kettle.Capture;

/// <summary>
/// The always-on replay buffer behind <c>capture clip</c>: from the moment play starts, every frame's input (changes
/// only, as <see cref="InputRecording"/> keeps them) and its step (the wall-clock seconds the frame ran for, and the
/// game speed). The game is exact only when re-run from its start, since a bookmark loses private fields, so a clip
/// re-simulates the whole run without drawing it and renders just its last seconds. Memory is fixed when the buffer is
/// made (<see cref="MaxFrames"/> steps, <see cref="MaxChanges"/> changes: about 5 MB for an hour of play), and nothing
/// is allocated a frame. A run longer than that stops recording and says so; Play starts a new run.
/// <para>Attach with <see cref="Attach"/>: it is the runtime's input feed (it passes another feed's input through,
/// recording what the game saw) and a runtime system (for the steps).</para>
/// </summary>
public sealed class ReplayBuffer : Input.IFeed, IRuntimeSystem
{
    public readonly int MaxFrames, MaxChanges;
    readonly float[] steps, speeds;
    readonly InputRecording.Change[] changes;
    readonly List<string> names = new();
    float[] axes = new float[32];
    bool[] downs = new bool[32];
    int frames, count;
    long first = -1;
    Input.IFeed inner;
    Runtime runtime;
    bool full;

    /// <summary>A buffer for up to <paramref name="maxFrames"/> frames of play (default an hour at 60 fps) and
    /// <paramref name="maxChanges"/> input changes.</summary>
    public ReplayBuffer(int maxFrames = 60 * 60 * 60, int maxChanges = 1 << 18)
    {
        MaxFrames = maxFrames; MaxChanges = maxChanges;
        steps = new float[maxFrames];
        speeds = new float[maxFrames];
        changes = new InputRecording.Change[maxChanges];
    }

    /// <summary>Frames recorded since play started.</summary>
    public int Frames => frames;
    /// <summary>Seconds of game time recorded (the steps times the speed).</summary>
    public double Seconds { get; private set; }
    /// <summary>The run went past the buffer: no more is recorded until play starts again.</summary>
    public bool Full => full;
    public int Changes => count;

    /// <summary>Records <paramref name="runtime"/>'s runs from now on: its input feed and one of its systems. Another
    /// feed already attached (a recording playing back) keeps feeding the game through this one.</summary>
    public ReplayBuffer Attach(Runtime runtime)
    {
        this.runtime = runtime;
        if (Input.Feed != this) { inner = Input.Feed; Input.Feed = this; }
        runtime.Add(this);
        return this;
    }

    /// <summary>Lets go of the input feed (the one it passed through goes back).</summary>
    public void Detach()
    {
        if (Input.Feed == this) Input.Feed = inner;
        inner = null;
    }

    /// <summary>Forgets the run: the next frame that runs starts a new one (Play and Stop do this).</summary>
    public void Reset()
    {
        frames = 0; count = 0; first = -1; full = false; Seconds = 0; Run++;
        Array.Clear(axes); Array.Clear(downs);
    }

    void IRuntimeSystem.PutBackForNow() => Reset();

    public void BeforeFrame(long frame)
    {
        inner?.BeforeFrame(frame);
        if (full) return;
        if (first < 0) first = frame;
        int f = (int)(frame - first);
        if (f >= MaxFrames) { Overflow($"{MaxFrames} frames"); return; }
        int n = Input.NameCount;
        while (names.Count < n)
        {
            if (names.Count == axes.Length) { Array.Resize(ref axes, axes.Length * 2); Array.Resize(ref downs, downs.Length * 2); }
            names.Add(Input.NameAt(names.Count));   // a new input name: only as a game first asks for it
        }
        for (int i = 0; i < n; i++)
        {
            Input.Fed(i, out float a, out bool d);
            if (a == axes[i] && d == downs[i]) continue;
            if (count == MaxChanges) { Overflow($"{MaxChanges} input changes"); return; }
            axes[i] = a; downs[i] = d;
            changes[count++] = new InputRecording.Change { Frame = f, Slot = i, Axis = a, Down = d };
        }
    }

    void IRuntimeSystem.FrameStart(float dt)
    {
        if (full || first < 0) return;
        int f = (int)(runtime.Frame - first);
        if (f < 0 || f >= MaxFrames) return;
        steps[f] = Time.unscaledDeltaTime;
        speeds[f] = runtime.Speed;
        frames = f + 1;
        Seconds += dt;
    }

    void Overflow(string what)
    {
        full = true;
        Log.Warn($"replay buffer: this run passed {what}; clips stop at frame {frames} until play starts again");
    }

    void IRuntimeSystem.Census(Action<string, long> add) { add("replay frames", frames); add("replay changes", count); }

    /// <summary>The first frame of the last <paramref name="seconds"/> of game time (0 when the run is shorter).</summary>
    public int FrameSecondsAgo(double seconds)
    {
        double t = 0;
        for (int f = frames - 1; f >= 0; f--)
        {
            t += steps[f] * speeds[f];
            if (t >= seconds - 1e-6) return f;
        }
        return 0;
    }

    /// <summary>The run's input as a kettle-input 1 recording (frames from the run's start).</summary>
    public string InputText()
    {
        var r = new StringBuilder("kettle-input 1\nnames");
        foreach (var n in names) r.Append(' ').Append(n);
        r.Append('\n');
        for (int i = 0; i < count;)
        {
            int f = changes[i].Frame;
            r.Append(f.ToString(CultureInfo.InvariantCulture));
            for (; i < count && changes[i].Frame == f; i++)
            {
                var c = changes[i];
                // always the axis and the button: a recording reads both back as they were
                r.Append(' ').Append(names[c.Slot]).Append('=').Append(c.Axis.ToString("R", CultureInfo.InvariantCulture)).Append(c.Down ? ",down" : "");
            }
            r.Append('\n');
        }
        return r.ToString();
    }

    /// <summary>Counts <see cref="Reset"/>s: a new number is a new run.</summary>
    public int Run { get; private set; }

    /// <summary>What the run gained since the marks, for a <see cref="ClipFollower"/> (the marks move on): the input's
    /// names when new ones came, each frame's changes as <see cref="InputText"/> writes them (after "in"), and the
    /// frames' steps. Nothing is allocated but <paramref name="to"/>'s growth.</summary>
    public void WriteSince(ref int frameMark, ref int changeMark, ref int nameMark, System.Text.StringBuilder to)
    {
        var inv = CultureInfo.InvariantCulture;
        if (names.Count > nameMark)
        {
            to.Append("names");
            foreach (var n in names) to.Append(' ').Append(n);
            to.Append('\n');
            nameMark = names.Count;
        }
        int end = count;
        for (int i = changeMark; i < end;)
        {
            int f = changes[i].Frame;
            to.Append("in ").Append(inv, $"{f}");
            for (; i < end && changes[i].Frame == f; i++)
            {
                var c = changes[i];
                to.Append(' ').Append(names[c.Slot]).Append('=').Append(inv, $"{c.Axis:R}").Append(c.Down ? ",down" : "");
            }
            to.Append('\n');
        }
        changeMark = end;
        if (frames > frameMark)
        {
            to.Append("steps ").Append(inv, $"{frameMark}");
            for (int f = frameMark; f < frames; f++) to.Append(inv, $" {steps[f]:R} {speeds[f]:R}");
            to.Append('\n');
            frameMark = frames;
        }
    }

    /// <summary>The run's frame steps (see <see cref="FrameSteps"/>).</summary>
    public FrameSteps Steps() => new(steps.AsSpan(0, frames).ToArray(), speeds.AsSpan(0, frames).ToArray());
}

/// <summary>
/// Each frame's step in a run that wasn't at a fixed step (a live editor or player): the wall-clock seconds it ran for
/// and the game speed. Played back, the runtime runs those same frames, so the game does exactly what it did. A small
/// text file, one line a run of equal frames:
/// <code>
/// kettle-steps 1
/// 0 120 0.016666668 1
/// 120 1 0.25 1
/// </code>
/// (first frame, frames, seconds, speed).
/// </summary>
public sealed class FrameSteps
{
    public readonly float[] Seconds, Speed;
    public FrameSteps(float[] seconds, float[] speed) { Seconds = seconds; Speed = speed; }
    public int Frames => Seconds.Length;

    /// <summary>Game time when frame <paramref name="frame"/> starts.</summary>
    public double TimeAt(int frame)
    {
        double t = 0;
        for (int f = 0; f < Math.Min(frame, Frames); f++) t += Seconds[f] * Speed[f];
        return t;
    }

    /// <summary>The first frame of the last <paramref name="seconds"/> of game time before frame <paramref name="end"/>
    /// (0 when there's less).</summary>
    public int FrameSecondsAgo(double seconds, int end)
    {
        double t = 0;
        for (int f = Math.Min(end, Frames) - 1; f >= 0; f--)
        {
            t += Seconds[f] * Speed[f];
            if (t >= seconds - 1e-6) return f;
        }
        return 0;
    }

    public string ToText()
    {
        var sb = new StringBuilder("kettle-steps 1\n");
        for (int f = 0; f < Frames;)
        {
            int to = f + 1;
            while (to < Frames && Seconds[to] == Seconds[f] && Speed[to] == Speed[f]) to++;
            sb.Append(CultureInfo.InvariantCulture, $"{f} {to - f} {Seconds[f].ToString("R", CultureInfo.InvariantCulture)} {Speed[f].ToString("R", CultureInfo.InvariantCulture)}\n");
            f = to;
        }
        return sb.ToString();
    }

    public void Save(string path) => File.WriteAllText(path, ToText());
    public static FrameSteps Load(string path) => Parse(File.ReadAllText(path), path);

    public static FrameSteps Parse(string text, string where = "steps")
    {
        var lines = text.Replace("\r", "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        if (lines.Length == 0 || lines[0].Trim() != "kettle-steps 1") throw new FormatException($"{where}: not a kettle-steps 1 file");
        var seconds = new List<float>(); var speed = new List<float>();
        for (int i = 1; i < lines.Length; i++)
        {
            var p = lines[i].Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (p.Length != 4 || !int.TryParse(p[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int from) || from != seconds.Count
                || !int.TryParse(p[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1
                || !float.TryParse(p[2], NumberStyles.Float, CultureInfo.InvariantCulture, out float s) || !(s >= 0)
                || !float.TryParse(p[3], NumberStyles.Float, CultureInfo.InvariantCulture, out float k) || !(k >= 0))
                throw new FormatException($"{where}:{i + 1}: expected `FIRST FRAMES SECONDS SPEED` continuing from frame {seconds.Count}");
            for (int j = 0; j < n; j++) { seconds.Add(s); speed.Add(k); }
        }
        return new FrameSteps(seconds.ToArray(), speed.ToArray());
    }
}
