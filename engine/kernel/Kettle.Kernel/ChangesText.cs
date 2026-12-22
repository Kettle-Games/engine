namespace Kettle.Kernel;

/// <summary>The command language's <c>changes …</c> lines (the Changes panel).</summary>
public sealed partial class CommandText
{
    static readonly string[] ChangesVerbs = ["save", "get", "share", "branch", "branches", "switch", "merge", "pictures", "conflicts", "resolve", "history", "restore", "setup", "auto"];

    Answer ChangesLine(Scanner s, Who who)
    {
        var ch = k.Changes;
        if (s.AtEnd)
        {
            var list = ch.List();
            return Answer.Yes(list.Count == 0 ? "no changes since the last checkpoint" : string.Join("\n", list));
        }
        string verb = s.Word();
        switch (verb)
        {
            case "save": return ChangesSave(s);
            case "get":
            {
                if (!s.AtEnd && s.Peek() == "latest") s.Word();
                s.End();
                var (edits, conflicts) = ch.GetLatest(who);
                return Merged("got the latest", edits, conflicts);
            }
            case "share": s.End(); return Answer.Yes("shared " + ch.Share());
            case "branch": { string n = s.Word(); s.End(); ch.Branch(n); return Answer.Yes("on new branch " + n); }
            case "branches": { s.End(); var g = ch.Git; return Answer.Yes(string.Join("\n", g.Branches().Select(b => (b == g.Branch ? "* " : "  ") + b))); }
            case "switch": { string n = s.Word(); s.End(); int e = ch.SwitchTo(n, who); return Answer.Yes($"on {n}" + (e > 0 ? $"; {Changes.Plural(e, "object")} changed" : "")); }
            case "merge": { string n = s.Word(); s.End(); var (edits, conflicts) = ch.MergeFrom(n, who); return Merged("merged " + n, edits, conflicts); }
            case "pictures": return ChangesPictures(s);
            case "conflicts":
            {
                s.End();
                var c = ch.Conflicts();
                return Answer.Yes(c.Count == 0 ? "no conflicts" : string.Join("\n", c.Select(x => x.ToString())));
            }
            case "resolve":
            {
                var (obj, comp, field) = LooseAddress(s);
                string side = s.Word(); s.End();
                if (side is not ("ours" or "theirs")) throw new CommandError("changes resolve <obj>[.<Type>[.<field>]] ours|theirs");
                int n = ch.Resolve(obj, comp, field, side == "theirs", who);
                int left = ch.Conflicts().Count;
                return Answer.Yes($"resolved {Changes.Plural(n, "conflict")} with {side}; {(left == 0 ? "none left: `changes save` to finish the merge" : left + " left")}");
            }
            case "history":
            {
                if (FileArgument(s) is { } file) { s.End(); return Answer.Yes(string.Join("\n", ch.FileHistory(file))); }
                var (obj, comp, field) = LooseAddress(s);
                s.End();
                return Answer.Yes(string.Join("\n", ch.ObjectHistory(k.ActiveScene, obj, comp, field)));
            }
            case "restore":
            {
                ch.Auto("before restore");
                string file = FileArgument(s, gone: true);
                ObjectId obj = default;
                if (file == null) { var (o, c, f) = LooseAddress(s); if (!c.IsNone) throw new CommandError("restore takes an object or a file"); obj = o; }
                if (s.Word() != "from") throw new CommandError("changes restore <obj>|<file> from <checkpoint>");
                string rev = s.Word(); s.End();
                var e = file != null ? ch.RestoreFile(file, rev, who) : ch.RestoreObject(k.ActiveScene, obj, rev, who);
                return Answer.Yes($"#{e.Seq} {e.Label} ({e.Deltas.Count} changes)");
            }
            case "setup": s.End(); return Answer.Yes(ch.SetUp());
            case "auto":
            {
                string w = s.AtEnd ? "" : s.Word(); s.End();
                if (w is "on" or "off") ch.AutoOn = w == "on";
                else if (w == "now") return Answer.Yes(ch.Auto("asked") is { } c ? "checkpoint " + c : "nothing to checkpoint");
                else if (w != "") throw new CommandError("changes auto [on|off|now]");
                return Answer.Yes(ch.AutoApplies ? $"automatic checkpoints on (after {Changes.IdleAfter.TotalSeconds:0} s idle, on closing, before get latest, switch and merge)"
                    : ch.AutoOn ? "automatic checkpoints are on, but this project isn't set up for them (`changes setup`)" : "automatic checkpoints off");
            }
            default: throw new CommandError($"changes {verb}: not one of save, get, share, branch, branches, switch, merge, pictures, conflicts, resolve, history, restore, setup, auto{Nearest(verb, ChangesVerbs)}");
        }
    }

