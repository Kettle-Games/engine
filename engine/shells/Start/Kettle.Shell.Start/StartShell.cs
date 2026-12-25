using System.Numerics;
using Kettle.Render;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells.Start;

using Rect = Kettle.UI.Rect;

/// <summary>The start window (like Unity Hub): what the editor shows when it's opened without a project. The projects
/// opened before, newest first (picture, name, folder, when), Open folder, New project, and a Unity project's folder
/// converted on the way in (<c>kettle try</c>). Its choice is <see cref="Chosen"/>; the host then opens that project.
/// Whatever touches the system (the folder picker, making a project, converting) the host hands it, so it draws the
/// same in a check.</summary>
public sealed class StartShell : IShell
{
    public string Name => "start";

    readonly Widgets ui = new();
    public CommandSender Commands { get; }
    public SceneCamera Camera => null;   // no view of a scene
    public PanelMode Panels { get; set; }
    public Rect ViewRect { get; private set; }
    public Rect? Find(string label) => ui.Find(label);
    public System.Numerics.Vector3? WorldAt(Vector2 screen) => null;
    public Vector2? ScreenOf(System.Numerics.Vector3 world) => null;

    /// <summary>The project to open (its folder), once one is chosen.</summary>
    public string Chosen { get; private set; }

    // ---- what the host hands it ----
    /// <summary>The system's folder picker: the start folder, then what to do with the folder chosen (or null).</summary>
    public Action<string, Action<string>> ChooseFolder;
    /// <summary>Makes a new project in a folder with a name: null, or what went wrong.</summary>
    public Func<string, string, string> MakeProject;
    /// <summary>Takes a project off the list (in prefs.json; its folder stays).</summary>
    public Action<string> Forget;
    /// <summary>Starts converting a Unity project's folder.</summary>
    public Func<string, Conversion> Convert;

    /// <summary>A Unity project being converted (the host fills it in from <c>kettle try</c>'s output).</summary>
    public sealed class Conversion
    {
        public volatile string Line = "";
        public volatile bool Done;
        /// <summary>The converted project's folder, once done (null if it failed).</summary>
        public volatile string Project;
    }

    /// <summary>Starts getting a chosen project ready (the host reads it and compiles its scripts); the window stays up
    /// until it's done, then <see cref="Chosen"/> is set. Null: chosen at once.</summary>
    public Func<string, Opening> Open;

    /// <summary>A project being opened (the host fills it in).</summary>
    public sealed class Opening
    {
        public string Name;
        public volatile bool Done, Failed;
    }

    // ---- what it shows ----
    sealed class Row
    {
        public RecentProject Project;
        public string Folder, When, Picture, Initial;
        public bool Missing;
    }
    readonly List<Row> rows = new();
    readonly string prefs;
    enum Mode { List, New, Unity, Converting, Opening }
    Mode mode;
    string newName = "My Game", newWhere;
    string unityFolder, unityName, problem;
    Conversion converting;
    Opening opening;
    string openingFolder;
    bool Busy => mode is Mode.Converting or Mode.Opening;
    readonly System.Collections.Concurrent.ConcurrentQueue<Action> answers = new();

    public StartShell(K kernel) : this(kernel, null) { }

