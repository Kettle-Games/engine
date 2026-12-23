using System.Diagnostics;

namespace Kettle;

/// <summary>
/// What keeps a program's window loop going when a step of its frame throws (the game's tick, the editor's UI, the
/// drawing): the loop catches it, hands it here and goes on with the next step. Each different error is logged once,
/// with its whole stack; a step that keeps failing says so now and then instead of every frame. Nothing here runs, or
/// allocates, while nothing throws but <see cref="Fine"/>.
/// <code>
/// try { session.RenderFrame(); guard.Fine(Draw); }
/// catch (Exception e) { guard.Caught(Draw, e); }
/// </code>
/// </summary>
public sealed class FrameGuard
{
    readonly string[] steps;
    readonly int[] inARow;
    readonly long[] since;
    readonly long[] saidAt;
    readonly HashSet<string> said = new(StringComparer.Ordinal);

    /// <param name="steps">Each step's name, as the log says it; a step is known by its place here.</param>
    public FrameGuard(params string[] steps)
    {
        this.steps = steps;
        inARow = new int[steps.Length];
        since = new long[steps.Length];
        saidAt = new long[steps.Length];
    }

    /// <summary>Raised for each different error, once (an editor's toast), with its one line.</summary>
    public Action<string> New;

    /// <summary>How many frames running a step has thrown (0 once it finishes again).</summary>
    public int InARow(int step) => inARow[step];

    /// <summary>How long a step has done nothing but throw.</summary>
    public double FailingFor(int step) => inARow[step] == 0 ? 0 : Stopwatch.GetElapsedTime(since[step]).TotalSeconds;

    /// <summary>The error a step threw last.</summary>
    public Exception Last { get; private set; }

    /// <summary>The step finished.</summary>
    public void Fine(int step)
    {
        if (faults != null) Fault(step);
        inARow[step] = 0;
    }

    // KETTLE_FAULT="4@100-110,5@200-": those steps throw on those frames (by their places, from the first frame), so a
    // check can see the program carry on, or close in good order; "5@60-61!" throws a lost GPU's error,
    // "5@60-61#" ends the process there and then
    readonly (int step, int from, int to, char how)[] faults = Faults(Environment.GetEnvironmentVariable("KETTLE_FAULT"));
    readonly int[] ran = new int[16];

    static (int, int, int, char)[] Faults(string text)
    {
        if (string.IsNullOrEmpty(text)) return null;
        var list = new List<(int, int, int, char)>();
        foreach (var part in text.Split(','))
            if (part.Split('@') is [var s, var frames] && frames.Split('-') is [var a, var b] && int.TryParse(s, out int step) && int.TryParse(a, out int from))
                list.Add((step, from, int.TryParse(b.TrimEnd('!', '#'), out int to) ? to : int.MaxValue, b.Length > 0 ? b[^1] : ' '));
        return list.ToArray();
    }

    void Fault(int step)
    {
        int frame = ran[step]++;
        foreach (var f in faults) if (f.step == step && frame >= f.from && frame < f.to)
            {
                if (f.how == '#') Environment.FailFast("ended on purpose (KETTLE_FAULT)");
                throw f.how == '!' ? new Kettle.Platform.GpuDeviceLostException("a lost GPU on purpose (KETTLE_FAULT)") : new InvalidOperationException("a fault on purpose (KETTLE_FAULT)");
            }
    }

    /// <summary>The step threw: said once, and the frame goes on.</summary>
    public void Caught(int step, Exception e)
    {
        Last = e;
        if (inARow[step]++ == 0) since[step] = Stopwatch.GetTimestamp();
        // the same error from the same place is one error, whatever numbers its message has
        string at = e.StackTrace is { } trace ? trace.Split('\n', 2)[0].Trim() : "";
        string line = $"{steps[step]}: {e.GetType().Name}: {e.Message}";
        if (said.Count < 1000 && said.Add($"{steps[step]} {e.GetType().FullName} {at}"))
        {
            Log.Error(line + "; carrying on");
            Log.Info(e.ToString());
            saidAt[step] = Stopwatch.GetTimestamp();
            try { New?.Invoke(line); }
            catch (Exception also) { Log.Warn("saying so failed too: " + also.Message); }
        }
        else if (Stopwatch.GetElapsedTime(saidAt[step]).TotalSeconds > 10)
        {
            saidAt[step] = Stopwatch.GetTimestamp();
            Log.Warn($"still: {line}");
        }
    }
}
