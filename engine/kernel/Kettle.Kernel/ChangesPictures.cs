using System.Text;

namespace Kettle.Kernel;

/// <summary>One picture pair for the Changes panel: a scene before and after a change, and the objects to frame and
/// outline. The host draws it (<see cref="IViews.ChangePictures"/>: before.png, after.png and compare.png).</summary>
/// <param name="Kind">since (changes since the last checkpoint), incoming (what get latest would bring), conflict
/// (mine against theirs).</param>
/// <param name="Title">What it shows, in words ("scenes/meadow.scene.json: 2 objects changed").</param>
/// <param name="Lines">The changes in plain words, as the panel lists them.</param>
/// <param name="BeforeName">The left picture's label (BEFORE; MINE for a conflict), and the right's.</param>
public sealed record ChangeView(string Kind, string Scene, string Title, SceneData Before, SceneData After,
    IReadOnlyList<ObjectId> Focus, IReadOnlyList<string> Lines, string BeforeName = "BEFORE", string AfterName = "AFTER");

/// <summary>
/// Goal 9: pictures of what changed, for the Changes panel. The kernel says what to draw: the scenes before and after
/// (changes since the last checkpoint, an incoming change before getting it, or a conflict's two sides), and which
/// objects changed; the host draws them with one camera framing those objects (Kettle.Capture.ScenePictures).
/// </summary>
public static class ChangePictures
{
    /// <summary>Each open scene that changed since the last checkpoint: as checkpointed, and as it is now (unsaved
    /// edits included).</summary>
    public static List<ChangeView> Since(Kernel k)
    {
        var g = k.Changes.Git;
        var list = new List<ChangeView>();
        foreach (var d in k.Workspace.Scenes.Values)
        {
            string was = g.Show("HEAD", d.Path);
            if (Read(was, d.Path) is not { } before) continue;
            var after = Copy(d.Data, k.Workspace, d.Path);
            var view = Make("since", d.Path, before, after, was == null ? " (new)" : "");
            if (view != null) list.Add(view);
        }
        return list;
    }

    /// <summary>What getting the latest would bring: fetches, then each scene that differs between this checkpoint and
    /// the shared one (nothing when the branch shares nowhere).</summary>
    public static List<ChangeView> Incoming(Kernel k)
    {
        var g = k.Changes.Git;
        var list = new List<ChangeView>();
        if (g.Upstream is not { } up) return list;
        var f = g.Fetch();
        if (f.Code != 0) throw new CommandError("looking for incoming changes (git fetch): " + f.Message);
        foreach (var path in g.ChangedBetween("HEAD", up).Where(p => FileIndex.TypeOf(p) == "scene").Order(StringComparer.Ordinal))
        {
            string was = g.Show("HEAD", path), now = g.Show(up, path);
            if (Read(was, path) is not { } before || Read(now, path) is not { } after) continue;
            var view = Make("incoming", path, before, after, was == null ? " (new)" : now == null ? " (deleted)" : "");
            if (view != null) list.Add(view);
        }
        return list;
    }

    /// <summary>Each scene with conflicts: as it is (mine: the merged file keeps ours) and with theirs taken for every
    /// conflict in it, framing the objects in conflict.</summary>
    public static List<ChangeView> Conflicts(Kernel k)
    {
        var g = k.Changes.Git;
        var list = new List<ChangeView>();
        foreach (var file in g.Conflicts().Where(c => !c.Object.IsNone).GroupBy(c => c.File))
        {
            string scene = g.ProjectPath(file.Key);
            if (scene == null || FileIndex.TypeOf(scene) != "scene") continue;
            SceneData mine;
            if (k.Workspace.Scenes.TryGetValue(scene, out var open)) mine = Copy(open.Data, k.Workspace, scene);
            else if (File.Exists(k.Workspace.Abs(scene))) mine = SceneFormat.Load(k.Workspace.Abs(scene));
            else continue;
            var theirs = Copy(mine, k.Workspace, scene);
            foreach (var c in file) Take(theirs, c);
            var focus = file.Select(c => c.Object).Distinct().ToList();
            var lines = file.Select(c => $"{c.Where}: mine {Short(c.Ours)}, theirs {Short(c.Theirs)}").ToList();
            list.Add(new ChangeView("conflict", scene, $"{scene}: {Changes.Plural(lines.Count, "conflict")} (left mine, right theirs)",
                mine, theirs, focus, lines, "MINE", "THEIRS"));
        }
        return list;
    }

