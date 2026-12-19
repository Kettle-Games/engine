using System.Globalization;
using System.Text;
using Kettle;
using Kettle.Kernel;

/// <summary><c>kettle pictures</c>: before-and-after pictures of every scene that changed between two revisions (or
/// a revision and the files on disk), with the changes in plain words. A pull request's CI posts them; the Changes
/// panel's "what changed" in pictures.</summary>
static class PicturesVerb
{
    public static int Run(string[] args, Func<string[], string, string> arg)
    {
        string root = Path.GetFullPath(arg(args, "--project") ?? ".");
        string from = arg(args, "--from") ?? "HEAD", to = arg(args, "--to");
        var size = (arg(args, "--size") ?? "960x540").Split('x');
        int w = int.Parse(size[0], CultureInfo.InvariantCulture), h = int.Parse(size[1], CultureInfo.InvariantCulture);
        using var session = Session.Open(root, deterministic: true);
        var git = SourceControl.Find(session.Project.Root) ?? throw new InvalidOperationException("this project isn't in a git repository");
        string outDir = Path.GetFullPath(arg(args, "--out") ?? Path.Combine(session.Project.Root, "build", "pictures"));
        Directory.CreateDirectory(outDir);
        string imageUrl = arg(args, "--image-url")?.TrimEnd('/');

        var scenes = git.ChangedBetween(from, to).Where(p => p.EndsWith(".scene.json", StringComparison.Ordinal)).Order(StringComparer.Ordinal).ToList();
        var md = new StringBuilder();
        md.Append("### Scene changes in ").Append(session.Project.Name).Append(" (").Append(from).Append(" → ").Append(to ?? "working copy").Append(")\n\n");
        if (scenes.Count == 0) md.Append("No scene changed.\n");
        int problems = 0;
        foreach (string path in scenes)
        {
            string was = git.Show(from, path);
            string now = to == null ? (File.Exists(session.Project.PathOf(path)) ? File.ReadAllText(session.Project.PathOf(path)) : null) : git.Show(to, path);
            var before = was == null ? new SceneData() : SceneFormat.Read(was, path);
            var after = now == null ? new SceneData() : SceneFormat.Read(now, path);
            var changed = Changed(before, after);
            var lines = SceneDiff.Describe(before, after);
            string name = Path.GetFileName(path).Replace(".scene.json", "");
            string dir = Path.Combine(outDir, name);
            if (session.Renderer == null) session.OpenRenderer(headless: true, w, h);
            var loaded = new List<LiveScene>();
            var report = Kettle.Capture.ScenePictures.Make(session.Renderer, data => { var s = session.Runtime.Load(data, path); loaded.Add(s); return s; },
                before, after, changed, dir, w, h);
            foreach (var s in loaded) session.Runtime.Unload(s);
            foreach (var p in report.Problems) { Log.Warn($"{path}: {p}"); problems++; }
            Log.Info($"{path}: {Changes.Plural(changed.Count, "object")} changed → {report.Compare ?? "(no picture)"}");

            md.Append("**").Append(path).Append("**").Append(was == null ? " (new)" : now == null ? " (deleted)" : "").Append("\n\n");
            foreach (var l in lines.Take(20)) md.Append("- ").Append(l).Append('\n');
            if (lines.Count > 20) md.Append("- and ").Append(lines.Count - 20).Append(" more\n");
            if (report.Compare != null)
                md.Append("\n![").Append(name).Append(": before and after](").Append(imageUrl == null ? name + "/compare.png" : imageUrl + "/" + name + "/compare.png").Append(")\n");
            md.Append('\n');
        }
        string mdPath = arg(args, "--markdown") is { } m ? Path.GetFullPath(m) : Path.Combine(outDir, "pictures.md");
        File.WriteAllText(mdPath, md.ToString());
        Log.Info($"pictures: {Changes.Plural(scenes.Count, "scene")} → {outDir}; summary {mdPath}");
        return problems == 0 ? 0 : 1;
    }

    /// <summary>Objects added, removed, or changed in any way (name, parent, order of children, components, fields).</summary>
    static List<ObjectId> Changed(SceneData a, SceneData b)
    {
        string Sig(SceneData s, ObjectData o)
        {
            var sb = new StringBuilder(o.Name).Append('|').Append(o.Parent).Append('|');
            foreach (var c in o.Components)
            {
                sb.Append(c.Type).Append(':').Append(c.Name).Append('{');
                foreach (var (k, v) in c.Fields) sb.Append(k).Append('=').Append(v.ToJson()).Append(';');
                sb.Append('}');
            }
            return sb.ToString();
        }
        var ids = new HashSet<ObjectId>(a.Objects.Select(o => o.Id));
        ids.UnionWith(b.Objects.Select(o => o.Id));
        var changed = ids.Where(id => a.Get(id) is not { } x || b.Get(id) is not { } y || Sig(a, x) != Sig(b, y)).ToHashSet();
        // a part of something that changed as a whole (a placed prefab's pieces) is outlined with it, not on its own
        bool UnderChanged(ObjectId id, SceneData s)
        {
            for (var o = s.Get(id); o != null && !o.Parent.IsNone; o = s.Get(o.Parent)) if (changed.Contains(o.Parent)) return true;
            return false;
        }
        return changed.Where(id => !UnderChanged(id, b) && !UnderChanged(id, a)).ToList();
    }
}
