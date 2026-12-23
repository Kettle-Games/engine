using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using Kettle;
using Kettle.Capture;

/// <summary>
/// Keeps a clip quick after a long session (goal 4): once a run has played long enough, a standby re-run
/// (<c>kettle follow</c>, <see cref="FollowVerb"/>) follows the replay buffer in another process, about
/// <see cref="LagSeconds"/> of game time behind, so <c>capture clip</c> hands it the clip and it only runs the last
/// minutes before drawing, where a render from the start runs the whole session again. Each 2 s it's sent what the
/// buffer gained (a small text; nothing is sent or allocated in the frames between). A clip that starts before where
/// the standby can be, or that it finds isn't the run it followed, renders from the start as before. A clip uses the
/// standby up; the next one starts on the following send. Play and Stop (a new run) end it.
/// <para>KETTLE_CLIP_STANDBY: "off", or "START,LAG" in seconds of game time (default 240,150: the longest preset is
/// 140 s).</para>
/// </summary>
sealed class ClipStandby : IRuntimeSystem, IDisposable
{
    readonly Session session;
    readonly ReplayBuffer buffer;
    public readonly double StartSeconds, LagSeconds;
    readonly StringBuilder text = new();
    Process process;
    BlockingCollection<string> outbox;
    Thread writer;
    TextWriter log;   // the standby's output before a clip (nowhere: a clip's goes to its render.log)
    readonly object logLock = new();
    int run = -1, frameMark, changeMark, nameMark, frames, ended;

    /// <summary>The frame it was last told to run to: a clip may start there or later.</summary>
    public int Target { get; private set; }
    public bool Running => process is { HasExited: false };

    ClipStandby(Session session, ReplayBuffer buffer, double start, double lag)
    {
        this.session = session; this.buffer = buffer; StartSeconds = start; LagSeconds = lag;
    }

    /// <summary>A standby for the session's replay buffer, or null when KETTLE_CLIP_STANDBY is "off".</summary>
    public static ClipStandby Attach(Session session, ReplayBuffer buffer)
    {
        double start = 240, lag = 150;
        string env = Environment.GetEnvironmentVariable("KETTLE_CLIP_STANDBY");
        if (env == "off") return null;
        if (env is { Length: > 0 })
        {
            var p = env.Split(',');
            if (p.Length != 2 || !double.TryParse(p[0], NumberStyles.Float, CultureInfo.InvariantCulture, out start) || !double.TryParse(p[1], NumberStyles.Float, CultureInfo.InvariantCulture, out lag))
            {
                Log.Warn($"KETTLE_CLIP_STANDBY \"{env}\": off or START,LAG in seconds; using 240,150");
                (start, lag) = (240, 150);
            }
        }
        var s = new ClipStandby(session, buffer, start, lag);
        session.Runtime.Add(s);
        return s;
    }

    public void FrameStart(float dt)
    {
        if (buffer.Run != run) { Stop(); run = buffer.Run; ended = 0; }   // a new run: the old standby followed another
        if (++frames < 120) return;
        frames = 0;
        if (process == null)
        {
            if (buffer.Seconds < StartSeconds || buffer.Frames == 0 || ended >= 2) return;
            try { Start(); }
            catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException or InvalidOperationException) { Ended(e.Message); return; }
        }
        if (process.HasExited) { Ended($"exit {process.ExitCode}"); Stop(); return; }
        Send(null);
    }

    // one that ends by itself (the scripts on disk don't compile just now, the machine is out of memory) would end again:
    // twice in a run and clips of this run render from the start
    void Ended(string why)
    {
        if (++ended == 2) Log.Warn($"clip standby: it ended twice by itself ({why}): clips of this run render from the start");
    }

    void IRuntimeSystem.PutBackForNow() => Stop();

    void Send(string after)
    {
        text.Clear();
        buffer.WriteSince(ref frameMark, ref changeMark, ref nameMark, text);
        Target = Math.Max(Target, buffer.FrameSecondsAgo(LagSeconds));
        if (buffer.Seconds < LagSeconds) Target = 0;
        text.Append("to ").Append(Target.ToString(CultureInfo.InvariantCulture)).Append('\n');
        if (after != null) text.Append(after).Append('\n');
        outbox.Add(text.ToString());
    }

    void Start()
    {
        frameMark = changeMark = nameMark = 0; Target = 0;
        string exe = Environment.ProcessPath ?? "kettle";
        var psi = new ProcessStartInfo(exe) { RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true };
        if (Path.GetFileNameWithoutExtension(exe).Equals("dotnet", StringComparison.OrdinalIgnoreCase)) psi.ArgumentList.Add(typeof(Session).Assembly.Location);
        foreach (var a in new[] { "follow", "--project", session.Project.Root }) psi.ArgumentList.Add(a);
        if (session.Kernel.ActiveScene != null) { psi.ArgumentList.Add("--scene"); psi.ArgumentList.Add(session.Kernel.ActiveScene); }
        if (session.Device != null) { psi.ArgumentList.Add("--size"); psi.ArgumentList.Add($"{session.Device.Width & ~1}x{session.Device.Height & ~1}"); }
        var p = new Process { StartInfo = psi, EnableRaisingEvents = true };
        p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (logLock) log?.WriteLine(e.Data); };
        p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (logLock) log?.WriteLine(e.Data); };
        p.Start();
        p.BeginOutputReadLine(); p.BeginErrorReadLine();
        var box = new BlockingCollection<string>();
        var stdin = p.StandardInput;
        writer = new Thread(() =>
        {
            try { foreach (var t in box.GetConsumingEnumerable()) { stdin.Write(t); stdin.Flush(); } }
            catch (Exception e) when (e is IOException or ObjectDisposedException or InvalidOperationException) { }
            try { stdin.Close(); } catch (IOException) { }
        }) { IsBackground = true, Name = "clip standby" };
        writer.Start();
        process = p; outbox = box;
        Log.Info($"clip standby: following this run ({buffer.Seconds:0} s played) about {LagSeconds:0} s behind");
    }

    /// <summary>Hands the clip to the standby when it can be the clip's start (<paramref name="startFrame"/> at or after
    /// where it was told to run). It writes the clip's render.log itself (and renders from the start when it finds it
    /// can't); <paramref name="done"/> gets its exit code. False when there's no standby to use.</summary>
    public bool TryClip(IReadOnlyList<string> renderArgs, int startFrame, string folder, Action<int> done)
    {
        if (process is not { HasExited: false } p || startFrame < Target) return false;
        int fired = 0;
        void Exited()
        {
            if (Interlocked.Exchange(ref fired, 1) != 0) return;
            p.WaitForExit();   // its last lines reach the log
            int code = p.ExitCode;
            p.Dispose();
            done(code);
        }
        p.Exited += (_, _) => Exited();
        Send("clip\t" + string.Join('\t', renderArgs));
        outbox.CompleteAdding();   // the standby is the clip's now: it exits when done
        writer.Join(5000);         // the clip reaches it even if this program ends now
        process = null; outbox = null;
        try { if (p.HasExited) Exited(); }
        catch (InvalidOperationException) { }   // Exited ran meanwhile, and let the process go
        return true;
    }

    void Stop()
    {
        if (process == null) return;
        outbox?.CompleteAdding();
        try { if (!process.HasExited) process.Kill(); } catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { }   // it ended meanwhile
        process.Dispose();
        process = null; outbox = null;
    }

    public void Dispose() => Stop();
}
