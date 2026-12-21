namespace Kettle.Checks;

/// <summary>Game code that throws doesn't stop the game: a listener's behaviour is switched off and the other listeners
/// run; a system that throws is logged once and the frame goes on. And a crash leaves a report the next launch finds.</summary>
static class GuardChecks
{
    sealed class Brittle : Behaviour
    {
        public int Calls;
        public void Listen() { Calls++; throw new InvalidOperationException("brittle on purpose"); }
    }

    sealed class Sturdy : Behaviour
    {
        public int Calls, Updates;
        public void Listen() => Calls++;
        protected override void Update() => Updates++;
    }

    sealed class Throwing : IRuntimeSystem
    {
        public int Ends;
        public void FrameStart(float dt) => throw new InvalidOperationException("a system broken on purpose");
        public void FrameEnd(float dt) => Ends++;
    }

    [Check("guard-callbacks", Order = 21, Errors = ["brittle on purpose", "a system broken on purpose"])]
    static void Callbacks()
    {
        var r = new Runtime { Deterministic = true };
        r.Types.Register(typeof(GuardChecks).Assembly);
        var s = r.Load(new SceneData { Name = "guard" }, "guard");
        var brittle = s.Spawn("Brittle").AddComponent<Brittle>();
        var sturdy = s.Spawn("Sturdy").AddComponent<Sturdy>();
        var ev = new UnityEvent();
        ev.AddListener(brittle.Listen);
        ev.AddListener(sturdy.Listen);
        int before = Log.Errors;
        ev.Invoke();
        Expect.That(brittle.Calls == 1 && sturdy.Calls == 1, "a listener that throws doesn't stop the next one");
        Expect.That(!brittle.isActiveAndEnabled && sturdy.isActiveAndEnabled, "its behaviour is switched off, the other isn't");
        Expect.That(Log.Errors == before + 1, $"logged once as an error ({Log.Errors - before})");

        var sys = r.Add(new Throwing());
        r.Step(3);
        Expect.That(sys.Ends == 3 && sturdy.Updates >= 3, $"a system that throws: the frame goes on ({sys.Ends} frame ends, {sturdy.Updates} updates)");
        Expect.That(Log.Errors == before + 2, $"and it's logged once, not each frame ({Log.Errors - before - 1})");

        string dir = Paths.Scratch("guard-crash");
        CrashReport.Install("guard-check", dir);
        Log.Info("a line before the crash");
        string file = CrashReport.Write("System.InvalidOperationException: a crash on purpose");
        string text = File.ReadAllText(file);
        Expect.That(text.Contains(KettleInfo.Version) && text.Contains("a crash on purpose") && text.Contains("a line before the crash")
            && text.Contains(Kettle.Platform.PlatformInfo.Describe()), "a crash file says what, which version, on what machine, and the log's last lines");
        Expect.That(CrashReport.Unseen() is { } seen && seen.EndsWith(".seen.txt") && CrashReport.Unseen() == null, "the next launch finds it once");
        Note.Add("a throwing listener and system logged once each, the game kept running; crash file written and found");
    }
}
