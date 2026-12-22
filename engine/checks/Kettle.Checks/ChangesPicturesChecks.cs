using Kettle.Kernel;
using Kettle.Render.Import;

namespace Kettle.Checks;

/// <summary>Goal 9: pictures of what changed for the Changes panel. A bare remote and two clones (ada and bo, as
/// changes-remote): bo's editor, headless with a renderer, draws its own changes since the last checkpoint, what
/// getting the latest would bring (ada's), and a conflict's two sides; each a before, an after and the two side by
/// side with the changed objects outlined.</summary>
static class ChangesPicturesChecks
{
    const string Scene = "scenes/meadow.scene.json";

    static string Git(string dir, params string[] args)
    {
        var r = SourceControl.Run(dir, args);
        Expect.Equal(0, r.Code, $"git {string.Join(" ", args)} in {Path.GetFileName(dir)}: {r.Message}");
        return r.Out.Trim();
    }

    static void Identity(string dir, string name)
    {
        Git(dir, "config", "user.name", name);
        Git(dir, "config", "user.email", name.ToLowerInvariant() + "@kettle.invalid");
        Git(dir, "config", "commit.gpgsign", "false");
    }

    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    /// <summary>How many pixels of two pictures differ (by more than a little, any channel).</summary>
    static int Differ(string a, string b)
    {
        var x = GltfImport.Image(File.ReadAllBytes(a), "a", srgb: false);
        var y = GltfImport.Image(File.ReadAllBytes(b), "b", srgb: false);
        Expect.That(x.Width == y.Width && x.Height == y.Height, $"{a} and {b} are the same size");
        byte[] p = x.Levels[0], q = y.Levels[0];
        int n = 0;
        for (int i = 0; i + 3 < p.Length; i += 4)
            if (Math.Abs(p[i] - q[i]) > 24 || Math.Abs(p[i + 1] - q[i + 1]) > 24 || Math.Abs(p[i + 2] - q[i + 2]) > 24) n++;
        return n;
    }

    [Check("changes-pictures", Slow = true, Order = 20)]
    static void Pictures()
    {
        if (SourceControl.Run(Path.GetTempPath(), "--version").Code != 0) throw new SkipCheck("git isn't installed");
        Changes.DriverCommand = $"dotnet \"{MeadowChecks.EditorPath().Replace('\\', '/')}\" merge-driver";
        string root = Paths.Scratch("changes-pictures");
        string remote = Path.Combine(root, "remote.git"), adaDir = KernelChecks.Meadow("changes-pictures-ada"), boDir = Path.Combine(root, "bo");
        Directory.CreateDirectory(remote);
        Git(remote, "init", "-q", "--bare", "-b", "main");
        Git(adaDir, "init", "-q", "-b", "main");
        Identity(adaDir, "Ada");
        Git(adaDir, "remote", "add", "origin", remote);
        using (var ada = Kernel.Kernel.Open(adaDir))
        {
            Ok(ada, "changes setup");
            Ok(ada, "changes save \"start\"");
            Ok(ada, "changes share");
            Git(root, "clone", "-q", remote, boDir);
            Identity(boDir, "Bo");
            using (var bo = Kernel.Kernel.Open(boDir))
            {
                Ok(bo, "changes setup");
                // ada: the Oak moved and painted green, shared; bo: the Oak painted blue, checkpointed (a conflict to come)
                Ok(ada, "set World/Oak.Transform.localPosition (-3, 1, 2)");
                Ok(ada, "set World/Oak.Shape.color #00FF00");
                Ok(ada, "changes save \"ada: the oak over there, green\"");
                Ok(ada, "changes share");
                Ok(bo, "set World/Oak.Shape.color #0000FF");
                Ok(bo, "changes save \"bo: a blue oak\"");
                // and, not checkpointed yet, a big red ball by the oak
                Ok(bo, "create Ball in World with Shape mesh=sphere color=#FF2020");
                Ok(bo, "set World/Ball.Transform.localPosition (1, 1, 1)"); Ok(bo, "set World/Ball.Transform.localScale (2, 2, 2)");
                Ok(bo, "save");
            }
        }

        // drawn with the studio open first: its view mustn't be the pictures' camera (the panel's path drew from it once)
        File.WriteAllText(Path.Combine(boDir, "studio.kcmd"), "shell studio\nframes 2\nchanges pictures since\nframes 2\n");
        var (sc, st) = MeadowChecks.Kettle("--headless", "--project", boDir, "--script", "studio.kcmd", "--size", "640x360");
        Expect.Equal(0, sc, "bo's studio drew the pictures\n" + st);
        string inStudio = Path.Combine(root, "since-in-studio.png");
        File.Copy(Path.Combine(boDir, "build", "changes", "since", "meadow", "after.png"), inStudio);

        // bo's editor draws them (headless, with a renderer)
        File.WriteAllText(Path.Combine(boDir, "pictures.kcmd"), string.Join("\n",
            "frames 2",
            "changes pictures since",
            "changes pictures incoming",
            "changes save \"bo: a ball\"",
            "changes get latest",
            "changes pictures conflicts",
            "frames 2", ""));
        var (code, text) = MeadowChecks.Kettle("--headless", "--project", boDir, "--script", "pictures.kcmd", "--size", "640x360");
        Expect.Equal(0, code, "bo's editor ran the script\n" + text);
        Expect.That(text.Contains("1 object changed") && text.Contains("added World/Ball"), "since the last checkpoint: the ball, in words\n" + text);
        Expect.That(text.Contains("1 conflict") && text.Contains("World/Oak.Shape.color"), "the conflict, in words\n" + text);

        string Dir(string kind) => Path.Combine(boDir, "build", "changes", kind, "meadow");
        int studioDiffers = Differ(inStudio, Path.Combine(Dir("since"), "after.png"));
        Expect.That(studioDiffers < 100, $"the studio's pictures are the same as the script's ({studioDiffers} pixels differ): framed by the changes, not the editor's view");
        var seen = new List<string>();
        foreach (var kind in new[] { "since", "incoming", "conflict" })
        {
            string d = Dir(kind);
            foreach (var f in new[] { "before.png", "after.png", "compare.png" })
                Expect.That(File.Exists(Path.Combine(d, f)), $"{kind}: {f} drawn\n{text}");
            int n = Differ(Path.Combine(d, "before.png"), Path.Combine(d, "after.png"));
            Expect.That(n > 200, $"{kind}: before and after differ where it changed ({n} pixels)");
            seen.Add($"{kind} {n} px");
            File.Copy(Path.Combine(d, "compare.png"), Paths.Of($"docs/status/changes-{kind}.png"), overwrite: true);
        }
        Note.Add("pictures for the Changes panel, drawn by the editor: since the last checkpoint (a ball added), incoming (ada's oak " +
                 $"moved and green, before getting it), a conflict (blue mine, green theirs): {string.Join(", ", seen)} changed; docs/status/changes-*.png");
    }
}