    /// <summary>With the recent list read from <paramref name="prefsFile"/> (null: the user's).</summary>
    public StartShell(K kernel, string prefsFile)
    {
        Commands = new CommandSender(kernel);
        prefs = prefsFile;
        newWhere = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments) is { Length: > 0 } d ? d
            : Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Kettle");
        Reload();
    }

    /// <summary>Reads the list again (made once, not while drawing).</summary>
    public void Reload()
    {
        rows.Clear();
        var now = DateTime.UtcNow;
        foreach (var p in RecentProjects.Load(prefs))
        {
            string pic = RecentProjects.PictureOf(p.Path);
            rows.Add(new Row
            {
                Project = p, Folder = Shorten(p.Path), When = RecentProjects.When(p.Opened, now),
                Picture = File.Exists(pic) ? pic : null, Initial = p.Name.Length > 0 ? p.Name[..1].ToUpperInvariant() : "?",
                Missing = !File.Exists(Path.Combine(p.Path, "kettle.project.json")),
            });
        }
    }

    /// <summary>The projects listed, as shown.</summary>
    public IReadOnlyList<RecentProject> Listed => rows.Select(r => r.Project).ToList();

    static string Shorten(string path)
    {
        string home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return !string.IsNullOrEmpty(home) && path.StartsWith(home, StringComparison.Ordinal) ? "~" + path[home.Length..] : path;
    }

    /// <summary>A folder to open: a Kettle project opens, a Unity project offers to be converted.</summary>
    public void OpenFolder(string folder)
    {
        if (string.IsNullOrEmpty(folder)) return;
        problem = null;
        if (File.Exists(Path.Combine(folder, "kettle.project.json"))) { Choose(folder); return; }
        if (Directory.Exists(Path.Combine(folder, "Assets")) && Directory.Exists(Path.Combine(folder, "ProjectSettings")))
        {
            unityFolder = folder;
            unityName = Path.GetFileName(folder.TrimEnd('/', '\\'));
            mode = Mode.Unity;
            return;
        }
        problem = "Not a Kettle or Unity project";
    }

    void Choose(string folder)
    {
        folder = Path.GetFullPath(folder);
        if (Open == null) { Chosen = folder; return; }
        problem = null;
        openingFolder = folder;
        opening = Open(folder);
        mode = Mode.Opening;
    }

    void FollowOpening()
    {
        if (mode != Mode.Opening || !opening.Done) return;
        if (!opening.Failed) { Chosen = openingFolder; return; }
        problem = "Couldn't open " + opening.Name;
        mode = Mode.List;
    }

    public void Frame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        while (answers.TryDequeue(out var a)) a();
        FollowOpening();
        c.Begin(renderer?.Width ?? c.PixelWidth, renderer?.Height ?? c.PixelHeight);
        ui.Begin(c, input);
        float w = c.Width, h = c.Height;
        ViewRect = new Rect(0, 0, w, h);
        // the backdrop: a quiet dark gradient, edge to edge
        c.FillQuad(new(0, 0), new(w, 0), new(w, h), new(0, h), Top, Top, Bottom, Bottom);

        float m = 28, width = Math.Min(960, w - 2 * m);
        var area = new Rect(MathF.Round((w - width) / 2), m, width, h - 2 * m);
        // the head: the title, then Open folder and New project on the right
        var head = new Rect(area.X, area.Y, area.W, 36);
        c.Text(head.X, ui.TextY(head, TextSize.LargeBold), "Projects", Theme.Text, TextSize.LargeBold);
        var newB = new Rect(head.Right - 128, head.Y + 2, 128, 32);
        var openB = new Rect(newB.X - 8 - 128, head.Y + 2, 128, 32);
        bool busy = Busy;
        if (ui.Button(openB, "Open folder") && !busy) ChooseFolder?.Invoke(newWhere, f => answers.Enqueue(() => OpenFolder(f)));
        if (ui.Button(newB, "New project", active: true) && !busy) { mode = Mode.New; problem = null; ui.Focus("new name", newName); }
        if (problem != null) c.Text(head.X + 120, ui.TextY(head), problem, Theme.Warn);

        float y = head.Bottom + 16;
        if (mode is Mode.New) y = NewForm(c, new Rect(area.X, y, area.W, 0)) + 12;
        if (mode is Mode.Unity or Mode.Converting) y = UnityForm(c, new Rect(area.X, y, area.W, 0)) + 12;

        if (mode is Mode.Opening) y = OpeningCard(c, new Rect(area.X, y, area.W, 0)) + 12;

        // the list
        var list = new Rect(area.X, y, area.W, Math.Max(0, area.Bottom - y));
        ui.Panel(list);
        if (rows.Count == 0) c.Text(list.X + 20, list.Y + 18, "No projects yet", Theme.Dim);
        else
        {
            var inner = list.Inset(8);
            const float rowH = 84;
            float ry = ui.BeginScroll(inner, "projects");   // the first row's top
            for (int i = 0; i < rows.Count; i++, ry += rowH)
            {
                var r = new Rect(inner.X, ry, inner.W, rowH - 4);
                if (r.Bottom < inner.Y || r.Y > inner.Bottom) continue;
                ProjectRow(c, input, rows[i], r, ref i);
            }
            ui.EndScroll(inner, "projects", rows.Count * rowH);
        }
        ui.End();
    }

    static readonly Color Top = new(0.105f, 0.115f, 0.13f), Bottom = new(0.07f, 0.075f, 0.085f);

    void ProjectRow(UiCanvas c, in ShellInput input, Row row, Rect r, ref int i)
    {
        bool hover = r.Contains(input.Pointer) && c.Clipped.Contains(input.Pointer);
        string id = "project " + row.Project.Name;
        ui.Place(id, r);
        if (hover) c.RoundFill(r, 8, Theme.Hover);
        // the picture: the project as it last looked, else its initial
        var pic = new Rect(r.X + 8, r.Y + 6, 120, r.H - 12);
        if (row.Picture == null || !c.PictureWide(pic, row.Picture, Color.white))
        {
            c.RoundFill(pic, 6, Theme.Field);
            c.TextIn(pic, row.Initial, Theme.Dim, TextSize.LargeBold);
        }
        float x = pic.Right + 16;
        var remove = new Rect(r.Right - 36, r.Y + (r.H - 28) / 2, 28, 28);
        float right = remove.X - 12;
        float whenW = c.Measure(row.When, TextSize.Small);
        c.Text(right - whenW, r.Y + 18, row.When, Theme.Dim, TextSize.Small);
        c.TextFit(x, r.Y + 16, right - whenW - 16 - x, row.Project.Name, row.Missing ? Theme.Dim : Theme.Text, TextSize.Bold);
        c.TextFit(x, r.Y + 42, right - 16 - x, row.Folder, Theme.Dim, TextSize.Mono);
        if (row.Missing) c.Text(right - c.Measure("Missing", TextSize.Small), r.Y + 44, "Missing", Theme.Warn, TextSize.Small);
        // take it off the list (the folder stays)
        ui.Place("remove " + row.Project.Name, remove);
        if (hover || remove.Contains(input.Pointer))
        {
            if (remove.Contains(input.Pointer)) c.RoundFill(remove, 6, Theme.ButtonHover);
            Icons.Draw(c, Icon.Close, remove.Center, 14, Theme.Dim);
        }
        if (ui.Clicked(remove))
        {
            Forget?.Invoke(row.Project.Path);
            rows.Remove(row);
            i = rows.Count;   // the rows changed: drawn again next frame
            return;
        }
        if (ui.Clicked(r) && !row.Missing && !Busy) Choose(row.Project.Path);
    }

    float NewForm(UiCanvas c, Rect at)
    {
        var p = new Rect(at.X, at.Y, at.W, 112);
        ui.Panel(p);
        float x = p.X + 20, y = p.Y + 16;
        c.Text(x, y + 6, "Name", Theme.Dim, TextSize.Small);
        if (ui.TextField(new Rect(x + 90, y, 260, 30), "new name", newName, out var name)) newName = name.Trim();
        c.Text(x, y + 48, "Location", Theme.Dim, TextSize.Small);
        string where = Path.Combine(newWhere, newName.Length > 0 ? newName : "…");
        c.TextFit(x + 90, y + 48, p.W - 90 - 2 * 20 - 3 * 100, Shorten(where), Theme.Text, TextSize.Mono);
        var create = new Rect(p.Right - 20 - 100, y + 40, 100, 30);
        var cancel = new Rect(create.X - 8 - 92, y + 40, 92, 30);
        var change = new Rect(cancel.X - 8 - 92, y + 40, 92, 30);
        if (ui.Button(change, "Change", id: "new location")) ChooseFolder?.Invoke(newWhere, f => answers.Enqueue(() => { if (f != null) newWhere = f; }));
        if (ui.Button(cancel, "Cancel", id: "new cancel")) { mode = Mode.List; problem = null; }
        if (ui.Button(create, "Create", active: true, id: "new create") && newName.Length > 0 && MakeProject != null)
        {
            string folder = Path.Combine(newWhere, newName);
            problem = MakeProject(folder, newName);
            if (problem == null) Choose(folder);
        }
        return p.Bottom;
    }

    float OpeningCard(UiCanvas c, Rect at)
    {
        var p = new Rect(at.X, at.Y, at.W, 76);
        ui.Panel(p);
        ui.Place("opening", p);
        float x = p.X + 20;
        c.Text(x, p.Y + 14, opening.Name, Theme.Text, TextSize.Bold);
        c.Text(x + c.Measure(opening.Name, TextSize.Bold) + 12, p.Y + 16, "Opening", Theme.Accent, TextSize.Small);
        c.TextFit(x, p.Y + 44, p.W - 40, Shorten(openingFolder), Theme.Dim, TextSize.Mono);
        return p.Bottom;
    }

    float UnityForm(UiCanvas c, Rect at)
    {
        var p = new Rect(at.X, at.Y, at.W, 76);
        ui.Panel(p);
        float x = p.X + 20;
        c.Text(x, p.Y + 14, unityName, Theme.Text, TextSize.Bold);
        if (mode == Mode.Converting)
        {
            if (converting.Done)
            {
                if (converting.Project is { } project) { Choose(project); return p.Bottom; }
                problem = "Converting failed";
                mode = Mode.Unity;
            }
            else
            {
                c.Text(x + c.Measure(unityName, TextSize.Bold) + 12, p.Y + 16, "Converting", Theme.Accent, TextSize.Small);
                c.TextFit(x, p.Y + 44, p.W - 40, converting.Line, Theme.Dim, TextSize.Mono);
                return p.Bottom;
            }
        }
        c.Text(x + c.Measure(unityName, TextSize.Bold) + 12, p.Y + 16, "Unity project", Theme.Dim, TextSize.Small);
        c.TextFit(x, p.Y + 44, p.W - 40 - 2 * 108, Shorten(unityFolder), Theme.Dim, TextSize.Mono);
        var go = new Rect(p.Right - 20 - 100, p.Y + 23, 100, 30);
        var cancel = new Rect(go.X - 8 - 92, p.Y + 23, 92, 30);
        if (ui.Button(cancel, "Cancel", id: "unity cancel")) { mode = Mode.List; problem = null; }
        if (ui.Button(go, "Convert", active: true, id: "unity convert") && Convert != null)
        {
            problem = null;
            converting = Convert(unityFolder);
            mode = Mode.Converting;
        }
        return p.Bottom;
    }

    public void Dispose() { }
}
