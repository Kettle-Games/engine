using System.Numerics;
using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>A game script that runs while the editor is stopped too (Unity's [ExecuteAlways]).</summary>
[ExecuteAlways]
public sealed class AlwaysProbe : Behaviour
{
    public float value = 1;
    [LiveOnly] public int awakes, updates, fixedUpdates, validates;
    [LiveOnly] public bool sawPlaying, sawStopped;
    protected override void Awake() => awakes++;
    protected override void Update() { updates++; if (Application.isPlaying) sawPlaying = true; else sawStopped = true; }
    protected override void FixedUpdate() => fixedUpdates++;
    protected override void OnValidate() => validates++;
}

/// <summary>A plain game script: asleep while the editor is stopped.</summary>
public sealed class PlainProbe : Behaviour
{
    public float value = 1;
    [LiveOnly] public int awakes, updates, validates;
    protected override void Awake() => awakes++;
    protected override void Update() => updates++;
    protected override void OnValidate() => validates++;
}

/// <summary>What runs while the editor is stopped (PLAN.md E1, Unity's edit mode): engine components and
/// [ExecuteAlways] scripts, with Update but no FixedUpdate, isPlaying false and game time at 0; plain game scripts
/// sleep. Play wakes everything from a fresh build; the editor validates as things load and change; a built game
/// never calls OnValidate.</summary>
static class PlayStopChecks
{
    [Check("runtime-stopped", Order = 27)]
    static void Stopped()
    {
        string dir = Paths.Scratch("runtime-stopped");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        Expect.That(k.Run("add Player AlwaysProbe", Who.Check).Ok && k.Run("add Player PlainProbe", Who.Check).Ok, "probes added");
        var data = k.Scene;

        // stopped (the editor): the base built so it can be seen
        var r = new Runtime { Deterministic = true, Editing = true };
        r.Types.Register(typeof(LiveChecks).Assembly);
        r.Stop();
        Expect.That(!r.Playing && !Application.isPlaying, "stopped: not playing");
        var s = r.Load(data, k.ActiveScene);
        var player = s.Find("Player");
        var start = player.transform.localPosition;
        var always = player.GetComponent<AlwaysProbe>();
        var plain = player.GetComponent<PlainProbe>();
        r.Step(30);
        Expect.That(Vector3.Distance(start, player.transform.localPosition) < 1e-5f, "stopped: the Walker (a plain script) doesn't walk");
        Expect.That(always.awakes == 1 && always.updates == 30 && always.fixedUpdates == 0 && always.sawStopped && !always.sawPlaying,
            $"stopped: an [ExecuteAlways] script wakes and updates, with no FixedUpdate, and sees isPlaying false ({always.awakes} awake, {always.updates} updates, {always.fixedUpdates} fixed)");
        Expect.That(plain.awakes == 0 && plain.updates == 0, "stopped: a plain script sleeps");
        Expect.That(plain.validates == 1 && always.validates == 1, $"the editor validates each as it loads ({plain.validates}, {always.validates})");
        Expect.That(Time.time == 0 && r.PlaySeconds == 0 && r.PlayFrames == 0, "stopped: game time stays at 0");
        s.Write(plain, "value", Value.Of(3), notify: true);
        s.Write(always, "value", Value.Of(4), notify: true);
        Expect.That(plain.validates == 2 && always.validates == 2, $"an edit validates, asleep or awake ({plain.validates}, {always.validates})");

        // Play: everything wakes from a fresh build
        int version = r.PlayVersion;
        r.Play();
        Expect.That(r.Playing && Application.isPlaying && r.Scenes.Count == 0 && r.PlayVersion == version + 1, "Play unloads and plays");
        s = r.Load(data, k.ActiveScene);
        player = s.Find("Player");
        always = player.GetComponent<AlwaysProbe>();
        plain = player.GetComponent<PlainProbe>();
        r.Step(30);
        Expect.That(Vector3.Distance(start, player.transform.localPosition) > 0.1f, "running: the Walker walks");
        Expect.That(plain.awakes == 1 && plain.updates == 30 && plain.validates == 1, $"running: the plain script wakes ({plain.awakes}, {plain.updates}, {plain.validates})");
        Expect.That(always.sawPlaying && !always.sawStopped && always.fixedUpdates > 0, "running: isPlaying, and fixed steps");
        Expect.That(r.PlayFrames == 30 && Math.Abs(r.PlaySeconds - 0.5) < 1e-6, $"play time counts from Play ({r.PlayFrames} frames, {r.PlaySeconds} s)");

        // Stop: unloaded, stopped again
        r.Stop();
        Expect.That(!r.Playing && r.Scenes.Count == 0 && r.PlayVersion == version + 2 && r.PlaySeconds == 0, "Stop unloads and stops");
        Expect.That(player.destroyed, "the running copy is gone");
        s = r.Load(data, k.ActiveScene);
        Expect.That(s.Find("Player").GetComponent<PlainProbe>().awakes == 0, "built again, stopped: asleep");
        Note.Add("stopped: engine components and [ExecuteAlways] scripts run (Update, no FixedUpdate, isPlaying false), plain scripts sleep; play wakes all; the editor validates on load and on edits");

        // a built game never calls OnValidate (Unity calls it only in its editor)
        var built = new Runtime { Deterministic = true };
        built.Types.Register(typeof(LiveChecks).Assembly);
        var p = built.Load(data, k.ActiveScene).Find("Player").GetComponent<PlainProbe>();
        Expect.That(built.Playing && p.awakes == 1 && p.validates == 0, $"a built game: awake, never validated ({p.awakes}, {p.validates})");
        Note.Add("a built game skips OnValidate");
    }
}
