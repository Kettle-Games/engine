namespace Kettle.Kernel;

/// <summary>
/// Running or stopped (docs/EditorLook.md, fifth round): <c>play</c> starts the open scene from its base (the saved
/// data) and runs it; <c>stop</c> ends the run and the scene is back as it starts, held there (built from the base,
/// not ticking: Awake and OnEnable have run, Start and Update haven't). Stopped, edits to the base reach the held scene
/// as before; running, the editor edits the running game only (<c>now</c>) until applied (<c>keep</c>).
/// A kernel on its own (checks, agents, the player) is running from the start; the editor opens stopped.
/// </summary>
public sealed partial class LiveBridge
{
    /// <summary>Running (Play) or stopped (the scene as it starts, held).</summary>
    public bool Running { get; private set; } = true;
    double runFrom;

    /// <summary>How long this run has gone (the game's own seconds: pauses don't count), 0 when stopped.</summary>
    public double RunSeconds => Running ? Math.Max(0, Runtime.Seconds - runFrom) : 0;

    /// <summary>Starts the open scene from its base and runs it. While running already it is a restart.</summary>
    public LiveScene Play(Who who)
    {
        var s = Runtime.Restart(NeedLive(Kernel.ActiveScene), Saved(Kernel.ActiveScene));
        Running = true;
        Runtime.Paused = false;
        runFrom = Runtime.Seconds;
        Kernel.Playback(who, "play");
        return s;
    }

    /// <summary>Holds a scene just built (Awake and OnEnable run, nothing else yet) at its start, stopped: the editor
    /// opens a project this way.</summary>
    public void HoldAtStart()
    {
        Running = false;
        Runtime.Paused = true;
    }

    /// <summary>Ends the run: the open scene rebuilt from its base and held at its start.</summary>
    public LiveScene Stop(Who who)
    {
        var s = Runtime.Restart(NeedLive(Kernel.ActiveScene), Saved(Kernel.ActiveScene));
        Running = false;
        Runtime.Paused = true;
        Kernel.Playback(who, "stop");
        return s;
    }
}
