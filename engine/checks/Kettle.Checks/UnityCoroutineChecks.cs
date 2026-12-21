using System.Collections;
using System.Numerics;

namespace Kettle.Checks;

/// <summary>A composer-style behaviour: a reveal that waits, sweeps alongside, and waits for the sweep (Bards' Composer).</summary>
public sealed class Revealer : Behaviour
{
    public readonly List<string> log = new();
    public Coroutine reveal, sweep;
    public int sweeps;
    public bool startedInStart;

    protected override void Start()
    {
        reveal = StartCoroutine(Reveal());
        startedInStart = log.Count == 1;          // ran to its first yield at once
    }

    IEnumerator Reveal()
    {
        log.Add($"start {Time.frameCount}");
        sweep = StartCoroutine(Sweep());
        yield return new WaitForSeconds(0.5f);
        log.Add($"waited {Time.frameCount}");
        yield return Nested();
        log.Add($"nested done {Time.frameCount}");
        while (sweep is { isRunning: true }) yield return null;
        log.Add($"sweep over {Time.frameCount}");
    }

    IEnumerator Sweep()
    {
        for (int i = 0; i < 50; i++) { sweeps++; yield return null; }
    }

    IEnumerator Nested()
    {
        yield return null;
        yield return null;
        log.Add($"nested {Time.frameCount}");
    }

    public IEnumerator Forever()
    {
        while (true) { sweeps += 1000; yield return null; }
    }

    public IEnumerator Throws()
    {
        yield return null;
        throw new InvalidOperationException("broken on purpose");
    }
}

/// <summary>Reads the fixed clock inside FixedUpdate.</summary>
public sealed class FixedClock : Behaviour
{
    public int steps;
    public double lastFixed, timeInFixed;
    protected override void FixedUpdate()
    {
        steps++;
        lastFixed = Time.fixedTimeAsDouble;
        timeInFixed = Time.time;
    }
}

static class UnityCoroutineChecks
{
    const string Stage = """
        {"kettle": "scene", "version": 2, "name": "Stage", "objects": [
          {"$id": "c100000000000001", "name": "Composer", "components": [
            {"$type": "Transform", "$id": "c100000000000002"},
            {"$type": "Revealer", "$id": "c100000000000003"},
            {"$type": "FixedClock", "$id": "c100000000000004"}
          ]},
          {"$id": "c100000000000005", "name": "A", "parent": {"$ref": "c100000000000001"}, "components": [{"$type": "Transform", "$id": "c100000000000006"}]},
          {"$id": "c100000000000007", "name": "B", "parent": {"$ref": "c100000000000001"}, "components": [{"$type": "Transform", "$id": "c100000000000008"}]}
        ]}
        """;

