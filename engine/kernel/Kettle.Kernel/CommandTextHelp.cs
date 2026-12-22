using System.Numerics;

namespace Kettle.Kernel;

/// <summary>
/// Refusals that say what would work (the nearest names, the usage line, the fields a type has), and checks against
/// the game's component types, so a misspelt field or a value of the wrong shape is refused rather than saved. The
/// types are the live game's (<see cref="LiveBridge.Runtime"/>); with no game, or one that registered no module's
/// types (a bare check runtime), names are taken as given, as before.
/// </summary>
public sealed partial class CommandText
{
    /// <summary>Every verb <see cref="Run"/> takes, for "did you mean".</summary>
    static readonly string[] Verbs =
    {
        "create", "place", "play", "delete", "active", "rename", "reparent", "move", "open", "close", "add", "remove", "set",
        "stop", "pause", "resume", "step", "speed", "reset", "now", "terrain", "keep", "restart", "bookmark", "jump", "clear",
        "begin", "end", "file", "undo", "redo", "checkpoint", "back", "restore", "revert", "rewind", "select", "lock", "unlock", "hover",
        "point", "changes", "save", "share", "help", "expect", "get", "find", "children", "with", "count", "files", "uses",
        "history", "outside", "feed", "selection", "live", "diff", "frame", "memory", "scene", "scenes", "shot", "capture",
    };

    /// <summary>The game's types, when they include a module's (not only Core's Transform).</summary>
    ComponentTypes KnownTypes
    {
        get
        {
            var types = k.Live?.Runtime.Types;
            if (types == null) return null;
            foreach (var t in types.All) if (t.Type.Assembly != typeof(Transform).Assembly) return types;
            return null;
        }
    }

    /// <summary>Refuses a component type the game doesn't have.</summary>
    void KnownType(string type)
    {
        var types = KnownTypes;
        if (types == null || types.Get(type) != null) return;
        throw new CommandError($"no component type {type}{Nearest(type, types.All.Select(t => t.Name))}");
    }

    /// <summary>The field's binding; refuses a field the type doesn't have. Null when the type isn't known.</summary>
    FieldBinding KnownField(string type, string field)
    {
        var ct = KnownTypes?.Get(type);
        if (ct == null) return null;
        if (ct.Field(field) is { } f) return f;
        var names = ct.Fields.Where(x => !x.Hidden).Select(x => x.Name).ToList();
        throw new CommandError($"{type} has no field {field}{Nearest(field, names)}; its fields: {(names.Count == 0 ? "none" : string.Join(", ", names))}");
    }

    /// <summary>Refuses a value that doesn't fit the field: a number or two numbers into a 3-vector, a word into a colour.
    /// Only plain values are tried here; references and assets need the scene, and are checked as they load.</summary>
    static void Fits(FieldBinding f, Value v)
    {
        if (f == null || v == null || v.IsNull || !Plain(f.FieldType)) return;
        if (f.Choices != null && v.Kind == ValueKind.String && !f.Choices.Contains(v.AsString))
            throw new CommandError($"{f.Name} is one of {string.Join(", ", f.Choices)}, not \"{v.AsString}\"{Nearest(v.AsString, f.Choices)}");
        try { FieldBinding.FromValue(v, f.FieldType, null, f.Name); }
        catch (FormatException e) { throw new CommandError(e.Message); }
    }

    static bool Plain(Type t) =>
        t == typeof(float) || t == typeof(double) || t == typeof(int) || t == typeof(long) || t == typeof(bool) || t == typeof(string)
        || t == typeof(Vector2) || t == typeof(Vector3) || t == typeof(Vector4) || t == typeof(Quaternion) || t == typeof(Color)
        || t == typeof(LayerMask) || t.IsEnum;

    /// <summary>A field set by name and value: the field and its value checked against the type. "enabled" is every
    /// component's switch; a field the file already has (a converted one the type lacks) can still be changed.</summary>
    void CheckSet(ComponentData c, string field, Value v)
    {
        if (field == LiveScene.EnabledKey) { if (v is { Kind: not ValueKind.Bool }) throw new CommandError("enabled takes true or false"); return; }
        if (c.Get(field) != null && KnownTypes?.Get(c.Type)?.Field(field) == null) return;
        Fits(KnownField(c.Type, field), v);
    }

    /// <summary>A field read or cleared by name: as <see cref="CheckSet"/>, without the value.</summary>
    void CheckField(ComponentData c, string field)
    {
        if (field == LiveScene.EnabledKey || c.Get(field) != null) return;
        KnownField(c.Type, field);
    }

