using System.Security.Cryptography;

namespace Kettle.Checks;

/// <summary>A headless run on a project in the engine's checkout works on a copy: a script that edits and takes
/// pictures leaves the engine's fixtures (engine/checks/fixtures) as they were, and --write is how to edit in place. A
/// game's own repository (Meadow's, beside the engine's) is edited in place (both-shells).</summary>
static class HeadlessChecks
{
    [Check("headless-leaves-games", Order = 41)]
    static void LeavesGames()
    {
        string tiny = Paths.Of("checks/fixtures/Tiny");
        string before = Fingerprint(tiny);
        string dir = Paths.Scratch("headless-leaves-games");
        string script = Path.Combine(dir, "edit.kcmd");
        File.WriteAllLines(script, [
            "set World/Oak.Transform.localPosition (9, 0, 9)",
            "create Stray in World with Shape mesh=sphere",
            "frames 3",
            "shot edited.png",
        ]);
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", tiny, "--script", script, "--out", dir, "--size", "320x180");
        Expect.Equal(0, code, "the run\n" + text);
        Expect.That(text.Contains("working on a copy"), "it says it works on a copy:\n" + text);
        Expect.That(File.Exists(Path.Combine(dir, "edited.png")), "its picture is written to --out");
        Expect.Equal(before, Fingerprint(tiny), "the fixture's files are as they were");
        Note.Add("an editing script with a shot on a fixture in the engine's checkout: the picture written, the project's files unchanged");
    }

    /// <summary>Every file's path and bytes, but what a run may keep beside a project (.kettle, build).</summary>
    static string Fingerprint(string root)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var f in Directory.GetFiles(root, "*", SearchOption.AllDirectories).Order(StringComparer.Ordinal))
        {
            string rel = Path.GetRelativePath(root, f).Replace('\\', '/');
            if (rel.StartsWith(".kettle/", StringComparison.Ordinal) || rel.StartsWith("build/", StringComparison.Ordinal)) continue;
            sha.AppendData(System.Text.Encoding.UTF8.GetBytes(rel));
            sha.AppendData(File.ReadAllBytes(f));
        }
        return Convert.ToHexString(sha.GetHashAndReset());
    }
}
