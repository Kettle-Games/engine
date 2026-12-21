namespace Kettle.Kernel;

/// <summary>
/// Running or stopped (docs/EditorLook.md, fifth round): <c>play</c> starts the open scene from its base (the saved
/// data) and runs it; <c>stop</c> ends the run and builds the scene from its base again, stopped. Stopped is the
/// runtime's (<see cref="Runtime.Stop"/>, Unity's edit mode): engine components and [ExecuteAlways] scripts run, so
/// the scene looks as it does playing; other scripts wait for Play. Stopped, edits to the base reach the scene as
/// before; running, each object's "save play mode edits" picks base and running copy (<c>set</c>) or the running copy
/// only (<c>now</c>): see LiveSaveEdits.cs.
/// A kernel on its own (checks, agents, the player) is running from the start; the editor opens stopped.
/// </summary>
public sealed partial class LiveBridge
{
    /// <summary>Running (Play) or stopped: the runtime's own state.</summary>
    public bool Running => Runtime.Playing;

    /// <summary>How long this run has gone (the game's own seconds: pauses don't count), 0 when stopped.</summary>
    public double RunSeconds => Runtime.PlaySeconds;

    /// <summary>Starts the open scene from its base and runs it. While running already it is a restart. With Pause
    /// pressed before (<see cref="StartsPaused"/>), the run takes its first frame (Awake, Start, the first Update) and
    /// holds there, paused, as Unity's Play does with its Pause button down.</summary>
    public LiveScene Play(Who who)
    {
        NeedLive(Kernel.ActiveScene);
        bool paused = Runtime.Paused && !Running;
        Runtime.Play();   // every scene unloaded, the clock at 0, the game booted
        var s = Start();
        NewSaveEditsRun(running: true);   // every object starts the run from the preference
        if (paused)
        {
            Runtime.Step(1);
            Runtime.Paused = true;
            Kernel.Frame = Runtime.Frame;
        }
        Kernel.Playback(who, paused ? "play paused" : "play");
        return s;
    }

    /// <summary>Stops a scene just built running, before anyone sees it: the editor opens a project this way.</summary>
    public void HoldAtStart()
    {
        if (!Runtime.Playing) return;
        Runtime.Stop();
        Start();
    }

    /// <summary>Ends the run: the open scene rebuilt from its base, stopped.</summary>
    public LiveScene Stop(Who who)
    {
        NeedLive(Kernel.ActiveScene);
        Runtime.Stop();   // every scene unloaded (OnDisable, OnDestroy), asset edits for now put back
        var s = Start();
        Kernel.ForgetRunOnlySelection();
        NewSaveEditsRun(running: false);
        Kernel.Playback(who, "stop");
        return s;
    }
}
