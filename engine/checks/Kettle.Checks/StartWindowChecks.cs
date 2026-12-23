using System.Numerics;
using Kettle.Kernel;
using Kettle.Shells;
using Kettle.Shells.Start;
using Kettle.Shells.Studio;
using Kettle.UI;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>The start window (the editor opened without a project): the projects opened before, newest first, kept in
/// prefs.json beside whatever else is in it; a row opens its project; one taken off the list; Open folder with a Kettle
/// project, a Unity project (Convert) and anything else; New project's form.</summary>
static partial class EditorChecks
{
    [Check("editor-start-window", Order = 57)]
    static void StartWindow()
    {
        string dir = Paths.Scratch("editor-start-window");
        string prefs = Path.Combine(dir, "prefs.json");
        File.WriteAllText(prefs, "{ \"Kept.Other\": 3 }");
        string meadow = Path.Combine(dir, "Meadow"), other = Path.Combine(dir, "Other"), gone = Path.Combine(dir, "Gone");
        KernelChecks.CopyMeadow(meadow);
        Directory.CreateDirectory(other);
        File.WriteAllText(Path.Combine(other, "kettle.project.json"), "{ \"kettle\": \"project\", \"version\": 2, \"name\": \"Other\" }");
        var t0 = DateTime.UtcNow.AddHours(-3);
        void Touch(string root, string name, DateTime at) => File.WriteAllText(prefs, RecentProjects.Touched(File.ReadAllText(prefs), root, name, at));
        Touch(gone, "Gone", t0);
        Touch(other, "Other", t0.AddMinutes(1));
        Touch(meadow, "Meadow", t0.AddMinutes(2));
        var listed = RecentProjects.Load(prefs);
        Expect.Equal("Meadow, Other, Gone", string.Join(", ", listed.Select(p => p.Name)), "newest first");
        Expect.That(File.ReadAllText(prefs).Contains("Kept.Other"), "prefs.json keeps what else is in it");
        Touch(other, "Other", t0.AddMinutes(3));
        Expect.Equal("Other, Meadow, Gone", string.Join(", ", RecentProjects.Load(prefs).Select(p => p.Name)), "opened again: to the top, once");
        Expect.Equal("Yesterday", RecentProjects.When(DateTime.Now.Date.AddDays(-1).AddHours(12).ToUniversalTime(), DateTime.Now.Date.AddHours(13).ToUniversalTime()), "when, in words");

        using var k = Kernel.Kernel.Open(meadow);
        var c = CanvasAt(1, out _);
        var start = new StartShell(k, prefs) { Forget = root => File.WriteAllText(prefs, RecentProjects.Removed(File.ReadAllText(prefs), root)) };
        var d = new Driver(start, c);
        var rest = new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) start.Frame(rest, c, null); }
        Rect At(string id) => start.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        bool Shown(string id) => start.Find(id) != null;
        void Click(string id) { d.Click(At(id).Center); Run(2); }
        Run(2);
        Expect.That(Shown("project Other") && Shown("project Meadow") && Shown("project Gone") && Shown("Open folder") && Shown("New project"),
            $"the list, Open folder and New project: Other {Shown("project Other")}, Meadow {Shown("project Meadow")}, Gone {Shown("project Gone")}, listed {string.Join(",", start.Listed.Select(p => p.Name))}");
        Expect.That(At("project Other").Y < At("project Meadow").Y && At("project Meadow").Y < At("project Gone").Y, "newest at the top");

        // taken off the list: the folder stays
        Click("remove Gone");
        Expect.That(!Shown("project Gone") && RecentProjects.Load(prefs).Count == 2, "a project taken off the list");
        // a missing project's row doesn't open
        Expect.That(start.Chosen == null, "nothing chosen yet");
        Click("project Meadow");
        Expect.Equal(Path.GetFullPath(meadow), start.Chosen, "a row opens its project");

        // Open folder: a Unity project offers to convert; anything else says so
        var start2 = new StartShell(k, prefs);
        var d2 = new Driver(start2, c);
        string unity = Path.Combine(dir, "Unity Game");
        Directory.CreateDirectory(Path.Combine(unity, "Assets"));
        Directory.CreateDirectory(Path.Combine(unity, "ProjectSettings"));
        start2.OpenFolder(unity);
        start2.Frame(rest, c, null);
        Expect.That(start2.Find("unity convert") != null && start2.Chosen == null, "a Unity project: Convert");
        string converted = Path.Combine(dir, "converted");
        StartShell.Conversion job = null;
        start2.Convert = f => job = new StartShell.Conversion { Line = "1/2 converting" };
        d2.Click(start2.Find("unity convert")!.Value.Center);
        start2.Frame(rest, c, null);
        Expect.That(job != null && start2.Find("unity convert") == null, "converting");
        job.Project = other;
        job.Done = true;
        start2.Frame(rest, c, null);
        Expect.Equal(Path.GetFullPath(other), start2.Chosen, "once converted, it opens");
        _ = converted;

        var start3 = new StartShell(k, prefs);
        var d3 = new Driver(start3, c);
        start3.OpenFolder(dir);
        start3.Frame(rest, c, null);
        Expect.That(start3.Chosen == null && start3.Find("unity convert") == null, "a folder that's neither: nothing opens");
        start3.OpenFolder(meadow);
        Expect.Equal(Path.GetFullPath(meadow), start3.Chosen, "Open folder with a Kettle project opens it");

        // a project that takes a while to open: the window stays up saying so, takes no other click, and stays if it can't
        var start5 = new StartShell(k, prefs);
        var d5 = new Driver(start5, c);
        StartShell.Opening opening = null;
        int asked = 0;
        start5.Open = f => { asked++; return opening = new StartShell.Opening { Name = "Meadow" }; };
        d5.Click(start5.Find("project Meadow")!.Value.Center);
        start5.Frame(rest, c, null);
        Expect.That(opening != null && start5.Chosen == null && start5.Find("opening") != null, "opening: the window stays");
        d5.Click(start5.Find("project Other")!.Value.Center);
        Expect.Equal(1, asked, "one project at a time");
        opening.Failed = true;
        opening.Done = true;
        start5.Frame(rest, c, null);
        Expect.That(start5.Chosen == null, "couldn't open: back to the list");
        d5.Click(start5.Find("project Meadow")!.Value.Center);
        opening.Done = true;
        start5.Frame(rest, c, null);
        Expect.Equal(Path.GetFullPath(meadow), start5.Chosen, "ready: it opens");

        // New project: a name and where, then Create makes it and opens it
        var start4 = new StartShell(k, prefs);
        var d4 = new Driver(start4, c);
        string made = null;
        start4.MakeProject = (folder, name) => { made = folder; return null; };
        d4.Click(start4.Find("New project")!.Value.Center);
        start4.Frame(rest, c, null);
        Expect.That(start4.Find("new create") != null && start4.Find("new name") != null, "New project: its name, where, Create");
        d4.Click(start4.Find("new create")!.Value.Center);
        start4.Frame(rest, c, null);
        Expect.That(made != null && made.EndsWith("My Game", StringComparison.Ordinal) && start4.Chosen == Path.GetFullPath(made), $"Create makes it and opens it ({made})");
        Note.Add("recent projects newest first in prefs.json (its other keys kept), remove, a row opens, Open folder (Kettle, Unity with Convert, neither), New project");
    }
}
