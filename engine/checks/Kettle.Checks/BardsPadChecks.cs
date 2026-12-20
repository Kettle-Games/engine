using System.Globalization;
using System.Numerics;
using System.Text.RegularExpressions;
using Kettle.Pipeline;

namespace Kettle.Checks;

/// <summary>Built Bards played with a gamepad alone, as on a Steam Deck (the player's scripted pad, <c>--pad</c>, which
/// reads as a connected Deck): the d-pad puts the title's focus on Play Offline and A starts the game; the left stick
/// walks the bard; X at the caravan opens its screen, A equips the lute and B closes it; the right trigger raises the
/// lute and the right stick plays its note wheel, heard in the mix. No picture is asked for, so there is no renderer;
/// the pictures in STATUS were taken the same way with <c>--snap</c>.</summary>
static class BardsPadChecks
{
    [Check("bards-pad", Order = 52, Slow = true)]
    static void Pad()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        string output = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-build", Targets.HostOs);   // shared with bards-soak
        string exe = Builder.Build(Kettle.Project.Load(root), Targets.HostOs, output).Player;
        Expect.That(File.Exists(exe), "Bards built: " + exe);

        string dir = Paths.Scratch("bards-pad"), wav = Path.Combine(dir, "pad.wav");
        string[] session =
        [
            "--headless", "--deterministic", "--shot-only", "--player", "PlayerController", "--frames", "1500", "--wav", wav,
            // the title: nothing has focus until the pad is used; the d-pad gives it to Play Offline, A presses it
            "--selected", "before@70", "--pad", "down@80-83", "--selected", "title@100", "--pad", "south@120-123",
            // the left stick walks, the right stick turns the camera, A jumps
            "--where", "start@300", "--pad", "ly=-1@300-600", "--pad", "rx=0.6@400-450", "--pad", "south@500-503", "--where", "walked@600",
            // at the caravan's door: X opens its screen, A equips the first instrument (the lute), B closes it
            "--stand", "Caravan:-z:1.6@700", "--pad", "west@730-733", "--pad", "south@900-903", "--pad", "east@1000-1003",
            // the right trigger raises the lute; the right stick sweeps the note wheel
            "--pad", "rt@1100-1400", "--pad", "rx=1@1200-1260", "--pad", "ry=-1@1260-1300", "--pad", "rx=-1@1300-1380",
        ];
        using var run = NetChecks.Start(exe, dir, "pad", null, session);
        Expect.That(run.Wait(600), "the session finished\n" + Tail(run.Text));
        Expect.Equal(0, run.Code, "exit code\n" + Tail(run.Text));
        string text = run.Text;
        Expect.That(text.Contains("0 problem(s)"), "no problems\n" + Tail(text));
        Expect.That(text.Contains("selected before at frame 70: nothing"), "nothing has the title's focus before the pad is used\n" + Tail(text));
        Expect.That(text.Contains("selected title at frame 100: Play Offline Button \"Play Offline\""), "the d-pad gave Play Offline the focus\n" + Tail(text));
        Vector3 Where(string label)
        {
            var m = Regex.Match(text, $@"player {label} at frame \d+: \((-?[\d.]+), (-?[\d.]+), (-?[\d.]+)\)");
            Expect.That(m.Success, $"A started the game: the player is there at \"{label}\"\n{Tail(text)}");
            float F(int g) => float.Parse(m.Groups[g].Value, CultureInfo.InvariantCulture);
            return new Vector3(F(1), F(2), F(3));
        }
        float walked = Vector2.Distance(new Vector2(Where("start").X, Where("start").Z), new Vector2(Where("walked").X, Where("walked").Z));
        Expect.That(walked > 10, $"the left stick walked the bard ({walked:F1} m in 5 s)");
        Expect.That(text.Contains("stood the local player"), "at the caravan's door\n" + Tail(text));

        // the note wheel's notes (the lute equipped through the caravan screen by pad: without it the trigger raises nothing)
        var (before, during) = Peaks(wav, (int)(1100 / 60.0 * 48000), (int)(1200 / 60.0 * 48000), (int)(1400 / 60.0 * 48000));
        Expect.That(before < 0.002f && during > 0.01f, $"the lute heard as the right stick swept the wheel (peak {before:F4} before, {during:F4} during)");
        Note.Add($"by pad alone: the title's focus and A, {walked:F0} m walked by stick, the caravan opened by X, the lute equipped by A, its notes by the right stick (peak {during:F3})");
    }

    /// <summary>The mix's peak from <paramref name="a"/> to <paramref name="b"/> and from <paramref name="b"/> to
    /// <paramref name="c"/> (samples at 48 kHz), from the player's float WAV.</summary>
    static (float, float) Peaks(string wav, int a, int b, int c)
    {
        var bytes = File.ReadAllBytes(wav);
        int data = bytes.AsSpan().IndexOf("data"u8) + 8;
        int channels = BitConverter.ToInt16(bytes, 22);
        float Peak(int from, int to)
        {
            float p = 0;
            for (long i = (long)from * channels; i < (long)to * channels && data + i * 4 + 4 <= bytes.Length; i++)
                p = MathF.Max(p, MathF.Abs(BitConverter.ToSingle(bytes, data + (int)(i * 4))));
            return p;
        }
        return (Peak(a, b), Peak(b, c));
    }

    static string Tail(string text) => string.Join('\n', text.Split('\n').TakeLast(25));
}