    [Check("unity-coroutines", Order = 55, Errors = ["coroutine threw InvalidOperationException: broken on purpose"])]
    static void Coroutines()
    {
        var r = new Runtime { Deterministic = true };
        r.Types.Register<Revealer>();
        r.Types.Register<FixedClock>();
        var scene = r.Load(SceneFormat.Read(Stage, "stage"), "stage");
        var e = scene.Find("Composer");
        var rv = e.GetComponent<Revealer>();

        // ---- coroutines: run to the first yield at once, then once a frame after Update ----
        r.Tick(0);
        Expect.That(rv.startedInStart && rv.log[0] == "start 1", "StartCoroutine runs to its first yield at once: " + string.Join(", ", rv.log));
        Expect.Equal(1, rv.sweeps, "a coroutine started inside another runs to its first yield too");
        for (int i = 0; i < 29; i++) r.Tick(0);   // frame 30: 0.5 s of 1/60 s frames
        Expect.That(!rv.log.Contains("waited 30") && rv.log.Count == 1, "WaitForSeconds(0.5) still waiting at 0.5 s minus a frame: " + string.Join(", ", rv.log));
        r.Tick(0);
        Expect.That(rv.log.Contains("waited 31"), "WaitForSeconds(0.5) resumes once 0.5 s of game time has passed: " + string.Join(", ", rv.log));
        Expect.Equal(31, rv.sweeps, "yield return null resumes once a frame");
        for (int i = 0; i < 3; i++) r.Tick(0);
        Expect.That(rv.log.Contains("nested 33") && rv.log.Contains("nested done 34"), "yield return of an IEnumerator runs it and waits for it: " + string.Join(", ", rv.log));
        for (int i = 0; i < 30; i++) r.Tick(0);
        Expect.That(!rv.sweep.isRunning && rv.sweeps == 50 && rv.log.Contains("sweep over 52") && !rv.reveal.isRunning,
            "a coroutine ends with its iterator; another sees it end: " + string.Join(", ", rv.log));

        // ---- stopping: by handle, all of them, by switching the object off, by destroying ----
        var forever = rv.StartCoroutine(rv.Forever());
        r.Tick(0);
        int before = rv.sweeps;
        rv.StopCoroutine(forever);
        r.Tick(0);
        Expect.That(!forever.isRunning && rv.sweeps == before, "StopCoroutine stops it");
        var iterator = rv.Forever();
        rv.StartCoroutine(iterator);
        rv.StopCoroutine(iterator);
        rv.StartCoroutine(rv.Forever());
        rv.StopAllCoroutines();
        before = rv.sweeps;
        r.Tick(0);
        Expect.Equal(before, rv.sweeps, "StopCoroutine(IEnumerator) and StopAllCoroutines stop theirs");
        rv.enabled = false;
        var whileDisabled = rv.StartCoroutine(rv.Forever());
        before = rv.sweeps;
        r.Tick(0);
        Expect.That(whileDisabled.isRunning && rv.sweeps == before + 1000, "a disabled behaviour's coroutines keep running (as in Unity)");
        rv.enabled = true;
        e.SetActive(false);
        r.Tick(0);
        Expect.That(!whileDisabled.isRunning, "switching the object off stops its coroutines");
        Expect.That(rv.StartCoroutine(rv.Forever()) == null, "StartCoroutine on a switched-off object starts nothing");
        e.SetActive(true);
        var thrower = rv.StartCoroutine(rv.Throws());
        r.Tick(0);
        Expect.That(!thrower.isRunning && rv.enabled && r.Problems.Any(p => p.Contains("broken on purpose")),
            "a coroutine that throws is reported and ends; its behaviour keeps going");
        var last = rv.StartCoroutine(rv.Forever());
        scene.Destroy(rv);
        r.Tick(0);
        Expect.That(!last.isRunning, "destroying the behaviour stops its coroutines");

        // ---- Time: fixed clock, settable step, real time ----
        var clock = e.GetComponent<FixedClock>();
        Expect.That(Math.Abs(clock.lastFixed - clock.timeInFixed) < 1e-9 && clock.lastFixed > 0, $"Time.time reads the fixed clock inside FixedUpdate ({clock.timeInFixed} vs {clock.lastFixed})");
        Expect.That(Math.Abs(Time.fixedTime - clock.lastFixed) < 1e-4 && Time.fixedTimeAsDouble <= Time.time + 1e-9, "Time.fixedTime is the last fixed step's time");
        Time.fixedDeltaTime = 1f / 60f;
        Expect.That(r.FixedStep == 1f / 60f && Time.fixedDeltaTime == 1f / 60f, "setting Time.fixedDeltaTime sets the runtime's step");
        int steps = clock.steps;
        for (int i = 0; i < 60; i++) r.Tick(0);
        Expect.That(Math.Abs(clock.steps - steps - 60) <= 1, $"one fixed step a frame at 1/60 s ({clock.steps - steps} in 60 frames)");
        double real = Time.realtimeSinceStartupAsDouble;
        Thread.Sleep(5);
        Expect.That(Time.realtimeSinceStartupAsDouble > real && Time.realtimeSinceStartup > 0, "realtimeSinceStartup runs on the real clock");

        // ---- foreach over a transform, setting forward, TryGetComponent, matrix columns ----
        var names = new List<string>();
        foreach (Transform child in e.transform) names.Add(child.name);
        Expect.That(names.SequenceEqual(["A", "B"]), "foreach (Transform child in transform) gives the children in order: " + string.Join(",", names));
        var t = e.transform;
        t.forward = new Vector3(1, 0, 0);
        Expect.That(Vector3.Distance(t.forward, Vector3.UnitX) < 1e-4f && Vector3.Distance(t.up, Vector3.UnitY) < 1e-4f, $"setting forward turns it to face there, up kept ({t.forward})");
        t.up = new Vector3(0, 0, 1);
        Expect.That(Vector3.Distance(t.up, Vector3.UnitZ) < 1e-4f, $"setting up turns it ({t.up})");
        Expect.That(e.TryGetComponent<FixedClock>(out var fc) && fc == clock && !clock.TryGetComponent<Revealer>(out var none) && none == null,
            "TryGetComponent finds what's there and only that");
        var m = Matrix4x4.TRS(new Vector3(1, 2, 3), Quaternion.Identity, new Vector3(2, 2, 2));
        Expect.That(m.GetColumn(3) == new Vector4(1, 2, 3, 1) && m.GetColumn(0) == new Vector4(2, 0, 0, 0), $"GetColumn: Unity's columns (position in 3) {m.GetColumn(3)}");
        m.SetColumn(3, new Vector4(4, 5, 6, 1));
        m.SetColumn(0, new Vector3(1, 0, 0));
        Expect.That(m.GetPosition() == new Vector3(4, 5, 6) && m.MultiplyVector(Vector3.UnitX) == Vector3.UnitX, "SetColumn writes the column (a Vector3 gets w 0)");
        Note.Add($"coroutines: null, WaitForSeconds, nested, stop by handle/iterator/all/switch-off/destroy; Time.fixedTime, settable fixedDeltaTime");
    }
}
