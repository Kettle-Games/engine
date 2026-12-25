using System.Collections;

namespace Kettle;

/// <summary>What a coroutine can yield besides <c>null</c> (wait a frame), another <see cref="Coroutine"/> or an
/// <see cref="IEnumerator"/> (wait for it to finish).</summary>
public abstract class YieldInstruction { }

/// <summary>Waits this many seconds of game time (slowed by <see cref="Time.timeScale"/>, stopped while paused).</summary>
public sealed class WaitForSeconds : YieldInstruction
{
    internal readonly float seconds;
    public WaitForSeconds(float seconds) { this.seconds = seconds; }
}

/// <summary>
/// A running coroutine (Unity's): an iterator a behaviour started with <see cref="Behaviour.StartCoroutine"/>. It runs
/// to its first <c>yield</c> at once, then resumes once a frame after Update until it ends, is stopped, its behaviour
/// is destroyed or its object switched off. A throw is reported once and ends only that coroutine.
/// </summary>
public sealed class Coroutine : YieldInstruction
{
    internal Behaviour owner;
    internal IEnumerator routine;
    internal double wakeAt;
    internal long lastFrame = -1;      // the frame it last ran in: one started or resumed this frame waits for the next
    internal Coroutine waitingOn;
    internal bool done;

    internal Coroutine(Behaviour owner, IEnumerator routine) { this.owner = owner; this.routine = routine; }

    /// <summary>False once it has ended or was stopped.</summary>
    public bool isRunning => !done;
}

public abstract partial class Behaviour
{
    /// <summary>Starts <paramref name="routine"/> as a coroutine owned by this behaviour; null (with a warning) if its
    /// object is switched off, as in Unity.</summary>
    public Coroutine StartCoroutine(IEnumerator routine)
    {
        if (routine == null) throw new ArgumentNullException(nameof(routine));
        if (destroyed || entity is not { hierarchyActive: true } || entity.scene is not { } s)
        {
            entity?.scene?.runtime.Warn($"{this}: StartCoroutine on an object that is switched off or destroyed; not started");
            return null;
        }
        var c = new Coroutine(this, routine);
        s.Begin(c);
        return c;
    }

    /// <summary>Stops a coroutine this behaviour started (nothing if it has already ended).</summary>
    public void StopCoroutine(Coroutine routine)
    {
        if (routine != null && routine.owner == this) routine.done = true;
    }

    /// <summary>Stops the coroutine running <paramref name="routine"/>, if this behaviour started one.</summary>
    public void StopCoroutine(IEnumerator routine) => entity?.scene?.StopCoroutines(this, routine);

    public void StopAllCoroutines() => entity?.scene?.StopCoroutines(this, null);
}

public sealed partial class LiveScene
{
    readonly List<Coroutine> coroutines = new();

    internal void Begin(Coroutine c)
    {
        coroutines.Add(c);
        Resume(c);
    }

    internal void StopCoroutines(Behaviour owner, IEnumerator routine)
    {
        for (int i = 0; i < coroutines.Count; i++)
        {
            var c = coroutines[i];
            if (c.owner == owner && (routine == null || c.routine == routine)) c.done = true;
        }
    }

    /// <summary>Resumes each coroutine whose wait is over (after Update, as Unity does). One started now waits for the
    /// next frame. No allocation.</summary>
    internal void RunCoroutines()
    {
        int n = coroutines.Count;
        if (n == 0) return;
        for (int i = 0; i < n; i++)   // ones started while this runs wait for the next frame
        {
            var c = coroutines[i];
            if (c.done) continue;
            if (Ended(c.owner)) { c.done = true; continue; }
            if (c.lastFrame == runtime.Frame || c.waitingOn is { done: false }) continue;
            if (c.wakeAt > runtime.Seconds + 1e-6) continue;   // a frame's float steps may land a hair short
            Resume(c);
        }
        int keep = 0;
        for (int i = 0; i < coroutines.Count; i++) if (!coroutines[i].done) coroutines[keep++] = coroutines[i];
        coroutines.RemoveRange(keep, coroutines.Count - keep);
    }

    static bool Ended(Behaviour b) => b.destroyed || b.faulted || b.entity is not { hierarchyActive: true };

    void Resume(Coroutine c)
    {
        if (runtime.TooDeep())   // one that starts itself, or yields itself, without end (a stack overflow can't be caught)
        {
            runtime.Error($"{c.owner} coroutine is started from inside itself, too deep; that coroutine stopped", null);
            c.done = true;
            return;
        }
        c.waitingOn = null;
        c.wakeAt = 0;
        c.lastFrame = runtime.Frame;
        bool more;
        var was = runtime.running;
        runtime.running = c.owner;
        runtime.depth++;
        try { more = c.routine.MoveNext(); }
        catch (Exception e)
        {
            runtime.Error($"{c.owner} coroutine threw {e.GetType().Name}: {e.Message}; that coroutine stopped", e);
            c.done = true;
            return;
        }
        finally { runtime.running = was; runtime.depth--; }
        if (!more) { c.done = true; return; }
        switch (c.routine.Current)
        {
            case null: break;
            case WaitForSeconds w: c.wakeAt = runtime.Seconds + w.seconds; break;
            case Coroutine other: c.waitingOn = other; break;
            case IEnumerator nested:
                var inner = new Coroutine(c.owner, nested);
                coroutines.Add(inner);
                Resume(inner);
                c.waitingOn = inner;
                break;
            default:
                runtime.Warn($"{c.owner} coroutine yielded {c.routine.Current.GetType().Name}, which Kettle doesn't know; waiting one frame");
                break;
        }
    }

    /// <summary>Hot reload: a coroutine's iterator belongs to the old code, so coroutines of swapped behaviours stop.</summary>
    /// <summary>Hot reload: a coroutine of a swapped behaviour stops (its iterator is the old code's); counted in the
    /// swap's one line. OnEnable or OnReloaded can start it again.</summary>
    void StopSwappedCoroutines(Dictionary<object, object> map, SwapReport report)
    {
        foreach (var c in coroutines)
            if (!c.done && map.ContainsKey(c.owner))
            {
                c.done = true;
                report.Drop("coroutine");
                report.Details.Add($"dropped a coroutine of {c.owner}");
            }
    }
}