    /// <summary>No object at that path: the nearest paths in the scene.</summary>
    CommandError NoObject(string token)
    {
        var scene = k.Scene;
        string leaf = token[(token.LastIndexOf('/') + 1)..];
        var named = scene.Objects.Where(o => string.Equals(o.Name, leaf, StringComparison.OrdinalIgnoreCase)).Take(3).Select(o => scene.PathOf(o.Id)).ToList();
        string hint = named.Count > 0 ? $" (did you mean {string.Join(", ", named.Select(Quoted))}?)"
            : Nearest(token, scene.Objects.Select(o => scene.PathOf(o.Id)));
        if (hint.Length == 0) hint = "; `children root` and `find NAME` show what's there";
        return new CommandError($"no object \"{token}\" in {k.ActiveScene}{hint}");
    }

    static string Quoted(string path) => path.Contains(' ') || path.Contains('.') ? $"\"{path}\"" : path;

    /// <summary>No file at that path: the nearest of the project's files.</summary>
    CommandError NoFile(string path)
    {
        var paths = k.Workspace.Files.All.Select(e => e.Path).ToList();
        // the same name elsewhere, else the same stem ("lamp" for lamp.json, lamp.prefab.json)
        string name = Path.GetFileName(path), stem = Stem(name);
        var same = paths.Where(p => string.Equals(Path.GetFileName(p), name, StringComparison.OrdinalIgnoreCase)).Take(3).ToList();
        if (same.Count == 0) same = paths.Where(p => string.Equals(Stem(Path.GetFileName(p)), stem, StringComparison.OrdinalIgnoreCase)).Order(StringComparer.Ordinal).Take(3).ToList();
        string hint = same.Count > 0 ? $" (did you mean {string.Join(", ", same)}?)" : Nearest(path, paths);
        return new CommandError($"no file {path}{hint}; files lists them");
    }

    static string Stem(string name) => name.IndexOf('.') is var dot and > 0 ? name[..dot] : name;

    string ExistingFile(string path) => k.Workspace.Files.Get(path) != null ? path : throw NoFile(path);

    /// <summary>The help's lines for a verb: what to give it.</summary>
    static string UsageOf(string verb)
    {
        var found = new List<string>();
        foreach (var line in Help.Split('\n'))
        {
            string l = line.Trim();
            int colon = l.IndexOf(':');
            if (colon > 0 && colon < 10 && !l[..colon].Contains(' ')) l = l[(colon + 1)..];   // "edits:", "files:", …
            foreach (var part in l.Split('·'))
            {
                string p = part.Trim();
                if (p == verb || p.StartsWith(verb + " ", StringComparison.Ordinal)) found.Add(p);
            }
        }
        return string.Join(" · ", found);
    }

    /// <summary>" (did you mean a, b?)" for up to three names near the word, or "".</summary>
    static string Nearest(string word, IEnumerable<string> names, int most = 3)
    {
        int limit = Math.Max(2, word.Length / 3);
        var near = names.Where(n => n != null).Distinct()
            .Select(n => (n, d: Distance(word, n)))
            .Where(x => x.d <= limit || x.n.Contains(word, StringComparison.OrdinalIgnoreCase) && word.Length >= 3)
            .OrderBy(x => x.d).ThenBy(x => x.n, StringComparer.Ordinal).Take(most).Select(x => x.n).ToList();
        if (near.Count == 0 && word.Length >= 2)   // nothing close: the names that start the same way (Lite: Light, LineRenderer)
            near = names.Where(n => n != null && n.StartsWith(word[..2], StringComparison.OrdinalIgnoreCase)).Distinct().OrderBy(n => n, StringComparer.Ordinal).Take(most).ToList();
        return near.Count == 0 ? "" : $" (did you mean {string.Join(", ", near)}?)";
    }

    /// <summary>Edit distance, ignoring case (names here are short; a long one is far from everything anyway).</summary>
    static int Distance(string a, string b)
    {
        if (Math.Abs(a.Length - b.Length) > 8) return int.MaxValue;
        var row = new int[b.Length + 1];
        for (int j = 0; j <= b.Length; j++) row[j] = j;
        for (int i = 1; i <= a.Length; i++)
        {
            int diag = row[0];
            row[0] = i;
            for (int j = 1; j <= b.Length; j++)
            {
                int up = row[j];
                int cost = char.ToLowerInvariant(a[i - 1]) == char.ToLowerInvariant(b[j - 1]) ? 0 : 1;
                row[j] = Math.Min(Math.Min(row[j] + 1, row[j - 1] + 1), diag + cost);
                diag = up;
            }
        }
        return row[b.Length];
    }
}