    static ChangeView Make(string kind, string path, SceneData before, SceneData after, string note)
    {
        var changed = SceneDiff.ChangedObjects(before, after);
        if (changed.Count == 0) return null;
        return new ChangeView(kind, path, $"{path}{note}: {Changes.Plural(changed.Count, "object")} changed", before, after, changed,
            SceneDiff.Describe(before, after));
    }

    /// <summary>A checkpoint's scene (none: empty); null when it can't be read (a merge's marks in it): no picture of it.</summary>
    static SceneData Read(string text, string path)
    {
        if (text == null) return new SceneData();
        try { return SceneFormat.Read(text, path); } catch (FormatException) { return null; }
    }

    static SceneData Copy(SceneData data, Workspace w, string path) => SceneFormat.Read(SceneFormat.Write(data, w.Files.PathOf), path);

    static string Short(Value v)
    {
        string s = v?.ToJson() ?? "(gone)";
        return s.Length <= 40 ? s : s[..37] + "...";
    }

    /// <summary>Theirs, for one conflict, into a copy of the scene (as `changes resolve … theirs` would make it).</summary>
    static void Take(SceneData s, Conflict c)
    {
        var o = s.Get(c.Object);
        var v = c.Theirs;
        switch (c.Property)
        {
            case "(object)":
                if (v == null && o != null) Remove(s, c.Object);
                break;
            case "(component)":
                if (v == null && o?.GetComponent(c.Component) is { } gone) o.Components.Remove(gone);
                break;
            case "name" when c.Component.IsNone:
                if (o != null && v?.Kind == ValueKind.String) o.Name = v.AsString;
                break;
            case "active" when c.Component.IsNone:
                if (o != null) o.Active = v == null || v.Kind != ValueKind.Bool || v.AsBool;
                break;
            case "parent" or "(order)" when c.Component.IsNone:
                break;   // where it hangs: the outline shows the object; its place in the tree is in the words
            default:
                if (o?.GetComponent(c.Component) is { } comp)
                {
                    if (v != null) comp.Set(c.Property, v);
                    else if (comp.IndexOf(c.Property) is >= 0 and var i) comp.Fields.RemoveAt(i);
                }
                break;
        }
    }

    static void Remove(SceneData s, ObjectId id)
    {
        if (s.Get(id) is not { } o) return;
        foreach (var child in o.Children.ToList()) Remove(s, child);
        s.RemoveLeaf(id);
    }

    /// <summary>The views in words (and, drawn, where their pictures are), for <c>changes pictures</c>.</summary>
    internal static string Describe(IReadOnlyList<(ChangeView view, string compare)> made, string kind)
    {
        if (made.Count == 0)
            return kind switch
            {
                "incoming" => "nothing incoming (or this branch shares nowhere)",
                "conflicts" => "no conflicts",
                _ => "nothing changed since the last checkpoint",
            };
        var sb = new StringBuilder();
        foreach (var (v, compare) in made)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append(v.Title);
            if (compare != null) sb.Append(" → ").Append(compare);
            foreach (var l in v.Lines.Take(8)) sb.Append("\n  - ").Append(l);
            if (v.Lines.Count > 8) sb.Append("\n  - and ").Append(v.Lines.Count - 8).Append(" more");
        }
        return sb.ToString();
    }
}
