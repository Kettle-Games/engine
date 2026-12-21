using System.Diagnostics;
using Kettle.Shells;
using Kettle.Shells.Studio;

namespace Kettle.Checks;

/// <summary>Skins (goal 3): themes as files a person or an agent writes and edits live. A theme file in a theme folder
/// is a theme by name, listed in Studio's Theme menu beside the built-in ones; choosing it uses it; New theme asks the
/// host for a file from the one in use; a saved edit is read again, a broken one keeps the look.</summary>
static partial class EditorChecks
{
    [Check("editor-skins", Order = 56, Errors = [])]
    static void Skins()
    {
        string dir = Paths.Scratch("editor-skins");
        string folder = Path.Combine(dir, "themes");
        Directory.CreateDirectory(folder);
        string mine = Path.Combine(folder, "Mine.theme.json");
        File.WriteAllText(mine, """
            // three lines are a theme: its base, and what differs
            { "kettle": "theme", "version": 1, "name": "Mine", "base": "frost", "colors": { "accent": "#C0392B" } }
            """);
        File.WriteAllText(Path.Combine(folder, "Broken.theme.json"), "{ \"kettle\": \"theme\", \"colors\": { \"accent\": \"red\" } }");
        var before = Theme.Current;
        ThemeData.Folders.Add(folder);
        try
        {
            // a theme by name, from the folder
            var t = ThemeData.Load("mine");
            Expect.That(t.Name == "Mine" && t.Source == mine && ThemeData.Hex(t.Accent) == "#C0392B" && t.Margin == ThemeData.Load("frost").Margin,
                $"\"mine\" is the folder's Mine.theme.json, Frost but for its accent ({t.Name}, {t.Source}, {ThemeData.Hex(t.Accent)})");
            ExpectLog.Error("Broken.theme.json left out");
            var all = ThemeData.Available();
            Expect.Equal("frost,dark,Mine", string.Join(",", all.Select(a => a.Name)), "the themes to choose: built in, then the folder's (a broken one left out)");

            // Studio's Theme menu lists it; choosing it uses it and tells the host its name
            using var rig = new Rig("editor-skins-studio");   // its own scratch folder (a rig clears its folder)
            var c = CanvasAt(1, out _);
            var studio = new StudioShell(rig.K) { Panels = PanelMode.Focus };
            var d = new Driver(studio, c);
            string chosen = null; int asked = 0;
            studio.ThemeChosen += n => chosen = n;
            studio.NewThemeAsked += () => asked++;
            var rest = new ShellInput { Pointer = new(640, 400), Dt = 1 / 60f };
            void Run(int n) { for (int i = 0; i < n; i++) d.Frame(rest); }
            Run(3);
            d.Click(studio.Find("kettle menu")!.Value.Center);
            Run(3);
            d.Click(studio.Find("kettle theme")!.Value.Center);
            Run(3);
            Expect.That(studio.Showing == StudioShell.Menu.Kettle, "the kettle menu is open: " + studio.Showing);
            Expect.That(studio.Find("theme frost") != null && studio.Find("theme dark") != null && studio.Find("theme Mine") != null && studio.Find("theme new") != null,
                "the Theme menu: Frost, Solid dark, Mine, New theme: " + string.Join(" ", new[] { "theme frost", "theme dark", "theme Mine", "theme new" }.Select(x => $"{x}={studio.Find(x) != null}")));
            d.Click(studio.Find("theme Mine")!.Value.Center);
            Run(3);
            Expect.That(Theme.Current.Source == mine && chosen == "Mine", $"choosing Mine uses it ({Theme.Current.Source}) and the host keeps \"{chosen}\"");
            if (studio.Find("theme new") == null) { d.Click(studio.Find("kettle menu")!.Value.Center); Run(3); d.Click(studio.Find("kettle theme")!.Value.Center); Run(3); }
            d.Click(studio.Find("theme new")!.Value.Center);
            Run(2);
            Expect.Equal(1, asked, "New theme asks the host (a shell writes no files)");
            Fits(c, "Studio in Mine");

            // a new theme's starting file: the one in use as its base, and its highlight; it loads as the same look
            string starter = Path.Combine(folder, "Fresh.theme.json");
            File.WriteAllText(starter, ThemeData.Starter("Fresh", Theme.Current));
            var fresh = ThemeData.Load("fresh");
            Expect.That(fresh.Name == "Fresh" && fresh.Accent == Theme.Current.Accent && fresh.Panel == Theme.Current.Panel && fresh.Radius == Theme.Current.Radius,
                "a starter file loads as the look it was made from");

            // edited live: a save is read again; a broken save keeps the look and says why
            var watch = new ThemeWatch();
            watch.Watch(Theme.Current);
            Expect.That(watch.Poll(out _) == null, "nothing to read before an edit");
            File.WriteAllText(mine, File.ReadAllText(mine).Replace("#C0392B", "#16A085"));
            File.SetLastWriteTimeUtc(mine, DateTime.UtcNow.AddSeconds(2));
            var again = watch.Poll(out string err);
            Expect.That(again != null && err == null && ThemeData.Hex(again.Accent) == "#16A085", $"a saved edit is read again ({err})");
            File.WriteAllText(mine, "{ \"kettle\": \"theme\", \"colors\": { \"accent\": \"teal\" } }");
            File.SetLastWriteTimeUtc(mine, DateTime.UtcNow.AddSeconds(4));
            Expect.That(watch.Poll(out err) == null && err?.Contains("isn't a colour") == true, $"a broken edit isn't used, and says why ({err})");
            studio.Dispose();
        }
        finally
        {
            ThemeData.Folders.Remove(folder);
            Theme.Use(before);
        }
        Note.Add("a theme file by name, in the Theme menu, chosen, New theme, a starter file, live edits and broken ones");
    }
}