    Answer ChangesSave(Scanner s)
    {
        string msg = s.AtEnd ? null : Unquote(s.Rest());
        string rev = k.Changes.SaveCheckpoint(string.IsNullOrWhiteSpace(msg) ? null : msg);
        return Answer.Yes($"checkpoint {rev} on {k.Changes.Git.Branch}");
    }

    static Answer Merged(string what, int edits, List<Conflict> conflicts)
    {
        string t = $"{what}; {Changes.Plural(edits, "object")} changed";
        if (conflicts.Count == 0) return Answer.Yes(t);
        return Answer.Yes($"{t}; {Changes.Plural(conflicts.Count, "conflict")}:\n" + string.Join("\n", conflicts.Select(c => c.ToString())));
    }

    /// <summary>A project file named as the next word (it must be in the file index or on disk), else null.</summary>
    /// <summary>A file path, if the next word is one. <paramref name="gone"/>: also a file that isn't there now (one to
    /// restore), recognised by a file type's extension, since an object address can look like a path too.</summary>
    string FileArgument(Scanner s, bool gone = false)
    {
        string w = s.Peek();
        if (w.Length == 0 || w.StartsWith('#')) return null;
        string p = Unquote(w);
        bool known = k.Workspace.Files.Get(p) != null || k.Workspace.Scenes.ContainsKey(p) || (k.Workspace.Root != null && System.IO.File.Exists(k.Workspace.Abs(p)))
            || (gone && FileIndex.TypeOf(p) != "file");
        if (!known || !p.Contains('.')) return null;
        s.Word();
        return p;
    }

    /// <summary>An address whose object may be gone from the scene (named by #id): obj[.Type[.field]].</summary>
    (ObjectId obj, ObjectId comp, string field) LooseAddress(Scanner s)
    {
        string peek = s.Peek();
        if (peek.StartsWith('#') && ObjectId.TryParse(peek.AsSpan(1).TrimEnd('.'), out var gone) && !k.Scene.Contains(gone) && !peek.Contains('.'))
        {
            s.ObjectToken();
            return (gone, ObjectId.None, null);
        }
        var (o, c, f) = Address(s);
        return (o.Id, c?.Id ?? ObjectId.None, f);
    }

    /// <summary><c>changes pictures [since|incoming|conflicts]</c>: before-and-after pictures of what changed (goal 9),
    /// drawn by the host into build/changes/KIND/SCENE/ (before.png, after.png, compare.png); the words alone when no
    /// host draws.</summary>
    Answer ChangesPictures(Scanner s)
    {
        string kind = s.AtEnd ? "since" : s.Word();
        s.End();
        var views = kind switch
        {
            "since" => ChangePictures.Since(k),
            "incoming" => ChangePictures.Incoming(k),
            "conflicts" or "conflict" => ChangePictures.Conflicts(k),
            _ => throw new CommandError("changes pictures [since | incoming | conflicts]"),
        };
        var made = new List<(ChangeView, string)>();
        foreach (var v in views)
        {
            string name = Path.GetFileName(v.Scene).Replace(".scene.json", "", StringComparison.Ordinal);
            string dir = BuildPath(Path.Combine("changes", v.Kind), name);
            made.Add((v, k.Views?.ChangePictures(v, dir)));
        }
        return Answer.Yes(ChangePictures.Describe(made, kind == "conflict" ? "conflicts" : kind));
    }
}

