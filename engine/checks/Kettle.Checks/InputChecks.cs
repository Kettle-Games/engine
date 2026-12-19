using System.Numerics;

namespace Kettle.Checks;

/// <summary>Moves with the standard axes, counts jumps and fires: everything it does comes from Input.</summary>
public sealed class Runner : Behaviour
{
    public float speed = 3;
    [LiveOnly] public int jumps, shots;
    protected override void Update()
    {
        transform.position += new Vector3(Input.GetAxis(Input.Horizontal), 0, Input.GetAxis(Input.Vertical)) * (speed * Time.deltaTime);
        if (Input.GetButtonDown(Input.Jump)) jumps++;
        if (Input.GetButtonUp(Input.Fire)) shots++;
    }
}

/// <summary>Milestone 8: input recorded frame by frame plays back to the same game, through the text file.</summary>
static class InputChecks
{
    const string Scene = """
    {"kettle": "scene", "version": 2, "name": "run", "objects": [
      {"$id": "696e700000000001", "name": "Runner", "components": [
        {"$type": "Transform", "$id": "696e700100000001"},
        {"$type": "Runner", "$id": "696e700100000002"}
      ]}
    ]}
    """;

    static (Runtime, Runner) Make()
    {
        Input.Clear();
        var r = new Runtime { Deterministic = true };
        r.Types.Register<Runner>();
        var s = r.Load(SceneFormat.Read(Scene, "run"), "run");
        return (r, s.Find("Runner").GetComponent<Runner>());
    }

    [Check("input-replay", Order = 66)]
    static void Replay()
    {
        // record: a host feeds input between frames
        var (r, runner) = Make();
        var rec = InputRecording.Record();
        for (int f = 0; f < 240; f++)
        {
            Input.SetAxis(Input.Horizontal, f < 60 ? 1 : f < 90 ? -0.5f : 0);
            Input.SetAxis(Input.Vertical, f is > 100 and < 180 ? MathF.Sin(f * 0.1f) : 0);
            if (f % 37 == 5) Input.Tap(Input.Jump);
            Input.SetButton(Input.Fire, f is > 150 and < 160 or > 200 and < 202);
            r.Tick(0);
        }
        rec.Stop();
        var end = runner.transform.position;
        Expect.That(runner.jumps == 7 && runner.shots == 2, $"the recorded run jumped 7 times and fired twice: {runner.jumps}, {runner.shots}");

        // the file round-trips
        string text = rec.ToText();
        var back = InputRecording.Parse(text);
        Expect.Equal(text, back.ToText(), "the text reads back to the same text");
        Expect.Equal(rec.Changes, back.Changes, "same changes");

        // play it into a fresh game: the same run, bit for bit
        var (r2, runner2) = Make();
        back.Play();
        for (int f = 0; f < 240; f++) r2.Tick(0);
        Expect.Equal(end, runner2.transform.position, "the replayed run ends in the same place");
        Expect.That(runner2.jumps == runner.jumps && runner2.shots == runner.shots, "…with the same jumps and shots");
        Expect.That(back.Finished, "playback reached the end");

        // playback allocates nothing; hosts' input is ignored while it plays
        var (r3, runner3) = Make();
        var again = InputRecording.Parse(text);
        again.Play();
        for (int f = 0; f < 20; f++) { Input.SetAxis(Input.Horizontal, -1); r3.Tick(0); }
        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int f = 20; f < 240; f++) { Input.SetAxis(Input.Horizontal, -1); r3.Tick(0); }
        long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
        again.Stop();
        Expect.Equal(end, runner3.transform.position, "a host's own input doesn't leak into a replay");
        Expect.Equal(0L, bytes, "220 frames of playback allocate nothing");
        Expect.Throws<FormatException>(() => InputRecording.Parse("kettle-input 1\nnames Jump\n3 Fly=down"), "an unknown name is refused", "Fly=down");
        Input.Clear();
        Note.Add($"{rec.Changes} changes over 240 frames, {text.Length} bytes of text; replayed bit for bit");
    }
}
