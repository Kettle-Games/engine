namespace Kettle.Kernel;

/// <summary>Read the saved world without a screenshot: objects by path or ID, components, values, files and what uses
/// what. Live values (positions while running, "near a point") are added by the live bridge.</summary>
public static class Query
{
    /// <summary>Whether <paramref name="v"/> refers to <paramref name="id"/> (an object reference or a file).</summary>
    public static bool Mentions(Value v, ObjectId id)
    {
        if (v.IsRef) return v.RefId == id;
        if (v.IsAsset) return v.AssetId == id;
        if (v.Kind == ValueKind.Array) foreach (var x in v.Items) if (Mentions(x, id)) return true;
        if (v.Kind == ValueKind.Object) foreach (var m in v.Members) if (Mentions(m.Value, id)) return true;
        return false;
    }

    public static IEnumerable<ObjectData> WithComponent(SceneData s, string type)
        => s.DepthFirst().Where(o => o.Components.Any(c => c.Type == type));

    public sealed record Use(string Scene, string Object, string Component, string Field);

    /// <summary>Every scene field that refers to file <paramref name="fileId"/>: open scenes as they are now, other scene
    /// files as saved. The same graph decides what a build includes.</summary>
    public static List<Use> Uses(Workspace w, ObjectId fileId)
    {
        var list = new List<Use>();
        foreach (var e in w.Files.All.Where(e => e.Type == "scene"))
        {
            SceneData s = w.Scenes.TryGetValue(e.Path, out var d) ? d.Data : TryLoad(w, e.Path);
            if (s == null) continue;
            foreach (var o in s.DepthFirst())
                foreach (var c in o.Components)
                    foreach (var f in c.Fields)
                        if (Mentions(f.Value, fileId)) list.Add(new Use(e.Path, s.PathOf(o.Id), c.Type, f.Key));
        }
        return list;
    }

    static SceneData TryLoad(Workspace w, string path)
    {
        try { return SceneFormat.Load(w.Abs(path)); } catch (Exception) { return null; }
    }

    /// <summary>Files whose name matches <paramref name="name"/> (* and ? wildcards), of <paramref name="type"/>, with
    /// <paramref name="label"/>; any of them may be null.</summary>
    public static IEnumerable<FileIndex.Entry> Files(Workspace w, string name = null, string type = null, string label = null)
    {
        System.Text.RegularExpressions.Regex re = name == null ? null
            : new("^" + System.Text.RegularExpressions.Regex.Escape(name).Replace("\\*", ".*").Replace("\\?", ".") + "$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        return w.Files.All.Where(e =>
            (re == null || re.IsMatch(Path.GetFileName(e.Path)) || re.IsMatch(e.Path)) &&
            (type == null || e.Type == type) &&
            (label == null || e.Labels.Contains(label)));
    }
}
