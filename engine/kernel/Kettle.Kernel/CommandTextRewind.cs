namespace Kettle.Kernel;

public sealed partial class CommandText
{
    /// <summary><c>rewind [what] to &lt;when&gt;</c>: what (the open scenes when not said; objects, a project file, or
    /// <c>everything</c>) back as it was then, later edits to anything else kept (KernelRewind.cs). When: "10 minutes
    /// ago", "14:32", "#12" (just after that entry) or a checkpoint's name in quotes.</summary>
    Answer Rewind(Scanner s, Who who)
    {
        var files = new List<string>();
        var objects = new List<ObjectId>();
        var names = new List<string>();
        while (!s.AtEnd && s.Peek() != "to")
        {
            string w = s.Peek();
            if (w is "and" or "," or "the" or "world" or "scene" or "scenes") { s.Word(); continue; }
            string file = w.Trim('"');
            if (k.Workspace.Files.All.Any(f => f.Path == file)) { s.Word(); files.Add(file); names.Add(file); continue; }
            var o = Obj(s);
            objects.Add(o.Id);
            names.Add(o.Name);
        }
        if (s.AtEnd || s.Word() != "to") throw new CommandError("rewind [objects | a file] to <10 minutes ago | 14:32 | #12 | \"checkpoint\">");
        if (files.Count > 0 && objects.Count > 0) throw new CommandError("rewind objects or files, one at a time");
        string when = s.Rest();
        if (when.Length == 0) throw new CommandError("rewind to when? (10 minutes ago, 14:32, #12, a checkpoint's name)");
        long after = when.StartsWith('#') || when.StartsWith('"')
            ? TimeTravel.Point(k, when.StartsWith('"') ? Unquote(when) : when).Seq
            : k.SeqAt(Kernel.ParseWhen(when, DateTime.UtcNow));
        string what = names.Count > 0 ? string.Join(", ", names) : "the world";
        string label = $"rewind {what} to {when}";
        Func<string, bool> scope;
        Entry e;
        if (files.Count > 0)
        {
            scope = Kernel.ScopeOf(files.Select(f => "file:" + f).ToList());
            e = k.Rewind(k.RewindPlan(after, scope), who, label);
        }
        else
        {
            scope = objects.Count > 0 ? Kernel.ScopeOf(objects.Select(id => $"{k.ActiveScene}|o:{id}").ToList()) : Kernel.ScopeOfScenes;
            e = k.RewindScenes(after, objects.Count > 0 ? objects : null, who, label);
        }
        if (e == null) throw new CommandError($"{what}: nothing changed since {when}");
        int kept = k.KeptBy(after, scope);
        return Answer.Yes($"#{e.Seq} rewound {what} to {when}: {e.Deltas.Count} change{(e.Deltas.Count == 1 ? "" : "s")}, " +
                          $"{kept} later edit{(kept == 1 ? "" : "s")} elsewhere kept");
    }
}
